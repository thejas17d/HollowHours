// Hollow Hours — VENDING puzzle generator checks (pure C#). Used by VendingPuzzleTests (Unity Test Framework, EditMode)
// and by tools/vending_puzzle_test.py (compiles this + VendingPuzzle.cs with Unity's bundled .NET SDK, no Unity needed).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using HollowHours.Trials.Vending;

namespace HollowHours.EditorTools
{
    public static class VendingPuzzleChecks
    {
        public sealed class Report
        {
            public readonly List<string> Failures = new List<string>();
            public readonly StringBuilder Log = new StringBuilder();
            public bool Ok => Failures.Count == 0;
            public void Fail(string m) { if (Failures.Count < 40) Failures.Add(m); }
        }

        static readonly VVariant[] Variants = { VVariant.None, VVariant.ShortChange, VVariant.BackLabel, VVariant.Blackout };

        /// <summary>Runs every check over seeds [0, seeds) × players 1..6 × variants.</summary>
        public static Report RunAll(int seeds = 1500)
        {
            var r = new Report();
            Generation(r, seeds);
            Determinism(r);
            IndependentSolver(r, Math.Min(seeds, 600));
            Difficulty(r, Math.Min(seeds, 1500));
            Economy(r, Math.Min(seeds, 600));
            Texts(r);
            return r;
        }

        /// <summary>Every seed generates, validates, and the generator is fast enough for a phone host.</summary>
        public static void Generation(Report r, int seeds)
        {
            var sw = Stopwatch.StartNew(); int n = 0, maxAttempts = 0; long worstTicks = 0;
            for (int p = 1; p <= 6; p++)
                foreach (var v in Variants)
                    for (int s = 0; s < seeds; s++)
                    {
                        var t0 = sw.ElapsedTicks;
                        Puzzle pz;
                        try { pz = VendingGenerator.Generate(s, p, v); }
                        catch (Exception e) { r.Fail($"seed {s} p{p} {v}: {e.Message}"); continue; }
                        worstTicks = Math.Max(worstTicks, sw.ElapsedTicks - t0);
                        n++; maxAttempts = Math.Max(maxAttempts, pz.Attempts);
                        var err = pz.Validate();
                        if (err != null) r.Fail($"seed {s} p{p} {v}: {err}");
                        if (pz.N != VendingCatalog.StepsFor(p)) r.Fail($"seed {s} p{p}: N {pz.N}");
                        if (pz.StarterFragments.Length != VendingCatalog.FragmentsFor(p)) r.Fail($"seed {s} p{p}: fragments {pz.StarterFragments.Length}");
                    }
            double avgMs = sw.Elapsed.TotalMilliseconds / Math.Max(1, n);
            double worstMs = worstTicks * 1000.0 / Stopwatch.Frequency;
            r.Log.AppendLine($"generation: {n} puzzles, avg {avgMs:0.00} ms, worst {worstMs:0.0} ms, max attempts {maxAttempts}");
            if (avgMs > 25) r.Fail($"generation too slow: {avgMs:0.0} ms average");
            if (worstMs > 400) r.Fail($"generation worst case too slow: {worstMs:0} ms");
        }

        public static void Determinism(Report r)
        {
            for (int s = 0; s < 50; s++)
                for (int p = 1; p <= 6; p++)
                {
                    var a = VendingGenerator.Generate(s * 7919 + 13, p).Describe();
                    var b = VendingGenerator.Generate(s * 7919 + 13, p).Describe();
                    if (a != b) r.Fail($"seed {s} p{p}: not deterministic");
                }
            // different seeds really differ
            var set = new HashSet<string>();
            for (int s = 0; s < 200; s++) set.Add(VendingGenerator.Generate(s, 2).Fingerprint());
            if (set.Count < 199) r.Fail($"only {set.Count}/200 distinct puzzles");
            r.Log.AppendLine($"determinism: ok, {set.Count}/200 distinct");
        }

        /// <summary>
        /// A second solver written only from what players can see: the room (machine colour, plate number, emblem, row, the four lit
        /// drinks with kanji, can colour, type, HOT/COLD tag, price, position) and the cans already in hand (front, purchase record,
        /// bottom stamp). It brute-forces all 36 buttons for each printed clue and must find exactly one — the generator's answer.
        /// </summary>
        public static void IndependentSolver(Report r, int seeds)
        {
            int checkedSteps = 0;
            for (int p = 1; p <= 6; p++)
                for (int s = 0; s < seeds; s++)
                {
                    var v = Variants[s % Variants.Length];
                    var pz = VendingGenerator.Generate(s, p, v);
                    var hand = new List<SeenCan>();
                    // starter: all fragments pooled (players talk)
                    var first = new List<Pred>(); foreach (var f in pz.StarterFragments) first.AddRange(f);
                    var clue = first.ToArray();
                    for (int t = 0; t < pz.N; t++)
                    {
                        var answers = new List<int>();
                        for (int b = 0; b < VendingCatalog.SlotCount; b++) if (Satisfies(pz, b, clue, hand)) answers.Add(b);
                        checkedSteps++;
                        if (answers.Count != 1) { r.Fail($"solver seed {s} p{p} {v} step {t + 1}: {answers.Count} answers"); break; }
                        if (answers[0] != pz.Steps[t].Target) { r.Fail($"solver seed {s} p{p} step {t + 1}: different answer"); break; }
                        var sl = pz.Slots[answers[0]];
                        hand.Add(new SeenCan { Kanji = sl.Product.Kanji, Colour = sl.Product.Colour, Price = sl.Price, Hot = sl.Hot, Pos = sl.Pos, Stamp = pz.Steps[t].Stamp });
                        if (t + 1 < pz.N) clue = pz.Steps[t + 1].Clue;
                    }
                    // with fewer than all fragments the first purchase must stay ambiguous (forces sharing)
                    if (pz.StarterFragments.Length > 1)
                        for (int f = 0; f < pz.StarterFragments.Length; f++)
                        {
                            var partial = new List<Pred>();
                            for (int g = 0; g < pz.StarterFragments.Length; g++) if (g != f) partial.AddRange(pz.StarterFragments[g]);
                            int c = 0; for (int b = 0; b < VendingCatalog.SlotCount; b++) if (Satisfies(pz, b, partial.ToArray(), new List<SeenCan>())) c++;
                            if (c < 2) r.Fail($"seed {s} p{p}: starter solvable without fragment {f}");
                        }
                }
            r.Log.AppendLine($"independent solver: {checkedSteps} steps solved uniquely");
        }

        struct SeenCan { public string Kanji; public VColour Colour; public int Price, Pos, Stamp; public bool Hot; }

        static bool Satisfies(Puzzle pz, int button, Pred[] clue, List<SeenCan> hand)
        {
            int m = button / VendingCatalog.SlotsPerMachine, pos = button % VendingCatalog.SlotsPerMachine;
            var md = VendingCatalog.Machines[m]; var sl = pz.Slots[button]; int plate = pz.MachineNumber[m];
            foreach (var p in clue)
            {
                SeenCan c = default;
                if (p.Kind >= PredKind.SameKanjiAs) { if (p.Arg < 1 || p.Arg > hand.Count) return false; c = hand[p.Arg - 1]; }
                bool ok;
                switch (p.Kind)
                {
                    case PredKind.MColour: ok = (int)md.Colour == p.Arg; break;
                    case PredKind.MNumber: ok = plate == p.Arg; break;
                    case PredKind.MEmblem: ok = md.Emblem == VendingCatalog.Machines[p.Arg].Emblem; break;
                    case PredKind.MRow: ok = (m / 3) == p.Arg; break;
                    case PredKind.MParity: ok = (plate & 1) == p.Arg; break;
                    case PredKind.Kanji: ok = sl.Product.Kanji == VendingCatalog.Products[p.Arg].Kanji; break;
                    case PredKind.CanColour: ok = (int)sl.Product.Colour == p.Arg; break;
                    case PredKind.Type: ok = (int)sl.Product.Type == p.Arg; break;
                    case PredKind.Temp: ok = sl.Hot == (p.Arg == 1); break;
                    case PredKind.Price: ok = sl.Price == p.Arg; break;
                    case PredKind.Pos: ok = pos == p.Arg; break;
                    case PredKind.SameKanjiAs: ok = sl.Product.Kanji == c.Kanji; break;
                    case PredKind.SameCanColourAs: ok = sl.Product.Colour == c.Colour; break;
                    case PredKind.SamePriceAs: ok = sl.Price == c.Price; break;
                    case PredKind.SameTempAs: ok = sl.Hot == c.Hot; break;
                    case PredKind.SamePosAs: ok = pos == c.Pos; break;
                    case PredKind.MColourIsCan: ok = (int)md.Colour == (int)c.Colour; break;
                    case PredKind.MNumberIsStamp: ok = plate == c.Stamp; break;
                    default: ok = false; break;
                }
                if (!ok) return false;
            }
            return true;
        }

        /// <summary>Rank II band: every clue needs some searching (≥ 2 places from its sharpest condition), none is hopeless,
        /// the twist (clues about earlier cans) shows up in every run, and runs visit different walls.</summary>
        public static void Difficulty(Report r, int seeds)
        {
            var kindUse = new Dictionary<PredKind, int>();
            double effSum = 0; int effN = 0, circle = 0, runs = 0, threePart = 0;
            var effHist = new int[5];
            for (int p = 1; p <= 6; p++)
                for (int s = 0; s < seeds; s += 3)
                {
                    var v = Variants[s % Variants.Length];
                    var pz = VendingGenerator.Generate(s, p, v);
                    runs++;
                    double runEff = 0;
                    for (int t = 0; t < pz.N; t++)
                    {
                        double e = pz.Effort(t); runEff += e; effSum += e; effN++;
                        effHist[Math.Min(4, (int)e)]++;
                        if (e < 0.99) r.Fail($"seed {s} p{p} step {t + 1}: effort {e:0.0} (giveaway)");
                        if (e > 3.6) r.Fail($"seed {s} p{p} step {t + 1}: effort {e:0.0} (too vague)");
                        foreach (var c in pz.Steps[t].Clue) { kindUse.TryGetValue(c.Kind, out var u); kindUse[c.Kind] = u + 1; }
                        if (pz.Steps[t].Clue.Length == 3) threePart++;
                    }
                    double mean = runEff / pz.N;
                    if (mean < 1.0 || mean > 3.3) r.Fail($"seed {s} p{p}: mean effort {mean:0.00}");
                    int wantCross = Math.Max(1, (pz.N - 1) / 2);
                    if (pz.CrossRefSteps < wantCross) r.Fail($"seed {s} p{p}: only {pz.CrossRefSteps} twist clues (want {wantCross})");
                    if (pz.DistinctMachines != pz.N) r.Fail($"seed {s} p{p}: repeats a machine");
                    if (pz.DistinctRows < 2) r.Fail($"seed {s} p{p}: one wall only");
                    var last = pz.Steps[pz.N - 1].Clue;
                    foreach (var c in last) if (c.IsCrossRef && c.Arg == 1) { circle++; break; }
                    if ((v & VVariant.BackLabel) != 0 && pz.N >= 4)
                    {
                        int three = 0; for (int t = 2; t < pz.N; t++) if (pz.Steps[t].Clue.Length == 3) three++;
                        if (three == 0) r.Fail($"seed {s} p{p}: back-label variant without 3-part clues");
                    }
                }
            foreach (PredKind k in Enum.GetValues(typeof(PredKind)))
                if (!kindUse.ContainsKey(k) || kindUse[k] < 5) r.Fail($"clue kind {k} (almost) never used: {(kindUse.TryGetValue(k, out var u) ? u : 0)}");
            double circleRate = circle / (double)runs;
            if (circleRate < 0.80) r.Fail($"final clue refers back to can 1 in only {circleRate:P0} of runs");
            r.Log.AppendLine($"difficulty: mean effort {effSum / effN:0.00} bits over {effN} clues; effort histogram (bits 0/1/2/3/4+) {string.Join("/", effHist)}; " +
                             $"last clue refers to can 1 in {circleRate:P0}; 3-part clues {threePart}");
            var sb = new StringBuilder("clue kinds: ");
            foreach (var kv in kindUse) sb.Append($"{kv.Key}={kv.Value} ");
            r.Log.AppendLine(sb.ToString());
        }

        public static void Economy(Report r, int seeds)
        {
            int minSlack = int.MaxValue;
            double costSum = 0; int n = 0;
            for (int p = 1; p <= 6; p++)
                foreach (var v in Variants)
                    for (int s = 0; s < seeds; s += 5)
                    {
                        var pz = VendingGenerator.Generate(s, p, v);
                        int slack = pz.CoinsStart - pz.SolutionCost;
                        minSlack = Math.Min(minSlack, slack + pz.HiddenCoins);
                        costSum += pz.SolutionCost; n++;
                        if (slack != VendingCatalog.SlackFor(p, v)) r.Fail($"seed {s} p{p} {v}: slack {slack}");
                        if (pz.HiddenCoins != VendingCatalog.HiddenCoinsFor(v)) r.Fail($"seed {s} p{p} {v}: hidden coins {pz.HiddenCoins}");
                        if (pz.SolutionCost < pz.N || pz.SolutionCost > pz.N * 3) r.Fail($"seed {s}: cost {pz.SolutionCost}");
                    }
            if (minSlack < 2) r.Fail($"some run cannot afford even one wrong ¥100 can: spare {minSlack}");
            r.Log.AppendLine($"economy: mean solution cost {costSum / n:0.0} coins, min spare (slack + hidden) {minSlack}");
        }

        public static void Texts(Report r)
        {
            var pz = VendingGenerator.Generate(1, 3);
            foreach (PredKind k in Enum.GetValues(typeof(PredKind)))
                for (int a = 0; a < 9; a++)
                {
                    var p = new Pred(k, k >= PredKind.SameKanjiAs ? 1 + a % 3 : a);
                    if (k == PredKind.Kanji && a >= VendingCatalog.Products.Length) continue;
                    if ((k == PredKind.Type && a > 6) || (k == PredKind.MRow && a > 2) || (k == PredKind.MParity && a > 1) || (k == PredKind.Temp && a > 1) || (k == PredKind.Price && (a < 1 || a > 3)) || (k == PredKind.Pos && a > 3) || (k == PredKind.CanColour && a > 7)) continue;
                    var jp = VendingText.JP(pz, p); var en = VendingText.EN(pz, p);
                    if (string.IsNullOrEmpty(jp) || string.IsNullOrEmpty(en)) r.Fail($"no text for {p}");
                    if (jp.Length > 22) r.Fail($"JP text too long for a can label: {jp}");
                    if (en.Length > 56) r.Fail($"EN text too long for a can label: {en}");
                }
            r.Log.AppendLine("texts: ok");
        }
    }
}
