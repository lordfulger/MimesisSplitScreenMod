using System;
using MelonLoader;
using Mimic.Actors;
using ReluNetwork.ConstEnum;
using ReluProtocol.C2S;
using ReluProtocol.Enum;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SplitScreen
{
    /// <summary>Adds and removes player 2, and keeps the controller attached to the right body.</summary>
    internal static class P2Manager
    {
        private static VWorld _world;
        private static SessionManager _sessions;
        private static float _leaveHold;

        public static P2Session Session { get; private set; }
        public static P2Controller Controller { get; private set; }
        public static bool Active => Session != null;
        public static ProtoActor Actor => Controller != null ? Controller.Actor : null;

        /// <summary>Steam ID the server gave player 2 (not a real account).</summary>
        public static ulong FakeSteamID => Session != null ? Session.AssignedSteamID : 0UL;

        /// <summary>Kept after player 2 leaves, so the game's "has left" line can still name them.</summary>
        public static ulong LastFakeSteamID { get; private set; }
        /// <summary>Player 2's body without Unity's slow null check (for code that runs for every body every frame).</summary>
        /// <summary>True for player 2's character, also while it is still being created.</summary>
        public static bool IsPlayer2(ProtoActor actor)
        {
            if (actor is null || Session == null || actor.ActorType != ReluProtocol.Enum.ActorType.Player) return false;
            if (ReferenceEquals(actor, ActorRef)) return true;
            ulong id = Session.AssignedSteamID;
            return (id != 0UL && actor.steamID == id) || (Session.ActorID != 0 && actor.ActorID == Session.ActorID);
        }

        /// <summary>True when this animator moves player 2's body.</summary>
        public static bool OwnsBody(Animator animator)
        {
            if (!Active || animator == null) return false;
            var p = animator.GetComponent<Mimic.Animation.PuppetScript>();
            return p != null && IsPlayer2(p.Owner);
        }

        public static ProtoActor ActorRef => Controller != null ? Controller.Actor : null;
        public static string LastFakeSteamIDText { get; private set; }
        public static string LastName { get; private set; }

        public static string Message { get; private set; }
        public static float MessageUntil { get; private set; }

        public static void Say(string text, float seconds = 6f)
        {
            Message = text;
            MessageUntil = Time.realtimeSinceStartup + seconds;
            MelonLogger.Msg("" + text);
        }

        private static bool Hosting
        {
            get
            {
                var hub = Hub.s;
                return hub != null && hub.pdata != null && hub.vworld != null && hub.vworld.Running && hub.pdata.ClientMode == NetworkClientMode.Host;
            }
        }

        public static bool InGame => Hub.s != null && Hub.s.pdata != null && Hub.Main != null && Hub.Main.GetMyAvatar() != null;

        public static void Join(Gamepad pad = null)
        {
            if (Active || !Prefs.Enabled) return;
            if (!InGame) { Say("Get into a game first (host one or join a friend), then press again."); return; }
            if (pad == null) pad = P2Input.Candidate();
            if (pad == null) { Say(P2Input.WhyNoController(), 14f); return; }

            try
            {
                var hub = Hub.s;
                string name = string.IsNullOrWhiteSpace(Prefs.Player2Name) ? hub.pdata.MyNickName + " (2)" : Prefs.Player2Name.Trim();
                var join = new JoinServerReq
                {
                    guid = Guid.NewGuid().ToString(),
                    steamID = 0UL, // the server hands out a placeholder ID
                    nickName = name,
                    isHost = false
                };

                if (Hosting)
                {
                    _world = hub.vworld;
                    _sessions = _world._sessionManager;
                    join.clientVersion = _world.Version;
                    join.roomPassword = hub.steamInviteDispatcher != null ? hub.steamInviteDispatcher.RoomPassword : string.Empty;
                    Session = new P2Session(_sessions.GetNewSessionID(), _world._serverDispatchers, name);
                    _sessions.Add(new SessionContext(Session));
                    Session.Send(join);
                }
                else
                {
                    // Guest: reuse what player 1 used to get in (game version, lobby password, host address).
                    var nm = hub.netman2;
                    var mine = nm != null ? nm._reconnectJoinPayload as JoinServerReq : null;
                    if (nm == null || mine == null || nm.State != NetworkManagerState.Connected)
                    { Say("Player 2 can't join: player 1 is not connected to a host."); return; }
                    if (!nm.m_ServerAddrs.TryGetValue(ServerType.Game, out var addrs) || addrs.Count == 0)
                    { Say("Player 2 can't join: the host's address is unknown."); return; }
                    var addr = addrs[Mathf.Clamp(nm.m_GameServerAddrIndex, 0, addrs.Count - 1)];
                    join.clientVersion = mine.clientVersion;
                    join.roomPassword = mine.roomPassword;
                    _world = null;
                    _sessions = null;
                    Session = new P2Session(name, addr, join);
                }

                Controller = new P2Controller(Session);
                InputIsolation.Apply(pad);
                Say($"{name} is joining…  (hold Back + Start to leave)");
            }
            catch (Exception e)
            {
                MelonLogger.Error($"join failed: {e}");
                Say("Player 2 could not join – see the MelonLoader log.");
                Drop(removeFromServer: true);
            }
        }

        public static void Leave()
        {
            if (!Active) return;
            Drop(removeFromServer: true);
            Say("Player 2 left.");
        }

        /// <summary>Tear down. When the server itself is going away there is nothing to remove.</summary>
        public static void Drop(bool removeFromServer)
        {
            var session = Session;
            Session = null;
            P2Voice.Stop();
            P2Menu.Close();
            try { if (Controller != null) Controller.Unbind(); } catch { }
            Controller = null;
            if (session != null)
            {
                try { session.Close(DisconnectReason.ByClient); } catch { }
                if (removeFromServer && _sessions != null)
                {
                    try { _sessions.Remove(session.ID, DisconnectReason.ByClient); }
                    catch (Exception e) { MelonLogger.Warning($"removing player 2 from the server failed: {e.Message}"); }
                }
            }
            _world = null;
            _sessions = null;
            InputIsolation.Restore();
            SplitView.Restore();
        }

        public static void OnWorldDestroyed(VWorld world)
        {
            if (Active && world == _world) Drop(removeFromServer: false);
        }

        public static void Update()
        {
            InputIsolation.Track();
            if (Session != null && Session.AssignedSteamID != 0UL) { if (LastFakeSteamID != Session.AssignedSteamID) LastFakeSteamIDText = Session.AssignedSteamID.ToString(); LastFakeSteamID = Session.AssignedSteamID; LastName = Session.Name; }
            HandleJoinLeaveInput();
            if (!Active) return;

            var hub = Hub.s;
            VPlayer host = null;
            if (Session.IsRemote)
            {
                // Guest: player 2 only makes sense while player 1 is still connected to that host.
                if (hub == null || hub.netman2 == null || hub.netman2.State != NetworkManagerState.Connected)
                {
                    Drop(removeFromServer: false);
                    return;
                }
            }
            else
            {
                if (hub == null || hub.vworld == null || hub.vworld != _world || !_world.Running)
                {
                    Drop(removeFromServer: false);
                    return;
                }
                try
                {
                    var hostCtx = _sessions._hostSessionContext;
                    host = hostCtx != null ? hostCtx._vPlayer : null;
                }
                catch { }
            }

            Session.Update(host);
            if (Session == null) return;

            if (Session.Failed)
            {
                string why = Session.FailReason;
                Drop(removeFromServer: true);
                Say("Player 2 can't join: " + why);
                return;
            }

            ProtoActor body = null;
            if (Session.ActorID != 0 && Hub.Main != null) body = Hub.Main.GetActorByActorID(Session.ActorID);
            if (body != Controller.Actor) Controller.Bind(body);

            try { P2Menu.Update(); } catch { }
            try { Controller.Tick(); }
            catch (Exception e) { MelonLogger.Error($"controller error: {e}"); }
        }

        public static void LateUpdate()
        {
            if (!Active || Controller == null) return;
            try { Controller.LateTick(); } catch { }
        }

        private static void HandleJoinLeaveInput()
        {
            if (!Prefs.Enabled) return;
            if (Prefs.KeyDown(Prefs.JoinKey))
            {
                if (Active) Leave(); else Join();
                return;
            }
            if (!Active)
            {
                // Only react to Start while a game is actually running, so menus keep working with a pad.
                if (Prefs.StartJoins && InGame)
                {
                    var pad = P2Input.StartPressedOn();
                    if (pad != null) Join(pad);
                }
            }
            else if (P2Input.BackHeld && P2Input.StartHeld)
            {
                _leaveHold += Time.unscaledDeltaTime;
                if (_leaveHold > 1.2f) { _leaveHold = 0f; Leave(); }
            }
            else _leaveHold = 0f;
        }
    }
}
