using System.Collections.Generic;
using Sekai.Core.Live;
using UnityEngine;

namespace ProSek.Viewer
{
    public partial class LivePvPlayer
    {
        private void BindSpawnedEffect(GameObject instance) => EnsureMonitorUpdater().BindEffect(instance);

        private void SyncEffectRoutes()
        {
            if (_monitorUpdater) _monitorUpdater.SyncEffects();
        }

        private void ClearEffectRoutes()
        {
            if (_monitorUpdater) _monitorUpdater.ClearEffects();
        }

#if UNITY_EDITOR
        internal static void CheckEffectRoutes()
        {
            var root = new GameObject("Effect routing fixture") { hideFlags = HideFlags.HideAndDontSave };
            var player = root.AddComponent<LivePvPlayer>();
            var updater = player.EnsureMonitorUpdater();
            bool fog = RenderSettings.fog;
            Material original = null;
            GameObject Child(string name, GameObject parent)
            {
                var child = new GameObject(name) { layer = 29 };
                child.transform.SetParent(parent.transform, false);
                return child;
            }
            var fx = Child("Pooled effect", root);
            fx.transform.localPosition = Vector3.forward * 2;
            var main = fx.AddComponent<MeshRenderer>();
            var marker = fx.AddComponent<EffectDrawCameraSelectController>();
            marker.Layer = DisplayCameraLayerKinds.MainCameraOnly;
            var sub = Child("Sub only", fx).AddComponent<MeshRenderer>();
            var secondary = sub.gameObject.AddComponent<EffectDrawCameraSelectController>();
            JsonUtility.FromJsonOverwrite("{\"_displayCameraLayerKind\":1}", secondary);
            var hidden = Child("Previously hidden", sub.gameObject).AddComponent<MeshRenderer>();
            hidden.forceRenderingOff = true;
            var both = Child("Both", fx).AddComponent<MeshRenderer>();
            both.gameObject.AddComponent<EffectDrawCameraSelectController>().Layer = DisplayCameraLayerKinds.Both;
            var stage = Child("Stage cue marker", root).AddComponent<MeshRenderer>();
            stage.gameObject.AddComponent<StageObjDrawCameraSelectController>();
            var panel = Child("Sub image on main-only surface", fx).AddComponent<MeshRenderer>();
            panel.gameObject.AddComponent<Sekai.Core.LiveMonitor>().imageType = PjskLiveMonitorUpdater.SubImage;
            panel.gameObject.AddComponent<Sekai.Core.MaterialST>();
            var preview = Child("Main image", fx).AddComponent<MeshRenderer>();
            preview.gameObject.AddComponent<Sekai.Core.LiveMonitor>().imageType = PjskLiveMonitorUpdater.MainImage;
            bool sawMain = false, sawSub = false, valid = true;
            void Observe(Camera camera)
            {
                if (!camera.targetTexture || (camera.targetTexture.name != "Monitor.Main" && camera.targetTexture.name != "Monitor.Sub")) return;
                bool isSub = camera.targetTexture.name == "Monitor.Sub";
                sawMain |= !isSub;
                sawSub |= isSub;
                valid &= main.forceRenderingOff == isSub && sub.forceRenderingOff != isSub &&
                         !both.forceRenderingOff && !stage.forceRenderingOff && hidden.forceRenderingOff &&
                         panel.forceRenderingOff && preview.forceRenderingOff;
            }
            try
            {
                var camera = Child("View", root).AddComponent<Camera>();
                camera.enabled = false;
                camera.cullingMask = 1 << 29;
                updater.ConfigureFeeds(null, 0, camera, null); // no static screens
                original = new Material(Shader.Find("ProSek/Monitor")) { mainTexture = Texture2D.blackTexture };
                panel.sharedMaterial = preview.sharedMaterial = original;
                player.BindSpawnedEffect(fx);
                player.BindSpawnedEffect(fx);
                player.BindSpawnedEffect(stage.gameObject);
                var owned = panel.sharedMaterial;
                Camera.onPreCull += Observe;
                RenderTexture previous = null;
                foreach (float time in new[] { 2f, 0f, 2f })
                {
                    fx.SetActive(true);
                    player.SyncEffectRoutes();
                    updater.UpdateAll();
                    sawMain = sawSub = false;
                    updater.RenderFeeds(time);
                    var image = panel.sharedMaterial.mainTexture as RenderTexture;
                    ViewerFeatureChecks.Require(valid && sawMain && sawSub, "effect camera masks and feedback suppression");
                    ViewerFeatureChecks.Require(image && image.name == "Monitor.Sub" && (ReferenceEquals(previous, null) || previous == image) &&
                        preview.sharedMaterial.mainTexture.name == "Monitor.Main" && panel.sharedMaterial == owned &&
                        updater.MonitorCount == 2 && updater.MaterialStCount == 1, "late registration and target reuse");
                    ViewerFeatureChecks.Require(!main.forceRenderingOff && !both.forceRenderingOff && sub.forceRenderingOff &&
                        !panel.forceRenderingOff && hidden.forceRenderingOff, "restore scoped main view");
                    previous = image;
                    fx.SetActive(false);
                    player.SyncEffectRoutes();
                    updater.RenderFeeds(time);
                    ViewerFeatureChecks.Require(!sub.forceRenderingOff && panel.sharedMaterial == original, "inactive effect restoration");
                }
                Camera.onPreCull -= Observe;
                fx.SetActive(true);
                secondary.Layer = DisplayCameraLayerKinds.Both;
                player.SyncEffectRoutes();
                ViewerFeatureChecks.Require(!sub.forceRenderingOff, "sampled selector change");
                secondary.Layer = DisplayCameraLayerKinds.SubCameraOnly;
                player.SyncEffectRoutes();
                updater.DetachFeeds();
                ViewerFeatureChecks.Require(!sub.forceRenderingOff && panel.sharedMaterial == original && !previous, "stop restoration");
                updater.ConfigureFeeds(null, 0, camera, null);
                player.SyncEffectRoutes();
                updater.RenderFeeds(0f);
                previous = panel.sharedMaterial.mainTexture as RenderTexture;
                ViewerFeatureChecks.Require(previous && sub.forceRenderingOff, "resume after stop");
                player.ClearEffectRoutes();
                ViewerFeatureChecks.Require(!sub.forceRenderingOff && hidden.forceRenderingOff && panel.sharedMaterial == original &&
                    !previous && !owned && updater.MonitorCount == 0 && updater.MaterialStCount == 0 && updater.FeedCount == 0,
                    "effect teardown");
                updater.BindHierarchy(preview.gameObject);
                player.BindSpawnedEffect(panel.gameObject);
                player.SyncEffectRoutes();
                updater.RenderFeeds(0f);
                var live = preview.sharedMaterial.mainTexture as RenderTexture;
                var retired = panel.sharedMaterial.mainTexture as RenderTexture;
                ViewerFeatureChecks.Require(live && retired && live != retired, "stage and effect views");
                DestroyImmediate(panel.gameObject);
                player.SyncEffectRoutes();
                ViewerFeatureChecks.Require(!retired && live && updater.MonitorCount == 1 && updater.MaterialStCount == 0 &&
                    updater.FeedCount == 1 && preview.sharedMaterial.mainTexture == live, "lost socket preserves stage view");
            }
            finally
            {
                Camera.onPreCull -= Observe;
                updater.ClearBindings();
                DestroyImmediate(root);
                if (original) DestroyImmediate(original);
                RenderSettings.fog = fog;
            }
        }
#endif
    }

    // One entry per controlled renderer, scoped to its spawned instance. Camera selection
    // is independent of LiveMonitor.imageType. A stage marker has no serialized selection:
    // it belongs to a bound StageObjDrawCameraSelectTrack, never to this lookup.
    internal sealed class EffectRoute
    {
        private readonly Renderer _renderer;
        private readonly EffectDrawCameraSelectController[] _selectors;
        private bool _suppressed;
        private DisplayCameraLayerKinds _layer;

        private EffectRoute(Renderer renderer, EffectDrawCameraSelectController[] selectors)
        {
            _renderer = renderer;
            _selectors = selectors;
        }

        internal static void Bind(GameObject root, List<EffectRoute> routes)
        {
            if (!root.GetComponentInChildren<EffectDrawCameraSelectController>(true)) return;
            var selectors = new List<EffectDrawCameraSelectController>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                selectors.Clear();
                for (var t = renderer.transform; t; t = t.parent)
                {
                    if (t.TryGetComponent(out EffectDrawCameraSelectController selector)) selectors.Add(selector);
                    if (t == root.transform) break; // Never inherit from a socket's parent.
                }
                if (selectors.Count != 0) routes.Add(new EffectRoute(renderer, selectors.ToArray()));
            }
        }

        internal void Restore()
        {
            if (_suppressed && _renderer) _renderer.forceRenderingOff = false;
            _suppressed = false;
            _layer = DisplayCameraLayerKinds.Both;
        }

        internal void ApplyMain()
        {
            if (!_renderer || !_renderer.enabled || !_renderer.gameObject.activeInHierarchy)
            {
                Restore();
                return;
            }
            _layer = DisplayCameraLayerKinds.Both;
            foreach (var selector in _selectors)
            {
                if (!selector || !selector.isActiveAndEnabled) continue;
                _layer = selector.Layer;
                break; // Nearest enabled marker wins, including an explicit Both.
            }
            if (_layer == DisplayCameraLayerKinds.SubCameraOnly)
            {
                if (_renderer.forceRenderingOff) return;
                _renderer.forceRenderingOff = true;
                _suppressed = true;
            }
            else if (_suppressed)
            {
                _renderer.forceRenderingOff = false;
                _suppressed = false;
            }
        }

        internal void ApplySub(MonitorFeedRenderer capture)
        {
            if (!_renderer) return;
            if (_layer == DisplayCameraLayerKinds.MainCameraOnly) capture.SetHidden(_renderer, true);
            else if (_suppressed && ActorCues.VisibleInCamera(_renderer, true) && StageCues.VisibleInCamera(_renderer, true))
                capture.SetHidden(_renderer, false); // Only lift a hide that we own.
        }
    }
}
