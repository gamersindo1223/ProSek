using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using ProSek.Core;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Plays a 3D Live PV from one shared clock:
    /// <list type="bullet">
    ///   <item>Stage, <c>StageDecoration0..N</c>, and <c>CameraDecoration</c> (with dynamic FOV frustum scaling at <c>z = 0.15m</c>), driven by multi-target <see cref="PlayableGraph"/>s from <c>live_pv/timeline/{id}/stage</c>.</item>
    ///   <item>Camera path + <c>mainCam/CamParam</c> animated FOV + <see cref="PjskPostProcess"/> LUT/Bloom/LightOverlay/MeshFlare/Vignette/FadeOut from <c>live_pv/timeline/{id}/camera</c>.</item>
    ///   <item>Stage/character lighting, <see cref="Sekai.Core.SekaiGlobalSettings"/> linear fog, per-actor <c>Character{N}AmbientLight</c>/<c>RimLight</c> (including <c>_insert</c>), and <c>Character{N}_PartsAmbientLight</c> from <c>live_pv/timeline/{id}/light</c>.</item>
    ///   <item>Spawned particle &amp; animated mesh effects from <c>live_pv/timeline/{id}/effect</c>.</item>
    /// </list>
    /// </summary>
    public class LivePvPlayer : MonoBehaviour
    {
        private const float CameraDecorationDistance = 0.15f;

        private sealed class EffectClip
        {
            public string TrackName;
            public LiveEffectClip Asset;
            public double Start;
            public double End;
            public double ClipIn;
            public double TimeScale;
            public GameObject Instance;
        }

        private sealed class TimedAnimClip
        {
            public double Start;
            public double End;
            public double ClipIn;
            public double TimeScale;
            public AnimationClip Clip;
            public AnimationClipPlayable Playable;
        }

        private sealed class StageTargetBinding
        {
            public GameObject Target;
            public Animator Animator;
            public AnimationLayerMixerPlayable LayerMixer;
            public readonly List<List<TimedAnimClip>> TrackLayers = new List<List<TimedAnimClip>>();
            public readonly List<AnimationMixerPlayable> ClipMixers = new List<AnimationMixerPlayable>();
        }

        private sealed class TimedPartsAmbientClip
        {
            public double Start;
            public double End;
            public double EaseIn;
            public double EaseOut;
            public Sekai.Core.Live.CharacterPartsAmbientLightClip Asset;

            public float NormalizedTime(double time)
            {
                double dur = End - Start;
                return dur > 1e-4 ? Mathf.Clamp01((float)((time - Start) / dur)) : 0f;
            }

            public float Weight(double time)
            {
                if (time < Start || time > End) return 0f;
                float w = 1f;
                if (EaseIn > 1e-4 && time - Start < EaseIn)
                {
                    w = Mathf.Min(w, Mathf.Clamp01((float)((time - Start) / EaseIn)));
                }
                if (EaseOut > 1e-4 && End - time < EaseOut)
                {
                    w = Mathf.Min(w, Mathf.Clamp01((float)((End - time) / EaseOut)));
                }
                return w;
            }
        }

        public static string[] RigCandidates => PjskGeneratedConfig.CameraRigCandidates;

        private PjskBundleLoader _loader;
        private GameObject _stageRoot;
        private readonly List<GameObject> _stageDecorations = new List<GameObject>();
        private GameObject _cameraDecoration;
        private readonly List<GameObject> _stageAccessories = new List<GameObject>();

        private GameObject _rigRoot;
        private Animator _rigAnimator;
        private PlayableGraph _graph;
        private AnimationClipPlayable _cameraPlayable;
        private AnimationClip _cameraClip;
        private Camera _camera;
        private Transform _camParam;
        private PjskPostProcess _postProcess;
        private readonly List<Transform> _rigLeaves = new List<Transform>();
        private readonly List<IPvTimeSink> _sinks = new List<IPvTimeSink>();

        private AnimationClip[] _stageClips;
        private string _stageClipReport = "none";
        private PlayableGraph _stageGraph;
        private readonly List<StageTargetBinding> _stageBindings = new List<StageTargetBinding>();

        private readonly List<EffectClip> _effectClips = new List<EffectClip>();
        private GameObject _effectsRoot;
        private string _effectReport = "none";

        private GameObject _lightRig;
        private PlayableGraph _lightGraph;
        private readonly List<GameObject> _lightRigs = new List<GameObject>();
        private Sekai.SekaiAmbientLight _ambientLight;
        private Sekai.SekaiDirectionalLight _dirLight;
        private Sekai.Core.SekaiGlobalSettings _globalSettings;
        private Sekai.Core.SekaiCharacterAmbientLight _defaultCharAmbient;
        private Sekai.Core.SekaiCharacterRimLight _defaultCharRim;
        private readonly Dictionary<(bool isInsert, int slot), Sekai.Core.SekaiCharacterAmbientLight> _actorAmbients =
            new Dictionary<(bool isInsert, int slot), Sekai.Core.SekaiCharacterAmbientLight>();
        private readonly Dictionary<(bool isInsert, int slot), Sekai.Core.SekaiCharacterRimLight> _actorRims =
            new Dictionary<(bool isInsert, int slot), Sekai.Core.SekaiCharacterRimLight>();
        private readonly Dictionary<int, List<TimedPartsAmbientClip>> _partsAmbientBySlot =
            new Dictionary<int, List<TimedPartsAmbientClip>>();
        private readonly List<AnimationClipPlayable> _lightPlayables = new List<AnimationClipPlayable>();
        private readonly List<AnimationClip> _lightClips = new List<AnimationClip>();
        private AnimationClip _ambientClip;
        private string _lightReport = "none";
        private float _lightLogAt = -1f;

        public bool IsLoaded { get; private set; }
        public string LastError { get; private set; }
        public bool IsPlaying { get; private set; }
        public bool Loop { get; set; } = true;
        public bool RemapShaders { get; set; } = true;

        public float CameraDuration => _cameraClip != null ? _cameraClip.length : 0f;
        public double CameraTime { get; private set; }
        public Camera ActiveCamera => _camera;

        public int StageRendererCount
        {
            get
            {
                int total = _stageRoot != null ? _stageRoot.GetComponentsInChildren<Renderer>(true).Length : 0;
                for (int i = 0; i < _stageAccessories.Count; i++)
                {
                    if (_stageAccessories[i] != null)
                    {
                        total += _stageAccessories[i].GetComponentsInChildren<Renderer>(true).Length;
                    }
                }
                return total;
            }
        }

        public Transform RigRoot => _rigRoot != null ? _rigRoot.transform : null;

        public void AddSink(IPvTimeSink sink)
        {
            if (sink != null && !_sinks.Contains(sink))
            {
                _sinks.Add(sink);
            }
        }

        public void RemoveSink(IPvTimeSink sink)
        {
            _sinks.Remove(sink);
        }

        public void Initialize(PjskBundleLoader loader)
        {
            _loader = loader;
        }

        // ---------------------------------------------------------------- stage

        private Sekai.Core.MusicVideoData LoadMvData(int musicId)
        {
            if (musicId <= 0 || _loader == null)
            {
                return null;
            }
            string bundleName = PjskPaths.MvData(musicId);
            if (!_loader.Store.Exists(bundleName))
            {
                return null;
            }
            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                return bundle.LoadAllAssets<Sekai.Core.MusicVideoData>().FirstOrDefault();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ProSek] mv_data '{bundleName}' load warning: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// Load the authoritative stage for <paramref name="musicId"/> (honoring
        /// <c>mv_data.stageInfo.id</c> and <c>skipBaseStageLoad</c> unless an explicit
        /// user override stage was chosen).
        /// </summary>
        public GameObject LoadSongStage(int musicId, int stageIdHint = 0, bool forceOverride = false)
        {
            Sekai.Core.MusicVideoData mvData = LoadMvData(musicId);
            if (!forceOverride && mvData != null)
            {
                if (mvData.stageInfo.skipBaseStageLoad)
                {
                    UnloadStage();
                    _stageRoot = new GameObject($"Stage_SkipBase_{musicId:0000}");
                    LastError = null;
                    return _stageRoot;
                }
                if (mvData.stageInfo.id > 0 && _loader.Store.Exists(PjskPaths.Stage(mvData.stageInfo.id)))
                {
                    return LoadStage(mvData.stageInfo.id);
                }
            }
            int targetStage = stageIdHint > 0 ? stageIdHint : 1;
            return LoadStage(targetStage);
        }

        public GameObject LoadStage(int stageId)
        {
            UnloadStage();
            string bundleName = PjskPaths.Stage(stageId);
            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                GameObject prefab = LoadMainPrefab(bundle, "stage");
                if (prefab == null)
                {
                    throw new InvalidOperationException($"no prefab in '{bundleName}'");
                }

                _stageRoot = Instantiate(prefab);
                _stageRoot.name = "Stage_" + stageId;
                if (RemapShaders)
                {
                    PjskMaterialRemap.Apply(_stageRoot);
                }
                PrepareStage(_stageRoot);
                LastError = null;
                return _stageRoot;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Debug.LogError($"[ProSek] stage load failed: {e}");
                return null;
            }
        }

        private static GameObject LoadMainPrefab(AssetBundle bundle, string preferredName)
        {
            if (bundle == null) return null;
            string suffix = "/" + preferredName + ".prefab";
            string exactFile = preferredName + ".prefab";
            foreach (string assetPath in bundle.GetAllAssetNames())
            {
                if (assetPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(assetPath, exactFile, StringComparison.OrdinalIgnoreCase))
                {
                    GameObject p = bundle.LoadAsset<GameObject>(assetPath);
                    if (p != null) return p;
                }
            }
            foreach (string assetPath in bundle.GetAllAssetNames())
            {
                if (assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    GameObject p = bundle.LoadAsset<GameObject>(assetPath);
                    if (p != null) return p;
                }
            }
            GameObject[] allGos = bundle.LoadAllAssets<GameObject>();
            return allGos.FirstOrDefault(go => string.Equals(go.name, preferredName, StringComparison.OrdinalIgnoreCase))
                   ?? allGos.FirstOrDefault(go => !go.name.StartsWith("mdl_", StringComparison.Ordinal))
                   ?? allGos.FirstOrDefault();
        }

        private static void PrepareStage(GameObject stage)
        {
            foreach (Renderer r in stage.GetComponentsInChildren<Renderer>(true))
            {
                if (r.name.IndexOf("lookat_axis", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.enabled = false;
                }
                else if (r.name.IndexOf("penlight", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    r.enabled = true;
                }
            }
        }

        /// <summary>
        /// Instantiate <c>StageDecoration0..N</c> and <c>CameraDecoration</c> (plus optional
        /// <c>stage_override_texture</c>) using <see cref="Sekai.Core.MusicVideoData"/> when available.
        /// </summary>
        public int LoadStageAccessories(int musicId)
        {
            if (_loader == null)
            {
                return 0;
            }
            if (_stageRoot == null)
            {
                _stageRoot = new GameObject($"Stage_Empty_{musicId:0000}");
            }

            Sekai.Core.MusicVideoData mvData = LoadMvData(musicId);
            int added = 0;

            // 1. Optional stage texture override
            string overrideTexBundle = PjskPaths.StageOverrideTexture(musicId);
            if ((mvData == null || mvData.stageInfo.overrideTexture) && _loader.Store.Exists(overrideTexBundle))
            {
                ApplyStageOverrideTextures(overrideTexBundle);
            }

            // 2. Stage decorations (StageDecoration0..N) at world origin so stage timeline paths bind 1:1
            var decoIds = new List<int>();
            if (mvData != null)
            {
                if (mvData.stageInfo.stageDecorationInfos != null)
                {
                    for (int i = 0; i < mvData.stageInfo.stageDecorationInfos.Length; i++)
                    {
                        int id = mvData.stageInfo.stageDecorationInfos[i].id;
                        if (id > 0 && !decoIds.Contains(id)) decoIds.Add(id);
                    }
                }
                if (mvData.stageInfo.additionalStageDecorationInfos != null)
                {
                    for (int i = 0; i < mvData.stageInfo.additionalStageDecorationInfos.Length; i++)
                    {
                        int id = mvData.stageInfo.additionalStageDecorationInfos[i].id;
                        if (id > 0 && !decoIds.Contains(id)) decoIds.Add(id);
                    }
                }
            }
            if (decoIds.Count == 0)
            {
                decoIds.Add(musicId);
            }

            for (int i = 0; i < decoIds.Count; i++)
            {
                string bundleName = PjskPaths.StageDecoration(decoIds[i]);
                if (!_loader.Store.Exists(bundleName))
                {
                    continue;
                }
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                    GameObject prefab = LoadMainPrefab(bundle, "decoration");
                    if (prefab == null) continue;

                    GameObject inst = Instantiate(prefab);
                    inst.name = $"StageDecoration{_stageDecorations.Count}";
                    inst.transform.position = Vector3.zero;
                    inst.transform.rotation = Quaternion.identity;
                    inst.transform.localScale = Vector3.one;
                    if (RemapShaders)
                    {
                        PjskMaterialRemap.Apply(inst);
                    }
                    PrepareStage(inst);
                    _stageDecorations.Add(inst);
                    _stageAccessories.Add(inst);
                    added++;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] stage_decoration '{bundleName}' failed: {e.Message}");
                }
            }

            // 3. CameraDecoration (2.5D cinema overlay parented to ProSekCamera at z = 0.15m)
            string camDecoBundle = PjskPaths.CameraDecoration(musicId);
            bool wantCamDeco = (mvData == null || mvData.cameraInfo.hasCameraDecoration) && _loader.Store.Exists(camDecoBundle);
            if (wantCamDeco)
            {
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(camDecoBundle);
                    GameObject prefab = LoadMainPrefab(bundle, "decoration");
                    if (prefab != null)
                    {
                        GameObject inst = Instantiate(prefab);
                        inst.name = "CameraDecoration";
                        if (RemapShaders)
                        {
                            PjskMaterialRemap.Apply(inst);
                        }
                        PrepareStage(inst);
                        _cameraDecoration = inst;
                        _stageAccessories.Add(inst);
                        AttachCameraDecorationToCamera();
                        added++;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] camera_decoration '{camDecoBundle}' failed: {e.Message}");
                }
            }

            if (added > 0)
            {
                Debug.Log($"[ProSek] loaded {added} stage/camera decoration(s) for song {musicId:0000}");
            }
            return added;
        }

        private void ApplyStageOverrideTextures(string bundleName)
        {
            if (_stageRoot == null) return;
            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                Texture2D[] textures = bundle.LoadAllAssets<Texture2D>();
                if (textures == null || textures.Length == 0) return;

                var byName = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < textures.Length; i++)
                {
                    if (textures[i] != null) byName[textures[i].name] = textures[i];
                }

                int swapped = 0;
                foreach (Renderer r in _stageRoot.GetComponentsInChildren<Renderer>(true))
                {
                    foreach (Material m in r.sharedMaterials)
                    {
                        if (m == null || m.mainTexture == null) continue;
                        if (byName.TryGetValue(m.mainTexture.name, out Texture2D replacement))
                        {
                            m.mainTexture = replacement;
                            swapped++;
                        }
                    }
                }
                if (swapped > 0)
                {
                    Debug.Log($"[ProSek] applied {swapped} stage override texture(s) from '{bundleName}'");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ProSek] stage_override_texture '{bundleName}' failed: {e.Message}");
            }
        }

        private void AttachCameraDecorationToCamera()
        {
            if (_cameraDecoration == null || _camera == null)
            {
                return;
            }
            if (_cameraDecoration.transform.parent != _camera.transform)
            {
                _cameraDecoration.transform.SetParent(_camera.transform, false);
            }
            _cameraDecoration.transform.localPosition = new Vector3(0f, 0f, CameraDecorationDistance);
            _cameraDecoration.transform.localRotation = Quaternion.identity;
            UpdateCameraDecorationScale();
        }

        private void UpdateCameraDecorationScale()
        {
            if (_cameraDecoration == null || _camera == null)
            {
                return;
            }
            // Exact formula from Sekai.CameraDecoration.LateUpdate (TypeDefIndex: 5050 in libil2cpp.so):
            // scale = tan(verticalFov * 0.5 * Deg2Rad) * Distance (0.15f)
            float scale = Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * CameraDecorationDistance;
            _cameraDecoration.transform.localScale = new Vector3(scale, scale, scale);
        }

        public void UnloadStage()
        {
            if (_cameraDecoration != null)
            {
                _cameraDecoration.transform.SetParent(null, false);
                _cameraDecoration = null;
            }
            _stageDecorations.Clear();
            foreach (GameObject acc in _stageAccessories)
            {
                if (acc != null)
                {
                    Destroy(acc);
                }
            }
            _stageAccessories.Clear();

            for (int i = 0; i < _effectClips.Count; i++)
            {
                if (_effectClips[i].Instance != null)
                {
                    Destroy(_effectClips[i].Instance);
                }
            }
            _effectClips.Clear();
            if (_effectsRoot != null)
            {
                Destroy(_effectsRoot);
                _effectsRoot = null;
            }

            if (_stageGraph.IsValid())
            {
                _stageGraph.Destroy();
            }
            _stageBindings.Clear();

            if (_lightGraph.IsValid())
            {
                _lightGraph.Destroy();
            }
            _lightPlayables.Clear();
            foreach (GameObject rig in _lightRigs)
            {
                if (rig != null)
                {
                    Destroy(rig);
                }
            }
            _lightRigs.Clear();
            if (_lightRig != null)
            {
                Destroy(_lightRig);
                _lightRig = null;
            }
            if (_stageRoot != null)
            {
                Destroy(_stageRoot);
                _stageRoot = null;
            }

            _stageClips = null;
            _stageClipReport = "none";
            _effectReport = "none";
            _ambientClip = null;
            _ambientLight = null;
            _dirLight = null;
            _globalSettings = null;
            _defaultCharAmbient = null;
            _defaultCharRim = null;
            _actorAmbients.Clear();
            _actorRims.Clear();
            _partsAmbientBySlot.Clear();
            _lightClips.Clear();
            _lightReport = "none";

            RenderSettings.fog = false;
            PjskMaterialRemap.ResetLightingGlobals();
        }

        /// <summary>
        /// Build a multi-output <see cref="PlayableGraph"/> from <c>live_pv/timeline/{id}/stage</c>
        /// driving <c>Stage</c>, <c>StageDecoration0..N</c>, and <c>CameraDecoration</c> so transform,
        /// GameObject <c>m_IsActive</c>, and <c>MeshRenderer</c> illumination curves all evaluate natively.
        /// </summary>
        public bool PlayStageClips(int musicId)
        {
            _stageClips = null;
            _stageClipReport = "none";
            if (_stageGraph.IsValid())
            {
                _stageGraph.Destroy();
            }
            _stageBindings.Clear();

            if (_stageRoot == null && _stageDecorations.Count == 0 && _cameraDecoration == null)
            {
                _stageClipReport = "no stage";
                return false;
            }

            try
            {
                string bundleName = PjskPaths.Timeline(musicId, "stage");
                if (!_loader.Store.Exists(bundleName))
                {
                    _stageClipReport = $"missing '{bundleName}'";
                    return false;
                }
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                TimelineAsset timeline = bundle.LoadAllAssets<TimelineAsset>().FirstOrDefault();
                AnimationClip[] clips = bundle.LoadAllAssets<AnimationClip>();
                _stageClips = clips;

                if (timeline != null && BuildStageTimelineGraph(timeline))
                {
                    _stageClipReport = $"{_stageBindings.Count} targets ({clips.Length} clips)";
                    return true;
                }

                if (clips.Length == 0 || _stageRoot == null)
                {
                    _stageClipReport = $"no clips in '{bundleName}'";
                    return false;
                }

                BuildFallbackStageGraph(clips);
                _stageClipReport = $"{clips.Length} fallback clips";
                return true;
            }
            catch (Exception e)
            {
                _stageClipReport = e.Message;
                Debug.LogWarning($"[ProSek] stage clips unavailable: {e.Message}");
                return false;
            }
        }

        private GameObject ResolveStageTrackTarget(string trackName)
        {
            if (string.IsNullOrEmpty(trackName))
            {
                return _stageRoot;
            }
            if (string.Equals(trackName, "Stage", StringComparison.OrdinalIgnoreCase))
            {
                return _stageRoot;
            }
            if (string.Equals(trackName, "CameraDecoration", StringComparison.OrdinalIgnoreCase))
            {
                return _cameraDecoration;
            }
            if (trackName.StartsWith("StageDecoration", StringComparison.OrdinalIgnoreCase))
            {
                string rest = trackName.Substring("StageDecoration".Length).Trim();
                int idx = 0;
                if (rest.Length > 0 && !int.TryParse(rest, out idx))
                {
                    idx = 0;
                }
                if (idx >= 0 && idx < _stageDecorations.Count)
                {
                    return _stageDecorations[idx];
                }
            }
            return null;
        }

        private bool BuildStageTimelineGraph(TimelineAsset timeline)
        {
            var tracksByTarget = new Dictionary<GameObject, List<List<TimedAnimClip>>>();
            var targetOrder = new List<GameObject>();

            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (!(track is AnimationTrack at) || at.mutedInHierarchy)
                {
                    continue;
                }
                GameObject target = ResolveStageTrackTarget(at.name);
                if (target == null)
                {
                    continue;
                }

                var clipList = new List<TimedAnimClip>();
                foreach (TimelineClip tc in at.GetClips())
                {
                    if (tc.animationClip == null) continue;
                    clipList.Add(new TimedAnimClip
                    {
                        Start = tc.start,
                        End = tc.end,
                        ClipIn = tc.clipIn,
                        TimeScale = tc.timeScale > 1e-4 ? tc.timeScale : 1.0,
                        Clip = tc.animationClip,
                    });
                }
                if (clipList.Count == 0 && at.infiniteClip != null)
                {
                    clipList.Add(new TimedAnimClip
                    {
                        Start = 0.0,
                        End = Math.Max(300.0, at.infiniteClip.length),
                        ClipIn = 0.0,
                        TimeScale = 1.0,
                        Clip = at.infiniteClip,
                    });
                }
                if (clipList.Count == 0)
                {
                    continue;
                }

                if (!tracksByTarget.TryGetValue(target, out List<List<TimedAnimClip>> layers))
                {
                    layers = new List<List<TimedAnimClip>>();
                    tracksByTarget[target] = layers;
                    targetOrder.Add(target);
                }
                layers.Add(clipList);
            }

            if (targetOrder.Count == 0)
            {
                return false;
            }

            _stageGraph = PlayableGraph.Create("ProSekStageTimeline");
            _stageGraph.SetTimeUpdateMode(DirectorUpdateMode.Manual);

            for (int ti = 0; ti < targetOrder.Count; ti++)
            {
                GameObject target = targetOrder[ti];
                // Activate any inactive sub-stage roots (e.g. `stage_23` inside `StageDecoration0`
                // and `Root/stage_23` inside `CameraDecoration`) BEFORE creating/binding Animator
                // so Unity binds every descendant Transform, MeshRenderer, and m_IsActive curve!
                foreach (Transform tr in target.GetComponentsInChildren<Transform>(true))
                {
                    if (tr != target.transform && !tr.gameObject.activeSelf &&
                        tr.name.StartsWith("stage_", StringComparison.OrdinalIgnoreCase))
                    {
                        tr.gameObject.SetActive(true);
                    }
                }

                List<List<TimedAnimClip>> layers = tracksByTarget[target];
                Animator animator = target.GetComponent<Animator>() ?? target.AddComponent<Animator>();
                animator.applyRootMotion = false;
                animator.keepAnimatorStateOnDisable = true;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                var binding = new StageTargetBinding
                {
                    Target = target,
                    Animator = animator,
                    LayerMixer = AnimationLayerMixerPlayable.Create(_stageGraph, layers.Count),
                };

                for (int li = 0; li < layers.Count; li++)
                {
                    List<TimedAnimClip> clipList = layers[li];
                    AnimationMixerPlayable clipMixer = AnimationMixerPlayable.Create(_stageGraph, clipList.Count);
                    for (int ci = 0; ci < clipList.Count; ci++)
                    {
                        TimedAnimClip tac = clipList[ci];
                        AnimationClipPlayable cp = AnimationClipPlayable.Create(_stageGraph, tac.Clip);
                        cp.SetApplyFootIK(false);
                        cp.SetApplyPlayableIK(false);
                        tac.Playable = cp;
                        _stageGraph.Connect(cp, 0, clipMixer, ci);
                        clipMixer.SetInputWeight(ci, ci == 0 ? 1f : 0f);
                    }
                    _stageGraph.Connect(clipMixer, 0, binding.LayerMixer, li);
                    binding.LayerMixer.SetInputWeight(li, 1f);
                    binding.TrackLayers.Add(clipList);
                    binding.ClipMixers.Add(clipMixer);
                }

                AnimationPlayableOutput output = AnimationPlayableOutput.Create(_stageGraph, target.name, animator);
                output.SetSourcePlayable(binding.LayerMixer);
                _stageBindings.Add(binding);
            }

            _stageGraph.Play();
            Debug.Log($"[ProSek] stage timeline graph: {_stageBindings.Count} target(s) [{string.Join(", ", _stageBindings.Select(b => $"{b.Target.name}({b.TrackLayers.Count})"))}]");
            return true;
        }

        private void BuildFallbackStageGraph(AnimationClip[] clips)
        {
            if (_stageRoot == null || clips == null || clips.Length == 0)
            {
                return;
            }
            _stageGraph = PlayableGraph.Create("ProSekStageFallback");
            _stageGraph.SetTimeUpdateMode(DirectorUpdateMode.Manual);

            Animator animator = _stageRoot.GetComponent<Animator>() ?? _stageRoot.AddComponent<Animator>();
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            var binding = new StageTargetBinding
            {
                Target = _stageRoot,
                Animator = animator,
                LayerMixer = AnimationLayerMixerPlayable.Create(_stageGraph, clips.Length),
            };
            for (int i = 0; i < clips.Length; i++)
            {
                var tac = new TimedAnimClip
                {
                    Start = 0.0,
                    End = Math.Max(300.0, clips[i].length),
                    ClipIn = 0.0,
                    TimeScale = 1.0,
                    Clip = clips[i],
                };
                AnimationMixerPlayable clipMixer = AnimationMixerPlayable.Create(_stageGraph, 1);
                AnimationClipPlayable cp = AnimationClipPlayable.Create(_stageGraph, tac.Clip);
                cp.SetApplyFootIK(false);
                cp.SetApplyPlayableIK(false);
                tac.Playable = cp;
                _stageGraph.Connect(cp, 0, clipMixer, 0);
                clipMixer.SetInputWeight(0, 1f);
                _stageGraph.Connect(clipMixer, 0, binding.LayerMixer, i);
                binding.LayerMixer.SetInputWeight(i, 1f);
                binding.TrackLayers.Add(new List<TimedAnimClip> { tac });
                binding.ClipMixers.Add(clipMixer);
            }
            AnimationPlayableOutput.Create(_stageGraph, _stageRoot.name, animator).SetSourcePlayable(binding.LayerMixer);
            _stageBindings.Add(binding);
            _stageGraph.Play();
        }

        private void SampleStage(float time)
        {
            if (!_stageGraph.IsValid() || _stageBindings.Count == 0)
            {
                return;
            }

            for (int bi = 0; bi < _stageBindings.Count; bi++)
            {
                StageTargetBinding binding = _stageBindings[bi];
                if (binding.Target == null) continue;

                for (int li = 0; li < binding.TrackLayers.Count; li++)
                {
                    List<TimedAnimClip> clips = binding.TrackLayers[li];
                    AnimationMixerPlayable clipMixer = binding.ClipMixers[li];
                    int activeIdx = -1;
                    for (int ci = 0; ci < clips.Count; ci++)
                    {
                        if (time >= clips[ci].Start && time <= clips[ci].End)
                        {
                            activeIdx = ci;
                            break;
                        }
                    }

                    if (activeIdx < 0)
                    {
                        binding.LayerMixer.SetInputWeight(li, 0f);
                        continue;
                    }

                    binding.LayerMixer.SetInputWeight(li, 1f);
                    for (int ci = 0; ci < clips.Count; ci++)
                    {
                        if (ci == activeIdx)
                        {
                            TimedAnimClip tac = clips[ci];
                            double clipTime = (time - tac.Start) * tac.TimeScale + tac.ClipIn;
                            if (tac.Clip != null && tac.Clip.length > 0f)
                            {
                                clipTime = Math.Max(0.0, Math.Min(clipTime, tac.Clip.length));
                            }
                            clipMixer.SetInputWeight(ci, 1f);
                            tac.Playable.SetTime(clipTime);
                        }
                        else
                        {
                            clipMixer.SetInputWeight(ci, 0f);
                        }
                    }
                }
            }

            _stageGraph.Evaluate(0f);

            // Also run SampleAnimation for active clips so `<ROOT>` localPosition curves
            // (e.g. `animation_0630_08`) and deep `m_IsActive` toggles always apply reliably.
            for (int bi = 0; bi < _stageBindings.Count; bi++)
            {
                StageTargetBinding binding = _stageBindings[bi];
                if (binding.Target == null) continue;
                for (int li = 0; li < binding.TrackLayers.Count; li++)
                {
                    List<TimedAnimClip> clips = binding.TrackLayers[li];
                    for (int ci = 0; ci < clips.Count; ci++)
                    {
                        TimedAnimClip tac = clips[ci];
                        if (tac.Clip != null && time >= tac.Start && time <= tac.End)
                        {
                            double clipTime = (time - tac.Start) * tac.TimeScale + tac.ClipIn;
                            if (tac.Clip.length > 0f)
                            {
                                clipTime = Math.Max(0.0, Math.Min(clipTime, tac.Clip.length));
                            }
                            tac.Clip.SampleAnimation(binding.Target, (float)clipTime);
                            break;
                        }
                    }
                }
            }

            // Re-lock CameraDecoration to camera lens (z = 0.15m) and FOV frustum scale
            AttachCameraDecorationToCamera();
        }

        // -------------------------------------------------------------- effects

        public bool LoadEffectTimeline(int musicId)
        {
            _effectClips.Clear();
            _effectReport = "none";
            try
            {
                string bundleName = PjskPaths.Timeline(musicId, "effect");
                if (!_loader.Store.Exists(bundleName))
                {
                    return false;
                }
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                TimelineAsset timeline = bundle.LoadAllAssets<TimelineAsset>().FirstOrDefault();
                if (timeline == null)
                {
                    _effectReport = $"no TimelineAsset in '{bundleName}'";
                    return false;
                }

                int tracks = 0;
                foreach (TrackAsset track in timeline.GetOutputTracks())
                {
                    if (track == null || track.mutedInHierarchy) continue;
                    tracks++;
                    foreach (TimelineClip clip in track.GetClips())
                    {
                        if (clip.asset is LiveEffectClip asset &&
                            asset.template != null &&
                            asset.template.prefab != null)
                        {
                            _effectClips.Add(new EffectClip
                            {
                                TrackName = track.name ?? string.Empty,
                                Asset = asset,
                                Start = clip.start,
                                End = clip.end,
                                ClipIn = clip.clipIn,
                                TimeScale = clip.timeScale > 1e-4 ? clip.timeScale : 1.0,
                            });
                        }
                    }
                }

                _effectReport = $"{_effectClips.Count} effect clips on {tracks} tracks";
                return _effectClips.Count > 0;
            }
            catch (Exception e)
            {
                _effectReport = e.Message;
                Debug.LogWarning($"[ProSek] effect timeline unavailable: {e.Message}");
                return false;
            }
        }

        private void SampleEffects(float time)
        {
            if (_effectClips.Count == 0)
            {
                return;
            }
            for (int i = 0; i < _effectClips.Count; i++)
            {
                EffectClip clip = _effectClips[i];
                bool active = time >= clip.Start && time < clip.End;
                if (active)
                {
                    if (clip.Instance == null)
                    {
                        clip.Instance = SpawnEffect(clip.TrackName, clip.Asset);
                        if (clip.Instance == null)
                        {
                            continue;
                        }
                    }
                    else if (!clip.Instance.activeSelf)
                    {
                        clip.Instance.SetActive(true);
                        foreach (ParticleSystem ps in clip.Instance.GetComponentsInChildren<ParticleSystem>(true))
                        {
                            ps.Play(true);
                        }
                    }

                    if (clip.Instance != null && clip.Asset?.template?.clip != null)
                    {
                        float localT = (float)((time - clip.Start) * clip.TimeScale + clip.ClipIn);
                        float len = clip.Asset.template.clip.length;
                        if (len > 0f) localT = Mathf.Clamp(localT, 0f, len);
                        clip.Asset.template.clip.SampleAnimation(clip.Instance, localT);
                    }

                    if (!IsPlaying && clip.Instance != null)
                    {
                        float elapsed = Mathf.Max(0f, time - (float)clip.Start);
                        foreach (ParticleSystem ps in clip.Instance.GetComponentsInChildren<ParticleSystem>(true))
                        {
                            if (ps.transform.parent == null || ps.transform.parent.GetComponentInParent<ParticleSystem>() == null)
                            {
                                ps.Simulate(elapsed, true, true);
                            }
                        }
                    }
                }
                else if (clip.Instance != null && clip.Instance.activeSelf)
                {
                    clip.Instance.SetActive(false);
                }
            }
        }

        private CharacterPlayer FindCharacterPlayer()
        {
            for (int i = 0; i < _sinks.Count; i++)
            {
                if (_sinks[i] is CharacterPlayer cp)
                {
                    return cp;
                }
            }
            return null;
        }

        private static bool TryParseEffectActorTrack(string trackName, out bool isInsert, out int slotIndex)
        {
            isInsert = false;
            slotIndex = -1;
            if (string.IsNullOrEmpty(trackName) || !trackName.StartsWith("Character", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            int pos = "Character".Length;
            int numStart = pos;
            while (pos < trackName.Length && char.IsDigit(trackName[pos]))
            {
                pos++;
            }
            if (pos == numStart || !int.TryParse(trackName.Substring(numStart, pos - numStart), out slotIndex))
            {
                return false;
            }
            string rest = trackName.Substring(pos).Trim();
            isInsert = rest.IndexOf("insert", StringComparison.OrdinalIgnoreCase) >= 0;
            return true;
        }

        private Transform FindEffectParent(string trackName, string parentNodeName, out bool deferUntilActorReady)
        {
            deferUntilActorReady = false;
            if (TryParseEffectActorTrack(trackName, out bool isInsert, out int slotIndex))
            {
                CharacterPlayer cp = FindCharacterPlayer();
                GameObject actorRoot = cp != null ? cp.GetActorRoot(isInsert, slotIndex) : null;
                if (actorRoot == null)
                {
                    deferUntilActorReady = true;
                    return null;
                }
                if (!string.IsNullOrEmpty(parentNodeName))
                {
                    Transform socket = FindDeep(actorRoot.transform, parentNodeName);
                    if (socket != null) return socket;
                }
                return actorRoot.transform;
            }

            if (!string.IsNullOrEmpty(parentNodeName))
            {
                if (_stageRoot != null)
                {
                    Transform found = FindDeep(_stageRoot.transform, parentNodeName);
                    if (found != null) return found;
                }
                for (int i = 0; i < _stageDecorations.Count; i++)
                {
                    if (_stageDecorations[i] == null) continue;
                    Transform found = FindDeep(_stageDecorations[i].transform, parentNodeName);
                    if (found != null) return found;
                }
            }

            if (_effectsRoot == null)
            {
                _effectsRoot = new GameObject("LiveEffectsRoot");
            }
            return _effectsRoot.transform;
        }

        private GameObject SpawnEffect(string trackName, LiveEffectClip asset)
        {
            Transform parent = FindEffectParent(trackName, asset.template.parentNodeName, out bool defer);
            if (defer || parent == null)
            {
                return null;
            }
            GameObject instance = Instantiate(asset.template.prefab, parent, false);
            instance.name = asset.template.prefab.name + "_fx";
            if (RemapShaders)
            {
                PjskMaterialRemap.Apply(instance);
            }

            instance.SetActive(true);
            if (asset.template.clip != null)
            {
                Animator fxAnim = instance.GetComponent<Animator>() ?? instance.AddComponent<Animator>();
                fxAnim.applyRootMotion = false;
                fxAnim.keepAnimatorStateOnDisable = true;
                fxAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }
            foreach (ParticleSystem ps in instance.GetComponentsInChildren<ParticleSystem>(true))
            {
                ps.Play(true);
            }
            return instance;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return t;
                }
            }
            return null;
        }

        // ---------------------------------------------------------------- light

        public bool LoadLightTimeline(int musicId)
        {
            _ambientClip = null;
            _lightReport = "none";
            _lightClips.Clear();
            _actorAmbients.Clear();
            _actorRims.Clear();
            _partsAmbientBySlot.Clear();

            try
            {
                string bundleName = PjskPaths.Timeline(musicId, "light");
                if (!_loader.Store.Exists(bundleName))
                {
                    return false;
                }
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                TimelineAsset timeline = bundle.LoadAllAssets<TimelineAsset>().FirstOrDefault();

                if (_lightRig == null)
                {
                    _lightRig = new GameObject("LightTimelineRig");
                }

                if (timeline != null && BuildLightGraphFromTimeline(timeline))
                {
                    _lightReport = $"{_lightPlayables.Count} tracks, {_partsAmbientBySlot.Count} parts tracks";
                    return true;
                }

                foreach (AnimationClip clip in bundle.LoadAllAssets<AnimationClip>())
                {
                    _lightClips.Add(clip);
                    if (clip.name.StartsWith("ambient", StringComparison.OrdinalIgnoreCase))
                    {
                        _ambientClip = clip;
                    }
                }
                if (_lightClips.Count == 0)
                {
                    return false;
                }

                BuildFallbackLightGraph();
                _lightReport = string.Join(",", _lightClips.ConvertAll(c => c.name).ToArray());
                return true;
            }
            catch (Exception e)
            {
                _lightReport = e.Message;
                Debug.LogWarning($"[ProSek] light timeline unavailable: {e.Message}");
                return false;
            }
        }

        private static bool TryParseLightActorTrack(string trackName, string kindToken, out bool isInsert, out int slotIndex)
        {
            isInsert = false;
            slotIndex = -1;
            if (string.IsNullOrEmpty(trackName) || !trackName.StartsWith("Character", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            int pos = "Character".Length;
            int numStart = pos;
            while (pos < trackName.Length && char.IsDigit(trackName[pos]))
            {
                pos++;
            }
            if (pos == numStart || !int.TryParse(trackName.Substring(numStart, pos - numStart), out slotIndex))
            {
                return false;
            }
            string rest = trackName.Substring(pos);
            if (rest.IndexOf(kindToken, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }
            isInsert = rest.IndexOf("insert", StringComparison.OrdinalIgnoreCase) >= 0;
            return true;
        }

        private bool BuildLightGraphFromTimeline(TimelineAsset timeline)
        {
            if (_lightGraph.IsValid())
            {
                _lightGraph.Destroy();
            }
            foreach (GameObject rig in _lightRigs)
            {
                if (rig != null) Destroy(rig);
            }
            _lightRigs.Clear();
            _lightPlayables.Clear();
            _lightClips.Clear();
            _ambientLight = null;
            _dirLight = null;
            _globalSettings = null;
            _defaultCharAmbient = null;
            _defaultCharRim = null;
            _actorAmbients.Clear();
            _actorRims.Clear();
            _partsAmbientBySlot.Clear();

            _lightGraph = PlayableGraph.Create("ProSekLightTimeline");
            _lightGraph.SetTimeUpdateMode(DirectorUpdateMode.Manual);

            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track == null || track.mutedInHierarchy) continue;

                if (track is Sekai.Core.Live.CharacterPartsAmbientLightTrack cpat)
                {
                    if (!TryParseLightActorTrack(cpat.name, "PartsAmbientLight", out _, out int pSlot))
                    {
                        pSlot = 0;
                    }
                    if (!_partsAmbientBySlot.TryGetValue(pSlot, out List<TimedPartsAmbientClip> list))
                    {
                        list = new List<TimedPartsAmbientClip>();
                        _partsAmbientBySlot[pSlot] = list;
                    }
                    foreach (TimelineClip tc in cpat.GetClips())
                    {
                        if (tc.asset is Sekai.Core.Live.CharacterPartsAmbientLightClip asset)
                        {
                            list.Add(new TimedPartsAmbientClip
                            {
                                Start = tc.start,
                                End = tc.end,
                                EaseIn = tc.easeInDuration,
                                EaseOut = tc.easeOutDuration,
                                Asset = asset,
                            });
                        }
                    }
                    continue;
                }

                if (!(track is AnimationTrack at))
                {
                    continue;
                }
                AnimationClip clip = at.GetClips().Select(c => c.animationClip).FirstOrDefault(c => c != null) ?? at.infiniteClip;
                if (clip == null)
                {
                    continue;
                }

                GameObject rig = new GameObject("Light_" + at.name);
                rig.transform.SetParent(_lightRig.transform, false);
                Animator animator = rig.AddComponent<Animator>();
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                Sekai.SekaiAmbientLight ambient = rig.AddComponent<Sekai.SekaiAmbientLight>();
                Sekai.SekaiDirectionalLight dir = rig.AddComponent<Sekai.SekaiDirectionalLight>();
                Sekai.Core.SekaiGlobalSettings gs = rig.AddComponent<Sekai.Core.SekaiGlobalSettings>();
                Sekai.Core.SekaiCharacterAmbientLight charAmb = rig.AddComponent<Sekai.Core.SekaiCharacterAmbientLight>();
                Sekai.Core.SekaiCharacterRimLight charRim = rig.AddComponent<Sekai.Core.SekaiCharacterRimLight>();

                AnimationClipPlayable playable = AnimationClipPlayable.Create(_lightGraph, clip);
                playable.SetApplyFootIK(false);
                AnimationPlayableOutput.Create(_lightGraph, at.name, animator).SetSourcePlayable(playable);

                _lightPlayables.Add(playable);
                _lightClips.Add(clip);
                _lightRigs.Add(rig);

                string tname = at.name ?? string.Empty;
                if (string.Equals(tname, "AmbientLight", StringComparison.OrdinalIgnoreCase) ||
                    clip.name.StartsWith("ambient", StringComparison.OrdinalIgnoreCase))
                {
                    _ambientLight = ambient;
                    _ambientClip = clip;
                }
                else if (string.Equals(tname, "DirectionalLight", StringComparison.OrdinalIgnoreCase) ||
                         clip.name.StartsWith("directional", StringComparison.OrdinalIgnoreCase))
                {
                    _dirLight = dir;
                }
                else if (string.Equals(tname, "GlobalSettings", StringComparison.OrdinalIgnoreCase) ||
                         clip.name.StartsWith("GlobalSettings", StringComparison.OrdinalIgnoreCase))
                {
                    _globalSettings = gs;
                }
                else if (TryParseLightActorTrack(tname, "AmbientLight", out bool ambIns, out int ambSlot))
                {
                    _actorAmbients[(ambIns, ambSlot)] = charAmb;
                    if (_defaultCharAmbient == null && !ambIns) _defaultCharAmbient = charAmb;
                }
                else if (TryParseLightActorTrack(tname, "RimLight", out bool rimIns, out int rimSlot))
                {
                    _actorRims[(rimIns, rimSlot)] = charRim;
                    if (_defaultCharRim == null && !rimIns) _defaultCharRim = charRim;
                }
            }

            if (_lightPlayables.Count == 0 && _partsAmbientBySlot.Count == 0)
            {
                _lightGraph.Destroy();
                return false;
            }

            _lightGraph.Play();
            return true;
        }

        private void BuildFallbackLightGraph()
        {
            if (_lightGraph.IsValid())
            {
                _lightGraph.Destroy();
            }
            foreach (GameObject rig in _lightRigs)
            {
                if (rig != null) Destroy(rig);
            }
            _lightRigs.Clear();
            _lightPlayables.Clear();
            _ambientLight = null;
            _dirLight = null;
            _globalSettings = null;
            _defaultCharAmbient = null;
            _defaultCharRim = null;

            _lightGraph = PlayableGraph.Create("ProSekLightFallback");
            _lightGraph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            for (int i = 0; i < _lightClips.Count; i++)
            {
                AnimationClip clip = _lightClips[i];
                GameObject rig = new GameObject("Light_" + clip.name);
                rig.transform.SetParent(_lightRig.transform, false);
                Animator animator = rig.AddComponent<Animator>();
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                Sekai.SekaiAmbientLight ambient = rig.AddComponent<Sekai.SekaiAmbientLight>();
                Sekai.SekaiDirectionalLight dir = rig.AddComponent<Sekai.SekaiDirectionalLight>();
                Sekai.Core.SekaiGlobalSettings gs = rig.AddComponent<Sekai.Core.SekaiGlobalSettings>();
                Sekai.Core.SekaiCharacterAmbientLight charAmb = rig.AddComponent<Sekai.Core.SekaiCharacterAmbientLight>();
                Sekai.Core.SekaiCharacterRimLight charRim = rig.AddComponent<Sekai.Core.SekaiCharacterRimLight>();

                AnimationClipPlayable playable = AnimationClipPlayable.Create(_lightGraph, clip);
                playable.SetApplyFootIK(false);
                AnimationPlayableOutput.Create(_lightGraph, clip.name, animator).SetSourcePlayable(playable);

                _lightPlayables.Add(playable);
                _lightRigs.Add(rig);
                if (clip == _ambientClip) _ambientLight = ambient;
                else if (_dirLight == null && clip.name.StartsWith("directional", StringComparison.OrdinalIgnoreCase)) _dirLight = dir;
                else if (_globalSettings == null && clip.name.StartsWith("GlobalSettings", StringComparison.OrdinalIgnoreCase)) _globalSettings = gs;
                else if (_defaultCharAmbient == null && clip.name.StartsWith("character_ambient", StringComparison.OrdinalIgnoreCase)) _defaultCharAmbient = charAmb;
                else if (_defaultCharRim == null && (clip.name.StartsWith("character_rim", StringComparison.OrdinalIgnoreCase) || clip.name.StartsWith("rim", StringComparison.OrdinalIgnoreCase))) _defaultCharRim = charRim;
            }
            _lightGraph.Play();
        }

        private void ApplyLightTime(float time)
        {
            if (!_lightGraph.IsValid())
            {
                return;
            }
            for (int i = 0; i < _lightPlayables.Count; i++)
            {
                float length = _lightClips[i].length;
                _lightPlayables[i].SetTime(length > 0f ? Mathf.Clamp(time, 0f, length) : 0f);
            }
            _lightGraph.Evaluate(0f);
        }

        private Color EvaluatePartsAmbientTint(int slot, float time)
        {
            // Default (1, 1, 1, 1) -> lerp(screen, col * 1, 1) = exact identity in ProSekCharacterToon.
            if (!_partsAmbientBySlot.TryGetValue(slot, out List<TimedPartsAmbientClip> list))
            {
                return Color.white;
            }
            Color activeCol = new Color(0.5f, 0.5f, 0.5f, 0f);
            float bestW = 0f;
            for (int i = 0; i < list.Count; i++)
            {
                TimedPartsAmbientClip c = list[i];
                float w = c.Weight(time);
                if (w <= 0.001f || c.Asset?.color == null) continue;
                if (w >= bestW)
                {
                    Color col = c.Asset.color.Evaluate(c.NormalizedTime(time));
                    float mode = Mathf.Clamp01(c.Asset.blendMode);
                    // Blend from neutral (0.5 for mode 0, 1.0 for mode 1) by clip weight w
                    Color neutral = mode > 0.5f ? Color.white : new Color(0.5f, 0.5f, 0.5f, 1f);
                    Color blended = Color.Lerp(neutral, col, w);
                    activeCol = new Color(blended.r, blended.g, blended.b, mode);
                    bestW = w;
                }
            }
            return bestW > 0.001f ? activeCol : Color.white;
        }

        private static Color ComputeCharacterAmbient(Sekai.Core.SekaiCharacterAmbientLight src)
        {
            if (src == null) return new Color(0.5f, 0.5f, 0.5f, 1f);
            Color c = src.ambientColor;
            float ci = Mathf.Clamp(src.intensity, 0f, 1.5f);
            return new Color(c.r, c.g, c.b, ci);
        }

        private static Color ComputeCharacterRim(Sekai.Core.SekaiCharacterRimLight src)
        {
            if (src == null) return new Color(0.5f, 0.5f, 0.5f, 0.35f);
            Color rim = src.rimColor;
            // In SekaiCharacterRimLight, emission is ~1..8 while rimColor.a is 0.5..1.0.
            float alpha = Mathf.Clamp(rim.a * Mathf.Clamp(src.emission * 0.15f, 0.15f, 1.1f), 0f, 1.0f);
            return new Color(rim.r, rim.g, rim.b, alpha);
        }

        private void SampleLights(float time)
        {
            if (_lightRig == null || (_lightPlayables.Count == 0 && _partsAmbientBySlot.Count == 0))
            {
                return;
            }
            ApplyLightTime(time);

            // 1. SekaiGlobalSettings linear distance fog
            if (_globalSettings != null)
            {
                bool enableFog = _globalSettings.intensity > 0.01f && _globalSettings.fogEnd > _globalSettings.fogStart + 0.1f;
                RenderSettings.fog = enableFog;
                if (enableFog)
                {
                    RenderSettings.fogMode = FogMode.Linear;
                    Color fc = _globalSettings.fogColor;
                    fc.a = 1f;
                    RenderSettings.fogColor = fc;
                    RenderSettings.fogStartDistance = Mathf.Max(0f, _globalSettings.fogStart);
                    RenderSettings.fogEndDistance = Mathf.Max(RenderSettings.fogStartDistance + 0.5f, _globalSettings.fogEnd);
                    if (_camera != null)
                    {
                        _camera.backgroundColor = Color.Lerp(new Color(0.03f, 0.03f, 0.05f, 1f), fc, Mathf.Clamp01(_globalSettings.intensity));
                    }
                }
            }

            // 2. Stage AmbientLight (raw _SekaiAmbientColor + _SekaiLightIntensity + _SekaiGlowLightIntensity)
            if (_ambientLight != null)
            {
                Color colour = _ambientLight.ambientColor;
                float intensity = Mathf.Clamp(_ambientLight.intensity, 0f, 1.5f);
                float glow = _ambientLight.glowIntensity > 0.001f ? Mathf.Clamp(_ambientLight.glowIntensity, 0f, 1.5f) : 1f;
                PjskMaterialRemap.SetStageAmbient(colour, intensity, glow);

                if (_lightLogAt < 0f || Mathf.Abs(time - _lightLogAt) > 15f)
                {
                    _lightLogAt = time;
                    Debug.Log($"[ProSek] light t={time:F1} ambient {colour.r:F2},{colour.g:F2},{colour.b:F2} i={intensity:F2} glow={glow:F2}");
                }
            }

            // 3. Global fallback character ambient / rim / shadow
            if (_defaultCharAmbient != null)
            {
                PjskMaterialRemap.CharAmbientColor = ComputeCharacterAmbient(_defaultCharAmbient);
            }
            else
            {
                PjskMaterialRemap.CharAmbientColor = new Color(0.5f, 0.5f, 0.5f, 1f);
            }

            if (_defaultCharRim != null)
            {
                PjskMaterialRemap.CharRimColor = ComputeCharacterRim(_defaultCharRim);
            }

            if (_dirLight != null)
            {
                Color sh = _dirLight.shadowColor;
                if (sh.maxColorComponent > 0.03f)
                {
                    sh.a = 1f;
                    PjskMaterialRemap.CharShadowTint = sh;
                }
            }

            // 4. Push per-actor lighting (main & insert slots) to CharacterPlayer via MaterialPropertyBlock
            CharacterPlayer charPlayer = null;
            for (int i = 0; i < _sinks.Count; i++)
            {
                if (_sinks[i] is CharacterPlayer cp)
                {
                    charPlayer = cp;
                    break;
                }
            }
            if (charPlayer != null && (_actorAmbients.Count > 0 || _actorRims.Count > 0 || _partsAmbientBySlot.Count > 0))
            {
                var keys = new HashSet<(bool isInsert, int slot)>(_actorAmbients.Keys);
                foreach (var k in _actorRims.Keys) keys.Add(k);
                foreach (int pSlot in _partsAmbientBySlot.Keys) keys.Add((false, pSlot));

                foreach (var key in keys)
                {
                    _actorAmbients.TryGetValue(key, out Sekai.Core.SekaiCharacterAmbientLight ambComp);
                    _actorRims.TryGetValue(key, out Sekai.Core.SekaiCharacterRimLight rimComp);

                    Color actorAmb = ComputeCharacterAmbient(ambComp ?? _defaultCharAmbient);
                    Color partsAmb = !key.isInsert ? EvaluatePartsAmbientTint(key.slot, time) : Color.white;
                    Color actorRim = ComputeCharacterRim(rimComp ?? _defaultCharRim);
                    charPlayer.SetActorLighting(key.isInsert, key.slot, actorAmb, partsAmb, actorRim);
                }
            }
        }

        // --------------------------------------------------------------- camera

        public void BuildRig()
        {
            if (_cameraDecoration != null)
            {
                _cameraDecoration.transform.SetParent(null, false);
            }
            if (_graph.IsValid())
            {
                _graph.Destroy();
            }
            if (_rigRoot != null)
            {
                Destroy(_rigRoot);
            }
            _rigRoot = new GameObject("CameraRig");
            _rigAnimator = _rigRoot.AddComponent<Animator>();
            _rigAnimator.applyRootMotion = false;
            _rigAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            _rigLeaves.Clear();
            _camParam = null;
            foreach (string candidate in RigCandidates)
            {
                Transform current = _rigRoot.transform;
                foreach (string part in candidate.Split('/'))
                {
                    Transform child = current.Find(part);
                    if (child == null)
                    {
                        GameObject go = new GameObject(part);
                        go.transform.SetParent(current, false);
                        child = go.transform;
                    }
                    current = child;
                }
                _rigLeaves.Add(current);
                if (candidate.EndsWith("CamParam", StringComparison.Ordinal))
                {
                    _camParam = current;
                }
            }

            GameObject cameraGo = new GameObject("ProSekCamera");
            cameraGo.transform.SetParent(_rigRoot.transform, false);
            _camera = cameraGo.AddComponent<Camera>();
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 500f;
            cameraGo.tag = "MainCamera";
            _postProcess = cameraGo.AddComponent<PjskPostProcess>();

            AttachCameraDecorationToCamera();
        }

        public string DescribeView()
        {
            if (_camera == null)
            {
                return "no camera";
            }

            Transform t = _camera.transform;
            Vector3 p = t.position;
            Vector3 e = t.eulerAngles;
            string text = $"cam pos ({p.x:F2},{p.y:F2},{p.z:F2}) rot ({e.x:F1},{e.y:F1},{e.z:F1}) " +
                          $"fov {_camera.fieldOfView:F1} mask {_camera.cullingMask} " +
                          $"enabled {_camera.enabled} ortho {_camera.orthographic} " +
                          $"clip {_camera.nearClipPlane:F2}-{_camera.farClipPlane:F0}";

            var allRenderers = new List<Renderer>();
            if (_stageRoot != null) allRenderers.AddRange(_stageRoot.GetComponentsInChildren<Renderer>(true));
            for (int i = 0; i < _stageAccessories.Count; i++)
            {
                if (_stageAccessories[i] != null)
                {
                    allRenderers.AddRange(_stageAccessories[i].GetComponentsInChildren<Renderer>(true));
                }
            }

            if (allRenderers.Count > 0)
            {
                Bounds bounds = allRenderers[0].bounds;
                int enabled = 0;
                int active = 0;
                int shaderOk = 0;
                foreach (Renderer r in allRenderers)
                {
                    bounds.Encapsulate(r.bounds);
                    if (r.enabled) enabled++;
                    if (r.gameObject.activeInHierarchy) active++;
                    Material m = r.sharedMaterial;
                    if (m != null && m.shader != null && m.shader.isSupported &&
                        !string.Equals(m.shader.name, "Hidden/InternalErrorShader", StringComparison.Ordinal))
                    {
                        shaderOk++;
                    }
                }
                bool inFrustum = GeometryUtility.TestPlanesAABB(GeometryUtility.CalculateFrustumPlanes(_camera), bounds);
                text += $" | stage+deco {allRenderers.Count} renderers, enabled {enabled}, active {active}, " +
                        $"shaderOk {shaderOk}, inFrustum {inFrustum} | stage clips {_stageClipReport} | effects {_effectReport} | light {_lightReport}";
            }
            return text;
        }

        public bool PlayCamera(int musicId)
        {
            try
            {
                if (_rigRoot == null)
                {
                    BuildRig();
                }
                StopCamera();

                if (_camera != null)
                {
                    _camera.enabled = true;
                }

                string bundleName = PjskPaths.Timeline(musicId, "camera");
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                _cameraClip = bundle.LoadAllAssets<AnimationClip>()
                    .FirstOrDefault(c => c.name == $"main_camera_{musicId:0000}");
                if (_cameraClip == null)
                {
                    _cameraClip = bundle.LoadAllAssets<AnimationClip>()
                        .Where(c => c.name.StartsWith("main_camera", StringComparison.Ordinal))
                        .OrderByDescending(c => c.length)
                        .FirstOrDefault();
                }
                if (_cameraClip == null)
                {
                    throw new InvalidOperationException($"no main_camera clip in '{bundleName}'");
                }

                if (_postProcess != null)
                {
                    Texture2D[] flareTextures = null;
                    string flareBundleName = PjskPaths.MeshFlareParaTextures(musicId);
                    if (_loader != null && _loader.Store.Exists(flareBundleName))
                    {
                        try
                        {
                            AssetBundle flareBundle = _loader.LoadWithDependencies(flareBundleName);
                            Sekai.Core.MeshFlareParaTexData texData =
                                flareBundle.LoadAllAssets<Sekai.Core.MeshFlareParaTexData>().FirstOrDefault();
                            if (texData != null && texData._texture2Ds != null && texData._texture2Ds.Length > 0)
                            {
                                flareTextures = texData._texture2Ds;
                            }
                            else
                            {
                                flareTextures = flareBundle.LoadAllAssets<Texture2D>();
                            }
                        }
                        catch (Exception fe)
                        {
                            Debug.LogWarning($"[ProSek] flare textures '{flareBundleName}' load warning: {fe.Message}");
                        }
                    }
                    _postProcess.LoadFromTimeline(bundle.LoadAllAssets<TimelineAsset>().FirstOrDefault(), flareTextures);
                }

                _graph = PlayableGraph.Create("ProSekCamera");
                _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                _cameraPlayable = AnimationClipPlayable.Create(_graph, _cameraClip);
                _cameraPlayable.SetApplyFootIK(false);
                _cameraPlayable.SetApplyPlayableIK(false);
                AnimationPlayableOutput.Create(_graph, "rig", _rigAnimator).SetSourcePlayable(_cameraPlayable);
                _graph.Play();

                AttachCameraDecorationToCamera();
                IsLoaded = true;
                LastError = null;
                return true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                IsLoaded = false;
                Debug.LogError($"[ProSek] camera load failed: {e}");
                return false;
            }
        }

        public void StopCamera()
        {
            IsPlaying = false;
            if (_graph.IsValid())
            {
                _graph.Destroy();
            }
            _cameraClip = null;
            CameraTime = 0.0;
            IsLoaded = false;
            if (_camera != null)
            {
                _camera.enabled = false;
            }
            NotifyTransport();
        }

        public void SampleCamera(float time)
        {
            if (!_graph.IsValid() || !_cameraPlayable.IsValid() || _cameraClip == null)
            {
                return;
            }
            CameraTime = Mathf.Clamp(time, 0f, _cameraClip.length);
            _cameraPlayable.SetTime(CameraTime);
            _graph.Evaluate(0f);

            if (_camParam != null)
            {
                // Project Sekai main_camera_* rigs animate vertical FOV on CamParam.localPosition.z * 100f
                // (with localPosition.x = -0.001 constant and localPosition.y = 100 farClip), while legacy
                // rigs may animate localPosition.x * -100f. Support both cleanly without touching nearClipPlane.
                float zFov = Mathf.Abs(_camParam.localPosition.z * 100f);
                float xFov = Mathf.Abs(_camParam.localPosition.x * -100f);
                float rawFov = (zFov >= 4f && zFov <= 130f) ? zFov : ((xFov >= 4f && xFov <= 130f) ? xFov : 0f);
                if (rawFov >= 4f)
                {
                    _camera.fieldOfView = Mathf.Clamp(rawFov, 4f, 125f);
                }
                _camera.nearClipPlane = 0.05f;
            }

            AttachCameraDecorationToCamera();

            if (_postProcess != null)
            {
                _postProcess.Sample((float)CameraTime);
            }

            float t = (float)CameraTime;
            SampleStage(t);
            SampleEffects(t);
            for (int i = 0; i < _sinks.Count; i++)
            {
                _sinks[i].Sample(t);
            }
            SampleLights(t);
        }

        public void Play()
        {
            if (!IsLoaded)
            {
                return;
            }
            IsPlaying = true;
            NotifyTransport();
        }

        public void Pause()
        {
            IsPlaying = false;
            NotifyTransport();
        }

        public void TogglePlay()
        {
            if (IsPlaying) Pause();
            else Play();
        }

        public void Seek(float time)
        {
            SampleCamera(time);
            NotifyTransport();
        }

        private void NotifyTransport()
        {
            for (int i = 0; i < _sinks.Count; i++)
            {
                if (_sinks[i] is IPvTransportSink transport)
                {
                    transport.OnTransportChanged(IsPlaying, (float)CameraTime);
                }
            }
        }

        private void Update()
        {
            Tick(Time.deltaTime);
        }

        public void Tick(float deltaTime)
        {
            if (!IsPlaying || !IsLoaded || _cameraClip == null || !_graph.IsValid())
            {
                return;
            }
            double next = CameraTime + deltaTime;
            bool wrapped = false;
            if (next >= _cameraClip.length)
            {
                wrapped = true;
                if (Loop)
                {
                    next = _cameraClip.length > 0f ? next % _cameraClip.length : 0.0;
                }
                else
                {
                    next = _cameraClip.length;
                    IsPlaying = false;
                }
            }
            SampleCamera((float)next);
            if (wrapped)
            {
                NotifyTransport();
            }
        }

        // ----------------------------------------------------------- rig binding

        public List<string> DiscoverBindings()
        {
            var moved = new List<string>();
            if (_cameraClip == null || _rigLeaves.Count == 0)
            {
                return moved;
            }

            var atZero = new Dictionary<Transform, (Vector3, Quaternion)>();
            foreach (Transform t in _rigLeaves)
            {
                atZero[t] = (t.localPosition, t.localRotation);
            }

            SampleCamera(0f);
            var atStart = new Dictionary<Transform, (Vector3, Quaternion)>();
            foreach (Transform t in _rigLeaves)
            {
                atStart[t] = (t.localPosition, t.localRotation);
            }

            SampleCamera(_cameraClip.length * 0.5f);
            foreach (Transform t in _rigLeaves)
            {
                if (t.name == "CamParam") continue;
                (Vector3 p0, Quaternion r0) = atStart[t];
                if ((t.localPosition - p0).sqrMagnitude > 1e-8f || Quaternion.Angle(t.localRotation, r0) > 0.01f)
                {
                    moved.Add(PathOf(t) + $"  pos={t.localPosition} rot={t.localEulerAngles}");
                }
            }

            foreach (var kv in atZero)
            {
                kv.Key.localPosition = kv.Value.Item1;
                kv.Key.localRotation = kv.Value.Item2;
            }
            SampleCamera(0f);
            return moved;
        }

        private string PathOf(Transform t)
        {
            var parts = new List<string>();
            Transform cur = t;
            while (cur != null && cur != _rigRoot.transform)
            {
                parts.Insert(0, cur.name);
                cur = cur.parent;
            }
            return string.Join("/", parts);
        }

        public bool AttachCameraToBinding()
        {
            List<string> moved = DiscoverBindings();
            if (moved.Count == 0)
            {
                return false;
            }

            string path = moved[0].Split(new[] { "  pos=" }, StringSplitOptions.None)[0];
            Transform target = _rigRoot.transform.Find(path);
            if (target == null)
            {
                return false;
            }

            _camera.transform.SetParent(target, false);
            _camera.transform.localPosition = Vector3.zero;
            _camera.transform.localRotation = Quaternion.identity;
            AttachCameraDecorationToCamera();
            return true;
        }

        private void OnDestroy()
        {
            if (_graph.IsValid())
            {
                _graph.Destroy();
            }
            if (_lightGraph.IsValid())
            {
                _lightGraph.Destroy();
            }
            if (_stageGraph.IsValid())
            {
                _stageGraph.Destroy();
            }
            if (_effectsRoot != null)
            {
                Destroy(_effectsRoot);
                _effectsRoot = null;
            }
            RenderSettings.fog = false;
        }
    }
}
