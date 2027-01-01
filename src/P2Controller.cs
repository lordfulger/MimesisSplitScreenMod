using System;
using System.Collections.Generic;
using MelonLoader;
using Mimic.Actors;
using ReluProtocol;
using ReluProtocol.C2S;
using ReluProtocol.Enum;
using UnityEngine;
using PadAction = Mimic.InputSystem.InputAction;

namespace SplitScreen
{
    /// <summary>
    /// Drives player 2's body. To the game, player 2 is an ordinary "other player"; this class
    /// moves that body from the controller and reports the movement to the server the same way
    /// the game does for its own local player.
    /// </summary>
    internal sealed class P2Controller
    {
        private readonly P2Session _session;

        private CharacterController _cc;
        private float _yaw, _pitch, _fall;
        private bool _sprinting;
        private Vector3 _expectedPos;
        private bool _hasExpected;

        // movement reporting (mirrors the game's own SendTransform)
        private Vector3? _oldPos;
        private float _oldYaw, _oldPitchEuler;
        private bool _needStop;
        private int _transId = 1;
        private float _sendTimer;

        // interaction
        private LevelObject _looking;
        private LevelObject _interacting;

        // spectating after death
        private int _spectateIndex;

        public ProtoActor Actor { get; private set; }
        public bool Driving => Actor != null && !Actor.dead;
        public LevelObject LookTarget => _looking;
        public bool Sprinting => _sprinting;
        public ProtoActor SpectateTarget { get; private set; }

        public Vector3 ViewPosition { get; private set; }
        public Quaternion ViewRotation { get; private set; } = Quaternion.identity;
        public bool HasView { get; private set; }

        public P2Controller(P2Session session)
        {
            _session = session;
            _session.Received += OnServerMessage;
        }

        public void Bind(ProtoActor actor)
        {
            Unbind();
            Actor = actor;
            if (actor == null) return;
            _yaw = actor.transform.rotation.eulerAngles.y;
            _pitch = 0f;
            _speedScale = 1f;
            _fall = 0f;
            _sprinting = false;
            _oldPos = null;
            _needStop = false;
            _hasExpected = false;
            _cc = actor.GetComponent<CharacterController>();
            // The game turns this off for the body you control yourself; do the same for player 2.
            var capsule = actor.GetComponent<CapsuleCollider>();
            if (capsule != null) capsule.enabled = false;
            if (_cc != null) _cc.enableOverlapRecovery = false;
            MelonLogger.Msg($"controlling {actor.name}.");
        }

        public void Unbind()
        {
            EndInteraction();
            Actor = null;
            _cc = null;
            _looking = null;
            SpectateTarget = null;
            HasView = false;
        }

        private void OnServerMessage(IMsg msg)
        {
            if (msg is ToggleSprintRes sprint && sprint.errorCode != MsgErrorCode.Success) _sprinting = false;
            else if (msg is MoveStartRes move && move.errorCode == MsgErrorCode.InvalidMoveType) _sprinting = false;
        }

        // ---- per frame --------------------------------------------------------

        public void Tick()
        {
            var actor = Actor;
            if (actor == null) { HasView = false; return; }
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (actor.dead)
            {
                EndInteraction();
                _looking = null;
                TickSpectate();
                return;
            }
            SpectateTarget = null;

            // Positions the server streams back for this body are not needed; we are the source.
            try { actor.moveInterpolationData.Clear(); } catch { }

            // footsteps come from the walk animation; keep it running even when no camera sees the body
            try
            {
                var anim = actor.puppet != null ? actor.puppet.anim : null;
                if (anim != null && anim.cullingMode != AnimatorCullingMode.AlwaysAnimate) anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
            catch { }

            Look(actor, dt);
            Move(actor, dt);
            Actions(actor);

            _sendTimer += dt;
            float interval = 0.1f;
            try { interval = 1f / Mathf.Max(1f, Hub.s.gameConfig.playerActor.sendPositionFrequency); } catch { }
            if (_sendTimer >= interval)
            {
                _sendTimer = 0f;
                SendTransform(actor, interval);
            }
        }

        /// <summary>After everything has animated: where player 2's eyes are.</summary>
        public void LateTick()
        {
            var actor = Actor;
            if (actor == null) { HasView = false; return; }
            if (actor.dead)
            {
                var t = SpectateTarget != null ? SpectateTarget : actor;
                var root = t.FpvCameraRoot != null ? t.FpvCameraRoot : t.transform;
                ViewPosition = root.position;
                ViewRotation = t == actor ? Quaternion.Euler(_pitch, _yaw, 0f) : root.rotation;
                HasView = true;
                return;
            }
            // If the game itself moved the body this frame (teleport, tram, cutscene), make the
            // physics capsule adopt that position; otherwise our next step would undo the move.
            if (_hasExpected && _cc != null && _cc.enabled && (actor.transform.position - _expectedPos).sqrMagnitude > 0.01f)
                Physics.SyncTransforms();

            var eye = actor.FpvCameraRoot != null ? actor.FpvCameraRoot : actor.transform;
            ViewPosition = eye.position;
            ViewRotation = Quaternion.Euler(_pitch, _yaw, 0f);
            HasView = true;
        }

        private void Look(ProtoActor actor, float dt)
        {
            Vector2 look = P2GameHud.WheelOpen ? Vector2.zero : P2Input.Look; // the stick aims the emote wheel while it is open
            _yaw = Mathf.Repeat(_yaw + look.x * Prefs.LookSpeedX * dt, 360f);
            float dy = look.y * Prefs.LookSpeedY * dt * (Prefs.InvertY ? -1f : 1f);
            _pitch = Mathf.Clamp(_pitch - dy, -80f, 80f);

            // Something other than us turned the body (teleport, cutscene): follow it.
            float bodyYaw = actor.transform.rotation.eulerAngles.y;
            if (_hasExpected && (actor.transform.position - _expectedPos).sqrMagnitude > 0.01f) _yaw = bodyYaw;

            actor.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            if (actor.camRoot != null) actor.camRoot.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
            try
            {
                if (actor._remoteRotationReceiver != null)
                    actor._remoteRotationReceiver.ApplyRotationImmediately(_yaw, Mathf.Repeat(_pitch, 360f));
            }
            catch { }
        }

        private void Move(ProtoActor actor, float dt)
        {
            if (_hasExpected && (actor.transform.position - _expectedPos).sqrMagnitude > 0.01f)
            {
                // The server or the game moved the body; start reporting from the new spot.
                _oldPos = null;
                _fall = 0f;
                // Pulled back a short way right after moving: the host judged us too fast. Ease off.
                float pulled = (actor.transform.position - _expectedPos).magnitude;
                if (pulled < 8f && Time.time - _lastMovedAt < 0.5f && _speedScale > 0.6f)
                {
                    _speedScale = Mathf.Max(0.6f, _speedScale * 0.93f);
                    _lastEasedAt = Time.time;
                    MelonLoader.MelonLogger.Msg($"host corrected player 2's position; moving at {_speedScale:P0} of normal speed.");
                }
            }

            if (_cc == null || actor.pauseTransformSync)
            {
                _expectedPos = actor.transform.position;
                _hasExpected = true;
                return;
            }
            if (!_cc.enabled) _cc.enabled = true;

            Vector2 input = P2Input.Move;
            bool moving = input.sqrMagnitude > 0.0001f;

            if (P2Input.Pressed(PadAction.Run) && moving) SetSprint(!_sprinting);
            if (_sprinting && !moving) SetSprint(false);

            float speed = AllowedSpeed(actor) * 0.97f * _speedScale;
            if (moving) _lastMovedAt = Time.time;
            // no corrections for a while: work back up to full speed
            if (_speedScale < 1f && Time.time > _lastEasedAt + 20f) { _speedScale = Mathf.Min(1f, _speedScale + 0.02f); _lastEasedAt = Time.time - 17f; }

            bool grounded = _cc.isGrounded;
            _airTime = grounded ? 0f : _airTime + dt;
            if (grounded) _fall = Physics.gravity.y * 0.2f;
            else _fall += Physics.gravity.y * dt;

            Vector3 before = actor.transform.position;
            Vector3 horizontal = (actor.transform.forward * input.y + actor.transform.right * input.x) * speed;
            _cc.Move((horizontal + Vector3.up * _fall) * dt);
            Vector3 after = actor.transform.position;

            try
            {
                if (actor.puppet != null)
                {
                    if (grounded && !moving) actor.puppet.Stop();
                    else actor.puppet.Move((after - before) / dt, actor.walkSpeed, actor.runSpeed);
                }
            }
            catch { }

            _expectedPos = after;
            _hasExpected = true;
        }

        private float _lastEasedAt = -100f;
        private float _speedScale = 1f, _lastMovedAt = -10f, _serverWalk, _serverRun, _nextSpeedRead;

        /// <summary>
        /// The speed the host will accept. The host checks every move against its own figure for the
        /// player, and pulls them back if they go faster, so use the host's figure when we can see it.
        /// </summary>
        private float AllowedSpeed(ProtoActor actor)
        {
            if (Time.time >= _nextSpeedRead)
            {
                _nextSpeedRead = Time.time + 0.25f;
                _serverWalk = _serverRun = 0f;
                try
                {
                    var world = Hub.s != null ? Hub.s.vworld : null;
                    var room = world != null && world._vRoomManager != null ? world._vRoomManager.FindRoomByActorObjectID(actor.ActorID) : null;
                    var body = room != null ? room.FindActorByObjectID(actor.ActorID) : null;
                    var stats = body != null && body.StatControlUnit != null ? body.StatControlUnit.StatManager : null;
                    if (stats != null)
                    {
                        _serverWalk = stats.GetMoveSpeed(ActorMoveType.Walk) * 0.01f;
                        _serverRun = stats.GetMoveSpeed(ActorMoveType.Run) * 0.01f;
                    }
                }
                catch { }
            }
            float speed = _sprinting ? (_serverRun > 0.01f ? _serverRun : actor.runSpeed) : (_serverWalk > 0.01f ? _serverWalk : actor.walkSpeed);
            if (speed <= 0.01f) speed = _sprinting ? 5f : 2.5f;
            return speed;
        }

        private void SetSprint(bool on)
        {
            if (_sprinting == on) return;
            _sprinting = on;
            _session.Send(new ToggleSprintReq { isSprint = on });
        }

        // Only after a moment in the air: the host gives a falling player no walking speed at all,
        // so calling ordinary steps "falling" gets every move rejected.
        private float _airTime;
        private bool Falling => _airTime > 0.3f;

        private void SendTransform(ProtoActor actor, float interval)
        {
            Vector3 pos = actor.transform.position;
            float yaw = actor.transform.rotation.eulerAngles.y;
            float pitch = Mathf.Repeat(_pitch, 360f);

            if (!_oldPos.HasValue)
            {
                _oldPos = pos; _oldYaw = yaw; _oldPitchEuler = pitch;
                return;
            }
            Vector3 prev = _oldPos.Value;
            bool moved = Vector3.Distance(prev, pos) > 0.01f;
            bool rotated = Mathf.Abs(Mathf.DeltaAngle(_oldYaw, yaw)) > 1f || Mathf.Abs(Mathf.DeltaAngle(_oldPitchEuler, pitch)) > 1f;

            if (moved || rotated)
            {
                if (actor.pauseTransformSync)
                {
                    SendStop(actor);
                    return;
                }
                if (!moved)
                {
                    _session.Send(new ChangeViewPointReq { pitch = pitch, angle = yaw });
                }
                else
                {
                    _session.Send(new MoveStartReq
                    {
                        transID = _transId++,
                        actorMoveType = Falling ? ActorMoveType.FallDown : (_sprinting ? ActorMoveType.Run : ActorMoveType.Walk),
                        basePositionPrev = Pos(prev, pitch, _oldYaw),
                        basePositionCurr = Pos(pos, pitch, yaw),
                        basePositionFuture = Pos(pos + (pos - prev), pitch, yaw),
                        futureTime = (int)(interval * 1000f),
                        targetActorID = 0,
                        pitch = pitch
                    });
                    _needStop = true;
                }
            }
            else
            {
                SendStop(actor);
            }
            _oldPos = pos; _oldYaw = yaw; _oldPitchEuler = pitch;
        }

        private void SendStop(ProtoActor actor)
        {
            if (!_needStop || !_oldPos.HasValue) return;
            var p = Pos(_oldPos.Value, Mathf.Repeat(_pitch, 360f), _oldYaw);
            _session.Send(new MoveStopReq { actorMoveType = ActorMoveType.None, prevPos = p, currentPos = p });
            _needStop = false;
        }

        private static PosWithRot Pos(Vector3 v, float pitch, float yaw)
        {
            return new PosWithRot { x = v.x, y = v.y, z = v.z, pitch = pitch, yaw = yaw };
        }

        // ---- actions ----------------------------------------------------------

        private void Actions(ProtoActor actor)
        {
            var main = Hub.Main;
            if (main == null) return;

            // What is player 2 looking at?
            LevelObject picked = null;
            try
            {
                var helper = main.interactObjectHelper;
                float reach = main.gameConfig.playerActor.maxMapObjectInteractionDistance;
                var eye = actor.FpvCameraRoot != null ? actor.FpvCameraRoot.position : actor.transform.position + Vector3.up * 1.6f;
                Vector3 dir = Quaternion.Euler(_pitch, _yaw, 0f) * Vector3.forward;
                if (helper != null) LevelObjectUtility.TryPick4(helper.levelObjectTiles, eye, dir, reach, out picked);
            }
            catch { picked = null; }
            if (picked != _looking && _interacting != null && _interacting != picked) EndInteraction();
            _looking = picked;

            using (P2Context.Enter(actAsAvatar: true))
            {
                try
                {
                    if (P2Input.Pressed(PadAction.Interact))
                    {
                        if (actor.inventory != null && actor.inventory.IsScrapMotionPlaying()) actor.inventory.SendEndScrapMotion();
                        if (_looking != null && _looking.gameObject.activeInHierarchy && _looking.TryInteract(actor)) _interacting = _looking;
                    }
                    else if (P2Input.Released(PadAction.Interact)) EndInteractionInContext();
                }
                catch (Exception e) { Warn("interact", e); }
                try { actor.ProcessFireKey(); } catch (Exception e) { Warn("use item", e); }
                try { actor.ProcessReloadKey(); } catch (Exception e) { Warn("reload", e); }
                try { actor.ProcessDropKey(); } catch (Exception e) { Warn("drop", e); }
                try { if (actor.fakeJumper != null) actor.fakeJumper.TryStartJumpByInput(); } catch (Exception e) { Warn("jump", e); }
                try
                {
                    if (actor.inventory != null)
                    {
                        if (P2Input.Pressed(PadAction.UI_PREV)) { EndInteractionInContext(); actor.inventory.SelectPreviousSlot(); }
                        if (P2Input.Pressed(PadAction.UI_NEXT)) { EndInteractionInContext(); actor.inventory.SelectNextSlot(); }
                    }
                }
                catch (Exception e) { Warn("slot", e); }
                try { Emotes(actor); } catch (Exception e) { Warn("emote", e); }
                try { Lever(actor); } catch (Exception e) { Warn("lever", e); }
            }
        }

        private NewTramLeverLevelObject _lever;
        private float _leverAt;

        /// <summary>Player 2 started holding the tram lever; depart when the hold time is up.</summary>
        public void HoldLever(NewTramLeverLevelObject lever, float at) { _lever = lever; _leverAt = at; }

        private void Lever(ProtoActor actor)
        {
            if (_lever == null) return;
            if (_lever.CurrentState != NewTramLeverState.Opening || _lever._leverControlActorID != actor.ActorID) { _lever = null; return; }
            if (Time.time < _leverAt) return;
            var lever = _lever;
            _lever = null;
            lever.RequestStateChange(NewTramLeverState.Open);
        }

        private int _emoteIndex = -1;
        private float _emoteActionsAt;
        private List<Mimic.InputSystem.InputAction> _emoteActions;

        /// <summary>
        /// Hold D-pad Down for the game's emote wheel, aim with the right stick, let go to play.
        /// D-pad Left / Right steps through the emotes without the wheel. Moving or jumping ends one.
        /// </summary>
        private void Emotes(ProtoActor actor)
        {
            var pad = P2Input.Pad;
            var player = actor.emotePlayer;
            if (pad == null || player == null) return;
            bool playing = actor.puppet != null && actor.puppet.IsEmotePlaying;
            if (playing && (pad.leftStick.ReadValue().sqrMagnitude > 0.25f || P2Input.Pressed(PadAction.Jump)))
            {
                player.StopEmote();
                return;
            }
            if (Hub.s == null || Hub.s.tableman == null || Hub.s.tableman.emote == null) return;
            if (_emoteActions == null || Time.unscaledTime >= _emoteActionsAt) { _emoteActions = Hub.s.tableman.emote.CollectInputActionList(); _emoteActionsAt = Time.unscaledTime + 5f; }
            var actions = _emoteActions;
            if (actions == null || actions.Count == 0) return;

            if (P2Menu.Open) return; // the D-pad is driving their menu
            int pick = -1;
            if (P2GameHud.HasWheel)
            {
                if (pad.dpad.down.isPressed && !P2GameHud.WheelOpen) P2GameHud.OpenWheel();
                if (P2GameHud.WheelOpen)
                {
                    P2GameHud.AimWheel(pad.rightStick.ReadValue());
                    if (!pad.dpad.down.isPressed) pick = P2GameHud.CloseWheel();
                }
            }
            int step = pad.dpad.right.wasPressedThisFrame ? 1 : pad.dpad.left.wasPressedThisFrame ? -1 : 0;
            if (step != 0) pick = _emoteIndex = ((_emoteIndex + step) % actions.Count + actions.Count) % actions.Count;
            if (pick < 0 || pick >= actions.Count) return;
            if (player.IsEmoteDisabledByHandheldItem())
            {
                Hub.s.tableman.uiprefabs.ShowTimerDialog("ToastIngame", 0f, Hub.GetL10NText("STRING_DO_NOT_EMOTE"));
                return;
            }
            _emoteIndex = pick;
            if (Hub.s.tableman.emote.TryGetEmote(actions[pick], out MMEmoteTable.Emote emote) && emote != null)
                player.SendStartEmote(emote.emoteMasterID);
        }

        private void EndInteraction()
        {
            if (_interacting == null) return;
            using (P2Context.Enter(actAsAvatar: true)) EndInteractionInContext();
        }

        private void EndInteractionInContext()
        {
            var lo = _interacting;
            _interacting = null;
            if (lo == null || Actor == null) return;
            try { lo.TryInteractEnd(Actor); } catch (Exception e) { Warn("interact end", e); }
        }

        private static readonly Dictionary<string, float> _lastWarn = new Dictionary<string, float>();

        private static void Try(string what, Action action)
        {
            try { action(); } catch (Exception e) { Warn(what, e); }
        }

        private static void Warn(string what, Exception e)
        {
            // Same failure every frame would flood the log; once every few seconds is enough to diagnose.
            float now = Time.realtimeSinceStartup;
            if (_lastWarn.TryGetValue(what, out float t) && now - t < 5f) return;
            _lastWarn[what] = now;
            MelonLogger.Warning($"player 2 '{what}' failed: {e}");
        }

        // ---- spectating -------------------------------------------------------

        private readonly List<ProtoActor> _alive = new List<ProtoActor>();
        private float _aliveAt;

        private void TickSpectate()
        {
            var main = Hub.Main;
            if (main == null) { SpectateTarget = null; return; }
            var alive = _alive;
            if (Time.unscaledTime >= _aliveAt)
            {
                _aliveAt = Time.unscaledTime + 0.25f;
                alive.Clear();
                foreach (var p in main.GetAllPlayers())
                    if (p != null && !p.dead && p != Actor) alive.Add(p);
            }
            else alive.RemoveAll(p => p == null || p.dead);
            if (alive.Count == 0)
            {
                SpectateTarget = null;
                Vector2 look = P2Input.Look;
                _yaw = Mathf.Repeat(_yaw + look.x * Prefs.LookSpeedX * Time.deltaTime, 360f);
                return;
            }
            if (P2Input.Pressed(PadAction.NextSpectatorTarget)) _spectateIndex++;
            if (P2Input.Pressed(PadAction.PreviousSpectatorTarget)) _spectateIndex--;
            _spectateIndex = ((_spectateIndex % alive.Count) + alive.Count) % alive.Count;
            SpectateTarget = alive[_spectateIndex];
        }
    }
}
