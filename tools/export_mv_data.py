#!/usr/bin/env python3
"""Export downloaded `live_pv/mv_data/{id}` MonoBehaviours to JSON."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import load_game_config  # noqa: E402
from src.game.pjsekai import ManifestParser  # noqa: E402
import tools.pjsk_inspect as inspect_tool  # noqa: E402


def simplify(tree: dict) -> dict:
    characters = [
        {
            "id": info.get("id"),
            "headOptional": info.get("headOptional") or "",
            "headOptionalColorVariation": info.get("headOptionalColorVariation") or "",
            "face": info.get("face") or "",
            "body": info.get("body") or "",
            "colorVariation": info.get("colorVariation") or "",
            "prefabType": info.get("prefabType", 0),
            "isHeelOffset": int(bool(info.get("isHeelOffset"))),
            "useHairShadow": bool(info.get("useHairShadow")),
            "disinheritCharacterInfo": bool(info.get("disinheritCharacterInfo")),
            "isUseSpringBoneController": bool(info.get("isUseSpringBoneController")),
            "motionInfo": {
                "motionType": (info.get("motionInfo") or {}).get("motionType", 0),
                "uniqueCharacterIds": (info.get("motionInfo") or {}).get("uniqueCharacterIds") or [],
            },
            "musicItemInfos": [
                {"id": int(mi["id"]), "useNonDefaultShader": bool(mi.get("useNonDefaultShader"))}
                for mi in (info.get("musicItemInfos") or []) if isinstance(mi, dict) and mi.get("id")
            ],
            "defaultHeelOffset": info.get("defaultHeelOffset", 0.0),
            "isLoadInActive": bool(info.get("isLoadInActive", 0)),
            "isInsertCharacter": bool(info.get("isInsertCharacter", 0)),
            "musicItemIds": [
                int(mi["id"])
                for mi in (info.get("musicItemInfos") or [])
                if isinstance(mi, dict) and mi.get("id")
            ],
        }
        for info in (tree.get("characterInfos") or [])
    ]
    stage = tree.get("stageInfo") or {}
    camera = tree.get("cameraInfo") or {}
    deco_ids = [
        int(d.get("id") or 0) if isinstance(d, dict) else 0
        for d in (stage.get("stageDecorationInfos") or [])
    ]
    add_deco_ids = [
        int(d.get("id") or 0) if isinstance(d, dict) else 0
        for d in (stage.get("additionalStageDecorationInfos") or [])
    ]
    return {
        "version": 2,
        "id": tree.get("id"),
        "cutinInfo": {
            "ParentId": (tree.get("cutinInfo") or {}).get("ParentId", 0),
            "ChildIds": (tree.get("cutinInfo") or {}).get("ChildIds") or [],
        },
        "postEffectInfo": {
            "enableMeshFlarePara": bool((tree.get("postEffectInfo") or {}).get("enableMeshFlarePara")),
            "SaturationBlurType": (tree.get("postEffectInfo") or {}).get("SaturationBlurType", 0),
        },
        "inheritStage": bool(stage.get("inheritStage")),
        "enableWaterCaustics": bool(stage.get("enableWaterCaustics")),
        "enableEffectDistortion": bool(stage.get("enableEffectDistortion")),
        "enablePlanarReflectionSorting": bool(stage.get("enablePlanarReflectionSorting")),
        "additionalOverrideTextureMusicVideoIds": stage.get("additionalOverrideTextureMusicVideoIds") or [],
        "overrideAdditionalStageTexture": bool(stage.get("overrideAdditionalStageTexture")),
        "isRenderManyCharacter": bool(camera.get("isRenderManyCharacter")),
        "subCameraResolution": camera.get("subCameraResolution", 0),
        "propCameraFovType": camera.get("propCameraFovType", 0),
        "propCameraFixedFov": camera.get("propCameraFixedFov", 0.0),
        "name": tree.get("name"),
        "characters": characters,
        "stageId": stage.get("id", 0),
        "skipBaseStageLoad": bool(stage.get("skipBaseStageLoad", 0)),
        "overrideTexture": bool(stage.get("overrideTexture", 0)),
        "stageDecorationIds": deco_ids,
        "additionalStageDecorationIds": add_deco_ids,
        "penlightId": (stage.get("penlightInfo") or {}).get("id", 0),
        "enableLensFlare": bool(stage.get("enableLensFlare", 0)),
        "enableHeightFog": bool(stage.get("enableHeightFog", 0)),
        "enablePlanarReflection": bool(stage.get("enablePlanarReflection", 0)),
        "hasCameraDecoration": bool(camera.get("hasCameraDecoration", 0)),
        "useSubCamera": bool(camera.get("useSubCamera", 0)),
        "subCameraWidth": camera.get("subCameraCustomWidth", 0),
        "subCameraHeight": camera.get("subCameraCustomHeight", 0),
    }


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--id", type=int, default=None, help="export a single song id")
    args = ap.parse_args(argv)

    out_dir = cfg.resolve_path(cfg.raw["paths"]["mv_data_dir"])
    out_dir.mkdir(parents=True, exist_ok=True)
    tmpl = cfg.raw["bundles"]["templates"]["mv_data"]

    if args.id is not None:
        ids = [args.id]
    else:
        manifest_raw = cfg.store_root / cfg.raw["formats"]["manifest"]["filename"]
        if manifest_raw.is_file():
            bundle_names = ManifestParser(cfg).parse_bytes(manifest_raw.read_bytes(), source=manifest_raw).bundles.keys()
        else:
            manifest = json.loads(cfg.resolve_path(cfg.raw["paths"]["manifest_json"]).read_text(encoding="utf-8"))
            bundle_names = manifest.get("bundles", {}).keys()
        ids = sorted(
            int(name.rsplit("/", 1)[-1])
            for name in bundle_names
            if name.startswith("live_pv/mv_data/") and name.rsplit("/", 1)[-1].isdigit()
        )

    written = missing = errors = 0
    for song_id in ids:
        bundle = tmpl.format(music_id=song_id)
        try:
            _path, env = inspect_tool.load(bundle, cfg.store_root, cfg=cfg)
        except FileNotFoundError:
            missing += 1
            continue
        except Exception as exc:
            errors += 1
            print(f"ERROR [{bundle}]: {exc}", file=sys.stderr)
            continue

        try:
            records = (obj.read_typetree() for obj in env.objects if obj.type.name == "MonoBehaviour")
            matching = [r for r in records if r.get("id") == song_id and r.get("characterInfos")]
            if len(matching) != 1:
                raise ValueError(f"expected one matching setup; found {len(matching)}")
            data = simplify(matching[0])
        except Exception as exc:
            errors += 1
            print(f"WARN [{bundle}]: {exc}", file=sys.stderr)
            continue
        target = out_dir / f"{song_id:04d}.json"
        target.write_text(json.dumps(data, ensure_ascii=False, indent=1), encoding="utf-8")
        written += 1

    print(f"wrote={written} missing={missing} errors={errors}")
    return 0 if errors == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
