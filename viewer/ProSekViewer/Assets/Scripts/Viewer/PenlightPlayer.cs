using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ProSek.Core;
using Sekai.Live;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    /// <summary>Owns one MV's penlight instance. The loader retains all bundle assets.</summary>
    internal sealed partial class PenlightPlayer
    {
        private const string Log = "[ProSek] Penlights";
        private readonly List<Material> _materials = new List<Material>();
        private readonly List<PenlightPlayerRig> _rigs = new List<PenlightPlayerRig>();
        private Renderer[] _renderers = Array.Empty<Renderer>();
        private GameObject _root;
        private PlayableGraph _graph;
        private Playable _clock;
        private double _end;
        private bool _visible = true;
        private int _musicId;

        public int ClipCount { get; private set; }

        // Do not disable the Animators: scrubbing while hidden must update the pose too.
        public bool Visible
        {
            get => _visible;
            set
            {
                _visible = value;
                foreach (Renderer renderer in _renderers)
                    if (renderer != null) renderer.forceRenderingOff = !value;
            }
        }

        public void Load(PjskBundleLoader loader, int musicId, bool remapShaders)
        {
            Clear();
            if (loader?.Store == null || musicId <= 0) return;
            _musicId = musicId;
            try
            {
                string path = PjskPaths.Timeline(musicId, "penlight");
                if (!loader.Store.Exists(path)) { Skip("no timeline bundle"); return; }
                TimelineAsset timeline = LivePvPlayer.LoadMainTimeline(loader.LoadWithDependencies(path));
                if (timeline == null || timeline.name.IndexOf("sample", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Skip("no main timeline");
                    return;
                }

                // A populated track hierarchy is NOT evidence of an audience. Many songs
                // have only empty motion/color tracks. Never play orphan .anim assets.
                var tracks = new List<AnimationTrack>();
                var labels = new List<AnimationTrack>();
                foreach (TrackAsset track in timeline.GetOutputTracks())
                {
                    if (!(track is AnimationTrack animation)) continue;
                    // Include empty slots when establishing the indexing convention,
                    // but never compile or count them as actual performances.
                    labels.Add(animation);
                    if (CountClips(animation) > 0) tracks.Add(animation);
                }
                if (tracks.Count == 0) { Skip("no unmuted animation"); return; }

                var data = loader.LoadMvData(musicId);
                if (!data) { Skip("no valid MV metadata"); return; }
                int id = data.stageInfo.penlightInfo.id;
                if (id <= 0) { Skip("no penlight ID"); return; }
                string modelPath = PjskPaths.Penlight(id);
                if (!loader.Store.Exists(modelPath)) { Skip($"model {id:0000} unavailable"); return; }
                GameObject prefab = FindPrefab(loader.LoadWithDependencies(modelPath), id);
                if (prefab == null) { Skip($"model {id:0000} has no unique prefab"); return; }

                _root = new GameObject($"ProSek_Penlights_{musicId:0000}");
                _root.SetActive(false);
                GameObject model = Object.Instantiate(prefab, _root.transform, false);
                model.name = prefab.name;
                model.SetActive(true);
                _renderers = model.GetComponentsInChildren<Renderer>(true);
                if (!HasGeometry(model)) { Skip($"model {id:0000} has no mesh"); return; }
                // Keep serialized bindings available for lookup, but let only the manual
                // graph write this instance, including during paused and reverse seeks.
                foreach (var director in model.GetComponentsInChildren<PlayableDirector>(true))
                {
                    director.playOnAwake = false;
                    director.enabled = false;
                }
                foreach (Animator animator in model.GetComponentsInChildren<Animator>(true))
                    animator.runtimeAnimatorController = null;
                foreach (Renderer renderer in _renderers)
                {
                    if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) continue;
                    ActivatePath(renderer.transform, model.transform);
                    renderer.enabled = true;
                    renderer.gameObject.layer = 0; // Viewer main camera, not the prop overlay.
                }
                Visible = _visible;
                PrepareMaterials(model, remapShaders);

                var keys = new PenlightPlayerRig.Keys(model);
                var bound = new Dictionary<TrackAsset, Animator>();
                var animated = new HashSet<GameObject>();
                var report = new StringBuilder();
                foreach (AnimationTrack track in tracks)
                {
                    GameObject target = keys.Resolve(track, labels);
                    if (report.Length < 700)
                        report.Append(track.name).Append("->").Append(target != null ? target.name : "?").Append(' ');
                    if (target == null || !target.transform.IsChildOf(model.transform)) continue;
                    animated.Add(target);
                    ActivatePath(target.transform, model.transform);
                    Animator animator = target.GetComponent<Animator>() ?? target.AddComponent<Animator>();
                    animator.enabled = true;
                    animator.fireEvents = false;
                    animator.applyRootMotion = false;
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    bound.Add(track, animator);
                }
                if (bound.Count == 0) { Skip($"no matching targets: {report}"); return; }

                foreach (PenlightParameter parameter in keys.Parameters)
                {
                    if (!parameter.TryGetComponent(out MeshRenderer renderer)) continue;
                    var rig = new PenlightPlayerRig();
                    _rigs.Add(rig);
                    // A track on one section must not replace a different rig's authored palette or pose.
                    bool motionBound = keys.MotionFor(parameter).Any(k => k && animated.Contains(k.gameObject));
                    bool colorBound = keys.ColorsFor(parameter).Any(k => k && animated.Contains(k.gameObject));
                    rig.Bind(parameter, renderer, keys, motionBound, colorBound);
                }
                _root.SetActive(true);
                _end = timeline.duration;
                if (!(_end > 0) || double.IsInfinity(_end)) { Skip("no timeline duration"); return; }
                int outputs = BuildGraph(bound);
                if (ClipCount == 0) { Skip("no playable outputs"); return; }
                int broken = PjskMaterialRemap.CountBrokenShaders(model, out int total);
                string message = $"{Log} mv={musicId:0000} model={id:0000} clips={ClipCount} " +
                    $"tracks={outputs}/{tracks.Count} motion={keys.Motion.Length} colors={keys.Colors.Length} " +
                    $"rigs={_rigs.Count} renderers={_renderers.Length} materials={total} unsupported={broken} " +
                    $"visible={Visible} bindings=[{report}]";
                if (broken > 0 || outputs != tracks.Count || _rigs.Count == 0) Debug.LogWarning(message);
                else Debug.Log(message);
                Sample(0f);
            }
            catch (Exception ex)
            {
                Clear();
                Debug.LogWarning($"{Log} mv={musicId:0000} load failed: {ex.Message}");
            }
        }

        private void Skip(string reason)
        {
            Debug.Log($"{Log} mv={_musicId:0000} clips=0 ({reason})");
            Clear();
        }

        private static int CountClips(AnimationTrack track)
        {
            if (track.mutedInHierarchy) return 0;
            int count = 0;
            if (!track.inClipMode)
            {
                if (Usable(track.infiniteClip)) ++count;
            }
            else
            {
                foreach (TimelineClip clip in track.GetClips())
                    if (clip.duration > 0 && Usable(clip.animationClip)) ++count;
            }
            foreach (TrackAsset child in track.GetChildTracks())
                if (child is AnimationTrack layer) count += CountClips(layer);
            return count;
        }

        private static bool Usable(AnimationClip clip) => clip != null && !clip.empty && !clip.legacy;

        private static bool HasGeometry(GameObject model)
        {
            foreach (MeshFilter filter in model.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh != null && filter.sharedMesh.vertexCount > 0 && filter.GetComponent<MeshRenderer>() != null)
                    return true;
            foreach (var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (skin.sharedMesh != null && skin.sharedMesh.vertexCount > 0) return true;
            return false;
        }

        private static GameObject FindPrefab(AssetBundle bundle, int id)
        {
            GameObject candidate = null;
            int count = 0;
            foreach (string name in bundle.GetAllAssetNames())
            {
                if (!name.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                var prefab = bundle.LoadAsset<GameObject>(name);
                if (prefab == null) continue;
                if (string.Equals(prefab.name, $"penlight_{id:0000}", StringComparison.OrdinalIgnoreCase)) return prefab;
                candidate = prefab;
                ++count;
            }
            if (count > 0) return count == 1 ? candidate : null;
            // Some bundles use an extensionless address, rather than a prefab path.
            foreach (GameObject root in bundle.LoadAllAssets<GameObject>())
            {
                if (root == null || root.transform.parent != null || !HasGeometry(root)) continue;
                candidate = root;
                ++count;
            }
            return count == 1 ? candidate : null;
        }

        private static void ActivatePath(Transform node, Transform model)
        {
            for (; node != null && node != model; node = node.parent)
                if (!node.gameObject.activeSelf) node.gameObject.SetActive(true);
        }

        private void PrepareMaterials(GameObject model, bool remap)
        {
            // Apply can also set UV flags on otherwise supported materials. Isolate
            // those writes, and remember replacements even if remapping fails partway.
            foreach (Renderer renderer in _renderers)
            {
                Material[] slots = renderer.sharedMaterials;
                for (int i = 0; i < slots.Length; ++i)
                {
                    if (slots[i] == null) continue;
                    slots[i] = new Material(slots[i]) { name = slots[i].name };
                    _materials.Add(slots[i]);
                }
                renderer.sharedMaterials = slots;
            }
            if (!remap) return;
            try { PjskMaterialRemap.Apply(model, character: false); }
            finally
            {
                foreach (Renderer renderer in _renderers)
                    foreach (Material material in renderer.sharedMaterials)
                        if (material != null && !_materials.Contains(material)) _materials.Add(material);
            }
        }

        private int BuildGraph(Dictionary<TrackAsset, Animator> targets)
        {
            _graph = PlayableGraph.Create("ProSekPenlights");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            // Compile just the bound animation outputs. Timeline supplies clip-in, time
            // scales, ease/blends, extrapolation, layers and infinite-clip evaluation.
            _clock = TimelinePlayable.Create(_graph, targets.Keys, _root, false, true);
            // Timeline converts duration to DiscreteTime during PrepareFrame; the
            // Playable default (double.MaxValue) is outside its representable range.
            _clock.SetDuration(_end);
            _clock.SetPropagateSetTime(true);
            // Timeline attaches the originating TrackAsset to each output. Graph port
            // numbers describe connections, not which key that track controls.
            if (_graph.GetOutputCount() != targets.Count || _clock.GetInputCount() != targets.Count)
                throw new InvalidOperationException("Unexpected penlight output count");
            var connected = new HashSet<TrackAsset>();
            for (int i = 0; i < targets.Count; ++i)
            {
                PlayableOutput output = _graph.GetOutput(i);
                if (!(output.GetReferenceObject() is AnimationTrack track) || !targets.TryGetValue(track, out var target) ||
                    !connected.Add(track) || !output.GetSourcePlayable().Equals(_clock))
                    throw new InvalidOperationException("Unexpected penlight output routing");
                var animation = (AnimationPlayableOutput)output;
                animation.SetTarget(target);
                ClipCount += CountClips(track);
            }
            _graph.Play();
            return targets.Count;
        }

        public void Sample(float time)
        {
            if (!_graph.IsValid() || float.IsNaN(time) || float.IsInfinity(time)) return;
            try
            {
                double t = Math.Max(0.0, time);
                _clock.SetTime(Math.Min(t, _end));
                _graph.Evaluate(0f);
                foreach (PenlightPlayerRig rig in _rigs) rig.Apply();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"{Log} mv={_musicId:0000} disabled at {time:F3}s: {ex.Message}");
                Clear();
            }
        }

        public void Clear()
        {
            if (_graph.IsValid()) _graph.Destroy();
            _graph = default;
            _clock = default;
            if (_root != null) _root.SetActive(false);
            foreach (var rig in _rigs) rig.Clear();
            _rigs.Clear();
            Release(_root);
            _root = null;
            foreach (Material material in _materials) Release(material);
            _materials.Clear();
            _renderers = Array.Empty<Renderer>();
            ClipCount = 0;
            _end = 0;
        }

        internal static void Release(Object owned)
        {
            if (owned == null) return;
#if UNITY_EDITOR
            if (!Application.isPlaying) { Object.DestroyImmediate(owned); return; }
#endif
            Object.Destroy(owned);
        }

#if UNITY_EDITOR
        [UnityEditor.MenuItem("Tools/ProSek/Test penlight sampling")]
        public static void TestSampling()
        {
            var player = new PenlightPlayer();
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var clip = new AnimationClip();
            AnimationTrack track = null;
            AnimationPlayableAsset asset = null;
            try
            {
                player._root = new GameObject("Penlight test") { hideFlags = HideFlags.HideAndDontSave };
                Animator target = player._root.AddComponent<Animator>();
                var renderer = player._root.AddComponent<MeshRenderer>();
                player._renderers = new Renderer[] { renderer };
                target.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                track = timeline.CreateTrack<AnimationTrack>(null, "Motion 1");
                if (CountClips(track) != 0 || Usable(clip)) throw new InvalidOperationException("Empty track accepted");
                UnityEditor.AnimationUtility.SetEditorCurve(clip,
                    UnityEditor.EditorCurveBinding.FloatCurve("", typeof(Transform), "m_LocalScale.x"),
                    AnimationCurve.Linear(0f, 1f, 2f, 3f));
                TimelineClip placement = track.CreateClip(clip);
                asset = placement.asset as AnimationPlayableAsset;
                placement.start = 2.0;
                placement.duration = 0.75;
                placement.clipIn = 0.25;
                placement.timeScale = 2;
                player._end = timeline.duration;
                player.BuildGraph(new Dictionary<TrackAsset, Animator> { [track] = target });
                player.Sample(2.5f);
                float later = target.transform.localScale.x;
                player.Visible = false;
                player.Sample(2.125f);
                if (!renderer.forceRenderingOff) throw new InvalidOperationException("Hide failed");
                player.Visible = true;
                if (renderer.forceRenderingOff) throw new InvalidOperationException("Show failed");
                if (player.ClipCount != 1 || Mathf.Abs(later - 2.25f) > 0.001f || Mathf.Abs(target.transform.localScale.x - 1.5f) > 0.001f)
                    throw new InvalidOperationException($"Seek mismatch: {later}, {target.transform.localScale.x}");
                player.Clear();
                player.Clear();
                if (player.ClipCount != 0 || player._graph.IsValid()) throw new InvalidOperationException("Clear failed");
                TestBindings();
                TestPoseBlend();
                Debug.Log(Log + " synthetic sampling passed");
            }
            finally
            {
                player.Clear();
                Release(asset);
                Release(track);
                Release(timeline);
                Release(clip);
            }
        }
#endif
    }
}
