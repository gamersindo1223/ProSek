using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using static ProSek.Viewer.PjskLiveMonitorUpdater;

namespace ProSek.Viewer
{
    internal sealed partial class MonitorFeedRenderer
    {
        // Viewer-only composition. The setup flag has no tile count or layout contract.
        // Never silently replace a directed shot on the basis of that hint.
        internal static bool GridSupported => (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) != 0;
        readonly List<Renderer> _scratch = new(), _meshes = new();
        readonly List<(int first, int end, Bounds bounds)> _portraits = new();

        void RestoreVisibility(int start)
        {
            for (int i = _changed.Count - 1; i >= start; --i)
            {
                var (renderer, previous) = _changed[i];
                if (renderer) renderer.forceRenderingOff = previous;
            }
            _changed.RemoveRange(start, _changed.Count - start);
        }

        bool RenderGrid(PjskLiveMonitorUpdater owner)
        {
            if (!GridSupported || !owner.TryGetComponent(out CharacterPlayer cast) || cast.DancerCount < 2) return false;
            try
            {
                // Observe the already-routed sub view. Don't resurrect inactive inserts,
                // hidden imports, main-only actors or screens suppressed for feedback.
                var dancers = cast.Dancers;
                for (int i = 0; i < dancers.Count; ++i)
                {
                    var root = dancers[i];
                    if (!root || !root.activeInHierarchy) continue;
                    root.GetComponentsInChildren(false, _scratch);
                    int first = _meshes.Count;
                    Bounds fit = default;
                    bool found = false;
                    foreach (var r in _scratch)
                    {
                        if (!r || r.forceRenderingOff || !r.enabled || (_camera.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                        _meshes.Add(r);
                        if (!(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                        var b = r.bounds;
                        if (!(b.extents.sqrMagnitude > 1e-8f && b.extents.sqrMagnitude < 10000f)) continue;
                        if (found) fit.Encapsulate(b); else fit = b;
                        found = true;
                    }
                    if (found) _portraits.Add((first, _meshes.Count, fit));
                }
                // Bound the extra camera passes. An unsupported frame keeps the authored shot.
                int count = _portraits.Count;
                if (count < 2 || count > 12) return false;
                var target = _camera.targetTexture;
                int cols = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(count * (float)target.width / target.height)), 1, count);
                int rows = (count + cols - 1) / cols;
                int w = target.width / cols, h = target.height / rows;
                if (w < 8 || h < 8) return false;
                RenderTiles(target, cols, rows, w, h);
                return true;
            }
            finally { _scratch.Clear(); _meshes.Clear(); _portraits.Clear(); }
        }

        void RenderTiles(RenderTexture target, int cols, int rows, int w, int h)
        {
            // Camera.rect isn't a viewport when rendering into a targetTexture. Reuse one
            // pooled cell and copy only complete, same-format rectangles into the feed.
            var desc = target.descriptor;
            desc.width = w;
            desc.height = h;
            var tile = RenderTexture.GetTemporary(desc);
            var tr = _camera.transform;
            Vector3 origin = tr.position;
            var projection = _camera.projectionMatrix;
            var active = RenderTexture.active;
            int checkpoint = _changed.Count;
            try
            {
                RenderTexture.active = target;
                GL.Clear(true, true, _camera.backgroundColor);
                RenderTexture.active = active;
                _camera.targetTexture = tile;
                float aspect = (float)w / h;
                for (int i = 0; i < _portraits.Count; ++i)
                {
                    var (first, end, bounds) = _portraits[i];
                    for (int j = 0; j < _meshes.Count; ++j)
                        if (j < first || j >= end) SetHidden(_meshes[j], true);
                    float half = Mathf.Max(.01f, bounds.extents.magnitude * 1.08f) / Mathf.Min(1f, aspect);
                    const float angle = 32f;
                    float distance = half / Mathf.Sin(angle * Mathf.Deg2Rad * .5f);
                    tr.position = bounds.center - tr.forward * distance;
                    _camera.ResetWorldToCameraMatrix();
                    _camera.projectionMatrix = Matrix4x4.Perspective(angle, aspect, Mathf.Max(.001f, distance - 1.2f * half), distance + 1.2f * half);
                    _camera.ResetCullingMatrix();
                    _camera.Render();
                    int row = i / cols;
                    int across = Mathf.Min(cols, _portraits.Count - row * cols);
                    int x = (target.width - w * across) / 2 + i % cols * w;
                    int y = (target.height - h * rows) / 2 + (rows - 1 - row) * h;
                    Graphics.CopyTexture(tile, 0, 0, 0, 0, w, h, target, 0, 0, x, y);
                    RestoreVisibility(checkpoint);
                }
            }
            finally
            {
                RestoreVisibility(checkpoint);
                _camera.targetTexture = target;
                tr.position = origin;
                _camera.ResetWorldToCameraMatrix();
                _camera.projectionMatrix = projection;
                _camera.ResetCullingMatrix();
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(tile);
            }
        }

#if UNITY_EDITOR
        internal static void CheckGrid()
        {
            var root = new GameObject("Grid fixture") { hideFlags = HideFlags.HideAndDontSave };
            var owner = root.AddComponent<PjskLiveMonitorUpdater>();
            var cast = root.AddComponent<CharacterPlayer>();
            // Camera descendants are presentation props, deliberately excluded from feeds.
            var view = new GameObject("Main view");
            view.transform.SetParent(root.transform, false);
            var main = view.AddComponent<Camera>();
            main.enabled = false;
            main.cullingMask = 1 << 29;
            main.backgroundColor = Color.black;
            var feed = new MonitorFeedRenderer(null, 0, main, null);
            var screens = new List<Renderer>();
            var active = RenderTexture.active;
            var pixels = new Texture2D(256, 128, TextureFormat.RGBA32, false);
            Material red = null, blue = null;
            GameObject Box(Material material, float x)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.transform.SetParent(root.transform, false);
                go.transform.position = new Vector3(x, 0, 4);
                go.layer = 29;
                go.GetComponent<Renderer>().sharedMaterial = material;
                cast.AddProbeActor(go);
                return go;
            }
            Color Read(int x)
            {
                RenderTexture.active = feed.Image(SubImage) as RenderTexture;
                pixels.ReadPixels(new Rect(0, 0, 256, 128), 0, 0);
                pixels.Apply();
                RenderTexture.active = active;
                return pixels.GetPixel(x, 64);
            }
            try
            {
                red = new Material(Shader.Find("Unlit/Color")) { color = Color.red };
                blue = new Material(red) { color = Color.blue };
                var a = Box(red, -20).GetComponent<Renderer>();
                var b = Box(blue, 20).GetComponent<Renderer>();
                var hidden = Box(red, 0).GetComponent<Renderer>();
                hidden.forceRenderingOff = true;
                var cameraMatrix = main.projectionMatrix;
                owner.PerformerGrid = true;
                feed.Render(0f, 1 << SubImage, 0, screens, owner);
                var rt = feed.Image(SubImage);
                var left = Read(64);
                var right = Read(192);
                ViewerFeatureChecks.Require(rt && left.r > .9f && left.b < .05f && right.b > .9f && right.r < .05f,
                    $"two separate performer tiles: {left} / {right}, copy={SystemInfo.copyTextureSupport}, layers={a.gameObject.layer}/{b.gameObject.layer} bounds={a.bounds} / {b.bounds}");
                ViewerFeatureChecks.Require(!a.forceRenderingOff && !b.forceRenderingOff && hidden.forceRenderingOff &&
                    main.projectionMatrix == cameraMatrix && main.transform.position == Vector3.zero && !main.targetTexture &&
                    RenderTexture.active == active, "grid camera and visibility restoration");
                b.gameObject.SetActive(false);
                feed.Render(1f, 1 << SubImage, 0, screens, owner);
                ViewerFeatureChecks.Require(Read(64).maxColorComponent < .02f, "inactive performer returns to ordinary shot");
                b.gameObject.SetActive(true);
                owner.PerformerGrid = false;
                feed.Render(0f, 1 << SubImage, 0, screens, owner);
                ViewerFeatureChecks.Require(rt == feed.Image(SubImage) && Read(192).maxColorComponent < .02f, "restore untiled feed without reallocation");
            }
            finally
            {
                RenderTexture.active = active;
                feed.Release();
                cast.ForgetProbeActors();
                DestroyOwned(root); DestroyOwned(red); DestroyOwned(blue); DestroyOwned(pixels);
            }
        }
#endif
    }
}
