"""Unit & integration tests for Phase 5: caching, invalidation, LRU eviction, streaming, and cancellation."""

from __future__ import annotations

import io
import tempfile
import threading
import time
import unittest
from pathlib import Path

from src.core.cache import (
    AssetLoadCancelledError,
    CachedAssetLoader,
    DiskAssetCache,
    LazyCatalog,
    MemoryLRUCache,
    sha256_file_chunked,
)
from src.core.config import load_game_config
from src.game.pjsekai import BundleContainerCodec, resolve_store_file
from tests.fixtures import make_synthetic_unityfs_payload


class CacheAndStreamingTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cfg = load_game_config()

    def test_memory_lru_eviction_order_and_stats(self) -> None:
        lru: MemoryLRUCache[str, int] = MemoryLRUCache(3)
        lru.put("a", 1)
        lru.put("b", 2)
        lru.put("c", 3)
        # Access "a" so "b" becomes least recently used
        self.assertEqual(lru.get("a"), 1)
        lru.put("d", 4)
        self.assertIsNone(lru.get("b"))
        self.assertEqual(lru.get("a"), 1)
        self.assertEqual(lru.get("c"), 3)
        self.assertEqual(lru.get("d"), 4)
        self.assertEqual(lru.evictions, 1)
        self.assertGreaterEqual(lru.hits, 4)
        self.assertEqual(lru.misses, 1)

    def test_disk_cache_keying_invalidation_and_size_eviction(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            cdir = Path(tmp)
            cache_v1 = DiskAssetCache(self.cfg, cache_dir=cdir, pipeline_version="1.0.0", max_disk_bytes=1200)
            bhash1 = "a" * 64
            payload = b"X" * 400
            cache_v1.put_bytes("model", bhash1, payload)
            self.assertEqual(cache_v1.get_bytes("model", bhash1), payload)
            self.assertEqual(cache_v1.hits, 1)

            # Changing bundle hash misses automatically
            self.assertIsNone(cache_v1.get_bytes("model", "b" * 64))

            # Changing pipeline_version invalidates / misses automatically
            cache_v2 = DiskAssetCache(self.cfg, cache_dir=cdir, pipeline_version="2.0.0", max_disk_bytes=1200)
            self.assertIsNone(cache_v2.get_bytes("model", bhash1))

            # Exceeding max_disk_bytes evicts oldest cached blobs
            for idx in range(5):
                time.sleep(0.005)
                cache_v1.put_bytes("model", f"{idx:064x}", b"Y" * 450)
            self.assertLessEqual(cache_v1.total_bytes(), 1200)
            self.assertGreater(cache_v1.evictions, 0)

    def test_stream_decrypt_matches_decrypt_bytes_across_chunk_sizes(self) -> None:
        codec = BundleContainerCodec(self.cfg)
        inner = make_synthetic_unityfs_payload() + (b"\x5a\xa5\x12\x34" * 2048)
        encrypted = codec.encrypt_bytes(inner, obfuscate=True)

        with tempfile.TemporaryDirectory() as tmp:
            bpath = Path(tmp) / "sample.bundle"
            bpath.write_bytes(encrypted)
            expected = codec.decrypt_bytes(encrypted, source=bpath)

            for chunk_sz in (17, 129, 4096, 262144):
                out = io.BytesIO()
                written = codec.stream_decrypt_file(bpath, out, chunk_size=chunk_sz)
                self.assertEqual(written, len(expected))
                self.assertEqual(out.getvalue(), expected)

            # Streaming SHA-256 matches across chunk sizes
            h_small = sha256_file_chunked(bpath, chunk_size=31)
            h_large = sha256_file_chunked(bpath, chunk_size=262144)
            self.assertEqual(h_small, h_large)

    def test_lazy_catalog_search_and_cached_loader_with_cancel(self) -> None:
        cat = LazyCatalog(self.cfg)
        viewer_idx = (self.cfg.root / str(self.cfg.raw["paths"]["viewer_data_json"])).parent / "manifest_index.json"
        if viewer_idx.is_file():
            count = cat.load_metadata(index_path=viewer_idx)
            self.assertGreater(count, 30000)
            models = cat.search(query="characterv2/body/21", asset_type="model", limit=10)
            self.assertGreater(len(models), 0)

        with tempfile.TemporaryDirectory() as tmp:
            cdir = Path(tmp)
            bpath = Path(tmp) / "test.bundle"
            codec = BundleContainerCodec(self.cfg)
            inner = make_synthetic_unityfs_payload()
            bpath.write_bytes(codec.encrypt_bytes(inner, obfuscate=True))

            disk = DiskAssetCache(self.cfg, cache_dir=cdir, pipeline_version="1.0.0")
            loader = CachedAssetLoader(self.cfg, disk_cache=disk, memory_lru_entries=4)

            p1 = loader.load_unityfs_payload(bpath)
            self.assertEqual(p1, inner)
            self.assertEqual(loader.cold_loads, 1)

            # Memory hit
            p2 = loader.load_unityfs_payload(bpath)
            self.assertEqual(p2, inner)
            self.assertEqual(loader.memory_cache.hits, 1)

            # Clear memory -> Disk hit (no new cold load)
            loader.memory_cache.clear()
            p3 = loader.load_unityfs_payload(bpath)
            self.assertEqual(p3, inner)
            self.assertEqual(loader.cold_loads, 1)
            self.assertEqual(disk.hits, 1)

            # Mutating bundle body bytes invalidates cache and triggers cold load
            inner_mut = inner[:-4] + b"\x00\x01\x02\x03"
            bpath.write_bytes(codec.encrypt_bytes(inner_mut, obfuscate=True))
            p4 = loader.load_unityfs_payload(bpath)
            self.assertEqual(p4, inner_mut)
            self.assertEqual(loader.cold_loads, 2)

            # Async batch load with progress callback
            progress_events: list[tuple[int, int, str]] = []
            fut = loader.load_batch_async(
                [bpath],
                kind="unityfs",
                max_workers=2,
                progress_callback=lambda done, total, name: progress_events.append((done, total, name)),
            )
            batch_res = fut.result(timeout=10)
            self.assertEqual(len(batch_res), 1)
            self.assertEqual(len(progress_events), 1)
            self.assertEqual(progress_events[0][:2], (1, 1))

            # Pre-cancelled event raises AssetLoadCancelledError loudly
            cancel_ev = threading.Event()
            cancel_ev.set()
            fut_cancel = loader.load_batch_async([bpath], kind="unityfs", cancel_event=cancel_ev)
            with self.assertRaises(AssetLoadCancelledError):
                fut_cancel.result(timeout=10)

            # Real model cache round-trip if store is present
            sample_face = self.cfg.raw["performance_targets"]["benchmark_samples"]["character_face"]
            if resolve_store_file(sample_face, self.cfg).is_file():
                m_cold = loader.load_model(sample_face)
                loader.memory_cache.clear()
                m_disk = loader.load_model(sample_face)
                self.assertEqual(m_cold.total_vertices, m_disk.total_vertices)
                self.assertEqual(m_cold.total_triangles, m_disk.total_triangles)
                self.assertEqual(len(m_cold.textures), len(m_disk.textures))


if __name__ == "__main__":
    unittest.main()
