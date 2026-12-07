#!/usr/bin/env python3
"""Mirror newly downloaded bundles from the Android device into the local store."""

from __future__ import annotations

import argparse
import os
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402


def _adb(serial: str, *args: str, timeout: int = 300) -> subprocess.CompletedProcess:
    env = dict(os.environ, MSYS_NO_PATHCONV="1")
    cmd = ["adb", *(["-s", serial] if serial else []), *args]
    return subprocess.run(cmd, capture_output=True, env=env, stdin=subprocess.DEVNULL, timeout=timeout, check=False)


def device_listing(serial: str, remote_store: str) -> list[tuple[str, str, int]]:
    out = _adb(serial, "shell", f"ls {remote_store}")
    if out.returncode != 0:
        raise RuntimeError(f"cannot list {remote_store}: {out.stderr.decode('utf-8', 'replace').strip()}")
    folders = [f.strip() for f in out.stdout.decode("utf-8", "replace").split() if f.strip()]
    entries: list[tuple[str, str, int]] = []
    for folder in folders:
        listing = _adb(serial, "shell", f"ls -l {remote_store}/{folder}")
        if listing.returncode != 0:
            continue
        for line in listing.stdout.decode("utf-8", "replace").splitlines():
            parts = line.split()
            if len(parts) < 8 or parts[0].startswith(("total", "d")):
                continue
            name, size = parts[-1], parts[4]
            if size.isdigit():
                entries.append((folder, name, int(size)))
    return entries


def pull_one(serial: str, remote_store: str, local_root: Path, folder: str, name: str, size: int) -> tuple[str, bool, str]:
    remote = f"{remote_store}/{folder}/{name}"
    local = local_root / folder / name
    local.parent.mkdir(parents=True, exist_ok=True)
    proc = _adb(serial, "pull", remote, str(local), timeout=600)
    if proc.returncode != 0 or not local.is_file():
        return f"{folder}/{name}", False, proc.stderr.decode("utf-8", "replace").strip()[:120]
    got = local.stat().st_size
    if got != size:
        return f"{folder}/{name}", False, f"size {got} != {size}"
    return f"{folder}/{name}", True, ""


def main(argv: list[str] | None = None) -> int:
    cfg: GameConfig = load_game_config()
    serial = cfg.env_get("PROSEK_ADB_SERIAL")
    pkg = cfg.raw["game"]["package_id"]
    sub = cfg.raw["paths"]["device_game_store_subdir"]
    remote_store = f"/sdcard/Android/data/{pkg}/{sub}"
    local_root = cfg.store_root

    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--index", action="store_true")
    ap.add_argument("--workers", type=int, default=6)
    ap.add_argument("--limit", type=int, default=0)
    args = ap.parse_args(argv)

    entries = device_listing(serial, remote_store)
    missing = [
        (f, n, sz)
        for (f, n, sz) in entries
        if not ((local_root / f / n).is_file() and (local_root / f / n).stat().st_size == sz)
    ]
    if args.limit:
        missing = missing[: args.limit]
    if args.dry_run or not missing:
        print(f"device={len(entries)} missing={len(missing)}")
        return 0

    ok = failed = 0
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futs = [pool.submit(pull_one, serial, remote_store, local_root, *e) for e in missing]
        for fut in as_completed(futs):
            key, good, err = fut.result()
            if good:
                ok += 1
            else:
                failed += 1
                print(f"ERROR [{key}]: {err}", file=sys.stderr)

    print(f"pulled={ok} failed={failed}", file=sys.stderr)
    if args.index:
        out_jsonl = cfg.resolve_path(cfg.raw["paths"]["bundles_index_jsonl"])
        subprocess.run([sys.executable, "-I", str(ROOT / "tools" / "index_bundles.py"), "--out", str(out_jsonl)], check=False)
    return 0 if failed == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
