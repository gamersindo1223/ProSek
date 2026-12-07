#!/usr/bin/env python3
"""Probe the on-device asset store for bundles by logical name using config."""

from __future__ import annotations

import argparse
import os
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import resolve_store_relpath  # noqa: E402


class DeviceStoreProbe:
    def __init__(self, cfg: GameConfig) -> None:
        self.cfg = cfg
        self.serial = cfg.env_get("PROSEK_ADB_SERIAL")
        pkg = cfg.raw["game"]["package_id"]
        sub = cfg.raw["paths"]["device_game_store_subdir"]
        self.remote_root = f"/sdcard/Android/data/{pkg}/{sub}"
        self._folders: dict[str, set[str] | None] = {}

    def _shell(self, cmd: str) -> str:
        env = dict(os.environ, MSYS_NO_PATHCONV="1")
        adb_cmd = ["adb", *(["-s", self.serial] if self.serial else []), "shell", f"su -c '{cmd}'"]
        proc = subprocess.run(adb_cmd, capture_output=True, env=env, stdin=subprocess.DEVNULL, check=False)
        return proc.stdout.decode("utf-8", "replace").replace("\r", "")

    def folder(self, name: str) -> set[str] | None:
        if name not in self._folders:
            out = self._shell(f"ls {self.remote_root}/{name}")
            if "No such file" in out or "Permission denied" in out:
                self._folders[name] = None
            else:
                self._folders[name] = {line.strip() for line in out.splitlines() if line.strip()}
        return self._folders[name]

    def size(self, bundle_name: str) -> int | None:
        folder, filename = resolve_store_relpath(bundle_name, self.cfg)
        entries = self.folder(folder)
        if entries is None or filename not in entries:
            return None
        out = self._shell(f"ls -l {self.remote_root}/{folder}/{filename}")
        for idx, part in enumerate(out.split()):
            if part.isdigit() and idx >= 3:
                return int(part)
        return -1


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("names", nargs="*")
    ap.add_argument("--list", dest="listfile")
    args = ap.parse_args(argv)

    names = list(args.names)
    if args.listfile:
        names.extend(l.strip() for l in Path(args.listfile).read_text(encoding="utf-8").splitlines() if l.strip())
    if not names:
        ap.error("no names given")

    probe = DeviceStoreProbe(cfg)
    found = 0
    for name in names:
        sz = probe.size(name)
        if sz is None:
            print(f"MISSING  {name}")
        else:
            found += 1
            print(f"{sz:>10d}  {name}")
    print(f"-- {found}/{len(names)} present", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
