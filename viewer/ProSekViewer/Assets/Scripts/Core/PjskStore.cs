using System;
using System.IO;
using UnityEngine;

namespace ProSek.Core
{
    /// <summary>
    /// Resolves logical bundle names to files in a Project Sekai asset store.
    ///
    /// The store is content-addressed, so no manifest is needed at runtime:
    /// <c>data/&lt;md5(dirname)[:4]&gt;/&lt;md5(bundleName)&gt;</c>. Both hashes are
    /// plain lower-case MD5 hex. This was verified against every bundle in the
    /// store (29,657 files, 100% match).
    /// </summary>
    public class PjskStore
    {
        private readonly string _root;

        /// <summary>Default root on the development machine: the mirror of the device store.</summary>
        public const string DefaultRoot = @"G:\R\ProSek\cache\data";

        /// <summary>Where the viewer expects the store on an Android device.</summary>
        public const string AndroidRoot = "/storage/emulated/0/ProSek/data";

        public PjskStore(string root = null)
        {
            _root = string.IsNullOrEmpty(root) ? ResolveRoot() : root;
        }

        /// <summary>
        /// Pick a store root: an explicit override wins, then the device location,
        /// then the development mirror. The store is content-addressed and shared by
        /// every song, so one root serves the whole catalog.
        ///
        /// A candidate only counts if a file in it can actually be opened. Android
        /// will happily stat <c>/storage/emulated/0/ProSek</c> while refusing to read
        /// from it, so <see cref="Directory.Exists"/> alone would pick a store the
        /// viewer cannot use.
        /// </summary>
        public static string ResolveRoot()
        {
            string configured = Environment.GetEnvironmentVariable("PROSEK_STORE");
            if (!string.IsNullOrEmpty(configured) && IsReadableRoot(configured))
            {
                return configured;
            }

            if (IsReadableRoot(AndroidRoot))
            {
                return AndroidRoot;
            }

            // A desktop build keeps its store beside the executable, so the whole
            // thing moves as one folder instead of depending on a path that only
            // exists on the machine that built it.
            string beside = Path.Combine(AppContext.BaseDirectory, "data");
            if (IsReadableRoot(beside))
            {
                return beside;
            }

            string persistent = Path.Combine(Application.persistentDataPath, "data");
            if (IsReadableRoot(persistent))
            {
                return persistent;
            }

            return DefaultRoot;
        }

        /// <summary>True when the directory exists and its contents can be opened.</summary>
        public static bool IsReadableRoot(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                {
                    return false;
                }
                // Reading the directory listing is not enough on Android, where the
                // FUSE layer grants stat but denies open; probe a real file.
                foreach (string probe in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    using (File.Open(probe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public string Root => _root;

        public bool IsUsable => Directory.Exists(_root);

        /// <summary>Relative store path for a logical bundle name.</summary>
        public static string RelativePath(string bundleName)
        {
            // The catalog has rows with no bundle name (a song without a jacket,
            // for instance); asking whether one is cached must answer false, not
            // throw while the UI is building its cached flags.
            if (string.IsNullOrEmpty(bundleName))
            {
                return null;
            }
            int slash = bundleName.LastIndexOf('/');
            string dirname = slash < 0 ? string.Empty : bundleName.Substring(0, slash);
            string folder = PjskCrypto.Md5Hex(dirname).Substring(0, 4);
            string file = PjskCrypto.Md5Hex(bundleName);
            return folder + "/" + file;
        }

        public string PathFor(string bundleName)
        {
            string relative = RelativePath(bundleName);
            return relative == null ? null : Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        }

        public bool Exists(string bundleName)
        {
            string path = PathFor(bundleName);
            return path != null && File.Exists(path);
        }

        /// <summary>Read a stored bundle and return its de-obfuscated UnityFS payload.</summary>
        public byte[] ReadPayload(string bundleName)
        {
            string path = PathFor(bundleName);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"bundle '{bundleName}' is not in the store (expected {path}). " +
                    "Project Sekai downloads 3D models on demand: open the song once in-game, " +
                    "then run tools/pjsk_fetch.py to mirror it.", path);
            }

            byte[] stored = File.ReadAllBytes(path);
            return PjskCrypto.Decrypt(stored);
        }

        public long SizeOf(string bundleName)
        {
            var info = new FileInfo(PathFor(bundleName));
            return info.Exists ? info.Length : -1;
        }
    }
}
