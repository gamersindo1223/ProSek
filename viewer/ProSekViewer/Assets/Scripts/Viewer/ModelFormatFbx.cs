using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace ProSek.Viewer
{
    // FBX 7.x binary, static preview only. Skip media, scripts, takes and deformers by
    // absolute end offset. Never resolve external references or invoke an SDK/process.
    internal sealed class ModelFormatFbx
    {
        readonly BinaryReader r;
        readonly bool wide;
        int nodesLeft = 150000;
        int bytesLeft = 128 << 20;
        long expandedLeft = 3000000;

        sealed class Node
        {
            internal string Name;
            internal object[] Values;
            internal readonly List<Node> Children = new();
            internal Node Child(string key) => Children.Find(c => c.Name == key);
            internal object Data(string key) => Child(key)?.Values[0];
            internal object[] Property(string key) => Child("Properties70")?.Children.Find(p =>
                p.Name == "P" && p.Values.Length >= 5 && (string)p.Values[0] == key)?.Values;
            internal double Number(string key, double fallback) => Convert.ToDouble(Property(key)?[4] ?? fallback);
            internal Vector3 Vector(string key, Vector3 fallback = default)
            {
                object[] p = Property(key);
                return p == null ? fallback : Finite(Convert.ToSingle(p[4]), Convert.ToSingle(p[5]), Convert.ToSingle(p[6]));
            }
            internal string Label => ((string)Values[1]).Split('\0')[0];
        }

        static void Check(bool ok, string error = "Malformed or unsupported binary FBX.")
        {
            if (!ok) throw new InvalidDataException(error);
        }

        static Vector3 Finite(float x, float y, float z)
        {
            Check(float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z));
            return new Vector3(x, y, z);
        }

        ModelFormatFbx(BinaryReader reader)
        {
            r = reader;
            Check(Encoding.ASCII.GetString(r.ReadBytes(23)) == "Kaydara FBX Binary  \0\u001a\0", "Use binary FBX 7.x, not ASCII FBX.");
            int version = r.ReadInt32();
            Check(version >= 7000 && version < 8000, "Expected binary FBX 7.x.");
            wide = version >= 7500;
        }

        public static GameObject Read(BinaryReader reader, string name) => new ModelFormatFbx(reader).Build(name);
        long Size() => wide ? r.ReadInt64() : r.ReadUInt32();

        static readonly HashSet<string> Fields = new()
        {
            "Objects", "Connections", "GlobalSettings", "Geometry", "Model", "Properties70", "P", "C",
            "Vertices", "PolygonVertexIndex", "LayerElementUV", "UV", "UVIndex", "LayerElementNormal",
            "Normals", "NormalsIndex", "MappingInformationType", "ReferenceInformationType"
        };

        void Parse(Node parent, long boundary, int depth)
        {
            Check(depth < 20);
            while (r.BaseStream.Position < boundary)
            {
                long end = Size(), count = Size(), bytes = Size();
                int len = r.ReadByte();
                if (end == 0) { Check(count == 0 && bytes == 0 && len == 0); return; }
                Check(--nodesLeft >= 0 && end <= boundary && end >= r.BaseStream.Position + len && bytes >= 0);
                string key = Encoding.UTF8.GetString(r.ReadBytes(len));
                long firstChild = checked(r.BaseStream.Position + bytes);
                Check(firstChild <= end);
                if (Fields.Contains(key))
                {
                    Check(count >= 0 && count <= 64);
                    var node = new Node { Name = key, Values = new object[count] };
                    for (int i = 0; i < count; i++) node.Values[i] = Value(firstChild);
                    Check(r.BaseStream.Position == firstChild);
                    if (key != "Geometry" || (string)node.Values[2] == "Mesh")
                    {
                        Parse(node, end, depth + 1);
                        parent.Children.Add(node);
                    }
                }
                r.BaseStream.Position = end;
            }
        }

        object Value(long end)
        {
            char kind = (char)r.ReadByte();
            switch (kind)
            {
                case 'C': return r.ReadBoolean();
                case 'Y': return r.ReadInt16();
                case 'I': return r.ReadInt32();
                case 'L': return r.ReadInt64();
                case 'F': return r.ReadSingle();
                case 'D': return r.ReadDouble();
                case 'S':
                    int len = r.ReadInt32();
                    Check(len >= 0 && len <= 65536 && len <= end - r.BaseStream.Position);
                    return Encoding.UTF8.GetString(r.ReadBytes(len));
            }
            Check(kind == 'i' || kind == 'd' || kind == 'f');
            int count = r.ReadInt32(), encoding = r.ReadInt32(), size = r.ReadInt32();
            int bytes = checked(count * (kind == 'd' ? 8 : 4));
            Check(bytes > 0 && bytes <= bytesLeft && size > 0 && size <= end - r.BaseStream.Position);
            bytesLeft -= bytes;
            byte[] data;
            if (encoding == 0) { Check(size == bytes); data = r.ReadBytes(size); }
            else
            {
                Check(encoding == 1 && size > 6);
                byte[] zlib = r.ReadBytes(size);
                Check((zlib[0] & 15) == 8 && (zlib[1] & 32) == 0);
                using var input = new MemoryStream(zlib, 2, size - 6, false);
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                data = new byte[bytes];
                int total = 0;
                while (total < bytes)
                {
                    int n = deflate.Read(data, total, bytes - total);
                    Check(n > 0); total += n;
                }
                Check(deflate.ReadByte() == -1);
            }
            Array array = kind == 'i' ? new int[count] : kind == 'd' ? new double[count] : new float[count];
            Buffer.BlockCopy(data, 0, array, 0, bytes);
            return array;
        }

        GameObject Build(string name)
        {
            var document = new Node();
            Parse(document, r.BaseStream.Length, 0);
            var settings = document.Child("GlobalSettings");
            Check((settings?.Number("UpAxis", 1) ?? 1) == 1 && (settings?.Number("UpAxisSign", 1) ?? 1) == 1,
                "Export FBX with Y up.");
            float scale = (float)(settings?.Number("UnitScaleFactor", 1) ?? 1) * .01f;
            Check(float.IsFinite(scale) && scale > 0);
            var objects = document.Child("Objects");
            Check(objects != null, "No FBX objects.");
            var models = objects.Children.Where(x => x.Name == "Model").ToDictionary(x => (long)x.Values[0]);
            var parents = new Dictionary<long, long>();
            if (document.Child("Connections") is Node connections)
                foreach (var c in connections.Children)
                    if (c.Name == "C" && (string)c.Values[0] == "OO" && models.ContainsKey((long)c.Values[2]))
                        parents[(long)c.Values[1]] = (long)c.Values[2];
            var root = new GameObject(name);
            root.SetActive(false);
            try
            {
                var owner = root.AddComponent<PmxVrmAssets>();
                var shader = Resources.Load<Shader>("ProSekGmdl");
                Check(shader && shader.isSupported, "Missing model shader.");
                var mat = new Material(shader) { name = "FBX preview" };
                owner.Owned.Add(mat);
                int meshes = 0;
                foreach (var geometry in objects.Children.Where(x => x.Name == "Geometry"))
                {
                    Check(++meshes <= 2048);
                    long id = (long)geometry.Values[0];
                    Matrix4x4 matrix = Matrix4x4.identity;
                    int depth = 0;
                    while (parents.TryGetValue(id, out id))
                    {
                        Check(++depth <= 128, "Deep or cyclic FBX hierarchy.");
                        Node model = models[id];
                        Check(model.Number("RotationOrder", 0) == 0, "FBX preview needs XYZ rotations.");
                        Quaternion q = Rotate(model.Vector("PreRotation")) * Rotate(model.Vector("Lcl Rotation")) *
                            Quaternion.Inverse(Rotate(model.Vector("PostRotation")));
                        matrix = Matrix4x4.TRS(model.Vector("Lcl Translation"), q, model.Vector("Lcl Scaling", Vector3.one)) * matrix;
                    }
                    matrix = Matrix4x4.Scale(new Vector3(-scale, scale, scale)) * matrix;
                    Mesh mesh = BuildMesh(geometry, matrix);
                    owner.Owned.Add(mesh);
                    var go = new GameObject(geometry.Label);
                    go.transform.SetParent(root.transform, false);
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                }
                Check(meshes > 0, "No binary FBX meshes found.");
                return root;
            }
            catch { ModelFormatImport.Release(root); throw; }
        }

        static Quaternion Rotate(Vector3 xyz) => Quaternion.AngleAxis(xyz.z, Vector3.forward) *
            Quaternion.AngleAxis(xyz.y, Vector3.up) * Quaternion.AngleAxis(xyz.x, Vector3.right);

        Mesh BuildMesh(Node geometry, Matrix4x4 matrix)
        {
            var points = geometry.Data("Vertices") as Array;
            var corners = geometry.Data("PolygonVertexIndex") as int[];
            Check(points != null && points.Length % 3 == 0 && corners != null && corners.Length >= 3 &&
                (expandedLeft -= corners.Length) >= 0, "Missing or oversized FBX geometry.");
            var uvLayer = geometry.Child("LayerElementUV");
            var normalLayer = geometry.Child("LayerElementNormal");
            var uvData = uvLayer?.Data("UV") as Array;
            var normalData = normalLayer?.Data("Normals") as Array;
            var uv = uvData == null ? null : new Vector2[corners.Length];
            var normals = normalData == null ? null : new Vector3[corners.Length];
            var positions = new Vector3[corners.Length];
            var indices = new List<int>(corners.Length);
            bool reverse = matrix.determinant < 0;
            Matrix4x4 normalMatrix = matrix.inverse.transpose;
            int start = 0;
            for (int i = 0; i < corners.Length; i++)
            {
                int v = corners[i] < 0 ? ~corners[i] : corners[i];
                Check(v < points.Length / 3, "Invalid FBX vertex index.");
                var pos = matrix.MultiplyPoint3x4(Vec(points, v));
                positions[i] = Finite(pos.x, pos.y, pos.z);
                if (normals != null) normals[i] = normalMatrix.MultiplyVector(Vec(normalData, At(normalLayer, "NormalsIndex", i, v))).normalized;
                if (uv != null)
                {
                    int t = checked(At(uvLayer, "UVIndex", i, v) * 2);
                    Check((uint)t < uvData.Length - 1, "FBX UV index out of range.");
                    uv[i] = new Vector2(Get(uvData, t), Get(uvData, t + 1));
                    Check(float.IsFinite(uv[i].x) && float.IsFinite(uv[i].y));
                }
                if (i >= start + 2)
                {
                    indices.Add(start); indices.Add(reverse ? i : i - 1); indices.Add(reverse ? i - 1 : i);
                }
                if (corners[i] < 0) { Check(i >= start + 2); start = i + 1; }
            }
            Check(start == corners.Length, "Truncated FBX polygon.");
            var mesh = new Mesh { name = geometry.Label };
            try
            {
                if (positions.Length > 65535) mesh.indexFormat = IndexFormat.UInt32;
                mesh.vertices = positions;
                mesh.SetTriangles(indices, 0);
                if (uv != null) mesh.uv = uv;
                if (normals != null) mesh.normals = normals; else mesh.RecalculateNormals();
                return mesh;
            }
            catch
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(mesh); else UnityEngine.Object.DestroyImmediate(mesh);
                throw;
            }
        }

        static int At(Node layer, string field, int corner, int point)
        {
            int i = (string)layer.Data("MappingInformationType") switch
            {
                "ByVertice" or "ByVertex" or "ByControlPoint" => point,
                "ByPolygonVertex" => corner,
                "AllSame" => 0,
                _ => throw new InvalidDataException("Unsupported FBX attribute mapping.")
            };
            if (!(layer.Data(field) is int[] indices)) return i;
            Check((uint)i < indices.Length, "FBX attribute index out of range.");
            return indices[i];
        }

        static float Get(Array a, int i) => a is double[] d ? (float)d[i] : ((float[])a)[i];
        static Vector3 Vec(Array a, int index)
        {
            Check((uint)index < a.Length / 3, "FBX attribute out of range.");
            int i = index * 3;
            return Finite(Get(a, i), Get(a, i + 1), Get(a, i + 2));
        }
    }
}
