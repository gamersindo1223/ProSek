using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProSek.Viewer
{
    internal sealed partial class PoseStudio
    {
        sealed class Bone
        {
            public Transform Node, ParentNode, Owner;
            public Bone Parent;
            public string Key, Name;
            public float Span;
            public bool Bound => Node && ParentNode && Owner && Node.parent == ParentNode && Node.IsChildOf(Owner);
            public bool Moved, Turned, Scaled, Body, Skinned;
            public Vector3 BasePosition, LastPosition, BaseScale, LastScale;
            public Quaternion? Rest;
            public Vector2 ScreenPoint;
            public bool Projected;
            public Quaternion BaseRotation, LastRotation;
        }

        sealed class Shape
        {
            public SkinnedMeshRenderer Skin;
            public Transform Owner;
            public Mesh Mesh;
            public int Index;
            public string Key, Name, Label;
            public float Unit, Min, Max, BaseWeight, LastWeight;
            public bool Bound => Skin && Mesh && Owner && Skin.transform.IsChildOf(Owner) &&
                                 Skin.sharedMesh == Mesh && Index < Mesh.blendShapeCount;
        }

        sealed class Preset
        {
            public readonly string Name;
            public readonly List<Morph> Channels = new();
            public Preset(string name) { Name = name; }
        }

        static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);
        static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);

        // Encode separator characters, not absolute paths or instance IDs. Only siblings
        // with identical names contribute to the ordinal, so unrelated props can change.
        static string Escape(string s) => s.Replace("%", "%25").Replace("/", "%2F")
            .Replace("#", "%23").Replace(":", "%3A");

        sealed partial class Layer
        {
            public readonly List<Bone> Bones = new();
            public readonly Dictionary<string, Bone> ByBone = new(StringComparer.Ordinal);
            public readonly List<Shape> Shapes = new();
            public readonly Dictionary<string, Shape> ByShape = new(StringComparer.Ordinal);
            public readonly List<Preset> Presets = new();
            public readonly List<(string name, Bone tip, Bone mid, Bone start)> Limbs = new();

            void Discover()
            {
                var nodes = new Dictionary<Transform, Bone>();
                var names = new Dictionary<string, Bone>(StringComparer.OrdinalIgnoreCase);
                var siblings = new Dictionary<(Transform, string), int>();
                // Use the actual render rig, including inactive children. Keep the dancer's
                // staging root (or import holder) as the reference frame, not an FK bone.
                foreach (var t in Rig.GetComponentsInChildren<Transform>(true))
                {
                    if (t == Rig) continue;
                    var parent = t.parent;
                    nodes.TryGetValue(parent, out var ancestor);
                    string name = t.name;
                    siblings.TryGetValue((parent, name), out int ordinal);
                    siblings[(parent, name)] = ordinal + 1;
                    var b = new Bone
                    {
                        Node = t, ParentNode = parent, Parent = ancestor, Owner = Actor,
                        Name = ordinal == 0 ? name : name + " #" + (ordinal + 1),
                        Key = (ancestor?.Key ?? "") + "/" + Escape(name) + "#" + ordinal,
                        Span = t.localPosition.magnitude
                    };
                    if (b.Span < 1e-5f && t.childCount > 0) b.Span = t.GetChild(0).localPosition.magnitude;
                    if (!Finite(b.Span) || b.Span < 1e-5f) b.Span = 0.1f;
                    Bones.Add(b);
                    nodes.Add(t, b);
                    ByBone.Add(b.Key, b);
                    names.TryAdd(Token(name), b);
                }
                BindLimbs(nodes, names);
                if (Bones.Count > 0) Select(Head ?? Bones[0], false);
                if (Limbs.Count > 0) SelectTip(Limbs[0].tip);

                var ordinals = new Dictionary<Transform, int>();
                foreach (var skin in Rig.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var t = skin.transform;
                    ordinals.TryGetValue(t, out int number);
                    ordinals[t] = number + 1;
                    if (!skin.sharedMesh) continue;
                    BindRest(skin, nodes);
                    if (skin.sharedMesh.blendShapeCount == 0) continue;
                    string path = t == Rig ? "" : nodes[t].Key;
                    BindShapes(skin, path + ":" + number + ":");
                }
                BindGaze();
            }

            static string Token(string s) => s.Replace("_", "").Replace(" ", "").Replace("-", "").Replace(".", "");

            // An accessory or a hidden mesh can have another Eye_L. Prefer an eye
            // in the mapped head hierarchy before accepting an unscoped name.
            Bone NamedEye(string side, Bone fallback)
            {
                if (Head == null || (fallback != null && fallback.Node.IsChildOf(Head.Node))) return fallback;
                foreach (var b in Bones)
                {
                    if (!b.Node.IsChildOf(Head.Node)) continue;
                    string name = Token(b.Node.name);
                    if (name.Equals(side + "Eye", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals(side + "Eyeball", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Eye" + side[0], StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Eyeball" + side[0], StringComparison.OrdinalIgnoreCase)) return b;
                }
                return fallback;
            }

            void BindLimbs(Dictionary<Transform, Bone> nodes, Dictionary<string, Bone> names)
            {
                // Prefer the same rig maps as ImportedDancer. Valid ancestors are checked
                // below; no Humanoid avatar, T-pose or particular bone axis is required.
                Dictionary<string, Transform> aliases = null;
                var pmx = Rig.GetComponentInChildren<PmxVrmAssets>(true);
                var gmdl = Rig.GetComponentInChildren<GmdlAssets>(true);
                if (pmx) aliases = PmxVrmImport.Bones(pmx.gameObject);
                else if (gmdl) aliases = GmdlImport.Bones(gmdl.gameObject);
                Animator human = null;
                foreach (var a in Rig.GetComponentsInChildren<Animator>(true))
                    if (a.avatar && a.avatar.isValid && a.isHuman) { human = a; break; }

                Bone Get(HumanBodyBones id, string native, string eyeSide = null)
                {
                    string key = id.ToString();
                    Transform t = null;
                    if (aliases != null) aliases.TryGetValue(key, out t);
                    if (!t && human) t = human.GetBoneTransform(id);
                    if (t && nodes.TryGetValue(t, out var mapped)) return mapped;
                    if (!names.TryGetValue(native, out var found) && !names.TryGetValue(key, out found))
                    {
                        if (native.StartsWith("Left", StringComparison.Ordinal)) names.TryGetValue(native.Substring(4) + "L", out found);
                        if (native.StartsWith("Right", StringComparison.Ordinal)) names.TryGetValue(native.Substring(5) + "R", out found);
                    }
                    return eyeSide != null ? NamedEye(eyeSide, found) : found;
                }

                void Add(string label, Bone start, Bone mid, Bone tip)
                {
                    if (tip == null) return;
                    if (!Chain(start, mid, tip))
                    {
                        mid = NextJoint(tip);
                        start = NextJoint(mid);
                    }
                    if (Chain(start, mid, tip)) Limbs.Add((label, tip, mid, start));
                }

                Head = Get(HumanBodyBones.Head, "Head");
                Hip = Get(HumanBodyBones.Hips, "Hip");
                LeftEye = Get(HumanBodyBones.LeftEye, "LeftEye", "Left") ?? Get(HumanBodyBones.LeftEye, "LeftEyeball");
                RightEye = Get(HumanBodyBones.RightEye, "RightEye", "Right") ?? Get(HumanBodyBones.RightEye, "RightEyeball");
                // Incomplete hand chains can still supply a reliable shoulder line.
                _leftArm = Get(HumanBodyBones.LeftUpperArm, "LeftArm");
                _rightArm = Get(HumanBodyBones.RightUpperArm, "RightArm");
                Add("L hand", _leftArm, Get(HumanBodyBones.LeftLowerArm, "LeftElbow"), Get(HumanBodyBones.LeftHand, "LeftWrist"));
                Add("R hand", _rightArm, Get(HumanBodyBones.RightLowerArm, "RightElbow"), Get(HumanBodyBones.RightHand, "RightWrist"));
                Add("L foot", Get(HumanBodyBones.LeftUpperLeg, "LeftThigh"), Get(HumanBodyBones.LeftLowerLeg, "LeftKnee"), Get(HumanBodyBones.LeftFoot, "LeftAnkle"));
                Add("R foot", Get(HumanBodyBones.RightUpperLeg, "RightThigh"), Get(HumanBodyBones.RightLowerLeg, "RightKnee"), Get(HumanBodyBones.RightFoot, "RightAnkle"));
                BindBody(names);
            }

            void BindShapes(SkinnedMeshRenderer skin, string prefix)
            {
                var mesh = skin.sharedMesh;
                var lookup = new Dictionary<string, Shape>(StringComparer.Ordinal);
                string label = skin.name;
                for (int i = 0; i < mesh.blendShapeCount; ++i)
                {
                    string name = mesh.GetBlendShapeName(i) ?? "";
                    int frames = mesh.GetBlendShapeFrameCount(i);
                    float lo = frames > 0 ? Mathf.Min(0f, mesh.GetBlendShapeFrameWeight(i, 0)) : 0f;
                    float hi = frames > 0 ? Mathf.Max(0f, mesh.GetBlendShapeFrameWeight(i, frames - 1)) : 100f;
                    float unit = hi > 0f ? hi : -lo;
                    if (!Finite(unit) || !Finite(lo) || unit <= 0f) { lo = 0f; unit = hi = 100f; }
                    var shape = new Shape
                    {
                        Skin = skin, Mesh = mesh, Owner = Actor, Index = i, Name = name, Label = label,
                        Key = prefix + Escape(name), Unit = unit, Min = lo / unit, Max = hi / unit
                    };
                    if (ByShape.ContainsKey(shape.Key)) shape.Key += "#" + i;
                    ByShape.Add(shape.Key, shape);
                    Shapes.Add(shape);
                    if (shape.Max > 0) lookup.TryAdd(SekaiFaceReader.ShortName(name), shape);
                }

                // One matching variant per region per renderer, preferring a combined
                // shape over its L/R alternatives. Never synthesize missing morphs.
                void Part(string preset, float strength, params string[] options)
                {
                    foreach (string key in options)
                    {
                        lookup.TryGetValue(key, out var a);
                        Shape b = null;
                        if (a == null)
                        {
                            if (!lookup.TryGetValue(key + "l", out a)) lookup.TryGetValue(key + "left", out a);
                            if (!lookup.TryGetValue(key + "r", out b)) lookup.TryGetValue(key + "right", out b);
                        }
                        if (a == null && b == null) continue;
                        var p = Presets.Find(x => x.Name == preset);
                        if (p == null) Presets.Add(p = new Preset(preset));
                        if (a != null) p.Channels.Add(new Morph { shape = a.Key, value = strength, preset = true });
                        if (b != null) p.Channels.Add(new Morph { shape = b.Key, value = strength, preset = true });
                        return;
                    }
                }
                Part("Smile", 0.85f, "mouthhappy", "mouthniko", "mouthsmile", "mouthsmile01", "mouthsmily01", "facmthsmile", "msmile", "smile", "happy", "joy", "笑い");
                Part("Smile", 0.55f, "eyehappy", "eyesmile", "esmile", "eyenagomi");
                Part("Smile", 0.6f, "eyeblowhappy", "eyeblowsmile", "browsmily", "facebrrelax");
                Part("Blink", 1f, "eyeclose", "eyeblink", "blink", "faceyeclose", "eclose", "eyewinkb", "eyewink", "まばたき");
                Part("Wink L", 1f, "eyeclosel", "eyewinkl", "eyeblinkleft", "blinkleft", "blinkl", "faceyelwink", "eclosel", "eyewinkbl", "ウィンク");
                Part("Wink R", 1f, "eyecloser", "eyewinkr", "eyeblinkright", "blinkright", "blinkr", "faceyerwink", "ecloser", "eyewinkbr", "ウィンク右");
                Part("Sad", 0.8f, "mouthsad", "mouthmu", "mouthfrown", "facmthdown", "mennui", "sad", "sorrow");
                Part("Sad", 0.65f, "eyesad", "eyewail", "esad", "faceyesad");
                Part("Sad", 0.85f, "eyeblowsad", "eyeblowkomari", "browtrouble", "facebrsad", "困る");
                Part("Angry", 0.8f, "mouthfukigen", "mouthangry", "mouthangry01", "facmthangry", "manger", "angry", "怒り");
                Part("Angry", 0.7f, "eyechikara", "eyeangry", "eyehostility", "eanger", "faceyeangry");
                Part("Angry", 0.85f, "eyeblowikari", "browangry", "facebrangry", "browdown");
                Part("Surprise", 0.8f, "mouthodoroki", "mouthsurprise", "mouthopen01", "jawopen", "mscared", "surprised", "びっくり");
                Part("Surprise", 0.9f, "eyebikkuri", "eyewup", "eyewide", "estare", "faceyeopen");
                Part("Surprise", 0.7f, "eyeblowup", "browup", "browinnerup", "facebrup");
            }

            public void UsePreset(Preset p)
            {
                Checkpoint();
                Data.morphs.RemoveAll(m => m.preset);
                foreach (var m in p.Channels)
                {
                    int i = Data.MorphIndex(m.shape);
                    if (i >= 0) Data.morphs[i] = m;
                    else Data.morphs.Add(m);
                }
            }

            // Skip coincident twist/helper joints by default. The UI can explicitly
            // choose any two ancestors, including chains with intermediate transforms.
            static Bone NextJoint(Bone child)
            {
                if (child == null || !child.Bound) return null;
                for (var b = child.Parent; b != null; b = b.Parent)
                    if (b.Bound && (b.Node.position - child.Node.position).sqrMagnitude > 1e-12f) return b;
                return null;
            }

            public static bool Chain(Bone start, Bone mid, Bone tip) => start != null && mid != null && tip != null &&
                start != mid && mid != tip && start.Bound && mid.Bound && tip.Bound &&
                mid.Node.IsChildOf(start.Node) && tip.Node.IsChildOf(mid.Node);

            public void SelectTip(Bone tip)
            {
                Tip = tip;
                int index = Data.PinIndex(tip.Key);
                if (index >= 0)
                {
                    Middle = ByBone[Data.pins[index].middle];
                    Start = ByBone[Data.pins[index].start];
                    return;
                }
                foreach (var limb in Limbs)
                    if (tip == limb.tip) { Middle = limb.mid; Start = limb.start; return; }
                Middle = NextJoint(tip);
                Start = NextJoint(Middle);
            }

            static Vector3 Perpendicular(Vector3 axis, Vector3 hint)
            {
                var side = Vector3.ProjectOnPlane(hint, axis);
                if (side.sqrMagnitude < 1e-10f)
                    side = Vector3.ProjectOnPlane(Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.forward, axis);
                return side.normalized;
            }

            public bool TryPin(out Pin pin)
            {
                pin = default;
                if (!Chain(Start, Middle, Tip)) return false;
                var a = Start.Node.position;
                var b = Middle.Node.position;
                var c = Tip.Node.position;
                if ((a - b).sqrMagnitude < 1e-12f || (c - b).sqrMagnitude < 1e-12f) return false;
                var axis = (c - a).normalized;
                if (axis == Vector3.zero) axis = Perpendicular((b - a).normalized, Actor.up);
                pin = new Pin
                {
                    start = Start.Key, middle = Middle.Key, end = Tip.Key,
                    origin = Actor.InverseTransformPoint(c), weight = 1f,
                    pole = Actor.InverseTransformDirection(Perpendicular(axis, (b - a).normalized))
                };
                return Finite(pin.origin) && Finite(pin.pole);
            }

            bool Solve(Pin pin)
            {
                if (!ByBone.TryGetValue(pin.start, out var upper) || !ByBone.TryGetValue(pin.middle, out var lower) ||
                    !ByBone.TryGetValue(pin.end, out var tip) || !Chain(upper, lower, tip)) return false;
                Transform root = upper.Node, mid = lower.Node, end = tip.Node;
                // Solve in the upper bone's parent space, cancelling scale/mirroring
                // inherited from model wrappers. Never stretch the bones to reach.
                var frame = root.parent;
                Vector3 a = root.localPosition, b = frame.InverseTransformPoint(mid.position), c = frame.InverseTransformPoint(end.position);
                var target = frame.InverseTransformPoint(Actor.TransformPoint(pin.origin + pin.offset));
                float u = (b - a).magnitude, v = (c - b).magnitude, distance = (target - a).magnitude;
                if (!Finite(u + v + distance) || u < 1e-6f || v < 1e-6f) return false;
                var axis = distance > 1e-6f ? (target - a) / distance : (c - a).normalized;
                if (axis == Vector3.zero) axis = Perpendicular((b - a) / u, frame.InverseTransformVector(Actor.up));
                float reach = Mathf.Clamp(distance, Mathf.Max(Mathf.Abs(u - v), 1e-6f), u + v);
                float along = Mathf.Clamp((u * u - v * v + reach * reach) / (2f * reach), -u, u);
                float height = Mathf.Sqrt(Mathf.Max(0f, u * u - along * along));
                var hint = frame.InverseTransformVector(Actor.TransformDirection(pin.pole));
                var bend = Quaternion.AngleAxis(pin.swivel, axis) * Perpendicular(axis, hint.normalized);
                var elbow = axis * along + bend * height;
                if (!Finite(elbow)) return false;
                var r0 = root.localRotation;
                var m0 = mid.localRotation;
                Capture(upper, false, true);
                Capture(lower, false, true);
                root.localRotation = Quaternion.FromToRotation((b - a) / u, elbow / u) * r0;
                var parent = mid.parent;
                var from = parent.InverseTransformPoint(end.position) - mid.localPosition;
                var to = parent.InverseTransformPoint(frame.TransformPoint(a + axis * reach)) - mid.localPosition;
                if (!Finite(from) || !Finite(to) || from.sqrMagnitude < 1e-12f || to.sqrMagnitude < 1e-12f)
                {
                    root.localRotation = r0;
                    return false;
                }
                var solved = Quaternion.FromToRotation(from.normalized, to.normalized) * m0;
                root.localRotation = Quaternion.Slerp(r0, root.localRotation, pin.weight);
                mid.localRotation = Quaternion.Slerp(m0, solved, pin.weight);
                return true;
            }
        }
    }
}
