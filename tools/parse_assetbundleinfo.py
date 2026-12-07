#!/usr/bin/env python3
"""Parse the game's `AssetBundleInfo` manifest using `ManifestParser`."""

from __future__ import annotations

import argparse
import dataclasses
import json
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import load_game_config  # noqa: E402
from src.game.pjsekai import ManifestParser  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    default_manifest = cfg.store_root / cfg.raw["formats"]["manifest"]["filename"]
    default_out = cfg.resolve_path(cfg.raw["paths"]["manifest_json"])

    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--manifest", type=Path, default=default_manifest)
    ap.add_argument("--out", type=Path, default=default_out)
    ap.add_argument("--grep", default=None, help="substring filter on bundle name")
    ap.add_argument("--prefix", default=None, help="list sub-groups under a bundle path prefix")
    ap.add_argument("--limit", type=int, default=20)
    ap.add_argument("--no-dump", action="store_true", help="skip writing JSON")
    args = ap.parse_args(argv)

    info = ManifestParser(cfg).parse_bytes(args.manifest.read_bytes(), source=args.manifest)
    print("manifest version:", info.version)
    print("bundles in manifest:", len(info.bundles))

    groups: Counter[str] = Counter()
    for name in info.bundles:
        parts = name.split("/")
        groups["/".join(parts[:3]) if parts[0] in ("live_pv", "music", "live") else parts[0]] += 1

    print("\ntop groups:")
    for key, count in groups.most_common(16):
        print(f"  {key:<46s} {count:6d}")

    if args.grep:
        needle = args.grep.lower()
        hits = [el for name, el in info.bundles.items() if needle in name.lower()]
        print(f"\nmatches for {args.grep!r}: {len(hits)}")
        for entry in hits[: args.limit]:
            print("  ", json.dumps(dataclasses.asdict(entry), ensure_ascii=True))

    if args.prefix:
        sub: Counter[str] = Counter()
        examples: dict[str, str] = {}
        for name in info.bundles:
            if not name.startswith(args.prefix):
                continue
            rest = name[len(args.prefix) :].lstrip("/")
            parts = rest.split("/")
            key = "/".join(parts[:2]) if len(parts) > 1 else "(leaf)"
            sub[key] += 1
            examples.setdefault(key, name)
        print(f"\nsub-groups under {args.prefix!r}:")
        for key, count in sub.most_common(40):
            print(f"  {key:<40s} {count:6d}  {examples[key]}")

    if not args.no_dump:
        args.out.parent.mkdir(parents=True, exist_ok=True)
        serializable = {
            "version": info.version,
            "bundles": {k: dataclasses.asdict(v) for k, v in info.bundles.items()},
        }
        args.out.write_text(json.dumps(serializable, ensure_ascii=False), encoding="utf-8")
        print(f"\nwrote {args.out} ({args.out.stat().st_size / 1048576.0:.1f} MB)")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
