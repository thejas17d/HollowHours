# Trial spec — VENDING (Glass II ★, story chapter 2)

**One line:** nine vending machines in the dead rest corner of an underground mall, a small pool of ¥100 coins and an order to fill.
Buy the right cans in the right order. The clue for each purchase is printed on the can you bought before it. A wrong can leaks gas.

House: Glass (mind). Rank II → **+2 Grace**, Seal `glass_02_vending`. Players 1–6. Length 8–12 min. Title 自販機 / Vending.
Original design: the genre has puzzle trials in closed rooms, but nothing here (rules, clues, visuals, names) is copied from any show.

## Fantasy and pitch
You wake on the tiles of 宵町地下街 (Yoimachi Underground Mall) at 3 a.m. The shutters are down, the rain runs down the stairs behind
the exit shutter, and nine machines are still humming. Each of you holds a can you don't remember buying. The PA wakes: 「ご注文をどうぞ。」 ("Your order, please.")
Turn your can over. There's writing on the back label.

## The room (art: `Scenes/Vending.unity`, built by `VendingBuilder.BuildAll`)
- **Rest corner 休憩コーナー**, 16 × 14 m, ceiling 3.3 m. Suspended ceiling with fluorescent troffers (three dead, one flickering), three missing panels
  with rain water dripping through into puddles, buckets, cones, a fallen panel. Six shuttered shops (喫茶ともしび, 宵町薬局, 靴・鞄修理, 古書 月読堂, 花のいろ, 宵町そば).
  Two tiled pillars with benches between them. Seen from the exit: **row A** on the left wall, **row B** on the far wall, **row C** on the right wall,
  with hanging zone signs A / B / C. The exit is a steel shutter in the near wall (出口 A2); behind it stairs climb to the street in the rain.
- **Nine machines**, one per body colour, each with its brand header and emblem (all fictional):

  | # (index) | row | colour | brand | emblem |
  |---|---|---|---|---|
  | 0 | A | red | アカツキ飲料 AKATSUKI | 鶴 crane |
  | 1 | A | white | シロタエ SHIROTAE | 兎 rabbit |
  | 2 | A | green | ミドリ園 MIDORIEN | 葉 leaf |
  | 3 | B | black | クロガネ珈琲 KUROGANE | 烏 crow |
  | 4 | B | yellow | ヒナタ HINATA | 星 star |
  | 5 | B | purple | ムラサメ MURASAME | 月 moon |
  | 6 | C | blue | ナミマ NAMIMA | 波 wave |
  | 7 | C | orange | ユウヒ YUHI | 狐 fox |
  | 8 | C | silver | ギンレイ GINREI | 雪 snow |

  The **number plate** on top of each machine (1–9) is shuffled every run. Each machine sells **4 drinks** (top row, lit buttons, priced ¥100/¥200/¥300,
  a red あったか〜い HOT or blue つめた〜い COLD tag); the two lower rows are 準備中 / 売切 dummies. A coin panel takes ¥100 coins only; a coin-return cup;
  a take-out flap. An LED **order board** above row B shows the order progress (「ご注文 2/5」), the coin pool and the clock.
- A red **非常換気 emergency vent** crank on the west pillar.

## The drinks (17, all fictional brands; every can carries one big kanji)
| kanji | drink | type | can colour | temperature |
|---|---|---|---|---|
| 梅 | Plum Soda 梅ソーダ | soda | red | cold |
| 苺 | Strawberry Milk いちごオレ | juice | red | cold |
| 茶 | Hazuki Green Tea 葉月緑茶 | tea | green | hot or cold |
| 瓜 | Melon Soda メロンソーダ | soda | green | cold |
| 麦 | Barley Tea 麦茶 | tea | yellow | hot or cold |
| 粒 | Corn Soup コーンスープ | soup | yellow | hot only |
| 柚 | Yuzu Squash ゆずスカッシュ | soda | yellow | cold |
| 柑 | Mikan 100% みかん100 | juice | orange | cold |
| 焙 | Hojicha ほうじ茶 | tea | orange | hot or cold |
| 炭 | Charcoal Black 炭焼ブラック | coffee | black | hot or cold |
| 雷 | Inazuma Energy イナズマ | energy | black | cold |
| 乳 | Café au Lait カフェオレ | coffee | white | hot or cold |
| 花 | Jasmine Tea ジャスミン | tea | white | hot or cold |
| 水 | Spring Water 天然水 | water | blue | cold |
| 泡 | Sparkling Water 強炭酸水 | soda | blue | cold |
| 餡 | Oshiruko おしるこ | soup | purple | hot only |
| 葡 | Kyoho Grape 巨峰スカッシュ | juice | purple | cold |

Can art is generated (`tools/blender/build_vending_art.py`): each can's colour, kanji, Japanese name, English name and type chip read at phone size.

## The clue chain (the core)
- **The order** is a sequence of N purchases: solo 4, 2–4 players 5, 5–6 players 6. All N come from **different machines** across at least two rows.
- **Starter cans.** Every player wakes holding one "already bought" can (no kanji, a plain 宵町 label). Its back label carries the clue for purchase 1:
  solo → the whole clue; 2 players → 2 fragments; 3+ players → 3 fragments (players share fragments round-robin by join slot).
  Each fragment alone matches **at least two** slots, so the players must put fragments together by talking.
- **Each correct can** bought for step *i* carries the clue to step *i+1* on its back label: 「次の一本」 / "The next one" and **2 conditions**
  (3 in the BackLabel variant). The condition set always picks **exactly one** of the 36 live slots, and each condition alone matches at least two.
- **Condition kinds** (each written JP + EN, short enough for the phone):
  - *machine*: colour 「赤い自販機」, plate number 「3番の自販機」, emblem 「「鶴」のマークの自販機」, row 「A列の自販機」, odd/even 「奇数番の自販機」.
  - *drink*: kanji 「「梅」の字の缶」, can colour 「赤い缶」, type 「お茶の缶」, temperature 「あったか〜い」 HOT / 「つめた〜い」 COLD, price 「200円」, position 「左から2番目」.
  - *cross-references to cans already bought* (the twist that makes the cans matter): 「1本目と同じ字」 same kanji as can 1, 「2本目の缶と同じ色の缶」,
    「…と同じ値段」, 「…と同じ温度」, 「…と同じ位置」, 「1本目の缶と同じ色の自販機」 "the machine the colour of can 1",
    「1本目の缶の底の番号の自販機」 "the machine numbered on the bottom of can 1" (every can has a **bottom stamp** digit; the inspect view shows the bottom).
  At least ⌈(N−1)/2⌉ clues contain a cross-reference, so players **keep and re-read** their earlier cans. The final clue loops back to can 1 whenever the room allows it (≈85 % of runs).
- **What a can tells you** (inspect view: front / back label / bottom): its kanji and name, the clue, the bottom stamp, and a printed purchase record
  (machine No., position, price, HOT/COLD) — so a can found on the floor still says where it came from.
- **Information split.** Only the holder can open a can's inspect view; others see it in a hand. Each player holds at most **2 cans** (put one down to pick up another;
  a downed or dead player drops theirs). With several players the clue for the next can usually depends on a can someone else is holding → people must read aloud.

### A worked example (generator output: seed 1001, 2 players, no variant; 11 coins for a 9-coin order)
1. Player 1's starter says 「B列の自販機」 "a machine in row B"; player 2's says 「「雷」の字の缶」 "the can marked 雷". Only together: the 雷 on the far wall (¥100).
2. Can 1 (雷) says 「3番の自販機 / 炭酸の缶」 → the soda on plate No. 3: 梅 Plum Soda, ¥300.
3. Can 2 says 「「麦」の字の缶 / つめた〜い」 → three machines sell 麦, but only one cold.
4. Can 3 says 「1本目の缶の底の番号の自販機 / 紫の缶」 → whoever holds can 1 turns it over: stamp **2** → the purple can on plate No. 2.
5. Can 4 says 「6番の自販機 / お茶の缶 / 1本目と同じ値段」 → No. 6 has two teas; the ¥100 one (same price as can 1) is the last can. 「お買い上げ、ありがとうございました。」

## Coins and buying
- A shared **coin pool** of ¥100 coins = cost of the whole correct order + slack (1–2 players +2 coins, 3+ players +3; ShortChange variant +0).
  Prices are 1–3 coins, so the pool is typically 9–15 coins; a wrong can is paid for (and costs time and safety).
- **Hidden change:** some machines have a forgotten coin in their return cup (2 per run; 4 in ShortChange). "Check the coin return" (釣り銭口を確かめる) is an action on
  every machine; the PA hints it once coins run low: 「お釣りの取り忘れにご注意ください。」
- **Buying:** walk up to a machine → **自販機を使う / Use** opens the machine panel (4 big product cards: can art, kanji, name, HOT/COLD, price).
  Tap a card, then **本当に買う？ / Buy?** to confirm (double-tap guard). The server checks the buyer is alive, within 3.2 m, the pool has the coins and the machine is not
  already dispensing. Coins go in (clink), 1.1 s later the can drops (ガコン) into the flap: **缶を取る / Take the can** (1 s hold).
- One machine dispenses one can at a time; buying a slot again is allowed (the clues never ask for the same slot twice, so a repeat is a wrong can).

## Gas (the penalty)
- A **wrong can** hisses on landing: a pale yellow-green **gas cloud** (radius 3.5 m) rises from that machine's flap for 25 s; the can can't be taken while it leaks (≈20 s).
- **Exposure** builds at 1/s inside a cloud (×0.5 when crouched below the cloud) and decays at 0.5/s outside. At **3 s** the player is **downed** (cause "gas").
  A downed player bleeds out in 30 s; reviving takes a 4 s hold — inside the cloud the reviver is exposed too. Screen: green tint, cough, blurred edges as exposure rises.
- **Room haze:** each wrong can also raises the room haze by one level (visible fog). Haze 2 → slow room-wide exposure 0.15/s; haze ≥ 3 → 0.5/s (you can't afford many mistakes).
- **Emergency vent** 非常換気: hold the crank 5 s → the ceiling fans run for 15 s (clouds shrink fast, haze −1). Cooldown 40 s. In co-op one player cranks while others act.
- On a wrong can the PA politely says 「お取り違えのないよう、ご注意ください。」 ("Please take care not to pick the wrong item.")

## Flow, clear and fail (`VendingTrial : TrialController`)
1. **Wake (≈8 s):** black → fade in, PA 「ご注文をどうぞ。」 Objective: 「缶の裏を読め」 / "Read the back of your can".
2. **Order:** buy, read, buy. The board counts 「ご注文 i/N」. The PA comments on progress (「ありがとうございます。」 after each correct can).
3. **Clear:** the last correct can lands → PA 「お買い上げ、ありがとうございました。」 the exit shutter rattles up; clear after 5 s (everyone alive or downed counts).
4. **Fail:** the timer (10:00, solo 11:00; PA warnings at 5:00, 1:00, 0:30) runs out → the ceiling vents gas, everyone goes down → fail;
   or the coin pool can't pay for the next correct can and no hidden coin is left; or every player is dead.
5. **Retry** reloads the scene with a fresh seed (TrialController's retry → SceneFlow).

## Variants (config flags; story uses None, replays roll one)
- **Blackout 停電:** every 60 s the lights and machine displays die for 8 s (only the emergency signs and the vent beacon glow); a can's clue can still be read in the dark.
- **ShortChange 釣り銭切れ:** no slack coins in the pool, 4 hidden coins in coin returns instead (players must search the machines).
- **BackLabel 裏ラベル:** clues have 3 conditions, every pair of which still matches ≥ 2 slots (all three must be combined).

## Co-op roles (emergent, not assigned)
Reader (holds cans, calls clues out) · Runner (stands at the machines, reads plates/emblems/prices) · Venter (watches the gas, cranks the vent, revives).
With 3+ players the starter fragments force a first conversation; cross-references keep it going. Solo is fully solvable (the solo player gets the whole first clue
and can carry 2 cans + put cans on the floor next to a machine to come back to).

## Generator and validation (`VendingPuzzle.cs`, pure C#, no Unity)
- `VendingGenerator.Generate(seed, players, variant)` is deterministic (SplitMix64 with a hashed seed); clients rebuild the identical puzzle from the synced seed.
- It shuffles plate numbers, stocks each machine with 4 distinct drinks (no drink on more than 3 machines), rolls temperatures and prices (water is never ¥300),
  picks N machines across ≥ 2 rows, then picks each clue from every true condition pair/triple that singles out the target: each condition alone must match ≥ 2 slots,
  the combination exactly 1; the weighted choice prefers 2–6-way searches, cross-references (quota), varied kinds, ≤ 1 machine-unique condition.
  It retries (≤ 400 attempts, typically 1–3) until `Puzzle.Validate()` passes.
- **Tests** (`python -I tools/vending_puzzle_test.py`, also `VendingPuzzleTests` in the Unity Test Runner): 1,500 seeds × 6 player counts × 4 variants =
  36,000 puzzles: all valid; average 3.5 ms, worst 65 ms; deterministic; 200/200 seeds distinct; an **independent brute-force solver** using only what players can see
  solves every step uniquely and finds the starter ambiguous with any fragment missing; difficulty per clue 1–3.6 bits (mean 1.9), every condition kind used;
  final-clue loop ≥ 80 %; coins always leave ≥ 2 spare; JP ≤ 22 chars and EN ≤ 56 chars per condition.

## Numbers (`VendingConfig`, tunable — `Data/Trials/glass_02_vending_config.asset`)
time 600 s (solo 660) · steps 4/5/6 · slack +2/+3 · hidden coins 2 (4) · use range 3.2 m · dispense 1.1 s · take hold 1 s · cans per player 2 ·
gas radius 3.5 m, life 25 s, leak 20 s · exposure +1/s in cloud, −0.5/s outside, down at 3 · haze 2 → 0.15/s, ≥3 → 0.5/s ·
vent hold 5 s, fans 15 s, cooldown 40 s · blackout 8 s every 60 s · clear delay 5 s.

## Networking
Server-authoritative (`VendingTrial`, an in-scene NetworkObject; it spawns before SceneNet spawns the players, so the run is *dealt* in the Wake phase once every connected client has a player object, or after 10 s: seed, player count, coins, starter cans, deadline). NetworkVariables: seed, variant, player count, step, coins, haze, deadline, vent timers, coin-return mask.
`NetworkList<VCan>` holds every can (id, kind Starter/Correct/Wrong, step, location Tray/Held/Floor/Gone, holder, position, machine, leak-until);
`NetworkList<VGas>` the clouds. Cans are not NetworkObjects — clients draw them from the list. Requests are RPCs (`UseMachine`, `Buy`, `TakeCan`, `DropCan`, `PickUpCan`,
`CheckReturn`, `Vent`) validated on the server (alive, distance, coins, cooldowns). Clients rebuild the puzzle from the seed, so no clue text goes over the wire.

## Build and test
- Art: `python -I tools/blender/build_vending_art.py` (cans, tags, plates, atlas, palette, card) · `python -I tools/blender/build_vending_audio.py` (SFX) ·
  Blender `tools/blender/build_vending.py -- --export [--render art/renders/vending/b_{cam}.png --cam entry,rowB,machine]`.
- Unity: `VendingBuilder.BuildAll` (sync art → materials → FBX import → scene → TrialDefinition → build list → SceneNet + registry → draft bake → screenshots `art/renders/vending/u_*.png`).
- Tests: `python -I tools/vending_puzzle_test.py --seeds 1500` (generator), `python -I tools/vending_smoke.py build|run|shots` (Windows player bot: clear / fail / coop).

## Markers (from `tools/blender/build_vending.py` empties)
`Machines/VM_0 … VM_8` (machine front, bottom centre; +Z faces the room) · `PlayerSpawns/SP_0 … SP_5` · `Vent/VENT` · `Exit/EXIT` + `Exit/Shutter` ·
`Board/BOARD` · `Street` (rain emitter at the top of the stairs) · lights `LT_###` and drip lines `DR_###a/b` (consumed by the builder).

## Budgets (mobile, Android mid-range)
Room ≤ 120k tris incl. 9 machines (≤ 6k each), 1 atlas (2048²) + 1 palette (128²) + product sheet (2048²) for machines and cans, ≤ 8 runtime cans drawn,
≤ 3 gas particle systems (≤ 120 particles each), baked lighting with ≤ 2 realtime lights (the flickering troffer and the vent beacon are baked + emissive animation).
