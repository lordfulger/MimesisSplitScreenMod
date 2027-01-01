using System;
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SplitScreen
{
    /// <summary>
    /// The settings and look windows of the Mimesis menu mods are laid out for the whole screen. While
    /// the screen is split they are player 1's, so draw them (and read the mouse for them) inside
    /// player 1's part of the screen. Those mods are not referenced; their window class is found by name.
    /// </summary>
    internal static class P1Panels
    {
        private sealed class Kind
        {
            public FieldInfo Input, X, Y, Held, W, H;
            public Type InputType;
        }

        private static readonly System.Collections.Generic.Dictionary<Type, Kind> _kinds = new System.Collections.Generic.Dictionary<Type, Kind>();
        private static bool _done;

        public static void Hook(HarmonyLib.Harmony harmony)
        {
            if (_done) return;
            _done = true;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    Type canvas = asm.GetType("MimesisUi.PanelCanvas", false);
                    Type input = asm.GetType("MimesisUi.PanelInput", false);
                    if (canvas == null || input == null) continue;
                    const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    var k = new Kind
                    {
                        InputType = input, Input = canvas.GetField("_input", all),
                        X = input.GetField("X"), Y = input.GetField("Y"), Held = input.GetField("Held"),
                        W = input.GetField("ScreenWidth"), H = input.GetField("ScreenHeight"),
                    };
                    MethodInfo draw = canvas.GetMethod("Draw", all), read = canvas.GetMethod("ReadInput", all);
                    if (k.Input == null || k.X == null || k.Y == null || k.Held == null || k.W == null || k.H == null || draw == null || read == null) continue;
                    _kinds[canvas] = k;
                    harmony.Patch(draw, prefix: new HarmonyMethod(typeof(P1Panels).GetMethod(nameof(Draw), BindingFlags.Static | BindingFlags.NonPublic)));
                    harmony.Patch(read, postfix: new HarmonyMethod(typeof(P1Panels).GetMethod(nameof(Read), BindingFlags.Static | BindingFlags.NonPublic)));
                    MelonLogger.Msg($"windows of {asm.GetName().Name} stay in player 1's part of the screen while split.");
                }
                catch (Exception e) { MelonLogger.Warning($"could not fit the windows of {asm.GetName().Name} to player 1's part of the screen: {e.Message}"); }
            }
        }

        private static bool Mine(object window) { return SplitView.Splitting && !ReferenceEquals(window, SplitScreenApi.Player2Window); }

        /// <summary>The window's kind; windows are usually subclasses of the canvas type that was hooked.</summary>
        private static bool Find(object window, out Kind k)
        {
            k = null;
            if (window == null) return false;
            Type first = window.GetType();
            for (Type t = first; t != null; t = t.BaseType)
                if (_kinds.TryGetValue(t, out k)) { if (t != first) _kinds[first] = k; return true; }
            return false;
        }

        /// <summary>The windows are about 840 x 960 units at most; shrink to fit.</summary>
        private static float Scale(Rect half)
        {
            float normal = Mathf.Max(0.5f, Screen.height / 1080f);
            return Mathf.Max(0.3f, Mathf.Min(normal, Mathf.Min(half.width / 840f, half.height / 960f)));
        }

        private static bool Draw(object __instance, Delegate panel)
        {
            if (panel == null || !Mine(__instance) || !Find(__instance, out var k)) return true;
            if (Event.current.type != EventType.Repaint) return false;
            Rect half = SplitView.P1GuiRect;
            float s = Scale(half);
            Matrix4x4 matrix = GUI.matrix;
            int depth = GUI.depth;
            GUI.matrix = Matrix4x4.TRS(new Vector3(half.x, half.y, 0f), Quaternion.identity, new Vector3(s, s, 1f));
            GUI.depth = -1000;
            object input = k.Input.GetValue(__instance);
            object next = Activator.CreateInstance(k.InputType); // what the window keeps for the next frame
            k.X.SetValue(next, k.X.GetValue(input)); k.Y.SetValue(next, k.Y.GetValue(input)); k.Held.SetValue(next, k.Held.GetValue(input));
            k.Input.SetValue(__instance, next);
            k.W.SetValue(input, half.width / s);
            k.H.SetValue(input, half.height / s);
            try { panel.DynamicInvoke(input); }
            catch (TargetInvocationException e) { MelonLogger.Warning("a mod window failed to draw: " + (e.InnerException ?? e).Message); }
            finally
            {
                GUI.color = GUI.contentColor = Color.white;
                GUI.matrix = matrix;
                GUI.depth = depth;
            }
            return false;
        }

        private static void Read(object __instance)
        {
            try
            {
                if (!Mine(__instance) || !Find(__instance, out var k)) return;
                Mouse mouse = Mouse.current;
                if (mouse == null) return;
                Rect half = SplitView.P1GuiRect;
                float s = Scale(half);
                Vector2 at = mouse.position.ReadValue();
                object input = k.Input.GetValue(__instance);
                k.X.SetValue(input, (at.x - half.x) / s);
                k.Y.SetValue(input, (Screen.height - at.y - half.y) / s);
                k.Input.SetValue(__instance, input);
            }
            catch { }
        }
    }
}
