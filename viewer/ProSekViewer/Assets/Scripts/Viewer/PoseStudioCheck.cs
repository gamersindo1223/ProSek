#if UNITY_EDITOR
using System;
using UnityEngine;

namespace ProSek.Viewer
{
    internal sealed partial class PoseStudio
    {
        internal static void CheckWardrobeReload()
        {
            var root = new GameObject("Wardrobe fixture") { hideFlags = HideFlags.HideAndDontSave };
            var owner = root.AddComponent<CharacterPlayer>();
            var dancers = (System.Collections.Generic.List<GameObject>)owner.Dancers;
            var studio = owner.Studio;
            Transform joint = null;
            int Rebuild(string name)
            {
                studio.Clear();
                dancers.Clear();
                var actor = new GameObject(name);
                actor.transform.SetParent(root.transform, false);
                dancers.Add(actor);
                joint = new GameObject("Joint").transform;
                joint.SetParent(actor.transform, false);
                return dancers.Count;
            }
            try
            {
                Rebuild("Dancer_1_0");
                var layer = studio.ForActor(dancers[0].transform);
                layer.Data.joints.Add(new JointEdit { bone = layer.Bones[0].Key, move = Vector3.up });
                studio.Apply();
                var previous = joint;
                studio.Reload(owner, () => Rebuild("Dancer_1_0"));
                ViewerFeatureChecks.Require(previous.localPosition == Vector3.zero && joint.localPosition == Vector3.up,
                    "compatible pose rebind and old rig release");
                owner.Sample(1f);
                ViewerFeatureChecks.Require(joint.localPosition == Vector3.up, "restored pose does not accumulate");
                studio.Reload(owner, () => Rebuild("Dancer_2_0"));
                ViewerFeatureChecks.Require(joint.localPosition == Vector3.zero, "different performer cannot inherit pose");
            }
            finally
            {
                studio.Clear();
                dancers.Clear();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        internal static void CheckDirectPosing()
        {
            static Transform Joint(Transform parent, string name, Vector3 local)
            {
                var node = new GameObject(name).transform;
                node.SetParent(parent, false);
                node.localPosition = local;
                return node;
            }
            static void Require(bool ok, string name) => ViewerFeatureChecks.Require(ok, "Direct posing: " + name);
            foreach (bool imported in new[] { false, true })
            {
                var actor = new GameObject("Pose fixture") { hideFlags = HideFlags.HideAndDontSave };
                var studio = new PoseStudio();
                try
                {
                    var rig = actor.transform;
                    if (imported)
                    {
                        Joint(rig, "Head", Vector3.zero); // hidden source must not be driven
                        rig = Joint(rig, "Holder", Vector3.zero);
                        rig.gameObject.AddComponent<ImportedDancer>();
                    }
                    var position = Joint(rig, "Position", Vector3.zero);
                    var hip = Joint(position, imported ? "Hips" : "Hip", Vector3.up);
                    var head = Joint(hip, "Head", Vector3.up);
                    var eye = Joint(head, "Eye_L", Vector3.forward * 0.1f);
                    var arm = Joint(hip, imported ? "LeftUpperArm" : "Left_Arm", Vector3.left);
                    var elbow = Joint(arm, "Left_Elbow", Vector3.down);
                    var hand = Joint(elbow, "Left_Wrist", Vector3.down);
                    hand.localScale = new Vector3(-2f, 1f, 1f);
                    var l = studio.ForActor(actor.transform);
                    Require(l.Rig == rig && l.Head.Node == head && l.MotionRoot.Node == (imported ? hip : position), "active rig and root");
                    var cam = Joint(actor.transform, "Projection", Vector3.back * 8f).gameObject.AddComponent<Camera>();
                    cam.enabled = false;
                    cam.pixelRect = new Rect(0, 0, 640, 480);
                    var projected = cam.WorldToScreenPoint(head.position);
                    var mouse = new Vector2(projected.x, Screen.height - projected.y);
                    var area = new Rect(mouse.x - 12f, mouse.y - 12f, 24f, 24f);
                    Require(Pick(l, cam, area, mouse, false) == l.Head && Pick(l, cam, Rect.zero, mouse, false) == null,
                        "projected selection and clipping");
                    l.Select(l.Limbs[0].tip, false);
                    l.Select(l.Head, true);
                    studio._dragLayer = l;
                    studio._axis = 0;
                    studio._tool = Tool.Scale;
                    studio.Drag(new Vector2(20f, 0f));
                    studio.Drag(new Vector2(50f, 0f));
                    studio.EndDrag(true);
                    studio.Apply();
                    Require(l.Undo.Count == 1 && hand.localScale.x == -3f && head.localScale.x == 1.5f, "one drag, two scales");
                    l.StepBack(); studio.Apply();
                    Require(hand.localScale.x == -2f && l.Data.Count == 0, "undo");
                    l.StepForward(); studio.Apply();
                    Require(hand.localScale.x == -3f, "redo");
                    l.Checkpoint();
                    var a = new Acting { head = l.Head.Key, lockHead = true, headInActor = Quaternion.identity,
                        gaze = GazeMode.Target, target = new Vector3(2f, 2f, 2f), weight = 0.5f, reference = true };
                    l.SetRoot(ref a, RootMode.Locked);
                    l.Data.acting = a;
                    l.Data = Decode(JsonUtility.ToJson(l.Data), l);
                    studio.BeforeSample();
                    var motion = l.MotionRoot.Node;
                    var sample = Quaternion.Euler(0f, 28f, 0f);
                    motion.localPosition += Vector3.right;
                    head.localRotation = sample;
                    studio.Apply(); studio.Apply();
                    Require(motion.localPosition == a.rootPosition && Quaternion.Angle(head.rotation, Quaternion.identity) < 0.05f &&
                        Quaternion.Angle(eye.localRotation, Quaternion.identity) > 1f, "root, head and gaze after round-trip");
                    Require(Vector3.Dot((hand.position - arm.position).normalized, Vector3.left) > 0.999f, "T-pose alignment");
                    l.Checkpoint(); l.Data.acting.gaze = GazeMode.Off; studio.Apply();
                    Require(eye.localRotation == Quaternion.identity && motion.localPosition == a.rootPosition, "release gaze alone");
                    l.Checkpoint(); l.Data.acting = default; studio.Apply();
                    Require(motion.localPosition == a.rootPosition + Vector3.right && Quaternion.Angle(head.localRotation, sample) < 0.05f &&
                        arm.localRotation == Quaternion.identity && hand.localScale.x == -3f, "current sample restored without clearing FK");
                    var legacy = new Pose { version = 1 };
                    legacy.joints.Add(new JointEdit { bone = l.Head.Key, move = Vector3.right });
                    Require(Decode(JsonUtility.ToJson(legacy), l).version == 2, "legacy version migration");
                    var bad = l.Data.Copy();
                    bad.joints.Add(new JointEdit { bone = l.Hip.Key, scaleDelta = -Vector3.one });
                    bool rejected = false;
                    try { Decode(JsonUtility.ToJson(bad), l); }
                    catch (System.IO.InvalidDataException) { rejected = true; }
                    Require(rejected && l.Data.joints.Count == 2, "reject zero scale atomically");
                    bad.joints[2] = new JointEdit { bone = "/Missing#0", move = Vector3.up };
                    Require(Rebind(bad, l) == 1 && l.Data.Count == 2, "partial wardrobe rebind");
                    l.StepBack(); l.Checkpoint();
                    Require(l.Redo.Count == 0 && !ValidName("../escape"), "new branch and path validation");
                    hand.localScale += Vector3.up;
                    studio.Clear();
                    Require(hand.localScale == new Vector3(-2f, 2f, 1f), "preserve external scale changes");
                }
                finally
                {
                    studio.Clear();
                    UnityEngine.Object.DestroyImmediate(actor);
                }
            }
            CheckGazeAxes(false);
            CheckGazeAxes(true);
        }

        static void CheckGazeAxes(bool skinned)
        {
            var actor = new GameObject("Axis fixture") { hideFlags = HideFlags.HideAndDontSave }.transform;
            var studio = new PoseStudio();
            var meshes = new System.Collections.Generic.List<Mesh>();
            Transform Joint(Transform parent, string name, Vector3 point)
            {
                var node = new GameObject(name).transform;
                node.SetParent(parent, false);
                node.localPosition = point;
                return node;
            }
            void Bind(Transform holder, params Transform[] bones)
            {
                var skin = holder.gameObject.AddComponent<SkinnedMeshRenderer>();
                skin.enabled = false;
                var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                meshes.Add(mesh);
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
                mesh.triangles = new[] { 0, 1, 2 };
                var weight = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                mesh.boneWeights = new[] { weight, weight, weight };
                mesh.bindposes = Array.ConvertAll(bones, b => b.worldToLocalMatrix * holder.localToWorldMatrix);
                skin.bones = bones;
                skin.sharedMesh = mesh;
            }
            void Require(bool ok, string label) => ViewerFeatureChecks.Require(ok, $"Gaze ({(skinned ? "bind" : "estimated")}): {label}");
            try
            {
                actor.rotation = Quaternion.Euler(0f, 31f, 0f);
                var rig = Joint(actor, "Holder", Vector3.zero);
                rig.gameObject.AddComponent<ImportedDancer>();
                rig.localScale = new Vector3(-1.3f, 0.8f, 1.6f);
                rig.localRotation = Quaternion.Euler(0f, 12f, 90f);
                var decoy = Joint(rig, "Eye_L", Vector3.zero);
                var hip = Joint(rig, "Hips", Vector3.up);
                var head = Joint(hip, "Head", Vector3.up);
                var armL = Joint(hip, "LeftUpperArm", new Vector3(-0.3f, 0.8f, 0));
                var armR = Joint(hip, "RightUpperArm", new Vector3(0.3f, 0.8f, 0));
                head.localRotation = Quaternion.Euler(0, 45, 90);
                var swivel = Joint(head, "Unskinned swivel", Vector3.zero);
                var left = Joint(swivel, "Eye_L", Quaternion.Inverse(head.localRotation) * new Vector3(-0.06f, 0, 0.1f));
                var right = Joint(swivel, "Eye_R", Quaternion.Inverse(head.localRotation) * new Vector3(0.06f, 0, 0.1f));
                left.localRotation = Quaternion.Euler(0, 90, 0);
                right.localRotation = Quaternion.Euler(0, -90, 0);
                var straight = hip.TransformVector(Vector3.forward);
                var axisL = left.InverseTransformVector(straight);
                var axisR = right.InverseTransformVector(straight);
                Quaternion bindHead = head.localRotation;
                if (skinned)
                {
                    // No mesh contains the entire rig. The swivel is not in either palette.
                    Bind(Joint(rig, "Body skin", Vector3.down), hip, head, armL, armR);
                    Bind(Joint(rig, "Face skin", Vector3.right), head, left, right);
                    head.localRotation = Quaternion.Euler(0, -45, 0);
                    swivel.localRotation = Quaternion.Euler(0, 50, 0);
                    left.localRotation = Quaternion.identity;
                }
                var l = studio.ForActor(actor);
                Require(l.LeftEye.Node == left && l.RightEye.Node == right, "ignore unrelated duplicate eye");
                head.localRotation = bindHead;
                var target = head.position + hip.TransformVector(new Vector3(0.13f, 0.06f, 1.2f));
                var camera = Joint(actor, "Target", actor.InverseTransformPoint(target)).gameObject.AddComponent<Camera>();
                camera.enabled = false;
                studio._viewCamera = camera;
                l.Data.acting = new Acting { head = l.Head.Key, gaze = GazeMode.Camera, weight = 1f };
                void Aligned()
                {
                    float Dot(Transform eye, Vector3 axis) => Vector3.Dot(eye.TransformVector(axis).normalized,
                        (camera.transform.position - eye.position).normalized);
                    Require(Dot(left, axisL) > 0.99999f && Dot(right, axisR) > 0.99999f &&
                        decoy.localRotation == Quaternion.identity, "independent axes and convergence");
                }
                foreach (float turn in new[] { 23f, -17f, 23f })
                {
                    studio.BeforeSample();
                    swivel.localRotation = Quaternion.Euler(turn / 2, turn, 0);
                    var sample = Quaternion.Euler(0, 90 + turn, 0);
                    left.localRotation = sample;
                    right.localRotation = Quaternion.Euler(turn, -90, 0);
                    camera.transform.position = target;
                    studio.Apply(); studio.Apply(); Aligned();
                    camera.transform.position = target + hip.TransformVector(Vector3.left * 0.25f);
                    studio.Apply(); Aligned();
                    studio.BeforeSample();
                    Require(Quaternion.Angle(left.localRotation, sample) < 0.05f, "release after camera movement");
                }
                var anchor = actor.InverseTransformPoint(hip.position);
                var hold = new Acting();
                l.SetRoot(ref hold, RootMode.InPlace);
                l.Data.acting = hold;
                hip.position = actor.TransformPoint(anchor + new Vector3(0.4f, 0.3f, -0.6f));
                var sampled = hip.localPosition;
                studio.Apply();
                Require(Vector3.Distance(actor.InverseTransformPoint(hip.position), anchor + Vector3.up * 0.3f) < 0.0001f,
                    "hold dancer XZ through a rolled mirrored holder");
                studio.Clear();
                Require(Vector3.Distance(hip.localPosition, sampled) < 0.0001f, "release in-place root");
            }
            finally
            {
                studio.Clear();
                UnityEngine.Object.DestroyImmediate(actor.gameObject);
                foreach (var mesh in meshes) UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        [UnityEditor.MenuItem("Tools/ProSek/Check Pose Studio")]
        public static void SelfTest()
        {
            static void Require(bool value, string message)
            {
                if (!value) throw new InvalidOperationException("Pose Studio: " + message);
            }

            static Transform Child(Transform parent, string name, Vector3 offset)
            {
                var child = new GameObject(name).transform;
                child.SetParent(parent, false);
                child.localPosition = offset;
                return child;
            }

            var root = new GameObject("Pose Studio test") { hideFlags = HideFlags.HideAndDontSave };
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            var studio = new PoseStudio();
            try
            {
                root.transform.localScale = Vector3.one * 1.3f;
                root.transform.rotation = Quaternion.Euler(0f, 27f, 0f);
                var upper = Child(root.transform, "Upper", Vector3.up);
                var middle = Child(upper, "Mid", Vector3.right);
                var end = Child(middle, "End", Vector3.right);
                var other = Child(root.transform, "Upper", Vector3.back);
                var skin = other.gameObject.AddComponent<SkinnedMeshRenderer>();
                mesh.vertices = new[] { Vector3.zero, Vector3.up, Vector3.right };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.AddBlendShapeFrame("Face.Eye_Close", 1f, new Vector3[3], null, null);
                mesh.AddBlendShapeFrame("Unrelated", 100f, new Vector3[3], null, null);
                skin.sharedMesh = mesh;
                skin.SetBlendShapeWeight(0, 0.25f);
                var l = studio.ForActor(root.transform);
                l.SelectTip(l.Bones.Find(b => b.Node == end));
                Require(l.TryPin(out var pin), "arbitrary chain");
                pin.offset = new Vector3(-1f, 1f, 0f);
                l.Data.pins.Add(pin);
                l.Data.joints.Add(new JointEdit { bone = l.Start.Key, turn = new Vector3(0f, 0f, 15f) });
                l.Data.joints.Add(new JointEdit { bone = l.Bones.Find(b => b.Node == other).Key, move = Vector3.up });
                l.UsePreset(l.Presets.Find(p => p.Name == "Blink"));
                l.Data = Decode(JsonUtility.ToJson(l.Data), l);
                studio.Apply();
                var goal = root.transform.TransformPoint(pin.origin + pin.offset);
                Require(Vector3.Distance(end.position, goal) < 0.001f, "IK target");
                Require(skin.GetBlendShapeWeight(0) == 1f, "authored morph scale");
                for (int i = 0; i < 12; ++i) studio.Apply();
                Require(other.localPosition == Vector3.back + Vector3.up && Vector3.Distance(end.position, goal) < 0.001f, "paused drift");
                skin.SetBlendShapeWeight(1, 42f);
                studio.BeforeSample();
                Require(upper.localRotation == Quaternion.identity && middle.localRotation == Quaternion.identity &&
                        other.localPosition == Vector3.back && skin.GetBlendShapeWeight(0) == 0.25f, "base not restored");
                var sampled = Quaternion.Euler(8f, 13f, 21f);
                upper.localRotation = sampled;
                skin.SetBlendShapeWeight(0, 0.75f);
                studio.Apply();
                l.StepBack();
                studio.Apply();
                Require(skin.GetBlendShapeWeight(0) == 0.75f, "undo on new sample");
                // Another writer can own an untouched axis even while our Y edit is live.
                other.localPosition += Vector3.right;
                studio.Clear();
                Require(Quaternion.Angle(upper.localRotation, sampled) < 0.05f && other.localPosition == Vector3.back + Vector3.right &&
                        skin.GetBlendShapeWeight(1) == 42f, "clear modified unrelated state");
                Debug.Log("[ProSek] Pose Studio check passed.");
            }
            finally
            {
                studio.Clear();
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }
    }
}
#endif
