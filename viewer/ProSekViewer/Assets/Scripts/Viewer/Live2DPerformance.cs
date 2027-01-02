using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class Live2DViewer
    {
        private const int MaxJson = 8 << 20;
        private static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);

        // Always compose from the rest pose: additive expressions, physics and
        // scenario overrides must not feed back into the following frame.
        private sealed class Pose
        {
            private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
            internal readonly float[] Min, Max, Rest, Values, PartRest, Parts;
            internal readonly string[] PartIds;
            internal float Opacity;

            internal Pose(string[] ids, float[] min, float[] max, float[] rest, string[] partIds, float[] parts)
            {
                for (int i = 0; i < ids.Length; i++)
                    if (!string.IsNullOrEmpty(ids[i]) && !_ids.ContainsKey(ids[i])) _ids.Add(ids[i], i);
                Min = min;
                Max = max;
                Rest = rest;
                Values = new float[ids.Length];
                PartIds = partIds;
                PartRest = (float[])parts.Clone();
                Parts = new float[parts.Length];
                Reset();
            }

            internal void Reset()
            {
                Array.Copy(Rest, Values, Values.Length);
                Array.Copy(PartRest, Parts, Parts.Length);
                Opacity = 1f;
            }

            internal int Index(string id) => id != null && _ids.TryGetValue(id, out int i) ? i : -1;
            internal void Set(string id, float value) => Set(Index(id), value);
            internal void BlendFromRest(int i, float value, float weight) =>
                Set(i, Mathf.Lerp(Rest[i], Mathf.Clamp(value, Min[i], Max[i]), weight));
            internal void Set(int i, float value)
            {
                if ((uint)i < Values.Length && Finite(value)) Values[i] = Mathf.Clamp(value, Min[i], Max[i]);
            }
        }

        private static string DataStem(string name) => name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".bytes", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(name) : name;

        // An omitted curve fade inherits Meta, but an authored zero disables it.
        // JsonUtility cannot distinguish those cases or read arbitrary motion group names.
        private static T ReadMotionJson<T>(string text)
        {
            using var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(text),
                new XmlDictionaryReaderQuotas { MaxDepth = 32, MaxArrayLength = MaxJson / 2 });
            var serializer = new DataContractJsonSerializer(typeof(T), new DataContractJsonSerializerSettings
            {
                MaxItemsInObjectGraph = MaxJson / 2, UseSimpleDictionaryFormat = true
            });
            return (T)serializer.ReadObject(reader);
        }

#pragma warning disable CS0649
        [DataContract] private sealed class MotionCatalog
        {
            [DataMember] public References FileReferences;
            [DataContract] public sealed class References
            {
                [DataMember] public Dictionary<string, MotionFile[]> Motions;
            }
        }
        [DataContract] private sealed class MotionFile
        {
            [DataMember] public string File;
            [DataMember] public float? FadeInTime, FadeOutTime;
        }

        // TextAssets only guarantee a basename. If different entries share a
        // basename, don't guess a group or a path. Never open a referenced file.
        private static Dictionary<string, MotionFile> ReadMotionFiles(string text)
        {
            var files = new Dictionary<string, MotionFile>(StringComparer.OrdinalIgnoreCase);
            var groups = ReadMotionJson<MotionCatalog>(text)?.FileReferences?.Motions;
            if (groups == null) return files;
            foreach (var group in groups.Values)
            {
                if (group == null) continue;
                foreach (var item in group)
                {
                    if (string.IsNullOrEmpty(item?.File)) continue;
                    string key = DataStem(Path.GetFileName(item.File.Replace('\\', '/')));
                    if (!files.TryGetValue(key, out var prior)) files.Add(key, item);
                    else if (prior != null && (prior.File != item.File || prior.FadeInTime != item.FadeInTime ||
                        prior.FadeOutTime != item.FadeOutTime)) files[key] = null;
                }
            }
            return files;
        }

        [DataContract] private sealed class MotionMeta
        {
            [DataMember] public float Duration, Fps, FadeInTime, FadeOutTime;
            [DataMember] public bool Loop, AreBeziersRestricted;
        }
        [DataContract] private sealed class MotionData
        {
            [DataMember] public MotionMeta Meta;
            [DataMember] public Curve[] Curves;
        }
        [Serializable] private sealed class ExpressionData
        {
            public float FadeInTime, FadeOutTime;
            public Modifier[] Parameters;
        }
        [Serializable] private sealed class Modifier
        {
            public string Id, Blend;
            public float Value;
            [NonSerialized] public int Index;
        }

        [DataContract] private sealed class Curve
        {
            [DataMember] public string Target, Id;
            [DataMember] public float[] Segments;
            [DataMember] public float? FadeInTime, FadeOutTime;
            internal int Index;
            internal bool Blink, Lip;
            private int[] _offsets;

            internal void Validate()
            {
                var a = Segments;
                if (!Finite(FadeInTime ?? 0) || !Finite(FadeOutTime ?? 0)) throw new InvalidDataException("Invalid curve fade.");
                if (a == null || a.Length < 2 || string.IsNullOrEmpty(Id)) throw new InvalidDataException("Missing curve data.");
                foreach (float x in a)
                    if (!Finite(x) || Mathf.Abs(x) > 1e7f) throw new InvalidDataException("Invalid curve value.");
                // Offsets point at the preceding key's time/value. A segment then
                // has an opcode and either one or three time/value pairs.
                var offsets = new List<int>();
                int p = 0;
                while (p + 2 < a.Length)
                {
                    int op = (int)a[p + 2];
                    int end = p + (op == 1 ? 7 : 3);
                    if (op < 0 || op > 3 || a[p + 2] != op || end + 1 >= a.Length || a[end] < a[p])
                        throw new InvalidDataException("Invalid motion segment for " + Id);
                    if (op == 1 && (a[p + 3] < a[p] || a[p + 3] > a[end] || a[p + 5] < a[p] || a[p + 5] > a[end]))
                        throw new InvalidDataException("Bezier time outside its segment for " + Id);
                    offsets.Add(p);
                    p = end;
                }
                _offsets = offsets.ToArray();
            }

            private static float Cubic(float a, float b, float c, float d, float t)
            {
                float s = 1f - t;
                return s * s * (s * a + 3f * t * b) + t * t * (3f * s * c + t * d);
            }

            // The loop closure occupies one source frame. A step stays a step,
            // rather than introducing a fractional switch between discrete poses.
            internal float LoopSample(float duration, float seam, bool restricted)
            {
                if (_offsets.Length == 0) return Segments[1];
                int opcode = (int)Segments[_offsets[_offsets.Length - 1] + 2];
                if (opcode == 2) return Sample(duration, restricted);
                if (opcode == 3) return Sample(0, restricted);
                return Mathf.Lerp(Sample(duration, restricted), Sample(0, restricted), seam);
            }

            internal float Sample(float time, bool restricted = false)
            {
                var a = Segments;
                if (time < a[0]) return a[1];
                if (time >= a[a.Length - 2]) return a[a.Length - 1];
                int lo = 0, hi = _offsets.Length;
                while (lo + 1 < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (a[_offsets[mid]] <= time) lo = mid;
                    else hi = mid;
                }
                int p = _offsets[lo];
                switch ((int)a[p + 2])
                {
                    case 2: return a[p + 1]; // stepped
                    case 3: return a[p + 4]; // inverse stepped
                    case 1:
                        if (time == a[p]) return a[p + 1];
                        float span = a[p + 7] - a[p];
                        float u = (time - a[p]) / span;
                        // Restricted curves use normalized time directly. Invert the
                        // general time cubic in segment-local units for late keys.
                        if (!restricted)
                        {
                            float x1 = (a[p + 3] - a[p]) / span, x2 = (a[p + 5] - a[p]) / span;
                            float left = 0f, right = 1f;
                            for (int n = 0; n < 22; n++)
                            {
                                float mid = (left + right) * 0.5f;
                                if (Cubic(0, x1, x2, 1, mid) < u) left = mid;
                                else right = mid;
                            }
                            u = (left + right) * 0.5f;
                        }
                        return Cubic(a[p + 1], a[p + 4], a[p + 6], a[p + 8], u);
                    default: return Mathf.Lerp(a[p + 1], a[p + 4], Mathf.InverseLerp(a[p], a[p + 3], time));
                }
            }
        }
#pragma warning restore CS0649

        private static float Fade(double seconds, float duration)
        {
            if (duration <= 0 || seconds >= duration) return 1f;
            return seconds <= 0 ? 0f : (float)(0.5 - 0.5 * Math.Cos(Math.PI * seconds / duration));
        }

        private sealed class Motion
        {
            private readonly List<Curve> _curves = new();
            private readonly HashSet<int> _eyes = new(), _lips = new();
            private readonly Curve _blink, _lip;
            private readonly MotionMeta _meta;
            private readonly double _period;
            internal float Duration => _meta.Duration;
            internal bool Loop => _meta.Loop;
            internal double Period(bool loop) => loop ? _period : Duration;
            internal float LocalTime(double clock, bool loop) => (float)(loop ? clock % _period : Math.Min(clock, Duration));

            internal Motion(string text, Pose pose, string[] eyes, string[] lips, MotionFile file = null)
            {
                var data = ReadMotionJson<MotionData>(text);
                _meta = data?.Meta;
                if (_meta != null && file != null)
                {
                    if (file.FadeInTime >= 0) _meta.FadeInTime = file.FadeInTime.Value;
                    if (file.FadeOutTime >= 0) _meta.FadeOutTime = file.FadeOutTime.Value;
                }
                if (_meta == null || data.Curves == null || !Finite(Duration) || Duration <= 0 || Duration > 1e7f ||
                    !Finite(_meta.Fps) || _meta.Fps < 0 || !Finite(_meta.FadeInTime) || !Finite(_meta.FadeOutTime))
                    throw new InvalidDataException("Invalid motion3 timing or missing Curves.");
                // Only looping playback includes the final frame interval. Without
                // an authored FPS keep the exact original duration, never guess a rate.
                _period = Duration + (_meta.Fps > 0 ? 1d / _meta.Fps : 0d);
                if (_period > 1e7) throw new InvalidDataException("Invalid motion3 frame interval.");
                foreach (string id in eyes) _eyes.Add(pose.Index(id));
                foreach (string id in lips) _lips.Add(pose.Index(id));
                _eyes.Remove(-1);
                _lips.Remove(-1);
                foreach (var curve in data.Curves)
                {
                    if (curve == null) continue;
                    switch (curve.Target)
                    {
                        case "Parameter":
                            curve.Index = pose.Index(curve.Id);
                            if (curve.Index < 0) continue;
                            curve.Blink = _eyes.Contains(curve.Index);
                            curve.Lip = _lips.Contains(curve.Index);
                            break;
                        case "PartOpacity":
                            curve.Index = Array.IndexOf(pose.PartIds, curve.Id);
                            if (curve.Index < 0) continue;
                            break;
                        case "Model":
                            if (curve.Id == "EyeBlink" && _eyes.Count != 0) _blink = curve;
                            else if (curve.Id == "LipSync" && _lips.Count != 0) _lip = curve;
                            else if (curve.Id != "Opacity") continue;
                            break;
                        default: continue;
                    }
                    curve.Validate();
                    if (curve != _blink && curve != _lip) _curves.Add(curve);
                }
                if (_curves.Count == 0 && _blink == null && _lip == null)
                    throw new InvalidDataException("No motion tracks match this model.");
                // Group effects combine with keyed values before clamping and
                // fading. Only unkeyed members need a separate sample.
                foreach (var curve in _curves)
                {
                    if (curve.Blink) _eyes.Remove(curve.Index);
                    if (curve.Lip) _lips.Remove(curve.Index);
                }
            }

            internal void Apply(Pose pose, double clock, bool? looping = null)
            {
                bool loop = looping ?? Loop;
                float time = LocalTime(clock, loop);
                float seam = time > Duration && _period > Duration ? (float)((time - Duration) / (_period - Duration)) : 0;
                float Read(Curve curve) => seam > 0 ? curve.LoopSample(Duration, seam, _meta.AreBeziersRestricted)
                    : curve.Sample(time, _meta.AreBeziersRestricted);
                float globalIn = Fade(clock, _meta.FadeInTime);
                float globalOut = loop ? 1 : Fade(Duration - time, _meta.FadeOutTime);
                float Weight(Curve curve, bool inherit = true)
                {
                    float start = curve.FadeInTime ?? -1, end = curve.FadeOutTime ?? -1;
                    float a = start < 0 ? (inherit ? globalIn : 1) : Fade(clock, start);
                    float b = loop ? 1 : end < 0 ? (inherit ? globalOut : 1) : Fade(Duration - time, end);
                    return a * b;
                }

                float blink = _blink == null ? 1 : Read(_blink), lip = _lip == null ? 0 : Read(_lip);
                if (_blink != null)
                {
                    float weight = Weight(_blink);
                    foreach (int i in _eyes) pose.BlendFromRest(i, blink, weight);
                    blink = Mathf.Lerp(1, blink, Weight(_blink, false));
                }
                if (_lip != null)
                {
                    float weight = Weight(_lip);
                    foreach (int i in _lips) pose.BlendFromRest(i, lip, weight);
                    lip *= Weight(_lip, false);
                }
                foreach (var curve in _curves)
                {
                    int i = curve.Index;
                    float value = Read(curve), weight = Weight(curve);
                    if (curve.Target == "Parameter")
                    {
                        if (curve.Blink) value *= blink;
                        if (curve.Lip) value += lip;
                        pose.BlendFromRest(i, value, weight);
                    }
                    else if (curve.Target == "PartOpacity")
                        pose.Parts[i] = Mathf.Lerp(pose.PartRest[i], Mathf.Clamp01(value), weight);
                    else pose.Opacity = Mathf.Lerp(1, Mathf.Clamp01(value), weight);
                }
            }
        }

        private static bool HasGroup(string[] ids, Pose pose)
        {
            foreach (string id in ids) if (pose.Index(id) >= 0) return true;
            return false;
        }

        private sealed class Expression
        {
            private readonly List<Modifier> _changes = new();
            internal readonly float FadeIn, FadeOut;
            internal Expression(string text, Pose pose)
            {
                var data = JsonUtility.FromJson<ExpressionData>(text);
                if (data?.Parameters == null) throw new InvalidDataException("Expected exp3 Parameters.");
                if (!Finite(data.FadeInTime) || !Finite(data.FadeOutTime)) throw new InvalidDataException("Invalid expression fade.");
                FadeIn = data.FadeInTime;
                FadeOut = data.FadeOutTime;
                foreach (var item in data.Parameters)
                {
                    if (item == null || (item.Index = pose.Index(item.Id)) < 0) continue;
                    if (!Finite(item.Value) || !(string.IsNullOrEmpty(item.Blend) || item.Blend == "Add" ||
                        item.Blend == "Multiply" || item.Blend == "Overwrite"))
                        throw new InvalidDataException("Invalid expression for " + item.Id);
                    _changes.Add(item);
                }
                if (_changes.Count == 0) throw new InvalidDataException("No expression parameters match this model.");
            }

            internal void Apply(Pose pose, float weight)
            {
                foreach (var item in _changes)
                {
                    float v = pose.Values[item.Index];
                    float target = item.Blend == "Overwrite" ? item.Value : item.Blend == "Multiply" ? v * item.Value : v + item.Value;
                    pose.Set(item.Index, Mathf.Lerp(v, target, weight));
                }
            }
        }
    }
}
