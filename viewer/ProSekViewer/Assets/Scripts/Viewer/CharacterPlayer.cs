using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using ProSek.Core;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Loads dancers, costumes, head accessories, and instruments for a Live PV
    /// (reading authoritative <see cref="Sekai.Core.MusicVideoData"/> and
    /// <c>live_pv/timeline/{id}/character</c> <see cref="TimelineAsset"/> tracks),
    /// and drives multi-layer body motion, facial blendshapes, mesh visibility,
    /// <see cref="Sekai.Core.Live.CharacterOverrideClip"/> sub-stage placement,
    /// and per-character lighting via <see cref="MaterialPropertyBlock"/>.
    /// </summary>
    public class CharacterPlayer : MonoBehaviour, IPvTimeSink
    {
        private sealed class TimedAnimClip
        {
            public double Start;
            public double End;
            public double ClipIn;
            public double TimeScale;
            public AnimationClip Clip;
            public AnimationClipPlayable Playable;
        }

        private sealed class TrackLayer
        {
            public readonly List<TimedAnimClip> Clips = new List<TimedAnimClip>();
            public AnimationMixerPlayable ClipMixer;
            public int LayerIndex;
        }

        private sealed class OverrideWindow
        {
            public double Start;
            public double End;
            public int CharacterIndex;
            public int CharacterUnitId;
            public Vector3 Position;
            public bool Hide;
        }

        public enum ActorPartKind
        {
            Other = 0,
            Face = 1,
            Eye = 2,
            Eyebrow = 3,
            Eyelash = 4,
            EyeHighlight = 5,
            Hair = 6,
            Body = 7,
            Accessory = 8,
        }

        public struct ActorLightingData
        {
            public Color Ambient;          // rgb = ambientColor (0.5 neutral), a = intensity
            public Color SpecularColor;    // rgb * a
            public Color OutlineColor;     // rgb = outlineColor, a = outlineBlending
            public bool HasPartsClip;
            public Color PartsAmbient;     // rgb = color, a = blendMode (0 or 1)
            public int PartsMask;          // bitmask of (1 << (int)ActorPartKind)
            public bool HasRim;
            public Vector3 RimDir;
            public Color RimColor;
            public Color ShadowRimColor;
            public Vector4 RimFactor;      // (range, emission, edgeSmoothness, lightInfluence)
            public float RimShadowSharpness;
            public Vector3 DirLightForward;
            public float DirLightYawDeg;
            public bool UseFaceShadowLimiter;
            public float FaceShadowLimitRange;
        }

        private sealed class ActorState
        {
            public bool IsInsert;
            public int SlotIndex;
            public int CharacterInfoIndex = -1;
            public int CharacterId;
            public float HeightMeters = 1.58f;
            public float HeelOffset;
            public float DefaultHeelOffset;
            public GameObject Root;
            public Animator Animator;
            public Transform HeadTransform;
            public PlayableGraph Graph;
            public AnimationLayerMixerPlayable LayerMixer;
            public readonly List<TrackLayer> Layers = new List<TrackLayer>();
            public readonly List<OverrideWindow> Overrides = new List<OverrideWindow>();
            public readonly List<(double start, double end)> WaterEyeWindows = new List<(double start, double end)>();
            public float CurrentWaterEyeWeight;
            public Renderer[] Renderers = Array.Empty<Renderer>();
            public ActorPartKind[] RendererParts = Array.Empty<ActorPartKind>();
            public MaterialPropertyBlock PropBlock;
        }

        private static readonly int ActorAmbientPropId = Shader.PropertyToID("_ActorAmbient");
        private static readonly int ActorSpecularPropId = Shader.PropertyToID("_ActorSpecularColor");
        private static readonly int ActorOutlinePropId = Shader.PropertyToID("_ActorOutlineColor");
        private static readonly int PartsAmbientPropId = Shader.PropertyToID("_PartsAmbientColor");
        private static readonly int InstanceRimPropId = Shader.PropertyToID("_InstanceRimColor");
        private static readonly int ActorRimDirPropId = Shader.PropertyToID("_ActorRimDir");
        private static readonly int ActorRimColorPropId = Shader.PropertyToID("_ActorRimColor");
        private static readonly int ActorShadowRimColorPropId = Shader.PropertyToID("_ActorShadowRimColor");
        private static readonly int ActorRimFactorPropId = Shader.PropertyToID("_ActorRimFactor");
        private static readonly int ActorRimSharpnessPropId = Shader.PropertyToID("_ActorRimShadowSharpness");
        private static readonly int HeadDotDirLightPropId = Shader.PropertyToID("_HeadDotDirectionalLightValues");
        private static readonly int HeadPositionPropId = Shader.PropertyToID("_HeadPosition");
        private static readonly int WaterEyeWeightPropId = Shader.PropertyToID("_WaterEyeWeight");

        private PjskBundleLoader _loader;
        private PjskMaster _master;
        private readonly PjskCharacterShadowRig _shadowRig = new PjskCharacterShadowRig();
        private readonly List<GameObject> _dancers = new List<GameObject>();
        private readonly List<GameObject> _attachments = new List<GameObject>();
        private readonly List<PlayableGraph> _graphs = new List<PlayableGraph>();
        private readonly List<(AnimationClipPlayable motion, AnimationClipPlayable face)> _playables = new();
        private readonly List<ActorState> _actors = new List<ActorState>();
        private readonly Dictionary<(bool isInsert, int slot), ActorState> _actorByKey =
            new Dictionary<(bool isInsert, int slot), ActorState>();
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

        /// <summary>Offset between character timeline and camera timeline (0s; both share the MV Timeline clock).</summary>
        public float StartOffset { get; set; } = 0f;

        internal ModelCast Cast;
        readonly List<ImportedDancer> _imports = new List<ImportedDancer>();

        void BindCast(GameObject actor, int slot)
        {
            var choice = Cast?.Get(slot);
            if (choice == null) return;
            var imported = ImportedDancer.Attach(actor, Cast, choice);
            if (imported) _imports.Add(imported);
        }

        /// <summary>
        /// Uniform scale for each dancer. Project Sekai stages, props, camera paths,
        /// <c>characterPosition</c> offsets, and character rigs are all authored in the
        /// same 1:1 coordinate space (~1.0 unit = ~1.6 m).
        /// </summary>
        public float DancerScale { get; set; } = 1.0f;

        public void Initialize(PjskBundleLoader loader, PjskMaster master = null)
        {
            _loader = loader;
            if (master != null)
            {
                _master = master;
            }
        }

        public void SetMaster(PjskMaster master)
        {
            _master = master;
        }

        public int LoadDancers(int musicId, IReadOnlyList<int> characterIds)
        {
            return LoadDancers(musicId, characterIds, true);
        }

        public int LoadDancers(int musicId, IReadOnlyList<int> characterIds, bool withMotion)
        {
            Clear();
            if (!withMotion) Cast = null;
            if (Cast != null) Cast.Error = null;
            _standaloneMode = !withMotion;

            if (!withMotion)
            {
                if (characterIds == null || characterIds.Count == 0)
                {
                    return 0;
                }
                int loadedStandalone = 0;
                for (int i = 0; i < characterIds.Count; i++)
                {
                    GameObject dancer = LoadDancerModel(characterIds[i], default, false, i, characterIds.Count, false);
                    if (dancer != null)
                    {
                        loadedStandalone++;
                    }
                }
                return loadedStandalone;
            }

            Sekai.Core.MusicVideoData mvData = LoadMvData(musicId);
            TimelineAsset timeline = LoadCharacterTimeline(musicId, out AnimationClip[] allClips);
            _motion = PickDefaultMotion(allClips);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            var args = Environment.GetCommandLineArgs();
            bool forceFallback = args.Contains("--preview") && args.Contains("--cast-fallback");
            if (forceFallback) timeline = null;
#endif

            if (timeline != null)
            {
                int timelineLoaded = BuildFromTimeline(musicId, characterIds, mvData, timeline);
                if (timelineLoaded > 0)
                {
                    Sample(0f);
                    return timelineLoaded;
                }
            }

            // Slot numbers refer to main performers, not insert characters.
            var main = mvData?.characterInfos?.Where(c => !c.isInsertCharacter).ToArray();
            bool hasMvChar = main != null && main.Length > 0;
            int count = hasMvChar ? main.Length : (characterIds?.Count ?? 0);
            string motionName = $"motion_{musicId:0000}";
            string faceName = $"face_{musicId:0000}";
            bool hasPerSlotMotion = allClips.Count(c => c.name.StartsWith(motionName + "_", StringComparison.Ordinal)) >= 2;
            int loaded = 0;
            for (int i = 0; i < count; i++)
            {
                var mvChar = hasMvChar ? main[i] : default;
                int id = hasMvChar ? mvChar.id : characterIds[i];
                var motion = PickSlotClip(allClips, motionName, i) ?? _motion;
                var face = PickSlotClip(allClips, faceName, i);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (forceFallback) Debug.Log($"[ProSek] fallback slot {i + 1}: motion={motion?.name} face={face?.name}");
#endif
                var dancer = LoadDancerModel(id, mvChar, hasMvChar, i, count, hasPerSlotMotion && motion != null);
                if (dancer == null) continue;
                BindCast(dancer, i);
                loaded++;
                if (motion != null) PlayClips(dancer, motion, face);
            }
            Sample(0f);
            return loaded;
        }

        private Sekai.Core.MusicVideoData LoadMvData(int musicId)
        {
            if (musicId <= 0 || _loader == null)
            {
                return null;
            }
            string bundleName = PjskPaths.MvData(musicId);
            if (!_loader.Store.Exists(bundleName))
            {
                return null;
            }
            try
            {
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                return bundle.LoadAllAssets<Sekai.Core.MusicVideoData>().FirstOrDefault();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ProSek] mv_data '{bundleName}' load warning: {e.Message}");
                return null;
            }
        }

        private TimelineAsset LoadCharacterTimeline(int musicId, out AnimationClip[] allClips)
        {
            allClips = Array.Empty<AnimationClip>();
            if (musicId <= 0 || _loader == null)
            {
                return null;
            }
            try
            {
                string bundleName = PjskPaths.Timeline(musicId, "character");
                if (!_loader.Store.Exists(bundleName))
                {
                    return null;
                }
                AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                allClips = bundle.LoadAllAssets<AnimationClip>();
                return LivePvPlayer.LoadMainTimeline(bundle);
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Debug.LogWarning($"[ProSek] character timeline unavailable: {e.Message}");
                return null;
            }
        }

        private static bool TryParseActorTrackName(string trackName, out bool isInsert, out int slotIndex)
        {
            isInsert = false;
            slotIndex = -1;
            if (string.IsNullOrEmpty(trackName) || !trackName.StartsWith("Character", StringComparison.Ordinal))
            {
                return false;
            }
            int pos = "Character".Length;
            int numStart = pos;
            while (pos < trackName.Length && char.IsDigit(trackName[pos]))
            {
                pos++;
            }
            if (pos == numStart || !int.TryParse(trackName.Substring(numStart, pos - numStart), out slotIndex))
            {
                return false;
            }
            string rest = trackName.Substring(pos).Trim();
            if (string.Equals(rest, "_insert", StringComparison.OrdinalIgnoreCase) ||
                rest.IndexOf("Insert", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isInsert = true;
                return true;
            }
            if (rest.Length == 0 || string.Equals(rest, "Override", StringComparison.OrdinalIgnoreCase) ||
                rest.Equals("_Female", StringComparison.OrdinalIgnoreCase) || rest.Equals("_Male", StringComparison.OrdinalIgnoreCase))
            {
                isInsert = false;
                return true;
            }
            return false;
        }

        private int BuildFromTimeline(
            int musicId,
            IReadOnlyList<int> fallbackCharacterIds,
            Sekai.Core.MusicVideoData mvData,
            TimelineAsset timeline)
        {
            var animTracksByActor = new Dictionary<(bool isInsert, int slot), List<AnimationTrack>>();
            var overridesByActor = new Dictionary<(bool isInsert, int slot), List<OverrideWindow>>();
            var waterEyesByActor = new Dictionary<(bool isInsert, int slot), List<(double start, double end)>>();
            var shadowsByActor = new Dictionary<(bool isInsert, int slot), (bool adjustAlpha, List<PjskCharacterShadowRig.ShadowClipData> clips)>();
            var orderedKeys = new List<(bool isInsert, int slot)>();
            int fallbackWaterEyeSlot = 0;
            int fallbackShadowSlot = 0;

            bool ResolveActorTrackKey(TrackAsset tr, ref int fallbackSlot, out (bool isInsert, int slot) resolvedKey)
            {
                if (TryParseActorTrackName(tr.name, out bool ins, out int sl))
                {
                    resolvedKey = (ins, sl);
                    return true;
                }
                if (tr.parent != null && TryParseActorTrackName(tr.parent.name, out ins, out sl))
                {
                    resolvedKey = (ins, sl);
                    return true;
                }
                resolvedKey = (false, fallbackSlot++);
                return true;
            }

            void EnsureKey((bool isInsert, int slot) key)
            {
                if (!orderedKeys.Contains(key))
                {
                    orderedKeys.Add(key);
                }
            }

            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track == null || track.mutedInHierarchy)
                {
                    continue;
                }

                if (track is Sekai.Core.Live.CharacterOverrideTrack cot)
                {
                    bool isIns = cot._isInsertCharacter;
                    int slot = cot._characterIndex;
                    if (slot < 0 && TryParseActorTrackName(cot.name, out bool parsedIns, out int parsedSlot))
                    {
                        isIns = parsedIns;
                        slot = parsedSlot;
                    }
                    if (slot < 0) continue;

                    var key = (isIns, slot);
                    EnsureKey(key);
                    if (!overridesByActor.TryGetValue(key, out List<OverrideWindow> list))
                    {
                        list = new List<OverrideWindow>();
                        overridesByActor[key] = list;
                    }
                    foreach (TimelineClip tc in cot.GetClips())
                    {
                        if (tc.asset is Sekai.Core.Live.CharacterOverrideClip coc)
                        {
                            list.Add(new OverrideWindow
                            {
                                Start = tc.start,
                                End = tc.end,
                                CharacterIndex = coc.characterIndex,
                                CharacterUnitId = coc.characterUnitId,
                                Position = coc.characterPosition,
                                Hide = coc.hideCharacter,
                            });
                        }
                    }
                }
                else if (track is AnimationTrack at)
                {
                    if (!TryParseActorTrackName(at.name, out bool isIns, out int slot))
                    {
                        continue;
                    }
                    bool hasClips = at.GetClips().Any(c => c.animationClip != null) || at.infiniteClip != null;
                    if (!hasClips)
                    {
                        continue;
                    }
                    var key = (isIns, slot);
                    EnsureKey(key);
                    if (!animTracksByActor.TryGetValue(key, out List<AnimationTrack> list))
                    {
                        list = new List<AnimationTrack>();
                        animTracksByActor[key] = list;
                    }
                    list.Add(at);
                }
                else if (track is Sekai.Core.Live.WaterEyeTrack wet)
                {
                    ResolveActorTrackKey(wet, ref fallbackWaterEyeSlot, out var key);
                    if (!waterEyesByActor.TryGetValue(key, out List<(double start, double end)> list))
                    {
                        list = new List<(double start, double end)>();
                        waterEyesByActor[key] = list;
                    }
                    foreach (TimelineClip tc in wet.GetClips())
                    {
                        if (tc.asset is Sekai.Core.Live.WaterEyeClip)
                        {
                            list.Add((tc.start, tc.end));
                        }
                    }
                }
                else if (track is Sekai.LivePerformance.CharacterShadowTrack cst)
                {
                    ResolveActorTrackKey(cst, ref fallbackShadowSlot, out var key);
                    if (!shadowsByActor.TryGetValue(key, out var shadowSpec))
                    {
                        shadowSpec = (cst.isAdjustShadowAlpha, new List<PjskCharacterShadowRig.ShadowClipData>());
                    }
                    foreach (TimelineClip tc in cst.GetClips())
                    {
                        if (tc.asset is Sekai.LivePerformance.CharacterShadowClip csc && csc.template?.data != null)
                        {
                            var d = csc.template.data;
                            Texture customTex = null;
                            if (d.material != null)
                            {
                                try
                                {
                                    if (d.material.HasProperty("_MainTex")) customTex = d.material.GetTexture("_MainTex");
                                }
                                catch (Exception)
                                {
                                }
                            }
                            shadowSpec.clips.Add(new PjskCharacterShadowRig.ShadowClipData
                            {
                                Start = tc.start,
                                End = tc.end,
                                Width = d.width,
                                Height = d.height,
                                Color = d.color,
                                CustomTexture = customTex,
                                IsAdjustShadow = d.isAdjustShadow,
                            });
                        }
                    }
                    shadowsByActor[key] = shadowSpec;
                }
            }

            if (orderedKeys.Count == 0)
            {
                return 0;
            }

            orderedKeys.Sort((a, b) =>
            {
                int cmp = a.isInsert.CompareTo(b.isInsert);
                return cmp != 0 ? cmp : a.slot.CompareTo(b.slot);
            });

            Sekai.Core.CharacterInfo[] mvChars = mvData != null && mvData.characterInfos != null
                ? mvData.characterInfos
                : Array.Empty<Sekai.Core.CharacterInfo>();

            // Build lookup of non-insert and insert indices in mvData.characterInfos
            var mainInfoIndices = new List<int>();
            var insertInfoIndices = new List<int>();
            for (int i = 0; i < mvChars.Length; i++)
            {
                if (mvChars[i].isInsertCharacter) insertInfoIndices.Add(i);
                else mainInfoIndices.Add(i);
            }

            // Map character IDs (both raw and base character IDs) to main cast slots so insert
            // characters (e.g. song 0630) follow the user's custom cast replacement for that character.
            var mainSlotByCharId = new Dictionary<int, int>();
            void MapCharSlot(int cid, int slotIdx)
            {
                if (cid <= 0) return;
                if (!mainSlotByCharId.ContainsKey(cid)) mainSlotByCharId[cid] = slotIdx;
                int baseId = _master != null ? _master.ResolveBaseCharacterId(cid) : cid;
                if (baseId > 0 && !mainSlotByCharId.ContainsKey(baseId)) mainSlotByCharId[baseId] = slotIdx;
            }
            if (fallbackCharacterIds != null)
            {
                for (int fi = 0; fi < fallbackCharacterIds.Count; fi++)
                    MapCharSlot(fallbackCharacterIds[fi], fi);
            }
            for (int mi = 0; mi < mainInfoIndices.Count; mi++)
                MapCharSlot(mvChars[mainInfoIndices[mi]].id, mi);

            int loaded = 0;
            foreach (var key in orderedKeys)
            {
                overridesByActor.TryGetValue(key, out List<OverrideWindow> ovList);
                animTracksByActor.TryGetValue(key, out List<AnimationTrack> atList);
                if ((atList == null || atList.Count == 0) && (ovList == null || ovList.Count == 0))
                {
                    continue;
                }

                int charInfoIdx = -1;
                int charId = 0;
                if (ovList != null && ovList.Count > 0)
                {
                    OverrideWindow firstOv = ovList[0];
                    if (firstOv.CharacterIndex >= 0 && firstOv.CharacterIndex < mvChars.Length)
                    {
                        charInfoIdx = firstOv.CharacterIndex;
                    }
                    if (firstOv.CharacterUnitId > 0)
                    {
                        charId = firstOv.CharacterUnitId;
                    }
                }

                if (charInfoIdx < 0)
                {
                    if (!key.isInsert && key.slot < mainInfoIndices.Count)
                    {
                        charInfoIdx = mainInfoIndices[key.slot];
                    }
                    else if (key.isInsert && key.slot < insertInfoIndices.Count)
                    {
                        charInfoIdx = insertInfoIndices[key.slot];
                    }
                }

                bool hasMvChar = charInfoIdx >= 0 && charInfoIdx < mvChars.Length;
                Sekai.Core.CharacterInfo mvChar = hasMvChar ? mvChars[charInfoIdx] : default;
                if (charId <= 0 && hasMvChar)
                {
                    charId = mvChar.id;
                }
                if (charId <= 0 && !key.isInsert && fallbackCharacterIds != null && key.slot < fallbackCharacterIds.Count)
                {
                    charId = fallbackCharacterIds[key.slot];
                }
                if (charId <= 0 && fallbackCharacterIds != null && fallbackCharacterIds.Count > 0)
                {
                    charId = fallbackCharacterIds[key.slot % fallbackCharacterIds.Count];
                }
                if (charId <= 0)
                {
                    continue;
                }

                // Some songs have parallel motion and face layers for different native rig sizes.
                // Keep shared layers and the one matching the driver, never blend both variants.
                if (atList != null && atList.Any(t => t.name.EndsWith("_Female", StringComparison.OrdinalIgnoreCase)) &&
                    atList.Any(t => t.name.EndsWith("_Male", StringComparison.OrdinalIgnoreCase)))
                {
                    string figure = _master?.Character(_master.ResolveBaseCharacterId(charId))?.figure;
                    string other = figure is "mens" or "boys" ? "_Female" : "_Male";
                    atList.RemoveAll(t => t.name.EndsWith(other, StringComparison.OrdinalIgnoreCase));
                }

                GameObject dancer = LoadDancerModel(
                    charId,
                    mvChar,
                    hasMvChar,
                    key.slot,
                    Mathf.Max(1, orderedKeys.Count),
                    true,
                    key.isInsert ? $"Dancer_{charId}_ins{key.slot}" : $"Dancer_{charId}_{key.slot}",
                    out float actorHeight,
                    out float actorHeelOffset);
                if (!dancer && !key.isInsert && Cast?.Get(key.slot) != null && fallbackCharacterIds != null)
                {
                    // A missing costume should not silence an assigned slot. Reuse only the skeleton,
                    // never the other actor or its graph, placement or clock.
                    foreach (int id in fallbackCharacterIds)
                    {
                        dancer = LoadDancerModel(id, default, false, key.slot, orderedKeys.Count, true,
                            $"Dancer_{charId}_{key.slot}", out actorHeight, out actorHeelOffset);
                        if (dancer) break;
                    }
                    if (!dancer) Cast.Error = $"No cached driver for slot {key.slot + 1}";
                }
                if (dancer == null)
                {
                    continue;
                }

                if (!key.isInsert)
                {
                    MapCharSlot(charId, key.slot);
                    BindCast(dancer, key.slot);
                }
                else if (Cast != null)
                {
                    int baseCid = _master != null ? _master.ResolveBaseCharacterId(charId) : charId;
                    if ((mainSlotByCharId.TryGetValue(charId, out int insertMappedSlot) ||
                         mainSlotByCharId.TryGetValue(baseCid, out insertMappedSlot)) &&
                        Cast.Get(insertMappedSlot) != null)
                    {
                        BindCast(dancer, insertMappedSlot);
                    }
                }
                Renderer[] actorRenderers = dancer.GetComponentsInChildren<Renderer>(true);
                var actorParts = new ActorPartKind[actorRenderers.Length];
                for (int ri = 0; ri < actorRenderers.Length; ri++)
                {
                    actorParts[ri] = ClassifyRendererPart(actorRenderers[ri]);
                }

                var actor = new ActorState
                {
                    IsInsert = key.isInsert,
                    SlotIndex = key.slot,
                    CharacterInfoIndex = charInfoIdx,
                    CharacterId = charId,
                    HeightMeters = actorHeight,
                    HeelOffset = actorHeelOffset,
                    DefaultHeelOffset = (hasMvChar && mvChar.isHeelOffset) ? mvChar.defaultHeelOffset : 0f,
                    Root = dancer,
                    Animator = dancer.GetComponent<Animator>() ?? dancer.GetComponentInChildren<Animator>(),
                    HeadTransform = FindHeadTransform(dancer.transform),
                    Renderers = actorRenderers,
                    RendererParts = actorParts,
                    PropBlock = new MaterialPropertyBlock(),
                };
                if (ovList != null)
                {
                    actor.Overrides.AddRange(ovList);
                }
                if (waterEyesByActor.TryGetValue(key, out var weList))
                {
                    actor.WaterEyeWindows.AddRange(weList);
                }
                if (shadowsByActor.TryGetValue(key, out var shSpec) && shSpec.clips.Count > 0)
                {
                    _shadowRig.RegisterActor(actor.Root, actor.Animator, shSpec.clips, shSpec.adjustAlpha);
                }

                if (actor.Animator != null && atList != null && atList.Count > 0)
                {
                    BuildActorPlayableGraph(actor, atList);
                }

                _actors.Add(actor);
                _actorByKey[key] = actor;
                loaded++;
            }

            if (loaded > 0 && Cast != null)
                foreach (int slot in Cast.Slots)
                    if (!_actorByKey.ContainsKey((false, slot)))
                    {
                        Cast.Error = $"No playable character track for slot {slot + 1}";
                        Debug.LogWarning("[ProSek] " + Cast.Error);
                    }
            Debug.Log($"[ProSek] character timeline {musicId:0000}: built {loaded} actor(s) ({_actors.Count(a => a.IsInsert)} insert)");
            return loaded;
        }

        private void BuildActorPlayableGraph(ActorState actor, List<AnimationTrack> tracks)
        {
            // Order tracks so primary body motion (`motion_XXXX_YY`) runs on base layer 0,
            // followed by `face_*`, `MeshEnable_*`, and `motion_add_*` layers.
            var sortedTracks = tracks
                .OrderBy(t =>
                {
                    AnimationClip first = t.GetClips().Select(c => c.animationClip).FirstOrDefault(c => c != null) ?? t.infiniteClip;
                    string nm = first != null ? first.name : string.Empty;
                    if (nm.StartsWith("motion_", StringComparison.Ordinal) && !nm.StartsWith("motion_add_", StringComparison.Ordinal)) return 0;
                    if (nm.StartsWith("face_", StringComparison.Ordinal)) return 1;
                    if (nm.StartsWith("MeshEnable_", StringComparison.Ordinal)) return 2;
                    return 3;
                })
                .ToList();

            actor.Animator.applyRootMotion = false;
            actor.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            PlayableGraph graph = PlayableGraph.Create($"ProSekActor_{actor.Root.name}");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);

            var validTrackSpecs = new List<List<TimedAnimClip>>();
            foreach (AnimationTrack at in sortedTracks)
            {
                var clips = new List<TimedAnimClip>();
                foreach (TimelineClip tc in at.GetClips())
                {
                    if (tc.animationClip == null) continue;
                    clips.Add(new TimedAnimClip
                    {
                        Start = tc.start,
                        End = tc.end,
                        ClipIn = tc.clipIn,
                        TimeScale = tc.timeScale > 1e-4 ? tc.timeScale : 1.0,
                        Clip = tc.animationClip,
                    });
                }
                if (clips.Count == 0 && at.infiniteClip != null)
                {
                    clips.Add(new TimedAnimClip
                    {
                        Start = 0.0,
                        End = Math.Max(300.0, at.infiniteClip.length),
                        ClipIn = 0.0,
                        TimeScale = 1.0,
                        Clip = at.infiniteClip,
                    });
                }
                if (clips.Count > 0)
                {
                    validTrackSpecs.Add(clips);
                }
            }

            if (validTrackSpecs.Count == 0)
            {
                graph.Destroy();
                return;
            }

            AnimationLayerMixerPlayable layerMixer = AnimationLayerMixerPlayable.Create(graph, validTrackSpecs.Count);
            for (int li = 0; li < validTrackSpecs.Count; li++)
            {
                List<TimedAnimClip> clipList = validTrackSpecs[li];
                var layer = new TrackLayer { LayerIndex = li };
                AnimationMixerPlayable clipMixer = AnimationMixerPlayable.Create(graph, clipList.Count);
                layer.ClipMixer = clipMixer;

                for (int ci = 0; ci < clipList.Count; ci++)
                {
                    TimedAnimClip tac = clipList[ci];
                    AnimationClipPlayable cp = AnimationClipPlayable.Create(graph, tac.Clip);
                    cp.SetApplyFootIK(false);
                    cp.SetApplyPlayableIK(false);
                    tac.Playable = cp;
                    graph.Connect(cp, 0, clipMixer, ci);
                    clipMixer.SetInputWeight(ci, ci == 0 ? 1f : 0f);
                    layer.Clips.Add(tac);
                }

                graph.Connect(clipMixer, 0, layerMixer, li);
                layerMixer.SetInputWeight(li, 1f);
                actor.Layers.Add(layer);
            }

            AnimationPlayableOutput output = AnimationPlayableOutput.Create(graph, "actor", actor.Animator);
            output.SetSourcePlayable(layerMixer);
            graph.Play();

            actor.Graph = graph;
            actor.LayerMixer = layerMixer;
            _graphs.Add(graph);
        }

        private static AnimationClip PickDefaultMotion(AnimationClip[] clips)
        {
            if (clips == null || clips.Length == 0) return null;
            return clips.FirstOrDefault(c =>
                       c.name.StartsWith("motion_", StringComparison.Ordinal) &&
                       !c.name.StartsWith("motion_add_", StringComparison.Ordinal))
                   ?? clips.OrderByDescending(c => c.length).FirstOrDefault();
        }

        private static AnimationClip PickSlotClip(AnimationClip[] clips, string sharedName, int slot)
        {
            string exact = $"{sharedName}_{slot + 1:00}";
            return clips.FirstOrDefault(c => c.name == exact)
                ?? clips.FirstOrDefault(c => c.name.StartsWith(exact + "_", StringComparison.Ordinal))
                ?? clips.FirstOrDefault(c => c.name == sharedName);
        }

        private GameObject LoadDancerModel(
            int characterId,
            Sekai.Core.CharacterInfo mvChar,
            bool hasMvChar,
            int slot,
            int count,
            bool useRealFormation = false,
            string customName = null)
        {
            return LoadDancerModel(
                characterId,
                mvChar,
                hasMvChar,
                slot,
                count,
                useRealFormation,
                customName,
                out _,
                out _);
        }

        private GameObject LoadDancerModel(
            int characterId,
            Sekai.Core.CharacterInfo mvChar,
            bool hasMvChar,
            int slot,
            int count,
            bool useRealFormation,
            string customName,
            out float outHeightMeters,
            out float outHeelOffset)
        {
            outHeightMeters = 1.58f;
            outHeelOffset = 0f;
            int prefabType = hasMvChar ? mvChar.prefabType : 0;
            foreach (var cand in BodyBundleCandidates(characterId, hasMvChar ? mvChar.body : null))
            {
                string bundleName = cand.bundleName;
                if (!_loader.Store.Exists(bundleName))
                {
                    continue;
                }
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                    GameObject prefab = PickBodyPrefab(bundle, prefabType);
                    if (prefab == null)
                    {
                        continue;
                    }

                    GameObject dancer = Instantiate(prefab);
                    dancer.name = !string.IsNullOrEmpty(customName) ? customName : $"Dancer_{characterId}_{slot}";
                    if (RemapShaders)
                    {
                        PjskMaterialRemap.Apply(dancer, true);
                    }

                    AttachFace(dancer, characterId, cand.resolvedCharId, cand.costumeName, hasMvChar ? mvChar.face : null);

                    if (hasMvChar && !string.IsNullOrEmpty(mvChar.headOptional))
                    {
                        AttachHeadOptional(dancer, mvChar.headOptional);
                    }
                    if (hasMvChar && mvChar.musicItemInfos != null && mvChar.musicItemInfos.Length > 0)
                    {
                        AttachMusicItems(dancer, mvChar.musicItemInfos);
                    }

                    // Body prefabs in characterv2 ship normalized to ~1.00m with a dedicated
                    // `Position/PositionOffset` child transform before `Hip`. Scaling `PositionOffset`
                    // to the character's canonical height (e.g. Kanade 1.54m, Mafuyu 1.62m, MEIKO 1.67m)
                    // matches `CameraAdjustment` and keeps `Position` formation curves in 1:1 world meters.
                    int baseCid = _master != null ? _master.ResolveBaseCharacterId(characterId) : characterId;
                    var chInfo = _master?.Characters?.FirstOrDefault(c => c.id == baseCid);
                    float heightScale = (chInfo != null && chInfo.height > 50f) ? (chInfo.height * 0.01f) : 1.58f;
                    outHeightMeters = heightScale;
                    Transform posOffset = FindDeep(dancer.transform, "PositionOffset");
                    Transform offsetValue = FindDeep(dancer.transform, "OffsetValue");
                    float heelY = 0f;
                    if (!hasMvChar || mvChar.isHeelOffset)
                    {
                        if (offsetValue != null)
                        {
                            heelY = offsetValue.localPosition.y;
                        }
                        else if (hasMvChar)
                        {
                            heelY = mvChar.defaultHeelOffset;
                        }
                    }
                    outHeelOffset = heelY;
                    if (posOffset != null)
                    {
                        posOffset.localScale = Vector3.one * heightScale;
                        posOffset.localPosition = new Vector3(0f, heelY * heightScale, 0f);
                    }

                    LogSkinDiagnostics(dancer, characterId);

                    if (useRealFormation)
                    {
                        dancer.transform.position = Vector3.zero;
                    }
                    else
                    {
                        float spacing = 1.25f;
                        float offset = (slot - (count - 1) * 0.5f) * spacing;
                        dancer.transform.position = new Vector3(offset, 0f, 0f);
                    }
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

            Debug.LogWarning($"[ProSek] no body bundle on disk for character {characterId} (mvBody='{mvChar.body}')");
            return null;
        }

        private List<int> CandidateCharacterIds(int characterId)
        {
            var ids = new List<int> { characterId };
            if (_master != null)
            {
                int baseId = _master.ResolveBaseCharacterId(characterId);
                if (baseId > 0 && baseId != characterId)
                {
                    ids.Add(baseId);
                }
            }
            return ids;
        }

        private IEnumerable<(string bundleName, int resolvedCharId, string costumeName)> BodyBundleCandidates(
            int characterId,
            string explicitBodySpec)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // 1. Authoritative body spec from mv_data (e.g. "17/9001" or "25/0006")
            if (!string.IsNullOrEmpty(explicitBodySpec))
            {
                string trimmed = explicitBodySpec.Trim('/');
                string[] parts = trimmed.Split('/');
                int specCharId = characterId;
                string specCostume = string.Empty;
                if (parts.Length >= 2)
                {
                    if (int.TryParse(parts[0], out int parsedCid)) specCharId = parsedCid;
                    specCostume = parts[1];
                }
                if (parts.Length == 3)
                {
                    string exact = $"live_pv/model/characterv2/body/{trimmed}";
                    if (seen.Add(exact)) yield return (exact, specCharId, specCostume);
                }
                else
                {
                    foreach (string variant in PjskGeneratedConfig.BodyVariants)
                    {
                        string b = $"live_pv/model/characterv2/body/{trimmed}/{variant}";
                        if (seen.Add(b)) yield return (b, specCharId, specCostume);
                    }
                    string prefix = $"live_pv/model/characterv2/body/{trimmed}/";
                    foreach (string discovered in _loader.FindCachedBundlesWithPrefix(prefix))
                    {
                        if (seen.Add(discovered)) yield return (discovered, specCharId, specCostume);
                    }
                }
            }

            // 2. Standard default costumes + dynamic cache fallback
            foreach (int cid in CandidateCharacterIds(characterId))
            {
                foreach (int costumeId in PjskGeneratedConfig.DefaultCostumeIds)
                {
                    string costumeStr = $"{costumeId:0000}";
                    foreach (string variant in PjskGeneratedConfig.BodyVariants)
                    {
                        string b = PjskPaths.CharacterBodyV2(cid, costumeId, variant);
                        if (seen.Add(b))
                        {
                            yield return (b, cid, costumeStr);
                        }
                    }
                }
                string prefix = $"live_pv/model/characterv2/body/{cid:00}/";
                foreach (string discovered in _loader.FindCachedBundlesWithPrefix(prefix))
                {
                    if (!seen.Add(discovered))
                    {
                        continue;
                    }
                    string rest = discovered.Substring(prefix.Length);
                    int slash = rest.IndexOf('/');
                    string costumeStr = slash > 0 ? rest.Substring(0, slash) : string.Empty;
                    yield return (discovered, cid, costumeStr);
                }
            }
        }

        private IEnumerable<string> FaceBundleCandidates(
            int characterId,
            int matchedCharId,
            string matchedCostume,
            string explicitFaceSpec)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(explicitFaceSpec))
            {
                string trimmed = explicitFaceSpec.Trim('/');
                string exact = trimmed.StartsWith("live_pv/", StringComparison.Ordinal)
                    ? trimmed
                    : $"live_pv/model/characterv2/face/{trimmed}";
                if (seen.Add(exact)) yield return exact;
            }

            var charIds = new List<int> { matchedCharId };
            foreach (int cid in CandidateCharacterIds(characterId))
            {
                if (!charIds.Contains(cid))
                {
                    charIds.Add(cid);
                }
            }

            foreach (int cid in charIds)
            {
                if (!string.IsNullOrEmpty(matchedCostume))
                {
                    string exact = PjskPaths.CharacterFaceV2(cid, matchedCostume);
                    if (seen.Add(exact)) yield return exact;
                }
                foreach (int costumeId in PjskGeneratedConfig.DefaultCostumeIds)
                {
                    string b = PjskPaths.CharacterFaceV2(cid, $"{costumeId:0000}");
                    if (seen.Add(b)) yield return b;
                }
                string prefix = $"live_pv/model/characterv2/face/{cid:00}/";
                foreach (string discovered in _loader.FindCachedBundlesWithPrefix(prefix))
                {
                    if (seen.Add(discovered)) yield return discovered;
                }
            }
            if (seen.Add(PjskPaths.CharacterFaceCommon))
            {
                yield return PjskPaths.CharacterFaceCommon;
            }
        }

        private static Dictionary<string, Transform> CollectBoneMap(GameObject root)
        {
            var map = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (!map.ContainsKey(t.name))
                {
                    map[t.name] = t;
                }
            }
            return map;
        }

        private void AttachFace(
            GameObject dancer,
            int characterId,
            int matchedCharId,
            string matchedCostume,
            string explicitFaceSpec)
        {
            foreach (string bundleName in FaceBundleCandidates(characterId, matchedCharId, matchedCostume, explicitFaceSpec))
            {
                if (!_loader.Store.Exists(bundleName))
                {
                    continue;
                }
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                    GameObject prefab = PickBodyPrefab(bundle, 0);
                    if (prefab == null)
                    {
                        continue;
                    }

                    Dictionary<string, Transform> bodyBones = CollectBoneMap(dancer);

                    GameObject face = Instantiate(prefab);
                    face.name = "FaceRig";
                    face.transform.SetParent(dancer.transform, false);
                    face.transform.localPosition = Vector3.zero;
                    face.transform.localRotation = Quaternion.identity;
                    face.transform.localScale = Vector3.one;

                    Transform bodyHead = FindDeep(dancer.transform, PjskGeneratedConfig.HeadBoneName);
                    Transform faceHead = FindDeep(face.transform, PjskGeneratedConfig.HeadBoneName);

                    if (bodyHead != null && faceHead != null)
                    {
                        Vector3 delta = bodyHead.position - faceHead.position;
                        face.transform.position += delta;
                    }

                    ReparentExtraFaceBones(face.transform, bodyBones);
                    RebindConstraints(dancer, bodyBones);
                    RebindSkinnedMeshes(face, bodyBones, bodyHead ?? dancer.transform);

                    if (RemapShaders)
                    {
                        PjskMaterialRemap.Apply(face, true);
                    }

                    // Reparent the "Face" SkinnedMeshRenderer directly under dancer.transform
                    // so `face_*` blendshape curves (path CRC32("Face") == 2770785369) bind natively!
                    foreach (SkinnedMeshRenderer smr in face.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        if (string.Equals(smr.name, "Face", StringComparison.Ordinal))
                        {
                            smr.transform.SetParent(dancer.transform, true);
                            smr.name = "Face";
                            break;
                        }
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

        private void AttachHeadOptional(GameObject dancer, string headOptionalSpec)
        {
            if (string.IsNullOrEmpty(headOptionalSpec))
            {
                return;
            }
            string trimmed = headOptionalSpec.Trim('/');
            string[] candidates =
            {
                $"live_pv/model/characterv2/head_optional/{trimmed}",
                $"live_pv/model/character/head_optional/{trimmed}",
            };

            Transform bodyHead = FindDeep(dancer.transform, PjskGeneratedConfig.HeadBoneName);
            if (bodyHead == null)
            {
                return;
            }

            foreach (string bundleName in candidates)
            {
                if (!_loader.Store.Exists(bundleName))
                {
                    continue;
                }
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                    GameObject prefab = bundle.LoadAllAssets<GameObject>()
                        .FirstOrDefault(go => !go.name.StartsWith("mdl_", StringComparison.Ordinal))
                        ?? bundle.LoadAllAssets<GameObject>().FirstOrDefault();
                    if (prefab == null)
                    {
                        continue;
                    }

                    GameObject acc = Instantiate(prefab, bodyHead, false);
                    acc.name = "HeadOptional_" + Path.GetFileName(trimmed);
                    if (RemapShaders)
                    {
                        PjskMaterialRemap.Apply(acc, true);
                    }
                    _attachments.Add(acc);
                    return;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] head_optional '{bundleName}' failed: {e.Message}");
                }
            }
        }

        private void AttachMusicItems(GameObject dancer, Sekai.Core.MusicItemInfo[] items)
        {
            if (items == null || items.Length == 0)
            {
                return;
            }
            Dictionary<string, Transform> bodyBones = CollectBoneMap(dancer);
            for (int i = 0; i < items.Length; i++)
            {
                int itemId = items[i].id;
                if (itemId <= 0) continue;
                string bundleName = PjskPaths.MusicItem(itemId);
                if (!_loader.Store.Exists(bundleName))
                {
                    continue;
                }
                try
                {
                    AssetBundle bundle = _loader.LoadWithDependencies(bundleName);
                    GameObject[] all = bundle.LoadAllAssets<GameObject>();
                    GameObject prefab = all.FirstOrDefault(go => string.Equals(go.name, "item", StringComparison.OrdinalIgnoreCase))
                                        ?? all.FirstOrDefault(go => !go.name.StartsWith("mdl_", StringComparison.Ordinal))
                                        ?? all.FirstOrDefault();
                    if (prefab == null) continue;

                    GameObject itemGo = Instantiate(prefab, dancer.transform, false);
                    itemGo.name = $"MusicItem_{itemId:0000}";
                    ReparentExtraFaceBones(itemGo.transform, bodyBones);
                    RebindConstraints(dancer, bodyBones);
                    RebindSkinnedMeshes(itemGo, bodyBones, dancer.transform);
                    if (RemapShaders)
                    {
                        PjskMaterialRemap.Apply(itemGo, false);
                    }
                    _attachments.Add(itemGo);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] music_item '{bundleName}' failed: {e.Message}");
                }
            }
        }

        private static void RebindSkinnedMeshes(
            GameObject container,
            Dictionary<string, Transform> bodyBones,
            Transform fallbackBone)
        {
            foreach (SkinnedMeshRenderer smr in container.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.rootBone != null && bodyBones.TryGetValue(smr.rootBone.name, out Transform root))
                {
                    smr.rootBone = root;
                }
                Transform fb = smr.rootBone ?? fallbackBone;
                Transform[] bones = smr.bones;
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null)
                    {
                        bones[i] = fb;
                    }
                    else if (bodyBones.TryGetValue(bones[i].name, out Transform target))
                    {
                        bones[i] = target;
                    }
                }
                smr.bones = bones;
            }
        }

        private static void RebindConstraints(GameObject root, Dictionary<string, Transform> bodyBones)
        {
            foreach (Component comp in root.GetComponentsInChildren<Component>(true))
            {
                if (!(comp is IConstraint constraint))
                {
                    continue;
                }
                int count = constraint.sourceCount;
                for (int i = 0; i < count; i++)
                {
                    ConstraintSource src = constraint.GetSource(i);
                    if (src.sourceTransform != null &&
                        bodyBones.TryGetValue(src.sourceTransform.name, out Transform mapped))
                    {
                        src.sourceTransform = mapped;
                        constraint.SetSource(i, src);
                    }
                }
            }
        }

        private static void ReparentExtraFaceBones(Transform node, Dictionary<string, Transform> bodyBones)
        {
            if (node == null)
            {
                return;
            }
            var children = new List<Transform>(node.childCount);
            for (int i = 0; i < node.childCount; i++)
            {
                children.Add(node.GetChild(i));
            }

            if (bodyBones.TryGetValue(node.name, out Transform bodyMatch))
            {
                foreach (Transform ch in children)
                {
                    if (bodyBones.ContainsKey(ch.name))
                    {
                        ReparentExtraFaceBones(ch, bodyBones);
                    }
                    else if (ch.GetComponent<Renderer>() == null)
                    {
                        ch.SetParent(bodyMatch, false);
                        foreach (Transform sub in ch.GetComponentsInChildren<Transform>(true))
                        {
                            if (!bodyBones.ContainsKey(sub.name))
                            {
                                bodyBones[sub.name] = sub;
                            }
                        }
                    }
                }
                return;
            }

            foreach (Transform ch in children)
            {
                ReparentExtraFaceBones(ch, bodyBones);
            }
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

        private static void LogSkinDiagnostics(GameObject root, int characterId)
        {
            var report = new StringBuilder();
            foreach (SkinnedMeshRenderer smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Mesh mesh = smr.sharedMesh;
                if (mesh == null) continue;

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
                    if (i >= pairs) continue;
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

        private static GameObject PickBodyPrefab(AssetBundle bundle, int prefabType)
        {
            GameObject[] all = bundle.LoadAllAssets<GameObject>();
            if (all.Length == 0)
            {
                return null;
            }

            GameObject[] assembled = all
                .Where(go => !go.name.StartsWith("mdl_", StringComparison.Ordinal))
                .ToArray();
            GameObject[] pool = assembled.Length > 0 ? assembled : all;

            string preferredName = prefabType == 1
                ? "sit_body"
                : (prefabType == 2 ? "guitar_body" : "body");
            GameObject exact = pool.FirstOrDefault(go =>
                string.Equals(go.name, preferredName, StringComparison.OrdinalIgnoreCase) &&
                go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0);
            if (exact != null)
            {
                return exact;
            }
            if (prefabType != 0)
            {
                GameObject stdBody = pool.FirstOrDefault(go =>
                    string.Equals(go.name, "body", StringComparison.OrdinalIgnoreCase) &&
                    go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0);
                if (stdBody != null)
                {
                    return stdBody;
                }
            }

            GameObject withSkins = pool
                .Where(go => go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length > 0)
                .OrderByDescending(go => go.GetComponentsInChildren<Transform>(true).Length)
                .FirstOrDefault();
            return withSkins ?? pool.OrderByDescending(go => go.GetComponentsInChildren<Transform>(true).Length).First();
        }

        private void PlayClips(GameObject dancer, AnimationClip clip, AnimationClip faceClip = null)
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
            AnimationClipPlayable CreateClip(AnimationClip source)
            {
                var playable = AnimationClipPlayable.Create(graph, source);
                playable.SetApplyFootIK(false);
                playable.SetApplyPlayableIK(false);
                return playable;
            }

            var motion = CreateClip(clip);
            AnimationClipPlayable face = default;
            var output = AnimationPlayableOutput.Create(graph, "dancer", animator);
            if (faceClip != null && faceClip != clip)
            {
                face = CreateClip(faceClip);
                var mixer = AnimationLayerMixerPlayable.Create(graph, 2);
                graph.Connect(motion, 0, mixer, 0);
                graph.Connect(face, 0, mixer, 1);
                mixer.SetInputWeight(0, 1f);
                mixer.SetInputWeight(1, 1f);
                output.SetSourcePlayable(mixer);
            }
            else output.SetSourcePlayable(motion);
            graph.Play();
            if (_standaloneMode) graph.Evaluate(0f);

            _graphs.Add(graph);
            _playables.Add((motion, face));
        }

        /// <summary>
        /// Return the instantiated root <see cref="GameObject"/> for a main or <c>_insert</c> dancer slot,
        /// allowing <see cref="LivePvPlayer"/> effect tracks (<c>Character0..N</c>) to attach socket props (<c>a05</c>, etc.).
        /// </summary>
        public IEnumerable<(bool isInsert, int slot)> ActiveActorKeys => _actorByKey.Keys;

        public GameObject GetActorRoot(bool isInsert, int slotIndex)
        {
            if (_actorByKey.TryGetValue((isInsert, slotIndex), out ActorState actor) && actor.Root != null)
            {
                return actor.Root;
            }
            if (!isInsert && slotIndex >= 0 && slotIndex < _dancers.Count)
            {
                return _dancers[slotIndex];
            }
            return null;
        }

        private static Transform FindHeadTransform(Transform root)
        {
            if (root == null) return null;
            Transform fallbackHead = null;
            Transform fallbackNeck = null;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                bool insideFaceRig = false;
                for (Transform p = t.parent; p != null && p != root; p = p.parent)
                {
                    if (string.Equals(p.name, "FaceRig", StringComparison.Ordinal))
                    {
                        insideFaceRig = true;
                        break;
                    }
                }
                if (string.Equals(t.name, "Head", StringComparison.OrdinalIgnoreCase))
                {
                    if (!insideFaceRig) return t;
                    if (fallbackHead == null) fallbackHead = t;
                }
                if (!insideFaceRig && fallbackNeck == null && string.Equals(t.name, "Neck", StringComparison.OrdinalIgnoreCase))
                {
                    fallbackNeck = t;
                }
            }
            return fallbackHead ?? fallbackNeck ?? root;
        }

        private static ActorPartKind ClassifyRendererPart(Renderer r)
        {
            if (r == null) return ActorPartKind.Other;
            string rname = r.name ?? string.Empty;
            Material m = r.sharedMaterial;
            string mname = m != null ? (m.name ?? string.Empty) : string.Empty;

            if (rname.IndexOf("ehl", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.IndexOf("_ehl_", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rname.IndexOf("highlight", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ActorPartKind.EyeHighlight;
            }
            if (rname.IndexOf("eyebrow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.IndexOf("eyebrow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rname.IndexOf("mayu", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ActorPartKind.Eyebrow;
            }
            if (rname.IndexOf("eyelash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.IndexOf("eyelash", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ActorPartKind.Eyelash;
            }
            if (rname.IndexOf("eye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.IndexOf("_eye_", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ActorPartKind.Eye;
            }
            if (rname.IndexOf("hair", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.IndexOf("hair", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ActorPartKind.Hair;
            }
            if (rname.IndexOf("acc", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.IndexOf("acc", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ActorPartKind.Accessory;
            }
            if (rname.IndexOf("face", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.StartsWith("mtl_chr_0", StringComparison.OrdinalIgnoreCase))
            {
                return ActorPartKind.Face;
            }
            if (rname.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mname.IndexOf("costume", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ActorPartKind.Body;
            }
            return ActorPartKind.Other;
        }

        public bool HasMainActorMetrics => _actors.Count > 0;

        public bool TryGetMainActorMetrics(int slotIndex, out float heightMeters, out float heelOffset, out float defaultHeelOffset)
        {
            if (_actorByKey.TryGetValue((false, slotIndex), out ActorState actor))
            {
                heightMeters = actor.HeightMeters;
                heelOffset = actor.HeelOffset;
                defaultHeelOffset = actor.DefaultHeelOffset;
                return true;
            }
            heightMeters = 1.58f;
            heelOffset = 0f;
            defaultHeelOffset = 0f;
            return false;
        }

        /// <summary>
        /// Push per-character ambient, parts tint, directional rim light, and Head-vs-DirectionalLight
        /// Face SDF vector from <see cref="LivePvPlayer"/> onto a main or insert actor via <see cref="MaterialPropertyBlock"/>.
        /// </summary>
        public void SetActorLighting(bool isInsert, int slotIndex, in ActorLightingData data)
        {
            if (!_actorByKey.TryGetValue((isInsert, slotIndex), out ActorState actor) || actor.Root == null)
            {
                return;
            }

            // Compute _HeadDotDirectionalLightValues matching CharacterModel.SetupFaceShadowAction (VA 0x54160F0):
            // On Project Sekai's characterv2 skeleton (Hip rotated -90 deg around Z), Head.+Y (up) points
            // character RIGHT and Head.+Z (forward) points character FORWARD, so SetupFaceShadowAction uses
            // normalize(-headTransform.up.xz) for sideDot and headTransform.eulerAngles.y for headYaw.
            Vector2 negHeadRightXZ;
            float headYaw;
            Vector3 headWorldPos;
            if (actor.HeadTransform != null)
            {
                Transform headTr = actor.HeadTransform;
                headWorldPos = headTr.position;
                Vector3 headUp = headTr.up;
                negHeadRightXZ = new Vector2(-headUp.x, -headUp.z);
                if (negHeadRightXZ.sqrMagnitude < 1e-6f)
                {
                    Vector3 rootRight = actor.Root.transform.right;
                    negHeadRightXZ = new Vector2(-rootRight.x, -rootRight.z);
                }
                if (negHeadRightXZ.sqrMagnitude > 1e-6f)
                {
                    negHeadRightXZ.Normalize();
                }
                else
                {
                    negHeadRightXZ = new Vector2(-1f, 0f);
                }
                headYaw = Mathf.Repeat(headTr.eulerAngles.y, 360f);
            }
            else
            {
                Transform rootTr = actor.Root.transform;
                headWorldPos = rootTr.position + new Vector3(0f, 1.4f, 0f);
                Vector3 rootRight = rootTr.right;
                negHeadRightXZ = new Vector2(-rootRight.x, -rootRight.z);
                if (negHeadRightXZ.sqrMagnitude > 1e-6f) negHeadRightXZ.Normalize();
                else negHeadRightXZ = new Vector2(-1f, 0f);
                headYaw = Mathf.Repeat(rootTr.eulerAngles.y, 360f);
            }

            Vector2 lightFwdXZ = new Vector2(data.DirLightForward.x, data.DirLightForward.z);
            if (lightFwdXZ.sqrMagnitude > 1e-6f)
            {
                lightFwdXZ.Normalize();
            }
            float sideDot = Vector2.Dot(negHeadRightXZ, lightFwdXZ);
            float lightYaw = Mathf.Repeat(data.DirLightYawDeg, 360f);
            float diff = Mathf.Abs(lightYaw - headYaw);
            float angle01 = 1f - Mathf.Abs(diff - 180f) / 180f;
            var headDotVec = new Vector4(
                sideDot,
                Mathf.Clamp01(angle01),
                data.UseFaceShadowLimiter ? 1f : 0f,
                Mathf.Clamp01(data.FaceShadowLimitRange));
            var headPosVec = new Vector4(headWorldPos.x, headWorldPos.y, headWorldPos.z, 1f);

            Vector4 rimDirVec = data.HasRim
                ? new Vector4(data.RimDir.x, data.RimDir.y, data.RimDir.z, 1f)
                : Vector4.zero;

            for (int i = 0; i < actor.Renderers.Length; i++)
            {
                Renderer r = actor.Renderers[i];
                if (r == null) continue;
                ActorPartKind part = i < actor.RendererParts.Length ? actor.RendererParts[i] : ActorPartKind.Other;
                bool partActive = data.HasPartsClip && ((data.PartsMask & (1 << (int)part)) != 0);
                Color partCol = partActive ? data.PartsAmbient : Color.white;

                r.GetPropertyBlock(actor.PropBlock);
                actor.PropBlock.SetColor(ActorAmbientPropId, data.Ambient);
                actor.PropBlock.SetColor(ActorSpecularPropId, data.SpecularColor);
                actor.PropBlock.SetColor(ActorOutlinePropId, data.OutlineColor);
                actor.PropBlock.SetColor(PartsAmbientPropId, partCol);
                actor.PropBlock.SetVector(ActorRimDirPropId, rimDirVec);
                actor.PropBlock.SetColor(ActorRimColorPropId, data.RimColor);
                actor.PropBlock.SetColor(ActorShadowRimColorPropId, data.ShadowRimColor);
                actor.PropBlock.SetVector(ActorRimFactorPropId, data.RimFactor);
                actor.PropBlock.SetFloat(ActorRimSharpnessPropId, data.RimShadowSharpness);
                actor.PropBlock.SetVector(HeadDotDirLightPropId, headDotVec);
                actor.PropBlock.SetVector(HeadPositionPropId, headPosVec);
                actor.PropBlock.SetFloat(WaterEyeWeightPropId, actor.CurrentWaterEyeWeight);
                r.SetPropertyBlock(actor.PropBlock);
            }
        }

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
                        if (material == null) continue;
                        materials++;
                        if (material.mainTexture != null) textured++;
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
        public void Sample(float time)
        {
            SampleNative(time);
            foreach (var imported in _imports)
                if (imported && imported.isActiveAndEnabled) imported.Sample(time);
        }

        private void SampleNative(float time)
        {
            float local = Mathf.Max(0f, time - StartOffset);

            if (_actors.Count > 0)
            {
                for (int ai = 0; ai < _actors.Count; ai++)
                {
                    ActorState actor = _actors[ai];
                    if (actor.Root == null) continue;

                    bool visible = true;
                    if (actor.Overrides.Count > 0)
                    {
                        OverrideWindow activeOv = null;
                        for (int oi = 0; oi < actor.Overrides.Count; oi++)
                        {
                            OverrideWindow w = actor.Overrides[oi];
                            if (local >= w.Start && local <= w.End)
                            {
                                activeOv = w;
                                break;
                            }
                        }
                        if (activeOv == null || activeOv.Hide)
                        {
                            visible = false;
                        }
                        else
                        {
                            actor.Root.transform.position = activeOv.Position;
                        }
                    }

                    if (actor.Root.activeSelf != visible)
                    {
                        actor.Root.SetActive(visible);
                    }
                    if (!visible)
                    {
                        _shadowRig.UpdateActor(actor.Root, false, local);
                        continue;
                    }

                    // WaterEyeTrack activation window
                    float weWeight = 0f;
                    for (int wi = 0; wi < actor.WaterEyeWindows.Count; wi++)
                    {
                        var win = actor.WaterEyeWindows[wi];
                        if (local >= win.start && local <= win.end)
                        {
                            weWeight = 1f;
                            break;
                        }
                    }
                    actor.CurrentWaterEyeWeight = weWeight;

                    if (!actor.Graph.IsValid())
                    {
                        _shadowRig.UpdateActor(actor.Root, true, local);
                        continue;
                    }

                    for (int li = 0; li < actor.Layers.Count; li++)
                    {
                        TrackLayer layer = actor.Layers[li];
                        int activeClipIdx = -1;
                        for (int ci = 0; ci < layer.Clips.Count; ci++)
                        {
                            TimedAnimClip tac = layer.Clips[ci];
                            if (local >= tac.Start && local <= tac.End)
                            {
                                activeClipIdx = ci;
                                break;
                            }
                        }

                        if (activeClipIdx < 0)
                        {
                            actor.LayerMixer.SetInputWeight(layer.LayerIndex, 0f);
                            continue;
                        }

                        actor.LayerMixer.SetInputWeight(layer.LayerIndex, 1f);
                        for (int ci = 0; ci < layer.Clips.Count; ci++)
                        {
                            if (ci == activeClipIdx)
                            {
                                TimedAnimClip tac = layer.Clips[ci];
                                double clipTime = (local - tac.Start) * tac.TimeScale + tac.ClipIn;
                                if (tac.Clip != null && tac.Clip.length > 0f)
                                {
                                    clipTime = Math.Max(0.0, Math.Min(clipTime, tac.Clip.length));
                                }
                                layer.ClipMixer.SetInputWeight(ci, 1f);
                                tac.Playable.SetTime(clipTime);
                            }
                            else
                            {
                                layer.ClipMixer.SetInputWeight(ci, 0f);
                            }
                        }
                    }

                    actor.Graph.Evaluate(0f);
                    _shadowRig.UpdateActor(actor.Root, true, local);
                }
                return;
            }

            for (int i = 0; i < _playables.Count && i < _graphs.Count; i++)
            {
                var (motion, face) = _playables[i];
                if (_graphs[i].IsValid() && motion.IsValid())
                {
                    motion.SetTime(local);
                    if (face.IsValid()) face.SetTime(local);
                    _graphs[i].Evaluate(0f);
                    Debug.Assert(!face.IsValid() || motion.GetTime() == face.GetTime(), "Fallback face and motion clocks diverged.");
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
                var prefabs = new List<GameObject>();
                foreach (string assetPath in bundle.GetAllAssetNames())
                {
                    if (assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    {
                        GameObject go = bundle.LoadAsset<GameObject>(assetPath);
                        if (go != null) prefabs.Add(go);
                    }
                }
                if (prefabs.Count == 0)
                {
                    GameObject fallback = PickBodyPrefab(bundle, 0);
                    if (fallback != null) prefabs.Add(fallback);
                }
                if (prefabs.Count == 0)
                {
                    LastError = $"no GameObject prefab in '{bundleName}'";
                    return false;
                }

                GameObject root;
                if (prefabs.Count == 1)
                {
                    root = Instantiate(prefabs[0]);
                    root.name = Path.GetFileName(bundleName);
                }
                else
                {
                    root = new GameObject(Path.GetFileName(bundleName));
                    foreach (GameObject prefab in prefabs)
                    {
                        GameObject child = Instantiate(prefab, root.transform, false);
                        child.name = prefab.name;
                    }
                }

                if (RemapShaders)
                {
                    PjskMaterialRemap.Apply(root);
                }
                foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (r.name.IndexOf("lookat_axis", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        r.enabled = false;
                    }
                }
                int broken = PjskMaterialRemap.CountBrokenShaders(root, out int totalMats);
                if (broken > 0)
                {
                    Debug.LogWarning($"[ProSek] model '{bundleName}' still has {broken}/{totalMats} broken shader(s)");
                }
                _dancers.Add(root);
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
            _actors.Clear();
            _actorByKey.Clear();
            _selectedClipIndex = index;
            _motion = _availableClips[index];
            _standaloneMode = true;
            StandaloneTime = 0f;
            foreach (GameObject dancer in _dancers)
            {
                if (dancer != null && _motion != null)
                {
                    PlayClips(dancer, _motion);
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
            _shadowRig.Clear();
            _imports.Clear();
            _actors.Clear();
            _actorByKey.Clear();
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
            _shadowRig.Dispose();
        }
    }
}
