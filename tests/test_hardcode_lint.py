"""Hardcode lint (`PLAN.md` §1.2): fails if forbidden literals appear in tracked source."""

from __future__ import annotations

import hashlib
import re
import subprocess
import unittest
from pathlib import Path

from src.core.config import find_repo_root, load_game_config

REPO_ROOT = find_repo_root()

# Patterns forbidden across ALL tracked code/config files (including config & generated)
GLOBAL_FORBIDDEN_PATTERNS: list[tuple[str, re.Pattern[str]]] = [
    ("http_url", re.compile(r"https?://(?!unity3d\.com)", re.IGNORECASE)),
    ("windows_drive_path", re.compile(r"\b[CDFGH]:[/\\]", re.IGNORECASE)),
    ("user_home_path", re.compile(r"[/\\]Users[/\\][A-Za-z0-9_.-]+")),
]

# Secret/credential patterns forbidden across ALL scanned tracked text files (incl. docs/html/json)
SECRET_PATTERNS: list[tuple[str, re.Pattern[str]]] = [
    ("private_key_block", re.compile(r"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----")),
    ("github_token", re.compile(r"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{30,})\b")),
    ("aws_access_key", re.compile(r"\bAKIA[0-9A-Z]{16}\b")),
    ("google_api_key", re.compile(r"\bAIza[0-9A-Za-z_-]{35}\b")),
    ("env_secret_assignment", re.compile(
        r"(?:PROSEK_MASTER_(?:KEY|IV)_HEX|UMA_(?:DB_BASE|DB|GLOBAL_DB|AB)_KEY_HEX)"
        r"[\"']?\s*[:=]\s*[\"']?[0-9a-f]{16,}", re.IGNORECASE,
    )),
]

# One-way SHA-256 digests of forbidden 16-byte master-data key/IV (lowercase hex and ASCII),
# so the lint catches regressions without storing any plaintext or hex secret literals.
FORBIDDEN_SECRET_SHA256: dict[str, str] = {
    "b5eb02d5d130f336d89052f6780dc73ed451b72bab732fa9ccd4a5d97b9adfec": "master_key_hex",
    "5a82f780a9bf0289c7db652df9df39553cbfdab07ddf34050007fe1b180be3c8": "master_key_ascii",
    "ad5d110f002e6129563137cea7b70308c51f3bb35eec83439b8bcb1bb3ccae81": "master_iv_hex",
    "628302c8104b9f909095a0ded8d2705bd798f32a8202004751c063bb6ad71d15": "master_iv_ascii",
}
_TOKEN_32_HEX = re.compile(r"[0-9a-fA-F]{32}")
_TOKEN_16_WORD = re.compile(r"[A-Za-z0-9+/=_-]{16}")
_STR_CONCAT = re.compile(r'["\']\s*\+\s*r?["\']')

# Patterns forbidden in hand-written `.py` and `.cs` code (must live in config or generated/)
HANDWRITTEN_CODE_FORBIDDEN: list[tuple[str, re.Pattern[str]]] = [
    ("hardcoded_package_id", re.compile(r"\bcom\.sega\.pjsekai\b")),
    ("hardcoded_engine_version", re.compile(r'"2022\.3\.62f2"')),
    ("hardcoded_hex_secret_32", re.compile(r'bytes\.fromhex\(\s*"[0-9a-fA-F]{32,}"\s*\)')),
    ("hardcoded_adb_loopback", re.compile(r'"127\.0\.0\.1:\d+"')),
]

SCANNED_EXTENSIONS = {".py", ".cs", ".shader", ".yaml", ".yml", ".c", ".h", ".md", ".html", ".json"}
CODE_CONFIG_EXTENSIONS = {".py", ".cs", ".shader", ".yaml", ".yml", ".c", ".h"}


def _dotenv_secret_fragments() -> list[tuple[str, str]]:
    """Load local `.env` secret values (if present) as lowercase fragments for exact leak checks."""
    env_path = REPO_ROOT / ".env"
    if not env_path.is_file():
        return []
    cfg = load_game_config()
    fragments: list[tuple[str, str]] = []
    for key in (
        "PROSEK_MASTER_KEY_HEX",
        "PROSEK_MASTER_IV_HEX",
        "UMA_DB_BASE_KEY_HEX",
        "UMA_DB_KEY_HEX",
        "UMA_GLOBAL_DB_KEY_HEX",
        "UMA_AB_KEY_HEX",
    ):
        val = (cfg.env_get(key) or "").strip()
        if not val:
            continue
        low = val.lower()
        fragments.append((f"{key}_hex", low))
        if len(low) >= 24:
            fragments.append((f"{key}_hex_half1", low[:12]))
            fragments.append((f"{key}_hex_half2", low[-12:]))
        if len(low) % 2 == 0 and re.fullmatch(r"[0-9a-f]+", low):
            try:
                asc = bytes.fromhex(low).decode("ascii")
            except UnicodeDecodeError:
                continue
            if asc.isprintable() and len(asc) >= 8:
                fragments.append((f"{key}_ascii", asc.lower()))
                fragments.append((f"{key}_ascii_half1", asc[:6].lower()))
                fragments.append((f"{key}_ascii_half2", asc[-6:].lower()))
    return fragments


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
        env_fragments = _dotenv_secret_fragments()

        for path in _tracked_files():
            rel = path.relative_to(REPO_ROOT).as_posix()
            text = path.read_text(encoding="utf-8", errors="replace")
            is_generated = rel.startswith("generated/") or "/Generated/" in rel
            is_code_or_cfg = path.suffix.lower() in CODE_CONFIG_EXTENSIONS or path.name.startswith(".env")
            is_self = path.resolve() == this_file

            for lineno, line in enumerate(text.splitlines(), 1):
                joined = _STR_CONCAT.sub("", line)
                joined_low = joined.lower()
                for frag_name, frag in env_fragments:
                    if frag in joined_low:
                        violations.append(f"{rel}:{lineno} [dotenv_{frag_name}] <redacted>")
                for m in _TOKEN_32_HEX.finditer(joined):
                    digest = hashlib.sha256(m.group(0).lower().encode("ascii")).hexdigest()
                    if digest in FORBIDDEN_SECRET_SHA256:
                        violations.append(f"{rel}:{lineno} [{FORBIDDEN_SECRET_SHA256[digest]}] <redacted>")
                for m in _TOKEN_16_WORD.finditer(joined):
                    digest = hashlib.sha256(m.group(0).encode("ascii")).hexdigest()
                    if digest in FORBIDDEN_SECRET_SHA256:
                        violations.append(f"{rel}:{lineno} [{FORBIDDEN_SECRET_SHA256[digest]}] <redacted>")

                if is_self:
                    continue
                for rule_name, rx in SECRET_PATTERNS:
                    if rx.search(line):
                        violations.append(f"{rel}:{lineno} [{rule_name}] <redacted>")
                if not is_code_or_cfg:
                    continue
                for rule_name, rx in GLOBAL_FORBIDDEN_PATTERNS:
                    if rx.search(line):
                        violations.append(f"{rel}:{lineno} [{rule_name}] <redacted>")
                if not is_generated and path.suffix in (".py", ".cs"):
                    for rule_name, rx in HANDWRITTEN_CODE_FORBIDDEN:
                        if rx.search(line):
                            violations.append(f"{rel}:{lineno} [{rule_name}] <redacted>")

        self.assertEqual(
            violations,
            [],
            "Forbidden hardcoded literals found:\n  " + "\n  ".join(violations),
        )


if __name__ == "__main__":
    unittest.main()
