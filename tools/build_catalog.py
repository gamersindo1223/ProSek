#!/usr/bin/env python3
"""Build the bundle catalog for Project Sekai.

The asset store is content-addressed:

    data/<md5(dirname)[:4]>/<md5(bundleName)>

so a bundle's location is fully determined by its logical name. This tool
reconstructs the logical name of as many stored files as possible by taking the
bundle-name templates the game declares (`*_BUNDLE_NAME_BASE` constants in
dump.cs) and expanding them with the id/name pools present in the master data,
then keeping only the expansions that exist in the store index.

Two filters keep the search tractable:

  * the dirname hash is checked first -- only ~2.7% of dirnames map to a folder
    that exists, so a template is expanded over the full leaf pool only for the
    surviving dirnames;
  * the store index is a plain set of `<folder>/<file>`, so a membership test is
    a single dict lookup.

    build_catalog.py [--out catalog/catalog.json] [--report]
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from collections import Counter, defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MASTER_DIR = ROOT / "catalog" / "master"
CONSTANTS = ROOT / "cache" / "meta" / "bundle_constants.txt"
INDEX = ROOT / "cache" / "meta" / "store_index.txt"

SKIP_CONSTANT_PARTS = ("https://", "?", "://", "{0}-{1}-assetbundle")


def md5_hex(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def load_index(path: Path) -> set[str]:
    return {line.strip() for line in path.read_text(encoding="utf-8").splitlines() if line.strip()}


def load_templates(path: Path) -> list[tuple[str, str]]:
    """Parse `NAME = "template"` lines, keeping only bundle-ish paths."""
    out: list[tuple[str, str]] = []
    seen: set[str] = set()
    for line in path.read_text(encoding="utf-8").splitlines():
        if " = " not in line:
            continue
        name, _, value = line.partition(" = ")
        template = value.strip().strip('"')
        if not template or template in seen:
            continue
        if any(bad in template for bad in SKIP_CONSTANT_PARTS):
            continue
        # Bundle names are lower-case path segments; drop prose and formats.
        if not re.fullmatch(r"[a-z0-9_./{}\-:]+", template):
            continue
        seen.add(template)
        out.append((name.strip(), template))
    return out


def load_pools() -> tuple[set[str], set[str]]:
    """Return (leaf name pool, numeric id pool) harvested from master data."""
    names: set[str] = set()
    ids: set[str] = set()

    def walk(value: object, key: str = "") -> None:
        if isinstance(value, dict):
            for k, v in value.items():
                walk(v, k if isinstance(k, str) else key)
        elif isinstance(value, list):
            for v in value:
                walk(v, key)
        elif isinstance(value, str):
            lowered = key.lower()
            if "assetbundle" in lowered or lowered in ("assetname", "resourcename"):
                names.add(value)
        elif isinstance(value, int) and not isinstance(value, bool):
            # Ids appear in bundle names either bare or zero-padded to four
            # digits; keeping every padding for every row made the pool 362k
            # entries and dominated the runtime for no extra coverage.
            if 0 < value < 100_000:
                ids.add(str(value))
                ids.add(f"{value:04d}")

    for path in sorted(MASTER_DIR.glob("*.json")):
        try:
            rows = json.loads(path.read_text(encoding="utf-8"))
        except Exception:  # noqa: BLE001 - a broken table should not stop the build
            continue
        walk(rows)

    return names, ids


def expand(template: str, index: set[str], names: list[str], ids: list[str], folders: set[str]) -> list[str]:
    """Expand a template and return the logical names that exist in the store."""
    slots = len(re.findall(r"\{[0-9]", template))
    hits: list[str] = []

    def present(name: str) -> bool:
        dirname = name.rsplit("/", 1)[0] if "/" in name else ""
        return f"{md5_hex(dirname)[:4]}/{md5_hex(name)}" in index

    if slots == 0:
        if present(template):
            hits.append(template)
        return hits

    if slots == 1:
        for value in names + ids:
            try:
                name = template.format(value)
            except (IndexError, KeyError, ValueError):
                continue
            if present(name):
                hits.append(name)
        return hits

    if slots == 2:
        # The dirname depends only on {0}, so check it first: only ~2.7% of
        # dirnames have a folder, which removes most of the work. The leaf pool
        # is then narrowed to names sharing a token with the template, since a
        # body bundle is not going to be called `hair_default_01`.
        tokens = {t for t in re.split(r"[/_]", template) if len(t) > 3 and not t.startswith("{")}
        leaf_pool = [n for n in names if tokens & set(re.split(r"[_/]", n))] or names
        for first in ids:
            try:
                dirname = template.format(first, "x").rsplit("/", 1)[0]
            except (IndexError, KeyError, ValueError):
                continue
            if md5_hex(dirname)[:4] not in folders:
                continue
            for second in leaf_pool:
                try:
                    name = template.format(first, second)
                except (IndexError, KeyError, ValueError):
                    continue
                if present(name):
                    hits.append(name)
        return hits

    return hits


def classify(name: str) -> str:
    parts = name.split("/")
    return "/".join(parts[:2]) if len(parts) > 1 else parts[0]


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", default=str(ROOT / "catalog" / "catalog.json"))
    ap.add_argument("--report", action="store_true")
    args = ap.parse_args(argv)

    index = load_index(INDEX)
    folders = {entry.split("/")[0] for entry in index}
    templates = load_templates(CONSTANTS)
    names, ids = load_pools()
    print(f"index={len(index)} folders={len(folders)} templates={len(templates)} "
          f"names={len(names)} ids={len(ids)}", file=sys.stderr)

    name_list = sorted(names)
    id_list = sorted(ids)
    found: dict[str, str] = {}
    per_template: dict[str, int] = {}

    for idx, (const_name, template) in enumerate(templates, 1):
        hits = expand(template, index, name_list, id_list, folders)
        if hits:
            per_template[template] = len(hits)
            for hit in hits:
                found.setdefault(hit, const_name)
        if idx % 100 == 0:
            print(f"  [{idx}/{len(templates)}] named={len(found)} last={template}", file=sys.stderr, flush=True)

    covered = set()
    for name in found:
        dirname = name.rsplit("/", 1)[0] if "/" in name else ""
        covered.add(f"{md5_hex(dirname)[:4]}/{md5_hex(name)}")

    groups: dict[str, list[str]] = defaultdict(list)
    for name in sorted(found):
        groups[classify(name)].append(name)

    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    payload = {
        "generated_from": {
            "index": str(INDEX.relative_to(ROOT)),
            "templates": len(templates),
            "stored_files": len(index),
        },
        "stats": {
            "named_files": len(covered),
            "unnamed_files": len(index - covered),
            "names": len(found),
        },
        "groups": {k: sorted(v) for k, v in sorted(groups.items())},
    }
    out_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False), encoding="utf-8")

    print(f"named {len(covered)}/{len(index)} stored files ({len(found)} names, "
          f"{len(groups)} groups) -> {out_path}", file=sys.stderr)

    if args.report:
        for template, count in sorted(per_template.items(), key=lambda kv: -kv[1])[:40]:
            print(f"{count:6d}  {template}")
        print()
        for group, members in sorted(groups.items(), key=lambda kv: -len(kv[1]))[:40]:
            print(f"{len(members):6d}  {group}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
