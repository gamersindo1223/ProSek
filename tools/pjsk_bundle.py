#!/usr/bin/env python3
"""Project Sekai asset bundle container CLI wrapper around `src.game.pjsekai`."""

from __future__ import annotations

import argparse
import io
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import load_game_config  # noqa: E402
from src.game.pjsekai import BundleContainerCodec  # noqa: E402


def decrypt_bytes(raw: bytes) -> bytes:
    return BundleContainerCodec().decrypt_bytes(raw)


def encrypt_bytes(payload: bytes) -> bytes:
    return BundleContainerCodec().encrypt_bytes(payload, obfuscate=True)


def parse_header(data: bytes) -> dict:
    return BundleContainerCodec().parse_unityfs_header(data)


def decrypt_file(src: os.PathLike | str, dst: os.PathLike | str) -> dict:
    codec = BundleContainerCodec()
    src_p = Path(src)
    dst_p = Path(dst)
    dst_p.parent.mkdir(parents=True, exist_ok=True)
    raw_size = src_p.stat().st_size
    buf = io.BytesIO()
    codec.stream_decrypt_file(src_p, buf)
    payload = buf.getvalue()
    dst_p.write_bytes(payload)
    info = codec.parse_unityfs_header(payload, source=src_p)
    info["file_size"] = raw_size
    info["payload_size"] = len(payload)
    return info


def _unitypy_list(stream_or_path: io.BytesIO | Path) -> None:
    import UnityPy

    cfg = load_game_config()
    UnityPy.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])
    env = UnityPy.load(stream_or_path)
    print(f"objects: {len(env.objects)}")
    for obj in env.objects[:50]:
        print(f"  {obj.type.name:24s} path_id={obj.path_id}")
    if len(env.objects) > 50:
        print(f"  ... {len(env.objects) - 50} more")


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    sub = ap.add_subparsers(dest="cmd", required=True)

    d = sub.add_parser("decrypt", help="decrypt one bundle")
    d.add_argument("src")
    d.add_argument("dst")

    i = sub.add_parser("info", help="print the decrypted UnityFS header")
    i.add_argument("src")

    b = sub.add_parser("batch", help="decrypt every file in a directory tree")
    b.add_argument("src_dir")
    b.add_argument("dst_dir")

    ls_p = sub.add_parser("list", help="decrypt in memory and list UnityPy objects")
    ls_p.add_argument("src")

    args = ap.parse_args(argv)
    codec = BundleContainerCodec()

    if args.cmd == "decrypt":
        info = decrypt_file(args.src, args.dst)
        for k, v in info.items():
            print(f"{k}: {v}")
        return 0

    if args.cmd == "info":
        src_p = Path(args.src)
        payload = codec.decrypt_bytes(src_p.read_bytes(), source=src_p)
        for k, v in codec.parse_unityfs_header(payload, source=src_p).items():
            print(f"{k}: {v}")
        return 0

    if args.cmd == "batch":
        src_root = Path(args.src_dir)
        dst_root = Path(args.dst_dir)
        files = [p for p in src_root.rglob("*") if p.is_file()]
        ok = bad = 0
        for p in files:
            rel = p.relative_to(src_root)
            try:
                decrypt_file(p, dst_root / rel)
                ok += 1
            except Exception as exc:
                bad += 1
                print(f"ERROR [{rel}]: {exc}", file=sys.stderr)
        print(f"decrypted {ok}, failed {bad}")
        return 0 if bad == 0 else 1

    if args.cmd == "list":
        src_p = Path(args.src)
        payload = codec.decrypt_bytes(src_p.read_bytes(), source=src_p)
        _unitypy_list(io.BytesIO(payload))
        return 0

    return 2


if __name__ == "__main__":
    raise SystemExit(main())
