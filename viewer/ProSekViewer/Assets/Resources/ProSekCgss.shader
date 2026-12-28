Shader "ProSek/Cgss"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _ControlMap ("Specular / Environment / Rim", 2D) = "black" {}
        _HasControlMap ("Has Control Map", Float) = 0
        _SpecTex ("Highlight", 2D) = "white" {}
        _HasSpecTex ("Has Specular Map", Float) = 0
        _EnvTex ("Environment", 2D) = "gray" {}
        _GlobalEnvTex ("Global Environment", 2D) = "gray" {}
        _HasEnvTex ("Has Environment Map", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
        _CharaColor ("Chara Color", Color) = (1,1,1,1)
        _Cutoff ("Cutoff", Range(0,1)) = 0
        _IsRich ("Is Rich", Float) = 1
        _UseTangentNormal ("Use Tangent Shading Normal", Float) = 1
        _SpecPower ("Specular power", Float) = 32
        _SpecRate ("Specular", Float) = 1
        _RimRate ("Rim", Float) = 1
        _RimPower ("Rim power", Float) = 3
        _RimNormalAdjust ("Rim normal adjust", Float) = 0
        _RimShadow ("Rim shadow", Float) = 0
        _DefaultRimMask ("Default rim mask", Float) = 0
        _EnvRate ("Environment", Float) = 0.5
        _EnvBias ("Environment bias", Float) = 1.5
        _OutlineWidth ("Outline width", Float) = 1
        _Shadows ("Shading", Range(0,1)) = 1
        _StageTint ("Stage light blend", Range(0,1)) = 0.55
        _Flat ("Unlit", Float) = 0
        _ActorAmbient ("Actor light", Color) = (0.5,0.5,0.5,1)
        _PartsAmbientColor ("Parts ambient", Color) = (1,1,1,1)
        _ActorOutlineColor ("Actor outline", Color) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "CGSS_BASE"
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex, _ControlMap, _SpecTex, _EnvTex, _GlobalEnvTex;
            float4 _MainTex_ST;
            half _HasControlMap, _HasSpecTex, _HasEnvTex, _IsRich, _UseTangentNormal;
            half _Cutoff, _SpecPower, _SpecRate, _RimRate, _RimPower, _RimNormalAdjust, _RimShadow, _DefaultRimMask, _EnvRate, _EnvBias, _Shadows, _StageTint, _Flat;
            half4 _Color, _CharaColor, _ActorAmbient, _PartsAmbientColor, _ProSekCharAmbient;
            float4 _SekaiDirectionalLight;
            half _SekaiAllLightIntensity, _SekaiRenderingReflectionPass;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float4 tangent : TANGENT;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float2 viewNormalXY : TEXCOORD2;
                UNITY_FOG_COORDS(3)
            };

            Varyings vert(appdata v)
            {
                Varyings o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                float tanLenSq = dot(v.tangent.xyz, v.tangent.xyz);
                float3 objN = (_UseTangentNormal > 0.5 && tanLenSq > 0.01) ? v.tangent.xyz : v.normal;
                float3 worldN = mul((float3x3)unity_ObjectToWorld, objN);
                float wLen = length(worldN);
                worldN = wLen > 1e-4 ? (worldN / wLen) : float3(0, 0, 1);
                o.normal = worldN;
                o.viewNormalXY = mul((float3x3)UNITY_MATRIX_V, worldN).xy;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half3 Overlay3(half3 baseCol, half3 blendCol)
            {
                half3 lo = 2.0 * baseCol * blendCol;
                half3 hi = 1.0 - 2.0 * (1.0 - baseCol) * (1.0 - blendCol);
                return lerp(lo, hi, step(0.5, baseCol));
            }

            half4 frag(Varyings i) : SV_Target
            {
                half4 base = tex2D(_MainTex, i.uv) * _Color;
                if (_Cutoff > 0.001) clip(base.a - _Cutoff);
                half3 color = base.rgb * _CharaColor.rgb;

                if (_IsRich > 0.5 && _Flat < 0.5 && _Shadows > 0.01)
                {
                    half3 ctrl = _HasControlMap > 0.5 ? tex2D(_ControlMap, i.uv).rgb : half3(0, 0, _DefaultRimMask);
                    half3 spec = tex2D(_SpecTex, i.uv).rgb;
                    float3 n = normalize(i.normal);
                    float3 viewAxis = normalize(UNITY_MATRIX_V[2].xyz);
                    float ndv = saturate(dot(viewAxis, n));
                    float3 light = _SekaiDirectionalLight.xyz;
                    if (dot(light, light) < 0.0001) light = float3(0.35, 0.25, -0.90);
                    float3 adjN = normalize(n + viewAxis * _RimNormalAdjust);
                    half ndl = max(dot(normalize(light), adjN), 0.0);

                    float2 envUv = saturate(i.viewNormalXY * 0.5 + 0.5);
                    half3 env = tex2D(_GlobalEnvTex, envUv).rgb;
                    half envWeight = _HasEnvTex > 0.5 ? saturate(ctrl.g * _EnvRate) : 0;
                    half3 rich = lerp(color, color * env * _EnvBias, envWeight);
                    rich = lerp(rich, spec, saturate(ctrl.r * _SpecRate * pow(max(ndl, 1e-5), max(1.0, _SpecPower))));
                    float rimFactor = pow(max(1.0 - ndv, 0.0), max(1.0, _RimPower + 1.0)) * _RimRate * ctrl.b;
                    rich += spec * rimFactor * saturate(ndl + _RimShadow);
                    color = lerp(color, rich, _Shadows);
                }

                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half3 ambRgb = dot(actAmb.rgb, half3(1,1,1)) > 0.001 ? actAmb.rgb : half3(0.5, 0.5, 0.5);
                half ambInt = hasActorAmb ? actAmb.a : (actAmb.a > 0.001 ? actAmb.a : 1.0);
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;

                half3 neutralAmb = lerp(half3(0.5, 0.5, 0.5), ambRgb, _StageTint);
                half effInt = lerp(1.0, ambInt * allInt, _StageTint);
                half3 staged = Overlay3(saturate(color), neutralAmb) * effInt;
                half3 partsScreen = 1.0 - 2.0 * (1.0 - staged) * (1.0 - _PartsAmbientColor.rgb);
                half3 partsMul = staged * _PartsAmbientColor.rgb;
                staged = lerp(staged, saturate(lerp(partsScreen, partsMul, saturate(_PartsAmbientColor.a))), _StageTint);
                color = lerp(staged, saturate(color), _Flat);

                half4 outCol = half4(saturate(color), (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                outCol.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0;
                return outCol;
            }
            ENDCG
        }

        // Exact CGSS Hidden/CharaOutline ink pass (using CGSS vertex color R crease weight + G Z-offset)
        Pass
        {
            Name "CGSS_OUTLINE"
            Cull Front
            ZWrite On
            ZTest Less
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vertOutline
            #pragma fragment fragOutline
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half4 _Color, _CharaColor, _ActorAmbient, _ActorOutlineColor, _ProSekCharAmbient;
            half _Cutoff, _OutlineWidth, _StageTint, _SekaiAllLightIntensity, _SekaiRenderingReflectionPass;

            struct appdata_o
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f_o
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
            };

            v2f_o vertOutline(appdata_o v)
            {
                v2f_o o;
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                float weight = v.color.r * _OutlineWidth;
                if (weight <= 0.001)
                {
                    o.pos = float4(0, 0, -2, 1);
                    UNITY_TRANSFER_FOG(o, o.pos);
                    return o;
                }
                float3 viewNormal = mul((float3x3)UNITY_MATRIX_IT_MV, v.normal);
                float2 projNormal = mul(UNITY_MATRIX_P, float4(viewNormal.xy, 0.0, 0.0)).xy;
                float4 clipPos = UnityObjectToClipPos(v.vertex);
                clipPos.xy += projNormal * (weight * 0.0022);
                #if defined(UNITY_REVERSED_Z)
                clipPos.z -= 0.0012 * (1.0 - v.color.g * 0.7);
                #else
                clipPos.z += 0.0012 * (1.0 - v.color.g * 0.7);
                #endif
                o.pos = clipPos;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 fragOutline(v2f_o i) : SV_Target
            {
                half4 sampleTex = tex2D(_MainTex, i.uv) * _Color;
                if (_Cutoff > 0.001) clip(sampleTex.a - _Cutoff);
                half3 ink = sampleTex.rgb * (_CharaColor.rgb * 0.58);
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
