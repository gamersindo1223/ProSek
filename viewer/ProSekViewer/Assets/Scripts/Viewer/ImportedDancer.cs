using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ProSek.Viewer
{
    // Bind before the first graph evaluation. Source paths and the camera's actor references stay native.
    // Retargeting, face mapping, parked-gear hiding, and DynamicBone spring rules follow UmaViewer's
    // OfflineAvatarPose + OfflineLiveFace + CgssLiveFace + OfflineLiveSprings + CySpringDataContainer.
    internal sealed class ImportedDancer : MonoBehaviour
    {
        readonly List<(Transform from, Transform to, Quaternion offset)> _pose = new();
        readonly List<(Transform joint, Vector3 offset)> _move = new();
        readonly List<Renderer> _hiddenOriginals = new();
        readonly List<Material> _materials = new();
        readonly List<Material> _faceSdfMaterials = new();
        SkinnedMeshRenderer _face;
        SekaiFaceReader _faceReader;
        BlendShapeFaceDriver _blendFace;
        Transform _hip;
        Transform _headJoint;
        Vector3 _headLocalRight, _headLocalForward;
        StarRailMouthDriver _starRailMouth;
        ImportedRigPhysics _physics;
        GameObject _model;
        // Session identity for rebinding poses when another cast slot is changed.
        internal ModelCast.Pick Source { get; private set; }
        UmaInstall _uma;
        CgssDirectAssets _cgssDirect;
        bool _cgssGlb;
        float _last = float.NaN;

        static string Token(string name) => name.ToLowerInvariant().Replace("_", "").Replace(".", "").Replace("-", "");

        static IEnumerable<(string name, string human)> Bones()
        {
            yield return ("Hip", "Hips");
            yield return ("Waist", "Waist");
            yield return ("Spine", "Spine");
            yield return ("Chest", "Chest");
            yield return ("Neck", "Neck");
            yield return ("Head", "Head");
            foreach (string side in new[] { "Left", "Right" })
            {
                foreach (var part in new[] { ("Shoulder","Shoulder"), ("Arm","UpperArm"), ("Elbow","LowerArm"), ("Wrist","Hand"),
                    ("Thigh","UpperLeg"), ("Knee","LowerLeg"), ("Ankle","Foot"), ("Toe","Toes") })
                    yield return (side + "_" + part.Item1, side + part.Item2);
                foreach (string finger in new[] { "Thumb", "Index", "Middle", "Ring", "Pinky" })
                {
                    int i = 0;
                    foreach (string segment in new[] { "Proximal", "Intermediate", "Distal" })
                        yield return ($"{side}_{finger}_0{++i}", side + (finger == "Pinky" ? "Little" : finger) + segment);
                }
            }
        }

        public static ImportedDancer Attach(GameObject actor, ModelCast cast, ModelCast.Pick pick)
        {
            var original = actor.GetComponentsInChildren<Renderer>(true);
            var holder = new GameObject("Imported dancer");
            holder.transform.SetParent(actor.transform, false);
            // Keep the empty holder active so Unity runs OnDestroy even after a failed bind.
            try
            {
                var driver = holder.AddComponent<ImportedDancer>();
                driver.Bind(actor, original, cast, pick);
                driver.Source = pick;

                foreach (var r in original)
                {
                    if (!r || !r.enabled) continue;
                    bool prop = false;
                    for (var t = r.transform; t && t != actor.transform; t = t.parent)
                        if (t.name.StartsWith("MusicItem_", StringComparison.Ordinal)) prop = true;
                    if (prop) continue;
                    driver._hiddenOriginals.Add(r);
                    r.enabled = false;
                }
                return driver;
            }
            catch (Exception ex)
            {
                holder.SetActive(false);
                Destroy(holder);
                cast.Error = pick.Label + ": " + ex.Message + " (original kept)";
                Debug.LogWarning("[ProSek] " + cast.Error);
                return null;
            }
        }

        void Bind(GameObject actor, Renderer[] originals, ModelCast cast, ModelCast.Pick pick)
        {
            var src = actor.GetComponentsInChildren<Transform>(true).Where(t => !t.IsChildOf(transform))
                .GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.First());
            _model = pick.Load(transform);
            _model.SetActive(true);
            var all = _model.GetComponentsInChildren<Transform>(true);
            var byName = all.GroupBy(t => Token(t.name)).ToDictionary(g => g.Key, g => g.First());
            var aliases = pick.Gmdl ? GmdlImport.Bones(_model) : (pick.Pmx || pick.Vrm) ? PmxVrmImport.Bones(_model) : null;
            var humanoid = _model.GetComponentsInChildren<Animator>(true).FirstOrDefault(a => a.isHuman);
            var joints = new Dictionary<string, Transform>();
            bool splitCgss = pick.CgssDirect != null;
            Transform extraCgssHead = null;

            foreach (var (name, human) in Bones())
            {
                if (!src.ContainsKey(name)) continue;
                Transform joint = null;
                if (aliases != null)
                    aliases.TryGetValue(name == "Waist" ? "Spine" : name == "Spine" ? "Chest" : name == "Chest" ? "UpperChest" : human, out joint);
                if (!joint && humanoid && Enum.TryParse(human, out HumanBodyBones bone))
                    joint = humanoid.GetBoneTransform(bone);
                if (!joint && splitCgss && (name == "Neck" || name == "Head") && joints.TryGetValue("Chest", out var chest))
                {
                    // Exact UmaViewer OfflineAvatarPose CGSS split-head handling:
                    // body Waist/Chest/Neck/Head plus separate face Position/Neck/Head beneath body Neck.
                    var bodyNeck = chest.Find("Neck");
                    if (name == "Neck") joint = bodyNeck;
                    else if (bodyNeck)
                    {
                        joint = bodyNeck.Find("Head");
                        foreach (var other in bodyNeck.GetComponentsInChildren<Transform>(true))
                            if (other != joint && other.name == "Head" && other.parent && other.parent.name == "Neck")
                                extraCgssHead = other;
                    }
                }
                int split = name.IndexOf('_');
                string suffix = split < 0 ? name : name.Substring(split + 1) + "_" + name[0];
                if (!joint && !byName.TryGetValue(Token(name), out joint) && !byName.TryGetValue(Token(suffix), out joint))
                    byName.TryGetValue(Token(human), out joint);
                if (!joint && splitCgss && name.StartsWith("Left_Index_01", StringComparison.Ordinal))
                    byName.TryGetValue("iindex01l", out joint);
                if (!joint && splitCgss && name.StartsWith("Right_Index_01", StringComparison.Ordinal))
                    byName.TryGetValue("iindex01r", out joint);
                if (joint && !joints.ContainsValue(joint)) joints.Add(name, joint);
            }
            foreach (var animator in _model.GetComponentsInChildren<Animator>(true)) animator.enabled = false;
            foreach (string required in new[] { "Hip", "Head", "Left_Arm", "Right_Arm", "Left_Thigh", "Right_Thigh", "Left_Knee", "Right_Knee", "Left_Ankle", "Right_Ankle" })
                if (!joints.ContainsKey(required)) throw new InvalidDataException("Missing joint: " + required);

            Quaternion Facing(Dictionary<string, Transform> map)
            {
                var axis = map["Right_Arm"].position - map["Left_Arm"].position;
                var up = (map["Head"].position - map["Hip"].position).normalized;
                var forward = Vector3.Cross(axis.normalized, up);
                if (!(forward.sqrMagnitude > 1e-10f)) throw new InvalidDataException("Degenerate rig facing");
                return Quaternion.LookRotation(forward, up);
            }
            float Height(Dictionary<string, Transform> map) => Vector3.Distance(map["Head"].position,
                (map["Left_Ankle"].position + map["Right_Ankle"].position) * 0.5f);
            float scale = Height(src) / Height(joints);
            if (!(scale > 0.0001f && scale < 10000f)) throw new InvalidDataException("Invalid model height");
            transform.rotation = Facing(src) * Quaternion.Inverse(Facing(joints)) * transform.rotation;
            transform.localScale = Vector3.one * scale;
            _hip = src["Hip"];
            transform.position += _hip.position - joints["Hip"].position;
            _headJoint = joints["Head"];
            _headLocalRight = _headJoint.InverseTransformDirection(_model.transform.right);
            _headLocalForward = _headJoint.InverseTransformDirection(_model.transform.forward);

            // Match UmaViewer OfflineAvatarPose: when Hip and Waist are siblings under a common
            // unmapped root (CGSS / Uma), OR when Hip has a direct unmapped Bip001/pelvis-twist
            // parent with skinned sibling branches (Genshin +PelvisTwist CF A01 -> +SkirtF*),
            // translate that common parent so sibling skirt/cloth/tail roots move with the dancer!
            Transform commonRoot = null;
            if (joints.TryGetValue("Hip", out var dstHip) && joints.TryGetValue("Waist", out var dstWaist))
            {
                if (dstHip.parent && dstHip.parent == dstWaist.parent && dstHip.parent != _model.transform &&
                    dstHip.parent.IsChildOf(_model.transform) && !joints.ContainsValue(dstHip.parent))
                {
                    commonRoot = dstHip.parent;
                }
                else if (dstHip.parent && dstHip.parent != _model.transform && dstHip.parent.IsChildOf(_model.transform) &&
                    !joints.ContainsValue(dstHip.parent))
                {
                    // Check for skinned helper siblings under Bip001 (e.g. Genshin +PelvisTwist CF A01).
                    foreach (Transform sib in dstHip.parent)
                    {
                        if (sib == dstHip) continue;
                        if (sib.name.StartsWith("+PelvisTwist", StringComparison.OrdinalIgnoreCase))
                        {
                            commonRoot = dstHip.parent;
                            _pose.Add((src["Hip"], sib, Quaternion.Inverse(src["Hip"].rotation) * sib.rotation));
                            break;
                        }
                    }
                }
                if (commonRoot != null)
                    _move.Add((commonRoot, Quaternion.Inverse(_hip.rotation) * (commonRoot.position - _hip.position)));
            }

            // Unity traversal is parent first, including rigs where Hip and Waist are siblings.
            var wristTurns = new List<(Transform wrist, Quaternion turn)>(2);
            foreach (var dst in all)
            {
                string key = joints.FirstOrDefault(kv => kv.Value == dst).Key;
                if (key == null)
                {
                    if (extraCgssHead && dst == extraCgssHead)
                        _pose.Add((src["Head"], dst, Quaternion.Inverse(src["Head"].rotation) * dst.rotation));
                    continue;
                }
                var from = src[key];
                if (commonRoot == null && !joints.Values.Any(parent => parent != dst && dst.IsChildOf(parent)))
                    _move.Add((dst, Quaternion.Inverse(_hip.rotation) * (dst.position - _hip.position)));
                Quaternion rest = dst.rotation;
                if (key.EndsWith("_Arm") || key.EndsWith("_Elbow") || key.EndsWith("_Thigh") || key.EndsWith("_Knee"))
                {
                    string side = key.Split('_')[0];
                    string part = key.Substring(side.Length + 1);
                    string end = side + "_" + (part == "Arm" ? "Elbow" : part == "Elbow" ? "Wrist" : part == "Thigh" ? "Knee" : "Ankle");
                    if (joints.TryGetValue(end, out var child) && src.TryGetValue(end, out var srcEnd))
                    {
                        var dstVec = child.position - dst.position;
                        var srcVec = srcEnd.position - from.position;
                        if (dstVec.sqrMagnitude > 1e-10f && srcVec.sqrMagnitude > 1e-10f)
                        {
                            var turn = Quaternion.FromToRotation(dstVec, srcVec);
                            rest = turn * rest;
                            if (part == "Elbow" && child.IsChildOf(dst)) wristTurns.Add((child, turn));
                        }
                    }
                }
                // Absolute rotation writes must carry the forearm correction through the fingers.
                foreach (var hand in wristTurns)
                    if (dst.IsChildOf(hand.wrist)) rest = hand.turn * rest;
                _pose.Add((from, dst, Quaternion.Inverse(from.rotation) * rest));
            }

            // Hide combat props parked below the knees under the pelvis (UmaViewer OfflineAvatarPose.HideParkedGear).
            var renderers = _model.GetComponentsInChildren<Renderer>(true);
            ImportedAttachments.HideParkedGear(joints, renderers);

            // Bind the Sekai facial reader and destination face rig (Uma FaceDrivenKeyTarget,
            // CGSS direct controller clips, CGSS GLB presets, ZZZ/WuWa/SilverPalace/generic blendshapes,
            // or Star Rail bone-driven mouth/eyelids/brows/gaze).
            _face = originals.OfType<SkinnedMeshRenderer>().FirstOrDefault(r => r.name == "Face" && r.sharedMesh);
            _cgssDirect = _model.GetComponent<CgssDirectAssets>();
            _cgssGlb = pick.Cgss;
            _uma = _model.GetComponent<UmaInstall>();
            bool umaFace = _uma && _uma.HasFaceDriver;
            bool cgssDirectFace = _cgssDirect && _cgssDirect.Face != null;

            if (cast.LipSync && _face)
            {
                _faceReader = new SekaiFaceReader(_face);
                if (!umaFace && !cgssDirectFace && !_cgssGlb)
                {
                    _blendFace = BlendShapeFaceDriver.TryBind(_model);
                    if (_blendFace == null || !_blendFace.HasVowels)
                        _starRailMouth = StarRailMouthDriver.TryBind(_model);
                }
            }
            else _face = null;

            // Bind UmaViewer DynamicBone + CySpring / game-specific spring chains.
            if (cast.Physics)
            {
                var driven = new HashSet<Transform>(joints.Values);
                if (extraCgssHead) driven.Add(extraCgssHead);
                _physics = new ImportedRigPhysics(_model.transform, _uma, driven);
            }

            bool HasVisibleGeometry(Renderer r)
            {
                if (!r || !r.enabled || r.forceRenderingOff || r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) return false;
                // Check the imported branch only; the actor may be temporarily hidden by the timeline.
                for (var t = r.transform; t && t != transform; t = t.parent)
                    if (!t.gameObject.activeSelf) return false;
                var mesh = r is SkinnedMeshRenderer skin ? skin.sharedMesh :
                    r is MeshRenderer && r.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (!mesh || mesh.vertexCount < 3) return false;
                var slots = r.sharedMaterials;
                for (int i = 0; i < mesh.subMeshCount && i < slots.Length; i++)
                    if (slots[i] && mesh.GetTopology(i) == MeshTopology.Triangles && mesh.GetIndexCount(i) >= 3) return true;
                return false;
            }
            if (!renderers.Any(HasVisibleGeometry)) throw new InvalidDataException("No visible triangle geometry");
            var bundleCopies = pick.Uma == null && !splitCgss && !pick.Cgss &&
                string.Equals(Path.GetExtension(pick.Key), ".bundle", StringComparison.OrdinalIgnoreCase)
                ? new Dictionary<Material, Material>() : null;
            foreach (var r in renderers)
            {
                if (r is SkinnedMeshRenderer skin) skin.updateWhenOffscreen = true;
                var materials = r.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var m = materials[i];
                    if (!m) continue;
                    if (m.shader && m.shader.isSupported && m.shader.name != "Hidden/InternalErrorShader")
                    {
                        if (m.shader.name.StartsWith("ProSek/", StringComparison.Ordinal))
                        {
                            if (bundleCopies != null)
                            {
                                if (!bundleCopies.TryGetValue(m, out var clone))
                                {
                                    clone = new Material(m);
                                    _materials.Add(clone);
                                    bundleCopies.Add(m, clone);
                                }
                                m = materials[i] = clone;
                            }
                            if (m.HasProperty("_Flat")) m.SetFloat("_Flat", cast.Flat ? 1f : 0f);
                            if (m.HasProperty("_StageTint")) m.SetFloat("_StageTint", cast.StageTint);
                            if (m.HasProperty("_Shadows") && !cast.Shadows) m.SetFloat("_Shadows", 0f);
                            if (m.HasProperty("_OutlineWidth") && !cast.Outlines) m.SetFloat("_OutlineWidth", 0f);
                            if (m.HasProperty("_LightMode") && m.GetFloat("_LightMode") > 1.5f && !_faceSdfMaterials.Contains(m))
                                _faceSdfMaterials.Add(m);
                            continue;
                        }
                        if (!cast.Flat) continue;
                        if (m.HasProperty("_Flat"))
                        {
                            var copy = new Material(m);
                            _materials.Add(copy);
                            copy.SetFloat("_Flat", 1f);
                            materials[i] = copy;
                            continue;
                        }
                    }
                    var replacement = new Material(Resources.Load<Shader>("ImportedToon"));
                    _materials.Add(replacement);
                    if (m.HasProperty("_MainTex")) replacement.mainTexture = m.GetTexture("_MainTex");
                    if (m.HasProperty("_Color")) replacement.color = m.color;
                    replacement.SetFloat("_Flat", cast.Flat ? 1f : 0f);
                    replacement.SetFloat("_StageTint", cast.StageTint);
                    replacement.SetFloat("_Shadows", cast.Shadows ? 1f : 0f);
                    if (m.HasProperty("_Cutoff")) replacement.SetFloat("_Cutoff", m.GetFloat("_Cutoff"));
                    materials[i] = replacement;
                }
                r.sharedMaterials = materials;
            }
            Sample(0);
            Debug.Log($"[ProSek] Cast {actor.name}: {pick.Label} joints={_pose.Count} faceShapes={_blendFace?.BoundCount ?? 0} srMouth={_starRailMouth?.JointCount ?? 0} srLids={_starRailMouth?.LidCount ?? 0} umaFace={umaFace} cgssDirect={cgssDirectFace} cgssGlb={_cgssGlb} springs={_physics?.Count ?? 0}");
        }

        public void Sample(float time)
        {
            foreach (var p in _move) p.joint.position = _hip.position + _hip.rotation * p.offset;
            foreach (var p in _pose) p.to.rotation = p.from.rotation * p.offset;
            if (_headJoint && _faceSdfMaterials.Count > 0)
            {
                Vector3 hr = _headJoint.TransformDirection(_headLocalRight);
                Vector3 hf = _headJoint.TransformDirection(_headLocalForward);
                var vr = new Vector4(hr.x, hr.y, hr.z, 1f);
                var vf = new Vector4(hf.x, hf.y, hf.z, 1f);
                for (int i = 0; i < _faceSdfMaterials.Count; i++)
                {
                    _faceSdfMaterials[i].SetVector("_FaceHeadRight", vr);
                    _faceSdfMaterials[i].SetVector("_FaceHeadForward", vf);
                }
            }
            if (_faceReader != null) ApplyFace(_faceReader.Read());
            _physics?.Step(time);
            _last = time;
        }

        void ApplyFace(in FacePose face)
        {
            if (_cgssDirect && _cgssDirect.Face != null) _cgssDirect.Face.Apply(face);
            else if (_cgssGlb) CgssImport.SetFace(_model, in face);
            else if (_uma && _uma.HasFaceDriver) _uma.SetFace(in face);
            else _blendFace?.Apply(face);
            _starRailMouth?.Apply(face);
        }

        internal void CheckBindings()
        {
            if (_faceReader != null) CheckFace();
            if (!_uma) return;
            var rig = _model.GetComponentsInChildren<Transform>().FirstOrDefault(t => t.name == "Position" && _pose.All(p => p.to.IsChildOf(t)));
            var skins = _model.GetComponentsInChildren<SkinnedMeshRenderer>().Where(s => s.enabled).ToArray();
            int bound = skins.Count(s => rig && s.rootBone && s.rootBone.IsChildOf(rig) && s.bones.Length > 0 &&
                s.bones.All(b => b && b.IsChildOf(rig)));
            int textured = skins.Count(s => s.sharedMaterial && s.sharedMaterial.mainTexture);
            Debug.Log($"[ProSek] skins={skins.Length} bound={bound} textured={textured} nativeFaceHidden={_face && !_face.enabled}");
            if (_uma.HasFaceDriver) _uma.CheckFace();
        }

        // Preview only: compare actual skin controls at a fixed body pose, not source weights.
        void CheckFace()
        {
            var skins = _model.GetComponentsInChildren<SkinnedMeshRenderer>().Where(s => s.enabled && s.sharedMesh).ToArray();
            var bones = skins.SelectMany(s => s.bones).Where(b => b).Distinct().ToArray();
            float[] Probe(FacePose pose)
            {
                ApplyFace(pose);
                var values = new List<float>();
                foreach (var s in skins)
                    for (int i = 0; i < s.sharedMesh.blendShapeCount; i++) values.Add(s.GetBlendShapeWeight(i));
                foreach (var b in bones)
                {
                    var p = b.localPosition;
                    var r = b.localRotation;
                    var scale = b.localScale;
                    values.AddRange(new[] { p.x, p.y, p.z, r.x, r.y, r.z, r.w, scale.x, scale.y, scale.z });
                }
                return values.ToArray();
            }
            var neutral = Probe(default);
            var vowels = new[] { new FacePose { A = 1 }, new FacePose { I = 1 }, new FacePose { U = 1 },
                new FacePose { E = 1 }, new FacePose { O = 1 } };
            var active = vowels.Select(Probe).Where(v => !v.SequenceEqual(neutral)).ToList();
            int distinct = active.Where((v, i) => !active.Take(i).Any(a => a.SequenceEqual(v))).Count();
            var left = Probe(new FacePose { BlinkL = 1 });
            var right = Probe(new FacePose { BlinkR = 1 });
            bool split = !left.SequenceEqual(right) && !left.SequenceEqual(neutral) && !right.SequenceEqual(neutral);
            bool reset = Probe(default).SequenceEqual(neutral);
            ApplyFace(_faceReader.Read());
            Debug.Log($"[ProSek] face probe {transform.parent.name} vowels={active.Count} distinct={distinct} splitEyes={split} neutral={reset}");
        }

        internal string Measurement()
        {
            // Measure the destination: a singing source can still drive an unbound mouth.
            float motion = _uma && _uma.HasFaceDriver ? _uma.MouthMotion : 0;
            if (_cgssDirect && _cgssDirect.Face != null)
                motion = Mathf.Max(motion, _cgssDirect.Face.MouthMotion);
            if (_cgssGlb && _model.TryGetComponent<CgssAssets>(out var cgss))
                foreach (var p in cgss.mouth)
                    if (p.bone) motion = Mathf.Max(motion, Vector3.Distance(p.bone.localPosition, p.rest.position)
                        + Quaternion.Angle(p.bone.localRotation, p.rest.rotation) * Mathf.Deg2Rad);
            if (_starRailMouth != null)
                motion = Mathf.Max(motion, _starRailMouth.MaxMotion);
            if (_blendFace != null)
                motion = Mathf.Max(motion, _blendFace.MouthMotion);
            int moving = _physics?.MovingCount ?? 0;
            var arm = _pose.First(p => p.from.name == "Left_Arm").to;
            return FormattableString.Invariant($"{transform.parent.name} t={_last:F3} arm={arm.eulerAngles:F2} mouthMotion={motion:F6} movingSprings={moving}");
        }

        void OnDisable()
        {
            _last = float.NaN;
            _physics?.Reset();
        }

        void OnDestroy()
        {
            foreach (var r in _hiddenOriginals)
                if (r) r.enabled = true;
            _physics?.Dispose();
            foreach (var m in _materials) Destroy(m);
        }
    }
}
