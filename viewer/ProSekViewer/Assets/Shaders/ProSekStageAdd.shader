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
        _UseUv2 ("Mesh Has UV2 Channel", Float) = 0
        _BloomEmitScale ("Bloom Emit Scale", Float) = 0
        _BloomDstBlend ("Bloom Alpha Dest Blend", Float) = 1
        _ZTest ("ZTest", Float) = 4
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend One One, One [_BloomDstBlend]
        ZWrite Off
        ZTest [_ZTest]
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
            half _UseUv2;
            half _BloomEmitScale;

            half4 _SekaiAmbientColor;
            half _SekaiGlowIntensity;
            half _SekaiAllLightIntensity;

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
                float2 baseUv2 = (_UseUv2 > 0.5) ? v.uv2 : v.uv;
                o.uvCol = TRANSFORM_TEX(baseUv2, _ColorTex);
                o.uvLm = TRANSFORM_TEX(baseUv2, _LightMapTex);
                o.color = v.color;
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                half4 tex = tex2D(_MainTex, i.uv) * lerp(half4(1,1,1,1), _Color, _UseTint);
                tex *= lerp(half4(1,1,1,1), i.color, _VertexColor);

                if (_HasColorTex > 0.5)
                {
                    tex *= tex2D(_ColorTex, i.uvCol);
                }
                if (_HasLightMap > 0.5)
                {
                    tex.rgb *= tex2D(_LightMapTex, i.uvLm).rgb;
                }

                // Premultiplying `addRgb = tex.rgb * a` with `Blend One One, One One` gives exact
                // `dst.rgb + tex.rgb * a` on RGB while accumulating `SV_Target2` bloom luminance in `.a`.
                half a = saturate(tex.a);

                bool hasSekaiAmb = dot(_SekaiAmbientColor.rgb, half3(1,1,1)) > 0.001 || _SekaiAmbientColor.a > 0.001;
                half glowInt = hasSekaiAmb ? _SekaiGlowIntensity : 1.0;
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;
                tex.rgb *= _EmissionColor.rgb * glowInt * allInt;
                half3 addRgb = tex.rgb * a;
                half bloomLuma = dot(max(addRgb, 0.0), half3(0.299, 0.587, 0.114)) * max(0.0, _Intensity) * max(0.0, _BloomEmitScale);
                return half4(addRgb, bloomLuma);
            }
            ENDCG
        }
    }
    FallBack Off
}
