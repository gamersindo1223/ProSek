using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    // Each Load owns its resources. Instantiate shares assets, not ownership.
    internal sealed class GmdlAssets : MonoBehaviour
    {
        [NonSerialized] internal readonly List<Object> Owned = new List<Object>();

        internal static void Free(Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        internal void Release()
        {
            foreach (var obj in Owned) Free(obj);
            Owned.Clear();
        }

        void OnDestroy() => Release();
    }

    // GMDL v1. Reader limits and channel layout adapted from UmaViewer ExternalModels.
    internal static class GmdlImport
    {
        public static string Title(string path) => Title(path, out _);

        public static string Title(string path, out string id)
        {
            id = null;
            using var folder = new GmdlFolder(Path.GetDirectoryName(path));
            var doc = Json(folder, "model.json");
            if (IsChibi(doc)) return null;
            string game = doc["game"].AsString();
            if (game is not ("starrail" or "zzz" or "wutheringwaves" or "silverpalace" or "genshin")) return null;
            Require(doc["formatVersion"].AsInt() == 1 && File.Exists(Path.Combine(folder.Root, "skeleton.json")),
                "Unsupported or incomplete GMDL package.");
            ReadMaterials(folder, game);
            id = doc["id"].AsString();
            return game + " / " + Name(doc);
        }

        static bool IsChibi(JsonVal model) => model["isChibi"].AsBool() || model["isMini"].AsBool() ||
            ModelCast.IsChibi(model["category"].AsString()) || ModelCast.IsChibi(model["modelType"].AsString()) ||
            ModelCast.IsChibi(model["id"].AsString()) || ModelCast.IsChibi(model["name"].AsString()) ||
            ModelCast.IsChibi(model["sourcePath"].AsString());

        static JsonVal ReadMaterials(GmdlFolder folder, string game)
        {
            var materials = Json(folder, "materials.json");
            if (materials.Type == JsonVal.Kind.Object) materials = materials["materials"];
            ArraySize(materials, 1, 128);
            // A failed export can leave a textured accessory but a blank body and face.
            // Allow a minor auxiliary DefaultMaterial (e.g. eye-shadow overlay) if real character materials have textures.
            if (game == "starrail")
            {
                bool hasDefault = false;
                int texturedCharacterMats = 0;
                foreach (var mat in materials.ArrVal)
                {
                    string mn = mat["name"].AsString() ?? "";
                    int texCnt = mat["textures"].Count;
                    if (mn == "DefaultMaterial" && texCnt == 0) hasDefault = true;
                    else if (texCnt > 0)
                    {
                        string sc = mat["shaderClass"].AsString() ?? "";
                        if (sc is "character_body" or "character_face" or "character_hair" ||
                            mn.IndexOf("_Body", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            mn.IndexOf("_Face", StringComparison.OrdinalIgnoreCase) >= 0)
                            texturedCharacterMats++;
                    }
                }
                Require(!hasDefault || texturedCharacterMats >= 2, "Incomplete character materials.");
            }
            return materials;
        }

        public static GameObject Load(string path, Transform parent, bool portrait = false)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Expected a GMDL directory or model.json.", nameof(path));
            if (string.Equals(Path.GetFileName(path), "model.json", StringComparison.OrdinalIgnoreCase))
                path = Path.GetDirectoryName(path);
            using var input = new GmdlFolder(path);
            var model = Json(input, "model.json");
            Require(!IsChibi(model), ModelCast.ChibiError);
            string game = model["game"].AsString();
            Require(model["formatVersion"].AsInt() == 1 && game is "starrail" or "zzz" or "wutheringwaves" or "silverpalace" or "genshin",
                "Unsupported GMDL game or version.");
            var root = new GameObject(Name(model));
            GmdlAssets owner = null;
            try
            {
                // Activate the owner once even if the supplied parent is inactive (OnDestroy).
                owner = root.AddComponent<GmdlAssets>();
                root.SetActive(false);
                Build(input, model, game, owner, portrait);
                root.transform.SetParent(parent, false);
                root.SetActive(true);
                return root;
            }
            catch
            {
                if (owner) owner.Release();
                GmdlAssets.Free(root);
                throw;
            }
        }

        static void Build(GmdlFolder input, JsonVal model, string game, GmdlAssets owner, bool portrait)
        {
            Require(model["skeletonFile"].AsString() == "skeleton.json" && model["materialsFile"].AsString() == "materials.json",
                "Unexpected GMDL metadata paths.");
            var meshes = model["meshes"];
            ArraySize(meshes, 1, 32);
            var bones = Json(input, "skeleton.json")["bones"];
            ArraySize(bones, 0, 1024);
            var materials = ReadMaterials(input, game);
            Transform root = owner.transform;
            var boneTransforms = new Transform[bones.Count];
            var bindPoses = new Matrix4x4[bones.Count];
            var depths = new int[bones.Count];
            // Nonuniform correctives and prop tips (Yi Xuan, Linnai) cannot compound on a leaf.
            var parents = new HashSet<int>();
            for (int i = 0; i < bones.Count; i++) parents.Add(bones[i]["parentIndex"].AsInt(-2));
            var skeleton = new GameObject("Skeleton").transform;
            skeleton.SetParent(root, false);
            for (int i = 0; i < bones.Count; i++)
            {
                var bj = bones[i];
                int parent = bj["parentIndex"].AsInt(-2);
                Require(bj["index"].AsInt(-1) == i && parent >= -1 && parent < i, "Invalid bone order or cycle.");
                depths[i] = parent < 0 ? 1 : depths[parent] + 1;
                Require(depths[i] <= 64, "Deep skeleton.");
                var lp = Components(bj["localPosition"], 3);
                var lr = Components(bj["localRotation"], 4);
                var ls = Components(bj["localScale"], 3);
                var bp = Components(bj["bindPose"], 16);
                var rotation = new Quaternion(lr[0], lr[1], lr[2], lr[3]);
                Require(Math.Abs(Quaternion.Dot(rotation, rotation) - 1f) < 0.01f, "Invalid rest rotation.");
                bool leaf = parent >= 0 && !parents.Contains(i);
                string boneName = Name(bj);
                // Genshin AO_Bip001* / HitObject* and Star Rail Effect* / Eff_* VFX anchor leaves can carry wide non-unit scales.
                // WuWa's stowed gourd uses a 0.4 scale on its decorative prop tip.
                bool helperLeaf = leaf && (
                    (portrait && game == "wutheringwaves" && boneName.StartsWith("HuluProp", StringComparison.Ordinal)) ||
                    (game == "genshin" && (boneName.StartsWith("AO_", StringComparison.Ordinal) || boneName.StartsWith("HitObject", StringComparison.Ordinal))) ||
                    (game == "starrail" && (boneName.StartsWith("Effect", StringComparison.OrdinalIgnoreCase) || boneName.StartsWith("Eff_", StringComparison.OrdinalIgnoreCase) || boneName.StartsWith("VFX", StringComparison.OrdinalIgnoreCase) || boneName.StartsWith("FX_", StringComparison.OrdinalIgnoreCase))));
                float minScale = helperLeaf ? 0.001f : (leaf ? 0.5f : 0.8f);
                float maxScale = helperLeaf ? 10f : (leaf ? 2f : 1.2f);
                foreach (float scale in ls)
                    if (!(Math.Abs(scale) >= minScale && Math.Abs(scale) <= maxScale))
                        throw new InvalidDataException($"Unexpected GMDL rest scale {scale} on {boneName}.");
                var bone = boneTransforms[i] = new GameObject(boneName).transform;
                bone.SetParent(parent < 0 ? skeleton : boneTransforms[parent], false);
                bone.localPosition = new Vector3(lp[0], lp[1], lp[2]);
                bone.localRotation = rotation.normalized;
                bone.localScale = new Vector3(ls[0], ls[1], ls[2]);
                for (int k = 0; k < 16; k++) bindPoses[i][k / 4, k % 4] = bp[k];
            }

            var bound = BindMaterials(input, materials, game, owner);
            var budget = new MeshBudget();
            for (int i = 0; i < meshes.Count; i++)
            {
                var mj = meshes[i];
                string mName = Name(mj);
                string bin = $"meshes/{i}.bin";
                Require(mj["binFile"].AsString() == bin, "Unexpected mesh path.");
                var subs = mj["submeshes"];
                ArraySize(subs, 1, 64);
                var subMats = new Material[subs.Count];
                for (int si = 0; si < subs.Count; si++)
                {
                    int index = subs[si]["materialIndex"].AsInt(-1);
                    Require(index >= 0 && index < bound.Length, "Invalid submesh material.");
                    subMats[si] = bound[index];
                }
                var uMesh = ReadGmdlMesh(input.Read(bin, 32 << 20), mName, mj, game, boneTransforms.Length, budget, owner, portrait, out bool hasSkin);
                // Hide Genshin combat/VFX helper meshes (untextured EffectMesh, EyeStar overlays, stowed Flycloak/SkillObj).
                bool hideMesh = game == "genshin" && (
                    string.Equals(mName, "EffectMesh", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(mName, "EyeStar", StringComparison.OrdinalIgnoreCase) ||
                    mName.StartsWith("Flycloak", StringComparison.OrdinalIgnoreCase) ||
                    mName.StartsWith("SkillObj_", StringComparison.OrdinalIgnoreCase));
                var partGo = new GameObject(mName);
                partGo.transform.SetParent(root, false);
                if (hasSkin)
                {
                    int rootIdx = mj["rootBoneIndex"].AsInt(-1);
                    Require(rootIdx >= 0 && rootIdx < boneTransforms.Length, "Invalid skin root.");
                    uMesh.bindposes = bindPoses;
                    var smr = partGo.AddComponent<SkinnedMeshRenderer>();
                    smr.sharedMesh = uMesh;
                    smr.bones = boneTransforms;
                    smr.rootBone = boneTransforms[rootIdx];
                    smr.sharedMaterials = subMats;
                    smr.updateWhenOffscreen = true;
                    if (hideMesh) smr.enabled = false;
                }
                else
                {
                    partGo.AddComponent<MeshFilter>().sharedMesh = uMesh;
                    var mr = partGo.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = subMats;
                    if (hideMesh) mr.enabled = false;
                }
            }
        }

        static float[] Components(JsonVal array, int count)
        {
            ArraySize(array, count, count);
            for (int i = 0; i < count; i++)
                Require(array[i].Type == JsonVal.Kind.Number && Math.Abs(array[i].NumVal) <= 10000, "Invalid bone data.");
            return array.AsFloatArray();
        }

        public static Dictionary<string, Transform> Bones(GameObject model)
        {
            var result = new Dictionary<string, Transform>(StringComparer.Ordinal);
            var skeleton = model ? model.transform.Find("Skeleton") : null;
            if (!skeleton) return result;
            var lookup = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in skeleton.GetComponentsInChildren<Transform>(true))
            {
                string name = t.name.Replace(" ", ""); // Bip001 spacing differs between ZZZ and WuWa.
                lookup[name] = lookup.ContainsKey(name) ? null : t;
            }
            void Add(string key, string target)
            {
                if (lookup.TryGetValue(target, out var bone) && bone) result.Add(key, bone);
            }
            bool rail = lookup.ContainsKey("Root_M"), silver = lookup.ContainsKey("pelvis");
            string[] torso = { "Hips", "Spine", "Chest", "UpperChest", "Neck", "Head" };
            string[] names = rail ? new[] { "Root_M", "Spine1_M", "Spine2_M", "Chest_M", "Neck_M", "Head_M" }
                : silver ? new[] { "pelvis", "spine_01", "spine_02", "spine_03", "neck_01", "head" }
                : new[] { "Bip001Pelvis", "Bip001Spine", "Bip001Spine1", "Bip001Spine2", "Bip001Neck", "Bip001Head" };
            for (int i = 0; i < torso.Length; i++) Add(torso[i], names[i]);
            if (silver) Add("Jaw", "jaw_01");
            string[] limbs = { "Shoulder", "UpperArm", "LowerArm", "Hand", "UpperLeg", "LowerLeg", "Foot", "Toes" };
            names = rail ? new[] { "Scapula", "Shoulder", "Elbow", "Wrist", "Hip", "Knee", "Ankle", "Toes" }
                : silver ? new[] { "clavicle", "upperarm", "lowerarm", "hand", "thigh", "calf", "foot", "ball" }
                : new[] { "Clavicle", "UpperArm", "Forearm", "Hand", "Thigh", "Calf", "Foot", "Toe0" };
            string[] fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
            string[] joints = { "Proximal", "Intermediate", "Distal" };
            foreach (string side in new[] { "Left", "Right" })
            {
                char s = side[0];
                for (int i = 0; i < limbs.Length; i++)
                    Add(side + limbs[i], rail || silver ? names[i] + "_" + s : "Bip001" + s + names[i]);
                Add(side + "Eye", rail ? "eye_" + s : silver ? "eyeBall_" + s : "Bdy_" + s + "_Eye");
                for (int f = 0; f < fingers.Length; f++)
                for (int j = 0; j < joints.Length; j++)
                {
                    string finger = f == 4 ? "Pinky" : fingers[f];
                    string target = rail ? $"{finger}Finger{j + 1}_{s}" : silver ? $"{finger}_0{j + 1}_{s}"
                        : $"Bip001{s}Finger{f}" + (j == 0 ? "" : j.ToString());
                    Add(side + fingers[f] + joints[j], target);
                }
            }
            return result;
        }

        sealed class MeshBudget
        {
            internal int VerticesLeft = 200000, IndicesLeft = 900000, DeltasLeft = 500000;
            internal int ShapeVerticesLeft = 12000000, ShapeCount;
        }

        static JsonVal Json(GmdlFolder input, string file) =>
            JsonVal.Parse(JsonVal.Utf8.GetString(input.Read(file, 2 << 20)));

        static string Name(JsonVal item)
        {
            string name = item["name"].AsString();
            Require(name.Length > 0 && name.Length <= 128 && !Array.Exists(name.ToCharArray(), char.IsControl), "Invalid model name.");
            return name;
        }

        static void ArraySize(JsonVal array, int min, int max)
        {
            Require(array.Type == JsonVal.Kind.Array && array.Count >= min && array.Count <= max, "Invalid GMDL array size.");
        }

        static float Scalar(BinaryReader br)
        {
            float value = br.ReadSingle();
            Require(Math.Abs(value) <= 100000f, "Invalid vertex component.");
            return value;
        }

        static Mesh ReadGmdlMesh(byte[] bytes, string name, JsonVal mj, string game, int boneCount,
            MeshBudget budget, GmdlAssets owner, bool portrait, out bool hasSkin)
        {
            using (var fs = new MemoryStream(bytes, false))
            using (var br = new BinaryReader(fs, JsonVal.Utf8))
            {
                Require(br.ReadUInt32() == 0x4c444d47 && br.ReadUInt32() == 1, "Unexpected GMDL header.");
                int vCount = br.ReadInt32(), iCount = br.ReadInt32(), uvChannels = br.ReadInt32();
                uint flags = br.ReadUInt32();
                int bsCount = br.ReadInt32();
                Require(br.ReadUInt32() == 0 && flags <= 15 && vCount > 0 && vCount <= budget.VerticesLeft &&
                    iCount > 0 && iCount <= budget.IndicesLeft && iCount % 3 == 0 && uvChannels >= 1 && uvChannels <= (portrait ? 8 : 4) &&
                    bsCount >= 0 && bsCount <= 256 && (portrait || vCount * bsCount <= budget.ShapeVerticesLeft) &&
                    bsCount + budget.ShapeCount <= 512, "Invalid or oversized GMDL mesh.");
                budget.VerticesLeft -= vCount;
                budget.IndicesLeft -= iCount;
                if (!portrait) budget.ShapeVerticesLeft -= vCount * bsCount;
                budget.ShapeCount += bsCount;
                bool hasNormals = (flags & 1u) != 0;
                bool hasTangents = (flags & 2u) != 0;
                bool hasColors = (flags & 4u) != 0;
                hasSkin = (flags & 8u) != 0;
                Require(mj["vertexCount"].AsInt() == vCount && mj["indexCount"].AsInt(iCount) == iCount &&
                    mj["uvChannels"].AsInt() == uvChannels && mj["hasSkin"].Type == JsonVal.Kind.Bool &&
                    mj["hasSkin"].BoolVal == hasSkin && (!hasSkin || boneCount > 0) &&
                    mj["hasNormals"].AsBool() == hasNormals && mj["hasColors"].AsBool() == hasColors &&
                    mj["hasTangents"].AsBool() == hasTangents, "GMDL mesh metadata mismatch.");
                ArraySize(mj["blendShapes"], bsCount, bsCount);
                int stride = 12 + (hasNormals ? 12 : 0) + (hasTangents ? 16 : 0) + 8 * uvChannels + (hasColors ? 4 : 0) + (hasSkin ? 24 : 0);
                Require(bytes.Length >= 32 + stride * vCount + iCount * 4, "Truncated mesh.");
                var mesh = new Mesh();
                owner.Owned.Add(mesh);
                mesh.name = name;
                mesh.indexFormat = (vCount > 65535) ? IndexFormat.UInt32 : IndexFormat.UInt16;

                var verts = new Vector3[vCount];
                for (int i = 0; i < vCount; i++)
                    verts[i] = new Vector3(Scalar(br), Scalar(br), Scalar(br));
                mesh.vertices = verts;

                if (hasNormals)
                {
                    var norms = new Vector3[vCount];
                    for (int i = 0; i < vCount; i++)
                        norms[i] = new Vector3(Scalar(br), Scalar(br), Scalar(br));
                    mesh.normals = norms;
                }

                if (hasTangents)
                {
                    var tans = new Vector4[vCount];
                    for (int i = 0; i < vCount; i++)
                        tans[i] = new Vector4(Scalar(br), Scalar(br), Scalar(br), Scalar(br));
                    mesh.tangents = tans;
                }

                for (int ch = 0; ch < uvChannels; ch++)
                {
                    var uvs = new List<Vector2>(vCount);
                    for (int i = 0; i < vCount; i++)
                        uvs.Add(new Vector2(Scalar(br), Scalar(br)));
                    if (!portrait || ch == 0) mesh.SetUVs(ch, uvs);
                }

                if (hasColors)
                {
                    var cols = new Color32[vCount];
                    byte[] rawC = br.ReadBytes(vCount * 4);
                    for (int i = 0; i < vCount; i++)
                    {
                        int o = i * 4;
                        cols[i] = new Color32(rawC[o], rawC[o + 1], rawC[o + 2], rawC[o + 3]);
                    }
                    mesh.colors32 = cols;
                }

                if (hasSkin)
                {
                    var bIdx = new ushort[vCount * 4];
                    byte[] rawIdx = br.ReadBytes(vCount * 8);
                    Buffer.BlockCopy(rawIdx, 0, bIdx, 0, rawIdx.Length);

                    var bW = new float[vCount * 4];
                    byte[] rawW = br.ReadBytes(vCount * 16);
                    Buffer.BlockCopy(rawW, 0, bW, 0, rawW.Length);

                    for (int i = 0; i < bIdx.Length; i++)
                        Require(bIdx[i] < boneCount && bW[i] >= 0 && bW[i] <= 1, "Invalid bone index or weight.");
                    var weights = new BoneWeight[vCount];
                    for (int i = 0; i < vCount; i++)
                    {
                        int o = i * 4;
                        Require(Math.Abs(bW[o] + bW[o + 1] + bW[o + 2] + bW[o + 3] - 1f) < 0.001f, "Unnormalized skin weights.");
                        weights[i] = new BoneWeight
                        {
                            boneIndex0 = bIdx[o],
                            boneIndex1 = bIdx[o + 1],
                            boneIndex2 = bIdx[o + 2],
                            boneIndex3 = bIdx[o + 3],
                            weight0 = bW[o],
                            weight1 = bW[o + 1],
                            weight2 = bW[o + 2],
                            weight3 = bW[o + 3],
                        };
                    }
                    mesh.boneWeights = weights;
                }

                var allIndices = new int[iCount];
                byte[] rawTris = br.ReadBytes(iCount * 4);
                Buffer.BlockCopy(rawTris, 0, allIndices, 0, rawTris.Length);
                foreach (int index in allIndices) Require((uint)index < (uint)vCount, "Invalid triangle vertex.");
                JsonVal subs = mj["submeshes"];
                mesh.subMeshCount = subs.Count;
                int cursor = 0;
                for (int si = 0; si < subs.Count; si++)
                {
                    int off = subs[si]["indexOffset"].AsInt(-1), cnt = subs[si]["indexCount"].AsInt();
                    Require(off == cursor && cnt > 0 && cnt % 3 == 0 && cnt <= iCount - cursor, "Invalid submesh range.");
                    mesh.SetTriangles(allIndices, off, cnt, si, false);
                    cursor += cnt;
                }
                Require(cursor == iCount, "Unused indices.");
                if (!hasNormals) mesh.RecalculateNormals();
                if (!hasTangents) mesh.RecalculateTangents();

                // A bind-pose preview never animates. Validate the sparse stream without
                // allocating or expanding any dense blendshape frames for that path.
                if (bsCount > 0)
                {
                    var dPos = portrait ? null : new Vector3[vCount];
                    var dNrm = portrait ? null : new Vector3[vCount];
                    var usedNames = new HashSet<string>(StringComparer.Ordinal);
                    for (int s = 0; s < bsCount; s++)
                    {
                        var meta = mj["blendShapes"][s];
                        long begin = fs.Position;
                        int nameLen = br.ReadInt32();
                        Require(nameLen > 0 && nameLen <= 512, "Invalid blendshape name length.");
                        string bsName = JsonVal.Utf8.GetString(br.ReadBytes(nameLen));
                        int sparseCount = br.ReadInt32();
                        // The shared Unity writer records each shape start; the Unreal readers record the first delta.
                        Require(bsName == Name(meta) && usedNames.Add(bsName) && sparseCount >= 0 && sparseCount <= vCount &&
                            sparseCount <= budget.DeltasLeft && sparseCount == meta["deltaCount"].AsInt(-1) &&
                            meta["deltaOffset"].AsInt(-1) == (game is "starrail" or "zzz" or "genshin" ? begin : fs.Position) &&
                            28 * sparseCount <= fs.Length - fs.Position, "Invalid blendshape data.");
                        budget.DeltasLeft -= sparseCount;
                        if (!portrait)
                        {
                            Array.Clear(dPos, 0, vCount);
                            Array.Clear(dNrm, 0, vCount);
                        }
                        for (int k = 0; k < sparseCount; k++)
                        {
                            int vi = (int)br.ReadUInt32();
                            float dx = Scalar(br), dy = Scalar(br), dz = Scalar(br);
                            float dnx = Scalar(br), dny = Scalar(br), dnz = Scalar(br);
                            Require((uint)vi < (uint)vCount, "Invalid blendshape vertex.");
                            if (portrait) continue;
                            dPos[vi] = new Vector3(dx, dy, dz);
                            dNrm[vi] = new Vector3(dnx, dny, dnz);
                        }
                        if (!portrait) mesh.AddBlendShapeFrame(bsName, 100f, dPos, dNrm, null);
                    }
                }

                Require(fs.Position == fs.Length, "Trailing GMDL data.");
                mesh.RecalculateBounds();
                return mesh;
            }
        }

        static readonly string[] AlbedoSlots = { "_MainTex", "MainTex", "BaseMap", "BaseColor", "BaseCol", "BaseColTex", "BaseDiffTexture", "D" };

        static Material[] BindMaterials(GmdlFolder input, JsonVal list, string game, GmdlAssets owner)
        {
            var shader = Resources.Load<Shader>("ProSekGmdl");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Missing or unsupported ProSekGmdl shader.");
            var result = new Material[list.Count];
            var textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            int pixels = 48 << 20;
            Texture2D Texture(JsonVal map, bool data = false)
            {
                string file = map["file"].AsString();
                bool linear = data || (game != "zzz" && !map["srgb"].AsBool(true));
                string key = linear ? "linear:" + file : file;
                if (textures.TryGetValue(key, out var cached)) return cached;
                Require(textures.Count < 128, "Too many GMDL textures.");
                byte[] png = input.Read(file, 16 << 20);
                pixels -= PngPixels(png);
                Require(pixels >= 0, "GMDL texture budget exceeded.");
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
                owner.Owned.Add(tex);
                tex.name = Path.GetFileNameWithoutExtension(file);
                Require(tex.LoadImage(png, true), "Invalid PNG: " + file);
                return textures[key] = tex;
            }

            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                Require(item["index"].AsInt(i) == i, "Invalid material index.");
                var maps = item["textures"];
                Require(maps.Type == JsonVal.Kind.Object && maps.Count <= 64, "Invalid texture table.");
                var albedo = JsonVal.Null;
                foreach (var map in maps.ObjVal.Values)
                {
                    string file = map["file"].AsString();
                    Require(file.Length > 13 && file.Length <= 160 && file.StartsWith("textures/", StringComparison.Ordinal) &&
                        file.EndsWith(".png", StringComparison.Ordinal) && file.IndexOf('/', 9) < 0, "Invalid texture reference.");
                    GmdlFolder.Segment(file.Substring(9));
                    if (albedo.IsNull && map["role"].AsString() is "diffuse" or "albedo") albedo = map;
                }
                foreach (string slot in AlbedoSlots)
                    if (!maps[slot].IsNull) { albedo = maps[slot]; break; }

                var mat = result[i] = new Material(shader);
                owner.Owned.Add(mat);
                mat.name = Name(item);
                var f = item["floats"];
                var v = item["vectors"];
                var sw = item["switches"];
                string kind = item["shaderClass"].AsString();
                string source = item["gameShader"].AsString();
                string mode = item["blendMode"].AsString("Opaque");
                bool masked = mode is "Cutout" or "BLEND_Masked";
                bool eye = kind == "character_eye" || source.EndsWith("StandardEye", StringComparison.Ordinal);
                bool face = kind == "character_face" || source.EndsWith("StandardFace", StringComparison.Ordinal);
                bool helperSurface = kind is "character_stencil_mask" or "character_outline" ||
                    source is "M_WriteStencil" or "M_FaceShadowMesh" or "M_Empty";
                float cutoff = item["opacityMaskClipValue"].AsFloat(.5f);
                void Tint(string property, JsonVal vector)
                {
                    if (vector.IsNull) return;
                    var a = Components(vector, 4);
                    mat.SetColor(property, new Color(a[0], a[1], a[2], a[3]));
                }
                mat.SetFloat("_IsFace", face ? 1f : 0f);
                if (eye) mat.SetFloat("_Shadows", 0);
                if (game == "zzz")
                {
                    Tint("_Color", v["_Color"]);
                    Tint("_ShadowColor", v["_ShadowColor"]);
                    mat.SetFloat("_Width", .5f * Mathf.Clamp01(f["_SoftLightWidth"].AsFloat(.1f)));
                    if (!eye && !maps["_LightTex"].IsNull)
                    {
                        mat.SetTexture("_LightMap", Texture(maps["_LightTex"], true));
                        mat.SetFloat("_LightMode", source.EndsWith("StandardFace", StringComparison.Ordinal) ? 2 : 1);
                    }
                }
                else if (game == "genshin")
                {
                    if (albedo.IsNull && !maps["_BaseTex"].IsNull) albedo = maps["_BaseTex"];
                    Tint("_Color", !v["_MainTexTintColor"].IsNull ? v["_MainTexTintColor"] : v["_Color"]);
                    if (!f["_MainTexAlphaUse"].IsNull)
                        masked = Mathf.RoundToInt(f["_MainTexAlphaUse"].AsFloat()) == 1;
                    if (masked)
                        cutoff = f["_MainTexAlphaCutoff"].AsFloat(f["_Cutoff"].AsFloat(cutoff > 0 ? cutoff : 0.5f));
                    else
                        cutoff = 0f;

                    var sdf = !maps["_FaceSdfMap"].IsNull ? maps["_FaceSdfMap"] : maps["_FaceMapTex"];
                    if (eye)
                    {
                        mat.SetFloat("_LightMode", 0);
                    }
                    else if (!sdf.IsNull)
                    {
                        mat.SetTexture("_FaceSdf", Texture(sdf, true));
                        mat.SetFloat("_LightMode", 3);
                        mat.SetFloat("_Width", 0.04f);
                        if (!maps["_LightMapTex"].IsNull)
                            mat.SetTexture("_LightMap", Texture(maps["_LightMapTex"], true));
                        if (!maps["_EyeMask"].IsNull)
                            mat.SetTexture("_EyeMask", Texture(maps["_EyeMask"], true));
                        var sh = v["_FirstShadowMultColor"];
                        if (!sh.IsNull && Mathf.Max(sh[0].AsFloat(), Mathf.Max(sh[1].AsFloat(), sh[2].AsFloat())) > 0.05f)
                            Tint("_ShadowColor", sh);
                    }
                    else
                    {
                        mat.SetFloat("_Threshold", Mathf.Clamp(f["_LightArea"].AsFloat(0.5f), 0.05f, 0.95f));
                        float rampW = Mathf.Clamp(f["_ShadowRampWidth"].AsFloat(f["_ShadowTransitionRange"].AsFloat(0.1f)), 0.05f, 1f);
                        mat.SetFloat("_Width", 0.05f * rampW);
                        if (!maps["_LightMapTex"].IsNull)
                        {
                            mat.SetTexture("_LightMap", Texture(maps["_LightMapTex"], true));
                            if (f["_UseLightMapColorAO"].IsNull || f["_UseLightMapColorAO"].AsFloat() > 0.5f)
                                mat.SetFloat("_UseLightMapAO", 1f);
                            if (f["_UseVertexColorAO"].AsFloat() > 0.5f)
                                mat.SetFloat("_UseVertexAO", 1f);
                        }
                        bool useRamp = f["_UseShadowRamp"].IsNull || f["_UseShadowRamp"].AsFloat() > 0.5f;
                        if (useRamp && !maps["_PackedShadowRampTex"].IsNull)
                        {
                            var lut = Texture(maps["_PackedShadowRampTex"]);
                            lut.wrapMode = TextureWrapMode.Clamp;
                            mat.SetTexture("_Ramp", lut);
                            mat.SetFloat("_GenshinRamp", 1f);
                            mat.SetFloat("_RampStrength", 1f);
                        }
                        else
                        {
                            var sh = !v["_FirstShadowMultColor"].IsNull ? v["_FirstShadowMultColor"] : v["_ShadowColor"];
                            if (!sh.IsNull && Mathf.Max(sh[0].AsFloat(), Mathf.Max(sh[1].AsFloat(), sh[2].AsFloat())) > 0.05f)
                                Tint("_ShadowColor", sh);
                        }
                    }
                }
                else if (game == "starrail")
                {
                    // Stencil clear has no visible surface. Eye shadow is a separate translucent overlay.
                    if (kind == "character_stencil_mask")
                    {
                        mat.SetFloat("_ColorMask", 0);
                        mat.SetFloat("_ZWrite", 0);
                        mat.SetFloat("_OutlineWidth", 0);
                        continue;
                    }
                    Tint("_Color", v["_Color"].IsNull ? v["_MainColor"] : v["_Color"]);
                    Tint("_BackColor", v["_BackColor"]);
                    Tint("_ShadowColor", v["_ShadowColor"].IsNull ? v["_DarkColor"] : v["_ShadowColor"]);
                    if (source.EndsWith("/CharacterEyeShadow", StringComparison.Ordinal))
                    {
                        Tint("_Color", v["_EyeShadowColor"]);
                        mat.SetFloat("_ShadowOverlay", 1);
                        mat.SetFloat("_Shadows", 1);
                        mode = "Transparent";
                    }
                    cutoff = f["_AlphaTestThreshold"].AsFloat(f["_AlphaCutoff"].AsFloat(cutoff));
                    mat.SetFloat("_Opacity", Mathf.Clamp01(f["_Opaqueness"].AsFloat(f["_Alpha"].AsFloat(1))));
                    mat.SetFloat("_Threshold", Mathf.Clamp01(f["_ShadowRamp"].AsFloat(.5f)));
                    mat.SetFloat("_Width", Mathf.Clamp01(f["_ShadowThreshold"].AsFloat(.02f)));
                    if (kind == "character_face" && !maps["_FaceMap"].IsNull)
                        mat.SetTexture("_EyeMask", Texture(maps["_FaceMap"], true));
                    var ramp = maps["_DiffuseRampMultiTex"].IsNull ? maps["_DiffuseRampTex"] : maps["_DiffuseRampMultiTex"];
                    if (!ramp.IsNull)
                    {
                        var lut = Texture(ramp);
                        mat.SetTexture("_Ramp", lut);
                        mat.SetFloat("_Bands", Mathf.Max(1, lut.height / 2));
                        mat.SetFloat("_RampStrength", 1);
                        if (!maps["_LightMap"].IsNull) mat.SetTexture("_LightMap", Texture(maps["_LightMap"], true));
                    }
                }
                else if (game == "wutheringwaves")
                {
                    Tint("_Color", v["BaseColorTint"].IsNull ? v["BaseColor"] : v["BaseColorTint"]);
                    if (face)
                    {
                        // WuWa face materials use ExtraShadowColor for a subtle reddish subsurface band,
                        // not a full cheek shadow; soften it so anime cheeks stay clean under stage lighting.
                        if (!v["ShadowColor"].IsNull)
                            Tint("_ShadowColor", v["ShadowColor"]);
                        else if (sw["UseExtraShadowColor"].AsBool() && !v["ExtraShadowColor"].IsNull)
                        {
                            var a = Components(v["ExtraShadowColor"], 4);
                            float intensity = Mathf.Clamp01(f["ExtraShadowIntensity"].AsFloat(0.25f));
                            mat.SetColor("_ShadowColor", Color.Lerp(new Color(0.93f, 0.87f, 0.86f, 1f), new Color(a[0], a[1], a[2], 1f), intensity * 0.45f));
                        }
                    }
                    else
                    {
                        Tint("_ShadowColor", sw["UseExtraShadowColor"].AsBool() && !v["ExtraShadowColor"].IsNull ? v["ExtraShadowColor"] : v["ShadowColor"]);
                    }
                    mat.SetFloat("_Opacity", Mathf.Max(0, f["OpacityIntensity"].AsFloat(f["Opacity"].AsFloat(1))));
                    mat.SetFloat("_Threshold", f["ShadowProcess"].AsFloat(.5f));
                    mat.SetFloat("_Width", Mathf.Clamp01(f["ShadowWidth"].AsFloat(.02f)));
                    var band = f["Param"].IsNull ? f["RampIndex"] : f["Param"];
                    if (!eye && sw["UseRampColor"].AsBool() && !maps["Ramp"].IsNull && !band.IsNull &&
                        (!sw["UseOnlySkinRampColor"].AsBool() || kind == "character_face") && f["RampInt"].AsFloat() > 0)
                    {
                        mat.SetTexture("_Ramp", Texture(maps["Ramp"]));
                        mat.SetFloat("_RampStrength", Mathf.Clamp01(f["RampInt"].AsFloat()));
                        mat.SetFloat("_RampRow", .9f - .2f * Mathf.Clamp(Mathf.Floor(band.AsFloat() + .5f), 0, 4));
                        mat.SetFloat("_RampOffset", f["RampPosition"].AsFloat(.5f) - .5f);
                    }
                }
                else // Silver Palace
                {
                    Tint("_Color", v["BaseMap Color"]);
                    Tint("_BackColor", v["BaseMap Color_Backface"]);
                    string opacity = masked ? "Opacity Masked Value" : "Opacity Translucent Value";
                    mat.SetFloat("_Opacity", Mathf.Clamp01(f["Opacity"].AsFloat(f[opacity].AsFloat(1))));
                    if (eye && mode == "BLEND_Translucent" && !maps["MatcapMap"].IsNull)
                    {
                        albedo = maps["MatcapMap"];
                        mat.SetFloat("_ViewUV", 1);
                        Tint("_Color", v["Matcap Color"]);
                        mat.SetFloat("_Intensity", f["Matcap Intensity Light"].AsFloat(1));
                    }
                    if (!eye) mat.SetFloat("_Shadows", Mathf.Clamp01(f["Shadow Intensity"].AsFloat(1)));
                    if (v["ShadowMap Color"][3].AsFloat() > 0) Tint("_ShadowColor", v["ShadowMap Color"]);
                    mat.SetFloat("_Threshold", f["DividingLine Offset"].AsFloat(.5f));
                    mat.SetFloat("_Width", .5f * f["DividingLine Width"].AsFloat(f["DividingLine Width Hard"].AsFloat(f["DividingLine Smooth"].AsFloat(.04f))));
                }
                if (!albedo.IsNull) mat.SetTexture("_MainTex", Texture(albedo));
                string cull = item["cullMode"].AsString();
                bool drawBack = game == "genshin" && f["_DrawBackFace"].AsFloat() > 0.5f;
                mat.SetFloat("_Cull", item["twoSided"].AsBool() || drawBack || cull == "Off" ? 0 : cull == "Front" ? 1 : 2);
                if (masked)
                {
                    cutoff = f["_OpacityMaskClipValue"].AsFloat(f["_Cutoff"].AsFloat(cutoff));
                    Require(cutoff >= 0 && cutoff <= 1, "Invalid alpha cutoff.");
                    mat.SetFloat("_Cutoff", game == "zzz" && cutoff == 0 ? .5f : cutoff);
                    mat.SetOverrideTag("RenderType", "TransparentCutout");
                }
                bool add = mode is "Additive" or "BLEND_Additive";
                bool mod = mode is "Modulate" or "BLEND_Modulate";
                bool blend = add || mod || mode is "Transparent" or "BLEND_Translucent" or "BLEND_AlphaComposite";
                if (blend)
                {
                    mat.SetOverrideTag("RenderType", "Transparent");
                    mat.SetFloat("_Transparent", 1);
                    mat.SetFloat("_ZWrite", f["_ZWrite"].AsFloat() == 1 ? 1 : 0);
                    mat.SetFloat("_SrcBlend", (float)(mod ? BlendMode.DstColor : BlendMode.One));
                    mat.SetFloat("_DstBlend", (float)(mod ? BlendMode.Zero : add ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
                    mat.SetFloat("_AlphaSrcBlend", (float)BlendMode.Zero);
                    mat.SetFloat("_AlphaDstBlend", (float)BlendMode.One);
                    if (mod) mat.SetFloat("_Modulate", 1);
                    if (add || mod) mat.SetFloat("_ColorMask", 14);
                }
                mat.SetFloat("_OutlineWidth", (eye || blend || masked || helperSurface) ? 0f : face ? 0.0007f : 0.0012f);
                int queue = item["renderQueue"].AsInt(-1);
                if (queue < 1000 || queue > 5000 || (queue > 2500) != blend || (masked && queue == 2000))
                    queue = blend ? 3000 : masked ? 2450 : 2000;
                mat.renderQueue = queue;
            }
            return result;
        }

        // GMDL v1 stores non-interlaced 8-bit gray or RGBA PNGs. No compressed ancillary metadata.
        static int PngPixels(byte[] data)
        {
            uint Read(int p) => (uint)(data[p] << 24 | data[p + 1] << 16 | data[p + 2] << 8 | data[p + 3]);
            Require(data.Length >= 57 && Read(0) == 0x89504e47 && Read(4) == 0x0d0a1a0a && Read(8) == 13 && Read(12) == 0x49484452, "Not a PNG.");
            uint w = Read(16), h = Read(20);
            Require(w > 0 && h > 0 && w <= 16384 && h <= 16384 && w * h <= 16777216 && data[24] == 8 &&
                (data[25] == 0 || data[25] == 6) && data[26] == 0 && data[27] == 0 && data[28] == 0, "Unsupported PNG layout.");
            bool idat = false;
            for (int p = 33, count = 0; p <= data.Length - 12 && count < 8192; count++)
            {
                uint size = Read(p), type = Read(p + 4);
                Require(size <= data.Length - p - 12, "Truncated PNG.");
                p += 12 + (int)size;
                if (type == 0x49454e44 && size == 0 && idat && p == data.Length) return (int)(w * h);
                if (type == 0x49444154) idat = true;
                else Require(type == 0x73424954 && size <= 4 && count == 0, "Unexpected PNG chunk.");
            }
            throw new InvalidDataException("Missing PNG end.");
        }

        static void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidDataException(reason);
        }

#if UNITY_EDITOR
        public static void SelfTest()
        {
            string dir = Path.GetFullPath(Path.Combine("Library", "GmdlTest_" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(dir);
            try
            {
                string model = Path.Combine(dir, "model.json");
                File.WriteAllText(model, "{\"formatVersion\":1,\"game\":\"zzz\",\"name\":\"Fixture\",\"isChibi\":true}");
                Require(Title(model) == null, "Chibi package appeared in the catalog.");
                File.WriteAllText(Path.Combine(dir, "skeleton.json"), "{\"bones\":[]}");
                File.WriteAllText(Path.Combine(dir, "materials.json"), "[{\"name\":\"Mat\",\"textures\":{}}]");
                File.WriteAllText(model, "{\"formatVersion\":1,\"game\":\"genshin\",\"id\":\"Avatar_Girl_Sword_Fixture\",\"name\":\"Fixture\",\"category\":\"character\"}");
                Require(Title(model, out string giId) == "genshin / Fixture" && giId == "Avatar_Girl_Sword_Fixture", "Genshin package metadata rejected.");
                foreach (string id in new[] { "pfb_mbdy1001_00", "pfb_mchr1001_00_hair", "idol_SD.glb", "MiniRig", "cgss_puchi", "Chibi.bundle" })
                    Require(ModelCast.IsChibi(id), "Missed chibi variant: " + id);
                foreach (string id in new[] { "pfb_bdy1001_00", "cgss_0150_1906", "Dominique", "Gemini", "SDance", "Avatar_Girl_Sword_Furina" })
                    Require(!ModelCast.IsChibi(id), "Rejected full-size model: " + id);
                Require(CharacterImport.GameId("genshin") == "genshin" && CharacterImport.Project("genshin") == "Genshin", "Genshin reader mapping.");
                CheckCharacterIcons(dir, giId);
                File.WriteAllText(Path.Combine(dir, "materials.json"), "[{\"name\":\"DefaultMaterial\",\"textures\":{}}]");
                CheckPackage(dir);
                Debug.Log("[ProSek] GMDL self-test passed");
            }
            finally
            {
                foreach (string f in new[] { "model.json", "skeleton.json", "materials.json" })
                    if (File.Exists(Path.Combine(dir, f))) File.Delete(Path.Combine(dir, f));
                Directory.Delete(dir);
            }
        }

        static void CheckCharacterIcons(string dir, string giId)
        {
            string root = Path.Combine(dir, "icons");
            Directory.CreateDirectory(root);
            try
            {
                // Filename lookup is independent of lazy texture decoding. No game files needed.
                string Put(string filename) { string p = Path.Combine(root, filename); File.WriteAllText(p, "fixture"); return p; }
                string normal = Put("UI_AvatarIcon_Fixture.png");
                string alt = Put("UI_AvatarIcon_FixtureCostumeBlue.png");
                var portraits = Path.Combine(dir, "portraits-v2");
                Directory.CreateDirectory(portraits);
                try
                {
                    string legacy = Path.Combine(portraits, CharacterImport.ModelId("local_honkai_sample") + ".rgba");
                    var rgba = new byte[128 * 128 * 4];
                    Require(!ModelCast.UsableCutout(rgba), "Transparent portrait accepted.");
                    Array.Fill(rgba, (byte)255);
                    Require(!ModelCast.UsableCutout(rgba), "White silhouette accepted.");
                    for (int i = 0; i < rgba.Length; i += 4) rgba[i] = 90;
                    Require(ModelCast.UsableCutout(rgba), "Valid color portrait rejected.");
                    File.WriteAllBytes(legacy, rgba);
                    string direct = Path.Combine(portraits, giId + ".png");
                    File.WriteAllText(direct, "fixture");
                    var index = new ModelCast.PortraitIndex("honkai", new[] { dir });
                    Require(index.Find(giId) == direct, "Catalog filename lookup failed.");
                    Require(index.Find("character_art_sample_00", Path.Combine(dir, "sample", "model.json")) == legacy,
                        "Named sample cache not resolved.");
                    Require(index.Find("../materials") == null, "Portrait lookup escaped its index.");
                }
                finally { Directory.Delete(portraits, true); }
                var gi = new CharacterIcons("genshin", new[] { dir });
                Require(gi.Find(giId + "CostumeBlue", null, "Fixture") == alt, "Outfit icon mismatch.");
                Require(gi.Find(giId + "CostumeRed", null, "Fixture") == normal, "Missing base icon fallback.");
                Require(gi.Find(giId + "Other", null, "Other") == null, "Unrelated character matched.");
                string round = Put("9999.png");
                File.WriteAllText(Path.Combine(root, "AvatarConfig.json"),
                    "[{\"AvatarID\":9999,\"AvatarPrefabPath\":\"Characters/Avatar/test_actor/avatar_00/art_test_actor_00.prefab\",\"AvatarRoundIconPath\":\"SpriteOutput/AvatarRoundIcon/9999.png\"}]");
                var hsr = new CharacterIcons("honkai", new[] { root });
                Require(hsr.Find("character_art_test_actor_00", "art_test_actor_00", "Test Actor") == round, "HSR icon mapping failed.");
                Require(hsr.Find("../materials", null, "#9999") == null, "Icon lookup escaped root or used a row number.");
                string model = Put("Aki_Character_Role_Fixture.png");
                var wuwa = new CharacterIcons("wuwa", new[] { dir });
                Require(wuwa.Find("aki_character_role_fixture", null, null) == model, "Catalog ID icon mismatch.");
            }
            finally { Directory.Delete(root, true); }
        }

        static void CheckPackage(string packageDir)
        {
            void Reject(Action action)
            {
                try { action(); }
                catch (InvalidDataException) { return; }
                throw new Exception("Expected invalid input rejection.");
            }
            using var input = new GmdlFolder(packageDir);
            var model = JsonVal.Parse(JsonVal.Utf8.GetString(input.Read("model.json", 2 << 20)));
            Require(model["formatVersion"].AsInt() == 1, "Missing fixture.");
            Reject(() => ReadMaterials(input, "starrail"));
            Reject(() => input.Read("model.json", 1));
            foreach (var path in new[] { "../model.json", "textures/../a.png", "textures/..\\a.png", "NUL.png", "a:stream", Path.GetFullPath("model.json") })
                Reject(() => input.Read(path, 10));
            foreach (var text in new[] { "[1,]", "1e999", "{\"a\":1,\"a\":2}", new string('[', 100), "{}{}" })
                Reject(() => JsonVal.Parse(text));
        }
#endif

        // Windows local I/O only. Pin every ancestor against rename/reparse until the last I/O.
        // Checking attributes then reopening a string path alone leaves a link-swap window.
        sealed class GmdlFolder : IDisposable
        {
            const uint OpenExisting = 3, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
            const uint ReadAttributes = 0x80, GenericRead = 0x80000000;
            [StructLayout(LayoutKind.Explicit, Size = 52)]
            struct FileInfoByHandle
            {
                [FieldOffset(0)] internal FileAttributes Attributes;
                [FieldOffset(40)] internal uint Links;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
                IntPtr security, uint mode, uint flags, IntPtr template);
            [DllImport("kernel32.dll", ExactSpelling = true)]
            static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoByHandle info);

            readonly List<SafeFileHandle> pins = new List<SafeFileHandle>();
            readonly HashSet<string> children = new HashSet<string>(StringComparer.Ordinal);
            internal readonly string Root;
            int remaining = 160 << 20;

            static SafeFileHandle Pin(string path, bool directory)
            {
                var h = CreateFileW(path, directory ? ReadAttributes : GenericRead, FileShare.Read,
                    IntPtr.Zero, OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
                if (!h.IsInvalid && GetFileInformationByHandle(h, out var info) &&
                    (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) ==
                        (directory ? FileAttributes.Directory : 0) && (directory || info.Links == 1)) return h;
                h.Dispose();
                throw new IOException("Missing, linked or inaccessible local model path: " + path);
            }

            internal static void Segment(string name)
            {
                Require(name.Length > 0 && name.Length <= 160 && name[name.Length - 1] != '.' &&
                    name == name.Trim() && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                    name.IndexOfAny(new[] { '/', '\\', ':', '~' }) < 0, "Invalid model path segment.");
                string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
                Require(stem != "CON" && stem != "PRN" && stem != "NUL" && stem != "AUX" &&
                    stem != "CONIN$" && stem != "CONOUT$" && !(stem.Length == 4 &&
                    (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                    "0123456789\u00b9\u00b2\u00b3".IndexOf(stem[3]) >= 0), "Device path not allowed.");
            }

            internal GmdlFolder(string path)
            {
                if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                    throw new PlatformNotSupportedException("GMDL requires Windows local file handles.");
                Require(path != null && path.Length >= 4 && path.Length <= 240, "Expected absolute local folder.");
                Root = path.Replace('/', '\\').TrimEnd('\\');
                Require(Root.Length >= 4 && ((Root[0] >= 'A' && Root[0] <= 'Z') || (Root[0] >= 'a' && Root[0] <= 'z')) &&
                    Root[1] == ':' && Root[2] == '\\', "Only absolute local drive paths are allowed.");
                string current = Root.Substring(0, 3);
                var type = new DriveInfo(current).DriveType;
                Require(type == DriveType.Fixed || type == DriveType.Removable, "Local drives only.");
                try
                {
                    pins.Add(Pin(current, true));
                    foreach (string part in Root.Substring(3).Split('\\'))
                    {
                        Segment(part);
                        current = Path.Combine(current, part);
                        pins.Add(Pin(current, true));
                    }
                }
                catch { Dispose(); throw; }
            }

            string Resolve(string relative)
            {
                var parts = relative.Split('/');
                Require(parts.Length == 1 || (parts.Length == 2 && (parts[0] == "textures" || parts[0] == "meshes")),
                    "Bad package layout.");
                string file = parts[parts.Length - 1];
                Segment(file);
                string dir = Root;
                if (parts.Length == 2)
                {
                    dir = Path.Combine(dir, parts[0]);
                    if (children.Add(dir))
                    {
                        pins.Add(Pin(dir, true));
                    }
                }
                return Path.Combine(dir, file);
            }

            internal byte[] Read(string relative, int limit)
            {
                using var handle = Pin(Resolve(relative), false);
                using var stream = new FileStream(handle, FileAccess.Read);
                long size = stream.Length;
                Require(size > 0 && size <= limit && size <= remaining, "GMDL file or package exceeds budget.");
                remaining -= (int)size;
                var bytes = new byte[(int)size];
                for (int i = 0; i < bytes.Length;)
                {
                    int n = stream.Read(bytes, i, bytes.Length - i);
                    if (n == 0) throw new EndOfStreamException();
                    i += n;
                }
                return bytes;
            }

            public void Dispose()
            {
                for (int i = pins.Count - 1; i >= 0; --i) pins[i].Dispose();
                pins.Clear();
            }
        }

        sealed class JsonVal
        {
            public enum Kind { Null, Bool, Number, String, Array, Object }

            public Kind Type;
            public bool BoolVal;
            public double NumVal;
            public string StrVal;
            public List<JsonVal> ArrVal;
            public Dictionary<string, JsonVal> ObjVal;

            public static readonly JsonVal Null = new JsonVal { Type = Kind.Null };

            public JsonVal this[string key] =>
                (Type == Kind.Object && ObjVal != null && ObjVal.TryGetValue(key, out var v)) ? v : Null;

            public JsonVal this[int index] =>
                (Type == Kind.Array && ArrVal != null && index >= 0 && index < ArrVal.Count) ? ArrVal[index] : Null;

            public int Count =>
                Type == Kind.Array ? (ArrVal?.Count ?? 0) :
                Type == Kind.Object ? (ObjVal?.Count ?? 0) : 0;

            public bool IsNull => Type == Kind.Null;
            public string AsString(string def = "") => Type == Kind.String ? (StrVal ?? def) : def;
            public bool AsBool(bool def = false) => Type == Kind.Bool ? BoolVal : (Type == Kind.Number ? NumVal != 0.0 : def);
            public float AsFloat(float def = 0f) => Type == Kind.Number ? (float)NumVal : def;
            public int AsInt(int def = 0)
            {
                if (IsNull) return def;
                Require(Type == Kind.Number && NumVal == Math.Truncate(NumVal) && NumVal >= int.MinValue && NumVal <= int.MaxValue, "Invalid integer.");
                return (int)NumVal;
            }

            public float[] AsFloatArray()
            {
                if (Type != Kind.Array || ArrVal == null) return Array.Empty<float>();
                var r = new float[ArrVal.Count];
                for (int i = 0; i < ArrVal.Count; i++) r[i] = ArrVal[i].AsFloat();
                return r;
            }

            internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

            public static JsonVal Parse(string json)
            {
                int pos = 0, left = 65536;
                var value = ParseValue(json, ref pos, 0, ref left);
                SkipWs(json, ref pos);
                Require(pos == json.Length, "Trailing JSON content.");
                return value;
            }

            static void SkipWs(string s, ref int p)
            {
                int n = s.Length;
                while (p < n)
                {
                    char c = s[p];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF') p++;
                    else break;
                }
            }

            static JsonVal ParseValue(string s, ref int p, int depth, ref int left)
            {
                SkipWs(s, ref p);
                Require(p < s.Length && depth <= 24 && --left >= 0, "Invalid JSON or complexity limit.");
                char c = s[p];
                if (c == '{') return ParseObject(s, ref p, depth, ref left);
                if (c == '[') return ParseArray(s, ref p, depth, ref left);
                if (c == '"') return new JsonVal { Type = Kind.String, StrVal = ParseString(s, ref p) };
                if (c == 't' && p + 4 <= s.Length && s.Substring(p, 4) == "true") { p += 4; return new JsonVal { Type = Kind.Bool, BoolVal = true }; }
                if (c == 'f' && p + 5 <= s.Length && s.Substring(p, 5) == "false") { p += 5; return new JsonVal { Type = Kind.Bool, BoolVal = false }; }
                if (c == 'n' && p + 4 <= s.Length && s.Substring(p, 4) == "null") { p += 4; return Null; }
                return ParseNumber(s, ref p);
            }

            static JsonVal ParseObject(string s, ref int p, int depth, ref int left)
            {
                p++; // '{'
                var dict = new Dictionary<string, JsonVal>(StringComparer.Ordinal);
                SkipWs(s, ref p);
                if (p < s.Length && s[p] == '}') { p++; return new JsonVal { Type = Kind.Object, ObjVal = dict }; }
                while (p < s.Length)
                {
                    SkipWs(s, ref p);
                    if (p >= s.Length || s[p] != '"') break;
                    string key = ParseString(s, ref p);
                    SkipWs(s, ref p);
                    Require(p < s.Length && s[p++] == ':' && !dict.ContainsKey(key), "Invalid or duplicate JSON key.");
                    dict.Add(key, ParseValue(s, ref p, depth + 1, ref left));
                    SkipWs(s, ref p);
                    if (p < s.Length && s[p] == '}') { p++; return new JsonVal { Type = Kind.Object, ObjVal = dict }; }
                    Require(p < s.Length && s[p++] == ',', "Invalid object separator.");
                }
                throw new InvalidDataException("Unterminated object.");
            }

            static JsonVal ParseArray(string s, ref int p, int depth, ref int left)
            {
                p++; // '['
                var list = new List<JsonVal>();
                SkipWs(s, ref p);
                if (p < s.Length && s[p] == ']') { p++; return new JsonVal { Type = Kind.Array, ArrVal = list }; }
                while (p < s.Length)
                {
                    list.Add(ParseValue(s, ref p, depth + 1, ref left));
                    SkipWs(s, ref p);
                    if (p < s.Length && s[p] == ']') { p++; return new JsonVal { Type = Kind.Array, ArrVal = list }; }
                    Require(p < s.Length && s[p++] == ',', "Invalid array separator.");
                }
                throw new InvalidDataException("Unterminated array.");
            }

            static string ParseString(string s, ref int p)
            {
                p++; // '"'
                int start = p;
                int n = s.Length;
                while (p < n)
                {
                    char c = s[p];
                    Require(c >= 32 && p - start <= 1024, "Invalid or oversized JSON string.");
                    if (c == '"')
                    {
                        string res = s.Substring(start, p - start);
                        p++;
                        return res;
                    }
                    if (c == '\\') break;
                    p++;
                }
                var sb = new StringBuilder(p - start + 32);
                sb.Append(s, start, p - start);
                while (p < n)
                {
                    char c = s[p++];
                    Require(c >= 32 && sb.Length <= 1024, "Invalid or oversized JSON string.");
                    if (c == '"')
                    {
                        string result = sb.ToString();
                        Utf8.GetByteCount(result); // Reject unpaired escaped surrogates.
                        return result;
                    }
                    if (c == '\\' && p < n)
                    {
                        char e = s[p++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (p + 4 <= n && int.TryParse(s.Substring(p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                                {
                                    sb.Append((char)cp);
                                    p += 4;
                                }
                                else throw new InvalidDataException("Invalid Unicode escape.");
                                break;
                            default: throw new InvalidDataException("Invalid JSON escape.");
                        }
                    }
                    else sb.Append(c);
                }
                throw new InvalidDataException("Unterminated JSON string.");
            }

            static JsonVal ParseNumber(string s, ref int p)
            {
                int start = p;
                void Digits(ref int i)
                {
                    int first = i;
                    while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
                    Require(i > first, "Missing JSON digits.");
                }
                if (p < s.Length && s[p] == '-') p++;
                if (p < s.Length && s[p] == '0') p++;
                else Digits(ref p);
                if (p < s.Length && s[p] == '.') { p++; Digits(ref p); }
                if (p < s.Length && (s[p] == 'E' || s[p] == 'e'))
                {
                    p++;
                    if (p < s.Length && (s[p] == '-' || s[p] == '+')) p++;
                    Digits(ref p);
                }
                if (p - start > 48 || !double.TryParse(s.Substring(start, p - start), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double v) || !(Math.Abs(v) <= 1e12))
                    throw new InvalidDataException("Invalid JSON number.");
                return new JsonVal { Type = Kind.Number, NumVal = v };
            }
        }
    }
}
