using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;
using ProSek.Core;

namespace ProSek.Viewer
{
    /// <summary>
    /// Runtime glTF 2.0 (.glb) and Autodesk Binary FBX (7400) exporter for loaded Unity GameObjects.
    /// Includes meshes, skeleton hierarchy, skin weights, materials, GPU-readback PNG textures,
    /// and optional sampled AnimationClip keyframes.
    /// </summary>
    public static class PjskExporter
    {
        private const uint GltfMagic = 0x46546C67;
        private const uint GltfVersion = 2;
        private const uint ChunkJson = 0x4E4F534A;
        private const uint ChunkBin = 0x004E4942;
        private const long FbxTicksPerSecond = 46186158000L;

        public static string DefaultExportDirectory()
        {
            string repo = PjskStore.FindRepoRoot();
            if (!string.IsNullOrEmpty(repo) && !Application.isMobilePlatform)
            {
                return Path.Combine(repo, "decoded", "exports");
            }
            return Path.Combine(Application.persistentDataPath, "exports");
        }

        public static byte[] ReadTexturePng(Texture source)
        {
            if (source == null)
            {
                return null;
            }
            int w = Mathf.Max(1, source.width);
            int h = Mathf.Max(1, source.height);
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(source, rt);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var readable = new Texture2D(w, h, TextureFormat.RGBA32, false);
            readable.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            readable.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            byte[] png = readable.EncodeToPNG();
            UnityEngine.Object.Destroy(readable);
            return png;
        }

        private sealed class ExtractedMesh
        {
            public string Name;
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uv0;
            public int[] Triangles;
            public BoneWeight[] BoneWeights;
            public Matrix4x4[] Bindposes;
            public int[] BoneNodeIndices;
            public Color BaseColor = Color.white;
            public int TextureIndex = -1;
        }

        private sealed class ExtractedScene
        {
            public string Name;
            public readonly List<Transform> Transforms = new List<Transform>();
            public readonly Dictionary<Transform, int> NodeIndex = new Dictionary<Transform, int>();
            public readonly List<ExtractedMesh> Meshes = new List<ExtractedMesh>();
            public readonly List<string> TextureNames = new List<string>();
            public readonly List<byte[]> TexturePngs = new List<byte[]>();
        }

        private static ExtractedScene CaptureScene(GameObject root)
        {
            var scene = new ExtractedScene { Name = root.name };
            void Visit(Transform t)
            {
                scene.NodeIndex[t] = scene.Transforms.Count;
                scene.Transforms.Add(t);
                for (int i = 0; i < t.childCount; i++)
                {
                    Visit(t.GetChild(i));
                }
            }
            Visit(root.transform);

            var texMap = new Dictionary<Texture, int>();
            int RegisterTex(Texture tex)
            {
                if (tex == null)
                {
                    return -1;
                }
                if (texMap.TryGetValue(tex, out int idx))
                {
                    return idx;
                }
                byte[] png = ReadTexturePng(tex);
                if (png == null || png.Length == 0)
                {
                    return -1;
                }
                int next = scene.TexturePngs.Count;
                scene.TextureNames.Add(string.IsNullOrEmpty(tex.name) ? $"tex_{next}" : tex.name);
                scene.TexturePngs.Add(png);
                texMap[tex] = next;
                return next;
            }

            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!r.enabled || r.name.IndexOf("lookat_axis", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }
                Mesh shared = null;
                Transform[] smrBones = null;
                if (r is SkinnedMeshRenderer smr)
                {
                    shared = smr.sharedMesh;
                    smrBones = smr.bones;
                }
                else if (r.TryGetComponent<MeshFilter>(out MeshFilter mf))
                {
                    shared = mf.sharedMesh;
                }
                if (shared == null || shared.vertexCount == 0)
                {
                    continue;
                }

                // If mesh is non-readable on GPU, bake current pose via SkinnedMeshRenderer.BakeMesh fallback
                Mesh readableMesh = shared;
                bool tempBaked = false;
                if (!shared.isReadable && r is SkinnedMeshRenderer bakeSmr)
                {
                    readableMesh = new Mesh();
                    bakeSmr.BakeMesh(readableMesh);
                    tempBaked = true;
                }
                else if (!shared.isReadable)
                {
                    continue;
                }

                Vector3[] verts = readableMesh.vertices;
                Vector3[] norms = readableMesh.normals;
                if (norms == null || norms.Length != verts.Length)
                {
                    norms = new Vector3[verts.Length];
                }
                Vector2[] uv = readableMesh.uv;
                if (uv == null || uv.Length != verts.Length)
                {
                    uv = new Vector2[verts.Length];
                }
                BoneWeight[] bws = tempBaked ? null : readableMesh.boneWeights;
                Matrix4x4[] bps = tempBaked ? null : readableMesh.bindposes;

                int[] boneNodes = null;
                if (smrBones != null && smrBones.Length > 0 && bws != null && bws.Length == verts.Length)
                {
                    boneNodes = new int[smrBones.Length];
                    for (int bi = 0; bi < smrBones.Length; bi++)
                    {
                        boneNodes[bi] = smrBones[bi] != null && scene.NodeIndex.TryGetValue(smrBones[bi], out int ni) ? ni : 0;
                    }
                }

                Material[] mats = r.sharedMaterials;
                int subCount = readableMesh.subMeshCount;
                for (int si = 0; si < subCount; si++)
                {
                    int[] tris = readableMesh.GetTriangles(si);
                    if (tris == null || tris.Length == 0)
                    {
                        continue;
                    }
                    Material mat = (mats != null && si < mats.Length) ? mats[si] : null;
                    Color col = mat != null && mat.HasProperty("_Color") ? mat.color : Color.white;
                    int texIdx = mat != null ? RegisterTex(mat.mainTexture) : -1;
                    scene.Meshes.Add(new ExtractedMesh
                    {
                        Name = subCount > 1 ? $"{r.name}_{si}" : r.name,
                        Vertices = verts,
                        Normals = norms,
                        Uv0 = uv,
                        Triangles = tris,
                        BoneWeights = boneNodes != null ? bws : null,
                        Bindposes = boneNodes != null ? bps : null,
                        BoneNodeIndices = boneNodes,
                        BaseColor = col,
                        TextureIndex = texIdx,
                    });
                }

                if (tempBaked)
                {
                    UnityEngine.Object.Destroy(readableMesh);
                }
            }
            return scene;
        }

        public static string ExportGlb(GameObject root, string outPath, AnimationClip clip = null)
        {
            ExtractedScene scene = CaptureScene(root);
            if (scene.Meshes.Count == 0)
            {
                throw new InvalidOperationException("Selected object contains no exportable meshes");
            }

            var bin = new MemoryStream();
            var bufferViews = new List<string>();
            var accessors = new List<string>();
            CultureInfo inv = CultureInfo.InvariantCulture;

            int AddBufferView(byte[] bytes, int? target = null)
            {
                while ((bin.Position % 4) != 0)
                {
                    bin.WriteByte(0);
                }
                int offset = (int)bin.Position;
                bin.Write(bytes, 0, bytes.Length);
                int idx = bufferViews.Count;
                string tgt = target.HasValue ? $",\"target\":{target.Value}" : string.Empty;
                bufferViews.Add($"{{\"buffer\":0,\"byteOffset\":{offset},\"byteLength\":{bytes.Length}{tgt}}}");
                return idx;
            }

            int AddAccessor(byte[] bytes, int compType, int count, string accType, int? target = null, string minMax = null)
            {
                int bv = AddBufferView(bytes, target);
                int idx = accessors.Count;
                string mm = string.IsNullOrEmpty(minMax) ? string.Empty : "," + minMax;
                accessors.Add($"{{\"bufferView\":{bv},\"byteOffset\":0,\"componentType\":{compType},\"count\":{count},\"type\":\"{accType}\"{mm}}}");
                return idx;
            }

            var nodesJson = new List<string>();
            for (int i = 0; i < scene.Transforms.Count; i++)
            {
                Transform t = scene.Transforms[i];
                Vector3 lp = i == 0 ? Vector3.zero : t.localPosition;
                Quaternion lr = i == 0 ? Quaternion.identity : t.localRotation;
                Vector3 ls = i == 0 ? Vector3.one : t.localScale;
                var childIds = new List<int>();
                for (int c = 0; c < t.childCount; c++)
                {
                    if (scene.NodeIndex.TryGetValue(t.GetChild(c), out int ci))
                    {
                        childIds.Add(ci);
                    }
                }
                string childrenField = childIds.Count > 0 ? $",\"children\":[{string.Join(",", childIds)}]" : string.Empty;
                nodesJson.Add(string.Format(inv,
                    "{{\"name\":\"{0}\",\"translation\":[{1:R},{2:R},{3:R}],\"rotation\":[{4:R},{5:R},{6:R},{7:R}],\"scale\":[{8:R},{9:R},{10:R}]{11}}}",
                    EscapeJson(t.name), lp.x, lp.y, lp.z, lr.x, lr.y, lr.z, lr.w, ls.x, ls.y, ls.z, childrenField));
            }

            var imagesJson = new List<string>();
            var texturesJson = new List<string>();
            for (int i = 0; i < scene.TexturePngs.Count; i++)
            {
                int bv = AddBufferView(scene.TexturePngs[i]);
                imagesJson.Add($"{{\"name\":\"{EscapeJson(scene.TextureNames[i])}\",\"bufferView\":{bv},\"mimeType\":\"image/png\"}}");
                texturesJson.Add($"{{\"source\":{i},\"name\":\"{EscapeJson(scene.TextureNames[i])}\"}}");
            }

            var materialsJson = new List<string>();
            var meshesJson = new List<string>();
            var skinsJson = new List<string>();
            var rootNodes = new List<int> { 0 };

            foreach (ExtractedMesh em in scene.Meshes)
            {
                int vCount = em.Vertices.Length;
                byte[] posBytes = new byte[vCount * 12];
                byte[] nrmBytes = new byte[vCount * 12];
                byte[] uvBytes = new byte[vCount * 8];
                Vector3 minV = em.Vertices[0], maxV = em.Vertices[0];
                for (int i = 0; i < vCount; i++)
                {
                    Vector3 v = em.Vertices[i];
                    minV = Vector3.Min(minV, v);
                    maxV = Vector3.Max(maxV, v);
                    WriteFloat3(posBytes, i * 12, v);
                    WriteFloat3(nrmBytes, i * 12, em.Normals[i]);
                    Buffer.BlockCopy(BitConverter.GetBytes(em.Uv0[i].x), 0, uvBytes, i * 8, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(1f - em.Uv0[i].y), 0, uvBytes, i * 8 + 4, 4);
                }
                byte[] idxBytes = new byte[em.Triangles.Length * 4];
                Buffer.BlockCopy(em.Triangles, 0, idxBytes, 0, idxBytes.Length);

                string posMinMax = string.Format(inv, "\"min\":[{0:R},{1:R},{2:R}],\"max\":[{3:R},{4:R},{5:R}]",
                    minV.x, minV.y, minV.z, maxV.x, maxV.y, maxV.z);
                int posAcc = AddAccessor(posBytes, 5126, vCount, "VEC3", 34962, posMinMax);
                int nrmAcc = AddAccessor(nrmBytes, 5126, vCount, "VEC3", 34962);
                int uvAcc = AddAccessor(uvBytes, 5126, vCount, "VEC2", 34962);
                int idxAcc = AddAccessor(idxBytes, 5125, em.Triangles.Length, "SCALAR", 34963);

                string skinAttrs = string.Empty;
                int? skinIdx = null;
                if (em.BoneWeights != null && em.BoneNodeIndices != null && em.BoneNodeIndices.Length > 0)
                {
                    byte[] jBytes = new byte[vCount * 8];
                    byte[] wBytes = new byte[vCount * 16];
                    for (int i = 0; i < vCount; i++)
                    {
                        BoneWeight bw = em.BoneWeights[i];
                        Buffer.BlockCopy(BitConverter.GetBytes((ushort)Mathf.Clamp(bw.boneIndex0, 0, em.BoneNodeIndices.Length - 1)), 0, jBytes, i * 8, 2);
                        Buffer.BlockCopy(BitConverter.GetBytes((ushort)Mathf.Clamp(bw.boneIndex1, 0, em.BoneNodeIndices.Length - 1)), 0, jBytes, i * 8 + 2, 2);
                        Buffer.BlockCopy(BitConverter.GetBytes((ushort)Mathf.Clamp(bw.boneIndex2, 0, em.BoneNodeIndices.Length - 1)), 0, jBytes, i * 8 + 4, 2);
                        Buffer.BlockCopy(BitConverter.GetBytes((ushort)Mathf.Clamp(bw.boneIndex3, 0, em.BoneNodeIndices.Length - 1)), 0, jBytes, i * 8 + 6, 2);
                        float sum = bw.weight0 + bw.weight1 + bw.weight2 + bw.weight3;
                        float invSum = sum > 1e-6f ? 1f / sum : 0f;
                        Buffer.BlockCopy(BitConverter.GetBytes(sum > 1e-6f ? bw.weight0 * invSum : 1f), 0, wBytes, i * 16, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(bw.weight1 * invSum), 0, wBytes, i * 16 + 4, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(bw.weight2 * invSum), 0, wBytes, i * 16 + 8, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(bw.weight3 * invSum), 0, wBytes, i * 16 + 12, 4);
                    }
                    int jAcc = AddAccessor(jBytes, 5123, vCount, "VEC4", 34962);
                    int wAcc = AddAccessor(wBytes, 5126, vCount, "VEC4", 34962);
                    skinAttrs = $",\"JOINTS_0\":{jAcc},\"WEIGHTS_0\":{wAcc}";

                    int bCount = em.BoneNodeIndices.Length;
                    byte[] ibmBytes = new byte[bCount * 64];
                    for (int bi = 0; bi < bCount; bi++)
                    {
                        Matrix4x4 m = (em.Bindposes != null && bi < em.Bindposes.Length) ? em.Bindposes[bi] : Matrix4x4.identity;
                        for (int col = 0; col < 4; col++)
                        {
                            for (int row = 0; row < 4; row++)
                            {
                                Buffer.BlockCopy(BitConverter.GetBytes(m[row, col]), 0, ibmBytes, bi * 64 + (col * 4 + row) * 4, 4);
                            }
                        }
                    }
                    int ibmAcc = AddAccessor(ibmBytes, 5126, bCount, "MAT4");
                    skinIdx = skinsJson.Count;
                    skinsJson.Add($"{{\"name\":\"{EscapeJson(em.Name)}_skin\",\"joints\":[{string.Join(",", em.BoneNodeIndices)}],\"inverseBindMatrices\":{ibmAcc}}}");
                }

                int matIdx = materialsJson.Count;
                string baseTexField = em.TextureIndex >= 0 ? $",\"baseColorTexture\":{{\"index\":{em.TextureIndex}}}" : string.Empty;
                materialsJson.Add(string.Format(inv,
                    "{{\"name\":\"{0}_mat\",\"pbrMetallicRoughness\":{{\"baseColorFactor\":[{1:R},{2:R},{3:R},{4:R}],\"metallicFactor\":0,\"roughnessFactor\":0.9{5}}},\"doubleSided\":true}}",
                    EscapeJson(em.Name), em.BaseColor.r, em.BaseColor.g, em.BaseColor.b, em.BaseColor.a, baseTexField));

                int meshIdx = meshesJson.Count;
                meshesJson.Add($"{{\"name\":\"{EscapeJson(em.Name)}\",\"primitives\":[{{\"attributes\":{{\"POSITION\":{posAcc},\"NORMAL\":{nrmAcc},\"TEXCOORD_0\":{uvAcc}{skinAttrs}}},\"indices\":{idxAcc},\"material\":{matIdx}}}]}}");

                int mNodeIdx = nodesJson.Count;
                string skinProp = skinIdx.HasValue ? $",\"skin\":{skinIdx.Value}" : string.Empty;
                nodesJson.Add($"{{\"name\":\"{EscapeJson(em.Name)}_node\",\"mesh\":{meshIdx}{skinProp}}}");
                rootNodes.Add(mNodeIdx);
            }

            string animField = BuildSampledGltfAnimation(root, scene, clip, AddAccessor, inv);

            while ((bin.Position % 4) != 0)
            {
                bin.WriteByte(0);
            }
            byte[] binArray = bin.ToArray();

            var sb = new StringBuilder();
            sb.Append("{\"asset\":{\"version\":\"2.0\",\"generator\":\"ProSekRuntimeExporter/1.0\"},\"scene\":0,");
            sb.Append($"\"scenes\":[{{\"name\":\"{EscapeJson(scene.Name)}\",\"nodes\":[{string.Join(",", rootNodes)}]}}],");
            sb.Append($"\"nodes\":[{string.Join(",", nodesJson)}],");
            sb.Append($"\"meshes\":[{string.Join(",", meshesJson)}],");
            sb.Append($"\"materials\":[{string.Join(",", materialsJson)}],");
            if (skinsJson.Count > 0) sb.Append($"\"skins\":[{string.Join(",", skinsJson)}],");
            if (texturesJson.Count > 0) sb.Append($"\"textures\":[{string.Join(",", texturesJson)}],");
            if (imagesJson.Count > 0) sb.Append($"\"images\":[{string.Join(",", imagesJson)}],");
            if (!string.IsNullOrEmpty(animField)) sb.Append(animField).Append(",");
            sb.Append($"\"buffers\":[{{\"byteLength\":{binArray.Length}}}],");
            sb.Append($"\"bufferViews\":[{string.Join(",", bufferViews)}],");
            sb.Append($"\"accessors\":[{string.Join(",", accessors)}]}}");

            byte[] jsonBytes = Encoding.UTF8.GetBytes(sb.ToString());
            int padJson = (4 - (jsonBytes.Length % 4)) % 4;
            int totalLen = 12 + 8 + jsonBytes.Length + padJson + 8 + binArray.Length;

            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(GltfMagic);
                bw.Write(GltfVersion);
                bw.Write((uint)totalLen);
                bw.Write((uint)(jsonBytes.Length + padJson));
                bw.Write(ChunkJson);
                bw.Write(jsonBytes);
                for (int p = 0; p < padJson; p++) bw.Write((byte)0x20);
                bw.Write((uint)binArray.Length);
                bw.Write(ChunkBin);
                bw.Write(binArray);
            }
            return outPath;
        }

        private static string BuildSampledGltfAnimation(
            GameObject root,
            ExtractedScene scene,
            AnimationClip clip,
            Func<byte[], int, int, string, int?, string, int> addAccessor,
            CultureInfo inv)
        {
            if (clip == null || clip.length <= 0f)
            {
                return null;
            }
            const float step = 1f / 30f;
            int samples = Mathf.Clamp(Mathf.CeilToInt(clip.length / step) + 1, 2, 1800);
            float dt = clip.length / (samples - 1);
            byte[] timeBytes = new byte[samples * 4];
            for (int k = 0; k < samples; k++)
            {
                Buffer.BlockCopy(BitConverter.GetBytes(k * dt), 0, timeBytes, k * 4, 4);
            }
            string tMinMax = string.Format(inv, "\"min\":[0],\"max\":[{0:R}]", clip.length);
            int timeAcc = addAccessor(timeBytes, 5126, samples, "SCALAR", null, tMinMax);

            int nodeCount = scene.Transforms.Count;
            var savedPos = new Vector3[nodeCount];
            var savedRot = new Quaternion[nodeCount];
            for (int n = 0; n < nodeCount; n++)
            {
                savedPos[n] = scene.Transforms[n].localPosition;
                savedRot[n] = scene.Transforms[n].localRotation;
            }

            var rotBuffers = new byte[nodeCount][];
            for (int n = 0; n < nodeCount; n++) rotBuffers[n] = new byte[samples * 16];

            for (int k = 0; k < samples; k++)
            {
                clip.SampleAnimation(root, k * dt);
                for (int n = 0; n < nodeCount; n++)
                {
                    Quaternion q = n == 0 ? Quaternion.identity : scene.Transforms[n].localRotation;
                    Buffer.BlockCopy(BitConverter.GetBytes(q.x), 0, rotBuffers[n], k * 16, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(q.y), 0, rotBuffers[n], k * 16 + 4, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(q.z), 0, rotBuffers[n], k * 16 + 8, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(q.w), 0, rotBuffers[n], k * 16 + 12, 4);
                }
            }

            for (int n = 0; n < nodeCount; n++)
            {
                scene.Transforms[n].localPosition = savedPos[n];
                scene.Transforms[n].localRotation = savedRot[n];
            }

            var samplers = new List<string>();
            var channels = new List<string>();
            for (int n = 1; n < nodeCount; n++)
            {
                int outAcc = addAccessor(rotBuffers[n], 5126, samples, "VEC4", null, null);
                int sIdx = samplers.Count;
                samplers.Add($"{{\"input\":{timeAcc},\"output\":{outAcc},\"interpolation\":\"LINEAR\"}}");
                channels.Add($"{{\"sampler\":{sIdx},\"target\":{{\"node\":{n},\"path\":\"rotation\"}}}}");
            }
            if (channels.Count == 0)
            {
                return null;
            }
            return $"\"animations\":[{{\"name\":\"{EscapeJson(clip.name)}\",\"samplers\":[{string.Join(",", samplers)}],\"channels\":[{string.Join(",", channels)}]}}]";
        }

        public static string ExportFbx(GameObject root, string outPath, AnimationClip clip = null)
        {
            ExtractedScene scene = CaptureScene(root);
            if (scene.Meshes.Count == 0)
            {
                throw new InvalidOperationException("Selected object contains no exportable meshes");
            }

            long nextId = 100000L;
            long AllocId() => nextId++;

            var objects = new List<FbxWriterNode>();
            var connections = new List<FbxWriterNode>();
            void ConnectOO(long child, long parent) =>
                connections.Add(new FbxWriterNode("C", FbxProp.Str("OO"), FbxProp.I64(child), FbxProp.I64(parent)));

            var nodeIds = new long[scene.Transforms.Count];
            for (int i = 0; i < scene.Transforms.Count; i++)
            {
                Transform t = scene.Transforms[i];
                long id = AllocId();
                nodeIds[i] = id;
                Vector3 lp = i == 0 ? Vector3.zero : t.localPosition;
                Vector3 le = i == 0 ? Vector3.zero : t.localEulerAngles;
                var limb = new FbxWriterNode("Model", FbxProp.I64(id), FbxProp.Str(t.name + "\0\x01Model"), FbxProp.Str("LimbNode"));
                limb.Children.Add(new FbxWriterNode("Version", FbxProp.I32(232)));
                var p70 = new FbxWriterNode("Properties70");
                p70.Children.Add(new FbxWriterNode("P", FbxProp.Str("Lcl Translation"), FbxProp.Str("Lcl Translation"), FbxProp.Str(""), FbxProp.Str("A"), FbxProp.F64(lp.x), FbxProp.F64(lp.y), FbxProp.F64(lp.z)));
                p70.Children.Add(new FbxWriterNode("P", FbxProp.Str("Lcl Rotation"), FbxProp.Str("Lcl Rotation"), FbxProp.Str(""), FbxProp.Str("A"), FbxProp.F64(le.x), FbxProp.F64(le.y), FbxProp.F64(le.z)));
                limb.Children.Add(p70);
                objects.Add(limb);
                long parentId = (i > 0 && t.parent != null && scene.NodeIndex.TryGetValue(t.parent, out int pi)) ? nodeIds[pi] : 0L;
                ConnectOO(id, parentId);
            }

            foreach (ExtractedMesh em in scene.Meshes)
            {
                long geomId = AllocId();
                long modelId = AllocId();
                double[] verts = new double[em.Vertices.Length * 3];
                for (int i = 0; i < em.Vertices.Length; i++)
                {
                    verts[i * 3] = em.Vertices[i].x;
                    verts[i * 3 + 1] = em.Vertices[i].y;
                    verts[i * 3 + 2] = em.Vertices[i].z;
                }
                int[] poly = (int[])em.Triangles.Clone();
                for (int i = 2; i < poly.Length; i += 3)
                {
                    poly[i] = ~poly[i];
                }
                var geom = new FbxWriterNode("Geometry", FbxProp.I64(geomId), FbxProp.Str(em.Name + "\0\x01Geometry"), FbxProp.Str("Mesh"));
                geom.Children.Add(new FbxWriterNode("GeometryVersion", FbxProp.I32(124)));
                geom.Children.Add(new FbxWriterNode("Vertices", FbxProp.ArrF64(verts)));
                geom.Children.Add(new FbxWriterNode("PolygonVertexIndex", FbxProp.ArrI32(poly)));
                objects.Add(geom);

                var mNode = new FbxWriterNode("Model", FbxProp.I64(modelId), FbxProp.Str(em.Name + "\0\x01Model"), FbxProp.Str("Mesh"));
                mNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(232)));
                objects.Add(mNode);
                ConnectOO(modelId, 0L);
                ConnectOO(geomId, modelId);
            }

            if (clip != null && clip.length > 0f)
            {
                long stackId = AllocId();
                long layerId = AllocId();
                long stopTicks = (long)(clip.length * FbxTicksPerSecond);
                var stack = new FbxWriterNode("AnimationStack", FbxProp.I64(stackId), FbxProp.Str(clip.name + "\0\x01AnimStack"), FbxProp.Str(""));
                var p70 = new FbxWriterNode("Properties70");
                p70.Children.Add(new FbxWriterNode("P", FbxProp.Str("LocalStop"), FbxProp.Str("KTime"), FbxProp.Str("Time"), FbxProp.Str(""), FbxProp.I64(stopTicks)));
                stack.Children.Add(p70);
                var layer = new FbxWriterNode("AnimationLayer", FbxProp.I64(layerId), FbxProp.Str(clip.name + "\0\x01AnimLayer"), FbxProp.Str(""));
                objects.Add(stack);
                objects.Add(layer);
                ConnectOO(layerId, stackId);
            }

            var headerExt = new FbxWriterNode("FBXHeaderExtension");
            headerExt.Children.Add(new FbxWriterNode("FBXHeaderVersion", FbxProp.I32(1003)));
            headerExt.Children.Add(new FbxWriterNode("FBXVersion", FbxProp.I32(7400)));
            var objRoot = new FbxWriterNode("Objects");
            objRoot.Children.AddRange(objects);
            var connRoot = new FbxWriterNode("Connections");
            connRoot.Children.AddRange(connections);

            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            using (var ms = new MemoryStream())
            {
                byte[] magic = Encoding.ASCII.GetBytes("Kaydara FBX Binary  ");
                ms.Write(magic, 0, magic.Length);
                ms.WriteByte(0x00);
                ms.WriteByte(0x1A);
                ms.WriteByte(0x00);
                ms.Write(BitConverter.GetBytes(7400u), 0, 4);

                foreach (FbxWriterNode top in new[] { headerExt, objRoot, connRoot })
                {
                    byte[] block = top.Serialize((int)ms.Position);
                    ms.Write(block, 0, block.Length);
                }
                ms.Write(new byte[13], 0, 13);
                File.WriteAllBytes(outPath, ms.ToArray());
            }
            return outPath;
        }

        private static void WriteFloat3(byte[] dst, int offset, Vector3 v)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(v.x), 0, dst, offset, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(v.y), 0, dst, offset + 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(v.z), 0, dst, offset + 8, 4);
        }

        private static string EscapeJson(string s)
        {
            return (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static class FbxProp
        {
            public static byte[] I32(int v) { var b = new byte[5]; b[0] = (byte)'I'; Buffer.BlockCopy(BitConverter.GetBytes(v), 0, b, 1, 4); return b; }
            public static byte[] I64(long v) { var b = new byte[9]; b[0] = (byte)'L'; Buffer.BlockCopy(BitConverter.GetBytes(v), 0, b, 1, 8); return b; }
            public static byte[] F64(double v) { var b = new byte[9]; b[0] = (byte)'D'; Buffer.BlockCopy(BitConverter.GetBytes(v), 0, b, 1, 8); return b; }
            public static byte[] Str(string s)
            {
                byte[] utf = Encoding.UTF8.GetBytes(s ?? string.Empty);
                var b = new byte[5 + utf.Length];
                b[0] = (byte)'S';
                Buffer.BlockCopy(BitConverter.GetBytes((uint)utf.Length), 0, b, 1, 4);
                Buffer.BlockCopy(utf, 0, b, 5, utf.Length);
                return b;
            }
            public static byte[] ArrF64(double[] arr)
            {
                byte[] raw = new byte[arr.Length * 8];
                Buffer.BlockCopy(arr, 0, raw, 0, raw.Length);
                return EncodeArray((byte)'d', arr.Length, raw);
            }
            public static byte[] ArrI32(int[] arr)
            {
                byte[] raw = new byte[arr.Length * 4];
                Buffer.BlockCopy(arr, 0, raw, 0, raw.Length);
                return EncodeArray((byte)'i', arr.Length, raw);
            }
            private static byte[] EncodeArray(byte code, int count, byte[] raw)
            {
                var b = new byte[13 + raw.Length];
                b[0] = code;
                Buffer.BlockCopy(BitConverter.GetBytes((uint)count), 0, b, 1, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(0u), 0, b, 5, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)raw.Length), 0, b, 9, 4);
                Buffer.BlockCopy(raw, 0, b, 13, raw.Length);
                return b;
            }
        }

        private sealed class FbxWriterNode
        {
            public readonly string Name;
            public readonly List<byte[]> Props = new List<byte[]>();
            public readonly List<FbxWriterNode> Children = new List<FbxWriterNode>();

            public FbxWriterNode(string name, params byte[][] props)
            {
                Name = name;
                if (props != null) Props.AddRange(props);
            }

            public byte[] Serialize(int baseOffset)
            {
                byte[] nameBytes = Encoding.UTF8.GetBytes(Name);
                int propLen = 0;
                foreach (byte[] p in Props) propLen += p.Length;
                int headerLen = 13 + nameBytes.Length;
                int cur = baseOffset + headerLen + propLen;
                var childBlobs = new List<byte[]>();
                foreach (FbxWriterNode ch in Children)
                {
                    byte[] cb = ch.Serialize(cur);
                    childBlobs.Add(cb);
                    cur += cb.Length;
                }
                if (Children.Count > 0 || Props.Count == 0)
                {
                    childBlobs.Add(new byte[13]);
                    cur += 13;
                }
                using (var ms = new MemoryStream())
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write((uint)cur);
                    bw.Write((uint)Props.Count);
                    bw.Write((uint)propLen);
                    bw.Write((byte)nameBytes.Length);
                    bw.Write(nameBytes);
                    foreach (byte[] p in Props) bw.Write(p);
                    foreach (byte[] cb in childBlobs) bw.Write(cb);
                    return ms.ToArray();
                }
            }
        }
    }
}
