"""Configuration and `.env` loader driven by `games/<game>.yaml`."""

from __future__ import annotations

import os
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import yaml


def find_repo_root(start: Path | None = None) -> Path:
    """Locate the repository root containing `games/` and `ai-docs/PLAN.md` (or `README.md`)."""
    cur = (start or Path(__file__)).resolve()
    if cur.is_file():
        cur = cur.parent
    for candidate in (cur, *cur.parents):
        if (candidate / "games").is_dir() and (
            (candidate / "ai-docs" / "PLAN.md").is_file()
            or (candidate / "PLAN.md").is_file()
            or (candidate / "README.md").is_file()
        ):
            return candidate
    raise FileNotFoundError(f"Could not locate repository root from {cur}")


def parse_dotenv(dotenv_path: Path) -> dict[str, str]:
    """Parse a simple `KEY=VALUE` `.env` file without mutating `os.environ`."""
    values: dict[str, str] = {}
    if not dotenv_path.is_file():
        return values
    for raw_line in dotenv_path.read_text(encoding="utf-8").splitlines():
        line = raw_line.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, _, val = line.partition("=")
        key = key.strip()
        val = val.strip()
        if len(val) >= 2 and val[0] == val[-1] and val[0] in ("'", '"'):
            val = val[1:-1]
        if key:
            values[key] = val
    return values


@dataclass(frozen=True)
class GameConfig:
    """Typed wrapper around `games/<game>.yaml` plus `.env` / environment overrides."""

    game_id: str
    root: Path
    config_path: Path
    raw: dict[str, Any]
    env: dict[str, str]

    def env_get(self, name: str, default: str = "") -> str:
        val = os.environ.get(name)
        if val is not None and val != "":
            return val
        return self.env.get(name, default)

    def resolve_path(self, rel_or_abs: str | Path, env_override: str | None = None) -> Path:
        if env_override:
            override = self.env_get(env_override)
            if override:
                p = Path(override)
                return p if p.is_absolute() else (self.root / p)
        p = Path(rel_or_abs)
        return p if p.is_absolute() else (self.root / p)

    @property
    def store_root(self) -> Path:
        return self.resolve_path(self.raw["paths"]["store_root"], "PROSEK_STORE")

    @property
    def desktop_store_root(self) -> Path:
        return self.resolve_path(self.raw["paths"]["desktop_store_root"], "PROSEK_DESKTOP_STORE")

    @property
    def apk_dir(self) -> Path:
        return self.resolve_path(self.raw["client"]["apk_dir"], "PROSEK_APK_DIR")

    @property
    def dump_dir(self) -> Path:
        return self.resolve_path(self.raw["client"]["dump_dir"], "PROSEK_DUMP_DIR")

    @property
    def generated_dir(self) -> Path:
        return self.resolve_path(self.raw["paths"]["generated_dir"])

    @property
    def catalog_dir(self) -> Path:
        return self.resolve_path(self.raw["paths"]["catalog_dir"])

    @property
    def master_dir(self) -> Path:
        return self.resolve_path(self.raw["paths"]["master_dir"])

    def artifact_path(self, key: str) -> Path:
        return self.resolve_path(self.raw["client"]["artifacts"][key]["relpath"])

    def require_secret_bytes(self, env_key: str, expected_len: int | None = None) -> bytes:
        hex_val = self.env_get(env_key).strip()
        if not hex_val:
            raise RuntimeError(
                f"Missing required secret {env_key!r}; set it in .env (see .env.example)"
            )
        try:
            raw = bytes.fromhex(hex_val)
        except ValueError as exc:
            raise RuntimeError(f"Secret {env_key!r} is not valid hexadecimal") from exc
        if expected_len is not None and len(raw) != expected_len:
            raise RuntimeError(
                f"Secret {env_key!r} decoded to {len(raw)} bytes, expected {expected_len}"
            )
        return raw


def load_game_config(
    game_id: str = "pjsekai",
    *,
    root: Path | None = None,
    dotenv_path: Path | None = None,
) -> GameConfig:
    repo_root = find_repo_root(root)
    cfg_path = repo_root / "games" / f"{game_id}.yaml"
    if not cfg_path.is_file():
        raise FileNotFoundError(f"Game config not found: {cfg_path}")
    data = yaml.safe_load(cfg_path.read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError(f"Invalid YAML root in {cfg_path}: expected mapping")
    env_map = parse_dotenv(dotenv_path or (repo_root / ".env"))
    return GameConfig(
        game_id=game_id,
        root=repo_root,
        config_path=cfg_path,
        raw=data,
        env=env_map,
    )
