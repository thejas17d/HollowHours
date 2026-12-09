// Hollow Hours — shared inputs + rain/grime surface model for HollowHours/WetLit.
// Reusable: include this from another URP shader, sample your own base surface into an HHSurface,
// then call HH_ApplyWeather(). See docs/SHADERS.md.
#ifndef HH_WET_INPUT_INCLUDED
#define HH_WET_INPUT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
// declares _BaseMap/_BumpMap/_EmissionMap (+samplers), Alpha(), SampleAlbedoAlpha(), SampleNormal(), SampleEmission()
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceInput.hlsl"

// Every per-material value lives in UnityPerMaterial (identical in all passes) -> SRP Batcher compatible.
CBUFFER_START(UnityPerMaterial)
    float4 _BaseMap_ST;
    float4 _BaseColor;
    float4 _EmissionColor;
    float4 _GrimeColor;
    float4 _RustColor;
    float _Cutoff;
    float _Metallic;
    float _Smoothness;
    float _OcclusionStrength;
    float _BumpScale;
    float _Wetness;
    float _Porosity;
    float _WetSmoothness;
    float _PuddleAmount;
    float _PuddleScale;
    float _RippleStrength;
    float _RippleScale;
    float _StreakAmount;
    float _GrimeAmount;
    float _GrimeScale;
    float _GroundGrime;
    float _GroundHeight;
    float _RustAmount;
    float _VertexMasks;
    float _EmissionGIScale;
CBUFFER_END

TEXTURE2D(_MaskMap);     SAMPLER(sampler_MaskMap);      // R metallic, G occlusion, B porosity, A smoothness
TEXTURE2D(_SurfaceMaps); SAMPLER(sampler_SurfaceMaps);  // R cloudy grime, G vertical streaks, B puddle field, A speckle
TEXTURE2D(_RippleMap);   SAMPLER(sampler_RippleMap);    // R ring falloff, GB direction, A time offset

// Globals (not per material). Both default to 0 = fully wet / full detail when nothing sets them.
// _HH_Dryness:   0 = raining (authored wetness), 1 = dry street.       (Shader.SetGlobalFloat)
// _HH_LowDetail: 1 = skip animated ripples and drips (Low quality).   (HollowHours.Rendering.QualityApplier)
float _HH_Dryness;
float _HH_LowDetail;

struct HHSurface
{
    half3 albedo;
    half  metallic;
    half  smoothness;
    half  occlusion;
    half  porosity;
    half3 normalWS;
};

// Animated rain-drop ring (S. Lagarde, "Water drop 2b – Dynamic rain and its effects", 2012).
half2 HH_Ripple(float2 uv, float2 dx, float2 dy, float t)
{
    half4 rp = SAMPLE_TEXTURE2D_GRAD(_RippleMap, sampler_RippleMap, uv, dx, dy);
    rp.yz = rp.yz * 2.0h - 1.0h;
    half dropFrac = frac(rp.w + t);
    half timeFrac = dropFrac - 1.0h + rp.x;
    half dropFactor = saturate(0.2h + 0.8h - dropFrac);
    half finalFactor = dropFactor * rp.x * sin(clamp(timeFrac * 9.0h, 0.0h, 3.0h) * PI);
    return rp.yz * finalFactor;
}

// vc = vertex colour: R grime, G puddle bias, B rust/edge wear, A rain exposure (0 sheltered .. 1 open sky).
// static_ = true in the Meta (lightmap baking) pass: no animation, no normals.
void HH_ApplyWeather(inout HHSurface s, float3 positionWS, half3 nGeom, half4 vc, bool static_)
{
    half4 m = (_VertexMasks > 0.5) ? vc : half4(0.5h, 0.35h, 0.3h, 1.0h);
    half up = nGeom.y;
    half vertical = saturate(1.0h - abs(up) * 1.4h);
    half upward = saturate(up * 3.3h - 2.3h);

    float2 uvTop = positionWS.xz;
    float2 uvSide = float2((abs(nGeom.x) > abs(nGeom.z)) ? positionWS.z : positionWS.x, positionWS.y);
    float2 uvPlane = (abs(up) > 0.5h) ? uvTop : uvSide;

    half4 sm = SAMPLE_TEXTURE2D(_SurfaceMaps, sampler_SurfaceMaps, uvPlane / max(_GrimeScale, 0.01));
    half streak = SAMPLE_TEXTURE2D(_SurfaceMaps, sampler_SurfaceMaps, uvSide * float2(0.35, 0.09)).g * vertical;

    // ---------------- grime: vertex amount x cloudy noise, dirt band near the ground, static streaks down walls
    half heightAbove = (half)(positionWS.y - _GroundHeight);
    half groundBand = saturate(1.0h - heightAbove / 0.9h);
    groundBand *= groundBand;
    half grime = m.r * _GrimeAmount * saturate(sm.r * 1.4h - 0.35h) * 0.75h
               + _GroundGrime * groundBand * (0.3h + sm.r * 0.7h) * vertical
               + streak * m.r * _GrimeAmount * 0.55h;
    grime = saturate(grime) * 0.8h;
    s.albedo = lerp(s.albedo, s.albedo * _GrimeColor.rgb, grime);
    s.smoothness *= lerp(1.0h, 0.6h, grime);
    s.occlusion *= lerp(1.0h, 0.8h, grime * groundBand);

    // ---------------- rust / edge wear (chamfer faces carry high B from Blender)
    half rust = saturate((m.b * _RustAmount - (1.0h - sm.a) - 0.12h) * 4.0h);
    half3 rustCol = _RustColor.rgb * (0.55h + 0.9h * sm.r);
    s.albedo = lerp(s.albedo, rustCol, rust);
    s.metallic *= 1.0h - rust;
    s.smoothness = lerp(s.smoothness, 0.18h, rust);
    s.porosity = lerp(s.porosity, 0.6h, rust);

    // ---------------- wetness
    half wetGlobal = saturate(1.0h - _HH_Dryness);
    half exposure = m.a;
    half wet = _Wetness * wetGlobal * exposure;
    wet = lerp(wet, wet * (0.35h + 0.65h * saturate(streak * 1.5h)), vertical);   // walls: water runs in streaks
    wet *= saturate(up * 2.0h + 1.4h);                                            // undersides stay dry

    half puddle = 0.0h;
    half drips = 0.0h;
    half lowDetail = _HH_LowDetail;
    float t = _Time.y;
    if (upward > 0.001h)
    {
        half field = SAMPLE_TEXTURE2D(_SurfaceMaps, sampler_SurfaceMaps, uvTop / max(_PuddleScale, 0.01)).b;
        half p = field * 0.72h + m.g * 0.4h;
        puddle = smoothstep(0.57h, 0.63h, p) * upward * _PuddleAmount * wetGlobal * exposure;
        // damp halo around standing water
        wet = max(wet, smoothstep(0.48h, 0.57h, p) * upward * _PuddleAmount * wetGlobal * exposure);
    }
    if (!static_ && lowDetail < 0.5 && vertical > 0.3h && wet > 0.01h)
    {
        float2 duv = uvSide * float2(0.9, 0.22) + float2(0.0, t * 0.35);
        half d = SAMPLE_TEXTURE2D(_SurfaceMaps, sampler_SurfaceMaps, duv).g;
        drips = saturate(d * 2.2h - 0.7h) * _StreakAmount * saturate(wet * 2.0h) * vertical;
    }

    half porosity = s.porosity * _Porosity;
    s.albedo *= 1.0h - porosity * 0.32h * saturate(wet * 1.25h);
    s.smoothness = lerp(s.smoothness, max(s.smoothness, _WetSmoothness), saturate(wet * 1.2h) * (1.0h - s.metallic * 0.5h));
    s.albedo *= 1.0h - drips * 0.2h;
    s.smoothness = lerp(s.smoothness, 0.95h, drips);
    s.albedo = lerp(s.albedo, s.albedo * 0.6h, puddle);
    s.smoothness = lerp(s.smoothness, 0.97h, puddle);
    s.metallic = lerp(s.metallic, 0.0h, puddle);
    s.occlusion = lerp(s.occlusion, 1.0h, puddle * 0.5h);

    if (static_)
        return;

    // water fills the micro relief: flatten the normal map toward the geometric normal
    s.normalWS = normalize(lerp(s.normalWS, nGeom, saturate(puddle + wet * upward * 0.35h)));

    // ---------------- animated rain ripples on upward faces (two layers, faded with distance)
    float2 ruv = uvTop * _RippleScale;
    float2 rdx = ddx(ruv), rdy = ddy(ruv);
    half camDist = (half)distance(positionWS, _WorldSpaceCameraPos);
    half rippleW = (0.25h + 0.75h * puddle) * upward * saturate(wet * 2.0h + puddle) * _RippleStrength
                 * saturate(1.0h - (camDist - 8.0h) / 10.0h);
    if (lowDetail < 0.5 && rippleW > 0.001h)
    {
        half2 r1 = HH_Ripple(ruv, rdx, rdy, t * 0.9);
        half2 r2 = HH_Ripple(ruv * 1.37 + float2(0.37, 0.61), rdx * 1.37, rdy * 1.37, t * 0.9 + 0.5);
        half2 rip = (r1 + r2) * rippleW;
        s.normalWS = normalize(s.normalWS + half3(rip.x, 0.0h, rip.y));
    }
}

#endif
