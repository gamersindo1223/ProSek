Shader "ProSek/CameraProp"
{
    // Exact Gamma-space match for `Sekai/Live/CameraProp/TransparentPure`,
    // `Sekai/Live/CameraProp/Transparent`, `Sekai/Live/CameraProp/Default`,
    // and `Sekai/Live/CameraProp/DefaultTransparentAdd`:
    //   - Unlit `_MainTex * _Color` (no stage ambient, no distance fog)
    //   - `ZTest Always`, `ZWrite Off`, `Cull Off`, programmable `Blend [_BlendSrc] [_BlendDst]`
    //   - Rendered on `PropCamera` AFTER `UberPost` (`FadeOutBeforeProp`, LUT, Saturation, LightOverlay).
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        _BlendSrc ("Blend Src", Float) = 5
        _BlendDst ("Blend Dst", Float) = 10
    }

    SubShader
    {
        Tags { "Queue"="Transparent+500" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend [_BlendSrc] [_BlendDst]
        ZWrite Off
        ZTest Always
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                return tex2D(_MainTex, i.uv) * _Color;
            }
            ENDCG
        }
    }
    FallBack Off
}
