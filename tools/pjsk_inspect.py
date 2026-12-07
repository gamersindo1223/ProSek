#!/usr/bin/env python3
"""Inspect a Project Sekai bundle: list objects, names and types.

Accepts either a logical bundle name (`live_pv/timeline/0001/camera`) or a path
to an on-disk encrypted file. The bundle is decrypted in memory and loaded with
UnityPy; nothing is written to disk unless --extract is given.

    pjsk_inspect.py <name-or-path> [<name-or-path> ...]
    pjsk_inspect.py <name> --tree <TypeName|pathId>   # dump a type tree
    pjsk_inspect.py <name> --extract <out_dir>        # dump every object
"""

from __future__ import annotations

import argparse
import hashlib
import io
import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import pjsk_bundle  # noqa: E402

UnityPy = None


def _unitypy():
    global UnityPy
    if UnityPy is None:
        import UnityPy as _u

        _u.config.FALLBACK_UNITY_VERSION = "2022.3.62f2"
        UnityPy = _u
    return UnityPy


def md5_hex(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def resolve(target: str, data_root: Path) -> Path:
    p = Path(target)
    if p.exists():
        return p
    dirname = target.rsplit("/", 1)[0] if "/" in target else ""
    candidate = data_root / md5_hex(dirname)[:4] / md5_hex(target)
    if candidate.exists():
        return candidate
    raise FileNotFoundError(f"no bundle for {target!r} (looked at {candidate})")


def load(target: str, data_root: Path):
    path = resolve(target, data_root)
    raw = path.read_bytes()
    dec = pjsk_bundle.decrypt_bytes(raw)
    env = _unitypy().load(io.BytesIO(dec))
    return path, env


def object_name(obj) -> str:
    try:
        return obj.peek_name() or ""
    except Exception:  # noqa: BLE001 - many types have no readable name
        return ""


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("targets", nargs="+")
    ap.add_argument("--data", default="cache/data", help="asset store root")
    ap.add_argument("--tree", help="dump the type tree of objects matching this type name or path id")
    ap.add_argument("--extract", help="extract all objects into this directory")
    args = ap.parse_args(argv)

    data_root = Path(args.data)
    for target in args.targets:
        path, env = load(target, data_root)
        header = pjsk_bundle.parse_header(pjsk_bundle.decrypt_bytes(path.read_bytes()))
        print(f"== {target}")
        print(
            f"   file={path} size={path.stat().st_size} "
            f"fmt={header.get('formatVersion')} unity={header.get('unityVersion')} "
            f"rev={header.get('unityRevision')} flags={header.get('flags')}"
        )
        objects = list(env.objects)
        print(f"   objects={len(objects)}")

        if args.extract:
            out = Path(args.extract)
            out.mkdir(parents=True, exist_ok=True)
            for obj in objects:
                name = object_name(obj) or str(obj.path_id)
                dest = out / f"{obj.type.name}_{name}_{obj.path_id}"
                try:
                    data = obj.read()
                    if hasattr(data, "save"):
                        data.save(str(dest))
                    else:
                        dest.write_bytes(bytes(data))
                except Exception as exc:  # noqa: BLE001 - best effort dump
                    print(f"   ! {obj.type.name} {name}: {exc}")
            print(f"   extracted -> {out}")
            continue

        from collections import Counter

        counts = Counter(o.type.name for o in objects)
        for type_name, count in counts.most_common():
            print(f"   {type_name:28s} {count:5d}")

        if args.tree:
            for obj in objects:
                if args.tree != obj.type.name and args.tree != str(obj.path_id):
                    continue
                tree = obj.read_typetree()
                print(f"   --- {obj.type.name} pathId={obj.path_id} name={object_name(obj)}")
                _print_tree(tree, 3)
        else:
            for obj in objects[:40]:
                name = object_name(obj)
                print(f"     {obj.type.name:24s} pathId={obj.path_id:<20d} {name}")

    return 0


def _print_tree(value, indent: int) -> None:
    pad = " " * indent
    if isinstance(value, dict):
        for key, item in value.items():
            if isinstance(item, (dict, list)):
                if isinstance(item, list):
                    print(f"{pad}{key}: list[{len(item)}]")
                    for entry in item[:4]:
                        _print_tree(entry, indent + 4)
                else:
                    print(f"{pad}{key}:")
                    _print_tree(item, indent + 2)
            else:
                text = repr(item)
                if len(text) > 100:
                    text = text[:100] + "..."
                print(f"{pad}{key}: {text}")
    elif isinstance(value, list):
        for entry in value[:8]:
            _print_tree(entry, indent)
    else:
        print(f"{pad}{value!r}")


if __name__ == "__main__":
    sys.exit(main())
