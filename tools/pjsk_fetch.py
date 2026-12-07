#!/usr/bin/env python3
"""Fetch bundles from the device asset store by logical name.

Writes into the same layout the bulk pull uses, so `cache/data` stays a plain
mirror of the device store:

    <out>/<md5(dirname)[:4]>/<md5(bundleName)>

    pjsk_fetch.py <name> [<name> ...]
    pjsk_fetch.py --list <file> [--out DIR] [--force]
"""

from __future__ import annotations

import argparse
import hashlib
import os
import subprocess
import sys
from pathlib import Path

SERIAL = os.environ.get("PJSK_SERIAL", "127.0.0.1:16384")
STORE = "/sdcard/Android/data/com.sega.pjsekai/files/data"


def md5_hex(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def store_path(name: str) -> tuple[str, str]:
    dirname = name.rsplit("/", 1)[0] if "/" in name else ""
    return md5_hex(dirname)[:4], md5_hex(name)


def pull(remote: str, local: Path) -> bool:
    env = dict(os.environ, MSYS_NO_PATHCONV="1")
    local.parent.mkdir(parents=True, exist_ok=True)
    proc = subprocess.run(
        ["adb", "-s", SERIAL, "pull", remote, str(local)],
        capture_output=True,
        env=env,
        stdin=subprocess.DEVNULL,
        check=False,
    )
    return proc.returncode == 0 and local.exists()


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("names", nargs="*")
    ap.add_argument("--list", dest="listfile")
    ap.add_argument("--out", default="cache/data")
    ap.add_argument("--force", action="store_true", help="re-pull even if present")
    args = ap.parse_args(argv)

    names = list(args.names)
    if args.listfile:
        names += [
            line.strip()
            for line in Path(args.listfile).read_text(encoding="utf-8").splitlines()
            if line.strip()
        ]
    if not names:
        ap.error("no names given")

    out_root = Path(args.out)
    ok = 0
    for name in names:
        folder, filename = store_path(name)
        local = out_root / folder / filename
        if local.exists() and not args.force:
            ok += 1
            print(f"cached   {name} -> {local}")
            continue
        if pull(f"{STORE}/{folder}/{filename}", local):
            ok += 1
            print(f"pulled   {name} -> {local} ({local.stat().st_size} B)")
        else:
            print(f"FAILED   {name}")
    print(f"-- {ok}/{len(names)}", file=sys.stderr)
    return 0 if ok == len(names) else 1


if __name__ == "__main__":
    sys.exit(main())
