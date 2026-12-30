using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using ProSek.Core;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ProSek.Viewer
{
    // Direct on-demand local character importer ported from UmaViewer's CharacterImport + ExternalModelLibrary.
    // Runs only the viewer's own staged .NET 10 host and local reader assemblies against the user's configured
    // game installation directory, caching extracted GMDL v1 packages atomically under LiveCache / persistentDataPath.
    internal static class CharacterImport
    {
        internal sealed class CatalogRow
        {
            public string Id;
            public string Name;
            public string CatalogPath;
            public string RowNumber;
        }

        internal static string Project(string key) => key switch
        {
            "honkai" => "StarRail",
            "silver-palace" => "SilverPalace",
            "wuwa" => "WuWa",
            "zzz" => "ZZZ",
            "genshin" => "Genshin",
            _ => throw new ArgumentException("No native reader for this game.")
        };

        internal static string GameId(string key) => key switch
        {
            "honkai" => "starrail",
            "silver-palace" => "silverpalace",
            "wuwa" => "wutheringwaves",
            "zzz" => "zzz",
            "genshin" => "genshin",
            _ => null
        };

        internal static string ToolsDir
        {
            get
            {
                string nextToExe = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "tools", "model_import", ".local"));
                if (Directory.Exists(nextToExe)) return nextToExe;
                string repo = PjskStore.FindRepoRoot();
                if (!string.IsNullOrEmpty(repo))
                {
                    string repoTools = Path.GetFullPath(Path.Combine(repo, "tools", "model_import", ".local"));
                    if (Directory.Exists(repoTools)) return repoTools;
                }
                return nextToExe;
            }
        }

        internal static string CacheDir(string key)
        {
            string project = Project(key);
            string repo = PjskStore.FindRepoRoot();
            if (!string.IsNullOrEmpty(repo))
            {
                string devCache = Path.GetFullPath(Path.Combine(repo, "cache", "models", project));
                return devCache;
            }
            return Path.Combine(Application.persistentDataPath, "models", project);
        }

        internal static string SharedCache(string key)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) throw new IOException("Local application data folder unavailable.");
            return Path.Combine(local, "gamersindo1223", "LiveCache", "models", Project(key));
        }

        internal static string PortraitDir(string key) => Path.Combine(SharedCache(key), key == "zzz" ? "portraits" : "portraits-v2");

        internal static string ModelId(string id)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(id)), 0, 12).Replace("-", "");
        }

        internal static bool HasReader(string key)
        {
            try
            {
                string tools = ToolsDir;
                string worker = (key == "zzz" || key == "genshin") ? "StarRail" : Project(key);
                string runtime = Path.Combine(tools, "dotnet", "dotnet.exe");
                string reader = Path.Combine(tools, "readers", worker, "UmaViewer.Import." + worker + ".dll");
                return File.Exists(runtime) && File.Exists(reader);
            }
            catch { return false; }
        }

        internal static bool IsGameInstall(string key, string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
            return key switch
            {
                "genshin" => ResolveGenshinBlocks(dir) != null,
                "zzz" => Directory.Exists(Path.Combine(dir, "ZenlessZoneZero_Data", "StreamingAssets", "Blocks")),
                "honkai" => File.Exists(Path.Combine(dir, "StarRail_Data", "StreamingAssets", "Asb", "Windows", "M_AsbV.bytes")),
                "wuwa" => Directory.Exists(Path.Combine(dir, "Client", "Content", "Paks")),
                "silver-palace" => Directory.Exists(Path.Combine(dir, "SilverPalace", "Content", "Paks")),
                _ => false,
            };
        }

        static string TrimDir(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');

        internal static string ResolveGenshinBlocks(string data)
        {
            if (string.IsNullOrWhiteSpace(data) || !Path.IsPathRooted(data) || data.Replace('\\', '/').StartsWith("//", StringComparison.Ordinal))
                return null;
            foreach (string sub in new[] { "GenshinImpact_Data", "YuanShen_Data" })
            {
                string candidate = Path.Combine(data, sub, "StreamingAssets", "AssetBundles", "blocks");
                if (Directory.Exists(candidate)) return TrimDir(candidate);
            }
            string direct = Path.Combine(data, "StreamingAssets", "AssetBundles", "blocks");
            return Directory.Exists(direct) ? TrimDir(direct) : null;
        }

        internal static bool GenshinBinMatches(string binPath, string blocks)
        {
            try
            {
                var info = new FileInfo(binPath);
                if (!info.Exists || info.Length < 4 || info.Length > (512L << 20) || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    return false;
                using var br = new BinaryReader(File.OpenRead(binPath));
                string mapped = TrimDir(br.ReadString());
                return mapped.Equals(blocks, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        internal static string GenshinCatalogFor(string data, string tools = null, string cache = null)
        {
            string blocks = ResolveGenshinBlocks(data);
            if (blocks == null) return null;
            tools ??= ToolsDir;
            cache ??= CacheDir("genshin");
            foreach (string dir in new[] { Path.Combine(cache, "catalog"), Path.Combine(tools, "Genshin") })
            {
                string jsonPath = Path.Combine(dir, "genshin.json");
                string binPath = Path.Combine(dir, "genshin.bin");
                if (ValidCatalogFile(jsonPath, 16 << 20) && GenshinBinMatches(binPath, blocks))
                    return jsonPath;
            }
            return null;
        }

        // Run off the Unity main thread. Directly scans Genshin Blb3 blocks via vendored AnimeStudio
        // to build genshin.json + genshin.bin without any pre-staged external catalog.
        internal static string BuildGenshinCatalog(string tools, string cache, string data, CancellationToken token, Action<string> onProgress = null)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new PlatformNotSupportedException("Direct game package readers require Windows.");
            string blocks = ResolveGenshinBlocks(data) ??
                throw new DirectoryNotFoundException("Choose a Genshin Impact installation containing GenshinImpact_Data or YuanShen_Data.");
            string runtime = Path.Combine(tools, "dotnet", "dotnet.exe");
            string reader = Path.Combine(tools, "readers", "StarRail", "UmaViewer.Import.StarRail.dll");
            if (!File.Exists(runtime) || !File.Exists(reader))
                throw new FileNotFoundException("Local model readers are not staged under tools/model_import/.local.");
            for (var dir = new DirectoryInfo(cache); dir != null; dir = dir.Parent)
                if ((dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) ||
                    dir.FullName.Equals(new DirectoryInfo(data).FullName, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Expected an independent local cache directory.");

            string outDir = Path.Combine(cache, "catalog");
            Directory.CreateDirectory(outDir);
            string args = Quote(reader) + " --build-catalog --game genshin --game-dir " + Quote(data) + " --out " + Quote(outDir);
            var start = new ProcessStartInfo(runtime, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = outDir,
            };
            start.EnvironmentVariables["TEMP"] = start.EnvironmentVariables["TMP"] = outDir;
            start.EnvironmentVariables["DOTNET_ROOT"] = Path.GetDirectoryName(runtime);
            start.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";

            token.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new IOException("Unable to start Genshin indexer.");
            var stderr = new StringBuilder();
            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) onProgress?.Invoke(e.Data.Trim());
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null && stderr.Length < 1024) stderr.AppendLine(e.Data);
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var timer = Stopwatch.StartNew();
            while (!process.WaitForExit(200))
            {
                if (!token.IsCancellationRequested && timer.Elapsed.TotalMinutes < 15) continue;
                if (!process.HasExited)
                {
                    try { process.Kill(); } catch { }
                    process.WaitForExit(5000);
                }
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("Genshin catalog indexing timed out.");
            }
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                string reason = stderr.ToString().Trim();
                string detail = string.IsNullOrEmpty(reason) ? $"exit {process.ExitCode}" : reason;
                throw new InvalidDataException($"Genshin indexer failed ({detail}). Check the installation.");
            }

            string catalog = Path.Combine(outDir, "genshin.json");
            string bin = Path.Combine(outDir, "genshin.bin");
            if (!File.Exists(catalog) || !GenshinBinMatches(bin, blocks))
                throw new InvalidDataException("Genshin indexer did not produce a matching catalog.");
            return catalog;
        }

        internal static string FindCatalogPath(string key, string data, string assets)
        {
            string tools = ToolsDir;
            if (key == "zzz")
            {
                string p = Path.Combine(tools, "ZZZ", "zzz.json");
                return ValidCatalogFile(p, 2 << 20) ? p : null;
            }
            if (key == "genshin")
            {
                return GenshinCatalogFor(data, tools);
            }

            foreach (string input in new[] { assets, data })
            {
                if (string.IsNullOrWhiteSpace(input) || !Directory.Exists(input)) continue;
                var root = new DirectoryInfo(input);
                if ((root.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (root.Parent != null && root.Parent.Name.Equals("cache", StringComparison.OrdinalIgnoreCase) &&
                    (root.Name.Equals("re_samples", StringComparison.OrdinalIgnoreCase) ||
                     root.Name.Equals("models", StringComparison.OrdinalIgnoreCase)))
                    root = root.Parent;
                foreach (string cand in new[]
                {
                    Path.Combine(root.FullName, "cache", "catalog.json"),
                    Path.Combine(root.FullName, "catalog.json"),
                })
                {
                    if (ValidCatalogFile(cand, 32 << 20)) return cand;
                }
            }
            return null;
        }

        static bool ValidCatalogFile(string path, long maxBytes)
        {
            try
            {
                var info = new FileInfo(path);
                return info.Exists && info.Length > 0 && info.Length <= maxBytes &&
                       (info.Attributes & FileAttributes.ReparsePoint) == 0;
            }
            catch { return false; }
        }

        internal static List<CatalogRow> ReadCatalog(string key, string catalogPath)
        {
            var rows = new List<CatalogRow>();
            if (string.IsNullOrEmpty(catalogPath) || !File.Exists(catalogPath)) return rows;
            string expected = GameId(key);
            if (string.IsNullOrEmpty(expected)) return rows;
            try
            {
                byte[] bytes = File.ReadAllBytes(catalogPath);
                using var reader = JsonReaderWriterFactory.CreateJsonReader(
                    bytes, new XmlDictionaryReaderQuotas { MaxDepth = 32, MaxStringContentLength = 1 << 20 });
                var doc = XElement.Load(reader);
                string game = (string)doc.Element("game") ?? (string)doc.Element("Game");
                if (!string.Equals(game, expected, StringComparison.OrdinalIgnoreCase)) return rows;
                var modelsEl = doc.Element("models") ?? doc.Element("Models");
                if (modelsEl == null) return rows;

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int rowIndex = 0;
                foreach (var item in modelsEl.Elements())
                {
                    rowIndex++;
                    string cat = (string)item.Element("category") ?? (string)item.Element("Category");
                    if (!string.Equals(cat, "character", StringComparison.OrdinalIgnoreCase)) continue;

                    string id = (string)item.Element("id") ?? (string)item.Element("Id");
                    string name = (string)item.Element("name") ?? (string)item.Element("Name");
                    if (string.IsNullOrWhiteSpace(id) || id.Length > 160 ||
                        string.IsNullOrWhiteSpace(name) || name.Length > 160) continue;

                    var skinnedEl = item.Element("hasSkinnedMesh") ?? item.Element("HasSkinnedMesh");
                    if (skinnedEl != null && string.Equals((string)skinnedEl, "false", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string assetClass = (string)item.Element("assetClass") ?? (string)item.Element("AssetClass");
                    if (!string.IsNullOrEmpty(assetClass) && !string.Equals(assetClass, "SkeletalMesh", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (key == "silver-palace" && name.IndexOf("_Body", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    if (ModelCast.IsChibi(id) || ModelCast.IsChibi(name)) continue;
                    if (!seen.Add(id)) continue;

                    rows.Add(new CatalogRow
                    {
                        Id = id,
                        Name = name,
                        CatalogPath = catalogPath,
                        RowNumber = "#" + rowIndex.ToString("D4"),
                    });
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ProSek] Cannot read catalog for {expected}: {ex.Message}");
            }
            return rows;
        }

        static string Quote(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Contains("\"") || value.Any(char.IsControl))
                throw new ArgumentException("Invalid character import argument.");
            return "\"" + value.Replace('\\', '/') + "\"";
        }

        // Keep one complete, immutable icon set per game revision. No install paths or credentials in the cache.
        internal static string WuWaRoster(string data)
        {
            var paks = new DirectoryInfo(Path.Combine(data, "Client", "Content", "Paks"));
            var stamp = new StringBuilder();
            foreach (var file in paks.EnumerateFiles("*.pak").OrderBy(f => f.Name, StringComparer.Ordinal))
                stamp.Append(file.Name).Append(':').Append(file.Length).Append(':').Append(file.LastWriteTimeUtc.Ticks).Append(';');
            return Path.Combine(SharedCache("wuwa"), "roster-v1-" + ModelId(stamp.ToString()));
        }

        internal static bool HasRoster(string folder)
        {
            var icons = Path.Combine(folder, "icons");
            var marker = Path.Combine(folder, "complete");
            if (!Directory.Exists(icons) || !File.Exists(marker) || !File.Exists(Path.Combine(icons, "db_role.db")) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(icons) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(marker).Length > 8 || !int.TryParse(File.ReadAllText(marker), out int expected) || expected <= 0) return false;
            return new DirectoryInfo(icons).EnumerateFiles("*.png").Take(1025).Count(f => f.Length > 0 && f.Length <= (4 << 20)) == expected;
        }

        internal static void PrepareRoster(string tools, string data, string dest, CancellationToken token)
        {
            if (!IsGameInstall("wuwa", data) || HasRoster(dest)) return;
            RunReader(tools, SharedCache("wuwa"), "wuwa", data, " --portraits roster", token, output =>
            {
                string icons = Path.Combine(output, "icons");
                int count = Directory.EnumerateFiles(icons, "*.png").Take(1025).Count();
                if (count < 1 || count > 1024 || !File.Exists(Path.Combine(icons, "db_role.db")))
                    throw new InvalidDataException("No usable roster icons.");
                File.WriteAllText(Path.Combine(output, "complete"), count.ToString());
                if (HasRoster(dest)) return;
                if (Directory.Exists(dest))
                {
                    if ((File.GetAttributes(dest) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked roster directory.");
                    Directory.Move(dest, dest + ".incomplete-" + Guid.NewGuid().ToString("N"));
                }
                Directory.Move(output, dest);
            });
        }

        internal static string Prepare(string key, string gameDir, string catalogPath, string id, CancellationToken token)
        {
            return Prepare(ToolsDir, CacheDir(key), key, gameDir, catalogPath, id, token);
        }

        // Run off the Unity main thread (or synchronously during headless CLI preview).
        // Publishes a complete GMDL v1 package atomically via sibling folder rename.
        internal static string Prepare(string tools, string cache, string key, string data, string catalog, string id, CancellationToken token)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new PlatformNotSupportedException("Direct game package readers require Windows.");
            if (string.IsNullOrWhiteSpace(data) || !Path.IsPathRooted(data) ||
                data.Replace('\\', '/').StartsWith("//", StringComparison.Ordinal) || !Directory.Exists(data))
                throw new DirectoryNotFoundException("Choose the game installation folder in Game Data Locations.");
            if (string.IsNullOrWhiteSpace(catalog) || !File.Exists(catalog))
                throw new FileNotFoundException("Missing model catalog for " + Project(key) + ".");
            if (string.IsNullOrEmpty(id) || id.Length > 160 ||
                id.Any(c => c > 127 || (!char.IsLetterOrDigit(c) && c != '_' && c != '-')))
                throw new InvalidDataException("Invalid catalog ID.");
            if (ModelCast.IsChibi(id))
                throw new InvalidDataException(ModelCast.ChibiError);

            string dest = Path.Combine(cache, ModelId(id));
            string existingManifest = Path.Combine(dest, "model.json");
            if (File.Exists(existingManifest) &&
                File.Exists(Path.Combine(dest, "skeleton.json")) &&
                File.Exists(Path.Combine(dest, "materials.json")))
                return dest;

            RunReader(tools, cache, key, data, " --catalog " + Quote(catalog) + " --extract " + Quote(id), token, output =>
            {
                var file = new FileInfo(Path.Combine(output, "model.json"));
                if (!file.Exists || file.Length > (2 << 20) || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !File.Exists(Path.Combine(output, "skeleton.json")) || !File.Exists(Path.Combine(output, "materials.json")))
                    throw new InvalidDataException("Reader returned an incomplete GMDL package.");
                if (string.IsNullOrEmpty(GmdlImport.Title(file.FullName, out string pkgId)))
                    throw new InvalidDataException("Reader returned an unsupported or chibi model package.");
                if (!string.Equals(pkgId, id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Reader returned the wrong character package.");
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(dest))
                {
                    if (File.Exists(existingManifest)) return;
                    Directory.Delete(dest, true);
                }
                Directory.Move(output, dest);
            });
            return dest;
        }

        static void RunReader(string tools, string cache, string key, string data, string operation, CancellationToken token, Action<string> publish)
        {
            string project = Project(key);
            if (!Path.IsPathRooted(data) || data.Replace('\\', '/').StartsWith("//", StringComparison.Ordinal))
                throw new InvalidDataException("Expected local game directory.");
            string runtime = Path.Combine(tools, "dotnet", "dotnet.exe");
            string worker = (key == "zzz" || key == "genshin") ? "StarRail" : project;
            string reader = Path.Combine(tools, "readers", worker, "UmaViewer.Import." + worker + ".dll");
            if (!File.Exists(runtime) || !File.Exists(reader))
                throw new FileNotFoundException("Local model readers are not staged under tools/model_import/.local.");

            for (var dir = new DirectoryInfo(cache); dir != null; dir = dir.Parent)
                if ((dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) ||
                    dir.FullName.Equals(new DirectoryInfo(data).FullName, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Expected an independent local cache directory.");

            Directory.CreateDirectory(cache);
            string work = Path.Combine(cache, ".import-" + Guid.NewGuid().ToString("N"));
            string output = Path.Combine(work, "result");
            string args = Quote(reader) + " --game-dir " + Quote(data) + operation + " --out " + Quote(output);

            if (worker != "StarRail")
            {
                string settings = Path.Combine(tools, "settings", project);
                args += " --keys " + Quote(Path.Combine(settings, "reader.json"));
                args += " --oodle " + Quote(Path.Combine(tools, "readers", project, "oodle-data-shared.dll"));
                if (key == "silver-palace")
                {
                    args += " --usmap " + Quote(Path.Combine(settings, "mapping.usmap"));
                    string extra = Path.Combine(settings, "extra.json");
                    if (File.Exists(extra)) args += " --settings-extra " + Quote(extra);
                }
            }

            var start = new ProcessStartInfo(runtime, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = work,
            };
            start.EnvironmentVariables["TEMP"] = start.EnvironmentVariables["TMP"] = work;
            start.EnvironmentVariables["DOTNET_ROOT"] = Path.GetDirectoryName(runtime);
            start.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";

            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(work);
            try
            {
                using var process = Process.Start(start) ?? throw new IOException("Unable to start local model reader.");
                var stderr = new StringBuilder();
                process.ErrorDataReceived += (_, e) => { if (e.Data != null && stderr.Length < 1024) stderr.AppendLine(e.Data); };
                process.OutputDataReceived += (_, _) => { };
                process.BeginErrorReadLine();
                process.BeginOutputReadLine();

                var timer = Stopwatch.StartNew();
                while (!process.WaitForExit(200))
                {
                    if (!token.IsCancellationRequested && timer.Elapsed.TotalMinutes < 4) continue;
                    if (!process.HasExited)
                    {
                        try { process.Kill(); } catch { }
                        process.WaitForExit(5000);
                    }
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("Model import timed out.");
                }
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    string reason = stderr.ToString().Trim();
                    string detail = string.IsNullOrEmpty(reason) ? $"exit {process.ExitCode}" : reason;
                    throw new InvalidDataException($"{project} reader failed ({detail}). Check game folder and version.");
                }

                token.ThrowIfCancellationRequested();
                publish(output);
            }
            finally
            {
                try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
            }
        }
    }
}
