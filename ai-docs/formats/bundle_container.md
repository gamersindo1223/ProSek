# Format Specification: AssetBundle Container & Store Layout

## Overview
Every downloadable asset bundle in Project Sekai (`com.sega.pjsekai` v7.1.0) is stored on disk inside a lightweight 4-byte container header wrapping a UnityFS v8 archive whose first 128 bytes are selectively bit-inverted.

## On-Disk Store Addressing
- **Store Root (Android client)**: `/sdcard/Android/data/com.sega.pjsekai/files/data/`
- **Path Formula**:
  ```
  <store_root>/<md5(dirname)[:4]>/<md5(bundleName)>
  ```
  where:
  - `bundleName` is the logical lower-case path (e.g. `live_pv/model/characterv2/body/21/0001/ladies_s`), UTF-8 encoded.
  - `dirname` is `bundleName.rsplit("/", 1)[0]` if `"/"` is present, otherwise `""`.
  - Both MD5 digests are 32-character lowercase hexadecimal (`CP.MD5`, `TypeDefIndex: 21440`, RVA `0x5DCEDE0`).
- **Verification**: Checked against all 29,657 downloaded files in `cache/data` and all 39,111 entries in `AssetBundleInfo` (`cacheDirectoryName` / `cacheFileName`) — 100% match.

## Container Binary Layout

| File Offset | Length | Endianness | Field | Description |
| :--- | :--- | :--- | :--- | :--- |
| `0x00` | `4` | Little-endian `int32` | `crypt_flags` | `AssetBundleManager.CRYPT_HEADER_SIZE = 4`. Observed `0x00000010` (`CRYPT_INVERSE_BIT_ON = 16`) when XOR-obfuscated, or `0x00000020` (`CRYPT_INVERSE_BIT_OFF = 32`) when plain. |
| `0x04` | `128` (`min(128, payload_len)`) | Byte stream | `protected_header` | First `CRYPT_BUFFER_SIZE = 128` bytes of the UnityFS stream. When `crypt_flags == 16`, bytes `0..4` of each 8-byte aligned group are XORed with `0xFF`. |
| `0x84` | `N - 132` | Byte stream | `unityfs_tail` | Unmodified remainder of the UnityFS archive (aligned block info + LZ4-compressed asset blocks). |

## Encryption / Obfuscation Algorithm
Derived from `Sekai.AssetBundleStream` (`TypeDefIndex: 4482`, ctor RVA `0x622952C`, `Read` RVA `0x62296F8`) and `CP.SystemUtility.InvertedBytesAB` (RVA `0x5DC6EE0`):
- If `(crypt_flags & 0x10) != 0` (`_isInverted == true` at field offset `0x30`), for virtual payload offset `i` in `0 .. min(128, payload_len) - 1`:
  ```python
  if (i % 8) < 5:
      payload[i] ^= 0xFF
  ```
- Raw on-disk first 16 bytes of every v7.1.0 obfuscated bundle:
  `10 00 00 00 aa 91 96 8b 86 46 53 00 ff ff ff f7`
  After stripping the 4-byte prefix and inverting bytes `0..4` and `8..12`:
  `55 6e 69 74 79 46 53 00 00 00 00 08` -> `"UnityFS\0"` + big-endian format version `8`.
- Plain UnityFS files (starting directly with `UnityFS\0`) or `CRYPT_INVERSE_BIT_OFF` (`0x20000000`) require no XOR pass.

## Inner UnityFS Compression & Versioning Quirks
1. **Format Version**: Big-endian `uint32 = 8` (16-byte aligned block info offset after header strings).
2. **Stripped Engine Version Strings**: Every bundle sets `unity_version = "5.x.x"` and `unity_revision = "0.0.0"` in the UnityFS header and serialized files. External parsers (`UnityPy`) MUST configure fallback engine version `2022.3.62f2` (verified from `globalgamemanagers` inside `split_UnityDataAssetPack.apk`), or type-tree-stripped objects fail to deserialize.
3. **Compression**: Block directory and asset data blocks use LZ4HC (`flags & 0x3F == 3`, `ArchiveFlags.CompressionTypeMask`).
4. **Target Platform Stamp**: Serialized files carry `m_TargetPlatform = 13` (`BuildTarget.Android`). Desktop Unity standalone players (`BuildTarget.StandaloneWindows64 = 19`) reject platform-13 bundles unless rewritten or loaded via platform-independent parsers.

## Verification
- Verified against `dump_kit/dump.cs` (`AssetBundleManager` L153822, `AssetBundleStream` L156109, `CP.SystemUtility.InvertedBytesAB` L738123) and `dump_kit/libil2cpp.so` (`eor x10, x10, #0xffffffffff` at RVA `0x5DC6EE0`).
- Verified by decrypting and parsing 29,657 stored bundles with 0 header/magic failures.
