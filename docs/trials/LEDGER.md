# The Ledger 台帳 — Masks III ★ (story chapter 3 "The Price")

Owner: **ledger**. Status: playable (server-authoritative), greybox-free art scene `Scenes/Ledger.unity`.
Trial id / Seal: `masks_03_ledger` · House: Masks 仮面 · Rank III (+3 Grace) · 3–6 players by design, 2 and solo supported.
Length: 8–15 min. Story order 4 (after Last Train, Vending, Car Park).

> **One line.** Everyone owes the house. The vault opens only if the debts written in the ledger add up exactly.
> Write more than you owe and you are paid the difference — out of the pockets of whoever wrote less.

---

## 1. Fiction and place

A Lantern in a side street: **宵越質店 Yoigoshi Pawn & Loan** (fictional; 宵越し = "kept overnight", from the Edo
saying about money that should never be). The players wake in its back office: a small, dense, warm room — ledgers,
an abacus, a wall of safe-deposit boxes, pawned things on shelves, a shōji screen in front of a raised tatami nook,
rain on the frosted windows, and a big round vault door with a mechanical counter above it.

The house speaks through a brass speaking-tube: **番頭 the Clerk** — polite, unhurried, never raises his voice.

| Moment | Clerk (JP) | EN subtitle |
|---|---|---|
| Intro 1 | いらっしゃいませ。皆さまには、それぞれ当店への借りがございます。 | Welcome. Each of you owes this house something. |
| Intro 2 | 台帳に、ご自分の借りをお書きください。合計が合えば、金庫は開きます。 | Write your own debt in the ledger. If the total balances, the vault will open. |
| Intro 3 | 多く書かれた方には、その差額をお支払いします。……少なく書かれた方の懐から。 | Anyone who writes more than they owe will be paid the difference… out of the pockets of those who wrote less. |
| Intro 4 | 一日、一万円。当店の相場でございます。 | One day, ten thousand yen. That is the rate in this house. |
| Mismatch | 合いませんな。……取り立てを。 | It doesn't balance… Collect. |
| Open | 毎度ありがとうございます。 | Thank you for your custom. |
| Books closed (fail) | 本日の帳簿は、これにて締めさせていただきます。 | The books for tonight are now closed. |

## 2. Rules (exact)

### 2.1 Who takes part
- **Participants P** = human players **H** + NPC ledger-holders: H = 1 → 3 NPCs (P = 4), H = 2 → 1 NPC (P = 3), H ≥ 3 → none.
  NPCs are fellow captives sitting in the tatami nook (§5). They play by the same rules and can lie.
- Players who join after the deal, or Shades, are **onlookers**: they see public information only and have no ledger line.

### 2.2 The deal (server only, seeded)
- Every participant *i* gets a **true debt dᵢ** ∈ {1 … 9} (× ¥10,000 — "one day, ten thousand yen": 1 = one day of Grace).
- **Your own pawn ticket 質札 is smudged by the rain**: it shows two readings {dᵢ, fᵢ} in random order. The decoy fᵢ is a
  digit that a smeared brush stroke turns dᵢ into: 1↔7, 1↔4, 2↔7, 2↔3, 3↔8, 3↔5, 4↔9, 5↔6, 6↔8.
  **You never know your own debt for certain from your ticket alone.**
- **Guarantor copies 保証人控**: a random derangement σ (nobody guarantees themselves). You hold the copy of exactly one
  other participant — your **ward** — and see their **exact** debt *and* their two smudged readings (so you know whether a lie
  would be believable). Exactly one person holds your copy. **Nobody is told who holds theirs.**
- **The ledger total 締め高 T = Σ dᵢ.** Variant *Open ledger* shows T on the vault's counter from the start;
  *Closed ledger* hides it until the vault opens (§4).

### 2.3 Information you get, and how
| Info | Who sees it | Channel |
|---|---|---|
| Your two readings, your ward's name + exact debt + readings, (T if Open) | you only | targeted server→client RPC at the deal, re-sent on Interest |
| Evidence content | whoever examines it | targeted RPC; anyone may **pin** it (then everyone sees the true text) |
| Claims and quick-chat | everyone | server-relayed broadcast, logged on the board |
| Who has written / rung the bell | everyone | public bitmask (values never) |
| The written values | nobody until the vault opens | server only; only the **sum** rolls on the counter |
| Everything (true debts, wards, entries, transfers) | everyone | revealed by the settlement sheet when the vault opens, or when the books close |

### 2.4 Round structure
1. **Intro** (≈ 20 s): fade in, the Clerk's speech, your ticket and guarantor copy slide in privately.
2. **Inquiry 調べ** (timer, §2.8): move, talk (quick-chat §3), examine evidence (§2.6), interrogate NPCs, and write in the ledger
   at the desk at any time. You may rewrite your line as often as you like until the reckoning.
3. **Closing**: when every living human has written a line **and** rung the desk bell 呼び鈴, a 5-second countdown starts
   (anyone un-ringing the bell cancels it). Otherwise the reckoning starts when the timer runs out.
4. **Reckoning 締め**: lights dim; the counter's drums roll as the lines are added one by one in a shuffled, anonymous order.
   Blank lines count 0. Dead / collected participants' lines are filled with their true debt ("the dead pay in full").
   - **S = T → the vault opens** → settlement (§2.5) → **CLEAR**.
   - **S ≠ T → Collection 取り立て**: the lamp shows 多い *over* or 足りない *short*; the lights die for 3 s; the participant(s)
     whose line is **furthest from their true debt** are collected (ties: all of them). A human who is alive goes **down**
     (normal revive-once rules; a second down is death); a human who is already down dies; an NPC is taken (gone for good).
     Then the next round begins.
5. **Three reckonings.** If the third also fails, the Clerk closes the books: everyone still in the room is collected (killed)
   → **FAIL**. The trial also fails if every human is dead.

### 2.5 Settlement 精算 (only when the vault opens)
Because the sum is exact, the total written *over* equals the total written *under*.
- Every **over-declarer** (line − debt = kₒ > 0) takes **min(kₒ, 3)** days of Grace (cap = the trial's rank).
- It is paid by the **under-declarers**, in proportion to how far under each wrote (largest-remainder rounding, deterministic).
- A paying human never drops below 1 day (the house leaves you one night); the taker is still paid in full.
- Then everyone alive gets the normal clear reward (+3 Grace, the Seal).
- Honest mistakes count too: if someone guessed high and someone else guessed low by the same amount, the house still pays.

### 2.6 Evidence 証拠
Physical paperwork scattered around the room. Examining takes a short hold; the card opens privately; **Pin 掲示** puts the true
text on the public board. Every item is readable by anyone, any number of times: lying *about* evidence only buys time.

| Kind | Example (JP / EN) | Found at |
|---|---|---|
| Parity 控え | 「ミオ様　ご融資額は偶数」 Mio's loan is an even number. | ticket stubs in deposit boxes, calendar |
| Bound 帳簿の切れ端 | 「レン様　五万円以上」 Ren owes at least ¥50,000. | ledger shelf, drawer, boxes |
| Compare 督促状 | 「カイト様はサキ様より多くお借りです」 Kaito owes more than Saki. | receipt spike, phone memo |
| Pair sum 算盤 | 算盤に二人分の借りが残っている: 千早 ＋ ミオ ＝ 11 | the abacus, waste-paper bin |
| Exact 二重鍵の箱 | the double-lock box holds one carbon copy: 「宗一様　八万円」 | double-lock box: two players hold it together (solo: one long hold) |
| Total (Closed only) | 「本日の締め高は二十万円を超える」 Tonight's total is over ¥200,000. | the counter's service hatch |

Generation (server, `LedgerRules.GenerateEvidence`): for every participant at least one *resolver* that separates their two
readings (on its own, or together with one other exact value), plus P − 1 cross items, plus the double-lock exact copy
(+2 in Closed). 2P + 1 … 2P + 3 items. Unused safe-deposit boxes are empty; **1–2 are snap-trapped** (opening one downs you).
A trapped box shows its tell in the prompt: *fresh scratches round the lock* 「鍵穴のまわりに新しい傷」.

### 2.7 Deception and verification — why it works
- The **only** lie that pays is a **balanced** one: tell your ward the lower of their two readings, and write your own line
  that much higher. The sum stays exact, the vault opens, you take the difference from your ward.
- Defences: (1) your ward can check evidence about themselves; (2) in an Open ledger, the board shows the sum of everyone's
  public debt claims — a lie of k makes it k short of T (unless a second conspirator covers it); (3) two people both claiming
  to hold your copy means one is lying; (4) a liar whose ward writes the truth makes the reckoning fail, and **the liar is
  the one furthest off → collected first**.
- Unbalanced lies or griefing kill the reckoning — and the collector always takes the worst line first, so a griefer dies
  after two failures and their line is then filled with the truth.
- Coalitions (4–6 players): A lies to their ward, A's own guarantor B vouches for A's inflated number; A and B split nothing
  — the house pays A alone. Whether B trusts A to share afterwards is up to the table.

### 2.8 Timers
| | P = 3 | P = 4 | P = 5 | P = 6 |
|---|---|---|---|---|
| Inquiry, round 1 | 4:30 | 5:00 | 5:30 | 6:00 |
| Round 2 / round 3 | 2:30 / 1:40 | same | same | same |
| Expected run | clean 6–8 min · one failure 9–12 min · worst case ≈ 15 min |

(`LedgerConfig` holds every number. The test/dev switch `-hh-ledger-fast` shortens all timers.)

## 3. Talking without voice: quick-chat
The 話す / TALK button (and tapping an NPC) opens a composer. Every line is spoken as a subtitle with the speaker's name
and logged on the board 伝言板. Numbers use a two-rod abacus dial.

| Phrase | JP | EN |
|---|---|---|
| Debt claim | {X}さんの借りは{n}万円です | {X} owes ¥{n}0,000. |
| My readings | 私の札は{a}万か{b}万です | My ticket reads ¥{a}0,000 or ¥{b}0,000. |
| I hold a copy | {X}さんの控えを持っています | I hold {X}'s copy. |
| Who has mine? | 私の控えを持っているのは誰？ | Who holds my copy? |
| Total guess (Closed) | 締め高は{n}万円だと思う | I think the total is ¥{n}0,000. |
| Trust / Accuse | {X}さんを信じます / {X}さんは嘘をついている | I trust {X}. / {X} is lying. |
| Utility | 証拠を確かめよう · 待って、まだ締めないで · 締めよう · はい · いいえ | Let's check the evidence · Wait, don't close yet · Let's close the books · Yes · No |

The **board** (wall chalkboard + HUD panel) shows, per participant: the latest debt claims made *about* them (by whom;
conflicts in red), their own readings claim, written ✓, bell 鈴, state; pinned evidence; and in an Open ledger the
running **Σ of claims** against T.

## 4. Variants (seeded, one roll per run)
| Variant | Rule | Roll |
|---|---|---|
| **表帳 Open ledger** | T is shown on the counter from the start. | 60 % |
| **裏帳 Closed ledger** | T is hidden; +2 evidence including one *total* clue; the counter shows ？？ until the vault opens. | 40 % |
| + **贋作 Forgery** | One cross item is forged (a false statement; its seal stamp is subtly wrong — the 宵 seal has a broken rim). The magnifier on the desk can authenticate one pinned item per round, publicly. Forged items are never anyone's only resolver. | 30 % |
| + **利息 Interest** | Every failed reckoning adds ¥10,000 to every remaining debt (tickets, copies, T re-sent). Evidence states the *principal* 元金. Round 1 is 45 s shorter. | 25 % of runs without Forgery (≈ 17.5 % overall) |

**Solo** (1 human + 3 NPCs) and **duo** (2 + 1 NPC) use the same rules; the NPC liar (§5) supplies the betrayal.

## 5. NPC ledger-holders (solo / duo)
Four original characters (one to three appear), voiced as Japanese subtitles with English below:
千早 Chihaya (30s, sharp, ex-bank teller) · 宗一 Sōichi (70s, retired clock-repairer, gentle) · 武 Takeru (20s, delivery
rider, blunt) · 日和 Hiyori (19, student, frightened).
- **Liar roll**: solo 70 %, duo 50 % — one NPC whose ward's true debt is the *higher* reading becomes the liar; it tells its
  ward the lower reading and writes its own line higher by the same amount. Otherwise all NPCs are honest.
- In the first minute each NPC states (subtitles + board) the copy it holds and its ward's debt. Honest NPCs tell the truth.
- An NPC believes, in order: pinned evidence about itself → the claim about it from the participant it trusts most → a guess.
- **Ask** (tap an NPC): "Whose copy do you hold?" / "What does your ticket say?" — answers are spoken.
- **Accuse** 嘘だ: if pinned evidence contradicts the NPC's claim, a liar confesses and corrects (its ward fixes its line);
  an honest NPC is offended and trusts the accuser less. Without proof, nobody confesses.
- A human can lie *to* an NPC ward exactly like to a human: the NPC writes what it believes. The settlement shows it, and the
  NPC reacts (「……あんただったのか」 "…So it was you.").
- NPC lines are written automatically at the reckoning; NPCs ring the bell after the first minute.

## 6. Clarity
- The private **papers panel** (top left under Grace) always shows: your ticket (3 か 8 ?), your ward and their debt,
  T (Open), the round and how many reckonings are left.
- Desk dial: two soroban rods (tens and ones) and a brass number wheel; the current written line is shown; 記入 Write.
- Objective line: 「台帳に自分の借りを書き、呼び鈴を鳴らせ」 Write your own debt in the ledger, then ring the bell.
- The counter is physical (three drums, mechanical clicks) and mirrored big on the HUD during the reckoning.
- Settlement sheet: every line (true / written / difference) and every transfer (「レン → カイト　2日」), then the normal result card.

## 7. Server authority and secrecy (implementation contract)
- The full deal lives only in the server's `LedgerTrial` instance (`LedgerRules.Deal`). **No secret is ever placed in a
  NetworkVariable** (those replicate to every client). Secrets go out only through `[Rpc(SendTo.SpecifiedInParams)]` to the
  one client entitled to them; the client stores them in `LedgerClient` (its own copy, also on the host).
- The host's UI reads only `LedgerClient`, never the server deal, so a host sees exactly what a client sees.
  Limitation: the host process *has* the deal in memory (listen-server NGO); a modified host could cheat. Acceptable for
  friends-only co-op; a dedicated server would remove it.
- Written lines go client→server only; the server publishes a written/bell bitmask and, at the reckoning, the sum.
- Every client request is validated on the server: sender is a living participant, in reach of the object, right phase,
  value range. Logs: the server logs the deal under `[HH][ledger] deal` (server only), clients log only what they received —
  the automated test greps client logs to prove no foreign secret arrived.

## 8. Room and markers (`Scenes/Ledger.unity`, built by `LedgerBuilder.BuildAll()`)
10 m × 7 m × 3.2 m. Vault door on the back wall (counter above it), deposit-box wall on the left, frosted windows and
shelves of pawned goods on the right, ledger desk in the middle, shōji + tatami nook front right (NPCs), entrance and
chalkboard front left.
Markers: `PlayerSpawns/SP_0..5`, `Ledger/Desk`, `Ledger/Bell`, `Ledger/Board`, `Ledger/Loupe`, `Ledger/Evidence/EV_*`,
`Ledger/Boxes/BX_00..11` (+ `BX_Double`), `Ledger/NPC_0..3`, `Ledger/Vault` (door, wheel, drums, lamps). No player, no camera.

## 9. Tests
- `LedgerRules` unit suite (pure C#, also runs outside Unity): deal invariants, evidence truth/resolvability, reckoning
  branches (exact / over / short / blanks / dead lines), collection ties, settlement caps and conservation, interest,
  forgery, NPC belief/confession, seeded determinism.
- `tools/ledger_smoke.py`: headless host + 2 clients with scripted bots — `clear` (all honest), `liar` (balanced lie pays:
  transfers), `caught` (the ward checks evidence → reckoning fails → liar collected → round 2 clears), `fail` (three bad
  reckonings → FAIL), `solo` (1 human + NPCs, NPC liar caught with pinned evidence).
