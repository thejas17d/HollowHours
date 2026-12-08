// Hollow Hours — Last Train surface (owner: train). Hand-written HLSL for URP 17 (Unity 6).
// Used by the train (interior + exterior, lightmapped) and by the scrolling world kit (not lightmapped).
// Lighting = baked GI (lightmaps or light probes) * interior power  +  reflection probes  +  up to 8 "passing lights"
// (world lamps sliding past, window-masked for interior surfaces)  +  train headlight (world only)  +  emission.
// Vertex colour alpha: 1 = emission follows interior power (_PowerAffects), 0 = always lit.
// No realtime main/additional lights or shadows (the project bakes everything). SRP Batcher compatible.
Shader "HollowHours/TrainLit"
{
    Properties
    {
        [MainTexture] _BaseMap("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor("Color", Color) = (1,1,1,1)
        [NoScaleOffset] _MaskMap("Mask (R metal, G AO, A smooth)", 2D) = "white" {}
        _Metallic("Metallic", Range(0, 1)) = 0
        _Smoothness("Smoothness", Range(0, 1)) = 0.5
        _OcclusionStrength("Occlusion", Range(0, 1)) = 0.8
        [Normal][NoScaleOffset] _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1
        [HDR] _EmissionColor("Emission", Color) = (0,0,0,1)
        [NoScaleOffset] _EmissionMap("Emission Map", 2D) = "white" {}
        [Toggle] _PowerAffects("Follows Interior Power", Float) = 1
        [Toggle] _WindowMask("Interior (passing light through windows)", Float) = 1
        _PassingStrength("Passing Light Strength", Range(0, 4)) = 1
        _HeadlightStrength("Headlight Strength", Range(0, 4)) = 0
        _AmbientBoost("Ambient Boost", Range(0, 4)) = 1
        [Toggle] _UseFog("Fog", Float) = 1
        _WetGloss("Wet Gloss (world)", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "Queue" = "Geometry" }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            float4 _BaseColor;
            float4 _EmissionColor;
            float _Metallic;
            float _Smoothness;
            float _OcclusionStrength;
            float _BumpScale;
            float _PowerAffects;
            float _WindowMask;
            float _PassingStrength;
            float _HeadlightStrength;
            float _AmbientBoost;
            float _UseFog;
            float _WetGloss;
            float _Cutoff;
        CBUFFER_END
        TEXTURE2D(_MaskMap); SAMPLER(sampler_MaskMap);
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _EMISSION
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ USE_LEGACY_LIGHTMAPS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "HHTrainCommon.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 texcoord : TEXCOORD0;
                float2 staticLightmapUV : TEXCOORD1;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
            #if defined(_NORMALMAP)
                half4 tangentWS : TEXCOORD3;
            #endif
                half4 color : TEXCOORD4;
                half fogFactor : TEXCOORD5;
                float3 positionOS : TEXCOORD6;
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 7);
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexPositionInputs vi = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs ni = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                o.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
                o.normalWS = ni.normalWS;
            #if defined(_NORMALMAP)
                o.tangentWS = half4(ni.tangentWS.xyz, input.tangentOS.w * GetOddNegativeScale());
            #endif
                o.color = input.color;
                o.positionOS = input.positionOS.xyz;
                OUTPUT_LIGHTMAP_UV(input.staticLightmapUV, unity_LightmapST, o.staticLightmapUV);
            #if !defined(LIGHTMAP_ON)
                o.vertexSH = SampleSHVertex(o.normalWS);
            #endif
                o.fogFactor = ComputeFogFactor(vi.positionCS.z);
                o.positionWS = vi.positionWS;
                o.positionCS = vi.positionCS;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float2 uv = input.uv;
                half4 albedoAlpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
                half3 albedo = albedoAlpha.rgb * _BaseColor.rgb;
            #if defined(_MASKMAP)
                half4 mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, uv);
                half metallic = mask.r * _Metallic;
                half occlusion = LerpWhiteTo(mask.g, _OcclusionStrength);
                half smoothness = mask.a * _Smoothness;
            #else
                half metallic = _Metallic;
                half occlusion = 1.0h;
                half smoothness = _Smoothness;
            #endif
                float3 nGeom = normalize(input.normalWS);
                // world kit: wet look on up-facing surfaces
                smoothness = lerp(smoothness, 0.9h, _WetGloss * saturate(nGeom.y));
                albedo *= lerp(1.0h, 0.65h, _WetGloss * saturate(nGeom.y));
            #if defined(_NORMALMAP)
                half3 nTS = SampleNormal(uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), _BumpScale);
                float3 bit = input.tangentWS.w * cross(input.normalWS.xyz, input.tangentWS.xyz);
                half3 N = NormalizeNormalPerPixel(TransformTangentToWorld(nTS, half3x3(input.tangentWS.xyz, bit, input.normalWS.xyz)));
            #else
                half3 N = nGeom;
            #endif
                float3 posWS = input.positionWS;
                half3 V = GetWorldSpaceNormalizeViewDir(posWS);

                BRDFData brdf;
                half alpha = 1.0h;
                InitializeBRDFData(albedo, metallic, half3(0, 0, 0), smoothness, alpha, brdf);

                // baked lighting, scaled by interior power
                half power = lerp(1.0h, lerp(_HH_DarkLevel, 1.0h, _HH_Power), _PowerAffects);
                half3 powerTint = lerp(_HH_DarkTint.rgb, half3(1, 1, 1), _HH_Power);
                powerTint = lerp(half3(1, 1, 1), powerTint, _PowerAffects);
            #if defined(LIGHTMAP_ON)
                half3 bakedGI = SampleLightmap(input.staticLightmapUV, N);
            #else
                half3 bakedGI = SampleSHPixel(input.vertexSH, N) * _AmbientBoost;
            #endif
                bakedGI *= power * powerTint;
                half3 color = GlobalIllumination(brdf, bakedGI, occlusion, posWS, N, V) ;
                color *= lerp(1.0h, power, _PowerAffects * 0.5h);  // reflections of a dark car are dimmer too

                // passing lights
                float3 posOS = input.positionOS;
                int count = (int)_HH_PL_Count;
                [loop] for (int i = 0; i < HH_MAX_PL; i++)
                {
                    if (i >= count) break;
                    float3 Lv = _HH_PL_Pos[i].xyz - posWS;
                    float d2 = dot(Lv, Lv);
                    float att = HH_Atten(d2, _HH_PL_Pos[i].w);
                    if (att <= 0.0) continue;
                    if (_WindowMask > 0.5)
                    {
                        float3 lightOS = TransformWorldToObject(_HH_PL_Pos[i].xyz);
                        att *= HH_WindowMask(posOS, lightOS);
                        if (att <= 0.0) continue;
                    }
                    half3 L = (half3)(Lv * rsqrt(max(d2, 1e-4)));
                    color += LightingPhysicallyBased(brdf, _HH_PL_Col[i].rgb * _PassingStrength, L, att, N, V);
                }
                // headlight (spot) for the world ahead of the train
                if (_HeadlightStrength > 0.0)
                {
                    float3 Lv = _HH_HeadPos.xyz - posWS;
                    float d2 = dot(Lv, Lv);
                    half3 L = (half3)(Lv * rsqrt(max(d2, 1e-4)));
                    float cosA = dot(-L, _HH_HeadDir.xyz);
                    float cone = smoothstep(_HH_HeadDir.w, lerp(_HH_HeadDir.w, 1.0, 0.6), cosA);
                    float att = saturate(1.0 - d2 / (_HH_HeadPos.w * _HH_HeadPos.w)) / max(d2 * 0.02, 1.0) * cone;
                    color += LightingPhysicallyBased(brdf, _HH_HeadCol.rgb * _HeadlightStrength, L, att, N, V);
                }
            #if defined(_EMISSION)
                half3 emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, uv).rgb * _EmissionColor.rgb;
                emission *= lerp(1.0h, _HH_Power, _PowerAffects * input.color.a);
                color += emission;
            #endif
                if (_UseFog > 0.5)
                    color = MixFog(color, InitializeInputDataFog(float4(posWS, 1.0), input.fogFactor));
                return half4(color, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            struct A { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vv { float4 positionCS : SV_POSITION; };
            Vv DepthVert(A i) { Vv o; UNITY_SETUP_INSTANCE_ID(i); o.positionCS = TransformObjectToHClip(i.positionOS.xyz); return o; }
            half DepthFrag(Vv i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "Meta"
            Tags { "LightMode" = "Meta" }
            Cull Off
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MetaVert
            #pragma fragment MetaFrag
            #pragma shader_feature_local_fragment _MASKMAP
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature EDITOR_VISUALIZATION
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MetaInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
            struct MA { float4 positionOS : POSITION; float2 uv0 : TEXCOORD0; float2 uv1 : TEXCOORD1; float2 uv2 : TEXCOORD2; };
            struct MV
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            #ifdef EDITOR_VISUALIZATION
                float2 VizUV : TEXCOORD1;
                float4 LightCoord : TEXCOORD2;
            #endif
            };
            MV MetaVert(MA i)
            {
                MV o = (MV)0;
                o.positionCS = UnityMetaVertexPosition(i.positionOS.xyz, i.uv1, i.uv2);
                o.uv = TRANSFORM_TEX(i.uv0, _BaseMap);
            #ifdef EDITOR_VISUALIZATION
                UnityEditorVizData(i.positionOS.xyz, i.uv0, i.uv1, i.uv2, o.VizUV, o.LightCoord);
            #endif
                return o;
            }
            half4 MetaFrag(MV i) : SV_Target
            {
                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _BaseColor.rgb;
            #if defined(_MASKMAP)
                half4 mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, i.uv);
                half metallic = mask.r * _Metallic; half smoothness = mask.a * _Smoothness;
            #else
                half metallic = _Metallic; half smoothness = _Smoothness;
            #endif
                BRDFData brdf; half alpha = 1.0h;
                InitializeBRDFData(albedo, metallic, half3(0, 0, 0), smoothness, alpha, brdf);
                MetaInput m = (MetaInput)0;
                m.Albedo = brdf.diffuse + brdf.specular * brdf.roughness * 0.5;
            #if defined(_EMISSION)
                m.Emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, i.uv).rgb * _EmissionColor.rgb;
            #endif
            #ifdef EDITOR_VISUALIZATION
                m.VizUV = i.VizUV; m.LightCoord = i.LightCoord;
            #endif
                return UnityMetaFragment(m);
            }
            ENDHLSL
        }
    }
    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
