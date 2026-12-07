#!/usr/bin/env python3
"""Index the asset store by reading each bundle's own name.

Every UnityFS bundle in the store contains an `AssetBundle` object whose
`m_Name` is the logical bundle name that hashes to the file's location. Reading
it back is authoritative -- no template guessing -- and yields the full
name -> (folder, file) catalog in one pass over the store.

The store is content-addressed, so the name is also verifiable:
`md5(name)` must equal the file name and `md5(dirname)[:4]` the folder.

    index_bundles.py [--root cache/data] [--out catalog/bundles.jsonl]
                     [--workers 8] [--limit N]

Writes JSON lines `{"name": ..., "folder": ..., "file": ..., "size": ...,
"objects": {...}}` as it goes, so an interrupted run still leaves usable output.
"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
import re
import sys
import time
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(Path(__file__).resolve().parent))

FILE_RE = re.compile(r"^[0-9a-f]{32}$")
FOLDER_RE = re.compile(r"^[0-9a-f]{4}$")

_UNITYPY = None


def _unitypy():
    global _UNITYPY
    if _UNITYPY is None:
        import UnityPy as u

        u.config.FALLBACK_UNITY_VERSION = "2022.3.62f2"
        _UNITYPY = u
    return _UNITYPY


def read_one(args: tuple[str, str]) -> dict:
    """Return the catalog entry for a single stored bundle."""
    folder, filename = args
    path = Path(folder) / filename
    entry: dict = {
        "folder": path.parent.name,
        "file": path.name,
        "size": path.stat().st_size,
    }
    try:
        import pjsk_bundle

        raw = path.read_bytes()
        dec = pjsk_bundle.decrypt_bytes(raw)
        env = _unitypy().load(io.BytesIO(dec))
        name = None
        counts: dict[str, int] = {}
        for obj in env.objects:
            type_name = obj.type.name
            counts[type_name] = counts.get(type_name, 0) + 1
            if type_name == "AssetBundle" and name is None:
                try:
                    name = obj.read().m_Name
                except Exception:  # noqa: BLE001 - fall back to typetree
                    name = obj.read_typetree().get("m_Name")
        entry["name"] = name or ""
        entry["objects"] = counts
    except Exception as exc:  # noqa: BLE001 - a bad bundle must not stop the pass
        entry["name"] = ""
        entry["error"] = f"{type(exc).__name__}: {exc}"
    return entry


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--root", default=str(ROOT / "cache" / "data"))
    ap.add_argument("--out", default=str(ROOT / "catalog" / "bundles.jsonl"))
    ap.add_argument("--workers", type=int, default=min(12, (os.cpu_count() or 4)))
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--resume", action="store_true", help="skip entries already in --out")
    args = ap.parse_args(argv)

    root = Path(args.root)
    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)

    jobs: list[tuple[str, str]] = []
    done: set[tuple[str, str]] = set()
    if args.resume and out_path.exists():
        for line in out_path.read_text(encoding="utf-8").splitlines():
            try:
                rec = json.loads(line)
            except Exception:  # noqa: BLE001 - tolerate a truncated tail
                continue
            if rec.get("name"):
                done.add((rec["folder"], rec["file"]))

    for folder in sorted(root.iterdir()):
        if not folder.is_dir() or not FOLDER_RE.match(folder.name):
            continue
        for f in folder.iterdir():
            if f.is_file() and FILE_RE.match(f.name):
                if (folder.name, f.name) in done:
                    continue
                jobs.append((str(folder), f.name))
    if args.limit:
        jobs = jobs[: args.limit]

    print(f"indexing {len(jobs)} bundles with {args.workers} workers "
          f"({len(done)} already done)", file=sys.stderr, flush=True)

    mode = "a" if args.resume and out_path.exists() else "w"
    started = time.time()
    named = 0
    failed = 0
    with out_path.open(mode, encoding="utf-8") as out, ProcessPoolExecutor(max_workers=args.workers) as pool:
        futures = [pool.submit(read_one, job) for job in jobs]
        for idx, future in enumerate(as_completed(futures), 1):
            entry = future.result()
            out.write(json.dumps(entry, ensure_ascii=False) + "\n")
            if entry.get("name"):
                named += 1
            else:
                failed += 1
            if idx % 500 == 0:
                rate = idx / max(time.time() - started, 1e-6)
                eta = (len(jobs) - idx) / max(rate, 1e-6)
                print(f"  [{idx}/{len(jobs)}] named={named} failed={failed} "
                      f"{rate:.0f}/s eta={eta/60:.1f}min", file=sys.stderr, flush=True)
                out.flush()

    print(f"done: {named} named, {failed} unnamed -> {out_path}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
