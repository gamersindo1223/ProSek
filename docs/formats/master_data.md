# Format Specification: Master Data Archive & Snippets

## Overview
Game database tables (songs, vocals, characters, 3D/2D costumes, cards, stages, events) are distributed as AES-128-CBC encrypted MessagePack blobs managed by `Sekai.MasterDataManager` (`TypeDefIndex: 5371`, L185523).

## On-Disk Files
- **Main Archive**: `<master_cache>/YUHXZyDBFcwbeeFD` (`MasterDataManager.temp = "YUHXZyDBFcwbeeFD"`, ~146 MB encrypted, 396 tables).
- **Version Blob**: `<master_cache>/version` (`MasterDataManager.VERSION_DATA_NAME = "version"`), decrypts to MessagePack `{"DataVersion": "7.1.0.92"}`.
- **Incremental Snippets**: `<master_cache>/snippets/<base64(tableName)>` (`MasterDataManager.snippetPath = "snippets"`), per-table encrypted MessagePack patches.

## Encryption & Padding
Reversed from `Sekai.MasterDataManager` (RVA `0x62A3328`) and `CP.FastAESCrypt` (`TypeDefIndex: 21439`, ctor RVA `0x5DCE31C`, `DecryptBytes` RVA `0x5DCEBF8`):
- **Cipher**: AES-128-CBC (`CipherMode.CBC = 1`, `keySize = 128`).
- **Padding**: PKCS#7 (`PaddingMode.PKCS7 = 2`, 1..16 trailing bytes of value `pad`).
- **Key & IV Source**: `MasterDataManager.loaddummy` (static offset `0x0`, 16 bytes) and `MasterDataManager.utildata` (static offset `0x8`, 16 bytes), initialized at runtime and supplied to tooling via gitignored `.env` (`PROSEK_MASTER_KEY_HEX`, `PROSEK_MASTER_IV_HEX`).
- **Validation**: Ciphertext byte length MUST be a positive multiple of 16, PKCS#7 padding bytes `plain[-pad:]` MUST all equal `pad` (`1 <= pad <= 16`), and the unpadded payload MUST begin with a valid MessagePack map marker (`0x80..0x8F`, `0xDE`, or `0xDF`).

## Plaintext Serialization & Quirks
1. **Top-Level Structure**: MessagePack map `{ tableName: tablePayload, ... }` across 396 tables (`musicAlls`, `musicVocals`, `gameCharacters`, `cards`, `liveStages`, `costume2ds`, `character2ds`, `costume3ds`, `costume3dModels`, etc.).
2. **Heterogeneous Table Shapes**:
   - Most tables serialize as arrays/tuples of row maps or ID-keyed maps (`{"1": {...}, "2": {...}}`).
   - Composite-key tables use MessagePack **arrays as map keys**; decoders in Python MUST pass `strict_map_key=False, use_list=False` so array keys decode as hashable tuples before normalizing to JSON lists.
   - `costume2ds` serializes as paged nested lists (`[ [row, ...], [row, ...] ]`), requiring page flattening when indexing Live2D costumes.

## Verification
- Verified against `Sekai.MasterDataManager` (L185523) and `CP.FastAESCrypt` (L738782) in `dump_kit/dump.cs`.
- Verified by decrypting `cache/master/YUHXZyDBFcwbeeFD` and dumping all 396 tables into `catalog/master/*.json` (744 songs, 26 core characters, 1,478 cards, 421 Live2D costume entries).
