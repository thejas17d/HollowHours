// Hollow Hours — view-dependent wet-street light reflections (mobile stand-in for SSR / planar reflections).
// One quad per light, built by CityTestBuilder. All four vertices sit at the light's foot on the ground;
// the vertex shader places the quad at the mirror point between the light and the camera and stretches it
// toward the camera (glossy wet asphalt), so the streak always points at the viewer like a real reflection.
//   POSITION  = light's foot on the ground (world, object transform must be identity)
//   TEXCOORD0 = corner: x -1..1 across, y 0..1 along
//   TEXCOORD1 = (half width m, light height above ground m)
//   COLOR     = light colour x strength (linear)
// Additive, fog-aware, fades with _HH_Dryness and is broken up by the shared puddle field so it reads as
// patchy wet asphalt rather than a clean stripe. One draw call for the whole street. SRP Batcher compatible.
Shader "HollowHours/WetReflection"
{
    Properties
    {
        _Intensity("Intensity", Range(0, 4)) = 0.6
        _Stretch("Stretch (m per m of light height)", Range(0.1, 3)) = 1.0
        _PuddleBoost("Puddle Boost", Range(0, 3)) = 1.4
        _PuddleScale("Puddle Field Size (m)", Float) = 7
        _FadeStart("Distance Fade Start (m)", Float) = 22
        _FadeEnd("Distance Fade End (m)", Float) = 40
        [NoScaleOffset] _SurfaceMaps("Surface Maps (HH)", 2D) = "grey" {}
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-390" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "WetReflection"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Off
            Offset -1, -1

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Intensity;
                float _Stretch;
                float _PuddleBoost;
                float _PuddleScale;
                float _FadeStart;
                float _FadeEnd;
            CBUFFER_END
            TEXTURE2D(_SurfaceMaps); SAMPLER(sampler_SurfaceMaps);
            float _HH_Dryness;

            struct A { float4 positionOS : POSITION; float2 corner : TEXCOORD0; float2 data : TEXCOORD1; half4 color : COLOR; };
            struct V { float4 positionCS : SV_POSITION; float2 corner : TEXCOORD0; half4 color : TEXCOORD1; float3 positionWS : TEXCOORD2; };

            V vert(A i)
            {
                V o = (V)0;
                float3 foot = TransformObjectToWorld(i.positionOS.xyz);
                float h = max(i.data.y, 0.2);
                float2 toCam = _WorldSpaceCameraPos.xz - foot.xz;
                float d = length(toCam);
                float2 t = toCam / max(d, 1e-3);
                float2 sideDir = float2(-t.y, t.x);
                float e = max(_WorldSpaceCameraPos.y - foot.y, 0.3);
                float mirror = d * h / (h + e);                       // specular point (perfect mirror)
                float halfLen = _Stretch * (0.25 + 0.15 * h) * (1.0 + d * 0.03);
                float s = mirror + (i.corner.y * 2.0 - 1.0) * halfLen;
                s = clamp(s, 0.0, max(d - 0.5, 0.0));                   // never past the viewer
                float w = i.data.x * (1.0 + d * 0.01);
                float2 p = foot.xz + t * s + sideDir * (i.corner.x * w);
                float3 pos = float3(p.x, foot.y, p.y);
                o.positionWS = pos;
                o.positionCS = TransformWorldToHClip(pos);
                o.corner = i.corner;
                // fade with distance and when the camera stands on the reflection
                half fade = saturate((_FadeEnd - d) / max(_FadeEnd - _FadeStart, 0.01)) * saturate((d - 0.8) / 1.5);
                o.color = i.color * (half)(fade * _Intensity);
                return o;
            }

            half4 frag(V i) : SV_Target
            {
                half across = exp(-i.corner.x * i.corner.x * 3.0h);
                half v = saturate(i.corner.y);
                half along = smoothstep(0.0h, 0.35h, v) * smoothstep(1.0h, 0.55h, v);
                half4 sm = SAMPLE_TEXTURE2D(_SurfaceMaps, sampler_SurfaceMaps, i.positionWS.xz / max(_PuddleScale, 0.01));
                half rough = SAMPLE_TEXTURE2D(_SurfaceMaps, sampler_SurfaceMaps, i.positionWS.xz * 0.9).a;
                half puddle = smoothstep(0.45h, 0.7h, sm.b);
                half breakup = lerp(0.12h + 0.55h * rough * rough, _PuddleBoost, puddle);
                // nothing right under the viewer's feet (reads as a glowing smear at the bottom of the screen)
                half camDist = (half)distance(i.positionWS.xz, _WorldSpaceCameraPos.xz);
                breakup *= saturate((camDist - 1.2h) / 3.0h);
                half rainy = saturate(1.0h - _HH_Dryness);
                half3 c = i.color.rgb * (across * along * breakup * rainy);
                c = MixFogColor(c, half3(0, 0, 0), InitializeInputDataFog(float4(i.positionWS, 1), 0));
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
