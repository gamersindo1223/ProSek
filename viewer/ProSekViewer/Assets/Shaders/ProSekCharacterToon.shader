Shader "ProSek/CharacterToon"
{
    // Exact Gamma-space anime cel-shader matching decompiled `Hidden/Sekai/Live/Character/Toon`:
    //   - `_MainTex`, `_ShadowTex` * `_SekaiShadowColor`, `_ValueTex` (z*2-1 shadow bias)
    //   - Fresnel rim light modulated by vertexColor.g / rimMask BEFORE character ambient
    //   - Per-actor `_ActorAmbient` (rgb = ambientColor 0.5-neutral Overlay, a = intensity)
    //   - Per-actor `_PartsAmbientColor` (a = blendMode: 0 -> 1 - 2*(1-col)*(1-rgb), 1 -> col * rgb)
    //   - Inverted-hull colored outline
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _ShadowTex ("Shadow Albedo", 2D) = "gray" {}
        _HasShadowTex ("Has Shadow Tex", Float) = 0
        _ValueTex ("Value Mask", 2D) = "gray" {}
        _HasValueTex ("Has Value Tex", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
        _ActorAmbient ("Actor Ambient (rgb=color, a=intensity)", Color) = (0.5,0.5,0.5,1)
        _PartsAmbientColor ("Parts Ambient (rgb=color, a=blendMode)", Color) = (1,1,1,1)
        _InstanceRimColor ("Instance Rim", Color) = (1,1,1,0)
        _SpecularPower ("Specular Power", Float) = 3.2
        _RimThreshold ("Rim Threshold", Float) = 0.2
        _RimColor ("Rim Color", Color) = (1,1,1,0.42)
        _OutlineColor ("Outline Color", Color) = (0.14,0.10,0.16,1)
        _OutlineWidth ("Outline Width", Float) = 0.0014
        _IsFace ("Is Face (Soft Shading)", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.05
        _Mode ("Mode (0 opaque, 1 cutout)", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }

        Pass
        {
            Name "TOON_BASE"
            Tags { "LightMode"="ForwardBase" }
            Cull Back
            ZWrite On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ShadowTex;
            sampler2D _ValueTex;
            half _HasShadowTex;
            half _HasValueTex;
            fixed4 _Color;
            half4 _ActorAmbient;
            half4 _PartsAmbientColor;
            half4 _InstanceRimColor;
            half _SpecularPower;
            half _RimThreshold;
            fixed4 _RimColor;
            half _IsFace;
            half _Cutoff;
            half _Mode;

            half4 _ProSekCharAmbient;
            fixed4 _ProSekRimColor;
            fixed4 _ProSekShadowTint;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                fixed4 vcol : COLOR;
                UNITY_FOG_COORDS(3)
            };

            half3 Overlay3(half3 baseCol, half3 blendCol)
            {
                half3 lo = 2.0 * baseCol * blendCol;
                half3 hi = 1.0 - 2.0 * (1.0 - baseCol) * (1.0 - blendCol);
                half3 res;
                res.r = (baseCol.r >= 0.5) ? hi.r : lo.r;
                res.g = (baseCol.g >= 0.5) ? hi.g : lo.g;
                res.b = (baseCol.b >= 0.5) ? hi.b : lo.b;
                return res;
            }

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.vcol = v.color;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 mainCol = tex2D(_MainTex, i.uv);
                if (_Mode > 0.5)
                {
                    clip(mainCol.a - _Cutoff);
                }

                half3 shadowCol = _HasShadowTex > 0.5
                    ? tex2D(_ShadowTex, i.uv).rgb
                    : (mainCol.rgb * half3(0.76, 0.73, 0.80));

                half3 shadowTint = dot(_ProSekShadowTint.rgb, half3(1,1,1)) > 0.01
                    ? _ProSekShadowTint.rgb
                    : half3(0.88, 0.86, 0.90);
                shadowCol *= shadowTint;

                fixed4 valRaw = tex2D(_ValueTex, i.uv);
                half specMask = _HasValueTex > 0.5 ? valRaw.r : 0.0;
                half shadowBias = _HasValueTex > 0.5 ? (valRaw.b * 2.0 - 1.0) : 0.0;

                float3 L = _WorldSpaceLightPos0.xyz;
                L = (dot(L, L) < 0.0001) ? normalize(float3(0.15, 0.25, -0.95)) : normalize(L);

                float3 N = normalize(i.worldNormal);
                float3 V = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);

                half ndotl = dot(N, L) * 0.5 + 0.5;
                if (_IsFace > 0.5)
                {
                    half faceFill = saturate(dot(N, normalize(L + V * 0.8)) * 0.5 + 0.65);
                    ndotl = lerp(ndotl, faceFill, 0.70);
                }

                half celVal = saturate(ndotl + shadowBias * (_IsFace > 0.5 ? 0.35 : 0.85));
                half ramp = smoothstep(0.45, 0.55, celVal);
                if (_Mode > 0.5)
                {
                    ramp = lerp(ramp, 1.0, 0.80);
                }

                half3 col = lerp(shadowCol, mainCol.rgb, ramp);
                if (specMask >= 0.5)
                {
                    half3 H = normalize(L + V);
                    half spec = smoothstep(0.55, 0.78, pow(saturate(dot(N, H)), max(8.0, _SpecularPower * 8.0)));
                    col = lerp(col, saturate(mainCol.rgb * 1.15), spec * 0.35 * ramp);
                }

                // 1. Rim light BEFORE character ambient overlay (exact Hidden/Sekai/Live/Character/Toon line 122)
                half fresnel = 1.0 - saturate(dot(N, V));
                half rimStart = saturate(0.60 - _RimThreshold * 0.50);
                half rimEdge = smoothstep(rimStart, 0.92, fresnel);
                half rimSide = lerp(0.35, 1.0, ndotl);
                bool hasInstRim = _InstanceRimColor.a > 0.001;
                half3 rimRgb = hasInstRim
                    ? _InstanceRimColor.rgb
                    : (dot(_ProSekRimColor.rgb, half3(1,1,1)) > 0.01 ? _ProSekRimColor.rgb : half3(0.5, 0.5, 0.5));
                half rimA = hasInstRim
                    ? _InstanceRimColor.a
                    : (_ProSekRimColor.a > 0.001 ? _ProSekRimColor.a : 0.35);
                half vRimMask = i.vcol.g > 0.01 ? i.vcol.g : 0.75;
                half rimAmt = rimEdge * rimSide * vRimMask * rimA * (1.0 - _IsFace * 0.55) * (1.0 - step(0.5, _Mode));
                col = saturate(col + rimAmt * rimRgb);

                // 2. Character Ambient Overlay (0.5 = neutral) * Character Ambient Intensity (lines 123-136)
                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half3 ambRgb = (dot(actAmb.rgb, half3(1,1,1)) > 0.001) ? actAmb.rgb : half3(0.5, 0.5, 0.5);
                half ambInt = actAmb.a > 0.001 ? actAmb.a : 1.0;
                col = Overlay3(col, ambRgb) * ambInt;

                // 3. PartsAmbientColor (lines 137-142: a=0 -> 1 - 2*(1-col)*(1-partsAmb) [0.5=identity!], a=1 -> col * partsAmb)
                half3 partsScreen = 1.0 - 2.0 * (1.0 - col) * (1.0 - _PartsAmbientColor.rgb);
                half3 partsMul = col * _PartsAmbientColor.rgb;
                col = saturate(lerp(partsScreen, partsMul, saturate(_PartsAmbientColor.a)));

                fixed4 outCol = fixed4(col, 1.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }

        Pass
        {
            Name "TOON_OUTLINE"
            Cull Front
            ZWrite On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ShadowTex;
            half _HasShadowTex;
            half4 _ActorAmbient;
            half4 _PartsAmbientColor;
            fixed4 _OutlineColor;
            half _OutlineWidth;
            half _Mode;
            half4 _ProSekCharAmbient;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
            };

            v2f vert (appdata v)
            {
                v2f o;
                if (_Mode > 0.5 || _OutlineWidth <= 0.00001)
                {
                    o.pos = float4(0, 0, 0, 0);
                    o.uv = 0;
                    UNITY_TRANSFER_FOG(o, o.pos);
                    return o;
                }
                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                float dist = length(_WorldSpaceCameraPos.xyz - worldPos);
                float scale = clamp(dist * 0.35, 0.55, 2.0);
                float3 extruded = v.vertex.xyz + normalize(v.normal) * (_OutlineWidth * scale);
                o.pos = UnityObjectToClipPos(float4(extruded, 1.0));
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                half3 baseCol = _HasShadowTex > 0.5
                    ? tex2D(_ShadowTex, i.uv).rgb
                    : tex2D(_MainTex, i.uv).rgb;
                half3 ink = lerp(baseCol * 0.35, _OutlineColor.rgb, 0.30);
                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half ambInt = actAmb.a > 0.001 ? actAmb.a : 1.0;
                fixed4 outCol = fixed4(saturate(ink * ambInt), 1.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }
    }
    FallBack Off
}
