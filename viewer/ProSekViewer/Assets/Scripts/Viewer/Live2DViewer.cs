using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using ProSek.Core;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Renders one local model. Authored inputs drive Core deformation; the same
    /// deformed meshes feed both the clipping atlas and the visible renderers.
    /// </summary>
    public partial class Live2DViewer : MonoBehaviour
    {
        /// <summary>World-space height the model is normalized to.</summary>
        public float TargetHeight = 2.2f;

        /// <summary>
        /// Diagnostic: draw every layer as a flat untextured colour and log its
        /// bounds. A missing drawable then shows as a hole in a silhouette instead
        /// of looking like a shading problem.
        /// </summary>
        public bool DebugFlat;

        private sealed class Layer
        {
            public int Index;
            public Mesh Mesh;
            public MeshRenderer Renderer;
            public Material Material;
            public Vector3[] Positions;
            public float[] Scratch;
            public bool MaskSource;
        }

        // JsonUtility handles fixed model3 fields. Optional motion group names
        // are dynamic and are read separately for embedded preview timing.
#pragma warning disable CS0649
        [Serializable]
        private class Model3File
        {
            public int Version;
            public FileReferences FileReferences;
            public Group[] Groups;
        }

        [Serializable]
        private class FileReferences
        {
            public string Moc;
            public string[] Textures;
            public string Physics;
        }

        [Serializable]
        private class Group
        {
            public string Target;
            public string Name;
            public string Id;
            public string[] Ids;
        }

#pragma warning restore CS0649

        private enum Blend
        {
            Normal,
            Additive,
            Multiplicative,
        }

        private Live2DModel _model;
        private Shader _shader;
        private Texture2D[] _textures;
        private Transform _root;
        private readonly List<Layer> _layers = new List<Layer>();
        private readonly Dictionary<Texture2D, (TextureWrapMode u, TextureWrapMode v)> _wrapModes = new();
        private string _bundleName;
        private string _lastError;
        private Vector2 _center;
        private float _scale = 1f;
        private int _maskedDrawables;

        private string[] _eyeBlinkIds = Array.Empty<string>();
        private string[] _lipSyncIds = Array.Empty<string>();
        private float _time;
        private float _nextBlink = 2f;
        private float _blinkStart = -1f;
        private float _mouthOpen;
        private float _mouthTarget;

        public bool IsLoaded => _model != null;
        public Live2DModel Model => _model;
        public string BundleName => _bundleName;
        public string LastError => _lastError;
        public int DrawableCount => _layers.Count;
        public int MaskedDrawableCount => _maskedDrawables;
        public int TextureCount => _textures != null ? _textures.Length : 0;
        public int ParameterCount => _model != null ? _model.ParameterCount : 0;
        public uint MocVersion => _model != null ? _model.MocVersion : 0;

        /// <summary>Load a <c>live2d/model/&lt;name&gt;</c> bundle and build its meshes.</summary>
        public bool Load(PjskBundleLoader loader, string bundleName)
        {
            Clear();
            _lastError = null;
            _bundleName = bundleName;

            try
            {
                AssetBundle bundle = loader.LoadWithDependencies(bundleName);
                TextAsset mocAsset = null;
                TextAsset modelAsset = null;
                var textures = new List<Texture2D>();
                var previews = new List<TextAsset>();
                foreach (UnityEngine.Object asset in bundle.LoadAllAssets())
                {
                    if (asset is TextAsset text)
                    {
                        string stem = DataStem(text.name);
                        if (stem.EndsWith(PjskGeneratedConfig.Live2DMocExtension, StringComparison.OrdinalIgnoreCase))
                        {
                            mocAsset = text;
                        }
                        else if (stem.EndsWith(PjskGeneratedConfig.Live2DModelExtension, StringComparison.OrdinalIgnoreCase))
                        {
                            modelAsset = text;
                        }
                        else if (IsPreview(stem)) previews.Add(text);
                    }
                    else if (asset is Texture2D texture)
                    {
                        textures.Add(texture);
                    }
                }

                if (mocAsset == null)
                {
                    _lastError = $"no .moc3 asset in '{bundleName}'";
                    return false;
                }

                Model3File model3 = null;
                if (modelAsset != null)
                {
                    try
                    {
                        string text = modelAsset.text;
                        model3 = JsonUtility.FromJson<Model3File>(text);
                        if (previews.Count > 0 && modelAsset.dataSize <= MaxJson && text.Contains("\"Motions\""))
                            _motionFiles = ReadMotionFiles(text);
                    }
                    catch (Exception e)
                    {
                        string section = model3 == null ? "model3" : "model3 motion settings";
                        Debug.LogWarning($"[ProSek] {bundleName}: {section} unreadable: {e.Message}");
                    }
                }
                ReadGroups(model3);

                // The model3 lists its textures in drawable index order; the bundle
                // names them texture_00, texture_01... Sorting by name is the same
                // order, so it is the fallback when the JSON is missing.
                textures.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
                _textures = OrderTextures(textures, model3);

                _shader = Shader.Find(PjskGeneratedConfig.Live2DSubstituteShader);
                if (_shader == null)
                {
                    _lastError = $"shader {PjskGeneratedConfig.Live2DSubstituteShader} not found";
                    return false;
                }

                _model = PjskLive2DCore.CreateWithHandle(() => new Live2DModel(mocAsset.bytes), out _nativeModel);
                if (_nativeModel == IntPtr.Zero) throw new InvalidOperationException("Core model unavailable");
                if (!_model.TryGetBounds(out Vector2 min, out Vector2 max))
                {
                    _lastError = "model has no vertices";
                    Clear();
                    return false;
                }
                _center = (min + max) * 0.5f;
                float height = max.y - min.y;
                _scale = height > 0.0001f ? TargetHeight / height : 1f;

                _root = new GameObject("Live2D_" + bundleName).transform;
                _root.SetParent(transform, false);
                BuildLayers();
                BuildMasks();
                InitPreview(previews, model3?.FileReferences?.Physics);
                UpdateLayers();
                Debug.Log($"[ProSek] live2d {bundleName}: {_layers.Count} drawables, " +
                          $"{_textures.Length} textures, {_maskedDrawables} masked, " +
                          $"{_model.ParameterCount} parameters, canvas {_model.CanvasSize.X:F0}x{_model.CanvasSize.Y:F0}");
                return true;
            }
            catch (Exception e)
            {
                _lastError = e.Message;
                Debug.LogError($"[ProSek] live2d {bundleName}: {e}");
                Clear();
                return false;
            }
        }

        /// <summary>Drop the model, its meshes, materials and root object.</summary>
        public void Clear()
        {
            if (_root != null) _root.gameObject.SetActive(false);
            ReleasePreview();
            ReleaseMasks();
            MaskWarning = null;
            _nativeModel = IntPtr.Zero;
            foreach (Layer layer in _layers)
            {
                if (layer.Material != null)
                {
                    Destroy(layer.Material);
                }
                if (layer.Mesh != null)
                {
                    Destroy(layer.Mesh);
                }
            }
            _layers.Clear();
            if (_root != null)
            {
                Destroy(_root.gameObject);
                _root = null;
            }
            if (_model != null)
            {
                _model.Dispose();
                _model = null;
            }
            foreach (var item in _wrapModes)
            {
                if (item.Key == null) continue;
                item.Key.wrapModeU = item.Value.u;
                item.Key.wrapModeV = item.Value.v;
            }
            _wrapModes.Clear();
            _textures = null;
            _maskedDrawables = 0;
        }

        /// <summary>Mouth opening for lip sync, 0..1. Decays back to closed.</summary>
        public void SetMouthOpen(float value)
        {
            if (!Finite(value)) return;
            _mouthTarget = Mathf.Clamp01(value);
            _mouthFresh = true;
        }

        private void OnDestroy()
        {
            Clear();
        }

        private void ReadGroups(Model3File model3)
        {
            var eye = new List<string>();
            var lip = new List<string>();
            if (model3 != null && model3.Groups != null)
            {
                foreach (Group group in model3.Groups)
                {
                    if (group == null || string.IsNullOrEmpty(group.Name) ||
                        (!string.IsNullOrEmpty(group.Target) && group.Target != "Parameter"))
                    {
                        continue;
                    }
                    string[] ids = group.Ids;
                    if ((ids == null || ids.Length == 0) && !string.IsNullOrEmpty(group.Id))
                    {
                        ids = new[] { group.Id };
                    }
                    if (ids == null)
                    {
                        continue;
                    }
                    if (group.Name == "EyeBlink")
                    {
                        eye.AddRange(ids);
                    }
                    else if (group.Name == "LipSync")
                    {
                        lip.AddRange(ids);
                    }
                }
            }
            if (eye.Count == 0) eye.AddRange(new[] { "ParamEyeLOpen", "ParamEyeROpen" });
            if (lip.Count == 0) lip.AddRange(new[] { "ParamMouthOpenY", "PARAM_MOUTH_OPEN_Y" });
            _eyeBlinkIds = eye.ToArray();
            _lipSyncIds = lip.ToArray();
        }

        private Texture2D[] OrderTextures(List<Texture2D> textures, Model3File model3)
        {
            string[] names = model3 != null && model3.FileReferences != null
                ? model3.FileReferences.Textures
                : null;
            if (names == null || names.Length == 0)
            {
                return textures.ToArray();
            }

            var ordered = new Texture2D[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                string file = names[i]?.Replace('\\', '/');
                if (string.IsNullOrWhiteSpace(file)) continue;
                string leaf = Path.GetFileName(file), stem = Path.GetFileNameWithoutExtension(leaf);
                // An incorrect texture slot changes both the artwork and all masks
                // sourced from it. Never silently substitute the first texture.
                ordered[i] = textures.Find(t => t.name == file) ?? textures.Find(t => t.name == leaf) ??
                    textures.Find(t => t.name == stem) ?? textures.Find(t =>
                        string.Equals(t.name, leaf, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.name, stem, StringComparison.OrdinalIgnoreCase));
            }
            return ordered;
        }

        private void BuildLayers()
        {
            for (int i = 0; i < _model.DrawableCount; i++)
            {
                int vertexCount = _model.VertexCounts[i];
                int indexCount = _model.IndexCounts[i];
                if (_model.MaskCounts[i] > 0)
                {
                    _maskedDrawables++;
                }
                if (vertexCount == 0 || indexCount == 0)
                {
                    continue;
                }

                int textureIndex = _model.TextureIndices[i];
                Texture2D texture = (uint)textureIndex < _textures.Length ? _textures[textureIndex] : null;
                if (!DebugFlat && texture == null)
                    throw new InvalidDataException($"Missing texture slot {textureIndex} for drawable {i}.");
                float[] raw = _model.GetVertices(i);
                var positions = new Vector3[vertexCount];
                for (int v = 0; v < vertexCount; v++)
                {
                    positions[v] = ToWorld(raw[v * 2], raw[v * 2 + 1]);
                }

                // Cubism UVs are bottom-left origin, the same convention Unity
                // textures use, so they are copied as-is (the reference raylib
                // renderer flips them only because raylib's origin is top-left).
                var sourceUvs = _model.UvsOf(i);
                var uvs = new Vector2[vertexCount];
                for (int v = 0; v < vertexCount; v++)
                {
                    uvs[v] = new Vector2(sourceUvs[v].X, sourceUvs[v].Y);
                }

                var mesh = new Mesh
                {
                    name = $"live2d_{i:000}",
                    indexFormat = vertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                };
                mesh.vertices = positions;
                mesh.uv = uvs;
                mesh.triangles = _model.IndicesOf(i);
                // SetVertices updates these tight bounds for mask projection, too.
                mesh.MarkDynamic();

                var material = new Material(_shader)
                {
                    name = $"live2d_{i:000}_{_model.DrawableIds[i]}",
                };
                if (!DebugFlat)
                {
                    // Wrapping would smear neighbouring parts along UV edges.
                    if (!_wrapModes.ContainsKey(texture))
                    {
                        _wrapModes.Add(texture, (texture.wrapModeU, texture.wrapModeV));
                        texture.wrapModeU = texture.wrapModeV = TextureWrapMode.Clamp;
                    }
                    material.mainTexture = texture;
                }
                material.SetColor("_MultiplyColor", Color.white);
                material.SetColor("_ScreenColor", Color.black);
                ApplyBlend(material, BlendModeOf(i));

                if (DebugFlat)
                {
                    // Untextured: whatever is submitted shows up as a solid patch,
                    // so a layer the GPU never draws is visibly absent.
                    material.mainTexture = null;
                    material.SetColor("_MultiplyColor", DebugColor(i));
                    Debug.Log($"[Live2D] layer {i,3} {_model.DrawableIds[i],-18} " +
                              $"v={vertexCount,5} tri={indexCount / 3,5} " +
                              $"order={_model.RenderOrders[i],3} " +
                              $"op={_model.Opacities[i]:F2} mask={_model.MaskCounts[i]} " +
                              $"bbox={BoundsOf(positions)}");
                }

                var go = new GameObject($"drawable_{i:000}");
                go.transform.SetParent(_root, false);
                var filter = go.AddComponent<MeshFilter>();
                filter.sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.sortingOrder = _model.RenderOrders[i];
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

                _layers.Add(new Layer
                {
                    Index = i,
                    Mesh = mesh,
                    Renderer = renderer,
                    Material = material,
                    Positions = positions,
                    Scratch = new float[vertexCount * 2],
                });
            }
        }

        private Blend BlendModeOf(int drawable)
        {
            int mode = _model.BlendModes != null && drawable < _model.BlendModes.Length
                ? _model.BlendModes[drawable]
                : 0;
            switch (mode)
            {
                case PjskLive2DCore.ColorBlendAddCompatible:
                case PjskLive2DCore.ColorBlendAdd:
                case PjskLive2DCore.ColorBlendAddGlow:
                    return Blend.Additive;
                case PjskLive2DCore.ColorBlendMultiplyCompatible:
                case PjskLive2DCore.ColorBlendMultiply:
                    return Blend.Multiplicative;
            }

            // Older moc3 files carry only the constant flags; the v6 blend-mode
            // array is Normal for them, so fall back to the flags.
            int flags = _model.ConstantFlags[drawable];
            if ((flags & PjskLive2DCore.BlendAdditive) != 0)
            {
                return Blend.Additive;
            }
            if ((flags & PjskLive2DCore.BlendMultiplicative) != 0)
            {
                return Blend.Multiplicative;
            }
            return Blend.Normal;
        }

        private static void ApplyBlend(Material material, Blend blend)
        {
            // Premultiplied-alpha factors, matching the reference renderer:
            // normal One/OneMinusSrcAlpha, additive One/One, multiply DstColor/OneMinusSrcAlpha.
            switch (blend)
            {
                case Blend.Additive:
                    material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
                    material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One);
                    break;
                case Blend.Multiplicative:
                    material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.DstColor);
                    material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    break;
                default:
                    material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
                    material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    break;
            }
        }

        private Vector3 ToWorld(float x, float y)
        {
            return new Vector3((x - _center.x) * _scale, (y - _center.y) * _scale, 0f);
        }

        /// <summary>A stable, high-contrast colour per drawable index.</summary>
        private static Color DebugColor(int index)
        {
            float h = (index * 0.6180339f) % 1f;
            return Color.HSVToRGB(h, 0.85f, 1f);
        }

        /// <summary>Formatted world-space extent, for the debug log.</summary>
        private static string BoundsOf(Vector3[] points)
        {
            if (points.Length == 0)
            {
                return "empty";
            }
            Vector3 min = points[0];
            Vector3 max = points[0];
            for (int i = 1; i < points.Length; i++)
            {
                min = Vector3.Min(min, points[i]);
                max = Vector3.Max(max, points[i]);
            }
            return $"({min.x:F2},{min.y:F2})-({max.x:F2},{max.y:F2})";
        }

        private void LateUpdate()
        {
            if (_model == null)
            {
                return;
            }
            EvaluatePreview(Time.unscaledDeltaTime);
            _model.Refresh();
            System.Runtime.InteropServices.Marshal.Copy(PjskLive2DCore.csmGetRenderOrders(_nativeModel),
                _model.RenderOrders, 0, _model.DrawableCount);
            UpdateLayers();
        }

        private void UpdateLayers()
        {
            float[] opacities = _model.Opacities;
            int[] flags = _model.DynamicFlags;
            PjskLive2DCore.Vector4[] multiply = _model.MultiplyColors;
            PjskLive2DCore.Vector4[] screen = _model.ScreenColors;

            foreach (Layer layer in _layers)
            {
                int i = layer.Index;
                bool visible = (flags[i] & PjskLive2DCore.IsVisible) != 0 && opacities[i] > 0.001f;
                if (layer.Renderer.enabled != visible)
                {
                    layer.Renderer.enabled = visible;
                }
                if (!visible && !layer.MaskSource) continue;
                if (layer.Renderer.sortingOrder != _model.RenderOrders[i])
                    layer.Renderer.sortingOrder = _model.RenderOrders[i];

                _model.CopyVertices(i, layer.Scratch);
                int vertexCount = layer.Positions.Length;
                for (int v = 0; v < vertexCount; v++)
                {
                    layer.Positions[v] = ToWorld(layer.Scratch[v * 2], layer.Scratch[v * 2 + 1]);
                }
                layer.Mesh.SetVertices(layer.Positions);

                if (DebugFlat)
                {
                    continue;
                }
                layer.Material.SetFloat("_Opacity", opacities[i] * _pose.Opacity);
                // The multiply colour's alpha and the screen colour's alpha are
                // not used by the Core's own renderer (it forces 1 and 0), and
                // using them here would double-apply the drawable opacity.
                layer.Material.SetColor("_MultiplyColor",
                    new Color(multiply[i].X, multiply[i].Y, multiply[i].Z, 1f));
                layer.Material.SetColor("_ScreenColor",
                    new Color(screen[i].X, screen[i].Y, screen[i].Z, 0f));
            }
            RenderMasks();
        }

        /// <summary>Optional fallback only, never layered over a selected motion.</summary>
        private void AnimateIdle(float deltaTime)
        {
            _time += deltaTime;
            float t = _time;

            Set("ParamAngleX", Mathf.Sin(t * 0.60f) * 10f);
            Set("ParamAngleY", Mathf.Sin(t * 0.45f + 1.3f) * 6f);
            Set("ParamAngleZ", Mathf.Sin(t * 0.80f + 0.7f) * 4f);
            Set("ParamBodyAngleX", Mathf.Sin(t * 0.60f) * 6f);
            Set("ParamBodyAngleZ", Mathf.Sin(t * 0.50f + 2.0f) * 3f);
            Set("ParamBreath", 0.5f + 0.5f * Mathf.Sin(t * 1.6f));
            Set("ParamEyeBallX", Mathf.Sin(t * 0.30f) * 0.4f);
            Set("ParamEyeBallY", Mathf.Sin(t * 0.23f + 0.5f) * 0.2f);

            if (t >= _nextBlink)
            {
                _blinkStart = t;
                _nextBlink = t + 4.25f + 1.25f * Mathf.Sin(t * 2.7f);
            }
            float open = 1f;
            if (_blinkStart >= 0f)
            {
                float phase = (t - _blinkStart) / 0.18f;
                if (phase >= 1f)
                {
                    _blinkStart = -1f;
                }
                else
                {
                    // 1 -> 0 -> 1 over the blink window.
                    open = 1f - Mathf.Sin(phase * Mathf.PI);
                }
            }
            foreach (string id in _eyeBlinkIds)
            {
                Set(id, open);
            }
        }

        private void Set(string parameter, float value)
        {
            _pose.Set(parameter, value);
        }
    }
}
