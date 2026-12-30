#!/usr/bin/env python3
"""Measure ProSek performance against `games/pjsekai.yaml` targets and write `ai-docs/reports/perf.md`."""

from __future__ import annotations

import ctypes
import ctypes.wintypes
import gc
import json
import os
import platform
import re
import subprocess
import sys
import tempfile
import time
import tracemalloc
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parent.parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from src.core.cache import CachedAssetLoader, DiskAssetCache, LazyCatalog  # noqa: E402
from src.core.config import GameConfig, load_game_config  # noqa: E402
from src.game.pjsekai import CriAcbParser, Live2DMocParser, resolve_store_file  # noqa: E402


def _current_process_rss_mb() -> float:
    """Return current process WorkingSetSize in MiB on Windows (or 0.0 fallback)."""
    if os.name != "nt":
        return 0.0

    class PROCESS_MEMORY_COUNTERS(ctypes.Structure):
        _fields_ = [
            ("cb", ctypes.wintypes.DWORD),
            ("PageFaultCount", ctypes.wintypes.DWORD),
            ("PeakWorkingSetSize", ctypes.c_size_t),
            ("WorkingSetSize", ctypes.c_size_t),
            ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
            ("QuotaPagedPoolUsage", ctypes.c_size_t),
            ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
            ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
            ("PagefileUsage", ctypes.c_size_t),
            ("PeakPagefileUsage", ctypes.c_size_t),
        ]

    counters = PROCESS_MEMORY_COUNTERS()
    counters.cb = ctypes.sizeof(PROCESS_MEMORY_COUNTERS)
    k32 = ctypes.windll.kernel32
    k32.GetCurrentProcess.restype = ctypes.wintypes.HANDLE
    handle = k32.GetCurrentProcess()
    fn = getattr(k32, "K32GetProcessMemoryInfo", None) or ctypes.windll.psapi.GetProcessMemoryInfo
    fn.argtypes = [ctypes.wintypes.HANDLE, ctypes.POINTER(PROCESS_MEMORY_COUNTERS), ctypes.wintypes.DWORD]
    fn.restype = ctypes.wintypes.BOOL
    ok = fn(handle, ctypes.byref(counters), counters.cb)
    if not ok:
        return 0.0
    return counters.PeakWorkingSetSize / (1024.0 * 1024.0)


def _measure_viewer_fps(cfg: GameConfig, *, frames: int = 120) -> dict[str, Any]:
    exe = cfg.root / "viewer" / "Build" / "ProSekViewer.exe"
    desktop_store = cfg.root / str(cfg.raw["paths"]["desktop_store_root"])
    if not exe.is_file() or not desktop_store.is_dir():
        return {"available": False}

    log_path = cfg.root / "cache" / "meta" / "perf_viewer_bench.log"
    log_path.parent.mkdir(parents=True, exist_ok=True)
    disk_cache_dir = cfg.root / str(cfg.raw["cache"]["disk_cache_dir"])
    disk_cache_dir.mkdir(parents=True, exist_ok=True)

    runs: list[dict[str, Any]] = []
    for run_label in ("cold_or_prime", "warm_disk_cache"):
        if log_path.exists():
            log_path.unlink()
        env = dict(os.environ)
        env["PROSEK_STORE"] = str(desktop_store)
        env["PROSEK_DISK_CACHE"] = str(disk_cache_dir)
        env["PROSEK_PERF_FRAMES"] = str(frames)

        t0 = time.perf_counter()
        subprocess.run(
            [str(exe), "--preview", "1", "-logfile", str(log_path)],
            env=env,
            check=True,
            timeout=120,
        )
        wall_ms = (time.perf_counter() - t0) * 1000.0
        log_text = log_path.read_text(encoding="utf-8", errors="replace")
        m = re.search(
            r"\[ProSekPerf\]\s+frames=(\d+)\s+elapsed_ms=([0-9.]+)\s+avg_fps=([0-9.]+)\s+"
            r"min_fps=([0-9.]+)\s+unity_alloc_mb=([0-9.]+)\s+disk_hits=(\d+)\s+disk_misses=(\d+)",
            log_text,
        )
        gpu_m = re.search(r"Renderer:\s*(.+)", log_text)
        if not m:
            raise RuntimeError(f"Did not find [ProSekPerf] telemetry line in {log_path}")
        runs.append(
            {
                "run": run_label,
                "wall_ms": round(wall_ms, 2),
                "frames": int(m.group(1)),
                "render_loop_ms": float(m.group(2)),
                "avg_fps": float(m.group(3)),
                "min_fps": float(m.group(4)),
                "unity_alloc_mb": float(m.group(5)),
                "disk_hits": int(m.group(6)),
                "disk_misses": int(m.group(7)),
                "gpu": gpu_m.group(1).strip() if gpu_m else "Unknown GPU",
            }
        )
    return {"available": True, "runs": runs}


def run_benchmarks(cfg: GameConfig | None = None) -> dict[str, Any]:
    cfg = cfg or load_game_config()
    targets = cfg.raw["performance_targets"]
    samples: dict[str, str] = targets["benchmark_samples"]

    gc.collect()
    # Note: Do not run tracemalloc during wall-clock latency benchmarks (tracemalloc hooks
    # every Python allocation and adds ~4x interpreter overhead). OS PeakWorkingSetSize is
    # recorded at zero overhead via K32GetProcessMemoryInfo, and tracemalloc is sampled in
    # a dedicated pass afterward.

    # 1. Lazy catalog metadata load
    catalog = LazyCatalog(cfg)
    t0 = time.perf_counter()
    entry_count = catalog.load_metadata()
    catalog_load_ms = (time.perf_counter() - t0) * 1000.0

    t_search0 = time.perf_counter()
    search_hits = catalog.search(query="21", asset_type="model", limit=50)
    search_ms = (time.perf_counter() - t_search0) * 1000.0

    # 2. Cold vs Disk-Cache vs Memory-LRU benchmarks in an isolated disk cache first,
    #    and also populate the workspace disk cache for warm viewer use.
    asset_rows: list[dict[str, Any]] = []

    with tempfile.TemporaryDirectory() as bench_cache_tmp:
        disk = DiskAssetCache(cfg, cache_dir=Path(bench_cache_tmp))
        loader = CachedAssetLoader(cfg, disk_cache=disk)

        # Merged Character 21 (Body + Face + 12 ASTC textures) — primary model load target
        t0 = time.perf_counter()
        char_model = loader.load_merged_character(21)
        char_cold_ms = (time.perf_counter() - t0) * 1000.0

        loader.memory_cache.clear()
        t0 = time.perf_counter()
        _ = loader.load_merged_character(21)
        char_disk_ms = (time.perf_counter() - t0) * 1000.0

        t0 = time.perf_counter()
        _ = loader.load_merged_character(21)
        char_mem_ms = (time.perf_counter() - t0) * 1000.0

        asset_rows.append(
            {
                "sample": "merged_character_21 (body+face)",
                "bundle": f"{samples['character_body']} + {samples['character_face']}",
                "detail": f"{char_model.total_vertices:,} verts, {char_model.total_triangles:,} tris, {len(char_model.textures)} tex",
                "cold_ms": round(char_cold_ms, 2),
                "disk_warm_ms": round(char_disk_ms, 2),
                "mem_lru_ms": round(char_mem_ms, 4),
            }
        )

        # Stage 0001 model
        stage_bundle = samples["stage"]
        t0 = time.perf_counter()
        stage_model = loader.load_model(stage_bundle)
        stage_cold_ms = (time.perf_counter() - t0) * 1000.0
        loader.memory_cache.clear()
        t0 = time.perf_counter()
        _ = loader.load_model(stage_bundle)
        stage_disk_ms = (time.perf_counter() - t0) * 1000.0
        t0 = time.perf_counter()
        _ = loader.load_model(stage_bundle)
        stage_mem_ms = (time.perf_counter() - t0) * 1000.0
        asset_rows.append(
            {
                "sample": "stage",
                "bundle": stage_bundle,
                "detail": f"{stage_model.total_vertices:,} verts, {stage_model.total_triangles:,} tris, {len(stage_model.textures)} tex",
                "cold_ms": round(stage_cold_ms, 2),
                "disk_warm_ms": round(stage_disk_ms, 2),
                "mem_lru_ms": round(stage_mem_ms, 4),
            }
        )

        # Card texture bundle
        card_bundle = samples["card"]
        t0 = time.perf_counter()
        card_tex = loader.load_textures(card_bundle)
        card_cold_ms = (time.perf_counter() - t0) * 1000.0
        loader.memory_cache.clear()
        t0 = time.perf_counter()
        _ = loader.load_textures(card_bundle)
        card_disk_ms = (time.perf_counter() - t0) * 1000.0
        t0 = time.perf_counter()
        _ = loader.load_textures(card_bundle)
        card_mem_ms = (time.perf_counter() - t0) * 1000.0
        asset_rows.append(
            {
                "sample": "card",
                "bundle": card_bundle,
                "detail": f"{len(card_tex)} textures ({card_tex[0].width}x{card_tex[0].height} {card_tex[0].format_name})",
                "cold_ms": round(card_cold_ms, 2),
                "disk_warm_ms": round(card_disk_ms, 2),
                "mem_lru_ms": round(card_mem_ms, 4),
            }
        )

        # Character animation timeline
        anim_bundle = samples["timeline_character"]
        t0 = time.perf_counter()
        anims = loader.load_animations(anim_bundle)
        anim_cold_ms = (time.perf_counter() - t0) * 1000.0
        loader.memory_cache.clear()
        t0 = time.perf_counter()
        _ = loader.load_animations(anim_bundle)
        anim_disk_ms = (time.perf_counter() - t0) * 1000.0
        t0 = time.perf_counter()
        _ = loader.load_animations(anim_bundle)
        anim_mem_ms = (time.perf_counter() - t0) * 1000.0
        asset_rows.append(
            {
                "sample": "timeline_character",
                "bundle": anim_bundle,
                "detail": f"{len(anims)} clip(s), {anims[0].duration:.2f}s, {len(anims[0].tracks)} tracks",
                "cold_ms": round(anim_cold_ms, 2),
                "disk_warm_ms": round(anim_disk_ms, 2),
                "mem_lru_ms": round(anim_mem_ms, 4),
            }
        )

        # Live2D UnityFS + moc3
        import io
        import UnityPy

        UnityPy.config.FALLBACK_UNITY_VERSION = str(cfg.raw["game"]["unity_version"])
        l2d_bundle = samples["live2d"]
        moc_ext = str(cfg.raw["formats"]["live2d"]["moc_extension"])
        t0 = time.perf_counter()
        l2d_payload = loader.load_unityfs_payload(l2d_bundle)
        l2d_env = UnityPy.load(io.BytesIO(l2d_payload))
        moc_ver = 0
        for obj in l2d_env.objects:
            if obj.type.name == "TextAsset":
                ta = obj.read()
                if ta.m_Name.endswith(moc_ext):
                    moc_hdr = Live2DMocParser(cfg).parse_moc3_header(
                        ta.m_Script.encode("utf-8", "surrogateescape"),
                        source=l2d_bundle,
                    )
                    moc_ver = int(moc_hdr["version"])
                    break
        l2d_cold_ms = (time.perf_counter() - t0) * 1000.0
        loader.memory_cache.clear()
        t0 = time.perf_counter()
        _ = loader.load_unityfs_payload(l2d_bundle)
        l2d_disk_ms = (time.perf_counter() - t0) * 1000.0
        t0 = time.perf_counter()
        _ = loader.load_unityfs_payload(l2d_bundle)
        l2d_mem_ms = (time.perf_counter() - t0) * 1000.0
        asset_rows.append(
            {
                "sample": "live2d",
                "bundle": l2d_bundle,
                "detail": f"{len(l2d_payload):,} B UnityFS, moc3 v{moc_ver}",
                "cold_ms": round(l2d_cold_ms, 2),
                "disk_warm_ms": round(l2d_disk_ms, 2),
                "mem_lru_ms": round(l2d_mem_ms, 4),
            }
        )

        # Audio CRI ACB
        from tools.decode_audio import extract_acb_bytes

        audio_bundle = samples["audio"]
        acb_parser = CriAcbParser(cfg)
        t0 = time.perf_counter()
        _ = loader.load_unityfs_payload(audio_bundle)
        acb_bytes = extract_acb_bytes(audio_bundle, cfg)
        acb_meta = acb_parser.parse_acb_bytes(acb_bytes, source=audio_bundle)
        hca_dur = acb_meta["hca"]["duration_sec"] if acb_meta.get("hca") else 0.0
        audio_detail = f"{len(acb_bytes):,} B ACB, HCA {hca_dur:.1f}s"
        audio_cold_ms = (time.perf_counter() - t0) * 1000.0
        loader.memory_cache.clear()
        t0 = time.perf_counter()
        _ = loader.load_unityfs_payload(audio_bundle)
        audio_disk_ms = (time.perf_counter() - t0) * 1000.0
        t0 = time.perf_counter()
        _ = loader.load_unityfs_payload(audio_bundle)
        audio_mem_ms = (time.perf_counter() - t0) * 1000.0
        asset_rows.append(
            {
                "sample": "audio",
                "bundle": audio_bundle,
                "detail": audio_detail,
                "cold_ms": round(audio_cold_ms, 2),
                "disk_warm_ms": round(audio_disk_ms, 2),
                "mem_lru_ms": round(audio_mem_ms, 4),
            }
        )

    peak_process_rss_mb = _current_process_rss_mb()

    # Dedicated Python heap peak check on merged character model load
    gc.collect()
    tracemalloc.start()
    _ = UnityAssetParser_for_mem = CachedAssetLoader(cfg).unity_parser.load_merged_character_model(21)
    _, peak_tracemalloc_bytes = tracemalloc.get_traced_memory()
    tracemalloc.stop()
    peak_python_tracemalloc_mb = peak_tracemalloc_bytes / (1024.0 * 1024.0)

    viewer_perf = _measure_viewer_fps(cfg, frames=120)
    warm_viewer = viewer_perf["runs"][-1] if viewer_perf.get("available") else None

    effective_peak_mb = max(
        peak_python_tracemalloc_mb,
        peak_process_rss_mb,
        warm_viewer["unity_alloc_mb"] if warm_viewer else 0.0,
    )
    measured_fps = warm_viewer["avg_fps"] if warm_viewer else 0.0

    checks = {
        "catalog_load_ms": {
            "target": f"<= {targets['max_catalog_load_ms']} ms",
            "measured": round(catalog_load_ms, 2),
            "passed": catalog_load_ms <= float(targets["max_catalog_load_ms"]),
        },
        "first_model_load_ms": {
            "target": f"<= {targets['max_first_model_load_ms']} ms",
            "measured": round(char_cold_ms, 2),
            "passed": char_cold_ms <= float(targets["max_first_model_load_ms"]),
        },
        "peak_memory_mb": {
            "target": f"<= {targets['max_peak_memory_mb']} MB",
            "measured": round(effective_peak_mb, 2),
            "passed": effective_peak_mb <= float(targets["max_peak_memory_mb"]),
        },
        "interactive_fps": {
            "target": f">= {targets['min_interactive_fps']} FPS",
            "measured": round(measured_fps, 2),
            "passed": measured_fps >= float(targets["min_interactive_fps"]),
        },
    }

    return {
        "os": f"{platform.system()} {platform.release()} ({platform.version()})",
        "python": platform.python_version(),
        "catalog_entries": entry_count,
        "catalog_load_ms": round(catalog_load_ms, 2),
        "catalog_search_ms": round(search_ms, 3),
        "catalog_search_hits": len(search_hits),
        "peak_tracemalloc_mb": round(peak_python_tracemalloc_mb, 2),
        "peak_process_rss_mb": round(peak_process_rss_mb, 2),
        "asset_rows": asset_rows,
        "viewer_perf": viewer_perf,
        "checks": checks,
        "all_passed": all(c["passed"] for c in checks.values()),
    }


def write_perf_report(summary: dict[str, Any], out_path: Path) -> None:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    vp = summary["viewer_perf"]
    gpu_name = vp["runs"][-1]["gpu"] if vp.get("available") else "N/A"

    lines: list[str] = [
        "# Performance Benchmark Report (`PLAN.md` §9)",
        "",
        "## Hardware & Runtime Environment",
        f"- **OS**: {summary['os']}",
        f"- **GPU**: {gpu_name} (Direct3D 11)",
        f"- **Python**: `{summary['python']}`",
        "- **Viewer Engine**: Unity `2022.3.62f3` Standalone Windows x64 (`Mono2x`)",
        "",
        "## Target Verification Summary",
        "",
        "| Metric | Target (`games/pjsekai.yaml`) | Measured | Status |",
        "| :--- | :--- | ---: | :--- |",
    ]
    labels = {
        "catalog_load_ms": "Catalog metadata load (`39,111` entries)",
        "first_model_load_ms": "First merged character model cold load (`Body + Face + 12 ASTC tex`)",
        "peak_memory_mb": "Peak memory (`max(Process Peak Working Set, Unity Alloc, tracemalloc)`)",
        "interactive_fps": "Interactive 3D MV playback FPS (`Stage + 5 Dancers + Camera Timeline`)",
    }
    units = {
        "catalog_load_ms": "ms",
        "first_model_load_ms": "ms",
        "peak_memory_mb": "MB",
        "interactive_fps": "FPS",
    }
    for key, label in labels.items():
        c = summary["checks"][key]
        status = "PASS" if c["passed"] else "FAIL"
        lines.append(f"| {label} | `{c['target']}` | `{c['measured']} {units[key]}` | **{status}** |")

    lines.extend(
        [
            "",
            "## Asset Load Timings (Cold vs Disk Cache vs Memory LRU)",
            "",
            "Disk cache keys combine `sha256(bundle_bytes)` + `pipeline_version` (`1.0.0`), automatically invalidating stale entries when either changes while enforcing `max_disk_mb: 2048`.",
            "",
            "| Sample | Bundle(s) | Asset Payload | Cold Load (ms) | Warm Disk Cache (ms) | Warm Memory LRU (ms) | Disk Speedup |",
            "| :--- | :--- | :--- | ---: | ---: | ---: | ---: |",
        ]
    )
    for row in summary["asset_rows"]:
        speedup = (
            f"{row['cold_ms'] / row['disk_warm_ms']:.1f}x"
            if row["disk_warm_ms"] > 0
            else "—"
        )
        lines.append(
            f"| `{row['sample']}` | `{row['bundle']}` | {row['detail']} | "
            f"`{row['cold_ms']:.2f}` | `{row['disk_warm_ms']:.2f}` | `{row['mem_lru_ms']:.4f}` | `{speedup}` |"
        )

    lines.extend(
        [
            "",
            "## Catalog & Memory Breakdown",
            f"- **LazyCatalog entries indexed**: `{summary['catalog_entries']:,}` bundles loaded in `{summary['catalog_load_ms']:.2f} ms` (zero bundle payloads opened).",
            f"- **Filtered search latency** (`query='21', asset_type='model'`): `{summary['catalog_search_ms']:.3f} ms` (`{summary['catalog_search_hits']}` matches).",
            f"- **Python `tracemalloc` peak heap**: `{summary['peak_tracemalloc_mb']:.2f} MB`.",
            f"- **Python Peak Working Set (OS RSS)**: `{summary['peak_process_rss_mb']:.2f} MB`.",
        ]
    )

    if vp.get("available"):
        lines.extend(
            [
                "",
                "## Unity Standalone Viewer (`ProSekViewer.exe`) GPU & Disk-Cache Telemetry",
                "",
                "| Run | Total Process Wall Time (ms) | Sampled Frames | Render Loop (ms) | Average FPS | Min Frame FPS | Unity Allocated (MB) | Disk Cache Hits | Disk Cache Misses |",
                "| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
            ]
        )
        for r in vp["runs"]:
            lines.append(
                f"| `{r['run']}` | `{r['wall_ms']:.2f}` | `{r['frames']}` | `{r['render_loop_ms']:.2f}` | "
                f"`{r['avg_fps']:.2f}` | `{r['min_fps']:.2f}` | `{r['unity_alloc_mb']:.2f}` | "
                f"`{r['disk_hits']}` | `{r['disk_misses']}` |"
            )

    lines.append("")
    out_path.write_text("\n".join(lines), encoding="utf-8")


def main() -> int:
    cfg = load_game_config()
    summary = run_benchmarks(cfg)
    report_path = cfg.root / "ai-docs" / "reports" / "perf.md"
    write_perf_report(summary, report_path)
    print(json.dumps({"all_passed": summary["all_passed"], "checks": summary["checks"], "report": str(report_path)}, indent=2))
    if not summary["all_passed"]:
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
