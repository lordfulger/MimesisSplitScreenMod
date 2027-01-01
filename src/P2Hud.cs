using System;
using Mimic.Actors;
using UnityEngine;

namespace SplitScreen
{
    /// <summary>Player 2's own small HUD, drawn inside their half.</summary>
    internal static class P2Hud
    {
        private static GUIStyle _center, _left, _big, _small, _strip;
        private static Texture2D _white;
        private static float _helpUntil;
        private static bool _wasSplitting;

        private static void EnsureStyles()
        {
            if (_center != null) return;
            _white = Texture2D.whiteTexture;
            _center = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 16, richText = true, wordWrap = true };
            _left = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperLeft, fontSize = 15, richText = true };
            _big = new GUIStyle(_center) { fontSize = 22, fontStyle = FontStyle.Bold };
            _strip = new GUIStyle(_center) { fontSize = 14, wordWrap = false, clipping = TextClipping.Clip };
            _small = new GUIStyle(_center) { fontSize = 12, clipping = TextClipping.Clip };
        }

        private static void Shadowed(Rect r, string text, GUIStyle style, Color color)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.85f);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, style);
            GUI.color = color;
            GUI.Label(r, text, style);
            GUI.color = old;
        }

        private static void Box(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _white);
            GUI.color = old;
        }

        public static void Draw()
        {
            if (Event.current.type != EventType.Repaint) return;
            EnsureStyles();

            try { DrawSplit(); }
            finally
            {
                if (SplitView.Splitting)
                {
                    Color fade = SplitView.ScreenFade;
                    if (CutsceneWatch.Alpha > fade.a) fade = new Color(0f, 0f, 0f, CutsceneWatch.Alpha);
                    if (fade.a > 0.01f) Box(SplitView.P2GuiRect, fade);
                }
                if (SplitView.Splitting) P2Menu.Draw(SplitView.P2GuiRect);
                // Short notices (join failures etc.) go across the top of the whole screen.
                if (P2Manager.Message != null && Time.realtimeSinceStartup < P2Manager.MessageUntil)
                    Shadowed(new Rect(0f, 26f, Screen.width, 30f), P2Manager.Message, _center, Color.white);

                DrawKeys();

                if (!string.IsNullOrEmpty(SplitScreenApi.Banner))
                {
                    Rect area = SplitView.Splitting ? SplitView.P2GuiRect : new Rect(0f, 0f, Screen.width, Screen.height);
                    Box(new Rect(area.x, area.yMax - 26f, area.width, 26f), new Color(0f, 0f, 0f, 0.6f));
                    Shadowed(new Rect(area.x, area.yMax - 25f, area.width, 24f), SplitScreenApi.Banner, _center, new Color(1f, 0.85f, 0.3f));
                }
            }
        }

        private static void DrawSplit()
        {
            bool splitting = SplitView.Splitting;
            if (splitting && !_wasSplitting) _helpUntil = Time.realtimeSinceStartup + 14f;
            _wasSplitting = splitting;
            if (!splitting) return;

            Rect half = SplitView.P2GuiRect;

            // divider
            if (Prefs.SideBySide) Box(new Rect(Screen.width * 0.5f - 1f, 0f, 2f, Screen.height), Color.black);
            else Box(new Rect(0f, Screen.height * 0.5f - 1f, Screen.width, 2f), Color.black);

            var ctl = P2Manager.Controller;
            ProtoActor actor = ctl != null ? ctl.Actor : null;
            if (actor == null) return;

            float cx = half.x + half.width * 0.5f, cy = half.y + half.height * 0.5f;

            if (actor.dead)
            {
                if (P2GameHud.SpectatorShowing) return; // the game's own spectator screen is up
                string who = ctl.SpectateTarget != null ? "Watching " + SafeName(ctl.SpectateTarget) + "   (LB / RB to switch)" : "You are dead";
                Shadowed(new Rect(half.x, half.yMax - 70f, half.width, 30f), who, _big, new Color(1f, 0.6f, 0.6f));
                return;
            }

            if (!P2GameHud.CrosshairShowing)
            {
                // fallback when the game's own crosshair could not be copied
                Box(new Rect(cx - 2f, cy - 2f, 4f, 4f), new Color(1f, 1f, 1f, 0.8f));
                var target = ctl.LookTarget;
                if (target != null)
                {
                    string text = null;
                    try { if (target.NeedToShowCrossHair(actor)) text = target.GetSimpleText(actor); } catch { }
                    if (!string.IsNullOrEmpty(text))
                    {
                        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[key:[^\]]*\]", "").Replace("\r", "\n").Trim();
                        Shadowed(new Rect(half.x + 20f, cy + 18f, half.width - 40f, 70f), "[X]  " + text, _center, Color.white);
                    }
                }
            }

            if (P2GameHud.Showing) { }
            else try { DrawStatus(half, actor, ctl); }
            catch { try { Shadowed(new Rect(half.x + 14f, half.yMax - 34f, half.width - 28f, 26f), P2Manager.Session.Name, _left, Color.white); } catch { } }
        }

        private static readonly Color Orange = new Color(1f, 0.55f, 0.15f, 0.95f);

        private static void Frame(Rect r, Color c, float t = 2f)
        {
            Box(new Rect(r.x, r.y, r.width, t), c);
            Box(new Rect(r.x, r.yMax - t, r.width, t), c);
            Box(new Rect(r.x, r.y, t, r.height), c);
            Box(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        private static void Bar(Rect r, string label, long value, long max, Color fill)
        {
            Shadowed(new Rect(r.x, r.y - 2f, 34f, r.height + 4f), label, _left, fill);
            var bar = new Rect(r.x + 36f, r.y, r.width - 36f, r.height);
            Box(bar, new Color(0f, 0f, 0f, 0.45f));
            float t = max > 0 ? Mathf.Clamp01((float)value / max) : 0f;
            Box(new Rect(bar.x + 2f, bar.y + 2f, (bar.width - 4f) * t, bar.height - 4f), fill);
            Frame(bar, fill);
        }

        /// <summary>Player 2's own health, stamina, contamination and item slots.</summary>
        private static void DrawStatus(Rect half, ProtoActor actor, P2Controller ctl)
        {
            var data = actor.netSyncActorData;

            // top-left: name and bars
            float x = half.x + 22f, y = half.y + 34f, w = Mathf.Min(190f, half.width * 0.4f);
            Shadowed(new Rect(x, y, half.width - 44f, 22f), P2Manager.Session.Name + (ctl.Sprinting ? "   (sprinting)" : ""), _left, Color.white);
            Bar(new Rect(x, y + 26f, w, 16f), "HP", data.hp, data.maxHP, new Color(0.45f, 0.95f, 0.5f, 0.95f));
            Bar(new Rect(x, y + 48f, w, 16f), "STA", data.stamina, data.maxStamina, new Color(0.5f, 0.8f, 1f, 0.95f));
            Bar(new Rect(x, y + 70f, w, 16f), "CON", data.conta, data.maxConta, Orange);

            // bottom-centre: item slots
            var inv = actor.inventory;
            if (inv == null || inv.SlotItems == null) return;
            int n = inv.SlotItems.Count;
            if (n <= 0) return;
            float size = Mathf.Min(64f, (half.width - 60f) / n - 8f), gap = 8f;
            float total = n * size + (n - 1) * gap;
            float sx = half.x + (half.width - total) * 0.5f, sy = half.yMax - size - 26f;
            for (int i = 0; i < n; i++)
            {
                var r = new Rect(sx + i * (size + gap), sy, size, size);
                bool selected = i == inv.SelectedSlotIndex;
                Box(r, selected ? new Color(1f, 0.55f, 0.15f, 0.45f) : new Color(0f, 0f, 0f, 0.4f));
                Frame(r, selected ? Orange : new Color(1f, 0.55f, 0.15f, 0.55f), selected ? 3f : 2f);
                var item = inv.SlotItems[i];
                if (item == null || item.MasterInfo == null) continue;
                string name = Hub.GetL10NText(item.MasterInfo.Name);
                if (item.StackCount > 1) name += "\nx" + item.StackCount;
                Shadowed(new Rect(r.x + 3f, r.y + 3f, r.width - 6f, r.height - 6f), name, _small, Color.white);
            }
        }

        /// <summary>The mod's keys along the very top, between matches only.</summary>
        private static void DrawKeys()
        {
            if (!Prefs.ShowKeys || !P2Manager.InGame) return;
            var main = Hub.s.pdata.main;
            if (main is GamePlayScene || main is DeathMatchScene) return;

            string tag = "SplitScreen " + Core.Version + "   ·   ";
            if (!SplitView.Splitting)
            {
                string one = P2Manager.Active
                    ? $"{Prefs.JoinKey} remove player 2   ·   {Prefs.LayoutKey} layout"
                    : $"{Prefs.JoinKey} / controller Start: add player 2   ·   controllers found: {UnityEngine.InputSystem.Gamepad.all.Count}";
                Strip(new Rect(0f, 0f, Screen.width, 22f), tag + one);
                return;
            }

            // Each player's controls on their own part of the screen.
            Rect p1 = SplitView.P1GuiRect, p2 = SplitView.P2GuiRect;
            Strip(new Rect(p1.x, p1.y, p1.width, 22f), tag + $"{Prefs.JoinKey} remove player 2   ·   {Prefs.LayoutKey} layout");
            string own = "Start: menu   ·   Hold Back + Start: leave";
            if (!string.IsNullOrEmpty(SplitScreenApi.ExtraKeyHint)) own += "   ·   " + SplitScreenApi.ExtraKeyHint;
            Strip(new Rect(p2.x, p2.y, p2.width, 22f), own);
            Strip(new Rect(p2.x, p2.y + 22f, p2.width, 22f), "L stick move · R stick look · A jump · X use · B drop · Y reload · RT / LT use item · LB / RB items · L stick click sprint · hold D-pad Down + R stick emote");
        }

        private static void Strip(Rect r, string text)
        {
            Box(r, new Color(0f, 0f, 0f, 0.45f));
            Shadowed(new Rect(r.x, r.y + 1f, r.width, r.height - 2f), text, _strip, new Color(1f, 1f, 1f, 0.9f));
        }

        private static string SafeName(ProtoActor a)
        {
            try { return string.IsNullOrEmpty(a.nickName) ? a.name : a.nickName; } catch { return "player"; }
        }
    }
}
