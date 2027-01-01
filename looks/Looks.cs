using System;
using HarmonyLib;
using MelonLoader;
using MimesisColors;
using MimesisUi;
using SplitScreen;
using Steamworks;
using UnityEngine;
using UnityEngine.InputSystem;

[assembly: MelonInfo(typeof(SplitScreenLooks.Looks), "SplitScreenLooks", "0.8.13", "Lordfulger")]
[assembly: MelonGame("ReLUGames", "MIMESIS")]
[assembly: MelonAdditionalDependencies("SplitScreen", "MimesisColorCustomization")]

namespace SplitScreenLooks
{
    /// <summary>
    /// Gives the split-screen second player a look of their own in Mimesis Color Customization.
    /// That mod shares looks per Steam account; player 2 has none, so their look rides along on
    /// player 1's lobby entry under a separate key ("mimesiscolors.p2" = "&lt;id&gt;:&lt;look code&gt;").
    /// </summary>
    public sealed class Looks : MelonMod
    {
        private const string LobbyKey = "mimesiscolors.p2";
        private const string Banner = "Left stick: pointer   ·   A: select   ·   Right stick: scroll   ·   B: close";
        private static Vector2 _cursor;
        private static float _scrollAt;

        private static ModMain _mod;
        private static Look _p2Look = Look.Original;
        private static bool _editing, _dirty;
        private static string _sent;
        private static CSteamID _sentLobby = CSteamID.Nil;
        private static ulong _lastFake;
        private static int _openedFrame = -1;

        private static MelonPreferences_Category _cat;
        private static MelonPreferences_Entry<string> _lookPref;

        public override void OnInitializeMelon()
        {
            _cat = MelonPreferences.CreateCategory("SplitScreenLooks");
            _lookPref = _cat.CreateEntry("Player2Look", "", description: "Player 2's saved look (set it in the panel, not by hand).");
        }

        public override void OnLateInitializeMelon()
        {
            _mod = MelonBase.FindMelon("Mimesis Color Customization", "Lordfulger") as ModMain;
            if (_mod == null)
            {
                LoggerInstance.Warning("Mimesis Color Customization is not installed; nothing to do.");
                return;
            }
            _p2Look = LookCodec.Decode(_lookPref.Value);
            HarmonyInstance.Patch(AccessTools.Method(typeof(LobbySync), nameof(LobbySync.Refresh), new[] { typeof(Steamworks.CSteamID), typeof(ulong), typeof(Look), typeof(bool) }),
                postfix: new HarmonyMethod(typeof(Looks), nameof(AfterRefresh)));
            HarmonyInstance.Patch(AccessTools.Method(typeof(PanelHost), nameof(PanelHost.Draw), new[] { typeof(Look), typeof(string) }),
                prefix: new HarmonyMethod(typeof(Looks), nameof(BeforeDraw)),
                postfix: new HarmonyMethod(typeof(Looks), nameof(AfterDraw)));
            HarmonyInstance.Patch(AccessTools.Method(typeof(PanelHost), nameof(PanelHost.LateUpdate), new[] { typeof(Look) }),
                prefix: new HarmonyMethod(typeof(Looks), nameof(BeforePreview)));
            HarmonyInstance.Patch(AccessTools.Method(typeof(PanelCanvas), nameof(PanelCanvas.Draw), new[] { typeof(Action<PanelInput>) }),
                prefix: new HarmonyMethod(typeof(Looks), nameof(DrawInHalf)));
            HarmonyInstance.Patch(AccessTools.Method(typeof(PanelCanvas), nameof(PanelCanvas.KeepCursorFree), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(Looks), nameof(LeaveMouseAlone)));
            HarmonyInstance.Patch(AccessTools.Method(typeof(PanelCanvas), nameof(PanelCanvas.ReadInput), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(Looks), nameof(ReadPad)));
            UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering += BeginCamera;
            UnityEngine.Rendering.RenderPipelineManager.endCameraRendering += EndCamera;
            LoggerInstance.Msg("Player 2 opens their look with D-pad Up on their controller.");
            SplitScreenApi.ExtraKeyHint = "D-pad Up: your look";
        }

        public override void OnUpdate()
        {
            if (_mod == null) return;
            try
            {
                var panel = _mod._panel;
                Gamepad pad = SplitScreenApi.Player2Gamepad;
                if (pad == null)
                {
                    // Player 2 is not in (any more): nobody else may edit their look.
                    if (_editing && panel.IsOpen) _mod.ToggleLook();
                }
                else if (_editing)
                {
                    if (pad.buttonEast.wasPressedThisFrame || pad.dpad.up.wasPressedThisFrame) _mod.ToggleLook();
                }
                else if (pad.dpad.up.wasPressedThisFrame && !panel.IsOpen && !SplitScreenApi.Player2MenuOpen)
                {
                    _editing = true;
                    _openedFrame = Time.frameCount;
                    Rect half = SplitScreenApi.Player2ScreenRect;
                    float s0 = PanelScale(half);
                    _cursor = new Vector2(half.width, half.height) * 0.5f / s0;
                    var lockState = Cursor.lockState;
                    bool visible = Cursor.visible;
                    _mod.ToggleLook(); // shows its own notice if looks are locked mid-round
                    // Player 1 keeps playing: give their mouse back to the game.
                    Cursor.lockState = lockState;
                    Cursor.visible = visible;
                }
                if (_editing && !panel.IsOpen && Time.frameCount > _openedFrame) _editing = false;

                SplitScreenApi.BlockPlayer2Input = _editing;
                if (_editing) SplitScreenApi.Banner = Banner;
                else if (SplitScreenApi.Banner == Banner) SplitScreenApi.Banner = null;

                if (_dirty && !_editing)
                {
                    _dirty = false;
                    _lookPref.Value = LookCodec.Encode(_p2Look);
                    _cat.SaveToFile(false);
                }
            }
            catch (Exception e)
            {
                LoggerInstance.Warning($"look editing stopped: {e.Message}");
                _editing = false;
                _mod = null;
            }
        }

        /// <summary>While player 2's look is open, the panel listens to player 2's controller and nothing else.</summary>
        private static bool ReadPad(PanelCanvas __instance)
        {
            if (!_editing) return true;
            Gamepad pad = SplitScreenApi.Player2Gamepad;
            if (pad == null) return false;
            Rect half = SplitScreenApi.Player2ScreenRect;
            float scale = PanelScale(half);
            Vector2 stick = pad.leftStick.ReadValue();
            if (stick.sqrMagnitude < 0.04f) stick = Vector2.zero;
            float speed = 260f + 900f * stick.magnitude; // slow for small pushes, fast for full ones
            _cursor.x = Mathf.Clamp(_cursor.x + stick.x * speed * Time.unscaledDeltaTime, 0f, half.width / scale);
            _cursor.y = Mathf.Clamp(_cursor.y - stick.y * speed * Time.unscaledDeltaTime, 0f, half.height / scale);

            __instance._input.X = _cursor.x;
            __instance._input.Y = _cursor.y;
            if (Typing)
            {
                // A name or code box is selected: player 2 types on the on-screen keyboard.
                Vector2 at = new Vector2(half.x + _cursor.x * scale, half.y + _cursor.y * scale);
                if (pad.buttonWest.wasPressedThisFrame) __instance._input.Backspace = true;   // X: delete
                if (pad.buttonNorth.wasPressedThisFrame) __instance._input.Typed += " ";       // Y: space
                if (pad.leftStickButton.wasPressedThisFrame) _shift = !_shift;                 // click stick: capitals
                if (pad.startButton.wasPressedThisFrame) __instance._input.Enter = true;       // Start: confirm
                if (KeyboardRect(half).Contains(at))
                {
                    if (pad.buttonSouth.wasPressedThisFrame)
                    {
                        string key = KeyAt(half, at);
                        if (key == "DEL") __instance._input.Backspace = true;
                        else if (key == "OK") __instance._input.Enter = true;
                        else if (key == "CAPS") _shift = !_shift;
                        else if (key == "SPACE") __instance._input.Typed += " ";
                        else if (key != null) __instance._input.Typed += _shift ? key.ToUpperInvariant() : key;
                    }
                    return false; // the press was for the keyboard, not for what is under it
                }
            }
            __instance._input.Pressed |= pad.buttonSouth.wasPressedThisFrame;
            __instance._input.Held = pad.buttonSouth.isPressed;
            float scroll = pad.rightStick.ReadValue().y;
            if (Mathf.Abs(scroll) > 0.5f && Time.unscaledTime >= _scrollAt)
            {
                _scrollAt = Time.unscaledTime + 0.12f;
                __instance._input.Scroll += Mathf.Sign(scroll);
            }
            return false; // skip the mouse and keyboard
        }

        // ---- on-screen keyboard for player 2 -----------------------------------------

        private static bool _shift;
        private static readonly string[] KeyRows = { "1234567890", "qwertyuiop", "asdfghjkl-", "zxcvbnm_#." };
        private static readonly string[] LastRow = { "CAPS", "SPACE", "DEL", "OK" };
        private static readonly float[] LastRowWidths = { 2f, 4f, 2f, 2f };

        /// <summary>True while a text box in player 2's panel is selected.</summary>
        private static bool Typing
        {
            get
            {
                try { return _editing && _mod != null && _mod._panel._panel._ui._focus != null; }
                catch { return false; }
            }
        }

        private static Rect KeyboardRect(Rect half)
        {
            float w = Mathf.Min(half.width * 0.62f, 620f);
            float h = Mathf.Min(half.height * 0.42f, w * 0.44f);
            return new Rect(half.x + (half.width - w) * 0.5f, half.yMax - h - 34f, w, h);
        }

        private static Rect KeyRect(Rect kb, int row, float col, float span)
        {
            float cw = kb.width / 10f, rh = kb.height / 5f;
            return new Rect(kb.x + col * cw + 2f, kb.y + row * rh + 2f, span * cw - 4f, rh - 4f);
        }

        private static string KeyAt(Rect half, Vector2 at)
        {
            Rect kb = KeyboardRect(half);
            for (int r = 0; r < KeyRows.Length; r++)
                for (int c = 0; c < KeyRows[r].Length; c++)
                    if (KeyRect(kb, r, c, 1f).Contains(at)) return KeyRows[r][c].ToString();
            float col = 0f;
            for (int i = 0; i < LastRow.Length; i++)
            {
                if (KeyRect(kb, KeyRows.Length, col, LastRowWidths[i]).Contains(at)) return LastRow[i];
                col += LastRowWidths[i];
            }
            return null;
        }

        private static GUIStyle _keyStyle, _hintStyle;

        private static void DrawKeyboard(Rect half, Vector2 at)
        {
            if (_keyStyle == null)
            {
                _keyStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                _hintStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
            }
            Rect kb = KeyboardRect(half);
            _keyStyle.fontSize = Mathf.Clamp((int)(kb.height / 5f * 0.5f), 10, 22);
            _hintStyle.fontSize = Mathf.Clamp((int)(kb.height / 5f * 0.36f), 9, 14);
            GUI.color = new Color(0.05f, 0.04f, 0.03f, 0.94f);
            GUI.DrawTexture(new Rect(kb.x - 6f, kb.y - 6f, kb.width + 12f, kb.height + 34f), Texture2D.whiteTexture);
            for (int r = 0; r < KeyRows.Length; r++)
                for (int c = 0; c < KeyRows[r].Length; c++)
                {
                    string k = KeyRows[r][c].ToString();
                    Key(KeyRect(kb, r, c, 1f), _shift ? k.ToUpperInvariant() : k, at, false);
                }
            float col = 0f;
            for (int i = 0; i < LastRow.Length; i++)
            {
                string name = LastRow[i];
                string label = name == "CAPS" ? (_shift ? "abc" : "ABC") : name == "SPACE" ? "space" : name == "DEL" ? "delete" : "OK";
                Key(KeyRect(kb, KeyRows.Length, col, LastRowWidths[i]), label, at, name == "OK");
                col += LastRowWidths[i];
            }
            GUI.color = new Color(0.9f, 0.85f, 0.75f);
            GUI.Label(new Rect(kb.x, kb.yMax + 2f, kb.width, 24f), "A type  ·  X delete  ·  Y space  ·  click L stick capitals  ·  Start OK", _hintStyle);
            GUI.color = Color.white;
        }

        private static void Key(Rect r, string label, Vector2 at, bool accent)
        {
            bool over = r.Contains(at);
            GUI.color = over ? new Color(0.88f, 0.55f, 0.18f) : accent ? new Color(0.45f, 0.3f, 0.12f) : new Color(0.23f, 0.2f, 0.17f);
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = over ? Color.black : new Color(0.93f, 0.89f, 0.8f);
            GUI.Label(r, label, _keyStyle);
        }

        // ---- hats: each player sees the other's hat, not their own ---------------------
        // The color mod hides a hat that sits on top of the game's main camera (player 1's eyes).
        // Player 2's camera needs the opposite: player 1's hat shown, player 2's own hidden.

        private static MeshRenderer _p1Hat, _p2Hat;
        private static UnityEngine.Rendering.ShadowCastingMode _p1HatMode, _p2HatMode;

        private static bool _p1HatEnabled, _p1HatOff;
        private static string _lastReport;

        /// <summary>Write player 1's hat state to the log whenever it changes, to explain a hat that does not show.</summary>
        private static void Report(Mimic.Actors.ProtoActor me, MeshRenderer hat, Camera cam)
        {
            string r;
            if (me == null) r = "player 1 has no character";
            else if (hat == null)
            {
                ActorLook look;
                r = _mod._actors.TryGetValue(me.ActorID, out look) && look != null ? "player 1 is dressed but wears no hat object" : "the color mod has not dressed player 1";
            }
            else
            {
                var t = hat.transform;
                string path = t.name;
                for (var p = t.parent; p != null && path.Length < 160; p = p.parent) path = p.name + "/" + path;
                r = $"enabled {hat.enabled}, active {hat.gameObject.activeInHierarchy}, shadows {hat.shadowCastingMode}, forcedOff {hat.forceRenderingOff}, " +
                    $"layer {hat.gameObject.layer} (in player 2's camera: {(cam.cullingMask & (1 << hat.gameObject.layer)) != 0}), size {t.lossyScale.x:F3}/{t.lossyScale.y:F3}/{t.lossyScale.z:F3}, at {path}";
            }
            if (r == _lastReport) return;
            _lastReport = r;
            MelonLogger.Msg("player 1's hat for player 2's view: " + r);
        }

        private static MeshRenderer HatOf(int actorId)
        {
            if (actorId == 0 || _mod == null) return null;
            ActorLook look;
            return _mod._actors.TryGetValue(actorId, out look) && look != null ? look._hat._hat : null;
        }

        private static void BeginCamera(UnityEngine.Rendering.ScriptableRenderContext ctx, Camera cam)
        {
            try
            {
                _p1Hat = _p2Hat = null;
                if (_mod == null || cam == null || cam != SplitScreenApi.Player2Camera) return;
                int p2 = SplitScreenApi.Player2ActorId;
                var me = Hub.Main != null ? Hub.Main.GetMyAvatar() : null;
                var hat1 = me != null && me.ActorID != p2 ? HatOf(me.ActorID) : null;
                if (hat1 != null)
                {
                    _p1Hat = hat1; _p1HatMode = hat1.shadowCastingMode; _p1HatEnabled = hat1.enabled; _p1HatOff = hat1.forceRenderingOff;
                    hat1.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                    if (me != null && !me.isMaterialInvisible && !me.dead) hat1.enabled = true;
                    hat1.forceRenderingOff = false;
                }
                var hat2 = HatOf(p2);
                if (hat2 != null && hat2.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly
                    && (cam.transform.position - hat2.transform.position).sqrMagnitude < 0.6f * 0.6f)
                {
                    _p2Hat = hat2; _p2HatMode = hat2.shadowCastingMode;
                    hat2.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                }
            }
            catch { }
        }

        private static void EndCamera(UnityEngine.Rendering.ScriptableRenderContext ctx, Camera cam)
        {
            try
            {
                if (_p1Hat != null) { _p1Hat.shadowCastingMode = _p1HatMode; _p1Hat.enabled = _p1HatEnabled; _p1Hat.forceRenderingOff = _p1HatOff; }
                if (_p2Hat != null) _p2Hat.shadowCastingMode = _p2HatMode;
            }
            catch { }
            _p1Hat = _p2Hat = null;
        }

        /// <summary>The panel is laid out for about 840 x 960 units; shrink it to fit player 2's part of the screen.</summary>
        private static float PanelScale(Rect half)
        {
            return Mathf.Max(0.3f, Mathf.Min(PanelCanvas.Scale, Mathf.Min(half.width / 840f, half.height / 960f)));
        }

        /// <summary>While player 2's look is open, draw the panel inside player 2's part of the screen only.</summary>
        private static bool DrawInHalf(PanelCanvas __instance, Action<PanelInput> panel)
        {
            if (!_editing) return true;
            if (Event.current.type != EventType.Repaint) return false;
            Rect half = SplitScreenApi.Player2ScreenRect;
            float s = PanelScale(half);
            Matrix4x4 matrix = GUI.matrix;
            int depth = GUI.depth;
            GUI.matrix = Matrix4x4.TRS(new Vector3(half.x, half.y, 0f), Quaternion.identity, new Vector3(s, s, 1f));
            GUI.depth = -1000;
            PanelInput input = __instance._input;
            input.ScreenWidth = half.width / s;
            input.ScreenHeight = half.height / s;
            __instance._input = new PanelInput { X = input.X, Y = input.Y, Held = input.Held };
            try { panel(input); }
            finally
            {
                GUI.color = GUI.contentColor = Color.white;
                GUI.matrix = matrix;
                GUI.depth = depth;
            }
            return false;
        }

        /// <summary>The panel normally frees the mouse pointer; not while it is player 2's, so player 1 can keep playing.</summary>
        private static bool LeaveMouseAlone() { return !_editing; }

        public override void OnGUI()
        {
            if (!_editing || _mod == null || Event.current.type != EventType.Repaint) return;
            Rect half = SplitScreenApi.Player2ScreenRect;
            float scale = PanelScale(half);
            float x = half.x + _cursor.x * scale, y = half.y + _cursor.y * scale;
            int depth = GUI.depth;
            GUI.depth = -2000;
            if (Typing) DrawKeyboard(half, new Vector2(x, y));
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(x - 7f, y - 7f, 14f, 14f), Texture2D.whiteTexture);
            GUI.color = new Color(1f, 0.75f, 0.2f);
            GUI.DrawTexture(new Rect(x - 5f, y - 5f, 10f, 10f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.depth = depth;
        }

        // ---- the panel edits player 2's look instead of player 1's ----------------

        private static void BeforeDraw(ref Look look, out Look __state)
        {
            __state = look;
            if (_editing) look = _p2Look;
        }

        private static void AfterDraw(ref Look __result, Look __state)
        {
            if (!_editing) return;
            if (__result != _p2Look) { _p2Look = __result; _dirty = true; }
            __result = __state; // player 1's look is untouched
        }

        private static void BeforePreview(ref Look look)
        {
            if (_editing) look = _p2Look;
        }

        // ---- sharing: second players ride on their first player's lobby entry -------

        private static void AfterRefresh(LobbySync __instance, CSteamID lobby)
        {
            try
            {
                ulong fake = SplitScreenApi.Player2SteamId;

                if (lobby != CSteamID.Nil)
                {
                    // Other PCs' second players.
                    int n = SteamMatchmaking.GetNumLobbyMembers(lobby);
                    for (int i = 0; i < n; i++)
                    {
                        string data = SteamMatchmaking.GetLobbyMemberData(lobby, SteamMatchmaking.GetLobbyMemberByIndex(lobby, i), LobbyKey);
                        if (TryParse(data, out ulong id, out string code)) Add(__instance, id, LookCodec.Decode(code));
                    }

                    // Ours.
                    if (lobby != _sentLobby) { _sentLobby = lobby; _sent = ""; }
                    string mine = fake != 0UL ? fake + ":" + LookCodec.Encode(_p2Look) : "";
                    if (mine != _sent)
                    {
                        SteamMatchmaking.SetLobbyMemberData(lobby, LobbyKey, mine);
                        _sent = mine;
                    }
                }

                if (fake != 0UL)
                {
                    Add(__instance, fake, _p2Look);
                    _lastFake = fake;
                }
                else if (_lastFake != 0UL)
                {
                    __instance._players.Remove(_lastFake);
                    _lastFake = 0UL;
                }
            }
            catch (Exception e) { MelonLogger.Warning($"sharing player 2's look failed: {e.Message}"); }
        }

        private static void Add(LobbySync sync, ulong id, Look look)
        {
            sync._players[id] = look;
            if (!sync.Members.Contains(id)) { sync.Members.Add(id); sync.Members.Sort(); }
        }

        private static bool TryParse(string data, out ulong id, out string code)
        {
            id = 0UL; code = null;
            if (string.IsNullOrEmpty(data)) return false;
            int colon = data.IndexOf(':');
            if (colon <= 0 || !ulong.TryParse(data.Substring(0, colon), out id) || id == 0UL) return false;
            code = data.Substring(colon + 1);
            return true;
        }
    }
}
