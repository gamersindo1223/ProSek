Shader "ProSek/CharacterToon"
{
    // Anime cel-shader substitute for `Sekai/Live/Character/Toon-v3` and friends.
    //
    // Uses the game's real character texture set:
    //   _MainTex    (tex_*_C): lit cel albedo
    //   _ShadowTex  (tex_*_S): authored shadow albedo
    //   _ValueTex   (tex_*_H): sRGB-encoded masks (G = specular, B = 0.5-centered
    //                          cel shadow bias/AO, A = rim light mask)
    //
    // Responds to both Unity's directional KeyLight (Cam/Light panel) and the
    // song's light-timeline globals (_Ambient, _ProSekCharAmbient, _ProSekRimColor,
    // _ProSekShadowTint), with distance-clamped colored anime outlines.
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _ShadowTex ("Shadow Albedo", 2D) = "gray" {}
        _HasShadowTex ("Has Shadow Tex", Float) = 0
        _ValueTex ("Value Mask", 2D) = "gray" {}
        _HasValueTex ("Has Value Tex", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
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

        // Pass 1: Cel-shaded anime character surface (ForwardBase)
        Pass
        {
            Name "TOON_BASE"
            Tags { "LightMode"="ForwardBase" }
            Cull Back
            ZWrite On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "Lighting.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ShadowTex;
            sampler2D _ValueTex;
            half _HasShadowTex;
            half _HasValueTex;
            fixed4 _Color;
            half _SpecularPower;
            half _RimThreshold;
            fixed4 _RimColor;
            half _IsFace;
            half _Cutoff;
            half _Mode;

            // Song light-timeline globals (default white / neutral)
            fixed4 _Ambient;
            fixed4 _ProSekCharAmbient;
            fixed4 _ProSekRimColor;
            fixed4 _ProSekShadowTint;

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
                float3 worldNormal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 mainCol = tex2D(_MainTex, i.uv) * _Color;
                if (_Mode > 0.5)
                {
                    clip(mainCol.a - _Cutoff);
                }

                // Authored cel shadow map (_ShadowTex), falling back to a cool violet-tinted shade.
                half3 shadowCol = _HasShadowTex > 0.5
                    ? (tex2D(_ShadowTex, i.uv).rgb * _Color.rgb)
                    : (mainCol.rgb * half3(0.68, 0.65, 0.74));

                half3 shadowTint = dot(_ProSekShadowTint.rgb, half3(1,1,1)) > 0.01
                    ? lerp(half3(1,1,1), _ProSekShadowTint.rgb, 0.30)
                    : half3(1,1,1);
                shadowCol *= shadowTint;

                // _ValueTex is imported as sRGB in transcoded desktop bundles, so recover
                // its authored 0..1 mask values via LinearToGammaSpace on RGB (A is linear).
                fixed4 valRaw = tex2D(_ValueTex, i.uv);
                half3 valMask = LinearToGammaSpace(valRaw.rgb);
                half specMask = _HasValueTex > 0.5 ? valMask.g : 0.06;
                half shadowBias = _HasValueTex > 0.5 ? (valMask.b - 0.5) : 0.0;
                half rimMask = _HasValueTex > 0.5 ? valRaw.a : 0.55;

                // Directional key light (or a pleasant studio fallback if none in scene).
                float3 L = _WorldSpaceLightPos0.xyz;
                L = (dot(L, L) < 0.0001) ? normalize(float3(0.45, 0.72, 0.55)) : normalize(L);

                half3 lightCol = _LightColor0.rgb;
                half lightMag = max(lightCol.r, max(lightCol.g, lightCol.b));
                if (lightMag < 0.001)
                {
                    lightCol = half3(1,1,1);
                    lightMag = 1.0;
                }
                half3 lightHue = lightCol / lightMag;

                float3 N = normalize(i.worldNormal);
                float3 V = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);

                // Half-Lambert cel term; soften face shading so cheeks/nose never get harsh creases.
                half ndotl = dot(N, L) * 0.5 + 0.5;
                if (_IsFace > 0.5)
                {
                    half faceFill = saturate(dot(N, normalize(L + V * 0.75)) * 0.5 + 0.66);
                    ndotl = lerp(ndotl, faceFill, 0.68);
                }

                half celVal = ndotl + shadowBias * (_IsFace > 0.5 ? 0.40 : 0.85);
                half ramp = smoothstep(0.43, 0.53, celVal);

                // Keep eyes/eyelashes/eyebrows bright and crisp even at grazing angles.
                if (_Mode > 0.5)
                {
                    ramp = lerp(ramp, 1.0, 0.78);
                }

                half3 col = lerp(shadowCol, mainCol.rgb, ramp);

                // Stylized anime specular / cloth sheen driven by _ValueTex.g.
                half3 H = normalize(L + V);
                half specExp = max(8.0, _SpecularPower * 10.0);
                half specNdotH = pow(saturate(dot(N, H)), specExp);
                half specBand = smoothstep(0.32, 0.62, specNdotH);
                col += specBand * specMask * 0.34 * ramp * lightHue * saturate(lightMag);

                // Anime Fresnel rim light along lit silhouettes.
                half fresnel = 1.0 - saturate(dot(N, V));
                half rimStart = saturate(0.62 - _RimThreshold * 0.55);
                half rimEdge = smoothstep(rimStart, 0.92, fresnel);
                half rimSide = lerp(0.35, 1.0, ndotl);
                half3 rimGlobalRgb = dot(_ProSekRimColor.rgb, half3(1,1,1)) > 0.01 ? _ProSekRimColor.rgb : half3(1,1,1);
                half rimGlobalA = _ProSekRimColor.a > 0.001 ? _ProSekRimColor.a : 0.55;
                half rimAmt = rimEdge * rimSide * rimMask * _RimColor.a * rimGlobalA * (1.0 - _IsFace * 0.55) * (1.0 - step(0.5, _Mode));
                col += rimAmt * (_RimColor.rgb * rimGlobalRgb);

                // Apply key-light intensity and song ambient colours safely.
                half3 ambStage = dot(_Ambient.rgb, half3(1,1,1)) > 0.001 ? _Ambient.rgb : half3(1,1,1);
                half3 ambChar = dot(_ProSekCharAmbient.rgb, half3(1,1,1)) > 0.001 ? _ProSekCharAmbient.rgb : half3(1,1,1);
                half keyScale = lerp(0.55, 1.06, saturate(lightMag * 0.65));
                col *= lerp(half3(1,1,1), lightHue, 0.18) * keyScale * ambStage * ambChar;

                return fixed4(col, 1.0);
            }
            ENDCG
        }

        // Pass 2: Colored inverted-hull anime outline (disabled on cutout face overlays)
        Pass
        {
            Name "TOON_OUTLINE"
            Cull Front
            ZWrite On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ShadowTex;
            half _HasShadowTex;
            fixed4 _Color;
            fixed4 _OutlineColor;
            half _OutlineWidth;
            half _Mode;

            fixed4 _Ambient;
            fixed4 _ProSekCharAmbient;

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
            };

            v2f vert (appdata v)
            {
                v2f o;
                if (_Mode > 0.5 || _OutlineWidth <= 0.00001)
                {
                    o.pos = float4(0, 0, 0, 0);
                    o.uv = 0;
                    return o;
                }
                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                float dist = length(_WorldSpaceCameraPos.xyz - worldPos);
                float scale = clamp(dist * 0.38, 0.65, 2.2);
                float3 extruded = v.vertex.xyz + normalize(v.normal) * (_OutlineWidth * scale);
                o.pos = UnityObjectToClipPos(float4(extruded, 1.0));
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                half3 baseCol = _HasShadowTex > 0.5
                    ? (tex2D(_ShadowTex, i.uv).rgb * _Color.rgb)
                    : (tex2D(_MainTex, i.uv).rgb * _Color.rgb);
                half3 ink = lerp(baseCol * 0.30, _OutlineColor.rgb, 0.28);
                half3 ambStage = dot(_Ambient.rgb, half3(1,1,1)) > 0.001 ? _Ambient.rgb : half3(1,1,1);
                half3 ambChar = dot(_ProSekCharAmbient.rgb, half3(1,1,1)) > 0.001 ? _ProSekCharAmbient.rgb : half3(1,1,1);
                return fixed4(ink * ambStage * ambChar, 1.0);
            }
            ENDCG
        }
    }
    FallBack Off
}
