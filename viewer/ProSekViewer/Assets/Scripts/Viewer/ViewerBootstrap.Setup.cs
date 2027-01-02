using System;
using ProSek.Core;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        private int _setupFilter;
        private static readonly string[] SetupFilters = { "All stages", "With setup", "Fallback" };

        internal static bool MatchesSong(SongInfo song, string q, int exactId) => q.Length == 0 || song.id == exactId ||
            song.title?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
            song.artist?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
            song.pronunciation?.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
            song.id.ToString("0000").Contains(q);

        private bool IsCustomStage(SongInfo song) => _selectedStageOverrideId > 0 && _selectedStageOverrideId != song.DefaultStageChoice;
        private bool CanPreview(SongInfo song) => song.hasMv && song.cameraCached && !song.NeedsSetup &&
            (song.stageCached && string.IsNullOrEmpty(song.missingScenery) || IsCustomStage(song));
        private static string StageLabel(int id) => id == 0 ? "No base stage" : $"Stage {id:0000}";
        private string DescribeSetup(SongInfo song)
        {
            if (!song.hasMv) return "No 3D MV";
            if (song.NeedsSetup) return $"Catalog {song.supplementVersion} / {song.dancerCount} dancers / local MV setup required";
            if (!string.IsNullOrEmpty(song.missingScenery) && !IsCustomStage(song)) return "Missing scene: " + song.missingScenery;
            if (_branchId > 0) return $"3D   /   alternate {_branchId}   /   {_branchActors.Length} principal dancers";
            string source = !song.setupChecked && song.mvDataCached ? "Setup on disk" :
                song.setupVerified ? (song.setupJson ? "Local JSON" : "Song setup") : "Fallback";
            if (!CanPreview(song)) return source + " / Missing" + (!song.cameraCached ? " camera" : "") +
                (!song.characterCached ? " character track" : "") + (!song.stageCached && !IsCustomStage(song) ? $" stage {song.ResolvedStageId:0000}" : "");
            string cast = song.characterCached ? $"{Mathf.Max(song.dancerCount, song.mvCharacters?.Length ?? 0)} dancers" : "Stage only: no character track";
            return $"{source} / {(IsCustomStage(song) ? "Custom " : "")}{StageLabel(_selectedStageOverrideId)} / {cast}";
        }

        private void DrawStagePicker()
        {
            var song = _selected;
            int current = _selectedStageOverrideId;
            // Keep the authored empty stage selectable. A missing default is displayed, not
            // substituted with the first cached stage or offered as a valid swap target.
            int extra = song.skipBaseStage ? 1 : 0;
            int count = _cachedStages.Count + extra;
            int index = current == 0 ? -1 : _cachedStages.FindIndex(s => s.id == current);
            string label = StageLabel(current);
            if (index >= 0) label += " " + _cachedStages[index].name;
            else if (current > 0) label += " (missing)";
            GUILayout.BeginHorizontal();
            int direction = GUILayout.Button("<", GUILayout.Width(28)) ? -1 : 0;
            GUILayout.Label(label, GUILayout.ExpandWidth(true));
            if (GUILayout.Button(">", GUILayout.Width(28))) direction = 1;
            GUILayout.EndHorizontal();
            if (direction == 0) return;
            int next = index < 0 && current > 0 ? (direction > 0 ? 0 : count - 1) : (index + extra + direction + count) % count;
            int choice = next < extra ? 0 : _cachedStages[next - extra].id;
            if (choice == current) return;
            _deferred = () =>
            {
                if (song != _selected || Recording || _branchId > 0) return;
                if (_player && _player.IsLoaded && !HotSwapStage(song, choice)) return;
                _selectedStageOverrideId = choice;
                RememberSetup();
            };
        }

        private bool HotSwapStage(SongInfo song, int choice)
        {
            var before = _player.StageRoot;
            float time = (float)_player.CameraTime;
            bool playing = _player.IsPlaying, manual = _player.FreeView;
            var camera = _player.ActiveCamera;
            var view = camera ? new Pose(camera.transform.position, camera.transform.rotation) : default;
            float lens = camera ? camera.fieldOfView : 60;
            void Swap(int id)
            {
                if (!_player.LoadSongStage(song.id, id, id != song.DefaultStageChoice))
                    throw new InvalidOperationException(_player.LastError ?? "Stage unavailable");
                _player.LoadStageAccessories(song.id);
                _player.PlayStageClips(song.id);
                _player.LoadEffectTimeline(song.id);
                _player.LoadLightTimeline(song.id);
                _player.LoadPerformance(song.id);
                _player.Seek(time);
                if (manual) { _player.SetFreeView(true); _player.SetViewPose(view.position, view.rotation, lens); }
                if (playing && !_player.IsPlaying) _player.Play();
                if (!playing && _player.IsPlaying) _player.Pause();
            }
            try
            {
                Swap(choice);
                _status = $"{song.title}: {StageLabel(choice)}, {(_dancers ? _dancers.DancerCount : 0)} dancer(s)";
                return true;
            }
            catch (Exception ex)
            {
                try { if (_player.StageRoot != before) Swap(_selectedStageOverrideId); }
                catch (Exception restore)
                {
                    AbortVisualLoad();
                    _status = $"Stage failed: {ex.Message}; restore failed: {restore.Message}";
                    return false;
                }
                _status = "Kept previous stage: " + ex.Message;
                return false;
            }
        }
    }
}
