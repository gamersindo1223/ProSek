"""Structured, loud error types for parsing, decryption, and pipeline stages."""

from __future__ import annotations

from pathlib import Path


class AssetParseError(ValueError):
    """Raised when binary/structured parsing fails validation.

    Always carries context: what was being parsed, file path, byte offset,
    expected value, and actual value (`PLAN.md` §2 & §6).
    """

    def __init__(
        self,
        context: str,
        *,
        file: str | Path = "<memory>",
        offset: int | None = None,
        expected: object = None,
        actual: object = None,
    ) -> None:
        self.context = context
        self.file = str(file)
        self.offset = offset
        self.expected = expected
        self.actual = actual
        loc = f"{self.file}" + (f"@0x{offset:X}" if offset is not None else "")
        details = []
        if expected is not None:
            details.append(f"expected={expected!r}")
        if actual is not None:
            details.append(f"actual={actual!r}")
        suffix = f" ({', '.join(details)})" if details else ""
        super().__init__(f"[{context}] {loc}{suffix}")


class PipelineStageError(RuntimeError):
    """Raised when an RE or update pipeline stage fails."""

    def __init__(self, stage: str, message: str) -> None:
        self.stage = stage
        super().__init__(f"[stage:{stage}] {message}")
