# Engineering Progress Log

## 2026-12-07 — Phase 0: Bootstrap & Empirical Audit

### What Was Done
1. **Git Bootstrap (`PLAN.md` §1.1)**:
   - Created `.gitignore` covering raw APKs (`/apk/`), IL2CPP dumps & metadata (`/dump_kit/`, `dump.cs`, `global-metadata*.dat`, `libil2cpp.so`), asset caches & extracted master data (`/cache/`, `/catalog/`, `/decoded/`, `StreamingAssets/prosek/*.json`), secrets (`.env`), build outputs (`/viewer/Build/`), third-party binaries, and Unity `Library/`/`Temp/`/`Logs/`/`UserSettings/`.
   - Initialized git repository, committed all pre-existing source code untouched to frozen reference branch `broken` (`a9d3b32`, `"snapshot: previous state (broken)"`), and branched `dev` from `broken`.
2. **Config & Environment Skeleton (`PLAN.md` §1.2, §3, §10)**:
   - Created `PLAN.md`, `games/pjsekai.yaml` (all non-secret game metadata, pinned client/dump SHA-256 hashes, container/format specs, bundle templates, skeleton/shader rules, cache and perf targets), `.env.example` (variable names only), gitignored `.env`, `docs/decisions.md`, and `STATUS.md`.
3. **Empirical Build & Run Audit**:
   - **Unity Windows Standalone Build** (`ProSekTools.BuildWindows` on Unity `2022.3.62f3`): `result: Succeeded`, `size=71,653,699 bytes`, `errors=0`, build time `9.32s`.
   - **Headless Runtime Verification** (`ProSekViewer.exe --preview 1` with `PROSEK_STORE=G:\R\ProSek\cache\desktop\data`): rendered 6 timestamps (`0s, 6s, 20s, 45s, 75s, 105s`) of Song `0001` ("Tell Your World") with stage, merged body+face character, camera rig, lighting, and effect timelines; exited cleanly (`[ProSek] preview complete`).
   - **Python Environment Check**: Python `3.12.10` verified with `UnityPy`, `msgpack`, `cryptography`, `PyYAML`, `numpy`, and `Pillow`.

### Audit Findings

#### What Works
- **Client & Dump Artifacts Present (gitignored)**: `com.sega.pjsekai` v7.1.0 (`apk/base.apk`, `split_config.arm64_v8a.apk`, `split_UnityDataAssetPack.apk`), `dump_kit/libil2cpp.so`, `global-metadata-decrypted.dat`, `dump_kit/dump.cs` (85 MB), `cache/data/AssetBundleInfo` (39,111 entries), and 29,657 mirrored bundles in `cache/data`.
- **Decryption & Container Formats Understood**:
  - Bundle container: 4-byte `10 00 00 00` prefix + UnityFS payload with XOR `0xFF` on bytes `0..4` of each 8-byte group across the first 128 payload bytes (`CP.AssetBundleStream` / `CP.InvertedBytesAB`).
  - Store addressing: `data/<md5(dirname)[:4]>/<md5(bundleName)>` (verified 100% across 29,657 stored files).
  - Master data: AES-128-CBC + PKCS#7 MessagePack archive (`Sekai.MasterDataManager`).
  - Audio: CRI ACB (`@UTF`) with HCA streams inside `music/long/*` TextAssets.
  - 2D MV video: CRI USM (`CRID` / `@SFV` chunks with 24-byte header + MPEG-1/2 elementary frames) inside `live/2dmode/*`.
  - Live2D: Cubism `.moc3` v3.3 + `.model3.json` + `.physics3.json` rendered via open-source `PurismCore` (MIT, v6 ABI) on Windows x86_64 and Android arm64-v8a/x86_64.
- **Viewer Prototype (`viewer/ProSekViewer`)**:
  - Builds cleanly on Windows x64 and Android (arm64-v8a + x86_64).
  - Renders 3D MV playback (stage, merged body+face skinned characters, camera/stage/light/effect timelines, Ogg audio sync), static 3D characters, 2D card illustrations, 2D MV videos, and Live2D costumes.

#### What Violates `PLAN.md` / Is Broken
1. **Hardcoded Secrets & Literals (`§1.2`)**:
   - `tools/pjsk_master.py` embeds the AES-128-CBC key and IV hex strings directly in Python source.
   - `PjskStore.cs`, `ProSekTools.cs`, `decode_audio.py`, `extract_usm.py`, `pjsk_fetch.py`, `pjsk_probe.py`, `sync_store.py`, `devmem.py`, and `mcp/prosek_mcp.py` hardcode machine-specific paths (`G:\R\ProSek\...`, `D:\coding-essentials\...`), package IDs, ADB serials, Unity versions (`"2022.3.62f2"`), magic bytes, XOR constants, bone names, and shader names.
2. **Hand-Typed Dump Structures (`§1.2`, `§1.3`)**:
   - `PjskEffectTimeline.cs`, `PjskLightTimeline.cs`, and `PjskPaths.cs` were typed by hand rather than generated from `dump.cs`.
3. **Silent Error Swallowing (`§2`, `§6`)**:
   - Multiple scripts (`index_bundles.py`, `build_catalog.py`, `export_viewer_data.py`, `export_mv_data.py`, `PjskStore.cs`, `PjskMaster.cs`) catch broad `Exception` without structured error context or warning counters.
4. **Desktop Bundle Platform Mismatch**:
   - Interactive Windows viewing requires `make_desktop_bundles.py` pre-conversion unless ASTC/ETC2 texture decoding and platform-independent asset loading/caching are integrated cleanly.

#### What Is Missing
1. **Format Documentation (`§2`, Phase 1)**: `docs/formats/` is empty.
2. **One-Command Reproducible RE Pipeline (`§5`, Phase 2)**: No `tools/re/run.py --game pjsekai` chaining `fetch -> dump -> decrypt -> codegen` with a run manifest and `/generated/` output.
3. **Test Suite & Hardcode Lint (`§6`, Phase 3)**: No `/tests/`, `/tests/golden/`, smoke test, round-trip tests, exporter re-import tests, or hardcode lint.
4. **MVP Viewer & Exporters (`§8`, Phase 4)**:
   - No **glTF 2.0** or **FBX** exporter (mesh + skeleton + skin weights + materials + textures + animations).
   - Character model viewer lacks standalone **animation clip selection, play/pause/scrub/loop, and playback speed control**.
   - Audio lacks standalone **asset-browser playback / on-demand decode** outside 3D MV playback.
   - Camera & lighting lack **pan, camera reset, preset cameras, adjustable light controls, and background color selection**.
   - Asset browser only shows pre-baked `songs.json` tabs rather than a **manifest-driven browser with search and type/category filters**.
5. **Performance Architecture & Benchmarks (`§9`, Phase 5)**: No lazy catalog paging, no hash+version disk cache, no in-memory LRU, no chunked/mmap streaming, synchronous main-thread bundle reads, no progress/cancel UI, and no `reports/perf.md`.
6. **Update Handling (`§7`, Phase 6)**: No version bump detector, staging run, schema/format diff, or `reports/update-<version>.md`.

### Phase-by-Phase Assessment Against Exit Criteria

| Phase | Status | Reason Against Real Exit Criteria |
| :--- | :--- | :--- |
| **Phase 0: Bootstrap** | `done` | `broken` frozen, `dev` active, `.gitignore`/`.env.example`/`games/pjsekai.yaml`/`STATUS.md`/`docs/decisions.md`/`PROGRESS.md` written, empirical build & run completed. |
| **Phase 1: Reverse engineering** | `partial` | Client v7.1.0 + IL2CPP dump + asset path reversed on real data, but `docs/formats/` has zero format specs and standalone verification across all MVP asset types needs formalizing. |
| **Phase 2: Reproducible RE pipeline** | `not started` | No single-command `fetch -> dump -> decrypt -> codegen` runner, no JSON dump schema extractor, no `/generated/` output or run manifest. |
| **Phase 3: Parsers and tests** | `partial` | Format readers exist in `tools/`, but rely on hardcoded literals/keys instead of config/codegen and have zero golden/smoke/lint tests in `/tests/`. |
| **Phase 4: Viewer MVP** | `partial` | 3D/Live2D/Card/MV rendering works, but glTF/FBX export, standalone animation controls, standalone audio browser, camera pan/reset/lighting/bg controls, and manifest-driven browser are missing. |
| **Phase 5: Performance** | `not started` | Eager catalog load, whole-file synchronous reads, unbounded bundle dictionary, no disk/LRU cache, no progress/cancel, no `reports/perf.md`. |
| **Phase 6: Update handling** | `not started` | No version diffing, staging pipeline run, schema diff, or update report generator. |
| **Phase 7: Post-MVP** | `partial` | Live stages and timeline effects render in prototype, pending formal parser/test gating after Phases 1–6. |

### Next Step
- Commit Phase 0 bootstrap on `dev`, then immediately execute **Phase 1: Reverse engineering** (document every format in `docs/formats/` with layout, header, compression, encryption, versioning, quirks, and verification against `dump.cs` / `libil2cpp.so` + real bundles, and verify end-to-end script parsing of every MVP asset type).

## 2026-12-07 — Phase 1: Reverse Engineering & Format Documentation (`v0.1-re-done`)

### What Was Done
1. **Verified Exact Client & Dump Layout in `dump_kit/dump.cs`**:
   - Confirmed `AssetBundleManager` (`TypeDefIndex: 4471`) defines `CRYPT_HEADER_SIZE = 4`, `CRYPT_INVERSE_BIT_ON = 16` (`0x10`), `CRYPT_INVERSE_BIT_OFF = 32` (`0x20`), and `CRYPT_BUFFER_SIZE = 128`.
   - Confirmed `Sekai.AssetBundleStream` (`TypeDefIndex: 4482`, RVA `0x622952C`/`0x62296F8`) + `CP.SystemUtility.InvertedBytesAB` (RVA `0x5DC6EE0`), `Sekai.AssetBundleInfo` (`2935`), `Sekai.AssetBundleElement` (`2936`), `Sekai.AssetBundleNames` (`4481`), `Sekai.Sandbox.EditorAssetBundleNames` (`20678`), `Sekai.MasterDataManager` (`5371`), `CP.FastAESCrypt` (`21439`), and timeline/lighting MonoBehaviours (`LiveEffectBehaviour`, `LiveEffectClip`, `LiveEffectTrack`, `SekaiAmbientLight`, `SekaiDirectionalLight`, `SekaiCharacterAmbientLight`, `SekaiCharacterRimLight`).
2. **Verified End-to-End Parsing Across Every MVP Format**:
   - Located, decrypted, decompressed, and parsed real bundles for 3D character body (`5,359` verts), face (`1,765` / `1,737` verts), ASTC textures (`1024x1024`, `2048x2048`, `2520x1440` fmt `48`/`50`), generic dance/face animations (`125.017s` / `126.600s` @ `60fps`), CRI ACB audio (`0001_01.acb`, `1,946,496 B`, magic `@UTF`), Live2D (`21miku_normal`, magic `MOC3` v2), `AssetBundleInfo` (`39,111` entries), and master data (`396` tables).
3. **Documented All Formats in `docs/formats/`**:
   - `docs/formats/bundle_container.md`
   - `docs/formats/manifest_assetbundleinfo.md`
   - `docs/formats/master_data.md`
   - `docs/formats/models_and_skeletons.md`
   - `docs/formats/textures.md`
   - `docs/formats/animations_and_timelines.md`
   - `docs/formats/audio_cri_acb.md`
   - `docs/formats/live2d_and_usm.md`

### What Was Learned
- `AssetBundleManager` explicitly supports both `CRYPT_INVERSE_BIT_ON = 16` (`0x10000000`, XOR-obfuscated 128-byte header) and `CRYPT_INVERSE_BIT_OFF = 32` (`0x20000000`, plain UnityFS after 4-byte header); parsers must honor both flags rather than assuming `16` unconditionally.
- Every bundle strips its UnityFS revision string to `"0.0.0"`, making the config-pinned `unity_version` (`2022.3.62f2`) mandatory for type-tree-less deserialization.

### Next Step
- **Phase 2: Reproducible RE Pipeline** (`tools/re/run.py --game pjsekai` implementing `fetch -> dump -> decrypt -> codegen` with deterministic `/generated/` output and run manifest).

## 2026-12-07 — Phase 2: Reproducible RE Pipeline (`v0.2-pipeline`)

### What Was Done
1. **Config & Error Infrastructure (`src/core/config.py`, `src/core/errors.py`)**:
   - Implemented `GameConfig` + `.env` loader resolving all paths, hashes, container parameters, and secrets without hardcoding.
   - Added `AssetParseError` (`file`, `offset`, `expected`, `actual`) and `PipelineStageError`.
2. **IL2CPP Dump Parser (`tools/re/dump_parser.py`) & Deterministic Codegen (`tools/codegen/generate.py`)**:
   - Parsed all 85 MB of `dump_kit/dump.cs` (`22,600+` total types; extracted game types, field offsets, `[Key]` attributes, constants, enums, and method RVAs into `dump_kit/schema.json`).
   - Generated `/generated/pjsekai_types.py`, `/generated/PjskGeneratedTypes.cs` (synced to `Assets/Scripts/Generated/PjskGeneratedTypes.cs`), and `/generated/schema_snapshot.json` with deterministic headers (`Generator-Version: 1.0.0`, `Source-Dump-SHA256`, `Timestamp`).
   - Replaced hand-typed `PjskEffectTimeline.cs` and `PjskLightTimeline.cs` with dump-generated definitions.
3. **Single-Command Pipeline (`tools/re/run.py --game pjsekai`)**:
   - Chained `fetch -> dump -> decrypt -> codegen` (`10.3 s` end-to-end) with individual `--stage` execution, `--staging-dir` isolation, loud error exits, and `dump_kit/re_run_manifest.json`.
   - Verified byte-for-byte determinism across repeated runs (`pjsekai_types.py` `1cbdf478...`, `PjskGeneratedTypes.cs` `d1ae1ad8...`, `schema_snapshot.json` `628141fc...`).

### Next Step
- **Phase 3: Parsers and Tests** — finish Unity asset parser (`src/core/unity_assets.py`), refactor existing `tools/*.py`, `mcp/prosek_mcp.py`, and Unity C# scripts to remove all hardcoded keys/paths/literals, add hardcode lint, golden tests (`tests/golden/`), round-trip tests, and end-to-end smoke test.

## 2026-12-07 — Phase 3: Config-Driven Parsers, Hardcode Refactor, Golden & Smoke Tests

### What Was Done
1. **Unity Asset Parser (`src/core/unity_assets.py`)**:
   - Implemented vectorized `numpy` vertex-stream unpacker (positions, normals, UVs, 1–4 bone skin weights & indices, submeshes, bindposes), compressed ASTC/ETC2 `Texture2D` RGBA8888/PNG decoder, config-driven Body + Face skeleton merger (`worst_bind_delta_m = 0.0` across 430 nodes, 38,397 vertices, 33,477 triangles on Miku), and `AnimationClip` curve unpacker (`StreamedClip` + `DenseClip` + `ConstantClip`, extracting all 112 transform tracks of `motion_0001`).
2. **Removed Hardcoding Across Python & Unity C# (`PLAN.md` §1.2)**:
   - Refactored all 16 scripts in `tools/`, `mcp/prosek_mcp.py`, and all C# scripts in `viewer/ProSekViewer/Assets/` (`PjskStore`, `PjskCrypto`, `PjskPaths`, `PjskBundleLoader`, `PjskLive2DCore`, `Live2DViewer`, `PjskMaterialRemap`, `CharacterPlayer`, `LivePvPlayer`, `PjskAudio`, `PjskVideoPlayer`, `ProSekTools`) to consume `games/pjsekai.yaml`, `.env`, and `ProSek.Generated.PjskGeneratedConfig`.
   - Removed embedded AES key/IV hex strings from `tools/pjsk_master.py` and all developer machine paths (`G:\R\ProSek\...`, `D:\coding-essentials\...`).
3. **Test Suite (`tests/`)**:
   - `tests/test_hardcode_lint.py`: scans every tracked file for URLs, secret keys/IVs, machine paths, and hardcoded package/version strings.
   - `tests/test_golden_parsers.py` + `tests/golden/*.json` + `tools/update_goldens.py --update-golden`: exact golden comparisons, round-trip tests (`encrypt -> decrypt`, `parse -> serialize -> parse`), loud failure context checks (`file`, `offset`, `expected`, `actual`), and codegen determinism check.
   - `tests/test_smoke.py`: real-asset end-to-end smoke test verifying merged 3D model+skeleton, ASTC texture decode, 125s dance animation curves, CRI ACB -> PCM WAV audio decode (`>1,000,000` samples), and Live2D `.moc3` v2.
   - All 8 test suites pass (`Ran 8 tests in 3.78s — OK`).

### What Was Learned
- Face submeshes in `characterv2/face/*` mix 2-bone and 4-bone skin channels (`dimension = 2` vs `4`); zero-padding skin channels to width 4 before weight normalization preserves exact weights for both rendering and glTF/FBX export.

### Next Step
- **Phase 4: Viewer MVP** — implement glTF 2.0 (`.glb`) and Binary FBX (`7400`) exporters (with re-import verification tests), plus full MVP viewer features: manifest-driven asset browser with search + type/category filters, standalone model animation controls (play/pause/scrub/loop/speed/clip selector), standalone audio browser & on-demand decode, camera pan/reset/presets/adjustable lighting/background color, and in-viewer glTF/FBX export buttons.

## 2026-12-07 — Phase 4: Viewer MVP & Exporters (`v0.3-mvp`)

### What Was Done
1. **glTF 2.0 (`.glb`) & Binary FBX (`7400`) Exporters + Re-Import Verification**:
   - Implemented Python exporters in `src/core/exporters/gltf_exporter.py` and `src/core/exporters/fbx_exporter.py`, CLI exporter `tools/export_asset.py`, and in-viewer Unity C# runtime exporter `viewer/ProSekViewer/Assets/Scripts/Viewer/PjskExporter.cs` exporting full mesh, merged body+face skeleton, 4-bone skin weights, materials, embedded PNG textures, and skeletal animation curves.
   - Added `tests/test_exporters.py` verifying binary re-import counts (`read_glb_summary` and `read_fbx_summary`) on both synthetic rigs and real Character 21 Miku (`38,397` vertices, `33,477` triangles, `430` bones, `12` PNG textures, `125.017 s` `motion_0001` clip).
2. **Viewer MVP Features (`viewer/ProSekViewer/Assets/Scripts/Viewer/`)**:
   - **Asset Browser (`PjskAssetBrowser.cs`)**: lazy background loader for `manifest_index.json` (`39,111` bundles), virtualized scroll list, search + type/category filters, async bundle object inspector with Cancel, and routing to Model/Texture/Live2D/Audio viewers.
   - **Standalone Audio Browser & Transport (`PjskAssetBrowser.cs` + `PjskAudio.cs`)**: lists all ACB/WAV bundles, decodes CRI ACB -> PCM WAV on demand via `vgmstream`, and plays with Play/Pause/Stop, seek scrubber, and volume slider.
   - **Model & Animation Controls (`CharacterPlayer.cs`)**: merged body+face character viewer and arbitrary 3D model bundle loader, timeline/bundle clip selector, Play/Pause, time scrubber, Loop toggle, and `0.1x..3.0x` playback speed.
   - **Texture Channel & Export (`CardBrowser.cs`)**: `RGBA` / `RGB` / `Alpha` channel view modes, mipmap readout, arbitrary texture bundle inspection, and PNG export.
   - **Camera, Lighting, Background & Export UI (`ViewerBootstrap.cs`)**: orbit + middle/shift-right pan + zoom + Reset + `Front`/`Face`/`3-4`/`Stage` camera presets, adjustable `Cam/Light` panel (directional yaw/pitch/intensity, ambient intensity, RGB background color), async progress/cancel banner, and `Export glTF` / `Export FBX` buttons.
3. **Build & Runtime Verification**:
   - `python -I -m unittest discover -s G:\R\ProSek\tests -t G:\R\ProSek -v`: **10/10 tests passed**.
   - Built standalone Windows player (`ProSekTools.BuildPlayer`): `result: Succeeded  size=77452118  errors=0  time=00:00:10.72`.
   - Smoke-ran `ProSekViewer.exe --preview 1` for both 3D MV (`[ProSek] preview complete`, 6 PNG frames) and Live2D (`[ProSek] live2d preview complete`, 3 PNG frames, 212 drawables, 24 masked, 134 parameters).

### Next Step
- **Phase 5: Performance** — implement disk cache keyed by `bundle_hash + pipeline_version` with `max_disk_mb` eviction, in-memory LRU (`memory_lru_entries`), lazy `LazyCatalog` metadata-first reader, background worker loader with progress/cancel, unit tests (`tests/test_cache_and_streaming.py`), and benchmark suite generating `reports/perf.md`.

## 2026-12-07 — Phase 5: Performance, Caching, Streaming & Benchmarks

### What Was Done
1. **Two-Tier Asset Cache, Lazy Catalog & Async Batch Loader (`src/core/cache.py`)**:
   - Implemented `MemoryLRUCache` (thread-safe `OrderedDict` bounded by `memory_lru_entries = 64`), `DiskAssetCache` (keyed by `sha256(namespace + bundle_sha256 + pipeline_version)` with atomic writes and `max_disk_mb = 2048` LRU size eviction), `LazyCatalog` (`39,111` bundle entries loaded in `164.38 ms`, filtered search in `1.72 ms` without opening bundles), and `CachedAssetLoader` (`load_batch_async` with worker threads, progress callbacks, and cooperative `cancel_event` raising `AssetLoadCancelledError`).
2. **Streaming & Asset Decode Optimizations (`src/core/unity_assets.py`, `PjskCrypto.cs`, `PjskStore.cs`, `PjskBundleLoader.cs`)**:
   - Fixed `.resS` streamed vertex-buffer reading for large stage bundles (`live_pv/model/stage/0001`, `55,436` vertices, `32,401` triangles).
   - Eliminated duplicate `Texture2D` reads, deferred PNG compression (`ParsedTexture.png_bytes`) until export, and parallelized Character Body + Face decoding across worker threads (`load_merged_character_model`).
   - Added chunked stream-to-stream decryption (`PjskCrypto.DecryptStreamToStream`) and disk-cached UnityFS streaming (`PjskStore.ResolveOrDecodeCachedFile` + `AssetBundle.LoadFromFile` / `LoadFromFileAsync`) to the Unity standalone viewer.
3. **Tests & Measured Benchmark Report (`tests/test_cache_and_streaming.py`, `tools/benchmark_perf.py`, `reports/perf.md`)**:
   - Added unit and integration tests for LRU eviction, disk cache keying/invalidation on bundle mutation or `pipeline_version` bump, disk budget eviction, streaming decrypt chunk-size invariance, async batch progress, and cancellation.
   - Measured all targets in `games/pjsekai.yaml` and generated `reports/perf.md` — **all 4 targets PASS**:
     - Catalog metadata load: `164.38 ms` (target `<= 500 ms`)
     - First merged character cold load: `2443.67 ms`, warm disk cache `36.75 ms` (`66.5x` speedup), memory LRU `3.40 ms` (target `<= 3000 ms`)
     - Peak memory (OS Peak Working Set): `418.14 MB`, Python `tracemalloc` peak `89.75 MB`, Unity allocated `63.56 MB` (target `<= 1024 MB`)
     - Interactive 3D MV playback FPS (`ProSekViewer.exe`, Stage + 5 Dancers + Camera Timeline): `636.36 FPS` avg / `227.62 FPS` min (target `>= 30 FPS`)

### Next Step
- **Phase 6: Update Handling** — implement `src/core/schema_diff.py` and `tools/re/update_check.py` (version bump detection against last run manifest, isolated `staging/<version>/` pipeline execution, schema & format signal diffing, parser impact flagging, staging test run, and `reports/update-<version>.md` without auto-promotion) plus automated simulation tests (`tests/test_update_handling.py`).

## 2026-12-07 — Phase 6: Update Detection, Staging Pipeline & Schema/Signal Diffing

### What Was Done
1. **Schema & Format Signal Diff Engine (`src/core/schema_diff.py`)**:
   - Implemented `diff_schema_snapshots` comparing `schema_snapshot.json` across client versions: detects added/removed target types, added/removed/renamed (identical non-null offset & type)/retyped fields, shifted field offsets, changed MessagePack `[Key]` indices, added/removed/changed enum values, and added/removed/changed protocol constants.
   - Implemented `extract_format_signals`, `diff_format_signals`, and `map_impacted_formats_and_parsers` comparing binary container flags, XOR protection window, inner `UnityFS` header signals, and `AssetBundleInfo` MessagePack layout, mapping diffs directly to affected `docs/formats/*.md` specs and Python/C# parser classes.
2. **Update Checker & Staging Runner (`tools/re/update_check.py`, `tools/re/run.py`)**:
   - Compares candidate client/data versions and dump SHA-256 against `dump_kit/re_run_manifest.json` and `games/pjsekai.yaml`.
   - Executes `run_pipeline` (`dump` -> `codegen`) in an isolated `staging/<version>/` directory (`sync_unity=False`), runs baseline golden parser tests plus candidate manifest/bundle compatibility checks, and writes `reports/update-<version>.md` with `Auto-Promoted: False`.
3. **Automated Tests & Simulated Bump Report (`tests/test_update_handling.py`, `reports/update-7.2.0-sim.md`)**:
   - Verified `7.1.0` -> `7.2.0-sim` simulated update end-to-end: detects added field (`cdnSignature`), removed field (`isRelocate`), renamed field (`parentNodeName` -> `attachBoneName`), retyped field (`crc`: `uint` -> `ulong`), shifted offset (`fileSize`: `0x40` -> `0x44`), changed protocol constant (`CRYPT_BUFFER_SIZE`: `128` -> `256`), breaking container header flag (`0x10000002`), loud `AssetParseError` on incompatible candidate bundle, and SHA-256 invariance of `games/pjsekai.yaml` and `generated/schema_snapshot.json`.

### Status
- **Phases 0 through 6 complete (`PLAN.md` MVP + Performance + Update Handling all met and verified).**
- Ready for optional **Phase 7 (Post-MVP)** extensions (full 3D scenes, UI layouts, and particle/post-FX timelines) gated by the same RE -> parser -> tests -> viewer workflow.

## 2026-12-09 — Missing GameObjects, Missing Shaders & Full Emulator Data Sync

### Root Causes & Fixes
1. **Full Game Data Sync & Desktop Store Coverage (Issue #3)**:
   - Updated `com.sega.pjsekai` on MuMuPlayer (`MainVM`) to `7.1.1`, completed all three in-game batch downloads (`基本ボイス`, `楽曲`, `3D・2D・原曲MV`), swept all 26 playable characters in `ライブ衣装` (`+42` bundles) and all unlocked unit flagship 3DMVs in `MV視聴` (*Tell Your World*, *needLe*, *Idol Shinsaitai*, *Ready Steady*, *Sekai wa Mada Hajimatte sura Inai*, *Kuyamu to Kaite Mirai*, *SEKAI*), pulling `244` new/updated bundles plus the updated encrypted master DB (`YUHXZyDBFcwbeeFD`, `396` tables) via upgraded parallel `tools/sync_store.py`.
   - Fixed root-level bundle path resolution (names without `/`, stored directly at `<store>/<md5>`) in `src/game/pjsekai.py` and `PjskStore.cs`, raising local cache coverage to **`39,311 / 39,311` (100%)** including all 26 base characters + 5 unit Mikus (`01..31`), 9 stages (`0001..0008, 0014`), 13 stage decorations, 10 music items, and 8 `mv_data` configs.
   - Upgraded `tools/make_desktop_bundles.py` with `--core-3d`, `--workers`, and UnityFS `lz4` packing, batch-transcoding **`2,735`** core 3D/stage/character/shader/timeline/area bundles (`6,708` mobile ASTC/ETC2 textures -> RGBA32, `0` errors) into `cache/desktop/data`.
   - Added dual-store fallback (`cache/desktop/data` -> `cache/data`) plus automatic background on-demand desktop transcoding in `PjskStore.cs` (and fallback audio/video lookup in `PjskAudio.cs` / `ViewerBootstrap.cs`) so every bundle in the 39k catalog opens seamlessly on Windows desktop.
2. **Missing / Pink Shaders (Issue #2)**:
   - Added `Assets/Shaders/ProSekStageTransparent.shader` (`ProSek/StageTransparent`, `Blend SrcAlpha OneMinusSrcAlpha`, `ZWrite Off`, `Cull Off`), pinned it into `Always Included Shaders` via `ProSekTools.cs`, and expanded `games/pjsekai.yaml` + codegen (`DefaultCostumeIds`, `TransparentSubstituteShader`, `TransparentTokens`, expanded `GameShaderPrefixes`/`AdditiveTokens`/`AlbedoProperties`).
   - Fixed `PjskMaterialRemap.cs` so `Hidden/InternalErrorShader`, null/unsupported shaders, and all game shader prefixes are never skipped; fixed `FindColor`/`FindFloat` to read serialized `m_SavedProperties` without gating on `HasProperty`; routed opaque/cutout, alpha-blended, and additive/glow materials cleanly; and added `ParticleSystemRenderer.trailMaterial` remapping plus `CountBrokenShaders` diagnostics.
3. **Missing GameObjects, Character Resolution & Hair Constraints (Issue #1)**:
   - Exported manifest `deps` into `manifest_index.json` (`2,764` bundles with dependency edges) and implemented recursive transitive dependency loading in `PjskBundleLoader.cs` (`LoadWithDependencies` and `LoadAsync`).
   - Disabled Unity engine & managed code stripping (`stripEngineCode = false`, `ManagedStrippingLevel.Disabled`) in both `ProSekTools.BuildWindows` and `ProSekTools.BuildPlayer`.
   - Fixed zero-padded `{character_id:02d}` paths, added `ladies_l`/`men_l` body variants and `[1, 9001]` default costumes + dynamic manifest prefix discovery + `gameCharacterUnitId -> base gameCharacterId` fallback, multi-prefab `.prefab` instantiation in `CharacterPlayer.LoadArbitraryModelBundle`, stage accessory loading (`stage_decoration/*`, `camera_decoration/*`) in `LivePvPlayer.LoadStageAccessories`, recursive extra-bone reparenting + `IConstraint` (`ParentConstraint`/`RotationConstraint`) source rebinding, and per-slot choreography clips (`motion_{id}_{slot:02d}`).

### Verification
- Rebuilt both `viewer/Build/Windows/ProSekViewer.exe` and `viewer/Build/ProSekViewer.exe` (`errors=0`, `stripEngineCode: False`, `ProSek/StageTransparent` pinned).
- Headless previews verified across songs `1`, `51` (WxS, 5 dancers), `54` (VBS, 5 dancers), `57` (MMJ, 5 dancers), `60` (N25, 5 dancers), `63` (Leo/need, 5 dancers), and `live2d/model/21miku_normal`: **`unsupported=0` shaders across every stage and dancer**, all 5 dancers loaded with clean hair/rigging and stage accessories, and on-demand Live2D transcode verified (`212` drawables).
- `python -I -m unittest discover -s tests -t . -v`: **17/17 tests PASS** (including `test_hardcode_lint`).

## 2026-12-09 — Complete 746-Song Catalog, Stages/Areas Tab & On-Demand Audio/2D MV Playback

### What Was Fixed
1. **All 746 Songs Exposed (Previously 199)**:
   - Updated `tools/export_viewer_data.py` and `PjskMaster.cs` to export every song in `musicAlls` (`746` total) with full media availability flags (`193` 3D MVs, `251` 2D MVs, `162` Original MVs, `744` audio tracks) plus `stages` (`9`), `stageDecorations` (`14`), and `areas` (`48` 3D Sekai worlds).
   - Updated `ViewerBootstrap.cs` to show all 746 songs with virtualized scrolling, `All | 3D | 2D | Orig | Audio` filter buttons, `[3D]`/`[2D]`/`[Orig]`/`[Aud]` badges, jacket artwork preview, vocal track selector, and 3D MV stage override selector.
2. **New `Stages` Tab (Stages, Stage Decorations & 48 3D Sekai Areas)**:
   - Added `Stages` mode to the top bar (`Songs | Stages | Characters | Cards | Live2D | Audio | Assets`) with `All | Stages | Decos | Areas` filters, automatic bounding-box camera framing, orbit/pan/zoom/relight controls, and glTF/FBX export.
3. **On-Demand Audio Decoding & 2D/Original MV Extraction**:
   - Updated `PjskAudio.cs` to decode CRI ACB bundles from `music/long/*` via `vgmstream-cli.exe` on demand into the disk cache (`744` songs now play with audio across 3D MV, 2D/Original MV, and standalone audio playback).
   - Updated `PjskVideoPlayer.cs` to extract CRI USM `live/2dmode/*` bundles on demand via `tools/extract_usm.py` and play synced audio.
   - Fixed a 2-byte CRI USM `@SFV` header offset bug in `CriUsmParser.parse_usm` (`src/game/pjsekai.py` + `tests/fixtures.py`), verified on real Song 6 (`live/2dmode/sekai_mv/0006` -> `2,460` frames, `13.5 MB` H.264 MP4).
4. **Emulator Sweep Delta**:
   - Completed additional unlocked 3DMV sweeps on `MainVM` (`39,314 / 39,314` bundles cached, `9` exported `mv_data` files, `14` stage decorations, `2,738` desktop-transcoded core 3D bundles).

### Verification
- Rebuilt both `viewer/Build/Windows/ProSekViewer.exe` and `viewer/Build/ProSekViewer.exe` (`errors=0`, `size=77,882,914 B`).
- `ProSekViewer.exe --preview 63`: `Stage_2 accessories=1`, `5` dancers, `stage materials=8 unsupported=0 | dancer materials=37 unsupported=0`.
- `tools/extract_usm.py live/2dmode/sekai_mv/0006`: `OK frames=2460 mp4=13535495`.
- `python -I -m unittest discover -s tests -t . -v`: **17/17 tests PASS**.

## 2026-12-09 — On-Demand Desktop Audio Decode, Cel-Shading (`ProSek/CharacterToon`) & Stage Lighting

### Root Causes & Fixes
1. **Desktop Audio Decode Failure (`no decoded audio for ...`) & Live Vocal/Stage Switching**:
   - **Root cause**: `music/long/*` and `music/short/*` bundles stayed at Android `target_platform = 13` (not desktop-transcoded), so Unity Windows `AssetBundle.LoadFromFileAsync` rejected them before `PjskAudio.cs` could read the CRI ACB `TextAsset`.
   - **Fix**: Added `decode_to_wav_file` / `decode_bundle_to_wav_file` (`--wav-out` + `--bundle-name`, `music/long` -> `music/short` fallback) in `tools/decode_audio.py`, and updated `PjskAudio.cs` and `PjskAssetBrowser.cs` to decode CRI ACB directly to disk-cached PCM WAV (`cache/decoded_cache/audio/*.wav`) off the main thread via `decode_audio.py` + `vgmstream-cli.exe`.
   - Updated `ViewerBootstrap.cs` so clicking `<`/`>` on the **Vocal** or **Stage** selectors while playing immediately switches vocals (synced to current playback time) or hot-swaps the stage live.
2. **Anime Cel-Shading (`ProSek/CharacterToon`), Stage Lighting & Zero Warning Spam**:
   - Created `Assets/Shaders/ProSekCharacterToon.shader` (`ProSek/CharacterToon`), pinned in `ProSekTools.cs` and wired through `games/pjsekai.yaml` -> codegen (`PjskGeneratedConfig`). Uses the game's real `_ShadowTex` (`tex_*_S`), sRGB-decoded `_ValueTex` (`tex_*_H`: specular `G`, 0.5-centered cel bias `B`, rim mask `A`), soft face shading, specular highlights, Fresnel rim light, and distance-clamped colored anime outlines (disabled on cutout eye/lash/brow overlays).
   - Upgraded `Assets/Shaders/ProSekStage.shader` with `ForwardBase` directional/hemisphere shading, Linear-space double-LDR lightmap lift, `_ColorTex` color-map tinting, `_SubTex` LED dot-matrix monitor support, and `_SelfLit` boost for `Sekai/Live/Brightness/*` neon strips.
   - Fixed `PjskMaterialRemap.cs` to inspect `GetPropertyNames`/`GetTexturePropertyNames` before reading properties (cutting `Player.log` missing-property warnings from hundreds to **0**), keep explicitly opaque `ZWrite=1/DstBlend=0/Mode=0` stage materials opaque (fixing `Def_Color_Add_st_*` on stage 0005), route RGB-only `Brightness/Transparent` & `Billboard-Transparent` spotlight beams to additive `ProSek/StageAdd` (`_AlphaFromLuma = 1`), and feed `SekaiAmbientLight`, `SekaiDirectionalLight`, `SekaiCharacterAmbientLight`, and `SekaiCharacterRimLight` timelines from `LivePvPlayer.cs`.
   - Fixed default `KeyLight` orientation (`pitch=32°, yaw=155°`) in `ViewerBootstrap.cs` and `PreviewCapture.cs` to illuminate front-facing dancers cleanly.

### Verification
- Verified `tools/decode_audio.py --wav-out` on `0001_01` (`23.3 MB`), `0019_01` (`19.98 MB`), `an_0019_01` (`4.67 MB`, `music/short` fallback), and `music/long/0063_01` (`21.8 MB`).
- Rebuilt both `viewer/Build/Windows/ProSekViewer.exe` and `viewer/Build/ProSekViewer.exe` (`errors=0`, `size=77,914,238 B`, `ProSek/CharacterToon` pinned).
- Headless previews verified visually on songs `19` (*Charles*), `1` (*Tell Your World*), `51` (*WxS*), and `63` (*needLe*): **`0` unsupported shaders, `0` missing-property warnings**, crisp cel-shading + colored outlines + eyes + glowing stage neon & classroom lighting.
- `python -I -m unittest discover -s tests -t . -v`: **17/17 tests PASS**.

## 2026-12-11 — 1:1 Decompiled Gamma-Space Shader, 3D MeshFlarePara, Post-FX & Timeline Parity (`幸福刑` `0630`)

### Root Causes & Fixes
1. **Native Gamma Color Space & Decompiled GLSL ES 3.00 Shader Parity**:
   - Verified `PlayerSettings.m_ActiveColorSpace = 0` (`ColorSpace.Gamma`) in the shipped `base.apk` (`globalgamemanagers`) and switched `ProSekTools.cs` (`BuildWindows`, `BuildPlayer`, `BuildAndroid`) and `ProjectSettings.asset` to `ColorSpace.Gamma`.
   - Decompiled `#version 300 es` shaders from `shader/live`, `shader/extend_live`, `live_pv/model/mesh_flare_para/common`, and `split_UnityDataAssetPack.apk` (`Hidden/Sekai/V2/UberPost`) alongside ARM64 `libil2cpp.so` methods (`SekaiAmbientLight.Update`, `SekaiPostProcessPass.UpdateLightOverlay`, `UpdateVignette`, `MeshFlareParaController.UpdatePositionAndScale`, `ScreenToWorldPoint`, `GetShaderBlendMode`), porting exact equations into:
     - `Assets/Shaders/ProSekStage.shader`, `ProSekStageAdd.shader`, `ProSekStageTransparent.shader` (`_LightMapTex_ST`/`_ColorTex_ST` UV2 animation, `_UseTint` isolation against leftover URP 0.8 grey `_Color`, `0.25`-pivot stage Photoshop Overlay * `_SekaiLightIntensity`, `1.0x` `Brightness/*` base output, and programmable `Blend [_BlendSrc] [_BlendDst]` + `_Unlit` support).
     - `Assets/Shaders/ProSekCharacterToon.shader` (Gamma-space RimLight -> `0.5`-neutral Character Ambient Overlay * Intensity -> `CharacterPartsAmbientLight` Screen/Multiply modes).
     - `Assets/Shaders/ProSekMeshFlarePara.shader` & `Assets/Shaders/ProSekPostProcess.shader` (multi-line `#pragma target 3.0` compilation fix, native Windows D3D11 `Texture3D` LUT re-upload in `PjskPostProcess.cs`, real depth-tested 3D `MeshFlarePara` quads at `z = nearClipPlane + 0.10m` with `live_pv/model/mesh_flare_para/textures/{id}` radial textures and all 6 `MeshBlendMode`s, URP `1 / (smoothness * 5)` Vignette, and `0.5`-neutral `FadeOutBeforeProp` white/black fades).
2. **Authoritative Shader-Family & `_BlendSrc`/`_BlendDst` Material Classification (`PjskMaterialRemap.cs`)**:
   - Prioritized compiled `Sekai/Live/*` shader families and programmable `_BlendSrc`/`_BlendDst` properties over leftover URP `_Mode`/`_ZWrite`/`_SrcBlend`/`_DstBlend` floats (fixing `LightMap-Cutout` 2D sky/moon cutouts, `Brightness/ColorMap-Add` sunbeams, `Def_Trans_st_01_material` multiply decals, and `eff_0630_planes` `cir_add_00`/`c_shade`/`cir_01a_ab` light planes), and preserved `ParticleSystem` vertex color & lifetime alpha (`_VertexColor = 1`).
3. **Camera FOV, Canonical Character Height, Muted GroupTracks, Effect Sockets & Audio Pre-Roll**:
   - Fixed `mainCam/CamParam.localPosition.z * 100f` animated vertical FOV (`17.1°`..`51.3°`), disabled stage root motion, and honored `track.mutedInHierarchy` across all timelines (suppressing muted `debug_bloom` tracks).
   - Exported canonical character heights (`cm`) into `songs.json` and scaled `PositionOffset` in `CharacterPlayer.cs` (`height * 0.01f`) while keeping `Position` formation curves in 1:1 meters.
   - Bound `Character0..N` / `_insert` effect tracks to per-actor bone sockets (`GetActorRoot`), simulated `ParticleSystem`s when scrubbing/capturing, and aligned 3D MV audio start offset (`Mathf.Max(0f, song.ResolvedFillerSec - 6f)`).

### Verification
- Rebuilt both `viewer/Build/Windows/ProSekViewer.exe` and `viewer/Build/ProSekViewer.exe` (`errors=0`, `0` shader warnings, `size=77,971,041 B`).
- Verified `幸福刑` (`0630`) across all 5 reference shots against game frames (`12.00s` `MAE=11.87` `[232.6, 212.3, 229.5]` vs `[228.1, 205.8, 225.9]`; `26.00s` `MAE=17.84` `[38.4, 37.8, 42.6]` vs `[41.7, 40.8, 45.9]`; `51.00s` `MAE=22.33` `[58.4, 103.0, 67.0]` vs `[56.5, 85.4, 65.7]`; `67.83s` `MAE=39.34` `[149.4, 109.3, 91.8]` vs `[137.5, 102.1, 85.1]`; `98.75s` `MAE=44.12` `[145.6, 113.7, 102.9]` vs `[158.4, 123.3, 108.5]`), plus regression captures on `0063` (*needLe*) and `0001` (*Tell Your World*).
- `python -I -m unittest discover -s tests -t . -v`: **17/17 tests PASS**.

## 2026-12-13 — `CameraDecoration` Purple Bars, `SekaiDepthOfField`, Non-Cascading `BloomExtension` & `Toon-v3` Face SDF Parity (`幸福刑` `0630`)

### Root Causes & Fixes
1. **`CameraDecoration` Purple/Blue/Pink Vertical Bars, Moons & Stars (`LivePvPlayer.cs`, `ProSekCameraProp.shader`, `PjskPostProcess.cs`)**:
   - **Root cause**: `CameraDecoration` (`live_pv/model/camera_decoration/0630`, `CameraProp` layer) is authored in camera-local overlay space (`z = 0..2m` along `+Z`) and in `SekaiRenderer` (`SekaiCameraPropPass`, `Event = 600`) renders **after** `UberPost` (`FadeOutBeforeProp`) using a dedicated orthographic/perspective overlay pass (`nearClipPlane = 0.01f`) unless `EnablePostEffectToCameraDecorationTrack` is active, followed by post-prop `FadeOut` / `FadeOutLerp`. Previously it sat in world space at the origin and was either culled or crushed to black by `FadeOutBeforeProp`.
   - **Fix**: Parented `CameraDecoration` to `mainCam`, added dedicated `PropCamera` overlay pass (`CameraPropLayer = 29`, `clearFlags = Depth`, `nearClipPlane = 0.01f`, `cullingMask = 1 << 29`) + `ProSek/CameraProp` shader + `PjskPropCameraFade` post-prop fade component, and aligned `MainCamera` defaults (`nearClipPlane = 0.10f`, `farClipPlane = 500f`, `fieldOfView = 50f`) to `MainCamera_MV.prefab` so `ScreenToWorldPoint` (`VA 0x54219B0`) places 2D `MeshFlarePara` quads at exact eye-space depth `z_eye = nearClipPlane + 0.10f = 0.20m`.
2. **Exact `BloomExtension` (`SV_Target2`), `SaturationBlur`, `SekaiDepthOfField`, & Programmable `_ZTest` (`PjskPostProcess.cs`, `ProSekPostProcess.shader`, `PjskMaterialRemap.cs`)**:
   - Disassembled `BloomExtension.DrawBloomSheet` (`VA 0xAB68708`), `DrawBlur` (`VA 0xAB6890C`), and `DrawBloomTexture` (`VA 0xAB689D4`): replaced cascading clamped blurs with 7 non-cascading mip octaves (`1/2 .. 1/128`), each blurred once by the 6-tap `BloomLegacy` Gaussian with a 7-texel black sheet border (`_BloomBorderZero = 1`) and combined with exact weight `(pow(scatter, k) / sumPow) * (_BloomIntensity * 200.0f)` into `R8G8B8A8_UNorm`.
   - Enforced exact `shader/live` `SV_Target2` (`rtSeparateBlend = False`) bloom writers across `ProSekStage.shader`, `ProSekStageAdd.shader`, `ProSekStageTransparent.shader`, and `ProSekCharacterToon.shader`: only `Brightness/*` (`0.5 * _Intensity`) and character `_ValueTex.g` + `rim * emission` (after character/parts ambient, `Toon-v3` lines 485–516) emit into `SV_Target2`, additive shaders accumulate bloom (`_BloomDstBlend = 1`), and programmable `_ZTest` (`c_shade` `_ZTest = 7` `GEqual`) is preserved.
   - Disassembled `PostEffectV2.ApplySekaiDoF` (`VA 0x542DED0`) and `SekaiPostProcessPass.UpdateSekaiDof` (`VA 0xAB7D148`): implemented `SekaiDofTrack`/`SekaiDofClip` (`focusDistance = mainCam/CamParam.localScale.x`, `_CoCParams.y = (f * (focalLength / aperture)) / (focusDistance - f)`, `1/2`-res `1.75`-texel foreground/background CoC blur), fixed `SaturationBlur` `V1` (`lerp`) vs `V2` (`max(col, screenSq)`) mode selection, and added `0001` fallback when song-specific `mesh_flare_para/textures/{id}` is absent.
3. **`Hidden/Sekai/Live/Character/Toon-v3` (`_LAMBERT` + `_UseFaceSDF`) & `SetupFaceShadowAction` (`CharacterPlayer.cs`, `ProSekCharacterToon.shader`)**:
   - Ported `Toon-v3` skin 2-stop shadow ramp (`_DefaultSkinColor`, `_Shadow1SkinColor`, `_Shadow2SkinColor`), non-skin HSVC + `_ShadowTexWeight` + `_SekaiShadowColor` blend, `SetupFaceShadowAction` (`VA 0x54160F0`) `_FaceShadowTex` SDF face shading (`_HeadDotDirectionalLightValues`), directional Fresnel rim light (`_ActorRimDir`, `_ActorRimFactor`, `vertexColor.g`), `Eye-Base`, and `Eye-Highlight`.

### Verification
- Rebuilt both `viewer/Build/Windows/ProSekViewer.exe` and `viewer/Build/ProSekViewer.exe` (`errors=0`, `size=78,070,881 B`).
- Verified `幸福刑` (`0630`) pixel-for-pixel against real-game reference frames across intro/mid-song `CameraDecoration` purple bar wipes and all lighting/bloom/DoF shots:
  - `8.98s` (`#165`): `p50` `[0, 0, 0]` vs `[0, 0, 0]` (`d = [0, 0, 0]`)
  - `9.47s` (`#194`): `p50` `[171, 165, 231]` vs `[170, 162, 229]` (`d = [+1, +3, +2]`)
  - `10.05s` (`#229`): `p50` `[214, 189, 232]` vs `[213, 184, 231]` (`d = [+1, +5, +1]`)
  - `77.92s` (`#4301`): `p50` `[206, 169, 231]` vs `[204, 164, 230]` (`d = [+2, +5, +1]`)
  - `12.22s` (`#359`): `p50` `[236, 213, 240]` vs `[235, 210, 239]` (`d = [+1, +3, +1]`)
  - `36.33s` (`#1806`): lit face `[94, 84, 92]` vs `[94, 86, 92]` (`d = [0, -2, 0]`), stage wall `[27, 28, 31]` vs `[28, 29, 31]` (`d = [-1, -1, 0]`), full frame `[27, 23, 30]` vs `[31, 30, 35]`
  - `51.00s` (`#2686`): center ROI `[51, 78, 58]` vs `[52, 81, 62]` (`d = [-1, -3, -4]`)
  - `67.83s` (`#3696`) & `98.75s` (`#5551`): warm golden teacup/window bloom restored (`98.75s` upper background `[205, 163, 134]` vs `[210, 171, 137]`, `d = [-5, -8, -3]`), zero regression on `0001` (*Tell Your World* at `12.0s, 35.0s, 65.0s`).
- `python -I -m unittest discover -s tests -t . -v`: **17/17 tests PASS**.

## 2026-12-13 — Clean Hide UI, 60 FPS Audio-Synced MP4 Recording & Full GPU/Stage/Character Model Export

### What Was Added & Fixed
1. **Clean `Hide UI` Mode (`ViewerBootstrap.cs`)**:
   - Added pure zero-overlay fullscreen viewing across 3D MV, 2D/Original MV, Stages, Characters, Live2D, Cards, and Assets, toggled via the top-bar `Hide UI` button or `H` / `F1` (`Esc` to restore).
   - Replaced the permanently-visible corner button with an auto-fading 2-second hint and a top-edge cursor-hover bar (`Show UI (H)`, `Capture (F12)`, `Record / Stop Rec (R)`, and optional song `Credit` toggle).
2. **60 FPS H.264 `.mp4` + Synced AAC Audio Recording & UI-Free Screenshots (`PjskRecorder.cs`, `ViewerBootstrap.cs`, `PreviewCapture.cs`)**:
   - Added `PjskRecorder.cs` streaming raw camera `RenderTexture` frames off-thread to `ffmpeg` (`1280x720`, `60 fps`, `libx264`, `crf 18`, `yuv420p`) with `Time.captureFramerate` lock for zero dropped frames, automatic AAC song-audio muxing from `PjskAudio.LoadedFilePath` (`decoded/recordings/`), and UI-free camera PNG screenshots (`decoded/captures/`).
   - Exposed `Record` / `Stop` in the top bar (`R` / `F9` hotkey), `Record Clip` and `Rec Full MV` in the 3D MV transport panel, and headless `--record` (`--record-start`, `--record-duration`, `--record-fps`, `--record-out`) in `PreviewCapture.cs`.
3. **Export Models Drawer & GPU/Hierarchy/Eye-Highlight Fixes (`PjskExporter.cs`, `unity_assets.py`, `gltf_exporter.py`, `fbx_exporter.py`)**:
   - Added top-bar & 3D MV `Export Models` drawer (`E` hotkey) supporting 1-click `.glb` and `.fbx` export of the **Full Combined MV Scene** (Stage + Decorations + All Active Dancers in formation), **Stage + Decorations**, or **Individual Dancers/Characters** (with optional active animation clip) plus `Open Folder` and live mesh/vertex/triangle/texture/skin summaries.
   - Fixed `PjskExporter.cs` to read non-readable GPU meshes (`isReadable == false`) directly via `Mesh.GetVertexBuffer` / `Mesh.GetIndexBuffer` (preserving 4-bone skinning and bindposes on characters and exporting all static stage/decoration meshes), compact submeshes, parent static meshes to their actual `Transform` hierarchy nodes (fixed in Python `gltf_exporter.py`/`fbx_exporter.py` + `baseVertex` in `unity_assets.py` as well), convert glTF 2.0 to right-handed CCW coordinates, bake red-channel alpha onto `_ehl_` eye-highlight PNG textures (`alphaMode: MASK`), and emit complete Binary FBX `7400` UVs, normals, materials, embedded PNG `Video` clips, `Skin`/`Cluster` deformers, and sampled `AnimationCurve`s.

### Verification
- Rebuilt both `viewer/Build/Windows/ProSekViewer.exe` and `viewer/Build/ProSekViewer.exe` (`errors=0`, `size=78,109,433 B`).
- Verified 60 FPS `.mp4` recording (`ffprobe`: `1280x720`, `h264`, `60/1` fps, `yuv420p` + stereo `44100 Hz` `aac` audio, exact `3.500000s` duration, `210` frames, zero UI overlay).
- Re-imported and 3D-rasterized runtime-exported `dancer_0630.glb`/`.fbx` (`9,835` verts, `13,243` tris, `227` bones, `7` skins / `109` FBX clusters, `131.98s` `motion_0630_01` animation, crisp sapphire irises + white eye-highlight cutouts), `stage_0630.glb`/`.fbx` (`48` meshes, `8,578` verts, `404` hierarchy nodes), `mv_scene_0630.glb` (`86` meshes, `58,529` verts, `73,944` tris, `1,408` nodes, `38` skins, `31` textures), and Python CLI `py_stage_0023.glb`/`.fbx`.
- `python -I -m unittest discover -s tests -t . -v`: **18/18 tests PASS**.

## 2026-12-13 — Spec-Compliant Binary FBX `7400` Fix (Meshy / Three.js `FBXLoader` & Blender 5.1)

### Root Causes & Fixes
1. **Missing Required FBX `7400` Sections & Metadata (`PjskExporter.cs`, `src/core/exporters/fbx_exporter.py`)**:
   - **Three.js `FBXLoader.js` (Meshy 3D preview) crash**: `Texture` nodes omitted `FileName`, triggering `TypeError: Cannot read properties of undefined (reading 'split')` at `FBXLoader.js:460`.
   - **Blender 5.1 & Autodesk FBX SDK crashes**: C# `ExportFbx` omitted `GlobalSettings`, `Documents`, `References`, `Definitions`, `Takes`, `NodeAttribute` (`LimbNode`/`Null`), `Pose` (`BindPose`), `Layer (0)` geometry TOC, `Name` children on `LayerElementNormal`/`UV`/`Material`, `AnimationCurve` `KeyAttr*` arrays, mandatory block sentinels on `AnimationStack`/`AnimationLayer`, and the CRC-matched Autodesk binary footer (`FileId` + `CreationTime` + `FootId` + 16-byte alignment + footer magic).
   - **C# hex-escape corruption**: `"\0\x01Deformer"` / `"\0\x01AnimStack"` / `"\0\x01AnimLayer"` / `"\0\x01AnimCurveNode"` / `"\0\x01AnimCurve"` were parsed by C# as multi-digit hex escapes (`\u1DEF`, `\u001A`) because `D`/`e`/`f`/`A` are hex digits; replaced all 17 separators with explicit `\u0000\u0001`.
2. **Right-Handed Y-Up Conversion, Unified Skeleton Bind Pose & Sub-Prefab Alignment (`PjskExporter.cs`, `fbx_exporter.py`)**:
   - Converted FBX geometry, normals, triangle winding (`(t0, t2, t1)` CCW), transforms, extrinsic XYZ Euler rotations (`RotationOrder = 0` with continuous `+/-180°` keyframe unwrapping), and skin clusters to right-handed Y-up (`UpAxis = 1`, `UnitScaleFactor = 100.0`).
   - Kept ancestor containers (`Position`, height-scaled `PositionOffset = 1.58`, and static stage nodes) as `Null` nodes rather than `LimbNode`s, aligned attached sub-prefab meshes (`Face`, `Hair`, `Acc`) into the primary skeleton's world bind space via shared bone bindposes (`M_mesh = W_bind[shared] * B_em[shared]`), set `Cluster.Transform = TransformLink^-1`, and derived consistent `Model` rest `Lcl TRS` and `BindPose` matrices (plus `_ehl_` `TransparencyFactor` texture linkage).

### Verification
- Rebuilt both `viewer/Build/Windows/ProSekViewer.exe` and `viewer/Build/ProSekViewer.exe` (`errors=0`).
- Verified re-exported `dancer_0001.fbx`, `dancer_0630.fbx`, `stage_0001.fbx`, `stage_0630.fbx`, `py_stage_0023.fbx`, and Python `py_miku_0001.fbx` with **0 errors** in both **Three.js `FBXLoader.js`** (`dancer_0001.fbx`: 8 skinned meshes, 13,005 tris, 8/8 embedded PNG textured materials, symmetric `1.549m` T-pose bbox, `125.02s` `motion_0001` clip) and **Blender 5.1** (EEVEE visual renders confirmed upright, un-mirrored `"01"` shoulder mark, transparent sparkling eye highlights, and clean frame 1 & frame 360 dance poses on Miku and Kanade).
- Added FBX `7400` structural assertions (`GlobalSettings`, `Definitions`, `Documents`, `Layer`, `Texture.FileName`, `BindPose`, binary footer) to `tests/test_exporters.py`; `python -m unittest discover -s tests -t . -v`: **18/18 tests PASS** (including `test_hardcode_lint.py`).

## 2026-12-13 — Complete 3D MV Shader, Post-FX, Planar Reflection & Character Shadow Parity

### What Was Implemented (1:1 from Decompiled GLSL ES 3.00 & `libil2cpp.so`)
1. **RE Codegen Extension (`games/pjsekai.yaml`, `tools/codegen/generate.py`, `generated/*`, `PjskGeneratedTypes.cs`)**:
   - Generated 23 additional timeline/rendering MonoBehaviour & PlayableAsset types from `dump_kit/dump.cs`: `ChromaticAberrationTrack/Clip`, `DirectionalBlurTrack/Clip`, `ScreenDistortionTrack/Clip`, `SolarizationTrack/Clip`, `IncidentLightTrack/Clip`, `MainCameraUvScrollTrack/Clip`, `LegacyDofTrack/Clip`, `CharacterReflectionColorBlendTrack/Clip`, `SekaiGlobalCharacterShadowLight`, `MaterialST`, `LiveMonitor`, and `Sekai.LivePerformance.CharacterShadow*`.
   - Fixed `LivePvPlayer.LoadMainTimeline` / `CharacterPlayer` to prefer `timeline.playable` over leftover `sample.playable` assets shipped inside MV bundles (e.g. `0100/camera`).
2. **All Remaining Camera Post-FX Passes (`ProSekPostProcess.shader`, `PjskPostProcess.cs`)**:
   - `MainCameraUvScroll` (`Clamp` / `Repeat` / `Mirror` wrap + `applyToScreenPos`).
   - `ScreenDistortion` (exact 3-harmonic sine wave + `_ScreenDistortionNoiseTexture` aspect-scaled scroll).
   - `ChromaticAberration` (`FullScreen` `_offsetR/G/B * 0.1f` from `VA 0x5489308` + `Lateral` radial `-0.0333333351` distortion).
   - `DirectionalBlur` & `RadialBlur` (Pass 11 exact 8-tap symmetric `8/21` and 16-tap radial `32/85` parabolic bell kernels with `(90° - deg)` direction mapping from `VA 0xAB7FA6C`).
   - `IncidentLight` orders 0..2 (`Add` Flare & `Multiply` Para using `1 / (len * len)` from `GetIncidentLightVector` `VA 0xAB7FC3C`).
   - `Solarization`, **Dual 3D LUT crossfade** (`_FrontLut` + `_BackLut` both sampling pre-LUT color), `LegacyDof` fallback in `PassDofCocPack`, and global `_PerformanceElapsedTime`.
3. **Specialized Stage, Planar Reflection, Monitor & Effect Shaders**:
   - **`ProSekStage.shader` + `PjskPlanarReflection.cs`**: Real-time mirrored planar floor reflection camera (half-res ARGB32 RT, oblique clip plane, `_SekaiRenderingReflectionPass` alpha=1 coverage, `CharacterReflectionColorBlendTrack` modulation, and Mode 1 water ripple distortion / polar UV), `LightMap-Emission` inverse-intensity glow, `Brightness/SphereMap` view-normal matcap, and `Penlight`/`FixedPenlight`/`Psylium` vertex-color LUT lookup.
   - **`ProSekMonitor.shader` + `PjskLiveMonitor.cs`**: Exact `Sekai/Live/Brightness/Monitor` sprite-sheet UV animation (`_LocalTime`, `_SheetValue`), `_BgTex` compositing, distance-faded LED `_SubTex` scanline mask, `_Brightness`/`_Fade`/`_FadeColor` + runtime `LiveMonitor` & `MaterialST` synchronization.
   - **`ProSekStageFX.shader`**: Exact 8-mode effect shader covering `Billboard-{Add,Transparent}` / `Flare/Billboard-Add`, `CrossLightFlare`, `RimDark-{Add,Transparent}` (`ndv^3`), `Specular/Transparent` (Phong reflect), `ColorMap-Smoke` / `ColorMap-Add-Smoke`, `ColorMap-Mask-Distortion` (dual scrolling distortion + world-Y `_Soft` fade), `Soft-Transparent`, and `Particle/Uber-{Opaque,Transparent,Brightness}`.
4. **Character Floor Shadows, CollaboE Variants, WaterEye & Outline Polish**:
   - **`ProSekCharacterShadow.shader` + `PjskCharacterShadow.cs` + `CharacterPlayer.cs`**: Projected/directional floor shadow quads beneath active dancers driven by `CharacterShadowTrack`/`CharacterShadowClip` with foot-height alpha attenuation and reflection-pass clipping.
   - **`ProSekCharacterToon.shader` + `PjskMaterialRemap.cs`**: `WaterEyeTrack` animated watery eye shimmer (`_WaterEyeWeight`), `Toon-CollaboE-Pearl` (`_DetailMap` + iridescent Fresnel + emission), `Toon-CollaboE-Eye` (sclera + iris + highlight composition), `_OutlineOffset` clip-Z bias, and `_UseOutlineSecondNormal` tangent normal support. Registered all 3 new shaders in `ProSekTools.PinnedShaders` (18 pinned total).

### Verification
- Rebuilt both `viewer/Build/Windows/ProSekViewer.exe` (`BuildWindows`) and `viewer/Build/ProSekViewer.exe` (`BuildPlayer`) with **0 errors** (`size=78,363,213 B`, 18 pinned shaders).
- Visually verified headless renders across 3 MVs:
  - **`0630` (*幸福刑*)** at `9.47s`, `36.33s`, `67.83s`, `98.75s`: zero regressions on pastel purple bars, lighting, bloom, and DoF.
  - **`0001` (*Tell Your World*)** at `10.50s`, `48.35s`, `60.25s`: `stage materials=23 unsupported=0 | dancer materials=8 unsupported=0`, planar reflection active at `y=0.000`, `IncidentLight` (101 clips), vertical `DirectionalBlur` (22 clips), and outward `RadialBlur` verified visually.
  - **`0100`** at `43.29s`, `50.30s`, `66.98s`, `84.95s`: `stage materials=23 unsupported=0 | dancer materials=169 unsupported=0`, live planar floor reflections of dancers' sneakers & monitors, full `Solarization` inversion, horizontal wave `ScreenDistortion` (167 clips), `ChromaticAberration` RGB split (23 clips), and `CharacterShadowTrack` verified visually.
- `python -m unittest discover -s tests -t . -v`: **18/18 tests PASS** (`OK`, including `test_codegen_is_byte_deterministic` and `test_hardcode_lint`).

## 2026-12-16 — FBX/GLB 59 Face Blendshapes, Unified Multi-Material Meshes, Supplied Face Lightmaps & Parity Inspection Viewer

### What Was Implemented
1. **Unity Runtime Exporter (`viewer/ProSekViewer/Assets/Scripts/Viewer/PjskExporter.cs`, `ViewerBootstrap.cs`, `PreviewCapture.cs`)**:
   - **Non-Readable GPU Blendshape Readback**: Added `ReadBlendShapes` supporting both readable (`GetBlendShapeFrameVertices`) and GPU-only `isReadable == false` meshes via Unity 2022.3 `Mesh.GetBlendShapeBuffer(BlendShapeBufferLayout.PerShape)` + `Mesh.GetBlendShapeBufferRange(s)` (40-byte stride: `uint index`, `Vector3 deltaPos`, `Vector3 deltaNormal`, `Vector3 deltaTangent`). On Miku's `Face`, reads all **59 non-empty blendshapes** (`45,476` sparse vertex deltas) including all 5 vowels (`BS_mouth.mouth_a/i/u/e/o`), blinks (`BS_eye.eye_close`), winks (`BS_eye.eye_wink_L/R`), eyebrows, and look targets.
   - **Unified Multi-Material Face Geometry & UV1**: Kept blendshape meshes unified (e.g. `Face`: `1,765` verts, `5` materials via FBX `LayerElementMaterial` `ByPolygon` and glTF multi-primitive shared accessors) instead of splitting `Face_0..Face_4`, so each expression drives skin, eyelashes, eyebrows, and eyes together 1:1. Added `TexCoord1` (`UVMap_SDF` / `TEXCOORD_1`) readback and export.
   - **Supplied Face & Character Lightmaps + Shadow-Off Option**: Embedded `_ShadowTex`, `_ValueTex`, `_FaceShadowTex` (`faceSdf`), and `_EyelashMaskTex` inside `.fbx` (via `Video`/`Texture`, non-destructive `SekaiShadowTex`/`SekaiValueTex`/`SekaiFaceShadowTex` OP connections, and `Properties70` metadata + skin ramp colors) and `.glb` (`images`/`textures` + material `extras.sekaiMaps`). Added an optional **Shadow-Off (Imports Only)** toggle (`_exportShadowOff` in `ViewerBootstrap.cs`, `--export-shadow-off` in `PreviewCapture.cs`, unlit emissive FBX + `KHR_materials_unlit` glTF).
2. **Python CLI Exporter (`src/core/unity_assets.py`, `src/core/exporters/fbx_exporter.py`, `src/core/exporters/gltf_exporter.py`)**:
   - Parsed `m_Shapes`, channel-5 `uv1`, and supplied lightmaps (`_ShadowTex`, `_ValueTex`, `_FaceShadowTex`, `_EyelashMaskTex`) onto `ParsedSubMesh` / `ParsedMaterial`, preferred primary MV character prefabs over duplicate `mdl_*`/`sit_*` prefabs, kept blendshape meshes unified, emitted FBX `BlendShape`/`BlendShapeChannel`/`Shape` deformers + glTF morph `targets` + `shadow_off` support, and extended `read_fbx_summary` / `read_glb_summary` with blendshape, UV1, and lightmap counts.
3. **Interactive FBX / GLB Parity Inspection Viewer (`tools/fbx_viewer/serve.py`, `tools/fbx_viewer/index.html`)**:
   - Built a standalone Three.js web inspector (`python tools/fbx_viewer/serve.py --open`) supporting `decoded/exports/` selection, drag-and-drop local `.fbx`/`.glb` files, FBX↔GLB switching, interactive sliders & 1-click vowel/blink/wink presets for all 59 blendshapes, embedded texture/lightmap gallery with PNG download, camera/animation controls, live Sekai Toon shader using supplied `faceSdf` (UV1) + `_ShadowTex` + `_ValueTex`, and a dedicated **Shadow-Off (Imports Only)** toggle.

### Verification
- Rebuilt `viewer/Build/Windows/ProSekViewer.exe` (`ProSekTools.BuildWindows`, `errors=0`) and re-exported `decoded/exports/dancer_0001.fbx` (`9.95 MB`) & `dancer_0001.glb` (`6.91 MB`): `4` meshes (`Body`, `Acc`, `Hair`, unified `Face`), `9,529` verts, `13,005` tris, `209` nodes, `4` skins, **59 blendshapes** (`45,476` sparse GPU entries, stride `40`), `2` UV layers (`UVMap`, `UVMap_SDF`), `7` embedded lightmaps (`12` total PNG textures), `125.02s` `motion_0001` clip.
- **Three.js `FBXLoader.js`**: 0 errors, `Face_mesh1` with 5 material groups, `hasUV1=true`, `59` morph targets (`mouth_a=0.02056m`, symmetric `eye_wink_L/R=0.01839m`).
- **Blender 5.1 EEVEE**: Verified BOTH `dancer_0001.fbx` and `dancer_0001.glb` import `Face` (`1,765` verts, `5` materials, `2` UV layers, **59 Shape Keys** + `faceSdf`/`_S`/`_H` images); visually verified close-up EEVEE renders of neutral, `mouth_a + eye_wink_L`, and `eye_close + mouth_happy`.
- **Interactive Parity Viewer (`tools/fbx_viewer/`)**: Verified live in Chrome with all 11 parity checks passing, warm Sekai skin ramp + `faceSdf` UV1 shading, Shadow-Off toggle, and clean wink/vowel deformation.
- `python -m unittest discover -s tests -t . -v`: **19/19 tests PASS** (`OK`, including blendshape/UV1/lightmap/shadow-off assertions and `test_hardcode_lint`).


## 2027-01-01 — Viewer playback, formation and performance layers

- Added director/free camera takeover, variable rate and frame steps, shared initial/switched vocal timing, paused movie controls, local per-song cast, stage and vocal choices, native wardrobe, expressions, FK/IK and rig-validated pose saves. Compatible actors retain pose edits on wardrobe reload. See [Viewer controls and verification](viewer-controls.md).
- Added manually sampled actor and stage tracks, native-parameter springs, penlight animation and live monitor feeds. `python -B -m tools.codegen.viewer_contracts --check` verified 74 selected types and 169 serialized fields. Unity resolves the generated UTJ components in `ThirdParty.SpringBone` and the derived component in `Assembly-CSharp`.
- Windows player build succeeded. 13 Unity fixtures and 12 targeted Python tests passed, including synthetic camera, spring, pose reload, penlight, monitor readback, water/fog/specular, routing and cue cleanup checks. The standalone silent 30 fps probe stepped 60 → 62 → 61, with video and audio positions matching at 2.06667 s and 2.03333 s. The optional wardrobe probe found 26 characters, 31 distinct bodies, 31 faces and 1,020 head specs via metadata/file presence only.
- Validation was synthetic and metadata-only, not a visual or audible comparison with game performances. Physics, penlight motion, cut-ins, sub-camera projections and substitute shaders have documented fidelity limits. No new third-party runtime implementation or game bundles are part of the source changes.

## 2027-01-01 — Viewer timing, studio, capture and local media

- Fixed director and adjustment clip timing, the five `camera_abjustment` name cases, activation and hold windows, spawned-effect routing, dynamic monitors and the separation of actor camera and reflection cues. Added explicit alternate-performance selection and an optional viewer-only performer grid.
- Extended Pose Studio with viewport editing, multi-select, scale, redo, deletion and acting controls. Added motion sets, independent scenery, material controls, reversible photo mode, timed PNG/GIF, configurable MP4, animated scene/cast export, model format subsets, local audio cuts and LRC, Live2D masking and a single-actor story preview. See [viewer-controls.md](viewer-controls.md).
- Built Windows x64 with Unity 2022.3.62f3 (managed assembly 14:23:30 local; zero build errors). Passed 29 Unity checks, 12 targeted Python tests, the generated-contract check and ten windowed UI states at each of three resolutions. Silent standalone probes verified audio/movie stepping, story rewind, transparent portrait and solid 4K PNGs. The 0662 fixture checked 55 camera and 15 reflection clips on synthetic actors, including the 85.60/85.65 s boundary.
- Independent recording decode caught stale GIF colors with changing palettes. Disabled GIF delta optimizations. [check_viewer_recording.py](../tests/check_viewer_recording.py) rejects the previous GIF at frame 4 and passes the rebuilt PNG sequence, GIF and MP4: ten correctly ordered, oriented frames at 20 fps, 0.500 s and synthetic silent audio only in MP4.
- Verification used synthetic scenes, local metadata and silent generated media, not real-MV comparisons or external authoring applications. Only 12 of 193 stage/camera-ready songs had cached setup in the checked index. See [prosek-viewer-gaps.md](reports/prosek-viewer-gaps.md) for input constraints, supported formats and outstanding fidelity checks.

## 2027-01-01 — Setup coverage, camera bindings and animated model checks

- Built the Windows x64 player with Unity 2022.3.62f3 (managed assembly 15:18:22 local; 82,047,846 bytes reported, zero errors). Passed 32 Unity checks, 15 targeted Python tests and the generated-contract check. Two isolated catalog exports produced identical catalog, manifest and wardrobe files without changing the active catalog.
- Added validated native and local JSON setup resolution, explicit setup/fallback filters, ID search, required-track checks, missing optional resources, stage-only preview and rollback for stage changes. The local index found 193 ready 3D songs, 12 with a song setup and 181 on fallback stage 1. Native 0060 declares 100600; the child lacks both required timelines. No missing stage assignments or alternate links were guessed.
- Unity loaded 19 supplied camera timelines, 19 character timelines and nine native setups. Confirmed the five adjustment aliases, 0001 timing and activation edges, and five sub-camera sets. An Animator-backed camera hierarchy fixed 0729's near-plane curve (0.010–0.100). The actual 0662 tracks passed 55 camera and 15 reflection clips on 11 neutral slots, including reverse seeks and rebinding. These checks were not full-scene visual comparisons.
- Improved fixed-step springs, stage/penlight bindings, live monitors, motion-part selection, gaze and Cubism playback. Local stories support up to eight actors. The standalone player checked two-speaker layout and rewind, transparent and solid photos, movie/audio stepping and an animated GLB reimport. Ten windowed views passed at each of three sizes; independent decode passed for PNG, GIF and MP4.
- [Blender verification](../tests/check_viewer_ensemble.py) passed both animated GLB and FBX in Blender 5.1.1, including two synthetic skeletons, morphs and evaluated vertices. Player FBX import remains static. See [viewer-controls.md](viewer-controls.md) for supported inputs and reproducible checks, and [prosek-viewer-gaps.md](reports/prosek-viewer-gaps.md) for input and fidelity limits.


## 2027-01-01 — Final local MV validation and documented blockers

- Fixed the local-vocal validation false negative: paused repeat-seeks compare the requested transport time while the source remains paused, then the running check measures the actual source clock. Rebuilt Windows player at 23:51:18 local; Unity build reported `result: Succeeded size=82064230 errors=0`.
- Re-ran the editor fixture suite: **33/33 passed**. Generated viewer contracts: **74 types, 169 serialized fields, 17 files**. Targeted Python regression suites: **16 passed**. `git diff --check` passed.
- Explicit native selection passed **14/14** (`0041, 0052, 0067, 0153, 0324, 0368, 0384, 0398, 0411, 0422, 0424, 0681, 0728, 0761`). This confirms setup/cast/stage/dependency selection, not full parity for every performance.
- Local rendered checks passed for **0324** and **0001**: principal actor counts matched, stage/decorations loaded, temporary frame luma statistics were non-flat, and repeat-seeking 16 seconds returned identical camera/image statistics. **0001** also loaded the authorized local `0001_01.wav` and passed the clock check with **0.00074 s drift**.
- Added a distinct `[ProSek MV] BLOCKED` result (exit code `2`) for 0769 when its required official decoration/camera-decoration input is absent. No substitute stage or decoration is used. 0771 remains blocked by the absent song/catalog row; 100600 remains blocked by absent separately named camera/character timelines and does not inherit 0060 tracks.
- Same-time reference/emulator comparison was **not run**. Do not treat local file presence, setup selection, synthetic fixtures or local render/audio clocks as original-game visual/audio parity.

## 2027-01-01 — MuMuPlayer MV sync and local dependency index

- Updated the official JP app to 7.2.0 and completed the MV batch. It supplied 0769 and 0771 timelines but no setups. Individual 3D MV access supplied 14 main setup files, 23 related records and the missing 0324 timelines. Decorations for 0010 and 0026 are present. No song batch, account purchases or unlocks.
- Added 120 files (190,738,880 bytes) to the ignored fallback store, SHA-256 checked twice. Kept both original catalogs and all prior files. Skipped eight size mismatches, three dependants and five unlinked items. The [local index reader](../viewer/ProSekViewer/Assets/Scripts/Core/LocalMvIndex.cs) and asset browser now accept a separate, dependency-first supplement. The player found 120 additions and 159 dependency links, 51 setups and 1,182 timelines.
- On the same binary, 3D readiness rose from 193 to 195. JSON-backed songs rose from 12 to 13, 14 new native files were added and explicit selection later passed all 14; fallbacks fell from 181 to 168. The index opened zero bundles. 0769 still lacks its decoration. 0771 lacks a song row; 100600 has no separate timelines. New file presence does not establish rendering or audio parity.
- Windows x64 rebuild with Unity 2022.3.62f3 (19:15:42 local; 82,052,454 bytes reported, zero errors) reproduced the index counts and passed the silent standalone checks. Passed 33 Unity fixtures, 15 targeted Python tests and the generated contract check. This was superseded by the final 00:02:44 rebuild and 16-test regression run. See [coverage and limits](reports/prosek-viewer-gaps.md) and [viewer controls](viewer-controls.md).
- Documentation follow-up: [final validation and remaining limits](reports/prosek-viewer-gaps.md#open-items-and-acceptance-checks) distinguish the missing 0769 decoration, absent 0771 song row, unavailable 100600 child tracks, passed local renders/audio clock and not-run emulator parity. [Manual checks](viewer-controls.md) cover the expected viewer labels.


## 2027-01-02 — Dynamic inventory, cut-in timing and MuMu numeric comparison

- Rebuilt the Windows player at managed assembly `01:30:18` local (`82,073,958` bytes, zero build errors). Unity feature fixtures passed **35/35**; generated contracts remained **74 types, 169 serialized fields, 17 files**; the targeted Python regression suite passed **23 tests**.
- Fixed local `tools.mv_inventory` mode to merge the additive `mv_local_index.json` dynamically, validate configured hashed paths and container lengths, and discover all indexed timeline kinds. It now reports `39,464` bundle entries (`120` logical additions and `159` dependency links) instead of silently scanning only the old 39,344-entry base manifest. The base manifest/catalog and protected payloads were not replaced.
- Fresh player checks: **27/27** native setup selections; `ready=192`, `fallback=168`, `missingSetup=1`, `missingScenery=3`, `unchecked=0`, `optional=3`. 0771 is exact-ID visible through a metadata-only sidecar but **BLOCKED** without `live_pv/mv_data/0771`; 0769 is **BLOCKED** without its decoration/camera-decoration pair; 0060 logs child 100600's authored cut-in window `[56.01667,68.01667)` and refuses to reuse parent tracks as a full alternate.
- Controlled official Tell Your World (0001) through MuMuPlayer using the ordinary 3DMV screen. The numeric-only helper retained no image, video or audio payload. Warm-run loading remained nearly white until about 34.9 s after the play tap; candidate transitions thereafter did not yield a unique local-clock transform (ordered affine fit RMSE about 2.06 s, multiple plausible pairings). Documented as **not a parity claim** in [the validation report](reports/prosek-mv-validation.md).
- No purchase, unlock or protected-media extraction.

## 2027-01-02 — Offline readers and Windows PMD support

- Reviewed the original 47 URL findings, added shader includes and project files to the lint, and kept upstream attribution intact. The offline project excludes the updater. Eight lint tests check real vendor files, changed fingerprints, executable URLs, paths, and secrets.
- Fixed AnimeStudio short/truncated numeric reads, offset seeks and UnityWebData entry handling. Source build: zero warnings/errors, **12/12** checks including a Brotli dictionary vector. The other **23** targeted Python regressions and generated contracts passed.
- Fixed MMD null aliases, PMD root normalization and hierarchy/geometry validation. The first Windows check exposed missing CP932 data despite editor success. The Windows Mono build now packages its matching code-page assemblies. The `05:33:12` player passed Japanese bone mapping and textured PMX/DDS and PMD/TGA readbacks. The editor passed **37/37** checks, including **81** default passes over **17** MMD shaders.
- The combined importer/recording probe and independent PNG, GIF and MP4 checks passed (10 frames each, 20 fps). [Commands, logs and limits](reports/prosek-mv-validation.md#offline-importer-checks). Synthetic coverage only; the preceding MV results remain separate.

## 2027-01-02 — Sparse GLB morphs, VRM weights and PMX humanoid roles

- Loaded both real GLBs (682 sparse position targets total). Compared the three-second embedded clip against 526 source channels at eight sample times. The initial build dropped 26,753 small position deltas during Unity mesh packing; the follow-up retains all of them.
- Imported all 92 VRM outfits and retained all **9,844** extra influences across **8,280** vertices. Verified deformation from an extra joint at Unlimited skin quality. No model-specific code or changes to original assets.
- Read all 92 exported PMXs and checked the 54 role indices on each. A full textured reimport restored **54/54** aliases and moved 1,864 vertices in the mapped-hand test on both sides. That initial build exported only the four strongest weights per vertex. The follow-up adds a compatible extension for ProSek reimport.

## 2027-01-02 — ProSekViewer 1.3.0

- Preserved extended weights in an optional PMX comment, fixed tiny morph packing and rendered glTF emission in linear space. The 92 PMX round trips used one full textured outfit and 91 geometry/skin-only inputs. See the [changelog](../CHANGELOG.md).
- The `11:05:48` build was superseded by the `12:28:22` Windows rebuild (**82,137,102 bytes**, zero errors). The final player passed both real GLBs, the SchoolUniform VRM, tiny-morph and emission fixtures, and textured PMX/PMD checks. Editor **38/38**, AnimeStudio **12/12**, targeted Python **31/31**, generated contracts unchanged, and the independent source oracle passed **94/94**. [Current rig-fidelity evidence](reports/prosek-mv-validation.md#rig-fidelity) records exact GLB morph retention, 9,844 restored PMX influences, ordinary-row precision and 279 emissive samples.
