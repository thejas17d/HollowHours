# Hollow Hours — FEEL (movement, jump, camera, input, survivor animation)

Owner: **feel** (ARCHITECTURE Wave 3). Files: `Scripts/Runtime/Player/` (PlayerMotor, CameraRig, InputHub, Interactor,
PlayerAnimatorDriver, PlayerAvatar, SurvivorIK, PlayerHaptics), `Scripts/Editor/Player/` (except PlayerUIBuilder),
`Prefabs/Player/`, `Scenes/Dev_PlayerTest.unity`, the survivor Animator state machine
(`Scripts/Editor/Player/SurvivorControllerBuilder.cs`), `tools/motionlab/`.

The goal: every input has an immediate, readable answer on screen; the body tells the truth about the physics (a jump
crouches only when it really waits, the legs reach before a long fall lands, a run keeps its speed through a hop); the
camera never fights the thumb.

---------------------------------------------------------------------------------------------------------------------

## 1. Jump

### What was wrong (v0.2.0)
* One jump for everything: UAL `Jump_Start` (1.33 s) at 1.4× = 0.95 s of animation for 0.52 s of air → the clip was still
  "taking off" when the capsule landed; the crouch it starts with played **after** physics had launched (feet in the air
  while the body was still crouching).
* `Jump_Land` (deep 0.45 m knee bend, 1.27 s) on **every** landing, even a 20 cm hop, and it stopped a running survivor.
* Symmetric gravity: floaty top, slow fall, 0.62 m apex, sprint jump 2.73 m (Last Train gaps were marginal).

### What it is now
| | standing (speed < 1 m/s) | moving |
|---|---|---|
| input → take-off | **0.12 s** anticipation (knees bend, then push) — physics waits exactly as long as the crouch | **same frame** (no crouch) |
| Animator | `JumpStand` = Jump_Land 0.30→0.10 **reversed** + Jump_Start from the crouch, ×2.33 so crouch + push = 0.12 s | `JumpRun` = Jump_Start from full extension |
| events | `JumpStarted(Standing)` at the press, `Jumped` at take-off | both on the press frame |

Measured from the UAL1 `.glb` (tools/motionlab/glbclips.py; sheets in `art/renders/feel/clips/*_sticks.png`): UAL's
jump is one authored cycle — `Jump_Land` at 0.10 s **is** `Jump_Start` frame 0 (deep crouch, hips 0.52 m); Jump_Start is
fully extended at 0.07 s and tucks by 0.30 s; the hips never rise in the clips (the capsule does it). That is what makes
the cuts seamless.

**Arc** (PlayerMotor): rise gravity −18 m/s², fall ×1.5, apex hang (|vy| < 1 m/s → ×0.7). Launch speed is solved so
the apex is exactly the target rise including the hang. The rise grows with momentum: `jumpHeight` 0.50 m standing →
`sprintJumpHeight` 0.62 m at sprint speed (lerp from `standJumpMaxSpeed` to `sprintSpeed`).

Lead review (v0.12 lab): the 0.75 m standing apex was superhuman and floaty for a survivor. Now a grounded hop
(lab, 30 fps; apex measured from the standing capsule, which settles 4 cm lower after landing):

| | v0.2.0 | 0.75 m version | now |
|---|---|---|---|
| standing apex / air time | 0.62 m / 0.50 s | 0.75 m / 0.57 s | **0.49 m / 0.43 s** |
| press → take-off (standing) | 0 | 0.133 s | 0.133 s (kept) |
| run jump (3.2 m/s): apex / flight | 1.71 m | 1.92 m | 0.56 m / **1.60 m** |
| sprint jump (5.2 m/s): apex / flight | 2.77 m | 3.12 m | 0.61 m / **2.77 m** |
| car gap 2.2 m (LabCarA ends z 48.0, LabCarB starts 50.2) | — | cleared | **0.57 m spare** for a take-off at the edge (flight 2.77 m); the lab run takes off 0.62 m early (z 47.38) and still lands, the capsule catching the far lip (centre z 50.15) |
| variable height | — | keys/pad: release before the apex → ×1.8 gravity (short hop, after ≥ 0.14 s); **touch: always full** (a tap has no travel; a short tap would have cut sprint jumps to 2.6 m) |

Air control is relative to the ground you left: on a moving train the car's velocity is inherited and steering never
brakes it (`_airRef`). Air turn smoothing 0.22 s (you can steer, not spin).

### Air pose
`Airborne` is a 1D blend on `VerticalSpeed`: +3.5 knee-up (Jump_Start @0.27) → 0 / −3 Jump_Loop → −9 **legs reaching**
(Jump_Land frame 0 — the first frame of every landing clip, so touch-down never pops). A walk-off falls straight into
it (`!Grounded && VS < −1`), a throw upward without a trigger too (`VS > 1.5`).

### Arms and legs in the air (SurvivorIK, procedural)
UAL's Jump_Start / Jump_Loop throw **both arms over the head** and **tuck both knees to the chest**: a cheer and a
cannonball, wrong for a tense survivor (lead review). SurvivorIK overrides both while a jump is in the air:

* **Arms** (hand + elbow-hint IK, weight 0.95, engages in 0.08 s, from the jump press to 0.15 s after touch-down, never in
  the roll): a pose phase smoothed at 7/s: **load** (standing anticipation: arms hang back) → **rise** (hands forward at
  about shoulder height, elbows down — never above the head) → **brace** (vertical speed −3.5: forward, down and a
  little out). A **running leap** (speed > 1.5 → 4 m/s) uses an opposed swing instead of both arms forward: the hand the
  stride had in front drives forward at shoulder height, the other stays back by the hip; both come forward to brace.
* **Legs** (foot + knee-hint IK, weight 0.8, only for a real jump — own `InJump`, remotes: left the ground going up):
  rising and at the top, a hop keeps the legs under the body with the knees a little bent (feet ~19 cm above the root
  at the apex instead of knee-high); a running leap splits the stride (leg opposite the leading arm forward, the other
  trailing). It fades out between vertical speed −0.5 and −3.5, so the clip's reaching legs take the landing.
* **Leap fall pitch**: a running leap leans the body 20° forward while falling, against the landing clip's lean-back.
* Lab metric `air_hand_over_shoulder_cm` (labsheets: highest hand − shoulders while airborne): UAL clips **+47 cm** on
  every jump (both hands over the head; `before`, same clips as the 0.75 m version) → now **−5…−8 cm** (stand −7.6, run
  −5.5, sprint −5.0, car gap −5.7); brace −35 cm; 1 m drop −34 cm.
* Note for anyone adding IK: in `OnAnimatorIK` the bone transforms carry last frame's local pose but already ride this
  frame's root (the motor moved it in Update) — do not add the root's motion again (that put the hands 17 cm ahead
  at a sprint).

### Landing — by drop, not by timer
Drop = highest point of the air time − landing height (walking off a ledge counts from the ledge).

| kind | drop | what you see | speed |
|---|---|---|---|
| Soft | < 0.95 m (every own jump on flat ground) | straight back to locomotion; SurvivorIK spring dip (knees give 4–6 cm) | kept 100 % |
| Light | 0.95 – 2.0 m | `HH_LandLight` = Jump_Land absorb (0→0.07) + its rise (0.50→0.95): half-depth knee bend, cancelled by moving | kept |
| Heavy | ≥ 2.0 m | full `Jump_Land` (0.43 m deep), camera shake | ×0.25 → 1 over 0.4 s |
| Roll | ≥ 2.0 m and ≥ 2.6 m/s and the Roll clip is imported | `HH_LandRoll` = absorb + Roll's tumble (the forward dive skipped) | kept |

Haptics: Light = click, Heavy/Roll = heavy click (touch only, Settings switch).

---------------------------------------------------------------------------------------------------------------------

## 2. Locomotion

| | value | why |
|---|---|---|
| walk / run / sprint | 1.4 / 3.2 / 5.2 m/s | unchanged (animation fits by character) |
| ground accel / decel | 13 / 16 m/s² | run reached in ~0.25 s, stop in ~0.2 s — weight without lag |
| sprint accel (above run) | 7.5 m/s² | sprint builds, it doesn't snap |
| reverse decel | 22 m/s² | 180° pivots don't skate |
| turn smoothing | 0.085 s → 0.13 s at sprint | sprinting turns carve; walking turns are crisp |
| air turn | 0.22 s | |
| turn on the spot | > 70°/s → small steps (walk cycle at turnRate × 0.0028 m/s, ≤ 0.9) | feet step instead of the body pivoting on frozen feet |
| TPP feed | `MoveZ = speed`, `MoveX = 0` while the body faces the move | no back-pedal flash in the middle of a pivot |

Procedural layer (`SurvivorIK`, OnAnimatorIK on the survivor visual):
* **Foot IK**: each foot raycasts the ground; pelvis lowers by the lower foot's offset (stairs, slopes, curbs, the
  CharacterController skin gap); planted feet align to the surface normal (≤ 50°).
* **Plant** (only feet in stance — locked, or the animated ball nearly still relative to the ground): the sole (estimated
  from ankle − 0.099 / toe − 0.026 m) is put exactly on the ground, ±8 cm. Swinging feet keep their clearance; a sole
  below the ground is always lifted out.
* **Foot lock**: a planted foot (sole within 3 cm, ball slower than 0.6 m/s relative to the ground, or any low foot
  while braking harder than 4 m/s²) stays where it touched down — held in the space of the ground under it, so it rides
  a moving train. The clip lifting the foot (> 5 cm) hands it back over 0.12 s. A lock stretched > 0.28 m, or (standing
  still for 0.15 s) a foot > 7 cm out of the idle pose, is released with a short procedural step (0.22 s, lift
  0.4 × distance), one foot at a time, farthest first: stops and slow turns on the spot settle with steps, not a glide.
  The ground is probed under the locked position (not the animated one), and a teleport (> 1 m in a frame) clears the
  locks. Hips drop for the feet fully only for planted feet (a swinging foot's own clearance counts), ≤ 0.2 m.
* **Crouch depth**: the mocap crouch lowers the head only ~8 cm while the capsule drops 0.6 m (1.75 → 1.15), so a
  crouched survivor read as standing (director's wave-3 captures). With `Crouch` on and the feet IK-held, the hips drop
  a further 0.22 m (feet stay planted, knees bend) and the chest leans 16° forward (×0.3 in FPP); blends in at 4/s.
* **Risers**: each foot stands on the higher of the ground under its heel (ankle) and ball (toe bone) — facing a step with
  the ball over it, the forefoot rests on the step. If only the shoe tip (ball + 5 cm) would enter a riser, the foot is
  pulled back from it (≤ 12 cm). The play-mode test measured a toe 16 cm inside a stair riser before this.
* **Idle is its own state** (`Idle`, the Tension 1D blend, tag `Loco`): blend trees sync their children's cycles, and the
  ~10 s idle clip at the centre of the locomotion tree stretched the walk cycle — at 80 % stick the legs ran at ~0.65×
  while the body moved at full speed (stance foot skating ~37 cm/s, before and after alike). The locomotion / crouch
  trees' centre is now a still pose (`HH_LocoPose` / `HH_CrouchPose`, Idle / Crouch_Idle frame 0) timed to last one
  Walk_F / Crouch_F cycle; Locomotion → Idle at Speed < 0.04 (0.25 s), Idle → Locomotion at > 0.05 (0.1 s); same
  for `CrouchIdle`. Fidget now leaves from / returns to Idle.
* **Stride fit** (`StrideProbe`, editor): every locomotion clip is played on the reference survivor (`Survivor_00`,
  PlayableGraph, foot IK on) and the planted foot's speed is measured; the blend-tree position / time scale are set from
  that (target ÷ measured, 0.6–1.6×), the source-mocap estimate being the fallback. Measured (m/s at 1×): Walk_F 1.33,
  Run_F 2.38, Sprint_F 3.19, Walk_B 0.95, Run_B 0.99, Strafe 1.38–1.41, Crouch 0.51–0.66. Walk/strafe agreed with the
  old fits (±3 %); Run now plays ×1.34 (was ×1.20, i.e. its stance foot slid ~0.35 m/s), Sprint ×1.60 (cap; 5.10 m/s).
* **Lean**: roll from turn-rate × speed (≤ 9°), pitch from forward acceleration (≤ 6°), ×0.25 in FPP.
* **Landing dip**: critically-damped spring (k 140, c 17, ≤ 0.22 m) kicked by impact × {soft 0.45, light 1.0, heavy 0.6}.
* **Look-at**: head/chest follow the camera aim in TPP (weight 0.65, fades past 115°, halved above 4 m/s).

---------------------------------------------------------------------------------------------------------------------

## 3. Camera

| | value |
|---|---|
| TPP pivot / shoulder / distance | 1.52 m / 0.46 m / 2.35 m (crouch pivot 1.08) |
| TPP FOV | 52° (+5° kick from run → sprint, 0.35 s smoothing) |
| FPP FOV | 60° (+4° kick) |
| during a jump | pivot follows only 35 % of the rise above the take-off height (no camera bounce); falls are followed fully |
| landing | Soft: tiny dip if impact > 3 m/s; Light: dip; Heavy: dip + shake 0.18–0.6 for 0.4 s; Roll: small dip + 0.15 shake |
| auto re-centre | touch/pad only, after 1.1 s without look input, never while airborne; never on mouse |
| collision, FPP bob, body | unchanged from v0.2.0 (passed the alley/train framing tests) |

---------------------------------------------------------------------------------------------------------------------

## 4. Input

### Touch (Pixel 10a, 2424 × 1080)
* Joystick radius 112 ref px, follows the thumb past 1.18 R; **push-to-sprint** at the rim (enter 0.97, exit 0.82,
  0.18 s delay) with a haptic tick when it engages.
* Look: 0.16 / 0.12 °/px (ref 1080 px height) **plus acceleration** `touchLookAccel` 0.35: finger speed 700 → 2600
  ref px/s ramps the gain from 1.0 to 1.35×. Slow aiming stays exactly 1:1; a quick flick turns around without
  re-gripping.
* Buttons are hit-tested by InputHub (radius 1.35× visual) → tick haptic on press (not Pause).
* `JumpHeld` exists for variable height, but touch always gets the full jump (see §1).

### PC / gamepad
* Mouse 0.085 °/count, no smoothing, no acceleration, no auto re-centre.
* Pad 210 / 140 °/s; after holding the stick at the rim (> 0.92) for 0.25 s yaw ramps to 1.7× over 0.35 s (quick
  turn-arounds without a twitchy base speed).
* Variable jump height on keys/pad.

### Haptics
Two wrappers on purpose: `HollowHours.UI.Haptics` (ux; menus/HUD) and `HollowHours.Player.PlayerHaptics` (feel;
gameplay). Both obey `UIPrefs.Haptics`. PlayerHaptics uses `VibrationEffect.createPredefined` on API ≥ 29 (TICK / CLICK /
HEAVY_CLICK — crisp on the Pixel's LRA), one-shots otherwise, only while the scheme is Touch, rate-limited 60 ms.

---------------------------------------------------------------------------------------------------------------------

## 5. Motion lab

| tool | what |
|---|---|
| `tools/motionlab/glbclips.py` | clip survey straight from the UAL `.glb` (numpy FK, no Unity): hips / feet heights, take-off / touch-down, stick-figure sheets |
| `tools/motionlab/jumppreview.py` | standing-jump preview: PlayerMotor arc + the state machine's derived clips, stick strip at 30 fps |
| `Scripts/Editor/Player/MotionLabClips.cs` | clip survey inside Unity (the real retargeted survivor, side + ¾ renders, CSV) → `tools/motionlab/clipsheets.py` |
| `Scripts/Editor/Player/MotionLabTests.cs` | 17 scripted scenarios in Dev_PlayerTest (stand / run / sprint jump, car gap, sprint stop, 180° pivot, walk start/stop, circle, crouch walk, stairs up/down, ramp, drops 1 m / 2 m / run-off 3 m, camera orbit at a wall, FPP look-down walk): per-frame CSV + game-camera and side-witness frames. `B_Before` = legacy numbers, `B_After` / `C_RebuildAndAfter` = now |
| `tools/motionlab/labsheets.py` | strips, GIFs, plots, numbers (air time, apex, distance, take-off delay, landing kind, stop time/distance, **foot sliding** cm/s of planted feet, foot float) and a before/after table (`art/renders/feel/lab/compare.txt`) |

Dev_PlayerTest course (PlayerBuilder.BuildTestScene): 12-step stair (0.17 / 0.30) to a 2.04 m landing with a sheer far
side, 1 m and 3 m ledges, two 1 m "train cars" with a 2.2 m gap, a 3 m wall for camera collision.

---------------------------------------------------------------------------------------------------------------------

## 6. Results and how to reproduce

Evidence so far (no Unity needed): `art/renders/feel/clips/` — `*_sticks.png` (UAL clip anatomy), `preview_stand_jump.png`
(motor arc + JumpStand/Airborne poses: crouch 0.00–0.10 s, feet leave at 0.12 s exactly as the capsule launches, legs
reach from vy < −3, touch-down 0.72 s), `composed_LandLight.png`, `composed_LandRoll.png`, `composed_JumpRun.png`,
`_summary.txt` (hips/feet numbers).

Unity runs (one at a time, through `tools/with_lock.py unity`, ≥ 4 GB free):
```
# 1) before (v0.2.0 numbers on the controller currently on disk)
Unity -batchmode -projectPath Unity -runTests -testPlatform EditMode -testFilter HollowHours.EditorTools.MotionLabTests.B_Before -testResults <tmp>/before.xml -logFile logs/feel_lab_before.log
# 2) after (rebuilds HH_Survivor with SurvivorControllerBuilder first)
Unity ... -testFilter HollowHours.EditorTools.MotionLabTests.C_RebuildAndAfter -testResults <tmp>/after.xml -logFile logs/feel_lab_after.log
python -I tools/motionlab/labsheets.py --label before --label after      # -> art/renders/feel/lab/compare.txt
# 3) gates
Unity ... -testFilter HollowHours.EditorTools.PlayerPlayModeTests -testResults <tmp>/player.xml -logFile logs/feel_player_tests.log
```
### Lab results (Dev_PlayerTest, 30 fps, survivor rebuilt by character + SurvivorControllerBuilder)
`before` = the v0.2.0 controller from git (`Art/FeelLab/HH_Survivor_v020.controller`, git-ignored) + v0.2.0 motor numbers +
no procedural layer. `after` = now. Full table: `art/renders/feel/lab/compare.txt`; strips / GIFs / plots per scenario in
`art/renders/feel/lab/{before,after}/`.

| | before | after |
|---|---|---|
| standing jump: press → feet leave | 0 s, then the clip crouched **in the air** (JumpStart still playing 0.2 s after touch-down) | 0.133 s; crouch on the ground (y = 0 at 0.47 s, knees bent), feet leave as the capsule launches |
| apex / air time | 0.62 m / 0.50 s | 0.49 m / 0.43 s (grounded hop; was 0.747 m / 0.567 s before the lead review) |
| run / sprint jump distance | 1.71 / 2.77 m | 1.60 / 2.77 m (car gap 2.2 m cleared; momentum raises the apex 0.49 → 0.61 m) |
| arms in the air | both over the head (UAL) | hands ≤ shoulder height; running leap: opposed swing; brace on the way down |
| states, run jump | Locomotion > JumpStart > Airborne > **Land** (deep crouch, every time) | Locomotion > JumpRun > Airborne > Locomotion, speed 3.2 → 3.2 |
| 1 m drop | Land (deep) | LandLight |
| 2.04 m drop | Land, speed 0.08 m/s 0.3 s later | LandHeavy, 0.52 m/s 0.3 s later |
| run off 3 m | Land | Roll, 5.2 m/s kept |
| idle soles above the floor (BakeMesh, real mesh) | **+4.3 cm** (capsule skin gap + clip) | **−0.1 cm** |
| soles while walking / sprint stop / stairs up (median) | +3.7 / +4.2 / +4.2 cm | −0.6 / −0.2 / −0.2 cm |
| lean (pivot / circle) | 0° | 8.6° / 8.3° |
| sprint FOV | 52° | 57° |

Foot sliding (toe speed of the planted foot, `slide_mean_cms`, cm/s, before → after). First pass (stride fits only, no
lock): walk start/stop 51 → 79, sprint stop 57 → 103. With the idle state split, stride probe and foot lock:

| scenario | before | after | | scenario | before | after |
|---|---|---|---|---|---|---|
| walk start/stop | 51 | **0.6** | | stairs up | 56 | **0.2** |
| sprint stop | 57 | **23** (p90 195 → 8) | | stairs down | 44 | 18 |
| pivot 180° | 69 | **12** | | strafe circle | 84 | 18 |
| fpp walk | 54 | **1.8** | | ramp | 91 | **14** |
| 1 m drop / 2 m drop | 40 / 46 | **0.5 / 7.3** | | run jump / sprint jump | 55 / 176 | 3.7 / 66 |
| roll (3 m run-off) | 110 | **12** | | car gap | 87 | 39 |
| crouch walk | 15 | 17 (regressed from 7.9 with the crouch depth, §7) | | | | |

Sole height in stance (`foot_float_cm`, median of the lowest skinned vertex − ground): before +2.7…+9.4 cm everywhere
(capsule skin gap + clips); after −1.2…+0.3 cm, except ramp −2.3, stairs down −5.1 (shoe tips over step edges) and
crouch −4.8 (toes-down crouch feet).
PlayerPlayModeTests D: idle soles 0 / −0.2 cm on flat ground and on the stairs (ground taken under the lowest vertex).
PlayerPlayModeTests D (jumps): standing apex within 0.08 m of `jumpHeight` **and** 0.42–0.58 m (a grounded hop; got 0.49),
take-off 0.133 s after the press, Soft landing; **sprint jump** flight ≥ 2.5 m (2.2 m car gap + 0.3 m; got 2.77 m at
5.2 m/s) with apex < 0.72 m (got 0.61). Latest run (player9): A / B / C / D 4/4 green.

Visual check (witness strips): the walk stop holds the stride, the back foot steps in and settles into Idle (2.07–2.33 s);
the sprint stop brakes over two planted steps then settles. Before, both glided.

## 7. Open
* Crouch walk regressed with the procedural crouch depth: stance slide 7.9 → 17 cm/s (before 15) and soles −4.8 cm
  (shoe tips of the toes-down crouch pose). Crouch speed now 0.9 m/s (was 1.0; the crouch clips reach only 0.81–1.06
  m/s at the 1.6× timescale cap): 17 → 15.5 cm/s, so the rest is the IK. Try a smaller `crouchDrop` while moving, or a
  tip-aware sole estimate. (character's CharacterBuilder preview still poses crouch-walk at 1.2 m/s — cosmetic.)
* Jumps: the standing anticipation is UAL's deep squat (shoulders drop 0.57 m for a 0.5 m hop — a near-max-effort
  countermovement); the falling legs/torso are still the clip's reach pose (leaning back; the leap's 20° pitch counters most of it).
  A real hop / leap mocap (CMU has some; none in art/anim yet) would replace the procedural layer.
* PlayerPlayModeTests A is intermittent: 3 of 9 runs failed (player5 / player7: turntable carried for exactly 34–35 of
  60 frames — 28.3° / 29.2° of 50°; player5 / 7 / 8: hold-to-interact cancelled before 1.5 s) and the same code passed
  next time (player6, player9: 4/4). Not the jump work (player5 predates it). A now logs `turntable frames: on/air/other`
  and a `hold trace` (progress / mode / ActionHeld every 5 frames) so the next failure names its cause.
* Dusk camera inside a vending machine (director's capture): the camera avoids all non-UI/IgnoreRaycast layers; likely
  a prop without a solid collider — asked in INBOX.
* Sprint jump / car gap still ~40–65 cm/s: the sprint stance is 1–2 frames at 30 fps (lock barely engages;
  partly a metric artefact), the ramp's ground under a locked foot tilts. Roll skids by design.
* Stairs down: toe tips hang over the step edge (median sole −6.4 cm by the lowest-vertex metric); the hips sit at the
  0.2 m cap for most of the descent and the torso leans back slightly (chin up) — reads as careful, but a stairs-down
  clip or a forward chest lean would look better.
* Toe-off: the tip of the shoe dips 2–3 cm into the floor in walk stance (the sole estimate uses ankle/ball, not the
  tip; the mocap toes don't bend).
* Stride is fitted to Survivor_00; shorter/taller survivors stride proportionally shorter/longer — the foot lock absorbs it.
