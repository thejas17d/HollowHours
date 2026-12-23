# Hollow Hours — Playtest audit (wave 3)

Owner: **director**. A new player's run, end to end: first launch → title → *Begin the night* → hub → dusk / Lanterns →
vote → Last Train → result → dawn → Car Park; solo and 2 players. Judged for pacing, clarity, tension, fairness, dead
time, confusion, bugs, softlocks and rough edges. Every issue is filed to its owner in `docs/coord/INBOX.md`.
Status: **open** / **fixed** (verified in a run) / **fixed (code)** (fixed, not yet seen in a capture) / **filed**.

## How the audit is run

- Windows smoke build (`NetBuilder.BuildAllAndSmoke`, `HH_SMOKE_DIR`), bots play (`-hh-bot`, `NetBot`), windowed with
  `-hh-capture <dir>` (`Net/Capture.cs`): a screenshot at every story beat, loop phase, trial start/phase/result,
  down/death and broadcast line, indexed in `captures.txt`. Older runs used `-hh-shots <dir> -hh-shot-every 4`.
- `python -I tools/net_smoke.py opening|opening2|skip|loop|redlight|full|death|solo [--capture <dir>]`.
- Evidence lives under `C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/director/` (not in the repo).

## Baseline: v0.2.0 as a new player (before wave 3)

Run: `HollowHours.exe -hh-solo -hh-loop -hh-bot -hh-day 10 -hh-shots …/audit_v020_solo -hh-shot-every 4 -hh-quit 380`
→ `tmp/director/audit_v020_solo/` (95 screenshots) + `audit_v020_solo.log`.

**The run never left the Title screen.** "Begin the night" fired the campaign's hub load while the Title's own
additive alley backdrop was still loading; NGO's scene manager threw (`NullReferenceException` in
`NetworkSceneManager.UnloadAdditivelyLoadedScenes → SceneEventProgress.SetAsyncOperation`, then in
`TimeOutSceneEventProgress`), and the game sat on the Title for the remaining 380 s with the Development Console showing
the exception. On a phone this is what happens to anyone who taps *Begin* in the first seconds — likely what the user
hit as "the game isn't good".

Reading the rest of the v0.2 flow (code + earlier smoke captures), a new player who got past that saw: a "夜明け / DAY 1 ·
DAWN" card in a night-lit alley with a 06:00 clock; Grace "3" on the HUD with no explanation; 45 s of "Day" with
nothing to do; Lanterns lighting and a board of trials with House names nobody had introduced; the first control
teaching as text hints inside the Last Train, mid-crisis. None of the story (GAME_DESIGN §2–§7) appeared anywhere.

## Findings (prioritised)

### P0 — blocks play

| # | Issue | Owner | Status |
|---|---|---|---|
| 1 | **Softlock on the Title**: *Begin the night* while the Title backdrop loads → NGO exception → stuck forever (repro above). | director (`Net/SceneFlow.cs`) | **fixed (code)**: the campaign load waits for the backdrop (logged `waits for the Title backdrop`). |

### P1 — a new player is lost or bored

| # | Issue | Owner | Status |
|---|---|---|---|
| 2 | **No story in the game.** No intro, no reason to be in the alley, no explanation of the world. | director | **built**: the opening (docs/STORY.md §2) — cold open at Shibuya station on the night of the blackout, waking a day later, the phone, the figure, the night broadcast. |
| 3 | **Rules arrive unexplained**: Grace on the HUD from second one, Lanterns/Houses/red light never introduced. | director + ux | **built**: Grace hidden until the broadcast names it, then pulses; Lanterns, Grace and the red light explained in the broadcast; House rule card at each trial's start. ux asked to honour `StoryState.GraceHidden/GracePulseUntil`. |
| 4 | **Controls are taught mid-crisis** (text hints inside the Last Train). | director | **built**: in-world coach in the opening — move, look, camera, sprint, interact (the phone), crouch (the figure's torch); lessons also mark the GameHUD hints so the train doesn't repeat them. |
| 5 | **Dead time**: first thing after *Begin* was a Dawn card + 45 s "Day" with nothing to do, in a night-lit alley labelled 06:00 → 18:00. | director (+ ux card text) | **fixed (code)**: a fresh group starts in the Prologue and goes straight to dusk; Day is 25 s; Day objective now "talk over tonight's choice". Remaining: Day still has no content (see #14). |
| 6 | **The Lantern board covers the alley the instant night falls**, so a new player never sees the Lanterns light up in the world the broadcast just described. | ux (LoopHUD) | **filed** (delay auto-open ~5 s on the first night). |
| 7 | **A dead survivor comes back as the same person** (same model/name), contradicting "a new survivor wakes". | director (`NetSession.NewSurvivorRpc`) | **fixed (code)**: you wake as the next survivor nobody in the group is playing, with their ID card and 「新しい誰かが、路地で目を覚ます。」 |
| 8 | **Development Console pops over the game** on any exception in development builds. | director (`SystemsRoot`) / lead (build type) | **fixed (code)**: hidden in player builds (`-hh-console` restores). |

### P2 — rough edges

| # | Issue | Owner | Status |
|---|---|---|---|
| 9 | Last Train could kill on a stale client position (fall/left-behind) — REVIEW R10. | director | **fixed (code)**: a kill must hold 0.4 s (client body) / 0.12 s (host). |
| 10 | PlayerLink reflection allocations every frame — REVIEW G1. | director | **fixed (code)**: typed calls. |
| 11 | Only two trials exist (Last Train, Car Park), so every night offers the same two; after both Seals the loop has nothing new. | lead (Vending/Ledger frozen) | **filed** (known; noted for the roadmap). |
| 12 | The loop gives no sense of the wider city between trials (no other survivors, no news). | director | **built (part)**: dawn broadcast with the city's survivor count (only falls), flavour lines, dusk "how many lights tonight", the broadcast's verdict after a trial, chapter cards. |
| 13 | The opening's figure reuses the Car Park hunter model; referenced from `StoryConfig`, so its textures are resident while in the hub. | director / character | open (acceptable now; switch to an Addressable/Resources load if memory is tight on the phone). |
| 14 | Day has no content (scavenging is a later milestone). | lead / director | open: a small daytime vignette per day is in docs/STORY.md §8. |

## Wave 3 runs (2026-12-23)

Evidence root: `C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/director/`. Windows smoke builds (D3D11, Mono, development):
**B1** 10:17 (first wave-3 build), **B2** 11:55 (audit fixes round 1), **B3** 12:21 (round 2: A6, A8–A12).

| Run | Build | Result | Evidence |
|---|---|---|---|
| net_smoke `opening` (headless) | B1 | all story lines present; missed only `chapter card 2` (the bot quit 9 s after dawn; fixed: story runs linger) | `smoke/opening.out` |
| net_smoke `skip opening2 loop redlight full death solo` | B1 | **all PASS** | `smoke/all.out` |
| Windowed solo, real Last Train | B1 | prologue → dusk → trial OK; the **bot** could not reach car 6's release in the real train (bot nav, greybox fine) → death → new-survivor dawn | `cap_solo/solo/` (70 shots) |
| Windowed solo, greybox train | B2 | **PASS** (opening → Last Train cleared → dawn 2 → chapter 2 card) | `cap2_solo/solo/` (85 shots) |
| Windowed duo (host + client) | B2 | **PASS** | `cap2_duo/host/`, `cap2_duo/client/` |
| net_smoke all 8 scenarios (headless) | B3 | **all 8 PASS**; `opening` now logs `chapter card 2` inside the Day; duo: `client1 asked for survivor 0 (taken): gets 1`; the figure is at 20.0 m on both peers | `smoke/b3_*.out` |
| P0 Title soft-lock check (windowed, `-hh-solo` fires during the backdrop load) | B2 | **fixed, verified**: `'CityTest_Alley01' waits for the Title backdrop…` → load → `prologue begins`, 0 exceptions | `cap_title/`, `title_p0.log` |

### Re-audit: the first 10 minutes, as a new player (harsh)

What works now (B2 captures): the game opens on black with the 22:47 platform stamp and the station PA, cuts out,
and the 第一章 暗転 card lands. The wake shot is the best moment in the game so far: the survivor lying on the wet
ground (feel's lying pose), the camera low, the lit alley behind. The ID card reads cleanly. Control is handed over
with one clear task at a time, top-centre. The phone is found, its lock screen tells the backstory in four lines
without one word of exposition. The figure at the end of the alley now reads as a helmeted silhouette with a torch
(`cap2_solo/solo/023_…Watcher_sweep.png`). The broadcast explains Lanterns, Grace and the red light, and Grace
appears on the line that names it (`036_…Broadcast_grace.png`). Dusk → the first Lantern → the Last Train with its
House line → result → dawn with the city's survivor count → chapter 2.

Still weak (honest):
- The cold open is 15 s of **text on black**; it depends on the audio carrying it.
- The broadcast is ~45 s of **standing and listening**. I added two world cues (the first light coming on, a red glow down
  the alley) but in B2 they were off-camera; B3 puts them ahead of the player. It is still the slowest part.
- Day (25 s) still has nothing to do.
- The first trial after the hub load: a **27 s freeze** (see below) in the windowed build.

### Found in the captures and fixed (director)

| # | Issue (evidence) | Status |
|---|---|---|
| A1 | Place stamp and ID card: JP and EN lines drawn on top of each other (`cap_solo/solo/012_…Wake_id.png`) | fixed, verified B2 |
| A2 | Skip control showed `□□` (missing ▸ glyph) | fixed, verified B2 |
| A3 | Coach card: accent and tick drawn as big red squares; card sat over the survivor's body | fixed (stretched, moved to top-centre), verified B2 |
| A4 | House card collided with the Last Train's own intro card (`cap_solo/solo/047_…trial_start_2s.png`) | fixed (now a line under it), verified B2 |
| A5 | The figure at 30 m was a speck | fixed (14–20 m + cold backlight), verified B2 |
| A6 | Figure distance differed per peer (host 20 m, client 14 m: the ray hit the other player) | fixed (players ignored), B3 |
| A7 | **The whole Dawn was lost**: a 27 s hitch after the trial → hub load ran Dawn's timer out in one frame before the stall shift; the broadcast's verdict then played over Day 2 (`cap_solo/solo/063_…Dawn_report.png`, "worst 27448 ms") | fixed (Campaign/StoryDirector skip the stall frame; verdict only while the trial is up), B3 |
| A8 | Chapter-2 card landed on top of the Lantern board when the day was cut short (`cap2_solo/solo/084_…Night_board.png`) | fixed (shown 4.8 s into Day only; otherwise waits for the next dawn), B3 |
| A9 | Chapter card: JP title and spaced EN overlapped (`cap2_solo/solo/009_…ColdOpen_chapter.png`) | fixed, B3 |
| A10 | Duo: **both players were Kaito** (two identical survivors, `cap2_duo/client/031_…png`) | fixed (server gives the next free survivor), B3 |
| A11 | "Camera button" tip repeated inside the Last Train after the opening taught it | fixed (the coach marks `hint.camera` on any toggle), B3 |
| A12 | First-night coach text wrapped out of its plate | fixed (shorter), B3 |
| A13 | Broadcast lines vs voiced clips (2.8 s horn echo; newest line cuts the last) | retimed (~1.8 s of echo kept), B1 |

| A14 | ux's StoryOverlay review (1)–(9) plus the lead's note: the time was shown twice in the stamp ("23:41 渋谷 / 23:41 Shibuya"). Fixed: title, stamp and ID layout; coach accent; phone text ≥ 22/25 (its glass panel was an unstretched 100×100 square); shadows on world-overlaid text; stamp and ID moved above the joystick; coach hidden under the Lantern board and cleared when the prologue ends; skip moved bottom-right, clear of the LCD; time shown once (`TimeOnce`) | fixed; checked in `art/renders/ux/after/alley_story_*.png` (13:15). (8) and (9) checked by layout only |

### Filed to other owners (INBOX)

| # | Issue | Owner | Pri |
|---|---|---|---|
| F1 | **27 s freeze** right after loading the hub from the Last Train (windowed Win build, first time). Likely shader/asset warm-up of the hub. On a phone this looks like a crash. | lead (+visuals) | P1 |
| F2 | PerfHUD (`30 fps worst 33 ms 1212x540`) is on by default over the Grace widget in every build | lead (visuals/carpark builders place it) | P2 |
| F3 | Grace pip flashes visible for a frame at the wake hand-over before `GraceHidden` applies | ux | P3 |
| F4 | Crouching doesn't read in third person (bot `crouching=True` but the body looks upright in the Watcher shots) | feel | P2 |
| F5 | Two survivors lying at the wake overlap each other (spawn slots too close for the lying pose) | feel / lead (PlayerSpawns are visuals') | P3 |
| F6 | Host camera clipped into the vending machine at Dusk (`cap2_duo/host/042_…Dusk_lit.png`) | feel | P3 |
| F7 | First-clear thought plays under the dimmed result card (subtitle band below the result panel) | ux | P3 |

### Open (director)
- NetBot can't finish the real Last Train (release handle in car 6 unreachable at 20.8 m): use greybox for loop tests.
- The broadcast is still long; next step is a camera-free "look up" moment or shortening lines 1–2.
- The Day still has no content (docs/STORY.md §8).
