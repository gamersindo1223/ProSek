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
        private readonly string _diskCacheRoot;
        private readonly object _cacheLock = new object();

        public int DiskCacheHits { get; private set; }
        public int DiskCacheMisses { get; private set; }

        public static string AndroidRoot => PjskGeneratedConfig.AndroidViewerStorePath;

        public PjskStore(string root = null, string diskCacheRoot = null)
        {
            _root = string.IsNullOrEmpty(root) ? ResolveRoot() : root;
            _diskCacheRoot = string.IsNullOrEmpty(diskCacheRoot) ? ResolveDiskCacheRoot() : diskCacheRoot;
        }

        public static string ResolveDiskCacheRoot()
        {
            string envDir = Environment.GetEnvironmentVariable("PROSEK_DISK_CACHE");
            if (!string.IsNullOrEmpty(envDir))
            {
                return envDir;
            }
            string repo = FindRepoRoot();
            if (!string.IsNullOrEmpty(repo))
            {
                return Path.Combine(repo, PjskGeneratedConfig.DiskCacheRelPath.Replace('/', Path.DirectorySeparatorChar));
            }
            return Path.Combine(Application.persistentDataPath, "decoded_cache");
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

        /// <summary>
        /// Stream-decrypt a bundle into the disk cache keyed by <c>sha256(bundle) + PipelineVersion</c>,
        /// returning the path to a plain UnityFS file suitable for <c>AssetBundle.LoadFromFile</c>.
        /// </summary>
        public string ResolveOrDecodeCachedFile(string bundleName)
        {
            string srcPath = PathFor(bundleName);
            if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath))
            {
                throw new FileNotFoundException(
                    $"bundle '{bundleName}' is not in the store (expected {srcPath})", srcPath);
            }
            if (string.IsNullOrEmpty(_diskCacheRoot))
            {
                return null;
            }

            try
            {
                string bundleHash = PjskCrypto.Sha256FileHex(srcPath);
                string key = PjskCrypto.Sha256Hex(
                    "unityfs:" + bundleHash + ":" + PjskGeneratedConfig.PipelineVersion);
                string bucketDir = Path.Combine(_diskCacheRoot, "unityfs", key.Substring(0, 2));
                string cachedPath = Path.Combine(bucketDir, key + ".unityfs");

                lock (_cacheLock)
                {
                    if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length > 16)
                    {
                        try
                        {
                            File.SetLastWriteTimeUtc(cachedPath, DateTime.UtcNow);
                        }
                        catch (IOException)
                        {
                        }
                        DiskCacheHits++;
                        return cachedPath;
                    }

                    Directory.CreateDirectory(bucketDir);
                    string tmpPath = Path.Combine(bucketDir, ".tmp_" + Guid.NewGuid().ToString("N") + ".unityfs");
                    try
                    {
                        using (var input = new FileStream(
                                   srcPath,
                                   FileMode.Open,
                                   FileAccess.Read,
                                   FileShare.ReadWrite,
                                   PjskGeneratedConfig.StreamChunkBytes,
                                   FileOptions.SequentialScan))
                        using (var output = new FileStream(
                                   tmpPath,
                                   FileMode.Create,
                                   FileAccess.Write,
                                   FileShare.None,
                                   PjskGeneratedConfig.StreamChunkBytes))
                        {
                            PjskCrypto.DecryptStreamToStream(input, output, srcPath);
                        }
                        if (File.Exists(cachedPath))
                        {
                            File.Delete(cachedPath);
                        }
                        File.Move(tmpPath, cachedPath);
                    }
                    finally
                    {
                        if (File.Exists(tmpPath))
                        {
                            try
                            {
                                File.Delete(tmpPath);
                            }
                            catch (IOException)
                            {
                            }
                        }
                    }

                    DiskCacheMisses++;
                    EnforceDiskCacheLimit(cachedPath);
                    return cachedPath;
                }
            }
            catch (IOException e)
            {
                Debug.LogWarning($"[ProSek] disk cache fallback for '{bundleName}': {e.Message}");
                return null;
            }
            catch (UnauthorizedAccessException e)
            {
                Debug.LogWarning($"[ProSek] disk cache permission fallback for '{bundleName}': {e.Message}");
                return null;
            }
        }

        private void EnforceDiskCacheLimit(string preservePath)
        {
            string unityFsRoot = Path.Combine(_diskCacheRoot, "unityfs");
            if (!Directory.Exists(unityFsRoot))
            {
                return;
            }
            long maxBytes = (long)PjskGeneratedConfig.MaxDiskCacheMb * 1024L * 1024L;
            var files = new System.Collections.Generic.List<FileInfo>();
            long total = 0;
            foreach (string p in Directory.EnumerateFiles(unityFsRoot, "*.unityfs", SearchOption.AllDirectories))
            {
                var fi = new FileInfo(p);
                if (!fi.Exists) continue;
                total += fi.Length;
                files.Add(fi);
            }
            if (total <= maxBytes)
            {
                return;
            }
            files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            string fullPreserve = string.IsNullOrEmpty(preservePath) ? null : Path.GetFullPath(preservePath);
            foreach (FileInfo victim in files)
            {
                if (total <= maxBytes)
                {
                    break;
                }
                if (fullPreserve != null &&
                    string.Equals(victim.FullName, fullPreserve, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    long len = victim.Length;
                    victim.Delete();
                    total -= len;
                }
                catch (IOException)
                {
                }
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
