using System;
using System.IO;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        private bool _showFormatTools;
        private string _formatPath = string.Empty;
        private GameObject _formatPreview;
        private ModelFormatAnimation _formatMotion;

        // Inside the export scroll view. Keep the control tree stable until the next Layout.
        private void DrawFormatTools()
        {
            if (GUILayout.Button(_showFormatTools ? "−  Local models  /  PMX + VMD" : "+  Local models  /  PMX + VMD"))
                _deferred = () => _showFormatTools = !_showFormatTools;
            if (!_showFormatTools) return;

            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("GLB (static or animated) · static binary FBX");
            GUILayout.Label("Opening a model replaces the current view.");
            GUILayout.BeginHorizontal();
            _formatPath = GUILayout.TextField(_formatPath, 4096, GUILayout.MinWidth(60f), GUILayout.ExpandWidth(true));
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (GUILayout.Button("Browse", GUILayout.Width(65f))) _deferred = () => FormatAction(() =>
            {
                string path = WinFolderPicker.PickFile("Choose a local GLB or binary FBX", "3D models\0*.glb;*.fbx\0\0");
                if (!string.IsNullOrEmpty(path)) _formatPath = path;
            });
#endif
            if (GUILayout.Button("Open", GUILayout.Width(54f))) _deferred = () => FormatAction(OpenFormatModel);
            if (_formatPreview && GUILayout.Button("Clear", GUILayout.Width(52f)))
                _deferred = () => FormatAction(() => { ClearFormatPreview(); _lastExportSummary = _status = "Local model cleared."; });
            GUILayout.EndHorizontal();
            if (_formatMotion) DrawFormatMotion(_formatMotion);
            GUILayout.Label("PMX model · VMD uses the active clip or current pose");
            bool any = false;
            if (_dancers)
            {
                foreach (var model in _dancers.Dancers)
                    if (model && model.activeInHierarchy) Row(model, _exportIncludeAnim ? _dancers.ActiveClip : null);
            }
            var scene = _player && _player.StageRoot ? _player.StageRoot : _activeStageOrSceneGo;
            if (scene && scene.activeInHierarchy) Row(scene, null);
            if (!any) GUILayout.Label("Open a local model or load a character first.");
            GUILayout.EndVertical();

            void Row(GameObject model, AnimationClip clip)
            {
                any = true;
                GUILayout.BeginHorizontal();
                GUILayout.Label(Shorten(model.name, 20), GUILayout.Width(146f));
                if (GUILayout.Button("PMX")) Queue(model, null, false);
                if (GUILayout.Button(clip ? "PMX + clip" : "PMX + pose")) Queue(model, clip, true);
                GUILayout.EndHorizontal();
            }

            void Queue(GameObject model, AnimationClip clip, bool motion) => _deferred = () => FormatAction(() =>
            {
                if (!model || !model.activeInHierarchy) throw new InvalidOperationException("Model no longer active.");
                _lastExportSummary = _status = MmdExport.Save(model, clip, motion, PjskExporter.DefaultExportDirectory());
            });
        }

        private static void DrawFormatMotion(ModelFormatAnimation motion)
        {
            bool enabled = GUI.enabled;
            GUILayout.BeginHorizontal();
            GUI.enabled = enabled && motion.Count > 1;
            if (GUILayout.Button("Prev", GUILayout.Width(48))) motion.Select((motion.Selected + motion.Count - 1) % motion.Count);
            if (GUILayout.Button("Next", GUILayout.Width(48))) motion.Select((motion.Selected + 1) % motion.Count);
            GUI.enabled = enabled;
            GUILayout.Label($"{motion.Selected + 1}/{motion.Count}  {Shorten(motion.ClipName, 25)}");
            GUILayout.EndHorizontal();

            GUI.enabled = enabled && motion.Duration > 0;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(motion.Playing ? "Pause" : "Play", GUILayout.Width(60))) motion.SetPlaying(!motion.Playing);
            if (GUILayout.Button("Restart", GUILayout.Width(60))) motion.Seek(0);
            motion.Loop = GUILayout.Toggle(motion.Loop, "Loop", GUILayout.Width(60));
            GUILayout.Label($"{motion.Seconds:0.00} / {motion.Duration:0.00} s");
            GUILayout.EndHorizontal();
            float time = GUILayout.HorizontalSlider(motion.Seconds, 0f, motion.Duration > 0 ? motion.Duration : 1f);
            if (time != motion.Seconds) motion.Seek(time);
            GUI.enabled = enabled;
        }

        private void FormatAction(Action action)
        {
            try
            {
                if (_recorder != null && _recorder.IsRecording) throw new InvalidOperationException("Stop recording first.");
                action();
            }
            catch (Exception ex)
            {
                _lastExportSummary = _status = "Model: " + Shorten(ex.Message, 145);
                Debug.LogWarning("[ProSek] Local model: " + ex.Message);
            }
        }

        private void OpenFormatModel()
        {
            // Loading is transactional: a rejected file never tears down the active scene.
            var model = ModelFormatImport.Load(_formatPath);
            try
            {
                StopPlayback();
                ClearFormatPreview();
                ClearLive2D();
                if (_dancers) _dancers.Clear();
                if (_player) _player.UnloadStage();
                if (_freeCamera) _freeCamera.enabled = true;
                _mode = Mode.Stages;
                _selectedStageItem = new StageBrowserItem { Kind = "Local", Label = model.name, Bundle = Path.GetFileName(_formatPath) };
                _activeStageOrSceneGo = _formatPreview = model;
                _formatMotion = model.GetComponent<ModelFormatAnimation>();
                model.SetActive(true);
                FocusOnSceneBounds(model);
                _lastExportSummary = _status = "Opened " + Shorten(model.name, 32) +
                    (_formatMotion ? $" · GLB clips: {_formatMotion.Count}" : " · static geometry");
            }
            catch
            {
                if (_formatPreview == model) ClearFormatPreview();
                else ModelFormatImport.Release(model);
                throw;
            }
        }

        private void ClearFormatPreview()
        {
            _formatMotion = null;
            if (!_formatPreview) return;
            if (_activeStageOrSceneGo == _formatPreview)
            {
                _activeStageOrSceneGo = null;
                _selectedStageItem = null;
            }
            ModelFormatImport.Release(_formatPreview);
            _formatPreview = null;
        }
    }
}
