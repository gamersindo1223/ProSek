using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Setup = Sekai.Core.MusicVideoData;
using Actor = Sekai.Core.CharacterInfo;
using Decoration = Sekai.Core.StageDecorationInfo;

namespace ProSek.Core
{
    // Metadata only. Never deserialize a Unity object reference or take a path from the document.
    [Serializable] public sealed class MvSetupRecord
    {
        public int id;
        public string json;
    }

    internal static class MvSetup
    {
        internal const int MaxBytes = 256 * 1024;
#pragma warning disable 0649 // Exported JSON fields
        [Serializable] sealed class Performer
        {
            public int id, prefabType, isHeelOffset;
            public string body, face, headOptional, colorVariation, headOptionalColorVariation;
            public float defaultHeelOffset;
            public bool isLoadInActive, isInsertCharacter, useHairShadow, disinheritCharacterInfo, isUseSpringBoneController;
            public int[] musicItemIds;
            public Sekai.Core.MusicItemInfo[] musicItemInfos;
            public Sekai.Core.MotionInfo motionInfo;
            public Actor Convert()
            {
                return new Actor
                {
                    id = id, prefabType = prefabType, isHeelOffset = isHeelOffset != 0,
                    face = face, body = body, headOptional = headOptional, colorVariation = colorVariation,
                    headOptionalColorVariation = headOptionalColorVariation, defaultHeelOffset = defaultHeelOffset,
                    isLoadInActive = isLoadInActive, isInsertCharacter = isInsertCharacter, useHairShadow = useHairShadow,
                    disinheritCharacterInfo = disinheritCharacterInfo, isUseSpringBoneController = isUseSpringBoneController,
                    motionInfo = motionInfo, musicItemInfos = musicItemInfos?.Length > 0 ? musicItemInfos :
                        musicItemIds?.Select(i => new Sekai.Core.MusicItemInfo { id = i }).ToArray()
                };
            }
        }

        [Serializable] sealed class Document
        {
            public int version, id, stageId, penlightId, subCameraWidth, subCameraHeight, subCameraResolution, propCameraFovType;
            public string name;
            public Performer[] characters;
            public int[] stageDecorationIds, additionalStageDecorationIds, additionalOverrideTextureMusicVideoIds;
            public bool skipBaseStageLoad, overrideTexture, inheritStage, overrideAdditionalStageTexture;
            public bool enableLensFlare, enableWaterCaustics, enableHeightFog, enablePlanarReflection;
            public bool enablePlanarReflectionSorting, enableEffectDistortion, hasCameraDecoration, useSubCamera, isRenderManyCharacter;
            public float propCameraFixedFov;
            public Sekai.Core.PostEffectInfo postEffectInfo;
            public Sekai.Core.CutinInfo cutinInfo;
        }
#pragma warning restore 0649
        static bool Id(int id) => id > 0 && id <= 99999999;
        static bool Ids(int[] ids) => ids == null || ids.Length <= 128 && ids.All(Id);
        static bool Part(string s) => string.IsNullOrEmpty(s) || s.Length <= 96 && !s.StartsWith("/") &&
            !s.EndsWith("/") && !s.Contains("//") && s.All(c => char.IsLetterOrDigit(c) || c == '/' || c == '_' || c == '-');
        static Decoration[] Decorations(int[] ids) => ids?.Select(id => new Decoration { id = id }).ToArray() ?? Array.Empty<Decoration>();
        // Some cut-in roots (0384, 0398) repeat their own ID in ParentId. That
        // is a group marker, never a playable edge back to the root.
        static bool ValidGroup(int id, Sekai.Core.CutinInfo group)
        {
            var children = group.ChildIds;
            if (group.ParentId != 0 && !Id(group.ParentId) || !Ids(children) || children?.Contains(id) == true) return false;
            return (group.ParentId != id || children?.Length > 0) &&
                (children == null || children.Distinct().Count() == children.Length);
        }

        internal static bool Valid(Setup setup, int id)
        {
            if (!setup || !Id(id) || setup.id != id) return false;
            var stage = setup.stageInfo;
            var cam = setup.cameraInfo;
            var link = setup.cutinInfo;
            if (stage.id < 0 || stage.id > 99999999 || stage.id == 0 && !stage.skipBaseStageLoad && !stage.inheritStage ||
                stage.penlightInfo.id < 0 || stage.penlightInfo.id > 99999999 ||
                !Ids(stage.additionalOverrideTextureMusicVideoIds) || !ValidGroup(id, link) ||
                cam.subCameraResolution < 0 || cam.subCameraResolution > 2 ||
                cam.subCameraCustomWidth < 0 || cam.subCameraCustomWidth > 8192 || cam.subCameraCustomHeight < 0 || cam.subCameraCustomHeight > 8192 ||
                (cam.subCameraResolution == 1 && (cam.subCameraCustomWidth == 0 || cam.subCameraCustomHeight == 0)) ||
                !float.IsFinite(cam.propCameraFixedFov)) return false;
            foreach (var array in new[] { stage.stageDecorationInfos, stage.additionalStageDecorationInfos })
                if (array != null && (array.Length > 128 || array.Any(d => d.id < 0 || d.id > 99999999))) return false;
            var cast = setup.characterInfos;
            return cast != null && cast.Length > 0 && cast.Length <= 128 && cast.Any(a => !a.isInsertCharacter) &&
                cast.All(a => Id(a.id) && Part(a.body) && Part(a.face) && Part(a.headOptional) && Part(a.colorVariation) &&
                    Part(a.headOptionalColorVariation) && Mathf.Abs(a.defaultHeelOffset) <= 2f &&
                    (a.musicItemInfos == null || a.musicItemInfos.Length <= 128 && a.musicItemInfos.All(m => Id(m.id))));
        }

        internal static Setup Unique(IEnumerable<Setup> records, int id)
        {
            var matches = records.Where(s => s && s.id == id).Take(2).ToArray();
            return matches.Length == 1 && Valid(matches[0], id) ? matches[0] : null;
        }

        internal static Setup Parse(string json, int id)
        {
            if (string.IsNullOrEmpty(json) || json.Length > MaxBytes) throw new InvalidDataException("Setup size");
            var d = JsonUtility.FromJson<Document>(json);
            if (d == null || d.id != id || d.version < 0 || d.version > 2 || d.characters == null || d.characters.Length > 128 ||
                d.characters.Any(a => a == null || a.isHeelOffset < 0 || a.isHeelOffset > 1)) throw new InvalidDataException("Setup fields");
            var result = ScriptableObject.CreateInstance<Setup>();
            try
            {
                result.hideFlags = HideFlags.HideAndDontSave;
                result.id = d.id;
                result.name = d.name;
                result.characterInfos = d.characters.Select(p => p.Convert()).ToArray();
                result.stageInfo = new Sekai.Core.StageInfo
                {
                    id = d.stageId, skipBaseStageLoad = d.skipBaseStageLoad, inheritStage = d.inheritStage,
                    overrideTexture = d.overrideTexture, overrideAdditionalStageTexture = d.overrideAdditionalStageTexture,
                    additionalOverrideTextureMusicVideoIds = d.additionalOverrideTextureMusicVideoIds,
                    stageDecorationInfos = Decorations(d.stageDecorationIds), additionalStageDecorationInfos = Decorations(d.additionalStageDecorationIds),
                    penlightInfo = new Sekai.Core.PenlightInfo { id = d.penlightId }, enableLensFlare = d.enableLensFlare,
                    enableWaterCaustics = d.enableWaterCaustics, enableHeightFog = d.enableHeightFog,
                    enablePlanarReflection = d.enablePlanarReflection, enablePlanarReflectionSorting = d.enablePlanarReflectionSorting,
                    enableEffectDistortion = d.enableEffectDistortion
                };
                // The original flat export omitted the resolution enum but kept the custom size.
                bool legacySize = d.version < 2 && d.useSubCamera && d.subCameraWidth > 0 && d.subCameraHeight > 0 &&
                    (d.subCameraWidth != 256 || d.subCameraHeight != 128);
                result.cameraInfo = new Sekai.Core.CameraInfo
                {
                    hasCameraDecoration = d.hasCameraDecoration, useSubCamera = d.useSubCamera,
                    subCameraResolution = legacySize ? (int)Sekai.Core.SubCameraResolution.Custom : d.subCameraResolution,
                    subCameraCustomWidth = d.subCameraWidth, subCameraCustomHeight = d.subCameraHeight,
                    isRenderManyCharacter = d.isRenderManyCharacter, propCameraFovType = d.propCameraFovType, propCameraFixedFov = d.propCameraFixedFov
                };
                result.cutinInfo = d.cutinInfo;
                result.postEffectInfo = d.postEffectInfo;
                if (!Valid(result, id)) throw new InvalidDataException("Setup outside supported range");
                return result;
            }
            catch { Release(result); throw; }
        }
        internal static void Release(Setup setup)
        {
            if (!setup) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(setup);
            else UnityEngine.Object.DestroyImmediate(setup);
        }

        internal static void Apply(SongInfo song, Setup setup, Func<string, bool> exists)
        {
            var stage = setup.stageInfo;
            song.stageId = stage.id;
            song.skipBaseStage = stage.skipBaseStageLoad;
            song.stageBundle = PjskPaths.Stage(song.ResolvedStageId);
            song.stageCached = song.skipBaseStage || stage.id > 0 && exists(song.stageBundle);
            song.mvCharacters = setup.characterInfos.Where(a => !a.isInsertCharacter).Select(a => a.id).ToArray();
            song.dancerCount = song.mvCharacters.Length;
            song.stageDecorationIds = (stage.stageDecorationInfos ?? Array.Empty<Decoration>())
                .Concat(stage.additionalStageDecorationInfos ?? Array.Empty<Decoration>()).Select(d => d.id).ToArray();
            var missing = new List<string>();
            foreach (int n in song.stageDecorationIds.Where(n => n > 0).Distinct())
                if (!exists(PjskPaths.StageDecoration(n))) missing.Add($"decoration {n:0000}");
            if (setup.cameraInfo.hasCameraDecoration && !exists(PjskPaths.CameraDecoration(song.id))) missing.Add("camera decoration");
            // When the base is deliberately omitted the declared decorations are the scene.
            // An empty declaration is valid. A missing penlight alone is never a scenery blocker.
            song.missingScenery = song.skipBaseStage ? string.Join(", ", missing) : null;
            if (song.skipBaseStage) missing.Clear();
            if (stage.penlightInfo.id > 0 && !exists(PjskPaths.Penlight(stage.penlightInfo.id))) missing.Add("penlight");
            if (stage.overrideTexture && !exists(PjskPaths.StageOverrideTexture(song.id))) missing.Add("stage texture");
            song.missingExtras = string.Join(", ", missing);
        }
    }
}
