using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProSek.Core
{
    /// <summary>
    /// Loads and caches Project Sekai asset bundles from a <see cref="PjskStore"/>.
    ///
    /// Bundles are read from disk, de-obfuscated, and handed to
    /// <c>AssetBundle.LoadFromMemory</c>. The game's own shader bundles are loaded
    /// up front so that cross-bundle shader references in stage and character
    /// materials resolve when those bundles are loaded later.
    /// </summary>
    public class PjskBundleLoader
    {
        /// <summary>
        /// Shader bundles every live model depends on. `live_pv/model/stage/*`
        /// declares `shader/live` and `shader/sandbox` as dependencies; the rest
        /// are referenced by materials inside those.
        /// </summary>
        public static readonly string[] ShaderBundles =
        {
            "shader/common",
            "shader/rp_common",
            "shader/unlit",
            "shader/particles",
            "shader/live",
            "shader/extend_live",
            "shader/sandbox",
        };

        private readonly PjskStore _store;
        private readonly Dictionary<string, AssetBundle> _loaded = new Dictionary<string, AssetBundle>();
        private bool _shadersReady;

        public PjskBundleLoader(PjskStore store)
        {
            _store = store;
        }

        public PjskStore Store => _store;
        public int LoadedCount => _loaded.Count;

        /// <summary>Load the shared shader bundles. Safe to call more than once.</summary>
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
                    Load(name);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] could not load shader bundle '{name}': {e.Message}");
                }
            }
        }

        public bool IsLoaded(string bundleName) => _loaded.ContainsKey(bundleName);

        /// <summary>Load a bundle, returning the cached instance when already loaded.</summary>
        public AssetBundle Load(string bundleName)
        {
            if (_loaded.TryGetValue(bundleName, out AssetBundle cached))
            {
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
            return bundle;
        }

        /// <summary>
        /// Load a bundle for rendering, ensuring the shared shader bundles are
        /// resident first so cross-bundle shader references resolve.
        /// </summary>
        public AssetBundle LoadWithDependencies(string bundleName)
        {
            PreloadShaders();
            return Load(bundleName);
        }

        /// <summary>Load a single named asset from a bundle.</summary>
        public UnityEngine.Object LoadAsset(string bundleName, string assetName)
        {
            AssetBundle bundle = LoadWithDependencies(bundleName);
            UnityEngine.Object asset = bundle.LoadAsset(assetName);
            if (asset == null)
            {
                throw new InvalidOperationException(
                    $"asset '{assetName}' not found in bundle '{bundleName}'");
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

        /// <summary>First asset of the given type in the bundle, or null.</summary>
        public T LoadFirst<T>(string bundleName) where T : UnityEngine.Object
        {
            AssetBundle bundle = LoadWithDependencies(bundleName);
            T[] assets = bundle.LoadAllAssets<T>();
            return assets.Length > 0 ? assets[0] : null;
        }

        public void Unload(string bundleName, bool unloadAllLoadedObjects = false)
        {
            if (_loaded.TryGetValue(bundleName, out AssetBundle bundle))
            {
                bundle.Unload(unloadAllLoadedObjects);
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
        }
    }
}
