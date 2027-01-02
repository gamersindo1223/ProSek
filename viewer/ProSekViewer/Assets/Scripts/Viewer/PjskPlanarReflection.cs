using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Timeline;

namespace ProSek.Viewer
{
    /// <summary>
    /// Real-time planar floor reflection camera for stages containing <c>Sekai/Live/Stage/LightMap-Reflection</c>
    /// surfaces, paired with <c>CharacterReflectionColorBlendTrack</c> timeline evaluation.
    /// Stays completely idle (zero render cost) on stages without reflective surfaces.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class PjskPlanarReflection : MonoBehaviour
    {
        private const float ClipPlaneOffset = 0.02f;

        private sealed class BlendClip
        {
            public double Start;
            public double End;
            public int Mode;
            public Color Color;
        }

        private Camera _mainCam;
        private Camera _reflCam;
        private GameObject _reflCamGo;
        private RenderTexture _reflRt;
        private bool _hasReflectiveStage;
        private float _planeY;
        private readonly List<Renderer> _reflectiveRenderers = new List<Renderer>();
        private readonly List<bool> _savedEnabled = new List<bool>();
        // Filled by the absolute-time actor sampler; never changes the main camera pass.
        internal readonly HashSet<Renderer> ExcludedActors = new HashSet<Renderer>();
        private readonly List<Renderer> _hiddenActors = new List<Renderer>();
        private readonly List<BlendClip> _blendClips = new List<BlendClip>();
        private bool _insideReflection;

        public bool HasReflectiveStage => _hasReflectiveStage;
        public float PlaneY => _planeY;

        private void Awake()
        {
            _mainCam = GetComponent<Camera>();
            ResetGlobals();
        }

        public static void ResetGlobals()
        {
            Shader.SetGlobalFloat("_SekaiPlanarReflectionActive", 0f);
            Shader.SetGlobalFloat("_SekaiRenderingReflectionPass", 0f);
            Shader.SetGlobalColor("_SekaiCharReflectionBlendColor", Color.white);
            Shader.SetGlobalFloat("_SekaiCharReflectionBlendMode", 0f);
        }

        public void Clear()
        {
            _reflectiveRenderers.Clear();
            _savedEnabled.Clear();
            ExcludedActors.Clear();
            _blendClips.Clear();
            _hasReflectiveStage = false;
            _planeY = 0f;
            ResetGlobals();
        }

        /// <summary>Scan the instantiated stage hierarchy for materials using <c>_HasReflection &gt; 0.5</c>.</summary>
        public void BindStage(GameObject stageRoot)
        {
            _reflectiveRenderers.Clear();
            _savedEnabled.Clear();
            ExcludedActors.Clear();
            _hasReflectiveStage = false;
            _planeY = 0f;

            if (stageRoot == null)
            {
                ResetGlobals();
                return;
            }

            float ySum = 0f;
            int yCount = 0;
            foreach (Renderer r in stageRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                bool isRefl = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m != null && m.HasProperty("_HasReflection") && m.GetFloat("_HasReflection") > 0.5f)
                    {
                        isRefl = true;
                        break;
                    }
                }
                if (isRefl)
                {
                    _reflectiveRenderers.Add(r);
                    Bounds b = r.bounds;
                    if (b.size.sqrMagnitude > 1e-4f)
                    {
                        ySum += b.center.y;
                        yCount++;
                    }
                }
            }

            if (_reflectiveRenderers.Count > 0)
            {
                _hasReflectiveStage = true;
                _planeY = yCount > 0 ? (ySum / yCount) : 0f;
                Debug.Log($"[ProSek] planar reflection enabled: {_reflectiveRenderers.Count} surface(s) at y={_planeY:F3}");
            }
            else
            {
                Shader.SetGlobalFloat("_SekaiPlanarReflectionActive", 0f);
            }
        }

        /// <summary>Load <c>CharacterReflectionColorBlendTrack</c> clips from an effect/light timeline.</summary>
        public void LoadBlendClipsFromTimeline(TimelineAsset timeline)
        {
            if (timeline == null) return;
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track == null || track.mutedInHierarchy) continue;
                if (track is Sekai.Core.Live.CharacterReflectionColorBlendTrack)
                {
                    foreach (TimelineClip tc in track.GetClips())
                    {
                        if (tc.asset is Sekai.Core.Live.CharacterReflectionColorBlendClip clip)
                        {
                            _blendClips.Add(new BlendClip
                            {
                                Start = tc.start,
                                End = tc.end,
                                Mode = clip.BlendMode,
                                Color = clip.BlendColor,
                            });
                        }
                    }
                }
            }
        }

        public void Sample(float time)
        {
            int activeMode = 0;
            Color activeColor = Color.white;
            for (int i = 0; i < _blendClips.Count; i++)
            {
                BlendClip c = _blendClips[i];
                if (time >= c.Start && time <= c.End)
                {
                    activeMode = c.Mode;
                    activeColor = c.Color;
                }
            }
            Shader.SetGlobalFloat("_SekaiCharReflectionBlendMode", activeMode);
            Shader.SetGlobalColor("_SekaiCharReflectionBlendColor", activeColor);
        }

        private void OnPreCull()
        {
            if (!_hasReflectiveStage || _insideReflection) return;
            if (_mainCam == null) _mainCam = GetComponent<Camera>();
            if (_mainCam == null || !_mainCam.enabled) return;

            // Only render planar reflection when camera is above the reflective plane
            if (_mainCam.transform.position.y < _planeY + 0.01f)
            {
                Shader.SetGlobalFloat("_SekaiPlanarReflectionActive", 0f);
                return;
            }

            _insideReflection = true;
            try
            {
                EnsureReflectionCameraAndRt();
                if (_reflCam == null || _reflRt == null) return;

                _reflCam.CopyFrom(_mainCam);
                _reflCam.enabled = false;
                _reflCam.clearFlags = CameraClearFlags.SolidColor;
                _reflCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                _reflCam.targetTexture = _reflRt;
                _reflCam.depthTextureMode = DepthTextureMode.None;
                _reflCam.allowHDR = false;
                _reflCam.allowMSAA = false;

                Vector3 pos = new Vector3(0f, _planeY, 0f);
                Vector3 normal = Vector3.up;
                float d = -Vector3.Dot(normal, pos) - ClipPlaneOffset;
                Vector4 reflectionPlane = new Vector4(normal.x, normal.y, normal.z, d);

                Matrix4x4 reflection = CalculateReflectionMatrix(reflectionPlane);
                Vector3 oldPos = _mainCam.transform.position;
                Vector3 newPos = reflection.MultiplyPoint(oldPos);
                _reflCam.worldToCameraMatrix = _mainCam.worldToCameraMatrix * reflection;

                Vector4 clipPlane = CameraSpacePlane(_reflCam, pos, normal, 1.0f);
                _reflCam.projectionMatrix = _mainCam.CalculateObliqueMatrix(clipPlane);
                _reflCam.transform.position = newPos;

                // Temporarily hide reflective floor meshes so they never occlude the mirrored scene
                _savedEnabled.Clear();
                for (int i = 0; i < _reflectiveRenderers.Count; i++)
                {
                    Renderer r = _reflectiveRenderers[i];
                    bool wasEnabled = r != null && r.enabled;
                    _savedEnabled.Add(wasEnabled);
                    if (wasEnabled) r.enabled = false;
                }

                Shader.SetGlobalFloat("_SekaiPlanarReflectionActive", 0f);
                Shader.SetGlobalFloat("_SekaiRenderingReflectionPass", 1f);
                bool prevInvert = GL.invertCulling;
                GL.invertCulling = true;
                try
                {
                    foreach (var renderer in ExcludedActors)
                    {
                        if (!renderer || renderer.forceRenderingOff) continue;
                        _hiddenActors.Add(renderer);
                        renderer.forceRenderingOff = true;
                    }
                    _reflCam.Render();
                }
                finally
                {
                    GL.invertCulling = prevInvert;
                    foreach (var renderer in _hiddenActors)
                        if (renderer) renderer.forceRenderingOff = false;
                    _hiddenActors.Clear();
                    Shader.SetGlobalFloat("_SekaiRenderingReflectionPass", 0f);
                    for (int i = 0; i < _reflectiveRenderers.Count; i++)
                    {
                        if (_reflectiveRenderers[i] != null && i < _savedEnabled.Count && _savedEnabled[i])
                        {
                            _reflectiveRenderers[i].enabled = true;
                        }
                    }
                }

                Shader.SetGlobalTexture("_SekaiPlanarReflectionTex", _reflRt);
                Shader.SetGlobalFloat("_SekaiPlanarReflectionActive", 1f);
            }
            catch (Exception e)
            {
                Shader.SetGlobalFloat("_SekaiPlanarReflectionActive", 0f);
                Shader.SetGlobalFloat("_SekaiRenderingReflectionPass", 0f);
                Debug.LogWarning($"[ProSek] planar reflection render failed: {e.Message}");
            }
            finally
            {
                _insideReflection = false;
            }
        }

        private void EnsureReflectionCameraAndRt()
        {
            int rw = Mathf.Clamp(_mainCam.pixelWidth / 2, 128, 1024);
            int rh = Mathf.Clamp(_mainCam.pixelHeight / 2, 72, 576);
            if (_reflRt == null || _reflRt.width != rw || _reflRt.height != rh)
            {
                if (_reflRt != null)
                {
                    _reflRt.Release();
                    Destroy(_reflRt);
                }
                _reflRt = new RenderTexture(rw, rh, 16, RenderTextureFormat.ARGB32)
                {
                    name = "ProSek_PlanarReflectionRT",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                };
                _reflRt.Create();
            }

            if (_reflCam == null)
            {
                _reflCamGo = new GameObject("ProSekPlanarReflectionCam") { hideFlags = HideFlags.HideAndDontSave };
                _reflCam = _reflCamGo.AddComponent<Camera>();
                _reflCam.enabled = false;
            }
        }

        private static Vector4 CameraSpacePlane(Camera cam, Vector3 pos, Vector3 normal, float sideSign)
        {
            Vector3 offsetPos = pos + normal * ClipPlaneOffset;
            Matrix4x4 m = cam.worldToCameraMatrix;
            Vector3 cpos = m.MultiplyPoint(offsetPos);
            Vector3 cnormal = m.MultiplyVector(normal).normalized * sideSign;
            return new Vector4(cnormal.x, cnormal.y, cnormal.z, -Vector3.Dot(cpos, cnormal));
        }

        private static Matrix4x4 CalculateReflectionMatrix(Vector4 plane)
        {
            Matrix4x4 m = Matrix4x4.identity;
            m.m00 = 1f - 2f * plane.x * plane.x;
            m.m01 = -2f * plane.x * plane.y;
            m.m02 = -2f * plane.x * plane.z;
            m.m03 = -2f * plane.w * plane.x;

            m.m10 = -2f * plane.y * plane.x;
            m.m11 = 1f - 2f * plane.y * plane.y;
            m.m12 = -2f * plane.y * plane.z;
            m.m13 = -2f * plane.w * plane.y;

            m.m20 = -2f * plane.z * plane.x;
            m.m21 = -2f * plane.z * plane.y;
            m.m22 = 1f - 2f * plane.z * plane.z;
            m.m23 = -2f * plane.w * plane.z;

            m.m30 = 0f;
            m.m31 = 0f;
            m.m32 = 0f;
            m.m33 = 1f;
            return m;
        }

        private void OnDisable()
        {
            Shader.SetGlobalFloat("_SekaiPlanarReflectionActive", 0f);
            Shader.SetGlobalFloat("_SekaiRenderingReflectionPass", 0f);
        }

        private void OnDestroy()
        {
            ResetGlobals();
            if (_reflRt != null)
            {
                _reflRt.Release();
                Destroy(_reflRt);
                _reflRt = null;
            }
            if (_reflCamGo != null)
            {
                Destroy(_reflCamGo);
                _reflCamGo = null;
                _reflCam = null;
            }
        }
    }
}
