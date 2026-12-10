# Hollow Hours — Net, game layer & Last Train (loop owner since M3; was net)

The session loop (hub → Lanterns → trial → dawn, Grace, red light, Seals codex, variants, Last Train tuning) is documented in **docs/LOOP.md**.

## What is where
| Area | Files |
|---|---|
| Sessions (solo / LAN IP / online code) | `Scripts/Runtime/Net/SessionService.cs`, `NetSession.cs` (lobby list, ready, mode: campaign / practice / free roam, mirrored Grace + Seals, host heartbeat), `SceneFlow.cs` |
| Systems / boot | `Net/SystemsRoot.cs`, `Prefabs/Systems/Systems.prefab` (NetworkManager + UnityTransport + SessionService on the **root** — NGO forbids a nested NetworkManager; children: player owner's CameraRig (+InputHub), TouchHUD, net's GameHUD) |
| Title + lobby | `Net/TitleScreen.cs`, `Scenes/Title.unity` (alley loaded additively behind it, slow camera drift) |
| Gameplay scenes | `Net/SceneNet.cs` (spawns players at `PlayerSpawns/SP_n`, spawns the trial, late join), `Net/DevAutoStart.cs` (play any gameplay scene directly → solo host) |
| Player network | `Prefabs/Net/PlayerNet.prefab` = variant of `Prefabs/Player/PlayerRoot.prefab` + NetworkObject, NetworkTransform (owner authority, interpolated, yaw only), `PlayerNetSync`, `PlayerVitals`, `ReviveInteractable`, `ShadeController`. `Net/PlayerLink.cs` is the only place that touches the player owner's API |
| Game layer | `Game/PlayerVitals.cs`, `ShadeController.cs`, `ReviveInteractable.cs`, `SaveSystem.cs` (Grace, Seals, JSON save), `GameHUD.cs`, `HudKit.cs` |
| Trials | `Trials/TrialController.cs` (base), `LastTrainTrial.cs`, `LastTrainConfig.cs` (`Data/Trials/LastTrainConfig.asset`), `TrainControl.cs` |
| Placeholders (only used if the player prefabs are missing) | `Net/DevMotor.cs`, `DevCameraRig.cs`, `DevInteractor.cs`, `Prefabs/Net/DevPlayerRoot.prefab` |
| Loop (M3) | `Scripts/Runtime/Loop/`: `Campaign` (on the NetSession prefab), `TrialRegistry`, `Progression`, `TrialVariants`, `LoopConfig`, `LoopHUD`, `HubLanterns`, `RedLight`, `SealsCodex`, `LoopAudio`, `LoopArt`; assets in `Data/Loop/` |
| Test driver | `Net/NetBot.cs`, `Net/NetLaunchArgs.cs`, `tools/net_smoke.py` |
| Builder | `Scripts/Editor/Net/NetBuilder.cs` → `BuildAll()`, `BuildWindowsSmoke()`, `Screenshots()` |

Rebuild: `HH_WHO=loop python -I tools/with_lock.py unity -- "<Unity.exe>" -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.NetBuilder.BuildAll -logFile logs/net_build.log`

## How to play / test
- **Solo:** Title → Play Solo → *Begin the night* (campaign), *Practice* (any opened trial, nothing at stake) or *Shibuya alley* (free roam). Or open `LastTrain_Greybox` / `LastTrain` / `CityTest_Alley01` in the editor and press Play (DevAutoStart).
- **Two phones on the same Wi-Fi:** phone A: Host → Local network (IP). The lobby shows `IP 192.168.x.y:7777`. Phone B: Join → type that IP → Join by IP. B taps Ready, A picks the mode (Begin the night / Practice / free roam) and taps Start. (Some routers isolate Wi-Fi clients; a phone hotspot always works: the phone that shares the hotspot hosts.)
- **PC:** run two Windows builds (or Multiplayer Play Mode virtual players): host one, join the other with `127.0.0.1`.
- **Automated:** `python -I tools/net_smoke.py` (needs the Windows smoke build: `-executeMethod HollowHours.EditorTools.NetBuilder.BuildWindowsSmoke`). Scenarios `full|death|solo` (practice runs of Last Train) and `loop|redlight` (campaign: hub → vote → trial → dawn; Grace 0 → red light → lost → begin again). Starts headless instances with `-hh-bot` and checks the logs for the expected lines. Command-line switches: see `NetLaunchArgs.cs`.

## Online room codes (Unity Gaming Services — free tier)
The build works without this (Solo + LAN/IP). Online codes show *"Online room codes are not set up for this build yet"* until:
1. Open the project once in the Unity Editor (GUI) → **Edit ▸ Project Settings ▸ Services**. Sign in with your Unity ID, choose your organisation, **Create** (or link) a Unity Cloud project. This writes `cloudProjectId` into `ProjectSettings/ProjectSettings.asset` (commit it).
2. In the Unity Cloud dashboard (https://cloud.unity.com) → your project → **Products**: enable **Relay** and **Lobby** (both have a free tier; no card is needed for the free allowance). Multiplayer Sessions uses both.
3. Use the **production** environment (default). Nothing else to configure — players sign in anonymously (`AuthenticationService.SignInAnonymouslyAsync`), the host gets a 6-character code (`Host ▸ Online — room code`), friends type it in `Join ▸ Join with code`.
4. Rebuild the APK. If joining fails, the Title status line shows the service error.

## Rules implemented (server-authoritative)
- Down → bleed-out 30 s (paused while being revived) → revive = teammate holds 4 s on the downed player; **one revive per player per trial**; downed again = Dead. Dead → Shade after 3.5 s: spectate living teammates (tap / Next), one ping per trial (shown to everyone).
- Grace starts at 3 days, shown as 「残り 3日」 / "3 days left"; clearing a trial alive adds its rank (+2 for Last Train) and its Seal; dying in a trial loses that survivor (next one starts at 3 days). Saved in `persistentDataPath/hollowhours_save.json`. Grace does not tick down yet (day/night is M3).
- Last Train follows `docs/trials/LAST_TRAIN.md`. Decisions: breaker sparks use the client's synced clock for the hold start and a 0.3 s grace (`sparkGrace`) — the spec's safe window (3 s) equals the hold (3 s), so without tolerance a perfect hold is impossible with any latency. Two-handed brake: each brake ring runs 8 s (`brakeHoldWindow`); the brake engages once both ends have been held **together** for 4 s (HUD bar "Both brakes n/2"). If one ring runs out while the partner is holding the other brake, that lever stays latched for up to 4 s more, so slightly out-of-step players still finish. The smoke test found that two 8 s rings offset by 4.1 s never overlapped for 4 s. Solo rule (one player alive or downed): cab brake 6 s. Retry reloads the scene for everyone; "Back to lobby" returns to the Title lobby.
- Late joiners spawn at their slot; after uncoupling has begun they spawn in cars 1–3.
- **Train space (robust to art scenes):** at spawn `LastTrainTrial` measures the train from the scene. The forward axis runs from `Car_2` to `Car_1`, and each car's front is read from its `Car_n` pivot. Left-behind, carry, late-join spawns and the bot all work in that space, so a train that faces -z, is rotated or is re-spaced still plays (the log line `[HH][trial] train space: ...` shows the result). `NetBuilder.ValidateTrainScene` injects `LastTrain.unity` only when it has `Train/Car_1..6` (or `TrainWorld.GetCar`) and `PlayerSpawns/SP_0..1`. Otherwise the build falls back to `LastTrain_Greybox`. It warns, but still injects, when controls are missing, the car spacing isn't ~20.5 m, or spawns are outside the train.
- **Bot movement:** with the player owner's API present, `NetBot` drives the real input path (`InputHub.Simulation`: Move/Sprint relative to `PlayerMotor.ViewYaw`), so PlayerMotor, platform carry and NetworkTransform are exercised just as with a thumbstick.
