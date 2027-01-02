using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ProSek.Core
{
    // Small metadata-only delta for a newer collection. Never trust paths, stage defaults,
    // readiness or release permissions from a catalog supplement.
    [Serializable]
    internal sealed class LocalMvSongs
    {
        [Serializable] internal sealed class Row
        {
            public int id, releaseConditionId;
            public string title, artist, pronunciation, jacket;
            public float fillerSec;
            public int[] mvCharacters;
            public VocalInfo[] vocals;
        }
        public int version;
        public string baseSource, assetVersion, dataVersion;
        public Row[] songs;
        const int MaxBytes = 1024 * 1024;
        static bool ValidId(int id) => id > 0 && id <= 99999999;
        static bool Key(string value) => !string.IsNullOrEmpty(value) && Regex.IsMatch(value, @"\A[a-zA-Z0-9_-]{1,96}\z");
        static bool Text(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256 && !value.Any(char.IsControl);

        internal static SongInfo[] Parse(string json, MasterData master)
        {
            var doc = JsonUtility.FromJson<LocalMvSongs>(json);
            if (doc == null || doc.version != 1 || !Text(doc.baseSource) || doc.baseSource != master.source ||
                !Version.TryParse(doc.assetVersion, out var asset) || !Version.TryParse(doc.dataVersion, out var data) ||
                asset.Major != data.Major || asset.Minor != data.Minor || asset.Build != data.Build ||
                doc.songs == null || doc.songs.Length > 512) throw new InvalidDataException("Incompatible MV song metadata");
            var ids = new HashSet<int>(master.songs.Where(s => s != null).Select(s => s.id));
            var additions = new List<SongInfo>();
            foreach (var row in doc.songs)
            {
                if (row == null || !ValidId(row.id) || !ids.Add(row.id) || !Text(row.title) || !Text(row.artist) ||
                    !Key(row.jacket) || !ValidId(row.releaseConditionId) || !float.IsFinite(row.fillerSec) || row.fillerSec <= 0 ||
                    row.mvCharacters == null || row.mvCharacters.Length is < 1 or > 128 || !row.mvCharacters.All(ValidId) ||
                    row.vocals == null || row.vocals.Length is < 1 or > 128 ||
                    row.vocals.Any(v => v == null || !ValidId(v.id) || !Key(v.type) || !Key(v.assetbundleName)) ||
                    row.vocals.Select(v => v.id).Distinct().Count() != row.vocals.Length)
                    throw new InvalidDataException("Invalid or conflicting MV song");
                additions.Add(new SongInfo
                {
                    id = row.id, title = row.title, artist = row.artist, pronunciation = row.pronunciation,
                    hasMv = true, fillerSec = row.fillerSec, vocals = row.vocals, mvCharacters = row.mvCharacters,
                    dancerCount = row.mvCharacters.Length, jacket = row.jacket, jacketBundle = PjskPaths.Jacket(row.jacket),
                    cameraBundle = PjskPaths.Timeline(row.id, "camera"), characterBundle = PjskPaths.Timeline(row.id, "character"),
                    mvDataBundle = PjskPaths.MvData(row.id), supplementVersion = doc.dataVersion,
                    releaseConditionId = row.releaseConditionId
                });
            }
            return additions.ToArray();
        }

        internal static void Append(MasterData master, PjskStore store)
        {
            foreach (var root in new[] { store.Root, store.FallbackRoot })
            {
                if (string.IsNullOrEmpty(root)) continue;
                var file = Path.Combine(root, "prosek", "mv_local_songs.json");
                if (!File.Exists(file)) continue;
                try
                {
                    using var stream = File.OpenRead(file);
                    if (stream.Length > MaxBytes) throw new InvalidDataException("Oversize MV song metadata");
                    using var reader = new StreamReader(stream);
                    var added = Parse(reader.ReadToEnd(), master);
                    master.songs = master.songs.Concat(added).ToArray();
                    if (master.counts != null) master.counts.songs = master.songs.Length;
                    Debug.Log($"[ProSek] Local MV songs: {added.Length} additions, {master.songs.Length} total");
                    return;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidDataException)
                {
                    Debug.LogWarning("[ProSek] Ignored song supplement: " + e.Message);
                }
            }
        }
    }
}
