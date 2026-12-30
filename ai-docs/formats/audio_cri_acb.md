# Format Specification: Audio (`CRI ACB` / `HCA`)

## Overview
All song vocals (`music/long/{vocalAssetbundleName}`, `music/short/{vocalAssetbundleName}`), scenario BGM (`sound/scenario/bgm/*`), and voice lines (`sound/actionset/voice/*`) ship as CRIWARE Atom Cue Sheet (`ACB`) binaries stored inside a Unity `TextAsset` (`m_Script` raw byte stream).

## Container & Header Layout
1. **Outer Bundle**: XOR-wrapped UnityFS v8 bundle (e.g. `music/long/0001_01`), containing a single `TextAsset` named `0001_01.acb` (`1,946,496` bytes for Song `0001`).
2. **CRI `@UTF` Table Header (`ACB`)**:
   | Offset | Size | Type | Description |
   | :--- | :--- | :--- | :--- |
   | `0x00` | `4` | ASCII | Magic `"@UTF"` (`40 55 54 46`). |
   | `0x04` | `4` | Big-endian `uint32` | Table size (`total_bytes - 8`). |
   | `0x08` | `1` | `uint8` | Encoding type (`0` = Shift-JIS, `1` = UTF-8). |
   | `0x09` | `1` | `uint8` | Offset to rows (`+8`). |
   | `0x0A` | `2` | Big-endian `uint16` | Row data offset (`+8`). |
   | `0x0C` | `4` | Big-endian `uint32` | String table offset (`+8`). |
   | `0x10` | `4` | Big-endian `uint32` | Binary data offset (`+8`, points to embedded `Afs2` / `AWB` archive). |
   | `0x14` | `4` | Big-endian `uint32` | Table name string offset. |
   | `0x18` | `2` | Big-endian `uint16` | Column count. |
   | `0x1A` | `2` | Big-endian `uint16` | Row byte width. |
   | `0x1C` | `4` | Big-endian `uint32` | Row count. |
3. **Embedded `AFS2` (`AWB`) Sub-Archive**:
   - Located at the `@UTF` `AwbFile` binary blob field; begins with magic `"AFS2"` (`41 46 53 32`), holding one or more **CRI HCA** (`"HCA\0"` / `0xC8 0x43 0x41 0x00` high-bit masked header) perceptual audio streams (`44.1 kHz` / `48 kHz` stereo).

## Encryption & Decoding Quirks
- **`TextAsset` Byte Round-Trip**: `UnityPy` decodes `TextAsset.m_Script` as UTF-8 with `surrogateescape`; raw ACB bytes are recovered byte-for-byte via `m_Script.encode("utf-8", "surrogateescape")` (or `TextAsset.bytes` in Unity C#).
- **HCA Cipher Type**: Song ACBs in `music/long/*` use HCA `ciph = 0` (unencrypted HCA frames inside `@UTF`/`AFS2`), allowing clean decode via `vgmstream-cli` (to PCM WAV) and optional Ogg Vorbis transcoding for Unity `UnityWebRequestMultimedia` streaming.

## Verification
- Verified on `music/long/0001_01` (`0001_01.acb`, `1,946,496` bytes, magic `@UTF`), decoded to stereo PCM WAV with non-zero sample count and verified in synchronized MV playback.
