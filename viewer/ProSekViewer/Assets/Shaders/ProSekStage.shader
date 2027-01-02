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
        _HasEmissionBlend ("Has Inverse-Light Emission Blend", Float) = 0
        _LightIntensityMin ("Emission Light Min", Float) = 0
        _LightIntensityMax ("Emission Light Max", Float) = 1
        _Intensity ("Emission / Brightness Intensity", Float) = 1
        _SelfLit ("Self-Illuminated (Brightness Shader)", Float) = 0
        _Unlit ("Unlit (CameraProp / Default Texture)", Float) = 0
        _IsSphereMap ("SphereMap Matcap Mode", Float) = 0
        _IsPenlight ("Penlight / Psylium Mode", Float) = 0
        _HasReflection ("Has Planar / Water Reflection", Float) = 0
        _ReflectionMode ("Reflection Mode (0 Floor, 1 Water)", Float) = 0
        _Smoothness ("Reflection Smoothness", Float) = 0.35
        _NoiseTex ("Water Noise Texture", 2D) = "bump" {}
        _DistortionPower ("Water Distortion Power", Float) = 0.05
        _MoveSpeedX ("Water Scroll Speed X", Float) = 0
        _MoveSpeedY ("Water Scroll Speed Y", Float) = 0
        _WaterBrightness ("Water Ripple Brightness", Float) = 0.5
        _LightDir ("Water Ripple Light Dir", Vector) = (0, 1, 0, 0)
        _UsePolarUV ("Water Polar UV", Float) = 0
        _CenterPos ("Water Polar Center", Vector) = (0.5, 0.5, 0, 0)
        _RadialScale ("Water Polar Radial Scale", Float) = 1
        _RadialSpreadSpeed ("Water Polar Spread Speed", Float) = 0
        _RotationSpeed ("Water Polar Rotation Speed", Float) = 0
        _WaterSurfaceTime ("Water Surface Time", Float) = 0
        [HideInInspector] _StageSpecular ("Timeline specular", Float) = 0
        [HideInInspector] _DistortionDistance ("Water Distortion Range", Float) = 0
        [HideInInspector] _NormalNoiseSize ("Secondary Normal Size", Vector) = (1,1,0,0)
        [HideInInspector] _NormalPower ("Normal Strength", Float) = 1
        [HideInInspector] _UseSecondaryNormal ("Secondary Normal", Float) = 0
        [HideInInspector] _PolarCenterMaskSize ("Center Mask", Float) = 0
        [HideInInspector] _PolarCenterMaskFade ("Center Mask Falloff", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.5
        _Mode ("Mode (0 opaque, 1 cutout)", Float) = 0
        _Cull ("Cull Mode (0 Off, 1 Front, 2 Back)", Float) = 2
        _VertexColor ("Use Vertex Colour", Float) = 1
        _UseUv2 ("Mesh Has UV2 Channel", Float) = 0
        _UseUv3 ("Mesh Has UV3 Channel", Float) = 0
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
            #pragma target 3.0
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
            float4 _SubTex_ST;
            half _HasSubTex;
            sampler2D _EmissionTex;
            half _HasEmissionBlend;
            half _LightIntensityMin;
            half _LightIntensityMax;
            fixed4 _Color;
            half _UseTint;
            fixed4 _EmissionColor;
            half _Intensity;
            half _SelfLit;
            half _Unlit;
            half _IsSphereMap;
            half _IsPenlight;
            half _HasReflection;
            half _ReflectionMode;
            half _Smoothness;
            sampler2D _NoiseTex;
            float4 _NoiseTex_ST;
            half _DistortionPower;
            half _MoveSpeedX;
            half _MoveSpeedY;
            half _WaterBrightness;
            float4 _LightDir;
            half _UsePolarUV;
            float4 _CenterPos;
            half _RadialScale;
            half _RadialSpreadSpeed;
            half _RotationSpeed;
            float _WaterSurfaceTime;
            half _StageSpecular, _NormalPower, _UseSecondaryNormal;
            float _DistortionDistance, _PolarCenterMaskSize, _PolarCenterMaskFade;
            float4 _NormalNoiseSize;
            float3 _SekaiDirectionalLight;
            half _Cutoff;
            half _Mode;
            half _VertexColor;
            half _UseUv2;
            half _UseUv3;

            // Global stage ambient + planar reflection + elapsed MV time
            half4 _SekaiAmbientColor;
            half _SekaiGlowIntensity;
            half _SekaiAllLightIntensity;
            fixed4 _Ambient;
            float _PerformanceElapsedTime;
            sampler2D _SekaiPlanarReflectionTex;
            half _SekaiPlanarReflectionActive;
            half _SekaiRenderingReflectionPass;
            half4 _SekaiCharReflectionBlendColor;
            half _SekaiCharReflectionBlendMode;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                float2 uv3 : TEXCOORD2;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 uvLm : TEXCOORD1;
                float2 uvCol : TEXCOORD2;
                float2 uvSub : TEXCOORD4;
                float4 screenPos : TEXCOORD5;
                float3 worldNormal : TEXCOORD6;
                float3 toCamera : TEXCOORD7;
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
                if (_IsSphereMap > 0.5)
                {
                    // Exact Sekai/Live/Brightness/SphereMap matcap UV from view-space normal
                    float3 worldNrm = UnityObjectToWorldNormal(v.normal);
                    float3 viewNrm = normalize(mul((float3x3)UNITY_MATRIX_V, worldNrm));
                    o.uv = viewNrm.xy * 0.5 + 0.5;
                }
                else
                {
                    o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                }
                float2 baseUv2 = (_UseUv2 > 0.5) ? v.uv2 : v.uv;
                float2 baseUv3 = (_UseUv3 > 0.5) ? v.uv3 : baseUv2;
                o.uvLm = TRANSFORM_TEX(baseUv2, _LightMapTex);
                o.uvCol = TRANSFORM_TEX(baseUv2, _ColorTex);
                o.uvSub = TRANSFORM_TEX(baseUv3, _SubTex);
                o.screenPos = ComputeScreenPos(o.pos);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.toCamera = WorldSpaceViewDir(v.vertex);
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

                // Exact Sekai/Live/Brightness/Penlight & FixedPenlight & Psylium color lookup
                if (_IsPenlight > 0.5)
                {
                    half4 penCol = _HasColorTex > 0.5
                        ? tex2D(_ColorTex, float2(0.0, i.color.r * 4.0))
                        : i.color;
                    half4 outCol = lerp(penCol, tex, tex.a);
                    bool hasAmbP = dot(_SekaiAmbientColor.rgb, half3(1,1,1)) > 0.001 || _SekaiAmbientColor.a > 0.001;
                    half glowP = hasAmbP ? _SekaiGlowIntensity : 1.0;
                    half allP = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;
                    outCol.rgb *= glowP * allP;
                    UNITY_APPLY_FOG(i.fogCoord, outCol);
                    half pBloom = dot(max(outCol.rgb, 0.0), half3(0.299, 0.587, 0.114)) * max(0.0, _Intensity) * 0.5;
                    return half4(outCol.rgb, saturate(pBloom));
                }

                half4 albedo = tex * lerp(half4(1,1,1,1), _Color, _UseTint);
                albedo *= lerp(half4(1,1,1,1), i.color, _VertexColor);

                if (_HasColorTex > 0.5)
                {
                    albedo.rgb *= tex2D(_ColorTex, i.uvCol).rgb;
                }

                if (_HasSubTex > 0.5 && _HasReflection < 0.5)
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

                // Exact Sekai/Live/Stage/LightMap-Emission: inverse light-intensity glow when stage dims
                half3 emis = tex2D(_EmissionTex, i.uv).rgb * _EmissionColor.rgb * _Intensity;
                if (_HasEmissionBlend > 0.5)
                {
                    half range = max(0.0001, _LightIntensityMax - _LightIntensityMin);
                    half tLight = saturate((ambInt * allInt - _LightIntensityMin) / range);
                    half3 invEmis = tex2D(_EmissionTex, i.uv).rgb * (1.0 - tLight);
                    emis += invEmis;
                }
                albedo.rgb += emis;

                // The authored LightMap specular window is per renderer, not a global keyword.
                if (_StageSpecular > 0.0 && dot(_SekaiDirectionalLight, _SekaiDirectionalLight) > 0.0)
                {
                    float3 n = normalize(i.worldNormal);
                    float3 r = reflect(_SekaiDirectionalLight, n);
                    half spec = pow(saturate(dot(r, normalize(i.toCamera))), exp2(1 + 10 * _Smoothness));
                    albedo.rgb += _StageSpecular * spec * saturate(dot(n, -_SekaiDirectionalLight)) * ambInt * allInt;
                }

                // Exact Sekai/Live/Stage/LightMap-Reflection (Mirror Floor Mode 0 & Water Surface Mode 1)
                if (_HasReflection > 0.5 && _SekaiPlanarReflectionActive > 0.5)
                {
                    float2 reflUv = i.screenPos.xy / max(0.0001, i.screenPos.w);
                    half rippleLight = 1.0;
                    if (_ReflectionMode >= 0.5)
                    {
                        float tWater = (_WaterSurfaceTime > 0.0001) ? _WaterSurfaceTime : _PerformanceElapsedTime;
                        float2 nUv = i.uv;
                        if (_UsePolarUV > 0.5)
                        {
                            float2 delta = i.uv - _CenterPos.xy;
                            float r = length(delta) * max(0.01, _RadialScale) - tWater * _RadialSpreadSpeed;
                            float ang = atan2(delta.y, delta.x) * 0.15915494 + tWater * _RotationSpeed;
                            nUv = float2(ang, r);
                        }
                        else
                        {
                            nUv = i.uv * _NoiseTex_ST.xy + _NoiseTex_ST.zw + float2(_MoveSpeedX, _MoveSpeedY) * tWater;
                        }
                        half3 nSample = tex2D(_NoiseTex, nUv).xyz * 2.0 - 1.0;
                        if (_UseSecondaryNormal > 0.5)
                        {
                            float2 normalUv = i.uv * _NormalNoiseSize.xy - float2(_MoveSpeedX, _MoveSpeedY) * tWater;
                            nSample.xy += tex2D(_NoiseTex, normalUv).xy * 2.0 - 1.0;
                        }
                        nSample.xy *= _NormalPower;
                        float mask = _DistortionDistance > 0 ? saturate(1 - length(i.toCamera) / max(0.001, _DistortionDistance)) : 1;
                        if (_UsePolarUV > 0.5 && _PolarCenterMaskSize > 0)
                        {
                            mask *= smoothstep(_PolarCenterMaskSize, _PolarCenterMaskSize + max(0.0001, _PolarCenterMaskFade), length(i.uv - _CenterPos.xy));
                        }
                        reflUv = saturate(reflUv + nSample.xy * (_DistortionPower * 0.25 * mask));
                        float3 lDir = normalize(_LightDir.xyz + float3(0.0, 0.0001, 0.0));
                        rippleLight = saturate(dot(normalize(nSample), lDir) * 0.5 + 0.5 + _WaterBrightness);
                    }

                    half4 reflSample = tex2D(_SekaiPlanarReflectionTex, saturate(reflUv));
                    half3 reflRgb = reflSample.rgb;
                    // CharacterReflectionColorBlendTrack modulation (0=None, 1=Multiply, 2=Add, 3=Lerp/Override)
                    if (_SekaiCharReflectionBlendMode > 2.5)
                    {
                        reflRgb = lerp(reflRgb, _SekaiCharReflectionBlendColor.rgb, _SekaiCharReflectionBlendColor.a);
                    }
                    else if (_SekaiCharReflectionBlendMode > 1.5)
                    {
                        reflRgb = saturate(reflRgb + _SekaiCharReflectionBlendColor.rgb * _SekaiCharReflectionBlendColor.a);
                    }
                    else if (_SekaiCharReflectionBlendMode > 0.5)
                    {
                        reflRgb *= lerp(half3(1.0, 1.0, 1.0), _SekaiCharReflectionBlendColor.rgb, _SekaiCharReflectionBlendColor.a);
                    }

                    half subMask = (_HasSubTex > 0.5) ? tex2D(_SubTex, i.uvSub).a : 0.45;
                    half reflW = (_ReflectionMode >= 0.5)
                        ? saturate(_Smoothness * subMask * reflSample.a)
                        : saturate(subMask * reflSample.a * 0.55);
                    albedo.rgb = saturate(lerp(albedo.rgb, reflRgb, reflW) * rippleLight);
                }

                half bloomLuma = (_SelfLit > 0.5)
                    ? (dot(max(albedo.rgb, 0.0), half3(0.299, 0.587, 0.114)) * max(0.0, _Intensity) * 0.5)
                    : dot(max(emis, 0.0), half3(0.299, 0.587, 0.114));

                UNITY_APPLY_FOG(i.fogCoord, albedo);
                albedo.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : saturate(bloomLuma);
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
