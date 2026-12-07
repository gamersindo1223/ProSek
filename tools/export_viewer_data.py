#!/usr/bin/env python3
"""Export compact viewer catalog + manifest index into `StreamingAssets/prosek/`."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import ManifestParser  # noqa: E402


def load_table(master_dir: Path, name: str) -> list:
    path = master_dir / f"{name}.json"
    if not path.is_file():
        return []
    return json.loads(path.read_text(encoding="utf-8"))


def load_catalog(catalog_jsonl: Path) -> tuple[dict[str, int], int]:
    out: dict[str, int] = {}
    warnings = 0
    if not catalog_jsonl.is_file():
        return out, warnings
    for lineno, line in enumerate(catalog_jsonl.read_text(encoding="utf-8").splitlines(), 1):
        if not line.strip():
            continue
        try:
            rec = json.loads(line)
        except json.JSONDecodeError as exc:
            warnings += 1
            print(f"WARN [{catalog_jsonl}:{lineno}]: malformed JSONL line ({exc})", file=sys.stderr)
            continue
        if rec.get("name"):
            out[str(rec["name"])] = int(rec.get("size", 0))
    return out, warnings


def export_manifest_index(cfg: GameConfig, catalog: dict[str, int], out_dir: Path) -> int:
    """Write a compact manifest asset browser index (`manifest_index.json`) for lazy UI browsing."""
    manifest_raw = cfg.store_root / cfg.raw["formats"]["manifest"]["filename"]
    if not manifest_raw.is_file():
        return 0
    info = ManifestParser(cfg).parse_bytes(manifest_raw.read_bytes(), source=manifest_raw)
    entries = []
    for name, el in sorted(info.bundles.items()):
        prefix = name.split("/", 1)[0] if "/" in name else "root"
        # Classify asset type from bundle path & asset paths
        if name.startswith("live_pv/model/") or "/model/" in name:
            asset_type = "model"
        elif name.startswith("live2d/model/"):
            asset_type = "live2d"
        elif name.startswith(("music/long/", "music/short/", "sound/")):
            asset_type = "audio"
        elif "/timeline/" in name or "/motion/" in name:
            asset_type = "animation"
        elif name.startswith("live/2dmode/") or "/movie/" in name:
            asset_type = "video"
        elif name.startswith(("character/member", "music/jacket", "thumbnail/", "story/", "gacha/")):
            asset_type = "texture"
        elif name.startswith("shader/"):
            asset_type = "shader"
        else:
            asset_type = "bundle"
        entries.append(
            {
                "name": name,
                "type": asset_type,
                "category": el.category or prefix,
                "group": prefix,
                "size": el.fileSize,
                "cached": name in catalog,
            }
        )
    dest = out_dir / "manifest_index.json"
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(
        json.dumps({"version": info.version, "count": len(entries), "bundles": entries}, ensure_ascii=False),
        encoding="utf-8",
    )
    return len(entries)


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    default_out = cfg.resolve_path(cfg.raw["paths"]["viewer_data_json"])

    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--out", default=str(default_out))
    args = ap.parse_args(argv)

    tmpl = cfg.raw["bundles"]["templates"]
    catalog_jsonl = cfg.resolve_path(cfg.raw["paths"]["bundles_index_jsonl"])
    catalog, warnings = load_catalog(catalog_jsonl)
    master_dir = cfg.master_dir

    songs = load_table(master_dir, "musicAlls")
    characters = load_table(master_dir, "gameCharacters")
    stages = load_table(master_dir, "liveStages")
    vocals = load_table(master_dir, "musicVocals")

    vocals_by_music: dict[int, list] = {}
    for v in vocals:
        vocals_by_music.setdefault(v["musicId"], []).append(v)

    out_songs = []
    for row in songs:
        music = row.get("music") or {}
        music_id = row.get("id") or music.get("id")
        if not music_id:
            continue
        mv_chars = row.get("musicVideoCharacters") or []
        stage_id = int(music.get("liveStageId") or 1)
        stage_bundle = tmpl["stage"].format(stage_id=stage_id)
        camera_bundle = tmpl["timeline"].format(music_id=int(music_id), kind="camera")
        character_bundle = tmpl["timeline"].format(music_id=int(music_id), kind="character")
        mv_data_bundle = tmpl["mv_data"].format(music_id=int(music_id))
        jacket = music.get("assetbundleName") or ""
        jacket_bundle = tmpl["jacket"].format(assetbundle_name=jacket) if jacket else ""
        out_songs.append(
            {
                "id": music_id,
                "title": music.get("title") or "",
                "pronunciation": music.get("pronunciation") or "",
                "dancerCount": music.get("dancerCount") or 0,
                "hasMv": bool(mv_chars),
                "mvCharacters": [c.get("gameCharacterUnitId") for c in mv_chars],
                "jacket": jacket,
                "jacketBundle": jacket_bundle,
                "jacketCached": jacket_bundle in catalog if jacket_bundle else False,
                "cameraBundle": camera_bundle,
                "cameraCached": camera_bundle in catalog,
                "characterBundle": character_bundle,
                "characterCached": character_bundle in catalog,
                "mvDataBundle": mv_data_bundle,
                "mvDataCached": mv_data_bundle in catalog,
                "stageBundle": stage_bundle,
                "stageCached": stage_bundle in catalog,
                "stageId": stage_id,
                "vocals": [
                    {
                        "id": v.get("id"),
                        "type": v.get("musicVocalType"),
                        "assetbundleName": v.get("assetbundleName"),
                    }
                    for v in sorted(vocals_by_music.get(music_id, []), key=lambda x: x.get("seq") or 0)
                ],
            }
        )

    out_chars = [
        {
            "id": c["id"],
            "firstName": c.get("firstName") or "",
            "givenName": c.get("givenName") or "",
            "firstNameEnglish": c.get("firstNameEnglish") or "",
            "givenNameEnglish": c.get("givenNameEnglish") or "",
            "unit": c.get("unit") or "",
            "figure": c.get("figure") or "ladies",
        }
        for c in characters
    ]

    out_stages = [
        {"id": s["id"], "name": s.get("name") or "", "assetbundleName": s.get("assetbundleName") or ""}
        for s in stages
    ]

    out_cards = []
    for card in load_table(master_dir, "cards"):
        bundle_name = card.get("assetbundleName") or ""
        full_bundle = tmpl["card_member"].format(assetbundle_name=bundle_name) if bundle_name else ""
        out_cards.append(
            {
                "id": card.get("id"),
                "characterId": card.get("characterId"),
                "prefix": card.get("prefix") or "",
                "rarity": card.get("cardRarityType") or "",
                "attr": card.get("attr") or "",
                "assetbundleName": bundle_name,
                "bundle": full_bundle,
                "cached": full_bundle in catalog if full_bundle else False,
            }
        )

    costumes = []
    for page in load_table(master_dir, "costume2ds"):
        if isinstance(page, list):
            costumes.extend(page)
        elif isinstance(page, dict):
            costumes.append(page)
    char2d_by_id = {c["id"]: c for c in load_table(master_dir, "character2ds")}
    out_live2d = []
    for costume in costumes:
        asset_name = costume.get("live2dAssetbundleName") or ""
        if not asset_name:
            continue
        char2d = char2d_by_id.get(costume.get("character2dId")) or {}
        bundle = tmpl["live2d_model"].format(asset_name=asset_name)
        out_live2d.append(
            {
                "costumeId": costume.get("id"),
                "costumeGroupId": costume.get("costume2dGroupId"),
                "characterId": char2d.get("characterId") or 0,
                "assetName": asset_name,
                "bundle": bundle,
                "cached": bundle in catalog,
            }
        )

    payload = {
        "source": f"{cfg.raw['game']['title']} ({cfg.raw['client']['pinned_data_version']})",
        "counts": {
            "songs": len(out_songs),
            "characters": len(out_chars),
            "stages": len(out_stages),
            "cards": len(out_cards),
            "live2d": len(out_live2d),
        },
        "songs": out_songs,
        "characters": out_chars,
        "stages": out_stages,
        "cards": out_cards,
        "live2d": out_live2d,
    }

    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
    manifest_cnt = export_manifest_index(cfg, catalog, out_path.parent)
    print(
        f"wrote {out_path} ({out_path.stat().st_size} B), manifest_index={manifest_cnt} bundles, warnings={warnings}",
        file=sys.stderr,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
