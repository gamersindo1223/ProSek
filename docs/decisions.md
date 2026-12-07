# Architectural & Plan Alignment Decisions

## D-001: Keep Dual Python + Unity 2022.3 Stack
- **Date**: 2026-12-07
- **Context**: `PLAN.md` Section 2 requires keeping the existing stack unless impossible for the MVP. The repository uses Python 3.12 (`UnityPy`, `msgpack`, `cryptography`, `numpy`, `Pillow`, `PyYAML`) for RE, catalog/manifest indexing, decryption, audio/video/Live2D tooling, and exporters, paired with a Unity `2022.3.62f3` application (`viewer/ProSekViewer`) for real-time 3D/2D rendering and UI.
- **Decision**: Retain both layers and formalize their boundary under `src/core/`, `src/game/`, `tools/re/`, `tools/codegen/`, `generated/`, and `viewer/ProSekViewer/`. Both Python and Unity C# consume config/generated artifacts produced from `games/pjsekai.yaml` and `dump_kit/dump.cs` rather than duplicating literals.

## D-002: Move Master AES Key/IV and Local Machine Paths Out of Source Code
- **Date**: 2026-12-07
- **Conflict with prior work**: `tools/pjsk_master.py` previously embedded the 16-byte AES-128-CBC key and IV as hex literals; `PjskStore.cs`, `ProSekTools.cs`, `decode_audio.py`, `extract_usm.py`, and `mcp/prosek_mcp.py` embedded developer-specific paths (`G:\R\ProSek\...`, `D:\coding-essentials\...`, `127.0.0.1:16384`).
- **Resolution (`PLAN.md` Section 1.2 wins)**:
  1. AES key and IV live exclusively in gitignored `.env` (`PROSEK_MASTER_KEY_HEX`, `PROSEK_MASTER_IV_HEX`), documented without values in `.env.example`, or derived via runtime/dump inspection.
  2. Game constants, magic bytes, container parameters, bundle templates, shader property names, skeleton bone names, and pinned artifact hashes live in `games/pjsekai.yaml` (exported to runtime config JSON for the Unity viewer).
  3. Hardcode lint (`tests/test_hardcode_lint.py`) enforces zero forbidden literals across tracked code.

## D-003: Replace Hand-Typed Dump Mirrors with Codegen Output
- **Date**: 2026-12-07
- **Conflict with prior work**: `PjskEffectTimeline.cs`, `PjskLightTimeline.cs`, and `PjskPaths.cs` contained hand-typed classes and string constants copied manually from `dump.cs`.
- **Resolution (`PLAN.md` Sections 1.2, 1.3, 5)**: `tools/codegen/` parses structured JSON extracted from `dump_kit/dump.cs` and emits deterministic C# and Python definitions under `generated/` (and generated C# mirror scripts synced for Unity serialization binding) carrying generator version, source dump SHA-256, and timestamp headers.

## D-004: Open-Source Live2D Runtime (`PurismCore`)
- **Date**: 2026-12-07
- **Context**: Live2D `.moc3` models exist in bundles, while the game's proprietary Cubism Core binary in the APK is arm64-only and under a proprietary SDK license.
- **Decision**: Continue using the MIT-licensed `PurismCore` (`SakuraMotion/PurismCore`, Cubism Core v6 ABI) compiled for Windows `x86_64` and Android `arm64-v8a` / `x86_64`.

## D-005: Export Pipeline Architecture (glTF 2.0 Primary, Binary FBX 7.4 Secondary)
- **Date**: 2026-12-07
- **Context**: `PLAN.md` Section 8 requires glTF as the primary export and FBX as secondary, covering mesh, skeleton, skin weights, materials, textures, and animations, verified by re-importing and matching vertex counts, bone counts, and animation lengths.
- **Decision**: Implement deterministic, dependency-light glTF 2.0 (`.glb`/`.gltf`) and Binary FBX (7400) exporters in `src/core/exporters/` backed by real Unity bundle extraction (including body+face skeleton merge and animation curve sampling), callable both from the CLI/tests and directly from the Unity viewer UI ("Export glTF" / "Export FBX" actions).

## D-006: Commit Deterministic `/generated/` Output & Pin Header Timestamp
- **Date**: 2026-12-07
- **Context**: `PLAN.md` Section 3 allows `/generated/` to be committed or ignored as decided, while Section 5 requires both a header (`generator version, source dump hash, timestamp`) and byte-identical determinism for identical inputs.
- **Decision**: Commit `/generated/` so schema changes are reviewable in `git diff`, and populate the generated header timestamp from `SOURCE_DATE_EPOCH` or `client.pinned_release_timestamp` in `games/<game>.yaml` while recording wall-clock execution timestamps and durations in the per-run manifest.
