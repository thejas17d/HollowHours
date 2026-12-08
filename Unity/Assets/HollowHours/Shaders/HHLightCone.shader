// Hollow Hours — cheap fake volumetric light cone (rain-lit air under a lamp).
// Additive, unlit, double-sided open cone mesh. No depth texture needed: brightness fades toward the
// silhouette (fresnel), toward the cone's end (UV.y 0 at lamp -> 1 at end) and when the camera is close,
// and falling rain streaks scroll through it. Colour = vertex colour * _Intensity. Fog-aware.
Shader "HollowHours/LightCone"
{
    Properties
    {
        _Intensity("Intensity", Range(0, 4)) = 1
        _EdgePower("Edge Softness", Range(0.5, 6)) = 2
        _FalloffPower("Length Falloff", Range(0.5, 4)) = 1.6
        _NearFade("Near Fade Start (m)", Float) = 0.6
        _NearFadeRange("Near Fade Range (m)", Float) = 2.0
        _RainAmount("Rain Streaks", Range(0, 1)) = 0.55
        _RainSpeed("Rain Speed", Float) = 2.2
        [NoScaleOffset] _SurfaceMaps("Surface Maps (HH, G = streaks)", 2D) = "grey" {}
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "LightCone"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Intensity;
                float _EdgePower;
                float _FalloffPower;
                float _NearFade;
                float _NearFadeRange;
                float _RainAmount;
                float _RainSpeed;
            CBUFFER_END
            TEXTURE2D(_SurfaceMaps); SAMPLER(sampler_SurfaceMaps);
            float _HH_Dryness;

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; half4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : TEXCOORD1; float3 positionWS : TEXCOORD2; float3 normalWS : TEXCOORD3; UNITY_VERTEX_OUTPUT_STEREO };

            V vert(A i)
            {
                V o = (V)0;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexPositionInputs p = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionCS = p.positionCS;
                o.positionWS = p.positionWS;
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                o.uv = i.uv;
                o.color = i.color;
                return o;
            }

            half4 frag(V i) : SV_Target
            {
                float3 toCam = _WorldSpaceCameraPos - i.positionWS;
                float dist = length(toCam);
                half ndv = abs(dot(normalize(i.normalWS), toCam / max(dist, 1e-4)));
                half edge = pow(ndv, _EdgePower);
                half along = saturate(i.uv.y);
                half lenFade = smoothstep(0.0h, 0.12h, along) * pow(1.0h - along, _FalloffPower);
                half nearFade = saturate((dist - _NearFade) / max(_NearFadeRange, 0.01));
                float2 suv = float2(i.uv.x * 7.0, i.positionWS.y * 0.3 + _Time.y * _RainSpeed);
                half rain = SAMPLE_TEXTURE2D(_SurfaceMaps, sampler_SurfaceMaps, suv).g;
                half rainy = saturate(1.0h - _HH_Dryness);
                half k = edge * lenFade * nearFade * (1.0h - _RainAmount * rainy + _RainAmount * rainy * rain * 2.2h);
                half3 c = i.color.rgb * (_Intensity * k);
                c = MixFogColor(c, half3(0, 0, 0), InitializeInputDataFog(float4(i.positionWS, 1), 0));
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
