using System;
using Sekai.Live;
using UnityEngine;
using UnityEngine.Rendering;

namespace ProSek.Viewer
{
    /// <summary>
    /// ProSek/Stage has a penlight color lookup but no original vertex program.
    /// Move disconnected sticks using the sampled joint keys
    /// and the authored geometry. Never edit the prefab's shared mesh or synthesize
    /// an audience for unsupported layouts.
    /// </summary>
    internal sealed class PenlightPlayerMesh
    {
        private MeshRenderer _renderer;
        private Mesh _stream;
        private Vector3[] _rest, _pivots, _vertices;
        private PenlightAnimationKey[] _keys;
        private Matrix4x4 _previous;
        private Bounds _restBounds;
        private bool _sampled;
        internal bool Enabled => _stream != null;

        internal void Bind(MeshRenderer renderer, PenlightAnimationKey[] keys)
        {
            var filter = renderer.GetComponent<MeshFilter>();
            Mesh source = filter != null ? filter.sharedMesh : null;
            if (source == null || source.vertexCount == 0 || renderer.additionalVertexStreams != null) return;
            for (int i = 0; i < source.subMeshCount; ++i)
                if (source.GetTopology(i) != MeshTopology.Triangles) return;
            try
            {
                _rest = source.isReadable ? source.vertices : ReadPositions(source);
                if (_rest == null || !FindPivots(source.isReadable ? source.triangles : ReadTriangles(source))) return;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ProSek] Penlight mesh '{source.name}' using authored static geometry: {ex.Message}");
                return;
            }
            _renderer = renderer;
            _restBounds = renderer.localBounds;
            _keys = keys;
            _vertices = new Vector3[_rest.Length];
            _stream = new Mesh { name = "Penlight poses", indexFormat = source.indexFormat };
            _stream.MarkDynamic();
            _stream.vertices = _rest;
            _stream.bounds = source.bounds;
            renderer.additionalVertexStreams = _stream;
        }

        // As in PjskExporter, read non-readable Unity meshes from the public
        // graphics buffers once, at bind time. No readbacks while seeking.
        private static Vector3[] ReadPositions(Mesh mesh)
        {
            const VertexAttribute attr = VertexAttribute.Position;
            var format = mesh.GetVertexAttributeFormat(attr);
            if (mesh.GetVertexAttributeDimension(attr) < 3 ||
                (format != VertexAttributeFormat.Float32 && format != VertexAttributeFormat.Float16)) return null;
            int stream = mesh.GetVertexAttributeStream(attr);
            int stride = mesh.GetVertexBufferStride(stream);
            int offset = mesh.GetVertexAttributeOffset(attr);
            var data = new byte[checked(stride * mesh.vertexCount)];
            using (var buffer = mesh.GetVertexBuffer(stream)) buffer.GetData(data);
            var positions = new Vector3[mesh.vertexCount];
            for (int i = 0; i < positions.Length; ++i, offset += stride)
            {
                positions[i] = format == VertexAttributeFormat.Float32
                    ? new Vector3(BitConverter.ToSingle(data, offset), BitConverter.ToSingle(data, offset + 4), BitConverter.ToSingle(data, offset + 8))
                    : new Vector3(Mathf.HalfToFloat(BitConverter.ToUInt16(data, offset)),
                        Mathf.HalfToFloat(BitConverter.ToUInt16(data, offset + 2)), Mathf.HalfToFloat(BitConverter.ToUInt16(data, offset + 4)));
            }
            return positions;
        }

        private static int[] ReadTriangles(Mesh mesh)
        {
            int count = 0;
            for (int i = 0; i < mesh.subMeshCount; ++i) count = checked(count + (int)mesh.GetIndexCount(i));
            var indices = new int[count];
            byte[] data;
            using (var buffer = mesh.GetIndexBuffer())
            {
                data = new byte[checked(buffer.count * buffer.stride)];
                buffer.GetData(data);
            }
            int at = 0;
            for (int i = 0; i < mesh.subMeshCount; ++i)
            {
                var sub = mesh.GetSubMesh(i);
                for (int j = 0; j < sub.indexCount; ++j)
                {
                    int index = sub.indexStart + j;
                    indices[at++] = sub.baseVertex + (mesh.indexFormat == IndexFormat.UInt32
                        ? BitConverter.ToInt32(data, index * 4) : BitConverter.ToUInt16(data, index * 2));
                }
            }
            return indices;
        }

        private static int Root(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }
            return i;
        }

        private bool FindPivots(int[] triangles)
        {
            int[] parent = new int[_rest.Length];
            for (int i = 0; i < parent.Length; ++i) parent[i] = i;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                int root = Root(parent, triangles[i]);
                parent[Root(parent, triangles[i + 1])] = root;
                parent[Root(parent, triangles[i + 2])] = root;
            }
            var bounds = new Bounds[_rest.Length];
            for (int i = 0; i < parent.Length; ++i) bounds[i] = new Bounds(_rest[i], Vector3.zero);
            for (int i = 0; i < parent.Length; ++i) bounds[Root(parent, i)].Encapsulate(_rest[i]);
            int islands = 0;
            _pivots = new Vector3[_rest.Length];
            for (int i = 0; i < parent.Length; ++i)
            {
                var box = bounds[Root(parent, i)];
                if (parent[i] == i && box.size.sqrMagnitude > 0) ++islands;
                _pivots[i] = new Vector3(box.center.x, box.min.y, box.center.z);
            }
            return islands > 1;
        }

        // A deterministic FK approximation for the substitute shader, not the
        // proprietary packed matrix format. Values are taken only from evaluated
        // keys. Treat the signed pitch/roll fields as radians; no tempo or noise.
        private static void Pose(PenlightAnimationKey key, out Vector3 offset, out Quaternion hand)
        {
            Quaternion arm = Quaternion.Euler(key.armPitch * Mathf.Rad2Deg, key.yawOffset * Mathf.Rad2Deg,
                                             key.armRoll * Mathf.Rad2Deg);
            hand = arm * Quaternion.Euler(key.handPitch * Mathf.Rad2Deg, 0f, key.handRoll * Mathf.Rad2Deg);
            offset = key.elbowPosition + new Vector3(key.centerPosition.x, 0f, key.centerPosition.y);
            offset += (arm * Vector3.up - Vector3.up) * key.armLength;
            offset += (hand * Vector3.up - Vector3.up) * key.handLength;
        }

        internal void Sample()
        {
            if (_stream == null) return;
            // A matrix average shrinks sticks during transitions (opposing rotations can
            // flatten them entirely). Blend rigid poses, aligning quaternion signs to a
            // key from this sample only, never the previous frame or seek direction.
            float sum = 0;
            Vector3 translation = Vector3.zero;
            Vector4 rotation = Vector4.zero;
            Quaternion reference = Quaternion.identity;
            foreach (var key in _keys)
            {
                if (!key || !(key.weight > 0f) || float.IsInfinity(key.weight)) continue;
                Pose(key, out var offset, out var hand);
                if (sum == 0) reference = hand;
                translation += offset * key.weight;
                float signedWeight = Quaternion.Dot(reference, hand) < 0 ? -key.weight : key.weight;
                rotation += new Vector4(hand.x, hand.y, hand.z, hand.w) * signedWeight;
                sum += key.weight;
            }
            Matrix4x4 pose = Matrix4x4.identity;
            if (sum > 0f)
            {
                rotation /= sum;
                var hand = new Quaternion(rotation.x, rotation.y, rotation.z, rotation.w).normalized;
                pose = Matrix4x4.TRS(translation / sum, hand, Vector3.one);
            }
            if (_sampled && _previous.Equals(pose)) return;
            _previous = pose;
            _sampled = true;
            // The additional stream does not expand the shared mesh's culling bounds.
            Bounds bounds = _restBounds;
            for (int i = 0; i < _rest.Length; ++i)
            {
                _vertices[i] = sum > 0 ? _pivots[i] + pose.MultiplyPoint3x4(_rest[i] - _pivots[i]) : _rest[i];
                bounds.Encapsulate(_vertices[i]);
            }
            _stream.SetVertices(_vertices, 0, _vertices.Length, MeshUpdateFlags.DontRecalculateBounds);
            _stream.bounds = bounds;
            _renderer.localBounds = bounds;
        }

        internal void Clear()
        {
            if (_renderer != null && _stream != null && _renderer.additionalVertexStreams == _stream)
            {
                _renderer.additionalVertexStreams = null;
                if (_sampled) _renderer.localBounds = _restBounds;
            }
            PenlightPlayer.Release(_stream);
            _stream = null;
        }
    }
}
