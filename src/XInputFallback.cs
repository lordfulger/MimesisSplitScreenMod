using System;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace SplitScreen
{
    /// <summary>
    /// Safety net for controllers Windows has but the game's input system does not report.
    /// Reads Xbox-style controllers straight from Windows (XInput) and presents each one to the
    /// game as an ordinary gamepad. Does nothing while the game sees a controller by itself.
    /// </summary>
    internal static class XInputFallback
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct XGamepad
        {
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LX, LY, RX, RY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XState
        {
            public uint Packet;
            public XGamepad Pad;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] private static extern uint Get14(uint index, out XState state);
        [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")] private static extern uint Get13(uint index, out XState state);
        [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] private static extern uint Get910(uint index, out XState state);

        private const string Tag = "SplitScreenXInput";
        private static int _api = -1;           // which DLL works; -2 = none
        private static bool _disabled, _announced;
        private static readonly Gamepad[] _virtual = new Gamepad[4];
        private static readonly uint[] _packet = new uint[4];
        private static readonly bool[] _connected = new bool[4];
        private static float _nextScan;

        public static string Status
        {
            get
            {
                if (_disabled) return "off after an error";
                if (_api == -2) return "XInput not available";
                if (_api == -1) return "not tried yet";
                int n = 0; foreach (var c in _connected) if (c) n++;
                return $"XInput working, Windows reports {n} controller(s) to the game; Bluetooth joystick read: {HidXboxFallback.Count}";
            }
        }

        public static int Count
        {
            get { int n = 0; foreach (var v in _virtual) if (v != null) n++; return n; }
        }

        private static bool TryGet(uint i, out XState s)
        {
            s = default(XState);
            if (_api == -2) return false;
            if (_api >= 0) return Call(_api, i, out s) == 0;
            for (int api = 0; api < 3; api++)
            {
                try { uint r = Call(api, i, out s); _api = api; return r == 0; }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
            }
            _api = -2;
            MelonLogger.Msg("XInput is not available here; relying on the game's own controller detection.");
            return false;
        }

        private static uint Call(int api, uint i, out XState s)
        {
            switch (api)
            {
                case 0: return Get14(i, out s);
                case 1: return Get13(i, out s);
                default: return Get910(i, out s);
            }
        }

        private static bool IsOurs(Gamepad g)
        {
            foreach (var v in _virtual) if (v == g) return true;
            return false;
        }

        public static void Update()
        {
            if (_disabled) return;
            try
            {
                bool gameSeesOne = false;
                foreach (var g in Gamepad.all) if (!IsOurs(g) && !HidXboxFallback.IsOurs(g)) { gameSeesOne = true; break; }

                if (gameSeesOne)
                {
                    // The game found controllers itself; step aside so nothing is counted twice.
                    for (int i = 0; i < 4; i++) Remove(i);
                    HidXboxFallback.Update(true);
                    return;
                }

                bool anyX = false;
                foreach (var c in _connected) if (c) { anyX = true; break; }
                HidXboxFallback.Update(anyX);

                // Looking for controllers that are not there is slow, so only do that once a second.
                bool scan = Time.unscaledTime >= _nextScan;
                if (scan) _nextScan = Time.unscaledTime + 1f;

                for (int i = 0; i < 4; i++)
                {
                    if (!_connected[i] && !scan) continue;
                    XState s;
                    _connected[i] = TryGet((uint)i, out s);
                    if (!_connected[i]) { Remove(i); continue; }

                    if (_virtual[i] == null)
                    {
                        _virtual[i] = InputSystem.AddDevice<Gamepad>($"{Tag}{i + 1}");
                        _packet[i] = s.Packet - 1;
                        if (!_announced)
                        {
                            _announced = true;
                            MelonLogger.Msg("The game did not report any controller, but Windows has one. Reading it directly.");
                        }
                    }
                    if (s.Packet == _packet[i]) continue;
                    _packet[i] = s.Packet;
                    InputSystem.QueueStateEvent(_virtual[i], Convert(s.Pad));
                }
            }
            catch (Exception e)
            {
                _disabled = true;
                MelonLogger.Warning($"reading controllers directly failed and is now off: {e.Message}");
            }
        }

        private static void Remove(int i)
        {
            if (_virtual[i] == null) return;
            try { InputSystem.RemoveDevice(_virtual[i]); } catch { }
            _virtual[i] = null;
        }

        private static float Axis(short v) { return Mathf.Clamp(v / 32767f, -1f, 1f); }

        private static GamepadState Convert(XGamepad p)
        {
            var st = new GamepadState
            {
                leftStick = new Vector2(Axis(p.LX), Axis(p.LY)),
                rightStick = new Vector2(Axis(p.RX), Axis(p.RY)),
                leftTrigger = p.LeftTrigger / 255f,
                rightTrigger = p.RightTrigger / 255f,
            };
            ushort b = p.Buttons;
            return st
                .WithButton(GamepadButton.DpadUp, (b & 0x0001) != 0)
                .WithButton(GamepadButton.DpadDown, (b & 0x0002) != 0)
                .WithButton(GamepadButton.DpadLeft, (b & 0x0004) != 0)
                .WithButton(GamepadButton.DpadRight, (b & 0x0008) != 0)
                .WithButton(GamepadButton.Start, (b & 0x0010) != 0)
                .WithButton(GamepadButton.Select, (b & 0x0020) != 0)
                .WithButton(GamepadButton.LeftStick, (b & 0x0040) != 0)
                .WithButton(GamepadButton.RightStick, (b & 0x0080) != 0)
                .WithButton(GamepadButton.LeftShoulder, (b & 0x0100) != 0)
                .WithButton(GamepadButton.RightShoulder, (b & 0x0200) != 0)
                .WithButton(GamepadButton.South, (b & 0x1000) != 0)
                .WithButton(GamepadButton.East, (b & 0x2000) != 0)
                .WithButton(GamepadButton.West, (b & 0x4000) != 0)
                .WithButton(GamepadButton.North, (b & 0x8000) != 0);
        }
    }
}
