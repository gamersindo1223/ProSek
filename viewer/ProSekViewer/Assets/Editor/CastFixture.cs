using UnityEditor;
using UnityEngine;
using System;
using System.IO;
using System.Linq;

// Synthetic fixture: no installed game or UmaViewer project needed.
public static class CastFixture
{
    public static void Build() => Create(false);
    public static void BuildUma()
    {
        Create(true);
        Build();
    }

    static void Create(bool split)
    {
        string output = Path.GetFullPath(Path.Combine("Library", split ? "UmaFixture" : "CastFixture"));
        Directory.CreateDirectory(output);
        string dir = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "CastFixture_" + Guid.NewGuid().ToString("N")));
        var root = new GameObject("Fixture");
        try
        {
            Transform Joint(string name, Transform parent, float x, float y)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = new Vector3(x, y, 0);
                return t;
            }
            var position = Joint("Position", root.transform, 0, 0);
            var hip = Joint("Hip", position, 0, .9f);
            var waist = Joint("Waist", position, 0, .94f);
            var chest = Joint("Chest", waist, 0, .32f);
            var head = Joint("Head", chest, 0, .21f);
            Transform Spring(string name, Transform parent)
            {
                var joint = Joint(name, parent, 0, 0);
                Joint(name + "Tip", joint, 0, -.2f);
                Joint("__ProSekSpring", joint, 0, 0);
                return joint;
            }
            Spring("OpaqueChain", hip);
            foreach (var side in new[] { "L", "R" })
            {
                float d = side == "L" ? -1 : 1;
                var arm = Joint("Arm_" + side, chest, .16f*d, 0);
                var elbow = Joint("Elbow_" + side, arm, .26f*d, 0);
                Joint("Wrist_" + side, elbow, .24f*d, 0);
                var thigh = Joint("Thigh_" + side, hip, .09f*d, 0);
                var knee = Joint("Knee_" + side, thigh, 0, -.42f);
                Joint("Ankle_" + side, knee, 0, -.42f);
            }
            var tex = new Texture2D(2, 2);
            tex.SetPixels(Enumerable.Repeat(Color.green, 4).ToArray());
            tex.Apply();
            AssetDatabase.CreateAsset(tex, dir + "/green.asset");
            var mat = new Material(Resources.Load<Shader>("ImportedToon")) { mainTexture = tex };
            AssetDatabase.CreateAsset(mat, dir + "/test.mat");
            AssetBundleBuild Save(string name, string label, Transform anchor, params Transform[] bones)
            {
                var skin = Joint(label, root.transform, 0, 0).gameObject.AddComponent<SkinnedMeshRenderer>();
                var mesh = new Mesh {
                    vertices = new[] { new Vector3(-.1f, -.1f), new Vector3(.1f, -.1f), new Vector3(0,.05f) }
                        .Select(v => v + anchor.position).ToArray(),
                    triangles = new[] { 0,1,2 }, uv = new[] { Vector2.zero, Vector2.right, Vector2.up },
                    bindposes = bones.Select(b => b.worldToLocalMatrix).ToArray(),
                    boneWeights = Enumerable.Range(0, 3).Select(i => new BoneWeight { boneIndex0 = i % bones.Length, weight0 = 1 }).ToArray()
                };
                mesh.RecalculateNormals();
                if (!split)
                    foreach (char c in "AIUEO") mesh.AddBlendShapeFrame(c.ToString(), 100, new[] { Vector3.down*.01f, Vector3.zero, Vector3.zero }, null, null);
                AssetDatabase.CreateAsset(mesh, $"{dir}/{name}.asset");
                skin.sharedMesh = mesh;
                skin.sharedMaterial = mat;
                skin.rootBone = anchor;
                skin.bones = bones;
                var prefab = $"{dir}/{name}.prefab";
                if (!PrefabUtility.SaveAsPrefabAsset(root, prefab)) throw new IOException("Fixture save failed");
                return new AssetBundleBuild { assetBundleName = name + ".bundle", assetNames = new[] { prefab } };
            }
            AssetBundleBuild[] builds;
            if (!split) builds = new[] { Save("fixture", "M_Face", head, head) };
            else
            {
                Joint("Tail_Ctrl", hip, 0, 0);
                var body = Save("body", "M_Body", chest, chest, hip);
                // Auxiliary prefabs have shared attachment bones, no body Position wrapper.
                UnityEngine.Object.DestroyImmediate(root);
                root = new GameObject("TailPart");
                hip = Joint("Hip", root.transform, 0, .9f);
                var tail = Save("tail", "M_Tail", hip, hip, Spring("Tail_Ctrl", hip));
                UnityEngine.Object.DestroyImmediate(root);
                root = new GameObject("HeadPart");
                head = Joint("Head", root.transform, 0, 1.47f);
                Spring("Hair", head);
                var lip = Joint("Lip", head, 0, 0);
                var left = Joint("Lid_L", head, 0, 0);
                var right = Joint("Lid_R", head, 0, 0);
                TrsArray Delta(Transform bone, float y) => new() { _path = bone.name, _position = Vector3.up * y };
                var face = ScriptableObject.CreateInstance<Gallop.FaceDrivenKeyTarget>();
                face._mouthTarget = Enumerable.Range(0, 33).Select(_ => new MouthTarget()).ToList();
                for (int i = 0; i < 5; i++)
                    face._mouthTarget[24 + i * 2]._faceGroupInfo = new() { new FaceGroupInfo { _trsArray = new() { Delta(lip, -.002f * (i + 1)) } } };
                face._eyeTarget = new() { new EyeTarget(), new EyeTarget(), new EyeTarget { _faceGroupInfo = new() {
                    new FaceGroupInfo { _trsArray = new() { Delta(left, -.01f) } },
                    new FaceGroupInfo { _trsArray = new() { Delta(right, -.01f) } }
                } } };
                AssetDatabase.CreateAsset(face, dir + "/face.asset");
                root.AddComponent<Gallop.AssetHolder>()._assetTable = new AssetTable {
                    list = new() { new StringObjectPair { Key = "facial_target", Value = face } }
                };
                builds = new[] { body, Save("head", "M_Face", head, lip, left, right), tail };
            }
            if (!BuildPipeline.BuildAssetBundles(output, builds, BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64))
                throw new IOException("Fixture build failed");
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
            if (!string.IsNullOrEmpty(dir)) AssetDatabase.DeleteAsset(dir);
        }
    }
}
