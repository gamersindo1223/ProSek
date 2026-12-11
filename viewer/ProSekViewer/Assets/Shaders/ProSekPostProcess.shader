Shader "ProSek/PostProcess"
{
    // Exact Gamma-space camera post-processing shader matching decompiled
    // `Hidden/Sekai/V2/UberPost`:
    //   1. Bloom (emissive prefilter + 2-pass Gaussian blur, add or screen blend)
    //   2. LightOverlay (aspect-scaled -1..+1 directional Photoshop Overlay, 0.5 = identity)
    //   3. SaturationBlur (soft square-screen diffusion) + Rec.601 Saturation
    //   4. 16x16x16 3D LUT (_FrontLut, whole or directional split, AFTER LightOverlay!)
    //   5. FadeOutBeforeProp / FadeOutBeforePropLerp (-1 = black, 0 = neutral, +1 = white)
    //   6. URP Vignette (exponent = 1 / (smoothness * 5))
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

    // Bloom: x = threshold, y = intensity, z = scatter, w = screenBlend (0 add, 1 screen)
    float4 _BloomParams;

    // 3D LUT: x = useLut, y = lutSize (16), z = isWholeLut, w = blendWeight
    float4 _LutParams;
    float4 _LutPosParams; // xy = lutPos, zw = nonLutPos (-1..+1 aspect coords)
    sampler3D _LutTex;

    // LightOverlay (Photoshop Overlay, 0.5 = exact identity)
    half4 _OverlayBrightColor;
    half4 _OverlayDarkColor;
    float4 _OverlayPositions; // xy = brightPos, zw = darkPos (-1..+1 aspect coords)
    half _UseLightOverlay;

    // SaturationBlur, Saturation, Vignette, FadeOut
    half _SatAlpha;
    half _Saturation;
    half4 _VignetteColor;
    float4 _VignetteParams; // x = centerX, y = centerY, z = intensity, w = smoothness
    half _VignetteRoundness;
    half _FadeOutAdd;
    half _FadeOutLerp;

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

    fixed4 frag_prefilter(v2f_pp i) : SV_Target
    {
        float2 d = _MainTex_TexelSize.xy;
        half3 c0 = tex2D(_MainTex, i.uv + float2(-d.x, -d.y)).rgb;
        half3 c1 = tex2D(_MainTex, i.uv + float2( d.x, -d.y)).rgb;
        half3 c2 = tex2D(_MainTex, i.uv + float2(-d.x,  d.y)).rgb;
        half3 c3 = tex2D(_MainTex, i.uv + float2( d.x,  d.y)).rgb;
        half3 c = (c0 + c1 + c2 + c3) * 0.25;
        half br = max(c.r, max(c.g, c.b));
        half knee = 0.12;
        half soft = clamp(br - _BloomParams.x + knee, 0.0, 2.0 * knee);
        soft = (soft * soft) / (4.0 * knee + 0.0001);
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
        float aspect = _MainTex_TexelSize.z / max(1.0, _MainTex_TexelSize.w);

        // 1. Bloom (UberPost lines 192-197: 3D MeshFlarePara quads have already rendered into _MainTex!)
        half3 bloom = tex2D(_BloomTex, i.uv).rgb;
        if (_BloomParams.y > 0.0005)
        {
            half3 b = bloom * _BloomParams.y;
            col = (_BloomParams.w > 0.5) ? (col + b * saturate(1.0 - col)) : (col + b);
        }
        col = saturate(col);

        // Aspect-scaled screen position matching UberPost lines 39-41:
        // y in [-1..+1], x in [-aspect..+aspect]
        float2 screenPos = float2((i.uv.x * 2.0 - 1.0) * aspect, i.uv.y * 2.0 - 1.0);

        // 2. LightOverlay (UberPost lines 216-233: Photoshop Overlay BEFORE Saturation & LUT!)
        if (_UseLightOverlay > 0.5)
        {
            float2 bPos = _OverlayPositions.xy;
            float2 dPos = _OverlayPositions.zw;
            float2 axis = bPos - dPos;
            float denom = dot(axis, axis);
            half t = denom > 0.0001 ? saturate(dot(screenPos - dPos, axis) / denom) : i.uv.y;
            half3 ov = lerp(_OverlayDarkColor.rgb, _OverlayBrightColor.rgb, t);
            col = Overlay3(saturate(col), saturate(ov));
        }

        // 3. SaturationBlur soft diffusion + Rec.601 Saturation (UberPost lines 250-271)
        if (_SatAlpha > 0.001)
        {
            half3 satTex = bloom * saturate(_BloomParams.y * 3.0);
            half3 satSq = (satTex * satTex) * _SatAlpha;
            half3 colSq = (col * col) * _SatAlpha;
            half3 screenSq = colSq + satSq - colSq * satSq;
            col = max(col, screenSq);
        }
        col = saturate(col);

        half luma = dot(col, half3(0.299, 0.587, 0.114));
        col = saturate(lerp(half3(luma, luma, luma), col, _Saturation));

        // 4. 16x16x16 3D LUT (_FrontLut, UberPost lines 276-285: AFTER LightOverlay & Saturation!)
        if (_LutParams.x > 0.5)
        {
            float lutN = max(2.0, _LutParams.y);
            float scale = (lutN - 1.0) / lutN;
            float offset = 0.5 / lutN;
            half3 lutCol = tex3D(_LutTex, saturate(col) * scale + offset).rgb;
            half w = _LutParams.w;
            if (_LutParams.z < 0.5)
            {
                float2 axis = _LutPosParams.xy - _LutPosParams.zw;
                float denom = max(0.0001, dot(axis, axis));
                half grad = saturate(dot(screenPos - _LutPosParams.zw, axis) / denom);
                w *= grad;
            }
            col = lerp(col, lutCol, saturate(w));
        }

        // 5. FadeOut / FadeOutBeforeProp (UberPost lines 292-300: 0 = neutral, -1 = black, +1 = white)
        col = saturate(col + _FadeOutAdd);
        if (_FadeOutLerp >= 0.0)
        {
            col = col + (1.0 - col) * _FadeOutLerp;
        }
        else
        {
            col = col * saturate(1.0 + _FadeOutLerp);
        }

        // 6. URP Vignette (UberPost lines 301-315: Params2.z = intensity * 0.5 -> * 2.0 in shader = intensity;
        //    Params2.w = 1 / (smoothness * 5))
        if (_VignetteParams.z > 0.001)
        {
            float2 d = abs(i.uv - _VignetteParams.xy) * _VignetteParams.z;
            d.x *= lerp(1.0, aspect, _VignetteRoundness);
            float expPow = 1.0 / max(0.05, _VignetteParams.w * 5.0);
            float vfactor = pow(saturate(1.0 - dot(d, d)), expPow);
            col *= lerp(_VignetteColor.rgb, half3(1,1,1), vfactor);
        }

        return fixed4(saturate(col), 1.0);
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            Name "BLOOM_PREFILTER"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_prefilter
            ENDCG
        }
        Pass
        {
            Name "BLOOM_BLUR_H"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_blur_h
            ENDCG
        }
        Pass
        {
            Name "BLOOM_BLUR_V"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_blur_v
            ENDCG
        }
        Pass
        {
            Name "COMPOSITE"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_pp
            #pragma fragment frag_composite
            ENDCG
        }
    }
    FallBack Off
}
