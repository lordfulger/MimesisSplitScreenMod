using HarmonyLib;
using Mimic.Actors;
using Mimic.Character;
using MelonLoader;
using Mimic.InputSystem;
using ReluNetwork.ConstEnum;
using ReluProtocol;
using UnityEngine;
using UnityEngine.InputSystem;
using PadAction = Mimic.InputSystem.InputAction;
using GameDevice = Mimic.InputSystem.InputDevice;

namespace SplitScreen
{
    // ---- packets sent on player 2's behalf leave on player 2's session ----------

    [HarmonyPatch(typeof(NetworkManagerV2), "Send", typeof(IMsg))]
    internal static class Patch_Send
    {
        private static bool Prefix(IMsg msg, ref SendResult __result)
        {
            if (!P2Context.Active) return true;
            var session = P2Manager.Session;
            if (session == null) return true;
            __result = session.Send(msg);
            return false;
        }
    }

    // ---- input: player 2's actions read the controller ---------------------------

    [HarmonyPatch(typeof(InputManager), nameof(InputManager.isPressed))]
    internal static class Patch_IsPressed
    {
        private static bool Prefix(PadAction action, ref bool __result)
        {
            if (!P2Context.Active) return true;
            __result = P2Input.Held(action);
            return false;
        }
    }

    [HarmonyPatch(typeof(InputManager), nameof(InputManager.wasPressedThisFrame))]
    internal static class Patch_WasPressed
    {
        private static bool Prefix(PadAction action, ref bool __result)
        {
            if (!P2Context.Active) return true;
            __result = P2Input.Pressed(action);
            return false;
        }
    }

    [HarmonyPatch(typeof(InputManager), nameof(InputManager.wasRelesedThisFrame))]
    internal static class Patch_WasReleased
    {
        private static bool Prefix(PadAction action, ref bool __result)
        {
            if (!P2Context.Active) return true;
            __result = P2Input.Released(action);
            return false;
        }
    }

    // ---- input: player 1 stops hearing the controller ------------------------------

    [HarmonyPatch(typeof(InputManager), nameof(InputManager.RefreshInputAssign))]
    internal static class Patch_RefreshInputAssign
    {
        private static void Postfix() { InputIsolation.Narrow(); }
    }

    [HarmonyPatch(typeof(InputManager), nameof(InputManager.lastInputDevice), MethodType.Setter)]
    internal static class Patch_LastInputDevice
    {
        private static bool Prefix(GameDevice value)
        {
            // While split, only the mod decides whether player 1 is on a controller.
            return !(InputIsolation.Applied && value == GameDevice.Gamepad && !InputIsolation.SettingDevice);
        }
    }

    [HarmonyPatch(typeof(InputManager), "Update")]
    internal static class Patch_InputUpdate
    {
        private static void Postfix(InputManager __instance) { InputIsolation.AfterGameInput(__instance); }
    }

    [HarmonyPatch(typeof(Hub), nameof(Hub.GetGamepad))]
    internal static class Patch_GetGamepad
    {
        private static void Postfix(ref Gamepad __result)
        {
            if (!InputIsolation.Applied) return;
            __result = P2Context.Active ? InputIsolation.P2Pad : InputIsolation.P1Pad;
        }
    }

    // ---- player 2's body ---------------------------------------------------------

    /// <summary>The mod moves player 2's body itself; don't also slide it toward network positions.</summary>
    [HarmonyPatch(typeof(ProtoActor), "TransformInterpolation")]
    internal static class Patch_TransformInterpolation
    {
        private static bool Prefix(ProtoActor __instance)
        {
            var ctl = P2Manager.Controller;
            return ctl == null || !ReferenceEquals(ctl.Actor, __instance) || !ctl.Driving;
        }
    }

    /// <summary>Some game code only runs for "my avatar"; let it run for player 2 while acting for them.</summary>
    [HarmonyPatch(typeof(ProtoActor), nameof(ProtoActor.AmIAvatar))]
    internal static class Patch_AmIAvatar
    {
        private static void Postfix(ProtoActor __instance, ref bool __result)
        {
            if (!__result && P2Context.ActAsAvatar && P2Manager.Actor == __instance) __result = true;
        }
    }

    // ---- player 1 keeps aiming with the middle of their own half ---------------------

    /// <summary>
    /// The game finds what player 1 looks at by casting from the centre of the whole screen,
    /// which is now the edge of their half. Give the camera the full screen for that one calculation.
    /// </summary>
    [HarmonyPatch(typeof(GameMainBase.LevelObjectHelper), nameof(GameMainBase.LevelObjectHelper.Step))]
    internal static class Patch_LookTarget
    {
        private static void Prefix(out Rect? __state)
        {
            __state = null;
            if (!SplitView.Splitting) return;
            var cam = Camera.main;
            if (cam == null) return;
            __state = cam.rect;
            cam.rect = new Rect(0f, 0f, 1f, 1f);
        }

        private static void Finalizer(Rect? __state)
        {
            if (!__state.HasValue) return;
            var cam = Camera.main;
            if (cam != null) cam.rect = __state.Value;
        }
    }

    // ---- misc ------------------------------------------------------------------------

    /// <summary>Player 2 has no Steam account; show the chosen name instead of asking Steam.</summary>
    [HarmonyPatch(typeof(GameMainBase), nameof(GameMainBase.ResolveNickName), typeof(string), typeof(string))]
    internal static class Patch_ResolveNickName
    {
        private static bool Prefix(string steamID, ref string __result)
        {
            ulong fake = P2Manager.LastFakeSteamID;
            if (fake == 0UL || string.IsNullOrEmpty(P2Manager.LastName) || steamID != P2Manager.LastFakeSteamIDText) return true;
            __result = P2Manager.LastName;
            return false;
        }
    }

    /// <summary>The game lists the rooms to draw around player 1; add the rooms around player 2.</summary>
    [HarmonyPatch(typeof(DunGen.AdjacentRoomCulling), "UpdateVisibleTiles")]
    internal static class Patch_VisibleRooms
    {
        private static void Postfix(DunGen.AdjacentRoomCulling __instance)
        {
            try { SplitView.AddPlayer2Rooms(__instance); } catch { }
        }
    }

    /// <summary>
    /// Pop-ups raised by something player 2 did go to player 2's part of the screen, not player 1's.
    /// Announcements meant for the whole crew show on both.
    /// </summary>
    [HarmonyPatch(typeof(UIManager), nameof(UIManager.ShowTimerDialog), typeof(string), typeof(GameObject), typeof(bool), typeof(float), typeof(eUIHeight), typeof(object[]))]
    internal static class Patch_Toast
    {
        private static bool Prefix(string id, GameObject prefab, float overrideDurationSec, object[] parameters)
        {
            try
            {
                if (!SplitView.Splitting) return true;
                bool forP2 = P2Context.Active;
                bool everyone = id == "PlayMessage" || id == "GameObjective";
                if (forP2 || everyone) P2GameHud.ShowToast(prefab, overrideDurationSec, parameters);
                return !forP2 || everyone; // crew-wide messages still show for player 1
            }
            catch { return true; }
        }
    }

    /// <summary>
    /// The game's emote wheel reads the mouse as if its menu covered the whole screen, and reads
    /// whichever controller moved last. While split, point it at player 1's own half and controller.
    /// </summary>
    [HarmonyPatch(typeof(UIPrefab_GamepadEmote), "TryGetSelectionDirection")]
    internal static class Patch_EmoteWheelAim
    {
        private static bool Prefix(UIPrefab_GamepadEmote __instance, bool isKBM, ref Vector2 direction, ref float deadzone, ref bool __result)
        {
            try
            {
                if (!SplitView.Splitting || !__instance.enabled) return true;
                if (!isKBM)
                {
                    var pad = InputIsolation.P1Pad;
                    direction = pad != null ? pad.rightStick.ReadValue() : Vector2.zero;
                    deadzone = 0.3f;
                    __result = pad != null;
                    return false;
                }
                var mouse = UnityEngine.InputSystem.Mouse.current;
                var canvas = __instance.GetComponentInParent<Canvas>();
                if (mouse == null || canvas == null) return true;
                canvas = canvas.rootCanvas;
                Camera cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                RectTransformUtility.ScreenPointToLocalPointInRectangle(__instance.transform as RectTransform, mouse.position.ReadValue(), cam, out var local);
                direction = local;
                deadzone = __instance.mouseDeadzonePx; // already in the menu's own units
                __result = true;
                return false;
            }
            catch { return true; }
        }
    }

    // ---- things player 2 operates treat player 2 as "the player who did it" ---------------

    /// <summary>
    /// When an object (lever, door, vending machine, switch...) changes because of a player, the game
    /// does the follow-up only if that player is the local one. Make that true for player 2's actions.
    /// </summary>
    [HarmonyPatch(typeof(GameMainBase.LevelObjectHelper), nameof(GameMainBase.LevelObjectHelper.OnChangeLevelObjectStateSig))]
    internal static class Patch_ObjectChanged
    {
        private static void Prefix(UseLevelObjectSig packet, out P2Context.Scope? __state)
        {
            __state = null;
            try
            {
                var p2 = P2Manager.Actor;
                if (p2 == null || packet == null || packet.actorID != p2.ActorID) return;
                // not the radio transmitter: "the local player" there switches on this PC's (player 1's) microphone
                if (packet.changedLevelObject != null && Hub.s.dynamicDataMan.GetAllLevelObjects(excludeClientOnly: false)
                        .TryGetValue(packet.changedLevelObject.levelObjectID, out LevelObject lo) && (lo is TransmitterLevelObject || lo is VendingMachineLevelObject)) return; // the shop plays its sound from this message only for other players
                __state = P2Context.Enter(actAsAvatar: true);
                P2Context.AnswerAsPlayer2 = true;
            }
            catch { }
        }

        private static void Finalizer(P2Context.Scope? __state)
        {
            if (!__state.HasValue) return;
            P2Context.AnswerAsPlayer2 = false;
            __state.Value.Dispose();
        }
    }

    [HarmonyPatch(typeof(GameMainBase), nameof(GameMainBase.GetMyAvatar))]
    internal static class Patch_GetMyAvatar
    {
        private static void Postfix(ref ProtoActor __result)
        {
            if (!P2Context.AnswerAsPlayer2) return;
            var p2 = P2Manager.Actor;
            if (p2 != null) __result = p2;
        }
    }

    /// <summary>
    /// The tram lever counts down while it is held and then asks the host to depart. That request has
    /// to come from the player holding it, so the mod sends it for player 2 instead of the game's own
    /// timer (which would send it as player 1).
    /// </summary>
    [HarmonyPatch(typeof(NewTramLeverLevelObject), nameof(NewTramLeverLevelObject.OnChangeLevelObjectStateSig))]
    internal static class Patch_TramLever
    {
        private static void Postfix(NewTramLeverLevelObject __instance, int actorId, int currentState)
        {
            try
            {
                var p2 = P2Manager.Actor;
                var ctl = P2Manager.Controller;
                if (p2 == null || ctl == null || actorId != p2.ActorID) return;
                if (currentState == 1 && __instance.CurrentState == NewTramLeverState.Opening)
                {
                    __instance._ctsForDuration?.Cancel(); // the game's own countdown
                    ctl.HoldLever(__instance, Time.time + __instance.CurrentOpeningDuration);
                }
                else ctl.HoldLever(null, 0f);
            }
            catch (System.Exception e) { MelonLoader.MelonLogger.Warning($"tram lever for player 2: {e.Message}"); }
        }
    }

    /// <summary>
    /// Doors, building entrances, switches and so on play a short animation and only then ask the host
    /// to act. By then the game has forgotten who pressed, and asked as player 1 (so player 1 was the
    /// one sent through the door). Ask as player 2 when player 2 pressed.
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_ObjectAction
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var t in typeof(StaticLevelObject).Assembly.GetTypes())
            {
                if (!typeof(StaticLevelObject).IsAssignableFrom(t)) continue;
                var m = t.GetMethod("TriggerAction", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly,
                    null, new[] { typeof(ProtoActor), typeof(int) }, null);
                if (m != null && !m.IsAbstract) yield return m;
            }
        }

        private static void Prefix(ProtoActor protoActor, out P2Context.Scope? __state)
        {
            __state = null;
            var p2 = P2Manager.Actor;
            if (p2 != null && protoActor == p2) __state = P2Context.Enter(actAsAvatar: true);
        }

        private static void Finalizer(P2Context.Scope? __state)
        {
            if (__state.HasValue) __state.Value.Dispose();
        }
    }

    /// <summary>Which scenery is drawn (outdoors or the building's inside) follows player 1 only; the mod adds player 2's.</summary>
    [HarmonyPatch(typeof(GamePlayScene), nameof(GamePlayScene.MoveToIndoorOrOutdoor))]
    internal static class Patch_AreaSwitch
    {
        private static bool Prefix() => !P2Context.Active;
    }

    [HarmonyPatch(typeof(GamePlayScene), nameof(GamePlayScene.SwitchToIndoorOrOutdoorRenderables))]
    internal static class Patch_AreaSwitched
    {
        private static void Postfix() => SplitView.AreaSwitched();
    }

    // ---- player 2 hears the sounds they make -------------------------------------------

    [HarmonyPatch(typeof(Mimic.Audio.AudioManager), nameof(Mimic.Audio.AudioManager.PlaySfx), typeof(string), typeof(Transform))]
    internal static class Patch_Sound1 { private static void Prefix(ref Transform parent) => P2Sound.Map(ref parent); }

    [HarmonyPatch(typeof(Mimic.Audio.AudioManager), nameof(Mimic.Audio.AudioManager.PlaySfxTransform))]
    internal static class Patch_Sound2 { private static void Prefix(ref Transform parent) => P2Sound.Map(ref parent); }

    [HarmonyPatch(typeof(Mimic.Audio.AudioManager), nameof(Mimic.Audio.AudioManager.PlaySfxAtTransform))]
    internal static class Patch_Sound3 { private static void Prefix(ref Transform parent) => P2Sound.Map(ref parent); }

    [HarmonyPatch(typeof(Mimic.Audio.AudioManager), nameof(Mimic.Audio.AudioManager.StopSfxTransform), typeof(Transform))]
    internal static class Patch_Sound4 { private static void Prefix(ref Transform parent) => P2Sound.Map(ref parent, false); }

    [HarmonyPatch(typeof(Mimic.Audio.AudioManager), nameof(Mimic.Audio.AudioManager.StopSfxTransform), typeof(string), typeof(Transform))]
    internal static class Patch_Sound5 { private static void Prefix(ref Transform parent) => P2Sound.Map(ref parent, false); }

    [HarmonyPatch(typeof(Mimic.Audio.AudioManager), nameof(Mimic.Audio.AudioManager.PlaySfx), typeof(string), typeof(Vector3))]
    internal static class Patch_Sound6 { private static void Prefix(ref Vector3 position) => P2Sound.Map(ref position); }

    [HarmonyPatch(typeof(LegacyAudioManager), nameof(LegacyAudioManager.Play), typeof(string), typeof(AudioSource))]
    internal static class Patch_Sound8 { private static void Prefix(AudioSource source) => P2Sound.Flatten(source); }

    [HarmonyPatch(typeof(Mimic.Audio.AudioManager), nameof(Mimic.Audio.AudioManager.PlaySfxAtPosition))]
    internal static class Patch_Sound7 { private static void Prefix(ref Vector3 position) => P2Sound.Map(ref position); }

    /// <summary>
    /// The game tidies away voice objects whose owner has left. Player 2's voice object has no owner by
    /// design, so tell the game it is not an orphan.
    /// </summary>
    [HarmonyPatch(typeof(Mimic.Voice.SpeechSystem.SpeechEventArchive), "get_IsOwnerDisconnected")]
    internal static class Patch_VoiceOrphan
    {
        private static void Postfix(Mimic.Voice.SpeechSystem.SpeechEventArchive __instance, ref bool __result)
        {
            if (!__result) return;
            try
            {
                var player = __instance.GetComponent<Mimic.Voice.FishNetDissonancePlayer>();
                string name = player != null ? player.syncedCommsPlayerName.Value : null;
                if (name != null && name.StartsWith("splitscreen-p2-")) __result = false;
            }
            catch { }
        }
    }

    /// <summary>
    /// Timers the game runs on a body (letting go of the beeper or walkie-talkie, ending the pick-up
    /// motion) send their message as "the local player". On player 2's body, send as player 2.
    /// </summary>
    [HarmonyPatch]
    internal static class Patch_BodyTimers
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ProtoActor), "EndBeeperTransmitIfReleased");
            yield return AccessTools.Method(typeof(ProtoActor), "ReleaseCommOccupy");
        }

        private static void Prefix(ProtoActor __instance, out P2Context.Scope? __state)
        {
            __state = null;
            if (ReferenceEquals(__instance, P2Manager.ActorRef)) __state = P2Context.Enter(actAsAvatar: true);
        }

        private static void Finalizer(P2Context.Scope? __state) { if (__state.HasValue) __state.Value.Dispose(); }
    }

    [HarmonyPatch(typeof(ProtoActor.Inventory), "SendEndScrapMotion")]
    internal static class Patch_ScrapMotionEnd
    {
        private static void Prefix(ProtoActor.Inventory __instance, out P2Context.Scope? __state)
        {
            __state = null;
            if (ReferenceEquals(__instance.owner, P2Manager.ActorRef) && P2Manager.ActorRef != null) __state = P2Context.Enter(actAsAvatar: true);
        }

        private static void Finalizer(P2Context.Scope? __state) { if (__state.HasValue) __state.Value.Dispose(); }
    }

    /// <summary>The map lever: after the hold time the game asks the host to roll; ask as player 2 when player 2 holds it.</summary>
    [HarmonyPatch(typeof(MapRerollLevelObject), "RequestStateChange")]
    internal static class Patch_MapLever
    {
        private static void Prefix(MapRerollLevelObject __instance, out P2Context.Scope? __state)
        {
            __state = null;
            var p2 = P2Manager.ActorRef;
            if (p2 != null && __instance.State == 1 && __instance._rerollControlActorID == p2.ActorID) __state = P2Context.Enter(actAsAvatar: true);
        }

        private static void Finalizer(P2Context.Scope? __state) { if (__state.HasValue) __state.Value.Dispose(); }
    }

    /// <summary>The recording toy records this PC's one microphone as player 1; not for player 2.</summary>
    [HarmonyPatch(typeof(RecordingDog), nameof(RecordingDog.StartRecording))]
    internal static class Patch_RecordingToy
    {
        private static bool Prefix() => !P2Context.Active;
    }

    /// <summary>
    /// The game switches lamps off when player 1's camera is far from them. While the screen is split,
    /// keep a lamp on when it is close to either player.
    /// </summary>
    [HarmonyPatch(typeof(FS_Atmo.LightOptimize), "Update")]
    internal static class Patch_LampDistance
    {
        private static bool Prefix(FS_Atmo.LightOptimize __instance)
        {
            try
            {
                if (!SplitView.Splitting) return true;
                var ctl = P2Manager.Controller;
                var light = __instance.Lightcomponent;
                var cam = __instance.MainCamera;
                if (ctl == null || !ctl.HasView || light == null || cam == null || __instance.DistanceFromObject == null) return true;
                Vector3 at = __instance.DistanceFromObject.transform.position;
                bool on = Near(__instance, cam.transform.position, at) || Near(__instance, ctl.ViewPosition, at);
                if (light.enabled != on) light.enabled = on;
                return false;
            }
            catch { return true; }
        }

        private static bool Near(FS_Atmo.LightOptimize o, Vector3 eye, Vector3 at)
        {
            if (o.UseFloorHeight && (o.FloorHeight <= eye.y - 2f || o.FloorHeight >= eye.y + 2f)) return false;
            return (eye - at).sqrMagnitude < o.VisibilityDistance * o.VisibilityDistance;
        }
    }

    // ---- baked light: the engine keeps light-probe data loaded around "the camera" and throws out
    // what is far from it. With two cameras in different places each one evicts the other's data, so
    // the second picture has no baked light. Rate every piece of data by the nearer of the two players.

    [HarmonyPatch(typeof(UnityEngine.Rendering.ProbeReferenceVolume), nameof(UnityEngine.Rendering.ProbeReferenceVolume.UpdateCellStreaming),
        new[] { typeof(UnityEngine.Rendering.CommandBuffer), typeof(Camera), typeof(UnityEngine.Rendering.ProbeVolumesOptions) })]
    internal static class Patch_ProbeStreaming
    {
        public static bool Active;
        public static Vector3 OtherDelta, OtherDirection;

        private static void Prefix(UnityEngine.Rendering.ProbeReferenceVolume __instance, Camera camera)
        {
            Active = false;
            try
            {
                var other = SplitView.OtherCamera(camera);
                if (other == null) return;
                float brick = __instance.MaxBrickSize();
                if (brick <= 0f) return;
                OtherDelta = (other.transform.position - camera.transform.position) / brick;
                OtherDirection = other.transform.forward;
                Active = true;
            }
            catch { }
        }

        private static void Finalizer() { Active = false; }
    }

    [HarmonyPatch(typeof(UnityEngine.Rendering.ProbeReferenceVolume), "ComputeCellStreamingScore")]
    internal static class Patch_ProbeScore
    {
        private static void Postfix(UnityEngine.Rendering.ProbeReferenceVolume.Cell cell, Vector3 cameraPosition)
        {
            if (!Patch_ProbeStreaming.Active) return;
            Vector3 from = cameraPosition + Patch_ProbeStreaming.OtherDelta;
            Vector3 at = cell.desc.position;
            float score = Vector3.Distance(from, at) * (2f - Vector3.Dot(Patch_ProbeStreaming.OtherDirection, (at - from).normalized));
            if (score < cell.streamingInfo.streamingScore) cell.streamingInfo.streamingScore = score;
        }
    }

    // ---- being hit: the flash, the shake and the follow-up effects are for "the local player" ----

    [HarmonyPatch(typeof(ProtoActor), nameof(ProtoActor.PlaySkillHitEffect))]
    internal static class Patch_HitEffect
    {
        private static void Prefix(ProtoActor __instance, bool playAnimation, out P2Context.Scope? __state)
        {
            __state = null;
            if (!ReferenceEquals(__instance, P2Manager.ActorRef) || __instance == null) return;
            __state = P2Context.Enter(actAsAvatar: true);
            if (playAnimation) SplitView.Shake();
        }

        private static void Finalizer(P2Context.Scope? __state) { if (__state.HasValue) __state.Value.Dispose(); }
    }

    /// <summary>Remembers which screen effects were started for player 2.</summary>
    [HarmonyPatch(typeof(ProtoActor.EffectPlayer.ScreenEffectData), "PlayEffect")]
    internal static class Patch_ScreenEffectOwner
    {
        public static readonly System.Collections.Generic.HashSet<object> ForP2 = new System.Collections.Generic.HashSet<object>();

        private static void Prefix(object __instance, ProtoActor actor)
        {
            if (actor != null && ReferenceEquals(actor, P2Manager.ActorRef)) ForP2.Add(__instance);
            else if (ForP2.Count > 0) ForP2.Remove(__instance); // these objects are reused
        }
    }

    /// <summary>The later steps of a screen effect (it runs over several frames) stay player 2's.</summary>
    [HarmonyPatch]
    internal static class Patch_ScreenEffectSteps
    {
        private static System.Reflection.FieldInfo _data;

        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var t in typeof(ProtoActor.EffectPlayer.ScreenEffectData).GetNestedTypes(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                if (!t.Name.Contains("<PlayEffect>")) continue;
                var move = t.GetMethod("MoveNext", all);
                System.Reflection.FieldInfo data = null;
                foreach (var f in t.GetFields(all)) if (f.FieldType == typeof(ProtoActor.EffectPlayer.ScreenEffectData)) { data = f; break; }
                if (move == null || data == null) continue;
                _data = data;
                yield return move;
                yield break;
            }
        }

        private static void Prefix(object __instance, out P2Context.Scope? __state)
        {
            __state = null;
            if (_data == null || Patch_ScreenEffectOwner.ForP2.Count == 0 || P2Manager.ActorRef == null) return;
            var data = _data.GetValue(__instance);
            if (data != null && Patch_ScreenEffectOwner.ForP2.Contains(data)) __state = P2Context.Enter(actAsAvatar: true);
        }

        private static void Finalizer(P2Context.Scope? __state) { if (__state.HasValue) __state.Value.Dispose(); }
    }

    [HarmonyPatch(typeof(UIManager), nameof(UIManager.PlayScreenEffect))]
    internal static class Patch_ScreenEffect
    {
        private static bool Prefix(GameObject prefab, float durationSec, ref string __result)
        {
            if (!P2Context.Active || !SplitView.Splitting) return true;
            __result = P2GameHud.PlayScreenEffect(prefab, durationSec, false) ?? "";
            return false; // never on player 1's screen
        }
    }

    [HarmonyPatch(typeof(UIManager), nameof(UIManager.PlayLoopingScreenEffect))]
    internal static class Patch_ScreenEffectLoop
    {
        private static bool Prefix(GameObject prefab, ref string __result)
        {
            if (!P2Context.Active || !SplitView.Splitting) return true;
            __result = P2GameHud.PlayScreenEffect(prefab, 0f, true) ?? "";
            return false;
        }
    }

    [HarmonyPatch(typeof(UIManager), nameof(UIManager.StopScreenEffect))]
    internal static class Patch_ScreenEffectStop
    {
        private static bool Prefix(string effectKey) => !P2GameHud.StopScreenEffect(effectKey);
    }

    /// <summary>Some hits pull the local player's camera toward the attacker; that camera is player 1's.</summary>
    [HarmonyPatch(typeof(CameraManager), nameof(CameraManager.ZoomToTarget))]
    internal static class Patch_HitZoom
    {
        private static bool Prefix() => !P2Context.Active;
    }

    // ---- dropping: the game decides "dropped" or "put away" by whether the item is still in the
    // inventory. Player 2's inventory update arrives a moment after the item leaves the hand, so tell
    // the game the item player 2 just asked to drop is already gone.

    [HarmonyPatch(typeof(ProtoActor.Inventory), nameof(ProtoActor.Inventory.SendReleaseItem))]
    internal static class Patch_Drop
    {
        public static long ItemId;
        public static float Until;

        private static void Prefix(ProtoActor.Inventory __instance)
        {
            try
            {
                var owner = __instance.owner;
                if (owner == null || !ReferenceEquals(owner, P2Manager.ActorRef) || owner.handheldItem == null) return;
                ItemId = owner.handheldItem.ItemID;
                Until = Time.unscaledTime + 1.5f;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(ProtoActor.Inventory), nameof(ProtoActor.Inventory.FindItemByID))]
    internal static class Patch_DroppedItem
    {
        private static void Postfix(ProtoActor.Inventory __instance, long itemID, ref Mimic.InventoryItem __result)
        {
            if (__result == null || Patch_Drop.ItemId == 0L || itemID != Patch_Drop.ItemId) return;
            if (Time.unscaledTime > Patch_Drop.Until) { Patch_Drop.ItemId = 0L; return; }
            if (ReferenceEquals(__instance.owner, P2Manager.ActorRef)) __result = null;
        }
    }

    /// <summary>Hosting: pick out the messages a guest's copy of this mod sends about their player 2's voice.</summary>
    [HarmonyPatch(typeof(Dissonance.Integrations.FishNet.DissonanceFishNetServer), "OnDissonanceDataReceived")]
    internal static class Patch_GuestVoice
    {
        private static bool Prefix(FishNet.Connection.NetworkConnection connection, Dissonance.Integrations.FishNet.Broadcasts.DissonanceFishNetBroadcast broadcast)
        {
            if (!VoiceHost.FromGuest(connection, broadcast.Payload)) return true;
            broadcast.ReleaseBuffer();
            return false;
        }
    }

    [HarmonyPatch(typeof(VWorld), "OnDestroy")]
    internal static class Patch_WorldDestroyed
    {
        private static void Prefix(VWorld __instance) { P2Manager.OnWorldDestroyed(__instance); }
    }

    /// <summary>Characters are hidden when player 1 cannot see them (other area, other rooms); keep those player 2 can see.</summary>
    [HarmonyPatch(typeof(ProtoActor), nameof(ProtoActor.ApplyCullingVisibility))]
    internal static class Patch_ActorCulling
    {
        private static void Prefix(ProtoActor __instance, ref bool visible)
        {
            if (!visible && SplitView.Splitting && SplitView.VisibleToPlayer2(__instance)) visible = true;
        }
    }

    [HarmonyPatch(typeof(UIManager), nameof(UIManager.ShowZoneStart))]
    internal static class Patch_ZoneStart
    {
        private static void Postfix(UIManager __instance)
        {
            if (SplitView.Splitting) P2GameHud.ShowZoneStart(__instance.prefab_ZoneStart);
        }
    }

    /// <summary>"Any controller button" (B closes menus) must not come from player 2's controller.</summary>
    [HarmonyPatch(typeof(InputManager), nameof(InputManager.GetPressedGamepadKeyString))]
    internal static class Patch_PressedGamepadKey
    {
        private static bool Prefix(ref string __result)
        {
            if (!InputIsolation.Applied) return true;
            __result = InputIsolation.P1PressedKey();
            return false;
        }
    }

    // ---- player 2 gets the first-person body ---------------------------------------

    /// <summary>
    /// The game gives your own character a body whose arms are animated for first person, and everybody
    /// else an ordinary one. Player 2 looks out of their own eyes too, so give them the same as player 1.
    /// </summary>
    [HarmonyPatch(typeof(ProtoActor), nameof(ProtoActor.InstantiatePuppet))]
    internal static class Patch_Player2Body
    {
        private static void Prefix(ProtoActor __instance, ref GameObject prefab)
        {
            try
            {
                if (!P2Manager.IsPlayer2(__instance) || Prefs.HideOwnBody) return;
                var info = Hub.s.dataman.ExcelDataManager.GetPlayerInfo(__instance.playerMasterID);
                var row = info != null ? Hub.s.tableman.monsterPuppet.FindRow(info.FppPuppetName) : null;
                if (row == null || row.prefab == null || row.prefab.GetComponent<PuppetPersonViewModeSwitcher>() == null) return;
                prefab = row.prefab;
                __instance.puppetName = info.FppPuppetName;
            }
            catch (System.Exception e) { MelonLogger.Warning("player 2 keeps the ordinary body: " + e.Message); }
        }

        private static void Postfix(ProtoActor __instance)
        {
            try
            {
                if (!P2Manager.IsPlayer2(__instance) || __instance.puppet == null) return;
                var sw = __instance.puppet.GetComponent<PuppetPersonViewModeSwitcher>();
                if (sw == null) return;
                sw.SwitchMode(PersonViewMode.Third); // player 1 must see their head; it is hidden for player 2's camera only
                MelonLogger.Msg("player 2 has the first-person body, like player 1.");
            }
            catch (System.Exception e) { MelonLogger.Warning("player 2's head may be missing: " + e.Message); }
        }
    }

    /// <summary>...and that body must not switch its head or hats off again for everyone.</summary>
    [HarmonyPatch(typeof(Mimic.Animation.StateBasedPersonViewModeSwitcher), "SwitchMode")]
    internal static class Patch_Player2HeadStays
    {
        private static bool Prefix(Animator animator) { return !P2Manager.OwnsBody(animator); }
    }

    /// <summary>Its camera shakes would shake player 1's camera.</summary>
    [HarmonyPatch(typeof(Mimic.Animation.MMFPlayerTrigger), "TriggerMMFPlayer")]
    internal static class Patch_Player2Shake
    {
        private static bool Prefix(Animator animator) { return !P2Manager.OwnsBody(animator); }
    }

    [HarmonyPatch(typeof(Mimic.Animation.PuppetScript), nameof(Mimic.Animation.PuppetScript.PlayHitFeedback))]
    internal static class Patch_Player2HitFeedback
    {
        private static bool Prefix(Mimic.Animation.PuppetScript __instance) { return !P2Manager.IsPlayer2(__instance.Owner); }
    }
}
