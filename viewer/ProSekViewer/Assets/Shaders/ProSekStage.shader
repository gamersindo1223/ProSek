Shader "ProSek/Stage"
{
    // Substitute for the game's `Sekai/Live/*` and `Sekai/SekaiRP/*` shaders.
    //
    // Those ship precompiled for Android with their source stripped, so a desktop
    // build cannot run them. Their materials, however, use the standard Unity
    // property set, and the stage artwork is pre-lit: every surface either samples
    // a baked light map or is a `Brightness/*` material that is emissive by design.
    // So this shader is unlit — albedo times vertex colour times the baked light
    // map — which reproduces the authored look far better than re-lighting a stage
    // that was never meant to be lit at runtime.
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _LightMapTex ("Light Map", 2D) = "white" {}
        _EmissionColor ("Emission", Color) = (0,0,0,0)
        _EmissionTex ("Emission Map", 2D) = "white" {}
        _Intensity ("Emission Intensity", Float) = 1
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.5
        _Mode ("Mode (0 opaque, 1 cutout, 2 blend)", Float) = 0
        _VertexColor ("Use Vertex Colour", Float) = 1
    }

    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        ZWrite On
        Cull Back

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
            half _Mode;
            half _VertexColor;

            // Global, set from script: the song's ambient colour from its light
            // timeline, so stage brightness and mood follow the live.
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
                // Stage meshes tint through vertex colour; character meshes carry
                // shading masks there instead, which would colour the model wrongly.
                albedo *= lerp(fixed4(1,1,1,1), i.color, _VertexColor);

                // Baked light map, sampled on the second UV set like the game does.
                // Materials that carry one are pre-lit; the rest use their albedo.
                fixed3 lightMap = tex2D(_LightMapTex, i.uv2).rgb;
                half hasLightMap = step(0.001, dot(lightMap, fixed3(1,1,1)) / 3.0);
                albedo.rgb *= lerp(fixed3(1,1,1), lightMap, hasLightMap);

                // Unlit surfaces would otherwise read as pure black, which the
                // game avoids by lighting the stage with its own lights.
                albedo.rgb *= _Ambient.rgb;

                albedo.rgb += tex2D(_EmissionTex, i.uv).rgb * _EmissionColor.rgb * _Intensity;

                if (_Mode > 0.5 && _Mode < 1.5)
                {
                    clip(albedo.a - _Cutoff);
                    albedo.a = 1;
                }
                else if (_Mode > 1.5)
                {
                    clip(albedo.a - 0.001);
                }

                return albedo;
            }
            ENDCG
        }
    }
    FallBack Off
}
