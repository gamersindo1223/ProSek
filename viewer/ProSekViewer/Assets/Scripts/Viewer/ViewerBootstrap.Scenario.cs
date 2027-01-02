using System;
using System.IO;
using ProSek.Core;
using UnityEngine;

namespace ProSek.Viewer
{
    // Keep the original preview loaded (including unsaved manual parameters) while the scenario
    // owns the viewport. Hiding just its root would restart its speech AudioSource on reactivation.
    public partial class Live2DViewer
    {
        // Never start a second clock or let the preview's decaying mouth state cross a seek.
        internal void ScenarioTrack(string file, string json)
        {
            LoadData(file, json);
            Playing = false;
        }

        internal void SampleScenarioTime(double motionTime, double faceTime)
        {
            // The motion sampler handles wrapping and must see elapsed time across loop seams. The
            // preview advances expression age even while paused, so pin its internal fade at full
            // strength and drive only its weight from the scenario. Never release a future expression.
            _motionClock = Math.Max(0, motionTime);
            _releasing = null;
            if (_expression == null) return;
            _expressionAge = _expression.FadeIn;
            ExpressionWeight = Fade(faceTime, _expression.FadeIn);
        }

        internal void ScenarioMouth(float value)
        {
            foreach (string id in _lipSyncIds) SetParameter(id, value);
        }

#if UNITY_EDITOR
        internal void CheckScenarioTime()
        {
            _pose = new Pose(new[] { "turn", "face" }, new[] { -1f, -1f }, new[] { 1f, 1f },
                new float[2], Array.Empty<string>(), Array.Empty<float>());
            ScenarioTrack("turn.motion3.json", @"{""Meta"":{""Duration"":1,""Loop"":true,""FadeInTime"":1},
                ""Curves"":[{""Target"":""Parameter"",""Id"":""turn"",""Segments"":[0,1]}]}");
            ScenarioTrack("face.exp3.json", @"{""FadeInTime"":1,""FadeOutTime"":1,
                ""Parameters"":[{""Id"":""face"",""Value"":1,""Blend"":""Overwrite""}]}");
            SampleScenarioTime(1.25, 0.5);
            EvaluatePose(0);
            EvaluatePose(2);
            if (Playing || Current(0) != 1 || !Mathf.Approximately(Current(1), 0.5f))
                throw new InvalidOperationException("Scenario paused expression or loop seam drift");
            ClearExpression();
            SampleScenarioTime(0.5, 0);
            EvaluatePose(0);
            if (!Mathf.Approximately(Current(0), 0.5f) || Current(1) != 0)
                throw new InvalidOperationException("Scenario motion rewind or stale expression");
            StopMotion();
        }

        internal void CheckScenarioPose(float turn, float face)
        {
            EvaluatePose(0);
            if (Current(0) != turn || Current(1) != face)
                throw new InvalidOperationException("Scenario actor parameter isolation");
        }
#endif

        // Bundles can share textures. The first loader saved their original wrap modes. Pass that
        // responsibility to a surviving user so Clear() doesn't restore them under another actor.
        internal void TransferScenarioWrapModes(Live2DViewer other)
        {
            if (other._textures == null) return;
            foreach (var texture in other._textures)
                if (texture && _wrapModes.TryGetValue(texture, out var saved) && other._wrapModes.ContainsKey(texture) &&
                    (saved.u != TextureWrapMode.Clamp || saved.v != TextureWrapMode.Clamp))
                {
                    other._wrapModes[texture] = saved;
                    _wrapModes.Remove(texture);
                }
        }

        internal Action SuspendForScenario()
        {
            var root = _root.gameObject;
            bool active = root.activeSelf, running = enabled, resume = VoicePlaying;
            var voice = root.GetComponent<AudioSource>();
            int sample = voice && voice.clip ? voice.timeSamples : 0;
            root.SetActive(false);
            enabled = false;
            return () =>
            {
                if (!this || !root) return;
                root.SetActive(active);
                enabled = running;
                if (!voice || !voice.clip) return;
                voice.timeSamples = Mathf.Clamp(sample, 0, voice.clip.samples - 1);
                if (resume) voice.Play();
            };
        }
    }

    public partial class ViewerBootstrap
    {
        ScenarioSequence _scenario;
        ScenarioMedia _scenarioMedia;
        Live2DViewer _scenarioActor;
        ScenarioCast _scenarioCast;
        Action _resumeScenarioPreview;
        string _scenarioError, _scenarioPath, _scenarioModelError;
        bool _scenarioExpanded, _scenarioSpeech;
        (Vector3 pivot, float distance, float yaw, float pitch) _scenarioCamera;
        GUIStyle _scenarioNameStyle, _scenarioTextStyle;

        void DrawScenarioTools()
        {
            string state = _scenario == null ? "" : _scenario.Playing ? "   /   Playing" : "   /   Paused";
            if (GUILayout.Button((_scenarioExpanded ? "−  " : "+  ") + "Scenario" + state))
                _deferred = () => _scenarioExpanded = !_scenarioExpanded;
            if (!_scenarioExpanded) return;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open JSON…")) _deferred = PickScenario;
            if (_scenario != null && GUILayout.Button("Close")) _deferred = StopScenario;
            GUILayout.EndHorizontal();
            if (_scenario == null)
            {
                GUILayout.Label(_scenarioError ?? "Choose a local scenario with TalkData. Optional PNG and speech files go beside it.");
                return;
            }
            var s = _scenario;
            GUILayout.Label($"{Shorten(Path.GetFileName(_scenarioPath), 22)}   {s.Line}/{s.Count}   {s.Position:0.0} / {s.Duration:0.0}s");
            float before = (float)s.Position;
            float time = GUILayout.HorizontalSlider(before, 0, (float)s.Duration);
            if (time != before) _deferred = () => { s.Seek(time); ApplyScenario(true); };
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Back")) _deferred = () => { s.Skip(false); ApplyScenario(true); };
            if (GUILayout.Button(s.Playing ? "Pause" : s.Position >= s.Duration ? "Replay" : "Play"))
                _deferred = () => { s.Play(!s.Playing); ApplyScenario(true); };
            if (GUILayout.Button("Skip")) _deferred = () => { s.Skip(true); ApplyScenario(true); };
            GUILayout.EndHorizontal();
            bool speech = GUILayout.Toggle(_scenarioSpeech, "Play my authorized speech WAVs");
            if (speech != _scenarioSpeech) _deferred = () => { _scenarioSpeech = speech; ApplyScenario(true); };
            string warning = _scenarioError ?? _scenarioModelError ?? _scenarioMedia.ImageError ?? _scenarioMedia.VoiceError ?? s.Warning;
            if (warning != null) GUILayout.Label(Shorten(warning, 128));
            if (Screen.width < 960 && !_uiHidden && s.Current.ShowsText(s.Position))
                GUILayout.Label(s.Current.Speaker + "\n" + s.Current.Text);
        }

        void PickScenario()
        {
            if (_mode != Mode.Live2D) return;
            var previous = _scenario;
            bool resume = previous?.Playing == true;
            previous?.Play(false);
            ApplyScenario(true);
            try
            {
                string path = WinFolderPicker.PickFile("Open local scenario", "Scenario JSON\0*.json\0\0",
                    string.IsNullOrEmpty(_scenarioPath) ? null : Path.GetDirectoryName(_scenarioPath));
                if (string.IsNullOrEmpty(path)) return;
                path = Path.GetFullPath(path);
                if (path.StartsWith(@"\\", StringComparison.Ordinal) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                    new FileInfo(path).Length > 4 * 1024 * 1024)
                    throw new InvalidDataException("Choose a local JSON file up to 4 MiB.");
                var sequence = ScenarioSequence.Parse(File.ReadAllText(path));
                StopScenario();
                _scenarioPath = path;
                _scenario = sequence;
                _scenarioCamera = (_pivot, _distance, _yaw, _pitch);
                _scenarioMedia = new ScenarioMedia(path, _freeCamera, gameObject);
                if (_live2d && _live2d.IsLoaded) _resumeScenarioPreview = _live2d.SuspendForScenario();
                _scenarioActor = new GameObject("Scenario actor").AddComponent<Live2DViewer>();
                FocusOnLive2D();
                ApplyScenario(true);
            }
            catch (Exception ex)
            {
                if (_scenario != previous) StopScenario();
                _scenarioError = "Scenario: " + ex.Message;
            }
            finally
            {
                if (_scenario == previous && resume) previous.Play(true);
            }
        }

        void TickScenario()
        {
            if (_scenario == null) return;
            if (_mode != Mode.Live2D) { StopScenario(); return; }
            if (!_scenario.Playing)
            {
                _scenarioMedia.Background(_scenario.Current.Background); // keep crop correct on resize
                return;
            }
            _scenario.Advance(Time.unscaledDeltaTime);
            ApplyScenario(false);
        }

        void ApplyScenario(bool seek)
        {
            if (_scenario == null) return;
            var frame = _scenario.Current;
            double now = _scenario.Position;
            _scenarioMedia.Background(frame.Background);
            _scenarioCast ??= new ScenarioCast(transform, _scenarioActor, LoadScenarioModel);
            float? mouth = _scenarioMedia.Speech(frame, now, _scenario.Playing, _scenarioSpeech, seek);
            string preview = _live2d && _live2d.IsLoaded ? _live2d.BundleName : null;
            _scenarioModelError = _scenarioCast.Sample(frame, now, mouth, _scenarioMedia, preview);
        }

        string LoadScenarioModel(Live2DViewer actor, string name)
        {
            // Only use viewer-local models; never treat a JSON string as a bundle path.
            Live2DInfo info = _live2dList?.Find(x => x.cached && (x.assetName == name || x.bundle == name));
            string bundle = info?.bundle;
            if (_live2d && _live2d.IsLoaded && _live2d.BundleName == name) bundle = name;
            if (string.IsNullOrEmpty(bundle) || _loader == null) return "No local model: " + name;
            if (!actor.Load(_loader, bundle)) return actor.LastError ?? "Model load failed: " + name;
            actor.Idle = actor.PhysicsEnabled = actor.Playing = false;
            return null;
        }

        // Paint only. No GUI controls, input consumption or layout entries over the viewport.
        void DrawScenarioOverlay()
        {
            if (_scenario == null || _mode != Mode.Live2D || Event.current.type != EventType.Repaint) return;
            var f = _scenario.Current;
            Color fade = f.FadeAt(_scenario.Position);
            if (fade.a > 0) GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture,
                ScaleMode.StretchToFill, true, 0, fade, 0, 0);
            if (!f.ShowsText(_scenario.Position)) return;
            float width = Mathf.Min(820, Screen.width - (_uiHidden ? 48 : 696));
            if (width < 264) return;
            if (_scenarioTextStyle == null)
            {
                _scenarioTextStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 18, wordWrap = true, richText = false, clipping = TextClipping.Clip
                };
                _scenarioNameStyle = new GUIStyle(_scenarioTextStyle) { fontSize = 15, fontStyle = FontStyle.Bold, wordWrap = false };
                _scenarioNameStyle.normal.textColor = new Color(0.45f, 0.92f, 1f);
            }
            float left = (Screen.width - width) / 2;
            float header = string.IsNullOrEmpty(f.Speaker) ? 0 : 24;
            float height = Mathf.Min(_scenarioTextStyle.CalcHeight(new GUIContent(f.Text), width - 36) + header + 26, Screen.height * 0.45f);
            float top = Screen.height - height - 32;
            GUI.DrawTexture(new Rect(left, top, width, height), _panelBgTex);
            GUI.DrawTexture(new Rect(left, top + height - 3, width * Mathf.Clamp01((float)((_scenario.Position - f.TalkStart) /
                (f.TalkEnd - f.TalkStart))), 3), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0,
                _scenarioNameStyle.normal.textColor, 0, 0);
            if (header > 0) GUI.Label(new Rect(left + 18, top + 10, width - 36, header), f.Speaker, _scenarioNameStyle);
            GUI.Label(new Rect(left + 18, top + 12 + header, width - 36, height - 22 - header), f.Text, _scenarioTextStyle);
        }

        void StopScenario()
        {
            _scenarioError = null;
            if (_scenario == null) return;
            _scenario = null;
            _scenarioModelError = null;
            _scenarioSpeech = false;
            _scenarioMedia?.Dispose();
            _scenarioMedia = null;
            if (_scenarioCast != null) _scenarioCast.Dispose();
            else if (_scenarioActor) Destroy(_scenarioActor.gameObject);
            _scenarioCast = null;
            _scenarioActor = null;
            _resumeScenarioPreview?.Invoke();
            _resumeScenarioPreview = null;
            (_pivot, _distance, _yaw, _pitch) = _scenarioCamera;
            UpdateFreeCamera();
        }
    }
}
