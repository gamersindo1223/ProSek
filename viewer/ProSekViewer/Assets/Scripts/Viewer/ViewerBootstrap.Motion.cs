using System;
using System.Collections.Generic;
using System.Linq;
using ProSek.Core;
using UnityEngine;
using MotionChoice = ProSek.Viewer.CharacterPlayer.MotionChoice;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        private bool _motionExpanded, _motionDetails;
        private int _motionTab, _motionPage;
        private string _motionQuery = "";
        private readonly List<int> _motionMatches = new();
        private static readonly string[] MotionTabs = { "Local", "Sets", "Single" };
        private (int tab, string query, int count, AnimationClip active) _motionFilter;

        private void DrawMotionSetControls()
        {
            if (GUILayout.Button((_motionExpanded ? "−  " : "+  ") + "Motion preview" +
                (_dancers.ActiveClip ? "  ·  " + Shorten(_dancers.ActiveClip.name, 22) : "")))
                _deferred = () => _motionExpanded = !_motionExpanded;
            if (!_motionExpanded) return;
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && !Recording;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Song ID", GUILayout.Width(62));
            _animSongIdInput = GUILayout.TextField(_animSongIdInput ?? "", 8, GUILayout.Width(80));
            bool valid = int.TryParse(_animSongIdInput, out int id) && id > 0;
            GUI.enabled = GUI.enabled && valid;
            if (GUILayout.Button("Load clips"))
                _deferred = () => LoadMotionSource(id);
            GUI.enabled = enabled && !Recording;
            GUILayout.EndHorizontal();

            if (_selectedCharacter != null && (_cast.AssignedCount > 0 || _dancers.PreviewImport != null)) DrawMotionRig();
            int tab = GUILayout.Toolbar(_motionTab, MotionTabs);
            if (tab != _motionTab) _deferred = () => { _motionTab = tab; _motionPage = 0; _motionQuery = ""; };
            GUILayout.BeginHorizontal();
            GUILayout.Label("Find", GUILayout.Width(40));
            string query = GUILayout.TextField(_motionQuery, 80);
            if (GUILayout.Button("Clear", GUILayout.Width(56))) query = "";
            if (_motionQuery != query) { _motionPage = 0; _motionQuery = query; }
            GUILayout.EndHorizontal();
            // Stable row count between Layout and Repaint. Never enumerate bundles in OnGUI.
            if (Event.current.type == EventType.Layout) FilterMotions();
            const int rows = 4;
            int pages = Mathf.Max(1, (_motionMatches.Count + rows - 1) / rows);
            _motionPage = Mathf.Clamp(_motionPage, 0, pages - 1);
            int start = rows * _motionPage;
            for (int i = start; i < Mathf.Min(_motionMatches.Count, start + rows); ++i)
            {
                int index = _motionMatches[i];
                if (_motionTab == 0)
                {
                    if (index >= _allSongs.Count) continue;
                    var song = _allSongs[index];
                    if (GUILayout.Button(Shorten($"{song.id:0000}  {song.title}", 36))) _deferred = () => LoadMotionSource(song.id);
                }
                else if (_motionTab == 1)
                {
                    if (index >= _dancers.MotionSets.Count) continue;
                    var set = _dancers.MotionSets[index];
                    string mark = _dancers.CurrentMotionSet == set ? "• " : "";
                    if (GUILayout.Button($"{mark}{Shorten(set.Label, 26)}   {set.Duration:F1}s"))
                        _deferred = () => _dancers.SelectMotionSet(set);
                }
                else
                {
                    if (index >= _dancers.AvailableClips.Count) continue;
                    var clip = _dancers.AvailableClips[index];
                    string mark = _dancers.CurrentMotionSet == null && _dancers.SelectedClipIndex == index ? "• " : "";
                    if (GUILayout.Button($"{mark}{Shorten(clip.name, 26)}   {clip.length:F1}s"))
                        _deferred = () => _dancers.SelectClip(index);
                }
            }
            if (_motionMatches.Count == 0)
                GUILayout.Label(_motionTab == 1 ? "No matching set. Try Single or load a song." : "No matching clips. Try a song ID.");
            if (pages > 1)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Prev")) _deferred = () => _motionPage = (_motionPage + pages - 1) % pages;
                GUILayout.Label($"{_motionPage + 1}/{pages}  ·  {_motionMatches.Count}", GUILayout.Width(104));
                if (GUILayout.Button("Next")) _deferred = () => _motionPage = (_motionPage + 1) % pages;
                GUILayout.EndHorizontal();
            }
            if (_dancers.SelectedClipIndex >= 0) DrawMotionTransport();
            GUI.enabled = enabled;
        }

        private void FilterMotions()
        {
            int count = _motionTab == 0 ? _allSongs.Count : _motionTab == 1 ? _dancers.MotionSets.Count : _dancers.AvailableClips.Count;
            var filter = (_motionTab, _motionQuery, count, _dancers.ActiveClip);
            if (filter == _motionFilter) return;
            _motionFilter = filter;
            _motionMatches.Clear();
            string q = _motionQuery.Trim();
            bool Matches(string value) => value != null && value.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            if (_motionTab == 0)
            {
                for (int i = 0; i < _allSongs.Count; ++i)
                {
                    var s = _allSongs[i];
                    if (s != null && s.characterCached && (q.Length == 0 || Matches(s.title) || Matches(s.artist) ||
                        Matches(s.characterBundle) || Matches(s.id.ToString("0000")))) _motionMatches.Add(i);
                }
            }
            else if (_motionTab == 1)
            {
                for (int i = 0; i < _dancers.MotionSets.Count; ++i)
                    if (Matches(_dancers.MotionSets[i].Search)) _motionMatches.Add(i);
            }
            else
            {
                for (int i = 0; i < _dancers.AvailableClips.Count; ++i)
                    if (_dancers.AvailableClips[i] && Matches(_dancers.AvailableClips[i].name)) _motionMatches.Add(i);
            }
        }

        private void LoadMotionSource(int id)
        {
            if (id <= 0 || !_dancers) return;
            _animSongIdInput = id.ToString();
            int count = _dancers.LoadAnimationBundle(PjskPaths.Timeline(id, "character"));
            if (count == 0) { _status = "No clips: " + _dancers.LastError; return; }
            _motionTab = _dancers.MotionSets.Count > 0 ? 1 : 2;
            _motionQuery = "";
            _motionPage = 0;
            _status = $"{id:0000}  ·  {_dancers.MotionSets.Count} sets, {count} clips";
        }

        private void DrawMotionRig()
        {
            var current = _dancers.PreviewImport;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Rig: " + (current != null ? Shorten(current.ShortLabel, 18) : "Native"));
            if (GUILayout.Button("Next rig", GUILayout.Width(88)))
                _deferred = () =>
                {
                    var picks = _cast.Slots.OrderBy(slot => slot).Select(_cast.Get).Where(p => p != null).Distinct().ToList();
                    int index = current == null ? 0 : picks.IndexOf(current) + 1;
                    var next = index < picks.Count ? picks[index] : null;
                    _dancers.RebindPreview(_selectedCharacter.id, _cast, next);
                    _status = _dancers.LastError ?? ("Preview rig: " + (_dancers.PreviewImport?.ShortLabel ?? "Native"));
                };
            GUILayout.EndHorizontal();
        }

        private void DrawCompanions(CharacterPlayer.MotionSet set)
        {
            foreach (var part in set.Parts)
                if (part.Role == CharacterPlayer.MotionRole.Body)
                    GUILayout.Label(new GUIContent("Body  ·  " + Shorten(part.Clip.name, 28), part.File ?? part.Clip.name));
            foreach (var choice in set.Choices)
            {
                int count = choice.Options.Length;
                if (count == 0) continue;
                int pick = choice.Selection;
                string state = pick == MotionChoice.Off ? "Off" : pick >= 0 ? $"{pick + 1}/{count}" :
                    choice.AutoCount == 0 ? $"Choose from {count}" : $"Auto · {choice.AutoCount}/{count}";
                GUILayout.Label($"{choice.Role}  /  {state}");
                foreach (var option in choice.Active)
                {
                    // Preserve both ends: imported takes often differ only by a suffix.
                    string name = option.Label;
                    string text = name.Length <= 32 ? name : name.Substring(0, 14) + "..." + name.Substring(name.Length - 15);
                    GUILayout.Label(new GUIContent(text, name));
                    for (int i = 1; i < option.Cuts.Length; i++)
                        GUILayout.Label($"  {option.Cuts[i].Timing?.start:F2}s  ·  {Shorten(option.Cuts[i].Clip.name, 22)}");
                }
                GUILayout.BeginHorizontal();
                void Pick(string label, int index)
                {
                    if (GUILayout.Button(label)) _deferred = () => _dancers.SelectCompanion(set, choice, index);
                }
                Pick("Auto", MotionChoice.Auto);
                Pick("Off", MotionChoice.Off);
                int at = pick == MotionChoice.Auto && choice.AutoCount == 1 ? 0 : pick;
                Pick("Prev", at < 0 ? count - 1 : (at + count - 1) % count);
                Pick("Next", at < 0 ? 0 : (at + 1) % count);
                GUILayout.EndHorizontal();
            }
        }

        private void DrawMotionTransport()
        {
            var set = _dancers.CurrentMotionSet;
            if (set != null)
            {
                if (GUILayout.Button((_motionDetails ? "−  " : "+  ") + "Parts  ·  " + Shorten(set.Summary, 27)))
                    _deferred = () => _motionDetails = !_motionDetails;
                if (set.Ambiguous.Length > 0) GUILayout.Label("Choose in Parts: " + set.Ambiguous);
                if (_motionDetails) DrawCompanions(set);
                if (set.Unresolved.Length > 0) GUILayout.Label("Missing: " + set.Unresolved);
                if (set.HasCamera && _freeCamera)
                {
                    bool active = _dancers.MotionCameraActive;
                    bool camera = GUILayout.Toggle(active, active && !_dancers.HasMotionShot ? "Preview camera · no bound shot here" : "Preview camera");
                    if (camera != active) _deferred = () => _dancers.SetMotionCamera(camera ? _freeCamera : null);
                }
            }
            float duration = Mathf.Max(0.001f, _dancers.MotionDuration);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_dancers.StandalonePlaying ? "Pause" : "Play", GUILayout.Width(78)))
                _deferred = () =>
                {
                    if (!_dancers.StandalonePlaying && _dancers.StandaloneTime >= duration) _dancers.SeekStandalone(0);
                    _dancers.StandalonePlaying = !_dancers.StandalonePlaying;
                };
            if (GUILayout.Button("Restart", GUILayout.Width(78))) _deferred = () => _dancers.SeekStandalone(0);
            _dancers.StandaloneLoop = GUILayout.Toggle(_dancers.StandaloneLoop, "Loop");
            GUILayout.EndHorizontal();
            GUILayout.Label($"Scrub   {_dancers.StandaloneTime:F2} / {duration:F2} s");
            float t = GUILayout.HorizontalSlider(_dancers.StandaloneTime, 0, duration);
            if (Mathf.Abs(_dancers.StandaloneTime - t) > 0.0001f) _deferred = () => _dancers.SeekStandalone(t);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{_dancers.PlaybackSpeed:F2}×", GUILayout.Width(54));
            if (GUILayout.Button("½×", GUILayout.Width(38))) _dancers.PlaybackSpeed = 0.5f;
            if (GUILayout.Button("1×", GUILayout.Width(38))) _dancers.PlaybackSpeed = 1f;
            if (GUILayout.Button("2×", GUILayout.Width(38))) _dancers.PlaybackSpeed = 2f;
            _dancers.PlaybackSpeed = GUILayout.HorizontalSlider(_dancers.PlaybackSpeed, 0.1f, 3f);
            GUILayout.EndHorizontal();
        }
    }
}
