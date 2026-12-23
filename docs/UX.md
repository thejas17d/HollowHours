# Hollow Hours — UX (screens, HUD, touch controls)

Owner: **ux** (Wave 3). Scope: everything on screen that is not the 3D world — Title, lobby, survivor select, HUD, touch
controls, prompts, pause/settings, result cards, Lantern board, Seals codex, subtitles, toasts/hints, downed / revive /
Shade overlays, the danger cue, loading screens and trial title cards.

Files: `Scripts/Runtime/UI/*`, `Game/GameHUD.cs`, `Game/HudKit.cs`, `Loop/LoopHUD.cs`, `Loop/SealsCodex.cs`,
`Net/TitleScreen.cs`, `Scripts/Editor/Player/PlayerUIBuilder.cs` (builds `Prefabs/UI/TouchHUD.prefab` + `UI/HHTheme.asset`),
capture harness `Scripts/Editor/UX/UXCaptureTests.cs`.

---

## 1. Audit of v0.2.0 (before)

Evidence: the v0.2.0 renders in `art/renders/player/` (`alley_tpp_walk.png`, `gray_tpp_prompt.png`,
`gray_tpp_hold_ring.png`, `gray_tpp_touch_sprint.png`, `gray_ui_pause_menu.png`, `gray_ui_settings_only.png`,
`gray_tpp_spectate.png`) plus a code audit of every owned screen with sizes measured in reference pixels.

**Scale facts used throughout.** All canvases are `ScaleWithScreenSize`, reference 2424×1080, match height. On the Pixel
10a (2424×1080) one reference px is one device px. The screen is ≈ 65.7 mm tall → **1 ref px ≈ 0.061 mm**, and with
≈ 2.6 px per sp **text under ~26 px is below 10 sp** (too small for a phone at arm's length). A comfortable touch target
is ≥ 9 mm ≈ **150 ref px**.

| # | Finding (v0.2.0) | Evidence | Severity |
|---|---|---|---|
| A1 | English secondary labels were 15–18 px (≈ 6–7 sp): button EN lines, pause-menu row captions (`CAMERA`, `LOOK SENSITIVITY`), prompt EN line, Seals codex cell text (13–15 px), Lantern card blurbs/meta (16–19 px), dawn report (19–23 px). Unreadable on a phone. | `gray_ui_pause_menu.png` (row captions), `gray_tpp_prompt.png` ("PULL LEVER · HOLD") | High |
| A2 | Touch targets too small: Action 176, Jump 132 (8.1 mm — the life-or-death button in Last Train), Crouch 112, Camera 96, Pause 80 px (4.9 mm). | `TouchHUD.prefab` / old `PlayerUIBuilder` | High |
| A3 | The Action button showed the same dot for every interaction; nothing told you *what* it would do, and it looked identical when there was nothing to use. | `gray_tpp_prompt.png` | High |
| A4 | The pause button (TouchHUD, top-left 96,−86) sat on top of the Grace readout (GameHUD, top-left 64,−40). | `alley_tpp_walk.png` | Medium |
| A5 | HUD was always on at full strength (Grace, objective, readouts) — busy and not cinematic; nothing faded when it stopped mattering. | code: old `GameHUD.Update` | Medium |
| A6 | Settings missing: text size, subtitle size/background, control size/opacity/layout, haptics, screen shake, colour assist, per-bus volumes (the audio owner shipped bus volumes with no UI). The Title had its own crude settings panel (± buttons). | `gray_ui_settings_only.png`, old `TitleScreen.BuildSettings` | High |
| A7 | Error states: disconnect / join failure were a single small English status line (24 px) bottom-left, no Japanese, no visual weight; "connecting…" had no activity indicator. | old `TitleScreen.SetStatus` | High |
| A8 | No loading screen — black during NGO scene loads, no destination, no tips; trial intros were black with only a toast. | code | Medium |
| A9 | No teammate awareness: a downed teammate off-screen was invisible; no names over heads. | code | High (co-op) |
| A10 | No danger feedback outside audio: nothing on screen or in the hand when a hunter closed in. | code | Medium |
| A11 | Lobby: players as a text list with ●/○; no portraits, no colours, no empty state ("you are alone, share this code"). Survivor select: 210 px thumbnails, 18–22 px names. | old `TitleScreen.RefreshLobby/FillSurvivors` | Medium |
| A12 | Panels switched instantly (SetActive) — no transitions anywhere. | code | Medium |
| A13 | Text inputs used the legacy `InputField` with the built-in Latin font — Japanese names could not render. | old `TitleScreen.Field` | Medium |
| A14 | Safe area: the Title computed its own safe area once from `Screen.safeArea` (wrong in the editor / captures and after rotation); LoopHUD and the codex ignored it; the Seals codex grid was 2440 px wide (off-screen on 16:9 and cut by the notch on the Pixel). | code | Medium |
| A15 | Colour alone carried meaning in places (alert readouts turned red; vote "your choice" only red). | code | Low |
| A16 | Subtitles: one fixed size, no backdrop option, speaker not distinguished. | code | Medium |

---

## 2. Principles

1. **Quiet until it matters.** Every HUD element has a resting alpha and a "matters now" alpha (see §4). Nothing blinks
   unless it is a warning; warnings never use colour alone (blink + text).
2. **Japanese above English**, always: JP in the primary size, EN one step smaller in InkDim, short EN labels as tracked
   capitals.
3. **Diegetic where it can be:** the danger cue is a darkening of the frame and a heartbeat in the hand, not a meter;
   teammate markers are small and only strong for a downed teammate.
4. **Thumb-first layout**: everything you tap in play is in the bottom corners or the top-left; reading material is top
   centre / left; nothing tappable sits under a thumb's resting place.
5. **Same look everywhere** through `HudKit` (other owners' trial HUDs use it too).

### Type scale (reference px; ≈ sp = px / 2.6)

| Token | px | Use |
|---|---|---|
| caption | 22 | caps labels (`GRACE`, row EN captions) — minimum for any text |
| label | 26 | secondary lines, EN under JP |
| body | 30 | body text, toasts, settings JP labels (32) |
| bodyL | 36 | objective JP, prompt JP (38) |
| title | 56 | panel headings |
| display | 104 | title, verdicts (132), loading destination (84), trial title card (120) |

Subtitles: speaker 26 (serif, speaker colour), JP 42, EN 32 (82 % ink); ×0.85 / ×1 / ×1.25 by setting.
The HUD's scalable texts follow **Text size** (×0.9 / 1 / 1.15 / 1.3).

### Colour

| Token | Value | Use |
|---|---|---|
| Ink | `#E8E6E1` | text |
| InkDim | Ink @ 71 % | EN lines, captions |
| InkFaint | Ink @ 44 % | hints, footers |
| Accent | `#C8283A` (colour assist: `#FF6B3D`) | Grace, danger, primary action |
| Calm | `#9FB8C9` | Shade, pings |
| Lcd | `#FFA83A` | trial readouts (diegetic LCD) |
| Plate | `#09090B` @ 78 % | button / card plates |
| Player colours | Okabe–Ito based: orange, sky blue, bluish green, yellow, reddish purple, white | lobby stripes, name tags, speaker names |

Fonts: Noto Sans JP (UI), Noto Serif JP (titles, verdicts, speaker names), mono via TMP `<mspace>` on Noto Sans.

---

## 3. Layout map (landscape, Pixel 10a 2424×1080, safe area with the camera cut-out on the left)

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ [II] 猶予 GRACE            ── objective JP 36 ──             ┌ LCD readouts ┐ │
│      残り3日  3 days left     objective EN 26               │ label  VALUE │ │
│      印 2 SEALS            ┌ toast plate (under objective) ┐ └──────────────┘ │
│                            └───────────────────────────────┘  変則 variants  │
│ ┌ ヒント TIP ┐                                                                │
│ │ hint card  │                 (downed ring / revive centre)    [視点]        │
│ └────────────┘                                                  [Action]  [しゃがむ] │
│   (joystick, floats         ┌ subtitles: speaker / JP / EN ┐  prompt ◀ [ ◆ ]  │
│    under the thumb)         └──────────────────────────────┘             [跳ぶ] │
└──────────────────────────────────────────────────────────────────────────────┘
```

Touch controls (`Prefabs/UI/TouchHUD.prefab`, anchors bottom-right unless noted; visual size, hit radius in InputHub
= 1.3–1.6 × visual):

| Control | Pos (ref px) | Size | mm | Notes |
|---|---|---|---|---|
| Action | BR (−312, 236) | 190 | 11.6 | contextual icon; ≈ hidden (14 %) when nothing to use, pops + glow when something is in reach; hold ring 222 |
| Jump | BR (−122, 150) | 150 | 9.2 | at the thumb's rest |
| Crouch | BR (−118, 350) | 132 | 8.1 | toggled state shown by icon + fill |
| Camera | BR (−300, 470) | 112 | 6.9 | rare; out of the thumb arc |
| Pause | TL (82, −74) | 96 | 5.9 | hit radius 1.6× → 9.4 mm |
| Joystick | BL rest (300, 270) | 236 base / 110 knob | | floats to the touch point; sprint ring + 走る label at the rim |
| Prompt | left of Action | text 38/25 | | JP over EN, accent rule, gradient backdrop; desktop: key cap E / pad X(□) right of the crosshair |

All positions/sizes are offset by **Settings → Controls** (global button size 80–130 %, opacity 12–60 %, per-button
layout editor). Contextual Action icons come from `IInteractable.Anim`: generic ◇, press (button + chevron), pull
(lever), pick up (tray + arrow), revive (cross), push (arrow into a wall).

---

## 4. HUD layers and fade policy (`GameHUD`)

| Element | Where | Resting | Full strength when |
|---|---|---|---|
| Grace (猶予) | top-left, right of pause | hub 55 %, trial 0 %, else 40 % | 8 s after any change / scene start, pause open, last night, red light (pulse), story `GracePulseUntil`; hidden while `StoryState.GraceHidden` |
| Objective | top centre | 62 % after 7 s | on change (pop + accent rule draws in); hidden under menus/result |
| Trial readouts | top-right LCD plate | 92 % | alerts blink + recolour |
| Toast | under the objective | — | 2–6 s, rise-in, plate sized to text |
| Hint | left middle card "ヒント TIP" | — | first time per id (queued, 6.5 s) |
| Subtitles | bottom centre (narrower + lower with touch controls) | — | speaker colour, optional backdrop |
| Downed | centre | — | bleed ring (accent) + seconds (blink < 10 s), revive ring, crawl hint, self-revive hold button (touch / E / pad West), heartbeat vignette, haptic thud |
| Reviving | centre-low | — | "助け起こしている…" + bar |
| Teammate markers | world-anchored | name tag ≤ 16 m in view at ≤ 70 % | downed teammate: ring with bleed-out, seconds and distance, clamped to the screen edge with an arrow when off-screen/behind |
| Danger cue | screen edges | 0 | active hunter ≤ 15 m: edge darkens to deep red, breathing with a heartbeat (62→122 bpm), darker on the hunter's side, haptic beat when it hunts you |
| Shade | top title + bottom-right Next / Ping | — | tap anywhere to switch who you watch |
| Result card | full screen card | — | verdict 生還/失敗, trial, reason, time · survivors, Grace before → after, Seal; buttons right-to-left by role; gamepad focus |
| Loading | over everything | — | during NGO scene loads: destination (trial name / alley + day), a JP/EN tip, spinner |
| Trial title card | over the trial's black intro | — | house + rank, 「title」, objective |

Story flags honoured: `StoryState.Cinematic` hides touch controls and blocks the pause menu, `CoachButton` pulses that
touch button's ring in the accent, `GraceHidden`, `GracePulseUntil`, `PrologueRunning` (no "Day N" on the loading screen).
LoopHUD shows nothing in `LoopPhase.Prologue`, and delays the first-ever Lantern board 5 s so the Lantern can light in the
alley first.

---

## 5. Menus

**Title** (`Net/TitleScreen.cs`): fade from black; title top-left over a left-side shade of the live alley backdrop;
a quiet text menu bottom-left (JP 42 + EN caps, a rule that grows on hover / focus); panels rise/fade in on the right
(`UIPanel`); lobby and survivor select use the full width.
- Solo: three large option cards with a one-line JP/EN explanation (Begin the night = accent).
- Host / Join: option cards; TMP input fields (Japanese-capable) 110 px tall; join tip (code / IP / 127.0.0.1).
- Lobby: room code / IP in LCD mono 72 px; player cards (portrait, name, survivor, Host / Ready / Not ready, player-colour
  stripe) in 3 columns (2 on 16:9); destination column (host chooses; others see it); Ready / Start bottom-right;
  empty state "waiting for friends — share the code".
- Survivor: 520 px portrait, serif name, blurb, thumbnail strip, name field.
- Errors: a notice card bottom-right (accent rule, JP line + EN line, tap to dismiss, 10 s) for join failed, host left,
  connection lost, port busy, invalid IP, online not configured. Work in progress ("接続中…") is a status line with a
  spinner bottom-left.
- First run hint under the menu: "はじめては「ひとりで遊ぶ → 夜を始める」から。"
- Gamepad / keyboard: first control focused on every panel; B / Esc goes back.

**Pause / settings** (`UI/PauseMenu.cs`, built into the TouchHUD prefab): left column title 一時停止 92 px, "the night
does not pause" note, Resume / 印 Seals / Leave (press twice). Right: a settings card with three tabs (LB/RB on a pad):

| Tab | Rows |
|---|---|
| 表示 Display | Graphics 低/中/高 · Text size S/M/L/XL · Subtitles · Subtitle size · Subtitle background · Colour assist · Screen shake |
| 操作 Controls | Camera TPP/FPP · Look sensitivity · Invert look · Button size · Button opacity · Vibration · Button layout → editor |
| 音 Audio | Master · Music · Effects · Ambience · Voice · Interface (`AudioPrefs` buses) |

Everything applies live and saves on close. The Title's Settings opens the same menu in settings-only mode (Back
instead of Resume/Leave). The card scales down on 16:9 so it never covers the left column.

**Layout editor** (`UI/HudLayoutEditor.cs`): every control (and the joystick rest) gets a handle; drag to move
(clamped on screen), pick one and change its size 70–150 %, Reset, Done. Stored in `UIPrefs` (`hh.ui.btn.*`).

**Lantern board** (`LoopHUD`): 680 px cards, house bar + art, title 54, EN 26, blurb 24, meta/variants 21, live votes
with names; "wait for dawn" card; rule line explains majority/tie; countdown in accent.

**Seals codex** (`SealsCodex`): 2200×940 sheet scaled into the safe area; Houses × I–X grid (collected filled in the
House colour, open = outlined, locked = ？ + chapter), story chapters column, legend; Esc / B / Close.

---

## 6. Accessibility

- Text size ×0.9–1.3 for HUD text; subtitle size ×0.85–1.25; subtitle backdrop on by default.
- Colour assist: the accent becomes a high-luminance vermilion (`#FF6B3D`) that separates from dark reds for
  protan/deutan players; player colours are Okabe–Ito based; alerts always blink and carry text, never colour alone.
- Minimum text 22 px (≈ 8.5 sp), body 30 px; touch targets ≥ 150 px for anything used under pressure.
- Haptics can be turned off; screen shake 0–100 % (`UIPrefs.ScreenShake`, read by the camera owner).
- Full keyboard / gamepad navigation in menus (focus edge + scale), Esc/B back everywhere.
- Look acceleration (Settings → 操作 Controls → 視点の加速): 0–100 %, default 35 %, 0 shows 「オフ OFF」. It is stored
  in `UIPrefs.LookAccel` (`hh.ui.lookaccel`) and written to `InputHub.touchLookAccel` when it changes and when a new
  rig appears, but only once the player has set it, so tests that tune the hub directly are left alone.

**Story owns the screen.** While `StoryState.Cinematic` is on or the director's letterbox bars are in
(`GameHUD.StoryLetterboxOn`), the whole gameplay HUD steps back: Grace, pause button, objective, readouts, touch
controls and their pause button. A chapter card without bars leaves the HUD and controls up, because the player can move
under it. The card is centred and the controls sit at the edges.

---

## 7. Screenshots

Capture harness: `HollowHours.EditorTools.UXCaptureTests` (EditMode-hosted play-mode tests). Env: `HH_UX_CAPTURE=1`,
`HH_UX_TAG=<folder>`, `HH_UX_RES=all` (adds 16:9 1920×1080 and 20:9 2400×1080 for key screens). Output
`art/renders/ux/<tag>/<area>_<state>[_<res>].png`. Run one test per Unity session. Each shot also logs a
`[UXCapture] state <shot>: gameplay=… pause=… cine=… rig=… promptA=… vit=…` line to the Unity log.

How it renders (changed 23 Dec): two passes. The world camera renders into its own RT, with its own post-processing.
Then a UI-only camera, parked at y = −20000 with every root canvas bound to it at 1 m, draws that image behind all
canvases and the UI on top. It used to bind the canvases to the world camera at near + 2 cm. With the Title's
`TitleCamera` (near 0.05) that made every TMP label and the gradient veils vanish (`title_*` had no text). That was a
capture-only fault: in the game the canvases are Overlay.

Tests: `A_Title` (main, solo, host, join, join error, survivor, credits, settings tabs, seals, lobby), `B_Alley`
(explore, sprint, prompts tap/hold/FPP, subtitle+toast+hint, pause tabs, layout editor, downed, self-revive, dead,
Shade), `C_Train` (trial HUD, results), `D_CarPark` (HUD, hunter close), `E_Night` (loading, dawn, day, dusk, board,
chosen, trial loading, trial HUD, trial result). The harness backs up and restores the local save.

Before: `art/renders/player/*.png` (v0.2.0). After: `art/renders/ux/after/`.

### 7.1 Status on 23 Dec (after the reboot)

**Captured with the two-pass harness and reviewed.** All runs passed, with no runtime exceptions from GameHUD, TouchHUD,
PauseMenu, HudLayoutEditor, TeammateMarkers, ThreatCue, LoadingScreen, LoopHUD or StoryOverlay.
- `alley_*`: 34 shots, including `alley_story_coach`, `_story_title`, `_story_line_id` and `_story_phone`. These drive
  the director's StoryOverlay API directly for review.
- `train_*`: 9 shots.
- `carpark_*`: 6 shots.
- `night_*`: 12 shots. That run played the opening, so the shots show the prologue, not the loop. Copies are kept as
  `prologue_*.png`. E now forces `-hh-prologue skip`.
- `title_*`: 22 shots, re-captured after the Title fixes: right-hand shade, menu shadows, option heights, dark fields, notice size.

**Verified in the captures:**
- Shadowed text is legible over neon and white signage.
- Controls have outlines: the joystick no longer vanishes over the vending machine.
- The pause button stays while you are a Shade.
- Grace hides under Pause.
- The Downed and Lost cards are laid out, with self-revive on a single line.
- The slider handles are round.
- The layout editor has its header scrim.
- `alley_fpp_prompt` now shows the prompt 「缶を拾う」 and Grace (state: `rig=FirstPerson/1.00 promptA=1.00`). The old
  empty shot came from the one-pass harness.

**Fixed after this review (cs_check green):**
- Downed:
  - Title and caps are now white. They were red on the red damage vignette, and the caps overlapped the timer ring.
  - The hint sits below the ring.
  - On Lost, the cause line sits under the title instead of over the character.
- Result card:
  - The record line reads 「記録 RECORD」 in sans with an mspace clock. The kanji had been squeezed into a monospace run.
  - Tips and toasts no longer draw over the result card, and new tips wait until it closes.
  - Touch controls hide while it is open.
- Lantern board:
  - The gameplay HUD (objective, Grace, LCD) fades out under it.
  - Touch controls hide under it, but the pause button stays.
- Objective: a soft scrim behind it, because it was lost over white signs.
- Subtitles on touch are 1260 wide, so a single kana no longer wraps onto its own line.
- `ThreatCue.PreviewLevel`: the car-park hunter shot forces the edge cue when the hunter is dormant.
- E skips the prologue so it reaches dawn, day, dusk, board, chosen, trial and result. It also waits for the board,
  which holds 5 s on the first night.
- Host's "end the day" and "show the Lanterns" buttons now sit under the hub clock (`GameHUD.TopRightClear`). They sat on
  top of it.
- On the result card, subtitles (the night broadcast) now ride on top of the card in its free bottom-left corner. Before,
  they bled through the veil behind the buttons.
- Toasts drop below the director's top-centre Coach card while one is up.
- Subtitles have their own nested canvas at sort 50. That puts them above LoopHUD (40) and StoryOverlay (45), and below
  Pause (60).
- On the Lantern board:
  - The night broadcast reads in the band under the cards, without the speaker tag.
  - The cards are 20 px higher.
  - The board's 「街を見る」 button moved to bottom right, within right-thumb reach.
  - The "wait for dawn" card is 380 wide, and its title no longer wraps 「夜明けを待/つ」.
- Lantern card meta is two lines: the facts, then the tags and variants. One line had wrapped into the vote count.
  Note: a TMP Ellipsis line disappears completely when its rect is shorter than one line, so keep height ≥ 1.5 × size.
- The Grace scrim is 0.68 and the objective scrim 0.55. Grace was still clipped by white signs in `alley_explore`.
- Title sub-screens:
  - A flat "shelf" shade (`HudKit.ShelfSprite`, 0.8) now sits behind the right-hand column. The gradient had left the
    Host, Join, Credits and Survivor text unreadable over white signs. Verified in the 12:50 `title_*` run.
  - A notice belongs to the screen it was raised on. On the lobby it moves to the bottom centre, because a join error
    sat on the lobby's IP address.
  - The lobby's share hint is two lines (JP, then EN). One long line wrapped into the player cards.

**Requested from other owners** (`docs/coord/INBOX.md`):
- director, StoryOverlay:
  - Title JP and EN overlap.
  - Stamp JP and EN overlap.
  - ID card name and blurb overlap.
  - The Coach accent bar renders as a 100×100 square.
  - Phone and skip text is 18–20 px.
  - No shadow on text over the world.
  - The Coach draws over the Lantern board.
  - The skip label collides with the LCD.
- vending: two 20 px labels.

**How to run a capture.** One per Unity session. Before each run, check ≥ 4 GB free RAM and that `.locks/unity.lock`
is absent, and run `python -I tools/cs_check.py`. Then:

```
HH_UX_CAPTURE=1 HH_UX_TAG=after HH_UX_RES=all HH_WHO=ux python -I tools/with_lock.py unity -- "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Unity.exe" -batchmode -projectPath Unity -runTests -testPlatform EditMode -testFilter HollowHours.EditorTools.UXCaptureTests.A_Title -testResults C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/ux/a.xml -logFile logs/ux_a.log
```

Use `.B_Alley`, `.C_Train`, `.D_CarPark` or `.E_Night` for the others, with the matching `logs/ux_?.log`. After each
run:
- `grep -n "^[A-Za-z.]*Exception" logs/ux_?.log`
- `grep "UXCapture\] state" logs/ux_?.log`

---

## 8. Open issues / next

- **Verified in the final runs (23 Dec, about 12:30–13:40):**
  - A: shelf shade, notice scoping, lobby hint.
  - B: downed/Lost layout, scrims.
  - C: result card, with record label, no tips and no controls.
  - E: board modal, skip-day under the clock, subtitles over the board and the result, wait-card title.
  - All runs passed with no exceptions.
- **StoryOverlay** (director): the overlaps and text sizes listed in INBOX. Until they are fixed, the story title card
  and ID card are the weakest screens in the game.
- **Trial-specific HUDs** owned by other agents: VendingUI still has two 20 px labels.
- **Done after the lead's review:**
  - The letterbox and cinematic rule above.
  - The Title corner shows `v{Application.version}`, plus "· dev build" only in development builds.
  - Downed 「倒れた」 / DOWNED spacing (title up 20, caps 22 px clear).
  - A join error is no longer shown twice: `ShowError` clears the status row, and the A harness now shoots
    `title_join_connecting` then `title_join_error`, like the real flow.
  - A look-acceleration row; the Controls page has 8 rows at a 92 px step.
  - Grace's scrim is now a sibling of the block, so it stays 0.75 dark while the block rests dimmed. Resting alpha is
    0.6 in free roam and 0.72 in the hub. 「3 days left」 had washed out over the white sign in `alley_explore`.
  - The threat cue's side wash is a readable blood-red (0.45, 0.02, 0.05) and pulses with the heartbeat, so its
    direction reads on a phone. The edge still only darkens.
  - All of this is verified in the A/B/D runs after BuildAll (`logs/ux_buildui.log`, clean). In `carpark_*` the
    objective is empty and the hunter dormant, because the car park now opens with an intro phase (CarParkTrial
    `P.Intro`); that is not a HUD fault.
- **Haptics:** they use predefined effects on API 29+ and are untested on a device from here.
- **TMP underlay:** the material is cloned at runtime. Its `UNDERLAY_ON` variant ships because `UITheme.sansShadow` (an
  asset) uses the same shader with that keyword. Glyphs that spill onto a second dynamic atlas page lose the underlay.
