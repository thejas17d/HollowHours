# Hollow Hours — Story presentation & onboarding

Owner: **director** (wave 3). Code: `Unity/Assets/HollowHours/Scripts/Runtime/Story/`, data `Unity/Assets/HollowHours/Data/Story/`.
The world and the long arc are in `docs/GAME_DESIGN.md` §2–§7; this file is how the game *tells* it. Every line is
original writing (nothing from any show or manga). All text is Japanese first, English under it.

## 1. Goals

1. **The first ten minutes hook a new player.** Before v0.3 a new player pressed "Begin the night", got a "Day 1 / DAWN"
   card in a night-lit alley, a 45 s "rest" with nothing to do, and a board of Lanterns nobody had explained. Grace sat
   on the HUD from second one. The story existed only in GAME_DESIGN.md.
2. **Teach by doing, in the world.** Move, look, camera, sprint, interact, crouch are taught by things that happen in the
   alley (a phone buzzing on the ground, a figure with a torch at the far end), with one small coach card at a time.
3. **Explain the rules diegetically.** Lanterns, Grace and the red light are explained by the city's *night broadcast*
   (夜間放送) — the voice that will speak every dawn and dusk from now on.
4. **Co-op correct.** The server drives the opening; every peer presents it locally; late joiners land in the current
   beat; nobody can block the group; the host can hold to skip.

## 2. The opening (`StoryDirector` + `StoryStage`)

Plays when a campaign starts for a **fresh group** (no Seals in the group) and **someone in it has not seen it**
(`hintsShown` contains `story.prologue` once seen; it travels in the join payload, field 6). `-hh-prologue play|skip`
overrides; bots skip it by default so older loop tests stay short. The campaign enters a new loop phase,
`LoopPhase.Prologue (10)`, instead of the first Dawn, and goes straight to **Dusk** when the opening ends.

| Beat | Length | What happens | Taught |
|---|---|---|---|
| **ColdOpen** | 15.5 s | Black + letterbox. Platform ambience. Stamp 「22:47　渋谷駅　2番線」. Station PA: 「まもなく、最終電車が発車いたします。」「お急ぎください。」 At 9.2 s a hard electrical **blackout** cut (it cuts the PA echo off) (sound out, sting). Chapter card **第一章 暗転 / Chapter One: Blackout** — 「街の灯りが、一斉に消えた夜。」 | — |
| **Wake** | 11 s | Fade up in the alley. Story camera (Cinemachine, priority 100) starts low by the survivor's face on the wet ground and rises, slowly orbiting, to the gameplay shoulder framing. `WakeUp` animator trigger if the rig has one. Stamp 「翌日　17:41　渋谷・百軒小路」 (*they lost a day*). The survivor's **ID card** (name, age, job from `SurvivorCatalog`). At 8.2 s control is handed over; thought: 「……誰か、いないのか。」 | — |
| **Explore** | until the phone is read (+7 s), someone walks 13 m down the alley, or 75 s | A phone lies face-up 6.5 m ahead, screen glowing, buzzing. Coach: **Move → Look → Camera → Sprint → Interact**. Reading it shows the lock screen: 「圏外」, Yuki's messages from 22:46–23:10 the night before (「終電、間に合った？」…「ねえ、電気が」), 14 missed calls. Thought: 「……昨日の夜から、何も来てない。」 | move, look, camera toggle, sprint, interact |
| **Watcher** | 14 s | 16–30 m down the alley (raycast), a figure in a helmet clicks a torch on, stutters, sweeps the alley, then goes dark and is gone (Hunter model via `HunterVisuals`, spot-light fallback). Objective 「路地の奥に誰かいる — 身を低くしろ」; coach: **Crouch**. Thought: 「……今のは、誰だ。」 Foreshadows the Wardens / the Car Park hunter. | crouch |
| **Broadcast** | ~44 s (voiced; each line keeps ~1.8 s of its loudspeaker echo) | Chime up. The night broadcast, calm and polite (table below). **Grace appears on the HUD on the line that names it** and pulses. Chime down. Thought: 「……試練？　猶予？」 | Lanterns, Grace, red light |
| **Done** | — | `Campaign.ServerEndPrologue()` → Dusk ("日暮れです。今夜の灯りは、一つです。") → Night. First night only: coach "stand under the Lantern and hold the action button", thought 「あの灯り……あれが、試練か。」 | choosing a Lantern |

The first broadcast (`StoryLines.FirstBroadcast`):

| JP | EN |
|---|---|
| こちらは、夜間放送です。 | This is the night broadcast. |
| 街に残っている皆さまに、お知らせいたします。 | An announcement for everyone still left in the city. |
| 今夜から、灯りのともる建物は、すべて試練の場となります。 | From tonight, every building with a light on is a trial. |
| 試練を越えた方には、猶予が与えられます。 | Those who clear a trial are given Grace: more days. |
| 猶予が尽きた方のもとには、赤い光がまいります。 | When your Grace runs out, the red light will come for you. |
| **皆さまの猶予は、残り三日です。** (Grace appears) | Each of you has three days of Grace. |
| それでは、良い夜を。 | Have a good night. |

Total: ~1:45 played straight through, ~2:30 for a player who explores. Hold **スキップ** (1.1 s; Enter on PC) at any beat
— host/solo only; the opening then ends for everyone and Grace pulses so it is still noticed.

### Multiplayer rules

- Server owns `Beat`, `BeatStart` (server time) and `PhoneRead` (NetworkVariables on the NetSession object).
  `ServerPrepare()` sets ColdOpen while the hub loads (everyone goes black at once); `ServerBegin()` starts the clock
  when every peer has loaded the hub.
- Each peer's `StoryStage` plays cues by crossing times in the current beat; a peer that arrives more than 0.75 s into a
  beat gets its *state* only (no camera move, no lines it missed). Late joiners after the opening get nothing.
- One player reading the phone counts for the group; the alley gate uses the furthest player.
- Skip is a server RPC accepted only from the host. A skip during the hub load is remembered and honoured on arrival.
- Leaving to the lobby (`ServerResetToLobby`) aborts the opening.
- The first night's choose-coach, the dawn broadcast, chapter cards, House cards and verdicts are all client-local
  reactions to synced loop state (`StoryBeats`), so they need no extra network traffic.

## 3. Story beats across the loop (`StoryBeats`)

| When | What | Notes |
|---|---|---|
| Every **Dawn** (not the quiet day-1 dawn of the opening) | Chime; broadcast 「おはようございます。本日の生存者は、1,306名です。」 then one flavour line (cycles) | The **survivor count** only falls (`StoryLines.SurvivorCount(day)`, deterministic per day, floor 41): the hook toward chapter 2 *The Count* and the Census. |
| Dawn after a death | New survivor's ID card + 「新しい誰かが、路地で目を覚ます。」 | |
| Dawn, after the broadcast | **Chapter card** the first time a session reaches the hub, or when the group's Seals open a new chapter (saved as `story.chapter.N`) | Chapter titles from `Progression`; one line each from `StoryLines.ChapterLines`. |
| **Dusk** | Chime; 「日暮れです。今夜の灯りは、二つです。」 | Ties the "Lanterns" to the broadcast's "lights". |
| First **Night** | Coach + thought (above), until the local player votes | Glows the Action button (`StoryState.CoachButton`) when ux wires it. |
| **Trial start** (black intro) | House card: 「糸の試練。全員で生きるか、全員で死ぬか。」 etc. + trial sting | Skipped for late joiners. Practice runs too. |
| **Trial result** (campaign) | First Last Train clear: 「……止まった。生きてる。」 Then the broadcast: 「おめでとうございます。猶予が一日、加算されました。」 or 「残念です。」 | Not for practice or late joiners. |

## 4. Survivors

The four starting survivors (`SurvivorCatalog`): 篠原 海斗 Kaito (27, bicycle courier), 武田 蓮 Ren (42, sales manager who
missed the last train home), 荒川 美緒 Mio (20, art student, konbini night shifts in Koenji), 森本 沙希 Saki (34, ER nurse in
Shinjuku). Their ID card shows at the wake and whenever a new survivor wakes. Their inner voice speaks the thoughts
(speaker = their name; thoughts are **text only**, not voiced — the same JP line would otherwise need four voices).
The phone's "ゆき / Yuki" is someone the survivor was going home to — deliberately unspecified so it fits all four.

## 5. Tutorial coach (`TutorialCoach`)

One lesson card at a time (top-centre, `StoryOverlay.Coach`), ticked off when done (1.3 s), never blocking:

| Lesson | Done when | Key shown (touch / PC / pad) |
|---|---|---|
| Move 歩く | walked 2.5 m | drag left half / W A S D / L |
| Look 見回す | turned 90° | drag right half / mouse / R |
| Camera 自分の目で見る | toggled TPP/FPP (auto-dismiss 9 s) | camera button / V |
| Sprint 走る | > 4.3 m/s for 0.5 s | stick to the edge / Shift / L3 |
| Interact 拾う | read the phone (shown within 3.2 m, hidden beyond 5 m) | action button / E / X |
| Crouch しゃがめ | crouched 0.35 s during the Watcher | crouch button / C |

Completing a lesson also marks the matching GameHUD first-time hint (`hint.<id>`), so the Last Train doesn't re-teach it.

## 6. Files

| File | Role |
|---|---|
| `StoryDirector.cs` | NetworkBehaviour on the NetSession prefab: who plays, beat machine, skip/phone RPCs, objective text |
| `StoryStage.cs` | per-peer presentation in the hub: cues, story camera, phone prop (`StoryPhone : IInteractable`), the watcher |
| `StoryOverlay.cs` | DontDestroyOnLoad canvas (sort 45): black, letterbox, title/chapter cards, stamps, lines over black, ID card, coach card, phone screen, hold-to-skip |
| `StoryBeats.cs` | loop beats (dawn/dusk broadcast, chapter cards, House cards, verdicts, first-night coach) |
| `TutorialCoach.cs` | lessons |
| `StoryLines.cs` | every line (JP/EN). Voiced lines are also in `tools/audio/voice_lines.json` (`story_*`) |
| `StoryState.cs` | flags other systems read: `Cinematic`, `GraceHidden`, `GracePulseUntil`, `CoachButton`, `PrologueRunning` |
| `StoryAudio.cs` | story sounds and stings through `AudioDirector` (null-safe) |
| `StoryConfig.cs` / `Data/Story/StoryConfig.asset` | timings, watcher prefab (built by `NetBuilder.BuildStoryConfig`) |

## 7. Testing

- `python -I tools/net_smoke.py opening` (solo), `opening2` (host + client), `skip` (host skips at Wake). Add
  `--capture <dir>` to run windowed and screenshot every beat (`-hh-capture`, `Net/Capture.cs`; index in `captures.txt`).
- Bots play the opening like a player (`NetBot.PrologueRun`): look, switch camera twice, walk to and read the phone,
  walk on, crouch when the torch comes on.
- Replay the opening on a device: Settings has no button yet; clear `story.prologue` from the save (or `-hh-prologue play`).

## 8. Next (not built)

- Census hooks: the survivor count should eventually come from the server (real players across groups) and the chapter-2
  card should be paired with the first Glass/Masks Lantern.
- A daytime vignette per day (a found note, a radio, a drone overhead) to give the Day phase content.
- Voice for the survivors' thoughts (per-survivor voice) if the audio pass has room.
