using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class LivePvPlayer
    {
        // Sample only the graphs that drive exported geometry. In particular, don't seek
        // transport, play audio sinks, render feeds or advance effects thousands of times.
        internal void SampleEnsemble(float time, bool stage, CharacterPlayer cast)
        {
            if (stage) SampleStage(time);
            if (!cast) return;
            _actorCues.BeforeSample();
            cast.SampleAnimation(time, time >= CameraDuration);
            _actorCues.Sample(time, cast, _planarReflection);
            cast.FinishPose(time);
        }

        internal float StageTakeLength()
        {
            double end = 0;
            foreach (var binding in _stageBindings)
                foreach (var layer in binding.TrackLayers)
                    foreach (var item in layer)
                        if (item.Clip) end = Math.Max(end, item.End);
            return (float)end;
        }
    }

    public partial class ViewerBootstrap
    {
        private bool _ensembleOptions, _ensembleFromHere;
        private int _ensembleFps = 30;
        private int _ensembleSeconds;
        private static readonly int[] EnsembleRates = { 24, 30, 60 };
        private static readonly int[] EnsembleLengths = { 0, 5, 15, 30 };

        private void DrawEnsembleTools()
        {
            GameObject stage = _player && _player.StageRoot ? _player.StageRoot : _activeStageOrSceneGo;
            bool live = _player && _player.IsLoaded;
            int actors = 0;
            if (_dancers) foreach (var actor in _dancers.Dancers) if (actor && actor != stage) actors++;
            if (!stage && actors < 2) return;

            if (_exportIncludeAnim)
            {
                string origin = live ? "Timeline" : _dancers && _dancers.ActiveClip ? "Active clip" :
                    _player && _player.StageTakeLength() > 0 ? "Stage tracks" : "Current pose";
                if (GUILayout.Button($"{(_ensembleOptions ? "-" : "+")}  Scene sampling   /   {origin}   /   {_ensembleFps} fps"))
                    _ensembleOptions = !_ensembleOptions;
                if (_ensembleOptions)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("FPS", GUILayout.Width(48));
                    foreach (int rate in EnsembleRates)
                        if (GUILayout.Toggle(_ensembleFps == rate, rate.ToString(), GUI.skin.button)) _ensembleFps = rate;
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                    _ensembleFromHere = GUILayout.Toggle(_ensembleFromHere, "From playhead");
                    foreach (int seconds in EnsembleLengths)
                        if (GUILayout.Toggle(_ensembleSeconds == seconds, seconds == 0 ? "To end" : seconds + "s", GUI.skin.button))
                            _ensembleSeconds = seconds;
                    GUILayout.EndHorizontal();
                }
            }
            bool enabled = GUI.enabled;
            try
            {
                GUI.enabled = enabled && !Recording;
                if (actors >= 2 || (stage && actors > 0)) EnsembleRow(stage ? $"Scene + cast ({actors})" : $"Cast ({actors})", stage, true);
                if (stage) EnsembleRow("Stage / scene", stage, false);
            }
            finally { GUI.enabled = enabled; }
            GUILayout.Space(4f);
        }

        private void EnsembleRow(string label, GameObject stage, bool actors)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(152));
            if (GUILayout.Button("Save GLB")) _deferred = () => SaveEnsemble(stage, actors, true);
            if (GUILayout.Button("Save FBX")) _deferred = () => SaveEnsemble(stage, actors, false);
            GUILayout.EndHorizontal();
        }

        private void SaveEnsemble(GameObject stage, bool actors, bool glb)
        {
            if (Recording) return;
            try
            {
                var roots = new List<GameObject>();
                bool playerStage = stage && _player && stage == _player.StageRoot;
                if (stage) roots.Add(stage);
                if (playerStage) roots.AddRange(_player.StageDecorations);
                bool sampleCast = actors;
                if (_dancers) foreach (var actor in _dancers.Dancers)
                {
                    if (!actor) continue;
                    if (actors) roots.Add(actor);
                    if (actor == stage) sampleCast = true; // standalone scene loaded as a model
                }
                string stem = actors ? (_selected != null ? $"mv_scene_{_selected.id:0000}" : "ensemble") : stage.name;
                foreach (char invalid in Path.GetInvalidFileNameChars()) stem = stem.Replace(invalid, '_');
                string path = Path.Combine(PjskExporter.DefaultExportDirectory(),
                    $"{stem}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.{(glb ? "glb" : "fbx")}");
                EnsembleTimeline timeline = _exportIncludeAnim ? EnsembleSource(stem, playerStage, sampleCast ? _dancers : null) : null;
                var report = PjskExporter.ExportEnsemble(roots, stem, path, glb, _exportShadowOff, timeline);
                string take = report.HasAnimation ? $"{report.SampleCount} frames at {_ensembleFps} fps, {report.MorphTrackCount} morph tracks"
                    : timeline != null ? "static (no changing channels)" : _exportIncludeAnim ? "current pose (no timeline)" : "current pose";
                _lastExportSummary = _status = $"Saved {Path.GetFileName(path)}: {report.MeshCount} meshes, {take}.";
            }
            catch (Exception ex)
            {
                _lastExportSummary = _status = "Scene export failed: " + ex.Message;
                Debug.LogException(ex);
            }
        }

        private EnsembleTimeline EnsembleSource(string name, bool stage, CharacterPlayer cast)
        {
            bool live = _player && _player.IsLoaded;
            float now = live ? (float)_player.CameraTime : cast ? cast.StandaloneTime : 0f;
            float stageLength = stage ? _player.StageTakeLength() : 0;
            if (!cast && stageLength <= 0) return null;
            float duration = live ? _player.CameraDuration : Mathf.Max(stageLength, cast ? cast.MotionDuration : 0);
            if (duration <= 0) return null;
            float start = _ensembleFromHere ? now : live ? _player.StartTime : 0;
            float end = _ensembleSeconds == 0 ? duration : Mathf.Min(duration, start + _ensembleSeconds);
            if (start >= end) throw new InvalidOperationException("Move the playhead before the end or disable From playhead.");
            void Sample(float t)
            {
                if (live || stage) _player.SampleEnsemble(t, stage, live ? cast : null);
                if (!live && cast) cast.Sample(t);
            }
            return new EnsembleTimeline(name, start, end, _ensembleFps, Sample, () => Sample(now));
        }
    }
}
