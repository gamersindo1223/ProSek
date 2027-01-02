using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using static ProSek.Viewer.PjskLiveMonitorUpdater;

namespace ProSek.Viewer
{
    // Render-time overrides only. Actor cues can replace the entire material array, while
    // monitor routing, animation and reflections independently own enabled/forceRenderingOff.
    internal sealed partial class SceneDisplay : IDisposable
    {
        internal enum Layer { All, Native, Guest, Stage }

        internal sealed class Slot
        {
            internal Layer Layer;
            internal string Label;
            internal bool Hidden, Audience, Toon;
            internal Material Outline;
        }

        sealed class Surface
        {
            internal Renderer Renderer;
            internal Slot[] Slots;
            internal readonly List<Material> Before = new();
            internal Material[] During;
        }

        internal readonly List<Slot> Slots = new();
        internal int AudienceCount { get; private set; }
        internal bool AudienceVisible = true, StageVisible = true;
        internal float OutlineScale = 1;
        internal int Samples { get; private set; } = -1;
        internal int Revision { get; private set; }

        readonly List<GameObject> _roots = new();
        readonly Dictionary<Renderer, Surface> _surfaces = new();
        readonly List<Surface> _affected = new();
        readonly List<Surface> _patched = new();
        int _actors, _previousSamples;
        Material _invisible;
        Camera _rendering, _aaCamera;
        bool _allowMsaa, _listening;
        static readonly int Width = Shader.PropertyToID("_OutlineWidth");

        // A wardrobe change can replace an actor at an unchanged index. Keep edits only
        // on surviving renderers, e.g. a hidden sleeve when swapping the background.
        internal void Bind(IReadOnlyList<GameObject> actors, GameObject stage,
            IReadOnlyList<GameObject> decorations, bool force = false)
        {
            int actorCount = actors?.Count ?? 0;
            int count = actorCount + 1 + (decorations?.Count ?? 0);
            GameObject Root(int i) => i < actorCount ? actors[i] : i == actorCount ? stage : decorations[i - actorCount - 1];
            // Bind runs outside rendering. Recover if a camera failed mid-render
            // and Unity skipped the matching onPostRender callback.
            if (_patched.Count > 0 || _rendering) Restore();
            if (!force && _actors == actorCount && _roots.Count == count)
            {
                int i = 0;
                while (i < count && ReferenceEquals(_roots[i], Root(i))) i++;
                if (i == count) return;
            }

            var hidden = new HashSet<(Renderer, int)>();
            foreach (var surface in _surfaces.Values)
                for (int i = 0; i < surface.Slots.Length; i++)
                    if (surface.Slots[i]?.Hidden == true) hidden.Add((surface.Renderer, i));
            ClearBindings();
            _actors = actorCount;
            for (int n = 0; n < count; n++)
            {
                var root = Root(n);
                _roots.Add(root);
                if (!root) continue;
                bool scene = n >= actorCount;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (!renderer || _surfaces.ContainsKey(renderer)) continue;
                    var materials = renderer.sharedMaterials;
                    if (materials.Length == 0) continue;
                    var layer = scene ? Layer.Stage : renderer.GetComponentInParent<ImportedDancer>(true) ? Layer.Guest : Layer.Native;
                    string group = scene ? n == actorCount ? "Stage" : $"Deco {n - actorCount}" : $"{layer} {n + 1}";
                    var surface = new Surface { Renderer = renderer, Slots = new Slot[materials.Length] };
                    _surfaces.Add(renderer, surface);
                    for (int i = 0; i < materials.Length; i++)
                    {
                        var mat = materials[i];
                        if (!mat) continue;
                        var slot = new Slot
                        {
                            Layer = layer, Hidden = hidden.Contains((renderer, i)),
                            Toon = layer == Layer.Native && mat.shader == PjskMaterialRemap.CharacterToon && mat.HasProperty(Width),
                            Audience = scene && IsAudience(renderer.transform, root.transform, mat),
                            Label = $"{group} / {renderer.name} [{i + 1}] / {mat.name}"
                        };
                        if (slot.Audience) AudienceCount++;
                        surface.Slots[i] = slot;
                        Slots.Add(slot);
                    }
                }
            }
            Revision++;
            Apply();
        }

        static bool IsAudience(Transform node, Transform root, Material material)
        {
            if (material.HasProperty("_IsPenlight") && material.GetFloat("_IsPenlight") > .5f) return false;
            bool audience = false;
            bool Check(string name)
            {
                string s = name.ToLowerInvariant().Replace("_", "").Replace("-", "").Replace(" ", "");
                audience |= s.Contains("audience") || s.Contains("crowd") || s.Contains("spectator") ||
                    s.Contains("kankyaku") || s.Contains("観客") || s.Contains("観衆");
                return s.Contains("penlight") || s.Contains("lightstick") || s.Contains("glowstick") ||
                    s.Contains("cyalume") || s.Contains("ペンライト");
            }
            if (Check(material.name)) return false;
            for (; node; node = node.parent)
            {
                if (Check(node.name)) return false;
                if (node == root) break;
            }
            return audience;
        }

        bool Masked(Slot s) => s.Hidden || (!StageVisible && s.Layer == Layer.Stage) || (!AudienceVisible && s.Audience);

        internal void Apply()
        {
            Restore();
            _affected.Clear();
            foreach (var surface in _surfaces.Values)
                foreach (var s in surface.Slots)
                {
                    if (s == null || !(Masked(s) || (s.Toon && OutlineScale != 1f))) continue;
                    _affected.Add(surface);
                    break;
                }
            Listen(_affected.Count != 0);
        }

        void Listen(bool enabled)
        {
            if (_listening == enabled) return;
            _listening = enabled;
            if (enabled)
            {
                Camera.onPreCull += BeforeCamera;
                Camera.onPostRender += AfterCamera;
            }
            else
            {
                Camera.onPreCull -= BeforeCamera;
                Camera.onPostRender -= AfterCamera;
            }
        }

        // A nested reflection camera inherits the current overrides. The outermost
        // camera restores them before the next cue, seek, export or monitor update.
        void BeforeCamera(Camera camera)
        {
            if (_rendering || camera.cameraType != CameraType.Game) return;
            _rendering = camera;
            try
            {
                foreach (var surface in _affected)
                {
                    var renderer = surface.Renderer;
                    if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                    var before = surface.Before;
                    renderer.GetSharedMaterials(before);
                    if (surface.During == null || surface.During.Length != before.Count)
                        surface.During = new Material[before.Count];
                    before.CopyTo(surface.During);
                    bool changed = false;
                    for (int i = 0; i < before.Count && i < surface.Slots.Length; i++)
                    {
                        var slot = surface.Slots[i];
                        var source = before[i];
                        if (slot == null || !source) continue;
                        if (Masked(slot))
                        {
                            if (!_invisible)
                            {
                                // Existing pinned transparent pass: no depth writes, fallback or shadow caster.
                                if (!PjskMaterialRemap.Transparent) continue;
                                _invisible = new Material(PjskMaterialRemap.Transparent) { hideFlags = HideFlags.HideAndDontSave };
                                _invisible.SetFloat("_ZTest", (float)CompareFunction.Never);
                                _invisible.SetFloat("_Cutoff", 2f);
                                _invisible.SetColor("_Color", Color.clear);
                            }
                            surface.During[i] = _invisible;
                        }
                        else if (slot.Toon && OutlineScale != 1f && source.shader == PjskMaterialRemap.CharacterToon)
                        {
                            if (!slot.Outline) slot.Outline = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                            else slot.Outline.CopyPropertiesFromMaterial(source);
                            slot.Outline.SetFloat(Width, source.GetFloat(Width) * OutlineScale);
                            surface.During[i] = slot.Outline;
                        }
                        else continue;
                        changed = true;
                    }
                    if (!changed) continue;
                    _patched.Add(surface);
                    renderer.sharedMaterials = surface.During;
                }
            }
            catch { Restore(); throw; }
        }

        void AfterCamera(Camera camera)
        {
            if (camera == _rendering) Restore();
        }

        void Restore()
        {
            foreach (var surface in _patched)
            {
                if (surface.Renderer) surface.Renderer.SetSharedMaterials(surface.Before);
                surface.Before.Clear();
                Array.Clear(surface.During, 0, surface.During.Length);
            }
            _patched.Clear();
            _rendering = null;
        }

        internal void SetSamples(int samples, Camera camera)
        {
            if (Samples < 0 && samples >= 0) _previousSamples = QualitySettings.antiAliasing;
            if (Samples != samples) QualitySettings.antiAliasing = samples < 0 ? _previousSamples : samples;
            Samples = samples;
            if (samples < 0) camera = null;
            if (_aaCamera != camera)
            {
                if (_aaCamera) _aaCamera.allowMSAA = _allowMsaa;
                _aaCamera = camera;
                if (camera) _allowMsaa = camera.allowMSAA;
            }
            if (_aaCamera && _aaCamera.allowMSAA != (samples > 0)) _aaCamera.allowMSAA = samples > 0;
        }

        internal void Reset()
        {
            SetSamples(-1, null);
            StageVisible = AudienceVisible = true;
            OutlineScale = 1f;
            foreach (var s in Slots) s.Hidden = false;
            Apply();
            ReleaseCopies();
        }

        void ReleaseCopies()
        {
            foreach (var s in Slots)
            {
                if (s.Outline) DestroyOwned(s.Outline);
                s.Outline = null;
            }
            DestroyOwned(_invisible);
            _invisible = null;
        }

        void ClearBindings()
        {
            ReleaseCopies();
            _affected.Clear();
            _surfaces.Clear();
            _roots.Clear();
            Slots.Clear();
            AudienceCount = 0;
        }

        public void Dispose()
        {
            Restore();
            Listen(false);
            SetSamples(-1, null);
            ClearBindings();
        }
    }
}
