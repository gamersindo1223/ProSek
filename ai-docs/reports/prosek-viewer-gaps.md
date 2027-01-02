# ProSekViewer: implementation status and remaining checks

**Project Sekai · 2 January 2027 · Windows x64, managed assembly 12:28:22 latest rebuild · 82,137,102 bytes reported by Unity · ProSekViewer `v1.3.0`**

The [Windows player](https://github.com/gamersindo1223/ProSek/releases/tag/v1.3.0) now distinguishes a song's own setup from a fallback, samples the 0729 lens curve, and previews supported animated GLB files and multi-actor stories. See [viewer controls](../viewer-controls.md) for supported inputs and verification commands. The release ZIP contains the player only. Catalogs, models and test logs stay local.

**Last MV validation (01:30:18 build):** the local sidecar is merged into inventory (`39,464` bundles; `120` logical additions and `159` dependency links). The latest standalone selection passed **27/27** native candidates; aggregate counts are `ready=192`, `fallback=168`, `missingSetup=1`, `missingScenery=3`, `unchecked=0`, `optional=3`. Local rendered checks pass for 0324 and 0001, and 0001's supplied local-vocal clock passes. 0769 is **BLOCKED** by absent official decoration/camera-decoration input; 0771 is **BLOCKED** by absent local setup; 100600 is a timed 0060 cut-in, not an independent performance, because separate child camera/character timelines are absent. Numeric-only MuMuPlayer sampling was run, but its loading boundary and ambiguous landmark fit do **not** establish same-time visual/audio parity.

| Priority | Scope | Result | Still to verify |
| --- | --- | --- | --- |
| P0 | Main camera and adjustment | Validated five spelling variants, 0001 local times, director ends and 0729 near-plane animation on supplied timelines. | Height/heel compensation on replacement models and the final rendered frames. |
| P0 | Actor activation and visibility | Checked both 0001 activation edges and applied 0662 named camera/reflection tracks to 11 neutral slots. | Actor identity and visibility with a loaded cast after swaps and loops. |
| P0 | Spawned effects and monitors | Tested synthetic dynamic screens and five supplied sub-camera clip sets. | Effect sockets, material selection, stage bindings and projected images on 0662. |
| P1 | Cast, stage and studio | Setup source, stage overrides, manual motion choices, gaze, spring and penlight changes are in the build. | Actual rig, decoration, material and physics behavior. |
| P2 | Recording and models | Independently decoded recordings, animated scene interchange and [94 real rig imports](prosek-mv-validation.md#rig-fidelity). | Long captures, material fidelity, actual retargeting and unsupported format features. |
| P2 | Versions, lyrics, Live2D and scenarios | Local inputs, Cubism controls and up to eight simultaneous story actors. | Compatible inputs; no automatic media library, arbitrary Unity clip binding or complete scenario engine. |

## Verification history

The [rig follow-up](prosek-mv-validation.md#rig-fidelity) passed **38/38** Unity fixtures, **12/12** offline reader checks, **31/31** targeted Python tests and the generated viewer contracts check (**74 types / 169 serialized fields / 17 files**). The [earlier importer and recording probe](prosek-mv-validation.md#offline-importer-checks) passed independent PNG/GIF/MP4 decoding. MV selection, external Blender and three-size UI results below are from preceding builds.

| Check | Result | What it establishes |
| --- | --- | --- |
| [Unity Edit Mode checks](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerFeatureChecks.cs#L26-L97) | **38/38 passed** | Includes dependency-index, metadata, sparse morph, variable skin, alias, texture and shader fixtures. |
| Windows rig and MMD probe (`prosek_rig_fixes_runtime_fidelity.log`) | **PASS** for two GLBs, one VRM, PMX/DDS and PMD/TGA | Real-model import, tiny-morph, emission and synthetic rig checks; the textured MMD readbacks use synthetic triangles. |
| Unity mesh/source comparison (`rig_fidelity_comparison.log`) | **94/94** model checks, **92/92** PMX writer/reader checks | All 9,844 additional weights, exact GLB morph vectors and 54 roles per VRM; full textured PMX reimport on one outfit. |
| [Local metadata check](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerMetadataChecks.cs#L54-L129) | 47 files passed; **27/27 native setup selections** passed in the rebuilt player | Metadata and explicit selection agree on the native records. This does not establish full-scene visual parity. |
| Windows x64 build (`unity_rig_fixes_build_fidelity.log`) | Succeeded, 0 errors | Unity 2022.3.62f3 produced **82,137,102 bytes** and packaged the matching Mono code-page assemblies. |
| [Standalone MV checks](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerMvChecks.cs) | **PASS:** 0324 and 0001 local rendered samples; **PASS:** 0001 local-vocal seek/running clock; **BLOCKED:** 0769 missing scene pair, 0771 missing setup, 100600 cut-in-only. | Non-flat local render statistics, deterministic repeat seek, actor/stage/cue counts and explicit blocked-input semantics. This is local-player evidence, not original-game parity. |
| [Blender 5.1.1](../../tests/check_viewer_ensemble.py) and [player reimport](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerRuntimeCheck.cs#L244-L274) | Animated GLB and FBX passed in Blender; GLB passed in the player | Blender evaluated a stage, two independent skeletons, morph weights and deformed vertices at five sample times. The player checked both skins, morph target presence, hierarchy, motion, reverse seek and loop. |
| Photo and recording | Passed | Decoded transparent 1080 × 1920 and solid 3840 × 2160 PNGs; clock restored. Asynchronous GPU readback produced ten ordered 160 × 90 frames per format at 20 fps. |
| [Independent recording check](../../tests/check_viewer_recording.py) | Passed on new files; rejected the earlier GIF at frame 4 | PNG manifest and numbering, color, orientation, count, GIF/MP4 timestamps 0.00–0.45 s and duration 0.500 s. GIF silent; MP4 H.264 video plus 0.500 s AAC from synthetic silence. No staging files remained. |
| Windowed UI | 10 views × 3 sizes passed | Transport, audio, motion, pose, scenery, camera, photo, export, story and hidden UI painted at 1024 × 640, 1280 × 720 and 1920 × 1080. Center pixels confirmed the subject stayed visible with camera or export tools open. This was not a click-through of every option. |
| [Generated contracts](../../tools/codegen/viewer_contracts.py) and targeted Python tests | 74 types, 169 serialized fields, 17 files; **23 tests passed** | Contract consistency, setup export/rejection cases, inventory/path/texture checks, wardrobe indexing, exporters and update handling. Not a full repository test-suite result. |

## P0 — playback corrections

### Main camera and adjustment

[Director binding](../../viewer/ProSekViewer/Assets/Scripts/Viewer/LivePvPlayer.Timeline.cs#L117-L183) prefers active main-role tracks, excludes sub-camera and muted tracks, and uses restricted exact-name fallbacks for unbound assets. It never selects a sub adjustment just because the name resembles the main one. **Show performance layers** displays the selected main clip, adjustment and end source.

In **5 of 19** sampled camera timelines the only main adjustment uses the alternative spelling. All five actual clips bound to the main layer in the [metadata test](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerMetadataChecks.cs#L151-L187). The [director fixture](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerFeatureChecks.cs#L350-L411) also covers muted and sub-camera exclusions.

| MV | Song | Main adjustment in supplied metadata |
| --- | --- | --- |
| 0002 | ロキ | `camera_abjustment_0002` |
| 0010 | ハッピーシンセサイザ | `camera_abjustment_0010` |
| 0019 | シャルル | `camera_abjustment_0019` |
| 0026 | 劣等上等 | `camera_abjustment_0026` |
| 0110 | 千本桜 | `camera_abjustment_0110` |

**0729:** the streamed `main_camera_near_0729` curve changes `near clip plane` on `mainCam/Camera`. A transform-only test rig found the clip but applied nothing. The corrected [lens sampler](../../viewer/ProSekViewer/Assets/Scripts/Viewer/LivePvPlayer.Timeline.cs#L201-L246) uses an Animator on an isolated hierarchy with disabled cameras. Sampling the supplied take at 60 fps measured **0.010–0.100** on the near plane. On 0662, the main adjustment and one sub adjustment bound separately. Height and heel compensation still need comparison with different rigs.

### Performance time versus clip time

The [camera layers](../../viewer/ProSekViewer/Assets/Scripts/Viewer/LivePvPlayer.Timeline.cs#L14-L106) use the shared playhead but convert to local time with clip start, clip-in, speed, holds and looping. End selection is **explicit fixed director length → authored main pose end → raw fallback**. Long secondary stage, light or sub-camera tails do not extend playback. [Sampling](../../viewer/ProSekViewer/Assets/Scripts/Viewer/LivePvPlayer.cs#L2161-L2225) evaluates the cast before socket effects. [Recording](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PjskRecorder.cs#L184-L227) owns the 3D clock while capturing, so UI and keyboard starts do not double-tick it.

In **8 of 19** sampled main-camera timelines, the absolute difference between authored end and raw length exceeds 0.10 s. The difference can reflect an intentional hold or trim; it does not prove eight truncations.

| MV | Track start (s) | Authored end (s) | Raw length (s) | End − raw (s) |
| --- | ---: | ---: | ---: | ---: |
| 0001 | 6.000 | 135.600 | 126.367 | +9.233 |
| 0002 | 0 | 126.600 | 120.050 | +6.550 |
| 0003 | 0 | 123.300 | 125.717 | −2.417 |
| 0010 | 0 | 143.367 | 142.767 | +0.600 |
| 0041 | 0 | 172.567 | 159.283 | +13.283 |
| 0054 | 0 | 103.483 | 102.000 | +1.483 |
| 0057 | 0 | 115.833 | 113.517 | +2.317 |
| 0630 | 0 | 131.983 | 130.550 | +1.433 |

**0001:** Unity verified that performance time **6.000 s** maps to local **0.000 s** on the main camera and **0.2667 s** on the adjustment starting at 5.7333 s. Character animation ends around 132.600 s. A global six-second shift would be wrong. Unity also reported the 0003 trim and the longer 0041 director end shown above. Remaining visual checks include entry, 126.37 s, the final actor window, loop wrap, stepping, camera return, vocal changes and the last recorded frame.

All 19 sampled character and 19 light timelines and all 18 nonempty stage timelines contain nonzero extrapolation flags. The viewer now handles timed holds. Compare before, inside and after real holds; this is not proof of arbitrary Timeline blending.

### Character activation

[Activation evaluation](../../viewer/ProSekViewer/Assets/Scripts/Viewer/CharacterPlayer.Activation.cs) resolves a slot and insert flag from a named actor or explicit override, not track order. It combines ordinary Unity activation with hide overrides, applies post-playback state at director end and restores initial state on release. [Scene export](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Ensemble.cs#L9-L20) uses the same end-state rule.

In 0001, `Character0` has an unmuted window from **10.6667** to about **132.6334 s**. The [supplied track](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerMetadataChecks.cs#L195-L202) returned **off → on** at 10.66/10.67 s and **on → off** at 132.63/132.64 s. The [synthetic actor check](../../viewer/ProSekViewer/Assets/Scripts/Viewer/CharacterPlayer.Checks.cs#L35-L79) additionally exercises backward seeks, muted parents, inserts, explicit hides, post states and cleanup. Actual actor identity and active state after a recast still need a loaded scene.

### Spawned effects, stage screens and reflections

EffectDrawCameraSelectController and layer values (`dump_kit/dump.cs`) distinguish main (0), sub (1) and both (2). [Effect routing](../../viewer/ProSekViewer/Assets/Scripts/Viewer/LivePvPlayer.Effects.cs) now registers dynamic instances, scopes visibility to each camera, suppresses screen feedback and restores prior materials and visibility on disable, reuse and teardown. The fixture includes a synthetic sub-only effect, a previously hidden mesh, repeated registration, rewind, stop/resume and removal of a screen while preserving the stage feed.

**0662:** 40 referenced effect roots include eight main-only and five both-camera controller roots. `eff_0662_bg_black` and `eff_0662_10_glasscrack` each carry two sub-camera screens. The glass-crack root itself is main-only: **the camera drawing a surface and the image displayed on it are different choices**. Two curtain roots have stage-controller markers. Confirm these separately on the loaded scene, including late attachment, stage switch, loop and unload.

| Case | Supplied evidence and real-performance acceptance check |
| --- | --- |
| **0662 · actor routes** | 55 clips across 11 tracks. All six insert slots are main-only in **33.6833–45.9500 s**. All five principals plus insert slot 5 are main-only in **73.5833–85.5500 s**. The neutral-slot check passed at 33.60/33.80, 46.00, 74.00 and 85.60 s and on backward seeks. Compare both rendered views next. |
| **0662 · reflections** | Five principals have 15 suppression clips: **58.1167–73.5667**, **73.5667–85.6167**, **97.8167–104.0000 s**. Compare 58.05/58.25 and the join at 73.5667. At **85.60** all 11 are eligible for both cameras but five still suppress reflections; at **85.65** none should be suppressed. Repeat after recasting. |
| **0662 · stage** | Stage 9 setup (`catalog/mv_data/0662.json`) requests 1536 × 765. `stage_vr` has 17 sub screens; `stage` has 17 main screens. The primary decoration has 11 controllers and 11 sub screens; four other controllers are on other roots. Verify all 11 stage routes, main-only until 128.3333 s, especially when binding by order. |
| **Global reflections** | Ten suppression clips across 0002, 0003, 0063, 0110, 0286, 0630 and 0729 (four on 0729). On reflective geometry check suppression and recovery separately from actor-specific exclusions. |
| **Sub-camera** | 10/14 original flat setup snapshots and 8/9 supplied native setups request a sub-camera. The [feed rig](../../viewer/ProSekViewer/Assets/Scripts/Viewer/MonitorFeedRig.cs) now samples nested `subCam/Camera`, lowercase `subCam/target` and parent/child optical inputs. Compare framing, material placement and screen aspect in a rendered scene. |

The [0662 boundary fixture](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerFeatureChecks.cs#L233-L305) ran with synthetic clips and again with the [supplied named tracks](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerMetadataChecks.cs#L203-L214). Both runs passed on 11 neutral renderer slots, including cast release, rebinding and reverse seeks. The setup supplies five principals in order `20, 18, 17, 31, 19` plus six inserts, rather than the master count of one. The formation retains unit 31 even though its base character is 21. This checks slot and unit selection, not the actual dressed models.

**Five sub-camera samples passed:** 0010 pose; 0051 and 0110 pose, aim, FOV and lowercase target; 0662 pose, FOV, focal length, focus and one separate adjustment; 0729 pose, camera parameters and `useCameraParam`. The [monitor checks](../../viewer/ProSekViewer/Assets/Scripts/Viewer/MonitorFeedChecks.cs) separately cover camera switching, zero-valued keys, material-specific bindings, late screens, sheet/alpha changes and restoration. The [optional grid](../../viewer/ProSekViewer/Assets/Scripts/Viewer/MonitorFeedGrid.cs) was checked with colored tiles, excluding hidden actors and restoring the normal feed. It is off by default: `isRenderManyCharacter` does not specify an atlas layout.

**Historical only:** an earlier 0662 run recorded 11 actors, 22 reflection surfaces, eight texture decompression failures and 579 missing-script warning occurrences. This pass did not load that full scene, so those warnings are neither confirmed nor shown to be fixed. Warning occurrences are not independent broken joints.

## P1 — studio and performance tools

| Workflow | Implemented and checked | Remaining limits |
| --- | --- | --- |
| Photo and composition | [Reversible photo session](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PhotoSession.cs), [PNG capture](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PhotoCapture.cs), aspect and shot presets, FOV, roll, separate eye/target heights, light and sensitivity controls. | Alpha uses a dual matte and omits nonlinear post effects. Test hair, translucent props and the target GPU's memory limits. |
| Cast and pose | [Persistent per-song choices](../../viewer/ProSekViewer/Assets/Scripts/Viewer/CastFormation.cs), [viewport selection, multi-edit and scale](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PoseStudioViewport.cs), FK/IK, undo/redo, confirmed deletion and [versioned pose validation](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PoseStudioFiles.cs). | The wardrobe probe found 26 characters, 31 distinct bodies, 31 faces and 1,020 head specifications with **zero model bundles opened**. Test actual compatible part combinations, imports and pose reloads. |
| Acting and springs | [Gaze and root motion](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PoseStudioActing.cs) use eye origins and bind axes; Hold XZ preserves vertical motion. [Springs](../../viewer/ProSekViewer/Assets/Scripts/Viewer/NativeSpringsSolver.cs) use fixed ticks, fractional display poses, animated rest and wind, and sphere, capsule and panel contact with velocity correction. | Discrete collisions and rig mapping are approximate. Discontinuous seeks reset to the sampled pose rather than reconstructing all prior motion. |
| Standalone motion | [Companion matching](../../viewer/ProSekViewer/Assets/Scripts/Viewer/CharacterPlayer.MotionSets.cs) excludes conflicting actor, insert and gender variants. [Parts controls](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Motion.cs#L151-L204) let the user choose or disable companions without losing position or pause. | Unresolved matches stay off until chosen. Manual choices are session-local. Single-clip preview remains available. |
| Scenery and display | [Independent scenery and display](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Scenery.cs) preserves the standalone subject and provides material, stage, audience, outline and MSAA controls. | Independent audience visibility needs separable geometry. Shader and anti-aliasing results depend on the material and device. |
| Stage controls | [Camera target matching](../../viewer/ProSekViewer/Assets/Scripts/Viewer/StageCues.Bindings.cs#L78-L148) uses explicit bindings, decoration slots, paths, groups and numbered labels before matching by order. Missing or duplicate slots cannot silently point to a sibling. | Anonymous tracks can still depend on the ordering of an equal-size controller group. Decoration files must be present. |
| Penlights | [Animated bindings](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PenlightPlayer.cs) use source tracks, sparse local keys, supported HDR colors, rotation-preserving blends and updated bounds. | Disconnected geometry remains approximate. In the older inventory, 18/163 entries contain 383 animation objects. Compare 0001 (24), 0010 (22), 0057 (39) and empty control 0662 (0). Objects are not necessarily playable clips. |
| Alternate performance | The native **0060** setup explicitly declares `ChildIds = [100600]`. The [branch selector](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Branches.cs#L23-L47) checks matching IDs, required tracks, own or inherited stage and principals. It retains parent audio and position. [Automatic cut-ins](../../viewer/ProSekViewer/Assets/Scripts/Viewer/StageCuesShots.cs) change camera/transition only. | 100600 (`catalog/mv_data/100600.json`) has no local camera or character timeline, so it is unavailable. The legacy parent JSON (`catalog/mv_data/0060.json`) omitted the link. The 52 cut-in rows (`catalog/master/another3dmvCutIns.json`) do not supply child IDs. |

## P2 — capture, interchange and local media

- **Recording:** [output settings](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Recording.cs) expose 360p–4K, selectable rates and timed sequences. The [bounded writer](../../viewer/ProSekViewer/Assets/Scripts/Viewer/FrameSequence.cs) publishes completed outputs only. With per-frame GIF palettes, unchanged indices can denote changed colors. Disabling GIF delta optimizations fixed repeated blue frames where the next frame should have been red. The standalone decoder test catches this regression.
- **Scene export:** [ensemble sampling](../../viewer/ProSekViewer/Assets/Scripts/Viewer/EnsembleAnimation.cs) writes animated stage, cast or combined GLB/FBX. Corrected the nested FBX armature's world bind transform. Blender 5.1.1 imported both [synthetic exports](../../viewer/ProSekViewer/Assets/Scripts/Viewer/EnsembleChecks.cs#L32-L55), including FBX 7400. At frames 0, 1, 2, 3 and 3.75 at 24 fps, the external check verified stage and joint transforms, the two independent skins, Lift/Side morphs and evaluated vertices. The meshes are triangles, not production rigs.
- **Model import:** the [GLB preview](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ModelFormatImport.cs) supports dense embedded float `LINEAR`/`STEP` translation, rotation, scale and morph-weight channels. [Sparse `POSITION` morphs and multiple skin sets](../../viewer/ProSekViewer/Assets/Scripts/Viewer/GltfMeshData.cs) now work in both GLB preview and VRM import. The player uses node indices and inverse bind matrices. Preview starts paused, with clip selection, scrub, restart and loop. Local files are limited to 128 MiB; no external resources, sparse animation channels or cubic splines. Binary FBX import remains a static Y-up subset.
- **PMX interchange:** the [role map](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PmxHumanoid.cs) and optional [extended skin record](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PmxSkin.cs) preserve humanoid identities and ProSek-only additional influences in standard PMX comments. Native PMX remains four-weight BDEF4 for third-party readers. The [rig checks](prosek-mv-validation.md#rig-fidelity) do not establish full retargeting or original-game material parity.
- **Listening:** [local versions and LRC](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Listening.cs) distinguish manually assigned long/short cuts by song and vocal. [File handling](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ListeningFiles.cs) copies an explicitly selected authorized local WAV/Ogg unchanged. No automatic full-length catalog or lyric source was established.
- **Live2D:** [mask clipping](../../viewer/ProSekViewer/Assets/Scripts/Viewer/Live2DClipping.cs) handles intersections and atlas bounds. [Preview](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Cubism.cs) supports compatible Cubism JSON with motion fades, frame-rate-aware loops, expression release, manual parameters and amplitude-based speech. Fixed-step physics pauses and reconstructs a bounded history on seek. Dynamics remain approximate; arbitrary serialized Unity clip bindings are not supported. The older scan's 682 model entries, 198 motion bundles, 23,561 animation objects and 421 costume rows referencing 355 bundles are not playback counts. A previous model had 24 masked drawables out of 212 and 134 parameters; it was not visually rechecked here.
- **Scenarios:** [indexed dialogue and layout](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ScenarioSequence.cs#L9-L30) support up to eight [independent actors](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ScenarioCast.cs), motion, expressions, layers, scale, movement, exits, fades, background images and speaker-specific local PCM speech. The player checked a two-actor layout, speaker handoff and rewind without loading character assets. This does not interpret arbitrary scripts, resolve game sound IDs or implement the complete scenario player (`dump_kit/dump.cs`).

## Data coverage and reproducibility

### 1 January 2027 — MuMuPlayer cache update

The official JP client updated to 7.2.0. Its 201.1 MB MV batch added six timeline entries each for 0769 and 0771 but **no setups**. Opening individual available 3D MVs supplied setup records, six more timelines for 0324, five cut-in tracks and the missing decorations for 0010 and 0026. The separate song download was not selected. 0003, 0019, 0110 and 0729 had disabled confirmation controls; no purchases or unlocks were attempted.

| [Windows index check](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerRuntimeCheck.cs#L208-L241) | Before | After sync | Rebuilt player |
| --- | ---: | ---: | ---: |
| Songs passing the 3D file check | 193 | 195 | 195 |
| Validated JSON on a ready song | 12 | 13 | 13 |
| Native candidate without validated JSON | 0 | 14 | 14 |
| Fallback | 181 | 168 | 168 |
| Songs with known missing optional files | 2 | 1 | 1 |
| Bundles opened by the index check | 0 | 0 | 0 |

- **Why 14 new main setups removed only 13 fallbacks:** 13 previously ready songs gained a native candidate. The fourteenth, 0324, was not ready until its camera and character tracks arrived. The second newly ready song, 0769, already had JSON. That explains both the move from 193 to 195 ready and the drop from 181 to 168 fallbacks. Decorations 0010 and 0026 are now present; 0769 accounts for the one known optional warning. The index cannot yet count missing extras for unchecked setups.
- **Setup sources:** new main IDs are 0041, 0052, 0067, 0153, 0324, 0368, 0384, 0398, 0411, 0422, 0424, 0681, 0728 and 0761. The other 23 additions have no separate song row. The 51 setup files cover 27 song IDs and 24 other IDs. None of those 24 has a separately named timeline, including 100600 and 103240. A cut-in is not evidence of a complete alternate performance. All 746 master rows (`catalog/master/musicAlls.json`) specify `liveStageId = 1`; this cannot recover a missing stage assignment.
- **Local files:** 120 new files (190,738,880 bytes) verified against the device twice by SHA-256: 37 setups, 23 timeline files and 60 stage or related files. No existing file was replaced. No audio, video, character models or account files were copied. Eight optional files had unexpected sizes, three depended on a rejected file and five had no remaining link to a selected item. These stayed on the device, as did 16 updated effects with existing local names.
- **What the code fix did:** the 15:18:22 player found the extra files after the sync but still listed only 39,344 names. The 19:15:42 rebuild kept the same song counts, added 120 names and registered 159 new dependency links across 38 entries. Both the [loader](../../viewer/ProSekViewer/Assets/Scripts/Core/PjskBundleLoader.cs#L95-L125) and [asset browser](../../viewer/ProSekViewer/Assets/Scripts/Viewer/PjskAssetBrowser.cs#L27-L56) use the [local index reader](../../viewer/ProSekViewer/Assets/Scripts/Core/LocalMvIndex.cs#L27-L76). The player reported 39,464 names, including 51 setups and 1,182 timeline files. The partial 7.2.0.50 snapshot did not replace the 7.1.0.110 base. The supplement and copied files are local only.

### Open items and acceptance checks

| Case | Current evidence | What would close it |
| --- | --- | --- |
| **0769 — required scene pair** | All six timeline files are present, but the authored setup requires stage decoration 0769 and a camera decoration that are absent from both sanctioned local stores. The rebuilt `--check-mv 0769` path now reports **BLOCKED**, not FAIL/PASS. | Acquire the matching official bundles through an ordinary authorized game download, then rerun without a stage override and confirm the decoration renders while the authored base-stage skip remains. Loading stage 22 manually is not a fix. |
| **0771 — metadata-only song row** | The additive sidecar now exposes the verified title, artist, cast, vocals and release condition, but six timelines still have no local setup. Exact-ID check is **BLOCKED**, not synthesized. | Provide a compatible authorized setup and dependencies; rerun selection and render checks. |
| **0060 → 100600 — alternate disabled** | Native 0060 declares 100600. Its child setup (`catalog/mv_data/100600.json`) exists, but neither child camera nor character track is indexed. The parent has a cut-in track. The alternate remains **BLOCKED** and is correctly disabled; parent tracks are not reused. | Under the [current branch rules](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Branches.cs#L12-L47), obtain and verify the child camera/character tracks, stage and principal cast, then switch and return at the same playhead with parent audio. |
| **14 native setup candidates** | The latest run includes the original 14 explicit candidates and 13 additional native records, for **27/27** selected native setups. This validates setup/cast/stage/dependency selection, not full rendered parity for every song. | Keep the list in regression coverage and add per-song rendered comparisons only when matching official stage/decorations/material inputs are available. |

**Latest local run:** 0324 and 0001 rendered locally; 0001's supplied local vocal stayed aligned within the current check tolerance. Numeric-only MuMuPlayer sampling ran, but the loading boundary and ambiguous landmark fit do **not** establish same-time visual/audio parity. 0769, 0771 and 100600 remain blocked as described above.

**Catalog/input status:** 0771 is **BLOCKED** because its metadata-only row has no local `live_pv/mv_data/0771` setup. 100600 is **BLOCKED** as a standalone alternate because separate camera and character timelines are absent; its authored parent cut-in window is recorded from 0060. The remaining 168 fallback songs are subject to official release conditions and were not claimed as obtainable.

Record the song ID, build and catalog versions, setup source, timestamp, seek direction, expected and observed results, and available evidence. Mark missing inputs **blocked**, untested comparisons **not run**, and reproducible differences **failed**. A passing index or file checksum does not establish visual or audio parity.

### Resolution and source snapshots

- **Resolution:** [one shared reader](../../viewer/ProSekViewer/Assets/Scripts/Core/PjskBundleLoader.Setups.cs) prefers a unique matching native record on selection, then validated local or embedded JSON. It preserves explicit units, slots, decorations and branch metadata where present. **With setup** includes unchecked native candidates. The [stage picker](../../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerBootstrap.Setup.cs) allows an explicit available replacement or an authored empty base; it attempts rollback on a failed running swap and saves only successful swaps. No missing assignments were guessed.
- **Reproducibility:** two isolated [catalog exports](../../tools/export_viewer_data.py) produced byte-identical catalog, manifest and wardrobe outputs without overwriting the live catalog. The unchanged base index (`viewer/ProSekViewer/Assets/StreamingAssets/prosek/manifest_index.json`) is 7.1.0.110: 39,344 entries, 14 setups and 1,159 timeline entries. The corrected export classified 683 entries under the Live2D model prefix. The older manifest (`catalog/bundle_manifest.json`) is 7.1.0.90 with one setup. The separate older inventory (`catalog/bundles.jsonl`) has one setup and 978 timelines (163 IDs × six categories). Do not add these snapshots together.
- **Sample versus catalog:** the earlier supplied scan counted 259 decoded files, 96 named timelines across 20 MV IDs (19 each camera, character, light and effect; 20 stage), nine setups and a 167-ID joined index. Blank means unknown. The 15:18:22 metadata run loaded only the 47 selected camera, character and setup files. The timing table uses bound main `start + duration − raw length` with absolute differences over 0.10 s.
- **Declarations are not behavior:** the [generated client and data](../../viewer/ProSekViewer/Assets/Scripts/Generated/PjskGeneratedTypes.cs#L20-L21) are 7.1.0 and 7.1.0.92. The supplied declarations (`dump_kit/dump.cs`) have SHA-256 `ecbdf46da13cb3d02fd884b118ed4d062531abccd668470c2d540073f599ae4e`. The 42 concrete public `Sekai.Core.Live` classes ending in `Track` have declarations: [20 core](../../viewer/ProSekViewer/Assets/Scripts/Generated/PjskGeneratedTypes.cs#L443-L747), [14 actor](../../viewer/ProSekViewer/Assets/Scripts/Generated/Viewer/ActorCuesTimeline.cs#L11-L233), [8 stage](../../viewer/ProSekViewer/Assets/Scripts/Generated/Viewer/StageCuesTimeline.cs#L11-L144). This excludes Unity built-ins and non-track controllers. It does not establish working deserialization, bindings or rendering for all tracks.
- **0662 comparison:** record selected bindings and observed actor state in both camera views and reflections. Test the normal sub feed before enabling the optional grid.
