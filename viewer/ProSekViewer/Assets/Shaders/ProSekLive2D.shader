Shader "ProSek/Live2D"
{
    // Drawable shader for the Live2D models (moc3 art meshes).
    //
    // Follows the reference renderer that ships with PurismCore: the texture is
    // tinted by the drawable's multiply colour, screen-blended with its screen
    // colour, faded by the drawable opacity, and output premultiplied. The blend
    // factors are set per material from script because they differ per drawable
    // (normal / additive / multiplicative), and a single shader with [_SrcBlend]
    // [_DstBlend] avoids three near-identical shader variants.
    //
    // Everything is drawn with ZTest Always and no depth write: the model is a
    // stack of flat layers whose order is the Core's render order, carried by
    // Renderer.sortingOrder, not by z.
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _MultiplyColor ("Multiply Color", Color) = (1,1,1,1)
        _ScreenColor ("Screen Color", Color) = (0,0,0,0)
        _Opacity ("Opacity", Range(0,1)) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
            "RenderType"="Transparent"
            "IgnoreProjector"="True"
            "PreviewType"="Plane"
        }
        Blend [_SrcBlend] [_DstBlend]
        Cull Off
        ZWrite Off
        ZTest Always
        Lighting Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            fixed4 _MultiplyColor;
            fixed4 _ScreenColor;
            half _Opacity;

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

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                c.rgb *= _MultiplyColor.rgb;
                // Screen blend, the same expression the Core's sample renderer
                // uses: result = a + b - a*b.
                c.rgb = c.rgb + _ScreenColor.rgb - c.rgb * _ScreenColor.rgb;
                c *= _Color;
                c.a *= _Opacity;

                // Premultiplied output; the material's blend factors are set to
                // match (One/OneMinusSrcAlpha, One/One, or DstColor/OneMinusSrcAlpha).
                return fixed4(c.rgb * c.a, c.a);
            }
            ENDCG
        }
    }
    FallBack Off
}
