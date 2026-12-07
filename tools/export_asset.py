#!/usr/bin/env python3
"""Export Project Sekai 3D characters or model bundles to glTF 2.0 (`.glb`) or Binary FBX (`.fbx`)."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.config import load_game_config  # noqa: E402
from src.core.exporters import export_fbx, export_glb  # noqa: E402
from src.core.unity_assets import UnityAssetParser  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    cfg = load_game_config()
    ap = argparse.ArgumentParser(description=__doc__)
    group = ap.add_mutually_exclusive_group(required=True)
    group.add_argument("--character", type=int, help="character id (merges body + face skeleton)")
    group.add_argument("--bundle", help="logical model bundle name or file path")
    ap.add_argument("--anim-bundle", help="optional animation bundle name (e.g. live_pv/timeline/0001/character)")
    ap.add_argument("--format", choices=("glb", "fbx", "both"), default="glb")
    ap.add_argument("--out", type=Path, required=True, help="output file path (or stem when --format both)")
    args = ap.parse_args(argv)

    parser = UnityAssetParser(cfg)
    if args.character is not None:
        model = parser.load_merged_character_model(args.character)
    else:
        model = parser.parse_model_bundle(args.bundle)

    anims = parser.parse_animations(args.anim_bundle) if args.anim_bundle else None
    results = {}

    if args.format in ("glb", "both"):
        glb_out = args.out.with_suffix(".glb") if args.format == "both" else args.out
        results["glb"] = export_glb(model, glb_out, animations=anims)
    if args.format in ("fbx", "both"):
        fbx_out = args.out.with_suffix(".fbx") if args.format == "both" else args.out
        results["fbx"] = export_fbx(model, fbx_out, animations=anims)

    print(json.dumps(results, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
