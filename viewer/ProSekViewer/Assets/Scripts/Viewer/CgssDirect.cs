using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UmaViewerExternal.Cgss;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    // Direct CGSS bundle & face-controller loader ported from UmaViewer's ExternalCgss + CgssLiveFace.
    // Supports pointing directly at a CGSS data/cache root (e.g. Aidoru, viewer/Data + cache or work/assets/every)
    // without requiring manual FBX/GLB exports.
    internal sealed class CgssDirectAssets : MonoBehaviour
    {
        readonly List<Object> _owned = new List<Object>();
        internal CgssControllerFace Face;

        internal T Own<T>(T asset) where T : Object
        {
            _owned.Add(asset);
            return asset;
        }

        internal void Release()
        {
            for (int i = _owned.Count - 1; i >= 0; --i)
            {
                if (!_owned[i]) continue;
                if (Application.isPlaying) Destroy(_owned[i]);
                else DestroyImmediate(_owned[i]);
            }
            _owned.Clear();
            Face = null;
        }

        void OnDestroy() => Release();
    }

    // Port of UmaViewer's CgssLiveFace: samples the head bundle's _face00_ clips once onto an isolated probe rig
    // and drives the exact authored Eye_L, Eye_R, and Mouth bone sets (with all 5 vowels a/i/u/e/o + blink).
    internal sealed class CgssControllerFace
    {
        readonly Part _left, _right, _mouth;
        readonly Transform _eyeL, _eyeR;

        internal static CgssControllerFace TryBind(Transform model, Func<byte[]> loadHeadBundle)
        {
            AssetBundle bundle = null;
            GameObject probe = null;
            try
            {
                if (loadHeadBundle == null) return null;
                var head = model.GetComponentsInChildren<Transform>(true)
                    .SingleOrDefault(t => t.name == "Head" && t.Find("Mouth_bottom_01_C"));
                if (!head) return null;
                var bytes = BundlePlatform.Retarget(loadHeadBundle(), true, (_, _, _) => { });
                if (bytes == null || !(bundle = AssetBundle.LoadFromMemory(bytes)))
                    throw new InvalidDataException("Invalid CGSS head bundle.");
                var path = bundle.GetAllAssetNames().Single(p => p.EndsWith(".controller", StringComparison.OrdinalIgnoreCase));
                var controller = bundle.LoadAsset<RuntimeAnimatorController>(path);
                var clips = controller.animationClips
                    .Where(c => c && c.name.Contains("_face00_") && c.events.Length == 0)
                    .Distinct()
                    .ToDictionary(c => c.name.Substring(c.name.IndexOf("_face00_", StringComparison.Ordinal) + 8));
                probe = new GameObject("CGSS face samples");
                probe.SetActive(false);
                return new CgssControllerFace(head, probe, clips);
            }
            catch (Exception error)
            {
                Debug.LogWarning($"[ProSek] CGSS direct face sync unavailable: {error.Message}");
                return null;
            }
            finally
            {
                if (probe) Object.Destroy(probe);
                if (bundle) bundle.Unload(true);
            }
        }

        CgssControllerFace(Transform head, GameObject probe, Dictionary<string, AnimationClip> clips)
        {
            var parent = probe.transform;
            foreach (string name in new[] { "Position", "Neck", "Head" })
            {
                var child = new GameObject(name).transform;
                child.SetParent(parent, false);
                parent = child;
            }

            var targets = new Dictionary<Transform, Transform>();
            void CopyBones(Transform source, Transform target)
            {
                foreach (Transform bone in source)
                {
                    if (!bone.name.StartsWith("Eye", StringComparison.Ordinal) &&
                        !bone.name.StartsWith("EX_eye_", StringComparison.Ordinal) &&
                        !bone.name.StartsWith("Mouth_", StringComparison.Ordinal) &&
                        !bone.name.StartsWith("Tooth_", StringComparison.Ordinal) &&
                        !bone.name.StartsWith("Cheek_", StringComparison.Ordinal) &&
                        bone.name != "Nose")
                        continue;
                    var sample = new GameObject(bone.name).transform;
                    sample.SetParent(target, false);
                    targets.Add(sample, bone);
                    CopyBones(bone, sample);
                }
            }
            CopyBones(head, parent);
            probe.SetActive(true);
            probe.AddComponent<Animator>().cullingMode = AnimatorCullingMode.AlwaysAnimate;

            clips["eyeL_open"].SampleAnimation(probe, 0);
            clips["eyeR_open"].SampleAnimation(probe, 0);
            float Span(Transform t) => Vector3.Distance(t.Find("Eye_L").localPosition, t.Find("Eye_R").localPosition);
            float scale = Span(head) / Span(parent);
            if (!(scale > 0) || float.IsInfinity(scale)) throw new InvalidDataException("Unbound CGSS eyes.");

            Part Read(string prefix, string rest, params string[] keys)
            {
                foreach (var bone in targets.Keys) bone.localPosition = Vector3.one;
                clips[prefix + rest].SampleAnimation(probe, 0);
                var samples = targets.Keys.Where(t => t.localPosition != Vector3.one).ToArray();
                if (samples.Length == 0) throw new InvalidDataException("No bindings for " + prefix);
                var part = new Part(samples.Select(t => targets[t]).ToArray());
                foreach (string key in keys.Prepend(rest))
                {
                    if (!clips.TryGetValue(prefix + key, out var clip)) continue;
                    foreach (var t in samples) { t.localPosition = Vector3.one; t.localRotation = Quaternion.identity; }
                    clip.SampleAnimation(probe, 0);
                    if (samples.Any(t => !(t.localPosition.sqrMagnitude < 1f) || !(Quaternion.Dot(t.localRotation, t.localRotation) > 0)))
                        throw new InvalidDataException("Invalid CGSS pose: " + key);
                    part.Poses[key] = samples.Select(t => new Pose(t.localPosition * scale, t.localRotation)).ToArray();
                }
                part.Rest = part.Poses[rest];
                return part;
            }

            Part Eye(string prefix) => Read(prefix, "open", "close", "closeSmile", "half", "halfDeep", "openBig", "openLaugh");
            _left = Eye("eyeL_");
            _right = Eye("eyeR_");
            _mouth = Read("mouth_", "close", "a", "i", "u", "e", "o", "smile", "laugh");
            if (_left.Bones.Intersect(_right.Bones).Any() || _mouth.Bones.Intersect(_left.Bones.Concat(_right.Bones)).Any())
                throw new InvalidDataException("Overlapping CGSS face layers.");
            _eyeL = head.Find("Eye_L");
            _eyeR = head.Find("Eye_R");
            // The prefab bind pose is not the controller's neutral expression, even with sync off.
            Apply(default);
        }

        internal void Apply(FacePose p)
        {
            void MixEye(Part eye, float blink, float happy)
            {
                if (blink > 0.0001f)
                {
                    if (happy > 0.35f) eye.Mix("closeSmile", blink);
                    else eye.Mix("close", blink);
                }
                float open = 1f - blink;
                if (happy > 0.0001f && open > 0.01f)
                    eye.Mix("openLaugh", happy * open);
                float halfW = Mathf.Max(p.EyeHalf, p.EyeAngry);
                if (halfW > 0.0001f && open > 0.01f)
                    eye.Mix("half", halfW * open);
                if (p.EyeSad > 0.0001f && open > 0.01f)
                    eye.Mix("halfDeep", p.EyeSad * open);
                if (p.EyeSurprise > 0.0001f && open > 0.01f)
                    eye.Mix("openBig", p.EyeSurprise * open);
            }

            MixEye(_left, p.BlinkL, p.EyeHappyL);
            MixEye(_right, p.BlinkR, p.EyeHappyR);

            float a = Mathf.Clamp01(p.A + p.MouthShout * 0.9f);
            float o = Mathf.Clamp01(p.O + p.MouthSurprise * 0.75f);
            float vowelLoad = Mathf.Clamp01(a + p.I + p.U + p.E + o);
            if (a > 0.0001f) _mouth.Mix("a", a);
            if (p.I > 0.0001f) _mouth.Mix("i", p.I);
            if (p.U > 0.0001f) _mouth.Mix("u", p.U);
            if (p.E > 0.0001f) _mouth.Mix("e", p.E);
            if (o > 0.0001f) _mouth.Mix("o", o);
            float exprScale = 1f - 0.6f * vowelLoad;
            if (p.MouthSmile > 0.0001f && exprScale > 0.05f) _mouth.Mix("smile", p.MouthSmile * exprScale);
            if (p.MouthLaugh > 0.0001f && exprScale > 0.05f) _mouth.Mix("laugh", p.MouthLaugh * exprScale);

            _left.Publish();
            _right.Publish();
            _mouth.Publish();

            if (Mathf.Abs(p.LookX) > 0.001f || Mathf.Abs(p.LookY) > 0.001f)
            {
                var gaze = Quaternion.Euler(-p.LookY * 6f, p.LookX * 8f, 0f);
                if (_eyeL) _eyeL.localRotation = _eyeL.localRotation * gaze;
                if (_eyeR) _eyeR.localRotation = _eyeR.localRotation * gaze;
            }
        }

        internal float MouthMotion => _mouth.MaxDeviation();

        sealed class Part
        {
            internal readonly Dictionary<string, Pose[]> Poses = new Dictionary<string, Pose[]>();
            internal readonly Transform[] Bones;
            internal Pose[] Rest;
            readonly Pose[] _mixed;
            float _total;

            internal Part(Transform[] bones)
            {
                Bones = bones;
                _mixed = new Pose[bones.Length];
            }

            internal void Mix(string key, float weight)
            {
                if (!(weight > 0) || key == null || !Poses.TryGetValue(key, out var pose)) return;
                weight = Mathf.Clamp01(weight);
                _total += weight;
                for (int i = 0; i < _mixed.Length; i++)
                    _mixed[i] = _total == weight ? pose[i] : Blend(_mixed[i], pose[i], weight / _total);
            }

            static Pose Blend(Pose a, Pose b, float w) =>
                new Pose(Vector3.Lerp(a.position, b.position, w), Quaternion.Slerp(a.rotation, b.rotation, w));

            internal void Publish()
            {
                for (int i = 0; i < Bones.Length; i++)
                {
                    if (!Bones[i]) continue;
                    var pose = _total > 0 ? Blend(Rest[i], _mixed[i], Mathf.Clamp01(_total)) : Rest[i];
                    Bones[i].localPosition = pose.position;
                    Bones[i].localRotation = pose.rotation;
                }
                _total = 0;
            }

            internal float MaxDeviation()
            {
                float max = 0;
                for (int i = 0; i < Bones.Length; i++)
                {
                    if (!Bones[i]) continue;
                    float d = Vector3.Distance(Bones[i].localPosition, Rest[i].position)
                            + Quaternion.Angle(Bones[i].localRotation, Rest[i].rotation) * Mathf.Deg2Rad;
                    if (d > max) max = d;
                }
                return max;
            }
        }
    }

    // Port of UmaViewer's ExternalCgss.cs: directly reads CGSS master tables + UnityFS bundles.
    internal static class CgssDirect
    {
        internal sealed class Entry
        {
            public Catalog Catalog;
            public string Id;
            public string CharacterId;
            public string CharacterName;
            public string DressId;
            public string DressName;
            public string HeadKey;
            public string Label;

            public GameObject Load(Transform parent) => CgssDirect.Load(Catalog, Id, parent);
        }

        // Auto-detect a CGSS workspace layout from a single added folder (e.g. a CGSS root,
        // viewer/Data, or a folder containing Data + cache).
        internal static bool TryFindRoots(string folder, out string dataDir, out string assetsDir)
        {
            dataDir = assetsDir = null;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;

            bool IsData(string d) => File.Exists(Path.Combine(d, "master", "tables", "chara_data.json"));
            bool IsAssets(string d) => Directory.Exists(Path.Combine(d, "00")) ||
                                       (Directory.Exists(d) && Directory.EnumerateFiles(d, "3d_chara_head_*.unity3d").Any());

            string[] dataCandidates =
            {
                folder,
                Path.Combine(folder, "viewer", "Data"),
                Path.Combine(folder, "Data"),
            };
            foreach (string cand in dataCandidates)
            {
                if (IsData(cand)) { dataDir = Path.GetFullPath(cand); break; }
            }
            if (dataDir == null) return false;

            string baseRoot = Path.GetFullPath(folder);
            string[] assetCandidates =
            {
                Path.Combine(baseRoot, "cache"),
                Path.Combine(baseRoot, "work", "assets", "every"),
                Path.Combine(baseRoot, "..", "cache"),
                Path.Combine(baseRoot, "..", "..", "cache"),
                Path.Combine(baseRoot, "..", "work", "assets", "every"),
                Path.Combine(baseRoot, "..", "..", "work", "assets", "every"),
                baseRoot,
            };
            foreach (string cand in assetCandidates)
            {
                string full = Path.GetFullPath(cand);
                if (Directory.Exists(full) && IsAssets(full))
                {
                    if (Directory.Exists(Path.Combine(full, "00")) && !File.Exists(Path.Combine(dataDir, "bundles.bin")))
                        continue;
                    assetsDir = full;
                    return true;
                }
            }
            return false;
        }

        internal static List<Entry> CatalogFolder(string dataDir, string assetsDir, out string status)
        {
            var catalog = new Catalog(dataDir, assetsDir);
            var list = new List<Entry>(catalog.models.Count);
            foreach (var m in catalog.models)
            {
                list.Add(new Entry
                {
                    Catalog = catalog,
                    Id = m.id,
                    CharacterId = (m.characterId ?? "").PadLeft(4, '0'),
                    CharacterName = m.name ?? "",
                    DressId = (m.dressId ?? "").PadLeft(4, '0'),
                    DressName = m.dressName ?? "",
                    HeadKey = m.head,
                    Label = $"CGSS / {m.characterId} {m.name} / {m.dressId} {m.dressName}",
                });
            }
            status = $"CGSS: {list.Count} direct bundle outfits ready.";
            return list;
        }

        internal static GameObject Load(Catalog catalog, string id, Transform parent)
        {
            var model = catalog.models.Find(m => m.id == id) ?? throw new ArgumentException("Unknown CGSS model: " + id);
            var opaque = Resources.Load<Shader>("ProSekCgss");
            if (!opaque || !opaque.isSupported) throw new InvalidOperationException("Missing or unsupported ProSekCgss shader.");
            var root = new GameObject(id);
            var assets = root.AddComponent<CgssDirectAssets>();
            try
            {
                var textures = new List<Texture2D>();
                long pixelsUsed = 0;
                Read(catalog.Best("3d_stage_common"), false, true);
                var environment = textures.FirstOrDefault();
                textures.Clear();
                Read(model.bodyTex);
                var stem = StripQuality(model.bodyTex);
                string shared = stem.LastIndexOf('_') == stem.Length - 2 ? stem.Substring(0, stem.Length - 1) + "0" : stem;
                Read(catalog.First(stem + "_cthq", stem + "_multi", shared + "_cthq", shared + "_multi"));
                Read(catalog.First(stem + "_sphq", stem + "_spec", shared + "_sphq", shared + "_spec"));
                var body = Part(model.body, "M_Body");
                textures.Clear();
                Read(model.headTex);
                var face = Part(model.head, "M_Head");

                // Exact UmaViewer ExternalCgss.Load / CGSSViewer CharacterBuilder.AttachBody alignment:
                var target = Joint(body, "Head");
                var source = Joint(face, "Head");
                if (target.parent.name != "Neck" || source.parent.name != "Neck" || source.parent.parent.name != "Position")
                    throw new InvalidDataException("Expected CGSS Neck/Head and Position/Neck/Head.");
                face.SetParent(target.parent, true);
                face.rotation = target.rotation * Quaternion.Inverse(source.rotation) * face.rotation;
                face.position += target.position - source.position;
                var top = face.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Head_Height");
                float height = top ? top.position.y - body.position.y : 0;
                if (model.height > 80 && height > .8f && height < 2.2f)
                    body.localScale *= Mathf.Clamp((model.height + 8f) / (100f * height), .78f, 1.25f);

                root.transform.SetParent(parent, false);
                assets.Face = CgssControllerFace.TryBind(root.transform, () => catalog.Bundle(model.head));
                return root;

                byte[] Read(string key, bool mesh = false, bool env = false)
                {
                    if (key == null) return null;
                    var bytes = BundlePlatform.Retarget(catalog.Bundle(key), mesh, (info, src, offset) =>
                    {
                        string name = info.Name;
                        if (string.IsNullOrEmpty(name) || (env && !name.Contains("env_common"))) return;
                        pixelsUsed += (long)info.Width * info.Height;
                        if (textures.Count >= 32 || pixelsUsed > 32 << 20)
                            throw new InvalidDataException("CGSS texture budget exceeded: " + key);
                        var pixels = TextureDecoder.Decode(src, offset, info.Width, info.Height, info.Format);
                        if (pixels == null) throw new InvalidDataException("Cannot decode CGSS texture: " + name);
                        bool mips = info.MipCount > 1;
                        var texture = assets.Own(new Texture2D(info.Width, info.Height, TextureFormat.RGBA32, mips, Control(name)));
                        texture.name = name;
                        texture.wrapModeU = (TextureWrapMode)info.WrapU;
                        texture.wrapModeV = (TextureWrapMode)info.WrapV;
                        texture.SetPixels32(pixels);
                        texture.Apply(mips, true);
                        textures.Add(texture);
                    });
                    return bytes ?? throw new InvalidDataException("Invalid CGSS UnityFS: " + key);
                }

                Transform Part(string key, string marker)
                {
                    var bundle = AssetBundle.LoadFromMemory(Read(key, true));
                    if (!bundle) throw new InvalidDataException("Cannot load CGSS bundle: " + key);
                    try
                    {
                        string path = bundle.GetAllAssetNames().Single(p => p.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase));
                        var original = bundle.LoadAsset<GameObject>(path);
                        if (!original) throw new InvalidDataException("Missing CGSS FBX: " + key);
                        var bones = new Dictionary<Transform, Transform>();
                        foreach (var t in original.GetComponentsInChildren<Transform>(true))
                        {
                            var copy = new GameObject(t.name).transform;
                            copy.SetParent(t == original.transform ? root.transform : bones[t.parent], false);
                            copy.localPosition = t.localPosition;
                            copy.localRotation = t.localRotation;
                            copy.localScale = t.localScale;
                            copy.gameObject.SetActive(t == original.transform || t.gameObject.activeSelf);
                            bones.Add(t, copy);
                        }
                        var part = bones[original.transform];
                        var skins = original.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                        if (!skins.Any(s => s.name == marker)) throw new InvalidDataException("Missing " + marker + ": " + key);
                        foreach (var skin in skins)
                        {
                            var src = skin.sharedMesh;
                            if (!src || !src.isReadable || src.vertexCount == 0 || src.subMeshCount == 0 || skin.bones.Length == 0)
                                throw new InvalidDataException("Missing readable CGSS geometry: " + skin.name);
                            var mesh = assets.Own(Object.Instantiate(src));
                            var copy = bones[skin.transform].gameObject.AddComponent<SkinnedMeshRenderer>();
                            copy.sharedMesh = mesh;
                            copy.bones = skin.bones.Select(b => bones[b]).ToArray();
                            if (skin.rootBone) copy.rootBone = bones[skin.rootBone];
                            copy.localBounds = skin.localBounds;
                            copy.updateWhenOffscreen = true;
                            for (int i = 0; i < mesh.blendShapeCount; i++)
                                copy.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
                            bool blush = skin.name == "M_Cheek";
                            var materials = skin.sharedMaterials;
                            if (materials.Length != mesh.subMeshCount)
                                throw new InvalidDataException("CGSS submesh mismatch: " + skin.name);
                            for (int i = 0; i < materials.Length; i++)
                                materials[i] = Surface(materials[i] ? materials[i].name : skin.name, blush, marker == "M_Body");
                            copy.sharedMaterials = materials;
                            copy.enabled = !blush && (skin.enabled || skin.name == marker);
                            if (skin.name == marker)
                            {
                                for (var t = copy.transform; t != root.transform; t = t.parent) t.gameObject.SetActive(true);
                            }
                        }
                        return part;
                    }
                    finally { bundle.Unload(true); }
                }

                Material Surface(string name, bool blush, bool isBody)
                {
                    bool accessory = name.Contains("_obj");
                    var main = blush
                        ? textures.Find(t => t.name.EndsWith("cheek_C", StringComparison.OrdinalIgnoreCase))
                        : textures.Where(t => !Control(t.name) && !Spec(t.name) && !t.name.Contains("cheek") &&
                            !t.name.Contains("_mask") && !t.name.Contains("_acif") && t.name.Contains("_obj") == accessory)
                            .OrderByDescending(t => t.width * t.height).FirstOrDefault();
                    if (!main) throw new InvalidDataException("Missing CGSS albedo: " + name);
                    var mat = assets.Own(new Material(opaque));
                    mat.name = name;
                    mat.mainTexture = main;
                    if (blush) return mat;
                    string prefix = StripQuality(main.name) + "_";
                    Texture2D Map(Func<string, bool> match) => textures.Find(t => match(t.name) &&
                        (isBody || (t.name.StartsWith(prefix, StringComparison.Ordinal) && t.name.Contains("_obj") == accessory)));
                    Bind("_ControlMap", "_HasControlMap", Map(Control));
                    Bind("_SpecTex", "_HasSpecTex", Map(Spec));
                    Bind("_GlobalEnvTex", "_HasEnvTex", environment);
                    mat.SetFloat("_Cutoff", 0);
                    if (name.Contains("mayu"))
                    {
                        mat.SetFloat("_IsRich", 0);
                        mat.SetFloat("_OutlineWidth", 0);
                        mat.SetFloat("_DefaultRimMask", 0);
                    }
                    return mat;

                    void Bind(string property, string flag, Texture2D texture)
                    {
                        if (!texture) return;
                        mat.SetTexture(property, texture);
                        mat.SetFloat(flag, 1);
                    }
                }
            }
            catch
            {
                assets.Release();
                if (Application.isPlaying) Object.Destroy(root);
                else Object.DestroyImmediate(root);
                throw;
            }
        }

        static bool Control(string name) => name.Contains("_multi") || name.EndsWith("_cthq", StringComparison.Ordinal);
        static bool Spec(string name) => name.Contains("_spec") || name.EndsWith("_sphq", StringComparison.Ordinal);
        static string StripQuality(string name) => name.EndsWith("_hq", StringComparison.Ordinal) ? name.Substring(0, name.Length - 3) : name;
        static Transform Joint(Transform part, string name) => part.GetComponentsInChildren<Transform>(true).Single(t => t.name == name);
    }
}
