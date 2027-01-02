using System;
using UnityEngine;

namespace ProSek.Viewer
{
    // Bound to the imported root only. Sampling absolute local poses avoids Unity clip paths
    // (ambiguous with duplicate names) and keeps playback independent of IMGUI and the MV clock.
    internal sealed class ModelFormatAnimation : MonoBehaviour
    {
        internal enum Channel { Translation, Rotation, Scale, Weights }

        internal sealed class Track
        {
            internal int Node;
            internal Channel Property;
            internal bool Step;
            internal float[] Times, Values;
        }

        internal sealed class Clip
        {
            internal string Name;
            internal float Duration;
            internal Track[] Tracks;
        }

        internal readonly struct Target
        {
            readonly Transform transform;
            readonly SkinnedMeshRenderer skin;
            readonly Vector3 position, scale;
            readonly Quaternion rotation;
            readonly float[] weights;

            internal Target(Transform node, SkinnedMeshRenderer renderer, float[] defaults)
            {
                transform = node;
                position = node.localPosition;
                rotation = node.localRotation;
                scale = node.localScale;
                skin = renderer;
                weights = defaults;
                if (weights != null) Restore(Channel.Weights);
            }

            internal void Restore(Channel property)
            {
                switch (property)
                {
                    case Channel.Translation: transform.localPosition = position; break;
                    case Channel.Rotation: transform.localRotation = rotation; break;
                    case Channel.Scale: transform.localScale = scale; break;
                    case Channel.Weights:
                        for (int i = 0; i < weights.Length; i++) skin.SetBlendShapeWeight(i, 100f * weights[i]);
                        break;
                }
            }

            internal void Sample(Track track, float seconds)
            {
                // The first/last value holds outside this sampler's range. At an exact key
                // STEP already uses the new value, including the terminal key on a seek.
                var times = track.Times;
                int key = Array.BinarySearch(times, seconds);
                int a = key >= 0 ? key : Math.Max(0, ~key - 1);
                int b = track.Step || seconds <= times[a] ? a : Math.Min(a + 1, times.Length - 1);
                float t = a == b ? 0f : (seconds - times[a]) / (times[b] - times[a]);
                var v = track.Values;
                Vector3 Vector(int i) => new Vector3(v[3 * i], v[3 * i + 1], v[3 * i + 2]);
                Quaternion Rotation(int i) => new Quaternion(v[4 * i], v[4 * i + 1], v[4 * i + 2], v[4 * i + 3]);
                switch (track.Property)
                {
                    case Channel.Translation: transform.localPosition = Vector3.Lerp(Vector(a), Vector(b), t); break;
                    case Channel.Scale: transform.localScale = Vector3.Lerp(Vector(a), Vector(b), t); break;
                    case Channel.Rotation: transform.localRotation = Quaternion.Slerp(Rotation(a), Rotation(b), t); break;
                    case Channel.Weights:
                        int width = weights.Length;
                        for (int i = 0; i < width; i++)
                            skin.SetBlendShapeWeight(i, 100f * Mathf.Lerp(v[a * width + i], v[b * width + i], t));
                        break;
                }
            }
        }

        Clip[] clips;
        Target[] targets;
        double clock;
        internal int Selected { get; private set; }
        internal int Count => clips.Length;
        internal string ClipName => clips[Selected].Name;
        internal float Duration => clips[Selected].Duration;
        internal float Seconds => (float)clock;
        internal bool Playing { get; private set; }
        internal bool Loop { get; set; } = true;

        internal void Initialize(Clip[] animations, Target[] bindings)
        {
            clips = animations;
            targets = bindings;
            Seek(0);
        }

        internal void Select(int index)
        {
            if ((uint)index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            foreach (var track in clips[Selected].Tracks) targets[track.Node].Restore(track.Property);
            Selected = index;
            Seek(0);
        }

        internal void SetPlaying(bool play)
        {
            if (play && clock >= Duration) Seek(0);
            Playing = play && Duration > 0;
        }

        internal void Seek(float seconds)
        {
            if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
            clock = Mathf.Clamp(seconds, 0, Duration);
            if (clock >= Duration) Playing = false;
            Sample();
        }

        void Sample()
        {
            foreach (var track in clips[Selected].Tracks) targets[track.Node].Sample(track, Seconds);
        }

        internal void Advance(float delta)
        {
            if (!Playing || !(delta > 0) || !float.IsFinite(delta)) return;
            clock += delta;
            if (clock >= Duration)
            {
                if (!Loop) { Seek(Duration); return; }
                clock %= Duration;
            }
            Sample();
        }

        void Update() => Advance(Time.unscaledDeltaTime);
    }
}
