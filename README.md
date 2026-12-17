# ProSek

Desktop asset viewer, reverse-engineering pipeline, and 3D model exporter (glTF 2.0 `.glb` / Binary FBX `7400`) for **Project Sekai: Colorful Stage! feat. Hatsune Miku** (`com.sega.pjsekai`, currently pinned to client `7.1.0` / data `7.1.0.92` in [games/pjsekai.yaml](games/pjsekai.yaml)).

> **No game assets, APKs, IL2CPP dumps, or decryption keys are included in this repository.** All downloaded assets and local secrets are gitignored and must be obtained from your own installation of the official Android client.

---

## Prerequisites

- **Python 3.12+** with required packages:
  ```bash
  pip install UnityPy msgpack cryptography PyYAML numpy Pillow
  ```
- **Android Platform-Tools (`adb`)** on your `PATH` (or configured via `PROSEK_ADB` / `--adb`).
- **Audio & 2D MV decoding / MP4 recording** *(optional)*:
  - `vgmstream-cli` on `PATH`, at `tools/bin/vgmstream/vgmstream-cli.exe`, or set via `PROSEK_VGMSTREAM`.
  - `ffmpeg` on `PATH` or set via `PROSEK_FFMPEG`.
- **Unity `2022.3.62f3`** *(only needed to rebuild the standalone viewer)*.
- **Il2CppDumper** *(only needed if regenerating `dump.cs` via the RE pipeline)*: on `tools/Il2CppDumper/Il2CppDumper.exe` or `PROSEK_IL2CPPDUMPER`.

---

## How to Download & Prepare Assets

ProSek does **not** download files directly from game CDNs. Instead, you let the official Android client download its assets on an Android device or emulator, then mirror them into `cache/` with the included scripts.

### 1. Download assets inside the official Android app

1. Install and launch `com.sega.pjsekai` on an Android device or emulator with **USB debugging (ADB)** enabled.
2. Complete the initial in-game data download. To grab as many base assets as possible at once, also run the in-game **batch/all-data download** from the game's menu/settings.
3. **Important — per-song 3DMV assets:** Project Sekai downloads `AssetBundleInfo` and shared base bundles up front, while per-song `mv_data` and extra unique 3DMV stage, timeline, and audio bundles are downloaded on demand when you unlock and open/play a song (for example, in **MV Viewer / `MV視聴`**). Unlock and preview any specific 3DMVs you want before syncing.

The Android client stores files at:
- **Bundles & manifest:** `/sdcard/Android/data/com.sega.pjsekai/files/data/`
  - Manifest: `AssetBundleInfo` (at the root of `files/data/`)
  - Bundles: `<md5(dirname)[:4]>/<md5(bundleName)>`
- **Encrypted master data:** `/sdcard/Android/data/com.sega.pjsekai/files/p6FeKw3CVfhD2S5E/` (`YUHXZyDBFcwbeeFD`, `version`, and `snippets/`)

> **Android 11+ scoped storage note:** On some non-rooted stock phones, `adb` cannot read `/sdcard/Android/data/...` directly. Use an Android emulator or copy the two folders manually with a file manager into `cache/data/` and `cache/master/`, preserving the exact `<4-hex>/<32-hex>` subfolder layout.

### 2. Configure `.env`

Copy `.env.example` to `.env` (which is gitignored):

```bash
# macOS / Linux / Git Bash
cp .env.example .env

# Windows PowerShell
Copy-Item .env.example .env
```

Edit `.env` and fill in:
- `PROSEK_MASTER_KEY_HEX` — 16-byte (32 hex chars) AES-128-CBC key for master data (extracted from your client dump; see [docs/formats/master_data.md](docs/formats/master_data.md)).
- `PROSEK_MASTER_IV_HEX` — 16-byte (32 hex chars) AES-128-CBC IV for master data.
- `PROSEK_ADB_SERIAL` *(optional)* — device serial from `adb devices` (needed if multiple devices/emulators are connected).
- `PROSEK_ADB` *(optional)* — full path to `adb` if it is not on `PATH` (used by `tools/sync_store.py`).
- `PROSEK_FFMPEG`, `PROSEK_VGMSTREAM`, `PROSEK_UNITY_EXE`, `PROSEK_STORE`, `PROSEK_DESKTOP_STORE` *(all optional overrides; defaults come from [games/pjsekai.yaml](games/pjsekai.yaml))*.

### 3. Pull bundles and master data from your device

Verify ADB sees your device and preview how many files will be pulled:

```bash
adb devices
python tools/sync_store.py --dry-run
```

Mirror all missing/updated bundles (including `AssetBundleInfo`) into `cache/data/` **and** pull the master-data archive into `cache/master/`:

```bash
python tools/sync_store.py --master --workers 8
```

Useful flags:
- `--serial <id>` — target a specific ADB device (overrides `PROSEK_ADB_SERIAL`).
- `--adb <path>` — explicit path to the `adb` binary.
- `--index` — also append bundle entries into `catalog/bundles.jsonl`.
- `--limit <N>` — pull at most `N` missing files.

`sync_store.py` is safe to re-run at any time; it skips files that already exist locally with a matching byte size. Expect roughly **~28 GB** for a full `cache/data/` mirror (plus **~8 GB** if you also pre-convert desktop bundles in Step 5).

#### Optional: pull only specific bundles

If you do not want to mirror the entire store, pull `AssetBundleInfo` first, then fetch individual bundles by logical name:

```bash
adb pull /sdcard/Android/data/com.sega.pjsekai/files/data/AssetBundleInfo cache/data/AssetBundleInfo
python tools/pjsk_fetch.py shader/common live_pv/model/stage/0001
# or from a newline-separated file:
python tools/pjsk_fetch.py --list bundles.txt
```

To search bundle names inside `AssetBundleInfo` without dumping the full JSON:

```bash
python tools/parse_assetbundleinfo.py --no-dump --grep live_pv/model/stage/
```

### 4. Parse manifest, decrypt master data, and build the viewer catalog

Run these once after syncing (and re-run whenever you pull new songs or a game update):

```bash
# 1. Decode AssetBundleInfo -> catalog/bundle_manifest.json
python tools/parse_assetbundleinfo.py

# 2. Decrypt master database -> catalog/master/*.json (requires .env key & IV)
python tools/pjsk_master.py dump cache/master/YUHXZyDBFcwbeeFD catalog/master

# 3. Export downloaded 3DMV metadata -> catalog/mv_data/*.json
python tools/export_mv_data.py

# 4. Generate viewer song/stage/character catalog & manifest index
python tools/export_viewer_data.py
```

Step 4 writes `songs.json` and `manifest_index.json` to `viewer/ProSekViewer/Assets/StreamingAssets/prosek/` (and mirrors them into `cache/desktop/data/prosek/` if that directory exists).

### 5. Convert bundles for Windows desktop *(optional — also runs on demand)*

Android AssetBundles are stamped with `m_TargetPlatform = 13` and use ASTC/ETC2 compressed textures. On Windows, `ProSekViewer.exe` prefers converted bundles in `cache/desktop/data/` and will automatically transcode missing bundles from `cache/data/` on demand the first time you open them.

To pre-convert bundles up front for faster browsing:

```bash
# Single 3DMV song (e.g. song 1 = Tell Your World)
python tools/make_desktop_bundles.py --song 1

# All cached shaders, 3D models, stages, characters, timelines, mv_data, and areas
python tools/make_desktop_bundles.py --core-3d --workers 4

# Everything above plus Live2D, cards, jackets, and scenario backgrounds
python tools/make_desktop_bundles.py --all-visual --workers 4
```

If `cache/desktop/data/` did not exist when you ran Step 4, re-run `python tools/export_viewer_data.py` once afterward so `songs.json` and `manifest_index.json` are mirrored into `cache/desktop/data/prosek/`.

### 6. Decode song audio *(optional — also runs on demand)*

`ProSekViewer.exe` decodes CRI ACB/HCA tracks on demand when `vgmstream-cli` is available. To batch-decode songs to `.ogg` in `cache/data/audio/` (requires `vgmstream-cli` and `ffmpeg`):

```bash
python tools/decode_audio.py --id 1        # single song
python tools/decode_audio.py --playable    # all songs with 3DMV camera timelines
python tools/decode_audio.py --all         # all songs
```

### Updating after downloading more songs in-game

After unlocking/playing additional songs inside the Android app, refresh your local mirror and catalog:

```bash
python tools/sync_store.py --master --workers 8
python tools/pjsk_master.py dump cache/master/YUHXZyDBFcwbeeFD catalog/master
python tools/export_mv_data.py
python tools/export_viewer_data.py
# Optional: pre-convert newly pulled 3D bundles
python tools/make_desktop_bundles.py --core-3d --workers 4
```

### Optional: pulling split APKs for the RE pipeline

Pre-generated schema/config code is already committed under `generated/` and `viewer/ProSekViewer/Assets/Scripts/Generated/`, so **you do not need the APKs just to view or export assets**.

If you want to run the full reproducible RE pipeline (`fetch -> dump -> decrypt -> codegen`):

1. Find and pull the split APKs into `apk/`:
   ```bash
   adb shell pm path com.sega.pjsekai
   # Pull each reported path into apk/ so you have:
   #   apk/base.apk
   #   apk/split_config.arm64_v8a.apk
   #   apk/split_UnityDataAssetPack.apk
   ```
2. Place `dump_kit/global-metadata-decrypted.dat` (or an existing `dump_kit/dump.cs`).
3. Run:
   ```bash
   python tools/re/run.py --game pjsekai
   ```

Expected hashes and versions are pinned in [games/pjsekai.yaml](games/pjsekai.yaml).

---

## Expected Local Directory Layout (gitignored)

```text
apk/
  base.apk
  split_config.arm64_v8a.apk
  split_UnityDataAssetPack.apk
dump_kit/
  libil2cpp.so
  global-metadata-decrypted.dat
  dump.cs
cache/
  data/
    AssetBundleInfo
    <4-hex>/<32-hex>          # raw Android bundles
    audio/*.ogg               # optional pre-decoded audio
  desktop/
    data/                     # optional Windows-converted bundles
      prosek/songs.json
      prosek/manifest_index.json
  master/
    YUHXZyDBFcwbeeFD          # encrypted master DB
    version                   # encrypted DataVersion blob
catalog/
  bundle_manifest.json
  master/*.json
  mv_data/*.json
decoded/
  exports/                    # exported .glb / .fbx models
```

---

## Quick Usage

### Build & run the Windows viewer

Open `viewer/ProSekViewer` in Unity `2022.3.62f3`, or build headless:

```bash
Unity -batchmode -quit -projectPath viewer/ProSekViewer -executeMethod ProSek.EditorTools.ProSekTools.BuildWindows
```

The player is built to `viewer/Build/Windows/ProSekViewer.exe`. It automatically picks up `cache/desktop/data/` (falling back to `cache/data/`), or you can override the store path with `PROSEK_STORE`.

### Export 3D models (`.glb` / `.fbx`)

- **CLI:**
  ```bash
  python tools/export_asset.py --character 21 --format both --out decoded/exports/miku
  ```
- **Runtime viewer (includes 59 facial blendshapes, `UV1`, embedded lightmaps, and animation):**
  Use the **Export Models** panel in `ProSekViewer.exe`, or run headless:
  ```bash
  viewer/Build/Windows/ProSekViewer.exe --export-models 1 --export-time 0 --export-dir decoded/exports
  ```
  Pass `--export-shadow-off` for unlit/shadow-off materials for external imports.

### Inspect exported FBX / GLB files

```bash
python tools/fbx_viewer/serve.py --open
```

*(Requires Three.js ESM files placed under the gitignored `tools/fbx_viewer/vendor/three/` directory.)*

### Run tests

```bash
python -m unittest discover -s tests -t . -v
```

---

## Documentation

- [PLAN.md](PLAN.md) — architecture rules and workflow
- [STATUS.md](STATUS.md) — feature status summary
- [PROGRESS.md](PROGRESS.md) — engineering log
- [docs/decisions.md](docs/decisions.md) — design decisions
- [docs/formats/](docs/formats/) — reverse-engineered format specs (bundles, manifest, master data, models, textures, animations, audio, Live2D/USM)
