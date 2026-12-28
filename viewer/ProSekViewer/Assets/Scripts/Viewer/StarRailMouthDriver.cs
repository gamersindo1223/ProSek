using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ProSek.Viewer
{
    // Exact Star Rail bone-only face driver:
    // - 16 weighted lip/teeth/jaw/tongue mouth bones ported from UmaViewer's OfflineLiveFaceStarRail.cs
    // - Independent left/right eyelid closure (eyeup_*/eyedn_*), eyeball gaze (eye_L/R), and eyebrows (eyebrow_*)
    // Plus parked combat-gear hiding ported from UmaViewer's OfflineLiveAttachments.cs.
    internal sealed class StarRailMouthDriver
    {
        struct LidPair
        {
            public Transform Upper, Lower;
            public Vector3 UpRest, DnRest;
        }

        struct BrowSide
        {
            public Transform Inn, Mid, Out;
            public Vector3 InnRest, MidRest, OutRest;
        }

        readonly List<(Transform bone, Vector3 rest, float x, float y, bool corner)> _joints = new();
        readonly List<LidPair> _lidsL = new(), _lidsR = new();
        readonly BrowSide _browL, _browR;
        readonly Transform _eyeL, _eyeR;
        readonly Quaternion _eyeLRest, _eyeRRest;
        readonly float _maxGap, _rise, _teeth, _stretch, _purse, _browUnit;

        static readonly string[] Names =
        {
            "lipUpper_M", "lipUpper_00_L", "lipUpper_00_R", "lipUpper_01_L", "lipUpper_01_R",
            "lipLower_M", "lipLower_00_L", "lipLower_00_R", "lipLower_01_L", "lipLower_01_R",
            "lipConner_L", "lipConner_R", "UpTeeth", "DownTeeth", "tongue_01", "JawdnEnd_M", "mouthLower_M"
        };

        internal static StarRailMouthDriver TryBind(GameObject model)
        {
            foreach (var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = skin.sharedMesh;
                if (!mesh || mesh.blendShapeCount != 0 || mesh.name != "Face" || !mesh.isReadable) continue;
                var bones = skin.bones;
                var root = Array.Find(bones, b => b && b.name == "joint_face");
                if (!root) continue;
                var used = new bool[bones.Length];
                foreach (var w in mesh.GetAllBoneWeights())
                {
                    if ((uint)w.boneIndex >= used.Length) return null;
                    if (w.weight > 0) used[w.boneIndex] = true;
                }
                var weightedFace = new Dictionary<string, Transform>(StringComparer.Ordinal);
                var weightedAll = new Dictionary<string, Transform>(StringComparer.Ordinal);
                for (int i = 0; i < bones.Length; i++)
                {
                    var b = bones[i];
                    if (!used[i] || !b) continue;
                    weightedAll.TryAdd(b.name, b);
                    if (b.parent == root) weightedFace[b.name] = b;
                }
                if (Names.Any(n => !weightedFace.ContainsKey(n))) continue;

                // Collect all transforms under joint_face (including eyeball roots whose children carry weights)
                var allFace = new Dictionary<string, Transform>(StringComparer.Ordinal);
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    allFace.TryAdd(t.name, t);

                var driver = new StarRailMouthDriver(weightedFace, weightedAll, allFace);
                if (driver._joints.Count > 0) return driver;
            }
            return null;
        }

        StarRailMouthDriver(
            Dictionary<string, Transform> mouthBones,
            Dictionary<string, Transform> weightedAll,
            Dictionary<string, Transform> allFace)
        {
            Vector3 Rest(string name) => mouthBones[name].localPosition;
            float width = (Rest("lipConner_R").x - Rest("lipConner_L").x) / 2f;
            _maxGap = Rest("lipLower_M").y - Rest("mouthLower_M").y;
            _rise = Rest("UpTeeth").y - Rest("lipUpper_M").y;
            _teeth = Rest("UpTeeth").y - Rest("DownTeeth").y;
            _stretch = width - Rest("lipLower_01_R").x;
            _purse = width - Rest("lipLower_00_R").x;
            if (!(width > _purse && _purse > _stretch && _stretch > 0 && _maxGap > _rise && _rise > 0 && _teeth > 0)) return;
            foreach (var name in Names)
            {
                if (name == "UpTeeth") continue;
                var rest = Rest(name);
                float x = name.StartsWith("lip", StringComparison.Ordinal) ? Mathf.Clamp(rest.x / width, -1f, 1f) : 0f;
                float y = name.StartsWith("lipUpper", StringComparison.Ordinal) ? _rise / _maxGap : _rise / _maxGap - 1f;
                bool corner = name == "lipConner_L" || name == "lipConner_R";
                _joints.Add((mouthBones[name], rest, x, y * (1f - x * x), corner));
            }

            // Bind Star Rail upper/lower eyelid pairs under eye_All_L and eye_All_R (both share +Y = up in local space).
            void AddLids(List<LidPair> dest, string suffix)
            {
                foreach (string slot in new[] { "inn", "M", "out" })
                {
                    if (weightedAll.TryGetValue($"eyeup_{slot}_{suffix}", out var up) &&
                        weightedAll.TryGetValue($"eyedn_{slot}_{suffix}", out var dn) &&
                        up.parent == dn.parent && up.localPosition.y > dn.localPosition.y + 0.002f)
                    {
                        dest.Add(new LidPair
                        {
                            Upper = up,
                            Lower = dn,
                            UpRest = up.localPosition,
                            DnRest = dn.localPosition,
                        });
                    }
                }
            }
            AddLids(_lidsL, "L");
            AddLids(_lidsR, "R");

            // Bind eyeball gaze bones (eye_L / eye_R)
            if (allFace.TryGetValue("eye_L", out _eyeL) && _eyeL) _eyeLRest = _eyeL.localRotation;
            if (allFace.TryGetValue("eye_R", out _eyeR) && _eyeR) _eyeRRest = _eyeR.localRotation;

            // Bind eyebrow bones under joint_face (+Y = up)
            BrowSide BindBrow(string suffix)
            {
                var side = new BrowSide();
                if (mouthBones.TryGetValue("eyebrow_Inn_" + suffix, out side.Inn)) side.InnRest = side.Inn.localPosition;
                if (mouthBones.TryGetValue("eyebrow_Mid_" + suffix, out side.Mid)) side.MidRest = side.Mid.localPosition;
                if (mouthBones.TryGetValue("eyebrow_Out_" + suffix, out side.Out)) side.OutRest = side.Out.localPosition;
                return side;
            }
            _browL = BindBrow("L");
            _browR = BindBrow("R");
            _browUnit = Mathf.Clamp(_maxGap * 0.35f, 0.002f, 0.006f);
        }

        internal void Apply(FacePose p)
        {
            // 1. Mouth vowels + shout + subtle smile/sad corner offset
            float a = Mathf.Clamp01(p.A + p.MouthShout * 0.9f);
            float gap = Mathf.Clamp(a * _maxGap + p.O * _maxGap + p.E * (_teeth + _rise) + (p.I + p.U) * _teeth, 0f, _maxGap);
            float wide = p.I + p.E;
            float round = p.U + p.O;
            float vowelLoad = Mathf.Clamp01(a + p.I + p.U + p.E + p.O);
            float smile = Mathf.Max(p.MouthSmile, p.MouthLaugh) * (1f - 0.55f * vowelLoad);
            float sad = Mathf.Max(p.MouthSad, p.MouthAngry) * (1f - 0.7f * vowelLoad);
            float width = Mathf.Clamp(_stretch * (wide + smile * 0.45f) - _purse * round, -_purse, _stretch);
            float cornerY = (smile * 0.25f - sad * 0.20f) * _maxGap;
            for (int k = 0; k < _joints.Count; k++)
            {
                var j = _joints[k];
                if (!j.bone) continue;
                float dy = gap * j.y + (j.corner ? cornerY : 0f);
                j.bone.localPosition = j.rest + new Vector3(width * j.x, dy, 0f);
            }

            // 2. Independent Left & Right Eyelids (blink / wink / half-close / happy lower-lid raise)
            void ApplyLids(List<LidPair> lids, float blink, float happy)
            {
                float close = Mathf.Clamp01(blink + p.EyeHalf * 0.38f * (1f - blink));
                float lowerRaise = Mathf.Clamp01(close * 0.16f + happy * 0.22f * (1f - close));
                for (int k = 0; k < lids.Count; k++)
                {
                    var lp = lids[k];
                    float span = lp.UpRest.y - lp.DnRest.y;
                    float meetY = lp.DnRest.y + span * 0.16f;
                    if (lp.Upper)
                        lp.Upper.localPosition = new Vector3(lp.UpRest.x, Mathf.Lerp(lp.UpRest.y, meetY, close), lp.UpRest.z);
                    if (lp.Lower)
                        lp.Lower.localPosition = new Vector3(lp.DnRest.x, lp.DnRest.y + span * lowerRaise, lp.DnRest.z);
                }
            }
            ApplyLids(_lidsL, p.BlinkL, p.EyeHappyL);
            ApplyLids(_lidsR, p.BlinkR, p.EyeHappyR);

            // 3. Eyebrows
            float innDy = (p.BrowSad * 0.9f + p.BrowHappy * 0.45f + p.BrowUp * 0.85f - p.BrowAngry * 0.95f - p.BrowDown * 0.7f) * _browUnit;
            float midDy = (p.BrowHappy * 0.65f + p.BrowUp * 0.9f + p.BrowSad * 0.25f - p.BrowAngry * 0.35f - p.BrowDown * 0.75f) * _browUnit;
            float outDy = (p.BrowAngry * 0.55f + p.BrowHappy * 0.45f + p.BrowUp * 0.75f - p.BrowSad * 0.85f - p.BrowDown * 0.65f) * _browUnit;
            void ApplyBrow(in BrowSide b)
            {
                if (b.Inn) b.Inn.localPosition = b.InnRest + new Vector3(0f, innDy, 0f);
                if (b.Mid) b.Mid.localPosition = b.MidRest + new Vector3(0f, midDy, 0f);
                if (b.Out) b.Out.localPosition = b.OutRest + new Vector3(0f, outDy, 0f);
            }
            ApplyBrow(_browL);
            ApplyBrow(_browR);

            // 4. Subtle Eyeball Gaze (eye_L and eye_R both face +Z in joint_face space after their rest rotations)
            float pitch = -p.LookY * 6.5f;
            float yaw = p.LookX * 9.0f;
            var gaze = Quaternion.Euler(pitch, yaw, 0f);
            if (_eyeL) _eyeL.localRotation = _eyeLRest * gaze;
            if (_eyeR) _eyeR.localRotation = _eyeRRest * gaze;
        }

        internal float MaxMotion
        {
            get
            {
                float max = 0f;
                for (int k = 0; k < _joints.Count; k++)
                    if (_joints[k].bone)
                        max = Mathf.Max(max, Vector3.Distance(_joints[k].bone.localPosition, _joints[k].rest));
                return max;
            }
        }

        internal int JointCount => _joints.Count;
        internal int LidCount => _lidsL.Count + _lidsR.Count;
    }

    internal static class ImportedAttachments
    {
        // Exact port of UmaViewer's OfflineAvatarPose.HideParkedGear: hides combat props parked
        // under the pelvis below the knees without touching skirts/tails or shared meshes.
        internal static void HideParkedGear(Dictionary<string, Transform> joints, Renderer[] parts)
        {
            if (parts.Length < 2) return;
            if (!joints.TryGetValue("Hip", out var hip) ||
                !joints.TryGetValue("Left_Knee", out var leftKnee) ||
                !joints.TryGetValue("Right_Knee", out var rightKnee))
                return;

            var left = leftKnee.position - hip.position;
            var right = rightKnee.position - hip.position;
            var down = (left + right).normalized;
            float knee = Mathf.Max(Vector3.Dot(left, down), Vector3.Dot(right, down));
            if (!(knee > 0)) return;

            var parked = new HashSet<Transform>();
            foreach (Transform branch in hip)
            {
                if (!(Vector3.Dot(branch.position - hip.position, down) > knee)) continue;
                bool driven = false;
                foreach (var joint in joints.Values)
                    if (joint.IsChildOf(branch)) { driven = true; break; }
                if (!driven) parked.Add(branch);
            }
            if (parked.Count == 0) return;

            var candidates = new List<(SkinnedMeshRenderer skin, HashSet<Transform> roots)>();
            var shared = new HashSet<Transform>();
            bool body = false;
            foreach (var part in parts)
            {
                if (!(part is SkinnedMeshRenderer skin) || !skin.sharedMesh || !skin.sharedMesh.isReadable) continue;
                var weights = skin.sharedMesh.GetAllBoneWeights();
                if (weights.Length == 0) continue;
                var bones = skin.bones;
                var seen = new bool[bones.Length];
                var roots = new HashSet<Transform>();
                bool mixed = false;
                foreach (var weight in weights)
                {
                    int index = weight.boneIndex;
                    if ((uint)index >= bones.Length) return;
                    if (seen[index]) continue;
                    seen[index] = true;
                    var node = bones[index];
                    while (node && node != hip && node.parent != hip) node = node.parent;
                    if (node && parked.Contains(node)) roots.Add(node);
                    else mixed = true;
                }
                if (mixed)
                {
                    shared.UnionWith(roots);
                    body |= skin.enabled && !skin.forceRenderingOff && skin.gameObject.activeSelf;
                }
                else if (roots.Count != 0) candidates.Add((skin, roots));
            }
            if (!body) return;
            foreach (var item in candidates)
                if (!item.roots.Overlaps(shared)) item.skin.enabled = false;
        }
    }
}
