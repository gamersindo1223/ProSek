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
        private readonly List<TimedClip<Sekai.Core.Live.FadeOutClip>> _fades = new List<TimedClip<Sekai.Core.Live.FadeOutClip>>();
        private readonly List<TimedClip<Sekai.Core.Live.MeshFlareParaClip>> _flares = new List<TimedClip<Sekai.Core.Live.MeshFlareParaClip>>();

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
        private float _bloomScatter = 1.65f;
        private float _bloomScreenBlend = 1f;

        private float _satAlpha;
        private float _saturation = 1f;

        private Color _vignetteColor = Color.black;
        private Vector2 _vignetteCenter = new Vector2(0.5f, 0.5f);
        private float _vignetteIntensity;
        private float _vignetteSmoothness = 0.5f;
        private float _vignetteRoundness = 0.5f;

        private float _fadeOutAdd;
        private float _fadeOutLerp;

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
            $"lut={_luts.Count} overlay={_overlays.Count} vig={_vignettes.Count} bloom={_blooms.Count} sat={_sats.Count} flare={_flares.Count} fade={_fades.Count}";

        private void Awake()
        {
            _camera = GetComponent<Camera>();
            EnsureFallbackFlareTextures();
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
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float v = Mathf.Pow(Mathf.Clamp01(1f - r), 1.35f);
                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 1, 255);
                    byte ba = (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);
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
                    : (i == 1 ? _fallbackRadialAlpha : _fallbackRadialRgb);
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
            _fades.Clear();
            _flares.Clear();
            ReleaseRuntimeLuts();
            EnsureFallbackFlareTextures();
            _flareTextures[0] = _fallbackRadialRgb;
            _flareTextures[1] = _fallbackRadialAlpha;
            _flareTextures[2] = _fallbackRadialRgb;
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
            _bloomScatter = 1.65f;
            _bloomScreenBlend = 1f;
            _satAlpha = 0f;
            _saturation = 1f;
            _vignetteColor = Color.black;
            _vignetteCenter = new Vector2(0.5f, 0.5f);
            _vignetteIntensity = 0f;
            _vignetteSmoothness = 0.5f;
            _vignetteRoundness = 0.5f;
            _fadeOutAdd = 0f;
            _fadeOutLerp = 0f;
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
            float authoredScatter = 1.5f;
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
                _bloomIntensity = Mathf.Clamp(authoredIntensity * 1.1f, 0f, 1.2f);
                _bloomScatter = Mathf.Clamp(0.8f + authoredScatter * 1.0f, 0.8f, 3.2f);
            }

            // 4. Saturation & SaturationBlur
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
                if (c.ParamType == 1 && c.Asset.satAlpha != null)
                {
                    _satAlpha = Mathf.Clamp01(c.Asset.satAlpha.Evaluate(nt));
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

            // 7. FadeOut (authored 0.5 = neutral, 0.0 = black (-1), 1.0 = white (+1))
            for (int i = 0; i < _fades.Count; i++)
            {
                TimedClip<Sekai.Core.Live.FadeOutClip> c = _fades[i];
                if (time < c.Start || time > c.End) continue;
                float nt = c.NormalizedTime(time);
                if (c.ParamType == 0 && c.Asset.fadeOut != null)
                {
                    _fadeOutAdd = Mathf.Clamp((c.Asset.fadeOut.Evaluate(nt) - 0.5f) * 2f, -1f, 1f);
                }
                else if (c.ParamType == 1 && c.Asset.fadeOutLerp != null)
                {
                    _fadeOutLerp = Mathf.Clamp((c.Asset.fadeOutLerp.Evaluate(nt) - 0.5f) * 2f, -1f, 1f);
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
            // s14 = 2 * DISTANCE * tan(fov * 0.5 * Deg2Rad) (VA 0x54216E8..0x54216F0), while
            // ScreenToWorldPoint (VA 0x5421814 + 0x5421A00: nearClipPlane + DISTANCE) places 2D flares at 0.05 + 0.10 = 0.15m!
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
                    : (slot == 1 ? _fallbackRadialAlpha : _fallbackRadialRgb);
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

        private void OnRenderImage(RenderTexture src, RenderTexture dest)
        {
            Material mat = _enabledPostFx ? EnsureMaterial() : null;
            if (mat == null)
            {
                Graphics.Blit(src, dest);
                return;
            }

            int bw = Mathf.Max(64, src.width / 3);
            int bh = Mathf.Max(36, src.height / 3);
            RenderTexture rtA = RenderTexture.GetTemporary(bw, bh, 0, src.format);
            RenderTexture rtB = RenderTexture.GetTemporary(bw, bh, 0, src.format);
            rtA.filterMode = FilterMode.Bilinear;
            rtB.filterMode = FilterMode.Bilinear;

            mat.SetVector("_BloomParams", new Vector4(_bloomThreshold, _bloomIntensity, _bloomScatter, _bloomScreenBlend));

            Graphics.Blit(src, rtA, mat, 0);
            Graphics.Blit(rtA, rtB, mat, 1);
            Graphics.Blit(rtB, rtA, mat, 2);
            Graphics.Blit(rtA, rtB, mat, 1);
            Graphics.Blit(rtB, rtA, mat, 2);

            mat.SetTexture("_BloomTex", rtA);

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
            mat.SetFloat("_Saturation", _saturation);
            mat.SetColor("_VignetteColor", _vignetteColor);
            mat.SetVector("_VignetteParams", new Vector4(_vignetteCenter.x, _vignetteCenter.y, _vignetteIntensity, _vignetteSmoothness));
            mat.SetFloat("_VignetteRoundness", _vignetteRoundness);
            mat.SetFloat("_FadeOutAdd", _fadeOutAdd);
            mat.SetFloat("_FadeOutLerp", _fadeOutLerp);

            Graphics.Blit(src, dest, mat, 3);

            RenderTexture.ReleaseTemporary(rtA);
            RenderTexture.ReleaseTemporary(rtB);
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
}
