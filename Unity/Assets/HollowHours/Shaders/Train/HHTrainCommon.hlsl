// Hollow Hours — Last Train shared globals (owner: train). Set every frame by HollowHours.World.TrainWorld / PassingLights.
#ifndef HH_TRAIN_COMMON_INCLUDED
#define HH_TRAIN_COMMON_INCLUDED

// interior power: 1 = lights on, 0 = dead. _HH_DarkLevel = what is left of the baked interior light when dead.
float _HH_Power;
float _HH_DarkLevel;
float4 _HH_DarkTint;          // rgb tint of the residual (emergency) light
// passing lights (world lamps scrolling past; nearest to the camera), up to 8
#define HH_MAX_PL 8
float4 _HH_PL_Pos[HH_MAX_PL]; // xyz world position, w = 1 / range^2
float4 _HH_PL_Col[HH_MAX_PL]; // rgb = colour * intensity
float _HH_PL_Count;
// window apertures (object space of a car): x = glass plane |x|, y = car length, z = mask height (m)
float4 _HH_WinParams;
TEXTURE2D(_HH_WinMask); SAMPLER(sampler_HH_WinMask);
// train headlight (lights the world ahead of car 1)
float4 _HH_HeadPos;           // xyz, w = range
float4 _HH_HeadDir;           // xyz, w = cos(outer half angle)
float4 _HH_HeadCol;           // rgb intensity
// rain on windows
float _HH_Speed01;            // speed / 125 km/h
float _HH_RainAmount;         // 0 tunnel .. 1 open air
float _HH_Time;

// Window mask: fraction of light from 'lightOS' that reaches 'posOS' through a side window of the car (object space).
float HH_WindowMask(float3 posOS, float3 lightOS)
{
    float plane = _HH_WinParams.x;
    float side = lightOS.x >= 0 ? 1.0 : -1.0;
    // exterior skin (side walls outside the glass plane, roof, underframe) sees the lamp directly
    if (posOS.x * side > plane + 0.01 || posOS.y > 2.42 || posOS.y < -0.03) return 1.0;
    if (abs(lightOS.x) < plane + 0.02) return 0.0;      // light above/below the car body: roof and floor block it
    float denom = lightOS.x - posOS.x;
    float t = (side * plane - posOS.x) / (abs(denom) < 1e-4 ? 1e-4 : denom);
    if (t < 0.0 || t > 1.0) return 0.0;
    float3 p = posOS + (lightOS - posOS) * t;
    float2 uv = float2(-p.z / _HH_WinParams.y, p.y / _HH_WinParams.z);
    if (any(uv < 0.0) || any(uv > 1.0)) return 0.0;
    return SAMPLE_TEXTURE2D_LOD(_HH_WinMask, sampler_HH_WinMask, uv, 0).r;
}

float HH_Atten(float d2, float invR2)
{
    float f = saturate(1.0 - d2 * invR2);
    return f * f / max(d2, 0.35);
}

#endif
