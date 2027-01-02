#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    // No source files or project assets: exercise the actual writers, then parse their
    // bytes independently, including accessor addressing and FBX property connections.
    public static class EnsembleChecks
    {
        const string SampleStem = "ensemble-check";
        const float Start = 2f, Length = .15625f;
        const int Fps = 24;
        static readonly float[] Times = { 0, 1f / Fps, 2f / Fps, 3f / Fps, Length };

        static void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidDataException("Scene export check: " + detail);
        }

        static void Near(float actual, float expected, string detail) =>
            Require(Math.Abs(actual - expected) < .0001f, $"{detail}: {actual} != {expected}");

        internal static void Run() => CheckScene(null);

        // Opt-in -executeMethod only. The regular ensemble fixture stays in memory.
        public static void ExportSamples()
        {
            const string flag = "-ensemble-check-dir";
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, flag);
            if (i < 0 || i != Array.LastIndexOf(args, flag) || i + 1 >= args.Length ||
                string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("-", StringComparison.Ordinal))
                throw new ArgumentException("Supply -ensemble-check-dir <existing local directory> exactly once.");
            string directory = Path.GetFullPath(args[i + 1]);
            if (directory.StartsWith(@"\\", StringComparison.Ordinal) || !Directory.Exists(directory))
                throw new DirectoryNotFoundException("Expected an existing local directory: " + directory);
            foreach (string extension in new[] { ".glb", ".fbx" })
            {
                string path = Path.Combine(directory, SampleStem + extension);
                if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Refusing to overwrite " + path);
            }
            CheckScene(directory);
            Debug.Log("Ensemble synthetic GLB and FBX ready in " + directory);
        }

        static void CheckScene(string directory)
        {
            var container = new GameObject("Outside") { hideFlags = HideFlags.HideAndDontSave };
            var mesh = new Mesh { name = "Synthetic triangle" };
            GameObject Child(string name, GameObject parent)
            {
                var go = new GameObject(name);
                go.transform.SetParent(parent.transform, false);
                return go;
            }
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.RecalculateNormals();
                container.transform.position = new Vector3(10, 0, 0);
                var stage = Child("Stage", container);
                stage.AddComponent<MeshFilter>().sharedMesh = mesh;
                stage.AddComponent<MeshRenderer>();
                var a = Child("Left", container);
                var b = Child("Right", container);
                var joint = Child("Joint", a);
                // The second armature has an identity local bind but a non-identity
                // world bind. Using its local matrix for FBX parenting shifts the skin.
                var other = Child("Joint", Child("RightRig", b));
                mesh.bindposes = new[] { Matrix4x4.identity };
                var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1 };
                mesh.boneWeights = new[] { weight, weight, weight };
                mesh.AddBlendShapeFrame("Lift", 50f, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
                mesh.AddBlendShapeFrame("Side", 100f, new[] { Vector3.zero, Vector3.right, Vector3.zero }, null, null);
                SkinnedMeshRenderer Skin(GameObject root, GameObject bone)
                {
                    var renderer = root.AddComponent<SkinnedMeshRenderer>();
                    renderer.sharedMesh = mesh;
                    renderer.bones = new[] { bone.transform };
                    renderer.rootBone = bone.transform;
                    renderer.SetBlendShapeWeight(0, 17f);
                    renderer.SetBlendShapeWeight(1, 25f);
                    return renderer;
                }
                var left = Skin(a, joint);
                var right = Skin(b, other);
                var roots = new[] { stage, joint, a, b, a };
                b.SetActive(false);
                int restores = 0;
                void Sample(float t)
                {
                    float f = (t - Start) / Length;
                    stage.transform.localPosition = Vector3.right * (1 + f);
                    a.transform.localPosition = Vector3.up * (2 + f);
                    joint.transform.localRotation = Quaternion.AngleAxis(f * 40f, Vector3.forward);
                    b.SetActive(true);
                    b.transform.localScale = Vector3.one * (1 + f);
                    left.SetBlendShapeWeight(0, 50 * f);
                    right.SetBlendShapeWeight(0, 50 * (1 - f));
                }
                void CheckRestore(int count)
                {
                    Require(restores == count && stage.transform.localPosition == Vector3.zero &&
                        a.transform.localPosition == Vector3.zero && joint.transform.localRotation == Quaternion.identity &&
                        !b.activeSelf && b.transform.localScale == Vector3.one && left.enabled &&
                        left.GetBlendShapeWeight(0) == 17 && right.GetBlendShapeWeight(0) == 17, "state restore");
                }
                var take = new EnsembleTimeline("Take", Start, Start + Length, Fps, Sample, () => restores++);
                foreach (bool glb in new[] { true, false })
                {
                    using var bytes = new MemoryStream();
                    string file = SampleStem + (glb ? ".glb" : ".fbx");
                    var report = PjskExporter.WriteEnsemble(roots, "Check", file, glb, false, take, true, bytes);
                    CheckRestore(glb ? 1 : 2);
                    Require(report.HasAnimation && report.SampleCount == Times.Length && report.ByteLength == bytes.Length &&
                        report.MeshCount == 3 && report.SkinCount == 2 && report.MorphTrackCount == 2, "report");
                    Require(report.VertexCount == 9 && report.TriangleCount == 3 && report.TextureCount == 0 &&
                        report.BlendShapeCount == 6, "shared triangle geometry and morph targets");
                    bytes.Position = 0;
                    using var reader = new BinaryReader(bytes);
                    if (glb) ReadGlb(reader); else ReadFbx(reader);
                    if (directory != null)
                    {
                        // Publish the exact bytes checked above, not a second sample of the take.
                        using var output = new FileStream(Path.Combine(directory, file), FileMode.CreateNew, FileAccess.Write);
                        bytes.WriteTo(output);
                    }
                }
                if (directory != null) return;
                using var stream = new MemoryStream();
                var still = PjskExporter.WriteEnsemble(new[] { a }, "Still", "Still.glb", true, false, null, true, stream);
                Require(!still.HasAnimation && still.SampleCount == 0, "static fallback");
                var fail = new EnsembleTimeline("Fail", Start, Start + Length, Fps, t =>
                {
                    Sample(t);
                    left.enabled = false;
                    if (t > Start) throw new OperationCanceledException();
                }, () => restores++);
                try
                {
                    PjskExporter.WriteEnsemble(roots, "Fail", "Fail.glb", true, false, fail, true, stream);
                    throw new InvalidOperationException("Expected sampling failure");
                }
                catch (OperationCanceledException) { CheckRestore(3); }
            }
            finally
            {
                Object.DestroyImmediate(container);
                Object.DestroyImmediate(mesh);
            }
        }

        static void ReadGlb(BinaryReader reader)
        {
            Require(reader.ReadUInt32() == 0x46546c67 && reader.ReadInt32() == 2 &&
                reader.ReadInt32() == reader.BaseStream.Length, "GLB header");
            int length = reader.ReadInt32();
            Require(reader.ReadInt32() == 0x4e4f534a, "JSON chunk");
            using var json = JsonReaderWriterFactory.CreateJsonReader(reader.ReadBytes(length), XmlDictionaryReaderQuotas.Max);
            XElement root = XDocument.Load(json).Root;
            int bin = reader.ReadInt32();
            Require(reader.ReadInt32() == 0x004e4942 && bin == reader.BaseStream.Length - reader.BaseStream.Position, "BIN chunk");
            long origin = reader.BaseStream.Position;
            var nodes = root.Element("nodes").Elements().ToArray();
            var animation = root.Element("animations").Elements().Single();
            var meshes = root.Element("meshes").Elements().ToArray();
            var skins = root.Element("skins").Elements().ToArray();
            // Stage shares the triangle's two morph targets, but not either actor's weights.
            var stageMesh = meshes.Single(m => (string)m.Element("name") == "Stage");
            Require(skins.Length == 2 && stageMesh.Element("weights").Elements().Select(w => (float)w)
                .SequenceEqual(new[] { 0f, 0f }) && nodes.Single(n => (string)n.Element("name") == "Stage_node")
                .Element("skin") == null, "GLB rigid stage and two skins");
            foreach (string actor in new[] { "Left", "Right" })
            {
                var node = nodes.Single(n => (string)n.Element("name") == actor + "_node");
                var rig = nodes.Single(n => (string)n.Element("name") == (actor == "Left" ? "Left" : "RightRig"));
                var skin = skins[(int)node.Element("skin")];
                int joint = (int)skin.Element("joints").Elements().Single();
                Require((int)rig.Element("children").Elements().Single() == joint &&
                    (string)nodes[joint].Element("name") == "Joint", "GLB skin ownership: " + actor);
            }
            float[] Values(int index, string type, int stride)
            {
                var accessor = root.Element("accessors").Elements().ElementAt(index);
                var view = root.Element("bufferViews").Elements().ElementAt((int)accessor.Element("bufferView"));
                int count = (int)accessor.Element("count") * stride;
                Require((string)accessor.Element("type") == type && (int)accessor.Element("componentType") == 5126 &&
                    count * 4 == (int)view.Element("byteLength"), "accessor layout");
                reader.BaseStream.Position = origin + (int)view.Element("byteOffset") + (int)accessor.Element("byteOffset");
                return Enumerable.Range(0, count).Select(_ => reader.ReadSingle()).ToArray();
            }
            float[] Channel(string name, string path, string type, int stride)
            {
                var channel = animation.Element("channels").Elements().Single(c =>
                {
                    var target = c.Element("target");
                    XElement node = nodes[(int)target.Element("node")];
                    return (string)target.Element("path") == path && (string)node.Element("name") == name &&
                        (path != "weights" || node.Element("mesh") != null);
                });
                var sampler = animation.Element("samplers").Elements().ElementAt((int)channel.Element("sampler"));
                Require(Values((int)sampler.Element("input"), "SCALAR", 1).SequenceEqual(Times), "frame timestamps");
                return Values((int)sampler.Element("output"), type, stride);
            }
            var stage = Channel("Stage", "translation", "VEC3", 3);
            var left = Channel("Left", "translation", "VEC3", 3);
            var right = Channel("Right", "scale", "VEC3", 3);
            var rot = Channel("Joint", "rotation", "VEC4", 4);
            var w1 = Channel("Left_node", "weights", "SCALAR", 1);
            var w2 = Channel("Right_node", "weights", "SCALAR", 1);
            for (int i = 0; i < Times.Length; i++)
            {
                float f = Times[i] / Length;
                Near(stage[i * 3], -11 - f, "world stage");
                Near(left[i * 3 + 1], 2 + f, "actor A");
                Near(right[i * 3], 1 + f, "actor B");
                Near(rot[i * 4 + 2], -Mathf.Sin(f * 20 * Mathf.Deg2Rad), "joint");
                Near(w1[i * 2], f, "morph A");
                Near(w1[i * 2 + 1], .25f, "constant morph");
                Near(w2[i * 2], 1 - f, "morph B");
                Near(w2[i * 2 + 1], .25f, "constant morph B");
            }
        }

        // Independent subset reader for uncompressed FBX 7400 animation records. Skip
        // unrelated records by absolute end offset; resolve channel links by object ID.
        static void ReadFbx(BinaryReader r)
        {
            Require(Encoding.ASCII.GetString(r.ReadBytes(23)).StartsWith("Kaydara FBX Binary", StringComparison.Ordinal)
                && r.ReadInt32() == 7400, "FBX header");
            var objects = new Dictionary<long, string>();
            var links = new List<(long source, long target, string prop)>();
            var values = new Dictionary<long, float[]>();
            var times = new Dictionary<long, long[]>();
            var rigBinds = new Dictionary<long, double[]>();
            long stop = 0;
            int mode = 0;
            object Prop()
            {
                char kind = (char)r.ReadByte();
                switch (kind)
                {
                    case 'L': return r.ReadInt64();
                    case 'I': return r.ReadInt32();
                    case 'D': return r.ReadDouble();
                    case 'C': return r.ReadBoolean();
                    case 'S': return Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32())).Split('\0')[0];
                    case 'l': case 'f': case 'd':
                        int count = r.ReadInt32();
                        Require(r.ReadInt32() == 0 && r.ReadInt32() == count * (kind == 'f' ? 4 : 8), "array header");
                        if (kind == 'd') return Enumerable.Range(0, count).Select(_ => r.ReadDouble()).ToArray();
                        if (kind == 'f') return Enumerable.Range(0, count).Select(_ => r.ReadSingle()).ToArray();
                        return Enumerable.Range(0, count).Select(_ => r.ReadInt64()).ToArray();
                    default: throw new InvalidDataException("Unexpected FBX property " + kind);
                }
            }
            void ReadNodes(long end, long parent)
            {
                while (r.BaseStream.Position < end)
                {
                    int next = r.ReadInt32(), count = r.ReadInt32(), size = r.ReadInt32();
                    string name = Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
                    if (next == 0) break;
                    Require(next <= end && next >= r.BaseStream.Position + size, "record bounds");
                    switch (name)
                    {
                        case "Objects": case "Connections": case "GlobalSettings": case "Properties70":
                            ReadNodes(next, parent); break;
                        case "AnimationCurve": case "AnimationCurveNode": case "Model": case "Deformer":
                            long id = (long)Prop();
                            objects.Add(id, (string)Prop());
                            string subtype = (string)Prop();
                            if (name == "AnimationCurve" || subtype == "Cluster") ReadNodes(next, id);
                            break;
                        case "TransformAssociateModel": rigBinds.Add(parent, (double[])Prop()); break;
                        case "KeyTime": times.Add(parent, (long[])Prop()); break;
                        case "KeyValueFloat": values.Add(parent, (float[])Prop()); break;
                        case "C":
                            if ((string)Prop() == "OP") links.Add(((long)Prop(), (long)Prop(), (string)Prop()));
                            break;
                        case "P":
                            string key = (string)Prop();
                            if (key == "TimeSpanStop" || key == "TimeMode")
                            {
                                Prop(); Prop(); Prop();
                                if (key == "TimeMode") mode = (int)Prop(); else stop = (long)Prop();
                            }
                            break;
                    }
                    r.BaseStream.Position = next;
                }
            }
            ReadNodes(r.BaseStream.Length, 0);
            Require(rigBinds.Count == 2 && rigBinds.Values.All(m => m.Length == 16 && m[12] == -10 && m[15] == 1) &&
                rigBinds.Values.Select(m => m[13]).OrderBy(y => y).SequenceEqual(new[] { 0d, 2d }),
                "FBX armature world binds, including nested RightRig");
            const long ticks = 46186158000L;
            long[] expected = { 0, ticks / 24, ticks / 12, ticks / 8, (long)Math.Round(ticks * (double)Length) };
            Require(mode == 11 && stop == expected.Last() && values.Keys.All(k => times[k].SequenceEqual(expected)), "FBX times");
            float[][] Curves(string model, string property, string axis) =>
                (from node in links where node.prop == property && objects[node.target] == model
                 from curve in links where curve.target == node.source && curve.prop == axis
                 select values[curve.source]).ToArray();
            var stage = Curves("Stage", "Lcl Translation", "d|X").Single();
            var left = Curves("Left", "Lcl Translation", "d|Y").Single();
            var right = Curves("Right", "Lcl Scaling", "d|X").Single();
            var rotation = Curves("Joint", "Lcl Rotation", "d|Z").Single();
            var morphs = Curves("Lift", "DeformPercent", "d|DeformPercent").OrderBy(a => a[0]).ToArray();
            Require(morphs.Length == 2, "FBX morph targets");
            for (int i = 0; i < Times.Length; i++)
            {
                float f = Times[i] / Length;
                Near(stage[i], -11 - f, "FBX stage");
                Near(left[i], 2 + f, "FBX actor A");
                Near(right[i], 1 + f, "FBX actor B");
                Near(rotation[i], -40 * f, "FBX joint");
                Near(morphs[0][i], 100 * f, "FBX morph A");
                Near(morphs[1][i], 100 * (1 - f), "FBX morph B");
            }
        }
    }
}
#endif
