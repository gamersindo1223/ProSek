using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Timeline;

namespace ProSek.Viewer
{
    public partial class CharacterPlayer
    {
        private sealed class ActivationBinding
        {
            public readonly List<TimelineClip> Windows = new();
            public ActivationTrack.PostPlaybackState Post;

            public bool Visible(float time, bool atEnd, bool initial)
            {
                // A director stop is not the end of an individual activation window.
                // LeaveAsIs samples the last playback instant, even on a direct seek.
                if (atEnd)
                {
                    switch (Post)
                    {
                        case ActivationTrack.PostPlaybackState.Active: return true;
                        case ActivationTrack.PostPlaybackState.Inactive: return false;
                        case ActivationTrack.PostPlaybackState.Revert: return initial;
                    }
                }
                foreach (var window in Windows)
                    if (time >= (float)window.start && (time < (float)window.end || (atEnd && time == (float)window.end)))
                        return true;
                return false;
            }
        }

        // Timeline assets do not carry a scene PlayableDirector's object bindings.
        // Only accept a named actor or explicit slot, never infer one from track order.
        private static bool TryActorBinding(TrackAsset track, out (bool isInsert, int slot) key)
        {
            for (var node = track; node; node = node.parent as TrackAsset)
            {
                if (node is Sekai.Core.Live.CharacterOverrideTrack ov && ov._characterIndex >= 0)
                {
                    key = (ov._isInsertCharacter, ov._characterIndex);
                    return true;
                }
                if (TryParseActorTrackName(node.name, out var insert, out var slot))
                {
                    key = (insert, slot);
                    return true;
                }
            }
            key = default;
            return false;
        }

        private static Dictionary<(bool isInsert, int slot), ActivationBinding> ReadActivations(TimelineAsset timeline)
        {
            var result = new Dictionary<(bool, int), ActivationBinding>();
            foreach (var output in timeline.GetOutputTracks())
            {
                if (output is not ActivationTrack track || !track || track.mutedInHierarchy ||
                    !TryActorBinding(track, out var key)) continue;
                if (!result.TryGetValue(key, out var binding)) result[key] = binding = new ActivationBinding();
                binding.Post = track.postPlaybackState;
                foreach (var clip in track.GetClips())
                    if (clip.asset && clip.duration > 0) binding.Windows.Add(clip);
            }
            return result;
        }

        private static bool ApplyActivation(ActorState actor, float time, bool atEnd)
        {
            bool visible = actor.Activation?.Visible(time, atEnd, actor.InitialActive) ?? true;
            if (actor.Overrides.Count != 0)
            {
                OverrideWindow active = null;
                foreach (var window in actor.Overrides)
                {
                    if (time < (float)window.Start || (time >= (float)window.End && !(atEnd && time == (float)window.End)))
                        continue;
                    // Explicit hides win overlaps and must not reactivate an inactive actor.
                    if (window.Hide) { active = null; break; }
                    if (active == null || window.Start >= active.Start) active = window;
                }
                visible &= active != null;
                actor.Root.transform.position = visible ? active.Position : actor.InitialPosition;
            }
            if (actor.Root.activeSelf != visible) actor.Root.SetActive(visible);
            return visible;
        }

        private void RestoreActivations()
        {
            foreach (var actor in _actors)
            {
                if (!actor.Root || (actor.Activation == null && actor.Overrides.Count == 0)) continue;
                if (actor.Overrides.Count != 0) actor.Root.transform.position = actor.InitialPosition;
                if (actor.Root.activeSelf != actor.InitialActive) actor.Root.SetActive(actor.InitialActive);
            }
        }
    }
}
