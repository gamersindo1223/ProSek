using System;
using System.Collections.Generic;
using ProSek.Core;
using UnityEngine;
using UnityEngine.Timeline;
using Take = ProSek.Viewer.LivePvPlayer.TimedAnimClip;

namespace ProSek.Viewer
{
    /// <summary>Samples only the sub-camera animation and adjustment, on an isolated rig.</summary>
    internal sealed partial class MonitorFeedRig
    {
        // LiveMonitorManager.CreateSubCameraRenderTexture defaults and SubCameraResolution.
        private const int Custom = (int)Sekai.Core.SubCameraResolution.Custom;
        private const int None = (int)Sekai.Core.SubCameraResolution.None;
        internal int Width { get; private set; } = 256;
        internal int Height { get; private set; } = 128;
        internal bool Available { get; private set; } = true;
        internal bool ManyRequested { get; private set; }
        internal string Source { get; private set; } = "live fallback";

        // The player has no AnimationUtility.GetCurveBindings. Probe the *writes* on
        // an inactive hierarchy once per clip, rather than treating a non-zero value
        // at one arbitrary time as proof of a binding. Zero and identity are valid keys.
        [Flags]
        private enum Input
        {
            Pose = 1, Parameter = 2, Target = 4, Look = 8, LegacyLook = 16,
            Aim = 32, UseParameter = 64, Many = 128, Near = 256, Far = 512,
            Fov = 1024, Ortho = 2048, Size = 4096, LowerTarget = 8192, Focal = 16384, Focus = 32768
        }

        private sealed class Node
        {
            internal readonly Transform Pose, Parameter, Aim, Look, LegacyLook, LowerTarget;
            internal Node Head, Parent;
            internal readonly Sekai.Core.SubCamera Settings;
            internal readonly Camera Lens;
            internal Input Driven;

            internal Node(Transform pose, bool root = false)
            {
                Pose = pose;
                Lens = pose.gameObject.AddComponent<Camera>();
                Lens.enabled = false;
                Settings = pose.gameObject.AddComponent<Sekai.Core.SubCamera>();
                Settings.currentCamera = Lens;
                Settings.cameraParameter = Parameter = Child(pose, "CamParam");
                Settings.target = Aim = Child(pose, "Target");
                Look = Child(pose, "LookTarget");
                if (root) LegacyLook = Child(pose, "look_target");
                if (pose.name == "subCam")
                {
                    LowerTarget = Child(pose, "target");
                    Head = new Node(Child(pose, "Camera")) { Parent = this };
                }
            }

            internal Transform Target => (Driven & Input.LowerTarget) != 0 ? LowerTarget : (Driven & Input.Target) != 0 ? Aim :
                (Driven & Input.Look) != 0 ? Look : (Driven & Input.LegacyLook) != 0 ? LegacyLook : null;

            internal void ResetPose()
            {
                Reset(Pose);
                Reset(Parameter);
                Reset(Aim);
                Reset(Look);
                if (LegacyLook) Reset(LegacyLook);
                if (LowerTarget) Reset(LowerTarget);
                Driven = 0;
            }

            internal void Seed(bool alternate)
            {
                Vector3 p = alternate ? Vector3.one : Vector3.zero;
                Pose.localPosition = Parameter.localPosition = Aim.localPosition = Look.localPosition = p;
                if (LegacyLook) LegacyLook.localPosition = p;
                if (LowerTarget) LowerTarget.localPosition = p;
                Pose.localRotation = alternate ? Quaternion.Euler(15, 25, 35) : Quaternion.identity;
                Settings.activeTarget = Settings.useCameraParam = Settings.isRenderManyCharacter = alternate;
                Lens.nearClipPlane = alternate ? .5f : .25f;
                Lens.farClipPlane = alternate ? 500f : 1000f;
                Lens.focalLength = alternate ? 42f : 35f;
                Lens.focusDistance = alternate ? 7f : 4f;
                Lens.fieldOfView = alternate ? 45f : 60f;
                Lens.orthographic = alternate;
                Lens.orthographicSize = alternate ? 3f : 5f;
            }

            internal Input Writes(bool alternate)
            {
                Vector3 p = alternate ? Vector3.one : Vector3.zero;
                Input keys = 0;
                if (Pose.localPosition != p || Pose.localRotation != (alternate ? Quaternion.Euler(15, 25, 35) : Quaternion.identity)) keys |= Input.Pose;
                if (Parameter.localPosition != p) keys |= Input.Parameter;
                if (Aim.localPosition != p) keys |= Input.Target;
                if (LowerTarget && LowerTarget.localPosition != p) keys |= Input.LowerTarget;
                if (!Mathf.Approximately(Lens.focusDistance, alternate ? 7f : 4f)) keys |= Input.Focus;
                if (!Mathf.Approximately(Lens.focalLength, alternate ? 42f : 35f)) keys |= Input.Focal;
                if (Look.localPosition != p) keys |= Input.Look;
                if (LegacyLook && LegacyLook.localPosition != p) keys |= Input.LegacyLook;
                if (Settings.activeTarget != alternate) keys |= Input.Aim;
                if (Settings.useCameraParam != alternate) keys |= Input.UseParameter;
                if (Settings.isRenderManyCharacter != alternate) keys |= Input.Many;
                if (Lens.nearClipPlane != (alternate ? .5f : .25f)) keys |= Input.Near;
                if (Lens.farClipPlane != (alternate ? 500f : 1000f)) keys |= Input.Far;
                if (!Mathf.Approximately(Lens.fieldOfView, alternate ? 45f : 60f)) keys |= Input.Fov;
                if (Lens.orthographic != alternate) keys |= Input.Ortho;
                if (Lens.orthographicSize != (alternate ? 3f : 5f)) keys |= Input.Size;
                return keys;
            }
        }

        private sealed class Binding
        {
            internal Node Pose;
            internal readonly List<(Node node, Input keys)> Writes = new();
        }

        private readonly List<List<Take>> _tracks = new();
        private readonly List<Take> _adjustments = new(), _layers = new();
        private readonly List<Node> _nodes = new();
        private readonly Dictionary<AnimationClip, Binding> _bindings = new();
        private Node _rootNode;
        private Sekai.Core.SubCamera _providedSettings;
        private GameObject _container, _root;
        private Transform _provided, _providedParam;
        private Camera _providedCamera, _main;
        private bool _linked;
        private Sekai.Core.CameraAdjustment _adjustment;
        private CharacterPlayer _actors;
        private int _id;
        private bool _manyHint;
        private AnimationClip _reportedPose;

        internal void Bind(PjskBundleLoader loader, int musicId, Transform rigRoot, Camera main)
        {
            _id = musicId;
            _main = main;
            if (rigRoot)
            {
                int best = 0;
                foreach (var t in rigRoot.GetComponentsInChildren<Transform>(true))
                {
                    var settings = t.GetComponent<Sekai.Core.SubCamera>();
                    string name = Key(t.name);
                    if (!settings && name != "subcam" && name != "subcamera") continue;
                    // A controller on the common parent can explicitly reference a
                    // sibling camera. Never infer a lens from the main/prop branch.
                    bool linked = settings && settings.currentCamera;
                    if (!linked && main && (main.transform.IsChildOf(t) || t.IsChildOf(main.transform))) continue;
                    var camera = linked ? settings.currentCamera : t.GetComponentInChildren<Camera>(true);
                    if (camera && main && (camera == main || camera.transform.IsChildOf(main.transform))) continue;
                    int rank = linked ? 5 : settings ? (camera ? 4 : 3) : camera ? 2 : 1;
                    if (rank <= best) continue;
                    best = rank;
                    _linked = linked;
                    _providedSettings = settings;
                    _providedCamera = camera;
                    _provided = camera ? camera.transform : t;
                    _providedParam = _provided.Find("CamParam");
                }
                ManyRequested = _providedSettings && _providedSettings.isRenderManyCharacter;
            }
            if (loader != null && musicId > 0)
            {
                try
                {
                    var data = loader.LoadMvData(musicId);
                    if (data) Configure(data.cameraInfo);
                }
                catch (Exception ex) { Debug.LogWarning($"[ProSek] Monitor {musicId:0000} metadata: {ex.Message}"); }
                if (!Available) return;
                try
                {
                    string path = PjskPaths.Timeline(musicId, "camera");
                    if (loader.Store.Exists(path)) ReadTracks(loader.LoadWithDependencies(path));
                }
                catch (Exception ex) { Debug.LogWarning($"[ProSek] Monitor {musicId:0000} sub timeline: {ex.Message}"); }
            }
            if (_tracks.Count != 0 || _adjustments.Count != 0) CreateRig();
            Debug.Log($"[ProSek] Monitor {musicId:0000}: sub tracks={_tracks.Count}, adjustments={_adjustments.Count}, " +
                      $"rig={(_provided ? _provided.name : "none")}, target={Width}x{Height}");
        }

        private void Configure(Sekai.Core.CameraInfo info)
        {
            Available = info.useSubCamera && info.subCameraResolution != None;
            _manyHint = info.isRenderManyCharacter;
            ManyRequested |= _manyHint;
            if (info.subCameraResolution == Custom && info.subCameraCustomWidth > 0 && info.subCameraCustomHeight > 0)
            {
                int w = info.subCameraCustomWidth, h = info.subCameraCustomHeight;
                float limit = Mathf.Min(2048, SystemInfo.maxTextureSize);
                float scale = Mathf.Min(1f, limit / Mathf.Max(w, h));
                Width = Mathf.Max(1, Mathf.RoundToInt(w * scale));
                Height = Mathf.Max(1, Mathf.RoundToInt(h * scale));
            }
            Debug.Log($"[ProSek] Monitor {_id:0000}: useSubCamera={info.useSubCamera}, resolution={info.subCameraResolution}, " +
                      $"manyCharacter={info.isRenderManyCharacter}, available={Available}");
        }

        private static string Key(string text) => LivePvPlayer.CameraKey(text);
        private static bool IsSub(string key) => key.Contains("subcam") || key.Contains("camerasub") ||
            key.Contains("cameraadjustmentsub") || key.Contains("cameraabjustmentsub") ||
            (key.Contains("camera") && key.EndsWith("sub", StringComparison.Ordinal));
        private static bool IsAdjustment(string key) => key.Contains("adjust") || key.Contains("abjust");

        private void ReadTracks(AssetBundle bundle)
        {
            var timeline = LivePvPlayer.LoadMainTimeline(bundle);
            var seen = new HashSet<AnimationClip>();
            if (timeline)
                foreach (var track in timeline.GetRootTracks()) ReadTrack(track, string.Empty, seen);
            // Older camera bundles may carry loose animation clips instead of a usable
            // Timeline track. Do not resurrect assets belonging to muted tracks.
            _adjustments.Sort((a, b) => a.Start.CompareTo(b.Start));
            if (_tracks.Count != 0 && _adjustments.Count != 0) return;
            AnimationClip pose = null, adjustment = null;
            foreach (var clip in bundle.LoadAllAssets<AnimationClip>())
            {
                if (!clip || seen.Contains(clip)) continue;
                var key = Key(clip.name);
                if (!IsSub(key)) continue;
                if (IsAdjustment(key))
                {
                    if (!adjustment || clip.length > adjustment.length) adjustment = clip;
                }
                else if (!pose || clip.length > pose.length) pose = clip;
            }
            if (pose && _tracks.Count == 0) _tracks.Add(new List<Take> { new Take(pose) });
            if (adjustment && _adjustments.Count == 0) _adjustments.Add(new Take(adjustment));
        }

        // Include animation override layers as well as grouped output tracks.
        private void ReadTrack(TrackAsset track, string parent, HashSet<AnimationClip> seen)
        {
            if (!track) return;
            string name = parent + Key(track.name);
            if (track is AnimationTrack animation)
            {
                var channel = new List<Take>();
                foreach (var tc in animation.GetClips()) if (tc?.animationClip) seen.Add(tc.animationClip);
                if (animation.infiniteClip) seen.Add(animation.infiniteClip);
                if (!track.mutedInHierarchy)
                    foreach (var take in LivePvPlayer.ReadAnimations(animation))
                    {
                        string clip = Key(take.Clip.name), display = Key(take.Timing?.displayName);
                        if (!IsSub(name) && !IsSub(clip) && !IsSub(display)) continue;
                        if (IsAdjustment(name) || IsAdjustment(clip) || IsAdjustment(display)) _adjustments.Add(take);
                        else channel.Add(take);
                    }
                if (channel.Count != 0) _tracks.Add(channel);
            }
            foreach (var child in track.GetChildTracks()) ReadTrack(child, name, seen);
        }

        private void CreateRig()
        {
            _container = new GameObject("ProSek Monitor Rig") { hideFlags = HideFlags.HideAndDontSave };
            _container.SetActive(false); // even a Camera.enabled curve cannot start a rendering camera
            _root = Child(_container.transform, "Shot sampler").gameObject;
            // Player-format streamed clips need an Animator for their component bindings.
            _root.AddComponent<Animator>().cullingMode = AnimatorCullingMode.AlwaysAnimate;
            _adjustment = Child(_container.transform, "Adjustment sampler").gameObject.AddComponent<Sekai.Core.CameraAdjustment>();
            _adjustment.gameObject.AddComponent<Animator>().cullingMode = AnimatorCullingMode.AlwaysAnimate;
            // Some sub tracks reuse the mainCam/CamParam export hierarchy. Resolve
            // the actual sampled path instead of assuming the first candidate exists.
            foreach (string path in new[] { "subCam", "SubCam", "subCamera", "SubCamera", "sub_camera", "mainCam",
                         "Camera", "camera", "main_camera", "MainCamera", "CameraRoot", "camera_root" })
            {
                var node = new Node(Child(_root.transform, path));
                // Prefer the optical head over its moving parent. Its world pose includes both.
                if (node.Head != null) _nodes.Add(node.Head);
                _nodes.Add(node);
            }
            _rootNode = new Node(_root.transform, true);
            _nodes.Add(_rootNode);
        }

        private static Transform Child(Transform parent, string name)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        private static void Reset(Transform tr)
        {
            tr.localPosition = Vector3.zero;
            tr.localRotation = Quaternion.identity;
            tr.localScale = Vector3.one;
        }

        private Binding Resolve(AnimationClip clip)
        {
            if (_bindings.TryGetValue(clip, out var binding)) return binding;
            binding = new Binding();
            // Finish on the perspective baseline. A probe for an orthographic key
            // must not leave the lens in an unrelated mode for the actual sample.
            for (int pass = 1; pass >= 0; --pass)
            {
                foreach (var node in _nodes) node.Seed(pass != 0);
                clip.SampleAnimation(_root, 0f);
                foreach (var node in _nodes) node.Driven |= node.Writes(pass != 0);
            }
            foreach (var node in _nodes)
            {
                if (node.Driven != 0) binding.Writes.Add((node, node.Driven));
                if ((node.Driven & Input.Pose) != 0 && binding.Pose == null) binding.Pose = node;
                node.ResetPose();
            }
            if (binding.Writes.Count == 0)
                Debug.LogWarning($"[ProSek] Monitor {_id:0000}: no supported sub-camera binding for {clip.name}");
            _bindings.Add(clip, binding);
            return binding;
        }

        private void Evaluate(Take take, float time)
        {
            take.Clip.SampleAnimation(_root, (float)take.Local(time));
            foreach (var (node, keys) in _bindings[take.Clip].Writes) node.Driven |= keys;
        }

        // Resolve all active tracks before evaluating any of them. A lens, target or
        // controller track has its own clip-in, speed and holds; it is not a camera cut.
        private Take SampleTracks(float time, out Node view)
        {
            foreach (var node in _nodes) if (node.Driven != 0) node.ResetPose();
            _layers.Clear();
            Take shot = null;
            view = null;
            bool direct = false;
            foreach (var track in _tracks)
            {
                int index = LivePvPlayer.ActiveAnimation(track, time);
                if (index < 0) continue;
                var take = track[index];
                var binding = Resolve(take.Clip);
                if (binding.Pose == null)
                {
                    if (binding.Writes.Count != 0) _layers.Add(take);
                    continue;
                }
                bool inside = take.Timing == null || time >= take.Start && time <= take.End;
                if (shot != null && (direct != inside ? direct : take.Start < shot.Start)) continue;
                direct = inside;
                shot = take;
                view = binding.Pose;
            }
            if (shot != null) Evaluate(shot, time);
            foreach (var layer in _layers) Evaluate(layer, time);
            return shot;
        }

        internal void Sample(float time, Camera dest, PjskLiveMonitorUpdater owner)
        {
            var shot = SampleTracks(time, out var view);
            // A controller may switch its optical head without replacing the hierarchy.
            if (_linked)
            {
                var current = _providedSettings ? _providedSettings.currentCamera : null;
                if (current && _main && current.transform.IsChildOf(_main.transform)) current = null;
                if (_providedCamera != current)
                {
                    _providedCamera = current;
                    _provided = current ? current.transform : null;
                    _providedParam = _provided ? _provided.Find("CamParam") : null;
                    Source = "live fallback";
                }
            }
            Transform pose = view?.Pose ?? _provided;
            bool supplied = _provided && (!_providedSettings || _providedSettings.enabled);
            ManyRequested = _manyHint || supplied && _providedSettings && _providedSettings.isRenderManyCharacter;
            if (view == null && (!supplied || (!_providedSettings && !_providedCamera &&
                pose.localPosition == Vector3.zero && pose.localRotation == Quaternion.identity)))
            {
                Source = "live fallback";
                return; // Keep live framing when the timeline has no active viewpoint.
            }
            // A static supplied head may have only an animated lens/controller. Use
            // its matching binding path, without inventing a transform animation.
            if (view == null && _rootNode != null)
            {
                foreach (var candidate in _nodes)
                    if (candidate.Driven != 0 && (candidate.Pose.name == pose.name ||
                        _providedSettings && candidate.Pose.name == _providedSettings.name))
                    {
                        view = candidate;
                        break;
                    }
            }

            var settings = supplied ? _providedSettings : null;
            bool aim = settings && settings.activeTarget;
            bool useParam = !settings || settings.useCameraParam;
            Transform target = settings ? settings.target : null;
            Transform param = settings && settings.cameraParameter ? settings.cameraParameter : supplied ? _providedParam : null;
            // Explicit bindings at the selected pose take priority over root inputs.
            // An unrelated candidate's Target must never steer this shot.
            void ReadInputs(Node node)
            {
                if (node == null) return;
                if ((node.Driven & Input.Aim) != 0) aim = node.Settings.activeTarget;
                if ((node.Driven & Input.UseParameter) != 0) useParam = node.Settings.useCameraParam;
                if ((node.Driven & Input.Many) != 0) ManyRequested |= node.Settings.isRenderManyCharacter;
                if ((node.Driven & Input.Parameter) != 0) param = node.Parameter;
                if (node.Target) target = node.Target;
            }
            ReadInputs(_rootNode);
            if (view != _rootNode)
            {
                ReadInputs(view?.Parent);
                ReadInputs(view);
                ReadInputs(view?.Head);
            }
            if (!aim) target = null;

            float y = 0f;
            int adjust = LivePvPlayer.ActiveAnimation(_adjustments, time);
            if (adjust >= 0)
            {
                if (!_actors && owner) _actors = owner.GetComponent<CharacterPlayer>();
                y = SampleOffset(_adjustments[adjust], time);
            }
            Quaternion rotation = pose.rotation;
            Vector3 position = pose.position + Vector3.up * y;
            if (target)
            {
                // A rig-local aim moves with the adjustment; an external target does not.
                var direction = target.position - (_root && target.IsChildOf(_root.transform) ? pose.position : position);
                if (direction.sqrMagnitude > 1e-8f)
                {
                    var up = Mathf.Abs(Vector3.Dot(direction.normalized, pose.up)) > 0.999f ? pose.right : pose.up;
                    rotation = Quaternion.LookRotation(direction, up);
                }
            }
            dest.transform.SetPositionAndRotation(position, rotation);
            dest.ResetWorldToCameraMatrix();
            dest.usePhysicalProperties = supplied && _providedCamera && _providedCamera.usePhysicalProperties;
            dest.orthographic = supplied && _providedCamera && _providedCamera.orthographic;
            if (supplied && _providedCamera)
            {
                dest.cullingMask = _providedCamera.cullingMask;
                if (_providedCamera.clearFlags == CameraClearFlags.SolidColor) dest.backgroundColor = _providedCamera.backgroundColor;
                if (dest.usePhysicalProperties)
                {
                    dest.sensorSize = _providedCamera.sensorSize;
                    dest.lensShift = _providedCamera.lensShift;
                    dest.gateFit = _providedCamera.gateFit;
                    dest.focalLength = _providedCamera.focalLength;
                }
                else dest.fieldOfView = _providedCamera.fieldOfView;
                dest.orthographicSize = _providedCamera.orthographicSize;
                dest.nearClipPlane = _providedCamera.nearClipPlane;
                dest.farClipPlane = _providedCamera.farClipPlane;
            }
            ApplyOptics(dest, useParam ? param : null, view);
            dest.aspect = (float)Width / Height;
            dest.ResetProjectionMatrix(); // CopyFrom brought over the live camera's custom matrix.
            dest.ResetCullingMatrix();
            if (Source == "live fallback" || shot?.Clip != _reportedPose)
            {
                _reportedPose = shot?.Clip;
                Source = shot == null ? pose.name : $"{shot.Clip.name}/{pose.name}";
                Debug.Log($"[ProSek] Monitor {_id:0000}: sampled sub={Source}, t={time:F3}, yOffset={y:F3}, " +
                          $"target={(target ? target.name : "rotation")}, fov={dest.fieldOfView:F1}, aspect={dest.aspect:F3}");
            }
        }

        // Combine a parameter transform and actual Camera properties before validating
        // the clip pair. An explicit Camera curve overrides only the field it writes.
        private void ApplyOptics(Camera dest, Transform param, Node view)
        {
            float near = dest.nearClipPlane, far = dest.farClipPlane, fov = 0;
            if (param)
            {
                var p = param.localPosition;
                float angle = Mathf.Abs(p.z * 100f);
                if (!(angle >= 4f && angle <= 130f)) angle = Mathf.Abs(p.x * 100f);
                if (angle >= 4f && angle <= 130f) fov = Mathf.Min(angle, 125f);
                if (p.y > 0 && p.y < 100000f) far = p.y;
            }
            void ReadLens(Node node)
            {
                if (node == null) return;
                var lens = node.Lens;
                var keys = node.Driven;
                if ((keys & Input.Focus) != 0 && lens.focusDistance > 0f) dest.focusDistance = lens.focusDistance;
                if ((keys & Input.Focal) != 0 && lens.focalLength > 0f) dest.focalLength = lens.focalLength;
                if ((keys & Input.Ortho) != 0) dest.orthographic = lens.orthographic;
                if ((keys & Input.Size) != 0 && lens.orthographicSize > 0 && lens.orthographicSize < 100000f)
                    dest.orthographicSize = lens.orthographicSize;
                if ((keys & Input.Near) != 0 && lens.nearClipPlane > 0 && lens.nearClipPlane < 100000f) near = lens.nearClipPlane;
                if ((keys & Input.Far) != 0 && lens.farClipPlane > 0 && lens.farClipPlane < 100000f) far = lens.farClipPlane;
                if ((keys & Input.Fov) != 0 && lens.fieldOfView >= 4 && lens.fieldOfView <= 125) fov = lens.fieldOfView;
            }
            ReadLens(_rootNode);
            if (view != _rootNode)
            {
                ReadLens(view?.Parent);
                ReadLens(view);
                ReadLens(view?.Head);
            }
            if (far > near)
            {
                dest.farClipPlane = far;
                dest.nearClipPlane = near;
            }
            if (!dest.orthographic && fov > 0)
            {
                if (dest.usePhysicalProperties) dest.focalLength = Camera.FieldOfViewToFocalLength(fov, dest.sensorSize.y);
                else dest.fieldOfView = fov;
            }
        }

        private float SampleOffset(Take shot, float time)
        {
            if (!_actors || !_actors.HasMainActorMetrics) return 0f;
            _adjustment.enabled = true;
            _adjustment.target = _adjustment.secondTarget = -1;
            _adjustment.defaultHeight = _adjustment.secondDefaultHeight = 1.6f;
            _adjustment.targetLerp = 0f;
            shot.Clip.SampleAnimation(_adjustment.gameObject, (float)shot.Local(time));
            if (!_adjustment.enabled) return 0f;
            float second = _adjustment.secondDefaultHeight != 0 ? _adjustment.secondDefaultHeight : _adjustment.defaultHeight;
            return Mathf.Lerp(Offset(_adjustment.target, _adjustment.defaultHeight),
                              Offset(_adjustment.secondTarget, second), _adjustment.targetLerp);
        }

        private float Offset(int slot, float reference)
        {
            if (slot < 0 || reference <= 0.01f || !_actors.TryGetMainActorMetrics(slot, out float height, out float heel, out float original)) return 0f;
            ActorCues.AdjustMetrics(slot, ref height, ref heel);
            const float adjustmentHeight = 0.883f; // Same camera-height convention as LivePvPlayer.
            return height * (adjustmentHeight + heel) - reference * (adjustmentHeight + original);
        }

#if UNITY_EDITOR
        internal static void TestSampling(Camera dest, PjskLiveMonitorUpdater owner)
        {
            var rig = new MonitorFeedRig();
            var clip = new AnimationClip { name = "sub_camera_test", legacy = true };
            try
            {
                clip.SetCurve("subCam", typeof(Transform), "localPosition.z", AnimationCurve.Linear(0, -4, 2, -8));
                clip.SetCurve("subCam/CamParam", typeof(Transform), "localPosition.z", AnimationCurve.Linear(0, 0.3f, 2, 0.7f));
                clip.SetCurve("subCam/CamParam", typeof(Transform), "localPosition.y", AnimationCurve.Constant(0, 2, 70));
                rig._tracks.Add(new List<Take> { new Take(clip) });
                rig.CreateRig();
                rig.Sample(1.5f, dest, owner);
                if (!Mathf.Approximately(dest.transform.position.z, -7f) || !Mathf.Approximately(dest.fieldOfView, 60f) ||
                    !Mathf.Approximately(dest.aspect, 2f) || !Mathf.Approximately(dest.farClipPlane, 70f))
                    throw new InvalidOperationException("Sub-camera animation or lens");
                rig.Sample(0f, dest, owner);
                if (!Mathf.Approximately(dest.transform.position.z, -4f) || !Mathf.Approximately(dest.fieldOfView, 30f))
                    throw new InvalidOperationException("Sub-camera rewind");
            }
            finally { rig.Release(); PjskLiveMonitorUpdater.DestroyOwned(clip); }

            // A supplied camera may use an explicit target and orthographic projection,
            // rather than the animated CamParam convention or the main view's matrix.
            var fixture = new GameObject("Sub rig") { hideFlags = HideFlags.HideAndDontSave };
            var supplied = new MonitorFeedRig();
            try
            {
                var lens = Child(fixture.transform, "SubCamera").gameObject.AddComponent<Camera>();
                lens.enabled = false;
                lens.orthographic = true;
                lens.orthographicSize = 3f;
                lens.nearClipPlane = 0.4f;
                var settings = lens.gameObject.AddComponent<Sekai.Core.SubCamera>();
                settings.currentCamera = lens;
                settings.target = Child(fixture.transform, "Aim");
                settings.target.position = Vector3.right * 5f;
                settings.activeTarget = true;
                supplied.Bind(null, 0, fixture.transform, dest);
                dest.projectionMatrix = Matrix4x4.identity;
                supplied.Sample(0, dest, owner);
                if (Vector3.Dot(dest.transform.forward, Vector3.right) < 0.999f || !dest.orthographic ||
                    !Mathf.Approximately(dest.nearClipPlane, 0.4f) || !Mathf.Approximately(dest.projectionMatrix.m00, 1f / 6f))
                    throw new InvalidOperationException("Sub-camera target, ortho lens or aspect");
            }
            finally { supplied.Release(); PjskLiveMonitorUpdater.DestroyOwned(fixture); }
        }
#endif

        internal void Release()
        {
            PjskLiveMonitorUpdater.DestroyOwned(_container);
            _root = _container = null;
            _tracks.Clear();
            _layers.Clear();
            _adjustments.Clear();
            _bindings.Clear();
            _nodes.Clear();
            _rootNode = null;
            _provided = _providedParam = null;
            _providedSettings = null;
            _providedCamera = _main = null;
            _linked = false;
            _reportedPose = null;
            _adjustment = null;
            _actors = null;
            _manyHint = ManyRequested = false;
            Source = "live fallback";
        }
    }
}
