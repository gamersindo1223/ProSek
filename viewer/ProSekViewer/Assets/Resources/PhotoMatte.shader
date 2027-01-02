Shader "Hidden/ProSek/PhotoMatte"
{
    Properties
    {
        _MainTex ("Black plate", 2D) = "black" {}
        _White ("White plate", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex, _White;

            half4 frag(v2f_img i) : SV_Target
            {
                // Stage and character shaders store glow, not opacity, in the alpha channel.
                // B = C*a and W = C*a + (1-a). Work in the renderer's blend space and
                // unpremultiply before writing straight-alpha PNG. Keep additive lights too.
                half3 b = tex2D(_MainTex, i.uv).rgb;
                half3 d = saturate(tex2D(_White, i.uv).rgb - b);
                half a = max(1 - max(d.r, max(d.g, d.b)), max(b.r, max(b.g, b.b)));
                return half4(b / max(a, 0.0001h), a);
            }
            ENDCG
        }
    }
}
