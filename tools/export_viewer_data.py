#!/usr/bin/env python3
"""Export the compact master data the viewer needs into StreamingAssets.

The full master dump is 219 MB and mostly irrelevant to the viewer, so this
writes a small JSON with just the songs, characters and stages the UI browses.
It also cross-checks each song's expected bundles against the catalog built by
index_bundles.py, so the UI can grey out content that is not cached locally.

    export_viewer_data.py [--out <path>]
"""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MASTER = ROOT / "catalog" / "master"
CATALOG = ROOT / "catalog" / "bundles.jsonl"
DEFAULT_OUT = ROOT / "viewer" / "ProSekViewer" / "Assets" / "StreamingAssets" / "prosek" / "songs.json"


def load_table(name: str) -> list:
    path = MASTER / f"{name}.json"
    if not path.exists():
        return []
    return json.loads(path.read_text(encoding="utf-8"))


def load_catalog() -> dict[str, int]:
    """Return bundle name -> size for everything in the store."""
    out: dict[str, int] = {}
    if not CATALOG.exists():
        return out
    for line in CATALOG.read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        try:
            rec = json.loads(line)
        except Exception:  # noqa: BLE001 - tolerate a truncated tail
            continue
        if rec.get("name"):
            out[rec["name"]] = rec.get("size", 0)
    return out


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", default=str(DEFAULT_OUT))
    args = ap.parse_args(argv)

    catalog = load_catalog()
    songs = load_table("musicAlls")
    characters = load_table("gameCharacters")
    stages = load_table("liveStages")
    vocals = load_table("musicVocals")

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
        # The stage each MV performs on is master data, not a constant: song 0001
        # uses stage 1, but the catalogue spans several arena layouts.
        stage_id = music.get("liveStageId") or 1
        stage_bundle = f"live_pv/model/stage/{stage_id:04d}"
        camera_bundle = f"live_pv/timeline/{music_id:04d}/camera"
        character_bundle = f"live_pv/timeline/{music_id:04d}/character"
        mv_data_bundle = f"live_pv/mv_data/{music_id:04d}"
        jacket = music.get("assetbundleName") or ""
        out_songs.append(
            {
                "id": music_id,
                "title": music.get("title") or "",
                "pronunciation": music.get("pronunciation") or "",
                "dancerCount": music.get("dancerCount") or 0,
                "hasMv": bool(mv_chars),
                "mvCharacters": [c.get("gameCharacterUnitId") for c in mv_chars],
                "jacket": jacket,
                "jacketBundle": f"music/jacket/{jacket}" if jacket else "",
                "jacketCached": f"music/jacket/{jacket}" in catalog if jacket else False,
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

    # Card art is what the game calls `character/member`; each card's bundle holds
    # the normal and the trained illustration, so the viewer can flip between them.
    out_cards = []
    for card in load_table("cards"):
        bundle_name = card.get("assetbundleName") or ""
        out_cards.append(
            {
                "id": card.get("id"),
                "characterId": card.get("characterId"),
                "prefix": card.get("prefix") or "",
                "rarity": card.get("cardRarityType") or "",
                "attr": card.get("attr") or "",
                "assetbundleName": bundle_name,
                "bundle": f"character/member/{bundle_name}" if bundle_name else "",
                "cached": f"character/member/{bundle_name}" in catalog if bundle_name else False,
            }
        )

    # Live2D models are addressed per 2D costume: costume2ds holds the
    # `live2dAssetbundleName`, character2ds maps the costume back to a game
    # character so the tab can show a readable name. costume2ds is dumped as
    # pages (a list of lists), unlike the flat tables above.
    costumes = []
    for page in load_table("costume2ds"):
        if isinstance(page, list):
            costumes.extend(page)
        elif isinstance(page, dict):
            costumes.append(page)
    char2d_by_id = {c["id"]: c for c in load_table("character2ds")}
    out_live2d = []
    for costume in costumes:
        asset_name = costume.get("live2dAssetbundleName") or ""
        if not asset_name:
            continue
        char2d = char2d_by_id.get(costume.get("character2dId")) or {}
        bundle = f"live2d/model/{asset_name}"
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
        "source": "Project Sekai master data (decrypted, v7.1.0.92)",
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

    mv = sum(1 for s in out_songs if s["hasMv"])
    cached_cam = sum(1 for s in out_songs if s["cameraCached"])
    print(f"wrote {out_path} ({out_path.stat().st_size} bytes)", file=sys.stderr)
    print(f"  songs={len(out_songs)} withMV={mv} cameraCached={cached_cam} "
          f"characters={len(out_chars)} stages={len(out_stages)}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
