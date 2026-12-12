Shader "ProSek/MeshFlarePara"
{
    // Exact 3D quad shader matching decompiled `Sekai/Live/MeshFlarePara`
    // (`live_pv/model/mesh_flare_para/common`) and `MeshFlareParaController`:
    //   SV_Target0.rgb = tex.rgb * _FlareColor.rgb
    //   SV_Target0.a   = tex.a   * _FlareAlphaScale
    // with dynamic hardware Blend [_FlareBlendSrc] [_FlareBlendDst] and ZTest [_FlareZTest].
    Properties
    {
        _MainTex ("MainTex", 2D) = "white" {}
        _FlareColor ("Color", Color) = (0,0,0,1)
        _FlareAlphaScale ("Alpha Scale", Float) = 1
        _FlareMultiply ("Multiply Keyword", Float) = 0
        _FlareBlendSrc ("Blend Src", Float) = 5
        _FlareBlendDst ("Blend Dst", Float) = 1
        _FlareZTest ("ZTest", Float) = 8
    }

    SubShader
    {
        Tags { "Queue"="Transparent+3" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend [_FlareBlendSrc] [_FlareBlendDst], Zero One
        ZWrite Off
        ZTest [_FlareZTest]
        Cull Off

        Pass
        {
            Name "SEKAI_MESH_FLARE_PARA"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            half4 _FlareColor;
            half _FlareAlphaScale;
            half _FlareMultiply;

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
                half4 tex = tex2D(_MainTex, i.uv);
                half3 rgb = tex.rgb * _FlareColor.rgb;
                half a = saturate(tex.a * _FlareAlphaScale);
                if (_FlareMultiply > 0.5)
                {
                    rgb = lerp(half3(1.0, 1.0, 1.0), rgb, a);
                }
                return fixed4(rgb, a);
            }
            ENDCG
        }
    }
    FallBack Off
}
