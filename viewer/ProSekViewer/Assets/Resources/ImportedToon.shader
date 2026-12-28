Shader "ProSek/ImportedToon"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Cutoff ("Cutout", Range(0,1)) = 0
        _Shadows ("Shading", Range(0,1)) = 1
        _StageTint ("Stage light blend", Range(0,1)) = 0.55
        _Flat ("Unlit", Float) = 0
        _ActorAmbient ("Actor light", Color) = (0.5,0.5,0.5,1)
        _PartsAmbientColor ("Parts ambient", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "RenderType"="TransparentCutout" "Queue"="AlphaTest" }
        Cull Off
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST, _Color;
            half4 _ActorAmbient, _PartsAmbientColor, _ProSekCharAmbient;
            float4 _SekaiDirectionalLight;
            half _SekaiAllLightIntensity, _SekaiRenderingReflectionPass;
            float _Cutoff, _Shadows, _StageTint, _Flat;

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normal : TEXCOORD1;
                UNITY_FOG_COORDS(2)
            };

            Varyings vert(appdata_base v)
            {
                Varyings o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                o.normal = UnityObjectToWorldNormal(v.normal);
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
                half4 c = tex2D(_MainTex, i.uv) * _Color;
                if (_Cutoff > 0.001) clip(c.a - _Cutoff);
                float3 light = _SekaiDirectionalLight.xyz;
                if (dot(light, light) < 0.0001) light = _WorldSpaceLightPos0.xyz;
                if (dot(light, light) < 0.0001) light = float3(0.35, 0.25, -0.90);
                half key = smoothstep(-0.12, 0.08, dot(normalize(i.normal), normalize(light)));
                half shadeAmt = _Shadows * (1.0 - _Flat);
                half3 baseRgb = c.rgb * lerp(1.0, 0.86 + 0.14 * key, shadeAmt);

                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half3 ambRgb = dot(actAmb.rgb, half3(1,1,1)) > 0.001 ? actAmb.rgb : half3(0.5, 0.5, 0.5);
                half ambInt = hasActorAmb ? actAmb.a : (actAmb.a > 0.001 ? actAmb.a : 1.0);
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;
                half3 neutralAmb = lerp(half3(0.5, 0.5, 0.5), ambRgb, _StageTint);
                half effInt = lerp(1.0, ambInt * allInt, _StageTint);
                half3 staged = Overlay3(saturate(baseRgb), neutralAmb) * effInt;
                half3 partsScreen = 1.0 - 2.0 * (1.0 - staged) * (1.0 - _PartsAmbientColor.rgb);
                half3 partsMul = staged * _PartsAmbientColor.rgb;
                staged = lerp(staged, saturate(lerp(partsScreen, partsMul, saturate(_PartsAmbientColor.a))), _StageTint);

                half4 outCol = half4(lerp(staged, saturate(c.rgb), _Flat), (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                outCol.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0;
                return outCol;
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
}
