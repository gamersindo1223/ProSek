using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LibMMD.Unity3D;
using UnityEngine;

namespace ProSek.Viewer
{
    // PMX 2.0 has no humanoid roles. Keep both bone names (including the short
    // PMX/VMD identity) intact and use its optional English comment for the map.
    internal static class PmxHumanoid
    {
        const string Prefix = "ProSekHumanoid/1:";
        static readonly HashSet<string> Roles = new(Enum.GetNames(typeof(HumanBodyBones)), StringComparer.OrdinalIgnoreCase)
        {
            // VRM 1 uses metacarpal/proximal/distal rather than Unity's thumb labels.
            "leftThumbMetacarpal", "rightThumbMetacarpal"
        };

        static bool Supported(string role) => role != null && role.Length <= 48 &&
            !role.Equals(nameof(HumanBodyBones.LastBone), StringComparison.OrdinalIgnoreCase) &&
            (Roles.Contains(role) || MMDModel.Unity_MMDBoneNameDictionary.ContainsKey(role)); // MMD's spaced finger labels

        internal static string Encode(GameObject root, Dictionary<Transform, int> exported, Func<Transform, int> joint)
        {
            // The visible actor can wrap the actual imported rig. Joint collection
            // already included the ancestors of participating meshes, not stale picks.
            PmxVrmAssets rig = null;
            foreach (var candidate in root.GetComponentsInChildren<PmxVrmAssets>(true))
            {
                if (candidate.Bones.Count == 0 || !exported.ContainsKey(candidate.transform)) continue;
                if (rig) return ""; // A multi-actor scene has no single humanoid.
                rig = candidate;
            }
            if (!rig) return "";
            var rows = new List<string>();
            foreach (var pair in rig.Bones.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!Supported(pair.Key) || !pair.Value || !pair.Value.IsChildOf(rig.transform)) continue;
                int index = joint(pair.Value); // also include unweighted end joints
                rows.Add(pair.Key + "=" + index.ToString(CultureInfo.InvariantCulture));
            }
            string comment = rows.Count == 0 ? "" : Prefix + string.Join(";", rows);
            if (comment.Length > 4096) throw new InvalidDataException("Oversized PMX humanoid map.");
            return comment;
        }

        internal static bool Restore(string comment, Transform[] bones, Dictionary<string, Transform> aliases)
        {
            if (comment == null || !comment.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            if (comment.Length > 4096) throw new InvalidDataException("Oversized PMX humanoid map.");
            var map = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            foreach (string row in comment.Substring(Prefix.Length).Split(';'))
            {
                int split = row.IndexOf('=');
                if (split <= 0 || !Supported(row.Substring(0, split)) ||
                    !int.TryParse(row.Substring(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                    (uint)index >= bones.Length || !map.TryAdd(row.Substring(0, split), bones[index]))
                    throw new InvalidDataException("Invalid PMX humanoid map.");
            }
            // Do not augment an authoritative map with guesses based on helper names.
            aliases.Clear();
            foreach (var pair in map) aliases.Add(pair.Key, pair.Value);
            return true;
        }
    }
}
