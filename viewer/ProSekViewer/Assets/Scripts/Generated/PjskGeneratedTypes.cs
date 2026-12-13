// AUTO-GENERATED FILE — DO NOT EDIT BY HAND
// Generator-Version: 1.0.0
// Source-Dump-SHA256: ecbdf46da13cb3d02fd884b118ed4d062531abccd668470c2d540073f599ae4e
// Timestamp: 2026-11-28T00:00:00Z
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace ProSek.Generated
{
    public static class PjskGeneratedConfig
    {
        public const string GeneratorVersion = "1.0.0";
        public const string SourceDumpSha256 = "ecbdf46da13cb3d02fd884b118ed4d062531abccd668470c2d540073f599ae4e";
        public const string GeneratedTimestamp = "2026-11-28T00:00:00Z";
        public const string GameId = "pjsekai";
        public const string PackageId = "com.sega.pjsekai";
        public const string ClientVersion = "7.1.0";
        public const string DataVersion = "7.1.0.92";
        public const string UnityEngineVersion = "2022.3.62f2";

        // Derived from AssetBundleManager in dump.cs
        public const int CryptHeaderSize = 4;
        public const int CryptInverseBitOn = 16;
        public const int CryptInverseBitOff = 32;
        public const int CryptBufferSize = 128;
        public const int XorGroupSize = 8;
        public const int XorGroupActive = 5;
        public const byte XorMask = 0xFF;
        public const string InnerBundleMagic = "UnityFS";
        public const int StoreFolderPrefixChars = 4;

        // Derived from Sekai.MasterDataManager in dump.cs
        public const string MasterArchiveName = "YUHXZyDBFcwbeeFD";
        public const string MasterVersionName = "version";
        public const string MasterSnippetsDir = "snippets";

        // Store & cache configuration from games/pjsekai.yaml
        public const string DefaultStoreRelPath = "cache/data";
        public const string DesktopStoreRelPath = "cache/desktop/data";
        public const string AndroidViewerStorePath = "/storage/emulated/0/ProSek/data";
        public const string Live2DCoreLibrary = "PurismCore";
        public const string Live2DMocExtension = ".moc3";
        public const string Live2DModelExtension = ".model3";
        public const string Live2DPhysicsExtension = ".physics3";
        public const string AudioStreamExtension = ".ogg";
        public const string VideoOutputExtension = ".mp4";
        public const int DefaultCostumeId = 1;
        public static readonly int[] DefaultCostumeIds = { 1, 9001 };
        public const int MemoryLruCapacity = 64;
        public const int StreamChunkBytes = 262144;
        public const string PipelineVersion = "1.0.0";
        public const string DiskCacheRelPath = "cache/decoded_cache";
        public const int MaxDiskCacheMb = 2048;

        public const string HeadBoneName = "Head";
        public const string NeckBoneName = "Neck";
        public const string OpaqueSubstituteShader = "ProSek/Stage";
        public const string TransparentSubstituteShader = "ProSek/StageTransparent";
        public const string AdditiveSubstituteShader = "ProSek/StageAdd";
        public const string CharacterSubstituteShader = "ProSek/CharacterToon";
        public const string PostProcessSubstituteShader = "ProSek/PostProcess";
        public const string Live2DSubstituteShader = "ProSek/Live2D";
        public const string AmbientGlobalProperty = "_Ambient";

        public static readonly string[] ShaderBundles = { "shader/common", "shader/rp_common", "shader/unlit", "shader/particles", "shader/live", "shader/extend_live", "shader/sandbox" };
        public static readonly string[] BodyVariants = { "ladies_ss", "ladies_s", "ladies_m", "ladies_l", "boys", "mens" };
        public static readonly string[] CameraRigCandidates = { "mainCam", "mainCam/CamParam", "Camera", "MainCamera", "main_camera", "camera", "CameraRoot", "camera_root", "LookTarget", "look_target", "Target", "mainCam/Target", "mainCam/LookTarget" };
        public static readonly string[] HairBonePrefixes = { "EX_" };
        public static readonly string[] HairBoneSubstrings = { "hair" };
        public static readonly string[] GameShaderPrefixes = { "Sekai/", "Sandbox/", "Hidden/Sekai/", "Hidden/InternalErrorShader", "Unlit/RuleTransition" };
        public static readonly string[] AlbedoProperties = { "_MainTex", "_BaseMap", "_BaseColorMap", "_ColorMap" };
        public static readonly string[] ShadowProperties = { "_ShadowTex", "_1st_ShadeMap" };
        public static readonly string[] ValueProperties = { "_ValueTex", "_MaskTex" };
        public static readonly string[] ColorMapProperties = { "_ColorTex" };
        public static readonly string[] SubTexProperties = { "_SubTex" };
        public static readonly string[] LightmapProperties = { "_LightMapTex", "_LightMap", "_BakedLightMap" };
        public static readonly string[] EmissionProperties = { "_EmissionTex", "_EmissionMap" };
        public static readonly string[] FaceOverlayTokens = { "eye", "lash", "brow", "mouth" };
        public static readonly string[] BrightnessTokens = { "Brightness", "Brigh_", "Monitor", "Illum" };
        public static readonly string[] TransparentTokens = { "Transparent", "AlphaBlend", "Alpha Blended", "Smoke", "Glass", "Water", "Fade", "Curtain", "Cloud", "Fog" };
        public static readonly string[] AdditiveTokens = { "Add", "Additive", "ehl", "Flare", "Spotlight", "CrossLight", "NeonLight", "Beam" };
        public static readonly string[] CharacterTokens = { "Character", "chr", "tex_chr" };

        public static readonly Dictionary<string, string> BundleTemplates = new Dictionary<string, string>
        {
            { "camera_decoration", "live_pv/model/camera_decoration/{id:04d}" },
            { "card_member", "character/member/{assetbundle_name}" },
            { "character_body_v2", "live_pv/model/characterv2/body/{character_id:02d}/{costume_id:04d}/{variant}" },
            { "character_face_common", "live_pv/model/characterv2/face/common" },
            { "character_face_v2", "live_pv/model/characterv2/face/{character_id:02d}/{face_name}" },
            { "character_head_optional", "live_pv/model/character/head_optional/{character3d_id:04d}/{variant}" },
            { "character_head_optional_v2", "live_pv/model/characterv2/head_optional/{character3d_id:04d}/{variant}" },
            { "height_fog", "live_pv/model/height_fog/{id:04d}" },
            { "jacket", "music/jacket/{assetbundle_name}" },
            { "live2d_model", "live2d/model/{asset_name}" },
            { "live2d_mv", "live/2dmode/{variant}/{music_id:04d}" },
            { "mesh_flare_para_textures", "live_pv/model/mesh_flare_para/textures/{id:04d}" },
            { "music_item", "live_pv/model/music_item/{id:04d}" },
            { "music_long", "music/long/{assetbundle_name}" },
            { "music_short", "music/short/{assetbundle_name}" },
            { "mv_data", "live_pv/mv_data/{music_id:04d}" },
            { "penlight", "live_pv/model/penlight/{id:04d}" },
            { "scenario_background", "scenario/background/{name}" },
            { "stage", "live_pv/model/stage/{stage_id:04d}" },
            { "stage_decoration", "live_pv/model/stage_decoration/{id:04d}" },
            { "stage_override_texture", "live_pv/model/stage_override_texture/{id:04d}" },
            { "timeline", "live_pv/timeline/{music_id:04d}/{kind}" },
            { "virtual_live_timeline", "live_pv/virtual_live/timeline/{id}/{kind}" },
            { "water_eye_preset", "live_pv/model/character_settings/water_eye_preset" },
        };
    }
}

// Generated from LiveEffectBehaviour (TypeDefIndex: 53)
[Serializable]
public class LiveEffectBehaviour
{
    public string parentNodeName; // 0x10
    public GameObject prefab; // 0x18
    public AnimationClip clip; // 0x20
    public Transform trackBinding; // 0x60
}

// Generated from LiveEffectClip (TypeDefIndex: 54)
public class LiveEffectClip : PlayableAsset
{
    public LiveEffectBehaviour template; // 0x18
    public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
}

// Generated from LiveEffectTrack (TypeDefIndex: 56)
[TrackBindingType(typeof(GameObject))]
[TrackClipType(typeof(LiveEffectClip))]
public class LiveEffectTrack : TrackAsset
{
}

namespace Sekai
{
    // Generated from Sekai.SekaiAmbientLight (TypeDefIndex: 5051)
    public class SekaiAmbientLight : MonoBehaviour
    {
        public Color ambientColor = Color.white; // 0x20
        public float intensity = 1f; // 0x30
        public float glowIntensity = 1f; // 0x34
    }
    // Generated from Sekai.SekaiDirectionalLight (TypeDefIndex: 5054)
    public class SekaiDirectionalLight : MonoBehaviour
    {
        public Color shadowColor = Color.white; // 0x28
        public float shadowThreshold = 1f; // 0x38
    }
    // Generated from Sekai.SekaiCharacterDirectionalLight (TypeDefIndex: 5053)
    public class SekaiCharacterDirectionalLight : MonoBehaviour
    {
        public bool useFaceShadowLimiter; // 0x20
        public float faceShadowLimitRange = 1f; // 0x24
        public float shadowTexWeight = 1f; // 0x28
        public bool useShadowFade; // 0x2C
        public int fade; // 0x30
        public float shadowWidth = 1f; // 0x34
        public bool useHsvControl; // 0x38
        public float hue = 1f; // 0x3C
        public float saturation = 1f; // 0x40
        public float value = 1f; // 0x44
        public float contrast = 1f; // 0x48
    }
}

namespace Sekai.Core
{
    // Generated from Sekai.Core.SekaiCharacterAmbientLight (TypeDefIndex: 15104)
    public class SekaiCharacterAmbientLight : MonoBehaviour
    {
        public Color ambientColor = Color.white; // 0x20
        public float intensity = 1f; // 0x30
        public Color specularColor = Color.white; // 0x34
        public Color outlineColor = Color.white; // 0x44
        public float outlineBlending = 1f; // 0x54
        public int formationId; // 0x58
    }
    // Generated from Sekai.Core.SekaiCharacterRimLight (TypeDefIndex: 15106)
    public class SekaiCharacterRimLight : MonoBehaviour
    {
        public Color rimColor = Color.white; // 0x20
        public float range = 1f; // 0x30
        public float edgeSmoothness = 1f; // 0x34
        public float emission = 1f; // 0x38
        public int directionMode; // 0x3C
        public Vector3 rimDirectionVector; // 0x40
        public float lightInfluence = 1f; // 0x4C
        public bool isUseShadowColor; // 0x50
        public Color shadowRimColor = Color.white; // 0x54
        public float shadowSharpness = 1f; // 0x64
        public int formationId; // 0x68
    }
    // Generated from Sekai.Core.SekaiGlobalSettings (TypeDefIndex: 15110)
    public class SekaiGlobalSettings : MonoBehaviour
    {
        public Color fogColor = Color.white; // 0x20
        public float fogStart = 1f; // 0x30
        public float fogEnd = 1f; // 0x34
        public float intensity = 1f; // 0x38
        public int quality; // 0x3C
    }
    // Generated from Sekai.Core.CameraAdjustment (TypeDefIndex: 15140)
    public class CameraAdjustment : MonoBehaviour
    {
        public float defaultHeight = 1f; // 0x20
        public float secondDefaultHeight = 1f; // 0x24
        public int target; // 0x28
        public int secondTarget; // 0x2C
        public float targetLerp = 1f; // 0x30
        public float[] heightArray; // 0x38
        public float[] heightOffsetArray; // 0x40
        public float[] defaultHeightOffsetArray; // 0x48
    }
}

namespace Sekai.Core
{
    // Generated from Sekai.Core.MotionInfo (TypeDefIndex: 15086)
    [Serializable]
    public struct MotionInfo
    {
        public int motionType; // 0x0
        public int[] uniqueCharacterIds; // 0x8
    }
    // Generated from Sekai.Core.MusicItemInfo (TypeDefIndex: 15088)
    [Serializable]
    public struct MusicItemInfo
    {
        public int id; // 0x0
        public bool useNonDefaultShader; // 0x4
    }
    // Generated from Sekai.Core.CharacterInfo (TypeDefIndex: 15087)
    [Serializable]
    public struct CharacterInfo
    {
        public int id; // 0x0
        public string headOptional; // 0x8
        public string face; // 0x10
        public string body; // 0x18
        public string colorVariation; // 0x20
        public string headOptionalColorVariation; // 0x28
        public int prefabType; // 0x30
        public bool isHeelOffset; // 0x34
        public float defaultHeelOffset; // 0x38
        public MotionInfo motionInfo; // 0x40
        public MusicItemInfo[] musicItemInfos; // 0x50
        public bool useHairShadow; // 0x58
        public bool disinheritCharacterInfo; // 0x59
        public bool isLoadInActive; // 0x5A
        public bool isInsertCharacter; // 0x5B
        public bool isUseSpringBoneController; // 0x5C
    }
    // Generated from Sekai.Core.PenlightInfo (TypeDefIndex: 15090)
    [Serializable]
    public struct PenlightInfo
    {
        public int id; // 0x0
    }
    // Generated from Sekai.Core.StageDecorationInfo (TypeDefIndex: 15091)
    [Serializable]
    public struct StageDecorationInfo
    {
        public int id; // 0x0
    }
    // Generated from Sekai.Core.StageInfo (TypeDefIndex: 15089)
    [Serializable]
    public struct StageInfo
    {
        public int id; // 0x0
        public bool overrideTexture; // 0x4
        public PenlightInfo penlightInfo; // 0x8
        public StageDecorationInfo[] stageDecorationInfos; // 0x10
        public bool enableLensFlare; // 0x18
        public bool enableWaterCaustics; // 0x19
        public bool enableHeightFog; // 0x1A
        public bool enablePlanarReflection; // 0x1B
        public bool enablePlanarReflectionSorting; // 0x1C
        public bool enableEffectDistortion; // 0x1D
        public bool inheritStage; // 0x1E
        public int[] additionalOverrideTextureMusicVideoIds; // 0x20
        public bool overrideAdditionalStageTexture; // 0x28
        public StageDecorationInfo[] additionalStageDecorationInfos; // 0x30
        public bool skipBaseStageLoad; // 0x38
    }
    // Generated from Sekai.Core.CameraInfo (TypeDefIndex: 15092)
    [Serializable]
    public struct CameraInfo
    {
        public bool hasCameraDecoration; // 0x0
        public bool useSubCamera; // 0x1
        public int subCameraResolution; // 0x4
        public bool isRenderManyCharacter; // 0x8
        public int subCameraCustomWidth; // 0xC
        public int subCameraCustomHeight; // 0x10
        public int propCameraFovType; // 0x14
        public float propCameraFixedFov; // 0x18
    }
    // Generated from Sekai.Core.PostEffectInfo (TypeDefIndex: 15093)
    [Serializable]
    public struct PostEffectInfo
    {
        public bool enableMeshFlarePara; // 0x0
        public int SaturationBlurType; // 0x4
    }
    // Generated from Sekai.Core.CutinInfo (TypeDefIndex: 15094)
    [Serializable]
    public struct CutinInfo
    {
        public int[] ChildIds; // 0x0
        public int ParentId; // 0x8
    }
    // Generated from Sekai.Core.MusicVideoData (TypeDefIndex: 15078)
    public class MusicVideoData : ScriptableObject
    {
        public int id; // 0x18
        public string name; // 0x20
        public CharacterInfo[] characterInfos; // 0x28
        public StageInfo stageInfo; // 0x30
        public CameraInfo cameraInfo; // 0x70
        public PostEffectInfo postEffectInfo; // 0x8C
        public CutinInfo cutinInfo; // 0x98
    }
    // Generated from Sekai.Core.MeshFlareParaTexData (TypeDefIndex: 15185)
    public class MeshFlareParaTexData : ScriptableObject
    {
        public int id; // 0x18
        public Texture2D[] _texture2Ds; // 0x20
    }
    // Generated from Sekai.Core.SekaiGlobalCharacterShadowLight (TypeDefIndex: 15107)
    public class SekaiGlobalCharacterShadowLight : MonoBehaviour
    {
    }
    // Generated from Sekai.Core.MaterialST (TypeDefIndex: 15108)
    public class MaterialST : MonoBehaviour
    {
        public float tilingX; // 0x20
        public float tilingY; // 0x24
        public float offsetX; // 0x28
        public float offsetY; // 0x2C
    }
    // Generated from Sekai.Core.LiveMonitor (TypeDefIndex: 15178)
    public class LiveMonitor : MonoBehaviour
    {
        public float time; // 0x20
        public Texture _defaultAnimationTexture; // 0x28
        public int _oldImageType; // 0x30
        public Texture currentTexture; // 0x38
        public int imageType; // 0x40
        public int tileX; // 0x44
        public int tileY; // 0x48
        public bool isOverrideBgTextureTilingOffset; // 0x4C
        public float bgTexTilingX; // 0x50
        public float bgTexTilingY; // 0x54
        public float bgTexOffsetX; // 0x58
        public float bgTexOffsetY; // 0x5C
        public int fps; // 0x60
        public float brightness; // 0x64
        public float fade; // 0x68
        public Color fadeColor; // 0x6C
        public bool overrideIntensity; // 0x7C
        public float intensity; // 0x80
        public Color baseColor; // 0x84
        public int currentTileX; // 0x94
        public int currentTileY; // 0x98
        public int currentFps; // 0x9C
        public float _defaultIntensity; // 0xA0
        public Material _material; // 0xB0
        public int characterIndex; // 0xC0
    }
}

namespace Sekai.Timeline.Common
{
    [Serializable]
    public class ReferenceColorBlend
    {
        public int blendType;
        public AnimationCurve blendCurve;
        public Color beginValue = Color.white;
        public Color endValue = Color.white;
        public Color Evaluate(float normalizedT)
        {
            if (blendType == 0) return beginValue;
            float w = (blendCurve != null && blendCurve.length > 0) ? blendCurve.Evaluate(normalizedT) : normalizedT;
            return Color.LerpUnclamped(beginValue, endValue, w);
        }
    }
    [Serializable]
    public class ReferenceFloatBlend
    {
        public int blendType;
        public AnimationCurve blendCurve;
        public float beginValue;
        public float endValue;
        public float Evaluate(float normalizedT)
        {
            if (blendType == 0) return beginValue;
            float w = (blendCurve != null && blendCurve.length > 0) ? blendCurve.Evaluate(normalizedT) : normalizedT;
            return Mathf.LerpUnclamped(beginValue, endValue, w);
        }
    }
    [Serializable]
    public class ReferenceVector2Blend
    {
        public int blendType;
        public AnimationCurve blendCurve;
        public Vector2 beginValue;
        public Vector2 endValue;
        public Vector2 Evaluate(float normalizedT)
        {
            if (blendType == 0) return beginValue;
            float w = (blendCurve != null && blendCurve.length > 0) ? blendCurve.Evaluate(normalizedT) : normalizedT;
            return Vector2.LerpUnclamped(beginValue, endValue, w);
        }
    }
    [Serializable]
    public class ReferenceVector3Blend
    {
        public int blendType;
        public AnimationCurve blendCurve;
        public Vector3 beginValue;
        public Vector3 endValue;
        public Vector3 Evaluate(float normalizedT)
        {
            if (blendType == 0) return beginValue;
            float w = (blendCurve != null && blendCurve.length > 0) ? blendCurve.Evaluate(normalizedT) : normalizedT;
            return Vector3.LerpUnclamped(beginValue, endValue, w);
        }
    }
    [Serializable]
    public class ReferenceBoolParam { public bool param; }
    [Serializable]
    public class ReferenceIntParam { public int param; }
}

namespace Sekai.Core.Live
{
    // Generated from Sekai.Core.Live.LutBehaviour (TypeDefIndex: 15377)
    [Serializable]
    public class LutBehaviour
    {
        public Texture3D texture3D; // 0x10
        public bool isWholeLut; // 0x18
        public Vector2 lutPosition; // 0x1C
        public Vector2 nonLutPosition; // 0x24
    }
    // Generated from Sekai.Core.Live.CharacterOverrideClip (TypeDefIndex: 15409)
    public class CharacterOverrideClip : PlayableAsset
    {
        public int characterIndex; // 0x18
        public int characterUnitId; // 0x1C
        public Vector3 characterPosition; // 0x20
        public bool hideCharacter; // 0x2C
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.CharacterOverrideTrack (TypeDefIndex: 15411)
    [TrackClipType(typeof(CharacterOverrideClip))]
    public class CharacterOverrideTrack : TrackAsset
    {
        public int _characterIndex; // 0xA0
        public bool _isInsertCharacter; // 0xA4
        public int _formationId; // 0xA8
    }
    // Generated from Sekai.Core.Live.WaterEyeClip (TypeDefIndex: 15414)
    public class WaterEyeClip : PlayableAsset
    {
        public string displayName; // 0x18
        public string presetId; // 0x20
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.WaterEyeTrack (TypeDefIndex: 15422)
    [TrackClipType(typeof(WaterEyeClip))]
    public class WaterEyeTrack : TrackAsset
    {
    }
    // Generated from Sekai.Core.Live.CharacterPartsAmbientLightClip (TypeDefIndex: 15436)
    public class CharacterPartsAmbientLightClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceColorBlend color; // 0x18
        public int blendMode; // 0x20
        public bool face; // 0x24
        public bool eye; // 0x25
        public bool eyebrow; // 0x26
        public bool eyelash; // 0x27
        public bool eyehighlight; // 0x28
        public bool hair; // 0x29
        public bool body; // 0x2A
        public bool acc; // 0x2B
        public bool other; // 0x2C
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.CharacterPartsAmbientLightTrack (TypeDefIndex: 15439)
    [TrackClipType(typeof(CharacterPartsAmbientLightClip))]
    public class CharacterPartsAmbientLightTrack : TrackAsset
    {
    }
    // Generated from Sekai.Core.Live.LutClip (TypeDefIndex: 15378)
    public class LutClip : PlayableAsset
    {
        public LutBehaviour template; // 0x18
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.LutTrack (TypeDefIndex: 15380)
    [TrackClipType(typeof(LutClip))]
    public class LutTrack : TrackAsset
    {
    }
    // Generated from Sekai.Core.Live.VignetteClip (TypeDefIndex: 15572)
    public class VignetteClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceColorBlend color; // 0x18
        public Sekai.Timeline.Common.ReferenceFloatBlend centerX; // 0x20
        public Sekai.Timeline.Common.ReferenceFloatBlend centerY; // 0x28
        public Sekai.Timeline.Common.ReferenceFloatBlend intensity; // 0x30
        public Sekai.Timeline.Common.ReferenceFloatBlend smoothness; // 0x38
        public Sekai.Timeline.Common.ReferenceFloatBlend roundness; // 0x40
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.VignetteTrack (TypeDefIndex: 15576)
    [TrackClipType(typeof(VignetteClip))]
    public class VignetteTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.LightOverlayClip (TypeDefIndex: 15531)
    public class LightOverlayClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceColorBlend brightColor; // 0x18
        public Sekai.Timeline.Common.ReferenceColorBlend darkColor; // 0x20
        public Sekai.Timeline.Common.ReferenceVector2Blend brightPosition; // 0x28
        public Sekai.Timeline.Common.ReferenceVector2Blend darkPosition; // 0x30
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.LightOverlayTrack (TypeDefIndex: 15535)
    [TrackClipType(typeof(LightOverlayClip))]
    public class LightOverlayTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.LegacyBloomClip (TypeDefIndex: 15521)
    public class LegacyBloomClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceBoolParam newBloomBlend; // 0x18
        public Sekai.Timeline.Common.ReferenceFloatBlend intensity; // 0x20
        public Sekai.Timeline.Common.ReferenceFloatBlend scatter; // 0x28
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.LegacyBloomTrack (TypeDefIndex: 15525)
    [TrackClipType(typeof(LegacyBloomClip))]
    public class LegacyBloomTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.SaturationClip (TypeDefIndex: 15547)
    public class SaturationClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceFloatBlend saturation; // 0x18
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.SaturationTrack (TypeDefIndex: 15551)
    [TrackClipType(typeof(SaturationClip))]
    public class SaturationTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.SaturationBlurClip (TypeDefIndex: 15552)
    public class SaturationBlurClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceFloatBlend sat; // 0x18
        public Sekai.Timeline.Common.ReferenceFloatBlend satAlpha; // 0x20
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.SaturationBlurTrack (TypeDefIndex: 15556)
    [TrackClipType(typeof(SaturationBlurClip))]
    public class SaturationBlurTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.SekaiDofClip (TypeDefIndex: 15562)
    public class SekaiDofClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceFloatBlend aperture; // 0x18
        public Sekai.Timeline.Common.ReferenceFloatBlend focalLength; // 0x20
        public Sekai.Timeline.Common.ReferenceBoolParam disableForeBokeh; // 0x28
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.SekaiDofTrack (TypeDefIndex: 15566)
    [TrackClipType(typeof(SekaiDofClip))]
    public class SekaiDofTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.FadeOutClip (TypeDefIndex: 15510)
    public class FadeOutClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceFloatBlend fadeOut; // 0x18
        public Sekai.Timeline.Common.ReferenceFloatBlend fadeOutLerp; // 0x20
        public Sekai.Timeline.Common.ReferenceFloatBlend fadeOutBeforeProp; // 0x28
        public Sekai.Timeline.Common.ReferenceFloatBlend fadeOutBeforePropLerp; // 0x30
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.FadeOutTrack (TypeDefIndex: 15514)
    [TrackClipType(typeof(FadeOutClip))]
    public class FadeOutTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.MeshFlareParaClip (TypeDefIndex: 15542)
    public class MeshFlareParaClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceIntParam meshFlareParaBlendMode; // 0x18
        public Sekai.Timeline.Common.ReferenceColorBlend meshFlareParaColor; // 0x20
        public Sekai.Timeline.Common.ReferenceVector3Blend meshFlareParaPosition; // 0x28
        public Sekai.Timeline.Common.ReferenceVector2Blend meshFlareParaRadius; // 0x30
        public Sekai.Timeline.Common.ReferenceFloatBlend meshFlareParaTheta; // 0x38
        public Sekai.Timeline.Common.ReferenceVector2Blend meshFlareParaTiling; // 0x40
        public Sekai.Timeline.Common.ReferenceBoolParam meshFlareParaZTest; // 0x48
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.MeshFlareParaTrack (TypeDefIndex: 15546)
    [TrackClipType(typeof(MeshFlareParaClip))]
    public class MeshFlareParaTrack : TrackAsset
    {
        public int _meshFlareParaOrder; // 0xA0
        public bool needUpdateTrackName; // 0xA4
    }
    // Generated from Sekai.Core.Live.ChromaticAberrationClip (TypeDefIndex: 15497)
    public class ChromaticAberrationClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceVector2Blend _offsetR; // 0x18
        public Sekai.Timeline.Common.ReferenceVector2Blend _offsetG; // 0x20
        public Sekai.Timeline.Common.ReferenceVector2Blend _offsetB; // 0x28
        public Sekai.Timeline.Common.ReferenceFloatBlend _scaleR; // 0x30
        public Sekai.Timeline.Common.ReferenceFloatBlend _scaleG; // 0x38
        public Sekai.Timeline.Common.ReferenceFloatBlend _scaleB; // 0x40
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.ChromaticAberrationTrack (TypeDefIndex: 15501)
    [TrackClipType(typeof(ChromaticAberrationClip))]
    public class ChromaticAberrationTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.DirectionalBlurClip (TypeDefIndex: 15502)
    public class DirectionalBlurClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceFloatBlend directionalBlurStrength; // 0x18
        public Sekai.Timeline.Common.ReferenceFloatBlend directionalBlurDirection; // 0x20
        public Sekai.Timeline.Common.ReferenceFloatBlend radialBlurStrength; // 0x28
        public Sekai.Timeline.Common.ReferenceVector2Blend radialBlurCenterPosition; // 0x30
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.DirectionalBlurTrack (TypeDefIndex: 15506)
    [TrackClipType(typeof(DirectionalBlurClip))]
    public class DirectionalBlurTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.ScreenDistortionClip (TypeDefIndex: 15557)
    public class ScreenDistortionClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceFloatBlend intensity; // 0x18
        public Sekai.Timeline.Common.ReferenceFloatBlend scale; // 0x20
        public Sekai.Timeline.Common.ReferenceFloatBlend offset; // 0x28
        public Sekai.Timeline.Common.ReferenceBoolParam useNoiseTexture; // 0x30
        public Texture2D noiseTexture; // 0x38
        public Sekai.Timeline.Common.ReferenceVector2Blend noiseTextureScale; // 0x40
        public Sekai.Timeline.Common.ReferenceVector2Blend noiseUVScrollSpeed; // 0x48
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.ScreenDistortionTrack (TypeDefIndex: 15561)
    [TrackClipType(typeof(ScreenDistortionClip))]
    public class ScreenDistortionTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.SolarizationClip (TypeDefIndex: 15567)
    public class SolarizationClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceFloatBlend solarization; // 0x18
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.SolarizationTrack (TypeDefIndex: 15571)
    [TrackClipType(typeof(SolarizationClip))]
    public class SolarizationTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.IncidentLightClip (TypeDefIndex: 15516)
    public class IncidentLightClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceIntParam incidentLightType; // 0x18
        public Sekai.Timeline.Common.ReferenceColorBlend incidentLightColor; // 0x20
        public Sekai.Timeline.Common.ReferenceVector2Blend incidentLightPosition; // 0x28
        public Sekai.Timeline.Common.ReferenceFloatBlend incidentLightLength; // 0x30
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.IncidentLightTrack (TypeDefIndex: 15520)
    [TrackClipType(typeof(IncidentLightClip))]
    public class IncidentLightTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.MainCameraUvScrollClip (TypeDefIndex: 15536)
    public class MainCameraUvScrollClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceVector2Blend scrollOffset; // 0x18
        public Sekai.Timeline.Common.ReferenceIntParam wrapMode; // 0x20
        public Sekai.Timeline.Common.ReferenceBoolParam applyToScreenPos; // 0x28
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.MainCameraUvScrollTrack (TypeDefIndex: 15540)
    [TrackClipType(typeof(MainCameraUvScrollClip))]
    public class MainCameraUvScrollTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.LegacyDofClip (TypeDefIndex: 15526)
    public class LegacyDofClip : PlayableAsset
    {
        public Sekai.Timeline.Common.ReferenceFloatBlend transitionRange; // 0x18
        public Sekai.Timeline.Common.ReferenceFloatBlend focalRegion; // 0x20
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.LegacyDofTrack (TypeDefIndex: 15530)
    [TrackClipType(typeof(LegacyDofClip))]
    public class LegacyDofTrack : TrackAsset
    {
        public int m_ParamType; // PostEffectTrackBase.m_ParamType
    }
    // Generated from Sekai.Core.Live.CharacterReflectionColorBlendClip (TypeDefIndex: 15442)
    public class CharacterReflectionColorBlendClip : PlayableAsset
    {
        public int BlendMode; // 0x18
        public Color BlendColor; // 0x1C
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.Core.Live.CharacterReflectionColorBlendTrack (TypeDefIndex: 15444)
    [TrackClipType(typeof(CharacterReflectionColorBlendClip))]
    public class CharacterReflectionColorBlendTrack : TrackAsset
    {
        public bool _needUpdateTrackName; // 0xA8
    }
}

namespace Sekai.LivePerformance
{
    // Generated from Sekai.LivePerformance.CharacterShadowBehaviour (TypeDefIndex: 11328)
    [Serializable]
    public class CharacterShadowBehaviour
    {
        [Serializable]
        public class Data
        {
            public float width = 1f;
            public float height = 1f;
            public Color color = new Color(0f, 0f, 0f, 0.5f);
            public Material material;
            public bool isAdjustShadow;
        }
        public Data data;
    }
    // Generated from Sekai.LivePerformance.CharacterShadowClip (TypeDefIndex: 11329)
    public class CharacterShadowClip : PlayableAsset
    {
        public CharacterShadowBehaviour template;
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;
    }
    // Generated from Sekai.LivePerformance.CharacterShadowTrack (TypeDefIndex: 11331)
    [TrackClipType(typeof(CharacterShadowClip))]
    public class CharacterShadowTrack : TrackAsset
    {
        public bool isAdjustShadowAlpha;
    }
    // Generated from Sekai.LivePerformance.CharacterShadowLightTrack (TypeDefIndex: 11332)
    public class CharacterShadowLightTrack : TrackAsset
    {
    }
}
