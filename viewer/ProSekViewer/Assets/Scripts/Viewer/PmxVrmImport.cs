using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Xml;
using System.Xml.Linq;
using LibMMD.Model;
using LibMMD.Reader;
using LibMMD.Unity3D;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    internal sealed class PmxVrmAssets : MonoBehaviour
    {
        internal readonly List<Object> Owned = new List<Object>();
        internal readonly Dictionary<string, Transform> Bones = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);

        void OnDestroy()
        {
            foreach (var asset in Owned)
            {
                if (!asset) continue;
                if (Application.isPlaying) Destroy(asset);
                else DestroyImmediate(asset);
            }
            Owned.Clear();
        }
    }

    internal static class PmxVrmImport
    {
        internal static Dictionary<string, Transform> Bones(GameObject model)
        {
            var assets = model ? model.GetComponent<PmxVrmAssets>() : null;
            return assets != null && assets.Bones.Count > 0 ? assets.Bones : null;
        }

        static void Require(bool ok, string msg)
        {
            if (!ok) throw new InvalidDataException(msg);
        }

        // Unity 2022.3 omits a blend-shape entry if all three of its delta
        // vectors are below its packing epsilon. These position-only meshes have
        // no tangent stream. Keep the entry alive in that unused delta channel,
        // leaving the position, normal, 100% frame and playback weights intact.
        internal static void AddPositionFrame(Mesh mesh, string name, Vector3[] delta, ref Vector3[] retention)
        {
            bool needed = false;
            for (int i = 0; i < delta.Length; ++i)
            {
                Vector3 v = delta[i];
                if (v.Equals(Vector3.zero) || v.sqrMagnitude > 1.01e-10f) continue;
                if (!needed)
                {
                    Require(!mesh.HasVertexAttribute(VertexAttribute.Tangent), "Position-only morph requires an unused tangent channel.");
                    if (retention == null || retention.Length != delta.Length) retention = new Vector3[delta.Length];
                    else Array.Clear(retention, 0, retention.Length);
                    needed = true;
                }
                retention[i] = new Vector3(0, 0, 2e-5f);
            }
            mesh.AddBlendShapeFrame(name, 100f, delta, null, needed ? retention : null);
        }

        // ── PMX / PMD Loader (via LibMMD) ──────────────────────────────────────────────
        public static GameObject LoadPmx(string path, Transform parent)
        {
            Require(!string.IsNullOrWhiteSpace(path) && File.Exists(path), "PMX/PMD file not found.");
            string fullPath = Path.GetFullPath(path);
            string baseDir = Path.GetDirectoryName(fullPath) ?? "";
            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            Require(ext == ".pmx" || ext == ".pmd", "Expected a .pmx or .pmd file.");

            RawMMDModel raw;
            using (var reader = new BinaryReader(File.OpenRead(fullPath)))
            {
                long length = reader.BaseStream.Length;
                Require(length > 0 && length <= (128 << 20), "Invalid PMX/PMD file size.");
                var cfg = new ModelConfig();
                raw = ext == ".pmx" ? new PMXReader().Read(reader, cfg) : new PMDReader().Read(reader, cfg);
            }

            var vertices = raw.Vertices;
            Require(vertices != null && vertices.Length > 0 && raw.TriangleIndexes != null && raw.TriangleIndexes.Length > 0 && raw.Bones != null && raw.Bones.Length > 0, "Empty PMX/PMD model.");

            string modelName = string.IsNullOrWhiteSpace(raw.Name) ? Path.GetFileNameWithoutExtension(fullPath) : raw.Name.Trim();
            var root = new GameObject(modelName);
            root.SetActive(false);
            var owner = root.AddComponent<PmxVrmAssets>();
            try
            {
                var bones = new Transform[raw.Bones.Length];
                for (int i = 0; i < bones.Length; i++)
                {
                    int depth = 0;
                    for (int p = i; p != -1; p = raw.Bones[p].ParentIndex)
                    {
                        Require((uint)p < (uint)bones.Length, "Invalid PMX/PMD skeleton parent.");
                        Require(++depth <= 128, "Deep or cyclic PMX/PMD skeleton.");
                    }
                    var b = raw.Bones[i];
                    var t = bones[i] = new GameObject(string.IsNullOrWhiteSpace(b.Name) ? "Bone_" + i : b.Name).transform;
                    t.SetParent(root.transform, false);
                    t.localPosition = b.Position;
                }
                for (int i = 0; i < bones.Length; i++)
                {
                    int p = raw.Bones[i].ParentIndex;
                    if (p >= 0 && p < bones.Length) bones[i].SetParent(bones[p], true);
                }

                if (ext != ".pmx" || !PmxHumanoid.Restore(raw.DescriptionEn, bones, owner.Bones))
                {
                    // Unannotated PMX and PMD keep the original Japanese name fallback.
                    var byExact = new Dictionary<string, Transform>(StringComparer.Ordinal);
                    foreach (var t in bones) byExact.TryAdd(t.name, t);
                    foreach (var kv in MMDModel.Unity_MMDBoneNameDictionary)
                        if (!string.IsNullOrWhiteSpace(kv.Value) && byExact.TryGetValue(kv.Value, out var tr))
                            owner.Bones[kv.Key] = tr;
                    if (!owner.Bones.ContainsKey("UpperChest") && byExact.TryGetValue("\u4e0a\u534a\u8eab\uff12", out var uc2))
                        owner.Bones["UpperChest"] = uc2;
                }

                var weights = new BoneWeight[vertices.Length];
                int ClampIdx(int idx, float w) => (w > 0f && (uint)idx < (uint)bones.Length) ? idx : 0;
                for (int i = 0; i < vertices.Length; i++)
                {
                    var w = MMDModel.ConvertBoneWeight(vertices[i].SkinningOperator);
                    w.boneIndex0 = ClampIdx(w.boneIndex0, w.weight0);
                    w.boneIndex1 = ClampIdx(w.boneIndex1, w.weight1);
                    w.boneIndex2 = ClampIdx(w.boneIndex2, w.weight2);
                    w.boneIndex3 = ClampIdx(w.boneIndex3, w.weight3);
                    float sum = w.weight0 + w.weight1 + w.weight2 + w.weight3;
                    if (sum > 1e-5f) { w.weight0 /= sum; w.weight1 /= sum; w.weight2 /= sum; w.weight3 /= sum; }
                    else { w.boneIndex0 = 0; w.weight0 = 1f; }
                    weights[i] = w;
                }

                var mesh = new Mesh { name = modelName };
                owner.Owned.Add(mesh);
                if (vertices.Length > ushort.MaxValue) mesh.indexFormat = IndexFormat.UInt32;
                var verts = new Vector3[vertices.Length];
                var norms = new Vector3[vertices.Length];
                var uvs = new Vector2[vertices.Length];
                for (int i = 0; i < vertices.Length; i++)
                {
                    verts[i] = vertices[i].Coordinate;
                    norms[i] = vertices[i].Normal.sqrMagnitude > 1e-8f ? vertices[i].Normal.normalized : Vector3.up;
                    uvs[i] = new Vector2(vertices[i].UvCoordinate.x, 1f - vertices[i].UvCoordinate.y);
                }
                mesh.vertices = verts;
                mesh.normals = norms;
                mesh.uv = uvs;
                mesh.bindposes = bones.Select(b => b.worldToLocalMatrix).ToArray();
                if (ext != ".pmx" || !PmxSkin.Restore(mesh, raw, weights)) mesh.boneWeights = weights;
                mesh.subMeshCount = raw.Parts.Length;
                for (int i = 0; i < raw.Parts.Length; i++)
                {
                    var part = raw.Parts[i];
                    mesh.SetTriangles(raw.TriangleIndexes, part.BaseShift, part.TriangleIndexNum, i, false);
                }
                mesh.RecalculateBounds();

                if (raw.Morphs != null)
                {
                    var delta = new Vector3[vertices.Length];
                    Vector3[] retention = null;
                    var usedNames = new HashSet<string>(StringComparer.Ordinal);
                    int shapeBudget = 32_000_000;
                    foreach (var shape in raw.Morphs)
                    {
                        if (shape == null || shape.Type != Morph.MorphType.MorphTypeVertex || shape.MorphDatas == null || shape.MorphDatas.Length == 0) continue;
                        if (shapeBudget < vertices.Length) break;
                        shapeBudget -= vertices.Length;
                        string sname = string.IsNullOrWhiteSpace(shape.Name) ? "Morph_" + usedNames.Count : shape.Name.Trim();
                        while (!usedNames.Add(sname)) sname += "_";
                        Array.Clear(delta, 0, delta.Length);
                        foreach (Morph.VertexMorphData value in shape.MorphDatas)
                        {
                            if ((uint)value.VertexIndex < (uint)delta.Length)
                                delta[value.VertexIndex] = value.Offset;
                        }
                        AddPositionFrame(mesh, sname, delta, ref retention);
                    }
                }

                var shader = Resources.Load<Shader>("ProSekGmdl");
                Require(shader && shader.isSupported, "Missing ProSekGmdl shader.");
                var texLoader = new TextureLoader(baseDir);
                var ownedTex = new HashSet<Texture>();
                var mats = new Material[raw.Parts.Length];
                for (int i = 0; i < raw.Parts.Length; i++)
                {
                    var src = raw.Parts[i].Material;
                    var mat = new Material(shader) { name = string.IsNullOrWhiteSpace(src.Name) ? "Material_" + i : src.Name };
                    owner.Owned.Add(mat);
                    var tint = src.DiffuseColor;
                    mat.SetColor("_Color", tint);
                    mat.SetFloat("_Cull", src.DrawDoubleFace ? 0f : (float)CullMode.Back);

                    Texture tex = null;
                    if (src.Texture != null && !string.IsNullOrWhiteSpace(src.Texture.TexturePath))
                    {
                        try { tex = texLoader.LoadTexture(src.Texture); } catch { }
                        if (tex && ownedTex.Add(tex)) owner.Owned.Add(tex);
                    }
                    if (tex) mat.SetTexture("_MainTex", tex);

                    bool transparent = tint.a < 0.999f;
                    if (transparent)
                    {
                        mat.SetOverrideTag("RenderType", "Transparent");
                        mat.SetFloat("_Transparent", 1f);
                        mat.SetFloat("_ZWrite", 0f);
                        mat.SetFloat("_SrcBlend", (float)BlendMode.One);
                        mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                        mat.SetFloat("_AlphaSrcBlend", (float)BlendMode.Zero);
                        mat.SetFloat("_AlphaDstBlend", (float)BlendMode.One);
                        mat.SetFloat("_OutlineWidth", 0f);
                        mat.renderQueue = 3000;
                    }
                    else if (tex)
                    {
                        mat.SetFloat("_Cutoff", 1f / 255f);
                        mat.SetOverrideTag("RenderType", "TransparentCutout");
                        mat.SetFloat("_OutlineWidth", 0.001f);
                        mat.renderQueue = 2450;
                    }
                    else
                    {
                        mat.SetFloat("_OutlineWidth", 0.001f);
                        mat.renderQueue = 2000;
                    }
                    mats[i] = mat;
                }

                var skin = new GameObject("Body").transform;
                skin.SetParent(root.transform, false);
                var smr = skin.gameObject.AddComponent<SkinnedMeshRenderer>();
                smr.bones = bones;
                smr.quality = SkinQuality.Auto;
                smr.rootBone = root.transform;
                smr.sharedMesh = mesh;
                smr.sharedMaterials = mats;

                root.transform.SetParent(parent, false);
                return root;
            }
            catch
            {
                ModelFormatImport.Release(root);
                throw;
            }
        }

        // ── VRM (0.x & 1.0) / Generic GLB Loader ──────────────────────────────────────
        public static GameObject LoadVrm(string path, Transform parent)
        {
            Require(!string.IsNullOrWhiteSpace(path) && File.Exists(path), "VRM file not found.");
            string fullPath = Path.GetFullPath(path);
            using var reader = new BinaryReader(File.OpenRead(fullPath));
            long size = reader.BaseStream.Length;
            Require(size >= 28 && size <= (128 << 20), "Invalid VRM/GLB file size.");
            Require(reader.ReadUInt32() == 0x46546c67 && reader.ReadUInt32() == 2, "Not a valid glTF 2.0 binary (.vrm/.glb).");
            reader.ReadUInt32(); // total length
            int jsonLen = reader.ReadInt32();
            Require(jsonLen > 0 && jsonLen <= (16 << 20) && reader.ReadUInt32() == 0x4e4f534a, "Invalid GLB JSON chunk.");
            byte[] jsonBytes = reader.ReadBytes(jsonLen);
            XElement doc;
            using (var jr = JsonReaderWriterFactory.CreateJsonReader(jsonBytes, new XmlDictionaryReaderQuotas { MaxDepth = 64, MaxStringContentLength = 1 << 20 }))
                doc = XElement.Load(jr);

            byte[] bin = Array.Empty<byte>();
            if (reader.BaseStream.Position + 8 <= size)
            {
                int binLen = reader.ReadInt32();
                uint binType = reader.ReadUInt32();
                if (binType == 0x004e4942 && binLen > 0 && reader.BaseStream.Position + binLen <= size)
                    bin = reader.ReadBytes(binLen);
            }

            var views = doc.Element("bufferViews")?.Elements().ToArray() ?? Array.Empty<XElement>();
            var accessors = doc.Element("accessors")?.Elements().ToArray() ?? Array.Empty<XElement>();
            var buffers = doc.Element("buffers")?.Elements().ToArray();
            Require(buffers?.Length == 1 && buffers[0].Element("uri") == null, "Expected one embedded glTF buffer.");
            var meshData = new GltfMeshData(accessors, views, bin, (int?)buffers[0].Element("byteLength") ?? 0);
            var images = doc.Element("images")?.Elements().ToArray() ?? Array.Empty<XElement>();
            var textures = doc.Element("textures")?.Elements().ToArray() ?? Array.Empty<XElement>();
            var samplers = doc.Element("samplers")?.Elements().ToArray() ?? Array.Empty<XElement>();
            var materials = doc.Element("materials")?.Elements().ToArray() ?? Array.Empty<XElement>();
            var meshes = doc.Element("meshes")?.Elements().ToArray() ?? Array.Empty<XElement>();
            var nodes = doc.Element("nodes")?.Elements().ToArray() ?? Array.Empty<XElement>();
            var skins = doc.Element("skins")?.Elements().ToArray() ?? Array.Empty<XElement>();
            Require(nodes.Length > 0 && nodes.Length <= 8192 && meshes.Length > 0, "Empty or excessive VRM/GLB model.");

            bool isVrm0 = doc.Element("extensions")?.Element("VRM") != null;
            // glTF (+Z forward, right-handed) -> Unity: flip X on positions/normals. VRM 0.x faces -Z in glTF, so flip X & Z.
            Vector3 ConvPos(float x, float y, float z) => isVrm0 ? new Vector3(x, y, -z) : new Vector3(-x, y, z);
            Quaternion ConvRot(float x, float y, float z, float w) => isVrm0
                ? new Quaternion(-x, -y, z, w).normalized
                : new Quaternion(x, -y, -z, w).normalized;

            int ViewOffset(int viewIdx, out int length, out int stride)
            {
                var v = views[viewIdx];
                int off = (int?)v.Element("byteOffset") ?? 0;
                length = (int)v.Element("byteLength");
                stride = (int?)v.Element("byteStride") ?? 0;
                Require(off >= 0 && length > 0 && off <= bin.Length - length, "Invalid GLB bufferView.");
                return off;
            }

            int vertexBudget = 2000000, jointBudget = 262144, indexBudget = 9000000;
            float[] ReadFloats(int accIdx, int comps, out int count, int expected = 0)
            {
                Require((uint)accIdx < accessors.Length, "Missing glTF vertex data.");
                var acc = accessors[accIdx];
                count = (int)acc.Element("count");
                Require(count > 0 && (expected == 0 ? count <= vertexBudget : count == expected) &&
                    (int?)acc.Element("componentType") == 5126 && (string)acc.Element("type") == "VEC" + comps &&
                    acc.Element("sparse") == null, "Invalid glTF vertex data.");
                int accOff = (int?)acc.Element("byteOffset") ?? 0;
                int vOff = ViewOffset((int)acc.Element("bufferView"), out int length, out int stride);
                int elemStride = stride > 0 ? stride : comps * 4;
                Require(accOff >= 0 && elemStride >= comps * 4 && accOff + (count - 1L) * elemStride + comps * 4 <= length,
                    "Invalid glTF vertex range.");
                var result = new float[count * comps];
                for (int i = 0; i < count; i++)
                {
                    int p = vOff + accOff + i * elemStride;
                    for (int c = 0; c < comps; c++)
                        result[i * comps + c] = BitConverter.ToSingle(bin, p + c * 4);
                }
                return result;
            }

            int[] ReadIndices(int accIdx, int vertices)
            {
                Require((uint)accIdx < accessors.Length, "Missing glTF triangle data.");
                var acc = accessors[accIdx];
                int count = (int)acc.Element("count");
                int compType = (int)acc.Element("componentType");
                Require(count > 0 && count <= indexBudget && count % 3 == 0 && (string)acc.Element("type") == "SCALAR" &&
                    (compType == 5121 || compType == 5123 || compType == 5125) && acc.Element("sparse") == null, "Invalid glTF indices.");
                int accOff = (int?)acc.Element("byteOffset") ?? 0;
                int vOff = ViewOffset((int)acc.Element("bufferView"), out int length, out int stride);
                int bpc = compType == 5121 ? 1 : compType == 5123 ? 2 : 4;
                int elemStride = stride > 0 ? stride : bpc;
                Require(accOff >= 0 && elemStride >= bpc && accOff + (count - 1L) * elemStride + bpc <= length, "Invalid glTF index range.");
                var result = new int[count];
                for (int i = 0; i < count; i++)
                {
                    int p = vOff + accOff + i * elemStride;
                    result[i] = bpc == 1 ? bin[p] : bpc == 2 ? BitConverter.ToUInt16(bin, p) : BitConverter.ToInt32(bin, p);
                    Require((uint)result[i] < vertices, "Invalid glTF triangle index.");
                }
                return result;
            }

            var shader = Resources.Load<Shader>("ProSekGmdl");
            Require(shader && shader.isSupported, "Missing ProSekGmdl shader.");

            var root = new GameObject(Path.GetFileNameWithoutExtension(fullPath));
            root.SetActive(false);
            var owner = root.AddComponent<PmxVrmAssets>();
            try
            {
                // Build node hierarchy
                var transforms = new Transform[nodes.Length];
                for (int i = 0; i < nodes.Length; i++)
                {
                    string n = (string)nodes[i].Element("name");
                    transforms[i] = new GameObject(string.IsNullOrWhiteSpace(n) ? "Node_" + i : n).transform;
                    transforms[i].SetParent(root.transform, false);
                }
                for (int i = 0; i < nodes.Length; i++)
                {
                    var children = nodes[i].Element("children");
                    if (children != null)
                        foreach (var c in children.Elements())
                            transforms[(int)c].SetParent(transforms[i], false);
                }
                for (int i = 0; i < nodes.Length; i++)
                {
                    var node = nodes[i];
                    var t = node.Element("translation");
                    if (t != null)
                    {
                        var a = t.Elements().Select(x => (float)x).ToArray();
                        transforms[i].localPosition = ConvPos(a[0], a[1], a[2]);
                    }
                    var r = node.Element("rotation");
                    if (r != null)
                    {
                        var a = r.Elements().Select(x => (float)x).ToArray();
                        transforms[i].localRotation = ConvRot(a[0], a[1], a[2], a[3]);
                    }
                    var s = node.Element("scale");
                    if (s != null)
                    {
                        var a = s.Elements().Select(x => (float)x).ToArray();
                        transforms[i].localScale = new Vector3(a[0], a[1], a[2]);
                    }
                }

                // Parse VRM 0.x or VRM 1.0 humanoid bone map
                var vrm0Bones = doc.Element("extensions")?.Element("VRM")?.Element("humanoid")?.Element("humanBones");
                if (vrm0Bones != null)
                {
                    foreach (var hb in vrm0Bones.Elements())
                    {
                        string boneName = (string)hb.Element("bone");
                        int? nodeIdx = (int?)hb.Element("node");
                        if (!string.IsNullOrEmpty(boneName) && nodeIdx.HasValue && nodeIdx.Value >= 0 && nodeIdx.Value < transforms.Length)
                            owner.Bones[boneName] = transforms[nodeIdx.Value];
                    }
                }
                var vrm1Bones = doc.Element("extensions")?.Element("VRMC_vrm")?.Element("humanoid")?.Element("humanBones");
                if (vrm1Bones != null)
                {
                    foreach (var hb in vrm1Bones.Elements())
                    {
                        string boneName = hb.Name.LocalName;
                        int? nodeIdx = (int?)hb.Element("node");
                        if (!string.IsNullOrEmpty(boneName) && nodeIdx.HasValue && nodeIdx.Value >= 0 && nodeIdx.Value < transforms.Length)
                            owner.Bones[boneName] = transforms[nodeIdx.Value];
                    }
                }

                // Load embedded images
                var loadedImages = new Texture2D[images.Length];
                for (int i = 0; i < images.Length; i++)
                {
                    int? bv = (int?)images[i].Element("bufferView");
                    if (!bv.HasValue) continue;
                    int off = ViewOffset(bv.Value, out int len, out _);
                    var imgBytes = new byte[len];
                    Buffer.BlockCopy(bin, off, imgBytes, 0, len);
                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                    if (tex.LoadImage(imgBytes, true))
                    {
                        owner.Owned.Add(tex);
                        loadedImages[i] = tex;
                    }
                    else
                    {
                        if (Application.isPlaying) Object.Destroy(tex); else Object.DestroyImmediate(tex);
                    }
                }

                // Emission maps are sRGB textures; their factor and optional strength
                // are linear. A white default map also supports factor-only materials.
                var emissionMaps = new Dictionary<(int source, int sampler), Texture2D>();
                var colorSources = new HashSet<int>();
                foreach (var material in materials)
                {
                    int t = (int?)material.Element("pbrMetallicRoughness")?.Element("baseColorTexture")?.Element("index") ?? -1;
                    if ((uint)t < textures.Length && textures[t].Element("source") is XElement image) colorSources.Add((int)image);
                }
                long extraPixels = 0;
                void SetEmission(XElement material, Material mat)
                {
                    var factor = material.Element("emissiveFactor");
                    if (factor == null) return; // glTF defaults to zero even if a texture is present
                    var rgb = factor.Elements().Take(4).Select(x => (float)x).ToArray();
                    float strength = (float?)material.Element("extensions")?.Element("KHR_materials_emissive_strength")?.Element("emissiveStrength") ?? 1;
                    Require(rgb.Length == 3 && rgb.All(c => c >= 0 && c <= 1) && strength >= 0 && float.IsFinite(strength),
                        "Invalid glTF emissive factor or strength.");
                    if (strength == 0 || rgb.All(c => c == 0)) return;
                    mat.SetVector("_EmissionFactor", new Vector4(rgb[0] * strength, rgb[1] * strength, rgb[2] * strength, 0));
                    if (mat.GetColor("_Color").maxColorComponent == 0) mat.SetFloat("_OutlineWidth", 0);
                    var info = material.Element("emissiveTexture");
                    if (info == null) return;
                    int index = (int?)info.Element("index") ?? -1;
                    Require((uint)index < textures.Length && ((int?)info.Element("texCoord") ?? 0) == 0 &&
                        info.Element("extensions")?.Element("KHR_texture_transform") == null, "Expected an embedded glTF emission map on TEXCOORD_0.");
                    var texture = textures[index];
                    int source = (int?)texture.Element("source") ?? -1, s = (int?)texture.Element("sampler") ?? -1;
                    Require((uint)source < loadedImages.Length && loadedImages[source], "Missing glTF emissive image.");
                    if (!emissionMaps.TryGetValue((source, s), out var image))
                    {
                        image = loadedImages[source];
                        if (texture.Element("sampler") != null)
                        {
                            Require((uint)s < samplers.Length, "Invalid glTF emission sampler.");
                            var sampler = samplers[s];
                            int min = (int?)sampler.Element("minFilter") ?? 9987;
                            int mag = (int?)sampler.Element("magFilter") ?? 9729;
                            Require((mag == 9728 || mag == 9729) && (min == 9728 || min == 9729 || (min >= 9984 && min <= 9987)),
                                "Invalid glTF emission filter.");
                            var filter = mag == 9728 ? FilterMode.Point : min == 9987 || min == 9986 ? FilterMode.Trilinear : FilterMode.Bilinear;
                            var u = Wrap((int?)sampler.Element("wrapS") ?? 10497);
                            var v = Wrap((int?)sampler.Element("wrapT") ?? 10497);
                            // A source image can also be used as albedo or by a different sampler.
                            if (image.filterMode != filter || image.wrapModeU != u || image.wrapModeV != v)
                            {
                                if (colorSources.Contains(source) || textures.Any(t => (int?)t.Element("source") == source && ((int?)t.Element("sampler") ?? -1) != s))
                                {
                                    extraPixels += (long)image.width * image.height;
                                    Require(extraPixels <= 64000000, "Excessive glTF emission sampler copies.");
                                    image = Object.Instantiate(image);
                                    owner.Owned.Add(image);
                                }
                                image.filterMode = filter; image.wrapModeU = u; image.wrapModeV = v;
                            }
                        }
                        emissionMaps.Add((source, s), image);
                    }
                    mat.SetTexture("_EmissionMap", image);
                }

                TextureWrapMode Wrap(int mode) => mode switch
                {
                    10497 => TextureWrapMode.Repeat, 33071 => TextureWrapMode.Clamp, 33648 => TextureWrapMode.Mirror,
                    _ => throw new InvalidDataException("Invalid glTF wrap mode.")
                };

                // Build materials
                var loadedMats = new Material[materials.Length];
                for (int i = 0; i < materials.Length; i++)
                {
                    var mEl = materials[i];
                    var mat = new Material(shader) { name = (string)mEl.Element("name") ?? ("Mat_" + i) };
                    owner.Owned.Add(mat);
                    var pbr = mEl.Element("pbrMetallicRoughness");
                    var factor = pbr?.Element("baseColorFactor");
                    if (factor != null)
                    {
                        var c = factor.Elements().Select(x => (float)x).ToArray();
                        if (c.Length >= 4) mat.SetColor("_Color", new Color(c[0], c[1], c[2], c[3]));
                    }
                    int? texIdx = (int?)pbr?.Element("baseColorTexture")?.Element("index");
                    if (texIdx.HasValue && texIdx.Value >= 0 && texIdx.Value < textures.Length)
                    {
                        int? imgIdx = (int?)textures[texIdx.Value].Element("source");
                        if (imgIdx.HasValue && imgIdx.Value >= 0 && imgIdx.Value < loadedImages.Length && loadedImages[imgIdx.Value])
                            mat.SetTexture("_MainTex", loadedImages[imgIdx.Value]);
                    }
                    bool dbl = (bool?)mEl.Element("doubleSided") == true;
                    mat.SetFloat("_Cull", dbl ? 0f : (float)CullMode.Back);
                    string alphaMode = (string)mEl.Element("alphaMode") ?? "OPAQUE";
                    if (alphaMode == "MASK")
                    {
                        mat.SetFloat("_Cutoff", (float?)mEl.Element("alphaCutoff") ?? 0.5f);
                        mat.SetOverrideTag("RenderType", "TransparentCutout");
                        mat.SetFloat("_OutlineWidth", 0f);
                        mat.renderQueue = 2450;
                    }
                    else if (alphaMode == "BLEND")
                    {
                        mat.SetOverrideTag("RenderType", "Transparent");
                        mat.SetFloat("_Transparent", 1f);
                        mat.SetFloat("_ZWrite", 0f);
                        mat.SetFloat("_SrcBlend", (float)BlendMode.One);
                        mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                        mat.SetFloat("_AlphaSrcBlend", (float)BlendMode.Zero);
                        mat.SetFloat("_AlphaDstBlend", (float)BlendMode.One);
                        mat.SetFloat("_OutlineWidth", 0f);
                        mat.renderQueue = 3000;
                    }
                    else
                    {
                        mat.SetFloat("_OutlineWidth", 0.001f);
                        mat.renderQueue = 2000;
                    }
                    SetEmission(mEl, mat);
                    loadedMats[i] = mat;
                }

                // Bound expanded data even for VRMs loaded directly through the cast picker.
                long morphBudget = 12000000;
                for (int ni = 0; ni < nodes.Length; ni++)
                {
                    int? meshIdx = (int?)nodes[ni].Element("mesh");
                    if (!meshIdx.HasValue || meshIdx.Value < 0 || meshIdx.Value >= meshes.Length) continue;
                    int? skinIdx = (int?)nodes[ni].Element("skin");
                    var meshEl = meshes[meshIdx.Value];
                    var prims = meshEl.Element("primitives")?.Elements().ToArray() ?? Array.Empty<XElement>();
                    if (prims.Length == 0) continue;

                    var targetNames = meshEl.Element("extras")?.Element("targetNames")?.Elements().Select(x => (string)x).ToArray();
                    Transform[] skinBones = null;
                    Matrix4x4[] bindPoses = null;
                    if (skinIdx.HasValue)
                    {
                        Require((uint)skinIdx.Value < skins.Length, "Invalid glTF skin index.");
                        var sk = skins[skinIdx.Value];
                        var jIndices = sk.Element("joints")?.Elements().Take(2049).Select(x => (int)x).ToArray() ?? Array.Empty<int>();
                        jointBudget -= jIndices.Length;
                        Require(jIndices.Length > 0 && jIndices.Length <= 2048 && jointBudget >= 0 && jIndices.All(j => (uint)j < nodes.Length),
                            "Invalid or excessive glTF skin joints.");
                        skinBones = jIndices.Select(j => transforms[j]).ToArray();
                        bindPoses = skinBones.Select(b => b.worldToLocalMatrix * transforms[ni].localToWorldMatrix).ToArray();
                    }

                    var allVerts = new List<Vector3>();
                    var allNorms = new List<Vector3>();
                    var allUvs = new List<Vector2>();
                    var bonesPerVertex = new List<byte>();
                    var allWeights = new List<BoneWeight1>();
                    var subTris = new List<int[]>();
                    var subMats = new List<Material>();
                    var primVertexOffsets = new List<(int offset, int count, XElement targets)>();
                    int maxTargets = 0;

                    foreach (var prim in prims)
                    {
                        var attrs = prim.Element("attributes");
                        int? posAcc = (int?)attrs?.Element("POSITION");
                        if (!posAcc.HasValue) continue;
                        var posF = ReadFloats(posAcc.Value, 3, out int vc);
                        vertexBudget -= vc;
                        int? normAcc = (int?)attrs.Element("NORMAL");
                        var normF = normAcc.HasValue ? ReadFloats(normAcc.Value, 3, out _, vc) : null;
                        int? uvAcc = (int?)attrs.Element("TEXCOORD_0");
                        var uvF = uvAcc.HasValue ? ReadFloats(uvAcc.Value, 2, out _, vc) : null;
                        meshData.ReadSkin(attrs, vc, skinBones?.Length ?? 0, bonesPerVertex, allWeights);

                        int vBase = allVerts.Count;
                        for (int i = 0; i < vc; i++)
                        {
                            allVerts.Add(ConvPos(posF[i * 3], posF[i * 3 + 1], posF[i * 3 + 2]));
                            allNorms.Add(normF != null ? ConvPos(normF[i * 3], normF[i * 3 + 1], normF[i * 3 + 2]).normalized : Vector3.up);
                            allUvs.Add(uvF != null ? new Vector2(uvF[i * 2], 1f - uvF[i * 2 + 1]) : Vector2.zero);
                        }

                        int? idxAcc = (int?)prim.Element("indices");
                        int[] tris;
                        if (idxAcc.HasValue)
                        {
                            var rawIdx = ReadIndices(idxAcc.Value, vc);
                            int ic = rawIdx.Length;
                            tris = new int[ic];
                            for (int i = 0; i + 2 < ic; i += 3)
                            {
                                tris[i] = vBase + rawIdx[i];
                                tris[i + 1] = vBase + rawIdx[i + 2];
                                tris[i + 2] = vBase + rawIdx[i + 1];
                            }
                        }
                        else
                        {
                            Require(vc % 3 == 0 && vc <= indexBudget, "Invalid glTF triangle count.");
                            tris = new int[vc];
                            for (int i = 0; i + 2 < vc; i += 3)
                            {
                                tris[i] = vBase + i;
                                tris[i + 1] = vBase + i + 2;
                                tris[i + 2] = vBase + i + 1;
                            }
                        }
                        indexBudget -= tris.Length;
                        subTris.Add(tris);
                        int? mIdx = (int?)prim.Element("material");
                        if (mIdx.HasValue && (uint)mIdx.Value < loadedMats.Length) subMats.Add(loadedMats[mIdx.Value]);
                        else
                        {
                            var fallback = new Material(shader);
                            owner.Owned.Add(fallback);
                            subMats.Add(fallback);
                        }

                        var tgts = prim.Element("targets");
                        if (tgts != null)
                        {
                            int tc = tgts.Elements().Count();
                            if (tc > maxTargets) maxTargets = tc;
                        }
                        primVertexOffsets.Add((vBase, vc, tgts));
                    }

                    var uMesh = new Mesh { name = (string)meshEl.Element("name") ?? ("Mesh_" + meshIdx.Value) };
                    owner.Owned.Add(uMesh);
                    if (allVerts.Count > ushort.MaxValue) uMesh.indexFormat = IndexFormat.UInt32;
                    uMesh.SetVertices(allVerts);
                    uMesh.SetNormals(allNorms);
                    uMesh.SetUVs(0, allUvs);
                    uMesh.subMeshCount = subTris.Count;
                    for (int s = 0; s < subTris.Count; s++) uMesh.SetTriangles(subTris[s], s, false);
                    if (skinBones != null)
                    {
                        using var counts = new NativeArray<byte>(bonesPerVertex.ToArray(), Allocator.Temp);
                        using var weights = new NativeArray<BoneWeight1>(allWeights.ToArray(), Allocator.Temp);
                        uMesh.bindposes = bindPoses;
                        uMesh.SetBoneWeights(counts, weights);
                    }
                    uMesh.RecalculateBounds();

                    if (maxTargets > 0)
                    {
                        morphBudget -= (long)maxTargets * allVerts.Count;
                        Require(maxTargets <= 512 && morphBudget >= 0, "Excessive glTF morph data.");
                        var delta = new Vector3[allVerts.Count];
                        Vector3[] retention = null;
                        var used = new HashSet<string>(StringComparer.Ordinal);
                        for (int ti = 0; ti < maxTargets; ti++)
                        {
                            Array.Clear(delta, 0, delta.Length);
                            bool any = false;
                            foreach (var (vBase, vc, tgts) in primVertexOffsets)
                            {
                                if (tgts == null) continue;
                                var tEl = tgts.Elements().ElementAtOrDefault(ti);
                                var position = tEl?.Element("POSITION");
                                if (position == null) continue;
                                meshData.ReadMorph(position, vc, (i, x, y, z) => delta[vBase + i] = ConvPos(x, y, z));
                                any = true;
                            }
                            if (!any) continue;
                            string bname = (targetNames != null && ti < targetNames.Length && !string.IsNullOrWhiteSpace(targetNames[ti]))
                                ? targetNames[ti] : "Blend_" + ti;
                            while (!used.Add(bname)) bname += "_";
                            AddPositionFrame(uMesh, bname, delta, ref retention);
                        }
                    }

                    if (skinBones != null)
                    {
                        var smr = transforms[ni].gameObject.AddComponent<SkinnedMeshRenderer>();
                        smr.quality = SkinQuality.Auto;
                        smr.bones = skinBones;
                        smr.rootBone = skinBones.Length > 0 ? skinBones[0] : root.transform;
                        smr.sharedMesh = uMesh;
                        smr.sharedMaterials = subMats.ToArray();
                    }
                    else
                    {
                        var mf = transforms[ni].gameObject.AddComponent<MeshFilter>();
                        mf.sharedMesh = uMesh;
                        var mr = transforms[ni].gameObject.AddComponent<MeshRenderer>();
                        mr.sharedMaterials = subMats.ToArray();
                    }
                }

                root.transform.SetParent(parent, false);
                return root;
            }
            catch
            {
                ModelFormatImport.Release(root);
                throw;
            }
        }
    }
}
