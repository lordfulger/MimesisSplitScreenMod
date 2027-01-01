using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Runtime.CompilerServices;
using MelonLoader;
using ReluNetwork.ConstEnum;
using ReluProtocol;
using ReluProtocol.C2S;
using ReluProtocol.Enum;
using UnityEngine;

namespace SplitScreen
{
    /// <summary>
    /// Player 2's connection to the host's built-in server. It never touches the network:
    /// requests are handed straight to the server's dispatcher and replies are queued here.
    /// The join / enter-room / level-loaded handshake follows the same steps a real client takes.
    /// </summary>
    internal sealed class P2Session : ISession
    {
        private readonly ServerDispatchManager _dispatchers; // host mode: the server lives in this process
        private readonly ISession _remote;                   // guest mode: a second connection to the host
        private readonly ConcurrentQueue<IMsg> _outbox = new ConcurrentQueue<IMsg>();
        private readonly ConcurrentQueue<IMsg> _inbox = new ConcurrentQueue<IMsg>();

        private volatile bool _running = true;
        private volatile bool _connected;
        private volatile bool _remoteClosed;
        private bool _joined;
        private VRoomType? _nextRoom;
        private float _nextHeartbeat;
        private int _heartbeatSeq;

        // guest mode room following
        private bool _needRoom;
        private bool _inRoom;
        private float _nextRoomAsk;
        private float _enterSentAt = -100f;
        private object _guestScene;
        private long _playerUID;

        public int ID { get; }
        public IContext Context { get; private set; }
        public string Name { get; }
        public bool IsRemote => _remote != null;

        /// <summary>Set once the server has spawned player 2 in the current room; 0 otherwise.</summary>
        public int ActorID { get; private set; }
        public PlayerInfo SelfInfo { get; private set; }
        public bool Failed { get; private set; }
        public string FailReason { get; private set; }
        public bool Joined => _joined;
        public long PlayerUID => Context is SessionContext c ? c.GetPlayerUID() : _playerUID;

        /// <summary>Steam ID the server gave player 2 (not a real account); 0 if unknown.</summary>
        public ulong AssignedSteamID
        {
            get
            {
                if (Context is SessionContext ctx) return ctx.SteamID;
                return SelfInfo != null ? SelfInfo.steamID : 0UL;
            }
        }

        /// <summary>Raised on the main thread for every message the server sends player 2.</summary>
        public event Action<IMsg> Received;

        /// <summary>Host mode: talk straight to the server running in this process.</summary>
        public P2Session(int id, ServerDispatchManager dispatchers, string name)
        {
            ID = id;
            _dispatchers = dispatchers;
            Name = name;
            _connected = true;
        }

        /// <summary>
        /// Guest mode: open a second connection to the host, the same kind player 1 used.
        /// <paramref name="join"/> is sent as soon as the connection is up.
        /// </summary>
        public P2Session(string name, ServerAddrInfo host, JoinServerReq join)
        {
            ID = 9999998;
            Name = name;
            _outbox.Enqueue(join);
            if (host.SteamRelay)
            {
                _remote = new SDRClientSession(m => _inbox.Enqueue(m), () => _connected = true, r => _remoteClosed = true);
                _remote.Connect(new SteamIDConnection { SteamID = ulong.Parse(host.Host), Port = host.Port });
            }
            else
            {
                _remote = new RUDPClientSession(m => _inbox.Enqueue(m), () => _connected = true, r => _remoteClosed = true);
                _remote.Connect(new IPAddrConnection { IPAddr = host.Host, Port = host.Port });
            }
        }

        public SessionContext Ctx => Context as SessionContext;

        // ---- client -> server -------------------------------------------------

        public SendResult Send(IMsg msg)
        {
            if (!_running) return SendResult.NotConnect;
            if (ReluProtocol.Version.IsEnable) msg.hashCode = ReluProtocol.Version.GetProtocolHashCode();
            _outbox.Enqueue(msg);
            return SendResult.Success;
        }

        /// <summary>Main thread, once per frame. <paramref name="host"/> is only known in host mode.</summary>
        public void Update(VPlayer host)
        {
            if (!_running) return;

            if (_remote != null)
            {
                try
                {
                    if (_remote is SDRClientSession sdr) sdr.Update();
                    else if (_remote is RUDPClientSession rudp) rudp.Update();
                }
                catch (Exception e) { MelonLogger.Warning($"connection pump failed: {e.Message}"); }
                if (_remoteClosed) { Fail(_joined ? "the connection to the host was lost" : "could not open a second connection to the host"); return; }
            }

            while (_inbox.TryDequeue(out var msg))
            {
                try { Handle(msg); }
                catch (Exception e) { MelonLogger.Error($"handling {msg?.GetType().Name} failed: {e}"); }
                if (!_running) return;
            }

            if (_joined && Time.realtimeSinceStartup >= _nextHeartbeat)
            {
                _nextHeartbeat = Time.realtimeSinceStartup + 10f;
                Send(new HeartBeatReq { seqID = _heartbeatSeq++ });
            }

            if (_remote == null) FollowHostAsLocal(host);
            else FollowPlayerOneAsGuest();

            if (!_connected) return;
            while (_running && _outbox.TryDequeue(out var msg))
            {
                try
                {
                    if (_remote != null) _remote.SendLink(msg);
                    else _dispatchers.Dispatch(this, msg);
                }
                catch (Exception e) { MelonLogger.Error($"sending {msg.GetType().Name} failed: {e}"); }
            }
        }

        /// <summary>Host mode: enter each room once the host's own player is standing in it.</summary>
        private bool _everEntered;

        private void FollowHostAsLocal(VPlayer host)
        {
            var ctx = Ctx;
            // Some scene changes (finishing a dungeon) come with no "move" message. If the host took
            // player 2 out of the old room and player 1 already stands in the new one, follow.
            if (_joined && !_nextRoom.HasValue && ctx != null && !ctx.ExistPlayer() && host != null && host.LevelLoadCompleted
                && host.VRoom != null && Time.realtimeSinceStartup >= _enterSentAt + 5f)
            {
                if (_everEntered) MelonLogger.Msg($"player 2 was left behind by a scene change; following player 1 into the {host.VRoom.Property.vRoomType} room.");
                LeaveRoom(host.VRoom.Property.vRoomType);
            }
            if (!_nextRoom.HasValue || ctx == null || ctx.ExistPlayer() || host == null || !host.LevelLoadCompleted
                || host.VRoom == null || host.VRoom.Property.vRoomType != _nextRoom.Value) return;
            if (!SendEnter(_nextRoom.Value, ctx.GetPlayerUID(), host.VRoom.RoomID)) return;
            _enterSentAt = Time.realtimeSinceStartup;
            _everEntered = true;
            _nextRoom = null;
        }

        /// <summary>
        /// Guest mode: we cannot see the server, so follow player 1's game instead. Once player 1
        /// is standing in a scene, ask the host which room is current and enter it if it matches.
        /// </summary>
        private void FollowPlayerOneAsGuest()
        {
            // player 1 is in a different scene than the one player 2 entered: enter again
            if (_joined && _inRoom && PlayerOneRoom().HasValue && _guestScene != null && !ReferenceEquals(_guestScene, Hub.Main))
            {
                MelonLogger.Msg("player 1 changed scene; player 2 follows.");
                ActorID = 0; SelfInfo = null; _inRoom = false; _needRoom = true; _guestScene = null;
            }
            if (!_joined || !_needRoom || _inRoom || Time.realtimeSinceStartup < _nextRoomAsk) return;
            if (!PlayerOneRoom().HasValue) return;
            _nextRoomAsk = Time.realtimeSinceStartup + 0.5f;
            if (PlayerOneRoom() == VRoomType.Maintenance)
            {
                // the host reports "no room" for the maintenance room; enter it directly, as the game does
                _nextRoomAsk = Time.realtimeSinceStartup + 3f;
                if (SendEnter(VRoomType.Maintenance, _playerUID, 0)) { _needRoom = false; _inRoom = true; _guestScene = Hub.Main; }
                return;
            }
            Send(new CurrentRoomInfoReq());
        }

        /// <summary>The kind of room player 1 is currently standing in, if any.</summary>
        private static VRoomType? PlayerOneRoom()
        {
            var main = Hub.Main;
            if (main == null || main.GetMyAvatar() == null) return null;
            if (main is MaintenanceScene) return VRoomType.Maintenance;
            if (main is InTramWaitingScene) return VRoomType.Waiting;
            if (main is GamePlayScene) return VRoomType.Game;
            if (main is DeathMatchScene) return VRoomType.DeathMatch;
            return null;
        }

        private bool SendEnter(VRoomType type, long playerUID, long roomID)
        {
            switch (type)
            {
                case VRoomType.Maintenance: Send(new EnterMaintenanceRoomReq { playerUID = playerUID }); return true;
                case VRoomType.Waiting: Send(new EnterWaitingRoomReq { playerUID = playerUID }); return true;
                case VRoomType.Game: Send(new EnterDungeonReq { roomID = roomID }); return true;
                case VRoomType.DeathMatch: Send(new EnterDeathMatchRoomReq()); return true;
                default: Fail($"room type {type} is not supported"); return false;
            }
        }

        // ---- server -> client -------------------------------------------------

        private void Handle(IMsg msg)
        {
            if (msg is IResMsg res)
            {
                bool enter = msg is EnterMaintenanceRoomRes || msg is EnterWaitingRoomRes || msg is EnterDungeonRes || msg is EnterDeathMatchRoomRes;
                if (msg is JoinServerRes)
                {
                    if (res.errorCode != MsgErrorCode.Success) { Fail(Describe(res.errorCode)); return; }
                    _joined = true;
                    _playerUID = ((JoinServerRes)msg).playerUID;
                    // hosting: the check in FollowHostAsLocal enters whichever room player 1 stands in
                    _needRoom = true;
                }
                else if (msg is CurrentRoomInfoRes room)
                {
                    if (res.errorCode != MsgErrorCode.Success || room.roomInfo == null || room.roomInfo.roomType == VRoomType.Invalid)
                    {
                        if (_remote != null) return; // between rooms; we ask again shortly
                        Fail("the host has no room to join right now"); return;
                    }
                    if (_remote == null) _nextRoom = room.roomInfo.roomType;
                    else if (_needRoom && !_inRoom && PlayerOneRoom() == room.roomInfo.roomType
                             && SendEnter(room.roomInfo.roomType, _playerUID, room.roomInfo.roomUID))
                    {
                        _needRoom = false;
                        _inRoom = true;
                        _guestScene = Hub.Main;
                    }
                }
                else if (enter)
                {
                    if (res.errorCode == MsgErrorCode.RoomBlocked && ++_blockedEnters <= 20)
                    {
                        // the room is changing over: try again shortly
                        if (_remote == null) { _nextRoom = null; _enterSentAt = Time.realtimeSinceStartup - 3f; }
                        else { _inRoom = false; _needRoom = true; _guestScene = null; _nextRoomAsk = Time.realtimeSinceStartup + 1.5f; }
                        return;
                    }
                    if (res.errorCode != MsgErrorCode.Success) { Fail($"could not enter the room ({res.errorCode})"); return; }
                    _blockedEnters = 0;
                    Send(new LevelLoadCompleteReq());
                }
                else if (msg is LevelLoadCompleteRes done)
                {
                    if (res.errorCode != MsgErrorCode.Success) { Fail($"could not spawn ({res.errorCode})"); return; }
                    SelfInfo = done.selfInfo;
                    ActorID = done.selfInfo.actorID;
                    MelonLogger.Msg($"player 2 spawned as actor {ActorID}.");
                }
                else if (msg is HeartBeatRes)
                {
                    return;
                }
                else if (RouteToGameCallback(msg))
                {
                    // A piece of game code asked for this reply on player 2's behalf; it has been delivered.
                }
            }
            else if (msg is MoveToMaintenanceRoomSig) { LeaveRoom(VRoomType.Maintenance); }
            else if (msg is MoveToWaitingRoomSig) { LeaveRoom(VRoomType.Waiting); }
            else if (msg is MoveToDungeonSig) { LeaveRoom(VRoomType.Game); }
            else if (msg is MoveToDeathMatchSig) { LeaveRoom(VRoomType.DeathMatch); }

            Received?.Invoke(msg);
        }

        private void LeaveRoom(VRoomType next)
        {
            ActorID = 0;
            SelfInfo = null;
            _nextRoom = next;
            _inRoom = false;
            _needRoom = true;
            _nextRoomAsk = Time.realtimeSinceStartup + 1f;
        }

        /// <summary>
        /// Game code that sends a request with a callback registers the callback on the one
        /// network manager. When that request went out on player 2's session, the reply lands
        /// here instead, so hand it to the waiting callback ourselves.
        /// </summary>
        private static bool RouteToGameCallback(IMsg msg)
        {
            var nm = Hub.s != null ? Hub.s.netman2 : null;
            if (nm == null) return false;
            if (!nm._timeoutHandlers.TryGetValue(msg.msgType, out var byHash)) return false;
            if (!byHash.TryRemove(msg.hashCode, out var handler)) return false;
            using (P2Context.Enter(actAsAvatar: true))
            {
                try { handler.ExecuteResponseHandler(msg); }
                catch (Exception e) { MelonLogger.Warning($"callback for {msg.GetType().Name} threw: {e.Message}"); }
            }
            return true;
        }

        private static string Describe(MsgErrorCode code)
        {
            switch (code)
            {
                case MsgErrorCode.PlayerCountExceeded: return "the lobby is full";
                case MsgErrorCode.RoomBlocked: return "joining is locked right now (try again in the tram or lobby)";
                default: return $"the host refused the join ({code})";
            }
        }

        private int _blockedEnters;

        private void Fail(string why)
        {
            if (Failed) return;
            Failed = true;
            FailReason = why;
            MelonLogger.Warning($"player 2 could not join: {why}");
            Close(DisconnectReason.ByClient);
        }

        // ---- ISession ---------------------------------------------------------

        public SendResult SendLink(params IMsg[] msgs)
        {
            if (!_running) return SendResult.NotConnect;
            for (int i = 0; i < msgs.Length; i++) _inbox.Enqueue(msgs[i]);
            return SendResult.Success;
        }

        public SendResult SendError<TResponse>(MsgErrorCode errorCode, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) where TResponse : IResMsg, new()
        {
            return SendLink(new TResponse { errorCode = errorCode });
        }

        public bool SendLoopback(IMsg msg)
        {
            return _running && _dispatchers != null && _dispatchers.LoopbackLink(this, msg);
        }

        public void Connect(IConnection connection) { throw new InvalidOperationException("Player 2's session is in-process."); }
        public void SetContext(IContext ctx) { Context = ctx; }
        /// <summary>The host closes player 2's session (kicked, timed out): end the split instead of leaving an empty half.</summary>
        public void BeginClose(DisconnectReason reason) { if (_running) Fail($"removed by the host ({reason})"); else Close(reason); }

        public void Close(DisconnectReason reason)
        {
            _running = false;
            if (_remote != null)
            {
                try { _remote.Close(reason); } catch { }
                try { (_remote as IDisposable)?.Dispose(); } catch { }
            }
            while (_outbox.TryDequeue(out _)) { }
            ActorID = 0;
        }

        public bool IsRunning() { return _running; }
        public IPEndPoint GetRemoteEndPoint() { return null; }
    }
}
