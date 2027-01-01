using System.Collections.Generic;
using UnityEngine;

namespace SplitScreen
{
    /// <summary>
    /// The game has one pair of ears, at player 1. Sounds made by player 2's own body (footsteps, their
    /// items) would be heard from wherever player 2 is relative to player 1. For those, the mod plays the
    /// sound on a stand-in placed around the ears exactly where it is relative to player 2's own view,
    /// so player 2 hears themselves as player 1 hears themselves. One stand-in per sound source, so
    /// stopping one sound does not stop the others.
    /// </summary>
    internal static class P2Sound
    {
        private static readonly Dictionary<Transform, Transform> _standIns = new Dictionary<Transform, Transform>();
        private static readonly List<Transform> _dead = new List<Transform>();
        private static AudioListener _ears;
        private static float _nextLook, _nextPrune;

        /// <summary>
        /// Swap a sound's source for its stand-in when player 2 should hear it as their own: anything on
        /// player 2's body, and anything in the world that is nearer to player 2 than to player 1.
        /// </summary>
        public static void Map(ref Transform parent, bool starting = true)
        {
            try
            {
                if (parent == null || !SplitView.Splitting) return;
                if (_standIns.TryGetValue(parent, out var standIn) && standIn != null)
                {
                    // already playing through a stand-in: keep using it (also for stopping)
                    if (starting) Place(parent, standIn);
                    parent = standIn;
                    return;
                }
                if (!starting || !ForPlayer2(parent.position, parent)) return;
                if (_standIns.Count >= 96) return; // never expected; play it the plain way
                var go = new GameObject("SplitScreen P2 sound");
                Object.DontDestroyOnLoad(go);
                standIn = go.transform;
                _standIns[parent] = standIn;
                Place(parent, standIn);
                parent = standIn;
            }
            catch { }
        }

        /// <summary>The same for a sound played at a fixed spot.</summary>
        public static void Map(ref Vector3 position)
        {
            try
            {
                if (!SplitView.Splitting || !ForPlayer2(position, null)) return;
                position = Relative(position);
            }
            catch { }
        }

        private static bool ForPlayer2(Vector3 at, Transform source)
        {
            var ctl = P2Manager.Controller;
            var actor = ctl != null ? ctl.Actor : null;
            if (actor == null || !ctl.HasView) return false;
            if (source != null && source.IsChildOf(actor.transform)) return true;
            FindEars();
            if (_ears == null) return false;
            if (source != null && source.IsChildOf(_ears.transform.root) ) return false; // player 1's own
            return (at - ctl.ViewPosition).sqrMagnitude < (at - _ears.transform.position).sqrMagnitude;
        }

        public static void LateUpdate()
        {
            if (_flat.Count > 0) RestoreFlattened(!SplitView.Splitting);
            if (_standIns.Count == 0) return;
            bool prune = Time.unscaledTime >= _nextPrune;
            if (prune) _nextPrune = Time.unscaledTime + 2f;
            var actor = P2Manager.Actor;
            foreach (var kv in _standIns)
            {
                if (kv.Key == null || kv.Value == null || actor == null) { if (prune || actor == null) _dead.Add(kv.Key); continue; }
                Place(kv.Key, kv.Value);
            }
            if (_dead.Count == 0) return;
            // a source that is gone: drop its stand-in (rebuild the table, destroyed keys cannot be looked up)
            var keep = new List<KeyValuePair<Transform, Transform>>();
            foreach (var kv in _standIns)
            {
                if (kv.Key != null && kv.Value != null && actor != null) keep.Add(kv);
                else if (kv.Value != null) Object.Destroy(kv.Value.gameObject);
            }
            _standIns.Clear();
            foreach (var kv in keep) _standIns[kv.Key] = kv.Value;
            _dead.Clear();
        }

        // Sounds played on a fixed speaker in the world (shop machines and the like) cannot be moved.
        // When player 2 is the nearer one, play that one sound at full presence instead, then put the
        // speaker back as it was.
        private static readonly List<AudioSource> _flat = new List<AudioSource>();
        private static readonly List<float> _flatWas = new List<float>();
        private static readonly List<float> _flatUntil = new List<float>();

        public static void Flatten(AudioSource source)
        {
            try
            {
                if (source == null || !SplitView.Splitting || _flat.Contains(source)) return;
                if (source.spatialBlend <= 0f || !ForPlayer2(source.transform.position, source.transform)) return;
                _flat.Add(source); _flatWas.Add(source.spatialBlend); _flatUntil.Add(Time.unscaledTime + 4f);
                source.spatialBlend = 0f;
            }
            catch { }
        }

        public static void RestoreFlattened(bool all)
        {
            for (int i = _flat.Count - 1; i >= 0; i--)
            {
                var src = _flat[i];
                if (!all && src != null && (Time.unscaledTime < _flatUntil[i] || src.isPlaying && Time.unscaledTime < _flatUntil[i] + 20f)) continue;
                if (src != null) src.spatialBlend = _flatWas[i];
                _flat.RemoveAt(i); _flatWas.RemoveAt(i); _flatUntil.RemoveAt(i);
            }
        }

        private static void FindEars()
        {
            if ((_ears == null || !_ears.isActiveAndEnabled) && Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + 1f;
                _ears = null;
                foreach (var l in Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
                    if (l != null && l.isActiveAndEnabled) { _ears = l; break; }
            }
        }

        /// <summary>Where a spot is relative to player 2's view, put relative to the ears.</summary>
        private static Vector3 Relative(Vector3 at)
        {
            var ctl = P2Manager.Controller;
            FindEars();
            if (_ears == null || ctl == null || ctl.Actor == null) return at;
            Quaternion look = Quaternion.Euler(0f, ctl.Actor.transform.eulerAngles.y, 0f);
            Vector3 local = Quaternion.Inverse(look) * (at - ctl.ViewPosition);
            Quaternion earYaw = Quaternion.Euler(0f, _ears.transform.eulerAngles.y, 0f);
            return _ears.transform.position + earYaw * local;
        }

        private static void Place(Transform source, Transform standIn)
        {
            standIn.position = Relative(source.position);
        }
    }
}
