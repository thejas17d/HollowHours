// Hollow Hours — Last Train additive particle (owner: train): sparks from the breaker cabinet.
// Unlit, additive, vertex colour x soft round falloff (no texture needed), fog-aware. SRP Batcher compatible.
Shader "HollowHours/TrainAdditive"
{
    Properties
    {
        [HDR] _Color("Color", Color) = (4, 2.2, 0.8, 1)
        _Softness("Edge Softness", Range(0.5, 8)) = 2.5
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "ForwardAdd"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Softness;
            CBUFFER_END
            struct A { float4 positionOS : POSITION; half4 color : COLOR; float2 uv : TEXCOORD0; };
            struct Vv { float4 positionCS : SV_POSITION; half4 color : COLOR; float2 uv : TEXCOORD0; half fog : TEXCOORD1; };
            Vv Vert(A i)
            {
                Vv o;
                o.positionCS = TransformObjectToHClip(i.positionOS.xyz);
                o.color = i.color;
                o.uv = i.uv;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }
            half4 Frag(Vv i) : SV_Target
            {
                float2 d = i.uv * 2.0 - 1.0;
                half f = pow(saturate(1.0 - dot(d, d)), _Softness);
                half3 c = _Color.rgb * i.color.rgb * i.color.a * f;
                c *= 1.0 - saturate(1.0 - i.fog) * 0.85;   // fade into fog (additive: fade to black)
                return half4(c, 0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
