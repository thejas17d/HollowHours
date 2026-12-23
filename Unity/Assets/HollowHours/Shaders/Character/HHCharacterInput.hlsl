// Hollow Hours - shared inputs for HollowHours/Character (survivor skin, cloth, face and hair). Owner: character.
// One CBUFFER for every pass -> SRP Batcher compatible. Texture packing (built by tools/blender/character/build_survivors.py):
//   Cloth mask: R metallic, G AO, B wet absorption (how much the fabric soaks up rain), A smoothness
//   Skin  mask: R blood flush / thin skin: lips, cheeks, nose, ears (painted by pack_unity_character.py), G baked AO, B cavity (0.5 = flat), A smoothness
//   Face  mask: A smoothness (eyes glossy, brows/lashes matte; A > 0.8 = eyeball -> catch-light), G = 1
//   Hair: no mask (white); albedo alpha = strand coverage; optional vertex colours (_HairVertexColor): R occlusion,
//         G per-card random (highlight shift), A coverage (soft hairline) - written by tools/blender/character/hair_cards.py
#ifndef HH_CHARACTER_INPUT_INCLUDED
#define HH_CHARACTER_INPUT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
// declares _BaseMap/_BumpMap/_EmissionMap (+ samplers), Alpha(), SampleAlbedoAlpha(), SampleNormal()
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"

CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    half4 _BaseColor;
    half4 _SSSColor;
    half4 _HairSpecColor;
    half4 _FlushColor;
    half _Cutoff;
    half _Metallic;
    half _Smoothness;
    half _OcclusionStrength;
    half _BumpScale;
    half _DetailNormalScale;
    half _DetailTiling;
    half _ScatterWidth;
    half _CavityStrength;
    half _SpecularLevel;
    half _FlushStrength;
    half _SheenStrength;
    half _HairStrandAxis;
    half _HairShiftPrimary;
    half _HairShiftSecondary;
    half _HairExpPrimary;
    half _HairExpSecondary;
    half _HairSpecStrength;
    half _HairVertexColor;
    half _HairEdgeFade;
    half _WetResponse;
    half _WetDarken;
    half _EyeGlint;
CBUFFER_END

TEXTURE2D(_MaskMap);         SAMPLER(sampler_MaskMap);
TEXTURE2D(_DetailNormalMap); SAMPLER(sampler_DetailNormalMap);

// Rain state shared with the environment shaders (HollowHours/WetLit, global set by visuals): 0 = raining (default), 1 = dry.
float _HH_Dryness;

half HHC_RainAmount()
{
    return saturate(1.0h - (half)_HH_Dryness);
}

#endif
