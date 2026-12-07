#!/usr/bin/env python3
"""Project Sekai master-data decryptor and table exporter.

Encryption (reversed from `Sekai.MasterDataManager.Initialize`, RVA 0x62A3328):

    crypt = new FastAESCrypt(loaddummy, utildata, 128, CipherMode.CBC, PaddingMode.PKCS7)

`loaddummy` and `utildata` are `static readonly byte[]` fields of
MasterDataManager (offsets 0x0 and 0x8 in its static field block). They are not
present in any on-disk file, so they were lifted from the running process via
the class' static fields (see tools/devmem.py). Both are 16 ASCII bytes, which
is why the key size is 128.

The plaintext of the main archive is a single MessagePack map:
    { "<tableName>": [ {row}, ... ], ... }
and `version` is a small MessagePack map: {"DataVersion": "7.1.0.92"}.

Usage:
    pjsk_master.py info <archive>
    pjsk_master.py dump <archive> <out_dir> [--tables a,b,c]
    pjsk_master.py decrypt <src> <dst>
    pjsk_master.py snippets <snippet_dir> <out_dir>
"""

from __future__ import annotations

import argparse
import json
import os
import sys
from pathlib import Path

from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

# MasterDataManager.loaddummy / .utildata, recovered from process memory.
MASTER_KEY = bytes.fromhex("6d67667369324b584e506a4c69576556")
MASTER_IV = bytes.fromhex("32786b3269574e706a65774463694873")


def _cbc(key: bytes = MASTER_KEY, iv: bytes = MASTER_IV):
    return Cipher(algorithms.AES(key), modes.CBC(iv))


def decrypt_bytes(data: bytes) -> bytes:
    """AES-128-CBC decrypt and strip PKCS#7 padding."""
    if len(data) % 16:
        raise ValueError(f"ciphertext length {len(data)} is not a multiple of 16")
    dec = _cbc().decryptor()
    plain = dec.update(data) + dec.finalize()
    pad = plain[-1] if plain else 0
    if 1 <= pad <= 16 and plain.endswith(bytes([pad]) * pad):
        plain = plain[:-pad]
    return plain


def encrypt_bytes(data: bytes) -> bytes:
    """AES-128-CBC encrypt with PKCS#7 padding (inverse of decrypt_bytes)."""
    pad = 16 - (len(data) % 16)
    enc = _cbc().encryptor()
    return enc.update(data + bytes([pad]) * pad) + enc.finalize()


def decrypt_file(src: os.PathLike | str) -> bytes:
    return decrypt_bytes(Path(src).read_bytes())


def load_archive(path: os.PathLike | str) -> dict:
    """Decrypt and MessagePack-decode a master archive into {table: rows}.

    The wire format nests tables as maps keyed by row id
    (`{"cards": {"1": {...}, "2": {...}}}`), and some tables use composite
    array keys, so arrays must decode to tuples (hashable) rather than lists.
    """
    import msgpack

    plain = decrypt_file(path)
    obj = msgpack.unpackb(
        plain, raw=False, strict_map_key=False, use_list=False
    )
    if not isinstance(obj, dict):
        raise ValueError(f"expected a msgpack map, got {type(obj).__name__}")
    return obj


def _plain(value: object) -> object:
    """Recursively convert msgpack tuples into JSON-friendly lists."""
    if isinstance(value, tuple):
        return [_plain(v) for v in value]
    if isinstance(value, dict):
        return {str(k): _plain(v) for k, v in value.items()}
    return value


def _rows(table: object) -> list:
    """Normalise a table to a list of row dicts."""
    if isinstance(table, dict):
        # Row maps are keyed by id; keep a stable order.
        try:
            items = sorted(table.items(), key=lambda kv: (str(type(kv[0])), kv[0]))
        except TypeError:
            items = list(table.items())
        return [_plain(v) for _, v in items]
    if isinstance(table, tuple):
        return [_plain(v) for v in table]
    if table is None:
        return []
    return [_plain(table)]


def dump_tables(archive: os.PathLike | str, out_dir: os.PathLike | str, only: set[str] | None = None) -> dict:
    tables = load_archive(archive)
    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    written = {}
    for name, table in tables.items():
        if only and name not in only:
            continue
        rows = _rows(table)
        # Table names are already filesystem-safe, but keep it defensive.
        safe = "".join(c if c.isalnum() or c in "._-" else "_" for c in name)
        path = out / f"{safe}.json"
        path.write_text(json.dumps(rows, ensure_ascii=False, indent=1), encoding="utf-8")
        written[name] = len(rows)
    return written


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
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
            rows = _rows(tables[name])
            total += len(rows)
            print(f"{name:60s} {len(rows):7d}")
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
        Path(args.dst).parent.mkdir(parents=True, exist_ok=True)
        Path(args.dst).write_bytes(plain)
        print(f"{args.src} -> {args.dst} ({len(plain)} bytes)")
        return 0

    if args.cmd == "snippets":
        src_root = Path(args.src_dir)
        out_root = Path(args.out_dir)
        out_root.mkdir(parents=True, exist_ok=True)
        for p in sorted(src_root.iterdir()):
            if not p.is_file():
                continue
            plain = decrypt_file(p)
            # Snippet names are base64 of the logical cache name.
            try:
                import base64

                name = base64.b64decode(p.name).decode("utf-8")
            except Exception:  # noqa: BLE001 - fall back to the raw name
                name = p.name
            (out_root / f"{name}.bin").write_bytes(plain)
            print(f"{p.name} -> {name}.bin ({len(plain)} bytes)")
        return 0

    return 2


if __name__ == "__main__":
    sys.exit(main())
