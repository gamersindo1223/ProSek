#!/usr/bin/env python3
"""Extract a Project Sekai 2D MV from its CRI USM TextAsset into H.264 MP4."""

from __future__ import annotations

import argparse
import io
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import BundleContainerCodec, CriUsmParser, resolve_store_file  # noqa: E402


def _ffmpeg_bin(cfg: GameConfig) -> str:
    override = cfg.env_get("PROSEK_FFMPEG")
    if override:
        return override
    found = shutil.which("ffmpeg")
    if not found:
        raise FileNotFoundError("ffmpeg not found; set PROSEK_FFMPEG in .env or add ffmpeg to PATH")
    return found


def extract_usm_from_bundle(bundle_name: str, cfg: GameConfig) -> bytes:
    import UnityPy

    UnityPy.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])
    path = resolve_store_file(bundle_name, cfg)
    dec = BundleContainerCodec(cfg).decrypt_bytes(path.read_bytes(), source=path)
    env = UnityPy.load(io.BytesIO(dec))
    for obj in env.objects:
        if obj.type.name != "TextAsset":
            continue
        text = obj.read()
        if (text.m_Name or "").lower().endswith(".usm"):
            return text.m_Script.encode("utf-8", "surrogateescape")
    raise ValueError(f"Bundle {bundle_name!r} ({path}) contains no .usm TextAsset")


def transcode_mpeg_es(es: bytes, out_mp4: Path, fps: int, cfg: GameConfig) -> None:
    ffmpeg = _ffmpeg_bin(cfg)
    with tempfile.NamedTemporaryFile(suffix=".m2v", delete=False) as tmp:
        tmp.write(es)
        raw = Path(tmp.name)
    try:
        out_mp4.parent.mkdir(parents=True, exist_ok=True)
        cmd = [
            ffmpeg, "-y", "-v", "error", "-f", "mpegvideo", "-r", str(fps),
            "-i", str(raw), "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "22", str(out_mp4),
        ]
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=1800, check=False)
        if proc.returncode != 0:
            raise RuntimeError(f"ffmpeg transcode failed: {proc.stderr.strip()}")
    finally:
        raw.unlink(missing_ok=True)


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    vcfg = cfg.raw["formats"]["video_2d_mv"]
    default_out = cfg.store_root / "video"

    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("bundles", nargs="+", help="2D MV bundle names")
    ap.add_argument("--out", type=Path, default=default_out)
    ap.add_argument("--fps", type=int, default=int(vcfg["default_fps"]))
    args = ap.parse_args(argv)

    parser = CriUsmParser(cfg)
    failures = 0
    for name in args.bundles:
        try:
            usm_raw = extract_usm_from_bundle(name, cfg)
            meta, es = parser.parse_usm(usm_raw, source=name)
            parts = name.split("/")
            ext = vcfg["output_extension"]
            dest = args.out / f"{parts[-1]}_{parts[-2]}{ext}"
            transcode_mpeg_es(es, dest, args.fps, cfg)
            print(f"OK {name} -> {dest} frames={meta['video_payload_chunks']} mp4={dest.stat().st_size}")
        except Exception as exc:
            failures += 1
            print(f"ERROR [{name}]: {exc}", file=sys.stderr)
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
