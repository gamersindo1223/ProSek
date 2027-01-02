using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Setup = Sekai.Core.MusicVideoData;

namespace ProSek.Core
{
    public partial class PjskBundleLoader
    {
        sealed class Entry
        {
            public Setup Data;
            public bool Checked, Json;
            public string Issue;
        }
        readonly Dictionary<int, Entry> _setups = new();
        readonly Dictionary<int, string> _embedded = new();
        string[] _setupDirs;
        string _setupRepo;

        // Cache metadata only, not the song's model or timelines. Do not open a bundle just
        // to draw the library. Native records take precedence when the song is selected.
        internal void IndexSetups(PjskMaster master)
        {
            ClearSetups();
            if (master.Data.setupRecords != null)
                foreach (var group in master.Data.setupRecords.Where(r => r != null && r.id > 0).GroupBy(r => r.id))
                    if (group.Count() == 1) _embedded.Add(group.Key, group.First().json);
            foreach (var song in master.Songs)
                if (song != null && song.hasMv) RefreshSetup(song, false);
        }

        IEnumerable<string> SetupDirs()
        {
            yield return Path.Combine(Store.Root, "prosek", "mv_data");
            yield return Path.Combine(Application.persistentDataPath, "prosek", "mv_data");
            if (!string.IsNullOrEmpty(Store.FallbackRoot)) yield return Path.Combine(Store.FallbackRoot, "prosek", "mv_data");
            yield return Path.Combine(Application.streamingAssetsPath, "prosek", "mv_data");
        }

        IEnumerable<Func<string>> Sources(int id)
        {
            _setupDirs ??= SetupDirs().Distinct().Where(Directory.Exists).ToArray();
            string name = $"{id:0000}.json";
            foreach (var dir in _setupDirs)
            {
                string file = Path.Combine(dir, name);
                if (File.Exists(file)) yield return () => ReadSetup(file);
            }
            if (_embedded.TryGetValue(id, out string text)) yield return () => text;
            string repo = _setupRepo ??= PjskStore.FindRepoRoot() ?? string.Empty;
            if (string.IsNullOrEmpty(repo)) yield break;
            string path = Path.Combine(repo, "catalog", "mv_data", name);
            if (File.Exists(path)) yield return () => ReadSetup(path);
        }

        static string ReadSetup(string file)
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > MvSetup.MaxBytes) throw new InvalidDataException("Oversize setup");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        Entry Resolve(int id, bool open)
        {
            if (!_setups.TryGetValue(id, out var e)) _setups.Add(id, e = new Entry());
            if (e.Checked && (e.Data || ReferenceEquals(e.Data, null))) return e;
            var path = PjskPaths.MvData(id);
            bool cached = Store.Exists(path);
            e.Checked = open || !cached;
            if (open && cached)
            {
                try
                {
                    var native = MvSetup.Unique(LoadWithDependencies(path).LoadAllAssets<Setup>(), id);
                    if (native)
                    {
                        if (e.Json) MvSetup.Release(e.Data);
                        e.Data = native;
                        e.Json = false;
                        e.Issue = null;
                        return e;
                    }
                    e.Issue = "invalid or ambiguous bundle";
                }
                catch (Exception ex)
                {
                    e.Issue = "unreadable setup bundle";
                    Debug.LogWarning($"[ProSek] Setup {id:0000}: {ex.Message}");
                }
            }
            if (e.Data) return e;
            foreach (var read in Sources(id))
            {
                try
                {
                    e.Data = MvSetup.Parse(read(), id);
                    e.Json = true;
                    return e;
                }
                catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException || ex is InvalidDataException)
                {
                    e.Issue ??= "invalid setup JSON";
                    Debug.LogWarning($"[ProSek] Skipped setup {id:0000}: {ex.Message}");
                }
            }
            return e;
        }

        internal Setup LoadMvData(int id) => id > 0 ? Resolve(id, true).Data : null;

        internal void RefreshSetup(SongInfo song, bool open = true)
        {
            if (song == null || !song.hasMv) return;
            var entry = Resolve(song.id, open);
            song.setupChecked = entry.Checked;
            song.setupVerified = entry.Data != null;
            song.setupJson = entry.Json;
            song.setupIssue = entry.Issue;
            if (entry.Data) MvSetup.Apply(song, entry.Data, Store.Exists);
        }

        internal void ClearSetups()
        {
            foreach (var e in _setups.Values) if (e.Json) MvSetup.Release(e.Data);
            _setups.Clear();
            _embedded.Clear();
            _setupDirs = null;
        }
    }
}
