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
            public int BlendShapeCount;
            public int LightmapCount;
            public bool HasAnimation;
            public bool ShadowOff;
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

        private sealed class RawBlendShape
        {
            public string Name;
            public float FullWeight = 100f;
            public int[] Indices;
            public Vector3[] DeltaPos;
            public Vector3[] DeltaNormals;
        }

        private sealed class MaterialSlot
        {
            public string MaterialName = "default_mat";
            public Color BaseColor = Color.white;
            public string AlphaMode = "OPAQUE";
            public float AlphaCutoff = 0.5f;
            public int TextureIndex = -1;
            public int ShadowTexIndex = -1;
            public int ValueTexIndex = -1;
            public int FaceShadowTexIndex = -1;
            public int EyelashMaskTexIndex = -1;
            public bool IsEye;
            public bool IsEyeHighlight;
            public bool UseFaceSdf;
            public Color DefaultSkinColor = new Color(0.992f, 0.961f, 0.922f, 1f);
            public Color Shadow1SkinColor = new Color(0.953f, 0.808f, 0.776f, 1f);
            public Color Shadow2SkinColor = new Color(0.894f, 0.678f, 0.659f, 1f);
        }

        private sealed class SubmeshPart
        {
            public int[] Triangles;
            public MaterialSlot Material;
        }

        private sealed class RawMeshBuffers
        {
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uv0;
            public Vector2[] Uv1;
            public BoneWeight[] BoneWeights;
            public Matrix4x4[] Bindposes;
            public List<int[]> SubmeshTriangles;
            public List<RawBlendShape> BlendShapes;
        }

        private sealed class ExtractedMesh
        {
            public string Name;
            public int OwnerNodeIndex;
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uv0;
            public Vector2[] Uv1;
            public List<SubmeshPart> Submeshes;
            public List<RawBlendShape> BlendShapes;
            public BoneWeight[] BoneWeights;
            public Matrix4x4[] Bindposes;
            public int[] BoneNodeIndices;

            public int TotalTriangleIndices
            {
                get
                {
                    int sum = 0;
                    if (Submeshes != null)
                    {
                        for (int i = 0; i < Submeshes.Count; i++)
                        {
                            if (Submeshes[i]?.Triangles != null) sum += Submeshes[i].Triangles.Length;
                        }
                    }
                    return sum;
                }
            }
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
            public int LightmapCount;
        }

        private static List<RawBlendShape> ReadBlendShapes(Mesh shared, int vCount)
        {
            int shapeCount = shared != null ? shared.blendShapeCount : 0;
            if (shapeCount <= 0 || vCount <= 0)
            {
                return null;
            }

            if (shared.isReadable)
            {
                var list = new List<RawBlendShape>(shapeCount);
                var dPos = new Vector3[vCount];
                var dNrm = new Vector3[vCount];
                var dTan = new Vector3[vCount];
                for (int s = 0; s < shapeCount; s++)
                {
                    string sName = shared.GetBlendShapeName(s);
                    int frames = shared.GetBlendShapeFrameCount(s);
                    float fullWeight = frames > 0 ? shared.GetBlendShapeFrameWeight(s, frames - 1) : 100f;
                    var idxs = new List<int>();
                    var posList = new List<Vector3>();
                    var nrmList = new List<Vector3>();
                    if (frames > 0)
                    {
                        shared.GetBlendShapeFrameVertices(s, frames - 1, dPos, dNrm, dTan);
                        for (int v = 0; v < vCount; v++)
                        {
                            if (dPos[v].sqrMagnitude > 1e-12f || dNrm[v].sqrMagnitude > 1e-10f)
                            {
                                idxs.Add(v);
                                posList.Add(dPos[v]);
                                nrmList.Add(dNrm[v]);
                            }
                        }
                    }
                    list.Add(new RawBlendShape
                    {
                        Name = string.IsNullOrEmpty(sName) ? $"Shape_{s}" : sName,
                        FullWeight = fullWeight > 0f ? fullWeight : 100f,
                        Indices = idxs.ToArray(),
                        DeltaPos = posList.ToArray(),
                        DeltaNormals = nrmList.ToArray(),
                    });
                }
                return list;
            }

            // Non-readable GPU mesh: read sparse per-shape delta buffer via Unity 2022.3 GraphicsBuffer API
            try
            {
                using (GraphicsBuffer bsBuf = shared.GetBlendShapeBuffer(BlendShapeBufferLayout.PerShape))
                {
                    if (bsBuf == null || bsBuf.count <= 0 || bsBuf.stride < 16)
                    {
                        Debug.LogWarning($"[ProSek] GPU blendshape buffer unavailable on '{shared.name}' (shapes={shapeCount})");
                        return null;
                    }
                    int totalEntries = bsBuf.count;
                    int stride = bsBuf.stride;
                    byte[] rawBytes = new byte[totalEntries * stride];
                    bsBuf.GetData(rawBytes);

                    var list = new List<RawBlendShape>(shapeCount);
                    int nonEmptyShapes = 0;
                    for (int s = 0; s < shapeCount; s++)
                    {
                        string sName = shared.GetBlendShapeName(s);
                        int frames = shared.GetBlendShapeFrameCount(s);
                        float fullWeight = frames > 0 ? shared.GetBlendShapeFrameWeight(s, frames - 1) : 100f;
                        BlendShapeBufferRange range = shared.GetBlendShapeBufferRange(s);
                        uint start = range.startIndex;
                        uint end = range.endIndex;

                        var idxs = new List<int>();
                        var posList = new List<Vector3>();
                        var nrmList = new List<Vector3>();
                        if (start < (uint)totalEntries && end >= start && end < (uint)totalEntries)
                        {
                            int count = (int)(end - start) + 1;
                            idxs.Capacity = count;
                            posList.Capacity = count;
                            nrmList.Capacity = count;
                            for (uint ei = start; ei <= end; ei++)
                            {
                                int off = (int)ei * stride;
                                uint vIdxU = BitConverter.ToUInt32(rawBytes, off);
                                if (vIdxU >= (uint)vCount)
                                {
                                    continue;
                                }
                                Vector3 dp = new Vector3(
                                    BitConverter.ToSingle(rawBytes, off + 4),
                                    BitConverter.ToSingle(rawBytes, off + 8),
                                    BitConverter.ToSingle(rawBytes, off + 12));
                                Vector3 dn = stride >= 28
                                    ? new Vector3(
                                        BitConverter.ToSingle(rawBytes, off + 16),
                                        BitConverter.ToSingle(rawBytes, off + 20),
                                        BitConverter.ToSingle(rawBytes, off + 24))
                                    : Vector3.zero;
                                idxs.Add((int)vIdxU);
                                posList.Add(dp);
                                nrmList.Add(dn);
                            }
                            if (idxs.Count > 0) nonEmptyShapes++;
                        }

                        list.Add(new RawBlendShape
                        {
                            Name = string.IsNullOrEmpty(sName) ? $"Shape_{s}" : sName,
                            FullWeight = fullWeight > 0f ? fullWeight : 100f,
                            Indices = idxs.ToArray(),
                            DeltaPos = posList.ToArray(),
                            DeltaNormals = nrmList.ToArray(),
                        });
                    }
                    Debug.Log($"[ProSek] Read GPU blendshapes on '{shared.name}': shapes={list.Count} (nonEmpty={nonEmptyShapes}) entries={totalEntries} stride={stride}");
                    return list;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ProSek] GPU blendshape read failed on '{shared.name}': {e.Message}");
                return null;
            }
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
                Vector2[] uv1 = shared.uv2;
                if (uv1 == null || uv1.Length != vCount)
                {
                    uv1 = null;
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
                    Uv1 = uv1,
                    BoneWeights = bws,
                    Bindposes = bps,
                    SubmeshTriangles = subTris,
                    BlendShapes = ReadBlendShapes(shared, vCount),
                };
            }

            // Non-readable GPU mesh: read vertex streams, index buffer & blendshape buffer directly from GraphicsBuffer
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
                    Vector2[] uv1 = baked.uv2;
                    if (uv1 == null || uv1.Length != vCount) uv1 = null;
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
                        Uv1 = uv1,
                        SubmeshTriangles = subTris,
                        BlendShapes = ReadBlendShapes(shared, vCount),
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
                Vector2[] uv1 = null;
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

                        case VertexAttribute.TexCoord1:
                            uv1 = new Vector2[vCount];
                            for (int v = 0; v < vCount; v++)
                            {
                                int baseOff = v * stride + attrOff;
                                float u = dim > 0 ? ReadAttrFloat(buf, baseOff, ad.format) : 0f;
                                float w = dim > 1 ? ReadAttrFloat(buf, baseOff + elemBytes, ad.format) : 0f;
                                uv1[v] = new Vector2(u, w);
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
                    Uv1 = uv1,
                    BoneWeights = bws,
                    Bindposes = SafeReadBindposes(shared, smr),
                    SubmeshTriangles = subTris,
                    BlendShapes = ReadBlendShapes(shared, vCount),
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
            var lightmapTexIndices = new HashSet<int>();
            int RegisterTex(Texture tex, bool alphaFromRed)
            {
                if (tex == null || tex == Texture2D.whiteTexture || tex == Texture2D.blackTexture || tex == Texture2D.grayTexture)
                {
                    return -1;
                }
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

            void RecordLightmaps(MaterialSlot slot)
            {
                if (slot == null) return;
                if (slot.ShadowTexIndex >= 0) lightmapTexIndices.Add(slot.ShadowTexIndex);
                if (slot.ValueTexIndex >= 0) lightmapTexIndices.Add(slot.ValueTexIndex);
                if (slot.FaceShadowTexIndex >= 0) lightmapTexIndices.Add(slot.FaceShadowTexIndex);
                if (slot.EyelashMaskTexIndex >= 0) lightmapTexIndices.Add(slot.EyelashMaskTexIndex);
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
                    bool keepUnified = raw.BlendShapes != null && raw.BlendShapes.Count > 0;

                    if (keepUnified)
                    {
                        var subParts = new List<SubmeshPart>();
                        int vCount = raw.Vertices.Length;
                        for (int si = 0; si < subCount; si++)
                        {
                            int[] tris = raw.SubmeshTriangles[si];
                            if (tris == null || tris.Length < 3)
                            {
                                continue;
                            }
                            var cleanTris = new List<int>(tris.Length);
                            for (int t = 0; t + 2 < tris.Length; t += 3)
                            {
                                int i0 = tris[t];
                                int i1 = tris[t + 1];
                                int i2 = tris[t + 2];
                                if ((uint)i0 < (uint)vCount && (uint)i1 < (uint)vCount && (uint)i2 < (uint)vCount)
                                {
                                    cleanTris.Add(i0);
                                    cleanTris.Add(i1);
                                    cleanTris.Add(i2);
                                }
                            }
                            if (cleanTris.Count < 3)
                            {
                                continue;
                            }
                            Material mat = (mats != null && si < mats.Length) ? mats[si] : null;
                            MaterialSlot slot = ResolveMaterialSlot(mat, RegisterTex, $"{r.name}_mat_{si}");
                            RecordLightmaps(slot);
                            subParts.Add(new SubmeshPart
                            {
                                Triangles = cleanTris.ToArray(),
                                Material = slot,
                            });
                        }

                        if (subParts.Count > 0)
                        {
                            scene.Meshes.Add(new ExtractedMesh
                            {
                                Name = r.name,
                                OwnerNodeIndex = ownerNodeIdx,
                                Vertices = raw.Vertices,
                                Normals = raw.Normals,
                                Uv0 = raw.Uv0,
                                Uv1 = raw.Uv1,
                                Submeshes = subParts,
                                BlendShapes = raw.BlendShapes,
                                BoneWeights = boneNodes != null ? raw.BoneWeights : null,
                                Bindposes = boneNodes != null ? raw.Bindposes : null,
                                BoneNodeIndices = boneNodes,
                            });
                        }
                        continue;
                    }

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
                            raw.Uv1,
                            boneNodes != null ? raw.BoneWeights : null,
                            tris,
                            out Vector3[] cVerts,
                            out Vector3[] cNorms,
                            out Vector2[] cUv,
                            out Vector2[] cUv1,
                            out BoneWeight[] cBws,
                            out int[] cTris);

                        if (cVerts.Length == 0 || cTris.Length < 3)
                        {
                            continue;
                        }

                        Material mat = (mats != null && si < mats.Length) ? mats[si] : null;
                        string meshName = subCount > 1 ? $"{r.name}_{si}" : r.name;
                        MaterialSlot slot = ResolveMaterialSlot(mat, RegisterTex, $"{meshName}_mat");
                        RecordLightmaps(slot);

                        scene.Meshes.Add(new ExtractedMesh
                        {
                            Name = meshName,
                            OwnerNodeIndex = ownerNodeIdx,
                            Vertices = cVerts,
                            Normals = cNorms,
                            Uv0 = cUv,
                            Uv1 = cUv1,
                            Submeshes = new List<SubmeshPart>
                            {
                                new SubmeshPart
                                {
                                    Triangles = cTris,
                                    Material = slot,
                                },
                            },
                            BlendShapes = null,
                            BoneWeights = boneNodes != null ? cBws : null,
                            Bindposes = boneNodes != null ? raw.Bindposes : null,
                            BoneNodeIndices = boneNodes,
                        });
                    }
                }
            }

            scene.LightmapCount = lightmapTexIndices.Count;
            return scene;
        }

        private static void CompactSubmesh(
            Vector3[] srcVerts,
            Vector3[] srcNorms,
            Vector2[] srcUv,
            Vector2[] srcUv1,
            BoneWeight[] srcBws,
            int[] srcTris,
            out Vector3[] dstVerts,
            out Vector3[] dstNorms,
            out Vector2[] dstUv,
            out Vector2[] dstUv1,
            out BoneWeight[] dstBws,
            out int[] dstTris)
        {
            int srcCount = srcVerts.Length;
            var remap = new Dictionary<int, int>(Mathf.Min(srcCount, srcTris.Length));
            var vList = new List<Vector3>();
            var nList = new List<Vector3>();
            var uList = new List<Vector2>();
            List<Vector2> u1List = srcUv1 != null && srcUv1.Length == srcCount ? new List<Vector2>() : null;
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
                u1List?.Add(srcUv1[oldIdx]);
                bwList?.Add(srcBws[oldIdx]);
                return newIdx;
            }

            dstVerts = vList.ToArray();
            dstNorms = nList.ToArray();
            dstUv = uList.ToArray();
            dstUv1 = u1List?.ToArray();
            dstBws = bwList?.ToArray();
            dstTris = tList.ToArray();
        }

        private static Texture GetFirstTexture(Material mat, params string[] propNames)
        {
            if (mat == null) return null;
            for (int i = 0; i < propNames.Length; i++)
            {
                if (mat.HasProperty(propNames[i]))
                {
                    Texture t = mat.GetTexture(propNames[i]);
                    if (t != null && t != Texture2D.whiteTexture && t != Texture2D.blackTexture && t != Texture2D.grayTexture)
                    {
                        return t;
                    }
                }
            }
            return null;
        }

        private static MaterialSlot ResolveMaterialSlot(
            Material mat,
            Func<Texture, bool, int> registerTex,
            string fallbackName)
        {
            var slot = new MaterialSlot
            {
                MaterialName = mat != null && !string.IsNullOrEmpty(mat.name) ? mat.name : fallbackName,
            };
            if (mat == null)
            {
                return slot;
            }

            string matName = slot.MaterialName;
            bool isEyeHighlight = (mat.HasProperty("_IsEyeHighlight") && mat.GetFloat("_IsEyeHighlight") > 0.5f) ||
                                  matName.IndexOf("_ehl_", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isEye = (mat.HasProperty("_IsEye") && mat.GetFloat("_IsEye") > 0.5f) ||
                         matName.IndexOf("_eye_", StringComparison.OrdinalIgnoreCase) >= 0;
            slot.IsEyeHighlight = isEyeHighlight;
            slot.IsEye = isEye && !isEyeHighlight;

            slot.TextureIndex = registerTex(mat.mainTexture, isEyeHighlight);

            Texture shadowTex = GetFirstTexture(mat, "_ShadowTex", "_1st_ShadeMap");
            Texture valueTex = GetFirstTexture(mat, "_ValueTex", "_MaskTex");
            Texture faceSdfTex = GetFirstTexture(mat, "_FaceShadowTex");
            Texture eyelashMaskTex = GetFirstTexture(mat, "_EyelashMaskTex");
            slot.ShadowTexIndex = registerTex(shadowTex, false);
            slot.ValueTexIndex = registerTex(valueTex, false);
            slot.FaceShadowTexIndex = registerTex(faceSdfTex, false);
            slot.EyelashMaskTexIndex = registerTex(eyelashMaskTex, false);
            slot.UseFaceSdf = slot.FaceShadowTexIndex >= 0 && (!mat.HasProperty("_UseFaceSDF") || mat.GetFloat("_UseFaceSDF") > 0.5f);

            if (mat.HasProperty("_DefaultSkinColor")) slot.DefaultSkinColor = mat.GetColor("_DefaultSkinColor");
            if (mat.HasProperty("_Shadow1SkinColor")) slot.Shadow1SkinColor = mat.GetColor("_Shadow1SkinColor");
            if (mat.HasProperty("_Shadow2SkinColor")) slot.Shadow2SkinColor = mat.GetColor("_Shadow2SkinColor");

            bool applyTint = !mat.HasProperty("_UseTint") || mat.GetFloat("_UseTint") > 0.5f;
            if (applyTint && mat.HasProperty("_Color"))
            {
                slot.BaseColor = mat.GetColor("_Color");
            }

            string shName = mat.shader != null ? mat.shader.name : string.Empty;
            if (isEyeHighlight)
            {
                slot.AlphaMode = "MASK";
                slot.AlphaCutoff = mat.HasProperty("_Threshold") ? Mathf.Clamp(mat.GetFloat("_Threshold"), 0.05f, 0.95f) : 0.5f;
            }
            else if (shName.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     shName.IndexOf("StageAdd", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                slot.AlphaMode = "BLEND";
            }
            else if (mat.HasProperty("_Mode") && mat.GetFloat("_Mode") > 0.5f)
            {
                slot.AlphaMode = "MASK";
                slot.AlphaCutoff = mat.HasProperty("_Cutoff") ? Mathf.Clamp(mat.GetFloat("_Cutoff"), 0.01f, 0.99f) : 0.5f;
            }
            return slot;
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
            return ExportGlb(new[] { root }, root != null ? root.name : "model", outPath, clip, false, false, out _);
        }

        public static string ExportGlb(
            IReadOnlyList<GameObject> roots,
            string sceneName,
            string outPath,
            AnimationClip clip,
            bool preserveRootTransforms,
            out ExportReport report)
        {
            return ExportGlb(roots, sceneName, outPath, clip, preserveRootTransforms, false, out report);
        }

        public static string ExportGlb(
            IReadOnlyList<GameObject> roots,
            string sceneName,
            string outPath,
            AnimationClip clip,
            bool preserveRootTransforms,
            bool shadowOff,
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
            int totalBlendShapes = 0;

            int AddGltfMaterial(MaterialSlot slot)
            {
                int matIdx = materialsJson.Count;
                string baseTexField = slot.TextureIndex >= 0 ? $",\"baseColorTexture\":{{\"index\":{slot.TextureIndex}}}" : string.Empty;
                string cutoffField = slot.AlphaMode == "MASK"
                    ? string.Format(inv, ",\"alphaCutoff\":{0:R}", slot.AlphaCutoff)
                    : string.Empty;
                string unlitExt = shadowOff ? ",\"extensions\":{\"KHR_materials_unlit\":{}}" : string.Empty;
                var mapParts = new List<string>();
                if (slot.ShadowTexIndex >= 0) mapParts.Add($"\"shadowTex\":{slot.ShadowTexIndex}");
                if (slot.ValueTexIndex >= 0) mapParts.Add($"\"valueTex\":{slot.ValueTexIndex}");
                if (slot.FaceShadowTexIndex >= 0) mapParts.Add($"\"faceShadowTex\":{slot.FaceShadowTexIndex}");
                if (slot.EyelashMaskTexIndex >= 0) mapParts.Add($"\"eyelashMaskTex\":{slot.EyelashMaskTexIndex}");
                string extrasField = string.Format(inv,
                    ",\"extras\":{{\"sekaiMaps\":{{{0}}},\"useFaceSdf\":{1},\"isEye\":{2},\"isEyeHighlight\":{3},\"shadowOff\":{4},\"skinColors\":{{\"default\":[{5:R},{6:R},{7:R}],\"shadow1\":[{8:R},{9:R},{10:R}],\"shadow2\":[{11:R},{12:R},{13:R}]}}}}",
                    string.Join(",", mapParts),
                    slot.UseFaceSdf ? "true" : "false",
                    slot.IsEye ? "true" : "false",
                    slot.IsEyeHighlight ? "true" : "false",
                    shadowOff ? "true" : "false",
                    slot.DefaultSkinColor.r, slot.DefaultSkinColor.g, slot.DefaultSkinColor.b,
                    slot.Shadow1SkinColor.r, slot.Shadow1SkinColor.g, slot.Shadow1SkinColor.b,
                    slot.Shadow2SkinColor.r, slot.Shadow2SkinColor.g, slot.Shadow2SkinColor.b);

                materialsJson.Add(string.Format(inv,
                    "{{\"name\":\"{0}\",\"pbrMetallicRoughness\":{{\"baseColorFactor\":[{1:R},{2:R},{3:R},{4:R}],\"metallicFactor\":0,\"roughnessFactor\":0.9{5}}},\"alphaMode\":\"{6}\"{7},\"doubleSided\":true{8}{9}}}",
                    EscapeJson(slot.MaterialName), slot.BaseColor.r, slot.BaseColor.g, slot.BaseColor.b, slot.BaseColor.a, baseTexField, slot.AlphaMode, cutoffField, unlitExt, extrasField));
                return matIdx;
            }

            foreach (ExtractedMesh em in scene.Meshes)
            {
                int vCount = em.Vertices.Length;
                totalVertices += vCount;
                totalTriangles += em.TotalTriangleIndices / 3;

                byte[] posBytes = new byte[vCount * 12];
                byte[] nrmBytes = new byte[vCount * 12];
                byte[] uvBytes = new byte[vCount * 8];
                bool hasUv1 = em.Uv1 != null && em.Uv1.Length == vCount;
                byte[] uv1Bytes = hasUv1 ? new byte[vCount * 8] : null;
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
                    if (hasUv1)
                    {
                        Buffer.BlockCopy(BitConverter.GetBytes(em.Uv1[i].x), 0, uv1Bytes, i * 8, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(1f - em.Uv1[i].y), 0, uv1Bytes, i * 8 + 4, 4);
                    }
                }

                string posMinMax = string.Format(inv, "\"min\":[{0:R},{1:R},{2:R}],\"max\":[{3:R},{4:R},{5:R}]",
                    minV.x, minV.y, minV.z, maxV.x, maxV.y, maxV.z);
                int posAcc = AddAccessor(posBytes, 5126, vCount, "VEC3", 34962, posMinMax);
                int nrmAcc = AddAccessor(nrmBytes, 5126, vCount, "VEC3", 34962);
                int uvAcc = AddAccessor(uvBytes, 5126, vCount, "VEC2", 34962);
                string uv1Attr = string.Empty;
                if (hasUv1)
                {
                    int uv1Acc = AddAccessor(uv1Bytes, 5126, vCount, "VEC2", 34962);
                    uv1Attr = $",\"TEXCOORD_1\":{uv1Acc}";
                }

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

                // Morph targets (glTF 2.0 dense VEC3 POSITION + NORMAL delta accessors shared across submesh primitives)
                string targetsField = string.Empty;
                string meshMorphMeta = string.Empty;
                if (em.BlendShapes != null && em.BlendShapes.Count > 0)
                {
                    int bsCount = em.BlendShapes.Count;
                    totalBlendShapes += bsCount;
                    var targetEntries = new List<string>(bsCount);
                    var targetNames = new List<string>(bsCount);
                    var zeroWeights = new string[bsCount];
                    for (int s = 0; s < bsCount; s++)
                    {
                        RawBlendShape bs = em.BlendShapes[s];
                        byte[] dpBytes = new byte[vCount * 12];
                        byte[] dnBytes = new byte[vCount * 12];
                        Vector3 minD = Vector3.zero;
                        Vector3 maxD = Vector3.zero;
                        if (bs.Indices != null)
                        {
                            for (int k = 0; k < bs.Indices.Length; k++)
                            {
                                int vi = bs.Indices[k];
                                if ((uint)vi >= (uint)vCount) continue;
                                Vector3 dp = new Vector3(-bs.DeltaPos[k].x, bs.DeltaPos[k].y, bs.DeltaPos[k].z);
                                Vector3 dn = new Vector3(-bs.DeltaNormals[k].x, bs.DeltaNormals[k].y, bs.DeltaNormals[k].z);
                                minD = Vector3.Min(minD, dp);
                                maxD = Vector3.Max(maxD, dp);
                                WriteFloat3(dpBytes, vi * 12, dp);
                                WriteFloat3(dnBytes, vi * 12, dn);
                            }
                        }
                        string dMinMax = string.Format(inv, "\"min\":[{0:R},{1:R},{2:R}],\"max\":[{3:R},{4:R},{5:R}]",
                            minD.x, minD.y, minD.z, maxD.x, maxD.y, maxD.z);
                        int dpAcc = AddAccessor(dpBytes, 5126, vCount, "VEC3", 34962, dMinMax);
                        int dnAcc = AddAccessor(dnBytes, 5126, vCount, "VEC3", 34962);
                        targetEntries.Add($"{{\"POSITION\":{dpAcc},\"NORMAL\":{dnAcc}}}");
                        targetNames.Add($"\"{EscapeJson(bs.Name)}\"");
                        zeroWeights[s] = "0";
                    }
                    targetsField = $",\"targets\":[{string.Join(",", targetEntries)}]";
                    meshMorphMeta = $",\"weights\":[{string.Join(",", zeroWeights)}],\"extras\":{{\"targetNames\":[{string.Join(",", targetNames)}]}}";
                }

                var primsJson = new List<string>(em.Submeshes.Count);
                for (int si = 0; si < em.Submeshes.Count; si++)
                {
                    SubmeshPart sp = em.Submeshes[si];
                    int[] srcTris = sp.Triangles;
                    // Reverse triangle winding (t0, t2, t1) to match right-handed CCW glTF 2.0 front faces
                    int[] rhTris = new int[srcTris.Length];
                    for (int t = 0; t + 2 < srcTris.Length; t += 3)
                    {
                        rhTris[t] = srcTris[t];
                        rhTris[t + 1] = srcTris[t + 2];
                        rhTris[t + 2] = srcTris[t + 1];
                    }
                    byte[] idxBytes = new byte[rhTris.Length * 4];
                    Buffer.BlockCopy(rhTris, 0, idxBytes, 0, idxBytes.Length);
                    int idxAcc = AddAccessor(idxBytes, 5125, rhTris.Length, "SCALAR", 34963);
                    int matIdx = AddGltfMaterial(sp.Material);
                    primsJson.Add($"{{\"attributes\":{{\"POSITION\":{posAcc},\"NORMAL\":{nrmAcc},\"TEXCOORD_0\":{uvAcc}{uv1Attr}{skinAttrs}}},\"indices\":{idxAcc},\"material\":{matIdx}{targetsField}}}");
                }

                int meshIdx = meshesJson.Count;
                meshesJson.Add($"{{\"name\":\"{EscapeJson(em.Name)}\",\"primitives\":[{string.Join(",", primsJson)}]{meshMorphMeta}}}");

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
            sb.Append("{\"asset\":{\"version\":\"2.0\",\"generator\":\"ProSekRuntimeExporter/2.1\"},\"scene\":0,");
            if (shadowOff) sb.Append("\"extensionsUsed\":[\"KHR_materials_unlit\"],");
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
                BlendShapeCount = totalBlendShapes,
                LightmapCount = scene.LightmapCount,
                HasAnimation = !string.IsNullOrEmpty(animField),
                ShadowOff = shadowOff,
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

        private const string FbxCreationTime = "1970-01-01 10:00:00:000";
        private static readonly byte[] FbxFileId =
        {
            0x28, 0xb3, 0x2a, 0xeb, 0xb6, 0x24, 0xcc, 0xc2,
            0xbf, 0xc8, 0xb0, 0x2a, 0xa9, 0x2b, 0xfc, 0xf1,
        };
        private static readonly byte[] FbxFootId =
        {
            0xfa, 0xbc, 0xab, 0x09, 0xd0, 0xc8, 0xd4, 0x66,
            0xb1, 0x76, 0xfb, 0x83, 0x1c, 0xf7, 0x26, 0x7e,
        };
        private static readonly byte[] FbxFooterMagic =
        {
            0xf8, 0x5a, 0x8c, 0x6a, 0xde, 0xf5, 0xd9, 0x7e,
            0xec, 0xe9, 0x0c, 0xe3, 0x75, 0x8f, 0x29, 0x0b,
        };

        private static Quaternion ReflectQuatX(Quaternion q)
        {
            return new Quaternion(q.x, -q.y, -q.z, q.w);
        }

        private static Vector3 QuatToFbxEulerDegXyz(Quaternion q)
        {
            double x = q.x, y = q.y, z = q.z, w = q.w;
            double norm = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (norm > 1e-12)
            {
                x /= norm; y /= norm; z /= norm; w /= norm;
            }
            else
            {
                return Vector3.zero;
            }

            const double rad2Deg = 180.0 / Math.PI;
            double sinp = 2.0 * (w * y - z * x);
            if (Math.Abs(sinp) >= 0.999999)
            {
                double ryLock = sinp >= 0.0 ? 90.0 : -90.0;
                double m01 = 2.0 * (x * y - w * z);
                double m11 = 1.0 - 2.0 * (x * x + z * z);
                double rzLock = Math.Atan2(-m01, m11) * rad2Deg;
                return new Vector3(0f, (float)ryLock, (float)rzLock);
            }

            double rx = Math.Atan2(2.0 * (w * x + y * z), 1.0 - 2.0 * (x * x + y * y)) * rad2Deg;
            double ry = Math.Asin(sinp) * rad2Deg;
            double rz = Math.Atan2(2.0 * (w * z + x * y), 1.0 - 2.0 * (y * y + z * z)) * rad2Deg;
            return new Vector3((float)rx, (float)ry, (float)rz);
        }

        private static Vector3 UnwrapEulerDeg(Vector3 cur, Vector3 prev)
        {
            cur.x = UnwrapAngleDeg(cur.x, prev.x);
            cur.y = UnwrapAngleDeg(cur.y, prev.y);
            cur.z = UnwrapAngleDeg(cur.z, prev.z);
            return cur;
        }

        private static float UnwrapAngleDeg(float angle, float reference)
        {
            float diff = angle - reference;
            while (diff > 180f) { angle -= 360f; diff -= 360f; }
            while (diff < -180f) { angle += 360f; diff += 360f; }
            return angle;
        }

        private static Matrix4x4 InvertMatrixSafe(Matrix4x4 m)
        {
            if (Mathf.Abs(m.determinant) < 1e-10f)
            {
                return Matrix4x4.identity;
            }
            return m.inverse;
        }

        private static void DecomposeMatrixTrs(Matrix4x4 m, out Vector3 pos, out Quaternion rot, out Vector3 scale)
        {
            pos = new Vector3(m.m03, m.m13, m.m23);
            Vector3 c0 = new Vector3(m.m00, m.m10, m.m20);
            Vector3 c1 = new Vector3(m.m01, m.m11, m.m21);
            Vector3 c2 = new Vector3(m.m02, m.m12, m.m22);
            float sx = c0.magnitude;
            float sy = c1.magnitude;
            float sz = c2.magnitude;
            if (Vector3.Dot(Vector3.Cross(c0, c1), c2) < 0f)
            {
                sx = -sx;
            }
            scale = new Vector3(
                Mathf.Abs(sx) > 1e-6f ? sx : 1f,
                Mathf.Abs(sy) > 1e-6f ? sy : 1f,
                Mathf.Abs(sz) > 1e-6f ? sz : 1f);
            Vector3 r0 = Mathf.Abs(scale.x) > 1e-6f ? c0 / scale.x : Vector3.right;
            Vector3 r1 = Mathf.Abs(scale.y) > 1e-6f ? c1 / scale.y : Vector3.up;
            Vector3 r2 = Mathf.Abs(scale.z) > 1e-6f ? c2 / scale.z : Vector3.forward;
            Matrix4x4 rm = Matrix4x4.identity;
            rm.SetColumn(0, new Vector4(r0.x, r0.y, r0.z, 0f));
            rm.SetColumn(1, new Vector4(r1.x, r1.y, r1.z, 0f));
            rm.SetColumn(2, new Vector4(r2.x, r2.y, r2.z, 0f));
            rot = rm.rotation;
            if (float.IsNaN(rot.x) || float.IsNaN(rot.y) || float.IsNaN(rot.z) || float.IsNaN(rot.w))
            {
                rot = Quaternion.identity;
            }
        }

        private static FbxWriterNode FbxP70(string name, string type1, string type2, string flags, params byte[][] values)
        {
            var props = new byte[4 + values.Length][];
            props[0] = FbxProp.Str(name);
            props[1] = FbxProp.Str(type1);
            props[2] = FbxProp.Str(type2);
            props[3] = FbxProp.Str(flags);
            for (int i = 0; i < values.Length; i++)
            {
                props[4 + i] = values[i];
            }
            return new FbxWriterNode("P", props);
        }

        private static FbxWriterNode BuildFbxDefinitionsNode(List<FbxWriterNode> objects)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (FbxWriterNode obj in objects)
            {
                counts[obj.Name] = counts.TryGetValue(obj.Name, out int c) ? c + 1 : 1;
            }

            var defs = new FbxWriterNode("Definitions");
            defs.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
            defs.Children.Add(new FbxWriterNode("Count", FbxProp.I32(objects.Count + 1)));

            var gsType = new FbxWriterNode("ObjectType", FbxProp.Str("GlobalSettings"));
            gsType.Children.Add(new FbxWriterNode("Count", FbxProp.I32(1)));
            defs.Children.Add(gsType);

            var ordered = new (string objType, string tmplName)[]
            {
                ("Model", "FbxNode"),
                ("NodeAttribute", "FbxNull"),
                ("Geometry", "FbxMesh"),
                ("Material", "FbxSurfacePhong"),
                ("Texture", "FbxFileTexture"),
                ("Video", "FbxVideo"),
                ("Deformer", "FbxDeformer"),
                ("Pose", "FbxPose"),
                ("AnimationStack", "FbxAnimStack"),
                ("AnimationLayer", "FbxAnimLayer"),
                ("AnimationCurveNode", "FbxAnimCurveNode"),
                ("AnimationCurve", "FbxAnimCurve"),
            };

            foreach (var entry in ordered)
            {
                if (!counts.TryGetValue(entry.objType, out int cnt) || cnt <= 0)
                {
                    continue;
                }
                var ot = new FbxWriterNode("ObjectType", FbxProp.Str(entry.objType));
                ot.Children.Add(new FbxWriterNode("Count", FbxProp.I32(cnt)));
                var pt = new FbxWriterNode("PropertyTemplate", FbxProp.Str(entry.tmplName));
                pt.Children.Add(new FbxWriterNode("Properties70"));
                ot.Children.Add(pt);
                defs.Children.Add(ot);
            }
            return defs;
        }

        private static void WriteFbxFooter(MemoryStream ms, uint version)
        {
            ms.Write(FbxFootId, 0, FbxFootId.Length);
            ms.Write(new byte[4], 0, 4);
            int ofs = (int)ms.Position;
            int pad = ((ofs + 15) & ~15) - ofs;
            if (pad == 0)
            {
                pad = 16;
            }
            ms.Write(new byte[pad], 0, pad);
            ms.Write(BitConverter.GetBytes(version), 0, 4);
            ms.Write(new byte[120], 0, 120);
            ms.Write(FbxFooterMagic, 0, FbxFooterMagic.Length);
        }

        public static string ExportFbx(GameObject root, string outPath, AnimationClip clip = null)
        {
            return ExportFbx(new[] { root }, root != null ? root.name : "model", outPath, clip, false, false, out _);
        }

        public static string ExportFbx(
            IReadOnlyList<GameObject> roots,
            string sceneName,
            string outPath,
            AnimationClip clip,
            bool preserveRootTransforms,
            out ExportReport report)
        {
            return ExportFbx(roots, sceneName, outPath, clip, preserveRootTransforms, false, out report);
        }

        public static string ExportFbx(
            IReadOnlyList<GameObject> roots,
            string sceneName,
            string outPath,
            AnimationClip clip,
            bool preserveRootTransforms,
            bool shadowOff,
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

            int nodeCount = scene.Transforms.Count;
            var topRootSet = new HashSet<int>(scene.RootNodeIndices);
            var parentIndices = new int[nodeCount];
            var nodeDepth = new int[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                Transform t = scene.Transforms[i];
                bool isTop = topRootSet.Contains(i);
                int pIdx = (!isTop && t.parent != null && scene.NodeIndex.TryGetValue(t.parent, out int pi)) ? pi : -1;
                parentIndices[i] = pIdx;
                nodeDepth[i] = pIdx >= 0 ? nodeDepth[pIdx] + 1 : 0;
            }

            // Pre-sample animation first so we know which container nodes (e.g. Position) are animated
            GameObject animTarget = roots.Count > 0 ? roots[0] : null;
            bool hasClip = animTarget != null && clip != null && clip.length > 0f;
            long[] sampledTimes = null;
            Vector3[,] sampledPos = null;
            Vector3[,] sampledEuler = null;
            var nodePosMoved = new bool[nodeCount];
            var nodeRotMoved = new bool[nodeCount];
            int animSamples = 0;
            long clipStopTicks = 0L;
            if (hasClip)
            {
                const float step = 1f / 30f;
                animSamples = Mathf.Clamp(Mathf.CeilToInt(clip.length / step) + 1, 2, 1800);
                float dt = clip.length / (animSamples - 1);
                sampledTimes = new long[animSamples];
                for (int k = 0; k < animSamples; k++)
                {
                    sampledTimes[k] = (long)Math.Round(k * dt * FbxTicksPerSecond);
                }
                clipStopTicks = (long)Math.Round(clip.length * FbxTicksPerSecond);

                var savedPos = new Vector3[nodeCount];
                var savedRot = new Quaternion[nodeCount];
                for (int n = 0; n < nodeCount; n++)
                {
                    savedPos[n] = scene.Transforms[n].localPosition;
                    savedRot[n] = scene.Transforms[n].localRotation;
                }

                sampledPos = new Vector3[nodeCount, animSamples];
                sampledEuler = new Vector3[nodeCount, animSamples];
                for (int k = 0; k < animSamples; k++)
                {
                    clip.SampleAnimation(animTarget, k * dt);
                    for (int n = 1; n < nodeCount; n++)
                    {
                        Vector3 lpS = scene.Transforms[n].localPosition;
                        sampledPos[n, k] = new Vector3(-lpS.x, lpS.y, lpS.z);
                        Vector3 eS = QuatToFbxEulerDegXyz(ReflectQuatX(scene.Transforms[n].localRotation));
                        sampledEuler[n, k] = k > 0 ? UnwrapEulerDeg(eS, sampledEuler[n, k - 1]) : eS;
                    }
                }

                for (int n = 0; n < nodeCount; n++)
                {
                    scene.Transforms[n].localPosition = savedPos[n];
                    scene.Transforms[n].localRotation = savedRot[n];
                }

                for (int n = 1; n < nodeCount; n++)
                {
                    Vector3 p0 = sampledPos[n, 0];
                    Vector3 e0 = sampledEuler[n, 0];
                    for (int k = 1; k < animSamples; k++)
                    {
                        if (!nodePosMoved[n] && (sampledPos[n, k] - p0).sqrMagnitude > 1e-8f) nodePosMoved[n] = true;
                        if (!nodeRotMoved[n] && (sampledEuler[n, k] - e0).sqrMagnitude > 1e-5f) nodeRotMoved[n] = true;
                        if (nodePosMoved[n] && nodeRotMoved[n]) break;
                    }
                }
            }

            // Identify actual skeleton bones (referenced by a skin cluster OR descendant of a skin bone).
            // Ancestor containers (e.g. root, Position, PositionOffset with height scale) remain Null nodes.
            bool hasAnySkinned = false;
            var boneNodeSet = new HashSet<int>();
            foreach (ExtractedMesh em in scene.Meshes)
            {
                if (em.BoneWeights != null && em.BoneNodeIndices != null && em.BoneNodeIndices.Length > 0)
                {
                    hasAnySkinned = true;
                    for (int bi = 0; bi < em.BoneNodeIndices.Length; bi++)
                    {
                        boneNodeSet.Add(em.BoneNodeIndices[bi]);
                    }
                }
            }

            var isLimbNode = new bool[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                int pIdx = parentIndices[i];
                isLimbNode[i] = hasAnySkinned && (boneNodeSet.Contains(i) || (pIdx >= 0 && isLimbNode[pIdx]));
            }

            // Compute baseline right-handed rest local/world transforms (neutralizing animated container offsets)
            var baseLocalRh = new Matrix4x4[nodeCount];
            var baseWorldRh = new Matrix4x4[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                Transform t = scene.Transforms[i];
                bool isTop = topRootSet.Contains(i);
                bool zeroRoot = !scene.PreserveRootTransforms && isTop;
                bool neutralizeAnimatedContainer = !isLimbNode[i] && (nodePosMoved[i] || nodeRotMoved[i]);

                Vector3 lp = (zeroRoot || neutralizeAnimatedContainer) ? Vector3.zero : (isTop ? t.position : t.localPosition);
                Quaternion lr = (zeroRoot || neutralizeAnimatedContainer) ? Quaternion.identity : (isTop ? t.rotation : t.localRotation);
                Vector3 ls = zeroRoot ? Vector3.one : (isTop ? t.lossyScale : t.localScale);

                Vector3 lpRh = new Vector3(-lp.x, lp.y, lp.z);
                Quaternion lrRh = ReflectQuatX(lr);
                baseLocalRh[i] = Matrix4x4.TRS(lpRh, lrRh, ls);
                int pIdx = parentIndices[i];
                baseWorldRh[i] = pIdx >= 0 ? baseWorldRh[pIdx] * baseLocalRh[i] : baseLocalRh[i];
            }

            // Compute unified world-space mesh alignment & canonical bone bind transforms across all skinned meshes
            // (so height-scaled roots like PositionOffset=1.58 and sub-prefabs like Face/Hair share one exact skeleton!)
            var meshAlignMap = new Dictionary<ExtractedMesh, Matrix4x4>();
            var meshClusterLinkMap = new Dictionary<ExtractedMesh, Matrix4x4[]>();
            var meshClusterTransformMap = new Dictionary<ExtractedMesh, Matrix4x4[]>();
            var canonicalBoneWorld = new Dictionary<int, Matrix4x4>();

            var skinnedOrder = new List<(ExtractedMesh em, int minDepth)>();
            foreach (ExtractedMesh em in scene.Meshes)
            {
                if (em.BoneWeights == null || em.BoneNodeIndices == null || em.BoneNodeIndices.Length == 0)
                {
                    continue;
                }
                int minD = int.MaxValue;
                for (int bi = 0; bi < em.BoneNodeIndices.Length; bi++)
                {
                    int ni = em.BoneNodeIndices[bi];
                    if ((uint)ni < (uint)nodeCount && nodeDepth[ni] < minD)
                    {
                        minD = nodeDepth[ni];
                    }
                }
                skinnedOrder.Add((em, minD));
            }
            skinnedOrder.Sort((a, b) => a.minDepth.CompareTo(b.minDepth));

            foreach (var entry in skinnedOrder)
            {
                ExtractedMesh em = entry.em;
                int bCount = em.BoneNodeIndices.Length;
                var ibmRhArr = new Matrix4x4[bCount];
                var invIbmRhArr = new Matrix4x4[bCount];
                for (int bi = 0; bi < bCount; bi++)
                {
                    Matrix4x4 rawBp = (em.Bindposes != null && bi < em.Bindposes.Length) ? em.Bindposes[bi] : Matrix4x4.identity;
                    Matrix4x4 ibmRh = ReflectBindposeX(rawBp);
                    if (Mathf.Abs(ibmRh.determinant) < 1e-10f)
                    {
                        ibmRh = Matrix4x4.identity;
                    }
                    ibmRhArr[bi] = ibmRh;
                    invIbmRhArr[bi] = InvertMatrixSafe(ibmRh);
                }

                // Prefer aligning via the shallowest bone already anchored in canonicalBoneWorld (e.g. Face/Hair -> Body Head)
                int sharedSlot = -1;
                int sharedDepth = int.MaxValue;
                int rootBoneSlot = 0;
                int rootBoneDepth = int.MaxValue;
                for (int bi = 0; bi < bCount; bi++)
                {
                    int ni = em.BoneNodeIndices[bi];
                    if ((uint)ni >= (uint)nodeCount) continue;
                    int d = nodeDepth[ni];
                    if (d < rootBoneDepth)
                    {
                        rootBoneDepth = d;
                        rootBoneSlot = bi;
                    }
                    if (canonicalBoneWorld.ContainsKey(ni) && d < sharedDepth)
                    {
                        sharedDepth = d;
                        sharedSlot = bi;
                    }
                }

                Matrix4x4 mMesh;
                if (sharedSlot >= 0)
                {
                    int sharedNi = em.BoneNodeIndices[sharedSlot];
                    mMesh = canonicalBoneWorld[sharedNi] * ibmRhArr[sharedSlot];
                }
                else
                {
                    int rootBoneNi = em.BoneNodeIndices[rootBoneSlot];
                    int pIdx = ((uint)rootBoneNi < (uint)nodeCount) ? parentIndices[rootBoneNi] : -1;
                    mMesh = pIdx >= 0 ? baseWorldRh[pIdx] : Matrix4x4.identity;
                }

                meshAlignMap[em] = mMesh;
                var linkArr = new Matrix4x4[bCount];
                var xformArr = new Matrix4x4[bCount];
                for (int bi = 0; bi < bCount; bi++)
                {
                    Matrix4x4 linkMat = mMesh * invIbmRhArr[bi];
                    linkArr[bi] = linkMat;
                    xformArr[bi] = InvertMatrixSafe(linkMat);
                    int ni = em.BoneNodeIndices[bi];
                    if ((uint)ni < (uint)nodeCount && !canonicalBoneWorld.ContainsKey(ni))
                    {
                        canonicalBoneWorld[ni] = linkMat;
                    }
                }
                meshClusterLinkMap[em] = linkArr;
                meshClusterTransformMap[em] = xformArr;
            }

            // Build final unified rest world matrices so Model Lcl TRS, BindPose, and Cluster TransformLink agree 1:1
            var finalWorldRh = new Matrix4x4[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                if (canonicalBoneWorld.TryGetValue(i, out Matrix4x4 cw))
                {
                    finalWorldRh[i] = cw;
                }
                else
                {
                    int pIdx = parentIndices[i];
                    finalWorldRh[i] = pIdx >= 0 ? finalWorldRh[pIdx] * baseLocalRh[i] : baseLocalRh[i];
                }
            }

            // Emit hierarchy Models (LimbNode for skeleton bones, Null for containers/stages) with unique non-bone names
            var nodeIds = new long[nodeCount];
            var usedModelNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < nodeCount; i++)
            {
                Transform t = scene.Transforms[i];
                long id = AllocId();
                long attrId = AllocId();
                nodeIds[i] = id;

                int pIdx = parentIndices[i];
                Matrix4x4 localFinal = pIdx >= 0 ? InvertMatrixSafe(finalWorldRh[pIdx]) * finalWorldRh[i] : finalWorldRh[i];
                DecomposeMatrixTrs(localFinal, out Vector3 lpRh, out Quaternion lrRh, out Vector3 lsRh);
                Vector3 eulerRh = QuatToFbxEulerDegXyz(lrRh);

                bool isLimb = isLimbNode[i];
                string modelSubtype = isLimb ? "LimbNode" : "Null";
                string typeFlag = isLimb ? "Skeleton" : "Null";
                string modelName = t.name;
                if (!usedModelNames.Add(modelName) && !isLimb)
                {
                    int suffix = 1;
                    while (!usedModelNames.Add($"{t.name}_{suffix}"))
                    {
                        suffix++;
                    }
                    modelName = $"{t.name}_{suffix}";
                }

                var attrNode = new FbxWriterNode("NodeAttribute", FbxProp.I64(attrId), FbxProp.Str(modelName + "\u0000\u0001NodeAttribute"), FbxProp.Str(modelSubtype));
                attrNode.Children.Add(new FbxWriterNode("TypeFlags", FbxProp.Str(typeFlag)));
                if (isLimb)
                {
                    var attrP70 = new FbxWriterNode("Properties70");
                    attrP70.Children.Add(FbxP70("Size", "double", "Number", "", FbxProp.F64(1.0)));
                    attrNode.Children.Add(attrP70);
                }

                var limb = new FbxWriterNode("Model", FbxProp.I64(id), FbxProp.Str(modelName + "\u0000\u0001Model"), FbxProp.Str(modelSubtype));
                limb.Children.Add(new FbxWriterNode("Version", FbxProp.I32(232)));
                var p70 = new FbxWriterNode("Properties70");
                p70.Children.Add(FbxP70("Lcl Translation", "Lcl Translation", "", "A", FbxProp.F64(lpRh.x), FbxProp.F64(lpRh.y), FbxProp.F64(lpRh.z)));
                p70.Children.Add(FbxP70("Lcl Rotation", "Lcl Rotation", "", "A", FbxProp.F64(eulerRh.x), FbxProp.F64(eulerRh.y), FbxProp.F64(eulerRh.z)));
                p70.Children.Add(FbxP70("Lcl Scaling", "Lcl Scaling", "", "A", FbxProp.F64(lsRh.x), FbxProp.F64(lsRh.y), FbxProp.F64(lsRh.z)));
                p70.Children.Add(FbxP70("RotationOrder", "enum", "", "", FbxProp.I32(0)));
                p70.Children.Add(FbxP70("InheritType", "enum", "", "", FbxProp.I32(1)));
                p70.Children.Add(FbxP70("DefaultAttributeIndex", "int", "Integer", "", FbxProp.I32(0)));
                limb.Children.Add(p70);
                limb.Children.Add(new FbxWriterNode("MultiLayer", FbxProp.I32(0)));
                limb.Children.Add(new FbxWriterNode("MultiTake", FbxProp.I32(0)));
                limb.Children.Add(new FbxWriterNode("Shading", FbxProp.Bool(true)));
                limb.Children.Add(new FbxWriterNode("Culling", FbxProp.Str("CullingOff")));

                objects.Add(attrNode);
                objects.Add(limb);
                ConnectOO(attrId, id);
                ConnectOO(id, pIdx >= 0 ? nodeIds[pIdx] : 0L);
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

                var vidNode = new FbxWriterNode("Video", FbxProp.I64(vidId), FbxProp.Str(tname + "\u0000\u0001Video"), FbxProp.Str("Clip"));
                vidNode.Children.Add(new FbxWriterNode("Type", FbxProp.Str("Clip")));
                var vidP70 = new FbxWriterNode("Properties70");
                vidP70.Children.Add(FbxP70("Path", "KString", "XRefUrl", "", FbxProp.Str(relFn)));
                vidNode.Children.Add(vidP70);
                vidNode.Children.Add(new FbxWriterNode("UseMipMap", FbxProp.I32(0)));
                vidNode.Children.Add(new FbxWriterNode("Filename", FbxProp.Str(relFn)));
                vidNode.Children.Add(new FbxWriterNode("RelativeFilename", FbxProp.Str(relFn)));
                vidNode.Children.Add(new FbxWriterNode("Content", FbxProp.Raw(scene.TexturePngs[i])));

                var texNode = new FbxWriterNode("Texture", FbxProp.I64(texId), FbxProp.Str(tname + "\u0000\u0001Texture"), FbxProp.Str(""));
                texNode.Children.Add(new FbxWriterNode("Type", FbxProp.Str("TextureVideoClip")));
                texNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(202)));
                texNode.Children.Add(new FbxWriterNode("TextureName", FbxProp.Str(tname + "\u0000\u0001Texture")));
                var texP70 = new FbxWriterNode("Properties70");
                texP70.Children.Add(FbxP70("CurrentTextureBlendMode", "enum", "", "", FbxProp.I32(0)));
                texP70.Children.Add(FbxP70("UVSet", "KString", "", "", FbxProp.Str("UVMap")));
                texP70.Children.Add(FbxP70("UseMaterial", "bool", "", "", FbxProp.I32(1)));
                texP70.Children.Add(FbxP70("WrapModeU", "enum", "", "", FbxProp.I32(0)));
                texP70.Children.Add(FbxP70("WrapModeV", "enum", "", "", FbxProp.I32(0)));
                texNode.Children.Add(texP70);
                texNode.Children.Add(new FbxWriterNode("Media", FbxProp.Str(tname + "\u0000\u0001Video")));
                texNode.Children.Add(new FbxWriterNode("FileName", FbxProp.Str(relFn)));
                texNode.Children.Add(new FbxWriterNode("RelativeFilename", FbxProp.Str(relFn)));
                texNode.Children.Add(new FbxWriterNode("ModelUVTranslation", FbxProp.F64(0.0), FbxProp.F64(0.0)));
                texNode.Children.Add(new FbxWriterNode("ModelUVScaling", FbxProp.F64(1.0), FbxProp.F64(1.0)));
                texNode.Children.Add(new FbxWriterNode("Texture_Alpha_Source", FbxProp.Str("None")));
                texNode.Children.Add(new FbxWriterNode("Cropping", FbxProp.I32(0), FbxProp.I32(0), FbxProp.I32(0), FbxProp.I32(0)));

                objects.Add(vidNode);
                objects.Add(texNode);
                ConnectOO(vidId, texId);
            }

            int totalVertices = 0;
            int totalTriangles = 0;
            int totalBlendShapes = 0;
            int skinCount = 0;
            var bindPoseNodes = new Dictionary<long, Matrix4x4>();

            long EmitFbxMaterial(MaterialSlot slot)
            {
                long matId = AllocId();
                double alpha = Mathf.Clamp01(slot.BaseColor.a);
                double transp = 1.0 - alpha;
                var matNode = new FbxWriterNode("Material", FbxProp.I64(matId), FbxProp.Str(slot.MaterialName + "\u0000\u0001Material"), FbxProp.Str(""));
                matNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(102)));
                matNode.Children.Add(new FbxWriterNode("ShadingModel", FbxProp.Str("phong")));
                matNode.Children.Add(new FbxWriterNode("MultiLayer", FbxProp.I32(0)));
                var matP70 = new FbxWriterNode("Properties70");
                matP70.Children.Add(FbxP70("ShadingModel", "KString", "", "", FbxProp.Str("phong")));
                matP70.Children.Add(FbxP70("DiffuseColor", "Color", "", "A", FbxProp.F64(slot.BaseColor.r), FbxProp.F64(slot.BaseColor.g), FbxProp.F64(slot.BaseColor.b)));
                matP70.Children.Add(FbxP70("DiffuseFactor", "Number", "", "A", FbxProp.F64(shadowOff ? 0.0 : 1.0)));
                matP70.Children.Add(FbxP70("AmbientColor", "Color", "", "A", FbxProp.F64(0.0), FbxProp.F64(0.0), FbxProp.F64(0.0)));
                matP70.Children.Add(FbxP70("AmbientFactor", "Number", "", "A", FbxProp.F64(0.0)));
                matP70.Children.Add(FbxP70("SpecularColor", "Color", "", "A", FbxProp.F64(0.0), FbxProp.F64(0.0), FbxProp.F64(0.0)));
                matP70.Children.Add(FbxP70("SpecularFactor", "Number", "", "A", FbxProp.F64(0.0)));
                matP70.Children.Add(FbxP70("Shininess", "Number", "", "A", FbxProp.F64(2.0)));
                matP70.Children.Add(FbxP70("ShininessExponent", "Number", "", "A", FbxProp.F64(2.0)));
                matP70.Children.Add(FbxP70("EmissiveColor", "Color", "", "A",
                    FbxProp.F64(shadowOff ? slot.BaseColor.r : 0.0),
                    FbxProp.F64(shadowOff ? slot.BaseColor.g : 0.0),
                    FbxProp.F64(shadowOff ? slot.BaseColor.b : 0.0)));
                matP70.Children.Add(FbxP70("EmissiveFactor", "Number", "", "A", FbxProp.F64(shadowOff ? 1.0 : 0.0)));
                matP70.Children.Add(FbxP70("TransparentColor", "Color", "", "A", FbxProp.F64(transp), FbxProp.F64(transp), FbxProp.F64(transp)));
                matP70.Children.Add(FbxP70("TransparencyFactor", "Number", "", "A", FbxProp.F64(transp)));
                matP70.Children.Add(FbxP70("Opacity", "Number", "", "A", FbxProp.F64(alpha)));
                // Non-destructive Sekai lightmap & shading metadata for ProSek / custom importers
                if (slot.ShadowTexIndex >= 0 && slot.ShadowTexIndex < scene.TextureNames.Count)
                    matP70.Children.Add(FbxP70("SekaiShadowTex", "KString", "", "", FbxProp.Str(scene.TextureNames[slot.ShadowTexIndex] + ".png")));
                if (slot.ValueTexIndex >= 0 && slot.ValueTexIndex < scene.TextureNames.Count)
                    matP70.Children.Add(FbxP70("SekaiValueTex", "KString", "", "", FbxProp.Str(scene.TextureNames[slot.ValueTexIndex] + ".png")));
                if (slot.FaceShadowTexIndex >= 0 && slot.FaceShadowTexIndex < scene.TextureNames.Count)
                    matP70.Children.Add(FbxP70("SekaiFaceShadowTex", "KString", "", "", FbxProp.Str(scene.TextureNames[slot.FaceShadowTexIndex] + ".png")));
                if (slot.EyelashMaskTexIndex >= 0 && slot.EyelashMaskTexIndex < scene.TextureNames.Count)
                    matP70.Children.Add(FbxP70("SekaiEyelashMaskTex", "KString", "", "", FbxProp.Str(scene.TextureNames[slot.EyelashMaskTexIndex] + ".png")));
                matP70.Children.Add(FbxP70("SekaiUseFaceSDF", "bool", "", "", FbxProp.I32(slot.UseFaceSdf ? 1 : 0)));
                matP70.Children.Add(FbxP70("SekaiIsEye", "bool", "", "", FbxProp.I32(slot.IsEye ? 1 : 0)));
                matP70.Children.Add(FbxP70("SekaiIsEyeHighlight", "bool", "", "", FbxProp.I32(slot.IsEyeHighlight ? 1 : 0)));
                matP70.Children.Add(FbxP70("SekaiAlphaMode", "KString", "", "", FbxProp.Str(slot.AlphaMode)));
                matP70.Children.Add(FbxP70("SekaiAlphaCutoff", "Number", "", "", FbxProp.F64(slot.AlphaCutoff)));
                matP70.Children.Add(FbxP70("SekaiShadowOff", "bool", "", "", FbxProp.I32(shadowOff ? 1 : 0)));
                matP70.Children.Add(FbxP70("SekaiDefaultSkinColor", "Color", "", "", FbxProp.F64(slot.DefaultSkinColor.r), FbxProp.F64(slot.DefaultSkinColor.g), FbxProp.F64(slot.DefaultSkinColor.b)));
                matP70.Children.Add(FbxP70("SekaiShadow1SkinColor", "Color", "", "", FbxProp.F64(slot.Shadow1SkinColor.r), FbxProp.F64(slot.Shadow1SkinColor.g), FbxProp.F64(slot.Shadow1SkinColor.b)));
                matP70.Children.Add(FbxP70("SekaiShadow2SkinColor", "Color", "", "", FbxProp.F64(slot.Shadow2SkinColor.r), FbxProp.F64(slot.Shadow2SkinColor.g), FbxProp.F64(slot.Shadow2SkinColor.b)));
                matNode.Children.Add(matP70);
                objects.Add(matNode);

                if (slot.TextureIndex >= 0 && slot.TextureIndex < texIds.Length)
                {
                    ConnectOP(texIds[slot.TextureIndex], matId, "DiffuseColor");
                    if (shadowOff)
                    {
                        ConnectOP(texIds[slot.TextureIndex], matId, "EmissiveColor");
                    }
                    if (slot.IsEyeHighlight)
                    {
                        ConnectOP(texIds[slot.TextureIndex], matId, "TransparencyFactor");
                    }
                }
                if (slot.ShadowTexIndex >= 0 && slot.ShadowTexIndex < texIds.Length)
                {
                    ConnectOP(texIds[slot.ShadowTexIndex], matId, "SekaiShadowTex");
                }
                if (slot.ValueTexIndex >= 0 && slot.ValueTexIndex < texIds.Length)
                {
                    ConnectOP(texIds[slot.ValueTexIndex], matId, "SekaiValueTex");
                }
                if (slot.FaceShadowTexIndex >= 0 && slot.FaceShadowTexIndex < texIds.Length)
                {
                    ConnectOP(texIds[slot.FaceShadowTexIndex], matId, "SekaiFaceShadowTex");
                }
                if (slot.EyelashMaskTexIndex >= 0 && slot.EyelashMaskTexIndex < texIds.Length)
                {
                    ConnectOP(texIds[slot.EyelashMaskTexIndex], matId, "SekaiEyelashMaskTex");
                }
                return matId;
            }

            foreach (ExtractedMesh em in scene.Meshes)
            {
                long geomId = AllocId();
                long modelId = AllocId();

                int vCount = em.Vertices.Length;
                int totalIdxCount = em.TotalTriangleIndices;
                int meshTriCount = totalIdxCount / 3;
                totalVertices += vCount;
                totalTriangles += meshTriCount;

                bool isSkinned = em.BoneWeights != null && em.BoneNodeIndices != null && em.BoneNodeIndices.Length > 0;
                Matrix4x4 alignM = Matrix4x4.identity;
                bool hasAlign = isSkinned && meshAlignMap.TryGetValue(em, out alignM);
                Matrix4x4 alignNrmM = hasAlign ? InvertMatrixSafe(alignM).transpose : Matrix4x4.identity;
                bool hasUv1 = em.Uv1 != null && em.Uv1.Length == vCount;

                double[] verts = new double[vCount * 3];
                double[] norms = new double[vCount * 3];
                double[] uvs = new double[vCount * 2];
                double[] uvs1 = hasUv1 ? new double[vCount * 2] : null;
                for (int i = 0; i < vCount; i++)
                {
                    // Convert Unity left-handed (+X, +Y, +Z) to FBX right-handed (-X, +Y, +Z)
                    Vector3 vRh = new Vector3(-em.Vertices[i].x, em.Vertices[i].y, em.Vertices[i].z);
                    Vector3 nRh = new Vector3(-em.Normals[i].x, em.Normals[i].y, em.Normals[i].z);
                    if (hasAlign)
                    {
                        vRh = alignM.MultiplyPoint3x4(vRh);
                        nRh = alignNrmM.MultiplyVector(nRh);
                        if (nRh.sqrMagnitude > 1e-12f) nRh.Normalize();
                    }
                    verts[i * 3] = vRh.x;
                    verts[i * 3 + 1] = vRh.y;
                    verts[i * 3 + 2] = vRh.z;

                    norms[i * 3] = nRh.x;
                    norms[i * 3 + 1] = nRh.y;
                    norms[i * 3 + 2] = nRh.z;

                    uvs[i * 2] = em.Uv0[i].x;
                    uvs[i * 2 + 1] = em.Uv0[i].y;
                    if (hasUv1)
                    {
                        uvs1[i * 2] = em.Uv1[i].x;
                        uvs1[i * 2 + 1] = em.Uv1[i].y;
                    }
                }

                // Concatenate all submesh triangles (reversing winding t0, t2, t1 for RH CCW; negating end-of-polygon ~t1)
                int[] uvIndex = new int[totalIdxCount];
                int[] poly = new int[totalIdxCount];
                int[] matIndices = em.Submeshes.Count > 1 ? new int[meshTriCount] : null;
                int cursor = 0;
                int triCursor = 0;
                for (int si = 0; si < em.Submeshes.Count; si++)
                {
                    int[] sTris = em.Submeshes[si].Triangles;
                    for (int i = 0; i + 2 < sTris.Length; i += 3)
                    {
                        int t0 = sTris[i];
                        int t1 = sTris[i + 1];
                        int t2 = sTris[i + 2];
                        uvIndex[cursor] = t0;
                        uvIndex[cursor + 1] = t2;
                        uvIndex[cursor + 2] = t1;
                        poly[cursor] = t0;
                        poly[cursor + 1] = t2;
                        poly[cursor + 2] = ~t1;
                        cursor += 3;
                        if (matIndices != null)
                        {
                            matIndices[triCursor] = si;
                        }
                        triCursor++;
                    }
                }

                var geom = new FbxWriterNode("Geometry", FbxProp.I64(geomId), FbxProp.Str(em.Name + "\u0000\u0001Geometry"), FbxProp.Str("Mesh"));
                geom.Children.Add(new FbxWriterNode("GeometryVersion", FbxProp.I32(124)));
                geom.Children.Add(new FbxWriterNode("Vertices", FbxProp.ArrF64(verts)));
                geom.Children.Add(new FbxWriterNode("PolygonVertexIndex", FbxProp.ArrI32(poly)));

                var layerNrm = new FbxWriterNode("LayerElementNormal", FbxProp.I32(0));
                layerNrm.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                layerNrm.Children.Add(new FbxWriterNode("Name", FbxProp.Str("")));
                layerNrm.Children.Add(new FbxWriterNode("MappingInformationType", FbxProp.Str("ByVertice")));
                layerNrm.Children.Add(new FbxWriterNode("ReferenceInformationType", FbxProp.Str("Direct")));
                layerNrm.Children.Add(new FbxWriterNode("Normals", FbxProp.ArrF64(norms)));
                geom.Children.Add(layerNrm);

                var layerUv = new FbxWriterNode("LayerElementUV", FbxProp.I32(0));
                layerUv.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                layerUv.Children.Add(new FbxWriterNode("Name", FbxProp.Str("UVMap")));
                layerUv.Children.Add(new FbxWriterNode("MappingInformationType", FbxProp.Str("ByPolygonVertex")));
                layerUv.Children.Add(new FbxWriterNode("ReferenceInformationType", FbxProp.Str("IndexToDirect")));
                layerUv.Children.Add(new FbxWriterNode("UV", FbxProp.ArrF64(uvs)));
                layerUv.Children.Add(new FbxWriterNode("UVIndex", FbxProp.ArrI32(uvIndex)));
                geom.Children.Add(layerUv);

                if (hasUv1)
                {
                    var layerUv1 = new FbxWriterNode("LayerElementUV", FbxProp.I32(1));
                    layerUv1.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                    layerUv1.Children.Add(new FbxWriterNode("Name", FbxProp.Str("UVMap_SDF")));
                    layerUv1.Children.Add(new FbxWriterNode("MappingInformationType", FbxProp.Str("ByPolygonVertex")));
                    layerUv1.Children.Add(new FbxWriterNode("ReferenceInformationType", FbxProp.Str("IndexToDirect")));
                    layerUv1.Children.Add(new FbxWriterNode("UV", FbxProp.ArrF64(uvs1)));
                    layerUv1.Children.Add(new FbxWriterNode("UVIndex", FbxProp.ArrI32(uvIndex)));
                    geom.Children.Add(layerUv1);
                }

                var layerMat = new FbxWriterNode("LayerElementMaterial", FbxProp.I32(0));
                layerMat.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                layerMat.Children.Add(new FbxWriterNode("Name", FbxProp.Str("")));
                if (matIndices != null)
                {
                    layerMat.Children.Add(new FbxWriterNode("MappingInformationType", FbxProp.Str("ByPolygon")));
                    layerMat.Children.Add(new FbxWriterNode("ReferenceInformationType", FbxProp.Str("IndexToDirect")));
                    layerMat.Children.Add(new FbxWriterNode("Materials", FbxProp.ArrI32(matIndices)));
                }
                else
                {
                    layerMat.Children.Add(new FbxWriterNode("MappingInformationType", FbxProp.Str("AllSame")));
                    layerMat.Children.Add(new FbxWriterNode("ReferenceInformationType", FbxProp.Str("IndexToDirect")));
                    layerMat.Children.Add(new FbxWriterNode("Materials", FbxProp.ArrI32(new[] { 0 })));
                }
                geom.Children.Add(layerMat);

                var layerToc = new FbxWriterNode("Layer", FbxProp.I32(0));
                layerToc.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
                foreach (string leType in new[] { "LayerElementNormal", "LayerElementUV", "LayerElementMaterial" })
                {
                    var le = new FbxWriterNode("LayerElement");
                    le.Children.Add(new FbxWriterNode("Type", FbxProp.Str(leType)));
                    le.Children.Add(new FbxWriterNode("TypedIndex", FbxProp.I32(0)));
                    layerToc.Children.Add(le);
                }
                geom.Children.Add(layerToc);

                if (hasUv1)
                {
                    var layerToc1 = new FbxWriterNode("Layer", FbxProp.I32(1));
                    layerToc1.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
                    var le1 = new FbxWriterNode("LayerElement");
                    le1.Children.Add(new FbxWriterNode("Type", FbxProp.Str("LayerElementUV")));
                    le1.Children.Add(new FbxWriterNode("TypedIndex", FbxProp.I32(1)));
                    layerToc1.Children.Add(le1);
                    geom.Children.Add(layerToc1);
                }
                objects.Add(geom);

                var matIds = new long[em.Submeshes.Count];
                for (int si = 0; si < em.Submeshes.Count; si++)
                {
                    matIds[si] = EmitFbxMaterial(em.Submeshes[si].Material);
                }

                string meshModelName = em.Name;
                if (!usedModelNames.Add(meshModelName))
                {
                    int suffix = 1;
                    while (!usedModelNames.Add($"{em.Name}_mesh{suffix}"))
                    {
                        suffix++;
                    }
                    meshModelName = $"{em.Name}_mesh{suffix}";
                }
                var mNode = new FbxWriterNode("Model", FbxProp.I64(modelId), FbxProp.Str(meshModelName + "\u0000\u0001Model"), FbxProp.Str("Mesh"));
                mNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(232)));
                var mP70 = new FbxWriterNode("Properties70");
                mP70.Children.Add(FbxP70("Lcl Translation", "Lcl Translation", "", "A", FbxProp.F64(0.0), FbxProp.F64(0.0), FbxProp.F64(0.0)));
                mP70.Children.Add(FbxP70("Lcl Rotation", "Lcl Rotation", "", "A", FbxProp.F64(0.0), FbxProp.F64(0.0), FbxProp.F64(0.0)));
                mP70.Children.Add(FbxP70("Lcl Scaling", "Lcl Scaling", "", "A", FbxProp.F64(1.0), FbxProp.F64(1.0), FbxProp.F64(1.0)));
                mP70.Children.Add(FbxP70("DefaultAttributeIndex", "int", "Integer", "", FbxProp.I32(0)));
                mP70.Children.Add(FbxP70("InheritType", "enum", "", "", FbxProp.I32(1)));
                mNode.Children.Add(mP70);
                mNode.Children.Add(new FbxWriterNode("MultiLayer", FbxProp.I32(0)));
                mNode.Children.Add(new FbxWriterNode("MultiTake", FbxProp.I32(0)));
                mNode.Children.Add(new FbxWriterNode("Shading", FbxProp.Bool(true)));
                mNode.Children.Add(new FbxWriterNode("Culling", FbxProp.Str("CullingOff")));
                objects.Add(mNode);

                long parentMeshId = (!isSkinned && em.OwnerNodeIndex >= 0 && em.OwnerNodeIndex < nodeIds.Length)
                    ? nodeIds[em.OwnerNodeIndex]
                    : 0L;
                ConnectOO(modelId, parentMeshId);
                ConnectOO(geomId, modelId);
                for (int si = 0; si < matIds.Length; si++)
                {
                    ConnectOO(matIds[si], modelId);
                }

                // BlendShape deformer -> BlendShapeChannel sub-deformers -> sparse Shape geometries
                if (em.BlendShapes != null && em.BlendShapes.Count > 0)
                {
                    long bsId = AllocId();
                    var bsNode = new FbxWriterNode("Deformer", FbxProp.I64(bsId), FbxProp.Str(em.Name + "_BlendShape\u0000\u0001Deformer"), FbxProp.Str("BlendShape"));
                    bsNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
                    objects.Add(bsNode);
                    ConnectOO(bsId, geomId);

                    for (int s = 0; s < em.BlendShapes.Count; s++)
                    {
                        RawBlendShape bs = em.BlendShapes[s];
                        totalBlendShapes++;
                        long chanId = AllocId();
                        long shapeGeomId = AllocId();
                        double fullW = bs.FullWeight > 0f ? bs.FullWeight : 100.0;

                        var chanNode = new FbxWriterNode("Deformer", FbxProp.I64(chanId), FbxProp.Str(bs.Name + "\u0000\u0001SubDeformer"), FbxProp.Str("BlendShapeChannel"));
                        chanNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
                        chanNode.Children.Add(new FbxWriterNode("DeformPercent", FbxProp.F64(0.0)));
                        chanNode.Children.Add(new FbxWriterNode("FullWeights", FbxProp.ArrF64(new[] { fullW })));
                        var chanP70 = new FbxWriterNode("Properties70");
                        chanP70.Children.Add(FbxP70("DeformPercent", "Number", "", "A", FbxProp.F64(0.0)));
                        chanNode.Children.Add(chanP70);

                        int sparseCount = bs.Indices != null ? bs.Indices.Length : 0;
                        int[] sparseIdx = sparseCount > 0 ? bs.Indices : Array.Empty<int>();
                        double[] shapeVerts = new double[sparseCount * 3];
                        double[] shapeNorms = new double[sparseCount * 3];
                        for (int k = 0; k < sparseCount; k++)
                        {
                            Vector3 dpRh = new Vector3(-bs.DeltaPos[k].x, bs.DeltaPos[k].y, bs.DeltaPos[k].z);
                            Vector3 dnRh = new Vector3(-bs.DeltaNormals[k].x, bs.DeltaNormals[k].y, bs.DeltaNormals[k].z);
                            if (hasAlign)
                            {
                                // Deltas transform by linear 3x3 ONLY (no translation!)
                                dpRh = alignM.MultiplyVector(dpRh);
                                dnRh = alignNrmM.MultiplyVector(dnRh);
                            }
                            shapeVerts[k * 3] = dpRh.x;
                            shapeVerts[k * 3 + 1] = dpRh.y;
                            shapeVerts[k * 3 + 2] = dpRh.z;
                            shapeNorms[k * 3] = dnRh.x;
                            shapeNorms[k * 3 + 1] = dnRh.y;
                            shapeNorms[k * 3 + 2] = dnRh.z;
                        }

                        var shapeGeom = new FbxWriterNode("Geometry", FbxProp.I64(shapeGeomId), FbxProp.Str(bs.Name + "\u0000\u0001Geometry"), FbxProp.Str("Shape"));
                        shapeGeom.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
                        shapeGeom.Children.Add(new FbxWriterNode("Indexes", FbxProp.ArrI32(sparseIdx)));
                        shapeGeom.Children.Add(new FbxWriterNode("Vertices", FbxProp.ArrF64(shapeVerts)));
                        shapeGeom.Children.Add(new FbxWriterNode("Normals", FbxProp.ArrF64(shapeNorms)));

                        objects.Add(chanNode);
                        objects.Add(shapeGeom);
                        ConnectOO(chanId, bsId);
                        ConnectOO(shapeGeomId, chanId);
                    }
                }

                if (isSkinned)
                {
                    skinCount++;
                    bindPoseNodes[modelId] = Matrix4x4.identity;
                    long skinId = AllocId();
                    var skinNode = new FbxWriterNode("Deformer", FbxProp.I64(skinId), FbxProp.Str(em.Name + "_Skin\u0000\u0001Deformer"), FbxProp.Str("Skin"));
                    skinNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(101)));
                    skinNode.Children.Add(new FbxWriterNode("Link_DeformAcuracy", FbxProp.F64(50.0)));
                    objects.Add(skinNode);
                    ConnectOO(skinId, geomId);

                    int bCount = em.BoneNodeIndices.Length;
                    Matrix4x4[] linkArr = meshClusterLinkMap[em];
                    Matrix4x4[] xformArr = meshClusterTransformMap[em];
                    var boneWeightsByVert = new Dictionary<int, double>[bCount];
                    for (int i = 0; i < vCount; i++)
                    {
                        BoneWeight bw = em.BoneWeights[i];
                        float wSum = bw.weight0 + bw.weight1 + bw.weight2 + bw.weight3;
                        float invSum = wSum > 1e-6f ? 1f / wSum : 0f;
                        AddInfluence(bw.boneIndex0, wSum > 1e-6f ? bw.weight0 * invSum : 1f, i);
                        AddInfluence(bw.boneIndex1, bw.weight1 * invSum, i);
                        AddInfluence(bw.boneIndex2, bw.weight2 * invSum, i);
                        AddInfluence(bw.boneIndex3, bw.weight3 * invSum, i);
                    }

                    void AddInfluence(int bSlot, float w, int vIdx)
                    {
                        if (w <= 1e-6f || (uint)bSlot >= (uint)bCount) return;
                        Dictionary<int, double> map = boneWeightsByVert[bSlot];
                        if (map == null)
                        {
                            map = new Dictionary<int, double>();
                            boneWeightsByVert[bSlot] = map;
                        }
                        map[vIdx] = map.TryGetValue(vIdx, out double prev) ? prev + w : w;
                    }

                    for (int bSlot = 0; bSlot < bCount; bSlot++)
                    {
                        Dictionary<int, double> map = boneWeightsByVert[bSlot];
                        if (map == null || map.Count == 0) continue;
                        long clusterId = AllocId();
                        Matrix4x4 linkMat = linkArr[bSlot];
                        Matrix4x4 xformMat = xformArr[bSlot];

                        var vIdxArr = new int[map.Count];
                        var vWArr = new double[map.Count];
                        int k = 0;
                        foreach (KeyValuePair<int, double> kv in map)
                        {
                            vIdxArr[k] = kv.Key;
                            vWArr[k] = kv.Value;
                            k++;
                        }

                        var cluster = new FbxWriterNode("Deformer", FbxProp.I64(clusterId), FbxProp.Str($"Cluster_{bSlot}\u0000\u0001SubDeformer"), FbxProp.Str("Cluster"));
                        cluster.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
                        cluster.Children.Add(new FbxWriterNode("UserData", FbxProp.Str(""), FbxProp.Str("")));
                        cluster.Children.Add(new FbxWriterNode("Indexes", FbxProp.ArrI32(vIdxArr)));
                        cluster.Children.Add(new FbxWriterNode("Weights", FbxProp.ArrF64(vWArr)));
                        cluster.Children.Add(new FbxWriterNode("Transform", FbxProp.ArrF64(MatrixToFbxColMajor(xformMat))));
                        cluster.Children.Add(new FbxWriterNode("TransformLink", FbxProp.ArrF64(MatrixToFbxColMajor(linkMat))));
                        cluster.Children.Add(new FbxWriterNode("Mode", FbxProp.Str("TotalOne")));
                        objects.Add(cluster);
                        ConnectOO(clusterId, skinId);

                        int boneNodeIdx = em.BoneNodeIndices[bSlot];
                        if (boneNodeIdx >= 0 && boneNodeIdx < nodeIds.Length)
                        {
                            long boneFbxId = nodeIds[boneNodeIdx];
                            ConnectOO(boneFbxId, clusterId);
                            if (!bindPoseNodes.ContainsKey(boneFbxId))
                            {
                                bindPoseNodes[boneFbxId] = finalWorldRh[boneNodeIdx];
                            }
                        }
                    }
                }
            }

            if (bindPoseNodes.Count > 0)
            {
                for (int i = 0; i < nodeIds.Length; i++)
                {
                    if (!bindPoseNodes.ContainsKey(nodeIds[i]))
                    {
                        bindPoseNodes[nodeIds[i]] = finalWorldRh[i];
                    }
                }
                long poseId = AllocId();
                var poseNode = new FbxWriterNode("Pose", FbxProp.I64(poseId), FbxProp.Str("BindPose\u0000\u0001Pose"), FbxProp.Str("BindPose"));
                poseNode.Children.Add(new FbxWriterNode("Type", FbxProp.Str("BindPose")));
                poseNode.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
                poseNode.Children.Add(new FbxWriterNode("NbPoseNodes", FbxProp.I32(bindPoseNodes.Count)));
                foreach (KeyValuePair<long, Matrix4x4> kv in bindPoseNodes)
                {
                    var pn = new FbxWriterNode("PoseNode");
                    pn.Children.Add(new FbxWriterNode("Node", FbxProp.I64(kv.Key)));
                    pn.Children.Add(new FbxWriterNode("Matrix", FbxProp.ArrF64(MatrixToFbxColMajor(kv.Value))));
                    poseNode.Children.Add(pn);
                }
                objects.Add(poseNode);
            }

            bool hasAnim = false;
            long animStopTicks = 0L;
            string animStackName = string.Empty;
            if (hasClip)
            {
                hasAnim = AppendPreSampledFbxAnimation(
                    clip.name,
                    animSamples,
                    clipStopTicks,
                    sampledTimes,
                    sampledPos,
                    sampledEuler,
                    nodePosMoved,
                    nodeRotMoved,
                    nodeIds,
                    AllocId,
                    objects,
                    connections);
                if (hasAnim)
                {
                    animStopTicks = clipStopTicks;
                    animStackName = clip.name;
                }
            }

            string fileNameOnly = Path.GetFileName(outPath);
            long timeSpanStop = animStopTicks > 0L ? animStopTicks : FbxTicksPerSecond;

            var headerExt = new FbxWriterNode("FBXHeaderExtension");
            headerExt.Children.Add(new FbxWriterNode("FBXHeaderVersion", FbxProp.I32(1003)));
            headerExt.Children.Add(new FbxWriterNode("FBXVersion", FbxProp.I32(7400)));
            headerExt.Children.Add(new FbxWriterNode("EncryptionType", FbxProp.I32(0)));
            var cts = new FbxWriterNode("CreationTimeStamp");
            cts.Children.Add(new FbxWriterNode("Version", FbxProp.I32(1000)));
            cts.Children.Add(new FbxWriterNode("Year", FbxProp.I32(1970)));
            cts.Children.Add(new FbxWriterNode("Month", FbxProp.I32(1)));
            cts.Children.Add(new FbxWriterNode("Day", FbxProp.I32(1)));
            cts.Children.Add(new FbxWriterNode("Hour", FbxProp.I32(10)));
            cts.Children.Add(new FbxWriterNode("Minute", FbxProp.I32(0)));
            cts.Children.Add(new FbxWriterNode("Second", FbxProp.I32(0)));
            cts.Children.Add(new FbxWriterNode("Millisecond", FbxProp.I32(0)));
            headerExt.Children.Add(cts);
            headerExt.Children.Add(new FbxWriterNode("Creator", FbxProp.Str("ProSekRuntimeExporter/2.0")));

            var sceneInfo = new FbxWriterNode("SceneInfo", FbxProp.Str("GlobalInfo\u0000\u0001SceneInfo"), FbxProp.Str("UserData"));
            sceneInfo.Children.Add(new FbxWriterNode("Type", FbxProp.Str("UserData")));
            sceneInfo.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
            var meta = new FbxWriterNode("MetaData");
            meta.Children.Add(new FbxWriterNode("Version", FbxProp.I32(100)));
            meta.Children.Add(new FbxWriterNode("Title", FbxProp.Str(scene.Name)));
            meta.Children.Add(new FbxWriterNode("Subject", FbxProp.Str("")));
            meta.Children.Add(new FbxWriterNode("Author", FbxProp.Str("")));
            meta.Children.Add(new FbxWriterNode("Keywords", FbxProp.Str("")));
            meta.Children.Add(new FbxWriterNode("Revision", FbxProp.Str("")));
            meta.Children.Add(new FbxWriterNode("Comment", FbxProp.Str("")));
            sceneInfo.Children.Add(meta);
            var siP70 = new FbxWriterNode("Properties70");
            siP70.Children.Add(FbxP70("DocumentUrl", "KString", "Url", "", FbxProp.Str("/" + fileNameOnly)));
            siP70.Children.Add(FbxP70("SrcDocumentUrl", "KString", "Url", "", FbxProp.Str("/" + fileNameOnly)));
            siP70.Children.Add(FbxP70("Original", "Compound", "", ""));
            siP70.Children.Add(FbxP70("Original|ApplicationVendor", "KString", "", "", FbxProp.Str("ProSek")));
            siP70.Children.Add(FbxP70("Original|ApplicationName", "KString", "", "", FbxProp.Str("ProSekRuntimeExporter")));
            siP70.Children.Add(FbxP70("Original|ApplicationVersion", "KString", "", "", FbxProp.Str("2.0")));
            siP70.Children.Add(FbxP70("LastSaved", "Compound", "", ""));
            siP70.Children.Add(FbxP70("LastSaved|ApplicationVendor", "KString", "", "", FbxProp.Str("ProSek")));
            siP70.Children.Add(FbxP70("LastSaved|ApplicationName", "KString", "", "", FbxProp.Str("ProSekRuntimeExporter")));
            siP70.Children.Add(FbxP70("LastSaved|ApplicationVersion", "KString", "", "", FbxProp.Str("2.0")));
            sceneInfo.Children.Add(siP70);
            headerExt.Children.Add(sceneInfo);

            var fileIdNode = new FbxWriterNode("FileId", FbxProp.Raw(FbxFileId));
            var creationTimeNode = new FbxWriterNode("CreationTime", FbxProp.Str(FbxCreationTime));
            var creatorNode = new FbxWriterNode("Creator", FbxProp.Str("ProSekRuntimeExporter/2.0"));

            var globalSettings = new FbxWriterNode("GlobalSettings");
            globalSettings.Children.Add(new FbxWriterNode("Version", FbxProp.I32(1000)));
            var gsP70 = new FbxWriterNode("Properties70");
            gsP70.Children.Add(FbxP70("UpAxis", "int", "Integer", "", FbxProp.I32(1)));
            gsP70.Children.Add(FbxP70("UpAxisSign", "int", "Integer", "", FbxProp.I32(1)));
            gsP70.Children.Add(FbxP70("FrontAxis", "int", "Integer", "", FbxProp.I32(2)));
            gsP70.Children.Add(FbxP70("FrontAxisSign", "int", "Integer", "", FbxProp.I32(1)));
            gsP70.Children.Add(FbxP70("CoordAxis", "int", "Integer", "", FbxProp.I32(0)));
            gsP70.Children.Add(FbxP70("CoordAxisSign", "int", "Integer", "", FbxProp.I32(1)));
            gsP70.Children.Add(FbxP70("OriginalUpAxis", "int", "Integer", "", FbxProp.I32(1)));
            gsP70.Children.Add(FbxP70("OriginalUpAxisSign", "int", "Integer", "", FbxProp.I32(1)));
            gsP70.Children.Add(FbxP70("UnitScaleFactor", "double", "Number", "", FbxProp.F64(100.0)));
            gsP70.Children.Add(FbxP70("OriginalUnitScaleFactor", "double", "Number", "", FbxProp.F64(100.0)));
            gsP70.Children.Add(FbxP70("AmbientColor", "ColorRGB", "Color", "", FbxProp.F64(0.0), FbxProp.F64(0.0), FbxProp.F64(0.0)));
            gsP70.Children.Add(FbxP70("DefaultCamera", "KString", "", "", FbxProp.Str("Producer Perspective")));
            gsP70.Children.Add(FbxP70("TimeMode", "enum", "", "", FbxProp.I32(6)));
            gsP70.Children.Add(FbxP70("TimeSpanStart", "KTime", "Time", "", FbxProp.I64(0)));
            gsP70.Children.Add(FbxP70("TimeSpanStop", "KTime", "Time", "", FbxProp.I64(timeSpanStop)));
            gsP70.Children.Add(FbxP70("CustomFrameRate", "double", "Number", "", FbxProp.F64(30.0)));
            globalSettings.Children.Add(gsP70);

            var documents = new FbxWriterNode("Documents");
            documents.Children.Add(new FbxWriterNode("Count", FbxProp.I32(1)));
            var doc = new FbxWriterNode("Document", FbxProp.I64(1000000000L), FbxProp.Str(scene.Name), FbxProp.Str("Scene"));
            var docP70 = new FbxWriterNode("Properties70");
            docP70.Children.Add(FbxP70("SourceObject", "object", "", ""));
            docP70.Children.Add(FbxP70("ActiveAnimStackName", "KString", "", "", FbxProp.Str(animStackName)));
            doc.Children.Add(docP70);
            doc.Children.Add(new FbxWriterNode("RootNode", FbxProp.I64(0)));
            documents.Children.Add(doc);

            var references = new FbxWriterNode("References");
            var definitions = BuildFbxDefinitionsNode(objects);
            var objRoot = new FbxWriterNode("Objects");
            objRoot.Children.AddRange(objects);
            var connRoot = new FbxWriterNode("Connections");
            connRoot.Children.AddRange(connections);

            var takes = new FbxWriterNode("Takes");
            takes.Children.Add(new FbxWriterNode("Current", FbxProp.Str(animStackName)));
            if (hasAnim)
            {
                var take = new FbxWriterNode("Take", FbxProp.Str(animStackName));
                take.Children.Add(new FbxWriterNode("FileName", FbxProp.Str(animStackName + ".tak")));
                take.Children.Add(new FbxWriterNode("LocalTime", FbxProp.I64(0), FbxProp.I64(animStopTicks)));
                take.Children.Add(new FbxWriterNode("ReferenceTime", FbxProp.I64(0), FbxProp.I64(animStopTicks)));
                takes.Children.Add(take);
            }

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

                foreach (FbxWriterNode top in new[]
                {
                    headerExt,
                    fileIdNode,
                    creationTimeNode,
                    creatorNode,
                    globalSettings,
                    documents,
                    references,
                    definitions,
                    objRoot,
                    connRoot,
                    takes,
                })
                {
                    byte[] block = top.Serialize((int)ms.Position);
                    ms.Write(block, 0, block.Length);
                }
                ms.Write(new byte[13], 0, 13);
                WriteFbxFooter(ms, 7400u);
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
                BlendShapeCount = totalBlendShapes,
                LightmapCount = scene.LightmapCount,
                HasAnimation = hasAnim,
                ShadowOff = shadowOff,
            };
            return outPath;
        }

        private static bool AppendPreSampledFbxAnimation(
            string clipName,
            int samples,
            long stopTicks,
            long[] kTimes,
            Vector3[,] posSamples,
            Vector3[,] eulerSamples,
            bool[] nodePosMoved,
            bool[] nodeRotMoved,
            long[] nodeIds,
            Func<long> allocId,
            List<FbxWriterNode> objects,
            List<FbxWriterNode> connections)
        {
            if (samples < 2 || kTimes == null || posSamples == null || eulerSamples == null)
            {
                return false;
            }

            int nodeCount = nodeIds.Length;
            int[] keyAttrFlags = { (1 << 2) | (1 << 8) | (1 << 13) | (1 << 14) };
            float[] keyAttrData = { 0f, 0f, 0f, 0f };
            int[] keyAttrRefCount = { samples };

            long stackId = allocId();
            long layerId = allocId();
            var stack = new FbxWriterNode("AnimationStack", FbxProp.I64(stackId), FbxProp.Str(clipName + "\u0000\u0001AnimStack"), FbxProp.Str(""));
            var p70 = new FbxWriterNode("Properties70");
            p70.Children.Add(FbxP70("LocalStart", "KTime", "Time", "", FbxProp.I64(0)));
            p70.Children.Add(FbxP70("LocalStop", "KTime", "Time", "", FbxProp.I64(stopTicks)));
            p70.Children.Add(FbxP70("ReferenceStart", "KTime", "Time", "", FbxProp.I64(0)));
            p70.Children.Add(FbxP70("ReferenceStop", "KTime", "Time", "", FbxProp.I64(stopTicks)));
            stack.Children.Add(p70);
            var layer = new FbxWriterNode("AnimationLayer", FbxProp.I64(layerId), FbxProp.Str(clipName + "_Layer\u0000\u0001AnimLayer"), FbxProp.Str(""));

            string[] axisLabels = { "d|X", "d|Y", "d|Z" };
            var animObjects = new List<FbxWriterNode>();
            var animConns = new List<FbxWriterNode>();
            int curveCount = 0;
            for (int n = 1; n < nodeCount; n++)
            {
                if (nodePosMoved[n])
                {
                    int idx = n;
                    AddVec3CurveNode(nodeIds[idx], "T", "Lcl Translation", k => posSamples[idx, k]);
                    curveCount++;
                }
                if (nodeRotMoved[n])
                {
                    int idx = n;
                    AddVec3CurveNode(nodeIds[idx], "R", "Lcl Rotation", k => eulerSamples[idx, k]);
                    curveCount++;
                }
            }

            if (curveCount == 0)
            {
                return false;
            }

            objects.Add(stack);
            objects.Add(layer);
            connections.Add(new FbxWriterNode("C", FbxProp.Str("OO"), FbxProp.I64(layerId), FbxProp.I64(stackId)));
            objects.AddRange(animObjects);
            connections.AddRange(animConns);

            void AddVec3CurveNode(long boneId, string shortTag, string propName, Func<int, Vector3> eval)
            {
                long cnId = allocId();
                Vector3 init = eval(0);
                var cn = new FbxWriterNode("AnimationCurveNode", FbxProp.I64(cnId), FbxProp.Str(shortTag + "\u0000\u0001AnimCurveNode"), FbxProp.Str(""));
                var cnP70 = new FbxWriterNode("Properties70");
                cnP70.Children.Add(FbxP70("d|X", "Number", "", "A", FbxProp.F64(init.x)));
                cnP70.Children.Add(FbxP70("d|Y", "Number", "", "A", FbxProp.F64(init.y)));
                cnP70.Children.Add(FbxP70("d|Z", "Number", "", "A", FbxProp.F64(init.z)));
                cn.Children.Add(cnP70);
                animObjects.Add(cn);
                animConns.Add(new FbxWriterNode("C", FbxProp.Str("OO"), FbxProp.I64(cnId), FbxProp.I64(layerId)));
                animConns.Add(new FbxWriterNode("C", FbxProp.Str("OP"), FbxProp.I64(cnId), FbxProp.I64(boneId), FbxProp.Str(propName)));

                for (int axis = 0; axis < 3; axis++)
                {
                    long cId = allocId();
                    float[] vals = new float[samples];
                    for (int k = 0; k < samples; k++)
                    {
                        Vector3 v = eval(k);
                        vals[k] = axis == 0 ? v.x : (axis == 1 ? v.y : v.z);
                    }
                    var curve = new FbxWriterNode("AnimationCurve", FbxProp.I64(cId), FbxProp.Str("\u0000\u0001AnimCurve"), FbxProp.Str(""));
                    curve.Children.Add(new FbxWriterNode("Default", FbxProp.F64(vals[0])));
                    curve.Children.Add(new FbxWriterNode("KeyVer", FbxProp.I32(4008)));
                    curve.Children.Add(new FbxWriterNode("KeyTime", FbxProp.ArrI64(kTimes)));
                    curve.Children.Add(new FbxWriterNode("KeyValueFloat", FbxProp.ArrF32(vals)));
                    curve.Children.Add(new FbxWriterNode("KeyAttrFlags", FbxProp.ArrI32(keyAttrFlags)));
                    curve.Children.Add(new FbxWriterNode("KeyAttrDataFloat", FbxProp.ArrF32(keyAttrData)));
                    curve.Children.Add(new FbxWriterNode("KeyAttrRefCount", FbxProp.ArrI32(keyAttrRefCount)));
                    animObjects.Add(curve);
                    animConns.Add(new FbxWriterNode("C", FbxProp.Str("OP"), FbxProp.I64(cId), FbxProp.I64(cnId), FbxProp.Str(axisLabels[axis])));
                }
            }

            return true;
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
            public static byte[] Bool(bool v) { return new byte[] { (byte)'C', (byte)(v ? 1 : 0) }; }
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
                bool needsSentinel = Children.Count > 0 || Props.Count == 0
                    || Name == "AnimationStack" || Name == "AnimationLayer";
                if (needsSentinel)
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
