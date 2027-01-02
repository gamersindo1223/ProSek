using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;
using ProSek.Core;
using ProSek.Generated;

namespace ProSek.Viewer
{
    [Serializable]
    public class ManifestBundleEntry
    {
        public string name;
        public string type;
        public string category;
        public string group;
        public long size;
        public bool cached;
        public string[] deps;
    }

    [Serializable]
    public class ManifestIndexDocument
    {
        public string version;
        public int count;
        public ManifestBundleEntry[] bundles;

        // The browser registers its own graph, so it must include the same additions as the loader.
        internal void IncludeLocalMvs(PjskStore store)
        {
            if (bundles == null) return;
            var rows = LocalMvIndex.Read(store, version, Names());
            if (rows.Length == 0) return;
            int offset = bundles.Length;
            Array.Resize(ref bundles, offset + rows.Length);
            foreach (var row in rows)
            {
                bundles[offset++] = new ManifestBundleEntry
                {
                    name = row.name, size = row.size, deps = row.deps, cached = true,
                    category = "OnDemand", group = row.name.Substring(0, row.name.IndexOf('/')),
                    type = row.name.Contains("/timeline/") ? "animation" : row.name.Contains("/model/") ? "model" : "bundle"
                };
            }
            count = bundles.Length;
        }

        IEnumerable<string> Names()
        {
            foreach (var entry in bundles) if (entry != null) yield return entry.name;
        }
    }

    /// <summary>
    /// Lazy manifest-driven Asset Browser (search + type/category filters + virtualized paging)
    /// and standalone Audio Browser/Player with transport controls.
    /// </summary>
    public class PjskAssetBrowser : MonoBehaviour
    {
        private static readonly string[] TypeOptions =
            { "all", "model", "texture", "animation", "audio", "live2d", "video", "shader", "bundle" };

        private PjskStore _store;
        private PjskBundleLoader _loader;
        private ManifestBundleEntry[] _all = Array.Empty<ManifestBundleEntry>();
        private readonly List<ManifestBundleEntry> _filtered = new List<ManifestBundleEntry>();
        private readonly List<string> _categories = new List<string> { "all" };

        private bool _loadingIndex;
        private bool _indexReady;
        private string _search = string.Empty;
        private int _typeIdx;
        private int _catIdx;
        private bool _cachedOnly = true;
        private bool _filterDirty = true;
        private Vector2 _scroll;

        private ManifestBundleEntry _selected;
        private string[] _inspectedObjects = Array.Empty<string>();
        private bool _busy;
        private bool _cancelRequested;
        private string _busyMessage = string.Empty;
        private string _lastError;

        // Standalone Audio Player state
        private AudioSource _audioSource;
        private string _loadedAudioLabel;
        private bool _audioLoop;
        private float _audioVolume = 1f;

        public bool IsBusy => _loadingIndex || _busy;
        public string BusyMessage => _loadingIndex ? "Loading manifest_index.json..." : _busyMessage;
        public string LastError => _lastError;
        public ManifestBundleEntry Selected => _selected;
        public int TotalCount => _all.Length;
        public int FilteredCount => _filtered.Count;

        public Action<string> OnOpenModelBundle;
        public Action<string> OnOpenTextureBundle;
        public Action<string> OnOpenAnimationBundle;
        public Action<string> OnOpenLive2DBundle;

        public void Initialize(PjskStore store, PjskBundleLoader loader)
        {
            _store = store;
            _loader = loader;
        }

        public void CancelCurrentOperation()
        {
            _cancelRequested = true;
            _busy = false;
            _busyMessage = "cancelled";
        }

        public void EnsureIndexLoaded()
        {
            if (_indexReady || _loadingIndex)
            {
                return;
            }
            StartCoroutine(LoadIndexAsync());
        }

        private static string ResolveManifestIndexPath(PjskStore store)
        {
            string[] candidates =
            {
                store != null ? Path.Combine(store.Root, "prosek", "manifest_index.json") : null,
                store != null && !string.IsNullOrEmpty(store.FallbackRoot)
                    ? Path.Combine(store.FallbackRoot, "prosek", "manifest_index.json")
                    : null,
                Path.Combine(Application.persistentDataPath, "prosek", "manifest_index.json"),
                Path.Combine(Application.streamingAssetsPath, "prosek", "manifest_index.json"),
            };
            foreach (string c in candidates)
            {
                if (!string.IsNullOrEmpty(c) && File.Exists(c))
                {
                    return c;
                }
            }
            return candidates[candidates.Length - 1];
        }

        private IEnumerator LoadIndexAsync()
        {
            _loadingIndex = true;
            _lastError = null;
            string path = ResolveManifestIndexPath(_store);
            if (!File.Exists(path))
            {
                _loadingIndex = false;
                _lastError = $"manifest_index.json not found at {path}; run tools/export_viewer_data.py";
                yield break;
            }

            Task<ManifestIndexDocument> task = Task.Run(() =>
            {
                string json = File.ReadAllText(path);
                return JsonUtility.FromJson<ManifestIndexDocument>(json);
            });

            while (!task.IsCompleted)
            {
                yield return null;
            }
            _loadingIndex = false;

            if (task.IsFaulted || task.Result?.bundles == null)
            {
                _lastError = task.Exception?.GetBaseException().Message ?? "failed to parse manifest_index.json";
                yield break;
            }

            task.Result.IncludeLocalMvs(_store);
            _all = task.Result.bundles;
            var catSet = new HashSet<string>(StringComparer.Ordinal);
            var names = new List<string>(_all.Length);
            var depsList = new List<KeyValuePair<string, string[]>>();
            foreach (ManifestBundleEntry e in _all)
            {
                if (_store != null)
                {
                    e.cached = _store.Exists(e.name);
                }
                names.Add(e.name);
                if (e.deps != null && e.deps.Length > 0)
                {
                    depsList.Add(new KeyValuePair<string, string[]>(e.name, e.deps));
                }
                if (!string.IsNullOrEmpty(e.category) && catSet.Add(e.category))
                {
                    _categories.Add(e.category);
                }
            }
            _loader?.RegisterManifestIndex(names, depsList);
            _categories.Sort(1, _categories.Count - 1, StringComparer.Ordinal);
            _indexReady = true;
            _filterDirty = true;
        }

        public void SetFilterPreset(string assetType)
        {
            EnsureIndexLoaded();
            int idx = Array.IndexOf(TypeOptions, assetType);
            if (idx >= 0 && _typeIdx != idx)
            {
                _typeIdx = idx;
                _filterDirty = true;
                _scroll = Vector2.zero;
            }
        }

        private void RebuildFilteredIfNeeded()
        {
            if (!_filterDirty || !_indexReady)
            {
                return;
            }
            _filterDirty = false;
            _filtered.Clear();

            string needle = (_search ?? string.Empty).Trim();
            string wantType = TypeOptions[Mathf.Clamp(_typeIdx, 0, TypeOptions.Length - 1)];
            string wantCat = _categories[Mathf.Clamp(_catIdx, 0, _categories.Count - 1)];

            foreach (ManifestBundleEntry e in _all)
            {
                if (_cachedOnly && !e.cached)
                {
                    continue;
                }
                if (wantType != "all" && e.type != wantType)
                {
                    continue;
                }
                if (wantCat != "all" && e.category != wantCat)
                {
                    continue;
                }
                if (needle.Length > 0 && e.name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                _filtered.Add(e);
            }
        }

        public void DrawSidebarList()
        {
            EnsureIndexLoaded();
            if (_loadingIndex)
            {
                GUILayout.Label("Loading 39k manifest index...");
                return;
            }
            if (!string.IsNullOrEmpty(_lastError) && !_indexReady)
            {
                GUILayout.Label(_lastError);
                return;
            }

            if (Event.current.type == EventType.Layout)
            {
                RebuildFilteredIfNeeded();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Search", GUILayout.Width(46));
            string nextSearch = GUILayout.TextField(_search ?? string.Empty, GUILayout.Width(175));
            if (nextSearch != _search)
            {
                _search = nextSearch;
                _filterDirty = true;
                _scroll = Vector2.zero;
            }
            bool nextCached = GUILayout.Toggle(_cachedOnly, "cached", GUILayout.Width(64));
            if (nextCached != _cachedOnly)
            {
                _cachedOnly = nextCached;
                _filterDirty = true;
                _scroll = Vector2.zero;
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Type: " + TypeOptions[_typeIdx], GUILayout.Width(148)))
            {
                _typeIdx = (_typeIdx + 1) % TypeOptions.Length;
                _filterDirty = true;
                _scroll = Vector2.zero;
            }
            string catLabel = _categories[Mathf.Clamp(_catIdx, 0, _categories.Count - 1)];
            if (GUILayout.Button("Cat: " + catLabel, GUILayout.Width(148)))
            {
                _catIdx = (_catIdx + 1) % _categories.Count;
                _filterDirty = true;
                _scroll = Vector2.zero;
            }
            GUILayout.EndHorizontal();

            GUILayout.Label($"showing {_filtered.Count} / {_all.Length} bundles");

            // Virtualized scroll list so 39,111 rows never stall IMGUI
            const float rowHeight = 22f;
            float viewHeight = Mathf.Max(160f, Screen.height - 210f);
            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(viewHeight));
            int total = _filtered.Count;
            int first = Mathf.Clamp(Mathf.FloorToInt(_scroll.y / rowHeight), 0, Mathf.Max(0, total - 1));
            int visibleCount = Mathf.CeilToInt(viewHeight / rowHeight) + 3;
            int last = Mathf.Min(total, first + visibleCount);

            if (first > 0)
            {
                GUILayout.Space(first * rowHeight);
            }
            for (int i = first; i < last; i++)
            {
                ManifestBundleEntry entry = _filtered[i];
                Color prev = GUI.color;
                GUI.color = entry.cached ? Color.white : new Color(1f, 1f, 1f, 0.45f);
                if (GUILayout.Button($"[{entry.type}] {entry.name}", GUILayout.Height(rowHeight - 2f)))
                {
                    SelectEntry(entry);
                }
                GUI.color = prev;
            }
            if (last < total)
            {
                GUILayout.Space((total - last) * rowHeight);
            }
            GUILayout.EndScrollView();
        }

        private void SelectEntry(ManifestBundleEntry entry)
        {
            _selected = entry;
            _inspectedObjects = Array.Empty<string>();
            _lastError = null;
            if (entry != null && entry.cached)
            {
                if (!Application.isMobilePlatform && entry.type == "audio")
                {
                    _inspectedObjects = new[] { "CRI ACB audio bundle (click Decode & Play Audio)" };
                    return;
                }
                StartCoroutine(InspectBundleAsync(entry.name));
            }
        }

        private IEnumerator InspectBundleAsync(string bundleName)
        {
            _busy = true;
            _cancelRequested = false;
            _busyMessage = "Loading " + bundleName;
            AssetBundle loaded = null;
            string err = null;

            yield return _loader.LoadAsync(
                bundleName,
                ab => loaded = ab,
                e => err = e,
                () => _cancelRequested);

            _busy = false;
            if (_cancelRequested)
            {
                yield break;
            }
            if (loaded == null)
            {
                _lastError = err ?? "could not open bundle";
                yield break;
            }

            try
            {
                UnityEngine.Object[] objs = loaded.LoadAllAssets();
                var lines = new List<string>(objs.Length);
                foreach (UnityEngine.Object o in objs)
                {
                    if (o != null)
                    {
                        lines.Add($"{o.GetType().Name}: {o.name}");
                    }
                }
                _inspectedObjects = lines.ToArray();
            }
            catch (Exception e)
            {
                _lastError = e.Message;
            }
        }

        public void DrawDetailsPanel(bool audioModeOnly)
        {
            float w = 380f;
            GUILayout.BeginArea(new Rect(Screen.width - w - 8f, 44f, w, Screen.height - 56f), GUI.skin.box);
            GUILayout.Label(audioModeOnly ? "Audio Browser & Transport" : "Manifest Asset Inspector");

            if (_selected != null)
            {
                GUILayout.Label("Bundle: " + _selected.name);
                GUILayout.Label($"Type: {_selected.type}   Cat: {_selected.category}   Size: {_selected.size / 1024} KB");

                if (_selected.cached)
                {
                    GUILayout.BeginHorizontal();
                    if (_selected.type == "model" && GUILayout.Button("View 3D Model"))
                    {
                        OnOpenModelBundle?.Invoke(_selected.name);
                    }
                    if (_selected.type == "texture" && GUILayout.Button("Inspect Textures"))
                    {
                        OnOpenTextureBundle?.Invoke(_selected.name);
                    }
                    if (_selected.type == "animation" && GUILayout.Button("Apply Clips to Character"))
                    {
                        OnOpenAnimationBundle?.Invoke(_selected.name);
                    }
                    if (_selected.type == "live2d" && GUILayout.Button("Open Live2D"))
                    {
                        OnOpenLive2DBundle?.Invoke(_selected.name);
                    }
                    if (_selected.type == "audio" && GUILayout.Button("Decode & Play Audio"))
                    {
                        StartCoroutine(LoadAndPlayAudioBundle(_selected.name));
                    }
                    GUILayout.EndHorizontal();
                }
                else
                {
                    GUILayout.Label("(Bundle not cached locally)");
                }
            }
            else
            {
                GUILayout.Label("Pick a bundle from the manifest list on the left.");
            }

            DrawStandaloneAudioTransport();

            if (!string.IsNullOrEmpty(_lastError))
            {
                GUILayout.Label("Error: " + _lastError);
            }

            if (_inspectedObjects.Length > 0)
            {
                GUILayout.Label($"Assets in bundle ({_inspectedObjects.Length}):");
                int limit = Mathf.Min(_inspectedObjects.Length, 18);
                for (int i = 0; i < limit; i++)
                {
                    GUILayout.Label("  " + _inspectedObjects[i]);
                }
                if (_inspectedObjects.Length > limit)
                {
                    GUILayout.Label($"  ... +{_inspectedObjects.Length - limit} more");
                }
            }
            GUILayout.EndArea();
        }

        public void DrawStandaloneAudioTransport()
        {
            GUILayout.Space(8f);
            GUILayout.Label("Audio Player: " + (_loadedAudioLabel ?? "(none)"));
            if (_audioSource == null || _audioSource.clip == null)
            {
                return;
            }

            AudioClip clip = _audioSource.clip;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_audioSource.isPlaying ? "Pause" : "Play", GUILayout.Width(70)))
            {
                if (_audioSource.isPlaying) _audioSource.Pause();
                else _audioSource.Play();
            }
            if (GUILayout.Button("Stop", GUILayout.Width(60)))
            {
                _audioSource.Stop();
                _audioSource.time = 0f;
            }
            _audioLoop = GUILayout.Toggle(_audioLoop, "Loop", GUILayout.Width(60));
            _audioSource.loop = _audioLoop;
            GUILayout.EndHorizontal();

            GUILayout.Label($"{_audioSource.time:F2}s / {clip.length:F2}s  ({clip.frequency} Hz, {clip.channels} ch)");
            float nextTime = GUILayout.HorizontalSlider(_audioSource.time, 0f, Mathf.Max(0.01f, clip.length));
            if (Mathf.Abs(nextTime - _audioSource.time) > 0.05f)
            {
                _audioSource.time = Mathf.Clamp(nextTime, 0f, Mathf.Max(0f, clip.length - 0.01f));
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("Vol", GUILayout.Width(32));
            _audioVolume = GUILayout.HorizontalSlider(_audioVolume, 0f, 1f, GUILayout.Width(140));
            _audioSource.volume = _audioVolume;
            GUILayout.EndHorizontal();
        }

        public void PlaySongVocal(string bundleSuffix)
        {
            if (string.IsNullOrEmpty(bundleSuffix))
            {
                return;
            }
            StartCoroutine(LoadAndPlayAudioBundle(PjskPaths.MusicLong(bundleSuffix), bundleSuffix));
        }

        private IEnumerator LoadAndPlayAudioBundle(string bundleName, string explicitSuffix = null)
        {
            _busy = true;
            _cancelRequested = false;
            _busyMessage = "Decoding audio " + bundleName;
            _lastError = null;

            string suffix = explicitSuffix ?? bundleName.Substring(bundleName.LastIndexOf('/') + 1);
            string cacheKey = explicitSuffix ?? bundleName;
            string oggPath = PjskAudio.PathFor(_store, suffix);
            // Also check main cache/data/audio if desktop store is active
            string repo = PjskStore.FindRepoRoot();
            string altOgg = !string.IsNullOrEmpty(repo)
                ? Path.Combine(repo, PjskGeneratedConfig.DefaultStoreRelPath.Replace('/', Path.DirectorySeparatorChar), "audio", suffix + PjskGeneratedConfig.AudioStreamExtension)
                : null;

            string chosenFile = File.Exists(oggPath) ? oggPath : (altOgg != null && File.Exists(altOgg) ? altOgg : null);
            AudioType audioType = AudioType.OGGVORBIS;
            string decodeErr = null;

            if (chosenFile == null)
            {
                string wavCache = PjskAudio.CachedWavPathFor(cacheKey);
                if (File.Exists(wavCache) && new FileInfo(wavCache).Length > 1024)
                {
                    chosenFile = wavCache;
                    audioType = AudioType.WAV;
                }
                else if (!Application.isMobilePlatform && !string.IsNullOrEmpty(repo) && _store != null)
                {
                    bool hasSource = explicitSuffix != null
                        ? (_store.Exists(PjskPaths.MusicLong(explicitSuffix)) || _store.Exists(PjskPaths.MusicShort(explicitSuffix)))
                        : _store.Exists(bundleName);
                    if (hasSource)
                    {
                        bool ok = false;
                        string flag = explicitSuffix != null ? "--bundle-suffix" : "--bundle-name";
                        string argVal = explicitSuffix ?? bundleName;
                        Task decodeTask = Task.Run(() =>
                        {
                            ok = PjskAudio.DecodeToWavBlocking(repo, flag, argVal, wavCache, out decodeErr);
                        });
                        while (!decodeTask.IsCompleted)
                        {
                            yield return null;
                        }
                        if (_cancelRequested)
                        {
                            _busy = false;
                            yield break;
                        }
                        if (ok && File.Exists(wavCache) && new FileInfo(wavCache).Length > 1024)
                        {
                            chosenFile = wavCache;
                            audioType = AudioType.WAV;
                        }
                    }
                }
            }

            if (chosenFile == null)
            {
                _busy = false;
                _lastError = string.IsNullOrEmpty(decodeErr)
                    ? $"No decoded audio for '{bundleName}'"
                    : $"Audio decode failed: {decodeErr}";
                yield break;
            }

            using (UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(new Uri(chosenFile).AbsoluteUri, audioType))
            {
                yield return req.SendWebRequest();
                _busy = false;
                if (req.result != UnityWebRequest.Result.Success)
                {
                    _lastError = req.error;
                    yield break;
                }
                AudioClip clip = DownloadHandlerAudioClip.GetContent(req);
                if (_audioSource == null)
                {
                    _audioSource = gameObject.AddComponent<AudioSource>();
                    _audioSource.playOnAwake = false;
                    _audioSource.spatialBlend = 0f;
                }
                _audioSource.Stop();
                _audioSource.clip = clip;
                _audioSource.volume = _audioVolume;
                _audioSource.loop = _audioLoop;
                _audioSource.time = 0f;
                _audioSource.Play();
                _loadedAudioLabel = suffix;
            }
        }

        public void StopAudio()
        {
            if (_audioSource != null && _audioSource.isPlaying)
            {
                _audioSource.Stop();
            }
        }
    }
}
