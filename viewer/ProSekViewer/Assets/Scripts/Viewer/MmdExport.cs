using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ProSek.Viewer
{
    // PMX stores rest positions, not Unity's joint axes. Motion uses the same rest matrices
    // and short names as the model, even for duplicate bones and multibyte names.
    internal sealed partial class MmdExport
    {
        readonly GameObject root;
        readonly Matrix4x4 toModel;
        readonly List<Bone> bones = new();
        readonly Dictionary<Transform, int> ids = new();
        readonly List<Part> parts = new();
        readonly List<Morph> morphs = new();
        readonly List<Texture> textures = new();
        readonly HashSet<string> boneNames = new(), morphNames = new();
        readonly string name, humanoid;
        int vertexCount, indexCount, extendedVertices;

        sealed class Bone
        {
            internal Transform Source;
            internal int Parent;
            internal Matrix4x4 Bind;
            internal bool HasBind;
            internal string Name;
        }

        sealed class Part
        {
            internal Mesh Mesh;
            internal Matrix4x4 Matrix;
            internal int Start, Rigid;
            internal int[] Joints;
            internal Material[] Materials;
        }

        sealed class Morph
        {
            internal SkinnedMeshRenderer Skin;
            internal Part Part;
            internal int Index, Frame;
            internal string Name;
            internal float Full;
        }

        static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidDataException(message);
        }

        // Inverse of the bundled LibMMD reader's 0.08 scale and Y-axis half turn.
        static Vector3 Axis(Vector3 v) => new(-v.x, v.y, -v.z);
        static Vector3 Mmd(Vector3 v) => Axis(v) * 12.5f;
        static float Number(float v) => float.IsFinite(v) ? v : throw new InvalidDataException("Non-finite mesh or animation value.");
        static void Vec(BinaryWriter w, Vector3 v)
        {
            w.Write(Number(v.x)); w.Write(Number(v.y)); w.Write(Number(v.z));
        }

        static void Text(BinaryWriter w, string s)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(s);
            w.Write(bytes.Length); w.Write(bytes);
        }

        int Joint(Transform t, int depth = 0)
        {
            Require(t && depth < 128, "Missing joint, joint outside model or hierarchy too deep.");
            if (ids.TryGetValue(t, out int id)) return id;
            int parent = t == root.transform ? -1 : Joint(t.parent, depth + 1);
            Require(bones.Count < 4096, "More than 4096 model joints.");
            ids.Add(t, id = bones.Count);
            bones.Add(new Bone { Source = t, Parent = parent, Bind = toModel * t.localToWorldMatrix,
                Name = Alias(t.name, 15, boneNames) });
            return id;
        }

        internal MmdExport(GameObject model)
        {
            root = model;
            name = Alias(model.name, 20, new HashSet<string>());
            toModel = root.transform.worldToLocalMatrix;
            Joint(root.transform);
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled || (!renderer.gameObject.activeInHierarchy && model.activeInHierarchy)) continue;
                var skin = renderer as SkinnedMeshRenderer;
                Mesh mesh = skin ? skin.sharedMesh : renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>()?.sharedMesh : null;
                if (!mesh || mesh.vertexCount == 0) continue;
                Require(mesh.isReadable, "Enable Read/Write on mesh: " + mesh.name);
                var part = new Part { Mesh = mesh, Start = vertexCount, Materials = renderer.sharedMaterials,
                    Matrix = toModel * renderer.localToWorldMatrix, Rigid = Joint(renderer.transform) };
                Require(Mathf.Abs(part.Matrix.determinant) > 0, "Singular mesh transform.");
                parts.Add(part);
                vertexCount = checked(vertexCount + mesh.vertexCount);
                for (int i = 0; i < mesh.subMeshCount; ++i)
                {
                    Require(mesh.GetTopology(i) == MeshTopology.Triangles, "PMX needs triangle geometry.");
                    indexCount = checked(indexCount + (int)mesh.GetIndexCount(i));
                }
                if (!skin) continue;
                var joints = skin.bones;
                var binds = mesh.bindposes;
                if (binds.Length > 0)
                {
                    Require(joints.Length >= binds.Length, "Incomplete skin bone list: " + mesh.name);
                    part.Joints = new int[binds.Length];
                    for (int i = 0; i < binds.Length; ++i)
                    {
                        int id = part.Joints[i] = Joint(joints[i]);
                        Require(Mathf.Abs(binds[i].determinant) > 0, "Singular bind pose.");
                        var joint = bones[id];
                        if (joint.HasBind) continue;
                        joint.Bind = part.Matrix * binds[i].inverse;
                        joint.HasBind = true;
                    }
                }
                for (int i = 0; i < mesh.blendShapeCount; ++i)
                {
                    int frame = mesh.GetBlendShapeFrameCount(i) - 1;
                    if (frame < 0) continue;
                    float full = Number(mesh.GetBlendShapeFrameWeight(i, frame));
                    if (Mathf.Abs(full) < 1e-6f) continue;
                    morphs.Add(new Morph { Skin = skin, Part = part, Index = i, Frame = frame, Full = full,
                        Name = Alias(mesh.GetBlendShapeName(i), 15, morphNames) });
                }
            }
            Require(vertexCount > 0 && indexCount > 0 && indexCount % 3 == 0, "No visible triangles to export.");
            Require(morphs.Count <= 4096, "Too many morphs for PMX display group.");
            humanoid = PmxHumanoid.Encode(root, ids, t => Joint(t));
        }

        internal static string Save(GameObject model, AnimationClip clip, bool motion, string directory)
        {
            var export = new MmdExport(model);
            Directory.CreateDirectory(directory);
            string stem = "MMD_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string pending = Path.Combine(directory, "." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pending);
            try
            {
                using (var w = new BinaryWriter(File.Create(Path.Combine(pending, "model.pmx")))) export.WritePmx(w);
                if (motion)
                    using (var w = new BinaryWriter(File.Create(Path.Combine(pending, "motion.vmd")))) export.WriteVmd(w, clip);
                for (int i = 0; i < export.textures.Count; ++i)
                {
                    var prev = RenderTexture.active;
                    try
                    {
                        byte[] data = PjskExporter.ReadTexturePng(export.textures[i]);
                        Require(data != null && data.Length > 0, "Failed to encode diffuse texture.");
                        File.WriteAllBytes(Path.Combine(pending, TextureName(i)), data);
                    }
                    finally { RenderTexture.active = prev; }
                }
                Directory.Move(pending, Path.Combine(directory, stem));
                string skin = export.extendedVertices == 0 ? "" : $" · full weights embedded for {export.extendedVertices} vertices (native PMX: 4)";
                return $"{stem} · PMX{(motion ? " + VMD" : "")} · {export.bones.Count} bones, {export.morphs.Count} morphs{skin}";
            }
            catch
            {
                if (Directory.Exists(pending)) Directory.Delete(pending, true);
                throw;
            }
        }

        static string TextureName(int index) => $"diffuse_{index:000}.png";

        internal void WritePmx(BinaryWriter w)
        {
            w.Write(Encoding.ASCII.GetBytes("PMX ")); w.Write(2f);
            w.Write(new byte[] { 8, 1, 0, 4, 4, 4, 4, 4, 4 }); // UTF-8, no extra UVs, int32 indices
            using (var skin = new PmxSkin.Encoder(vertexCount, bones.Count))
            {
                foreach (var part in parts)
                    if (part.Joints != null) skin.AddMesh(part.Mesh, part.Start, part.Joints);
                Text(w, name); Text(w, root.name); Text(w, skin.Finish()); Text(w, humanoid);
                extendedVertices = skin.Rows;
            }
            w.Write(vertexCount);
            foreach (var part in parts) WriteVertices(w, part);
            w.Write(indexCount);
            var materials = new List<(Material mat, int count, int texture)>();
            foreach (var part in parts)
            {
                bool reverse = part.Matrix.determinant < 0;
                for (int s = 0; s < part.Mesh.subMeshCount; ++s)
                {
                    var indices = part.Mesh.GetTriangles(s);
                    if (indices.Length == 0) continue;
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        w.Write(part.Start + indices[i]);
                        w.Write(part.Start + indices[i + (reverse ? 2 : 1)]);
                        w.Write(part.Start + indices[i + (reverse ? 1 : 2)]);
                    }
                    var mat = s < part.Materials.Length ? part.Materials[s] : null;
                    var tex = mat && mat.HasProperty("_BaseMap") ? mat.GetTexture("_BaseMap") :
                        mat && mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null;
                    int index = -1;
                    if (tex is Texture2D && (index = textures.IndexOf(tex)) < 0)
                    {
                        index = textures.Count;
                        textures.Add(tex);
                    }
                    materials.Add((mat, indices.Length, index));
                }
            }
            w.Write(textures.Count);
            for (int i = 0; i < textures.Count; i++) Text(w, TextureName(i));
            w.Write(materials.Count);
            foreach (var (mat, count, texture) in materials)
            {
                string label = mat ? mat.name : "Default";
                Text(w, label); Text(w, label);
                Color c = mat && mat.HasProperty("_BaseColor") ? mat.GetColor("_BaseColor") :
                    mat && mat.HasProperty("_Color") ? mat.GetColor("_Color") : Color.white;
                var rgb = new Vector3(c.r, c.g, c.b);
                Vec(w, rgb); w.Write(Number(c.a)); Vec(w, Vector3.zero); w.Write(1f); Vec(w, rgb * 0.45f);
                w.Write((byte)0x0f); Vec(w, Vector3.zero); w.Write(1f); w.Write(0f);
                w.Write(texture); w.Write(-1); w.Write((byte)0); w.Write((byte)1); w.Write((byte)0);
                Text(w, ""); w.Write(count);
            }
            w.Write(bones.Count);
            foreach (var bone in bones)
            {
                Text(w, bone.Name); Text(w, bone.Source.name);
                Vec(w, Mmd(bone.Bind.GetColumn(3))); w.Write(bone.Parent); w.Write(0);
                w.Write((ushort)0x001e); // rotate, translate, visible, selectable, offset tail
                Vec(w, Vector3.up * 0.3f);
            }
            w.Write(morphs.Count);
            Vector3[] offsets = null;
            foreach (var morph in morphs)
            {
                Mesh mesh = morph.Part.Mesh;
                if (offsets == null || offsets.Length != mesh.vertexCount) offsets = new Vector3[mesh.vertexCount];
                mesh.GetBlendShapeFrameVertices(morph.Index, morph.Frame, offsets, null, null);
                Text(w, morph.Name); Text(w, mesh.GetBlendShapeName(morph.Index));
                w.Write((byte)4); w.Write((byte)1);
                int count = 0;
                foreach (var offset in offsets) if (!offset.Equals(Vector3.zero)) count++;
                w.Write(count);
                for (int i = 0; i < offsets.Length; ++i)
                {
                    if (offsets[i].Equals(Vector3.zero)) continue;
                    w.Write(morph.Part.Start + i); Vec(w, Mmd(morph.Part.Matrix.MultiplyVector(offsets[i])));
                }
            }
            w.Write(3);
            Group("Root", "Root", true, false, 0, 1);
            Group("表情", "Expressions", true, true, 0, morphs.Count);
            Group("Bones", "Bones", false, false, 1, bones.Count - 1);
            w.Write(0); w.Write(0); // rigid bodies and joints

            void Group(string label, string english, bool special, bool shape, int first, int count)
            {
                Text(w, label); Text(w, english); w.Write(special); w.Write(count);
                for (int i = 0; i < count; ++i) { w.Write(shape); w.Write(first + i); }
            }
        }

        static void WriteVertices(BinaryWriter w, Part part)
        {
            var mesh = part.Mesh;
            var points = mesh.vertices;
            var normals = mesh.normals;
            var uv = mesh.uv;
            // Unity owns these read-only views and guarantees descending weight order.
            var counts = part.Joints == null ? default : mesh.GetBonesPerVertex();
            var weights = part.Joints == null ? default : mesh.GetAllBoneWeights();
            Require(part.Joints == null || counts.Length == points.Length, "Incomplete vertex weights.");
            int cursor = 0;
            var normalMatrix = part.Matrix.inverse.transpose;
            for (int i = 0; i < points.Length; ++i)
            {
                Vec(w, Mmd(part.Matrix.MultiplyPoint3x4(points[i])));
                Vec(w, Axis(normalMatrix.MultiplyVector(normals.Length > i ? normals[i] : Vector3.up).normalized));
                Vector2 p = uv.Length > i ? uv[i] : Vector2.zero;
                w.Write(Number(p.x)); w.Write(1f - Number(p.y));
                int count = part.Joints == null ? 0 : counts[i];
                // Native PMX 2.0 BDEF4 cannot represent more than four influences.
                // Reduce only the serialized copy, never the imported Unity mesh.
                int keep = Math.Min(4, count);
                float sum = 0;
                for (int k = 0; k < keep; ++k)
                {
                    var influence = weights[cursor + k];
                    Require(influence.weight >= 0 && (uint)influence.boneIndex < part.Joints.Length, "Invalid skin weight or bone index.");
                    sum += influence.weight;
                }
                if (Number(sum) == 0 || keep == 1)
                {
                    w.Write((byte)0); w.Write(sum == 0 ? part.Rigid : part.Joints[weights[cursor].boneIndex]);
                }
                else
                {
                    w.Write((byte)2);
                    for (int k = 0; k < 4; ++k) w.Write(k < keep ? part.Joints[weights[cursor + k].boneIndex] : 0);
                    for (int k = 0; k < 4; ++k) w.Write(k < keep ? weights[cursor + k].weight / sum : 0f);
                }
                cursor += count;
                w.Write(1f);
            }
        }
    }
}
