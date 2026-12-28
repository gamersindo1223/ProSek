using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    internal sealed class CgssAssets : MonoBehaviour
    {
        readonly List<Object> owned = new List<Object>();
        internal readonly List<(Transform bone, Pose rest, Pose a, Pose i, Pose o)> mouth = new List<(Transform, Pose, Pose, Pose, Pose)>();
        internal readonly List<(Transform bone, Pose rest, Pose closed, Pose wink, bool left)> eyes = new();
        internal T Own<T>(T asset) where T : Object { owned.Add(asset); return asset; }
        internal static void Free(Object obj)
        {
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }
        internal void Release()
        {
            foreach (var asset in owned) if (asset) Free(asset);
            owned.Clear();
        }
        void OnDestroy() => Release();
    }

    // CGSSViewer's self-contained GLB export only. Never resolve URIs or load game bundles.
    internal static class CgssImport
    {
        static void Require(bool valid)
        {
            if (!valid) throw new InvalidDataException("Invalid or unsupported CGSSViewer GLB.");
        }

        static XElement Header(BinaryReader r)
        {
            long size = r.BaseStream.Length;
            Require(size <= 64 << 20 && r.ReadUInt32() == 0x46546c67 && r.ReadUInt32() == 2 && r.ReadUInt32() == size);
            int length = r.ReadInt32();
            Require(length > 0 && length <= 1 << 20 && r.ReadUInt32() == 0x4e4f534a);
            using var json = JsonReaderWriterFactory.CreateJsonReader(r.ReadBytes(length), new XmlDictionaryReaderQuotas { MaxDepth = 24 });
            var doc = XElement.Load(json);
            int bytes = r.ReadInt32();
            Require(bytes > 0 && r.ReadUInt32() == 0x004e4942 && size - r.BaseStream.Position == bytes &&
                    (string)doc.Element("asset")?.Element("generator") == "CGSSViewer");
            var cgss = doc.Element("asset")?.Element("extras")?.Element("cgss");
            if (cgss != null && ((bool?)cgss.Element("isChibi") == true || (bool?)cgss.Element("isMini") == true ||
                ModelCast.IsChibi((string)cgss.Element("modelType"))))
                throw new InvalidDataException(ModelCast.ChibiError);
            var parts = doc.Element("meshes")?.Elements().Select(m => (string)m.Element("name")).ToArray();
            Require(parts != null && parts.Contains("M_Body") && parts.Contains("M_Head") && doc.Element("skins") != null);
            return doc;
        }

        static bool Supported(string path)
        {
            try { using var r = new BinaryReader(File.OpenRead(path)); Header(r); return true; }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is XmlException || e is UnauthorizedAccessException || e is ArgumentException || e is FormatException)
            { return false; }
        }

        public static IEnumerable<string> List(string root)
        {
            if (!Directory.Exists(root)) yield break;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (string path in Directory.EnumerateFiles(root, "*.glb", options).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                if (!ModelCast.IsChibi(path) && Supported(path)) yield return Path.GetRelativePath(root, path).Replace('\\', '/');
        }

        static Vector3 Vector(XElement node)
        {
            var v = node.Elements().Select(x => (float)x).ToArray();
            return new Vector3(-v[0], v[1], v[2]);
        }

        static Quaternion Rotation(XElement node)
        {
            var q = node.Elements().Select(x => (float)x).ToArray();
            return new Quaternion(q[0], -q[1], -q[2], q[3]).normalized;
        }

        public static GameObject Load(string root, string key, Transform parent)
        {
            Require(!string.IsNullOrWhiteSpace(root) && key != null && key.EndsWith(".glb", StringComparison.OrdinalIgnoreCase));
            string path = Path.GetFullPath(root);
            foreach (string part in key.Split('/', '\\'))
            {
                Require(part.Length > 0 && part != "." && part != ".." && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
                path = Path.Combine(path, part);
                Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0);
            }
            using var reader = new BinaryReader(File.OpenRead(path));
            var doc = Header(reader);
            int start = (int)reader.BaseStream.Position;
            var data = reader.ReadBytes((int)reader.BaseStream.Length - start);
            var shader = Resources.Load<Shader>("ProSekCgss");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Missing or unsupported ProSekCgss shader.");
            var model = new GameObject(Path.GetFileNameWithoutExtension(path));
            var assets = model.AddComponent<CgssAssets>();
            try
            {
                var views = doc.Element("bufferViews").Elements().ToArray();
                var accessors = doc.Element("accessors").Elements().ToArray();
                var images = doc.Element("images").Elements().ToArray();
                var textures = doc.Element("textures").Elements().ToArray();
                var materials = doc.Element("materials").Elements().ToArray();
                var nodes = doc.Element("nodes").Elements().ToArray();
                var skin = doc.Element("skins").Elements().Single();
                var joints = skin.Element("joints").Elements().Select(x => (int)x).ToArray();
                Require(joints.Length > 0 && joints.Length <= 1024 && joints.SequenceEqual(Enumerable.Range(0, joints.Length)));

                int View(int index, out int length)
                {
                    var v = views[index];
                    int offset = (int?)v.Element("byteOffset") ?? 0;
                    length = (int)v.Element("byteLength");
                    Require((int)v.Element("buffer") == 0 && v.Element("byteStride") == null && offset >= 0 && length > 0 && offset <= data.Length - length);
                    return offset;
                }

                int Stream(XElement field, string type, int format, int stride, int count = 0)
                {
                    var acc = accessors[(int)field];
                    int n = (int)acc.Element("count");
                    int offset = View((int)acc.Element("bufferView"), out int bytes);
                    Require((string)acc.Element("type") == type && (int)acc.Element("componentType") == format &&
                            ((int?)acc.Element("byteOffset") ?? 0) == 0 && n > 0 && n <= 1500000 && n * stride == bytes && (count == 0 || n == count));
                    return offset;
                }

                // Exporter writes parent-first, unit-scale joints followed by identity mesh nodes.
                var bones = new Transform[joints.Length];
                var parents = new Transform[bones.Length];
                var bind = new Matrix4x4[bones.Length];
                var presets = doc.Element("asset").Element("extras")?.Element("cgss")?.Element("facialPresets");
                for (int j = 0; j < bones.Length; j++)
                {
                    var node = nodes[j];
                    string name = (string)node.Element("name");
                    Require(!string.IsNullOrEmpty(name) && (j == 0 || parents[j]) && node.Element("scale") == null);
                    var bone = bones[j] = new GameObject(name).transform;
                    bone.SetParent(j == 0 ? model.transform : parents[j], false);
                    if (node.Element("translation") is XElement pos) bone.localPosition = Vector(pos);
                    if (node.Element("rotation") is XElement rot) bone.localRotation = Rotation(rot);
                    bind[j] = bone.worldToLocalMatrix;
                    if (node.Element("children") is XElement children)
                        foreach (int child in children.Elements().Select(x => (int)x))
                        {
                            Require(child > j && child < bones.Length && !parents[child]);
                            parents[child] = bone;
                        }
                    if (presets != null) BindFace(assets, bone, presets);
                }

                int pixels = 0;
                var cache = new Dictionary<int, Texture2D>();
                Texture2D Texture(int index)
                {
                    if (cache.TryGetValue(index, out var texture)) return texture;
                    var image = images[(int)textures[index].Element("source")];
                    int offset = View((int)image.Element("bufferView"), out int length);
                    Require((string)image.Element("mimeType") == "image/png" && length >= 24 && BitConverter.ToUInt64(data, offset) == 0x0a1a0a0d474e5089UL);
                    int Dimension(int p) => System.Net.IPAddress.NetworkToHostOrder(BitConverter.ToInt32(data, offset + p));
                    int w = Dimension(16), h = Dimension(20);
                    Require(w > 0 && h > 0 && w <= 4096 && h <= 4096 && (pixels += w * h) <= 32 << 20);
                    texture = assets.Own(new Texture2D(2, 2, TextureFormat.RGBA32, true));
                    Require(texture.LoadImage(new ArraySegment<byte>(data, offset, length).ToArray(), true));
                    cache.Add(index, texture);
                    return texture;
                }

                Material Surface(int index)
                {
                    var row = materials[index];
                    var cg = row.Element("extras")?.Element("cgss");
                    var mat = assets.Own(new Material(shader) { name = (string)row.Element("name") });
                    mat.mainTexture = Texture((int)row.Element("pbrMetallicRoughness").Element("baseColorTexture").Element("index"));
                    bool rich = (bool?)cg?.Element("isRich") == true;
                    mat.SetFloat("_IsRich", rich ? 1 : 0);
                    if (cg == null) return mat;
                    mat.SetFloat("_Cutoff", (float?)cg.Element("cutoff") ?? 0);
                    if (rich)
                    {
                        void Bind(string field, string property, string flag)
                        {
                            if (cg.Element(field) is not XElement map) return;
                            mat.SetTexture(property, Texture((int)map));
                            mat.SetFloat(flag, 1);
                        }
                        Bind("controlMapTextureIndex", "_ControlMap", "_HasControlMap");
                        Bind("specTexTextureIndex", "_SpecTex", "_HasSpecTex");
                        Bind("envTexTextureIndex", "_GlobalEnvTex", "_HasEnvTex");
                        mat.SetFloat("_SpecRate", (bool?)cg.Element("disableSpecular") == true || (bool?)cg.Element("isFlake") == true ? 0 : (float?)cg.Element("specRate") ?? 1);
                        mat.SetFloat("_SpecPower", (float?)cg.Element("specPower") ?? 32);
                        mat.SetFloat("_RimRate", (float?)cg.Element("rimRate") ?? 1);
                        mat.SetFloat("_EnvRate", (float?)cg.Element("envRate") ?? 0);
                    }
                    return mat;
                }

                float F(int p) => BitConverter.ToSingle(data, p);
                Vector3 V(int p) => new Vector3(-F(p), F(p + 4), F(p + 8));
                int Joint(int p) { int b = BitConverter.ToUInt16(data, p); Require(b < bones.Length); return b; }
                int total = 0, triangles = 0;
                foreach (var part in doc.Element("meshes").Elements())
                {
                    string name = (string)part.Element("name");
                    // ponytail: exported cheek overlay starts hidden; add its alpha pass with blush controls.
                    if (name == "M_Cheek") continue;
                    var primitives = part.Element("primitives").Elements().ToArray();
                    var attr = primitives[0].Element("attributes");
                    int count = (int)accessors[(int)attr.Element("POSITION")].Element("count");
                    Require(count > 0 && count <= 65535 && (total += count) <= 250000 && primitives.Length <= 64);
                    int position = Stream(attr.Element("POSITION"), "VEC3", 5126, 12, count);
                    int normal = Stream(attr.Element("NORMAL"), "VEC3", 5126, 12, count);
                    int uv = Stream(attr.Element("TEXCOORD_0"), "VEC2", 5126, 8, count);
                    int joint = Stream(attr.Element("JOINTS_0"), "VEC4", 5123, 8, count);
                    int weight = Stream(attr.Element("WEIGHTS_0"), "VEC4", 5126, 16, count);
                    var vertices = new Vector3[count];
                    var normals = new Vector3[count];
                    var coords = new Vector2[count];
                    var weights = new BoneWeight[count];
                    for (int j = 0; j < count; j++, position += 12, normal += 12, uv += 8, joint += 8, weight += 16)
                    {
                        vertices[j] = V(position);
                        normals[j] = V(normal);
                        coords[j] = new Vector2(F(uv), 1 - F(uv + 4));
                        weights[j] = new BoneWeight {
                            boneIndex0 = Joint(joint), boneIndex1 = Joint(joint + 2), boneIndex2 = Joint(joint + 4), boneIndex3 = Joint(joint + 6),
                            weight0 = F(weight), weight1 = F(weight + 4), weight2 = F(weight + 8), weight3 = F(weight + 12)
                        };
                    }
                    var mesh = assets.Own(new Mesh { name = name });
                    mesh.vertices = vertices;
                    mesh.normals = normals;
                    mesh.uv = coords;
                    mesh.bindposes = bind;
                    mesh.boneWeights = weights;
                    mesh.subMeshCount = primitives.Length;
                    var slots = new Material[primitives.Length];
                    for (int j = 0; j < primitives.Length; j++)
                    {
                        var prim = primitives[j];
                        Require(XNode.DeepEquals(attr, prim.Element("attributes")));
                        var field = prim.Element("indices");
                        int offset = Stream(field, "SCALAR", 5125, 4);
                        int n = (int)accessors[(int)field].Element("count");
                        Require(n % 3 == 0 && (triangles += n / 3) <= 500000);
                        var indices = new int[n];
                        Buffer.BlockCopy(data, offset, indices, 0, n * 4);
                        Require(indices.All(i => (uint)i < count));
                        // Undo the exporter's X reflection, including triangle winding.
                        for (int k = 0; k < n; k += 3) (indices[k], indices[k + 2]) = (indices[k + 2], indices[k]);
                        mesh.SetTriangles(indices, j);
                        slots[j] = Surface((int)prim.Element("material"));
                    }
                    var renderer = new GameObject(name).AddComponent<SkinnedMeshRenderer>();
                    renderer.transform.SetParent(model.transform, false);
                    renderer.sharedMesh = mesh;
                    renderer.bones = bones;
                    renderer.rootBone = bones[0];
                    renderer.sharedMaterials = slots;
                    renderer.localBounds = mesh.bounds;
                    renderer.updateWhenOffscreen = true;
                    Debug.Assert(renderer.sharedMaterials.Length == mesh.subMeshCount && mesh.bindposes.Length == bones.Length);
                }
                model.transform.SetParent(parent, false);
                return model;
            }
            catch
            {
                assets.Release();
                CgssAssets.Free(model);
                throw;
            }
        }

        static void BindFace(CgssAssets assets, Transform bone, XElement presets)
        {
            string name = bone.name;
            bool mouth = name.StartsWith("Mouth_", StringComparison.Ordinal) || name.StartsWith("Tooth_", StringComparison.Ordinal) ||
                         name.StartsWith("Cheek_", StringComparison.Ordinal) || name == "Nose";
            if (!mouth && !name.StartsWith("Eye", StringComparison.Ordinal) && !name.StartsWith("EX_", StringComparison.Ordinal)) return;
            var rest = new Pose(bone.localPosition, bone.localRotation);
            Pose Read(string preset)
            {
                var p = presets.Element(preset)?.Elements().FirstOrDefault(x => x.Name.LocalName == name);
                return p == null ? rest : new Pose(Vector(p.Element("pos")), Rotation(p.Element("rot")));
            }
            if (mouth) assets.mouth.Add((bone, rest, Read("shout"), Read("serious"), Read("surprised")));
            else if (presets.Element("blink")?.Element(name) != null || presets.Element("wink")?.Element(name) != null)
            {
                // CGSSViewer's wink preset closes the right eye and keeps the left open.
                bool left = name.Split('_').Contains("L", StringComparer.OrdinalIgnoreCase);
                var closed = Read("blink");
                var wink = !left && presets.Element("wink")?.Element(name) != null ? Read("wink") : closed;
                assets.eyes.Add((bone, rest, closed, wink, left));
            }
        }

        public static void SetFace(GameObject model, in FacePose face)
        {
            if (!model || !model.TryGetComponent<CgssAssets>(out var assets)) return;
            foreach (var eye in assets.eyes)
            {
                if (!eye.bone) continue;
                float blink = eye.left ? face.BlinkL : face.BlinkR;
                float wink = Mathf.Max(0f, blink - face.BlinkBoth);
                blink = Mathf.Clamp01(blink + face.EyeHalf * 0.35f * (1f - blink));
                float mix = blink > 0 ? wink / blink : 0;
                var pos = Vector3.Lerp(eye.closed.position, eye.wink.position, mix);
                var rot = Quaternion.Slerp(eye.closed.rotation, eye.wink.rotation, mix);
                eye.bone.SetLocalPositionAndRotation(Vector3.Lerp(eye.rest.position, pos, blink),
                    Quaternion.Slerp(eye.rest.rotation, rot, blink));
            }

            // CGSSViewer exports A/I/O only. Approximate U with a smaller O, E with A/I.
            float rawA = Mathf.Clamp01(face.A + face.MouthShout * 0.9f);
            float scale = 1 / Mathf.Max(1, rawA + face.I + face.U + face.E + face.O);
            float a = (rawA + .4f * face.E) * scale;
            float i = (face.I + .6f * face.E) * scale;
            float o = (face.O + .55f * face.U) * scale;
            foreach (var f in assets.mouth)
            {
                if (!f.bone) continue;
                var pose = f.rest;
                float sum = Mathf.Max(0, 1 - a - i - o);
                void Mix(Pose target, float w)
                {
                    if (w <= 0) return;
                    sum += w;
                    pose.position = Vector3.Lerp(pose.position, target.position, w / sum);
                    pose.rotation = Quaternion.Slerp(pose.rotation, target.rotation, w / sum);
                }
                Mix(f.a, a); Mix(f.i, i); Mix(f.o, o);
                f.bone.SetLocalPositionAndRotation(pose.position, pose.rotation);
            }
        }
    }
}
