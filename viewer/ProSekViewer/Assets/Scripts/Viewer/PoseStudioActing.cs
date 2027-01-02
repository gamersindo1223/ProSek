using System;
using System.Collections.Generic;
using UnityEngine;

namespace ProSek.Viewer
{
    internal sealed partial class PoseStudio
    {
        enum RootMode { Animated, InPlace, Locked }
        enum GazeMode { Off, Target, Camera }

        // Anchors are intentional locks, never world transforms or scene object references.
        [Serializable]
        struct Acting
        {
            public bool reference, lockHead;
            public RootMode rootMode;
            public GazeMode gaze;
            public string head, root;
            public Quaternion headInActor, rootRotation;
            public Vector3 rootPosition, target;
            public float weight;
            public int Count => (reference ? 1 : 0) + (lockHead ? 1 : 0) +
                (rootMode != RootMode.Animated ? 1 : 0) + (gaze != GazeMode.Off ? 1 : 0);
        }

        sealed partial class Layer
        {
            public Bone Head, Hip, LeftEye, RightEye, MotionRoot;
            readonly List<Bone> _body = new();
            readonly List<(Shape shape, Vector2 direction)> _looks = new();
            Vector3? _cameraPoint;
            Quaternion _faceBasis = Quaternion.identity;
            Bone _leftArm, _rightArm;
            // Maps head-space vectors into each eye's own local bind axes. Keep
            // this separate from eye.Rest: a swivel parent need not be skinned.
            Matrix4x4? _leftAxes, _rightAxes;
            Vector3 _leftForward, _rightForward;
            bool _faceCalibrated;
            public string GazeReference => _looks.Count > 0 ? "Directional shapes" :
                (LeftEye == null || _leftAxes.HasValue) && (RightEye == null || _rightAxes.HasValue) && _faceCalibrated
                    ? "Bind axes" : "Estimated axes";
            public bool HasEyes => _looks.Count != 0 || LeftEye != null || RightEye != null;
            public bool CanReference => Limbs.Count != 0 || _body.Exists(b => b.Rest.HasValue);

            void BindBody(Dictionary<string, Bone> names)
            {
                // Native tracks animate Position, not PositionOffset (height/heel correction).
                // Imports retarget on the hip or on the shared hip/waist parent.
                MotionRoot = Hip;
                if (Hip != null)
                {
                    if (Rig == Actor && names.TryGetValue("Position", out var pos) && Hip.Node.IsChildOf(pos.Node))
                        MotionRoot = pos;
                    else if (Hip.Parent != null && names.TryGetValue("Waist", out var waist))
                    {
                        if (waist.Parent == Hip.Parent) MotionRoot = Hip.Parent;
                        else if (Rig != Actor && Hip.Parent.Parent != null)
                            foreach (Transform sibling in Hip.Parent.Node)
                                if (sibling.name.StartsWith("+PelvisTwist", StringComparison.OrdinalIgnoreCase))
                                    MotionRoot = Hip.Parent;
                    }
                }
                void Mark(Bone b)
                {
                    for (; b != null && b != MotionRoot && !b.Body; b = b.Parent)
                    {
                        b.Body = true;
                        if (b == Hip) break;
                    }
                }
                Mark(Head);
                foreach (var limb in Limbs) Mark(limb.tip);
                foreach (var b in Bones) if (b.Body) _body.Add(b);
                if (Head == null || Hip == null) return;
                if (Rig == Actor && Token(Hip.ParentNode.name).Equals("PositionOffset", StringComparison.OrdinalIgnoreCase))
                {
                    _faceBasis = Quaternion.Euler(0f, 0f, 90f); // native +Y points right, +Z forward
                    return;
                }
                // Generic rigs: use geometry until we find reliable bind data. Work
                // in head space so mirrored or scaled model holders cancel out.
                Vector3 Point(Bone b) => Head.Node.InverseTransformPoint(b.Node.position);
                if (LeftEye != null && RightEye != null && FaceBasis(-Point(Hip), Point(RightEye) - Point(LeftEye))) return;
                if (_leftArm != null && _rightArm != null) FaceBasis(-Point(Hip), Point(_rightArm) - Point(_leftArm));
            }

            static bool Direction(Vector3 v) => Finite(v) && v.sqrMagnitude > 1e-12f && Finite(v.sqrMagnitude);

            bool FaceBasis(Vector3 up, Vector3 right)
            {
                if (!Direction(up) || !Direction(right)) return false;
                var forward = Vector3.Cross(right.normalized, up.normalized);
                if (forward.sqrMagnitude <= 1e-6f) return false;
                _faceBasis = Quaternion.LookRotation(forward, up);
                return true;
            }

            // Recover parent-space rotations from the *same mesh's* inverse bind matrices.
            // No Animator.Rebind, clip seeks, or snapshots of an arbitrary animation frame.
            void BindRest(SkinnedMeshRenderer skin, Dictionary<Transform, Bone> nodes)
            {
                var bones = skin.bones;
                if (bones.Length == 0) return;
                var bind = skin.sharedMesh.bindposes;
                var indices = new Dictionary<Transform, int>();
                for (int i = 0; i < bones.Length; ++i)
                {
                    if (!bones[i] || !nodes.TryGetValue(bones[i], out var bone)) continue;
                    bone.Skinned = true;
                    if (i < bind.Length && Finite(bind[i].determinant) && Mathf.Abs(bind[i].determinant) > 1e-12f) indices[bone.Node] = i;
                }
                void ReadRest(Bone bone)
                {
                    if (bone == null || bone.Rest.HasValue || !indices.TryGetValue(bone.Node, out int i) ||
                        !indices.TryGetValue(bone.ParentNode, out int p)) return;
                    var local = bind[p] * bind[i].inverse;
                    var forward = local.MultiplyVector(Vector3.forward) * Mathf.Sign(bone.Node.localScale.z);
                    var up = local.MultiplyVector(Vector3.up) * Mathf.Sign(bone.Node.localScale.y);
                    if (Finite(forward) && Finite(up) && Vector3.Cross(forward.normalized, up.normalized).sqrMagnitude > 1e-6f)
                        bone.Rest = Quaternion.LookRotation(forward, up);
                }
                foreach (var bone in _body) ReadRest(bone);
                ReadRest(LeftEye);
                ReadRest(RightEye);
                if (Head == null || !indices.TryGetValue(Head.Node, out int h)) return;
                // A separate face mesh may contain both eyes and head, but no torso.
                // Compute relative maps within this mesh only, never across renderers.
                if (!_leftAxes.HasValue && LeftEye != null && indices.TryGetValue(LeftEye.Node, out int le))
                    _leftAxes = bind[le] * bind[h].inverse;
                if (!_rightAxes.HasValue && RightEye != null && indices.TryGetValue(RightEye.Node, out int re))
                    _rightAxes = bind[re] * bind[h].inverse;
                if (_faceCalibrated || Hip == null || !indices.TryGetValue(Hip.Node, out int hip)) return;
                Vector3 Point(int index) => (bind[h] * bind[index].inverse).MultiplyPoint3x4(Vector3.zero);
                bool Calibrate(Bone left, Bone right) => left != null && right != null &&
                    indices.TryGetValue(left.Node, out int l) && indices.TryGetValue(right.Node, out int r) &&
                    FaceBasis(-Point(hip), Point(r) - Point(l));
                _faceCalibrated = Calibrate(_leftArm, _rightArm) || Calibrate(LeftEye, RightEye);
            }

            void BindGaze()
            {
                // No shared bind: record a single neutral direction at discovery,
                // not the changing animated rotation on every frame. Prefer local
                // bind rotation over the discovery sample when it is available.
                Vector3 Neutral(Bone eye, Matrix4x4? axes)
                {
                    if (Head == null || eye == null) return Vector3.zero;
                    Vector3 forward = _faceBasis * Vector3.forward;
                    if (axes.HasValue) return axes.Value.MultiplyVector(forward);
                    var local = eye.ParentNode.InverseTransformVector(Head.Node.TransformVector(forward));
                    local = Quaternion.Inverse(eye.Rest ?? eye.Node.localRotation) * local;
                    Vector3 s = eye.Node.localScale;
                    if (s.x == 0 || s.y == 0 || s.z == 0) return Vector3.zero;
                    return new Vector3(local.x / s.x, local.y / s.y, local.z / s.z);
                }
                _leftForward = Neutral(LeftEye, _leftAxes);
                _rightForward = Neutral(RightEye, _rightAxes);
                // Prefer the rig's own directional shapes. Don't also turn an eye bone
                // (some rigs use that transform for an entire lid assembly).
                foreach (var s in Shapes)
                {
                    if (s.Max <= 0f) continue;
                    switch (SekaiFaceReader.ShortName(s.Name))
                    {
                        case "lookleft": case "pupill": case "pupilleft": _looks.Add((s, Vector2.left)); break;
                        case "lookright": case "pupilr": case "pupilright": _looks.Add((s, Vector2.right)); break;
                        case "lookup": case "pupilup": _looks.Add((s, Vector2.up)); break;
                        case "lookdown": case "pupildown": _looks.Add((s, Vector2.down)); break;
                    }
                }
            }

            public void TrackCamera(Camera camera)
            {
                if (!Enabled || Data.acting.gaze != GazeMode.Camera) return;
                Vector3? point = camera ? camera.transform.position : (Vector3?)null;
                if (_cameraPoint != point) { _cameraPoint = point; Dirty = true; }
            }

            public void SetRoot(ref Acting a, RootMode mode)
            {
                if (mode != RootMode.Animated && a.rootMode == RootMode.Animated)
                {
                    a.root = MotionRoot.Key;
                    a.rootPosition = MotionRoot.Moved ? MotionRoot.BasePosition : MotionRoot.Node.localPosition;
                    a.rootRotation = MotionRoot.Turned ? MotionRoot.BaseRotation : MotionRoot.Node.localRotation;
                }
                a.rootMode = mode;
            }

            void Align(Bone bone, Bone child, Vector3 worldAxis)
            {
                if (!bone.Bound || !child.Bound) return;
                var parent = bone.ParentNode;
                var from = parent.InverseTransformVector(child.Node.position - bone.Node.position);
                var to = parent.InverseTransformVector(worldAxis);
                if (!Finite(from) || !Finite(to) || from.sqrMagnitude < 1e-12f || to.sqrMagnitude < 1e-12f) return;
                Capture(bone, false, true);
                bone.Node.localRotation = Quaternion.FromToRotation(from.normalized, to.normalized) * bone.Node.localRotation;
            }

            void ApplyBody(Acting a)
            {
                if (a.rootMode != RootMode.Animated)
                {
                    if (MotionRoot == null || !MotionRoot.Bound) ++Skipped;
                    else
                    {
                        bool full = a.rootMode == RootMode.Locked;
                        Capture(MotionRoot, true, full);
                        var position = a.rootPosition;
                        if (!full)
                        {
                            // Hold the dancer's XZ, not the axes of a rolled/scaled
                            // importer wrapper. Preserve only the sampled rise.
                            var parent = MotionRoot.ParentNode;
                            var delta = Actor.InverseTransformVector(parent.TransformVector(MotionRoot.BasePosition - position));
                            var rise = parent.InverseTransformVector(Actor.TransformVector(Vector3.up * delta.y));
                            if (Finite(rise)) position += rise;
                            else { position = MotionRoot.BasePosition; ++Skipped; }
                        }
                        MotionRoot.Node.localPosition = position;
                        if (full) MotionRoot.Node.localRotation = a.rootRotation;
                    }
                }
                if (!a.reference) return;
                foreach (var b in _body)
                {
                    if (!b.Bound || !b.Rest.HasValue) continue;
                    Capture(b, false, true);
                    b.Node.localRotation = b.Rest.Value;
                }
                // A-pose binds and unskinned rigs both need actual limb alignment.
                // Follow the dancer's staging heading; leave face, pins and spring chains alone.
                var frame = MotionRoot != null && MotionRoot != Hip && MotionRoot.Bound && Rig == Actor
                    ? MotionRoot.Node : Actor;
                foreach (var limb in Limbs)
                {
                    var direction = limb.name == "L hand" ? -frame.right : limb.name == "R hand" ? frame.right : -frame.up;
                    Align(limb.start, limb.mid, direction);
                    Align(limb.mid, limb.tip, direction);
                }
            }

            void ApplyActing(Acting a)
            {
                if (!a.lockHead && a.gaze == GazeMode.Off) return;
                if (Head == null || !Head.Bound) { ++Skipped; return; }
                if (a.lockHead)
                {
                    Capture(Head, false, true);
                    Head.Node.rotation = Actor.rotation * a.headInActor;
                }
                if (a.gaze == GazeMode.Off || a.weight <= 0f) return;
                if (a.gaze == GazeMode.Camera && !_cameraPoint.HasValue) { ++Skipped; return; }
                Vector3 target = a.gaze == GazeMode.Camera ? _cameraPoint.Value : Actor.TransformPoint(a.target);
                if (_looks.Count == 0 && HasEyes)
                {
                    AimEye(LeftEye, _leftForward, target, a.weight);
                    AimEye(RightEye, _rightForward, target, a.weight);
                    return;
                }
                if (!Angles(Head.Node.position, target, out var angles)) return;
                if (_looks.Count != 0)
                {
                    var look = new Vector2(Mathf.Clamp(angles.x / 30f, -1f, 1f), Mathf.Clamp(angles.y / 20f, -1f, 1f));
                    foreach (var (s, dir) in _looks)
                    {
                        if (!s.Bound || Data.MorphIndex(s.Key) >= 0) continue; // explicit face pins win
                        var value = Mathf.Max(0f, Vector2.Dot(look, dir)) * s.Max * s.Unit;
                        WriteShape(s, Mathf.Lerp(s.Skin.GetBlendShapeWeight(s.Index), value, a.weight));
                    }
                    return;
                }
                if (!a.lockHead)
                    Aim(Head, _faceBasis * Vector3.forward, angles, 65f, 35f, a.weight);
            }

            bool Angles(Vector3 origin, Vector3 target, out Vector2 angles)
            {
                angles = default;
                var aim = Quaternion.Inverse(_faceBasis) * Head.Node.InverseTransformVector(target - origin);
                if (!Direction(aim)) return false;
                angles.x = Mathf.Atan2(aim.x, aim.z) * Mathf.Rad2Deg;
                angles.y = Mathf.Atan2(aim.y, Mathf.Sqrt(aim.x * aim.x + aim.z * aim.z)) * Mathf.Rad2Deg;
                return true;
            }

            void AimEye(Bone eye, Vector3 forward, Vector3 target, float weight)
            {
                if (eye == null) return;
                if (!eye.Bound || !Angles(eye.Node.position, target, out var angles)) { ++Skipped; return; }
                Aim(eye, forward, angles, 30f, 20f, weight);
            }

            void Aim(Bone bone, Vector3 forward, Vector2 angles, float yaw, float pitch, float weight)
            {
                var angle = Quaternion.Euler(-Mathf.Clamp(angles.y, -pitch, pitch), Mathf.Clamp(angles.x, -yaw, yaw), 0f);
                var ray = Head.Node.TransformVector(_faceBasis * (angle * Vector3.forward));
                // Solve each eye from its own origin in its parent's current frame.
                // At full influence an animated swivel or eye cannot bias the aim.
                var neutral = bone == Head ? bone.Node.localRotation : bone.Rest ?? bone.Node.localRotation;
                var from = neutral * Vector3.Scale(bone.Node.localScale, forward);
                var to = bone.ParentNode.InverseTransformVector(ray);
                if (!Direction(from) || !Direction(to)) { ++Skipped; return; }
                Capture(bone, false, true);
                var solved = Quaternion.FromToRotation(from.normalized, to.normalized) * neutral;
                bone.Node.localRotation = Quaternion.Slerp(bone.Node.localRotation, solved, weight);
            }
        }

        void DrawActing(Layer l)
        {
            Acting a = l.Data.acting;
            if (Button(a.reference ? "Release T-pose" : "T-pose  /  rig reference", l.CanReference)) a.reference = !a.reference;
            if (!l.CanReference) GUILayout.Label("No mapped limbs or bind rotations.");
            if (l.MotionRoot != null && l.MotionRoot.Bound)
            {
                GUILayout.Label(Caption("Root motion  /  " + l.MotionRoot.Name, 226f));
                GUILayout.BeginHorizontal();
                if (Button("Follow", a.rootMode != RootMode.Animated)) l.SetRoot(ref a, RootMode.Animated);
                if (Button("Hold XZ", a.rootMode != RootMode.InPlace)) l.SetRoot(ref a, RootMode.InPlace);
                if (Button("Lock", a.rootMode != RootMode.Locked)) l.SetRoot(ref a, RootMode.Locked);
                GUILayout.EndHorizontal();
            }
            else GUILayout.Label("No motion root mapped.");
            if (l.Head != null && l.Head.Bound)
            {
                if (GUILayout.Button(a.lockHead ? "Release head" : "Lock current head direction"))
                {
                    a.lockHead = !a.lockHead;
                    if (a.lockHead)
                    {
                        a.head = l.Head.Key;
                        a.headInActor = Quaternion.Inverse(l.Actor.rotation) * l.Head.Node.rotation;
                    }
                }
                GUILayout.Label(l.HasEyes ? "Gaze  /  eyes" : a.lockHead ? "Head locked; no eye channels." : "Gaze  /  head fallback");
                GUILayout.BeginHorizontal();
                if (Button("Off", a.gaze != GazeMode.Off)) a.gaze = GazeMode.Off;
                if (Button("Target", a.gaze != GazeMode.Target))
                {
                    if (a.gaze == GazeMode.Off) a.weight = 1f;
                    a.head = l.Head.Key;
                    a.gaze = GazeMode.Target;
                    a.target = l.Actor.InverseTransformPoint(l.Head.Node.position) + Vector3.forward * 2f;
                }
                if (Button("Camera", a.gaze != GazeMode.Camera && _viewCamera))
                {
                    if (a.gaze == GazeMode.Off) a.weight = 1f;
                    a.head = l.Head.Key;
                    a.gaze = GazeMode.Camera;
                }
                GUILayout.EndHorizontal();
                if (a.gaze != GazeMode.Off)
                {
                    GUILayout.Label($"{l.GazeReference}  ·  Influence  {a.weight:P0}");
                    a.weight = GUILayout.HorizontalSlider(a.weight, 0f, 1f);
                    if (a.gaze == GazeMode.Target)
                    {
                        GUILayout.Label("Target  /  dancer space");
                        a.target = Axes(a.target, 5f, 0.05f);
                        if (Button("Place at camera", _viewCamera)) a.target = l.Actor.InverseTransformPoint(_viewCamera.transform.position);
                    }
                }
            }
            else GUILayout.Label("No head mapped.");
            if (a.Equals(l.Data.acting)) return;
            l.Checkpoint(GUIUtility.hotControl);
            l.Data.acting = a;
        }
    }
}
