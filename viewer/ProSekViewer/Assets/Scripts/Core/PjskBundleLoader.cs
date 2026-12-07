using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using ProSek.Generated;

namespace ProSek.Core
{
    /// <summary>
    /// Loads and caches Project Sekai asset bundles from a <see cref="PjskStore"/>
    /// with a config-sized in-memory LRU cache and background decryption support.
    /// </summary>
    public class PjskBundleLoader
    {
        public static string[] ShaderBundles => PjskGeneratedConfig.ShaderBundles;

        private readonly PjskStore _store;
        private readonly int _maxLruEntries;
        private readonly Dictionary<string, AssetBundle> _loaded = new Dictionary<string, AssetBundle>();
        private readonly LinkedList<string> _lruOrder = new LinkedList<string>();
        private readonly Dictionary<string, LinkedListNode<string>> _lruNodes = new Dictionary<string, LinkedListNode<string>>();
        private readonly HashSet<string> _pinned = new HashSet<string>();
        private bool _shadersReady;

        public PjskBundleLoader(PjskStore store, int maxLruEntries = 0)
        {
            _store = store;
            _maxLruEntries = maxLruEntries > 0 ? maxLruEntries : PjskGeneratedConfig.MemoryLruCapacity;
        }

        public PjskStore Store => _store;
        public int LoadedCount => _loaded.Count;
        public int MaxLruEntries => _maxLruEntries;
        public int EvictionCount { get; private set; }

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

            byte[] payload = _store.ReadPayload(bundleName);
            AssetBundle bundle = AssetBundle.LoadFromMemory(payload);
            if (bundle == null)
            {
                throw new InvalidOperationException(
                    $"Unity could not open bundle '{bundleName}' ({payload.Length} bytes)");
            }

            _loaded[bundleName] = bundle;
            TouchLru(bundleName);
            return bundle;
        }

        /// <summary>
        /// Decode container off the main UI thread, then upload via <c>LoadFromMemoryAsync</c>
        /// so large bundles never freeze the UI (<c>PLAN.md</c> §9).
        /// </summary>
        public IEnumerator LoadAsync(
            string bundleName,
            Action<AssetBundle> onLoaded,
            Action<string> onError = null,
            Func<bool> isCancelled = null)
        {
            PreloadShaders();
            if (_loaded.TryGetValue(bundleName, out AssetBundle cached) && cached != null)
            {
                TouchLru(bundleName);
                onLoaded?.Invoke(cached);
                yield break;
            }

            Task<byte[]> decodeTask = Task.Run(() => _store.ReadPayload(bundleName));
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

            AssetBundleCreateRequest req = AssetBundle.LoadFromMemoryAsync(decodeTask.Result);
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

        public AssetBundle LoadWithDependencies(string bundleName)
        {
            PreloadShaders();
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
