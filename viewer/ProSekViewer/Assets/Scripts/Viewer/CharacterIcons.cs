using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;

namespace ProSek.Viewer
{
    // One local index per Cast scan. Never walk an install or use a catalog string as a file path.
    internal sealed class CharacterIcons
    {
        readonly Dictionary<string, string> files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> mapped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly string game;
        static readonly string[] RoleHeads = { "IconRoleHead256", "IconRoleHead175", "IconRoleHead150", "IconRoleHeadCircle256", "IconRoleHead80" };

        internal CharacterIcons(string key, IEnumerable<string> roots)
        {
            game = key;
            var folders = new List<string>();
            foreach (string root in roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!ReadableDirectory(root)) continue;
                string dir = new DirectoryInfo(root).Name.Equals("icons", StringComparison.OrdinalIgnoreCase)
                    ? root : Path.Combine(root, "icons");
                if (!ReadableDirectory(dir)) continue;
                folders.Add(dir);
                Index(dir);
                if (game == "wuwa")
                {
                    foreach (string folder in RoleHeads) Index(Path.Combine(dir, folder));
                }
                else if (game == "honkai")
                {
                    Index(Path.Combine(dir, "AvatarRoundIcon"));
                    Index(Path.Combine(dir, "AvatarIcon"));
                    string sprites = Path.Combine(dir, "SpriteOutput");
                    if (ReadableDirectory(sprites))
                    {
                        Index(Path.Combine(sprites, "AvatarRoundIcon"));
                        Index(Path.Combine(sprites, "AvatarIcon"));
                    }
                }
            }
            if (files.Count == 0) return;
            foreach (string dir in folders)
            {
                try
                {
                    if (game == "wuwa") ReadRoleSkins(Path.Combine(dir, "db_role.db"));
                    if (game == "honkai") ReadAvatarConfig(Path.Combine(dir, "AvatarConfig.json"));
                }
                catch (Exception e) { Debug.LogWarning($"[ProSek] Skipping {game} icon metadata: {e.Message}"); }
            }
        }

        static bool ReadableDirectory(string path)
        {
            try { return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
            catch (Exception) { return false; }
        }

        static bool ReadableFile(FileInfo file, long limit) => file.Exists &&
            (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length > 0 && file.Length <= limit;

        void Index(string dir)
        {
            if (!visited.Add(dir) || !ReadableDirectory(dir)) return;
            try
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles().Take(8192))
                {
                    if (!f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || !ReadableFile(f, 4 << 20)) continue;
                    files.TryAdd(Path.GetFileNameWithoutExtension(f.Name), f.FullName);
                }
            }
            catch (Exception e) { Debug.LogWarning($"[ProSek] Cannot index {game} icons: {e.Message}"); }
        }

        string Lookup(string stem) => !string.IsNullOrEmpty(stem) && files.TryGetValue(stem, out string file) ? file : null;

        // The skin rows connect the full model directory (not the localized name) to the head art.
        // roleinfo also contains NPCs sharing placeholder models, so do not join on those rows.
        void ReadRoleSkins(string path)
        {
            if (!ReadableFile(new FileInfo(path), 64 << 20)) return;
            using var db = UmaInstall.Db.OpenPlain(path);
            foreach (var row in db.Rows("SELECT BinData FROM roleskin WHERE length(BinData) BETWEEN 1 AND 65536 LIMIT 4096"))
            {
                string data = Encoding.ASCII.GetString(db.PlainBlob(row, 0));
                var role = Regex.Match(data, @"/Game/Aki/Character/Role/(\w+/\w+/\w+)/");
                if (!role.Success) continue;
                foreach (string folder in RoleHeads)
                {
                    // Older 150px head icons do not always have the _UI suffix.
                    string icon = Lookup(Regex.Match(data, @"/(T_" + folder + @"_\w+)").Groups[1].Value);
                    if (icon == null) continue;
                    mapped.TryAdd("Aki_Character_Role_" + role.Groups[1].Value.Replace('/', '_'), icon);
                    break;
                }
            }
        }

        // Accept an array or a dictionary keyed by avatar ID. Only look up basenames in our index.
        void ReadAvatarConfig(string path)
        {
            if (!ReadableFile(new FileInfo(path), 8 << 20)) return;
            using var reader = JsonReaderWriterFactory.CreateJsonReader(File.ReadAllBytes(path),
                new XmlDictionaryReaderQuotas { MaxDepth = 32, MaxStringContentLength = 1 << 16 });
            foreach (var row in XElement.Load(reader).Elements())
            {
                string prefix = (string)row.Element("AvatarVOPrefix");
                string prefab = (string)row.Element("AvatarPrefabPath") ?? (string)row.Element("PrefabPath") ?? "";
                var match = Regex.Match(prefab, @"/Avatar/([^/]+)/", RegexOptions.IgnoreCase);
                string key = match.Success ? match.Groups[1].Value : prefix;
                if (string.IsNullOrWhiteSpace(key)) continue;
                foreach (string field in new[] { "AvatarRoundIconPath", "AvatarIconPath", "AvatarID" })
                {
                    string value = (string)row.Element(field);
                    if (string.IsNullOrEmpty(value)) continue;
                    string stem = Path.GetFileNameWithoutExtension(value.Replace('\\', '/'));
                    string icon = Lookup(stem);
                    if (icon == null) continue;
                    mapped.TryAdd(key.Replace("_", "").Replace(" ", ""), icon);
                    break;
                }
            }
        }

        internal string Find(string id, string variant, string character)
        {
            if (files.Count == 0) return null;
            string exact = Lookup(id);
            if (exact != null) return exact;
            if (!string.IsNullOrEmpty(id))
            {
                if (game == "genshin")
                {
                    var avatar = Regex.Match(id, @"^Avatar_[^_]+_[^_]+_(.+)$", RegexOptions.IgnoreCase);
                    if (avatar.Success)
                    {
                        string stem = "UI_AvatarIcon_" + avatar.Groups[1].Value;
                        string icon = Lookup(stem) ?? Lookup(Regex.Replace(stem, @"(?:Costume.+|RP\d+)$", "", RegexOptions.IgnoreCase));
                        if (icon != null) return icon;
                    }
                }
                else if (game == "wuwa")
                {
                    int cut = id.IndexOf("_Model_", StringComparison.OrdinalIgnoreCase);
                    if (cut > 0 && mapped.TryGetValue(id.Substring(0, cut), out string icon)) return icon;
                }
                string hashed = Lookup(CharacterImport.ModelId(id));
                if (hashed != null) return hashed;
            }
            string name = (character ?? "").Replace(" ", "").Replace("_", "");
            if (game == "honkai" && mapped.TryGetValue(name, out string mappedIcon)) return mappedIcon;
            return Lookup(variant) ?? Lookup(character) ?? Lookup(name);
        }
    }
}
