#!/usr/bin/env python3
"""Index the asset store by reading each bundle's `AssetBundle.m_Name`."""

from __future__ import annotations

import argparse
import io
import json
import os
import re
import sys
import time
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import load_game_config  # noqa: E402
from src.game.pjsekai import BundleContainerCodec  # noqa: E402

FILE_RE = re.compile(r"^[0-9a-f]{32}$")
FOLDER_RE = re.compile(r"^[0-9a-f]{4}$")
_WORKER_CODEC: BundleContainerCodec | None = None
_WORKER_UNITYPY = None


def _init_worker() -> tuple[BundleContainerCodec, object]:
    global _WORKER_CODEC, _WORKER_UNITYPY
    if _WORKER_CODEC is None:
        cfg = load_game_config()
        import UnityPy as u

        u.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])
        _WORKER_CODEC = BundleContainerCodec(cfg)
        _WORKER_UNITYPY = u
    return _WORKER_CODEC, _WORKER_UNITYPY


def read_one(job: tuple[str, str]) -> dict:
    folder, filename = job
    path = Path(folder) / filename
    entry: dict = {"folder": path.parent.name, "file": path.name, "size": path.stat().st_size}
    try:
        codec, unitypy_mod = _init_worker()
        buf = io.BytesIO()
        codec.stream_decrypt_file(path, buf)
        buf.seek(0)
        env = unitypy_mod.load(buf)
        name = None
        counts: dict[str, int] = {}
        for obj in env.objects:
            tname = obj.type.name
            counts[tname] = counts.get(tname, 0) + 1
            if tname == "AssetBundle" and name is None:
                name = obj.read_typetree().get("m_Name")
        entry["name"] = name or ""
        entry["objects"] = counts
    except Exception as exc:
        entry["name"] = ""
        entry["error"] = f"{type(exc).__name__}: {exc}"
    return entry


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    default_out = cfg.resolve_path(cfg.raw["paths"]["bundles_index_jsonl"])

    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--root", type=Path, default=cfg.store_root)
    ap.add_argument("--out", type=Path, default=default_out)
    ap.add_argument("--workers", type=int, default=min(12, (os.cpu_count() or 4)))
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--resume", action="store_true")
    args = ap.parse_args(argv)

    args.out.parent.mkdir(parents=True, exist_ok=True)
    done: set[tuple[str, str]] = set()
    parse_warnings = 0
    if args.resume and args.out.is_file():
        for lineno, line in enumerate(args.out.read_text(encoding="utf-8").splitlines(), 1):
            if not line.strip():
                continue
            try:
                rec = json.loads(line)
            except json.JSONDecodeError as exc:
                parse_warnings += 1
                print(f"WARN [{args.out}:{lineno}]: {exc}", file=sys.stderr)
                continue
            if rec.get("name"):
                done.add((rec["folder"], rec["file"]))

    jobs: list[tuple[str, str]] = []
    for folder in sorted(args.root.iterdir()):
        if not folder.is_dir() or not FOLDER_RE.match(folder.name):
            continue
        for f in folder.iterdir():
            if f.is_file() and FILE_RE.match(f.name) and (folder.name, f.name) not in done:
                jobs.append((str(folder), f.name))
    if args.limit:
        jobs = jobs[: args.limit]

    mode = "a" if args.resume and args.out.is_file() else "w"
    started = time.time()
    named = failed = 0
    with args.out.open(mode, encoding="utf-8") as out, ProcessPoolExecutor(max_workers=args.workers) as pool:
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
                print(f"  [{idx}/{len(jobs)}] named={named} failed={failed} {rate:.0f}/s", file=sys.stderr)
                out.flush()

    print(f"done: named={named} failed={failed} resume_warnings={parse_warnings} -> {args.out}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
