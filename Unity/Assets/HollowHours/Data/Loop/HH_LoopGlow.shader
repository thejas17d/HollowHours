// Hollow Hours — additive light shafts / glows for the session loop (Lantern beacons, the red light).
// Unlit, additive, double-sided; HDR colour; fades along the mesh's V (bottom bright → top gone) and at grazing angles
// (soft cylinder edges); optional slow pulse. Fog-aware. Used by Loop/HubLanterns and Loop/RedLight via Data/Loop/LoopArt.
Shader "HollowHours/LoopGlow"
{
    Properties
    {
        [HDR] _Color ("Colour", Color) = (1, 0.4, 0.2, 1)
        _Fade ("Vertical fade (power)", Range(0.2, 6)) = 1.6
        _Edge ("Edge softness (fresnel power)", Range(0.2, 8)) = 2.0
        _Pulse ("Pulse amount", Range(0, 1)) = 0.15
        _PulseSpeed ("Pulse speed", Float) = 1.3
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+10" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Glow"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Fade, _Edge, _Pulse, _PulseSpeed;
            CBUFFER_END

            struct A { float4 pos : POSITION; float3 n : NORMAL; float2 uv : TEXCOORD0; };
            struct V { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 n : TEXCOORD1; float3 v : TEXCOORD2; half fog : TEXCOORD3; };

            V vert(A i)
            {
                V o;
                VertexPositionInputs p = GetVertexPositionInputs(i.pos.xyz);
                o.pos = p.positionCS;
                o.uv = i.uv;
                o.n = TransformObjectToWorldNormal(i.n);
                o.v = GetWorldSpaceViewDir(p.positionWS);
                o.fog = ComputeFogFactor(p.positionCS.z);
                return o;
            }

            half4 frag(V i) : SV_Target
            {
                half facing = abs(dot(normalize(i.n), normalize(i.v)));
                half edge = pow(saturate(facing), _Edge);
                half fade = pow(saturate(1.0 - i.uv.y), _Fade);
                half pulse = 1.0 - _Pulse + _Pulse * (0.5 + 0.5 * sin(_Time.y * _PulseSpeed * 6.2831));
                half3 c = _Color.rgb * (edge * fade * pulse * _Color.a);
                c = MixFogColor(c, half3(0, 0, 0), i.fog);
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
