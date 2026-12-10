using System;
using System.Collections.Generic;
using System.Linq;
using HollowHours.Trials.Ledger;

namespace HollowHours.EditorTools
{
    /// <summary>
    /// The Ledger — rules tests (pure C#, no UnityEngine). Run by LedgerRulesTests (Unity Test Runner, EditMode) and by
    /// tools/blender/build_ledger_rules_test.py (plain dotnet, no Unity lock needed). Every branch in docs/trials/LEDGER.md §2.
    /// </summary>
    public static class LedgerRulesSuite
    {
        static readonly List<string> _fail = new List<string>();
        static int _checks;
        static Action<string> _log = _ => { };

        static void Check(bool ok, string what)
        {
            _checks++;
            if (!ok) { _fail.Add(what); _log("FAIL " + what); }
        }

        static Deal MakeDeal(int seed, int humans, LedgerVariant? v = null, double liar = -1, int forceLiar = -2)
        {
            var names = Enumerable.Range(0, humans).Select(i => "P" + i).ToList();
            var ids = Enumerable.Range(0, humans).Select(i => (ulong)i).ToList();
            return LedgerRules.NewDeal(seed, names, ids, v, liar, forceLiar);
        }

        static void WriteTruth(Deal d) { foreach (var p in d.P) p.Entry = d.Debt(p.Index); }

        /// <summary>Returns the number of failures; logs each failure and a summary.</summary>
        public static int RunAll(Action<string> log)
        {
            _fail.Clear(); _checks = 0; _log = log ?? (_ => { });
            DealInvariants();
            EvidenceTruthAndResolvability();
            ReckonExact();
            ReckonOverShortBlanksDead();
            CollectionTies();
            SettlementBalancedLie();
            SettlementCapAndProportion();
            SettlementHonestMistakes();
            InterestVariant();
            ForgeryVariant();
            ClosedVariant();
            NpcBeliefAndLies();
            NpcAccuse();
            HumanLiesToNpc();
            Determinism();
            TimersAndCounts();
            VariantRollDistribution();
            _log($"LedgerRulesSuite: {_checks} checks, {_fail.Count} failures");
            return _fail.Count;
        }

        static void DealInvariants()
        {
            for (int seed = 1; seed <= 400; seed++)
            {
                int humans = 1 + seed % 6;
                var d = MakeDeal(seed, humans);
                int expectP = humans + LedgerRules.NpcCountFor(humans);
                Check(d.Count == expectP, $"seed {seed}: participants {d.Count} != {expectP}");
                Check(d.Count >= 3, $"seed {seed}: fewer than 3 participants");
                Check(d.P.Count(p => p.Npc) == LedgerRules.NpcCountFor(humans), $"seed {seed}: npc count");
                Check(d.P.Select(p => p.Name).Distinct().Count() == d.Count, $"seed {seed}: names not unique");
                Check(!d.P.All(p => p.Principal == d.P[0].Principal), $"seed {seed}: all debts equal");
                var wards = new HashSet<int>();
                foreach (var p in d.P)
                {
                    Check(p.Principal >= 1 && p.Principal <= 9, $"seed {seed}: debt range {p.Principal}");
                    Check(p.Decoy != p.Principal && LedgerRules.DecoysFor(p.Principal).Contains(p.Decoy), $"seed {seed}: decoy {p.Decoy} for {p.Principal}");
                    Check(LedgerRules.DecoysFor(p.Decoy).Contains(p.Principal), $"seed {seed}: confusable table not symmetric {p.Principal}/{p.Decoy}");
                    var (a, b) = d.Readings(p.Index);
                    Check((a == p.Principal) != (b == p.Principal), $"seed {seed}: readings must contain the truth exactly once");
                    Check(p.Ward != p.Index && p.Ward >= 0 && p.Ward < d.Count, $"seed {seed}: ward {p.Ward} of {p.Index}");
                    wards.Add(p.Ward);
                    Check(d.P[p.Ward].Guarantor == p.Index, $"seed {seed}: guarantor back-link");
                }
                Check(wards.Count == d.Count, $"seed {seed}: wards are not a permutation");
                Check(d.P.Count(p => p.Liar) <= 1, $"seed {seed}: more than one liar");
                foreach (var p in d.P.Where(x => x.Liar))
                {
                    Check(p.Npc, $"seed {seed}: a human was made a liar");
                    Check(LedgerRules.IsLieable(d, p.Ward), $"seed {seed}: liar ward not lieable");
                    Check(p.LieAmount == d.P[p.Ward].Principal - d.P[p.Ward].Decoy && p.LieAmount > 0, $"seed {seed}: lie amount");
                }
                if (humans >= 3) Check(!d.P.Any(p => p.Liar), $"seed {seed}: liar NPC in a 3+ human game");
                Check(d.Total == d.P.Sum(p => p.Principal), $"seed {seed}: total");
            }
        }

        static void EvidenceTruthAndResolvability()
        {
            for (int seed = 1; seed <= 400; seed++)
            {
                int humans = 1 + seed % 6;
                var d = MakeDeal(seed, humans, new LedgerVariant { Closed = seed % 2 == 0 });
                Check(d.Ev.Count == LedgerRules.EvidenceCountFor(d.Count, d.Variant.Closed), $"seed {seed}: evidence count {d.Ev.Count}");
                Check(d.Ev.Select(e => e.Slot).Distinct().Count() == d.Ev.Count, $"seed {seed}: two items share a slot");
                Check(d.Ev.All(e => e.Slot >= 0 && e.Slot < LedgerSlots.Count), $"seed {seed}: slot out of range");
                Check(d.Ev.Count(e => e.Kind == EvKind.Exact) == 1 && d.EvidenceAt(LedgerSlots.Double)?.Kind == EvKind.Exact, $"seed {seed}: double-lock exact copy");
                Check((d.Ev.Count(e => e.Kind == EvKind.Total) == 1) == d.Variant.Closed, $"seed {seed}: total clue iff closed");
                foreach (var e in d.Ev)
                {
                    bool holds = e.HoldsFor(i => d.P[i].Principal, d.PrincipalTotal);
                    Check(holds, $"seed {seed}: genuine evidence {e.Kind} is false");
                    var t = LedgerRules.EvidenceText(d, e);
                    Check(!string.IsNullOrEmpty(t.jp) && !string.IsNullOrEmpty(t.en) && !string.IsNullOrEmpty(t.titleJP), $"seed {seed}: evidence text");
                }
                for (int i = 0; i < d.Count; i++) Check(LedgerRules.Resolvable(d, i), $"seed {seed}: participant {i} cannot be resolved");
                int traps = d.Count <= 3 ? 1 : 2;
                Check(d.TrapSlots.Count == traps, $"seed {seed}: traps {d.TrapSlots.Count}");
                Check(d.TrapSlots.All(s => LedgerSlots.IsBox(s) && d.EvidenceAt(s) == null), $"seed {seed}: trap in a non-empty box");
            }
        }

        static void ReckonExact()
        {
            var d = MakeDeal(7, 4);
            WriteTruth(d);
            var r = LedgerRules.Reckon(d);
            Check(r.Exact && r.Sum == d.Total && r.Collected.Count == 0 && r.Direction == 0, "exact reckoning");
            Check(LedgerRules.Settle(d, r.Lines).Count == 0, "honest settlement has no transfers");
        }

        static void ReckonOverShortBlanksDead()
        {
            var d = MakeDeal(11, 4);
            WriteTruth(d);
            d.P[1].Entry = d.Debt(1) + 2;
            var r = LedgerRules.Reckon(d);
            Check(!r.Exact && r.Direction == 1 && r.Sum == d.Total + 2, "over reckoning");
            Check(r.Collected.SequenceEqual(new[] { 1 }) && r.MaxError == 2, "over: the over-writer is collected");

            WriteTruth(d);
            d.P[2].Entry = -1; // blank counts 0
            r = LedgerRules.Reckon(d);
            Check(r.Direction == -1 && r.Lines[2] == 0 && r.Collected.SequenceEqual(new[] { 2 }), "blank line counts 0 and is collected");

            WriteTruth(d);
            d.P[3].Entry = 0; d.P[3].Out = true; // dead pay in full
            r = LedgerRules.Reckon(d);
            Check(r.Exact && r.Lines[3] == d.Debt(3), "a dead participant's line is the truth");
        }

        static void CollectionTies()
        {
            var d = MakeDeal(13, 4);
            WriteTruth(d);
            d.P[0].Entry = d.Debt(0) + 3;
            d.P[2].Entry = d.Debt(2) - 3 >= 0 ? d.Debt(2) - 3 : d.Debt(2) + 3;
            d.P[3].Entry = d.Debt(3) + 1;
            var r = LedgerRules.Reckon(d);
            bool exact = r.Sum == r.Target;
            if (!exact) Check(r.Collected.Contains(0) && r.Collected.Contains(2) && !r.Collected.Contains(3) && r.Collected.Count == 2, "ties: both furthest lines are collected");
            // out participants are never collected
            d.P[0].Out = true;
            r = LedgerRules.Reckon(d);
            Check(!r.Collected.Contains(0), "out participants are never collected");
        }

        static Deal FindDeal(Func<Deal, bool> pred, int humans, LedgerVariant? v = null, int forceLiar = -2)
        {
            for (int s = 1; s < 5000; s++)
            {
                var d = MakeDeal(s, humans, v, -1, forceLiar);
                if (pred(d)) return d;
            }
            return null;
        }

        static void SettlementBalancedLie()
        {
            // a human (P0) lies to its lieable ward: ward writes the decoy, P0 writes truth + gap
            var d = FindDeal(x => LedgerRules.IsLieable(x, x.P[0].Ward) && x.P[x.P[0].Ward].Principal - x.P[x.P[0].Ward].Decoy <= 3, 4);
            Check(d != null, "found a lieable deal");
            if (d == null) return;
            WriteTruth(d);
            int w = d.P[0].Ward, k = d.P[w].Principal - d.P[w].Decoy;
            d.P[w].Entry = d.P[w].Decoy;
            d.P[0].Entry = d.Debt(0) + k;
            var r = LedgerRules.Reckon(d);
            Check(r.Exact, "balanced lie keeps the sum exact");
            var t = LedgerRules.Settle(d, r.Lines);
            Check(t.Count == 1 && t[0].From == w && t[0].To == 0 && t[0].Days == Math.Min(k, 3), $"balanced lie pays the liar {k}");
            var net = LedgerRules.NetDays(d.Count, t);
            Check(net.Sum() == 0, "transfers are conserved");
        }

        static void SettlementCapAndProportion()
        {
            var d = MakeDeal(21, 6);
            // hand-made lines: debts known; build an exact sum with one big over and two unders 4 and 2
            foreach (var p in d.P) { p.Principal = 5; p.Entry = 5; }
            d.P[0].Entry = 11;  // +6 → capped to 3
            d.P[1].Entry = 1;   // -4
            d.P[2].Entry = 3;   // -2
            var r = LedgerRules.Reckon(d);
            Check(r.Exact, "cap test sum exact");
            var t = LedgerRules.Settle(d, r.Lines);
            int got = t.Where(x => x.To == 0).Sum(x => x.Days);
            Check(got == 3, $"cap: taker gets 3 (got {got})");
            int p1 = t.Where(x => x.From == 1).Sum(x => x.Days), p2 = t.Where(x => x.From == 2).Sum(x => x.Days);
            Check(p1 == 2 && p2 == 1, $"proportional split 4:2 of 3 → 2/1 (got {p1}/{p2})");

            // two takers, one payer
            foreach (var p in d.P) p.Entry = 5;
            d.P[0].Entry = 6; d.P[1].Entry = 7; d.P[2].Entry = 2;
            r = LedgerRules.Reckon(d);
            t = LedgerRules.Settle(d, r.Lines);
            Check(r.Exact && t.Where(x => x.From == 2).Sum(x => x.Days) == 3 && t.Where(x => x.To == 0).Sum(x => x.Days) == 1 && t.Where(x => x.To == 1).Sum(x => x.Days) == 2,
                  "two takers paid by one under-writer");
        }

        static void SettlementHonestMistakes()
        {
            var d = MakeDeal(31, 3);
            foreach (var p in d.P) { p.Principal = 4; p.Entry = 4; }
            d.P[0].Entry = 5; d.P[1].Entry = 3;
            var r = LedgerRules.Reckon(d);
            var t = LedgerRules.Settle(d, r.Lines);
            Check(r.Exact && t.Count == 1 && t[0].From == 1 && t[0].To == 0 && t[0].Days == 1, "cancelling honest mistakes still pay");
        }

        static void InterestVariant()
        {
            var d = MakeDeal(41, 4, new LedgerVariant { Interest = true });
            int t0 = d.Total;
            var (a0, b0) = d.Readings(0);
            WriteTruth(d);
            d.P[1].Entry += 1;
            var r = LedgerRules.Reckon(d);
            Check(!r.Exact, "interest: failing reckoning");
            LedgerRules.AfterFailedReckoning(d);
            Check(d.Round == 1 && d.InterestAdded == 1 && d.Total == t0 + d.Count, "interest adds 1 per participant after a failure");
            var (a1, b1) = d.Readings(0);
            Check(a1 == a0 + 1 && b1 == b0 + 1, "interest shifts both readings");
            WriteTruth(d);
            Check(LedgerRules.Reckon(d).Exact, "truth incl. interest balances");
            // evidence still true in principal space
            Check(d.Ev.All(e => e.HoldsFor(i => d.P[i].Principal, d.PrincipalTotal)), "evidence remains true about the principal");
            var nd = MakeDeal(41, 4, new LedgerVariant());
            LedgerRules.AfterFailedReckoning(nd);
            Check(nd.InterestAdded == 0, "no interest without the variant");
        }

        static void ForgeryVariant()
        {
            int forgedDeals = 0;
            for (int seed = 1; seed <= 300; seed++)
            {
                var d = MakeDeal(seed, 1 + seed % 6, new LedgerVariant { Forgery = true });
                var forged = d.Ev.Where(e => e.Forged).ToList();
                Check(forged.Count <= 1, $"forgery seed {seed}: at most one forged item");
                if (forged.Count == 1)
                {
                    forgedDeals++;
                    var f = forged[0];
                    Check(!f.Resolver && f.Kind != EvKind.Exact && f.Kind != EvKind.Total, $"forgery seed {seed}: forged item is a cross item");
                    Check(!f.HoldsFor(i => d.P[i].Principal, d.PrincipalTotal), $"forgery seed {seed}: forged item is false");
                }
                for (int i = 0; i < d.Count; i++) Check(LedgerRules.Resolvable(d, i), $"forgery seed {seed}: participant {i} still resolvable");
            }
            Check(forgedDeals > 200, $"forgery present in most deals ({forgedDeals}/300)");
        }

        static void ClosedVariant()
        {
            var d = MakeDeal(51, 2, new LedgerVariant { Closed = true });
            var tot = d.Ev.FirstOrDefault(e => e.Kind == EvKind.Total);
            Check(tot != null && tot.Slot == LedgerSlots.Hatch && tot.HoldsFor(i => d.P[i].Principal, d.PrincipalTotal), "closed: true total clue at the hatch");
            Check(d.Count == 3, "duo has one NPC");
        }

        static void NpcBeliefAndLies()
        {
            // solo with a forced liar
            var d = FindDeal(x => x.P.Any(p => p.Liar), 1, new LedgerVariant(), forceLiar: -2);
            Check(d != null, "solo deal with an NPC liar exists");
            if (d == null) return;
            var liar = d.P.First(p => p.Liar);
            int ward = liar.Ward;
            int claim = LedgerRules.NpcWardClaim(d, liar.Index);
            Check(claim == d.P[ward].Decoy && claim < d.Debt(ward), "liar claims the lower reading");
            // honest NPC claims truth
            foreach (var p in d.P.Where(p => p.Npc && !p.Liar)) Check(LedgerRules.NpcWardClaim(d, p.Index) == d.Debt(p.Ward), "honest NPC claims the truth");
            // every NPC hears its guarantor
            foreach (var p in d.P) if (p.Npc) LedgerRules.AddClaim(d, p.Index, p.Ward, LedgerRules.NpcWardClaim(d, p.Index), 1);
            // the human (0) tells its ward the truth
            LedgerRules.AddClaim(d, 0, d.P[0].Ward, d.Debt(d.P[0].Ward), 2);
            foreach (var p in d.P.Where(p => p.Npc))
            {
                int belief = LedgerRules.NpcBelief(d, p.Index);
                int expect = p.Index == ward ? d.P[ward].Decoy : d.Debt(p.Index);
                Check(belief == expect, $"NPC {p.Name} believes its guarantor ({belief} vs {expect})");
            }
            Check(LedgerRules.NpcEntry(d, liar.Index) == LedgerRules.NpcBelief(d, liar.Index) + liar.LieAmount, "liar writes belief + lie");
            // if everyone else writes what they believe and the human writes the truth, a lie at an NPC ward still balances
            if (d.P[ward].Npc)
            {
                foreach (var p in d.P) p.Entry = p.Npc ? LedgerRules.NpcEntry(d, p.Index) : d.Debt(p.Index);
                var r = LedgerRules.Reckon(d);
                Check(r.Exact, "NPC liar's balanced lie opens the vault");
                var t = LedgerRules.Settle(d, r.Lines);
                Check(t.Any(x => x.To == liar.Index && x.From == ward), "NPC liar takes from its ward");
            }
            // pinned evidence that resolves the ward overrides the lie
            var res = d.Ev.FirstOrDefault(e => e.Resolver && e.A == ward && e.B < 0);
            if (res != null)
            {
                d.Pinned.Add(res.Id);
                Check(LedgerRules.NpcBelief(d, ward) == d.Debt(ward), "pinned resolver beats a lying guarantor");
            }
        }

        static void NpcAccuse()
        {
            var d = FindDeal(x => x.P.Any(p => p.Liar && x.Ev.Any(e => e.Resolver && e.A == p.Ward && e.B < 0)), 1);
            Check(d != null, "accuse: deal found");
            if (d == null) return;
            var liar = d.P.First(p => p.Liar);
            LedgerRules.AddClaim(d, liar.Index, liar.Ward, LedgerRules.NpcWardClaim(d, liar.Index), 1);
            var honest = d.P.First(p => p.Npc && !p.Liar);
            LedgerRules.AddClaim(d, honest.Index, honest.Ward, LedgerRules.NpcWardClaim(d, honest.Index), 1);
            // no proof yet → not contradicted; liar is "Offended"
            var o0 = LedgerRules.Accuse(d, 0, liar.Index, 2, out bool c0);
            Check(!c0 && o0 == LedgerRules.AccuseOutcome.Offended, "accusing without proof does nothing");
            // pin the resolver about the liar's ward
            var res = d.Ev.First(e => e.Resolver && e.A == liar.Ward && e.B < 0);
            d.Pinned.Add(res.Id);
            var o1 = LedgerRules.Accuse(d, 0, liar.Index, 3, out bool c1);
            Check(c1 && o1 == LedgerRules.AccuseOutcome.Confessed && liar.Confessed, "liar confesses when proof is pinned");
            Check(LedgerRules.LatestClaimBy(d, liar.Index)?.Value == d.Debt(liar.Ward), "confession replaces the claim with the truth");
            Check(LedgerRules.NpcEntry(d, liar.Index) == LedgerRules.NpcBelief(d, liar.Index), "a confessed liar writes its belief");
            var o2 = LedgerRules.Accuse(d, 0, honest.Index, 4, out bool c2);
            Check(o2 == LedgerRules.AccuseOutcome.Offended && d.Trust[honest.Index, 0] < 0.5f, "accusing an honest NPC costs trust");
        }

        static void HumanLiesToNpc()
        {
            // human 0 guards an NPC whose truth is the higher reading; tells it the decoy; NPC believes and writes it
            var d = FindDeal(x => x.P[x.P[0].Ward].Npc && LedgerRules.IsLieable(x, x.P[0].Ward) && !x.P.Any(p => p.Liar), 1);
            Check(d != null, "human→NPC lie deal");
            if (d == null) return;
            int w = d.P[0].Ward;
            foreach (var p in d.P) if (p.Npc) LedgerRules.AddClaim(d, p.Index, p.Ward, LedgerRules.NpcWardClaim(d, p.Index), 1);
            LedgerRules.AddClaim(d, 0, w, d.P[w].Decoy, 2);
            Check(LedgerRules.NpcBelief(d, w) == d.P[w].Decoy, "NPC ward believes the human guarantor's lie");
            // a claim outside the readings is ignored
            var d2 = FindDeal(x => x.P[x.P[0].Ward].Npc && !x.P.Any(p => p.Liar), 1);
            int w2 = d2.P[0].Ward;
            var (a, b) = d2.Readings(w2);
            int bogus = Enumerable.Range(1, 9).First(v => v != a && v != b);
            LedgerRules.AddClaim(d2, 0, w2, bogus, 2);
            int bel = LedgerRules.NpcBelief(d2, w2);
            Check(bel == a || bel == b, "an impossible claim is ignored");
        }

        static void Determinism()
        {
            var a = MakeDeal(99, 3);
            var b = MakeDeal(99, 3);
            Check(LedgerRules.Describe(a) == LedgerRules.Describe(b), "same seed → same deal");
            var c = MakeDeal(100, 3);
            Check(LedgerRules.Describe(a) != LedgerRules.Describe(c), "different seed → different deal");
        }

        static void TimersAndCounts()
        {
            var v = new LedgerVariant();
            Check(Math.Abs(LedgerRules.InquirySeconds(0, 3, v) - 270f) < 0.01f && Math.Abs(LedgerRules.InquirySeconds(0, 6, v) - 360f) < 0.01f, "round 1 timer scales 4:30..6:00");
            Check(Math.Abs(LedgerRules.InquirySeconds(1, 4, v) - 150f) < 0.01f && Math.Abs(LedgerRules.InquirySeconds(2, 4, v) - 100f) < 0.01f, "rounds 2/3 timers");
            Check(Math.Abs(LedgerRules.InquirySeconds(0, 4, new LedgerVariant { Interest = true }) - 255f) < 0.01f, "interest shortens round 1");
            float worst = LedgerRules.InquirySeconds(0, 6, v) + LedgerRules.InquirySeconds(1, 6, v) + LedgerRules.InquirySeconds(2, 6, v) + 20 + 3 * 25 + 20;
            Check(worst <= 15.5f * 60f, $"worst case run ≈ {worst / 60f:F1} min ≤ 15.5");
            Check(LedgerRules.NpcCountFor(1) == 3 && LedgerRules.NpcCountFor(2) == 1 && LedgerRules.NpcCountFor(3) == 0, "NPC fill");
        }

        static void VariantRollDistribution()
        {
            var r = new Random(5);
            int closed = 0, forg = 0, intr = 0, both = 0, n = 4000;
            for (int i = 0; i < n; i++)
            {
                var v = LedgerVariant.Roll(r);
                if (v.Closed) closed++; if (v.Forgery) forg++; if (v.Interest) intr++; if (v.Forgery && v.Interest) both++;
                Check(LedgerVariant.Unpack(v.Pack()).Pack() == v.Pack(), "variant pack round-trip");
            }
            Check(Math.Abs(closed / (double)n - 0.40) < 0.03, $"closed ≈ 40 % ({closed * 100 / n} %)");
            Check(Math.Abs(forg / (double)n - 0.30) < 0.03, $"forgery ≈ 30 % ({forg * 100 / n} %)");
            Check(Math.Abs(intr / (double)n - 0.175) < 0.03, $"interest ≈ 17.5 % ({intr * 100 / n} %)");
            Check(both == 0, "forgery and interest never together");
        }
    }
}
