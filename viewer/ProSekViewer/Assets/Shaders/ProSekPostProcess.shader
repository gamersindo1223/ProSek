Shader "ProSek/PostProcess"
{
    // Real-time camera post-processing shader driven by Project Sekai's
    // `live_pv/timeline/{id}/camera` tracks:
    //   - LegacyBloomClip (prefilter + 2-pass separable Gaussian blur)
    //   - LutClip (16x16x16 Texture3D color-grading LUT, whole or split)
    //   - LightOverlayClip (2D directional Soft-Light screen wash, 0.5 = neutral)
    //   - MeshFlareParaClip (up to 3 radial bokeh / light-leak overlays)
    //   - SaturationClip / SaturationBlurClip
    //   - VignetteClip (rounded smooth screen vignette)
    //   - FadeOutClip
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _BloomTex ("Bloom", 2D) = "black" {}
        _LutTex ("3D LUT", 3D) = "" {}
    }

    CGINCLUDE
    #include "UnityCG.cginc"

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    sampler2D _BloomTex;

    // Bloom: x = threshold, y = intensity, z = scatter
    float4 _BloomParams;

    // 3D LUT: x = useLut, y = lutSize (16), z = isWholeLut, w = blendWeight
    float4 _LutParams;
    float4 _LutPosParams; // xy = lutPos, zw = nonLutPos
    sampler3D _LutTex;

    // LightOverlay (Soft-Light, 0.5 = neutral)
    half4 _OverlayBrightColor;
    half4 _OverlayDarkColor;
    float4 _OverlayPositions; // xy = brightPos, zw = darkPos
    half _UseLightOverlay;

    // MeshFlarePara (up to 3 screen bokeh flares)
    float4 _Flare0PosRad; // xy = screenUV, zw = radiusXY
    half4 _Flare0Color;   // rgb = color, a = mode (0 off, 1 add, 2 screen)
    float4 _Flare1PosRad;
    half4 _Flare1Color;
    float4 _Flare2PosRad;
    half4 _Flare2Color;

    // Color grading, vignette, fade
    half _Saturation;
    half4 _VignetteColor;
    float4 _VignetteParams; // x = centerX, y = centerY, z = intensity, w = smoothness
    half _VignetteRoundness;
    half _FadeOut;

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

    half3 SoftLight3(half3 baseCol, half3 blendCol)
    {
        // Standard Soft-Light in sRGB space where blend = 0.5 is exact identity.
        return (1.0 - 2.0 * blendCol) * (baseCol * baseCol) + 2.0 * blendCol * baseCol;
    }

    half3 ApplyFlare(half3 col, float2 uv, float4 posRad, half4 fcol, float aspect)
    {
        if (fcol.a < 0.5) return col;
        float2 d = uv - posRad.xy;
        d.x *= aspect;
        float2 rad = max(float2(0.02, 0.02), posRad.zw);
        float r2 = dot(d / rad, d / rad);
        half mask = pow(saturate(1.0 - r2), 2.2);
        half3 glow = fcol.rgb * mask;
        if (fcol.a > 1.5)
        {
            // Screen-like soft glow
            return 1.0 - saturate(1.0 - col) * saturate(1.0 - glow);
        }
        return col + glow;
    }

    fixed4 frag_prefilter(v2f_pp i) : SV_Target
    {
        float2 d = _MainTex_TexelSize.xy;
        half3 c0 = tex2D(_MainTex, i.uv + float2(-d.x, -d.y)).rgb;
        half3 c1 = tex2D(_MainTex, i.uv + float2( d.x, -d.y)).rgb;
        half3 c2 = tex2D(_MainTex, i.uv + float2(-d.x,  d.y)).rgb;
        half3 c3 = tex2D(_MainTex, i.uv + float2( d.x,  d.y)).rgb;
        half3 c = (c0 + c1 + c2 + c3) * 0.25;
        half br = max(c.r, max(c.g, c.b));
        half knee = _BloomParams.x * 0.5 + 0.0001;
        half soft = clamp(br - _BloomParams.x + knee, 0.0, 2.0 * knee);
        soft = (soft * soft) / (4.0 * knee);
        half contrib = max(soft, br - _BloomParams.x) / max(br, 0.0001);
        return fixed4(c * saturate(contrib), 1.0);
    }

    half3 Blur9(float2 uv, float2 stepUv)
    {
        half3 sum = tex2D(_MainTex, uv).rgb * 0.227027;
        sum += tex2D(_MainTex, uv + stepUv * 1.384615).rgb * 0.316216;
        sum += tex2D(_MainTex, uv - stepUv * 1.384615).rgb * 0.316216;
        sum += tex2D(_MainTex, uv + stepUv * 3.230769).rgb * 0.070270;
        sum += tex2D(_MainTex, uv - stepUv * 3.230769).rgb * 0.070270;
        return sum;
    }

    fixed4 frag_blur_h(v2f_pp i) : SV_Target
    {
        float2 stepUv = float2(_MainTex_TexelSize.x * _BloomParams.z, 0.0);
        return fixed4(Blur9(i.uv, stepUv), 1.0);
    }

    fixed4 frag_blur_v(v2f_pp i) : SV_Target
    {
        float2 stepUv = float2(0.0, _MainTex_TexelSize.y * _BloomParams.z);
        return fixed4(Blur9(i.uv, stepUv), 1.0);
    }

    fixed4 frag_composite(v2f_pp i) : SV_Target
    {
        half3 col = tex2D(_MainTex, i.uv).rgb;

        // 1. Dreamy Bloom
        if (_BloomParams.y > 0.0005)
        {
            half3 bloom = tex2D(_BloomTex, i.uv).rgb;
            col += bloom * _BloomParams.y;
        }

        // Convert Linear -> sRGB for Sekai's sRGB-authored LUT, LightOverlay, and Vignette
        half3 srgb = LinearToGammaSpace(saturate(col));

        // 2. 16x16x16 3D Color-Grading LUT (LutClip)
        if (_LutParams.x > 0.5)
        {
            float lutN = max(2.0, _LutParams.y);
            float scale = (lutN - 1.0) / lutN;
            float offset = 0.5 / lutN;
            half3 lutSrgb = tex3D(_LutTex, srgb * scale + offset).rgb;
            half w = _LutParams.w;
            if (_LutParams.z < 0.5)
            {
                float2 axis = _LutPosParams.xy - _LutPosParams.zw;
                float denom = max(0.0001, dot(axis, axis));
                half grad = saturate(dot(i.uv - _LutPosParams.zw, axis) / denom);
                w *= grad;
            }
            srgb = lerp(srgb, lutSrgb, saturate(w));
        }

        // 3. LightOverlay 2D directional Soft-Light gradient
        if (_UseLightOverlay > 0.5)
        {
            float2 bPos = _OverlayPositions.xy;
            float2 dPos = _OverlayPositions.zw;
            float2 axis = bPos - dPos;
            float denom = dot(axis, axis);
            half t = denom > 0.0001 ? saturate(dot(i.uv - dPos, axis) / denom) : i.uv.y;
            half3 ov = lerp(_OverlayDarkColor.rgb, _OverlayBrightColor.rgb, t);
            srgb = SoftLight3(saturate(srgb), saturate(ov));
        }

        // 4. MeshFlarePara soft bokeh / light-leak overlays
        float aspect = _MainTex_TexelSize.z / max(1.0, _MainTex_TexelSize.w);
        srgb = ApplyFlare(srgb, i.uv, _Flare0PosRad, _Flare0Color, aspect);
        srgb = ApplyFlare(srgb, i.uv, _Flare1PosRad, _Flare1Color, aspect);
        srgb = ApplyFlare(srgb, i.uv, _Flare2PosRad, _Flare2Color, aspect);

        // 5. Saturation
        half luma = dot(srgb, half3(0.2126, 0.7152, 0.0722));
        srgb = max(half3(0,0,0), lerp(half3(luma, luma, luma), srgb, _Saturation));

        // 6. Vignette
        if (_VignetteParams.z > 0.001)
        {
            float2 d = abs(i.uv - _VignetteParams.xy) * (_VignetteParams.z * 2.6);
            d.x *= lerp(1.0, aspect, _VignetteRoundness);
            float smoothness = max(0.02, _VignetteParams.w * 2.0);
            float vfactor = pow(saturate(1.0 - dot(d, d)), smoothness);
            srgb = lerp(_VignetteColor.rgb * srgb, srgb, vfactor);
        }

        // 7. FadeOut
        srgb *= saturate(1.0 - _FadeOut);

        half3 outLin = GammaToLinearSpace(saturate(srgb));
        return fixed4(outLin, 1.0);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass { Name "BLOOM_PREFILTER" CGPROGRAM #pragma vertex vert_pp #pragma fragment frag_prefilter ENDCG }
        Pass { Name "BLOOM_BLUR_H"    CGPROGRAM #pragma vertex vert_pp #pragma fragment frag_blur_h    ENDCG }
        Pass { Name "BLOOM_BLUR_V"    CGPROGRAM #pragma vertex vert_pp #pragma fragment frag_blur_v    ENDCG }
        Pass { Name "COMPOSITE"       CGPROGRAM #pragma vertex vert_pp #pragma fragment frag_composite ENDCG }
    }
    FallBack Off
}
