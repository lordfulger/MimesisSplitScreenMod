using System;
using System.Collections.Generic;
using System.Reflection;
using MelonLoader;
using UnityEngine;

namespace SplitScreen
{
    /// <summary>
    /// The MimesisTweaks mod switches off every lamp further than a set distance from player 1's camera.
    /// Player 2 then stands in the dark whenever player 1 is elsewhere. While split, switch the lamps
    /// near player 2 back on (and off again when player 2 walks away), leaving the rest to that mod.
    /// </summary>
    internal static class TweaksCompat
    {
        private static bool _looked, _told;
        private static object _mod;
        private static FieldInfo _offField, _cutoffField;
        private static readonly HashSet<Light> _mine = new HashSet<Light>();
        private static readonly List<Light> _scratch = new List<Light>();
        private static float _next;

        public static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;
            try
            {
                var ctl = P2Manager.Controller;
                if (!SplitView.Splitting || ctl == null || !ctl.HasView) { Release(); return; }
                if (!Find()) return;
                var off = _offField.GetValue(_mod) as HashSet<Light>;
                if (off == null) return;
                float cutoff = 28f;
                try { if (_cutoffField != null && _cutoffField.GetValue(null) is MelonPreferences_Entry<int> e) cutoff = e.Value; } catch { }
                if (cutoff < 15f) { Release(); return; } // that feature is off

                Vector3 eye = ctl.ViewPosition;
                float near = Mathf.Max(0f, cutoff - 1.5f); near *= near;
                float far = (cutoff + 2f) * (cutoff + 2f);
                var culler = Hub.Main != null ? Hub.Main.dungenCuller : null;

                // ours that the other mod has since taken back, or that player 2 has left behind
                _scratch.Clear();
                foreach (var l in _mine)
                {
                    if (l == null || !off.Contains(l)) { _scratch.Add(l); continue; }
                    if ((l.transform.position - eye).sqrMagnitude > far)
                    {
                        l.enabled = false;
                        if (culler != null) culler.OverrideLightVisibilities[l] = false;
                        _scratch.Add(l);
                    }
                }
                foreach (var l in _scratch) _mine.Remove(l);

                foreach (var l in off)
                {
                    if (l == null || _mine.Contains(l)) continue;
                    if ((l.transform.position - eye).sqrMagnitude >= near) continue;
                    l.enabled = true;
                    if (culler != null) culler.OverrideLightVisibilities.Remove(l);
                    _mine.Add(l);
                    if (!_told)
                    {
                        _told = true;
                        MelonLogger.Msg($"MimesisTweaks switches off lamps more than {cutoff:0} m from player 1; keeping the ones near player 2 on.");
                    }
                }
            }
            catch (Exception e)
            {
                if (!_told) { _told = true; MelonLogger.Warning("could not keep MimesisTweaks' distant lamps on for player 2: " + e.Message); }
            }
        }

        /// <summary>Hand every lamp back to the other mod's decision.</summary>
        public static void Release()
        {
            if (_mine.Count == 0) return;
            try
            {
                var off = _mod != null ? _offField.GetValue(_mod) as HashSet<Light> : null;
                var culler = Hub.Main != null ? Hub.Main.dungenCuller : null;
                foreach (var l in _mine)
                {
                    if (l == null || off == null || !off.Contains(l)) continue;
                    l.enabled = false;
                    if (culler != null) culler.OverrideLightVisibilities[l] = false;
                }
            }
            catch { }
            _mine.Clear();
        }

        private static bool Find()
        {
            if (_looked) return _mod != null;
            _looked = true;
            try
            {
                foreach (var m in MelonMod.RegisteredMelons)
                {
                    var t = m.GetType();
                    if (t.FullName != "MimesisTweaks.Main") continue;
                    const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                    _offField = t.GetField("_lightsOutDisabled", all);
                    _cutoffField = t.GetField("LampLightCutoffM", all);
                    if (_offField != null && !_offField.IsStatic) _mod = m;
                    else MelonLogger.Msg("MimesisTweaks is installed, but not a version this mod knows; if player 2's surroundings are dark, turn off its 'Disable distant lamps' setting.");
                    break;
                }
            }
            catch { }
            return _mod != null;
        }
    }
}
