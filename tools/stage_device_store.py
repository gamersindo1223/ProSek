#!/usr/bin/env python3
"""Assemble a minimal on-device asset store subset using config."""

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


def copy_bundle(manifest: dict, name: str, store: Path, out: Path, copied: list[int], total: list[int]) -> int:
    entry = manifest.get(name)
    if entry is None:
        return 0
    source = store / entry["cacheDirectoryName"] / entry["cacheFileName"]
    if not source.is_file():
        return 0
    target = out / entry["cacheDirectoryName"] / entry["cacheFileName"]
    if target.is_file():
        return 0
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source, target)
    size = target.stat().st_size
    copied[0] += 1
    total[0] += size
    return size


def bundles_for_song(manifest: dict, song: dict, cfg: GameConfig) -> list[str]:
    tmpl = cfg.raw["bundles"]["templates"]
    sid = int(song["id"])
    names = [
        tmpl["stage"].format(stage_id=int(song["stageId"])),
        tmpl["mv_data"].format(music_id=sid),
        tmpl["timeline"].format(music_id=sid, kind="camera"),
        tmpl["timeline"].format(music_id=sid, kind="character"),
        tmpl["character_face_common"],
    ]
    for character_id in song.get("mvCharacters") or []:
        body_prefix = f"live_pv/model/characterv2/body/{character_id}/"
        face_prefix = f"live_pv/model/characterv2/face/{character_id}/"
        for bname in manifest:
            if bname.startswith(body_prefix) or bname.startswith(face_prefix):
                names.append(bname)
    return names


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    out_dir = cfg.root / "cache" / "device_store"
    catalog_path = cfg.resolve_path(cfg.raw["paths"]["viewer_data_json"])

    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--ids", type=int, nargs="*", default=None)
    ap.add_argument("--playable", action="store_true")
    ap.add_argument("--clean", action="store_true")
    args = ap.parse_args(argv)

    if args.clean and out_dir.exists():
        shutil.rmtree(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    manifest = json.loads(cfg.resolve_path(cfg.raw["paths"]["manifest_json"]).read_text(encoding="utf-8"))["bundles"]
    songs_doc = json.loads(catalog_path.read_text(encoding="utf-8"))
    songs = songs_doc["songs"] if isinstance(songs_doc, dict) else songs_doc

    if args.ids:
        wanted = [s for s in songs if s["id"] in set(args.ids)]
    elif args.playable:
        wanted = [s for s in songs if s.get("cameraCached")]
    else:
        ap.error("pass --ids or --playable")

    copied = [0]
    total = [0]
    audio_copied = 0
    ext = cfg.raw["formats"]["audio"]["stream_extension"]
    for song in wanted:
        for bname in bundles_for_song(manifest, song, cfg):
            copy_bundle(manifest, bname, cfg.store_root, out_dir, copied, total)
        for vocal in song.get("vocals") or []:
            suffix = vocal.get("assetbundleName")
            if not suffix:
                continue
            source = cfg.store_root / "audio" / f"{suffix}{ext}"
            target = out_dir / "audio" / source.name
            if source.is_file() and not target.is_file():
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, target)
                audio_copied += 1
                total[0] += target.stat().st_size

    dest_cat = out_dir / "prosek" / "songs.json"
    dest_cat.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(catalog_path, dest_cat)
    print(f"songs={len(wanted)} bundles={copied[0]} audio={audio_copied} total_mb={total[0] / 1048576.0:.1f}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
