#!/usr/bin/env python3
"""Inspect a Project Sekai bundle: list objects, names, and type trees."""

from __future__ import annotations

import argparse
import io
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import BundleContainerCodec, resolve_store_file  # noqa: E402


def resolve(target: str, data_root: Path, cfg: GameConfig | None = None) -> Path:
    p = Path(target)
    if p.is_file():
        return p
    c = cfg or load_game_config()
    cand = resolve_store_file(target, c, store_root=data_root)
    if cand.is_file():
        return cand
    raise FileNotFoundError(f"Bundle {target!r} not found at {cand}")


def load(target: str, data_root: Path, cfg: GameConfig | None = None):
    import UnityPy

    c = cfg or load_game_config()
    UnityPy.config.FALLBACK_UNITY_VERSION = str(c.raw["game"]["unity_version"])
    path = resolve(target, data_root, c)
    buf = io.BytesIO()
    BundleContainerCodec(c).stream_decrypt_file(path, buf)
    buf.seek(0)
    return path, UnityPy.load(buf)


def object_name(obj) -> str:
    try:
        return obj.peek_name() or ""
    except Exception:
        return ""


def _print_tree(value, indent: int) -> None:
    pad = " " * indent
    if isinstance(value, dict):
        for key, item in value.items():
            if isinstance(item, list):
                print(f"{pad}{key}: list[{len(item)}]")
                for entry in item[:4]:
                    _print_tree(entry, indent + 4)
            elif isinstance(item, dict):
                print(f"{pad}{key}:")
                _print_tree(item, indent + 2)
            else:
                text = repr(item)
                print(f"{pad}{key}: {text[:100] + '...' if len(text) > 100 else text}")
    elif isinstance(value, list):
        for entry in value[:8]:
            _print_tree(entry, indent)
    else:
        print(f"{pad}{value!r}")


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("targets", nargs="+")
    ap.add_argument("--data", type=Path, default=cfg.store_root)
    ap.add_argument("--tree", help="dump type tree of matching type name or path id")
    ap.add_argument("--extract", type=Path, help="extract objects to directory")
    args = ap.parse_args(argv)

    codec = BundleContainerCodec(cfg)
    extract_errors = 0
    for target in args.targets:
        path, env = load(target, args.data, cfg)
        header = codec.parse_unityfs_header(codec.decrypt_bytes(path.read_bytes(), source=path), source=path)
        print(
            f"== {target}\n   file={path} size={path.stat().st_size} "
            f"fmt={header['version']} unity={header['unity_version']} "
            f"rev={header['unity_revision']} flags={header['flags']}"
        )
        objects = list(env.objects)
        print(f"   objects={len(objects)}")

        if args.extract:
            args.extract.mkdir(parents=True, exist_ok=True)
            for obj in objects:
                name = object_name(obj) or str(obj.path_id)
                dest = args.extract / f"{obj.type.name}_{name}_{obj.path_id}"
                try:
                    data = obj.read()
                    if hasattr(data, "save"):
                        data.save(str(dest))
                    else:
                        dest.write_bytes(bytes(data))
                except Exception as exc:
                    extract_errors += 1
                    print(f"   ERROR [{obj.type.name} {name}]: {exc}", file=sys.stderr)
            continue

        counts = Counter(o.type.name for o in objects)
        for type_name, count in counts.most_common():
            print(f"   {type_name:28s} {count:5d}")

        if args.tree:
            for obj in objects:
                if args.tree in (obj.type.name, str(obj.path_id)):
                    print(f"   --- {obj.type.name} pathId={obj.path_id} name={object_name(obj)}")
                    _print_tree(obj.read_typetree(), 3)
        else:
            for obj in objects[:40]:
                print(f"     {obj.type.name:24s} pathId={obj.path_id:<20d} {object_name(obj)}")

    return 0 if extract_errors == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
