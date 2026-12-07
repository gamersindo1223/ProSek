# Client Update Assessment Report — `7.2.0-sim` (`PLAN.md` §7)

## Version & Promotion Status
- **Game**: `pjsekai`
- **Pinned Baseline Version**: `7.1.0` (data `7.1.0.92`)
- **Candidate Version**: `7.2.0-sim` (data `7.2.0.105`)
- **Baseline Dump SHA-256**: `ecbdf46da13cb3d02fd884b118ed4d062531abccd668470c2d540073f599ae4e`
- **Candidate Dump SHA-256**: `a3d5bdb755d80fcc537b8fc68a63224eb9584c2d6e79a9784cd3e68dde97b718`
- **Staging Directory**: `staging/7.2.0-sim`
- **Impact Severity**: **BREAKING**
- **Auto-Promoted to `games/pjsekai.yaml`**: **`False`** (manual review required)

## Impacted Formats & Parsers
- **Impacted Format Specs**: `docs/formats/animations_and_timelines.md`, `docs/formats/bundle_container.md`, `docs/formats/manifest_assetbundleinfo.md`
- **Impacted Parser Classes**: `BundleContainerCodec`, `LazyCatalog`, `LivePvPlayer`, `ManifestParser`, `PjskCrypto`, `PjskStore`, `UnityAssetParser`
- **Breaking Change Triggers**:
  - Renamed field(s) on `LiveEffectBehaviour`
  - Removed field(s) on `Sekai.AssetBundleElement`
  - Retyped field(s) on `Sekai.AssetBundleElement`
  - Changed/removed protocol constant on `Sekai.AssetBundleManager`
  - Breaking format signal `container.CRYPT_BUFFER_SIZE`: `128` -> `256`
  - Breaking format signal `container.sample_header_flags_hex`: `0x00000010` -> `0x10000002`
  - Breaking format signal `manifest.element_keys`: `['bundleName', 'cacheDirectoryName', 'cacheFileName', 'category', 'crc', 'dependencies', 'fileSize', 'hash', 'isBuiltin', 'isRelocate', 'paths']` -> `['bundleName', 'cacheDirectoryName', 'cacheFileName', 'category', 'crc', 'dependencies', 'fileSize', 'hash', 'isBuiltin', 'paths']`
  - Breaking format signal `manifest.top_keys`: `['bundles', 'version']` -> `['bundles', 'cdnSignature', 'version']`
  - Breaking format signal `unityfs.compression_mode`: `3` -> `None`
  - Breaking format signal `unityfs.engine_revision`: `0.0.0` -> `None`
  - Breaking format signal `unityfs.format_version`: `8` -> `None`
  - Breaking format signal `unityfs.magic`: `UnityFS` -> `\xaa\x91\x96\x8b\x86FS`
  - Breaking format signal `unityfs.player_version`: `5.x.x` -> `None`

## Schema Diff Summary

| Category | Count |
| :--- | ---: |
| Added target types | `0` |
| Removed target types | `0` |
| Added fields | `1` |
| Removed fields | `1` |
| Renamed fields (same offset & type) | `1` |
| Retyped fields | `1` |
| Shifted field offsets | `1` |
| Changed MessagePack `[Key]` indices | `0` |
| Enum value changes | `0` |
| Protocol constant changes | `1` |

### Detailed Type & Field Changes
#### `LiveEffectBehaviour`
- **Renamed field**: `parentNodeName` -> `attachBoneName` (`string` at `0x10`)
#### `Sekai.AssetBundleElement`
- **Removed field**: `bool isRelocate` (was `0x59`)
- **Retyped field**: `crc`: `uint` -> `ulong` (`0x38` -> `0x38`)
- **Offset shift**: `fileSize` (`long`): `0x40` -> `0x44`
#### `Sekai.AssetBundleInfo`
- **Added field**: `string cdnSignature` at `0x20`
#### `Sekai.AssetBundleManager`
- **Changed constant**: `CRYPT_BUFFER_SIZE`: `128` -> `256`

## Format Signal Comparison

| Signal | Baseline | Candidate | Breaking |
| :--- | :--- | :--- | :--- |
| `container.CRYPT_BUFFER_SIZE` | `128` | `256` | **YES** |
| `container.sample_header_flags_hex` | `0x00000010` | `0x10000002` | **YES** |
| `manifest.element_keys` | `['bundleName', 'cacheDirectoryName', 'cacheFileName', 'category', 'crc', 'dependencies', 'fileSize', 'hash', 'isBuiltin', 'isRelocate', 'paths']` | `['bundleName', 'cacheDirectoryName', 'cacheFileName', 'category', 'crc', 'dependencies', 'fileSize', 'hash', 'isBuiltin', 'paths']` | **YES** |
| `manifest.top_keys` | `['bundles', 'version']` | `['bundles', 'cdnSignature', 'version']` | **YES** |
| `unityfs.compression_mode` | `3` | `None` | **YES** |
| `unityfs.engine_revision` | `0.0.0` | `None` | **YES** |
| `unityfs.format_version` | `8` | `None` | **YES** |
| `unityfs.magic` | `UnityFS` | `\xaa\x91\x96\x8b\x86FS` | **YES** |
| `unityfs.player_version` | `5.x.x` | `None` | **YES** |

## Staging Test & Compatibility Results
- **Baseline Golden Parser Suite**: **PASS** (`6` tests)
- **Candidate Manifest (`AssetBundleInfo`) Parse**: **PASS** (version `7.2.0.105`, `1` bundle(s))
- **Candidate Bundle (`BundleContainerCodec`) Parse**: **FAIL** — `[BundleContainer.crypt_flags] staging/7.2.0-sim/sample_candidate.bundle@0x0 (expected=(16, 32), actual=268435458)`

## Promotion Checklist (Manual)
1. Review breaking schema and format signal diffs above.
2. Update `docs/formats/*.md` and config parameters in `games/pjsekai.yaml` if protocol flags changed.
3. Re-run `python tools/re/run.py --game pjsekai` to promote `/generated/` types.
4. Run `python -m unittest discover -s tests -t . -v` and confirm all tests pass before committing.
