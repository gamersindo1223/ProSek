Shader "ProSek/StageFX"
{
    // Exact Gamma-space companion for specialized Sekai live effect shaders:
    //   _FxMode = 1 : Brightness/Billboard-{Add,Transparent} & Flare/Billboard-Add (camera-facing quad + normal fade)
    //   _FxMode = 2 : Default/CrossLightFlare (camera-facing visibility + clamped flare texture)
    //   _FxMode = 3 : Brightness/RimDark-{Add,Transparent} (Fresnel ndv^3 view-angle edge darkening)
    //   _FxMode = 4 : Specular/Transparent (Phong specular reflection on transparent glass/water)
    //   _FxMode = 5 : Default/ColorMap-Smoke & ColorMap-Add-Smoke (_PerformanceElapsedTime * 0.05 _SubTex scroll)
    //   _FxMode = 6 : Default/ColorMap-Mask-Distortion (dual scrolling distortion masks + world-Y _Soft fade)
    //   _FxMode = 7 : Default/Soft-Transparent (world-Y height soft fade via _Soft.zw)
    //   _FxMode = 8 : Particle/Uber-{Opaque,Transparent,Brightness} (programmable blend/zwrite + optional scroll/soft)
    Properties
    {
        _MainTex ("Main / Noise / BaseLight Texture", 2D) = "white" {}
        _ColorTex ("Color Map / Mask Texture", 2D) = "white" {}
        _HasColorTex ("Has Color / Mask Texture", Float) = 0
        _SubTex ("Sub / MaskDistortion Texture", 2D) = "white" {}
        _HasSubTex ("Has Sub / MaskDistortion Texture", Float) = 0
        _NoiseDistortionTex ("Noise Distortion Texture", 2D) = "gray" {}
        _HasNoiseDistortionTex ("Has Noise Distortion Texture", Float) = 0
        _Color ("Color / Tint / MainColor", Color) = (1,1,1,1)
        _Intensity ("Intensity", Float) = 1
        _Scale ("Billboard Scale", Float) = 1
        _FloatMeshDist ("Billboard Float Distance", Float) = 0
        _SpecularPower ("Specular Power", Float) = 16
        _MoveVector ("Smoke / Particle Scroll Vector", Vector) = (0,0,0,0)
        _MaskDistortionSpeed ("Mask Distortion Speed", Vector) = (0,0,0,0)
        _MaskDistortionAmount ("Mask Distortion Amount", Float) = 0
        _NoiseSpeed ("Noise Scroll Speed", Vector) = (0,0,0,0)
        _NoiseDistortionSpeed ("Noise Distortion Speed", Vector) = (0,0,0,0)
        _NoiseDistortionAmount ("Noise Distortion Amount", Float) = 0
        _Soft ("World-Y Soft Fade (0,0,offset,scale)", Vector) = (0,0,1,0)
        _FxMode ("FX Mode (1..8)", Float) = 7
        _IsAdditive ("Is Additive (1 = Premultiply RGB by A)", Float) = 0
        _BloomEmitScale ("Bloom Emit Scale", Float) = 0
        _VertexColor ("Use Vertex Color", Float) = 1
        _UseUv2 ("Mesh Has UV2", Float) = 0
        _UseUv3 ("Mesh Has UV3", Float) = 0
        _UseUv4 ("Mesh Has UV4", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0
        _BlendSrc ("Blend Src", Float) = 5
        _BlendDst ("Blend Dst", Float) = 10
        _BloomSrcBlend ("Bloom Alpha Src Blend", Float) = 0
        _BloomDstBlend ("Bloom Alpha Dst Blend", Float) = 10
        _ZWrite ("ZWrite", Float) = 0
        _ZTest ("ZTest", Float) = 4
        _Cull ("Cull", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend [_BlendSrc] [_BlendDst], [_BloomSrcBlend] [_BloomDstBlend]
        ZWrite [_ZWrite]
        ZTest [_ZTest]
        Cull [_Cull]

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _ColorTex;
            float4 _ColorTex_ST;
            half _HasColorTex;
            sampler2D _SubTex;
            float4 _SubTex_ST;
            half _HasSubTex;
            sampler2D _NoiseDistortionTex;
            float4 _NoiseDistortionTex_ST;
            half _HasNoiseDistortionTex;

            fixed4 _Color;
            half _Intensity;
            float _Scale;
            float _FloatMeshDist;
            float _SpecularPower;
            float4 _MoveVector;
            float4 _MaskDistortionSpeed;
            float _MaskDistortionAmount;
            float4 _NoiseSpeed;
            float4 _NoiseDistortionSpeed;
            float _NoiseDistortionAmount;
            float4 _Soft;
            half _FxMode;
            half _IsAdditive;
            half _BloomEmitScale;
            half _VertexColor;
            half _UseUv2;
            half _UseUv3;
            half _UseUv4;
            half _Cutoff;

            half4 _SekaiAmbientColor;
            half _SekaiGlowIntensity;
            half _SekaiAllLightIntensity;
            float4 _SekaiDirectionalLight;
            float _PerformanceElapsedTime;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                float2 uv3 : TEXCOORD2;
                float2 uv4 : TEXCOORD3;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv0 : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
                float2 uv2 : TEXCOORD2;
                float2 uv3 : TEXCOORD4;
                float3 worldPos : TEXCOORD5;
                float3 worldNormal : TEXCOORD6;
                float factor : TEXCOORD7;
                UNITY_FOG_COORDS(3)
                fixed4 color : COLOR;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.factor = 1.0;
                o.color = v.color;

                float2 baseUv2 = (_UseUv2 > 0.5) ? v.uv2 : v.uv;
                float2 baseUv3 = (_UseUv3 > 0.5) ? v.uv3 : v.uv;
                float2 baseUv4 = (_UseUv4 > 0.5) ? v.uv4 : baseUv2;

                o.uv0 = TRANSFORM_TEX(v.uv, _MainTex);
                o.uv1 = TRANSFORM_TEX(baseUv2, _ColorTex);
                o.uv2 = TRANSFORM_TEX(baseUv3, _SubTex);
                o.uv3 = TRANSFORM_TEX(baseUv4, _NoiseDistortionTex);

                float3 worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                float3 worldNrm = UnityObjectToWorldNormal(v.normal);
                o.worldPos = worldPos;
                o.worldNormal = worldNrm;

                if (_FxMode > 0.5 && _FxMode < 1.5)
                {
                    // Mode 1: Exact Sekai/Live/Brightness/Billboard-{Add,Transparent} & Flare/Billboard-Add
                    float3 objCamPos = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1.0)).xyz;
                    float camLenSq = dot(objCamPos, objCamPos);
                    float3 camDirObj = (camLenSq > 1e-6) ? (objCamPos * rsqrt(camLenSq)) : float3(0.0, 0.0, 1.0);
                    float nrmLenSq = dot(v.normal, v.normal);
                    float facing = (nrmLenSq > 1e-4) ? max(0.0, dot(camDirObj, normalize(v.normal))) : 1.0;

                    float3 pivotWorld = float3(unity_ObjectToWorld[0].w, unity_ObjectToWorld[1].w, unity_ObjectToWorld[2].w);
                    float3 pivotView = mul(UNITY_MATRIX_V, float4(pivotWorld, 1.0)).xyz;
                    float s = max(0.001, _Scale) * facing;
                    float3 viewPos = pivotView + float3(v.vertex.xy * s, _FloatMeshDist);
                    o.pos = mul(UNITY_MATRIX_P, float4(viewPos, 1.0));
                    o.factor = s;
                }
                else if (_FxMode > 1.5 && _FxMode < 2.5)
                {
                    // Mode 2: Exact Sekai/Live/Default/CrossLightFlare (backface hide when camera behind normal)
                    float3 pivotWorld = float3(unity_ObjectToWorld[0].w, unity_ObjectToWorld[1].w, unity_ObjectToWorld[2].w);
                    float3 camDir = _WorldSpaceCameraPos - pivotWorld;
                    float vis = (dot(worldNrm, camDir) > 0.0) ? 1.0 : 0.0;
                    float4 clipPos = UnityObjectToClipPos(v.vertex);
                    clipPos.xyz *= vis;
                    o.pos = clipPos;
                    o.factor = vis;
                }
                else if (_FxMode > 2.5 && _FxMode < 3.5)
                {
                    // Mode 3: Exact Sekai/Live/Brightness/RimDark-{Add,Transparent} (ndv^3 edge darkening)
                    o.pos = UnityObjectToClipPos(v.vertex);
                    float3 objCamPos = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1.0)).xyz;
                    float3 viewObj = normalize(objCamPos - v.vertex.xyz + float3(0.0, 0.0, 1e-6));
                    float ndv = saturate(abs(dot(normalize(v.normal + float3(0.0, 1e-6, 0.0)), viewObj)));
                    o.factor = ndv * ndv * ndv;
                }
                else
                {
                    o.pos = UnityObjectToClipPos(v.vertex);
                }

                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                bool hasSekaiAmb = dot(_SekaiAmbientColor.rgb, half3(1,1,1)) > 0.001 || _SekaiAmbientColor.a > 0.001;
                half glowInt = hasSekaiAmb ? _SekaiGlowIntensity : 1.0;
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;
                half4 vCol = lerp(half4(1,1,1,1), i.color, _VertexColor);
                half4 col = half4(1,1,1,1);

                if (_FxMode > 0.5 && _FxMode < 1.5)
                {
                    // Mode 1: Billboard
                    col = tex2D(_MainTex, i.uv0) * _Color * vCol;
                    col.rgb *= i.factor * glowInt * allInt;
                    col.a = saturate(col.a * glowInt * allInt);
                }
                else if (_FxMode > 1.5 && _FxMode < 2.5)
                {
                    // Mode 2: CrossLightFlare
                    col = tex2D(_MainTex, saturate(i.uv0)) * _Color * vCol;
                    col.rgb *= i.factor;
                }
                else if (_FxMode > 2.5 && _FxMode < 3.5)
                {
                    // Mode 3: RimDark
                    col = tex2D(_MainTex, i.uv0) * _Color * vCol;
                    if (_HasColorTex > 0.5)
                    {
                        col *= tex2D(_ColorTex, i.uv1);
                    }
                    col *= saturate(i.factor) * glowInt * allInt;
                }
                else if (_FxMode > 3.5 && _FxMode < 4.5)
                {
                    // Mode 4: Specular/Transparent (exact Phong reflect specular)
                    float3 L = normalize(_SekaiDirectionalLight.xyz + float3(0.0, 0.0001, 0.0));
                    float3 V = normalize(_WorldSpaceCameraPos - i.worldPos);
                    float3 N = normalize(i.worldNormal + float3(0.0, 0.0001, 0.0));
                    float3 R = reflect(-L, N);
                    float spec = pow(max(0.0, dot(R, V)), max(1.0, _SpecularPower));
                    half4 tex = tex2D(_MainTex, i.uv0);
                    col.rgb = (tex.rgb * _Color.rgb * vCol.rgb + spec) * glowInt * allInt;
                    col.a = tex.a * _Color.a * vCol.a * glowInt * allInt;
                }
                else if (_FxMode > 4.5 && _FxMode < 5.5)
                {
                    // Mode 5: ColorMap-Smoke & ColorMap-Add-Smoke (_PerformanceElapsedTime * 0.05 * _MoveVector)
                    col = tex2D(_MainTex, i.uv0);
                    if (_HasColorTex > 0.5)
                    {
                        col *= tex2D(_ColorTex, i.uv1);
                    }
                    if (_HasSubTex > 0.5)
                    {
                        float2 scrollUv = i.uv2 + _PerformanceElapsedTime * _MoveVector.xy * 0.05;
                        col *= tex2D(_SubTex, scrollUv);
                    }
                    col.rgb *= vCol.rgb * _Color.rgb * glowInt * allInt;
                    col.a *= vCol.a * _Color.a * glowInt * allInt;
                }
                else if (_FxMode > 5.5 && _FxMode < 6.5)
                {
                    // Mode 6: ColorMap-Mask-Distortion (exact decompiled dual-distortion mask + noise + world-Y _Soft)
                    float t = _PerformanceElapsedTime * 0.05;
                    // _ColorTex = _MaskTex (uv1), _SubTex = _MaskDistortionTex (uv2), _MainTex = _NoiseTex (uv0), _NoiseDistortionTex (uv3)
                    float2 maskUv = i.uv1;
                    if (_HasSubTex > 0.5)
                    {
                        float dMask = tex2D(_SubTex, i.uv2 + t * _MaskDistortionSpeed.xy).r;
                        maskUv = lerp(maskUv, float2(dMask, dMask), _MaskDistortionAmount);
                    }
                    half4 maskSample = (_HasColorTex > 0.5) ? tex2D(_ColorTex, maskUv) : half4(1,1,1,1);

                    float2 noiseUv = i.uv0 + t * _NoiseSpeed.xy;
                    if (_HasNoiseDistortionTex > 0.5)
                    {
                        float dNoise = tex2D(_NoiseDistortionTex, i.uv3 + t * _NoiseDistortionSpeed.xy).r;
                        noiseUv += dNoise * _NoiseDistortionAmount;
                    }
                    half4 noiseSample = tex2D(_MainTex, noiseUv);

                    col = noiseSample * maskSample * _Intensity * vCol * _Color;
                    half softY = saturate(i.worldPos.y * _Soft.w + _Soft.z);
                    if (_IsAdditive > 0.5)
                    {
                        col.rgb *= softY;
                    }
                    else
                    {
                        col.a *= softY;
                    }
                    col *= glowInt * allInt;
                }
                else if (_FxMode > 6.5 && _FxMode < 7.5)
                {
                    // Mode 7: Soft-Transparent (world-Y soft fade via _Soft.zw)
                    col = tex2D(_MainTex, i.uv0) * _Color * vCol;
                    half softY = saturate(i.worldPos.y * _Soft.w + _Soft.z);
                    if (_IsAdditive > 0.5)
                    {
                        col.rgb *= softY;
                    }
                    else
                    {
                        col.a *= softY;
                    }
                    col *= glowInt * allInt;
                }
                else
                {
                    // Mode 8: Particle/Uber-{Opaque,Transparent,Brightness}
                    float2 pUv = i.uv0 + _PerformanceElapsedTime * _MoveVector.xy * 0.05;
                    col = tex2D(_MainTex, pUv) * _Color * vCol;
                    if (_HasColorTex > 0.5)
                    {
                        col *= tex2D(_ColorTex, i.uv1);
                    }
                    if (_HasSubTex > 0.5)
                    {
                        col *= tex2D(_SubTex, i.uv2);
                    }
                    half softY = saturate(i.worldPos.y * _Soft.w + _Soft.z);
                    if (_IsAdditive > 0.5)
                    {
                        col.rgb *= softY;
                    }
                    else
                    {
                        col.a *= softY;
                    }
                    col *= glowInt * allInt;
                }

                if (_Cutoff > 0.0001)
                {
                    clip(col.a - _Cutoff);
                }

                UNITY_APPLY_FOG(i.fogCoord, col);

                if (_IsAdditive > 0.5)
                {
                    half a = saturate(col.a);
                    half3 addRgb = col.rgb * a;
                    half bloomLuma = dot(max(addRgb, 0.0), half3(0.299, 0.587, 0.114)) * max(0.0, _Intensity) * max(0.0, _BloomEmitScale);
                    return half4(addRgb, saturate(bloomLuma));
                }
                return col;
            }
            ENDCG
        }
    }
    FallBack Off
}
