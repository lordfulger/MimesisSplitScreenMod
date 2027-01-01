using UnityEngine;

namespace SplitScreen
{
    /// <summary>
    /// Player 2's own pause menu (Start on their controller): the settings that are theirs alone,
    /// their controls, and leaving. The game's Esc menu belongs to player 1's keyboard and mouse.
    /// </summary>
    internal static class P2Menu
    {
        public static bool Open { get; private set; }

        private static int _row;
        private static bool _controls;
        private static float _repeatAt;
        private static int _heldDir;
        private static float _lastTick = -10f, _ignoreUntil;
        private static GUIStyle _title, _item, _hint;

        private static int _page; // 0 = menu, 1 = settings
        private static readonly string[] MainRows = { "Continue Game", "Settings", "Controls", "Leave (remove player 2)" };
        private static readonly string[] SettingRows = { "Turn speed", "Look up / down speed", "Invert look up / down", "Stick deadzone", "Back" };
        private static string[] Rows => _page == 1 ? SettingRows : MainRows;
        private static readonly System.Collections.Generic.List<string> _shown = new System.Collections.Generic.List<string>();
        private static string _sheet;

        private static readonly string[] Controls =
        {
            "Left stick", "move",
            "Right stick", "look",
            "Left stick click", "sprint",
            "A", "jump",
            "X", "use / pick up / buy",
            "B", "drop",
            "Y", "reload",
            "RT / LT", "use the item in hand",
            "LB / RB", "previous / next item",
            "Hold D-pad Down + right stick", "emote wheel",
            "D-pad Up", "your look",
            "Start", "this menu",
            "Hold Back + Start", "leave the game",
        };

        public static void Close()
        {
            if (!Open) return;
            Open = false; _controls = false;
            P2MenuLook.Close();
            Prefs.Save();
        }

        /// <summary>Once a frame while player 2 is in the game.</summary>
        public static void Update()
        {
            var pad = P2Input.Pad;
            if (pad == null || !P2Manager.Active) { Close(); return; }
            if (P2Input.Blocked) { if (Open) Close(); return; } // another window (their look) has the controller

            // the Start press that added player 2 must not also open this
            if (Time.unscaledTime - _lastTick > 0.5f) _ignoreUntil = Time.unscaledTime + 1f;
            _lastTick = Time.unscaledTime;
            if (Time.unscaledTime < _ignoreUntil) return;

            if (pad.startButton.wasPressedThisFrame && !pad.selectButton.isPressed)
            {
                if (Open) Close(); else { Open = true; _page = 0; _row = 0; _controls = false; P2MenuLook.Open(); Refresh(); }
                return;
            }
            if (!Open) return;
            try { Steer(pad); }
            finally { if (Open) Refresh(); }
        }

        private static void Steer(UnityEngine.InputSystem.Gamepad pad)
        {
            if (pad.selectButton.isPressed) return; // Back + Start is the leave hold

            if (pad.buttonEast.wasPressedThisFrame)
            {
                if (_controls) _controls = false; else if (_page == 1) { _page = 0; _row = 1; } else Close();
                return;
            }
            if (_controls) { if (pad.buttonSouth.wasPressedThisFrame) _controls = false; return; }

            Vector2 s = pad.leftStick.ReadValue();
            int dir = 0; // 1 up, 2 down, 3 left, 4 right
            if (pad.dpad.up.isPressed || s.y > 0.6f) dir = 1;
            else if (pad.dpad.down.isPressed || s.y < -0.6f) dir = 2;
            else if (pad.dpad.left.isPressed || s.x < -0.6f) dir = 3;
            else if (pad.dpad.right.isPressed || s.x > 0.6f) dir = 4;

            bool step = false;
            if (dir == 0) _heldDir = 0;
            else if (dir != _heldDir) { _heldDir = dir; _repeatAt = Time.unscaledTime + 0.4f; step = true; }
            else if (Time.unscaledTime >= _repeatAt) { _repeatAt = Time.unscaledTime + (dir >= 3 ? 0.06f : 0.14f); step = true; }

            if (step)
            {
                if (dir == 1) _row = (_row + Rows.Length - 1) % Rows.Length;
                else if (dir == 2) _row = (_row + 1) % Rows.Length;
                else Adjust(dir == 4 ? 1 : -1);
            }

            if (pad.buttonSouth.wasPressedThisFrame)
            {
                if (_page == 1)
                {
                    if (_row == 2) Prefs.SetInvertY(!Prefs.InvertY);
                    else if (_row == 4) { _page = 0; _row = 1; }
                }
                else switch (_row)
                {
                    case 0: Close(); break;
                    case 1: _page = 1; _row = 0; break;
                    case 2: _controls = true; break;
                    case 3: Close(); P2Manager.Leave(); break;
                }
            }
        }

        /// <summary>Bring the copy of the game's menu up to date.</summary>
        private static void Refresh()
        {
            if (!P2MenuLook.Showing) return;
            _shown.Clear();
            var rows = Rows;
            for (int i = 0; i < rows.Length; i++)
            {
                string v = Value(i);
                _shown.Add(v.Length == 0 ? rows[i] : rows[i] + "   [ " + v + " ]");
            }
            if (_controls && _sheet == null)
            {
                var b = new System.Text.StringBuilder();
                for (int i = 0; i < Controls.Length; i += 2)
                    b.Append("<color=#FF9A33>").Append(Controls[i]).Append("</color><pos=50%>").Append(Controls[i + 1]).Append('\n');
                _sheet = b.ToString();
            }
            string hint = _controls ? "B: back" : _page == 1 ? "Left / Right: change    B: back" : "A: select    B: close";
            P2MenuLook.Set(_shown, _row, _controls ? _sheet : null, hint);
        }

        private static void Adjust(int by)
        {
            if (_page != 1) return;
            switch (_row)
            {
                case 0: Prefs.SetLookSpeedX(Prefs.LookSpeedX + by * 5f); break;
                case 1: Prefs.SetLookSpeedY(Prefs.LookSpeedY + by * 5f); break;
                case 2: Prefs.SetInvertY(by > 0); break;
                case 3: Prefs.SetDeadzone(Prefs.Deadzone + by * 0.01f); break;
            }
        }

        private static string Value(int row)
        {
            if (_page != 1) return "";
            switch (row)
            {
                case 0: return $"{Prefs.LookSpeedX:0}";
                case 1: return $"{Prefs.LookSpeedY:0}";
                case 2: return Prefs.InvertY ? "on" : "off";
                case 3: return $"{Prefs.Deadzone * 100f:0}%";
                default: return "";
            }
        }

        /// <summary>Drawn over player 2's part of the screen.</summary>
        public static void Draw(Rect half)
        {
            if (!Open || P2MenuLook.Showing) return; // plain version, only if the game's menu could not be copied
            if (_title == null)
            {
                _title = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 24, fontStyle = FontStyle.Bold };
                _item = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontSize = 18 };
                _hint = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 14 };
            }
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.72f);
            GUI.DrawTexture(half, Texture2D.whiteTexture);

            float w = Mathf.Min(560f, half.width - 40f);
            float rowH = _controls ? 26f : 38f;
            int rows = _controls ? Controls.Length / 2 : Rows.Length;
            float h = 60f + rows * rowH + 40f;
            float scale = Mathf.Min(1f, (half.height - 20f) / h);
            var m = GUI.matrix;
            Vector2 centre = half.center;
            GUIUtility.ScaleAroundPivot(new Vector2(scale, scale), centre);
            var box = new Rect(centre.x - w * 0.5f, centre.y - h * 0.5f, w, h);
            GUI.color = new Color(0.08f, 0.06f, 0.05f, 0.95f);
            GUI.DrawTexture(box, Texture2D.whiteTexture);
            var orange = new Color(1f, 0.6f, 0.2f);
            GUI.color = orange;
            GUI.DrawTexture(new Rect(box.x, box.y, box.width, 2f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(box.x, box.yMax - 2f, box.width, 2f), Texture2D.whiteTexture);
            GUI.Label(new Rect(box.x, box.y + 10f, box.width, 40f), _controls ? "Player 2 controls" : "Player 2", _title);

            float y = box.y + 60f;
            if (_controls)
            {
                for (int i = 0; i < Controls.Length; i += 2, y += rowH)
                {
                    GUI.color = orange;
                    GUI.Label(new Rect(box.x + 24f, y, box.width * 0.55f, rowH), Controls[i], _item);
                    GUI.color = Color.white;
                    GUI.Label(new Rect(box.x + box.width * 0.55f, y, box.width * 0.45f - 16f, rowH), Controls[i + 1], _item);
                }
                GUI.color = new Color(1f, 1f, 1f, 0.75f);
                GUI.Label(new Rect(box.x, box.yMax - 34f, box.width, 26f), "B  back", _hint);
            }
            else
            {
                for (int i = 0; i < Rows.Length; i++, y += rowH)
                {
                    bool sel = i == _row;
                    if (sel)
                    {
                        GUI.color = new Color(1f, 0.6f, 0.2f, 0.22f);
                        GUI.DrawTexture(new Rect(box.x + 10f, y + 2f, box.width - 20f, rowH - 4f), Texture2D.whiteTexture);
                    }
                    GUI.color = sel ? orange : Color.white;
                    GUI.Label(new Rect(box.x + 24f, y, box.width * 0.62f, rowH), Rows[i], _item);
                    GUI.Label(new Rect(box.x + box.width * 0.62f, y, box.width * 0.38f - 16f, rowH), Value(i), _item);
                }
                GUI.color = new Color(1f, 1f, 1f, 0.75f);
                GUI.Label(new Rect(box.x, box.yMax - 34f, box.width, 26f), "Stick / D-pad  choose and change     A  select     B / Start  close", _hint);
            }
            GUI.matrix = m;
            GUI.color = old;
        }
    }
}
