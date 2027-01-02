using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ProSek.Core
{
    /// <summary>Additional local MV names and edges. Never replace rows from the main manifest.</summary>
    [Serializable]
    internal sealed class LocalMvIndex
    {
        [Serializable]
        internal sealed class Row
        {
            public string name;
            public long size;
            public string[] deps;
        }

        public string baseVersion;
        public Row[] bundles;

        const int MaxBytes = 4 * 1024 * 1024;
        static readonly Regex MvName = new Regex(@"\A(?:live_pv/(?:mv_data/[0-9]{4,8}|timeline/[0-9]{4,8}/(?:camera|character|cutin|effect|light|penlight|stage)|model/(?:stage|stage_decoration|stage_override_texture|camera_decoration|mesh_flare_para/textures|height_fog|music_item|penlight)/[0-9]{4,8})|streaming_live/model/stage_object/[a-z0-9_]+)\z");

        internal static Row[] Read(PjskStore store, string version, IEnumerable<string> names)
        {
            if (store == null || string.IsNullOrEmpty(version)) return Array.Empty<Row>();
            foreach (string root in new[] { store.Root, store.FallbackRoot })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string path = Path.Combine(root, "prosek", "mv_local_index.json");
                if (!File.Exists(path)) continue;
                try
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length > MaxBytes) throw new InvalidDataException("Index exceeds 4 MiB");
                    using var reader = new StreamReader(stream);
                    var rows = Parse(reader.ReadToEnd(), version, names, store.Exists);
                    int edges = 0;
                    foreach (var row in rows) edges += row.deps?.Length ?? 0;
                    Debug.Log($"[ProSek] local MV index: {rows.Length} additions, {edges} dependency links");
                    return rows;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                    e is InvalidDataException || e is ArgumentException)
                {
                    Debug.LogWarning($"[ProSek] Ignored local MV index: {e.Message}");
                }
            }
            return Array.Empty<Row>();
        }

        internal static Row[] Parse(string json, string version, IEnumerable<string> names, Func<string, bool> exists)
        {
            var index = JsonUtility.FromJson<LocalMvIndex>(json);
            if (string.IsNullOrEmpty(version) || index?.baseVersion != version || index.bundles == null ||
                index.bundles.Length > 4096) throw new InvalidDataException("Invalid or incompatible MV index");

            var known = new HashSet<string>(names, StringComparer.Ordinal);
            var rows = new List<Row>();
            // The sidecar is dependency-first. A stale file can only suppress itself and its dependants.
            foreach (var row in index.bundles)
            {
                if (row == null || string.IsNullOrEmpty(row.name) || row.name.Length > 160 ||
                    !MvName.IsMatch(row.name) || known.Contains(row.name) || row.size <= 0 ||
                    (row.deps?.Length ?? 0) > 256 || !exists(row.name)) continue;
                if (row.deps != null && !Array.TrueForAll(row.deps, dep => known.Contains(dep) &&
                    !string.IsNullOrEmpty(dep) && (dep.StartsWith("live_pv/", StringComparison.Ordinal) ||
                    dep.StartsWith("shader/", StringComparison.Ordinal) ||
                    dep.StartsWith("streaming_live/model/stage_object/", StringComparison.Ordinal)))) continue;
                known.Add(row.name);
                rows.Add(row);
            }
            return rows.ToArray();
        }
    }
}
