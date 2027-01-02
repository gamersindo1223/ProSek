Shader "Hidden/ProSek/StageCues"
{
    Properties { _MainTex ("Scene", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _DistanceRange; // near, far, colour blend, strength
            float4 _HeightRange;   // low, high, far height, far offset
            float4 _FogAxis;       // xyz axis, additive mode
            float4 _NearColor, _FarColor, _Transition;
            float _LightIntensity;
            float3 _SekaiDirectionalLight;
            half4 _SekaiShadowColor;

            float ramp(float from, float to, float v)
            {
                float d = to - from;
                return abs(d) < 0.0001 ? step(from, v) : saturate((v - from) / d);
            }

            half4 frag(v2f_img i) : SV_Target
            {
                half4 scene = tex2D(_MainTex, i.uv);
                if (_DistanceRange.w > 0)
                {
                    float2 uv = i.uv;
                    #if UNITY_UV_STARTS_AT_TOP
                    if (_MainTex_TexelSize.y < 0) uv.y = 1 - uv.y;
                    #endif
                    float depth = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
                    float3 view = mul(unity_CameraInvProjection, float4(uv * 2 - 1, 1, 1)).xyz;
                    float3 ray = mul((float3x3)unity_CameraToWorld, view * (depth / max(abs(view.z), 1e-5)));
                    float dist = length(ray);
                    float d = ramp(_DistanceRange.x, _DistanceRange.y, dist);
                    float farBlend = ramp(_DistanceRange.x + _HeightRange.w, _DistanceRange.y + _HeightRange.w, dist);
                    float h = dot(_WorldSpaceCameraPos + ray, _FogAxis.xyz) - _HeightRange.z * farBlend;
                    float height = 1 - ramp(_HeightRange.x, _HeightRange.y, h);
                    float coverage = _FogAxis.w > 0.5 ? saturate(d + height) : d * height;
                    half3 fog = lerp(_NearColor.rgb, _FarColor.rgb, d * saturate(_DistanceRange.z));
                    float alignment = saturate(dot(-_SekaiDirectionalLight, ray / max(dist, 1e-5)));
                    fog += _LightIntensity * alignment * _SekaiShadowColor.rgb;
                    scene.rgb = lerp(scene.rgb, fog, saturate(_DistanceRange.w * coverage));
                }
                return lerp(scene, half4(_Transition.rgb, 0), saturate(_Transition.a));
            }
            ENDCG
        }
    }
    Fallback Off
}
