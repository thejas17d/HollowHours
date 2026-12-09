// Hollow Hours — Last Train window glass (owner: train). Transparent, double sided.
// Tinted glass + reflection probe (a night window is a dark mirror of the lit car) + rain on the outside that
// reacts to the train speed: drops bead when slow, streak backwards when fast (_HH_Speed01), fades in the tunnel
// (_HH_RainAmount). Passing lights glint in the water. UVs come from object space (no unwrap needed):
// side glass uses (z, y), front glass (_Front = 1) uses (x, y) and its drops run upwards at speed.
Shader "HollowHours/TrainGlass"
{
    Properties
    {
        _Tint("Tint (rgb) / Base Alpha (a)", Color) = (0.05, 0.08, 0.08, 0.12)
        _Reflect("Reflection", Range(0, 2)) = 0.9
        _RainStrength("Rain on Glass", Range(0, 1)) = 1
        [Toggle] _Front("Front windscreen", Float) = 0
        [Toggle] _PowerAffects("Reflection follows interior power", Float) = 1
        [NoScaleOffset] _RainDrops("Drops (RG normal, A coverage)", 2D) = "black" {}
        [NoScaleOffset] _RainStreaks("Streaks (A)", 2D) = "black" {}
        _DropScale("Drop tiling (per m)", Float) = 1.6
        _StreakScale("Streak tiling (per m)", Float) = 1.1
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "ForwardGlass"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float4 _Tint;
                float _Reflect;
                float _RainStrength;
                float _Front;
                float _PowerAffects;
                float _DropScale;
                float _StreakScale;
            CBUFFER_END
            TEXTURE2D(_RainDrops); SAMPLER(sampler_RainDrops);
            TEXTURE2D(_RainStreaks); SAMPLER(sampler_RainStreaks);
            #include "HHTrainCommon.hlsl"

            struct A { float4 positionOS : POSITION; float3 normalOS : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vv
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 positionOS : TEXCOORD2;
                float3 normalOS : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Vv Vert(A i)
            {
                Vv o = (Vv)0;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                o.positionOS = i.positionOS.xyz;
                o.normalOS = i.normalOS;
                return o;
            }

            half4 Frag(Vv i, bool front : SV_IsFrontFace) : SV_Target
            {
                float3 N = normalize(i.normalWS) * (front ? 1.0 : -1.0);
                float3 V = GetWorldSpaceNormalizeViewDir(i.positionWS);
                // outside-facing normal in object space decides which face is "outside" (rain is on the outside)
                // windscreen / end glass (faces +-Z in object space) uses (x, y); side glass uses (z, y)
                bool isFront = _Front > 0.5 || abs(i.normalOS.z) > abs(i.normalOS.x);
                float2 uv = isFront ? i.positionOS.xy : float2(i.positionOS.z, i.positionOS.y);
                float s = saturate(_HH_Speed01);
                float t = _HH_Time;

                // streaks: rotate so the streak texture's +x runs along the airflow
                float2 dir = isFront ? normalize(float2(0.15, 0.3 + 1.6 * s)) : normalize(float2(-2.8 * s, -1.0 + 0.55 * s));
                float2 perp = float2(-dir.y, dir.x);
                float2 st = float2(dot(uv, dir), dot(uv, perp)) * _StreakScale;
                st.x -= t * (0.12 + 1.6 * s);
                half streak = SAMPLE_TEXTURE2D(_RainStreaks, sampler_RainStreaks, st).a;
                float2 st2 = float2(dot(uv, dir), dot(uv, perp)) * _StreakScale * 1.7 + float2(0.37, 0.61);
                st2.x -= t * (0.2 + 2.3 * s);
                streak = max(streak, SAMPLE_TEXTURE2D(_RainStreaks, sampler_RainStreaks, st2).a * 0.7);
                // beaded drops (stay when slow, mostly blown off when fast)
                float2 du = uv * _DropScale * (isFront ? 1.8 : 1.0) + float2(0, -floor(t * 0.25) * 0.173);
                half4 drop = SAMPLE_TEXTURE2D(_RainDrops, sampler_RainDrops, du);
                half dropAmt = smoothstep(isFront ? 0.6h : 0.45h, 0.95h, drop.a) * lerp(0.85h, 0.15h, s);   // small crisp beads, mostly blown off at speed
                half rain = _RainStrength * max(_HH_RainAmount, 0.25);   // glass stays wet a while in the tunnel
                half water = saturate(max(dropAmt, streak * (0.25 + 0.45 * _HH_RainAmount)) * rain);

                // perturb the normal by the drop shape
                float3 tN = float3((drop.rg - 0.5) * 0.7 * dropAmt * rain, 0);
                float3 Nw = normalize(N + (isFront ? float3(tN.x, tN.y, 0) : float3(0, tN.y, tN.x)) * 0.8);

                half NdotV = saturate(abs(dot(N, V)));
                half fres = 0.04 + 0.96 * pow(1.0 - NdotV, 5.0);
                float3 R = reflect(-V, Nw);
                half3 refl = GlossyEnvironmentReflection(R, i.positionWS, 0.04h, 1.0h);
                half power = lerp(1.0h, lerp(_HH_DarkLevel, 1.0h, _HH_Power), _PowerAffects);
                refl *= _Reflect * power;

                // glints of passing lights in the water
                half3 glint = 0;
                int count = (int)_HH_PL_Count;
                [loop] for (int k = 0; k < HH_MAX_PL; k++)
                {
                    if (k >= count) break;
                    float3 Lv = _HH_PL_Pos[k].xyz - i.positionWS;
                    float d2 = dot(Lv, Lv);
                    float att = HH_Atten(d2, _HH_PL_Pos[k].w);
                    if (att <= 0.0) continue;
                    float3 L = Lv * rsqrt(max(d2, 1e-4));
                    half sp = pow(saturate(dot(reflect(-L, Nw), V)), 24.0);
                    half sc = saturate(dot(L, Nw) * 0.5 + 0.5);
                    glint += _HH_PL_Col[k].rgb * att * (sp * 0.15 * dropAmt + sc * 0.004 * water);   // tiny sparkle on beads only, faint sheen on streaks
                }

                // clear water: barely any opacity of its own, reads through its highlights (refl + glints)
                half a = saturate(_Tint.a + fres * 0.3 + water * 0.06);
                half3 col = _Tint.rgb * _Tint.a + refl * (0.14 + fres + water * 0.25) + min(glint, 0.35h) + water * 0.006;
                return half4(col, a);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
