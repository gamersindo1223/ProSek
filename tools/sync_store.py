#!/usr/bin/env python3
"""Mirror newly downloaded bundles (and optional master DB) from the Android device into the local store."""

from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402


def device_paths(cfg: GameConfig) -> tuple[PurePosixPath, PurePosixPath]:
    """Game bundle and master locations share a files root, not a cache namespace."""
    import re
    from generated.pjsekai_types import MasterDataConstants

    package = cfg.raw['game']['package_id']
    subdir = cfg.raw['paths']['device_game_store_subdir']
    parts = [package, *subdir.split('/'), MasterDataConstants.sizeoffs]
    if not all(re.fullmatch(r'[A-Za-z0-9_][A-Za-z0-9_.-]*', item) for item in parts):
        raise ValueError('Invalid app storage path')
    store = PurePosixPath('/sdcard/Android/data') / package / subdir
    return store, store.parent / MasterDataConstants.sizeoffs


def _adb_exe(cfg: GameConfig | None = None) -> str:
    env_adb = (cfg.env_get("PROSEK_ADB") if cfg else None) or os.environ.get("PROSEK_ADB")
    if env_adb and Path(env_adb).is_file():
        return env_adb
    return shutil.which("adb") or "adb"


def _adb(serial: str, *args: str, adb_bin: str = "adb", timeout: int = 300) -> subprocess.CompletedProcess:
    env = dict(os.environ, MSYS_NO_PATHCONV="1")
    cmd = [adb_bin, *(["-s", serial] if serial else []), *args]
    return subprocess.run(cmd, capture_output=True, env=env, stdin=subprocess.DEVNULL, timeout=timeout, check=False)


def device_listing(serial: str, remote_store: str, *, adb_bin: str = "adb") -> list[tuple[str, str, int]]:
    """List every file under `remote_store` (both root-level and 1-level subfolders) in a single adb shell call."""
    out = _adb(
        serial,
        "shell",
        f"find {remote_store} -maxdepth 2 -type f | xargs -n 500 stat -c '%s %n'",
        adb_bin=adb_bin,
        timeout=300,
    )
    if out.returncode != 0:
        raise RuntimeError(f"cannot list {remote_store}: {out.stderr.decode('utf-8', 'replace').strip()}")
    prefix = remote_store.rstrip("/") + "/"
    entries: list[tuple[str, str, int]] = []
    for raw_line in out.stdout.decode("utf-8", "replace").splitlines():
        line = raw_line.strip()
        if not line:
            continue
        sp = line.find(" ")
        if sp <= 0:
            continue
        size_s = line[:sp]
        full_path = line[sp + 1 :].strip()
        if not size_s.isdigit() or not full_path.startswith(prefix):
            continue
        rel = full_path[len(prefix) :]
        if "/" in rel:
            folder, name = rel.split("/", 1)
        else:
            folder, name = "", rel
        entries.append((folder, name, int(size_s)))
    return entries


def pull_one(
    serial: str,
    remote_store: str,
    local_root: Path,
    folder: str,
    name: str,
    size: int,
    *,
    adb_bin: str = "adb",
) -> tuple[str, bool, str]:
    rel = f"{folder}/{name}" if folder else name
    remote = f"{remote_store}/{rel}"
    local = local_root / folder / name if folder else local_root / name
    local.parent.mkdir(parents=True, exist_ok=True)
    proc = _adb(serial, "pull", remote, str(local), adb_bin=adb_bin, timeout=600)
    if proc.returncode != 0 or not local.is_file():
        return rel, False, proc.stderr.decode("utf-8", "replace").strip()[:120]
    got = local.stat().st_size
    if got != size:
        return rel, False, f"size {got} != {size}"
    return rel, True, ""


def main(argv: list[str] | None = None) -> int:
    cfg: GameConfig = load_game_config()
    adb_bin = _adb_exe(cfg)
    serial = cfg.env_get("PROSEK_ADB_SERIAL") or ""
    store, remote_master_dir = device_paths(cfg)
    remote_store = str(store)
    local_root = cfg.store_root

    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--serial", default=serial)
    ap.add_argument("--adb", default=adb_bin)
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--index", action="store_true")
    ap.add_argument("--master", action="store_true", help="also pull master data archive and snippets")
    ap.add_argument("--workers", type=int, default=8)
    ap.add_argument("--limit", type=int, default=0)
    args = ap.parse_args(argv)

    entries = device_listing(args.serial, remote_store, adb_bin=args.adb)
    missing = []
    for folder, name, sz in entries:
        local = local_root / folder / name if folder else local_root / name
        if not (local.is_file() and local.stat().st_size == sz):
            missing.append((folder, name, sz))

    if args.limit:
        missing = missing[: args.limit]
    if args.dry_run or not missing:
        print(f"device={len(entries)} missing={len(missing)}")
    else:
        ok = failed = 0
        with ThreadPoolExecutor(max_workers=args.workers) as pool:
            futs = [
                pool.submit(pull_one, args.serial, remote_store, local_root, *e, adb_bin=args.adb)
                for e in missing
            ]
            for idx, fut in enumerate(as_completed(futs), 1):
                key, good, err = fut.result()
                if good:
                    ok += 1
                else:
                    failed += 1
                    print(f"ERROR [{key}]: {err}", file=sys.stderr)
                if idx % 100 == 0 or idx == len(missing):
                    print(f"  progress {idx}/{len(missing)} ok={ok} failed={failed}", file=sys.stderr, flush=True)
        print(f"pulled={ok} failed={failed}", file=sys.stderr)
        if failed:
            return 1

    if args.master and not args.dry_run:
        from generated.pjsekai_types import MasterDataConstants

        archive_rel = cfg.resolve_path(cfg.raw["formats"]["master_data"]["archive_relpath"])
        archive_rel.parent.mkdir(parents=True, exist_ok=True)
        for fname in (str(MasterDataConstants.temp), str(MasterDataConstants.VERSION_DATA_NAME)):
            proc = _adb(args.serial, "pull", f"{remote_master_dir}/{fname}", str(archive_rel.parent / fname), adb_bin=args.adb)
            print(f"master pull {fname}: rc={proc.returncode}", file=sys.stderr)

    if args.index and not args.dry_run:
        out_jsonl = cfg.resolve_path(cfg.raw["paths"]["bundles_index_jsonl"])
        subprocess.run(
            [sys.executable, "-I", str(ROOT / "tools" / "index_bundles.py"), "--out", str(out_jsonl), "--resume"],
            check=False,
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
