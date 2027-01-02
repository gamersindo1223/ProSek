Shader "Hidden/ProSek/PhotoBackdrop"
{
    Properties
    {
        _MainTex ("Local image", 2D) = "white" {}
        _Mode ("Image, sky, panorama", Float) = 0
        _Rotation ("Sky rotation", Float) = 0
        _Cover ("Crop", Vector) = (1,1,0,0)
        _Tint ("Matte", Color) = (0,0,0,1)
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off Fog { Mode Off }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float _Mode, _Rotation;
            float4 _Cover;
            half4 _Tint;
            struct Varyings
            {
                float4 pos : SV_POSITION;
                float3 direction : TEXCOORD0;
                float4 screen : TEXCOORD1;
            };
            Varyings vert(float4 vertex : POSITION)
            {
                Varyings o;
                o.pos = UnityObjectToClipPos(vertex);
                o.direction = vertex.xyz;
                o.screen = ComputeScreenPos(o.pos);
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                float2 uv = (i.screen.xy / i.screen.w - 0.5) * _Cover.xy + 0.5;
                float3 dir = normalize(i.direction);
                if (_Mode > 1.5)
                {
                    uv.x = frac(0.5 + atan2(dir.x, dir.z) / (2 * UNITY_PI) + _Rotation);
                    uv.y = 0.5 + asin(clamp(dir.y, -1.0, 1.0)) / UNITY_PI;
                }
                else if (_Mode > 0.5)
                {
                    half3 horizon = half3(0.84, 0.90, 0.95);
                    half3 pole = dir.y > 0 ? half3(0.14, 0.38, 0.68) : half3(0.18, 0.21, 0.28);
                    return half4(lerp(horizon, pole, sqrt(abs(dir.y))), 0);
                }
                half4 image = tex2D(_MainTex, uv);
                return half4(lerp(_Tint.rgb, image.rgb, image.a), 0);
            }
            ENDCG
        }
    }
}
