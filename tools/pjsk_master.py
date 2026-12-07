#!/usr/bin/env python3
"""Project Sekai master-data decryptor and table exporter (keys loaded from `.env`)."""

from __future__ import annotations

import argparse
import base64
import binascii
import json
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.game.pjsekai import MasterDataCodec  # noqa: E402


def decrypt_bytes(data: bytes) -> bytes:
    return MasterDataCodec().decrypt_bytes(data)


def encrypt_bytes(data: bytes) -> bytes:
    return MasterDataCodec().encrypt_bytes(data)


def decrypt_file(src: os.PathLike | str) -> bytes:
    src_p = Path(src)
    return MasterDataCodec().decrypt_bytes(src_p.read_bytes(), source=src_p)


def load_archive(path: os.PathLike | str) -> dict[str, list]:
    src_p = Path(path)
    return MasterDataCodec().decode_tables(src_p.read_bytes(), source=src_p)


def dump_tables(
    archive: os.PathLike | str,
    out_dir: os.PathLike | str,
    only: set[str] | None = None,
) -> dict[str, int]:
    tables = load_archive(archive)
    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    written: dict[str, int] = {}
    for name, rows in tables.items():
        if only and name not in only:
            continue
        safe = "".join(c if c.isalnum() or c in "._-" else "_" for c in name)
        dest = out / f"{safe}.json"
        dest.write_text(json.dumps(rows, ensure_ascii=False, indent=1), encoding="utf-8")
        written[name] = len(rows)
    return written


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    sub = ap.add_subparsers(dest="cmd", required=True)

    i = sub.add_parser("info", help="list tables and row counts")
    i.add_argument("archive")

    d = sub.add_parser("dump", help="write one JSON file per table")
    d.add_argument("archive")
    d.add_argument("out_dir")
    d.add_argument("--tables", default="", help="comma-separated subset")

    x = sub.add_parser("decrypt", help="decrypt one file to disk")
    x.add_argument("src")
    x.add_argument("dst")

    s = sub.add_parser("snippets", help="decrypt a snippets directory")
    s.add_argument("src_dir")
    s.add_argument("out_dir")

    args = ap.parse_args(argv)

    if args.cmd == "info":
        tables = load_archive(args.archive)
        total = 0
        for name in sorted(tables):
            cnt = len(tables[name])
            total += cnt
            print(f"{name:60s} {cnt:7d}")
        print(f"{'TOTAL':60s} {total:7d}  ({len(tables)} tables)")
        return 0

    if args.cmd == "dump":
        only = {t for t in args.tables.split(",") if t} or None
        written = dump_tables(args.archive, args.out_dir, only)
        for name in sorted(written):
            print(f"{name:60s} {written[name]:7d}")
        print(f"wrote {len(written)} tables to {args.out_dir}")
        return 0

    if args.cmd == "decrypt":
        plain = decrypt_file(args.src)
        dst_p = Path(args.dst)
        dst_p.parent.mkdir(parents=True, exist_ok=True)
        dst_p.write_bytes(plain)
        print(f"{args.src} -> {args.dst} ({len(plain)} bytes)")
        return 0

    if args.cmd == "snippets":
        src_root = Path(args.src_dir)
        out_root = Path(args.out_dir)
        out_root.mkdir(parents=True, exist_ok=True)
        warnings = 0
        for p in sorted(src_root.iterdir()):
            if not p.is_file():
                continue
            plain = decrypt_file(p)
            try:
                name = base64.b64decode(p.name, validate=True).decode("utf-8")
            except (binascii.Error, UnicodeDecodeError) as exc:
                warnings += 1
                print(f"WARN [{p.name}]: non-base64 snippet filename ({exc})", file=sys.stderr)
                name = p.name
            (out_root / f"{name}.bin").write_bytes(plain)
            print(f"{p.name} -> {name}.bin ({len(plain)} bytes)")
        print(f"completed with {warnings} filename warning(s)", file=sys.stderr)
        return 0

    return 2


if __name__ == "__main__":
    raise SystemExit(main())
