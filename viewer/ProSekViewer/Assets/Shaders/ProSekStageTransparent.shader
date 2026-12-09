Shader "ProSek/StageTransparent"
{
    // Alpha-blended companion to ProSek/Stage for transparent stage, glass,
    // smoke, screen, curtain, ribbon, and particle materials
    // (`*Transparent*`, `*AlphaBlend*`, `*Smoke*`, etc.).
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _LightMapTex ("Light Map", 2D) = "white" {}
        _EmissionColor ("Emission", Color) = (0,0,0,0)
        _EmissionTex ("Emission Map", 2D) = "white" {}
        _Intensity ("Emission Intensity", Float) = 1
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.001
        _VertexColor ("Use Vertex Colour", Float) = 1
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            sampler2D _LightMapTex;
            sampler2D _EmissionTex;
            fixed4 _Color;
            fixed4 _EmissionColor;
            half _Intensity;
            half _Cutoff;
            half _VertexColor;
            fixed4 _Ambient;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;
                fixed4 color : COLOR;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.uv2 = v.uv2;
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 albedo = tex2D(_MainTex, i.uv) * _Color;
                albedo *= lerp(fixed4(1,1,1,1), i.color, _VertexColor);

                fixed3 lightMap = tex2D(_LightMapTex, i.uv2).rgb;
                half hasLightMap = step(0.001, dot(lightMap, fixed3(1,1,1)) / 3.0);
                albedo.rgb *= lerp(fixed3(1,1,1), lightMap, hasLightMap);
                albedo.rgb *= _Ambient.rgb;
                albedo.rgb += tex2D(_EmissionTex, i.uv).rgb * _EmissionColor.rgb * _Intensity;

                clip(albedo.a - _Cutoff);
                return albedo;
            }
            ENDCG
        }
    }
    FallBack Off
}
