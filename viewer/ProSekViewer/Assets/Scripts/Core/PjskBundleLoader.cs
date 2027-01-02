using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using ProSek.Generated;

namespace ProSek.Core
{
    /// <summary>
    /// Loads and caches Project Sekai asset bundles from a <see cref="PjskStore"/>
    /// with manifest dependency graph resolution, a config-sized in-memory LRU cache,
    /// and background decryption support.
    /// </summary>
    public partial class PjskBundleLoader
    {
        [Serializable]
        private class ManifestDepsEntry
        {
            public string name;
            public string[] deps;
        }

        [Serializable]
        private class ManifestDepsDocument
        {
            public string version;
            public ManifestDepsEntry[] bundles;
        }

        public static string[] ShaderBundles => PjskGeneratedConfig.ShaderBundles;

        private readonly PjskStore _store;
        private readonly int _maxLruEntries;
        private readonly Dictionary<string, AssetBundle> _loaded = new Dictionary<string, AssetBundle>();
        private readonly LinkedList<string> _lruOrder = new LinkedList<string>();
        private readonly Dictionary<string, LinkedListNode<string>> _lruNodes = new Dictionary<string, LinkedListNode<string>>();
        private readonly HashSet<string> _pinned = new HashSet<string>();
        private readonly Dictionary<string, string[]> _dependencies = new Dictionary<string, string[]>(StringComparer.Ordinal);
        private readonly List<string> _manifestNames = new List<string>();
        private readonly HashSet<string> _warnedMissingDeps = new HashSet<string>(StringComparer.Ordinal);
        private bool _shadersReady;
        private bool _depsLoaded;

        public PjskBundleLoader(PjskStore store, int maxLruEntries = 0)
        {
            _store = store;
            _maxLruEntries = maxLruEntries > 0 ? maxLruEntries : PjskGeneratedConfig.MemoryLruCapacity;
        }

        public PjskStore Store => _store;
        public int LoadedCount => _loaded.Count;
        public int MaxLruEntries => _maxLruEntries;
        public int EvictionCount { get; private set; }
        public int DependencyEdgeCount => _dependencies.Count;

        private string ResolveManifestIndexPath()
        {
            string[] candidates =
            {
                _store != null && !string.IsNullOrEmpty(_store.Root)
                    ? Path.Combine(_store.Root, "prosek", "manifest_index.json")
                    : null,
                _store != null && !string.IsNullOrEmpty(_store.FallbackRoot)
                    ? Path.Combine(_store.FallbackRoot, "prosek", "manifest_index.json")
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
            return null;
        }

        /// <summary>Ensure bundle dependency edges from <c>manifest_index.json</c> are loaded.</summary>
        public void EnsureDependenciesLoaded()
        {
            if (_depsLoaded)
            {
                return;
            }
            _depsLoaded = true;
            string path = ResolveManifestIndexPath();
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            try
            {
                string json = File.ReadAllText(path);
                ManifestDepsDocument doc = JsonUtility.FromJson<ManifestDepsDocument>(json);
                if (doc?.bundles == null)
                {
                    return;
                }
                _dependencies.Clear();
                _manifestNames.Clear();
                foreach (ManifestDepsEntry entry in doc.bundles)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.name))
                    {
                        continue;
                    }
                    _manifestNames.Add(entry.name);
                    if (entry.deps != null && entry.deps.Length > 0)
                    {
                        _dependencies[entry.name] = entry.deps;
                    }
                }
                foreach (var row in LocalMvIndex.Read(_store, doc.version, _manifestNames))
                {
                    _manifestNames.Add(row.name);
                    if (row.deps?.Length > 0) _dependencies.Add(row.name, row.deps);
                }
                Debug.Log($"[ProSek] loaded manifest dependency graph: {_manifestNames.Count} bundles, {_dependencies.Count} with deps");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ProSek] could not parse manifest dependencies from '{path}': {e.Message}");
            }
        }

        /// <summary>Register dependency edges already parsed by another component (e.g. PjskAssetBrowser).</summary>
        public void RegisterManifestIndex(IEnumerable<string> names, IEnumerable<KeyValuePair<string, string[]>> deps)
        {
            _manifestNames.Clear();
            _dependencies.Clear();
            if (names != null)
            {
                _manifestNames.AddRange(names);
            }
            if (deps != null)
            {
                foreach (var kv in deps)
                {
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null && kv.Value.Length > 0)
                    {
                        _dependencies[kv.Key] = kv.Value;
                    }
                }
            }
            _depsLoaded = true;
        }

        /// <summary>Return all cached bundle names matching <paramref name="prefix"/> from the manifest index.</summary>
        public List<string> FindCachedBundlesWithPrefix(string prefix)
        {
            EnsureDependenciesLoaded();
            var matches = new List<string>();
            if (string.IsNullOrEmpty(prefix))
            {
                return matches;
            }
            for (int i = 0; i < _manifestNames.Count; i++)
            {
                string name = _manifestNames[i];
                if (name.StartsWith(prefix, StringComparison.Ordinal) && _store.Exists(name))
                {
                    matches.Add(name);
                }
            }
            return matches;
        }

        public IReadOnlyList<string> GetDirectDependencies(string bundleName)
        {
            EnsureDependenciesLoaded();
            if (!string.IsNullOrEmpty(bundleName) && _dependencies.TryGetValue(bundleName, out string[] deps))
            {
                return deps;
            }
            return Array.Empty<string>();
        }

        private void CollectTransitiveDependencies(string bundleName, HashSet<string> visited, List<string> ordered)
        {
            if (string.IsNullOrEmpty(bundleName) || !visited.Add(bundleName))
            {
                return;
            }
            if (_dependencies.TryGetValue(bundleName, out string[] deps))
            {
                for (int i = 0; i < deps.Length; i++)
                {
                    CollectTransitiveDependencies(deps[i], visited, ordered);
                }
            }
            ordered.Add(bundleName);
        }

        public void PreloadShaders()
        {
            if (_shadersReady)
            {
                return;
            }
            _shadersReady = true;

            foreach (string name in ShaderBundles)
            {
                if (!_store.Exists(name))
                {
                    Debug.LogWarning($"[ProSek] shader bundle '{name}' is not in the store");
                    continue;
                }
                try
                {
                    _pinned.Add(name);
                    Load(name);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] could not load shader bundle '{name}': {e.Message}");
                }
            }
        }

        public bool IsLoaded(string bundleName) => _loaded.ContainsKey(bundleName);

        private void TouchLru(string bundleName)
        {
            if (_pinned.Contains(bundleName))
            {
                return;
            }
            if (_lruNodes.TryGetValue(bundleName, out LinkedListNode<string> existing))
            {
                _lruOrder.Remove(existing);
                _lruOrder.AddLast(existing);
                return;
            }
            LinkedListNode<string> node = _lruOrder.AddLast(bundleName);
            _lruNodes[bundleName] = node;
            EvictIfNeeded();
        }

        private void EvictIfNeeded()
        {
            while (_lruOrder.Count > _maxLruEntries)
            {
                LinkedListNode<string> oldest = _lruOrder.First;
                if (oldest == null)
                {
                    break;
                }
                string victim = oldest.Value;
                _lruOrder.RemoveFirst();
                _lruNodes.Remove(victim);
                if (_loaded.TryGetValue(victim, out AssetBundle bundle))
                {
                    if (bundle != null)
                    {
                        bundle.Unload(false);
                    }
                    _loaded.Remove(victim);
                    EvictionCount++;
                }
            }
        }

        public AssetBundle Load(string bundleName)
        {
            if (_loaded.TryGetValue(bundleName, out AssetBundle cached) && cached != null)
            {
                TouchLru(bundleName);
                return cached;
            }

            AssetBundle bundle = null;
            string cachedFile = _store.ResolveOrDecodeCachedFile(bundleName);
            if (!string.IsNullOrEmpty(cachedFile))
            {
                bundle = AssetBundle.LoadFromFile(cachedFile);
            }
            else
            {
                byte[] payload = _store.ReadPayload(bundleName);
                bundle = AssetBundle.LoadFromMemory(payload);
            }
            if (bundle == null)
            {
                throw new InvalidOperationException($"Unity could not open bundle '{bundleName}'");
            }

            _loaded[bundleName] = bundle;
            TouchLru(bundleName);
            return bundle;
        }

        private IEnumerator LoadSingleAsync(
            string bundleName,
            Action<AssetBundle> onLoaded,
            Action<string> onError,
            Func<bool> isCancelled)
        {
            if (_loaded.TryGetValue(bundleName, out AssetBundle cached) && cached != null)
            {
                TouchLru(bundleName);
                onLoaded?.Invoke(cached);
                yield break;
            }

            Task<string> decodeTask = Task.Run(() => _store.ResolveOrDecodeCachedFile(bundleName));
            while (!decodeTask.IsCompleted)
            {
                if (isCancelled != null && isCancelled())
                {
                    yield break;
                }
                yield return null;
            }
            if (decodeTask.IsFaulted)
            {
                string msg = decodeTask.Exception?.GetBaseException().Message ?? "bundle decode failed";
                onError?.Invoke(msg);
                yield break;
            }

            AssetBundleCreateRequest req;
            if (!string.IsNullOrEmpty(decodeTask.Result))
            {
                req = AssetBundle.LoadFromFileAsync(decodeTask.Result);
            }
            else
            {
                Task<byte[]> memTask = Task.Run(() => _store.ReadPayload(bundleName));
                while (!memTask.IsCompleted)
                {
                    if (isCancelled != null && isCancelled()) yield break;
                    yield return null;
                }
                if (memTask.IsFaulted)
                {
                    onError?.Invoke(memTask.Exception?.GetBaseException().Message ?? "bundle read failed");
                    yield break;
                }
                req = AssetBundle.LoadFromMemoryAsync(memTask.Result);
            }
            while (!req.isDone)
            {
                if (isCancelled != null && isCancelled())
                {
                    if (req.assetBundle != null)
                    {
                        req.assetBundle.Unload(true);
                    }
                    yield break;
                }
                yield return null;
            }

            if (req.assetBundle == null)
            {
                onError?.Invoke($"Unity could not open bundle '{bundleName}'");
                yield break;
            }

            _loaded[bundleName] = req.assetBundle;
            TouchLru(bundleName);
            onLoaded?.Invoke(req.assetBundle);
        }

        /// <summary>
        /// Recursively load manifest dependencies, then stream-decrypt and load the target bundle
        /// off the main UI thread (<c>PLAN.md</c> §9).
        /// </summary>
        public IEnumerator LoadAsync(
            string bundleName,
            Action<AssetBundle> onLoaded,
            Action<string> onError = null,
            Func<bool> isCancelled = null)
        {
            PreloadShaders();
            EnsureDependenciesLoaded();

            var ordered = new List<string>();
            CollectTransitiveDependencies(bundleName, new HashSet<string>(StringComparer.Ordinal), ordered);

            // Load dependencies first (everything except the target itself)
            for (int i = 0; i < ordered.Count - 1; i++)
            {
                if (isCancelled != null && isCancelled())
                {
                    yield break;
                }
                string dep = ordered[i];
                if (_loaded.TryGetValue(dep, out AssetBundle existing) && existing != null)
                {
                    TouchLru(dep);
                    continue;
                }
                if (!_store.Exists(dep))
                {
                    if (_warnedMissingDeps.Add(dep))
                    {
                        Debug.LogWarning($"[ProSek] missing dependency bundle '{dep}' (required by '{bundleName}')");
                    }
                    continue;
                }
                string depErr = null;
                yield return LoadSingleAsync(dep, _ => { }, e => depErr = e, isCancelled);
                if (!string.IsNullOrEmpty(depErr))
                {
                    Debug.LogWarning($"[ProSek] dependency bundle '{dep}' failed to load: {depErr}");
                }
            }

            if (isCancelled != null && isCancelled())
            {
                yield break;
            }

            yield return LoadSingleAsync(bundleName, onLoaded, onError, isCancelled);
        }

        public AssetBundle LoadWithDependencies(string bundleName)
        {
            PreloadShaders();
            EnsureDependenciesLoaded();

            var ordered = new List<string>();
            CollectTransitiveDependencies(bundleName, new HashSet<string>(StringComparer.Ordinal), ordered);

            for (int i = 0; i < ordered.Count - 1; i++)
            {
                string dep = ordered[i];
                if (_loaded.TryGetValue(dep, out AssetBundle existing) && existing != null)
                {
                    TouchLru(dep);
                    continue;
                }
                if (!_store.Exists(dep))
                {
                    if (_warnedMissingDeps.Add(dep))
                    {
                        Debug.LogWarning($"[ProSek] missing dependency bundle '{dep}' (required by '{bundleName}')");
                    }
                    continue;
                }
                try
                {
                    Load(dep);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] dependency bundle '{dep}' failed to load: {e.Message}");
                }
            }

            return Load(bundleName);
        }

        public UnityEngine.Object LoadAsset(string bundleName, string assetName)
        {
            AssetBundle bundle = LoadWithDependencies(bundleName);
            UnityEngine.Object asset = bundle.LoadAsset(assetName);
            if (asset == null)
            {
                throw new InvalidOperationException($"asset '{assetName}' not found in bundle '{bundleName}'");
            }
            return asset;
        }

        public T LoadAsset<T>(string bundleName, string assetName) where T : UnityEngine.Object
        {
            AssetBundle bundle = LoadWithDependencies(bundleName);
            T asset = bundle.LoadAsset<T>(assetName);
            if (asset == null)
            {
                throw new InvalidOperationException(
                    $"asset '{assetName}' of type {typeof(T).Name} not found in bundle '{bundleName}'");
            }
            return asset;
        }

        public T LoadFirst<T>(string bundleName) where T : UnityEngine.Object
        {
            AssetBundle bundle = LoadWithDependencies(bundleName);
            T[] assets = bundle.LoadAllAssets<T>();
            return assets.Length > 0 ? assets[0] : null;
        }

        public void Unload(string bundleName, bool unloadAllLoadedObjects = false)
        {
            if (_lruNodes.TryGetValue(bundleName, out LinkedListNode<string> node))
            {
                _lruOrder.Remove(node);
                _lruNodes.Remove(bundleName);
            }
            if (_loaded.TryGetValue(bundleName, out AssetBundle bundle))
            {
                if (bundle != null)
                {
                    bundle.Unload(unloadAllLoadedObjects);
                }
                _loaded.Remove(bundleName);
            }
        }

        public void UnloadAll(bool unloadAllLoadedObjects = false)
        {
            ClearSetups();
            foreach (AssetBundle bundle in _loaded.Values)
            {
                if (bundle != null)
                {
                    bundle.Unload(unloadAllLoadedObjects);
                }
            }
            _loaded.Clear();
            _lruOrder.Clear();
            _lruNodes.Clear();
            _pinned.Clear();
            _shadersReady = false;
        }
    }
}
