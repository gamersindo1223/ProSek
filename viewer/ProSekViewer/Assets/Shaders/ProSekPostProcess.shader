Shader "ProSek/PostProcess"
{
    // Exact Gamma-space camera post-processing shader matching decompiled
    // `Hidden/Sekai/V2/SekaiDepthOfField`, `BloomExtension` (`Hidden/SekaiRP/PostEffect/BloomLegacy`),
    // and `Hidden/Sekai/V2/UberPost`:
    //   1. Multi-octave SV_Target2 Emissive Bloom (7-octave 6-tap Gaussian pyramid, add or screen blend)
    //   2. SekaiDepthOfField (CamParam.localScale.x focusDistance + aperture/focalLength/disableForeBokeh)
    //   3. LightOverlay (aspect-scaled -1..+1 directional Photoshop Overlay, 0.5 = identity)
    //   4. SaturationBlur (V1 square-screen max diffusion / V2 lerp from blurred _SatTex) + Rec.601 Saturation
    //   5. 16x16x16 3D LUT (_FrontLut, whole or directional split, AFTER LightOverlay & Saturation)
    //   6. FadeOutBeforeProp / FadeOutBeforePropLerp (-1 = black, 0 = neutral, +1 = white)
    //   7. URP Vignette (UberPost lines 23425-23439)
    //   8. Post-CameraDecoration FadeOut / FadeOutLerp
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _BloomTex ("Bloom", 2D) = "black" {}
        _SatTex ("Saturation Blur", 2D) = "black" {}
        _LutTex ("Front 3D LUT", 3D) = "" {}
        _BackLutTex ("Back 3D LUT", 3D) = "" {}
        _ScreenDistortionNoiseTexture ("Screen Distortion Noise", 2D) = "gray" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);

    sampler2D _BloomTex;
    sampler2D _BloomMip0;
    sampler2D _BloomMip1;
    sampler2D _BloomMip2;
    sampler2D _BloomMip3;
    sampler2D _BloomMip4;
    sampler2D _BloomMip5;
    sampler2D _BloomMip6;
    float4 _BloomWeights0; // octaves 0, 1, 2, 3
    float4 _BloomWeights1; // octaves 4, 5, 6
    half _BloomBorderZero; // 1 = 7-texel black border on BloomExtension sheet, 0 = screen edge clamp

    // Bloom: x = unused, y = intensity, z = scatter, w = screenBlend (0 add, 1 screen)
    float4 _BloomParams;

    // SekaiDepthOfField: x = focusDistance (m), y = cocScale, z = disableForeBokeh (1 or 0), w = useLegacyDof (0 or 1)
    float4 _DofParams;
    float4 _LegacyDofParams; // x = focusDistance (m), y = focalRegion (m), z = transitionRange (m), w = unused
    float4 _DofBlurOffset; // xy = step uv
    sampler2D _DofBgTex;
    sampler2D _DofFgTex;

    // Dual 3D LUT (Front + Back crossfade matching UberPost): x = useLut, y = lutSize (16), z = isWholeLut, w = blendWeight
    float4 _LutParams;
    float4 _LutPosParams; // xy = lutPos, zw = nonLutPos (-1..+1 aspect coords)
    sampler3D _LutTex;
    float4 _BackLutParams;
    float4 _BackLutPosParams;
    sampler3D _BackLutTex;

    // MainCameraUvScroll + ScreenDistortion (UberPost lines 100-137 & 2450-2465)
    float2 _MainCameraUvScrollOffset;
    float _MainCameraUvScrollWrapMode; // 0 = Clamp, 1 = Repeat, 2 = Mirror
    float _MainCameraUvScrollApplyToScreenPos;
    float4 _SekaiScreenDistortionParam; // x = intensity, y = scale, z = offset, w = useNoiseTex
    float4 _SekaiScreenDistortionNoiseTextureParam; // xy = noiseScale, zw = scrollSpeed * time
    sampler2D _ScreenDistortionNoiseTexture;

    // ChromaticAberration (Hidden/SekaiRP/PostEffect/ChromaticAberration & UberPost)
    float _ChromaticAberrationActive;
    float _ChromaticAberrationParamType; // 0 = FullScreen, 1 = Lateral
    float2 _ChromaticAberrationOffsetR;
    float2 _ChromaticAberrationOffsetG;
    float2 _ChromaticAberrationOffsetB;
    float3 _ChromaticAberrationScale;

    // Directional / Radial Blur (UberPost Pass 4: 8-tap symmetric / 16-tap radial parabolic kernel)
    float _DirBlurMode; // 0 = off, 1 = directional, 2 = radial
    float _DirBlurStrength;
    float2 _DirBlurDirection;
    float2 _DirBlurCenterPosition;

    // IncidentLight orders 0..2 (UberPost _INCIDENT_LIGHT)
    float _IncidentLightActive0;
    half4 _IncidentLightColor0;
    float4 _IncidentLightVector0; // xy = screenPos, z = 1/(len*len), w = 0 (Add) | 1 (Multiply)
    float _IncidentLightActive1;
    half4 _IncidentLightColor1;
    float4 _IncidentLightVector1;
    float _IncidentLightActive2;
    half4 _IncidentLightColor2;
    float4 _IncidentLightVector2;

    // Solarization (UberPost _Solarisation: runs before LUT & FadeOutBeforeProp)
    half _Solarisation;

    // LightOverlay (Photoshop Overlay, 0.5 = exact identity)
    half4 _OverlayBrightColor;
    half4 _OverlayDarkColor;
    float4 _OverlayPositions; // xy = brightPos, zw = darkPos (-1..+1 aspect coords)
    half _UseLightOverlay;

    // SaturationBlur, Saturation, Vignette, FadeOut
    sampler2D _SatTex;
    half _SatBlurSat;
    half _SatAlpha;
    half _SatBlurMode; // 0 = V1 (square-screen max), 1 = V2 (lerp)
    half _Saturation;
    half4 _VignetteColor;
    float4 _VignetteParams; // x = centerX, y = centerY, z = intensity, w = smoothness
    half _VignetteRoundness;
    half _FadeOutAdd;
    half _FadeOutLerp;
    half _PostFadeAdd;
    half _PostFadeLerp;

    struct v2f_pp
    {
        float4 pos : SV_POSITION;
        float2 uv : TEXCOORD0;
    };

    v2f_pp vert_pp(appdata_img v)
    {
        v2f_pp o;
        o.pos = UnityObjectToClipPos(v.vertex);
        o.uv = v.texcoord;
        return o;
    }

    // Exact Photoshop Overlay from Hidden/Sekai/V2/UberPost lines 222-233
    half3 Overlay3(half3 baseCol, half3 blendCol)
    {
        half3 lo = 2.0 * baseCol * blendCol;
        half3 hi = 1.0 - 2.0 * (1.0 - baseCol) * (1.0 - blendCol);
        half3 res;
        res.r = (baseCol.r >= 0.5) ? hi.r : lo.r;
        res.g = (baseCol.g >= 0.5) ? hi.g : lo.g;
        res.b = (baseCol.b >= 0.5) ? hi.b : lo.b;
        return res;
    }

    half3 ExtractBloomSample(float2 uv)
    {
        // SekaiBuffer..ctor (VA 0xAB72268) allocates both SV_Target0 and SV_Target2 as R8G8B8A8_UNorm ([0..1]).
        half4 s = tex2D(_MainTex, uv);
        half3 rgb = saturate(s.rgb);
        half bloomLuma = saturate(s.a);
        half rgbLuma = dot(rgb, half3(0.299, 0.587, 0.114));
        half3 emit = (rgbLuma > 0.005)
            ? (rgb * (bloomLuma / max(0.02, rgbLuma)))
            : half3(bloomLuma, bloomLuma, bloomLuma);
        return saturate(emit);
    }

    // Pass 0: Extract SV_Target2 colored emissive bloom encoded in src.a (thin-rim-preserving 1/2 downsample)
    half4 frag_bloom_extract(v2f_pp i) : SV_Target
    {
        float2 d = _MainTex_TexelSize.xy * 0.5;
        half3 c0 = ExtractBloomSample(i.uv + float2(-d.x, -d.y));
        half3 c1 = ExtractBloomSample(i.uv + float2( d.x, -d.y));
        half3 c2 = ExtractBloomSample(i.uv + float2(-d.x,  d.y));
        half3 c3 = ExtractBloomSample(i.uv + float2( d.x,  d.y));
        half3 cAvg = (c0 + c1 + c2 + c3) * 0.25;
        return half4(cAvg, 0.0);
    }

    half3 SampleBloomTap(float2 uvTap)
    {
        if (_BloomBorderZero > 0.5 && (uvTap.x < 0.0 || uvTap.x > 1.0 || uvTap.y < 0.0 || uvTap.y > 1.0))
        {
            return half3(0.0, 0.0, 0.0);
        }
        return tex2D(_MainTex, uvTap).rgb;
    }

    // Exact 6-tap Gaussian from Hidden/SekaiRP/PostEffect/BloomLegacy lines 149-165:
    // offsets = (0.65, 2.43, 4.37), weights = (0.204, 0.198, 0.098)
    half3 BloomBlur6(float2 uv, float2 axisStep)
    {
        half3 sum = (SampleBloomTap(uv + axisStep * 0.65) + SampleBloomTap(uv - axisStep * 0.65)) * 0.204;
        sum += (SampleBloomTap(uv + axisStep * 2.43) + SampleBloomTap(uv - axisStep * 2.43)) * 0.198;
        sum += (SampleBloomTap(uv + axisStep * 4.37) + SampleBloomTap(uv - axisStep * 4.37)) * 0.098;
        return sum;
    }

    // Pass 1: Horizontal 6-tap Bloom Gaussian
    half4 frag_blur_h(v2f_pp i) : SV_Target
    {
        return half4(BloomBlur6(i.uv, float2(_MainTex_TexelSize.x, 0.0)), 1.0);
    }

    // Pass 2: Vertical 6-tap Bloom Gaussian
    half4 frag_blur_v(v2f_pp i) : SV_Target
    {
        return half4(BloomBlur6(i.uv, float2(0.0, _MainTex_TexelSize.y)), 1.0);
    }

    // Pass 3: Combine 7 Bloom octaves weighted by normalized pow(scatter, k) * intensity * 200 (BloomExtension + PROG 4)
    half4 frag_bloom_combine(v2f_pp i) : SV_Target
    {
        half3 b = tex2D(_BloomMip0, i.uv).rgb * _BloomWeights0.x;
        b += tex2D(_BloomMip1, i.uv).rgb * _BloomWeights0.y;
        b += tex2D(_BloomMip2, i.uv).rgb * _BloomWeights0.z;
        b += tex2D(_BloomMip3, i.uv).rgb * _BloomWeights0.w;
        b += tex2D(_BloomMip4, i.uv).rgb * _BloomWeights1.x;
        b += tex2D(_BloomMip5, i.uv).rgb * _BloomWeights1.y;
        b += tex2D(_BloomMip6, i.uv).rgb * _BloomWeights1.z;
        return half4(saturate(b), 1.0);
    }

    // Pass 4: SekaiDepthOfField PROG 0 + LegacyDof fallback CoC packing (rgb = scene color, a = 0.5 + 0.5 * coc)
    half4 frag_dof_coc_pack(v2f_pp i) : SV_Target
    {
        half3 col = tex2D(_MainTex, i.uv).rgb;
        float2 depthUv = i.uv;
        #if UNITY_UV_STARTS_AT_TOP
        if (_MainTex_TexelSize.y < 0.0)
        {
            depthUv.y = 1.0 - depthUv.y;
        }
        #endif
        float rawDepth = SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, depthUv);
        float eyeDepth = LinearEyeDepth(rawDepth);
        float coc;
        if (_DofParams.w > 0.5)
        {
            // LegacyDof: focalRegion around focusDistance, linear ramp over transitionRange
            float delta = eyeDepth - _LegacyDofParams.x;
            float distOutside = max(0.0, abs(delta) - max(0.0, _LegacyDofParams.y));
            float mag = saturate(distOutside / max(0.05, _LegacyDofParams.z));
            coc = (delta >= 0.0) ? mag : -mag;
        }
        else
        {
            coc = ((eyeDepth - _DofParams.x) / max(eyeDepth, 0.05)) * _DofParams.y;
        }
        if (_DofParams.z > 0.5)
        {
            coc = max(0.0, coc);
        }
        half enc = saturate(coc * 0.5 + 0.5);
        return half4(col, enc);
    }

    // Pass 5: SekaiDepthOfField background blur (prevents sharp foreground bleed into blurred background)
    half4 frag_dof_blur_bg(v2f_pp i) : SV_Target
    {
        float2 stepUv = _DofBlurOffset.xy;
        half4 s0 = tex2D(_MainTex, i.uv);
        half4 s1 = tex2D(_MainTex, i.uv + stepUv);
        half4 s2 = tex2D(_MainTex, i.uv - stepUv);
        half4 s3 = tex2D(_MainTex, i.uv + stepUv * 2.0);
        half4 s4 = tex2D(_MainTex, i.uv - stepUv * 2.0);

        half c0 = saturate(s0.a * 2.0 - 1.0);
        half c1 = saturate(s1.a * 2.0 - 1.0);
        half c2 = saturate(s2.a * 2.0 - 1.0);
        half c3 = saturate(s3.a * 2.0 - 1.0);
        half c4 = saturate(s4.a * 2.0 - 1.0);

        half w0 = 1.00 * (0.05 + 0.95 * c0);
        half w1 = 0.75 * (0.05 + 0.95 * c1);
        half w2 = 0.75 * (0.05 + 0.95 * c2);
        half w3 = 0.50 * (0.05 + 0.95 * c3);
        half w4 = 0.50 * (0.05 + 0.95 * c4);
        half wSum = max(0.001, w0 + w1 + w2 + w3 + w4);

        half3 rgb = (s0.rgb * w0 + s1.rgb * w1 + s2.rgb * w2 + s3.rgb * w3 + s4.rgb * w4) / wSum;
        half maxBgCoc = max(c0, max(max(c1, c2), max(c3, c4)));
        return half4(rgb, maxBgCoc * 0.5 + 0.5);
    }

    // Pass 6: SekaiDepthOfField foreground blur with max-CoC dilation (PROG 1/4/5)
    half4 frag_dof_blur_fg(v2f_pp i) : SV_Target
    {
        float2 stepUv = _DofBlurOffset.xy;
        half4 s0 = tex2D(_MainTex, i.uv);
        half4 s1 = tex2D(_MainTex, i.uv + stepUv);
        half4 s2 = tex2D(_MainTex, i.uv - stepUv);
        half4 s3 = tex2D(_MainTex, i.uv + stepUv * 2.0);
        half4 s4 = tex2D(_MainTex, i.uv - stepUv * 2.0);

        half c0 = saturate((1.0 - s0.a) * 2.0 - 1.0);
        half c1 = saturate((1.0 - s1.a) * 2.0 - 1.0);
        half c2 = saturate((1.0 - s2.a) * 2.0 - 1.0);
        half c3 = saturate((1.0 - s3.a) * 2.0 - 1.0);
        half c4 = saturate((1.0 - s4.a) * 2.0 - 1.0);

        half3 rgb = (s0.rgb + (s1.rgb + s2.rgb) * 0.75 + (s3.rgb + s4.rgb) * 0.5) * 0.2857143;
        half maxFgCoc = max(c0, max(max(c1, c2), max(c3, c4)));
        return half4(rgb, 0.5 - maxFgCoc * 0.5);
    }

    // Pass 7: SekaiDepthOfField PROG 6 & 7 composite
    half4 frag_dof_apply(v2f_pp i) : SV_Target
    {
        half4 src = tex2D(_MainTex, i.uv);
        half bgCoc = saturate(src.a * 2.0 - 1.0);
        half3 bgBlur = tex2D(_DofBgTex, i.uv).rgb;
        half3 col = lerp(src.rgb, bgBlur, bgCoc);

        if (_DofParams.z < 0.5)
        {
            half fgCoc = saturate((1.0 - src.a) * 2.0 - 1.0);
            half4 fgSample = tex2D(_DofFgTex, i.uv);
            half fgDilated = saturate((1.0 - fgSample.a) * 2.0 - 1.0) * 1.15;
            half fgW = saturate(max(fgCoc, fgDilated));
            col = lerp(col, fgSample.rgb, fgW);
        }
        return half4(col, 1.0);
    }

    // Pass 8: UberPost Pass 2 (`SaturationBlur` prep: Rec.601 _SatBlurSat on blurred 1/4-res scene color)
    half4 frag_sat_blur_prep(v2f_pp i) : SV_Target
    {
        half3 c = saturate(tex2D(_MainTex, i.uv).rgb);
        half luma = dot(c, half3(0.299, 0.587, 0.114));
        return half4(saturate(lerp(half3(luma, luma, luma), c, _SatBlurSat)), 1.0);
    }

    float2 WrapScrollUv(float2 uv)
    {
        if (_MainCameraUvScrollWrapMode > 1.5)
        {
            // Mirror (2)
            float2 m = frac(uv * 0.5) * 2.0 - 1.0;
            return 1.0 - abs(m);
        }
        if (_MainCameraUvScrollWrapMode > 0.5)
        {
            // Repeat (1)
            return frac(uv);
        }
        // Clamp (0)
        return saturate(uv);
    }

    half3 ApplyIncidentLightOrder(half3 col, float2 screenPos, half4 incCol, float4 incVec)
    {
        float2 diff = screenPos - incVec.xy;
        float d = saturate(length(diff) * incVec.z);
        half isMul = floor(incVec.w + 0.0001);
        half3 ramp = lerp(incCol.rgb, half3(isMul, isMul, isMul), (half)d);
        half3 res = (isMul > 0.5) ? (col * ramp) : (col + ramp);
        return saturate(res);
    }

    // Pass 9: UberPost Final Composite (exact decompiled Hidden/Sekai/V2/UberPost order)
    fixed4 frag_composite(v2f_pp i) : SV_Target
    {
        float aspect = _MainTex_TexelSize.z / max(1.0, _MainTex_TexelSize.w);

        // 0. MainCameraUvScroll + ScreenDistortion (UberPost lines 100-137)
        float2 uv = i.uv + _MainCameraUvScrollOffset;
        if (_SekaiScreenDistortionParam.x > 0.0)
        {
            float s = ((sin(uv.y * 2.0) * 0.5 + 0.5) * 3.0 + 1.0) * _SekaiScreenDistortionParam.y;
            float off = s * _SekaiScreenDistortionParam.z;
            float3 w = sin(uv.y * s * float3(1.10000002, 2.29999995, 4.0999999) + off + float3(0.300000012, 0.200000003, 0.100000001));
            float2 uvWave = float2(uv.x + (w.x + w.y * 0.5 + w.z * 0.25) * _SekaiScreenDistortionParam.x, uv.y);

            float2 nUv = float2(uv.x * aspect, uv.y) * _SekaiScreenDistortionNoiseTextureParam.xy + _SekaiScreenDistortionNoiseTextureParam.zw;
            float n = (tex2D(_ScreenDistortionNoiseTexture, nUv).r * 2.0 - 1.0) * 0.100000001;
            float2 uvNoise = uv + n * _SekaiScreenDistortionParam.x;

            uv = lerp(uvWave, uvNoise, _SekaiScreenDistortionParam.w);
        }
        uv = WrapScrollUv(uv);

        // 0b. ChromaticAberration (Hidden/SekaiRP/PostEffect/ChromaticAberration & UberPost)
        half3 col;
        if (_ChromaticAberrationActive > 0.5)
        {
            float2 p = uv * 2.0 - 1.0;
            float2 radial = p * dot(p, p) * (-0.0333333351) * _ChromaticAberrationParamType;
            float2 uvR = saturate(uv - _ChromaticAberrationOffsetR + radial * _ChromaticAberrationScale.x);
            float2 uvG = saturate(uv - _ChromaticAberrationOffsetG + radial * _ChromaticAberrationScale.y);
            float2 uvB = saturate(uv - _ChromaticAberrationOffsetB + radial * _ChromaticAberrationScale.z);
            col = half3(
                tex2D(_MainTex, uvR).r,
                tex2D(_MainTex, uvG).g,
                tex2D(_MainTex, uvB).b);
            col = saturate(col);
        }
        else
        {
            col = saturate(tex2D(_MainTex, uv).rgb);
        }

        // 1. Multi-octave SV_Target2 Bloom (UberPost lines 1266-1271: 0 = add, 1 = screen blend)
        if (_BloomParams.y > 0.0001)
        {
            half3 b = max(tex2D(_BloomTex, uv).rgb, 0.0);
            col = (_BloomParams.w > 0.5) ? (col + b * saturate(1.0 - col)) : (col + b);
        }
        col = saturate(col);

        // Aspect-scaled screen position matching UberPost vertex lines 23260-23265 & lines 2450-2465:
        // y in [-1..+1] bottom-to-top; x in [-aspect..+aspect].
        float2 spUv = (_MainCameraUvScrollApplyToScreenPos > 0.5) ? WrapScrollUv(i.uv + _MainCameraUvScrollOffset) : i.uv;
        float2 screenPos = float2((spUv.x * 2.0 - 1.0) * aspect, spUv.y * 2.0 - 1.0);

        // 2. LightOverlay (UberPost lines 216-233: Photoshop Overlay BEFORE SaturationBlur, Saturation & LUT!)
        if (_UseLightOverlay > 0.5)
        {
            float2 bPos = _OverlayPositions.xy;
            float2 dPos = _OverlayPositions.zw;
            float2 axis = bPos - dPos;
            float denom = dot(axis, axis);
            half t = denom > 0.0001 ? saturate(dot(screenPos - dPos, axis) / denom) : spUv.y;
            half3 ov = lerp(_OverlayDarkColor.rgb, _OverlayBrightColor.rgb, t);
            col = Overlay3(saturate(col), saturate(ov));
        }

        // 3. SaturationBlur soft diffusion (V1 PROG 4..7 lerp; V2 PROG 8..11 square-screen max) + Rec.601 Saturation
        if (_SatAlpha > 0.001)
        {
            half3 satTex = saturate(tex2D(_SatTex, uv).rgb);
            if (_SatBlurMode < 0.5)
            {
                col = lerp(col, satTex, _SatAlpha);
            }
            else
            {
                half3 satSq = (satTex * satTex) * _SatAlpha;
                half3 colSq = (col * col) * _SatAlpha;
                half3 screenSq = colSq + satSq - colSq * satSq;
                col = max(col, screenSq);
            }
        }
        col = saturate(col);

        half luma = dot(col, half3(0.299, 0.587, 0.114));
        col = saturate(lerp(half3(luma, luma, luma), col, _Saturation));

        // 3b. IncidentLight orders 0..2 (UberPost _INCIDENT_LIGHT: right before Solarisation!)
        if (_IncidentLightActive0 > 0.5)
        {
            col = ApplyIncidentLightOrder(col, screenPos, _IncidentLightColor0, _IncidentLightVector0);
        }
        if (_IncidentLightActive1 > 0.5)
        {
            col = ApplyIncidentLightOrder(col, screenPos, _IncidentLightColor1, _IncidentLightVector1);
        }
        if (_IncidentLightActive2 > 0.5)
        {
            col = ApplyIncidentLightOrder(col, screenPos, _IncidentLightColor2, _IncidentLightVector2);
        }

        // 3c. Solarisation (UberPost lines 2468-2471: right before Dual 3D LUT!)
        if (_Solarisation > 0.0001)
        {
            col = lerp(col, 1.0 - col, _Solarisation);
        }

        // 4. Dual 16x16x16 3D LUT (_FrontLut + _BackLut crossfade, UberPost lines 2472-2487)
        if (_LutParams.x > 0.5 || _BackLutParams.x > 0.5)
        {
            half3 preLutCol = saturate(col);
            if (_LutParams.x > 0.5)
            {
                float lutN = max(2.0, _LutParams.y);
                float scale = (lutN - 1.0) / lutN;
                float offset = 0.5 / lutN;
                half3 frontCol = tex3D(_LutTex, preLutCol * scale + offset).rgb;
                half w = _LutParams.w;
                if (_LutParams.z < 0.5)
                {
                    float2 axis = _LutPosParams.xy - _LutPosParams.zw;
                    float denom = max(0.0001, dot(axis, axis));
                    half grad = saturate(dot(screenPos - _LutPosParams.zw, axis) / denom);
                    w *= grad;
                }
                col = lerp(col, frontCol, saturate(w));
            }
            if (_BackLutParams.x > 0.5)
            {
                float lutN = max(2.0, _BackLutParams.y);
                float scale = (lutN - 1.0) / lutN;
                float offset = 0.5 / lutN;
                half3 backCol = tex3D(_BackLutTex, preLutCol * scale + offset).rgb;
                half w = _BackLutParams.w;
                if (_BackLutParams.z < 0.5)
                {
                    float2 axis = _BackLutPosParams.xy - _BackLutPosParams.zw;
                    float denom = max(0.0001, dot(axis, axis));
                    half grad = saturate(dot(screenPos - _BackLutPosParams.zw, axis) / denom);
                    w *= grad;
                }
                col = lerp(col, backCol, saturate(w));
            }
        }

        // 5. FadeOutBeforeProp (UberPost lines 292-300: 0 = neutral, -1 = black, +1 = white)
        col = saturate(col + _FadeOutAdd);
        if (_FadeOutLerp >= 0.0)
        {
            col = col + (1.0 - col) * _FadeOutLerp;
        }
        else
        {
            col = col * saturate(1.0 + _FadeOutLerp);
        }

        // 6. URP Vignette (UberPost lines 23425-23439)
        if (_VignetteParams.z > 0.001)
        {
            float2 d = abs(uv - _VignetteParams.xy) * (_VignetteParams.z * 2.0);
            d.x *= _VignetteRoundness;
            float vfactor = pow(saturate(1.0 - dot(d, d)), max(0.0001, _VignetteParams.w));
            col *= lerp(_VignetteColor.rgb, half3(1.0, 1.0, 1.0), vfactor);
        }

        return fixed4(saturate(col), 1.0);
    }

    // Pass 10: Post-CameraDecoration FadeOut / FadeOutLerp
    fixed4 frag_post_prop_fade(v2f_pp i) : SV_Target
    {
        half3 col = tex2D(_MainTex, i.uv).rgb;
        col = saturate(col + _PostFadeAdd);
        if (_PostFadeLerp >= 0.0)
        {
            col = col + (1.0 - col) * _PostFadeLerp;
        }
        else
        {
            col = col * saturate(1.0 + _PostFadeLerp);
        }
        return fixed4(saturate(col), 1.0);
    }

    // Pass 11: UberPost Pass 4 Directional / Radial Blur (exact decompiled parabolic bell kernel)
    half4 frag_directional_blur(v2f_pp i) : SV_Target
    {
        float2 uv = i.uv;
        if (_DirBlurMode > 1.5)
        {
            // Radial Blur (16 taps, norm = 32/85 = 0.376470596)
            float aspect = _MainTex_TexelSize.z / max(1.0, _MainTex_TexelSize.w);
            float2 screenPos = float2((uv.x * 2.0 - 1.0) * aspect, uv.y * 2.0 - 1.0);
            float2 radDir = (screenPos - _DirBlurCenterPosition) * _MainTex_TexelSize.xy;
            half3 acc = half3(0.0, 0.0, 0.0);
            [unroll]
            for (int k = 0; k < 16; k++)
            {
                float t = (float)k * 0.0625;
                float w = t - t * t;
                float2 tapUv = saturate(uv - radDir * (t * _DirBlurStrength));
                acc += tex2D(_MainTex, tapUv).rgb * w;
            }
            return half4(acc * 0.376470596, 1.0);
        }
        else if (_DirBlurMode > 0.5)
        {
            // Directional Blur (8 symmetric pairs, norm = 8/21 = 0.380952388)
            float2 dirStep = _DirBlurDirection * _MainTex_TexelSize.xy;
            half3 acc = half3(0.0, 0.0, 0.0);
            [unroll]
            for (int k = 0; k < 8; k++)
            {
                float t = (float)k * 0.125;
                float w = t - t * t;
                float2 off = dirStep * (t * _DirBlurStrength);
                half3 sPos = tex2D(_MainTex, saturate(uv + off)).rgb;
                half3 sNeg = tex2D(_MainTex, saturate(uv - off)).rgb;
                acc += (sPos + sNeg) * w;
            }
            return half4(acc * 0.380952388, 1.0);
        }
        return tex2D(_MainTex, uv);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass // 0
        {
            Name "BLOOM_EXTRACT"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_bloom_extract
            ENDCG
        }
        Pass // 1
        {
            Name "BLOOM_BLUR_H"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_blur_h
            ENDCG
        }
        Pass // 2
        {
            Name "BLOOM_BLUR_V"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_blur_v
            ENDCG
        }
        Pass // 3
        {
            Name "BLOOM_COMBINE"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_bloom_combine
            ENDCG
        }
        Pass // 4
        {
            Name "DOF_COC_PACK"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_dof_coc_pack
            ENDCG
        }
        Pass // 5
        {
            Name "DOF_BLUR_BG"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_dof_blur_bg
            ENDCG
        }
        Pass // 6
        {
            Name "DOF_BLUR_FG"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_dof_blur_fg
            ENDCG
        }
        Pass // 7
        {
            Name "DOF_APPLY"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_dof_apply
            ENDCG
        }
        Pass // 8
        {
            Name "SAT_BLUR_PREP"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_sat_blur_prep
            ENDCG
        }
        Pass // 9
        {
            Name "COMPOSITE"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_composite
            ENDCG
        }
        Pass // 10
        {
            Name "POST_PROP_FADE"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_post_prop_fade
            ENDCG
        }
        Pass // 11
        {
            Name "DIRECTIONAL_BLUR"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_directional_blur
            ENDCG
        }
    }
    FallBack Off
}
