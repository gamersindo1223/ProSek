using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using ProSek.Core;
using Sekai.Core.Live;
using Sekai.Rendering;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace ProSek.Viewer
{
    /// <summary>Stage timeline bindings. All clocks are absolute; overlays are removed before animation evaluates again.</summary>
    internal sealed partial class StageCues
    {
        private sealed class Cue
        {
            public TimelineClip Clip;
            public StageCueClip Asset;
            public Renderer[] Renderers;
            public Label Label;
            public Shot Shot;
            public int[] Glyphs;
            public bool Active(float t) => t >= (float)Clip.start && t < (float)Clip.end;
            public double Local(float t) => Math.Max(0, Clip.clipIn + (t - Clip.start) * Clip.timeScale);
            public float Progress(float t) => Mathf.Clamp01((float)(Local(t) / Math.Max(1e-6, Clip.duration * Clip.timeScale)));
        }

        private readonly List<Cue> _cues = new List<Cue>();
        private readonly HashSet<TrackAsset> _tracks = new HashSet<TrackAsset>();
        private readonly List<GameObject> _roots = new List<GameObject>();
        private LivePvPlayer _player;
        private PjskBundleLoader _loader;
        private int _musicId;
        private PjskPostProcess _post;
        internal int Count => _cues.Count;

        internal void Initialize(LivePvPlayer player, PjskBundleLoader loader, int musicId)
        {
            Clear();
            _player = player;
            _loader = loader;
            _musicId = musicId;
            if (!player) return;
            if (player.StageRoot) _roots.Add(player.StageRoot);
            foreach (GameObject g in player.StageDecorations) if (g) _roots.Add(g);
            if (player.ActiveCamera)
            {
                _post = player.ActiveCamera.GetComponent<PjskPostProcess>();
                foreach (Transform t in player.ActiveCamera.GetComponentsInChildren<Transform>(true))
                    if (t.name == "CameraDecoration") _roots.Add(t.gameObject);
            }
        }

        internal void Bind(TimelineAsset timeline)
        {
            if (!timeline) return;
            var tracks = timeline.GetOutputTracks().Where(t => t && !t.mutedInHierarchy).ToArray();
            var cameraTargets = CameraTargets(tracks.OfType<StageObjDrawCameraSelectTrack>().ToArray());
            foreach (TrackAsset track in tracks)
            {
                if (!_tracks.Add(track)) continue;
                Label label = null;
                Renderer[] renderers = null;
                if (track is StageObjDrawCameraSelectTrack || track is StageSpecularActiveTrack || track is WaterSurfaceTrack)
                {
                    Transform target;
                    if (track is StageObjDrawCameraSelectTrack) cameraTargets.TryGetValue(track, out target);
                    else target = Target(track, tracks);
                    if (target) renderers = target.GetComponentsInChildren<Renderer>(true);
                    else if (track is StageSpecularActiveTrack || track is WaterSurfaceTrack)
                    {
                        // The unbound singleton material tracks still have a specific shader target.
                        if (tracks.Count(x => x.GetType() == track.GetType()) == 1)
                            renderers = Children<Renderer>().ToArray();
                    }
                    if (renderers == null || renderers.Length == 0) { Missing(track); continue; }
                    if (!(track is StageObjDrawCameraSelectTrack))
                    {
                        bool water = track is WaterSurfaceTrack;
                        renderers = renderers.Where(r => Slots(r).Any(s => s.Water == water)).ToArray();
                        if (renderers.Length == 0) { Missing(track); continue; }
                    }
                }
                else if (track is TextUpdateTrack || track is TypeWriterTrack)
                {
                    Transform target = Target(track, tracks);
                    var labels = Labels(target).Take(2).ToArray();
                    if (labels.Length != 1) { Missing(track); continue; }
                    label = new Label(labels[0]);
                }
                else if (!(track is HeightFogTrack || track is CutInTrack || track is EnablePostEffectToCameraDecorationTrack)) continue;

                foreach (TimelineClip clip in track.GetClips())
                {
                    if (!(clip.asset is StageCueClip asset) || !asset || clip.duration <= 0) continue;
                    var cue = new Cue { Clip = clip, Asset = asset, Renderers = renderers, Label = label };
                    if (asset is CutInClip cut)
                    {
                        var setup = _loader?.LoadMvData(_musicId);
                        var indices = track.GetClips().Select(c => c.asset).OfType<CutInClip>().Select(c => c.cutinIndex);
                        int child = ChildFor(_musicId, setup ? setup.cutinInfo.ChildIds : null, cut.cutinIndex, indices);
                        cue.Shot = GetShot(child);
                        Windows.Add((child, clip.start, clip.end, cue.Shot != null));
                        Debug.Log($"[ProSek] Cut-in parent={_musicId:0000} index={cut.cutinIndex} child={child:0000} " +
                            $"window=[{clip.start:F5},{clip.end:F5}) cameraBound={cue.Shot != null}");
                        if (cue.Shot == null) continue;
                    }
                    if (label != null && (asset is TypeWriterClip || (track is TextUpdateTrack tt && tt.paramType == TextUpdateParamType.TypeWriter)))
                    {
                        string text = asset is TypeWriterClip writer ? writer.Text : (asset as TextUpdateClip)?.text;
                        cue.Glyphs = StringInfo.ParseCombiningCharacters(text ?? "");
                    }
                    _cues.Add(cue);
                }
            }
        }

        private static void Missing(TrackAsset track) =>
            Debug.LogWarning($"[ProSek] No unique stage binding for {track.GetType().Name} '{track.name}'.");

        private IEnumerable<T> Children<T>() where T : Component =>
            _roots.Where(g => g).SelectMany(g => g.GetComponentsInChildren<T>(true));

        private IEnumerable<Component> Labels(Transform scope)
        {
            IEnumerable<Component> components = scope ? scope.GetComponentsInChildren<Component>(true).AsEnumerable() : Children<Component>();
            return components.Where(c => c && (c is TextMesh || c.GetType().FullName == "TMPro.TextMeshPro"));
        }

        private Transform Target(TrackAsset track, TrackAsset[] tracks)
        {
            foreach (var director in Children<PlayableDirector>())
            {
                var binding = director.GetGenericBinding(track);
                Transform t = binding is GameObject g ? g.transform : (binding as Component)?.transform;
                if (t && _roots.Any(root => root && t.IsChildOf(root.transform))) return t;
            }
            bool text = track is TypeWriterTrack || track is TextUpdateTrack;
            Transform[] markers = text ? Labels(null).Select(c => c.transform).ToArray()
                : track is WaterSurfaceTrack ? Children<WaterSurfaceController>().Select(c => c.transform).ToArray()
                : Array.Empty<Transform>();
            string name = track.name ?? "";
            var candidates = markers.Length != 0 ? markers.AsEnumerable() : Children<Transform>();
            var matches = candidates.Where(t =>
                (string.Equals(name, t.name, StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith("/" + t.name, StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith(":" + t.name, StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith(" " + t.name, StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
            if (matches.Length == 1) return matches[0];
            if (string.Equals(name, "Stage", StringComparison.OrdinalIgnoreCase) && _player && _player.StageRoot)
                return _player.StageRoot.transform;
            var peers = tracks.Where(t => text ? (t is TypeWriterTrack || t is TextUpdateTrack) : t.GetType() == track.GetType()).ToArray();
            if (markers.Length != 0 && markers.Length == peers.Length) return markers[Array.IndexOf(peers, track)];
            return null;
        }

        private static readonly Dictionary<Renderer, DisplayCameraLayerKinds> Routes = new Dictionary<Renderer, DisplayCameraLayerKinds>();
        private readonly HashSet<Renderer> _routed = new HashSet<Renderer>();
        internal static IEnumerable<Renderer> RoutedRenderers => Routes.Keys;
        internal static bool VisibleInCamera(Renderer r, bool subCamera) => !r || !Routes.TryGetValue(r, out var mode) ||
            mode != (subCamera ? DisplayCameraLayerKinds.MainCameraOnly : DisplayCameraLayerKinds.SubCameraOnly);

        private void Route(Renderer r, DisplayCameraLayerKinds mode)
        {
            if (!r || (!_routed.Contains(r) && (r.forceRenderingOff || Routes.ContainsKey(r)))) return;
            _routed.Add(r);
            Routes[r] = mode;
            r.forceRenderingOff = !VisibleInCamera(r, false);
        }

        // Only touch the selected renderer/material slot. Preserve any existing indexed block
        // and inherit the renderer-wide one when adding the first per-material override.
        private sealed class Slot
        {
            public Renderer Renderer;
            public int Index;
            public bool Water, Applied;
            private readonly MaterialPropertyBlock _saved = new MaterialPropertyBlock();
            private readonly MaterialPropertyBlock _work = new MaterialPropertyBlock();
            public void Apply(WaterSurfaceClip water, float progress, float time)
            {
                if (!Applied)
                {
                    Renderer.GetPropertyBlock(_saved, Index);
                    Applied = true;
                }
                Renderer.GetPropertyBlock(_work, Index);
                if (_work.isEmpty) Renderer.GetPropertyBlock(_work);
                if (Water) SetWater(_work, water, progress, time);
                else _work.SetFloat("_StageSpecular", 1f);
                Renderer.SetPropertyBlock(_work, Index);
            }
            public void Restore()
            {
                if (Applied && Renderer) Renderer.SetPropertyBlock(_saved.isEmpty ? null : _saved, Index);
                Applied = false;
            }
        }
        private readonly Dictionary<Renderer, List<Slot>> _slots = new Dictionary<Renderer, List<Slot>>();
        private List<Slot> Slots(Renderer r)
        {
            if (_slots.TryGetValue(r, out var slots)) return slots;
            slots = new List<Slot>();
            var materials = r.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                Material mat = materials[i];
                if (!mat || !mat.shader || mat.shader.name != "ProSek/Stage") continue;
                bool reflection = mat.GetFloat("_HasReflection") > 0.5f;
                bool water = reflection && mat.GetFloat("_ReflectionMode") > 0.5f;
                bool lightMap = !reflection && mat.GetFloat("_HasLightMap") > 0.5f && mat.GetFloat("_SelfLit") < 0.5f &&
                    mat.GetFloat("_HasEmissionBlend") < 0.5f && mat.GetFloat("_Mode") < 0.5f;
                if (water || lightMap) slots.Add(new Slot { Renderer = r, Index = i, Water = water });
            }
            if (slots.Count > 0) _slots.Add(r, slots);
            return slots;
        }

        private static void SetWater(MaterialPropertyBlock b, WaterSurfaceClip c, float p, float time)
        {
            void Float(string key, Sekai.Timeline.Common.ReferenceFloatBlend v)
            {
                if (v != null) b.SetFloat(key, v.Evaluate(p));
            }
            Float("_Smoothness", c._smoothness);
            Float("_DistortionPower", c._distortionPower);
            Float("_DistortionDistance", c._distortionDistance);
            Float("_NormalPower", c._normalPower);
            Float("_WaterBrightness", c._brightness);
            Float("_RadialScale", c._radialScale);
            Float("_RadialSpreadSpeed", c._radialSpreadSpeed);
            Float("_RotationSpeed", c._rotationSpeed);
            Float("_PolarCenterMaskSize", c._polarCenterMaskSize);
            Float("_PolarCenterMaskFade", c._polarCenterMaskFade);
            if (c._waveMoveSpeed != null)
            {
                Vector2 v = c._waveMoveSpeed.Evaluate(p);
                b.SetFloat("_MoveSpeedX", v.x);
                b.SetFloat("_MoveSpeedY", v.y);
            }
            if (c._waveNoiseSize != null) b.SetVector("_NoiseTex_ST", c._waveNoiseSize.Evaluate(p));
            if (c._normalNoiseSize != null) b.SetVector("_NormalNoiseSize", c._normalNoiseSize.Evaluate(p));
            if (c._lightDir != null) b.SetVector("_LightDir", c._lightDir.Evaluate(p));
            if (c._polarCenterPos != null) b.SetVector("_CenterPos", c._polarCenterPos.Evaluate(p));
            if (c._useSecondaryNormal != null) b.SetFloat("_UseSecondaryNormal", c._useSecondaryNormal.param ? 1 : 0);
            if (c._usePolarUV != null) b.SetFloat("_UsePolarUV", c._usePolarUV.param ? 1 : 0);
            b.SetFloat("_WaterSurfaceTime", time);
        }

        // TextMeshPro isn't a required package in the viewer. Bind its real text property when
        // the package is present, and support legacy stage TextMeshes without creating a HUD.
        private sealed class Label
        {
            private readonly Component _component;
            private readonly PropertyInfo _text;
            private string _saved;
            private bool _applied;
            public Label(Component component)
            {
                _component = component;
                _text = component.GetType().GetProperty("text");
            }
            public void Apply(Cue cue, double elapsed)
            {
                if (!_component || _text == null) return;
                if (!_applied) _saved = (string)_text.GetValue(_component);
                _applied = true;
                var c = cue.Asset as TextUpdateClip;
                var w = cue.Asset as TypeWriterClip;
                string text = (w ? w.Text : c.text) ?? "";
                // The update track stores integer ticks (interpreted as milliseconds),
                // while the legacy writer exposes a floating-point seconds interval.
                double interval = w ? w.Duration : c.duration * 0.001;
                long ticks = interval > 0 ? (long)Math.Floor(elapsed / interval) : 0;
                if (cue.Glyphs != null)
                {
                    if (interval > 0 && ticks < cue.Glyphs.Length) text = text.Substring(0, cue.Glyphs[(int)ticks]);
                }
                else if (c && c.textOverwriteModeIndex == (int)TextOverwriteMode.NumCount)
                {
                    long delta = (long)c.countLimitNum - c.countStartNum;
                    long span = Math.Abs(delta);
                    long count = c.countStartNum + Math.Sign(delta) * (c.isLoop ? ticks % (span + 1) : Math.Min(ticks, span));
                    text = count.ToString("D" + Mathf.Clamp(c.digit, 1, 20), CultureInfo.InvariantCulture);
                }
                _text.SetValue(_component, text);
            }
            public void Restore()
            {
                if (_applied && _component) _text.SetValue(_component, _saved);
                _applied = false;
            }
        }

        internal void BeforeSample()
        {
            RestoreShot();
            if (_post)
            {
                if (_post.StageComposite == _composite) _post.StageComposite = null;
                _post.StageDecorationPostFx = false;
            }
            foreach (Renderer r in _routed)
            {
                if (r && !VisibleInCamera(r, false)) r.forceRenderingOff = false;
                Routes.Remove(r);
            }
            _routed.Clear();
            foreach (var entries in _slots.Values) foreach (Slot slot in entries) slot.Restore();
            for (int i = _cues.Count - 1; i >= 0; --i) _cues[i].Label?.Restore();
        }

        internal void Sample(float time)
        {
            HeightFogClip fog = null;
            float fogProgress = 0;
            Color transition = Color.clear;
            foreach (Cue cue in _cues)
            {
                if (!cue.Asset) continue;
                if (cue.Shot != null) { SampleShot(cue, time, ref transition); continue; }
                if (!cue.Active(time)) continue;
                if (cue.Asset is HeightFogClip h) { fog = h; fogProgress = cue.Progress(time); }
                else if (cue.Asset is EnablePostEffectToCameraDecorationClip) { if (_post) _post.StageDecorationPostFx = true; }
                else if (cue.Label != null) cue.Label.Apply(cue, cue.Local(time));
                else if (cue.Asset is StageObjDrawCameraSelectClip route)
                {
                    foreach (Renderer r in cue.Renderers) Route(r, route._displayCameraLayerKind);
                }
                else if (cue.Renderers != null)
                {
                    var water = cue.Asset as WaterSurfaceClip;
                    float progress = cue.Progress(time);
                    foreach (Renderer r in cue.Renderers)
                        if (r && _slots.TryGetValue(r, out var entries))
                            foreach (Slot slot in entries)
                                if (slot.Water == (water != null)) slot.Apply(water, progress, time);
                }
            }
            if (_post && (fog || transition.a > 0)) Composite(fog, fogProgress, transition);
        }

        internal void Clear()
        {
            BeforeSample();
            ReleaseShots();
            _roots.Clear();
            _tracks.Clear();
            _cues.Clear();
            _slots.Clear();
            _player = null;
            _loader = null;
            _post = null;
        }
    }
}
