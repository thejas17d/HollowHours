using System;
using System.Collections.Generic;
using System.Linq;

namespace HollowHours.Trials.Ledger
{
    // =====================================================================================================
    // THE LEDGER — pure rules (docs/trials/LEDGER.md). No UnityEngine / Netcode here: the server-side trial
    // (LedgerTrial) owns one Deal; tests (LedgerRulesSuite) run this file in Unity or in a plain dotnet build.
    // =====================================================================================================

    public struct LedgerVariant
    {
        public bool Closed, Forgery, Interest;
        public string CodeEN => (Closed ? "Closed ledger" : "Open ledger") + (Forgery ? " + Forgery" : "") + (Interest ? " + Interest" : "");
        public string CodeJP => (Closed ? "裏帳" : "表帳") + (Forgery ? "・贋作" : "") + (Interest ? "・利息" : "");
        public byte Pack() => (byte)((Closed ? 1 : 0) | (Forgery ? 2 : 0) | (Interest ? 4 : 0));
        public static LedgerVariant Unpack(byte b) => new LedgerVariant { Closed = (b & 1) != 0, Forgery = (b & 2) != 0, Interest = (b & 4) != 0 };

        /// <summary>Seeded roll (doc §4): Open 60 % / Closed 40 %; Forgery 30 %, else Interest 25 %.</summary>
        public static LedgerVariant Roll(Random r)
        {
            var v = new LedgerVariant { Closed = r.NextDouble() < 0.40 };
            double m = r.NextDouble();
            if (m < 0.30) v.Forgery = true;
            else if (m < 0.30 + 0.25 * 0.70) v.Interest = true; // 25 % of the remaining 70 %
            return v;
        }
    }

    public sealed class Participant
    {
        public int Index;
        public string Name = "";
        public bool Npc;
        public int NpcId = -1;            // which NPC character (0..3)
        public ulong ClientId = ulong.MaxValue;
        public int Principal;              // 1..9 (× ¥10,000)
        public int Decoy;                  // the smudged alternative reading (principal space)
        public bool DecoyFirst;            // display order of the two readings
        public int Ward = -1;              // participant whose guarantor copy this one holds
        public int Guarantor = -1;         // who holds this one's copy (server knowledge only)
        public bool Out;                   // dead / collected / left: line = truth
        public int Entry = -1;             // written line (-1 blank)
        public bool Bell;
        // NPC state
        public bool Liar, Confessed;
        public int LieAmount;
        public int GuessReading = -1;      // NPC's fallback guess when it has nothing better
    }

    public enum EvKind : byte { Parity = 0, Bound = 1, Compare = 2, PairSum = 3, Exact = 4, Total = 5 }

    /// <summary>One piece of paperwork. Statements are about PRINCIPALS (interest is added on top).</summary>
    public sealed class Evidence
    {
        public int Id;
        public EvKind Kind;
        public int A = -1, B = -1;   // participants (B: Compare / PairSum)
        public int N;                // Bound threshold / PairSum value / Exact value / Total threshold
        public bool Flag;            // Parity: even · Bound: at least (else at most) · Total: over (else at most)
        public bool Forged;          // the statement is false (Forgery variant)
        public int Slot = -1;        // LedgerSlots index
        public bool Resolver;        // generated to separate A's readings

        public bool HoldsFor(Func<int, int> principal, int total)
        {
            switch (Kind)
            {
                case EvKind.Parity: return (principal(A) % 2 == 0) == Flag;
                case EvKind.Bound: return Flag ? principal(A) >= N : principal(A) <= N;
                case EvKind.Compare: return principal(A) > principal(B);
                case EvKind.PairSum: return principal(A) + principal(B) == N;
                case EvKind.Exact: return principal(A) == N;
                case EvKind.Total: return Flag ? total > N : total <= N;
            }
            return false;
        }

        public bool Mentions(int p) => A == p || B == p;
    }

    /// <summary>Fixed evidence locations in the room (indices are stable; the scene has one marker per slot).</summary>
    public static class LedgerSlots
    {
        public const int Abacus = 0, Spike = 1, Shelf = 2, Calendar = 3, Phone = 4, Bin = 5, Drawer = 6, Coat = 7;
        public const int BoxFirst = 8, BoxCount = 12, Double = 20, Hatch = 21, Count = 22;
        public static bool IsBox(int s) => s >= BoxFirst && s < BoxFirst + BoxCount;
        public static string Marker(int s)
        {
            switch (s)
            {
                case Abacus: return "EV_Abacus"; case Spike: return "EV_Spike"; case Shelf: return "EV_Shelf"; case Calendar: return "EV_Calendar";
                case Phone: return "EV_Phone"; case Bin: return "EV_Bin"; case Drawer: return "EV_Drawer"; case Coat: return "EV_Coat";
                case Double: return "BX_Double"; case Hatch: return "EV_Hatch";
            }
            return IsBox(s) ? $"BX_{s - BoxFirst:00}" : "?";
        }
        public static (string jp, string en) Place(int s)
        {
            switch (s)
            {
                case Abacus: return ("算盤", "Abacus");
                case Spike: return ("伝票刺し", "Receipt spike");
                case Shelf: return ("帳簿棚", "Ledger shelf");
                case Calendar: return ("暦", "Calendar");
                case Phone: return ("電話のメモ", "Phone memo pad");
                case Bin: return ("屑籠", "Waste-paper bin");
                case Drawer: return ("机の引き出し", "Desk drawer");
                case Coat: return ("外套のポケット", "Coat pocket");
                case Double: return ("二重鍵の貸金庫", "Double-lock box");
                case Hatch: return ("計数機の点検口", "Counter service hatch");
            }
            return IsBox(s) ? ($"貸金庫 {s - BoxFirst + 1:00}", $"Deposit box {s - BoxFirst + 1:00}") : ("?", "?");
        }
    }

    public struct Transfer { public int From, To, Days; }

    public sealed class ReckonResult
    {
        public int Sum, Target;
        public bool Exact => Sum == Target;
        public int Direction => Math.Sign(Sum - Target);  // +1 over, -1 short
        public int[] Lines;                                // per participant: what counted
        public List<int> Collected = new List<int>();     // max-error participants (empty if exact)
        public int MaxError;
    }

    public struct Claim
    {
        public int Speaker;   // participant index
        public int About;     // participant the number is about (-1 for totals)
        public int Value;
        public double Time;
    }

    /// <summary>The whole server-side state of one run (deal + entries + NPC knowledge).</summary>
    public sealed class Deal
    {
        public int Seed;
        public LedgerVariant Variant;
        public readonly List<Participant> P = new List<Participant>();
        public readonly List<Evidence> Ev = new List<Evidence>();
        public readonly HashSet<int> TrapSlots = new HashSet<int>();
        public int InterestAdded;                     // ¥10,000 per failed reckoning (Interest variant)
        public int Round;                             // 0-based reckoning index
        public readonly HashSet<int> Pinned = new HashSet<int>();
        public readonly List<Claim> Claims = new List<Claim>();
        public float[,] Trust;                        // NPC trust [npc participant, other participant]

        public int Count => P.Count;
        public int Debt(int i) => P[i].Principal + InterestAdded;
        public int Total => P.Sum(p => p.Principal) + InterestAdded * P.Count;
        public int PrincipalTotal => P.Sum(p => p.Principal);
        public (int a, int b) Readings(int i)
        {
            var p = P[i];
            int t = p.Principal + InterestAdded, d = p.Decoy + InterestAdded;
            return p.DecoyFirst ? (d, t) : (t, d);
        }
        public Evidence EvidenceAt(int slot) => Ev.FirstOrDefault(e => e.Slot == slot);
        public int IndexOfClient(ulong id) { for (int i = 0; i < P.Count; i++) if (!P[i].Npc && P[i].ClientId == id) return i; return -1; }
    }

    public static class LedgerRules
    {
        public const int MinDebt = 1, MaxDebt = 9, MaxEntry = 29, TakeCap = 3, Reckonings = 3;

        /// <summary>Confusable brush-digit pairs (symmetric). A smeared stroke turns one into the other.</summary>
        static readonly int[][] Confusable =
        {
            new int[0],
            new[] { 7, 4 },        // 1
            new[] { 7, 3 },        // 2
            new[] { 8, 5, 2 },     // 3
            new[] { 9, 1 },        // 4
            new[] { 6, 3 },        // 5
            new[] { 5, 8 },        // 6
            new[] { 1, 2 },        // 7
            new[] { 3, 6 },        // 8
            new[] { 4 },           // 9
        };
        public static IReadOnlyList<int> DecoysFor(int d) => Confusable[d];

        public static int NpcCountFor(int humans) => humans <= 1 ? 3 : humans == 2 ? 1 : 0;

        public static readonly (string jp, string en)[] NpcNames =
        {
            ("千早", "Chihaya"), ("宗一", "Soichi"), ("武", "Takeru"), ("日和", "Hiyori"),
        };

        // ================================================================== deal
        /// <summary>
        /// Deal a run. humanNames/clientIds describe the humans (in slot order). NPCs are added to reach P ≥ 3 (solo: 4).
        /// liarChance: probability that an NPC liar exists (doc §5); pass a negative value for the default (solo .7 / duo .5).
        /// </summary>
        public static Deal NewDeal(int seed, IList<string> humanNames, IList<ulong> clientIds, LedgerVariant? forceVariant = null,
                                   double liarChance = -1, int forceLiarNpc = -2)
        {
            var r = new Random(seed);
            var deal = new Deal { Seed = seed, Variant = forceVariant ?? LedgerVariant.Roll(r) };
            int h = humanNames.Count;
            for (int i = 0; i < h; i++)
                deal.P.Add(new Participant { Name = humanNames[i], ClientId = clientIds != null && i < clientIds.Count ? clientIds[i] : (ulong)i });
            int npcs = NpcCountFor(h);
            var npcOrder = Enumerable.Range(0, NpcNames.Length).OrderBy(_ => r.Next()).ToList();
            for (int k = 0; k < npcs; k++)
            {
                int id = npcOrder[k];
                deal.P.Add(new Participant { Npc = true, NpcId = id, Name = NpcNames[id].en });
            }
            UniqueNames(deal.P);
            for (int i = 0; i < deal.P.Count; i++) deal.P[i].Index = i;

            // debts: 1..9, not all equal; decoys from the confusable table
            do { foreach (var p in deal.P) p.Principal = r.Next(MinDebt, MaxDebt + 1); }
            while (deal.P.Count > 1 && deal.P.All(p => p.Principal == deal.P[0].Principal));
            foreach (var p in deal.P)
            {
                var opts = Confusable[p.Principal];
                p.Decoy = opts[r.Next(opts.Length)];
                p.DecoyFirst = r.Next(2) == 0;
            }

            // wards: random derangement (no fixed point)
            int n = deal.P.Count;
            int[] perm;
            do { perm = Enumerable.Range(0, n).OrderBy(_ => r.Next()).ToArray(); }
            while (perm.Where((w, i) => w == i).Any());
            for (int i = 0; i < n; i++) { deal.P[i].Ward = perm[i]; deal.P[perm[i]].Guarantor = i; }

            // NPC liar
            double chance = liarChance >= 0 ? liarChance : h <= 1 ? 0.70 : h == 2 ? 0.50 : 0.0;
            var eligible = deal.P.Where(p => p.Npc && IsLieable(deal, p.Ward)).ToList();
            Participant liar = null;
            if (forceLiarNpc >= -1)
            {
                if (forceLiarNpc >= 0) liar = eligible.FirstOrDefault(p => p.Index == forceLiarNpc) ?? eligible.FirstOrDefault();
            }
            else if (eligible.Count > 0 && r.NextDouble() < chance) liar = eligible[r.Next(eligible.Count)];
            if (liar != null) { liar.Liar = true; liar.LieAmount = deal.P[liar.Ward].Principal - deal.P[liar.Ward].Decoy; }
            foreach (var p in deal.P) if (p.Npc) p.GuessReading = r.Next(2);

            deal.Trust = new float[n, n];
            for (int a = 0; a < n; a++) for (int b = 0; b < n; b++) deal.Trust[a, b] = 0.5f;

            GenerateEvidence(deal, r);
            return deal;
        }

        /// <summary>A ward can be lied to profitably only if its true debt is the HIGHER of its two readings.</summary>
        public static bool IsLieable(Deal d, int ward) => ward >= 0 && d.P[ward].Principal > d.P[ward].Decoy;

        static void UniqueNames(List<Participant> ps)
        {
            var seen = new Dictionary<string, int>();
            foreach (var p in ps)
            {
                var n = string.IsNullOrWhiteSpace(p.Name) ? "Survivor" : p.Name.Trim();
                if (n.Length > 14) n = n.Substring(0, 14);
                if (seen.TryGetValue(n, out int c)) { seen[n] = c + 1; p.Name = $"{n} {c + 1}"; }
                else { seen[n] = 1; p.Name = n; }
            }
        }

        // ================================================================== evidence
        public static int EvidenceCountFor(int participants, bool closed) => 2 * participants + 1 + (closed ? 2 : 0);

        static void GenerateEvidence(Deal d, Random r)
        {
            int n = d.Count;
            int id = 0;
            Func<int, int> pr = i => d.P[i].Principal;
            // 1) one resolver per participant
            foreach (var p in d.P.OrderBy(_ => r.Next()))
            {
                var e = MakeResolver(d, p.Index, r);
                e.Id = id++; e.Resolver = true;
                d.Ev.Add(e);
            }
            // 2) the double-lock exact copy
            var ex = new Evidence { Id = id++, Kind = EvKind.Exact, A = r.Next(n) };
            ex.N = pr(ex.A);
            d.Ev.Add(ex);
            // 3) cross items (true statements about pairs) up to the target count
            int target = EvidenceCountFor(n, d.Variant.Closed);
            if (d.Variant.Closed)
            {
                int t = d.PrincipalTotal;
                var tot = new Evidence { Id = id++, Kind = EvKind.Total };
                if (r.Next(2) == 0) { tot.Flag = true; tot.N = Math.Max(n, t - 1 - r.Next(3)); }   // "over N"
                else { tot.Flag = false; tot.N = t + r.Next(3); }                                    // "at most N"
                d.Ev.Add(tot);
            }
            int guard = 0;
            while (d.Ev.Count < target && guard++ < 200)
            {
                int a = r.Next(n), b = r.Next(n);
                if (a == b) continue;
                Evidence e;
                double k = r.NextDouble();
                if (k < 0.45) { e = new Evidence { Kind = EvKind.PairSum, A = a, B = b, N = pr(a) + pr(b) }; }
                else if (k < 0.85)
                {
                    if (pr(a) == pr(b)) continue;
                    if (pr(a) < pr(b)) { var t = a; a = b; b = t; }
                    e = new Evidence { Kind = EvKind.Compare, A = a, B = b };
                }
                else
                {
                    e = new Evidence { Kind = EvKind.Parity, A = a, Flag = pr(a) % 2 == 0 };
                }
                if (d.Ev.Any(o => o.Kind == e.Kind && o.A == e.A && o.B == e.B)) continue;
                e.Id = id++;
                d.Ev.Add(e);
            }
            // 4) forgery: one cross item becomes false
            if (d.Variant.Forgery)
            {
                var cross = d.Ev.Where(e => !e.Resolver && (e.Kind == EvKind.PairSum || e.Kind == EvKind.Compare || e.Kind == EvKind.Parity)).ToList();
                if (cross.Count > 0)
                {
                    var f = cross[r.Next(cross.Count)];
                    f.Forged = true;
                    switch (f.Kind)
                    {
                        case EvKind.PairSum: f.N += r.Next(2) == 0 ? 1 : -1; if (f.N < 2) f.N = 3; break;
                        case EvKind.Compare: { var t = f.A; f.A = f.B; f.B = t; } break;
                        case EvKind.Parity: f.Flag = !f.Flag; break;
                    }
                }
            }
            PlaceEvidence(d, r);
        }

        static Evidence MakeResolver(Deal d, int i, Random r)
        {
            var p = d.P[i];
            int t = p.Principal, f = p.Decoy;
            var opts = new List<Func<Evidence>>();
            if ((t % 2) != (f % 2)) opts.Add(() => new Evidence { Kind = EvKind.Parity, A = i, Flag = t % 2 == 0 });
            opts.Add(() =>
            {
                // any threshold strictly separating the two readings
                if (t > f) return new Evidence { Kind = EvKind.Bound, A = i, Flag = true, N = f + 1 + r.Next(t - f) };
                return new Evidence { Kind = EvKind.Bound, A = i, Flag = false, N = t + r.Next(f - t) };
            });
            // pair sum with someone (needs that someone's exact value — a reason to cooperate)
            var others = Enumerable.Range(0, d.Count).Where(j => j != i).ToList();
            if (others.Count > 0)
            {
                int j = others[r.Next(others.Count)];
                opts.Add(() => new Evidence { Kind = EvKind.PairSum, A = i, B = j, N = t + d.P[j].Principal });
                // compare against someone whose debt lies between (or at) the readings
                var mid = others.Where(k => Between(d.P[k].Principal, t, f)).ToList();
                if (mid.Count > 0)
                {
                    int m = mid[r.Next(mid.Count)];
                    opts.Add(() => d.P[m].Principal < t ? new Evidence { Kind = EvKind.Compare, A = i, B = m }
                                                        : new Evidence { Kind = EvKind.Compare, A = m, B = i });
                }
            }
            return opts[r.Next(opts.Count)]();
        }

        /// <summary>Compare(i vs m) separates i's readings when m's debt is ≥ the low reading and &lt; the high one (strict on the correct side).</summary>
        static bool Between(int m, int t, int f)
        {
            // i > m holds for t only if: t > m and f <= m  (t high)   |   m > i holds for t only if: m > t and m <= f (t low)
            return t > f ? (m < t && m >= f) : (m > t && m <= f);
        }

        static readonly int[] PrefPairSum = { LedgerSlots.Abacus, LedgerSlots.Bin, LedgerSlots.Drawer };
        static readonly int[] PrefCompare = { LedgerSlots.Spike, LedgerSlots.Phone, LedgerSlots.Coat };
        static readonly int[] PrefParity = { LedgerSlots.Calendar, LedgerSlots.Shelf };
        static readonly int[] PrefBound = { LedgerSlots.Shelf, LedgerSlots.Drawer, LedgerSlots.Coat };

        static void PlaceEvidence(Deal d, Random r)
        {
            var free = new HashSet<int>(Enumerable.Range(0, LedgerSlots.BoxFirst + LedgerSlots.BoxCount));
            foreach (var e in d.Ev.OrderBy(_ => r.Next()))
            {
                if (e.Kind == EvKind.Exact) { e.Slot = LedgerSlots.Double; continue; }
                if (e.Kind == EvKind.Total) { e.Slot = LedgerSlots.Hatch; continue; }
                int[] pref = e.Kind == EvKind.PairSum ? PrefPairSum : e.Kind == EvKind.Compare ? PrefCompare : e.Kind == EvKind.Parity ? PrefParity : PrefBound;
                var cand = pref.Where(free.Contains).ToList();
                // half of everything goes into the deposit boxes so the box wall matters
                if (cand.Count == 0 || r.Next(2) == 0)
                {
                    var boxes = free.Where(LedgerSlots.IsBox).ToList();
                    if (boxes.Count > 0) cand = boxes;
                }
                if (cand.Count == 0) cand = free.ToList();
                int s = cand[r.Next(cand.Count)];
                e.Slot = s; free.Remove(s);
            }
            // traps in empty boxes
            int traps = d.Count <= 3 ? 1 : 2;
            var empty = free.Where(LedgerSlots.IsBox).OrderBy(_ => r.Next()).Take(traps);
            foreach (var s in empty) d.TrapSlots.Add(s);
        }

        /// <summary>Can participant i's two readings be told apart with the genuine evidence alone (given every other exact debt)?</summary>
        public static bool Resolvable(Deal d, int i)
        {
            var p = d.P[i];
            foreach (var e in d.Ev)
            {
                if (e.Forged || !e.Mentions(i) || e.Kind == EvKind.Total) continue;
                bool withTrue = e.HoldsFor(k => k == i ? p.Principal : d.P[k].Principal, d.PrincipalTotal);
                bool withDecoy = e.HoldsFor(k => k == i ? p.Decoy : d.P[k].Principal, d.PrincipalTotal);
                if (withTrue && !withDecoy) return true;
            }
            return false;
        }

        // ================================================================== evidence text
        public static (string titleJP, string titleEN, string jp, string en) EvidenceText(Deal d, Evidence e)
        {
            string A = e.A >= 0 ? d.P[e.A].Name : "", B = e.B >= 0 ? d.P[e.B].Name : "";
            string prJP = d.Variant.Interest ? "（元金）" : "", prEN = d.Variant.Interest ? " (principal)" : "";
            switch (e.Kind)
            {
                case EvKind.Parity:
                    return ("質札の控え", "Ticket stub",
                        $"{A}様　ご融資額{prJP}は{(e.Flag ? "偶数" : "奇数")}の万円。",
                        $"{A}'s loan{prEN} is an {(e.Flag ? "even" : "odd")} number of ¥10,000s.");
                case EvKind.Bound:
                    return ("帳簿の切れ端", "Ledger scrap",
                        e.Flag ? $"{A}様　お貸付{prJP} {e.N}万円以上。" : $"{A}様　お貸付{prJP}は {e.N}万円以下。",
                        e.Flag ? $"{A} owes at least ¥{e.N}0,000{prEN}." : $"{A} owes at most ¥{e.N}0,000{prEN}.");
                case EvKind.Compare:
                    return ("督促状", "Reminder letter",
                        $"{A}様のご返済額{prJP}は、{B}様より多くなっております。",
                        $"{A} owes more than {B}{prEN}.");
                case EvKind.PairSum:
                    return ("算盤のメモ", "Abacus note",
                        $"珠が残ったまま。走り書き：{A}様＋{B}様＝{e.N}万{prJP}",
                        $"Beads left as they were. Scribbled: {A} + {B} = ¥{e.N}0,000{prEN}.");
                case EvKind.Exact:
                    return ("保証人控（複写）", "Guarantor's carbon copy",
                        $"{A}様　お貸付{prJP} {e.N}万円。",
                        $"{A} owes ¥{e.N}0,000{prEN}.");
                case EvKind.Total:
                    return ("計数機の点検票", "Counter service tag",
                        e.Flag ? $"本日の締め高{prJP}は {e.N}万円を超える。" : $"本日の締め高{prJP}は {e.N}万円以下。",
                        e.Flag ? $"Tonight's total{prEN} is over ¥{e.N}0,000." : $"Tonight's total{prEN} is at most ¥{e.N}0,000.");
            }
            return ("", "", "", "");
        }

        // ================================================================== reckoning
        /// <summary>Line that counts for participant i: truth if out, 0 if blank, else the entry.</summary>
        public static int LineOf(Deal d, int i)
        {
            var p = d.P[i];
            if (p.Out) return d.Debt(i);
            return p.Entry < 0 ? 0 : p.Entry;
        }

        public static ReckonResult Reckon(Deal d)
        {
            var res = new ReckonResult { Target = d.Total, Lines = new int[d.Count] };
            for (int i = 0; i < d.Count; i++) { res.Lines[i] = LineOf(d, i); res.Sum += res.Lines[i]; }
            if (res.Exact) return res;
            int max = 0;
            for (int i = 0; i < d.Count; i++) if (!d.P[i].Out) max = Math.Max(max, Math.Abs(res.Lines[i] - d.Debt(i)));
            res.MaxError = max;
            if (max > 0)
                for (int i = 0; i < d.Count; i++)
                    if (!d.P[i].Out && Math.Abs(res.Lines[i] - d.Debt(i)) == max) res.Collected.Add(i);
            return res;
        }

        /// <summary>After a failed reckoning (server): Interest variant adds ¥10,000 to every debt; the round advances.</summary>
        public static void AfterFailedReckoning(Deal d)
        {
            d.Round++;
            if (d.Variant.Interest) d.InterestAdded++;
            foreach (var p in d.P) p.Bell = false;
        }

        // ================================================================== settlement
        /// <summary>
        /// Over-declarers take min(over, cap) from under-declarers in proportion to how far under each wrote
        /// (largest remainder, ties → lower index). Only valid when the reckoning was exact.
        /// </summary>
        public static List<Transfer> Settle(Deal d, int[] lines, int cap = TakeCap)
        {
            var list = new List<Transfer>();
            var unders = new List<(int i, int u)>();
            var overs = new List<(int i, int o)>();
            for (int i = 0; i < d.Count; i++)
            {
                int diff = lines[i] - d.Debt(i);
                if (diff > 0) overs.Add((i, Math.Min(diff, cap)));
                else if (diff < 0) unders.Add((i, -diff));
            }
            int U = unders.Sum(x => x.u);
            if (U == 0 || overs.Count == 0) return list;
            foreach (var (o, take) in overs)
            {
                var shares = unders.Select(x => (x.i, exact: (double)take * x.u / U)).ToList();
                var floor = shares.Select(s => (s.i, n: (int)Math.Floor(s.exact), frac: s.exact - Math.Floor(s.exact))).ToList();
                int rem = take - floor.Sum(s => s.n);
                foreach (var s in floor.OrderByDescending(s => s.frac).ThenBy(s => s.i).Take(rem).ToList())
                {
                    int k = floor.FindIndex(x => x.i == s.i);
                    floor[k] = (floor[k].i, floor[k].n + 1, floor[k].frac);
                }
                foreach (var s in floor) if (s.n > 0) list.Add(new Transfer { From = s.i, To = o, Days = s.n });
            }
            return list;
        }

        /// <summary>Net Grace change per participant from the transfers (before the floor of 1 day, which is client-side).</summary>
        public static int[] NetDays(int count, List<Transfer> t)
        {
            var net = new int[count];
            foreach (var x in t) { net[x.From] -= x.Days; net[x.To] += x.Days; }
            return net;
        }

        // ================================================================== claims + NPC minds
        public static void AddClaim(Deal d, int speaker, int about, int value, double time)
        {
            d.Claims.Add(new Claim { Speaker = speaker, About = about, Value = value, Time = time });
        }

        /// <summary>Latest debt claim made BY speaker about someone else (their "I hold X's copy" statement).</summary>
        public static Claim? LatestClaimBy(Deal d, int speaker)
        {
            for (int k = d.Claims.Count - 1; k >= 0; k--)
                if (d.Claims[k].Speaker == speaker && d.Claims[k].About >= 0 && d.Claims[k].About != speaker) return d.Claims[k];
            return null;
        }

        /// <summary>Latest claim per speaker about participant 'about' (speaker ≠ about).</summary>
        public static List<Claim> ClaimsAbout(Deal d, int about)
        {
            var byS = new Dictionary<int, Claim>();
            foreach (var c in d.Claims) if (c.About == about && c.Speaker != about) byS[c.Speaker] = c;
            return byS.Values.OrderBy(c => c.Time).ToList();
        }

        /// <summary>Is "participant w owes v" (current money, incl. interest) consistent with the pinned evidence?
        /// Two-person items count as consistent if the other person has SOME reading that satisfies them.</summary>
        public static bool ConsistentWithPinned(Deal d, int w, int v)
        {
            int pv = v - d.InterestAdded; // principal space
            foreach (var id in d.Pinned)
            {
                var e = d.Ev.FirstOrDefault(x => x.Id == id);
                if (e == null || !e.Mentions(w) || e.Kind == EvKind.Total) continue;
                if (e.B < 0)
                {
                    if (!e.HoldsFor(k => pv, d.PrincipalTotal)) return false;
                }
                else
                {
                    int other = e.A == w ? e.B : e.A;
                    var po = d.P[other];
                    bool any = false;
                    foreach (var ov in new[] { po.Principal, po.Decoy })
                        if (e.HoldsFor(k => k == w ? pv : ov, d.PrincipalTotal)) { any = true; break; }
                    if (!any) return false;
                }
            }
            return true;
        }

        /// <summary>
        /// What an NPC believes its own debt is (current money). Order: pinned evidence that leaves one reading →
        /// the claim about it from the participant it trusts most (only readings count) → its fixed guess.
        /// </summary>
        public static int NpcBelief(Deal d, int npc)
        {
            var (a, b) = d.Readings(npc);
            bool okA = ConsistentWithPinned(d, npc, a), okB = ConsistentWithPinned(d, npc, b);
            if (okA != okB) return okA ? a : b;
            Claim? best = null; float bestT = -1f;
            foreach (var c in ClaimsAbout(d, npc))
            {
                if (c.Value != a && c.Value != b) continue;
                if (!ConsistentWithPinned(d, npc, c.Value)) continue;
                float t = d.Trust[npc, c.Speaker];
                if (t > bestT + 1e-4f) { best = c; bestT = t; }
            }
            if (best.HasValue) return best.Value.Value;
            return d.P[npc].GuessReading == 0 ? a : b;
        }

        /// <summary>The line an NPC writes: its belief (+ the lie amount if it is an unconfessed liar).</summary>
        public static int NpcEntry(Deal d, int npc)
        {
            var p = d.P[npc];
            int belief = NpcBelief(d, npc);
            return p.Liar && !p.Confessed ? belief + p.LieAmount : belief;
        }

        /// <summary>The debt an NPC states for its ward (liar: the lower reading).</summary>
        public static int NpcWardClaim(Deal d, int npc)
        {
            var p = d.P[npc];
            int w = p.Ward;
            if (p.Liar && !p.Confessed) return d.P[w].Decoy + d.InterestAdded;
            return d.Debt(w);
        }

        public enum AccuseOutcome { NoClaim, Confessed, Offended, Unproven }

        /// <summary>
        /// accuser says "target is lying". If target's latest debt claim contradicts pinned evidence:
        /// a lying NPC confesses (its claim is replaced by the truth); otherwise an NPC is offended (trust drops).
        /// Humans are not judged here (it's just chat) — returns Unproven/Proven via the out flag.
        /// </summary>
        public static AccuseOutcome Accuse(Deal d, int accuser, int target, double now, out bool contradicted)
        {
            contradicted = false;
            var c = LatestClaimBy(d, target);
            if (!c.HasValue) return AccuseOutcome.NoClaim;
            contradicted = !ConsistentWithPinned(d, c.Value.About, c.Value.Value);
            var tp = d.P[target];
            if (!tp.Npc) return AccuseOutcome.Unproven;
            if (contradicted && tp.Liar && !tp.Confessed)
            {
                tp.Confessed = true;
                AddClaim(d, target, tp.Ward, d.Debt(tp.Ward), now);
                for (int k = 0; k < d.Count; k++) d.Trust[k, target] = Math.Max(0f, d.Trust[k, target] - 0.4f);
                for (int k = 0; k < d.Count; k++) d.Trust[k, accuser] = Math.Min(1f, d.Trust[k, accuser] + 0.2f);
                return AccuseOutcome.Confessed;
            }
            if (!contradicted)
            {
                d.Trust[target, accuser] = Math.Max(0f, d.Trust[target, accuser] - 0.3f);
                for (int k = 0; k < d.Count; k++) if (d.P[k].Npc && k != target) d.Trust[k, accuser] = Math.Max(0f, d.Trust[k, accuser] - 0.1f);
                return AccuseOutcome.Offended;
            }
            return AccuseOutcome.Unproven; // contradicted but honest (a forged item fooled the table)
        }

        /// <summary>Server: when an NPC liar is exposed or proof is pinned, trust in a claimant drops if its claims contradict pinned evidence.</summary>
        public static void UpdateTrustFromPins(Deal d)
        {
            for (int s = 0; s < d.Count; s++)
            {
                var c = LatestClaimBy(d, s);
                if (!c.HasValue) continue;
                if (!ConsistentWithPinned(d, c.Value.About, c.Value.Value))
                    for (int k = 0; k < d.Count; k++) if (d.P[k].Npc) d.Trust[k, s] = Math.Min(d.Trust[k, s], 0.15f);
            }
        }

        // ================================================================== timers
        public static float InquirySeconds(int round, int participants, LedgerVariant v, float scale = 1f)
        {
            float s = round == 0 ? 270f + 30f * Math.Max(0, participants - 3) - (v.Interest ? 45f : 0f) : round == 1 ? 150f : 100f;
            return s * scale;
        }

        /// <summary>Compact server log line (server only — contains secrets).</summary>
        public static string Describe(Deal d)
        {
            var parts = d.P.Select(p => $"{p.Index}:{p.Name}{(p.Npc ? "(npc)" : "")} debt={d.Debt(p.Index)} read={d.Readings(p.Index).a}/{d.Readings(p.Index).b} ward={p.Ward}{(p.Liar ? $" LIAR+{p.LieAmount}" : "")}");
            return $"seed={d.Seed} variant={d.Variant.CodeEN} T={d.Total} | " + string.Join(" | ", parts) +
                   $" | evidence={d.Ev.Count} ({string.Join(",", d.Ev.Select(e => $"{e.Kind}{(e.Forged ? "*" : "")}@{e.Slot}"))}) traps={string.Join(",", d.TrapSlots)}";
        }
    }
}
