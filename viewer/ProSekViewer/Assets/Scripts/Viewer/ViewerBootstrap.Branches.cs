using System;
using System.Collections.Generic;
using System.Linq;
using ProSek.Core;
using UnityEngine;
using Setup = Sekai.Core.MusicVideoData;

namespace ProSek.Viewer
{
    public partial class LivePvPlayer
    {
        // Only accept an explicit link from this parent. The catalog's similar numeric IDs
        // and cut-in indexes alone don't establish that two performances can be switched.
        internal static bool IsDeclaredBranch(int parent, int child, Setup source, Setup target)
        {
            return source && target && parent > 0 && child > 0 && child != parent &&
                source.id == parent && source.cutinInfo.ChildIds?.Contains(child) == true &&
                target.id == child &&
                (target.cutinInfo.ParentId == 0 || target.cutinInfo.ParentId == parent);
        }

        internal int[] BranchesFor(int parent)
        {
            var source = LoadMvData(parent);
            return source && source.cutinInfo.ChildIds != null
                ? source.cutinInfo.ChildIds.Where(id => id > 0 && id != parent).Distinct().ToArray()
                : Array.Empty<int>();
        }

        internal string InsertWindows(int child) => string.Join(", ", _stageCues.Windows
            .Where(w => w.child == child).Select(w => $"{w.start:F2}–{w.end:F2}s ({(w.camera ? "camera bound" : "main view")})"));

        internal bool HasCameraDecoration => _cameraDecoration;

        internal string ResolveBranch(int parent, int id, out int stage, out int[] actors)
        {
            stage = 0;
            actors = null;
            var source = LoadMvData(parent);
            var target = LoadMvData(id);
            if (!IsDeclaredBranch(parent, id, source, target)) return "missing or unrelated setup";
            if (_loader.Store.Exists(PjskPaths.Timeline(parent, "cutin"))) return "timed cut-in, not a full performance";
            bool camera = _loader.Store.Exists(PjskPaths.Timeline(id, "camera"));
            bool cast = _loader.Store.Exists(PjskPaths.Timeline(id, "character"));
            if (!camera || !cast) return "missing " + (!camera && !cast ? "camera and character tracks" : !camera ? "camera" : "character track");
            var basis = target.stageInfo.inheritStage ? source.stageInfo : target.stageInfo;
            stage = target.stageInfo.skipBaseStageLoad || basis.skipBaseStageLoad ? 0 : basis.id;
            if (!target.stageInfo.skipBaseStageLoad && !basis.skipBaseStageLoad && (stage <= 0 || !_loader.Store.Exists(PjskPaths.Stage(stage))))
                return "missing stage";
            actors = target.characterInfos?.Where(c => !c.isInsertCharacter).Select(c => c.id).ToArray();
            if (actors == null || actors.Length == 0) return "no principal cast";
            return null;
        }
    }

    public partial class ViewerBootstrap
    {
        private int _branchId, _branchStage;
        private int[] _branchActors;
        private readonly List<(int id, string problem)> _branchChoices = new();
        private bool _branchScanned;
        private int VisualId => _branchId > 0 ? _branchId : _selected.id;
        private int[] VisualCast => _branchActors ?? _selected.mvCharacters;

        private void ResetBranches()
        {
            _branchId = _branchStage = 0;
            _branchActors = null;
            _branchScanned = false;
            _branchChoices.Clear();
        }

        private void DrawBranches()
        {
            if (!_selected.HasSetup && !_player.IsLoaded) return;
            if (!_branchScanned)
            {
                if (GUILayout.Button("Find cut-ins and alternate performances")) _deferred = () =>
                {
                    _branchChoices.Clear();
                    try
                    {
                        foreach (int id in _player.BranchesFor(_selected.id))
                            _branchChoices.Add((id, _player.ResolveBranch(_selected.id, id, out _, out _)));
                        _branchScanned = true;
                    }
                    catch (Exception ex) { _status = "Cannot read alternate setup: " + ex.Message; }
                };
                return;
            }
            if (_branchChoices.Count == 0) { GUILayout.Label("No alternate setup declared locally."); return; }
            GUILayout.Label("Performance  /  keep song and playhead");
            bool enabled = GUI.enabled;
            void Choice(int id, string label, string problem)
            {
                GUI.enabled = enabled && problem == null && _branchId != id;
                if (GUILayout.Button((_branchId == id ? "Selected: " : "") + label + (problem == null ? "" : " · " + problem)))
                    _deferred = () => SwitchBranch(id);
            }
            Choice(0, $"Main {_selected.id:0000}", null);
            foreach (var entry in _branchChoices)
            {
                if (_store.Exists(PjskPaths.Timeline(_selected.id, "cutin")))
                {
                    string windows = _player.InsertWindows(entry.id);
                    if (windows.Length == 0) windows = _player.IsLoaded ? "no resolved window" : "load main to inspect timing";
                    GUILayout.Label($"Cut-in {entry.id:0000} · {windows}");
                }
                else Choice(entry.id, $"Alternate {entry.id:0000}", entry.problem);
            }
            GUI.enabled = enabled;
        }

        private void SwitchBranch(int id)
        {
            if (Recording || _selected == null || id == _branchId) return;
            int stage = 0;
            int[] actors = null;
            if (id != 0)
            {
                string issue;
                try { issue = _player.ResolveBranch(_selected.id, id, out stage, out actors); }
                catch (Exception ex) { issue = ex.Message; }
                if (issue != null) { _status = $"Alternate {id}: {issue}"; return; }
            }
            var old = (_branchId, _branchStage, _branchActors);
            (_branchId, _branchStage, _branchActors) = (id, stage, actors);
            if (!_player.IsLoaded) return;
            float at = (float)_player.CameraTime;
            bool playing = _player.IsPlaying, manual = _player.FreeView;
            var view = _player.ActiveCamera;
            var pose = new Pose(view.transform.position, view.transform.rotation);
            float lens = view.fieldOfView;
            _player.Pause();
            // The same audio sink follows the newly sampled time. Never open another soundtrack.
            if (!LoadVisuals())
            {
                string error = _status;
                (_branchId, _branchStage, _branchActors) = old;
                if (!LoadVisuals())
                {
                    string restoreError = _status;
                    AbortVisualLoad();
                    _status = error + " / Could not restore: " + restoreError;
                    return;
                }
                _status = "Kept previous performance: " + error;
            }
            _player.Pause();
            _player.Seek(Mathf.Min(at, _player.CameraDuration));
            if (manual) { _player.SetFreeView(true); _player.SetViewPose(pose.position, pose.rotation, lens); }
            if (playing && at < _player.CameraDuration) _player.Play();
        }
    }
}
