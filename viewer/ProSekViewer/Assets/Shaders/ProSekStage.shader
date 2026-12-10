Shader "ProSek/Stage"
{
    // Substitute for the game's `Sekai/Live/Stage/*`, `Sekai/Live/Brightness/*`,
    // and `Sekai/SekaiRP/*` opaque/cutout shaders.
    //
    // Supports baked lightmaps (decoded for Linear colour space), `_ColorTex`
    // colour-map tinting (`ColorMap` / `ColorMap-Add`), `_SubTex` LED dot-matrix
    // overlays (`Brightness/Monitor`), self-illuminated `Brightness/*` strips,
    // and directional KeyLight + hemisphere shading so non-lightmapped trusses,
    // props, and 3D Sekai areas have crisp depth and respond to Cam/Light.
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _LightMapTex ("Light Map", 2D) = "white" {}
        _HasLightMap ("Has Light Map", Float) = 0
        _ColorTex ("Color Map", 2D) = "white" {}
        _HasColorTex ("Has Color Map", Float) = 0
        _SubTex ("Sub / Monitor Texture", 2D) = "black" {}
        _HasSubTex ("Has Sub Tex", Float) = 0
        _EmissionColor ("Emission", Color) = (0,0,0,0)
        _EmissionTex ("Emission Map", 2D) = "white" {}
        _Intensity ("Emission / Brightness Intensity", Float) = 1
        _SelfLit ("Self-Illuminated (Brightness Shader)", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.5
        _Mode ("Mode (0 opaque, 1 cutout, 2 blend)", Float) = 0
        _VertexColor ("Use Vertex Colour", Float) = 1
    }

    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        ZWrite On
        Cull Back

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _LightMapTex;
            half _HasLightMap;
            sampler2D _ColorTex;
            half _HasColorTex;
            sampler2D _SubTex;
            half _HasSubTex;
            sampler2D _EmissionTex;
            fixed4 _Color;
            fixed4 _EmissionColor;
            half _Intensity;
            half _SelfLit;
            half _Cutoff;
            half _Mode;
            half _VertexColor;

            // Global, set from script: the song's ambient colour from its light
            // timeline, so stage brightness and mood follow the live.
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
                float2 uv2 : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                UNITY_FOG_COORDS(3)
                fixed4 color : COLOR;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.uv2 = v.uv2;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.color = v.color;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 albedo = tex2D(_MainTex, i.uv) * _Color;
                // Stage meshes tint through vertex colour; character meshes carry
                // shading masks there instead, which would colour the model wrongly.
                albedo *= lerp(fixed4(1,1,1,1), i.color, _VertexColor);

                // Optional _ColorTex tint (Sekai/Live/Stage/ColorMap & ColorMap-Add)
                if (_HasColorTex > 0.5)
                {
                    float2 colorUv = dot(i.uv2, i.uv2) > 0.0001 ? i.uv2 : i.uv;
                    half3 colorMap = tex2D(_ColorTex, colorUv).rgb;
                    albedo.rgb *= lerp(half3(1,1,1), colorMap * 2.0, 0.85);
                }

                // Optional _SubTex LED dot-matrix / monitor overlay (Brightness/Monitor)
                if (_HasSubTex > 0.5)
                {
                    half3 subCol = tex2D(_SubTex, i.uv).rgb;
                    albedo.rgb = max(albedo.rgb, subCol * 0.72) + subCol * 0.18;
                }

                // Directional + hemisphere lighting so un-lightmapped geometry (trusses,
                // stage props, 3D Sekai areas) shows 3D form and responds to Cam/Light.
                float3 L = _WorldSpaceLightPos0.xyz;
                L = (dot(L, L) < 0.0001) ? normalize(float3(0.4, 0.75, 0.5)) : normalize(L);
                float3 N = normalize(i.worldNormal);
                half halfLambert = dot(N, L) * 0.5 + 0.5;
                half lightMag = max(_LightColor0.r, max(_LightColor0.g, _LightColor0.b));
                half keyGain = lightMag > 0.001 ? lerp(0.70, 1.18, saturate(lightMag * 0.65)) : 1.0;

                if (_SelfLit > 0.5)
                {
                    // Self-illuminated stage strips & monitors (Sekai/Live/Brightness/*)
                    half boost = 1.0 + saturate(_Intensity) * 0.85;
                    if (_HasLightMap > 0.5)
                    {
                        half3 lm = tex2D(_LightMapTex, i.uv2).rgb;
                        // Keep glowing strips bright even in dark lightmap regions
                        albedo.rgb *= lerp(half3(0.55, 0.55, 0.55), saturate(lm * 2.0 + 0.35), 0.5) * boost;
                    }
                    else
                    {
                        albedo.rgb *= boost;
                    }
                }
                else if (_HasLightMap > 0.5)
                {
                    // Baked lightmap (double-LDR style lift for Linear colour space)
                    half3 lightMap = tex2D(_LightMapTex, i.uv2).rgb;
                    half3 lifted = saturate(lightMap * 1.65 + 0.03);
                    half subtleDir = lerp(0.92, 1.08, halfLambert);
                    albedo.rgb *= lifted * subtleDir * lerp(1.0, keyGain, 0.35);
                }
                else
                {
                    half dirShade = lerp(0.66, 1.12, halfLambert);
                    albedo.rgb *= dirShade * keyGain;
                }

                half3 amb = dot(_Ambient.rgb, half3(1,1,1)) > 0.001 ? _Ambient.rgb : half3(1,1,1);
                albedo.rgb *= amb;

                albedo.rgb += tex2D(_EmissionTex, i.uv).rgb * _EmissionColor.rgb * _Intensity;

                if (_Mode > 0.5 && _Mode < 1.5)
                {
                    clip(albedo.a - _Cutoff);
                    albedo.a = 1;
                }
                else if (_Mode > 1.5)
                {
                    clip(albedo.a - 0.001);
                }

                UNITY_APPLY_FOG(i.fogCoord, albedo);
                return albedo;
            }
            ENDCG
        }
    }
    FallBack Off
}
