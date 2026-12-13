Shader "ProSek/Monitor"
{
    // Exact Gamma-space companion for `Sekai/Live/Brightness/Monitor` driven by `LiveMonitor`:
    //   - Sprite-sheet UV animation via `_LocalTime` and `_SheetValue = (1/tileX, 1/tileY, tileX*tileY, fps)`
    //   - Optional `_BgTex` composited behind `_MainTex` using `_MainTex.a`
    //   - `_SubTex` LED pixel-grid mask smoothly faded toward white with camera depth (min(0.75, z * 0.05))
    //   - `_Brightness` lerp from `_BaseColor`, `_Fade` lerp toward `_FadeColor`, bloom emission * `_Intensity`
    Properties
    {
        _MainTex ("Monitor Feed / Sheet", 2D) = "white" {}
        _SubTex ("LED Scanline Mask", 2D) = "white" {}
        _HasSubTex ("Has Sub Tex", Float) = 0
        _BgTex ("Background Texture", 2D) = "black" {}
        _HasBgTex ("Has Bg Tex", Float) = 0
        _Color ("Tint", Color) = (1,1,1,1)
        _BaseColor ("Base Color", Color) = (0,0,0,1)
        _FadeColor ("Fade Color", Color) = (0,0,0,1)
        _Brightness ("Brightness", Float) = 1
        _Fade ("Fade", Range(0,1)) = 0
        _Intensity ("Bloom Intensity", Float) = 0.2
        _LocalTime ("Local Time", Float) = 0
        _SheetValue ("Sheet Value (1/tx, 1/ty, count, fps)", Vector) = (1,1,1,0)
        _Cull ("Cull Mode", Float) = 2
        _UseUv2 ("Mesh Has UV2", Float) = 0
        _UseUv3 ("Mesh Has UV3", Float) = 0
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
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _SubTex;
            float4 _SubTex_ST;
            half _HasSubTex;
            sampler2D _BgTex;
            float4 _BgTex_ST;
            half _HasBgTex;
            fixed4 _Color;
            fixed4 _BaseColor;
            fixed4 _FadeColor;
            half _Brightness;
            half _Fade;
            half _Intensity;
            float _LocalTime;
            float4 _SheetValue;
            half _UseUv2;
            half _UseUv3;

            half4 _SekaiAmbientColor;
            half _SekaiGlowIntensity;
            half _SekaiAllLightIntensity;
            half _SekaiRenderingReflectionPass;
            float _PerformanceElapsedTime;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                float2 uv3 : TEXCOORD2;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uvMain : TEXCOORD0;
                float2 uvSub : TEXCOORD1;
                float2 uvBg : TEXCOORD2;
                float eyeDepth : TEXCOORD4;
                UNITY_FOG_COORDS(3)
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);

                float2 sheetUv = v.uv;
                if (_SheetValue.z > 1.5 && _SheetValue.x > 0.0001 && _SheetValue.y > 0.0001)
                {
                    float t = (_LocalTime > 0.0001) ? _LocalTime : _PerformanceElapsedTime;
                    float fps = max(0.0, _SheetValue.w);
                    float frame = floor(frac((t * fps) / _SheetValue.z) * _SheetValue.z);
                    float cell = frame * _SheetValue.x;
                    float uOff = frac(cell);
                    float row = floor(cell);
                    float vOff = frac(row * _SheetValue.y);
                    sheetUv = float2(v.uv.x * _SheetValue.x + uOff, v.uv.y * _SheetValue.y - vOff);
                }

                o.uvMain = TRANSFORM_TEX(sheetUv, _MainTex);
                float2 baseUv2 = (_UseUv2 > 0.5) ? v.uv2 : v.uv;
                float2 baseUv3 = (_UseUv3 > 0.5) ? v.uv3 : baseUv2;
                o.uvSub = TRANSFORM_TEX(baseUv2, _SubTex);
                o.uvBg = TRANSFORM_TEX(baseUv3, _BgTex);
                o.eyeDepth = -UnityObjectToViewPos(v.vertex).z;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag (v2f i) : SV_Target
            {
                half4 mainSample = tex2D(_MainTex, i.uvMain);
                half3 screenRgb = mainSample.rgb;
                if (_HasBgTex > 0.5)
                {
                    half3 bgRgb = tex2D(_BgTex, i.uvBg).rgb;
                    screenRgb = lerp(bgRgb, mainSample.rgb, mainSample.a);
                }

                // Exact Sekai/Live/Brightness/Monitor LED scanline mask distance fade (min(0.75, depth * 0.05))
                if (_HasSubTex > 0.5)
                {
                    half3 subRgb = tex2D(_SubTex, i.uvSub).rgb;
                    half distFade = min(0.75, max(0.0, i.eyeDepth) * 0.05);
                    half3 ledMask = lerp(subRgb, half3(1.0, 1.0, 1.0), distFade);
                    screenRgb *= ledMask;
                }

                half3 col = lerp(_BaseColor.rgb, screenRgb, _Brightness);
                bool hasSekaiAmb = dot(_SekaiAmbientColor.rgb, half3(1,1,1)) > 0.001 || _SekaiAmbientColor.a > 0.001;
                half glowInt = hasSekaiAmb ? _SekaiGlowIntensity : 1.0;
                half allInt = _SekaiAllLightIntensity > 0.001 ? _SekaiAllLightIntensity : 1.0;
                col *= glowInt * allInt;

                UNITY_APPLY_FOG(i.fogCoord, col);
                col = lerp(col, _FadeColor.rgb, saturate(_Fade));

                half bloomLuma = dot(max(col, 0.0), half3(0.299, 0.587, 0.114)) * max(0.0, _Intensity);
                half outA = (_SekaiRenderingReflectionPass > 0.5) ? 1.0 : saturate(bloomLuma);
                return half4(saturate(col), outA);
            }
            ENDCG
        }
    }
    FallBack Off
}
