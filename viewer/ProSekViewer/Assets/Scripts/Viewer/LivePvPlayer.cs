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
        public const float DefaultMvStartTime = 6.0f;
        private const float CameraDecorationDistance = 0.15f;
        private const int CameraPropLayer = 31;

        private sealed class EffectClip
        {
            public string TrackName;
            public LiveEffectClip Asset;
            public double Start;
            public double End;
            public double ClipIn;
            public double TimeScale;
            public GameObject Instance;
            public GameObject AnimTarget;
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
        public GameObject StageRoot => _stageRoot;
        public IReadOnlyList<GameObject> StageDecorations => _stageDecorations;

        private PjskBundleLoader _loader;
        private GameObject _stageRoot;
        private readonly List<GameObject> _stageDecorations = new List<GameObject>();
        private GameObject _cameraDecoration;
        private Renderer[] _cameraDecorationRenderers = Array.Empty<Renderer>();
        private int _propCameraFovType;
        private float _propCameraFixedFov = 60f;
        private int _saturationBlurType;
        private readonly List<GameObject> _stageAccessories = new List<GameObject>();

        private GameObject _rigRoot;
        private Animator _rigAnimator;
        private PlayableGraph _graph;
        private AnimationLayerMixerPlayable _cameraMixer;
        private AnimationClipPlayable _cameraPlayable;
        private AnimationClipPlayable _cameraAdjustPlayable;
        private AnimationClip _cameraClip;
        private AnimationClip _cameraAdjustClip;
        private Sekai.Core.CameraAdjustment _cameraAdjustment;
        private Camera _camera;
        private Camera _propCamera;
        private PjskPropCameraFade _propCameraFade;
        private Transform _camParam;
        private PjskPostProcess _postProcess;
        private PjskPlanarReflection _planarReflection;
        private PjskLiveMonitorUpdater _monitorUpdater;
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
        private Sekai.SekaiCharacterDirectionalLight _charDirLight;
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
                if (_planarReflection != null)
                {
                    _planarReflection.BindStage(_stageRoot);
                }
                EnsureMonitorUpdater().BindHierarchy(_stageRoot);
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

        /// <summary>
        /// Prefer the real <c>timeline.playable</c> asset over leftover <c>sample.playable</c> assets
        /// that ship in some MV bundles (e.g. <c>0100/camera</c>).
        /// </summary>
        internal static TimelineAsset LoadMainTimeline(AssetBundle bundle)
        {
            if (bundle == null) return null;
            string[] names = bundle.GetAllAssetNames();
            for (int i = 0; i < names.Length; i++)
            {
                if (names[i].EndsWith("/timeline.playable", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(names[i], "timeline.playable", StringComparison.OrdinalIgnoreCase))
                {
                    TimelineAsset exact = bundle.LoadAsset<TimelineAsset>(names[i]);
                    if (exact != null) return exact;
                }
            }
            TimelineAsset[] all = bundle.LoadAllAssets<TimelineAsset>();
            if (all == null || all.Length == 0) return null;
            TimelineAsset preferred = all.FirstOrDefault(t => t != null && string.Equals(t.name, "timeline", StringComparison.OrdinalIgnoreCase));
            if (preferred != null) return preferred;
            TimelineAsset nonSample = all.FirstOrDefault(t => t != null && t.name.IndexOf("sample", StringComparison.OrdinalIgnoreCase) < 0);
            return nonSample ?? all[0];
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
            _propCameraFovType = mvData != null ? mvData.cameraInfo.propCameraFovType : 0;
            _propCameraFixedFov = (mvData != null && mvData.cameraInfo.propCameraFixedFov >= 4f)
                ? mvData.cameraInfo.propCameraFixedFov
                : 60f;
            _saturationBlurType = mvData != null ? mvData.postEffectInfo.SaturationBlurType : 0;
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
                    EnsureMonitorUpdater().BindHierarchy(inst);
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
                            PjskMaterialRemap.Apply(inst, character: false, cameraProp: true);
                        }
                        PrepareStage(inst);
                        _cameraDecoration = inst;
                        _cameraDecorationRenderers = inst.GetComponentsInChildren<Renderer>(true);
                        SetLayerRecursive(inst, CameraPropLayer);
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

        private static void SetLayerRecursive(GameObject root, int layer)
        {
            if (root == null) return;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                t.gameObject.layer = layer;
            }
        }

        private void AttachCameraDecorationToCamera()
        {
            if (_camera == null)
            {
                return;
            }

            bool useMainCamPostFx = _postProcess != null && _postProcess.IsCameraDecorationPostEffectEnabled;
            bool dedicatedPropActive = _cameraDecoration != null && !useMainCamPostFx && _camera.enabled;

            if (_propCamera != null)
            {
                float propFov = (_propCameraFovType == 1 && _propCameraFixedFov >= 4f)
                    ? Mathf.Clamp(_propCameraFixedFov, 4f, 125f)
                    : _camera.fieldOfView;
                _propCamera.fieldOfView = propFov;
                _propCamera.enabled = dedicatedPropActive;
            }
            if (_postProcess != null)
            {
                _postProcess.UseDedicatedPropCamera = dedicatedPropActive;
            }
            if (_propCameraFade != null)
            {
                _propCameraFade.enabled = dedicatedPropActive && _postProcess != null && _postProcess.HasPostPropFade;
            }

            if (_cameraDecoration == null)
            {
                return;
            }

            int targetLayer = useMainCamPostFx ? 0 : CameraPropLayer;
            if (_cameraDecoration.layer != targetLayer)
            {
                SetLayerRecursive(_cameraDecoration, targetLayer);
            }

            Transform desiredParent = (!useMainCamPostFx && _propCamera != null)
                ? _propCamera.transform
                : _camera.transform;
            if (_cameraDecoration.transform.parent != desiredParent)
            {
                _cameraDecoration.transform.SetParent(desiredParent, false);
            }
            _cameraDecoration.transform.localPosition = new Vector3(0f, 0f, CameraDecorationDistance);
            _cameraDecoration.transform.localRotation = Quaternion.identity;

            for (int i = 0; i < _cameraDecorationRenderers.Length; i++)
            {
                Renderer r = _cameraDecorationRenderers[i];
                if (r != null)
                {
                    r.sortingOrder = r.rendererPriority;
                }
            }

            UpdateCameraDecorationScale();
        }

        private void UpdateCameraDecorationScale()
        {
            if (_cameraDecoration == null || _camera == null)
            {
                return;
            }
            bool useMainCamPostFx = _postProcess != null && _postProcess.IsCameraDecorationPostEffectEnabled;
            float activeFov = (!useMainCamPostFx && _propCamera != null)
                ? _propCamera.fieldOfView
                : _camera.fieldOfView;
            // Exact formula from Sekai.CameraDecoration.LateUpdate (TypeDefIndex: 5050 in libil2cpp.so):
            // scale = tan(verticalFov * 0.5 * Deg2Rad) * Distance (0.15f)
            float scale = Mathf.Tan(activeFov * 0.5f * Mathf.Deg2Rad) * CameraDecorationDistance;
            _cameraDecoration.transform.localScale = new Vector3(scale, scale, scale);
        }

        public void RenderFrameToTexture(RenderTexture target)
        {
            if (_camera == null || target == null)
            {
                return;
            }
            AttachCameraDecorationToCamera();
            RenderTexture prevCamRt = _camera.targetTexture;
            _camera.targetTexture = target;
            _camera.Render();
            _camera.targetTexture = prevCamRt;

            if (_propCamera != null && _propCamera.enabled)
            {
                RenderTexture prevPropRt = _propCamera.targetTexture;
                _propCamera.targetTexture = target;
                _propCamera.Render();
                _propCamera.targetTexture = prevPropRt;
            }
        }

        public void UnloadStage()
        {
            if (_cameraDecoration != null)
            {
                _cameraDecoration.transform.SetParent(null, false);
                _cameraDecoration = null;
            }
            _cameraDecorationRenderers = Array.Empty<Renderer>();
            if (_propCamera != null)
            {
                _propCamera.enabled = false;
            }
            if (_propCameraFade != null)
            {
                _propCameraFade.enabled = false;
            }
            if (_postProcess != null)
            {
                _postProcess.UseDedicatedPropCamera = false;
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
            _charDirLight = null;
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
            if (_planarReflection != null)
            {
                _planarReflection.Clear();
            }
            if (_monitorUpdater != null)
            {
                _monitorUpdater.ClearBindings();
            }
        }

        private PjskLiveMonitorUpdater EnsureMonitorUpdater()
        {
            if (_monitorUpdater == null)
            {
                _monitorUpdater = GetComponent<PjskLiveMonitorUpdater>() ?? gameObject.AddComponent<PjskLiveMonitorUpdater>();
            }
            return _monitorUpdater;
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
                TimelineAsset timeline = LoadMainTimeline(bundle);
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
                TimelineAsset timeline = LoadMainTimeline(bundle);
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

                if (_planarReflection != null)
                {
                    _planarReflection.LoadBlendClipsFromTimeline(timeline);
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
                        clip.Instance = SpawnEffect(clip.TrackName, clip.Asset, out clip.AnimTarget);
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
                        GameObject animTarget = clip.AnimTarget != null ? clip.AnimTarget : clip.Instance;
                        clip.Asset.template.clip.SampleAnimation(animTarget, localT);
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

        private GameObject SpawnEffect(string trackName, LiveEffectClip asset, out GameObject animTarget)
        {
            animTarget = null;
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
                // Match LiveEffectBehaviour.OnPlayableCreate (VA 0x4AC3C34): bind to existing child
                // Animator (e.g. `eff_0630_planes/root`) before falling back to outer instance root.
                Animator fxAnim = instance.GetComponent<Animator>()
                                  ?? instance.GetComponentInChildren<Animator>(true)
                                  ?? instance.AddComponent<Animator>();
                fxAnim.applyRootMotion = false;
                fxAnim.keepAnimatorStateOnDisable = true;
                fxAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animTarget = fxAnim.gameObject;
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
                TimelineAsset timeline = LoadMainTimeline(bundle);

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
            _charDirLight = null;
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
                Sekai.SekaiCharacterDirectionalLight charDir = rig.AddComponent<Sekai.SekaiCharacterDirectionalLight>();
                Sekai.Core.SekaiGlobalSettings gs = rig.AddComponent<Sekai.Core.SekaiGlobalSettings>();
                Sekai.Core.SekaiCharacterAmbientLight charAmb = rig.AddComponent<Sekai.Core.SekaiCharacterAmbientLight>();
                Sekai.Core.SekaiCharacterRimLight charRim = rig.AddComponent<Sekai.Core.SekaiCharacterRimLight>();
                InitLightRigDefaults(ambient, dir, charDir, charAmb, charRim);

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
                    _charDirLight = charDir;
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
            _charDirLight = null;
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
                Sekai.SekaiCharacterDirectionalLight charDir = rig.AddComponent<Sekai.SekaiCharacterDirectionalLight>();
                Sekai.Core.SekaiGlobalSettings gs = rig.AddComponent<Sekai.Core.SekaiGlobalSettings>();
                Sekai.Core.SekaiCharacterAmbientLight charAmb = rig.AddComponent<Sekai.Core.SekaiCharacterAmbientLight>();
                Sekai.Core.SekaiCharacterRimLight charRim = rig.AddComponent<Sekai.Core.SekaiCharacterRimLight>();
                InitLightRigDefaults(ambient, dir, charDir, charAmb, charRim);

                AnimationClipPlayable playable = AnimationClipPlayable.Create(_lightGraph, clip);
                playable.SetApplyFootIK(false);
                AnimationPlayableOutput.Create(_lightGraph, clip.name, animator).SetSourcePlayable(playable);

                _lightPlayables.Add(playable);
                _lightRigs.Add(rig);
                if (clip == _ambientClip) _ambientLight = ambient;
                else if (_dirLight == null && clip.name.StartsWith("directional", StringComparison.OrdinalIgnoreCase))
                {
                    _dirLight = dir;
                    _charDirLight = charDir;
                }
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

        private static void InitLightRigDefaults(
            Sekai.SekaiAmbientLight ambient,
            Sekai.SekaiDirectionalLight dir,
            Sekai.SekaiCharacterDirectionalLight charDir,
            Sekai.Core.SekaiCharacterAmbientLight charAmb,
            Sekai.Core.SekaiCharacterRimLight charRim)
        {
            if (ambient != null)
            {
                ambient.ambientColor = new Color(0.5f, 0.5f, 0.5f, 1f);
                ambient.intensity = 1f;
                ambient.glowIntensity = 1f;
            }
            if (dir != null)
            {
                dir.shadowColor = new Color(0.88f, 0.84f, 0.90f, 1f);
                dir.shadowThreshold = 0.5f;
            }
            if (charDir != null)
            {
                // Exact SekaiCharacterDirectionalLight..ctor (VA 0x62A079C / Reset 0x62A0870):
                // useFaceShadowLimiter = true, fade = 1, useShadowFade = false, useHsvControl = false.
                charDir.useFaceShadowLimiter = true;
                charDir.faceShadowLimitRange = 1f;
                charDir.shadowTexWeight = 1f;
                charDir.useShadowFade = false;
                charDir.fade = 1;
                charDir.shadowWidth = 0f;
                charDir.useHsvControl = false;
                charDir.hue = 0f;
                charDir.saturation = 0.5f;
                charDir.value = 0.5f;
                charDir.contrast = 0.5f;
            }
            if (charAmb != null)
            {
                charAmb.ambientColor = new Color(0.5f, 0.5f, 0.5f, 1f);
                charAmb.intensity = 1f;
                charAmb.specularColor = new Color(1f, 1f, 1f, 0f);
                charAmb.outlineColor = Color.black;
                charAmb.outlineBlending = 0f;
            }
            if (charRim != null)
            {
                charRim.rimColor = new Color(1f, 1f, 1f, 0f);
                charRim.range = 5f;
                charRim.edgeSmoothness = 0.2f;
                charRim.emission = 1f;
                charRim.directionMode = 0;
                charRim.rimDirectionVector = Vector3.zero;
                charRim.lightInfluence = 0.5f;
                charRim.isUseShadowColor = false;
                charRim.shadowRimColor = new Color(1f, 1f, 1f, 0f);
                charRim.shadowSharpness = 0.5f;
            }
        }

        private bool EvaluatePartsAmbientClip(int slot, float time, out Color partsColor, out int partsMask)
        {
            partsColor = Color.white;
            partsMask = 0;
            if (!_partsAmbientBySlot.TryGetValue(slot, out List<TimedPartsAmbientClip> list))
            {
                return false;
            }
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
                    Color neutral = mode > 0.5f ? Color.white : new Color(0.5f, 0.5f, 0.5f, 1f);
                    Color blended = Color.Lerp(neutral, col, w);
                    partsColor = new Color(blended.r, blended.g, blended.b, mode);

                    int mask = 0;
                    if (c.Asset.other) mask |= 1 << (int)CharacterPlayer.ActorPartKind.Other;
                    if (c.Asset.face) mask |= 1 << (int)CharacterPlayer.ActorPartKind.Face;
                    if (c.Asset.eye) mask |= 1 << (int)CharacterPlayer.ActorPartKind.Eye;
                    if (c.Asset.eyebrow) mask |= 1 << (int)CharacterPlayer.ActorPartKind.Eyebrow;
                    if (c.Asset.eyelash) mask |= 1 << (int)CharacterPlayer.ActorPartKind.Eyelash;
                    if (c.Asset.eyehighlight) mask |= 1 << (int)CharacterPlayer.ActorPartKind.EyeHighlight;
                    if (c.Asset.hair) mask |= 1 << (int)CharacterPlayer.ActorPartKind.Hair;
                    if (c.Asset.body) mask |= 1 << (int)CharacterPlayer.ActorPartKind.Body;
                    if (c.Asset.acc) mask |= 1 << (int)CharacterPlayer.ActorPartKind.Accessory;
                    partsMask = mask;
                    bestW = w;
                }
            }
            return bestW > 0.001f;
        }

        private Vector3 EvaluateRimDirection(Sekai.Core.SekaiCharacterRimLight src)
        {
            if (src == null) return Vector3.forward;
            // Exact SekaiCharacterRimLight.GetRimLightDirection (VA 0x540B45C):
            // directionMode == 0: transform.forward; directionMode == 1: camera.transform.localToWorldMatrix.MultiplyVector(-rimDirectionVector)
            Vector3 dir;
            if (src.directionMode == 1 && _camera != null)
            {
                dir = _camera.transform.localToWorldMatrix.MultiplyVector(-src.rimDirectionVector);
            }
            else
            {
                dir = src.transform.forward;
            }
            return dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward;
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

            // 1. SekaiGlobalSettings linear distance fog (Toon-v3 scales fog by _SekaiFogColor.a * intensity)
            if (_globalSettings != null)
            {
                float fogAlpha = Mathf.Clamp01(_globalSettings.intensity) * Mathf.Clamp01(_globalSettings.fogColor.a);
                bool enableFog = fogAlpha > 0.005f && _globalSettings.fogEnd > _globalSettings.fogStart + 0.1f;
                RenderSettings.fog = enableFog;
                if (enableFog)
                {
                    RenderSettings.fogMode = FogMode.Linear;
                    Color fc = _globalSettings.fogColor;
                    fc.a = 1f;
                    RenderSettings.fogColor = fc;
                    float baseStart = Mathf.Max(0f, _globalSettings.fogStart);
                    float baseSpan = Mathf.Max(0.5f, _globalSettings.fogEnd - baseStart);
                    RenderSettings.fogStartDistance = baseStart;
                    RenderSettings.fogEndDistance = baseStart + baseSpan / Mathf.Max(0.05f, fogAlpha);
                    if (_camera != null)
                    {
                        Color bgFog = Color.Lerp(new Color(0.03f, 0.03f, 0.05f, 0f), fc, fogAlpha);
                        bgFog.a = 0f;
                        _camera.backgroundColor = bgFog;
                    }
                }
            }

            // 2. Stage AmbientLight (raw _SekaiAmbientColor + _SekaiLightIntensity + _SekaiGlowLightIntensity)
            if (_ambientLight != null)
            {
                Color colour = _ambientLight.ambientColor;
                float intensity = Mathf.Clamp(_ambientLight.intensity, 0f, 2f);
                float glow = Mathf.Clamp(_ambientLight.glowIntensity, 0f, 2f);
                PjskMaterialRemap.SetStageAmbient(colour, intensity, glow);

                if (_lightLogAt < 0f || Mathf.Abs(time - _lightLogAt) > 15f)
                {
                    _lightLogAt = time;
                    Debug.Log($"[ProSek] light t={time:F1} ambient {colour.r:F2},{colour.g:F2},{colour.b:F2} i={intensity:F2} glow={glow:F2}");
                }
            }

            // 3. Global fallback character ambient / rim + authoritative SekaiDirectionalLight (VA 0x62A089C)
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

            Vector3 dirFwd = new Vector3(0.35f, 0.25f, -0.90f).normalized;
            float dirYaw = 150f;
            bool useFaceLimiter = false;
            float faceLimitRange = 1f;
            if (_dirLight != null)
            {
                dirFwd = _dirLight.transform.forward;
                if (dirFwd.sqrMagnitude > 1e-6f) dirFwd.Normalize();
                dirYaw = _dirLight.transform.eulerAngles.y;

                Shader.SetGlobalVector("_SekaiDirectionalLight", new Vector4(dirFwd.x, dirFwd.y, dirFwd.z, 0f));
                Color sh = _dirLight.shadowColor;
                sh.a = 1f;
                Shader.SetGlobalColor("_SekaiShadowColor", sh);
                PjskMaterialRemap.CharShadowTint = sh;
                Shader.SetGlobalFloat("_SekaiShadowThreshold", Mathf.Clamp01(_dirLight.shadowThreshold));
            }
            if (_charDirLight != null)
            {
                useFaceLimiter = _charDirLight.useFaceShadowLimiter;
                faceLimitRange = Mathf.Clamp01(_charDirLight.faceShadowLimitRange);
                // Match CharacterModel.UpdateShadowParameters (VA 0x5419E20): when useShadowFade is false,
                // _FadeMode stays at material default (0 = FadeOut) and _ShadowWidth is forced to 0.
                float shadowWidth = _charDirLight.useShadowFade ? Mathf.Clamp01(_charDirLight.shadowWidth) : 0f;
                float fadeMode = _charDirLight.useShadowFade ? _charDirLight.fade : 0f;
                Shader.SetGlobalVector("_SekaiCharacterShadowParams", new Vector4(
                    1f,
                    Mathf.Clamp01(_charDirLight.shadowTexWeight),
                    shadowWidth,
                    fadeMode));

                if (_charDirLight.useHsvControl)
                {
                    float hueRad = _charDirLight.hue * Mathf.PI * 2f;
                    Shader.SetGlobalVector("_SekaiCharacterHsvcParams", new Vector4(
                        1f,
                        Mathf.Sin(hueRad),
                        Mathf.Cos(hueRad),
                        _charDirLight.saturation * 2f));
                    Shader.SetGlobalVector("_SekaiCharacterVcParams", new Vector4(
                        _charDirLight.value * 2f - 1f,
                        _charDirLight.contrast * 2f,
                        0f,
                        0f));
                }
                else
                {
                    Shader.SetGlobalVector("_SekaiCharacterHsvcParams", Vector4.zero);
                }
            }
            else
            {
                Shader.SetGlobalVector("_SekaiCharacterShadowParams", Vector4.zero);
                Shader.SetGlobalVector("_SekaiCharacterHsvcParams", Vector4.zero);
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
            if (charPlayer != null)
            {
                var keys = new HashSet<(bool isInsert, int slot)>(charPlayer.ActiveActorKeys);
                foreach (var k in _actorAmbients.Keys) keys.Add(k);
                foreach (var k in _actorRims.Keys) keys.Add(k);
                foreach (int pSlot in _partsAmbientBySlot.Keys) keys.Add((false, pSlot));

                foreach (var key in keys)
                {
                    _actorAmbients.TryGetValue(key, out Sekai.Core.SekaiCharacterAmbientLight ambComp);
                    _actorRims.TryGetValue(key, out Sekai.Core.SekaiCharacterRimLight rimComp);

                    Sekai.Core.SekaiCharacterAmbientLight effAmb = ambComp ?? _defaultCharAmbient;
                    Sekai.Core.SekaiCharacterRimLight effRim = rimComp ?? _defaultCharRim;

                    Color partsCol = Color.white;
                    int partsMask = 0;
                    bool hasParts = EvaluatePartsAmbientClip(key.slot, time, out partsCol, out partsMask);
                    if (!hasParts)
                    {
                        partsCol = Color.white;
                        partsMask = 0;
                    }

                    Color specCol = Color.clear;
                    Color outCol = Color.clear;
                    if (effAmb != null)
                    {
                        Color sc = effAmb.specularColor;
                        specCol = new Color(sc.r * sc.a, sc.g * sc.a, sc.b * sc.a, 1f);
                        outCol = new Color(effAmb.outlineColor.r, effAmb.outlineColor.g, effAmb.outlineColor.b, Mathf.Clamp01(effAmb.outlineBlending));
                    }

                    var data = new CharacterPlayer.ActorLightingData
                    {
                        Ambient = ComputeCharacterAmbient(effAmb),
                        SpecularColor = specCol,
                        OutlineColor = outCol,
                        HasPartsClip = hasParts,
                        PartsAmbient = partsCol,
                        PartsMask = partsMask,
                        HasRim = effRim != null,
                        RimDir = EvaluateRimDirection(effRim),
                        RimColor = effRim != null ? effRim.rimColor : Color.clear,
                        ShadowRimColor = effRim != null ? (effRim.isUseShadowColor ? effRim.shadowRimColor : effRim.rimColor) : Color.clear,
                        RimFactor = effRim != null
                            ? new Vector4(
                                Mathf.Clamp(effRim.range, 0f, 10f),
                                Mathf.Max(0f, effRim.emission),
                                Mathf.Max(0.001f, effRim.edgeSmoothness),
                                Mathf.Clamp01(effRim.lightInfluence))
                            : new Vector4(5f, 1f, 0.2f, 0.5f),
                        RimShadowSharpness = effRim != null ? Mathf.Clamp01(effRim.shadowSharpness) : 0.5f,
                        DirLightForward = dirFwd,
                        DirLightYawDeg = dirYaw,
                        UseFaceShadowLimiter = useFaceLimiter,
                        FaceShadowLimitRange = faceLimitRange,
                    };
                    charPlayer.SetActorLighting(key.isInsert, key.slot, in data);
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
            _cameraAdjustment = _rigRoot.AddComponent<Sekai.Core.CameraAdjustment>();
            ResetCameraAdjustmentDefaults();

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
            _camera.fieldOfView = 50f;
            _camera.nearClipPlane = 0.10f;
            _camera.farClipPlane = 500f;
            _camera.depth = 0f;
            _camera.cullingMask = ~(1 << CameraPropLayer);
            _camera.allowHDR = true;
            _camera.allowMSAA = false;
            _camera.depthTextureMode |= DepthTextureMode.Depth;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.03f, 0.03f, 0.05f, 0f);
            cameraGo.tag = "MainCamera";
            _postProcess = cameraGo.AddComponent<PjskPostProcess>();
            _planarReflection = cameraGo.AddComponent<PjskPlanarReflection>();
            if (_stageRoot != null)
            {
                _planarReflection.BindStage(_stageRoot);
            }

            GameObject propCamGo = new GameObject("PropCamera");
            propCamGo.transform.SetParent(cameraGo.transform, false);
            propCamGo.transform.localPosition = Vector3.zero;
            propCamGo.transform.localRotation = Quaternion.identity;
            _propCamera = propCamGo.AddComponent<Camera>();
            _propCamera.clearFlags = CameraClearFlags.Depth;
            _propCamera.cullingMask = 1 << CameraPropLayer;
            _propCamera.nearClipPlane = 0.05f;
            _propCamera.farClipPlane = 15f;
            _propCamera.depth = 1f;
            _propCamera.allowHDR = false;
            _propCamera.allowMSAA = false;
            _propCamera.enabled = false;
            _propCameraFade = propCamGo.AddComponent<PjskPropCameraFade>();
            _propCameraFade.Source = _postProcess;
            _propCameraFade.enabled = false;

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
                    if (_loader != null && !_loader.Store.Exists(flareBundleName))
                    {
                        string defaultFlareBundle = PjskPaths.MeshFlareParaTextures(1);
                        if (_loader.Store.Exists(defaultFlareBundle))
                        {
                            flareBundleName = defaultFlareBundle;
                        }
                    }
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
                                Texture2D[] rawTex = flareBundle.LoadAllAssets<Texture2D>();
                                Texture2D commonRgb = rawTex.FirstOrDefault(t => t != null && t.name.IndexOf("alpha", StringComparison.OrdinalIgnoreCase) < 0);
                                Texture2D commonAlpha = rawTex.FirstOrDefault(t => t != null && t.name.IndexOf("alpha", StringComparison.OrdinalIgnoreCase) >= 0);
                                if (commonRgb != null && commonAlpha != null)
                                {
                                    flareTextures = new[] { commonRgb, commonRgb, commonAlpha };
                                }
                                else
                                {
                                    flareTextures = rawTex;
                                }
                            }
                        }
                        catch (Exception fe)
                        {
                            Debug.LogWarning($"[ProSek] flare textures '{flareBundleName}' load warning: {fe.Message}");
                        }
                    }
                    Sekai.Core.MusicVideoData camMvData = LoadMvData(musicId);
                    if (camMvData != null)
                    {
                        _saturationBlurType = camMvData.postEffectInfo.SaturationBlurType;
                    }
                    _postProcess.SaturationBlurMode = _saturationBlurType;
                    _postProcess.LoadFromTimeline(LoadMainTimeline(bundle), flareTextures);
                }

                _cameraAdjustClip = bundle.LoadAllAssets<AnimationClip>()
                    .FirstOrDefault(c => c.name == $"camera_adjustment_{musicId:0000}")
                    ?? bundle.LoadAllAssets<AnimationClip>()
                        .FirstOrDefault(c => c.name.StartsWith("camera_adjustment", StringComparison.Ordinal));
                ResetCameraAdjustmentDefaults();

                _graph = PlayableGraph.Create("ProSekCamera");
                _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                _cameraPlayable = AnimationClipPlayable.Create(_graph, _cameraClip);
                _cameraPlayable.SetApplyFootIK(false);
                _cameraPlayable.SetApplyPlayableIK(false);
                if (_cameraAdjustClip != null)
                {
                    _cameraAdjustPlayable = AnimationClipPlayable.Create(_graph, _cameraAdjustClip);
                    _cameraAdjustPlayable.SetApplyFootIK(false);
                    _cameraAdjustPlayable.SetApplyPlayableIK(false);
                    _cameraMixer = AnimationLayerMixerPlayable.Create(_graph, 2);
                    _graph.Connect(_cameraPlayable, 0, _cameraMixer, 0);
                    _graph.Connect(_cameraAdjustPlayable, 0, _cameraMixer, 1);
                    _cameraMixer.SetInputWeight(0, 1f);
                    _cameraMixer.SetInputWeight(1, 1f);
                    AnimationPlayableOutput.Create(_graph, "rig", _rigAnimator).SetSourcePlayable(_cameraMixer);
                }
                else
                {
                    AnimationPlayableOutput.Create(_graph, "rig", _rigAnimator).SetSourcePlayable(_cameraPlayable);
                }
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
            _cameraAdjustClip = null;
            if (_rigRoot != null)
            {
                _rigRoot.transform.localPosition = Vector3.zero;
            }
            CameraTime = 0.0;
            IsLoaded = false;
            if (_camera != null)
            {
                _camera.enabled = false;
            }
            if (_propCamera != null)
            {
                _propCamera.enabled = false;
            }
            if (_propCameraFade != null)
            {
                _propCameraFade.enabled = false;
            }
            NotifyTransport();
        }

        public void SampleCamera(float time)
        {
            if (!_graph.IsValid() || !_cameraPlayable.IsValid() || _cameraClip == null)
            {
                return;
            }
            if (_rigRoot != null)
            {
                _rigRoot.transform.localPosition = Vector3.zero;
            }
            CameraTime = Mathf.Clamp(time, 0f, _cameraClip.length);
            _cameraPlayable.SetTime(CameraTime);
            if (_cameraAdjustClip != null && _cameraAdjustPlayable.IsValid())
            {
                _cameraAdjustPlayable.SetTime(Mathf.Clamp(time, 0f, _cameraAdjustClip.length));
            }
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
                _camera.nearClipPlane = 0.10f;
            }

            float t = (float)CameraTime;
            SampleStage(t);
            SampleEffects(t);
            for (int i = 0; i < _sinks.Count; i++)
            {
                _sinks[i].Sample(t);
            }
            ApplyCameraAdjustment();
            SampleLights(t);

            if (_postProcess != null)
            {
                if (_camParam != null && _camParam.localScale.x > 0.05f)
                {
                    _postProcess.FocusDistance = _camParam.localScale.x;
                }
                _postProcess.Sample(t);
            }

            if (_planarReflection != null)
            {
                _planarReflection.Sample(t);
            }
            if (_monitorUpdater != null)
            {
                _monitorUpdater.UpdateAll();
            }

            AttachCameraDecorationToCamera();
        }

        private void ResetCameraAdjustmentDefaults()
        {
            if (_cameraAdjustment == null) return;
            _cameraAdjustment.enabled = true;
            _cameraAdjustment.defaultHeight = 1.6f;
            _cameraAdjustment.secondDefaultHeight = 1.6f;
            _cameraAdjustment.target = -1;
            _cameraAdjustment.secondTarget = -1;
            _cameraAdjustment.targetLerp = 0f;
        }

        private void ApplyCameraAdjustment()
        {
            if (_rigRoot == null || _cameraAdjustment == null || !_cameraAdjustment.enabled || _cameraAdjustClip == null)
            {
                if (_rigRoot != null) _rigRoot.transform.localPosition = Vector3.zero;
                return;
            }
            CharacterPlayer charPlayer = null;
            for (int i = 0; i < _sinks.Count; i++)
            {
                if (_sinks[i] is CharacterPlayer cp)
                {
                    charPlayer = cp;
                    break;
                }
            }
            if (charPlayer == null || !charPlayer.HasMainActorMetrics)
            {
                _rigRoot.transform.localPosition = Vector3.zero;
                return;
            }
            float off0 = EvalCameraHeightOffset(_cameraAdjustment, _cameraAdjustment.target, false, charPlayer);
            float off1 = EvalCameraHeightOffset(_cameraAdjustment, _cameraAdjustment.secondTarget, true, charPlayer);
            float yOff = Mathf.Lerp(off0, off1, Mathf.Clamp01(_cameraAdjustment.targetLerp));
            _rigRoot.transform.localPosition = new Vector3(0f, yOff, 0f);
        }

        private static float EvalCameraHeightOffset(
            Sekai.Core.CameraAdjustment adj,
            int targetSlot,
            bool isSecond,
            CharacterPlayer cp)
        {
            if (targetSlot < 0 || !cp.TryGetMainActorMetrics(targetSlot, out float h, out float heelOff, out float defHeelOff))
            {
                return 0f;
            }
            float defH = (isSecond && adj.secondDefaultHeight != 0f) ? adj.secondDefaultHeight : adj.defaultHeight;
            if (defH <= 0.01f) return 0f;
            const float AdjustmentHeight = 0.883f; // CameraAdjustment.ADJUSTMENT_HEIGHT (VA 0x541117C)
            return h * (AdjustmentHeight + heelOff) - defH * (AdjustmentHeight + defHeelOff);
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
                    next = _cameraClip.length > DefaultMvStartTime + 2f
                        ? DefaultMvStartTime
                        : (_cameraClip.length > 0f ? next % _cameraClip.length : 0.0);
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
