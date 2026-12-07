using System;
using System.IO;
using UnityEngine;
using ProSek.Generated;

namespace ProSek.Core
{
    /// <summary>
    /// Resolves logical bundle names to content-addressed files in a Project Sekai store,
    /// driven by <see cref="PjskGeneratedConfig"/> with chunked stream reading.
    /// </summary>
    public class PjskStore
    {
        private readonly string _root;

        public static string AndroidRoot => PjskGeneratedConfig.AndroidViewerStorePath;

        public PjskStore(string root = null)
        {
            _root = string.IsNullOrEmpty(root) ? ResolveRoot() : root;
        }

        public static string FindRepoRoot()
        {
            string start = Application.dataPath;
            if (string.IsNullOrEmpty(start))
            {
                start = AppContext.BaseDirectory;
            }
            var cur = new DirectoryInfo(start);
            while (cur != null)
            {
                if (File.Exists(Path.Combine(cur.FullName, "PLAN.md")) &&
                    Directory.Exists(Path.Combine(cur.FullName, "games")))
                {
                    return cur.FullName;
                }
                cur = cur.Parent;
            }
            return null;
        }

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

            string repo = FindRepoRoot();
            if (!string.IsNullOrEmpty(repo))
            {
                // Prefer desktop-transcoded store on Standalone Windows when present
                if (!Application.isMobilePlatform)
                {
                    string desktop = Path.Combine(repo, PjskGeneratedConfig.DesktopStoreRelPath.Replace('/', Path.DirectorySeparatorChar));
                    if (IsReadableRoot(desktop))
                    {
                        return desktop;
                    }
                }
                string devStore = Path.Combine(repo, PjskGeneratedConfig.DefaultStoreRelPath.Replace('/', Path.DirectorySeparatorChar));
                return devStore;
            }

            return beside;
        }

        public static bool IsReadableRoot(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                {
                    return false;
                }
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
        public bool IsUsable => !string.IsNullOrEmpty(_root) && Directory.Exists(_root);

        public static string RelativePath(string bundleName)
        {
            if (string.IsNullOrEmpty(bundleName))
            {
                return null;
            }
            int slash = bundleName.LastIndexOf('/');
            string dirname = slash < 0 ? string.Empty : bundleName.Substring(0, slash);
            string folder = PjskCrypto.Md5Hex(dirname).Substring(0, PjskGeneratedConfig.StoreFolderPrefixChars);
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

        /// <summary>Stream-decrypt a bundle using chunked reads of <see cref="PjskGeneratedConfig.StreamChunkBytes"/>.</summary>
        public byte[] ReadPayload(string bundleName)
        {
            string path = PathFor(bundleName);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"bundle '{bundleName}' is not in the store (expected {path})", path);
            }

            using (var fs = new FileStream(
                       path,
                       FileMode.Open,
                       FileAccess.Read,
                       FileShare.ReadWrite,
                       PjskGeneratedConfig.StreamChunkBytes,
                       FileOptions.SequentialScan))
            {
                return PjskCrypto.DecryptStream(fs, path);
            }
        }

        public long SizeOf(string bundleName)
        {
            string path = PathFor(bundleName);
            if (string.IsNullOrEmpty(path))
            {
                return -1;
            }
            var info = new FileInfo(path);
            return info.Exists ? info.Length : -1;
        }
    }
}
