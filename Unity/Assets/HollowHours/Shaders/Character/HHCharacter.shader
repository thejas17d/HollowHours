// Hollow Hours - survivor character shader for URP 17 (Unity 6). Hand-written HLSL. Owner: character.
// One shader, three lighting models (material keyword via _Model):
//   Cloth - URP-style PBR + soft fabric sheen + rain darkening/sheen driven by the mask's wet-absorption channel
//           (also used for the face parts: eyes / brows / lashes, with alpha clip)
//   Skin  - pre-integrated-style wrapped diffuse tinted by a scatter colour (cheap subsurface look), diffuse normal
//           softened toward the geometric normal, two-lobe GGX specular with cavity occlusion, tiled pore detail normal
//   Hair  - Kajiya-Kay two-lobe anisotropic highlight along the strands, wrapped diffuse, alpha clip / alpha-to-coverage
// Lighting: main light + shadows, additional lights (per pixel / per vertex / Forward+ cluster loop), light probes
// (SH or APV), reflection probes (blend + box projection + Forward+), SSAO, fog. Passes: ForwardLit, ShadowCaster,
// DepthOnly, DepthNormals. SRP Batcher compatible.
Shader "HollowHours/Character"
{
    Properties
    {
        [KeywordEnum(Cloth, Skin, Hair)] _Model("Model", Float) = 0
        [MainTexture] _BaseMap("Albedo (A = coverage)", 2D) = "white" {}
        [MainColor] _BaseColor("Color", Color) = (1,1,1,1)
        [NoScaleOffset] _MaskMap("Mask (see HHCharacterInput.hlsl)", 2D) = "white" {}
        _Metallic("Metallic (x mask R, cloth)", Range(0, 1)) = 1
        _Smoothness("Smoothness (x mask A)", Range(0, 1.5)) = 1
        _OcclusionStrength("Occlusion", Range(0, 1)) = 1
        [Toggle(_NORMALMAP)] _UseNormalMap("Use Normal Map", Float) = 0
        [Normal][NoScaleOffset] _BumpMap("Normal Map", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1
        [Toggle(_DETAIL)] _UseDetail("Use Detail Normal", Float) = 0
        [Normal][NoScaleOffset] _DetailNormalMap("Detail Normal (tiled)", 2D) = "bump" {}
        _DetailNormalScale("Detail Normal Scale", Range(0, 2)) = 0.35
        _DetailTiling("Detail Tiling", Float) = 24

        [Header(Skin)]
        _SSSColor("Scatter Colour", Color) = (0.9, 0.32, 0.18, 1)
        _ScatterWidth("Scatter Width", Range(0, 1)) = 0.55
        _CavityStrength("Cavity", Range(0, 1)) = 0.6
        _SpecularLevel("Specular F0", Range(0, 0.08)) = 0.028
        _FlushColor("Flush Colour (cheeks/lips/ears)", Color) = (0.86, 0.42, 0.38, 1)
        _FlushStrength("Flush Strength (x mask R)", Range(0, 2)) = 0.6

        [Header(Cloth)]
        _SheenStrength("Fabric Sheen", Range(0, 1)) = 0.25

        [Header(Hair)]
        [Enum(V Strands, 0, U Strands, 1, Down The Head, 2)] _HairStrandAxis("Strand Direction", Float) = 2
        _HairSpecColor("Highlight Colour", Color) = (0.85, 0.8, 0.75, 1)
        _HairShiftPrimary("Primary Shift", Range(-1, 1)) = 0.08
        _HairShiftSecondary("Secondary Shift", Range(-1, 1)) = -0.12
        _HairExpPrimary("Primary Exponent", Range(1, 400)) = 160
        _HairExpSecondary("Secondary Exponent", Range(1, 200)) = 28
        _HairSpecStrength("Highlight Strength", Range(0, 2)) = 0.45
        [ToggleUI] _HairVertexColor("Vertex Colours (R occlusion, G highlight shift, A coverage)", Float) = 0
        _HairEdgeFade("Edge-on Fade (sheet hair; 0 = off)", Range(0, 8)) = 0

        [Header(Eyes)]
        _EyeGlint("Eye Catch-light (face parts)", Range(0, 4)) = 0

        [Header(Rain)]
        _WetResponse("Wet Response", Range(0, 1)) = 0.6
        _WetDarken("Wet Darkening", Range(0, 1)) = 0.35

        [Header(Surface)]
        [Toggle(_ALPHATEST_ON)] _AlphaClip("Alpha Clip", Float) = 0
        _Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
        [ToggleUI] _AlphaToMask("Alpha To Coverage", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "IgnoreProjector" = "True" "Queue" = "Geometry" }
        LOD 300

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            Cull [_Cull]
            AlphaToMask [_AlphaToMask]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex HHCVertex
            #pragma fragment HHCFragment

            #pragma shader_feature_local _MODEL_CLOTH _MODEL_SKIN _MODEL_HAIR
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _DETAIL
            #pragma shader_feature_local_fragment _ALPHATEST_ON

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ REFLECTION_PROBE_ROTATION
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer

            #include "HHCharacterInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 texcoord : TEXCOORD0;
            #if defined(_MODEL_HAIR) || defined(_MODEL_CLOTH)   // cloth model: eyelid shadow on the face parts (pass 2)
                half4 color : COLOR;
            #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                half4 tangentWS : TEXCOORD3;
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                half4 fogFactorAndVertexLight : TEXCOORD4;
            #else
                half fogFactor : TEXCOORD4;
            #endif
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                float4 shadowCoord : TEXCOORD5;
            #endif
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 6);
            #ifdef USE_APV_PROBE_OCCLUSION
                float4 probeOcclusion : TEXCOORD7;
            #endif
            #if defined(_MODEL_HAIR) || defined(_MODEL_CLOTH)
                half4 color : COLOR;   // card hair: R occlusion (roots / inner layers), G per-card random, A coverage (hairline fade)
            #endif
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings HHCVertex(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs vertexInput = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInput = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                half fogFactor = 0;
                #if !defined(_FOG_FRAGMENT)
                    fogFactor = ComputeFogFactor(vertexInput.positionCS.z);
                #endif
                output.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
            #if defined(_MODEL_HAIR) || defined(_MODEL_CLOTH)
                output.color = _HairVertexColor > 0.5h ? input.color : half4(1.0h, 0.5h, 0.0h, 1.0h);
            #endif
                output.normalWS = normalInput.normalWS;
                real sign = input.tangentOS.w * GetOddNegativeScale();
                output.tangentWS = half4(normalInput.tangentWS.xyz, sign);
                OUTPUT_SH4(vertexInput.positionWS, output.normalWS.xyz, GetWorldSpaceNormalizeViewDir(vertexInput.positionWS), output.vertexSH, output.probeOcclusion);
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                half3 vertexLight = VertexLighting(vertexInput.positionWS, normalInput.normalWS);
                output.fogFactorAndVertexLight = half4(fogFactor, vertexLight);
            #else
                output.fogFactor = fogFactor;
            #endif
                output.positionWS = vertexInput.positionWS;
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                output.shadowCoord = GetShadowCoord(vertexInput);
            #endif
                output.positionCS = vertexInput.positionCS;
                return output;
            }

            // ---- shading helpers -------------------------------------------------------------------------------
            struct HHCSurface
            {
                half3 albedo;
                half metallic;
                half smoothness;
                half occlusion;
                half scatter;     // skin: thin-skin / redness weight
                half cavity;      // skin: 0 = deep pore/crease, 1 = flat
                half wet;         // 0..1
                half3 nSpec;      // shading normal (with detail)
                half3 nDiff;      // softened normal for diffuse (skin)
                half3 tangent;    // hair strand direction
                half shiftNoise;  // hair per-strand highlight jitter
            };

            float HHC_GGX(half roughness, half roughness2, float3 n, float3 l, float3 v)
            {
                float3 h = SafeNormalize(l + v);
                float NoH = saturate(dot(n, h));
                half LoH = half(saturate(dot(l, h)));
                float d = NoH * NoH * (roughness2 - 1.0) + 1.00001f;
                half LoH2 = LoH * LoH;
                float s = roughness2 / ((d * d) * max(0.1h, LoH2) * (roughness * 4.0h + 2.0h));
            #if REAL_IS_HALF
                s = s - HALF_MIN;
                s = clamp(s, 0.0, 1000.0);
            #endif
                return s;
            }

            half3 HHC_Direct(BRDFData brdf, HHCSurface s, Light light, half3 viewWS)
            {
                half3 L = light.direction;
                half atten = light.distanceAttenuation * light.shadowAttenuation;
                half3 radiance = light.color * atten;
            #if defined(_MODEL_SKIN)
                // wrapped diffuse, wider in the red channel -> soft red terminator (cheap subsurface scattering)
                half NdotLd = dot(s.nDiff, L);
                half3 w = _ScatterWidth * lerp(half3(0.25h, 0.25h, 0.25h), _SSSColor.rgb, 0.6h + 0.4h * s.scatter);
                half3 diff = saturate((NdotLd + w) / (1.0h + w));
                diff = diff * diff * (3.0h - 2.0h * diff); // S-curve: keeps the lit side close to Lambert, softens the terminator
                half NdotL = saturate(dot(s.nSpec, L));
                float spec = 0.85 * HHC_GGX(brdf.roughness, brdf.roughness2, s.nSpec, L, viewWS)
                           + 0.15 * HHC_GGX(brdf.roughness * 0.45h, brdf.roughness2 * 0.2h, s.nSpec, L, viewWS);
                half specOcc = saturate(s.cavity * 1.6h - 0.1h);
                // pass 2: thin-skin translucency (ears, nostrils, lips glow red when back-lit by a lantern)
                half3 tL = SafeNormalize(L + s.nDiff * 0.35h);
                half bt = saturate(dot(viewWS, -tL)); bt *= bt; bt *= bt;
                half3 trans = _SSSColor.rgb * s.albedo * bt * (0.12h + 0.45h * s.scatter);
                return radiance * (brdf.diffuse * diff + trans + brdf.specular * (half)spec * NdotL * specOcc);
            #elif defined(_MODEL_HAIR)
                half NdotL = dot(s.nSpec, L);
                half diff = saturate(NdotL * 0.6h + 0.4h);
                half3 H = SafeNormalize(L + viewWS);
                half3 t1 = SafeNormalize(s.tangent + s.nSpec * (_HairShiftPrimary + s.shiftNoise));
                half3 t2 = SafeNormalize(s.tangent + s.nSpec * (_HairShiftSecondary + s.shiftNoise));
                half th1 = dot(t1, H), th2 = dot(t2, H);
                half k1 = pow(saturate(sqrt(max(0.0h, 1.0h - th1 * th1))), _HairExpPrimary * (1.0h + s.wet));
                half k2 = pow(saturate(sqrt(max(0.0h, 1.0h - th2 * th2))), _HairExpSecondary);
                half dirAtten = smoothstep(-1.0h, 0.0h, th1);
                half3 spec = (k1 * _HairSpecColor.rgb + k2 * s.albedo * 0.7h) * dirAtten * _HairSpecStrength * (1.0h + s.wet)
                           * lerp(0.25h, 1.0h, s.cavity);
                return radiance * (s.albedo * diff * (1.0h - brdf.reflectivity) + spec * saturate(NdotL + 0.25h));
            #else
                half NdotL = saturate(dot(s.nSpec, L));
                float spec = HHC_GGX(brdf.roughness, brdf.roughness2, s.nSpec, L, viewWS);
                return radiance * NdotL * (brdf.diffuse + brdf.specular * (half)spec);
            #endif
            }

            void HHCFragment(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC, out half4 outColor : SV_Target0
            #ifdef _WRITE_RENDERING_LAYERS
                , out uint outRenderingLayers : SV_Target1
            #endif
            )
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            #ifdef LOD_FADE_CROSSFADE
                LODFadeCrossFade(input.positionCS);
            #endif
                float2 uv = input.uv;
                half4 albedoAlpha = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap));
                half alpha = albedoAlpha.a * _BaseColor.a;
            #if defined(_MODEL_HAIR)
                alpha *= input.color.a;
                // sheet-built hair (Saki's swoop): faces seen edge-on draw as thin dark lines - fade them out
                if (_HairEdgeFade > 0.0h)
                    alpha *= saturate(abs(dot(normalize(input.normalWS), GetWorldSpaceNormalizeViewDir(input.positionWS))) * _HairEdgeFade);
            #endif
            #if defined(_ALPHATEST_ON)
                alpha = AlphaDiscard(alpha, _Cutoff);
            #else
                alpha = 1.0h;
            #endif
                half4 mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, uv);

                // tangent frame (two-sided parts flip on back faces)
                half faceSign = IS_FRONT_VFACE(face, 1.0h, -1.0h);
                half3 nGeom = normalize(input.normalWS) * faceSign;
                half3 tGeom = normalize(input.tangentWS.xyz);
                half3 bGeom = input.tangentWS.w * cross(normalize(input.normalWS), tGeom);
                half3x3 tangentToWorld = half3x3(tGeom, bGeom, nGeom);
                half3 normalTS = half3(0.0h, 0.0h, 1.0h);
            #if defined(_NORMALMAP)
                normalTS = SampleNormal(uv, TEXTURE2D_ARGS(_BumpMap, sampler_BumpMap), _BumpScale);
            #endif
            #if defined(_DETAIL)
                half3 detailTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, uv * _DetailTiling), _DetailNormalScale);
                normalTS = BlendNormalRNM(normalTS, detailTS);
            #endif

                HHCSurface s = (HHCSurface)0;
                s.albedo = albedoAlpha.rgb * _BaseColor.rgb;
                s.nSpec = NormalizeNormalPerPixel(TransformTangentToWorld(normalTS, tangentToWorld));
                s.nDiff = s.nSpec;
                s.cavity = 1.0h;
                half rain = HHC_RainAmount() * _WetResponse;
                half upFacing = saturate(nGeom.y * 0.5h + 0.5h);

            #if defined(_MODEL_SKIN)
                s.metallic = 0.0h;
                s.scatter = mask.r;
                s.cavity = lerp(1.0h, saturate(mask.b * 2.0h), _CavityStrength);
                s.occlusion = LerpWhiteTo(mask.g, _OcclusionStrength);
                s.albedo *= lerp(1.0h, s.cavity, 0.35h);
                // blood flush where the skin map is already redder (lips, cheeks, ears, knuckles): livelier, less waxy
                half flush = saturate(mask.r * _FlushStrength);
                s.albedo = lerp(s.albedo, s.albedo * _FlushColor.rgb * 1.7h, flush);
                s.wet = rain * lerp(0.45h, 1.0h, upFacing);
                s.smoothness = lerp(mask.a * _Smoothness, 0.8h, s.wet * 0.55h);
                s.nDiff = normalize(lerp(s.nSpec, nGeom, 0.65h));
            #elif defined(_MODEL_HAIR)
                s.metallic = 0.0h;
                // vertex occlusion: darker roots and inner card layers (white when the mesh carries no colours)
                s.occlusion = lerp(1.0h, input.color.r, _OcclusionStrength);
                s.albedo *= lerp(0.55h, 1.0h, input.color.r);
                s.wet = rain;
                s.albedo *= 1.0h - _WetDarken * s.wet;
                s.smoothness = _Smoothness * 0.5h;
                half3 strand = (_HairStrandAxis > 0.5h && _HairStrandAxis < 1.5h) ? tGeom : bGeom;
                if (_HairStrandAxis > 1.5h)
                {
                    // strands fall down the head: object up projected on the surface -> the classic highlight band
                    // round the head; the UV direction only breaks the tie on the crown where up ~ normal
                    half3 up = normalize(mul((float3x3)UNITY_MATRIX_M, float3(0, 1, 0)));
                    strand = (up - nGeom * dot(up, nGeom)) + strand * 0.05h;
                }
                s.tangent = normalize(strand - nGeom * dot(strand, nGeom));
                half lum = dot(albedoAlpha.rgb, half3(0.3h, 0.59h, 0.11h));
                s.shiftNoise = (frac(lum * 7.31h) - 0.5h) * 0.5h + (input.color.g - 0.5h) * 0.3h;
                s.cavity = saturate(lum * 3.0h);   // hair: strand mask (dark gaps between strands get no highlight)
            #else
                s.metallic = mask.r * _Metallic;
                s.occlusion = LerpWhiteTo(mask.g, _OcclusionStrength);
                // pass 2: eye texels (face atlas, smoothness > 0.8) take the baked upper-lid / corner shadow from vertex R
                half eyeAO = lerp(1.0h, input.color.r, saturate((mask.a - 0.8h) * 12.5h));
                s.albedo *= eyeAO; s.occlusion *= eyeAO;
                s.wet = rain * mask.b * lerp(0.55h, 1.0h, upFacing);
                s.albedo *= 1.0h - _WetDarken * s.wet;
                half sm = mask.a * _Smoothness;
                s.smoothness = lerp(sm, max(sm, 0.62h), s.wet);
            #endif
                s.smoothness = saturate(s.smoothness);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.normalWS = s.nSpec;
                inputData.tangentToWorld = tangentToWorld;
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                inputData.shadowCoord = input.shadowCoord;
            #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                inputData.shadowCoord = TransformWorldToShadowCoord(inputData.positionWS);
            #else
                inputData.shadowCoord = float4(0, 0, 0, 0);
            #endif
            #ifdef _ADDITIONAL_LIGHTS_VERTEX
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactorAndVertexLight.x);
                inputData.vertexLighting = input.fogFactorAndVertexLight.yzw;
            #else
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
            #endif
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
            #if !defined(LIGHTMAP_ON) && (defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2))
                inputData.bakedGI = SAMPLE_GI(input.vertexSH, GetAbsolutePositionWS(inputData.positionWS), s.nDiff,
                    inputData.viewDirectionWS, input.positionCS.xy, input.probeOcclusion, inputData.shadowMask);
            #else
                inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.vertexSH, s.nDiff);
                inputData.shadowMask = SAMPLE_SHADOWMASK(input.staticLightmapUV);
            #endif

                BRDFData brdf;
                half brdfAlpha = 1.0h;
                InitializeBRDFData(s.albedo, s.metallic, half3(0, 0, 0), s.smoothness, brdfAlpha, brdf);
            #if defined(_MODEL_SKIN)
                brdf.specular = _SpecularLevel.xxx;
                brdf.diffuse = s.albedo * (1.0h - _SpecularLevel);
                brdf.reflectivity = _SpecularLevel;
                brdf.grazingTerm = saturate(s.smoothness + _SpecularLevel);
            #endif

                half4 shadowMask = CalculateShadowMask(inputData);
                AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(inputData.normalizedScreenSpaceUV, s.occlusion);
                uint meshRenderingLayers = GetMeshRenderingLayer();
                Light mainLight = GetMainLight(inputData, shadowMask, aoFactor);
                MixRealtimeAndBakedGI(mainLight, s.nDiff, inputData.bakedGI);

                // ---- indirect --------------------------------------------------------------------------------------
                half3 color;
            #if defined(_MODEL_HAIR)
                half3 reflectVector = reflect(-inputData.viewDirectionWS, s.nSpec);
                half3 env = GlossyEnvironmentReflection(reflectVector, inputData.positionWS, 0.55h, aoFactor.indirectAmbientOcclusion, inputData.normalizedScreenSpaceUV);
                color = inputData.bakedGI * s.albedo * aoFactor.indirectAmbientOcclusion + env * _HairSpecColor.rgb * _HairSpecStrength * 0.12h;
            #else
                BRDFData brdfCC = (BRDFData)0;
                color = GlobalIllumination(brdf, brdfCC, 0.0, inputData.bakedGI, aoFactor.indirectAmbientOcclusion, inputData.positionWS,
                    s.nSpec, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV);
            #endif
            #if defined(_MODEL_SKIN)
                // pass 2: coloured occlusion - light scattered in skin creases stays warm instead of going grey (waxy)
                color *= lerp(half3(1.0h, 1.0h, 1.0h), half3(1.0h, 0.70h, 0.60h), saturate(1.0h - s.occlusion) * 0.7h);
            #endif
            #if defined(_MODEL_CLOTH)
                // soft fabric sheen: grazing light picks up the ambient colour
                half NdotV = saturate(dot(s.nSpec, inputData.viewDirectionWS));
                half rim = pow(1.0h - NdotV, 4.0h);
                color += rim * _SheenStrength * inputData.bakedGI * (s.albedo * 0.5h + 0.5h) * aoFactor.indirectAmbientOcclusion;
            #endif

                // ---- direct ----------------------------------------------------------------------------------------
            #ifdef _LIGHT_LAYERS
                if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
            #endif
                    color += HHC_Direct(brdf, s, mainLight, inputData.viewDirectionWS);

            #if defined(_ADDITIONAL_LIGHTS)
                uint pixelLightCount = GetAdditionalLightsCount();
            #if USE_CLUSTER_LIGHT_LOOP
                [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
                {
                    CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
                    Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
            #ifdef _LIGHT_LAYERS
                    if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
            #endif
                        color += HHC_Direct(brdf, s, light, inputData.viewDirectionWS);
                }
            #endif
                LIGHT_LOOP_BEGIN(pixelLightCount)
                    Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
            #ifdef _LIGHT_LAYERS
                    if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
            #endif
                        color += HHC_Direct(brdf, s, light, inputData.viewDirectionWS);
                LIGHT_LOOP_END
            #endif
            #if defined(_ADDITIONAL_LIGHTS_VERTEX)
                color += inputData.vertexLighting * brdf.diffuse;
            #endif

            #if defined(_MODEL_CLOTH)
                // wet-eye catch-light: a tiny highlight from a virtual light just above the camera, scaled by the
                // local ambient so it never glows in a black room (eyes otherwise read dead under dim night light)
                half eyeMask = saturate((mask.a - 0.8h) * 12.5h) * _EyeGlint;
                if (eyeMask > 0.0h)
                {
                    half3 camUp = UNITY_MATRIX_V[1].xyz, camRight = UNITY_MATRIX_V[0].xyz;
                    half3 Lg = normalize(inputData.viewDirectionWS + camUp * 0.35h - camRight * 0.2h);
                    half glint = (half)HHC_GGX(0.06h, 0.0036h, s.nSpec, Lg, inputData.viewDirectionWS) * 0.04h;
                    half amb = dot(inputData.bakedGI, half3(0.3h, 0.59h, 0.11h)) + dot(mainLight.color, half3(0.3h, 0.59h, 0.11h)) * 0.1h;
                    color += eyeMask * glint * (0.1h + amb) * lerp(0.5h, 1.0h, input.color.r) * half3(0.95h, 0.97h, 1.0h);
                }
            #endif
            #if REAL_IS_HALF
                color = min(color, HALF_MAX);
            #endif
                color = MixFog(color, inputData.fogCoord);
                outColor = half4(color, alpha);
            #ifdef _WRITE_RENDERING_LAYERS
                outRenderingLayers = EncodeMeshRenderingLayer();
            #endif
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "HHCharacterInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include "HHCharacterInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_instancing
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include "HHCharacterInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
