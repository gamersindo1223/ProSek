"""Generate data-only Unity contracts for the viewer's manually sampled layers.

Run `python -m tools.codegen.viewer_contracts [--check]` after the core generator.
The supplied declarations stay local. Only field layouts and enum values are emitted;
the viewer owns evaluation, binding, physics and any defaults for newly created objects.
"""
from __future__ import annotations

import argparse
from collections import defaultdict
from pathlib import Path
import re
from textwrap import indent

from tools.re.dump_parser import parse_dump_cs

ROOT = Path(__file__).resolve().parents[2]
DUMP = ROOT / "dump_kit/dump.cs"
OUTPUT = ROOT / "viewer/ProSekViewer/Assets/Scripts/Generated/Viewer"
SPRING_ASSEMBLY = "ThirdParty.SpringBone"
ACTORS = """AccessoryActive CharacterDrawCameraSelect CharacterHeelOffsetOff CharacterHeightOverride
CharacterMeshOff CharacterReflectionOffAll CharacterReflectionOff CharacterWindVolume EyeFlipbook
MusicItemScaleOverride MusicItemUvScroll SpringBoneControl SpringBoneSlow SpringManagerActive""".split()
STAGE = """CutIn EnablePostEffectToCameraDecoration HeightFog StageObjDrawCameraSelect
StageSpecularActive TextUpdate TypeWriter WaterSurface""".split()
LEGACY = ["CharacterReflectionOffAll", "CharacterReflectionOff"]
LIVE = "Sekai.Core.Live"
OLD = "Sekai.LivePerformance"
SPRINGS = """AngleLimits SpringBone SpringBonePivot SpringManager SpringCapsuleCollider
SpringPanelCollider SpringSphereCollider""".split()
PENLIGHTS = "PenlightKey PenlightAnimationKey PenlightColor PenlightParameter".split()
# The dump parser represents nested types without their parent's namespace.
NESTED = {
    LIVE + ".CharacterMeshOffClip": "CharacterMeshOffClip.MeshOffState",
    "Sekai.SekaiSpringBone": "SekaiSpringBone.ColliderFlag",
    "Sekai.Live.PenlightParameter": "PenlightParameter.PenlightPatternFadePreset",
}
# The original generator already emits LiveMonitor with integer image fields.
IMAGE_TYPE = "LiveMonitor.ImageType"
SUPPORTED = set("""bool float int string Vector2 Vector3 Color Texture2D Transform Renderer
PlayableBehaviour ReferenceBoolParam ReferenceFloatBlend ReferenceColorBlend ReferenceIntParam
ReferenceVector2Blend ReferenceVector3Blend""".split())
# Both generic fog parameters serialize one integer named 'param'.
ALIASES = {f"ReferenceEnumParam<HeightFogEnums.{kind}>": "ReferenceIntParam"
           for kind in ("FogAxisMode", "FogLayersMode")}
DEFAULTS = {
    "SpringManager.simulationFrameRate": "60", "SpringManager.dynamicRatio": "1f",
    "SpringManager.enableCollision": "true", "SpringManager.enableLengthLimits": "true",
    "SpringManager.enableAngleLimits": "true", "CharacterHeightOverrideClip.height": "1.6f",
    "MusicItemScaleOverrideClip.scale": "1.6f", "MusicItemUvScrollClip.uvScale": "Vector2.one",
    "EyeFlipbookClip._rows": "1", "EyeFlipbookClip._columns": "1", "SpringBoneSlowClip.slowMotionScale": "1f",
}


def layout() -> dict[str, list[str]]:
    def pairs(ns, families):
        return [f"{ns}.{name}{suffix}" for name in families for suffix in ("Clip", "Track")]

    files = {
        "ActorCuesTimeline": [f"{LIVE}.{name}" for name in ("DisplayCameraLayerKinds", "SpringBoneControlMode",
                              "CharacterWindVolumeParams", "CharacterReflectionOffBehaviour")]
                             + pairs(LIVE, ACTORS) + [OLD + ".CharacterReflectionOffBehaviour"] + pairs(OLD, LEGACY),
        "StageCuesTimeline": [LIVE + ".TextOverwriteMode", LIVE + ".TextUpdateParamType"] + pairs(LIVE, STAGE),
        "MonitorEnums": [IMAGE_TYPE, "Sekai.Core.SubCameraResolution"],
        "WaterSurfaceController": ["Sekai.Rendering.WaterSurfaceController"],
        "StageObjDrawCameraSelectController": [LIVE + ".StageObjDrawCameraSelectController"],
        "SekaiSpringBone": ["Sekai.SekaiSpringBone"],
    }
    # Component files match the class name for Unity's MonoScript importer.
    files.update({name: ["Sekai.Live." + name] for name in PENLIGHTS})
    files.update({"SpringBone/" + name: ["UTJ." + name] for name in SPRINGS})
    return files


def serialized_fields(decl: dict) -> list[dict]:
    if decl["kind"] == "enum":
        return []  # value__ is the enum backing field, not another serialized parameter.
    return [f for f in decl["fields"] if not f["is_static"] and not f["is_readonly"]
            and "[NonSerialized]" not in f["attributes"]
            and (f["visibility"] == "public" or "[SerializeField]" in f["attributes"])]


def validate_assemblies(path: Path, types: dict) -> None:
    images = []
    with path.open(encoding="utf-8-sig") as source:
        for line in source:
            m = re.match(r"// Image \d+: (.+)\.dll - (\d+)", line)
            if not m:
                break
            images.append((int(m[2]), m[1]))
    images.sort(reverse=True)
    for name, decl in types.items():
        expected = SPRING_ASSEMBLY if name.startswith("UTJ.") else "Assembly-CSharp"
        found = next((asm for first, asm in images if first <= decl["type_def_index"]), None)
        if found != expected:
            raise ValueError(f"{name}: expected {expected}, found {found}; review Unity assembly definitions")


def identifier(name: str) -> str:
    if not re.fullmatch(r"[a-zA-Z_][a-zA-Z_0-9]*", name):
        raise ValueError(f"Unsupported identifier: {name!r}")
    return name


def enum_source(decl: dict, name: str) -> str:
    members = decl["enum_members"]
    if not members or any(type(item["value"]) is not int for item in members):
        raise ValueError(f"Expected integer members: {name}")
    flags = "[Flags]\n" if "[Flags]" in decl["attributes"] else ""
    body = ", ".join(f'{identifier(item["name"])} = {item["value"]}' for item in members)
    return f"{flags}public enum {identifier(name)} {{ {body} }}"


def declaration(key: str, types: dict, allowed: set[str]) -> str:
    decl = types[key]
    name = identifier(decl["name"] if key != IMAGE_TYPE else "LiveMonitorImageType")
    origin = f'// {key}, TypeDefIndex {decl["type_def_index"]}\n'
    if decl["kind"] == "enum":
        return origin + enum_source(decl, name)
    attrs = ["Preserve"]
    bases = decl["base_types"]
    parent = ""
    if name.endswith("Track"):
        clip = name[:-5] + "Clip"
        attr = f"TrackClipType(typeof({clip}))"
        if f"[{attr}]" not in decl["attributes"] or bases not in (["TrackAsset"], [f"CharacterTrackAsset<{clip}>"]):
            raise ValueError(f"Review track binding: {key}")
        parent = "TrackAsset"
        attrs += ["Serializable", attr]
        for binding in ("GameObject", "StageObjDrawCameraSelectController", "WaterSurfaceController"):
            if f"[TrackBindingType(typeof({binding}))]" in decl["attributes"]:
                if binding == "WaterSurfaceController":
                    binding = "Sekai.Rendering.WaterSurfaceController"
                attrs.append(f"TrackBindingType(typeof({binding}))")
    elif name.endswith("Clip"):
        if not bases or bases[0] not in {"CharacterClip", "ReferenceClipBase", "PlayableAsset"}:
            raise ValueError(f"Review clip base: {key}")
        parent = "StageCueClip" if name[:-4] in STAGE else "ActorCueClip"
    elif name == "CharacterReflectionOffBehaviour":
        parent = "PlayableBehaviour"
        attrs.append("Serializable")
    elif decl["kind"] == "struct" or key == "UTJ.AngleLimits":
        attrs.append("Serializable")
    elif bases in (["MonoBehaviour"], ["PenlightKey"], ["SpringBone"]):
        parent = "UTJ.SpringBone" if bases == ["SpringBone"] else bases[0]
    else:
        raise ValueError(f"Unsupported base: {key} {bases}")
    body, getters = [], []
    if key in NESTED:
        nested = types[NESTED[key]]
        body.append(f'// TypeDefIndex {nested["type_def_index"]}')
        body.append(enum_source(nested, NESTED[key].split(".")[-1]))
    for f in serialized_fields(decl):
        field = identifier(f["name"])
        kind = ALIASES.get(f["type"], f["type"])
        if kind.removesuffix("[]") not in allowed:
            raise ValueError(f"Unsupported field: {key}.{field}: {kind}")
        full = name + "." + field
        init = " = " + DEFAULTS[full] if full in DEFAULTS else ""
        modifier = "new " if full == "TextUpdateClip.duration" else ""
        body.append(f"public {modifier}{kind} {field}{init};")
        if parent == "ActorCueClip" and (field.startswith("_") or field in {"height", "state", "scale", "uvOffset", "uvScale"}):
            prop = field.lstrip("_")
            getters.append(f"public {kind} {prop[0].upper()}{prop[1:]} => {field};")
    suffix = " : " + parent if parent else ""
    signature = f'[{", ".join(attrs)}]\npublic {decl["kind"]} {name}{suffix}'
    if not body:
        return origin + signature + " { }"
    return origin + signature + "\n{\n" + indent("\n".join(body + getters), "    ") + "\n}"


def generate(dump: Path) -> tuple[dict[str, str], int, int]:
    files = layout()
    names = [k for group in files.values() for k in group] + list(NESTED.values())
    schema = parse_dump_cs(dump, target_types=names, include_all_game_types=False)
    digest = schema["source_dump_sha256"]
    core = (OUTPUT.parent / "PjskGeneratedTypes.cs").read_text(encoding="utf-8")
    if f"// Source-Dump-SHA256: {digest}" not in core:
        raise ValueError("Core and viewer declarations differ. Review and regenerate the core contracts first.")
    types = {name: schema["types"][name] for name in names}
    validate_assemblies(dump, types)
    allowed = SUPPORTED | {decl["name"] for decl in types.values()}
    outputs = {}
    for file, keys in files.items():
        usings = ["System", "UnityEngine", "UnityEngine.Scripting"]
        if file.endswith("Timeline"):
            usings += ["ProSek.Viewer", "Sekai.Timeline.Common", "UnityEngine.Playables", "UnityEngine.Timeline"]
        parts = ["// Generated by python -m tools.codegen.viewer_contracts. Do not edit.\n"
                 f"// Source-Dump-SHA256: {digest}\n" + "\n".join(f"using {u};" for u in usings)]
        groups = defaultdict(list)
        for key in keys:
            namespace = "Sekai.Core" if key == IMAGE_TYPE else key.rsplit(".", 1)[0]
            groups[namespace].append(declaration(key, types, allowed))
        for ns, decls in groups.items():
            parts.append("namespace " + ns + "\n{\n" + indent("\n\n".join(decls), "    ") + "\n}")
        outputs[file + ".cs"] = "\n\n".join(parts) + "\n"
    return outputs, len(types), sum(len(serialized_fields(t)) for t in types.values())


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dump", type=Path, default=DUMP)
    parser.add_argument("--check", action="store_true", help="Report differences without writing files")
    args = parser.parse_args()
    outputs, count, fields = generate(args.dump)
    changed = []
    for file, text in outputs.items():
        path = OUTPUT / file
        if path.exists() and path.read_text(encoding="utf-8") == text:
            continue
        changed.append(file)
        if not args.check:
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_bytes(text.encode("utf-8"))
    stale = sorted(p.relative_to(OUTPUT).as_posix() for p in OUTPUT.rglob("*.cs")
                   if p.relative_to(OUTPUT).as_posix() not in outputs)
    print(f"Viewer contracts: {count} types, {fields} serialized fields, {len(outputs)} files.")
    if changed:
        print("Outdated:" if args.check else "Regenerated:", ", ".join(changed))
    if stale:
        print("Unexpected files in generated directory (review manually):", ", ".join(stale))
    return int(bool(stale or (args.check and changed)))


if __name__ == "__main__":
    raise SystemExit(main())
