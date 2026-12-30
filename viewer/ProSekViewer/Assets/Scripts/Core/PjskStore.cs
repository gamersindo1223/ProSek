using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using ProSek.Generated;
using Debug = UnityEngine.Debug;

namespace ProSek.Core
{
    /// <summary>
    /// Resolves logical bundle names to content-addressed files in a Project Sekai store,
    /// with dual-store desktop/source fallback, root-level bundle resolution, on-demand desktop
    /// transcoding, and chunked disk-cached stream decryption.
    /// </summary>
    public class PjskStore
    {
        private readonly string _root;
        private readonly string _fallbackRoot;
        private readonly string _diskCacheRoot;
        private readonly string _repoRoot;
        private readonly object _cacheLock = new object();
        private readonly object _transcodeLock = new object();

        public int DiskCacheHits { get; private set; }
        public int DiskCacheMisses { get; private set; }
        public int OnDemandTranscodes { get; private set; }

        public static string AndroidRoot => PjskGeneratedConfig.AndroidViewerStorePath;

        public PjskStore(string root = null, string diskCacheRoot = null)
        {
            _repoRoot = FindRepoRoot();
            _root = string.IsNullOrEmpty(root) ? ResolveRoot() : root;
            _fallbackRoot = ResolveFallbackRoot(_root, _repoRoot);
            _diskCacheRoot = string.IsNullOrEmpty(diskCacheRoot) ? ResolveDiskCacheRoot() : diskCacheRoot;
        }

        private static string ResolveFallbackRoot(string primaryRoot, string repoRoot)
        {
            if (string.IsNullOrEmpty(repoRoot))
            {
                return null;
            }
            string rawStore = Path.Combine(
                repoRoot, PjskGeneratedConfig.DefaultStoreRelPath.Replace('/', Path.DirectorySeparatorChar));
            if (string.Equals(
                    Path.GetFullPath(rawStore).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(primaryRoot ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            return Directory.Exists(rawStore) ? rawStore : null;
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
                if (Directory.Exists(Path.Combine(cur.FullName, "games")) &&
                    (File.Exists(Path.Combine(cur.FullName, "ai-docs", "PLAN.md")) ||
                     File.Exists(Path.Combine(cur.FullName, "PLAN.md")) ||
                     File.Exists(Path.Combine(cur.FullName, "README.md"))))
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
                    string desktop = Path.Combine(
                        repo, PjskGeneratedConfig.DesktopStoreRelPath.Replace('/', Path.DirectorySeparatorChar));
                    if (IsReadableRoot(desktop))
                    {
                        return desktop;
                    }
                }
                string devStore = Path.Combine(
                    repo, PjskGeneratedConfig.DefaultStoreRelPath.Replace('/', Path.DirectorySeparatorChar));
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
        public string FallbackRoot => _fallbackRoot;
        public bool IsUsable =>
            (!string.IsNullOrEmpty(_root) && Directory.Exists(_root)) ||
            (!string.IsNullOrEmpty(_fallbackRoot) && Directory.Exists(_fallbackRoot));

        public static string RelativePath(string bundleName)
        {
            if (string.IsNullOrEmpty(bundleName))
            {
                return null;
            }
            int slash = bundleName.LastIndexOf('/');
            string file = PjskCrypto.Md5Hex(bundleName);
            if (slash < 0)
            {
                // Root-level bundles without '/' are stored directly at <store>/<md5>
                return file;
            }
            string dirname = bundleName.Substring(0, slash);
            string folder = PjskCrypto.Md5Hex(dirname).Substring(0, PjskGeneratedConfig.StoreFolderPrefixChars);
            return folder + "/" + file;
        }

        private static string LegacyNestedRelativePath(string bundleName)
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

        private static string PathInRoot(string root, string bundleName, out bool exists)
        {
            exists = false;
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(bundleName))
            {
                return null;
            }
            string rel = RelativePath(bundleName);
            string direct = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(direct))
            {
                exists = true;
                return direct;
            }
            if (bundleName.IndexOf('/') < 0)
            {
                string nestedRel = LegacyNestedRelativePath(bundleName);
                string nested = Path.Combine(root, nestedRel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(nested))
                {
                    exists = true;
                    return nested;
                }
            }
            return direct;
        }

        public string PathFor(string bundleName)
        {
            string primary = PathInRoot(_root, bundleName, out bool inPrimary);
            if (inPrimary)
            {
                return primary;
            }
            if (!string.IsNullOrEmpty(_fallbackRoot))
            {
                string fallback = PathInRoot(_fallbackRoot, bundleName, out bool inFallback);
                if (inFallback)
                {
                    return fallback;
                }
            }
            return primary;
        }

        public bool Exists(string bundleName)
        {
            PathInRoot(_root, bundleName, out bool inPrimary);
            if (inPrimary)
            {
                return true;
            }
            if (!string.IsNullOrEmpty(_fallbackRoot))
            {
                PathInRoot(_fallbackRoot, bundleName, out bool inFallback);
                return inFallback;
            }
            return false;
        }

        private static bool NeedsDesktopTranscode(string bundleName)
        {
            if (string.IsNullOrEmpty(bundleName))
            {
                return false;
            }
            // Audio/video/text-only bundles don't carry GPU ASTC/ETC2 textures
            if (bundleName.StartsWith("music/long/", StringComparison.Ordinal) ||
                bundleName.StartsWith("music/short/", StringComparison.Ordinal) ||
                bundleName.StartsWith("sound/", StringComparison.Ordinal) ||
                bundleName.StartsWith("live/2dmode/", StringComparison.Ordinal))
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// On Windows desktop, if a bundle exists in the raw Android store (<see cref="_fallbackRoot"/>)
        /// but has not been converted into the desktop store (<see cref="_root"/>) yet, transcode it
        /// once on-demand via <c>tools/make_desktop_bundles.py</c>.
        /// </summary>
        private string EnsureDesktopPath(string bundleName)
        {
            string primary = PathInRoot(_root, bundleName, out bool inPrimary);
            if (inPrimary)
            {
                return primary;
            }
            if (string.IsNullOrEmpty(_fallbackRoot))
            {
                return primary;
            }
            string fallback = PathInRoot(_fallbackRoot, bundleName, out bool inFallback);
            if (!inFallback)
            {
                return primary;
            }

            if (Application.isMobilePlatform || string.IsNullOrEmpty(_repoRoot) || !NeedsDesktopTranscode(bundleName))
            {
                return fallback;
            }

            string script = Path.Combine(_repoRoot, "tools", "make_desktop_bundles.py");
            if (!File.Exists(script))
            {
                return fallback;
            }

            lock (_transcodeLock)
            {
                primary = PathInRoot(_root, bundleName, out inPrimary);
                if (inPrimary)
                {
                    return primary;
                }
                try
                {
                    var psi = new ProcessStartInfo(
                        "python",
                        $"-I \"{script}\" --bundle \"{bundleName}\" --out \"{_root}\" --skip-existing")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        WorkingDirectory = _repoRoot,
                    };
                    using (Process proc = Process.Start(psi))
                    {
                        if (proc != null)
                        {
                            proc.WaitForExit(30000);
                        }
                    }
                    primary = PathInRoot(_root, bundleName, out inPrimary);
                    if (inPrimary)
                    {
                        OnDemandTranscodes++;
                        return primary;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[ProSek] on-demand desktop transcode skipped for '{bundleName}': {e.Message}");
                }
            }
            return fallback;
        }

        /// <summary>Stream-decrypt a bundle using chunked reads of <see cref="PjskGeneratedConfig.StreamChunkBytes"/>.</summary>
        public byte[] ReadPayload(string bundleName)
        {
            string path = EnsureDesktopPath(bundleName);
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
            string srcPath = EnsureDesktopPath(bundleName);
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
