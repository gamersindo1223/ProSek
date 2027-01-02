using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class Live2DViewer
    {
        // Bounded, fixed-step pendulum preview for standard physics3 parameter rigs.
        // This is a local solver, not a claim of frame parity with the Cubism SDK.
        private sealed class Dynamics
        {
#pragma warning disable CS0649
            [Serializable] private sealed class FileData { public Metadata Meta; public Strand[] PhysicsSettings; }
            [Serializable] private sealed class Metadata { public float Fps; public Forces EffectiveForces; }
            [Serializable] private sealed class Forces { public XY Gravity, Wind; }
            [Serializable] private struct XY { public float X, Y; public Vector2 V => new Vector2(X, Y); }
            [Serializable] private sealed class Binding { public string Id, Target; }
            [Serializable] private sealed class Channel
            {
                public Binding Source, Destination;
                public string Type;
                public float Weight, Scale;
                public bool Reflect;
                public int VertexIndex;
                [NonSerialized] public int Index;
                public float Gain => Mathf.Clamp01(Weight * 0.01f);
            }
            [Serializable] private sealed class Particle
            {
                public XY Position;
                public float Delay, Radius, Acceleration, Mobility;
                [NonSerialized] public Vector2 Point, Velocity;
            }
            [Serializable] private sealed class Range
            {
                public float Minimum, Maximum, Default;
                public float Map(Pose pose, int i)
                {
                    float v = pose.Values[i], mid = pose.Rest[i];
                    float end = v < mid ? pose.Min[i] : pose.Max[i];
                    return Mathf.Lerp(Default, v < mid ? Minimum : Maximum, Mathf.InverseLerp(mid, end, v));
                }
            }
            [Serializable] private sealed class Ranges { public Range Position, Angle; }
            [Serializable] private sealed class Strand
            {
                public Channel[] Input, Output;
                public Particle[] Vertices;
                public Ranges Normalization;
            }
#pragma warning restore CS0649
            private readonly List<Strand> _strands = new();
            private readonly Vector2 _gravity, _wind;
            private readonly float _step, _fps;
            private readonly int _replayLimit;
            private readonly float[] _baseValues;
            private long _motionTick;
            private double _elapsed;

            private static bool Valid(float x) => Finite(x) && Mathf.Abs(x) <= 1e5f;
            private static bool Valid(Vector2 v) => Valid(v.x) && Valid(v.y);
            private static bool Valid(Range r) => r != null && Valid(r.Minimum) && Valid(r.Maximum) && Valid(r.Default);

            internal Dynamics(string json, Pose pose)
            {
                var data = JsonUtility.FromJson<FileData>(json);
                if (data?.PhysicsSettings == null) throw new InvalidDataException("Expected physics3 PhysicsSettings.");
                float fps = data.Meta?.Fps ?? 0;
                _fps = Valid(fps) && fps > 0 ? Mathf.Clamp(fps, 1, 120) : 30f;
                _step = 1f / _fps;
                var forces = data.Meta?.EffectiveForces;
                _gravity = forces == null || !Valid(forces.Gravity.V) || forces.Gravity.V.sqrMagnitude < 1e-6f
                    ? Vector2.up : -forces.Gravity.V.normalized;
                _wind = forces != null && Valid(forces.Wind.V) ? forces.Wind.V : Vector2.zero;
                int count = 0;
                foreach (var s in data.PhysicsSettings)
                {
                    if (s?.Vertices == null || s.Vertices.Length < 2 || s.Input == null || s.Output == null ||
                        !Valid(s.Normalization?.Angle) || !Valid(s.Normalization?.Position)) continue;
                    count += s.Vertices.Length + s.Input.Length + s.Output.Length;
                    if (count > 32768) throw new InvalidDataException("Physics rig too large.");
                    foreach (var p in s.Vertices)
                        if (p == null || !Valid(p.Position.V) || !Valid(p.Radius) || !Valid(p.Mobility) ||
                            !Valid(p.Acceleration) || !Valid(p.Delay)) throw new InvalidDataException("Invalid physics particle.");
                    if (Bind(s.Input, pose, 0) && Bind(s.Output, pose, s.Vertices.Length)) _strands.Add(s);
                }
                if (_strands.Count == 0) throw new InvalidDataException("No physics strands match this model.");
                _baseValues = new float[pose.Values.Length];
                // Keep long scrubs bounded even on very large local rigs.
                _replayLimit = Mathf.Clamp(1000000 / (count + _baseValues.Length), 16, 480);
                Reset();
            }

            private static bool Bind(Channel[] channels, Pose pose, int vertices)
            {
                bool any = false;
                foreach (var c in channels)
                {
                    if (c == null) continue;
                    c.Index = -1;
                    if (!Valid(c.Weight) || !Valid(c.Scale) || (c.Type != "X" && c.Type != "Y" && c.Type != "Angle")) continue;
                    if (vertices > 0 && (c.VertexIndex <= 0 || c.VertexIndex >= vertices)) continue;
                    var binding = vertices == 0 ? c.Source : c.Destination;
                    if (binding == null || (!string.IsNullOrEmpty(binding.Target) && binding.Target != "Parameter")) continue;
                    c.Index = pose.Index(binding.Id);
                    any |= c.Index >= 0;
                }
                return any;
            }

            internal void Reset()
            {
                _elapsed = 0;
                _motionTick = 0;
                foreach (var s in _strands)
                    foreach (var p in s.Vertices) { p.Point = p.Position.V; p.Velocity = Vector2.zero; }
            }

            private static Vector2 Rotate(Vector2 v, float radians)
            {
                float x = Mathf.Cos(radians), y = Mathf.Sin(radians);
                return new Vector2(v.x * x - v.y * y, v.x * y + v.y * x);
            }

            // Motion is sampled at the rig's tick times, not once at the end of
            // the render frame. After a large jump, replay the most recent window
            // from the authored particle positions, never from a future state.
            internal bool NextTick(double clock, out double time)
            {
                long target = (long)Math.Floor(clock * _fps + 1e-5);
                if (target < _motionTick || target - _motionTick > _replayLimit)
                {
                    Reset();
                    _motionTick = Math.Max(0, target - _replayLimit);
                }
                if (_motionTick >= target) { time = 0; return false; }
                time = ++_motionTick / (double)_fps;
                return true;
            }

            // Idle/standalone mode has no motion clock. Reuse the live input for
            // each tick, but never feed the last tick's outputs back as inputs.
            internal void Apply(Pose pose, float dt)
            {
                _elapsed += Mathf.Clamp(dt, 0f, 0.1f) * _fps;
                int steps = (int)Math.Floor(_elapsed + 1e-6);
                _elapsed -= steps;
                if (steps > 1) Array.Copy(pose.Values, _baseValues, _baseValues.Length);
                for (int i = 1; i < steps; i++)
                {
                    Evaluate(pose, true);
                    Array.Copy(_baseValues, pose.Values, _baseValues.Length);
                }
                Evaluate(pose, steps != 0);
            }

            internal void Evaluate(Pose pose, bool advance)
            {
                foreach (var s in _strands)
                {
                    var points = s.Vertices;
                    if (advance) Integrate(pose, s);
                    foreach (var c in s.Output)
                    {
                        if (c == null || c.Index < 0) continue;
                        int i = c.VertexIndex;
                        Vector2 link = points[i].Point - points[i - 1].Point;
                        Vector2 parent = i == 1 ? _gravity : points[i - 1].Point - points[i - 2].Point;
                        float value = c.Type == "X" ? link.x : c.Type == "Y" ? link.y :
                            Vector2.SignedAngle(parent, link) * Mathf.Deg2Rad;
                        value *= c.Scale * (c.Reflect ? -1 : 1);
                        pose.Set(c.Index, Mathf.Lerp(pose.Values[c.Index], value, c.Gain));
                    }
                }
            }

            private void Integrate(Pose pose, Strand s)
            {
                Vector2 offset = Vector2.zero;
                float angle = 0f;
                foreach (var c in s.Input)
                {
                    if (c == null || c.Index < 0) continue;
                    var range = c.Type == "Angle" ? s.Normalization.Angle : s.Normalization.Position;
                    float value = range.Map(pose, c.Index) * c.Gain * (c.Reflect ? 1 : -1);
                    if (c.Type == "X") offset.x += value;
                    else if (c.Type == "Y") offset.y += value;
                    else angle += value * Mathf.Deg2Rad;
                }
                var points = s.Vertices;
                Vector2 gravity = Rotate(_gravity, -angle);
                points[0].Point = Rotate(offset, -angle);
                for (int i = 1; i < points.Length; i++)
                {
                    Particle p = points[i];
                    Vector2 origin = points[i - 1].Point;
                    float h = Mathf.Clamp(p.Delay * _step * 30f, 0.001f, 2f);
                    Vector2 next = p.Point + p.Velocity * h + (gravity * p.Acceleration + _wind) * (h * h);
                    Vector2 axis = next - origin;
                    next = origin + (axis.sqrMagnitude < 1e-9f ? gravity : axis.normalized) * Mathf.Max(0, p.Radius);
                    p.Velocity = (next - p.Point) * (Mathf.Clamp01(p.Mobility) / h);
                    p.Point = next;
                }
            }
        }
    }
}
