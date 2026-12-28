Shader "ProSek/Uma"
{
    Properties
    {
        _MainTex ("Diffuse", 2D) = "white" {}
        _ToonMap ("Shadow", 2D) = "white" {}
        _TripleMaskMap ("Base mask (R:AO G:Spec B:Clip)", 2D) = "white" {}
        _OptionMaskMap ("Option mask (B:Rim)", 2D) = "black" {}
        _High0Tex ("Eye highlight 0", 2D) = "black" {}
        _High1Tex ("Eye highlight 1", 2D) = "black" {}
        _High2Tex ("Eye highlight 2", 2D) = "black" {}
        _MaskColorTex ("Costume areas", 2D) = "gray" {}
        _MaskColorR1 ("R1", Color) = (1,1,1,1)
        _MaskColorR2 ("R2", Color) = (1,1,1,1)
        _MaskColorG1 ("G1", Color) = (1,1,1,1)
        _MaskColorG2 ("G2", Color) = (1,1,1,1)
        _MaskColorB1 ("B1", Color) = (1,1,1,1)
        _MaskColorB2 ("B2", Color) = (1,1,1,1)
        _MaskToonColorR1 ("Shadow R1", Color) = (1,1,1,1)
        _MaskToonColorR2 ("Shadow R2", Color) = (1,1,1,1)
        _MaskToonColorG1 ("Shadow G1", Color) = (1,1,1,1)
        _MaskToonColorG2 ("Shadow G2", Color) = (1,1,1,1)
        _MaskToonColorB1 ("Shadow B1", Color) = (1,1,1,1)
        _MaskToonColorB2 ("Shadow B2", Color) = (1,1,1,1)
        _CharaColor ("Tint", Color) = (1,1,1,1)
        _ActorAmbient ("Actor light", Color) = (0.5,0.5,0.5,1)
        _PartsAmbientColor ("Parts ambient", Color) = (1,1,1,1)
        _ActorRimDir ("Actor Rim Dir", Vector) = (0,0,0,0)
        _ActorRimColor ("Actor Rim Color", Color) = (1,1,1,0)
        _ActorShadowRimColor ("Actor Shadow Rim Color", Color) = (1,1,1,0)
        _ActorRimFactor ("Actor Rim Factor", Vector) = (5,1,0.2,0.5)
        _ActorOutlineColor ("Actor Outline Color", Color) = (0,0,0,0)
        _UseMask ("Apply costume colors", Float) = 0
        _UseToon ("Apply toon map", Float) = 0
        _UseTripleMask ("Apply triple mask", Float) = 0
        _UseOptionMask ("Apply option mask", Float) = 0
        _IsFace ("Is Face", Float) = 0
        _IsEye ("Is Eye", Float) = 0
        _UseAlpha ("Blend alpha", Float) = 0
        [HideInInspector] _UseTripleAlpha ("Triple mask alpha", Float) = 0
        [HideInInspector] _ZTest ("Depth test", Float) = 4
        _WriteDepth ("Write depth", Float) = 1
        _Cull ("Cull mode", Float) = 2
        _Cutoff ("Alpha cutoff", Range(0,1)) = 0
        _Shadows ("Shading", Range(0,1)) = 1
        _StageTint ("Stage light blend", Range(0,1)) = 0.55
        _OutlineWidth ("Outline width", Float) = 0.0012
        _Flat ("Unlit", Float) = 0
        [HideInInspector] _SrcBlend ("Source blend", Float) = 1
        [HideInInspector] _DstBlend ("Dest blend", Float) = 0
        [HideInInspector] _AlphaSrcBlend ("Alpha source blend", Float) = 1
        [HideInInspector] _AlphaDstBlend ("Alpha dest blend", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "UMA_BASE"
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ZWrite [_WriteDepth]
            ZTest [_ZTest]
            Blend [_SrcBlend] [_DstBlend], [_AlphaSrcBlend] [_AlphaDstBlend]
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex, _ToonMap, _TripleMaskMap, _OptionMaskMap, _MaskColorTex, _High0Tex, _High1Tex, _High2Tex;
            float4 _MainTex_ST, _ToonMap_ST, _TripleMaskMap_ST, _OptionMaskMap_ST, _MaskColorTex_ST, _High0Tex_ST, _High1Tex_ST, _High2Tex_ST;
            half4 _CharaColor, _ActorAmbient, _PartsAmbientColor, _ProSekCharAmbient;
            half4 _ActorRimColor, _ActorShadowRimColor;
            float4 _ActorRimDir, _ActorRimFactor, _SekaiDirectionalLight;
            half4 _MaskColorR1, _MaskColorR2, _MaskColorG1, _MaskColorG2, _MaskColorB1, _MaskColorB2;
            half4 _MaskToonColorR1, _MaskToonColorR2, _MaskToonColorG1, _MaskToonColorG2, _MaskToonColorB1, _MaskToonColorB2;
            half _UseMask, _UseToon, _UseTripleMask, _UseOptionMask, _IsFace, _IsEye, _UseAlpha, _UseTripleAlpha, _Cutoff, _Shadows, _StageTint, _Flat;
            half _SekaiAllLightIntensity, _SekaiRenderingReflectionPass;

            struct Varying
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 normal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            Varying vert(appdata_base v)
            {
                Varying o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half3 tint(half3 amount, half4 r, half4 g, half4 b)
            {
                return lerp(1, r.rgb, amount.r) * lerp(1, g.rgb, amount.g) * lerp(1, b.rgb, amount.b);
            }

            half3 Overlay3(half3 baseCol, half3 blendCol)
            {
                half3 lo = 2.0 * baseCol * blendCol;
                half3 hi = 1.0 - 2.0 * (1.0 - baseCol) * (1.0 - blendCol);
                return lerp(lo, hi, step(0.5, baseCol));
            }

            half4 frag(Varying i) : SV_Target
            {
                half4 color = tex2D(_MainTex, TRANSFORM_TEX(i.uv, _MainTex));
                half3 triple = tex2D(_TripleMaskMap, TRANSFORM_TEX(i.uv, _TripleMaskMap)).rgb;
                if (_UseTripleAlpha > 0.5)
                {
                    // Gallop AlphaNolineToon/TSER, fragment instructions 0-7.
                    clip(triple.b - _Cutoff);
                    if (_Cutoff < 1.0) color.a *= (triple.b - _Cutoff) / (1.0 - _Cutoff);
                }
                else if (_Cutoff > 0.001) clip(color.a - _Cutoff);
                if (_UseTripleMask > 0.5 && _UseAlpha < 0.5 && _IsFace < 0.5 && _IsEye < 0.5 && triple.b < 0.5) clip(-1);
                half3 shade = tex2D(_ToonMap, TRANSFORM_TEX(i.uv, _ToonMap)).rgb;
                half3 mask = tex2D(_MaskColorTex, TRANSFORM_TEX(i.uv, _MaskColorTex)).rgb;
                half3 low = saturate((0.49 - mask) / 0.49) * _UseMask;
                half3 high = saturate((mask - 0.51) / 0.49) * _UseMask;
                color.rgb *= tint(low, _MaskColorR1, _MaskColorG1, _MaskColorB1) * tint(high, _MaskColorR2, _MaskColorG2, _MaskColorB2);
                shade *= tint(low, _MaskToonColorR1, _MaskToonColorG1, _MaskToonColorB1) * tint(high, _MaskToonColorR2, _MaskToonColorG2, _MaskToonColorB2);

                half3 n = normalize(i.normal);
                float3 V = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                float3 dir = _SekaiDirectionalLight.xyz;
                half3 lightDir = dot(dir, dir) > 0.0001
                    ? normalize(dir)
                    : (length(_WorldSpaceLightPos0.xyz) > 0.001 ? normalize(_WorldSpaceLightPos0.xyz) : normalize(half3(0.35, 0.65, 0.68)));
                half ndl = dot(n, lightDir) * 0.5 + 0.5;
                if (_UseTripleMask > 0.5 && _IsEye < 0.5) ndl *= saturate(triple.r * 2.0);
                half shadow = _IsEye > 0.5 ? 0.0 : (1.0 - smoothstep(_IsFace > 0.5 ? 0.30 : 0.44, _IsFace > 0.5 ? 0.54 : 0.52, ndl));
                half3 lit = lerp(color.rgb, shade, shadow * _UseToon * _Shadows * (1.0 - _Flat));

                // Uma specular (triple.g) & authored rim mask (option.b) from UmaShaderBase
                if (_Flat < 0.5 && _IsFace < 0.5 && _IsEye < 0.5)
                {
                    half facing = saturate(dot(n, V));
                    if (_UseTripleMask > 0.5)
                        lit *= 1.0 + saturate(triple.g * 1.4 * saturate(facing - 0.55));
                    if (_UseOptionMask > 0.5)
                    {
                        half ctrlB = tex2D(_OptionMaskMap, TRANSFORM_TEX(i.uv, _OptionMaskMap)).b;
                        half rim = pow(saturate(1.0 - facing), 3.0) * ctrlB * 0.35;
                        lit += color.rgb * rim;
                    }
                }

                // Eye highlights
                lit += tex2D(_High0Tex, TRANSFORM_TEX(i.uv, _High0Tex)).rgb;
                lit += tex2D(_High1Tex, TRANSFORM_TEX(i.uv, _High1Tex)).rgb;
                lit += tex2D(_High2Tex, TRANSFORM_TEX(i.uv, _High2Tex)).rgb;
                lit *= _CharaColor.rgb;

                // Stage directional Fresnel rim light
                if (_Flat < 0.5 && _UseAlpha < 0.5 && _IsEye < 0.5 && _ActorRimDir.w > 0.5)
                {
                    float3 R = dot(_ActorRimDir.xyz, _ActorRimDir.xyz) > 1e-6 ? normalize(_ActorRimDir.xyz) : float3(0.0, 1.0, 0.0);
                    half ndotv = max(dot(n, V), 0.0);
                    half ndotr = dot(n, R);
                    half fres = pow(max(0.0, 1.0 - ndotv), max(1.5, 10.0 - _ActorRimFactor.x));
                    half rimMask = smoothstep(0.18, 0.58, fres) * saturate(0.35 + 0.65 * max(-ndotr, 0.0));
                    half3 rimRgb = lerp(_ActorRimColor.rgb * _ActorRimColor.a, _ActorShadowRimColor.rgb * _ActorShadowRimColor.a, saturate(0.5 + 0.5 * ndotr));
                    lit += rimRgb * (rimMask * 0.28 * _StageTint);
                }

                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half3 ambRgb = dot(actAmb.rgb, half3(1,1,1)) > 0.001 ? actAmb.rgb : half3(0.5, 0.5, 0.5);
                half ambInt = hasActorAmb ? actAmb.a : (actAmb.a > 0.001 ? actAmb.a : 1.0);
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;

                half3 neutralAmb = lerp(half3(0.5, 0.5, 0.5), ambRgb, _StageTint);
                half effInt = lerp(1.0, ambInt * allInt, _StageTint);
                half3 staged = Overlay3(saturate(lit), neutralAmb) * effInt;
                half3 partsScreen = 1.0 - 2.0 * (1.0 - staged) * (1.0 - _PartsAmbientColor.rgb);
                half3 partsMul = staged * _PartsAmbientColor.rgb;
                staged = lerp(staged, saturate(lerp(partsScreen, partsMul, saturate(_PartsAmbientColor.a))), _StageTint);
                lit = lerp(staged, saturate(lit), _Flat);

                half4 outCol = half4(lit, _UseAlpha > 0.5 ? saturate(color.a) : 1.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                if (_UseAlpha < 0.5)
                    outCol.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0;
                return outCol;
            }
            ENDCG
        }

        Pass
        {
            Name "UMA_OUTLINE"
            Cull Front
            ZWrite On
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vertOutline
            #pragma fragment fragOutline
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex, _ToonMap, _TripleMaskMap;
            float4 _MainTex_ST, _ToonMap_ST, _TripleMaskMap_ST;
            half _OutlineWidth, _UseAlpha, _UseTripleMask, _UseToon, _IsEye, _IsFace, _StageTint;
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
                if (_OutlineWidth <= 0.00001 || _UseAlpha > 0.5 || _IsEye > 0.5)
                {
                    o.pos = float4(0, 0, 0, 0);
                    o.uv = 0;
                    UNITY_TRANSFER_FOG(o, o.pos);
                    return o;
                }
                // Uma Musume encodes per-vertex outline thickness in v.color.r (0 on mouth interior, teeth, nostrils, inner seams).
                // Never collapse individual vertices to (0,0,0,0) — zero extrusion keeps them flush behind front faces with no stretched spikes.
                float vertMask = saturate(v.color.r);
                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                float3 rawNrm = UnityObjectToWorldNormal(v.normal);
                float nLen = length(rawNrm);
                float3 worldNrm = nLen > 1e-5 ? rawNrm / nLen : float3(0.0, 0.0, 0.0);
                float dist = length(_WorldSpaceCameraPos.xyz - worldPos);
                float scale = clamp(dist * 0.30, 0.45, 1.5);
                float w = _OutlineWidth * vertMask * (_IsFace > 0.5 ? 0.65 : 1.0) * scale;
                o.pos = UnityWorldToClipPos(worldPos + worldNrm * w);
                o.uv = v.texcoord.xy;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 fragOutline(v2f_o i) : SV_Target
            {
                if (_UseTripleMask > 0.5 && _IsFace < 0.5)
                    clip(tex2D(_TripleMaskMap, TRANSFORM_TEX(i.uv, _TripleMaskMap)).b - 0.5);
                half3 baseCol = _UseToon > 0.5
                    ? tex2D(_ToonMap, TRANSFORM_TEX(i.uv, _ToonMap)).rgb
                    : tex2D(_MainTex, TRANSFORM_TEX(i.uv, _MainTex)).rgb;
                half3 ink = baseCol * half3(0.36, 0.28, 0.30);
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
