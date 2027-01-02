# Project Status Tracker

## ProSekViewer — 2 January 2027

**Latest Windows x64 rebuild:** managed assembly `12:28:22` local; Unity build report **82,137,102 bytes**, zero build errors. [Rig fidelity checks](reports/prosek-mv-validation.md#rig-fidelity) passed both GLBs and **92/92** VRM skin/PMX round trips in Unity, restoring **9,844** additional influences with exact extended rows and one-UNorm16-unit ordinary-row precision. All **672,498** GLB position morph vectors matched the source, and HighSchool's **279** emissive samples were within **1/255**. The player passed both GLBs, one VRM, emission/tiny-morph fixtures and the synthetic PMX/PMD checks. **38/38** editor fixtures, **12/12** AnimeStudio checks, **31/31** targeted Python tests and the independent `PASS 94` oracle passed. This is not full original-game/MV parity.

**Last MV selection run** (`01:30:18` build): **27/27** native setup selections; `ready=192`, `fallback=168`, `missingSetup=1`, `missingScenery=3`, `unchecked=0`, `optional=3`. Local inventory merges the sidecar: `39,464` indexed bundles (`120` additions, `159` dependency links), `51` setup names and `1,182` timeline names.

- [Dynamic storage and runtime validation report](reports/prosek-mv-validation.md): configured manifest/index discovery, exact physical evidence for 0769, metadata-only 0771 catalog addition, 0060 → 100600 cut-in window, and numeric-only MuMu timing evidence.
- [Implementation status and remaining viewer gaps](reports/prosek-viewer-gaps.md): local implementation and input/fidelity limits. 0769 remains blocked by missing decoration/camera-decoration bundles; 0771 by missing setup; 100600 by missing separate child camera/character timelines.
- [Viewer controls and checks](viewer-controls.md): exact-ID incomplete display, PASS/BLOCKED/FAIL semantics and reproducible commands. The cache remains local; the executable alone does not include it.

## Historical MVP baseline — 7 December 2026

The table and checklist below describe the original milestone, not current MV coverage or playback verification.

| Game | Engine | Client version | Asset format | Encryption | RE status | Pipeline | Parsers | Tests | Viewer status | Export | Last update |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| Project Sekai (`com.sega.pjsekai`) | Unity `2022.3.62f2` (IL2CPP) | `7.1.0` (data `7.1.0.92`) | UnityFS (`0x10`+XOR128), MsgPack, CRI ACB/HCA, CRI USM, Live2D `.moc3` | Custom 5/8-byte XOR header (bundles); AES-128-CBC (master data) | done | done | done | done | done | done | 2026-12-07 |

## MVP Feature Checklist

- [x] Git: `broken` frozen, `dev` active
- [x] Config-driven, hardcode lint passing
- [x] RE complete and documented
- [x] One-command pipeline
- [x] Parsers with golden tests
- [x] Smoke test
- [x] Model viewer
- [x] Textures
- [x] Animation playback
- [x] Audio
- [x] Camera and lighting
- [x] glTF export
- [x] FBX export
- [x] Asset browser
- [x] Lazy loading and cache
- [x] Streaming for large files
- [x] Update detection and schema diff
