using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Timeline;

namespace ProSek.Viewer
{
    public partial class CharacterPlayer
    {
        internal enum MotionRole { Other, Body, Transition, Additive, Position, Face, Camera }

        internal sealed class MotionPart
        {
            internal MotionRole Role;
            internal string Key, File, Variant;
            internal AnimationClip Clip;
            internal TimelineClip Timing;
            internal AnimationTrack Track;
            internal (bool insert, int slot)? Actor;
            internal float End => Timing != null ? (float)Timing.end : Clip.length;
        }

        // A choice is a whole timed track (including repeated cuts), or one loose clip.
        // Never break ties using bundle enumeration order or the display sort below.
        internal sealed class MotionOption
        {
            internal MotionPart[] Cuts;
            internal int Rank;
            internal string Label;
        }

        internal sealed class MotionChoice
        {
            internal const int Auto = -1, Off = -2;
            internal MotionRole Role;
            internal MotionOption[] Options;
            internal int Selection = Auto, AutoCount;
            internal IEnumerable<MotionOption> Active => Selection == Auto ? Options.Take(AutoCount) :
                Selection == Off ? Array.Empty<MotionOption>() : new[] { Options[Selection] };
        }

        internal sealed class MotionSet
        {
            internal readonly List<MotionPart> Parts = new();
            internal readonly List<MotionChoice> Choices = new();
            internal string Label, Search, Summary, Unresolved, Ambiguous;
            internal float Duration;
            internal bool HasCamera => Parts.Exists(p => p.Role == MotionRole.Camera);

            internal void Resolve()
            {
                Parts.RemoveAll(p => p.Role != MotionRole.Body);
                var missing = new List<string>();
                var ambiguous = new List<string>();
                var resolved = new List<string>();
                foreach (var choice in Choices)
                {
                    string role = choice.Role.ToString();
                    if (choice.Options.Length == 0) { missing.Add(role); continue; }
                    if (choice.Selection == MotionChoice.Off) { resolved.Add(role + " off"); continue; }
                    int start = Parts.Count;
                    foreach (var option in choice.Active) Parts.AddRange(option.Cuts);
                    int count = Parts.Count - start;
                    if (count == 0) ambiguous.Add(role);
                    else resolved.Add(role + (count > 1 ? " ×" + count : ""));
                }
                Summary = resolved.Count == 0 ? "Body only" : string.Join(" · ", resolved);
                Unresolved = string.Join(", ", missing);
                Ambiguous = string.Join(", ", ambiguous);
                Duration = Parts.Max(p => p.End);
            }
        }

        readonly List<MotionSet> _motionSets = new();
        internal IReadOnlyList<MotionSet> MotionSets => _motionSets;
        internal MotionSet CurrentMotionSet { get; private set; }

        // Match whole tokens, never a substring of a slot or song number. For example
        // motion_add_0123_02 and 0123_02_face share a key, but 0123_01_face does not.
        private static (MotionRole role, string key, string variant) MotionName(string name)
        {
            var tokens = (name ?? "").ToLowerInvariant().Split(new[] { '_', '-', ' ', '.' }, StringSplitOptions.RemoveEmptyEntries);
            var key = new List<string>(tokens.Length);
            var role = MotionRole.Other;
            string variant = null;
            foreach (string token in tokens)
            {
                switch (token)
                {
                    case "motion": case "body": case "dance":
                        if (role == MotionRole.Other) role = MotionRole.Body;
                        break;
                    case "face": case "facial": case "expression": role = MotionRole.Face; break;
                    case "add": case "additive": case "motionadd": role = MotionRole.Additive; break;
                    case "pos": case "position": case "motionposition": role = MotionRole.Position; break;
                    case "transition": case "trans": case "motiontransition": role = MotionRole.Transition; break;
                    case "camera": case "cam": case "maincamera": case "maincam": role = MotionRole.Camera; break;
                    case "sub": case "subcam": case "subcamera": case "near": case "adjustment": case "abjustment":
                    case "effect": case "cameraadjustment": case "cameraabjustment": return (MotionRole.Other, null, null);
                    case "male": case "female":
                        if (variant != null && variant != token) return (MotionRole.Other, null, null);
                        variant = token;
                        break;
                    case "main": case "anim": case "animation": break;
                    default: key.Add(token); break;
                }
            }
            return (role, string.Join("_", key), variant);
        }

        private static MotionPart Part(AnimationClip clip, string file, AnimationTrack track = null, TimelineClip timing = null)
        {
            var (role, key, variant) = MotionName(clip.name);
            if (key == null) return null;
            bool Compatible(string tag)
            {
                variant ??= tag;
                return tag == null || tag == variant;
            }
            if (!string.IsNullOrEmpty(file))
            {
                var named = MotionName(Path.GetFileNameWithoutExtension(file));
                if (named.key == null || !Compatible(named.variant)) return null;
                if (named.role != MotionRole.Other && (role == MotionRole.Other || (key.Length == 0 && role == named.role)))
                    (role, key) = (named.role, named.key);
            }
            if (track)
            {
                for (TrackAsset node = track; node; node = node.parent as TrackAsset)
                {
                    var tag = MotionName(node.name);
                    if (tag.key == null || !Compatible(tag.variant)) return null;
                    if (tag.role != MotionRole.Other && (role == MotionRole.Other || (tag.role == role && key.Length == 0)))
                    {
                        role = tag.role;
                        if (tag.key.Length > 0) key = tag.key;
                    }
                }
            }
            if (role == MotionRole.Other) return null;
            var part = new MotionPart { Role = role, Key = key, Variant = variant, Clip = clip, File = file, Track = track, Timing = timing };
            if (track && TryActorBinding(track, out var actor)) part.Actor = actor;
            return part;
        }

        private static void ReadParts(AssetBundle bundle, List<MotionPart> parts, List<AnimationClip> clips, bool companion)
        {
            var paths = new Dictionary<AnimationClip, string>();
            var assets = bundle.LoadAllAssets<AnimationClip>();
            // A file may have a meaningful name even when an imported take does not.
            foreach (string path in bundle.GetAllAssetNames())
            {
                if (!path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) &&
                    !path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) continue;
                var tag = MotionName(Path.GetFileNameWithoutExtension(path));
                if (tag.role == MotionRole.Other && tag.variant == null) continue;
                foreach (var clip in bundle.LoadAssetWithSubAssets<AnimationClip>(path))
                    if (clip) paths[clip] = path;
            }
            var seen = new HashSet<AnimationClip>();
            void Add(AnimationClip clip, AnimationTrack track, TimelineClip timing)
            {
                if (!clip) return;
                if (track) seen.Add(clip);
                if (!companion && !clips.Contains(clip)) clips.Add(clip);
                if (track && track.mutedInHierarchy) return;
                paths.TryGetValue(clip, out string file);
                var part = Part(clip, file, track, timing);
                if (part == null || (companion && part.Role == MotionRole.Body)) return;
                parts.Add(part);
                if (companion && !clips.Contains(clip)) clips.Add(clip);
            }
            void Visit(TrackAsset current)
            {
                if (!current) return;
                if (current is AnimationTrack track)
                {
                    _ = track.duration;
                    bool bound = false;
                    foreach (var tc in track.GetClips())
                    {
                        if (!tc.animationClip) continue;
                        bound = true;
                        Add(tc.animationClip, track, tc);
                    }
                    if (!bound) Add(track.infiniteClip, track, null);
                }
                foreach (var child in current.GetChildTracks()) Visit(child);
            }
            var timeline = LivePvPlayer.LoadMainTimeline(bundle);
            if (timeline) foreach (var root in timeline.GetRootTracks()) Visit(root);
            foreach (var asset in assets)
                if (asset && !seen.Contains(asset)) Add(asset, null, null);
        }

        private static int CompanionRank(MotionPart body, MotionPart part)
        {
            if (part.Actor.HasValue && body.Actor.HasValue && part.Actor != body.Actor) return -1;
            if (part.Variant != null && body.Variant != null && part.Variant != body.Variant) return -1;
            bool tagged = part.Actor.HasValue && part.Actor == body.Actor;
            int evidence;
            if (part.Key.Length != 0 && part.Key == body.Key) evidence = 4;
            // Shared animation for this take, e.g. face_0123 with motion_0123_02.
            else if (part.Key.Length != 0 && body.Key.StartsWith(part.Key + "_", StringComparison.Ordinal)) evidence = 2;
            else if (body.Key.Length != 0 && part.Key.StartsWith(body.Key + "_", StringComparison.Ordinal))
            {
                string extra = part.Key.Substring(body.Key.Length + 1).Split('_')[0];
                bool numbered = int.TryParse(extra, out _);
                if (numbered && !(part.Role == MotionRole.Additive && (body.Key.Contains("_") || tagged))) return -1;
                evidence = numbered ? 4 : 3;
            }
            else if (part.Key.Length == 0 || body.Key.Length == 0 ||
                (tagged && (!part.Key.Any(char.IsDigit) || !body.Key.Any(char.IsDigit)))) evidence = 1;
            else return -1;

            // -1 excludes conflicting evidence even in manual mode. Zero keeps an
            // unconfirmed identity available without applying it to every body.
            if ((part.Actor.HasValue && !tagged) || (part.Variant != null && body.Variant == null) ||
                (evidence == 1 && !tagged)) return 0;
            return (tagged ? 16 : 0) + evidence * 2 + (part.Variant != null ? 1 : 0);
        }

        private static string MotionLabel(MotionPart p)
        {
            string slot = p.Actor.HasValue ? $"{(p.Actor.Value.insert ? "Insert" : "Slot")} {p.Actor.Value.slot + 1} · " : "";
            return slot + (p.Variant == null ? "" : p.Variant + " · ") + p.Clip.name;
        }

        private static bool AdditiveLayers(MotionPart body, MotionOption[] options, int count)
        {
            var first = options[0].Cuts[0];
            // Parallel tracks under the same authored parent, or distinct numbered
            // loose layers. Two competing copies of layer 1 are not two layers.
            if (first.Track && first.Track.parent is TrackAsset parent)
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                return options.Take(count).All(o => o.Cuts[0].Track && o.Cuts[0].Track.parent == parent &&
                    names.Add(o.Cuts[0].Track.name));
            }
            var layers = new HashSet<int>();
            for (int i = 0; i < count; ++i)
            {
                var p = options[i].Cuts[0];
                if (p.Track || !p.Key.StartsWith(body.Key + "_", StringComparison.Ordinal) ||
                    !int.TryParse(p.Key.Substring(body.Key.Length + 1), out int layer) || !layers.Add(layer)) return false;
            }
            return true;
        }

        private static MotionChoice MatchRole(MotionPart body, MotionRole role, List<MotionPart> parts)
        {
            var options = parts.Where(p => p.Role == role).Select(p => (part: p, rank: CompanionRank(body, p)))
                .Where(x => x.rank >= 0)
                .GroupBy(x => (x.part.Track, x.part.Actor, x.part.Variant, loose: x.part.Track ? null : x.part.Clip))
                .Select(group =>
                {
                    var cuts = group.OrderBy(x => x.part.Timing?.start ?? 0).Select(x => x.part).ToArray();
                    var first = cuts[0];
                    string source = first.Track ? first.Track.name : first.File;
                    return new MotionOption
                    {
                        Cuts = cuts, Rank = group.Max(x => x.rank),
                        Label = MotionLabel(first) + (string.IsNullOrEmpty(source) ? "" : " · " + source)
                    };
                }).OrderByDescending(o => o.Rank).ThenBy(o => o.Label, StringComparer.Ordinal).ToArray();
            var choice = new MotionChoice { Role = role, Options = options };
            if (options.Length != 0 && options[0].Rank > 0)
            {
                int tied = options.TakeWhile(o => o.Rank == options[0].Rank).Count();
                if (tied == 1 || (role == MotionRole.Additive && AdditiveLayers(body, options, tied))) choice.AutoCount = tied;
            }
            return choice;
        }

        private static IEnumerable<MotionSet> MatchSets(List<MotionPart> parts)
        {
            foreach (var bodies in parts.Where(p => p.Role == MotionRole.Body)
                .GroupBy(p => (p.Track, p.Key, p.Actor, p.Variant, loose: p.Track ? null : p.Clip)))
            {
                var set = new MotionSet();
                set.Parts.AddRange(bodies.OrderBy(p => p.Timing?.start ?? 0));
                var body = set.Parts[0];
                foreach (var role in new[] { MotionRole.Face, MotionRole.Additive, MotionRole.Position, MotionRole.Transition, MotionRole.Camera })
                    set.Choices.Add(MatchRole(body, role, parts));
                set.Label = MotionLabel(body);
                // Keep alternatives discoverable even while disabled or awaiting a choice.
                var searchable = bodies.Concat(set.Choices.SelectMany(c => c.Options).SelectMany(o => o.Cuts));
                set.Search = set.Label + " " + string.Join(" ", searchable.Select(p => $"{p.Role} {MotionLabel(p)} {p.File}"));
                set.Resolve();
                yield return set;
            }
        }

        public int LoadAnimationBundle(string bundleName)
        {
            try
            {
                var parts = new List<MotionPart>();
                var clips = new List<AnimationClip>();
                ReadParts(_loader.LoadWithDependencies(bundleName), parts, clips, false);
                if (clips.Count == 0) { LastError = "No animation clips in " + bundleName; return 0; }
                int slash = bundleName.LastIndexOf('/');
                if (slash >= 0 && parts.Any(p => p.Role == MotionRole.Body))
                {
                    string folder = bundleName.Substring(0, slash + 1);
                    foreach (string kind in new[] { "face", "motion_add", "additive", "position", "transition", "camera" })
                    {
                        string sibling = folder + kind;
                        if (sibling == bundleName || !_loader.Store.Exists(sibling)) continue;
                        try { ReadParts(_loader.LoadWithDependencies(sibling), parts, clips, true); }
                        catch (Exception ex) { Debug.LogWarning($"[ProSek] Optional {kind} preview: {ex.Message}"); }
                    }
                }
                var sets = MatchSets(parts).OrderBy(s => s.Parts[0].Actor?.insert ?? false)
                    .ThenBy(s => s.Parts[0].Actor?.slot ?? 0).ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase).ToList();
                _availableClips.Clear();
                _availableClips.AddRange(clips.OrderByDescending(c => MotionName(c.name).role == MotionRole.Body)
                    .ThenByDescending(c => c.length).ThenBy(c => c.name, StringComparer.OrdinalIgnoreCase));
                _motionSets.Clear();
                _motionSets.AddRange(sets);
                LastError = null;
                if (sets.Count > 0) SelectMotionSet(sets[0]);
                else SelectClip(0);
                return _availableClips.Count;
            }
            catch (Exception e)
            {
                LastError = e.Message;
                return 0;
            }
        }
    }
}
