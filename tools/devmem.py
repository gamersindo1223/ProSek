#!/usr/bin/env python3
"""Read memory from a root-accessible Android process over adb using config."""

from __future__ import annotations

import argparse
import os
import struct
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import load_game_config  # noqa: E402

PAGE = 4096


def _adb(serial: str, args: list[str]) -> bytes:
    env = dict(os.environ, MSYS_NO_PATHCONV="1")
    cmd = ["adb", *(["-s", serial] if serial else []), *args]
    proc = subprocess.run(cmd, capture_output=True, env=env, check=False)
    if proc.returncode != 0:
        raise RuntimeError(proc.stderr.decode("utf-8", "replace").strip())
    return proc.stdout


def read_mem(serial: str, pid: int, addr: int, length: int) -> bytes:
    if length <= 0:
        return b""
    start_page = addr // PAGE
    end_page = (addr + length - 1) // PAGE
    count = end_page - start_page + 1
    out = _adb(serial, ["exec-out", f"su -c 'dd if=/proc/{pid}/mem bs={PAGE} skip={start_page} count={count}'"])
    if len(out) < length + (addr % PAGE):
        raise RuntimeError(f"short read at {addr:#x}: wanted {length} bytes, got {len(out)}")
    off = addr % PAGE
    return out[off : off + length]


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    serial = cfg.env_get("PROSEK_ADB_SERIAL")

    ap = argparse.ArgumentParser(description=__doc__)
    sub = ap.add_subparsers(dest="cmd", required=True)

    r = sub.add_parser("read", help="hexdump memory")
    r.add_argument("pid", type=int)
    r.add_argument("addr")
    r.add_argument("length", type=lambda s: int(s, 0))

    w = sub.add_parser("walk", help="follow a pointer chain")
    w.add_argument("pid", type=int)
    w.add_argument("addr")
    w.add_argument("count", type=int)

    args = ap.parse_args(argv)
    if args.cmd == "read":
        base = int(args.addr, 0)
        data = read_mem(serial, args.pid, base, args.length)
        for idx in range(0, len(data), 16):
            chunk = data[idx : idx + 16]
            hexpart = " ".join(f"{b:02x}" for b in chunk)
            text = "".join(chr(b) if 32 <= b < 127 else "." for b in chunk)
            print(f"{base + idx:016x}  {hexpart:<47}  {text}")
        return 0

    if args.cmd == "walk":
        addr = int(args.addr, 0)
        for _ in range(args.count):
            val = struct.unpack("<Q", read_mem(serial, args.pid, addr, 8))[0]
            print(f"[{addr:#x}] = {val:#x}")
            addr = val
        return 0
    return 2


if __name__ == "__main__":
    raise SystemExit(main())
