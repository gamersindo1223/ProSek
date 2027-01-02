using System.Collections.Generic;
using ProSek.Core;
using UnityEngine;
using LiveMonitor = Sekai.Core.LiveMonitor;

namespace ProSek.Viewer
{
    /// <summary>Applies the sampled LiveMonitor and MaterialST fields to this stage only.</summary>
    public class PjskLiveMonitorUpdater : MonoBehaviour
    {
        // Sekai.Core.LiveMonitor.ImageType. Generated components store the enum as an int.
        internal const int MainImage = (int)Sekai.Core.LiveMonitorImageType.MainCamera;
        internal const int SubImage = (int)Sekai.Core.LiveMonitorImageType.SubCamera;
        internal const int SheetImage = (int)Sekai.Core.LiveMonitorImageType.AnimationSheet;
        private static readonly int MainTex = Shader.PropertyToID("_MainTex");
        private static readonly int Sheet = Shader.PropertyToID("_SheetValue");
        private static readonly int LocalTime = Shader.PropertyToID("_LocalTime");
        private static readonly int Brightness = Shader.PropertyToID("_Brightness");
        private static readonly int Fade = Shader.PropertyToID("_Fade");
        private static readonly int FadeColor = Shader.PropertyToID("_FadeColor");
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int Intensity = Shader.PropertyToID("_Intensity");
        private static readonly int BgTex = Shader.PropertyToID("_BgTex");
        private static readonly int HasBgTex = Shader.PropertyToID("_HasBgTex");
        private static readonly Vector4 SingleFrame = new Vector4(1, 1, 1, 0);

        // Explicit, shared ownership between LiveMonitor and MaterialST on the same renderer.
        // Never instantiate all slots via renderer.materials or replace another system's MPB.
        private sealed class Slot
        {
            internal readonly Material Original, Material;
            internal readonly int Index;
            private readonly float _intensity;
            private readonly Vector2 _bgScale, _bgOffset;
            private Texture _baseTexture, _applied;
            private bool _overrodeIntensity, _overrodeBg;

            internal Slot(Material source, int index)
            {
                Index = index;
                Original = source;
                Material = new Material(source) { name = source.name, hideFlags = HideFlags.DontSave };
                _baseTexture = source.GetTexture(MainTex);
                if (source.HasProperty(Intensity)) _intensity = source.GetFloat(Intensity);
                if (source.HasProperty(BgTex))
                {
                    _bgScale = source.GetTextureScale(BgTex);
                    _bgOffset = source.GetTextureOffset(BgTex);
                }
            }

            internal void SetImage(LiveMonitor m, Texture feed, Vector4 sheet, MonitorFeedRenderer feeds = null)
            {
                // Late overrides can be real textures, including external render textures.
                // A copied reference to either of our outputs is never a sheet or a backup.
                Texture current = Material.GetTexture(MainTex);
                bool IsSheet(Texture texture) => texture && feeds?.Owns(texture) != true;
                if (current != _applied && feeds?.Owns(current) != true) _baseTexture = current;
                if (feed) _applied = feed;
                else if (m && IsSheet(m.currentTexture)) _applied = m.currentTexture;
                else if (m && IsSheet(m._defaultAnimationTexture)) _applied = m._defaultAnimationTexture;
                else _applied = _baseTexture;
                if (current != _applied) Material.SetTexture(MainTex, _applied);
                if (Material.HasProperty(Sheet)) Material.SetVector(Sheet, feed ? SingleFrame : sheet);
            }

            internal void Apply(LiveMonitor m)
            {
                if (Material.HasProperty(LocalTime)) Material.SetFloat(LocalTime, m.time);
                if (Material.HasProperty(Brightness)) Material.SetFloat(Brightness, m.brightness);
                if (Material.HasProperty(Fade)) Material.SetFloat(Fade, m.fade);
                if (Material.HasProperty(FadeColor)) Material.SetColor(FadeColor, m.fadeColor);
                if (Material.HasProperty(BaseColor)) Material.SetColor(BaseColor, m.baseColor);
                if ((m.overrideIntensity || _overrodeIntensity) && Material.HasProperty(Intensity))
                {
                    _overrodeIntensity = m.overrideIntensity;
                    Material.SetFloat(Intensity, _overrodeIntensity ? m.intensity : _intensity);
                }
                if ((m.isOverrideBgTextureTilingOffset || _overrodeBg) && Material.HasProperty(BgTex))
                {
                    _overrodeBg = m.isOverrideBgTextureTilingOffset;
                    Material.SetTextureScale(BgTex, _overrodeBg ? Scale(m.bgTexTilingX, m.bgTexTilingY) : _bgScale);
                    Material.SetTextureOffset(BgTex, _overrodeBg ? new Vector2(m.bgTexOffsetX, m.bgTexOffsetY) : _bgOffset);
                }
            }
        }

        private sealed class MonitorBinding
        {
            public LiveMonitor Monitor;
            public Renderer Renderer;
            public Slot[] Slots;
            public EffectBinding Effect;
            public bool HasImage;
        }

        private sealed class EffectBinding
        {
            internal GameObject Root;
            internal readonly List<EffectRoute> Routes = new();
            internal readonly List<(Renderer renderer, int index)> Slots = new();
            internal bool Attached = true;
        }

        private readonly List<EffectBinding> _effects = new();
        private readonly List<Material> _materials = new();
        private readonly Dictionary<(Renderer renderer, int index), Slot> _owned = new();
        private readonly List<MonitorBinding> _monitors = new();
        private readonly List<(Sekai.Core.MaterialST st, Slot[] slots, EffectBinding effect)> _materialSts = new();
        private readonly List<Renderer> _screens = new();
        private MonitorFeedRenderer _feeds;
        private bool _feedsEnabled = true;
        private int _updatedFrame = -1;

        public int MonitorCount => _monitors.Count;
        public int MaterialStCount => _materialSts.Count;
        // Number of distinct requested sources, not RT allocations. Keep the UI usable
        // when feeds are switched off or a monitor is temporarily inactive.
        internal int FeedCount { get; private set; }
        internal bool HasSubFeed { get; private set; }
        internal bool ManyRequested => _feeds?.ManyRequested == true;
        internal bool PerformerGrid { get; set; }
        internal bool FeedsEnabled
        {
            get => _feedsEnabled;
            set
            {
                if (_feedsEnabled == value) return;
                _feedsEnabled = value;
                if (!value) ReleaseFeeds();
            }
        }

        // Remapping happens before binding. Prefer a serialized slot, then its
        // monitor-shader remap, then an actual screen over an arbitrary first child.
        private static int Match(Material source, LiveMonitor monitor, int count)
        {
            if (!source || !source.HasProperty(MainTex)) return 0;
            if (source == monitor._material) return 4;
            if (source.HasProperty(Sheet))
                return monitor._material && source.name == monitor._material.name + "_prosek" ? 3 : 2;
            return count == 1 && !monitor._material ? 1 : 0;
        }

        private Renderer FindScreen(LiveMonitor monitor, out int rank)
        {
            Renderer best = null;
            rank = 0;
            foreach (var r in monitor.GetComponentsInChildren<Renderer>(true))
            {
                if (r.transform != monitor.transform && r.GetComponentInParent<LiveMonitor>(true) != monitor) continue;
                r.GetSharedMaterials(_materials);
                for (int i = 0; i < _materials.Count; ++i)
                {
                    var material = _materials[i];
                    if (_owned.TryGetValue((r, i), out var slot) && material == slot.Material) material = slot.Original;
                    int score = Match(material, monitor, _materials.Count);
                    if (score <= rank) continue;
                    best = r;
                    rank = score;
                }
                _materials.Clear();
            }
            return best;
        }

        private Slot[] BindSlots(Renderer r, LiveMonitor monitor, EffectBinding effect, int rank = 0)
        {
            var slots = new List<Slot>();
            var materials = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; ++i)
            {
                var source = materials[i];
                if (!source || !source.HasProperty(MainTex)) continue;
                // A bezel and a screen can be submeshes of the same mesh.
                _owned.TryGetValue((r, i), out Slot slot);
                if (monitor && Match(slot?.Original ?? source, monitor, materials.Length) != rank) continue;
                if (slot == null)
                {
                    slot = new Slot(source, i);
                    _owned.Add((r, i), slot);
                    effect?.Slots.Add((r, i));
                    materials[i] = slot.Material;
                    changed = true;
                }
                if (materials[i] == slot.Material) slots.Add(slot);
            }
            if (changed) r.sharedMaterials = materials;
            return slots.ToArray();
        }

        public void BindHierarchy(GameObject root) => BindHierarchy(root, null);

        private void BindHierarchy(GameObject root, EffectBinding effect)
        {
            if (!root) return;
            foreach (var m in root.GetComponentsInChildren<LiveMonitor>(true))
            {
                if (!m || _monitors.Exists(b => b.Monitor == m)) continue;
                var r = FindScreen(m, out int rank);
                if (!r) continue;
                var slots = BindSlots(r, m, effect, rank);
                if (slots.Length == 0) continue;
                _monitors.Add(new MonitorBinding { Monitor = m, Renderer = r, Slots = slots, Effect = effect });
            }
            foreach (var st in root.GetComponentsInChildren<Sekai.Core.MaterialST>(true))
            {
                if (!st || _materialSts.Exists(b => b.st == st)) continue;
                var r = st.GetComponent<Renderer>();
                if (!r) continue;
                var slots = BindSlots(r, null, effect);
                if (slots.Length > 0) _materialSts.Add((st, slots, effect));
            }
        }

        // Bind once per instance, not per clip edge. Keep the private material clones in
        // the pool but put the originals back while the effect is inactive.
        internal void BindEffect(GameObject instance)
        {
            if (!instance) return;
            foreach (var bound in _effects) if (bound.Root == instance) return;
            var effect = new EffectBinding { Root = instance };
            EffectRoute.Bind(instance, effect.Routes);
            BindHierarchy(instance, effect);
            if (effect.Routes.Count == 0 && effect.Slots.Count == 0) return;
            _effects.Add(effect);
            _updatedFrame = -1;
        }

        private void SetAttached(EffectBinding effect, bool attach)
        {
            if (effect.Attached == attach) return;
            effect.Attached = attach;
            foreach (var key in effect.Slots)
            {
                var (r, index) = key;
                if (!r) continue;
                Slot slot = _owned[key];
                r.GetSharedMaterials(_materials);
                // Never replace a slot that a different system has since taken over.
                if (index < _materials.Count && _materials[index] == (attach ? slot.Original : slot.Material))
                {
                    _materials[index] = attach ? slot.Material : slot.Original;
                    r.SetSharedMaterials(_materials);
                }
                _materials.Clear();
            }
        }

        internal void SyncEffects()
        {
            bool removed = false;
            bool enabledNow = isActiveAndEnabled;
            for (int i = _effects.Count - 1; i >= 0; --i)
            {
                var effect = _effects[i];
                if (!effect.Root) // e.g. a socket was destroyed on cast replacement
                {
                    ReleaseEffect(i);
                    removed = true;
                    continue;
                }
                bool active = enabledNow && effect.Root.activeInHierarchy;
                if (!active && !effect.Attached) continue;
                SetAttached(effect, active);
                foreach (var route in effect.Routes)
                {
                    if (active) route.ApplyMain();
                    else route.Restore();
                }
            }
            if (removed) RefreshSources();
        }

        private void SuspendEffects()
        {
            foreach (var effect in _effects)
            {
                foreach (var route in effect.Routes) route.Restore();
                SetAttached(effect, false);
            }
        }

        internal void RouteSubEffects(MonitorFeedRenderer capture)
        {
            foreach (var effect in _effects)
                if (effect.Attached)
                    foreach (var route in effect.Routes) route.ApplySub(capture);
        }

        private void ReleaseEffect(int index)
        {
            var effect = _effects[index];
            _effects.RemoveAt(index);
            foreach (var route in effect.Routes) route.Restore();
            SetAttached(effect, false);
            _monitors.RemoveAll(b => b.Effect == effect);
            _materialSts.RemoveAll(b => b.effect == effect);
            foreach (var key in effect.Slots)
            {
                DestroyOwned(_owned[key].Material);
                _owned.Remove(key);
            }
        }

        internal void ClearEffects()
        {
            if (_effects.Count == 0) return;
            for (int i = _effects.Count - 1; i >= 0; --i) ReleaseEffect(i);
            RefreshSources();
        }

        private void RefreshSources()
        {
            _screens.Clear();
            if (_feeds == null) return;
            int sources = CollectScreens(out _, out _);
            _feeds.Trim(sources);
        }

        internal void ConfigureFeeds(PjskBundleLoader loader, int musicId, Camera main, Transform rigRoot)
        {
            ReleaseFeeds();
            // The first camera surface may arrive minutes later with a spawned effect.
            // Capture cameras, rigs and targets are still allocated only on demand.
            _feeds = main ? new MonitorFeedRenderer(loader, musicId, main, rigRoot) : null;
            SyncEffects();
            CollectScreens(out _, out _);
            if (_monitors.Count > 0)
                Debug.Log($"[ProSek] Monitor {musicId:0000}: {_monitors.Count} screens, {FeedCount} requested feeds, {_screens.Count} camera surfaces");
        }

        private int CollectScreens(out int demand, out int composite)
        {
            _screens.Clear();
            demand = composite = 0;
            int sources = 0;
            bool haveFrustum = false;
            foreach (var b in _monitors)
            {
                // A same-frame seek, disabled controller or lost component can turn a
                // camera panel back into scenery before the next UpdateAll. Detach only
                // these stale images before rendering into their former targets.
                if (b.HasImage && (!b.Monitor || !b.Monitor.isActiveAndEnabled ||
                    b.Monitor.imageType != MainImage && b.Monitor.imageType != SubImage)) ApplyImage(b, false, true);
                if (!b.Monitor || !b.Renderer) continue;
                int mode = b.Monitor.imageType;
                if (mode != MainImage && mode != SubImage) continue;
                int bit = 1 << mode;
                sources |= bit;
                if ((b.Effect != null && !b.Effect.Attached) || !b.Monitor.isActiveAndEnabled) continue;
                // An animation or display override may have replaced the slot since
                // binding. Do not cull the replacement, or use stale compositing state.
                bool attached = false, background = false;
                b.Renderer.GetSharedMaterials(_materials);
                foreach (var slot in b.Slots)
                {
                    if (!slot.Material || slot.Index >= _materials.Count || _materials[slot.Index] != slot.Material) continue;
                    attached = true;
                    background |= slot.Material.HasProperty(HasBgTex) && slot.Material.GetFloat(HasBgTex) > 0.5f;
                }
                _materials.Clear();
                if (!attached) continue;
                _screens.Add(b.Renderer);
                if (!_feedsEnabled || _feeds == null || !b.Renderer.enabled || b.Renderer.forceRenderingOff ||
                    !b.Renderer.gameObject.activeInHierarchy) continue;
                if ((demand & bit) != 0 && (!background || (composite & bit) != 0)) continue;
                if (!_feeds.InView(b.Renderer, ref haveFrustum)) continue;
                demand |= bit;
                if (background) composite |= bit;
            }
            HasSubFeed = _feeds != null && (sources & (1 << SubImage)) != 0;
            FeedCount = _feeds == null ? 0 : (sources & 1) + ((sources >> 1) & 1);
            return sources;
        }

        // Called synchronously after the final directed/manual pose, not in OnRenderImage
        // or at end of frame. Repeated samples at the same timestamp can have new poses.
        internal void RenderFeeds(float time)
        {
            if (_feeds == null || _monitors.Count == 0 || _feeds.Rendering || Camera.current || !isActiveAndEnabled) return;
            CollectScreens(out int demand, out int composite);
            if (!_feedsEnabled) return;
            // Also support callers sampling outside the normal UpdateAll/RenderFeeds pair.
            if (_updatedFrame != Time.frameCount) UpdateAll();
            _feeds.Render(time, demand, composite, _screens, this);
            // Publish newly created targets immediately, including seeks and offscreen grabs.
            ApplyImages(false);
        }

        private void ReleaseFeeds()
        {
            if (_feeds == null) return;
            ApplyImages(false, true);
            _feeds.Release();
        }

        internal void DetachFeeds()
        {
            ReleaseFeeds();
            SuspendEffects();
            _feeds = null;
            FeedCount = 0;
            HasSubFeed = false;
            _screens.Clear();
        }

        public void ClearBindings()
        {
            DetachFeeds();
            ClearEffects();
            _monitors.Clear();
            _materialSts.Clear();
            foreach (var pair in _owned)
            {
                var (r, index) = pair.Key;
                Slot slot = pair.Value;
                if (r)
                {
                    var materials = r.sharedMaterials;
                    if (index < materials.Length && materials[index] == slot.Material)
                    {
                        materials[index] = slot.Original;
                        r.sharedMaterials = materials;
                    }
                }
                DestroyOwned(slot.Material);
            }
            _owned.Clear();
            _updatedFrame = -1;
        }

        internal static void DestroyOwned(Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private void OnEnable() => SyncEffects();
        private void OnDisable()
        {
            ReleaseFeeds();
            SuspendEffects();
        }
        private void OnDestroy() => ClearBindings();
        private void LateUpdate()
        {
            if (_updatedFrame != Time.frameCount) UpdateAll();
        }

        private static Vector2 Scale(float x, float y) => new Vector2(
            Mathf.Abs(x) > 1e-5f ? x : 1f, Mathf.Abs(y) > 1e-5f ? y : 1f);

        private void ApplyImages(bool allProperties, bool detach = false)
        {
            foreach (var b in _monitors) ApplyImage(b, allProperties, detach);
        }

        private void ApplyImage(MonitorBinding b, bool allProperties, bool detach)
        {
            var m = b.Monitor;
            if (!detach && b.Effect != null && !b.Effect.Attached) return;
            if ((!m || !b.Renderer) && !b.HasImage) return;
            var feed = !detach && _feedsEnabled && m && b.Renderer && m.isActiveAndEnabled ? _feeds?.Image(m.imageType) : null;
            b.HasImage = feed;
            var sheet = SingleFrame;
            if (m && !feed)
            {
                int tx = Mathf.Max(1, m.tileX > 0 ? m.tileX : m.currentTileX);
                int ty = Mathf.Max(1, m.tileY > 0 ? m.tileY : m.currentTileY);
                sheet = new Vector4(1f / tx, 1f / ty, (float)tx * ty, m.fps > 0 ? m.fps : m.currentFps);
            }
            foreach (var slot in b.Slots)
            {
                if (!slot.Material) continue;
                slot.SetImage(m, feed, sheet, _feeds);
                if (m && allProperties) slot.Apply(m);
            }
        }

        public void UpdateAll()
        {
            _updatedFrame = Time.frameCount;
            ApplyImages(true);
            foreach (var (st, slots, effect) in _materialSts)
            {
                if (!st || effect != null && !effect.Attached) continue;
                var scale = Scale(st.tilingX, st.tilingY);
                var offset = new Vector2(st.offsetX, st.offsetY);
                foreach (var slot in slots)
                {
                    if (!slot.Material) continue;
                    slot.Material.SetTextureScale(MainTex, scale);
                    slot.Material.SetTextureOffset(MainTex, offset);
                }
            }
        }

#if UNITY_EDITOR
        [UnityEditor.MenuItem("Tools/ProSek/Test Monitor Feeds")]
        public static void TestMonitorFeeds()
        {
            var root = new GameObject("MonitorTest") { hideFlags = HideFlags.HideAndDontSave };
            Material original = null;
            try
            {
                var updater = root.AddComponent<PjskLiveMonitorUpdater>();
                var screen = root.AddComponent<MeshRenderer>();
                original = new Material(Shader.Find("ProSek/Monitor")) { mainTexture = Texture2D.blackTexture };
                screen.sharedMaterial = original;
                var m = root.AddComponent<LiveMonitor>();
                m.imageType = SheetImage;
                m.tileX = 3; m.tileY = 2; m.fps = 12;
                updater.BindHierarchy(root);
                updater.BindHierarchy(root);
                updater.UpdateAll();
                var mat = screen.sharedMaterial;
                if (updater.MonitorCount != 1 || mat == original || mat.GetVector(Sheet).z != 6)
                    throw new System.InvalidOperationException("Screen binding or sheet size");
                var slot = updater._owned[(screen, 0)];
                slot.SetImage(m, Texture2D.whiteTexture, Vector4.zero);
                if (mat.mainTexture != Texture2D.whiteTexture || mat.GetVector(Sheet) != SingleFrame)
                    throw new System.InvalidOperationException("Camera feed was tiled");
                updater.UpdateAll();
                if (mat.mainTexture != Texture2D.blackTexture || mat.GetVector(Sheet).w != 12)
                    throw new System.InvalidOperationException("Sheet not restored after seek");
                var camera = root.AddComponent<Camera>();
                camera.enabled = false;
                updater.ConfigureFeeds(null, 0, camera, null);
                if (updater.FeedCount != 0) throw new System.InvalidOperationException("Sheet requested a camera");
                m.imageType = SubImage;
                updater.FeedsEnabled = false;
                updater.CollectScreens(out int demand, out _);
                if (updater.FeedCount != 1 || demand != 0 || mat.mainTexture != Texture2D.blackTexture)
                    throw new System.InvalidOperationException("Disabled source unavailable or still attached");
                MonitorFeedRig.TestSampling(camera, updater);
                MonitorFeedRig.CheckDirectedFeed();
                updater.ClearBindings();
                if (screen.sharedMaterial != original || updater.FeedCount != 0)
                    throw new System.InvalidOperationException("Monitor ownership not released");
                Debug.Log("[ProSek] Monitor feed binding test passed");
            }
            finally { DestroyOwned(root); DestroyOwned(original); }
        }
#endif
    }
}
