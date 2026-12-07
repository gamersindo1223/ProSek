#!/usr/bin/env python3
"""Read memory from a root-accessible Android process over adb.

Used to lift runtime-only constants (AES keys, static field arrays) out of the
running game when they are not present in any on-disk file.

    devmem.py read <pid> <hex_addr> <length>
    devmem.py walk <pid> <hex_addr> <count>     # follow pointer chain

Requires `su` on the device (the game runs as a different uid).
"""

from __future__ import annotations

import argparse
import os
import struct
import subprocess
import sys

SERIAL = os.environ.get("PJSK_SERIAL", "127.0.0.1:16384")
PAGE = 4096


def _adb(args: list[str], binary: bool = True) -> bytes:
    env = dict(os.environ, MSYS_NO_PATHCONV="1")
    proc = subprocess.run(
        ["adb", "-s", SERIAL, *args],
        capture_output=True,
        env=env,
        check=False,
    )
    if proc.returncode != 0:
        raise RuntimeError(proc.stderr.decode("utf-8", "replace").strip())
    return proc.stdout if binary else proc.stdout.decode("utf-8", "replace")


def read_mem(pid: int, addr: int, length: int) -> bytes:
    """Read `length` bytes at `addr` from /proc/<pid>/mem."""
    if length <= 0:
        return b""
    start_page = addr // PAGE
    end_page = (addr + length - 1) // PAGE
    count = end_page - start_page + 1
    out = _adb(
        [
            "exec-out",
            f"su -c 'dd if=/proc/{pid}/mem bs={PAGE} skip={start_page} count={count} 2>/dev/null'",
        ]
    )
    if len(out) < length + (addr % PAGE):
        raise RuntimeError(
            f"short read at {addr:#x}: wanted {length} bytes, got {len(out)}"
        )
    off = addr % PAGE
    return out[off : off + length]


def u64(pid: int, addr: int) -> int:
    return struct.unpack("<Q", read_mem(pid, addr, 8))[0]


def u32(pid: int, addr: int) -> int:
    return struct.unpack("<I", read_mem(pid, addr, 4))[0]


def il2cpp_array(pid: int, addr: int) -> bytes:
    """Decode an Il2CppArray<byte>: length at +0x18, elements at +0x20."""
    if addr == 0:
        return b""
    length = u64(pid, addr + 0x18)
    if length == 0 or length > 1 << 20:
        raise RuntimeError(f"implausible array length {length} at {addr:#x}")
    return read_mem(pid, addr + 0x20, length)


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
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
        data = read_mem(args.pid, int(args.addr, 0), args.length)
        for i in range(0, len(data), 16):
            chunk = data[i : i + 16]
            hexpart = " ".join(f"{b:02x}" for b in chunk)
            text = "".join(chr(b) if 32 <= b < 127 else "." for b in chunk)
            print(f"{int(args.addr, 0) + i:016x}  {hexpart:<47}  {text}")
        return 0

    if args.cmd == "walk":
        addr = int(args.addr, 0)
        for _ in range(args.count):
            val = u64(args.pid, addr)
            print(f"[{addr:#x}] = {val:#x}")
            addr = val
        return 0

    return 2


if __name__ == "__main__":
    sys.exit(main())
