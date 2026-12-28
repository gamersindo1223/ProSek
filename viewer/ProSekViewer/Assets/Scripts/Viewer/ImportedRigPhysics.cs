using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Gallop;
using UnityEngine;

namespace ProSek.Viewer
{
    // Exact secondary-motion solver ported from UmaViewer's OfflineLiveSprings (+ game-specific
    // ZZZ/WuWa/StarRail/SilverPalace/CGSS chain matchers, tail solver, SilverPalace virtual tips)
    // and UmaViewer's CySpringDataContainer DynamicBone + collider setup for Uma models.
    internal sealed class ImportedRigPhysics
    {
        readonly List<DynamicBone> _springs = new List<DynamicBone>();
        readonly List<NativeSpringRuntime> _nativeSprings = new List<NativeSpringRuntime>();
        readonly List<GameObject> _colliders = new List<GameObject>();
        readonly List<DynamicBoneCollider> _legColliders = new List<DynamicBoneCollider>();
        readonly List<(Transform joint, Quaternion rest)> _tracked = new List<(Transform, Quaternion)>();

        enum SpringKind { Hair, Cloth, Tail }
        readonly Transform _model;
        readonly Transform _hip;
        DynamicBone _tail;
        Quaternion[] _tailTurns;
        float _lastTime = float.NaN;
        float _nativeAccum;
        Vector3 _lastHipPos;
        Quaternion _lastHipRot = Quaternion.identity;
        bool _hasLastHip;
        bool _wasActive = true;

        public static float TailBendDegrees = 115f;
        public static float TailResponseSeconds = 0.06f;

        internal int Count
        {
            get
            {
                int n = _springs.Count;
                for (int i = 0; i < _nativeSprings.Count; i++)
                    if (_nativeSprings[i] != null && !_nativeSprings[i].IsDisposed)
                        n += _nativeSprings[i].Chains.Count;
                return n;
            }
        }
        internal int MovingCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _tracked.Count; i++)
                {
                    var (tf, rest) = _tracked[i];
                    if (tf && Quaternion.Angle(tf.localRotation, rest) > 0.1f) n++;
                }
                return n;
            }
        }

        static Regex Names(string pattern) => new Regex(@"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant);

        // ---- ZZZ (exact UmaViewer OfflineLiveSpringsZzz) ----
        static readonly Regex ZzzHair = Names("((Ctr|Skn)_[A-Z]+(_[A-Z])?_Hair[A-Z]*(_[A-Z]+)?|Ext_Hair_[A-Z]_[A-Z]+|Hair|Ctr_Accessories)_([0-9]+|New)");
        static readonly Regex ZzzSkirt = Names("((Ctr|Skn)_[A-Z](_[A-Z])?_(Skirt|Uniform|Belt)[A-Z]?(_[A-Z])?|Skn_Ornaments|Ext_SKIRT_[A-Z])_[0-9]+");
        static readonly Regex ZzzJacket = Names("(Ctr_[LMR]_Jac[A-Z]?|(Ext_Majia|Bn_MaJia)[A-Z]|Ctr_Tie|Skn_Badge|Skn_[LR]_Chest_Tape)_[0-9]+");
        static readonly Regex ZzzSleeve = Names("(Skn|Ctr)_[LR]_Sleeve[A-Z]?(_[A-Z])?_[0-9]+");
        static readonly Regex ZzzBow = Names("(Ctr_[LR]_Bowknot[A-Z]?|Skn_[LR]_(Foot|Leg)_Bow)_[0-9]+");
        static readonly Regex ZzzChain = Names("Tielian[A-Z]_[0-9]+");

        static Regex Zzz(string anchor) => anchor switch
        {
            "Bip001 Head" or "Ctr_F_Hair_Root" or "Ctr_L_HairBF_Root" or "Ctr_R_HairBF_Root" => ZzzHair,
            "Bip001 Pelvis" or "Bip001 Spine" or "Bip001 Spine1" => ZzzSkirt,
            "Bip001 Spine2" => ZzzJacket,
            "Bip001 L UpperArm" or "Bip001 R UpperArm" or "Bip001 L Forearm" or "Bip001 R Forearm" or
            "Skn_L_Sleeve_S" or "Skn_R_Sleeve_S" => ZzzSleeve,
            "Bip001 L Foot" or "Bip001 R Foot" or "Skn_L_ForeArm_Twist03" or "Skn_R_ForeArm_Twist03" or
            "Skn_L_Thigh_Twist02" or "Skn_R_Thigh_Twist02" => ZzzBow,
            "YaoDai_02" => ZzzChain,
            _ when anchor.StartsWith("PT_SKIRT_", StringComparison.Ordinal) => ZzzSkirt,
            _ when anchor.StartsWith("PT_Majia", StringComparison.Ordinal) => ZzzJacket,
            _ => null
        };

        // ---- WuWa (exact UmaViewer OfflineLiveSpringsWuWa) ----
        static readonly Regex WuWaHair = Names("Bone_(Hair|Piao)[0-9]+(_[LMR])?");
        static readonly Regex WuWaCloth = Names("Bone_(Skirt|Piao)[0-9]+(_[LMR])?");
        static readonly Regex WuWaTrim = Names("Bone_Piao[0-9]+(_[LMR])?");

        static Regex WuWa(string anchor) => anchor switch
        {
            "Bip001Head" => WuWaHair,
            "Bip001Spine" or "Bip001Spine1" or "Bip001Spine2" => WuWaCloth,
            "Bip001Neck" or "Bip001LClavicle" or "Bip001RClavicle" or "Bip001LThigh" or "Bip001RThigh" or
            "Bip001LUpArmTwist" or "Bip001RUpArmTwist" or "Bone_Chest001_L" or "Bone_Chest001_R" or
            "Bone_Foot_L" or "Bone_Foot_R" => WuWaTrim,
            _ => null
        };

        // ---- Star Rail (exact UmaViewer OfflineLiveSpringsStarRail + earlier non-_JNT HairA_00/skirtA_00 chains) ----
        static readonly Regex RailHair = Names("([Hh]air(Part)?[A-Z]*|earring[A-Z]*|headwear[A-Z]|HatT)(_[a-zA-Z0-9]{1,3})*_[0-9]+(_JNT)?");
        static readonly Regex RailSkirt = Names("([Ss]kirt(Part|Back|Front)?(Left|Right)?|[Rr]ibbon)[A-Z]*(_[A-Z]+)*_[0-9]+(_[LR])?(_JNT)?");
        static readonly Regex RailSleeve = Names("Sleeve[A-Z]+_JNT|(Sleeve|Cloth(Sec)?|[Rr]ibbon)[A-Z]+(_[a-z]|_End)?_[0-9]+(_JNT)?");
        static readonly Regex RailTrim = Names("(belt|[Rr]ibbon|FlowerRibbon|Coat)[A-Z]*(_[A-Za-z])*_[0-9]+(_JNT)?");

        static Regex StarRail(string anchor) => anchor switch
        {
            "Head_M" or "headwearM_JNT" or "Hat_00_JNT" => RailHair,
            "Root_M" or "Skirt_JNT" or "skirt_JNT" => RailSkirt,
            "Elbow_L" or "Elbow_R" or "ShoulderPart1_L" or "ShoulderPart1_R" or
            "breast_L" or "breast_R" or "ClothL_All_JNT" or "ClothR_All_JNT" => RailSleeve,
            "Spine1_M" or "Neck_M" or "Shoulder_L" or "Shoulder_R" or "ChestFower_R_00_JNT" or
            "ChestFower_L_00_JNT" or "ButterflyM_00_JNT" => RailTrim,
            _ => null
        };

        // ---- Silver Palace (exact UmaViewer OfflineLiveSpringsSilverPalace) ----
        const string SilverSegment = "_[0-9]+(_[a-z])*(_end)?";
        static readonly Regex SilverHair = Names("dyn_hair[0-9]+" + SilverSegment);
        static readonly Regex SilverCord = Names("dyn_glassescord" + SilverSegment);
        static readonly Regex SilverSleeve = Names("dyn_(in|back|top|front)sleeve" + SilverSegment);
        static readonly Regex SilverStrap = Names("dyn_shouldergirdle_[a-z]" + SilverSegment);
        static readonly Regex SilverSkirt = Names("dyn_((back|front|side|frontside)skirt(up)?|bow(up|dw)|string[a-z]|" +
            "(belt|front|[Il]ron)chain|(back|side|sideback|frontflower)acc)" + SilverSegment);

        static Regex SilverPalace(string anchor) => anchor switch
        {
            "dyn_hair_main" => SilverHair,
            "head" => SilverCord,
            "lowerarm_l" or "lowerarm_r" => SilverSleeve,
            "spine_01" or "clavicle_l" or "clavicle_r" => SilverStrap,
            "skirt_main" => SilverSkirt,
            _ => null
        };

        // ---- Genshin Impact (+Hair*, +Skirt*, +Hem*, +Sleeve*, +Bowknot*, +Amice*, +Doupeng*, +Ribbon*, +Tail*, +Cape*, +Coat*, Bone_Hair*/Cloak*/Chain*) ----
        static readonly Regex GenshinPlus = new Regex(
            @"\A\+(?:Hair|Skirt|Hem|Sleeve|Bowknot|Amice|Doupeng|Ribbon|Tail|Cape|Coat|Mantle|Pendant|Let|Collar|LegBag|Trouser|Ponytail|Pigtail|Scarf|Tassel|Wing|Dress|Cloth|Hat|Ear|VisionPelvis)[A-Za-z0-9_ ]+\z",
            RegexOptions.CultureInvariant);
        static readonly Regex GenshinBone = new Regex(
            @"\ABone_(?:Hair|Cloak|Chain|Skirt|Ribbon|Cape|Coat|Sleeve|Dress|Tail|Cloth|Fur|Badg|Tassel)[A-Za-z0-9_]+\z",
            RegexOptions.CultureInvariant);

        static Regex Genshin(Transform node)
        {
            string name = node.name;
            string parent = node.parent ? node.parent.name : "";
            if (GenshinPlus.IsMatch(name) && !GenshinPlus.IsMatch(parent)) return GenshinPlus;
            if (GenshinBone.IsMatch(name) && !GenshinBone.IsMatch(parent)) return GenshinBone;
            return null;
        }

        // ---- CGSS (exact UmaViewer OfflineLiveSpringsCgss + extra dress/ribbon strands) ----
        static readonly Regex CgssHair = Names("Hair_back_[0-9]+_[A-Za-z0-9_]+");
        static Regex Cgss(string anchor, string name) =>
            anchor == "Head" && name.StartsWith("Hair_back_01_", StringComparison.Ordinal) ? CgssHair : null;

        // ---- Universal hair/cloth/ribbon/skirt/sleeve/cape/coat physics bone classifier ----
        static readonly Regex ExcludeBone = new Regex(
            @"(?:collider|offset|twist|eyebone|eyelid|eyeball|eyebrow|eyelash|pupil|iris|mouth|tongue|teeth|jaw|cheek|lip|nose|nostril|chin|face_?mask|weapon|sword|gun|bow_?weapon|staff|spear|shield|camera|shadowproxy|hitobject|breast|mune|bust|nipple|ik_|_ik\b|effect|vfx|fx_|eff_|ao_bip)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly Regex PhysicsKeyword = new Regex(
            @"(?:^|\b|_|(?<=[a-z])(?=[A-Z]))(?:hair|bang|ponytail|pigtail|twintail|ahoge|braid|sidelock|skirt|dress|cloth|coat|cape|cloak|mantle|jacket|jac|majia|sleeve|furisode|haori|kimono|yukata|hakama|obi|hagoromo|shawl|stole|cuff|collar|hem|frill|lace|apron|veil|sash|ribbon|bowknot|bow|tie|scarf|belt|strap|chain|tielian|tassel|pendant|earring|eardrop|ornament|feather|wing|tail|piao|headwear|hat|hood|doupeng|amice|girdle|cord|overcoat|bag|badg|armlet|fur)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly Regex HairTrimKeyword = new Regex(
            @"(?:hair|bang|ponytail|pigtail|twintail|ahoge|braid|sidelock|ribbon|bow|tie|scarf|tassel|pendant|earring|eardrop|cord|feather|chain|tielian|collar|strap|headwear|hat|piao)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly Regex ContainerName = new Regex(
            @"(?:_main|_root|_all(?:_jnt)?|\bskirt_jnt|\bhair_jnt|\bhairball|\bcloth_[lmr]_00_jnt)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static bool IsPhysicsBoneName(string name)
        {
            if (string.IsNullOrEmpty(name) || ExcludeBone.IsMatch(name)) return false;
            if (name[0] == '+') return true; // Genshin Gen-1 DynamicBone prefix
            if (name.StartsWith("dyn_", StringComparison.OrdinalIgnoreCase)) return true; // Silver Palace dynamic prefix
            if (name.StartsWith("Sp_", StringComparison.Ordinal) || name.StartsWith("He_", StringComparison.Ordinal)) return true; // Uma/CGSS spring prefix
            return PhysicsKeyword.IsMatch(name);
        }

        static SpringKind ClassifyKind(string name) =>
            HairTrimKeyword.IsMatch(name ?? "") ? SpringKind.Hair : SpringKind.Cloth;

        void BuildSafeLegColliders(Transform[] all)
        {
            Transform FindBone(params string[] exact)
            {
                foreach (var n in exact)
                    for (int i = 0; i < all.Length; i++)
                        if (all[i].name.Equals(n, StringComparison.OrdinalIgnoreCase)) return all[i];
                return null;
            }

            void AddSphere(Transform bone, Vector3 localOffset, float radius)
            {
                if (!bone) return;
                var go = new GameObject("__ProSekLegCol_" + bone.name);
                go.transform.SetParent(bone, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                var col = go.AddComponent<DynamicBoneCollider>();
                col.m_Center = localOffset;
                col.m_Radius = radius;
                col.m_Height = 0f;
                col.m_Bound = DynamicBoneColliderBase.Bound.Outside;
                _colliders.Add(go);
                _legColliders.Add(col);
            }

            void AddLeg(Transform thigh, Transform knee, Transform foot)
            {
                if (!thigh) return;
                Vector3 toKnee = knee ? thigh.InverseTransformPoint(knee.position) : thigh.InverseTransformDirection(Vector3.down) * 0.36f;
                AddSphere(thigh, toKnee * 0.35f, 0.056f);
                AddSphere(thigh, toKnee * 0.72f, 0.048f);
                if (knee)
                {
                    Vector3 toFoot = foot ? knee.InverseTransformPoint(foot.position) : knee.InverseTransformDirection(Vector3.down) * 0.36f;
                    AddSphere(knee, toFoot * 0.15f, 0.044f);
                }
            }

            AddLeg(FindBone("Hip_L", "Bip001 L Thigh", "Bip001LThigh", "thigh_l", "Thigh_L", "UpperLeg_L"),
                   FindBone("Knee_L", "Bip001 L Calf", "Bip001LCalf", "calf_l", "Knee_L", "LowerLeg_L"),
                   FindBone("Ankle_L", "Bip001 L Foot", "Bip001LFoot", "foot_l", "Ankle_L"));
            AddLeg(FindBone("Hip_R", "Bip001 R Thigh", "Bip001RThigh", "thigh_r", "Thigh_R", "UpperLeg_R"),
                   FindBone("Knee_R", "Bip001 R Calf", "Bip001RCalf", "calf_r", "Knee_R", "LowerLeg_R"),
                   FindBone("Ankle_R", "Bip001 R Foot", "Bip001RFoot", "foot_r", "Ankle_R"));
        }

        internal ImportedRigPhysics(Transform model, UmaInstall uma, HashSet<Transform> drivenJoints)
        {
            _model = model;
            foreach (var t in model.GetComponentsInChildren<Transform>(true))
                if (t.name == "Hip" || t.name == "Bip001 Pelvis" || t.name == "Bip001Pelvis" || t.name == "Root_M" || t.name == "pelvis" || t.name == "Hips" || t.name == "Position")
                {
                    _hip = t;
                    if (t.name != "Position") break;
                }
            if (!_hip) _hip = model;

            // 1. Uma models with authored CySpringDataContainer chains use UmaViewer's exact
            //    NativeSpringRuntime + NativeSpringSolver (never fall through to double-bind DynamicBone!).
            if (uma && uma.SpringContainers.Count > 0)
            {
                BindUmaCySprings(uma, model);
                if (_nativeSprings.Count > 0 || _springs.Count > 0) return;
            }

            // 2. Authored __ProSekSpring markers (synthetic fixtures & manual bridge bundles)
            var all = model.GetComponentsInChildren<Transform>(true);
            bool authoredMarkers = all.Any(t => t.name == "__ProSekSpring");
            if (authoredMarkers)
            {
                // Detach __ProSekSpring marker objects before attaching DynamicBone:
                // DynamicBone.ApplyParticlesToTransforms skips rotating any parent with childCount > 1.
                var roots = new List<Transform>();
                var markers = new List<GameObject>();
                foreach (var node in all)
                {
                    if (node == model || node.name == "__ProSekSpring" || drivenJoints.Contains(node)) continue;
                    var marker = node.Find("__ProSekSpring");
                    if (!marker) continue;
                    markers.Add(marker.gameObject);
                    if (!node.parent || !node.parent.Find("__ProSekSpring"))
                        roots.Add(node);
                }
                foreach (var marker in markers)
                {
                    marker.transform.SetParent(null, false);
                    UnityEngine.Object.Destroy(marker);
                }
                foreach (var node in roots)
                {
                    var excluded = new List<Transform>();
                    foreach (Transform ch in node)
                        if (ch.name.Contains("Collider")) excluded.Add(ch);
                    if (HasMovableChild(node, excluded, drivenJoints))
                        Add(node, excluded, ClassifyKind(node.name));
                }
                if (_springs.Count > 0) return;
            }

            // Build rest-pose-safe leg colliders so skirts/coats drape around stepping legs without ever ejecting at rest.
            BuildSafeLegColliders(all);
            var usedRoots = new HashSet<Transform>();
            var drivenAncestors = new HashSet<Transform>();
            foreach (var dj in drivenJoints)
                for (var cur = dj; cur && cur != model; cur = cur.parent)
                    drivenAncestors.Add(cur);

            bool IsCovered(Transform node)
            {
                for (var cur = node; cur && cur != model; cur = cur.parent)
                    if (usedRoots.Contains(cur)) return true;
                return false;
            }

            // Compute mesh-weighted transform set so unweighted helper/prop branches are never simulated.
            var weighted = WuWaWeightedBranches(model);
            bool hasWeightedInfo = weighted.Count > 0;

            // 3. Exact UmaViewer OfflineLiveSprings game-specific chain rules (ZZZ, WuWa, StarRail, SilverPalace, CGSS, Genshin)
            foreach (var node in all)
            {
                if (node == model || !node.parent) continue;
                string name = node.name;
                string anchor = node.parent.name;
                if (BindZzzTail(node, anchor, name))
                {
                    usedRoots.Add(node);
                    continue;
                }
                if (node.childCount == 0 || drivenAncestors.Contains(node) || IsCovered(node)) continue;

                var wuwa = WuWa(anchor);
                var silver = SilverPalace(anchor);
                var genshin = Genshin(node);
                var chain = wuwa ?? silver ?? StarRail(anchor) ?? Zzz(anchor) ?? Cgss(anchor, name) ?? genshin;
                if (chain == null || !chain.IsMatch(name)) continue;
                var active = wuwa == null ? null : weighted;
                if (active != null && !active.Contains(node)) continue;

                var excluded = new List<Transform>();
                if (!Collect(node, chain, active, excluded)) continue;
                usedRoots.Add(node);
                var spring = Add(node, excluded, ClassifyKind(name));
                if (silver != null) SilverPalaceEnds(spring);
            }

            // 4. Universal hair/cloth/skirt/coat/sleeve/ribbon/cape discovery pass (always runs for uncovered
            //    physics branches so characters whose bones sit under Chest_M/Spine2_M/Pelvis/UpperArm/etc.
            //    or use non-whitelisted names get full fluid secondary motion).
            foreach (var node in all)
            {
                if (node == model || !node.parent || node.childCount == 0) continue;
                if (drivenAncestors.Contains(node) || IsCovered(node)) continue;
                if (!IsPhysicsBoneName(node.name)) continue;
                if (hasWeightedInfo && !weighted.Contains(node)) continue;

                // Skip pure container/hub nodes (e.g. dyn_hair_main, Cloth_L_00_JNT, HairBAll_00_JNT) so each
                // individual child strand gets its own independent DynamicBone chain (DynamicBone skips
                // rotating nodes with childCount > 1).
                if (ContainerName.IsMatch(node.name)) continue;
                if (node.childCount > 1)
                {
                    int childChains = 0;
                    foreach (Transform ch in node)
                        if (ch.childCount > 0 && IsPhysicsBoneName(ch.name) && (!hasWeightedInfo || weighted.Contains(ch)))
                            childChains++;
                    if (childChains >= 2) continue;
                }

                var excluded = new List<Transform>();
                if (!CollectUniversal(node, hasWeightedInfo ? weighted : null, drivenAncestors, excluded)) continue;
                usedRoots.Add(node);
                var spring = Add(node, excluded, ClassifyKind(node.name));
                if (node.name.StartsWith("dyn_", StringComparison.OrdinalIgnoreCase))
                    SilverPalaceEnds(spring);
            }
        }

        void BindUmaCySprings(UmaInstall uma, Transform model)
        {
            var bones = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (var t in model.GetComponentsInChildren<Transform>(true))
                bones.TryAdd(t.name, t);

            bones.TryGetValue("Hip", out var hip);
            if (!hip) bones.TryGetValue("Position", out hip);

            // Ported directly from UmaViewer's CySpringDataContainer native collider + NativeSpringRuntime path:
            // preserves exact CollisionType (Sphere=0, None=1, Capsule=2, Plane=3), _isInner colliders,
            // and ConnectedBoneList horizontal cloth links (fixes cape/skirt splaying/glitching).
            var colliderSources = new List<NativeSpringCollisionSource>();
            var seenColliders = new HashSet<string>(StringComparer.Ordinal);
            foreach (var container in uma.SpringContainers)
            {
                if (container == null || container.collisionParam == null) continue;
                foreach (var collider in container.collisionParam)
                {
                    if (collider == null || string.IsNullOrEmpty(collider._collisionName) || collider._collisionName == "None" ||
                        string.IsNullOrEmpty(collider._targetObjectName) || collider._targetObjectName == "None" ||
                        collider._radius == 0f || collider._type == CySpringCollisionData.CollisionType.None) continue;
                    if (!seenColliders.Add(collider._collisionName)) continue;
                    if (!bones.TryGetValue(collider._targetObjectName, out var bone) || !bone) continue;

                    var child = new GameObject(collider._collisionName);
                    _colliders.Add(child);
                    child.transform.SetParent(bone, false);
                    child.transform.localPosition = collider._offset;
                    child.transform.localRotation = Quaternion.identity;
                    child.transform.localScale = Vector3.one;

                    if (collider._type == CySpringCollisionData.CollisionType.Capsule)
                    {
                        Vector3 axis = collider._offset2 - collider._offset;
                        child.transform.localPosition = (collider._offset + collider._offset2) * 0.5f;
                        child.transform.localRotation = axis.sqrMagnitude > 0f
                            ? Quaternion.FromToRotation(Vector3.forward, axis)
                            : Quaternion.identity;
                    }
                    else if (collider._type == CySpringCollisionData.CollisionType.Plane && collider._normal.sqrMagnitude > 0f)
                    {
                        child.transform.SetPositionAndRotation(
                            collider._normal * collider._distance,
                            Quaternion.FromToRotation(Vector3.forward, collider._normal));
                    }

                    var source = new NativeSpringCollisionSource(collider, bone, child.transform, 1f);
                    child.AddComponent<NativeSpringColliderBinding>().Source = source;
                    colliderSources.Add(source);
                }
            }

            float scale = model.lossyScale.y > 1e-4f ? model.lossyScale.y : 1f;
            foreach (var container in uma.SpringContainers)
            {
                if (container == null || container.springParam == null || container.springParam.Count == 0) continue;
                string cname = (container.name ?? "").ToLowerInvariant();
                CharacterSpringWindPart part = cname.Contains("tail")
                    ? CharacterSpringWindPart.Tail
                    : cname.Contains("chr") ? CharacterSpringWindPart.Head : CharacterSpringWindPart.Body;

                var runtime = new NativeSpringRuntime(
                    container, model, hip, part,
                    legacyScale: 1f, bodyScale: scale, totalScale: scale,
                    additive: false, mainWindSource: null,
                    bones: bones, characterCollisions: colliderSources);
                runtime.UpdateMode = NativeSpringUpdateMode.Mode60FPS;
                runtime.RebaseHistory(true);
                _nativeSprings.Add(runtime);

                foreach (var chain in runtime.Chains)
                {
                    if (chain == null || chain.Nodes == null) continue;
                    for (int ni = 0; ni < chain.Nodes.Length; ni++)
                    {
                        var node = chain.Nodes[ni];
                        if (node != null && node.Transform)
                            _tracked.Add((node.Transform, node.RestLocalRotation));
                    }
                }
            }
        }

        bool BindZzzTail(Transform root, string anchor, string name)
        {
            bool flat = anchor == "Bip001 Spine1" && name == "Skn_Tail_00";
            if (!flat && !(anchor == "Bip001 Spine2" && name == "Ctr_Tail_01")) return false;
            if (_tail) return true;

            var excluded = new List<Transform>();
            var tip = root;
            for (int i = flat ? 1 : 2; ; i++)
            {
                string segment = (flat ? "Skn_Tail_" : "Ctr_Tail_") + i.ToString("D2");
                var next = tip.Find(segment);
                if (!next && flat)
                {
                    next = root.parent.Find(segment);
                    if (next) next.SetParent(tip, true);
                }
                foreach (Transform child in tip)
                    if (child != next) excluded.Add(child);
                if (!next) break;
                tip = next;
            }
            if (tip != root) Add(root, excluded, SpringKind.Tail);
            return true;
        }

        static HashSet<Transform> WuWaWeightedBranches(Transform model)
        {
            var result = new HashSet<Transform>();
            foreach (var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!skin.sharedMesh || !skin.sharedMesh.isReadable) continue;
                var bones = skin.bones;
                var used = new bool[bones.Length];
                foreach (var weight in skin.sharedMesh.GetAllBoneWeights())
                    if (weight.weight > 0 && (uint)weight.boneIndex < bones.Length) used[weight.boneIndex] = true;
                for (int i = 0; i < bones.Length; i++)
                {
                    if (!used[i]) continue;
                    var bone = bones[i];
                    while (bone && bone != model && result.Add(bone)) bone = bone.parent;
                }
            }
            return result;
        }

        static void SilverPalaceEnds(DynamicBone spring)
        {
            foreach (var particle in spring.Particles)
            {
                var bone = particle.Transform;
                if (!bone || bone.childCount != 0 || !bone.name.EndsWith("_end", StringComparison.Ordinal)) continue;
                particle.m_EndOffset = particle.RestLocalPosition;
                particle.m_Transform = null;
            }
        }

        static bool Collect(Transform node, Regex chain, HashSet<Transform> active, List<Transform> excluded)
        {
            bool found = false;
            foreach (Transform child in node)
            {
                if (!chain.IsMatch(child.name) || child.localPosition == Vector3.zero ||
                    (active != null && !active.Contains(child)))
                {
                    excluded.Add(child);
                    continue;
                }
                found = true;
                Collect(child, chain, active, excluded);
            }
            return found;
        }

        static bool CollectUniversal(Transform node, HashSet<Transform> active, HashSet<Transform> drivenAncestors, List<Transform> excluded)
        {
            bool found = false;
            foreach (Transform child in node)
            {
                if (drivenAncestors.Contains(child) || ExcludeBone.IsMatch(child.name) ||
                    child.localPosition.sqrMagnitude <= 1e-10f ||
                    (active != null && !active.Contains(child)))
                {
                    excluded.Add(child);
                    continue;
                }
                found = true;
                CollectUniversal(child, active, drivenAncestors, excluded);
            }
            return found;
        }

        static bool HasMovableChild(Transform node, List<Transform> excluded, HashSet<Transform> drivenJoints)
        {
            bool found = false;
            foreach (Transform child in node)
            {
                if (child.name == "__ProSekSpring" || child.name.Contains("Collider") ||
                    drivenJoints.Contains(child) || child.localPosition.sqrMagnitude <= 1e-10f)
                {
                    if (!excluded.Contains(child)) excluded.Add(child);
                    continue;
                }
                found = true;
            }
            return found;
        }

        DynamicBone Add(Transform root, List<Transform> excluded, SpringKind kind = SpringKind.Cloth)
        {
            var spring = root.gameObject.AddComponent<DynamicBone>();
            spring.m_Root = root;
            spring.m_Exclusions = excluded;
            spring.ExternalClock = true;
            spring.m_UpdateMode = DynamicBone.UpdateMode.Normal;
            if (kind == SpringKind.Tail)
            {
                _tail = spring;
                spring.m_Damping = 0.14f;
                spring.m_Elasticity = 0.08f;
                spring.m_Inert = 0.12f;
            }
            else if (kind == SpringKind.Hair)
            {
                // Silky, responsive hair/ribbon motion with gentle gravity drape when head tilts.
                spring.m_Damping = 0.14f;
                spring.m_Elasticity = 0.08f;
                spring.m_Stiffness = 0.10f;
                spring.m_Inert = 0.08f;
                spring.m_Gravity = new Vector3(0f, -0.004f, 0f);
                spring.m_EndLength = 0f;
            }
            else
            {
                // Fluid, lifelike cloth drape (skirts, coats, capes, furisode/sleeves) with natural folds and sway.
                spring.m_Damping = 0.16f;
                spring.m_Elasticity = 0.09f;
                spring.m_Stiffness = 0.12f;
                spring.m_Inert = 0.10f;
                spring.m_Gravity = new Vector3(0f, -0.008f, 0f);
                spring.m_EndLength = 0f;
                spring.m_Radius = 0.014f;
            }
            spring.SetupParticles();
            // Attach leg colliders ONLY to cloth particles that sit strictly outside the collider at rest pose,
            // preventing rest-pose explosions while letting stepping thighs push skirts outward naturally.
            if (kind == SpringKind.Cloth && _legColliders.Count > 0)
            {
                float scale = Mathf.Max(0.001f, Mathf.Abs(root.lossyScale.x));
                for (int pi = 1; pi < spring.Particles.Count; pi++)
                {
                    var p = spring.Particles[pi];
                    if (!p.m_Transform) continue;
                    Vector3 pPos = p.m_Transform.position;
                    float pRad = p.m_Radius * scale;
                    for (int ci = 0; ci < _legColliders.Count; ci++)
                    {
                        var col = _legColliders[ci];
                        Vector3 cPos = col.transform.TransformPoint(col.m_Center);
                        float cRad = col.m_Radius * Mathf.Abs(col.transform.lossyScale.x);
                        if (Vector3.Distance(pPos, cPos) >= cRad + pRad + 0.008f)
                            p.m_Colliders.Add(col);
                    }
                }
            }
            if (kind == SpringKind.Tail) _tailTurns = new Quaternion[Mathf.Max(0, spring.Particles.Count - 1)];
            TrackSpring(spring);
            return spring;
        }

        void TrackSpring(DynamicBone spring)
        {
            _springs.Add(spring);
            // DynamicBone writes rotations onto each particle that has children (including the chain root particle[0],
            // while leaf tips have no child to aim at). Track unique transforms that actually rotate.
            var seen = new HashSet<Transform>();
            for (int i = 0; i < spring.Particles.Count; i++)
            {
                var p = spring.Particles[i];
                if (!p.m_Transform) continue;
                bool hasChildParticle = false;
                for (int j = i + 1; j < spring.Particles.Count; j++)
                    if (spring.Particles[j].m_ParentIndex == i) { hasChildParticle = true; break; }
                if (hasChildParticle && seen.Add(p.m_Transform))
                    _tracked.Add((p.m_Transform, p.RestLocalRotation));
            }
        }

        void ApplyTail(float delta, bool reset)
        {
            var nodes = _tail.Particles;
            if (nodes.Count < 2) return;
            float length = nodes[nodes.Count - 1].m_BoneLength;
            if (reset || length <= 0 || Vector3.Distance(_tail.m_Root.position, nodes[0].m_Position) > length)
            {
                _tail.ResetParticlesPosition();
                for (int i = 0; i < _tailTurns.Length; i++) _tailTurns[i] = Quaternion.identity;
                return;
            }
            if (delta > 0) _tail.SimulateExternalUpdate(delta, deferPose: true);
            float blend = 1f - Mathf.Exp(-delta / Mathf.Max(.001f, TailResponseSeconds));
            for (int i = 0; i < _tailTurns.Length; i++)
            {
                var parent = nodes[i].Transform;
                var child = nodes[i + 1];
                if (delta > 0)
                {
                    var aim = parent.InverseTransformDirection(child.m_Position - parent.position);
                    var swing = Quaternion.FromToRotation(child.RestLocalPosition, aim);
                    float share = (child.m_BoneLength - nodes[i].m_BoneLength) / length;
                    var target = Quaternion.RotateTowards(Quaternion.identity, swing, TailBendDegrees * share);
                    _tailTurns[i] = Quaternion.Slerp(_tailTurns[i], target, blend);
                }
                parent.localRotation = nodes[i].RestLocalRotation * _tailTurns[i];
                var position = child.Transform.position;
                child.m_PrevPosition += position - child.m_Position;
                child.m_Position = position;
            }
        }

        internal void Step(float time)
        {
            if (_springs.Count == 0 && _nativeSprings.Count == 0) return;
            if (!_model || !_model.gameObject.activeInHierarchy)
            {
                _wasActive = false;
                return;
            }
            float dt = float.IsNaN(_lastTime) ? 0f : time - _lastTime;
            bool reactivated = !_wasActive;
            _wasActive = true;

            // Detect camera-cut / formation teleports (>0.6m) or sudden 180-deg snaps (>75 deg)
            // so capes, skirts, hair, and tails rebase cleanly instead of exploding across the stage.
            bool teleported = false;
            if (_hip)
            {
                Vector3 hipPos = _hip.position;
                Quaternion hipRot = _hip.rotation;
                if (_hasLastHip && !reactivated)
                {
                    if ((hipPos - _lastHipPos).sqrMagnitude > 0.36f || Quaternion.Angle(hipRot, _lastHipRot) > 75f)
                        teleported = true;
                }
                _lastHipPos = hipPos;
                _lastHipRot = hipRot;
                _hasLastHip = true;
            }

            bool reset = float.IsNaN(_lastTime) || dt < 0f || dt > 0.15f || reactivated || teleported;
            if (!reset && dt == 0f) return;

            for (int i = 0; i < _springs.Count; i++)
            {
                var spring = _springs[i];
                if (!spring) continue;
                spring.PrepareExternalUpdate();
                if (spring == _tail) ApplyTail(dt, reset);
                else if (reset) spring.ResetParticlesPosition();
                else spring.SimulateExternalUpdate(dt);
            }
            if (_nativeSprings.Count > 0)
            {
                const float FixedStep = 1f / 60f;
                if (reset)
                {
                    _nativeAccum = 0f;
                    for (int i = 0; i < _nativeSprings.Count; i++)
                    {
                        var rt = _nativeSprings[i];
                        if (rt == null || rt.IsDisposed) continue;
                        rt.PrepareFrame();
                        rt.Gather(0f, true);
                        rt.Integrate(0f);
                        rt.PublishPose();
                    }
                }
                else
                {
                    _nativeAccum += dt;
                    int steps = Mathf.Min(4, Mathf.FloorToInt(_nativeAccum / FixedStep));
                    if (steps > 0)
                    {
                        _nativeAccum -= steps * FixedStep;
                        for (int s = 0; s < steps; s++)
                        {
                            for (int i = 0; i < _nativeSprings.Count; i++)
                            {
                                var rt = _nativeSprings[i];
                                if (rt == null || rt.IsDisposed) continue;
                                rt.PrepareFrame();
                                rt.Gather(FixedStep, false);
                                rt.Integrate(FixedStep);
                                rt.PublishPose();
                            }
                        }
                    }
                    else
                    {
                        // Presentation-only tick between 60Hz physics steps: re-publish last pose without advancing solver.
                        for (int i = 0; i < _nativeSprings.Count; i++)
                        {
                            var rt = _nativeSprings[i];
                            if (rt == null || rt.IsDisposed) continue;
                            rt.PrepareFrame();
                            rt.Gather(0f, false);
                            rt.Integrate(0f);
                            rt.PublishPose();
                        }
                    }
                }
            }
            _lastTime = time;
        }

        internal void Reset() { _lastTime = float.NaN; _nativeAccum = 0f; _hasLastHip = false; }

        internal void Dispose()
        {
            for (int i = _springs.Count - 1; i >= 0; --i)
                if (_springs[i]) UnityEngine.Object.Destroy(_springs[i]);
            _springs.Clear();
            for (int i = _nativeSprings.Count - 1; i >= 0; --i)
                _nativeSprings[i]?.Dispose();
            _nativeSprings.Clear();
            for (int i = _colliders.Count - 1; i >= 0; --i)
                if (_colliders[i]) UnityEngine.Object.Destroy(_colliders[i]);
            _colliders.Clear();
            _legColliders.Clear();
            _tracked.Clear();
        }
    }
}
