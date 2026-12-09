# Hollow Hours shaders (owner: visuals)

Everything is in `Unity/Assets/HollowHours/Shaders/`. Hand-written HLSL for URP 17.6 (Unity 6000.6). All three
shaders work with the SRP Batcher: every material property is in `UnityPerMaterial`, so one shader with many
materials batches well. They build for Android on Vulkan and GLES3.

| Shader | File | Use |
|---|---|---|
| `HollowHours/WetLit` | `HHWetLit.shader` + `HHWetInput.hlsl` | Every opaque surface in a rainy scene (PBR + rain + grime) |
| `HollowHours/DecalMultiply` | `HHDecalMultiply.shader` | Grime decal quads: rain streaks under sills, rust runs, stains, soot, moss |
| `HollowHours/LightCone` | `HHLightCone.shader` | Fake volumetric beams under lamps (additive, no depth texture) |
| `HollowHours/WetReflection` | `HHWetReflection.shader` | Streaks of light reflected in the wet street that turn to face the viewer (mobile stand-in for SSR) |

## HollowHours/WetLit

A metallic-workflow PBR surface (URP `UniversalFragmentPBR`) with weather applied **before** lighting, so baked
GI, directional lightmaps and reflection probes all see the wet, rippled normal and the darker albedo.

### What it supports
- Passes: `UniversalForward`, `ShadowCaster`, `DepthOnly`, `DepthNormals` (URP pass includes), and a custom
  `Meta` pass. The Meta pass sends grime, rust and static wet darkening to the lightmapper, so bounce light
  matches the surface. Emission bakes if the material's GI flag is `BakedEmissive`.
- Baked GI: lightmaps (`LIGHTMAP_ON`, `DIRLIGHTMAP_COMBINED`, bicubic sampling, shadowmask / subtractive
  keywords), light probes (SH, per-vertex or mixed), Adaptive Probe Volumes (`ProbeVolumeVariants.hlsl`), and
  `DYNAMICLIGHTMAP_ON`.
- Reflection probes: blending, box projection, the Forward+ probe atlas, probe rotation.
- Lights: main light with shadows (cascades, soft-shadow quality levels), additional lights (per-vertex,
  per-pixel, Forward+ cluster loop `_CLUSTER_LIGHT_LOOP`), light cookies, light layers, SSAO keyword.
- Fog (linear, exp and exp2; URP's dynamic fog branch), GPU instancing, LOD cross-fade, foveated rendering,
  rendering layers.

### Limits (not implemented)
- No **GBuffer** pass: forward and Forward+ only. The project's URP renderer is forward.
- No **MotionVectors** pass: TAA and motion blur would treat these surfaces as static. URP's default motion
  vector fallback still covers camera motion.
- No URP **DBuffer decals** (`_DBUFFER_MRT*`): use `HollowHours/DecalMultiply` meshes instead.
- No `DEBUG_DISPLAY` (the Rendering Debugger material views) and no DOTS / BatchRendererGroup instancing.
- Opaque only: no alpha-clip or transparent mode. Use URP/Lit for glass.
- The Meta pass treats weather as static: no ripples or drips, which are animated.

### Inputs
| Property | Meaning |
|---|---|
| `_BaseMap`, `_BaseColor` | Albedo × tint |
| `_MaskMap` (keyword `_MASKMAP`) | **R** metallic, **G** AO, **B** porosity (0..1, how much the surface darkens when wet), **A** DRY smoothness. When a mask is present, set `_Metallic` = 1, `_Smoothness` = 1 and `_Porosity` = 1. These then act as multipliers. |
| `_BumpMap` (keyword `_NORMALMAP`), `_BumpScale` | Tangent-space normal map |
| `_EmissionMap`, `_EmissionColor` (keyword `_EMISSION`) | HDR emission |
| `_EmissionGIScale` | Extra multiplier on emission in the Meta pass only. Signs and frosted glass can then light the bake harder than they glow on screen (signs 2.2, izakaya glass 2.0, lit windows 1.5) |
| `_Wetness` | Maximum wetness of a fully rain-exposed surface (0..1). Streets 1, walls 0.5–0.6, sheltered glass 0.3 |
| `_Porosity` | Darkening when wet. Multiplied with mask B |
| `_WetSmoothness` | Smoothness that wet areas reach (0.86) |
| `_PuddleAmount`, `_PuddleScale` | Standing water on upward faces (0 = none). The world-space puddle field is metres per repeat |
| `_RippleStrength`, `_RippleScale` | Animated raindrop rings on upward faces (per metre). Fade out between 8 and 18 m from the camera |
| `_StreakAmount` | Water running down vertical faces (animated) |
| `_GrimeColor`, `_GrimeAmount`, `_GrimeScale` | Multiply-tint grime, masked by vertex R and cloudy noise |
| `_GroundGrime`, `_GroundHeight` | Dirt / splash band on walls up to ~0.9 m above `_GroundHeight` (world Y) |
| `_RustColor`, `_RustAmount` | Rust and edge wear where vertex B is high (chamfers and metal parts) |
| `_VertexMasks` | 1 = read the vertex-colour masks below. 0 = constant defaults (0.5, 0.35, 0.3, 1). Use 0 for meshes without authored colours |
| `_SurfaceMaps` | Shared `Art/Generated/hh_surface.png` (linear): R cloudy grime, G vertical streaks, B puddle field, A speckle |
| `_RippleMap` | Shared `Art/Generated/hh_ripple.png` (linear): R ring falloff, GB ring direction, A time offset |

### Vertex-colour mask convention
The vertex colours are raw bytes, not colour. Blender writes the "Col" byte-colour attribute through
`color_srgb`, so the stored bytes are the values. Unity passes them through unchanged. Keep FBX mesh compression
off.

| Channel | Meaning | Typical |
|---|---|---|
| R | Grime amount | 0.2 clean glass … 0.9 alley walls near the ground |
| G | Puddle bias: raises the puddle field in dips, gutters and low spots | 0.35 flat, up to 1 in gutters |
| B | Rust / edge wear | 0 painted plaster, 0.6–0.9 steel, ~1 on chamfer faces of painted metal |
| A | Rain exposure (0 = fully sheltered under eaves and canopies … 1 = open sky). Ray-traced in Blender | |

Meshes with no authored colours: set `_VertexMasks` = 0 (or paint white with A = 1).

### Globals
| Global | Set by | Effect |
|---|---|---|
| `_HH_Dryness` | Gameplay / weather (`Shader.SetGlobalFloat`) | 0 = raining (default), 1 = dry. Fades all wetness, puddles and ripples |
| `_HH_LowDetail` | `HollowHours.Rendering.QualityApplier` (Low preset) | 1 = skip animated ripples and wall drips |

### Reusing it (e.g. the train)
1. Create a material with shader `HollowHours/WetLit`. Assign `_SurfaceMaps` = `hh_surface.png` and
   `_RippleMap` = `hh_ripple.png` from `Assets/HollowHours/Art/Generated/`. Import both as **linear** (sRGB off).
2. Textured surface: assign the albedo, normal and mask, and set `_Metallic` = `_Smoothness` = `_Porosity` = 1.
   Keywords `_NORMALMAP` and `_MASKMAP` must be enabled when you set the material from code, because there is no
   custom ShaderGUI.
3. Interior (train car): `_Wetness` 0 and `_PuddleAmount` 0. Keep the grime. Exterior skin: `_Wetness` ~0.7,
   `_StreakAmount` 0.6, `_RustAmount` 0.5.
4. Without vertex-colour masks, set `_VertexMasks` = 0.
5. Custom HLSL: include `HHWetInput.hlsl` (it declares the CBUFFER and textures). Fill an `HHSurface` and call
   `HH_ApplyWeather(s, positionWS, geometricNormalWS, vertexColor, false)` before lighting. If you change the
   CBUFFER, the shared ShadowCaster / DepthOnly passes need `_BaseMap_ST`, `_BaseColor` and `_Cutoff` to stay in
   it.

### Cost (estimate; profile on device)
On top of a URP/Lit fragment: 2–3 samples of `_SurfaceMaps`, plus 2 `_RippleMap` samples on upward faces
within 18 m and 1 extra sample on wet vertical faces. Branches are uniform or coherent per surface. On Low,
ripples and drips are skipped. No depth or opaque texture is needed.

## HollowHours/DecalMultiply
- Blend `DstColor Zero` (multiply), ZWrite off, `Offset -1,-1`, queue `Transparent-400`, so it draws after
  opaque geometry and before other transparents.
- `_BaseMap` = `decals_diff.png`, a 4×4 atlas (`decals_atlas.json`: streak_00..04, rust_00..02, stain_00..02,
  base_00/01, tide_00, soot_00, moss_00). White means no change.
- Strength = `_Strength` × vertex colour R. The decal fades to white in fog.
- Mesh quads sit 3–5 mm off the surface (build_alley.py `decal()` / `ground_decal()`).
- Unlit: the decal darkens the already-lit, lightmapped pixel. Keep these renderers out of GI and shadows
  (no ContributeGI, no shadow casting).

## HollowHours/LightCone
- Additive (`One One`), double-sided, no depth write. It needs neither the depth texture nor soft particles.
- Brightness = vertex colour (the light colour, from build_alley.py `light_cone()`) × `_Intensity` × a soft
  silhouette term (`_EdgePower`) × length falloff along UV.y (0 at the lamp, 1 at the cone's end) × a fade when
  the camera is close (`_NearFade`, `_NearFadeRange`). Rain streaks scroll through it (`_RainAmount`,
  `_RainSpeed`; uses `_SurfaceMaps` G).
- Fades to black in fog and with `_HH_Dryness` (fewer drops in the beam).
- Cost: one texture sample per pixel. It overdraws only where the cones are, so keep cones slim. They are
  disabled on Low by `AtmosphereQuality`.

## HollowHours/WetReflection
- CityTestBuilder makes one quad per bright point or spot light in the alley, all in one mesh (`WetReflections`,
  one draw call). The four vertices of a quad sit at the light's foot. UV0 holds the corner, UV1 holds
  (half width, light height), and the vertex colour is the light colour × strength.
- The vertex shader puts the streak at the mirror point between the light and the camera and stretches it
  toward the camera. Like a real reflection on wet asphalt, it always points at the viewer.
- Fragment: a soft profile, broken up by the shared puddle field and speckle. It is brighter in puddles
  (`_PuddleBoost`), fades with distance (`_FadeStart`/`_FadeEnd`), fog and `_HH_Dryness`.
- Limits: the streak is not occluded by props standing between the light and the street. It assumes a flat
  street (the light's foot height). The renderer must not be static-batched, because its vertices move in the
  shader; the builder sets large mesh bounds.

## Atmosphere (scene side, CityTestBuilder)
`RainFX` root with `HollowHours.Rendering.AtmosphereQuality`. Particle rates scale 100 / 70 / 45 % for
High / Medium / Low, and mist and light cones are off on Low. It contains:
- `Rain`: 2200/s stretched streaks.
- `RainSplashes`: 700/s.
- `Drips`: emitted from the `DR_###a/b` eave and canopy edge markers, with a collision splash sub-emitter.
- `Mist`: ≤14 huge faint camera-faded puffs.

`Rain`, `RainSplashes` and `Mist` carry `FollowXZ`, which re-acquires `Camera.main` every frame. The CameraRig's
camera must be tagged `MainCamera`.

## Technique credits
Ripple animation after Sébastien Lagarde, "Water drop 2b – Dynamic rain and its effects" (2012); technique only,
procedural texture. All shader code and generated textures are original to this project.
