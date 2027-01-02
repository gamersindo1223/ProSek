using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;
using static ProSek.Viewer.PjskLiveMonitorUpdater;

namespace ProSek.Viewer
{
    // Deliberately not a CharacterPlayer dancer, MV stage or time sink. Only the instance
    // and its local material copies belong here; the bundle loader owns meshes/textures.
    internal sealed class SceneDisplayScenery : IDisposable
    {
        internal GameObject Root { get; private set; }
        readonly HashSet<Material> _owned = new();

        internal static GameObject[] Prefabs(AssetBundle bundle, string kind)
        {
            if (!bundle) throw new InvalidOperationException("Bundle unavailable");
            string preferred = kind == "Stage" ? "stage.prefab" : kind == "Deco" ? "decoration.prefab" : null;
            var paths = bundle.GetAllAssetNames();
            if (preferred != null)
                foreach (string path in paths)
                    if (path.Equals(preferred, StringComparison.OrdinalIgnoreCase) ||
                        path.EndsWith("/" + preferred, StringComparison.OrdinalIgnoreCase))
                    {
                        var prefab = bundle.LoadAsset<GameObject>(path);
                        if (prefab) return new[] { prefab };
                    }
            var prefabs = new List<GameObject>();
            foreach (string path in paths)
            {
                if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                var prefab = bundle.LoadAsset<GameObject>(path);
                if (!prefab) continue;
                prefabs.Add(prefab);
                if (preferred != null) break;
            }
            return prefabs.Count > 0 ? prefabs.ToArray() : bundle.LoadAllAssets<GameObject>();
        }

        // Prepare underneath an inactive parent. A malformed replacement must not
        // take down the last good backdrop or briefly steal the camera/listener.
        internal static SceneDisplayScenery Create(string label, GameObject[] prefabs, bool remap)
        {
            var scene = new SceneDisplayScenery { Root = new GameObject(label) };
            var root = scene.Root;
            root.SetActive(false);
            try
            {
                foreach (var prefab in prefabs)
                {
                    if (!prefab) continue;
                    var child = Object.Instantiate(prefab, root.transform, false);
                    child.name = prefab.name;
                    child.SetActive(true);
                }
                if (root.transform.childCount == 0) throw new InvalidOperationException("No scenery prefab");
                foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                foreach (var listener in root.GetComponentsInChildren<AudioListener>(true)) listener.enabled = false;
                foreach (var source in root.GetComponentsInChildren<AudioSource>(true)) source.enabled = false;
                foreach (var video in root.GetComponentsInChildren<VideoPlayer>(true)) video.enabled = false;
                var renderers = root.GetComponentsInChildren<Renderer>(true);
                foreach (var renderer in renderers)
                    if (renderer.name.IndexOf("lookat_axis", StringComparison.OrdinalIgnoreCase) >= 0) renderer.enabled = false;
                if (remap) scene.Remap(renderers);
                return scene;
            }
            catch { scene.Dispose(); throw; }
        }

        void Remap(Renderer[] renderers)
        {
            // Apply may set UV flags even on supported shaders. Give it private inputs
            // so a shared stage material cannot be changed in another scene or actor.
            foreach (var r in renderers)
            {
                var slots = r.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i]) slots[i] = Copy(slots[i]);
                r.sharedMaterials = slots;
                if (r is ParticleSystemRenderer ps && ps.trailMaterial) ps.trailMaterial = Copy(ps.trailMaterial);
            }
            var inputs = new HashSet<Material>(_owned);
            try { PjskMaterialRemap.Apply(Root, false); }
            finally
            {
                foreach (var r in renderers)
                {
                    foreach (var m in r.sharedMaterials) if (m) { _owned.Add(m); inputs.Remove(m); }
                    if (r is ParticleSystemRenderer ps && ps.trailMaterial)
                    {
                        _owned.Add(ps.trailMaterial);
                        inputs.Remove(ps.trailMaterial);
                    }
                }
                foreach (var discarded in inputs) { _owned.Remove(discarded); DestroyOwned(discarded); }
            }
        }

        Material Copy(Material m)
        {
            var copy = new Material(m) { name = m.name, hideFlags = HideFlags.HideAndDontSave };
            _owned.Add(copy);
            return copy;
        }

        internal static void Replace(ref SceneDisplayScenery current, SceneDisplayScenery next)
        {
            current?.Dispose();
            current = next;
            if (current != null) current.Root.SetActive(true);
        }

        public void Dispose()
        {
            if (Root) Root.SetActive(false);
            DestroyOwned(Root);
            Root = null;
            foreach (var material in _owned) DestroyOwned(material);
            _owned.Clear();
        }
    }
}
