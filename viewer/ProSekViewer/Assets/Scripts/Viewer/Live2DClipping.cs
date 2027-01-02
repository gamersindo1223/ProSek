using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ProSek.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace ProSek.Viewer
{
    public partial class Live2DViewer
    {
        // One padded tile per distinct mask set. A local-space atlas works for orbit,
        // capture and multiple cameras without depending on the camera's stencil buffer.
        private sealed class MaskGroup
        {
            internal readonly List<Layer> Sources = new();
            internal readonly List<Layer> Targets = new();
            internal Vector4 Tile;
        }

        private static readonly int MaskUV = Shader.PropertyToID("_MaskUV");
        private static readonly int MaskTile = Shader.PropertyToID("_MaskTile");
        private static readonly int MaskMode = Shader.PropertyToID("_MaskMode");
        private readonly List<MaskGroup> _masks = new();
        private MaterialPropertyBlock _maskProperties;
        private Material _maskWriter;
        private RenderTexture _maskAtlas;
        private CommandBuffer _maskCommands;
        private IntPtr _nativeModel;
        internal int ClipGroups => _masks.Count;
        internal string MaskWarning { get; private set; }

        private static int[] ReadMaskSet(IntPtr table, int index, int count, int drawables)
        {
            if (table == IntPtr.Zero || index < 0 || index >= drawables || count <= 0 || count > drawables) return Array.Empty<int>();
            IntPtr row = Marshal.ReadIntPtr(table, index * IntPtr.Size);
            if (row == IntPtr.Zero) return Array.Empty<int>();
            int[] ids = PjskLive2DCore.ReadInts(row, count);
            Array.Sort(ids);
            int n = 0;
            foreach (int id in ids)
                if ((uint)id < drawables && (n == 0 || id != ids[n - 1])) ids[n++] = id;
            if (n != count) Array.Resize(ref ids, n);
            return ids;
        }

        private void BuildMasks()
        {
            if (_maskedDrawables == 0 || DebugFlat) return;
            IntPtr table;
            try { table = PjskLive2DCore.csmGetDrawableMasks(_nativeModel); }
            catch (EntryPointNotFoundException) { table = IntPtr.Zero; }
            if (table == IntPtr.Zero || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                MaskWarning = "Clipping unavailable: missing mask table or GPU.";
                return;
            }

            var byIndex = new Layer[_model.DrawableCount];
            foreach (var layer in _layers) byIndex[layer.Index] = layer;
            var sets = new Dictionary<string, MaskGroup>();
            foreach (var target in _layers)
            {
                int i = target.Index, count = _model.MaskCounts[i];
                if (count <= 0) continue;
                var ids = ReadMaskSet(table, i, count, byIndex.Length);
                if (ids.Length == 0)
                {
                    MaskWarning = "Some mask references are missing.";
                    continue;
                }
                string key = string.Join(",", ids);
                if (!sets.TryGetValue(key, out var group))
                {
                    group = new MaskGroup();
                    sets.Add(key, group);
                    _masks.Add(group);
                    foreach (int id in ids)
                    {
                        var source = byIndex[id];
                        if (source == null) continue;
                        source.MaskSource = true;
                        group.Sources.Add(source);
                    }
                }
                group.Targets.Add(target);
            }
            if (_masks.Count == 0) return;

            int grid = Mathf.CeilToInt(Mathf.Sqrt(_masks.Count));
            int tile = Mathf.Min(512, Mathf.Min(4096, SystemInfo.maxTextureSize) / grid);
            if (tile < 8)
            {
                MaskWarning = "Clipping unavailable: too many mask sets for this GPU.";
                ReleaseMasks();
                return;
            }
            int size = tile * grid;
            var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8) &&
                         SystemInfo.SupportsBlendingOnRenderTextureFormat(RenderTextureFormat.R8)
                ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
            _maskAtlas = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
            {
                name = "Live2D coverage", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
            };
            if (!_maskAtlas.Create())
            {
                MaskWarning = "Clipping unavailable: atlas allocation failed.";
                ReleaseMasks();
                return;
            }
            _maskWriter = new Material(_shader) { name = "Live2D mask union" };
            _maskWriter.SetFloat(MaskMode, 2f);
            _maskCommands = new CommandBuffer { name = "Live2D clipping" };
            _maskProperties = new MaterialPropertyBlock();
            for (int k = 0; k < _masks.Count; k++)
            {
                var group = _masks[k];
                // Leave a transparent gutter around each source to isolate bilinear taps.
                group.Tile = new Vector4(tile - 4, tile - 4, k % grid * tile + 2, k / grid * tile + 2) / size;
                foreach (var target in group.Targets)
                {
                    target.Material.SetTexture("_MaskTex", _maskAtlas);
                    target.Material.SetVector(MaskTile, group.Tile);
                    bool inverted = (_model.ConstantFlags[target.Index] & PjskLive2DCore.IsInvertedMask) != 0;
                    target.Material.SetFloat(MaskMode, inverted ? -1f : 1f);
                }
            }
        }

        private static Vector4 MaskTransform(Vector2 min, Vector2 max)
        {
            float x = 1f / Mathf.Max(max.x - min.x, 1e-6f);
            float y = 1f / Mathf.Max(max.y - min.y, 1e-6f);
            return new Vector4(x, y, -min.x * x, -min.y * y);
        }

        // Fit the area actually sampled, not a potentially much larger mask mesh.
        // Reserve a texel on each side so a target at the edge of an opaque source
        // never filters against the empty gutter. The writer clips to this window.
        private static bool MaskWindow(Bounds source, Bounds target, float pixels, out Vector4 map)
        {
            Vector2 min = Vector2.Max(source.min, target.min);
            Vector2 max = Vector2.Min(source.max, target.max);
            Vector2 span = max - min;
            if (!(span.x > 0 && span.y > 0) || !Finite(span.x) || !Finite(span.y))
            {
                map = default;
                return false;
            }
            Vector2 pad = span / Mathf.Max(1, pixels - 2);
            map = MaskTransform(min - pad, max + pad);
            return true;
        }

        private void RenderMasks()
        {
            if (_maskCommands == null) return;
            if (!_maskAtlas.IsCreated() && !_maskAtlas.Create()) return;
            var cmd = _maskCommands;
            cmd.Clear();
            cmd.SetRenderTarget(_maskAtlas);
            cmd.ClearRenderTarget(false, true, Color.clear);
            foreach (var group in _masks)
            {
                if (group.Sources.Count == 0) continue;
                Bounds bounds = group.Sources[0].Mesh.bounds;
                for (int i = 1; i < group.Sources.Count; i++) bounds.Encapsulate(group.Sources[i].Mesh.bounds);
                Bounds visible = default;
                bool any = false;
                foreach (var target in group.Targets)
                {
                    if (!target.Renderer.enabled) continue;
                    if (!any) visible = target.Mesh.bounds;
                    else visible.Encapsulate(target.Mesh.bounds);
                    any = true;
                }
                // A skipped group stays clear: zero coverage, one when inverted.
                if (!any || !MaskWindow(bounds, visible, group.Tile.x * _maskAtlas.width, out var map)) continue;
                _maskProperties.SetVector(MaskUV, map);
                _maskProperties.SetVector(MaskTile, group.Tile);
                foreach (var source in group.Sources)
                {
                    if (source.Material.mainTexture == null) continue;
                    _maskProperties.SetTexture("_MainTex", source.Material.mainTexture);
                    cmd.DrawMesh(source.Mesh, Matrix4x4.identity, _maskWriter, 0, 0, _maskProperties);
                }
                foreach (var target in group.Targets) target.Material.SetVector(MaskUV, map);
            }
            var previous = RenderTexture.active;
            try { Graphics.ExecuteCommandBuffer(cmd); }
            finally { RenderTexture.active = previous; }
        }

        private void ReleaseMasks()
        {
            _maskCommands?.Release();
            _maskCommands = null;
            _maskProperties = null;
            if (_maskWriter != null) Destroy(_maskWriter);
            if (_maskAtlas != null)
            {
                _maskAtlas.Release();
                Destroy(_maskAtlas);
            }
            _maskWriter = null;
            _maskAtlas = null;
            _masks.Clear();
        }
    }
}
