# Trial spec — LAST TRAIN (Thread II, tutorial, story chapter 1)

**One line:** a driverless night train races toward a dead-end terminus. The brake won't hold the train's weight,
so the rear cars must be uncoupled — and the release handle for a car is inside that car.

House: Thread (everyone lives or everyone dies). Rank II → clearing gives **+2 Grace** and Seal `thread_02_last_train`.
Players: 1–6 (designed for 2–6; solo is allowed so it can be tested and played alone). Length 6–9 min.
Teaches: move, look, TPP/FPP toggle, sprint, crouch, jump, context action, hold action, down/revive, the cost of the trial.

## World
- A fictional 6-car commuter EMU (stainless body, **teal line colour, our own "Kanjō Rapid" line**, no real operator branding),
  longitudinal bench seats, hand straps, overhead ad frames (fictional ads from the sign atlas style), door LCDs, gangway doors with windows.
- Night. Starts on an elevated viaduct through a rainy Shibuya-like district (lit windows, neon, signal lights), then enters a long tunnel
  (orange sodium/LED lights streaking past windows), then a freight spur toward the terminus (buffer stop lit red).
- **The train never moves in world space. The world scrolls past it** (perfect baked lighting inside, no physics jitter).
  Detached cars move backwards along −Z relative to the train.

## Coordinates and markers (both `LastTrain.unity` (train) and `LastTrain_Greybox.unity` (net) use these exactly)
- Train forward = **+Z**. Car floor top at **y = 0**. Rail top at y = −1.15. Car interior width 2.6 m, interior height 2.3 m.
- Car n (1 = cab, front) occupies z ∈ [−(n−1)·20.5 − 20, −(n−1)·20.5]; 0.5 m gangways between cars.
- Hierarchy:
  - `Train/Car_1 … Car_6` — each car's root at its **front-centre floor point** (x 0, y 0, z = −(n−1)·20.5). Everything belonging to a car is under its root, so moving the root moves the car.
  - `PlayerSpawns/SP_0 … SP_5` — SP_k in car k+1, mid-car, facing +Z. (Solo: SP_0 → move it to car 3 at runtime.)
  - Under `Train/Car_n/Markers/`:
    - `CTRL_Brake` (Car_1, driver's cab console), `CTRL_Brake2` (Car_4, conductor's emergency brake at the rear end)
    - `CTRL_Breaker` (Car_2, a wall cabinet mid-car), `FX_Sparks` (same place)
    - `CTRL_Release_6` (Car_6, near its FRONT end, 3 m from the gangway), `CTRL_Release_5` (Car_5, same)
    - `GANGWAY_Front` / `GANGWAY_Rear` (door centre points), `LCD_0 … LCD_3` (door LCD anchors, +Z = facing out of the screen)
- Gangway doors open automatically when a player is within 1.5 m (both doors of a gangway), close after 3 s. Detaching gangways stay open.

## Flow (server-authoritative, `LastTrainTrial : TrialController`)
1. **Wake (≈20 s):** black screen → interior lights flicker on. Players get up at their spawns. PA chime, then
   PA (JP voice + EN subtitle): 「この列車は、終点まで停車いたしません。」 / "This train will not stop before the last station."
   LCDs: `終点まで 9.0 km` / `To terminus 9.0 km`, speed `95 km/h`. Objective: "Find a way to stop the train."
   Tutorial hints (first time only, small, fade): move/look, camera toggle, sprint, crouch.
2. **Power (car 2):** cab brake console is dead. Breaker cabinet in car 2: hold action **3 s**. Sparks pulse every 4.5 s (1 s burst, audible + visible build-up 0.5 s before);
   a player holding during a burst is **Downed** (teaches revive). Success → lights steady, LCDs show `重量超過 — ブレーキ不可` / "OVERWEIGHT — brake disabled".
3. **Uncouple (cars 6 then 5):** PA: 「後部車両を切り離してください。」 / "Uncouple the rear cars."
   Pull `CTRL_Release_6` (tap). 3-second countdown on that car's LCDs and a klaxon, gangway doors lock open, then car 6 separates:
   separation s(t) = 0.4 + 0.5·a·t², a = 0.45 m/s² (jumpable for ≈3 s with a sprint-jump, then impossible).
   Anyone still in car 6 when s > 3.5 m is lost (car fades into the dark behind) → **Dead** (no revive). Falling into the gap → **Dead**.
   Then the same for car 5 (handle in car 5 → jump forward into car 4).
4. **Brake:** with cars 5+6 gone the LCDs show `ブレーキ可能` / "Brake available". 2+ players alive: `CTRL_Brake` (car 1) **and** `CTRL_Brake2` (car 4) must be held at the same time for 4 s
   (Thread — both ends of the train). Solo: `CTRL_Brake` alone, 6 s hold. Then the train decelerates at 1.1 m/s².
5. **Clear:** speed 0 before distance 0 → the train stops 30–150 m before the lit buffer stop. Silence, rain on the roof. Result card.
   **Fail:** distance 0 → crash: white flash, sound cut, everyone Dead → result card → retry from Wake.

## Numbers (ScriptableObject `LastTrainConfig`, tunable)
start distance 7200 m · start speed 95 km/h · runaway +1 km/h every 8 s (max 125) · brake decel 1.1 m/s² ·
breaker hold 3 s, spark period 4.5 s, burst 1 s · release countdown 3 s, separation accel 0.45 m/s² · lost at separation 3.5 m ·
downed bleed-out 30 s · revive hold 4 s · one revive per player per trial. Tuned in M3 for human pace (model: `tools/last_train_model.py`, table in `docs/LOOP.md` §8): realistic solo ~1:21 spare, slow solo ~0:43, team of 4 ~1:53.

## Variants (later, M3)
Breaker in a random car (2–4); one release handle jammed (needs two players); "lights fail every 60 s"; tunnel section with water.

## Audio/visual needs (train owner)
Rail clatter loop (pitch with speed), wind/rain on windows, motor whine, PA chime, klaxon, sparks, gangway door, coupler release clunk,
brake squeal, crash. Window rain streaks and passing lights sweeping across the interior. Camera micro-shake with speed (CameraRig.Shake).
If free sounds that meet the licence rules can't be found, list what's missing in the report.
