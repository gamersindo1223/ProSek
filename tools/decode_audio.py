#!/usr/bin/env python3
"""Decode CRI ACB music bundles into Ogg Vorbis / WAV via config-resolved tools."""

from __future__ import annotations

import argparse
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import warnings
from pathlib import Path

warnings.filterwarnings("ignore")

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import BundleContainerCodec, CriAcbParser, resolve_store_file  # noqa: E402


def _resolve_tool(cfg: GameConfig, env_name: str, fallback_rel: str | None, binary_name: str) -> str:
    configured = cfg.env_get(env_name)
    if configured:
        cand = cfg.resolve_path(configured)
        if cand.is_file():
            return str(cand)
        return configured
    if fallback_rel:
        rel = cfg.resolve_path(fallback_rel)
        if rel.is_file():
            return str(rel)
    found = shutil.which(binary_name)
    if found:
        return found
    raise FileNotFoundError(f"Tool {binary_name!r} not found; set {env_name} in .env or add to PATH")


def extract_acb_bytes(bundle_name: str, cfg: GameConfig) -> bytes:
    import UnityPy

    UnityPy.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])
    bpath = resolve_store_file(bundle_name, cfg)
    dec = BundleContainerCodec(cfg).decrypt_bytes(bpath.read_bytes(), source=bpath)
    env = UnityPy.load(io.BytesIO(dec))
    for obj in env.objects:
        if obj.type.name != "TextAsset":
            continue
        tree = obj.read_typetree()
        text = tree.get("m_Script") or ""
        raw = text.encode("utf-8", "surrogateescape") if isinstance(text, str) else bytes(text)
        CriAcbParser(cfg).parse_acb_bytes(raw, source=bpath)
        return raw
    raise ValueError(f"No ACB TextAsset found in bundle {bundle_name!r} ({bpath})")


def decode_acb_to_wav(acb_bytes: bytes, wav_out: Path, cfg: GameConfig) -> None:
    vgmstream = _resolve_tool(cfg, "PROSEK_VGMSTREAM", "tools/bin/vgmstream/vgmstream-cli.exe", "vgmstream-cli")
    with tempfile.TemporaryDirectory() as tmp:
        acb_path = Path(tmp) / "cue.acb"
        acb_path.write_bytes(acb_bytes)
        wav_out.parent.mkdir(parents=True, exist_ok=True)
        res = subprocess.run([vgmstream, "-o", str(wav_out), str(acb_path)], capture_output=True, text=True, check=False)
        if res.returncode != 0 or not wav_out.is_file():
            raise RuntimeError(f"vgmstream failed (rc={res.returncode}): {(res.stderr or res.stdout)[-240:]}")


def decode_one(bundle_suffix: str, cfg: GameConfig, *, force: bool = False) -> tuple[str, int]:
    tmpl = cfg.raw["bundles"]["templates"]["music_long"]
    ext = cfg.raw["formats"]["audio"]["stream_extension"]
    bundle_name = tmpl.format(assetbundle_name=bundle_suffix)
    target = cfg.store_root / "audio" / f"{bundle_suffix}{ext}"
    if target.is_file() and not force:
        return "cached", target.stat().st_size

    ffmpeg = _resolve_tool(cfg, "PROSEK_FFMPEG", None, "ffmpeg")
    raw_acb = extract_acb_bytes(bundle_name, cfg)
    with tempfile.TemporaryDirectory() as tmp:
        wav_path = Path(tmp) / "decoded.wav"
        decode_acb_to_wav(raw_acb, wav_path, cfg)
        target.parent.mkdir(parents=True, exist_ok=True)
        proc = subprocess.run(
            [ffmpeg, "-y", "-loglevel", "error", "-i", str(wav_path), "-c:a", "libvorbis", "-q:a", "4", str(target)],
            capture_output=True,
            text=True,
            check=False,
        )
        if proc.returncode != 0 or not target.is_file():
            raise RuntimeError(f"ffmpeg failed (rc={proc.returncode}): {proc.stderr[-240:]}")
    return "ok", target.stat().st_size


def decode_bundle_to_wav_file(bundle_name: str, wav_out: Path, cfg: GameConfig, *, force: bool = False) -> tuple[str, int]:
    """Extract CRI ACB from an explicit bundle name and decode directly to PCM WAV."""
    if wav_out.is_file() and wav_out.stat().st_size > 1024 and not force:
        return "cached", wav_out.stat().st_size

    raw_acb = extract_acb_bytes(bundle_name, cfg)
    wav_out.parent.mkdir(parents=True, exist_ok=True)
    tmp_wav = wav_out.with_name(f"{wav_out.stem}.{os.getpid()}.tmp.wav")
    try:
        decode_acb_to_wav(raw_acb, tmp_wav, cfg)
        tmp_wav.replace(wav_out)
    finally:
        tmp_wav.unlink(missing_ok=True)
    return "ok", wav_out.stat().st_size


def decode_to_wav_file(bundle_suffix: str, wav_out: Path, cfg: GameConfig, *, force: bool = False) -> tuple[str, int]:
    """Extract CRI ACB from `music/long/` (or `music/short/`) and decode directly to PCM WAV."""
    if wav_out.is_file() and wav_out.stat().st_size > 1024 and not force:
        return "cached", wav_out.stat().st_size

    tmpl_long = cfg.raw["bundles"]["templates"]["music_long"]
    tmpl_short = cfg.raw["bundles"]["templates"]["music_short"]
    bundle_name = tmpl_long.format(assetbundle_name=bundle_suffix)
    if not resolve_store_file(bundle_name, cfg).is_file():
        bundle_name = tmpl_short.format(assetbundle_name=bundle_suffix)
    return decode_bundle_to_wav_file(bundle_name, wav_out, cfg, force=force)


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--id", type=int, default=None)
    ap.add_argument("--bundle-suffix", default=None, help="direct vocal assetbundleName such as 0001_01")
    ap.add_argument("--bundle-name", default=None, help="explicit logical bundle name such as music/long/0001_01 or sound/...")
    ap.add_argument("--wav-out", type=Path, default=None, help="decode directly to a WAV file (skips Ogg re-encode)")
    ap.add_argument("--playable", action="store_true")
    ap.add_argument("--all", action="store_true")
    ap.add_argument("--force", action="store_true")
    args = ap.parse_args(argv)

    if args.bundle_name:
        if args.wav_out is None:
            ap.error("--bundle-name requires --wav-out")
        status, size = decode_bundle_to_wav_file(args.bundle_name, args.wav_out, cfg, force=args.force)
        print(f"{args.bundle_name}: {status} ({size} bytes)")
        return 0

    if args.bundle_suffix:
        if args.wav_out is not None:
            status, size = decode_to_wav_file(args.bundle_suffix, args.wav_out, cfg, force=args.force)
        else:
            status, size = decode_one(args.bundle_suffix, cfg, force=args.force)
        print(f"{args.bundle_suffix}: {status} ({size} bytes)")
        return 0

    vocals_path = cfg.master_dir / "musicVocals.json"
    rows = json.loads(vocals_path.read_text(encoding="utf-8"))
    vocals: dict[int, str] = {}
    for row in rows:
        mid = row.get("musicId")
        bname = row.get("assetbundleName")
        if mid and bname and mid not in vocals:
            vocals[int(mid)] = str(bname)

    if args.id is not None:
        ids = [args.id]
    elif args.playable:
        manifest_doc = json.loads(cfg.resolve_path(cfg.raw["paths"]["manifest_json"]).read_text(encoding="utf-8"))
        ids = sorted(
            int(name.split("/")[2])
            for name in manifest_doc.get("bundles", {})
            if name.startswith("live_pv/timeline/") and name.endswith("/camera") and name.split("/")[2].isdigit()
        )
    else:
        ids = sorted(vocals)

    ok = skipped = failed = 0
    for song_id in ids:
        suffix = vocals.get(song_id)
        if not suffix:
            skipped += 1
            continue
        try:
            status, size = decode_one(suffix, cfg, force=args.force)
            ok += 1
            if status == "ok":
                print(f"  {song_id:4d} {suffix:<12s} {status} -> {size / 1048576.0:6.1f} MB")
        except FileNotFoundError as exc:
            skipped += 1
            print(f"  WARN {song_id:4d} {suffix:<12s} skipped ({exc})", file=sys.stderr)
        except Exception as exc:
            failed += 1
            print(f"  ERROR {song_id:4d} {suffix:<12s} {exc}", file=sys.stderr)

    print(f"decoded={ok} skipped={skipped} failed={failed}")
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
