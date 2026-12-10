using System;
using System.Collections.Generic;
using System.Linq;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Trials.Ledger
{
    /// <summary>
    /// THE LEDGER (Masks III) — docs/trials/LEDGER.md. Server-authoritative: the Deal (true debts, wards, evidence,
    /// NPC minds, written lines) exists only in this object on the server. Secrets leave the server only through
    /// SendTo.SpecifiedInParams RPCs addressed to the one client entitled to them; NetworkVariables carry public state only.
    /// Placed in Ledger.unity as an in-scene NetworkObject (NGO spawns it with the scene).
    /// </summary>
    public class LedgerTrial : TrialController
    {
        public enum P { Intro = 0, Inquiry = 1, Closing = 2, Reckoning = 3, Collection = 4, Opening = 5, Settlement = 6, BooksClosed = 7 }

        public const string Id = "masks_03_ledger";
        public LedgerConfig config;

        // ------------------------------------------------------------------ public replicated state (no secrets!)
        readonly NetworkVariable<byte> _variant = new NetworkVariable<byte>(0);
        readonly NetworkVariable<int> _round = new NetworkVariable<int>(0);
        readonly NetworkVariable<double> _phaseEnd = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _inquiryEnd = new NetworkVariable<double>(0);
        readonly NetworkVariable<int> _shownTotal = new NetworkVariable<int>(-1);
        readonly NetworkVariable<uint> _written = new NetworkVariable<uint>(0);
        readonly NetworkVariable<uint> _bells = new NetworkVariable<uint>(0);
        readonly NetworkVariable<uint> _out = new NetworkVariable<uint>(0);
        readonly NetworkVariable<uint> _opened = new NetworkVariable<uint>(0);   // slots physically opened (boxes)
        readonly NetworkVariable<uint> _traps = new NetworkVariable<uint>(0);    // visible tells (scratched locks)
        readonly NetworkVariable<int> _counter = new NetworkVariable<int>(0);    // the drums' resting value
        readonly NetworkVariable<int> _dir = new NetworkVariable<int>(0);        // last reckoning: +1 over, -1 short, 0 none
        readonly NetworkVariable<FixedString4096Bytes> _roster = new NetworkVariable<FixedString4096Bytes>();
        readonly NetworkVariable<int> _loupeRound = new NetworkVariable<int>(-1);
        readonly NetworkVariable<bool> _fast = new NetworkVariable<bool>(false);
        readonly NetworkVariable<bool> _humansOnlyOne = new NetworkVariable<bool>(false);

        public override string TrialId => Id;
        public override string TitleJP => "台帳";
        public override string TitleEN => "The Ledger";
        public override int Rank => 3;
        public override string SealId => Id;
        public override string HouseJP => "仮面";
        public override string HouseEN => "Masks";

        public static LedgerTrial Instance { get; private set; }
        public P PhaseP => (P)Phase;
        public LedgerVariant Variant => LedgerVariant.Unpack(_variant.Value);
        public int Round => _round.Value;
        public int ShownTotal => _shownTotal.Value;
        public uint WrittenMask => _written.Value;
        public uint BellMask => _bells.Value;
        public uint OutMask => _out.Value;
        public uint OpenedMask => _opened.Value;
        public uint TrapMask => _traps.Value;
        public int Counter => _counter.Value;
        public int LastDirection => _dir.Value;
        public bool LoupeUsedThisRound => _loupeRound.Value == _round.Value;
        public bool SingleHuman => _humansOnlyOne.Value;
        public float TimeLeft => (float)Math.Max(0, _phaseEnd.Value - ServerNow);
        public float InquiryLeft => (float)Math.Max(0, _inquiryEnd.Value - ServerNow);
        public LedgerConfig C => config != null ? config : (config = ScriptableObject.CreateInstance<LedgerConfig>());
        float Fast => _fast.Value ? C.fastScale : 1f;

        // ------------------------------------------------------------------ server state
        Deal _deal;
        bool _dealt;
        double _introStart;
        int _introBeat;
        readonly Dictionary<ulong, HashSet<int>> _readBy = new Dictionary<ulong, HashSet<int>>();
        readonly Dictionary<ulong, double> _doubleHold = new Dictionary<ulong, double>();
        readonly List<(double at, int gen, Action a)> _timeline = new List<(double, int, Action)>();
        int _gen;
        readonly HashSet<ulong> _synced = new HashSet<ulong>();
        readonly List<BoardEvt> _boardLog = new List<BoardEvt>();
        readonly List<(EvidencePayload e, int by)> _pinLog = new List<(EvidencePayload, int)>();
        int[] _npcBelief;
        double _inquiryStart;
        int _npcScript;
        bool _npcAsked;
        double _closingAt;

        struct BoardEvt { public BoardKind K; public ChatKind C; public int S, A, V1, V2; public string JP, EN; }

        // ================================================================== registration (loop variants)
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void RegisterVariants()
        {
            TrialVariants.Register(Id,
                new TrialVariant("closed", "裏帳", "Closed ledger", "締め高が伏せられている。手がかりが二つ増える。", "The total is hidden; two extra clues.", 1, 1f, "book"),
                new TrialVariant("forgery", "贋作", "Forgery", "書付のひとつは偽物。虫眼鏡で鑑定できる。", "One paper is forged; the loupe can tell.", 1, 1f, "mod"),
                new TrialVariant("interest", "利息", "Interest", "締めに失敗するたび、全員の借りが一万円増える。", "Every failed reckoning adds ¥10,000 to every debt.", 1, 0.8f, "mod"));
        }

        // ================================================================== spawn
        public override void OnNetworkSpawn()
        {
            Instance = this;
            LedgerClient.Reset();
            _roster.OnValueChanged += (a, b) => LedgerClient.SetRoster(b.ToString(), NetworkManager.LocalClientId);
            base.OnNetworkSpawn();
            LedgerClient.SetRoster(_roster.Value.ToString(), NetworkManager.LocalClientId);
            LedgerInteractable.AttachAll(this);
            LedgerHud.Create(this);
            LedgerRoom.Instance?.Bind(this);
            ClientEnter();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (Instance == this) Instance = null;
            LedgerHud.DestroyInstance();
        }

        protected override string PhaseName(int phase) => ((P)phase).ToString();

        protected override void ServerBegin()
        {
            LedgerArgs.Parse();
            _fast.Value = LedgerArgs.Fast;
            foreach (var v in PlayerVitals.All) if (v != null) { v.bleedOutSeconds = C.bleedOutSeconds; v.reviveHoldSeconds = C.reviveHoldSeconds; }
            _introStart = ServerNow;
            _introBeat = 0;
            ServerSetPhase((int)P.Intro);
            _phaseEnd.Value = ServerNow + C.introSeconds * (LedgerArgs.Fast ? 0.4f : 1f);
            ServerSetObjective("", "");
        }

        // ================================================================== server loop
        void Update()
        {
            if (!IsSpawned) return;
            if (IsServer) ServerTick();
            ClientTick();
        }

        void ServerTick()
        {
            double now = ServerNow;
            if (Finished) return;
            // timeline
            for (int i = 0; i < _timeline.Count; i++)
            {
                var t = _timeline[i];
                if (now < t.at) continue;
                _timeline.RemoveAt(i--);
                if (t.gen == _gen) t.a();
                if (Finished) return;
            }
            SyncLateJoiners();
            foreach (var v in PlayerVitals.All) if (v != null) { v.bleedOutSeconds = C.bleedOutSeconds; v.reviveHoldSeconds = C.reviveHoldSeconds; }

            switch (PhaseP)
            {
                case P.Intro: TickIntro(now); break;
                case P.Inquiry: TickInquiry(now); break;
                case P.Closing: TickClosing(now); break;
            }
            if (_dealt) TrackOuts();
        }

        void After(float seconds, Action a) => _timeline.Add((ServerNow + seconds, _gen, a));

        // ------------------------------------------------------------------ intro + deal
        void TickIntro(double now)
        {
            double t = now - _introStart;
            float k = LedgerArgs.Fast ? 0.4f : 1f;
            if (_introBeat == 0 && t >= 1.5 * k) { _introBeat = 1; Clerk(0); }
            if (!_dealt && t >= 2.5 && (AllPlayersSpawned() || t >= 7.0)) Deal();
            if (_introBeat == 1 && t >= 6.5 * k) { _introBeat = 2; Clerk(1); }
            if (_introBeat == 2 && t >= 11.5 * k) { _introBeat = 3; Clerk(2); }
            if (_introBeat == 3 && t >= 16.5 * k) { _introBeat = 4; Clerk(3); }
            if (now >= _phaseEnd.Value && _dealt) EnterInquiry(0);
        }

        bool AllPlayersSpawned()
        {
            foreach (var id in NetworkManager.ConnectedClientsIds)
                if (PlayerNetSync.ForClient(id) == null) return false;
            return NetworkManager.ConnectedClientsIds.Count > 0;
        }

        void Deal()
        {
            _dealt = true;
            var humans = PlayerNetSync.All.Where(p => p != null && p.Vitals != null && p.Vitals.IsAliveOrDowned)
                                          .OrderBy(p => p.Slot.Value).ThenBy(p => p.OwnerClientId).ToList();
            var names = humans.Select(p => string.IsNullOrWhiteSpace(p.DisplayName) ? "Survivor" : p.DisplayName).ToList();
            var ids = humans.Select(p => p.OwnerClientId).ToList();
            if (names.Count == 0) { names.Add("Survivor"); ids.Add(NetworkManager.ServerClientId); }

            LedgerVariant? force = LedgerArgs.Variant;
            if (force == null && TryLoopVariants(out var lv)) force = lv;
            int seed = LedgerArgs.Seed != 0 ? LedgerArgs.Seed : (int)(DateTime.UtcNow.Ticks & 0x7fffffff);
            _deal = Rig(seed, names, ids, force);
            _variant.Value = _deal.Variant.Pack();
            _roster.Value = new FixedString4096Bytes(Trunc4096(LedgerClient.PackRoster(_deal)));
            _shownTotal.Value = _deal.Variant.Closed ? -1 : _deal.Total;
            uint traps = 0; foreach (var s in _deal.TrapSlots) traps |= 1u << s;
            _traps.Value = traps;
            _humansOnlyOne.Value = names.Count <= 1;
            _npcBelief = new int[_deal.Count];
            for (int i = 0; i < _deal.Count; i++) _npcBelief[i] = -1;
            NetLog.Event("ledger", "deal " + LedgerRules.Describe(_deal)); // SERVER ONLY (contains secrets)
            for (int i = 0; i < _deal.Count; i++) SendPrivate(i);
        }

        /// <summary>Tests: pick a seed whose deal fits the scripted scenario (bots only; normal play uses the seed as is).</summary>
        Deal Rig(int seed, List<string> names, List<ulong> ids, LedgerVariant? force)
        {
            string scn = NetLaunchArgs.Bot ? (NetLaunchArgs.Scenario ?? "") : "";
            if (scn == "liar" || scn == "caught" || scn == "solo") force ??= new LedgerVariant();
            for (int k = 0; k < 4000; k++)
            {
                var d = LedgerRules.NewDeal(seed + k, names, ids, force, -1, scn == "solo" ? -2 : -2);
                if (!NetLaunchArgs.Bot || RigOk(d, scn)) { if (k > 0) NetLog.Event("ledger", $"rig '{scn}': seed {seed}+{k}"); return d; }
            }
            return LedgerRules.NewDeal(seed, names, ids, force);
        }

        /// <summary>A clean one-person paper settles i's debt, reachable by one person (not the double lock, not a trapped box).</summary>
        static bool SingleResolver(Deal d, int i) =>
            d.Ev.Any(e => e.Resolver && !e.Forged && e.A == i && e.B < 0 && e.Slot != LedgerSlots.Double && !d.TrapSlots.Contains(e.Slot));

        static bool RigOk(Deal d, string scn)
        {
            int humans = d.P.Count(p => !p.Npc);
            switch (scn)
            {
                case "liar":
                case "caught":
                    if (humans < 3) return true;
                    int w = d.P[1].Ward;
                    int gap = d.P[w].Principal - d.P[w].Decoy;
                    return gap > 0 && gap <= 3 && !d.P[w].Npc && SingleResolver(d, w) && d.TrapSlots.All(s => s != LedgerSlots.BoxFirst);
                case "solo":
                    var liar = d.P.FirstOrDefault(p => p.Liar);
                    return liar != null && liar.Ward == 0 && SingleResolver(d, 0) && d.P[0].Principal - d.P[0].Decoy <= 3;
                default: return true;
            }
        }

        bool TryLoopVariants(out LedgerVariant v)
        {
            v = default;
            var m = typeof(TrialController).GetMethod("HasVariant", new[] { typeof(string) });
            if (m == null) return false; // loop's variant system not in this build: roll our own
            bool H(string id) { try { return (bool)m.Invoke(this, new object[] { id }); } catch { return false; } }
            v = new LedgerVariant { Closed = H("closed"), Forgery = H("forgery"), Interest = H("interest") };
            return true;
        }

        static string Trunc4096(string s)
        {
            while (System.Text.Encoding.UTF8.GetByteCount(s) > 4000) s = s.Substring(0, s.Length - 8);
            return s;
        }

        void SendPrivate(int i)
        {
            var p = _deal.P[i];
            if (p.Npc || p.Out) return;
            var (a, b) = _deal.Readings(i);
            var (wa, wb) = _deal.Readings(p.Ward);
            PrivateRpc(i, a, b, p.Ward, _deal.Debt(p.Ward), wa, wb, _deal.Variant.Closed ? -1 : _deal.Total, _deal.Round,
                       RpcTarget.Single(p.ClientId, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams)]
        void PrivateRpc(int self, int a, int b, int ward, int wardDebt, int wardA, int wardB, int total, int round, RpcParams p)
        {
            LedgerClient.SetPrivate(self, a, b, ward, wardDebt, wardA, wardB, total, round);
            // Logged so the automated test can prove each client only ever received its own papers.
            NetLog.Event("ledger", $"private received: self={self} readings={a}/{b} ward={ward} wardDebt={wardDebt} total={total} round={round}");
        }

        // ------------------------------------------------------------------ inquiry
        void EnterInquiry(int round)
        {
            _gen++;
            _round.Value = round;
            _deal.Round = round;
            foreach (var pp in _deal.P) pp.Bell = false;
            _bells.Value = 0;
            _dir.Value = round == 0 ? 0 : _dir.Value;
            _counter.Value = 0;
            float secs = LedgerRules.InquirySeconds(round, _deal.Count, _deal.Variant, Fast);
            _inquiryStart = ServerNow;
            _inquiryEnd.Value = ServerNow + secs;
            _phaseEnd.Value = _inquiryEnd.Value;
            ServerSetPhase((int)P.Inquiry);
            ServerSetObjective("台帳に自分の借りを書き、呼び鈴を鳴らせ", "Write your own debt in the ledger, then ring the bell.");
            if (round == 0) { _npcScript = 0; _npcAsked = false; }
            else
            {
                // NPCs re-ring after a while; interest re-sends everyone's papers
                if (_deal.Variant.Interest) for (int i = 0; i < _deal.Count; i++) SendPrivate(i);
                Say(BoardKind.Clerk, -1, round == 2 ? "最後の締めでございます。" : "もう一度、お書き直しを。",
                    round == 2 ? "This is the final reckoning." : "Please write again.", true);
                if (_deal.Variant.Interest)
                    Say(BoardKind.Clerk, -1, "利息を一万円ずつ、頂戴いたしました。", "Interest of ¥10,000 has been added to every debt.", true);
            }
            NetLog.Event("ledger", $"inquiry round {round + 1} ({secs:F0}s)");
        }

        void TickInquiry(double now)
        {
            TickNpcs(now);
            if (ClosingReady()) { EnterClosing(); return; }
            if (now >= _inquiryEnd.Value) Reckon();
        }

        IEnumerable<int> StandingHumans()
        {
            for (int i = 0; i < _deal.Count; i++)
            {
                var p = _deal.P[i];
                if (p.Npc || p.Out) continue;
                var v = PlayerVitals.ForClient(p.ClientId);
                if (v != null && v.IsAlive) yield return i;
            }
        }

        bool ClosingReady()
        {
            int n = 0;
            foreach (var i in StandingHumans())
            {
                n++;
                var p = _deal.P[i];
                if (p.Entry < 0 || !p.Bell) return false;
            }
            return n > 0;
        }

        void EnterClosing()
        {
            ServerSetPhase((int)P.Closing);
            _closingAt = ServerNow;
            _phaseEnd.Value = ServerNow + C.closingCountdown * (_fast.Value ? 0.5f : 1f);
            ServerSetObjective("締めます", "Closing the books…");
            Say(BoardKind.Clerk, -1, "では、締めさせていただきます。", "Then I shall close the books.", true);
        }

        void TickClosing(double now)
        {
            TickNpcs(now);
            if (!ClosingReady())
            {
                ServerSetPhase((int)P.Inquiry);
                _phaseEnd.Value = _inquiryEnd.Value;
                ServerSetObjective("台帳に自分の借りを書き、呼び鈴を鳴らせ", "Write your own debt in the ledger, then ring the bell.");
                Say(BoardKind.Clerk, -1, "おや、お待ちになりますか。", "Ah — you wish to wait?", true);
                return;
            }
            if (now >= _phaseEnd.Value) Reckon();
        }

        // ------------------------------------------------------------------ NPC minds (server)
        void TickNpcs(double now)
        {
            if (_deal == null) return;
            double t = now - _inquiryStart;
            var npcs = _deal.P.Where(p => p.Npc && !p.Out).ToList();
            if (_round.Value == 0 && _npcScript < npcs.Count && t >= C.npcFirstLine * Fast + _npcScript * C.npcLineGap * Fast)
            {
                var n = npcs[_npcScript++];
                NpcStateWard(n.Index);
                int idx = n.Index;
                After(2.8f * Fast, () => NpcStateTicket(idx));
            }
            if (_round.Value == 0 && !_npcAsked && t >= C.npcAskAfter * Fast)
            {
                _npcAsked = true;
                foreach (var n in npcs)
                    if (LedgerRules.ClaimsAbout(_deal, n.Index).Count == 0)
                    {
                        NpcSay(n.Index, "誰か、私の控えを持っていないか？", "Does anyone hold my copy?");
                        break;
                    }
            }
            float bellAfter = C.npcBellAfter * Fast * (_round.Value == 0 ? 1f : 0.3f);
            foreach (var n in npcs)
            {
                if (t >= bellAfter && !n.Bell)
                {
                    n.Bell = true; n.Entry = LedgerRules.NpcEntry(_deal, n.Index);
                    PublishMasks();
                }
            }
            CheckNpcBeliefs();
        }

        void NpcStateWard(int npc)
        {
            var n = _deal.P[npc];
            int v = LedgerRules.NpcWardClaim(_deal, npc);
            LedgerRules.AddClaim(_deal, npc, n.Ward, v, ServerNow);
            string w = _deal.P[n.Ward].Name;
            Board(BoardKind.Npc, ChatKind.AskWard, npc, n.Ward, v, 0,
                  $"{w}さんの控えは、私が持っている。{v}万円だ。", $"I hold {w}'s copy. {w} owes {LedgerClient.MoneyEN(v)}.", true);
        }

        void NpcStateTicket(int npc)
        {
            if (_deal.P[npc].Out) return;
            var (a, b) = _deal.Readings(npc);
            Board(BoardKind.Npc, ChatKind.AskTicket, npc, -1, a, b,
                  $"私の札は…{a}万か、{b}万。にじんで読めない。", $"My ticket reads… {LedgerClient.MoneyEN(a)} or {LedgerClient.MoneyEN(b)}. The ink has run.", true);
        }

        void CheckNpcBeliefs()
        {
            if (_npcBelief == null) return;
            for (int i = 0; i < _deal.Count; i++)
            {
                var p = _deal.P[i];
                if (!p.Npc || p.Out) continue;
                int b = LedgerRules.NpcBelief(_deal, i);
                bool informed = LedgerRules.ClaimsAbout(_deal, i).Count > 0 || _deal.Pinned.Count > 0;
                if (_npcBelief[i] >= 0 && b != _npcBelief[i] && informed)
                    NpcSay(i, $"……そうか。私の借りは{b}万円か。", $"…I see. So I owe {LedgerClient.MoneyEN(b)}.");
                _npcBelief[i] = informed ? b : -1;
                if (p.Bell) p.Entry = LedgerRules.NpcEntry(_deal, i);
            }
        }

        void NpcSay(int npc, string jp, string en) => Board(BoardKind.Npc, ChatKind.Yes, npc, -1, 0, 0, jp, en, true);

        // ------------------------------------------------------------------ reckoning
        void Reckon()
        {
            _gen++;
            // NPC lines
            foreach (var p in _deal.P) if (p.Npc && !p.Out) p.Entry = LedgerRules.NpcEntry(_deal, p.Index);
            var res = LedgerRules.Reckon(_deal);
            var r = new System.Random(_deal.Seed * 31 + _deal.Round);
            var order = Enumerable.Range(0, _deal.Count).OrderBy(_ => r.Next()).Select(i => res.Lines[i]).ToArray();
            ServerSetPhase((int)P.Reckoning);
            ServerSetObjective("締め", "The reckoning.");
            float roll = order.Length * C.perLineRoll + C.rollTail;
            double start = ServerNow + 0.8;
            _phaseEnd.Value = start + roll;
            ReckonRpc(order, _deal.Variant.Closed ? -1 : res.Target, res.Sum, start, C.perLineRoll);
            NetLog.Event("ledger", $"RECKON round {_deal.Round + 1}: sum={res.Sum} target={res.Target} exact={res.Exact} lines=[{string.Join(",", res.Lines)}] collected=[{string.Join(",", res.Collected)}]");
            After((float)(roll + 0.8), () =>
            {
                _counter.Value = res.Sum;
                if (res.Exact) EnterOpening(res);
                else EnterCollection(res);
            });
        }

        void EnterOpening(ReckonResult res)
        {
            _dir.Value = 0;
            ServerSetPhase((int)P.Opening);
            ServerSetObjective("金庫が開く", "The vault is opening.");
            _phaseEnd.Value = ServerNow + C.openSeconds;
            Clerk(5);
            OpenVaultRpc();
            After(C.openSeconds, () => EnterSettlement(res));
        }

        void EnterSettlement(ReckonResult res)
        {
            ServerSetPhase((int)P.Settlement);
            var transfers = LedgerRules.Settle(_deal, res.Lines);
            RevealRpc(MakeReveal(res.Lines, transfers, true));
            var net = LedgerRules.NetDays(_deal.Count, transfers);
            for (int i = 0; i < _deal.Count; i++)
            {
                var p = _deal.P[i];
                if (p.Npc || net[i] == 0) continue;
                GraceRpc(net[i], RpcTarget.Single(p.ClientId, RpcTargetUse.Temp));
            }
            NetLog.Event("ledger", $"SETTLE transfers=[{string.Join(", ", transfers.Select(t => $"{t.From}->{t.To}:{t.Days}"))}] net=[{string.Join(",", net)}]");
            foreach (var t in transfers)
            {
                var to = _deal.P[t.To];
                if (to.Npc && _deal.P[t.From].Npc == false)
                    After(3f, () => NpcSay(t.To, "……悪く思うなよ。", "…Don't take it personally."));
                else if (!to.Npc && _deal.P[t.From].Npc)
                {
                    int from = t.From;
                    After(3.5f, () => NpcSay(from, "……あんただったのか。", "…So it was you."));
                }
            }
            _phaseEnd.Value = ServerNow + C.settlementSeconds;
            ServerSetObjective("精算", "Settlement.");
            After(C.settlementSeconds, () => ServerClear("金庫が開いた。帳簿は合った。", "The vault opened. The books balanced."));
        }

        RevealPayload MakeReveal(int[] lines, List<Transfer> transfers, bool opened)
        {
            int n = _deal.Count;
            var rv = new RevealPayload
            {
                Debt = new int[n], Line = lines.ToArray(), Ward = new int[n], ReadA = new int[n], ReadB = new int[n], Liar = new bool[n],
                TFrom = transfers.Select(t => t.From).ToArray(), TTo = transfers.Select(t => t.To).ToArray(), TDays = transfers.Select(t => t.Days).ToArray(),
                Opened = opened, Total = _deal.Total,
            };
            for (int i = 0; i < n; i++)
            {
                rv.Debt[i] = _deal.Debt(i); rv.Ward[i] = _deal.P[i].Ward;
                var (a, b) = _deal.Readings(i); rv.ReadA[i] = a; rv.ReadB[i] = b;
                rv.Liar[i] = _deal.P[i].Liar && !_deal.P[i].Confessed;
            }
            return rv;
        }

        void EnterCollection(ReckonResult res)
        {
            _dir.Value = res.Direction;
            ServerSetPhase((int)P.Collection);
            ServerSetObjective(res.Direction > 0 ? "合わない — 多すぎる" : "合わない — 足りない", res.Direction > 0 ? "It doesn't balance — too much." : "It doesn't balance — too little.");
            Clerk(4);
            CollectRpc(res.Collected.ToArray(), res.Direction);
            _phaseEnd.Value = ServerNow + C.collectionDark + C.collectionAfter;
            After(C.collectionDark * 0.6f, () =>
            {
                foreach (var i in res.Collected)
                {
                    var p = _deal.P[i];
                    if (p.Npc) { p.Out = true; NetLog.Event("ledger", $"collected NPC {p.Name}"); continue; }
                    var v = PlayerVitals.ForClient(p.ClientId);
                    if (v == null) continue;
                    if (v.State == VitalState.Alive) v.ServerDown("取り立て collection");
                    else if (v.State == VitalState.Downed) v.ServerKill("取り立て collection");
                    NetLog.Event("ledger", $"collected client{p.ClientId} ({p.Name}) -> {v.State}");
                }
                TrackOuts();
            });
            After(C.collectionDark + C.collectionAfter, () =>
            {
                LedgerRules.AfterFailedReckoning(_deal);
                if (_deal.Round >= LedgerRules.Reckonings) BooksClosed();
                else EnterInquiry(_deal.Round);
            });
        }

        void BooksClosed()
        {
            _gen++;
            ServerSetPhase((int)P.BooksClosed);
            ServerSetObjective("", "");
            Clerk(6);
            var lines = Enumerable.Range(0, _deal.Count).Select(i => LedgerRules.LineOf(_deal, i)).ToArray();
            RevealRpc(MakeReveal(lines, new List<Transfer>(), false));
            BooksClosedRpc();
            After(2.5f, () => { foreach (var v in PlayerVitals.All) if (v != null) v.ServerKill("帳簿が閉じられた books closed"); });
            After(C.booksClosedSeconds, () => ServerFail("三度の締めは合わなかった。帳簿は閉じられた。", "Three reckonings failed. The books were closed."));
        }

        void TrackOuts()
        {
            if (_deal == null) return;
            bool changed = false;
            int humansIn = 0;
            for (int i = 0; i < _deal.Count; i++)
            {
                var p = _deal.P[i];
                if (p.Npc || p.Out) continue;
                var v = PlayerVitals.ForClient(p.ClientId);
                bool gone = v == null || !v.IsAliveOrDowned;
                if (gone) { p.Out = true; changed = true; NetLog.Event("ledger", $"{p.Name} is out (line = truth)"); }
                else humansIn++;
            }
            if (changed || _out.Value != OutBits()) PublishMasks();
            if (humansIn == 0 && !Finished && PhaseP != P.BooksClosed && PhaseP != P.Settlement && PhaseP != P.Opening)
            {
                _gen++;
                ServerSetPhase((int)P.BooksClosed);
                After(3f, () => ServerFail("誰も残らなかった。", "No one was left."));
            }
        }

        uint OutBits() { uint m = 0; for (int i = 0; i < _deal.Count; i++) if (_deal.P[i].Out) m |= 1u << i; return m; }

        void PublishMasks()
        {
            uint w = 0, b = 0;
            for (int i = 0; i < _deal.Count; i++)
            {
                if (_deal.P[i].Entry >= 0) w |= 1u << i;
                if (_deal.P[i].Bell) b |= 1u << i;
            }
            _written.Value = w; _bells.Value = b; _out.Value = OutBits();
        }

        // ================================================================== client → server requests
        public void LocalWrite(int value) => WriteRpc(value);
        public void LocalBell(bool on) => BellRpc(on);
        public void LocalChat(ChatKind k, int about, int v1, int v2) => ChatRpc((byte)k, about, v1, v2);
        public void LocalExamine(int slot) => ExamineRpc(slot);
        public void LocalDoubleHold(bool holding) => DoubleHoldRpc(holding);
        public void LocalPin(int evId) => PinRpc(evId);
        public void LocalAuthenticate(int evId) => LoupeRpc(evId);

        bool Sender(RpcParams p, out int idx, out PlayerVitals v)
        {
            ulong id = p.Receive.SenderClientId;
            idx = _deal != null ? _deal.IndexOfClient(id) : -1;
            v = PlayerVitals.ForClient(id);
            return idx >= 0 && !_deal.P[idx].Out && v != null && v.IsAlive;
        }

        bool InReach(PlayerVitals v, Transform point, float reach) =>
            point == null || (v.transform.position - point.position).magnitude <= reach + 0.6f;

        bool CanAct => PhaseP == P.Inquiry || PhaseP == P.Closing;

        [Rpc(SendTo.Server)]
        void WriteRpc(int value, RpcParams p = default)
        {
            if (!CanAct || !Sender(p, out int i, out var v)) return;
            if (!InReach(v, LedgerRoom.Instance?.Desk, C.deskReach)) { Toast(p, "台帳から遠すぎる", "You're too far from the ledger."); return; }
            value = Mathf.Clamp(value, 0, LedgerRules.MaxEntry);
            _deal.P[i].Entry = value;
            PublishMasks();
            WriteAckRpc(value, RpcTarget.Single(p.Receive.SenderClientId, RpcTargetUse.Temp));
            NetLog.Event("ledger", $"client{p.Receive.SenderClientId} wrote a line"); // value stays secret in the log too
        }

        [Rpc(SendTo.SpecifiedInParams)]
        void WriteAckRpc(int value, RpcParams p)
        {
            LedgerClient.MyEntry = value;
            LedgerClient.Notify();
            GameHUD.Instance?.Toast($"台帳に {value}万円 と書いた", $"You wrote {LedgerClient.MoneyEN(value)} in the ledger.");
        }

        [Rpc(SendTo.Server)]
        void BellRpc(bool on, RpcParams p = default)
        {
            if (!CanAct || !Sender(p, out int i, out var v)) return;
            if (!InReach(v, LedgerRoom.Instance?.Bell, C.deskReach)) return;
            if (on && _deal.P[i].Entry < 0) { Toast(p, "先に台帳に記帳を", "Write your line in the ledger first."); return; }
            _deal.P[i].Bell = on;
            PublishMasks();
            BellFxRpc(i, on);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void BellFxRpc(int who, bool on)
        {
            if (on) LedgerRoom.Instance?.RingBell();
            if (who != LedgerClient.MyIndex)
                GameHUD.Instance?.Toast(on ? $"{LedgerClient.NameOf(who)}が呼び鈴を鳴らした" : $"{LedgerClient.NameOf(who)}が呼び鈴を止めた",
                                        on ? $"{LedgerClient.NameOf(who)} rang the bell." : $"{LedgerClient.NameOf(who)} un-rang the bell.", 2f);
            else { LedgerClient.MyBell = on; LedgerClient.Notify(); }
        }

        void Toast(RpcParams p, string jp, string en) => ToastRpc(jp, en, RpcTarget.Single(p.Receive.SenderClientId, RpcTargetUse.Temp));

        [Rpc(SendTo.SpecifiedInParams)]
        void ToastRpc(string jp, string en, RpcParams p) => GameHUD.Instance?.Toast(jp, en, 3f);

        // ------------------------------------------------------------------ evidence
        [Rpc(SendTo.Server)]
        void ExamineRpc(int slot, RpcParams p = default)
        {
            if (!CanAct && PhaseP != P.Intro) return;
            if (_deal == null || !Sender(p, out int i, out var v)) return;
            if (slot < 0 || slot >= LedgerSlots.Count) return;
            if (!InReach(v, LedgerRoom.Instance?.SlotPoint(slot), C.evidenceReach)) return;
            ulong id = p.Receive.SenderClientId;
            if (slot == LedgerSlots.Double && (_opened.Value & (1u << slot)) == 0)
            {
                // two keys: needs a second standing player holding the other lock (solo: the long hold was enough)
                bool solo = StandingHumans().Count() <= 1;
                bool partner = _doubleHold.Any(kv => kv.Key != id && ServerNow - kv.Value >= C.doubleOverlap - 0.6);
                if (!solo && !partner) { Toast(p, "鍵が二つある。もう一人が必要だ", "There are two locks. It needs a second pair of hands."); return; }
            }
            if (_deal.TrapSlots.Contains(slot) && (_opened.Value & (1u << slot)) == 0)
            {
                _opened.Value |= 1u << slot;
                v.ServerDown("貸金庫の罠 snap trap");
                TrapFxRpc(slot);
                NetLog.Event("ledger", $"client{id} sprang the trap in slot {slot}");
                return;
            }
            if (LedgerSlots.IsBox(slot) || slot == LedgerSlots.Double || slot == LedgerSlots.Hatch) _opened.Value |= 1u << slot;
            var e = _deal.EvidenceAt(slot);
            if (slot == LedgerSlots.Double)
                foreach (var kv in _doubleHold.ToList()) { if (e != null) SendEvidence(kv.Key, e); }
            if (e == null) { EmptyRpc(slot, RpcTarget.Single(id, RpcTargetUse.Temp)); return; }
            SendEvidence(id, e);
            NetLog.Event("ledger", $"client{id} read slot {slot}");
        }

        void SendEvidence(ulong client, Evidence e)
        {
            if (!_readBy.TryGetValue(client, out var set)) _readBy[client] = set = new HashSet<int>();
            set.Add(e.Id);
            EvidenceRpc(Payload(e), RpcTarget.Single(client, RpcTargetUse.Temp));
        }

        EvidencePayload Payload(Evidence e)
        {
            var t = LedgerRules.EvidenceText(_deal, e);
            byte seal = e.Forged ? (byte)2 : (byte)((e.Id * 7 + _deal.Seed) % 3 == 0 ? 1 : 0);
            return new EvidencePayload
            {
                Id = e.Id, Slot = e.Slot, A = e.A, B = e.B, N = e.N, Kind = (byte)e.Kind, Flag = e.Flag, Seal = seal,
                TitleJP = new FixedString128Bytes(t.titleJP), TitleEN = new FixedString128Bytes(t.titleEN),
                JP = new FixedString512Bytes(t.jp), EN = new FixedString512Bytes(t.en),
            };
        }

        [Rpc(SendTo.SpecifiedInParams)]
        void EvidenceRpc(EvidencePayload e, RpcParams p)
        {
            LedgerClient.AddRead(e);
            NetLog.Event("ledger", $"evidence received: #{e.Id} slot={e.Slot} kind={(EvKind)e.Kind}");
        }

        [Rpc(SendTo.SpecifiedInParams)]
        void EmptyRpc(int slot, RpcParams p)
        {
            var (jp, en) = LedgerSlots.Place(slot);
            GameHUD.Instance?.Toast($"{jp}：めぼしいものはない", $"{en}: nothing of use.");
        }

        [Rpc(SendTo.ClientsAndHost)]
        void TrapFxRpc(int slot)
        {
            LedgerRoom.Instance?.TrapSnap(slot);
            RigLink.Shake(0.5f, 0.4f);
        }

        [Rpc(SendTo.Server)]
        void DoubleHoldRpc(bool holding, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (!holding) { _doubleHold.Remove(id); return; }
            if (!CanAct || !Sender(p, out _, out var v)) return;
            if (!InReach(v, LedgerRoom.Instance?.SlotPoint(LedgerSlots.Double), C.evidenceReach)) return;
            _doubleHold[id] = ServerNow;
        }

        [Rpc(SendTo.Server)]
        void PinRpc(int evId, RpcParams p = default)
        {
            if (_deal == null || Finished) return;
            ulong id = p.Receive.SenderClientId;
            int i = _deal.IndexOfClient(id);
            if (!_readBy.TryGetValue(id, out var set) || !set.Contains(evId)) return;
            if (_deal.Pinned.Contains(evId)) return;
            var e = _deal.Ev.FirstOrDefault(x => x.Id == evId);
            if (e == null) return;
            _deal.Pinned.Add(evId);
            var pl = Payload(e);
            _pinLog.Add((pl, i));
            PinBroadcastRpc(pl, i);
            LedgerRules.UpdateTrustFromPins(_deal);
            CheckNpcBeliefs();
            NetLog.Event("ledger", $"client{id} pinned evidence #{evId}");
        }

        [Rpc(SendTo.ClientsAndHost)]
        void PinBroadcastRpc(EvidencePayload e, int by)
        {
            LedgerClient.AddPinned(e, by);
            LedgerClient.AddBoard(new BoardLine { Kind = BoardKind.Pin, Speaker = by, About = e.Id, JP = e.JP.ToString(), EN = e.EN.ToString(), Time = Time.time });
            GameHUD.Instance?.Toast($"{LedgerClient.NameOf(by)}が伝言板に掲示した", $"{LedgerClient.NameOf(by)} pinned a paper to the board.");
        }

        [Rpc(SendTo.Server)]
        void LoupeRpc(int evId, RpcParams p = default)
        {
            if (!CanAct || !_deal.Variant.Forgery || !Sender(p, out int i, out var v)) return;
            if (_loupeRound.Value == _round.Value) { Toast(p, "虫眼鏡はこの締めでは使用済み", "The loupe has been used this round."); return; }
            if (!InReach(v, LedgerRoom.Instance?.Loupe, C.deskReach)) return;
            if (!_deal.Pinned.Contains(evId)) return;
            var e = _deal.Ev.First(x => x.Id == evId);
            _loupeRound.Value = _round.Value;
            AuthRpc(evId, !e.Forged, i);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void AuthRpc(int evId, bool genuine, int by)
        {
            LedgerClient.Authentic[evId] = genuine;
            LedgerClient.AddBoard(new BoardLine
            {
                Kind = BoardKind.Auth, Speaker = by, About = evId, V1 = genuine ? 1 : 0, Time = Time.time,
                JP = genuine ? "鑑定：本物" : "鑑定：偽物！", EN = genuine ? "Loupe: genuine." : "Loupe: FORGED!",
            });
            GameHUD.Instance?.Toast(genuine ? "鑑定の結果、本物だった" : "鑑定の結果、偽物だった！", genuine ? "The loupe says: genuine." : "The loupe says: forged!");
        }

        // ------------------------------------------------------------------ quick-chat
        [Rpc(SendTo.Server)]
        void ChatRpc(byte kind, int about, int v1, int v2, RpcParams p = default)
        {
            if (_deal == null || Finished) return;
            ulong id = p.Receive.SenderClientId;
            int s = _deal.IndexOfClient(id);
            var vit = PlayerVitals.ForClient(id);
            if (s < 0 || vit == null || !vit.IsAliveOrDowned) return; // onlookers / Shades stay silent
            var k = (ChatKind)kind;
            bool needsAbout = k == ChatKind.DebtClaim || k == ChatKind.HoldCopy || k == ChatKind.Trust || k == ChatKind.Accuse || k == ChatKind.AskWard || k == ChatKind.AskTicket;
            if (needsAbout && (about < 0 || about >= _deal.Count || about == s)) return;
            v1 = Mathf.Clamp(v1, 0, LedgerRules.MaxEntry); v2 = Mathf.Clamp(v2, 0, LedgerRules.MaxEntry);
            var (jp, en) = ChatText(k, s, about, v1, v2);
            Board(BoardKind.Chat, k, s, about, v1, v2, jp, en, true);
            if (k == ChatKind.DebtClaim || k == ChatKind.TotalGuess) LedgerRules.AddClaim(_deal, s, k == ChatKind.TotalGuess ? -1 : about, v1, ServerNow);
            NpcReact(k, s, about, v1, v2);
        }

        (string jp, string en) ChatText(ChatKind k, int s, int about, int v1, int v2)
        {
            string X = about >= 0 && about < _deal.Count ? _deal.P[about].Name : "";
            switch (k)
            {
                case ChatKind.DebtClaim: return ($"{X}さんの借りは{v1}万円です。", $"{X} owes {LedgerClient.MoneyEN(v1)}.");
                case ChatKind.Readings: return ($"私の札は{v1}万か{v2}万です。", $"My ticket reads {LedgerClient.MoneyEN(v1)} or {LedgerClient.MoneyEN(v2)}.");
                case ChatKind.HoldCopy: return ($"{X}さんの控えを持っています。", $"I hold {X}'s copy.");
                case ChatKind.WhoHasMine: return ("私の控えを持っているのは誰？", "Who holds my copy?");
                case ChatKind.TotalGuess: return ($"締め高は{v1}万円だと思う。", $"I think the total is {LedgerClient.MoneyEN(v1)}.");
                case ChatKind.Trust: return ($"{X}さんを信じます。", $"I trust {X}.");
                case ChatKind.Accuse: return ($"{X}さんは嘘をついている！", $"{X} is lying!");
                case ChatKind.CheckEvidence: return ("証拠を確かめよう。", "Let's check the evidence.");
                case ChatKind.Wait: return ("待って、まだ締めないで。", "Wait — don't close yet.");
                case ChatKind.Close: return ("締めよう。", "Let's close the books.");
                case ChatKind.Yes: return ("はい。", "Yes.");
                case ChatKind.No: return ("いいえ。", "No.");
                case ChatKind.AskWard: return ($"{X}さん、誰の控えを持っていますか？", $"{X}, whose copy do you hold?");
                case ChatKind.AskTicket: return ($"{X}さん、あなたの札には何と？", $"{X}, what does your ticket say?");
            }
            return ("", "");
        }

        void NpcReact(ChatKind k, int s, int about, int v1, int v2)
        {
            switch (k)
            {
                case ChatKind.DebtClaim:
                    if (about >= 0 && _deal.P[about].Npc && !_deal.P[about].Out)
                    {
                        var (a, b) = _deal.Readings(about);
                        int npc = about, val = v1;
                        if (val != a && val != b)
                            After(1.4f, () => NpcSay(npc, $"そんなはずはない。私の札は{a}万か{b}万だ。", $"That can't be. My ticket reads {LedgerClient.MoneyEN(a)} or {LedgerClient.MoneyEN(b)}."));
                        else
                            After(1.4f, () => { NpcSay(npc, $"わかった。{val}万円だな。", $"All right. {LedgerClient.MoneyEN(val)}, then."); CheckNpcBeliefs(); });
                    }
                    break;
                case ChatKind.WhoHasMine:
                {
                    int g = _deal.P[s].Guarantor;
                    if (g >= 0 && _deal.P[g].Npc && !_deal.P[g].Out) { int gg = g; After(1.6f, () => NpcStateWard(gg)); }
                    break;
                }
                case ChatKind.AskWard:
                    if (_deal.P[about].Npc && !_deal.P[about].Out) { int n = about; After(1.4f, () => NpcStateWard(n)); }
                    break;
                case ChatKind.AskTicket:
                    if (_deal.P[about].Npc && !_deal.P[about].Out) { int n = about; After(1.4f, () => NpcStateTicket(n)); }
                    break;
                case ChatKind.Accuse:
                    if (_deal.P[about].Npc && !_deal.P[about].Out)
                    {
                        int n = about;
                        var o = LedgerRules.Accuse(_deal, s, n, ServerNow, out bool contradicted);
                        NetLog.Event("ledger", $"accuse {s}->{n}: {o} contradicted={contradicted}");
                        After(1.6f, () =>
                        {
                            switch (o)
                            {
                                case LedgerRules.AccuseOutcome.Confessed:
                                    int w = _deal.P[n].Ward, d = _deal.Debt(w);
                                    Board(BoardKind.Npc, ChatKind.DebtClaim, n, w, d, 0,
                                          $"……悪かった。{_deal.P[w].Name}さんの借りは、本当は{d}万円だ。", $"…I'm sorry. {_deal.P[w].Name} really owes {LedgerClient.MoneyEN(d)}.", true);
                                    CheckNpcBeliefs();
                                    break;
                                case LedgerRules.AccuseOutcome.Offended: NpcSay(n, "証拠もないのに、よく言えるな。", "You've no proof."); break;
                                case LedgerRules.AccuseOutcome.NoClaim: NpcSay(n, "何の話だ？", "What are you talking about?"); break;
                                default: NpcSay(n, "その紙がおかしいんだ。私は嘘をついていない。", "That paper is wrong. I'm not lying."); break;
                            }
                        });
                    }
                    break;
                case ChatKind.Close:
                    foreach (var p in _deal.P.Where(x => x.Npc && !x.Out).Take(1)) { int n = p.Index; After(1.2f, () => NpcSay(n, "ああ、締めよう。", "Yes. Let's close.")); }
                    break;
            }
        }

        // ------------------------------------------------------------------ board / speech broadcast
        void Board(BoardKind kind, ChatKind chat, int speaker, int about, int v1, int v2, string jp, string en, bool subtitle)
        {
            if (_deal != null && (kind == BoardKind.Npc) && (chat == ChatKind.AskWard || chat == ChatKind.DebtClaim) && about >= 0)
            { /* claim already registered by the caller where it matters */ }
            _boardLog.Add(new BoardEvt { K = kind, C = chat, S = speaker, A = about, V1 = v1, V2 = v2, JP = jp, EN = en });
            BoardRpc((byte)kind, (byte)chat, speaker, about, v1, v2, jp, en, subtitle);
        }

        void Say(BoardKind kind, int speaker, string jp, string en, bool subtitle) => Board(kind, ChatKind.Yes, speaker, -1, 0, 0, jp, en, subtitle);

        [Rpc(SendTo.ClientsAndHost)]
        void BoardRpc(byte kind, byte chat, int speaker, int about, int v1, int v2, string jp, string en, bool subtitle) =>
            ClientBoard(kind, chat, speaker, about, v1, v2, jp, en, subtitle);

        [Rpc(SendTo.SpecifiedInParams)]
        void BoardReplayRpc(byte kind, byte chat, int speaker, int about, int v1, int v2, string jp, string en, RpcParams p) =>
            ClientBoard(kind, chat, speaker, about, v1, v2, jp, en, false);

        [Rpc(SendTo.SpecifiedInParams)]
        void PinReplayRpc(EvidencePayload e, int by, RpcParams p) => LedgerClient.AddPinned(e, by);

        void ClientBoard(byte kind, byte chat, int speaker, int about, int v1, int v2, string jp, string en, bool subtitle)
        {
            var l = new BoardLine { Kind = (BoardKind)kind, Chat = (ChatKind)chat, Speaker = speaker, About = about, V1 = v1, V2 = v2, JP = jp, EN = en, Time = Time.time };
            LedgerClient.AddBoard(l);
            if (!subtitle) return;
            string who = l.Kind == BoardKind.Clerk ? "番頭  CLERK" : SpeakerLabel(speaker);
            Subtitles.Say(who, jp, en, Mathf.Clamp(2.2f + en.Length * 0.045f, 3f, 6.5f));
            if (l.Kind == BoardKind.Npc) LedgerRoom.Instance?.NpcTalk(speaker);
        }

        static string SpeakerLabel(int i)
        {
            if (i < 0 || i >= LedgerClient.Roster.Count) return "";
            var r = LedgerClient.Roster[i];
            if (r.Npc && r.NpcId >= 0 && r.NpcId < LedgerRules.NpcNames.Length) return $"{LedgerRules.NpcNames[r.NpcId].jp}  {r.Name}";
            return r.Name;
        }

        void SyncLateJoiners()
        {
            foreach (var ps in PlayerNetSync.All)
            {
                if (ps == null || ps.IsOwnedByServer && NetworkManager.IsHost && _synced.Contains(ps.OwnerClientId)) continue;
                ulong id = ps.OwnerClientId;
                if (_synced.Contains(id)) continue;
                _synced.Add(id);
                if (id == NetworkManager.ServerClientId) continue; // the host saw everything live
                var t = RpcTarget.Single(id, RpcTargetUse.Temp);
                foreach (var b in _boardLog) BoardReplayRpc((byte)b.K, (byte)b.C, b.S, b.A, b.V1, b.V2, b.JP, b.EN, RpcTarget.Single(id, RpcTargetUse.Temp));
                foreach (var pin in _pinLog) PinReplayRpc(pin.e, pin.by, RpcTarget.Single(id, RpcTargetUse.Temp));
            }
        }

        // ------------------------------------------------------------------ the Clerk
        static readonly string[,] ClerkLines =
        {
            { "いらっしゃいませ。皆さまには、それぞれ当店への借りがございます。", "Welcome. Each of you owes this house something." },                       // 0
            { "台帳に、ご自分の借りをお書きください。合計が合えば、金庫は開きます。", "Write your own debt in the ledger. If the total balances, the vault will open." }, // 1
            { "多く書かれた方には、その差額をお支払いします。……少なく書かれた方の懐から。", "Anyone who writes more than they owe will be paid the difference… out of the pockets of those who wrote less." }, // 2
            { "一日、一万円。当店の相場でございます。", "One day, ten thousand yen. That is the rate in this house." },                                    // 3
            { "合いませんな。……取り立てを。", "It doesn't balance… Collect." },                                                                         // 4
            { "毎度ありがとうございます。", "Thank you for your custom." },                                                                              // 5
            { "本日の帳簿は、これにて締めさせていただきます。", "The books for tonight are now closed." },                                              // 6
        };

        void Clerk(int line) => Say(BoardKind.Clerk, -1, ClerkLines[line, 0], ClerkLines[line, 1], true);

        // ================================================================== presentation RPCs
        [Rpc(SendTo.ClientsAndHost)]
        void ReckonRpc(int[] shuffledLines, int target, int sum, double startAt, float perLine)
        {
            LedgerRoom.Instance?.PlayReckoning(this, shuffledLines, startAt, perLine);
            LedgerHud.Instance?.ShowReckoning(shuffledLines, target, sum, startAt, perLine);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void CollectRpc(int[] collected, int dir)
        {
            LedgerRoom.Instance?.PlayCollection(dir, C.collectionDark);
            LedgerHud.Instance?.ShowCollection(collected, dir);
            RigLink.Shake(0.35f, 0.6f);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void OpenVaultRpc()
        {
            LedgerRoom.Instance?.PlayOpen();
            LedgerHud.Instance?.ShowOpened();
        }

        [Rpc(SendTo.ClientsAndHost)]
        void BooksClosedRpc()
        {
            LedgerRoom.Instance?.PlayBooksClosed();
            GameHUD.Instance?.FadeTo(0.92f, 2.4f, 0.4f);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void RevealRpc(RevealPayload r)
        {
            LedgerClient.Reveal = r;
            LedgerClient.Notify();
            LedgerHud.Instance?.ShowSettlement(r);
            NetLog.Event("ledger", $"reveal: opened={r.Opened} total={r.Total} transfers={r.TDays?.Length ?? 0}");
        }

        [Rpc(SendTo.SpecifiedInParams)]
        void GraceRpc(int delta, RpcParams p)
        {
            int applied = LedgerGraceAdapter.Apply(this, delta);
            GameHUD.Instance?.Toast(delta > 0 ? $"台帳の差額 +{applied}日" : $"台帳の差額 {applied}日",
                                    delta > 0 ? $"The ledger paid you {applied} day(s) of Grace." : $"The ledger took {-applied} day(s) of your Grace.", 4f);
            NetLog.Event("ledger", $"grace transfer {delta:+#;-#;0} applied={applied} now={Grace.Days}");
        }

        // ================================================================== client side
        void ClientEnter()
        {
            var hud = GameHUD.Instance;
            if (hud != null && Elapsed < 3f)
            {
                hud.SetBlack(1f);
                hud.FadeTo(0f, 3.2f, 0.8f);
                hud.Hint("ledger.talk", "「話す」で申告や質問ができる", "Use TALK to make claims and ask questions.");
                hud.Hint("ledger.board", "伝言板に、誰が何を言ったかが残る", "The board keeps track of who said what.");
            }
        }

        uint _seenOpened, _seenOut;
        int _seenRound = -1;
        void ClientTick()
        {
            if (NetLaunchArgs.Bot) LedgerBot.Ensure(this);
            var room = LedgerRoom.Instance;
            if (room != null)
            {
                if (_opened.Value != _seenOpened) { room.SetOpenedSlots(_opened.Value); _seenOpened = _opened.Value; }
                if (_out.Value != _seenOut) { room.SetOut(_out.Value); _seenOut = _out.Value; }
                room.SetTarget(_shownTotal.Value, Variant.Closed);
                if (_round.Value != _seenRound && PhaseP == P.Inquiry) { _seenRound = _round.Value; room.ResetCounter(); }
                room.SetLamps(PhaseP == P.Collection || (PhaseP == P.Inquiry && _round.Value > 0) ? _dir.Value : 0, PhaseP == P.Opening || PhaseP == P.Settlement);
            }
        }

        // ================================================================== HUD readouts
        public override void GetReadouts(List<Readout> list)
        {
            var ph = PhaseP;
            if (ph == P.Inquiry || ph == P.Closing)
                list.Add(new Readout("締めまで", "Reckoning in", Clock(ph == P.Closing ? TimeLeft : InquiryLeft), InquiryLeft < 30f || ph == P.Closing));
            list.Add(new Readout("締め高", "Total", _shownTotal.Value >= 0 ? $"{_shownTotal.Value}万円" : "？？"));
            list.Add(new Readout("締め", "Reckonings", $"{Mathf.Min(_round.Value + 1, 3)} / 3", _round.Value >= 2));
            int n = LedgerClient.Roster.Count, w = 0;
            for (int i = 0; i < n; i++) if ((_written.Value & (1u << i)) != 0 || (_out.Value & (1u << i)) != 0) w++;
            if (n > 0) list.Add(new Readout("記帳", "Written", $"{w} / {n}"));
        }

        public override bool GetProgress(out string jp, out string en, out float value)
        {
            jp = en = null; value = 0;
            if (PhaseP == P.Closing)
            {
                float left = TimeLeft, tot = C.closingCountdown * (_fast.Value ? 0.5f : 1f);
                jp = $"締めまで {Mathf.CeilToInt(left)}"; en = $"Closing in {Mathf.CeilToInt(left)}";
                value = 1f - left / Mathf.Max(0.1f, tot);
                return true;
            }
            return false;
        }

        // ================================================================== test hooks (read-only)
        public bool IsTrapTell(int slot) => (_traps.Value & (1u << slot)) != 0 && (_opened.Value & (1u << slot)) == 0;
        public bool IsOpened(int slot) => (_opened.Value & (1u << slot)) != 0;
        public bool IsWritten(int i) => (_written.Value & (1u << i)) != 0;
        public bool IsOut(int i) => (_out.Value & (1u << i)) != 0;
    }

    /// <summary>
    /// ADAPTER (ledger → loop, clearly marked): applies a Grace transfer to the LOCAL player's save.
    /// Uses Grace.Days directly until the loop owner provides GameProgress.ApplyGraceTransfer(delta, reason) (requested in
    /// docs/coord/INBOX.md) — that API should respect practice runs and Shade status and show the line on the result card.
    /// Floor: a paying player keeps at least 1 day (doc §2.5).
    /// </summary>
    public static class LedgerGraceAdapter
    {
        public static int Apply(TrialController trial, int delta)
        {
            // practice runs leave progress alone (loop: TrialOutcome.Practice) — read it if the loop's base exposes it
            var prop = trial != null ? trial.GetType().GetProperty("IsPractice") ?? trial.GetType().GetProperty("Practice") : null;
            if (prop != null && prop.PropertyType == typeof(bool) && (bool)prop.GetValue(trial)) return 0;
            var api = typeof(GameProgress).GetMethod("ApplyGraceTransfer", new[] { typeof(int), typeof(string) });
            if (api != null)
            {
                var r = api.Invoke(null, new object[] { delta, "ledger" });
                return r is int ri ? ri : delta;
            }
            int before = Grace.Days;
            int after = delta < 0 ? Mathf.Max(Mathf.Min(before, 1), before + delta) : before + delta;
            Grace.Days = after;
            return after - before;
        }
    }

    /// <summary>Dev / test switches for this trial (parsed once from the command line).</summary>
    public static class LedgerArgs
    {
        public static int Seed;
        public static bool Fast;
        public static LedgerVariant? Variant;
        static bool _parsed;

        public static void Parse()
        {
            if (_parsed) return;
            _parsed = true;
            NetLaunchArgs.Parse();
            string[] a;
            try { a = Environment.GetCommandLineArgs(); } catch { return; }
            for (int i = 0; i < a.Length; i++)
            {
                string k = a[i].ToLowerInvariant(), next = i + 1 < a.Length ? a[i + 1] : "";
                if (k == "-hh-ledger-seed") int.TryParse(next, out Seed);
                else if (k == "-hh-ledger-fast") Fast = true;
                else if (k == "-hh-ledger-variant")
                {
                    var s = next.ToLowerInvariant();
                    Variant = new LedgerVariant { Closed = s.Contains("closed"), Forgery = s.Contains("forg"), Interest = s.Contains("interest") };
                }
            }
            if (NetLaunchArgs.Bot) Fast = true;
        }
    }
}
