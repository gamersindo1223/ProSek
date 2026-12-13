Shader "ProSek/StageTransparent"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _UseTint ("Use _Color Tint", Float) = 1
        _LightMapTex ("Light Map", 2D) = "gray" {}
        _HasLightMap ("Has Light Map", Float) = 0
        _ColorTex ("Color Map", 2D) = "white" {}
        _HasColorTex ("Has Color Map", Float) = 0
        _EmissionColor ("Emission", Color) = (0,0,0,0)
        _EmissionTex ("Emission Map", 2D) = "white" {}
        _Intensity ("Emission Intensity", Float) = 1
        _SelfLit ("Self-Illuminated (Brightness Shader)", Float) = 0
        _Unlit ("Unlit (Skip Stage Overlay)", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.001
        _Cull ("Cull Mode (0 Off, 1 Front, 2 Back)", Float) = 0
        _BlendSrc ("Blend Src", Float) = 5
        _BlendDst ("Blend Dst", Float) = 10
        _BloomSrcBlend ("Bloom Alpha Src Blend", Float) = 0
        _ZTest ("ZTest", Float) = 4
        _VertexColor ("Use Vertex Colour", Float) = 1
        _UseUv2 ("Mesh Has UV2 Channel", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend [_BlendSrc] [_BlendDst], [_BloomSrcBlend] OneMinusSrcAlpha
        ZWrite Off
        ZTest [_ZTest]
        Cull [_Cull]

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _LightMapTex;
            float4 _LightMapTex_ST;
            half _HasLightMap;
            sampler2D _ColorTex;
            float4 _ColorTex_ST;
            half _HasColorTex;
            sampler2D _EmissionTex;
            fixed4 _Color;
            half _UseTint;
            fixed4 _EmissionColor;
            half _Intensity;
            half _SelfLit;
            half _Unlit;
            half _Cutoff;
            half _VertexColor;
            half _UseUv2;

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
                float2 uvLm : TEXCOORD1;
                float2 uvCol : TEXCOORD2;
                UNITY_FOG_COORDS(3)
                fixed4 color : COLOR;
            };

            half3 ApplySekaiStageOverlay(half3 x0, half3 ambCol, half ambInt)
            {
                half3 lo = 4.0 * x0 * ambCol;
                half3 hi = 1.0 - (2.0 - 4.0 * x0) * (1.0 - ambCol);
                half3 res;
                res.r = (x0.r >= 0.25) ? hi.r : lo.r;
                res.g = (x0.g >= 0.25) ? hi.g : lo.g;
                res.b = (x0.b >= 0.25) ? hi.b : lo.b;
                return saturate(res * ambInt);
            }

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                float2 baseUv2 = (_UseUv2 > 0.5) ? v.uv2 : v.uv;
                o.uvLm = TRANSFORM_TEX(baseUv2, _LightMapTex);
                o.uvCol = TRANSFORM_TEX(baseUv2, _ColorTex);
                o.color = v.color;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 albedo = tex2D(_MainTex, i.uv) * lerp(fixed4(1,1,1,1), _Color, _UseTint);
                albedo *= lerp(fixed4(1,1,1,1), i.color, _VertexColor);

                if (_HasColorTex > 0.5)
                {
                    albedo *= tex2D(_ColorTex, i.uvCol);
                }

                bool hasSekaiAmb = dot(_SekaiAmbientColor.rgb, half3(1,1,1)) > 0.001 || _SekaiAmbientColor.a > 0.001;
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;
                if (_SelfLit > 0.5)
                {
                    if (_HasLightMap > 0.5)
                    {
                        albedo.rgb *= tex2D(_LightMapTex, i.uvLm).rgb;
                    }
                    half glowInt = hasSekaiAmb ? _SekaiGlowIntensity : 1.0;
                    albedo.rgb *= glowInt * allInt;
                }
                else if (_Unlit < 0.5)
                {
                    half3 ambCol = hasSekaiAmb ? _SekaiAmbientColor.rgb : half3(0.5, 0.5, 0.5);
                    half ambInt = (hasSekaiAmb ? _SekaiAmbientColor.a : 1.0) * allInt;

                    if (_HasLightMap > 0.5)
                    {
                        half3 lm = tex2D(_LightMapTex, i.uvLm).rgb;
                        albedo.rgb = ApplySekaiStageOverlay(albedo.rgb * lm, ambCol, ambInt);
                    }
                    else
                    {
                        albedo.rgb = ApplySekaiStageOverlay(albedo.rgb * 0.5, ambCol, ambInt);
                    }
                }

                albedo.rgb += tex2D(_EmissionTex, i.uv).rgb * _EmissionColor.rgb * _Intensity;

                if (_Cutoff > 0.0001)
                {
                    clip(albedo.a - _Cutoff);
                }
                UNITY_APPLY_FOG(i.fogCoord, albedo);
                return albedo;
            }
            ENDCG
        }
    }
    FallBack Off
}
