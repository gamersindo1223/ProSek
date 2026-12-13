Shader "ProSek/Stage"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _UseTint ("Use _Color Tint", Float) = 0
        _LightMapTex ("Light Map", 2D) = "gray" {}
        _HasLightMap ("Has Light Map", Float) = 0
        _ColorTex ("Color Map", 2D) = "white" {}
        _HasColorTex ("Has Color Map", Float) = 0
        _SubTex ("Sub / Monitor Texture", 2D) = "black" {}
        _HasSubTex ("Has Sub Tex", Float) = 0
        _EmissionColor ("Emission", Color) = (0,0,0,0)
        _EmissionTex ("Emission Map", 2D) = "white" {}
        _Intensity ("Emission / Brightness Intensity", Float) = 1
        _SelfLit ("Self-Illuminated (Brightness Shader)", Float) = 0
        _Unlit ("Unlit (CameraProp / Default Texture)", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.5
        _Mode ("Mode (0 opaque, 1 cutout)", Float) = 0
        _Cull ("Cull Mode (0 Off, 1 Front, 2 Back)", Float) = 2
        _VertexColor ("Use Vertex Colour", Float) = 1
        _UseUv2 ("Mesh Has UV2 Channel", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        ZWrite On
        Cull [_Cull]

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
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
            sampler2D _SubTex;
            half _HasSubTex;
            sampler2D _EmissionTex;
            fixed4 _Color;
            half _UseTint;
            fixed4 _EmissionColor;
            half _Intensity;
            half _SelfLit;
            half _Unlit;
            half _Cutoff;
            half _Mode;
            half _VertexColor;
            half _UseUv2;

            // Global stage ambient: rgb = SekaiAmbientLight.ambientColor (0.5 = neutral), a = intensity
            half4 _SekaiAmbientColor;
            half _SekaiGlowIntensity;
            half _SekaiAllLightIntensity;
            fixed4 _Ambient;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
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

            // Exact GLSL equation from Sekai/Live/Stage/LightMap & LightMap-Cutout:
            // u_xlat0 = albedo * vertexColor * lightMap (0.25 = 0.5 * 0.5 midpoint);
            // Overlay blend with _SekaiAmbientLightColor (0.5 = identity), then * _SekaiLightIntensity.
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

            half4 frag (v2f i) : SV_Target
            {
                half4 tex = tex2D(_MainTex, i.uv);
                if (_Mode > 0.5)
                {
                    clip(tex.a * (_UseTint > 0.5 ? _Color.a : 1.0) - _Cutoff);
                }

                half4 albedo = tex * lerp(half4(1,1,1,1), _Color, _UseTint);
                albedo *= lerp(half4(1,1,1,1), i.color, _VertexColor);

                if (_HasColorTex > 0.5)
                {
                    albedo.rgb *= tex2D(_ColorTex, i.uvCol).rgb;
                }

                if (_HasSubTex > 0.5)
                {
                    half3 subCol = tex2D(_SubTex, i.uv).rgb;
                    albedo.rgb = max(albedo.rgb, subCol * 0.85) + subCol * 0.15;
                }

                if (_Unlit > 0.5)
                {
                    albedo.rgb += tex2D(_EmissionTex, i.uv).rgb * _EmissionColor.rgb * _Intensity;
                    albedo.a = 0.0;
                    return albedo;
                }

                bool hasSekaiAmb = dot(_SekaiAmbientColor.rgb, half3(1,1,1)) > 0.001 || _SekaiAmbientColor.a > 0.001;
                half3 ambCol = hasSekaiAmb ? _SekaiAmbientColor.rgb : half3(0.5, 0.5, 0.5);
                half ambInt = hasSekaiAmb ? _SekaiAmbientColor.a : 1.0;
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;
                half glowInt = hasSekaiAmb ? _SekaiGlowIntensity : 1.0;

                if (_SelfLit > 0.5)
                {
                    if (_HasLightMap > 0.5)
                    {
                        albedo.rgb *= tex2D(_LightMapTex, i.uvLm).rgb;
                    }
                    // Exact Sekai/Live/Brightness/*: 1.0x in SV_Target0 and 0.5 * _Intensity in bloom SV_Target2 (encoded in .a)
                    albedo.rgb *= glowInt * allInt;
                }
                else if (_HasLightMap > 0.5)
                {
                    half3 lm = tex2D(_LightMapTex, i.uvLm).rgb;
                    albedo.rgb = ApplySekaiStageOverlay(albedo.rgb * lm, ambCol, ambInt * allInt);
                }
                else
                {
                    albedo.rgb = ApplySekaiStageOverlay(albedo.rgb * 0.5, ambCol, ambInt * allInt);
                }

                half3 emis = tex2D(_EmissionTex, i.uv).rgb * _EmissionColor.rgb * _Intensity;
                albedo.rgb += emis;
                half bloomLuma = (_SelfLit > 0.5)
                    ? (dot(max(albedo.rgb, 0.0), half3(0.299, 0.587, 0.114)) * max(0.0, _Intensity) * 0.5)
                    : dot(max(emis, 0.0), half3(0.299, 0.587, 0.114));

                UNITY_APPLY_FOG(i.fogCoord, albedo);
                albedo.a = saturate(bloomLuma);
                return albedo;
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull [_Cull]
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert_sc
            #pragma fragment frag_sc
            #pragma multi_compile_shadowcaster
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            half _UseTint;
            half _Cutoff;
            half _Mode;

            struct appdata_sc
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f_sc
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD1;
            };

            v2f_sc vert_sc(appdata_sc v)
            {
                v2f_sc o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            float4 frag_sc(v2f_sc i) : SV_Target
            {
                if (_Mode > 0.5)
                {
                    fixed4 tex = tex2D(_MainTex, i.uv);
                    clip(tex.a * (_UseTint > 0.5 ? _Color.a : 1.0) - _Cutoff);
                }
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    FallBack Off
}
