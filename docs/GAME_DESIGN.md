# HOLLOW HOURS — Game Design & Plan (v0.2, draft for review)

> Working title (may change). A realistic, long-form, mobile, 2–6 player co-op survival game set in an
> emptied Tokyo, where people must clear lethal trials to stay alive. Inspired by the *genre and feel*
> of *Alice in Borderland* (Netflix, Season 1). Its characters, names, specific games and plot are not copied.

Status: **awaiting approval**. Nothing is built yet.

### Changes from v0.1
- Setting is now **Tokyo** (Japanese city only).
- **Much longer game:** ~34 trials, open districts to explore and scavenge, replayable trial variants. Target: 30–40 h for Part 1.
- Trials keep **the show's kinds of games** (doors/choice, armed hunter, role-swap, wrong-way race, hub-wide deduction),
  built as original games, many based on **traditional Japanese children's games**.
- **The final trial is hard:** multi-phase, ~60–90 min, no revives, randomised culprit, failure is likely the first time.
- **Free app**, built with **free tools only**.
- **Pixel 10a** is the reference phone, with the **High** graphics preset (lower presets for other phones).
- **Voiced story characters.**
- **Revive once:** a downed survivor can be revived once per trial. The second time is death.

---

## 0. Decisions

| Topic | Decision |
|---|---|
| Platform | Mobile only (Android first). PC is for testing only. |
| Reference device | Google Pixel 10a, **High** preset |
| Players | 2–6 online co-op, with betrayal mechanics |
| Engine | Unity 6 LTS, URP (see §9) |
| Price | Free app, no ads or purchases for now |
| Budget | ₹0: free tools, free assets, free tiers |
| Length | Part 1 ≈ 30–40 h of story, plus replayable trials |
| Death | Down → revive once per trial → second down is permanent death of that survivor |
| Leaving mid-night | Quitting or disconnecting does not escape a night: leave while downed → that survivor is lost; otherwise −1 Grace (settled on next load). See `docs/LOOP.md`. |
| Voices | Story characters voiced (see §8) |

---

## 1. Reference study: *Alice in Borderland*, Season 1 (2020, 8 episodes)

**For reference only.**

### World rules
- People wake up in an emptied Tokyo. Lit arenas host death games, and entering one registers you.
- Playing-card difficulty: rank = difficulty, suit = type (♠ physical · ♣ teamwork · ♦ intellect · ♥ trust/betrayal).
- Clearing a game gives a "visa" (days). When it expires, you are executed.
- "The Beach" is a hotel faction collecting every card, which it believes lets people go home.
- Face cards are the endgame.

### Episodes
| Ep | Game | Beat |
|---|---|---|
| 1 | 3♣ door choice | Empty Shibuya. Pick a door under a timer, and wrong doors kill. The visa is learned. |
| 2 | 5♠ armed-hunter tag | Apartment block with hunters and a kill switch. The suits are explained, and the Beach is mentioned. |
| 3 | 7♥ wolf/sheep role-swap | Only one can survive, and friends sacrifice themselves. Emotional low point. |
| 4 | 4♣ race | The obvious goal is the wrong way. The climber ally joins. |
| 5 | (the Beach) | Faction rules, leader, militant wing. |
| 6–8 | 10♥ hub-wide murder deduction | The hub itself becomes the game: paranoia, factions, a twist culprit, "dealers" revealed. Face cards announced. |

### Lessons we keep
1. Simple rules plus a hidden twist.
2. Ordinary places made lethal.
3. The category tells you what fear is coming.
4. Trust games hurt most.
5. Rhythm: game → quiet → politics → bigger game.
6. A timer forces action.
7. A slow mystery about who runs it.

### Kept vs changed
| Show element | Hollow Hours |
|---|---|
| Emptied Tokyo | **Kept.** Tokyo, with districts modelled on real neighbourhoods (Shibuya-, Shinjuku-, Akihabara-, Odaiba-style). Storefronts and brands are fictional. |
| Card suits for difficulty | Changed: **Four Houses** (Iron / Glass / Thread / Masks), ranked I–X |
| Visa | Changed: **Grace** |
| The Beach (hotel) | Changed: **The Arcade** (dead shopping mall) |
| Face cards | Changed: **The Court** (Part 2) |
| The show's 5 named games | **Kinds kept, games original.** Same type of game (choice, hunter, role-swap, race, hub deduction) with our own rules, places and twists |
| Characters and plot | Original |

This keeps the experience close to the show while the game remains ours to publish.

---

## 2. Concept

**Pitch:** *A blackout swallows Tokyo. When the lights come back, almost everyone is gone.
The buildings that light up at night are trials, and you stay alive only by clearing them.*

**Tone:** grounded and quiet, punctuated by sudden horror. Rain on neon left on with no one around, abandoned taxis,
konbini shelves going bad, crows, vines creeping in as weeks pass.

### Core terms
| Term | Meaning |
|---|---|
| **Lantern** | A building lit at night. It is a trial arena. A paper-lantern symbol on the building marks its House. |
| **Grace** | Days of life. Clearing a trial adds days equal to its rank. When Grace hits 0, a red light appears above you and you die. |
| **Houses** | Iron (body) · Glass (mind) · Thread (bond) · Masks (trust/betrayal) |
| **Seals** | Engraved tokens for each cleared trial. They unlock chapters and the endgame. |
| **The Arcade** | Survivor faction in a dead mall in Shinjuku. It's the hub. |
| **Wardens / The Court** | People who run trials, and the rulers above them (the mystery) |

---

## 3. Making it long, not grindy

1. **Story campaign:** 12 chapters across 4 acts (§5).
2. **~34 trials** (§6). Around 14 are on the main story path, and the rest are side Lanterns.
3. **Every trial is replayable with variants:** randomised layouts, a randomised rule modifier
   ("lights fail every 60 s", "one player is secretly blind"), and reshuffled roles and culprits. You can't just memorise the answer.
4. **Open districts between trials:** 4 explorable districts. Players scavenge for food, water, medicine and batteries,
   find notes and recordings about the city's past, and meet NPCs (some friendly, some not).
5. **Day/night cycle:** by day you scavenge and plan. At night 2–4 Lanterns light up at random and you choose which to enter.
6. **Survival needs:** hunger, thirst and injuries push the group out of the hub.
7. **Hub progression:** improve the Arcade (power, infirmary, armoury, radio). Faction reputation opens or closes story branches.
8. **Codex:** survivors, Lanterns and the mystery.

**Target:** 30–40 h for Part 1 with a full group. Replaying trials and harder settings add many more.

---

## 4. Core loop

**One session (~30–45 min, can be saved and resumed):**
Lobby (room code) → **Arcade** (prepare, upgrade, argue) → **day:** explore a district →
**night:** choose a Lantern → **trial** (8–20 min) → results (Grace, Seals, loot) → back to the Arcade.

**Death:** a downed survivor is revived by a teammate within 30 s, **once per trial**.
The second time they go down, they die permanently. That player watches as a **Shade** (one ping per trial) and makes a new survivor
after the trial. Account progress (codex, story, cosmetics) is kept.

---

## 5. Story: Part 1 (4 acts, 12 chapters, original)

**Act I — Blackout**
1. **Blackout.** Players are on a Yamanote-style train in Shibuya when the lights die. They wake alone, and the train itself is the first Lantern. *(Thread II)*
2. **The Count.** A survivor they've grown fond of runs out of Grace in front of them. *(Glass II, Iron II)*
3. **The Price.** First Masks trial. A friendly NPC dies so the players can go on. Emotional low point. *(Masks III, Glass III)*

**Act II — Drift**
4. **Alone Together.** The group is split. A climber-type survivor becomes their ally. *(Iron III, wrong-way race Glass IV)*
5. **Static.** A radio voice talks about a safe place in Shinjuku. *(Thread IV, Iron IV)*
6. **The Arcade.** The survivor faction in the mall, led by **the Steward**. Its rule is that every Seal must be collected to leave, and that means giving the faction your Seals. *(Thread V)*

**Act III — Fault Lines**
7. **Rations.** Food is running out. The armed wing (**the Gate**) is getting bolder. *(Masks IV "Hanaichimonme")*
8. **Two Faces.** The Steward and the Gate split the Arcade. *(Masks VI, Iron VI)*
9. **Night Market.** A dangerous run to Akihabara for medicine. *(Glass VI, Thread VII)*

**Act IV — The Census**
10. **The Ledger of Names.** A survivor is found dead. The Arcade turns on itself.
11. **The Census.** The Arcade's doors seal. **The mall itself is the Masks X trial** (§7).
12. **Dawn.** Wardens are revealed among the survivors. The Court speaks. Cliffhanger into Part 2.

---

## 6. Trial catalogue (Part 1, ~34 trials)

★ = main story path. The rest are side Lanterns. Kinds from the show are marked ⟡.

### Iron (body)
| Rank | Trial | Setup | Twist |
|---|---|---|---|
| II ★ | **Car Park** ⟡ armed hunter | A multi-storey car park. An armoured hunter stalks the players while they restore 4 fuses to open the shutter. | The hunter tracks sound. Car alarms are both a lure and a trap. |
| III ★ | **Rooftops** | Shinjuku rooftops in a storm, with planks, cables and a crane | Every crossing gets weaker each time someone uses it |
| IV ★ | **Ball Rain** | A pachinko parlour flooding with steel balls. Climb out. | The machines pay out more balls each time someone falls |
| V | **Undertow** | Storm drains during flood waves | The safe chambers move |
| VI ★ | **Shuto** | A collapsing expressway overpass with driverless trucks | The trucks follow the last player to sprint |
| VII | **Ishikeri** | A demolition yard with swinging wrecking balls (stone-kicking game) | Kicked stones change the swing timing |
| VIII | **Stairwell** | A burning tower. Carry fuel up 40 floors to restart the elevator. | Carrying fuel makes you slower but warmer |
| IX | **Seawall** | Odaiba at high tide, racing the surge to the gates | The gates only open for players carrying nothing |

### Glass (mind)
| Rank | Trial | Setup | Twist |
|---|---|---|---|
| II ★ | **Vending** ⟡ deadly choice | 9 vending machines and limited coins. Buy the right sequence from the clues. A wrong can releases gas. | The clues are printed on the cans you already bought |
| III ★ | **Wet Floor** | A flooding aquarium where the symbols across the tanks give a sequence | The reflections in the glass lie |
| IV ★ | **Loop Line** ⟡ wrong-way race | A looping train line. "Reach the exit station." | Every sign points to the exit, but the timetable proves the exit is behind you |
| V | **Broadcast** | A live quiz in a dead TV studio | The audience is the players |
| VI ★ | **Kagome** | The traditional circle game: a blindfolded player in the centre must name who stands behind them | The circle is statues and players, and the statues move |
| VII | **Stacks** | A university library where the call numbers form a cipher | The lights cut out on every wrong book |
| VIII | **Clockwork** | A department-store clock tower where a floor locks every minute | The clock is fast |
| IX | **Karakuri** | A trick-mechanism house with rotating rooms | The map you draw is mirrored |

### Thread (bond: everyone lives or everyone dies)
| Rank | Trial | Setup | Twist |
|---|---|---|---|
| II ★ | **Last Train** (tutorial) | A runaway train. Each player is in a different car with one control. | Someone has to be in the cars that get uncoupled |
| III | **Lantern Walk** | Carry lit lanterns through rain. If any lantern goes out, everyone fails. | Shelter for one means darkness for another |
| IV ★ | **Konbini** | Night shift in a convenience store. Fill impossible orders as a team. | The customers are counting mistakes |
| V ★ | **Counterweight** | A glass floor of pressure plates where total weight must match a target | You only see your partner's target |
| VI | **Ropeway** | A cable car over a gorge. Shift weight to keep it level. | Someone has to climb onto the roof |
| VII ★ | **Senbon** | A thousand torii gates in fog. Keep the relay call going. | The echo copies your voice |
| VIII | **Tether** | Pairs joined by an electrified cable in a dark hospital | Partners are swapped halfway |
| IX | **Hanabi** | Fireworks barges on the river. A defusal chain across the boats. | The barges drift apart |

### Masks (trust and betrayal)
| Rank | Trial | Setup | Twist |
|---|---|---|---|
| III ★ | **The Ledger** | Each player has a secret debt. The vault opens only if the declared total is right. | Anyone who over-declares takes Grace from the others |
| IV ★ | **Hanaichimonme** | Based on the children's game: two lines take turns "buying" a member from the other line by secret vote | When the song ends, the smaller line dies |
| V | **Karaoke Box** | Each booth hides a confession. One of them is a lie. | The liar doesn't know they are the liar |
| VI ★ | **Oni** ⟡ role-swap | Shrine grounds at night. One player wears the oni mask, and the mask passes when two players touch. | Each player has a secret hourly sacrifice condition. Only the mask-wearer is safe from it. |
| VII | **Omikuji** | Secret fortune slips decide fates. Players can trade slips. | One slip is blank, and blank means "choose who dies" |
| VIII | **Jury** | A courtroom. Pass a verdict on an NPC. | The evidence was planted by one of you |
| X ★ | **The Census** ⟡ hub-wide deduction | Story finale (§7) | |

---

## 7. The final trial: *The Census* (Masks X), built to be hard

**Premise:** the Arcade seals. Every screen says: *"This place holds more lives than it can keep.
By the third dawn, the guilty must be given to the fire."* A survivor has been murdered.

**Three phases (~60–90 min, saved between phases):**
1. **Lockdown (evidence):** a 3-floor mall with ~40 NPC survivors who have schedules, alibis and lies.
   Players gather physical evidence, interview NPCs (voiced), and check CCTV gaps. Time is limited, so you can't see everything.
2. **Breakdown (survival):** the Gate faction starts its own violent "trial" and hunts suspects. Any player can be accused.
   Players protect witnesses, or lose them for good.
3. **Tribunal (judgement):** the players must name **the culprit, the method and the reason**. All three must be right.

**Why it's hard:**
- **No revives** in this trial.
- The **culprit, motive and evidence are randomised** from a pool, so guides and replays don't help.
- With 4+ players, **one player is secretly a Warden** with their own win condition. They can mislead.
- **Each wrong accusation** kills the accused NPC, cuts the remaining time and turns NPCs hostile.
- **Failure** means the whole Arcade dies. The chapter restarts at Lockdown with a Grace penalty and a **new random culprit**.
- Expected: most groups fail at least once. Clearing it unlocks Part 2.

---

## 8. Voices (free)

Language options (your choice, see §13):
- **(A) Japanese audio with English subtitles**, as in the show. The most authentic.
- **(B) English audio.**

Free pipeline:
1. **During development:** a free local text-to-speech model (e.g. Kokoro, Apache-2.0 licence, which has Japanese and English voices)
   generates placeholder lines for every character. It runs on your laptop at no cost.
2. **For key scenes:** friends record the lines on a phone, cleaned up in Audacity (free). Real actors give much better emotion.
3. Lip-sync with free automatic tools (audio-driven blendshapes).

---

## 9. Technology (all free)

### Engine: Unity 6 (URP)
Your laptop (i3-1215U, Intel integrated graphics, 16 GB RAM) can't run Unreal 5 comfortably, and on phones
Unreal's headline realism features don't apply anyway. Unity URP gives the same quality on a phone,
runs on your laptop, and its C# code is something I can write almost entirely.

### Graphics target: Pixel 10a "High" preset
- Baked global illumination, light probes, reflection probes, a few real-time shadowed lights
- Rain, wet-surface shaders, puddle reflections, volumetric fog, post-processing (colour grading, bloom, film grain)
- Native ~1080p with a 0.8–0.9 render scale plus upscaling. **30 fps locked**, with headroom for heat on long sessions.
- **Quality presets** (Low / Medium / High). Other phones can play too, but the Pixel 10a sets the visual standard.
- Note: Unity's light baking will be **slow on your laptop**. Bakes run overnight or in the background.

### Free asset sources
| Need | Source |
|---|---|
| Textures, HDRIs | Poly Haven, ambientCG (CC0, free for any use) |
| 3D props | Poly Haven, free Unity Asset Store packs, Sketchfab (CC-BY, credit required) |
| Japanese city buildings | **Built ourselves.** I write Blender (free) Python scripts that generate a modular Tokyo kit (shop fronts, apartment blocks, signs, vending machines, wires), and free photo textures go on top. |
| Realistic characters | MakeHuman / MPFB in Blender (free, CC0 output). Possible upgrade later: MetaHuman exports (Epic's 2025 licence change allows use outside Unreal, but creating them needs Unreal running; to be checked). |
| Animation | Mixamo (free), plus phone-based mocap later |
| Sound | Freesound (check each licence), our own field recordings |

**Honest note:** free-only assets are the biggest limit on realism. The quality will come mostly from **lighting, rain and sound**,
plus the time spent on our own city kit. That is achievable, but it is where most of the art time goes.

### Stack
| Area | Choice |
|---|---|
| Networking | Netcode for GameObjects + Unity Relay + Lobby (free tier) |
| Voice chat | Vivox (free tier), proximity voice |
| Input | Input System: on-screen controls (phone) + keyboard/mouse (PC testing), same actions |
| Content | Addressables, ScriptableObjects for trial data and variants |
| PC testing | Multiplayer Play Mode (several players on one PC) |
| Code | Git + GitHub (free). Large art files are kept out of git and backed up separately, because GitHub's free LFS quota is small. |
| Android builds | Unity's Android module + Android SDK (free), installed straight to your Pixel over USB |

### Mobile controls (from day one)
Joystick on the left. On the right: a look area, one context-action button, sprint, crouch.
Also a ping wheel and push-to-talk. The phone HUD comes first, and PC keys are only for testing.

---

## 10. Roadmap

| Milestone | Goal | Time* |
|---|---|---|
| **M0 Setup** | Unity, Android SDK and git ready. An empty test scene running on the Pixel 10a. | 1 week |
| **M0.5 City Test** | One Tokyo yokocho alley, night + rain, fully dressed, running on the Pixel 10a. **Go/no-go on the art plan.** | 2–3 weeks |
| **M1 Networked grey-box** | 2–6 players join by room code, move in a grey street block, proximity voice, phone controls | 3 weeks |
| **M2 First trial** | *Last Train* in grey-box, Grace, down/revive/death, Shade spectating | 3 weeks |
| **M3 Core systems** | Trial framework + variants, hub grey-box, Seals, day/night, Lantern selection, *Car Park* and *The Ledger* | 5 weeks |
| **M4 Vertical slice** | One Shibuya-style block in full quality: city kit, lighting, rain, characters, voiced scene, 30 fps on the Pixel | 8–10 weeks |
| **M5 Act I complete** | Chapters 1–3, 6 trials, exploration and scavenging | 2–3 months |
| **M6 Acts II–III** | Chapters 4–9, the Arcade, factions, Akihabara district | 4–5 months |
| **M7 Act IV + The Census** | Finale systems (NPC schedules, evidence, tribunal), chapters 10–12 | 3 months |
| **M8 Side Lanterns + polish** | The remaining ~20 trials, balancing, beta testing with friends | 3–4 months |

\*Solo plus me, part-time pace. **Vertical slice ≈ 5 months. Part 1 complete ≈ 18–24 months.**
A longer, bigger game costs time, and the plan is honest about that.

---

## 11. Costs

| Item | Cost |
|---|---|
| Unity Personal, Blender, Audacity, MakeHuman, Mixamo, Kokoro TTS | **Free** |
| Relay, Lobby, Vivox | Free tiers cover development and testing |
| Testing on your Pixel | Free (direct install, no store needed) |
| Google Play listing (only when you publish) | $25 one-time, the only unavoidable cost |

---

## 12. Risks

1. **Realism with free assets only:** mitigated with our own city kit, lighting and audio.
2. **Laptop speed:** light bakes and builds will be slow. Run them overnight.
3. **Phone heat on long sessions:** 30 fps cap, quality presets, performance checks on the Pixel each milestone.
4. **Playtesting needs 2–6 people:** Multiplayer Play Mode, plus friends from M2.
5. **The Census is complex:** finale systems are prototyped early (M3) so they don't become a last-minute crunch.
6. **Scope:** 34 trials is a lot. Story-path trials ship first, and side Lanterns can arrive after launch.
7. **Closeness to the source:** the §1 kept/changed table is followed in every design review.

---

## 13. Resolved (v0.3)

1. **Voice language:** Japanese audio with English subtitles.
2. **Revive:** once per trial.
3. **Exploration:** **pocket districts**, not an open world. Each district is a few dense, hand-built blocks around its
   Lanterns, with scavenging, notes and NPCs. This gives the exploration without open-world cost and performance problems.
4. **City quality gate:** before any other work, **M0.5 City Test**: one Tokyo back alley at night in the rain, built with the free
   pipeline and rendered on the Pixel 10a. The user approves the look, or the art plan changes before the project is committed to.
