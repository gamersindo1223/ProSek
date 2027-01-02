using System;
using System.Collections.Generic;
using ProSek.Core;
using UnityEngine;
using static ProSek.Viewer.PjskLiveMonitorUpdater;

namespace ProSek.Viewer
{
    /// <summary>One disabled capture camera, at most one shared output per image type.</summary>
    internal sealed partial class MonitorFeedRenderer
    {
        private const int CameraPropLayer = 31;
        private static readonly int ReflectionActive = Shader.PropertyToID("_SekaiPlanarReflectionActive");
        private static readonly int ReflectionPass = Shader.PropertyToID("_SekaiRenderingReflectionPass");
        private readonly PjskBundleLoader _loader;
        private readonly int _musicId;
        private readonly Camera _main;
        private readonly Transform _rigRoot;
        private readonly RenderTexture[] _targets = new RenderTexture[2];
        private readonly Plane[] _planes = new Plane[6];
        private readonly List<(Renderer renderer, bool previous)> _changed = new();
        private readonly List<Renderer> _props = new();
        private Camera _camera;
        private MonitorFeedRig _sub;
        private int _published, _warned, _reported;
        private int? _deferredSources;
        internal bool Rendering { get; private set; }
        internal bool ManyRequested => _sub?.ManyRequested == true;

        internal MonitorFeedRenderer(PjskBundleLoader loader, int musicId, Camera main, Transform rigRoot)
        {
            _loader = loader;
            _musicId = musicId;
            _main = main;
            _rigRoot = rigRoot;
        }

        internal bool Owns(Texture texture) => texture && (texture == _targets[MainImage] || texture == _targets[SubImage]);

        internal Texture Image(int mode) => (mode == MainImage || mode == SubImage) &&
            (_published & (1 << mode)) != 0 ? _targets[mode] : null;

        // Renderer.isVisible is one frame late, considers the editor and other cameras,
        // and is wrong for a paused camera changed just before an offscreen capture.
        internal bool InView(Renderer renderer, ref bool haveFrustum)
        {
            if (!_main || (_main.cullingMask & (1 << renderer.gameObject.layer)) == 0) return false;
            if (!haveFrustum)
            {
                GeometryUtility.CalculateFrustumPlanes(_main, _planes);
                haveFrustum = true;
            }
            var bounds = renderer.bounds;
            return bounds.size == Vector3.zero || GeometryUtility.TestPlanesAABB(_planes, bounds);
        }

        internal void Render(float time, int demand, int composite, List<Renderer> screens, PjskLiveMonitorUpdater owner)
        {
            if (Rendering) return;
            _published = 0;
            if (!_main || demand == 0) return;
            // Decorations can be attached, detached or reparented after the first frame.
            _main.GetComponentsInChildren(true, _props);
            // Keep allocations across cuts but never publish the preceding frame on a
            // seek into an inactive interval, a failed render or a missing source.
            Rendering = true;
            try
            {
                for (int mode = MainImage; mode <= SubImage; ++mode)
                {
                    int bit = 1 << mode;
                    if (_deferredSources == 0) break;
                    if ((demand & bit) == 0) continue;
                    try
                    {
                        if (!Prepare(mode, time, owner)) continue;
                        Capture(mode == SubImage, (composite & bit) != 0, screens, owner);
                        _published |= bit;
                        if ((_reported & bit) == 0)
                        {
                            _reported |= bit;
                            var rt = _targets[mode];
                            Debug.Log($"[ProSek] Monitor {_musicId:0000}: {rt.name} {rt.width}x{rt.height} rendered t={time:F3} " +
                                      $"pos={_camera.transform.position} fov={_camera.fieldOfView:F1} source={(mode == MainImage ? "live" : _sub.Source)}");
                        }
                    }
                    catch (Exception ex)
                    {
                        if ((_warned & bit) == 0)
                            Debug.LogWarning($"[ProSek] Monitor {_musicId:0000} feed {mode} failed: {ex}");
                        _warned |= bit;
                    }
                    finally
                    {
                        if (_camera) _camera.targetTexture = null;
                    }
                }
            }
            finally
            {
                _props.Clear();
                Rendering = false;
                if (_deferredSources is int sources)
                {
                    _deferredSources = null;
                    Trim(sources);
                }
            }
        }

        private bool Prepare(int mode, float time, PjskLiveMonitorUpdater owner)
        {
            bool sub = mode == SubImage;
            if (sub && _sub == null)
            {
                var rig = new MonitorFeedRig();
                try { rig.Bind(_loader, _musicId, _rigRoot, _main); }
                catch { rig.Release(); throw; }
                _sub = rig;
            }
            if (sub && !_sub.Available) return false;
            if (!_camera)
            {
                var go = new GameObject("ProSek Monitor Capture") { hideFlags = HideFlags.HideAndDontSave };
                _camera = go.AddComponent<Camera>();
                _camera.enabled = false;
            }

            // Copy the actual viewport every time, not a cached directed rig transform.
            // CopyFrom copies no image effects, listeners or reflection components.
            _camera.CopyFrom(_main);
            _camera.enabled = false;
            _camera.stereoTargetEye = StereoTargetEyeMask.None;
            _camera.allowHDR = false;
            _camera.allowMSAA = false;
            _camera.allowDynamicResolution = false;
            _camera.depthTextureMode = DepthTextureMode.None;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = _main.backgroundColor;
            _camera.cullingMask = _main.cullingMask & ~(1 << CameraPropLayer);
            _camera.rect = new Rect(0, 0, 1, 1);
            _camera.transform.SetPositionAndRotation(_main.transform.position, _main.transform.rotation);
            _camera.ResetWorldToCameraMatrix();
            _camera.ResetCullingMatrix();

            int width, height;
            if (sub)
            {
                width = _sub.Width;
                height = _sub.Height;
            }
            else
            {
                // Monitor meshes usually occupy a fraction of the screen. Keep the
                // live viewport's framing, even for portrait or offscreen captures.
                int w = Mathf.Max(1, _main.pixelWidth), h = Mathf.Max(1, _main.pixelHeight);
                float scale = Mathf.Min(1f, 1024f / Mathf.Max(w, h));
                width = Mathf.Max(1, Mathf.RoundToInt(w * scale));
                height = Mathf.Max(1, Mathf.RoundToInt(h * scale));
            }
            var target = EnsureTarget(mode, width, height);
            if (!target) return false;
            _camera.targetTexture = target;
            _camera.aspect = _main.aspect;
            _camera.projectionMatrix = _main.projectionMatrix;
            if (sub)
            {
                _sub.Sample(time, _camera, owner);
                _camera.cullingMask &= ~(1 << CameraPropLayer);
            }
            return true;
        }

        private RenderTexture EnsureTarget(int mode, int width, int height)
        {
            var rt = _targets[mode];
            if (rt && (rt.width != width || rt.height != height))
            {
                ReleaseTarget(mode);
                rt = null;
            }
            if (!rt)
            {
                rt = _targets[mode] = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
                {
                    name = mode == MainImage ? "Monitor.Main" : "Monitor.Sub",
                    hideFlags = HideFlags.HideAndDontSave,
                    useMipMap = false, autoGenerateMips = false, antiAliasing = 1,
                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
                };
            }
            if (!rt.IsCreated() && !rt.Create()) throw new InvalidOperationException("Cannot allocate " + rt.name);
            return rt;
        }

        internal void SetHidden(Renderer r, bool hidden)
        {
            if (!r || r.forceRenderingOff == hidden) return;
            _changed.Add((r, r.forceRenderingOff));
            r.forceRenderingOff = hidden;
        }

        private void Route(IEnumerable<Renderer> routed, bool sub)
        {
            foreach (var r in routed)
            {
                if (!r) continue;
                bool visible = ActorCues.VisibleInCamera(r, sub) && StageCues.VisibleInCamera(r, sub);
                if (!visible) SetHidden(r, true);
                // Only undo a hide owned by the main-view camera selection, never an
                // unrelated mesh-off, imported model, or animation visibility change.
                else if (sub && (!ActorCues.VisibleInCamera(r, false) || !StageCues.VisibleInCamera(r, false)))
                    SetHidden(r, false);
            }
        }

        private void Capture(bool sub, bool composite, List<Renderer> screens, PjskLiveMonitorUpdater owner)
        {
            var active = RenderTexture.active;
            float planar = Shader.GetGlobalFloat(ReflectionActive);
            float pass = Shader.GetGlobalFloat(ReflectionPass);
            try
            {
                Route(ActorCues.RoutedRenderers, sub);
                Route(StageCues.RoutedRenderers, sub);
                if (sub) owner.RouteSubEffects(this);
                foreach (var prop in _props) SetHidden(prop, true);
                // Hide both camera modes, even if routing just enabled a sub-only screen.
                // Animation sheets remain real scenery. Never sample the active RT.
                foreach (var screen in screens) SetHidden(screen, true);
                Shader.SetGlobalFloat(ReflectionActive, 0f);
                // The viewer's opaque stage/toon shaders normally put bloom in alpha.
                // Use their coverage-alpha path only for screens compositing a _BgTex.
                Shader.SetGlobalFloat(ReflectionPass, composite ? 1f : 0f);
                if (composite)
                {
                    // The monitor shader uses the feed's alpha as foreground coverage.
                    // An opaque viewport clear must not erase its authored background.
                    var clear = _camera.backgroundColor;
                    clear.a = 0f;
                    _camera.backgroundColor = clear;
                }
                if (!sub || !owner.PerformerGrid || !RenderGrid(owner)) _camera.Render();
            }
            finally
            {
                RenderTexture.active = active;
                Shader.SetGlobalFloat(ReflectionActive, planar);
                Shader.SetGlobalFloat(ReflectionPass, pass);
                RestoreVisibility(0);
            }
        }

        private void ReleaseTarget(int mode)
        {
            var rt = _targets[mode];
            _targets[mode] = null;
            if (!rt) return;
            if (RenderTexture.active == rt) RenderTexture.active = null;
            rt.Release();
            DestroyOwned(rt);
        }

        // A timeline can be replaced without replacing the stage. Keep targets still
        // referenced by stage monitors, not targets belonging only to discarded effects.
        internal void Trim(int sources)
        {
            // A camera callback can disable the owner or retire an effect. Wait until
            // Camera.Render has unwound and the target and visibility are restored.
            if (Rendering) { _deferredSources = (_deferredSources ?? sources) & sources; return; }
            if (sources == 0) { Release(); return; }
            _published &= sources;
            if ((sources & (1 << MainImage)) == 0) ReleaseTarget(MainImage);
            if ((sources & (1 << SubImage)) == 0)
            {
                ReleaseTarget(SubImage);
                _sub?.Release();
                _sub = null;
            }
        }

        internal void Release()
        {
            if (Rendering) { _deferredSources = 0; return; }
            _published = _reported = _warned = 0;
            if (_camera)
            {
                _camera.targetTexture = null;
                DestroyOwned(_camera.gameObject);
            }
            _camera = null;
            _props.Clear();
            _sub?.Release();
            _sub = null;
            ReleaseTarget(MainImage);
            ReleaseTarget(SubImage);
        }
    }
}
