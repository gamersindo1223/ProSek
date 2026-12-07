# Format Specification: 3D Models, Skeletons, and Materials

## Overview
3D characters, stages, penlights, and props ship as standard Unity `2022.3.62f2` serialized objects (`GameObject`, `Transform`, `Mesh`, `SkinnedMeshRenderer`, `MeshRenderer`, `Avatar`, `Material`) inside XOR-wrapped UnityFS v8 bundles.

## Bundle Locations (from `Sekai.AssetBundleNames` & `EditorAssetBundleNames`)
- **Character Body (v2)**: `live_pv/model/characterv2/body/{characterId}/{costumeId:04d}/{variant}` where `variant` is one of `ladies_s`, `ladies_m`, `men_s`, `men_m` (in the v7.1.0 manifest, costume `0001` is the universal live PV body per character).
- **Character Face / Hair (v2)**: `live_pv/model/characterv2/face/{characterId}/{faceId:04d}` plus shared `live_pv/model/characterv2/face/common`.
- **Optional Head Accessories**: `live_pv/model/characterv2/head_optional/{character3dId:04d}/{variant}`.
- **Live Stages**: `live_pv/model/stage/{stageId:04d}` (e.g. `0001`: 2,006 objects, 655 transforms).
- **Props**: `live_pv/model/penlight/{id:04d}`, `live_pv/model/stage_decoration/{id:04d}`, `live_pv/model/music_item/{id:04d}`.

## Split Body + Face Skeleton Quirks
1. **Separate Upper-Body Skeleton in Face Prefab**:
   - Body bundle (`ladies_s` for character 21 Miku) holds `387` Transforms, `3` `SkinnedMeshRenderer`s, `1` `Avatar`, and `Mesh("Body")` (`5,359` vertices).
   - Face bundle (`face/21/0001`) holds `139` Transforms, `6` `SkinnedMeshRenderer`s, `5` `Mesh`es (`Face` `1,765` / `1,737` verts, hair, lashes, brows, eye highlights), and its own duplicate upper-body hierarchy (`Head`, `Neck`, plus `EX_*` / `*hair*` physics/spring bones).
2. **0.80 m Bind-Space Offset**:
   - The face prefab's `Head` transform sits ~`0.80 m` below the body prefab's `Head` in world space when both roots sit at `(0,0,0)`.
   - **Mandatory Merge Sequence** (both for real-time rendering and glTF/FBX export):
     1. Instantiate body at origin and face parented to body with identity local transform.
     2. Translate `face.transform.position += bodyHead.position - faceHead.position` so duplicate bone names sit at identical world bind positions (`worst bind-pose delta == 0.00 m`).
     3. Reparent face-only child bones (`EX_*` and `*hair*` under `faceHead`) onto `bodyHead` with `worldPositionStays = false` (preserving local offset from `Head`).
     4. Rebind every face `SkinnedMeshRenderer.bones[i]` and `rootBone` by bone name onto the body's `Transform` dictionary so a single skeleton drives both body and face/hair.

## Material & Precompiled Shader Quirks
- Game materials reference precompiled Android-only shaders (`Sekai/Live/Character/Toon-v3`, `Sekai/Stage/*`, `Sandbox/*`) distributed in `shader/{common,rp_common,unlit,particles,live,extend_live,sandbox}` with shader source stripped.
- **Vertex Color Shading Masks**: Character meshes store outline/toon shading masks in vertex colors rather than albedo tint; multiplying vertex color into albedo turns skin/hair unnatural colors (`_VertexColor = 0` required for characters, `1` for baked stages).
- **Face Overlay Alpha**: `mtl_chr_ehl_*` (eye highlight) uses black-background additive sparkles; `eye`/`lash`/`brow`/`mouth` overlays require alpha cutout (`_Cutoff`) rather than opaque rendering.
- **Stage Glow Cards**: Stage beam meshes (`light1`, `flarelight1`, `spotlight1`) lack `"Add"` in material names but serialize `_ZWrite = 0`, `_SrcBlend = 1`, `_DstBlend = 1` or `10`, with RGB-only ASTC/ETC2 textures whose alpha channel is `255`. Viewers/exporters must classify additive blend from serialized `_SrcBlend`/`_DstBlend`/`_ZWrite` and derive alpha from RGB luminance before multiplying authored `_Intensity`.

## Verification
- Verified on `live_pv/model/characterv2/body/21/0001/ladies_s`, `live_pv/model/characterv2/face/21/0001`, and `live_pv/model/stage/0001` via `UnityPy` object inspection and headless D3D11/Android renders (`LogSkinDiagnostics` worst delta `0.00 m`).
