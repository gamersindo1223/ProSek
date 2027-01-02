# ProSek

[Windows x64 releases](https://github.com/gamersindo1223/ProSek/releases/latest) · [Changelog](CHANGELOG.md) · [Viewer controls](ai-docs/viewer-controls.md)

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
- `PROSEK_MASTER_KEY_HEX` — 16-byte (32 hex chars) AES-128-CBC key for master data (extracted from your client dump; see [ai-docs/formats/master_data.md](ai-docs/formats/master_data.md)).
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

**Prebuilt player:** Download the Windows x64 ZIP and `SHA256SUMS.txt` from [Releases](https://github.com/gamersindo1223/ProSek/releases/latest). Check the ZIP with `Get-FileHash -Algorithm SHA256` in PowerShell, then extract the entire archive into a clean folder. Keep `ProSekViewer_Data`, `MonoBleedingEdge` and the runtime files beside `ProSekViewer.exe`. The ZIP omits local catalogs and game data. Set `PROSEK_STORE` to your prepared store containing `prosek/songs.json` and `prosek/manifest_index.json`, or use the store in this checkout as described below.

**Build from source:** Open `viewer/ProSekViewer` in Unity `2022.3.62f3`, or build headless:

```bash
Unity -batchmode -quit -projectPath viewer/ProSekViewer -executeMethod ProSek.EditorTools.ProSekTools.BuildWindows
```

The player is built to `viewer/Build/Windows/ProSekViewer.exe`. It automatically picks up `cache/desktop/data/` (falling back to `cache/data/`), or you can override the store path with `PROSEK_STORE`.

On Windows, stopping a clip or finishing a full MV opens File Explorer with the finished MP4 selected. If ffmpeg is unavailable, the viewer opens the saved frames folder instead. `-batchmode` recordings and failed saves do not open Explorer.

Append `-prosekDev` to the build command for a development player. In this checkout only, the Editor and development player read the optional, git-ignored `viewer/Build/Models.dev.json` for unset game folders. Use `external_game_datapath` and `external_game_assetpath` maps keyed by `genshin`, `zzz`, `honkai`, `wuwa`, `silver-palace` or `cgss`. Point `external_game_datapath` at each game's local installation folder (and `external_game_assetpath` at the catalog folder for `honkai`, `wuwa`, `silver-palace` and the bundle cache for `cgss`), or directly at cached GMDL v1 package folders. Keep this file paths-only. Saved selections take priority; playing a song does not save defaults.

### Cross-game cast (Windows)

Full-size rigs only. The cast browser skips models marked as chibi, mini, puchi or SD. Renaming a model does not convert its rig.

1. Select a playable song and open **Cast & Custom Game Data**.
2. Click **Game Data Locations...** to open the per-game setup modal (with modern Windows **Browse...** pickers, **×** clear buttons, optional **Sync All from Config.json**, and live per-game status persisted across launches):
   - **Uma Musume** (`master/master.mdb` + `meta` + `dat`, grouped by character with circular icons, plus optional memory-only session keys via `Config.json` or hex entry — keys are never saved to disk)
   - **Idolmaster CGSS** (Data folder + optional Assets/Cache folder with automatic subfolder detection, grouped by idol, or `.glb` folder)
   - **Honkai: Star Rail**, **Wuthering Waves**, **Silver Palace**, **ZZZ**, **Genshin Impact** (direct on-demand extraction from each game's local installation using staged readers under `tools/model_import/.local/`, caching validated GMDL v1 packages automatically; already-cached GMDL folders also work without re-extracting)
   - **Custom / Loose Models** (`.bundle` prefabs, `.glb` files, or mixed GMDL folders with tag filter pills)
3. Use the 2-row game selector tabs (`Uma`, `CGSS`, `HSR`, `WuWa`, `SP`, `ZZZ`, `GI`, `Custom`) and horizontal dancer slot strip (`1`..`N`) to assign characters to slots. Selecting an uncached direct-import entry (`↓`) extracts the character in the background with a **Cancel** button and assigns it when ready.
4. Tune **Face/Lip** (Sekai vowels, expressions, blinks, brows and gaze where supported by the rig), **Physics**, **Outline**, **Shade**, **Unlit**, and **Tint %** (stage light blend), then select **Apply Cast & Play 3D MV**. Changing songs clears slot assignments while preserving saved game folder locations and appearance preferences.

Supported local data:

- **Uma Musume (direct, Windows):** Add the installation directory, its `*_Data` directory, or `Persistent` containing `master/master.mdb`, `meta` and `dat`. Readable SQLite catalogs and Unity bundles need no manual export. Select a character-specific outfit per slot. Shared costumes are not listed. Cached entries indicate file availability, not successful playback. Protected installations are outside the verified workflow. Do not store Uma keys in this repository, including `.env`.
- **Already exported Uma models:** [UmaViewer export bridge](tools/uma_bridge/README.md). Only load trusted Win64 `.bundle` prefabs.
- **Idolmaster CGSS:** Direct CGSS data/cache folders (`viewer/Data` + `cache` or `work/assets/every`, using UmaViewer's direct UnityFS bundle loader and `_face00_` animation controller face sync — no FBX/GLB export required), plus CGSSViewer `.glb` exports.
- **Genshin Impact, Star Rail, ZZZ, Wuthering Waves, Silver Palace (direct on-demand or cached GMDL v1):** With local readers staged under `tools/model_import/.local/`, point **Game Data** at each game's installation folder (and **Assets** at the folder containing `catalog.json` for Star Rail, WuWa and Silver Palace; Genshin and ZZZ use their staged primary-avatar index automatically). Selecting a character runs the viewer's own local reader and caches the decoded GMDL v1 package under `cache/models/<Game>/` (dev/Editor) or `Application.persistentDataPath/models/<Game>/` (release) with no external viewer running. Uses UmaViewer's game-specific `DynamicBone` spring chains, parked combat-gear filtering, Star Rail weighted lip-bone mouth driver, and Genshin/ZZZ/WuWa/Silver Palace blendshape facial drivers.

#### Runtime Cast portraits

Opening **WuWa** in Cast asks the configured local model reader for the game's own roster illustrations and skin metadata. This runs in the background once per package revision, not once per character. The reader must be staged locally and have access to those assets. No screenshots, manual export, network or game-folder writes are needed. Existing previews remain usable while it runs.

On Windows, projects can share `%LOCALAPPDATA%\gamersindo1223\LiveCache\models\<Game>\` (`WuWa`, `StarRail`, `Genshin`, `SilverPalace`, `ZZZ`). The original WuWa PNGs and role metadata live in `roster-v1-<revision>/icons/`. The cache also contains Unity-ready 128×128 RGBA32 thumbnails, bottom row first: `portraits-v2/<key>.rgba` (`portraits/` for ZZZ). The key is the first 12 SHA-256 bytes of the exact UTF-8 catalog ID, uppercase hex. Named samples also use the hash of `local_<gameKey>_<folder>`. Other viewers must read this root to share the files; existing UmaViewer installations use their own root by default.

Cast prioritizes native art, then previously cached portraits, including older project-local `portraits-v3/`, `portraits-v2/` and `portraits/` folders. For missing art it can render the character’s model in a temporary folder without assigning a dancer. An outfit without its own image can use another outfit’s portrait from that character group. Switching tabs, importing a dancer or starting playback cancels background work. Missing data, incomplete models or low memory/disk space may leave a row without an image.

To prepare all configured games ahead of time, run `ProSekViewer.exe -batchmode --cache-portraits all -logFile portraits.log` with graphics enabled (do not use `-nographics`). Replace `all` with `GI`, `WuWa`, `HSR`, `SP` or `ZZZ` for one game. Add `--cached-only` to skip all package reads, or `--native-only` to allow roster extraction but skip new 3D renders. The log reports decoded portraits per character group. Exit codes: `0` complete, `1` missing portraits or no groups, `2` interrupted by a resource limit or error.

For optional overrides, put loose PNGs (up to 4 MiB each) in `icons/` in the game's model cache, configured Assets or Data folder, or beside its catalog. Use **Save & Load** to rescan. No artwork is bundled or downloaded.

- **Genshin:** use `UI_AvatarIcon_<key>.png`. A costume-specific icon wins; if absent, Cast checks the base character.
- **WuWa:** place a readable `db_role.db` under `icons/` alongside `IconRoleHead256/`, `IconRoleHead175/`, `IconRoleHead150/`, `IconRoleHeadCircle256/` or `IconRoleHead80/`. The `roleskin` rows match the model directory to the corresponding PNG, including skins. Mapped skin icons take priority over name-based overrides.
- **Star Rail:** put `AvatarConfig.json` and `AvatarRoundIcon/` or `AvatarIcon/` under `icons/`. The reader uses `AvatarPrefabPath` or `AvatarVOPrefix` and the icon path or avatar ID. `SpriteOutput/` subfolders also work.
- **All five games:** a PNG named for the exact catalog ID, variant, or character also works. Catalog row numbers are not game IDs.

The original character skeleton drives each replacement. A catalog slot may not have a playable actor track in the local timeline. Vowels follow the original face curves, not an audio recognizer. CGSS U/E and bone-only mouths are estimates. Hair, tails and clothing use authored joint markers where available, otherwise name matching. The spring solver does not reproduce source cloth or collision. Shaders approximate the source materials; imported motion is for playback, not baked animation export.

For a local check, specify semicolon-separated paths or unique catalog selections (`ZZZ:Belle;HSR:Theherta`) in slot order. Empty entries preserve native actors. Use a singing interval with a moving rig; the check measures target arm poses, mouth bone or blendshape changes and spring motion. Add `--check-face` to `check_cast.py` to require all five vowel inputs to move the rig, distinct left/right eye poses and a neutral reset. The check reports how many vowel poses differ; a jaw-only rig cannot articulate all five. It does not verify pixel fidelity.

```bash
viewer/Build/Windows/ProSekViewer.exe -batchmode --preview 1 --cast-model "my-models/Uma/outfit.bundle" --check-cast --check-time 24 --preview-times 24.2 -logFile cast.log
python -I tools/check_cast.py cast.log --expected 1
```

For a development build, exercise the same catalog as the sidebar with `--preview 41 --cast-model "ZZZ:Belle;HSR:Theherta" --check-cast`. Add `--check-full` to step the entire camera timeline at 30 Hz and check looping and pause, or `--cast-fallback` to exercise separate motion and face clips without a timeline. Pass `--cast-mute` or `--cast-static` to both the player and checker to verify disabled face sync or spring physics. `--check-cast` fails if any requested replacement is missing; interactive playback keeps the original dancer.

Run the GMDL file and metadata checks in Unity without any game data:

```bash
Unity -batchmode -quit -projectPath viewer/ProSekViewer -executeMethod ProSek.Viewer.GmdlImport.SelfTest
```

To test direct loading without an Uma installation, cache song 41, build the Windows viewer, then run:

```bash
Unity -batchmode -quit -projectPath viewer/ProSekViewer -executeMethod CastFixture.BuildUma
python -I tools/check_uma_install.py
```

The test mixes four synthetic outfits using separate body, head and tail bundles with one standalone blendshape model. It checks slot assignment, rig binding, texture assignment, five vowel controls, two eyelid bones, spring motion and logged cleanup errors. It does not validate real costumes or source-game rendering.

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

- [ai-docs/PLAN.md](ai-docs/PLAN.md) — architecture rules and workflow
- [ai-docs/STATUS.md](ai-docs/STATUS.md) — feature status summary
- [ai-docs/PROGRESS.md](ai-docs/PROGRESS.md) — engineering log
- [ai-docs/decisions.md](ai-docs/decisions.md) — design decisions
- [ai-docs/formats/](ai-docs/formats/) — reverse-engineered format specs (bundles, manifest, master data, models, textures, animations, audio, Live2D/USM)
- [ai-docs/reports/](ai-docs/reports/) — benchmark and client update assessment reports
