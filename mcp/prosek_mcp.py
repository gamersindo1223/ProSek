#!/usr/bin/env python3
"""Project Sekai (ProSek) MCP server - offline game data + device tooling.

Exposes the analyzer's catalog, decrypted master tables, bundle inspector,
Il2Cpp dump and MuMu device store as MCP tools. Modelled on the Idolmaster
server; all paths are overridable by environment variables.

Register as a stdio server:

    {"type":"stdio","command":"python","args":["G:\\R\\ProSek\\mcp\\prosek_mcp.py"]}
"""

from __future__ import annotations

import hashlib
import json
import os
import re
import subprocess
import sys
from pathlib import Path

from mcp.server.fastmcp import FastMCP

ROOT = Path(os.environ.get("PROSEK_ROOT", str(Path(__file__).resolve().parent.parent)))
TOOLS = ROOT / "tools"
DATA = ROOT / "cache" / "data"
CATALOG = ROOT / "catalog"
MASTER = CATALOG / "master"
VIEWER = ROOT / "viewer" / "ProSekViewer"
DUMP_CS = ROOT / "dump_kit" / "dump.cs"
PACKAGE = os.environ.get("PROSEK_PACKAGE", "com.sega.pjsekai")
SERIAL = os.environ.get("PROSEK_SERIAL", "")
MUMU_PORTS = os.environ.get("PROSEK_ADB_PORTS", "16384,5555,7555").split(",")

sys.path.insert(0, str(TOOLS))
import pjsk_bundle  # noqa: E402

mcp = FastMCP("prosek")


def _run(cmd: list[str], timeout: int = 300) -> dict:
    try:
        p = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout,
                           errors="replace", stdin=subprocess.DEVNULL,
                           env=dict(os.environ, MSYS_NO_PATHCONV="1"))
        return {"ok": p.returncode == 0, "out": p.stdout.strip(), "err": p.stderr.strip()}
    except subprocess.TimeoutExpired:
        return {"ok": False, "out": "", "err": f"timeout after {timeout}s"}
    except OSError as e:
        return {"ok": False, "out": "", "err": str(e)}


def _serial() -> str:
    global SERIAL
    if SERIAL:
        return SERIAL
    out = _run(["adb", "devices"], 15)["out"]
    lines = [l.split()[0] for l in out.splitlines()[1:] if "\tdevice" in l]
    if not lines:
        for port in MUMU_PORTS:
            _run(["adb", "connect", f"127.0.0.1:{port.strip()}"], 15)
        out = _run(["adb", "devices"], 15)["out"]
        lines = [l.split()[0] for l in out.splitlines()[1:] if "\tdevice" in l]
    SERIAL = lines[0] if lines else ""
    return SERIAL


def _adb(*args: str, timeout: int = 300) -> dict:
    serial = _serial()
    if not serial:
        return {"ok": False, "out": "", "err": "no adb device"}
    return _run(["adb", "-s", serial, *args], timeout)


def _md5(text: str) -> str:
    return hashlib.md5(text.encode("utf-8")).hexdigest()


def _bundle_path(name: str) -> Path:
    return DATA / _md5(name.rsplit("/", 1)[0] if "/" in name else "")[:4] / _md5(name)


def _manifest() -> dict:
    path = CATALOG / "bundle_manifest.json"
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}


def _load_bundle(name: str, fallback_version: str = "2022.3.62f2"):
    import io
    import UnityPy
    UnityPy.config.FALLBACK_UNITY_VERSION = fallback_version
    path = _bundle_path(name)
    if not path.exists():
        raise FileNotFoundError(f"bundle '{name}' is not in {DATA}")
    return UnityPy.load(io.BytesIO(pjsk_bundle.decrypt_bytes(path.read_bytes())))


@mcp.tool()
def status() -> dict:
    """Where the ProSek project lives and how much of the game is cached."""
    manifest = _manifest().get("bundles", {})
    songs = VIEWER / "Assets" / "StreamingAssets" / "prosek" / "songs.json"
    song_count = master_count = 0
    if songs.exists():
        song_count = len(json.loads(songs.read_text(encoding="utf-8")).get("songs", []))
    if MASTER.exists():
        master_count = len(list(MASTER.glob("*.json")))
    files = sum(1 for _ in DATA.rglob("*")) if DATA.exists() else 0
    return {
        "root": str(ROOT),
        "bundle_store": str(DATA),
        "bundles_in_manifest": len(manifest),
        "files_in_store": files,
        "master_tables": master_count,
        "songs": song_count,
        "dump_exists": DUMP_CS.exists(),
        "device": _serial() or "none",
    }


@mcp.tool()
def adb_devices() -> dict:
    """List connected Android devices and the serial the tools will use."""
    out = _run(["adb", "devices"], 15)
    return {"serial": _serial(), "devices": out["out"], "error": out["err"]}


@mcp.tool()
def adb_shell(command: str, timeout: int = 60) -> dict:
    """Run a read-only shell command on the MuMu emulator."""
    return _adb("shell", command, timeout=timeout)


@mcp.tool()
def catalog_search(pattern: str, limit: int = 40) -> dict:
    """Find bundle names containing a substring (case insensitive)."""
    manifest = _manifest().get("bundles", {})
    needle = pattern.lower()
    hits = [name for name in manifest if needle in name.lower()]
    hits.sort()
    return {"matches": len(hits), "items": [
        {"name": n, **{k: v for k, v in manifest[n].items()
                       if k in ("cacheDirectoryName", "cacheFileName", "fileSize", "category")}}
        for n in hits[:limit]
    ]}


@mcp.tool()
def bundle_info(name: str) -> dict:
    """Resolve a logical bundle name to its content-addressed file and manifest entry."""
    path = _bundle_path(name)
    entry = _manifest().get("bundles", {}).get(name)
    return {"name": name, "path": str(path), "exists": path.exists(),
            "size": path.stat().st_size if path.exists() else 0, "manifest": entry}


@mcp.tool()
def inspect_bundle(name: str, object_type: str = "", limit: int = 40) -> dict:
    """Decrypt a bundle and list its objects, optionally filtered by Unity type name."""
    try:
        env = _load_bundle(name)
    except Exception as e:  # noqa: BLE001 - report loader failures to the caller
        return {"ok": False, "error": str(e)}
    from collections import Counter
    objects = list(env.objects)
    counts = Counter(o.type.name for o in objects)
    selected = [o for o in objects if not object_type or object_type.lower() in o.type.name.lower()]
    items = []
    for o in selected[:limit]:
        label = ""
        try:
            label = o.peek_name() or ""
        except Exception:  # noqa: BLE001 - many types have no readable name
            pass
        items.append({"type": o.type.name, "path_id": o.path_id, "name": label})
    return {"ok": True, "objects": len(objects), "types": dict(counts),
            "selected": len(selected), "items": items}


@mcp.tool()
def master_tables() -> list[str]:
    """List the decrypted master-data table names."""
    return sorted(p.stem for p in MASTER.glob("*.json"))


@mcp.tool()
def master_table(name: str, limit: int = 20, where: str = "") -> dict:
    """Read rows from one master JSON table, with an optional 'key=value' filter."""
    path = MASTER / f"{name}.json"
    if not path.exists():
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
    """Song metadata plus its 3D MV data and the bundles it needs."""
    songs_path = VIEWER / "Assets" / "StreamingAssets" / "prosek" / "songs.json"
    if not songs_path.exists():
        return {"ok": False, "error": "songs.json missing"}
    songs = json.loads(songs_path.read_text(encoding="utf-8")).get("songs", [])
    song = next((s for s in songs if s.get("id") == music_id), None)
    if song is None:
        return {"ok": False, "error": f"no song {music_id}"}
    mv_path = CATALOG / "mv_data" / f"{music_id:04d}.json"
    mv = json.loads(mv_path.read_text(encoding="utf-8")) if mv_path.exists() else None
    bundles = [song.get(k) for k in ("jacketBundle", "cameraBundle", "characterBundle",
                                     "mvDataBundle", "stageBundle") if song.get(k)]
    if mv:
        bundles.append(f"live_pv/timeline/{music_id:04d}/effect")
        bundles.append(f"live_pv/timeline/{music_id:04d}/light")
    return {"ok": True, "song": song, "mv_data": mv,
            "bundles": [{"name": b, "cached": _bundle_path(b).exists()} for b in bundles]}


@mcp.tool()
def dump_type(name: str, limit: int = 120) -> dict:
    """Find a type in the Il2Cpp dump.cs and return its declaration."""
    if not DUMP_CS.exists():
        return {"ok": False, "error": "dump.cs missing"}
    pattern = re.compile(r"^(?:public |internal )?(?:sealed |abstract |static )*(?:class|struct|enum|interface)\s+"
                         + re.escape(name) + r"\b")
    lines = DUMP_CS.read_text(encoding="utf-8", errors="replace").splitlines()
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
    """Search the Il2Cpp dump for a regex, returning matching lines with numbers."""
    if not DUMP_CS.exists():
        return {"ok": False, "error": "dump.cs missing"}
    try:
        rx = re.compile(pattern, re.IGNORECASE)
    except re.error as e:
        return {"ok": False, "error": f"bad regex: {e}"}
    hits = []
    for number, line in enumerate(DUMP_CS.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
        if rx.search(line):
            hits.append({"line": number, "text": line.strip()})
            if len(hits) >= limit:
                break
    return {"ok": True, "hits": hits}


@mcp.tool()
def pull_bundle(name: str) -> dict:
    """Pull one missing bundle from the game's device store into the local cache."""
    entry = _manifest().get("bundles", {}).get(name)
    if entry is None:
        return {"ok": False, "error": f"bundle '{name}' is not in the manifest"}
    remote = ("/sdcard/Android/data/" + PACKAGE + "/files/data/"
              + entry["cacheDirectoryName"] + "/" + entry["cacheFileName"])
    local = _bundle_path(name)
    local.parent.mkdir(parents=True, exist_ok=True)
    return _adb("pull", remote, str(local), timeout=300)


@mcp.tool()
def sync_store(dry_run: bool = True, workers: int = 6) -> dict:
    """Mirror newly downloaded game bundles from the device into cache/data."""
    cmd = [sys.executable, "-I", str(TOOLS / "sync_store.py")]
    if dry_run:
        cmd.append("--dry-run")
    cmd += ["--workers", str(workers)]
    return _run(cmd, timeout=1200)


@mcp.tool()
def make_desktop_store(song_id: int = 1) -> dict:
    """Rebuild bundles for Windows (platform 19 + transparent textures) for one song."""
    cmd = [sys.executable, "-I", str(TOOLS / "make_desktop_bundles.py"), "--song", str(song_id)]
    return _run(cmd, timeout=1800)


if __name__ == "__main__":
    mcp.run()
