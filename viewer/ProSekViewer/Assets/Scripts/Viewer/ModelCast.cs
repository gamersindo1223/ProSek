using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ProSek.Viewer
{
    // Multi-game cross-cast browser & dedicated per-game "Game Data Locations" modal,
    // modeled directly after UmaViewer + Aidoru's multi-game sidebar (grouped characters,
    // lazy circular portraits, horizontal slot bar, compact visual toggles, and per-game setup).
    // Encryption keys remain strictly memory-only and are NEVER persisted to PlayerPrefs or disk.
    internal sealed partial class ModelCast
    {
        // Match model identifiers, never performer height or translated outfit titles.
        static readonly Regex ChibiModel = new Regex(
            @"(?:^|[^a-zA-Z0-9]|(?<=[a-z])(?=[A-Z]))(?i:chibi|mini|puchi|petit|sd|m(?:bdy|chr)(?=\d))(?=$|[^a-zA-Z]|[A-Z][a-z])" +
            @"|ちび|チビ|ぷち|プチ|ミニ", RegexOptions.CultureInvariant);

        internal static bool IsChibi(string id) => !string.IsNullOrEmpty(id) && ChibiModel.IsMatch(id);
        internal const string ChibiError = "Chibi models are not supported. Choose a full-size model.";

        internal sealed class GameSpec
        {
            public readonly string Key, ShortLabel, Tag, DisplayName, DataLabel, AssetLabel, Hint, LiveCacheFolder;
            public readonly bool ShowAssetField;

            public GameSpec(string key, string shortLabel, string tag, string displayName,
                string dataLabel, string assetLabel, string hint, bool showAssetField, string liveCacheFolder = null)
            {
                Key = key;
                ShortLabel = shortLabel;
                Tag = tag;
                DisplayName = displayName;
                DataLabel = dataLabel;
                AssetLabel = assetLabel;
                Hint = hint;
                ShowAssetField = showAssetField;
                LiveCacheFolder = liveCacheFolder;
            }
        }

        // Order matches the clean 2-row 4+4 game tab grid:
        // Row 1: Uma | CGSS | HSR | WuWa
        // Row 2: SP  | ZZZ  | GI  | Custom
        internal static readonly GameSpec[] Games =
        {
            new GameSpec("uma", "Uma", "UMA", "Uma Musume",
                "Game Data Folder (Persistent: meta, dat/, master/)", null,
                "Choose the Uma Musume install folder, its *_Data folder, or Persistent containing master/master.mdb, meta and dat.",
                false),
            new GameSpec("cgss", "CGSS", "CGSS", "Idolmaster CGSS",
                "Game Data Folder (viewer/Data or Aidoru root)", "Assets / Cache Folder (cache or work/assets/every)",
                "Data: viewer/Data (or root folder for auto-detect). Assets: cache/bundles folder, or exported .glb folder.",
                true),
            new GameSpec("honkai", "HSR", "HSR", "Honkai: Star Rail",
                "Game Install Folder (containing StarRail_Data) or GMDL cache", "Catalog / Cache Folder (containing catalog.json)",
                "Point Data to the Star Rail installation for direct on-demand import, and Assets to the cache folder containing catalog.json (or point directly to cached GMDL packages).",
                true, "StarRail"),
            new GameSpec("wuwa", "WuWa", "WUWA", "Wuthering Waves",
                "Game Install Folder (containing Client/Content/Paks) or GMDL cache", "Catalog / Cache Folder (containing catalog.json)",
                "Point Data to the Wuthering Waves installation for direct on-demand import, and Assets to the cache folder containing catalog.json (or cached GMDL packages).",
                true, "WuWa"),
            new GameSpec("silver-palace", "SP", "SP", "Silver Palace",
                "Game Install Folder (containing SilverPalace/Content/Paks) or GMDL cache", "Catalog / Cache Folder (containing catalog.json)",
                "Point Data to the Silver Palace installation for direct on-demand import, and Assets to the cache folder containing catalog.json (or cached GMDL packages).",
                true, "SilverPalace"),
            new GameSpec("zzz", "ZZZ", "ZZZ", "Zenless Zone Zero",
                "Game Install Folder (containing ZenlessZoneZero_Data) or GMDL cache", "Extra GMDL Cache Folder (optional)",
                "Point Data to the ZZZ installation for direct on-demand import using the staged primary-avatar index, or to cached GMDL packages.",
                true, "ZZZ"),
            new GameSpec("genshin", "GI", "GI", "Genshin Impact",
                "Game Install Folder (GenshinImpact_Data / YuanShen_Data) or GMDL cache", "Extra GMDL Cache Folder (optional)",
                "Point Data to the Genshin Impact installation for automatic direct Blb3 indexing and on-demand import, or to cached GMDL packages.",
                true, "Genshin"),
            new GameSpec("custom", "Custom", "CUSTOM", "Custom / Loose Models",
                "Custom Models Folder (.pmx / .vrm / .bundle / .glb / GMDL)", null,
                "Any folder containing .pmx/.pmd (MMD), .vrm, exported Win64 .bundle prefabs, CGSS .glb files, or GMDL v1 packages.",
                false),
        };

        internal sealed class Pick
        {
            public string GameKey = "custom";
            public string GameTag = "CUSTOM";
            public string Root, Key, Title;
            public string CharacterId, CharacterName, DressId, DressName, VariantName;
            public string PortraitPath, NativeIcon;
            public string[] PreviewRoots;
            public string CatalogId, CatalogPath, GameDataDir;
            public bool Cgss;
            public CgssDirect.Entry CgssDirect;
            public UmaInstall.Outfit Uma;
            public bool Available = true;
            public bool NeedsImport => string.IsNullOrEmpty(Root) && !string.IsNullOrEmpty(CatalogId);
            public bool Gmdl => !string.IsNullOrEmpty(Key) && Path.GetFileName(Key).Equals("model.json", StringComparison.OrdinalIgnoreCase);
            public bool Pmx => !string.IsNullOrEmpty(Key) && (Key.EndsWith(".pmx", StringComparison.OrdinalIgnoreCase) || Key.EndsWith(".pmd", StringComparison.OrdinalIgnoreCase));
            public bool Vrm => !string.IsNullOrEmpty(Key) && Key.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase);
            public string Label => CgssDirect != null ? CgssDirect.Label : Cgss ? "CGSS / " + Key : Title ?? Key;

            public string ShortLabel
            {
                get
                {
                    if (Uma != null)
                        return string.IsNullOrEmpty(Uma.DressName) ? $"{Uma.CharacterName} · {Uma.DressId}" : $"{Uma.CharacterName} · {Uma.DressName}";
                    if (CgssDirect != null)
                        return string.IsNullOrEmpty(CgssDirect.DressName) ? $"{CgssDirect.CharacterName} · {CgssDirect.DressId}" : $"{CgssDirect.CharacterName} · {CgssDirect.DressName}";
                    if (!string.IsNullOrEmpty(CharacterName))
                    {
                        if (!string.IsNullOrEmpty(VariantName) &&
                            !string.Equals(VariantName, CharacterName, StringComparison.OrdinalIgnoreCase))
                            return $"{CharacterName} · {VariantName}";
                        return CharacterName;
                    }
                    if (Title != null)
                    {
                        int slash = Title.IndexOf(" / ", StringComparison.Ordinal);
                        if (slash >= 0) return Title.Substring(slash + 3);
                    }
                    return Label;
                }
            }

            public void EnsurePrepared(CancellationToken token = default)
            {
                if (!NeedsImport) return;
                string folder = CharacterImport.Prepare(GameKey, GameDataDir, CatalogPath, CatalogId, token);
                string manifest = Path.Combine(folder, "model.json");
                string title = GmdlImport.Title(manifest);
                if (string.IsNullOrEmpty(title))
                    throw new InvalidDataException("Imported model is unsupported or marked chibi.");
                Root = Path.GetDirectoryName(folder);
                Key = Path.GetFileName(folder) + "/model.json";
                Title = title;
                PortraitPath ??= FindGmdlPortrait(manifest);
                Available = true;
            }

            public GameObject Load(Transform parent)
            {
                if (!Available) throw new InvalidDataException("Unavailable model");
                if (NeedsImport) EnsurePrepared();
                if (Uma != null) return Uma.Load(parent);
                if (CgssDirect != null) return CgssDirect.Load(parent);
                string path = Path.Combine(Root, Key);
                if (IsChibi(path)) throw new InvalidDataException(ChibiError);
                if (Cgss) return CgssImport.Load(Root, Key, parent);
                if (Gmdl) return GmdlImport.Load(path, parent);
                if (Pmx) return PmxVrmImport.LoadPmx(path, parent);
                if (Vrm) return PmxVrmImport.LoadVrm(path, parent);
                if (!Path.GetExtension(path).Equals(".bundle", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Expected a .pmx, .pmd, .vrm, .bundle, .glb, or GMDL model.json");
                var bundle = AssetBundle.LoadFromFile(path);
                if (!bundle) throw new InvalidDataException("Cannot open Win64 model bundle: " + Key);
                try
                {
                    string prefab = bundle.GetAllAssetNames().Single(n => n.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase));
                    if (IsChibi(prefab)) throw new InvalidDataException(ChibiError);
                    var asset = bundle.LoadAsset<GameObject>(prefab);
                    if (asset && IsChibi(asset.name)) throw new InvalidDataException(ChibiError);
                    if (!asset || asset.GetComponentsInChildren<MonoBehaviour>(true).Length != 0)
                        throw new InvalidDataException("Expected a script-free character prefab");
                    return Object.Instantiate(asset, parent, false);
                }
                finally { bundle.Unload(false); }
            }
        }

        sealed class CharacterGroup
        {
            public string CharacterId;
            public string CharacterName;
            public List<Pick> Outfits = new List<Pick>();
            public int ReadyCount;
            public Pick Portrait;
        }

        const string LegacyPref = "ProSek.ModelSources";
        const string DataPrefPrefix = "ProSek.GameData.";
        const string AssetPrefPrefix = "ProSek.GameAssets.";
        const string VisualStageTintPref = "ProSek.Cast.StageTint";
        const string VisualOutlinesPref = "ProSek.Cast.Outlines";
        const string VisualShadowsPref = "ProSek.Cast.Shadows";
        const int PortraitSize = 128;

        readonly Dictionary<string, string> _dataPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _assetPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _gameStatus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<Pick>> _byGame = new Dictionary<string, List<Pick>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<CharacterGroup>> _groupsByGame = new Dictionary<string, List<CharacterGroup>>(StringComparer.OrdinalIgnoreCase);
        enum PortraitKind { Uma, Cgss, File }
        readonly Dictionary<string, Texture2D> _umaPortraits = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        readonly Dictionary<string, Texture2D> _cgssPortraits = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        readonly Dictionary<string, Texture2D> _rgbaPortraits = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        UmaViewerExternal.Cgss.Catalog _cgssCatalog;
        readonly Dictionary<int, Pick> _slots = new Dictionary<int, Pick>();

        string _activeGameKey = "uma";
        string _modalGameKey = "uma";
        string _selectedCharaId;
        string _filter = "";
        string _outfitFilter = "";
        string _customTagFilter = "ALL";
        string _umaResolvedRoot;
        string _umaConfigInput = "", _umaBaseHex = "", _umaDbHex = "", _umaAbHex = "";
        bool _showHexKeys;
        bool _umaCachedOnly = true;
        bool _modalOpen;
        string _notice = "";
        Vector2 _listScroll, _outfitScroll;
        int _slot;
        int _song = -1;
        bool _initialized;
        int _portraitFrame = -1;
        int _portraitLoadsThisFrame;

        // Background on-demand direct import state (UI mode)
        readonly object _importLock = new object();
        CancellationTokenSource _importCts;
        string _importLabel;
        Action _importDoneAction;

        // Background Genshin direct Blb3 catalog indexing state
        CancellationTokenSource _genshinIndexCts;
        string _genshinIndexData;
        string _genshinIndexProgress;
        Action _genshinIndexDoneAction;

        public bool IsImporting => _importCts != null;
        public bool IsIndexingGenshin => _genshinIndexCts != null;
        public string ImportStatus => _importLabel ?? _genshinIndexProgress;

        public void CancelImport()
        {
            var cts = _importCts;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        public void CancelGenshinIndex()
        {
            var cts = _genshinIndexCts;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        public void CancelAll()
        {
            _previewJob?.Cancel();
            CancelImport();
            CancelGenshinIndex();
        }

        void PollBackgroundImport()
        {
            Action act = null;
            Action giAct = null;
            string giProgress = null;
            lock (_importLock)
            {
                act = _importDoneAction;
                _importDoneAction = null;
                giAct = _genshinIndexDoneAction;
                _genshinIndexDoneAction = null;
                giProgress = _genshinIndexProgress;
            }
            if (_genshinIndexCts != null && !string.IsNullOrEmpty(giProgress))
                _gameStatus["genshin"] = giProgress;
            act?.Invoke();
            giAct?.Invoke();
        }

        void StartGenshinIndex(GameSpec spec, string data)
        {
            string fullData = Path.GetFullPath(data);
            if (_genshinIndexCts != null && string.Equals(_genshinIndexData, fullData, StringComparison.OrdinalIgnoreCase))
                return;
            CancelGenshinIndex();
            var cts = new CancellationTokenSource();
            _genshinIndexCts = cts;
            _genshinIndexData = fullData;
            lock (_importLock) { _genshinIndexProgress = "Indexing Genshin Impact blocks directly..."; }
            _gameStatus[spec.Key] = "Indexing Genshin Impact blocks directly...";
            string tools = CharacterImport.ToolsDir;
            string cache = CharacterImport.CacheDir("genshin");
            Task.Run(() =>
            {
                string error = null;
                try
                {
                    CharacterImport.BuildGenshinCatalog(tools, cache, fullData, cts.Token, msg =>
                    {
                        lock (_importLock) { _genshinIndexProgress = msg; }
                    });
                }
                catch (OperationCanceledException)
                {
                    error = "Genshin indexing cancelled.";
                }
                catch (Exception ex)
                {
                    error = "Genshin indexing failed: " + ex.Message;
                }
                lock (_importLock)
                {
                    _genshinIndexDoneAction = () =>
                    {
                        if (_genshinIndexCts == cts)
                        {
                            _genshinIndexCts = null;
                            _genshinIndexData = null;
                            _genshinIndexProgress = null;
                        }
                        cts.Dispose();
                        if (error == null)
                        {
                            string currentData = _dataPaths.TryGetValue("genshin", out var cur) ? cur : "";
                            if (!string.IsNullOrWhiteSpace(currentData) &&
                                string.Equals(Path.GetFullPath(currentData), fullData, StringComparison.OrdinalIgnoreCase))
                            {
                                RefreshGame(spec);
                                _notice = _gameStatus.TryGetValue(spec.Key, out var st) ? st : "Genshin Impact catalog ready.";
                            }
                        }
                        else
                        {
                            _gameStatus[spec.Key] = error;
                            _notice = error;
                            Debug.LogWarning("[ProSek] " + error);
                        }
                    };
                }
            });
        }

        void StartImportAndAssign(Pick pick, int slotIndex, int slotCount)
        {
            if (_importCts != null)
            {
                _notice = "Import already in progress (" + _importLabel + "). Click Cancel first.";
                return;
            }
            var cts = new CancellationTokenSource();
            _previewJob?.Cancel();
            _importCts = cts;
            int requestedSong = _song;
            _importLabel = $"Importing [{pick.GameTag}] {pick.ShortLabel}...";
            _notice = _importLabel;
            Task.Run(() =>
            {
                string error = null;
                try
                {
                    pick.EnsurePrepared(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    error = "Import cancelled: " + pick.ShortLabel;
                }
                catch (Exception ex)
                {
                    error = $"Import failed ({pick.ShortLabel}): {ex.Message}";
                }
                lock (_importLock)
                {
                    _importDoneAction = () =>
                    {
                        if (_importCts == cts) _importCts = null;
                        _importLabel = null;
                        cts.Dispose();
                        if (error == null)
                        {
                            if (_song != requestedSong)
                            {
                                _notice = "Import complete. Song changed; select a slot to assign it.";
                                return;
                            }
                            SetImported(slotIndex, pick);
                            if (slotIndex == _slot && _slot + 1 < slotCount && Get(_slot + 1) == null) _slot++;
                            _notice = $"Imported & assigned [{pick.GameTag}] {pick.ShortLabel} to Slot {slotIndex + 1}";
                        }
                        else
                        {
                            _notice = error;
                            Debug.LogWarning("[ProSek] " + error);
                        }
                    };
                }
            });
        }

        // Live appearance & playback settings
        public bool LipSync = true;
        public bool Physics = true;
        public bool Flat;
        public bool Shadows = true;
        public bool Outlines = true;
        public float StageTint = 0.55f;
        public string Error;

        public bool IsModalOpen => _modalOpen;
        public void CloseModal() => _modalOpen = false;

        // Cached IMGUI styles & textures
        GUIStyle _titleStyle, _sectionStyle, _mutedStyle, _tabStyle, _tabActiveStyle, _pinkBtnStyle, _btnStyle, _btnActiveStyle;
        GUIStyle _rowStyle, _rowSelectedStyle, _primaryBtnStyle, _modalBoxStyle, _stripeStyle;
        Texture2D _texBg, _texCard, _texTab, _texTabActive, _texPink, _texRowSel, _texPrimary, _texStripe, _texBackdrop;

        public void SelectSong(int song)
        {
            if (song == _song) return;
            _slots.Clear();
            _formation = null;
            _song = song;
            _slot = 0;
        }

        public IEnumerable<int> Slots => _slots.Keys;
        public Pick Get(int index) => _slots.TryGetValue(index, out Pick pick) ? pick : null;
        public int AssignedCount => _slots.Count;

        public void AssignUma(string dir, string dresses)
        {
            string root = UmaInstall.FindRoot(dir) ?? throw new DirectoryNotFoundException("Not an Uma installation");
            var catalog = UmaInstall.Catalog(root, out string status);
            Debug.Log("[ProSek] " + status);
            if (string.IsNullOrEmpty(dresses)) return;
            var parts = dresses.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string dress = parts[i].Trim();
                if (dress.Length == 0) continue;
                var choice = catalog.FirstOrDefault(p => p.Key == dress);
                if (choice == null || !choice.Available) throw new InvalidDataException($"Unavailable Uma dress in slot {i + 1}");
                choice.GameKey = "uma";
                choice.GameTag = "UMA";
                _slots[i] = choice;
            }
        }

        public void AssignCgssDirect(string dir, string ids)
        {
            if (!CgssDirect.TryFindRoots(dir, out string dataDir, out string assetsDir))
                throw new DirectoryNotFoundException("Not a CGSS data/cache installation: " + dir);
            var catalog = CgssDirect.CatalogFolder(dataDir, assetsDir, out string status);
            Debug.Log("[ProSek] " + status);
            if (string.IsNullOrEmpty(ids)) return;
            var parts = ids.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string id = parts[i].Trim();
                if (id.Length == 0) continue;
                var entry = catalog.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) ||
                                                        e.Id.EndsWith("_" + id, StringComparison.OrdinalIgnoreCase));
                if (entry == null) throw new InvalidDataException($"Unavailable CGSS model in slot {i + 1}: {id}");
                _slots[i] = new Pick
                {
                    GameKey = "cgss",
                    GameTag = "CGSS",
                    Root = dir,
                    Key = entry.Id,
                    Title = entry.Label,
                    CharacterId = entry.CharacterId,
                    CharacterName = entry.CharacterName,
                    DressId = entry.DressId,
                    DressName = entry.DressName,
                    CgssDirect = entry,
                };
            }
        }

        public void AssignFile(int index, string path)
        {
            // TAG:name exercises the same catalog as the sidebar. Drive letters remain file paths.
            int colon = path.IndexOf(':');
            if (colon > 1)
            {
                string tag = path.Substring(0, colon), name = path.Substring(colon + 1);
                var game = Games.FirstOrDefault(g => g.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase) ||
                                                     g.Key.Equals(tag, StringComparison.OrdinalIgnoreCase));
                if (game == null || string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Expected GAME:model.");
                EnsureInitialized();
                var all = _byGame[game.Key];
                // Exact ID/Key match first, then ShortLabel / CharacterName match; prefer already-cached entries
                // and primary default variant when a character has multiple variants.
                var exactId = all.Where(p => p.Available &&
                    ((!string.IsNullOrEmpty(p.CatalogId) && p.CatalogId.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(p.Key) && p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(p.VariantName) && p.VariantName.Equals(name, StringComparison.OrdinalIgnoreCase)))).Take(2).ToArray();
                Pick chosen = exactId.Length == 1 ? exactId[0] : null;
                if (chosen == null && _groupsByGame.TryGetValue(game.Key, out var grps))
                {
                    var grp = grps.FirstOrDefault(g => g.CharacterName.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (grp != null && grp.Outfits.Count > 0)
                        chosen = grp.Outfits.FirstOrDefault(p => p.Available && !p.NeedsImport) ?? grp.Outfits.FirstOrDefault(p => p.Available);
                }
                if (chosen == null)
                {
                    var matches = all.Where(p => p.Available && !p.NeedsImport &&
                        (p.ShortLabel.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                         (!string.IsNullOrEmpty(p.CharacterName) && p.CharacterName.Equals(name, StringComparison.OrdinalIgnoreCase)))).Take(2).ToArray();
                    if (matches.Length == 0)
                        matches = all.Where(p => p.Available &&
                            (p.ShortLabel.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                             (!string.IsNullOrEmpty(p.CharacterName) && p.CharacterName.Equals(name, StringComparison.OrdinalIgnoreCase)))).Take(2).ToArray();
                    if (matches.Length != 1) throw new InvalidDataException($"No unique match for {path}. {_gameStatus[game.Key]}");
                    chosen = matches[0];
                }
                if (chosen.NeedsImport)
                {
                    Debug.Log($"[ProSek] Direct import {game.Tag}: {chosen.CatalogId} ({chosen.ShortLabel})...");
                    chosen.EnsurePrepared();
                }
                Debug.Log($"[ProSek] Catalog {game.Tag}: {_gameStatus[game.Key]} | slot {index + 1}: {chosen.ShortLabel}");
                _slots[index] = chosen;
                return;
            }
            path = Path.GetFullPath(path);
            if (IsChibi(path)) throw new InvalidDataException(ChibiError);
            if (Directory.Exists(path)) path = Path.Combine(path, "model.json");
            _slots[index] = new Pick
            {
                GameKey = "custom",
                GameTag = "CUSTOM",
                Root = Path.GetDirectoryName(path),
                Key = Path.GetFileName(path),
                Cgss = path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase),
            };
        }

        static IEnumerable<string> Files(string dir, int depth = 0)
        {
            if (IsChibi(dir)) yield break;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (Path.GetFileName(file).Equals("model.json", StringComparison.OrdinalIgnoreCase) ||
                    ext == ".pmx" || ext == ".pmd" || ext == ".vrm" ||
                    (ext == ".bundle" && !IsChibi(Path.GetFileName(file))))
                    yield return file;
            }
            if (depth == 4) yield break;
            foreach (string child in Directory.EnumerateDirectories(dir))
                if (!Path.GetFileName(child).StartsWith(".", StringComparison.Ordinal) &&
                    (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                    foreach (string file in Files(child, depth + 1)) yield return file;
        }

        static string ExpectedGmdlGame(string key) => key switch
        {
            "zzz" => "zzz",
            "honkai" => "starrail",
            "wuwa" => "wutheringwaves",
            "silver-palace" => "silverpalace",
            "genshin" => "genshin",
            _ => null,
        };

        static string RawGmdlName(string rawName, string itemId = null)
        {
            string name = rawName ?? "";
            int slash = name.IndexOf(" / ", StringComparison.Ordinal);
            if (slash >= 0) name = name.Substring(slash + 3);
            name = name.Trim();
            return string.IsNullOrEmpty(name) ? (itemId ?? "Model") : name;
        }

        static string CleanGmdlName(string gameKey, string rawName, string itemId = null)
        {
            string name = RawGmdlName(rawName, itemId);
            if (gameKey == "genshin")
            {
                string stripped = Regex.Replace(name, @"\s+(?:Costume\b.*|RP\d+)$", "", RegexOptions.IgnoreCase).Trim();
                return string.IsNullOrEmpty(stripped) ? name : stripped;
            }
            if (gameKey == "honkai" || gameKey == "zzz")
            {
                name = Regex.Replace(name, @"^(art_|avatar_|player_[^_]+_)", "", RegexOptions.IgnoreCase);
                name = Regex.Replace(name, @"_[0-9]{2}(_.*)?$", "");
            }
            else if (gameKey == "wuwa")
            {
                var match = !string.IsNullOrEmpty(itemId)
                    ? Regex.Match(itemId, @"^Aki_Character_Role_[^_]+_([^_]+)_", RegexOptions.IgnoreCase)
                    : Match.Empty;
                if (match.Success) name = match.Groups[1].Value;
                else
                {
                    name = Regex.Replace(name, @"^(Mod_)?R\d+T\d+", "", RegexOptions.IgnoreCase);
                    name = Regex.Replace(name, @"Md\d+.*$", "", RegexOptions.IgnoreCase);
                }
            }
            else if (gameKey == "silver-palace")
            {
                var match = !string.IsNullOrEmpty(itemId)
                    ? Regex.Match(itemId, @"^artres_charres_hero_([^_]+)_", RegexOptions.IgnoreCase)
                    : Match.Empty;
                if (match.Success) name = match.Groups[1].Value;
                else
                {
                    name = Regex.Replace(name, @"^SK_", "", RegexOptions.IgnoreCase);
                    name = Regex.Replace(name, @"(_Default|_C_.*)?$", "", RegexOptions.IgnoreCase);
                }
            }
            name = name.Replace('_', ' ').Trim();
            if (string.IsNullOrEmpty(name)) return rawName ?? "Model";
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
        }

        static int VariantPriority(string gameKey, Pick p)
        {
            int score = p.NeedsImport ? 100 : 0;
            string raw = p.VariantName ?? p.CatalogId ?? p.Key ?? "";
            if (gameKey == "honkai")
            {
                if (raw.StartsWith("art_", StringComparison.OrdinalIgnoreCase)) score += 0;
                else if (raw.StartsWith("avatar_", StringComparison.OrdinalIgnoreCase)) score += 10;
                else if (raw.StartsWith("player_", StringComparison.OrdinalIgnoreCase)) score += 20;
                else score += 30;
                if (raw.EndsWith("_00", StringComparison.OrdinalIgnoreCase)) score += 0;
                else if (raw.IndexOf("_effect", StringComparison.OrdinalIgnoreCase) >= 0) score += 8;
                else score += 4;
            }
            else if (gameKey == "wuwa")
            {
                if (raw.EndsWith("Md10011", StringComparison.OrdinalIgnoreCase)) score += 0;
                else if (Regex.IsMatch(raw, @"Md\d+$", RegexOptions.IgnoreCase)) score += 5;
                else if (raw.EndsWith("_Body", StringComparison.OrdinalIgnoreCase)) score += 10;
                else score += 20;
            }
            else if (gameKey == "silver-palace")
            {
                if (raw.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    raw.IndexOf("State", StringComparison.OrdinalIgnoreCase) < 0) score += 0;
                else score += 10;
            }
            else if (gameKey == "genshin" || gameKey == "zzz")
            {
                if (string.Equals(raw, p.CharacterName, StringComparison.OrdinalIgnoreCase)) score += 0;
                else score += 10;
            }
            return score;
        }

        void BuildGmdlGroups(string gameKey, List<Pick> list, CharacterIcons icons)
        {
            // For ZZZ, collapse outfit variants like "Belle Homewear" / "Ellen On Campus" under base character "Belle" / "Ellen".
            if (gameKey == "zzz")
            {
                var baseNames = new HashSet<string>(list.Select(p => p.CharacterName), StringComparer.OrdinalIgnoreCase);
                foreach (var p in list)
                {
                    int sp = p.CharacterName.IndexOf(' ');
                    if (sp > 0)
                    {
                        string prefix = p.CharacterName.Substring(0, sp);
                        if (baseNames.Contains(prefix))
                            p.CharacterName = prefix;
                    }
                }
            }

            var map = new Dictionary<string, CharacterGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in list)
            {
                string cname = string.IsNullOrEmpty(p.CharacterName) ? "Model" : p.CharacterName;
                if (!map.TryGetValue(cname, out var grp))
                {
                    grp = new CharacterGroup
                    {
                        CharacterId = cname,
                        CharacterName = cname,
                    };
                    map[cname] = grp;
                }
                grp.Outfits.Add(p);
                if (p.Available) grp.ReadyCount++;
            }

            foreach (var grp in map.Values)
            {
                grp.Outfits.Sort((x, y) =>
                {
                    int px = VariantPriority(gameKey, x).CompareTo(VariantPriority(gameKey, y));
                    if (px != 0) return px;
                    int vn = StringComparer.OrdinalIgnoreCase.Compare(x.VariantName ?? "", y.VariantName ?? "");
                    return vn != 0 ? vn : StringComparer.OrdinalIgnoreCase.Compare(x.CatalogId ?? x.Key, y.CatalogId ?? y.Key);
                });

                // Keep the native image separate so a corrupt or missing PNG can fall back to the old portrait.
                foreach (var item in grp.Outfits)
                    item.NativeIcon = icons.Find(item.CatalogId, item.VariantName, item.CharacterName);
                grp.Portrait = BestPortrait(grp);

                // Disambiguate variants that share the exact same raw asset name (e.g. WuWa Linnai variants).
                var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var o in grp.Outfits)
                {
                    string v = o.VariantName ?? "";
                    nameCounts[v] = nameCounts.TryGetValue(v, out int c) ? c + 1 : 1;
                }
                foreach (var o in grp.Outfits)
                {
                    string v = o.VariantName ?? "";
                    if (nameCounts.TryGetValue(v, out int c) && c > 1)
                    {
                        string tag = !string.IsNullOrEmpty(o.CharacterId) ? o.CharacterId
                            : !string.IsNullOrEmpty(o.CatalogId) ? o.CatalogId : o.Key;
                        if (gameKey == "wuwa" && !string.IsNullOrEmpty(o.CatalogId))
                        {
                            var m = Regex.Match(o.CatalogId, @"_((?:R\d+T\d+|NH\w+)[^_]+)_Model_", RegexOptions.IgnoreCase);
                            if (m.Success && !string.Equals(m.Groups[1].Value, v, StringComparison.OrdinalIgnoreCase))
                                tag = m.Groups[1].Value;
                        }
                        o.VariantName = $"{v} ({tag})";
                    }
                }
                // Single-variant characters don't need a redundant variant suffix in slot summaries.
                if (grp.Outfits.Count == 1)
                    grp.Outfits[0].VariantName = null;
            }

            _groupsByGame[gameKey] = map.Values
                .OrderBy(g => g.Outfits.All(o => o.NeedsImport))
                .ThenBy(g => g.CharacterName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        static string FindGmdlPortrait(string modelJsonPath)
        {
            try
            {
                string pkgDir = Path.GetDirectoryName(modelJsonPath);
                if (string.IsNullOrEmpty(pkgDir)) return null;
                string hash = Path.GetFileName(pkgDir);
                string parent = Path.GetDirectoryName(pkgDir);
                if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(hash)) return null;
                foreach (string sub in new[] { "portraits-v2", "portraits" })
                {
                    foreach (string ext in new[] { ".rgba", ".png" })
                    {
                        string cand = Path.Combine(parent, sub, hash + ext);
                        if (File.Exists(cand)) return cand;
                    }
                }
            }
            catch { }
            return null;
        }

        void EnsureInitialized(bool loadGames = true)
        {
            if (_initialized)
            {
                // Song restore only scanned the catalogues needed by saved slots.
                if (loadGames && _byGame.Count < Games.Length)
                    foreach (var spec in Games)
                        if (!_byGame.ContainsKey(spec.Key)) RefreshGame(spec);
                return;
            }
            _initialized = true;

            StageTint = PlayerPrefs.GetFloat(VisualStageTintPref, 0.55f);
            Outlines = PlayerPrefs.GetInt(VisualOutlinesPref, 1) != 0;
            Shadows = PlayerPrefs.GetInt(VisualShadowsPref, 1) != 0;

            bool anyPerGame = false;
            foreach (var g in Games)
            {
                string d = PlayerPrefs.GetString(DataPrefPrefix + g.Key, "");
                string a = PlayerPrefs.GetString(AssetPrefPrefix + g.Key, "");
                _dataPaths[g.Key] = d;
                _assetPaths[g.Key] = a;
                if (!string.IsNullOrWhiteSpace(d) || !string.IsNullOrWhiteSpace(a)) anyPerGame = true;
            }

            if (!anyPerGame)
            {
                string legacy = PlayerPrefs.GetString(LegacyPref, "");
                foreach (string raw in legacy.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string dir = raw.Trim();
                    if (!Directory.Exists(dir)) continue;
                    if (UmaInstall.FindRoot(dir) != null && string.IsNullOrEmpty(_dataPaths["uma"]))
                        _dataPaths["uma"] = dir;
                    else if (CgssDirect.TryFindRoots(dir, out string cd, out string ca) && string.IsNullOrEmpty(_dataPaths["cgss"]))
                    {
                        _dataPaths["cgss"] = cd;
                        _assetPaths["cgss"] = ca;
                    }
                    else if (string.IsNullOrEmpty(_dataPaths["custom"]))
                        _dataPaths["custom"] = dir;
                }
            }

            // Local fallback config (untracked, never shipped): fills only unconfigured games that the user hasn't cleared.
            string besideConfig = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Models.dev.json"));
            if (File.Exists(besideConfig))
                SyncAllFromConfigJson(besideConfig, defaultsOnly: true);
            var repo = ProSek.Core.PjskStore.FindRepoRoot();
            if (repo != null)
            {
                string repoConfig = Path.Combine(repo, "viewer", "Build", "Models.dev.json");
                if (File.Exists(repoConfig))
                    SyncAllFromConfigJson(repoConfig, defaultsOnly: true);
            }
            if (!loadGames) return;
            RefreshAll();
            // Auto-select first game that has configured entries
            foreach (var g in Games)
            {
                if (BadgeCount(g.Key) > 0) { _activeGameKey = g.Key; break; }
            }
        }

        void SavePreferences(string game = null)
        {
            // Only an explicit location save should promote a dev default to a user preference.
            foreach (var g in Games)
            {
                if (game != g.Key && game != "*") continue;
                PlayerPrefs.SetString(DataPrefPrefix + g.Key, _dataPaths[g.Key]);
                PlayerPrefs.SetString(AssetPrefPrefix + g.Key, _assetPaths[g.Key]);
                if (game == g.Key) PlayerPrefs.SetInt("ProSek.Cast.Cleared." + game,
                    _dataPaths[game].Length == 0 && _assetPaths[game].Length == 0 ? 1 : 0);
            }
            PlayerPrefs.SetFloat(VisualStageTintPref, StageTint);
            PlayerPrefs.SetInt(VisualOutlinesPref, Outlines ? 1 : 0);
            PlayerPrefs.SetInt(VisualShadowsPref, Shadows ? 1 : 0);
            PlayerPrefs.Save();
        }

        void BuildGroups(string gameKey, List<Pick> list)
        {
            var map = new Dictionary<string, CharacterGroup>(StringComparer.Ordinal);
            foreach (var p in list)
            {
                string cid = p.CharacterId ?? "0000";
                if (!map.TryGetValue(cid, out var grp))
                {
                    grp = new CharacterGroup
                    {
                        CharacterId = cid,
                        CharacterName = string.IsNullOrEmpty(p.CharacterName) ? cid : p.CharacterName,
                    };
                    map[cid] = grp;
                }
                grp.Outfits.Add(p);
                if (p.Available) grp.ReadyCount++;
            }
            var ordered = map.Values
                .OrderBy(g => g.CharacterId, StringComparer.Ordinal)
                .ToList();
            _groupsByGame[gameKey] = ordered;
        }

        void RefreshGame(GameSpec spec)
        {
            IndexGame(spec);
            // A folder may have been moved or become unavailable since selection.
            // Never keep a stale Pick pointing at the previous configuration.
            if (_formation == null) return;
            for (int i = 0; i < _formation.slots.Length; i++)
            {
                var look = SlotLook(i);
                if (look?.game != spec.Key || !look.HasImport) continue;
                _slots.Remove(i);
                ResolveImported(i, look);
            }
        }

        void IndexGame(GameSpec spec)
        {
            _previewJob?.Cancel();
            _visibleMissing = null;
            if (spec.Key == "wuwa") _wuwaIconsChecked = false;
            _failedPreviews.RemoveWhere(p => p.GameKey == spec.Key);
            var list = new List<Pick>();
            _byGame[spec.Key] = list;
            _groupsByGame.Remove(spec.Key);
            string data = (_dataPaths.TryGetValue(spec.Key, out var d) ? d : "").Trim().Trim('"');
            string assets = (_assetPaths.TryGetValue(spec.Key, out var a) ? a : "").Trim().Trim('"');

            if (string.IsNullOrEmpty(data) && string.IsNullOrEmpty(assets))
            {
                _gameStatus[spec.Key] = "Not configured";
                return;
            }
            if (!string.IsNullOrEmpty(data) && !Directory.Exists(data) &&
                (string.IsNullOrEmpty(assets) || !Directory.Exists(assets)))
            {
                _gameStatus[spec.Key] = "Folder not found — check path";
                return;
            }

            try
            {
                if (spec.Key == "uma")
                {
                    string root = UmaInstall.FindRoot(data);
                    if (root == null)
                    {
                        _umaResolvedRoot = null;
                        _gameStatus[spec.Key] = "No master/master.mdb found in this folder.";
                        return;
                    }
                    _umaResolvedRoot = root;
                    var catalog = UmaInstall.Catalog(root, out string st);
                    foreach (var item in catalog)
                    {
                        item.GameKey = spec.Key;
                        item.GameTag = spec.Tag;
                        if (item.Uma != null)
                        {
                            item.CharacterId = item.Uma.Character;
                            item.CharacterName = item.Uma.CharacterName;
                            item.DressId = item.Uma.DressId;
                            item.DressName = item.Uma.DressName;
                        }
                        list.Add(item);
                    }
                    BuildGroups(spec.Key, list);
                    int readyChars = _groupsByGame[spec.Key].Count(g => g.ReadyCount > 0);
                    _gameStatus[spec.Key] = $"{st} ({readyChars}/{_groupsByGame[spec.Key].Count} chars ready)";
                }
                else if (spec.Key == "cgss")
                {
                    string dDir = null, aDir = null;
                    if (!string.IsNullOrEmpty(data) && !string.IsNullOrEmpty(assets) &&
                        Directory.Exists(data) && Directory.Exists(assets) &&
                        File.Exists(Path.Combine(data, "master", "tables", "chara_data.json")))
                    {
                        dDir = Path.GetFullPath(data);
                        aDir = Path.GetFullPath(assets);
                    }
                    else if (!string.IsNullOrEmpty(data) && CgssDirect.TryFindRoots(data, out dDir, out aDir))
                    {
                        _dataPaths[spec.Key] = dDir;
                        _assetPaths[spec.Key] = aDir;
                    }
                    if (dDir != null && aDir != null)
                    {
                        var entries = CgssDirect.CatalogFolder(dDir, aDir, out string st);
                        _cgssCatalog = entries.Count > 0 ? entries[0].Catalog : null;
                        foreach (var entry in entries)
                        {
                            list.Add(new Pick
                            {
                                GameKey = spec.Key,
                                GameTag = spec.Tag,
                                Root = dDir,
                                Key = entry.Id,
                                Title = entry.Label,
                                CharacterId = entry.CharacterId,
                                CharacterName = entry.CharacterName,
                                DressId = entry.DressId,
                                DressName = entry.DressName,
                                CgssDirect = entry,
                            });
                        }
                        BuildGroups(spec.Key, list);
                        _gameStatus[spec.Key] = $"{_groupsByGame[spec.Key].Count} idols · {list.Count} direct outfits ready";
                    }
                    else
                    {
                        string glbDir = !string.IsNullOrEmpty(assets) && Directory.Exists(assets) ? assets : data;
                        if (!string.IsNullOrEmpty(glbDir) && Directory.Exists(glbDir))
                        {
                            foreach (string glb in CgssImport.List(glbDir))
                                list.Add(new Pick
                                {
                                    GameKey = spec.Key,
                                    GameTag = spec.Tag,
                                    Root = glbDir,
                                    Key = glb,
                                    CharacterName = Path.ChangeExtension(glb, null),
                                    Cgss = true,
                                });
                        }
                        _gameStatus[spec.Key] = list.Count > 0
                            ? $"CGSS: {list.Count} exported .glb models found"
                            : "No CGSS Data+Cache or .glb models found here.";
                    }
                }
                else if (spec.Key == "custom")
                {
                    if (!Directory.Exists(data))
                    {
                        _gameStatus[spec.Key] = "Folder not found";
                        return;
                    }
                    foreach (string glb in CgssImport.List(data))
                        list.Add(new Pick
                        {
                            GameKey = spec.Key,
                            GameTag = "CGSS",
                            Root = data,
                            Key = glb,
                            CharacterName = Path.GetFileNameWithoutExtension(glb),
                            Cgss = true,
                        });
                    foreach (string file in Files(data))
                    {
                        string rel = Path.GetRelativePath(data, file).Replace('\\', '/');
                        string title = null;
                        string fext = Path.GetExtension(file).ToLowerInvariant();
                        string tag = fext == ".pmx" || fext == ".pmd" ? "PMX"
                            : fext == ".vrm" ? "VRM"
                            : "BUNDLE";
                        if (Path.GetFileName(file).Equals("model.json", StringComparison.OrdinalIgnoreCase))
                        {
                            try { title = GmdlImport.Title(file); }
                            catch { continue; }
                            if (title == null) continue;
                            tag = title.StartsWith("zzz ", StringComparison.OrdinalIgnoreCase) ? "ZZZ"
                                : title.StartsWith("starrail ", StringComparison.OrdinalIgnoreCase) ? "HSR"
                                : title.StartsWith("wutheringwaves ", StringComparison.OrdinalIgnoreCase) ? "WUWA"
                                : title.StartsWith("silverpalace ", StringComparison.OrdinalIgnoreCase) ? "SP"
                                : title.StartsWith("genshin ", StringComparison.OrdinalIgnoreCase) ? "GI" : "GMDL";
                        }
                        list.Add(new Pick
                        {
                            GameKey = spec.Key,
                            GameTag = tag,
                            Root = data,
                            Key = rel,
                            Title = title,
                            CharacterName = title != null ? CleanGmdlName(spec.Key, title) : Path.GetFileNameWithoutExtension(file),
                            PortraitPath = title != null ? FindGmdlPortrait(file) : null,
                        });
                    }
                    _gameStatus[spec.Key] = list.Count > 0 ? $"{list.Count} custom models ready" : "No .pmx, .vrm, .bundle, .glb, or GMDL packages found.";
                }
                else
                {
                    string expected = ExpectedGmdlGame(spec.Key);
                    bool canDirectImport = CharacterImport.IsGameInstall(spec.Key, data) && CharacterImport.HasReader(spec.Key);
                    string catalogPath = CharacterImport.FindCatalogPath(spec.Key, data, assets);

                    var scanRoots = new List<string>();
                    void TryAddRoot(string dir)
                    {
                        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                        string full = Path.GetFullPath(dir);
                        if (CharacterImport.IsGameInstall(spec.Key, full)) return; // Don't recurse 100GB game installs for model.json
                        if (!string.IsNullOrEmpty(spec.LiveCacheFolder))
                        {
                            string sub1 = Path.Combine(full, "models", spec.LiveCacheFolder);
                            string sub2 = Path.Combine(full, spec.LiveCacheFolder);
                            if (Directory.Exists(sub1)) full = sub1;
                            else if (Directory.Exists(sub2)) full = sub2;
                        }
                        if (!scanRoots.Contains(full, StringComparer.OrdinalIgnoreCase))
                            scanRoots.Add(full);
                    }
                    // Include ProSek's own direct-import cache first, then configured asset/cache folders.
                    try { TryAddRoot(CharacterImport.CacheDir(spec.Key)); } catch { }
                    TryAddRoot(assets);
                    TryAddRoot(data);
                    if (!string.IsNullOrWhiteSpace(assets) && Directory.Exists(assets))
                    {
                        foreach (string sub in new[] { "models", "re_samples" })
                        {
                            string p = Path.Combine(assets, sub);
                            if (Directory.Exists(p)) TryAddRoot(p);
                        }
                    }

                    // Collect portrait search roots: scanRoots + sibling LiveCache/models/{LiveCacheFolder} if present.
                    var portraitRoots = new List<string> { CharacterImport.SharedCache(spec.Key) };
                    portraitRoots.AddRange(scanRoots);
                    if (!string.IsNullOrEmpty(spec.LiveCacheFolder))
                    {
                        void TryAddLiveCacheAncestor(string seed)
                        {
                            if (string.IsNullOrWhiteSpace(seed)) return;
                            try
                            {
                                string cur = Path.GetFullPath(seed);
                                for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(cur); depth++)
                                {
                                    string lc = Path.Combine(cur, "LiveCache", "models", spec.LiveCacheFolder);
                                    if (Directory.Exists(lc) && !portraitRoots.Contains(lc, StringComparer.OrdinalIgnoreCase))
                                        portraitRoots.Add(lc);
                                    cur = Path.GetDirectoryName(cur);
                                }
                            }
                            catch { }
                        }
                        TryAddLiveCacheAncestor(assets);
                        foreach (var ap in _assetPaths.Values) TryAddLiveCacheAncestor(ap);
                        TryAddLiveCacheAncestor(_umaConfigInput);
                    }

                    var portraits = new PortraitIndex(spec.Key, portraitRoots);
                    var previewRoots = portraitRoots.Except(scanRoots, StringComparer.OrdinalIgnoreCase).ToArray();
                    int skipped = 0;
                    int readyCount = 0;
                    int directCount = 0;
                    var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string rootDir in scanRoots)
                    {
                        foreach (string file in Files(rootDir))
                        {
                            if (!Path.GetFileName(file).Equals("model.json", StringComparison.OrdinalIgnoreCase)) continue;
                            if (!seenFiles.Add(Path.GetFullPath(file))) continue;
                            string title, pkgId;
                            try { title = GmdlImport.Title(file, out pkgId); }
                            catch (Exception) { skipped++; continue; }
                            if (title == null) continue;
                            if (expected != null && !title.StartsWith(expected + " / ", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (!string.IsNullOrEmpty(pkgId) && !seenIds.Add(pkgId)) continue;
                            string rel = Path.GetRelativePath(rootDir, file).Replace('\\', '/');
                            list.Add(new Pick
                            {
                                GameKey = spec.Key,
                                GameTag = spec.Tag,
                                Root = rootDir,
                                Key = rel,
                                Title = title,
                                CatalogId = pkgId,
                                CharacterName = CleanGmdlName(spec.Key, title, pkgId),
                                VariantName = RawGmdlName(title, pkgId),
                                PortraitPath = portraits.Find(pkgId, file) ?? FindGmdlPortrait(file),
                            });
                            readyCount++;
                        }
                    }

                    // Populate direct-from-package catalog entries for on-demand extraction (UmaViewer parity)
                    if (canDirectImport && !string.IsNullOrEmpty(catalogPath))
                    {
                        foreach (var row in CharacterImport.ReadCatalog(spec.Key, catalogPath))
                        {
                            if (!seenIds.Add(row.Id)) continue;
                            list.Add(new Pick
                            {
                                GameKey = spec.Key,
                                GameTag = spec.Tag,
                                Key = row.Id,
                                Title = $"{expected} / {row.Name}",
                                CatalogId = row.Id,
                                CatalogPath = row.CatalogPath,
                                GameDataDir = Path.GetFullPath(data),
                                CharacterId = row.RowNumber,
                                CharacterName = CleanGmdlName(spec.Key, row.Name, row.Id),
                                VariantName = RawGmdlName(row.Name, row.Id),
                                PortraitPath = portraits.Find(row.Id),
                                PreviewRoots = previewRoots,
                            });
                            directCount++;
                        }
                    }
                    else if (spec.Key == "genshin" && canDirectImport && string.IsNullOrEmpty(catalogPath))
                    {
                        StartGenshinIndex(spec, data);
                    }

                    // Show ready/cached models first, then alphabetical by display name.
                    list.Sort((x, y) =>
                    {
                        int r = x.NeedsImport.CompareTo(y.NeedsImport);
                        if (r != 0) return r;
                        int c = StringComparer.OrdinalIgnoreCase.Compare(x.CharacterName, y.CharacterName);
                        return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(x.Key, y.Key);
                    });

                    if (list.Count > 0)
                    {
                        var iconRoots = portraitRoots.Concat(new[] { assets, data, Path.GetDirectoryName(catalogPath) });
                        BuildGmdlGroups(spec.Key, list, new CharacterIcons(spec.Key, iconRoots));
                    }

                    int charGroups = _groupsByGame.TryGetValue(spec.Key, out var gList) ? gList.Count : list.Count;
                    if (spec.Key == "genshin" && IsIndexingGenshin)
                        _gameStatus[spec.Key] = _genshinIndexProgress ?? "Indexing Genshin Impact blocks directly...";
                    else if (readyCount > 0 && directCount > 0)
                        _gameStatus[spec.Key] = $"{spec.Tag}: {charGroups} characters ({readyCount} cached · {directCount} direct)";
                    else if (directCount > 0)
                        _gameStatus[spec.Key] = $"{spec.Tag}: {charGroups} characters ({directCount} models ready for direct import)";
                    else if (readyCount > 0)
                        _gameStatus[spec.Key] = $"{spec.Tag}: {charGroups} characters ({readyCount} packages ready)";
                    else if (CharacterImport.IsGameInstall(spec.Key, data) && !CharacterImport.HasReader(spec.Key))
                        _gameStatus[spec.Key] = $"Game install found, but local reader is not staged under tools/model_import/.local.";
                    else if (CharacterImport.IsGameInstall(spec.Key, data) && string.IsNullOrEmpty(catalogPath))
                        _gameStatus[spec.Key] = $"Game install found. Also set Assets folder containing catalog.json.";
                    else
                        _gameStatus[spec.Key] = $"No {spec.DisplayName} game install or GMDL packages found here.";
                    int iconCount = gList?.Count(g => g.Portrait?.NativeIcon != null) ?? 0;
                    if (iconCount > 0) _gameStatus[spec.Key] += $" · {iconCount} character icons";
                    if (skipped > 0) _gameStatus[spec.Key] += $" ({skipped} incomplete or unreadable, skipped)";
                }
            }
            catch (Exception ex)
            {
                _gameStatus[spec.Key] = "Error: " + ex.Message;
            }
        }

        void RefreshAll()
        {
            ClearPortraitCache();
            int totalReady = 0;
            int activeGames = 0;
            foreach (var spec in Games)
            {
                RefreshGame(spec);
                int ready = _byGame.TryGetValue(spec.Key, out var list) ? list.Count(p => p.Available) : 0;
                if (ready > 0)
                {
                    totalReady += ready;
                    activeGames++;
                }
            }
            _notice = totalReady > 0
                ? $"{totalReady} model(s) ready across {activeGames} game(s)"
                : "Click 'Game Data Locations...' to configure per-game folders.";
        }

        void SyncAllFromConfigJson(string cfgPath, bool defaultsOnly = false)
        {
            if (string.IsNullOrWhiteSpace(cfgPath) || !File.Exists(cfgPath)) return;
            try
            {
                string fullCfg = Path.GetFullPath(cfgPath);
                if (new FileInfo(fullCfg).Length > 1024 * 1024) throw new InvalidDataException();
                byte[] bytes = File.ReadAllBytes(fullCfg);
                using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, new XmlDictionaryReaderQuotas { MaxDepth = 32 });
                var root = XElement.Load(reader);

                string PropKey(XElement e) => (string)e.Attribute("item") ?? e.Name.LocalName;
                void ReadMap(string section, Dictionary<string, string> dest)
                {
                    var el = root.Element(section);
                    if (el == null) return;
                    foreach (var item in el.Elements())
                    {
                        string val = ((string)item ?? "").Trim();
                        if (!string.IsNullOrEmpty(val)) dest[PropKey(item)] = val;
                    }
                }

                var cfgData = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var cfgAssets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ReadMap("external_game_datapath", cfgData);
                ReadMap("external_game_assetpath", cfgAssets);

                string umaDataPath = (
                    (string)root.Element("MainPath") ??
                    (string)root.Element("main_path") ??
                    (string)root.Element("uma_path") ?? "").Trim();
                if (string.IsNullOrEmpty(umaDataPath)) cfgData.TryGetValue("uma", out umaDataPath);
                if (!string.IsNullOrEmpty(umaDataPath) && Directory.Exists(umaDataPath))
                {
                    bool allowUma = !defaultsOnly ||
                        (_dataPaths["uma"].Length == 0 && PlayerPrefs.GetInt("ProSek.Cast.Cleared.uma", 0) == 0);
                    if (allowUma) _dataPaths["uma"] = umaDataPath;
                }

                string cfgDir = Path.GetDirectoryName(fullCfg) ?? "";
                string liveCacheSibling = Path.GetFullPath(Path.Combine(cfgDir, "..", "LiveCache", "models"));
                string liveCacheLocal = Path.GetFullPath(Path.Combine(cfgDir, "LiveCache", "models"));

                foreach (var g in Games)
                {
                    if (g.Key == "uma" || g.Key == "custom") continue;
                    if (defaultsOnly && (_dataPaths[g.Key].Length != 0 || _assetPaths[g.Key].Length != 0 ||
                        PlayerPrefs.GetInt("ProSek.Cast.Cleared." + g.Key, 0) != 0)) continue;
                    cfgData.TryGetValue(g.Key, out var d);
                    cfgAssets.TryGetValue(g.Key, out var a);
                    // When syncing UmaViewer Config.json interactively, keep direct game install paths when
                    // local readers are staged; only fall back to LiveCache when no game install is configured.
                    if (!defaultsOnly && g.LiveCacheFolder != null &&
                        !(CharacterImport.IsGameInstall(g.Key, d) && CharacterImport.HasReader(g.Key)))
                    {
                        string sibling = Path.Combine(liveCacheSibling, g.LiveCacheFolder);
                        string local = Path.Combine(liveCacheLocal, g.LiveCacheFolder);
                        string cache = Directory.Exists(sibling) ? sibling : local;
                        if (Directory.Exists(cache)) { d = cache; a = ""; }
                    }
                    if (Directory.Exists(d)) _dataPaths[g.Key] = d;
                    if (Directory.Exists(a) || a == "") _assetPaths[g.Key] = a;
                }
                if (defaultsOnly) return;
                _umaConfigInput = fullCfg;
                try { UmaInstall.LoadSessionKeysFromConfig(fullCfg); } catch { }
                RefreshAll();
                SavePreferences("*");
            }
            catch (Exception)
            {
                _notice = "Cannot read game locations. Check the JSON file.";
                if (defaultsOnly) Debug.LogWarning("[ProSek] " + _notice);
            }
        }

        int BadgeCount(string gameKey)
        {
            if (_groupsByGame.TryGetValue(gameKey, out var grps))
                return gameKey == "uma" ? grps.Count(g => g.ReadyCount > 0) : grps.Count;
            return _byGame.TryGetValue(gameKey, out var list) ? list.Count(p => p.Available) : 0;
        }

        static GameSpec SpecFor(string key) => Games.FirstOrDefault(g => g.Key == key) ?? Games[0];

        void ClearPortraitCache()
        {
            foreach (var tex in _umaPortraits.Values) if (tex) Object.Destroy(tex);
            _umaPortraits.Clear();
            foreach (var tex in _cgssPortraits.Values) if (tex) Object.Destroy(tex);
            _cgssPortraits.Clear();
            foreach (var tex in _rgbaPortraits.Values) if (tex) Object.Destroy(tex);
            _rgbaPortraits.Clear();
            _sharedImages.Clear();
        }

        bool AllowPortraitLoadThisFrame(int maxPerFrame)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return false;
            if (_portraitFrame != Time.frameCount)
            {
                _portraitFrame = Time.frameCount;
                _portraitLoadsThisFrame = 0;
            }
            if (_portraitLoadsThisFrame >= maxPerFrame) return false;
            _portraitLoadsThisFrame++;
            return true;
        }

        void DrawPortrait(string key, PortraitKind kind, int size = 32)
        {
            // Reserve the same rect on Layout and Repaint, even on a cache miss.
            Rect rect = GUILayoutUtility.GetRect(size, size, GUILayout.ExpandWidth(false));
            if (Event.current.type != EventType.Repaint) return;
            float y = GUIUtility.GUIToScreenPoint(rect.position).y;
            if (y < -size || y > Screen.height) return;
            var icon = kind == PortraitKind.Uma ? GetUmaPortrait(key)
                : kind == PortraitKind.Cgss ? GetCgssPortrait(key)
                : GetRgbaPortrait(key);
            if (icon) GUI.DrawTexture(rect, icon, ScaleMode.ScaleToFit);
        }

        Texture2D GetUmaPortrait(string charaId)
        {
            if (string.IsNullOrEmpty(charaId) || string.IsNullOrEmpty(_umaResolvedRoot)) return null;
            if (_umaPortraits.TryGetValue(charaId, out var cached)) return cached;
            if (!AllowPortraitLoadThisFrame(2)) return null;
            var tex = UmaInstall.LoadPortrait(_umaResolvedRoot, charaId);
            if (tex) tex.hideFlags = HideFlags.HideAndDontSave;
            return _umaPortraits[charaId] = tex;
        }

        Texture2D GetCgssPortrait(string charaId)
        {
            if (string.IsNullOrEmpty(charaId) || _cgssCatalog == null) return null;
            if (_cgssPortraits.TryGetValue(charaId, out var cached)) return cached;
            if (!AllowPortraitLoadThisFrame(2)) return null;
            Texture2D tex = null;
            try { tex = _cgssCatalog.Portrait(charaId); }
            catch { tex = null; }
            if (tex) tex.hideFlags = HideFlags.HideAndDontSave;
            return _cgssPortraits[charaId] = tex;
        }

        Texture2D GetRgbaPortrait(string path, bool force = false)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_rgbaPortraits.TryGetValue(path, out var cached)) return cached;
            if (!force && !AllowPortraitLoadThisFrame(4)) return null;
            Texture2D tex = null;
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                    {
                        if (info.Length > 0 && info.Length <= (4 << 20))
                        {
                            var img = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                            if (img.LoadImage(File.ReadAllBytes(path), true)) tex = img;
                            else Object.Destroy(img);
                        }
                    }
                    else if (info.Length == PortraitSize * PortraitSize * 4)
                    {
                        byte[] bytes = File.ReadAllBytes(path);
                        if (UsableCutout(bytes))
                        {
                            tex = new Texture2D(PortraitSize, PortraitSize, TextureFormat.RGBA32, false)
                            {
                                hideFlags = HideFlags.HideAndDontSave,
                            };
                            tex.LoadRawTextureData(bytes);
                            tex.Apply(false, true);
                        }
                    }
                }
            }
            catch { tex = null; }
            return _rgbaPortraits[path] = tex;
        }

        static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        void EnsureStyles()
        {
            if (_titleStyle != null) return;
            _texBg = MakeTex(new Color(0.10f, 0.12f, 0.16f, 0.97f));
            _texCard = MakeTex(new Color(0.14f, 0.16f, 0.22f, 0.96f));
            _texTab = MakeTex(new Color(0.16f, 0.19f, 0.26f, 0.96f));
            _texTabActive = MakeTex(new Color(0.20f, 0.45f, 0.78f, 1f));
            _texPink = MakeTex(new Color(0.76f, 0.24f, 0.56f, 1f));
            _texRowSel = MakeTex(new Color(0.18f, 0.40f, 0.72f, 0.95f));
            _texPrimary = MakeTex(new Color(0.14f, 0.54f, 0.36f, 1f));
            _texStripe = MakeTex(new Color(1f, 1f, 1f, 0.035f));
            _texBackdrop = MakeTex(new Color(0.02f, 0.03f, 0.05f, 0.74f));

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 13,
                normal = { textColor = new Color(0.96f, 0.97f, 1f) },
            };
            _sectionStyle = new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 11,
                normal = { textColor = new Color(0.86f, 0.91f, 1f) },
            };
            _mutedStyle = new GUIStyle(GUI.skin.label)
            {
                wordWrap = true,
                fontSize = 11,
                normal = { textColor = new Color(0.68f, 0.73f, 0.82f) },
            };
            _tabStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 11,
                padding = new RectOffset(4, 4, 3, 3),
                margin = new RectOffset(1, 1, 1, 1),
                normal = { background = _texTab, textColor = new Color(0.86f, 0.90f, 0.96f) },
                hover = { background = _texCard, textColor = Color.white },
            };
            _tabActiveStyle = new GUIStyle(_tabStyle)
            {
                fontStyle = FontStyle.Bold,
                normal = { background = _texTabActive, textColor = Color.white },
                hover = { background = _texTabActive, textColor = Color.white },
            };
            _pinkBtnStyle = new GUIStyle(_tabStyle)
            {
                fontStyle = FontStyle.Bold,
                normal = { background = _texPink, textColor = Color.white },
                hover = { background = _texPink, textColor = Color.white },
            };
            _btnStyle = new GUIStyle(_tabStyle) { padding = new RectOffset(6, 6, 3, 3) };
            _btnActiveStyle = new GUIStyle(_tabActiveStyle) { padding = new RectOffset(6, 6, 3, 3) };
            _rowStyle = new GUIStyle(GUI.skin.button)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 12,
                padding = new RectOffset(8, 6, 4, 4),
                margin = new RectOffset(0, 0, 1, 1),
                normal = { background = _texCard, textColor = new Color(0.92f, 0.94f, 0.98f) },
                hover = { background = _texTab, textColor = Color.white },
            };
            _rowSelectedStyle = new GUIStyle(_rowStyle)
            {
                fontStyle = FontStyle.Bold,
                normal = { background = _texRowSel, textColor = Color.white },
                hover = { background = _texRowSel, textColor = Color.white },
            };
            _primaryBtnStyle = new GUIStyle(GUI.skin.button)
            {
                fontStyle = FontStyle.Bold,
                fontSize = 12,
                padding = new RectOffset(10, 10, 7, 7),
                normal = { background = _texPrimary, textColor = Color.white },
                hover = { background = _texPrimary, textColor = Color.white },
            };
            _modalBoxStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _texBg },
            };
            _stripeStyle = new GUIStyle { normal = { background = _texStripe } };
        }

        // ====================================================================
        // Compact Multi-Game Sidebar (matching UmaViewer / Aidoru layout)
        // ====================================================================
        public void Draw(int count, Action apply, string[] slotNames = null)
        {
            EnsureInitialized();
            EnsureStyles();
            PollBackgroundImport();

            count = Mathf.Max(1, count);
            _slot = Mathf.Clamp(_slot, 0, count - 1);

            float prevTint = StageTint;
            bool prevOutlines = Outlines;
            bool prevShadows = Shadows;

            // 1. Top Actions: Prominent "Game Data Locations..." + "Scan"
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Game Data Locations...", _modalOpen ? _btnActiveStyle : _pinkBtnStyle, GUILayout.Height(25)))
            {
                _modalGameKey = _activeGameKey;
                _modalOpen = !_modalOpen;
            }
            if (GUILayout.Button("↻ Scan", _btnStyle, GUILayout.Width(64), GUILayout.Height(25)))
                RefreshAll();
            GUILayout.EndHorizontal();

            // Active direct-import / Genshin indexing progress banner with Cancel
            if (IsImporting)
            {
                GUILayout.BeginHorizontal(GUI.skin.box);
                GUILayout.Label(_importLabel ?? "Importing character...", _sectionStyle, GUILayout.ExpandWidth(true));
                if (GUILayout.Button("Cancel", _pinkBtnStyle, GUILayout.Width(58), GUILayout.Height(20)))
                    CancelImport();
                GUILayout.EndHorizontal();
            }
            else if (IsIndexingGenshin)
            {
                GUILayout.BeginHorizontal(GUI.skin.box);
                GUILayout.Label(_genshinIndexProgress ?? "Indexing Genshin Impact blocks...", _sectionStyle, GUILayout.ExpandWidth(true));
                if (GUILayout.Button("Cancel", _pinkBtnStyle, GUILayout.Width(58), GUILayout.Height(20)))
                    CancelGenshinIndex();
                GUILayout.EndHorizontal();
            }

            // 2. Always-visible 2-row Multi-Game Selector Tabs with live counts
            // Row 1: Uma | CGSS | HSR | WuWa
            GUILayout.BeginHorizontal();
            for (int i = 0; i < 4; i++) DrawGameTabButton(Games[i]);
            GUILayout.EndHorizontal();
            // Row 2: SP | ZZZ | GI | Custom
            GUILayout.BeginHorizontal();
            for (int i = 4; i < Games.Length; i++) DrawGameTabButton(Games[i]);
            GUILayout.EndHorizontal();

            // 3. Compact Horizontal Slot Strip (Slot 1..N with dot indicator when assigned)
            GUILayout.BeginHorizontal();
            for (int i = 0; i < count; i++)
            {
                var p = Get(i);
                bool hasCustom = p != null;
                string nativeName = slotNames != null && i < slotNames.Length && !string.IsNullOrEmpty(slotNames[i])
                    ? slotNames[i] : $"Slot {i + 1}";
                string shortLbl = $"{i + 1}" + (hasCustom ? "•" : "");
                nativeName = NativeSlotName(i, nativeName);
                string tip = hasCustom ? $"Slot {i + 1} ({nativeName}): [{p.GameTag}] {p.ShortLabel}" : $"Slot {i + 1}: {nativeName}";
                var st = i == _slot ? _btnActiveStyle : (hasCustom ? _pinkBtnStyle : _btnStyle);
                if (GUILayout.Button(new GUIContent(shortLbl, tip), st, GUILayout.Height(23)))
                    _slot = i;
            }
            GUILayout.EndHorizontal();

            // 4. Active Slot Summary Line + Clear one / Clear all
            var currentPick = Get(_slot);
            string curNative = slotNames != null && _slot < slotNames.Length && !string.IsNullOrEmpty(slotNames[_slot])
                ? slotNames[_slot] : $"Dancer {_slot + 1}";
            string summary = currentPick != null
                ? $"Slot {_slot + 1}: [{currentPick.GameTag}] {currentPick.ShortLabel}"
                : $"Slot {_slot + 1}: {NativeSlotName(_slot, curNative)}";
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(summary, summary), _sectionStyle, GUILayout.ExpandWidth(true));
            if (currentPick != null && GUILayout.Button("×", _btnStyle, GUILayout.Width(24), GUILayout.Height(21)))
                SetImported(_slot, null);
            if (_slots.Count > 0 && GUILayout.Button("Clear", _btnStyle, GUILayout.Width(46), GUILayout.Height(21)))
                ClearImported();
            GUILayout.EndHorizontal();

            // 5. Compact Visual & Motion Controls Row
            GUILayout.BeginHorizontal();
            LipSync = GUILayout.Toggle(LipSync, "Face/Lip");
            Physics = GUILayout.Toggle(Physics, "Physics");
            Outlines = GUILayout.Toggle(Outlines, "Outline");
            Shadows = GUILayout.Toggle(Shadows, "Shade");
            Flat = GUILayout.Toggle(Flat, "Unlit");
            int tintPct = Mathf.RoundToInt(StageTint * 100f);
            if (GUILayout.Button(new GUIContent($"Tint {tintPct}%", "Click to cycle Stage Light Blend (0% / 25% / 55% / 75% / 100%)"),
                    _btnStyle, GUILayout.Width(66), GUILayout.Height(20)))
            {
                StageTint = StageTint < 0.12f ? 0.25f
                    : StageTint < 0.40f ? 0.55f
                    : StageTint < 0.65f ? 0.75f
                    : StageTint < 0.90f ? 1.00f : 0.00f;
            }
            GUILayout.EndHorizontal();

            if (Mathf.Abs(prevTint - StageTint) > 0.001f || prevOutlines != Outlines || prevShadows != Shadows)
                SavePreferences();

            GUILayout.Space(2);

            // 6. Active Game Character / Package Browser
            switch (_activeGameKey)
            {
                case "uma":
                    DrawGroupedBrowser("uma", count, true);
                    break;
                case "cgss" when _groupsByGame.ContainsKey("cgss"):
                    DrawGroupedBrowser("cgss", count, true);
                    break;
                case "custom":
                    DrawCustomBrowser(count);
                    break;
                default:
                    DrawModelBrowser(_activeGameKey, count);
                    break;
            }

            if (_previewPause != null && !IsImporting)
                GUILayout.Label("Portraits paused: " + _previewPause, _mutedStyle);
            else if (_previewName != null && !IsImporting)
                GUILayout.Label("Preparing portrait: " + _previewName, _mutedStyle);
            else if (!string.IsNullOrEmpty(_notice))
                GUILayout.Label(_notice, _mutedStyle);

            // 7. Bottom Play CTA
            string applyText = _slots.Count > 0
                ? $"Apply Cast & Play 3D MV ({_slots.Count} custom)"
                : "Apply formation & play 3D MV";
            if (GUILayout.Button(applyText, _primaryBtnStyle, GUILayout.Height(30)))
            {
                SavePreferences();
                _modalOpen = false;
                apply();
            }
        }

        void DrawGameTabButton(GameSpec spec)
        {
            int cnt = BadgeCount(spec.Key);
            string txt = cnt > 0 ? $"{spec.ShortLabel} {cnt}" : spec.ShortLabel;
            bool active = _activeGameKey == spec.Key;
            if (GUILayout.Button(new GUIContent(txt, spec.DisplayName), active ? _tabActiveStyle : _tabStyle, GUILayout.Height(22)) && !active)
            {
                _previewJob?.Cancel();
                _visibleMissing = null;
                _activeGameKey = spec.Key;
                _selectedCharaId = null;
                _filter = _outfitFilter = "";
                _listScroll = _outfitScroll = Vector2.zero;
            }
        }

        void AssignAndAdvance(Pick pick, int slotCount)
        {
            if (pick.NeedsImport)
            {
                StartImportAndAssign(pick, _slot, slotCount);
                return;
            }
            SetImported(_slot, pick);
            if (_slot + 1 < slotCount && Get(_slot + 1) == null) _slot++;
        }

        void DrawEmptyGamePrompt(string gameKey)
        {
            var spec = SpecFor(gameKey);
            GUILayout.Space(12);
            GUILayout.Label($"No {spec.DisplayName} models loaded yet.", _sectionStyle);
            string st = _gameStatus.TryGetValue(gameKey, out var msg) ? msg : spec.Hint;
            GUILayout.Label(st, _mutedStyle);
            GUILayout.Space(6);
            if (GUILayout.Button($"Configure {spec.DisplayName} Folders...", _btnActiveStyle, GUILayout.Height(28)))
            {
                _modalGameKey = gameKey;
                _modalOpen = true;
            }
            GUILayout.FlexibleSpace();
        }

        // Grouped Character -> Outfit browser (Uma Musume & Idolmaster CGSS) with circular Uma portraits!
        void DrawGroupedBrowser(string gameKey, int slotCount, bool hasPortraits)
        {
            if (!_groupsByGame.TryGetValue(gameKey, out var allGroups) || allGroups.Count == 0)
            {
                DrawEmptyGamePrompt(gameKey);
                return;
            }

            var currentPick = Get(_slot);

            // Level 2: Outfit list for selected character
            if (!string.IsNullOrEmpty(_selectedCharaId))
            {
                var grp = allGroups.FirstOrDefault(g => g.CharacterId == _selectedCharaId);
                if (grp != null)
                {
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("◀ Back", _btnStyle, GUILayout.Width(58), GUILayout.Height(26)))
                    {
                        _selectedCharaId = null;
                        _outfitFilter = "";
                    }
                    if (hasPortraits) DrawPortrait(grp.CharacterId, gameKey == "cgss" ? PortraitKind.Cgss : PortraitKind.Uma, 26);
                    GUILayout.Label($"[{grp.CharacterId}] {grp.CharacterName} ({grp.Outfits.Count})", _titleStyle);
                    GUILayout.EndHorizontal();

                    GUILayout.BeginHorizontal();
                    if (gameKey == "uma")
                    {
                        if (GUILayout.Button($"Ready ({grp.ReadyCount})", _umaCachedOnly ? _tabActiveStyle : _tabStyle, GUILayout.Width(76)))
                            _umaCachedOnly = true;
                        if (GUILayout.Button($"All ({grp.Outfits.Count})", !_umaCachedOnly ? _tabActiveStyle : _tabStyle, GUILayout.Width(64)))
                            _umaCachedOnly = false;
                    }
                    _outfitFilter = GUILayout.TextField(_outfitFilter, GUILayout.ExpandWidth(true));
                    if (!string.IsNullOrEmpty(_outfitFilter) && GUILayout.Button("×", _btnStyle, GUILayout.Width(24))) _outfitFilter = "";
                    GUILayout.EndHorizontal();

                    _outfitScroll = GUILayout.BeginScrollView(_outfitScroll, GUILayout.ExpandHeight(true));
                    int shown = 0;
                    foreach (var o in grp.Outfits)
                    {
                        if (gameKey == "uma" && _umaCachedOnly && !o.Available) continue;
                        if (!string.IsNullOrEmpty(_outfitFilter) &&
                            (o.DressName == null || o.DressName.IndexOf(_outfitFilter, StringComparison.OrdinalIgnoreCase) < 0) &&
                            (o.DressId == null || o.DressId.IndexOf(_outfitFilter, StringComparison.OrdinalIgnoreCase) < 0))
                            continue;
                        shown++;
                        bool sel = currentPick != null && currentPick.GameKey == gameKey && currentPick.Key == o.Key;
                        bool prevEn = GUI.enabled;
                        GUI.enabled = prevEn && o.Available;
                        string lbl = o.Available
                            ? $"[{o.DressId}] {o.DressName}"
                            : $"[Not cached] [{o.DressId}] {o.DressName}";
                        if (GUILayout.Button(new GUIContent(lbl, o.Label), sel ? _rowSelectedStyle : _rowStyle, GUILayout.Height(26)))
                            AssignAndAdvance(o, slotCount);
                        GUI.enabled = prevEn;
                    }
                    if (shown == 0)
                        GUILayout.Label("No outfits match filter.", _mutedStyle);
                    GUILayout.EndScrollView();
                    return;
                }
                _selectedCharaId = null;
            }

            // Level 1: Character list with search + icons
            GUILayout.BeginHorizontal();
            _filter = GUILayout.TextField(_filter, GUILayout.ExpandWidth(true));
            if (!string.IsNullOrEmpty(_filter) && GUILayout.Button("×", _btnStyle, GUILayout.Width(24))) _filter = "";
            if (gameKey == "uma")
                _umaCachedOnly = GUILayout.Toggle(_umaCachedOnly, "Ready", GUILayout.Width(58));
            GUILayout.EndHorizontal();

            _listScroll = GUILayout.BeginScrollView(_listScroll, GUILayout.ExpandHeight(true));
            int countShown = 0;
            foreach (var g in allGroups)
            {
                if (gameKey == "uma" && _umaCachedOnly && g.ReadyCount == 0) continue;
                if (!string.IsNullOrEmpty(_filter) &&
                    g.CharacterName.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    g.CharacterId.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                bool activeChara = currentPick != null && currentPick.GameKey == gameKey && currentPick.CharacterId == g.CharacterId;
                int outfitCnt = gameKey == "uma" && _umaCachedOnly ? g.ReadyCount : g.Outfits.Count;
                string label = $"[{g.CharacterId}] {g.CharacterName}  ({outfitCnt})";

                GUILayout.BeginHorizontal(countShown % 2 == 1 && !activeChara ? _stripeStyle : GUIStyle.none);
                if (hasPortraits) DrawPortrait(g.CharacterId, gameKey == "cgss" ? PortraitKind.Cgss : PortraitKind.Uma);
                if (GUILayout.Button(new GUIContent(label, label), activeChara ? _rowSelectedStyle : _rowStyle,
                        GUILayout.Height(hasPortraits ? 32 : 26), GUILayout.ExpandWidth(true)))
                {
                    _selectedCharaId = g.CharacterId;
                    _outfitFilter = "";
                    _outfitScroll = Vector2.zero;
                }
                GUILayout.EndHorizontal();
                countShown++;
            }
            if (countShown == 0)
            {
                if (gameKey == "uma" && _umaCachedOnly && string.IsNullOrEmpty(_filter))
                {
                    string st = _gameStatus.TryGetValue(gameKey, out var s) ? s : "No ready Uma characters found.";
                    GUILayout.Space(6);
                    GUILayout.Label("No ready Uma characters found.", _sectionStyle);
                    GUILayout.Label(st, _mutedStyle);
                    GUILayout.Space(6);
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("Load Uma Keys / Folders...", _btnActiveStyle, GUILayout.Height(26)))
                    {
                        _modalGameKey = "uma";
                        _modalOpen = true;
                    }
                    if (GUILayout.Button("Show All", _btnStyle, GUILayout.Width(76), GUILayout.Height(26)))
                        _umaCachedOnly = false;
                    GUILayout.EndHorizontal();
                }
                else
                {
                    GUILayout.Label("No characters match search.", _mutedStyle);
                }
            }
            GUILayout.EndScrollView();
        }

        // Grouped character browser with "Variants (N)" drill-down for GMDL games (HSR, WuWa, SP, ZZZ, GI)
        // and flat fallback for exported CGSS .glb folders.
        void DrawModelBrowser(string gameKey, int slotCount)
        {
            if (!_byGame.TryGetValue(gameKey, out var list) || list.Count == 0)
            {
                DrawEmptyGamePrompt(gameKey);
                return;
            }

            var currentPick = Get(_slot);
            bool PickMatches(Pick a, Pick b) => a != null && b != null &&
                ((!string.IsNullOrEmpty(a.Root) && a.Root == b.Root && a.Key == b.Key) ||
                 (!string.IsNullOrEmpty(a.CatalogId) && a.CatalogId == b.CatalogId));

            // Grouped view for GMDL games (UmaViewer parity: 1-click primary variant + "Variants" button).
            if (_groupsByGame.TryGetValue(gameKey, out var allGroups) && allGroups.Count > 0)
            {
                // Level 2: Variant list for selected character
                if (!string.IsNullOrEmpty(_selectedCharaId))
                {
                    var grp = allGroups.FirstOrDefault(g => string.Equals(g.CharacterId, _selectedCharaId, StringComparison.OrdinalIgnoreCase));
                    if (grp != null)
                    {
                        GUILayout.BeginHorizontal();
                        if (GUILayout.Button("◀ Back", _btnStyle, GUILayout.Width(58), GUILayout.Height(26)))
                        {
                            _selectedCharaId = null;
                            _outfitFilter = "";
                        }
                        GUILayout.Label($"{grp.CharacterName} — Variants ({grp.Outfits.Count})", _titleStyle);
                        GUILayout.EndHorizontal();

                        GUILayout.BeginHorizontal();
                        _outfitFilter = GUILayout.TextField(_outfitFilter, GUILayout.ExpandWidth(true));
                        if (!string.IsNullOrEmpty(_outfitFilter) && GUILayout.Button("×", _btnStyle, GUILayout.Width(24))) _outfitFilter = "";
                        GUILayout.EndHorizontal();

                        _outfitScroll = GUILayout.BeginScrollView(_outfitScroll, GUILayout.ExpandHeight(true));
                        int shownVar = 0;
                        foreach (var item in grp.Outfits)
                        {
                            string vLabel = string.IsNullOrEmpty(item.VariantName) ? item.ShortLabel : item.VariantName;
                            if (!string.IsNullOrEmpty(_outfitFilter) &&
                                vLabel.IndexOf(_outfitFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                                (item.CatalogId == null || item.CatalogId.IndexOf(_outfitFilter, StringComparison.OrdinalIgnoreCase) < 0) &&
                                (item.CharacterId == null || item.CharacterId.IndexOf(_outfitFilter, StringComparison.OrdinalIgnoreCase) < 0))
                                continue;

                            bool sel = PickMatches(item, currentPick);
                            string rowText = item.NeedsImport ? $"↓ {vLabel}" : vLabel;
                            if (!string.IsNullOrEmpty(item.CharacterId) && item.NeedsImport)
                                rowText += $"  [{item.CharacterId}]";
                            string tip = item.NeedsImport
                                ? $"Click to extract directly from {SpecFor(gameKey).DisplayName} install\nID: {item.CatalogId}"
                                : $"{item.Label}\n{item.Root}/{item.Key}";
                            GUILayout.BeginHorizontal(shownVar % 2 == 1 && !sel ? _stripeStyle : GUIStyle.none);
                            DrawCharacterPortrait(grp, item);
                            if (GUILayout.Button(new GUIContent(rowText, tip),
                                    sel ? _rowSelectedStyle : _rowStyle, GUILayout.Height(32), GUILayout.ExpandWidth(true)))
                                AssignAndAdvance(item, slotCount);
                            GUILayout.EndHorizontal();
                            shownVar++;
                        }
                        if (shownVar == 0)
                            GUILayout.Label("No variants match filter.", _mutedStyle);
                        GUILayout.EndScrollView();
                        return;
                    }
                    _selectedCharaId = null;
                }

                // Level 1: Grouped character list with inline "Variants" button when a character has >1 model
                GUILayout.BeginHorizontal();
                _filter = GUILayout.TextField(_filter, GUILayout.ExpandWidth(true));
                if (!string.IsNullOrEmpty(_filter) && GUILayout.Button("×", _btnStyle, GUILayout.Width(24))) _filter = "";
                GUILayout.EndHorizontal();

                const int rowH = 32;

                _listScroll = GUILayout.BeginScrollView(_listScroll, GUILayout.ExpandHeight(true));
                int shownGrp = 0;
                foreach (var grp in allGroups)
                {
                    if (!string.IsNullOrEmpty(_filter))
                    {
                        bool match = grp.CharacterName.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            grp.Outfits.Any(o =>
                                (o.VariantName != null && o.VariantName.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                (o.CatalogId != null && o.CatalogId.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0) ||
                                (o.CharacterId != null && o.CharacterId.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0));
                        if (!match) continue;
                    }

                    var primary = grp.Outfits[0];
                    bool sel = grp.Outfits.Any(o => PickMatches(o, currentPick));
                    string rowText = primary.NeedsImport ? $"↓ {grp.CharacterName}" : grp.CharacterName;
                    string tip = primary.NeedsImport
                        ? $"Click to extract default model from {SpecFor(gameKey).DisplayName}\nID: {primary.CatalogId}"
                        : $"{primary.Label}\n{primary.Root}/{primary.Key}";
                    if (grp.Outfits.Count > 1)
                        tip += $"\n({grp.Outfits.Count} variants available — click Variants to choose)";

                    GUILayout.BeginHorizontal(shownGrp % 2 == 1 && !sel ? _stripeStyle : GUIStyle.none);
                    DrawCharacterPortrait(grp);
                    if (GUILayout.Button(new GUIContent(rowText, tip),
                            sel ? _rowSelectedStyle : _rowStyle, GUILayout.Height(rowH), GUILayout.ExpandWidth(true)))
                    {
                        AssignAndAdvance(primary, slotCount);
                    }
                    if (grp.Outfits.Count > 1)
                    {
                        if (GUILayout.Button(new GUIContent($"Variants ({grp.Outfits.Count})", $"Browse all {grp.Outfits.Count} models for {grp.CharacterName}"),
                                _btnStyle, GUILayout.Width(86), GUILayout.Height(rowH)))
                        {
                            _selectedCharaId = grp.CharacterId;
                            _outfitFilter = "";
                            _outfitScroll = Vector2.zero;
                        }
                    }
                    GUILayout.EndHorizontal();
                    shownGrp++;
                }
                if (shownGrp == 0)
                    GUILayout.Label("No characters match search.", _mutedStyle);
                GUILayout.EndScrollView();
                return;
            }

            // Flat fallback (e.g. exported CGSS .glb folder)
            GUILayout.BeginHorizontal();
            _filter = GUILayout.TextField(_filter, GUILayout.ExpandWidth(true));
            if (!string.IsNullOrEmpty(_filter) && GUILayout.Button("×", _btnStyle, GUILayout.Width(24))) _filter = "";
            GUILayout.EndHorizontal();

            bool anyPortrait = list.Any(p => !string.IsNullOrEmpty(p.PortraitPath));
            _listScroll = GUILayout.BeginScrollView(_listScroll, GUILayout.ExpandHeight(true));
            int shown = 0;
            foreach (var item in list)
            {
                if (!string.IsNullOrEmpty(_filter) &&
                    item.ShortLabel.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    item.Label.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    item.Key.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    (item.CatalogId == null || item.CatalogId.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0))
                    continue;

                bool sel = PickMatches(item, currentPick);
                string rowText = item.NeedsImport ? $"↓ {item.ShortLabel}" : item.ShortLabel;
                string tip = item.NeedsImport
                    ? $"Click to extract directly from {SpecFor(gameKey).DisplayName} install\nID: {item.CatalogId}"
                    : $"{item.Label}\n{item.Root}/{item.Key}";
                GUILayout.BeginHorizontal(shown % 2 == 1 && !sel ? _stripeStyle : GUIStyle.none);
                if (anyPortrait) DrawPortrait(item.PortraitPath, PortraitKind.File);
                if (GUILayout.Button(new GUIContent(rowText, tip),
                        sel ? _rowSelectedStyle : _rowStyle, GUILayout.Height(anyPortrait ? 32 : 26), GUILayout.ExpandWidth(true)))
                {
                    AssignAndAdvance(item, slotCount);
                }
                GUILayout.EndHorizontal();
                shown++;
            }
            if (shown == 0)
                GUILayout.Label("No models match search.", _mutedStyle);
            GUILayout.EndScrollView();
        }

        // Custom / loose folder browser with sub-game tag filter pills
        void DrawCustomBrowser(int slotCount)
        {
            if (!_byGame.TryGetValue("custom", out var list) || list.Count == 0)
            {
                DrawEmptyGamePrompt("custom");
                return;
            }

            var tags = new[] { "ALL" }.Concat(list.Select(p => p.GameTag).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t)).ToArray();
            if (tags.Length > 2)
            {
                GUILayout.BeginHorizontal();
                foreach (var tag in tags)
                {
                    if (GUILayout.Button(tag, _customTagFilter == tag ? _tabActiveStyle : _tabStyle, GUILayout.Height(21)))
                        _customTagFilter = tag;
                }
                GUILayout.EndHorizontal();
            }

            GUILayout.BeginHorizontal();
            _filter = GUILayout.TextField(_filter, GUILayout.ExpandWidth(true));
            if (!string.IsNullOrEmpty(_filter) && GUILayout.Button("×", _btnStyle, GUILayout.Width(24))) _filter = "";
            GUILayout.EndHorizontal();

            var currentPick = Get(_slot);
            _listScroll = GUILayout.BeginScrollView(_listScroll, GUILayout.ExpandHeight(true));
            int shown = 0;
            foreach (var item in list)
            {
                if (_customTagFilter != "ALL" && !string.Equals(item.GameTag, _customTagFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrEmpty(_filter) &&
                    item.Label.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    item.Key.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                bool sel = currentPick != null && currentPick.Root == item.Root && currentPick.Key == item.Key;
                if (GUILayout.Button(new GUIContent($"[{item.GameTag}] {item.ShortLabel}", item.Root + "/" + item.Key),
                        sel ? _rowSelectedStyle : _rowStyle, GUILayout.Height(26)))
                    AssignAndAdvance(item, slotCount);
                shown++;
            }
            if (shown == 0)
                GUILayout.Label("No custom models match search.", _mutedStyle);
            GUILayout.EndScrollView();
        }

        // ====================================================================
        // Centered UmaViewer-Style "Custom Game Data — Per-Game Locations" Modal
        // ====================================================================
        public void DrawModal()
        {
            if (!_modalOpen) return;
            EnsureInitialized();
            EnsureStyles();
            PollBackgroundImport();

            // Dimmed backdrop covering the entire viewport (also blocks clicks to panels behind modal)
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _texBackdrop);
            GUI.Box(new Rect(0, 0, Screen.width, Screen.height), GUIContent.none, GUIStyle.none);

            float mw = Mathf.Min(760f, Screen.width - 36f);
            float mh = Mathf.Min(540f, Screen.height - 56f);
            var modal = new Rect((Screen.width - mw) * 0.5f, (Screen.height - mh) * 0.5f, mw, mh);

            GUILayout.BeginArea(modal, _modalBoxStyle);
            GUILayout.Space(6);

            // Header
            GUILayout.BeginHorizontal();
            GUILayout.Space(10);
            GUILayout.Label("Custom Game Data — Per-Game Locations", _titleStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Sync All from Config.json", _btnStyle, GUILayout.Width(176), GUILayout.Height(24)))
            {
                string picked = WinFolderPicker.PickFile("Select UmaViewer Config.json", "JSON (*.json)\0*.json\0All Files\0*.*\0\0", _umaConfigInput, "Config.json");
                if (!string.IsNullOrEmpty(picked)) SyncAllFromConfigJson(picked);
            }
            if (GUILayout.Button("✕ Close", _btnActiveStyle, GUILayout.Width(72), GUILayout.Height(24)))
                _modalOpen = false;
            GUILayout.Space(8);
            GUILayout.EndHorizontal();

            GUILayout.Space(6);

            // Split body: Left Game Selector Column + Right Selected Game Fields
            GUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));
            GUILayout.Space(8);

            // Left column: All Games list with live badges
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(210), GUILayout.ExpandHeight(true));
            GUILayout.Label("Select Game", _sectionStyle);
            GUILayout.Space(4);
            foreach (var g in Games)
            {
                bool sel = _modalGameKey == g.Key;
                int cnt = BadgeCount(g.Key);
                string badge = cnt > 0
                    ? (g.Key == "uma" ? $"{cnt} chars" : g.Key == "cgss" ? $"{cnt} idols" : $"{cnt} ready")
                    : "Setup";
                string btnTxt = $"{g.DisplayName}\n{badge}";
                if (GUILayout.Button(btnTxt, sel ? _rowSelectedStyle : _rowStyle, GUILayout.Height(40)))
                    _modalGameKey = g.Key;
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();

            GUILayout.Space(8);

            // Right column: Dedicated folder fields for selected game
            var spec = SpecFor(_modalGameKey);
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            GUILayout.Label(spec.DisplayName, _titleStyle);
            GUILayout.Label(spec.Hint + " Full-size models only; chibi models are unsupported.", _mutedStyle);
            GUILayout.Space(6);

            // Data Folder Field
            string curData = _dataPaths.TryGetValue(spec.Key, out var d) ? d : "";
            GUILayout.Label(spec.DataLabel, _sectionStyle);
            GUILayout.BeginHorizontal();
            string nextData = GUILayout.TextField(curData, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Browse...", _btnStyle, GUILayout.Width(72)))
            {
                string picked = WinFolderPicker.PickFolder($"Select {spec.DisplayName} Folder", curData);
                if (!string.IsNullOrEmpty(picked)) nextData = picked;
            }
            if (GUILayout.Button("×", _btnStyle, GUILayout.Width(26))) nextData = "";
            GUILayout.EndHorizontal();
            _dataPaths[spec.Key] = nextData;

            // Optional Assets / Cache Folder Field
            if (spec.ShowAssetField)
            {
                GUILayout.Space(6);
                string curAssets = _assetPaths.TryGetValue(spec.Key, out var a) ? a : "";
                GUILayout.Label(spec.AssetLabel, _sectionStyle);
                GUILayout.BeginHorizontal();
                string nextAssets = GUILayout.TextField(curAssets, GUILayout.ExpandWidth(true));
                if (GUILayout.Button("Browse...", _btnStyle, GUILayout.Width(72)))
                {
                    string picked = WinFolderPicker.PickFolder($"Select {spec.DisplayName} Assets Folder", curAssets);
                    if (!string.IsNullOrEmpty(picked)) nextAssets = picked;
                }
                if (GUILayout.Button("×", _btnStyle, GUILayout.Width(26))) nextAssets = "";
                GUILayout.EndHorizontal();
                _assetPaths[spec.Key] = nextAssets;
            }

            // Uma optional in-memory encryption key loader (never written to PlayerPrefs or disk)
            if (spec.Key == "uma")
            {
                GUILayout.Space(8);
                GUILayout.BeginHorizontal();
                GUILayout.Label("UmaViewer Config.json (optional — memory-only session keys)", _sectionStyle);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(_showHexKeys ? "Hide Hex" : "Hex Keys", _showHexKeys ? _tabActiveStyle : _btnStyle, GUILayout.Width(74)))
                    _showHexKeys = !_showHexKeys;
                GUILayout.EndHorizontal();

                GUILayout.BeginHorizontal();
                _umaConfigInput = GUILayout.TextField(_umaConfigInput, GUILayout.ExpandWidth(true));
                if (GUILayout.Button("Browse...", _btnStyle, GUILayout.Width(72)))
                {
                    string picked = WinFolderPicker.PickFile("Select UmaViewer Config.json", "JSON (*.json)\0*.json\0All Files\0*.*\0\0", _umaConfigInput, "Config.json");
                    if (!string.IsNullOrEmpty(picked)) _umaConfigInput = picked;
                }
                if (GUILayout.Button("Load Keys", _btnStyle, GUILayout.Width(76)))
                {
                    try
                    {
                        _gameStatus[spec.Key] = UmaInstall.LoadSessionKeysFromConfig(_umaConfigInput);
                        RefreshGame(spec);
                    }
                    catch (Exception ex) { _gameStatus[spec.Key] = "Config.json error: " + ex.Message; }
                }
                GUILayout.EndHorizontal();
                var activeKeys = UmaInstall.ResolveKeys();
                string keySummary = activeKeys != null && (activeKeys.HasDbKey || activeKeys.HasAbKey)
                    ? $"{activeKeys.Source} (DB:{activeKeys.HasDbKey}, AB:{activeKeys.HasAbKey})"
                    : "none";
                GUILayout.Label($"Keys in memory: {keySummary} (never saved to disk)", _mutedStyle);

                if (_showHexKeys)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("DBBase:", _mutedStyle, GUILayout.Width(52));
                    _umaBaseHex = GUILayout.TextField(_umaBaseHex, GUILayout.ExpandWidth(true));
                    GUILayout.Label("DBKey:", _mutedStyle, GUILayout.Width(46));
                    _umaDbHex = GUILayout.TextField(_umaDbHex, GUILayout.ExpandWidth(true));
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("ABKey:", _mutedStyle, GUILayout.Width(52));
                    _umaAbHex = GUILayout.TextField(_umaAbHex, GUILayout.ExpandWidth(true));
                    if (GUILayout.Button("Apply Hex", _btnStyle, GUILayout.Width(76)))
                    {
                        try
                        {
                            UmaInstall.SetSessionKeysHex(_umaBaseHex, _umaDbHex, _umaAbHex);
                            _umaBaseHex = _umaDbHex = _umaAbHex = "";
                            RefreshGame(spec);
                        }
                        catch (Exception ex) { _gameStatus[spec.Key] = "Key error: " + ex.Message; }
                    }
                    GUILayout.EndHorizontal();
                }
            }

            GUILayout.Space(10);
            if (GUILayout.Button($"Save & Load {spec.DisplayName} Models", _btnActiveStyle, GUILayout.Height(30)))
            {
                ClearPortraitCache();
                RefreshGame(spec);
                SavePreferences(spec.Key);
                _previewJob?.Cancel();
                _visibleMissing = null;
                _activeGameKey = spec.Key;
                _selectedCharaId = null;
                _filter = _outfitFilter = "";
                _listScroll = _outfitScroll = Vector2.zero;
                _notice = _gameStatus[spec.Key];
            }

            GUILayout.FlexibleSpace();

            // Live status card at bottom of right pane
            GUILayout.BeginVertical(GUI.skin.box);
            string statusText = _gameStatus.TryGetValue(spec.Key, out var st) ? st : "Not configured";
            GUILayout.BeginHorizontal();
            GUILayout.Label("Status", _sectionStyle, GUILayout.ExpandWidth(true));
            if (spec.Key == "genshin" && IsIndexingGenshin && GUILayout.Button("Cancel Indexing", _pinkBtnStyle, GUILayout.Width(110), GUILayout.Height(20)))
                CancelGenshinIndex();
            GUILayout.EndHorizontal();
            GUILayout.Label(statusText, _mutedStyle);
            GUILayout.EndVertical();

            GUILayout.EndVertical();
            GUILayout.Space(8);
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
            GUILayout.EndArea();
        }
    }
}
