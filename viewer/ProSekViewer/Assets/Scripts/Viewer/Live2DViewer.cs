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
    /// Renders one Live2D model from the game's bundles.
    ///
    /// The Cubism Core does the deformation: <see cref="Live2DModel"/> hands back
    /// a vertex position and UV array per drawable, and each drawable becomes a
    /// Unity mesh with its own material, texture, blend mode and sorting order.
    /// There is no skeleton and no skinning — Live2D is a stack of deformed
    /// quads, so updating the vertices every frame is the whole animation.
    ///
    /// v1 does not implement Cubism's stencil masks. Masked drawables (blush,
    /// clothing patterns, pupils clipped by eyelids) are drawn unmasked; the
    /// count is reported so a model that looks wrong can be diagnosed. Eye
    /// closing still works because the eyelid drawable covers the iris in render
    /// order, which is how these models are built.
    /// </summary>
    public class Live2DViewer : MonoBehaviour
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
        }

        // model3.json, only the parts this viewer reads. JsonUtility ignores the
        // rest (physics, layout, hit areas).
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
            public string Name;
            public string Id;
            public string[] Ids;
        }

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
                foreach (UnityEngine.Object asset in bundle.LoadAllAssets())
                {
                    if (asset is TextAsset text)
                    {
                        if (text.name.EndsWith(PjskGeneratedConfig.Live2DMocExtension, StringComparison.OrdinalIgnoreCase))
                        {
                            mocAsset = text;
                        }
                        else if (text.name.EndsWith(PjskGeneratedConfig.Live2DModelExtension, StringComparison.OrdinalIgnoreCase))
                        {
                            modelAsset = text;
                        }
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
                        model3 = JsonUtility.FromJson<Model3File>(modelAsset.text);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning($"[ProSek] {bundleName}: model3 unreadable: {e.Message}");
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

                _model = new Live2DModel(mocAsset.bytes);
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
            _textures = null;
            _maskedDrawables = 0;
        }

        /// <summary>Mouth opening for lip sync, 0..1. Decays back to closed.</summary>
        public void SetMouthOpen(float value)
        {
            _mouthTarget = Mathf.Clamp01(value);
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
                    if (group == null || string.IsNullOrEmpty(group.Name))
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
                string file = names[i];
                string stem = Path.GetFileNameWithoutExtension(file);
                Texture2D match = null;
                foreach (Texture2D texture in textures)
                {
                    if (texture.name == stem || texture.name == file)
                    {
                        match = texture;
                        break;
                    }
                }
                // A missing texture would leave that drawable untextured; the
                // first texture is at least a stable, visible fallback.
                ordered[i] = match != null
                    ? match
                    : (textures.Count > 0 ? textures[0] : null);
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
                // Vertices move every frame; keep the mesh CPU-side and give it a
                // generous bound so frustum culling never drops a deformed layer.
                mesh.MarkDynamic();
                mesh.bounds = new Bounds(Vector3.zero, new Vector3(TargetHeight * 4f, TargetHeight * 4f, 0.1f));

                var material = new Material(_shader)
                {
                    name = $"live2d_{i:000}_{_model.DrawableIds[i]}",
                };
                int textureIndex = _model.TextureIndices[i];
                if (_textures != null && _textures.Length > 0)
                {
                    Texture2D texture = _textures[Mathf.Clamp(textureIndex, 0, _textures.Length - 1)];
                    if (texture != null)
                    {
                        // Cubism models are UV-mapped inside one image; wrapping
                        // would smear neighbouring parts along the edges.
                        texture.wrapMode = TextureWrapMode.Clamp;
                        material.mainTexture = texture;
                    }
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
            AnimateIdle(Time.unscaledDeltaTime);
            _model.Refresh();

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
                if (!visible)
                {
                    continue;
                }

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
                layer.Material.SetFloat("_Opacity", opacities[i]);
                // The multiply colour's alpha and the screen colour's alpha are
                // not used by the Core's own renderer (it forces 1 and 0), and
                // using them here would double-apply the drawable opacity.
                layer.Material.SetColor("_MultiplyColor",
                    new Color(multiply[i].X, multiply[i].Y, multiply[i].Z, 1f));
                layer.Material.SetColor("_ScreenColor",
                    new Color(screen[i].X, screen[i].Y, screen[i].Z, 0f));
            }
        }

        /// <summary>
        /// A light idle: breathing, head sway, blinking. The game drives these
        /// from its own motion data, which is not part of the model bundle, so
        /// without this a loaded model stands perfectly still and looks broken.
        /// </summary>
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
                _nextBlink = t + UnityEngine.Random.Range(3.0f, 5.5f);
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

            // Lip sync is a target that falls back to closed; a caller feeding
            // audio calls SetMouthOpen every frame.
            _mouthOpen = Mathf.MoveTowards(_mouthOpen, _mouthTarget, deltaTime * 8f);
            _mouthTarget = Mathf.MoveTowards(_mouthTarget, 0f, deltaTime * 6f);
            foreach (string id in _lipSyncIds)
            {
                Set(id, _mouthOpen);
            }
        }

        private void Set(string parameter, float value)
        {
            _model.SetParameter(parameter, value);
        }
    }
}
