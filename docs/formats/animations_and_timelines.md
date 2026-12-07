# Format Specification: Animations & Live PV Timelines

## Overview
Character dance motions, facial blendshape/bone animations, camera choreography, stage truss/LED animations, lighting cues, and particle spawn schedules ship as Unity `AnimationClip` (ClassID `74`), `TimelineAsset` (`MonoBehaviour`), and custom `PlayableAsset` objects inside `live_pv/timeline/{musicId:04d}/{kind}` and `live2d/model/*` bundles.

## Bundle Layout per Song (`live_pv/timeline/{musicId:04d}/*`)
- **`character`**: Contains `AnimationClip`s `motion_{id:04d}` (full-body dance, 60 fps, e.g. `125.017 s` on Song `0001`), `face_{id:04d}` (`126.600 s`), and `CharacterEye_{id:04d}_00`.
- **`camera`**: Contains `main_camera_{id:04d}` (`126.367 s`, 60 fps) plus post-process/DOF/LUT clips (`depth_of_field_*`, `post_effect_*`, `flare_*`, `camera_adjustment_*`, `lut_*`).
- **`stage`**: Moving stage geometry and LED/beam material property clips.
- **`light`**: Timeline + `AnimationClip`s animating `Sekai.SekaiAmbientLight` (`TypeDefIndex: 5051`), `Sekai.SekaiDirectionalLight` (`5054`), `Sekai.Core.SekaiCharacterAmbientLight` (`15104`), and `Sekai.Core.SekaiCharacterRimLight` (`15106`).
- **`effect`**: `TimelineAsset` with `LiveEffectTrack` (`TypeDefIndex: 56`) -> `LiveEffectClip` (`54`) -> `LiveEffectBehaviour` (`53`, fields `parentNodeName` at `0x10`, `prefab` at `0x18`, `clip` at `0x20`, `trackBinding` at `0x60`).
- **MV Metadata (`live_pv/mv_data/{musicId:04d}`)**: `MonoBehaviour` carrying `stageInfo.id`, `stageInfo.penlightInfo.id`, `characterInfos[]` (`id`, `body`, `face`, `headOptional`), and `cameraInfo.useSubCamera`.

## Compression, Binding, and Timing Quirks
1. **CRC32 Transform Path Hashing**:
   - Generic `AnimationClip` bindings store `path` as `uint32` CRC32 (`Animator.StringToHash`), not plaintext paths, inside `m_ClipBindingConstant.genericBindings`.
   - Example: Camera clip `main_camera_0001` binds to hash `3326594866` = `CRC32("mainCam")` (`attribute = 1` localPosition, `attribute = 4` localEulerAnglesRaw).
   - Character dance clips bind directly to the exact bone hierarchy of `characterv2/body/*` + merged `characterv2/face/*`.
2. **Packed MuscleClip Curves**:
   - Clips inside player bundles store keyframes in `m_MuscleClip` (`m_Clip.data`: streamed frames + dense curves + constant curves) with `m_ClipBindingConstant` mapping curve indices to `(pathHash, attribute, scriptPPtr, classID)`.
3. **`SampleAnimation` vs `PlayableGraph` Limitation**:
   - Unity's `AnimationClip.SampleAnimation` evaluates `Transform` curves only and silently drops `Material` property and `MonoBehaviour` field curves; `AnimationClipPlayable` + `AnimationPlayableOutput` on an `Animator` is required for stage illumination and ambient light curves (one Animator output per clip to avoid `AnimationLayerMixerPlayable` averaging disjoint properties).
4. **6.00 s Pre-Roll Offset**:
   - Live PV timelines start choreography at `t = 6.00 s` while song audio (`music/long/*`) starts at `t = 0.00 s`, requiring a `+6.0 s` audio clock offset during synchronized MV playback.

## Verification
- Verified via `UnityPy` inspection of `live_pv/timeline/0001/{camera,character,stage,light,effect}` and runtime playback/frame capture in `ProSekViewer` across `t = 0..105 s`.
