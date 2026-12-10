# Hollow Hours — code review (wave 2, owner: review)

Scope: runtime code under `Unity/Assets/HollowHours/Scripts/Runtime/` as of v0.1.0 (+ wave-2 edits present on 2026-12-09),
focusing on networking, PlayerVitals/revive/Shade, LastTrainTrial, SessionService, PlayerMotor/CameraRig/InputHub, the save
system and per-frame GC. Method: I read the code paths and traced a concrete failure scenario for each finding. I did not do a
Unity run; the review was static only. Smoke-test logs in `tmp/net/` were used as evidence where they apply.
Owners follow the Wave 2 table (`docs/ARCHITECTURE.md`): net areas → **loop**, frozen wave-1 player/visuals/train → **lead**.
Each real bug is also filed in `docs/coord/INBOX.md`. Performance is in `docs/PERF.md`.

Severity: **High** = breaks a main flow for normal players. **Medium** = a real bug that normal play will hit, or data loss.
**Low** = edge case, cheat-only, or cosmetic.

## Summary (ranked)
| # | Sev | Owner | Where | One line |
|---|---|---|---|---|
| R1 | **High** | loop | `Net/DevAutoStart.cs:16-31`, `Net/SceneNet.cs:30-40`, `Net/TitleScreen.cs:82-102` | The Title's additive alley backdrop runs `DevAutoStart` + `SceneNet.Start` before they are disabled → a hidden **solo host starts on the Title**, so Solo/Host/Join all fail |
| R2 | Medium | lead (player, frozen) | `Player/InputHub.cs:145,162-167,396,430` | After focus loss (notification shade, call screen) the joystick value and sprint stay latched → **the character keeps running on its own** |
| R3 | Medium | loop | `Trials/LastTrainTrial.cs:695-712` (+ `LastTrainConfig.crashFailDelay` 3 s) | Crash sets `AudioListener.volume = 0` and restores it after 4 s in a coroutine on the trial object. Retry, Lobby or Leave in that window destroys the object → **the game stays muted** |
| R4 | Medium | loop | `Game/SaveSystem.cs:41-64` | Save is delete-then-move, and a corrupt file is silently replaced with a fresh save → a crash or kill at the wrong moment **loses all progress** |
| R5 | Medium | loop (design) | `Trials/TrialController.cs:130-150`, `Game/SaveSystem.cs:120-140` | Permadeath is applied only by `ResultRpc` → leaving or killing the app before the result avoids survivor loss. Retry after a clear also **farms Grace** (+2 days each run) |
| R6 | Medium | loop | (missing) — `SessionService`, `PlayerVitals`, `LastTrainTrial` | No Android pause handling: a backgrounded **host** freezes everyone and drops them after 30 s; on resume server-time timers (bleed-out, sparks, uncouple) jump |
| R7 | Medium | lead | `Core/GameSettings.cs` | Saved master volume was never applied at launch (always 100 % until the slider moved). **Fixed by review** (see below) |
| R8 | Low | loop | `Game/PlayerVitals.cs:182-213`, `Game/ReviveInteractable.cs:45-67` | `CompleteReviveRpc` doesn't require the revive to be in progress, or the reviver to be near → a modified client can revive from anywhere. A rejected completion leaves the downed player "being revived" with bleed-out paused |
| R9 | Low | loop | `Net/PlayerNetSync.cs:151-152,173-174`, `Game/ShadeController.cs:312` | RPCs default to `InvokePermission = Everyone` in NGO 2.14: any client can call `TeleportRpc` on another player (sent to that player's owner) |
| R10 | Low | loop | `Trials/LastTrainTrial.cs:319-330,290-295` | "Left behind" and fall kills use the server's interpolated (~100-250 ms stale) view of owner-authoritative players → last-moment gap jumps can be judged dead |
| R11 | Low | loop | `Net/SessionService.cs:123-135` | Solo binds a random loopback port 47000-47999 with no retry → about 1 in 1000 starts fail with "Could not start a solo game" |
| R12 | Low | loop | `Net/SessionService.cs:78-83`, `Net/NetSession.cs:450,506` | `Sanitize` cuts at 16 UTF-16 units (can split surrogate pairs). 16 emoji = 64 UTF-8 bytes > FixedString64 (61) → throws in dev builds (`ServerAdd`/`SetNameRpc`) |
| R13 | Low | loop | `Trials/TrialController.cs:130-150` | A client that joins after the trial finished gets no result card and no buttons (the Retry/Lobby state isn't synced). Retry while a scene event is in progress is dropped silently (`SceneFlow.ServerLoad` only logs) |
| R14 | Low | lead (train, frozen) | `World/TrainAudio.cs:91-111` | `while` scheduler has no guard for `jointSpacing <= 0` (infinite loop); at low speed the 6-source ring re-schedules sources before their hits play (dropped clatter) |

Per-frame GC and CPU findings are listed separately (G1-G7, below). The ranked performance risks are in `docs/PERF.md`.

## Details

### R1 — High — Title backdrop starts a solo host (loop)
`TitleScreen.LoadBackdrop` (`Net/TitleScreen.cs:82-102`) loads `CityTest_Alley01` additively and then, after `op.isDone`,
disables `SceneNet` and `DevAutoStart` in it. NetBuilder injects both into the alley (`Editor/Net/NetBuilder.cs:463-469`;
the scene contains `systemsPrefab`). Unity calls **Awake/OnEnable at activation, and Start in the same frame before
`Update`**. The coroutine resumes only after `Update`, so the disable comes too late:
- `DevAutoStart.Awake` (`:16`): the network isn't listening and `SystemsRoot.Ensure` returns the existing root, so `_start = true`.
  `Start` (`:24-31`) → `SessionService.Instance.StartSolo()` → **a solo host is now running on the Title**.
- `SceneNet.Awake/Start` (`:30-40`): `SceneNet.Instance` = the backdrop's instance, `GameHUD.SetGameplayVisible(true)`,
  `RigLink.SetCameraEnabled(true)` (the rig camera renders on top of the title camera, so the GPU cost doubles), `RigLink.InputEnabled = true`.

Result: `StartSolo` / `StartHostLan` / `JoinLan` all return false (`IsActive`), so the Title buttons do nothing. Batch-mode
smoke tests never load the backdrop (`if (!Application.isBatchMode)`, `TitleScreen.cs:66`), so `net_smoke.py` cannot catch it.
**Verify first:** play `Title.unity` in the editor, or check logcat for `DevAutoStart: solo host in 'CityTest_Alley01'`.
**Fix:** in `DevAutoStart.Awake` and `SceneNet.Awake`, bail out when not in the active scene:
`if (gameObject.scene != SceneManager.GetActiveScene()) { enabled = false; return; }`. The additive backdrop is never the active
scene, and NGO `Single` loads make the gameplay scene active before Start. You can also set a static
`TitleScreen.LoadingBackdrop` flag before `LoadSceneAsync`.

### R2 — Medium — Joystick latched after focus loss (lead; player files frozen)
`InputHub.OnApplicationFocus(false)` → `ReleaseAllTouches()` (`:162-167`) clears `_moveFinger` but not `JoystickValue` or
`JoystickSprinting`. `ApplyTouchOutputs` (`:396,430`) computes `Move = Remap(JoystickValue)` whether or not a finger is down.
The OS later sends `Canceled` for the old touch id, but the id is no longer tracked, so nothing resets the value.
Scenario: the player pulls down the notification shade (or a call or battery dialog appears) while holding the stick. When
they come back, the survivor runs, or sprints, until the stick is touched again. In Last Train this can carry a player into
a detaching car.
**Fix:** in `ReleaseAllTouches` also set `JoystickValue = Vector2.zero; JoystickSprinting = false;`. Optionally, in
`ApplyTouchOutputs`, use `move = _moveFinger != NoFinger ? Remap(JoystickValue) : Vector2.zero`.

### R3 — Medium — Crash mute can become permanent (loop)
`OnPhaseShown(Crashed)` sets the static `AudioListener.volume = 0f` and starts `RestoreVolume(4f)` on the trial
NetworkObject. The fail result card appears after `crashFailDelay` = 3 s. If the host taps Retry or Back to lobby in the next
second, or any player leaves (pause menu → Leave), the scene unloads. The coroutine dies and volume stays 0 for the whole
session, on every client.
**Fix:** restore in `OnNetworkDespawn`/`OnDestroy` as well, or fade with `TrainAudio` (`_crashMute`) instead of the global
listener. Better still, use an AudioMixer snapshot (the audio owner now has a mixer).

### R4 — Medium — Save robustness (loop)
`Save()` writes `.tmp`, **deletes** the real file, then moves. If the process dies between the delete and the move, the next
`Load()` finds no file and starts fresh. The `.tmp` is never consulted. A truncated or corrupt JSON throws in `FromJson`, which
is caught → `new SaveData()`, and the next `Save()` overwrites the corrupt file. Grace, Seals and survivor stats are then gone.
`version` is written but never checked.
**Fix:** use `File.Replace(tmp, path, path + ".bak")` (atomic on the same volume), falling back to Move if no file exists. On
load, try `path`, then `.tmp`, then `.bak`. If parsing fails, copy the bad file to `hollowhours_save.corrupt-<time>.json`
before starting fresh. Add a `Migrate(int from)` step keyed on `version`.

### R5 — Medium — Permadeath escape and Grace farming (loop; design call)
`GameProgress.ApplyTrialResult` runs only inside `ResultRpc`. A downed or dying player who taps Leave, loses Wi-Fi or kills
the app never receives it, so their survivor is never lost. Separately, `RequestRetryRpc` only needs `Finished`: after a clear
the host can Retry, clear again, and get +2 Grace and another clear every time. These are design choices, but both undercut
"No quality drops / grown-up" stakes.
**Suggest:** record "in trial X since t" in the save at trial start and treat an unfinished trial on the next launch as a
death (or a fail). Apply Grace only for the first clear per run, or make Retry after Clear a no-reward replay.

### R6 — Medium — Android pause/background (loop)
There is no `OnApplicationPause` handling anywhere (`grep`). On Android the player loop stops when the app is backgrounded:
- **Host** (home button, incoming call): NGO stops ticking for everyone. Clients see a frozen world, and after
  `DisconnectTimeoutMS` = 30 s they are dropped to the Title. On resume, `ServerTime` has jumped: `PlayerVitals` bleed-outs
  (`_bleedEnd`) and the spark cycle are evaluated against the jumped time. `_distance` only advances by one clamped
  `deltaTime` (0.33 s), so the timers and the train run on different clocks.
- **Client**: its owner-authoritative transform freezes while the server keeps applying left-behind/fall rules. That is
  acceptable, but the player isn't told anything.

**Suggest:** host `OnApplicationPause(true)` → broadcast "host paused" (HUD banner). On resume, if paused for more than ~1 s,
shift server-time deadlines (`_bleedEnd`, `_sparkOrigin`, `_release*At`) by the pause length, or pause the trial. Document
"the host should keep the app in front".

### R7 — Medium — Saved volume ignored at launch (lead) — FIXED by review
`GameSettings.MasterVolume` applied `AudioListener.volume` only in its setter. Nothing read it at boot, so every launch played
at 100 %. **Fixed** in `Scripts/Runtime/Core/GameSettings.cs`: a `[RuntimeInitializeOnLoadMethod(BeforeSceneLoad)]` applies
the saved volume, and `Application.focusChanged` now calls `PlayerPrefs.Save()` when the app loses focus. Android can kill a
backgrounded app without `OnApplicationQuit`, and the Title's Vol ± buttons never called `Save()`.

### R8 — Low — Revive validation (loop)
`CompleteReviveRpc` (`PlayerVitals.cs:204-213`) checks only `_lastReviver == sender` and `now - _lastReviveStart >= 3.5`.
It does not check that the revive is still in progress (`_reviver == sender`), and it has no distance check. A modified client
can send Begin → Cancel → (3.5 s later, from anywhere) Complete. In the legitimate path, if the server rejects a completion
(lag spike: the Begin RPC arrives more than 0.5 s later than Complete's spacing implies, or `reviveHoldSeconds` differs from
the client's prefab value), the client has already ended its hold without sending Cancel (`ReviveInteractable.cs:57-58`).
The downed player stays "being revived" with bleed-out paused until the reviver walks more than 3.2 m away.
**Fix:** require `_reviver.Value == who` and distance in Complete. On rejection, call `ServerCancelRevive()`.
Alternatively, make completion server-driven: finish when `now - _reviveStart >= reviveHoldSeconds` while `_reviver` is
still valid.

### R9 — Low — RPC invoke permissions (loop)
NGO 2.14 `RpcAttribute.InvokePermission` defaults to `Everyone` (`RpcAttributes.cs:91-93`). `PlayerNetSync.TeleportRpc`
(`[Rpc(SendTo.Owner)]`) can be invoked by any client and teleports another player. `InteractAnimRpc` (SendTo.NotMe) lets
any client trigger animations on other players' avatars.
**Fix:** `[Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]` for TeleportRpc, and
`InvokePermission = RpcInvokePermission.Owner` for InteractAnimRpc and `ShadeController.PingRpc`. Do the same review for
every new wave-2 trial RPC.

### R10 — Low — Stale positions in server kill checks (loop)
`ServerCarLogic` kills anyone whose `TrainZ < CarRear(car-1) - 0.25` once separation exceeds 3.5 m. Fall checks use
`transform.position.y`. For a remote client, the server's transform lags by RTT/2 plus about 3 ticks of interpolation
(~150-250 ms). A player who jumps the gap in the last ~0.2 s sees themselves safe but dies.
**Suggest:** add a 0.3-0.5 s grace after the threshold, or have the owner report its car index (validated loosely).

### R11-R14 — Low
- **R11** `StartSolo`: retry 3 random ports on failure. Solo doesn't need a socket at all; consider a loopback-only fixed port
  with a fallback.
- **R12** `Sanitize`: trim by `StringInfo` text elements, then clamp to 61 UTF-8 bytes, as `PlayerVitals.Trunc` partly does.
  Also clamp `SetSurvivorRpc` to `[0, Count)` (the catalog wraps, so this is cosmetic).
- **R13** Sync a `ResultShown` NetworkVariable so a late joiner after the finish gets the card. Give the host visible
  feedback when `ServerLoad` returns anything other than `Started`, and retry next frame.
- **R14** `TrainAudio.ScheduleJoints`: `if (jointSpacing <= 0.1f) return;` and a loop cap of about 8 iterations. Use a
  larger ring (12 sources), or skip bogie hits scheduled more than 0.5 s ahead. This was *not* the cause of the solo smoke
  hang reported by net: the greybox has no TrainAudio. That hang is still unexplained (see "Could not verify").

## Per-frame GC / CPU (code-level; costs and ranking in PERF.md)
| # | Owner | Where | Allocation / cost per frame | Fix |
|---|---|---|---|---|
| G1 | loop | `Net/PlayerLink.cs:34,80-94,188-202`, `Net/PlayerNetSync.cs:126,138-139` | Every `Refl.Call` allocates a `params object[]`, boxes args, builds `name + "/" + argc` (string) and calls `GetParameters()` (array copy) before `MethodInfo.Invoke`. `Refl.Get` boxes bools. Per frame: 2 Gets (owner) + 2 Calls × 5 remotes ≈ 50 allocations, ~1.5-2 KB, plus ~10 IL2CPP reflective invokes | There are no asmdefs, so net and player share Assembly-CSharp. Replace `PlayerLink` reflection with direct typed calls (keep the dev fallback behind `if (_motor == null)`) |
| G2 | lead (player) | `Player/Interactor.cs:185-191` | `FindObjectsByType<MonoBehaviour>` once a second walks every behaviour (~600 in LastTrain incl. TouchHUD 137, scene 243, pooled chunks, players) and allocates the array: a 1 Hz CPU spike (~0.5-1 ms on mobile) plus GC | Static registry in Core (`IInteractable` implementers register in OnEnable). Or scan only `FindObjectsByType<TrainControl/ReviveInteractable/…>`, or scan on scene load plus when a trial spawns |
| G3 | loop | `Game/GameHUD.cs:411-448` (+ `LastTrainTrial.GetReadouts/GetProgress`) | `ObjectiveJP/EN` (`FixedString512.ToString()` ×2), 3 readout values, 3 label concatenations, 1-2 progress strings ≈ 9-10 strings/frame (~1 KB) | Cache by value: compare `FixedString` before `ToString()`. Format readouts only when the shown integer changes (distance in 10 m steps, speed in km/h, clock in seconds) |
| G4 | loop | `Net/NetSession.cs:76-84` | Host: `Address.Value.ToString()` every frame | Compare once on `SessionService.Changed` instead of polling |
| G5 | lead (visuals) | `PerfHUD.cs` | IMGUI `OnGUI` (Layout + Repaint passes) + an interpolated string every call, in the **release** APK | Build the string every 0.5 s. Use a TMP/uGUI text, or `#if DEVELOPMENT_BUILD` |
| G6 | lead (train) | `World/PassingLights.cs:51` (`scroller.Live` is `IEnumerable<WorldChunk>`) | Boxed enumerator every frame (small) | Expose a `List<WorldChunk>` or iterate the dictionary directly |
| G7 | lead (train) | `World/TrainAudio.cs:141-151`, `World/WorldScroller.cs:177-191` | `new GameObject` + `AddComponent<AudioSource>` per spatial one-shot. Chunk `Instantiate` after the 3-per-kind prewarm (viaduct variants can need 4-5 live) | Pool sfx sources. Prewarm per kind by max live count (e.g. `ceil((ahead+behind)/50)` for viaduct kinds) |

Checked and fine: `HText.text` de-duplicates TMP updates. `PlayerMotor`/`CameraRig` allocate nothing per frame (the arrays
in `SnapAll/OnTeleported` are rare). `WorldScroller.Sync` uses struct enumerators. `PlayerVitals` timers use `ServerTime` on
all peers. Detach separation is a pure function of synced `_release*At` + ServerTime (deterministic on every client).
NetworkVariable write permissions are server-only except `_flags` (owner-written cosmetic bits). Server RPCs validate the
sender (lobby, retry, lobby return, brake, breaker, release). Connection approval caps 6 players and rejects in Solo.
`SceneNet` spawns only after LoadComplete/SynchronizeComplete. `link.xml` preserves the reflected player API under IL2CPP.

## Could not verify (needs a run)
- R1 depends on Unity's Start-before-coroutine ordering for additively loaded scenes. I'm confident, but one editor Play of
  `Title.unity` will confirm it.
- Online (Relay/Lobby) failure paths: the cloud project isn't linked, so `HostOnline`/`JoinOnline` were read, not run. Two
  open questions: whether a `CreateSessionAsync` failure after the transport started leaves NGO listening, and whether
  fire-and-forget `DeleteAsync()` exceptions are unobserved.
- `EnableTimeResync = 0`: client `ServerTime` is not re-synced after connect. This is fine for a ~5-10 min trial. Measure the
  drift on long sessions (all trial timing uses it).
- The solo smoke freeze at t=81.8 during Braking (`tmp/net/smoke_solo_hang1.log`) is unexplained. TrainAudio isn't in the
  greybox, so it isn't the joint loop.
- Moving-platform behaviour of remote players: NetworkTransform is world-space, so remote players on a detaching car are
  drawn ~RTT behind the car floor. This is cosmetic.

## Fixed by review (lead-owned files)
- `Scripts/Runtime/Core/GameSettings.cs`: apply the saved volume at boot; save PlayerPrefs on focus loss (R7).
- `Scripts/Editor/BuildAll.cs`: new `BuildAll.AndroidProfile()` (menu "Build Android APK (profiling, development)").
  It builds `Builds/HollowHours_v<ver>_profile.apk` with `Development | ConnectWithProfiler` and FrameTimingManager stats
  for the PERF.md checklist. `Android()` behaves as before.
