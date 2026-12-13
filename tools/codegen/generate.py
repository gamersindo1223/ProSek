"""Deterministic Python & C# code generator driven by `schema.json` and `games/<game>.yaml`."""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import os
import pprint
import re
from pathlib import Path
from typing import Any

from src.core.config import GameConfig

GENERATOR_VERSION = "1.0.0"

KEY_ATTR_RE = re.compile(r'\[Key\("([^"]+)"\)\]')

UNITY_SERIALIZABLE_CS_TYPES = {
    "string",
    "int",
    "uint",
    "long",
    "ulong",
    "float",
    "double",
    "bool",
    "Color",
    "Vector2",
    "Vector3",
    "Vector4",
    "GameObject",
    "AnimationClip",
    "AnimationCurve",
    "Texture",
    "Texture2D",
    "Texture2D[]",
    "Texture3D",
    "Material",
    "Transform",
    "int[]",
    "float[]",
    "string[]",
    "CharacterInfo[]",
    "StageInfo",
    "CameraInfo",
    "PostEffectInfo",
    "CutinInfo",
    "MotionInfo",
    "MusicItemInfo[]",
    "PenlightInfo",
    "StageDecorationInfo[]",
    "LutBehaviour",
    "ReferenceColorBlend",
    "ReferenceFloatBlend",
    "ReferenceVector2Blend",
    "ReferenceVector3Blend",
    "ReferenceBoolParam",
}

ENUM_LIKE_CS_TYPES = {
    "ModelPrefabType",
    "FaceModelType",
    "MotionType",
    "SubCameraResolution",
    "PropCameraFovType",
    "SaturationBlurType",
    "SekaiGlobalSettings.GraphicsQuality",
    "CameraAdjustment.Target",
    "SekaiCharacterDirectionalLight.FadeMode",
    "CharacterPartsAmbientLightClip.BlendMode",
    "SekaiCharacterRimLight.RimDirectionMode",
    "MeshFlareParaOrder",
    "ReflectionBlendMode",
    "LiveMonitor.ImageType",
}


def _map_unity_field_type(raw_type: str) -> str | None:
    if raw_type in UNITY_SERIALIZABLE_CS_TYPES:
        if raw_type.startswith("Reference"):
            return f"Sekai.Timeline.Common.{raw_type}"
        return raw_type
    if raw_type in ENUM_LIKE_CS_TYPES:
        return "int"
    if raw_type.startswith("ReferenceEnumParam<"):
        return "Sekai.Timeline.Common.ReferenceIntParam"
    return None

PY_TYPE_MAP = {
    "string": "str",
    "int": "int",
    "uint": "int",
    "long": "int",
    "ulong": "int",
    "float": "float",
    "double": "float",
    "bool": "bool",
    "byte[]": "bytes",
    "string[]": "list[str]",
}


def resolve_deterministic_timestamp(cfg: GameConfig) -> str:
    epoch = os.environ.get("SOURCE_DATE_EPOCH", "").strip()
    if epoch:
        ts = dt.datetime.fromtimestamp(int(epoch), tz=dt.timezone.utc)
        return ts.strftime("%Y-%m-%dT%H:%M:%SZ")
    pinned = cfg.raw.get("client", {}).get("pinned_release_timestamp")
    if pinned:
        return str(pinned)
    return "1970-01-01T00:00:00Z"


def _py_ident(name: str) -> str:
    cleaned = re.sub(r"[^A-Za-z0-9_]", "_", name)
    if cleaned and cleaned[0].isdigit():
        cleaned = "_" + cleaned
    return cleaned or "_field"


def _py_type(cs_type: str) -> str:
    if cs_type in PY_TYPE_MAP:
        return PY_TYPE_MAP[cs_type]
    if cs_type.startswith("Dictionary<string,"):
        return "dict[str, Any]"
    if cs_type.endswith("[]"):
        return "list[Any]"
    return "Any"


def _cs_escape(val: str) -> str:
    return val.replace("\\", "\\\\").replace('"', '\\"')


def _find_type(types_map: dict[str, Any], name: str) -> dict[str, Any]:
    if name in types_map:
        return types_map[name]
    for entry in types_map.values():
        if entry["name"] == name:
            return entry
    raise KeyError(f"Required type {name!r} not found in schema")


def _emit_python_types(
    schema: dict[str, Any],
    cfg: GameConfig,
    timestamp: str,
) -> str:
    dump_sha = schema["source_dump_sha256"]
    types_map: dict[str, Any] = schema["types"]
    target_names: list[str] = cfg.raw.get("codegen", {}).get("target_types", [])

    ab_mgr = _find_type(types_map, "AssetBundleManager")
    master_mgr = _find_type(types_map, "Sekai.MasterDataManager")
    ab_names = _find_type(types_map, "Sekai.AssetBundleNames")
    ed_names = _find_type(types_map, "Sekai.Sandbox.EditorAssetBundleNames")

    lines: list[str] = [
        "# AUTO-GENERATED FILE — DO NOT EDIT BY HAND",
        f"# Generator-Version: {GENERATOR_VERSION}",
        f"# Source-Dump-SHA256: {dump_sha}",
        f"# Timestamp: {timestamp}",
        '"""Generated type definitions, offsets, constants, and templates from IL2CPP dump."""',
        "",
        "from __future__ import annotations",
        "",
        "from dataclasses import dataclass, field",
        "from enum import IntEnum",
        "from typing import Any",
        "",
        f'GENERATOR_VERSION = "{GENERATOR_VERSION}"',
        f'SOURCE_DUMP_SHA256 = "{dump_sha}"',
        f'GENERATED_TIMESTAMP = "{timestamp}"',
        "",
        "",
        "class BundleCryptConstants:",
        f'    """Derived from {ab_mgr["full_name"]} (TypeDefIndex: {ab_mgr["type_def_index"]})."""',
        "",
    ]
    for c in ab_mgr["constants"]:
        lines.append(f"    {_py_ident(c['name'])} = {c['value']!r}")

    lines.extend(
        [
            "",
            "",
            "class MasterDataConstants:",
            f'    """Derived from {master_mgr["full_name"]} (TypeDefIndex: {master_mgr["type_def_index"]})."""',
            "",
        ]
    )
    for c in master_mgr["constants"]:
        lines.append(f"    {_py_ident(c['name'])} = {c['value']!r}")

    templates: dict[str, str] = {}
    for src_type in (ab_names, ed_names):
        for c in src_type["constants"]:
            if isinstance(c["value"], str):
                templates[f"{src_type['name']}.{c['name']}"] = c["value"]

    lines.extend(["", "", "BUNDLE_NAME_TEMPLATES: dict[str, str] = {"])
    for k in sorted(templates):
        lines.append(f"    {k!r}: {templates[k]!r},")
    lines.append("}")

    # Emit enums present in target_types
    for tname in target_names:
        t = _find_type(types_map, tname)
        if t["kind"] != "enum":
            continue
        cls_name = _py_ident(t["name"])
        lines.extend(["", "", f"class {cls_name}(IntEnum):"])
        if not t["enum_members"]:
            lines.append("    pass")
        else:
            for em in t["enum_members"]:
                lines.append(f"    {_py_ident(em['name'])} = {int(em['value'])}")

    # Emit dataclasses for key data/MonoBehaviour structs
    dataclass_targets = [
        "Sekai.AssetBundleInfo",
        "Sekai.AssetBundleElement",
        "LiveEffectBehaviour",
        "Sekai.SekaiAmbientLight",
        "Sekai.SekaiDirectionalLight",
        "Sekai.Core.SekaiCharacterAmbientLight",
        "Sekai.Core.SekaiCharacterRimLight",
    ]
    for tname in dataclass_targets:
        t = _find_type(types_map, tname)
        cls_name = _py_ident(t["name"])
        lines.extend(
            [
                "",
                "",
                "@dataclass",
                f"class {cls_name}:",
                f'    """{t["full_name"]} (TypeDefIndex: {t["type_def_index"]})."""',
                "",
            ]
        )
        inst_fields = [f for f in t["fields"] if not f["is_static"] and not f["name"].startswith("<")]
        if not inst_fields:
            lines.append("    pass")
        else:
            for f in inst_fields:
                py_t = _py_type(f["type"])
                fname = _py_ident(f["name"])
                if py_t.startswith("dict["):
                    default_expr = "field(default_factory=dict)"
                elif py_t.startswith("list["):
                    default_expr = "field(default_factory=list)"
                elif py_t == "str":
                    default_expr = '""'
                elif py_t == "int":
                    default_expr = "0"
                elif py_t == "float":
                    default_expr = "0.0"
                elif py_t == "bool":
                    default_expr = "False"
                else:
                    default_expr = "None"
                lines.append(f"    {fname}: {py_t} = {default_expr}  # {f['offset']} ({f['type']})")

    # Emit full TYPE_LAYOUTS table (offsets, msgpack keys, methods)
    layout_dict: dict[str, Any] = {}
    for tname in target_names:
        t = _find_type(types_map, tname)
        msgpack_keys: dict[str, str] = {}
        field_offsets: dict[str, str] = {}
        for f in t["fields"]:
            field_offsets[f["name"]] = f["offset"]
            for attr in f["attributes"]:
                km = KEY_ATTR_RE.search(attr)
                if km:
                    msgpack_keys[f["name"]] = km.group(1)
        method_rvas = {
            m["name"]: m["rva"]
            for m in t["methods"]
            if m.get("rva") and m["rva"] != "-1"
        }
        layout_dict[t["full_name"]] = {
            "type_def_index": t["type_def_index"],
            "kind": t["kind"],
            "field_offsets": field_offsets,
            "msgpack_keys": msgpack_keys,
            "constants": {c["name"]: c["value"] for c in t["constants"]},
            "method_rvas": method_rvas,
        }

    formatted_layouts = pprint.pformat(layout_dict, width=100, sort_dicts=True)
    lines.extend(["", "", f"TYPE_LAYOUTS: dict[str, dict[str, Any]] = {formatted_layouts}", ""])
    return "\n".join(lines)


def _cs_string_array(items: list[str], indent: str = "        ") -> str:
    joined = ", ".join(f'"{_cs_escape(x)}"' for x in items)
    return f"{{ {joined} }}"


def _emit_csharp_types(
    schema: dict[str, Any],
    cfg: GameConfig,
    timestamp: str,
) -> str:
    dump_sha = schema["source_dump_sha256"]
    types_map: dict[str, Any] = schema["types"]

    ab_mgr = _find_type(types_map, "AssetBundleManager")
    master_mgr = _find_type(types_map, "Sekai.MasterDataManager")
    ab_consts = {c["name"]: c["value"] for c in ab_mgr["constants"]}
    m_consts = {c["name"]: c["value"] for c in master_mgr["constants"]}

    raw = cfg.raw
    bc = raw["formats"]["bundle_container"]
    bundles_cfg = raw["bundles"]
    skel_cfg = raw["skeleton"]
    sh_cfg = raw["shaders"]
    cache_cfg = raw["cache"]

    lines: list[str] = [
        "// AUTO-GENERATED FILE — DO NOT EDIT BY HAND",
        f"// Generator-Version: {GENERATOR_VERSION}",
        f"// Source-Dump-SHA256: {dump_sha}",
        f"// Timestamp: {timestamp}",
        "using System;",
        "using System.Collections.Generic;",
        "using UnityEngine;",
        "using UnityEngine.Playables;",
        "using UnityEngine.Timeline;",
        "",
        "namespace ProSek.Generated",
        "{",
        "    public static class PjskGeneratedConfig",
        "    {",
        f'        public const string GeneratorVersion = "{GENERATOR_VERSION}";',
        f'        public const string SourceDumpSha256 = "{dump_sha}";',
        f'        public const string GeneratedTimestamp = "{timestamp}";',
        f'        public const string GameId = "{_cs_escape(raw["game"]["id"])}";',
        f'        public const string PackageId = "{_cs_escape(raw["game"]["package_id"])}";',
        f'        public const string ClientVersion = "{_cs_escape(raw["client"]["pinned_version"])}";',
        f'        public const string DataVersion = "{_cs_escape(raw["client"]["pinned_data_version"])}";',
        f'        public const string UnityEngineVersion = "{_cs_escape(raw["game"]["unity_version"])}";',
        "",
        "        // Derived from AssetBundleManager in dump.cs",
        f'        public const int CryptHeaderSize = {int(ab_consts["CRYPT_HEADER_SIZE"])};',
        f'        public const int CryptInverseBitOn = {int(ab_consts["CRYPT_INVERSE_BIT_ON"])};',
        f'        public const int CryptInverseBitOff = {int(ab_consts["CRYPT_INVERSE_BIT_OFF"])};',
        f'        public const int CryptBufferSize = {int(ab_consts["CRYPT_BUFFER_SIZE"])};',
        f'        public const int XorGroupSize = {int(bc["xor_group_size"])};',
        f'        public const int XorGroupActive = {int(bc["xor_group_active"])};',
        f'        public const byte XorMask = 0x{int(bc["xor_mask"]):02X};',
        f'        public const string InnerBundleMagic = "{_cs_escape(bc["inner_magic_ascii"])}";',
        f'        public const int StoreFolderPrefixChars = {int(bc["addressing"]["folder_prefix_chars"])};',
        "",
        "        // Derived from Sekai.MasterDataManager in dump.cs",
        f'        public const string MasterArchiveName = "{_cs_escape(str(m_consts["temp"]))}";',
        f'        public const string MasterVersionName = "{_cs_escape(str(m_consts["VERSION_DATA_NAME"]))}";',
        f'        public const string MasterSnippetsDir = "{_cs_escape(str(m_consts["snippetPath"]))}";',
        "",
        "        // Store & cache configuration from games/pjsekai.yaml",
        f'        public const string DefaultStoreRelPath = "{_cs_escape(raw["paths"]["store_root"])}";',
        f'        public const string DesktopStoreRelPath = "{_cs_escape(raw["paths"]["desktop_store_root"])}";',
        f'        public const string AndroidViewerStorePath = "{_cs_escape(raw["paths"]["android_viewer_store"])}";',
        f'        public const string Live2DCoreLibrary = "{_cs_escape(raw["formats"]["live2d"]["core_library"])}";',
        f'        public const string Live2DMocExtension = "{_cs_escape(raw["formats"]["live2d"]["moc_extension"])}";',
        f'        public const string Live2DModelExtension = "{_cs_escape(raw["formats"]["live2d"]["model_extension"])}";',
        f'        public const string Live2DPhysicsExtension = "{_cs_escape(raw["formats"]["live2d"]["physics_extension"])}";',
        f'        public const string AudioStreamExtension = "{_cs_escape(raw["formats"]["audio"]["stream_extension"])}";',
        f'        public const string VideoOutputExtension = "{_cs_escape(raw["formats"]["video_2d_mv"]["output_extension"])}";',
        f'        public const int DefaultCostumeId = {int(bundles_cfg["default_costume_id"])};',
        f'        public static readonly int[] DefaultCostumeIds = {{ {", ".join(str(int(x)) for x in bundles_cfg.get("default_costume_ids", [bundles_cfg["default_costume_id"]]))} }};',
        f'        public const int MemoryLruCapacity = {int(cache_cfg["memory_lru_entries"])};',
        f'        public const int StreamChunkBytes = {int(cache_cfg["stream_chunk_bytes"])};',
        f'        public const string PipelineVersion = "{_cs_escape(cache_cfg["pipeline_version"])}";',
        f'        public const string DiskCacheRelPath = "{_cs_escape(cache_cfg["disk_cache_dir"])}";',
        f'        public const int MaxDiskCacheMb = {int(cache_cfg["max_disk_mb"])};',
        "",
        f'        public const string HeadBoneName = "{_cs_escape(skel_cfg["head_bone"])}";',
        f'        public const string NeckBoneName = "{_cs_escape(skel_cfg["neck_bone"])}";',
        f'        public const string OpaqueSubstituteShader = "{_cs_escape(sh_cfg["substitutes"]["opaque"])}";',
        f'        public const string TransparentSubstituteShader = "{_cs_escape(sh_cfg["substitutes"]["transparent"])}";',
        f'        public const string AdditiveSubstituteShader = "{_cs_escape(sh_cfg["substitutes"]["additive"])}";',
        f'        public const string CharacterSubstituteShader = "{_cs_escape(sh_cfg["substitutes"]["character"])}";',
        f'        public const string PostProcessSubstituteShader = "{_cs_escape(sh_cfg["substitutes"]["post_process"])}";',
        f'        public const string Live2DSubstituteShader = "{_cs_escape(sh_cfg["substitutes"]["live2d"])}";',
        f'        public const string AmbientGlobalProperty = "{_cs_escape(sh_cfg["ambient_global"])}";',
        "",
        f'        public static readonly string[] ShaderBundles = {_cs_string_array(bundles_cfg["shader_preload"])};',
        f'        public static readonly string[] BodyVariants = {_cs_string_array(bundles_cfg["body_variants"])};',
        f'        public static readonly string[] CameraRigCandidates = {_cs_string_array(skel_cfg["camera_rig_candidates"])};',
        f'        public static readonly string[] HairBonePrefixes = {_cs_string_array(skel_cfg["hair_bone_prefixes"])};',
        f'        public static readonly string[] HairBoneSubstrings = {_cs_string_array(skel_cfg["hair_bone_substrings"])};',
        f'        public static readonly string[] GameShaderPrefixes = {_cs_string_array(sh_cfg["game_prefixes"])};',
        f'        public static readonly string[] AlbedoProperties = {_cs_string_array(sh_cfg["albedo_properties"])};',
        f'        public static readonly string[] ShadowProperties = {_cs_string_array(sh_cfg["shadow_properties"])};',
        f'        public static readonly string[] ValueProperties = {_cs_string_array(sh_cfg["value_properties"])};',
        f'        public static readonly string[] ColorMapProperties = {_cs_string_array(sh_cfg["color_map_properties"])};',
        f'        public static readonly string[] SubTexProperties = {_cs_string_array(sh_cfg["sub_tex_properties"])};',
        f'        public static readonly string[] LightmapProperties = {_cs_string_array(sh_cfg["lightmap_properties"])};',
        f'        public static readonly string[] EmissionProperties = {_cs_string_array(sh_cfg["emission_properties"])};',
        f'        public static readonly string[] FaceOverlayTokens = {_cs_string_array(sh_cfg["face_overlay_tokens"])};',
        f'        public static readonly string[] BrightnessTokens = {_cs_string_array(sh_cfg["brightness_tokens"])};',
        f'        public static readonly string[] TransparentTokens = {_cs_string_array(sh_cfg["transparent_tokens"])};',
        f'        public static readonly string[] AdditiveTokens = {_cs_string_array(sh_cfg["additive_tokens"])};',
        f'        public static readonly string[] CharacterTokens = {_cs_string_array(sh_cfg["character_tokens"])};',
        "",
        "        public static readonly Dictionary<string, string> BundleTemplates = new Dictionary<string, string>",
        "        {",
    ]
    for k, v in sorted(bundles_cfg["templates"].items()):
        lines.append(f'            {{ "{_cs_escape(k)}", "{_cs_escape(v)}" }},')
    lines.extend(["        };", "    }", "}"])

    # Emit dump-derived Unity serialization mirror classes (replaces hand-typed PjskEffectTimeline.cs & PjskLightTimeline.cs)
    beh = _find_type(types_map, "LiveEffectBehaviour")
    clip_t = _find_type(types_map, "LiveEffectClip")
    track_t = _find_type(types_map, "LiveEffectTrack")

    lines.extend(
        [
            "",
            f"// Generated from {beh['full_name']} (TypeDefIndex: {beh['type_def_index']})",
            "[Serializable]",
            "public class LiveEffectBehaviour",
            "{",
        ]
    )
    for f in beh["fields"]:
        if f["visibility"] == "public" and f["type"] in UNITY_SERIALIZABLE_CS_TYPES:
            lines.append(f"    public {f['type']} {f['name']}; // {f['offset']}")
    lines.extend(
        [
            "}",
            "",
            f"// Generated from {clip_t['full_name']} (TypeDefIndex: {clip_t['type_def_index']})",
            "public class LiveEffectClip : PlayableAsset",
            "{",
        ]
    )
    for f in clip_t["fields"]:
        if f["visibility"] == "public":
            lines.append(f"    public {f['type']} {f['name']}; // {f['offset']}")
    lines.extend(
        [
            "    public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;",
            "}",
            "",
            f"// Generated from {track_t['full_name']} (TypeDefIndex: {track_t['type_def_index']})",
            "[TrackBindingType(typeof(GameObject))]",
            "[TrackClipType(typeof(LiveEffectClip))]",
            "public class LiveEffectTrack : TrackAsset",
            "{",
            "}",
        ]
    )

    # Emit Sekai, Sekai.Core, Sekai.Timeline.Common, and Sekai.Core.Live mirror types from dump.cs fields
    for ns_name, cls_names in (
        ("Sekai", ["Sekai.SekaiAmbientLight", "Sekai.SekaiDirectionalLight", "Sekai.SekaiCharacterDirectionalLight"]),
        (
            "Sekai.Core",
            [
                "Sekai.Core.SekaiCharacterAmbientLight",
                "Sekai.Core.SekaiCharacterRimLight",
                "Sekai.Core.SekaiGlobalSettings",
                "Sekai.Core.CameraAdjustment",
            ],
        ),
    ):
        lines.extend(["", f"namespace {ns_name}", "{"])
        for full_cls in cls_names:
            ct = _find_type(types_map, full_cls)
            lines.append(f"    // Generated from {ct['full_name']} (TypeDefIndex: {ct['type_def_index']})")
            lines.append(f"    public class {ct['name']} : MonoBehaviour")
            lines.append("    {")
            for f in ct["fields"]:
                if f["is_static"] or f["name"].startswith("<"):
                    continue
                mapped = _map_unity_field_type(f["type"])
                if not mapped:
                    continue
                default_sfx = ""
                if mapped == "Color":
                    default_sfx = " = Color.white"
                elif mapped == "float":
                    default_sfx = " = 1f"
                lines.append(f"        public {mapped} {f['name']}{default_sfx}; // {f['offset']}")
            lines.append("    }")
        lines.append("}")

    # Emit Sekai.Core.MusicVideoData ScriptableObject + nested structs
    lines.extend(["", "namespace Sekai.Core", "{"])
    mv_structs = [
        "Sekai.Core.MotionInfo",
        "Sekai.Core.MusicItemInfo",
        "Sekai.Core.CharacterInfo",
        "Sekai.Core.PenlightInfo",
        "Sekai.Core.StageDecorationInfo",
        "Sekai.Core.StageInfo",
        "Sekai.Core.CameraInfo",
        "Sekai.Core.PostEffectInfo",
        "Sekai.Core.CutinInfo",
    ]
    for full_st in mv_structs:
        st = _find_type(types_map, full_st)
        lines.append(f"    // Generated from {st['full_name']} (TypeDefIndex: {st['type_def_index']})")
        lines.append("    [Serializable]")
        lines.append(f"    public struct {st['name']}")
        lines.append("    {")
        for f in st["fields"]:
            if f["is_static"] or f["name"].startswith("<"):
                continue
            mapped = _map_unity_field_type(f["type"])
            if mapped:
                lines.append(f"        public {mapped} {f['name']}; // {f['offset']}")
        lines.append("    }")
    mvd = _find_type(types_map, "Sekai.Core.MusicVideoData")
    lines.append(f"    // Generated from {mvd['full_name']} (TypeDefIndex: {mvd['type_def_index']})")
    lines.append(f"    public class {mvd['name']} : ScriptableObject")
    lines.append("    {")
    for f in mvd["fields"]:
        if f["is_static"] or f["name"].startswith("<"):
            continue
        mapped = _map_unity_field_type(f["type"])
        if mapped:
            lines.append(f"        public {mapped} {f['name']}; // {f['offset']}")
    lines.append("    }")
    mftd = _find_type(types_map, "Sekai.Core.MeshFlareParaTexData")
    lines.append(f"    // Generated from {mftd['full_name']} (TypeDefIndex: {mftd['type_def_index']})")
    lines.append(f"    public class {mftd['name']} : ScriptableObject")
    lines.append("    {")
    for f in mftd["fields"]:
        if f["is_static"] or f["name"].startswith("<"):
            continue
        mapped = _map_unity_field_type(f["type"])
        if mapped:
            lines.append(f"        public {mapped} {f['name']}; // {f['offset']}")
    lines.append("    }")
    for core_mb in ("Sekai.Core.SekaiGlobalCharacterShadowLight", "Sekai.Core.MaterialST", "Sekai.Core.LiveMonitor"):
        mb_t = _find_type(types_map, core_mb)
        lines.append(f"    // Generated from {mb_t['full_name']} (TypeDefIndex: {mb_t['type_def_index']})")
        lines.append(f"    public class {mb_t['name']} : MonoBehaviour")
        lines.append("    {")
        for f in mb_t["fields"]:
            if f["is_static"] or f["name"].startswith("<"):
                continue
            mapped = _map_unity_field_type(f["type"])
            if mapped:
                lines.append(f"        public {mapped} {f['name']}; // {f['offset']}")
        lines.append("    }")
    lines.append("}")

    # Emit Sekai.Timeline.Common BlendBase/ParamBase serializable wrappers
    lines.extend(
        [
            "",
            "namespace Sekai.Timeline.Common",
            "{",
            "    [Serializable]",
            "    public class ReferenceColorBlend",
            "    {",
            "        public int blendType;",
            "        public AnimationCurve blendCurve;",
            "        public Color beginValue = Color.white;",
            "        public Color endValue = Color.white;",
            "        public Color Evaluate(float normalizedT)",
            "        {",
            "            if (blendType == 0) return beginValue;",
            "            float w = (blendCurve != null && blendCurve.length > 0) ? blendCurve.Evaluate(normalizedT) : normalizedT;",
            "            return Color.LerpUnclamped(beginValue, endValue, w);",
            "        }",
            "    }",
            "    [Serializable]",
            "    public class ReferenceFloatBlend",
            "    {",
            "        public int blendType;",
            "        public AnimationCurve blendCurve;",
            "        public float beginValue;",
            "        public float endValue;",
            "        public float Evaluate(float normalizedT)",
            "        {",
            "            if (blendType == 0) return beginValue;",
            "            float w = (blendCurve != null && blendCurve.length > 0) ? blendCurve.Evaluate(normalizedT) : normalizedT;",
            "            return Mathf.LerpUnclamped(beginValue, endValue, w);",
            "        }",
            "    }",
            "    [Serializable]",
            "    public class ReferenceVector2Blend",
            "    {",
            "        public int blendType;",
            "        public AnimationCurve blendCurve;",
            "        public Vector2 beginValue;",
            "        public Vector2 endValue;",
            "        public Vector2 Evaluate(float normalizedT)",
            "        {",
            "            if (blendType == 0) return beginValue;",
            "            float w = (blendCurve != null && blendCurve.length > 0) ? blendCurve.Evaluate(normalizedT) : normalizedT;",
            "            return Vector2.LerpUnclamped(beginValue, endValue, w);",
            "        }",
            "    }",
            "    [Serializable]",
            "    public class ReferenceVector3Blend",
            "    {",
            "        public int blendType;",
            "        public AnimationCurve blendCurve;",
            "        public Vector3 beginValue;",
            "        public Vector3 endValue;",
            "        public Vector3 Evaluate(float normalizedT)",
            "        {",
            "            if (blendType == 0) return beginValue;",
            "            float w = (blendCurve != null && blendCurve.length > 0) ? blendCurve.Evaluate(normalizedT) : normalizedT;",
            "            return Vector3.LerpUnclamped(beginValue, endValue, w);",
            "        }",
            "    }",
            "    [Serializable]",
            "    public class ReferenceBoolParam { public bool param; }",
            "    [Serializable]",
            "    public class ReferenceIntParam { public int param; }",
            "}",
        ]
    )

    # Emit Sekai.Core.Live Timeline Clips, Behaviours, and Tracks
    lines.extend(["", "namespace Sekai.Core.Live", "{"])
    lut_beh = _find_type(types_map, "Sekai.Core.Live.LutBehaviour")
    lines.append(f"    // Generated from {lut_beh['full_name']} (TypeDefIndex: {lut_beh['type_def_index']})")
    lines.append("    [Serializable]")
    lines.append(f"    public class {lut_beh['name']}")
    lines.append("    {")
    for f in lut_beh["fields"]:
        if not f["is_static"] and not f["name"].startswith("<"):
            mapped = _map_unity_field_type(f["type"])
            if mapped:
                lines.append(f"        public {mapped} {f['name']}; // {f['offset']}")
    lines.append("    }")

    live_clip_track_pairs = [
        ("Sekai.Core.Live.CharacterOverrideClip", "Sekai.Core.Live.CharacterOverrideTrack", False),
        ("Sekai.Core.Live.WaterEyeClip", "Sekai.Core.Live.WaterEyeTrack", False),
        ("Sekai.Core.Live.CharacterPartsAmbientLightClip", "Sekai.Core.Live.CharacterPartsAmbientLightTrack", False),
        ("Sekai.Core.Live.LutClip", "Sekai.Core.Live.LutTrack", False),
        ("Sekai.Core.Live.VignetteClip", "Sekai.Core.Live.VignetteTrack", True),
        ("Sekai.Core.Live.LightOverlayClip", "Sekai.Core.Live.LightOverlayTrack", True),
        ("Sekai.Core.Live.LegacyBloomClip", "Sekai.Core.Live.LegacyBloomTrack", True),
        ("Sekai.Core.Live.SaturationClip", "Sekai.Core.Live.SaturationTrack", True),
        ("Sekai.Core.Live.SaturationBlurClip", "Sekai.Core.Live.SaturationBlurTrack", True),
        ("Sekai.Core.Live.SekaiDofClip", "Sekai.Core.Live.SekaiDofTrack", True),
        ("Sekai.Core.Live.FadeOutClip", "Sekai.Core.Live.FadeOutTrack", True),
        ("Sekai.Core.Live.MeshFlareParaClip", "Sekai.Core.Live.MeshFlareParaTrack", False),
        ("Sekai.Core.Live.ChromaticAberrationClip", "Sekai.Core.Live.ChromaticAberrationTrack", True),
        ("Sekai.Core.Live.DirectionalBlurClip", "Sekai.Core.Live.DirectionalBlurTrack", True),
        ("Sekai.Core.Live.ScreenDistortionClip", "Sekai.Core.Live.ScreenDistortionTrack", True),
        ("Sekai.Core.Live.SolarizationClip", "Sekai.Core.Live.SolarizationTrack", True),
        ("Sekai.Core.Live.IncidentLightClip", "Sekai.Core.Live.IncidentLightTrack", True),
        ("Sekai.Core.Live.MainCameraUvScrollClip", "Sekai.Core.Live.MainCameraUvScrollTrack", True),
        ("Sekai.Core.Live.LegacyDofClip", "Sekai.Core.Live.LegacyDofTrack", True),
        ("Sekai.Core.Live.CharacterReflectionColorBlendClip", "Sekai.Core.Live.CharacterReflectionColorBlendTrack", False),
    ]
    for clip_full, track_full, has_param_type in live_clip_track_pairs:
        c_t = _find_type(types_map, clip_full)
        t_t = _find_type(types_map, track_full)
        lines.append(f"    // Generated from {c_t['full_name']} (TypeDefIndex: {c_t['type_def_index']})")
        lines.append(f"    public class {c_t['name']} : PlayableAsset")
        lines.append("    {")
        for f in c_t["fields"]:
            if f["is_static"] or f["name"].startswith("<") or f["name"] == "_flags" or f["name"] == "_preset":
                continue
            mapped = _map_unity_field_type(f["type"])
            if mapped:
                lines.append(f"        public {mapped} {f['name']}; // {f['offset']}")
        lines.append("        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;")
        lines.append("    }")

        lines.append(f"    // Generated from {t_t['full_name']} (TypeDefIndex: {t_t['type_def_index']})")
        lines.append(f"    [TrackClipType(typeof({c_t['name']}))]")
        lines.append(f"    public class {t_t['name']} : TrackAsset")
        lines.append("    {")
        if has_param_type:
            lines.append("        public int m_ParamType; // PostEffectTrackBase.m_ParamType")
        for f in t_t["fields"]:
            if f["is_static"] or f["name"].startswith("<") or f["name"] == "playableDirector":
                continue
            mapped = _map_unity_field_type(f["type"])
            if mapped:
                lines.append(f"        public {mapped} {f['name']}; // {f['offset']}")
        lines.append("    }")
    lines.append("}")

    # Emit Sekai.LivePerformance CharacterShadow timeline types
    cs_beh = _find_type(types_map, "Sekai.LivePerformance.CharacterShadowBehaviour")
    cs_clip = _find_type(types_map, "Sekai.LivePerformance.CharacterShadowClip")
    cs_track = _find_type(types_map, "Sekai.LivePerformance.CharacterShadowTrack")
    cs_ltrack = _find_type(types_map, "Sekai.LivePerformance.CharacterShadowLightTrack")
    lines.extend(
        [
            "",
            "namespace Sekai.LivePerformance",
            "{",
            f"    // Generated from {cs_beh['full_name']} (TypeDefIndex: {cs_beh['type_def_index']})",
            "    [Serializable]",
            "    public class CharacterShadowBehaviour",
            "    {",
            "        [Serializable]",
            "        public class Data",
            "        {",
            "            public float width = 1f;",
            "            public float height = 1f;",
            "            public Color color = new Color(0f, 0f, 0f, 0.5f);",
            "            public Material material;",
            "            public bool isAdjustShadow;",
            "        }",
            "        public Data data;",
            "    }",
            f"    // Generated from {cs_clip['full_name']} (TypeDefIndex: {cs_clip['type_def_index']})",
            "    public class CharacterShadowClip : PlayableAsset",
            "    {",
            "        public CharacterShadowBehaviour template;",
            "        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner) => Playable.Null;",
            "    }",
            f"    // Generated from {cs_track['full_name']} (TypeDefIndex: {cs_track['type_def_index']})",
            "    [TrackClipType(typeof(CharacterShadowClip))]",
            "    public class CharacterShadowTrack : TrackAsset",
            "    {",
            "        public bool isAdjustShadowAlpha;",
            "    }",
            f"    // Generated from {cs_ltrack['full_name']} (TypeDefIndex: {cs_ltrack['type_def_index']})",
            "    public class CharacterShadowLightTrack : TrackAsset",
            "    {",
            "    }",
            "}",
        ]
    )

    lines.append("")
    return "\n".join(lines)


def _build_schema_snapshot(schema: dict[str, Any], cfg: GameConfig, timestamp: str) -> dict[str, Any]:
    types_map = schema["types"]
    target_names = cfg.raw.get("codegen", {}).get("target_types", [])
    target_records = {}
    for tname in sorted(target_names):
        t = _find_type(types_map, tname)
        target_records[t["full_name"]] = {
            "type_def_index": t["type_def_index"],
            "kind": t["kind"],
            "base_types": t["base_types"],
            "constants": t["constants"],
            "fields": [
                {
                    "name": f["name"],
                    "type": f["type"],
                    "offset": f["offset"],
                    "is_static": f["is_static"],
                }
                for f in t["fields"]
            ],
            "enum_members": t["enum_members"],
            "methods": [
                {
                    "name": m["name"],
                    "return_type": m["return_type"],
                    "params": m["params"],
                    "rva": m["rva"],
                }
                for m in t["methods"]
            ],
        }
    return {
        "generator_version": GENERATOR_VERSION,
        "source_dump_sha256": schema["source_dump_sha256"],
        "timestamp": timestamp,
        "game_id": cfg.game_id,
        "pinned_version": cfg.raw["client"]["pinned_version"],
        "pinned_data_version": cfg.raw["client"]["pinned_data_version"],
        "total_types_in_dump": schema["total_types_in_dump"],
        "extracted_type_count": schema["extracted_type_count"],
        "target_types": target_records,
    }


def run_codegen(
    schema: dict[str, Any],
    cfg: GameConfig,
    *,
    out_dir: Path | None = None,
    sync_unity: bool = True,
) -> dict[str, str]:
    """Generate deterministic Python, C#, and snapshot artifacts into `out_dir`."""
    dest = out_dir or cfg.generated_dir
    dest.mkdir(parents=True, exist_ok=True)
    timestamp = resolve_deterministic_timestamp(cfg)

    init_text = (
        "# AUTO-GENERATED FILE — DO NOT EDIT BY HAND\n"
        f"# Generator-Version: {GENERATOR_VERSION}\n"
        f"# Source-Dump-SHA256: {schema['source_dump_sha256']}\n"
        f"# Timestamp: {timestamp}\n"
    )
    py_text = _emit_python_types(schema, cfg, timestamp)
    cs_text = _emit_csharp_types(schema, cfg, timestamp)
    snapshot = _build_schema_snapshot(schema, cfg, timestamp)
    snap_text = json.dumps(snapshot, ensure_ascii=False, indent=2, sort_keys=True) + "\n"

    outputs = {
        "__init__.py": init_text,
        f"{cfg.game_id}_types.py": py_text,
        "PjskGeneratedTypes.cs": cs_text,
        "schema_snapshot.json": snap_text,
    }

    hashes: dict[str, str] = {}
    for rel_name, content in outputs.items():
        fpath = dest / rel_name
        fpath.write_text(content, encoding="utf-8", newline="\n")
        hashes[rel_name] = hashlib.sha256(content.encode("utf-8")).hexdigest()

    if sync_unity and dest.resolve() == cfg.generated_dir.resolve():
        unity_gen = cfg.root / "viewer" / "ProSekViewer" / "Assets" / "Scripts" / "Generated" / "PjskGeneratedTypes.cs"
        unity_gen.parent.mkdir(parents=True, exist_ok=True)
        unity_gen.write_text(cs_text, encoding="utf-8", newline="\n")

    return hashes
