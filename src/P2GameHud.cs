using System;
using System.Collections.Generic;
using MelonLoader;
using Mimic;
using Mimic.Actors;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace SplitScreen
{
    /// <summary>
    /// Player 2's HUD is the game's own: second copies of the game's status and item-bar prefabs,
    /// drawn on player 2's half and fed player 2's numbers.
    /// </summary>
    internal static class P2GameHud
    {
        private const int UILayer = 5;

        private static Camera _cam;
        private static GameObject _root;
        /// <summary>Everything drawn on player 2's part of the screen hangs under this; null while there is none.</summary>
        public static Transform Root => _root != null ? _root.transform : null;
        private static UIPrefab_InGame _status;
        private static UIPrefab_Inventory _items;
        private static UIPrefab_crosshair _cross;
        private static UIPrefab_Spectator _spectator;
        private static UIPrefab_GamepadEmote _wheel;
        private static bool _spectating, _wheelOpen;
        private static float _retryAt;
        private static float _nextList;
        private static readonly List<Toast> _toasts = new List<Toast>();
        private sealed class Toast { public UIPrefabScript Ui; public float HideAt; public bool Hidden; }

        /// <summary>True while the game's own crosshair and interact prompt are up for player 2.</summary>
        public static bool CrosshairShowing => Showing && _cross != null;
        private static GameMainBase _builtFor;
        private static bool _failed;
        private static long _hp = -1, _maxHp = -1, _sta = -1, _maxSta = -1, _con = -1, _maxCon = -1;
        private static int _itemsSig = int.MinValue;

        /// <summary>True while the game's HUD copy is up; the plain fallback HUD is then not drawn.</summary>
        public static bool Showing => _root != null && _root.activeSelf && _status != null && _status.gameObject.activeSelf;

        public static void Update(Camera p2Cam, ProtoActor actor, LevelObject target, ProtoActor watching)
        {
            if (_failed && Time.unscaledTime >= _retryAt) _failed = false; // try again; it may have been one bad moment
            if (_failed || p2Cam == null || actor == null) { Hide(); return; }
            var main = Hub.Main;
            if (main == null) { Hide(); return; }
            try
            {
                if (_root == null || _builtFor != main) Build(main, p2Cam);
                if (_root == null) return;

                var stack = p2Cam.GetUniversalAdditionalCameraData().cameraStack;
                if (stack != null && !stack.Contains(_cam)) stack.Add(_cam);
                _cam.enabled = true;
                if (_cam.rect != p2Cam.rect) _cam.rect = p2Cam.rect; // lay the HUD out for player 2's part of the screen

                if (!_root.activeSelf) _root.SetActive(true);
                Toasts();
                // Dead: the bars and item bar show whoever player 2 is watching, as the game does.
                ProtoActor shown = actor.dead ? watching : actor;
                bool bars = shown != null;
                if (_status != null) { if (bars && !_status.gameObject.activeSelf) _status.Show(true); else if (!bars && _status.gameObject.activeSelf) _status.Hide(true); }
                if (_items != null) { if (bars && !_items.gameObject.activeSelf) _items.Show(true); else if (!bars && _items.gameObject.activeSelf) _items.Hide(true); }
                if (bars) Feed(shown);
                Prompt(actor, actor.dead ? null : target);
                Spectate(main, actor, watching);
            }
            catch (Exception e)
            {
                _failed = true;
                _retryAt = Time.unscaledTime + 15f;
                MelonLogger.Warning($"could not show the game's HUD for player 2; using the simple one. {e}");
                Destroy();
            }
        }

        private static void Build(GameMainBase main, Camera p2Cam)
        {
            Destroy();
            if (main.prefab_ui_ingame == null || main.ingameui == null) return; // the game has not built its own yet

            if (_cam == null)
            {
                var camGo = new GameObject("SplitScreen Player 2 HUD Camera");
                UnityEngine.Object.DontDestroyOnLoad(camGo);
                _cam = camGo.AddComponent<Camera>();
                _cam.clearFlags = CameraClearFlags.Depth;
                _cam.cullingMask = 1 << UILayer;
                _cam.orthographic = true;
                _cam.nearClipPlane = 0.1f;
                _cam.farClipPlane = 50f;
                _cam.transform.position = new Vector3(0f, -6000f, 0f);
                var data = _cam.GetUniversalAdditionalCameraData();
                data.renderType = CameraRenderType.Overlay;
                data.renderPostProcessing = false;
                data.renderShadows = false;
            }

            _root = new GameObject("SplitScreen Player 2 HUD") { layer = UILayer };
            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _cam;
            canvas.planeDistance = 10f;

            // Same scaling rules as the game's own HUD canvas.
            var scaler = _root.AddComponent<CanvasScaler>();
            var gameCanvas = main.ingameui.GetComponentInParent<Canvas>();
            var gameScaler = gameCanvas != null ? gameCanvas.rootCanvas.GetComponent<CanvasScaler>() : null;
            if (gameScaler != null)
            {
                scaler.uiScaleMode = gameScaler.uiScaleMode;
                scaler.referenceResolution = gameScaler.referenceResolution;
                scaler.screenMatchMode = gameScaler.screenMatchMode;
                scaler.matchWidthOrHeight = gameScaler.matchWidthOrHeight;
                scaler.referencePixelsPerUnit = gameScaler.referencePixelsPerUnit;
                scaler.scaleFactor = gameScaler.scaleFactor;
            }

            _status = UnityEngine.Object.Instantiate(main.prefab_ui_ingame, _root.transform, false).GetComponent<UIPrefab_InGame>();
            if (main.prefab_ui_inventory != null)
                _items = UnityEngine.Object.Instantiate(main.prefab_ui_inventory, _root.transform, false).GetComponent<UIPrefab_Inventory>();
            try
            {
                if (main.prefab_ui_crosshair != null)
                    _cross = UnityEngine.Object.Instantiate(main.prefab_ui_crosshair, _root.transform, false).GetComponent<UIPrefab_crosshair>();
            }
            catch (Exception e) { _cross = null; MelonLogger.Warning($"could not copy the game's crosshair for player 2: {e.Message}"); }
            try
            {
                var ui = Hub.s != null ? Hub.s.uiman : null;
                if (ui != null && ui.prefab_Spectator != null)
                    _spectator = UnityEngine.Object.Instantiate(ui.prefab_Spectator, _root.transform, false).GetComponent<UIPrefab_Spectator>();
                if (ui != null && ui.prefab_GamepadEmote != null)
                {
                    _wheel = UnityEngine.Object.Instantiate(ui.prefab_GamepadEmote, _root.transform, false).GetComponent<UIPrefab_GamepadEmote>();
                    if (_wheel != null) _wheel.enabled = false; // the mod steers it from player 2's controller
                }
            }
            catch (Exception e) { MelonLogger.Warning($"could not copy the spectator screen or emote wheel for player 2: {e.Message}"); }
            SetLayer(_root.transform);
            // The game's HUD pieces switch themselves off when created and wait to be shown.
            if (_status != null) _status.Show(true);
            if (_items != null) _items.Show(true);
            if (_cross != null) _cross.Show(true);

            _builtFor = main;
            _hp = _maxHp = _sta = _maxSta = _con = _maxCon = -1;
            _itemsSig = int.MinValue;
            MelonLogger.Msg("player 2 is using the game's own HUD.");
        }

        /// <summary>The game's own crosshair icon, key picture and wording for what player 2 is looking at.</summary>
        private static void Prompt(ProtoActor actor, LevelObject target)
        {
            if (_cross == null) return;
            try
            {
                if (!_cross.gameObject.activeSelf) _cross.Show(true);
                bool show = false;
                if (target != null) { try { show = target.NeedToShowCrossHair(actor); } catch { } }
                if (!show)
                {
                    if (_prompting) { _prompting = false; _iconFor = null; _cross.HideCrosshair(); _cross.HideText(); }
                    return;
                }
                _prompting = true;
                _cross.ShowCrosshair(target.GetCrossHairType(actor), target.GetCrossHairAnimDuration(), target.GetCrossHairProgress());
                // Player 2 is always on a controller: show the controller button, not player 1's key.
                var im = Hub.s != null ? Hub.s.inputman : null;
                var was = im != null ? im._lastInputDevice : default(Mimic.InputSystem.InputDevice);
                if (im != null) im._lastInputDevice = Mimic.InputSystem.InputDevice.Gamepad;
                try { _cross.ShowText(target, actor); }
                finally { if (im != null) im._lastInputDevice = was; }
                FixButtonPicture();
            }
            catch (Exception e)
            {
                MelonLogger.Warning($"the game's interact prompt failed for player 2; using plain text. {e.Message}");
                try { UnityEngine.Object.Destroy(_cross.gameObject); } catch { }
                _cross = null;
            }
        }

        private static string _iconFor;

        /// <summary>The game draws the button from its own controller settings; player 2's buttons are the mod's, so show those.</summary>
        private static void FixButtonPicture()
        {
            string raw = _cross._lastRawText;
            if (ReferenceEquals(raw, _iconFor)) return;
            _iconFor = raw;
            if (string.IsNullOrEmpty(raw)) return;
            int at = raw.IndexOf("[key:", StringComparison.Ordinal);
            int end = at >= 0 ? raw.IndexOf(']', at) : -1;
            if (end < 0) return;
            string id;
            switch (raw.Substring(at + 5, end - at - 5).Trim())
            {
                case "Interact": id = "p_west"; break;
                case "Jump": id = "p_south"; break;
                case "DropItemOnHand": id = "p_east"; break;
                case "ReloadWeapon": id = "p_north"; break;
                case "FireWeapon": id = "p_rt"; break;
                case "FireWeapon2": id = "p_lt"; break;
                case "Run": id = "p_lsb"; break;
                default: return;
            }
            var icon = _cross.UE_PadIcon != null ? _cross.UE_PadIcon.GetComponentInChildren<UIPrefab_GamePadKeyIcon>(true) : null;
            if (icon != null) icon.SetKey(id);
        }

        private static bool _prompting;

        // ---- pretend the last input was a controller while the game builds key pictures ----

        private static void AsPad(Action act)
        {
            var im = Hub.s != null ? Hub.s.inputman : null;
            var was = im != null ? im._lastInputDevice : default(Mimic.InputSystem.InputDevice);
            if (im != null) im._lastInputDevice = Mimic.InputSystem.InputDevice.Gamepad;
            try { act(); }
            finally { if (im != null) im._lastInputDevice = was; }
        }

        // ---- spectator screen ---------------------------------------------------------

        public static bool SpectatorShowing => _spectating && _spectator != null && _root != null && _root.activeSelf;

        private static void Spectate(GameMainBase main, ProtoActor actor, ProtoActor watching)
        {
            if (_spectator == null) return;
            try
            {
                bool want = actor.dead;
                if (want != _spectating)
                {
                    _spectating = want;
                    if (want) AsPad(() => _spectator.Show()); else _spectator.Hide();
                    _nextList = 0f;
                }
                if (!want) return;
                if (watching != null)
                {
                    if (!_spectator.CheckActiveSpectatedPlayerName()) _spectator.SetActiveSpectatedPlayerName(true);
                    string name = main.ResolveNickName(watching, watching.netSyncActorData.actorName);
                    if (_spectator.tempPlayerName != name) _spectator.SetSpectatedPlayerName(name);
                }
                else if (_spectator.CheckActiveSpectatedPlayerName()) _spectator.SetActiveSpectatedPlayerName(false);

                if (Time.unscaledTime < _nextList) return;
                _nextList = Time.unscaledTime + 0.3f;
                var list = new List<Tuple<int, bool, bool, bool>>();
                foreach (var a in main.spawnedPlayerActorList)
                {
                    if (a == null) continue;
                    bool speaking = false;
                    try { speaking = Hub.s.voiceman.IsPlayerSpeaking(a.ActorID); } catch { }
                    list.Add(new Tuple<int, bool, bool, bool>(a.ActorID, a.dead, speaking, false));
                }
                _spectator.PlayerListView.UpdatePlayerListView(list, System.Threading.CancellationToken.None);
            }
            catch (Exception e)
            {
                MelonLogger.Warning($"the game's spectator screen failed for player 2; using plain text. {e.Message}");
                try { UnityEngine.Object.Destroy(_spectator.gameObject); } catch { }
                _spectator = null; _spectating = false;
            }
        }

        // ---- emote wheel --------------------------------------------------------------

        public static bool HasWheel => _wheel != null && _root != null;
        public static bool WheelOpen => _wheelOpen;

        public static void OpenWheel()
        {
            if (!HasWheel || _wheelOpen) return;
            try { AsPad(() => _wheel.Show(true)); _wheel.ResetSelection(); _wheelOpen = true; }
            catch (Exception e) { MelonLogger.Warning($"emote wheel failed for player 2: {e.Message}"); _wheel = null; }
        }

        public static void AimWheel(Vector2 stick)
        {
            if (!_wheelOpen || _wheel == null) return;
            try
            {
                if (stick.magnitude > 0.3f)
                {
                    _wheel.UpdateSelectedIndex(_wheel.CalculateSelectedIndex(stick));
                    _wheel.RotateCheckmark(stick);
                }
                else if (!_wheel.isV2) _wheel.ResetSelection();
            }
            catch { }
        }

        /// <summary>Closes the wheel and returns the chosen slot, or -1.</summary>
        public static int CloseWheel()
        {
            if (!_wheelOpen) return -1;
            _wheelOpen = false;
            int chosen = -1;
            try { if (_wheel != null) { chosen = _wheel.currentSelected; _wheel.ResetSelection(); _wheel.Hide(true); } } catch { }
            return chosen;
        }

        // ---- pop-up messages ------------------------------------------------------------

        /// <summary>Shows one of the game's timed pop-ups on player 2's part of the screen.</summary>
        // ---- full-screen effects (being hit, and so on) on player 2's part of the screen ----

        private static readonly Dictionary<string, UIScreenEffectBase> _effects = new Dictionary<string, UIScreenEffectBase>();

        /// <summary>Plays one of the game's screen effects for player 2. Returns its key, or null if it could not.</summary>
        /// <summary>The "- Zone N -" title shown on arrival, on player 2's part of the screen as well.</summary>
        public static void ShowZoneStart(GameObject prefab)
        {
            if (_root == null || prefab == null) return;
            try
            {
                var go = UnityEngine.Object.Instantiate(prefab, _root.transform, false);
                SetLayer(go.transform);
                var ui = go.GetComponent<UIPrefab_ZoneStart>();
                if (ui == null) { UnityEngine.Object.Destroy(go); return; }
                ui.Show();
                UnityEngine.Object.Destroy(go, 12f); // it hides itself when its animation ends
            }
            catch (Exception e) { MelonLogger.Warning($"could not show the zone title for player 2: {e.Message}"); }
        }

        public static string PlayScreenEffect(GameObject prefab, float seconds, bool looping)
        {
            if (_root == null || prefab == null) return null;
            try
            {
                var go = UnityEngine.Object.Instantiate(prefab, _root.transform, false);
                SetLayer(go.transform);
                var fx = go.GetComponent<UIScreenEffectBase>();
                if (fx == null) { UnityEngine.Object.Destroy(go); return null; }
                if (looping) fx.PlayLoopingScreenEffect(); else fx.PlayScreenEffect(seconds);
                go.SetActive(true);
                string key = "p2-" + Guid.NewGuid().ToString("N");
                _effects[key] = fx;
                return key;
            }
            catch (Exception e) { MelonLogger.Warning($"could not show a screen effect for player 2: {e.Message}"); return null; }
        }

        /// <summary>True when the key was one of player 2's effects (and it is now stopped).</summary>
        public static bool StopScreenEffect(string key)
        {
            if (string.IsNullOrEmpty(key) || !_effects.TryGetValue(key, out var fx)) return false;
            _effects.Remove(key);
            try { if (fx != null) fx.StopScreenEffect(); } catch { }
            return true;
        }

        public static void ShowToast(GameObject prefab, float seconds, object[] parameters)
        {
            if (_root == null || prefab == null) return;
            try
            {
                var go = UnityEngine.Object.Instantiate(prefab, _root.transform, false);
                SetLayer(go.transform);
                var ui = go.GetComponent<UIPrefab_ClosableByTimeBase>();
                if (ui == null) { UnityEngine.Object.Destroy(go); return; }
                if (seconds > 0f) ui.openingDurationSec = seconds;
                ui.PatchParameter(parameters ?? new object[0]);
                ui.Show();
                float open = ui.openingDurationSec > 0f ? ui.openingDurationSec : 1f;
                _toasts.Add(new Toast { Ui = ui, HideAt = Time.unscaledTime + Mathf.Min(open, 30f) });
            }
            catch (Exception e) { MelonLogger.Warning($"could not show a pop-up for player 2: {e.Message}"); }
        }

        private static void Toasts()
        {
            for (int i = _toasts.Count - 1; i >= 0; i--)
            {
                var t = _toasts[i];
                if (t.Ui == null) { _toasts.RemoveAt(i); continue; }
                if (!t.Hidden && Time.unscaledTime >= t.HideAt) { t.Hidden = true; try { t.Ui.Hide(); } catch { } }
                else if (t.Hidden && Time.unscaledTime >= t.HideAt + 2f) { UnityEngine.Object.Destroy(t.Ui.gameObject); _toasts.RemoveAt(i); }
            }
        }

        public static void SetLayer(Transform t)
        {
            t.gameObject.layer = UILayer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i));
        }

        private static void Feed(ProtoActor actor)
        {
            var d = actor.netSyncActorData;
            if (_status != null)
            {
                if (d.hp != _hp || d.maxHP != _maxHp) { _hp = d.hp; _maxHp = d.maxHP; _status.OnHpChanged(d.hp, d.maxHP); }
                if (d.stamina != _sta || d.maxStamina != _maxSta) { _sta = d.stamina; _maxSta = d.maxStamina; _status.OnStaminaChanged(d.stamina, d.maxStamina); }
                if (d.conta != _con || d.maxConta != _maxCon) { _con = d.conta; _maxCon = d.maxConta; _status.OnContaChanged(d.conta, d.maxConta); }
            }
            if (_items != null)
            {
                List<InventoryItem> list = actor.GetInventoryItems();
                if (list == null) return;
                int selected = actor.GetSelectedInventorySlotIndex();
                int sig = selected * 31 + list.Count;
                for (int i = 0; i < list.Count; i++)
                {
                    var it = list[i];
                    sig = sig * 31 + (it == null ? 0 : (it.GetHashCode() ^ (it.StackCount * 7919)));
                }
                if (sig != _itemsSig)
                {
                    _itemsSig = sig;
                    _items.UpdateSlot(in list, selected, actor.GetVisibleInventorySlotIndices());
                }
            }
        }

        public static void Hide()
        {
            if (_root != null && _root.activeSelf) _root.SetActive(false);
            if (_cam != null) _cam.enabled = false;
        }

        public static void Destroy()
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null; _status = null; _items = null; _cross = null; _prompting = false; _builtFor = null;
            _spectator = null; _wheel = null; _spectating = false; _wheelOpen = false; _toasts.Clear();
            if (_cam != null) _cam.enabled = false;
        }
    }
}
