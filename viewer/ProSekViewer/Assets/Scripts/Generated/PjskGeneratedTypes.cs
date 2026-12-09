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
        public const string Live2DSubstituteShader = "ProSek/Live2D";
        public const string AmbientGlobalProperty = "_Ambient";

        public static readonly string[] ShaderBundles = { "shader/common", "shader/rp_common", "shader/unlit", "shader/particles", "shader/live", "shader/extend_live", "shader/sandbox" };
        public static readonly string[] BodyVariants = { "ladies_s", "ladies_m", "ladies_l", "men_s", "men_m", "men_l" };
        public static readonly string[] CameraRigCandidates = { "mainCam", "Camera", "MainCamera", "main_camera", "camera", "CameraRoot", "camera_root", "LookTarget", "look_target", "Target", "mainCam/Target", "mainCam/LookTarget" };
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
            { "music_item", "live_pv/model/music_item/{id:04d}" },
            { "music_long", "music/long/{assetbundle_name}" },
            { "music_short", "music/short/{assetbundle_name}" },
            { "mv_data", "live_pv/mv_data/{music_id:04d}" },
            { "penlight", "live_pv/model/penlight/{id:04d}" },
            { "scenario_background", "scenario/background/{name}" },
            { "stage", "live_pv/model/stage/{stage_id:04d}" },
            { "stage_decoration", "live_pv/model/stage_decoration/{id:04d}" },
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
        public Vector3 rimDirectionVector; // 0x40
        public float lightInfluence = 1f; // 0x4C
        public bool isUseShadowColor; // 0x50
        public Color shadowRimColor = Color.white; // 0x54
        public float shadowSharpness = 1f; // 0x64
        public int formationId; // 0x68
    }
}
