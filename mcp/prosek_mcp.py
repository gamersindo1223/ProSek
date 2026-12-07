#!/usr/bin/env python3
"""Project Sekai (ProSek) MCP server driven by `games/pjsekai.yaml` and `.env`."""

from __future__ import annotations

import io
import json
import os
import re
import subprocess
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from mcp.server.fastmcp import FastMCP  # noqa: E402
from src.core.config import load_game_config  # noqa: E402
from src.game.pjsekai import BundleContainerCodec, resolve_store_file  # noqa: E402

CFG = load_game_config()
mcp = FastMCP("prosek")


def _run(cmd: list[str], timeout: int = 300) -> dict:
    try:
        p = subprocess.run(
            cmd,
            capture_output=True,
            text=True,
            timeout=timeout,
            errors="replace",
            stdin=subprocess.DEVNULL,
            env=dict(os.environ, MSYS_NO_PATHCONV="1"),
            check=False,
        )
        return {"ok": p.returncode == 0, "out": p.stdout.strip(), "err": p.stderr.strip()}
    except subprocess.TimeoutExpired:
        return {"ok": False, "out": "", "err": f"timeout after {timeout}s"}
    except OSError as exc:
        return {"ok": False, "out": "", "err": str(exc)}


def _serial() -> str:
    configured = CFG.env_get("PROSEK_ADB_SERIAL")
    if configured:
        return configured
    out = _run(["adb", "devices"], 15)["out"]
    lines = [l.split()[0] for l in out.splitlines()[1:] if "\tdevice" in l]
    return lines[0] if lines else ""


def _adb(*args: str, timeout: int = 300) -> dict:
    serial = _serial()
    if not serial:
        return {"ok": False, "out": "", "err": "no adb device"}
    return _run(["adb", "-s", serial, *args], timeout)


def _manifest() -> dict:
    path = CFG.resolve_path(CFG.raw["paths"]["manifest_json"])
    return json.loads(path.read_text(encoding="utf-8")) if path.is_file() else {}


def _load_bundle(name: str):
    import UnityPy

    UnityPy.config.FALLBACK_UNITY_VERSION = str(CFG.raw["game"]["unity_version"])
    path = resolve_store_file(name, CFG)
    if not path.is_file():
        raise FileNotFoundError(f"bundle {name!r} is not in {CFG.store_root}")
    dec = BundleContainerCodec(CFG).decrypt_bytes(path.read_bytes(), source=path)
    return UnityPy.load(io.BytesIO(dec))


@mcp.tool()
def status() -> dict:
    """Where the ProSek project lives and how much of the game is cached."""
    manifest = _manifest().get("bundles", {})
    songs = CFG.resolve_path(CFG.raw["paths"]["viewer_data_json"])
    dump_cs = CFG.resolve_path(CFG.raw["client"]["artifacts"]["il2cpp_dump_cs"]["relpath"])
    song_count = len(json.loads(songs.read_text(encoding="utf-8")).get("songs", [])) if songs.is_file() else 0
    master_count = len(list(CFG.master_dir.glob("*.json"))) if CFG.master_dir.is_dir() else 0
    files = sum(1 for _ in CFG.store_root.rglob("*")) if CFG.store_root.is_dir() else 0
    return {
        "root": str(CFG.root),
        "bundle_store": str(CFG.store_root),
        "bundles_in_manifest": len(manifest),
        "files_in_store": files,
        "master_tables": master_count,
        "songs": song_count,
        "dump_exists": dump_cs.is_file(),
        "device": _serial() or "none",
    }


@mcp.tool()
def adb_devices() -> dict:
    out = _run(["adb", "devices"], 15)
    return {"serial": _serial(), "devices": out["out"], "error": out["err"]}


@mcp.tool()
def adb_shell(command: str, timeout: int = 60) -> dict:
    return _adb("shell", command, timeout=timeout)


@mcp.tool()
def catalog_search(pattern: str, limit: int = 40) -> dict:
    manifest = _manifest().get("bundles", {})
    needle = pattern.lower()
    hits = sorted(name for name in manifest if needle in name.lower())
    return {
        "matches": len(hits),
        "items": [
            {
                "name": n,
                **{k: v for k, v in manifest[n].items() if k in ("cacheDirectoryName", "cacheFileName", "fileSize", "category")},
            }
            for n in hits[:limit]
        ],
    }


@mcp.tool()
def bundle_info(name: str) -> dict:
    path = resolve_store_file(name, CFG)
    entry = _manifest().get("bundles", {}).get(name)
    return {
        "name": name,
        "path": str(path),
        "exists": path.is_file(),
        "size": path.stat().st_size if path.is_file() else 0,
        "manifest": entry,
    }


@mcp.tool()
def inspect_bundle(name: str, object_type: str = "", limit: int = 40) -> dict:
    try:
        env = _load_bundle(name)
    except Exception as exc:
        return {"ok": False, "error": str(exc)}
    objects = list(env.objects)
    counts = Counter(o.type.name for o in objects)
    selected = [o for o in objects if not object_type or object_type.lower() in o.type.name.lower()]
    items = []
    for o in selected[:limit]:
        try:
            label = o.peek_name() or ""
        except Exception:
            label = ""
        items.append({"type": o.type.name, "path_id": o.path_id, "name": label})
    return {"ok": True, "objects": len(objects), "types": dict(counts), "selected": len(selected), "items": items}


@mcp.tool()
def master_tables() -> list[str]:
    return sorted(p.stem for p in CFG.master_dir.glob("*.json"))


@mcp.tool()
def master_table(name: str, limit: int = 20, where: str = "") -> dict:
    path = CFG.master_dir / f"{name}.json"
    if not path.is_file():
        return {"ok": False, "error": f"no table {name}"}
    rows = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(rows, list):
        return {"ok": True, "kind": type(rows).__name__, "keys": list(rows)[:30], "rows": []}
    if where:
        if "=" not in where:
            return {"ok": False, "error": "where must be key=value"}
        key, value = where.split("=", 1)
        rows = [r for r in rows if str(r.get(key, "")) == value]
    return {"ok": True, "count": len(rows), "rows": rows[:limit]}


@mcp.tool()
def song_info(music_id: int) -> dict:
    songs_path = CFG.resolve_path(CFG.raw["paths"]["viewer_data_json"])
    if not songs_path.is_file():
        return {"ok": False, "error": "songs.json missing"}
    songs = json.loads(songs_path.read_text(encoding="utf-8")).get("songs", [])
    song = next((s for s in songs if s.get("id") == music_id), None)
    if song is None:
        return {"ok": False, "error": f"no song {music_id}"}
    mv_path = CFG.resolve_path(CFG.raw["paths"]["mv_data_dir"]) / f"{music_id:04d}.json"
    mv = json.loads(mv_path.read_text(encoding="utf-8")) if mv_path.is_file() else None
    tmpl = CFG.raw["bundles"]["templates"]["timeline"]
    bundles = [song.get(k) for k in ("jacketBundle", "cameraBundle", "characterBundle", "mvDataBundle", "stageBundle") if song.get(k)]
    if mv:
        bundles.append(tmpl.format(music_id=music_id, kind="effect"))
        bundles.append(tmpl.format(music_id=music_id, kind="light"))
    return {"ok": True, "song": song, "mv_data": mv, "bundles": [{"name": b, "cached": resolve_store_file(b, CFG).is_file()} for b in bundles]}


@mcp.tool()
def dump_type(name: str, limit: int = 120) -> dict:
    dump_cs = CFG.resolve_path(CFG.raw["client"]["artifacts"]["il2cpp_dump_cs"]["relpath"])
    if not dump_cs.is_file():
        return {"ok": False, "error": "dump.cs missing"}
    pattern = re.compile(r"^(?:public |internal )?(?:sealed |abstract |static )*(?:class|struct|enum|interface)\s+" + re.escape(name) + r"\b")
    lines = dump_cs.read_text(encoding="utf-8", errors="replace").splitlines()
    starts = [i for i, line in enumerate(lines) if pattern.match(line)]
    if not starts:
        return {"ok": False, "error": f"type {name} not found"}
    i = starts[0]
    end = i + 1
    depth = 0
    saw_brace = False
    while end < len(lines) and end < i + limit:
        depth += lines[end].count("{") - lines[end].count("}")
        saw_brace |= "{" in lines[end]
        end += 1
        if saw_brace and depth <= 0:
            break
    return {"ok": True, "matches": len(starts), "source": "\n".join(lines[i:end])}


@mcp.tool()
def search_dump(pattern: str, limit: int = 30) -> dict:
    dump_cs = CFG.resolve_path(CFG.raw["client"]["artifacts"]["il2cpp_dump_cs"]["relpath"])
    if not dump_cs.is_file():
        return {"ok": False, "error": "dump.cs missing"}
    try:
        rx = re.compile(pattern, re.IGNORECASE)
    except re.error as exc:
        return {"ok": False, "error": f"bad regex: {exc}"}
    hits = []
    for number, line in enumerate(dump_cs.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
        if rx.search(line):
            hits.append({"line": number, "text": line.strip()})
            if len(hits) >= limit:
                break
    return {"ok": True, "hits": hits}


@mcp.tool()
def pull_bundle(name: str) -> dict:
    entry = _manifest().get("bundles", {}).get(name)
    if entry is None:
        return {"ok": False, "error": f"bundle {name!r} is not in the manifest"}
    pkg = CFG.raw["game"]["package_id"]
    sub = CFG.raw["paths"]["device_game_store_subdir"]
    remote = f"/sdcard/Android/data/{pkg}/{sub}/{entry['cacheDirectoryName']}/{entry['cacheFileName']}"
    local = resolve_store_file(name, CFG)
    local.parent.mkdir(parents=True, exist_ok=True)
    return _adb("pull", remote, str(local), timeout=300)


@mcp.tool()
def sync_store(dry_run: bool = True, workers: int = 6) -> dict:
    cmd = [sys.executable, "-I", str(CFG.root / "tools" / "sync_store.py")]
    if dry_run:
        cmd.append("--dry-run")
    cmd += ["--workers", str(workers)]
    return _run(cmd, timeout=1200)


@mcp.tool()
def make_desktop_store(song_id: int = 1) -> dict:
    cmd = [sys.executable, "-I", str(CFG.root / "tools" / "make_desktop_bundles.py"), "--song", str(song_id)]
    return _run(cmd, timeout=1800)


if __name__ == "__main__":
    mcp.run()
