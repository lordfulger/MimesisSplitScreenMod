using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(SplitScreen.Core), "SplitScreen", SplitScreen.Core.Version, "Lordfulger")]
[assembly: MelonGame("ReLUGames", "MIMESIS")]

namespace SplitScreen
{
    public sealed class Core : MelonMod
    {
        public override void OnInitializeMelon()
        {
            Prefs.Init();
            LoggerInstance.Msg("SplitScreen loaded. Host a game, then press Start on a controller (or F6) to add player 2.");
        }

        private bool _panelsHooked;
        public const string Version = "0.8.20";

        public override void OnUpdate()
        {
            if (!Prefs.Enabled) return;
            if (!_panelsHooked && Time.frameCount > 5) { _panelsHooked = true; try { P1Panels.Hook(HarmonyInstance); } catch (System.Exception e) { LoggerInstance.Warning(e.Message); } }
            XInputFallback.Update();
            P2Manager.Update();

            if (Prefs.LightingLog && Prefs.KeyDown(UnityEngine.InputSystem.Key.F10)) SplitView.NextLightingTest();
            if (Prefs.KeyDown(Prefs.LayoutKey))
            {
                Prefs.SideBySide = !Prefs.SideBySide;
                Prefs.Save();
            }
        }

        public override void OnLateUpdate()
        {
            if (!Prefs.Enabled) return;
            P2Manager.LateUpdate();
            CutsceneWatch.Tick();
            SplitView.LateUpdate();
            P2Sound.LateUpdate();
            TweaksCompat.Tick();
            try { P2Voice.Tick(); } catch { }
            try { VoiceHost.Tick(); } catch { }
            KeepMouseOnPlayer1();
        }

        /// <summary>Whenever player 1's pointer is free (menus, emote wheel), keep it on player 1's part of the screen.</summary>
        private static void KeepMouseOnPlayer1()
        {
            try
            {
                if (!SplitView.Splitting || Hub.s == null || Hub.s.uiman == null) return;
                var mouse = UnityEngine.InputSystem.Mouse.current;
                // the pointer is only free (not locked to the middle) while a menu or the emote wheel is up
                if (mouse == null || !Application.isFocused || Cursor.lockState == CursorLockMode.Locked) return;
                Rect r = SplitView.P1GuiRect; // measured from the top; the mouse is measured from the bottom
                Vector2 at = mouse.position.ReadValue();
                float x = Mathf.Clamp(at.x, r.xMin + 2f, r.xMax - 3f);
                float y = Mathf.Clamp(at.y, Screen.height - r.yMax + 3f, Screen.height - r.yMin - 2f);
                if (x != at.x || y != at.y) mouse.WarpCursorPosition(new Vector2(x, y));
            }
            catch { }
        }

        public override void OnGUI()
        {
            if (!Prefs.Enabled) return;
            P2Hud.Draw();
        }

        public override void OnDeinitializeMelon()
        {
            P2Manager.Drop(removeFromServer: true);
        }
    }
}
