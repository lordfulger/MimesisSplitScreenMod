using System;
using System.Collections.Generic;
using System.Text;
using MelonLoader;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace SplitScreen
{
    /// <summary>
    /// Second safety net: an Xbox controller on Bluetooth that Windows only exposes as a plain
    /// HID joystick (no XInput). Decodes its raw reports and presents it to the game as a gamepad.
    /// </summary>
    internal static class HidXboxFallback
    {
        private sealed class Slot
        {
            public Gamepad Virtual;
            public byte[] Last = new byte[0];
            public bool Logged;
            public InputControl X, Y, Z, Rz, Rx, Ry;
            public UnityEngine.InputSystem.Controls.DpadControl Hat;
            public UnityEngine.InputSystem.Controls.ButtonControl[] Buttons = new UnityEngine.InputSystem.Controls.ButtonControl[16];
            public bool WindowsStyle;
        }

        private static readonly Dictionary<InputDevice, Slot> _slots = new Dictionary<InputDevice, Slot>();
        private static readonly List<InputDevice> _gone = new List<InputDevice>();
        private static bool _disabled;
        private static float _nextScan;

        public static int Count => _slots.Count;

        public static bool IsOurs(Gamepad g)
        {
            foreach (var s in _slots.Values) if (s.Virtual == g) return true;
            return false;
        }

        /// <summary>Microsoft controllers that speak the Bluetooth LE report format.</summary>
        private static bool IsXboxBluetooth(InputDevice d)
        {
            if (d is Gamepad || d is Keyboard || d is Mouse) return false;
            var desc = d.description;
            if (desc.interfaceName != "HID") return false;
            string caps = desc.capabilities ?? "";
            if (!caps.Contains("\"vendorId\":1118")) return false; // 0x045E
            // 0x0B20 / 0x0B13 Xbox Wireless, 0x0B05 / 0x0B22 Elite Series 2
            return caps.Contains("\"productId\":2848") || caps.Contains("\"productId\":2835")
                || caps.Contains("\"productId\":2821") || caps.Contains("\"productId\":2850");
        }

        public static void Update(bool gameSeesRealPad)
        {
            if (_disabled) return;
            try
            {
                if (gameSeesRealPad) { Clear(); return; }

                if (Time.unscaledTime >= _nextScan)
                {
                    _nextScan = Time.unscaledTime + 1f;
                    foreach (var d in InputSystem.devices)
                    {
                        if (_slots.ContainsKey(d) || !IsXboxBluetooth(d)) continue;
                        var slot = new Slot { Virtual = InputSystem.AddDevice<Gamepad>("SplitScreenXboxBT" + (_slots.Count + 1)) };
                        _slots[d] = slot;
                        MelonLogger.Msg($"'{d.displayName}' is an Xbox controller that Windows only offers as a joystick. Reading it directly.");
                    }
                }

                _gone.Clear();
                foreach (var kv in _slots)
                {
                    if (!kv.Key.added) { _gone.Add(kv.Key); continue; }
                    Pump(kv.Key, kv.Value);
                }
                foreach (var d in _gone) Remove(d);
            }
            catch (Exception e)
            {
                _disabled = true;
                MelonLogger.Warning($"reading the Bluetooth controller directly failed and is now off: {e}");
            }
        }

        private static void Clear()
        {
            if (_slots.Count == 0) return;
            _gone.Clear();
            _gone.AddRange(_slots.Keys);
            foreach (var d in _gone) Remove(d);
        }

        private static void Remove(InputDevice d)
        {
            Slot s;
            if (!_slots.TryGetValue(d, out s)) return;
            try { InputSystem.RemoveDevice(s.Virtual); } catch { }
            _slots.Remove(d);
        }

        private static unsafe void Pump(InputDevice d, Slot slot)
        {
            int size = (int)((d.stateBlock.sizeInBits + 7) / 8);
            if (size < 8 || size > 256) return;
            byte* p = stackalloc byte[size];
            d.CopyState(p, size);

            bool changed = slot.Last.Length != size;
            if (changed) slot.Last = new byte[size];
            for (int i = 0; i < size; i++)
            {
                if (slot.Last[i] != p[i]) { slot.Last[i] = p[i]; changed = true; }
            }
            if (!changed) return;
            byte[] b = slot.Last;

            if (!slot.Logged)
            {
                slot.Logged = true;
                Describe(d, slot, b);
            }
            if (slot.X == null || slot.Y == null) return; // layout not understood; better no input than wrong input

            var st = new GamepadState { leftStick = new Vector2(Read(d, slot.X, b), -Read(d, slot.Y, b)) };

            if (slot.WindowsStyle)
            {
                // Windows' own presentation: right stick on Rx/Ry, both triggers share the Z axis.
                st.rightStick = new Vector2(Read(d, slot.Rx, b), -Read(d, slot.Ry, b));
                float z = slot.Z != null ? Read(d, slot.Z, b) : 0f;
                st.leftTrigger = Mathf.Clamp01(z);
                st.rightTrigger = Mathf.Clamp01(-z);
                st = st
                    .WithButton(GamepadButton.South, Btn(slot, 1)).WithButton(GamepadButton.East, Btn(slot, 2))
                    .WithButton(GamepadButton.West, Btn(slot, 3)).WithButton(GamepadButton.North, Btn(slot, 4))
                    .WithButton(GamepadButton.LeftShoulder, Btn(slot, 5)).WithButton(GamepadButton.RightShoulder, Btn(slot, 6))
                    .WithButton(GamepadButton.Select, Btn(slot, 7)).WithButton(GamepadButton.Start, Btn(slot, 8))
                    .WithButton(GamepadButton.LeftStick, Btn(slot, 9)).WithButton(GamepadButton.RightStick, Btn(slot, 10));
            }
            else
            {
                // The controller's raw Bluetooth layout: right stick on Z/Rz, triggers follow the sticks.
                st.rightStick = new Vector2(Read(d, slot.Z, b), -Read(d, slot.Rz, b));
                int o = Offset(d, slot.X);
                if (o + 12 <= b.Length)
                {
                    st.leftTrigger = Mathf.Clamp01((b[o + 8] | (b[o + 9] << 8)) / 1023f);
                    st.rightTrigger = Mathf.Clamp01((b[o + 10] | (b[o + 11] << 8)) / 1023f);
                }
                st = st
                    .WithButton(GamepadButton.South, Btn(slot, 1)).WithButton(GamepadButton.East, Btn(slot, 2))
                    .WithButton(GamepadButton.West, Btn(slot, 4)).WithButton(GamepadButton.North, Btn(slot, 5))
                    .WithButton(GamepadButton.LeftShoulder, Btn(slot, 7)).WithButton(GamepadButton.RightShoulder, Btn(slot, 8))
                    .WithButton(GamepadButton.Select, Btn(slot, 11)).WithButton(GamepadButton.Start, Btn(slot, 12))
                    .WithButton(GamepadButton.LeftStick, Btn(slot, 14)).WithButton(GamepadButton.RightStick, Btn(slot, 15));
            }

            if (slot.Hat != null)
            {
                st = st
                    .WithButton(GamepadButton.DpadUp, slot.Hat.up.isPressed).WithButton(GamepadButton.DpadDown, slot.Hat.down.isPressed)
                    .WithButton(GamepadButton.DpadLeft, slot.Hat.left.isPressed).WithButton(GamepadButton.DpadRight, slot.Hat.right.isPressed);
            }
            InputSystem.QueueStateEvent(slot.Virtual, st);
        }

        private static bool Btn(Slot slot, int number)
        {
            var c = number <= slot.Buttons.Length ? slot.Buttons[number - 1] : null;
            return c != null && c.isPressed;
        }

        private static int Offset(InputDevice d, InputControl c)
        {
            return (int)c.stateBlock.byteOffset - (int)d.stateBlock.byteOffset;
        }

        /// <summary>Read an axis straight from the report: the game's input system tells us where it is, we do the maths.</summary>
        private static float Read(InputDevice d, InputControl c, byte[] b)
        {
            if (c == null) return 0f;
            int o = Offset(d, c);
            int bits = (int)c.stateBlock.sizeInBits;
            if (o < 0 || c.stateBlock.bitOffset != 0) return 0f;
            float v;
            if (bits == 16 && o + 2 <= b.Length) v = ((b[o] | (b[o + 1] << 8)) - 32768) / 32767f;
            else if (bits == 8 && o + 1 <= b.Length) v = (b[o] - 128) / 127f;
            else return 0f;
            v = Mathf.Clamp(v, -1f, 1f);
            return Mathf.Abs(v) < 0.08f ? 0f : v; // resting sticks are never exactly centred
        }

        /// <summary>Find the controller's sticks and buttons by the names the input system gave them, and log it all once.</summary>
        private static void Describe(InputDevice d, Slot slot, byte[] first)
        {
            slot.X = d.TryGetChildControl("stick/x") ?? d.TryGetChildControl("x");
            slot.Y = d.TryGetChildControl("stick/y") ?? d.TryGetChildControl("y");
            slot.Z = d.TryGetChildControl("z");
            slot.Rz = d.TryGetChildControl("rz");
            slot.Rx = d.TryGetChildControl("rx");
            slot.Ry = d.TryGetChildControl("ry");
            slot.Hat = d.TryGetChildControl("hat") as UnityEngine.InputSystem.Controls.DpadControl;
            slot.WindowsStyle = slot.Rx != null && slot.Ry != null;
            slot.Buttons = new UnityEngine.InputSystem.Controls.ButtonControl[16];
            slot.Buttons[0] = d.TryGetChildControl("trigger") as UnityEngine.InputSystem.Controls.ButtonControl
                           ?? d.TryGetChildControl("button1") as UnityEngine.InputSystem.Controls.ButtonControl;
            for (int i = 2; i <= 16; i++)
                slot.Buttons[i - 1] = d.TryGetChildControl("button" + i) as UnityEngine.InputSystem.Controls.ButtonControl;

            var hex = new StringBuilder();
            for (int i = 0; i < first.Length && i < 24; i++) hex.Append(first[i].ToString("X2")).Append(' ');
            var names = new StringBuilder();
            try
            {
                foreach (var c in d.allControls)
                    if (c.parent == d || (c.parent != null && c.parent.name == "stick"))
                        names.Append($"{c.name}@{Offset(d, c)}.{c.stateBlock.bitOffset}/{c.stateBlock.sizeInBits} ");
            }
            catch { }
            MelonLogger.Msg($"  first report ({first.Length} bytes): {hex}");
            MelonLogger.Msg($"  layout: {(slot.X == null ? "NOT UNDERSTOOD" : slot.WindowsStyle ? "Windows style (Rx/Ry, shared trigger axis)" : "Bluetooth style (Z/Rz)")}; controls: {names}");
        }
    }
}
