// Hollow Hours - soft contact shadow under a character (owner: character). Multiplies the ground under the feet, hips
// and head with soft ellipses whose centres come from the skeleton every frame (ContactShadow.cs, MaterialPropertyBlock).
// Our night scenes have no realtime shadows for characters (lightmaps + probes), so without this they float.
// One quad per character, transparent queue, multiply blend, depth-tested against the ground, no depth write.
Shader "HollowHours/ContactShadow"
{
    Properties
    {
        _Strength("Strength", Range(0, 1)) = 0.72
        _Tint("Shadow Tint", Color) = (0.10, 0.10, 0.12, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-60" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "ContactShadow"
            Tags { "LightMode" = "UniversalForward" }
            Blend DstColor Zero
            ZWrite Off
            ZTest LEqual
            Cull Off
            Offset -2, -2

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _Strength;
                half4 _Tint;
            CBUFFER_END
            // xyz = world centre on the ground, w = radius (m). x = hips (wide, soft), y/z = feet, w = head (prone poses)
            float4 _HHBlob0, _HHBlob1, _HHBlob2, _HHBlob3;
            float4 _HHBlobFade;   // per blob opacity (height above ground)

            struct A { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct V { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            V Vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            half Blob(float3 p, float4 b, half fade)
            {
                float2 d = (p.xz - b.xz) / max(b.w, 1e-3);
                half r = (half)dot(d, d);
                half a = saturate(1.0h - r);
                return a * a * fade;   // smooth quadratic falloff, darkest in the centre
            }

            half4 Frag(V i) : SV_Target
            {
                half body = Blob(i.positionWS, _HHBlob0, _HHBlobFade.x);
                half feet = max(Blob(i.positionWS, _HHBlob1, _HHBlobFade.y), Blob(i.positionWS, _HHBlob2, _HHBlobFade.z));
                half head = Blob(i.positionWS, _HHBlob3, _HHBlobFade.w);
                half occ = saturate(body * 0.55h + feet * 0.75h + head * 0.5h) * _Strength;
                return half4(lerp(half3(1.0h, 1.0h, 1.0h), _Tint.rgb, occ), 1.0h);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
