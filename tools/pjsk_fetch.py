#!/usr/bin/env python3
"""Fetch bundles from the device asset store by logical name using config."""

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


def _device_store_path(cfg: GameConfig) -> str:
    pkg = cfg.raw["game"]["package_id"]
    sub = cfg.raw["paths"]["device_game_store_subdir"]
    return f"/sdcard/Android/data/{pkg}/{sub}"


def pull(serial: str, remote: str, local: Path) -> bool:
    env = dict(os.environ, MSYS_NO_PATHCONV="1")
    local.parent.mkdir(parents=True, exist_ok=True)
    cmd = ["adb", *(["-s", serial] if serial else []), "pull", remote, str(local)]
    proc = subprocess.run(cmd, capture_output=True, env=env, stdin=subprocess.DEVNULL, check=False)
    return proc.returncode == 0 and local.is_file()


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("names", nargs="*")
    ap.add_argument("--list", dest="listfile")
    ap.add_argument("--out", type=Path, default=cfg.store_root)
    ap.add_argument("--force", action="store_true")
    args = ap.parse_args(argv)

    names = list(args.names)
    if args.listfile:
        names.extend(l.strip() for l in Path(args.listfile).read_text(encoding="utf-8").splitlines() if l.strip())
    if not names:
        ap.error("no bundle names given")

    serial = cfg.env_get("PROSEK_ADB_SERIAL")
    remote_store = _device_store_path(cfg)
    ok = 0
    for name in names:
        folder, filename = resolve_store_relpath(name, cfg)
        local = args.out / folder / filename
        if local.is_file() and not args.force:
            ok += 1
            print(f"cached   {name} -> {local}")
            continue
        if pull(serial, f"{remote_store}/{folder}/{filename}", local):
            ok += 1
            print(f"pulled   {name} -> {local} ({local.stat().st_size} B)")
        else:
            print(f"FAILED   {name}", file=sys.stderr)
    print(f"-- {ok}/{len(names)}", file=sys.stderr)
    return 0 if ok == len(names) else 1


if __name__ == "__main__":
    raise SystemExit(main())
