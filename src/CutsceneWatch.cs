using System;
using System.Collections;
using MelonLoader;
using UnityEngine;
using UnityEngine.Playables;

namespace SplitScreen
{
    /// <summary>
    /// The game's cutscenes (pulling the tram lever, arriving, ...) fade to black in their own ways,
    /// which only player 1's picture shows. While one plays, and shortly after, look at a few lines of
    /// player 1's picture; when it is black, player 2's goes black with it, until player 1's comes back.
    /// </summary>
    internal static class CutsceneWatch
    {
        private const float After = 8f;    // the scene change follows some seconds after the cutscene
        private const float Every = 0.08f;
        private const float FadeSeconds = 0.35f;

        private static CutScenePlayer _player;
        private static PlayableDirector _knownDirector;
        private static bool _knownVideo;
        private static float _until, _next, _alpha;
        private static bool _black, _pending, _failed;
        private static Texture2D _strip;

        /// <summary>How black player 2's part of the screen should be, 0..1.</summary>
        public static float Alpha => _alpha;

        /// <summary>True while a cutscene with a video in it plays; those are for the whole screen.</summary>
        public static bool VideoPlaying { get; private set; }

        /// <summary>Once a frame, before the views are laid out.</summary>
        public static void Tick()
        {
            VideoPlaying = false;
            if (!P2Manager.Active) { _black = false; _alpha = 0f; _until = 0f; return; }
            try
            {
                var main = Hub.Main;
                _player = main != null ? main.cutScenePlayer : null;
                var now = _player != null ? _player.currentPlayingCutScene : null;
                var scene = now != null ? now.cutScene : null;
                var director = scene != null ? scene.direction : null;
                if (director != null && director.state == PlayState.Playing)
                {
                    _until = Time.unscaledTime + After;
                    if (director != _knownDirector) { _knownDirector = director; _knownVideo = CutScenePlayer.HasVideoTrack(director); }
                    VideoPlaying = _knownVideo;
                }
            }
            catch { }

            bool watching = SplitView.Splitting && Time.unscaledTime < _until;
            if (!watching) _black = false;
            else if (!_pending && !_failed && Time.unscaledTime >= _next)
            {
                _next = Time.unscaledTime + Every;
                _pending = true;
                MelonCoroutines.Start(Look());
            }
            _alpha = Mathf.MoveTowards(_alpha, _black ? 1f : 0f, Time.unscaledDeltaTime / FadeSeconds);
        }

        private static IEnumerator Look()
        {
            yield return new WaitForEndOfFrame();
            try { if (SplitView.Splitting) _black = Player1IsBlack(); }
            catch (Exception e) { _failed = true; _black = false; MelonLogger.Warning("could not follow the cutscene's fade for player 2: " + e.Message); }
            finally { _pending = false; }
        }

        private static bool Player1IsBlack()
        {
            Rect r = SplitView.P1GuiRect; // from the top; pixels are read from the bottom
            int w = Mathf.Min((int)r.width, Screen.width), lines = 3;
            if (w < 16) return false;
            if (_strip == null || _strip.width != w)
            {
                if (_strip != null) UnityEngine.Object.Destroy(_strip);
                _strip = new Texture2D(w, lines, TextureFormat.RGB24, false);
            }
            float bottom = Screen.height - r.yMax;
            for (int i = 0; i < lines; i++)
                _strip.ReadPixels(new Rect(r.x, Mathf.Floor(bottom + r.height * (0.25f + 0.25f * i)), w, 1f), 0, i, false);
            var px = _strip.GetRawTextureData<byte>();
            int lit = 0, seen = 0;
            for (int i = 0; i + 2 < px.Length; i += 12)
            {
                seen++;
                if (px[i] > 10 || px[i + 1] > 10 || px[i + 2] > 10) lit++;
            }
            return seen > 0 && lit < seen * 0.02f; // a few lit pixels are HUD
        }
    }
}
