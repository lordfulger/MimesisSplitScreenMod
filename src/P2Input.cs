using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using PadAction = Mimic.InputSystem.InputAction;

namespace SplitScreen
{
    /// <summary>Reads player 2's controller directly, bypassing the game's single-player input manager.</summary>
    internal static class P2Input
    {
        /// <summary>Player 2's controller: the one they joined with, else the best guess for a new join.</summary>
        public static Gamepad Pad
        {
            get
            {
                var bound = InputIsolation.P2Pad;
                if (bound != null) return bound.added ? bound : null;
                return Candidate();
            }
        }

        /// <summary>Which controller a keyboard-triggered join should give to player 2.</summary>
        public static Gamepad Candidate()
        {
            var all = Gamepad.all;
            if (all.Count == 0) return null;
            int i = Prefs.GamepadIndex;
            if (i >= 0) return all[Mathf.Min(i, all.Count - 1)];
            if (all.Count == 1) return all[0];
            // Several: leave the one player 1 touched last to player 1.
            var p1 = InputIsolation.LastActivePad;
            for (int k = all.Count - 1; k >= 0; k--)
                if (all[k] != p1) return all[k];
            return all[all.Count - 1];
        }

        /// <summary>Explain why no controller is usable, and write everything the game can see to the log.</summary>
        public static string WhyNoController()
        {
            string seen = null;
            try
            {
                MelonLoader.MelonLogger.Msg("no gamepad available. Input devices the game can see:");
                foreach (var d in UnityEngine.InputSystem.InputSystem.devices)
                {
                    var desc = d.description;
                    MelonLoader.MelonLogger.Msg($"  {d.displayName} | layout {d.layout} | type {d.GetType().Name} | interface {desc.interfaceName} | product '{desc.product}' | maker '{desc.manufacturer}' | enabled {d.enabled}");
                    if (d is Keyboard || d is Mouse || d is Gamepad) continue;
                    if (d is Joystick || desc.interfaceName == "HID") seen = string.IsNullOrEmpty(desc.product) ? d.displayName : desc.product;
                }
                foreach (var u in UnityEngine.InputSystem.InputSystem.GetUnsupportedDevices())
                    MelonLoader.MelonLogger.Msg($"  (unsupported) interface {u.interfaceName} | product '{u.product}' | maker '{u.manufacturer}'");
            }
            catch (System.Exception e) { MelonLoader.MelonLogger.Warning($"listing devices failed: {e.Message}"); }

            MelonLoader.MelonLogger.Msg("  direct read: " + XInputFallback.Status);
            if (seen != null)
                return $"'{seen}' is connected, but the game sees it as a generic joystick, not a gamepad. In Steam > MIMESIS > Properties > Controller, change the Steam Input setting and restart the game.";
            return "No controller is reaching the game. Steam is probably turning it into keyboard and mouse: in Steam > MIMESIS > Properties > Controller choose 'Disable Steam Input', then restart the game.";
        }

        /// <summary>A controller that pressed Start this frame and is free to become player 2's.</summary>
        public static Gamepad StartPressedOn()
        {
            bool p1OnPad = false;
            try { p1OnPad = Hub.s != null && Hub.s.inputman != null && Hub.s.inputman.lastInputDevice == Mimic.InputSystem.InputDevice.Gamepad; } catch { }
            foreach (var pad in Gamepad.all)
            {
                if (!pad.startButton.wasPressedThisFrame || pad.selectButton.isPressed) continue;
                // Player 1 pausing on their own controller is not a join.
                if (p1OnPad && (pad == InputIsolation.LastActivePad || Gamepad.all.Count == 1)) continue;
                return pad;
            }
            return null;
        }

        private static Vector2 Dead(Vector2 v)
        {
            float dz = Prefs.Deadzone;
            float m = v.magnitude;
            if (m <= dz) return Vector2.zero;
            return v / m * Mathf.Clamp01((m - dz) / (1f - dz));
        }

        /// <summary>Set while player 2's controller is busy with a menu, so their character stands still.</summary>
        public static bool Blocked;

        public static Vector2 Move { get { var p = Pad; return p == null || Blocked || P2Menu.Open ? Vector2.zero : Dead(p.leftStick.ReadValue()); } }
        public static Vector2 Look { get { var p = Pad; return p == null || Blocked || P2Menu.Open ? Vector2.zero : Dead(p.rightStick.ReadValue()); } }

        /// <summary>The controller button that stands in for a game action, or null if player 2 has none.</summary>
        public static ButtonControl Button(PadAction action)
        {
            var p = Pad;
            if (p == null || Blocked || P2Menu.Open) return null;
            switch (action)
            {
                case PadAction.Jump: return p.buttonSouth;
                case PadAction.Interact: return p.buttonWest;
                case PadAction.DropItemOnHand: return p.buttonEast;
                case PadAction.ReloadWeapon: return p.buttonNorth;
                case PadAction.FireWeapon: return p.rightTrigger;
                case PadAction.FireWeapon2: return p.leftTrigger;
                case PadAction.Run: return p.leftStickButton;
                case PadAction.UI_NEXT: return p.rightShoulder;
                case PadAction.UI_PREV: return p.leftShoulder;
                case PadAction.NextSpectatorTarget: return p.rightShoulder;
                case PadAction.PreviousSpectatorTarget: return p.leftShoulder;
                default: return null;
            }
        }

        public static bool Pressed(PadAction a) { var b = Button(a); return b != null && b.wasPressedThisFrame; }
        public static bool Released(PadAction a) { var b = Button(a); return b != null && b.wasReleasedThisFrame; }
        public static bool Held(PadAction a) { var b = Button(a); return b != null && b.isPressed; }

        public static bool StartHeld { get { var p = Pad; return p != null && p.startButton.isPressed; } }
        public static bool BackHeld { get { var p = Pad; return p != null && p.selectButton.isPressed; } }
    }
}
