# Performance Benchmark Report (`PLAN.md` §9)

## Hardware & Runtime Environment
- **OS**: Windows 11 (10.0.26300)
- **GPU**: NVIDIA GeForce RTX 3050 6GB Laptop GPU (ID=0x25ac) (Direct3D 11)
- **Python**: `3.12.10`
- **Viewer Engine**: Unity `2022.3.62f3` Standalone Windows x64 (`Mono2x`)

## Target Verification Summary

| Metric | Target (`games/pjsekai.yaml`) | Measured | Status |
| :--- | :--- | ---: | :--- |
| Catalog metadata load (`39,111` entries) | `<= 500 ms` | `164.38 ms` | **PASS** |
| First merged character model cold load (`Body + Face + 12 ASTC tex`) | `<= 3000 ms` | `2443.67 ms` | **PASS** |
| Peak memory (`max(Process Peak Working Set, Unity Alloc, tracemalloc)`) | `<= 1024 MB` | `418.14 MB` | **PASS** |
| Interactive 3D MV playback FPS (`Stage + 5 Dancers + Camera Timeline`) | `>= 30 FPS` | `636.36 FPS` | **PASS** |

## Asset Load Timings (Cold vs Disk Cache vs Memory LRU)

Disk cache keys combine `sha256(bundle_bytes)` + `pipeline_version` (`1.0.0`), automatically invalidating stale entries when either changes while enforcing `max_disk_mb: 2048`.

| Sample | Bundle(s) | Asset Payload | Cold Load (ms) | Warm Disk Cache (ms) | Warm Memory LRU (ms) | Disk Speedup |
| :--- | :--- | :--- | ---: | ---: | ---: | ---: |
| `merged_character_21 (body+face)` | `live_pv/model/characterv2/body/21/0001/ladies_s + live_pv/model/characterv2/face/21/0001` | 38,397 verts, 33,477 tris, 12 tex | `2443.67` | `36.75` | `3.4024` | `66.5x` |
| `stage` | `live_pv/model/stage/0001` | 55,436 verts, 32,401 tris, 16 tex | `614.89` | `91.44` | `4.6308` | `6.7x` |
| `card` | `character/member/res021_no001` | 1 textures (2520x1440 ASTC_6x6) | `325.90` | `17.15` | `1.0406` | `19.0x` |
| `timeline_character` | `live_pv/timeline/0001/character` | 3 clip(s), 126.60s, 0 tracks | `304.46` | `15.10` | `4.4045` | `20.2x` |
| `live2d` | `live2d/model/21miku_normal` | 1,228,838 B UnityFS, moc3 v2 | `35.96` | `4.14` | `1.2314` | `8.7x` |
| `audio` | `music/long/0001_01` | 1,946,496 B ACB, HCA 132.2s | `54.91` | `3.45` | `1.5552` | `15.9x` |

## Catalog & Memory Breakdown
- **LazyCatalog entries indexed**: `39,111` bundles loaded in `164.38 ms` (zero bundle payloads opened).
- **Filtered search latency** (`query='21', asset_type='model'`): `1.715 ms` (`50` matches).
- **Python `tracemalloc` peak heap**: `89.75 MB`.
- **Python Peak Working Set (OS RSS)**: `418.14 MB`.

## Unity Standalone Viewer (`ProSekViewer.exe`) GPU & Disk-Cache Telemetry

| Run | Total Process Wall Time (ms) | Sampled Frames | Render Loop (ms) | Average FPS | Min Frame FPS | Unity Allocated (MB) | Disk Cache Hits | Disk Cache Misses |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `cold_or_prime` | `7082.18` | `120` | `179.22` | `669.57` | `184.43` | `63.51` | `12` | `0` |
| `warm_disk_cache` | `6213.13` | `120` | `188.57` | `636.36` | `227.62` | `63.56` | `12` | `0` |
