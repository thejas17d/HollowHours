# Characters — sources, decision, pipeline (owner: character)

Wave 3 rework after the v0.2.0 playtest verdict: "the characters are way off". This file records what was wrong, which
sources were weighed, what was chosen and why, and the pipeline/budgets that came out of it. Credits: `docs/CREDITS.md`.

> **Status (2026-12-22, evening):** built, imported and shot. Evidence: `art/renders/character/w9_*` (final) vs
> `w5_*` (v0.2); iterations w6, w6b, w6c, w7, w8 in the same folder. Build logs `logs/character_w9.log`,
> `logs/character_w9_scenes.log`. Budgets from the log: Kaito 36 427 tris (LOD1 11 529), Ren 35 999 (11 946),
> Mio 30 860 (11 044), Saki 36 395 (12 858), Hunter 27 397 (10 653); 4 materials each.

## 1. Diagnosis (v0.2.0, evidence `art/renders/character/w5_*.png` vs `blender_*.png`)

Judged at phone distance under the game's night lighting — TPP (3–5 m), lobby/cut-scene (1–2 m) and FPP.

| Problem | Cause |
|---|---|
| Hair reads as a helmet / cap; Mio looks bald from behind | card hair hugging the scalp with a ragged hairline (no volume); `ponytail01` is a thin cap with a tail |
| Orange-red faces, lipstick lips, heavy black lashes, drawn-on brows | Unity skin flush `0.55` × lip mask `0.8` under warm sodium light; MakeHuman default lashes/brows |
| Generic "MakeHuman" faces, Kaito reads soft/feminine | phenotype sliders only, no face targets beyond defaults |
| Dead faces: no blinks, fixed stare, no fear | no blend shapes imported, no eye bones, nothing drove the face |
| Feet float, bodies pasted onto the ground | no realtime shadows on characters in WetLit scenes; nothing darkens the ground under them |
| Outfits don't say who they are: Saki's beige cardigan reads as a bathrobe, no courier bag, Mio a grey blob | outfit choices made for silhouette variety, not for the bios |
| Claw hands in A-pose idles | mocap has no fingers; the "Relaxed" solve was too curled on the index/thumb |
| Hunter is a black cut-out | near-black materials and nothing catches light except the torch |

The Blender render of Kaito looked clearly better than the Unity one → the Unity material side amplified everything.

## 2. Sources evaluated (licences checked by hand, Dec 2026)

| Source | Licence | Verdict |
|---|---|---|
| **MPFB 2 / MakeHuman** (base mesh, targets, rigs, system assets, community packs) | CC0 base/targets/system assets; community packs per asset (CC0 / CC-BY / **some AGPL-3**) | **chosen** — realistic adult proportions for any age/build, phenotype + face targets, the same 53-bone `game_engine` rig the whole retarget pipeline (UAL, 100STYLE, CMU, hand solver) already uses; headless, scriptable, regenerable |
| Quaternius Universal Base Characters (free "Standard" tier) | CC0 | rejected — only 2 stylised "superhero" nude bodies + 5 hair meshes (~13 k tris), no clothes, no face rig; the Source tier with more is paid. Cannot make a 42-year-old salaryman or a nurse. Kept in `art/character/dl_eval/` for reference |
| MB-Lab | generated characters **AGPL-3** | rejected (licence) |
| Sketchfab / CGTrader scans | mostly login-gated; many NC | rejected (rules: no login-gated, no NC/ND) |
| Blender Studio "Human Base Meshes" | CC0 | rejected — unrigged, untextured, no clothes; would mean building everything MPFB already gives |
| VRoid / VRM | per-model terms, anime style | rejected — anime shading clashes with the realistic WetLit city |
| Mixamo, MetaHuman | — | excluded by the brief |
| **faceunits01** (MakeHuman functional pack) | CC0, Mika Suominen | **added** — 52 ARKit-style face targets fitted to the MakeHuman base mesh → facial blend shapes |

Licence trap found on the way: `culturalibre_hair_01/02`, `rehmanpolanski_hair_bun_brown`, `littleright_bobcut_hair`,
`grinsegold_*`, `elvs_french_braid_variation` carry **AGPL-3** headers inside their `.mhclo` although the packs sit next
to CC0 ones. v0.2.0 used `culturalibre_hair_02` as the grooming guide of Ren's generated hair (credited as CC0 — wrong).
Wave 3 uses only CC0/CC-BY assets; every survivor asset's `.mhclo` header was checked.

**Decision: stay on MPFB/MakeHuman and fix the real causes** (hair, faces, materials, outfits, grounding, facial life)
instead of switching base. Every alternative that is licence-clean is either stylised, unrigged or far poorer, and a
switch would throw away the working retarget/finger/LOD pipeline.

## 3. What changed

### Blender side (`tools/blender/character/`)
- `build_survivors.py` — outfits rebuilt from the bios:
  - **Kaito** (27, courier): rust-orange hooded jacket (Elvaerwyn's sweat jacket re-tinted; no free rain shell exists in
    the library), charcoal cargo pants, sneakers, **messenger bag** with reflective tape and the strap across the chest.
  - **Ren** (42, sales manager): suit + oxford shoes, **glasses** (thin frames, head-rigid), side-parted card hair on a CC0 guide.
  - **Mio** (20, art student): oversized mustard knit, indigo jeans, running shoes, **paint-smudged canvas tote**, blunt bob with bangs.
  - **Saki** (34, ER nurse): **teal scrubs** (tucked top + trousers) under a **navy long coat**, tennis shoes,
    **hospital ID badge on a lanyard**, hair tied back in a braided bun, low grey-white running shoes.
  - Face targets per character (eye height, lip volume, epicanthus, jaw/cheek/brow); system CC0 brows/lashes, softer
    brown instead of ink-black (the Mindfront strand brows/lashes cost 10–20 k tris each and were dropped).
  - Fixes found by the first real runs: shape keys must carry the plain ARKit names for MPFB to transfer them to brows/
    lashes; face-shape deltas are pinned at the Head/Body seam (mouth shapes opened a crack under the chin); strip-built
    hair (Saki's bun) lost all coverage to the border fade (now scaled to strip width); Saki's high-top shoes poked
    through the trousers (low shoes); culling under the open coat cut holes in the scrubs (now tucked instead); the
    AO bake no longer fails on characters with card hair; the scalp tint is eroded so it stays under the hair.
  - **Facial blend shapes**: 14 shapes from the ARKit units (Blink_L/R, Squint, Wide, BrowInnerUp, BrowDown, BrowOuterUp,
    MouthFrown, MouthStretch, MouthPress, JawOpen, NoseSneer, CheekSquint, Smile), transferred to brows/lashes via MHCLO,
    carried as point attributes through T-pose/joins, written onto the final `Head` mesh.
  - **Eye bones** `eye_l` / `eye_r` (children of `head`, eyeballs weighted 100 %) → Humanoid LeftEye/RightEye.
- `accessories.py` (new) — procedural bag / tote / badge / glasses: weights transferred from the nearest body/cloth
  surface, painted into a spare atlas rect (no extra material).
- `hair_cards.py` — `volume` per style (lift on the crown, not at the hairline) and a third card layer.
- `face_lab.py` (new, dev tool) — EEVEE renders of hair/face candidates under an alley-like light rig.

### Unity side
- `CharacterFace` (new runtime component, survivors): blinks (2–6.5 s, doubles, lid follows gaze), eye saccades,
  look-at (camera when close and facing it, else nearest survivor, else idle glances), head/neck turn, breathing
  (faster with exertion), mood expressions — Fear (tension), Pain (downed), Exertion (sprint), Dead (eyes closed),
  Relief (revived) — read from the Animator parameters (Speed/Tension/Downed/Dead/Reviving). API: `SetMood`, `Flinch`,
  `LookTarget`, `LookPoint`. Yields eyes/head to feel's `SurvivorIK` when it is driving the look (`LookWeight` > 0) and
  adds saccades on top. Skipped beyond 25 m.
- `ContactShadow` + `HollowHours/ContactShadow` shader (new): a 2.6 m multiply quad under each character, four soft
  skeleton-driven blobs (hips, both feet, head), placed on the ground by a raycast that ignores the character's own
  colliders. 1 draw call, no shadow maps. On survivors and the hunter; hidden with the character.
- `CharacterBuilder`: blend shapes imported (`hh-character-v9`), eyes in the Humanoid map, controller built by feel's
  `SurvivorControllerBuilder.Build` (state machine is feel's; clips/fits/masks/fingers layer stay here), feel's
  `ExtraUalClips` imported, prefabs get `CharacterFace` + `ContactShadow`; skin flush 0.55 → 0.42 and less red, lip/cheek
  flush in the mask lowered (`pack_unity_character.py`), hair sheen up for black hair at night.
- `CharacterBuilder.SceneShots` (new): evidence renders in the real Alley / Last Train / Car Park scenes — TPP,
  lobby-distance group, face close-ups, FPP, hunter — at phone aspect.

### Pass 2 (faces/hair, after the w9 review: "faces still way off")
- **Hair** (`hair_cards.build_scalp_hair`): grown from the body scalp inside a hairline drawn from measured landmarks
  (eye centre, ear angular range + ear top): front height, temple recession, sideburns, a gap over the ears, the nape,
  with an irregular wobble. The guide-proxy cap (short01) sat high = the bald forehead / hard hairline of w9.
  Volume rises away from the hairline (no helmet rim). **Kaito "messy"**: fuller crown, ragged forward fringe cards,
  more jitter; **Ren "side"**: side part, front strands rise off the hairline and sweep across/back, neat sides.
  The scalp skin under the hair is tinted to the hair colour from the same coverage (`build_survivors.scalp_mask`).
- **Skin**: pore detail normal 0.45 → 0.7; albedo detail (pore speckle + blotchy redness) and the painted lip highlight
  removed, lips desaturated (`pack_unity_character.skin_detail`); smoothness mask with an oily T-zone, drier cheeks,
  lip gloss +0.2 → +0.05, lip flush 0.5 → 0.3; shader: thin-skin back-light translucency and warm coloured occlusion in
  creases (`HHCharacter.shader`, skin model); lip volume targets up (lower 0.45, upper 0.3).
- **Eyes**: iris magnified ~14 % with a darker limbal ring (`bigger_iris`); upper-lid/corner shadow baked into the
  eyeball vertex colour and applied to eye texels only (`eyelid_ao` + face material `_HairVertexColor`); eye-height
  target 0.18 → 0.10 (less squint).
- **Brows**: fuller system brows (Kaito `eyebrow004`, Ren `eyebrow008`), each given a soft hair-coloured body under the
  darker strokes (`fuller_brow`) - the alpha test had left only the pencil-thin stroke cores.
- **Necklines**: the neck and upper chest are never occlusion-culled (the cut skin border showed inside collars);
  Kaito wears a charcoal tucked tee under the open jacket (bare chest before).
- **Open issues fixed**: cloth atlas UV padding 4 → 12 px (Saki's cuff flecks = mip bleed); Mio's tote handle is one
  loop over the shoulder (two straps ended in the air = the grey flap); the Hunter's meshes sit 1.5 cm lower on the
  skeleton (idle sole measured 2.6 cm above the floor vs 1.1 cm for survivors - new `sole` column in the pose check);
  thumb spread solved per pose from a measured thumb-index angle (the Relaxed "C" hand).

#### Pass 2 status (23 Dec, after the reboot)
- **Verified in Unity:** w11 (hair, brows, lips, skin, Kaito's tee, Mio's tote, Hunter sole 0.026 → 0.011 m) and
  w12 (`logs/character_w12.log`, `logs/character_w12_scenes.log`, 0 shader errors): neck skin sunk under collars
  (clean tee / shirt / scrub necklines), softer eyelid shadow (whites visible again), lighter Mio/Saki brows,
  thumb rest solve (thumb joint 7.3 → 4.7 cm from the index PIP; the grid hits its limit, so the C is reduced, not
  gone), Saki's side-swept fringe packed with less strand break-up (`HAIR_BREAKUP`, solid fringe instead of streaks
  over the forehead). Budgets: Kaito 38,928 / Ren ~38.9k / Mio 30,852 / Saki 38,896 / Hunter 27,397 LOD0.
- **w13:** Ren's front hairline softened (feather 7 → 12 mm, 230 hairline cards) and the eye catch-light lowered
  (`_EyeGlint` 1.8 → 1.1).
- **w14/w15 (lead review of w13, Saki):** survivor cloth is two-sided (collar/lapel insides no longer render as holes);
  the under-layer tuck now pushes in only the vertices another garment covers (ray test), so the visible crew collar
  stays put and the cardigan collar no longer interpenetrates it (jagged teal shards gone in `w15_face_03`); sheet
  hair fades faces seen edge-on (`_HairEdgeFade`, Mio/Saki) and Saki's hair-sheet borders fade further
  (`hair_edge_floor` 0.35), so the swoop has no dark rim lines across the forehead. Scene close-ups refreshed at w15.
- **Open:** Kaito's jacket decimated to ~0.5 (faceted up close); skin reads warm-orange under the sodium/lantern
  light; Kaito's lower lip is still a little full; the thumb could tuck further (needs Thumb 2/3 in the grid).
- **Regenerate:** `build_survivors.py` → `pack_unity_character.py` → `CharacterBuilder.BuildAndShoot` →
  `CharacterBuilder.SceneShots` (`HH_SHOT_TAG` names the set; never wrap Unity in `timeout`).

## 4. Budgets (Pixel 10a)

| | Target | Survivors |
|---|---|---|
| Triangles LOD0 | ≤ ~40 k | see build log (`[survivors] ... tris`); accessories add ~0.5–1.5 k |
| Materials | ≤ 4 | 4 (Skin, Cloth atlas, Face atlas, Hair) — accessories live in the cloth/face atlases |
| LODs | LOD1/2 | LOD0 + LOD1 (~30 %) via LODGroup at 25 % screen height; LOD2 = culled |
| Textures | 1024 on Android | every character texture has an Android 1024 override |
| Blend shapes | — | 14 on `Head` only (no body shapes); normals not imported (cheaper, no seams) |
| Runtime | 6 survivors + 2 hunters | `CharacterFace` LateUpdate is a few dozen float ops + ≤ 14 `SetBlendShapeWeight`, skipped > 25 m; `ContactShadow` 1 raycast + 1 MPB per frame |

## 5. Regenerating

```
python -I tools/character/fetch_character_assets.py            # packs incl. faceunits01 (+ --only ubc for the evaluation download)
python -I tools/character/setup_mpfb.py
python -I tools/character/blender_char.py tools/blender/character/build_survivors.py
python -I tools/character/pack_unity_character.py
HH_WHO=character python -I tools/with_lock.py unity -- <Unity.exe> -batchmode -quit -projectPath Unity \
    -executeMethod HollowHours.EditorTools.CharacterBuilder.BuildAndShoot -logFile logs/character.log
#   ... -executeMethod HollowHours.EditorTools.CharacterBuilder.SceneShots   (HH_SHOT_TAG names the set)
```
