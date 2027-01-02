using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ProSek.Generated;
using UnityEngine;
using UTJ;
using Flag = Sekai.SekaiSpringBone.ColliderFlag;

namespace ProSek.Viewer
{
    /// <summary>One pose layer per CharacterPlayer. Never ticks from Unity's frame clock.</summary>
    internal sealed class NativeSprings
    {
        // Cues can arrive before the first sample, including for an inactive insert. Weak
        // keys avoid retaining an abandoned actor, or aliasing a recycled instance ID.
        sealed class Cue
        {
            public bool Active = true;
            public float Speed = 1f;
            public Vector3 Wind;
            public Cue() { }
        }

        static readonly ConditionalWeakTable<GameObject, Cue> Cues = new();
        readonly List<Rig> _rigs = new();
        bool _enabled = true;

        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                if (value) return;
                foreach (var rig in _rigs)
                {
                    // The studio layer can still cover our rotation until its own
                    // BeforeSample, so defer that particular restore for one pass.
                    rig.Release(true);
                    rig.Reset();
                }
            }
        }

        public int Count { get; private set; }

        internal static void SetCue(GameObject root, bool active, float speed, Vector3 wind)
        {
            if (!root) return;
            var cue = Cues.GetOrCreateValue(root);
            cue.Active = active;
            cue.Speed = float.IsNaN(speed) || float.IsInfinity(speed) ? 1f : Mathf.Max(0f, speed);
            cue.Wind = NativeSpringsSolver.Finite(wind) ? wind : Vector3.zero;
        }

        // ActorCues clears and reissues this every sample. Do not reset particles here.
        internal static void ResetCue(GameObject root)
        {
            if (ReferenceEquals(root, null) || !Cues.TryGetValue(root, out var cue)) return;
            cue.Active = true;
            cue.Speed = 1f;
            cue.Wind = Vector3.zero;
        }

        public void BeforeSample()
        {
            foreach (var rig in _rigs) rig.Release();
        }

        public void Sample(CharacterPlayer dancers, float time)
        {
            if (!dancers) { Clear(); return; }
            SampleRoots(dancers.Dancers, Mathf.Max(0f, time - dancers.StartOffset));
        }

        void SampleRoots(IReadOnlyList<GameObject> roots, float time)
        {
            // Also tolerate a second presentation without an intervening graph sample.
            BeforeSample();
            Count = 0;
            foreach (var rig in _rigs) rig.Seen = false;
            for (int i = 0; i < roots.Count; ++i)
            {
                var root = roots[i];
                if (!root) continue;
                Rig rig = null;
                for (int j = 0; j < _rigs.Count; ++j)
                    if (_rigs[j].Root == root) { rig = _rigs[j]; break; }
                if (rig == null)
                {
                    rig = new Rig(root);
                    _rigs.Add(rig);
                }
                if (rig.Seen) continue;
                rig.Seen = true;
                Count += rig.Count;
                if (_enabled) rig.Sample(time);
            }
            for (int i = _rigs.Count - 1; i >= 0; --i)
            {
                if (_rigs[i].Seen) continue;
                Cues.Remove(_rigs[i].Root);
                _rigs.RemoveAt(i);
            }
        }

        public void Clear()
        {
            BeforeSample();
            foreach (var rig in _rigs) Cues.Remove(rig.Root);
            _rigs.Clear();
            Count = 0;
        }

        sealed class Rig
        {
            public readonly GameObject Root;
            public bool Seen;
            public int Count => _joints.Count;
            readonly List<NativeSpringsSolver> _joints = new();
            readonly List<NativeSpringsSolver.Shape> _shapes = new();
            readonly Transform _hip;
            float _lastTime = float.NaN;
            Vector3 _lastPosition;
            Quaternion _lastRotation;

            public Rig(GameObject root)
            {
                Root = root;
                // BindCast runs before the first sample. A successful import hides the
                // entire original actor; the import's own solver owns its replacement.
                var imported = root.GetComponentInChildren<ImportedDancer>(true);
                if (imported && imported.enabled && imported.gameObject.activeSelf) return;

                var owners = new Dictionary<SpringBone, SpringManager>();
                SpringManager neckManager = null;
                foreach (var manager in root.GetComponentsInChildren<SpringManager>(true))
                {
                    if (manager.name == PjskGeneratedConfig.NeckBoneName) neckManager = manager;
                    if (manager.springBones == null) continue;
                    foreach (var bone in manager.springBones)
                        if (bone) owners[bone] = manager;
                }

                foreach (var c in root.GetComponentsInChildren<SpringSphereCollider>(true))
                    _shapes.Add(new NativeSpringsSolver.Shape(c, Group(c.name)));
                foreach (var c in root.GetComponentsInChildren<SpringCapsuleCollider>(true))
                    _shapes.Add(new NativeSpringsSolver.Shape(c, Group(c.name)));
                foreach (var c in root.GetComponentsInChildren<SpringPanelCollider>(true))
                    _shapes.Add(new NativeSpringsSolver.Shape(c));

                _hip = root.transform;
                var bound = new HashSet<Transform>();
                // Unity returns hierarchy order, so a solved parent precedes its child.
                foreach (var node in root.GetComponentsInChildren<Transform>(true))
                {
                    if (node == root.transform || (imported && node.IsChildOf(imported.transform))) continue;
                    if (node.name == "Hip" && _hip == root.transform) _hip = node;
                    var bone = node.GetComponent<SpringBone>();
                    if (!bone && !IsHairLink(node)) continue;

                    bool neck = false, head = false, chainRoot = true;
                    SpringManager owner = null;
                    if (bone) owners.TryGetValue(bone, out owner);
                    for (var p = node; p; p = p.parent)
                    {
                        if (p.name == PjskGeneratedConfig.HeadBoneName) head = true;
                        if (p.name == PjskGeneratedConfig.NeckBoneName) neck = true;
                        if (!owner) owner = p.GetComponent<SpringManager>();
                        if (bound.Contains(p)) chainRoot = false;
                        if (p == root.transform) break;
                    }
                    if (!bone && !head) continue;
                    // AttachFace can move the hair to the body skeleton, leaving the
                    // face manager on the duplicate Neck. Explicit lists win either way.
                    if (head && neckManager && (!bone || !owners.ContainsKey(bone))) owner = neckManager;
                    if (!TryTips(node, bone, out var tips)) continue;
                    _joints.Add(new NativeSpringsSolver(node, tips, bone, owner, neck || head,
                        chainRoot, Colliders(bone)));
                    bound.Add(node);
                }
            }

            // Only opt in numbered native EX_*_hair_* links below Head, with a direct
            // continuation of the same strand. Never infer clothing, accessories, face
            // controls or arbitrary EX_ bones from names alone.
            static bool IsHairLink(Transform node)
            {
                string name = node.name;
                int split = name.LastIndexOf('_');
                return name.StartsWith("EX_", StringComparison.Ordinal) && split > 5 &&
                    name.IndexOf("_hair_", StringComparison.OrdinalIgnoreCase) == split - 5 &&
                    int.TryParse(name.Substring(split + 1), out var number) && number >= 0;
            }

            static bool TryTips(Transform node, SpringBone bone, out Transform[] tips)
            {
                // Bind the links, not the first sampled pose. Tracks can animate a
                // child's local offset, including while seeking or initially inactive.
                tips = null;
                var links = new List<Transform>();
                for (int i = 0; i < node.childCount; ++i)
                {
                    var child = node.GetChild(i);
                    if (child.GetComponent<SpringBonePivot>() || child.GetComponent<Renderer>() ||
                        child.name.StartsWith("CL_", StringComparison.Ordinal) ||
                        child.GetComponent<SpringCapsuleCollider>() || child.GetComponent<SpringSphereCollider>() ||
                        child.GetComponent<SpringPanelCollider>() || (bone && child == bone.pivotNode)) continue;
                    if (!bone)
                    {
                        string name = node.name;
                        string strand = name.Substring(0, name.LastIndexOf('_') + 1);
                        if (links.Count != 0 || !child.name.StartsWith(strand, StringComparison.Ordinal) ||
                            !(IsHairLink(child) || child.name.Equals(strand + "end", StringComparison.OrdinalIgnoreCase)))
                            return false;
                    }
                    links.Add(child);
                }
                if (links.Count == 0) return false;
                tips = links.ToArray();
                return true;
            }

            static Flag Group(string name)
            {
                // Exact collider families present in native characterv2 rigs. Thigh,
                // spine, waist, etc. are only used when explicitly referenced.
                int suffix = name.IndexOf("Collider_", StringComparison.Ordinal);
                if (suffix >= 0) name = name.Substring(0, suffix + "Collider".Length);
                return name switch
                {
                    "CL_HipSphereCollider" => Flag.Hip,
                    "CL_ChestSphereCollider" => Flag.Chest,
                    "CL_Left_ArmCapsuleCollider" => Flag.L_Arm,
                    "CL_Right_ArmCapsuleCollider" => Flag.R_Arm,
                    "CL_Left_ElbowCapsuleCollider" => Flag.L_Elbow,
                    "CL_Right_ElbowCapsuleCollider" => Flag.R_Elbow,
                    _ => 0
                };
            }

            NativeSpringsSolver.Shape[] Colliders(SpringBone bone)
            {
                Flag flags = bone is Sekai.SekaiSpringBone native ? native.colliderFlag :
                    !bone ? Flag.Chest : (Flag)0;
                var result = new List<NativeSpringsSolver.Shape>();
                foreach (var shape in _shapes)
                {
                    if ((flags & shape.Group) != 0 || (bone && shape.ReferencedBy(bone)))
                        result.Add(shape);
                }
                return result.ToArray();
            }

            public void Release(bool deferCovered = false)
            {
                foreach (var joint in _joints) joint.Release(deferCovered);
            }

            public void Reset() => _lastTime = float.NaN;

            public void Sample(float time)
            {
                if (_joints.Count == 0) return;
                Cues.TryGetValue(Root, out var cue);
                if (!Root.activeInHierarchy || !_hip || (cue != null && !cue.Active) ||
                    float.IsNaN(time) || float.IsInfinity(time))
                {
                    Reset();
                    return;
                }

                double dt = (double)time - _lastTime;
                var position = _hip.position;
                var rotation = _hip.rotation;
                // Same discontinuity policy as ImportedRigPhysics: no velocity carries
                // across a seek, hidden interval, loop, or formation teleport.
                bool reset = float.IsNaN(_lastTime) || dt < 0f || dt > 0.15f ||
                    (position - _lastPosition).sqrMagnitude > 0.36f || Quaternion.Angle(rotation, _lastRotation) > 75f;
                _lastTime = time;
                _lastPosition = position;
                _lastRotation = rotation;
                var wind = cue?.Wind ?? Vector3.zero;
                var rootWind = wind * Mathf.Clamp01(ActorCues.RootWindInfluence(Root));
                var hipParams = Overrides(false);
                var neckParams = Overrides(true);
                foreach (var shape in _shapes) shape.Update();
                foreach (var joint in _joints)
                    joint.Sample(reset, dt, cue?.Speed ?? 1f, joint.ChainRoot ? rootWind : wind,
                        joint.Neck ? neckParams : hipParams);
            }

            Vector3 Overrides(bool neck)
            {
                ActorCues.TryGetSpringParams(Root, neck, out float stiffness, out float drag, out float wind);
                return new Vector3(stiffness, drag, wind);
            }
        }

#if UNITY_EDITOR
        internal static void TestNativeComponents()
        {
            var root = new GameObject("Spring component fixture") { hideFlags = HideFlags.HideAndDontSave };
            var springs = new NativeSprings();
            try
            {
                var manager = root.AddComponent<SpringManager>();
                var bone = new GameObject("Cloth joint").AddComponent<Sekai.SekaiSpringBone>();
                bone.transform.SetParent(root.transform, false);
                var tip = new GameObject("Tip").transform;
                tip.SetParent(bone.transform, false);
                tip.localPosition = .12f * Vector3.down;
                bone.dragForce = .15f;
                bone.stiffnessForce = 80f;
                bone.windInfluence = 1f;
                manager.springBones = new SpringBone[] { bone };
                var roots = new[] { root };
                var script = UnityEditor.MonoScript.FromMonoBehaviour(bone);
                ViewerFeatureChecks.Require(script && script.GetClass() == typeof(Sekai.SekaiSpringBone), "Unity spring script identity");
                var serialized = new UnityEditor.SerializedObject(manager);
                var bones = serialized.FindProperty("springBones");
                ViewerFeatureChecks.Require(bones.arraySize == 1 && bones.GetArrayElementAtIndex(0).objectReferenceValue == bone,
                    "serialized manager link to derived spring");
                SetCue(root, true, 1f, Vector3.right * 12f);
                springs.SampleRoots(roots, 0f);
                springs.SampleRoots(roots, .05f);
                ViewerFeatureChecks.Require(springs.Count == 1 && tip.position.x > .001f, "component wind response");
                manager.isPaused = true;
                springs.SampleRoots(roots, .1f);
                ViewerFeatureChecks.Require(bone.transform.localRotation.Equals(Quaternion.identity), "manager pause resets spring");
                manager.isPaused = false;
                springs.SampleRoots(roots, .15f);
                ViewerFeatureChecks.Require(bone.transform.localRotation.Equals(Quaternion.identity), "manager resume rebase");
                springs.SampleRoots(roots, .2f);
                ViewerFeatureChecks.Require(tip.position.x > .001f, "manager resumes");
                springs.Enabled = false;
                ViewerFeatureChecks.Require(bone.transform.localRotation.Equals(Quaternion.identity), "restore native spring");

                // Rewind between runs. Each path has identical linear anchor and wind
                // samples, including the last fractional tick of this slow-motion cue.
                springs.Enabled = true;
                manager.simulationFrameRate = 90;
                Vector3 AtQuarterSecond(int fps, bool duplicate)
                {
                    for (int i = 0; i <= fps / 4; ++i)
                    {
                        float t = (float)i / fps;
                        root.transform.position = Vector3.forward * (.08f * t);
                        SetCue(root, true, .7f, Vector3.right * (2f + t * 20f));
                        springs.SampleRoots(roots, t);
                        if (duplicate) springs.SampleRoots(roots, t);
                    }
                    return tip.position;
                }
                var slow = AtQuarterSecond(24, false);
                ViewerFeatureChecks.Require(slow.x > .005f && Vector3.Distance(slow, AtQuarterSecond(60, true)) < .00005f &&
                    Vector3.Distance(slow, AtQuarterSecond(144, false)) < .00005f, "spring cadence / fractional replay drift");

                manager.simulationFrameRate = 60;
                manager.dynamicRatio = .5f;
                bone.stiffnessForce = 0f;
                root.transform.position = Vector3.zero;
                SetCue(root, true, 1f, Vector3.right * 12f);
                springs.SampleRoots(roots, 0f);
                springs.SampleRoots(roots, .05f);
                var half = bone.transform.localRotation;
                SetCue(root, true, 0f, Vector3.zero);
                root.transform.position = Vector3.right * .17f;
                springs.SampleRoots(roots, .1f);
                SetCue(root, true, 1f, Vector3.zero);
                root.transform.localRotation = Quaternion.AngleAxis(30f, Vector3.up);
                springs.SampleRoots(roots, .1f); // pure parent twist while paused
                springs.SampleRoots(roots, .14f);
                ViewerFeatureChecks.Require((half * Vector3.down).x > .01f &&
                    Vector3.Distance(half * Vector3.down, bone.transform.localRotation * Vector3.down) < .0001f,
                    "frozen pose lost swing on resume or blended dynamicRatio twice");
                manager.dynamicRatio = 1f;
                springs.SampleRoots(roots, .14f);
                ViewerFeatureChecks.Require((bone.transform.localRotation * Vector3.down).x > 1.9f * (half * Vector3.down).x,
                    "paused dynamicRatio change not presented");

                root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                tip.localPosition = Vector3.right * .18f;
                SetCue(root, true, 1f, Vector3.up * 12f);
                springs.SampleRoots(roots, 0f);
                springs.SampleRoots(roots, .05f);
                ViewerFeatureChecks.Require(tip.position.y > .001f && Mathf.Abs(tip.position.magnitude - .18f) < .00001f,
                    "seek used stale child rest offset");
                springs.SampleRoots(roots, 1f);
                ViewerFeatureChecks.Require(tip.position == tip.localPosition, "large forward seek retained spring pose");
                bone.windInfluence = 0f;
                springs.SampleRoots(roots, 1.05f);
                ViewerFeatureChecks.Require(tip.position == tip.localPosition, "zero wind influence did not suppress cue");
                bone.windInfluence = 1f;
                springs.SampleRoots(roots, 1.1f);
                ViewerFeatureChecks.Require(tip.position.y > .001f, "animated wind influence was not resampled");
                SetCue(root, false, 1f, Vector3.zero);
                springs.SampleRoots(roots, 1.11f);
                ViewerFeatureChecks.Require(tip.position == tip.localPosition, "inactive cue kept spring pose");
                SetCue(root, true, 1f, Vector3.zero);
                springs.SampleRoots(roots, 1.12f);
                springs.SampleRoots(roots, 1.15f);
                ViewerFeatureChecks.Require(tip.position == tip.localPosition, "inactive cue retained velocity or wind");

                // Neither endpoint intersects. The shaft must clear the expanded
                // sphere and must not acquire a free velocity from the correction.
                springs.Clear();
                tip.localPosition = Vector3.down;
                bone.radius = .04f;
                bone.colliderFlag = Flag.Chest;
                var obstacle = new GameObject("CL_ChestSphereCollider_01").AddComponent<SpringSphereCollider>();
                obstacle.transform.SetParent(root.transform, false);
                obstacle.transform.localPosition = .6f * Vector3.down;
                obstacle.radius = .12f;
                manager.enableCollision = false;
                springs.SampleRoots(roots, 0f);
                springs.SampleRoots(roots, .05f);
                ViewerFeatureChecks.Require(tip.position == Vector3.down, "manager collision gate ignored");
                manager.enableCollision = true;
                springs.SampleRoots(roots, .1f);
                var contact = tip.position;
                var nearest = Vector3.Project(obstacle.transform.position, contact);
                ViewerFeatureChecks.Require(Mathf.Abs(contact.magnitude - 1f) < .00001f &&
                    Mathf.Abs(Vector3.Distance(nearest, obstacle.transform.position) - .16f) < .00001f,
                    "grouped sphere missed mid-link contact or bone radius");
                springs.SampleRoots(roots, .15f);
                ViewerFeatureChecks.Require(Vector3.Distance(contact, tip.position) < .0001f, "contact launched stationary link");
            }
            finally
            {
                springs.Clear();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [UnityEditor.MenuItem("Tools/ProSek/Test Native Springs")]
        public static void SelfTest()
        {
            static void Check(bool ok, string message)
            {
                if (!ok) throw new InvalidOperationException("Native springs: " + message);
            }
            static Transform Child(Transform parent, string name)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = Vector3.down * 0.1f;
                return t;
            }
            var root = new GameObject("Native springs fixture") { hideFlags = HideFlags.HideAndDontSave };
            var springs = new NativeSprings();
            try
            {
                var roots = new[] { root };
                var head = Child(root.transform, "Head");
                var hair = Child(head, "EX_Back_hair_01");
                Child(hair, "EX_Back_hair_02");
                Child(Child(head, "EX_Back_skirt_01"), "EX_Back_skirt_02");
                SetCue(root, false, 1f, Vector3.right);
                springs.SampleRoots(roots, 0f);
                Check(springs.Count == 1, "fallback selection");
                SetCue(root, true, 1f, Vector3.right * 10f);
                springs.SampleRoots(roots, 0.02f);
                Check(hair.localRotation.Equals(Quaternion.identity), "pre-bind cue ignored");
                springs.SampleRoots(roots, 0.06f);
                var simulated = hair.localRotation;
                Check(Quaternion.Angle(simulated, Quaternion.identity) > 0.1f, "no wind response");
                springs.BeforeSample();
                Check(hair.localRotation.Equals(Quaternion.identity), "failed to release pose");
                springs.SampleRoots(roots, 0.06f);
                Check(Quaternion.Angle(simulated, hair.localRotation) < 0.05f, "paused drift");
                springs.SampleRoots(roots, 0.02f);
                Check(hair.localRotation.Equals(Quaternion.identity), "seek retained velocity");
                springs.SampleRoots(roots, 0.06f);
                Check(Quaternion.Angle(simulated, hair.localRotation) < 0.05f, "non-repeatable replay");
                SetCue(root, true, 0f, Vector3.zero);
                springs.SampleRoots(roots, 0.1f);
                Check(Quaternion.Angle(simulated, hair.localRotation) < 0.05f, "zero-speed drift");
                springs.Enabled = false;
                Check(hair.localRotation.Equals(Quaternion.identity), "disable left a rotation");
                springs.Enabled = true;
                SetCue(root, true, 1f, Vector3.right * 10f);
                springs.SampleRoots(roots, 0f);
                springs.SampleRoots(roots, .04f);
                var underPose = hair.localRotation;
                var cover = Quaternion.Euler(4f, 15f, -8f);
                hair.localRotation = cover;
                springs.Enabled = false;
                Check(Quaternion.Angle(cover, hair.localRotation) < .05f, "disable overwrote covering pose");
                hair.localRotation = new Quaternion(-underPose.x, -underPose.y, -underPose.z, -underPose.w);
                springs.BeforeSample();
                Check(hair.localRotation.Equals(Quaternion.identity), "covered spring not restored after pose release");
                springs.Enabled = true;
                springs.SampleRoots(roots, .05f);
                springs.SampleRoots(roots, .09f);
                Check(Quaternion.Angle(simulated, hair.localRotation) < .05f, "re-enable did not discard substep debt");
                root.transform.position = Vector3.right;
                springs.SampleRoots(roots, .1f);
                Check(hair.localRotation.Equals(Quaternion.identity), "teleport retained rotation");
                ResetCue(root);
                springs.SampleRoots(roots, 0.12f);
                springs.SampleRoots(roots, 0.14f);
                var external = Quaternion.Euler(10f, 15f, 20f);
                hair.localRotation = external;
                springs.Clear();
                Check(springs.Count == 0 && Quaternion.Angle(hair.localRotation, external) < 0.05f,
                    "clear overwrote an external pose");
                NativeSpringsSolver.TestCollision();
                Debug.Log("[ProSek] Native springs self-test passed");
            }
            finally
            {
                springs.Clear();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
#endif
    }
}
