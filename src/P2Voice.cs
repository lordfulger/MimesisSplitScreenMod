using System;
using System.Collections.Generic;
using Dissonance;
using Dissonance.Audio.Codecs.Opus;
using Dissonance.Config;
using Dissonance.Integrations.FishNet;
using Dissonance.Networking;
using Dissonance.Networking.Client;
using FishNet;
using FishNet.Connection;
using FishNet.Object;
using MelonLoader;
using Mimic.Voice;
using UnityEngine;

namespace SplitScreen
{
    /// <summary>
    /// Player 2's own voice, when a second microphone is plugged in and this PC hosts.
    ///
    /// The game's voice chat has exactly one speaker per PC. The voice server, however, runs inside the
    /// host's game, so the mod registers one more speaker there by hand: it records the second microphone,
    /// encodes it the way the voice chat does, and hands the packets to the server for the other players.
    /// A voice object carrying player 2's ids is spawned so everyone's game plays that voice from
    /// player 2's body. Nothing is played back on this PC (player 2 is in the room with you).
    /// </summary>
    internal static class P2Voice
    {
        private const string NamePrefix = "splitscreen-p2-";

        private static string _device;          // microphone in use
        private static AudioClip _clip;
        private static int _readPos;
        private static float[] _read = new float[4800];
        private static readonly List<float> _pending = new List<float>(9600);
        private static float[] _frame;
        private static readonly byte[] _encoded = new byte[2048];
        private static readonly byte[] _packet = new byte[2300];

        // Messages from a guest's copy of the mod to the host's copy travel on the voice chat's own
        // connection, marked with these four bytes (the voice chat ignores anything it does not recognise).
        internal const byte Magic0 = 0x53, Magic1 = 0x53, Magic2 = 0x50, Magic3 = 0x32; // "SSP2"
        internal const byte KindHello = 1, KindVoice = 2, KindBye = 3;
        internal const int LocalKey = -1;

        private static bool _guest;
        private static uint _sessionId;
        private static string _p1Device;
        private static float _helloAt;
        private static int _hellos;
        private static readonly List<ushort> _destIds = new List<ushort>();
        private static readonly List<ClientInfo<DissonanceFishNetConnection?>> _guestRoom = new List<ClientInfo<DissonanceFishNetConnection?>>();
        private static readonly byte[] _relay = new byte[2400];

        private static OpusEncoder _encoder;
        private static string _name;
        private static ushort _id;
        private static bool _registered;

        private static ushort _sequence;
        private static byte _channelSession;
        private static int _roomSession;
        private static bool _talking;
        private static float _quietFor;
        private static string _talkRoom;
        private static bool _talkPositional;
        private static ChannelPriority _talkPriority;

        private static float _nextTry;
        private static string _lastNote;
        private static int _sentFrames;
        private static readonly List<ClientInfo<DissonanceFishNetConnection>> _roomClients = new List<ClientInfo<DissonanceFishNetConnection>>();

        public static bool Running => _registered;

        private static void Note(string text)
        {
            if (text == _lastNote) return;
            _lastNote = text;
            MelonLogger.Msg("player 2's microphone: " + text);
        }

        public static void Tick()
        {
            try
            {
                if (!P2Manager.Active || P2Manager.Session == null || !P2Manager.Session.Joined) { Stop(); return; }
                if (!_registered)
                {
                    if (Time.unscaledTime < _nextTry) return;
                    _nextTry = Time.unscaledTime + 1f;
                    TryStart();
                    return;
                }
                var net = DissonanceFishNetComms.Instance;
                if (net == null || (_guest ? net.Client == null : net.Server == null || !VoiceHost.Has(LocalKey))) { Stop(); return; }
                if (_guest && !net.Client._peers.TryGetClientInfoByName(_name, out var still)) { _registered = false; _helloAt = -100f; return; } // host dropped us: ask again
                Pump();
            }
            catch (Exception e)
            {
                Note("stopped after an error: " + e.Message);
                MelonLogger.Warning(e.ToString());
                Stop();
                _nextTry = Time.unscaledTime + 30f;
            }
        }

        // ---- start / stop -------------------------------------------------------------------

        private static void TryStart()
        {
            string want = Prefs.Player2Microphone.Trim();
            if (want.Equals("off", StringComparison.OrdinalIgnoreCase)) { Note("turned off in the settings."); return; }

            var net = DissonanceFishNetComms.Instance;
            var comms = net != null ? net.Comms : null;
            if (net == null || comms == null || (net.Server == null && net.Client == null)) return; // voice chat not up yet

            if (_device == null)
            {
                string[] devices = Microphone.devices;
                string p1 = comms.MicrophoneName;
                if (string.IsNullOrEmpty(p1) && devices.Length > 0) p1 = devices[0]; // Unity's default is the first one
                string pick = null;
                foreach (var d in devices)
                {
                    if (d == p1 || _bad.Contains(d)) continue;
                    if (want.Length == 0 && (NotAHeadset(d) || SameHeadset(d, p1))) continue; // automatic: not a webcam or a loop-back device
                    if (want.Length == 0 || d.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) { pick = d; break; }
                }
                if (pick == null)
                {
                    _nextTry = Time.unscaledTime + 10f;
                    Note(devices.Length < 2
                        ? "no second microphone found, so player 2 has no voice. (Found: " + (devices.Length == 0 ? "none" : string.Join(", ", devices)) + ")"
                        : "none matches \"" + want + "\". Player 1 uses \"" + p1 + "\"; available: " + string.Join(", ", devices));
                    return;
                }

                var codec = net.CodecSettings;
                _encoder = null;
                foreach (FrameSize fs in new[] { VoiceSettings.Instance.FrameSize, FrameSize.Tiny, FrameSize.Small, FrameSize.Medium, FrameSize.Large })
                {
                    if (OpusEncoder.GetFrameSize(fs) != (int)codec.FrameSize) continue;
                    _encoder = new OpusEncoder(VoiceSettings.Instance.Quality, fs);
                    break;
                }
                if (_encoder == null) { Note($"the voice chat uses a format the mod cannot produce ({codec})."); return; }
                _frame = new float[(int)codec.FrameSize];

                _clip = Microphone.Start(pick, true, 2, 48000);
                if (_clip == null) { Note("could not open \"" + pick + "\"."); _encoder.Dispose(); _encoder = null; return; }
                _device = pick;
                _p1Device = p1;
                _readPos = 0;
                _pending.Clear();
                _name = NamePrefix + Guid.NewGuid().ToString("N").Substring(0, 12);
                _helloAt = -100f;
            }

            var session = P2Manager.Session;
            if (net.Server != null)
            {
                // hosting: the voice server is right here
                _guest = false;
                if (!VoiceHost.Add(LocalKey, _name, session.AssignedSteamID, session.PlayerUID)) { Note("the voice server did not accept a second speaker."); return; }
                _id = VoiceHost.IdOf(LocalKey);
                _sessionId = net.Server.SessionId;
                _registered = true;
                Note($"using \"{_device}\" (player 1 uses \"{_p1Device}\"). Player 2 now speaks as themselves; others hear them from player 2's body.");
            }
            else
            {
                // someone else hosts: ask the host's copy of this mod to add the speaker, then wait to see it appear
                _guest = true;
                var client = net.Client;
                var negotiator = client._serverNegotiator;
                if (negotiator == null || !negotiator.LocalId.HasValue) return; // player 1's own voice is not connected yet
                if (client._peers.TryGetClientInfoByName(_name, out var me) && me != null)
                {
                    _id = me.PlayerId;
                    _sessionId = negotiator.SessionId;
                    _registered = true;
                    Note($"using \"{_device}\" (player 1 uses \"{_p1Device}\"). The host added player 2 as a speaker; others hear them from player 2's body.");
                    return;
                }
                if (Time.unscaledTime >= _helloAt + 10f)
                {
                    _helloAt = Time.unscaledTime;
                    _hellos++;
                    var w = new PacketWriter(_packet);
                    w.Write(Magic0); w.Write(Magic1); w.Write(Magic2); w.Write(Magic3);
                    w.Write(KindHello);
                    w.Write(_name);
                    ulong steam = session.AssignedSteamID; long uid = session.PlayerUID;
                    w.Write((uint)(steam >> 32)); w.Write((uint)steam);
                    w.Write((uint)((ulong)uid >> 32)); w.Write((uint)(ulong)uid);
                    client.SendReliable(w.Written);
                    if (_hellos == 3) Note("the host has not answered. Player 2's voice needs this mod (0.8.1 or newer) on the host's PC too; still trying.");
                }
            }
        }

        private static readonly string[] _notHeadsets = { "stereo mix", "virtual", "streaming", "broadcast", "webcam", "camera", "cam ", "loopback", "what u hear", "cable output", "voicemeeter" };

        private static readonly HashSet<string> _bad = new HashSet<string>(); // would not record; not tried again until the game restarts

        /// <summary>One headset often shows up twice (its USB and its Bluetooth microphone): that is not a second headset.</summary>
        private static bool SameHeadset(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            a = Product(a); b = Product(b);
            int n = 0;
            while (n < a.Length && n < b.Length && char.ToLowerInvariant(a[n]) == char.ToLowerInvariant(b[n])) n++;
            return n >= 12 || (n == a.Length && n == b.Length);
        }

        private static string Product(string device)
        {
            int open = device.IndexOf('('), close = device.LastIndexOf(')');
            return open >= 0 && close > open ? device.Substring(open + 1, close - open - 1).Trim() : device.Trim();
        }

        private static bool NotAHeadset(string name)
        {
            string n = name.ToLowerInvariant();
            foreach (var w in _notHeadsets) if (n.Contains(w)) return true;
            return false;
        }

        public static void Stop()
        {
            _talking = false; _channelSession++; _roomSession++;
            if (_device == null && !_registered) return;
            try { if (_device != null) Microphone.End(_device); } catch { }
            _device = null; _clip = null;
            try
            {
                if (_guest)
                {
                    var net = DissonanceFishNetComms.Instance;
                    if (_hellos > 0 && net != null && net.Client != null)
                    {
                        var w = new PacketWriter(_packet);
                        w.Write(Magic0); w.Write(Magic1); w.Write(Magic2); w.Write(Magic3);
                        w.Write(KindBye);
                        net.Client.SendReliable(w.Written);
                    }
                }
                else VoiceHost.Remove(LocalKey);
            }
            catch { }
            _registered = false; _hellos = 0;
            try { if (_encoder != null) _encoder.Dispose(); } catch { }
            _encoder = null;
            _lastNote = null;
        }

        // ---- per frame ----------------------------------------------------------------------

        private static void Pump()
        {
            if (_clip == null) return;
            if (!Microphone.IsRecording(_device))
            {
                // unplugged or taken away: let go, and look for a microphone again
                if (_notRecordingSince < 0f) _notRecordingSince = Time.unscaledTime;
                else if (Time.unscaledTime > _notRecordingSince + 1.5f) { _notRecordingSince = -1f; _bad.Add(_device); MelonLogger.Msg("player 2's microphone: \"" + _device + "\" does not record (in use elsewhere, or the same headset as player 1's); not using it."); Stop(); }
                return;
            }
            _notRecordingSince = -1f;
            int pos = Microphone.GetPosition(_device);
            if (pos < 0) return;
            int total = _clip.samples;
            int have = pos - _readPos;
            if (have < 0) have += total;
            if (have <= 0) return;
            if (_read.Length < have) _read = new float[have];
            // read in up to two pieces (the recording buffer wraps around)
            int first = Math.Min(have, total - _readPos);
            Copy(_readPos, first, 0);
            if (have > first) Copy(0, have - first, first);
            _readPos = pos;

            // to 48 kHz if the device gave something else
            int rate = _clip.frequency;
            if (rate == 48000) for (int i = 0; i < have; i++) _pending.Add(_read[i]);
            else
            {
                int outCount = (int)((long)have * 48000 / rate);
                for (int i = 0; i < outCount; i++)
                {
                    float at = (float)i * rate / 48000f;
                    int a = Mathf.Min((int)at, have - 1), b = Mathf.Min(a + 1, have - 1);
                    _pending.Add(Mathf.Lerp(_read[a], _read[b], at - a));
                }
            }
            if (_pending.Count > 48000) _pending.RemoveRange(0, _pending.Count - 9600); // fell behind (loading): drop the backlog

            int n = _frame.Length;
            int used = 0;
            while (_pending.Count - used >= n)
            {
                _pending.CopyTo(used, _frame, 0, n);
                used += n;
                Frame();
            }
            if (used > 0) _pending.RemoveRange(0, used);
        }

        private static float _notRecordingSince = -1f;
        private static readonly float[] _piece = new float[4800];
        private static readonly Func<AudioClip, float[], int, bool> GetData = (Func<AudioClip, float[], int, bool>)Delegate.CreateDelegate(
            typeof(Func<AudioClip, float[], int, bool>), typeof(AudioClip).GetMethod("GetData", new[] { typeof(float[]), typeof(int) }));

        private static void Copy(int from, int count, int into)
        {
            // AudioClip.GetData fills a whole array, so go through a fixed piece
            int done = 0;
            while (done < count)
            {
                int take = Math.Min(_piece.Length, count - done);
                GetData(_clip, _piece, from + done); // reads a whole piece (wrapping past the end); only the first part is used
                Array.Copy(_piece, 0, _read, into + done, take);
                done += take;
            }
        }

        private static void Frame()
        {
            // is player 2 talking?
            double sum = 0;
            for (int i = 0; i < _frame.Length; i++) sum += _frame[i] * _frame[i];
            float level = Mathf.Sqrt((float)(sum / _frame.Length));
            float frameSeconds = _frame.Length / 48000f;
            bool loud = level > 0.012f;
            if (loud) _quietFor = 0f; else _quietFor += frameSeconds;

            // where may they talk? alive: with the living; dead: with the dead
            var actor = P2Manager.Actor;
            var vm = Hub.s != null ? Hub.s.voiceman : null;
            VoiceBroadcastTrigger trigger = actor == null || vm == null ? null : actor.dead ? vm.GetObserverBroadcastTrigger() : vm.GetPlayerBroadcastTrigger();
            string room = trigger != null ? trigger.RoomName : null;

            if (!_talking)
            {
                if (!loud || string.IsNullOrEmpty(room)) return;
                _talking = true;
                _talkRoom = room;
                _talkPositional = trigger.BroadcastPosition;
                _talkPriority = trigger.Priority == ChannelPriority.None ? ChannelPriority.Default : trigger.Priority;
                _encoder.Reset();
            }
            bool closing = _quietFor > 0.5f || room != _talkRoom;
            Send(closing);
            if (closing)
            {
                _talking = false;
                _channelSession++;
                _roomSession++;
            }
        }

        private static void Send(bool closing)
        {
            var net = DissonanceFishNetComms.Instance;
            _roomClients.Clear();
            _destIds.Clear();
            ushort roomId = _talkRoom.ToRoomId();
            string local = net.Comms.LocalPlayerName;
            if (_guest)
            {
                _guestRoom.Clear();
                net.Client._peers.TryGetClientsInRoom(_talkRoom, _guestRoom);
                foreach (var c in _guestRoom)
                    if (c != null && c.PlayerName != _name && c.PlayerName != local) _destIds.Add(c.PlayerId); // not back to this PC
            }
            else
            {
                net.Server._clients.TryGetClientsInRoom(_talkRoom, _roomClients);
                foreach (var c in _roomClients)
                    if (c != null && c.PlayerName != _name && c.PlayerName != local) _destIds.Add(c.PlayerId);
            }
            ArraySegment<byte> audio = _encoder.Encode(new ArraySegment<float>(_frame), new ArraySegment<byte>(_encoded));
            if (_destIds.Count > 0)
            {
                var w = new PacketWriter(_packet);
                w.WriteMagic();
                w.Write((byte)MessageTypes.VoiceData);
                w.Write(_sessionId);
                w.Write(_id);
                w.Write(VoicePacketOptions.Pack(_channelSession).Bitfield);
                w.Write(_sequence);
                w.Write((ushort)1);
                w.Write(new ChannelBitField(ChannelType.Room, _roomSession, _talkPriority, 1f, _talkPositional, closing).Bitfield);
                w.Write(roomId);
                w.Write(audio);
                ArraySegment<byte> voice = w.Written;

                // "please pass this on to these players", the same request the voice chat itself makes
                var r = new PacketWriter(_relay);
                if (_guest) { r.Write(Magic0); r.Write(Magic1); r.Write(Magic2); r.Write(Magic3); r.Write(KindVoice); }
                r.WriteMagic();
                r.Write((byte)MessageTypes.ServerRelayUnreliable);
                r.Write(_sessionId);
                int n = Math.Min(255, _destIds.Count);
                r.Write((byte)n);
                for (int i = 0; i < n; i++) r.Write(_destIds[i]);
                r.Write(voice);
                if (_guest) net.Client.SendUnreliable(r.Written);
                else VoiceHost.Relay(LocalKey, r.Written);
                if (_sentFrames++ == 0) MelonLogger.Msg($"player 2's microphone: first words sent to {_destIds.Count} other player(s) in \"{_talkRoom}\".");
            }
            _sequence++;
        }
    }

    /// <summary>
    /// Runs on whoever hosts: the extra speakers on the voice server. One for the host's own player 2,
    /// and one for each guest whose copy of the mod asks for it.
    /// </summary>
    internal static class VoiceHost
    {
        private sealed class Speaker
        {
            public DissonanceFishNetConnection Conn;
            public NetworkConnection Owner; // the guest's real connection; null for the host's own player 2
            public string Name;
            public ushort Id;
            public GameObject VoiceObject;
            public DissonanceFishNetServer Server;
            public ulong SteamID;
            public long PlayerUID;
            public float NextSpawn;
        }

        private static readonly Dictionary<int, Speaker> _speakers = new Dictionary<int, Speaker>();
        private static readonly byte[] _buf = new byte[1024];
        private static readonly List<int> _gone = new List<int>();

        public static bool Has(int key) => _speakers.TryGetValue(key, out var s) && s.Server == Server;
        public static ushort IdOf(int key) => _speakers[key].Id;
        private static DissonanceFishNetServer Server => DissonanceFishNetComms.Instance != null ? DissonanceFishNetComms.Instance.Server : null;

        public static bool Add(int key, string name, ulong steamID, long playerUID, NetworkConnection owner = null)
        {
            var server = Server;
            if (server == null || string.IsNullOrEmpty(name)) return false;
            Remove(key);
            var codec = DissonanceFishNetComms.Instance.CodecSettings;
            var sp = new Speaker { Conn = new DissonanceFishNetConnection(new NetworkConnection()), Owner = owner, Name = name, Server = server, SteamID = steamID, PlayerUID = playerUID };
            // a fresh connection object is never "active", so the server never tries to send anything to it
            sp.Conn.FishNetConnection.ClientId = -2 - _made++; // only so two speakers never compare equal
            if (sp.Conn.FishNetConnection.IsActive) return false;
            var w = new PacketWriter(_buf);
            w.WriteHandshakeRequest(name, codec);
            server.NetworkReceivedPacket(sp.Conn, w.Written);
            if (!server._clients.TryGetClientInfoByName(name, out var me) || me == null) return false;
            sp.Id = me.PlayerId;
            w = new PacketWriter(_buf);
            w.WriteClientState(server.SessionId, name, sp.Id, codec, new System.Collections.ObjectModel.ReadOnlyCollection<string>(new List<string>()));
            server.NetworkReceivedPacket(sp.Conn, w.Written); // tells every player about the new speaker
            _speakers[key] = sp;
            SpawnVoiceObject(sp);
            if (owner != null) MelonLogger.Msg($"added a voice for a guest's player 2 (connection {owner.ClientId}).");
            return true;
        }

        private static int _made;

        /// <summary>The object every player's game uses to place a voice on a body.</summary>
        private static void SpawnVoiceObject(Speaker sp)
        {
            sp.NextSpawn = Time.unscaledTime + 2f;
            ulong steamID = sp.SteamID; long playerUID = sp.PlayerUID;
            try
            {
                FishNetDissonancePlayer sample = null;
                foreach (var p in Hub.s.voiceman.Players) if (p != null) { sample = p; break; }
                if (sample == null) return; // none yet: tried again shortly
                NetworkObject prefab = InstanceFinder.NetworkManager.GetPrefab(sample.NetworkObject.PrefabId, true);
                sp.VoiceObject = UnityEngine.Object.Instantiate(prefab.gameObject);
                InstanceFinder.ServerManager.Spawn(sp.VoiceObject);
                var player = sp.VoiceObject.GetComponent<FishNetDissonancePlayer>();
                player.syncedSteamID.Value = steamID;
                player.syncedPlayerUID.Value = playerUID;
                player.syncedCommsPlayerName.Value = sp.Name;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("player 2's voice: could not attach it to player 2's body (others will still hear it): " + e.Message);
            }
        }

        public static void Relay(int key, ArraySegment<byte> packet)
        {
            if (!_speakers.TryGetValue(key, out var sp) || sp.Server != Server || Server == null) return;
            Server.NetworkReceivedPacket(sp.Conn, packet);
        }

        public static void Remove(int key)
        {
            if (!_speakers.TryGetValue(key, out var sp)) return;
            _speakers.Remove(key);
            try { if (sp.VoiceObject != null && InstanceFinder.ServerManager != null && InstanceFinder.ServerManager.Started) InstanceFinder.ServerManager.Despawn(sp.VoiceObject); } catch { }
            try { if (sp.VoiceObject != null) UnityEngine.Object.Destroy(sp.VoiceObject); } catch { }
            try { if (sp.Server != null && sp.Server == Server) sp.Server._clients.RemoveClient(sp.Conn); } catch { }
        }

        /// <summary>Forget speakers whose guest left, or all of them when the server is gone.</summary>
        public static void Tick()
        {
            if (_speakers.Count == 0) return;
            _gone.Clear();
            var server = Server;
            // the game clears voice objects away at times (a new round): put ours back
            foreach (var kv in _speakers)
                if (kv.Value.Server == server && kv.Value.VoiceObject == null && Time.unscaledTime >= kv.Value.NextSpawn) SpawnVoiceObject(kv.Value);
            foreach (var kv in _speakers)
                if (kv.Value.Server != server || (kv.Value.Owner != null && !kv.Value.Owner.IsActive)) _gone.Add(kv.Key);
            foreach (int k in _gone) Remove(k);
        }

        /// <summary>A message from a guest's copy of the mod. Returns true when it was one of ours.</summary>
        public static bool FromGuest(NetworkConnection from, ArraySegment<byte> data)
        {
            if (data.Array == null || data.Count < 5) return false;
            byte[] a = data.Array; int o = data.Offset;
            if (a[o] != P2Voice.Magic0 || a[o + 1] != P2Voice.Magic1 || a[o + 2] != P2Voice.Magic2 || a[o + 3] != P2Voice.Magic3) return false;
            try
            {
                if (from == null || !from.IsActive) return true;
                byte kind = a[o + 4];
                var rest = new ArraySegment<byte>(a, o + 5, data.Count - 5);
                if (kind == P2Voice.KindVoice) Relay(from.ClientId, rest);
                else if (kind == P2Voice.KindBye) Remove(from.ClientId);
                else if (kind == P2Voice.KindHello)
                {
                    var r = new PacketReader(rest);
                    string name = r.ReadString();
                    ulong steam = ((ulong)r.ReadUInt32() << 32) | r.ReadUInt32();
                    long uid = (long)(((ulong)r.ReadUInt32() << 32) | r.ReadUInt32());
                    if (name != null && name.StartsWith("splitscreen-p2-") && name.Length < 64) Add(from.ClientId, name, steam, uid, from);
                }
            }
            catch (Exception e) { MelonLogger.Warning("a guest's player-2 voice message could not be handled: " + e.Message); }
            return true;
        }
    }
}
