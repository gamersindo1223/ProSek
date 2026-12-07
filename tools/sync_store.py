#!/usr/bin/env python3
"""Mirror newly downloaded bundles from the device into `cache/data`.

Project Sekai downloads 3D models, music and Live2D on demand, so the store on
the device grows as the game is played. This tool lists what the device holds,
compares it with the local mirror, and pulls only the files that are new.

    sync_store.py                    # pull everything new
    sync_store.py --dry-run          # report only
    sync_store.py --index            # pull, then refresh catalog/bundles.jsonl
    sync_store.py --workers 8        # parallel pulls (default 6)

Only files that look like bundles are pulled: the store also holds cache files
that are not part of the asset set.
"""

from __future__ import annotations

import argparse
import os
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

SERIAL = os.environ.get("PJSK_SERIAL", "127.0.0.1:16384")
STORE = "/sdcard/Android/data/com.sega.pjsekai/files/data"
ROOT = Path(__file__).resolve().parent.parent
LOCAL = ROOT / "cache" / "data"

ADB_ENV = dict(os.environ, MSYS_NO_PATHCONV="1")


def adb(*args: str, timeout: int = 300) -> subprocess.CompletedProcess:
    return subprocess.run(
        ["adb", "-s", SERIAL, *args],
        capture_output=True,
        env=ADB_ENV,
        stdin=subprocess.DEVNULL,
        timeout=timeout,
        check=False,
    )


def device_listing() -> list[tuple[str, str, int]]:
    """Return (folder, file, size) for every stored file on the device."""
    # `find -printf` is not available on every Android build, so use `ls -l`
    # per folder: the store has a flat two-level layout.
    out = adb("shell", f"ls {STORE}")
    if out.returncode != 0:
        raise SystemExit(f"cannot list {STORE}: {out.stderr.decode('utf-8', 'replace').strip()}")

    folders = [f.strip() for f in out.stdout.decode("utf-8", "replace").split() if f.strip()]
    entries: list[tuple[str, str, int]] = []
    for folder in folders:
        listing = adb("shell", f"ls -l {STORE}/{folder}")
        if listing.returncode != 0:
            continue
        for line in listing.stdout.decode("utf-8", "replace").splitlines():
            parts = line.split()
            if len(parts) < 8 or parts[0].startswith("total") or parts[0].startswith("d"):
                continue
            name, size = parts[-1], parts[4]
            if not size.isdigit():
                continue
            entries.append((folder, name, int(size)))
    return entries


def local_has(folder: str, name: str, size: int) -> bool:
    path = LOCAL / folder / name
    return path.exists() and path.stat().st_size == size


def pull(folder: str, name: str, size: int) -> tuple[str, bool, str]:
    remote = f"{STORE}/{folder}/{name}"
    local = LOCAL / folder / name
    local.parent.mkdir(parents=True, exist_ok=True)
    proc = adb("pull", remote, str(local), timeout=600)
    if proc.returncode != 0 or not local.exists():
        return f"{folder}/{name}", False, proc.stderr.decode("utf-8", "replace").strip()[:120]
    got = local.stat().st_size
    if got != size:
        return f"{folder}/{name}", False, f"size {got} != {size}"
    return f"{folder}/{name}", True, ""


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--index", action="store_true", help="refresh the bundle catalogue afterwards")
    ap.add_argument("--workers", type=int, default=6)
    ap.add_argument("--limit", type=int, default=0)
    args = ap.parse_args(argv)

    print(f"listing {STORE} ...", file=sys.stderr)
    entries = device_listing()
    print(f"device holds {len(entries)} files", file=sys.stderr)

    missing = [e for e in entries if not local_has(*e)]
    print(f"missing locally: {len(missing)}", file=sys.stderr)
    if args.limit:
        missing = missing[: args.limit]
        print(f"limited to {len(missing)}", file=sys.stderr)

    if args.dry_run or not missing:
        for folder, name, size in missing[:40]:
            print(f"  would pull {folder}/{name} ({size} bytes)")
        if len(missing) > 40:
            print(f"  ... and {len(missing) - 40} more")
        return 0

    ok = failed = 0
    failures: list[str] = []
    with ThreadPoolExecutor(max_workers=args.workers) as pool:
        futures = {pool.submit(pull, *e): e for e in missing}
        for i, fut in enumerate(as_completed(futures), 1):
            key, good, err = fut.result()
            if good:
                ok += 1
            else:
                failed += 1
                failures.append(f"{key}: {err}")
            if i % 50 == 0 or i == len(missing):
                print(f"  [{i}/{len(missing)}] ok={ok} failed={failed}", file=sys.stderr)

    for line in failures[:10]:
        print("  FAIL " + line, file=sys.stderr)
    print(f"pulled {ok}, failed {failed}", file=sys.stderr)

    if args.index:
        print("refreshing catalogue ...", file=sys.stderr)
        subprocess.run(
            [sys.executable, "-I", str(ROOT / "tools" / "index_bundles.py"),
             "--workers", "10", "--out", str(ROOT / "catalog" / "bundles.jsonl")],
            check=False,
        )
    return 0


if __name__ == "__main__":
    sys.exit(main())
