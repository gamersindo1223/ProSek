using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ProSek.Viewer
{
    internal sealed partial class MmdExport
    {
        // Some stripped player builds don't include CP932. Use the same ASCII aliases
        // in both files then, never split a double-byte character at the VMD boundary.
        static readonly Encoding Sjis = MotionEncoding();
        static Encoding MotionEncoding()
        {
            try { return Encoding.GetEncoding(932); }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException) { return Encoding.ASCII; }
        }

        static string Alias(string source, int width, HashSet<string> used)
        {
            string text = Sjis.GetString(Sjis.GetBytes(source.Replace('\0', '_').Trim()));
            if (string.IsNullOrEmpty(text)) text = "Node";
            for (int i = 0; ; i++)
            {
                string suffix = i == 0 ? "" : "_" + i;
                int count = Math.Min(width - suffix.Length, text.Length);
                while (Sjis.GetByteCount(text, 0, count) + suffix.Length > width) --count;
                string value = text.Substring(0, count) + suffix;
                if (used.Add(value)) return value;
            }
        }

        static byte[] FixedName(string name, int width)
        {
            var result = new byte[width];
            Sjis.GetBytes(name, 0, name.Length, result, 0);
            return result;
        }

        static readonly byte[] Interpolation = LinearCurve();
        static byte[] LinearCurve()
        {
            var curve = new byte[64];
            for (int lane = 0; lane < 4; ++lane)
                for (int j = lane; j < 16; ++j)
                    curve[lane * 16 + j - lane] = (byte)(j < 8 ? 20 : 107);
            return curve;
        }

        // A transform-only replica avoids evaluating viewer scripts, changing live pose,
        // animation graphs, materials, or destroying assets owned by cloned components.
        internal void WriteVmd(BinaryWriter w, AnimationClip clip)
        {
            Require(!clip || !clip.humanMotion, "VMD needs a generic transform clip. Turn off animation to save a pose.");
            int frames = clip ? checked((int)Math.Ceiling(Number(clip.length) * 30.0 - 0.00001) + 1) : 1;
            long entries = (long)frames * (bones.Count + morphs.Count);
            Require(frames > 0 && entries <= 2000000, "Motion too large (max. two million VMD keys).");
            w.Write(FixedName("Vocaloid Motion Data 0002", 30)); w.Write(FixedName(name, 20));
            w.Write(frames * bones.Count);
            var samples = new Transform[bones.Count];
            var names = new byte[bones.Count][];
            var positions = new Vector3[bones.Count];
            var rotations = new Quaternion[bones.Count];
            var shapeWeights = new float[frames * morphs.Count];
            var skins = new SkinnedMeshRenderer[morphs.Count];
            var rest = new Quaternion[bones.Count];
            var previous = new Quaternion[bones.Count];
            var origin = root.transform;
            var basis = Matrix4x4.TRS(origin.localPosition, origin.localRotation, origin.localScale).inverse;
            var basisRotation = Quaternion.Inverse(origin.localRotation);
            try
            {
                for (int i = 0; i < bones.Count; i++)
                {
                    Bone bone = bones[i];
                    Transform source = bone.Source;
                    names[i] = FixedName(bone.Name, 15);
                    rest[i] = Quaternion.Inverse(bone.Bind.rotation);
                    if (!clip) { samples[i] = source; continue; }
                    Transform t = samples[i] = new GameObject(source.name).transform;
                    if (i == 0)
                    {
                        t.gameObject.hideFlags = HideFlags.HideAndDontSave;
                        t.gameObject.SetActive(false);
                    }
                    else t.SetParent(samples[bone.Parent], false);
                    t.SetLocalPositionAndRotation(source.localPosition, source.localRotation);
                    t.localScale = source.localScale;
                }
                for (int m = 0; m < morphs.Count; ++m)
                {
                    var morph = morphs[m];
                    if (!clip) { skins[m] = morph.Skin; continue; }
                    var target = samples[morph.Part.Rigid];
                    var smr = target.GetComponent<SkinnedMeshRenderer>();
                    if (!smr)
                    {
                        smr = target.gameObject.AddComponent<SkinnedMeshRenderer>();
                        smr.sharedMesh = morph.Part.Mesh;
                    }
                    smr.SetBlendShapeWeight(morph.Index, morph.Skin.GetBlendShapeWeight(morph.Index));
                    skins[m] = smr;
                }
                for (int frame = 0; frame < frames; ++frame)
                {
                    if (clip) clip.SampleAnimation(samples[0].gameObject, Mathf.Min(frame / 30f, clip.length));
                    for (int i = 0; i < bones.Count; ++i)
                    {
                        Bone bone = bones[i];
                        int parent = bone.Parent;
                        var sample = samples[i];
                        positions[i] = clip ? basis.MultiplyPoint3x4(sample.position) : toModel.MultiplyPoint3x4(sample.position);
                        rotations[i] = ((clip ? basisRotation : Quaternion.Inverse(origin.rotation)) * sample.rotation * rest[i]).normalized;
                        // PMX joints have identity rest axes, unlike the source rig.
                        Quaternion invParent = parent < 0 ? Quaternion.identity : Quaternion.Inverse(rotations[parent]);
                        Vector3 delta = positions[i] - (Vector3)bone.Bind.GetColumn(3);
                        if (parent >= 0)
                            delta = invParent * (positions[i] - positions[parent]) -
                                ((Vector3)bone.Bind.GetColumn(3) - (Vector3)bones[parent].Bind.GetColumn(3));
                        Quaternion q = invParent * rotations[i];
                        if (frame > 0 && Quaternion.Dot(q, previous[i]) < 0f) q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                        previous[i] = q;
                        w.Write(names[i]); w.Write(frame); Vec(w, Mmd(delta));
                        Vec(w, Axis(new Vector3(q.x, q.y, q.z))); w.Write(Number(q.w));
                        w.Write(Interpolation);
                    }
                    for (int m = 0; m < morphs.Count; ++m)
                    {
                        var morph = morphs[m];
                        shapeWeights[m * frames + frame] = Number(skins[m].GetBlendShapeWeight(morph.Index) / morph.Full);
                    }
                }
                w.Write(shapeWeights.Length);
                for (int m = 0; m < morphs.Count; ++m)
                {
                    byte[] label = FixedName(morphs[m].Name, 15);
                    for (int f = 0; f < frames; ++f)
                    {
                        w.Write(label); w.Write(f); w.Write(shapeWeights[m * frames + f]);
                    }
                }
                w.Write(0); w.Write(0); w.Write(0); w.Write(0); // camera, lights, shadows, visibility/IK
            }
            finally
            {
                if (clip && samples[0])
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(samples[0].gameObject);
                    else UnityEngine.Object.DestroyImmediate(samples[0].gameObject);
                }
            }
        }
    }
}
