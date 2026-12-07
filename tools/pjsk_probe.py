#!/usr/bin/env python3
"""Probe the on-device asset store for bundles by logical name.

The store layout was reversed as:

    data/<md5(dirname)[:4]>/<md5(bundleName)>

so existence of any bundle can be checked without a manifest. Folder listings
are cached per run to keep the adb round-trips down.

    pjsk_probe.py <name> [<name> ...]
    pjsk_probe.py --list <file>          # one name per line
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


def _shell(cmd: str) -> str:
    env = dict(os.environ, MSYS_NO_PATHCONV="1")
    proc = subprocess.run(
        ["adb", "-s", SERIAL, "shell", f"su -c '{cmd}'"],
        capture_output=True,
        env=env,
        stdin=subprocess.DEVNULL,
        check=False,
    )
    return proc.stdout.decode("utf-8", "replace").replace("\r", "")


def md5_hex(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def store_path(name: str) -> tuple[str, str]:
    """Return (folder, filename) for a logical bundle name."""
    dirname = name.rsplit("/", 1)[0] if "/" in name else ""
    return md5_hex(dirname)[:4], md5_hex(name)


class Store:
    def __init__(self) -> None:
        self._folders: dict[str, set[str] | None] = {}

    def folder(self, name: str) -> set[str] | None:
        if name not in self._folders:
            out = _shell(f"ls {STORE}/{name}")
            if "No such file" in out or "Permission denied" in out:
                self._folders[name] = None
            else:
                self._folders[name] = {
                    line.strip() for line in out.splitlines() if line.strip()
                }
        return self._folders[name]

    def size(self, name: str) -> int | None:
        folder, filename = store_path(name)
        entries = self.folder(folder)
        if entries is None or filename not in entries:
            return None
        out = _shell(f"ls -l {STORE}/{folder}/{filename}")
        parts = out.split()
        # toybox ls -l: perms links owner group size date time name
        for i, part in enumerate(parts):
            if part.isdigit() and i >= 3:
                return int(part)
        return -1


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("names", nargs="*")
    ap.add_argument("--list", dest="listfile")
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

    store = Store()
    found = 0
    for name in names:
        size = store.size(name)
        if size is None:
            print(f"MISSING  {name}")
        else:
            found += 1
            print(f"{size:>10d}  {name}")
    print(f"-- {found}/{len(names)} present", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
