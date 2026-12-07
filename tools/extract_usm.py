#!/usr/bin/env python3
"""Extract a Project Sekai 2D MV from its USM TextAsset into a playable MP4.

The game ships 2D MVs as `live/2dmode/{sekai_mv,original_mv}/{musicId}` bundles.
Each holds one TextAsset named `<musicId>.usm`: a CRI USM container whose
`@SFV` chunks carry MPEG-1/2 video frames with a 24-byte CRI frame header. The
elementary stream is recovered by concatenating the payloads after that header;
ffmpeg then transcodes it to H.264 MP4 for Unity's VideoPlayer.

    extract_usm.py live/2dmode/original_mv/0018
    extract_usm.py live/2dmode/sekai_mv/0006 --fps 30

Output defaults to cache/data/video/<musicId>_<variant>.mp4, inside the asset
store so a running viewer can find it through PjskStore.Root.
"""

from __future__ import annotations

import argparse
import hashlib
import io
import os
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(HERE))

import pjsk_bundle  # noqa: E402

FFMPEG = os.environ.get("PROSEK_FFMPEG", r"D:\coding-essentials\apps\ffmpeg\bin\ffmpeg.exe")
DATA = ROOT / "cache" / "data"
DEFAULT_OUT = DATA / "video"


def md5_hex(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def load_bundle(name: str, fallback: str = "2022.3.62f2"):
    import UnityPy
    UnityPy.config.FALLBACK_UNITY_VERSION = fallback
    path = DATA / md5_hex(name.rsplit("/", 1)[0] if "/" in name else "")[:4] / md5_hex(name)
    if not path.exists():
        raise FileNotFoundError(f"bundle '{name}' is not in {DATA}")
    return UnityPy.load(io.BytesIO(pjsk_bundle.decrypt_bytes(path.read_bytes())))


def usm_bytes(env) -> bytes:
    for obj in env.objects:
        if obj.type.name != "TextAsset":
            continue
        text = obj.read()
        if (text.m_Name or "").lower().endswith(".usm"):
            return text.m_Script.encode("utf-8", "surrogateescape")
    raise ValueError("bundle holds no .usm TextAsset")


def elementary_stream(usm: bytes) -> bytes:
    """Collect the MPEG frames from the @SFV chunks of a CRID container."""
    out = bytearray()
    pos = usm.find(b"CRID")
    if pos < 0:
        raise ValueError("not a CRID/USM file")
    header_size = struct.unpack_from(">I", usm, pos + 4)[0]
    pos += header_size
    while True:
        found = usm.find(b"@SFV", pos)
        if found < 0:
            break
        pos = found + 4
        size = struct.unpack_from(">I", usm, pos)[0]
        pos += 4
        if size < 24:
            continue
        payload = usm[pos:pos + size]
        pos += size
        # Stream-description chunks carry a table rather than a frame; real
        # frames begin with 00 00 01 followed by an MPEG start code.
        if payload[24:27] != b"\x00\x00\x01":
            continue
        code = payload[27]
        if code in (0xB3, 0xB8, 0x00, 0x01, 0x02, 0x03, 0xB2, 0xB5):
            out += payload[24:]
    if not out:
        raise ValueError("no MPEG frames found in @SFV chunks")
    return bytes(out)


def transcode(es: bytes, out: Path, fps: int) -> tuple[bool, str]:
    with tempfile.NamedTemporaryFile(suffix=".m2v", delete=False) as tmp:
        tmp.write(es)
        raw = Path(tmp.name)
    try:
        cmd = [FFMPEG, "-y", "-v", "error", "-f", "mpegvideo", "-r", str(fps),
               "-i", str(raw), "-c:v", "libx264", "-pix_fmt", "yuv420p",
               "-crf", "22", str(out)]
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=1800)
        return proc.returncode == 0, proc.stderr.strip()
    finally:
        raw.unlink(missing_ok=True)


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("bundles", nargs="+", help="live/2dmode/... bundle names")
    ap.add_argument("--out", type=Path, default=DEFAULT_OUT)
    ap.add_argument("--fps", type=int, default=30)
    args = ap.parse_args(argv)
    args.out.mkdir(parents=True, exist_ok=True)

    for name in args.bundles:
        try:
            env = load_bundle(name)
            es = elementary_stream(usm_bytes(env))
            parts = name.split("/")
            music = parts[-1]
            variant = parts[-2]
            dest = args.out / f"{music}_{variant}.mp4"
            ok, err = transcode(es, dest, args.fps)
            print(f"{'OK' if ok else 'FAIL'} {name} -> {dest} "
                  f"es={len(es)} mp4={dest.stat().st_size if dest.exists() else 0} {err}", flush=True)
        except Exception as e:  # noqa: BLE001 - report per-bundle failures
            print(f"FAIL {name}: {e}", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
