using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Timeline;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Evaluates Project Sekai's camera post-effect tracks (<c>LutTrack</c>, <c>LightOverlayTrack</c>,
    /// <c>VignetteTrack</c>, <c>LegacyBloomTrack</c>, <c>SaturationTrack</c>, <c>SaturationBlurTrack</c>,
    /// <c>MeshFlareParaTrack</c>, <c>FadeOutTrack</c>):
    /// <list type="bullet">
    ///   <item>Renders <c>MeshFlarePara</c> orders 0..3 as real 3D camera/world quads (<c>ProSek/MeshFlarePara</c>)
    ///         with hardware <c>ZTest LEqual</c> / <c>ZTest Always</c> and <c>Blend [_FlareBlendSrc] [_FlareBlendDst]</c>
    ///         at <c>renderQueue = 3004 - order</c>, matching <c>MeshFlareParaController</c>.</item>
    ///   <item>Applies <c>Hidden/Sekai/V2/UberPost</c> in <see cref="OnRenderImage"/> (<c>ProSek/PostProcess</c>).</item>
    /// </list>
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class PjskPostProcess : MonoBehaviour
    {
        private const string MeshFlareShaderName = "ProSek/MeshFlarePara";
        private const float FlarePlaneDistance = 0.10f; // MeshFlareParaController.DISTANCE (0x5421E64)
        private const float FlarePosWeight = 0.01f;     // PARAMETER_POSITION_WEIGHT (0x5421DD8)
        private const float FlareScaleWeight = 0.10f;   // PARAMETER_SCALE_WEIGHT (0x5421DD8)
        private const int MaxFlareOrders = 4;
        private const int BloomOctaves = 7;

        private const int PassBloomExtract = 0;
        private const int PassBloomBlurH = 1;
        private const int PassBloomBlurV = 2;
        private const int PassBloomCombine = 3;
        private const int PassDofCocPack = 4;
        private const int PassDofBlurBg = 5;
        private const int PassDofBlurFg = 6;
        private const int PassDofApply = 7;
        private const int PassSatBlurPrep = 8;
        private const int PassComposite = 9;
        private const int PassPostPropFade = 10;

        private sealed class TimedClip<T> where T : class
        {
            public double Start;
            public double End;
            public double EaseIn;
            public double EaseOut;
            public int ParamType;
            public T Asset;

            public float NormalizedTime(double time)
            {
                double dur = End - Start;
                return dur > 1e-4 ? Mathf.Clamp01((float)((time - Start) / dur)) : 0f;
            }

            public float Weight(double time)
            {
                if (time < Start || time > End) return 0f;
                float w = 1f;
                if (EaseIn > 1e-4 && time - Start < EaseIn)
                {
                    w = Mathf.Min(w, Mathf.Clamp01((float)((time - Start) / EaseIn)));
                }
                if (EaseOut > 1e-4 && End - time < EaseOut)
                {
                    w = Mathf.Min(w, Mathf.Clamp01((float)((End - time) / EaseOut)));
                }
                return w;
            }
        }

        private Camera _camera;
        private Material _material;
        private Mesh _quadMesh;
        private GameObject _flareRoot;
        private readonly GameObject[] _flareQuads = new GameObject[MaxFlareOrders];
        private readonly Material[] _flareMaterials = new Material[MaxFlareOrders];
        private Texture2D _fallbackRadialRgb;
        private Texture2D _fallbackRadialAlpha;
        private readonly Texture2D[] _flareTextures = new Texture2D[MaxFlareOrders];
        private readonly Dictionary<Texture3D, Texture3D> _runtimeLuts = new Dictionary<Texture3D, Texture3D>();

        private readonly List<TimedClip<Sekai.Core.Live.LutClip>> _luts = new List<TimedClip<Sekai.Core.Live.LutClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.LightOverlayClip>> _overlays = new List<TimedClip<Sekai.Core.Live.LightOverlayClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.VignetteClip>> _vignettes = new List<TimedClip<Sekai.Core.Live.VignetteClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.LegacyBloomClip>> _blooms = new List<TimedClip<Sekai.Core.Live.LegacyBloomClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.SaturationClip>> _sats = new List<TimedClip<Sekai.Core.Live.SaturationClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.SaturationBlurClip>> _satBlurs = new List<TimedClip<Sekai.Core.Live.SaturationBlurClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.SekaiDofClip>> _dofs = new List<TimedClip<Sekai.Core.Live.SekaiDofClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.FadeOutClip>> _fades = new List<TimedClip<Sekai.Core.Live.FadeOutClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.MeshFlareParaClip>> _flares = new List<TimedClip<Sekai.Core.Live.MeshFlareParaClip>>();
        private readonly List<(double start, double end)> _camDecoPostFxWindows = new List<(double start, double end)>();

        // Sampled frame state
        private Texture3D _activeLut;
        private bool _lutIsWhole = true;
        private float _lutWeight;
        private Vector2 _lutPos = new Vector2(0f, 1f);
        private Vector2 _nonLutPos = new Vector2(0f, -1f);

        private bool _hasOverlay;
        private Color _brightColor = new Color(0.5f, 0.5f, 0.5f, 1f);
        private Color _darkColor = new Color(0.5f, 0.5f, 0.5f, 1f);
        private Vector2 _brightPos = new Vector2(0f, 1f);
        private Vector2 _darkPos = new Vector2(0f, -1f);

        private float _bloomThreshold = 0.88f;
        private float _bloomIntensity = 0.05f;
        private float _bloomScatter = 2.0f;
        private float _bloomScreenBlend = 1f;

        private float _satBlurSat = 1f;
        private float _satAlpha;
        private float _saturation = 1f;

        private float _dofAperture = 6.5f;
        private float _dofFocalLength;
        private bool _dofDisableForeBokeh = true;

        private Color _vignetteColor = Color.black;
        private Vector2 _vignetteCenter = new Vector2(0.5f, 0.5f);
        private float _vignetteIntensity;
        private float _vignetteSmoothness = 0.5f;
        private float _vignetteRoundness = 0.5f;

        private float _fadeOutAdd;
        private float _fadeOutLerp;
        private float _postPropFadeAdd;
        private float _postPropFadeLerp;
        private bool _enablePostFxOnCamDeco;

        /// <summary>True when a dedicated post-UberPost <c>PropCamera</c> handles <c>CameraDecoration</c> and post-prop <c>FadeOut</c>.</summary>
        public bool UseDedicatedPropCamera { get; set; }

        /// <summary>Animated camera focus distance (meters) from <c>mainCam/CamParam.localScale.x</c>.</summary>
        public float FocusDistance { get; set; } = 2.0f;

        /// <summary><c>MusicVideoData.postEffectInfo.SaturationBlurType</c> (<c>0 = V1</c> square-screen max, <c>1 = V2</c> lerp).</summary>
        public int SaturationBlurMode { get; set; }

        public bool IsCameraDecorationPostEffectEnabled => _enablePostFxOnCamDeco;
        public float PostPropFadeAdd => _postPropFadeAdd;
        public float PostPropFadeLerp => _postPropFadeLerp;
        public bool HasPostPropFade =>
            _enabledPostFx && (Mathf.Abs(_postPropFadeAdd) > 0.0005f || Mathf.Abs(_postPropFadeLerp) > 0.0005f);

        private bool _enabledPostFx = true;
        public bool EnabledPostFx
        {
            get => _enabledPostFx;
            set
            {
                _enabledPostFx = value;
                if (!_enabledPostFx)
                {
                    HideFlareQuads();
                }
            }
        }

        public string Summary =>
            $"lut={_luts.Count} overlay={_overlays.Count} vig={_vignettes.Count} bloom={_blooms.Count} sat={_sats.Count} satBlur={_satBlurs.Count} dof={_dofs.Count} flare={_flares.Count} fade={_fades.Count}";

        private void Awake()
        {
            _camera = GetComponent<Camera>();
            EnsureFallbackFlareTextures();
        }

        private void OnPreRender()
        {
            if (_camera != null)
            {
                Color bg = _camera.backgroundColor;
                if (bg.a != 0f)
                {
                    bg.a = 0f;
                    _camera.backgroundColor = bg;
                }
            }
        }

        private void OnDisable()
        {
            HideFlareQuads();
        }

        private void EnsureFallbackFlareTextures()
        {
            if (_fallbackRadialRgb != null && _fallbackRadialAlpha != null)
            {
                return;
            }
            const int size = 64;
            _fallbackRadialRgb = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "ProSek_CommonFlareRgb",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _fallbackRadialAlpha = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "ProSek_CommonFlareAlpha",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };

            var rgbPixels = new Color32[size * size];
            var alphaPixels = new Color32[size * size];
            float inv = 1f / (size - 1);
            for (int y = 0; y < size; y++)
            {
                float dy = (y * inv) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float dx = (x * inv) * 2f - 1f;
                    float r = Mathf.Clamp01(Mathf.Sqrt(dx * dx + dy * dy));
                    float vRgb = 0.718f * Mathf.Pow(1f - r, 1.75f);
                    float sAlpha = 1f - r;
                    float vAlpha = sAlpha * sAlpha * (3f - 2f * sAlpha);
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(vRgb * 255f), 0, 255);
                    byte ba = (byte)Mathf.Clamp(Mathf.RoundToInt(vAlpha * 255f), 0, 255);
                    rgbPixels[y * size + x] = new Color32(b, b, b, 255);
                    alphaPixels[y * size + x] = new Color32(255, 255, 255, ba);
                }
            }
            _fallbackRadialRgb.SetPixels32(rgbPixels);
            _fallbackRadialRgb.Apply(false, false);
            _fallbackRadialAlpha.SetPixels32(alphaPixels);
            _fallbackRadialAlpha.Apply(false, false);
        }

        private void EnsureFlareQuads()
        {
            EnsureFallbackFlareTextures();
            if (_quadMesh == null)
            {
                _quadMesh = new Mesh { name = "ProSek_FlareQuad", hideFlags = HideFlags.HideAndDontSave };
                _quadMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f),
                };
                _quadMesh.uv = new[]
                {
                    new Vector2(0f, 0f),
                    new Vector2(1f, 0f),
                    new Vector2(0f, 1f),
                    new Vector2(1f, 1f),
                };
                _quadMesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                _quadMesh.RecalculateBounds();
            }

            Shader flareShader = Shader.Find(MeshFlareShaderName);
            if (flareShader == null || !flareShader.isSupported)
            {
                return;
            }

            if (_flareRoot == null)
            {
                _flareRoot = new GameObject("MeshFlareParaRig") { hideFlags = HideFlags.HideAndDontSave };
            }

            for (int i = 0; i < MaxFlareOrders; i++)
            {
                if (_flareMaterials[i] == null)
                {
                    _flareMaterials[i] = new Material(flareShader)
                    {
                        name = $"MeshFlareParaMat_{i}",
                        renderQueue = 3000 + MaxFlareOrders - i, // 3004, 3003, 3002, 3001 (Setup 0x54203C0)
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                }
                Texture2D tex = _flareTextures[i] != null
                    ? _flareTextures[i]
                    : (i == 2 ? _fallbackRadialAlpha : _fallbackRadialRgb);
                _flareMaterials[i].mainTexture = tex;

                if (_flareQuads[i] == null)
                {
                    var go = new GameObject($"MeshFlareParaObject{i}") { hideFlags = HideFlags.HideAndDontSave };
                    go.transform.SetParent(_flareRoot.transform, false);
                    MeshFilter mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = _quadMesh;
                    MeshRenderer mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = _flareMaterials[i];
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    mr.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                    mr.allowOcclusionWhenDynamic = false;
                    go.SetActive(false);
                    _flareQuads[i] = go;
                }
            }
        }

        private void HideFlareQuads()
        {
            for (int i = 0; i < MaxFlareOrders; i++)
            {
                if (_flareQuads[i] != null && _flareQuads[i].activeSelf)
                {
                    _flareQuads[i].SetActive(false);
                }
            }
        }

        // Matches MeshFlareParaController.GetShaderBlendMode (VA 0x5420994, table @ 0x1F2AFC8)
        private static void GetFlareBlendFactors(int mode, out float src, out float dst)
        {
            switch (mode)
            {
                case 0: // Overwrite: One Zero
                    src = (float)BlendMode.One;
                    dst = (float)BlendMode.Zero;
                    break;
                case 1: // Add: One One
                    src = (float)BlendMode.One;
                    dst = (float)BlendMode.One;
                    break;
                case 2: // TransparentAdd: SrcAlpha One
                    src = (float)BlendMode.SrcAlpha;
                    dst = (float)BlendMode.One;
                    break;
                case 3: // AlphaBlend: SrcAlpha OneMinusSrcAlpha
                    src = (float)BlendMode.SrcAlpha;
                    dst = (float)BlendMode.OneMinusSrcAlpha;
                    break;
                case 4: // Multiply: DstColor Zero (+ MULTIPLY_BLEND keyword)
                    src = (float)BlendMode.DstColor;
                    dst = (float)BlendMode.Zero;
                    break;
                case 5: // MultiplyAdd: DstColor DstColor
                    src = (float)BlendMode.DstColor;
                    dst = (float)BlendMode.DstColor;
                    break;
                default:
                    src = (float)BlendMode.SrcAlpha;
                    dst = (float)BlendMode.One;
                    break;
            }
        }

        private void ReleaseRuntimeLuts()
        {
            foreach (Texture3D tex in _runtimeLuts.Values)
            {
                if (tex != null)
                {
                    Destroy(tex);
                }
            }
            _runtimeLuts.Clear();
        }

        private Texture3D EnsureNativeLut(Texture3D src)
        {
            if (src == null) return null;
            if (_runtimeLuts.TryGetValue(src, out Texture3D cached) && cached != null)
            {
                return cached;
            }
            try
            {
                if (src.isReadable)
                {
                    Color32[] pixels = src.GetPixels32();
                    int expected = src.width * src.height * src.depth;
                    if (pixels != null && pixels.Length == expected && expected > 0)
                    {
                        var native = new Texture3D(src.width, src.height, src.depth, TextureFormat.RGBA32, false)
                        {
                            name = src.name + "_d3d11",
                            wrapMode = TextureWrapMode.Clamp,
                            filterMode = FilterMode.Bilinear,
                            hideFlags = HideFlags.HideAndDontSave,
                        };
                        native.SetPixels32(pixels);
                        native.Apply(false, false);
                        _runtimeLuts[src] = native;
                        return native;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[ProSek] LUT Texture3D upload fallback for '{src.name}': {e.Message}");
            }
            return src;
        }

        public void Clear()
        {
            _luts.Clear();
            _overlays.Clear();
            _vignettes.Clear();
            _blooms.Clear();
            _sats.Clear();
            _satBlurs.Clear();
            _dofs.Clear();
            _fades.Clear();
            _flares.Clear();
            _camDecoPostFxWindows.Clear();
            ReleaseRuntimeLuts();
            EnsureFallbackFlareTextures();
            _flareTextures[0] = _fallbackRadialRgb;
            _flareTextures[1] = _fallbackRadialRgb;
            _flareTextures[2] = _fallbackRadialAlpha;
            _flareTextures[3] = _fallbackRadialRgb;
            HideFlareQuads();
            ResetSampledState();
        }

        private void ResetSampledState()
        {
            _activeLut = null;
            _lutWeight = 0f;
            _lutIsWhole = true;
            _hasOverlay = false;
            _brightColor = new Color(0.5f, 0.5f, 0.5f, 1f);
            _darkColor = new Color(0.5f, 0.5f, 0.5f, 1f);
            _brightPos = new Vector2(0f, 1f);
            _darkPos = new Vector2(0f, -1f);
            _bloomThreshold = 0.88f;
            _bloomIntensity = 0.05f;
            _bloomScatter = 2.0f;
            _bloomScreenBlend = 1f;
            _satBlurSat = 1f;
            _satAlpha = 0f;
            _saturation = 1f;
            _dofAperture = 6.5f;
            _dofFocalLength = 0f;
            _dofDisableForeBokeh = true;
            _vignetteColor = Color.black;
            _vignetteCenter = new Vector2(0.5f, 0.5f);
            _vignetteIntensity = 0f;
            _vignetteSmoothness = 0.5f;
            _vignetteRoundness = 0.5f;
            _fadeOutAdd = 0f;
            _fadeOutLerp = 0f;
            _postPropFadeAdd = 0f;
            _postPropFadeLerp = 0f;
            _enablePostFxOnCamDeco = false;
        }

        public void LoadFromTimeline(TimelineAsset timeline, Texture2D[] flareTextures = null)
        {
            Clear();
            if (flareTextures != null)
            {
                for (int i = 0; i < MaxFlareOrders && i < flareTextures.Length; i++)
                {
                    if (flareTextures[i] != null)
                    {
                        _flareTextures[i] = flareTextures[i];
                    }
                }
            }
            EnsureFlareQuads();

            if (timeline == null)
            {
                return;
            }
            if (_camera == null)
            {
                _camera = GetComponent<Camera>();
            }

            int fallbackFlareSlot = 0;
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track == null || track.mutedInHierarchy) continue;

                if (track is Sekai.Core.Live.LutTrack)
                {
                    AddClips(track, 0, _luts);
                }
                else if (track is Sekai.Core.Live.LightOverlayTrack lot)
                {
                    AddClips(track, lot.m_ParamType, _overlays);
                }
                else if (track is Sekai.Core.Live.VignetteTrack vt)
                {
                    AddClips(track, vt.m_ParamType, _vignettes);
                }
                else if (track is Sekai.Core.Live.LegacyBloomTrack bt)
                {
                    AddClips(track, bt.m_ParamType, _blooms);
                }
                else if (track is Sekai.Core.Live.SaturationTrack st)
                {
                    AddClips(track, st.m_ParamType, _sats);
                }
                else if (track is Sekai.Core.Live.SaturationBlurTrack sbt)
                {
                    AddClips(track, sbt.m_ParamType, _satBlurs);
                }
                else if (track is Sekai.Core.Live.SekaiDofTrack sdt)
                {
                    AddClips(track, sdt.m_ParamType, _dofs);
                }
                else if (track is Sekai.Core.Live.FadeOutTrack fot)
                {
                    AddClips(track, fot.m_ParamType, _fades);
                }
                else if (track is Sekai.Core.Live.MeshFlareParaTrack mft)
                {
                    int order = mft._meshFlareParaOrder >= 0 ? mft._meshFlareParaOrder : fallbackFlareSlot;
                    fallbackFlareSlot++;
                    AddClips(track, Mathf.Clamp(order, 0, MaxFlareOrders - 1), _flares);
                }
                else if (track.GetType().Name.IndexOf("EnablePostEffectToCameraDecoration", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         (track.name != null && track.name.IndexOf("EnablePostEffectToCameraDecoration", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    foreach (TimelineClip tc in track.GetClips())
                    {
                        _camDecoPostFxWindows.Add((tc.start, tc.end));
                    }
                }
            }

            _luts.Sort((a, b) => a.Start.CompareTo(b.Start));
            int validLuts = 0;
            for (int i = 0; i < _luts.Count; i++)
            {
                Texture3D srcLut = _luts[i].Asset?.template?.texture3D;
                if (srcLut != null)
                {
                    EnsureNativeLut(srcLut);
                    validLuts++;
                }
            }
            Debug.Log($"[ProSek] camera post-FX loaded: {Summary} (lutTex={validLuts}, nativeLuts={_runtimeLuts.Count})");
        }

        private static void AddClips<T>(TrackAsset track, int paramType, List<TimedClip<T>> dest) where T : class
        {
            foreach (TimelineClip tc in track.GetClips())
            {
                if (tc.asset is T typed)
                {
                    dest.Add(new TimedClip<T>
                    {
                        Start = tc.start,
                        End = tc.end,
                        EaseIn = tc.easeInDuration,
                        EaseOut = tc.easeOutDuration,
                        ParamType = paramType,
                        Asset = typed,
                    });
                }
            }
        }

        public void Sample(float time)
        {
            ResetSampledState();
            if (_camera == null)
            {
                _camera = GetComponent<Camera>();
            }

            // 1. 3D LUT (sorted by Start so later-starting overlapping clips take precedence)
            for (int i = 0; i < _luts.Count; i++)
            {
                TimedClip<Sekai.Core.Live.LutClip> c = _luts[i];
                float w = c.Weight(time);
                if (w > 0.001f && c.Asset?.template?.texture3D != null && w >= _lutWeight)
                {
                    _activeLut = EnsureNativeLut(c.Asset.template.texture3D);
                    _lutIsWhole = c.Asset.template.isWholeLut;
                    _lutPos = c.Asset.template.lutPosition;
                    _nonLutPos = c.Asset.template.nonLutPosition;
                    _lutWeight = w;
                }
            }

            // 2. LightOverlay (4 param channels: 0=BrightColor, 1=DarkColor, 2=BrightPos, 3=DarkPos)
            for (int i = 0; i < _overlays.Count; i++)
            {
                TimedClip<Sekai.Core.Live.LightOverlayClip> c = _overlays[i];
                if (time < c.Start || time > c.End) continue;
                float nt = c.NormalizedTime(time);
                _hasOverlay = true;
                switch (c.ParamType)
                {
                    case 0:
                        if (c.Asset.brightColor != null) _brightColor = c.Asset.brightColor.Evaluate(nt);
                        break;
                    case 1:
                        if (c.Asset.darkColor != null) _darkColor = c.Asset.darkColor.Evaluate(nt);
                        break;
                    case 2:
                        if (c.Asset.brightPosition != null) _brightPos = c.Asset.brightPosition.Evaluate(nt);
                        break;
                    case 3:
                        if (c.Asset.darkPosition != null) _darkPos = c.Asset.darkPosition.Evaluate(nt);
                        break;
                }
            }

            // 3. Bloom (0=NewBloomBlend, 1=Intensity, 2=Scatter)
            bool hasAuthoredBloom = false;
            float authoredIntensity = 0.05f;
            float authoredScatter = 2.0f;
            for (int i = 0; i < _blooms.Count; i++)
            {
                TimedClip<Sekai.Core.Live.LegacyBloomClip> c = _blooms[i];
                if (time < c.Start || time > c.End) continue;
                float nt = c.NormalizedTime(time);
                hasAuthoredBloom = true;
                if (c.ParamType == 0 && c.Asset.newBloomBlend != null)
                {
                    _bloomScreenBlend = c.Asset.newBloomBlend.param ? 1f : 0f;
                }
                else if (c.ParamType == 1 && c.Asset.intensity != null)
                {
                    authoredIntensity = c.Asset.intensity.Evaluate(nt);
                }
                else if (c.ParamType == 2 && c.Asset.scatter != null)
                {
                    authoredScatter = c.Asset.scatter.Evaluate(nt);
                }
            }
            if (hasAuthoredBloom)
            {
                _bloomIntensity = Mathf.Clamp(authoredIntensity, 0f, 1.5f);
                _bloomScatter = Mathf.Clamp(authoredScatter, 0.5f, 3.5f);
            }

            // 4. Saturation, SaturationBlur (0=Sat, 1=SatAlpha), & SekaiDof (0=Aperture, 1=FocalLength, 2=DisableForeBokeh)
            for (int i = 0; i < _sats.Count; i++)
            {
                TimedClip<Sekai.Core.Live.SaturationClip> c = _sats[i];
                if (time < c.Start || time > c.End) continue;
                if (c.Asset.saturation != null)
                {
                    _saturation = Mathf.Clamp(c.Asset.saturation.Evaluate(c.NormalizedTime(time)), 0f, 2.2f);
                }
            }
            for (int i = 0; i < _satBlurs.Count; i++)
            {
                TimedClip<Sekai.Core.Live.SaturationBlurClip> c = _satBlurs[i];
                if (time < c.Start || time > c.End) continue;
                float nt = c.NormalizedTime(time);
                if (c.ParamType == 0 && c.Asset.sat != null)
                {
                    _satBlurSat = Mathf.Clamp(c.Asset.sat.Evaluate(nt), 0f, 2.2f);
                }
                else if (c.ParamType == 1 && c.Asset.satAlpha != null)
                {
                    _satAlpha = Mathf.Clamp01(c.Asset.satAlpha.Evaluate(nt));
                }
            }
            for (int i = 0; i < _dofs.Count; i++)
            {
                TimedClip<Sekai.Core.Live.SekaiDofClip> c = _dofs[i];
                if (time < c.Start || time > c.End) continue;
                float nt = c.NormalizedTime(time);
                if (c.ParamType == 0 && c.Asset.aperture != null)
                {
                    _dofAperture = Mathf.Clamp(c.Asset.aperture.Evaluate(nt), 0.1f, 32f);
                }
                else if (c.ParamType == 1 && c.Asset.focalLength != null)
                {
                    _dofFocalLength = Mathf.Clamp(c.Asset.focalLength.Evaluate(nt), 0f, 300f);
                }
                else if (c.ParamType == 2 && c.Asset.disableForeBokeh != null)
                {
                    _dofDisableForeBokeh = c.Asset.disableForeBokeh.param;
                }
            }

            // 5. Vignette (VignetteParamType.Default = 0 carries all 6 fields on each active clip)
            for (int i = 0; i < _vignettes.Count; i++)
            {
                TimedClip<Sekai.Core.Live.VignetteClip> c = _vignettes[i];
                float w = c.Weight(time);
                if (w <= 0.001f) continue;
                float nt = c.NormalizedTime(time);
                if (c.Asset.color != null) _vignetteColor = c.Asset.color.Evaluate(nt);
                float cx = c.Asset.centerX != null ? c.Asset.centerX.Evaluate(nt) : 0.5f;
                float cy = c.Asset.centerY != null ? c.Asset.centerY.Evaluate(nt) : 0.5f;
                _vignetteCenter = new Vector2(cx, cy);
                float inten = c.Asset.intensity != null ? c.Asset.intensity.Evaluate(nt) : 0f;
                _vignetteIntensity = Mathf.Max(_vignetteIntensity, inten * w);
                if (c.Asset.smoothness != null) _vignetteSmoothness = Mathf.Max(0.05f, c.Asset.smoothness.Evaluate(nt));
                if (c.Asset.roundness != null) _vignetteRoundness = Mathf.Clamp01(c.Asset.roundness.Evaluate(nt));
            }

            // 6. MeshFlarePara (real 3D quads matching MeshFlareParaController.UpdatePositionAndScale VA 0x54215F4)
            UpdateFlareQuads(time);

            // 7. EnablePostEffectToCameraDecoration windows (defaults to false -> CameraProp pass runs AFTER UberPost)
            for (int i = 0; i < _camDecoPostFxWindows.Count; i++)
            {
                if (time >= _camDecoPostFxWindows[i].start && time <= _camDecoPostFxWindows[i].end)
                {
                    _enablePostFxOnCamDeco = true;
                    break;
                }
            }

            // 8. FadeOut:
            //    ParamType 2, 3 = FadeOutBeforeProp / FadeOutBeforePropLerp (inside UberPost BEFORE CameraDecoration!)
            //    ParamType 0, 1 = FadeOut / FadeOutLerp (final screen fade AFTER CameraDecoration!)
            for (int i = 0; i < _fades.Count; i++)
            {
                TimedClip<Sekai.Core.Live.FadeOutClip> c = _fades[i];
                if (time < c.Start || time > c.End) continue;
                float nt = c.NormalizedTime(time);
                if (c.ParamType == 0 && c.Asset.fadeOut != null)
                {
                    _postPropFadeAdd = Mathf.Clamp((c.Asset.fadeOut.Evaluate(nt) - 0.5f) * 2f, -1f, 1f);
                }
                else if (c.ParamType == 1 && c.Asset.fadeOutLerp != null)
                {
                    _postPropFadeLerp = Mathf.Clamp((c.Asset.fadeOutLerp.Evaluate(nt) - 0.5f) * 2f, -1f, 1f);
                }
                else if (c.ParamType == 2 && c.Asset.fadeOutBeforeProp != null)
                {
                    _fadeOutAdd = Mathf.Clamp((c.Asset.fadeOutBeforeProp.Evaluate(nt) - 0.5f) * 2f, -1f, 1f);
                }
                else if (c.ParamType == 3 && c.Asset.fadeOutBeforePropLerp != null)
                {
                    _fadeOutLerp = Mathf.Clamp((c.Asset.fadeOutBeforePropLerp.Evaluate(nt) - 0.5f) * 2f, -1f, 1f);
                }
            }
        }

        private void UpdateFlareQuads(float time)
        {
            HideFlareQuads();
            if (!_enabledPostFx || _camera == null || !_camera.enabled || _flares.Count == 0)
            {
                return;
            }
            EnsureFlareQuads();
            if (_flareQuads[0] == null)
            {
                return;
            }

            float tanHalfFov = Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            // Exact MeshFlareParaController.UpdatePositionAndScale (VA 0x54215F4) + ScreenToWorldPoint (VA 0x54219B0):
            // 1. SetupMeshTransform (VA 0x54207C4) initializes each quad to 0.2f * DISTANCE * tanHalfFov, while
            //    UpdatePositionAndScale (VA 0x54216E8..0x54216F0 + 0x5421930..0x5421940) sets localScale =
            //    (2 * DISTANCE * tanHalfFov) * scaleXY * 0.01f.
            // 2. ScreenToWorldPoint (VA 0x54219C8..0x5421AA8) computes s0 = nearClipPlane + DISTANCE (0.10 + 0.10 = 0.20m)
            //    and passes s0 as zNear to BOTH Matrix4x4.Perspective (0x5421A58) AND ViewportMatrix (0x5421AA0),
            //    mapping window z = nearClipPlane + DISTANCE to z_ndc = -1.0 -> exact eye-space depth z_eye = nearClipPlane + DISTANCE!
            float refFrustumHeight = 2f * FlarePlaneDistance * tanHalfFov;
            float screenPlaneDist = _camera.nearClipPlane + FlarePlaneDistance;
            Quaternion camRot = _camera.transform.rotation;

            for (int i = 0; i < _flares.Count; i++)
            {
                TimedClip<Sekai.Core.Live.MeshFlareParaClip> c = _flares[i];
                float w = c.Weight(time);
                if (w <= 0.001f) continue;

                int slot = Mathf.Clamp(c.ParamType, 0, MaxFlareOrders - 1);
                GameObject quad = _flareQuads[slot];
                Material mat = _flareMaterials[slot];
                if (quad == null || mat == null) continue;

                float nt = c.NormalizedTime(time);
                Color col = c.Asset.meshFlareParaColor != null ? c.Asset.meshFlareParaColor.Evaluate(nt) : Color.clear;
                // CorrectColorValue (VA 0x5420C20: ZERO_VALUE_THRESHOLD = 0.001f)
                col.r = col.r < 0.001f ? 0f : col.r;
                col.g = col.g < 0.001f ? 0f : col.g;
                col.b = col.b < 0.001f ? 0f : col.b;
                col.a = col.a < 0.001f ? 0f : col.a;

                Vector3 pos = c.Asset.meshFlareParaPosition != null ? c.Asset.meshFlareParaPosition.Evaluate(nt) : Vector3.zero;
                Vector2 rad = c.Asset.meshFlareParaRadius != null ? c.Asset.meshFlareParaRadius.Evaluate(nt) : Vector2.zero;
                if (Mathf.Abs(rad.x) < 0.001f || Mathf.Abs(rad.y) < 0.001f) continue;

                float thetaDeg = c.Asset.meshFlareParaTheta != null ? c.Asset.meshFlareParaTheta.Evaluate(nt) : 0f;
                Vector2 tiling = c.Asset.meshFlareParaTiling != null ? c.Asset.meshFlareParaTiling.Evaluate(nt) : Vector2.one;
                if (Mathf.Abs(tiling.x) < 0.001f) tiling.x = 1f;
                if (Mathf.Abs(tiling.y) < 0.001f) tiling.y = 1f;

                int mode = c.Asset.meshFlareParaBlendMode != null ? Mathf.Clamp(c.Asset.meshFlareParaBlendMode.param, 0, 5) : 2;
                bool zTest = c.Asset.meshFlareParaZTest != null && c.Asset.meshFlareParaZTest.param;

                Vector3 worldPos = zTest
                    ? pos
                    : _camera.ViewportToWorldPoint(new Vector3(pos.x * FlarePosWeight, pos.y * FlarePosWeight, screenPlaneDist));

                quad.transform.position = worldPos;
                quad.transform.rotation = camRot * Quaternion.Euler(0f, 0f, thetaDeg);
                quad.transform.localScale = new Vector3(
                    refFrustumHeight * rad.x * FlareScaleWeight,
                    refFrustumHeight * rad.y * FlareScaleWeight,
                    1f);

                GetFlareBlendFactors(mode, out float blendSrc, out float blendDst);
                if (mode == 1)
                {
                    col.r *= w;
                    col.g *= w;
                    col.b *= w;
                }

                Texture2D tex = _flareTextures[slot] != null
                    ? _flareTextures[slot]
                    : (slot == 2 ? _fallbackRadialAlpha : _fallbackRadialRgb);
                mat.mainTexture = tex;
                mat.mainTextureScale = tiling;
                mat.SetColor("_FlareColor", col);
                mat.SetFloat("_FlareAlphaScale", w);
                mat.SetFloat("_FlareMultiply", mode == 4 ? 1f : 0f);
                mat.SetFloat("_FlareBlendSrc", blendSrc);
                mat.SetFloat("_FlareBlendDst", blendDst);
                mat.SetFloat("_FlareZTest", zTest ? (float)CompareFunction.LessEqual : (float)CompareFunction.Always);

                if (!quad.activeSelf)
                {
                    quad.SetActive(true);
                }
            }
        }

        private Material EnsureMaterial()
        {
            if (_material != null) return _material;
            Shader sh = Shader.Find(PjskGeneratedConfig.PostProcessSubstituteShader);
            if (sh == null || !sh.isSupported) return null;
            _material = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            return _material;
        }

        private float ComputeDofCocScale()
        {
            // Exact PostEffectV2.ApplySekaiDoF (VA 0x542DED0..0x542E078):
            //   f = focalLength / 1000.0f
            //   _CoCParams.x = focusDistance
            //   _CoCParams.y = (f * (focalLength / aperture)) / (focusDistance - f)
            if (_dofFocalLength <= 0.01f || _dofAperture <= 0.001f)
            {
                return 0f;
            }
            float f = _dofFocalLength * 0.001f; // mm -> meters
            float focusDist = Mathf.Max(f + 0.05f, FocusDistance);
            return (f * (_dofFocalLength / _dofAperture)) / (focusDist - f);
        }

        private void OnRenderImage(RenderTexture src, RenderTexture dest)
        {
            Material mat = _enabledPostFx ? EnsureMaterial() : null;
            if (mat == null)
            {
                Graphics.Blit(src, dest);
                return;
            }

            // Must be ARGBHalf (16-bit RGBA), NOT DefaultHDR (R11G11B10Float on D3D11, which has 0 alpha bits and destroys CoC/bloom alpha!).
            RenderTextureFormat hdrFmt = RenderTextureFormat.ARGBHalf;

            // 1. Multi-octave SV_Target2 Emissive Bloom (`BloomExtension.DrawBloomSheet` VA 0xAB68708 + `DrawBlur` VA 0xAB6890C + `DrawBloomTexture` VA 0xAB689D4):
            //    7 unblurred mip octaves (1/2 .. 1/128) matching hardware textureLod(k), each blurred ONCE by 6-tap BloomLegacy Gaussian
            //    with a 7-texel black border (_BloomBorderZero = 1) and combined with (_BloomIntensity * 200.0f) / sumPow into R8G8B8A8_UNorm.
            var rawMips = new RenderTexture[BloomOctaves];
            int mw = Mathf.Max(16, src.width / 2);
            int mh = Mathf.Max(9, src.height / 2);
            for (int k = 0; k < BloomOctaves; k++)
            {
                int w = Mathf.Max(2, mw >> k);
                int h = Mathf.Max(2, mh >> k);
                RenderTexture rtRaw = RenderTexture.GetTemporary(w, h, 0, hdrFmt);
                rtRaw.filterMode = FilterMode.Bilinear;
                if (k == 0)
                {
                    Graphics.Blit(src, rtRaw, mat, PassBloomExtract);
                }
                else
                {
                    Graphics.Blit(rawMips[k - 1], rtRaw);
                }
                rawMips[k] = rtRaw;
            }

            mat.SetFloat("_BloomBorderZero", 1f);
            var mips = new RenderTexture[BloomOctaves];
            for (int k = 0; k < BloomOctaves; k++)
            {
                int w = rawMips[k].width;
                int h = rawMips[k].height;
                RenderTexture rtTmp = RenderTexture.GetTemporary(w, h, 0, hdrFmt);
                RenderTexture rtBlur = RenderTexture.GetTemporary(w, h, 0, hdrFmt);
                rtTmp.filterMode = FilterMode.Bilinear;
                rtBlur.filterMode = FilterMode.Bilinear;
                Graphics.Blit(rawMips[k], rtTmp, mat, PassBloomBlurH);
                Graphics.Blit(rtTmp, rtBlur, mat, PassBloomBlurV);
                RenderTexture.ReleaseTemporary(rtTmp);
                RenderTexture.ReleaseTemporary(rawMips[k]);
                mips[k] = rtBlur;
            }
            mat.SetFloat("_BloomBorderZero", 0f);

            float sumPow = 0f;
            var rawPow = new float[BloomOctaves];
            for (int k = 0; k < BloomOctaves; k++)
            {
                rawPow[k] = Mathf.Pow(Mathf.Max(0.1f, _bloomScatter), k);
                sumPow += rawPow[k];
            }
            // Exact BloomExtension._BloomScatterWeight (100.0f / sumPow, VA 0xAB68A84..0xAB68B60) * _BloomIntensity * 2.0f (BloomLegacy PROG 4 line 425)
            float totalBloomGain = (_bloomIntensity * 200.0f) / Mathf.Max(1e-4f, sumPow);
            mat.SetTexture("_BloomMip0", mips[0]);
            mat.SetTexture("_BloomMip1", mips[1]);
            mat.SetTexture("_BloomMip2", mips[2]);
            mat.SetTexture("_BloomMip3", mips[3]);
            mat.SetTexture("_BloomMip4", mips[4]);
            mat.SetTexture("_BloomMip5", mips[5]);
            mat.SetTexture("_BloomMip6", mips[6]);
            mat.SetVector("_BloomWeights0", new Vector4(
                rawPow[0] * totalBloomGain,
                rawPow[1] * totalBloomGain,
                rawPow[2] * totalBloomGain,
                rawPow[3] * totalBloomGain));
            mat.SetVector("_BloomWeights1", new Vector4(
                rawPow[4] * totalBloomGain,
                rawPow[5] * totalBloomGain,
                rawPow[6] * totalBloomGain,
                0f));

            // AllocBloomHandle (VA 0xAB7ABAC: GraphicsFormat.R8G8B8A8_UNorm = 8) clamps _BloomTex to [0..1]
            RenderTexture rtBloom = RenderTexture.GetTemporary(mw, mh, 0, RenderTextureFormat.ARGB32);
            rtBloom.filterMode = FilterMode.Bilinear;
            Graphics.Blit(mips[0], rtBloom, mat, PassBloomCombine);
            for (int k = 0; k < BloomOctaves; k++)
            {
                RenderTexture.ReleaseTemporary(mips[k]);
            }
            mat.SetTexture("_BloomTex", rtBloom);
            mat.SetVector("_BloomParams", new Vector4(_bloomThreshold, _bloomIntensity, _bloomScatter, _bloomScreenBlend));

            // 2. SekaiDepthOfField (`Hidden/Sekai/V2/SekaiDepthOfField` before SaturationBlur & UberPost)
            RenderTexture sceneSource = src;
            RenderTexture rtDofOut = null;
            float cocScale = ComputeDofCocScale();
            if (cocScale > 0.02f)
            {
                RenderTexture rtCoc = RenderTexture.GetTemporary(src.width, src.height, 0, hdrFmt);
                rtCoc.filterMode = FilterMode.Bilinear;
                mat.SetVector("_DofParams", new Vector4(
                    Mathf.Max(0.1f, FocusDistance),
                    cocScale,
                    _dofDisableForeBokeh ? 1f : 0f,
                    0f));
                Graphics.Blit(src, rtCoc, mat, PassDofCocPack);

                int dw = Mathf.Max(32, src.width / 2);
                int dh = Mathf.Max(18, src.height / 2);
                RenderTexture rtBgA = RenderTexture.GetTemporary(dw, dh, 0, hdrFmt);
                RenderTexture rtBgB = RenderTexture.GetTemporary(dw, dh, 0, hdrFmt);
                rtBgA.filterMode = FilterMode.Bilinear;
                rtBgB.filterMode = FilterMode.Bilinear;

                mat.SetVector("_DofBlurOffset", new Vector4(1.75f / dw, 0f, 0f, 0f));
                Graphics.Blit(rtCoc, rtBgA, mat, PassDofBlurBg);
                mat.SetVector("_DofBlurOffset", new Vector4(0f, 1.75f / dh, 0f, 0f));
                Graphics.Blit(rtBgA, rtBgB, mat, PassDofBlurBg);
                mat.SetTexture("_DofBgTex", rtBgB);

                RenderTexture rtFgB = null;
                if (!_dofDisableForeBokeh)
                {
                    RenderTexture rtFgA = RenderTexture.GetTemporary(dw, dh, 0, hdrFmt);
                    rtFgB = RenderTexture.GetTemporary(dw, dh, 0, hdrFmt);
                    rtFgA.filterMode = FilterMode.Bilinear;
                    rtFgB.filterMode = FilterMode.Bilinear;
                    mat.SetVector("_DofBlurOffset", new Vector4(1.75f / dw, 0f, 0f, 0f));
                    Graphics.Blit(rtCoc, rtFgA, mat, PassDofBlurFg);
                    mat.SetVector("_DofBlurOffset", new Vector4(0f, 1.75f / dh, 0f, 0f));
                    Graphics.Blit(rtFgA, rtFgB, mat, PassDofBlurFg);
                    RenderTexture.ReleaseTemporary(rtFgA);
                    mat.SetTexture("_DofFgTex", rtFgB);
                }

                rtDofOut = RenderTexture.GetTemporary(src.width, src.height, 0, hdrFmt);
                rtDofOut.filterMode = FilterMode.Bilinear;
                Graphics.Blit(rtCoc, rtDofOut, mat, PassDofApply);

                RenderTexture.ReleaseTemporary(rtCoc);
                RenderTexture.ReleaseTemporary(rtBgA);
                RenderTexture.ReleaseTemporary(rtBgB);
                if (rtFgB != null) RenderTexture.ReleaseTemporary(rtFgB);
                sceneSource = rtDofOut;
            }

            // 3. SaturationBlur (`m_BlurHandle -> m_SatTexHandle` at 1/4 res from actual scene color buffer!)
            RenderTexture rtSat = null;
            if (_satAlpha > 0.001f)
            {
                int sw = Mathf.Max(32, src.width / 4);
                int sh = Mathf.Max(18, src.height / 4);
                RenderTexture rtBlurA = RenderTexture.GetTemporary(sw, sh, 0, hdrFmt);
                RenderTexture rtBlurB = RenderTexture.GetTemporary(sw, sh, 0, hdrFmt);
                rtSat = RenderTexture.GetTemporary(sw, sh, 0, hdrFmt);
                rtBlurA.filterMode = FilterMode.Bilinear;
                rtBlurB.filterMode = FilterMode.Bilinear;
                rtSat.filterMode = FilterMode.Bilinear;

                Graphics.Blit(sceneSource, rtBlurA);
                Graphics.Blit(rtBlurA, rtBlurB, mat, PassBloomBlurH);
                Graphics.Blit(rtBlurB, rtBlurA, mat, PassBloomBlurV);
                mat.SetFloat("_SatBlurSat", _satBlurSat);
                Graphics.Blit(rtBlurA, rtSat, mat, PassSatBlurPrep);

                RenderTexture.ReleaseTemporary(rtBlurA);
                RenderTexture.ReleaseTemporary(rtBlurB);
                mat.SetTexture("_SatTex", rtSat);
            }

            // 4. UberPost Final Composite (Bloom + LightOverlay + SaturationBlur + Saturation + 3D LUT + FadeOutBeforeProp + Vignette)
            if (_activeLut != null && _lutWeight > 0.001f)
            {
                mat.SetTexture("_LutTex", _activeLut);
                mat.SetVector("_LutParams", new Vector4(1f, _activeLut.width, _lutIsWhole ? 1f : 0f, _lutWeight));
                mat.SetVector("_LutPosParams", new Vector4(_lutPos.x, _lutPos.y, _nonLutPos.x, _nonLutPos.y));
            }
            else
            {
                mat.SetVector("_LutParams", Vector4.zero);
            }

            mat.SetFloat("_UseLightOverlay", _hasOverlay ? 1f : 0f);
            mat.SetColor("_OverlayBrightColor", _brightColor);
            mat.SetColor("_OverlayDarkColor", _darkColor);
            mat.SetVector("_OverlayPositions", new Vector4(_brightPos.x, _brightPos.y, _darkPos.x, _darkPos.y));

            mat.SetFloat("_SatAlpha", _satAlpha);
            mat.SetFloat("_SatBlurMode", SaturationBlurMode >= 1 ? 1f : 0f);
            mat.SetFloat("_Saturation", _saturation);
            mat.SetColor("_VignetteColor", _vignetteColor);
            mat.SetVector("_VignetteParams", new Vector4(_vignetteCenter.x, _vignetteCenter.y, _vignetteIntensity, _vignetteSmoothness));
            mat.SetFloat("_VignetteRoundness", _vignetteRoundness);
            mat.SetFloat("_FadeOutAdd", _fadeOutAdd);
            mat.SetFloat("_FadeOutLerp", _fadeOutLerp);

            if (!UseDedicatedPropCamera && HasPostPropFade)
            {
                RenderTexture rtComp = RenderTexture.GetTemporary(src.width, src.height, 0, src.format);
                Graphics.Blit(sceneSource, rtComp, mat, PassComposite);
                BlitPostPropFade(rtComp, dest);
                RenderTexture.ReleaseTemporary(rtComp);
            }
            else
            {
                Graphics.Blit(sceneSource, dest, mat, PassComposite);
            }

            if (rtSat != null) RenderTexture.ReleaseTemporary(rtSat);
            if (rtDofOut != null) RenderTexture.ReleaseTemporary(rtDofOut);
            RenderTexture.ReleaseTemporary(rtBloom);
        }

        public void BlitPostPropFade(RenderTexture src, RenderTexture dest)
        {
            Material mat = _enabledPostFx ? EnsureMaterial() : null;
            if (mat == null || !HasPostPropFade)
            {
                Graphics.Blit(src, dest);
                return;
            }
            mat.SetFloat("_PostFadeAdd", _postPropFadeAdd);
            mat.SetFloat("_PostFadeLerp", _postPropFadeLerp);
            Graphics.Blit(src, dest, mat, PassPostPropFade);
        }

        private void OnDestroy()
        {
            ReleaseRuntimeLuts();
            if (_flareRoot != null)
            {
                Destroy(_flareRoot);
                _flareRoot = null;
            }
            for (int i = 0; i < MaxFlareOrders; i++)
            {
                if (_flareMaterials[i] != null)
                {
                    Destroy(_flareMaterials[i]);
                    _flareMaterials[i] = null;
                }
                _flareQuads[i] = null;
            }
            if (_quadMesh != null)
            {
                Destroy(_quadMesh);
                _quadMesh = null;
            }
            if (_fallbackRadialRgb != null)
            {
                Destroy(_fallbackRadialRgb);
                _fallbackRadialRgb = null;
            }
            if (_fallbackRadialAlpha != null)
            {
                Destroy(_fallbackRadialAlpha);
                _fallbackRadialAlpha = null;
            }
            if (_material != null)
            {
                Destroy(_material);
                _material = null;
            }
        }
    }

    /// <summary>
    /// Attached to <c>PropCamera</c> so post-prop <c>FadeOut</c> / <c>FadeOutLerp</c> (<c>ParamType 0, 1</c>)
    /// runs AFTER <c>CameraDecoration</c> renders on top of <c>UberPost</c>.
    /// Enabled only on frames where <see cref="PjskPostProcess.HasPostPropFade"/> is true.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class PjskPropCameraFade : MonoBehaviour
    {
        public PjskPostProcess Source;

        private void OnRenderImage(RenderTexture src, RenderTexture dest)
        {
            if (Source != null && Source.HasPostPropFade)
            {
                Source.BlitPostPropFade(src, dest);
            }
            else
            {
                Graphics.Blit(src, dest);
            }
        }
    }
}
