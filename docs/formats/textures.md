# Format Specification: Textures (`Texture2D` & Compressed Mobile GPU Formats)

## Overview
All character, stage, card illustration, jacket, UI, and Live2D atlas textures ship as Unity `Texture2D` objects (ClassID `28`) inside XOR-wrapped UnityFS v8 bundles built for Android (`BuildTarget.Android = 13`).

## Observed `TextureFormat` Distribution
Across the mirrored store (`29,657` bundles):
- **`50` (`ASTC_6x6` / `ASTC_RGBA_6x6`)**: Dominant format (~90%+ of character diffuses, face overlays, card illustrations `2520x1440`, Live2D `2048x2048` atlases, and stage lightmaps).
- **`48` (`ASTC_4x4` / `ASTC_RGB_4x4`)**: High-detail character specular/highlight masks (e.g. `tex_bdy_MIK_00_H` `1024x1024`).
- **`47` (`ETC2_RGBA8`) / `37` (`ETC2_RGB`) / `49..55` (`ASTC_5x5..12x12`)**: Secondary mobile-compressed textures on stage props and particles.
- **`4` (`RGBA32`) / `3` (`RGB24`)**: Uncompressed small LUTs and fallback textures (~6.5%).

## Header & Serialized Fields (Unity `2022.3.62f2`)
| Field | Type | Notes |
| :--- | :--- | :--- |
| `m_Name` | `string` | Logical texture name (`tex_bdy_MIK_00_C`, `card_normal`, `texture_00`). |
| `m_Width`, `m_Height` | `int32` | Pixel dimensions (e.g. `1024x1024`, `2048x2048`, `2520x1440`). |
| `m_TextureFormat` | `int32` | Unity `TextureFormat` enum (`48`, `50`, `47`, `4`, etc.). |
| `m_MipCount` | `int32` | Mipmap chain length (`1` on UI/cards/Live2D/character diffuse; `>1` on certain stage surfaces). |
| `m_TextureSettings` | `GLTextureSettings` | `m_FilterMode`, `m_Aniso`, `m_MipBias`, `m_WrapU`, `m_WrapV`. |
| `image data` / `m_StreamData` | `byte[]` / `.resS` | Raw compressed ASTC/ETC2 blocks, either inline or in bundle `.resS` stream resource within the same UnityFS archive. |

## Channel, Alpha, and Coordinate Quirks
1. **Desktop D3D11 Incompatibility**: Direct3D 11 on Windows cannot sample ASTC or ETC2 GPU formats natively. Decoding via `UnityPy` (`texture2ddecoder` ASTC/ETC2 block decompression -> `RGBA8888`) or transcoding bundles to `RGBA32` (`m_TextureFormat = 4`) + `m_TargetPlatform = 19` is required on desktop.
2. **Vertical Orientation**: Unity stores `Texture2D` texel rows bottom-to-top (`v = 0` at bottom), whereas PNG/glTF/PIL store rows top-to-bottom (`v = 0` at top). `UnityPy`'s `tex.image` automatically flips Y to top-left origin; Live2D Cubism UVs use bottom-left origin `(u, v)` and therefore sample `(u, v)` directly in Unity or `(u, 1 - v)` in top-left image space.
3. **Channel Conventions on Character Textures**:
   - `*_C`: Base color / albedo (`sRGB`, alpha used on cutouts like lashes/brows/eyes).
   - `*_S`: Shadow / ramp tint map.
   - `*_H`: Specular / rim / mask channel pack (`ASTC_4x4` linear).
4. **Opaque-Alpha Additive Sprites**: Stage flare/beam sprites (`light1`, `spotlight1`, `flarelight1`) store glow intensity in RGB with `A = 255`; alpha must be reconstructed from luminance when compositing with alpha-aware shaders.

## Verification
- Verified by decoding real ASTC textures across character (`tex_bdy_MIK_00_C`, `1024x1024`, fmt `50`), card (`card_normal`, `2520x1440`, fmt `50`), and Live2D (`texture_00`, `2048x2048`, fmt `50`) bundles into RGBA images and verifying non-zero dimensions, alpha channels, and pixel fidelity.
