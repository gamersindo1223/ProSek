#!/usr/bin/env python3
"""Project Sekai asset bundle container decryptor.

Container layout, verified against libil2cpp.so:

  CP.AssetBundleStream (RVA 0x622952C ctor / 0x62296F8 Read)
      virtual file = raw file[4:], first 128 bytes restored on read
  CP.InvertedBytesAB (RVA 0x5DC6EE0)
      eor x10, x10, #0xffffffffff   -> XOR 0xFF over the low 5 bytes of
      every aligned 8-byte group

So an on-disk bundle is:

  offset 0..3   : 4-byte container prefix (observed 10 00 00 00)
  offset 4..    : standard UnityFS file, with bytes [0,128) obfuscated:
                  for i in range(128): if i % 8 < 5: data[i] ^= 0xFF

Everything from virtual offset 128 onwards is untouched UnityFS content
(header padding, compressed blocks info, and the LZ4-compressed blocks).

Usage:
    pjsk_bundle.py decrypt <src> <dst>
    pjsk_bundle.py info <src>
    pjsk_bundle.py batch <src_dir> <dst_dir>
    pjsk_bundle.py list <src>          # decrypt in memory and list UnityPy objects

The decryptor never modifies the source file.
"""

from __future__ import annotations

import argparse
import io
import os
import struct
import sys
from pathlib import Path

PREFIX = b"\x10\x00\x00\x00"
HEADER_PROTECTED = 128
GROUP = 8
GROUP_XOR = 5  # bytes 0..4 of every 8-byte group are inverted

# The engine build the game shipped with (globalgamemanagers: 2022.3.62f2).
UNITY_VERSION = "2022.3.62f2"


def decrypt_bytes(raw: bytes) -> bytes:
    """Return the plain UnityFS payload for an on-disk ProSek bundle."""
    if raw.startswith(b"UnityFS\x00"):
        return raw  # already plain (e.g. unpacked by another tool)
    if len(raw) <= 4:
        return b""
    data = bytearray(raw[4:])
    n = min(HEADER_PROTECTED, len(data))
    for i in range(n):
        if i % GROUP < GROUP_XOR:
            data[i] ^= 0xFF
    return bytes(data)


def encrypt_bytes(payload: bytes) -> bytes:
    """Inverse of decrypt_bytes: wrap a plain UnityFS back into the container."""
    data = bytearray(payload)
    n = min(HEADER_PROTECTED, len(data))
    for i in range(n):
        if i % GROUP < GROUP_XOR:
            data[i] ^= 0xFF
    return PREFIX + bytes(data)


def _cstr(data: bytes, pos: int) -> tuple[str, int]:
    end = data.index(0, pos)
    return data[pos:end].decode("utf-8", "replace"), end + 1


def parse_header(data: bytes) -> dict:
    """Parse the UnityFS header of an already-decrypted payload."""
    if not data.startswith(b"UnityFS\x00"):
        raise ValueError("not a UnityFS payload (bad magic)")
    pos = 8
    version = struct.unpack_from(">I", data, pos)[0]
    pos += 4
    unity_version, pos = _cstr(data, pos)
    unity_revision, pos = _cstr(data, pos)
    size = struct.unpack_from(">q", data, pos)[0]
    pos += 8
    compressed_size, uncompressed_size, flags = struct.unpack_from(">III", data, pos)
    pos += 12
    info = {
        "version": version,
        "unity_version": unity_version,
        "unity_revision": unity_revision,
        "size": size,
        "blocks_info_compressed": compressed_size,
        "blocks_info_uncompressed": uncompressed_size,
        "flags": flags,
        "header_size": pos,
    }
    if version >= 7:
        pos = (pos + 15) & ~15
        info["blocks_info_offset"] = pos
    else:
        info["blocks_info_offset"] = pos
    return info


def decrypt_file(src: os.PathLike | str, dst: os.PathLike | str) -> dict:
    raw = Path(src).read_bytes()
    payload = decrypt_bytes(raw)
    Path(dst).parent.mkdir(parents=True, exist_ok=True)
    Path(dst).write_bytes(payload)
    info = parse_header(payload)
    info["file_size"] = len(raw)
    info["payload_size"] = len(payload)
    return info


def _unitypy_list(path: os.PathLike | str) -> None:
    import UnityPy  # imported lazily so the decryptor works without it

    # Bundles carry unity_version "5.x.x", which UnityPy cannot parse; the game
    # was built with 2022.3.62f2 and its serialized files match that layout.
    UnityPy.config.FALLBACK_UNITY_VERSION = UNITY_VERSION
    env = UnityPy.load(str(path))
    print(f"objects: {len(env.objects)}")
    for obj in env.objects[:50]:
        print(f"  {obj.type.name:24s} path_id={obj.path_id}")
    if len(env.objects) > 50:
        print(f"  ... {len(env.objects) - 50} more")


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)

    d = sub.add_parser("decrypt", help="decrypt one bundle")
    d.add_argument("src")
    d.add_argument("dst")

    i = sub.add_parser("info", help="print the decrypted UnityFS header")
    i.add_argument("src")

    b = sub.add_parser("batch", help="decrypt every file in a directory tree")
    b.add_argument("src_dir")
    b.add_argument("dst_dir")

    l = sub.add_parser("list", help="decrypt in memory and list UnityPy objects")
    l.add_argument("src")

    args = ap.parse_args(argv)

    if args.cmd == "decrypt":
        info = decrypt_file(args.src, args.dst)
        for k, v in info.items():
            print(f"{k}: {v}")
        return 0

    if args.cmd == "info":
        payload = decrypt_bytes(Path(args.src).read_bytes())
        for k, v in parse_header(payload).items():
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
            except Exception as exc:  # noqa: BLE001 - report and continue
                bad += 1
                print(f"FAIL {rel}: {exc}", file=sys.stderr)
        print(f"decrypted {ok}, failed {bad}")
        return 0 if bad == 0 else 1

    if args.cmd == "list":
        payload = decrypt_bytes(Path(args.src).read_bytes())
        _unitypy_list(io.BytesIO(payload))
        return 0

    return 2


if __name__ == "__main__":
    raise SystemExit(main())
