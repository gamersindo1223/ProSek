using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace ProSek.Viewer
{
    public partial class LivePvPlayer
    {
        // The song clock is shared. Only the clip players see local time. Track.duration
        // initializes Unity Timeline's pre/post-extrapolation ranges on deserialized clips.
        internal sealed class TimedAnimClip
        {
            internal readonly AnimationClip Clip;
            internal readonly TimelineClip Timing;
            internal AnimationClipPlayable Playable;
            internal double Start => Timing?.start ?? 0;
            internal double End => Timing?.end ?? Clip.length;

            internal TimedAnimClip(AnimationClip clip, TimelineClip timing = null)
            {
                Clip = clip;
                Timing = timing;
            }

            internal double Local(double time)
            {
                double position = Timing?.ToLocalTime(time) ?? time;
                float length = Clip.length;
                if (length <= 0) return 0;
                if (Timing?.asset is AnimationPlayableAsset animation &&
                    (animation.loop == AnimationPlayableAsset.LoopMode.On ||
                     (animation.loop == AnimationPlayableAsset.LoopMode.UseSourceAsset && Clip.isLooping)))
                    return position - Math.Floor(position / length) * length;
                return Math.Max(0, Math.Min(position, length));
            }
        }

        internal static List<TimedAnimClip> ReadAnimations(AnimationTrack track)
        {
            _ = track.duration;
            var result = track.GetClips().Where(c => c.animationClip && c.duration > 0)
                .OrderBy(c => c.start).Select(c => new TimedAnimClip(c.animationClip, c)).ToList();
            if (result.Count == 0 && track.infiniteClip) result.Add(new TimedAnimClip(track.infiniteClip));
            return result;
        }

        // At a shared edge the incoming clip wins, even if the outgoing clip has a hold.
        internal static int ActiveAnimation(List<TimedAnimClip> clips, double time)
        {
            int extrapolated = -1;
            for (int i = clips.Count - 1; i >= 0; --i)
            {
                var c = clips[i];
                if (c.Timing == null || (time >= c.Start && time <= c.End)) return i;
                if (extrapolated < 0 && c.Timing.IsExtrapolatedTime(time)) extrapolated = i;
            }
            return extrapolated;
        }

        private sealed class ClipChannel
        {
            internal readonly List<TimedAnimClip> Clips = new();
            internal AnimationMixerPlayable Mixer;
            internal AnimationClip First => Clips.Count == 0 ? null : Clips[0].Clip;
            internal void Clear() { Clips.Clear(); Mixer = default; }

            internal void Connect(PlayableGraph graph)
            {
                Mixer = AnimationMixerPlayable.Create(graph, Clips.Count);
                for (int i = 0; i < Clips.Count; ++i)
                {
                    var c = Clips[i];
                    c.Playable = AnimationClipPlayable.Create(graph, c.Clip);
                    c.Playable.SetApplyFootIK(false);
                    c.Playable.SetApplyPlayableIK(false);
                    graph.Connect(c.Playable, 0, Mixer, i);
                    Mixer.SetInputWeight(i, i == 0 ? 1 : 0);
                }
            }

            internal bool Sample(double time, bool holdPose = false)
            {
                int active = ActiveAnimation(Clips, time);
                // Keep a stable shot in any intentional blank between director takes.
                // Do not apply this fallback to adjustment, lens, lighting or stage layers.
                if (active < 0 && holdPose)
                {
                    active = Clips.Count - 1;
                    while (active > 0 && time < Clips[active].Start) --active;
                    time = Math.Max(Clips[active].Start, Math.Min(Clips[active].End, time));
                }
                for (int i = 0; i < Clips.Count; ++i)
                {
                    Mixer.SetInputWeight(i, i == active ? 1 : 0);
                    if (i == active) Clips[i].Playable.SetTime(Clips[i].Local(time));
                }
                return active >= 0;
            }
        }

        private readonly ClipChannel _director = new(), _adjustment = new();
        private readonly List<TimedAnimClip> _lensClips = new();
        private readonly List<ClipChannel> _lightChannels = new();
        private float _performanceEnd;
        private bool _adjustmentActive;
        private GameObject _lensRoot;
        private Camera[] _lensTargets;
        internal string DirectorSummary { get; private set; }

        internal static string CameraKey(string name) => (name ?? "").Replace("_", "").Replace(" ", "")
            .Replace("-", "").ToLowerInvariant();

        private void BindDirector(TimelineAsset timeline, AnimationClip[] assets, int id)
        {
            ClearDirector();
            var claimed = new HashSet<AnimationClip>();
            var poses = new List<TimedAnimClip>();
            var adjustments = new List<TimedAnimClip>();
            string suffix = id.ToString("0000", System.Globalization.CultureInfo.InvariantCulture);
            string poseKey = "maincamera" + suffix;
            bool IsAdjustment(string key) => key == "cameraadjustment" + suffix || key == "cameraabjustment" + suffix;
            void Visit(TrackAsset track, bool main, bool sub)
            {
                if (!track) return;
                string key = CameraKey(track.name);
                sub |= key.Contains("subcam") || key.Contains("camerasub");
                main |= key.StartsWith("maincamera", StringComparison.Ordinal) || key == "maincam";
                if (track is AnimationTrack anim)
                {
                    foreach (var c in ReadAnimations(anim))
                    {
                        claimed.Add(c.Clip); // never resurrect a muted or sub-camera clip via the file fallback
                        string name = CameraKey(c.Clip.name);
                        if (track.mutedInHierarchy || sub || name.Contains("sub")) continue;
                        bool adjust = name.StartsWith("cameraadjustment", StringComparison.Ordinal) ||
                            name.StartsWith("cameraabjustment", StringComparison.Ordinal) ||
                            key.StartsWith("cameraadjustment", StringComparison.Ordinal) || key.StartsWith("cameraabjustment", StringComparison.Ordinal);
                        if (main && name.StartsWith("maincameranear", StringComparison.Ordinal)) _lensClips.Add(c);
                        else if (main && adjust) _adjustment.Clips.Add(c);
                        else if (main && (name == poseKey || name == "maincamera" || name.StartsWith("maincamerapose", StringComparison.Ordinal)))
                            _director.Clips.Add(c);
                        else if (IsAdjustment(name)) adjustments.Add(c);
                        else if (name == poseKey) poses.Add(c);
                    }
                }
                foreach (var child in track.GetChildTracks()) Visit(child, main, sub);
            }
            if (timeline) foreach (var track in timeline.GetRootTracks()) Visit(track, false, false);
            if (_director.Clips.Count == 0) _director.Clips.AddRange(poses);
            if (_adjustment.Clips.Count == 0) _adjustment.Clips.AddRange(adjustments);
            AnimationClip Unbound(string key) => assets.FirstOrDefault(c => c && !claimed.Contains(c) && CameraKey(c.name) == key);
            if (_director.Clips.Count == 0)
            {
                var pose = Unbound(poseKey) ?? Unbound("maincamera");
                if (!pose) throw new InvalidOperationException($"No active main camera for {suffix}");
                _director.Clips.Add(new TimedAnimClip(pose));
            }
            if (_adjustment.Clips.Count == 0)
            {
                var adjustment = Unbound("cameraadjustment" + suffix) ?? Unbound("cameraabjustment" + suffix);
                if (adjustment) _adjustment.Clips.Add(new TimedAnimClip(adjustment));
            }
            _director.Clips.Sort((a,b) => a.Start.CompareTo(b.Start));
            _adjustment.Clips.Sort((a,b) => a.Start.CompareTo(b.Start));
            _lensClips.Sort((a,b) => a.Start.CompareTo(b.Start));
            _cameraClip = _director.First;
            _cameraAdjustClip = _adjustment.First;
            // Stage, light and sub-camera timelines often have long unused tails. Only an
            // explicit director duration overrides the authored end of the main pose track.
            bool fixedEnd = timeline && timeline.durationMode == TimelineAsset.DurationMode.FixedLength && timeline.duration > 0;
            double end = fixedEnd ? timeline.duration : _director.Clips.Max(c => c.End);
            if (double.IsNaN(end) || double.IsInfinity(end) || end <= 0 || end > float.MaxValue)
                throw new InvalidOperationException("Invalid camera performance duration");
            _performanceEnd = (float)end;
            DirectorSummary = $"{_cameraClip.name} · {(_cameraAdjustClip ? _cameraAdjustClip.name : "no adjustment")}\n" +
                $"{(fixedEnd ? "Fixed" : _director.Clips[0].Timing == null ? "Raw" : "Director")} end {end:F3}s · source {_cameraClip.length:F3}s";
            Debug.Log($"[ProSek] {suffix} main: {DirectorSummary.Replace('\n', ' ')}; start={_director.Clips[0].Start:F4}, " +
                $"adjustStart={_adjustment.Clips.FirstOrDefault()?.Start:F4}, lens={_lensClips.Count}");
        }

        private void ClearDirector()
        {
            _director.Clear();
            _adjustment.Clear();
            _lensClips.Clear();
            _performanceEnd = 0;
            _adjustmentActive = false;
            DirectorSummary = null;
            if (_lensRoot)
            {
                if (Application.isPlaying) Destroy(_lensRoot); else DestroyImmediate(_lensRoot);
            }
            _lensRoot = null;
            _lensTargets = null;
        }

        // A separately bound Camera curve is not necessarily a near plane. Sample onto
        // inert cameras and transfer only valid optical properties actually written.
        private void SampleLens(float time)
        {
            if (_lensClips.Count == 0) return;
            int index = ActiveAnimation(_lensClips, time);
            if (index < 0) return;
            if (!_lensRoot)
            {
                _lensRoot = new GameObject("Lens sampler") { hideFlags = HideFlags.HideAndDontSave };
                _lensRoot.SetActive(false);
                _lensRoot.AddComponent<Animator>().cullingMode = AnimatorCullingMode.AlwaysAnimate;
                // 0729's optics are bound to a Camera below mainCam, not CamParam or the rig root.
                foreach (string path in RigCandidates.Append("mainCam/Camera"))
                {
                    Transform node = _lensRoot.transform;
                    foreach (string part in path.Split('/'))
                    {
                        var existing = node.Find(part);
                        if (!existing)
                        {
                            existing = new GameObject(part).transform;
                            existing.SetParent(node, false);
                        }
                        node = existing;
                    }
                }
                _lensTargets = _lensRoot.GetComponentsInChildren<Transform>(true).Select(t => t.gameObject.AddComponent<Camera>()).ToArray();
                foreach (var target in _lensTargets) target.enabled = false;
            }
            foreach (var target in _lensTargets)
            {
                target.nearClipPlane = _camera.nearClipPlane;
                target.farClipPlane = _camera.farClipPlane;
                target.fieldOfView = _camera.fieldOfView;
            }
            var c = _lensClips[index];
            c.Clip.SampleAnimation(_lensRoot, (float)c.Local(time));
            float near = _camera.nearClipPlane, far = _camera.farClipPlane, fov = _camera.fieldOfView;
            foreach (var target in _lensTargets)
            {
                if (target.farClipPlane != far && target.farClipPlane > near && target.farClipPlane < 100000) _camera.farClipPlane = target.farClipPlane;
                if (target.nearClipPlane != near && target.nearClipPlane > 0 && target.nearClipPlane < _camera.farClipPlane) _camera.nearClipPlane = target.nearClipPlane;
                if (target.fieldOfView != fov && target.fieldOfView >= 4 && target.fieldOfView <= 125) _camera.fieldOfView = target.fieldOfView;
            }
        }
    }
}
