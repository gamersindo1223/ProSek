Shader "ProSek/GMDL"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _EmissionMap ("glTF emission (sRGB)", 2D) = "white" {}
        _EmissionFactor ("glTF emission (linear RGB)", Vector) = (0,0,0,0)
        _BackColor ("Back tint", Color) = (1,1,1,1)
        _ShadowColor ("Shade", Color) = (0.86,0.82,0.88,1)
        _LightMap ("Packed light data", 2D) = "gray" {}
        _LightMode ("ZZZ body / face / GI face", Float) = 0
        _FaceSdf ("Face SDF", 2D) = "white" {}
        _EyeMask ("Unshaded areas", 2D) = "black" {}
        _Ramp ("Shade ramp", 2D) = "white" {}
        _Bands ("Material ID bands", Float) = 0
        _GenshinRamp ("Genshin ramp mode", Float) = 0
        _UseLightMapAO ("Use light map AO", Float) = 0
        _UseVertexAO ("Use vertex color AO", Float) = 0
        _RampRow ("Ramp row", Float) = 0.5
        _RampOffset ("Ramp offset", Float) = 0
        _RampStrength ("Ramp strength", Range(0,1)) = 0
        _Threshold ("Shadow threshold", Float) = 0.5
        _Width ("Shadow softness", Float) = 0.04
        _Shadows ("Shading", Range(0,1)) = 1
        _ViewUV ("Matcap", Float) = 0
        _Intensity ("Intensity", Float) = 1
        _Cutoff ("Cutout", Range(0,1)) = 0
        _Opacity ("Opacity", Float) = 1
        _Flat ("Unlit", Float) = 0
        [HideInInspector] _Portrait ("Portrait cutout", Float) = 0
        _StageTint ("Stage light blend", Range(0,1)) = 0.55
        _OutlineWidth ("Outline width", Float) = 0.0012
        _IsFace ("Is Face", Float) = 0
        _FaceHeadRight ("Face head right", Vector) = (1,0,0,0)
        _FaceHeadForward ("Face head forward", Vector) = (0,0,1,0)
        _ActorAmbient ("Actor light", Color) = (0.5,0.5,0.5,1)
        _PartsAmbientColor ("Parts ambient", Color) = (1,1,1,1)
        _ActorRimDir ("Actor Rim Dir", Vector) = (0,0,0,0)
        _ActorRimColor ("Actor Rim Color", Color) = (1,1,1,0)
        _ActorShadowRimColor ("Actor Shadow Rim Color", Color) = (1,1,1,0)
        _ActorRimFactor ("Actor Rim Factor", Vector) = (5,1,0.2,0.5)
        _ActorRimShadowSharpness ("Actor Rim Sharpness", Float) = 0.5
        _ActorOutlineColor ("Actor Outline Color", Color) = (0,0,0,0)
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [HideInInspector] _ColorMask ("Color mask", Float) = 15
        [HideInInspector] _ZWrite ("Depth write", Float) = 1
        [HideInInspector] _SrcBlend ("Source blend", Float) = 1
        [HideInInspector] _DstBlend ("Destination blend", Float) = 0
        [HideInInspector] _AlphaSrcBlend ("Alpha source blend", Float) = 1
        [HideInInspector] _AlphaDstBlend ("Alpha dest blend", Float) = 0
        [HideInInspector] _Transparent ("Transparent", Float) = 0
        [HideInInspector] _Modulate ("Modulate", Float) = 0
        [HideInInspector] _ShadowOverlay ("Shadow overlay", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "GMDL_BASE"
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ColorMask [_ColorMask]
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend], [_AlphaSrcBlend] [_AlphaDstBlend]
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex, _LightMap, _FaceSdf, _EyeMask, _Ramp, _EmissionMap;
            float4 _EmissionFactor;
            float4 _Color, _BackColor, _ShadowColor, _Ramp_TexelSize;
            float _LightMode, _Bands, _GenshinRamp, _UseLightMapAO, _UseVertexAO, _RampRow, _RampOffset, _RampStrength;
            float _Threshold, _Width, _Shadows, _ViewUV, _Intensity;
            float _Cutoff, _Opacity, _Transparent, _Modulate, _ShadowOverlay, _Flat, _StageTint, _IsFace, _Portrait;
            float4 _FaceHeadRight, _FaceHeadForward;
            half4 _ActorAmbient, _PartsAmbientColor, _ProSekCharAmbient;
            float4 _ActorRimDir, _ActorRimFactor, _SekaiDirectionalLight;
            half4 _ActorRimColor, _ActorShadowRimColor;
            half _ActorRimShadowSharpness, _SekaiAllLightIntensity, _SekaiRenderingReflectionPass;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float4 tangent : TEXCOORD2;
                float3 worldPos : TEXCOORD3;
                float occlusion : TEXCOORD4;
                UNITY_FOG_COORDS(5)
            };

            Varyings vert(appdata_full v)
            {
                Varyings o;
                o.position = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.tangent = float4(UnityObjectToWorldDir(v.tangent.xyz), v.tangent.w * unity_WorldTransformParams.w);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.occlusion = v.color.r;
                UNITY_TRANSFER_FOG(o, o.position);
                return o;
            }

            half3 Overlay3(half3 baseCol, half3 blendCol)
            {
                half3 lo = 2.0 * baseCol * blendCol;
                half3 hi = 1.0 - 2.0 * (1.0 - baseCol) * (1.0 - blendCol);
                return lerp(lo, hi, step(0.5, baseCol));
            }

            half3 StageTintColor(half3 rgb, half3 ambRgb, half ambInt, half allInt, half amount)
            {
                // Preserve clean source colors at StageTint=0, blend smoothly into Sekai's 0.5-neutral Overlay at StageTint=1.
                half3 neutralAmb = lerp(half3(0.5, 0.5, 0.5), ambRgb, amount);
                half effInt = lerp(1.0, ambInt * allInt, amount);
                half3 staged = Overlay3(saturate(rgb), neutralAmb) * effInt;
                half3 partsScreen = 1.0 - 2.0 * (1.0 - staged) * (1.0 - _PartsAmbientColor.rgb);
                half3 partsMul = staged * _PartsAmbientColor.rgb;
                half3 parted = saturate(lerp(partsScreen, partsMul, saturate(_PartsAmbientColor.a)));
                return lerp(staged, parted, amount);
            }

            // Genshin _PackedShadowRampTex (256x20): top 10 rows (V = 0.55..0.95) are day ramps in 5 material pairs.
            // Band order verified against Nahida/Furina/Shougun: 0->0.95, 1->0.55, 2->0.65, 3->0.75, 4(skin)->0.85.
            float GenshinRampRow(float id)
            {
                if (id < 0.15) return 0.95;
                if (id >= 0.85) return 0.85;
                if (id >= 0.60) return 0.75;
                if (id >= 0.40) return 0.65;
                return 0.55;
            }

            float4 frag(Varyings i, float facing : VFACE) : SV_Target
            {
                float3 n = normalize(i.normal);
                float2 uv = _ViewUV > 0 ? mul((float3x3)UNITY_MATRIX_V, n).xy * 0.5 + 0.5 : i.uv;
                float4 albedo = tex2D(_MainTex, uv) * _Color;
                float coverage = saturate(albedo.a * _Opacity);
                clip(coverage - _Cutoff);
                float3 rgb = albedo.rgb * _Intensity;
                if (facing < 0) rgb *= _BackColor.rgb;
                float shadows = _Shadows * (1 - _Flat);
                if (_Modulate > 0) return float4(lerp(1, rgb, coverage * shadows), 0);
                if (_ShadowOverlay > 0) coverage *= shadows;

                float3 light = _SekaiDirectionalLight.xyz;
                if (dot(light, light) < 0.0001) light = _WorldSpaceLightPos0.xyz;
                if (dot(light, light) < 0.0001) light = float3(0.35, 0.45, -0.82);
                light = normalize(light);

                float4 packedLight = tex2D(_LightMap, i.uv);
                if (_LightMode == 1)
                {
                    float2 xy = packedLight.rg * 2 - 1;
                    float3 t = i.tangent.xyz;
                    float3 b = cross(n, t) * i.tangent.w;
                    n = normalize(t * xy.x + b * xy.y + n * sqrt(saturate(1 - dot(xy, xy))));
                }
                float h = saturate(0.5 + 0.5 * dot(n, light) * (facing < 0 ? -1 : 1));
                float row = _RampRow;
                if (_GenshinRamp > 0.5)
                {
                    if (_UseLightMapAO > 0.5)
                    {
                        float ao = packedLight.g * (_UseVertexAO > 0.5 ? i.occlusion : 1);
                        h = ao < 0.05 ? 0 : (ao > 0.95 ? 1 : saturate(h * ao * 2));
                    }
                    row = GenshinRampRow(packedLight.a);
                }
                else if (_Bands > 0)
                {
                    h *= 2 * packedLight.g * i.occlusion;
                    row = (min(floor(packedLight.a * _Bands), _Bands - 1) + 0.5) / _Bands;
                }
                float width = max(max(_Width, _IsFace > 0.5 ? 0.14 : 0.025), fwidth(h) * 0.5);
                float lit = smoothstep(_Threshold - width, _Threshold + width, h);
                float giFaceSkinMask = 1;
                if (_LightMode > 1.5)
                {
                    float3 localLight = _FaceHeadForward.w > 0.5
                        ? float3(dot(light, normalize(_FaceHeadRight.xyz)), 0.0, dot(light, normalize(_FaceHeadForward.xyz)))
                        : mul((float3x3)unity_WorldToObject, light);
                    float2 faceUV = i.uv;
                    if (localLight.x < 0) faceUV.x = 1 - faceUV.x;
                    float angle = 0.5 - 0.5 * localLight.z / max(length(localLight.xz), 0.001);
                    if (_LightMode > 2.5)
                    {
                        // Genshin face SDF: _LightMap.r is 1 on skin, 0 on eyes/brows/mouth.
                        // Both Gen-1 _FaceMapTex (R==A) and Gen-2 _FaceSdfMap (L in R, R in A) map via 0.5*(r+a).
                        giFaceSkinMask = packedLight.r;
                        float4 sdf = tex2D(_FaceSdf, faceUV);
                        float edge = 0.5 * (sdf.r + sdf.a);
                        lit = 1 - smoothstep(edge - 0.03, edge + 0.03, angle);
                    }
                    else
                    {
                        float edge = tex2D(_LightMap, faceUV).r;
                        lit = 1 - smoothstep(edge, edge + 2 * width, angle);
                    }
                }
                float3 shade = _ShadowColor.rgb;
                if (_RampStrength > 0)
                {
                    float u = (_Bands > 0 || _GenshinRamp > 0.5) ? h / max(_Threshold, 0.001) : lit + _RampOffset;
                    float inset = _Ramp_TexelSize.x * 0.5;
                    float3 ramp = tex2Dlod(_Ramp, float4(clamp(u, inset, 1 - inset), row, 0, 0)).rgb;
                    shade = _GenshinRamp > 0.5 ? lerp(shade, ramp, _RampStrength) : shade * lerp(1, ramp, _RampStrength);
                }
                // Keep anime skin/face shading soft and natural instead of harsh dark patches on curved cheeks.
                if (_IsFace > 0.5 && _LightMode < 1.5)
                {
                    shade = lerp(half3(0.92, 0.85, 0.84), max(shade, half3(0.76, 0.67, 0.67)), 0.5);
                }
                float mask = (1 - tex2D(_EyeMask, i.uv).r) * giFaceSkinMask;
                float shadeAmt = (1 - lit) * mask * shadows * (1 - _ShadowOverlay) * (_IsFace > 0.5 && _LightMode < 1.5 ? 0.45 : 0.88);
                rgb *= lerp(1, shade, shadeAmt);

                // Stage directional Fresnel rim light (subtle, integrates with ProSek stage spotlights)
                if (_Flat < 0.5 && _Transparent <= 0 && _ActorRimDir.w > 0.5)
                {
                    float3 V = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                    float3 R = dot(_ActorRimDir.xyz, _ActorRimDir.xyz) > 1e-6 ? normalize(_ActorRimDir.xyz) : float3(0.0, 1.0, 0.0);
                    half ndotv = max(dot(n, V), 0.0);
                    half ndotr = dot(n, R);
                    half rimExp = max(1.2, 10.0 - _ActorRimFactor.x);
                    half fres = pow(max(0.0, 1.0 - ndotv), rimExp);
                    half rimMask = smoothstep(0.15, 0.55, fres) * saturate(0.35 + 0.65 * max(-ndotr, 0.0));
                    half3 rimRgb = lerp(_ActorRimColor.rgb * _ActorRimColor.a, _ActorShadowRimColor.rgb * _ActorShadowRimColor.a, saturate(0.5 + 0.5 * ndotr));
                    rgb += rimRgb * (rimMask * 0.28 * _StageTint);
                }

                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half3 ambRgb = dot(actAmb.rgb, half3(1,1,1)) > 0.001 ? actAmb.rgb : half3(0.5, 0.5, 0.5);
                half ambInt = hasActorAmb ? actAmb.a : (actAmb.a > 0.001 ? actAmb.a : 1.0);
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;
                half3 staged = StageTintColor(rgb, ambRgb, ambInt, allInt, _StageTint);
                rgb = lerp(staged, saturate(rgb), _Flat);

                // glTF emission is additive radiance, not surface tint. It bypasses
                // ramp/shadow/stage lighting but shares coverage, fog and blending.
                if (any(_EmissionFactor.rgb > 0))
                {
                    float3 e = tex2D(_EmissionMap, i.uv).rgb;
                    #if defined(UNITY_COLORSPACE_GAMMA)
                        e = float3(GammaToLinearSpaceExact(e.r), GammaToLinearSpaceExact(e.g), GammaToLinearSpaceExact(e.b));
                        rgb = float3(GammaToLinearSpaceExact(rgb.r), GammaToLinearSpaceExact(rgb.g), GammaToLinearSpaceExact(rgb.b));
                    #endif
                    rgb += e * _EmissionFactor.rgb;
                    #if defined(UNITY_COLORSPACE_GAMMA)
                        rgb = float3(LinearToGammaSpaceExact(rgb.r), LinearToGammaSpaceExact(rgb.g), LinearToGammaSpaceExact(rgb.b));
                    #endif
                }
                float alpha = _Transparent > 0 ? coverage : 1;
                float4 outCol = float4(rgb * alpha, alpha);
                // Portrait PNGs need coverage alpha, not the stage's reflection mask.
                if (_Portrait > 0.5) return outCol;
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                if (_Transparent <= 0)
                    outCol.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0;
                return outCol;
            }
            ENDCG
        }

        // Crisp anime ink outline matching ProSekCharacterToon (disabled on transparent/cutout/stencil/unlit passes)
        Pass
        {
            Name "GMDL_OUTLINE"
            Cull Front
            ZWrite On
            ColorMask [_ColorMask]
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vertOutline
            #pragma fragment fragOutline
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _Color;
            float _OutlineWidth, _Transparent, _Modulate, _Cutoff, _ZWrite, _StageTint;
            half4 _ActorAmbient, _ActorOutlineColor, _ProSekCharAmbient;
            half _SekaiAllLightIntensity, _SekaiRenderingReflectionPass;

            struct v2f_o
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
            };

            v2f_o vertOutline(appdata_full v)
            {
                v2f_o o;
                if (_OutlineWidth <= 0.00001 || _Transparent > 0.5 || _Modulate > 0.5 || _Cutoff > 0.01 || _ZWrite < 0.5)
                {
                    o.pos = float4(0, 0, 0, 0);
                    o.uv = 0;
                    UNITY_TRANSFER_FOG(o, o.pos);
                    return o;
                }
                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                float3 rawNrm = UnityObjectToWorldNormal(v.normal);
                float nLen = length(rawNrm);
                float3 worldNrm = nLen > 1e-5 ? rawNrm / nLen : float3(0.0, 0.0, 0.0);
                float dist = length(_WorldSpaceCameraPos.xyz - worldPos);
                float scale = clamp(dist * 0.32, 0.45, 1.6);
                o.pos = UnityWorldToClipPos(worldPos + worldNrm * (_OutlineWidth * scale));
                o.uv = v.texcoord.xy;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 fragOutline(v2f_o i) : SV_Target
            {
                half3 baseCol = tex2D(_MainTex, i.uv).rgb * _Color.rgb;
                half3 ink = baseCol * half3(0.32, 0.27, 0.30);
                if (_ActorOutlineColor.a > 0.001)
                    ink = lerp(ink, _ActorOutlineColor.rgb, saturate(_ActorOutlineColor.a * _StageTint));
                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half ambInt = lerp(1.0, (hasActorAmb ? actAmb.a : (actAmb.a > 0.001 ? actAmb.a : 1.0)) *
                    (_SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0), _StageTint);
                half4 outCol = half4(saturate(ink * ambInt), (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                outCol.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0;
                return outCol;
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
}
