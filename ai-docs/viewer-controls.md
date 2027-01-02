# ProSekViewer controls and verification

**Windows x64 · latest local rebuild 12:28:22 · 2 January 2027 · Unity build report: 82,137,102 bytes**

Extract the [Windows release](https://github.com/gamersindo1223/ProSek/releases/tag/v1.3.0) and launch `ProSekViewer.exe` with its data folder alongside it. Start in **Songs** for a performance, **Characters** for a model, **Audio** for listening or **Live2D** for a portrait or story. The [implementation report](reports/prosek-viewer-gaps.md) distinguishes tested behavior from work that still needs compatible local data.

## Play or inspect an MV

Choose **Songs → 3D**, **2D** or **Orig**. Search by title, artist, pronunciation or ID. An exact ID such as `0001` comes first. In 3D, **ready** requires a 3D listing, camera and character timelines, and a cached stage unless the setup explicitly skips the base stage. It checks availability, not whether every model, effect or sound will load.

- Use **All stages / With setup / Fallback** to separate songs with their own setup from those using a default. **With setup** includes native files that the viewer has not opened yet. Select the song to validate the file.
- **Setup on disk** means unchecked. **Song setup** means a matching native record. **Local JSON** means a validated local or embedded record. **Fallback** means no usable song-specific record; stage 1 is the default when no stage is specified. **Missing optional** lists absent extras, such as decorations, separately from required files.
- Clear **ready** to inspect incomplete entries. With a camera and usable stage but no character timeline, choose **Stage preview**. A missing camera prevents 3D preview. For a missing stage, use the stage arrows to select an available replacement. **No base stage** is offered only when the setup requests it.
- During a performance a stage change keeps the playhead, pause state and manual view. The viewer saves a running swap only after it succeeds. On failure it tries to restore the previous stage and reports any restore error.

| Control | Action |
| --- | --- |
| Space | Play or pause. |
| Left / Right | Seek five seconds backward or forward. |
| `,` / `.` | Pause and step one frame backward or forward. 3D uses the camera frame rate; movies use the video frame index. |
| `[` / `]` | Step between 0.25×, 0.5×, 0.75×, 1×, 1.25×, 1.5× and 2×. Click the rate to return to 1×. Audio pitch follows speed. |
| C | Switch between **Director** and **Free**. Returning to Director shows the shot at the current playhead. |
| Right drag / middle drag | Take over the 3D MV camera and look / pan. Shift + right drag also pans. In standalone view, right drag orbits. |
| WASD, Z / X, Shift | Move, descend / ascend and boost in Free or photo mode. Wheel dollies. FOV changes the lens, not the camera position. |
| H or F1 / Esc | Hide or show controls / restore a hidden interface. The top edge reveals shortcuts while controls are hidden. |
| F8 / F10 | Enter or leave photo mode / save the configured photo. |
| F12 | Quick, UI-free 1280 × 720 RGB PNG. Use F10 in photo mode for custom dimensions or transparency. |
| R or F9 | Start or stop the configured recording. |
| E | Toggle **Export Models** when available. |

Click the viewport to release keyboard focus from a text box. Scroll the details and tool panels for additional options. Below 1600 px wide, **Camera / Photo** and **Export Models** temporarily replace the library panel so the center stays clear. Close the tool to return to the library.

Use the vocal selector to change versions. A late audio load follows the latest requested time and pause state. A normal 3D performance starts at 6 s on the **shared** clock, not six seconds ahead of the sound. Camera layers use their own authored local times. Movies use a separate clock; seeking, stepping and rate changes depend on the decoder.

### Check newly cached MVs

Restart the viewer, choose **Songs → 3D → All stages** and search by exact ID. Use the song’s default stage rather than a saved override. The following results describe the local 2 January cache and latest rebuild, not a fresh installation.

| Select | What to check |
| --- | --- |
| `0010` or `0026` | Both previously missing decoration files are present. Check that **Missing optional** no longer names that decoration. File presence alone does not confirm it renders. |
| `0324` | This song now passes **ready**. Select it and read the setup label. **Song setup** confirms the native file loaded. If the label reads **Local JSON** or **Fallback**, record the **Setup** message instead of counting a native success. |
| `0769` | **No base stage** is intentional. **Missing optional: decoration 0769** is a separate missing file. A manual stage change can hide the symptom but cannot restore that decoration. |
| `0771` | Clear **ready** to inspect the exact-ID incomplete entry. The metadata-only supplement now shows `クローバー♧クラブ -C♧C- / ゆうゆ`, cast and vocals, but the missing local `mv_data/0771` setup keeps it **BLOCKED**. The six cached timelines do not establish a playable setup. |
| `0060` | Choose **Find cut-ins and alternate performances**. The parent cut-in track reports child `100600` at `56.02–68.02s` in the main view. The child remains disabled as a full alternate because separate camera and character tracks are missing; parent tracks are not reused. |

If your counts differ, check which [song catalog](../viewer/ProSekViewer/Assets/Scripts/Core/PjskMaster.cs#L191-L215) the viewer used. The tested Windows catalog contains 746 songs; the older raw-store copy has 744. The [local supplement](../viewer/ProSekViewer/Assets/Scripts/Core/LocalMvIndex.cs) adds file names and dependencies, not song rows. See [remaining checks](reports/prosek-viewer-gaps.md#open-items-and-acceptance-checks) for the evidence needed to close each case.

The game’s **3D・2D・原曲MV** batch and individual **MV視聴 → 3DMV** screens fetch different data. The batch added timelines, while individual available performances supplied setup records. The app can change MV retention to **save all** during the batch. Downloading on the emulator does not automatically update Windows.

The viewer looks for `prosek/mv_local_index.json` in the primary store, then the fallback store. The supplement must match the base manifest version and list dependencies before the entries that need them. Existing rows take precedence. Without the supplement, **ready** can still find files even when the asset browser lacks their names or dependency links. Keep both original catalogs.

### Supply a local song setup

The viewer indexes metadata without opening all the bundles. On selection it prefers exactly one valid native `MusicVideoData` record matching the song ID. If that is unavailable, it checks these sources in order:

1. `prosek/mv_data/NNNN.json` under the selected store, the player's persistent data directory, the fallback store and then StreamingAssets. Use at least four digits, for example `0001` or `100600`.
2. The selected catalog's embedded `setupRecords`.
3. The development repository's local setup directory (`catalog/mv_data`), if available.

Restart after adding or changing files. The [setup reader](../viewer/ProSekViewer/Assets/Scripts/Core/MvSetup.cs#L66-L131) accepts legacy flat records and version 2, with a 256 KiB file limit, a matching ID, 1–128 cast entries including a principal, and bounded stage, camera and part fields. Invalid records are skipped. A setup describes a performance; it does not supply missing timelines, models or textures.

[export_mv_data.py](../tools/export_mv_data.py) writes version 2 with explicit parent/child IDs and decoration slots. [export_viewer_data.py](../tools/export_viewer_data.py) includes validated records in the catalog. For an isolated test, run `python -B -m tools.export_viewer_data --no-mirror --out "<empty scratch folder>/songs.json"` from the repository root. Use a separate output folder: the exporter writes related indexes there too. This does not change the active catalog.

### Alternate performances and effects

- **Find alternate performances** reads the selected song's declared child IDs. A missing setup, camera, character track, required stage or principal cast disables that choice. A cut-in or a similar ID alone does not establish an alternate performance.
- Choose **Alternate** for a full visual change, or **Main** to return. The viewer keeps the parent soundtrack, playhead (clamped to the new end), pause state and manual view where possible. Edit the parent formation on Main; an alternate uses its own cast. Automatic cut-ins change the camera and transition, not the whole scene.
- **Show performance layers** lists the director clip, adjustment, end time and available cues. Toggle **Native springs**, **Penlights** and **Live monitors** independently. The counts are bound joints, usable clips and requested feeds, not a count of visible pixels. Empty penlight tracks do not generate a crowd. Springs use fixed steps and stay still while paused. A discontinuous seek resets them to the sampled pose rather than replaying their full history.
- **Performer grid on sub screens (viewer)** is optional. With a sub feed and GPU texture-copy support, it tiles 2–12 eligible visible performers. Otherwise the normal feed remains. This is a viewer layout, not a reconstruction of an original atlas.

## Cast, wardrobe and poses

**Songs → Formation:** select a slot, then **Native…** or **Imported…**. Use **Swap** and choose a second slot to exchange looks without moving the slot's choreography. **Reset slot** and **Reset cast** restore defaults. Applying a cast to a running MV reloads the dancers at the current time. Formation, stage and vocal choices are stored locally per song. An unavailable saved import falls back to a native performer.

**Characters → Native wardrobe:** choose **Outfit**, **Hair / face** and an optional head item. **Default** restores the authored choice, **None** removes the optional item and **Reset wardrobe** clears the standalone look. Standalone choices are saved per character. Entries depend on the local parts index; a listed part may still lack a dependency.

Open **Pose studio** in the character or 3D MV details. Pick a dancer first. Pause playback to work on a still pose, or leave it running to see the edit layered over motion.

| Tab | How to use it |
| --- | --- |
| **Face** | Apply an expression preset or adjust individual blendshapes. Available channels depend on the rig. |
| **Bones** | Enable **Viewport** for a skeleton overlay. Pick a joint in the view or list. Shift-click or enable **Multi** to change the selection. Include helpers and accessories if needed. Choose **Rotate**, **Move** or **Scale**, then drag the center or an axis, or use the numeric controls. **Fine adjustment** reduces drag sensitivity. Esc cancels a drag. |
| **IK** | Choose a limb or valid two-bone chain, pin its current endpoint and adjust target, swivel and weight. Release the pin to return to animation. |
| **Act** | Use **T-pose / rig reference** where mapped. Root motion can **Follow**, **Hold XZ** (keep vertical motion) or **Lock**. Lock the current head direction or choose **Off**, **Target** or **Camera** for gaze and adjust influence. Targets are dancer-relative. Gaze uses each eye's origin and bind direction, falling back to head movement if eye channels are unavailable. |
| **Poses** | Save or load a named pose. Confirm before replacing or deleting a saved file. Version 2 reads compatible version 1 poses. The viewer validates channels before changing the rig. |

**Mute** compares against the sampled animation; **Undo**, **Redo** and **Reset** act on the selected dancer's edits. Pose files live in `PoseStudio` under the player's persistent data directory. Compatible edits survive a wardrobe refresh on the same performer and slot. **Save first** before swapping performers, changing songs, importing a replacement scene or stopping an MV.

## Audition motion and change scenery

1. Load a character, then expand **Motion preview**. Search **Local** by song title, artist, ID or bundle, or enter a **Song ID** and click **Load clips**.
2. **Sets** groups body, face, transition, additive, position and camera clips on one clock. **Missing** lists absent parts. Conflicting actor, insert and gender variants are excluded. Use **Single** to audition one clip.
3. Open **Parts**. **Auto** uses compatible matches and leaves ambiguous parts off. **Prev / Next** selects a candidate; **Off** suppresses the part. Choices keep the playhead and pause state and are not saved across sessions. A name match alone does not guarantee rig compatibility.
4. Use **Next rig** to cycle through available cast imports and the native rig. Enable **Preview camera** when a set has a camera. Play, pause, restart, scrub, loop or change speed from 0.1× to 3×.
5. In the character details, expand **Show scenery & display**. Choose **Add scenery**, **Swap scenery** or **Remove** to change the environment without replacing the model, pose or motion. Use this panel rather than switching to the standalone **Stages** browser.

In an MV, the display panel can hide **Stage**. **Audience** is separate from penlights and needs separately identifiable geometry. Adjust native outlines or MSAA (Auto, Off, 2×, 4× or 8×, subject to device support). **Show material slots** filters by All, Native, Guest or Stage. Uncheck a slot to hide it, **Rescan** after changes, or **Reset display** to restore the original settings.

## Take a photo

1. In a 3D view, press **F8** or open **Camera / Photo → Photo mode**. This freezes the current shot. Exit recording and close any modal picker first. Photo mode is not a movie, card, audio or Live2D capture mode.
2. Choose 16:9, 9:16, 1:1, 4:5 or 4K, **Swap** dimensions, or type custom pixels. Each side must be 16–8192 px, within the GPU texture limit, and the total cannot exceed 16,777,216 pixels.
3. Choose **Scene**, **Solid**, **Alpha**, **Image** (local JPG/PNG) or **Sky** (gradient or 2:1 panorama with yaw). With a cast, non-scene backgrounds initially hide the stage, effects and camera props. Toggle their visibility separately. Alpha combines black and white renders and omits nonlinear post effects.
4. Choose **Original**, **Face**, **Full** or **Wide**. Adjust FOV (4–125°), roll, camera height and target height separately. **Lighting** changes key intensity, yaw, pitch and ambient. **Camera sensitivity** adjusts move, turn and zoom from 0.05× to 4×, also used by camera controls outside the session.
5. **H/F1** hides the tools. **F10** saves the framed PNG without overlays. **Esc/F8** exits and restores the prior camera, scene visibility, lighting and playback state. **Show last photo in folder** locates the saved image.

## Record a clip or sequence

Set **Output** under **Camera / Photo** or in the 3D transport before starting. All sizes are 16:9: **360p, 720p, 1080p or 4K**. Start small when testing a new device or encoder.

| Format | Frames per second | Duration and audio |
| --- | --- | --- |
| MP4 | 15 / 24 / 30 / 60 / 120 | **Record Clip** starts here. **Rec Full MV** starts at the MV in-point. Stops on request or at the end. Can include a matching available audio source. |
| PNG | 15 / 24 / 30 / 60 / 120 | Silent numbered frames and a JSON manifest. Choose 1, 3, 5, 10 or 30 seconds, capped by playback end. |
| GIF | 5 / 10 / 20 / 25 / 50 | Silent loop. Same time limits as PNG. Rates give whole-centisecond frame delays. |

Use **From MV start** for a timed sequence from the beginning. Use **R/F9** to finish early, or **Discard** to cancel. Wait for finalization before starting another capture. The recorder publishes completed output without replacing an existing destination.

3D recording uses a continuous 1× segment with looping off. Transport and scene changes are locked, but free-camera takeover remains available. Stop restores the previous rate, loop and pause preferences. Start a movie recording while the movie is playing at 1×. FFmpeg is required for MP4 and GIF. If FFmpeg cannot start, MP4 falls back to silent PNGs; for GIF, choose PNG manually.

When the repository is available, stills, recordings and exported models go to `decoded/captures`, `decoded/recordings` and `decoded/exports`. Otherwise the viewer uses the corresponding folders under its persistent data directory.

## Import and export models

Press **E** or choose **Export Models**. The panel shows the output folder and an **Open Folder** button.

- **GLB / FBX:** export one dancer, **Stage / scene**, **Cast** or **Scene + cast**, as available. Enable **Include animation when available**, then expand **Scene sampling**. Select 24, 30 or 60 fps and **From playhead** or the beginning, for 5, 15, 30 seconds or **To end**. Try five seconds first. No changing channels means a static export. Sampled transforms and morphs do not include live shader, monitor, particle or audio output.
- **Local models / PMX + VMD:** choose **PMX** for a model or **PMX + clip** / **PMX + pose** for a matching motion file. Disable animation to export a pose instead of an unsupported humanoid clip. PMX 2.0 supports readable triangles, bind bones, diffuse materials and supported vertex morphs. Native PMX stores the strongest four weights per vertex, renormalized; the export summary reports how many vertices have extended data. For vertices needing more, ProSek adds a bounded `ProSekSkin/1:` record in the primary PMX comment so ProSek reimport restores the full joint IDs and weights. Other PMX readers still use standard BDEF4. The loaded mesh is unchanged. VMD samples a generic clip at 30 fps or writes one pose. It does not retarget humanoid animation or export scale curves, physics or IK solvers.
- **PMX humanoid roles and precision:** when exporting a single mapped rig, ProSek stores the role-to-bone indices in the standard English comment (`ProSekHumanoid/1:`) and extended skin rows in `ProSekSkin/1:`. Keep both comments, vertex order and bone order intact to restore the mappings and additional influences. Removing a comment removes the corresponding extension. ProSek rejects malformed records with a recognized prefix. Position-only tiny morphs retain exact source vectors, including sub-`1e-5` movements; meshes with real tangent attributes are not given the retention marker. Unannotated PMX and PMD files use the Japanese bone-name fallback.
- **Local models / PMX + VMD → Browse → Open** replaces the current view after validation. Choose a local GLB or binary FBX up to 128 MiB. Save pending scene edits first.
- **Animated GLB:** playback starts paused. Use **Prev / Next** to choose a clip, then **Play / Pause**, **Restart**, **Loop** or the time slider. This preview has its own clock; open the same panel to adjust it. Supported clips use dense float `LINEAR` or `STEP` channels for node translation, rotation, scale and weights. `POSITION` morph deltas may be sparse, with either a dense base or implicit zeros. Skins and inverse bind matrices are supported. Use embedded, uncompressed resources. Sparse animation clocks and samples, external resources and cubic splines are not supported.
- **Skinned GLB / VRM:** use the **Local models** preview above for general GLBs; the CGSS catalog expects CGSSViewer exports. Load VRMs through **Custom / Loose Models**. Import accepts up to eight consecutive `JOINTS_n` / `WEIGHTS_n` pairs. The default Ultra quality preset evaluates all stored weights; lower presets can limit deformation. The GLB preview now reads emissive factor/texture/strength data on UV0 and retains sparse position morph vectors. See [measured rig fidelity and format limits](reports/prosek-mv-validation.md#rig-fidelity).
- **Binary FBX 7.x:** import is **static** Y-up geometry, normals and UVs with neutral materials. It does not load textures, skins, takes or advanced pivots. Animated FBX **export** is separate; choose GLB to preview animation back in this player.

## Listen and load timed lyrics

Choose **Audio** or **Play song audio** in Songs. Use the vocal picker, seek bar, volume and loop controls. Expand **Versions / Lyrics / Export audio**.

- Assign distinct local WAV or Ogg Vorbis files to **Long** and **Short**. Only assigned versions appear alongside **Default**. File and lyric associations are per song, vocal and cut for the current session; alternate cuts do not replace MV sound.
- **Load LRC** accepts local timed lyrics up to 1 MiB. Load cues for **Default** for the current vocal before opening a movie. 3D uses the performance time plus the audio offset, movies use their own clock and audio-only playback uses the selected cut. Replacing a cut clears its previous cues.
- **Export audio** copies the chosen authorized local file unchanged to a folder you select after confirmation. It does not download, extract or reconstruct audio, and it will not overwrite a file.

## Live2D and local stories

In **Live2D**, load a compatible model and expand **Motion & expression**. Browse for supported `motion3`, `exp3` or `physics3` JSON, select an available embedded asset, or load a local speech WAV. Controls include pause, seek, loop, expression weight, idle, physics, mouth and individual parameter values. **Reset** clears manual parameter edits. Playback uses motion fades, frame-rate-aware looping and expression release. Physics pauses with playback and uses a bounded replay on long seeks, so it can differ from uninterrupted playback. Mouth movement follows speech amplitude, not phonemes. Mask clipping and motion support depend on the model and data format.

**Live2D → Scenario → Open JSON…** accepts a local UTF-8 document up to 4 MiB. It opens paused. Try this text-only example without any extra files:

```json
{
  "FirstBackground": "#22354A",
  "TalkData": [
    { "WindowDisplayName": "Guide", "Body": "This way.", "Model": "-", "Duration": 3 },
    { "WindowDisplayName": "Guide", "Body": "Here we are.", "Duration": 2 }
  ]
}
```

Use **Play**, **Pause**, **Back**, **Skip**, the time slider or **Replay**. **Close** restores the previous Live2D preview. A story can show up to **eight actors at once**. Here is the two-speaker layout used in the player check. Replace `alpha` and `beta` with local costume names or listed model bundles to see the actors:

```json
{
  "FirstLayout": [
    { "Character2dId": 1, "Model": "alpha", "Position": [-1, 0] },
    { "Character2dId": 2, "Model": "beta", "Position": [1, 0] }
  ],
  "TalkData": [
    { "Character2dId": 1, "Body": "Start", "Duration": 1 },
    { "Character2dId": 2, "Body": "Next", "Duration": 1 }
  ]
}
```

- Give each actor a distinct positive `Character2dId`. `Position` is relative to the stage center, `Scale` is a multiplier and `Layer` sets draw priority. `TalkData` selects the speaker. Without `Snippets`, lines play in order.
- For movement or exits, index `LayoutData` with `Snippets` action 2 or 4 and a zero-based `ReferenceIndex`. `Duration` animates placement in seconds; `Type: 3` or `Model: "-"` removes the actor at the end. With snippets, include action 1 for each dialogue line. `ProgressBehavior: 1` waits for the action to finish.
- Use `MotionFile` and `ExpressionFile` on the actor's motion entries for compatible local Cubism files. Use a hex color or relative PNG for the background. Put optional PCM16 WAVs beside the story, set `SpeechWav` on the line and opt in to speech. Only the speaking actor follows that audio.
- See the [field reference](../viewer/ProSekViewer/Assets/Scripts/Viewer/ScenarioSequence.cs#L9-L30) and [indexed cast example](../viewer/ProSekViewer/Assets/Scripts/Viewer/ScenarioSequence.cs#L557-L577). This is a local dialogue and staging subset, not an arbitrary script interpreter.

### Batch MV validation commands

The rebuilt player exposes explicit checks in batch mode. Run from the repository root with the local store available:

```powershell
$exe = (Resolve-Path '.\viewer\Build\Windows\ProSekViewer.exe').Path
& $exe -batchmode --check-native-setups '41,52,67,153,324,368,384,398,411,422,424,681,728,761' -logFile "$PWD\native-setups.log"
& $exe -batchmode --check-mv 0324 --mv-times '10,16,24,16' -logFile "$PWD\mv-0324.log"
& $exe -batchmode --check-mv 0001 --mv-times '10,16,24,16' --mv-audio "$PWD\cache\decoded_cache\audio\0001_01.wav" -logFile "$PWD\mv-0001-audio.log"
& $exe -batchmode --check-mv 0769 --mv-times '10,16,24,16' -logFile "$PWD\mv-0769.log"
& $exe -batchmode --check-mv 0771 --mv-times '10,16,24,16' -logFile "$PWD\mv-0771.log"
& $exe -batchmode --check-mv 100600 --mv-times '10,16,24,16' -logFile "$PWD\mv-100600.log"
python -B -m tools.mv_inventory 769 771 100600
```

Result semantics:

- `[ProSek MV] PASS` and exit code `0`: the selected local setup loaded, principal actors/stage bound, sampled frames were non-flat, repeat-seek state was deterministic, and any supplied local vocal stayed within the clock tolerance. This is not original-game parity.
- `[ProSek MV] BLOCKED` and exit code `2`: required official input is unavailable in the sanctioned local stores. Current examples: 0769's decoration/camera-decoration pair, 0771's setup, and 100600's separate child tracks. Do not substitute another stage, decoration or parent track.
- `[ProSek MV] FAIL` and exit code `1`: a reproducible viewer or data-integrity defect occurred. Inspect the log; do not relabel it as blocked without identifying the unavailable input.

The latest local run recorded **27/27** native setup selections, `ready=192`, `fallback=168`, `missingSetup=1`, `missingScenery=3`, `unchecked=0` and `optional=3`; 0324 and 0001 rendered passes, and 0001's supplied local vocal tracked the local playhead. 0771 is now visible by exact ID through the metadata-only supplement but remains **BLOCKED** without local `mv_data/0771`; 0769 remains **BLOCKED** without its required scene bundles; 100600 remains a timed 0060 cut-in rather than an independent performance because separate child camera and character timelines are absent. Numeric-only MuMuPlayer sampling was run, but the loading boundary and ambiguous landmark fit do **not** establish same-time visual/audio parity. File/index counts are coverage evidence, not parity evidence.

## Rebuild and verify

From the repository root with matching local declarations:

```powershell
python -B -m tools.codegen.viewer_contracts --check
python -B -m unittest tests.test_mv_inventory tests.test_viewer_setup tests.test_viewer_contracts tests.test_wardrobe tests.test_exporters tests.test_update_handling
python -B -m unittest tests.test_hardcode_lint tests.test_vendor_lint_policy
```

After a declaration update, review the core generator output before running the viewer generator without `--check`. Keep `ThirdParty.SpringBone` separate from `Assembly-CSharp`. To refresh the optional parts index after exporting master data and the manifest, run `python -B -m tools.export_wardrobe`.

In Unity 2022.3.62f3, use **Tools → ProSek → Check viewer features** in Edit Mode. For unattended checks, run `ProSek.Viewer.ViewerFeatureChecks.Run` and then `ProSek.EditorTools.ProSekTools.BuildWindows` in separate batch editor invocations. Use a graphics device, not `-nographics`. Look for `[ProSek check] All viewer feature checks passed` and `result: Succeeded` with `errors=0`.

For [PMX/PMD checks](reports/prosek-mv-validation.md#offline-importer-checks), keep the full Windows build folder together. `--check-mmd` adds temporary PMX/DDS, PMD/TGA and [rig fixtures](reports/prosek-mv-validation.md#rig-fidelity) to `--viewer-check`. Look for `[ProSek MMD] PASS triangle.pmx`, `[ProSek MMD] PASS triangle.pmd`, `[ProSek rig] PASS tiny morph`, `[ProSek rig] PASS emission`, `[ProSek rig] PASS sparse morphs` and `[ProSek runtime] PASS`. To check your own models, add `--check-rig "<local skinned GLB or VRM path>"` once per file to the same command. Each prints vertex, over-four-weight, morph, role, clip and emissive-map counts. To run without recording, omit `--check-recording` and its folder argument and stop after the player exit-code check.

For standalone verification, use an empty local folder, FFmpeg and FFprobe on PATH, and PowerShell from the repository root. The following creates a silent test pattern and writes only test outputs to the chosen folder. Run the windowed check separately from the batch check.

```powershell
$work = (Resolve-Path (Read-Host 'Existing scratch folder')).Path
$exe = (Resolve-Path '.\viewer\Build\Windows\ProSekViewer.exe').Path
ffmpeg -n -f lavfi -i testsrc2=duration=8:size=320x180:rate=30 -an -c:v libx264 -profile:v baseline -colorspace bt709 -color_primaries bt709 -color_trc bt709 -g 15 -pix_fmt yuv420p "$work\probe.mp4"
if ($LASTEXITCODE) { throw 'Could not generate probe' }
$args1 = '-batchmode --viewer-check "{0}\probe.mp4" --check-mmd --check-recording "{0}" -logFile "{0}\runtime.log"' -f $work
$p = Start-Process $exe -ArgumentList $args1 -Wait -PassThru
if ($p.ExitCode) { throw 'Player check failed; inspect the runtime log' }
$line = (Select-String -LiteralPath "$work\runtime.log" -SimpleMatch '[ProSek runtime] recording frames=').Line
if (-not $line) { throw 'No recording result' }
$recording = ($line -split 'path=', 2)[1]
python -B -m tests.check_viewer_recording "$recording"
if ($LASTEXITCODE) { throw 'Recorded frame check failed' }
$args2 = '-screen-fullscreen 0 -screen-width 1280 -screen-height 720 --check-viewer-ui --ui-frames "{0}" -logFile "{0}\ui.log"' -f $work
$p = Start-Process $exe -ArgumentList $args2 -Wait -PassThru
if ($p.ExitCode) { throw 'Windowed UI check failed' }
```

Look for `[ProSek runtime] PASS` and `[ProSek UI] PASS`. Add `--check-wardrobe` to the batch arguments only with a local catalog; it reports setup, timeline and wardrobe availability without opening model bundles. With the local supplement, look for `120 additions, 159 dependency links`, `setups=51, timelines=1182`, `ready=192, fallback=168`, `missingSetup=1`, `missingScenery=3` and `optional=3`. These are local file counts, not playback results. The optional recording test produces synthetic 160 × 90 color patches and silent PCM audio. The [independent decoder check](../tests/check_viewer_recording.py) verifies the files rather than trusting encoder exit status. The UI check requires a real window, not batch mode; `--ui-frames` saves ten views for inspection.

### Optional timeline checks

Use the [metadata check](../viewer/ProSekViewer/Assets/Scripts/Viewer/ViewerMetadataChecks.cs#L54-L111) only with trusted, already available UnityFS metadata files. Run the batch editor with `-executeMethod ProSek.Viewer.ViewerMetadataChecks.Run -viewer-metadata "<input.tsv>" -viewer-catalog "<catalog>"`. The catalog is optional; use the isolated export above to test its embedded setup records.

Supply one unique logical name, a literal tab and the absolute local file path per line, with no header. Accepted names are `live_pv/mv_data/NNNN`, `live_pv/timeline/NNNN/camera` and `live_pv/timeline/NNNN/character` (4–8 digits). The check reports counts for the rows supplied. A pass verifies sampled metadata and bindings, not rendered scenes or audio.

### Optional animated scene interchange check

Close the editor for this project. In PowerShell from the repository root, set `$unity` and `$blender` to the installed executable paths. Choose a new empty directory for the [sample exporter](../viewer/ProSekViewer/Assets/Scripts/Viewer/EnsembleChecks.cs#L32-L55); it refuses to overwrite either file.

```powershell
$sample = (Resolve-Path (Read-Host 'Empty local sample directory')).Path
$project = (Resolve-Path '.\viewer\ProSekViewer').Path
$verify = (Resolve-Path '.\tests\check_viewer_ensemble.py').Path
$exportArgs = '-batchmode -quit -projectPath "{0}" -buildTarget Win64 -executeMethod ProSek.Viewer.EnsembleChecks.ExportSamples -ensemble-check-dir "{1}" -logFile "{1}\export.log"' -f $project, $sample
$editor = Start-Process -FilePath $unity -ArgumentList $exportArgs -Wait -PassThru
if ($editor.ExitCode) { throw 'Sample export failed' }
& $blender --background --factory-startup --disable-autoexec --python-exit-code 1 --python $verify -- -ensemble-check-dir $sample
if ($LASTEXITCODE) { throw 'Blender interchange check failed' }
```

The [Blender check](../tests/check_viewer_ensemble.py) should print a pass for both GLB and FBX. To test reimport in the player, add `--check-ensemble "<sample directory>"` to the standalone `--viewer-check` arguments above. It expects the synthetic GLB from this exporter and checks two skins, morph targets, transforms, reverse seeking and looping.
