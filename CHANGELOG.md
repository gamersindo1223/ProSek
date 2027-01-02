# ProSekViewer changelog

## [1.3.0](https://github.com/gamersindo1223/ProSek/releases/tag/v1.3.0) — 2027-01-02

### Model import and export

- Open animated GLBs with sparse position morphs. Tiny facial movements previously lost during Unity mesh packing now survive import, playback and PMX reimport.
- Preview glTF emission from embedded UV0 textures, color factors and `KHR_materials_emissive_strength`. Emissive materials now stay visible even with a black base color.
- Keep additional joint weights on GLB and VRM import. PMX exports preserve humanoid bindings and extra influences for ProSek reimport. Other readers still get standard four-weight skinning. Keep both PMX comments and the original bone and vertex order to retain the extra data.
- Export a model, pose or supported clip to PMX/VMD, or sample an animated cast and stage to GLB/FBX. Binary FBX preview remains static.
- Fixed Japanese PMD/VMD names in the Windows player, PMD hierarchy handling, and partial reads and seeks in the offline model reader.

### Playback and editing

- Filter songs by setup availability and inspect missing scenery and optional files. Local catalog supplements can add metadata and dependencies without replacing the original index.
- Fixed camera adjustment timing, actor visibility windows, reverse seeking and paused audio/video stepping. A cut-in no longer appears as an independent performance without its own tracks.
- Added formation, wardrobe and pose editing, per-song choices, stage controls, springs, penlights and live monitor feeds.
- Added local audio versions and timed lyrics, Live2D motion and expression controls, and local stories with up to eight actors.

### Capture and verification

- Capture transparent or solid-background photos and timed PNG sequences, GIFs or MP4s. Fixed stale colors in GIFs with changing frame palettes.
- Added batch checks for local setups, performance playback, rig imports and recordings. Missing inputs report **BLOCKED** separately from viewer failures.
- Verified 38 Unity checks, 31 targeted Python tests and 12 offline reader checks. The rig comparison preserved all 672,498 GLB morph vectors and restored 9,844 extra influences across 92 PMX round trips. One outfit included a full texture round trip; the other 91 used geometry and rig data only.

### Windows installation

Extract the entire Windows x64 ZIP into a clean folder and keep the runtime folders beside the executable. Use your existing `PROSEK_STORE` or follow the [setup guide](README.md) to prepare a local store and catalogs. The ZIP does not include game data, models, recordings or local settings. The [viewer guide](ai-docs/viewer-controls.md) covers shortcuts and supported formats. See [validation and limits](ai-docs/reports/prosek-mv-validation.md#rig-fidelity) for test scope and outstanding input requirements.

[Compare with 1.2.0](https://github.com/gamersindo1223/ProSek/compare/v1.2.0...v1.3.0) · [Earlier releases](https://github.com/gamersindo1223/ProSek/releases)
