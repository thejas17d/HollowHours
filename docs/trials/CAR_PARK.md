# Trial spec — CAR PARK (Iron II, story chapter 2)

**One line:** a multi-storey car park at night in the rain. An armoured hunter stalks the survivors while they
find 4 fuses and restore power to the ground-floor exit shutter. The hunter hunts by **sound**. Car alarms are both a lure and a trap.

House: Iron (body). Rank II → **+2 Grace**, Seal `iron_02_car_park`. Players 1–6. Length 8–14 min. Revives: 1 per player.
Inspired by the *kind* of trial in the genre (armed hunter in a closed arena) — no names, visuals or rules copied from any show.

## World (art owner)
- 4 levels (ground + 3 decks, deck-to-deck 3.0 m), ~40 × 60 m footprint, open sides with low concrete parapets and steel mesh,
  rain blowing in at the edges (wet floor near the edges, dry and dusty in the middle), split-level ramps, 2 stairwells (enclosed, emergency-green lit),
  an elevator core (dead), painted bay lines and numbers (fictional operator "Kōyō Parking 光陽パーキング"), height bar at the entrance,
  ticket machine, payment booth, fire hose cabinets, pipes and cable trays on the ceilings, drainage grates, oil stains.
- ~55 parked cars (mix of kei cars, sedans, minivans, a delivery van, a taxi; doors closed; some with covers), procedural, ≤ 3k tris each at LOD0 + LOD1.
- Lighting: sodium/fluorescent ceiling fixtures, about a third dead and a few flickering; emergency exit signs; city glow outside; lightning-less rain.
  Baked GI for static geometry. The hunter's helmet torch is the only real-time shadowing light (budget it).
- Ground floor: the exit shutter (closed, a separate object that can animate open), the shutter control panel with 4 fuse slots.

## Coordinates and markers (both the art scene `CarPark.unity` and the logic owner's `CarPark_Greybox.unity`)
- +Y up, ground floor top at y = 0, deck n floor at y = 3.0·n. Entrance/exit faces −Z.
- `PlayerSpawns/SP_0 … SP_5` — on deck 2 near stairwell A, facing the ramp.
- `Hunter/HS_0 … HS_3` — hunter start points (one picked at random).
- `Patrol/PT_<level>_<nn>` — patrol waypoints, e.g. `PT_0_00`, `PT_2_07` (8–12 per level, a sensible loop).
- `Fuses/FZ_00 … FZ_15` — candidate fuse locations spread over all levels (4 are used per run, max 2 per level). Each is an empty at a plausible spot (in a car boot, a maintenance cabinet, a booth, a stairwell landing). +Z = face of the spot.
- `Exit/CTRL_Shutter` — the control panel (4 fuse slots). `Exit/Shutter` — the shutter mesh root (local +Y opening).
- `Cars/Car_<nnn>` — each car root; cars that can alarm have a child `Alarm` (empty at the dashboard, for the light/sound).
- `Stairs/ST_A_<level>`, `Stairs/ST_B_<level>` — stairwell door/landing points (for AI and hints).
- `Hide/HD_<nn>` — hiding spots (behind pillars/vans, under the ramp) used by the AI to search.
- NavMesh: the art builder adds a `NavMeshSurface` (AI Navigation 2.0, humanoid agent radius 0.35 height 1.85) and bakes it; cars and pillars carve it.

## Flow (logic owner, `CarParkTrial : TrialController`)
1. **Lights out (≈15 s):** players wake on deck 2. A distant metallic scrape. Speaker crackles (JP voice + EN subtitle):
   「出口を開けろ。ヒューズは四つ。」/ "Open the exit. Four fuses." HUD: fuses 0/4.
2. **Search:** fuses are hidden in 4 of the FZ spots. Picking up = 1.5 s hold (a carried fuse shows on your back/hand). Delivering at `CTRL_Shutter` = 2 s hold per fuse.
3. **The hunter** (server AI, NavMeshAgent): patrols; **hears** noise events with radius by type — sprint footsteps 12 m, walk 4 m, crouch 0, jump landing 8 m,
   door/booth 6 m, a **car alarm 45 m** (runs 12 s), a thrown object impact 10 m. It investigates the loudest recent noise, searches hiding spots near it,
   and on line of sight (cone 70°, 25 m, torch-lit) it **chases** (run 5.4 m/s — a little faster than sprint) and **strikes** at 1.6 m → the victim is **Downed**.
   It never camps a downed player for long (moves on after 6 s) so revives are possible but risky. One hunter (two with 5–6 players at deck 0 and 3).
4. **Car alarms:** brushing a car while sprinting has a 35 % chance to trip its alarm (trap). Players can also **deliberately** trigger an alarm by striking a car window (action, 1 s hold) — a lure.
   Players can **throw** a held object (an empty can/bottle found on the floor; action while holding) to make a distraction noise.
5. **Exit:** with 4/4 fuses the shutter rises over 8 s (loud — the hunter comes). All living players must pass the shutter line within 60 s of it opening → **Clear**.
   Fail: all players Dead, or the 14-minute timer runs out (the shutter's emergency lock).
6. Variants (config flags): two hunters; lights fail every 90 s; one fuse is in the hunter's patrol path; alarms are more sensitive.

## Numbers (`CarParkConfig`, tunable)
fuses 4 · pickup hold 1.5 s · insert hold 2 s · hunter walk 1.6 / chase 5.4 m/s · hear radii above · sight 70°/25 m · strike range 1.6 m, cooldown 2.5 s ·
search time 20 s · alarm 12 s · exit window 60 s · time limit 14 min · revive 4 s hold, bleed-out 30 s.

## Hunter character (character owner)
An armoured figure: dark riot helmet with a visor and a helmet torch, padded jacket/vest, gloves, boots, a long steel tool (pry-bar / pipe) — grounded, no gore,
no real organisation insignia. Humanoid rig; animations: patrol walk, cautious walk (searching), run, look-around, strike (one-handed overhead/sideways swing), hit-reaction, idle, turn.
Prefab `Prefabs/Characters/Hunter.prefab` with an Animator (its own controller `HH_Hunter.controller`: params `Speed` float, `Alert` bool, `Strike` trigger, `Search` bool), torch child `TorchLight`.
