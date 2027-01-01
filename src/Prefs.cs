using MelonLoader;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SplitScreen
{
    internal static class Prefs
    {
        private static MelonPreferences_Category _cat;
        private static MelonPreferences_Entry<bool> _enabled, _vertical, _invertY, _hideOwnBody, _confineHud, _swapSides, _startJoins, _showAllRooms;
        private static MelonPreferences_Entry<string> _name, _mic;
        /// <summary>"" = automatic, "off" = none, otherwise part of the microphone's name.</summary>
        public static string Player2Microphone => _mic.Value ?? "";
        private static MelonPreferences_Entry<int> _padIndex;
        private static MelonPreferences_Entry<float> _lookX, _lookY, _deadzone;
        private static MelonPreferences_Entry<Key> _joinKey, _layoutKey, _hudKey;
        private static MelonPreferences_Entry<bool> _showKeys;
        public static bool ShowKeys => _showKeys.Value;

        public static bool Enabled => _enabled.Value;
        /// <summary>true = side by side, false = one above the other.</summary>
        public static bool SideBySide { get => _vertical.Value; set => _vertical.Value = value; }
        public static bool SwapSides => _swapSides.Value;
        public static bool InvertY => _invertY.Value;
        public static bool HideOwnBody => _hideOwnBody.Value;
        public static bool ConfineHud => true; // the game's HUD always stays on player 1's half
        public static bool StartJoins => _startJoins.Value;
        public static bool ShowAllRooms => _showAllRooms.Value;
        public static string Player2Name => _name.Value;
        public static int GamepadIndex => _padIndex.Value;
        public static float LookSpeedX => Mathf.Clamp(_lookX.Value, 10f, 720f);
        public static float LookSpeedY => Mathf.Clamp(_lookY.Value, 10f, 720f);
        public static float Deadzone => Mathf.Clamp(_deadzone.Value, 0f, 0.9f);
        public static Key JoinKey => _joinKey.Value;
        public static Key LayoutKey => _layoutKey.Value;
        private static MelonPreferences_Entry<bool> _lightLog;
        public static bool LightingLog => _lightLog.Value;

        public static void Init()
        {
            _cat = MelonPreferences.CreateCategory("SplitScreen");
            _enabled = _cat.CreateEntry("Enabled", true, description: "Master switch.");
            _name = _cat.CreateEntry("Player2Name", "", description: "Name shown for player 2. Empty = '<your name> (2)'.");
            _mic = _cat.CreateEntry("Player2Microphone", "", description: "Player 2's own microphone. Empty = automatic: used when a second microphone is plugged in. \"off\" = never. Otherwise part of the microphone's name as Windows shows it.");
            _vertical = _cat.CreateEntry("SideBySide", true, description: "true = left/right halves, false = top/bottom halves.");
            _swapSides = _cat.CreateEntry("SwapSides", false, description: "Put player 2 on the left/top instead of the right/bottom.");
            _padIndex = _cat.CreateEntry("Player2Gamepad", -1, description: "Which controller player 2 gets when you add them with the keyboard key: -1 = automatic (the one player 1 is not using), 0 = first, 1 = second... Pressing Start on a controller always gives that controller to player 2.");
            _lookX = _cat.CreateEntry("LookSpeedX", 170f, description: "Player 2 turn speed, degrees per second at full stick.");
            _lookY = _cat.CreateEntry("LookSpeedY", 110f, description: "Player 2 look up/down speed, degrees per second at full stick.");
            _invertY = _cat.CreateEntry("InvertY", false, description: "Invert player 2's look up/down.");
            _deadzone = _cat.CreateEntry("StickDeadzone", 0.18f, description: "Stick deadzone for player 2.");
            _hideOwnBody = _cat.CreateEntry("HidePlayer2Body", false, description: "Hide player 2's whole body in their own view (otherwise only the head is hidden).");
            _startJoins = _cat.CreateEntry("ControllerStartJoins", true, description: "Pressing Start on a controller that player 1 is not using adds player 2 on it.");
            _showAllRooms = _cat.CreateEntry("DrawWholeDungeon", false, description: "Draw and light the entire dungeon while player 2 is in, instead of only the rooms around each player. Much slower; only for troubleshooting.");
            _showKeys = _cat.CreateEntry("ShowKeys", true, description: "Show the mod's keys along the top of the screen between matches.");
            _joinKey = _cat.CreateEntry("JoinLeaveKey", Key.F6, description: "Keyboard key that adds/removes player 2 (controller: Start to join, hold Back+Start to leave).");
            _lightLog = _cat.CreateEntry("WriteLightingLog", false, description: "Write lighting details to the log (for reporting a too-dark picture). Costs some speed; leave off otherwise.");
            _layoutKey = _cat.CreateEntry("LayoutKey", Key.F7, description: "Keyboard key that switches between side-by-side and top/bottom.");
        }

        /// <summary>True on the frame the given keyboard key goes down.</summary>
        public static bool KeyDown(Key key)
        {
            var kb = Keyboard.current;
            if (kb == null || key == Key.None) return false;
            try { return kb[key].wasPressedThisFrame; } catch { return false; }
        }

        public static void SetLookSpeedX(float v) { _lookX.Value = Mathf.Clamp(Mathf.Round(v / 5f) * 5f, 10f, 720f); }
        public static void SetLookSpeedY(float v) { _lookY.Value = Mathf.Clamp(Mathf.Round(v / 5f) * 5f, 10f, 720f); }
        public static void SetInvertY(bool v) { _invertY.Value = v; }
        public static void SetDeadzone(float v) { _deadzone.Value = Mathf.Clamp(Mathf.Round(v * 100f) / 100f, 0f, 0.9f); }

        public static void Save()
        {
            try { _cat.SaveToFile(false); } catch { }
        }
    }
}
