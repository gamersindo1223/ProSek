using System;
using System.Collections.Generic;
using System.Linq;
using Sekai.Live;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace ProSek.Viewer
{
    /// <summary>Bridges Timeline's sampled key components to this instance's materials and mesh.</summary>
    internal sealed class PenlightPlayerRig
    {
        internal sealed class Keys
        {
            private readonly GameObject _model;
            private readonly Transform[] _nodes;
            private readonly PlayableDirector[] _directors;
            internal readonly PenlightParameter[] Parameters;
            internal readonly PenlightAnimationKey[] Motion;
            internal readonly PenlightColor[] Colors;

            internal Keys(GameObject model)
            {
                _model = model;
                _nodes = model.GetComponentsInChildren<Transform>(true);
                _directors = model.GetComponentsInChildren<PlayableDirector>(true);
                Parameters = model.GetComponentsInChildren<PenlightParameter>(true);
                Motion = model.GetComponentsInChildren<PenlightAnimationKey>(true);
                Colors = model.GetComponentsInChildren<PenlightColor>(true);
                if (Parameters.Length == 1)
                {
                    // References on the renderer are authoritative; traversal order is not slot order.
                    Motion = PreferReferences(Parameters[0].animationKeys, Motion);
                    Colors = PreferReferences(Parameters[0].penlightColors, Colors);
                }
            }

            internal static T[] PreferReferences<T>(T[] references, T[] children) where T : PenlightKey
            {
                if (references != null)
                    foreach (T key in references)
                        if (key != null) return references;
                return children;
            }

            private T[] KeysFor<T>(PenlightParameter parameter, T[] references, T[] all) where T : PenlightKey
            {
                if (Parameters.Length == 1) return all;
                var local = PreferReferences(references, parameter.GetComponentsInChildren<T>(true));
                if (local.Length != 0) return local;
                // Flat models may share one sibling key bank. Do not borrow a key
                // owned by a different renderer in a partitioned hierarchy.
                return all.Any(k => k && Parameters.Any(p => k.transform.IsChildOf(p.transform))) ? local : all;
            }

            internal PenlightAnimationKey[] MotionFor(PenlightParameter p) => KeysFor(p, p.animationKeys, Motion);
            internal PenlightColor[] ColorsFor(PenlightParameter p) => KeysFor(p, p.penlightColors, Colors);

            private enum Kind { Unknown, Color, Motion, Renderer }

            private static Kind Parse(string name, out int slot)
            {
                slot = -1;
                if (string.IsNullOrEmpty(name)) return Kind.Unknown;
                string key = name.Replace("_", "").Replace(" ", "").Replace("-", "").ToLowerInvariant();
                int end = key.Length;
                while (end > 0 && char.IsDigit(key[end - 1])) --end;
                if (end < key.Length)
                {
                    if (!int.TryParse(key.Substring(end), out slot)) return Kind.Unknown;
                    key = key.Substring(0, end);
                }
                switch (key)
                {
                    case "penlight": return slot < 0 ? Kind.Renderer : Kind.Color;
                    case "color": case "penlightcolor": return Kind.Color;
                    case "motion": case "anim": case "animation": case "animationkey":
                    case "penlightanim": case "penlightmotion": case "penlightanimation":
                    case "penlightanimationkey": return Kind.Motion;
                    case "material": case "parameter": case "param": case "penlightparameter": case "penlightmaterial":
                        return Kind.Renderer;
                    default: return Kind.Unknown;
                }
            }

            // Don't use Transform.Find for bindings: duplicate paths must remain ambiguous.
            private Transform[] Find(string path, Transform scope)
            {
                var parts = path.Split('/');
                bool Matches(Transform node)
                {
                    for (int i = parts.Length - 1; i >= 0; --i)
                    {
                        if (!node || !node.name.Equals(parts[i], StringComparison.OrdinalIgnoreCase)) return false;
                        if (node == scope && i > 0) return false;
                        node = node.parent;
                    }
                    return true;
                }
                return _nodes.Where(n => n.IsChildOf(scope) && Matches(n)).Take(2).ToArray();
            }

            private Transform Scope(AnimationTrack track, out string name)
            {
                string path = (track.name ?? "").Trim().Replace('\\', '/').Trim('/');
                int split = path.LastIndexOf('/');
                name = path.Substring(split + 1);
                if (split >= 0)
                {
                    var roots = Find(path.Substring(0, split), _model.transform);
                    return roots.Length == 1 ? roots[0] : null;
                }
                for (var group = track.parent as TrackAsset; group; group = group.parent as TrackAsset)
                {
                    var roots = Find(group.name, _model.transform);
                    if (roots.Length > 0) return roots.Length == 1 ? roots[0] : null;
                }
                return _model.transform;
            }

            internal GameObject Resolve(AnimationTrack track, List<AnimationTrack> tracks)
            {
                GameObject bound = null;
                foreach (var director in _directors)
                {
                    var binding = director.GetGenericBinding(track);
                    var target = binding is GameObject go ? go : (binding as Component)?.gameObject;
                    if (!target || !target.transform.IsChildOf(_model.transform)) continue;
                    if (bound && bound != target) return null;
                    bound = target;
                }
                if (bound) return bound;
                string path = (track.name ?? "").Trim().Replace('\\', '/').Trim('/');
                // A complete path can be unique even when several nodes share its parent name.
                Transform[] exact = path.Contains("/") ? Find(path, _model.transform) : null;
                if (exact != null && exact.Length == 1) return exact[0].gameObject;
                Transform scope = Scope(track, out string name);
                if (!scope || name.Length == 0) return null;
                if (exact == null) exact = Find(name, scope);
                if (exact.Length == 1) return exact[0].gameObject;
                Kind kind = Parse(name, out int slot);
                if (kind == Kind.Unknown) return null;
                var parameters = Parameters.Where(p => p.transform.IsChildOf(scope)).ToArray();
                if (kind == Kind.Renderer)
                {
                    if (exact.Length > 1 || (slot >= 0 && (parameters.Length != 1 || slot > 1))) return null;
                    return parameters.Length == 1 ? parameters[0].gameObject : scope.gameObject;
                }
                // Preserve serialized holes and references outside a renderer's subtree.
                // Never infer one global slot order across independent renderers.
                bool motion = kind == Kind.Motion;
                var parameter = parameters.Length == 1 ? parameters[0] : null;
                PenlightKey[] references = parameter ? (motion ? (PenlightKey[])parameter.animationKeys : parameter.penlightColors) : null;
                bool indexed = references != null && references.Any(k => k);
                PenlightKey[] keys = indexed ? references : motion ? (PenlightKey[])scope.GetComponentsInChildren<PenlightAnimationKey>(true)
                    : scope.GetComponentsInChildren<PenlightColor>(true);
                if (keys.Length == 0) return null;
                if (slot < 0) return keys.Length == 1 && keys[0] ? keys[0].gameObject : null;

                // Include empty slots when detecting one-based labels, but only in this rig.
                bool hasZero = false, hasLast = false;
                foreach (var peer in tracks)
                {
                    if (Scope(peer, out string label) != scope || Parse(label, out int index) != kind) continue;
                    hasZero |= index == 0;
                    hasLast |= index == keys.Length;
                }
                int at = slot - (!hasZero && hasLast ? 1 : 0);
                if (!indexed || (!hasZero && !hasLast))
                {
                    // Without a reference array, use numbered keys, not traversal order.
                    // Motion 1..N can correspond to Anim_0..N-1 (and vice versa).
                    bool Has(int n) => keys.Any(k => k && Parse(k.name, out int number) == kind && number == n);
                    int keySlot = slot;
                    if (!indexed && hasZero != hasLast)
                    {
                        bool zero = Has(0), last = Has(keys.Length);
                        if (zero != last) keySlot = at + (zero ? 0 : 1);
                    }
                    var named = keys.Where(k => k && Parse(k.name, out int n) == kind && n == keySlot).Take(2).ToArray();
                    if (named.Length > 0) return named.Length == 1 ? named[0].gameObject : null;
                }
                if (!indexed && (parameters.Length > 1 || exact.Length > 1)) return null;
                return at >= 0 && at < keys.Length && keys[at] ? keys[at].gameObject : null;
            }
        }

        // ProSek/Stage reads its penlight palette at (0, COLOR.r * 4).
        private const int PaletteRows = 256;
        private PenlightParameter _parameter;
        private PenlightColor[] _colors;
        private Material[] _materials;
        private Texture2D _palette, _transparent;
        private Color[] _pixels;
        private bool _uploaded;
        private PenlightPlayerMesh _motion;

        internal void Bind(PenlightParameter parameter, MeshRenderer renderer, Keys keys, bool motionBound, bool colorBound)
        {
            _parameter = parameter;
            _colors = keys.ColorsFor(parameter);
            var motion = keys.MotionFor(parameter);
            _materials = renderer.sharedMaterials;
            bool stage = false;
            foreach (Material material in _materials)
            {
                if (material == null || !material.HasProperty("_IsPenlight")) continue;
                stage = true;
                material.SetFloat("_IsPenlight", 1f);
                // An unassigned _MainTex samples opaque white, masking the entire LUT.
                if (material.GetTexture("_MainTex") == null)
                {
                    if (_transparent == null)
                    {
                        _transparent = new Texture2D(1, 1, TextureFormat.RGBA32, false, true) { name = "Penlight alpha" };
                        _transparent.SetPixel(0, 0, Color.clear);
                        _transparent.Apply(false, true);
                    }
                    material.SetTexture("_MainTex", _transparent);
                    material.SetFloat("_Mode", 0f);
                }
            }
            if (stage && colorBound && _colors.Length != 0)
            {
                // Keep HDR keys in linear space instead of clipping bright cues to white.
                var format = SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat) ? TextureFormat.RGBAFloat : TextureFormat.RGBA32;
                _palette = new Texture2D(1, PaletteRows, format, false, true)
                {
                    name = "Penlight key colors", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat
                };
                _pixels = new Color[PaletteRows];
            }
            if (stage && motionBound && motion.Length != 0)
            {
                _motion = new PenlightPlayerMesh();
                _motion.Bind(renderer, motion);
            }
            Debug.Log($"[ProSek] Penlight rig '{renderer.name}' motion={motion.Length} colors={_colors.Length} " +
                      $"palette={_palette != null} vertexMotion={(_motion?.Enabled == true ? "FK-approx" : "off")} " +
                      $"shader={renderer.sharedMaterial?.shader?.name}");
        }

        internal void Apply()
        {
            if (_parameter == null) return;
            _motion?.Sample();
            if (_palette != null) UpdatePalette();
            foreach (Material material in _materials)
            {
                if (material == null) continue;
                if (material.HasProperty("_IsPenlight"))
                {
                    material.SetFloat("_Intensity", _parameter.bloomIntensity);
                    if (_palette != null)
                    {
                        material.SetTexture("_ColorTex", _palette);
                        material.SetFloat("_HasColorTex", 1f);
                    }
                }
                else
                {
                    // Keep the native shader's own texture and pattern data when not remapping.
                    SetIfPresent(material, "_ViewThreshold", _parameter.viewThreshold);
                    SetIfPresent(material, "_BloomIntensity", _parameter.bloomIntensity);
                    SetIfPresent(material, "_BloomSat", _parameter.BloomSatMultiplier);
                    SetIfPresent(material, "_ConsolidationRateY", _parameter.consolidationRateY);
                }
            }
        }

        private static void SetIfPresent(Material material, string property, float value)
        {
            if (material.HasProperty(property)) material.SetFloat(property, value);
        }

        private void UpdatePalette()
        {
            double sum = 0;
            foreach (var key in _colors) if (key != null && key.weight > 0f && !float.IsInfinity(key.weight)) sum += key.weight;
            // Partition the existing vertex lookup by normalized animated key weights.
            // Nothing is randomized or integrated across frames, including zero weight.
            int row = 0;
            bool changed = !_uploaded;
            double cumulative = 0;
            if (sum > 0f)
            {
                foreach (var key in _colors)
                {
                    if (key == null || !(key.weight > 0f) || float.IsInfinity(key.weight)) continue;
                    cumulative += key.weight;
                    int end = Mathf.Clamp(Mathf.RoundToInt((float)(PaletteRows * cumulative / sum)), row, PaletteRows);
                    Color color = key.color;
                    while (row < end)
                    {
                        changed |= !_pixels[row].Equals(color);
                        _pixels[row++] = color;
                    }
                }
            }
            while (row < PaletteRows)
            {
                changed |= !_pixels[row].Equals(Color.clear);
                _pixels[row++] = Color.clear;
            }
            if (!changed) return;
            _uploaded = true;
            if (_palette.format == TextureFormat.RGBAFloat) _palette.SetPixelData(_pixels, 0);
            else _palette.SetPixels(_pixels);
            _palette.Apply(false, false);
        }

        internal void Clear()
        {
            _motion?.Clear();
            PenlightPlayer.Release(_palette);
            PenlightPlayer.Release(_transparent);
        }
    }
}
