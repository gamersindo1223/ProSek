using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using ProSek.Core;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Loads a dancer for a Live PV and drives it with the song's motion clip.
    ///
    /// The body bundle carries the model, skeleton and Animator; the dance itself
    /// lives in `live_pv/timeline/{id}/character` as a generic clip that binds to
    /// the skeleton by transform-path hash. Because the prefab reproduces the
    /// hierarchy the game builds, playing the clip on the prefab's own Animator
    /// binds without any retargeting.
    /// </summary>
    public class CharacterPlayer : MonoBehaviour, IPvTimeSink
    {
        private PjskBundleLoader _loader;
        private readonly List<GameObject> _dancers = new List<GameObject>();
        private readonly List<GameObject> _attachments = new List<GameObject>();
        private readonly List<PlayableGraph> _graphs = new List<PlayableGraph>();
        private readonly List<AnimationClipPlayable> _playables = new List<AnimationClipPlayable>();
        private readonly List<AnimationClip> _availableClips = new List<AnimationClip>();
        private AnimationClip _motion;
        private int _selectedClipIndex = -1;
        private bool _standaloneMode;

        public bool HasDancer => _dancers.Count > 0;
        public float MotionDuration => _motion != null ? _motion.length : 0f;
        public AnimationClip ActiveClip => _motion;
        public IReadOnlyList<AnimationClip> AvailableClips => _availableClips;
        public int SelectedClipIndex => _selectedClipIndex;
        public bool StandalonePlaying { get; set; }
        public bool StandaloneLoop { get; set; } = true;
        public float PlaybackSpeed { get; set; } = 1f;
        public float StandaloneTime { get; private set; }
        public string LastError { get; private set; }
        public int DancerCount => _dancers.Count;

        /// <summary>The instantiated dancers, for callers that need to inspect them.</summary>
        public IReadOnlyList<GameObject> Dancers => _dancers;

        /// <summary>Replace the game's precompiled Android shaders with local substitutes.</summary>
        public bool RemapShaders { get; set; } = true;

        public void Initialize(PjskBundleLoader loader)
        {
            _loader = loader;
        }

        /// <summary>
        /// Build every dancer listed for a song. Returns how many loaded; a song
        /// whose body bundles were never downloaded returns 0 rather than throwing,
        /// because that is the normal state until the song is opened in-game.
        /// </summary>
        public int LoadDancers(int musicId, IReadOnlyList<int> characterIds)
        {
            return LoadDancers(musicId, characterIds, true);
        }

        /// <summary>
        /// Build every dancer listed for a song. Returns how many loaded; a song
        /// whose body bundles were never downloaded returns 0 rather than throwing,
        /// because that is the normal state until the song is opened in-game.
        ///
        /// <paramref name="withMotion"/> is false for the model viewer, which wants
        /// the character in its bind pose rather than mid-dance.
        /// </summary>
        public int LoadDancers(int musicId, IReadOnlyList<int> characterIds, bool withMotion)
        {
            Clear();
            _standaloneMode = !withMotion;
            if (characterIds == null || characterIds.Count == 0)
            {
                return 0;
            }

            AnimationClip motion = withMotion ? LoadMotion(musicId) : null;
            _motion = motion;

            int loaded = 0;
            for (int i = 0; i < characterIds.Count; i++)
            {
                GameObject dancer = LoadDancer(characterIds[i], i, characterIds.Count);
                if (dancer != null)
                {
                    loaded++;
                    if (motion != null)
                    {
                        Play(dancer, motion);
                    }
                }
            }
            return loaded;
        }

        /// <summary>The dance clip for a song, or null when the timeline is not on disk.</summary>
        private AnimationClip LoadMotion(int musicId)
        {
            try
            {
                string bundleName = PjskPaths.Timeline(musicId, "character");
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                return bundle.LoadAllAssets<AnimationClip>()
                    .FirstOrDefault(c => c.name.StartsWith("motion_", StringComparison.Ordinal))
                    ?? bundle.LoadAllAssets<AnimationClip>()
                        .OrderByDescending(c => c.length)
                        .FirstOrDefault();
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Debug.LogWarning($"[ProSek] motion unavailable: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// Load one character body. The costume and variant come from the master
        /// data; when the exact bundle is absent the default costume is tried.
        /// </summary>
        private GameObject LoadDancer(int characterId, int slot, int count)
        {
            foreach (string bundleName in BodyBundleCandidates(characterId))
            {
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                    GameObject prefab = PickBodyPrefab(bundle);
                    if (prefab == null)
                    {
                        continue;
                    }

                    GameObject dancer = Instantiate(prefab);
                    dancer.name = $"Dancer_{characterId}_{slot}";
                    if (RemapShaders)
                    {
                        PjskMaterialRemap.Apply(dancer, true);
                    }

                    // The body bundle holds the torso and limbs only; the game hangs a
                    // separate face bundle off the neck bone for head, hair and eyes.
                    AttachFace(dancer, characterId);
                    LogSkinDiagnostics(dancer, characterId);

                    // Spread the dancers evenly and keep the group centred until the
                    // real formation data is decoded.
                    float spacing = 2.0f;
                    float offset = (slot - (count - 1) * 0.5f) * spacing;
                    dancer.transform.position = new Vector3(offset, 0f, 0f);
                    dancer.transform.localScale = Vector3.one * DancerScale;
                    _dancers.Add(dancer);
                    LastError = null;
                    return dancer;
                }
                catch (Exception e)
                {
                    LastError = e.Message;
                }
            }

            Debug.LogWarning($"[ProSek] no body bundle on disk for character {characterId}");
            return null;
        }

        private static IEnumerable<string> BodyBundleCandidates(int characterId)
        {
            foreach (string variant in PjskGeneratedConfig.BodyVariants)
            {
                yield return PjskPaths.CharacterBodyV2(characterId, PjskGeneratedConfig.DefaultCostumeId, variant);
            }
        }

        private static IEnumerable<string> FaceBundleCandidates(int characterId)
        {
            yield return PjskPaths.CharacterFaceV2(characterId, $"{PjskGeneratedConfig.DefaultCostumeId:0000}");
            yield return PjskPaths.CharacterFaceCommon;
        }

        /// <summary>
        /// Merge a head bundle into the body. The face prefab ships with its own copy
        /// of the upper skeleton, so it cannot simply be parented under the neck: the
        /// two skeletons would stack and the hair would stretch. Instead the face is
        /// laid over the body in the same bind space, its hair bones are hung off the
        /// body's head, and every face renderer is rebound onto the body's bones by
        /// name. That way one skeleton drives everything.
        /// </summary>
        private void AttachFace(GameObject dancer, int characterId)
        {
            foreach (string bundleName in FaceBundleCandidates(characterId))
            {
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                    GameObject prefab = PickBodyPrefab(bundle);
                    if (prefab == null)
                    {
                        continue;
                    }

                    GameObject face = Instantiate(prefab);
                    face.name = "Face";
                    face.transform.SetParent(dancer.transform, false);
                    face.transform.localPosition = Vector3.zero;
                    face.transform.localRotation = Quaternion.identity;
                    face.transform.localScale = Vector3.one;

                    Transform bodyHead = FindDeep(dancer.transform, PjskGeneratedConfig.HeadBoneName);
                    Transform faceHead = FindDeep(face.transform, PjskGeneratedConfig.HeadBoneName);

                    // The face prefab carries its own copy of the upper skeleton,
                    // and that copy is not authored in the body's space: its head
                    // sits about 0.8 m from where the body's head does. Rebind the
                    // meshes without correcting that and every face and hair vertex
                    // is dragged by the difference - the hair streams straight
                    // through the floor. Sliding the whole face onto the body's head
                    // first puts every bone of the same name where its bind pose
                    // expects it, so the rebind below is a no-op geometrically.
                    if (bodyHead != null && faceHead != null)
                    {
                        Vector3 faceWas = faceHead.position;
                        Vector3 delta = bodyHead.position - faceWas;
                        face.transform.position += delta;
                        Debug.Log($"[ProSek] face align {characterId}: faceHead {faceWas} " +
                                  $"bodyHead {bodyHead.position} delta {delta}");
                    }

                    // Hair bones exist only in the head bundle. Move the ones the body
                    // does not already own under the body's head so they follow it.
                    if (bodyHead != null && faceHead != null)
                    {
                        var orphans = new List<Transform>();
                        foreach (Transform child in faceHead)
                        {
                            if (IsHairOrExtraBone(child.name))
                            {
                                orphans.Add(child);
                            }
                        }
                        foreach (Transform orphan in orphans)
                        {
                            // Keep the bone's local offset from the head it was
                            // authored under. The face prefab carries its own copy of
                            // the upper skeleton, and that copy does not necessarily
                            // sit where the body's does; preserving the world position
                            // would then leave the hair roots at the face's origin -
                            // at the character's feet - and the strands would be
                            // dragged straight down through the floor.
                            orphan.SetParent(bodyHead, false);
                        }
                    }

                    // Rebind: one skeleton from here on.
                    var bodyBones = new Dictionary<string, Transform>(StringComparer.Ordinal);
                    foreach (Transform t in dancer.GetComponentsInChildren<Transform>(true))
                    {
                        if (!bodyBones.ContainsKey(t.name))
                        {
                            bodyBones[t.name] = t;
                        }
                    }

                    foreach (SkinnedMeshRenderer smr in face.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        Transform[] bones = smr.bones;
                        for (int i = 0; i < bones.Length; i++)
                        {
                            if (bones[i] != null && bodyBones.TryGetValue(bones[i].name, out Transform target))
                            {
                                bones[i] = target;
                            }
                        }
                        smr.bones = bones;
                        if (smr.rootBone != null && bodyBones.TryGetValue(smr.rootBone.name, out Transform root))
                        {
                            smr.rootBone = root;
                        }
                    }

                    if (RemapShaders)
                    {
                        PjskMaterialRemap.Apply(face, true);
                    }

                    _attachments.Add(face);
                    LastError = null;
                    return;
                }
                catch (Exception e)
                {
                    LastError = e.Message;
                }
            }

            Debug.LogWarning($"[ProSek] no face bundle on disk for character {characterId}");
        }

        private static bool IsHairOrExtraBone(string boneName)
        {
            foreach (string prefix in PjskGeneratedConfig.HairBonePrefixes)
            {
                if (boneName.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            foreach (string sub in PjskGeneratedConfig.HairBoneSubstrings)
            {
                if (boneName.IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return t;
                }
            }
            return null;
        }

        /// <summary>
        /// Report how far each skinned mesh's bones sit from their bind pose. A
        /// skinned mesh is only undeformed while every bone sits where the bind
        /// pose put it, so the worst offender names the bone a rebind left in the
        /// wrong place - which is what stretches hair or limbs through the floor.
        /// </summary>
        private static void LogSkinDiagnostics(GameObject root, int characterId)
        {
            var report = new StringBuilder();
            foreach (SkinnedMeshRenderer smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Mesh mesh = smr.sharedMesh;
                if (mesh == null)
                {
                    continue;
                }

                Matrix4x4[] bindposes = mesh.bindposes;
                Transform[] bones = smr.bones;
                int pairs = Mathf.Min(bindposes.Length, bones.Length);
                int nulls = 0;
                float worst = 0f;
                string worstName = "none";
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null)
                    {
                        nulls++;
                        continue;
                    }
                    if (i >= pairs)
                    {
                        continue;
                    }
                    Vector3 expected = smr.transform.TransformPoint(bindposes[i].inverse.MultiplyPoint3x4(Vector3.zero));
                    float distance = Vector3.Distance(expected, bones[i].position);
                    if (distance > worst)
                    {
                        worst = distance;
                        worstName = bones[i].name;
                    }
                }

                report.Append($" | {smr.name}: {bones.Length} bones {nulls} null, {pairs} bindposes, " +
                              $"root '{(smr.rootBone != null ? smr.rootBone.name : "null")}', " +
                              $"worst {worst:F2}m '{worstName}'");
            }
            Debug.Log($"[ProSek] skin {characterId}:{report}");
        }

        /// <summary>
        /// Pick the model root out of a body bundle. A body bundle holds several
        /// roots (`body`, `sit_body`, `mdl_*`); the model root is the one that owns
        /// the skinned meshes.
        /// </summary>
        private static GameObject PickBodyPrefab(AssetBundle bundle)
        {
            GameObject[] all = bundle.LoadAllAssets<GameObject>();
            if (all.Length == 0)
            {
                return null;
            }

            // `mdl_*` roots are the raw FBX imports; the game instantiates the
            // assembled prefab beside them, so prefer anything else.
            GameObject[] assembled = all
                .Where(go => !go.name.StartsWith("mdl_", StringComparison.Ordinal))
                .ToArray();
            GameObject[] pool = assembled.Length > 0 ? assembled : all;

            GameObject withSkins = pool
                .Where(go => go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0)
                .OrderByDescending(go => go.GetComponentsInChildren<Transform>(true).Length)
                .FirstOrDefault();
            if (withSkins != null)
            {
                return withSkins;
            }

            return pool.OrderByDescending(go => go.GetComponentsInChildren<Transform>(true).Length).First();
        }

        private void Play(GameObject dancer, AnimationClip clip)
        {
            Animator animator = dancer.GetComponent<Animator>() ?? dancer.GetComponentInChildren<Animator>();
            if (animator == null)
            {
                return;
            }

            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            PlayableGraph graph = PlayableGraph.Create($"ProSekDancer_{dancer.name}");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            AnimationClipPlayable playable = AnimationClipPlayable.Create(graph, clip);
            playable.SetApplyFootIK(false);
            playable.SetApplyPlayableIK(false);

            AnimationPlayableOutput output = AnimationPlayableOutput.Create(graph, "dancer", animator);
            output.SetSourcePlayable(playable);
            graph.Play();
            graph.Evaluate(0f);

            _graphs.Add(graph);
            _playables.Add(playable);
        }

        /// <summary>
        /// Where the dance starts on the MV timeline, relative to the camera clip.
        /// Both the camera timeline and the character timeline place their clips at
        /// 6.00 s, and each clip is played from its own zero, so they already line
        /// up; the offset exists only to correct a song that turns out to drift.
        /// </summary>
        public float StartOffset { get; set; } = 0f;

        /// <summary>
        /// Uniform scale for each dancer. The body mesh measures 0.835 units from
        /// the floor to the neck, so the models are authored at roughly 1.05 units
        /// tall and the game scales them up when it places them on the stage. The
        /// MV camera path is authored at human eye level (about 1.7 units), which
        /// only lines up once the dancers are scaled to match.
        /// </summary>
        public float DancerScale { get; set; } = 1.6f;

        /// <summary>
        /// Describe what the dancers resolved to. In a player build the game's
        /// shaders are absent, so a material that lost its texture and a material
        /// that never had one look identical on screen; this reports the counts and
        /// the first few material/texture pairs so the difference is visible in the
        /// log instead.
        /// </summary>
        public string Describe()
        {
            if (_dancers.Count == 0)
            {
                return "no dancers";
            }

            var text = new StringBuilder();
            for (int i = 0; i < _dancers.Count && i < 2; i++)
            {
                GameObject dancer = _dancers[i];
                Renderer[] renderers = dancer.GetComponentsInChildren<Renderer>(true);
                int materials = 0;
                int textured = 0;
                var samples = new StringBuilder();
                foreach (Renderer renderer in renderers)
                {
                    foreach (Material material in renderer.sharedMaterials)
                    {
                        if (material == null)
                        {
                            continue;
                        }
                        materials++;
                        if (material.mainTexture != null)
                        {
                            textured++;
                        }
                        if (samples.Length < 220)
                        {
                            string tex = material.mainTexture != null ? material.mainTexture.name : "-";
                            samples.Append(' ').Append(material.name).Append(':').Append(tex).Append(';');
                        }
                    }
                }

                Animator animator = dancer.GetComponentInChildren<Animator>();
                string animatorState = animator == null
                    ? "no animator"
                    : $"animator avatar {(animator.avatar != null ? "ok" : "null")} enabled {animator.enabled}";

                text.Append($"dancer{i}: {renderers.Length} renderers, {textured}/{materials} textured, {animatorState} |{samples}");
                if (i + 1 < _dancers.Count && i + 1 < 2)
                {
                    text.Append(" || ");
                }
            }
            return text.ToString();
        }

        /// <summary>Evaluate every dancer at an absolute time, shared with the camera.</summary>
        public void Sample(float time)        {
            float local = Mathf.Max(0f, time - StartOffset);
            for (int i = 0; i < _graphs.Count; i++)
            {
                if (_graphs[i].IsValid() && _playables[i].IsValid())
                {
                    // Same rule as the camera: Evaluate advances by a delta, so the
                    // absolute time has to be set on the playable first.
                    _playables[i].SetTime(local);
                    _graphs[i].Evaluate(0f);
                }
            }
        }

        public bool LoadArbitraryModelBundle(string bundleName)
        {
            Clear();
            _standaloneMode = true;
            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                GameObject prefab = PickBodyPrefab(bundle);
                if (prefab == null)
                {
                    LastError = $"no GameObject prefab in '{bundleName}'";
                    return false;
                }
                GameObject instance = Instantiate(prefab);
                instance.name = Path.GetFileName(bundleName);
                if (RemapShaders)
                {
                    PjskMaterialRemap.Apply(instance);
                }
                _dancers.Add(instance);
                LastError = null;
                return true;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                return false;
            }
        }

        public int LoadAnimationBundle(string bundleName)
        {
            _availableClips.Clear();
            _selectedClipIndex = -1;
            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                AnimationClip[] clips = bundle.LoadAllAssets<AnimationClip>()
                    .OrderByDescending(c => c.name.StartsWith("motion_", StringComparison.Ordinal) ? 1 : 0)
                    .ThenByDescending(c => c.length)
                    .ToArray();
                _availableClips.AddRange(clips);
                if (_availableClips.Count > 0)
                {
                    SelectClip(0);
                }
                LastError = null;
                return _availableClips.Count;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                return 0;
            }
        }

        public void SelectClip(int index)
        {
            if (index < 0 || index >= _availableClips.Count)
            {
                return;
            }
            DestroyGraphs();
            _selectedClipIndex = index;
            _motion = _availableClips[index];
            _standaloneMode = true;
            StandaloneTime = 0f;
            foreach (GameObject dancer in _dancers)
            {
                if (dancer != null && _motion != null)
                {
                    Play(dancer, _motion);
                }
            }
            StandalonePlaying = true;
        }

        public void SeekStandalone(float time)
        {
            float dur = Mathf.Max(0.001f, MotionDuration);
            StandaloneTime = Mathf.Clamp(time, 0f, dur);
            Sample(StandaloneTime);
        }

        private void Update()
        {
            if (!_standaloneMode || !StandalonePlaying || _motion == null || _graphs.Count == 0)
            {
                return;
            }
            StandaloneTime += Time.deltaTime * Mathf.Max(0f, PlaybackSpeed);
            float dur = Mathf.Max(0.01f, _motion.length);
            if (StandaloneTime >= dur)
            {
                if (StandaloneLoop)
                {
                    StandaloneTime = Mathf.Repeat(StandaloneTime, dur);
                }
                else
                {
                    StandaloneTime = dur;
                    StandalonePlaying = false;
                }
            }
            Sample(StandaloneTime);
        }

        private void DestroyGraphs()
        {
            foreach (PlayableGraph graph in _graphs)
            {
                if (graph.IsValid())
                {
                    graph.Destroy();
                }
            }
            _graphs.Clear();
            _playables.Clear();
        }

        public void Clear()
        {
            DestroyGraphs();
            _availableClips.Clear();
            _selectedClipIndex = -1;
            StandalonePlaying = false;
            StandaloneTime = 0f;

            foreach (GameObject dancer in _dancers)
            {
                if (dancer != null)
                {
                    Destroy(dancer);
                }
            }
            _dancers.Clear();

            foreach (GameObject attachment in _attachments)
            {
                if (attachment != null)
                {
                    Destroy(attachment);
                }
            }
            _attachments.Clear();
            _motion = null;
        }

        private void OnDestroy()
        {
            Clear();
        }
    }
}
