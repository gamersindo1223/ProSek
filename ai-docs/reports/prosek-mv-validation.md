# ProSek MV validation: dynamic storage and runtime evidence

**Date:** 2 January 2027 · **Repository:** `ProSek` · **Release:** `v1.3.0`

This report records the current ProSek-only validation. It separates three things that are easy to conflate: the official client's public index and ordinary cache, the Windows viewer's local store, and visual/audio parity. Finding a logical name in one store does not install it in the other, and a file-length match is not a rendered-parity result.

## What is fixed

- `tools/mv_inventory.py` now reads the configured public `AssetBundleInfo`, merges the additive `cache/data/prosek/mv_local_index.json` when its `baseVersion` matches, validates the configured hashed paths and advertised container lengths, and discovers timeline kinds from the index instead of assuming six fixed tracks. It leaves the base manifest and catalogs untouched.
- The Windows player loads the same sidecar dependency graph (`120` logical additions, `159` links) and reports `39,464` indexed bundles. The local song supplement contains one metadata-only row: **0771 クローバー♧クラブ -C♧C- / ゆうゆ**, catalog data version `7.2.0.51`, cast `[25,5,6,7,8]`, vocals `1328` and `2169`, release condition `5` (music shop). It grants no entitlement and supplies no setup.
- The runtime no longer treats a child ID as an independent performance merely because it resembles its parent. For **0060 → 100600**, the parent cut-in timeline records the authored window **`[56.01667, 68.01667)`**. The child remains a diagnostic link because separately named child camera and character timelines are absent; parent tracks are not reused.
- The local build reports **27/27 native setup selections**, `ready=192`, `fallback=168`, `missingSetup=1`, `missingScenery=3`, `unchecked=0`, `optional=3`. Selection verifies setup/cast/stage/dependency binding; it is not full-scene parity.
- The MV validation build passed **35/35** Unity fixtures and **23** targeted Python tests. The [offline importer checks](#offline-importer-checks) extended that to **37/37** fixtures and **31** targeted Python tests. The [rig fidelity checks](#rig-fidelity) passed **38/38** fixtures and compared **94** local rigs. Generated viewer contracts remain **74 types / 169 serialized fields / 17 files**. The importer runs did not repeat the earlier MV selections.

## Dynamic storage layout

The official app's public bundle index is:

```text
/sdcard/Android/data/com.sega.pjsekai/files/data/AssetBundleInfo
```

The physical bundle path is derived from each index entry, not from an ID substring:

```text
<configured public store>/<cacheDirectoryName>/<cacheFileName>
```

The separate master directory is derived from the generated `MasterDataConstants.sizeoffs` value under the app's public external-files root. The inventory only stats that archive and reads the public bundle index; it does not open or decrypt protected master data or bundle payloads. The Windows configuration source is [`games/pjsekai.yaml`](../../games/pjsekai.yaml#L50-L118), and the path derivation used by the sync helper is [`tools/sync_store.py`](../../tools/sync_store.py#L21-L33).

Run a read-only local inventory from the repository root:

```powershell
python -B -m tools.mv_inventory 769 771 100600
```

Run against an explicitly selected, already-authorized emulator index (replace the placeholders; do not use a different serial):

```powershell
python -B -m tools.mv_inventory --serial "$env:PROSEK_ADB_SERIAL" --adb "$env:PROSEK_ADB" 769 771 60 100600
```

The optional `--tables <folder>` argument joins plain text metadata tables only when `versions.json.assetVersion` matches the index. `--write-songs` creates the additive `mv_local_songs.json` and refuses to replace a conflicting existing file. The table snapshot used here is a public factual mirror, not an official Sega endpoint; it was pinned to the 7.2.0.50/7.2.0.51 text snapshot and was used only for identifiers, cast, vocals, artist and release-condition metadata.

## Evidence by case

### 0769 — PERFECT GREEN。

The official client acquired these files during ordinary 3DMV playback, but they are **not present in the Windows stores**. No protected payload was copied in this continuation.

| Logical name | Emulator cache relative path | Observed bytes |
| --- | --- | ---: |
| `live_pv/model/stage_decoration/0769` | `1d3e/8fa795cb75b6f15b369476371af1de04` | 19,727,748 |
| `live_pv/model/camera_decoration/0769` | `8606/633792e1eb5b2f5d54d7ee255df5d084` | 249,534 |
| `live_pv/model/mesh_flare_para/textures/0769` | `ee51/61269b193fff1154c563c6b73ac5c121` | 101,132 |

The six timeline files are locally indexed and length-valid, but the authored setup intentionally skips the base stage and requires the missing decoration/camera-decoration pair. The rebuilt viewer returns `[ProSek MV] BLOCKED`, with no stage-22 substitution. The two existing 2048×2048 ETC_RGB4 texture metadata records are covered by the converter profile and synthetic conversion tests; stale derivatives were not overwritten without an authorized plain input.

**Close condition:** make the matching official decoration inputs available through an ordinary authorized client/local-store path, then rerun `--check-mv 0769` and confirm the authored no-base scene instantiates. Do not manufacture a stage or infer a substitute.

### 0771 — クローバー♧クラブ -C♧C-

The Windows sidecar now makes the row visible by exact ID while honestly labeling it **local MV setup required**. Runtime output:

```text
[ProSek MV] 0771 クローバー♧クラブ -C♧C- / ゆうゆ: Catalog 7.2.0.51 / 5 dancers / local MV setup required; timelines=6; cast=25,5,6,7,8; vocals=2
[ProSek MV] BLOCKED 0771: missing local live_pv/mv_data/0771; catalog metadata only
```

The six 0771 timelines are present in the emulator/raw Windows store with the configured `ea5f/...` addresses, but there is no observed `live_pv/mv_data/0771` setup and the official client decision control is disabled by its normal music-shop release condition. No unlock or purchase was attempted. The viewer therefore does not invent a stage from the generic master `liveStageId` value.

**Close condition:** provide a compatible, authorized `MusicVideoData` setup and its declared dependencies, then rerun the exact-ID selection and render checks. A catalog row alone is not sufficient.

### 0060 → 100600

The native parent setup declares child `100600`, and the parent cut-in timeline is indexed. The player now logs:

```text
[ProSek] Cut-in parent=0060 index=0 child=100600 window=[56.01667,68.01667) cameraBound=False
[ProSek MV] child=100600 windows=56.02–68.02s (main view)
```

No separate child camera/character timeline pair was found. The child is not offered as a full alternate and no numeric-ID arithmetic is used.

**Close condition:** only a separately named, authorized child camera/character set with valid setup/stage/principal-cast evidence can enable a true alternate. Otherwise the parent cut-in window remains the correct result.

## Same-time MuMuPlayer comparison

The official JP app was controlled through ordinary 3DMV UI on a local MuMuPlayer instance, with **Tell Your World (0001)** and the original-member formation already selected. The comparison helper stored only numeric summaries (no screenshot, video or audio payload): dimensions, capture timing, luma mean/sigma, central-region luma, dark-pixel fraction and a downsampled frame-change scalar.

The first run included a cold/loading interval. After a second ordinary playback, the sharp numeric transitions were approximately **34.94 s, 36.28 s, 39.73 s, 40.86 s, 41.94 s, 43.25 s, 44.23 s, 45.30 s, 46.13 s, 49.84 s, 51.06 s, 52.23 s, 53.47 s, 54.50 s, 55.30 s, 56.05 s, 56.81 s, 58.27 s, 59.05 s, 59.83 s, 60.78 s, 66.56 s and 67.89 s after the play tap. The early 0–34 s samples were almost white and are treated as loading, not as performance landmarks.

The local Windows numeric scan has authored camera cuts at local performance times around **12.50, 15.50, 17.50, 21.00, 27.00, 32.50, 34.00 and 37.50 s**. The ordered landmark fit is not defensible: candidate pairing gives an affine fit with slope about `0.538`, offset about `28.47 s`, RMSE about `2.06 s`, and residuals up to roughly `3.6 s`, while the sample density and loading boundary leave multiple possible pairings. This is evidence of a different wall-clock/loading and authored-clock relationship, **not a parity pass or a valid synchronization transform**. The official app was returned to its normal paused-MV dialog; no recording or protected-media extraction was retained.

Local reference evidence remains separate: the supplied `0001_01.wav` tracked the local player and passed its bounded clock test. That does not establish official-game audio parity.

## Offline importer checks

**2 January 2027 · Windows x64 Mono · Unity 2022.3.62f3.** The editor and rebuilt player both loaded and rendered synthetic PMX and PMD files. No client files, production models, remote downloads or reference recordings were inputs to these checks.

| Check | Verified result |
| --- | --- |
| [URL policy](../../tests/test_vendor_lint_policy.py) | The original 47 flagged **lines** were 42 attribution/license/reference comments, three Brotli data lines and two updater constants. Three additional shader includes bring the total to 50 lines across 44 C#/shader files. The newly included reader project has one separate attribution comment. Counts refer to source lines, not distinct endpoints. |
| [Offline AnimeStudio harness](../../tests/AnimeStudioChecks/Program.cs) | **12/12**, source build with .NET 10, zero warnings/errors. Verified assembly identity and updater exclusion, endian handling, fragmented/truncated reads, bounded and offset streams, binary16, LZ4, Brotli round trip and an independent static-dictionary vector, LZMA and UnityWebData. Fixed partial numeric reads, view-relative seeks and entry insertion/ranges. |
| [Model files and readback](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ModelFormatChecks.cs) | Direct PMX 2.0 and PMD 1.0 reads, malformed versions/truncation, invalid PMD parents, cycles, triangle and material ranges. Temporary files went through `ModelCast.Pick.Load` → `PmxVrmImport.LoadPmx`. Checked skin, bones, Japanese alias, decoded DDS/TGA texels and red interior versus black exterior pixels on a 64×64 render. |
| Editor log (`unity_mmd_checks_v6.log`) | **37/37** feature checks. All **17** imported MMD shaders compiled **81** default material passes on this device. This is distinct from the actual triangle renders, which use `ProSek/GMDL`. |
| Build log (`unity_third_party_build_v4.log`) · player log (`prosek_mmd_runtime_v4.log`) | `Succeeded`, zero build errors; both textured renders and `[ProSek runtime] PASS` with the silent 30 fps baseline clip. The Windows probe also verified photo/story and synthetic transport controls. |
| Combined recording log (`prosek_mmd_recording.log`) | A repeat with `--check-mmd --check-recording` passed. The [independent decoder](../../tests/check_viewer_recording.py) verified 10 synthetic frames per format (PNG, GIF and MP4) at 160×90, 20 fps, in order and correctly oriented. |

**Why the editor was not enough.** A null standard alias and PMD's `0xffff` no-parent value broke the import path. After those fixes, the standalone player still failed at `Encoding.GetEncoding(932)`: the unstripped Mono build omitted dynamically loaded code pages. A linker descriptor alone had no effect. The [Windows build callback](../../viewer/ProSekViewer/Assets/Editor/ProSekTools.cs) now includes `I18N.dll` and `I18N.CJK.dll` from the current Unity Mono profile; both output files matched the installed versions byte-for-byte. The fixture supplies independent CP932 bytes for `センター` and checks the resulting `Hips` mapping, not an ASCII substitute.

**Lint scope.** The [scanner](../../tests/test_hardcode_lint.py) preserves vendor comments and checks `.cginc` and `.csproj` too. Only the unchanged dictionary and the excluded updater have source fingerprints. Changing either removes its URL exception. Tests insert an inert runtime URL into each affected source **in memory** and require a redacted violation. Secret and local-path checks still apply. [The reader project](../../tools/model_import/AnimeStudio/AnimeStudio.csproj) excludes `AIVersionManager.cs`; its network behavior was not exercised.

From the repository root, with a .NET 10 SDK and [local dependencies](../../tools/model_import/AnimeStudio/README.md) staged:

```text
dotnet build tests/AnimeStudioChecks/AnimeStudioChecks.csproj -c Release --disable-build-servers --nologo
dotnet tests/AnimeStudioChecks/bin/Release/net10.0/AnimeStudioChecks.dll
python -B -m unittest tests.test_hardcode_lint tests.test_vendor_lint_policy
python -B -m unittest tests.test_mv_inventory tests.test_viewer_setup tests.test_viewer_contracts tests.test_wardrobe tests.test_exporters tests.test_update_handling
python -B -m tools.codegen.viewer_contracts --check
```

For Unity use the [graphics-enabled editor and player instructions](../viewer-controls.md) and pass `--check-mmd` alongside `--viewer-check`. Require both `[ProSek MMD] PASS` lines, `[ProSek rig] PASS` for the rig fixture **and** `[ProSek runtime] PASS`. Logs are local build outputs, not repository assets.

**Limits:** no real PMX/PMD/VMD sample was available for comparison. The checks do not establish complex rig, IK, physics, every texture format or shader variant, Android/IL2CPP compatibility, or original-game audio/visual fidelity. No official MV blocker changed.

## Rig fidelity

**2 January 2027 · Unity 2022.3.62f3 · Windows x64 Mono, 12:28:22 local build, 82,137,102 bytes reported by Unity.** This follow-up is the current verified result for the three rig-fidelity fixes. The editor, build, standalone and comparison logs named below are local outputs under `cache/meta/`, not release assets. The independent comparison is `rig_fidelity_comparison.log`. No source model was modified.

- **Full PMX skin round trips:** native PMX remains standard BDEF4 for ordinary readers, but exports now add a bounded `ProSekSkin/1:` primary-comment record for vertices with more than four influences. ProSek reimport restored all **9,844** additional influence entries across **92/92** outfits with `extendedDiff=0`; the ordinary mixed-mesh rows stayed within one UNorm16 unit, with maximum absolute difference `1.13248825e-05`. Joint IDs and the 54-role map were checked independently. Removing the comment loses the additional influences, and reordering vertices or bones can invalidate the extension; third-party PMX readers still see only the standard strongest-four BDEF4 fallback.
- **Tiny position morphs:** both GLBs now retain all **672,498** source position-delta vectors exactly after coordinate reflection, including the previous **26,753** sub-`1e-5` vectors. The source comparison reports `deltaChanged=0`, **682** sparse targets and **201,746** nonzero vectors. A real bake fixture verifies `1e-6` and `1e-12` position movements at 0%, 50% and 100%. The retention marker is used only for position-only meshes with no real tangent vertex attribute; it is not exported as a morph or a tangent stream.
- **HighSchool emission:** the preview reads glTF `emissiveFactor`, `emissiveTexture`, UV0 sampler state and `KHR_materials_emissive_strength`, and the shader adds the emission in linear space before fog/blending. HighSchool rendered **31 emitting materials** (**16** texture slots, **15** factor-only materials, **14** source images); **279** independent RGB samples matched the embedded source textures and factors within **1/255**. Disabling emission changed **1,783** lit pixels in the real 128×128 render. Emission-map alpha does not become coverage.

## Rig import checks

The initial import run (`rig_source_comparison.log`) loaded both original GLBs and all 92 complete VRMs. The follow-up round-trip probe used the two original GLBs, the original full-textured SchoolUniform VRM, and **91 scratch-only VRM copies** containing byte-identical geometry and skin accessors but no image/material payloads. Thus the 94/94 result establishes importer, skin, morph and PMX behavior across all outfits; it does not claim 92 full textured reimports.

| Previously failing case | Fix and current evidence |
| --- | --- |
| GLB preview rejected sparse `POSITION` targets | [Preflight](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ModelFormatImport.cs) and [geometry decoding](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PmxVrmImport.cs) share the [bounded accessor reader](../../viewer/ProSekViewer/Assets/Scripts/Viewer/GltfMeshData.cs). HighSchool loaded **87,107 vertices, 64 shapes**; Wave loaded **50,854 vertices, 82 shapes**. |
| Embedded animation could not be reached | The three-second Wave clip matched **4,208** independent channel samples (526 channels × 8 times); maximum sign-corrected quaternion distance was `1.1344e-6`. |
| More than four source influences were lost on VRM import | The shared reader handles up to eight consecutive `JOINTS_n`/`WEIGHTS_n` pairs, combines duplicate joints, sorts and normalizes. Each outfit retained **107 additional influences on 90 vertices**; across 92 outfits: **9,844** extra influences on **8,280** vertices. An isolated extra-joint bake moved the sampled vertex by `0.00249940157`. |
| VRM → PMX lost humanoid roles and extended weights | `MmdExport` writes `ProSekHumanoid/1:` plus the optional `ProSekSkin/1:` record. PMXReader consumed **92/92** exports; all **4,968** role indices matched. The full-textured SchoolUniform reimport recovered **54/54** aliases, 45,746 vertices, 68,779 triangles, 190 bones, 16 morphs and 23 textured material slots out of 43; mapped-hand baking moved **1,864** vertices before and after. |

**Numerical comparison.** An independent NumPy reader decoded offsets, strides, sparse overrides and all weight sets by joint identity across **3,947,856 vertices and 6,223,895 positive influences**. All counts and IDs matched. The maximum difference between the normalized source and Unity’s stored weights was `4.08179895e-05`; the PMX round-trip oracle separately measured the ordinary-row bound above and exact additional rows. No positive source influence was lost.

**Repeatable checks.** The [shared rig fixtures](../../viewer/ProSekViewer/Assets/Scripts/Viewer/RigFormatChecks.cs) exercise unsigned 8/16/32-bit sparse indices, primitive offsets, replacement rather than addition, both VRM coordinate conventions, float and normalized integer weights, second-set-only vertices, an additional third set, deformation, tiny morph storage, emission factors/textures/samplers, PMX extended rows and matching PMX/VMD names. They reject malformed ranges, indices, encodings, sets, values and partial role maps. Sparse animation clocks remain unsupported. Use [viewer controls and test commands](../viewer-controls.md#rebuild-and-verify); `--check-rig` is an optional import smoke test, not the independent source comparison.

- Editor (`unity_rig_fixes_checks_fidelity.log`): **38/38**, including 17 imported shaders / 81 default material passes. Offline checks: **12/12** AnimeStudio, **31/31** targeted Python tests (23 regressions and 8 lint checks) and unchanged generated contracts (74 types / 169 fields / 17 files).
- Windows build (`unity_rig_fixes_build_fidelity.log`): succeeded with zero errors and included the Mono CP932 assemblies; standalone (`prosek_rig_fixes_runtime_fidelity.log`) passed both GLBs, the SchoolUniform VRM, the rig fixtures, the two synthetic textured MMD renders and the overall runtime check.

- **Release ZIP:** the Windows x64 archive contains 134 runtime files. After extraction outside the checkout, all 134 matched the tested player byte for byte. The extracted player passed `--viewer-check` with `--check-mmd`, three `--check-rig` inputs and `--check-recording` (`prosek_release_130_runtime.log`). Independent decoding confirmed ten frames each of PNG, GIF and MP4 at 20 fps. The archive excludes StreamingAssets catalogs, previews, models, logs and local configuration. This tests the player without shipping the local store, not playback of a complete MV on a new installation.

**Interoperability and limits.** The default Ultra preset evaluates unrestricted weights; other presets can limit deformation. Native PMX 2.0 itself stores at most four influences, so no third-party PMX engine gains native support for more than four from this extension. ProSek's optional comment is bounded by the reader's 1 MiB comment limit and is deliberately rejected when truncated or stale. The bundled PMX reader accepts at most 1,024 bones; Japanese fallback still applies to unannotated PMX/PMD. The emission check verifies source factors, textures, UV0 sampling and additive radiance, not every glTF PBR feature or the original game's complete material appearance. This verifies importer/exporter and shader fidelity, not general retargeting, springs, IK or game/MV parity.

## Reproducible checks

- [`tools/mv_inventory.py`](../../tools/mv_inventory.py) — dynamic local/device inventory and metadata-only supplement generation.
- [`tests/test_mv_inventory.py`](../../tests/test_mv_inventory.py) — seven inventory/path/version/texture regression tests.
- [`viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerMvChecks.cs`](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerMvChecks.cs#L67-L194) — explicit PASS/BLOCKED/FAIL runtime semantics.
- [`viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Branches.cs`](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Branches.cs#L12-L52) — declared branch/cut-in rules.
- `mumu-0001-numeric.json` (local only) — numeric-only emulator capture evidence.

Missing official inputs remain **blocked**, and unverified visual/audio fidelity remains **not claimed**.
