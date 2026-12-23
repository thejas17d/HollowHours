# Hollow Hours — Architecture & team contracts (Milestone M1+M2)

This file is the contract between the people (agents) building the game in parallel.
**If you need something that another owner's area provides, use exactly the names below.**
If a contract here is wrong or missing something, write the request in `docs/coord/INBOX.md`
(`TO: <owner> FROM: <you> — what/why`) and mention it in your final report. Do not silently edit another owner's files.

## Goal of this milestone
A phone build where 1–6 players host/join a room, pick a realistic survivor, walk the rainy alley in
**third person (TPP) or first person (FPP)** with phone controls, and play the first trial **Last Train**
(`docs/trials/LAST_TRAIN.md`) with Grace, down / revive once / death / Shade spectating.
Quality bar: the best we can reach on a Pixel 10a at a locked 30 fps. No quality drops.

## Engine facts
- Unity **6000.6.12f1**, URP 17.6, Input System only (`activeInputHandler: 1`, never use `UnityEngine.Input`).
- Packages: Netcode for GameObjects 2.14.0, Transport 2.7.5, Multiplayer Services 2.5.1 (Sessions = Lobby+Relay),
  Cinemachine 3.1.8 (namespace `Unity.Cinemachine`), AI Navigation 2.0.17, Multiplayer Play Mode 2.0.2, uGUI 2.6 (includes TextMeshPro).
- Target: Android ARM64, IL2CPP, Vulkan, landscape, 30 fps (`Application.targetFrameRate = 30`), 1080×2424 screen, URP renderScale 0.8.
- No `.asmdef` files: runtime code compiles into Assembly-CSharp, `Editor/` folders into Assembly-CSharp-Editor.
- Namespaces: `HollowHours.<Area>` for runtime (`HollowHours.Core`, `.Player`, `.Character`, `.Net`, `.Game`, `.Trials`, `.World`, `.UI`), `HollowHours.EditorTools` for editor code.

## Shared machine rules (16 GB laptop — these are hard rules)
1. **Compile check before any Unity run:** `python -I tools/cs_check.py` (≈10 s, no Unity needed). Keep your files compiling at all times — a broken file breaks everyone's Unity runs. Write whole files, not half-finished ones.
2. **Unity and Blender only through the lock:**
   `HH_WHO=<your-agent-name> python -I tools/with_lock.py unity -- "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Unity.exe" -batchmode -quit -projectPath Unity -executeMethod <Class.Method> -logFile logs/<name>.log`
   `HH_WHO=<name> python -I tools/with_lock.py blender -- "C:/Program Files/Blender Foundation/Blender 4.5/blender.exe" -b ...`
   Never run Unity or Blender outside the lock, never open the Unity GUI, never run two at once yourself. Keep each Unity run short (open → do the job → quit).
   For Android builds add `-buildTarget Android`. Only the lead makes APKs and **full lightmap bakes** (agents: draft bakes only, `HH_BAKE_QUALITY=draft`).
3. Temporary files go in your own folder under `C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/<your-agent-name>/`.
4. **No git commits/pushes** — the lead commits. Do not delete or rewrite files you don't own.
5. Downloads: free sources only, licence must allow use in a game that may later be published (CC0, CC-BY with credit, OFL, MIT/Apache, Unity Companion). **No NC (non-commercial) or ND licences, no ripped game assets, nothing that needs a login.** Record every third-party asset in `docs/CREDITS.md` (source URL, author, licence).
6. Big binary art stays out of git: put downloaded/generated art in `art/` (git-ignored) and copy it into `Unity/Assets/HollowHours/Art/` (git-ignored) with a script in `tools/`, so it can be regenerated from a clean clone. Unity assets your editor scripts *generate* (materials, prefabs, controllers, scenes, ScriptableObjects) live in tracked folders.
7. Fictional brands only (shops, train line, ads). Nothing from *Alice in Borderland* (names, card suits, "visa", "Beach", its specific games). Japanese text must be natural Japanese.

## Ownership
| Owner (agent) | Owns |
|---|---|
| **character** | `tools/character/`, `tools/blender/character/`, `Unity/Assets/HollowHours/Scripts/Runtime/Character/`, `.../Scripts/Editor/Character/`, `.../Animation/`, `.../Prefabs/Characters/`, `.../Data/SurvivorCatalog.asset`, `Art/Characters/`, `Art/Animations/` |
| **player** | `.../Scripts/Runtime/Player/`, `.../Scripts/Runtime/UI/` (theme, fonts, touch HUD, settings menu), `.../Scripts/Editor/Player/`, `.../Prefabs/Player/`, `.../Prefabs/Systems/CameraRig.prefab`, `.../Prefabs/UI/TouchHUD.prefab`, `.../UI/` (fonts, sprites) |
| **net** | `.../Scripts/Runtime/Net/`, `.../Scripts/Runtime/Game/`, `.../Scripts/Runtime/Trials/`, `.../Scripts/Editor/Net/`, `.../Prefabs/Net/`, `.../Prefabs/Systems/Systems.prefab`, `.../Prefabs/Trials/`, `.../Scenes/Title.unity`, `.../Scenes/LastTrain_Greybox.unity`, build-settings scene list, `.../Data/Trials/` |
| **visuals** | `tools/blender/build_alley.py`, `tools/gen_signs.py`, `tools/materials.json`, `tools/pack_unity_textures.py`, `tools/fetch_assets.py`, `.../Scripts/Editor/CityTestBuilder.cs`, `.../Shaders/`, `.../Materials/`, `.../Scenes/CityTest_Alley01*`, URP asset + quality settings (`Assets/Settings/`), `.../Scripts/Runtime/FollowXZ.cs`, `.../Scripts/Runtime/PerfHUD.cs` |
| **train** | `tools/blender/build_train.py` (+ any `tools/blender/train_*.py`), `.../Scripts/Editor/LastTrainBuilder.cs`, `.../Scripts/Runtime/World/` (keep the `TrainWorld` public API), `.../Shaders/Train/`, `.../Materials/Train/`, `.../Scenes/LastTrain*` (except `LastTrain_Greybox.unity`), `Art/Train/` |
| **lead** | `docs/ARCHITECTURE.md`, `.../Scripts/Runtime/Core/`, `.../Scripts/Editor/BuildAll.cs`, `tools/cs_check.py`, `tools/with_lock.py`, README, git, APK builds, full bakes |

(`...` = `Unity/Assets/HollowHours`.) `Scripts/Runtime/MobileFirstPersonController.cs` is the old City Test controller: **player** replaces it and deletes it once nothing uses it (tell visuals; CityTestBuilder currently spawns it).

## Build pipeline (editor entry points — exact names)
The lead's `BuildAll` calls these in order, so each must work in batchmode, be idempotent (re-runnable), and save assets:
1. visuals: `HollowHours.EditorTools.CityTestBuilder.BuildAll()` (materials + alley scene; draft or full bake per env `HH_BAKE_QUALITY`).
2. train: `HollowHours.EditorTools.LastTrainBuilder.BuildAll()` (train materials, prefabs, `LastTrain.unity`, bake).
3. character: `HollowHours.EditorTools.CharacterBuilder.BuildAll()` (import, avatars, AnimatorController, survivor prefabs, catalog).
4. player: `HollowHours.EditorTools.PlayerBuilder.BuildAll()` (fonts/theme, PlayerRoot prefab, CameraRig, TouchHUD).
5. net: `HollowHours.EditorTools.NetBuilder.BuildAll()` (net prefabs, Systems prefab, Title scene, injects net setup into gameplay scenes, build settings).
Each owner also keeps a `Screenshots()`-style method if useful for checking their work (render into `art/renders/<owner>/`).

## Scenes and markers
- Build order: `Title`, `CityTest_Alley01`, `LastTrain`. (`LastTrain_Greybox` is dev-only, also in build settings until the art scene exists.)
- **Environment scenes contain no player and no main camera at runtime.** They contain: lighting, post `Volume`, rain/FX, colliders, and markers:
  - `PlayerSpawns/SP_0 … SP_5` (empty Transforms, +Z forward = facing direction).
  - Trial-specific markers (Last Train: see its spec).
  - Builders may create temporary cameras for screenshots but must not leave an enabled `MainCamera` in the saved scene (or leave one tagged `EditorOnly`).
- net injects a `SceneNet` object into gameplay scenes (spawn logic, trial controller, `DevAutoStart`).
- `DevAutoStart`: when a gameplay scene is played without the Title flow (editor or a dev build), it creates `Systems` and starts a solo host so any scene is testable on its own.

## Runtime structure
```
Systems (DontDestroyOnLoad, created once, net owns the prefab)
 ├─ NetworkManager (+ UnityTransport)          net
 ├─ SessionService (Relay/Lobby or direct IP)  net
 ├─ CameraRig (prefab)                         player   main Camera + CinemachineBrain + TPP/FPP/Spectate cameras
 ├─ InputHub                                   player   single source of input for the local player
 ├─ TouchHUD (prefab, Canvas)                  player   joystick, look pad, buttons, prompt, hold ring
 └─ GameHUD (Canvas)                           net      Grace, timer, objective, subtitles, down/revive, results, pause
PlayerNet.prefab (NetworkObject, one per client)          net = PlayerRoot.prefab (player) + network components
 ├─ CharacterController, PlayerMotor, PlayerAnimatorDriver, Interactor, PlayerAvatar   player
 ├─ NetworkObject, NetworkTransform(owner auth), PlayerNetSync, PlayerVitals, ShadeController   net
 └─ Visual (child, instantiated from SurvivorCatalog by PlayerAvatar)   character prefab
```

### player API (net and others call these)
```csharp
namespace HollowHours.Player {
  class InputHub : MonoBehaviour {            // Systems singleton
    static InputHub Instance;
    Vector2 Move; Vector2 LookDelta;          // look in degrees this frame (sensitivity applied)
    bool Sprint, Crouch;                       // held/toggled state
    bool JumpPressed; bool ActionHeld; bool ActionPressed; // per-frame edges
    bool Enabled { get; set; }                 // false while menus are open
  }
  class PlayerMotor : MonoBehaviour {          // on PlayerRoot
    bool IsLocallyControlled { get; set; }     // net sets: true only for the owner. false = no input, no CharacterController moves (transform is driven by network)
    MoveMode Mode { get; set; }                // enum MoveMode { Normal, Downed /*crawl 0.6 m/s, no sprint/jump*/, Busy /*interacting: no move*/, Disabled }
    Vector3 Velocity { get; }                  // world m/s (for animation sync)
    bool Grounded { get; } bool Crouching { get; }
    void Teleport(Vector3 pos, Quaternion rot);
    event System.Action Jumped;
  }
  class PlayerAnimatorDriver : MonoBehaviour { // on PlayerRoot; finds Animator under Visual
    // owner: computed from PlayerMotor. remote: net calls ApplyRemote(...) every frame with synced values
    void ApplyRemote(Vector3 localVelocity, bool grounded, bool crouch);
    void SetVitals(bool downed, bool dead);
    void PlayInteract(InteractAnim anim);      // sets InteractType + trigger Interact
    void SetReviving(bool on);
    void Rebind();                             // call after the Visual child changes
  }
  class PlayerAvatar : MonoBehaviour {         // on PlayerRoot
    void SetSurvivor(int index);               // instantiates SurvivorCatalog prefab as child "Visual", calls Rebind
    CharacterVisuals Visuals { get; }
  }
  class Interactor : MonoBehaviour { IInteractable Current { get; } } // local player only
  static class PauseMenuEvents { static event System.Action LeaveRequested; } // HollowHours.UI: player's pause menu raises it, net leaves the session
  class CameraRig : MonoBehaviour {            // Systems singleton
    static CameraRig Instance;
    Camera MainCamera { get; }
    void AttachLocalPlayer(Transform playerRoot);  // follow + FPP eye anchor from PlayerAvatar.Visuals.EyeAnchor
    void Detach();
    void Spectate(Transform target);           // Shade / dead: orbit-follow another player (TPP style, no input to their character)
    void SetMode(CameraMode mode);             // also reads GameSettings.Camera; TPP<->FPP blend
    void Shake(float amplitude, float seconds);
    Vector3 AimForward { get; }                // where the camera looks (for Interactor)
  }
}
```

### character API
```csharp
namespace HollowHours.Character {
  class CharacterVisuals : MonoBehaviour {     // on each survivor prefab root
    Animator Animator { get; }                 // Humanoid avatar, applyRootMotion = false, controller = HH_Survivor
    Transform EyeAnchor { get; }               // between the eyes, child of the head bone, +Z = face forward
    Transform HeadBone { get; }
    void SetFirstPerson(bool fpp);             // fpp: head/hair/eyes/eyebrows/eyelashes renderers -> ShadowsOnly (body stays visible: you see your arms/legs)
    void SetVisible(bool visible);             // Shade: hide whole body
  }
  class SurvivorCatalog : ScriptableObject {   // Assets/HollowHours/Data/SurvivorCatalog.asset
    SurvivorEntry[] Survivors;                 // [Serializable] class SurvivorEntry { string Id; string NameJP; string NameEN; GameObject Prefab; Texture2D Portrait; }
    static SurvivorCatalog Load();             // Resources-free: the asset is referenced by the Systems prefab; Load() may use a static Instance set on enable
  }
}
```
Survivor prefabs: root at the feet, facing +Z, metres, height 1.55–1.85 m. No colliders, no rigidbodies on the visual.

### Animator contract (character builds `Assets/HollowHours/Animation/HH_Survivor.controller`)
| Parameter | Type | Meaning |
|---|---|---|
| `Speed` | float | planar speed m/s (0 idle, ~1.4 walk, ~3.2 run, ~5.2 sprint; crouch walk ~1.2) |
| `MoveX`, `MoveZ` | float | local-space velocity m/s (strafe/back-pedal, used for 2D blend) |
| `Grounded` | bool | |
| `VerticalSpeed` | float | m/s, for jump/fall |
| `Crouch` | bool | |
| `Jump` | trigger | |
| `Downed` | bool | crawl/down pose; movement while downed = crawl |
| `Dead` | bool | death pose, stays |
| `Reviving` | bool | kneeling, helping a downed player |
| `Interact` | trigger + `InteractType` int | see `HollowHours.Core.InteractAnim` |
| `TurnSpeed` | float | deg/s yaw while standing (turn-in-place if clips exist) |
States must blend smoothly (no foot sliding at the tuned speeds, no popping). Interact plays on an upper-body/additive layer where possible.

### net API
```csharp
namespace HollowHours.Game {
  enum VitalState { Alive, Downed, Dead, Shade }
  class PlayerVitals : NetworkBehaviour {      // server-authoritative
    VitalState State { get; } bool ReviveUsed { get; }
    void ServerDown(string cause);             // trial hazards call this on the server
    void ServerKill(string cause);
  }
  static class Grace { int Days; }             // shown on HUD
}
namespace HollowHours.Trials {
  abstract class TrialController : NetworkBehaviour { /* phases, timer, objective text, Clear()/Fail() */ }
}
```

## Look & UI style
Quiet, grown-up, cinematic. Off-white text (#E8E6E1) on transparent black, thin rules, one accent red (#C8283A) for danger/Grace, Noto Sans JP for UI,
Noto Serif JP for titles/subtitle speaker names. Japanese line above, English subtitle below. Touch controls are subtle (20–35 % opacity) and get brighter when touched.

## Definition of done for every owner
- `python -I tools/cs_check.py` passes; your `BuildAll()` runs in batchmode without errors or new warnings you could fix.
- You looked at the result (renders/screenshots) and judged it against the quality bar honestly.
- Final report lists: files created/changed, how to rebuild, third-party assets + licences (also in `docs/CREDITS.md`), known issues, requests for other owners.

---
## Wave 2 (M3) — ownership and rules (supersedes the wave-1 owner names where they overlap)
Wave-1 owners are finished; their areas pass to these owners. Same machine rules as above, plus:
- **Unity runs:** wait until `.locks/unity.lock` is free *before* starting a foreground run (the tool call times out at 10 min, lock wait included). Prefer runs < 8 min. Only the lead does full bakes and APKs. Draft bakes only.
- **Memory:** background jobs are killed by the harness under memory pressure. If one of yours is killed, you may retry once if ≥ 4 GB is free; otherwise report it.
- **Trials register themselves:** create `Assets/HollowHours/Data/Trials/<Id>.asset` (`HollowHours.Core.TrialDefinition`) from your builder and add your scene to the build settings scene list (append; never remove others). Do not edit the lobby/destination code — the loop owner discovers every TrialDefinition.
- Each trial's gameplay logic subclasses `HollowHours.Trials.TrialController` (read `Scripts/Runtime/Trials/TrialController.cs`, `LastTrainTrial.cs`, `docs/NET.md` first) and uses `PlayerVitals`, `Subtitles`, `GameHUD` APIs like Last Train does. Server-authoritative.

| Owner | Owns |
|---|---|
| **loop** | everything net owned (`Scripts/Runtime/Net/`, `Game/`, `Trials/` *base + LastTrain*, `Editor/Net/`, `Prefabs/Net/`, `Prefabs/Systems/`, `Scenes/Title.unity`, `LastTrain_Greybox.unity`, `Data/Trials/LastTrainConfig`), plus new `Scripts/Runtime/Loop/`, `Data/Loop/` |
| **carpark-logic** | `Scripts/Runtime/Trials/CarPark/`, `Scripts/Runtime/AI/`, `Scripts/Editor/CarPark/CarParkLogicBuilder.cs`, `Scenes/CarPark_Greybox.unity`, `Data/Trials/iron_02_car_park.asset`, `Data/Trials/CarParkConfig.asset` |
| **carpark-art** | `tools/blender/build_carpark.py` (+ `carpark_*.py`), `Scripts/Editor/CarPark/CarParkBuilder.cs`, `Scenes/CarPark.unity` (+ its lighting assets), `Art/CarPark/`, `Materials/CarPark/`, `Shaders/CarPark/` |
| **character** | as wave 1, plus `Prefabs/Characters/Hunter.prefab`, `Animation/HH_Hunter.controller` |
| **vending** | the Glass II trial end to end: `docs/trials/VENDING.md`, `tools/blender/build_vending*.py`, `Scripts/Runtime/Trials/Vending/`, `Scripts/Editor/Vending/`, `Scenes/Vending*.unity`, `Art/Vending/`, `Materials/Vending/`, `Data/Trials/glass_02_vending*` |
| **ledger** | the Masks III trial end to end: `docs/trials/LEDGER.md`, `tools/blender/build_ledger*.py`, `Scripts/Runtime/Trials/Ledger/`, `Scripts/Editor/Ledger/`, `Scenes/Ledger*.unity`, `Art/Ledger/`, `Materials/Ledger/`, `Data/Trials/masks_03_ledger*` |
| **audio** | `tools/audio/`, `Scripts/Runtime/Audio/`, `Scripts/Editor/Audio/`, `Art/Audio/` (generated, git-ignored) + `Audio/` (tracked small assets, mixer), `Data/Audio/`, `docs/AUDIO.md` |
| **review** | `docs/REVIEW.md`, `docs/PERF.md`; read-only elsewhere — files findings into `docs/coord/INBOX.md` addressed to the owner; may fix only lead-owned files |
| **visuals, train, player** | (wave-1 owners, idle) — their files are frozen unless the lead reassigns; send requests to the lead via INBOX |

Shared APIs added by the lead: `HollowHours.Core.TrialDefinition` (+ `House` enum).

---
## Wave 3 (M4 "Quality overhaul") — ownership (supersedes earlier tables where they overlap)
The user played v0.2.0 and found it not good: the jump is wrong, the characters look way off, and controls/movement/everything must be best-in-class. Story design is liked but is not presented in-game. Goal: a genuinely great-feeling, great-looking mobile game. Every owner must prove quality with captured evidence (frame strips / screenshots / logs), review it critically, and iterate.

| Owner | Owns |
|---|---|
| **feel** | `Scripts/Runtime/Player/` (motor, CameraRig, InputHub, Interactor, PlayerAnimatorDriver, PlayerAvatar), `Scripts/Editor/Player/` except `PlayerUIBuilder.cs`, `Prefabs/Player/` (PlayerRoot, CameraRig), the **survivor Animator state machine** (new `Scripts/Editor/Player/SurvivorControllerBuilder.cs`; CharacterBuilder must call it instead of building states itself), new `tools/motionlab/` (motion capture strips), `Scenes/Dev_PlayerTest.unity` |
| **character** | `tools/character/`, `tools/blender/character/`, `Scripts/Editor/Character/` (models, materials, clip import/retarget — not the state machine), `Scripts/Runtime/Character/`, `Shaders/Character/`, `Prefabs/Characters/`, `Animation/` clips + masks + Hunter controller, `Data/SurvivorCatalog.asset` |
| **ux** | `Scripts/Runtime/UI/`, `Game/GameHUD.cs`, `Game/HudKit.cs`, `Loop/LoopHUD.cs`, `Loop/SealsCodex.cs`, `Net/TitleScreen.cs`, `Scripts/Editor/Player/PlayerUIBuilder.cs`, `Prefabs/UI/` (TouchHUD etc.), `UI/` fonts + art, `Scenes/Title.unity` layout |
| **director** | first-time experience + story presentation: new `Scripts/Runtime/Story/`, `Data/Story/`, `Loop/` (except LoopHUD/SealsCodex), `Game/` (except GameHUD/HudKit), `Net/` (except TitleScreen), `Trials/` base + LastTrain, `Editor/Net/NetBuilder.cs`, `docs/STORY.md`, `docs/LOOP.md`, `tools/net_smoke.py`; plus the holistic playtest audit (`docs/PLAYTEST.md`) |
| **audio** | as wave 2 (`tools/audio/`, `Scripts/Runtime/Audio/`, `Scripts/Editor/Audio/`, `Audio/`, `Data/Audio/`, `docs/AUDIO.md`) |
| frozen (requests → lead via INBOX) | visuals (alley), train, carpark-art, carpark-logic, vending, ledger |

Cross-owner rule: never edit another owner's file; put a precise request (file, what, why) in `docs/coord/INBOX.md` addressed to the owner, and design your side so it works before they act (feature flags / null checks).

Machine rules (hard, learned the hard way):
- 16 GB RAM shared by everyone. Start Unity/Blender only through `tools/with_lock.py` and only with **≥ 4 GB free** (check with PowerShell `(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory`). Claude Code kills background jobs under memory pressure: run Unity in the **foreground**, keep each run < 9 min (tool limit 10 min incl. lock wait), poll the lock in the foreground (short loops), never leave background wait jobs.
- `python -I tools/cs_check.py` must be green before any Unity run; don't leave the project uncompilable for others.
- In this Bash tool, heredocs can collapse `\\` to `\`: write code containing escapes with the Edit/Write tools.
- Temp files under `C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/<owner>/`. No git commits. Free assets only (CC0 / CC-BY / OFL / CMU / permissive, no login-gated, no NC/ND); record each in `docs/CREDITS.md`. Fictional brands only.
