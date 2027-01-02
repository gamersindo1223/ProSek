using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using LibMMD.Model;
using LibMMD.Reader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    // Shared editor/player fixtures: no model installation or external textures required.
    internal static class RigFormatChecks
    {
        static void Verify(bool ok, string field)
        {
            if (!ok) throw new InvalidDataException("Rig format check: " + field);
        }

        static void Reject(string label, Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("Accepted invalid rig: " + label);
        }

        static void Free(Object o)
        {
            if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o);
        }

        // Two primitives share accessors but have different morph order and second sets.
        // The last role is an unweighted leaf; the two hand names collide even before truncation.
        const string Json = @"{
          'asset':{'version':'2.0'},'buffers':[{'byteLength':256}],
          'bufferViews':[
            {'buffer':0,'byteLength':36}, {'buffer':0,'byteOffset':36,'byteLength':48,'byteStride':16},
            {'buffer':0,'byteOffset':84,'byteLength':4}, {'buffer':0,'byteOffset':88,'byteLength':8},
            {'buffer':0,'byteOffset':96,'byteLength':12}, {'buffer':0,'byteOffset':108,'byteLength':28},
            {'buffer':0,'byteOffset':136,'byteLength':12}, {'buffer':0,'byteOffset':148,'byteLength':48},
            {'buffer':0,'byteOffset':196,'byteLength':24}, {'buffer':0,'byteOffset':220,'byteLength':12},
            {'buffer':0,'byteOffset':232,'byteLength':24}],
          'accessors':[
            {'bufferView':0,'componentType':5126,'count':3,'type':'VEC3'},
            {'componentType':5126,'count':3,'type':'VEC3','sparse':{'count':2,
              'indices':{'bufferView':2,'byteOffset':1,'componentType':5121},'values':{'bufferView':5,'byteOffset':4}}},
            {'bufferView':1,'componentType':5126,'count':3,'type':'VEC3','sparse':{'count':2,
              'indices':{'bufferView':3,'byteOffset':2,'componentType':5123},'values':{'bufferView':5,'byteOffset':4}}},
            {'componentType':5126,'count':3,'type':'VEC3','sparse':{'count':2,
              'indices':{'bufferView':4,'byteOffset':4,'componentType':5125},'values':{'bufferView':5,'byteOffset':4}}},
            {'bufferView':6,'componentType':5121,'count':3,'type':'VEC4'},
            {'bufferView':7,'componentType':5126,'count':3,'type':'VEC4'},
            {'bufferView':8,'componentType':5123,'count':3,'type':'VEC4'},
            {'bufferView':9,'componentType':5121,'normalized':true,'count':3,'type':'VEC4'},
            {'bufferView':10,'componentType':5123,'normalized':true,'count':3,'type':'VEC4'}],
          'meshes':[{'extras':{'targetNames':['Lift','Drop','Tilt']},'primitives':[
            {'attributes':{'POSITION':0,'JOINTS_0':4,'WEIGHTS_0':5,'JOINTS_1':6,'WEIGHTS_1':7},
             'targets':[{'POSITION':1},{'POSITION':2},{'POSITION':3}]},
            {'attributes':{'POSITION':0,'JOINTS_0':4,'WEIGHTS_0':5,'JOINTS_1':6,'WEIGHTS_1':8},
             'targets':[{'POSITION':2},{'POSITION':3},{'POSITION':1}]}]}],
          'nodes':[{'mesh':0,'skin':0},{'name':'Base'},{'name':'A'},{'name':'B'},{'name':'C'},
            {'name':'ArbitraryNameThatCollides','children':[7]},{'name':'ArbitraryNameThatCollides'},{'name':'Leaf'}],
          'skins':[{'joints':[1,2,3,4,5,6]}],
          'extensions':{'VRMC_vrm':{'humanoid':{'humanBones':{
            'hips':{'node':1},'chest':{'node':2},'upperChest':{'node':3},
            'leftHand':{'node':5},'rightHand':{'node':6},'leftThumbMetacarpal':{'node':7}}}}}}";

        static byte[] Fixture(string json = Json, int offset = -1, uint patch = 0)
        {
            json = json.Replace('\'', '"').PadRight((json.Length + 3) & ~3);
            using var data = new MemoryStream();
            using var w = new BinaryWriter(data, Encoding.UTF8, true);
            w.Write(0x46546c67); w.Write(2); w.Write(28 + json.Length + 256);
            w.Write(json.Length); w.Write(0x4e4f534a); w.Write(Encoding.ASCII.GetBytes(json));
            w.Write(256); w.Write(0x004e4942);
            long start = data.Position;
            foreach (float v in new float[] { 0,0,0, 1,0,0, 0,1,0, 1,2,3,0, 4,5,6,0, 7,8,9,0 }) w.Write(v);
            w.Write(new byte[] { 99,0,2,0 });
            foreach (ushort v in new ushort[] { 99,0,2,0 }) w.Write(v);
            w.Write(99u); w.Write(0u); w.Write(2u);
            foreach (float v in new[] { 99f,.25f,.5f,.75f, 2f,3f,4f }) w.Write(v);
            w.Write(new byte[] { 0,1,2,3, 0,0,0,0, 0,1,0,0 });
            foreach (float v in new float[] { .4f,.3f,.15f,.08f, 0,0,0,0, 1,0,0,0 }) w.Write(v);
            foreach (ushort v in new ushort[] { 4,2,5,0, 5,0,0,0, 3,0,0,0 }) w.Write(v);
            w.Write(new byte[] { 12,5,0,0, 255,0,0,0, 0,0,0,0 });
            foreach (ushort v in new ushort[] { 65,655,32768,0, 65535,0,0,0, 65535,0,0,0 }) w.Write(v);
            Verify(data.Position - start == 256, "fixture size");
            if (offset >= 0) { data.Position = start + offset; w.Write(patch); }
            return data.ToArray();
        }

        static void CheckPrecision()
        {
            // Exercise the callback before Unity's mesh packing, even below the
            // precision at which the engine can omit near-zero position deltas.
            var tiny = new byte[16];
            BitConverter.GetBytes(1e-6f).CopyTo(tiny, 4);
            var accessor = XElement.Parse("<a><type>VEC3</type><count>1</count><componentType>5126</componentType>" +
                "<sparse><count>1</count><indices><bufferView>0</bufferView><componentType>5121</componentType></indices>" +
                "<values><bufferView>1</bufferView></values></sparse></a>");
            var views = new[] {
                XElement.Parse("<v><buffer>0</buffer><byteLength>1</byteLength></v>"),
                XElement.Parse("<v><buffer>0</buffer><byteOffset>4</byteOffset><byteLength>12</byteLength></v>")
            };
            var input = new GltfMeshData(new[] { accessor }, views, tiny, tiny.Length);
            var delta = new Vector3[1];
            input.ReadMorph(new XElement("POSITION", 0), 1, (i, x, y, z) => delta[i] = new Vector3(x, y, z));
            Verify(delta[0].x == 1e-6f, "tiny sparse value before mesh packing");
            var probe = new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right },
                normals = new[] { Vector3.forward, Vector3.forward, Vector3.forward }, triangles = new[] { 0,1,2 } };
            var go = new GameObject("Morph precision");
            var baked = new Mesh();
            try
            {
                var data = new[] { delta[0], new Vector3(0,0,1e-12f), Vector3.up * .125f };
                Vector3[] retention = null;
                PmxVrmImport.AddPositionFrame(probe, "tiny", data, ref retention);
                PmxVrmImport.AddPositionFrame(probe, "other", new[] { Vector3.zero, Vector3.up * 1e-7f, Vector3.zero }, ref retention);
                var read = new Vector3[3]; var normals = new Vector3[3];
                probe.GetBlendShapeFrameVertices(0, 0, read, normals, null);
                Verify(read.SequenceEqual(data) && normals.All(n => n.Equals(Vector3.zero)) &&
                    !probe.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent), "exact packed morph and unchanged streams");
                var skin = go.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = probe;
                foreach (float weight in new[] { 50f, 100f, 0f })
                {
                    skin.SetBlendShapeWeight(0, weight);
                    skin.BakeMesh(baked);
                    var pos = baked.vertices;
                    Verify(Mathf.Abs(pos[0].x - 1e-6f * (weight / 100)) < 1e-12f &&
                        Mathf.Abs(pos[1].z - 1e-12f * (weight / 100)) < 1e-18f && pos[2].y == .125f * (weight / 100) &&
                        baked.normals.All(n => n.Equals(Vector3.forward)), "tiny morph deformation");
                }
                Debug.Log("[ProSek rig] PASS tiny morph readback and deformation at 0/50/100 percent");
            }
            finally { Free(go); Free(baked); Free(probe); }
        }

        static void CheckInvalid()
        {
            void Bad(string label, string json = Json, int offset = -1, uint patch = 0)
            {
                Verify(json != Json || offset >= 0, "ineffective mutation: " + label);
                using var r = new BinaryReader(new MemoryStream(Fixture(json, offset, patch)));
                Reject(label, () => ModelFormatImport.InspectGlb(r));
            }
            Bad("duplicate sparse indices", offset: 104);
            Bad("decreasing indices", offset: 84, patch: 0x00010200);
            Bad("unsigned sparse index", offset: 104, patch: uint.MaxValue);
            Bad("outside primitive", offset: 104, patch: 3);
            Bad("nonfinite delta", offset: 112, patch: 0x7fc00000);
            Bad("empty sparse", Json.Replace("'count':2", "'count':0"));
            Bad("excessive sparse", Json.Replace("'count':2", "'count':4"));
            Bad("signed index", Json.Replace("'componentType':5125", "'componentType':5122"));
            Bad("sparse stride", Json.Replace("'byteLength':28", "'byteLength':28,'byteStride':12"));
            Bad("sparse target", Json.Replace("'byteOffset':84", "'byteOffset':84,'target':34962"));
            Bad("truncated sparse", Json.Replace("'byteLength':28", "'byteLength':27"));
            Bad("misaligned values", Json.Replace("'bufferView':5,'byteOffset':4", "'bufferView':5,'byteOffset':2"));
            Bad("normalized morph", Json.Replace("'sparse':", "'normalized':true,'sparse':"));
            Bad("missing pair", Json.Replace(",'WEIGHTS_1':7", ""));
            Bad("excessive sets", Json.Replace("'POSITION':0,", "'POSITION':0," +
                string.Concat(Enumerable.Range(2, 7).Select(i => $"'JOINTS_{i}':4,'WEIGHTS_{i}':5,"))));
            Bad("gap in sets", Json.Replace("_1':", "_2':"));
            Bad("invalid joint", offset: 196, patch: 6);
            Bad("negative weight", offset: 148, patch: 0xbf800000);
            Bad("infinite weight", offset: 148, patch: 0x7f800000);
            Bad("NaN weight", offset: 148, patch: 0x7fc00000);
            Bad("non-normalized integer", Json.Replace("'normalized':true", "'normalized':false"));
            Bad("normalized joint", Json.Replace("'bufferView':8", "'bufferView':8,'normalized':true"));
            Bad("sparse joint", Json.Replace("'bufferView':8", "'bufferView':8,'sparse':{}"));
            Bad("wrong skin count", Json.Replace("'bufferView':8,'componentType':5123,'count':3", "'bufferView':8,'componentType':5123,'count':2"));
            Bad("truncated skin", Json.Replace("'byteLength':24", "'byteLength':23"));
        }

        static void CheckMesh(GameObject model)
        {
            var skin = model.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var mesh = skin.sharedMesh;
            Verify(mesh.vertexCount == 6 && mesh.blendShapeCount == 3 && mesh.GetBlendShapeName(1) == "Drop", "shape names/count");
            var delta = new Vector3[6];
            for (int i = 0; i < 3; ++i)
            {
                mesh.GetBlendShapeFrameVertices(i, 0, delta, null, null);
                for (int p = 0; p < 2; ++p)
                {
                    Verify(delta[3*p] == new Vector3(-.25f,.5f,.75f) && delta[3*p+2] == new Vector3(-2,3,4), "sparse replacement/axis");
                    Verify(delta[3*p+1] == (i+p == 1 ? new Vector3(-4,5,6) : Vector3.zero), "strided base or implicit zero");
                }
            }
            var counts = mesh.GetBonesPerVertex(); var weights = mesh.GetAllBoneWeights();
            Verify(counts.ToArray().SequenceEqual(new byte[] { 5,1,1,6,1,2 }) && weights.Length == 16, "variable skin counts");
            float sum = .93f + 17f / 255f;
            Verify(weights[0].boneIndex == 0 && weights[2].boneIndex == 2 && Mathf.Abs(weights[2].weight - (.15f + 5f/255f)/sum) < .0001f &&
                weights[4].boneIndex == 4 && Mathf.Abs(weights[4].weight - 12f/255f/sum) < .0001f, "joint merge, ordering and normalization");
            Verify(weights[5].boneIndex == 5 && weights[5].weight == 1 && weights[7].boneIndex == 5 &&
                weights[12].boneIndex == 4 && weights[12].weight > 0 && weights[13].boneIndex == 5, "second-set-only, U16 weights and offsets");
            if (QualitySettings.skinWeights != SkinWeights.Unlimited) return;
            var bone = skin.bones[4]; var rest = bone.localPosition;
            var baked = new Mesh();
            try
            {
                skin.BakeMesh(baked); Vector3 before = baked.vertices[0];
                bone.localPosition += Vector3.right;
                skin.BakeMesh(baked);
                Verify((baked.vertices[0] - before - Vector3.right * weights[4].weight).magnitude < .0001f, "fifth influence deformation");
            }
            finally { bone.localPosition = rest; Free(baked); }
        }

        static void CheckPmx(string folder, GameObject actor, SkinnedMeshRenderer source)
        {
            string path = Path.Combine(folder, "rig.pmx");
            var export = new MmdExport(actor);
            using (var writer = new BinaryWriter(File.Create(path))) export.WritePmx(writer);
            RawMMDModel pmx;
            using (var reader = new BinaryReader(File.OpenRead(path))) pmx = new PMXReader().Read(reader, new ModelConfig());
            var bdef = (SkinningOperator.Bdef4)pmx.Vertices[0].SkinningOperator.Param;
            Verify(bdef.BoneId.Select(i => pmx.Bones[i].NameEn).SequenceEqual(new[] { "Base", "A", "B", "C" }) &&
                Mathf.Abs(bdef.BoneWeight[0] - .4f / (.93f + 5f/255f)) < .0001f && Mathf.Abs(bdef.BoneWeight.Sum() - 1) < .0001f &&
                source.sharedMesh.GetBonesPerVertex()[0] == 5, "strongest four PMX weights; original untouched");
            using var vmd = new MemoryStream();
            using (var writer = new BinaryWriter(vmd, Encoding.UTF8, true)) export.WriteVmd(writer, null);
            vmd.Position = 50;
            using var motion = new BinaryReader(vmd);
            Verify(motion.ReadInt32() == pmx.Bones.Length, "VMD bone count");
            foreach (var bone in pmx.Bones)
            {
                Verify(Encoding.ASCII.GetString(motion.ReadBytes(15)).TrimEnd('\0') == bone.Name, "PMX/VMD alias identity");
                vmd.Position += 96;
            }
            var copy = new ModelCast.Pick { Root = folder, Key = "rig.pmx" }.Load(null);
            try
            {
                var map = PmxVrmImport.Bones(copy);
                var restored = copy.GetComponentInChildren<SkinnedMeshRenderer>(true);
                var bones = restored.bones;
                CheckExtendedWeights(source, restored, pmx);
                int first = Array.FindIndex(pmx.Bones, b => b.NameEn == "Base");
                Verify(map?.Count == 6 && map["hips"] == bones[first] && map["chest"] == bones[first+1] && map["upperChest"] == bones[first+2] &&
                    map["leftHand"] == bones[first+4] && map["rightHand"] == bones[first+5] && map["leftHand"].name != map["rightHand"].name &&
                    map["leftThumbMetacarpal"].parent == map["leftHand"] && map["leftThumbMetacarpal"].name == "Leaf", "PMX roles and unweighted leaf");
                var original = map["hips"];
                foreach (string invalid in new[] { "", "hips=0;Hips=1", "hips=0;chest=-1", "hips=9999", "other=1", new string('x', 4096) })
                    Reject("humanoid metadata", () => PmxHumanoid.Restore("ProSekHumanoid/1:" + invalid, bones, map));
                Verify(!PmxHumanoid.Restore("ordinary comment", bones, map) && map.Count == 6 && map["hips"] == original, "atomic role restore");
            }
            finally { ModelFormatImport.Release(copy); }
        }

        static void CheckExtendedWeights(SkinnedMeshRenderer source, SkinnedMeshRenderer copy, RawMMDModel pmx)
        {
            var mesh = copy.sharedMesh;
            var expected = source.sharedMesh.GetAllBoneWeights();
            var actual = mesh.GetAllBoneWeights();
            var counts = mesh.GetBonesPerVertex();
            Verify(counts.ToArray().SequenceEqual(new byte[] { 5,1,1,6,1,2 }) && expected.Length == actual.Length, "PMX extended counts");
            int first = Array.FindIndex(pmx.Bones, b => b.NameEn == "Base");
            for (int i = 0; i < actual.Length; ++i)
                Verify(actual[i].boneIndex == first + expected[i].boneIndex && Mathf.Abs(actual[i].weight - expected[i].weight) < .00002f,
                    "PMX restored joint/weight");
            var native = pmx.Vertices.Select(v => LibMMD.Unity3D.MMDModel.ConvertBoneWeight(v.SkinningOperator)).ToArray();
            const string prefix = "ProSekSkin/1:";
            Verify(pmx.Description.StartsWith(prefix, StringComparison.Ordinal), "PMX skin comment");
            // Include a native four-weight row whose fractional rounding errors
            // would otherwise accumulate on the last influence of a mixed mesh.
            var ordinary = new SkinningOperator.Bdef4();
            var split = new[] { .6262231f,.35812134f,.01174168f,.00391389f };
            for (int k = 0; k < 4; ++k) { ordinary.BoneId[k] = first + k; ordinary.BoneWeight[k] = split[k]; }
            native[2] = LibMMD.Unity3D.MMDModel.ConvertBoneWeight(new SkinningOperator
                { Type = SkinningOperator.SkinningType.SkinningBdef4, Param = ordinary });
            var packed = new Mesh { vertices = mesh.vertices, bindposes = mesh.bindposes };
            try
            {
                Verify(PmxSkin.Restore(packed, pmx, native), "PMX mixed packing");
                var rounded = packed.GetAllBoneWeights();
                for (int k = 0; k < 4; ++k)
                    Verify(rounded[6 + k].boneIndex == first + k && Mathf.Abs(rounded[6 + k].weight - split[k]) <= 1f / 65535f,
                        "PMX ordinary weights bounded to one quantization unit");
            }
            finally { Free(packed); }
            byte[] bytes = Convert.FromBase64String(pmx.Description.Substring(prefix.Length));
            void Invalid(byte[] data)
            {
                pmx.Description = prefix + Convert.ToBase64String(data);
                Reject("PMX skin metadata", () => PmxSkin.Restore(mesh, pmx, native));
            }
            Invalid(bytes.Take(bytes.Length - 1).ToArray());
            Invalid(bytes.Concat(new byte[] { 0 }).ToArray());
            foreach (int index in new[] { 0, 4, 8, 12, 16, 17, 47 })
            {
                var bad = (byte[])bytes.Clone(); bad[index] = 255; Invalid(bad);
            }
            var nonfinite = (byte[])bytes.Clone(); BitConverter.GetBytes(float.NaN).CopyTo(nonfinite, 19); Invalid(nonfinite);
            var stale = (byte[])bytes.Clone(); stale[17] = 0; Invalid(stale);
            pmx.Description = "plain PMX comment";
            PmxSkin.Restore(mesh, pmx, native);
            Verify(mesh.GetAllBoneWeights().Length == expected.Length, "PMX restore atomicity");
        }

        static void CheckEmission(string folder)
        {
            // One texture with different rows and zero alpha. Emission is RGB only;
            // neither the emission map's alpha nor lighting may erase the surface.
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            byte[] png;
            try
            {
                image.SetPixels(new[] { new Color(.5f,0,0,0), new Color(.5f,0,0,0), new Color(0,1,0,0), new Color(0,1,0,0) });
                image.Apply(); png = image.EncodeToPNG();
            }
            finally { Free(image); }
            // Positions, UV0, then the image. glTF V=0 is the top of the image.
            int size = 60 + png.Length, padded = (size + 3) & ~3;
            string json = (@"{'asset':{'version':'2.0'},'buffers':[{'byteLength':SIZE}],
              'bufferViews':[{'buffer':0,'byteLength':36},{'buffer':0,'byteOffset':36,'byteLength':24},
              {'buffer':0,'byteOffset':60,'byteLength':PNG}],
              'accessors':[{'bufferView':0,'componentType':5126,'type':'VEC3','count':3},
              {'bufferView':1,'componentType':5126,'type':'VEC2','count':3}],
              'images':[{'bufferView':2,'mimeType':'image/png'}],'textures':[{'source':0,'sampler':0}],
              'samplers':[{'magFilter':9728,'minFilter':9728,'wrapS':33071,'wrapT':33071}],
              'extensionsRequired':['KHR_materials_emissive_strength'],
              'materials':[{'pbrMetallicRoughness':{'baseColorFactor':[0,0,0,1]},'doubleSided':true,
                'emissiveFactor':[0.5,0.125,0],'emissiveTexture':{'index':0},
                'extensions':{'KHR_materials_emissive_strength':{'emissiveStrength':2}}},
                {'pbrMetallicRoughness':{'baseColorFactor':[0,0,0,1]},'doubleSided':true,'emissiveFactor':[0,0,0.25]}],
              'meshes':[{'primitives':[{'attributes':{'POSITION':0,'TEXCOORD_0':1},'material':0}]},
                        {'primitives':[{'attributes':{'POSITION':0,'TEXCOORD_0':1},'material':1}]}],
              'nodes':[{'mesh':0},{'mesh':1,'translation':[1,0,0]}]}").Replace("SIZE", size.ToString()).Replace("PNG", png.Length.ToString()).Replace('\'', '"');
            string path = Path.Combine(folder, "emission.glb");
            void Write(string text)
            {
                text = text.PadRight((text.Length + 3) & ~3);
                using var w = new BinaryWriter(File.Create(path));
                w.Write(0x46546c67); w.Write(2); w.Write(28 + text.Length + padded);
                w.Write(text.Length); w.Write(0x4e4f534a); w.Write(Encoding.ASCII.GetBytes(text));
                w.Write(padded); w.Write(0x004e4942);
                foreach (float v in new float[] { 0,0,0, 1,0,0, 0,1,0, 0,0, 1,0, 0,1 }) w.Write(v);
                w.Write(png); w.Write(new byte[padded - size]);
            }
            Write(json);
            var model = ModelFormatImport.Load(path);
            var cam = new GameObject("Emission fixture").AddComponent<Camera>();
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(128, 64, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var pixels = new Texture2D(128, 64, TextureFormat.RGBA32, false);
            try
            {
                cam.enabled = false; cam.orthographic = true; cam.orthographicSize = .5f;
                cam.backgroundColor = Color.black; cam.clearFlags = CameraClearFlags.SolidColor;
                cam.transform.position = new Vector3(-1,.5f,-2); cam.cullingMask = 1 << 30; cam.targetTexture = target;
                model.SetActive(true);
                foreach (var r in model.GetComponentsInChildren<MeshRenderer>()) r.gameObject.layer = 30;
                cam.Render(); RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, 128, 64), 0, 0);
                Color top = pixels.GetPixel(120, 12), bottom = pixels.GetPixel(120, 48), plain = pixels.GetPixel(56, 12);
                float expected = Mathf.LinearToGammaSpace(.25f);
                Verify(Mathf.Abs(top.g - expected) < .015f && top.r < .01f && top.b < .01f &&
                    Mathf.Abs(bottom.r - .5f) < .015f && bottom.g < .01f && bottom.b < .01f &&
                    Mathf.Abs(plain.b - expected) < .015f && plain.r < .01f && plain.g < .01f,
                    $"emission pixels top={top}, bottom={bottom}, factor={plain}");
                Debug.Log($"[ProSek rig] PASS emission texture, UV, strength, factor-only and alpha: {top} {bottom} {plain}");
            }
            finally
            {
                cam.targetTexture = null; RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target);
                Free(pixels); Free(cam.gameObject); ModelFormatImport.Release(model);
            }
            foreach (string invalid in new[] { json.Replace("0.125", "1.125"), json.Replace("\"index\":0", "\"index\":2"),
                json.Replace("\"emissiveStrength\":2", "\"emissiveStrength\":-1") })
            {
                Verify(invalid != json, "emission mutation");
                Write(invalid);
                Reject("emission data", () => ModelFormatImport.Release(ModelFormatImport.Load(path)));
            }
        }

        internal static void CheckRigFormats()
        {
            CheckPrecision();
            CheckInvalid();
            string folder = Path.Combine(Application.temporaryCachePath, "prosek-rig-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            GameObject glb = null, vrm = null, actor = null;
            try
            {
                CheckEmission(folder);
                string file = Path.Combine(folder, "rig.glb"), pick = Path.Combine(folder, "rig.vrm");
                File.WriteAllBytes(file, Fixture()); File.Copy(file, pick);
                glb = ModelFormatImport.Load(file); glb.SetActive(true);
                CheckMesh(glb);
                vrm = new ModelCast.Pick { Root = folder, Key = "rig.vrm" }.Load(null);
                vrm.SetActive(true); CheckMesh(vrm);
                var skin = vrm.GetComponentInChildren<SkinnedMeshRenderer>();
                CheckPmx(folder, vrm, skin);
                actor = new GameObject("Actor");
                vrm.transform.SetParent(actor.transform, false); glb.transform.SetParent(actor.transform, false);
                glb.SetActive(false);
                CheckPmx(folder, actor, skin); // dormant rig must not override the active one
                glb.SetActive(true);
                var both = new Dictionary<Transform, int> { [glb.transform] = 1, [vrm.transform] = 2 };
                Verify(PmxHumanoid.Encode(actor, both, t => 0) == "", "ambiguous multi-rig metadata");
                // A third attribute set must be decoded, not just tolerated. VRM 0
                // reflects the other axis and uses a list rather than a role object.
                string legacy = Json.Substring(0, Json.IndexOf("'extensions':", StringComparison.Ordinal))
                    .Replace("'WEIGHTS_1':7", "'WEIGHTS_1':7,'JOINTS_2':6,'WEIGHTS_2':8") +
                    "'extensions':{'VRM':{'humanoid':{'humanBones':[{'bone':'hips','node':1}]}}}}";
                File.WriteAllBytes(pick, Fixture(legacy));
                var old = PmxVrmImport.LoadVrm(pick, null);
                try
                {
                    var renderer = old.GetComponentInChildren<SkinnedMeshRenderer>(true);
                    var delta = new Vector3[6];
                    renderer.sharedMesh.GetBlendShapeFrameVertices(0, 0, delta, null, null);
                    Verify(renderer.sharedMesh.GetBonesPerVertex()[0] == 6 && PmxVrmImport.Bones(old)["hips"] == renderer.bones[0] &&
                        delta[0] == new Vector3(.25f,.5f,-.75f), "third skin set and VRM 0.x basis");
                }
                finally { ModelFormatImport.Release(old); }
                // The sparse POSITION entry at vertex zero is otherwise all zero.
                byte[] tinyFile = Fixture();
                int entry = tinyFile.Length - 256 + 112;
                Array.Clear(tinyFile, entry, 12);
                BitConverter.GetBytes(1e-7f).CopyTo(tinyFile, entry);
                File.WriteAllBytes(file, tinyFile);
                var tiny = ModelFormatImport.Load(file);
                try
                {
                    using (var w = new BinaryWriter(File.Create(Path.Combine(folder, "tiny.pmx")))) new MmdExport(tiny).WritePmx(w);
                    var tinyPmx = PmxVrmImport.LoadPmx(Path.Combine(folder, "tiny.pmx"), null);
                    try
                    {
                        foreach (var item in new[] { tiny, tinyPmx })
                        {
                            var mesh = item.GetComponentInChildren<SkinnedMeshRenderer>(true).sharedMesh;
                            var read = new Vector3[mesh.vertexCount];
                            mesh.GetBlendShapeFrameVertices(0, 0, read, null, null);
                            Verify(Mathf.Abs(read[0].x + 1e-7f) < 1e-13f, "tiny sparse GLB to PMX round trip");
                        }
                    }
                    finally { ModelFormatImport.Release(tinyPmx); }
                }
                finally { ModelFormatImport.Release(tiny); }
                File.WriteAllBytes(pick, Fixture(offset: 196, patch: 6));
                Reject("direct VRM joint", () => ModelFormatImport.Release(PmxVrmImport.LoadVrm(pick, null)));
                Debug.Log("[ProSek rig] PASS sparse morphs, variable skinning, PMX roles and VMD names; quality=" + QualitySettings.skinWeights);
            }
            finally
            {
                if (glb) ModelFormatImport.Release(glb);
                if (vrm) ModelFormatImport.Release(vrm);
                if (actor) Free(actor);
                Directory.Delete(folder, true);
            }
        }

        // Opt-in standalone smoke check for a user's local skinned model. No output assets.
        internal static void CheckLocal(string input)
        {
            string path = Path.GetFullPath(input);
            Verify(!path.Replace('/', '\\').StartsWith("\\\\", StringComparison.Ordinal), "expected local file");
            bool vrm = Path.GetExtension(path).Equals(".vrm", StringComparison.OrdinalIgnoreCase);
            Verify(vrm || Path.GetExtension(path).Equals(".glb", StringComparison.OrdinalIgnoreCase), "expected local GLB or VRM");
            var root = vrm ? new ModelCast.Pick { Root = Path.GetDirectoryName(path), Key = Path.GetFileName(path) }.Load(null) : ModelFormatImport.Load(path);
            try
            {
                int vertices = 0, extra = 0, shapes = 0;
                foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var mesh = skin.sharedMesh;
                    shapes += mesh.blendShapeCount;
                    var bones = skin.bones;
                    if (bones.Length == 0) continue;
                    var counts = mesh.GetBonesPerVertex(); var weights = mesh.GetAllBoneWeights();
                    Verify(counts.Length == mesh.vertexCount && mesh.bindposes.Length == bones.Length, "skin dimensions");
                    vertices += mesh.vertexCount;
                    int cursor = 0;
                    foreach (byte count in counts)
                    {
                        if (count > 4) ++extra;
                        float sum = 0;
                        for (int i = 0; i < count; ++i)
                        {
                            var weight = weights[cursor++];
                            Verify(weight.weight >= 0 && (uint)weight.boneIndex < bones.Length && bones[weight.boneIndex], "bone binding");
                            sum += weight.weight;
                        }
                        Verify(Mathf.Abs(1 - sum) < .001f, "weight sum");
                    }
                    Verify(cursor == weights.Length, "weight count");
                }
                Verify(vertices > 0, "missing skin");
                var animation = root.GetComponent<ModelFormatAnimation>();
                if (animation) { animation.Seek(animation.Duration * .5f); animation.Seek(0); }
                var materials = root.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m).Distinct().ToArray();
                int emissive = materials.Count(m => m.HasProperty("_EmissionFactor") && m.GetVector("_EmissionFactor").sqrMagnitude > 0);
                int maps = materials.Count(m => m.HasProperty("_EmissionMap") && m.GetTexture("_EmissionMap"));
                Debug.Log($"[ProSek rig] PASS {Path.GetFileName(path)} vertices={vertices} over4={extra} morphs={shapes} roles={PmxVrmImport.Bones(root)?.Count ?? 0} clips={animation?.Count ?? 0} emissive={emissive} maps={maps}");
            }
            finally { ModelFormatImport.Release(root); }
        }
    }
}
