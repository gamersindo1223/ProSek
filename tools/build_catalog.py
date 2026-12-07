#!/usr/bin/env python3
"""Build bundle catalog by expanding generated dump templates against store index."""

from __future__ import annotations

import argparse
import json
import re
import sys
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from generated.pjsekai_types import BUNDLE_NAME_TEMPLATES  # noqa: E402
from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import resolve_store_relpath  # noqa: E402


def load_pools(master_dir: Path) -> tuple[set[str], set[str], int]:
    names: set[str] = set()
    ids: set[str] = set()
    warnings = 0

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
            if 0 < value < 100_000:
                ids.add(str(value))
                ids.add(f"{value:04d}")

    for path in sorted(master_dir.glob("*.json")):
        try:
            walk(json.loads(path.read_text(encoding="utf-8")))
        except Exception as exc:
            warnings += 1
            print(f"WARN [{path.name}]: {exc}", file=sys.stderr)

    return names, ids, warnings


def scan_store_index(store_root: Path) -> set[str]:
    entries: set[str] = set()
    if not store_root.is_dir():
        return entries
    for folder in store_root.iterdir():
        if folder.is_dir() and len(folder.name) == 4:
            for f in folder.iterdir():
                if f.is_file() and len(f.name) == 32:
                    entries.add(f"{folder.name}/{f.name}")
    return entries


def expand(template: str, index: set[str], names: list[str], ids: list[str], folders: set[str], cfg: GameConfig) -> list[str]:
    slots = len(re.findall(r"\{[0-9]", template))
    hits: list[str] = []

    def present(bname: str) -> bool:
        d, fn = resolve_store_relpath(bname, cfg)
        return f"{d}/{fn}" in index

    if slots == 0:
        return [template] if present(template) else []

    if slots == 1:
        for val in names + ids:
            try:
                cand = template.format(val)
            except (IndexError, KeyError, ValueError):
                continue
            if present(cand):
                hits.append(cand)
        return hits

    if slots == 2:
        tokens = {t for t in re.split(r"[/_]", template) if len(t) > 3 and not t.startswith("{")}
        leaf_pool = [n for n in names if tokens & set(re.split(r"[_/]", n))] or names
        for first in ids:
            try:
                sample = template.format(first, "x")
            except (IndexError, KeyError, ValueError):
                continue
            d, _ = resolve_store_relpath(sample, cfg)
            if d not in folders:
                continue
            for second in leaf_pool:
                try:
                    cand = template.format(first, second)
                except (IndexError, KeyError, ValueError):
                    continue
                if present(cand):
                    hits.append(cand)
    return hits


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--out", type=Path, default=cfg.catalog_dir / "catalog.json")
    args = ap.parse_args(argv)

    index = scan_store_index(cfg.store_root)
    folders = {e.split("/")[0] for e in index}
    templates = [(k, v) for k, v in sorted(BUNDLE_NAME_TEMPLATES.items()) if re.fullmatch(r"[a-z0-9_./{}\-:]+", v)]
    names, ids, warnings = load_pools(cfg.master_dir)
    name_list, id_list = sorted(names), sorted(ids)

    found: dict[str, str] = {}
    for const_name, tmpl in templates:
        for hit in expand(tmpl, index, name_list, id_list, folders, cfg):
            found.setdefault(hit, const_name)

    groups: dict[str, list[str]] = defaultdict(list)
    for bname in sorted(found):
        parts = bname.split("/")
        groups["/".join(parts[:2]) if len(parts) > 1 else parts[0]].append(bname)

    args.out.parent.mkdir(parents=True, exist_ok=True)
    payload = {
        "templates": len(templates),
        "stored_files": len(index),
        "named_count": len(found),
        "warnings": warnings,
        "groups": {k: sorted(v) for k, v in sorted(groups.items())},
    }
    args.out.write_text(json.dumps(payload, indent=1, ensure_ascii=False), encoding="utf-8")
    print(f"named={len(found)} stored={len(index)} warnings={warnings} -> {args.out}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
