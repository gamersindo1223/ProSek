using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;
using Object = UnityEngine.Object;
using Channel = ProSek.Viewer.ModelFormatAnimation.Channel;
using Clip = ProSek.Viewer.ModelFormatAnimation.Clip;
using Track = ProSek.Viewer.ModelFormatAnimation.Track;

namespace ProSek.Viewer
{
    internal static class ModelFormatImport
    {
        static void Check(bool ok, string message = "Invalid or unsupported GLB layout.")
        {
            if (!ok) throw new InvalidDataException(message);
        }

        internal static GameObject Load(string input)
        {
            string path = input.Trim().Trim('"');
            Check(path.Length > 0 && !path.StartsWith("\\\\") && !path.StartsWith("//") && !path.Contains("://"),
                "Choose a local .glb or .fbx file.");
            path = Path.GetFullPath(path);
            Check(!path.Replace('/', '\\').StartsWith("\\\\", StringComparison.Ordinal), "Choose a local file.");
            string ext = Path.GetExtension(path).ToLowerInvariant();
            Check(ext == ".glb" || ext == ".fbx", "Expected a .glb or binary .fbx file.");
            using var file = File.OpenRead(path);
            Check(file.Length >= 28 && file.Length <= (128 << 20), "Choose a model up to 128 MiB.");
            using var reader = new BinaryReader(file);
            if (ext == ".fbx") return ModelFormatFbx.Read(reader, Path.GetFileNameWithoutExtension(path));
            var layout = InspectGlb(reader);
            // Keep the read-only file lock while the existing GLB decoder consumes this exact file.
            var model = PmxVrmImport.LoadVrm(path, null);
            try
            {
                var owner = model.GetComponent<PmxVrmAssets>();
                var owned = new HashSet<Object>(owner.Owned);
                var renderers = model.GetComponentsInChildren<Renderer>(true);
                Check(renderers.Length > 0, "No renderable mesh in GLB.");
                foreach (var renderer in renderers)
                {
                    foreach (var mat in renderer.sharedMaterials)
                        if (mat && owned.Add(mat)) owner.Owned.Add(mat); // default materials
                }
                layout.Bind(model);
                model.name = Path.GetFileNameWithoutExtension(path);
                return model;
            }
            catch { Release(model); throw; }
        }

        internal static void Release(GameObject model)
        {
            model.SetActive(false);
            // An inactive object that has never been enabled doesn't receive OnDestroy.
            var owner = model.GetComponent<PmxVrmAssets>();
            if (owner)
            {
                foreach (var asset in owner.Owned) if (asset) Free(asset);
                owner.Owned.Clear();
            }
            Free(model);
        }

        static void Free(Object obj)
        {
            if (Application.isPlaying) Object.Destroy(obj); else Object.DestroyImmediate(obj);
        }

        // LoadVrm creates all roots in node-index order, then reparents each child in
        // children[] order. Resolve that exact hierarchy before adding any morph renderers.
        // Neither names nor a flat depth-first traversal identify glTF nodes reliably.
        internal sealed class GlbLayout
        {
            internal int[] Roots;
            internal int[][] Children;
            internal Matrix4x4[][] BindPoses;
            internal float[][] Weights;
            internal Clip[] Clips;

            internal ModelFormatAnimation Bind(GameObject root)
            {
                var nodes = new Transform[Children.Length];
                void Visit(Transform parent, int[] children)
                {
                    Check(parent.childCount == children.Length, "Decoded GLB hierarchy does not match node indices.");
                    for (int i = 0; i < children.Length; i++)
                    {
                        int n = children[i];
                        nodes[n] = parent.GetChild(i);
                        Visit(nodes[n], Children[n]);
                    }
                }
                Visit(root.transform, Roots);
                var targets = new ModelFormatAnimation.Target[nodes.Length];
                for (int n = 0; n < nodes.Length; n++)
                {
                    var node = nodes[n];
                    var skin = node.GetComponent<SkinnedMeshRenderer>();
                    if (BindPoses[n] != null)
                    {
                        Check(skin && skin.sharedMesh && skin.bones.Length == BindPoses[n].Length, "GLB skin binding mismatch.");
                        skin.sharedMesh.bindposes = BindPoses[n];
                    }
                    if (Weights[n] != null)
                    {
                        if (!skin) skin = MorphRenderer(node);
                        Check(skin.sharedMesh && skin.sharedMesh.blendShapeCount == Weights[n].Length, "GLB morph binding mismatch.");
                    }
                    if (skin && Clips.Length > 0) skin.updateWhenOffscreen = true;
                    targets[n] = new ModelFormatAnimation.Target(node, skin, Weights[n]);
                }
                if (Clips.Length == 0) return null;
                var motion = root.AddComponent<ModelFormatAnimation>();
                motion.Initialize(Clips, targets);
                return motion;
            }

            // glTF morphs need not have a skeleton. LoadVrm has already built the
            // blend shapes, but a MeshRenderer can't drive them. Keep the node itself
            // as the animated transform; Unity disallows two renderers on one object.
            static SkinnedMeshRenderer MorphRenderer(Transform node)
            {
                var filter = node.GetComponent<MeshFilter>();
                var original = node.GetComponent<MeshRenderer>();
                Check(filter && filter.sharedMesh && original, "Missing GLB morph mesh.");
                var go = new GameObject(node.name + " morphs");
                go.transform.SetParent(node, false);
                var skin = go.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = filter.sharedMesh;
                skin.sharedMaterials = original.sharedMaterials;
                original.enabled = false;
                Free(original);
                Free(filter);
                return skin;
            }
        }

        // Bound decoded image size as well as the compressed binary chunk before LoadImage.
        static long ImagePixels(byte[] bytes, int start, int size)
        {
            int U16(int i) => bytes[i] << 8 | bytes[i + 1];
            long Pixels(int w, int h)
            {
                Check(w > 0 && h > 0 && w <= 8192 && h <= 8192, "Invalid or oversized GLB texture dimensions.");
                return (long)w * h;
            }
            if (size >= 24 && U16(start) == 0x8950 && U16(start + 2) == 0x4e47)
            {
                Check(U16(start + 16) == 0 && U16(start + 20) == 0);
                return Pixels(U16(start + 18), U16(start + 22));
            }
            if (size >= 4 && U16(start) == 0xffd8)
            {
                int p = start + 2, end = start + size;
                while (p + 4 <= end && bytes[p] == 0xff)
                {
                    int marker = bytes[p + 1];
                    int len = U16(p + 2);
                    Check(len >= 2 && p + 2 + len <= end);
                    if (marker >= 0xc0 && marker <= 0xc3 && len >= 8) return Pixels(U16(p + 7), U16(p + 5));
                    p += 2 + len;
                }
            }
            throw new InvalidDataException("Expected embedded PNG or JPEG textures.");
        }

        // Validate the supported self-contained subset before the VRM reader allocates
        // native meshes. In particular, repeated nodes can amplify a small binary chunk.
        internal static GlbLayout InspectGlb(BinaryReader reader)
        {
            long size = reader.BaseStream.Length;
            Check(size >= 28 && size <= (128 << 20), "Choose a GLB up to 128 MiB.");
            Check(reader.ReadUInt32() == 0x46546c67 && reader.ReadUInt32() == 2 && reader.ReadUInt32() == size,
                "Expected a complete binary glTF 2.0 file.");
            int jsonSize = reader.ReadInt32();
            Check(jsonSize > 0 && (jsonSize & 3) == 0 && jsonSize <= (16 << 20) && jsonSize + 28 <= size && reader.ReadUInt32() == 0x4e4f534a);
            using var json = JsonReaderWriterFactory.CreateJsonReader(reader.ReadBytes(jsonSize),
                new XmlDictionaryReaderQuotas { MaxDepth = 64, MaxStringContentLength = 1 << 20 });
            XElement doc = XElement.Load(json);
            int length = reader.ReadInt32();
            Check(length > 0 && (length & 3) == 0 && reader.ReadUInt32() == 0x004e4942 && reader.BaseStream.Position + length == size,
                "GLB must include an embedded BIN chunk.");
            byte[] bin = reader.ReadBytes(length);
            XElement[] Items(string field) => doc.Element(field)?.Elements().ToArray() ?? Array.Empty<XElement>();
            var views = Items("bufferViews"); var access = Items("accessors"); var meshes = Items("meshes");
            var nodes = Items("nodes"); var skins = Items("skins"); var buffers = Items("buffers");
            Check((string)doc.Element("asset")?.Element("version") == "2.0", "Expected glTF 2.0 metadata.");
            Check(buffers.Length == 1 && buffers[0].Element("uri") == null, "External GLB buffers are not supported.");
            int bufferSize = (int?)buffers[0].Element("byteLength") ?? 0;
            Check(bufferSize > 0 && bufferSize <= length && length - bufferSize <= 3, "Invalid GLB buffer length.");
            Check(nodes.Length > 0 && nodes.Length <= 8192 && meshes.Length > 0 && Items("materials").Length <= 2048);
            Check(Items("extensionsRequired").All(x => (string)x == "KHR_materials_emissive_strength"), "Unsupported required GLB extension.");
            foreach (var view in views)
            {
                int offset = (int?)view.Element("byteOffset") ?? 0;
                int len = (int)view.Element("byteLength");
                Check((int)view.Element("buffer") == 0 && offset >= 0 && len > 0 && offset <= bufferSize - len);
            }
            var meshData = new GltfMeshData(access, views, bin, bufferSize);
            long imageBytes = 0, imagePixels = 0;
            foreach (var image in Items("images"))
            {
                int index = (int?)image.Element("bufferView") ?? -1;
                Check((uint)index < views.Length && image.Element("uri") == null, "Only embedded GLB textures are supported.");
                int imageSize = (int)views[index].Element("byteLength");
                imageBytes += imageSize;
                Check(imageBytes <= (128 << 20));
                imagePixels += ImagePixels(bin, (int?)views[index].Element("byteOffset") ?? 0, imageSize);
                Check(imagePixels <= 64000000, "GLB textures exceed 64 megapixels.");
            }
            var parents = Enumerable.Repeat(-1, nodes.Length).ToArray();
            var layout = new GlbLayout
            {
                Children = new int[nodes.Length][], BindPoses = new Matrix4x4[nodes.Length][], Weights = new float[nodes.Length][]
            };
            bool vrm0 = doc.Element("extensions")?.Element("VRM") != null;
            int reflectionAxis = vrm0 ? 2 : 0; // same basis as LoadVrm
            // Charge decoded outputs per channel, including aliases of the same accessor.
            // The aggregate budget is independent of the 128 MiB file size limit.
            const int maxAnimationFloats = (128 << 20) / sizeof(float);
            int animationFloats = maxAnimationFloats;
            for (int n = 0; n < nodes.Length; n++)
            {
                Check(nodes[n].Element("matrix") == null, "Export GLB nodes with TRS transforms, not matrix nodes.");
                foreach (var field in nodes[n].Elements())
                {
                    string key = field.Name.LocalName;
                    if (key != "translation" && key != "rotation" && key != "scale") continue;
                    Check(field.Elements().Count() == (key == "rotation" ? 4 : 3) && field.Elements().All(x => float.IsFinite((float)x)),
                        "Invalid GLB node transform.");
                }
                layout.Children[n] = nodes[n].Element("children")?.Elements().Select(c => (int)c).ToArray() ?? Array.Empty<int>();
                foreach (int i in layout.Children[n])
                {
                    Check((uint)i < nodes.Length && parents[i] < 0, "Invalid GLB hierarchy.");
                    parents[i] = n;
                }
            }
            layout.Roots = Enumerable.Range(0, nodes.Length).Where(i => parents[i] < 0).ToArray();
            long vertices = 0, triangles = 0, deltas = 0, subsets = 0, morphCount = 0, jointTotal = 0;
            for (int n = 0; n < nodes.Length; ++n)
            {
                int depth = 0;
                for (int p = n; p >= 0; p = parents[p]) Check(++depth <= 128, "Deep or cyclic GLB hierarchy.");
                if (nodes[n].Element("mesh") == null) continue;
                int m = (int)nodes[n].Element("mesh");
                Check((uint)m < meshes.Length);
                var mesh = meshes[m];
                int jointCount = 0;
                if (nodes[n].Element("skin") != null)
                {
                    int s = (int)nodes[n].Element("skin");
                    Check((uint)s < skins.Length);
                    int[] joints = skins[s].Element("joints").Elements().Select(x => (int)x).ToArray();
                    jointCount = joints.Length;
                    jointTotal += jointCount;
                    Check(jointCount > 0 && jointCount <= 2048 && jointTotal <= 262144 && joints.All(j => (uint)j < nodes.Length));
                    if (skins[s].Element("inverseBindMatrices") is XElement ibm)
                    {
                        var data = Read(ibm, "MAT4", 16, jointCount);
                        var array = new Matrix4x4[jointCount];
                        for (int j = 0; j < jointCount; j++)
                            for (int k = 0; k < 16; k++)
                                array[j][k] = BitConverter.ToSingle(bin, data.offset + j * data.stride + k * 4) *
                                    (((k % 4 == reflectionAxis) != (k / 4 == reflectionAxis)) ? -1f : 1f);
                        layout.BindPoses[n] = array;
                    }
                }
                int meshVerts = 0, shapes = -1;
                bool positionMorphs = true;
                foreach (var prim in mesh.Element("primitives").Elements())
                {
                    Check(++subsets <= 4096 && ((int?)prim.Element("mode") ?? 4) == 4, "GLB needs triangle primitives.");
                    var attrs = prim.Element("attributes");
                    int count = Read(attrs?.Element("POSITION"), "VEC3", 3).count;
                    vertices += count; meshVerts += count;
                    Check(vertices <= 2000000, "GLB has too many vertices.");
                    if (attrs.Element("NORMAL") is XElement normals) Read(normals, "VEC3", 3, count);
                    if (attrs.Element("TEXCOORD_0") is XElement uv) Read(uv, "VEC2", 2, count);
                    meshData.ReadSkin(attrs, count, jointCount);
                    int indices = prim.Element("indices") is XElement index ? Read(index, "SCALAR", 1, 0, count).count : count;
                    triangles += indices / 3;
                    Check(indices % 3 == 0 && triangles <= 3000000, "Invalid GLB triangle count.");
                    var targets = prim.Element("targets");
                    int targetCount = targets?.Elements().Count() ?? 0;
                    if (shapes < 0) shapes = targetCount;
                    deltas += (long)count * targetCount;
                    Check(shapes == targetCount && shapes <= 512 && deltas <= 12000000, "Inconsistent or excessive GLB morph data.");
                    if (targets == null) continue;
                    foreach (var target in targets.Elements())
                        if (target.Element("POSITION") is XElement pos) meshData.ReadMorph(pos, count);
                        else positionMorphs = false;
                }
                morphCount += shapes;
                Check(meshVerts > 0 && morphCount <= 65536, "Empty mesh or excessive GLB morph data.");
                if (shapes > 0 && positionMorphs)
                {
                    // LoadVrm stores one 100-percent frame per POSITION target. A node
                    // overrides the mesh defaults, including when another clip omits weights.
                    var source = nodes[n].Element("weights") ?? mesh.Element("weights");
                    var weights = source?.Elements().Take(shapes + 1).Select(x => (float)x).ToArray() ?? new float[shapes];
                    Check(weights.Length == shapes && weights.All(x => Math.Abs(x) <= 1000f), "Invalid default GLB morph weights.");
                    layout.Weights[n] = weights;
                }
            }
            Check(vertices > 0, "No geometry in GLB.");
            layout.Clips = ReadClips(Items("animations"), layout.Weights, reflectionAxis, Samples);
            return layout;

            float[] Samples(XElement field, string type, int components, int expected)
            {
                var data = Read(field, type, components, expected, motion: true);
                var values = new float[data.count * components];
                if (data.stride == components * sizeof(float))
                    Buffer.BlockCopy(bin, data.offset, values, 0, values.Length * sizeof(float));
                else
                    for (int i = 0; i < data.count; i++)
                        Buffer.BlockCopy(bin, data.offset + i * data.stride, values, i * components * sizeof(float), components * sizeof(float));
                return values;
            }

            (int count, int offset, int stride) Read(XElement field, string type, int components, int expected = 0, int limit = -1, bool motion = false)
            {
                int index = (int?)field ?? -1;
                Check((uint)index < access.Length, "Missing GLB attribute.");
                var a = access[index];
                int count = (int?)a.Element("count") ?? 0, component = (int?)a.Element("componentType") ?? 0;
                int v = (int?)a.Element("bufferView") ?? -1;
                Check((uint)v < views.Length && count > 0 && count <= (motion ? maxAnimationFloats : 9000000) && (expected == 0 || count == expected) &&
                    (string)a.Element("type") == type && a.Element("sparse") == null);
                Check(limit < 0 ? component == 5126 : component == 5121 || component == 5123 || component == 5125,
                    "GLB needs float attributes and unsigned triangle indices.");
                if (motion)
                {
                    animationFloats -= count * components;
                    Check(animationFloats >= 0 && (expected != 0 || count <= 180001), "Excessive GLB animation samples.");
                    Check((bool?)a.Element("normalized") != true, "Expected unnormalized GLB animation floats.");
                }
                int width = component == 5121 ? 1 : component == 5123 ? 2 : 4;
                int stride = (int?)views[v].Element("byteStride") ?? components * width;
                int offset = (int?)a.Element("byteOffset") ?? 0;
                Check(offset >= 0 && stride >= components * width && offset + (count - 1L) * stride + components * width <= (int)views[v].Element("byteLength"));
                offset += (int?)views[v].Element("byteOffset") ?? 0;
                if (motion)
                {
                    Check(offset % 4 == 0 && stride % 4 == 0 && stride <= 252, "Misaligned GLB animation data.");
                    return (count, offset, stride); // sample bounds and finiteness checked by ReadClips
                }
                for (int i = 0; i < count; ++i)
                    for (int j = 0; j < components; j++)
                    {
                        int p = offset + i * stride + j * width;
                        if (limit < 0) Check(float.IsFinite(BitConverter.ToSingle(bin, p)), "Non-finite GLB value.");
                        else Check((width == 1 ? bin[p] : width == 2 ? BitConverter.ToUInt16(bin, p) : BitConverter.ToUInt32(bin, p)) < limit,
                            "GLB index out of bounds.");
                    }
                return (count, offset, stride);
            }
        }

        static Clip[] ReadClips(XElement[] animations, float[][] weights, int axis,
            Func<XElement, string, int, int, float[]> samples)
        {
            Check(animations.Length <= 128, "Too many GLB animations (maximum 128).");
            var clips = new Clip[animations.Length];
            var inputs = new Dictionary<int, float[]>(); // exports share a clock across all channels
            int channelsLeft = 32768, samplersLeft = 32768;
            for (int i = 0; i < clips.Length; i++)
            {
                var animation = animations[i];
                var samplers = animation.Element("samplers")?.Elements().Take(samplersLeft + 1).ToArray() ?? Array.Empty<XElement>();
                var channels = animation.Element("channels")?.Elements().Take(channelsLeft + 1).ToArray() ?? Array.Empty<XElement>();
                channelsLeft -= channels.Length;
                samplersLeft -= samplers.Length;
                Check(channels.Length > 0 && channelsLeft >= 0 && samplers.Length > 0 && samplersLeft >= 0,
                    "Missing or excessive GLB animation channels or samplers.");
                string name = (string)animation.Element("name");
                var clip = clips[i] = new Clip
                {
                    Name = string.IsNullOrWhiteSpace(name) ? "Clip " + (i + 1) : name.Replace('\n', ' ').Replace('\r', ' '),
                    Tracks = new Track[channels.Length]
                };
                var used = new HashSet<(int, Channel)>();
                for (int j = 0; j < channels.Length; j++)
                {
                    var target = channels[j].Element("target");
                    int node = (int?)target?.Element("node") ?? -1;
                    int s = (int?)channels[j].Element("sampler") ?? -1;
                    Check((uint)node < weights.Length && (uint)s < samplers.Length, "Invalid GLB animation target or sampler.");
                    Channel property = (string)target.Element("path") switch
                    {
                        "translation" => Channel.Translation, "rotation" => Channel.Rotation,
                        "scale" => Channel.Scale, "weights" => Channel.Weights,
                        _ => throw new InvalidDataException("Unsupported GLB animation path.")
                    };
                    Check(used.Add((node, property)), "Duplicate GLB animation target.");
                    var sampler = samplers[s];
                    string mode = (string)sampler.Element("interpolation") ?? "LINEAR";
                    Check(mode == "LINEAR" || mode == "STEP", "GLB preview supports LINEAR and STEP animation only.");
                    var input = sampler.Element("input");
                    int id = (int?)input ?? -1;
                    if (!inputs.TryGetValue(id, out var times))
                    {
                        times = samples(input, "SCALAR", 1, 0);
                        float last = -1f;
                        foreach (float time in times)
                        {
                            Check(time >= 0f && time <= 180000f && time > last, "GLB times must be finite, nonnegative and strictly increasing.");
                            last = time;
                        }
                        inputs.Add(id, times);
                    }
                    clip.Duration = Math.Max(clip.Duration, times[times.Length - 1]);
                    bool morph = property == Channel.Weights;
                    Check(!morph || weights[node] != null, "GLB weight animation needs POSITION morph targets.");
                    int width = morph ? 1 : property == Channel.Rotation ? 4 : 3;
                    int count = morph ? checked(times.Length * weights[node].Length) : times.Length;
                    var values = samples(sampler.Element("output"), morph ? "SCALAR" : width == 4 ? "VEC4" : "VEC3", width, count);
                    float limit = morph ? 1000f : 1000000f;
                    foreach (float value in values) Check(Math.Abs(value) <= limit, "Invalid or excessive GLB animation value.");
                    // Reflect local translations and quaternions once, not per frame.
                    if (property == Channel.Translation)
                        for (int k = axis; k < values.Length; k += 3) values[k] = -values[k];
                    if (property == Channel.Rotation)
                    {
                        for (int k = 0; k < values.Length; k += 4)
                        {
                            float x = values[k], y = values[k + 1], z = values[k + 2], w = values[k + 3];
                            float length = (float)Math.Sqrt(x * x + y * y + z * z + w * w);
                            Check(length > 1e-6f, "Invalid GLB animation quaternion.");
                            for (int q = 0; q < 4; q++) values[k + q] /= (q == axis || q == 3) ? length : -length;
                        }
                    }
                    clip.Tracks[j] = new Track { Node = node, Property = property, Step = mode == "STEP", Times = times, Values = values };
                }
            }
            return clips;
        }
    }
}
