#!/usr/bin/env python3
"""Export compact viewer catalog (all 746 songs, 3D/2D/Orig MVs, stages, decorations, 3D areas) + manifest index."""

from __future__ import annotations

import argparse
import json
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import ManifestParser, resolve_store_file  # noqa: E402
from tools.export_wardrobe import export_wardrobe  # noqa: E402


def load_table(master_dir: Path, name: str) -> list:
    path = master_dir / f"{name}.json"
    if not path.is_file():
        return []
    return json.loads(path.read_text(encoding="utf-8"))


def is_cached_in_store(bundle_name: str, cfg: GameConfig) -> bool:
    if not bundle_name:
        return False
    if resolve_store_file(bundle_name, cfg).is_file():
        return True
    if cfg.desktop_store_root.is_dir() and resolve_store_file(bundle_name, cfg, store_root=cfg.desktop_store_root).is_file():
        return True
    return False


def export_manifest_index(cfg: GameConfig, out_dir: Path) -> tuple[int, int, list[str]]:
    """Write a compact manifest asset browser index (`manifest_index.json`) including `deps`."""
    manifest_raw = cfg.store_root / cfg.raw["formats"]["manifest"]["filename"]
    if not manifest_raw.is_file():
        return 0, 0, []
    info = ManifestParser(cfg).parse_bytes(manifest_raw.read_bytes(), source=manifest_raw)
    entries = []
    cached_count = 0
    cached_names: list[str] = []
    for name, el in sorted(info.bundles.items()):
        prefix = name.split("/", 1)[0] if "/" in name else "root"
        if name.startswith("live2d/model/"):
            asset_type = "live2d"
        elif name.startswith("live_pv/model/") or "/model/" in name or name.startswith(("area/", "area_sd/")):
            asset_type = "model"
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
        cached = is_cached_in_store(name, cfg)
        if cached:
            cached_count += 1
            cached_names.append(name)
        rec: dict = {
            "name": name,
            "type": asset_type,
            "category": el.category or prefix,
            "group": prefix,
            "size": el.fileSize,
            "cached": cached,
        }
        if el.dependencies:
            rec["deps"] = list(el.dependencies)
        entries.append(rec)

    dest = out_dir / "manifest_index.json"
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(
        json.dumps({"version": info.version, "count": len(entries), "bundles": entries}, ensure_ascii=False),
        encoding="utf-8",
    )
    return len(entries), cached_count, cached_names


def validate_setup(doc: dict, expected: int) -> None:
    """Reject mismatches before projecting a stage or including a local setup in the catalog."""
    def valid_id(value, minimum=1):
        return type(value) is int and minimum <= value <= 99_999_999

    if not isinstance(doc, dict) or not valid_id(doc.get("id")) or doc["id"] != expected:
        raise ValueError("wrong setup id")
    if doc.get("version", 1) not in (1, 2):
        raise ValueError("unsupported setup version")
    for key in ("skipBaseStageLoad", "inheritStage"):
        if type(doc.get(key, False)) is not bool:
            raise ValueError("invalid stage flag")
    if not valid_id(doc.get("stageId"), 0 if doc.get("skipBaseStageLoad") or doc.get("inheritStage") else 1):
        raise ValueError("invalid stage")
    for key in ("stageDecorationIds", "additionalStageDecorationIds"):
        ids = doc.get(key, [])
        if not isinstance(ids, list) or len(ids) > 128 or not all(valid_id(i, 0) for i in ids):
            raise ValueError("invalid decoration list")
    group = doc.get("cutinInfo", {})
    if not isinstance(group, dict):
        raise ValueError("invalid cut-in group")
    parent, children = group.get("ParentId", 0), group.get("ChildIds", [])
    if (not valid_id(parent, 0) or not isinstance(children, list) or len(children) > 128
            or not all(valid_id(child) and child != expected for child in children)
            or len(set(children)) != len(children) or (parent == expected and not children)):
        raise ValueError("invalid cut-in links")
    actors = doc.get("characters")
    if not isinstance(actors, list) or not 0 < len(actors) <= 128 or not all(
        isinstance(a, dict) and valid_id(a.get("id")) for a in actors
    ) or all(a.get("isInsertCharacter") for a in actors):
        raise ValueError("invalid principal cast")
    json.dumps(doc, allow_nan=False)


def _load_mv_data_docs(cfg: GameConfig) -> dict[int, dict]:
    """Read exported `catalog/mv_data/*.json` files to resolve authoritative MV metadata per musicId."""
    docs: dict[int, dict] = {}
    mv_dir = cfg.resolve_path(cfg.raw["paths"]["mv_data_dir"])
    if not mv_dir.is_dir():
        return docs
    for p in sorted(mv_dir.glob("*.json")):
        if not p.stem.isdecimal() or len(p.stem) > 8 or p.stem != f"{int(p.stem):04d}":
            continue
        try:
            if p.stat().st_size > 256 * 1024:
                raise ValueError("oversize setup")
            doc = json.loads(p.read_text(encoding="utf-8-sig"))
            validate_setup(doc, int(p.stem))
            docs[int(p.stem)] = doc
        except (OSError, ValueError, TypeError, RecursionError) as exc:
            print(f"Skipping {p.name}: {exc}", file=sys.stderr)
    return docs


def _load_character_units(master_dir: Path) -> list[dict]:
    """Flatten `gameCharacterUnits.json` (paged by unit bucket) into [{id, gameCharacterId, unit}]."""
    raw = load_table(master_dir, "gameCharacterUnits")
    by_id: dict[int, dict] = {}
    for entry in raw:
        if isinstance(entry, dict) and "id" in entry and "gameCharacterId" in entry:
            by_id[int(entry["id"])] = {
                "id": int(entry["id"]),
                "gameCharacterId": int(entry["gameCharacterId"]),
                "unit": str(entry.get("unit") or ""),
            }
        elif isinstance(entry, dict):
            for val in entry.values():
                if isinstance(val, dict) and "id" in val and "gameCharacterId" in val:
                    by_id[int(val["id"])] = {
                        "id": int(val["id"]),
                        "gameCharacterId": int(val["gameCharacterId"]),
                        "unit": str(val.get("unit") or ""),
                    }
    return [by_id[k] for k in sorted(by_id)]


def _load_music_categories(master_dir: Path) -> dict[int, set[str]]:
    by_music: dict[int, set[str]] = {}
    for row in load_table(master_dir, "musicCategories"):
        if not isinstance(row, dict):
            continue
        mid = row.get("musicId")
        cname = row.get("musicCategoryName")
        if mid and cname:
            by_music.setdefault(int(mid), set()).add(str(cname))
    return by_music


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    default_out = cfg.resolve_path(cfg.raw["paths"]["viewer_data_json"])

    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--out", default=str(default_out))
    ap.add_argument("--no-mirror", action="store_true", help="Do not update the desktop store")
    args = ap.parse_args(argv)

    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    manifest_cnt, manifest_cached, cached_names = export_manifest_index(cfg, out_path.parent)
    cached_set = set(cached_names)

    tmpl = cfg.raw["bundles"]["templates"]
    master_dir = cfg.master_dir
    mv_docs = _load_mv_data_docs(cfg)
    music_cats = _load_music_categories(master_dir)

    songs = load_table(master_dir, "musicAlls")
    characters = load_table(master_dir, "gameCharacters")
    character_units = _load_character_units(master_dir)
    stages_master = load_table(master_dir, "liveStages")
    vocals = load_table(master_dir, "musicVocals")

    vocals_by_music: dict[int, list] = {}
    for v in vocals:
        vocals_by_music.setdefault(v["musicId"], []).append(v)

    out_songs = []
    for row in songs:
        music = row.get("music") or {}
        artist_obj = row.get("musicArtist") or {}
        music_id = row.get("id") or music.get("id")
        if not music_id:
            continue
        mid = int(music_id)
        mv_chars = row.get("musicVideoCharacters") or []
        cats = music_cats.get(mid, set())
        mv_doc = mv_docs.get(mid) or {}
        mv_stage_id = int(mv_doc.get("stageId") or 0)
        stage_id = mv_stage_id or max(1, int(music.get("liveStageId") or 1))
        skip_base_stage = bool(mv_doc.get("skipBaseStageLoad", False))
        stage_decos = list(mv_doc.get("stageDecorationIds") or []) + list(mv_doc.get("additionalStageDecorationIds") or [])
        artist_name = (
            str(artist_obj.get("name") or "").strip()
            or str(music.get("composer") or "").strip()
            or str(music.get("lyricist") or "").strip()
        )
        filler_sec = float(music.get("fillerSec") if music.get("fillerSec") is not None else 6.0)
        stage_bundle = tmpl["stage"].format(stage_id=stage_id)
        camera_bundle = tmpl["timeline"].format(music_id=mid, kind="camera")
        character_bundle = tmpl["timeline"].format(music_id=mid, kind="character")
        mv_data_bundle = tmpl["mv_data"].format(music_id=mid)
        jacket = music.get("assetbundleName") or ""
        jacket_bundle = tmpl["jacket"].format(assetbundle_name=jacket) if jacket else ""
        sekai_mv_bundle = tmpl["live2d_mv"].format(variant="sekai_mv", music_id=mid)
        orig_mv_bundle = tmpl["live2d_mv"].format(variant="original_mv", music_id=mid)
        sekai_mv_cached = sekai_mv_bundle in cached_set or is_cached_in_store(sekai_mv_bundle, cfg)
        orig_mv_cached = orig_mv_bundle in cached_set or is_cached_in_store(orig_mv_bundle, cfg)
        song_vocals = [
            {
                "id": v.get("id"),
                "type": v.get("musicVocalType") or "",
                "assetbundleName": v.get("assetbundleName") or "",
            }
            for v in sorted(vocals_by_music.get(mid, []), key=lambda x: x.get("seq") or 0)
        ]
        audio_cached = any(
            (tmpl["music_long"].format(assetbundle_name=v["assetbundleName"]) in cached_set)
            or is_cached_in_store(tmpl["music_long"].format(assetbundle_name=v["assetbundleName"]), cfg)
            or (tmpl["music_short"].format(assetbundle_name=v["assetbundleName"]) in cached_set)
            or is_cached_in_store(tmpl["music_short"].format(assetbundle_name=v["assetbundleName"]), cfg)
            for v in song_vocals
            if v["assetbundleName"]
        )
        out_songs.append(
            {
                "id": mid,
                "title": music.get("title") or "",
                "artist": artist_name,
                "fillerSec": filler_sec,
                "pronunciation": music.get("pronunciation") or "",
                "dancerCount": music.get("dancerCount") or 0,
                "hasMv": bool(mv_chars) or ("mv" in cats),
                "has2dMv": ("mv_2d" in cats) or sekai_mv_cached,
                "hasOriginalMv": ("original" in cats) or orig_mv_cached,
                "mvCharacters": [c.get("gameCharacterUnitId") for c in mv_chars],
                "jacket": jacket,
                "jacketBundle": jacket_bundle,
                "jacketCached": jacket_bundle in cached_set if jacket_bundle else False,
                "cameraBundle": camera_bundle,
                "cameraCached": camera_bundle in cached_set or is_cached_in_store(camera_bundle, cfg),
                "characterBundle": character_bundle,
                "characterCached": character_bundle in cached_set or is_cached_in_store(character_bundle, cfg),
                "mvDataBundle": mv_data_bundle,
                "mvDataCached": mv_data_bundle in cached_set or is_cached_in_store(mv_data_bundle, cfg),
                "stageBundle": stage_bundle,
                "stageCached": skip_base_stage or stage_bundle in cached_set or is_cached_in_store(stage_bundle, cfg),
                "stageId": stage_id,
                "skipBaseStage": skip_base_stage,
                "stageDecorationIds": stage_decos,
                "sekaiMvBundle": sekai_mv_bundle,
                "sekaiMvCached": sekai_mv_cached,
                "originalMvBundle": orig_mv_bundle,
                "originalMvCached": orig_mv_cached,
                "audioCached": audio_cached,
                "vocals": song_vocals,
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
            "height": float(c.get("height") or 160.0),
        }
        for c in characters
    ]

    # Build complete stage catalog from BOTH liveStages master table AND every cached live_pv/model/stage/* bundle
    stage_names_by_id = {int(s["id"]): str(s.get("name") or "") for s in stages_master if s.get("id")}
    stage_ids: set[int] = set(stage_names_by_id.keys())
    for bname in cached_names:
        if bname.startswith("live_pv/model/stage/"):
            tail = bname.rsplit("/", 1)[-1]
            if tail.isdigit():
                stage_ids.add(int(tail))
    out_stages = []
    for sid in sorted(stage_ids):
        bname = tmpl["stage"].format(stage_id=sid)
        out_stages.append(
            {
                "id": sid,
                "name": stage_names_by_id.get(sid) or f"Stage {sid:04d}",
                "assetbundleName": f"{sid:04d}",
                "bundle": bname,
                "cached": bname in cached_set or is_cached_in_store(bname, cfg),
            }
        )

    # Export all cached stage decorations & 3D Sekai areas
    out_stage_decos = [
        {
            "id": bname.rsplit("/", 1)[-1],
            "name": f"Stage Decoration {bname.rsplit('/', 1)[-1]}",
            "bundle": bname,
            "cached": True,
        }
        for bname in sorted(n for n in cached_names if n.startswith("live_pv/model/stage_decoration/"))
    ]
    area_names_by_asset = {
        str(a.get("assetbundleName") or ""): str(a.get("name") or "")
        for a in load_table(master_dir, "areas")
        if isinstance(a, dict) and a.get("assetbundleName")
    }
    out_areas = []
    for bname in sorted(n for n in cached_names if n.startswith("area/")):
        tail = bname.split("/", 1)[1]
        out_areas.append(
            {
                "id": tail,
                "name": area_names_by_asset.get(tail) or tail,
                "bundle": bname,
                "cached": True,
            }
        )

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
                "cached": full_bundle in cached_set if full_bundle else False,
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
                "cached": bundle in cached_set,
            }
        )

    payload = {
        "source": f"{cfg.raw['game']['title']} ({cfg.raw['client']['pinned_data_version']})",
        "counts": {
            "songs": len(out_songs),
            "characters": len(out_chars),
            "stages": len(out_stages),
            "stageDecorations": len(out_stage_decos),
            "areas": len(out_areas),
            "cards": len(out_cards),
            "live2d": len(out_live2d),
        },
        "songs": out_songs,
        "setupRecords": [
            {"id": mid, "json": json.dumps(doc, ensure_ascii=False, separators=(",", ":"))}
            for mid, doc in sorted(mv_docs.items())
        ],
        "characters": out_chars,
        "characterUnits": character_units,
        "stages": out_stages,
        "stageDecorations": out_stage_decos,
        "areas": out_areas,
        "cards": out_cards,
        "live2d": out_live2d,
    }

    out_path.write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")

    wardrobe = export_wardrobe(master_dir, out_path.parent) if out_path.name == "songs.json" else None
    if not args.no_mirror and cfg.desktop_store_root.is_dir() and out_path.parent.resolve() != (cfg.desktop_store_root / "prosek").resolve():
        mirror_dir = cfg.desktop_store_root / "prosek"
        mirror_dir.mkdir(parents=True, exist_ok=True)
        shutil.copy2(out_path, mirror_dir / out_path.name)
        idx_file = out_path.parent / "manifest_index.json"
        if idx_file.is_file():
            shutil.copy2(idx_file, mirror_dir / idx_file.name)
        if wardrobe is not None:
            shutil.copy2(wardrobe, mirror_dir / wardrobe.name)

    mv3d_c = sum(1 for s in out_songs if s["hasMv"] and s["cameraCached"] and s["characterCached"] and s["stageCached"])
    mv2d_c = sum(1 for s in out_songs if s["sekaiMvCached"])
    orig_c = sum(1 for s in out_songs if s["originalMvCached"])
    aud_c = sum(1 for s in out_songs if s["audioCached"])
    print(
        f"wrote {out_path} ({out_path.stat().st_size} B): songs={len(out_songs)} "
        f"(3DMV={mv3d_c}, 2DMV={mv2d_c}, OrigMV={orig_c}, Audio={aud_c}), "
        f"stages={len(out_stages)}, decos={len(out_stage_decos)}, areas={len(out_areas)}, "
        f"manifest_index={manifest_cnt} (cached={manifest_cached})",
        file=sys.stderr,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
