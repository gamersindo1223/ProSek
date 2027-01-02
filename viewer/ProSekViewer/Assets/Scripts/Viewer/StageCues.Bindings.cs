using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Sekai.Core.Live;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace ProSek.Viewer
{
    internal sealed partial class StageCues
    {
        // These are the viewer's instance names, not positions in the list of loaded roots.
        private static readonly Regex DecorationSlot = new Regex(
            @"^StageDecoration[ _-]*(?:\[(\d+)\]|(\d+))(?=$|[ /:])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // A label such as "Bank 02" can name Bank_2. Require the same stem:
        // neither a bare number nor Unity's automatic "(2)" is a controller ID.
        private static readonly Regex NumberedLabel = new Regex(@"^([^\d]+?)[ _-]*(\d+)$", RegexOptions.CultureInvariant);

        private static bool SameSlot(Match label, Transform marker)
        {
            var node = NumberedLabel.Match(marker.name);
            return node.Success && label.Groups[1].Value.Equals(node.Groups[1].Value, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(label.Groups[2].Value, out int a) && int.TryParse(node.Groups[2].Value, out int b) && a == b;
        }

        private bool RouteScope(TrackAsset track, out Transform scope, out string name, out string group)
        {
            scope = null;
            group = "";
            name = (track.name ?? "").Trim().Replace('\\', '/').Trim('/');
            for (var node = track; node; node = node.parent as TrackAsset)
            {
                string path = node == track ? name : (node.name ?? "").Trim().Replace('\\', '/').Trim('/');
                var slot = DecorationSlot.Match(path);
                int split = path.IndexOfAny(new[] { '/', ':' });
                string rootName = split < 0 ? path : path.Substring(0, split).Trim();
                if (slot.Success)
                {
                    if (!int.TryParse(slot.Groups[1].Value + slot.Groups[2].Value, out int index)) return false;
                    rootName = "StageDecoration" + index;
                    split = slot.Length;
                }
                bool stage = rootName.Equals("Stage", StringComparison.OrdinalIgnoreCase);
                // A generic Stage group can contain routes for several decorations.
                if (stage && node != track && split < 0) continue;
                bool camera = rootName.Equals("CameraDecoration", StringComparison.OrdinalIgnoreCase);
                var roots = _roots.Where(r => r && (stage ? _player && r == _player.StageRoot :
                    r.name.Equals(rootName, StringComparison.OrdinalIgnoreCase))).Distinct().Take(2).ToArray();
                if (slot.Success || camera || stage || roots.Length > 0)
                {
                    // A missing or duplicated explicit decoration must never fall through to a sibling.
                    if (roots.Length != 1) return false;
                    scope = roots[0].transform;
                    string rest = split < 0 ? "" : path.Substring(split).TrimStart(' ', '/', ':');
                    if (node == track) name = rest;
                    else if (rest.Length > 0) group = rest + (group.Length == 0 ? "" : "/" + group);
                    break;
                }
                if (node != track && path.Length > 0) group = path + (group.Length == 0 ? "" : "/" + group);
            }
            return true;
        }

        // Compare complete path components, not just the leaf. Transform.Find would silently
        // pick the first of two same-named siblings. A group can disambiguate repeated leaves.
        private static bool RoutePath(Transform node, string path, Transform anchor = null)
        {
            if (path.Length == 0) return false;
            var parts = path.Split('/');
            for (int i = parts.Length - 1; i >= 0; --i, node = node.parent)
                if (!node || !node.name.Equals(parts[i], StringComparison.OrdinalIgnoreCase)) return false;
            return !anchor || node == anchor;
        }

        private Dictionary<TrackAsset, Transform> CameraTargets(StageObjDrawCameraSelectTrack[] tracks)
        {
            var result = new Dictionary<TrackAsset, Transform>();
            if (tracks.Length == 0) return result;
            var markers = Children<StageObjDrawCameraSelectController>().Select(c => c.transform).Distinct().ToArray();
            var directors = Children<PlayableDirector>().Distinct().ToArray();
            var pending = new List<(TrackAsset track, Transform scope)>();
            foreach (var track in tracks)
            {
                var bound = directors.Select(d => d.GetGenericBinding(track))
                    .Select(b => b is GameObject g ? g.transform : (b as Component)?.transform)
                    .Where(t => t && _roots.Any(r => r && t.IsChildOf(r.transform))).Distinct().Take(2).ToArray();
                if (bound.Length > 0)
                {
                    if (bound.Length == 1) result.Add(track, bound[0]);
                    continue;
                }
                if (!RouteScope(track, out var scope, out string name, out string group)) continue;
                var local = markers.Where(m => !scope || m.IsChildOf(scope)).ToArray();
                // Markerless stages support explicit child bindings only, never the whole root.
                var candidates = local.Length > 0 ? local : Children<Transform>()
                    .Where(t => (!scope || t.IsChildOf(scope)) && !_roots.Contains(t.gameObject)).Distinct().ToArray();
                bool path = (track.name ?? "").IndexOfAny(new[] { '/', '\\' }) >= 0;
                var matches = candidates.Where(t => RoutePath(t, name, path ? scope : null)).ToArray();
                // A root-qualified short path may omit an intermediate container.
                // Prefer the direct path, then accept only a unique descendant match.
                if (matches.Length == 0 && path && scope)
                    matches = candidates.Where(t => RoutePath(t, name)).ToArray();
                if (matches.Length == 0 && local.Length > 0 && !name.Contains("/"))
                {
                    var numbered = NumberedLabel.Match(name);
                    if (numbered.Success) matches = local.Where(t => SameSlot(numbered, t)).ToArray();
                    if (matches.Length == 0)
                        matches = local.Where(t => name.EndsWith(":" + t.name, StringComparison.OrdinalIgnoreCase) ||
                            name.EndsWith(" " + t.name, StringComparison.OrdinalIgnoreCase)).ToArray();
                }
                // A default track label may live under a group named for the actual
                // controller. Strip unrelated outer groups, but never a qualified leaf.
                while (matches.Length != 1 && group.Length > 0 && !path)
                {
                    var grouped = matches.Length > 0 ? matches.Where(t => RoutePath(t, group + "/" + name)).ToArray()
                        : local.Where(t => RoutePath(t, group)).ToArray();
                    if (grouped.Length > 0) { matches = grouped; break; }
                    int slash = group.IndexOf('/');
                    if (slash < 0) break;
                    group = group.Substring(slash + 1);
                }
                if (matches.Length == 1) result.Add(track, matches[0]);
                else if (matches.Length == 0 && local.Length > 0 && !path) pending.Add((track, scope));
            }

            // Resolve all explicit bindings first. In particular, an anonymous first track
            // cannot steal the marker of a named last track. Never guess past a conflict.
            if (pending.Count == 0 || pending.Count + result.Count != tracks.Length) return result;
            var free = markers.Where(m => !result.Values.Any(t => m.IsChildOf(t) || t.IsChildOf(m))).ToList();
            foreach (var batch in pending.GroupBy(p => p.scope).OrderBy(b => b.Key ? 0 : 1))
            {
                var available = free.Where(m => !batch.Key || m.IsChildOf(batch.Key)).ToArray();
                if (!batch.Key && available.Length != batch.Count() && tracks.Length > 1)
                {
                    // Multiple decorations can ship unrelated controllers. Only accept an
                    // exact-size cohort on ONE root, consistent with every named binding.
                    var fits = _roots.Where(r => r && markers.Count(m => m.IsChildOf(r.transform)) == tracks.Length &&
                        result.Values.All(t => t.IsChildOf(r.transform))).Distinct().Take(2).ToArray();
                    if (fits.Length == 1) available = available.Where(m => m.IsChildOf(fits[0].transform)).ToArray();
                }
                if (available.Length == batch.Count())
                {
                    int i = 0;
                    foreach (var entry in batch) result.Add(entry.track, available[i++]);
                    if (available.Length > 1)
                        Debug.Log($"[ProSek] Stage camera: {available.Length} unnamed bindings by controller order ({(batch.Key ? batch.Key.name : "matching cohort")}).");
                }
                // Even a failed scoped group must not donate its markers to unrelated tracks.
                if (batch.Key) free.RemoveAll(m => m.IsChildOf(batch.Key));
            }
            return result;
        }
    }
}
