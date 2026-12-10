using System;
using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Trials.Vending
{
    /// <summary>
    /// Glass II ★ "Vending" (docs/trials/VENDING.md). Server-authoritative: coins, purchases, cans, gas, vent, timer.
    /// An in-scene placed NetworkObject in Scenes/Vending.unity (VendingBuilder). Every peer regenerates the same puzzle from the
    /// synced seed/players/variant, so clue text never goes over the wire. Clients draw cans and gas (VendingWorld) and run the UI (VendingUI).
    /// </summary>
    public class VendingTrial : TrialController
    {
        public const string Id = "glass_02_vending";
        public enum P { Wake = 0, Order = 1, Clearing = 2, Closing = 3 }

        public VendingConfig config;
        public VendingWorld world;

        public override string TrialId => "vending";
        public override string TitleJP => "自販機";
        public override string TitleEN => "Vending";
        public override int Rank => 2;
        public override string SealId => Id;
        public override string HouseJP => "硝子";
        public override string HouseEN => "Glass";

        // ------------------------------------------------------------------ synced state
        readonly NetworkVariable<int> _seed = new NetworkVariable<int>(0);
        readonly NetworkVariable<byte> _players = new NetworkVariable<byte>(1);
        readonly NetworkVariable<byte> _variant = new NetworkVariable<byte>(0);
        readonly NetworkVariable<int> _step = new NetworkVariable<int>(0);       // correct cans bought
        readonly NetworkVariable<int> _coins = new NetworkVariable<int>(0);
        readonly NetworkVariable<int> _haze = new NetworkVariable<int>(0);
        readonly NetworkVariable<double> _deadline = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _phaseAt = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _fansUntil = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _ventReadyAt = new NetworkVariable<double>(0);
        readonly NetworkVariable<int> _returnChecked = new NetworkVariable<int>(0);
        readonly NetworkVariable<int> _returnFound = new NetworkVariable<int>(0);
        readonly NetworkVariable<int> _wrongCans = new NetworkVariable<int>(0);
        readonly NetworkList<VCan> _cans = new NetworkList<VCan>();
        readonly NetworkList<VGas> _gas = new NetworkList<VGas>();

        public VendingConfig C => config != null ? config : (_fallback != null ? _fallback : (_fallback = ScriptableObject.CreateInstance<VendingConfig>()));
        VendingConfig _fallback;

        public Puzzle Puzzle { get; private set; }
        public bool Ready => Puzzle != null;
        public P PhaseP => (P)Phase;
        public int N => Puzzle != null ? Puzzle.N : 0;
        public int StepDone => _step.Value;
        public int Coins => _coins.Value;
        public int Haze => _haze.Value;
        public int WrongCans => _wrongCans.Value;
        public VVariant Variant => (VVariant)_variant.Value;
        public float Remaining => _deadline.Value <= 0 ? 0f : (float)Math.Max(0.0, _deadline.Value - ServerNow);
        public bool FansOn => ServerNow < _fansUntil.Value;
        public float VentCooldown => (float)Math.Max(0.0, _ventReadyAt.Value - ServerNow);
        public bool VentReady => PhaseP == P.Order && ServerNow >= _ventReadyAt.Value;
        public double PhaseAt => _phaseAt.Value;
        public bool ReturnChecked(int m) => (_returnChecked.Value & (1 << m)) != 0;
        public bool ReturnFound(int m) => (_returnFound.Value & (1 << m)) != 0;
        public int CanCount => _cans.Count;
        public VCan CanAt(int i) => _cans[i];
        public int GasCount => _gas.Count;
        public VGas GasAt(int i) => _gas[i];
        public NetworkList<VCan> CansList => _cans;

        public static VendingTrial Instance => Active as VendingTrial;
        /// <summary>Client FX events: (kind, machine, extra). Kinds: see Fx.</summary>
        public event Action<Fx, int, int> FxEvent;
        public event Action PuzzleReady;
        public enum Fx : byte { Coin = 0, Land = 1, Hiss = 2, Take = 3, Drop = 4, ReturnEmpty = 5, ReturnCoin = 6, Vent = 7, Correct = 8, Wrong = 9, Denied = 10, Shutter = 11, Flood = 12 }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void RegisterVariants()
        {
            TrialVariants.Register(Id,
                new TrialVariant("blackout", "停電", "Blackout", "一分ごとに照明と自販機が消える。", "Every minute the lights and the machines die for a few seconds."),
                new TrialVariant("short_change", "釣り銭切れ", "Short change", "予備の硬貨はない。釣り銭口を探せ。", "No spare coins. Search the coin returns."),
                new TrialVariant("back_label", "裏ラベル", "Back label", "手がかりは三つに増える。", "Every clue has three conditions."));
        }

        // ------------------------------------------------------------------ lifecycle
        public override void OnNetworkSpawn()
        {
            VendingArgs.Parse();
            if (world == null) world = FindAnyObjectByType<VendingWorld>();
            base.OnNetworkSpawn();
            _seed.OnValueChanged += (a, b) => TryBuildPuzzle();
            _players.OnValueChanged += (a, b) => TryBuildPuzzle();
            _variant.OnValueChanged += (a, b) => TryBuildPuzzle();
            TryBuildPuzzle();
            if (world != null) world.Bind(this);
            VendingUI.Create(this);
            if (Phase == (int)P.Wake && !IsServer) LocalWakeFade();
        }

        public override void OnNetworkDespawn()
        {
            VendingUI.DestroyFor(this);
            if (world != null) world.Unbind(this);
            base.OnNetworkDespawn();
        }

        void TryBuildPuzzle()
        {
            if (_seed.Value == 0) return;
            if (Puzzle != null && Puzzle.Seed == _seed.Value && Puzzle.Players == _players.Value && (byte)Puzzle.Variant == _variant.Value) return;
            Puzzle = VendingGenerator.Generate(_seed.Value, _players.Value, (VVariant)_variant.Value);
            NetLog.Event("vending", $"puzzle seed={_seed.Value} players={_players.Value} variant={(VVariant)_variant.Value} N={Puzzle.N} coins={Puzzle.CoinsStart} cost={Puzzle.SolutionCost} hidden={Puzzle.HiddenCoins} attempts={Puzzle.Attempts}");
            PuzzleReady?.Invoke();
        }

        // ================================================================== server
        readonly Dictionary<ulong, float> _exposure = new Dictionary<ulong, float>();
        ushort _nextId = 1, _serial = 1;
        int _paFlags;
        double _wakeEnd;

        double _spawnAt;
        bool _dealt;

        /// <summary>The in-scene trial spawns before SceneNet spawns the players, so the run is dealt in Wake once everyone has a body.</summary>
        protected override void ServerBegin()
        {
            _spawnAt = ServerNow;
            _phaseAt.Value = ServerNow;
            ServerSetPhase((int)P.Wake);
            ServerSetObjective("目を覚ませ", "Wake up");
        }

        bool EveryoneHere()
        {
            foreach (var id in NetworkManager.ConnectedClientsIds)
                if (!NetworkManager.ConnectedClients.TryGetValue(id, out var cc) || cc.PlayerObject == null) return false;
            return PlayerNetSync.All.Count > 0;
        }

        void ServerDeal()
        {
            _dealt = true;
            int players = Mathf.Clamp(PlayerNetSync.All.Count, 1, 6);
            var v = VVariant.None;
            if (HasVariant("blackout")) v |= VVariant.Blackout;
            if (HasVariant("short_change")) v |= VVariant.ShortChange;
            if (HasVariant("back_label")) v |= VVariant.BackLabel;
            int seed = VendingArgs.Seed > 0 ? VendingArgs.Seed : UnityEngine.Random.Range(1, int.MaxValue);
            _players.Value = (byte)players;
            _variant.Value = (byte)v;
            _seed.Value = seed;
            TryBuildPuzzle();
            _coins.Value = Puzzle.CoinsStart;
            float wake = VendingArgs.Wake >= 0 ? VendingArgs.Wake : C.wakeSeconds;
            float limit = VendingArgs.TimeLimit > 0 ? VendingArgs.TimeLimit : (players <= 1 ? C.timeLimitSolo : C.timeLimit);
            _wakeEnd = ServerNow + wake;
            _deadline.Value = _wakeEnd + limit;
            _phaseAt.Value = ServerNow;
            // starter cans: one per player, fragments dealt in join order so every fragment is in someone's hand
            var order = new List<PlayerNetSync>(PlayerNetSync.All);
            order.Sort((a, b) => a.Slot.Value.CompareTo(b.Slot.Value));
            int frags = Math.Max(1, Puzzle.StarterFragments.Length);
            for (int i = 0; i < order.Count; i++)
                AddCan(new VCan { Kind = CanKind.Starter, Ord = (byte)(i % frags), Machine = 255, Slot = 255, Loc = CanLoc.Held, Landed = true, Holder = order[i].OwnerClientId });
            NetLog.Event("vending", $"deal players={players} seed={seed} variant={v} timelimit={limit:0} coins={_coins.Value}\n{Puzzle.Describe()}");
            PaRpc(0);
        }

        protected override string PhaseName(int phase) => ((P)phase).ToString();

        protected override void ServerShiftTimers(double d)
        {
            _deadline.Value += d; _phaseAt.Value += d; _wakeEnd += d; _spawnAt += d;
            if (_fansUntil.Value > 0) _fansUntil.Value += d;
            if (_ventReadyAt.Value > 0) _ventReadyAt.Value += d;
            for (int i = 0; i < _cans.Count; i++) { var c = _cans[i]; c.ReadyAt += d; if (c.LeakUntil > 0) c.LeakUntil += d; _cans[i] = c; }
            for (int i = 0; i < _gas.Count; i++) { var g = _gas[i]; g.Start += d; g.End += d; _gas[i] = g; }
        }

        void AddCan(VCan c) { c.Id = _nextId++; c.Serial = _serial++; _cans.Add(c); }

        int IndexOfCan(ushort id) { for (int i = 0; i < _cans.Count; i++) if (_cans[i].Id == id) return i; return -1; }

        void Update()
        {
            if (IsServer && IsSpawned && !Finished) ServerTick();
            if (IsSpawned) ClientTick();
        }

        void ServerTick()
        {
            double now = ServerNow;
            switch (PhaseP)
            {
                case P.Wake:
                    if (!_dealt)
                    {
                        if (EveryoneHere() || now - _spawnAt > 10.0) ServerDeal();
                        break;
                    }
                    if (now >= _wakeEnd)
                    {
                        _phaseAt.Value = now;
                        ServerSetPhase((int)P.Order);
                        ServerObjective();
                        PaRpc(1);
                    }
                    break;
                case P.Order:
                    if (now >= _deadline.Value) { ServerClosing(); break; }
                    float rem = Remaining;
                    if (rem <= 300f) PaOnce(6, _deadline.Value - _phaseAt.Value > 310.0 ? 6 : -1);
                    if (rem <= 60f) PaOnce(7, 7);
                    if (rem <= 30f) PaOnce(8, 8);
                    ServerCheckCoins();
                    break;
                case P.Clearing:
                    if (now >= _phaseAt.Value + C.clearDelay)
                        ServerClear("ご注文、承りました。", "Order complete.");
                    break;
                case P.Closing:
                    if (now >= _phaseAt.Value + C.timeoutFailDelay)
                        ServerFail("閉店時間を過ぎた", "Closing time: the order was never finished");
                    break;
            }
            if (Puzzle == null) return;
            ServerCans(now);
            ServerGas(now);
            if (PhaseP != P.Wake && PlayerVitals.All.Count > 0 && PlayerVitals.CountAliveOrDowned() == 0)
                ServerFail("全員が倒れた", "Everyone is gone");
        }

        void PaOnce(int bit, int line)
        {
            if ((_paFlags & (1 << bit)) != 0) return;
            _paFlags |= 1 << bit;
            if (line >= 0) PaRpc((byte)line);
        }

        void ServerObjective()
        {
            if (Puzzle == null) return;
            int s = _step.Value;
            if (s == 0) ServerSetObjective("缶の裏を読み、一本目を買え", "Read your can's back label. Buy the first can.");
            else if (s < Puzzle.N) ServerSetObjective($"{s}本目の缶の裏を読め　次は{s + 1}本目（全{Puzzle.N}本）", $"Read can {s}. Buy can {s + 1} of {Puzzle.N}.");
            else ServerSetObjective("ご注文は以上です", "That's the whole order.");
        }

        void ServerCheckCoins()
        {
            int s = _step.Value;
            if (s >= Puzzle.N) return;
            for (int i = 0; i < _cans.Count; i++) if (_cans[i].Loc == CanLoc.Tray && !_cans[i].Landed) return; // wait for the can in flight
            int price = Puzzle.Target(s).Price;
            int unfound = Puzzle.HiddenCoinMask & ~_returnFound.Value;
            if (_coins.Value < price && unfound == 0)
                ServerFail("硬貨が尽きた", "Out of coins: the order can't be finished");
            else if (_coins.Value < price) PaOnce(5, 5);
        }

        void ServerClosing()
        {
            _phaseAt.Value = ServerNow;
            ServerSetPhase((int)P.Closing);
            ServerSetObjective("閉店", "Closing time");
            _haze.Value = 5;
            PaRpc(10);
            FxRpc((byte)Fx.Flood, 255, 0);
            foreach (var v in PlayerVitals.All) if (v != null && v.IsAlive) v.ServerDown("gas (closing time)");
        }

        void ServerCans(double now)
        {
            for (int i = _cans.Count - 1; i >= 0; i--)
            {
                var c = _cans[i];
                if (c.Loc == CanLoc.Gone) continue;
                if (c.Loc == CanLoc.Tray && !c.Landed && now >= c.ReadyAt)
                {
                    c.Landed = true; _cans[i] = c;
                    OnLanded(c);
                    continue;
                }
                if (c.Kind == CanKind.Wrong && c.Loc == CanLoc.Tray && c.Landed && now >= c.LeakUntil)
                {
                    c.Loc = CanLoc.Gone; _cans[i] = c;   // the leaked can is crushed and swept away by the machine
                    continue;
                }
                if (c.Loc == CanLoc.Held)
                {
                    var vit = PlayerVitals.ForClient(c.Holder);
                    var who = PlayerNetSync.ForClient(c.Holder);
                    if (vit == null || who == null || !vit.IsAlive)
                    {
                        Vector3 p = who != null ? who.transform.position : (world != null ? world.SpawnCentre : Vector3.zero);
                        c.Loc = CanLoc.Floor; c.Holder = PlayerVitals.NoClient; c.Pos = FloorAt(p + new Vector3(UnityEngine.Random.Range(-0.3f, 0.3f), 0, UnityEngine.Random.Range(-0.3f, 0.3f)));
                        c.Yaw = UnityEngine.Random.Range(0f, 360f);
                        _cans[i] = c;
                        NetLog.Event("vending", $"can {c.Id} dropped (holder client{(who != null ? who.OwnerClientId : 0)} {(vit != null ? vit.State.ToString() : "gone")})");
                    }
                }
            }
        }

        void OnLanded(VCan c)
        {
            FxRpc((byte)Fx.Land, c.Machine, c.Kind == CanKind.Wrong ? 1 : 0);
            if (c.Kind == CanKind.Wrong)
            {
                var m = world != null ? world.Machine(c.Machine) : null;
                Vector3 at = m != null ? m.TrayPoint : Vector3.zero;
                _gas.Add(new VGas { Machine = c.Machine, Pos = at, Start = ServerNow, End = ServerNow + C.gasLife });
                _haze.Value = Mathf.Min(5, _haze.Value + 1);
                _wrongCans.Value++;
                FxRpc((byte)Fx.Hiss, c.Machine, 0);
                PaRpc(3);
                if (_wrongCans.Value == 1) PaOnce(4, 4);
                NetLog.Event("vending", $"WRONG can landed machine={c.Machine} slot={c.Slot} haze={_haze.Value}");
            }
            else if (c.Kind == CanKind.Correct)
            {
                NetLog.Event("vending", $"CORRECT can {c.Ord}/{Puzzle.N} landed machine={c.Machine} slot={c.Slot}");
                if (c.Ord >= Puzzle.N)
                {
                    PaRpc(9);
                    FxRpc((byte)Fx.Shutter, 255, 0);
                    _phaseAt.Value = ServerNow;
                    ServerSetPhase((int)P.Clearing);
                    ServerSetObjective("出口が開いた", "The exit is open");
                }
                else
                {
                    PaRpc((byte)(c.Ord == Puzzle.N - 1 ? 12 : 2));
                    ServerObjective();
                }
            }
        }

        void ServerGas(double now)
        {
            for (int i = _gas.Count - 1; i >= 0; i--) if (now > _gas[i].End + 1.0) _gas.RemoveAt(i);
            if (PhaseP != P.Order && PhaseP != P.Wake) return;
            float dt = Time.deltaTime;
            foreach (var v in PlayerVitals.All)
            {
                if (v == null || !v.IsSpawned) continue;
                ulong id = v.OwnerClientId;
                _exposure.TryGetValue(id, out float e);
                if (!v.IsAlive) { _exposure[id] = 0f; continue; }
                float rate = ExposureRate(v.transform.position, now);
                e = rate > 0f ? e + rate * dt : Mathf.Max(0f, e - C.exposureDecay * dt);
                if (e >= C.exposureDown)
                {
                    e = 0f;
                    v.ServerDown("gas");
                    NetLog.Event("vending", $"client{id} downed by gas (haze={_haze.Value})");
                }
                _exposure[id] = e;
            }
        }

        /// <summary>Exposure per second at a position (server truth; clients use it to predict the screen tint).</summary>
        public float ExposureRate(Vector3 p, double now)
        {
            float r = 0f;
            for (int i = 0; i < _gas.Count; i++)
            {
                var g = _gas[i];
                float rad = GasRadius(g, now);
                if (rad <= 0f) continue;
                var d = p - g.Pos; d.y = 0;
                if (d.magnitude < rad && p.y < g.Pos.y + 2.8f) r += C.exposureRate;
            }
            bool fans = now < _fansUntil.Value;
            if (!fans) r += _haze.Value >= 3 ? C.haze3Rate : _haze.Value == 2 ? C.haze2Rate : 0f;
            return r;
        }

        /// <summary>Current cloud radius: grows in, shrinks out at the end (vent sets End early).</summary>
        public float GasRadius(VGas g, double now)
        {
            if (now < g.Start || now > g.End) return 0f;
            float grow = Mathf.Clamp01((float)(now - g.Start) / Mathf.Max(0.1f, C.gasGrowSeconds));
            float fade = Mathf.Clamp01((float)(g.End - now) / 3f);
            return C.gasRadius * Mathf.Lerp(0.35f, 1f, grow) * Mathf.Lerp(0.2f, 1f, fade);
        }

        Vector3 FloorAt(Vector3 p)
        {
            if (Physics.Raycast(p + Vector3.up * 0.8f, Vector3.down, out var hit, 3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return hit.point;
            return p;
        }

        bool ServerPlayer(ulong id, out PlayerNetSync who, out PlayerVitals vit)
        {
            who = PlayerNetSync.ForClient(id); vit = PlayerVitals.ForClient(id);
            return who != null && vit != null && vit.IsAlive && !Finished && Puzzle != null;
        }

        int HeldCount(ulong id) { int n = 0; for (int i = 0; i < _cans.Count; i++) if (_cans[i].Loc == CanLoc.Held && _cans[i].Holder == id) n++; return n; }

        static float Flat(Vector3 a, Vector3 b) { a.y = b.y = 0; return Vector3.Distance(a, b); }

        // ------------------------------------------------------------------ RPCs (requests)
        [Rpc(SendTo.Server)]
        void BuyRpc(byte machine, byte pos, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (!ServerPlayer(id, out var who, out _) || PhaseP != P.Order || machine >= 9 || pos >= 4) return;
            var m = world != null ? world.Machine(machine) : null;
            string deny = null;
            if (m == null) deny = "no machine";
            else if (Flat(who.transform.position, m.Front) > C.useRange) deny = "too far";
            else if (MachineBusy(machine)) deny = "busy";
            var slot = Puzzle.Slots[machine * 4 + pos];
            if (deny == null && _coins.Value < slot.Price) deny = "coins";
            if (deny != null) { NetLog.Event("vending", $"client{id} buy {machine}/{pos} denied: {deny}"); DeniedRpc(id, machine, deny); return; }
            _coins.Value -= slot.Price;
            int s = _step.Value;
            bool correct = s < Puzzle.N && Puzzle.Steps[s].Target == slot.Index;
            if (correct) _step.Value = s + 1;
            double ready = ServerNow + C.dispenseSeconds;
            AddCan(new VCan
            {
                Kind = correct ? CanKind.Correct : CanKind.Wrong, Ord = (byte)(correct ? s + 1 : 0), Machine = machine, Slot = (byte)slot.Index,
                Loc = CanLoc.Tray, Landed = false, Holder = PlayerVitals.NoClient, ReadyAt = ready, LeakUntil = correct ? 0 : ready + C.leakSeconds,
            });
            FxRpc((byte)Fx.Coin, machine, slot.Price);
            NetLog.Event("vending", $"client{id} BUY machine={machine} (No.{Puzzle.MachineNumber[machine]}) pos={pos} {slot.Product.Kanji} ¥{slot.Price * 100} -> {(correct ? $"CORRECT {s + 1}/{Puzzle.N}" : "WRONG")} coins={_coins.Value}");
        }

        [Rpc(SendTo.ClientsAndHost)]
        void DeniedRpc(ulong client, byte machine, string reason)
        {
            if (NetworkManager.LocalClientId != client) return;
            FxEvent?.Invoke(Fx.Denied, machine, 0);
            switch (reason)
            {
                case "busy": GameHUD.Instance?.Toast("取り出し口に商品があります", "There's a can in the take-out flap", 2.4f); break;
                case "coins": GameHUD.Instance?.Toast("硬貨が足りない", "Not enough coins", 2.4f); break;
                case "too far": GameHUD.Instance?.Toast("自販機から離れすぎている", "Too far from the machine", 2.4f); break;
            }
        }

        [Rpc(SendTo.Server)]
        void TakeRpc(ushort canId, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            int i = IndexOfCan(canId);
            if (i < 0 || !ServerPlayer(id, out var who, out _)) return;
            var c = _cans[i];
            var m = c.Machine < 9 && world != null ? world.Machine(c.Machine) : null;
            if (c.Loc != CanLoc.Tray || !c.Landed || c.Kind == CanKind.Wrong || m == null) return;
            if (Flat(who.transform.position, m.Front) > C.useRange) return;
            if (HeldCount(id) >= C.cansPerPlayer) { HandsFullRpc(id); return; }
            c.Loc = CanLoc.Held; c.Holder = id; c.Serial = _serial++;
            _cans[i] = c;
            FxRpc((byte)Fx.Take, c.Machine, 0);
            NetLog.Event("vending", $"client{id} took can {c.Id} (#{c.Ord})");
        }

        [Rpc(SendTo.ClientsAndHost)]
        void HandsFullRpc(ulong client)
        {
            if (NetworkManager.LocalClientId == client) GameHUD.Instance?.Toast("両手がふさがっている（缶を置け）", "Your hands are full (put a can down)", 2.6f);
        }

        [Rpc(SendTo.Server)]
        void DropRpc(ushort canId, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            int i = IndexOfCan(canId);
            if (i < 0) return;
            var c = _cans[i];
            var who = PlayerNetSync.ForClient(id);
            if (c.Loc != CanLoc.Held || c.Holder != id || who == null) return;
            var t = who.transform;
            c.Loc = CanLoc.Floor; c.Holder = PlayerVitals.NoClient;
            c.Pos = FloorAt(t.position + t.forward * 0.45f + t.right * 0.12f);
            c.Yaw = t.eulerAngles.y + 180f;
            _cans[i] = c;
            FxRpc((byte)Fx.Drop, 255, 0);
            NetLog.Event("vending", $"client{id} put down can {c.Id}");
        }

        [Rpc(SendTo.Server)]
        void PickUpRpc(ushort canId, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            int i = IndexOfCan(canId);
            if (i < 0 || !ServerPlayer(id, out var who, out _)) return;
            var c = _cans[i];
            if (c.Loc != CanLoc.Floor || Flat(who.transform.position, c.Pos) > C.pickupRange) return;
            if (HeldCount(id) >= C.cansPerPlayer) { HandsFullRpc(id); return; }
            c.Loc = CanLoc.Held; c.Holder = id; c.Serial = _serial++;
            _cans[i] = c;
            FxRpc((byte)Fx.Take, 255, 0);
            NetLog.Event("vending", $"client{id} picked up can {c.Id}");
        }

        [Rpc(SendTo.Server)]
        void CheckReturnRpc(byte machine, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (!ServerPlayer(id, out var who, out _) || PhaseP != P.Order || machine >= 9) return;
            var m = world != null ? world.Machine(machine) : null;
            if (m == null || Flat(who.transform.position, m.Front) > C.useRange) return;
            int bit = 1 << machine;
            bool found = (Puzzle.HiddenCoinMask & bit) != 0 && (_returnFound.Value & bit) == 0;
            _returnChecked.Value |= bit;
            if (found) { _returnFound.Value |= bit; _coins.Value += 1; }
            ReturnResultRpc(id, machine, found);
            NetLog.Event("vending", $"client{id} checked coin return {machine}: {(found ? "COIN" : "empty")} coins={_coins.Value}");
        }

        [Rpc(SendTo.ClientsAndHost)]
        void ReturnResultRpc(ulong client, byte machine, bool found)
        {
            FxEvent?.Invoke(found ? Fx.ReturnCoin : Fx.ReturnEmpty, machine, 0);
            if (NetworkManager.LocalClientId != client) return;
            if (found) GameHUD.Instance?.Toast("100円玉が残っていた！", "A forgotten ¥100 coin!", 2.6f);
            else GameHUD.Instance?.Toast("釣り銭口は空だ", "The coin return is empty", 2.2f);
        }

        [Rpc(SendTo.Server)]
        void VentRpc(RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (!ServerPlayer(id, out var who, out _) || !VentReady || world == null || world.vent == null) return;
            if (Flat(who.transform.position, world.vent.position) > 2.6f) return;
            double now = ServerNow;
            _fansUntil.Value = now + C.fanSeconds;
            _ventReadyAt.Value = now + C.ventCooldown;
            _haze.Value = Mathf.Max(0, _haze.Value - 1);
            for (int i = 0; i < _gas.Count; i++) { var g = _gas[i]; if (g.End > now + C.ventClearSeconds) { g.End = now + C.ventClearSeconds; _gas[i] = g; } }
            foreach (var k in new List<ulong>(_exposure.Keys)) _exposure[k] = Mathf.Min(_exposure[k], 1f);
            FxRpc((byte)Fx.Vent, 255, 0);
            PaRpc(11);
            NetLog.Event("vending", $"client{id} VENT haze={_haze.Value}");
        }

        [Rpc(SendTo.ClientsAndHost)]
        void FxRpc(byte kind, byte machine, int extra) => FxEvent?.Invoke((Fx)kind, machine == 255 ? -1 : machine, extra);

        // ------------------------------------------------------------------ PA
        static readonly string[,] Lines =
        {
            { "ご注文をどうぞ。", "Your order, please." },
            { "お手元の缶の、裏面をご確認ください。", "Please check the back of the can in your hand." },
            { "ありがとうございます。", "Thank you." },
            { "お取り違えのないよう、ご注意ください。", "Please take care not to pick the wrong item." },
            { "換気は、柱の非常換気をご利用ください。", "For ventilation, please use the emergency vent on the pillar." },
            { "お釣りの取り忘れに、ご注意ください。", "Please don't forget your change." },
            { "閉店まで、あと五分です。", "Five minutes until closing." },
            { "閉店まで、あと一分です。", "One minute until closing." },
            { "まもなく閉店いたします。", "We will be closing shortly." },
            { "お買い上げ、ありがとうございました。", "Thank you for your purchase." },
            { "閉店のお時間です。換気を停止いたします。", "It is closing time. The ventilation will now stop." },
            { "非常換気、作動します。", "Emergency ventilation running." },
            { "ご注文は、残り一本です。", "One more item on your order." },
        };

        [Rpc(SendTo.ClientsAndHost)]
        void PaRpc(byte line)
        {
            if (line >= Lines.GetLength(0)) return;
            Subtitles.Say("館内放送", Lines[line, 0], Lines[line, 1], 4.2f);
            NetLog.Event("vending", $"PA {line}: {Lines[line, 1]}");
            if (line == 0) LocalWakeFade();
        }

        void LocalWakeFade()
        {
            var hud = GameHUD.Instance;
            if (hud == null) return;
            hud.SetBlack(1f);
            hud.FadeTo(0f, 3.5f, 0.8f);
        }

        // ================================================================== client queries + requests (UI, interactables, bot)
        /// <summary>A can is in the flap, falling or leaking: the machine can't sell.</summary>
        public bool MachineBusy(int machine)
        {
            for (int i = 0; i < _cans.Count; i++) { var c = _cans[i]; if (c.Machine == machine && c.Loc == CanLoc.Tray) return true; }
            return false;
        }

        /// <summary>The can in machine's flap (index into the list) or -1.</summary>
        public int TrayCan(int machine)
        {
            for (int i = 0; i < _cans.Count; i++) { var c = _cans[i]; if (c.Machine == machine && c.Loc == CanLoc.Tray) return i; }
            return -1;
        }

        public bool TrayTakeable(int machine)
        {
            int i = TrayCan(machine);
            return i >= 0 && _cans[i].Landed && _cans[i].Kind != CanKind.Wrong;
        }

        public bool Leaking(int machine)
        {
            int i = TrayCan(machine);
            return i >= 0 && _cans[i].Landed && _cans[i].Kind == CanKind.Wrong;
        }

        public void HeldBy(ulong client, List<VCan> into)
        {
            into.Clear();
            for (int i = 0; i < _cans.Count; i++) if (_cans[i].Loc == CanLoc.Held && _cans[i].Holder == client) into.Add(_cans[i]);
            into.Sort((a, b) => a.Serial.CompareTo(b.Serial));
        }

        public bool TryGetCan(ushort id, out VCan c)
        {
            int i = IndexOfCan(id);
            c = i >= 0 ? _cans[i] : default;
            return i >= 0;
        }

        /// <summary>The conditions printed on a can's back label (null: none). The final can has none.</summary>
        public Pred[] ClueOn(VCan c)
        {
            if (Puzzle == null) return null;
            if (c.Kind == CanKind.Starter) return c.Ord < Puzzle.StarterFragments.Length ? Puzzle.StarterFragments[c.Ord] : null;
            if (c.Kind == CanKind.Correct && c.Ord >= 1 && c.Ord < Puzzle.N) return Puzzle.Steps[c.Ord].Clue;
            return null;
        }

        public int StampOf(VCan c)
        {
            if (Puzzle == null) return 0;
            if (c.Kind == CanKind.Starter) return c.Ord < Puzzle.StarterStamps.Length ? Puzzle.StarterStamps[c.Ord] : 1;
            if (c.Kind == CanKind.Correct && c.Ord >= 1 && c.Ord <= Puzzle.N) return Puzzle.Steps[c.Ord - 1].Stamp;
            return 1 + c.Id % 9;
        }

        public Slot SlotOf(VCan c) => Puzzle != null && c.Slot < VendingCatalog.SlotCount ? Puzzle.Slots[c.Slot] : null;

        public void RequestBuy(int machine, int pos) { if (IsSpawned) BuyRpc((byte)machine, (byte)pos); }
        public void RequestTake(int machine) { int i = TrayCan(machine); if (i >= 0 && IsSpawned) TakeRpc(_cans[i].Id); }
        public void RequestDrop(ushort canId) { if (IsSpawned) DropRpc(canId); }
        public void RequestPickUp(ushort canId) { if (IsSpawned) PickUpRpc(canId); }
        public void RequestCheckReturn(int machine) { if (IsSpawned) CheckReturnRpc((byte)machine); }
        public void RequestVent() { if (IsSpawned) VentRpc(); }

        /// <summary>Blackout variant: the lights die for blackoutSeconds at the end of every blackoutEvery window of the Order phase.</summary>
        public bool BlackoutNow
        {
            get
            {
                if ((Variant & VVariant.Blackout) == 0 || PhaseP != P.Order) return false;
                double t = ServerNow - _phaseAt.Value;
                if (t < 20) return false;
                double k = t % C.blackoutEvery;
                return k > C.blackoutEvery - C.blackoutSeconds;
            }
        }

        // ------------------------------------------------------------------ client tick: predicted exposure, bot
        public float LocalExposure { get; private set; }
        bool _botAdded;

        void ClientTick()
        {
            var me = PlayerVitals.Local;
            if (me != null && me.IsAlive && (PhaseP == P.Order || PhaseP == P.Wake))
            {
                float r = ExposureRate(me.transform.position, ServerNow);
                LocalExposure = r > 0 ? Mathf.Min(C.exposureDown, LocalExposure + r * Time.deltaTime) : Mathf.Max(0f, LocalExposure - C.exposureDecay * Time.deltaTime);
            }
            else LocalExposure = PhaseP == P.Closing ? C.exposureDown : 0f;
            if (!_botAdded && VendingArgs.Scenario != null && PlayerNetSync.Local != null && Puzzle != null)
            {
                _botAdded = true;
                PlayerNetSync.Local.gameObject.AddComponent<VendingBot>();
            }
        }

        // ------------------------------------------------------------------ HUD
        public override void GetReadouts(List<Readout> list)
        {
            list.Add(new Readout("残り", "Time", Clock(PhaseP == P.Wake ? (float)(_deadline.Value - _phaseAt.Value) : Remaining), Remaining < 60f && PhaseP == P.Order));
            list.Add(new Readout("硬貨", "Coins", $"¥{_coins.Value * 100}", Puzzle != null && _step.Value < Puzzle.N && _coins.Value < Puzzle.Target(_step.Value).Price));
            list.Add(new Readout("注文", "Order", $"{_step.Value}/{N}"));
            string vent = FansOn ? "運転中" : VentReady ? "OK" : $"{Mathf.CeilToInt(VentCooldown)}s";
            list.Add(new Readout("換気", "Vent", vent, _haze.Value >= 2));
        }

        public override bool GetProgress(out string jp, out string en, out float value)
        {
            jp = "ガス"; en = "Gas";
            value = LocalExposure / Mathf.Max(0.1f, C.exposureDown);
            return value > 0.05f && PhaseP != P.Closing;
        }
    }
}
