# Format Specification: Live2D Cubism Models & CRI USM 2D MV Video

## 1. Live2D Models (`live2d/model/{assetName}`)

### Bundle Layout
Each `live2d/model/*` bundle (421 costumes in `costume2ds`, e.g. `live2d/model/21miku_normal`) packages:
- **`<name>.moc3` (`TextAsset`)**: Binary Cubism 3/4 model (`1,055,488` bytes on `21miku_normal_3.0_f_t06.moc3`).
  - Offset `0x00..0x03`: ASCII magic `"MOC3"` (`4D 4F 43 33`).
  - Offset `0x04`: `uint8` version (`2` = Cubism 3.3.00–3.3.03; supported by Cubism Core / `PurismCore` v6 ABI).
  - Offset `0x05`: `uint8` endianness flag (`0` = little-endian).
- **`<name>.model3` (`TextAsset`)**: UTF-8 JSON (`Version: 3`) listing `FileReferences` (`Moc`, `Textures`, `Physics`) and `Groups` (`EyeBlink` -> `ParamEyeLOpen`/`ParamEyeROpen`, `LipSync` -> `ParamMouthOpenY`).
- **`<name>.physics3` (`TextAsset`)**: UTF-8 JSON spring/pendulum rig (`Version: 3`, e.g. `40,812` bytes).
- **`texture_00` (`Texture2D`)**: `2048x2048` `ASTC_6x6` (`fmt = 50`) premultiplied/straight alpha atlas.
- **Embedded `AnimationClip`s & `BuildModelData` (`MonoBehaviour`)**: Motion curves driving `CubismParameter` components.

### Runtime & ABI Quirks (`PurismCore` v6)
1. **64-Byte Alignment**: `csmReviveMocInPlace` requires 64-byte aligned buffer for `.moc3` and 16-byte aligned buffer for model instance (`csmInitializeModelInPlace`).
2. **v6 Symbol Rename**: Render order query is `csmGetRenderOrders` (not v5 `csmGetDrawableRenderOrders`), paired with `csmGetDrawableBlendModes`.
3. **1-Byte Flag Arrays**: `csmGetDrawableConstantFlags` and `csmGetDrawableDynamicFlags` return `const csmFlags*` (`uint8_t*`, 1 byte per drawable). Reading into `int32[]` corrupts drawable visibility by 4x stride.

---

## 2. 2D MV Video (`CRI USM` in `live/2dmode/{sekai_mv,original_mv}/{musicId:04d}`)

### Container & Chunk Layout
Each 2D MV bundle holds a `TextAsset` `<musicId>.usm` using CRIWARE Sofdec2 (`CRID` / `USM`):
| Offset | Size | Endianness | Description |
| :--- | :--- | :--- | :--- |
| `0x00` | `4` | ASCII | Chunk FourCC: `"CRID"` (file header), `"@SFV"` (video stream), `"@SFA"` (audio stream). |
| `0x04` | `4` | Big-endian `uint32` | Chunk payload size `S` following offset `0x08`. |
| `0x08` | `2` | Big-endian `uint16` | Unknown / reserved (`0`). |
| `0x0A` | `2` | Big-endian `uint16` | Data offset from `0x08` (`24` bytes = `0x18` CRI frame header). |
| `0x0C` | `2` | Big-endian `uint16` | Padding size at tail of chunk. |
| `0x0E` | `1` | `uint8` | Channel number. |
| `0x11` | `1` | `uint8` | Payload type (`0` = stream data frame, `1` = header metadata, `2` = section end, `3` = seek metadata). |

### Elementary Stream Extraction
- Within `@SFV` chunks of payload type `0`, bytes `[24 : S - padding]` (or checking `payload[24:27] == 00 00 01` with MPEG start code in `{0x00..0x03, 0xB2, 0xB3, 0xB5, 0xB8}`) form a standard **MPEG-1/2 video elementary stream** (`30 fps`), which `ffmpeg -f mpegvideo` remuxes/transcodes cleanly to H.264 MP4.

## Verification
- **Live2D**: Verified on `live2d/model/21miku_normal` (`212` drawables, `134` parameters, `24` masked drawables) on both Windows x86_64 and Android x86_64/arm64-v8a.
- **USM**: Verified by demuxing `live/2dmode/{original_mv,sekai_mv}/*` bundles and playing the resulting MP4s in `PjskVideoPlayer`.
