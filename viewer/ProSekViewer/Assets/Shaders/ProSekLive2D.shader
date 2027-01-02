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
        [HideInInspector] _MaskTex ("Clip atlas", 2D) = "white" {}
        [HideInInspector] _MaskMode ("0 off, 1 normal, -1 inverted, 2 write", Float) = 0
        [HideInInspector] _MaskUV ("Local XY to tile UV", Vector) = (1,1,0,0)
        [HideInInspector] _MaskTile ("Tile UV to atlas", Vector) = (1,1,0,0)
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
            "DisableBatching"="True" // mask coordinates use the original mesh space
        }
        Blend [_SrcBlend] [_DstBlend]
        Cull Off
        ZWrite Off
        ZTest Always
        Lighting Off

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _Color;
            fixed4 _MultiplyColor;
            fixed4 _ScreenColor;
            half _Opacity;
            sampler2D _MaskTex;
            float4 _MaskUV, _MaskTile;
            half _MaskMode;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 maskUV : TEXCOORD1;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.maskUV = v.vertex.xy * _MaskUV.xy + _MaskUV.zw;
                o.pos = UnityObjectToClipPos(v.vertex);
                if (_MaskMode > 1.5)
                {
                    // Direct clip coordinates, independent of the viewing/capture camera.
                    float2 p = (o.maskUV * _MaskTile.xy + _MaskTile.zw) * 2.0 - 1.0;
                    #if UNITY_UV_STARTS_AT_TOP
                        p.y = -p.y;
                    #endif
                    o.pos = float4(p, 0.5, 1.0);
                }
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);
                // One/OneMinusSrcAlpha accumulates the union of overlapping sources.
                // Mask art can be hidden as ordinary artwork: use its texture alpha.
                if (_MaskMode > 1.5)
                {
                    // Projection fits the visible target/source intersection. A
                    // larger source must never spill into another group's tile.
                    clip(min(i.maskUV, 1.0 - i.maskUV));
                    return c.aaaa;
                }
                if (_MaskMode != 0)
                {
                    float2 uv = saturate(i.maskUV) * _MaskTile.xy + _MaskTile.zw;
                    half coverage = tex2D(_MaskTex, uv).r;
                    if (any(i.maskUV < 0) || any(i.maskUV > 1)) coverage = 0;
                    c.a *= _MaskMode < 0 ? 1 - coverage : coverage;
                }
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
