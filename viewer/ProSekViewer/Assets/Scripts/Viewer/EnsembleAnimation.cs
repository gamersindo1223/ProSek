using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace ProSek.Viewer
{
    /// <summary>One absolute scene clock. File timestamps always start at zero.</summary>
    internal sealed class EnsembleTimeline
    {
        internal readonly string Name;
        internal readonly float Start, End;
        internal readonly int Fps;
        internal readonly Action<float> Sample;
        internal readonly Action Restore;

        internal EnsembleTimeline(string name, float start, float end, int fps, Action<float> sample, Action restore = null)
        {
            if (!(start >= 0 && end > start) || float.IsInfinity(end) || fps < 1 || fps > 240)
                throw new ArgumentException("Invalid animation range or frame rate.");
            Name = string.IsNullOrEmpty(name) ? "Scene" : name;
            Start = start;
            End = end;
            Fps = fps;
            Sample = sample ?? throw new ArgumentNullException(nameof(sample));
            Restore = restore;
        }

        internal static EnsembleTimeline ForClip(IReadOnlyList<GameObject> roots, AnimationClip clip)
        {
            if (!clip || clip.length <= 0f) return null;
            var targets = PjskExporter.DistinctRoots(roots);
            int fps = clip.frameRate > 0f ? Mathf.Clamp(Mathf.RoundToInt(clip.frameRate), 1, 240) : 30;
            return new EnsembleTimeline(clip.name, 0f, clip.length, fps, time =>
            {
                foreach (GameObject target in targets) clip.SampleAnimation(target, time);
            });
        }
    }

    public static partial class PjskExporter
    {
        internal static ExportReport ExportEnsemble(IReadOnlyList<GameObject> roots, string name, string path,
            bool glb, bool shadowOff, EnsembleTimeline timeline, bool preserveRootTransforms = true)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // Don't leave truncated output (or overwrite an existing good export) on failure.
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                ExportReport report;
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    report = WriteEnsemble(roots, name, path, glb, shadowOff, timeline, preserveRootTransforms, output);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return report;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static ExportReport WriteEnsemble(IReadOnlyList<GameObject> roots, string name, string path,
            bool glb, bool shadowOff, EnsembleTimeline timeline, bool preserveRootTransforms, Stream output)
        {
            var scene = CaptureScene(roots, name, preserveRootTransforms, timeline);
            if (scene.Meshes.Count == 0) throw new InvalidOperationException("No visible triangle meshes in this range.");
            foreach (var mesh in scene.Meshes)
                if (mesh.BlendShapes != null)
                    foreach (var shape in mesh.BlendShapes)
                        if (shape.Weight.Keys != null) scene.Animation.MorphTrackCount++;
            return glb ? WriteGlb(scene, path, shadowOff, output) : WriteFbx(scene, path, shadowOff, output);
        }

        internal static List<GameObject> DistinctRoots(IReadOnlyList<GameObject> roots)
        {
            var selected = new HashSet<GameObject>();
            if (roots != null) foreach (var root in roots) if (root) selected.Add(root);
            var result = new List<GameObject>();
            if (roots != null) foreach (GameObject root in roots)
            {
                if (!root || result.Contains(root)) continue;
                Transform parent = root.transform.parent;
                while (parent && !selected.Contains(parent.gameObject)) parent = parent.parent;
                if (!parent) result.Add(root);
            }
            if (result.Count == 0) throw new ArgumentException("No scene objects selected.");
            return result;
        }

        // Only allocate arrays for varying channels. A static stage can contain thousands
        // of transforms; storing a TRS matrix per node per frame is not viable for full takes.
        private struct Track<T> where T : struct
        {
            internal T First;
            internal T[] Keys;
            internal T At(int frame) => Keys == null ? First : Keys[frame];

            internal void Expand(int frame, Motion motion, int bytes)
            {
                if (Keys != null) return;
                motion.Reserve(bytes);
                Keys = new T[motion.Count];
                for (int i = 0; i < frame; i++) Keys[i] = First;
            }

            internal void Record(T value, int frame, Motion motion, bool changed, int bytes)
            {
                if (frame == 0) First = value;
                else if (changed && Keys == null) Expand(frame, motion, bytes);
                if (Keys != null) Keys[frame] = value;
            }
        }

        private sealed class Motion
        {
            public readonly string Name;
            public readonly int Fps, Count;
            public readonly NodeMotion[] Nodes;
            public int MorphTrackCount;
            private readonly double _duration;
            private long _bytes;

            public Motion(int nodeCount, EnsembleTimeline timeline)
            {
                Nodes = new NodeMotion[nodeCount];
                if (timeline == null) return;
                Name = timeline.Name;
                Fps = timeline.Fps;
                _duration = (double)timeline.End - timeline.Start;
                double frames = _duration * Fps;
                if (frames > 180000) throw new ArgumentException("Take too long. Shorten the range or lower FPS.");
                // Avoid a duplicate terminal key from a float clip length just above a frame.
                if (Math.Abs(frames - Math.Round(frames)) <= Math.Max(.00001, timeline.End * Fps * 6e-8))
                    frames = Math.Round(frames);
                Count = Math.Max(2, (int)Math.Ceiling(frames) + 1);
            }

            internal double Seconds(int i) => i == Count - 1 ? _duration : (double)i / Fps;
            internal long Ticks(int i) => (long)Math.Round(Seconds(i) * FbxTicksPerSecond);

            internal void Reserve(int stride)
            {
                _bytes += (long)stride * Count;
                if (_bytes > 384L * 1024 * 1024)
                    throw new InvalidOperationException("Animation exceeds 384 MB. Shorten the range or lower FPS.");
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool Different(Vector3 a, Vector3 b) => (a - b).sqrMagnitude > 1e-12f;
        private static bool Different(Quaternion a, Quaternion b)
        {
            float sign = Quaternion.Dot(a, b) < 0 ? -1 : 1;
            return Math.Abs(a.x - sign * b.x) + Math.Abs(a.y - sign * b.y) +
                   Math.Abs(a.z - sign * b.z) + Math.Abs(a.w - sign * b.w) > 1e-6f;
        }

        private sealed class NodeMotion
        {
            internal Track<Vector3> Position, Scale;
            internal Track<Quaternion> Rotation;
            internal Vector3 BindScale;
            private readonly Transform _t;
            private readonly GameObject _object;
            private readonly bool _root, _zero, _active;
            private readonly Vector3 _position, _scale;
            private readonly Quaternion _rotation;

            internal NodeMotion(Transform t, bool root, bool preserve)
            {
                _t = t;
                _object = t.gameObject;
                _root = root;
                _zero = root && !preserve;
                _position = t.localPosition;
                _rotation = t.localRotation;
                _scale = t.localScale;
                _active = _object.activeSelf;
            }

            internal void Record(int frame, Motion motion)
            {
                Vector3 p = _zero ? Vector3.zero : _root ? _t.position : _t.localPosition;
                Quaternion q = _zero ? Quaternion.identity : _root ? _t.rotation : _t.localRotation;
                Vector3 s = _zero ? Vector3.one : _root ? _t.lossyScale : _t.localScale;
                if (!Finite(p.sqrMagnitude) || !Finite(s.sqrMagnitude) || !Finite(Quaternion.Dot(q, q)))
                    throw new InvalidDataException($"Invalid transform {_t.name} at sample {frame}.");
                if (frame == 0 || (BindScale.sqrMagnitude == 0 && s.sqrMagnitude > 0)) BindScale = s;
                // Both formats support animated scale, unlike GameObject activation.
                if (!_object.activeSelf) s = Vector3.zero;
                p.x = -p.x;
                q = ReflectQuatX(q.normalized);
                if (frame > 0 && Quaternion.Dot(q, Rotation.At(frame - 1)) < 0)
                    q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                Position.Record(p, frame, motion, Different(Position.First, p), 12);
                Rotation.Record(q, frame, motion, Different(Rotation.First, q), 16);
                Scale.Record(s, frame, motion, Different(Scale.First, s), 12);
            }

            internal void KeyDifferences(Vector3 p, Quaternion q, Vector3 s, Motion motion)
            {
                if (Different(Position.First, p)) Position.Expand(motion.Count, motion, 12);
                if (Different(Rotation.First, q)) Rotation.Expand(motion.Count, motion, 16);
                if (Different(Scale.First, s)) Scale.Expand(motion.Count, motion, 12);
            }

            internal void Restore()
            {
                if (!_t) return;
                if (_object.activeSelf != _active) _object.SetActive(_active);
                if (!_t.localPosition.Equals(_position) || !_t.localRotation.Equals(_rotation))
                    _t.SetLocalPositionAndRotation(_position, _rotation);
                if (!_t.localScale.Equals(_scale)) _t.localScale = _scale;
            }
        }

        private sealed class RendererState
        {
            internal readonly Renderer Renderer;
            internal readonly Track<float>[] Weights;
            internal bool Visible;
            private readonly SkinnedMeshRenderer _skin;
            private readonly bool _enabled, _off;
            private readonly float[] _saved;

            internal RendererState(Renderer renderer)
            {
                Renderer = renderer;
                _enabled = renderer.enabled;
                _off = renderer.forceRenderingOff;
                _skin = renderer as SkinnedMeshRenderer;
                if (!_skin || !_skin.sharedMesh || _skin.sharedMesh.blendShapeCount == 0) return;
                _saved = new float[_skin.sharedMesh.blendShapeCount];
                Weights = new Track<float>[_saved.Length];
                for (int i = 0; i < _saved.Length; i++) _saved[i] = _skin.GetBlendShapeWeight(i);
            }

            internal void Record(int frame, Motion motion)
            {
                Visible = Visible || Renderer.enabled && Renderer.gameObject.activeInHierarchy;
                if (Weights == null) return;
                for (int i = 0; i < Weights.Length; i++)
                {
                    float weight = _skin.GetBlendShapeWeight(i);
                    if (!Finite(weight)) throw new InvalidDataException($"Invalid morph on {_skin.name} at sample {frame}.");
                    Weights[i].Record(weight, frame, motion, weight != Weights[i].First, 4);
                }
            }

            internal void Restore()
            {
                if (!Renderer) return;
                if (Renderer.enabled != _enabled) Renderer.enabled = _enabled;
                if (Renderer.forceRenderingOff != _off) Renderer.forceRenderingOff = _off;
                if (Weights != null && _skin.sharedMesh)
                    for (int i = 0; i < _saved.Length && i < _skin.sharedMesh.blendShapeCount; i++)
                        _skin.SetBlendShapeWeight(i, _saved[i]);
            }
        }

        private static Motion SampleMotion(ExtractedScene scene, List<RendererState> renderers, EnsembleTimeline timeline)
        {
            var motion = new Motion(scene.Transforms.Count, timeline);
            var roots = new HashSet<int>(scene.RootNodeIndices);
            for (int i = 0; i < motion.Nodes.Length; i++)
                motion.Nodes[i] = new NodeMotion(scene.Transforms[i], roots.Contains(i), scene.PreserveRootTransforms);
            try
            {
                if (motion.Count > 1 && motion.Ticks(motion.Count - 1) <= motion.Ticks(motion.Count - 2))
                    throw new ArgumentException("Animation range is shorter than one clock tick.");
                float previous = -1;
                for (int k = 0; k < Math.Max(1, motion.Count); k++)
                {
                    if (timeline != null)
                    {
                        float time = (float)(timeline.Start + motion.Seconds(k));
                        if (time <= previous) throw new ArgumentException("Animation samples are too close together.");
                        previous = time;
                        timeline.Sample(time);
                    }
                    foreach (NodeMotion node in motion.Nodes) node.Record(k, motion);
                    foreach (RendererState r in renderers) r.Record(k, motion);
                }
                return motion;
            }
            finally
            {
                if (timeline != null)
                {
                    try { timeline.Restore?.Invoke(); }
                    finally
                    {
                        foreach (NodeMotion node in motion.Nodes) node.Restore();
                        foreach (RendererState r in renderers) r.Restore();
                    }
                }
            }
        }

        private static string BuildSampledGltfAnimation(ExtractedScene scene,
            Func<byte[], int, int, string, int?, string, int> addAccessor, CultureInfo inv)
        {
            Motion motion = scene.Animation;
            if (motion.Count == 0) return null;
            int input = -1;
            var samplers = new List<string>();
            var channels = new List<string>();
            void Add(int node, string path, string type, int count, float[] values)
            {
                if (input < 0)
                {
                    var times = new float[motion.Count];
                    for (int i = 0; i < times.Length; i++) times[i] = (float)motion.Seconds(i);
                    string bounds = string.Format(inv, "\"min\":[0],\"max\":[{0:R}]", times[times.Length - 1]);
                    input = addAccessor(Bytes(times), 5126, times.Length, "SCALAR", null, bounds);
                }
                int output = addAccessor(Bytes(values), 5126, count, type, null, null);
                channels.Add($"{{\"sampler\":{samplers.Count},\"target\":{{\"node\":{node},\"path\":\"{path}\"}}}}");
                samplers.Add($"{{\"input\":{input},\"output\":{output},\"interpolation\":\"LINEAR\"}}");
            }
            void Vector(int node, string path, Vector3[] keys)
            {
                if (keys == null) return;
                var values = new float[keys.Length * 3];
                for (int i = 0; i < keys.Length; i++)
                    for (int j = 0; j < 3; j++) values[3 * i + j] = keys[i][j];
                Add(node, path, "VEC3", keys.Length, values);
            }
            for (int n = 0; n < motion.Nodes.Length; n++)
            {
                NodeMotion node = motion.Nodes[n];
                Vector(n, "translation", node.Position.Keys);
                Vector(n, "scale", node.Scale.Keys);
                Quaternion[] q = node.Rotation.Keys;
                if (q == null) continue;
                var values = new float[q.Length * 4];
                for (int i = 0; i < q.Length; i++)
                    for (int j = 0; j < 4; j++) values[4 * i + j] = q[i][j];
                Add(n, "rotation", "VEC4", q.Length, values);
            }
            for (int m = 0; m < scene.Meshes.Count; m++)
            {
                var shapes = scene.Meshes[m].BlendShapes;
                if (shapes == null || !shapes.Exists(s => s.Weight.Keys != null)) continue;
                // glTF weights target the generated mesh node, not the transform or a bone.
                var values = new float[checked(motion.Count * shapes.Count)];
                for (int i = 0; i < motion.Count; i++)
                    for (int j = 0; j < shapes.Count; j++) values[i * shapes.Count + j] = shapes[j].At(i);
                Add(motion.Nodes.Length + m, "weights", "SCALAR", values.Length, values);
            }
            if (channels.Count == 0) return null;
            return $"\"animations\":[{{\"name\":\"{EscapeJson(motion.Name)}\",\"samplers\":[{string.Join(",", samplers)}],\"channels\":[{string.Join(",", channels)}]}}]";
        }

        private static byte[] Bytes(float[] values)
        {
            var bytes = new byte[values.Length * sizeof(float)];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return bytes;
        }
    }
}
