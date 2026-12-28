# UmaViewer preview to ProSekViewer

Use only local models and outfits you have permission to export. Skip protected resources. This optional editor tool consumes an already visible, assembled character, not a game installation, archive, or download. No game assets ship here.

## Export one outfit

1. Use a disposable working copy of the UmaViewer feature checkout with Unity **2022.3.62f3**, Windows x86_64 active. Copy `ProSekUmaExport.cs` and [ProSekUma.shader](../../viewer/ProSekViewer/Assets/Resources/ProSekUma.shader) into that copy's `Assets/Scripts/`. **Not `Assets/Editor`**: the editor-only C# must compile inside `umamusume.asmdef` to call the internal pose-safe export methods. The shader is shared with the direct ProSekViewer importer. No player build needed.
2. In UmaViewer Play Mode, run **Tools / ProSek / 0 Prepare native character picker** after initialization, then use UmaViewer’s own character and outfit lists to load the full-size character and desired outfit in ordinary model preview. Wait for assembly. Do not play a motion, edit the pose, use mini mode or run a live.
3. Run **Tools / ProSek / 1 Capture current Uma (Play Mode)**. Save as `<model> - <outfit>.prefab` in a new private folder under `Assets`, outside `Resources` and `Editor`. Adjust the suggested name as needed. The neighboring `UmaParts_<id>` folder contains the referenced meshes, textures and materials. Keep it with the prefab. Repeat per outfit using distinct names.
4. Stop Play Mode. Select a captured prefab in the Project panel. Run **Tools / ProSek / 2 Build selected prefab (Edit Mode)**. Select the **data root** used by ProSekViewer, not its `Uma` child. The result is `<data root>/Uma/<model> - <outfit>.bundle`. Existing outputs are not overwritten. Keep exports and scratch assets private, outside version control. Once verified, the standalone bundle needs neither the scratch project nor UmaViewer.

## Check

Capture rejects unavailable geometry, missing diffuse maps, broken skinning or empty vowel samples. Build reopens the Win64 bundle before publishing, requires exactly one GameObject asset, checks the rig, skin weights, UVs, materials, shader support, five vowel frames, no scripts and no external bundle dependencies. Look for `Uma bundle verified:` in the Console. If a required resource isn't available, skip that model. Don't change game files or access settings.

For visual acceptance, load two outfits in ProSekViewer. Check face, eyes, hair, tail, skin tone and outfit colors; play a dance, check each hand attachment and verify `M_Face` returns to neutral between vowels. Readback isn't a rendering test.

## Loader contract and limits

- One plain prefab, no Animator or custom scripts. Retarget transforms relative to the captured rest pose. Keep the authored scale on `Position`. `Hip` and `Waist` are siblings. Find descendants by name: `Waist`, `Spine`, `Chest`, `Neck`, `Head`; `Shoulder_L`, `Arm_L`, `Elbow_L`, `Wrist_L`; `Thigh_L`, `Knee_L`, `Ankle_L`, `Toe_L`; mirror with `_R`. Prefer `Hand_Attach_L/R`, fall back to `Wrist_L/R`. Live-only mic helpers may not exist; none are fabricated.
- `M_Face` has uppercase blend shapes `A`, `I`, `U`, `E`, `O`, **0â€“100**. Zero all five for neutral. Each is a neutral-relative bake of UmaViewer's `TalkA_<vowel>_L` (IDs 24, 26, 28, 30, 32). The rest pose is rebound with the source bone weights; no per-frame facial driver is needed.
- Keep the bundled **`ProSek/Uma`** shader. This is a built-in pipeline approximation using diffuse, shadow, eye highlight, costume-area textures and tints; not the source live render passes. Eye effects, transparency order, shading, animated materials, facial expressions beyond vowels, billboards, tears, cheek overlays, spring/cloth motion and physics aren't reproduced. The bridge targets readable, normally skinned preview models only.

The bridge reads `UmaViewerBuilder.Instance.CurrentUMAContainer` after UmaViewer finishes `LoadUma`. Capture multiple outfits individually, then select their prefabs together for one batch build. Each outfit retains its assembled tail and authored `cySpringDataContainers` joint selection. ProSek simulates those joints, not the original collision or wind solver.
