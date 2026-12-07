"""Decode the game's CRI ACB music into Ogg Vorbis the viewer can stream.

Song audio ships as a CRI ACB container (HCA codec) inside a TextAsset, which
neither Unity nor ffmpeg can read directly. vgmstream decodes the container to
WAV, ffmpeg re-encodes that to Ogg, and the result lands in the asset store where
the viewer loads it at runtime.

Usage:
    python tools/decode_audio.py --id 1          # one song
    python tools/decode_audio.py --playable      # every song with a camera timeline
    python tools/decode_audio.py --all           # every song on disk
"""
import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import pjsk_inspect as inspect  # noqa: E402

STORE = Path("cache/data")
OUT = STORE / "audio"
VGMSTREAM = Path("tools/bin/vgmstream/vgmstream-cli.exe")
FFMPEG = Path(r"D:\coding-essentials\apps\ffmpeg\bin\ffmpeg.exe")


def load_vocals():
    """musicId -> the vocal bundle suffix the game stores the song under."""
    rows = json.load(open("catalog/master/musicVocals.json", encoding="utf-8"))
    by_music = {}
    for row in rows:
        music_id = row.get("musicId")
        name = row.get("assetbundleName")
        if music_id and name and music_id not in by_music:
            by_music[music_id] = name
    return by_music


def playable_ids():
    doc = json.load(open("catalog/bundle_manifest.json", encoding="utf-8"))
    names = doc["bundles"]
    ids = set()
    for name in names:
        if name.startswith("live_pv/timeline/") and name.endswith("/camera"):
            tail = name[len("live_pv/timeline/"):-len("/camera")]
            if tail.isdigit():
                ids.add(int(tail))
    return sorted(ids)


def extract_acb(bundle_name, target):
    """Write the ACB TextAsset out of a music bundle."""
    _path, env = inspect.load(bundle_name, STORE)
    for obj in env.objects:
        if obj.type.name != "TextAsset":
            continue
        tree = obj.read_typetree()
        text = tree.get("m_Script") or ""
        raw = text.encode("utf-8", "surrogateescape") if isinstance(text, str) else text
        target.write_bytes(raw)
        return len(raw)
    return 0


def decode_one(bundle_suffix, force=False):
    bundle_name = "music/long/%s" % bundle_suffix
    target = OUT / ("%s.ogg" % bundle_suffix)
    if target.is_file() and not force:
        return "cached", target.stat().st_size

    with tempfile.TemporaryDirectory() as tmp:
        tmp_dir = Path(tmp)
        acb = tmp_dir / "song.acb"
        wav = tmp_dir / "song.wav"
        try:
            size = extract_acb(bundle_name, acb)
        except FileNotFoundError:
            return "missing bundle", 0
        if not size:
            return "no TextAsset", 0

        result = subprocess.run(
            [str(VGMSTREAM), "-o", str(wav), str(acb)],
            capture_output=True, text=True)
        if not wav.is_file():
            return "vgmstream failed: " + (result.stderr or result.stdout)[-160:], 0

        OUT.mkdir(parents=True, exist_ok=True)
        result = subprocess.run(
            [str(FFMPEG), "-y", "-loglevel", "error", "-i", str(wav),
             "-c:a", "libvorbis", "-q:a", "4", str(target)],
            capture_output=True, text=True)
        if not target.is_file():
            return "ffmpeg failed: " + (result.stderr or "")[-160:], 0
        return "ok", target.stat().st_size


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--id", type=int, default=None)
    ap.add_argument("--playable", action="store_true")
    ap.add_argument("--all", action="store_true")
    ap.add_argument("--force", action="store_true")
    args = ap.parse_args()

    vocals = load_vocals()
    if args.id is not None:
        ids = [args.id]
    elif args.playable:
        ids = playable_ids()
    else:
        ids = sorted(vocals)

    ok = skipped = failed = 0
    total_bytes = 0
    for song_id in ids:
        suffix = vocals.get(song_id)
        if not suffix:
            skipped += 1
            continue
        status, size = decode_one(suffix, args.force)
        if status in ("ok", "cached"):
            ok += 1
            total_bytes += size
            if status == "ok":
                print("  %4d %-12s %s -> %6.1f MB" % (song_id, suffix, status, size / 1048576.0))
        else:
            failed += 1
            print("  %4d %-12s %s" % (song_id, suffix, status))

    print("decoded %d, skipped %d, failed %d, %.1f MB total"
          % (ok, skipped, failed, total_bytes / 1048576.0))
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
