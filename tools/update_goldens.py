#!/usr/bin/env python3
"""Explicit golden-file updater (`PLAN.md` §6). Never runs automatically during tests."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from tests.fixtures import compute_all_golden_outputs  # noqa: E402


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument(
        "--update-golden",
        action="store_true",
        required=True,
        help="explicitly confirm regenerating tests/golden/*.json",
    )
    args = ap.parse_args(argv)
    if not args.update_golden:
        return 2

    golden_dir = ROOT / "tests" / "golden"
    golden_dir.mkdir(parents=True, exist_ok=True)
    outputs = compute_all_golden_outputs()
    for name, payload in sorted(outputs.items()):
        dest = golden_dir / f"{name}.json"
        dest.write_text(
            json.dumps(payload, ensure_ascii=False, indent=2, sort_keys=True) + "\n",
            encoding="utf-8",
            newline="\n",
        )
        print(f"updated {dest.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
