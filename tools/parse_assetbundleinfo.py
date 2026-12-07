"""Parse the game's own AssetBundleInfo manifest.

The client keeps a MessagePack document at the root of its asset cache listing
every bundle it knows about - not just the ones downloaded - with the hashed
cache file name for each. That makes it the authoritative name table for the
whole catalog, including bundles that were never pulled to this machine.

Usage:
    python tools/parse_assetbundleinfo.py                 # summary + JSON dump
    python tools/parse_assetbundleinfo.py --grep head/21  # filter by name
"""
import argparse
import json
import sys
from collections import Counter
from pathlib import Path

import msgpack

MANIFEST = Path("cache/data/AssetBundleInfo")
OUT = Path("catalog/bundle_manifest.json")


def load_manifest(path=MANIFEST):
    with open(path, "rb") as handle:
        return msgpack.unpackb(handle.read(), raw=False, strict_map_key=False)


def entry_names(entry):
    """Bundle name for a manifest entry, tolerating key-case differences."""
    for key in ("bundleName", "bundlename", "name"):
        if key in entry:
            return entry[key]
    return None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--grep", default=None, help="substring filter on bundle name")
    ap.add_argument("--prefix", default=None, help="list sub-groups under a bundle path prefix")
    ap.add_argument("--limit", type=int, default=20)
    ap.add_argument("--no-dump", action="store_true", help="skip writing the JSON")
    args = ap.parse_args()

    doc = load_manifest()
    print("manifest version:", doc.get("version"))
    bundles = doc.get("bundles") or []
    print("bundles in manifest:", len(bundles))
    if isinstance(bundles, dict):
        sample_key = next(iter(bundles), None)
        print("sample entry:", sample_key, "->", json.dumps(bundles[sample_key], ensure_ascii=True)[:160])
        items = [dict(entry, bundleName=entry.get("bundleName", key))
                 for key, entry in bundles.items()]
    else:
        print("entry keys:", sorted(bundles[0].keys()))
        items = bundles

    groups = Counter()
    for entry in items:
        name = entry_names(entry) or ""
        parts = name.split("/")
        groups["/".join(parts[:3]) if parts[0] in ("live_pv", "music", "live") else parts[0]] += 1

    print("\ntop groups:")
    for key, count in groups.most_common(16):
        print("  %-46s %6d" % (key, count))

    if args.grep:
        needle = args.grep.lower()
        hits = [e for e in items if needle in (entry_names(e) or "").lower()]
        print("\nmatches for %r: %d" % (args.grep, len(hits)))
        for entry in hits[: args.limit]:
            print("  ", json.dumps(entry, ensure_ascii=True))

    if args.prefix:
        prefix = args.prefix
        sub = Counter()
        examples = {}
        for entry in items:
            name = entry_names(entry) or ""
            if not name.startswith(prefix):
                continue
            rest = name[len(prefix):].lstrip("/")
            parts = rest.split("/")
            key = "/".join(parts[:2]) if len(parts) > 1 else "(leaf)"
            sub[key] += 1
            examples.setdefault(key, name)
        print("\nsub-groups under %r:" % prefix)
        for key, count in sub.most_common(40):
            print("  %-40s %6d  %s" % (key, count, examples[key]))

    if not args.no_dump:
        OUT.parent.mkdir(parents=True, exist_ok=True)
        with open(OUT, "w", encoding="utf-8") as handle:
            json.dump(doc, handle, ensure_ascii=False)
        print("\nwrote", OUT, "%.1f MB" % (OUT.stat().st_size / 1048576.0))

    return 0


if __name__ == "__main__":
    sys.exit(main())
