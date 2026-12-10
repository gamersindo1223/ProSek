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
    /// Plays a live PV: the stage, its animated props, the effect timeline and the
    /// camera, all driven from one clock.
    ///
    /// The game's own Timeline assets cannot be played through a PlayableDirector
    /// here, because their tracks are custom types from the game's assembly (only
    /// the effect timeline has local mirrors, and even that is used for its timing
    /// rather than for playback). Instead each part is sampled directly:
    ///
    ///   camera  - an AnimationClip in a one-clip PlayableGraph, because the camera
    ///             clip is bound to transforms under a rig that is built to match
    ///             the paths the clip animates;
    ///   stage   - AnimationClips sampled onto the loaded stage prefab, whose
    ///             hierarchy is the one the clips were authored against;
    ///   effects - clip timings read from the TimelineAsset, prefabs spawned and
    ///             switched on and off by time;
    ///   lights  - the song's ambient colour, applied to the substitute shader.
    ///
    /// Everything hangs off <see cref="CameraTime"/>, so seeking, pausing and
    /// looping stay in sync across all of it.
    /// </summary>
    public class LivePvPlayer : MonoBehaviour
    {
        /// <summary>One effect clip: what to spawn and when it is on screen.</summary>
        private sealed class EffectClip
        {
            public LiveEffectClip Asset;
            public double Start;
            public double End;
            public GameObject Instance;
        }

        /// <summary>
        /// Paths the camera rig is built with. The camera clip binds by transform
        /// path, and the game's rig names differ per song, so every plausible name
        /// is created and whichever one the clip actually drives is used as the
        /// camera parent.
        /// </summary>
        public static string[] RigCandidates => PjskGeneratedConfig.CameraRigCandidates;

        private PjskBundleLoader _loader;
        private GameObject _stageRoot;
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
        private Animator _stageAnimator;
        private PlayableGraph _stageGraph;
        private readonly List<AnimationClipPlayable> _stagePlayables = new List<AnimationClipPlayable>();
        private readonly List<AnimationClip> _stageGraphClips = new List<AnimationClip>();

        private readonly List<EffectClip> _effectClips = new List<EffectClip>();
        private string _effectReport = "none";

        private GameObject _lightRig;
        private PlayableGraph _lightGraph;
        private readonly List<GameObject> _lightRigs = new List<GameObject>();
        private Sekai.SekaiAmbientLight _ambientLight;
        private Sekai.SekaiDirectionalLight _dirLight;
        private Sekai.Core.SekaiCharacterAmbientLight _charAmbientLight;
        private Sekai.Core.SekaiCharacterRimLight _charRimLight;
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

        public int StageRendererCount =>
            _stageRoot != null ? _stageRoot.GetComponentsInChildren<Renderer>(true).Length : 0;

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

        /// <summary>
        /// Instantiate a stage prefab. The bundle usually holds the prefab named
        /// "stage"; anything else in it is a dependency, so the first prefab is the
        /// fallback.
        /// </summary>
        public GameObject LoadStage(int stageId)
        {
            UnloadStage();
            string bundleName = PjskPaths.Stage(stageId);
            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                GameObject prefab = null;
                foreach (string assetPath in bundle.GetAllAssetNames())
                {
                    if (assetPath.EndsWith("/stage.prefab", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(assetPath, "stage.prefab", StringComparison.OrdinalIgnoreCase))
                    {
                        prefab = bundle.LoadAsset<GameObject>(assetPath);
                        if (prefab != null) break;
                    }
                }
                if (prefab == null)
                {
                    GameObject[] allGos = bundle.LoadAllAssets<GameObject>();
                    prefab = allGos.FirstOrDefault(go => go.name == "stage")
                             ?? allGos.FirstOrDefault(go => !go.name.StartsWith("mdl_", StringComparison.Ordinal))
                             ?? allGos.FirstOrDefault();
                }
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

        /// <summary>
        /// The stage prefab ships two kinds of renderer the game never draws as
        /// they come: sixteen `*_lookat_axis_y_A_01` skinned meshes with no
        /// material, and the audience penlights, which the penlight timeline
        /// switches on. Disabling the axis helpers drops their skinning cost every
        /// frame; enabling the penlights gives the stage its audience, which the
        /// substitute shader can still draw as a static crowd.
        /// </summary>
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
        /// Instantiate optional song-specific stage decorations (<c>live_pv/model/stage_decoration/{id}</c>)
        /// and camera decorations (<c>live_pv/model/camera_decoration/{id}</c>) under the loaded stage.
        /// </summary>
        public int LoadStageAccessories(int musicId)
        {
            if (_stageRoot == null || _loader == null)
            {
                return 0;
            }
            string[] candidates =
            {
                PjskPaths.StageDecoration(musicId),
                PjskPaths.CameraDecoration(musicId),
            };
            int added = 0;
            foreach (string bundleName in candidates)
            {
                if (!_loader.Store.Exists(bundleName))
                {
                    continue;
                }
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                    var prefabs = new List<GameObject>();
                    foreach (string assetPath in bundle.GetAllAssetNames())
                    {
                        if (assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                        {
                            GameObject go = bundle.LoadAsset<GameObject>(assetPath);
                            if (go != null) prefabs.Add(go);
                        }
                    }
                    if (prefabs.Count == 0)
                    {
                        GameObject fallback = bundle.LoadAllAssets<GameObject>().FirstOrDefault();
                        if (fallback != null) prefabs.Add(fallback);
                    }
                    foreach (GameObject prefab in prefabs)
                    {
                        GameObject inst = Instantiate(prefab, _stageRoot.transform, false);
                        inst.name = prefab.name + "_acc";
                        if (RemapShaders)
                        {
                            PjskMaterialRemap.Apply(inst);
                        }
                        PrepareStage(inst);
                        _stageAccessories.Add(inst);
                        added++;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] optional accessory '{bundleName}' failed: {e.Message}");
                }
            }
            if (added > 0)
            {
                Debug.Log($"[ProSek] loaded {added} stage accessory prefab(s) for song {musicId:0000}");
            }
            return added;
        }

        public void UnloadStage()
        {
            foreach (GameObject acc in _stageAccessories)
            {
                if (acc != null)
                {
                    Destroy(acc);
                }
            }
            _stageAccessories.Clear();
            if (_stageGraph.IsValid())
            {
                _stageGraph.Destroy();
            }
            _stagePlayables.Clear();
            _stageGraphClips.Clear();
            _stageAnimator = null;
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
            _effectClips.Clear();
            _effectReport = "none";
            _ambientClip = null;
            _ambientLight = null;
            _dirLight = null;
            _charAmbientLight = null;
            _charRimLight = null;
            _lightClips.Clear();
            _lightReport = "none";
            PjskMaterialRemap.ResetLightingGlobals();
        }

        /// <summary>
        /// Load the stage's own timeline clips - the moving trusses, screens and
        /// illumination. They bind by transform path relative to the stage root,
        /// which is the hierarchy the game plays them against, so they are sampled
        /// directly onto the loaded stage instead of through a Timeline asset
        /// whose custom tracks would not deserialise without the game's scripts.
        /// </summary>
        public bool PlayStageClips(int musicId)
        {
            _stageClips = null;
            _stageClipReport = "none";
            if (_stageRoot == null)
            {
                _stageClipReport = "no stage";
                return false;
            }
            try
            {
                string bundleName = PjskPaths.Timeline(musicId, "stage");
                AnimationClip[] clips = _loader.LoadWithDependencies(bundleName).LoadAllAssets<AnimationClip>();
                if (clips.Length == 0)
                {
                    _stageClipReport = $"no clips in '{bundleName}'";
                    return false;
                }
                _stageClips = clips;
                BuildStageGraph();
                _stageClipReport = $"{clips.Length} clips";
                return true;
            }
            catch (Exception e)
            {
                _stageClipReport = e.Message;
                Debug.LogWarning($"[ProSek] stage clips unavailable: {e.Message}");
                return false;
            }
        }

        private void SampleStage(float time)
        {
            if (_stageClips == null || _stageRoot == null)
            {
                return;
            }
            foreach (AnimationClip clip in _stageClips)
            {
                float t = clip.length > 0f ? Mathf.Repeat(time, clip.length) : 0f;
                clip.SampleAnimation(_stageRoot, t);
            }
            ApplyStageGraphTime(time);
        }

        /// <summary>
        /// Put the stage's illumination clips on an Animator graph. They drive the
        /// LED screens' and the beam meshes' material colours, and
        /// AnimationClip.SampleAnimation only resolves transform curves - the same
        /// limitation the light timeline has, with the same fix. The transform clips
        /// stay on SampleAnimation, which already plays them correctly.
        /// </summary>
        private void BuildStageGraph()
        {
            if (_stageGraph.IsValid())
            {
                _stageGraph.Destroy();
            }
            _stagePlayables.Clear();
            _stageGraphClips.Clear();
            if (_stageRoot == null || _stageClips == null)
            {
                return;
            }

            foreach (AnimationClip clip in _stageClips)
            {
                if (clip.name.StartsWith("Illumination", StringComparison.OrdinalIgnoreCase))
                {
                    _stageGraphClips.Add(clip);
                }
            }
            if (_stageGraphClips.Count == 0)
            {
                return;
            }

            if (_stageAnimator == null)
            {
                _stageAnimator = _stageRoot.GetComponent<Animator>() ?? _stageRoot.AddComponent<Animator>();
                _stageAnimator.applyRootMotion = false;
                _stageAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }

            _stageGraph = PlayableGraph.Create("ProSekStage");
            _stageGraph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            AnimationPlayableOutput output = AnimationPlayableOutput.Create(_stageGraph, "stage", _stageAnimator);
            AnimationLayerMixerPlayable layers = AnimationLayerMixerPlayable.Create(_stageGraph, _stageGraphClips.Count);
            output.SetSourcePlayable(layers);
            for (int i = 0; i < _stageGraphClips.Count; i++)
            {
                AnimationClipPlayable playable = AnimationClipPlayable.Create(_stageGraph, _stageGraphClips[i]);
                playable.SetApplyFootIK(false);
                _stageGraph.Connect(playable, 0, layers, i);
                layers.SetInputWeight(i, 1f);
                _stagePlayables.Add(playable);
            }
            _stageGraph.Play();
            Debug.Log($"[ProSek] stage illumination graph: {_stageGraphClips.Count} clip(s)");
        }

        private void ApplyStageGraphTime(float time)
        {
            if (!_stageGraph.IsValid())
            {
                return;
            }
            for (int i = 0; i < _stagePlayables.Count; i++)
            {
                float length = _stageGraphClips[i].length;
                _stagePlayables[i].SetTime(length > 0f ? Mathf.Repeat(time, length) : 0f);
            }
            _stageGraph.Evaluate(0f);
        }

        // -------------------------------------------------------------- effects

        /// <summary>
        /// Read the effect timeline's clip timings. The asset loads into the local
        /// mirrors in PjskEffectTimeline, so the clips keep their prefab references
        /// and their placement on the timeline; only the playback is ours.
        /// </summary>
        public bool LoadEffectTimeline(int musicId)
        {
            _effectClips.Clear();
            _effectReport = "none";
            try
            {
                string bundleName = PjskPaths.Timeline(musicId, "effect");
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                TimelineAsset timeline = bundle.LoadAllAssets<TimelineAsset>().FirstOrDefault();
                if (timeline == null)
                {
                    _effectReport = $"no TimelineAsset in '{bundleName}'";
                    return false;
                }

                int tracks = 0;
                var trackNames = new List<string>();
                foreach (TrackAsset track in timeline.GetOutputTracks())
                {
                    tracks++;
                    trackNames.Add($"{track.GetType().Name}({track.GetClips().Count()} clips)");
                    foreach (TimelineClip clip in track.GetClips())
                    {
                        if (clip.asset is LiveEffectClip asset &&
                            asset.template != null &&
                            asset.template.prefab != null)
                        {
                            _effectClips.Add(new EffectClip
                            {
                                Asset = asset,
                                Start = clip.start,
                                End = clip.end
                            });
                        }
                    }
                }

                var rootNames = new List<string>();
                foreach (TrackAsset track in timeline.GetRootTracks())
                {
                    rootNames.Add($"{track.GetType().Name}({track.GetClips().Count()} clips)");
                }
                Debug.Log($"[ProSek] effect timeline '{timeline.name}' out [{string.Join(",", trackNames)}] " +
                          $"root [{string.Join(",", rootNames)}] assets {bundle.LoadAllAssets().Length}");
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

        /// <summary>Activate the effects whose clip covers <paramref name="time"/>.</summary>
        private void SampleEffects(float time)
        {
            if (_effectClips.Count == 0 || _stageRoot == null)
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
                        clip.Instance = SpawnEffect(clip.Asset);
                    }
                    else if (!clip.Instance.activeSelf)
                    {
                        clip.Instance.SetActive(true);
                        foreach (ParticleSystem ps in clip.Instance.GetComponentsInChildren<ParticleSystem>(true))
                        {
                            ps.Play(true);
                        }
                    }
                }
                else if (clip.Instance != null && clip.Instance.activeSelf)
                {
                    clip.Instance.SetActive(false);
                }
            }
        }

        private GameObject SpawnEffect(LiveEffectClip asset)
        {
            Transform parent = string.IsNullOrEmpty(asset.template.parentNodeName)
                ? _stageRoot.transform
                : FindDeep(_stageRoot.transform, asset.template.parentNodeName);
            if (parent == null)
            {
                parent = _stageRoot.transform;
            }

            GameObject instance = Instantiate(asset.template.prefab, parent, false);
            instance.name = asset.template.prefab.name + "_fx";
            if (RemapShaders)
            {
                PjskMaterialRemap.Apply(instance);
            }

            instance.SetActive(true);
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

        /// <summary>
        /// Load the song's light timeline. Its clips animate small MonoBehaviour
        /// components rather than Unity lights, and the substitute shader is unlit,
        /// so the rig draws nothing; what it carries is the authored ambient colour,
        /// which is what gives each section of a live its mood. The components are
        /// mirrored in PjskLightTimeline so the clips bind to them.
        ///
        /// The clips are evaluated through an Animator graph rather than
        /// AnimationClip.SampleAnimation: that call only resolves transform curves,
        /// while these clips are bound to script properties.
        /// </summary>
        public bool LoadLightTimeline(int musicId)
        {
            _ambientClip = null;
            _lightReport = "none";
            _lightClips.Clear();
            try
            {
                string bundleName = PjskPaths.Timeline(musicId, "light");
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                foreach (AnimationClip clip in bundle.LoadAllAssets<AnimationClip>())
                {
                    _lightClips.Add(clip);
                    if (clip.name.StartsWith("ambient", StringComparison.Ordinal))
                    {
                        _ambientClip = clip;
                    }
                }
                if (_lightClips.Count == 0)
                {
                    return false;
                }

                if (_lightRig == null)
                {
                    _lightRig = new GameObject("LightTimelineRig");
                }

                BuildLightGraph();
                _lightReport = string.Join(",", _lightClips.ConvertAll(c => c.name).ToArray());
                ProbeLightClip();
                return true;
            }
            catch (Exception e)
            {
                _lightReport = e.Message;
                Debug.LogWarning($"[ProSek] light timeline unavailable: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// Give every light clip its own Animator. A graph can drive several
        /// Animators at once, and separate outputs keep each clip's bindings
        /// independent - sharing one rig would need a layer mixer whose weights
        /// scale whatever a single clip drives.
        /// </summary>
        private void BuildLightGraph()
        {
            if (_lightGraph.IsValid())
            {
                _lightGraph.Destroy();
            }
            foreach (GameObject rig in _lightRigs)
            {
                if (rig != null)
                {
                    Destroy(rig);
                }
            }
            _lightRigs.Clear();
            _lightPlayables.Clear();
            _ambientLight = null;
            _dirLight = null;
            _charAmbientLight = null;
            _charRimLight = null;

            _lightGraph = PlayableGraph.Create("ProSekLight");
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
                Sekai.Core.SekaiCharacterAmbientLight charAmb = rig.AddComponent<Sekai.Core.SekaiCharacterAmbientLight>();
                Sekai.Core.SekaiCharacterRimLight charRim = rig.AddComponent<Sekai.Core.SekaiCharacterRimLight>();

                AnimationClipPlayable playable = AnimationClipPlayable.Create(_lightGraph, clip);
                playable.SetApplyFootIK(false);
                AnimationPlayableOutput.Create(_lightGraph, clip.name, animator).SetSourcePlayable(playable);

                _lightPlayables.Add(playable);
                _lightRigs.Add(rig);
                if (clip == _ambientClip)
                {
                    _ambientLight = ambient;
                }
                else if (_dirLight == null && clip.name.StartsWith("directional", StringComparison.OrdinalIgnoreCase))
                {
                    _dirLight = dir;
                }
                else if (_charAmbientLight == null && clip.name.StartsWith("character_ambient", StringComparison.OrdinalIgnoreCase))
                {
                    _charAmbientLight = charAmb;
                }
                else if (_charRimLight == null &&
                         (clip.name.StartsWith("character_rim", StringComparison.OrdinalIgnoreCase) ||
                          clip.name.StartsWith("rim", StringComparison.OrdinalIgnoreCase)))
                {
                    _charRimLight = charRim;
                }
            }
            _lightGraph.Play();
        }

        /// <summary>
        /// One-time check that the light clip really drives the mirrored component.
        /// The component is seeded with sentinel values; if an evaluation leaves them
        /// untouched the curves are not binding and the constant white seen in the
        /// log is a default rather than authored data.
        /// </summary>
        private void ProbeLightClip()
        {
            if (_ambientClip == null || _ambientLight == null)
            {
                return;
            }
            _ambientLight.ambientColor = Color.magenta;
            _ambientLight.intensity = 0.25f;
            _ambientLight.glowIntensity = 0.5f;
            var report = new StringBuilder();
            report.Append($"probe '{_ambientClip.name}' len {_ambientClip.length:F1}s");
            foreach (float t in new[] { 0f, _ambientClip.length * 0.5f, _ambientClip.length * 0.9f })
            {
                ApplyLightTime(t);
                Color c = _ambientLight.ambientColor;
                report.Append($" | t={t:F1} {c.r:F2},{c.g:F2},{c.b:F2} i={_ambientLight.intensity:F2}");
            }
            Debug.Log("[ProSek] light " + report);
            _ambientLight.ambientColor = Color.white;
            _ambientLight.intensity = 1f;
            _ambientLight.glowIntensity = 1f;
        }

        /// <summary>Evaluate every light clip at <paramref name="time"/>.</summary>
        private void ApplyLightTime(float time)
        {
            if (!_lightGraph.IsValid())
            {
                return;
            }
            for (int i = 0; i < _lightPlayables.Count; i++)
            {
                float length = _lightClips[i].length;
                _lightPlayables[i].SetTime(length > 0f ? Mathf.Repeat(time, length) : 0f);
            }
            _lightGraph.Evaluate(0f);
        }

        /// <summary>Sample the light clips at the shared clock and apply stage + character light globals.</summary>
        private void SampleLights(float time)
        {
            if (_lightRig == null || _lightPlayables.Count == 0)
            {
                return;
            }
            ApplyLightTime(time);

            if (_ambientLight != null)
            {
                Color colour = _ambientLight.ambientColor;
                float intensity = Mathf.Clamp01(_ambientLight.intensity);
                Color ambient = Color.Lerp(Color.white, colour, 0.9f) * Mathf.Lerp(0.55f, 1.1f, intensity);
                PjskMaterialRemap.AmbientColor = ambient;

                if (_lightLogAt < 0f || Mathf.Abs(time - _lightLogAt) > 10f)
                {
                    _lightLogAt = time;
                    Debug.Log($"[ProSek] light t={time:F1} ambient {colour.r:F2},{colour.g:F2},{colour.b:F2} " +
                              $"intensity {intensity:F2} glow {_ambientLight.glowIntensity:F2} -> {ambient.r:F2},{ambient.g:F2},{ambient.b:F2}");
                }
            }

            if (_charAmbientLight != null)
            {
                Color c = _charAmbientLight.ambientColor;
                float ci = Mathf.Clamp(_charAmbientLight.intensity, 0.5f, 1.4f);
                Color safeCharAmb = Color.Lerp(Color.white, c, 0.8f) * Mathf.Lerp(0.6f, 1.1f, Mathf.Clamp01(ci));
                safeCharAmb.a = 1f;
                PjskMaterialRemap.CharAmbientColor = safeCharAmb;
            }

            if (_charRimLight != null)
            {
                Color rim = _charRimLight.rimColor;
                float em = Mathf.Clamp(_charRimLight.emission, 0.25f, 1.5f);
                Color safeRim = Color.Lerp(Color.white, rim, 0.65f);
                safeRim.a = Mathf.Clamp(0.45f * em, 0.25f, 0.95f);
                PjskMaterialRemap.CharRimColor = safeRim;
            }

            if (_dirLight != null)
            {
                Color sh = _dirLight.shadowColor;
                if (sh.maxColorComponent > 0.05f)
                {
                    Color safeSh = Color.Lerp(Color.white, sh, 0.35f);
                    safeSh.a = 1f;
                    PjskMaterialRemap.CharShadowTint = safeSh;
                }
            }
        }

        // --------------------------------------------------------------- camera

        /// <summary>
        /// Build the transform rig the camera clip is authored against. Every
        /// candidate path is created as a chain of empty transforms, so whichever
        /// one the clip drives exists and can carry the camera.
        /// </summary>
        public void BuildRig()
        {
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
        }

        /// <summary>Human-readable state, for the log and the details panel.</summary>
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

            if (_stageRoot != null)
            {
                Renderer[] renderers = _stageRoot.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length != 0)
                {
                    Bounds bounds = renderers[0].bounds;
                    for (int i = 1; i < renderers.Length; i++)
                    {
                        bounds.Encapsulate(renderers[i].bounds);
                    }
                    bool inFrustum = GeometryUtility.TestPlanesAABB(GeometryUtility.CalculateFrustumPlanes(_camera), bounds);

                    int enabled = 0;
                    int active = 0;
                    int shaderOk = 0;
                    var notDrawable = new Dictionary<string, int>();
                    var noMaterial = new List<string>();
                    foreach (Renderer r in renderers)
                    {
                        if (r.enabled)
                        {
                            enabled++;
                        }
                        if (r.gameObject.activeInHierarchy)
                        {
                            active++;
                        }
                        Material m = r.sharedMaterial;
                        if (m != null && m.shader != null && m.shader.isSupported &&
                            !string.Equals(m.shader.name, "Hidden/InternalErrorShader", StringComparison.Ordinal))
                        {
                            shaderOk++;
                            continue;
                        }
                        string key = m == null
                            ? r.GetType().Name + ":no-material"
                            : m.shader == null ? m.name + ":null-shader" : m.shader.name + ":unsupported";
                        notDrawable.TryGetValue(key, out int count);
                        notDrawable[key] = count + 1;
                        if (m == null)
                        {
                            noMaterial.Add(r.name);
                        }
                    }

                    text += $" | stage {renderers.Length} renderers, enabled {enabled}, active {active}, " +
                            $"shaderOk {shaderOk}, bounds size {bounds.size} inFrustum {inFrustum}";
                    if (notDrawable.Count > 0)
                    {
                        text += " | not drawable: " + string.Join(", ", notDrawable.Select(kv => kv.Key + " x" + kv.Value));
                    }
                    if (noMaterial.Count > 0)
                    {
                        text += " | no material: " + string.Join(", ", noMaterial.Distinct().Take(24));
                    }

                    Renderer first = renderers[0];
                    string firstShader = first.sharedMaterial != null && first.sharedMaterial.shader != null
                        ? first.sharedMaterial.shader.name
                        : "(no shader)";
                    text += $" | first '{first.name}' layer {first.gameObject.layer}" +
                            $" enabled {first.enabled} active {first.gameObject.activeInHierarchy}" +
                            $" shader '{firstShader}'";
                    text += " | stage clips " + _stageClipReport;
                    text += " | effects " + _effectReport;
                    text += " | light " + _lightReport;
                }
            }
            return text;
        }

        /// <summary>
        /// Load the song's camera clip into the rig. The clip is named after the
        /// song; a longer "main_camera*" clip is the fallback, since the largest
        /// one is the actual camera take rather than a short adjustment.
        /// </summary>
        public bool PlayCamera(int musicId)
        {
            try
            {
                if (_rigRoot == null)
                {
                    BuildRig();
                }
                StopCamera();

                // StopCamera disables the MV camera so the free camera can take
                // over in character/card mode; starting a song needs it back.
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
                        .Where(c => c.name.StartsWith("main_camera"))
                        .OrderByDescending(c => c.length)
                        .FirstOrDefault();
                }
                if (_cameraClip == null)
                {
                    throw new InvalidOperationException($"no main_camera clip in '{bundleName}'");
                }

                if (_postProcess != null)
                {
                    _postProcess.LoadFromTimeline(bundle.LoadAllAssets<TimelineAsset>().FirstOrDefault());
                }

                // Manual update: the graph is evaluated from SampleCamera, so the
                // playable's own clock never advances behind the shared one.
                _graph = PlayableGraph.Create("ProSekCamera");
                _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                _cameraPlayable = AnimationClipPlayable.Create(_graph, _cameraClip);
                _cameraPlayable.SetApplyFootIK(false);
                _cameraPlayable.SetApplyPlayableIK(false);
                AnimationPlayableOutput.Create(_graph, "rig", _rigAnimator).SetSourcePlayable(_cameraPlayable);
                _graph.Play();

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

        /// <summary>
        /// Move everything to <paramref name="time"/>. This is the single clock:
        /// the camera graph, the stage clips, the effects, the lights and every
        /// sink (dancers, audio) are all positioned from here.
        /// </summary>
        public void SampleCamera(float time)
        {
            if (!_graph.IsValid() || !_cameraPlayable.IsValid() || _cameraClip == null)
            {
                return;
            }
            CameraTime = Mathf.Clamp(time, 0f, _cameraClip.length);
            _cameraPlayable.SetTime(CameraTime);
            _graph.Evaluate(0f);
            if (_camParam != null && _camParam.localPosition.z > 0.03f)
            {
                _camera.fieldOfView = Mathf.Clamp(_camParam.localPosition.z * 100f, 5f, 95f);
            }
            if (_postProcess != null)
            {
                _postProcess.Sample((float)CameraTime);
            }
            SampleStage((float)CameraTime);
            SampleEffects((float)CameraTime);
            SampleLights((float)CameraTime);
            for (int i = 0; i < _sinks.Count; i++)
            {
                _sinks[i].Sample((float)CameraTime);
            }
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
            if (IsPlaying)
            {
                Pause();
            }
            else
            {
                Play();
            }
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
                // Audio ended at the old time; the transport sink has to re-cue
                // it at the new one, exactly as it does for a manual seek.
                NotifyTransport();
            }
        }

        // ----------------------------------------------------------- rig binding

        /// <summary>
        /// Find which rig transforms the camera clip actually drives, by sampling at
        /// two times and comparing. The paths it reports are what
        /// <see cref="AttachCameraToBinding"/> parents the camera to, so the camera
        /// follows the authored motion instead of sitting still.
        /// </summary>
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

        /// <summary>Attach the render camera under the transform the clip drives.</summary>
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
        }
    }
}
