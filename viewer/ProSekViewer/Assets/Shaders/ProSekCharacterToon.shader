Shader "ProSek/CharacterToon"
{
    // Exact Gamma-space anime cel-shader matching decompiled `Hidden/Sekai/Live/Character/Toon-v3`
    // (`_LAMBERT` + `_UseFaceSDF`), `Sekai/Live/Character/Eye-Base`, and `Sekai/Live/Character/Eye-Highlight`:
    //   - `_SekaiDirectionalLight` half-Lambert + `_ValueTex.b * 2 - 1` shadow bias + `_SekaiShadowThreshold` / `_ShadowWidth`
    //   - `_FaceShadowTex` SDF face shading driven by `_HeadDotDirectionalLightValues` (`SetupFaceShadowAction` VA 0x54160F0)
    //   - Skin (`_ValueTex.r >= 0.5`) 2-stop ramp (`_DefaultSkinColor`, `_Shadow1SkinColor`, `_Shadow2SkinColor`)
    //     and non-skin (`lerp(hsvMain, lerp(main, shadowTex, _ShadowTexWeight) * _SekaiShadowColor, shadowFactor)`)
    //   - Directional Fresnel rim light (`_ActorRimDir`, `_ActorRimColor`, `_ActorShadowRimColor`, `_ActorRimFactor`,
    //     `_ActorRimShadowSharpness`, `vertexColor.g`) BEFORE character ambient overlay
    //   - Blinn-Phong specular (`_ValueTex.a` mask, `10.0 / _SpecularPower`)
    //   - Per-actor `_ActorAmbient` (0.5-neutral Overlay * intensity * `_SekaiAllLightIntensity`) & `_PartsAmbientColor`
    //   - Inverted-hull outline tinted by `_ActorOutlineColor` (`outlineBlending`) * character ambient
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _ShadowTex ("Shadow Albedo", 2D) = "gray" {}
        _HasShadowTex ("Has Shadow Tex", Float) = 0
        _ValueTex ("Value Mask", 2D) = "gray" {}
        _HasValueTex ("Has Value Tex", Float) = 0
        _FaceShadowTex ("Face SDF Shadow", 2D) = "white" {}
        _UseFaceSDF ("Use Face SDF", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)

        _DefaultSkinColor ("Default Skin Color", Color) = (0.992,0.961,0.922,1)
        _Shadow1SkinColor ("Shadow 1 Skin Color", Color) = (0.891,0.770,0.797,1)
        _Shadow2SkinColor ("Shadow 2 Skin Color", Color) = (0.797,0.594,0.637,1)
        _ShadowTexWeight ("Shadow Tex Weight", Float) = 1
        _ShadowWidth ("Shadow Width", Float) = 0
        _FadeMode ("Shadow Fade Mode", Float) = 0

        _HueSinAngle ("Hue Sin Angle", Float) = 0
        _HueCosAngle ("Hue Cos Angle", Float) = 1
        _Saturation ("Saturation (0.5=identity)", Float) = 0.5
        _Value ("Value (0.5=identity)", Float) = 0.5
        _Contrast ("Contrast (0.5=identity)", Float) = 0.5

        _ActorAmbient ("Actor Ambient (rgb=color, a=intensity)", Color) = (0.5,0.5,0.5,1)
        _ActorSpecularColor ("Actor Specular (rgb*a)", Color) = (0,0,0,0)
        _ActorOutlineColor ("Actor Outline (rgb=color, a=blending)", Color) = (0,0,0,0)
        _PartsAmbientColor ("Parts Ambient (rgb=color, a=blendMode)", Color) = (1,1,1,1)

        _ActorRimDir ("Actor Rim Dir (xyz=dir, w=enabled)", Vector) = (0,0,0,0)
        _ActorRimColor ("Actor Rim Color", Color) = (1,1,1,0)
        _ActorShadowRimColor ("Actor Shadow Rim Color", Color) = (1,1,1,0)
        _ActorRimFactor ("Actor Rim Factor (range, emission, smooth, influence)", Vector) = (5,1,0.2,0.5)
        _ActorRimShadowSharpness ("Actor Rim Shadow Sharpness", Float) = 0.5
        _InstanceRimColor ("Fallback Instance Rim", Color) = (1,1,1,0)

        _HeadDotDirectionalLightValues ("Head Dot DirLight (x=side, y=angle01, z=useLimit, w=limit)", Vector) = (1,0,0,1)
        _HeadNormalBlend ("Head Normal Blend", Float) = 0
        _HeadPosition ("Head World Position", Vector) = (0,1.4,0,0)

        _SpecularPower ("Specular Power", Float) = 0
        _RimThreshold ("Rim Threshold", Float) = 0.2
        _RimColor ("Rim Color", Color) = (1,1,1,0.42)
        _OutlineColor ("Outline Color", Color) = (0.14,0.10,0.16,1)
        _OutlineWidth ("Outline Width", Float) = 0.001
        _OutlineOffset ("Outline Depth Offset", Float) = 0
        _UseOutlineSecondNormal ("Use Tangent Outline Normal", Float) = 0
        _IsFace ("Is Face", Float) = 0
        _IsEye ("Is Eye Base", Float) = 0
        _IsEyeHighlight ("Is Eye Highlight", Float) = 0
        _IsCollaboEye ("Is CollaboE Eye", Float) = 0
        _HighlightColor ("CollaboE Eye Highlight Color", Color) = (1,1,1,1)
        _IsPearl ("Is CollaboE Pearl", Float) = 0
        _DetailMap ("Pearl Detail Map", 2D) = "white" {}
        _EmissionColor ("Pearl Emission Color", Color) = (0,0,0,1)
        _Emission ("Pearl Emission Weight", Float) = 0
        _WaterEyeWeight ("Water Eye Shimmer Weight", Range(0,1)) = 0
        _Threshold ("Eye Highlight Threshold", Range(0,1)) = 0.5
        _LightInfluence ("Eye Light Influence", Range(0,1)) = 1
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
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ShadowTex;
            sampler2D _ValueTex;
            sampler2D _FaceShadowTex;
            half _HasShadowTex;
            half _HasValueTex;
            half _UseFaceSDF;
            fixed4 _Color;

            half4 _DefaultSkinColor;
            half4 _Shadow1SkinColor;
            half4 _Shadow2SkinColor;
            half _ShadowTexWeight;
            half _ShadowWidth;
            half _FadeMode;

            half _HueSinAngle;
            half _HueCosAngle;
            half _Saturation;
            half _Value;
            half _Contrast;

            half4 _ActorAmbient;
            half4 _ActorSpecularColor;
            half4 _PartsAmbientColor;
            float4 _ActorRimDir;
            half4 _ActorRimColor;
            half4 _ActorShadowRimColor;
            float4 _ActorRimFactor;
            half _ActorRimShadowSharpness;
            half4 _InstanceRimColor;
            float4 _HeadDotDirectionalLightValues;
            half _HeadNormalBlend;
            float4 _HeadPosition;

            half _SpecularPower;
            half _RimThreshold;
            fixed4 _RimColor;
            half _IsFace;
            half _IsEye;
            half _IsEyeHighlight;
            half _IsCollaboEye;
            half4 _HighlightColor;
            half _IsPearl;
            sampler2D _DetailMap;
            float4 _DetailMap_ST;
            half4 _EmissionColor;
            half _Emission;
            half _WaterEyeWeight;
            half _Threshold;
            half _LightInfluence;
            half _Cutoff;
            half _Mode;
            half _SekaiRenderingReflectionPass;
            float _PerformanceElapsedTime;

            // Global timeline directional/shadow/HSVC state pushed by LivePvPlayer.SampleLights
            float4 _SekaiDirectionalLight;
            half4 _SekaiShadowColor;
            half _SekaiShadowThreshold;
            float4 _SekaiCharacterShadowParams; // x = active, y = shadowTexWeight, z = shadowWidth, w = fadeMode
            float4 _SekaiCharacterHsvcParams;   // x = active, y = hueSin, z = hueCos, w = sat*2
            float4 _SekaiCharacterVcParams;     // x = val*2-1, y = con*2
            half _SekaiAllLightIntensity;

            half4 _ProSekCharAmbient;
            fixed4 _ProSekRimColor;
            fixed4 _ProSekShadowTint;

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
                float3 worldNormal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                float2 uv2 : TEXCOORD4;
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

            // Exact Hue/Contrast/Value/Saturation from Hidden/Sekai/Live/Character/Toon-v3 lines 1437-1450
            half3 ApplyHsvc(half3 c, half hueSin, half hueCos, half sat2, half valShift, half con2)
            {
                const half3 kAxis = half3(0.57735002, 0.57735002, 0.57735002);
                half3 crossK = cross(kAxis, c);
                half dotK = dot(kAxis, c) * 0.57735002;
                half3 rot = c * hueCos + crossK * hueSin + dotK * (1.0 - hueCos);
                half3 vc = (rot - 0.5) * con2 + valShift + 0.5;
                half luma = dot(vc, half3(0.22, 0.707, 0.071));
                return lerp(half3(luma, luma, luma), vc, sat2);
            }

            half3 ApplyActorAndPartsAmbient(half3 col, half3 ambRgb, half ambInt, half allInt)
            {
                half3 lit = Overlay3(max(col, 0.0), ambRgb) * (ambInt * allInt);
                half3 partsScreen = 1.0 - 2.0 * (1.0 - lit) * (1.0 - _PartsAmbientColor.rgb);
                half3 partsMul = lit * _PartsAmbientColor.rgb;
                return saturate(lerp(partsScreen, partsMul, saturate(_PartsAmbientColor.a)));
            }

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.uv2 = v.uv2;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.vcol = v.color;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half3 ambRgb = (dot(actAmb.rgb, half3(1,1,1)) > 0.001) ? actAmb.rgb : half3(0.5, 0.5, 0.5);
                half ambInt = hasActorAmb ? actAmb.a : (actAmb.a > 0.001 ? actAmb.a : 1.0);
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;

                fixed4 mainCol = tex2D(_MainTex, i.uv);

                // 1. Sekai/Live/Character/Eye-Highlight (alpha-cutout on mainCol.r - _Threshold, no directional cel shadow)
                if (_IsEyeHighlight > 0.5)
                {
                    clip(mainCol.r - _Threshold);
                    half3 litEh = ApplyActorAndPartsAmbient(mainCol.rgb, ambRgb, ambInt, allInt);
                    half3 ehRgb = lerp(mainCol.rgb, litEh, _LightInfluence);
                    if (_WaterEyeWeight > 0.001)
                    {
                        half shimmer = 0.5 + 0.5 * sin(_PerformanceElapsedTime * 4.5 + i.uv.x * 18.0 + i.uv.y * 12.0);
                        ehRgb = saturate(ehRgb + ehRgb * (shimmer * 0.35 * _WaterEyeWeight));
                    }
                    half4 outEh = half4(ehRgb, 0.0);
                    UNITY_APPLY_FOG(i.fogCoord, outEh);
                    outEh.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0;
                    return outEh;
                }

                // 2. Sekai/Live/Character/Eye-Base & Toon-CollaboE-Eye (no directional cel shadow, no rim light)
                if (_IsEye > 0.5)
                {
                    half3 rawEye = mainCol.rgb * _Color.rgb;
                    if (_IsCollaboEye > 0.5 && _HasShadowTex > 0.5)
                    {
                        half4 pup = tex2D(_ShadowTex, i.uv);
                        rawEye = lerp(rawEye, pup.rgb, pup.a);
                        if (_HasValueTex > 0.5)
                        {
                            half4 hi = tex2D(_ValueTex, i.uv);
                            rawEye = saturate(rawEye + hi.rgb * hi.a * _HighlightColor.rgb);
                        }
                    }
                    if (_WaterEyeWeight > 0.001)
                    {
                        float3 Vw = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
                        float3 Nw = normalize(i.worldNormal);
                        half rimW = pow(1.0 - saturate(dot(Nw, Vw)), 2.5);
                        half wave = 0.5 + 0.5 * sin(_PerformanceElapsedTime * 3.8 + i.uv.x * 22.0);
                        half lowerArc = smoothstep(0.15, 0.55, 1.0 - i.uv.y) * smoothstep(0.0, 0.35, i.uv.y);
                        rawEye = saturate(rawEye + half3(0.85, 0.92, 1.0) * ((rimW * 0.28 + lowerArc * wave * 0.22) * _WaterEyeWeight));
                    }
                    half3 litEye = ApplyActorAndPartsAmbient(rawEye, ambRgb, ambInt, allInt);
                    half4 outEye = half4(lerp(rawEye, litEye, _LightInfluence), 0.0);
                    UNITY_APPLY_FOG(i.fogCoord, outEye);
                    outEye.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0;
                    return outEye;
                }

                if (_Mode > 0.5)
                {
                    clip(mainCol.a - _Cutoff);
                }

                bool hasGlobalShadow = _SekaiCharacterShadowParams.x > 0.5;
                half shadowTexWeight = hasGlobalShadow ? _SekaiCharacterShadowParams.y : _ShadowTexWeight;
                half shadowWidth = hasGlobalShadow ? _SekaiCharacterShadowParams.z : _ShadowWidth;
                half fadeMode = hasGlobalShadow ? _SekaiCharacterShadowParams.w : _FadeMode;

                bool hasGlobalHsvc = _SekaiCharacterHsvcParams.x > 0.5;
                half hueSin = hasGlobalHsvc ? _SekaiCharacterHsvcParams.y : _HueSinAngle;
                half hueCos = hasGlobalHsvc ? _SekaiCharacterHsvcParams.z : _HueCosAngle;
                half sat2 = hasGlobalHsvc ? _SekaiCharacterHsvcParams.w : (_Saturation * 2.0);
                half valShift = hasGlobalHsvc ? _SekaiCharacterVcParams.x : (_Value * 2.0 - 1.0);
                half con2 = hasGlobalHsvc ? _SekaiCharacterVcParams.y : (_Contrast * 2.0);

                half3 shadowTint = dot(_SekaiShadowColor.rgb, half3(1,1,1)) > 0.001
                    ? _SekaiShadowColor.rgb
                    : (dot(_ProSekShadowTint.rgb, half3(1,1,1)) > 0.01 ? _ProSekShadowTint.rgb : half3(0.88, 0.84, 0.90));
                half threshold = (_SekaiShadowThreshold > 0.0001 || hasGlobalShadow) ? _SekaiShadowThreshold : 0.5;

                fixed4 valRaw = _HasValueTex > 0.5 ? tex2D(_ValueTex, i.uv) : fixed4(0.0, 0.0, 0.5, 0.0);
                half shadowBias = valRaw.b * 2.0 - 1.0;

                float3 L = _SekaiDirectionalLight.xyz;
                L = (dot(L, L) > 0.0001) ? normalize(L) : normalize(float3(0.35, 0.25, -0.90));
                float3 N = normalize(i.worldNormal);
                float3 N_lit = N;
                if (_HeadNormalBlend > 0.001)
                {
                    float3 headToVert = i.worldPos - _HeadPosition.xyz;
                    if (dot(headToVert, headToVert) > 1e-6)
                    {
                        N_lit = normalize(lerp(N, normalize(headToVert), saturate(_HeadNormalBlend)));
                    }
                }
                float3 V = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);

                // 3. Directional half-Lambert shadow factor (1.0 = in shadow, 0.0 = lit; Toon-v3 lines 1451-1482)
                half halfLambert = dot(L, N_lit) * 0.5 + 0.5;
                half litVal = saturate(halfLambert + shadowBias);
                half edge0 = (fadeMode < 0.5) ? (threshold * (1.0 - shadowWidth)) : threshold;
                half edge1 = (fadeMode < 0.5) ? threshold : (threshold + (1.0 - threshold) * shadowWidth);
                half tShadow = saturate((litVal - edge0) / max(0.0001, edge1 - edge0));
                half shadowFactor = 1.0 - (tShadow * tShadow * (3.0 - 2.0 * tShadow));

                // 4. Anime Face SDF shadow factor (Toon-v3 `_UseFaceSDF` + `PROG 16` `_UseFaceShadowLimiter`)
                if (_UseFaceSDF > 0.5)
                {
                    float2 uvSdf = float2(frac(i.uv2.x), i.uv2.y);
                    half sdfR = tex2D(_FaceShadowTex, uvSdf).r;
                    half sdfFlip = tex2D(_FaceShadowTex, float2(1.0 - uvSdf.x, uvSdf.y)).r;
                    half sdf = (_HeadDotDirectionalLightValues.x <= 0.0) ? sdfFlip : sdfR;
                    half headAngle = _HeadDotDirectionalLightValues.y;
                    if (_HeadDotDirectionalLightValues.z > 0.5)
                    {
                        headAngle = (1.0 - abs(headAngle * 2.0 - 1.0)) * 0.5;
                        headAngle = min(max(headAngle, 0.0), _HeadDotDirectionalLightValues.w);
                    }

                    half faceShadow;
                    if (fadeMode < 0.5)
                    {
                        half hi = max(sdf, lerp(sdf, 1.0, shadowWidth));
                        half ft = saturate((headAngle - sdf) / max(0.0001, hi - sdf));
                        faceShadow = ft * ft * (3.0 - 2.0 * ft);
                    }
                    else
                    {
                        half hi = max(headAngle, lerp(headAngle, 1.0, shadowWidth));
                        half ft = saturate((sdf - headAngle) / max(0.0001, hi - headAngle));
                        faceShadow = 1.0 - (ft * ft * (3.0 - 2.0 * ft));
                    }
                    shadowFactor = max(shadowFactor, faceShadow);
                }

                // 5. Skin 2-stop ramp (`valRaw.r >= 0.5`) vs Non-skin RGB shadow blend (Toon-v3 lines 1483-1513)
                half3 nonSkinLit = ApplyHsvc(mainCol.rgb, hueSin, hueCos, sat2, valShift, con2);
                half3 rawShadowRgb = _HasShadowTex > 0.5
                    ? tex2D(_ShadowTex, i.uv).rgb
                    : (mainCol.rgb * half3(0.76, 0.73, 0.80));
                half3 shadowBlendRgb = lerp(mainCol.rgb, rawShadowRgb, shadowTexWeight);
                half3 nonSkinCol = lerp(nonSkinLit, shadowBlendRgb * shadowTint, shadowFactor);

                half3 col = nonSkinCol;
                if (_HasValueTex > 0.5 && valRaw.r >= 0.5)
                {
                    half s = mainCol.r + (rawShadowRgb.r - mainCol.r) * shadowTexWeight * shadowFactor;
                    half3 c1 = _Shadow1SkinColor.rgb * shadowTint;
                    half3 c2 = _Shadow2SkinColor.rgb * shadowTint;
                    half3 hiSkin = lerp(c1, _DefaultSkinColor.rgb, saturate(s * 2.0 - 1.0));
                    half3 skinRaw = lerp(c2, hiSkin, saturate(s * 2.0));
                    col = ApplyHsvc(skinRaw, hueSin, hueCos, sat2, valShift, con2);
                }

                // 6. Directional Fresnel Rim Light BEFORE character ambient (Toon-v3 lines 1514-1561 & 1615-1616)
                half3 rimContrib = half3(0.0, 0.0, 0.0);
                half rimEmission = 0.0;
                if (_Mode < 0.5)
                {
                    if (_ActorRimDir.w > 0.5)
                    {
                        float3 R = normalize(_ActorRimDir.xyz);
                        half3 rimBase = _ActorRimColor.rgb * _ActorRimColor.a;
                        half3 rimShad = _ActorShadowRimColor.rgb * _ActorShadowRimColor.a;
                        half ndotr = dot(N, R);
                        half sharp = saturate(_ActorRimShadowSharpness);
                        half rs0 = -1.0 + sharp;
                        half rs1 = max(rs0 + 0.0001, 1.0 - sharp);
                        half rMix = smoothstep(rs0, rs1, ndotr);
                        half3 rimRgb = lerp(rimBase, rimShad, rMix);

                        half ndotv = max(dot(N, V), 0.0);
                        half vdotr = max(dot(V, R), 0.0);
                        half rimExp = max(0.01, 10.0 - _ActorRimFactor.x);
                        half fres = pow(max(0.0, 1.0 - ndotv), rimExp);
                        fres = lerp(fres, fres * vdotr, _ActorRimFactor.w);
                        half dirSign = (0.05 > ndotr) ? 1.0 : ((0.05 < ndotr) ? -1.0 : 0.0);
                        fres = lerp(fres, fres * dirSign, _ActorRimFactor.w);
                        half rimMask = smoothstep(0.0, max(0.001, _ActorRimFactor.z), fres - _RimThreshold);
                        rimContrib = rimRgb * (rimMask * i.vcol.g);
                        rimEmission = max(0.0, _ActorRimFactor.y);
                        col += rimContrib;
                    }
                    else if (_InstanceRimColor.a > 0.001 || _ProSekRimColor.a > 0.001)
                    {
                        half fresnel = 1.0 - saturate(dot(N, V));
                        half rimEdge = smoothstep(saturate(0.60 - _RimThreshold * 0.50), 0.92, fresnel);
                        bool hasInstRim = _InstanceRimColor.a > 0.001;
                        half3 rimRgb = hasInstRim ? _InstanceRimColor.rgb : _ProSekRimColor.rgb;
                        half rimA = hasInstRim ? _InstanceRimColor.a : _ProSekRimColor.a;
                        rimContrib = rimRgb * (rimEdge * rimA * i.vcol.g);
                        col += rimContrib;
                    }
                }

                // 7. Blinn-Phong Specular (`_ValueTex.a` mask; Toon-v3 lines 1562-1573)
                if (_SpecularPower > 0.001 && _HasValueTex > 0.5 && valRaw.a > 0.001)
                {
                    float3 H = normalize(V + L);
                    half spec = pow(max(dot(H, N), 0.0), 10.0 / _SpecularPower);
                    col += _ActorSpecularColor.rgb * (spec * valRaw.a);
                }

                // 8. Character Ambient Overlay * Intensity * AllLightIntensity + PartsAmbientColor
                col = ApplyActorAndPartsAmbient(col, ambRgb, ambInt, allInt);

                // 8b. Sekai/Live/Character/Toon-CollaboE-Pearl iridescent detail + emission
                if (_IsPearl > 0.5)
                {
                    half3 detailRgb = tex2D(_DetailMap, i.uv * _DetailMap_ST.xy + _DetailMap_ST.zw).rgb;
                    half ndv = saturate(dot(N, V));
                    half fresnelP = pow(1.0 - ndv, 2.2);
                    half3 irid = lerp(half3(1.0, 0.90, 0.98), half3(0.84, 0.96, 1.0), ndv);
                    col = saturate(col * lerp(half3(1.0, 1.0, 1.0), detailRgb, 0.35) + irid * (fresnelP * 0.28));
                    col = lerp(col, _EmissionColor.rgb, saturate(_Emission));
                }

                // Exact SV_Target2 emissive bloom contribution (Toon-v3 lines 485-516: AFTER character & parts ambient)
                half emissiveMask = _HasValueTex > 0.5 ? valRaw.g : 0.0;
                half3 bloomVec = max(col, 0.0) * emissiveMask + max(rimContrib, 0.0) * rimEmission;
                if (_IsPearl > 0.5 && _Emission > 0.001)
                {
                    bloomVec += _EmissionColor.rgb * (_Emission * 0.2);
                }
                half bloomLuma = saturate(dot(bloomVec, half3(0.299, 0.587, 0.114)));

                half4 outCol = half4(col, bloomLuma);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                outCol.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : bloomLuma;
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
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ShadowTex;
            half _HasShadowTex;
            half4 _ActorAmbient;
            half4 _ActorOutlineColor;
            half4 _PartsAmbientColor;
            fixed4 _OutlineColor;
            half _OutlineWidth;
            half _OutlineOffset;
            half _UseOutlineSecondNormal;
            half _Mode;
            half _IsEye;
            half _IsEyeHighlight;
            half _SekaiAllLightIntensity;
            half _SekaiRenderingReflectionPass;
            half4 _ProSekCharAmbient;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float4 tangent : TANGENT;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_FOG_COORDS(1)
            };

            v2f vert(appdata v)
            {
                v2f o;
                if (_Mode > 0.5 || _IsEye > 0.5 || _IsEyeHighlight > 0.5 || _OutlineWidth <= 0.00001)
                {
                    o.pos = float4(0, 0, 0, 0);
                    o.uv = 0;
                    UNITY_TRANSFER_FOG(o, o.pos);
                    return o;
                }
                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                float dist = length(_WorldSpaceCameraPos.xyz - worldPos);
                float scale = clamp(dist * 0.35, 0.55, 2.0);
                float3 outNrm = (_UseOutlineSecondNormal > 0.5 && dot(v.tangent.xyz, v.tangent.xyz) > 0.01)
                    ? normalize(v.tangent.xyz)
                    : normalize(v.normal);
                float3 extruded = v.vertex.xyz + outNrm * (_OutlineWidth * scale);
                o.pos = UnityObjectToClipPos(float4(extruded, 1.0));
                if (abs(_OutlineOffset) > 0.0001)
                {
                    #if UNITY_REVERSED_Z
                    o.pos.z -= _OutlineOffset * 0.0005 * o.pos.w;
                    #else
                    o.pos.z += _OutlineOffset * 0.0005 * o.pos.w;
                    #endif
                }
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half3 baseCol = _HasShadowTex > 0.5
                    ? tex2D(_ShadowTex, i.uv).rgb
                    : tex2D(_MainTex, i.uv).rgb;
                half3 ink = lerp(baseCol * 0.35, _OutlineColor.rgb, 0.30);
                if (_ActorOutlineColor.a > 0.001)
                {
                    ink = lerp(ink, _ActorOutlineColor.rgb, saturate(_ActorOutlineColor.a));
                }
                bool hasActorAmb = dot(_ActorAmbient.rgb, half3(1,1,1)) > 0.001 || _ActorAmbient.a > 0.001;
                half4 actAmb = hasActorAmb ? _ActorAmbient : _ProSekCharAmbient;
                half ambInt = (hasActorAmb ? actAmb.a : (actAmb.a > 0.001 ? actAmb.a : 1.0)) *
                              (_SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0);
                half4 outCol = half4(saturate(ink * ambInt), 0.0);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                outCol.a = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : 0.0;
                return outCol;
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Back
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_sc
            #pragma fragment frag_sc
            #pragma multi_compile_shadowcaster
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half _IsEyeHighlight;
            half _Threshold;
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
                if (_IsEyeHighlight > 0.5)
                {
                    clip(tex2D(_MainTex, i.uv).r - _Threshold);
                }
                else if (_Mode > 0.5)
                {
                    clip(tex2D(_MainTex, i.uv).a - _Cutoff);
                }
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    FallBack Off
}
