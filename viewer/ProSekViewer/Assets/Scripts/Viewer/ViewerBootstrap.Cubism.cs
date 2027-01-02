using System;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        private bool _cubismExpanded;
        private int _cubismAsset, _cubismParam;
        private string _cubismSelection;
        private string _cubismPath = string.Empty;

        // Inline in the right details panel. Only the selected parameter and
        // preview asset are drawn, even on rigs with hundreds of channels.
        private void DrawCubismTools()
        {
            var v = _live2d;
            if (v == null || !v.IsLoaded) return;
            if (_cubismSelection != v.BundleName || _cubismAsset >= Math.Max(v.Embedded.Count, 1) ||
                _cubismParam >= Math.Max(v.ParameterCount, 1))
            {
                _cubismSelection = v.BundleName;
                _cubismAsset = _cubismParam = 0;
                _cubismPath = string.Empty;
            }
            if (GUILayout.Button($"{(_cubismExpanded ? "-" : "+")} Motion & expression   |   {v.ClipGroups} clip sets"))
                _deferred = () => _cubismExpanded = !_cubismExpanded;
            if (!_cubismExpanded) return;

            if (!string.IsNullOrEmpty(v.MaskWarning)) GUILayout.Label(v.MaskWarning);
            GUILayout.Label("Local: motion3 / exp3 / physics3 JSON or WAV");
            GUILayout.BeginHorizontal();
            _cubismPath = GUILayout.TextField(_cubismPath, GUILayout.Width(145));
            if (Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.WindowsPlayer)
            {
                if (GUILayout.Button("Browse", GUILayout.Width(68)))
                    _deferred = () =>
                    {
                        string path = WinFolderPicker.PickFile("Local Cubism data or voice",
                            "Cubism or WAV\0*.json;*.wav;*.motion3;*.exp3;*.physics3\0\0", _cubismPath);
                        if (string.IsNullOrEmpty(path)) return;
                        _cubismPath = path;
                        v.OpenLocal(path);
                    };
            }
            if (GUILayout.Button("Load")) _deferred = () => v.OpenLocal(_cubismPath);
            GUILayout.EndHorizontal();
            if (v.Embedded.Count > 0)
            {
                GUILayout.BeginHorizontal();
                var asset = v.Embedded[_cubismAsset];
                CubismStep(asset == null ? "Missing" : asset.name, _cubismAsset, v.Embedded.Count, i => _cubismAsset = i);
                if (GUILayout.Button("Apply")) _deferred = () => v.SelectEmbedded(_cubismAsset);
                GUILayout.EndHorizontal();
            }
            if (!string.IsNullOrEmpty(v.PreviewStatus)) GUILayout.Label(Shorten(v.PreviewStatus, 43));
            if (v.Duration > 0f)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(v.Playing ? "Pause" : "Play")) _deferred = () =>
                {
                    if (v.Playhead >= v.Duration) v.Seek(0);
                    v.Playing = !v.Playing;
                };
                if (GUILayout.Button("Stop")) _deferred = v.StopMotion;
                v.Loop = GUILayout.Toggle(v.Loop, "Loop", GUILayout.Width(60));
                GUILayout.Label($"{v.Playhead:F1}/{v.Duration:F1}s", GUILayout.Width(90));
                GUILayout.EndHorizontal();
                float t = GUILayout.HorizontalSlider(v.Playhead, 0, v.Duration);
                if (!Mathf.Approximately(t, v.Playhead)) _deferred = () => v.Seek(t);
            }
            if (v.HasExpression)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Expression", GUILayout.Width(72));
                v.ExpressionWeight = GUILayout.HorizontalSlider(v.ExpressionWeight, 0, 1);
                if (GUILayout.Button("Clear", GUILayout.Width(60))) _deferred = v.ClearExpression;
                GUILayout.EndHorizontal();
            }
            if (v.Duration <= 0f || v.HasPhysics || v.HasVoice || v.LoadingVoice)
            {
                GUILayout.BeginHorizontal();
                if (v.Duration <= 0f) v.Idle = GUILayout.Toggle(v.Idle, "Idle", GUILayout.Width(46));
                if (v.HasPhysics && GUILayout.Toggle(v.PhysicsEnabled, "Physics", GUILayout.Width(66)) != v.PhysicsEnabled)
                    _deferred = v.TogglePhysics;
                if (v.HasVoice && GUILayout.Button(v.VoicePlaying ? "Pause WAV" : "Play WAV")) _deferred = v.ToggleVoice;
                if ((v.HasVoice || v.LoadingVoice) && GUILayout.Button("Stop")) _deferred = v.StopVoice;
                GUILayout.EndHorizontal();
            }
            if (v.HasMouth)
            {
                GUILayout.BeginHorizontal();
                v.ManualMouth = GUILayout.Toggle(v.ManualMouth, "Mouth", GUILayout.Width(70));
                float mouth = GUILayout.HorizontalSlider(v.MouthValue, 0, 1);
                if (!Mathf.Approximately(mouth, v.MouthValue)) { v.ManualMouth = true; v.MouthValue = mouth; }
                GUILayout.Label(v.MouthValue.ToString("F2"), GUILayout.Width(40));
                GUILayout.EndHorizontal();
            }
            if (v.ParameterCount == 0) return;
            GUILayout.BeginHorizontal();
            CubismStep(v.Model.ParameterIds[_cubismParam], _cubismParam, v.ParameterCount, i => _cubismParam = i);
            if (GUILayout.Button("Reset")) _deferred = v.ResetManual;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            float current = v.Current(_cubismParam);
            float min = v.Minimum(_cubismParam), max = v.Maximum(_cubismParam);
            float next = min < max ? GUILayout.HorizontalSlider(current, min, max) : current;
            if (!Mathf.Approximately(next, current)) v.SetManual(_cubismParam, next);
            GUILayout.Label(current.ToString("F2"), GUILayout.Width(56));
            GUILayout.EndHorizontal();
        }

        private void CubismStep(string label, int index, int count, Action<int> select)
        {
            if (GUILayout.Button("<", GUILayout.Width(30))) _deferred = () => select((index + count - 1) % count);
            GUILayout.Label(Shorten(label, 21), GUILayout.Width(146));
            if (GUILayout.Button(">", GUILayout.Width(30))) _deferred = () => select((index + 1) % count);
        }
    }
}
