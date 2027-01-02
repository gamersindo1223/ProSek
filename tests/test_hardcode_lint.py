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
    ("http_url", re.compile(r"https?://", re.IGNORECASE)),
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

CODE_CONFIG_EXTENSIONS = {".py", ".cs", ".csproj", ".shader", ".cginc", ".yaml", ".yml", ".c", ".h"}
SCANNED_EXTENSIONS = CODE_CONFIG_EXTENSIONS | {".md", ".html", ".json"}

_ANIME = "tools/model_import/AnimeStudio/"
_MMD = "viewer/ProSekViewer/Assets/Scripts/ExternalModels/UnityPMXRuntimeLoader/"
# Only these exact upstream texts contain non-comment URLs: Brotli dictionary
# bytes and the updater excluded from the local build. Review changes on upgrade.
# Hash UTF-8 text without BOM, with universal newlines, not platform file bytes.
_PINNED_URL_SOURCES = {
    _ANIME + "Brotli/Dictionary.cs": "d06917bc9f70dbc2d760ddfd91bd80e432bc1a3d4c27f2394ae9ef3d39d03009",
    _ANIME + "AIVersionManager.cs": "66d8dc5021a72e22e6076a6407ceb113b11674b926f44a2d11a0d8cf04c07176",
}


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


def _without_header(text: str, suffix: str) -> list[str]:
    """Return only the header lines, minus the comment, for URL checks alone."""
    if suffix == ".csproj":
        header = re.match(r"\s*<Project\b[^>]*>\s*(<!--.*?-->)", text, re.DOTALL)
    else:
        # Unity sometimes prepends // Upgrade NOTE before the license.
        header = re.match(r"(?:[ \t]*(?://[^\n]*)?\n)*[ \t]*(/\*.*?\*/)", text, re.DOTALL)
    if not header:
        return []
    start, end = header.span(1)
    # Preserve attributes before the opening delimiter, code after the closing
    # delimiter and the original line numbers. Other rules see the whole text.
    last = text.find("\n", end)
    tail = text[end:last if last >= 0 else None]
    return (text[:start] + "\n" * text.count("\n", start, end) + tail).split("\n")


def _scan_text(rel: str, text: str, env_fragments: list[tuple[str, str]]) -> list[str]:
    """Scan one repo-relative path. Never include matched text in diagnostics."""
    path = Path(rel)
    text = text.removeprefix("\ufeff")
    is_generated = rel.startswith("generated/") or "/Generated/" in rel
    is_code = path.suffix.lower() in CODE_CONFIG_EXTENSIONS or path.name.startswith(".env")
    is_vendor = rel.startswith((_ANIME, _MMD)) and path.suffix in (".cs", ".shader", ".cginc", ".csproj")
    pinned = _PINNED_URL_SOURCES.get(rel)
    unchanged = pinned is not None and hashlib.sha256(text.encode("utf-8")).hexdigest() == pinned
    header_lines = _without_header(text, path.suffix) if is_vendor else []
    allow_line_comment = is_vendor and path.suffix != ".csproj"

    violations = []
    for lineno, line in enumerate(text.splitlines(), 1):
        def report(rule: str) -> None:
            violations.append(f"{rel}:{lineno} [{rule}] <redacted>")

        joined = _STR_CONCAT.sub("", line)
        joined_low = joined.lower()
        for frag_name, frag in env_fragments:
            if frag in joined_low:
                report("dotenv_" + frag_name)
        for token in (_TOKEN_32_HEX, _TOKEN_16_WORD):
            for match in token.finditer(joined):
                value = match.group(0).lower() if token is _TOKEN_32_HEX else match.group(0)
                digest = hashlib.sha256(value.encode("ascii")).hexdigest()
                if digest in FORBIDDEN_SECRET_SHA256:
                    report(FORBIDDEN_SECRET_SHA256[digest])

        if rel == "tests/test_hardcode_lint.py":
            continue
        for rule_name, rx in SECRET_PATTERNS:
            if rx.search(line):
                report(rule_name)
        if not is_code:
            continue
        # A line that starts with // can be data inside a verbatim or raw C#
        # string. Stop granting line-comment exceptions at ambiguous literals.
        if allow_line_comment and path.suffix == ".cs" and re.search(r'@\$?"|"{3}', line):
            allow_line_comment = False
        for rule_name, rx in GLOBAL_FORBIDDEN_PATTERNS:
            if not rx.search(line):
                continue
            if rule_name == "http_url" and is_vendor:
                if unchanged or (allow_line_comment and line.lstrip().startswith("//")):
                    continue
                if lineno <= len(header_lines) and not rx.search(header_lines[lineno - 1]):
                    continue
            report(rule_name)
        if not is_generated and path.suffix in (".py", ".cs"):
            for rule_name, rx in HANDWRITTEN_CODE_FORBIDDEN:
                if rx.search(line):
                    report(rule_name)
    return violations


class HardcodeLintTest(unittest.TestCase):
    def test_no_forbidden_literals_in_tracked_files(self) -> None:
        violations: list[str] = []
        env_fragments = _dotenv_secret_fragments()
        for path in _tracked_files():
            rel = path.relative_to(REPO_ROOT).as_posix()
            text = path.read_text(encoding="utf-8", errors="replace")
            violations.extend(_scan_text(rel, text, env_fragments))

        self.assertEqual(
            violations,
            [],
            "Forbidden hardcoded literals found:\n  " + "\n  ".join(violations),
        )


if __name__ == "__main__":
    unittest.main()
