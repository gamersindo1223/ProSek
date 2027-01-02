using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ProSek.Core;
using UnityEngine;

namespace ProSek.Viewer
{
    // Index metadata lazily, once per store. A manifest entry alone isn't enough:
    // FindCachedBundlesWithPrefix also verifies that each file exists locally.
    internal sealed class NativeWardrobe
    {
        [Serializable] internal sealed class Item
        {
            public string part, spec, name;
            public int[] owners = null;
            public string Label => string.IsNullOrEmpty(name) ? spec : spec + " · " + name;
        }

        [Serializable] sealed class Catalog
        {
            public int version = 0;
            public Item[] items = null;
        }

        static readonly string Body = PjskPaths.Prefix("character_body_v2");
        static readonly string Face = PjskPaths.Prefix("character_face_v2");
        static readonly string Head = PjskPaths.Prefix("character_head_optional_v2");
        static readonly string LegacyHead = PjskPaths.Prefix("character_head_optional");
        readonly PjskMaster _master;
        readonly PjskBundleLoader _loader;
        readonly List<int> _characters = new List<int>();
        readonly Dictionary<(int, string), List<Item>> _parts = new Dictionary<(int, string), List<Item>>();
        bool _loaded;

        internal NativeWardrobe(PjskMaster master, PjskBundleLoader loader)
        {
            _master = master;
            _loader = loader;
        }

        internal List<int> Characters { get { Load(); return _characters; } }

        internal string Name(int id)
        {
            int baseId = _master.ResolveBaseCharacterId(id);
            var c = _master.Character(baseId);
            if (c == null) return id > 0 ? $"Character {id}" : "Original";
            string name = string.IsNullOrWhiteSpace(c.givenNameEnglish) ? c.FullName.Trim() : c.givenNameEnglish;
            return baseId == id ? name : name + " " + id;
        }

        internal List<Item> Options(int id, string part)
        {
            Load();
            return ListFor(_master.ResolveBaseCharacterId(id), part);
        }

        internal bool Available(int id) => Options(id, "body").Count > 0 && Options(id, "face").Count > 0;
        internal bool Contains(int id, string part, string spec) => !string.IsNullOrEmpty(spec) && Options(id, part).Exists(x => x.spec == spec);

        List<Item> ListFor(int id, string part)
        {
            if (!_parts.TryGetValue((id, part), out var list)) _parts[(id, part)] = list = new List<Item>();
            return list;
        }

        IEnumerable<Item> ReadCatalog()
        {
            foreach (var root in new[] { _loader.Store.Root, _loader.Store.FallbackRoot, Application.persistentDataPath, Application.streamingAssetsPath })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string path = Path.Combine(root, "prosek", "wardrobe.json");
                if (!File.Exists(path)) continue;
                try
                {
                    var catalog = JsonUtility.FromJson<Catalog>(File.ReadAllText(path));
                    if (catalog?.version == 1 && catalog.items != null) return catalog.items;
                }
                catch (Exception ex) { Debug.LogWarning("[ProSek] Skipping wardrobe metadata: " + ex.GetType().Name); }
            }
            return Array.Empty<Item>();
        }

        void Load()
        {
            if (_loaded || _loader == null || _master == null) return;
            _loaded = true;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string prefix in new[] { Body, Face, Head, LegacyHead })
                names.UnionWith(_loader.FindCachedBundlesWithPrefix(prefix));
            var seen = new HashSet<(int, string, string)>();
            void Add(int owner, Item item)
            {
                int cid = _master.ResolveBaseCharacterId(owner);
                if (_master.Character(cid) == null || !seen.Add((cid, item.part, item.spec))) return;
                ListFor(cid, item.part).Add(item);
            }
            foreach (var item in ReadCatalog())
            {
                if (item?.owners == null || string.IsNullOrEmpty(item.spec)) continue;
                if (item.part == "head")
                {
                    if (!names.Contains(Head + item.spec) && !names.Contains(LegacyHead + item.spec)) continue;
                }
                else if ((item.part != "body" && item.part != "face") || !names.Contains((item.part == "body" ? Body : Face) + item.spec)) continue;
                foreach (int owner in item.owners) Add(owner, item);
            }
            // Some shipped faces have no costume table entry. Only direct per-unit
            // prefabs have an unambiguous owner. Never assume 99/shared or a head
            // accessory is universal when the optional compatibility file is absent.
            foreach (string name in names.OrderBy(n => n, StringComparer.Ordinal))
            {
                bool body = name.StartsWith(Body, StringComparison.Ordinal);
                if (!body && !name.StartsWith(Face, StringComparison.Ordinal)) continue;
                string spec = name.Substring((body ? Body : Face).Length);
                string[] pieces = spec.Split('/');
                if (pieces.Length < 2 || !int.TryParse(pieces[0], out int owner)) continue;
                var ch = _master.Character(_master.ResolveBaseCharacterId(owner));
                if (ch == null) continue;
                if (body && (pieces.Length != 3 || string.IsNullOrEmpty(ch.figure) ||
                    !pieces[2].StartsWith(ch.figure, StringComparison.Ordinal))) continue;
                var unit = _master.CharacterUnits.FirstOrDefault(c => c.id == owner);
                Add(owner, new Item { part = body ? "body" : "face", spec = spec, name = unit?.unit });
            }
            foreach (var ch in _master.Characters.OrderBy(c => c.id))
                if (Available(ch.id)) _characters.Add(ch.id);
        }
    }
}
