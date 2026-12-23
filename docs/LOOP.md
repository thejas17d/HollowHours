# Hollow Hours — the session loop (M3, owner: loop)

How a session flows from the hub to a trial and back, and the rules behind each step: Grace, Lanterns, the vote, the
red light, Seals, story unlocks, variants, plus Last Train's retune. Code lives in `Scripts/Runtime/Loop/`, assets in `Data/Loop/`.
Networking basics are in `NET.md`, and the design intent is in `GAME_DESIGN.md` §2–§5.

## 1. One night, step by step

| Phase (`LoopPhase`) | Where | What happens | Ends when |
|---|---|---|---|
| `Prologue` (10) | hub | **Only the first night of a fresh group** where someone hasn't seen it (wave 3, director): the story opening — cold open, waking in the alley, the phone, the figure, the night broadcast that explains Lanterns, Grace and the red light (docs/STORY.md §2). Day 1's dawn is settled quietly (no card, no report). Clock 17:41 → 17:59. | `StoryDirector` finishes or the host holds Skip → **Dusk** |
| `Dawn` | hub (Shibuya alley) | Day N begins. Every peer settles the night that just ended for its **own** survivor (`GameProgress.ApplyDawn`): if they cleared a trial they keep their Grace, if they lived through the night without one they lose 1 day, and a dead survivor is replaced by a new one with 3 days. Title card "夜明け / DAY N · DAWN" and a dawn report (your change plus everyone's Grace). Anyone now at Grace 0 gets the **red light**. | `dawnSeconds` (7 s) after the last red light finishes |
| `Day` | hub | Placeholder for scavenging (later milestone). The HUD shows Day N and a 06:00 → 18:00 clock. The host can end the day early with "夜を待たない / End the day now". | `daySeconds` (**25 s** since wave 3 — 45 s had nothing in it; `-hh-day`) or the host |
| `Dusk` | hub | The server rolls tonight's **Lanterns** (2–4). They light one by one down the alley, each a paper lantern in its House colour with a beam into the sky. | `duskSeconds` (6 s) |
| `Night` | hub | **Choosing.** The Lantern board opens (cards). Players can also stand under a Lantern and hold to choose it. | the vote resolves (§3) |
| `Chosen` | hub | The choice is announced (title card), then the trial scene loads for everyone. "Wait for dawn" reloads the hub instead. | `chosenSeconds` (4.5 s) |
| `InTrial` | trial scene | The trial runs with its variants. The result card shows the Grace change and the Seal. The host taps **夜明けへ / On to dawn** (there is no Retry in the campaign). | host → hub, next `Dawn` |
| `Lost` | hub | Every member is dead (all Shades). "全員が失われた". The host taps **Begin again with new survivors**. | host → hub `Dawn` (no tick) |
| `Practice` / `FreeRoam` | any | Title → Practice (a trial) or free roam. **Nothing counts**: no Grace, no Seals, and Retry is allowed. | result card → lobby |

The server owns all of it (`Campaign`, a component on the persistent `NetSession` object). Phase, times, Lanterns, votes
and the choice are NetworkVariables/Lists, so a late joiner or a reconnecting player sees the current state at once.
Clients only draw: `LoopHUD` (cards, board), `HubLanterns` (world) and `RedLight` (world). Scene changes go through
`SceneFlow.ServerLoad` (NGO scene manager), so everyone loads together. The next phase starts on `LoadEventCompleted`.

## 2. Grace (per player, in the local save)

* A new survivor starts with **3 days** (`Grace.StartDays`).
* **Clearing** a campaign trial and surviving it adds **rank** days (Last Train: +2) and the Seal.
* **At dawn**: a survivor who lived through the night **without** clearing loses **1 day**. This covers waiting for dawn, failing
  the trial and surviving, and watching others clear it while you were downed and revived. If you cleared, your days stay.
  The first dawn of a session doesn't tick.
* **Grace 0 → the red light.** At dawn (or any hub phase) the server dooms the member: `PlayerVitals.ServerDoom(redLightSeconds = 9 s)`.
  Every peer draws a red shaft out of the sky onto that one player, a burning orb above their head, a ground ring, a
  swelling red light and a heartbeat drone that speeds up. The doomed player sees 「猶予が尽きた。」 and the others get a
  toast. At 0 the player is killed (cause "Grace ran out"): white flash, crack, the shaft collapses. The survivor is lost
  (`Grace.SurvivorLost`) and they watch as a **Shade until the next dawn**. If a trial is chosen in between, they enter it
  as a Shade (spectator), and its result changes nothing for them.
* **Death in a trial** loses the survivor the same way. A new survivor wakes at the next dawn with 3 days.
* The HUD shows Grace top-left as before. At 1 day it adds a pulsing "最後の夜 / Last night" warning. While doomed it pulses red.
* Each client reports its Grace and Seals to the server (`NetSession.ReportLocalProgress`, and in the connection payload
  when joining). The server mirrors them per member and uses them for red lights and Lantern unlocks. Saves stay per device.

### Leaving does not escape a night (REVIEW R5)
When a campaign trial starts, the save records `pendingTrial` (and `pendingDowned` while you are downed or dead). The trial's
result clears it. If the result never arrives, the night is settled as **abandoned** (`GameProgress.SettleAbandonedTrial`):
* you **leave** (pause → Leave) or the app is **killed** (settled at the next launch): if you were downed or dead, the survivor
  is **lost**. If you were standing, it counts as an uncleared night (−1 Grace now).
* the **connection** drops or the host closes the room: never a death, still an uncleared night (−1 Grace).
Grace farming by Retry-after-Clear is gone: the campaign has no Retry, and practice runs never award Grace or Seals.
(Lead: please mirror this decision in GAME_DESIGN §2; see INBOX.)

## 3. Choosing a Lantern: majority vote, the host breaks ties

**Rule.** The eligible voters are the members who are alive and not under the red light (Shades can't choose).
* When everyone has chosen, it resolves at once (so solo resolves on the first tap).
* The first vote starts a **60 s** clock (`voteSeconds`). When more than half of the living agree, the clock drops to **10 s**
  (`majoritySeconds`), so the rest can still change their minds or join in. It never extends.
* When the clock runs out, the **plurality** wins. A tie goes to the **host's** choice if it is among the tied, otherwise to the
  earliest vote among them.
* There is always a **夜明けを待つ / Wait for dawn** card: no trial, and everyone standing loses a day at dawn.
* Votes can be changed until the night resolves. Disconnected players' votes are dropped.

**Why not "the host decides"?** The Houses are about trust (Thread: bond; Masks: trust and betrayal), and the story arc is
a group that has to agree on where to risk their lives. A host-only pick makes everyone else a passenger. A pure majority
with no clock could softlock on an AFK player, and a tie would need a rule anyway. So the majority decides, the clock
guarantees progress, and the host breaks ties (the host already starts sessions and answers result cards, so players
expect it). Shades don't vote because they lose nothing tonight.

## 4. Lanterns: what is offered

`Progression.RollLanterns` (server, seeded per session and day):
* Candidates are the registered trials that have a playable scene in the build, fit the current player count
  (`MinPlayers..MaxPlayers`) and are **unlocked** for the group (§5, using the union of everyone's Seals).
* If the current story chapter has an uncleared trial, one of those is always offered (★ Story tag).
* Count: 2–4 (`lanternsMin/Max`), fewer when fewer are unlocked. With only Last Train registered, tonight has **one Lantern
  plus "Wait for dawn"**.
* A trial the group has **cleared before** comes back as a **replay with variants**: one modifier always, a second with
  `secondVariantChance` (35 %), weighted, respecting `MinPlayers` and exclusive groups. A trial no one has cleared yet is
  always offered plain (tag 新 NEW).

Cards show the art (`TrialDefinition.CardArt`, else a House panel with its glyph), House · rank ★, 終電 / Last Train, the
blurb, players, +N days of Grace, tags (Story / NEW / Seal held), variants in red, and live votes with names.

## 5. Seals codex and story unlocks

`SealsCodex` (Title → 印 Seals; pause menu → 印 SEALS) shows four Houses × ranks I–X. A cell is **collected** (filled in the
House colour), **open** (unlocked, not yet cleared), **locked** ("？" and its chapter) or empty (no trial exists yet). Next to
the grid are the story chapters that have trials, and below are stats (world day, clears, survivors lost).

**Unlock rule** (`Progression.IsUnlocked`): a story trial opens when **every story trial with a lower `StoryOrder` is
sealed**. `StoryOrder` = the chapter number from GAME_DESIGN §5 (Ch1 Blackout: Last Train; Ch2 The Count: Glass II + Iron II;
Ch3 The Price: Masks III + Glass III; …). Trials of the same chapter open together. Side trials (`StoryPath = false`)
are always open. Only registered trials take part, so a chapter with no trials yet doesn't block anything.

## 6. Trial registry (how trials appear)

* Every `TrialDefinition` asset under `Assets/HollowHours/Data/Trials/` is baked into `Data/Loop/TrialRegistry.asset` by
  `NetBuilder.BuildAll` (or the menu *Hollow Hours → Loop → Refresh Trial Registry*), sorted by StoryOrder, House, rank and id.
  `SystemsRoot` references it, so it is in every build.
* The lobby (Practice), the Lantern roll, the codex and story unlocks read only the registry. Nothing else lists trials.
* `BuildAll` also adds each registered trial's scene (or `<Scene>_Greybox`) to the build list and **keeps** scenes other
  owners added. It puts every prefab with a root `NetworkObject` under `Assets/HollowHours/Prefabs` into the network prefab
  list.
* A scene becomes networked through `NetBuilder.InjectSceneNet(scenePath, trialPrefab)` (SceneNet + DevAutoStart).
* Last Train's definition: `Data/Trials/thread_02_last_train.asset` (Thread, rank 2, 終電 / Last Train, StoryOrder 1, 1–6 players).

## 7. Trial variants (API)

```csharp
// in your TrialController subclass (runs before any scene loads)
[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
static void RegisterVariants() => TrialVariants.Register("iron_02_car_park",
    new TrialVariant("two_hunters", "狩人が二人", "Two hunters", "<JP rule text>", "<EN rule text>", minPlayers: 2),
    new TrialVariant("dark_floor", "消えた照明", "Lights out", "…", "…", group: "light"));
// anywhere in the trial, on every peer:
if (HasVariant("two_hunters")) { … }
```
* Keyed by the **definition id** (= Seal id). Up to 32 per trial, synced as a bit mask in `TrialController` (set by the server
  before `ServerBegin`).
* The server takes the mask from the chosen Lantern. `-hh-variants a,b` (or `all`) forces them in any run, including practice.
* The HUD lists active variants under the LCD panel (JP over EN). The Lantern card and the result card show them too.

**Last Train variants** (`LastTrainTrial`):
| id | 名前 / name | rule | fairness |
|---|---|---|---|
| `jammed_release` | 固着した解放ハンドル / Jammed release handles | The first pull jams the handle (klaxon + toast). A **second person** pulling within 6 s frees it. | **Alone** (no one else standing): pull again after 3 s. No softlock. Costs a solo player ~6 s in total. |
| `blackout` | 断続停電 / Rolling blackouts | Once the power is back, the interior lights fail for 7 s at the end of every 60 s (client-side, deterministic from the synced power-on time). | Lights only. The LCDs and the HUD still work. |
| `breaker_moved` | 別の配電盤 / The other breaker | Car 2's cabinet is a dead decoy (tapping it says so). The live breaker and its sparks sit in the same door-gap bay of **car 3 or 4** (server picks; synced at spawn), in a plain cabinet. The objective names both cars. | Same hold, same spark cycle and reach. Costs one extra car's walk (~5–8 s). |

## 8. Last Train tuning (M3)

Wave 1 was tuned for scripted bots: a real first solo attempt still had ~2.5 minutes to spare. The target is that a **solo
first attempt at a realistic pace** has **~0:45–1:30 spare**, and a slow but careful player still makes it.

Model (`tools/last_train_model.py`): the train runs at v(t) = min(125, 95 + ⌊t/interval⌋) km/h, the brake decelerates at 1.1 m/s² (must
match `TrainWorld.brakeDecel`), and "spare" = latest possible brake-engage time − the human's engage time. Human timelines
(seconds until the brake is engaged):
* **solo_real (140.5 s)**: orient and try the dead cab brake first (30), back to the breaker (13), one spark hit and getting up
  alone (13), retry hold (7), read the PA (3), find car 6's handle (23), countdown escape (9.5), car 5 (6.5 + 7.5 separation),
  PA (3), run to the cab (19), 6 s solo hold.
* **solo_slow (178.5 s)**: the same with more hesitation everywhere. **solo_clean (114.5 s)**: no spark hit. **expert (72.5 s)**: knows the trial.
* **team4 (109 s)**: first attempt with 4 players, including one revive detour and ~20 s of "who takes which brake".

| config | latest engage | solo_real | solo_slow | solo_clean | expert | team4 |
|---|---|---|---|---|---|---|
| wave 1: 9000 m, +1 km/h / 15 s | 4:55 | 2:34 | 1:56 | 3:00 | 3:42 | 3:06 |
| **M3: 7200 m, +1 km/h / 8 s** | **3:42** | **1:21** | **0:43** | **1:47** | 2:29 | 1:53 |

**Chosen: `startDistance` 7200 m, `runawayIntervalSeconds` 8 s** (start 95 km/h, max 125 km/h and brake unchanged). Brake
engagement at a realistic pace happens ~3.2 km out, inside the tunnel zone (4.5 → 1.6 km), so the yard/terminus
lights appear as you stop. **`sparkPeriod` 4 → 4.5 s**: with a 1 s burst and a 3 s hold, wave 1 left a 0 s safe window
(+0.3 s grace). Humans can't time that on a phone. 4.5 s gives 0.5 s of slack plus the 0.3 s grace and still punishes
holding through the warning. The **solo self-revive** (downed with no one standing → after 4 s hold "Get up on your own" for 3 s,
which uses your one revive) keeps a single spark hit from ending a solo run, which the model assumes. The variants eat into the spare:
jammed ≈ 10 s (≈ 300 m at speed), blackout ≈ 5–8 s. Replays stay fair because players already know the trial (expert pace).
NetBuilder re-applies these three numbers to `LastTrainConfig.asset`. LAST_TRAIN.md "Numbers" should be updated by the
lead (INBOX).

## 9. Robustness

* **Late join / reconnect**: all loop state is in NetworkVariables/Lists. A joiner in the hub sees the phase, Lanterns and votes,
  and is spawned by SceneNet. A joiner during a trial plays it. Their Grace and Seals arrive in the connection payload.
* **Disconnects**: a leaver's vote is dropped. "Everyone chose" is re-evaluated against the members still present. The host leaving ends the
  session for everyone (NGO host model), and their nights are settled as blameless (no death).
* **No softlocks**: the vote clock always ends the night. Red-light deaths are server-timed. The jammed handle has a solo path.
  Revive completion is also server-timed (R8). If everyone dies, the Lost phase gives the host one button back into the loop.
* **Host backgrounded** (R6): clients see "ホストの応答がない" with a countdown after 2 s of silence (heartbeat
  `NetSession.Beat`). On resume, every server-time deadline (bleed-outs, red light, revive holds, spark cycle, releases,
  trial clock, loop phases and vote clock) shifts by the pause length (`SessionService.HostResumed`). The host should keep the
  app in front: NGO drops clients after 30 s.
* **Save** (R4): `.tmp` → `File.Replace` (keeps `.bak`). Load tries the save, then `.tmp`, then `.bak`. An unreadable file is
  kept as `hollowhours_save.corrupt-<time>.json`. `version` + `Migrate`.

## 10. Dev / test switches

`-hh-loop` (campaign; `-hh-dest X` = practice of X), `-hh-prologue play|skip` (the opening; bots skip by default),
`-hh-skip-at <beat>` (bot host skips the opening there), `-hh-capture <dir>` (windowed: screenshots of key moments), `-hh-day <s>`, `-hh-vote first|dawn|<trialId>`, `-hh-nights <n>` (bots quit
after n nights), `-hh-grace <n>` (bots' fresh save), `-hh-keep-save`, `-hh-variants a,b|all`, `-hh-trial-scene greybox|<Scene>`.
`python -I tools/net_smoke.py loop|redlight|full|death|solo|opening|opening2|skip [--variants …] [--capture <dir>]` (see the script header). Log lines are tagged
`[HH][loop]`.

## 11. Tunables (`Data/Loop/LoopConfig.asset`)
dawnSeconds 7 · daySeconds 25 · duskSeconds 6 · chosenSeconds 4.5 · voteSeconds 60 · majoritySeconds 10 · lanternsMin 2 /
Max 4 · secondVariantChance 0.35 · redLightSeconds 9 · afterDeathSeconds 4.
