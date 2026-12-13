Shader "ProSek/CharacterShadow"
{
    // Exact Gamma-space companion for `Sekai/Live/Character/Shadow` and
    // `Sekai/Live/Character/Shadow-Directional` projected floor shadow quads.
    Properties
    {
        _MainTex ("Shadow Mask", 2D) = "white" {}
        _Color ("Shadow Color", Color) = (0,0,0,0.45)
        _Alpha ("Shadow Alpha", Range(0,1)) = 1.0
        _IsDirectional ("Is Directional Shadow", Float) = 0
        _DirectionalShadowSrcBlend ("Directional Src Blend", Float) = 5
    }

    SubShader
    {
        Tags { "Queue"="Transparent-50" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha, Zero One
        ZWrite Off
        ZTest LEqual
        Cull Off
        Offset -1, -1

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            half _Alpha;
            half _IsDirectional;
            half _DirectionalShadowSrcBlend;
            half _SekaiRenderingReflectionPass;

            struct appdata
            {
                float4 vertex : POSITION;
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
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                // Do not draw floor shadow quads into the planar reflection pass
                clip(0.5 - _SekaiRenderingReflectionPass);

                fixed4 tex = tex2D(_MainTex, i.uv);
                if (_IsDirectional > 0.5)
                {
                    // Exact Sekai/Live/Character/Shadow-Directional luminance-weighted alpha
                    half maxC = max(tex.r, max(tex.g, tex.b));
                    half minC = min(tex.r, min(tex.g, tex.b));
                    half a = saturate((maxC + minC) * 0.5 * _Color.a * tex.a * _Alpha);
                    half3 rgb = tex.rgb * _Color.rgb;
                    if (_DirectionalShadowSrcBlend > 1.5 && _DirectionalShadowSrcBlend < 2.5)
                    {
                        rgb *= a;
                    }
                    fixed4 outDir = fixed4(rgb, a);
                    UNITY_APPLY_FOG(i.fogCoord, outDir);
                    return outDir;
                }

                // Exact Sekai/Live/Character/Shadow radial soft floor blob
                half alpha = saturate(tex.a * _Color.a * _Alpha);
                fixed4 outCol = fixed4(_Color.rgb, alpha);
                UNITY_APPLY_FOG(i.fogCoord, outCol);
                return outCol;
            }
            ENDCG
        }
    }
    FallBack Off
}
