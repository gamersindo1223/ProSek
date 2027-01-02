using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class ViewerBootstrap
    {
        SceneDisplay _sceneDisplay;
        SceneDisplayScenery _characterScenery;
        StageBrowserItem _sceneryItem;
        bool _showScenery, _pickScenery, _showSurfaces, _sceneryMv;
        readonly List<StageBrowserItem> _sceneChoices = new();
        readonly List<SceneDisplay.Slot> _surfaceChoices = new();
        string _sceneQuery = "", _materialQuery = "";
        int _scenePage, _surfacePage, _surfaceRevision = -1, _surfaceLayer;
        const int ScenePageSize = 6;
        static readonly string[] SurfaceLayers = { "All", "Native", "Guest", "Stage" };
        static readonly string[] SceneAaLabels = { "Auto", "Off", "2x", "4x", "8x" };
        static readonly int[] SceneSamples = { -1, 0, 2, 4, 8 };

        Camera DisplayCamera => _player && _player.IsLoaded ? _player.ActiveCamera : _freeCamera;

        // Call before capture in LateUpdate, even with the UI hidden. No scene scan
        // until the panel is first opened; after that only root changes re-index it.
        void TickSceneryTools()
        {
            if (_sceneDisplay == null) return;
            bool mv = _player && _player.IsLoaded;
            if (mv != _sceneryMv || _mode != (mv ? Mode.Songs : Mode.Characters))
            {
                ResetSceneryTools();
                return;
            }
            BindDisplay(false);
            if (_sceneDisplay.Samples >= 0) _sceneDisplay.SetSamples(_sceneDisplay.Samples, DisplayCamera);
        }

        void BindDisplay(bool force)
        {
            _sceneDisplay?.Bind(_dancers ? _dancers.Dancers : null,
                _characterScenery?.Root ?? (_player ? _player.StageRoot : null),
                _sceneryMv && _player ? _player.StageDecorations : null, force);
        }

        // Camera callbacks are static; the viewer releases them on disable and scene changes.
        void ResetSceneryTools()
        {
            _sceneDisplay?.Dispose();
            _sceneDisplay = null;
            if (_characterScenery != null && _activeStageOrSceneGo == _characterScenery.Root) _activeStageOrSceneGo = null;
            SceneDisplayScenery.Replace(ref _characterScenery, null);
            _sceneryItem = null;
            _pickScenery = _showSurfaces = _showScenery = false;
            _surfaceChoices.Clear();
            _sceneChoices.Clear();
            _surfaceRevision = -1;
            _surfaceLayer = _surfacePage = _scenePage = 0;
            _sceneQuery = _materialQuery = "";
        }

        void SetCharacterScenery(StageBrowserItem item)
        {
            if (_mode != Mode.Characters || _sceneDisplay == null || !_player || _player.IsLoaded || Recording) return;
            SceneDisplayScenery next = null;
            if (item != null)
            {
                try
                {
                    if (!_store.Exists(item.Bundle)) throw new InvalidOperationException("Not available locally");
                    var bundle = _loader.LoadWithDependencies(item.Bundle);
                    var prefabs = SceneDisplayScenery.Prefabs(bundle, item.Kind);
                    next = SceneDisplayScenery.Create(item.Label ?? item.Bundle, prefabs, _player.RemapShaders);
                }
                catch (Exception ex)
                {
                    _status = "Scenery unchanged: " + ex.Message;
                    return;
                }
            }
            // A standalone stage browser selection may still be present on tab entry.
            if (_player.StageRoot) _player.UnloadStage();
            SceneDisplayScenery.Replace(ref _characterScenery, next);
            _activeStageOrSceneGo = next?.Root;
            _sceneryItem = item;
            _pickScenery = false;
            _status = item == null ? "Scenery removed" : "Scenery: " + item.Label;
            TickSceneryTools();
        }

        void DrawSceneryTools()
        {
            if (GUILayout.Button((_showScenery ? "Hide" : "Show") + " scenery & display"))
                _deferred = () => _showScenery = !_showScenery;
            if (!_showScenery) return;
            if (_sceneDisplay == null)
            {
                _sceneDisplay = new SceneDisplay();
                _sceneryMv = _player && _player.IsLoaded;
            }
            if (Event.current.type == EventType.Layout) TickSceneryTools();
            var display = _sceneDisplay;
            if (display == null) return;
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && !Recording;
            try
            {
                if (!_sceneryMv) DrawSceneryPicker();
                GUILayout.BeginHorizontal();
                bool stage = !_sceneryMv || GUILayout.Toggle(display.StageVisible, "Stage");
                GUI.enabled = enabled && !Recording && display.AudienceCount > 0;
                bool audience = GUILayout.Toggle(display.AudienceVisible, $"Audience ({display.AudienceCount})");
                GUI.enabled = enabled && !Recording;
                if (GUILayout.Button("Reset display")) _deferred = () => { display.Reset(); RefreshDisplayFeeds(); };
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Native outline", GUILayout.Width(88));
                float scale = GUILayout.HorizontalSlider(display.OutlineScale, 0f, 3f);
                if (GUILayout.Button(scale < .01f ? "Off" : $"{scale:0.00}x", GUILayout.Width(56)))
                    scale = display.OutlineScale == 0f ? 1f : 0f;
                GUILayout.EndHorizontal();
                if (scale < .01f) scale = 0f;
                GUILayout.BeginHorizontal();
                GUILayout.Label("MSAA", GUILayout.Width(44));
                int aa = GUILayout.Toolbar(Array.IndexOf(SceneSamples, display.Samples), SceneAaLabels);
                GUILayout.EndHorizontal();
                if (aa >= 0 && display.Samples != SceneSamples[aa])
                    _deferred = () => display.SetSamples(SceneSamples[aa], DisplayCamera);
                if (display.AudienceVisible != audience || display.StageVisible != stage || !Mathf.Approximately(display.OutlineScale, scale))
                {
                    display.AudienceVisible = audience;
                    display.StageVisible = stage;
                    display.OutlineScale = scale;
                    display.Apply();
                    _deferred = RefreshDisplayFeeds;
                }
                if (GUILayout.Button((_showSurfaces ? "Hide" : "Show") + $" material slots ({display.Slots.Count})"))
                    _deferred = () => _showSurfaces = !_showSurfaces;
                if (_showSurfaces) DrawSurfacePicker(display);
            }
            finally { GUI.enabled = enabled; }
        }

        void RefreshDisplayFeeds()
        {
            if (_player && _player.IsLoaded && !_player.IsPlaying) _player.UpdatePresentation();
        }

        void DrawSceneryPicker()
        {
            GUILayout.BeginHorizontal();
            bool loaded = _characterScenery != null || (_player && _player.StageRoot);
            if (GUILayout.Button(_pickScenery ? "Close list" : loaded ? "Swap scenery" : "Add scenery"))
                _deferred = () => { _pickScenery = !_pickScenery; if (_pickScenery) FilterScenery(); };
            if (loaded && GUILayout.Button("Remove"))
                _deferred = () => SetCharacterScenery(null);
            GUILayout.EndHorizontal();
            if (loaded) GUILayout.Label(SceneCaption(_sceneryItem != null ? _sceneryItem.Label : _player.StageRoot.name));
            if (!_pickScenery) return;
            if (SceneFilter("Scene", ref _sceneQuery, ref _scenePage)) FilterScenery();
            ScenePager(ref _scenePage, _sceneChoices.Count);
            for (int i = _scenePage * ScenePageSize; i < Mathf.Min((_scenePage + 1) * ScenePageSize, _sceneChoices.Count); i++)
            {
                var item = _sceneChoices[i];
                Color color = GUI.color;
                if (item == _sceneryItem) GUI.color = Color.cyan;
                if (GUILayout.Button(SceneCaption($"{item.Kind} / {item.Label}"))) _deferred = () => SetCharacterScenery(item);
                GUI.color = color;
            }
            if (_sceneChoices.Count == 0) GUILayout.Label("No matching local scenery.");
        }

        void FilterScenery()
        {
            _sceneChoices.Clear();
            foreach (var item in _stageItems)
                if (item.Cached && (ContainsSceneText(item.Label, _sceneQuery) || ContainsSceneText(item.Bundle, _sceneQuery) ||
                    ContainsSceneText(item.Kind, _sceneQuery))) _sceneChoices.Add(item);
        }

        void DrawSurfacePicker(SceneDisplay display)
        {
            GUILayout.BeginHorizontal();
            int layer = GUILayout.Toolbar(_surfaceLayer, SurfaceLayers);
            if (GUILayout.Button("Rescan", GUILayout.Width(62)))
                _deferred = () => BindDisplay(true);
            GUILayout.EndHorizontal();
            bool search = SceneFilter("Material", ref _materialQuery, ref _surfacePage);
            if (layer != _surfaceLayer || search || _surfaceRevision != display.Revision)
            {
                _surfaceRevision = display.Revision;
                _surfaceLayer = layer;
                _surfacePage = 0;
                _surfaceChoices.Clear();
                foreach (var s in display.Slots)
                    if ((layer == 0 || layer == (int)s.Layer) && ContainsSceneText(s.Label, _materialQuery)) _surfaceChoices.Add(s);
            }
            ScenePager(ref _surfacePage, _surfaceChoices.Count);
            bool changed = false;
            for (int i = _surfacePage * ScenePageSize; i < Mathf.Min((_surfacePage + 1) * ScenePageSize, _surfaceChoices.Count); i++)
            {
                var s = _surfaceChoices[i];
                bool hidden = !GUILayout.Toggle(!s.Hidden, SceneCaption(s.Label), GUILayout.MaxWidth(296));
                if (s.Hidden == hidden) continue;
                s.Hidden = hidden;
                changed = true;
            }
            if (_surfaceChoices.Count == 0) GUILayout.Label("No matching materials.");
            if (changed) { display.Apply(); _deferred = RefreshDisplayFeeds; }
        }

        static bool ContainsSceneText(string text, string query) => text != null && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        static GUIContent SceneCaption(string text)
        {
            text ??= "Unnamed";
            var content = new GUIContent(text, text);
            if (GUI.skin.label.CalcSize(content).x <= 264) return content;
            int n = Mathf.Min(text.Length, 38);
            do { content.text = text.Substring(0, n / 2) + "…" + text.Substring(text.Length - n / 2); }
            while (--n > 0 && GUI.skin.label.CalcSize(content).x > 264);
            return content;
        }

        static bool SceneFilter(string label, ref string query, ref int page)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(54));
            string value = GUILayout.TextField(query, 96);
            if (GUILayout.Button("Clear", GUILayout.Width(56))) value = "";
            GUILayout.EndHorizontal();
            if (value == query) return false;
            query = value;
            page = 0;
            return true;
        }

        static void ScenePager(ref int page, int count)
        {
            int pages = Mathf.Max(1, (count + ScenePageSize - 1) / ScenePageSize);
            page = Mathf.Clamp(page, 0, pages - 1);
            if (pages <= 1) return;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Prev", GUILayout.Width(56))) page = (page + pages - 1) % pages;
            GUILayout.Label($"{page + 1} / {pages}   ·   {count} matches");
            if (GUILayout.Button("Next", GUILayout.Width(56))) page = (page + 1) % pages;
            GUILayout.EndHorizontal();
        }
    }
}
