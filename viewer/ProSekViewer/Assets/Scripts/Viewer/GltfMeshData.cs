using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using UnityEngine;

namespace ProSek.Viewer
{
    // The GLB preflight and the VRM/GLB decoder must agree about accessor ranges.
    // Limits refer to the declared buffer, not its optional BIN padding.
    internal sealed class GltfMeshData
    {
        readonly XElement[] accessors, views;
        readonly byte[] bin;
        readonly int size;

        internal GltfMeshData(XElement[] accessors, XElement[] views, byte[] bin, int size)
        {
            Check(size > 0 && size <= bin.Length && bin.Length - size <= 3, "Invalid glTF buffer size.");
            this.accessors = accessors;
            this.views = views;
            this.bin = bin;
            this.size = size;
        }

        static void Check(bool valid, string error)
        {
            if (!valid) throw new InvalidDataException(error);
        }

        XElement Accessor(XElement field, string type, int count)
        {
            int id = (int?)field ?? -1;
            Check((uint)id < accessors.Length, "Missing glTF accessor.");
            var a = accessors[id];
            Check(count > 0 && count <= 2000000 && (int?)a.Element("count") == count && (string)a.Element("type") == type,
                "glTF attribute does not match its primitive.");
            return a;
        }

        (int start, int stride) Range(XElement source, int count, int width, int components, bool packed = false)
        {
            int id = (int?)source?.Element("bufferView") ?? -1;
            Check((uint)id < views.Length, "Missing glTF buffer view.");
            var view = views[id];
            int start = (int?)view.Element("byteOffset") ?? 0;
            int length = (int?)view.Element("byteLength") ?? 0;
            int offset = (int?)source.Element("byteOffset") ?? 0;
            int bytes = components * width;
            int stride = (int?)view.Element("byteStride") ?? bytes;
            Check((int?)view.Element("buffer") == 0 && start >= 0 && length > 0 && start <= size - length &&
                  offset >= 0 && start % width == 0 && offset % width == 0 && stride >= bytes && stride <= 252 &&
                  offset + (count - 1L) * stride + bytes <= length, "Invalid glTF attribute bounds or alignment.");
            if (packed)
                Check(view.Element("byteStride") == null && view.Element("target") == null, "Sparse glTF views must be tightly packed.");
            else
                Check(stride % 4 == 0 && (start + offset) % 4 == 0, "Misaligned glTF vertex attribute.");
            return (start + offset, stride);
        }

        uint Unsigned(int p, int width) => width == 1 ? bin[p] : width == 2 ? BitConverter.ToUInt16(bin, p) : BitConverter.ToUInt32(bin, p);

        // Bound expanded work across all mesh instances, including shared accessors.
        int skinSlots = 16000000;

        (int start, int stride, int width) SkinAttribute(XElement field, int count, bool weights)
        {
            var a = Accessor(field, "VEC4", count);
            int type = (int?)a.Element("componentType") ?? 0;
            bool normalized = (bool?)a.Element("normalized") == true;
            bool valid = type == 5126 ? weights && !normalized : (type == 5121 || type == 5123) && normalized == weights;
            Check(valid && a.Element("sparse") == null, "Invalid glTF skin attribute encoding.");
            int width = type == 5121 ? 1 : type == 5123 ? 2 : 4;
            var data = Range(a, count, width, 4);
            return (data.start, data.stride, width);
        }

        // JOINTS_n and WEIGHTS_n are consecutive sets of four, not four independent
        // distributions. Normalize once, after merging repeated joints across sets.
        internal void ReadSkin(XElement attrs, int vertices, int joints, List<byte> counts = null, List<BoneWeight1> weights = null)
        {
            int fields = 0;
            foreach (var field in attrs.Elements())
            {
                string name = field.Name.LocalName;
                if (name.StartsWith("JOINTS_", StringComparison.Ordinal) || name.StartsWith("WEIGHTS_", StringComparison.Ordinal)) fields++;
            }
            if (fields == 0 && joints == 0) return;
            Check(fields >= 2 && fields <= 16 && fields % 2 == 0, "Missing or excessive glTF skin sets.");
            int sets = fields / 2;
            int slots = 4 * sets;
            Check(vertices > 0 && vertices <= skinSlots / slots, "Excessive glTF skin data.");
            skinSlots -= vertices * slots;
            var ids = new (int start, int stride, int width)[sets];
            var values = new (int start, int stride, int width)[sets];
            for (int set = 0; set < sets; ++set)
            {
                ids[set] = SkinAttribute(attrs.Element("JOINTS_" + set), vertices, false);
                values[set] = SkinAttribute(attrs.Element("WEIGHTS_" + set), vertices, true);
            }
            var row = new BoneWeight1[slots];
            for (int v = 0; v < vertices; ++v)
            {
                int used = 0;
                float total = 0;
                for (int set = 0; set < sets; ++set)
                {
                    var j = ids[set]; var w = values[set];
                    int jp = j.start + v * j.stride, wp = w.start + v * w.stride;
                    for (int k = 0; k < 4; ++k, jp += j.width, wp += w.width)
                    {
                        int bone = (int)Unsigned(jp, j.width);
                        float value = w.width == 4 ? BitConverter.ToSingle(bin, wp) : Unsigned(wp, w.width) / (w.width == 1 ? 255f : 65535f);
                        Check((joints == 0 || bone < joints) && value >= 0 && float.IsFinite(value), "Invalid glTF skin joint or weight.");
                        if (value == 0) continue;
                        total += value;
                        if (weights == null || joints == 0) continue; // validation only
                        int slot = 0;
                        while (slot < used && row[slot].boneIndex != bone) slot++;
                        if (slot == used) row[used++] = new BoneWeight1 { boneIndex = bone, weight = value };
                        else row[slot].weight += value;
                    }
                }
                Check(float.IsFinite(total), "Invalid glTF skin weight sum.");
                if (weights == null || joints == 0) continue;
                // Retain the original root fallback only for a completely empty row.
                if (used == 0) { counts.Add(1); weights.Add(new BoneWeight1 { weight = 1 }); continue; }
                // Unity requires descending weights. Preserve source order on ties.
                for (int k = 1; k < used; ++k)
                {
                    var item = row[k];
                    int p = k;
                    while (p > 0 && row[p - 1].weight < item.weight) { row[p] = row[p - 1]; --p; }
                    row[p] = item;
                }
                counts.Add((byte)used);
                for (int k = 0; k < used; ++k)
                {
                    row[k].weight /= total;
                    weights.Add(row[k]);
                }
            }
        }

        // Only POSITION morph deltas may be sparse. The caller starts with a cleared
        // primitive slice. Sparse entries REPLACE a dense base or implicit zeros.
        internal void ReadMorph(XElement field, int vertices, Action<int, float, float, float> put = null)
        {
            var a = Accessor(field, "VEC3", vertices);
            Check((int?)a.Element("componentType") == 5126 && (bool?)a.Element("normalized") != true,
                "Expected float glTF POSITION morphs.");
            var sparse = a.Element("sparse");
            if (a.Element("bufferView") != null)
            {
                var data = Range(a, vertices, 4, 3);
                for (int i = 0; i < vertices; i++) Read(i, data.start + i * data.stride);
            }
            else Check(sparse != null && a.Element("byteOffset") == null, "Missing glTF morph base.");
            if (sparse == null) return;

            int count = (int?)sparse.Element("count") ?? 0;
            var indices = sparse.Element("indices");
            int type = (int?)indices?.Element("componentType") ?? 0;
            Check(count > 0 && count <= vertices && (type == 5121 || type == 5123 || type == 5125),
                "Invalid sparse glTF morph count or index type.");
            int width = type == 5121 ? 1 : type == 5123 ? 2 : 4;
            var index = Range(indices, count, width, 1, true);
            var value = Range(sparse.Element("values"), count, 4, 3, true);
            int previous = -1;
            for (int k = 0; k < count; ++k)
            {
                uint vertex = Unsigned(index.start + k * width, width);
                Check(vertex < vertices && (int)vertex > previous, "Sparse glTF morph indices must increase within the primitive.");
                previous = (int)vertex;
                Read(previous, value.start + k * value.stride);
            }

            void Read(int i, int p)
            {
                float x = BitConverter.ToSingle(bin, p), y = BitConverter.ToSingle(bin, p + 4), z = BitConverter.ToSingle(bin, p + 8);
                Check(float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z), "Non-finite glTF morph delta.");
                put?.Invoke(i, x, y, z);
            }
        }
    }
}
