using System;
using System.Collections.Generic;
using System.Linq;
using ProSek.Core;
using Sekai.Core.Live;
using UnityEngine;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    internal sealed partial class StageCues
    {
        private sealed class Shot
        {
            public Transform Root, Lens, Parameters;
            public List<LivePvPlayer.TimedAnimClip> Takes;
            public double End;
        }

        private readonly Dictionary<int, Shot> _shots = new Dictionary<int, Shot>();
        private Camera _overridden;
        private Vector3 _position;
        private Quaternion _rotation;
        private float _fov, _focus;
        private Material _composite;

        // Keep timing metadata even when a conditional insert has no local visual payload.
        internal readonly List<(int child, double start, double end, bool camera)> Windows = new();

        internal static int ChildFor(int parent, int[] ids, int index, IEnumerable<int> indices)
        {
            if (ids == null || ids.Length == 0 || index < 0) return 0;
            var slots = indices.Distinct().ToArray();
            // Resolve the numbering from this track, never by arithmetic on a song or card ID.
            bool zero = slots.Contains(0), one = slots.Contains(ids.Length);
            if (zero == one || !slots.Contains(index) || slots.Any(n => n < 0 || n > ids.Length)) return 0;
            int slot = one ? index - 1 : index;
            int child = ids[slot];
            return child > 0 && child != parent && ids.Count(id => id == child) == 1 ? child : 0;
        }

        // Resolve only the declared child camera. Never play a second MV, load its sound,
        // or enable cameras/listeners from a prefab. The main cast/stage keep their clock.
        private Shot GetShot(int childId)
        {
            if (_loader == null || childId <= 0 || _musicId <= 0) return null;
            if (_shots.TryGetValue(childId, out Shot cached)) return cached;
            _shots.Add(childId, null);
            GameObject root = null;
            try
            {
                string path = PjskPaths.Timeline(childId, "camera");
                if (!_loader.Store.Exists(path) || !LivePvPlayer.IsDeclaredBranch(_musicId, childId,
                    _loader.LoadMvData(_musicId), _loader.LoadMvData(childId))) return null;
                AssetBundle bundle = _loader.LoadWithDependencies(path);
                TimelineAsset timeline = LivePvPlayer.LoadMainTimeline(bundle);
                var takes = ReadShotTakes(timeline, childId);
                if (!timeline)
                {
                    var raw = bundle.LoadAllAssets<AnimationClip>().FirstOrDefault(c => IsCamera(c, childId));
                    if (raw) takes.Add(new LivePvPlayer.TimedAnimClip(raw));
                }
                if (takes.Count == 0) return null;
                AnimationClip animation = takes[0].Clip;
                root = new GameObject("CutInRig") { hideFlags = HideFlags.HideAndDontSave };
                root.AddComponent<Animator>().cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var shot = new Shot { Root = root.transform, Takes = takes, End = takes.Max(c => c.End) };
                foreach (string candidate in LivePvPlayer.RigCandidates)
                {
                    Transform node = shot.Root;
                    foreach (string part in candidate.Split('/'))
                    {
                        Transform child = node.Find(part);
                        if (!child)
                        {
                            child = new GameObject(part).transform;
                            child.SetParent(node, false);
                        }
                        node = child;
                    }
                }
                shot.Lens = shot.Root.Find("mainCam");
                shot.Parameters = shot.Root.Find("mainCam/CamParam");
                if (!shot.Lens) return null;
                // An unsupported path must not replace the live camera with an origin shot.
                animation.SampleAnimation(root, animation.length * 0.5f);
                if (shot.Lens.position.sqrMagnitude < 1e-8f && Quaternion.Angle(shot.Lens.rotation, Quaternion.identity) < 0.01f)
                {
                    animation.SampleAnimation(root, 0);
                    if (shot.Lens.position.sqrMagnitude < 1e-8f && Quaternion.Angle(shot.Lens.rotation, Quaternion.identity) < 0.01f)
                        return null;
                }
                _shots[childId] = shot;
                return shot;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ProSek] Cut-in {childId}: {e.Message}");
                return null;
            }
            finally { if (root && _shots[childId] == null) DestroyOwned(root); }
        }

        private static bool IsCamera(AnimationClip clip, int child)
        {
            if (!clip || clip.length <= 0) return false;
            var key = LivePvPlayer.CameraKey(clip.name);
            return key == "maincamera" || key == $"maincamera{child:0000}" || key.StartsWith("maincamerapose", StringComparison.Ordinal);
        }

        internal static List<LivePvPlayer.TimedAnimClip> ReadShotTakes(TimelineAsset timeline, int child)
        {
            var result = new List<LivePvPlayer.TimedAnimClip>();
            void Read(TrackAsset track)
            {
                if (!track || track.mutedInHierarchy) return;
                string key = LivePvPlayer.CameraKey(track.name);
                if (key.Contains("subcam") || key.Contains("camerasub")) return;
                if (track is AnimationTrack t)
                    result.AddRange(LivePvPlayer.ReadAnimations(t).Where(c => IsCamera(c.Clip, child)));
                foreach (var nested in track.GetChildTracks()) Read(nested);
            }
            if (timeline) foreach (var track in timeline.GetRootTracks()) Read(track);
            result.Sort((a, b) => a.Start.CompareTo(b.Start));
            return result;
        }

        private static float Transition(float delta, float before, float after)
        {
            float duration = delta < 0 ? before : after;
            return duration > 0 ? Mathf.Clamp01(1 - Mathf.Abs(delta) / duration) : 0;
        }

        private void SampleShot(Cue cue, float t, ref Color transition)
        {
            CutInClip cut = (CutInClip)cue.Asset;
            float entry = Transition(t - (float)cue.Clip.start, cut.entryTransitionInDuration, cut.entryTransitionOutDuration);
            float exit = Transition(t - (float)cue.Clip.end, cut.exitTransitionInDuration, cut.exitTransitionOutDuration);
            if (Mathf.Max(entry, exit) > 0)
            {
                transition = entry >= exit ? cut.entryTransitionColor : cut.exitTransitionColor;
                transition.a *= Mathf.Max(entry, exit);
            }
            if (!cue.Active(t) || !_player || !_player.ActiveCamera || _overridden) return;
            Shot shot = cue.Shot;
            if (!shot.Lens) return;
            // Full-song child timelines share the parent clock; short camera takes are clip-local.
            double time = shot.End >= cue.Clip.end - 0.001 ? t : cue.Local(t);
            int index = LivePvPlayer.ActiveAnimation(shot.Takes, time);
            if (index < 0) return;
            var take = shot.Takes[index];
            if (!take.Clip) return;
            take.Clip.SampleAnimation(shot.Root.gameObject, (float)take.Local(time));
            _overridden = _player.ActiveCamera;
            _position = _overridden.transform.localPosition;
            _rotation = _overridden.transform.localRotation;
            _fov = _overridden.fieldOfView;
            _focus = _post ? _post.FocusDistance : 0;
            _overridden.transform.SetPositionAndRotation(shot.Lens.position, shot.Lens.rotation);
            if (shot.Parameters)
            {
                Vector3 lens = shot.Parameters.localPosition;
                float fov = Mathf.Abs(lens.z * 100f);
                if (fov < 4 || fov > 130) fov = Mathf.Abs(lens.x * 100f);
                if (fov >= 4 && fov <= 130) _overridden.fieldOfView = Mathf.Min(fov, 125);
                if (_post && shot.Parameters.localScale.x > 0.05f) _post.FocusDistance = shot.Parameters.localScale.x;
            }
        }

        private void RestoreShot()
        {
            if (_overridden)
            {
                _overridden.transform.localPosition = _position;
                _overridden.transform.localRotation = _rotation;
                _overridden.fieldOfView = _fov;
                if (_post) _post.FocusDistance = _focus;
            }
            _overridden = null;
        }

        private void Composite(HeightFogClip fog, float p, Color transition)
        {
            if (!_composite)
            {
                Shader shader = Resources.Load<Shader>("StageCues");
                if (!shader || !shader.isSupported) return;
                _composite = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            _composite.SetColor("_Transition", transition);
            _composite.SetVector("_DistanceRange", Vector4.zero);
            if (fog)
            {
                _composite.SetVector("_DistanceRange", new Vector4(fog.distanceStart?.Evaluate(p) ?? 0,
                    fog.distanceEnd?.Evaluate(p) ?? 0, fog.distanceColorDuo?.Evaluate(p) ?? 0, fog.fogIntensity?.Evaluate(p) ?? 0));
                _composite.SetVector("_HeightRange", new Vector4(fog.heightStart?.Evaluate(p) ?? 0,
                    fog.heightEnd?.Evaluate(p) ?? 0, fog.farDistanceHeight?.Evaluate(p) ?? 0, fog.farDistanceOffset?.Evaluate(p) ?? 0));
                Vector4 axis = Vector4.zero;
                axis[Mathf.Clamp(fog.axisMode?.param ?? 1, 0, 2)] = 1;
                axis.w = fog.fogMode?.param ?? 0;
                _composite.SetVector("_FogAxis", axis);
                _composite.SetColor("_NearColor", fog.distanceColorStart?.Evaluate(p) ?? Color.clear);
                _composite.SetColor("_FarColor", fog.distanceColorEnd?.Evaluate(p) ?? Color.clear);
                _composite.SetFloat("_LightIntensity", fog.lightIntensity?.Evaluate(p) ?? 0);
            }
            _post.StageComposite = _composite;
        }

        private static void DestroyOwned(Object value)
        {
            if (Application.isPlaying) Object.Destroy(value);
            else Object.DestroyImmediate(value);
        }

        private void ReleaseShots()
        {
            foreach (Shot shot in _shots.Values) if (shot != null && shot.Root) DestroyOwned(shot.Root.gameObject);
            _shots.Clear();
            Windows.Clear();
            if (_composite) DestroyOwned(_composite);
            _composite = null;
        }
    }
}
