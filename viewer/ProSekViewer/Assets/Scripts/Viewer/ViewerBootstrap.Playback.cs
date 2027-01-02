using System;
using ProSek.Core;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        private Vector2 _mvScroll, _modelScroll;
        private bool _showLayers;
        private bool Recording => _recorder && _recorder.IsRecording;
        private static readonly float[] Rates = { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f };
        private bool _captureMv, _captureVideo, _savedLoop, _savedMute, _wasPaused;
        private float _savedRate;

        private bool HasVideo(SongInfo song, bool original) => original
            ? song.originalMvCached || _originals.Contains(song.id)
            : song.sekaiMvCached || _videos.Contains(song.id);

        private bool ReadyInMode(SongInfo song)
        {
            switch (_songFilterMode)
            {
                case 1: return song.MvPlayable;
                case 2: return HasVideo(song, false);
                case 3: return HasVideo(song, true);
                case 4: return song.audioCached;
                default: return song.AnyPlayable || _videos.Contains(song.id) || _originals.Contains(song.id);
            }
        }

        private void RememberSetup() => _cast.RememberPlayback(_selected, _selectedVocalIdx, _selectedStageOverrideId);
        private void OpenCast() { _showCast = true; _showLightingPanel = _showExportPanel = false; }

        private void ApplyFormation()
        {
            _showCast = false;
            if (Recording || _selected == null || _branchId != 0) return;
            RememberSetup();
            if (!_player.IsLoaded || !_dancers) { PlaySelected(); return; }
            // Keep the stage, camera, audio and their current transport. Only the dancers change.
            float at = (float)_player.CameraTime;
            _player.ReleaseCastBindings();
            _dancers.Cast = _cast;
            int count = _dancers.Studio.Reload(_dancers, () => _dancers.LoadDancers(VisualId, VisualCast));
            _player.Seek(at);
            _status = _cast.Error ?? $"Cast applied: {count} dancers";
        }

        private void RefreshWardrobe()
        {
            if (_selectedCharacter == null || !_dancers || Recording) return;
            int loaded = _dancers.RefreshWardrobe(_selectedCharacter.id, _cast);
            _status = loaded > 0 ? $"Wardrobe applied: {_selectedCharacter.FullName}" : "No compatible local body for this look.";
        }

        // The encoder muxes one continuous audio segment. Keep its rate and in-point stable
        // while allowing camera takeover. Restore preferences on stop, including early stops.
        private void BeginCaptureTransport(float? startTime = null)
        {
            _savedMute = _audio && _audio.Muted;
            if (_audio) _audio.Muted = true;
            _captureVideo = _video && _video.IsOpen;
            if (_captureVideo)
            {
                _savedLoop = _video.Loop;
                _video.Loop = false;
                _video.SyncAudio(_audio);
            }
            _captureMv = _player && _player.IsLoaded;
            if (!_captureMv) return;
            _wasPaused = !_player.IsPlaying;
            _savedLoop = _player.Loop;
            _savedRate = _player.PlaybackRate;
            _player.Loop = false;
            _player.PlaybackRate = 1f;
            if (startTime.HasValue) _player.Seek(startTime.Value);
            _player.Play();
        }

        private void EndCaptureTransport()
        {
            if (_audio) _audio.Muted = _savedMute;
            if (_captureVideo && _video && _video.IsOpen)
            {
                _video.Loop = _savedLoop;
                _video.SyncAudio(_audio);
            }
            _captureVideo = false;
            if (_captureMv && _player)
            {
                _player.Loop = _savedLoop;
                _player.PlaybackRate = _savedRate;
                if (_player.IsLoaded)
                {
                    if (_wasPaused) _player.Pause();
                    else _player.Seek((float)_player.CameraTime);
                }
            }
            _captureMv = false;
        }

        private bool PointerOverPanel()
        {
            var p = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (_uiHidden) return p.y < 42f;
            if (p.y < 42f || GUIUtility.hotControl != 0) return true;
            if (p.x <= 330f || p.x >= Screen.width - (_showCast ? 432f : 372f)) return true;
            return (_showLightingPanel && StudioPanel.Contains(p)) || (_showExportPanel && ExportPanel.Contains(p));
        }

        private void HandleMvInput(bool typing)
        {
            if (!typing)
            {
                if (Input.GetKeyDown(KeyCode.C)) _player.SetFreeView(!_player.FreeView);
                if (!Recording)
                {
                    if (Input.GetKeyDown(KeyCode.Space)) _player.TogglePlay();
                    if (Input.GetKeyDown(KeyCode.LeftArrow)) _player.Seek((float)_player.CameraTime - 5f);
                    if (Input.GetKeyDown(KeyCode.RightArrow)) _player.Seek((float)_player.CameraTime + 5f);
                    if (Input.GetKeyDown(KeyCode.Comma)) _player.StepFrame(-1);
                    if (Input.GetKeyDown(KeyCode.Period)) _player.StepFrame(1);
                    if (Input.GetKeyDown(KeyCode.LeftBracket)) _player.PlaybackRate = NextRate(_player.PlaybackRate, -1);
                    if (Input.GetKeyDown(KeyCode.RightBracket)) _player.PlaybackRate = NextRate(_player.PlaybackRate, 1);
                }
            }
            if (_showCast || !_player.ActiveCamera) return;
            bool pointer = !PointerOverPanel();
            if (pointer && (Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2))) _player.SetFreeView(true);
            if (!_player.FreeView) return;
            Camera camera = _player.ActiveCamera;
            Transform tr = camera.transform;
            Quaternion rotation = tr.rotation;
            Vector3 movement = Vector3.zero;
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (!typing)
            {
                float Key(KeyCode k) => Input.GetKey(k) ? 1f : 0f;
                var fly = new Vector3(Key(KeyCode.D) - Key(KeyCode.A), Key(KeyCode.X) - Key(KeyCode.Z), Key(KeyCode.W) - Key(KeyCode.S));
                movement = Vector3.ClampMagnitude(fly, 1f) * (shift ? 9f : 2.5f) * Time.unscaledDeltaTime * PhotoMoveSpeed;
            }
            if (pointer)
            {
                movement.z += Input.mouseScrollDelta.y * (shift ? 1f : 0.25f) * PhotoZoomSpeed;
                float dx = Input.GetAxis("Mouse X"), dy = Input.GetAxis("Mouse Y");
                if (Input.GetMouseButton(2) || (shift && Input.GetMouseButton(1)))
                    movement += new Vector3(-dx, -dy, 0f) * 0.055f * PhotoMoveSpeed;
                else if (Input.GetMouseButton(1))
                    rotation = Quaternion.AngleAxis(dx * 2.4f * PhotoTurnSpeed, Vector3.up) * rotation * Quaternion.AngleAxis(-dy * 2.4f * PhotoTurnSpeed, Vector3.right);
            }
            if (movement.sqrMagnitude > 0 || rotation != tr.rotation)
                _player.SetViewPose(tr.position + rotation * movement, rotation, camera.fieldOfView);
        }

        private static float NextRate(float current, int direction)
        {
            int i = 0;
            while (i < Rates.Length - 1 && Rates[i] < current - 0.001f) i++;
            return Rates[Mathf.Clamp(i + direction, 0, Rates.Length - 1)];
        }

        private static float DrawRate(float rate)
        {
            if (GUILayout.Button("−", GUILayout.Width(30))) rate = NextRate(rate, -1);
            if (GUILayout.Button(new GUIContent($"{rate:0.##}×", "Reset speed to 1×"), GUILayout.Width(62))) rate = 1f;
            if (GUILayout.Button("+", GUILayout.Width(30))) rate = NextRate(rate, 1);
            return rate;
        }

        private void DrawPrecisionTransport()
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("−1 frame")) _player.StepFrame(-1);
            if (GUILayout.Button("+1 frame")) _player.StepFrame(1);
            float rate = DrawRate(_player.PlaybackRate);
            if (rate != _player.PlaybackRate) _player.PlaybackRate = rate;
            GUILayout.EndHorizontal();
        }

        private void DrawMvCameraControls()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Camera   C", GUILayout.Width(76));
            Color original = GUI.color;
            if (!_player.FreeView) GUI.color = Color.cyan;
            if (GUILayout.Button("Director")) _player.SetFreeView(false);
            GUI.color = _player.FreeView ? Color.cyan : original;
            if (GUILayout.Button("Free")) _player.SetFreeView(true);
            GUI.color = original;
            GUILayout.EndHorizontal();
            if (!_player.FreeView) return;
            var camera = _player.ActiveCamera;
            GUILayout.BeginHorizontal();
            GUILayout.Label($"FOV {camera.fieldOfView:0}°", GUILayout.Width(74));
            var lens = GUILayout.HorizontalSlider(camera.fieldOfView, 4f, 125f);
            if (Mathf.Abs(lens - camera.fieldOfView) > 0.01f)
                _player.SetViewPose(camera.transform.position, camera.transform.rotation, lens);
            GUILayout.EndHorizontal();
            GUILayout.Label("RMB look   /   MMB pan   /   Scroll dolly\nWASD move   /   Z X down, up   /   Shift boost");
        }

        private void DrawSpringToggle()
        {
            var springs = _dancers.Springs;
            bool requested = GUILayout.Toggle(springs.Enabled, $"Native springs  ({springs.Count})");
            if (requested == springs.Enabled) return;
            springs.Enabled = requested;
            if (_player.IsLoaded) _player.SampleCamera((float)_player.CameraTime);
            else _dancers.Sample(_dancers.StandaloneTime);
        }

        private void DrawPerformanceControls()
        {
            if (GUILayout.Button((_showLayers ? "Hide" : "Show") + $" performance layers  /  {_player.TimedCueCount} cues"))
                _deferred = () => _showLayers = !_showLayers;
            if (!_showLayers) return;
            if (!string.IsNullOrEmpty(_player.DirectorSummary)) GUILayout.Label(_player.DirectorSummary);
            if (_dancers) DrawSpringToggle();
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && _player.PenlightClipCount > 0;
            _player.ShowPenlights = GUILayout.Toggle(_player.ShowPenlights, $"Penlights  ({_player.PenlightClipCount} clips)");
            GUI.enabled = enabled && _player.FeedCount > 0;
            _player.ShowFeeds = GUILayout.Toggle(_player.ShowFeeds, $"Live monitors  ({_player.FeedCount} feeds)");
            if (_player.HasSubFeed && MonitorFeedRenderer.GridSupported)
            {
                GUI.enabled = enabled && _player.ShowFeeds;
                _player.PerformerGrid = GUILayout.Toggle(_player.PerformerGrid, "Performer grid on sub screens (viewer)");
                if (_player.ManyRequested) GUILayout.Label("Setup requests multiple performers.");
            }
            GUI.enabled = enabled;
        }

        private void ToggleVideo()
        {
            if (_video.IsPlaying) _video.Pause(); else _video.Resume();
            _video.SyncAudio(_audio);
        }

        private void DrawVideoControls()
        {
            float width = Mathf.Min(650f, Screen.width - 24f);
            GUILayout.BeginArea(new Rect((Screen.width - width) * 0.5f, Screen.height - 143f, width, 132f), GUI.skin.box);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && _video.IsReady && !Recording;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_video.IsPlaying ? "Pause" : "Play")) ToggleVideo();
            GUI.enabled &= _video.CanSeek;
            if (GUILayout.Button("−1 frame")) _video.StepFrame(-1);
            if (GUILayout.Button("+1 frame")) _video.StepFrame(1);
            GUI.enabled = enabled && _video.IsReady && !Recording;
            _video.Loop = GUILayout.Toggle(_video.Loop, "Loop", GUILayout.Width(58));
            GUI.enabled &= _video.CanChangeRate;
            float rate = DrawRate(_video.Rate);
            if (!Mathf.Approximately(rate, _video.Rate)) _video.SetRate(rate);
            GUILayout.EndHorizontal();
            GUI.enabled = enabled && _video.CanSeek && !Recording;
            float t = (float)_video.Time;
            float next = GUILayout.HorizontalSlider(t, 0f, Mathf.Max(0.01f, (float)_video.Length));
            if (Mathf.Abs(next - t) > 0.001f) _video.Seek(next);
            GUI.enabled = enabled && _video.IsReady && !Recording;
            GUILayout.BeginHorizontal();
            GUILayout.Label(_video.IsReady ? $"{t:F2} / {_video.Length:F2} s   ·   Frame {_video.Frame}" : "Preparing movie...");
            if (_selected?.vocals != null && _selected.vocals.Length > 1)
            {
                if (GUILayout.Button($"Vocal {_selectedVocalIdx + 1}/{_selected.vocals.Length}  >"))
                {
                    _selectedVocalIdx = (_selectedVocalIdx + 1) % _selected.vocals.Length;
                    RememberSetup();
                    LoadAudioFor(_selected, 0f, false, false, t);
                }
            }
            GUI.enabled = enabled;
            if (_audio)
            {
                GUILayout.Label("Volume", GUILayout.Width(52));
                _audio.Volume = GUILayout.HorizontalSlider(_audio.Volume, 0f, 1f, GUILayout.Width(100));
            }
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(_audio?.LastError)) GUILayout.Label(_audio.LastError);
            else if (_audio && _audio.IsDecoding) GUILayout.Label("Loading vocal...");
            GUILayout.EndArea();
        }
    }
}
