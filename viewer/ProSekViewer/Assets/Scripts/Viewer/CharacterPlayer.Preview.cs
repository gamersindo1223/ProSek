using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class CharacterPlayer
    {
        // Capture once, outside pose and physics ownership. Switching to a clip that
        // doesn't animate the face or root must release the previous take's values.
        private sealed class PreviewActor
        {
            internal readonly ActorState State;
            readonly (Transform node, Vector3 pos, Quaternion rot, Vector3 scale)[] _nodes;
            readonly (SkinnedMeshRenderer mesh, float[] weights)[] _faces;
            readonly bool _rootMotion;
            readonly AnimatorCullingMode _culling;

            internal PreviewActor(GameObject root)
            {
                var animator = root.GetComponent<Animator>() ?? root.GetComponentInChildren<Animator>(true);
                State = new ActorState { Root = root, Animator = animator };
                if (animator) { _rootMotion = animator.applyRootMotion; _culling = animator.cullingMode; }
                _nodes = root.GetComponentsInChildren<Transform>(true)
                    .Select(t => (t, t.localPosition, t.localRotation, t.localScale)).ToArray();
                _faces = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(s => s.sharedMesh && s.sharedMesh.blendShapeCount > 0)
                    .Select(s => (s, Enumerable.Range(0, s.sharedMesh.blendShapeCount).Select(s.GetBlendShapeWeight).ToArray())).ToArray();
            }

            internal void Restore(bool release)
            {
                if (release && State.Animator)
                {
                    State.Animator.applyRootMotion = _rootMotion;
                    State.Animator.cullingMode = _culling;
                }
                foreach (var (t, p, q, s) in _nodes)
                {
                    if (!t) continue;
                    t.SetLocalPositionAndRotation(p, q);
                    t.localScale = s;
                }
                foreach (var (mesh, weights) in _faces)
                    if (mesh && mesh.sharedMesh)
                        for (int i = 0; i < weights.Length && i < mesh.sharedMesh.blendShapeCount; ++i)
                            mesh.SetBlendShapeWeight(i, weights[i]);
            }
        }

        readonly List<PreviewActor> _previewActors = new();
        readonly TrackLayer _previewShots = new();
        internal ModelCast.Pick PreviewImport => _standaloneMode && _imports.Count != 0 && _imports[0] ? _imports[0].Source : null;

        internal int RebindPreview(int id, ModelCast wardrobe, ModelCast.Pick pick)
        {
            var clips = _availableClips.ToArray();
            var sets = _motionSets.ToArray();
            var set = CurrentMotionSet;
            int selected = _selectedClipIndex;
            float time = StandaloneTime;
            bool playing = StandalonePlaying;
            var camera = _motionCamera;
            return Studio.Reload(this, () =>
            {
                int count = LoadDancers(0, new[] { id }, false, wardrobe, pick);
                _availableClips.AddRange(clips);
                _motionSets.AddRange(sets);
                if (count > 0 && selected >= 0 && selected < clips.Length && clips[selected])
                {
                    SelectPreview(selected, set);
                    SeekStandalone(time);
                    StandalonePlaying = playing;
                    if (camera) SetMotionCamera(camera);
                }
                return count;
            });
        }

        internal void SelectMotionSet(MotionSet set)
        {
            if (set != null && _motionSets.Contains(set)) SelectPreview(_availableClips.IndexOf(set.Parts[0].Clip), set);
        }

        internal void SelectCompanion(MotionSet set, MotionChoice choice, int selection)
        {
            // IMGUI defers changes until after layout. A reload or Single selection
            // may already have retired this set; never resurrect its old graph.
            if (set == null || set != CurrentMotionSet || !set.Choices.Contains(choice) ||
                selection < MotionChoice.Off || selection >= choice.Options.Length || choice.Selection == selection) return;
            choice.Selection = selection;
            set.Resolve();
            SelectMotionSet(set); // same body: release old channels, retain pause, time and camera when available
        }

        private void SelectPreview(int index, MotionSet set)
        {
            if (index < 0 || index >= _availableClips.Count || !_availableClips[index]) return;
            bool same = _standaloneMode && _motion == _availableClips[index] && _previewActors.Count != 0;
            float time = same ? StandaloneTime : 0f;
            bool play = !same || StandalonePlaying;
            var camera = _motionCamera;
            Studio.BeforeSample();
            Springs.BeforeSample();
            DestroyGraphs();
            _actors.Clear();
            _actorByKey.Clear();
            _selectedClipIndex = index;
            _motion = _availableClips[index];
            CurrentMotionSet = set;
            _standaloneMode = true;
            var parts = set?.Parts ?? new List<MotionPart> { new MotionPart { Role = MotionRole.Body, Clip = _motion } };
            var layers = parts.OrderBy(p => p.Role).ThenBy(p => p.Timing?.start ?? 0)
                .GroupBy(p => (p.Role, p.Track, loose: p.Track ? null : p.Clip)).ToArray();
            foreach (var part in parts.Where(p => p.Role == MotionRole.Camera).OrderBy(p => p.Timing?.start ?? 0))
                _previewShots.Clips.Add(new TimedAnimClip { Clip = part.Clip, Timing = part.Timing });
            foreach (var dancer in _dancers)
            {
                if (!dancer) continue;
                var preview = new PreviewActor(dancer);
                _previewActors.Add(preview);
                var actor = preview.State;
                foreach (var group in layers)
                {
                    var role = group.Key.Role;
                    if (role == MotionRole.Camera) continue;
                    // Playables don't apply transform curves on the animator root;
                    // position tracks need direct sampling for those and Position/*.
                    var layer = new TrackLayer { Role = role, Direct = role == MotionRole.Position ||
                        !actor.Animator || group.Any(part => part.Clip.legacy) };
                    foreach (var part in group)
                        layer.Clips.Add(new TimedAnimClip { Clip = part.Clip, Timing = part.Timing });
                    actor.Layers.Add(layer);
                }
                ConnectActorLayers(actor);
            }
            SeekStandalone(time);
            StandalonePlaying = play && _previewActors.Count != 0;
            if (camera && _previewShots.Clips.Count != 0) SetMotionCamera(camera);
        }

        private void SamplePreview(float time)
        {
            foreach (var preview in _previewActors)
            {
                var actor = preview.State;
                if (!actor.Root) continue;
                // Clear direct curves when entering a gap; the graph then rewrites
                // all animated channels for this frame, including on backward seeks.
                bool changed = false;
                foreach (var layer in actor.Layers)
                {
                    if (!layer.Direct) continue;
                    int active = layer.DirectIndex(time);
                    changed |= layer.PreviousDirect >= 0 && active != layer.PreviousDirect;
                    layer.PreviousDirect = active;
                }
                if (changed) preview.Restore(false);
                SampleActorLayers(actor, time);
                foreach (var layer in actor.Layers)
                {
                    if (layer.PreviousDirect < 0) continue;
                    var item = layer.Clips[layer.PreviousDirect];
                    item.Clip.SampleAnimation(actor.Root, (float)item.Local(time));
                }
            }
            if (_motionCamera) SampleMotionCamera(time);
        }

        private void ClearPreview()
        {
            StopMotionCamera();
            foreach (var preview in _previewActors) preview.Restore(true);
            _previewActors.Clear();
            _previewShots.Clips.Clear();
            CurrentMotionSet = null;
        }

        Camera _motionCamera;
        Vector3 _cameraPosition;
        Quaternion _cameraRotation;
        float _cameraFov;
        GameObject _shotRig;
        readonly List<(Transform pose, Transform param, Camera lens)> _shotNodes = new();
        internal bool MotionCameraActive => _motionCamera;
        internal bool HasMotionShot { get; private set; }

        internal void SetMotionCamera(Camera camera)
        {
            StopMotionCamera();
            if (!camera || _previewShots.Clips.Count == 0) return;
            _motionCamera = camera;
            _cameraPosition = camera.transform.position;
            _cameraRotation = camera.transform.rotation;
            _cameraFov = camera.fieldOfView;
            // Never sample arbitrary clip properties on the viewer's real camera.
            _shotRig = new GameObject("Motion preview camera") { hideFlags = HideFlags.HideAndDontSave };
            _shotRig.SetActive(false);
            _shotRig.AddComponent<Animator>().cullingMode = AnimatorCullingMode.AlwaysAnimate;
            void Add(Transform node)
            {
                var param = new GameObject("CamParam").transform;
                param.SetParent(node, false);
                var lens = node.gameObject.AddComponent<Camera>();
                lens.enabled = false;
                _shotNodes.Add((node, param, lens));
            }
            foreach (string path in LivePvPlayer.RigCandidates)
            {
                if (path.Contains("/") || path.IndexOf("cam", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var t = new GameObject(path).transform;
                t.SetParent(_shotRig.transform, false);
                Add(t);
            }
            Add(_shotRig.transform);
            SampleMotionCamera(StandaloneTime);
        }

        private void SampleMotionCamera(float time)
        {
            int active = _previewShots.Active(time);
            HasMotionShot = false;
            if (active >= 0)
            {
                var item = _previewShots.Clips[active];
                foreach (var (pose, param, lens) in _shotNodes)
                {
                    pose.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                    param.localPosition = Vector3.zero;
                    lens.fieldOfView = _cameraFov;
                }
                item.Clip.SampleAnimation(_shotRig, (float)item.Local(time));
                foreach (var (pose, param, lens) in _shotNodes)
                {
                    bool moved = pose.localPosition != Vector3.zero || pose.localRotation != Quaternion.identity;
                    float fov = Mathf.Abs(param.localPosition.z) * 100f;
                    if (fov < 4 || fov > 130) fov = Mathf.Abs(param.localPosition.x) * 100f;
                    if (fov < 4 || fov > 130) fov = lens.fieldOfView;
                    if (!moved && Mathf.Approximately(fov, _cameraFov)) continue;
                    if (moved) _motionCamera.transform.SetPositionAndRotation(pose.position, pose.rotation);
                    else _motionCamera.transform.SetPositionAndRotation(_cameraPosition, _cameraRotation);
                    _motionCamera.fieldOfView = Mathf.Clamp(fov, 4f, 125f);
                    HasMotionShot = true;
                    return;
                }
            }
            RestoreMotionCamera();
        }

        private void RestoreMotionCamera()
        {
            if (!_motionCamera) return;
            _motionCamera.transform.SetPositionAndRotation(_cameraPosition, _cameraRotation);
            _motionCamera.fieldOfView = _cameraFov;
        }

        internal void StopMotionCamera()
        {
            RestoreMotionCamera();
            _motionCamera = null;
            HasMotionShot = false;
            _shotNodes.Clear();
            if (!_shotRig) return;
            if (Application.isPlaying) Destroy(_shotRig); else DestroyImmediate(_shotRig);
            _shotRig = null;
        }

        private void OnDisable() => StopMotionCamera();
    }
}
