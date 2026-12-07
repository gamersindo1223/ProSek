Shader "ProSek/StageAdd"
{
    // Additive companion to ProSek/Stage, for the stage's glow materials
    // (`*Add*`, `light*`, `flare*`, `spotlight*`). Unlit and additive, which is
    // what those materials are authored to do.
    //
    // Most of these sprites carry no usable alpha: the textures ship as
    // ASTC_RGB_6x6 (no alpha channel at all) or as ETC2 with alpha pinned at 255.
    // The shape lives entirely in RGB - a bright core fading to black - which is
    // how additive light cards are normally drawn. `_AlphaFromLuma` rebuilds an
    // alpha from that luminance so the dark surround stops occluding the scene
    // behind the card; without it a beam card reads as a solid white slab.
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _EmissionColor ("Emission", Color) = (1,1,1,1)
        _Intensity ("Intensity", Float) = 1
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.01
        _VertexColor ("Use Vertex Colour", Float) = 1
        _AlphaFromLuma ("Alpha From Luma", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha One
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
            fixed4 _Color;
            fixed4 _EmissionColor;
            half _Intensity;
            half _Cutoff;
            half _VertexColor;
            half _AlphaFromLuma;

            // Global, set from script: the song's ambient colour from its light
            // timeline, so glows brighten and dim with the live.
            fixed4 _Ambient;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                fixed4 tex = tex2D(_MainTex, i.uv) * _Color;
                // Character vertex colours are shading masks, not tint; adding
                // them would darken the eye highlight this shader is also used
                // for, so characters switch them off the same way ProSek/Stage
                // does.
                tex *= lerp(fixed4(1,1,1,1), i.color, _VertexColor);

                // Alpha comes from the sprite's own brightness, before the
                // authored intensity is applied. Deriving it after intensity
                // would square a small `_Intensity` and make every beam vanish.
                half a;
                if (_AlphaFromLuma > 0.5)
                {
                    // Smoothstep rather than a straight luminance read: it keeps
                    // the soft edge of a beam while clearing the black surround
                    // that would otherwise blend as a grey wash.
                    a = saturate(max(tex.r, max(tex.g, tex.b)));
                    a = a * a * (3.0 - 2.0 * a);
                }
                else
                {
                    a = tex.a;
                    clip(a - _Cutoff);
                }

                tex.rgb *= _EmissionColor.rgb * _Intensity;
                tex.rgb *= _Ambient.rgb;
                return fixed4(tex.rgb, a);
            }
            ENDCG
        }
    }
    FallBack Off
}
