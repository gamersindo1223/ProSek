Shader "ProSek/StageAdd"
{
    // Exact Gamma-space companion for `Sekai/Live/Brightness/ColorMap-Add`,
    // `Sekai/Live/Brightness/Add`, `Sekai/Live/Stage/ColorMap`, `Sekai/Live/Particle/*` (BlendDst=1),
    // and additive glow/spotlight planes.
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _UseTint ("Use _Color Tint", Float) = 0
        _ColorTex ("Color Map", 2D) = "white" {}
        _HasColorTex ("Has Color Map", Float) = 0
        _LightMapTex ("Light Map", 2D) = "gray" {}
        _HasLightMap ("Has Light Map", Float) = 0
        _EmissionColor ("Emission", Color) = (1,1,1,1)
        _Intensity ("Intensity", Float) = 1
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.0
        _VertexColor ("Use Vertex Colour", Float) = 1
        _AlphaFromLuma ("Alpha From Luma", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha One
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ColorTex;
            float4 _ColorTex_ST;
            half _HasColorTex;
            sampler2D _LightMapTex;
            float4 _LightMapTex_ST;
            half _HasLightMap;
            fixed4 _Color;
            half _UseTint;
            fixed4 _EmissionColor;
            half _Intensity;
            half _Cutoff;
            half _VertexColor;
            half _AlphaFromLuma;

            half _SekaiGlowIntensity;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 uvCol : TEXCOORD1;
                float2 uvLm : TEXCOORD2;
                fixed4 color : COLOR;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                float2 baseUv2 = dot(v.uv2, v.uv2) > 0.000001 ? v.uv2 : v.uv;
                o.uvCol = TRANSFORM_TEX(baseUv2, _ColorTex);
                o.uvLm = TRANSFORM_TEX(baseUv2, _LightMapTex);
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv) * lerp(fixed4(1,1,1,1), _Color, _UseTint);
                tex *= lerp(fixed4(1,1,1,1), i.color, _VertexColor);

                if (_HasColorTex > 0.5)
                {
                    tex *= tex2D(_ColorTex, i.uvCol);
                }
                if (_HasLightMap > 0.5)
                {
                    tex.rgb *= tex2D(_LightMapTex, i.uvLm).rgb * 2.0;
                }

                // In `Blend SrcAlpha One`, `dst + tex.rgb * tex.a` handles BOTH RGB-on-black
                // sprites (tex.rgb=0 on black surround, tex.a=1) AND white+alpha radial/gradient
                // planes (c_white_28, c_shade, cir_add_00, particles) while preserving animated _Color.a!
                half a = saturate(tex.a);

                half glowInt = _SekaiGlowIntensity > 0.001 ? _SekaiGlowIntensity : 1.0;
                // Decompiled Sekai/Live/Brightness/*-Add outputs 1.0x to SV_Target0 and 0.5*_Intensity to bloom SV_Target2.
                half bloomLift = 1.0 + max(0.0, _Intensity) * 0.25;
                tex.rgb *= _EmissionColor.rgb * bloomLift * glowInt;
                return fixed4(tex.rgb, a);
            }
            ENDCG
        }
    }
    FallBack Off
}
