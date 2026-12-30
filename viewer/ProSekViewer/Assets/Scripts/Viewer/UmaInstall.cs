using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Gallop;
using ProSek.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace ProSek.Viewer
{
    // Direct read-only Uma Musume Windows installation loader (matching UmaViewer's meta + dat
    // + AssetHolder + FaceDrivenKeyTarget + CySpringDataContainer flow).
    // Encryption keys are NEVER hardcoded and NEVER persisted to disk or PlayerPrefs.
    internal sealed class UmaInstall : MonoBehaviour
    {
        const string Master = "master/master.mdb";
        const string Parts = "3d/chara/";
        const int CipherChaCha20 = 3;

        // ---- Memory-only key material (never saved to PlayerPrefs or repo) ----
        internal sealed class KeyRing
        {
            public byte[] DbBaseKey;
            public byte[] DbKey;
            public byte[] GlobalDbKey;
            public byte[] AbKey;
            public string Source;
            public bool HasDbKey => DbBaseKey != null && DbBaseKey.Length >= 13 &&
                                    ((DbKey != null && DbKey.Length > 0) || (GlobalDbKey != null && GlobalDbKey.Length > 0));
            public bool HasAbKey => AbKey != null && AbKey.Length > 0;
        }

        static KeyRing _sessionKeys;

        internal static void ClearSessionKeys() => _sessionKeys = null;

        internal static bool HasSessionKeys => _sessionKeys != null && (_sessionKeys.HasDbKey || _sessionKeys.HasAbKey);

        internal static void SetSessionKeysHex(string dbBaseHex, string dbKeyHex, string abKeyHex, string globalDbKeyHex = null)
        {
            var ring = new KeyRing
            {
                DbBaseKey = ParseHexOrNull(dbBaseHex),
                DbKey = ParseHexOrNull(dbKeyHex),
                GlobalDbKey = ParseHexOrNull(globalDbKeyHex),
                AbKey = ParseHexOrNull(abKeyHex),
                Source = "session memory",
            };
            if (!ring.HasDbKey && !ring.HasAbKey)
                throw new InvalidDataException("Provide valid hex values for DBBaseKey, DBKey, and ABKey.");
            _sessionKeys = ring;
        }

        internal static string LoadSessionKeysFromConfig(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
                throw new FileNotFoundException("Uma Config.json not found: " + configPath);
            var ring = TryReadConfigJson(configPath);
            if (ring == null || (!ring.HasDbKey && !ring.HasAbKey))
                throw new InvalidDataException("Config.json does not contain readable DBBaseKeyText / DBKeyText / ABKeyText.");
            _sessionKeys = ring;
            return $"Loaded Uma keys into memory from {Path.GetFileName(configPath)} (not saved)";
        }

        internal static KeyRing ResolveKeys()
        {
            if (_sessionKeys != null && (_sessionKeys.HasDbKey || _sessionKeys.HasAbKey))
                return _sessionKeys;

            // 1. Environment variables (memory-only)
            var envRing = new KeyRing
            {
                DbBaseKey = ParseHexOrNull(Environment.GetEnvironmentVariable("UMA_DB_BASE_KEY_HEX")),
                DbKey = ParseHexOrNull(Environment.GetEnvironmentVariable("UMA_DB_KEY_HEX")),
                GlobalDbKey = ParseHexOrNull(Environment.GetEnvironmentVariable("UMA_GLOBAL_DB_KEY_HEX")),
                AbKey = ParseHexOrNull(Environment.GetEnvironmentVariable("UMA_AB_KEY_HEX")),
                Source = "environment",
            };
            if (envRing.HasDbKey || envRing.HasAbKey) return envRing;

            // 2. UMA_CONFIG_PATH environment variable (external local Config.json)
            string cfgEnv = Environment.GetEnvironmentVariable("UMA_CONFIG_PATH");
            if (!string.IsNullOrWhiteSpace(cfgEnv) && File.Exists(cfgEnv))
            {
                var cfgRing = TryReadConfigJson(cfgEnv);
                if (cfgRing != null && (cfgRing.HasDbKey || cfgRing.HasAbKey)) return cfgRing;
            }

            // 3. Local gitignored .env beside the repo root (read-only)
            string repo = PjskStore.FindRepoRoot();
            if (!string.IsNullOrEmpty(repo))
            {
                string envFile = Path.Combine(repo, ".env");
                if (File.Exists(envFile))
                {
                    var map = ReadDotEnv(envFile);
                    var dotRing = new KeyRing
                    {
                        DbBaseKey = ParseHexOrNull(GetDict(map, "UMA_DB_BASE_KEY_HEX")),
                        DbKey = ParseHexOrNull(GetDict(map, "UMA_DB_KEY_HEX")),
                        GlobalDbKey = ParseHexOrNull(GetDict(map, "UMA_GLOBAL_DB_KEY_HEX")),
                        AbKey = ParseHexOrNull(GetDict(map, "UMA_AB_KEY_HEX")),
                        Source = ".env",
                    };
                    if (dotRing.HasDbKey || dotRing.HasAbKey) return dotRing;

                    string cfgFromEnv = GetDict(map, "UMA_CONFIG_PATH");
                    if (!string.IsNullOrWhiteSpace(cfgFromEnv) && File.Exists(cfgFromEnv))
                    {
                        var cfgRing = TryReadConfigJson(cfgFromEnv);
                        if (cfgRing != null && (cfgRing.HasDbKey || cfgRing.HasAbKey)) return cfgRing;
                    }
                }
            }

            return null;
        }

        static string GetDict(Dictionary<string, string> map, string key) =>
            map != null && map.TryGetValue(key, out string v) ? v : null;

        static Dictionary<string, string> ReadDotEnv(string path)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim().Trim('"', '\'');
                map[k] = v;
            }
            return map;
        }

        static KeyRing TryReadConfigJson(string path)
        {
            string text = File.ReadAllText(path, Encoding.UTF8);
            string Extract(string field)
            {
                var m = Regex.Match(text, $"\"{field}\"\\s*:\\s*\"([^\"]*)\"");
                return m.Success ? m.Groups[1].Value : null;
            }
            return new KeyRing
            {
                DbBaseKey = ParseHexOrNull(Extract("DBBaseKeyText")),
                DbKey = ParseHexOrNull(Extract("DBKeyText")),
                GlobalDbKey = ParseHexOrNull(Extract("GlobalDBKeyText")),
                AbKey = ParseHexOrNull(Extract("ABKeyText")),
                Source = Path.GetFileName(path),
            };
        }

        static byte[] ParseHexOrNull(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var clean = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsWhiteSpace(c) || c == '-' || c == ':') continue;
                clean.Append(c);
            }
            string hex = clean.ToString();
            if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex.Substring(2);
            if (hex.Length == 0 || (hex.Length & 1) != 0) return null;
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                if (!byte.TryParse(hex.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out bytes[i]))
                    return null;
            }
            return bytes;
        }

        static byte[] DeriveFinalDbKey(byte[] dbKey, byte[] dbBaseKey)
        {
            if (dbKey == null || dbKey.Length == 0 || dbBaseKey == null || dbBaseKey.Length < 13)
                return null;
            var result = new byte[dbKey.Length];
            for (int i = 0; i < dbKey.Length; i++)
                result[i] = (byte)(dbKey[i] ^ dbBaseKey[i % 13]);
            return result;
        }

        static byte[] DeriveBundleXorKey(byte[] abBaseKey, long entryKey)
        {
            if (abBaseKey == null || abBaseKey.Length == 0)
                throw new InvalidDataException("Encrypted Uma bundle requires ABKey in memory (UMA_AB_KEY_HEX or Config.json).");
            byte[] keyBytes = BitConverter.GetBytes(entryKey);
            if (!BitConverter.IsLittleEndian) Array.Reverse(keyBytes);
            int baseLen = abBaseKey.Length;
            var expanded = new byte[baseLen * 8];
            for (int i = 0; i < baseLen; i++)
            {
                byte b = abBaseKey[i];
                int off = i << 3;
                for (int j = 0; j < 8; j++) expanded[off + j] = (byte)(b ^ keyBytes[j]);
            }
            return expanded;
        }

        sealed class UmaXorStream : FileStream
        {
            const int HeaderSize = 256;
            readonly byte[] _keys;

            public UmaXorStream(string path, byte[] keys)
                : base(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
            {
                _keys = keys;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                long start = Position;
                int read = base.Read(buffer, offset, count);
                int klen = _keys.Length;
                for (long i = start < HeaderSize ? HeaderSize - start : 0; i < read; i++)
                    buffer[offset + i] ^= _keys[(start + i) % klen];
                return read;
            }
        }

        // ---- Installation root detection ----
        internal static string FindRoot(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
            bool Matches(string dir) => File.Exists(Path.Combine(dir, Master)) && Directory.Exists(Path.Combine(dir, "dat"));
            if (Matches(folder)) return folder;
            string persistent = Path.Combine(folder, "Persistent");
            if (Matches(persistent)) return persistent;
            foreach (string data in Directory.EnumerateDirectories(folder, "*_Data"))
            {
                persistent = Path.Combine(data, "Persistent");
                if (Matches(persistent)) return persistent;
            }
            return null;
        }

        static bool PlainSqlite(string file)
        {
            if (!File.Exists(file)) return false;
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var header = new byte[16];
            return stream.Read(header, 0, 16) == 16 && Encoding.ASCII.GetString(header) == "SQLite format 3\0";
        }

        // ---- Read-only SQLite wrapper supporting plain winsqlite3 + encrypted sqlite3mc_x64 ----
        internal sealed class Db : IDisposable
        {
            const CallingConvention C = CallingConvention.Cdecl;

            // Plain Windows system SQLite
            const string WinDll = "winsqlite3";
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_open_v2")] static extern int w_open(byte[] path, out IntPtr db, int flags, IntPtr vfs);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_close")] static extern int w_close(IntPtr db);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_prepare_v2")] static extern int w_prepare(IntPtr db, byte[] sql, int len, out IntPtr stmt, IntPtr tail);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_bind_text")] static extern int w_bind(IntPtr stmt, int idx, byte[] txt, int len, IntPtr dtor);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_step")] static extern int w_step(IntPtr stmt);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_column_text")] static extern IntPtr w_text(IntPtr stmt, int col);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_column_int64")] static extern long w_int64(IntPtr stmt, int col);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_column_blob")] static extern IntPtr w_blob(IntPtr stmt, int col);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_column_bytes")] static extern int w_bytes(IntPtr stmt, int col);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_finalize")] static extern int w_finalize(IntPtr stmt);
            [DllImport(WinDll, CallingConvention = C, EntryPoint = "sqlite3_errmsg")] static extern IntPtr w_errmsg(IntPtr db);

            // MultiCipher SQLite plugin (sqlite3mc_x64.dll) for encrypted Uma meta DB
            const string McDll = "sqlite3mc_x64";
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_open_v2")] static extern int m_open(byte[] path, out IntPtr db, int flags, IntPtr vfs);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_close")] static extern int m_close(IntPtr db);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3mc_config")] static extern int m_config(IntPtr db, byte[] param, int val);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_key")] static extern int m_key(IntPtr db, byte[] key, int len);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_prepare_v2")] static extern int m_prepare(IntPtr db, byte[] sql, int len, out IntPtr stmt, IntPtr tail);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_bind_text")] static extern int m_bind(IntPtr stmt, int idx, byte[] txt, int len, IntPtr dtor);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_step")] static extern int m_step(IntPtr stmt);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_column_text")] static extern IntPtr m_text(IntPtr stmt, int col);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_column_int64")] static extern long m_int64(IntPtr stmt, int col);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_finalize")] static extern int m_finalize(IntPtr stmt);
            [DllImport(McDll, CallingConvention = C, EntryPoint = "sqlite3_errmsg")] static extern IntPtr m_errmsg(IntPtr db);

            IntPtr _db;
            readonly bool _mc;
            static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value + "\0");

            public static Db OpenPlain(string path) => new Db(path, false, null);

            public static Db OpenMeta(string path, KeyRing keys)
            {
                if (PlainSqlite(path)) return new Db(path, false, null);
                if (keys == null || !keys.HasDbKey)
                    throw new InvalidDataException("Encrypted Uma meta requires DBBaseKey + DBKey in memory.");

                var candidates = new List<byte[]>();
                var jp = DeriveFinalDbKey(keys.DbKey, keys.DbBaseKey);
                if (jp != null) candidates.Add(jp);
                var gl = DeriveFinalDbKey(keys.GlobalDbKey, keys.DbBaseKey);
                if (gl != null) candidates.Add(gl);

                Exception lastErr = null;
                foreach (var finalKey in candidates)
                {
                    try { return new Db(path, true, finalKey); }
                    catch (Exception ex) { lastErr = ex; }
                }
                throw lastErr ?? new InvalidDataException("Cannot unlock encrypted Uma meta with provided keys.");
            }

            Db(string path, bool useMc, byte[] keyBytes)
            {
                _mc = useMc;
                if (!_mc)
                {
                    string uri = new Uri(Path.GetFullPath(path)).AbsoluteUri + "?mode=ro&immutable=1";
                    if (w_open(Utf8(uri), out _db, 0x01 | 0x40, IntPtr.Zero) != 0)
                    {
                        Dispose();
                        throw new IOException("Cannot open Uma " + Path.GetFileName(path));
                    }
                    return;
                }

                if (m_open(Utf8(Path.GetFullPath(path)), out _db, 0x01, IntPtr.Zero) != 0)
                {
                    Dispose();
                    throw new IOException("Cannot open encrypted Uma " + Path.GetFileName(path));
                }
                try
                {
                    m_config(_db, Utf8("cipher"), CipherChaCha20);
                    int rcKey = m_key(_db, keyBytes, keyBytes.Length);
                    if (rcKey != 0)
                        throw new InvalidDataException("Uma meta key rejected: " + ErrMsg());
                    // Validate readability immediately so wrong keys fail fast
                    foreach (var _ in Rows("SELECT count(*) FROM sqlite_master")) break;
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            string ErrMsg() => Marshal.PtrToStringUTF8(_mc ? m_errmsg(_db) : w_errmsg(_db)) ?? "SQLite error";

            public bool HasColumn(string table, string column)
            {
                foreach (var row in Rows($"PRAGMA table_info({table})"))
                    if (string.Equals(Text(row, 1), column, StringComparison.OrdinalIgnoreCase))
                        return true;
                return false;
            }

            public IEnumerable<IntPtr> Rows(string sql, string param1 = null)
            {
                int rc = _mc
                    ? m_prepare(_db, Utf8(sql), -1, out var stmt, IntPtr.Zero)
                    : w_prepare(_db, Utf8(sql), -1, out stmt, IntPtr.Zero);
                try
                {
                    if (rc == 0 && param1 != null)
                        rc = _mc
                            ? m_bind(stmt, 1, Utf8(param1), -1, new IntPtr(-1))
                            : w_bind(stmt, 1, Utf8(param1), -1, new IntPtr(-1));
                    if (rc == 0)
                        while ((rc = _mc ? m_step(stmt) : w_step(stmt)) == 100)
                            yield return stmt;
                    if (rc != 101)
                        throw new InvalidDataException("Uma SQLite: " + ErrMsg());
                }
                finally
                {
                    if (stmt != IntPtr.Zero)
                    {
                        if (_mc) m_finalize(stmt);
                        else w_finalize(stmt);
                    }
                }
            }

            public string Text(IntPtr row, int col) => Marshal.PtrToStringUTF8(_mc ? m_text(row, col) : w_text(row, col)) ?? "";
            public long Int64(IntPtr row, int col) => _mc ? m_int64(row, col) : w_int64(row, col);

            internal byte[] PlainBlob(IntPtr row, int col)
            {
                if (_mc) throw new InvalidOperationException("Expected plain SQLite.");
                IntPtr bytes = w_blob(row, col);
                int size = w_bytes(row, col);
                if (bytes == IntPtr.Zero || size <= 0 || size > 65536) return Array.Empty<byte>();
                var result = new byte[size];
                Marshal.Copy(bytes, result, 0, size);
                return result;
            }

            public void Dispose()
            {
                if (_db != IntPtr.Zero)
                {
                    if (_mc) m_close(_db);
                    else w_close(_db);
                }
                _db = IntPtr.Zero;
            }
        }

        // ---- Outfit descriptor ----
        internal sealed class Outfit
        {
            public string Folder, Body, Head, Tail, Character, CharacterName, DressId, DressName, BodySub, HeadSub;
            public string BodyCloth, BodyBustCloth, HeadCloth, TailCloth;

            public GameObject Load(Transform parent)
            {
                var go = new GameObject("Uma_" + Character);
                go.transform.SetParent(parent, false);
                var instance = go.AddComponent<UmaInstall>();
                instance.Assemble(this);
                return go;
            }
        }

        // Load Uma character circular portrait (chara/chr<id>/chr_icon_<id>) safely on demand.
        internal static Texture2D LoadPortrait(string root, string charaId)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(charaId)) return null;
            string meta = Path.Combine(root, "meta");
            if (!File.Exists(meta)) return null;
            AssetBundle bundle = null;
            Stream stream = null;
            try
            {
                var keys = ResolveKeys();
                using var db = Db.OpenMeta(meta, keys);
                bool hasEnc = db.HasColumn("a", "e");
                string key = $"chara/chr{charaId}/chr_icon_{charaId}";
                string sql = hasEnc ? "SELECT h,e FROM a WHERE n=?1 LIMIT 1" : "SELECT h,0 FROM a WHERE n=?1 LIMIT 1";
                string hash = null;
                long encKey = 0;
                foreach (var row in db.Rows(sql, key))
                {
                    hash = db.Text(row, 0);
                    encKey = db.Int64(row, 1);
                }
                if (string.IsNullOrEmpty(hash)) return null;
                string file = DataFile(root, hash);
                if (!File.Exists(file)) return null;
                if (encKey != 0)
                {
                    if (keys == null || !keys.HasAbKey) return null;
                    stream = new UmaXorStream(file, DeriveBundleXorKey(keys.AbKey, encKey));
                    bundle = AssetBundle.LoadFromStream(stream);
                }
                else
                {
                    bundle = AssetBundle.LoadFromFile(file);
                }
                if (!bundle) return null;
                var src = bundle.LoadAsset<Texture2D>($"chr_icon_{charaId}") ?? bundle.LoadAllAssets<Texture2D>().FirstOrDefault();
                if (!src) return null;
                int w = Mathf.Clamp(src.width, 16, 128);
                int h = Mathf.Clamp(src.height, 16, 128);
                var prev = RenderTexture.active;
                var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                try
                {
                    Graphics.Blit(src, rt);
                    RenderTexture.active = rt;
                    var copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                    copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    copy.Apply(false, true);
                    return copy;
                }
                finally
                {
                    RenderTexture.active = prev;
                    RenderTexture.ReleaseTemporary(rt);
                }
            }
            catch
            {
                return null;
            }
            finally
            {
                if (bundle) bundle.Unload(true);
                stream?.Dispose();
            }
        }

        static string Part(string group, string id) => Parts + group + "/" + id + "/pfb_" + id;
        static string Cloth(string group, string id, string suffix) => Parts + group + "/" + id + "/clothes/pfb_" + id + suffix;

        static string DataFile(string root, string hash)
        {
            if (hash.Length < 3 || hash.Length > 128 || hash.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_'))
                throw new InvalidDataException("Invalid Uma asset identifier");
            return Path.Combine(root, "dat", hash.Substring(0, 2), hash);
        }

        // Same named character outfits and text categories as UmaViewer's ListCostumes / ReadCharaData.
        internal static List<ModelCast.Pick> Catalog(string root, out string status)
        {
            string master = Path.Combine(root, Master), meta = Path.Combine(root, "meta");
            if (!PlainSqlite(master)) throw new InvalidDataException("Uma master.mdb is not standard SQLite");
            var keys = ResolveKeys();
            var prefabs = new Dictionary<string, (string hash, long key)>(StringComparer.Ordinal);
            bool metaReadable = false;
            string metaWarning = null;

            if (File.Exists(meta))
            {
                try
                {
                    using var db = Db.OpenMeta(meta, keys);
                    bool hasEnc = db.HasColumn("a", "e");
                    string metaSql = (hasEnc ? "SELECT n,h,e" : "SELECT n,h,0") +
                        " FROM a WHERE n GLOB '3d/chara/*' AND n NOT GLOB '3d/chara/mini/*' AND d IS NOT NULL";
                    foreach (var row in db.Rows(metaSql))
                        prefabs[db.Text(row, 0)] = (db.Text(row, 1), db.Int64(row, 2));
                    metaReadable = true;
                }
                catch (Exception ex)
                {
                    metaWarning = ex.Message;
                }
            }

            bool Have(string part)
            {
                if (!prefabs.TryGetValue(part, out var info)) return false;
                if (info.key != 0 && (keys == null || !keys.HasAbKey)) return false;
                return File.Exists(DataFile(root, info.hash));
            }

            var result = new List<ModelCast.Pick>();
            using var data = Db.OpenPlain(master);
            const string sql = @"SELECT c.id, t.text, d.id, dt.text, d.body_type_sub, d.head_sub_id, c.tail_model_id
                FROM chara_data c JOIN dress_data d ON d.chara_id=c.id
                JOIN text_data t ON t.[index]=c.id AND t.id=6
                LEFT JOIN text_data dt ON dt.[index]=d.id AND dt.id=14 ORDER BY c.id,d.id";
            foreach (var row in data.Rows(sql))
            {
                string id = data.Text(row, 0), dress = data.Text(row, 2), sub = data.Text(row, 4).PadLeft(2, '0');
                string headSub = data.Text(row, 5).PadLeft(2, '0');
                string code = id + "_" + sub;
                string headCode = id + "_" + headSub;
                string headKey = Part("head", "chr" + headCode);
                if (!prefabs.ContainsKey(headKey))
                {
                    headSub = "00";
                    headCode = id + "_00";
                    headKey = Part("head", "chr" + headCode);
                }

                string tailKey = null, tailCloth = null;
                if (int.TryParse(data.Text(row, 6), out int tail) && tail > 0)
                {
                    string exclCode = "tail" + code;
                    string exclKey = Part("tail", exclCode);
                    if (prefabs.ContainsKey(exclKey))
                    {
                        tailKey = exclKey;
                        tailCloth = Cloth("tail", exclCode, "_cloth00");
                    }
                    else
                    {
                        string stdCode = $"tail{tail:0000}_00";
                        tailKey = Part("tail", stdCode);
                        tailCloth = Cloth("tail", stdCode, "_cloth00");
                    }
                }

                var outfit = new Outfit
                {
                    Folder = root,
                    Character = id,
                    CharacterName = data.Text(row, 1),
                    DressId = dress,
                    DressName = data.Text(row, 3),
                    BodySub = sub,
                    HeadSub = headSub,
                    Body = Part("body", "bdy" + code),
                    Head = headKey,
                    Tail = tailKey,
                    BodyCloth = Cloth("body", "bdy" + code, "_cloth00"),
                    BodyBustCloth = Cloth("body", "bdy" + code, "_bust_cloth00"),
                    HeadCloth = Cloth("head", "chr" + headCode, "_cloth00"),
                    TailCloth = tailCloth,
                };
                bool ready = metaReadable && Have(outfit.Body) && Have(outfit.Head) && (outfit.Tail == null || Have(outfit.Tail));
                result.Add(new ModelCast.Pick
                {
                    Root = root,
                    Key = dress,
                    Uma = outfit,
                    Available = ready,
                    Title = $"Uma / {id} {data.Text(row, 1)} / {dress} {data.Text(row, 3)}",
                });
            }

            if (metaReadable)
            {
                int readyCount = result.Count(p => p.Available);
                string abNote = readyCount == 0 && (keys == null || !keys.HasAbKey) ? " (set ABKey in memory to enable encrypted bundles)" : "";
                status = $"Uma: {readyCount}/{result.Count} outfits cached{abNote}.";
            }
            else
            {
                status = $"Uma: {result.Count} outfits listed only. " +
                         (metaWarning ?? "Missing or encrypted meta (load keys into memory via Config.json or env vars).");
            }
            return result;
        }

        // ---- Native Uma facial bone driver (FaceDrivenKeyTarget) ----
        struct BonePose
        {
            public Transform Bone;
            public Vector3 BasePos, BaseScale, BaseMayaRot;
            public Vector3 Pos, Scale, MayaRot;
        }

        struct MorphDelta
        {
            public int Slot;
            public Vector3 Pos, Scale, MayaRot;
        }

        BonePose[] _faceSlots;
        MorphDelta[][] _mouthVowels; // 0..4 = A, I, U, E, O
        MorphDelta[] _mouthSmile, _mouthLaugh, _mouthAngry, _mouthSad, _mouthSurprise;
        // Eye channels: [0] = Right (group 0), [1] = Left (group 1) — matching FaceDrivenKeyTarget.cs
        MorphDelta[][] _eyeClose, _eyeHappy, _eyeHappyOpen, _eyeHalf, _eyeAngry, _eyeSad, _eyeSurprise, _eyeXRange, _eyeYRange;
        MorphDelta[] _browHappy, _browAngry, _browSad, _browUp, _browKomari;
        int[] _mouthSlotIds;
        int[] _eyeSlotIds;
        int[] _browSlotIds;

        internal bool HasFaceDriver => _faceSlots != null && (_mouthVowels != null || _eyeClose != null);

        float Motion(int id)
        {
            var s = _faceSlots[id];
            if (!s.Bone) return 0;
            return Vector3.Distance(s.Bone.localPosition, s.BasePos) + Vector3.Distance(s.Bone.localScale, s.BaseScale)
                + Quaternion.Angle(s.Bone.localRotation, FromMaya(s.BaseMayaRot)) * Mathf.Deg2Rad;
        }

        internal float MouthMotion => _mouthSlotIds == null || _mouthSlotIds.Length == 0 ? 0 : _mouthSlotIds.Max(Motion);

        // Headless check only. Probe distinct controls, then restore neutral before timeline sampling.
        internal void CheckFace()
        {
            int vowels = 0;
            for (int i = 0; i < 5; i++)
            {
                SetFace(i == 0 ? 1 : 0, i == 1 ? 1 : 0, i == 2 ? 1 : 0, i == 3 ? 1 : 0, i == 4 ? 1 : 0, 0);
                if (MouthMotion > 0) vowels++;
            }
            SetFace(0, 0, 0, 0, 0, 1);
            int lids = _eyeSlotIds != null ? _eyeSlotIds.Count(id => Motion(id) > 0) : 0;
            SetFace(0, 0, 0, 0, 0, 0);
            bool neutral = MouthMotion == 0 && (_eyeSlotIds == null || _eyeSlotIds.All(id => Motion(id) == 0));
            Debug.Log($"[ProSek] face vowels={vowels} blinkBones={lids} neutral={neutral}");
        }

        static Quaternion FromMaya(Vector3 deg)
        {
            float rx = deg.x * Mathf.Deg2Rad * 0.5f;
            float ry = deg.y * Mathf.Deg2Rad * 0.5f;
            float rz = deg.z * Mathf.Deg2Rad * 0.5f;
            float cx = Mathf.Cos(rx), sx = Mathf.Sin(rx);
            float cy = Mathf.Cos(ry), sy = Mathf.Sin(ry);
            float cz = Mathf.Cos(rz), sz = Mathf.Sin(rz);
            return new Quaternion(
                sx * cy * cz - cx * sy * sz,
                cx * sy * cz + sx * cy * sz,
                cx * cy * sz - sx * sy * cz,
                cx * cy * cz + sx * sy * sz);
        }

        void BindFaceDriver(FaceDrivenKeyTarget target, Dictionary<string, Transform> bones)
        {
            if (!target) return;
            var slotMap = new Dictionary<Transform, int>();
            var slots = new List<BonePose>();
            var mouthIds = new HashSet<int>();
            var eyeIds = new HashSet<int>();
            var browIds = new HashSet<int>();

            int EnsureSlot(TrsArray trs, bool isBase, HashSet<int> group)
            {
                if (trs == null || string.IsNullOrEmpty(trs._path)) return -1;
                if (!bones.TryGetValue(trs._path, out var tf) || !tf) return -1;
                if (!slotMap.TryGetValue(tf, out int idx))
                {
                    idx = slots.Count;
                    slotMap[tf] = idx;
                    slots.Add(new BonePose
                    {
                        Bone = tf,
                        BasePos = tf.localPosition,
                        BaseScale = tf.localScale,
                        BaseMayaRot = Vector3.zero,
                    });
                }
                if (isBase)
                {
                    var s = slots[idx];
                    s.BasePos = trs._position;
                    s.BaseScale = trs._scale;
                    s.BaseMayaRot = trs._rotation;
                    slots[idx] = s;
                }
                group.Add(idx);
                return idx;
            }

            MorphDelta[] ExtractSingleGroup(FaceGroupInfo group, HashSet<int> slotSet)
            {
                var arr = group?._trsArray;
                if (arr == null || arr.Count == 0) return Array.Empty<MorphDelta>();
                var list = new List<MorphDelta>(arr.Count);
                for (int i = 0; i < arr.Count; i++)
                {
                    var trs = arr[i];
                    if (trs == null) continue;
                    if (trs._position.sqrMagnitude < 1e-12f && trs._rotation.sqrMagnitude < 1e-10f && trs._scale.sqrMagnitude < 1e-12f)
                        continue;
                    int idx = EnsureSlot(trs, false, slotSet);
                    if (idx >= 0)
                        list.Add(new MorphDelta { Slot = idx, Pos = trs._position, Scale = trs._scale, MayaRot = trs._rotation });
                }
                return list.ToArray();
            }

            MorphDelta[] ExtractGroup(List<FaceGroupInfo> groups, HashSet<int> slotSet)
            {
                if (groups == null) return Array.Empty<MorphDelta>();
                var list = new List<MorphDelta>();
                for (int g = 0; g < groups.Count; g++)
                    list.AddRange(ExtractSingleGroup(groups[g], slotSet));
                return list.ToArray();
            }

            MorphDelta[][] ExtractEyeSides(List<EyeTarget> list, int targetIndex)
            {
                if (list == null || targetIndex < 0 || targetIndex >= list.Count) return null;
                var groups = list[targetIndex]?._faceGroupInfo;
                if (groups == null || groups.Count == 0) return null;
                var res = new MorphDelta[2][];
                res[0] = ExtractSingleGroup(groups[0], eyeIds);
                res[1] = groups.Count > 1 ? ExtractSingleGroup(groups[1], eyeIds) : Array.Empty<MorphDelta>();
                return (res[0].Length > 0 || res[1].Length > 0) ? res : null;
            }

            if (target._mouthTarget != null && target._mouthTarget.Count > 0)
            {
                var baseGroups = target._mouthTarget[0]?._faceGroupInfo;
                if (baseGroups != null)
                    foreach (var g in baseGroups)
                        if (g?._trsArray != null)
                            foreach (var trs in g._trsArray)
                                EnsureSlot(trs, true, mouthIds);

                // TalkA_A_L (24), TalkA_I_L (26), TalkA_U_L (28), TalkA_E_L (30), TalkA_O_L (32)
                int[] vowelIndices = { 24, 26, 28, 30, 32 };
                _mouthVowels = new MorphDelta[5][];
                for (int v = 0; v < 5; v++)
                {
                    int ti = vowelIndices[v];
                    _mouthVowels[v] = ti < target._mouthTarget.Count
                        ? ExtractGroup(target._mouthTarget[ti]?._faceGroupInfo, mouthIds)
                        : Array.Empty<MorphDelta>();
                }
                MorphDelta[] MouthExpr(int idx) =>
                    idx < target._mouthTarget.Count ? ExtractGroup(target._mouthTarget[idx]?._faceGroupInfo, mouthIds) : Array.Empty<MorphDelta>();
                _mouthSmile = MouthExpr(4);    // WaraiA
                _mouthLaugh = MouthExpr(7);    // WaraiD
                _mouthAngry = MouthExpr(9);    // IkariA
                _mouthSad = MouthExpr(11);     // KanasiA
                _mouthSurprise = MouthExpr(14); // OdorokiA
            }

            if (target._eyeTarget != null && target._eyeTarget.Count > 2)
            {
                var baseGroups = target._eyeTarget[0]?._faceGroupInfo;
                if (baseGroups != null)
                    foreach (var g in baseGroups)
                        if (g?._trsArray != null)
                            foreach (var trs in g._trsArray)
                                EnsureSlot(trs, true, eyeIds);

                _eyeHalf = ExtractEyeSides(target._eyeTarget, 1);       // HalfA
                _eyeClose = ExtractEyeSides(target._eyeTarget, 2);      // CloseA
                _eyeHappy = ExtractEyeSides(target._eyeTarget, 5);      // WaraiA
                _eyeHappyOpen = ExtractEyeSides(target._eyeTarget, 6);  // WaraiB
                _eyeAngry = ExtractEyeSides(target._eyeTarget, 9);      // IkariA
                _eyeSad = ExtractEyeSides(target._eyeTarget, 10);       // KanasiA
                _eyeSurprise = ExtractEyeSides(target._eyeTarget, 12);  // OdorokiA
                _eyeXRange = ExtractEyeSides(target._eyeTarget, 20);    // XRange
                _eyeYRange = ExtractEyeSides(target._eyeTarget, 21);    // YRange
            }

            if (target._eyebrowTarget != null && target._eyebrowTarget.Count > 1)
            {
                var baseGroups = target._eyebrowTarget[0]?._faceGroupInfo;
                if (baseGroups != null)
                    foreach (var g in baseGroups)
                        if (g?._trsArray != null)
                            foreach (var trs in g._trsArray)
                                EnsureSlot(trs, true, browIds);

                MorphDelta[] BrowExpr(int idx) =>
                    idx < target._eyebrowTarget.Count ? ExtractGroup(target._eyebrowTarget[idx]?._faceGroupInfo, browIds) : Array.Empty<MorphDelta>();
                _browHappy = BrowExpr(1);    // WaraiA
                _browAngry = BrowExpr(5);    // IkariA
                _browSad = BrowExpr(6);      // KanasiA
                _browUp = BrowExpr(9);       // OdorokiA
                _browKomari = BrowExpr(12);  // KomariA
            }

            if (slots.Count == 0) return;
            _faceSlots = slots.ToArray();
            _mouthSlotIds = mouthIds.ToArray();
            _eyeSlotIds = eyeIds.ToArray();
            _browSlotIds = browIds.ToArray();
            SetFace(default);
        }

        void ResetSlots(int[] ids)
        {
            for (int k = 0; k < ids.Length; k++)
            {
                int id = ids[k];
                _faceSlots[id].Pos = _faceSlots[id].BasePos;
                _faceSlots[id].Scale = _faceSlots[id].BaseScale;
                _faceSlots[id].MayaRot = _faceSlots[id].BaseMayaRot;
            }
        }

        void AddDeltas(MorphDelta[] deltas, float weight)
        {
            if (deltas == null || deltas.Length == 0 || Mathf.Abs(weight) <= 0.0001f) return;
            for (int d = 0; d < deltas.Length; d++)
            {
                int id = deltas[d].Slot;
                _faceSlots[id].Pos += deltas[d].Pos * weight;
                _faceSlots[id].Scale += deltas[d].Scale * weight;
                _faceSlots[id].MayaRot += deltas[d].MayaRot * weight;
            }
        }

        void CommitSlots(int[] ids)
        {
            for (int k = 0; k < ids.Length; k++)
            {
                int id = ids[k];
                var tf = _faceSlots[id].Bone;
                if (!tf) continue;
                tf.localPosition = _faceSlots[id].Pos;
                tf.localScale = _faceSlots[id].Scale;
                tf.localRotation = FromMaya(_faceSlots[id].MayaRot);
            }
        }

        internal void SetFace(float a, float i, float u, float e, float o, float blink)
        {
            SetFace(new FacePose { A = a, I = i, U = u, E = e, O = o, BlinkL = blink, BlinkR = blink });
        }

        internal void SetFace(in FacePose p)
        {
            if (_faceSlots == null) return;
            if (_mouthSlotIds != null && _mouthSlotIds.Length > 0 && _mouthVowels != null)
            {
                ResetSlots(_mouthSlotIds);
                float a = Mathf.Clamp01(p.A + p.MouthShout * 0.9f);
                AddDeltas(_mouthVowels[0], a);
                AddDeltas(_mouthVowels[1], p.I);
                AddDeltas(_mouthVowels[2], p.U);
                AddDeltas(_mouthVowels[3], p.E);
                AddDeltas(_mouthVowels[4], p.O);

                float vowelLoad = Mathf.Clamp01(a + p.I + p.U + p.E + p.O);
                float smileScale = 1f - 0.55f * vowelLoad;
                float exprScale = 1f - 0.75f * vowelLoad;
                AddDeltas(_mouthSmile, p.MouthSmile * smileScale);
                AddDeltas(_mouthLaugh, p.MouthLaugh * smileScale);
                AddDeltas(_mouthAngry, p.MouthAngry * exprScale);
                AddDeltas(_mouthSad, p.MouthSad * exprScale);
                AddDeltas(_mouthSurprise, p.MouthSurprise * exprScale);
                CommitSlots(_mouthSlotIds);
            }

            if (_eyeSlotIds != null && _eyeSlotIds.Length > 0)
            {
                ResetSlots(_eyeSlotIds);
                void ApplySide(MorphDelta[][] sides, float wRight, float wLeft)
                {
                    if (sides == null) return;
                    if (sides[1] == null || sides[1].Length == 0)
                    {
                        AddDeltas(sides[0], Mathf.Max(wRight, wLeft));
                        return;
                    }
                    AddDeltas(sides[0], wRight);
                    AddDeltas(sides[1], wLeft);
                }

                float openR = 1f - p.BlinkR;
                float openL = 1f - p.BlinkL;
                ApplySide(_eyeClose, p.BlinkR, p.BlinkL);
                ApplySide(_eyeHappy, p.EyeHappyR * (0.4f + 0.6f * p.BlinkR), p.EyeHappyL * (0.4f + 0.6f * p.BlinkL));
                ApplySide(_eyeHappyOpen, p.EyeHappyR * openR, p.EyeHappyL * openL);
                ApplySide(_eyeHalf, p.EyeHalf * openR, p.EyeHalf * openL);
                ApplySide(_eyeAngry, p.EyeAngry * openR, p.EyeAngry * openL);
                ApplySide(_eyeSad, p.EyeSad * openR, p.EyeSad * openL);
                ApplySide(_eyeSurprise, p.EyeSurprise * openR, p.EyeSurprise * openL);
                // Eye gaze (signed XRange / YRange deltas)
                if (_eyeXRange != null)
                {
                    AddDeltas(_eyeXRange[0], p.LookX * 0.7f);
                    AddDeltas(_eyeXRange[1], p.LookX * 0.7f);
                }
                if (_eyeYRange != null)
                {
                    AddDeltas(_eyeYRange[0], -p.LookY * 0.7f);
                    AddDeltas(_eyeYRange[1], p.LookY * 0.7f);
                }
                CommitSlots(_eyeSlotIds);
            }

            if (_browSlotIds != null && _browSlotIds.Length > 0)
            {
                ResetSlots(_browSlotIds);
                AddDeltas(_browHappy, p.BrowHappy);
                AddDeltas(_browAngry, p.BrowAngry);
                AddDeltas(_browSad, p.BrowSad);
                AddDeltas(_browUp, p.BrowUp);
                AddDeltas(_browKomari, p.BrowDown * 0.7f);
                CommitSlots(_browSlotIds);
            }
        }

        // ---- Bundle loading & character assembly ----
        struct OpenEntry
        {
            public AssetBundle Bundle;
            public Stream Stream;
            public int Users;
        }

        readonly List<Material> _materials = new();
        readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<CySpringDataContainer> SpringContainers = new();
        static readonly Dictionary<string, OpenEntry> Open = new(StringComparer.OrdinalIgnoreCase);

        AssetBundle Bundle(Db db, bool hasEncCol, KeyRing keys, string root, string name, int depth = 0)
        {
            if (depth > 64 || _used.Count > 512) throw new InvalidDataException("Uma dependency limit exceeded");
            string file = null, deps = null;
            long encKey = 0;
            string sql = hasEncCol ? "SELECT h,d,e FROM a WHERE n=?1 LIMIT 1" : "SELECT h,d,0 FROM a WHERE n=?1 LIMIT 1";
            foreach (var row in db.Rows(sql, name))
            {
                file = DataFile(root, db.Text(row, 0));
                deps = db.Text(row, 1);
                encKey = db.Int64(row, 2);
            }
            if (file == null || !File.Exists(file)) throw new FileNotFoundException("Missing Uma asset: " + name);
            if (!_used.Add(file)) return Open.TryGetValue(file, out var existing) ? existing.Bundle : null;
            foreach (var dep in deps.Split(';'))
                if (dep.Length != 0)
                    Bundle(db, hasEncCol, keys, root, dep, depth + 1);

            if (!Open.TryGetValue(file, out var entry))
            {
                if (encKey != 0)
                {
                    var xorKeys = DeriveBundleXorKey(keys?.AbKey, encKey);
                    var stream = new UmaXorStream(file, xorKeys);
                    AssetBundle ab = AssetBundle.LoadFromStream(stream);
                    if (!ab)
                    {
                        stream.Dispose();
                        throw new InvalidDataException("Cannot decrypt or open Uma bundle: " + name);
                    }
                    entry = new OpenEntry { Bundle = ab, Stream = stream, Users = 0 };
                }
                else
                {
                    AssetBundle ab = AssetBundle.LoadFromFile(file);
                    if (!ab) throw new InvalidDataException("Unsupported Unity bundle: " + name);
                    entry = new OpenEntry { Bundle = ab, Stream = null, Users = 0 };
                }
            }
            entry.Users++;
            Open[file] = entry;
            return entry.Bundle;
        }

        AssetBundle TryBundle(Db db, bool hasEncCol, KeyRing keys, string root, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            try { return Bundle(db, hasEncCol, keys, root, name); }
            catch (FileNotFoundException) { return null; }
        }

        void Assemble(Outfit outfit)
        {
            var keys = ResolveKeys();
            using var db = Db.OpenMeta(Path.Combine(outfit.Folder, "meta"), keys);
            bool hasEncCol = db.HasColumn("a", "e");
            var shader = Resources.Load<Shader>("ProSekUma");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Uma shader unavailable");

            var bones = new Dictionary<string, Transform>(StringComparer.Ordinal);
            var tailMaps = new List<Texture2D>();
            var tailRenderers = new HashSet<Renderer>();
            FaceDrivenKeyTarget faceTarget = null;

            foreach (var key in new[] { outfit.Body, outfit.Head, outfit.Tail })
            {
                if (key == null) continue;
                var bundle = Bundle(db, hasEncCol, keys, outfit.Folder, key);
                var prefabs = bundle.LoadAllAssets<GameObject>();
                var prefab = prefabs.FirstOrDefault(g => g && g.transform.Find("Position")) ?? prefabs.Single();
                var part = Instantiate(prefab, transform, false);
                part.SetActive(true);
                foreach (var animator in part.GetComponentsInChildren<Animator>(true)) animator.enabled = false;

                if (key == outfit.Head)
                {
                    var holder = part.GetComponent<AssetHolder>();
                    faceTarget = holder?._assetTable?["facial_target"] as FaceDrivenKeyTarget;
                }

                if (key == outfit.Tail)
                {
                    // Shared tails have a character-specific texture set or a 0000 fallback (skip _wet).
                    tailRenderers.UnionWith(part.GetComponentsInChildren<Renderer>(true));
                    string prefix = key.Substring(0, key.LastIndexOf('/') + 1) + "textures/";
                    var textures = new List<string>();
                    foreach (var row in db.Rows("SELECT n,h FROM a WHERE n GLOB ?1 ORDER BY n", prefix + "*"))
                    {
                        string tn = db.Text(row, 0);
                        if (tn.EndsWith("_wet", StringComparison.OrdinalIgnoreCase)) continue;
                        if (File.Exists(DataFile(outfit.Folder, db.Text(row, 1)))) textures.Add(tn);
                    }
                    string variant = "_" + outfit.Character + "_";
                    if (!textures.Any(n => n.Contains(variant))) variant = "_0000_";
                    foreach (string path in textures.Where(n => n.Contains(variant)))
                        tailMaps.AddRange(Bundle(db, hasEncCol, keys, outfit.Folder, path).LoadAllAssets<Texture2D>());
                }

                var partRoot = part.transform.Find("Position") ?? part.transform;
                if (key == outfit.Body)
                {
                    if (!part.transform.Find("Position")) throw new InvalidDataException("Missing Uma Position: " + key);
                    foreach (var t in partRoot.GetComponentsInChildren<Transform>(true))
                        if (t.name != "__ProSekSpring") bones.TryAdd(t.name, t);
                }
                else
                {
                    // Remove empty placeholder Tail_Ctrl on body so the real tail rig attaches under Hip
                    if (key == outfit.Tail && bones.TryGetValue("Tail_Ctrl", out var stubTail) && stubTail && stubTail.childCount == 0)
                    {
                        bones.Remove("Tail_Ctrl");
                        Destroy(stubTail.gameObject);
                    }

                    // Exact UmaViewer MergeNativeLiveModel / MergeBone recursive branch merge:
                    // reparent unique branches onto retained body bones, track duplicate replacements,
                    // remap every SkinnedMeshRenderer bone + rootBone, and retire duplicates before lookup.
                    var replacements = new Dictionary<Transform, Transform>();
                    var retired = new List<GameObject>();
                    void MergeBranch(Transform source, Transform parent)
                    {
                        if (source.name != "__ProSekSpring" && bones.TryGetValue(source.name, out var retained) && source != retained)
                        {
                            replacements[source] = retained;
                            source.position = retained.position;
                            foreach (var ch in source.Cast<Transform>().ToArray())
                                MergeBranch(ch, retained);
                            retired.Add(source.gameObject);
                        }
                        else
                        {
                            if (source.parent != parent) source.SetParent(parent, false);
                            if (source.name != "__ProSekSpring") bones.TryAdd(source.name, source);
                            foreach (var ch in source.Cast<Transform>().ToArray())
                                MergeBranch(ch, source);
                        }
                    }

                    var roots = new HashSet<Transform>();
                    var pos = part.transform.Find("Position");
                    if (pos) roots.Add(pos);
                    foreach (var skin in part.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        var r = skin.rootBone;
                        if (!r || !r.IsChildOf(part.transform)) continue;
                        while (r.parent && r.parent != part.transform) r = r.parent;
                        if (r != part.transform) roots.Add(r);
                    }
                    if (roots.Count == 0)
                    {
                        foreach (Transform ch in part.transform)
                            if (ch.GetComponent<Renderer>() == null) roots.Add(ch);
                    }
                    foreach (var r in roots) MergeBranch(r, part.transform);

                    Transform Surviving(Transform t) =>
                        t && replacements.TryGetValue(t, out var rep) ? rep :
                        t && bones.TryGetValue(t.name, out var body) ? body : t;
                    foreach (var skin in part.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        skin.bones = skin.bones.Select(Surviving).ToArray();
                        skin.rootBone = Surviving(skin.rootBone);
                    }
                    foreach (var go in retired)
                    {
                        if (!go) continue;
                        go.SetActive(false);
                        go.transform.SetParent(null, false);
                        Destroy(go);
                    }
                }
            }

            // Load authored CySpring cloth/hair/tail/bust bundles (preserving full CySpringDataContainer
            // parameters + colliders for ImportedRigPhysics's UmaViewer DynamicBone solver).
            foreach (string clothKey in new[] { outfit.BodyCloth, outfit.BodyBustCloth, outfit.HeadCloth, outfit.TailCloth })
            {
                var clothAb = TryBundle(db, hasEncCol, keys, outfit.Folder, clothKey);
                if (!clothAb) continue;
                foreach (var prefab in clothAb.LoadAllAssets<GameObject>())
                {
                    if (!prefab) continue;
                    foreach (var container in prefab.GetComponentsInChildren<CySpringDataContainer>(true))
                        if (container != null && container.springParam != null && container.springParam.Count > 0)
                            SpringContainers.Add(container);
                }
            }

            // Bind native FaceDrivenKeyTarget (5 vowels + blink) onto merged facial bones
            BindFaceDriver(faceTarget, bones);

            // Remap Uma materials onto ProSek/Uma and hide neutral-off emotion overlays
            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
            {
                string rn = renderer.name;
                if (rn == "M_Cheek" || rn == "M_Tear_L" || rn == "M_Tear_R" ||
                    rn.StartsWith("M_Line", StringComparison.Ordinal) ||
                    rn.EndsWith("_Billboard", StringComparison.Ordinal))
                {
                    renderer.enabled = false;
                    continue;
                }

                var slots = renderer.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                {
                    var source = slots[i];
                    if (!source) throw new InvalidDataException("Missing Uma material on " + renderer.name);
                    var material = new Material(shader) { name = source.name };
                    _materials.Add(material);
                    for (int prop = 0; prop < shader.GetPropertyCount(); prop++)
                    {
                        string pname = shader.GetPropertyName(prop);
                        if (!source.HasProperty(pname)) continue;
                        switch (shader.GetPropertyType(prop))
                        {
                            case ShaderPropertyType.Texture:
                                material.SetTexture(pname, source.GetTexture(pname));
                                material.SetTextureScale(pname, source.GetTextureScale(pname));
                                material.SetTextureOffset(pname, source.GetTextureOffset(pname));
                                break;
                            case ShaderPropertyType.Color:
                                material.SetColor(pname, source.GetColor(pname));
                                break;
                        }
                    }
                    if (tailRenderers.Contains(renderer))
                    {
                        var diffuse = tailMaps.Find(t => t.name.EndsWith("_diff", StringComparison.OrdinalIgnoreCase))
                                      ?? tailMaps.Find(t => t.name.EndsWith("diff", StringComparison.OrdinalIgnoreCase));
                        var shade = tailMaps.Find(t => t.name.EndsWith("_shad_c", StringComparison.OrdinalIgnoreCase))
                                    ?? tailMaps.Find(t => t.name.Contains("shad"));
                        var triple = tailMaps.Find(t => t.name.EndsWith("_base", StringComparison.OrdinalIgnoreCase))
                                     ?? tailMaps.Find(t => t.name.Contains("base"));
                        var option = tailMaps.Find(t => t.name.EndsWith("_ctrl", StringComparison.OrdinalIgnoreCase))
                                     ?? tailMaps.Find(t => t.name.Contains("ctrl"));
                        if (diffuse) material.mainTexture = diffuse;
                        if (shade) material.SetTexture("_ToonMap", shade);
                        if (triple) material.SetTexture("_TripleMaskMap", triple);
                        if (option) material.SetTexture("_OptionMaskMap", option);
                    }
                    bool alphaToon = source.shader && source.shader.name.StartsWith("Gallop/3D/Chara/AlphaNolineToon", StringComparison.Ordinal);
                    bool alpha = alphaToon || source.renderQueue >= 3000 ||
                                 source.name.IndexOf("Alpha", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 rn.IndexOf("Alpha", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isEye = rn.IndexOf("Eye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 source.name.IndexOf("eye", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 material.GetTexture("_High0Tex") != null;
                    bool isMayu = rn.IndexOf("Mayu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  source.name.IndexOf("mayu", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isFace = !isEye && !isMayu &&
                                  (rn.IndexOf("Face", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   source.name.IndexOf("face", StringComparison.OrdinalIgnoreCase) >= 0);
                    material.renderQueue = alpha ? Math.Max(source.renderQueue, 3000) : source.renderQueue;
                    material.SetFloat("_UseAlpha", alpha ? 1f : 0f);
                    material.SetFloat("_WriteDepth", alphaToon && source.HasProperty("_ZWrite") ? source.GetFloat("_ZWrite") : alpha ? 0f : 1f);
                    bool doubleSided = (alpha && !alphaToon) ||
                        (source.HasProperty("_Cull") && source.GetFloat("_Cull") < 0.5f) ||
                        (source.shader && (source.shader.name.IndexOf("Double", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                           source.shader.name.IndexOf("NoCull", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                           source.shader.name.IndexOf("TwoSide", StringComparison.OrdinalIgnoreCase) >= 0));
                    material.SetFloat("_Cull", doubleSided ? 0f : 2f);
                    if (alphaToon)
                    {
                        if (source.HasProperty("_ZTest")) material.SetFloat("_ZTest", source.GetFloat("_ZTest"));
                        if (source.HasProperty("_Cutoff") && material.GetTexture("_TripleMaskMap"))
                        {
                            material.SetFloat("_UseTripleAlpha", 1f);
                            material.SetFloat("_Cutoff", source.GetFloat("_Cutoff"));
                        }
                    }
                    material.SetFloat("_SrcBlend", (float)(alpha ? BlendMode.SrcAlpha : BlendMode.One));
                    material.SetFloat("_DstBlend", (float)(alpha ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
                    material.SetFloat("_AlphaSrcBlend", (float)(alpha ? BlendMode.Zero : BlendMode.One));
                    material.SetFloat("_AlphaDstBlend", (float)(alpha ? BlendMode.One : BlendMode.Zero));
                    material.SetFloat("_UseMask", source.IsKeywordEnabled("USE_MASK_COLOR") && material.GetTexture("_MaskColorTex") ? 1f : 0f);
                    material.SetFloat("_UseToon", material.GetTexture("_ToonMap") ? 1f : 0f);
                    material.SetFloat("_UseTripleMask", material.GetTexture("_TripleMaskMap") ? 1f : 0f);
                    material.SetFloat("_UseOptionMask", material.GetTexture("_OptionMaskMap") ? 1f : 0f);
                    material.SetFloat("_IsFace", isFace ? 1f : 0f);
                    material.SetFloat("_IsEye", isEye ? 1f : 0f);
                    bool noLine = (source.shader && source.shader.name.IndexOf("Noline", StringComparison.OrdinalIgnoreCase) >= 0) ||
                                  rn.IndexOf("Tooth", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  rn.IndexOf("Mouth", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  rn.IndexOf("Tongue", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  source.name.IndexOf("tooth", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  source.name.IndexOf("mouth", StringComparison.OrdinalIgnoreCase) >= 0;
                    material.SetFloat("_OutlineWidth", (alpha || isEye || isMayu || noLine) ? 0f : 0.0012f);
                    slots[i] = material;
                }
                renderer.sharedMaterials = slots;
            }
        }

        void OnDestroy()
        {
            foreach (var material in _materials) Destroy(material);
            foreach (string path in _used)
            {
                if (!Open.TryGetValue(path, out var entry)) continue;
                if (entry.Users > 1)
                {
                    entry.Users--;
                    Open[path] = entry;
                }
                else
                {
                    Open.Remove(path);
                    if (entry.Bundle) entry.Bundle.Unload(true);
                    entry.Stream?.Dispose();
                }
            }
        }
    }
}
