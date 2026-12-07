"""Assemble a minimal asset store for the viewer to push to a device.

The full mirrored cache is 26 GB, which is far too much to copy onto an emulator
just to watch one MV. This copies only the bundles a given song needs - stage,
camera timeline, character timeline, dancer models, MV data, decoded audio and
the catalogue - into `cache/device_store`, laid out exactly like the game's own
cache so the viewer resolves them the same way it does on desktop.

Usage:
    python tools/stage_device_store.py --ids 1
    python tools/stage_device_store.py --playable
"""
import argparse
import json
import shutil
import sys
from pathlib import Path

STORE = Path("cache/data")
OUT = Path("cache/device_store")
CATALOG = Path("viewer/ProSekViewer/Assets/StreamingAssets/prosek/songs.json")


def load_manifest():
    return json.load(open("catalog/bundle_manifest.json", encoding="utf-8"))["bundles"]


def copy_bundle(manifest, name, copied, total):
    entry = manifest.get(name)
    if entry is None:
        return 0
    source = STORE / entry["cacheDirectoryName"] / entry["cacheFileName"]
    if not source.is_file():
        return 0
    target = OUT / entry["cacheDirectoryName"] / entry["cacheFileName"]
    if target.is_file():
        return 0
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source, target)
    size = target.stat().st_size
    copied[0] += 1
    total[0] += size
    return size


def bundles_for_song(manifest, song):
    """Every bundle the viewer touches when it opens one MV."""
    names = [
        "live_pv/model/stage/%04d" % song["stageId"],
        "live_pv/mv_data/%04d" % song["id"],
        "live_pv/timeline/%04d/camera" % song["id"],
        "live_pv/timeline/%04d/character" % song["id"],
        "live_pv/model/characterv2/face/common",
    ]
    for character_id in song.get("mvCharacters") or []:
        prefix = "live_pv/model/characterv2/body/%d/" % character_id
        face_prefix = "live_pv/model/characterv2/face/%d/" % character_id
        for name in manifest:
            if name.startswith(prefix) or name.startswith(face_prefix):
                names.append(name)
    return names


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ids", type=int, nargs="*", default=None)
    ap.add_argument("--playable", action="store_true")
    ap.add_argument("--clean", action="store_true")
    args = ap.parse_args()

    if args.clean and OUT.exists():
        shutil.rmtree(OUT)
    OUT.mkdir(parents=True, exist_ok=True)

    manifest = load_manifest()
    songs = json.load(open(CATALOG, encoding="utf-8"))
    songs = songs["songs"] if isinstance(songs, dict) else songs

    if args.ids:
        wanted = [s for s in songs if s["id"] in set(args.ids)]
    elif args.playable:
        wanted = [s for s in songs if s.get("cameraCached")]
    else:
        print("pass --ids or --playable")
        return 2

    copied = [0]
    total = [0]
    audio_copied = 0
    for song in wanted:
        for name in bundles_for_song(manifest, song):
            copy_bundle(manifest, name, copied, total)
        for vocal in song.get("vocals") or []:
            suffix = vocal.get("assetbundleName")
            if not suffix:
                continue
            source = STORE / "audio" / ("%s.ogg" % suffix)
            target = OUT / "audio" / source.name
            if source.is_file() and not target.is_file():
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, target)
                audio_copied += 1
                total[0] += target.stat().st_size

    catalogue = OUT / "prosek" / "songs.json"
    catalogue.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(CATALOG, catalogue)

    print("songs staged: %d" % len(wanted))
    print("bundles copied: %d, audio files: %d" % (copied[0], audio_copied))
    print("total: %.1f MB -> %s" % (total[0] / 1048576.0, OUT))
    return 0


if __name__ == "__main__":
    sys.exit(main())
