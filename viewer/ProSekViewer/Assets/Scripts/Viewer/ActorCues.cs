using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Sekai.Core.Live;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Timeline;
using Legacy = Sekai.LivePerformance;
using MeshState = Sekai.Core.Live.CharacterMeshOffClip.MeshOffState;

namespace ProSek.Viewer
{
    /// <summary>
    /// Samples actor timelines directly, including when the director is paused or scrubbed.
    /// All writes are relative to the current animated pose, never the previous cue sample.
    /// </summary>
    internal sealed class ActorCues
    {
        readonly struct Cue
        {
            internal readonly TimelineClip Clip;
            internal readonly ActorCueClip Asset;
            internal readonly bool Insert;
            internal readonly int Slot, Item;
            internal Cue(TimelineClip clip, ActorCueClip asset, bool insert, int slot, int item)
            {
                Clip = clip;
                Asset = asset;
                Insert = insert;
                Slot = slot;
                Item = item;
            }
        }

        readonly HashSet<TimelineAsset> _bound = new();
        readonly List<Cue> _cues = new();
        readonly Dictionary<GameObject, Actor> _actors = new();
        PjskPlanarReflection _reflection;
        internal int Count => _cues.Count;

        // The viewer runs a single live cast. These maps live only from Sample to
        // BeforeSample so nested camera renders and springs can query the same pose.
        static readonly Dictionary<Renderer, DisplayCameraLayerKinds> Routes = new();
        static readonly Dictionary<GameObject, SpringState> Springs = new();
        static readonly Dictionary<int, (float height, bool heelOff)> Metrics = new();
        internal static IEnumerable<Renderer> RoutedRenderers => Routes.Keys;

        internal static bool VisibleInCamera(Renderer r, bool subCamera)
        {
            if (!r || !Routes.TryGetValue(r, out var layer)) return true;
            return layer == DisplayCameraLayerKinds.Both ||
                   layer == (subCamera ? DisplayCameraLayerKinds.SubCameraOnly : DisplayCameraLayerKinds.MainCameraOnly);
        }

        internal static void AdjustMetrics(int slot, ref float height, ref float heel)
        {
            if (!Metrics.TryGetValue(slot, out var metrics)) return;
            if (metrics.height > 0f) height = metrics.height;
            if (metrics.heelOff) heel = 0f;
        }

        // Negative components mean “use the individual bone's authored default”.
        internal static bool TryGetSpringParams(GameObject root, bool neck, out float stiffness, out float drag, out float windInfluence)
        {
            var values = -Vector3.one;
            if (root && Springs.TryGetValue(root, out var state)) values = neck ? state.Neck : state.Hip;
            stiffness = values.x;
            drag = values.y;
            windInfluence = values.z;
            return stiffness >= 0f || drag >= 0f || windInfluence >= 0f;
        }

        internal static float RootWindInfluence(GameObject root) =>
            root && Springs.TryGetValue(root, out var state) ? state.RootWind : 1f;

        static readonly Regex CharacterNumber = new(@"character[ _-]*(?:insert[ _-]*)?(\d+)", RegexOptions.IgnoreCase);
        static readonly Regex ItemNumber = new(@"music[ _-]*item[ _-]*(\d+)", RegexOptions.IgnoreCase);
        static readonly Regex Number = new(@"\d+");

        // CharacterN may be on the parent group, with Insert/Item on the leaf.
        // Older timelines also have unnamed tracks ordered by character per family.
        static (bool insert, int slot, int item) Target(TrackAsset track, int fallback, bool prop)
        {
            int slot = -1, item = -1, first = -1;
            bool insert = false;
            for (var node = track; node; node = node.parent as TrackAsset)
            {
                string name = node.name ?? string.Empty;
                insert |= name.IndexOf("insert", StringComparison.OrdinalIgnoreCase) >= 0;
                if (node is CharacterOverrideTrack ov && ov._characterIndex >= 0 && slot < 0)
                {
                    slot = ov._characterIndex;
                    insert |= ov._isInsertCharacter;
                }
                var actorMatch = CharacterNumber.Match(name);
                if (slot < 0 && actorMatch.Success && int.TryParse(actorMatch.Groups[1].Value, out int index)) slot = index;
                var itemMatch = prop ? ItemNumber.Match(name) : Match.Empty;
                if (item < 0 && itemMatch.Success && int.TryParse(itemMatch.Groups[1].Value, out int id)) item = id;
                var numbers = Number.Matches(name);
                if (numbers.Count == 0) continue;
                if (first < 0 && int.TryParse(numbers[0].Value, out int n)) first = n;
                if (prop && numbers.Count > 1 && !itemMatch.Success && int.TryParse(numbers[1].Value, out int second)) item = second;
            }
            return (insert, slot >= 0 ? slot : first >= 0 ? first : fallback, item);
        }

        internal void Bind(TimelineAsset timeline)
        {
            if (!timeline || !_bound.Add(timeline)) return;
            var indices = new Dictionary<Type, int>();
            foreach (var track in timeline.GetOutputTracks())
            {
                if (!track || track.mutedInHierarchy) continue;
                var family = track.GetType();
                indices.TryGetValue(family, out int fallback);
                indices[family] = fallback + 1;
                (bool insert, int slot, int item) target = default;
                bool resolved = false;
                foreach (var clip in track.GetClips())
                {
                    if (!(clip.asset is ActorCueClip asset) || !asset || clip.duration <= 0) continue;
                    if (!resolved)
                    {
                        target = Target(track, fallback, asset is MusicItemScaleOverrideClip || asset is MusicItemUvScrollClip);
                        resolved = true;
                    }
                    _cues.Add(new Cue(clip, asset, target.insert, target.slot, target.item));
                }
            }
        }

        internal void BeforeSample()
        {
            if (_reflection) _reflection.ExcludedActors.Clear();
            _reflection = null;
            foreach (var actor in _actors.Values) actor.Restore();
            foreach (var root in Springs.Keys) if (root) NativeSprings.ResetCue(root);
            Springs.Clear();
            Routes.Clear();
            Metrics.Clear();
        }

        internal void ReleaseCast()
        {
            BeforeSample();
            foreach (var actor in _actors.Values) actor.Dispose();
            _actors.Clear();
        }

        internal void Clear()
        {
            ReleaseCast();
            _bound.Clear();
            _cues.Clear();
        }

        internal void Sample(float time, CharacterPlayer dancers, PjskPlanarReflection reflection)
        {
            if (!dancers || Count == 0) return;
            _reflection = reflection;
            float t = Mathf.Max(0f, time - dancers.StartOffset);
            bool any = false;
            foreach (var key in dancers.ActiveActorKeys)
            {
                any = true;
                SampleActor(dancers.GetActorRoot(key.isInsert, key.slot), key.isInsert, key.slot, t);
            }
            if (!any)
                for (int i = 0; i < dancers.Dancers.Count; i++) SampleActor(dancers.Dancers[i], false, i, t);
        }

        void SampleActor(GameObject root, bool insert, int slot, float time)
        {
            if (!root || !root.activeInHierarchy) return;
            if (!_actors.TryGetValue(root, out var actor)) _actors[root] = actor = new Actor(root);
            var spring = new SpringState { Speed = 1f, RootWind = 1f, Hip = -Vector3.one, Neck = -Vector3.one };
            bool accessoryTrack = false, accessoryActive = false, springTrack = false, springActive = false;
            bool springCue = false, heelOff = false, noReflection = false;
            var camera = DisplayCameraLayerKinds.Both;
            float height = 0f;
            int hide = 0;
            foreach (var cue in _cues)
            {
                if (!cue.Asset) continue;
                bool all = cue.Asset is CharacterReflectionOffAllClip || cue.Asset is Legacy.CharacterReflectionOffAllClip;
                if (!all && (insert != cue.Insert || slot != cue.Slot)) continue;
                // Active tracks gate their targets outside the union of all clip windows.
                accessoryTrack |= cue.Asset is AccessoryActiveClip;
                springTrack |= cue.Asset is SpringManagerActiveClip;
                var clip = cue.Clip;
                if (time < (float)clip.start || time >= (float)clip.end) continue;
                float local = (float)clip.ToLocalTime(time);
                switch (cue.Asset)
                {
                    case AccessoryActiveClip _: accessoryActive = true; break;
                    case CharacterHeelOffsetOffClip _: heelOff = true; break;
                    case CharacterHeightOverrideClip h:
                        if (h.Height > 0f) height = h.Height;
                        break;
                    case CharacterMeshOffClip mesh:
                        if (mesh.State != MeshState.None) hide |= 1 << (int)mesh.State;
                        break;
                    case CharacterDrawCameraSelectClip select: camera = select.DisplayCameraLayerKind; break;
                    case CharacterReflectionOffClip _:
                    case Legacy.CharacterReflectionOffClip _:
                    case CharacterReflectionOffAllClip _:
                    case Legacy.CharacterReflectionOffAllClip _:
                        noReflection = true;
                        break;
                    case EyeFlipbookClip eye: actor.SetEyes(eye, local); break;
                    case MusicItemScaleOverrideClip scale: actor.ScaleItem(cue.Item, scale.Scale); break;
                    case MusicItemUvScrollClip uv: actor.ItemUV(cue.Item, uv); break;
                    case SpringManagerActiveClip _: springActive = true; break;
                    case SpringBoneSlowClip slow:
                        springCue = true;
                        spring.Speed = Mathf.Max(0f, slow.slowMotionScale);
                        break;
                    case SpringBoneControlClip control:
                        springCue = true;
                        spring.Control(control, Mathf.Clamp01((float)((time - clip.start) / clip.duration)));
                        break;
                    case CharacterWindVolumeClip wind:
                        springCue = true;
                        spring.AddWind(wind.Params, local, actor.Position, clip.EvaluateMixIn(time) * clip.EvaluateMixOut(time));
                        break;
                }
            }
            if (springTrack || springCue)
            {
                Springs[root] = spring;
                NativeSprings.SetCue(root, !springTrack || springActive, spring.Speed, spring.Wind);
            }
            if (height > 0f || heelOff)
            {
                if (!insert) Metrics[slot] = (height, heelOff);
                actor.AdjustPose(height, heelOff);
            }
            if (hide != 0 || accessoryTrack || noReflection || camera != DisplayCameraLayerKinds.Both)
                actor.Visibility(hide, accessoryTrack && !accessoryActive, camera, noReflection ? _reflection : null);
        }

        struct SpringState
        {
            public float Speed, RootWind;
            public Vector3 Wind, Hip, Neck;

            public void Control(SpringBoneControlClip c, float t)
            {
                if (c.controlMode == SpringBoneControlMode.Parts)
                {
                    if (c.overrideHipStiffnessForce && c.HipStiffnessForce != null) Hip.x = c.HipStiffnessForce.Evaluate(t);
                    if (c.overrideHipDragForce && c.HipDragForce != null) Hip.y = c.HipDragForce.Evaluate(t);
                    if (c.overrideHipWindInfluence && c.HipWindInfluence != null) Hip.z = c.HipWindInfluence.Evaluate(t);
                    if (c.overrideNeckStiffnessForce && c.NeckStiffnessForce != null) Neck.x = c.NeckStiffnessForce.Evaluate(t);
                    if (c.overrideNeckDragForce && c.NeckDragForce != null) Neck.y = c.NeckDragForce.Evaluate(t);
                    if (c.overrideNeckWindInfluence && c.NeckWindInfluence != null) Neck.z = c.NeckWindInfluence.Evaluate(t);
                }
                else
                {
                    if (c.overrideStiffnessForce && c.StiffnessForce != null) Hip.x = Neck.x = c.StiffnessForce.Evaluate(t);
                    if (c.overrideDragForce && c.DragForce != null) Hip.y = Neck.y = c.DragForce.Evaluate(t);
                    if (c.overrideWindInfluence && c.WindInfluence != null) Hip.z = Neck.z = c.WindInfluence.Evaluate(t);
                }
            }

            // Continuous spatial wave + steady directional wind. No frame delta or
            // Random calls: the same song time always gives the same wind field.
            public void AddWind(CharacterWindVolumeParams p, float time, Vector3 position, float blend)
            {
                const float tau = 2f * Mathf.PI;
                float phase = time * tau / Mathf.Max(.1f, p.period);
                phase += p.periodRandomness * (Mathf.Sin(phase * .57f) + .5f * Mathf.Sin(phase * 1.37f));
                float spin = p.spinPeriod > 0f ? tau * time / p.spinPeriod : 0f;
                float angle = spin + Mathf.Deg2Rad * p.amplitude * Mathf.Sin(phase * .83f);
                Vector3 direction = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle));
                phase -= tau * Vector3.Dot(position, direction) / Mathf.Max(.01f, p.peakDistance);
                var fixedWind = Quaternion.Euler(0f, p.additionalWindAngle, 0f) * Vector3.forward * p.additionalWindStrength;
                Wind += blend * p.weight * (fixedWind + direction * (p.strength * Mathf.Sin(phase)));
                RootWind = Mathf.Lerp(RootWind, Mathf.Clamp01(p.rootBoneInfluence), blend);
            }
        }

        sealed class Actor
        {
            readonly Transform _offset, _import;
            readonly ParentConstraint[] _constraints;
            readonly List<Transform> _items = new();
            readonly List<Surface> _surfaces = new();
            readonly List<Renderer> _hidden = new();
            readonly Dictionary<Transform, (Vector3 scale, Vector3 position)> _poses = new();
            readonly List<(ParentConstraint constraint, int index, Vector3 offset)> _translations = new();
            public Vector3 Position => _offset ? _offset.position : Vector3.zero;

            public Actor(GameObject root)
            {
                // PositionOffset is below the animated formation transform. Scaling
                // the dancer root itself would also magnify its distance from centre.
                var imported = root.GetComponentInChildren<ImportedDancer>(true);
                _import = imported ? imported.transform : null;
                _offset = root.transform.Find("Position/PositionOffset");
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (!_offset && t.name == "PositionOffset" && (!_import || !t.IsChildOf(_import))) _offset = t;
                    if (t.name.StartsWith("MusicItem_", StringComparison.Ordinal)) _items.Add(t);
                }
                _constraints = root.GetComponentsInChildren<ParentConstraint>(true);
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                {
                    int item = _items.FindIndex(t => r.transform.IsChildOf(t));
                    _surfaces.Add(new Surface(r, item));
                }
                for (int i = 0; i < _items.Count; i++)
                {
                    var position = _items[i].Find("Position");
                    if (position) _items[i] = position;
                }
            }

            void Remember(Transform t)
            {
                if (!_poses.ContainsKey(t)) _poses.Add(t, (t.localScale, t.localPosition));
            }

            public void AdjustPose(float height, bool heelOff)
            {
                if (!_offset) return;
                Remember(_offset);
                Vector3 oldOrigin = _offset.position;
                float ratio = height > 0f && _offset.localScale.y > .001f ? height / _offset.localScale.y : 1f;
                _offset.localScale *= ratio;
                Vector3 pos = _offset.localPosition;
                pos.y = heelOff ? 0f : pos.y * ratio;
                _offset.localPosition = pos;
                // Imported models have already followed the sampled native hip in
                // world space. Apply the same change about the native actor pivot.
                if (_import && !_import.IsChildOf(_offset))
                {
                    Remember(_import);
                    _import.position = _offset.position + (_import.position - oldOrigin) * ratio;
                    _import.localScale *= ratio;
                }
                if (Mathf.Approximately(ratio, 1f)) return;
                foreach (var c in _constraints)
                {
                    if (!c || (_import && c.transform.IsChildOf(_import))) continue;
                    for (int i = 0; i < c.sourceCount; i++)
                    {
                        Vector3 original = c.GetTranslationOffset(i);
                        _translations.Add((c, i, original));
                        c.SetTranslationOffset(i, original * ratio);
                    }
                }
            }

            public void Visibility(int hide, bool hideAccessory, DisplayCameraLayerKinds camera, PjskPlanarReflection reflection)
            {
                foreach (var surface in _surfaces)
                {
                    Renderer r = surface.Renderer;
                    // Never resurrect native meshes hidden by the imported dancer,
                    // animation visibility, or another rendering subsystem.
                    if (!r || !r.enabled || r.forceRenderingOff) continue;
                    if (reflection) reflection.ExcludedActors.Add(r);
                    bool hidden = (hide & 1) != 0 || (hide & surface.Mask) != 0 || (hideAccessory && surface.Accessory);
                    if (!hidden && camera != DisplayCameraLayerKinds.Both)
                    {
                        Routes[r] = camera;
                        hidden = !VisibleInCamera(r, false);
                    }
                    if (!hidden) continue;
                    _hidden.Add(r);
                    r.forceRenderingOff = true;
                }
            }

            public void ScaleItem(int index, float scale)
            {
                if (scale <= 0f) return;
                for (int i = 0; i < _items.Count; i++)
                {
                    var t = _items[i];
                    if (!t || (index >= 0 && index != i)) continue;
                    Remember(t);
                    t.localScale = Vector3.one * scale;
                }
            }

            public void ItemUV(int index, MusicItemUvScrollClip clip)
            {
                foreach (var s in _surfaces)
                    if (s.Item >= 0 && (index < 0 || s.Item == index)) s.SetTexture(null, clip.UvScale, clip.UvOffset);
            }

            public void SetEyes(EyeFlipbookClip clip, float local)
            {
                if (!clip.EyeFlipbookTex) return;
                int columns = Mathf.Max(1, clip.Columns), rows = Mathf.Max(1, clip.Rows);
                int frame = Mathf.FloorToInt(Mathf.Max(0f, local * clip.Fps)) % (columns * rows);
                var scale = new Vector2(1f / columns, 1f / rows);
                var offset = new Vector2((frame % columns) * scale.x + clip.OffsetX,
                    (rows - 1 - frame / columns) * scale.y + clip.OffsetY);
                foreach (var s in _surfaces)
                    if (s.Item < 0 && s.HasEyes) s.SetTexture(clip.EyeFlipbookTex, scale, offset);
            }

            public void Restore()
            {
                foreach (var r in _hidden) if (r) r.forceRenderingOff = false;
                _hidden.Clear();
                foreach (var p in _poses)
                {
                    if (!p.Key) continue;
                    p.Key.localScale = p.Value.scale;
                    p.Key.localPosition = p.Value.position;
                }
                _poses.Clear();
                foreach (var tr in _translations)
                    if (tr.constraint && tr.index < tr.constraint.sourceCount)
                        tr.constraint.SetTranslationOffset(tr.index, tr.offset);
                _translations.Clear();
                foreach (var surface in _surfaces) surface.Restore();
            }

            public void Dispose()
            {
                foreach (var surface in _surfaces) surface.Dispose();
            }
        }

        // Isolate animated UV/eye changes to only the intended material slots. A
        // per-material property block would silently mask renderer-wide actor lights.
        sealed class Surface
        {
            public readonly Renderer Renderer;
            public readonly int Item, Mask;
            public readonly bool Accessory, HasEyes;
            readonly bool[] _eyes;
            Material[] _original, _animated;
            bool _swapped;

            public Surface(Renderer r, int item)
            {
                Renderer = r;
                Item = item;
                var mats = r.sharedMaterials;
                _eyes = new bool[mats.Length];
                string name = r.name.ToLowerInvariant();
                bool eyeRenderer = EyeName(name);
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (!m) continue;
                    var matName = m.name.ToLowerInvariant();
                    _eyes[i] = (eyeRenderer && mats.Length == 1) || EyeName(matName) ||
                               (m.HasProperty("_IsEye") && m.GetFloat("_IsEye") > .5f);
                    HasEyes |= _eyes[i];
                    if (i == 0) name += " " + matName;
                }
                if (item >= 0) return;
                for (var t = r.transform; t; t = t.parent)
                    if (t.name.StartsWith("HeadOptional_", StringComparison.Ordinal)) { Accessory = true; break; }
                Accessory |= name.Contains("acc") || name.Contains("accessory");
                if (name.Contains("hair")) Mask = 1 << (int)MeshState.HairHide;
                else if (name.Contains("face") || name.Contains("eye") || name.Contains("mtl_chr_0") ||
                         name.Contains("ehl") || name.Contains("head") || name.Contains("mouth")) Mask = 1 << (int)MeshState.FaceHide;
                else if (!Accessory) Mask = 1 << (int)MeshState.BodyHide;
            }

            static bool EyeName(string name) => (name.Contains("eye") || name.Contains("iris")) &&
                !name.Contains("brow") && !name.Contains("lash") && !name.Contains("highlight") && !name.Contains("lid");

            public void SetTexture(Texture texture, Vector2 scale, Vector2 offset)
            {
                if (!Renderer || !Renderer.enabled) return;
                if (_animated == null)
                {
                    _original = Renderer.sharedMaterials;
                    _animated = (Material[])_original.Clone();
                    for (int i = 0; i < _animated.Length; i++)
                    {
                        if (!_original[i] || (texture && (i >= _eyes.Length || !_eyes[i]))) continue;
                        _animated[i] = new Material(_original[i]) { hideFlags = HideFlags.HideAndDontSave };
                    }
                }
                for (int i = 0; i < _animated.Length; i++)
                {
                    Material m = _animated[i];
                    if (!m || m == _original[i]) continue;
                    string property = m.HasProperty("_MainTex") ? "_MainTex" : "_BaseMap";
                    if (!m.HasProperty(property)) continue;
                    if (texture) m.SetTexture(property, texture);
                    m.SetTextureScale(property, scale);
                    m.SetTextureOffset(property, offset);
                }
                Renderer.sharedMaterials = _animated;
                _swapped = true;
            }

            public void Restore()
            {
                if (_swapped && Renderer) Renderer.sharedMaterials = _original;
                _swapped = false;
            }

            public void Dispose()
            {
                if (_animated == null) return;
                for (int i = 0; i < _animated.Length; i++)
                {
                    if (!_animated[i] || _animated[i] == _original[i]) continue;
                    if (Application.isPlaying) UnityEngine.Object.Destroy(_animated[i]);
                    else UnityEngine.Object.DestroyImmediate(_animated[i]);
                }
            }
        }
    }
}
