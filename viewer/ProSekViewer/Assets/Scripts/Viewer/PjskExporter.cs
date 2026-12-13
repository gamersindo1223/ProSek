using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;
using ProSek.Core;

namespace ProSek.Viewer
{
    /// <summary>
    /// Runtime glTF 2.0 (.glb) and Autodesk Binary FBX (7400) exporter for loaded Unity GameObjects.
    /// Supports both CPU-readable and GPU-only (<c>isReadable == false</c>) meshes via
    /// <see cref="Mesh.GetVertexBuffer"/> / <see cref="Mesh.GetIndexBuffer"/>, submesh vertex compaction,
    /// hierarchy transforms for static stage/prop meshes, 4-bone skinning, embedded PNG textures,
    /// right-handed glTF 2.0 coordinate conversion, and sampled skeletal animations.
    /// </summary>
    public static class PjskExporter
    {
        private const uint GltfMagic = 0x46546C67;
        private const uint GltfVersion = 2;
        private const uint ChunkJson = 0x4E4F534A;
        private const uint ChunkBin = 0x004E4942;
        private const long FbxTicksPerSecond = 46186158000L;

        public struct ExportReport
        {
            public string Path;
            public long ByteLength;
            public int MeshCount;
            public int VertexCount;
            public int TriangleCount;
            public int NodeCount;
            public int SkinCount;
            public int TextureCount;
            public bool HasAnimation;
        }

        public static string DefaultExportDirectory()
        {
            string repo = PjskStore.FindRepoRoot();
            if (!string.IsNullOrEmpty(repo) && !Application.isMobilePlatform)
            {
                return Path.Combine(repo, "decoded", "exports");
            }
            return Path.Combine(Application.persistentDataPath, "exports");
        }

        public static byte[] ReadTexturePng(Texture source, bool alphaFromRed = false)
        {
            if (source == null)
            {
                return null;
            }
            int w = Mathf.Max(1, source.width);
            int h = Mathf.Max(1, source.height);
            RenderTextureReadWrite rw = QualitySettings.activeColorSpace == ColorSpace.Linear
                ? RenderTextureReadWrite.sRGB
                : RenderTextureReadWrite.Default;
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, rw);
            Graphics.Blit(source, rt);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var readable = new Texture2D(w, h, TextureFormat.RGBA32, false);
            readable.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            if (alphaFromRed)
            {
                Color32[] pixels = readable.GetPixels32();
                for (int i = 0; i < pixels.Length; i++)
                {
                    Color32 p = pixels[i];
                    p.a = p.r;
                    pixels[i] = p;
                }
                readable.SetPixels32(pixels);
            }
            readable.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            byte[] png = readable.EncodeToPNG();
            UnityEngine.Object.Destroy(readable);
            return png;
        }

        private sealed class RawMeshBuffers
        {
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uv0;
            public BoneWeight[] BoneWeights;
            public Matrix4x4[] Bindposes;
            public List<int[]> SubmeshTriangles;
        }

        private sealed class ExtractedMesh
        {
            public string Name;
            public int OwnerNodeIndex;
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uv0;
            public int[] Triangles;
            public BoneWeight[] BoneWeights;
            public Matrix4x4[] Bindposes;
            public int[] BoneNodeIndices;
            public string MaterialName;
            public Color BaseColor = Color.white;
            public string AlphaMode = "OPAQUE";
            public float AlphaCutoff = 0.5f;
            public int TextureIndex = -1;
        }

        private sealed class ExtractedScene
        {
            public string Name;
            public bool PreserveRootTransforms;
            public readonly List<int> RootNodeIndices = new List<int>();
            public readonly List<Transform> Transforms = new List<Transform>();
            public readonly Dictionary<Transform, int> NodeIndex = new Dictionary<Transform, int>();
            public readonly List<ExtractedMesh> Meshes = new List<ExtractedMesh>();
            public readonly List<string> TextureNames = new List<string>();
            public readonly List<byte[]> TexturePngs = new List<byte[]>();
        }

        private static RawMeshBuffers ReadMeshBuffers(Mesh shared, Renderer renderer)
        {
            if (shared == null || shared.vertexCount == 0)
            {
                return null;
            }

            if (shared.isReadable)
            {
                int vCount = shared.vertexCount;
                Vector3[] verts = shared.vertices;
                Vector3[] norms = shared.normals;
                if (norms == null || norms.Length != vCount)
                {
                    norms = new Vector3[vCount];
                }
                Vector2[] uv = shared.uv;
                if (uv == null || uv.Length != vCount)
                {
                    uv = new Vector2[vCount];
                }
                BoneWeight[] bws = shared.boneWeights;
                if (bws != null && bws.Length != vCount)
                {
                    bws = null;
                }
                Matrix4x4[] bps = SafeReadBindposes(shared, renderer as SkinnedMeshRenderer);
                int subCount = shared.subMeshCount;
                var subTris = new List<int[]>(subCount);
                for (int si = 0; si < subCount; si++)
                {
                    if (shared.GetTopology(si) != MeshTopology.Triangles)
                    {
                        subTris.Add(Array.Empty<int>());
                        continue;
                    }
                    subTris.Add(shared.GetTriangles(si) ?? Array.Empty<int>());
                }
                return new RawMeshBuffers
                {
                    Vertices = verts,
                    Normals = norms,
                    Uv0 = uv,
                    BoneWeights = bws,
                    Bindposes = bps,
                    SubmeshTriangles = subTris,
                };
            }

            // Non-readable GPU mesh: read vertex streams & index buffer directly from GraphicsBuffer
            RawMeshBuffers gpu = TryReadGpuMeshBuffers(shared, renderer as SkinnedMeshRenderer);
            if (gpu != null)
            {
                return gpu;
            }

            // Last-resort BakeMesh fallback for SkinnedMeshRenderer
            if (renderer is SkinnedMeshRenderer bakeSmr)
            {
                var baked = new Mesh();
                bakeSmr.BakeMesh(baked);
                int vCount = baked.vertexCount;
                if (vCount > 0)
                {
                    Vector3[] verts = baked.vertices;
                    Vector3[] norms = baked.normals;
                    if (norms == null || norms.Length != vCount) norms = new Vector3[vCount];
                    Vector2[] uv = baked.uv;
                    if (uv == null || uv.Length != vCount) uv = new Vector2[vCount];
                    var subTris = new List<int[]>(baked.subMeshCount);
                    for (int si = 0; si < baked.subMeshCount; si++)
                    {
                        subTris.Add(baked.GetTriangles(si) ?? Array.Empty<int>());
                    }
                    UnityEngine.Object.Destroy(baked);
                    return new RawMeshBuffers
                    {
                        Vertices = verts,
                        Normals = norms,
                        Uv0 = uv,
                        SubmeshTriangles = subTris,
                    };
                }
                UnityEngine.Object.Destroy(baked);
            }
            return null;
        }

        private static Matrix4x4[] SafeReadBindposes(Mesh shared, SkinnedMeshRenderer smr)
        {
            try
            {
                Matrix4x4[] bp = shared.bindposes;
                if (bp != null && bp.Length > 0)
                {
                    return bp;
                }
            }
            catch (Exception)
            {
            }

            if (smr != null && smr.bones != null && smr.bones.Length > 0)
            {
                Transform[] bones = smr.bones;
                var fallback = new Matrix4x4[bones.Length];
                Matrix4x4 meshToWorld = smr.transform.localToWorldMatrix;
                for (int i = 0; i < bones.Length; i++)
                {
                    fallback[i] = bones[i] != null
                        ? (bones[i].worldToLocalMatrix * meshToWorld)
                        : Matrix4x4.identity;
                }
                return fallback;
            }
            return null;
        }

        private static RawMeshBuffers TryReadGpuMeshBuffers(Mesh shared, SkinnedMeshRenderer smr)
        {
            var streamData = new Dictionary<int, byte[]>();
            var streamStrides = new Dictionary<int, int>();
            try
            {
                int vCount = shared.vertexCount;
                VertexAttributeDescriptor[] attrs = shared.GetVertexAttributes();
                if (attrs == null || attrs.Length == 0)
                {
                    return null;
                }

                foreach (VertexAttributeDescriptor ad in attrs)
                {
                    if (ad.dimension <= 0 || streamData.ContainsKey(ad.stream))
                    {
                        continue;
                    }
                    int stride = shared.GetVertexBufferStride(ad.stream);
                    if (stride <= 0)
                    {
                        continue;
                    }
                    using (GraphicsBuffer vb = shared.GetVertexBuffer(ad.stream))
                    {
                        if (vb == null)
                        {
                            return null;
                        }
                        byte[] bytes = new byte[vCount * stride];
                        vb.GetData(bytes);
                        streamData[ad.stream] = bytes;
                        streamStrides[ad.stream] = stride;
                    }
                }

                var verts = new Vector3[vCount];
                var norms = new Vector3[vCount];
                var uv0 = new Vector2[vCount];
                float[,] weightsRaw = null;
                int[,] jointsRaw = null;
                bool hasPos = false;

                var streamOffsets = new Dictionary<int, int>();
                foreach (VertexAttributeDescriptor ad in attrs)
                {
                    if (ad.dimension <= 0 || !streamData.TryGetValue(ad.stream, out byte[] buf))
                    {
                        continue;
                    }
                    int stride = streamStrides[ad.stream];
                    int attrOff = streamOffsets.TryGetValue(ad.stream, out int curOff) ? curOff : 0;
                    int elemBytes = GetFormatByteSize(ad.format);
                    streamOffsets[ad.stream] = attrOff + elemBytes * ad.dimension;

                    int dim = ad.dimension;
                    switch (ad.attribute)
                    {
                        case VertexAttribute.Position:
                            hasPos = true;
                            for (int v = 0; v < vCount; v++)
                            {
                                int baseOff = v * stride + attrOff;
                                float x = dim > 0 ? ReadAttrFloat(buf, baseOff, ad.format) : 0f;
                                float y = dim > 1 ? ReadAttrFloat(buf, baseOff + elemBytes, ad.format) : 0f;
                                float z = dim > 2 ? ReadAttrFloat(buf, baseOff + elemBytes * 2, ad.format) : 0f;
                                verts[v] = new Vector3(x, y, z);
                            }
                            break;

                        case VertexAttribute.Normal:
                            for (int v = 0; v < vCount; v++)
                            {
                                int baseOff = v * stride + attrOff;
                                float x = dim > 0 ? ReadAttrFloat(buf, baseOff, ad.format) : 0f;
                                float y = dim > 1 ? ReadAttrFloat(buf, baseOff + elemBytes, ad.format) : 0f;
                                float z = dim > 2 ? ReadAttrFloat(buf, baseOff + elemBytes * 2, ad.format) : 0f;
                                norms[v] = new Vector3(x, y, z);
                            }
                            break;

                        case VertexAttribute.TexCoord0:
                            for (int v = 0; v < vCount; v++)
                            {
                                int baseOff = v * stride + attrOff;
                                float u = dim > 0 ? ReadAttrFloat(buf, baseOff, ad.format) : 0f;
                                float w = dim > 1 ? ReadAttrFloat(buf, baseOff + elemBytes, ad.format) : 0f;
                                uv0[v] = new Vector2(u, w);
                            }
                            break;

                        case VertexAttribute.BlendWeight:
                            weightsRaw = new float[vCount, 4];
                            for (int v = 0; v < vCount; v++)
                            {
                                int baseOff = v * stride + attrOff;
                                for (int c = 0; c < Mathf.Min(4, dim); c++)
                                {
                                    weightsRaw[v, c] = ReadAttrFloat(buf, baseOff + elemBytes * c, ad.format);
                                }
                            }
                            break;

                        case VertexAttribute.BlendIndices:
                            jointsRaw = new int[vCount, 4];
                            for (int v = 0; v < vCount; v++)
                            {
                                int baseOff = v * stride + attrOff;
                                for (int c = 0; c < Mathf.Min(4, dim); c++)
                                {
                                    jointsRaw[v, c] = ReadAttrInt(buf, baseOff + elemBytes * c, ad.format);
                                }
                            }
                            break;
                    }
                }

                if (!hasPos)
                {
                    return null;
                }

                BoneWeight[] bws = null;
                if (jointsRaw != null)
                {
                    bws = new BoneWeight[vCount];
                    for (int v = 0; v < vCount; v++)
                    {
                        float w0 = weightsRaw != null ? weightsRaw[v, 0] : 1f;
                        float w1 = weightsRaw != null ? weightsRaw[v, 1] : 0f;
                        float w2 = weightsRaw != null ? weightsRaw[v, 2] : 0f;
                        float w3 = weightsRaw != null ? weightsRaw[v, 3] : 0f;
                        float sum = w0 + w1 + w2 + w3;
                        if (sum > 1e-6f)
                        {
                            float inv = 1f / sum;
                            w0 *= inv;
                            w1 *= inv;
                            w2 *= inv;
                            w3 *= inv;
                        }
                        else
                        {
                            w0 = 1f;
                            w1 = w2 = w3 = 0f;
                        }
                        bws[v] = new BoneWeight
                        {
                            boneIndex0 = jointsRaw[v, 0],
                            boneIndex1 = jointsRaw[v, 1],
                            boneIndex2 = jointsRaw[v, 2],
                            boneIndex3 = jointsRaw[v, 3],
                            weight0 = w0,
                            weight1 = w1,
                            weight2 = w2,
                            weight3 = w3,
                        };
                    }
                }

                int[] fullIndices;
                IndexFormat idxFmt = shared.indexFormat;
                using (GraphicsBuffer ib = shared.GetIndexBuffer())
                {
                    if (ib == null)
                    {
                        return null;
                    }
                    int ibBytesLen = ib.count * ib.stride;
                    byte[] ibBytes = new byte[ibBytesLen];
                    ib.GetData(ibBytes);
                    if (idxFmt == IndexFormat.UInt32)
                    {
                        int count = ibBytesLen / 4;
                        fullIndices = new int[count];
                        Buffer.BlockCopy(ibBytes, 0, fullIndices, 0, count * 4);
                    }
                    else
                    {
                        int count = ibBytesLen / 2;
                        fullIndices = new int[count];
                        for (int i = 0; i < count; i++)
                        {
                            fullIndices[i] = BitConverter.ToUInt16(ibBytes, i * 2);
                        }
                    }
                }

                int subCount = shared.subMeshCount;
                var subTris = new List<int[]>(subCount);
                for (int si = 0; si < subCount; si++)
                {
                    SubMeshDescriptor smd = shared.GetSubMesh(si);
                    if (smd.topology != MeshTopology.Triangles || smd.indexCount <= 0 ||
                        smd.indexStart < 0 || smd.indexStart + smd.indexCount > fullIndices.Length)
                    {
                        subTris.Add(Array.Empty<int>());
                        continue;
                    }
                    int[] tris = new int[smd.indexCount];
                    int baseVert = smd.baseVertex;
                    for (int k = 0; k < smd.indexCount; k++)
                    {
                        tris[k] = fullIndices[smd.indexStart + k] + baseVert;
                    }
                    subTris.Add(tris);
                }

                return new RawMeshBuffers
                {
                    Vertices = verts,
                    Normals = norms,
                    Uv0 = uv0,
                    BoneWeights = bws,
                    Bindposes = SafeReadBindposes(shared, smr),
                    SubmeshTriangles = subTris,
                };
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ProSek] GPU mesh read fallback on '{shared.name}': {e.Message}");
                return null;
            }
        }

        private static int GetFormatByteSize(VertexAttributeFormat fmt)
        {
            switch (fmt)
            {
                case VertexAttributeFormat.Float32:
                case VertexAttributeFormat.UInt32:
                case VertexAttributeFormat.SInt32:
                    return 4;
                case VertexAttributeFormat.Float16:
                case VertexAttributeFormat.UNorm16:
                case VertexAttributeFormat.SNorm16:
                case VertexAttributeFormat.UInt16:
                case VertexAttributeFormat.SInt16:
                    return 2;
                default:
                    return 1;
            }
        }

        private static float ReadAttrFloat(byte[] buf, int off, VertexAttributeFormat fmt)
        {
            switch (fmt)
            {
                case VertexAttributeFormat.Float32:
                    return BitConverter.ToSingle(buf, off);
                case VertexAttributeFormat.Float16:
                    return Mathf.HalfToFloat(BitConverter.ToUInt16(buf, off));
                case VertexAttributeFormat.UNorm8:
                    return buf[off] / 255f;
                case VertexAttributeFormat.SNorm8:
                    return Mathf.Max(-1f, ((sbyte)buf[off]) / 127f);
                case VertexAttributeFormat.UNorm16:
                    return BitConverter.ToUInt16(buf, off) / 65535f;
                case VertexAttributeFormat.SNorm16:
                    return Mathf.Max(-1f, BitConverter.ToInt16(buf, off) / 32767f);
                case VertexAttributeFormat.UInt8:
                    return buf[off];
                case VertexAttributeFormat.SInt8:
                    return (sbyte)buf[off];
                case VertexAttributeFormat.UInt16:
                    return BitConverter.ToUInt16(buf, off);
                case VertexAttributeFormat.SInt16:
                    return BitConverter.ToInt16(buf, off);
                case VertexAttributeFormat.UInt32:
                    return BitConverter.ToUInt32(buf, off);
                case VertexAttributeFormat.SInt32:
                    return BitConverter.ToInt32(buf, off);
                default:
                    return 0f;
            }
        }

        private static int ReadAttrInt(byte[] buf, int off, VertexAttributeFormat fmt)
        {
            switch (fmt)
            {
                case VertexAttributeFormat.UInt8:
                case VertexAttributeFormat.UNorm8:
                    return buf[off];
                case VertexAttributeFormat.SInt8:
                case VertexAttributeFormat.SNorm8:
                    return (sbyte)buf[off];
                case VertexAttributeFormat.UInt16:
                case VertexAttributeFormat.UNorm16:
                    return BitConverter.ToUInt16(buf, off);
                case VertexAttributeFormat.SInt16:
                case VertexAttributeFormat.SNorm16:
                    return BitConverter.ToInt16(buf, off);
                case VertexAttributeFormat.UInt32:
                    return (int)BitConverter.ToUInt32(buf, off);
                case VertexAttributeFormat.SInt32:
                    return BitConverter.ToInt32(buf, off);
                case VertexAttributeFormat.Float32:
                    return Mathf.RoundToInt(BitConverter.ToSingle(buf, off));
                case VertexAttributeFormat.Float16:
                    return Mathf.RoundToInt(Mathf.HalfToFloat(BitConverter.ToUInt16(buf, off)));
                default:
                    return 0;
            }
        }

        private static ExtractedScene CaptureScene(IReadOnlyList<GameObject> roots, string sceneName, bool preserveRootTransforms)
        {
            var scene = new ExtractedScene
            {
                Name = string.IsNullOrEmpty(sceneName) ? "ProSekExport" : sceneName,
                PreserveRootTransforms = preserveRootTransforms,
            };

            void Visit(Transform t, bool isTopRoot)
            {
                if (t == null) return;
                int myIdx = scene.Transforms.Count;
                scene.NodeIndex[t] = myIdx;
                scene.Transforms.Add(t);
                if (isTopRoot)
                {
                    scene.RootNodeIndices.Add(myIdx);
                }
                for (int i = 0; i < t.childCount; i++)
                {
                    Visit(t.GetChild(i), false);
                }
            }

            for (int ri = 0; ri < roots.Count; ri++)
            {
                if (roots[ri] != null)
                {
                    Visit(roots[ri].transform, true);
                }
            }

            var texMap = new Dictionary<(Texture tex, bool alphaFromRed), int>();
            var usedTexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int RegisterTex(Texture tex, bool alphaFromRed)
            {
                if (tex == null) return -1;
                if (texMap.TryGetValue((tex, alphaFromRed), out int idx)) return idx;
                byte[] png = ReadTexturePng(tex, alphaFromRed);
                if (png == null || png.Length == 0) return -1;
                int next = scene.TexturePngs.Count;
                string baseName = string.IsNullOrEmpty(tex.name) ? $"tex_{next}" : tex.name;
                if (alphaFromRed) baseName += "_alpha";
                string uniqueName = baseName;
                int suffix = 1;
                while (!usedTexNames.Add(uniqueName))
                {
                    uniqueName = $"{baseName}_{suffix++}";
                }
                scene.TextureNames.Add(uniqueName);
                scene.TexturePngs.Add(png);
                texMap[(tex, alphaFromRed)] = next;
                return next;
            }

            for (int ri = 0; ri < roots.Count; ri++)
            {
                GameObject root = roots[ri];
                if (root == null) continue;

                foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (!r.enabled || !r.gameObject.activeInHierarchy)
                    {
                        continue;
                    }
                    if (r.name.IndexOf("lookat_axis", StringComparison.OrdinalIgnoreCase) >= 0)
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

                    RawMeshBuffers raw = ReadMeshBuffers(shared, r);
                    if (raw == null || raw.Vertices == null || raw.Vertices.Length == 0)
                    {
                        continue;
                    }

                    int[] boneNodes = null;
                    if (smrBones != null && smrBones.Length > 0 && raw.BoneWeights != null && raw.BoneWeights.Length == raw.Vertices.Length)
                    {
                        boneNodes = new int[smrBones.Length];
                        for (int bi = 0; bi < smrBones.Length; bi++)
                        {
                            boneNodes[bi] = smrBones[bi] != null && scene.NodeIndex.TryGetValue(smrBones[bi], out int ni) ? ni : 0;
                        }
                    }

                    int ownerNodeIdx = scene.NodeIndex.TryGetValue(r.transform, out int oIdx) ? oIdx : 0;
                    Material[] mats = r.sharedMaterials;
                    int subCount = raw.SubmeshTriangles.Count;
                    for (int si = 0; si < subCount; si++)
                    {
                        int[] tris = raw.SubmeshTriangles[si];
                        if (tris == null || tris.Length < 3)
                        {
                            continue;
                        }

                        CompactSubmesh(
                            raw.Vertices,
                            raw.Normals,
                            raw.Uv0,
                            boneNodes != null ? raw.BoneWeights : null,
                            tris,
                            out Vector3[] cVerts,
                            out Vector3[] cNorms,
                            out Vector2[] cUv,
                            out BoneWeight[] cBws,
                            out int[] cTris);

                        if (cVerts.Length == 0 || cTris.Length < 3)
                        {
                            continue;
                        }

                        Material mat = (mats != null && si < mats.Length) ? mats[si] : null;
                        ResolveMaterialParams(mat, RegisterTex, out string matName, out Color baseCol, out string alphaMode, out float alphaCutoff, out int texIdx);
                        string meshName = subCount > 1 ? $"{r.name}_{si}" : r.name;

                        scene.Meshes.Add(new ExtractedMesh
                        {
                            Name = meshName,
                            OwnerNodeIndex = ownerNodeIdx,
                            Vertices = cVerts,
                            Normals = cNorms,
                            Uv0 = cUv,
                            Triangles = cTris,
                            BoneWeights = boneNodes != null ? cBws : null,
                            Bindposes = boneNodes != null ? raw.Bindposes : null,
                            BoneNodeIndices = boneNodes,
                            MaterialName = string.IsNullOrEmpty(matName) ? $"{meshName}_mat" : matName,
                            BaseColor = baseCol,
                            AlphaMode = alphaMode,
                            AlphaCutoff = alphaCutoff,
                            TextureIndex = texIdx,
                        });
                    }
                }
            }

            return scene;
        }

        private static void CompactSubmesh(
            Vector3[] srcVerts,
            Vector3[] srcNorms,
            Vector2[] srcUv,
            BoneWeight[] srcBws,
            int[] srcTris,
            out Vector3[] dstVerts,
            out Vector3[] dstNorms,
            out Vector2[] dstUv,
            out BoneWeight[] dstBws,
            out int[] dstTris)
        {
            int srcCount = srcVerts.Length;
            var remap = new Dictionary<int, int>(Mathf.Min(srcCount, srcTris.Length));
            var vList = new List<Vector3>();
            var nList = new List<Vector3>();
            var uList = new List<Vector2>();
            List<BoneWeight> bwList = srcBws != null ? new List<BoneWeight>() : null;
            var tList = new List<int>(srcTris.Length);

            for (int t = 0; t + 2 < srcTris.Length; t += 3)
            {
                int i0 = srcTris[t];
                int i1 = srcTris[t + 1];
                int i2 = srcTris[t + 2];
                if ((uint)i0 >= (uint)srcCount || (uint)i1 >= (uint)srcCount || (uint)i2 >= (uint)srcCount)
                {
                    continue;
                }
                tList.Add(MapVertex(i0));
                tList.Add(MapVertex(i1));
                tList.Add(MapVertex(i2));
            }

            int MapVertex(int oldIdx)
            {
                if (remap.TryGetValue(oldIdx, out int newIdx))
                {
                    return newIdx;
                }
                newIdx = vList.Count;
                remap[oldIdx] = newIdx;
                vList.Add(srcVerts[oldIdx]);
                nList.Add(oldIdx < srcNorms.Length ? srcNorms[oldIdx] : Vector3.up);
                uList.Add(oldIdx < srcUv.Length ? srcUv[oldIdx] : Vector2.zero);
                bwList?.Add(srcBws[oldIdx]);
                return newIdx;
            }

            dstVerts = vList.ToArray();
            dstNorms = nList.ToArray();
            dstUv = uList.ToArray();
            dstBws = bwList?.ToArray();
            dstTris = tList.ToArray();
        }

        private static void ResolveMaterialParams(
            Material mat,
            Func<Texture, bool, int> registerTex,
            out string matName,
            out Color baseCol,
            out string alphaMode,
            out float alphaCutoff,
            out int texIdx)
        {
            matName = mat != null ? mat.name : "default_mat";
            baseCol = Color.white;
            alphaMode = "OPAQUE";
            alphaCutoff = 0.5f;
            texIdx = -1;
            if (mat == null)
            {
                return;
            }

            bool isEyeHighlight = (mat.HasProperty("_IsEyeHighlight") && mat.GetFloat("_IsEyeHighlight") > 0.5f) ||
                                  matName.IndexOf("_ehl_", StringComparison.OrdinalIgnoreCase) >= 0;
            texIdx = registerTex(mat.mainTexture, isEyeHighlight);
            bool applyTint = !mat.HasProperty("_UseTint") || mat.GetFloat("_UseTint") > 0.5f;
            if (applyTint && mat.HasProperty("_Color"))
            {
                baseCol = mat.GetColor("_Color");
            }

            string shName = mat.shader != null ? mat.shader.name : string.Empty;
            if (isEyeHighlight)
            {
                alphaMode = "MASK";
                alphaCutoff = mat.HasProperty("_Threshold") ? Mathf.Clamp(mat.GetFloat("_Threshold"), 0.05f, 0.95f) : 0.5f;
            }
            else if (shName.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     shName.IndexOf("StageAdd", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                alphaMode = "BLEND";
            }
            else if (mat.HasProperty("_Mode") && mat.GetFloat("_Mode") > 0.5f)
            {
                alphaMode = "MASK";
                alphaCutoff = mat.HasProperty("_Cutoff") ? Mathf.Clamp(mat.GetFloat("_Cutoff"), 0.01f, 0.99f) : 0.5f;
            }
        }

        private static Matrix4x4 ReflectBindposeX(Matrix4x4 m)
        {
            // M' = S * M * S where S = diag(-1, 1, 1, 1) converts Unity left-handed bindpose to glTF right-handed
            m.m01 = -m.m01;
            m.m02 = -m.m02;
            m.m03 = -m.m03;
            m.m10 = -m.m10;
            m.m20 = -m.m20;
            m.m30 = -m.m30;
            return m;
        }

        public static string ExportGlb(GameObject root, string outPath, AnimationClip clip = null)
        {
            return ExportGlb(new[] { root }, root != null ? root.name : "model", outPath, clip, false, out _);
        }

        public static string ExportGlb(
            IReadOnlyList<GameObject> roots,
            string sceneName,
            string outPath,
            AnimationClip clip,
            bool preserveRootTransforms,
            out ExportReport report)
        {
            ExtractedScene scene = CaptureScene(roots, sceneName, preserveRootTransforms);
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

            var topRootSet = new HashSet<int>(scene.RootNodeIndices);
            var nodeChildren = new List<int>[scene.Transforms.Count];
            for (int i = 0; i < scene.Transforms.Count; i++)
            {
                nodeChildren[i] = new List<int>();
                Transform t = scene.Transforms[i];
                for (int c = 0; c < t.childCount; c++)
                {
                    if (scene.NodeIndex.TryGetValue(t.GetChild(c), out int ci))
                    {
                        nodeChildren[i].Add(ci);
                    }
                }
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
            var extraMeshNodesJson = new List<string>();
            var rootNodes = new List<int>(scene.RootNodeIndices);
            int baseNodeCount = scene.Transforms.Count;
            int totalVertices = 0;
            int totalTriangles = 0;

            foreach (ExtractedMesh em in scene.Meshes)
            {
                int vCount = em.Vertices.Length;
                totalVertices += vCount;
                totalTriangles += em.Triangles.Length / 3;

                byte[] posBytes = new byte[vCount * 12];
                byte[] nrmBytes = new byte[vCount * 12];
                byte[] uvBytes = new byte[vCount * 8];
                Vector3 v0Rh = new Vector3(-em.Vertices[0].x, em.Vertices[0].y, em.Vertices[0].z);
                Vector3 minV = v0Rh, maxV = v0Rh;
                for (int i = 0; i < vCount; i++)
                {
                    Vector3 vRh = new Vector3(-em.Vertices[i].x, em.Vertices[i].y, em.Vertices[i].z);
                    Vector3 nRh = new Vector3(-em.Normals[i].x, em.Normals[i].y, em.Normals[i].z);
                    minV = Vector3.Min(minV, vRh);
                    maxV = Vector3.Max(maxV, vRh);
                    WriteFloat3(posBytes, i * 12, vRh);
                    WriteFloat3(nrmBytes, i * 12, nRh);
                    Buffer.BlockCopy(BitConverter.GetBytes(em.Uv0[i].x), 0, uvBytes, i * 8, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(1f - em.Uv0[i].y), 0, uvBytes, i * 8 + 4, 4);
                }

                // Reverse triangle winding (t0, t2, t1) to match right-handed CCW glTF 2.0 front faces
                int[] rhTris = new int[em.Triangles.Length];
                for (int t = 0; t + 2 < em.Triangles.Length; t += 3)
                {
                    rhTris[t] = em.Triangles[t];
                    rhTris[t + 1] = em.Triangles[t + 2];
                    rhTris[t + 2] = em.Triangles[t + 1];
                }
                byte[] idxBytes = new byte[rhTris.Length * 4];
                Buffer.BlockCopy(rhTris, 0, idxBytes, 0, idxBytes.Length);

                string posMinMax = string.Format(inv, "\"min\":[{0:R},{1:R},{2:R}],\"max\":[{3:R},{4:R},{5:R}]",
                    minV.x, minV.y, minV.z, maxV.x, maxV.y, maxV.z);
                int posAcc = AddAccessor(posBytes, 5126, vCount, "VEC3", 34962, posMinMax);
                int nrmAcc = AddAccessor(nrmBytes, 5126, vCount, "VEC3", 34962);
                int uvAcc = AddAccessor(uvBytes, 5126, vCount, "VEC2", 34962);
                int idxAcc = AddAccessor(idxBytes, 5125, rhTris.Length, "SCALAR", 34963);

                string skinAttrs = string.Empty;
                int? skinIdx = null;
                if (em.BoneWeights != null && em.BoneNodeIndices != null && em.BoneNodeIndices.Length > 0)
                {
                    byte[] jBytes = new byte[vCount * 8];
                    byte[] wBytes = new byte[vCount * 16];
                    int maxBone = em.BoneNodeIndices.Length - 1;
                    for (int i = 0; i < vCount; i++)
                    {
                        BoneWeight bw = em.BoneWeights[i];
                        Buffer.BlockCopy(BitConverter.GetBytes((ushort)Mathf.Clamp(bw.boneIndex0, 0, maxBone)), 0, jBytes, i * 8, 2);
                        Buffer.BlockCopy(BitConverter.GetBytes((ushort)Mathf.Clamp(bw.boneIndex1, 0, maxBone)), 0, jBytes, i * 8 + 2, 2);
                        Buffer.BlockCopy(BitConverter.GetBytes((ushort)Mathf.Clamp(bw.boneIndex2, 0, maxBone)), 0, jBytes, i * 8 + 4, 2);
                        Buffer.BlockCopy(BitConverter.GetBytes((ushort)Mathf.Clamp(bw.boneIndex3, 0, maxBone)), 0, jBytes, i * 8 + 6, 2);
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
                        Matrix4x4 rawBp = (em.Bindposes != null && bi < em.Bindposes.Length) ? em.Bindposes[bi] : Matrix4x4.identity;
                        Matrix4x4 m = ReflectBindposeX(rawBp);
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
                string cutoffField = em.AlphaMode == "MASK"
                    ? string.Format(inv, ",\"alphaCutoff\":{0:R}", em.AlphaCutoff)
                    : string.Empty;
                materialsJson.Add(string.Format(inv,
                    "{{\"name\":\"{0}\",\"pbrMetallicRoughness\":{{\"baseColorFactor\":[{1:R},{2:R},{3:R},{4:R}],\"metallicFactor\":0,\"roughnessFactor\":0.9{5}}},\"alphaMode\":\"{6}\"{7},\"doubleSided\":true}}",
                    EscapeJson(em.MaterialName), em.BaseColor.r, em.BaseColor.g, em.BaseColor.b, em.BaseColor.a, baseTexField, em.AlphaMode, cutoffField));

                int meshIdx = meshesJson.Count;
                meshesJson.Add($"{{\"name\":\"{EscapeJson(em.Name)}\",\"primitives\":[{{\"attributes\":{{\"POSITION\":{posAcc},\"NORMAL\":{nrmAcc},\"TEXCOORD_0\":{uvAcc}{skinAttrs}}},\"indices\":{idxAcc},\"material\":{matIdx}}}]}}");

                int mNodeIdx = baseNodeCount + extraMeshNodesJson.Count;
                string skinProp = skinIdx.HasValue ? $",\"skin\":{skinIdx.Value}" : string.Empty;
                extraMeshNodesJson.Add($"{{\"name\":\"{EscapeJson(em.Name)}_node\",\"mesh\":{meshIdx}{skinProp}}}");

                if (!skinIdx.HasValue && em.OwnerNodeIndex >= 0 && em.OwnerNodeIndex < baseNodeCount)
                {
                    nodeChildren[em.OwnerNodeIndex].Add(mNodeIdx);
                }
                else
                {
                    rootNodes.Add(mNodeIdx);
                }
            }

            var nodesJson = new List<string>(baseNodeCount + extraMeshNodesJson.Count);
            for (int i = 0; i < baseNodeCount; i++)
            {
                Transform t = scene.Transforms[i];
                bool zeroRoot = !scene.PreserveRootTransforms && topRootSet.Contains(i);
                Vector3 lp = zeroRoot ? Vector3.zero : (topRootSet.Contains(i) ? t.position : t.localPosition);
                Quaternion lr = zeroRoot ? Quaternion.identity : (topRootSet.Contains(i) ? t.rotation : t.localRotation);
                Vector3 ls = zeroRoot ? Vector3.one : (topRootSet.Contains(i) ? t.lossyScale : t.localScale);

                // Convert left-handed Unity transform to right-handed glTF 2.0 (-X, +Y, +Z)
                Vector3 lpRh = new Vector3(-lp.x, lp.y, lp.z);
                Quaternion lrRh = new Quaternion(lr.x, -lr.y, -lr.z, lr.w);
                string childrenField = nodeChildren[i].Count > 0 ? $",\"children\":[{string.Join(",", nodeChildren[i])}]" : string.Empty;
                nodesJson.Add(string.Format(inv,
                    "{{\"name\":\"{0}\",\"translation\":[{1:R},{2:R},{3:R}],\"rotation\":[{4:R},{5:R},{6:R},{7:R}],\"scale\":[{8:R},{9:R},{10:R}]{11}}}",
                    EscapeJson(t.name), lpRh.x, lpRh.y, lpRh.z, lrRh.x, lrRh.y, lrRh.z, lrRh.w, ls.x, ls.y, ls.z, childrenField));
            }
            nodesJson.AddRange(extraMeshNodesJson);

            GameObject animTarget = roots.Count > 0 ? roots[0] : null;
            string animField = BuildSampledGltfAnimation(animTarget, scene, clip, AddAccessor, inv);

            while ((bin.Position % 4) != 0)
            {
                bin.WriteByte(0);
            }
            byte[] binArray = bin.ToArray();

            var sb = new StringBuilder();
            sb.Append("{\"asset\":{\"version\":\"2.0\",\"generator\":\"ProSekRuntimeExporter/2.0\"},\"scene\":0,");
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

            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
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

            report = new ExportReport
            {
                Path = outPath,
                ByteLength = totalLen,
                MeshCount = scene.Meshes.Count,
                VertexCount = totalVertices,
                TriangleCount = totalTriangles,
                NodeCount = baseNodeCount,
                SkinCount = skinsJson.Count,
                TextureCount = scene.TexturePngs.Count,
                HasAnimation = !string.IsNullOrEmpty(animField),
            };
            return outPath;
        }

        private static string BuildSampledGltfAnimation(
            GameObject root,
            ExtractedScene scene,
            AnimationClip clip,
            Func<byte[], int, int, string, int?, string, int> addAccessor,
            CultureInfo inv)
        {
            if (root == null || clip == null || clip.length <= 0f)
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

            var posSamples = new Vector3[nodeCount, samples];
            var rotSamples = new Quaternion[nodeCount, samples];
            for (int k = 0; k < samples; k++)
            {
                clip.SampleAnimation(root, k * dt);
                for (int n = 0; n < nodeCount; n++)
                {
                    posSamples[n, k] = n == 0 ? Vector3.zero : scene.Transforms[n].localPosition;
                    rotSamples[n, k] = n == 0 ? Quaternion.identity : scene.Transforms[n].localRotation;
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
                bool posMoved = false;
                bool rotMoved = false;
                Vector3 p0 = posSamples[n, 0];
                Quaternion q0 = rotSamples[n, 0];
                for (int k = 1; k < samples; k++)
                {
                    if (!posMoved && (posSamples[n, k] - p0).sqrMagnitude > 1e-8f) posMoved = true;
                    if (!rotMoved && Mathf.Abs(Quaternion.Dot(rotSamples[n, k], q0)) < 0.999995f) rotMoved = true;
                    if (posMoved && rotMoved) break;
                }

                if (posMoved)
                {
                    byte[] posBytes = new byte[samples * 12];
                    for (int k = 0; k < samples; k++)
                    {
                        Vector3 p = posSamples[n, k];
                        WriteFloat3(posBytes, k * 12, new Vector3(-p.x, p.y, p.z));
                    }
                    int outAcc = addAccessor(posBytes, 5126, samples, "VEC3", null, null);
                    int sIdx = samplers.Count;
                    samplers.Add($"{{\"input\":{timeAcc},\"output\":{outAcc},\"interpolation\":\"LINEAR\"}}");
                    channels.Add($"{{\"sampler\":{sIdx},\"target\":{{\"node\":{n},\"path\":\"translation\"}}}}");
                }

                if (rotMoved)
                {
                    byte[] rotBytes = new byte[samples * 16];
                    for (int k = 0; k < samples; k++)
                    {
                        Quaternion q = rotSamples[n, k];
                        Quaternion qRh = new Quaternion(q.x, -q.y, -q.z, q.w);
                        Buffer.BlockCopy(BitConverter.GetBytes(qRh.x), 0, rotBytes, k * 16, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(qRh.y), 0, rotBytes, k * 16 + 4, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(qRh.z), 0, rotBytes, k * 16 + 8, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(qRh.w), 0, rotBytes, k * 16 + 12, 4);
                    }
                    int outAcc = addAccessor(rotBytes, 5126, samples, "VEC4", null, null);
                    int sIdx = samplers.Count;
                    samplers.Add($"{{\"input\":{timeAcc},\"output\":{outAcc},\"interpolation\":\"LINEAR\"}}");
                    channels.Add($"{{\"sampler\":{sIdx},\"target\":{{\"node\":{n},\"path\":\"rotation\"}}}}");
                }
            }

            if (channels.Count == 0)
            {
                return null;
            }
            return $"\"animations\":[{{\"name\":\"{EscapeJson(clip.name)}\",\"samplers\":[{string.Join(",", samplers)}],\"channels\":[{string.Join(",", channels)}]}}]";
        }

        public static string ExportFbx(GameObject root, string outPath, AnimationClip clip = null)
        {
            return ExportFbx(new[] { root }, root != null ? root.name : "model", outPath, clip, false, out _);
        }

        public static string ExportFbx(
            IReadOnlyList<GameObject> roots,
            string sceneName,
            string outPath,
            AnimationClip clip,
            bool preserveRootTransforms,
            out ExportReport report)
        {
            ExtractedScene scene = CaptureScene(roots, sceneName, preserveRootTransforms);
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
            void ConnectOP(long child, long parent, string propName) =>
                connections.Add(new FbxWriterNode("C", FbxProp.Str("OP"), FbxProp.I64(child), FbxProp.I64(parent), FbxProp.Str(propName)));

            var topRootSet = new HashSet<int>(scene.RootNodeIndices);
            var nodeIds = new long[scene.Transforms.Count];
            for (int i = 0; i < scene.Transforms.Count; i++)
            {
                Transform t = scene.Transforms[i];
                long id = AllocId();
                nodeIds[i] = id;
                bool zeroRoot = !scene.PreserveRootTransforms && topRootSet.Contains(i);
                Vector3 lp = zeroRoot ? Vector3.zero : (topRootSet.Contains(i) ? t.position : t.localPosition);
                Vector3 le = zeroRoot ? Vector3.zero : (topRootSet.Contains(i) ? t.eulerAngles : t.localEulerAngles);
                Vector3 ls = zeroRoot ? Vector3.one : (topRootSet.Contains(i) ? t.lossyScale : t.localScale);

                var limb = new FbxWriterNode("Model", FbxProp.I64(id), FbxProp.Str(t.name + "\0\x01Model"), FbxProp.Str("LimbNode"));
                limb.Children.Add(new FbxWriterNode("Version", FbxProp.I32(232)));
                var p70 = new FbxWriterNode("Properties70");
                p70.Children.Add(new FbxWriterNode("P", FbxProp.Str("Lcl Translation"), FbxProp.Str("Lcl Translation"), FbxProp.Str(""), FbxProp.Str("A"), FbxProp.F64(lp.x), FbxProp.F64(lp.y), FbxProp.F64(lp.z)));
                p70.Children.Add(new FbxWriterNode("P", FbxProp.Str("Lcl Rotation"), FbxProp.Str("Lcl Rotation"), FbxProp.Str(""), FbxProp.Str("A"), FbxProp.F64(le.x), FbxProp.F64(le.y), FbxProp.F64(le.z)));
                p70.Children.Add(new FbxWriterNode("P", FbxProp.Str("Lcl Scaling"), FbxProp.Str("Lcl Scaling"), FbxProp.Str(""), FbxProp.Str("A"), FbxProp.F64(ls.x), FbxProp.F64(ls.y), FbxProp.F64(ls.z)));
                limb.Children.Add(p70);
                objects.Add(limb);

                long parentId = (!topRootSet.Contains(i) && t.parent != null && scene.NodeIndex.TryGetValue(t.parent, out int pi))
                    ? nodeIds[pi]
                    : 0L;
                ConnectOO(id, parentId);
            }

            // Embedded PNG Videos + Textures
            var texIds = new long[scene.TexturePngs.Count];
            for (int i = 0; i < scene.TexturePngs.Count; i++)
            {
                long vidId = AllocId();
                long texId = AllocId();
                texIds[i] = texId;
                string tname = scene.TextureNames[i];
                string relFn = tname + ".png";

                var vidNode = new FbxWriterNode("Video", FbxProp.I64(vidId), FbxProp.Str(tname + "\0\x01Video"), FbxProp.Str("Clip"));
                vidNode.Children.Add(new FbxWriterNode("Type", FbxProp.Str("Clip")));
                vidNode.Children.Add(new FbxWriterNode("RelativeFilename", FbxProp.Str(relFn)));
                vidNode.Children.Add(new FbxWriterNode("Content", FbxProp.Raw(scene.TexturePngs[i])));

                var texNode = new FbxWriterNode("Texture", FbxProp.I64(texId), FbxProp.Str(tname + "\0\x01Texture"), FbxProp.Str(""));
                texNode.Children.Add(new FbxWriterNode("Type", FbxProp.Str("TextureVideoClip")));
                texNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(202)));
                texNode.Children.Add(new FbxWriterNode("RelativeFilename", FbxProp.Str(relFn)));

                objects.Add(vidNode);
                objects.Add(texNode);
                ConnectOO(vidId, texId);
            }

            int totalVertices = 0;
            int totalTriangles = 0;
            int skinCount = 0;

            foreach (ExtractedMesh em in scene.Meshes)
            {
                long geomId = AllocId();
                long modelId = AllocId();
                long matId = AllocId();

                int vCount = em.Vertices.Length;
                totalVertices += vCount;
                totalTriangles += em.Triangles.Length / 3;

                double[] verts = new double[vCount * 3];
                double[] norms = new double[vCount * 3];
                double[] uvs = new double[vCount * 2];
                for (int i = 0; i < vCount; i++)
                {
                    verts[i * 3] = em.Vertices[i].x;
                    verts[i * 3 + 1] = em.Vertices[i].y;
                    verts[i * 3 + 2] = em.Vertices[i].z;

                    norms[i * 3] = em.Normals[i].x;
                    norms[i * 3 + 1] = em.Normals[i].y;
                    norms[i * 3 + 2] = em.Normals[i].z;

                    uvs[i * 2] = em.Uv0[i].x;
                    uvs[i * 2 + 1] = em.Uv0[i].y;
                }

                int[] uvIndex = (int[])em.Triangles.Clone();
                int[] poly = (int[])em.Triangles.Clone();
                for (int i = 2; i < poly.Length; i += 3)
                {
                    poly[i] = ~poly[i];
                }

                var geom = new FbxWriterNode("Geometry", FbxProp.I64(geomId), FbxProp.Str(em.Name + "\0\x01Geometry"), FbxProp.Str("Mesh"));
                geom.Children.Add(new FbxWriterNode("GeometryVersion", FbxProp.I32(124)));
                geom.Children.Add(new FbxWriterNode("Vertices", FbxProp.ArrF64(verts)));
                geom.Children.Add(new FbxWriterNode("PolygonVertexIndex", FbxProp.ArrI32(poly)));

                var layerNrm = new FbxWriterNode("LayerElementNormal", FbxProp.I32(0));
                layerNrm.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                layerNrm.Children.Add(new FbxWriterNode("MappingInformationType", FbxProp.Str("ByVertice")));
                layerNrm.Children.Add(new FbxWriterNode("ReferenceInformationType", FbxProp.Str("Direct")));
                layerNrm.Children.Add(new FbxWriterNode("Normals", FbxProp.ArrF64(norms)));
                geom.Children.Add(layerNrm);

                var layerUv = new FbxWriterNode("LayerElementUV", FbxProp.I32(0));
                layerUv.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                layerUv.Children.Add(new FbxWriterNode("MappingInformationType", FbxProp.Str("ByPolygonVertex")));
                layerUv.Children.Add(new FbxWriterNode("ReferenceInformationType", FbxProp.Str("IndexToDirect")));
                layerUv.Children.Add(new FbxWriterNode("UV", FbxProp.ArrF64(uvs)));
                layerUv.Children.Add(new FbxWriterNode("UVIndex", FbxProp.ArrI32(uvIndex)));
                geom.Children.Add(layerUv);

                var layerMat = new FbxWriterNode("LayerElementMaterial", FbxProp.I32(0));
                layerMat.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                layerMat.Children.Add(new FbxWriterNode("MappingInformationType", FbxProp.Str("AllSame")));
                layerMat.Children.Add(new FbxWriterNode("ReferenceInformationType", FbxProp.Str("IndexToDirect")));
                layerMat.Children.Add(new FbxWriterNode("Materials", FbxProp.ArrI32(new[] { 0 })));
                geom.Children.Add(layerMat);
                objects.Add(geom);

                var matNode = new FbxWriterNode("Material", FbxProp.I64(matId), FbxProp.Str(em.MaterialName + "\0\x01Material"), FbxProp.Str(""));
                matNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(102)));
                matNode.Children.Add(new FbxWriterNode("ShadingModel", FbxProp.Str("lambert")));
                var matP70 = new FbxWriterNode("Properties70");
                matP70.Children.Add(new FbxWriterNode("P", FbxProp.Str("DiffuseColor"), FbxProp.Str("Color"), FbxProp.Str(""), FbxProp.Str("A"),
                    FbxProp.F64(em.BaseColor.r), FbxProp.F64(em.BaseColor.g), FbxProp.F64(em.BaseColor.b)));
                matP70.Children.Add(new FbxWriterNode("P", FbxProp.Str("Opacity"), FbxProp.Str("double"), FbxProp.Str("Number"), FbxProp.Str(""),
                    FbxProp.F64(em.BaseColor.a)));
                matNode.Children.Add(matP70);
                objects.Add(matNode);
                if (em.TextureIndex >= 0 && em.TextureIndex < texIds.Length)
                {
                    ConnectOP(texIds[em.TextureIndex], matId, "DiffuseColor");
                }

                var mNode = new FbxWriterNode("Model", FbxProp.I64(modelId), FbxProp.Str(em.Name + "\0\x01Model"), FbxProp.Str("Mesh"));
                mNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(232)));
                objects.Add(mNode);

                bool isSkinned = em.BoneWeights != null && em.BoneNodeIndices != null && em.BoneNodeIndices.Length > 0;
                long parentMeshId = (!isSkinned && em.OwnerNodeIndex >= 0 && em.OwnerNodeIndex < nodeIds.Length)
                    ? nodeIds[em.OwnerNodeIndex]
                    : 0L;
                ConnectOO(modelId, parentMeshId);
                ConnectOO(geomId, modelId);
                ConnectOO(matId, modelId);

                if (isSkinned)
                {
                    skinCount++;
                    long skinId = AllocId();
                    var skinNode = new FbxWriterNode("Deformer", FbxProp.I64(skinId), FbxProp.Str(em.Name + "_Skin\0\x01Deformer"), FbxProp.Str("Skin"));
                    skinNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                    objects.Add(skinNode);
                    ConnectOO(skinId, geomId);

                    int bCount = em.BoneNodeIndices.Length;
                    var boneVertLists = new List<int>[bCount];
                    var boneWeightLists = new List<double>[bCount];
                    for (int i = 0; i < vCount; i++)
                    {
                        BoneWeight bw = em.BoneWeights[i];
                        AddInfluence(bw.boneIndex0, bw.weight0, i);
                        AddInfluence(bw.boneIndex1, bw.weight1, i);
                        AddInfluence(bw.boneIndex2, bw.weight2, i);
                        AddInfluence(bw.boneIndex3, bw.weight3, i);
                    }

                    void AddInfluence(int bSlot, float w, int vIdx)
                    {
                        if (w <= 1e-6f || (uint)bSlot >= (uint)bCount) return;
                        if (boneVertLists[bSlot] == null)
                        {
                            boneVertLists[bSlot] = new List<int>();
                            boneWeightLists[bSlot] = new List<double>();
                        }
                        boneVertLists[bSlot].Add(vIdx);
                        boneWeightLists[bSlot].Add(w);
                    }

                    double[] identM = MatrixToFbxColMajor(Matrix4x4.identity);
                    for (int bSlot = 0; bSlot < bCount; bSlot++)
                    {
                        if (boneVertLists[bSlot] == null || boneVertLists[bSlot].Count == 0) continue;
                        long clusterId = AllocId();
                        Matrix4x4 ibm = (em.Bindposes != null && bSlot < em.Bindposes.Length) ? em.Bindposes[bSlot] : Matrix4x4.identity;
                        double[] linkM = MatrixToFbxColMajor(ibm.inverse);

                        var cluster = new FbxWriterNode("Deformer", FbxProp.I64(clusterId), FbxProp.Str($"Cluster_{bSlot}\0\x01SubDeformer"), FbxProp.Str("Cluster"));
                        cluster.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
                        cluster.Children.Add(new FbxWriterNode("Indexes", FbxProp.ArrI32(boneVertLists[bSlot].ToArray())));
                        cluster.Children.Add(new FbxWriterNode("Weights", FbxProp.ArrF64(boneWeightLists[bSlot].ToArray())));
                        cluster.Children.Add(new FbxWriterNode("Transform", FbxProp.ArrF64(identM)));
                        cluster.Children.Add(new FbxWriterNode("TransformLink", FbxProp.ArrF64(linkM)));
                        objects.Add(cluster);
                        ConnectOO(clusterId, skinId);

                        int boneNodeIdx = em.BoneNodeIndices[bSlot];
                        if (boneNodeIdx >= 0 && boneNodeIdx < nodeIds.Length)
                        {
                            ConnectOO(nodeIds[boneNodeIdx], clusterId);
                        }
                    }
                }
            }

            bool hasAnim = false;
            GameObject animTarget = roots.Count > 0 ? roots[0] : null;
            if (animTarget != null && clip != null && clip.length > 0f)
            {
                hasAnim = AppendSampledFbxAnimation(animTarget, scene, clip, nodeIds, AllocId, objects, connections);
            }

            var headerExt = new FbxWriterNode("FBXHeaderExtension");
            headerExt.Children.Add(new FbxWriterNode("FBXHeaderVersion", FbxProp.I32(1003)));
            headerExt.Children.Add(new FbxWriterNode("FBXVersion", FbxProp.I32(7400)));
            var objRoot = new FbxWriterNode("Objects");
            objRoot.Children.AddRange(objects);
            var connRoot = new FbxWriterNode("Connections");
            connRoot.Children.AddRange(connections);

            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            byte[] finalBytes;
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
                finalBytes = ms.ToArray();
            }
            File.WriteAllBytes(outPath, finalBytes);

            report = new ExportReport
            {
                Path = outPath,
                ByteLength = finalBytes.Length,
                MeshCount = scene.Meshes.Count,
                VertexCount = totalVertices,
                TriangleCount = totalTriangles,
                NodeCount = scene.Transforms.Count,
                SkinCount = skinCount,
                TextureCount = scene.TexturePngs.Count,
                HasAnimation = hasAnim,
            };
            return outPath;
        }

        private static bool AppendSampledFbxAnimation(
            GameObject root,
            ExtractedScene scene,
            AnimationClip clip,
            long[] nodeIds,
            Func<long> allocId,
            List<FbxWriterNode> objects,
            List<FbxWriterNode> connections)
        {
            const float step = 1f / 30f;
            int samples = Mathf.Clamp(Mathf.CeilToInt(clip.length / step) + 1, 2, 1800);
            float dt = clip.length / (samples - 1);
            long[] kTimes = new long[samples];
            for (int k = 0; k < samples; k++)
            {
                kTimes[k] = (long)Math.Round(k * dt * FbxTicksPerSecond);
            }

            int nodeCount = scene.Transforms.Count;
            var savedPos = new Vector3[nodeCount];
            var savedRot = new Quaternion[nodeCount];
            for (int n = 0; n < nodeCount; n++)
            {
                savedPos[n] = scene.Transforms[n].localPosition;
                savedRot[n] = scene.Transforms[n].localRotation;
            }

            var posSamples = new Vector3[nodeCount, samples];
            var eulerSamples = new Vector3[nodeCount, samples];
            for (int k = 0; k < samples; k++)
            {
                clip.SampleAnimation(root, k * dt);
                for (int n = 1; n < nodeCount; n++)
                {
                    posSamples[n, k] = scene.Transforms[n].localPosition;
                    eulerSamples[n, k] = scene.Transforms[n].localEulerAngles;
                }
            }

            for (int n = 0; n < nodeCount; n++)
            {
                scene.Transforms[n].localPosition = savedPos[n];
                scene.Transforms[n].localRotation = savedRot[n];
            }

            long stackId = allocId();
            long layerId = allocId();
            long stopTicks = (long)Math.Round(clip.length * FbxTicksPerSecond);
            var stack = new FbxWriterNode("AnimationStack", FbxProp.I64(stackId), FbxProp.Str(clip.name + "\0\x01AnimStack"), FbxProp.Str(""));
            var p70 = new FbxWriterNode("Properties70");
            p70.Children.Add(new FbxWriterNode("P", FbxProp.Str("LocalStop"), FbxProp.Str("KTime"), FbxProp.Str("Time"), FbxProp.Str(""), FbxProp.I64(stopTicks)));
            stack.Children.Add(p70);
            var layer = new FbxWriterNode("AnimationLayer", FbxProp.I64(layerId), FbxProp.Str(clip.name + "\0\x01AnimLayer"), FbxProp.Str(""));
            objects.Add(stack);
            objects.Add(layer);
            connections.Add(new FbxWriterNode("C", FbxProp.Str("OO"), FbxProp.I64(layerId), FbxProp.I64(stackId)));

            string[] axisLabels = { "d|X", "d|Y", "d|Z" };
            int curveCount = 0;
            for (int n = 1; n < nodeCount; n++)
            {
                bool posMoved = false;
                bool rotMoved = false;
                Vector3 p0 = posSamples[n, 0];
                Vector3 e0 = eulerSamples[n, 0];
                for (int k = 1; k < samples; k++)
                {
                    if (!posMoved && (posSamples[n, k] - p0).sqrMagnitude > 1e-8f) posMoved = true;
                    if (!rotMoved && (eulerSamples[n, k] - e0).sqrMagnitude > 1e-5f) rotMoved = true;
                    if (posMoved && rotMoved) break;
                }

                if (posMoved)
                {
                    AddVec3CurveNode(nodeIds[n], "T", "Lcl Translation", k => posSamples[n, k]);
                    curveCount++;
                }
                if (rotMoved)
                {
                    AddVec3CurveNode(nodeIds[n], "R", "Lcl Rotation", k => eulerSamples[n, k]);
                    curveCount++;
                }
            }

            void AddVec3CurveNode(long boneId, string shortTag, string propName, Func<int, Vector3> eval)
            {
                long cnId = allocId();
                Vector3 init = eval(0);
                var cn = new FbxWriterNode("AnimationCurveNode", FbxProp.I64(cnId), FbxProp.Str(shortTag + "\0\x01AnimCurveNode"), FbxProp.Str(""));
                var cnP70 = new FbxWriterNode("Properties70");
                cnP70.Children.Add(new FbxWriterNode("P", FbxProp.Str("d|X"), FbxProp.Str("Number"), FbxProp.Str(""), FbxProp.Str("A"), FbxProp.F64(init.x)));
                cnP70.Children.Add(new FbxWriterNode("P", FbxProp.Str("d|Y"), FbxProp.Str("Number"), FbxProp.Str(""), FbxProp.Str("A"), FbxProp.F64(init.y)));
                cnP70.Children.Add(new FbxWriterNode("P", FbxProp.Str("d|Z"), FbxProp.Str("Number"), FbxProp.Str(""), FbxProp.Str("A"), FbxProp.F64(init.z)));
                cn.Children.Add(cnP70);
                objects.Add(cn);
                connections.Add(new FbxWriterNode("C", FbxProp.Str("OO"), FbxProp.I64(cnId), FbxProp.I64(layerId)));
                connections.Add(new FbxWriterNode("C", FbxProp.Str("OP"), FbxProp.I64(cnId), FbxProp.I64(boneId), FbxProp.Str(propName)));

                for (int axis = 0; axis < 3; axis++)
                {
                    long cId = allocId();
                    float[] vals = new float[samples];
                    for (int k = 0; k < samples; k++)
                    {
                        Vector3 v = eval(k);
                        vals[k] = axis == 0 ? v.x : (axis == 1 ? v.y : v.z);
                    }
                    var curve = new FbxWriterNode("AnimationCurve", FbxProp.I64(cId), FbxProp.Str("\0\x01AnimCurve"), FbxProp.Str(""));
                    curve.Children.Add(new FbxWriterNode("Default", FbxProp.F64(vals[0])));
                    curve.Children.Add(new FbxWriterNode("KeyVer", FbxProp.I32(4008)));
                    curve.Children.Add(new FbxWriterNode("KeyTime", FbxProp.ArrI64(kTimes)));
                    curve.Children.Add(new FbxWriterNode("KeyValueFloat", FbxProp.ArrF32(vals)));
                    objects.Add(curve);
                    connections.Add(new FbxWriterNode("C", FbxProp.Str("OP"), FbxProp.I64(cId), FbxProp.I64(cnId), FbxProp.Str(axisLabels[axis])));
                }
            }

            return curveCount > 0;
        }

        private static double[] MatrixToFbxColMajor(Matrix4x4 m)
        {
            var arr = new double[16];
            for (int col = 0; col < 4; col++)
            {
                for (int row = 0; row < 4; row++)
                {
                    arr[col * 4 + row] = m[row, col];
                }
            }
            return arr;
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
            public static byte[] Raw(byte[] raw)
            {
                byte[] src = raw ?? Array.Empty<byte>();
                var b = new byte[5 + src.Length];
                b[0] = (byte)'R';
                Buffer.BlockCopy(BitConverter.GetBytes((uint)src.Length), 0, b, 1, 4);
                Buffer.BlockCopy(src, 0, b, 5, src.Length);
                return b;
            }
            public static byte[] ArrF32(float[] arr)
            {
                byte[] raw = new byte[arr.Length * 4];
                Buffer.BlockCopy(arr, 0, raw, 0, raw.Length);
                return EncodeArray((byte)'f', arr.Length, raw);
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
            public static byte[] ArrI64(long[] arr)
            {
                byte[] raw = new byte[arr.Length * 8];
                Buffer.BlockCopy(arr, 0, raw, 0, raw.Length);
                return EncodeArray((byte)'l', arr.Length, raw);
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
