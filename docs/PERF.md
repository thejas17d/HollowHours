# Hollow Hours — performance pass (owner: review)

Target: Pixel 10a, assumed Tensor G4-class SoC (1× Cortex-X4, 3× A720, 4× A520; **Mali-G715 MC7 ~0.9 GHz**), Vulkan,
locked **30 fps** (33.3 ms) for 10-20 min sessions, so it has to be thermally sustained. This was done **without the device**.
Numbers come from builder budget logs (`logs/*.log`), the scene/prefab YAML, URP and Quality assets, texture metas, and reading
the shaders. Every figure is an estimate (±50 %), written to rank risks, not to replace a capture. Items marked **[device]**
need the profiling checklist at the end before anyone acts on them.

## 1. What a frame contains (from data)
| | Title | CityTest_Alley01 (free roam) | LastTrain (trial) |
|---|---|---|---|
| Opaque geometry | alley (backdrop) | 24 renderers, **~256 submeshes**, **154 K tris**, 31 materials (`[CityTest] budget`) | train **141 K tris / 238 submeshes / 10 mats** + world chunks: 13 live (ahead 380 m, behind 230 m), LOD0 2-50 K tris and 4-32 submeshes each (viaduct A/C ~35-40 K, station 50 K) → **~250-400 K world tris, ~300 world draws** |
| Characters | — | 1-6 × **27-34.5 K tris**, 2 SMRs, **9-11 material slots** each, 52 bones, 4 weights (High) → up to **207 K skinned tris, ~60 draws** | same |
| Lights | baked | 221 baked lights, 288 probes, 8 reflection probes, per-pixel additional lights High 2 / Med 1 / Low 0, **no realtime shadows** | 15 baked, 444 probes, 6 reflection probes; **8 "passing lights" + headlight evaluated in the shader** |
| Transparent | — | rain 3000 max (2200/s stretched), splash 800, drips 400, drip splashes 200, **mist 14 billboards of 5-9 m**, light cones, neon streaks, wet-reflection quads, decals (multiply) | rain 1600 max, sparks 300, train glass (rain streaks), LCDs, light cones |
| Draw calls (est., before culling) | ~300 (alley) + UI | **~330-380** | **~650-750** |
| Post | — | HDR R11G11B10, Bloom (half-res start, 6 iterations, HQ off), Tonemapping, ColorAdjustments, WhiteBalance, LiftGammaGain, Vignette, **FilmGrain** | same set |

## 2. Shader cost (read from source; per pixel)
| Shader | Tex samples | ALU (rough) | Notes |
|---|---|---|---|
| `HollowHours/WetLit` | base, mask, normal, emission + `_SurfaceMaps` ×3-4 (grime, streaks, puddle, drip) + ripple (grad) + **directional lightmap (2)** + reflection probes (blending → 2) ≈ **12-14** | ~250 | Covers almost the whole alley screen; likely **texture-bound**. `_HH_LowDetail` (Low only) removes ripples and drips |
| `HollowHours/TrainLit` | base, mask, normal, emission, lightmap(+dir), probe + **up to 8 window-mask samples** | ~100 + **9 × GGX (`LightingPhysicallyBased`) + 8 × `TransformWorldToObject`** ≈ 500-550 | The interior is ~70-85 % of the screen inside the train. The passing-light loop is dynamic (`[loop]`, `count` uniform) |
| `HollowHours/TrainGlass` | 2 streak + 1 drops + cubemap = 4 | ~150 (8-light loop with `pow(…,24)`) | Transparent; ~15-30 % of screen when looking out |
| `HHCharacter` | ~5 (+ detail) | URP PBR + skin/hair terms, Forward+ light loop | 6 characters × ~10 draws |
| LightCone / WetReflection / DecalMultiply | 1 / 2 / 1 | tiny | **Overdraw**: large additive or multiply quads |
| URP Particles/Unlit (rain, mist) | 1 | tiny | Mist billboards are big; rain streaks are 4-8 px wide |

Variants: WetLit/HHCharacter forward passes carry the full URP keyword set. URP stripping removes shadows, SSAO and cookies,
but **`m_SupportsLightLayers: 1` and `m_EnableLODCrossFade: 1` on all three tiers** double the remaining variant set.
`DYNAMICLIGHTMAP_ON`, `USE_LEGACY_LIGHTMAPS` and `LIGHTMAP_BICUBIC_SAMPLING` are kept by "Automatic" lightmap stripping
only if a scene uses them. There is **no shader/PSO warm-up** (`m_PreloadedShaders: []`, no GraphicsStateCollection).

## 3. URP tiers (`Assets/Settings/HH_URP_*.asset`, renderer `Mobile_Renderer`: Forward, Native RenderPass ON, depth priming off, no renderer features)
| | Low | Medium | High (default) |
|---|---|---|---|
| Render scale (2424×1080 → ) | 0.62 → 1503×670 (1.0 MP) | 0.72 → 1745×778 (1.36 MP) | **0.80 → 1939×864 (1.68 MP)** |
| MSAA / HDR | off / off | 2× / on | **4× / on** (R11G11B10) |
| Additional lights | off | per-pixel, 1/object | per-pixel, 2/object |
| Reflection probe blending | off | on | on |
| Texture mip limit | 1 (half res) | 0 | 0 |
| Depth / opaque texture | off | off | off (good: MSAA can resolve on-tile) |
| Light layers / LOD cross-fade / lens flares | **on** (unused → variants) | on | on |

MSAA on Mali is cheap **only if** the MSAA attachment is resolved on-tile and never stored (Native RenderPass helps). HDR +
post + render scale < 1 forces an intermediate target: MSAA colour → resolve → post → upscale blit. Whether URP 17.6 really
uses `Resolve` (not `StoreAndResolve`) with this setup is **[device]**: check the render pass in AGI.

## 4. Per-scene estimates on the Pixel 10a (High tier, 4 players)
| | Alley | LastTrain (inside a car) |
|---|---|---|
| GPU opaque fragment | 1.85 M px (1.68 MP ×1.1 overdraw) × ~13 fetches → **~7-9 ms** (texture-bound) | interior ALU ~550 ops/px → **~5-6 ms** + fetches ~2-3 ms |
| GPU transparent | mist + cones + reflections + decals + rain ≈ 2-3 screens of 1-2 fetch blending → **~2-3 ms** | glass + rain + cones → **~1-2 ms** |
| GPU vertex/tiler | ~360 K tris (alley + 4 chars) → ~1-2 ms (overlaps) | ~650-750 K tris → ~2-4 ms (overlaps) |
| GPU post + final blit | bloom ~1.5-2.5 ms, uber + grain ~1 ms, upscale blit to 2.6 MP ~0.5 ms → **~3-4 ms** | same |
| **GPU total** | **~13-17 ms** (cold) → ~18-24 ms after thermal throttling | **~12-16 ms** → ~17-22 ms throttled |
| CPU render thread | ~350 draws, SRP-Batched, ~40-60 SetPass → ~2-4 ms | **~700 draws, world chunks NOT SRP-batched (MaterialPropertyBlock)** → **~5-9 ms** |
| CPU main thread | 4-6 animators ~1 ms, NGO ~0.3-0.5 ms, scripts ~1 ms, particles ~0.5 ms, GC churn | + WorldScroller/PassingLights/TrainWorld ~0.5 ms, + Interactor 1 Hz scan spike |
| Memory (GPU, rough) | textures ~165 MB project-wide (ASTC 6×6 est.): **all 4 survivors' 2048² sets (~67 MB) are always resident** via SurvivorCatalog in Systems; alley lightmaps 3×2048² dir (~10 MB); RTs ~30 MB at 4× MSAA | train 8 MB + lightmaps 5 MB + chunks |

Conclusion: in steady state the GPU budget looks feasible at 30 fps, but with little thermal headroom on High. The more likely
causes of *missed frames* are **CPU render thread in LastTrain**, **first-use PSO/shader hitches** and **script spikes**
(Instantiate, 1 Hz scans, GC), not average GPU cost.

## 5. Top 10 risks to a locked 30 fps (ranked) and fixes
| # | Risk | Evidence | Fix (owner) | Expected gain | Needs device? |
|---|---|---|---|---|---|
| 1 | **Thermal throttling on High** (4× MSAA + HDR + 0.8 scale + 6-iteration bloom + film grain, 10-20 min sessions) | §3-4; no Adaptive Performance package (the URP flag is on but does nothing) | Default **Medium-plus**: scale 0.75, MSAA 2×, bloom downscale *Quarter* + maxIterations 4, film grain off on Medium. Keep High opt-in. Add a dynamic-resolution step-down (0.8→0.7) when `FrameTimingManager` GPU time > 26 ms for 2 s (lead/visuals) | −3-5 ms GPU; sustained 30 instead of 30→24 after ~10 min | **[device]** 15-min soak |
| 2 | **LastTrain CPU render thread**: ~700 draws, and every world-chunk renderer gets a `MaterialPropertyBlock` (`WorldChunk.ApplyLighting`), which makes it **SRP-Batcher incompatible** | `World/WorldChunk.cs:29-50`; budgets: chunks 4-32 submeshes | (lead/train) drop the MPB: put the world ambient in 3 globals (`Shader.SetGlobalVector`) read by TrainLit when `_WorldAmbient` is on, or bake it into the kit materials. Merge each chunk's meshes by material in the builder (~25 → ~6-8 draws). Trim `behind` 230 → ~120 m (only the rear cab sees it) | −2-4 ms render thread, −40 % world draws | **[device]** Frame Debugger "SRP: not compatible" |
| 3 | **First-use hitches** (Vulkan PSO creation, shader variant upload): sparks, red LCDs, detach, crash, FPP toggle, new chunk kinds, survivor spawn | `m_PreloadedShaders: []`, no warm-up code | (lead) Record a `GraphicsStateCollection` (Unity 6) in a dev run of each scene, ship it, `WarmUp` during the 3.5 s black fade at trial start. Strip light layers + LOD cross-fade (unused) to halve variants | removes 20-150 ms spikes | **[device]** spikes in Profiler "Shader.CreateGPUProgram / PSO" |
| 4 | **TrainLit passing-light loop**: up to 8 GGX + 8 window-mask fetches + 8 `TransformWorldToObject` per interior pixel | `Shaders/Train/HHTrainLit.shader:187-213` | (lead/train) upload light positions **in car object space** from C# (one set per car, or test the window plane in world space since cars are axis-aligned) to drop the matrix multiply. Cap at 4 lights on Medium. Use diffuse + cheap Blinn spec for passing lights (they are dim sweeps). Branch out early when `att < 1e-3` | −2-3 ms GPU in LastTrain | partly (ALU estimate) |
| 5 | **WetLit fetch count** (12-14) across the full alley screen, likely texture-bound | `HHWetLit.shader`, `HHWetInput.hlsl` (4 `_SurfaceMaps` reads + ripple + dir lightmap) | (lead/visuals) pack the streak/puddle reads into one fetch (same texture, different UV scale → precompute in vertex where possible). Gate ripples/drips by distance (`saturate(1 - dist/15)`) instead of Low only. Consider non-directional lightmaps on Medium | −1.5-3 ms GPU | **[device]** AGI texture-unit utilisation |
| 6 | **Characters**: 34.5 K tris, ~10 materials each, no LODs. All 4 survivors' textures always resident | character log; prefabs: 2 SMRs, 9-11 slots | (character) LOD1 ~10-12 K tris for remote players beyond ~6 m (LODGroup over SMRs). Merge to ≤4 materials (atlas cloth/hair). 1024² for body maps on Android. Load survivor visuals on demand rather than keeping the whole catalog's prefabs referenced from Systems | −100-150 K tris, −30 draws, −40-50 MB | no |
| 7 | **Transparent overdraw in the alley** (14 mist billboards of 5-9 m, light cones, wet reflections, decals, rain) on the MSAA target | builder: mist `maxParticles 14`, size 5-9 m | (lead/visuals) mist ≤6 and fade it by camera distance. Merge light cones per lamp. AtmosphereQuality already scales particles, so also scale mist on Medium. Check AGI overdraw view | −1-2 ms GPU | **[device]** overdraw |
| 8 | **Script spikes / GC**: reflection in PlayerLink (~2 KB/frame), Interactor `FindObjectsByType<MonoBehaviour>` 1 Hz, HUD strings ~1 KB/frame, release-build IMGUI PerfHUD, sfx `new GameObject`, chunk `Instantiate` after the 3-per-kind prewarm | REVIEW.md G1-G7 | owners per REVIEW.md. Prewarm chunk pool to max live per kind | −0.5-1.5 ms main thread, no 1 Hz spike, fewer GC slices | partly ([device] GC Alloc column) |
| 9 | **MSAA store/resolve bandwidth**: if any pass breaks the native render pass (render scale + HDR + post + final blit), 4× samples get stored → ~4× colour bandwidth | §3 | (lead/visuals) verify in AGI. If it's stored, use MSAA 2× or turn MSAA off when render scale ≤0.75. Keep depth/opaque textures off (they are). Check "Store Actions Optimization: Auto" | 2-4 ms GPU + power if hit | **[device]** AGI render-pass load/store |
| 10 | **LastTrain world triangle load** rendered behind train walls (no occlusion culling for moving chunks; viaduct/station LOD0 35-50 K) | builder budgets; `m_OcclusionCullingData: {fileID: 0}` | (lead/train) LOD the city blocks earlier (bias 1 → 0.7 on High for the world layer). Disable world renderers outside the window strip in tunnels (`RainAmount == 0` → only the tunnel shell). Fog the far end so `ahead` can drop 380 → 250 m | −150-250 K tris, −2 ms tiler | **[device]** |

Other, smaller:
- **Physics**: `Fixed Timestep 0.02` at 30 fps gives an uneven 1-2 steps per frame, and nothing uses rigidbodies or triggers
  (only CharacterControllers and raycasts). Set `Time.fixedDeltaTime = 1/30`, or `Physics.simulationMode = Script`. Saves
  ~0.1-0.3 ms and smooths frame time. `autoSyncTransforms` is off (good). `PlayerMotor` calls `Physics.SyncTransforms()`
  once per frame (fine; the world chunks carry no colliders).
- **Audio**: Vorbis, mono, 13 clips decompress-on-load (short one-shots: OK), DSP buffer 1024, 32 real voices: fine.
  TrainAudio's spatial one-shots allocate GameObjects (G7).
- **Network**: tick 30, NetworkTransform full-float x/y/z + yaw, 6 players → a few KB/s. `_distance`/`_speed`
  NetworkVariables are dirtied every tick (fine). There are no reliability concerns for perf.
- **Frame pacing**: `targetFrameRate 30` + Swappy (`optimizedFramePacing`) + vSync 0 is right. Keep `Screen.sleepTimeout`.
- **Android player**: IL2CPP OptimizeSpeed, stripping Low + link.xml, ARM64, Vulkan first with GLES3 fallback, MT rendering
  on, Graphics Jobs off (fine for URP mobile), incremental GC on (good: keep GC slices under 1 ms by cutting G1-G3).
- Unused template assets `Mobile_RPAsset`/`PC_RPAsset`/`PC_Renderer` are harmless (not referenced by a quality level), but
  delete them to avoid confusion.

## 6. On-device profiling checklist
Build: `HH_WHO=lead python -I tools/with_lock.py unity -- "<Unity.exe>" -batchmode -quit -projectPath Unity -buildTarget Android -executeMethod HollowHours.EditorTools.BuildAll.AndroidProfile -logFile logs/apk_profile.log`
(Development + ConnectWithProfiler + FrameTimingManager. Never ship it.) Install with `adb install -r Builds/HollowHours_v0.1.0_profile.apk`.

1. **Sanity** (5 min): launch → Title. Logcat: `adb logcat -s Unity | findstr HH` must **not** show
   `DevAutoStart: solo host in 'CityTest_Alley01'` (REVIEW R1). Solo → Alley, Solo → Last Train.
2. **Unity Profiler over USB** (`adb forward tcp:34999 localabstract:Unity-com.hollowhours.game`, or the autoconnect):
   - CPU module, Timeline view: main and render thread ms for Alley walk (TPP + FPP), LastTrain Wake, Power (sparks), Detach
     moment, Braking, Crash. Note PlayerLoop, `Gfx.WaitForPresent` (GPU-bound sign), `Semaphore.WaitForSignal`.
   - **GC Alloc** column sorted desc. Target < 0.5 KB/frame in gameplay. Expect `PlayerNetSync.Update`, `GameHUD.Update`,
     `PerfHUD.OnGUI`, `Interactor.Update` (1 Hz).
   - Rendering module: Batches, SetPass calls, Triangles, "SRP Batcher" vs other. Record per scene.
   - Look for spikes > 33 ms: `Shader.CreateGPUProgram`, `CreateGraphicsPipeline` (PSO), `Instantiate`, `GC.Collect`,
     `Loading.ReadObject`.
3. **Frame Debugger** (remote, same session): LastTrain → check each world chunk draw for "SRP Batcher: not compatible
   (MaterialPropertyBlock)" (risk 2). Count draws per chunk.
4. **Memory Profiler** snapshot in LastTrain with 1 player: textures by size (expect the 4 survivor sets resident), render
   textures (MSAA targets), meshes, managed heap.
5. **Android GPU Inspector (AGI)**:
   - *System profile* (60 s each: Alley walk, LastTrain interior at speed, looking out of a window): GPU frequency over
     time, **fragment vs non-fragment active cycles**, texture-unit and ALU utilisation (risk 4/5), external read/write
     bandwidth (MB/frame), CPU core placement of `UnityMain`/`UnityGfx`.
   - *Frame profile* (one frame each): render passes with **load/store ops**. The MSAA colour must be `DONT_CARE` store +
     resolve (risk 9). Per-draw GPU time. Overdraw view in the alley (risk 7).
6. **Thermal soak**: 15 min LastTrain loop (Retry) on High and on the proposed Medium-plus, phone at room temperature
   without a case. Log `PerfHUD` worst ms every minute, `adb shell dumpsys thermalservice` (status), and GPU clock from AGI
   or `/sys/class/devfreq/*gpu*/cur_freq`. Pass = no sustained frames > 33 ms after 10 min.
7. **Multiplayer**: 2 phones LAN (host on the Pixel 10a) + 4 bots if possible. Compare host vs client CPU. Background the
   host for 10 s, then 40 s (REVIEW R6).
8. Write the results into this file (table per scene: CPU main/render, GPU ms, batches, tris, GC/frame, worst frame),
   then re-rank §5.
