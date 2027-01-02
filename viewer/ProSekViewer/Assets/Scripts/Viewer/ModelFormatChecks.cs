using System;
using System.IO;
using System.Text;
using LibMMD.Model;
using LibMMD.Reader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    internal static class ModelFormatChecks
    {
        static void Verify(bool ok, string field)
        {
            if (!ok) throw new InvalidDataException("Model format check: " + field);
        }

#if UNITY_EDITOR
        // In-memory export, interchange and animation checks.
        internal static void Run()
        {
            var root = new GameObject("Triangle") { hideFlags = HideFlags.HideAndDontSave };
            var mesh = new Mesh { name = "Test mesh" };
            var clip = new AnimationClip { legacy = true };
            try
            {
                root.transform.position = new Vector3(3, 2, 1);
                var tip = new GameObject("Tip").transform;
                tip.SetParent(root.transform, false);
                tip.localPosition = Vector3.up;
                var skin = root.AddComponent<SkinnedMeshRenderer>();
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.RecalculateNormals();
                mesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
                mesh.bindposes = new[] { Matrix4x4.identity, tip.worldToLocalMatrix * root.transform.localToWorldMatrix };
                mesh.boneWeights = new[]
                {
                    new BoneWeight { weight0 = 1 },
                    new BoneWeight { weight0 = .75f, weight1 = .25f, boneIndex0 = 1, boneIndex1 = 0 },
                    new BoneWeight { weight0 = 1, boneIndex0 = 1 }
                };
                mesh.AddBlendShapeFrame("Stretch", 100, new[] { Vector3.zero, Vector3.zero, .1f * Vector3.right }, null, null);
                skin.bones = new[] { root.transform, tip };
                skin.sharedMesh = mesh;
                skin.SetBlendShapeWeight(0, 35f);
                tip.localPosition = Vector3.up * 1.75f;
                const float end = 1f / 30f;
                clip.SetCurve("Tip", typeof(Transform), "localPosition.y", AnimationCurve.Linear(0, 1, end, 1.5f));
                clip.SetCurve("", typeof(SkinnedMeshRenderer), "blendShape.Stretch", AnimationCurve.Linear(0, 0, end, 75));
                var export = new MmdExport(root);
                using var data = new MemoryStream();
                using var w = new BinaryWriter(data, Encoding.UTF8, true);
                using var r = new BinaryReader(data, Encoding.UTF8, true);
                export.WritePmx(w); w.Flush(); data.Position = 0;
                var model = new PMXReader().Read(r, new ModelConfig());
                Verify(data.Position == data.Length && model.Vertices.Length == 3 && model.TriangleIndexes[2] == 2 && model.Parts.Length == 1, "PMX geometry");
                Verify((model.Vertices[1].Coordinate - Vector3.right).sqrMagnitude < 1e-8f && model.Vertices[2].UvCoordinate.y == 0, "PMX axes/UV");
                Verify(model.Bones.Length == 2 && model.Bones[1].ParentIndex == 0 && model.Bones[1].Position == Vector3.up, "PMX bind, not pose");
                var weight = (SkinningOperator.Bdef4)model.Vertices[1].SkinningOperator.Param;
                Verify(weight.BoneId[0] == 1 && Mathf.Abs(weight.BoneWeight[0] - .75f) < .0001f, "PMX skin");
                var delta = (Morph.VertexMorphData)model.Morphs[0].MorphDatas[0];
                Verify(delta.VertexIndex == 2 && Mathf.Abs(delta.Offset.x - .1f) < .0001f, "PMX sparse morph");
                data.SetLength(0); data.Position = 0;
                export.WriteVmd(w, clip); w.Flush(); data.Position = 0;
                string Label(int bytes) => Encoding.ASCII.GetString(r.ReadBytes(bytes)).TrimEnd('\0');
                Verify(Label(30) == "Vocaloid Motion Data 0002" && Label(20) == model.Name && r.ReadInt32() == 4, "VMD header");
                data.Position += 3 * 111;
                Verify(Label(15) == model.Bones[1].Name && r.ReadInt32() == 1, "VMD joint binding");
                r.ReadSingle(); Verify(Mathf.Abs(r.ReadSingle() - 6.25f) < .001f, "VMD bind-relative translation");
                data.Position += 4 + 16 + 64;
                Verify(r.ReadInt32() == 2, "VMD morph count");
                data.Position += 23;
                Verify(Label(15) == model.Morphs[0].Name && r.ReadInt32() == 1 && Mathf.Abs(r.ReadSingle() - .75f) < .001f, "VMD animated morph");
                Verify(data.Length == data.Position + 16 && tip.localPosition.y == 1.75f && skin.GetBlendShapeWeight(0) == 35f, "VMD trailer and isolation");
                CheckGlb();
                CheckExportedAnimation(root, tip, skin);
                CheckClipSelection(CheckAnimationData());
            }
            finally
            {
                Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); Object.DestroyImmediate(clip);
            }
        }

        static void CheckExportedAnimation(GameObject source, Transform tip, SkinnedMeshRenderer skin)
        {
            // Exercise the actual writer in memory, including its separate generated mesh
            // node, shared clock and conversion from an authored 50-unit morph frame.
            var sourceMesh = skin.sharedMesh;
            skin.sharedMesh = null;
            sourceMesh.AddBlendShapeFrame("Other", 50f, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
            skin.sharedMesh = sourceMesh;
            skin.SetBlendShapeWeight(1, 12.5f);
            var take = new EnsembleTimeline("Orbit", 0, 1, 1, t =>
            {
                source.transform.localPosition = new Vector3(3 + 4 * t, 2, 1);
                tip.localRotation = Quaternion.AngleAxis(120 * t, Vector3.up);
                tip.localScale = new Vector3(1, 1 + t, 1);
                skin.SetBlendShapeWeight(0, 10 + 80 * t);
            });
            using var data = new MemoryStream();
            PjskExporter.WriteEnsemble(new[] { source }, "Triangle", "Triangle.glb", true, false, take, true, data);
            data.Position = 0;
            using var reader = new BinaryReader(data);
            var layout = ModelFormatImport.InspectGlb(reader);
            Verify(layout.Clips.Length == 1 && layout.Clips[0].Tracks.Length == 4 &&
                layout.Weights[2].Length == 2 && layout.Weights[2][1] == .25f, "exported GLB channels and defaults");

            // Mirror the decoder's hierarchy without loading a file, material or shader.
            var root = new GameObject("Preview");
            root.SetActive(false);
            var mesh = Object.Instantiate(skin.sharedMesh);
            try
            {
                var actor = Child(root.transform);
                var bone = Child(actor);
                var renderer = Child(root.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
                renderer.bones = new[] { actor, bone };
                mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
                renderer.sharedMesh = mesh;
                var motion = layout.Bind(root);
                Verify(mesh.bindposes[1].m13 == -1f, "inverse bind restored on generated node regardless of mesh name");
                Verify(!motion.Playing && motion.ClipName == "Orbit" && motion.Duration == 1f && actor.localPosition.x == 3f &&
                    renderer.GetBlendShapeWeight(0) == 10f && renderer.GetBlendShapeWeight(1) == 25f, "paused on first sample");
                motion.SetPlaying(true);
                motion.Advance(.25f);
                Verify(actor.localPosition == new Vector3(4, 2, 1) && bone.localScale == new Vector3(1, 1.25f, 1) &&
                    (bone.localRotation * Vector3.forward - new Vector3(.5f, 0, .8660254f)).sqrMagnitude < 1e-6f &&
                    Mathf.Abs(renderer.GetBlendShapeWeight(0) - 30f) < .001f && renderer.GetBlendShapeWeight(1) == 25f,
                    "linear TRS, shortest-arc rotation and interleaved morph weights");
                motion.SetPlaying(false);
                motion.Advance(1.5f);
                Verify(motion.Seconds == .25f, "pause holds playhead");
                motion.Seek(.875f);
                motion.SetPlaying(true);
                motion.Advance(2.25f);
                Verify(motion.Seconds == .125f && actor.localPosition.x == 3.5f, "loop retains fractional overshoot");
                motion.Loop = false;
                motion.Advance(2f);
                Verify(!motion.Playing && motion.Seconds == 1f && actor.localPosition.x == 7f &&
                    renderer.GetBlendShapeWeight(0) == 90f, "non-looping terminal pose");
                motion.SetPlaying(true);
                Verify(motion.Playing && motion.Seconds == 0 && actor.localPosition.x == 3f, "restart after end");
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        static Transform Child(Transform parent)
        {
            var t = new GameObject("Duplicate").transform;
            t.SetParent(parent, false);
            return t;
        }

        static void CheckClipSelection(ModelFormatImport.GlbLayout layout)
        {
            var root = new GameObject("Two clips");
            root.SetActive(false);
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.AddBlendShapeFrame("Lift", 100f, new[] { Vector3.up, Vector3.zero, Vector3.zero }, null, null);
                var parent = Child(root.transform);
                var one = Child(parent);
                var zero = Child(parent); // children: [1,0], identical names and shared mesh
                foreach (var node in new[] { one, zero })
                {
                    node.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                    node.gameObject.AddComponent<MeshRenderer>();
                }
                var motion = layout.Bind(root);
                var a = zero.GetComponentInChildren<SkinnedMeshRenderer>(true);
                var b = one.GetComponentInChildren<SkinnedMeshRenderer>(true);
                motion.Seek(.99f);
                Verify(motion.Count == 2 && zero.localPosition.x == -2 && one.localPosition.x == 0 && a && b &&
                    a.GetBlendShapeWeight(0) == 50f && b.GetBlendShapeWeight(0) == 0f, "STEP before key and node weights override");
                motion.Seek(1f);
                Verify(zero.localPosition.x == -4 && b.GetBlendShapeWeight(0) == 25f, "STEP exact key");
                motion.Seek(20f);
                Verify(zero.localPosition.x == -6 && b.GetBlendShapeWeight(0) == 100f, "STEP clamped end");
                motion.Seek(-1f);
                Verify(zero.localPosition.x == -2 && b.GetBlendShapeWeight(0) == 0f, "reverse seek");
                motion.Select(1);
                Verify(motion.Selected == 1 && motion.Seconds == 0 && !motion.Playing && zero.localPosition == Vector3.zero &&
                    b.GetBlendShapeWeight(0) == 12.5f && one.localPosition.x == -2, "clip restores omitted TRS and mesh weights");
                motion.Seek(.5f);
                Verify(one.localPosition.x == -3 && zero.localPosition == Vector3.zero, "default linear interpolation");
                motion.Select(0);
                Verify(one.localPosition == Vector3.zero && zero.localPosition.x == -2, "switch back without residue");
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        internal static ModelFormatImport.GlbLayout CheckAnimationData()
        {
            // No Unity objects needed for binary validation. Float offsets: geometry 0,
            // deltas 9, shared times 18, translations 21, one scalar per morph key 30.
            const string json = @"{
                'asset':{'version':'2.0'},'buffers':[{'byteLength':132}],'bufferViews':[{'buffer':0,'byteLength':132}],
                'accessors':[
                    {'bufferView':0,'componentType':5126,'count':3,'type':'VEC3'},
                    {'bufferView':0,'componentType':5126,'count':3,'type':'VEC3','byteOffset':36},
                    {'bufferView':0,'componentType':5126,'count':3,'type':'SCALAR','byteOffset':72},
                    {'bufferView':0,'componentType':5126,'count':3,'type':'VEC3','byteOffset':84},
                    {'bufferView':0,'componentType':5126,'count':3,'type':'SCALAR','byteOffset':120}],
                'meshes':[{'weights':[0.125],'primitives':[{'attributes':{'POSITION':0},'targets':[{'POSITION':1}]}]}],
                'nodes':[{'mesh':0,'weights':[0.5]},{'mesh':0},{'children':[1,0]}],
                'animations':[
                    {'samplers':[{'input':2,'output':3,'interpolation':'STEP'},{'input':2,'output':4,'interpolation':'STEP'}],
                     'channels':[{'sampler':0,'target':{'node':0,'path':'translation'}},{'sampler':1,'target':{'node':1,'path':'weights'}}]},
                    {'samplers':[{'input':2,'output':3}], 'channels':[{'sampler':0,'target':{'node':1,'path':'translation'}}]}]}";
            ModelFormatImport.GlbLayout Read(string text, int badIndex = -1, float badValue = 0)
            {
                float[] values = { 0,0,0, 1,0,0, 0,1,0, 0,1,0, 0,0,0, 0,0,0, 0,1,2, 2,0,0, 4,1,0, 6,2,0, 0,.25f,1 };
                if (badIndex >= 0) values[badIndex] = badValue;
                text = text.Replace('\'', '"').PadRight((text.Length + 3) & ~3);
                using var data = new MemoryStream();
                using var w = new BinaryWriter(data, Encoding.UTF8, true);
                w.Write(0x46546c67); w.Write(2); w.Write(28 + text.Length + 132);
                w.Write(text.Length); w.Write(0x4e4f534a); w.Write(Encoding.ASCII.GetBytes(text));
                w.Write(132); w.Write(0x004e4942);
                foreach (float v in values) w.Write(v);
                w.Flush(); data.Position = 0;
                using var reader = new BinaryReader(data);
                return ModelFormatImport.InspectGlb(reader);
            }
            void Reject(string field, string text, int index = -1, float value = 0)
            {
                try { Read(text, index, value); }
                catch (InvalidDataException) { return; }
                throw new InvalidDataException("Accepted invalid GLB animation: " + field);
            }
            var layout = Read(json);
            Verify(layout.Clips.Length == 2 && layout.Clips[0].Duration == 2f && layout.Clips[0].Tracks[0].Values[3] == -4f &&
                layout.Clips[0].Tracks[1].Times == layout.Clips[1].Tracks[0].Times, "animation axes and shared clock");
            Reject("duplicate time", json, 19, 0f);
            Reject("negative time", json, 18, -1f);
            Reject("infinite end", json, 20, float.PositiveInfinity);
            Reject("nonfinite output", json, 21, float.NaN);
            Reject("nonfinite weight", json, 31, float.NegativeInfinity);
            Reject("missing sampler", json.Replace("'sampler':1", "'sampler':2"));
            Reject("missing node", json.Replace("'node':0", "'node':3"));
            Reject("missing output", json.Replace("'output':3", "'output':6"));
            Reject("oversized clock", json.Replace("'count':3,'type':'SCALAR','byteOffset':72", "'count':180002,'type':'SCALAR','byteOffset':72"));
            Reject("zero quaternion", json.Replace("'translation'", "'rotation'").Replace("'VEC3','byteOffset':84", "'VEC4','byteOffset':36"));
            Reject("unsupported interpolation", json.Replace("'STEP'", "'CUBICSPLINE'"));
            Reject("duplicate target", json.Replace("'node':1,'path':'weights'", "'node':0,'path':'translation'"));
            Reject("weights without targets", json.Replace("'node':1,'path':'weights'", "'node':2,'path':'weights'"));
            Reject("morph length", json.Replace("'count':3,'type':'SCALAR','byteOffset':120", "'count':2,'type':'SCALAR','byteOffset':120"));
            Reject("out of bounds", json.Replace("'byteOffset':120", "'byteOffset':124"));
            Reject("misaligned", json.Replace("'byteOffset':84", "'byteOffset':85"));
            Reject("sparse", json.Replace("'byteOffset':72", "'byteOffset':72,'sparse':{}"));
            Reject("external data", json.Replace("'buffers':[{", "'buffers':[{'uri':'other.bin',"));
            return layout;
        }

#endif

        // Shared by Edit Mode and the Windows player. The temporary model files and
        // their two sidecars exercise the same loose-model path as the cast picker.
        internal static void CheckLibMmdReaders()
        {
            var pmx = BuildMinimalPmx();
            using (var data = new MemoryStream(pmx, false))
            using (var reader = new BinaryReader(data, Encoding.UTF8, true))
            {
                var model = new PMXReader().Read(reader, new ModelConfig());
                Verify(data.Position == data.Length && model.Vertices.Length == 3 &&
                    model.TriangleIndexes.Length == 3 && model.TriangleIndexes[2] == 2 &&
                    model.Parts.Length == 1 && model.Bones.Length == 1 &&
                    model.Morphs.Length == 0, "direct PMX fixture geometry");
                Verify(model.Vertices[1].Coordinate == Vector3.right &&
                    model.Vertices[1].UvCoordinate == Vector2.zero &&
                    model.Vertices[0].SkinningOperator.Param is SkinningOperator.Bdef1 bdef1 &&
                    bdef1.BoneId == 0, "direct PMX fixture axes and BDEF1");
            }

            var pmd = BuildMinimalPmd();
            using (var data = new MemoryStream(pmd, false))
            using (var reader = new BinaryReader(data, Encoding.UTF8, true))
            {
                var model = new PMDReader().Read(reader, new ModelConfig());
                Verify(model.Bones[0].Name == "センター", "PMD CP932 root bone name");
                var weight = (SkinningOperator.Bdef2)model.Vertices[0].SkinningOperator.Param;
                Verify(data.Position == data.Length && model.Vertices.Length == 3 &&
                    model.TriangleIndexes.Length == 3 && model.Parts.Length == 1 &&
                    model.Bones.Length == 2 && model.Bones[0].ParentIndex == -1 && model.Bones[1].ParentIndex == 0 &&
                    model.Morphs.Length == 0 && model.Joints == null &&
                    Mathf.Abs(weight.BoneWeight - .5f) < .0001f, "direct PMD fixture geometry and legacy EOF");
            }

            var badHeader = (byte[])pmx.Clone();
            Array.Copy(BitConverter.GetBytes(1f), 0, badHeader, 4, sizeof(float));
            Reject(new PMXReader(), badHeader, "PMX version");
            Reject(new PMXReader(), pmx, "PMX truncation", 1);
            Reject(new PMDReader(), BuildMinimalPmd(version: 2), "PMD version");
            Reject(new PMDReader(), pmd, "PMD truncation", 1);
            Reject(new PMDReader(), BuildMinimalPmd(parent: 0), "PMD self parent");
            Reject(new PMDReader(), BuildMinimalPmd(parent: 1), "PMD two-bone cycle");
            Reject(new PMDReader(), BuildMinimalPmd(parent: 2), "PMD invalid parent");
            Reject(new PMDReader(), BuildMinimalPmd(lastIndex: 3), "PMD triangle range");
            Reject(new PMDReader(), BuildMinimalPmd(partSize: 0), "PMD material range");

            string folder = Path.Combine(Application.temporaryCachePath, "prosek-mmd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllBytes(Path.Combine(folder, "albedo.dds"), BuildTexture(true));
                File.WriteAllBytes(Path.Combine(folder, "albedo.tga"), BuildTexture(false));
                CheckLocalModel(folder, "triangle.pmx", pmx, "albedo.dds");
                CheckLocalModel(folder, "triangle.pmd", pmd, "albedo.tga");
            }
            finally { Directory.Delete(folder, true); }
        }

        static void Reject(ModelReader parser, byte[] bytes, string label, int trim = 0)
        {
            using var data = new MemoryStream(bytes, 0, bytes.Length - trim, false);
            using var reader = new BinaryReader(data);
            try { parser.Read(reader, new ModelConfig()); }
            catch (MMDFileParseException) { return; }
            catch (EndOfStreamException) when (trim > 0) { return; }
            throw new InvalidDataException("Accepted invalid model: " + label);
        }

        static void Release(Object obj)
        {
            if (Application.isPlaying) Object.Destroy(obj); else Object.DestroyImmediate(obj);
        }

        static void CheckLocalModel(string folder, string name, byte[] bytes, string sidecar)
        {
            File.WriteAllBytes(Path.Combine(folder, name), bytes);
            var pick = new ModelCast.Pick { Root = folder, Key = name };
            var imported = pick.Load(null);
            try
            {
                Verify(imported && !imported.activeSelf, name + " inactive root");
                imported.SetActive(true);
                var skin = imported.GetComponentInChildren<SkinnedMeshRenderer>();
                Verify(skin && skin.sharedMesh && skin.sharedMesh.vertexCount == 3 &&
                    skin.sharedMesh.subMeshCount == 1 && skin.sharedMesh.GetIndexCount(0) == 3 &&
                    skin.sharedMesh.bindposes.Length == skin.bones.Length && skin.bones[0].parent == imported.transform,
                    name + " skinned triangle");
                Verify(PmxVrmImport.Bones(imported)?["Hips"] == skin.bones[0], name + " Japanese hips alias");
                if (name.EndsWith(".pmd", StringComparison.Ordinal))
                    Verify(skin.bones[1].parent == skin.bones[0], "PMD hierarchy");
                var mat = skin.sharedMaterial;
                Verify(mat && mat.shader.isSupported && mat.shader.name == "ProSek/GMDL", name + " material");
                var tex = mat.GetTexture("_MainTex") as Texture2D;
                Verify(tex && tex.name == sidecar && tex.width == 2 && tex.height == 2 &&
                    tex.GetPixel(0, 0).r > .95f && tex.GetPixel(0, 0).b < .05f, sidecar + " decoded red texel");
                CheckPixels(skin, name);
                Debug.Log($"[ProSek MMD] PASS {name} {sidecar}, bones={skin.bones.Length}, textured render");
            }
            finally
            {
                // Destroy is deferred in the player. Do not let the last model
                // contribute pixels to the next one's render in the same frame.
                if (imported) { imported.SetActive(false); Release(imported); }
            }
        }

        static void CheckPixels(SkinnedMeshRenderer skin, string label)
        {
            const int size = 64, layer = 30;
            var camera = new GameObject("MMD check camera").AddComponent<Camera>();
            camera.enabled = false;
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32);
            var image = new Texture2D(size, size, TextureFormat.RGB24, false);
            try
            {
                skin.gameObject.layer = layer;
                skin.updateWhenOffscreen = true;
                camera.cullingMask = 1 << layer;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.orthographic = true;
                camera.orthographicSize = .6f;
                camera.transform.SetPositionAndRotation(new Vector3(.5f, .5f, 2), Quaternion.Euler(0, 180, 0));
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                // Looking down -Z: left in model space is right in the readback.
                Color inside = image.GetPixel(45, 18), outside = image.GetPixel(18, 45);
                Verify(inside.r > .2f && inside.g < .1f && inside.b < .1f && outside.maxColorComponent < .05f,
                    $"{label} textured triangle: inside={inside} outside={outside}");
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Release(image); Release(camera.gameObject);
            }
        }

        static byte[] BuildTexture(bool dds)
        {
            using var data = new MemoryStream();
            using var w = new BinaryWriter(data);
            if (dds)
            {
                w.Write(Encoding.ASCII.GetBytes("DDS "));
                w.Write(124); w.Write(0x100f); w.Write(2); w.Write(2); w.Write(8);
                w.Write(new byte[52]); // depth, mip count, reserved
                w.Write(32); w.Write(0x41); w.Write(0); w.Write(32); // uncompressed ARGB
                w.Write(0xff0000); w.Write(0xff00); w.Write(0xff); w.Write(0xff000000u);
                w.Write(0x1000); w.Write(new byte[16]);
            }
            else
            {
                w.Write(new byte[] { 0, 0, 2 }); // uncompressed true-color TGA
                w.Write(new byte[9]);
                w.Write((ushort)2); w.Write((ushort)2); w.Write((byte)32); w.Write((byte)8);
            }
            for (int i = 0; i < 4; i++) w.Write(0xffff0000u);
            return data.ToArray();
        }

        static byte[] BuildMinimalPmx()
        {
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data, Encoding.UTF8, true);
            writer.Write(Encoding.ASCII.GetBytes("PMX "));
            writer.Write(2f);
            writer.Write((byte)8);
            writer.Write(new byte[] { 1, 0, 4, 4, 4, 4, 4, 4 });
            PmxString(writer, "fixture"); PmxString(writer, "fixture");
            PmxString(writer, ""); PmxString(writer, "");
            writer.Write(3);
            foreach (var p in new[] { Vector3.zero, Vector3.right, Vector3.up })
            {
                PmxVector3(writer, p); PmxVector3(writer, Vector3.up);
                writer.Write(0f); writer.Write(0f);
                writer.Write((byte)0); writer.Write(0); writer.Write(1f);
            }
            writer.Write(3); writer.Write(0); writer.Write(1); writer.Write(2);
            writer.Write(1); PmxString(writer, "albedo.dds");
            writer.Write(1); // one material range
            PmxString(writer, ""); PmxString(writer, "");
            writer.Write(1f); writer.Write(1f); writer.Write(1f); writer.Write(1f);
            writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(1f);
            writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write((byte)0);
            writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(1f); writer.Write(1f);
            writer.Write(0); writer.Write(-1); writer.Write((byte)0); writer.Write((byte)0); writer.Write(-1);
            PmxString(writer, ""); writer.Write(3);
            writer.Write(1); // one root bone
            PmxString(writer, "センター"); PmxString(writer, "root"); PmxVector3(writer, Vector3.zero);
            writer.Write(-1); writer.Write(0); writer.Write((ushort)0); PmxVector3(writer, Vector3.up * .3f);
            writer.Write(0); // morphs
            writer.Write(0); // display entries
            writer.Write(0); // rigid bodies
            writer.Write(0); // joints
            writer.Flush();
            return data.ToArray();
        }

        static byte[] BuildMinimalPmd(ushort parent = ushort.MaxValue, float version = 1f, ushort lastIndex = 2, int partSize = 3)
        {
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data, Encoding.UTF8, true);
            writer.Write(Encoding.ASCII.GetBytes("Pmd")); writer.Write(version);
            FixedString(writer, "fixture", 20); FixedString(writer, "", 256);
            writer.Write(3);
            foreach (var p in new[] { Vector3.zero, Vector3.right, Vector3.up })
            {
                PmxVector3(writer, p); PmxVector3(writer, Vector3.up);
                writer.Write(0f); writer.Write(0f); writer.Write((short)0); writer.Write((short)1);
                writer.Write((sbyte)50); writer.Write((byte)0);
            }
            writer.Write(3); writer.Write((ushort)0); writer.Write((ushort)1); writer.Write(lastIndex);
            writer.Write(1);
            writer.Write(1f); writer.Write(1f); writer.Write(1f); writer.Write(1f); writer.Write(1f);
            writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(0f);
            writer.Write((byte)0); writer.Write((sbyte)0); writer.Write(partSize); FixedString(writer, "albedo.tga", 20);
            writer.Write((ushort)2);
            // Independent CP932 bytes for センター; a lossy ASCII fallback must not pass.
            writer.Write(new byte[] { 0x83, 0x5a, 0x83, 0x93, 0x83, 0x5e, 0x81, 0x5b });
            writer.Write(new byte[12]); writer.Write(parent);
            writer.Write((ushort)1); writer.Write((sbyte)0); writer.Write((ushort)0); PmxVector3(writer, Vector3.zero);
            FixedString(writer, "tip", 20); writer.Write((ushort)0);
            writer.Write((ushort)0); writer.Write((sbyte)0); writer.Write((ushort)0); PmxVector3(writer, Vector3.up);
            writer.Write((ushort)0); // IK
            writer.Write((ushort)0); // faces
            writer.Write((sbyte)0); // face display list
            writer.Write((sbyte)0); // bone display names
            writer.Write(0); // bone display records; EOF selects legacy path
            writer.Flush();
            return data.ToArray();
        }

        static void PmxString(BinaryWriter writer, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            writer.Write(bytes.Length); writer.Write(bytes);
        }

        static void FixedString(BinaryWriter writer, string value, int length)
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            var fixedBytes = new byte[length];
            Array.Copy(bytes, fixedBytes, Math.Min(bytes.Length, fixedBytes.Length));
            writer.Write(fixedBytes);
        }

        static void PmxVector3(BinaryWriter writer, Vector3 value)
        {
            writer.Write(-value.x / .08f); writer.Write(value.y / .08f); writer.Write(-value.z / .08f);
        }

#if UNITY_EDITOR
        static void CheckGlb()
        {
            string json = "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":36}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":36}]," +
                "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"}]," +
                "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0}}]}],\"nodes\":[{\"mesh\":0}]}";
            json = json.PadRight((json.Length + 3) & ~3);
            using var stream = new MemoryStream();
            using var w = new BinaryWriter(stream, Encoding.UTF8, true);
            w.Write(0x46546c67); w.Write(2); w.Write(28 + json.Length + 36);
            w.Write(json.Length); w.Write(0x4e4f534a); w.Write(Encoding.ASCII.GetBytes(json));
            w.Write(36); w.Write(0x004e4942);
            foreach (float v in new float[] { 0,0,0, 1,0,0, 0,1,0 }) w.Write(v);
            w.Flush(); stream.Position = 0;
            using var reader = new BinaryReader(stream);
            ModelFormatImport.InspectGlb(reader);
            stream.Position = stream.Length - 4; w.Write(float.NaN); w.Flush(); stream.Position = 0;
            try { ModelFormatImport.InspectGlb(reader); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Invalid GLB position was accepted.");
        }
#endif
    }
}
