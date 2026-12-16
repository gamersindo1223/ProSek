"""Local HTTP server for the ProSek FBX / glTF parity inspection viewer.

Serves `tools/fbx_viewer/index.html`, vendored Three.js ESM modules, and exported
`.fbx` / `.glb` files from `decoded/exports/` alongside binary summary inspection
endpoints powered by `read_fbx_summary` and `read_glb_summary`.
"""

from __future__ import annotations

import argparse
import json
import mimetypes
import sys
import urllib.parse
import webbrowser
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from src.core.exporters import read_fbx_summary, read_glb_summary  # noqa: E402

VIEWER_DIR = Path(__file__).resolve().parent
VENDOR_DIR = VIEWER_DIR / "vendor"
EXPORTS_DIR = REPO_ROOT / "decoded" / "exports"

mimetypes.add_type("application/javascript", ".js")
mimetypes.add_type("application/javascript", ".mjs")
mimetypes.add_type("text/css", ".css")
mimetypes.add_type("application/octet-stream", ".fbx")
mimetypes.add_type("model/gltf-binary", ".glb")


def _safe_under(base: Path, rel_path: str) -> Path | None:
    clean = urllib.parse.unquote(rel_path).lstrip("/")
    if not clean or ".." in Path(clean).parts:
        return None
    target = (base / clean).resolve()
    try:
        target.relative_to(base.resolve())
    except ValueError:
        return None
    return target


def _list_exports(exports_dir: Path) -> list[dict[str, Any]]:
    if not exports_dir.is_dir():
        return []
    entries: list[dict[str, Any]] = []
    for p in exports_dir.iterdir():
        if p.is_file() and p.suffix.lower() in (".fbx", ".glb"):
            st = p.stat()
            entries.append(
                {
                    "name": p.name,
                    "ext": p.suffix.lower().lstrip("."),
                    "bytes": st.st_size,
                    "mtime": st.st_mtime,
                }
            )
    entries.sort(key=lambda e: (e["name"] != "dancer_0001.fbx", -e["mtime"], e["name"]))
    return entries


def make_handler(exports_dir: Path):
    class ViewerHandler(BaseHTTPRequestHandler):
        def log_message(self, format: str, *args: Any) -> None:  # noqa: A003
            return

        def _send_bytes(self, body: bytes, content_type: str, status: int = HTTPStatus.OK) -> None:
            self.send_response(status)
            self.send_header("Content-Type", content_type)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)

        def _send_json(self, obj: Any, status: int = HTTPStatus.OK) -> None:
            raw = json.dumps(obj, ensure_ascii=False).encode("utf-8")
            self._send_bytes(raw, "application/json; charset=utf-8", status=status)

        def _serve_file(self, path: Path) -> None:
            if not path.is_file():
                self._send_json({"error": f"Not found: {path.name}"}, status=HTTPStatus.NOT_FOUND)
                return
            ctype, _ = mimetypes.guess_type(str(path))
            if path.suffix.lower() in (".js", ".mjs"):
                ctype = "application/javascript; charset=utf-8"
            elif path.suffix.lower() == ".html":
                ctype = "text/html; charset=utf-8"
            elif not ctype:
                ctype = "application/octet-stream"
            self._send_bytes(path.read_bytes(), ctype)

        def do_GET(self) -> None:  # noqa: N802
            parsed = urllib.parse.urlparse(self.path)
            route = parsed.path

            if route in ("/", "/index.html"):
                self._serve_file(VIEWER_DIR / "index.html")
                return

            if route == "/api/exports":
                self._send_json({"exports": _list_exports(exports_dir), "exports_dir": exports_dir.name})
                return

            if route == "/api/summary":
                qs = urllib.parse.parse_qs(parsed.query)
                fname = (qs.get("file") or [""])[0]
                target = _safe_under(exports_dir, fname)
                if target is None or not target.is_file():
                    self._send_json({"error": "File not found"}, status=HTTPStatus.NOT_FOUND)
                    return
                try:
                    ext = target.suffix.lower()
                    summary = read_fbx_summary(target) if ext == ".fbx" else read_glb_summary(target)
                    self._send_json({"file": target.name, "ext": ext.lstrip("."), "summary": summary})
                except Exception as exc:
                    self._send_json({"error": str(exc)}, status=HTTPStatus.INTERNAL_SERVER_ERROR)
                return

            if route.startswith("/vendor/"):
                target = _safe_under(VENDOR_DIR, route[len("/vendor/") :])
                if target is None:
                    self._send_json({"error": "Invalid vendor path"}, status=HTTPStatus.BAD_REQUEST)
                    return
                self._serve_file(target)
                return

            if route.startswith("/exports/"):
                target = _safe_under(exports_dir, route[len("/exports/") :])
                if target is None:
                    self._send_json({"error": "Invalid export path"}, status=HTTPStatus.BAD_REQUEST)
                    return
                self._serve_file(target)
                return

            self._send_json({"error": f"Unknown route: {route}"}, status=HTTPStatus.NOT_FOUND)

    return ViewerHandler


def main() -> int:
    ap = argparse.ArgumentParser(description="Serve the ProSek FBX / GLB parity inspection viewer.")
    ap.add_argument("--host", default="127.0.0.1", help="Bind address (default: 127.0.0.1)")
    ap.add_argument("--port", type=int, default=8765, help="Port (default: 8765)")
    ap.add_argument("--exports-dir", type=Path, default=EXPORTS_DIR, help="Directory with .fbx / .glb exports")
    ap.add_argument("--file", default="", help="Optional initial export filename to open")
    ap.add_argument("--open", action="store_true", help="Open the viewer in the default browser")
    args = ap.parse_args()

    exports_dir = args.exports_dir.resolve()
    server = ThreadingHTTPServer((args.host, args.port), make_handler(exports_dir))
    query = f"?file={urllib.parse.quote(args.file)}" if args.file else ""
    scheme = "http"
    url = f"{scheme}://{args.host}:{args.port}/{query}"
    print(f"[ProSek FBX Viewer] Serving {exports_dir} at {url}", flush=True)
    if args.open:
        webbrowser.open(url)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
