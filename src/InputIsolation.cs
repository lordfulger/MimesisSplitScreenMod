using System;
using MelonLoader;
using Mimic.InputSystem;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using GameDevice = Mimic.InputSystem.InputDevice;

namespace SplitScreen
{
    /// <summary>
    /// The game listens to keyboard, mouse and whichever controller was touched last, as one player.
    /// While player 2 is in, player 2 owns one controller and player 1 keeps keyboard + mouse and,
    /// if a second controller is connected, that one.
    /// </summary>
    internal static class InputIsolation
    {
        public static bool Applied { get; private set; }

        /// <summary>Player 2's controller while they are in.</summary>
        public static Gamepad P2Pad { get; private set; }

        /// <summary>Player 1's controller while player 2 is in; null = keyboard and mouse only.</summary>
        public static Gamepad P1Pad { get; private set; }

        /// <summary>The controller that last did something other than press Start.</summary>
        public static Gamepad LastActivePad { get; private set; }

        /// <summary>Set while the mod itself is switching player 1's device, so the guard lets it through.</summary>
        public static bool SettingDevice { get; private set; }

        private static bool Usable(Gamepad pad) { return pad != null && pad.added; }

        public static bool PadActive(Gamepad p, bool includeStart = true)
        {
            if (!Usable(p)) return false;
            try
            {
                if (p.leftStick.ReadValue().sqrMagnitude > 0.06f || p.rightStick.ReadValue().sqrMagnitude > 0.06f) return true;
                if (p.buttonSouth.isPressed || p.buttonEast.isPressed || p.buttonWest.isPressed || p.buttonNorth.isPressed) return true;
                if (p.leftShoulder.isPressed || p.rightShoulder.isPressed || p.leftTrigger.isPressed || p.rightTrigger.isPressed) return true;
                if (p.leftStickButton.isPressed || p.rightStickButton.isPressed) return true;
                if (p.dpad.up.isPressed || p.dpad.down.isPressed || p.dpad.left.isPressed || p.dpad.right.isPressed) return true;
                if (includeStart && (p.startButton.isPressed || p.selectButton.isPressed)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>Every frame: remember who touched a controller last, and notice unplugged ones.</summary>
        public static void Track()
        {
            foreach (var pad in Gamepad.all)
                if (PadActive(pad, includeStart: false)) LastActivePad = pad;
            if (LastActivePad != null && !LastActivePad.added) LastActivePad = null;

            if (!Applied) return;
            NarrowMenus();
            if (P1Pad != null && !P1Pad.added) { P1Pad = null; Rebind(); }
            if (P1Pad == null)
            {
                // A second controller plugged in after player 2 joined goes to player 1.
                foreach (var pad in Gamepad.all)
                    if (pad != P2Pad && pad.added) { P1Pad = pad; Rebind(); break; }
            }
        }

        public static void Apply(Gamepad p2)
        {
            Applied = true;
            P2Pad = p2;
            P1Pad = null;
            if (Usable(LastActivePad) && LastActivePad != p2) P1Pad = LastActivePad;
            else
                foreach (var pad in Gamepad.all)
                    if (pad != p2 && pad.added) { P1Pad = pad; break; }
            Rebind();
        }

        public static void Restore()
        {
            if (!Applied) return;
            Applied = false;
            P1Pad = null;
            P2Pad = null;
            Rebind();
            try { if (_menuActions != null) _menuActions.devices = null; } catch { }
            _menuActions = null;
        }

        private static InputActionAsset _menuActions;
        private static Gamepad _menuPad;
        private static int _menuDevices;

        /// <summary>The game's menus listen to every controller; leave player 2's out.</summary>
        private static void NarrowMenus()
        {
            try
            {
                var es = UnityEngine.EventSystems.EventSystem.current;
                var module = es != null ? es.currentInputModule as UnityEngine.InputSystem.UI.InputSystemUIInputModule : null;
                var asset = module != null ? module.actionsAsset : null;
                if (asset == null) return;
                int count = InputSystem.devices.Count;
                if (asset == _menuActions && _menuPad == P1Pad && _menuDevices == count) return;
                if (_menuActions != null && asset != _menuActions) _menuActions.devices = null;
                var list = new System.Collections.Generic.List<UnityEngine.InputSystem.InputDevice>();
                foreach (var d in InputSystem.devices)
                {
                    if (d is Gamepad ? d != P1Pad : d is Joystick) continue;
                    list.Add(d);
                }
                asset.devices = list.ToArray();
                _menuActions = asset; _menuPad = P1Pad; _menuDevices = count;
            }
            catch (Exception e)
            {
                if (!_menusReported) { _menusReported = true; MelonLogger.Warning("could not keep player 2's controller out of player 1's menus: " + e.Message); }
            }
        }

        private static bool _menusReported;

        /// <summary>The controller button player 1 pressed this frame, by the game's names, or null.</summary>
        public static string P1PressedKey()
        {
            var p = P1Pad;
            if (!Usable(p)) return null;
            foreach (var b in InputManager.GamepadTable)
                if (b.Item2(p).wasPressedThisFrame) return b.Item1;
            return null;
        }

        /// <summary>Have the game rebuild its button bindings; our hook then narrows them to player 1's devices.</summary>
        private static void Rebind()
        {
            try
            {
                var im = Hub.s != null ? Hub.s.inputman : null;
                if (im != null) im.RefreshInputAssign();
            }
            catch (Exception e) { MelonLogger.Warning($"rebuilding controller bindings failed: {e.Message}"); }
        }

        /// <summary>
        /// The game binds controller buttons to whichever controller was "current" at the time.
        /// Move every controller binding onto player 1's controller, or drop it if they have none.
        /// </summary>
        public static void Narrow()
        {
            if (!Applied) return;
            try
            {
                var im = Hub.s != null ? Hub.s.inputman : null;
                if (im == null) return;
                Gamepad p1 = Usable(P1Pad) ? P1Pad : null;
                foreach (var state in im.states.Values)
                {
                    var list = state.assignedButtons;
                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        var b = list[i];
                        if (b == null || !(b.device is Gamepad from) || from == p1) continue;
                        list.RemoveAt(i);
                        if (p1 == null) continue;
                        ButtonControl twin = Twin(b, from, p1);
                        if (twin != null && !list.Contains(twin)) list.Add(twin);
                    }
                }
            }
            catch (Exception e) { MelonLogger.Warning($"could not separate the controllers: {e.Message}"); }
        }

        /// <summary>The same button on another controller.</summary>
        private static ButtonControl Twin(ButtonControl b, Gamepad from, Gamepad to)
        {
            try
            {
                string devicePath = from.path, path = b.path;
                if (!path.StartsWith(devicePath) || path.Length <= devicePath.Length + 1) return null;
                return to.TryGetChildControl(path.Substring(devicePath.Length + 1)) as ButtonControl;
            }
            catch { return null; }
        }

        /// <summary>
        /// Runs right after the game's own input pass, which may have looked at player 2's controller.
        /// Redo the parts that depend on "the" controller using player 1's devices only.
        /// </summary>
        public static void AfterGameInput(InputManager im)
        {
            if (!Applied) return;
            Gamepad p1 = Usable(P1Pad) ? P1Pad : null;
            var kb = Keyboard.current;
            var mouse = Mouse.current;

            bool keys = kb != null && kb.anyKey.wasPressedThisFrame;
            bool click = mouse != null && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame || mouse.middleButton.wasPressedThisFrame);
            if (keys || click) SetDevice(im, GameDevice.KeyboardMouse);
            else if (p1 != null && PadActive(p1)) SetDevice(im, GameDevice.Gamepad);
            else if (p1 == null) SetDevice(im, GameDevice.KeyboardMouse);

            if (im._lastInputDevice == GameDevice.Gamepad && p1 != null)
            {
                im.gamepadLeftStick = p1.leftStick.ReadValue();
                im.gamepadRightStick = p1.rightStick.ReadValue();
                im.mouseMovement = Vector2.zero;

                // If player 2's controller was idle the game may have skipped its pass entirely;
                // make sure buttons player 1 is holding still count.
                foreach (var state in im.states.Values)
                {
                    if (state.action == Mimic.InputSystem.InputAction.Run) continue; // sprint is a toggle the game tracks itself
                    for (int i = 0; i < state.assignedButtons.Count; i++)
                    {
                        var b = state.assignedButtons[i];
                        if (b == null || b.device != p1) continue;
                        state.wasPressedThisFrame |= b.wasPressedThisFrame;
                        state.wasRelesedThisFrame |= b.wasReleasedThisFrame;
                        state.isPressed |= b.isPressed;
                    }
                }
            }
            else
            {
                im.gamepadLeftStick = Vector2.zero;
                im.gamepadRightStick = Vector2.zero;
                im.mouseMovement = mouse != null ? new Vector2(mouse.delta.x.ReadValue(), mouse.delta.y.ReadValue()) : Vector2.zero;
            }
        }

        private static void SetDevice(InputManager im, GameDevice device)
        {
            if (im._lastInputDevice == device) return;
            SettingDevice = true;
            try { im.lastInputDevice = device; }
            finally { SettingDevice = false; }
        }
    }
}
