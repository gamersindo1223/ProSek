"""Hardcode lint (`PLAN.md` §1.2): fails if forbidden literals appear in tracked source."""

from __future__ import annotations

import re
import subprocess
import unittest
from pathlib import Path

from src.core.config import find_repo_root

REPO_ROOT = find_repo_root()

# Patterns forbidden across ALL tracked files (including config & generated)
GLOBAL_FORBIDDEN_PATTERNS: list[tuple[str, re.Pattern[str]]] = [
    ("http_url", re.compile(r"https?://(?!unity3d\.com)", re.IGNORECASE)),
    ("windows_drive_path", re.compile(r"\b[CDFGH]:[/\\]", re.IGNORECASE)),
    ("user_home_path", re.compile(r"[/\\]Users[/\\][A-Za-z0-9_.-]+")),
    # Known ASCII/hex secret fragments must never appear in any tracked file
    ("known_aes_key_ascii", re.compile(r"mgfsi2KXNPj" + r"LiWeV")),
    ("known_aes_iv_ascii", re.compile(r"2xk2iWNpjew" + r"DciHs")),
    ("known_aes_key_hex", re.compile(r"6d67667369324b58" + r"4e506a4c69576556", re.IGNORECASE)),
    ("known_aes_iv_hex", re.compile(r"32786b3269574e70" + r"6a65774463694873", re.IGNORECASE)),
]

# Patterns forbidden in hand-written `.py` and `.cs` code (must live in config or generated/)
HANDWRITTEN_CODE_FORBIDDEN: list[tuple[str, re.Pattern[str]]] = [
    ("hardcoded_package_id", re.compile(r"\bcom\.sega\.pjsekai\b")),
    ("hardcoded_engine_version", re.compile(r'"2022\.3\.62f2"')),
    ("hardcoded_hex_secret_32", re.compile(r'bytes\.fromhex\(\s*"[0-9a-fA-F]{32,}"\s*\)')),
    ("hardcoded_adb_loopback", re.compile(r'"127\.0\.0\.1:\d+"')),
]

SCANNED_EXTENSIONS = {".py", ".cs", ".shader", ".yaml", ".yml", ".c", ".h"}


def _tracked_files() -> list[Path]:
    proc = subprocess.run(
        ["git", "-C", str(REPO_ROOT), "ls-files"],
        capture_output=True,
        text=True,
        check=True,
    )
    files = []
    for rel in proc.stdout.splitlines():
        rel = rel.strip()
        if not rel:
            continue
        p = REPO_ROOT / rel
        if p.is_file() and (p.suffix.lower() in SCANNED_EXTENSIONS or p.name.startswith(".env")):
            files.append(p)
    return files


class HardcodeLintTest(unittest.TestCase):
    def test_no_forbidden_literals_in_tracked_files(self) -> None:
        violations: list[str] = []
        this_file = Path(__file__).resolve()

        for path in _tracked_files():
            if path.resolve() == this_file:
                continue
            rel = path.relative_to(REPO_ROOT).as_posix()
            text = path.read_text(encoding="utf-8", errors="replace")
            is_generated = rel.startswith("generated/") or "/Generated/" in rel

            for lineno, line in enumerate(text.splitlines(), 1):
                for rule_name, rx in GLOBAL_FORBIDDEN_PATTERNS:
                    if rx.search(line):
                        violations.append(f"{rel}:{lineno} [{rule_name}] {line.strip()[:120]}")
                if not is_generated and path.suffix in (".py", ".cs"):
                    for rule_name, rx in HANDWRITTEN_CODE_FORBIDDEN:
                        if rx.search(line):
                            violations.append(f"{rel}:{lineno} [{rule_name}] {line.strip()[:120]}")

        self.assertEqual(
            violations,
            [],
            "Forbidden hardcoded literals found:\n  " + "\n  ".join(violations),
        )


if __name__ == "__main__":
    unittest.main()
