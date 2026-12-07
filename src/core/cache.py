"""Two-tier asset cache (Memory LRU + Disk Cache), LazyCatalog, and async batch loader (`PLAN.md` §9)."""

from __future__ import annotations

import hashlib
import json
import os
import struct
import tempfile
import threading
import time
from collections import OrderedDict
from concurrent.futures import Future, ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Callable, Generic, TypeVar

import msgpack
import numpy as np

from src.core.config import GameConfig, load_game_config
from src.core.errors import AssetParseError
from src.core.unity_assets import (
    ParsedAnimation,
    ParsedMaterial,
    ParsedModel,
    ParsedSubMesh,
    ParsedTexture,
    TransformNode,
    TransformTrack,
    UnityAssetParser,
)
from src.game.pjsekai import (
    BundleContainerCodec,
    Live2DMocParser,
    ManifestParser,
    resolve_store_file,
)

K = TypeVar("K")
V = TypeVar("V")

CACHE_FILE_MAGIC = b"PSKC\x01"


class AssetLoadCancelledError(RuntimeError):
    """Raised when an asynchronous or streaming asset load is cancelled via cancel_event."""


def sha256_file_chunked(
    path: Path,
    *,
    chunk_size: int = 262144,
    cancel_event: threading.Event | None = None,
) -> str:
    """Compute SHA-256 of `path` using fixed-size streaming reads without full-file buffering."""
    if not path.is_file():
        raise FileNotFoundError(f"Cannot hash missing file: {path}")
    h = hashlib.sha256()
    with path.open("rb") as fh:
        while True:
            if cancel_event is not None and cancel_event.is_set():
                raise AssetLoadCancelledError(f"Cancelled while hashing {path}")
            chunk = fh.read(chunk_size)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


class MemoryLRUCache(Generic[K, V]):
    """Thread-safe bounded in-memory LRU cache."""

    def __init__(self, max_entries: int) -> None:
        if max_entries <= 0:
            raise ValueError(f"max_entries must be > 0, got {max_entries}")
        self.max_entries = int(max_entries)
        self._lock = threading.RLock()
        self._items: OrderedDict[K, V] = OrderedDict()
        self.hits = 0
        self.misses = 0
        self.evictions = 0

    def __len__(self) -> int:
        with self._lock:
            return len(self._items)

    def get(self, key: K) -> V | None:
        with self._lock:
            if key not in self._items:
                self.misses += 1
                return None
            self._items.move_to_end(key)
            self.hits += 1
            return self._items[key]

    def put(self, key: K, value: V) -> None:
        with self._lock:
            if key in self._items:
                self._items.move_to_end(key)
                self._items[key] = value
                return
            self._items[key] = value
            while len(self._items) > self.max_entries:
                self._items.popitem(last=False)
                self.evictions += 1

    def invalidate(self, key: K) -> bool:
        with self._lock:
            return self._items.pop(key, None) is not None

    def clear(self) -> None:
        with self._lock:
            self._items.clear()


class DiskAssetCache:
    """Disk cache keyed by `sha256(namespace + bundle_sha256 + pipeline_version)` with LRU size eviction."""

    def __init__(
        self,
        cfg: GameConfig | None = None,
        *,
        cache_dir: Path | None = None,
        pipeline_version: str | None = None,
        max_disk_bytes: int | None = None,
    ) -> None:
        self.cfg = cfg or load_game_config()
        cache_cfg = self.cfg.raw["cache"]
        self.cache_dir = cache_dir or (self.cfg.root / str(cache_cfg["disk_cache_dir"]))
        self.pipeline_version = pipeline_version or str(cache_cfg["pipeline_version"])
        self.max_disk_bytes = (
            int(max_disk_bytes)
            if max_disk_bytes is not None
            else int(cache_cfg["max_disk_mb"]) * 1024 * 1024
        )
        self.stream_chunk_bytes = int(cache_cfg["stream_chunk_bytes"])
        self._lock = threading.RLock()
        self.hits = 0
        self.misses = 0
        self.evictions = 0

    def make_key(self, namespace: str, bundle_sha256: str) -> str:
        raw = f"{namespace}:{bundle_sha256}:{self.pipeline_version}".encode("utf-8")
        return hashlib.sha256(raw).hexdigest()

    def path_for_key(self, key: str) -> Path:
        return self.cache_dir / key[:2] / f"{key}.cache"

    def get_bytes(self, namespace: str, bundle_sha256: str) -> bytes | None:
        key = self.make_key(namespace, bundle_sha256)
        path = self.path_for_key(key)
        with self._lock:
            if not path.is_file():
                self.misses += 1
                return None
            try:
                raw = path.read_bytes()
                if len(raw) < 9 or raw[:5] != CACHE_FILE_MAGIC:
                    path.unlink(missing_ok=True)
                    self.misses += 1
                    return None
                meta_len = struct.unpack_from("<I", raw, 5)[0]
                if 9 + meta_len > len(raw):
                    path.unlink(missing_ok=True)
                    self.misses += 1
                    return None
                meta = json.loads(raw[9 : 9 + meta_len].decode("utf-8"))
                if (
                    meta.get("namespace") != namespace
                    or meta.get("bundle_sha256") != bundle_sha256
                    or meta.get("pipeline_version") != self.pipeline_version
                ):
                    path.unlink(missing_ok=True)
                    self.misses += 1
                    return None
                now = time.time()
                os.utime(path, (now, now))
                self.hits += 1
                return raw[9 + meta_len :]
            except OSError:
                self.misses += 1
                return None

    def put_bytes(self, namespace: str, bundle_sha256: str, payload: bytes) -> Path:
        key = self.make_key(namespace, bundle_sha256)
        dest = self.path_for_key(key)
        meta = {
            "namespace": namespace,
            "bundle_sha256": bundle_sha256,
            "pipeline_version": self.pipeline_version,
            "payload_len": len(payload),
            "created_unix": time.time(),
        }
        meta_bytes = json.dumps(meta, separators=(",", ":"), sort_keys=True).encode("utf-8")
        header = CACHE_FILE_MAGIC + struct.pack("<I", len(meta_bytes)) + meta_bytes

        with self._lock:
            dest.parent.mkdir(parents=True, exist_ok=True)
            fd, tmp_name = tempfile.mkstemp(dir=str(dest.parent), prefix=".tmp_", suffix=".cache")
            try:
                with os.fdopen(fd, "wb") as fh:
                    fh.write(header)
                    fh.write(payload)
                os.replace(tmp_name, dest)
            finally:
                if os.path.exists(tmp_name):
                    try:
                        os.unlink(tmp_name)
                    except OSError:
                        pass
            self._enforce_budget_locked(preserve=dest)
        return dest

    def total_bytes(self) -> int:
        if not self.cache_dir.is_dir():
            return 0
        return sum(p.stat().st_size for p in self.cache_dir.rglob("*.cache") if p.is_file())

    def _enforce_budget_locked(self, *, preserve: Path | None = None) -> None:
        if not self.cache_dir.is_dir():
            return
        entries: list[tuple[int, int, Path]] = []
        total = 0
        for p in self.cache_dir.rglob("*.cache"):
            try:
                st = p.stat()
            except OSError:
                continue
            total += st.st_size
            entries.append((st.st_mtime_ns, st.st_size, p))

        if total <= self.max_disk_bytes:
            return

        entries.sort(key=lambda item: item[0])
        for _, sz, victim in entries:
            if total <= self.max_disk_bytes:
                break
            if preserve is not None and victim.resolve() == preserve.resolve() and sz <= self.max_disk_bytes:
                continue
            try:
                victim.unlink(missing_ok=True)
                total -= sz
                self.evictions += 1
            except OSError:
                continue


def _pack_ndarray(arr: np.ndarray | None) -> dict[str, Any] | None:
    if arr is None:
        return None
    contig = np.ascontiguousarray(arr)
    return {
        "dtype": str(contig.dtype),
        "shape": list(contig.shape),
        "data": contig.tobytes(),
    }


def _unpack_ndarray(blob: dict[str, Any] | None) -> np.ndarray | None:
    if blob is None:
        return None
    dtype = np.dtype(blob["dtype"])
    shape = tuple(int(x) for x in blob["shape"])
    return np.frombuffer(blob["data"], dtype=dtype).reshape(shape).copy()


def _serialize_model(model: ParsedModel) -> bytes:
    payload = {
        "name": model.name,
        "worst_bind_delta_m": float(model.worst_bind_delta_m),
        "nodes": [
            {
                "index": n.index,
                "name": n.name,
                "parent_index": n.parent_index,
                "path": n.path,
                "path_crc32": n.path_crc32,
                "local_position": list(n.local_position),
                "local_rotation": list(n.local_rotation),
                "local_scale": list(n.local_scale),
                "world_matrix": _pack_ndarray(n.world_matrix),
            }
            for n in model.nodes
        ],
        "meshes": [
            {
                "name": m.name,
                "positions": _pack_ndarray(m.positions),
                "normals": _pack_ndarray(m.normals),
                "uv0": _pack_ndarray(m.uv0),
                "indices": _pack_ndarray(m.indices),
                "joints": _pack_ndarray(m.joints),
                "weights": _pack_ndarray(m.weights),
                "bindposes": _pack_ndarray(m.bindposes),
                "bone_node_indices": list(m.bone_node_indices),
                "material_name": m.material_name,
            }
            for m in model.meshes
        ],
        "materials": {
            k: {
                "name": v.name,
                "shader_name": v.shader_name,
                "base_color": list(v.base_color),
                "albedo_texture": v.albedo_texture,
                "alpha_mode": v.alpha_mode,
                "alpha_cutoff": v.alpha_cutoff,
                "is_additive": v.is_additive,
            }
            for k, v in model.materials.items()
        },
        "textures": {
            k: {
                "name": t.name,
                "width": t.width,
                "height": t.height,
                "format_id": t.format_id,
                "format_name": t.format_name,
                "mip_count": t.mip_count,
                "rgba_bytes": t.rgba_bytes,
                "png_bytes": t._png_bytes,
            }
            for k, t in model.textures.items()
        },
    }
    return msgpack.packb(payload, use_bin_type=True)


def _deserialize_model(raw: bytes) -> ParsedModel:
    d = msgpack.unpackb(raw, raw=False)
    nodes = [
        TransformNode(
            index=int(n["index"]),
            name=str(n["name"]),
            parent_index=int(n["parent_index"]),
            path=str(n["path"]),
            path_crc32=int(n["path_crc32"]),
            local_position=tuple(float(x) for x in n["local_position"]),
            local_rotation=tuple(float(x) for x in n["local_rotation"]),
            local_scale=tuple(float(x) for x in n["local_scale"]),
            world_matrix=_unpack_ndarray(n["world_matrix"]),
        )
        for n in d["nodes"]
    ]
    meshes = [
        ParsedSubMesh(
            name=str(m["name"]),
            positions=_unpack_ndarray(m["positions"]),
            normals=_unpack_ndarray(m["normals"]),
            uv0=_unpack_ndarray(m["uv0"]),
            indices=_unpack_ndarray(m["indices"]),
            joints=_unpack_ndarray(m["joints"]),
            weights=_unpack_ndarray(m["weights"]),
            bindposes=_unpack_ndarray(m["bindposes"]),
            bone_node_indices=[int(x) for x in m["bone_node_indices"]],
            material_name=m["material_name"],
        )
        for m in d["meshes"]
    ]
    materials = {
        str(k): ParsedMaterial(
            name=str(v["name"]),
            shader_name=str(v["shader_name"]),
            base_color=tuple(float(x) for x in v["base_color"]),
            albedo_texture=v["albedo_texture"],
            alpha_mode=str(v["alpha_mode"]),
            alpha_cutoff=float(v["alpha_cutoff"]),
            is_additive=bool(v["is_additive"]),
        )
        for k, v in d["materials"].items()
    }
    textures = {
        str(k): ParsedTexture(
            name=str(t["name"]),
            width=int(t["width"]),
            height=int(t["height"]),
            format_id=int(t["format_id"]),
            format_name=str(t["format_name"]),
            mip_count=int(t["mip_count"]),
            rgba_bytes=bytes(t["rgba_bytes"]),
            png_bytes=bytes(t["png_bytes"]) if t.get("png_bytes") is not None else None,
        )
        for k, t in d["textures"].items()
    }
    return ParsedModel(
        name=str(d["name"]),
        nodes=nodes,
        meshes=meshes,
        materials=materials,
        textures=textures,
        worst_bind_delta_m=float(d.get("worst_bind_delta_m", 0.0)),
    )


def _serialize_textures(textures: list[ParsedTexture]) -> bytes:
    payload = [
        {
            "name": t.name,
            "width": t.width,
            "height": t.height,
            "format_id": t.format_id,
            "format_name": t.format_name,
            "mip_count": t.mip_count,
            "rgba_bytes": t.rgba_bytes,
            "png_bytes": t.png_bytes,
        }
        for t in textures
    ]
    return msgpack.packb(payload, use_bin_type=True)


def _deserialize_textures(raw: bytes) -> list[ParsedTexture]:
    items = msgpack.unpackb(raw, raw=False)
    return [
        ParsedTexture(
            name=str(t["name"]),
            width=int(t["width"]),
            height=int(t["height"]),
            format_id=int(t["format_id"]),
            format_name=str(t["format_name"]),
            mip_count=int(t["mip_count"]),
            rgba_bytes=bytes(t["rgba_bytes"]),
            png_bytes=bytes(t["png_bytes"]) if t.get("png_bytes") is not None else None,
        )
        for t in items
    ]


def _serialize_animations(anims: list[ParsedAnimation]) -> bytes:
    payload = [
        {
            "name": a.name,
            "duration": float(a.duration),
            "sample_rate": float(a.sample_rate),
            "is_looping": bool(a.is_looping),
            "binding_count": int(a.binding_count),
            "tracks": [
                {
                    "path_crc32": int(tr.path_crc32),
                    "attribute": int(tr.attribute),
                    "times": _pack_ndarray(tr.times),
                    "values": _pack_ndarray(tr.values),
                }
                for tr in a.tracks
            ],
        }
        for a in anims
    ]
    return msgpack.packb(payload, use_bin_type=True)


def _deserialize_animations(raw: bytes) -> list[ParsedAnimation]:
    items = msgpack.unpackb(raw, raw=False)
    return [
        ParsedAnimation(
            name=str(a["name"]),
            duration=float(a["duration"]),
            sample_rate=float(a["sample_rate"]),
            is_looping=bool(a["is_looping"]),
            binding_count=int(a["binding_count"]),
            tracks=[
                TransformTrack(
                    path_crc32=int(tr["path_crc32"]),
                    attribute=int(tr["attribute"]),
                    times=_unpack_ndarray(tr["times"]),
                    values=_unpack_ndarray(tr["values"]),
                )
                for tr in a["tracks"]
            ],
        )
        for a in items
    ]


@dataclass(frozen=True, slots=True)
class CatalogEntry:
    """Lightweight metadata entry loaded without touching or decoding bundle payloads."""

    name: str
    category: str
    asset_type: str
    size: int
    bundle_hash: str
    cached: bool


class LazyCatalog:
    """Metadata-first manifest reader (`PLAN.md` §9): loads catalog metadata in <500ms without opening bundles."""

    def __init__(self, cfg: GameConfig | None = None) -> None:
        self.cfg = cfg or load_game_config()
        self._entries: list[CatalogEntry] = []
        self._by_name: dict[str, CatalogEntry] = {}
        self.version: str = ""
        self.loaded = False

    @property
    def count(self) -> int:
        return len(self._entries)

    @staticmethod
    def _classify(bundle_name: str) -> tuple[str, str]:
        prefix = bundle_name.split("/", 1)[0] if "/" in bundle_name else "root"
        if "/model/" in bundle_name or bundle_name.startswith("live_pv/model/"):
            atype = "model"
        elif bundle_name.startswith(("character/member", "music/jacket", "thumbnail/", "stamp/", "comic/")):
            atype = "texture"
        elif "/timeline/" in bundle_name or "/motion/" in bundle_name:
            atype = "animation"
        elif bundle_name.startswith(("music/long/", "music/short/", "sound/")):
            atype = "audio"
        elif bundle_name.startswith("live2d/"):
            atype = "live2d"
        elif bundle_name.startswith("live/2dmode/"):
            atype = "video"
        elif bundle_name.startswith("shader/"):
            atype = "shader"
        else:
            atype = "other"
        return prefix, atype

    def load_metadata(self, *, index_path: Path | None = None, manifest_path: Path | None = None) -> int:
        """Load lightweight catalog metadata from `manifest_index.json` or raw `AssetBundleInfo`."""
        if index_path is None:
            viewer_json = self.cfg.root / str(self.cfg.raw["paths"]["viewer_data_json"])
            candidate = viewer_json.parent / "manifest_index.json"
            if candidate.is_file():
                index_path = candidate

        entries: list[CatalogEntry] = []
        by_name: dict[str, CatalogEntry] = {}

        if index_path is not None and index_path.is_file():
            doc = json.loads(index_path.read_text(encoding="utf-8"))
            self.version = str(doc.get("version", ""))
            rows = doc.get("bundles") if "bundles" in doc else doc.get("entries", ())
            for row in rows:
                bname = str(row["name"])
                raw_type = str(row.get("type", ""))
                raw_cat = str(row.get("category") or row.get("group") or "")
                if not raw_type or raw_type == "bundle":
                    _, raw_type = self._classify(bname)
                if not raw_cat:
                    raw_cat, _ = self._classify(bname)
                entry = CatalogEntry(
                    name=bname,
                    category=raw_cat,
                    asset_type=raw_type,
                    size=int(row.get("size", 0)),
                    bundle_hash=str(row.get("hash", "")),
                    cached=bool(row.get("cached", False)),
                )
                entries.append(entry)
                by_name[entry.name] = entry
        else:
            mpath = manifest_path or self.cfg.artifact_path("asset_bundle_info")
            info = ManifestParser(self.cfg).parse_bytes(mpath.read_bytes(), source=mpath)
            self.version = info.version
            for bname, elem in info.bundles.items():
                cat, atype = self._classify(bname)
                entry = CatalogEntry(
                    name=bname,
                    category=cat,
                    asset_type=atype,
                    size=int(elem.file_size),
                    bundle_hash=str(elem.hash),
                    cached=False,
                )
                entries.append(entry)
                by_name[bname] = entry

        self._entries = entries
        self._by_name = by_name
        self.loaded = True
        return len(entries)

    def get(self, bundle_name: str) -> CatalogEntry | None:
        if not self.loaded:
            self.load_metadata()
        return self._by_name.get(bundle_name)

    def search(
        self,
        *,
        query: str = "",
        category: str = "",
        asset_type: str = "",
        cached_only: bool = False,
        limit: int = 200,
    ) -> list[CatalogEntry]:
        if not self.loaded:
            self.load_metadata()
        q = query.strip().lower()
        cat = category.strip().lower()
        atype = asset_type.strip().lower()
        out: list[CatalogEntry] = []
        for entry in self._entries:
            if cached_only and not entry.cached:
                continue
            if cat and entry.category.lower() != cat:
                continue
            if atype and entry.asset_type.lower() != atype:
                continue
            if q and q not in entry.name.lower():
                continue
            out.append(entry)
            if len(out) >= limit:
                break
        return out


class CachedAssetLoader:
    """Two-tier cached loader (`MemoryLRUCache` + `DiskAssetCache`) with async progress & cancel."""

    def __init__(
        self,
        cfg: GameConfig | None = None,
        *,
        disk_cache: DiskAssetCache | None = None,
        memory_lru_entries: int | None = None,
    ) -> None:
        self.cfg = cfg or load_game_config()
        cap = memory_lru_entries if memory_lru_entries is not None else int(self.cfg.raw["cache"]["memory_lru_entries"])
        self.memory_cache: MemoryLRUCache[str, Any] = MemoryLRUCache(cap)
        self.disk_cache = disk_cache or DiskAssetCache(self.cfg)
        self.codec = BundleContainerCodec(self.cfg)
        self.unity_parser = UnityAssetParser(self.cfg)
        self.live2d_parser = Live2DMocParser(self.cfg)
        self.stream_chunk_bytes = int(self.cfg.raw["cache"]["stream_chunk_bytes"])
        self.cold_loads = 0

    def _resolve_path(self, bundle_or_path: str | Path) -> Path:
        if isinstance(bundle_or_path, Path):
            return bundle_or_path
        p = Path(bundle_or_path)
        if p.is_file():
            return p
        return resolve_store_file(bundle_or_path, self.cfg)

    def _bundle_hash(self, path: Path, *, cancel_event: threading.Event | None = None) -> str:
        return sha256_file_chunked(path, chunk_size=self.stream_chunk_bytes, cancel_event=cancel_event)

    def load_unityfs_payload(
        self,
        bundle_or_path: str | Path,
        *,
        cancel_event: threading.Event | None = None,
    ) -> bytes:
        path = self._resolve_path(bundle_or_path)
        bhash = self._bundle_hash(path, cancel_event=cancel_event)
        mem_key = f"unityfs:{bhash}:{self.disk_cache.pipeline_version}"
        hit = self.memory_cache.get(mem_key)
        if hit is not None:
            return hit

        disk_hit = self.disk_cache.get_bytes("unityfs", bhash)
        if disk_hit is not None:
            self.memory_cache.put(mem_key, disk_hit)
            return disk_hit

        if cancel_event is not None and cancel_event.is_set():
            raise AssetLoadCancelledError(f"Cancelled before decrypting {path}")
        import io

        buf = io.BytesIO()
        self.codec.stream_decrypt_file(path, buf, chunk_size=self.stream_chunk_bytes)
        payload = buf.getvalue()
        self.codec.parse_unityfs_header(payload, source=path)
        self.cold_loads += 1
        self.disk_cache.put_bytes("unityfs", bhash, payload)
        self.memory_cache.put(mem_key, payload)
        return payload

    def load_model(
        self,
        bundle_or_path: str | Path,
        *,
        cancel_event: threading.Event | None = None,
    ) -> ParsedModel:
        path = self._resolve_path(bundle_or_path)
        bhash = self._bundle_hash(path, cancel_event=cancel_event)
        mem_key = f"model:{bhash}:{self.disk_cache.pipeline_version}"
        hit = self.memory_cache.get(mem_key)
        if hit is not None:
            return hit

        disk_hit = self.disk_cache.get_bytes("model", bhash)
        if disk_hit is not None:
            model = _deserialize_model(disk_hit)
            self.memory_cache.put(mem_key, model)
            return model

        if cancel_event is not None and cancel_event.is_set():
            raise AssetLoadCancelledError(f"Cancelled before parsing model {path}")
        model = self.unity_parser.parse_model_bundle(path)
        self.cold_loads += 1
        self.disk_cache.put_bytes("model", bhash, _serialize_model(model))
        self.memory_cache.put(mem_key, model)
        return model

    def load_merged_character(
        self,
        character_id: int,
        *,
        costume_id: int = 1,
        face_id: int | None = None,
        cancel_event: threading.Event | None = None,
    ) -> ParsedModel:
        templates = self.cfg.raw["bundles"]["templates"]
        face_name = f"{(face_id or costume_id):04d}"
        face_bundle = templates["character_face_v2"].format(character_id=character_id, face_name=face_name)
        body_bundle = None
        for variant in self.cfg.raw["bundles"]["body_variants"]:
            cand = templates["character_body_v2"].format(
                character_id=character_id,
                costume_id=costume_id,
                variant=variant,
            )
            if resolve_store_file(cand, self.cfg).is_file():
                body_bundle = cand
                break
        if body_bundle is None:
            raise AssetParseError(
                "CharacterModel.body_bundle",
                expected=f"existing body bundle for character={character_id}",
                actual="none",
            )
        body_path = resolve_store_file(body_bundle, self.cfg)
        face_path = resolve_store_file(face_bundle, self.cfg)
        combined_hash = hashlib.sha256(
            f"{self._bundle_hash(body_path, cancel_event=cancel_event)}:{self._bundle_hash(face_path, cancel_event=cancel_event)}".encode(
                "utf-8"
            )
        ).hexdigest()

        mem_key = f"char_model:{combined_hash}:{self.disk_cache.pipeline_version}"
        hit = self.memory_cache.get(mem_key)
        if hit is not None:
            return hit

        disk_hit = self.disk_cache.get_bytes("char_model", combined_hash)
        if disk_hit is not None:
            model = _deserialize_model(disk_hit)
            self.memory_cache.put(mem_key, model)
            return model

        if cancel_event is not None and cancel_event.is_set():
            raise AssetLoadCancelledError(f"Cancelled before merging character {character_id}")
        model = self.unity_parser.load_merged_character_model(
            character_id,
            costume_id=costume_id,
        )
        self.cold_loads += 1
        self.disk_cache.put_bytes("char_model", combined_hash, _serialize_model(model))
        self.memory_cache.put(mem_key, model)
        return model

    def load_textures(
        self,
        bundle_or_path: str | Path,
        *,
        cancel_event: threading.Event | None = None,
    ) -> list[ParsedTexture]:
        path = self._resolve_path(bundle_or_path)
        bhash = self._bundle_hash(path, cancel_event=cancel_event)
        mem_key = f"textures:{bhash}:{self.disk_cache.pipeline_version}"
        hit = self.memory_cache.get(mem_key)
        if hit is not None:
            return hit

        disk_hit = self.disk_cache.get_bytes("textures", bhash)
        if disk_hit is not None:
            textures = _deserialize_textures(disk_hit)
            self.memory_cache.put(mem_key, textures)
            return textures

        if cancel_event is not None and cancel_event.is_set():
            raise AssetLoadCancelledError(f"Cancelled before decoding textures {path}")
        textures = self.unity_parser.parse_textures(path)
        self.cold_loads += 1
        self.disk_cache.put_bytes("textures", bhash, _serialize_textures(textures))
        self.memory_cache.put(mem_key, textures)
        return textures

    def load_animations(
        self,
        bundle_or_path: str | Path,
        *,
        cancel_event: threading.Event | None = None,
    ) -> list[ParsedAnimation]:
        path = self._resolve_path(bundle_or_path)
        bhash = self._bundle_hash(path, cancel_event=cancel_event)
        mem_key = f"animations:{bhash}:{self.disk_cache.pipeline_version}"
        hit = self.memory_cache.get(mem_key)
        if hit is not None:
            return hit

        disk_hit = self.disk_cache.get_bytes("animations", bhash)
        if disk_hit is not None:
            anims = _deserialize_animations(disk_hit)
            self.memory_cache.put(mem_key, anims)
            return anims

        if cancel_event is not None and cancel_event.is_set():
            raise AssetLoadCancelledError(f"Cancelled before parsing animations {path}")
        anims = self.unity_parser.parse_animations(path)
        self.cold_loads += 1
        self.disk_cache.put_bytes("animations", bhash, _serialize_animations(anims))
        self.memory_cache.put(mem_key, anims)
        return anims

    def load_batch_async(
        self,
        items: list[str | Path],
        *,
        kind: str = "unityfs",
        max_workers: int = 4,
        cancel_event: threading.Event | None = None,
        progress_callback: Callable[[int, int, str], None] | None = None,
    ) -> Future[dict[str, Any]]:
        """Decode/parse multiple bundles on background worker threads with progress & cancellation."""
        dispatch: dict[str, Callable[..., Any]] = {
            "unityfs": self.load_unityfs_payload,
            "model": self.load_model,
            "textures": self.load_textures,
            "animations": self.load_animations,
        }
        if kind not in dispatch:
            raise ValueError(f"Unsupported batch load kind {kind!r}; expected one of {sorted(dispatch)}")
        fn = dispatch[kind]

        outer_pool = ThreadPoolExecutor(max_workers=1, thread_name_prefix="prosek-batch-coord")

        def _coordinator() -> dict[str, Any]:
            total = len(items)
            results: dict[str, Any] = {}
            completed = 0
            lock = threading.Lock()

            def _one(item: str | Path) -> tuple[str, Any]:
                if cancel_event is not None and cancel_event.is_set():
                    raise AssetLoadCancelledError(f"Batch load cancelled before {item}")
                val = fn(item, cancel_event=cancel_event)
                return str(item), val

            with ThreadPoolExecutor(max_workers=max(1, max_workers), thread_name_prefix="prosek-worker") as pool:
                futures = [pool.submit(_one, item) for item in items]
                for fut in futures:
                    if cancel_event is not None and cancel_event.is_set():
                        for pending in futures:
                            pending.cancel()
                        raise AssetLoadCancelledError("Batch load cancelled")
                    key, val = fut.result()
                    with lock:
                        results[key] = val
                        completed += 1
                        done_now = completed
                    if progress_callback is not None:
                        progress_callback(done_now, total, key)
            return results

        fut = outer_pool.submit(_coordinator)
        fut.add_done_callback(lambda _: outer_pool.shutdown(wait=False))
        return fut
