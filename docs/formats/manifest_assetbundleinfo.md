# Format Specification: `AssetBundleInfo` Manifest

## Overview
`AssetBundleInfo` is the client's authoritative catalog of every bundle in the game release (both downloaded and not-yet-downloaded), stored at `<store_root>/AssetBundleInfo`.

## Header, Compression, and Encryption
- **Encryption**: None on disk in the local cache (`cache/data/AssetBundleInfo` is raw MessagePack, 11,168,660 bytes, SHA-256 `306df7dda1596ece1a0340a26391ad67fac2a046bb12d72436e27921f4a39233`).
- **Compression**: Uncompressed MessagePack map (`0xDE`/`0xDF` or fixmap `0x82` header).
- **Serialization**: MessagePack string-keyed object (`[MessagePackObject(false)]`).

## Schema (from `dump_kit/dump.cs`)

### `Sekai.AssetBundleInfo` (`TypeDefIndex: 2935`, L106445)
| MsgPack Key | C# Type | Field Offset | Description |
| :--- | :--- | :--- | :--- |
| `"version"` | `string` | `0x10` | Asset catalog version string (e.g. `"7.1.0.92"` or build revision). |
| `"bundles"` | `Dictionary<string, AssetBundleElement>` | `0x18` | Map from logical `bundleName` to its metadata record (39,111 entries in v7.1.0). |

### `Sekai.AssetBundleElement` (`TypeDefIndex: 2936`, L106461)
| MsgPack Key | C# Type | Field Offset | Description |
| :--- | :--- | :--- | :--- |
| `"bundleName"` | `string` | `0x10` | Logical bundle path, e.g. `"live_pv/model/stage/0001"`. |
| `"cacheFileName"` | `string` | `0x18` | 32-char lowercase MD5 hex of `bundleName`. |
| `"cacheDirectoryName"` | `string` | `0x20` | First 4 hex chars of `md5(dirname)`. |
| `"hash"` | `string` | `0x28` | Content hash used for CDN URL construction and cache invalidation (`"local"` for built-in bundles per `ASSET_HASH_LOCAL_ASSETBUNDLE`). |
| `"category"` | `string` | `0x30` | Resource lifecycle category (e.g. `"StartApp"`, `"LivePv"`, `"Music"`, `"Scenario"`). |
| `"crc"` | `uint` | `0x38` | Unity AssetBundle CRC32 checksum. |
| `"fileSize"` | `long` | `0x40` | Expected on-disk byte size (includes 4-byte container header). |
| `"dependencies"` | `string[]` | `0x48` | Logical bundle names that must be loaded before this bundle (e.g. `"shader/live"`, `"shader/sandbox"`). |
| `"paths"` | `string[]` | `0x50` | Asset paths packaged inside the bundle (`Assets/Sekai/...`). |
| `"isBuiltin"` | `bool` | `0x58` | True if shipped inside the base APK rather than downloaded. |
| `"isRelocate"` | `bool` | `0x59` | Relocation flag for streaming/CDN routing. |

## Delivery & Update Quirks
1. **Authoritative Dependency Graph**: `dependencies` lists exact cross-bundle dependencies (most notably `shader/*` bundles required before loading `live_pv/model/*`).
2. **Asset-Level Discovery Without Opening Bundles**: `paths` enumerates the Unity asset paths inside each bundle, enabling lazy type/category filtering across all 39,111 bundles before touching any bundle file.
3. **Update Signal**: Comparing `version`, bundle count, `hash`, `fileSize`, and `dependencies` across two `AssetBundleInfo` snapshots pinpoints every added, removed, or modified asset bundle.

## Verification
- Verified against `Sekai.AssetBundleInfo` and `Sekai.AssetBundleElement` in `dump_kit/dump.cs` (L106445–106490) and parsed end-to-end from `cache/data/AssetBundleInfo` (39,111 bundle records).
