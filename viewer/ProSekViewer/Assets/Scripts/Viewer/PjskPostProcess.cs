using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Timeline;
using ProSek.Generated;

namespace ProSek.Viewer
{
    /// <summary>
    /// Evaluates Project Sekai's camera post-effect tracks (<c>LutTrack</c>, <c>LightOverlayTrack</c>,
    /// <c>VignetteTrack</c>, <c>LegacyBloomTrack</c>, <c>SaturationTrack</c>, <c>SaturationBlurTrack</c>,
    /// <c>MeshFlareParaTrack</c>, <c>FadeOutTrack</c>) and applies them in <see cref="OnRenderImage"/>
    /// using <c>ProSek/PostProcess</c>.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class PjskPostProcess : MonoBehaviour
    {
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

        private Material _material;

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
        private Vector2 _nonLutPos = Vector2.zero;

        private bool _hasOverlay;
        private Color _brightColor = new Color(0.5f, 0.5f, 0.5f, 1f);
        private Color _darkColor = new Color(0.5f, 0.5f, 0.5f, 1f);
        private Vector2 _brightPos = new Vector2(0.5f, 1f);
        private Vector2 _darkPos = new Vector2(0.5f, 0f);

        private float _bloomThreshold = 0.68f;
        private float _bloomIntensity = 0.24f;
        private float _bloomScatter = 1.65f;

        private float _saturation = 1f;

        private Color _vignetteColor = Color.black;
        private Vector2 _vignetteCenter = new Vector2(0.5f, 0.5f);
        private float _vignetteIntensity;
        private float _vignetteSmoothness = 0.5f;
        private float _vignetteRoundness = 0.5f;

        private float _fadeOut;

        private readonly Vector4[] _flarePosRad = new Vector4[3];
        private readonly Color[] _flareColor = new Color[3];

        public bool EnabledPostFx { get; set; } = true;

        public string Summary =>
            $"lut={_luts.Count} overlay={_overlays.Count} vig={_vignettes.Count} bloom={_blooms.Count} sat={_sats.Count} flare={_flares.Count} fade={_fades.Count}";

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
            _brightPos = new Vector2(0.5f, 1f);
            _darkPos = new Vector2(0.5f, 0f);
            _bloomThreshold = 0.68f;
            _bloomIntensity = 0.24f;
            _bloomScatter = 1.65f;
            _saturation = 1f;
            _vignetteColor = Color.black;
            _vignetteCenter = new Vector2(0.5f, 0.5f);
            _vignetteIntensity = 0f;
            _vignetteSmoothness = 0.5f;
            _vignetteRoundness = 0.5f;
            _fadeOut = 0f;
            for (int i = 0; i < 3; i++)
            {
                _flarePosRad[i] = Vector4.zero;
                _flareColor[i] = Color.clear;
            }
        }

        public void LoadFromTimeline(TimelineAsset timeline)
        {
            Clear();
            if (timeline == null)
            {
                return;
            }

            int flareSlot = 0;
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track == null || track.muted) continue;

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
                    AddClips(track, Mathf.Min(flareSlot++, 2), _flares);
                }
            }

            Debug.Log($"[ProSek] camera post-FX loaded: {Summary}");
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

            // 1. 3D LUT
            for (int i = 0; i < _luts.Count; i++)
            {
                TimedClip<Sekai.Core.Live.LutClip> c = _luts[i];
                float w = c.Weight(time);
                if (w > 0.001f && c.Asset?.template?.texture3D != null && w >= _lutWeight)
                {
                    _activeLut = c.Asset.template.texture3D;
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

            // 3. Bloom (1=Intensity, 2=Scatter)
            bool hasAuthoredBloom = false;
            float authoredIntensity = 0.05f;
            float authoredScatter = 1.0f;
            for (int i = 0; i < _blooms.Count; i++)
            {
                TimedClip<Sekai.Core.Live.LegacyBloomClip> c = _blooms[i];
                if (time < c.Start || time > c.End) continue;
                float nt = c.NormalizedTime(time);
                hasAuthoredBloom = true;
                if (c.ParamType == 1 && c.Asset.intensity != null)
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
                _bloomIntensity = Mathf.Clamp(0.18f + authoredIntensity * 3.0f, 0.12f, 1.5f);
                _bloomScatter = Mathf.Clamp(1.0f + authoredScatter * 1.25f, 0.8f, 3.2f);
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
            float satBlurVal = 1f;
            float satBlurAlpha = 0f;
            for (int i = 0; i < _satBlurs.Count; i++)
            {
                TimedClip<Sekai.Core.Live.SaturationBlurClip> c = _satBlurs[i];
                if (time < c.Start || time > c.End) continue;
                float nt = c.NormalizedTime(time);
                if (c.ParamType == 0 && c.Asset.sat != null) satBlurVal = c.Asset.sat.Evaluate(nt);
                else if (c.ParamType == 1 && c.Asset.satAlpha != null) satBlurAlpha = c.Asset.satAlpha.Evaluate(nt);
            }
            if (satBlurAlpha > 0.01f)
            {
                _saturation *= Mathf.Lerp(1f, Mathf.Clamp(satBlurVal, 0f, 2f), Mathf.Clamp01(satBlurAlpha * 0.5f));
            }

            // 5. Vignette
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

            // 6. MeshFlarePara (screen bokeh light leaks, orders 0..2)
            for (int i = 0; i < _flares.Count; i++)
            {
                TimedClip<Sekai.Core.Live.MeshFlareParaClip> c = _flares[i];
                float w = c.Weight(time);
                if (w <= 0.001f) continue;
                int slot = Mathf.Clamp(c.ParamType, 0, 2);
                float nt = c.NormalizedTime(time);
                Color col = c.Asset.meshFlareParaColor != null ? c.Asset.meshFlareParaColor.Evaluate(nt) : Color.clear;
                Vector3 pos = c.Asset.meshFlareParaPosition != null ? c.Asset.meshFlareParaPosition.Evaluate(nt) : new Vector3(0.5f, 0.5f, 0f);
                Vector2 rad = c.Asset.meshFlareParaRadius != null ? c.Asset.meshFlareParaRadius.Evaluate(nt) : new Vector2(0.25f, 0.25f);
                int mode = c.Asset.meshFlareParaBlendMode != null ? c.Asset.meshFlareParaBlendMode.param : 2;

                // Convert viewport-centered (-1..1 or 0..1) coordinates safely into 0..1 UV
                Vector2 uv = (Mathf.Abs(pos.x) <= 1.2f && Mathf.Abs(pos.y) <= 1.2f && (pos.x < 0f || pos.y < 0f))
                    ? new Vector2(pos.x * 0.5f + 0.5f, pos.y * 0.5f + 0.5f)
                    : new Vector2(pos.x, pos.y);
                float rx = Mathf.Clamp(Mathf.Abs(rad.x) * 0.5f, 0.06f, 0.85f);
                float ry = Mathf.Clamp(Mathf.Abs(rad.y) * 0.5f, 0.06f, 0.85f);

                float alpha = Mathf.Clamp01(col.a > 0.001f ? col.a : 1f) * w * 0.65f;
                _flarePosRad[slot] = new Vector4(uv.x, uv.y, rx, ry);
                _flareColor[slot] = new Color(col.r * alpha, col.g * alpha, col.b * alpha, mode == 4 ? 2f : 1f);
            }

            // 7. FadeOut (only full-screen FadeOut=0 / FadeOutLerp=1, skipping sub-camera PropLerp=2/3)
            for (int i = 0; i < _fades.Count; i++)
            {
                TimedClip<Sekai.Core.Live.FadeOutClip> c = _fades[i];
                if (time < c.Start || time > c.End) continue;
                if (c.ParamType == 0 && c.Asset.fadeOut != null)
                {
                    _fadeOut = Mathf.Max(_fadeOut, Mathf.Clamp01(c.Asset.fadeOut.Evaluate(c.NormalizedTime(time))));
                }
                else if (c.ParamType == 1 && c.Asset.fadeOutLerp != null)
                {
                    _fadeOut = Mathf.Max(_fadeOut, Mathf.Clamp01(c.Asset.fadeOutLerp.Evaluate(c.NormalizedTime(time))));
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
            Material mat = EnabledPostFx ? EnsureMaterial() : null;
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

            mat.SetVector("_BloomParams", new Vector4(_bloomThreshold, _bloomIntensity, _bloomScatter, 0f));

            // Prefilter + 2-iteration separable Gaussian blur for wide dreamy concert glow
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

            mat.SetVector("_Flare0PosRad", _flarePosRad[0]);
            mat.SetColor("_Flare0Color", _flareColor[0]);
            mat.SetVector("_Flare1PosRad", _flarePosRad[1]);
            mat.SetColor("_Flare1Color", _flareColor[1]);
            mat.SetVector("_Flare2PosRad", _flarePosRad[2]);
            mat.SetColor("_Flare2Color", _flareColor[2]);

            mat.SetFloat("_Saturation", _saturation);
            mat.SetColor("_VignetteColor", _vignetteColor);
            mat.SetVector("_VignetteParams", new Vector4(_vignetteCenter.x, _vignetteCenter.y, _vignetteIntensity, _vignetteSmoothness));
            mat.SetFloat("_VignetteRoundness", _vignetteRoundness);
            mat.SetFloat("_FadeOut", _fadeOut);

            Graphics.Blit(src, dest, mat, 3);

            RenderTexture.ReleaseTemporary(rtA);
            RenderTexture.ReleaseTemporary(rtB);
        }

        private void OnDestroy()
        {
            if (_material != null)
            {
                Destroy(_material);
                _material = null;
            }
        }
    }
}
