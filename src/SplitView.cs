using System;
using System.Collections.Generic;
using System.Reflection;
using MelonLoader;
using Mimic.Actors;
using Mimic.Character;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace SplitScreen
{
    /// <summary>Owns player 2's camera, the two screen halves, and what each camera is allowed to see.</summary>
    internal static class SplitView
    {
        private const int UILayer = 5;

        private static Camera _p2Cam;
        private static Camera _main;        // player 1's camera we last shrank
        private static Camera _copiedFrom;  // camera whose settings player 2's camera mirrors
        private static bool _hooked;

        // per-camera visibility
        private static bool _mirror;
        private static ProtoActor _bodyOwner;
        private static object _bodyHeld;
        private static Renderer[] _hideForP2 = Array.Empty<Renderer>();
        private static SkinnedMeshRenderer _p1Head;
        private static Material _p1HeadVisible, _p1HeadSaved;
        private static SkinnedMeshRenderer _p1Body;
        private static MaterialPropertyBlock _headBlock, _headBlockSaved;
        private static bool _headBlockSet;
        private static ProtoActor _p1Cached;

        // HUD confinement
        private static Camera _uiCam;
        private static readonly Dictionary<Canvas, RenderMode> _moved = new Dictionary<Canvas, RenderMode>();
        private static float _nextCanvasScan;

        private static float _nextCullCheck;
        private static bool _cullingForced;

        public static bool Splitting { get; private set; }
        public static Camera P2Camera => _p2Cam;

        public static Rect P1Rect => Half(Prefs.SwapSides);
        public static Rect P2Rect => Half(!Prefs.SwapSides);

        /// <summary>Normalized viewport of the first or second half (first = left, or top).</summary>
        private static Rect Half(bool second)
        {
            if (Prefs.SideBySide) return second ? new Rect(0.5f, 0f, 0.5f, 1f) : new Rect(0f, 0f, 0.5f, 1f);
            return second ? new Rect(0f, 0f, 1f, 0.5f) : new Rect(0f, 0.5f, 1f, 0.5f);
        }

        /// <summary>Player 1's half in GUI pixels (origin top-left).</summary>
        public static Rect P1GuiRect
        {
            get
            {
                Rect r = P1Rect;
                return new Rect(r.x * Screen.width, (1f - r.y - r.height) * Screen.height, r.width * Screen.width, r.height * Screen.height);
            }
        }

        /// <summary>Player 2's half in GUI pixels (origin top-left).</summary>
        public static Rect P2GuiRect
        {
            get
            {
                Rect r = P2Rect;
                return new Rect(r.x * Screen.width, (1f - r.y - r.height) * Screen.height, r.width * Screen.width, r.height * Screen.height);
            }
        }

        /// <summary>True while the game shows something meant for the whole screen: loading, a video, the FIGHT banner.</summary>
        public static bool LoadingScreenUp
        {
            get
            {
                try
                {
                    var ui = Hub.s != null ? Hub.s.uiman : null;
                    if (CutsceneWatch.VideoPlaying) return true;
                    if (ui == null) return false;
                    if (ui.ui_sceneloading != null && ui.ui_sceneloading.gameObject.activeInHierarchy) return true;
                    // full-screen videos (being thrown out of the tram, ...)
                    if (ui.videoPlayLayer != null && ui.videoPlayLayer.gameObject.activeInHierarchy) return true;
                    // the FIGHT banner that opens a death match
                    var fight = ui.deathMatchOpenFightUI;
                    return fight != null && fight.gameObject.activeInHierarchy && !fight._playAnimationCompleted;
                }
                catch { return false; }
            }
        }

        /// <summary>The colour of the game's fade to black, with alpha 0 when there is none; it is shown on player 2's half too.</summary>
        public static Color ScreenFade
        {
            get
            {
                try
                {
                    var ui = Hub.s != null ? Hub.s.uiman : null;
                    var img = ui != null ? ui.fadeInImage : null;
                    return img != null && img.gameObject.activeInHierarchy ? img.color : Color.clear;
                }
                catch { return Color.clear; }
            }
        }

        public static void LateUpdate()
        {
            var ctl = P2Manager.Controller;
            // Keep both halves up for as long as player 2 is in the game. While they have no character
            // (loading into or out of a match, the tram ride) their half shows what player 1's camera sees.
            bool want = P2Manager.Active;
            bool own = ctl != null && ctl.HasView;
            Camera main = want ? Camera.main : null;
            // The game's loading screen is for both players: let it cover the whole screen.
            if (want && LoadingScreenUp) main = null;
            if (!want || main == null)
            {
                if (Splitting) Restore();
                return;
            }

            try
            {
                EnsureHooked();
                if (_main != null && _main != main) _main.rect = new Rect(0f, 0f, 1f, 1f);
                _main = main;
                EnsureP2Camera(main);

                main.rect = P1Rect;
                _p2Cam.rect = P2Rect;
                if (Hub.s == null || Hub.s.cameraman == null || !Hub.s.cameraman.IsZoomToTargetActive) _p2Cam.fieldOfView = main.fieldOfView; // not player 1's zoom effects
                if (own)
                {
                    Quaternion rot = ctl.ViewRotation;
                    float left = _shakeUntil - Time.unscaledTime;
                    if (left > 0f)
                    {
                        // a short jolt, as player 1 gets from their body's hit animation
                        float k = left / ShakeSeconds, t = Time.unscaledTime * 38f;
                        rot *= Quaternion.Euler(Mathf.Sin(t * 1.3f) * 2.2f * k, Mathf.Sin(t) * 1.6f * k, Mathf.Sin(t * 0.7f) * 2.8f * k);
                    }
                    _p2Cam.transform.SetPositionAndRotation(ctl.ViewPosition, rot);
                }
                else _p2Cam.transform.SetPositionAndRotation(main.transform.position, main.transform.rotation);
                if (!_p2Cam.enabled) _p2Cam.enabled = true;
                if (Prefs.LightingLog) try { ReportProbes(); } catch (Exception e) { _probeReportAt = float.MaxValue; MelonLogger.Msg("baked light: could not be read (" + e.Message + ")"); }
                if (Prefs.LightingLog || _test != 0) ApplyLightingTest(main);
                Splitting = true;
                _mirror = !own;
                if (!own)
                {
                    _bodyOwner = null; _bodyHeld = null;
                    DropOwnBody();
                    _hideForP2 = Array.Empty<Renderer>();
                    UpdateHud(main);
                    P2GameHud.Update(_p2Cam, null, null, null);
                    return;
                }

                RefreshVisibilityLists(ctl);
                UpdateViewLights(main);
                UpdateHud(main);
                P2GameHud.Update(_p2Cam, ctl.Actor, ctl.LookTarget, ctl.SpectateTarget);
                UpdateAreas(ctl);
                UpdateRoomCulling();
            }
            catch (Exception e)
            {
                MelonLogger.Error($"view error: {e}");
            }
        }

        public static void Restore()
        {
            Splitting = false;
            try { if (_main != null) _main.rect = new Rect(0f, 0f, 1f, 1f); } catch { }
            _main = null;
            try { if (_p2Cam != null) _p2Cam.enabled = false; } catch { }
            ClearViewLights();
            ReleaseHud();
            P2GameHud.Destroy();
            ReleaseAreas();
            ReleaseRoomCulling();
            _bodyOwner = null;
            DropOwnBody();
            _hideForP2 = Array.Empty<Renderer>();
            _p1Cached = null;
            _p1Head = null;
        }

        // ---- player 2's camera ------------------------------------------------

        private const float ShakeSeconds = 0.35f;
        private static float _shakeUntil;

        /// <summary>Player 2 was hit: jolt their view.</summary>
        public static void Shake() { _shakeUntil = Time.unscaledTime + ShakeSeconds; }

        // ---- lighting tests (only with LightingLog on): F10 steps through them -----------------

        private static int _test;
        private static Light _testLight;
        private static readonly string[] _tests =
        {
            "normal",
            "1: player 2 without post effects",
            "2: near light forced wide (both players)",
            "3: a lamp on player 2's camera",
            "4: player 2 uses player 1's light zone",
            "5: player 2's picture drawn before player 1's",
        };

        public static void NextLightingTest()
        {
            _test = (_test + 1) % _tests.Length;
            SplitScreenApi.Banner = _test == 0 ? null : "lighting test " + _tests[_test] + "   (F10: next)";
            MelonLogger.Msg("lighting test: " + _tests[_test]);
        }

        private static void ApplyLightingTest(Camera main)
        {
            if (!Prefs.LightingLog && _test != 0) { _test = 0; SplitScreenApi.Banner = null; }
            try
            {
                var src = main.GetUniversalAdditionalCameraData();
                var dst = _p2Cam.GetUniversalAdditionalCameraData();
                dst.renderPostProcessing = _test != 1 && src.renderPostProcessing;
                ReLUSystemControlRenderFeature.DebugNearLightOverride = _test == 2;
                Transform zone = _test == 4 ? (src.volumeTrigger != null ? src.volumeTrigger : main.transform) : _p2Cam.transform;
                if (dst.volumeTrigger != zone) dst.volumeTrigger = zone;
                if (_test == 5 || _depthTested) { _p2Cam.depth = _test == 5 ? main.depth + 0.1f : main.depth - 0.1f; _depthTested = _test == 5; }
                if (_test == 3 && _testLight == null)
                {
                    var go = new GameObject("SplitScreen test lamp");
                    go.transform.SetParent(_p2Cam.transform, false);
                    _testLight = go.AddComponent<Light>();
                    _testLight.type = LightType.Point; _testLight.range = 9f; _testLight.intensity = 1.2f; _testLight.shadows = LightShadows.None;
                    _testLight.enabled = false;
                }
                if (_test != 3 && _testLight != null) { UnityEngine.Object.Destroy(_testLight.gameObject); _testLight = null; }
            }
            catch { }
        }

        private static bool _depthTested;

        /// <summary>The other player's camera, when the given one is one of the two.</summary>
        public static Camera OtherCamera(Camera cam)
        {
            if (!Splitting || _p2Cam == null || _main == null || cam == null) return null;
            return cam == _p2Cam ? _main : cam == _main ? _p2Cam : null;
        }

        // ---- baked light (the engine's light probes) -------------------------------------------

        private static float _probeReportAt;
        private static string _probeReported;

        /// <summary>What baked lighting the scene uses and how much of it is loaded right now.</summary>
        private static string ProbeState()
        {
            try
            {
                string maps = "lightmaps " + LightmapSettings.lightmaps.Length;
                var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                string system = urp != null ? urp.lightProbeSystem.ToString() : "?";
                var apv = ProbeReferenceVolume.instance;
                if (apv == null || !apv.isInitialized) return $"light probe system {system}, probe volumes not running, {maps}";
                return $"light probe system {system}, probe volumes running (scene data {(apv.m_CurrentBakingSet != null ? "yes" : "none")}), " +
                       $"cells loaded {apv.m_LoadedCells.size} / waiting {apv.m_ToBeLoadedCells.size} / total {apv.cells.Count}, " +
                       $"streaming gpu {apv.m_SupportGPUStreaming} disk {apv.m_SupportDiskStreaming}, budget {apv.m_MemoryBudget}, per frame {apv.numberOfCellsLoadedPerFrame}, {maps}";
            }
            catch (Exception e) { return "could not read the baked light state: " + e.Message; }
        }

        /// <summary>One log line whenever the baked light state changes (checked every few seconds).</summary>
        private static void ReportProbes()
        {
            if (Time.unscaledTime < _probeReportAt) return;
            _probeReportAt = Time.unscaledTime + 5f;
            string now = ProbeState();
            if (now == _probeReported) return;
            _probeReported = now;
            MelonLogger.Msg("baked light: " + now);
        }

        private static void EnsureP2Camera(Camera main)
        {
            if (_p2Cam == null)
            {
                var go = new GameObject("SplitScreen Player 2 Camera");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _p2Cam = go.AddComponent<Camera>();
                _copiedFrom = null;
            }
            if (_copiedFrom == main) return;
            _copiedFrom = main;

            _p2Cam.CopyFrom(main);
            _p2Cam.tag = "Untagged";
            _p2Cam.depth = main.depth - 0.1f;
            // Same layers as player 1, UI layer included: the game's in-world screens and signs live on it.
            // (Both HUDs sit thousands of metres away in front of their own cameras, so they stay out of view.)
            _p2Cam.cullingMask = main.cullingMask;

            try
            {
                var src = main.GetUniversalAdditionalCameraData();
                var dst = _p2Cam.GetUniversalAdditionalCameraData();
                dst.renderType = CameraRenderType.Base;
                dst.renderPostProcessing = src.renderPostProcessing;
                dst.antialiasing = src.antialiasing;
                dst.antialiasingQuality = src.antialiasingQuality;
                dst.renderShadows = src.renderShadows;
                dst.requiresColorOption = src.requiresColorOption;
                dst.requiresDepthOption = src.requiresDepthOption;
                dst.volumeLayerMask = src.volumeLayerMask;
                dst.volumeTrigger = _p2Cam.transform;
                // Work out the lighting / fog areas around player 2 every frame. (A new camera otherwise
                // follows the project default, which can leave it with whatever it saw on its first frame.)
                var mode = typeof(UniversalAdditionalCameraData).GetField("m_VolumeFrameworkUpdateModeOption", BindingFlags.Instance | BindingFlags.NonPublic);
                if (mode != null) mode.SetValue(dst, Enum.Parse(mode.FieldType, "EveryFrame"));
                dst.stopNaN = src.stopNaN;
                dst.dithering = src.dithering;
                var idx = typeof(UniversalAdditionalCameraData).GetField("m_RendererIndex", BindingFlags.Instance | BindingFlags.NonPublic);
                if (idx != null) dst.SetRenderer((int)idx.GetValue(src));
            }
            catch (Exception e) { MelonLogger.Warning($"could not mirror camera render settings: {e.Message}"); }
        }

        // ---- who sees what ----------------------------------------------------

        private static void EnsureHooked()
        {
            if (_hooked) return;
            _hooked = true;
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
            RenderPipelineManager.endCameraRendering += OnEndCamera;
        }

        private static string _bodyReported;
        private static SkinnedMeshRenderer _ownBody, _ownBodySource;
        private static int _ownBodySync;

        private static void DropOwnBody()
        {
            if (_ownBody != null) UnityEngine.Object.Destroy(_ownBody.gameObject);
            _ownBody = null; _ownBodySource = null;
        }

        /// <summary>
        /// Player 1's own character is a special model with the head left off. Everyone else, player 2
        /// included, gets the ordinary one. Put that headless mesh on player 2's skeleton, drawn only
        /// for player 2's camera. Returns null on success, else the reason it could not be done.
        /// </summary>
        private static string BuildOwnBody(ProtoActor body, Transform heldItem)
        {
            try
            {
                var p1 = Hub.Main != null ? Hub.Main.GetMyAvatar() : null;
                if (p1 == null || p1.puppet == null) return "player 1's character is not there to take the headless body from";
                var sw = p1.puppet.GetComponentInChildren<PuppetPersonViewModeSwitcher>(true);
                var src = sw != null ? sw.headlessRenderer : null;
                if (src == null || src.sharedMesh == null) return "player 1's character has no headless body";

                SkinnedMeshRenderer target = null;
                foreach (var r in body.puppet.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (r == null || r.sharedMesh == null || (heldItem != null && r.transform.IsChildOf(heldItem))) continue;
                    if (r.sharedMesh.name == "Body") { target = r; break; }
                    if (target == null || r.bones.Length > target.bones.Length) target = r;
                }
                if (target == null) return "no body found on this character";

                var byName = new Dictionary<string, Transform>();
                foreach (var t in body.puppet.GetComponentsInChildren<Transform>(true))
                    if (!byName.ContainsKey(t.name)) byName[t.name] = t;
                var srcBones = src.bones;
                var bones = new Transform[srcBones.Length];
                for (int i = 0; i < srcBones.Length; i++)
                {
                    if (srcBones[i] == null) continue;
                    if (!byName.TryGetValue(srcBones[i].name, out bones[i])) return "bone '" + srcBones[i].name + "' is missing on this character";
                }

                var go = new GameObject("SplitScreen own body");
                go.layer = target.gameObject.layer;
                go.transform.SetParent(target.transform.parent, false);
                var smr = go.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = src.sharedMesh;
                smr.bones = bones;
                Transform root = null;
                if (src.rootBone != null) byName.TryGetValue(src.rootBone.name, out root);
                smr.rootBone = root != null ? root : target.rootBone;
                smr.localBounds = src.localBounds;
                smr.updateWhenOffscreen = true;
                smr.shadowCastingMode = ShadowCastingMode.Off; // the real body casts the shadow
                smr.renderingLayerMask = target.renderingLayerMask;
                smr.forceRenderingOff = true;                   // switched on only while player 2's camera draws
                _ownBody = smr; _ownBodySource = target; _ownBodySync = 0;
                SyncOwnBody();
                return null;
            }
            catch (Exception e) { DropOwnBody(); return e.Message; }
        }

        /// <summary>Keeps the stand-in body in player 2's colours (their look can change at any time).</summary>
        private static void SyncOwnBody()
        {
            if (_ownBody == null) return;
            if (_ownBodySource == null) { DropOwnBody(); _bodyOwner = null; return; }
            if (--_ownBodySync > 0) return;
            _ownBodySync = 20;
            var from = _ownBodySource.sharedMaterials;
            if (from.Length == 0) return;
            int n = _ownBody.sharedMesh != null ? Mathf.Max(1, _ownBody.sharedMesh.subMeshCount) : 1;
            var now = _ownBody.sharedMaterials;
            bool same = now.Length == n;
            for (int i = 0; same && i < n; i++) same = now[i] == from[Mathf.Min(i, from.Length - 1)];
            if (!same)
            {
                var mats = new Material[n];
                for (int i = 0; i < n; i++) mats[i] = from[Mathf.Min(i, from.Length - 1)];
                _ownBody.sharedMaterials = mats;
            }
            if (_ownBodySource.HasPropertyBlock())
            {
                if (_ownBodyBlock == null) _ownBodyBlock = new MaterialPropertyBlock();
                _ownBodySource.GetPropertyBlock(_ownBodyBlock);
                _ownBody.SetPropertyBlock(_ownBodyBlock);
            }
        }

        private static MaterialPropertyBlock _ownBodyBlock;
        private static int _bodyWorn;
        private static object _bodyPuppet;

        private static void RefreshVisibilityLists(P2Controller ctl)
        {
            // Player 2 should not see the inside of their own head.
            var body = ctl.SpectateTarget != null ? ctl.SpectateTarget : ctl.Actor;
            object held = null;
            try { held = body != null ? body.handheldItem : null; } catch { }
            int worn = 0;
            try { if (body != null) foreach (var a in body.accessoryItems) worn = worn * 31 + (a == null ? 1 : a.GetHashCode()); } catch { }
            var puppet = body != null ? body.puppet : null;
            if (body != _bodyOwner || !ReferenceEquals(held, _bodyHeld) || worn != _bodyWorn || !ReferenceEquals(puppet, _bodyPuppet))
            {
                _bodyWorn = worn; _bodyPuppet = puppet;
                _bodyOwner = body;
                _bodyHeld = held;
                _hideForP2 = Array.Empty<Renderer>();
                if (body != null && body.puppet != null)
                {
                    var sw = body.puppet.GetComponent<PuppetPersonViewModeSwitcher>();
                    if (sw == null) sw = body.puppet.GetComponentInChildren<PuppetPersonViewModeSwitcher>(true);
                    if (sw == null) sw = body.GetComponentInChildren<PuppetPersonViewModeSwitcher>(true);
                    bool headOnly = !Prefs.HideOwnBody && sw != null && sw.headRenderer != null;
                    DropOwnBody();
                    if (headOnly)
                    {
                        // the first-person body: only the head, and whatever the game hides from its wearer
                        var hide = new List<Renderer> { sw.headRenderer };
                        try
                        {
                            foreach (var a in body.accessoryItems)
                                if (a != null && a.IsHideMyCamera && a.Transform != null) hide.AddRange(a.Transform.GetComponentsInChildren<Renderer>(true));
                        }
                        catch { }
                        _hideForP2 = hide.ToArray();
                    }
                    else
                    {
                        // everything on the body, except what they hold in their hand
                        Transform item = null;
                        try { item = body.handheldItem != null ? body.handheldItem.Transform : null; } catch { }
                        var all = body.puppet.GetComponentsInChildren<Renderer>(true);
                        if (item == null) _hideForP2 = all;
                        else
                        {
                            var keep = new List<Renderer>(all.Length);
                            foreach (var r in all) if (r != null && !r.transform.IsChildOf(item)) keep.Add(r);
                            _hideForP2 = keep.ToArray();
                        }
                        // ...and in its place the headless body the game gives player 1, on player 2's bones
                        string why = Prefs.HideOwnBody ? "HidePlayer2Body is on" : BuildOwnBody(body, item);
                        string how = why == null ? "their own body without the head, as player 1's does" : "no body (" + why + ")";
                        if (how != _bodyReported) { _bodyReported = how; MelonLogger.Msg("player 2's own view shows " + how + "."); }
                    }
                }
            }

            try { SyncOwnBody(); } catch { }

            // Player 1's own head is invisible to player 1; player 2 should still see it.
            var p1 = Hub.Main != null ? Hub.Main.GetMyAvatar() : null;
            if (p1 != _p1Cached)
            {
                _p1Cached = p1;
                _p1Head = null;
                _p1HeadVisible = null;
                if (p1 != null && p1.puppet != null)
                {
                    var sw = p1.puppet.GetComponent<PuppetPersonViewModeSwitcher>();
                    if (sw != null && sw.headRenderer != null && sw.headlessRenderer != null)
                    {
                        _p1Head = sw.headRenderer;
                        _p1HeadVisible = sw.headlessRenderer.sharedMaterial;
                        _p1Body = sw.headlessRenderer as SkinnedMeshRenderer;
                    }
                }
            }
        }

        // ---- each player's own ambient light ---------------------------------------------
        // Areas of the map (the tram, the dungeon) set the overall ambient light for "the" camera.
        // That is one global value, so with two cameras one player's area lit the other's view.
        // Before each camera draws, set the ambient light that belongs to where that camera is.

        private static VolumeStack _probeStack;
        private static SkyAndWeatherSystem _weather;
        private static float _nextWeatherLook;
        private static string _ambientReport;
        private static string _zoneP1, _zoneP2, _usedP1, _usedP2;
        private static readonly float[] _zoneAt = new float[2];
        private static readonly Camera[] _zoneCam = new Camera[2];
        private static readonly bool[] _zoneForced = new bool[2];
        private static readonly Color[] _zoneColor = new Color[2];

        private static void ApplyAmbient(Camera cam)
        {
            try
            {
                if (VolumeManager.instance == null) return;
                bool p2 = cam == _p2Cam;
                int k = p2 ? 1 : 0;
                // which light zone the camera is in: looked up ten times a second, not every picture
                if (Time.unscaledTime >= _zoneAt[k] || _zoneCam[k] != cam)
                {
                    _zoneAt[k] = Time.unscaledTime + 0.1f; _zoneCam[k] = cam;
                    if (_probeStack == null) _probeStack = VolumeManager.instance.CreateStack();
                    var data = cam.GetUniversalAdditionalCameraData();
                    Transform trigger = data.volumeTrigger != null ? data.volumeTrigger : cam.transform;
                    VolumeManager.instance.Update(_probeStack, trigger, data.volumeLayerMask);
                    var control = _probeStack.GetComponent<ReLUSystemControl>();
                    _zoneForced[k] = control != null && control.IsActive() && control.forceChangeSkyAmbientColorEnabled.value;
                    if (_zoneForced[k]) _zoneColor[k] = control.forceChangeSkyAmbientColorValue.value;
                    if (Prefs.LightingLog)
                    {
                        string zone = control == null ? "no light zone found" : !control.IsActive() ? "light zone off here"
                            : $"light zone on: near light {control.nearLightIntentity.value:0.##} ({control.nearLightMinMax.value.x:0.#}..{control.nearLightMinMax.value.y:0.#}), ambient {(_zoneForced[k] ? _zoneColor[k].ToString() : "not set")}";
                        if (p2 ? zone != _zoneP2 : zone != _zoneP1)
                        {
                            if (p2) _zoneP2 = zone; else _zoneP1 = zone;
                            MelonLogger.Msg($"lighting where {(p2 ? "player 2" : "player 1")} stands: {zone}.");
                        }
                    }
                }
                bool forced = _zoneForced[k];

                var scene = Hub.Main as GamePlayScene;
                if (scene != null && scene.skyAndWeather != null) _weather = scene.skyAndWeather;
                else if (_weather == null && Time.unscaledTime >= _nextWeatherLook)
                {
                    _nextWeatherLook = Time.unscaledTime + 10f;
                    _weather = UnityEngine.Object.FindFirstObjectByType<SkyAndWeatherSystem>();
                }
                // The sky lights a picture only while it is switched on and that camera is outdoors;
                // indoors the game leaves the ambient light black.
                bool sky = false, dark = false;
                if (_weather != null)
                {
                    bool outdoors = true;
                    if (scene != null)
                    {
                        if (p2) { var ctl = P2Manager.Controller; if (ctl != null && ctl.HasView) { Vector3 at = ctl.ViewPosition; outdoors = !scene.CheckPosIsIndoor(in at); } else outdoors = scene.IsCameraTargetOutdoor(); }
                        else outdoors = scene.IsCameraTargetOutdoor();
                    }
                    sky = _weather.mainSwitch && outdoors;
                    dark = !sky;
                }

                if (forced) RenderSettings.ambientLight = _zoneColor[k];
                else if (sky) RenderSettings.ambientLight = _weather.ambientSkyColorEval;
                else if (dark) RenderSettings.ambientLight = Color.black;

                if (cam == _p2Cam)
                {
                    string report = forced ? "set by the area player 2 is in" : sky ? "the outdoor sky's" : dark ? "none (indoors)" : "left as the game had it";
                    if (report != _ambientReport)
                    {
                        _ambientReport = report;
                        if (Prefs.LightingLog) MelonLogger.Msg($"player 2's ambient light: {report} ({RenderSettings.ambientLight}).");
                    }
                }
            }
            catch { }
        }

        private static ShadowCastingMode[] _hideSaved = Array.Empty<ShadowCastingMode>();

        // The "press to possess" tag a dead player sees floating on a mimic is for player 1 only.
        private static readonly List<Canvas> _possessTags = new List<Canvas>();
        private static readonly List<Canvas> _possessHidden = new List<Canvas>();
        private static float _nextTagLook;

        private static void HidePossessTags(bool hide)
        {
            try
            {
                if (!hide)
                {
                    foreach (var c in _possessHidden) if (c != null) c.enabled = true;
                    _possessHidden.Clear();
                    return;
                }
                if (Time.unscaledTime >= _nextTagLook)
                {
                    _nextTagLook = Time.unscaledTime + 0.5f;
                    _possessTags.Clear();
                    var main = Hub.Main;
                    var p1 = main != null ? main.GetMyAvatar() : null;
                    if (p1 != null && p1.dead) // the tags only exist for a dead player 1
                        foreach (var a in main.protoActorMap.Values)
                        {
                            if (a == null || a._possessionUI == null) continue;
                            var c = a._possessionUI.GetComponentInParent<Canvas>(true);
                            if (c == null) c = a._possessionUI.GetComponentInChildren<Canvas>(true);
                            if (c != null) _possessTags.Add(c);
                        }
                }
                foreach (var c in _possessTags)
                    if (c != null && c.enabled && c.gameObject.activeInHierarchy) { c.enabled = false; _possessHidden.Add(c); }
            }
            catch { }
        }

        private static void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (!Splitting) return;
            if (cam == _p2Cam || cam == _main) ApplyAmbient(cam);
            if (cam != _p2Cam || _mirror) return;
            SwapViewLights(true);
            if (_testLight != null) _testLight.enabled = true;
            HidePossessTags(true);
            if (_ownBody != null) _ownBody.forceRenderingOff = false;
            // Player 2 does not see their own body, but it still casts its shadow.
            if (_hideSaved.Length != _hideForP2.Length) _hideSaved = new ShadowCastingMode[_hideForP2.Length];
            for (int i = 0; i < _hideForP2.Length; i++)
            {
                var r = _hideForP2[i];
                if (r == null) continue;
                _hideSaved[i] = r.shadowCastingMode;
                if (r.shadowCastingMode == ShadowCastingMode.Off) r.forceRenderingOff = true;
                else r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
            // Unless player 2 is looking through player 1's eyes, give player 1 their head back.
            if (_p1Head != null && _p1HeadVisible != null && _bodyOwner != _p1Cached)
            {
                _p1HeadSaved = _p1Head.sharedMaterial;
                _p1Head.sharedMaterial = _p1HeadVisible;
                // Mods that recolour the body do it per body part; the head must get the body's colours too.
                try
                {
                    if (_p1Body != null)
                    {
                        if (_headBlock == null) { _headBlock = new MaterialPropertyBlock(); _headBlockSaved = new MaterialPropertyBlock(); }
                        _p1Head.GetPropertyBlock(_headBlockSaved, 0);
                        _p1Body.GetPropertyBlock(_headBlock, 0);
                        _p1Head.SetPropertyBlock(_headBlock, 0);
                        _headBlockSet = true;
                    }
                }
                catch { }
            }
        }

        private static void OnEndCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (Prefs.LightingLog && Splitting && (cam == _p2Cam || cam == _main))
            {
                try
                {
                    Vector4 mm = Shader.GetGlobalVector("_NearLightMinMax");
                    string used = $"near light {Shader.GetGlobalFloat("_NearLightIntensity"):0.##} ({mm.x:0.#}..{mm.y:0.#}), ambient {RenderSettings.ambientLight}";
                    if (cam == _p2Cam ? used != _usedP2 : used != _usedP1)
                    {
                        if (cam == _p2Cam) _usedP2 = used; else _usedP1 = used;
                        MelonLogger.Msg($"lighting actually used for {(cam == _p2Cam ? "player 2" : "player 1")}'s picture: {used}.");
                    }
                }
                catch { }
            }
            if (cam != _p2Cam || _mirror) return;
            SwapViewLights(false);
            if (_testLight != null) _testLight.enabled = false;
            HidePossessTags(false);
            if (_ownBody != null) _ownBody.forceRenderingOff = true;
            for (int i = 0; i < _hideForP2.Length && i < _hideSaved.Length; i++)
            {
                var r = _hideForP2[i];
                if (r == null) continue;
                if (_hideSaved[i] == ShadowCastingMode.Off) r.forceRenderingOff = false;
                else r.shadowCastingMode = _hideSaved[i];
            }
            if (_p1HeadSaved != null && _p1Head != null)
            {
                _p1Head.sharedMaterial = _p1HeadSaved;
                _p1HeadSaved = null;
                if (_headBlockSet) { _headBlockSet = false; try { _p1Head.SetPropertyBlock(_headBlockSaved, 0); } catch { } }
            }
        }

        // ---- the game's HUD stays on player 1's half ----------------------------

        private static void UpdateHud(Camera main)
        {
            if (!Prefs.ConfineHud) { ReleaseHud(); return; }

            if (_uiCam == null)
            {
                var go = new GameObject("SplitScreen Player 1 HUD Camera");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _uiCam = go.AddComponent<Camera>();
                _uiCam.clearFlags = CameraClearFlags.Depth;
                _uiCam.cullingMask = 1 << UILayer;
                _uiCam.orthographic = true;
                _uiCam.nearClipPlane = 0.1f;
                _uiCam.farClipPlane = 50f;
                _uiCam.transform.position = new Vector3(0f, -5000f, 0f);
                var data = _uiCam.GetUniversalAdditionalCameraData();
                data.renderType = CameraRenderType.Overlay;
                data.renderPostProcessing = false;
                data.renderShadows = false;
            }
            _uiCam.enabled = true;
            // Same part of the screen as player 1's view, so the menus are laid out for that area and the
            // mouse lines up with what is drawn there.
            if (_uiCam.rect != main.rect) _uiCam.rect = main.rect;

            var stack = main.GetUniversalAdditionalCameraData().cameraStack;
            if (stack != null && !stack.Contains(_uiCam)) stack.Add(_uiCam);

            if (Time.unscaledTime < _nextCanvasScan) return;
            _nextCanvasScan = Time.unscaledTime + 0.5f;
            if (_moved.Count > 0)
            {
                _deadCanvases.Clear();
                foreach (var kv in _moved) if (kv.Key == null) _deadCanvases.Add(kv.Key);
                if (_deadCanvases.Count > 0) { var keep = new Dictionary<Canvas, RenderMode>(); foreach (var kv in _moved) if (kv.Key != null) keep[kv.Key] = kv.Value; _moved.Clear(); foreach (var kv in keep) _moved[kv.Key] = kv.Value; }
            }
            foreach (var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (canvas == null || !canvas.isRootCanvas || canvas.renderMode != RenderMode.ScreenSpaceOverlay) continue;
                if (canvas.gameObject.layer != UILayer) continue; // would vanish on a UI-only camera
                _moved[canvas] = canvas.renderMode;
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = _uiCam;
                canvas.planeDistance = 10f;
            }
        }

        private static readonly List<Canvas> _deadCanvases = new List<Canvas>();

        private static void ReleaseHud()
        {
            if (_moved.Count > 0)
            {
                foreach (var kv in _moved)
                {
                    try
                    {
                        if (kv.Key == null) continue;
                        if (kv.Key.worldCamera == _uiCam) kv.Key.worldCamera = null;
                        kv.Key.renderMode = kv.Value;
                    }
                    catch { }
                }
                _moved.Clear();
            }
            if (_uiCam != null)
            {
                try
                {
                    if (_main != null) _main.GetUniversalAdditionalCameraData().cameraStack?.Remove(_uiCam);
                    else if (Camera.main != null) Camera.main.GetUniversalAdditionalCameraData().cameraStack?.Remove(_uiCam);
                }
                catch { }
                _uiCam.enabled = false;
            }
            _nextCanvasScan = 0f;
        }

        // ---- dungeon rooms far from player 1 ----------------------------------------

        // ---- lights carried by player 1's view ------------------------------------------
        // Any light that hangs on player 1's camera or eyes only lights what is near player 1.
        // Player 2 gets matching copies on their camera; each player's set is lit for their own
        // half only.

        private static readonly List<Light> _p1Lights = new List<Light>();
        private static readonly List<Light> _p2Lights = new List<Light>();
        private static readonly List<bool> _p1LightWasOn = new List<bool>();
        private static Transform _lightsFrom;
        private static float _nextLightScan;

        private static void UpdateViewLights(Camera main)
        {
            if (Time.unscaledTime < _nextLightScan && _lightsFrom == main.transform) return;
            _nextLightScan = Time.unscaledTime + 2f;
            _lightsFrom = main.transform;

            var found = new List<Light>();
            found.AddRange(main.GetComponentsInChildren<Light>(true));
            ProtoActor me = null;
            try
            {
                me = Hub.Main != null ? Hub.Main.GetMyAvatar() : null;
                if (me != null)
                    foreach (var l in me.GetComponentsInChildren<Light>(true))
                        if (!found.Contains(l) && l != me.mountedLight && l.GetComponentInParent<Flashlight>() == null) found.Add(l);
            }
            catch { }
            found.RemoveAll(l => l == null || l.type == LightType.Directional || _p2Lights.Contains(l));
            if (Prefs.LightingLog) { ReportNearbyLights(main, me, found); ReportPlayer2Lights(main); }

            bool same = found.Count == _p1Lights.Count;
            for (int i = 0; same && i < found.Count; i++) same = found[i] == _p1Lights[i] && _p2Lights[i] != null;
            if (same) return;

            ClearViewLights();
            foreach (var src in found)
            {
                var go = new GameObject("SplitScreen copy of " + src.name);
                // A light that turns with player 1's view goes on player 2's camera; one that rides on
                // player 1's body goes on player 2's body.
                bool onView = src.transform.IsChildOf(main.transform) || (me != null && me.camRoot != null && src.transform.IsChildOf(me.camRoot));
                var p2Actor = P2Manager.Controller != null ? P2Manager.Controller.Actor : null;
                if (onView || me == null || p2Actor == null)
                {
                    go.transform.SetParent(_p2Cam.transform, false);
                    go.transform.localPosition = main.transform.InverseTransformPoint(src.transform.position);
                    go.transform.localRotation = Quaternion.Inverse(main.transform.rotation) * src.transform.rotation;
                }
                else
                {
                    go.transform.SetParent(p2Actor.transform, false);
                    go.transform.localPosition = me.transform.InverseTransformPoint(src.transform.position);
                    go.transform.localRotation = Quaternion.Inverse(me.transform.rotation) * src.transform.rotation;
                }
                var copy = go.AddComponent<Light>();
                copy.type = src.type; copy.color = src.color; copy.intensity = src.intensity; copy.range = src.range;
                copy.spotAngle = src.spotAngle; copy.innerSpotAngle = src.innerSpotAngle; copy.bounceIntensity = src.bounceIntensity;
                copy.cullingMask = src.cullingMask; copy.renderingLayerMask = src.renderingLayerMask; copy.renderMode = src.renderMode;
                copy.shadows = src.shadows; copy.shadowStrength = src.shadowStrength; copy.cookie = src.cookie;
                copy.colorTemperature = src.colorTemperature; copy.useColorTemperature = src.useColorTemperature;
                copy.enabled = false;
                _p1Lights.Add(src);
                _p2Lights.Add(copy);
            }
            var names = new System.Text.StringBuilder();
            foreach (var l in found) names.Append($" '{l.name}' ({l.type}, range {l.range:F1}, intensity {l.intensity:F2}, on {l.isActiveAndEnabled})");
            MelonLogger.Msg(found.Count == 0
                ? "player 1's view carries no light of its own."
                : $"player 1's view carries {found.Count} light(s), copied for player 2:{names}");
        }

        private static string _lastLightReport;

        /// <summary>Writes to the log which lights sit right by player 1, so a light that follows them can be found.</summary>
        private static void ReportNearbyLights(Camera main, ProtoActor me, List<Light> carried)
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                Vector3 at = main.transform.position;
                foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    if (l == null || !l.enabled || l.type == LightType.Directional || _p2Lights.Contains(l)) continue;
                    float d = Vector3.Distance(at, l.transform.position);
                    if (d > 2.5f) continue;
                    var path = l.name; var t = l.transform.parent;
                    for (int i = 0; i < 4 && t != null; i++, t = t.parent) path = t.name + "/" + path;
                    sb.Append($"\n    {(carried.Contains(l) ? "[copied]" : "[not copied]")} {path}  {l.type} range {l.range:F1} intensity {l.intensity:F2}");
                }
                float near = Shader.GetGlobalFloat("_NearLightIntensity"); Vector4 mm = Shader.GetGlobalVector("_NearLightMinMax");
                string report = $"near-light shader {near:F2} ({mm.x:F1}..{mm.y:F1}); lights within 2.5 m of player 1:{(sb.Length == 0 ? " none" : sb.ToString())}";
                string key = System.Text.RegularExpressions.Regex.Replace(report, "intensity [0-9.]+", "");
                if (key == _lastLightReport) return;
                _lastLightReport = key;
                MelonLogger.Msg("" + report);
            }
            catch { }
        }

        private static string _lastP2LightReport;

        /// <summary>Writes to the log every light around player 2, on or off, and what sits on it that could switch it.</summary>
        private static void ReportPlayer2Lights(Camera main)
        {
            try
            {
                var ctl = P2Manager.Controller;
                if (ctl == null || !ctl.HasView || _p2Cam == null) return;
                Vector3 at = ctl.ViewPosition;
                var sb = new System.Text.StringBuilder();
                float apart = Vector3.Distance(at, main.transform.position);
                sb.Append($"players {(apart < 6f ? "together" : "apart")}; cameras: player 1 mask {main.cullingMask:X} / player 2 mask {_p2Cam.cullingMask:X}");
                foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (l == null || _p2Lights.Contains(l)) continue;
                    if (l.type != LightType.Directional && Vector3.Distance(at, l.transform.position) > 7f) continue;
                    var path = l.name; var t = l.transform.parent;
                    for (int i = 0; i < 3 && t != null; i++, t = t.parent) path = t.name + "/" + path;
                    sb.Append($"\n    {path}: {l.type} {(l.isActiveAndEnabled ? "ON" : l.enabled ? "OFF (object off)" : "OFF (switched off)")} layers {l.cullingMask:X}/{l.renderingLayerMask:X} scripts:");
                    t = l.transform;
                    for (int i = 0; i < 3 && t != null; i++, t = t.parent)
                        foreach (var c in t.GetComponents<MonoBehaviour>())
                            if (c != null) sb.Append(" " + c.GetType().Name);
                }
                string report = sb.ToString();
                if (report == _lastP2LightReport) return;
                _lastP2LightReport = report;
                MelonLogger.Msg("lights around player 2 (within 7 m, and suns): " + report);
            }
            catch { }
        }

        private static void ClearViewLights()
        {
            foreach (var l in _p2Lights) if (l != null) UnityEngine.Object.Destroy(l.gameObject);
            _p2Lights.Clear();
            _p1Lights.Clear();
        }

        /// <summary>For player 2's half: their copies on, player 1's originals off. Undone afterwards.</summary>
        private static void SwapViewLights(bool forP2)
        {
            if (forP2)
            {
                _p1LightWasOn.Clear();
                for (int i = 0; i < _p1Lights.Count; i++)
                {
                    var src = _p1Lights[i]; var copy = _p2Lights[i];
                    bool on = src != null && src.enabled;
                    _p1LightWasOn.Add(on);
                    if (src == null || copy == null) continue;
                    if (src.isActiveAndEnabled) { copy.intensity = src.intensity; copy.color = src.color; copy.range = src.range; copy.enabled = true; }
                    else copy.enabled = false;
                    if (copy.transform.parent == _p2Cam.transform) src.enabled = false; // body lights stay: player 2 sees player 1 lit
                }
            }
            else
            {
                for (int i = 0; i < _p1Lights.Count && i < _p1LightWasOn.Count; i++)
                {
                    if (_p1Lights[i] != null) _p1Lights[i].enabled = _p1LightWasOn[i];
                    // A light on player 2's body stays on for player 1's half too, as player 1's does for player 2.
                    if (_p2Lights[i] != null && _p2Lights[i].transform.parent == _p2Cam.transform) _p2Lights[i].enabled = false;
                }
                _p1LightWasOn.Clear();
            }
        }

        // ---- rooms, floors and lights follow BOTH players ---------------------------------
        // The game only draws and lights what is around player 1. Rather than switch that off
        // (the whole dungeon at once), add what is around player 2 to it.

        private static bool _zonesForced;
        private static DunGen.Tile _p2Tile;
        private static DunGen.AdjacentRoomCulling _tileOwner;
        private static bool _p1Under, _p2Under;
        private static float _nextZoneCheck;

        // ---- outdoors and the building's inside, for both players ------------------------

        private static bool _bothAreas;
        private static bool _applyingAreas;

        /// <summary>The game just switched scenery for player 1; add player 2's again on the next frame.</summary>
        public static void AreaSwitched() { if (!_applyingAreas) _bothAreas = false; }

        /// <summary>
        /// The game draws either the outdoors or the inside of the building, whichever player 1 is in.
        /// While the players are in different ones, draw both.
        /// </summary>
        private static bool _p2Indoor;

        /// <summary>The game hides characters player 1 cannot see; true when player 2 can see this one.</summary>
        public static bool VisibleToPlayer2(ProtoActor actor)
        {
            try
            {
                var ctl = P2Manager.Controller;
                if (!Splitting || ctl == null || !ctl.HasView || actor == null) return false;
                if (actor == ctl.Actor) return true;
                var scene = Hub.Main as GamePlayScene;
                var culler = scene != null ? scene.dungenCuller : null;
                if (culler == null) return false;
                var tile = actor.UpdateCullingTile(culler);
                return _p2Indoor ? tile != null && culler.IsTileVisible(tile) : tile == null;
            }
            catch { return false; }
        }

        private static void UpdateAreas(P2Controller ctl)
        {
            var scene = Hub.s != null && Hub.s.pdata != null ? Hub.s.pdata.main as GamePlayScene : null;
            if (scene == null || ctl == null || ctl.Actor == null) { _bothAreas = false; return; }
            Vector3 at = ctl.ViewPosition;
            bool p1In = !scene.IsCameraTargetOutdoor(); // what player 1's screen shows, also while they spectate
            bool p2In = scene.CheckPosIsIndoor(in at);
            _p2Indoor = p2In;
            bool apart = p2In != p1In;
            // The game only moves the sun while player 1 looks at the outdoors.
            if (apart && !p2In && scene.skyAndWeather != null) scene.skyAndWeather.SetTime(scene.worldTime);
            if (apart == _bothAreas) return;
            _applyingAreas = true;
            try
            {
                if (apart)
                {
                    scene.TurnOnOutDoorRenderables();
                    scene.TurnOnInDoorRenderables();
                    if (scene.skyAndWeather != null) scene.skyAndWeather.TurnOn(scene.currentWeather);
                    MelonLogger.Msg("the players are in different areas (outdoors / inside): drawing both.");
                }
                else scene.SwitchToIndoorOrOutdoorRenderables(p1In);
                _bothAreas = apart;
            }
            finally { _applyingAreas = false; }
        }

        private static void ReleaseAreas()
        {
            if (!_bothAreas) return;
            _bothAreas = false;
            try
            {
                var scene = Hub.s != null && Hub.s.pdata != null ? Hub.s.pdata.main as GamePlayScene : null;
                if (scene != null) { _applyingAreas = true; scene.SwitchToIndoorOrOutdoorRenderables(!scene.IsCameraTargetOutdoor()); }
            }
            catch { }
            finally { _applyingAreas = false; }
        }

        private static void UpdateRoomCulling()
        {
            var culler = Hub.Main != null ? Hub.Main.dungenCuller : null;
            if (culler != null && culler.Ready)
            {
                if (Prefs.ShowAllRooms)
                {
                    if (!culler.relumod_CullingDisabled) { culler.relumod_SetCullingDisabled(true); _cullingForced = true; }
                }
                else
                {
                    if (_cullingForced) { _cullingForced = false; culler.relumod_SetCullingDisabled(false); }
                    if (_tileOwner != culler) { _tileOwner = culler; _p2Tile = null; }
                    var ctl = P2Manager.Controller;
                    DunGen.Tile now = ctl != null && ctl.HasView ? FindTile(culler, ctl.ViewPosition, _p2Tile) : null;
                    if (now != _p2Tile)
                    {
                        _p2Tile = now;
                        if (!culler.relumod_Suppressed && !culler.relumod_CullingDisabled) culler.RefreshVisibility();
                    }
                }
            }
            else { _p2Tile = null; _tileOwner = null; }

            // Floors: the game shows one floor at a time, by player 1's height. Show both when the
            // players are on different floors, and go back to one when they are together.
            if (Time.unscaledTime < _nextZoneCheck) return;
            _nextZoneCheck = Time.unscaledTime + 0.25f;
            var scene = Hub.Main as GamePlayScene;
            var zones = scene != null ? scene.VerticalZone : null;
            if (zones == null || !zones._built) { _zonesForced = false; return; }
            var view = P2Manager.Controller;
            if (view == null || !view.HasView || _main == null) return;
            _p1Under = Under(_main.transform.position.y, zones, _p1Under);
            _p2Under = Under(view.ViewPosition.y, zones, _p2Under);
            bool both = Prefs.ShowAllRooms || _p1Under != _p2Under;
            if (both && !zones._zoneCullingDisabled) { zones.SetZoneCullingDisabled(true); _zonesForced = true; }
            else if (!both && _zonesForced) { _zonesForced = false; zones.SetZoneCullingDisabled(false); }
        }

        private static bool Under(float y, VerticalZoneCulling zones, bool was)
        {
            if (y <= zones.zoneSwitchY - zones.hysteresis) return true;
            if (y >= zones.zoneSwitchY) return false;
            return was;
        }

        private static DunGen.Tile FindTile(DunGen.AdjacentRoomCulling culler, Vector3 pos, DunGen.Tile last)
        {
            if (last != null && last.Bounds.Contains(pos)) return last;
            var now = culler.relumod_FastFindCurrentTile(pos, 0f); // the game's own grid lookup
            return now != null ? now : last; // between rooms: keep the previous one
        }

        /// <summary>Called right after the game lists the rooms around player 1: add the ones around player 2.</summary>
        public static void AddPlayer2Rooms(DunGen.AdjacentRoomCulling culler)
        {
            if (!Splitting || _p2Tile == null || culler != _tileOwner || culler.relumod_CullingDisabled || culler.relumod_Suppressed) return;
            var visible = culler.visibleTiles;
            var mine = _roomScratch;
            mine.Clear();
            mine.Add(_p2Tile);
            int from = 0;
            for (int depth = 0; depth < culler.AdjacentTileDepth; depth++)
            {
                int count = mine.Count;
                for (int j = from; j < count; j++)
                {
                    foreach (var doorway in mine[j].UsedDoorways)
                    {
                        if (doorway == null || doorway.ConnectedDoorway == null) continue;
                        var tile = doorway.ConnectedDoorway.Tile;
                        if (tile == null || mine.Contains(tile)) continue;
                        if (culler.CullBehindClosedDoors)
                        {
                            var door = doorway.DoorComponent;
                            if (door != null && door.ShouldCullBehind) continue;
                        }
                        mine.Add(tile);
                    }
                }
                from = count;
            }
            for (int i = 0; i < mine.Count; i++)
                if (!visible.Contains(mine[i])) visible.Add(mine[i]);
        }

        private static readonly List<DunGen.Tile> _roomScratch = new List<DunGen.Tile>();

        private static void ReleaseRoomCulling()
        {
            _p2Tile = null;
            try
            {
                if (_zonesForced)
                {
                    _zonesForced = false;
                    var scene = Hub.Main as GamePlayScene;
                    if (scene != null && scene.VerticalZone != null) scene.VerticalZone.SetZoneCullingDisabled(false);
                }
                var culler = Hub.Main != null ? Hub.Main.dungenCuller : null;
                if (culler == null) { _cullingForced = false; return; }
                if (_cullingForced) { _cullingForced = false; culler.relumod_SetCullingDisabled(false); }
                else if (culler.Ready && !culler.relumod_Suppressed && !culler.relumod_CullingDisabled) culler.RefreshVisibility();
            }
            catch { }
        }
    }
}
