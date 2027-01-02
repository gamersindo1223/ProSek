using System;
using System.IO;
using LibMMD.Model;
using Unity.Collections;
using UnityEngine;

namespace ProSek.Viewer
{
    // BDEF4 remains the native, interoperable fallback. The optional primary PMX
    // comment carries only vertices that need more; the English comment is for roles.
    internal static class PmxSkin
    {
        const string Prefix = "ProSekSkin/1:";
        const int MaxComment = 1 << 20; // same UTF-8 byte limit as the PMX reader
        const int MaxBytes = (MaxComment - 16) / 4 * 3;

        static void Check(bool ok)
        {
            if (!ok) throw new InvalidDataException("Invalid or stale PMX extended skin data.");
        }

        // Little-endian header: vertex count, bone count, record count (int32).
        // Records: global vertex (int32), count (byte), (PMX bone uint16, float32) x count.
        internal sealed class Encoder : IDisposable
        {
            readonly MemoryStream data = new();
            readonly BinaryWriter writer;
            internal int Rows { get; private set; }

            internal Encoder(int vertices, int bones)
            {
                writer = new BinaryWriter(data);
                writer.Write(vertices); writer.Write(bones); writer.Write(0);
            }

            internal void AddMesh(Mesh mesh, int start, int[] joints)
            {
                var counts = mesh.GetBonesPerVertex();
                var weights = mesh.GetAllBoneWeights();
                int cursor = 0;
                for (int i = 0; i < counts.Length; ++i)
                {
                    byte count = counts[i];
                    if (count > 4)
                    {
                        if (data.Length + 5 + count * 6 > MaxBytes)
                            throw new InvalidDataException("Extended skin exceeds the PMX comment limit. Export smaller parts separately.");
                        writer.Write(start + i); writer.Write(count);
                        float sum = 0, previous = float.PositiveInfinity;
                        for (int k = 0; k < count; ++k)
                        {
                            var w = weights[cursor + k];
                            Check((uint)w.boneIndex < joints.Length && w.weight > 0 && w.weight <= previous);
                            writer.Write(checked((ushort)joints[w.boneIndex])); writer.Write(w.weight);
                            previous = w.weight;
                            sum += w.weight;
                        }
                        Check(Mathf.Abs(sum - 1) < .001f);
                        ++Rows;
                    }
                    cursor += count;
                }
            }

            internal string Finish()
            {
                if (Rows == 0) return "";
                data.Position = 8; writer.Write(Rows); writer.Flush();
                return Prefix + Convert.ToBase64String(data.GetBuffer(), 0, (int)data.Length);
            }

            public void Dispose() => writer.Dispose();
        }

        internal static bool Restore(Mesh mesh, RawMMDModel model, BoneWeight[] native)
        {
            string text = model.Description;
            if (text == null || !text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            Check(text.Length <= MaxComment);
            byte[] bytes;
            try { bytes = Convert.FromBase64String(text.Substring(Prefix.Length)); }
            catch (FormatException e) { throw new InvalidDataException("Invalid PMX skin encoding.", e); }
            Check(bytes.Length >= 12 && bytes.Length <= MaxBytes);
            using var stream = new MemoryStream(bytes, false);
            using var reader = new BinaryReader(stream);
            int vertices = reader.ReadInt32(), bones = reader.ReadInt32(), rows = reader.ReadInt32();
            Check(vertices == mesh.vertexCount && bones == model.Bones.Length && rows > 0 && rows <= vertices && rows <= (bytes.Length - 12) / 35);

            // Build a single variable-weight stream. Assigning legacy weights first
            // would force an unsupported Unity vertex format conversion on this mesh.
            Check(native.Length == vertices);
            using var countStorage = new NativeArray<byte>(vertices, Allocator.Temp);
            using var weightStorage = new NativeArray<BoneWeight1>(4 * vertices + bytes.Length / 6, Allocator.Temp);
            var counts = countStorage;
            var weights = weightStorage;
            int dest = 0, vertex = 0;
            var units = new int[4];
            for (int row = 0; row < rows; ++row)
            {
                Check(stream.Length - stream.Position >= 5);
                int index = reader.ReadInt32(), count = reader.ReadByte();
                Check(index >= vertex && index < vertices && count > 4 && stream.Length - stream.Position >= count * 6);
                CopyUntil(index);
                var fallback = model.Vertices[index].SkinningOperator.Param as SkinningOperator.Bdef4;
                Check(fallback != null);
                counts[index] = (byte)count;
                float sum = 0, top = 0, previous = float.PositiveInfinity;
                for (int k = 0; k < count; ++k)
                {
                    int bone = reader.ReadUInt16(); float value = reader.ReadSingle();
                    Check(bone < bones && value > 0 && value <= previous && float.IsFinite(value));
                    weights[dest + k] = new BoneWeight1 { boneIndex = bone, weight = value };
                    if (k < 4) top += value;
                    sum += value;
                    previous = value;
                }
                Check(Mathf.Abs(sum - 1f) < .001f);
                for (int k = 0; k < 4; ++k)
                    Check(weights[dest + k].boneIndex == fallback.BoneId[k] &&
                        Mathf.Abs(weights[dest + k].weight / top - fallback.BoneWeight[k]) < .000001f);
                dest += count;
                vertex++;
            }
            Check(stream.Position == stream.Length);
            CopyUntil(vertices);
            mesh.SetBoneWeights(counts, weights.GetSubArray(0, dest));
            return true;

            void CopyUntil(int end)
            {
                while (vertex < end)
                {
                    int first = dest;
                    var row = native[vertex];
                    Append(row.boneIndex0, row.weight0, first);
                    Append(row.boneIndex1, row.weight1, first);
                    Append(row.boneIndex2, row.weight2, first);
                    Append(row.boneIndex3, row.weight3, first);
                    Check(dest > first);
                    if (dest - first > 1) PackOrdinaryRow(first);
                    counts[vertex++] = (byte)(dest - first);
                }
            }

            // Unity uses UNorm16 for the entire merged mesh if even one vertex
            // needs >4 bones. Distribute rounding across the closest ordinary
            // weights instead of accumulating all error on the smallest one.
            void PackOrdinaryRow(int first)
            {
                const int one = ushort.MaxValue;
                int count = dest - first, remaining = one;
                float total = 0;
                for (int k = 0; k < count; ++k) total += weights[first + k].weight;
                Check(Mathf.Abs(total - 1) < .001f);
                for (int k = 0; k < count; ++k)
                {
                    units[k] = Math.Max(1, Mathf.FloorToInt(weights[first + k].weight * one / total));
                    remaining -= units[k];
                }
                while (remaining != 0)
                {
                    int step = remaining > 0 ? 1 : -1;
                    int best = -1;
                    float priority = float.NegativeInfinity;
                    for (int k = 0; k < count; ++k)
                    {
                        if (step < 0 && units[k] <= 1) continue;
                        float score = step * (weights[first + k].weight * one / total - units[k]);
                        if (score > priority || (step < 0 && score == priority)) { priority = score; best = k; }
                    }
                    Check(best >= 0);
                    units[best] += step;
                    remaining -= step;
                }
                for (int k = 0; k < count; ++k)
                {
                    var pair = weights[first + k];
                    pair.weight = units[k] / (float)one;
                    weights[first + k] = pair;
                }
            }

            void Append(int bone, float weight, int first)
            {
                if (weight == 0) return;
                Check(weight > 0 && float.IsFinite(weight) && (uint)bone < bones);
                int p = dest++;
                while (p > first && weights[p - 1].weight < weight) { weights[p] = weights[p - 1]; --p; }
                weights[p] = new BoneWeight1 { boneIndex = bone, weight = weight };
            }
        }
    }
}
