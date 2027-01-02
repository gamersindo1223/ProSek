using System;
using ProSek.Core;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class LivePvPlayer
    {
        private float _playbackRate = 1f;
        public float PlaybackRate
        {
            get => _playbackRate;
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value)) return;
                _playbackRate = Mathf.Clamp(value, 0.25f, 2f);
                foreach (var sink in _sinks)
                    if (sink is IPvRateSink rate) rate.PlaybackRate = _playbackRate;
            }
        }

        public float FrameRate => _cameraClip && _cameraClip.frameRate > 0f ? _cameraClip.frameRate : 60f;
        public float StartTime => CameraDuration > DefaultMvStartTime + 2f ? DefaultMvStartTime : 0f;
        public int Frame => (int)Math.Round(CameraTime * FrameRate);

        public void StepFrame(int direction)
        {
            if (!IsLoaded || direction == 0) return;
            IsPlaying = false;
            // Snap towards the next frame boundary, so the first step never skips a frame
            // when the user paused in between two authored samples.
            double frame = CameraTime * FrameRate;
            double nearest = Math.Round(frame);
            // Float clip time has a larger ULP at the end of long, high-FPS clips.
            if (Math.Abs(frame - nearest) < Math.Max(.001, frame * 6e-8)) frame = nearest;
            double target = direction > 0 ? Math.Floor(frame) + 1 : Math.Ceiling(frame) - 1;
            Seek((float)(target / FrameRate));
        }

        // Keep one physical camera for the viewport, recording, reflections, post FX and
        // stage screens. Only override its pose after evaluating the directed shot.
        private Pose _directedLocal, _manualWorld;
        private float _directedLens, _manualLens;
        private bool _overrideApplied;
        public bool FreeView { get; private set; }

        public void SetFreeView(bool enabled)
        {
            if (!IsLoaded || !_camera || FreeView == enabled) return;
            RestoreDirectedView();
            FreeView = enabled;
            if (enabled)
            {
                Transform tr = _camera.transform;
                _manualWorld = new Pose(tr.position, tr.rotation);
                _manualLens = _camera.fieldOfView;
                ApplyViewerCamera();
            }
            UpdatePresentation();
        }

        public void SetViewPose(Vector3 position, Quaternion rotation, float fov)
        {
            if (!FreeView || !_camera) return;
            _manualWorld = new Pose(position, rotation);
            _manualLens = Mathf.Clamp(fov, 4f, 125f);
            ApplyViewerCamera();
            // Playing MVs update feeds on the next sample. Paused ones have no tick.
            if (!IsPlaying) UpdatePresentation();
        }

        private void RestoreDirectedView()
        {
            if (!_overrideApplied) return;
            _overrideApplied = false;
            if (!_camera) return;
            Transform tr = _camera.transform;
            tr.localPosition = _directedLocal.position;
            tr.localRotation = _directedLocal.rotation;
            _camera.fieldOfView = _directedLens;
        }

        private void ApplyViewerCamera()
        {
            if (!FreeView || !_camera) return;
            Transform tr = _camera.transform;
            if (!_overrideApplied)
            {
                _directedLocal = new Pose(tr.localPosition, tr.localRotation);
                _directedLens = _camera.fieldOfView;
                _overrideApplied = true;
            }
            tr.SetPositionAndRotation(_manualWorld.position, _manualWorld.rotation);
            _camera.fieldOfView = _manualLens;
        }

        private readonly ActorCues _actorCues = new ActorCues();
        private readonly StageCues _stageCues = new StageCues();
        private readonly PenlightPlayer _penlights = new PenlightPlayer();
        private static readonly string[] CueTimelines = { "character", "effect", "light", "stage", "camera", "cutin" };
        internal int TimedCueCount => _actorCues.Count + _stageCues.Count;
        internal int PenlightClipCount => _penlights.ClipCount;
        internal int FeedCount => _monitorUpdater ? _monitorUpdater.FeedCount : 0;
        internal bool ShowPenlights { get => _penlights.Visible; set => _penlights.Visible = value; }
        internal bool HasSubFeed => _monitorUpdater && _monitorUpdater.HasSubFeed;
        internal bool ManyRequested => _monitorUpdater && _monitorUpdater.ManyRequested;
        internal bool PerformerGrid
        {
            get => _monitorUpdater && _monitorUpdater.PerformerGrid;
            set
            {
                if (!_monitorUpdater || _monitorUpdater.PerformerGrid == value) return;
                _monitorUpdater.PerformerGrid = value;
                UpdatePresentation();
            }
        }
        internal bool ShowFeeds
        {
            get => _monitorUpdater && _monitorUpdater.FeedsEnabled;
            set
            {
                if (_monitorUpdater == null || _monitorUpdater.FeedsEnabled == value) return;
                _monitorUpdater.FeedsEnabled = value;
                UpdatePresentation();
            }
        }

        internal void UpdatePresentation()
        {
            AttachCameraDecorationToCamera();
            if (!_monitorUpdater) return;
            _monitorUpdater.UpdateAll();
            _monitorUpdater.RenderFeeds((float)CameraTime);
        }

        internal void LoadPerformance(int musicId)
        {
            if (_loader == null || !_camera) return;
            _stageCues.Initialize(this, _loader, musicId);
            foreach (string kind in CueTimelines)
            {
                var path = PjskPaths.Timeline(musicId, kind);
                if (!_loader.Store.Exists(path)) continue;
                try
                {
                    var timeline = LoadMainTimeline(_loader.LoadWithDependencies(path));
                    if (!timeline) continue;
                    _actorCues.Bind(timeline);
                    _stageCues.Bind(timeline);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ProSek] Optional {kind} cues for {musicId:0000}: {ex.Message}");
                }
            }
            try { _penlights.Load(_loader, musicId, RemapShaders); }
            catch (Exception ex) { _penlights.Clear(); Debug.LogWarning($"[ProSek] Penlights: {ex.Message}"); }
            try { EnsureMonitorUpdater().ConfigureFeeds(_loader, musicId, _camera, RigRoot); }
            catch (Exception ex) { Debug.LogWarning($"[ProSek] Monitor feeds: {ex.Message}"); }
            Debug.Log($"[ProSek] {musicId:0000}: {_actorCues.Count} actor cues, {_stageCues.Count} stage cues, {PenlightClipCount} penlight clips, {FeedCount} monitor feeds");
        }

        internal void ReleaseCastBindings()
        {
            _actorCues.ReleaseCast();
            // Actor sockets and the monitor route table refer to the outgoing hierarchy.
            ReleaseEffectInstances(retainTimeline: true);
        }

        private void ClearPerformance()
        {
            RestoreDirectedView();
            if (_monitorUpdater) _monitorUpdater.DetachFeeds();
            _stageCues.Clear();
            _actorCues.Clear();
            _penlights.Clear();
        }
    }
}
