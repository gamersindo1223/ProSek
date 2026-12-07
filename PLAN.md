# PLAN.md: Game Asset Viewer (UmaViewer-style)

You are a working agent building a UmaViewer-style viewer for one game (the game this project's repo targets). The goal: load the game's official assets and let the user view models, textures, animations, and audio, then export them.

Read this whole file before touching anything. Follow it in order. When a rule here conflicts with a shortcut you are tempted to take, the rule wins.

## Existing progress: continue, but follow this plan

This project already has progress that was made from a simple prompt, without this plan. Do not restart from scratch and do not throw away working code. Instead:

- Audit what exists: build it, run it, and list in `PROGRESS.md` what works, what is broken, and what is missing.
- Compare it against this plan phase by phase. Mark each phase as `done`, `partial`, or `not started`, based on the real exit criteria, not on how it looks.
- Keep what already meets the plan. Refactor or replace anything that violates it (hardcoded values, hand-typed offsets, missing tests, no pipeline, and so on).
- Resume from the first phase whose exit criteria are not fully met, and carry on from there.
- Where existing work conflicts with this plan, the plan wins. Log the change in `docs/decisions.md`.

## 1. Non-negotiable rules

### 1.1 Git
- Check whether a git repo exists. If not, run `git init`.
- Commit all existing changes, exactly as they are, to a branch named `broken`:
  - `git checkout -b broken`
  - `git add -A && git commit -m "snapshot: previous state (broken)"`
- Never modify, rebase, or delete `broken` again. It is a frozen reference.
- Create `dev` from `broken` and do all further work there: `git checkout -b dev`.
- Continue the current progress on `dev`. Do not restart from scratch. Read the existing code first and keep what works.
- Commit small and often: one logical change per commit, imperative messages (`re: add bundle header parser`).
- Tag stable milestones (`v0.1-re-done`, `v0.2-pipeline`, `v0.3-mvp`).
- Never force-push. Never rewrite history on `dev`.
- Make sure `.gitignore` covers: raw game files, dumps, extracted assets, caches, keys, `.env`, build output. Never commit game assets, dumps, or secrets.

### 1.2 No hardcoding
Nothing that can vary may live in code. Specifically:
- Game paths, install locations, CDN/manifest URLs, app/client versions, bundle names, file extensions, magic bytes, XOR/AES keys, IVs, offsets, struct layouts, enum values, bone/skeleton mappings, shader names, and platform strings all live in config or generated files.
- Per-game config lives in `games/<game>.yaml` (or `.toml`/`.json`, but pick one and stay consistent).
- Secrets live in `.env` or a gitignored local config, with a committed `.env.example` that lists the variable names without values.
- Offsets, field layouts, and type definitions are generated from the dump output. Never type a magic number by hand when the dump can supply it.
- If you catch yourself writing a literal that describes the game rather than the algorithm, stop and move it to config or codegen.
- Add a lint or test step that greps for known forbidden literals (URLs, key-like hex strings, absolute paths) and fails the build.

### 1.3 Reverse engineering comes first, fast and deep
- RE is done before viewer work and as quickly as possible, but it must be thorough. Do not start the viewer on partial understanding.
- Work from the official client dump, not from guesses or third-party descriptions. Use the engine-appropriate tooling (for Unity/IL2CPP games, an IL2CPP dumper and the global-metadata; for other engines, the equivalent). Use whatever the project already uses if it is set up.
- Imported code and structures must be derived from the official dump output (class names, fields, offsets, enums, method signatures). Generate them; do not retype them.
- Pin the client version and file hashes for every dump so the work is reproducible.
- Decompile and read the real loading path: how the client fetches the manifest, downloads bundles, decrypts, decompresses, and deserializes. Mirror that path.
- Reach full coverage of the asset formats the MVP needs (section 8) before moving on. "Mostly works" is not done.

## 2. Working protocol
- Maintain `PROGRESS.md` at the repo root. After every meaningful step, append: date, what was done, what was learned, what is next, and any blocker. A new session must be able to resume from this file alone.
- Maintain `docs/formats/` with one file per format discovered: layout, header, compression, encryption, versioning, quirks, and how it was verified.
- Maintain `docs/decisions.md` for any non-obvious choice and why.
- Use the stack already present in the project. Do not switch engines or frameworks unless the existing one is impossible for the MVP; if so, record the reason in `docs/decisions.md` first.
- Fail loudly. Errors need context (file, offset, expected vs actual) and go to a log. No bare `except`, no swallowed errors, no silent fallbacks.
- If blocked for more than a reasonable attempt, log it in `PROGRESS.md`, work on the next unblocked task, and report it.

## 3. Repository layout (adapt to the existing structure, do not rewrite it for its own sake)
```
/games/<game>.yaml        per-game config (no secrets)
/.env, /.env.example      secrets / variable names
/tools/re/                RE pipeline scripts
/tools/codegen/           generators for structs/parsers from dump output
/src/core/                loader, cache, renderer, UI, exporters
/src/game/                game-specific adapter generated or driven by config
/generated/               codegen output (reproducible; commit or ignore as decided)
/tests/                   unit, golden-file, smoke
/tests/golden/            expected outputs
/docs/formats/            format documentation
/docs/decisions.md
/PLAN.md, /PROGRESS.md, /STATUS.md
```

## 4. Phases and exit criteria
Do not advance until the exit criteria of the current phase are met and committed.

- **Phase 0: Bootstrap**
  - Git setup per section 1.1.
  - Audit the existing code as described in "Existing progress" above: build it and record what works and what is broken in `PROGRESS.md`.
  - Mark every phase as `done`, `partial`, or `not started` against its exit criteria.
  - Create whatever is missing from the config skeleton, `.env.example`, `.gitignore`, and `STATUS.md` (section 10).
  - Exit: repo is on `dev`, `broken` is frozen, the audit is written, and the starting phase is identified.
- **Phase 1: Reverse engineering**
  - Obtain the official client for the pinned version. Record version and hash.
  - Run the dump tooling and store output in a gitignored location.
  - Map the full asset delivery path: manifest, catalog, download, decrypt, decompress, deserialize.
  - Identify and document every format needed for the MVP.
  - Exit: every MVP asset type can be located, decrypted, decompressed, and parsed by hand or script. Formats are documented in `docs/formats/`.
- **Phase 2: Reproducible RE pipeline**
  - Implement section 5.
  - Exit: one command takes a clean checkout plus the official client to generated code, with no manual steps.
- **Phase 3: Parsers and tests**
  - Build parsers from generated definitions.
  - Write golden-file tests and smoke tests (section 6).
  - Exit: all parsers pass golden tests; the smoke test loads a real sample asset end to end.
- **Phase 4: Viewer MVP**
  - Implement section 8.
  - Exit: every MVP feature works against real assets of the game.
- **Phase 5: Performance**
  - Implement section 9.
  - Exit: performance targets in section 9 are met and measured.
- **Phase 6: Update handling**
  - Implement section 7.
  - Exit: a simulated version bump is detected, diffed, and flagged automatically.
- **Phase 7: Post-MVP**
  - Scenes, UI elements, and effects, in that order, each gated by the same pattern: RE, parser, tests, viewer support.

## 5. Reproducible RE pipeline
One command runs the whole chain: `fetch -> dump -> decrypt -> codegen` (e.g. `python tools/re/run.py --game pjsekai`).
- `fetch`: Read client/manifest source from `games/<game>.yaml`, verify hash, cache locally, idempotent.
- `dump`: Run dump tooling on client binaries and metadata; output types, fields, offsets, enums, method signatures in JSON; record tool version and arguments in run manifest.
- `decrypt`: Obtain and apply keys/IVs from `.env` or key-derivation routine; decrypt and decompress sample/full bundles; verify magic bytes and successful parse.
- `codegen`: Generate struct definitions, enums, and parser scaffolding from dump output into `/generated/` with deterministic headers.

## 6. Tests
- Golden-file tests (`/tests/golden/`) with explicit `--update-golden`.
- Smoke test loading a real sample asset end to end (mesh vertices, texture dimensions, animation duration, audio samples).
- Loud failures with file/offset/expected/actual context.
- Hardcode lint, round-trip tests, and glTF/FBX exporter re-import verification.

## 7. Update handling
- Compare current manifest/version against pinned version in last run manifest.
- Staging pipeline run, schema diff, format signal comparison, test execution, report to `reports/update-<version>.md`, no auto-promotion.

## 8. MVP scope
- Model viewer (meshes, skeletons, materials in 3D viewport)
- Textures (all GPU formats, channels/alpha, mipmaps)
- Animation playback (clips on skeletons, play/pause/scrub/loop/speed/clip selection)
- Audio (decode + play game audio formats with transport controls)
- Camera and lighting controls (orbit, pan, zoom, reset, adjustable lights, background color, preset camera)
- Export: glTF primary, then FBX (mesh, skeleton, skin weights, materials, textures, animations)
- Browsing: manifest-driven asset browser with search and filters by type and category

## 9. Performance
- Lazy metadata-first loading, disk cache keyed by bundle hash + pipeline version, in-memory LRU, streaming/chunked reads, off-thread decode/parse, progress + cancel, benchmark report at `reports/perf.md`.

## 10. Tracker table
Maintain `STATUS.md` with the game status row and MVP feature checklist.
