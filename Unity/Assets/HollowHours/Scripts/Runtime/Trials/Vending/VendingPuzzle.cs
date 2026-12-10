// Hollow Hours — VENDING (Glass II) puzzle model, seeded generator and solver. docs/trials/VENDING.md §3–§5.
// Pure C# (no UnityEngine): every peer regenerates the identical puzzle from (seed, players, variant), and the
// generator can be unit-tested outside Unity (tools/vending_puzzle_test.py) and inside it (VendingPuzzleTests).
using System;
using System.Collections.Generic;
using System.Text;

namespace HollowHours.Trials.Vending
{
    public enum VColour : byte { Red = 0, Blue = 1, White = 2, Black = 3, Yellow = 4, Green = 5, Orange = 6, Purple = 7, Silver = 8 }
    public enum VType : byte { Tea = 0, Coffee = 1, Soda = 2, Juice = 3, Soup = 4, Water = 5, Energy = 6 }
    public enum VRow : byte { A = 0, B = 1, C = 2 }
    [Flags] public enum VVariant : byte { None = 0, Blackout = 1, ShortChange = 2, BackLabel = 4 }

    /// <summary>Clue condition kinds. M* = about the machine, the rest about the drink. *As / *Is = refers to an earlier can (the twist).</summary>
    public enum PredKind : byte
    {
        MColour, MNumber, MEmblem, MRow, MParity,
        Kanji, CanColour, Type, Temp, Price, Pos,
        SameKanjiAs, SameCanColourAs, SamePriceAs, SameTempAs, SamePosAs, MColourIsCan, MNumberIsStamp,
    }

    public struct Pred : IEquatable<Pred>
    {
        public PredKind Kind; public int Arg;
        public Pred(PredKind k, int a) { Kind = k; Arg = a; }
        public bool IsCrossRef => Kind >= PredKind.SameKanjiAs;
        public bool IsMachine => Kind <= PredKind.MParity || Kind == PredKind.MColourIsCan || Kind == PredKind.MNumberIsStamp;
        public bool Equals(Pred o) => Kind == o.Kind && Arg == o.Arg;
        public override bool Equals(object o) => o is Pred p && Equals(p);
        public override int GetHashCode() => ((int)Kind << 8) ^ Arg;
        public override string ToString() => $"{Kind}({Arg})";
    }

    public sealed class Product
    {
        public int Id; public string Kanji, Gloss, NameJP, NameEN; public VType Type; public VColour Colour; public bool CanHot, CanCold;
    }

    public sealed class MachineDef
    {
        public int Index; public VColour Colour; public VRow Row; public string BrandJP, BrandEN, Emblem, EmblemEN;
    }

    public sealed class Slot
    {
        public int Index, Machine, Pos; public Product Product; public bool Hot; public int Price; // price in ¥100 coins
    }

    public sealed class Step
    {
        public int Target; public Pred[] Clue; public int Stamp; // Stamp = digit on the bottom of the can bought at this step
    }

    /// <summary>A fully generated run. Steps[t].Clue leads to Steps[t].Target; the starter cans carry Steps[0].Clue (split into fragments),
    /// the can bought at step t carries Steps[t+1].Clue.</summary>
    public sealed class Puzzle
    {
        public int Seed, Players; public VVariant Variant;
        public int[] MachineNumber = new int[9];          // machine index -> plate number 1..9
        public Slot[] Slots = new Slot[VendingCatalog.SlotCount];
        public Step[] Steps;
        public Pred[][] StarterFragments;                  // fragment f -> conditions printed on starter can f
        public int[] StarterStamps;
        public int CoinsStart, SolutionCost;
        public int HiddenCoinMask;                         // machines with a forgotten ¥100 coin in the coin return
        public int Attempts;
        public int N => Steps.Length;
        public Slot Target(int step) => Slots[Steps[step].Target];
        public MachineDef Machine(int m) => VendingCatalog.Machines[m];
        public int MachineOfNumber(int number) { for (int m = 0; m < 9; m++) if (MachineNumber[m] == number) return m; return -1; }
        /// <summary>Fragment index printed on the starter can of the player in join slot <paramref name="slot"/>.</summary>
        public int StarterFragmentFor(int slot) => StarterFragments.Length == 0 ? 0 : slot % StarterFragments.Length;
        public int HiddenCoins { get { int n = 0; for (int m = 0; m < 9; m++) if ((HiddenCoinMask & (1 << m)) != 0) n++; return n; } }

        // ------------------------------------------------------------------ evaluation
        /// <summary>Does slot s satisfy p? <paramref name="canLimit"/> = cans bought so far (cross refs to later cans are false).</summary>
        public bool Match(Pred p, int s, int canLimit)
        {
            var sl = Slots[s]; var md = VendingCatalog.Machines[sl.Machine];
            switch (p.Kind)
            {
                case PredKind.MColour: return (int)md.Colour == p.Arg;
                case PredKind.MNumber: return MachineNumber[sl.Machine] == p.Arg;
                case PredKind.MEmblem: return sl.Machine == p.Arg;
                case PredKind.MRow: return (int)md.Row == p.Arg;
                case PredKind.MParity: return MachineNumber[sl.Machine] % 2 == p.Arg;
                case PredKind.Kanji: return sl.Product.Id == p.Arg;
                case PredKind.CanColour: return (int)sl.Product.Colour == p.Arg;
                case PredKind.Type: return (int)sl.Product.Type == p.Arg;
                case PredKind.Temp: return (sl.Hot ? 1 : 0) == p.Arg;
                case PredKind.Price: return sl.Price == p.Arg;
                case PredKind.Pos: return sl.Pos == p.Arg;
            }
            int j = p.Arg; // can ordinal 1..N
            if (j < 1 || j > canLimit || j > Steps.Length) return false;
            var c = Slots[Steps[j - 1].Target];
            switch (p.Kind)
            {
                case PredKind.SameKanjiAs: return sl.Product.Id == c.Product.Id;
                case PredKind.SameCanColourAs: return sl.Product.Colour == c.Product.Colour;
                case PredKind.SamePriceAs: return sl.Price == c.Price;
                case PredKind.SameTempAs: return sl.Hot == c.Hot;
                case PredKind.SamePosAs: return sl.Pos == c.Pos;
                case PredKind.MColourIsCan: return (int)md.Colour == (int)c.Product.Colour;
                case PredKind.MNumberIsStamp: return MachineNumber[sl.Machine] == Steps[j - 1].Stamp;
            }
            return false;
        }

        public int Count(Pred p, int canLimit) { int n = 0; for (int s = 0; s < Slots.Length; s++) if (Match(p, s, canLimit)) n++; return n; }

        /// <summary>All slots that satisfy every condition of a clue read after <paramref name="canLimit"/> correct cans.</summary>
        public List<int> Candidates(IList<Pred> clue, int canLimit)
        {
            var r = new List<int>();
            for (int s = 0; s < Slots.Length; s++)
            {
                bool ok = true;
                for (int i = 0; i < clue.Count && ok; i++) ok = Match(clue[i], s, canLimit);
                if (ok) r.Add(s);
            }
            return r;
        }

        /// <summary>Replays the chain like a perfect player would. Returns null when every step has exactly one answer, else the problem.</summary>
        public string Validate()
        {
            if (Steps == null || Steps.Length == 0) return "no steps";
            // starter fragments must combine to the step-0 clue
            var all = new List<Pred>();
            foreach (var f in StarterFragments) all.AddRange(f);
            var c0 = Candidates(all, 0);
            if (c0.Count != 1 || c0[0] != Steps[0].Target) return $"starter fragments give {c0.Count} answers";
            if (StarterFragments.Length > 1)
                foreach (var f in StarterFragments) if (Candidates(f, 0).Count < 2) return "a single starter fragment already gives the answer";
            for (int t = 0; t < Steps.Length; t++)
            {
                var c = Candidates(Steps[t].Clue, t);
                if (c.Count != 1) return $"step {t + 1}: {c.Count} candidates";
                if (c[0] != Steps[t].Target) return $"step {t + 1}: wrong answer";
                foreach (var p in Steps[t].Clue)
                {
                    if (p.IsCrossRef && (p.Arg < 1 || p.Arg > t)) return $"step {t + 1}: refers to can {p.Arg} before it exists";
                    if (Count(p, t) < 2) return $"step {t + 1}: condition {p} alone gives the answer";
                }
                if (t > 0 && Slots[Steps[t].Target].Machine == Slots[Steps[t - 1].Target].Machine) return $"step {t + 1}: same machine twice in a row";
            }
            int cost = 0; foreach (var s in Steps) cost += Slots[s.Target].Price;
            if (cost != SolutionCost || CoinsStart < cost) return "coins";
            return null;
        }

        // ------------------------------------------------------------------ difficulty
        /// <summary>Search effort of one clue: log2 of the candidates its most selective condition leaves (≥ 1 bit = ≥ 2 places to check).</summary>
        public double Effort(int t)
        {
            int min = int.MaxValue;
            foreach (var p in Steps[t].Clue) min = Math.Min(min, Count(p, t));
            return Math.Log(Math.Max(1, min), 2);
        }
        public int CrossRefSteps { get { int n = 0; foreach (var s in Steps) foreach (var p in s.Clue) if (p.IsCrossRef) { n++; break; } return n; } }
        public int DistinctMachines { get { var h = new HashSet<int>(); foreach (var s in Steps) h.Add(Slots[s.Target].Machine); return h.Count; } }
        public int DistinctRows { get { var h = new HashSet<VRow>(); foreach (var s in Steps) h.Add(VendingCatalog.Machines[Slots[s.Target].Machine].Row); return h.Count; } }

        /// <summary>Everything that defines the run except the seed (for distinctness tests).</summary>
        public string Fingerprint()
        {
            var sb = new StringBuilder();
            foreach (var n in MachineNumber) sb.Append(n);
            foreach (var s in Slots) sb.Append(s.Product.Id).Append(s.Hot ? 'h' : 'c').Append(s.Price).Append(',');
            foreach (var st in Steps) { sb.Append(st.Target).Append(':'); foreach (var p in st.Clue) sb.Append(p).Append(' '); }
            return sb.ToString();
        }

        public string Describe()
        {
            var sb = new StringBuilder();
            sb.Append($"seed={Seed} players={Players} variant={Variant} N={N} coins={CoinsStart} cost={SolutionCost} hidden={HiddenCoins} attempts={Attempts}\n");
            for (int f = 0; f < StarterFragments.Length; f++)
                sb.Append($"  starter[{f}]: {string.Join(" + ", Array.ConvertAll(StarterFragments[f], p => VendingText.EN(this, p)))}\n");
            for (int t = 0; t < N; t++)
            {
                var s = Slots[Steps[t].Target];
                sb.Append($"  {t + 1}. machine {MachineNumber[s.Machine]} ({VendingText.ColourEN[(int)Machine(s.Machine).Colour]}) pos {s.Pos + 1} {s.Product.Kanji} ¥{s.Price * 100} {(s.Hot ? "HOT" : "COLD")} stamp {Steps[t].Stamp}"
                          + $"  <= {string.Join(" + ", Array.ConvertAll(Steps[t].Clue, p => VendingText.EN(this, p)))}  effort {Effort(t):0.0}\n");
            }
            return sb.ToString();
        }
    }

    /// <summary>Deterministic SplitMix64 (identical on Mono, IL2CPP and .NET).</summary>
    public sealed class VRng
    {
        ulong _s;
        public VRng(int seed)
        {
            // hash the seed first: a linear start (seed·γ) would make seed+1 the same stream shifted by one draw
            ulong z = (ulong)(uint)seed ^ 0x632BE59BD9B4E019UL;
            z = (z ^ (z >> 33)) * 0xFF51AFD7ED558CCDUL; z = (z ^ (z >> 33)) * 0xC4CEB9FE1A85EC53UL; _s = z ^ (z >> 33);
        }
        public ulong Next()
        {
            ulong z = (_s += 0x9E3779B97F4A7C15UL);
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL; z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
        public int Range(int min, int maxExcl) => maxExcl <= min ? min : min + (int)(Next() % (ulong)(maxExcl - min));
        public double Value() => (Next() >> 11) * (1.0 / (1UL << 53));
        public void Shuffle<T>(IList<T> a) { for (int i = a.Count - 1; i > 0; i--) { int j = Range(0, i + 1); var t = a[i]; a[i] = a[j]; a[j] = t; } }
    }

    /// <summary>The fixed world: 9 machines (placement, colour, brand, emblem) and 17 fictional drinks.</summary>
    public static class VendingCatalog
    {
        public const int MachineCount = 9, SlotsPerMachine = 4, SlotCount = 36;

        // Placement order = machine index: A1 A2 A3 (left wall), B1 B2 B3 (far wall), C1 C2 C3 (right wall), seen from the exit.
        public static readonly MachineDef[] Machines =
        {
            M(0, VColour.Red,    VRow.A, "アカツキ飲料", "Akatsuki Drinks", "鶴", "crane"),
            M(1, VColour.White,  VRow.A, "シロタエ",     "Shirotae",        "兎", "rabbit"),
            M(2, VColour.Green,  VRow.A, "ミドリ園",     "Midorien",        "葉", "leaf"),
            M(3, VColour.Black,  VRow.B, "クロガネ珈琲", "Kurogane Coffee", "烏", "crow"),
            M(4, VColour.Yellow, VRow.B, "ヒナタ",       "Hinata",          "星", "star"),
            M(5, VColour.Purple, VRow.B, "ムラサメ",     "Murasame",        "月", "moon"),
            M(6, VColour.Blue,   VRow.C, "ナミマ",       "Namima",          "波", "wave"),
            M(7, VColour.Orange, VRow.C, "ユウヒ",       "Yuhi",            "狐", "fox"),
            M(8, VColour.Silver, VRow.C, "ギンレイ",     "Ginrei",          "雪", "snow"),
        };

        public static readonly Product[] Products =
        {
            P(0,  "梅", "plum",       "梅ソーダ",       "Plum Soda",        VType.Soda,   VColour.Red,    false, true),
            P(1,  "苺", "strawberry", "いちごオレ",     "Strawberry Milk",  VType.Juice,  VColour.Red,    false, true),
            P(2,  "茶", "tea",        "緑茶 葉月",      "Hazuki Green Tea", VType.Tea,    VColour.Green,  true,  true),
            P(3,  "瓜", "melon",      "メロンソーダ",   "Melon Soda",       VType.Soda,   VColour.Green,  false, true),
            P(4,  "麦", "barley",     "麦茶",           "Barley Tea",       VType.Tea,    VColour.Yellow, true,  true),
            P(5,  "粒", "corn",       "コーンスープ",   "Corn Soup",        VType.Soup,   VColour.Yellow, true,  false),
            P(6,  "柚", "yuzu",       "ゆずスカッシュ", "Yuzu Squash",      VType.Soda,   VColour.Yellow, false, true),
            P(7,  "柑", "mikan",      "みかん100",      "Mikan 100%",       VType.Juice,  VColour.Orange, false, true),
            P(8,  "焙", "roast",      "ほうじ茶",       "Hojicha",          VType.Tea,    VColour.Orange, true,  true),
            P(9,  "炭", "charcoal",   "炭焼ブラック",   "Charcoal Black",   VType.Coffee, VColour.Black,  true,  true),
            P(10, "雷", "thunder",    "イナズマ",       "Inazuma Energy",   VType.Energy, VColour.Black,  false, true),
            P(11, "乳", "milk",       "カフェオレ",     "Cafe au Lait",     VType.Coffee, VColour.White,  true,  true),
            P(12, "花", "jasmine",    "ジャスミン茶",   "Jasmine Tea",      VType.Tea,    VColour.White,  true,  true),
            P(13, "水", "water",      "天然水",         "Spring Water",     VType.Water,  VColour.Blue,   false, true),
            P(14, "泡", "bubbles",    "強炭酸水",       "Sparkling Water",  VType.Soda,   VColour.Blue,   false, true),
            P(15, "餡", "red bean",   "おしるこ",       "Oshiruko",         VType.Soup,   VColour.Purple, true,  false),
            P(16, "葡", "grape",      "巨峰スカッシュ", "Kyoho Grape",      VType.Juice,  VColour.Purple, false, true),
        };

        static MachineDef M(int i, VColour c, VRow r, string bj, string be, string e, string ee) =>
            new MachineDef { Index = i, Colour = c, Row = r, BrandJP = bj, BrandEN = be, Emblem = e, EmblemEN = ee };
        static Product P(int id, string k, string g, string nj, string ne, VType t, VColour c, bool hot, bool cold) =>
            new Product { Id = id, Kanji = k, Gloss = g, NameJP = nj, NameEN = ne, Type = t, Colour = c, CanHot = hot, CanCold = cold };

        /// <summary>Cans to buy: solo 4, 2–4 players 5, 5–6 players 6.</summary>
        public static int StepsFor(int players) => players <= 1 ? 4 : players <= 4 ? 5 : 6;
        /// <summary>Spare coins beyond the exact solution cost.</summary>
        public static int SlackFor(int players, VVariant v) => (v & VVariant.ShortChange) != 0 ? 0 : (players <= 2 ? 2 : 3);
        public static int HiddenCoinsFor(VVariant v) => (v & VVariant.ShortChange) != 0 ? 4 : 2;
        /// <summary>Starter cans carry the first clue split into this many fragments (one per player, wrapping).</summary>
        public static int FragmentsFor(int players) => players <= 1 ? 1 : players == 2 ? 2 : 3;
    }

    /// <summary>Seeded generator. Deterministic: same (seed, players, variant) → same puzzle on every peer.</summary>
    public static class VendingGenerator
    {
        public static Puzzle Generate(int seed, int players, VVariant variant = VVariant.None)
        {
            players = Math.Max(1, Math.Min(6, players));
            var rng = new VRng(seed ^ (players * 7919) ^ ((int)variant * 104729));
            for (int attempt = 1; attempt <= 400; attempt++)
            {
                var pz = TryGenerate(rng, seed, players, variant);
                if (pz == null) continue;
                pz.Attempts = attempt;
                if (pz.Validate() == null) return pz;
            }
            throw new InvalidOperationException($"VendingGenerator: no valid puzzle for seed {seed}");
        }

        static Puzzle TryGenerate(VRng rng, int seed, int players, VVariant variant)
        {
            var pz = new Puzzle { Seed = seed, Players = players, Variant = variant };
            // plate numbers: a random permutation (the Wardens renumbered the machines)
            var nums = new List<int> { 1, 2, 3, 4, 5, 6, 7, 8, 9 }; rng.Shuffle(nums);
            for (int m = 0; m < 9; m++) pz.MachineNumber[m] = nums[m];
            // stock: 4 distinct drinks per machine, no drink more than 3 times in the room
            var used = new int[VendingCatalog.Products.Length];
            for (int m = 0; m < 9; m++)
            {
                var pool = new List<Product>();
                foreach (var p in VendingCatalog.Products) if (used[p.Id] < 3) pool.Add(p);
                rng.Shuffle(pool);
                // prefer drinks seen least so far, so the room stays varied
                pool.Sort((a, b) => used[a.Id].CompareTo(used[b.Id]));
                var pick = pool.GetRange(0, Math.Min(7, pool.Count)); rng.Shuffle(pick);
                for (int k = 0; k < 4; k++)
                {
                    var pr = pick[k]; used[pr.Id]++;
                    bool hot = pr.CanHot && (!pr.CanCold || rng.Value() < 0.5);
                    double r = rng.Value();
                    int price = r < 0.4 ? 1 : r < 0.82 ? 2 : 3;
                    if (pr.Type == VType.Water && price == 3) price = 1;
                    pz.Slots[m * 4 + k] = new Slot { Index = m * 4 + k, Machine = m, Pos = k, Product = pr, Hot = hot, Price = price };
                }
            }
            // solution: N different machines, never the same machine twice, at least two walls
            int n = VendingCatalog.StepsFor(players);
            var machines = new List<int> { 0, 1, 2, 3, 4, 5, 6, 7, 8 }; rng.Shuffle(machines);
            var steps = new Step[n];
            var rows = new HashSet<VRow>();
            for (int t = 0; t < n; t++)
            {
                int m = machines[t];
                rows.Add(VendingCatalog.Machines[m].Row);
                steps[t] = new Step { Target = m * 4 + rng.Range(0, 4), Stamp = rng.Range(1, 10) };
            }
            if (rows.Count < Math.Min(3, n - 1)) return null;
            pz.Steps = steps;
            var stampLocked = new bool[n + 1];

            bool hard = (variant & VVariant.BackLabel) != 0;
            int crossWanted = Math.Max(1, (n - 1) / 2 + (hard ? 1 : 0));
            int crossSoFar = 0;
            for (int t = 0; t < n; t++)
            {
                int stepsLeft = n - t;
                bool needCross = t >= 1 && crossWanted - crossSoFar >= stepsLeft;
                bool preferCross = t >= 1 && (needCross || rng.Value() < 0.55);
                bool finalCircle = t == n - 1 && n >= 4;
                int size = t == 0 ? (VendingCatalog.FragmentsFor(players) >= 3 ? 3 : 2) : (hard && t >= 2 ? 3 : 2);
                var clue = PickClue(pz, rng, t, size, preferCross, needCross, finalCircle, stampLocked, t > 0 ? steps[t - 1].Clue : null);
                if (finalCircle && size == 2 && (clue == null || !Array.Exists(clue, p => p.IsCrossRef && p.Arg == 1)))
                {
                    // the room gives no 2-part way back to can 1: a 3-part last clue closes the circle instead
                    var three = PickClue(pz, rng, t, 3, preferCross, needCross, true, stampLocked, steps[t - 1].Clue);
                    if (three != null && Array.Exists(three, p => p.IsCrossRef && p.Arg == 1)) clue = three;
                }
                if (clue == null) return null;
                foreach (var p in clue)
                    if (p.Kind == PredKind.MNumberIsStamp) { steps[p.Arg - 1].Stamp = pz.MachineNumber[pz.Slots[steps[t].Target].Machine]; stampLocked[p.Arg] = true; }
                steps[t].Clue = clue;
                bool cross = false; foreach (var p in clue) cross |= p.IsCrossRef;
                if (cross) crossSoFar++;
            }
            if (n >= 3 && crossSoFar < 1) return null;

            // starter fragments: one condition per fragment (solo: all on one can)
            int frags = VendingCatalog.FragmentsFor(players);
            var c0 = steps[0].Clue;
            if (frags == 1) pz.StarterFragments = new[] { c0 };
            else
            {
                pz.StarterFragments = new Pred[c0.Length][];
                for (int i = 0; i < c0.Length; i++) pz.StarterFragments[i] = new[] { c0[i] };
            }
            pz.StarterStamps = new int[pz.StarterFragments.Length];
            for (int i = 0; i < pz.StarterStamps.Length; i++) pz.StarterStamps[i] = rng.Range(1, 10);

            int cost = 0; foreach (var s in steps) cost += pz.Slots[s.Target].Price;
            pz.SolutionCost = cost;
            pz.CoinsStart = cost + VendingCatalog.SlackFor(players, variant);
            var hm = new List<int> { 0, 1, 2, 3, 4, 5, 6, 7, 8 }; rng.Shuffle(hm);
            for (int i = 0; i < VendingCatalog.HiddenCoinsFor(variant); i++) pz.HiddenCoinMask |= 1 << hm[i];
            return pz;
        }

        static List<Pred> TruePreds(Puzzle pz, int t, bool[] stampLocked)
        {
            var s = pz.Slots[pz.Steps[t].Target];
            var md = VendingCatalog.Machines[s.Machine];
            var r = new List<Pred>
            {
                new Pred(PredKind.MColour, (int)md.Colour), new Pred(PredKind.MNumber, pz.MachineNumber[s.Machine]),
                new Pred(PredKind.MEmblem, s.Machine), new Pred(PredKind.MRow, (int)md.Row),
                new Pred(PredKind.MParity, pz.MachineNumber[s.Machine] % 2),
                new Pred(PredKind.Kanji, s.Product.Id), new Pred(PredKind.CanColour, (int)s.Product.Colour),
                new Pred(PredKind.Type, (int)s.Product.Type), new Pred(PredKind.Temp, s.Hot ? 1 : 0),
                new Pred(PredKind.Price, s.Price), new Pred(PredKind.Pos, s.Pos),
            };
            for (int j = 1; j <= t; j++)
            {
                foreach (var k in new[] { PredKind.SameKanjiAs, PredKind.SameCanColourAs, PredKind.SamePriceAs, PredKind.SameTempAs, PredKind.SamePosAs, PredKind.MColourIsCan })
                {
                    var p = new Pred(k, j);
                    if (pz.Match(p, s.Index, t)) r.Add(p);
                }
                // the stamp on can j can be chosen to point here (once per can)
                if (!stampLocked[j]) r.Add(new Pred(PredKind.MNumberIsStamp, j));
                else if (pz.Steps[j - 1].Stamp == pz.MachineNumber[s.Machine]) r.Add(new Pred(PredKind.MNumberIsStamp, j));
            }
            return r;
        }

        /// <summary>Count of slots matching p, treating an unlocked stamp predicate as pointing at the target's machine.</summary>
        static int CountFor(Puzzle pz, Pred p, int t, bool[] stampLocked, out List<int> set)
        {
            set = new List<int>();
            if (p.Kind == PredKind.MNumberIsStamp && !stampLocked[p.Arg])
            {
                int m = pz.Slots[pz.Steps[t].Target].Machine;
                for (int k = 0; k < 4; k++) set.Add(m * 4 + k);
                return 4;
            }
            for (int s = 0; s < pz.Slots.Length; s++) if (pz.Match(p, s, t)) set.Add(s);
            return set.Count;
        }

        static bool Unique(Pred p) => p.Kind == PredKind.MColour || p.Kind == PredKind.MNumber || p.Kind == PredKind.MEmblem
                                      || p.Kind == PredKind.MColourIsCan || p.Kind == PredKind.MNumberIsStamp;

        static Pred[] PickClue(Puzzle pz, VRng rng, int t, int size, bool preferCross, bool needCross, bool finalCircle, bool[] stampLocked, Pred[] prev)
        {
            var preds = TruePreds(pz, t, stampLocked);
            int target = pz.Steps[t].Target;
            var sets = new List<List<int>>(); var counts = new List<int>();
            var keep = new List<Pred>();
            foreach (var p in preds)
            {
                int c = CountFor(pz, p, t, stampLocked, out var set);
                if (c < 2) continue;                 // a condition that alone gives the answer is too easy
                if (t == 0 && p.IsCrossRef) continue;
                keep.Add(p); sets.Add(set); counts.Add(c);
            }
            var prevKinds = new HashSet<PredKind>(); if (prev != null) foreach (var p in prev) prevKinds.Add(p.Kind);

            var options = new List<(Pred[] clue, double w)>();
            int k = keep.Count;
            void Consider(int[] idx)
            {
                // intersection must be exactly the target
                var inter = new HashSet<int>(sets[idx[0]]);
                for (int i = 1; i < idx.Length; i++) inter.IntersectWith(sets[idx[i]]);
                if (inter.Count != 1 || !inter.Contains(target)) return;
                // for 3-part clues every pair must still leave ≥ 2 answers (all parts matter) — unless it is the starter (fragments)
                if (idx.Length == 3)
                    for (int a = 0; a < 3; a++)
                        for (int b = a + 1; b < 3; b++)
                        {
                            var pair = new HashSet<int>(sets[idx[a]]); pair.IntersectWith(sets[idx[b]]);
                            if (pair.Count < 2) return;
                        }
                int uniques = 0, machine = 0, cross = 0, minC = int.MaxValue; bool circle = false, posWithUnique = false, repeat = false;
                var kinds = new HashSet<PredKind>(); var crossCans = new HashSet<int>();
                foreach (var i in idx)
                {
                    var p = keep[i];
                    if (!kinds.Add(p.Kind)) return;              // never two conditions of the same kind
                    if (Unique(p)) uniques++;
                    if (p.IsMachine) machine++;
                    if (p.IsCrossRef) { cross++; crossCans.Add(p.Arg); if (p.Arg == 1) circle = true; }
                    if (prevKinds.Contains(p.Kind)) repeat = true;
                    minC = Math.Min(minC, counts[i]);
                }
                if (uniques > 1) return;
                foreach (var i in idx) if (keep[i].Kind == PredKind.Pos && uniques == 1) posWithUnique = true;
                if (needCross && cross == 0) return;
                if (finalCircle && !circle && t >= 1) { /* allowed, but weighted down below */ }
                if (minC > 12) return;                          // too vague to search on a phone in time
                if (t == 0 && machine == 0 && idx.Length == 2) return; // the first clue names something about a machine
                double w = 1.0;
                w *= minC >= 2 && minC <= 6 ? 1.6 : 0.8;        // a little search, not a lot
                if (cross > 0 && preferCross) w *= 3.0;
                if (cross > 1) w *= 0.5;
                if (finalCircle && circle) w *= 6.0;
                if (posWithUnique) w *= 0.25;                    // "machine X, 2nd from left" is plain addressing
                if (repeat) w *= 0.4;
                if (uniques == 1 && cross == 0) w *= 0.7;
                options.Add((idx.Length == 2 ? new[] { keep[idx[0]], keep[idx[1]] } : new[] { keep[idx[0]], keep[idx[1]], keep[idx[2]] }, w));
            }
            for (int a = 0; a < k; a++)
                for (int b = a + 1; b < k; b++)
                {
                    if (size == 2) Consider(new[] { a, b });
                    else for (int c = b + 1; c < k; c++) Consider(new[] { a, b, c });
                }
            if (options.Count == 0) return null;
            if (finalCircle)
            {
                // the last clue closes the circle back to can 1 whenever the room allows it
                var circ = options.FindAll(o => Array.Exists(o.clue, p => p.IsCrossRef && p.Arg == 1));
                if (circ.Count > 0) options = circ;
            }
            double total = 0; foreach (var o in options) total += o.w;
            double r = rng.Value() * total;
            foreach (var o in options) { r -= o.w; if (r <= 0) return Shuffle(rng, o.clue); }
            return Shuffle(rng, options[options.Count - 1].clue);
        }

        static Pred[] Shuffle(VRng rng, Pred[] c)
        {
            // machine condition first reads best ("the red machine — the HOT one")
            Array.Sort(c, (a, b) => (b.IsMachine ? 1 : 0).CompareTo(a.IsMachine ? 1 : 0));
            return c;
        }
    }

    /// <summary>Printed text for clue conditions (Japanese line + English line).</summary>
    public static class VendingText
    {
        public static readonly string[] ColourJP = { "赤い", "青い", "白い", "黒い", "黄色い", "緑の", "オレンジの", "紫の", "銀色の" };
        public static readonly string[] ColourWordJP = { "赤", "青", "白", "黒", "黄", "緑", "オレンジ", "紫", "銀" };
        public static readonly string[] ColourEN = { "red", "blue", "white", "black", "yellow", "green", "orange", "purple", "silver" };
        public static readonly string[] TypeJP = { "お茶", "コーヒー", "炭酸", "ジュース", "スープ", "水", "エナジー" };
        public static readonly string[] TypeEN = { "tea", "coffee", "soda", "juice", "soup", "water", "energy drink" };
        public static readonly string[] RowJP = { "A列", "B列", "C列" };
        static readonly string[] Ord = { "", "1st", "2nd", "3rd", "4th" };
        static string A(string w) => "aeiou".IndexOf(w[0]) >= 0 ? "an" : "a";

        public static string JP(Puzzle pz, Pred p)
        {
            switch (p.Kind)
            {
                case PredKind.MColour: return $"{ColourJP[p.Arg]}自販機";
                case PredKind.MNumber: return $"{p.Arg}番の自販機";
                case PredKind.MEmblem: return $"「{VendingCatalog.Machines[p.Arg].Emblem}」のマークの自販機";
                case PredKind.MRow: return $"{RowJP[p.Arg]}の自販機";
                case PredKind.MParity: return p.Arg == 1 ? "奇数番の自販機" : "偶数番の自販機";
                case PredKind.Kanji: return $"「{VendingCatalog.Products[p.Arg].Kanji}」の字の缶";
                case PredKind.CanColour: return $"{ColourJP[p.Arg]}缶";
                case PredKind.Type: return $"{TypeJP[p.Arg]}の缶";
                case PredKind.Temp: return p.Arg == 1 ? "あったか〜い" : "つめた〜い";
                case PredKind.Price: return $"{p.Arg * 100}円";
                case PredKind.Pos: return $"左から{p.Arg + 1}番目";
                case PredKind.SameKanjiAs: return $"{p.Arg}本目と同じ字";
                case PredKind.SameCanColourAs: return $"{p.Arg}本目と同じ色の缶";
                case PredKind.SamePriceAs: return $"{p.Arg}本目と同じ値段";
                case PredKind.SameTempAs: return $"{p.Arg}本目と同じ温度";
                case PredKind.SamePosAs: return $"{p.Arg}本目と同じ位置";
                case PredKind.MColourIsCan: return $"{p.Arg}本目の缶と同じ色の自販機";
                case PredKind.MNumberIsStamp: return $"{p.Arg}本目の缶の底の番号の自販機";
            }
            return "";
        }

        public static string EN(Puzzle pz, Pred p)
        {
            switch (p.Kind)
            {
                case PredKind.MColour: return $"the {ColourEN[p.Arg]} machine";
                case PredKind.MNumber: return $"machine No. {p.Arg}";
                case PredKind.MEmblem: return $"the machine with the {VendingCatalog.Machines[p.Arg].Emblem} ({VendingCatalog.Machines[p.Arg].EmblemEN}) mark";
                case PredKind.MRow: return $"a machine in row {(char)('A' + p.Arg)}";
                case PredKind.MParity: return p.Arg == 1 ? "an odd-numbered machine" : "an even-numbered machine";
                case PredKind.Kanji: return $"the can marked {VendingCatalog.Products[p.Arg].Kanji} ({VendingCatalog.Products[p.Arg].Gloss})";
                case PredKind.CanColour: return $"{A(ColourEN[p.Arg])} {ColourEN[p.Arg]} can";
                case PredKind.Type: return $"{A(TypeEN[p.Arg])} {TypeEN[p.Arg]} can";
                case PredKind.Temp: return p.Arg == 1 ? "HOT (red tag)" : "COLD (blue tag)";
                case PredKind.Price: return $"costs ¥{p.Arg * 100}";
                case PredKind.Pos: return $"{Ord[p.Arg + 1]} from the left";
                case PredKind.SameKanjiAs: return $"same character as can {p.Arg}";
                case PredKind.SameCanColourAs: return $"a can the same colour as can {p.Arg}";
                case PredKind.SamePriceAs: return $"same price as can {p.Arg}";
                case PredKind.SameTempAs: return $"same temperature as can {p.Arg}";
                case PredKind.SamePosAs: return $"same position as can {p.Arg}";
                case PredKind.MColourIsCan: return $"the machine the colour of can {p.Arg}";
                case PredKind.MNumberIsStamp: return $"the machine numbered on the bottom of can {p.Arg}";
            }
            return "";
        }
    }
}
