using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using ProSek.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace ProSek.Viewer
{
    public partial class Live2DViewer
    {
        private Pose _pose;
        private Motion _motion;
        private double _motionClock;
        private bool _loop, _seekPending;
        private Expression _expression, _releasing;
        private float _expressionAge, _releaseAge, _releaseWeight;
        private Dynamics _physics;
        private bool _mouthFresh;
        private readonly Dictionary<int, float> _authored = new();
        private readonly Dictionary<int, float> _manual = new();
        private readonly List<TextAsset> _embedded = new();
        private Dictionary<string, MotionFile> _motionFiles;
        private AudioSource _voice;
        private bool _voicePaused;
        private UnityWebRequest _voiceRequest;
        private readonly float[] _samples = new float[512];

        internal bool Idle, Playing, PhysicsEnabled, ManualMouth;
        internal bool Loop
        {
            get => _loop;
            set
            {
                if (_loop == value) return;
                float position = Playhead;
                _loop = value;
                Seek(position);
            }
        }
        internal float MouthValue, ExpressionWeight;
        internal float Playhead => _motion?.LocalTime(_motionClock, Loop) ?? 0;
        internal float Duration => (float)(_motion?.Period(Loop) ?? 0);
        internal bool HasExpression => _expression != null;
        internal bool HasPhysics => _physics != null;
        internal bool HasMouth => _pose != null && HasGroup(_lipSyncIds, _pose);
        internal bool HasVoice => _voice != null && _voice.clip != null;
        internal bool VoicePlaying => HasVoice && _voice.isPlaying;
        internal bool LoadingVoice => _voiceRequest != null;
        internal string PreviewStatus { get; private set; }
        internal IReadOnlyList<TextAsset> Embedded => _embedded;
        internal float Minimum(int i) => _pose.Min[i];
        internal float Maximum(int i) => _pose.Max[i];
        internal float Current(int i) => _manual.TryGetValue(i, out float v) ? v : _pose.Values[i];
        internal void SetManual(int i, float v)
        {
            if (_pose != null && (uint)i < _pose.Values.Length && Finite(v))
                _manual[i] = Mathf.Clamp(v, _pose.Min[i], _pose.Max[i]);
        }
        internal void ResetManual() { _manual.Clear(); ManualMouth = false; MouthValue = 0f; }

        internal bool SetParameter(string id, float value)
        {
            int i = _pose?.Index(id) ?? -1;
            if (i < 0 || !Finite(value)) return false;
            _authored[i] = Mathf.Clamp(value, _pose.Min[i], _pose.Max[i]);
            return true;
        }

        internal void ClearParameters() => _authored.Clear();

        private static bool IsPreview(string stem) => stem.EndsWith(".motion3", StringComparison.OrdinalIgnoreCase) ||
            stem.EndsWith(".exp3", StringComparison.OrdinalIgnoreCase) || stem.EndsWith(".physics3", StringComparison.OrdinalIgnoreCase);

        private void InitPreview(List<TextAsset> assets, string physicsFile)
        {
            int n = ParameterCount;
            _pose = new Pose(_model.ParameterIds,
                PjskLive2DCore.ReadFloats(PjskLive2DCore.csmGetParameterMinimumValues(_nativeModel), n),
                PjskLive2DCore.ReadFloats(PjskLive2DCore.csmGetParameterMaximumValues(_nativeModel), n),
                PjskLive2DCore.ReadFloats(PjskLive2DCore.csmGetParameterDefaultValues(_nativeModel), n),
                _model.PartIds, _model.PartOpacities);
            Idle = true;
            ExpressionWeight = 1f;
            assets.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            _embedded.AddRange(assets);
            string preferred = string.IsNullOrEmpty(physicsFile) ? null : DataStem(Path.GetFileName(physicsFile));
            for (int i = 0; i < assets.Count; i++)
            {
                string stem = DataStem(assets[i].name);
                if (stem.EndsWith(".physics3", StringComparison.OrdinalIgnoreCase) &&
                    (preferred == null || string.Equals(stem, preferred, StringComparison.OrdinalIgnoreCase)))
                {
                    SelectEmbedded(i);
                    break;
                }
            }
        }

        internal void SelectEmbedded(int i)
        {
            if (i < 0 || i >= _embedded.Count) return;
            try
            {
                var asset = _embedded[i];
                if (asset == null) throw new InvalidDataException("Asset unavailable. Reload the model.");
                if (asset.dataSize > MaxJson) throw new InvalidDataException("Preview exceeds 8 MiB.");
                MotionFile file = null;
                _motionFiles?.TryGetValue(DataStem(Path.GetFileName(asset.name)), out file);
                LoadData(asset.name, asset.text, file);
            }
            catch (Exception e) { PreviewStatus = e.Message; }
        }

        internal void OpenLocal(string path)
        {
            if (!IsLoaded || string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var file = new FileInfo(path.Trim().Trim('"'));
                var uri = new Uri(file.FullName);
                if (!uri.IsFile || uri.IsUnc) throw new InvalidDataException("Select a local file.");
                if (!file.Exists) throw new FileNotFoundException("File not found.");
                if (file.Extension.Equals(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    if (file.Length > (64 << 20)) throw new InvalidDataException("Voice exceeds 64 MiB.");
                    StopVoice();
                    StartCoroutine(LoadVoice(uri));
                    return;
                }
                if (!IsPreview(DataStem(file.Name))) throw new InvalidDataException("Use .motion3, .exp3, .physics3 JSON or WAV.");
                if (file.Length > MaxJson) throw new InvalidDataException("Preview exceeds 8 MiB.");
                LoadData(file.Name, File.ReadAllText(file.FullName));
            }
            catch (Exception e) { PreviewStatus = e.Message; }
        }

        private void LoadData(string name, string json, MotionFile file = null)
        {
            string stem = DataStem(name);
            if (stem.EndsWith(".motion3", StringComparison.OrdinalIgnoreCase))
            {
                _motion = new Motion(json, _pose, _eyeBlinkIds, _lipSyncIds, file);
                _loop = _motion.Loop;
                Seek(0f);
                Playing = true;
            }
            else if (stem.EndsWith(".exp3", StringComparison.OrdinalIgnoreCase))
            {
                var next = new Expression(json, _pose);
                ClearExpression();
                _expression = next;
                _expressionAge = 0;
                ExpressionWeight = 1f;
            }
            else
            {
                _physics = new Dynamics(json, _pose);
                PhysicsEnabled = true;
            }
            PreviewStatus = stem;
        }

        internal void Seek(float t)
        {
            if (!Finite(t)) return;
            _motionClock = t >= Duration ? (_motion?.Period(Loop) ?? 0) : Math.Max(0, t);
            _seekPending = _motion != null;
            _physics?.Reset();
        }

        internal void StopMotion()
        {
            _motion = null;
            Playing = _loop = false;
            Seek(0f);
            PreviewStatus = null;
        }

        internal void ClearExpression()
        {
            if (_expression == null) return;
            _releaseWeight = ExpressionWeight * Fade(_expressionAge, _expression.FadeIn);
            _releaseAge = 0;
            _releasing = _expression.FadeOut > 0 && _releaseWeight > 0 ? _expression : null;
            _expression = null;
            PreviewStatus = null;
        }

        internal void TogglePhysics() { PhysicsEnabled = !PhysicsEnabled; _physics?.Reset(); }

        private void EvaluatePreview(float dt)
        {
            EvaluatePose(dt);
            for (int i = 0; i < _pose.Values.Length; i++) _model.SetParameter(i, _pose.Values[i]);
            if (_pose.Parts.Length > 0)
                Marshal.Copy(_pose.Parts, 0, PjskLive2DCore.csmGetPartOpacities(_nativeModel), _pose.Parts.Length);
        }

        // Keep the absolute motion clock separate from the wrapped slider. Neither
        // fades nor physics restart at the seam, and a seek shows the exact frame.
        private void EvaluatePose(float dt)
        {
            if (!Finite(dt) || dt < 0) dt = 0;
            if (_motion != null && Playing)
            {
                if (!_seekPending) _motionClock += dt;
                if (!Loop && _motionClock >= _motion.Duration)
                {
                    _motionClock = _motion.Duration;
                    Playing = false;
                }
            }
            _seekPending = false;
            // Expressions and live inputs are independent of the motion transport.
            if (_expression != null) _expressionAge += dt;
            if (_releasing != null && (_releaseAge += dt) >= _releasing.FadeOut) _releasing = null;
            if (VoicePlaying)
            {
                _voice.GetOutputData(_samples, 0);
                SetMouthOpen(VoiceLevel(_samples));
            }
            if (ManualMouth) SetMouthOpen(MouthValue);
            bool mouth = _mouthFresh || _mouthOpen > 0f || _mouthTarget > 0f;
            if (mouth)
            {
                _mouthOpen = Mathf.MoveTowards(_mouthOpen, _mouthTarget, dt * 12f);
                _mouthTarget = Mathf.MoveTowards(_mouthTarget, 0f, dt * 6f);
                _mouthFresh = false;
            }
            bool dynamics = PhysicsEnabled && _physics != null;
            if (dynamics && _motion != null)
            {
                while (_physics.NextTick(_motionClock, out double tick))
                {
                    Compose(tick, 0, mouth);
                    _physics.Evaluate(_pose, true);
                }
            }
            Compose(_motionClock, dt, mouth);
            if (!dynamics) return;
            if (_motion == null) _physics.Apply(_pose, dt);
            else _physics.Evaluate(_pose, false);
            ApplyOverrides();
        }

        private void Compose(double clock, float dt, bool mouth)
        {
            _pose.Reset();
            if (_motion != null) _motion.Apply(_pose, clock, Loop);
            else if (Idle) AnimateIdle(dt);
            if (_releasing != null) _releasing.Apply(_pose, _releaseWeight * (1 - Fade(_releaseAge, _releasing.FadeOut)));
            if (_expression != null) _expression.Apply(_pose, ExpressionWeight * Fade(_expressionAge, _expression.FadeIn));
            if (mouth) foreach (string id in _lipSyncIds) Set(id, _mouthOpen);
            // Explicit inputs drive the physics rig and win over its output channels.
            ApplyOverrides();
        }

        private void ApplyOverrides()
        {
            foreach (var item in _manual) _pose.Set(item.Key, item.Value);
            foreach (var item in _authored) _pose.Set(item.Key, item.Value);
        }

        private static float VoiceLevel(float[] samples)
        {
            float energy = 0;
            foreach (float s in samples) energy += s * s;
            return Mathf.Clamp01((Mathf.Sqrt(energy / samples.Length) - 0.01f) * 7f);
        }

        private IEnumerator LoadVoice(Uri uri)
        {
            PreviewStatus = "Opening voice...";
            using var request = UnityWebRequestMultimedia.GetAudioClip(uri.AbsoluteUri, AudioType.WAV);
            _voiceRequest = request;
            yield return request.SendWebRequest();
            if (_voiceRequest != request) yield break;
            _voiceRequest = null;
            if (request.result != UnityWebRequest.Result.Success) { PreviewStatus = request.error; yield break; }
            var clip = DownloadHandlerAudioClip.GetContent(request);
            if (clip == null || clip.samples == 0)
            {
                if (clip != null) Destroy(clip);
                PreviewStatus = "Empty WAV.";
                yield break;
            }
            _voice = _root.gameObject.AddComponent<AudioSource>();
            _voice.playOnAwake = false;
            _voice.spatialBlend = 0;
            _voice.clip = clip;
            ManualMouth = false;
            _voice.Play();
            PreviewStatus = Path.GetFileName(uri.LocalPath);
        }

        internal void ToggleVoice()
        {
            if (!HasVoice) return;
            if (_voice.isPlaying) { _voice.Pause(); _voicePaused = true; }
            else if (_voicePaused) { _voice.UnPause(); _voicePaused = false; }
            else _voice.Play();
        }

        internal void StopVoice()
        {
            _voicePaused = false;
            _voiceRequest?.Abort();
            _voiceRequest = null;
            if (_voice != null)
            {
                _voice.Stop();
                if (_voice.clip != null) Destroy(_voice.clip);
                Destroy(_voice);
                _voice = null;
            }
            PreviewStatus = null;
        }

        private void ReleasePreview()
        {
            StopVoice();
            StopMotion();
            _expression = _releasing = null;
            ClearParameters();
            ResetManual();
            _embedded.Clear();
            _motionFiles = null;
            _pose = null;
            _physics = null;
            PhysicsEnabled = false;
            _mouthFresh = false;
            _time = _mouthTarget = _mouthOpen = 0;
            _nextBlink = 2f;
            _blinkStart = -1f;
        }
    }
}
