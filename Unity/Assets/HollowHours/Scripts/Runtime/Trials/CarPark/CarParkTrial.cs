using System.Collections.Generic;
using HollowHours.AI;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace HollowHours.Trials
{
    /// <summary>
    /// CAR PARK (Iron II) — docs/trials/CAR_PARK.md. Server-authoritative:
    /// Intro (lights out, PA) → Search (4 fuses in 4 random FZ spots, max 2 per level; carry ≤ 2; insert at CTRL_Shutter)
    /// → Opening (shutter rises 8 s, loud) → Exit (60 s window from the start of the opening) → Clear when every living
    /// player is past the shutter line; at the end of the window anyone still inside is locked in.
    /// Fail: everyone dead, or the 14-minute emergency lock. Hunters (HollowHours.AI.HunterAI) are in-scene NetworkObjects
    /// activated after the intro; noise goes through HollowHours.AI.NoiseBus.
    /// This object is an in-scene placed NetworkObject (CarParkLogicBuilder), not a prefab: no network-prefab registration needed.
    /// </summary>
    public partial class CarParkTrial : TrialController, IHunterWorld, INoiseRelay
    {
        public enum P { Intro = 0, Search = 1, Opening = 2, Exit = 3, Done = 4 }
        public const string DefId = "iron_02_car_park";

        public CarParkConfig config;
        [Header("Presentation (set by CarParkLogicBuilder; runtime fallbacks if empty)")]
        public Material fuseMaterial;
        public Material glowMaterial;
        public Material canMaterial;
        public Material bottleMaterial;

        readonly NetworkList<FuseNet> _fuses = new NetworkList<FuseNet>();
        readonly NetworkList<ItemNet> _items = new NetworkList<ItemNet>();
        readonly NetworkList<AlarmNet> _alarms = new NetworkList<AlarmNet>();
        readonly NetworkVariable<int> _inserted = new NetworkVariable<int>(0);
        readonly NetworkVariable<double> _shutterAt = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _lightsOutUntil = new NetworkVariable<double>(0);
        readonly NetworkVariable<float> _timeLimit = new NetworkVariable<float>(840f);
        readonly NetworkVariable<float> _introLen = new NetworkVariable<float>(15f);
        readonly NetworkVariable<int> _escaped = new NetworkVariable<int>(0);
        readonly NetworkVariable<int> _hunterCount = new NetworkVariable<int>(0);

        public override string TrialId => DefId;
        public override string TitleJP => "立体駐車場";
        public override string TitleEN => "Car Park";
        public override int Rank => 2;
        public override string SealId => DefId;
        public override string HouseJP => "鉄";
        public override string HouseEN => "Iron";

        public CarParkConfig C => config != null ? config : (config = ScriptableObject.CreateInstance<CarParkConfig>());
        public P PhaseP => (P)Phase;
        public CarParkMarkers Markers { get; private set; }
        public int Inserted => _inserted.Value;
        public int FuseCount => _fuses.Count;
        public FuseNet Fuse(int i) => _fuses[i];
        public int ItemCount => _items.Count;
        public ItemNet Item(int i) => _items[i];
        public int AlarmCount => _alarms.Count;
        public AlarmNet Alarm(int i) => _alarms[i];
        public double ShutterAt => _shutterAt.Value;
        public float TimeLimit => _timeLimit.Value;
        public float ShutterZ => Markers?.Shutter != null ? Markers.Shutter.position.z : -30f;
        public int Escaped => _escaped.Value;

        // ================================================================== variants (loop) + config flags
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void RegisterVariants()
        {
            TrialVariants.Register(DefId,
                new TrialVariant("two_hunters", "狩人が二人", "Two hunters", "もう一人の狩人が別の階を歩いている。", "A second hunter stalks another deck.", minPlayers: 2),
                new TrialVariant("blackouts", "停電", "Blackouts", "90秒ごとに照明が落ちる。", "The lights fail every 90 seconds."),
                new TrialVariant("fuse_on_patrol", "巡回路のヒューズ", "Fuse on the beat", "ヒューズの一つは狩人の巡回路の上にある。", "One fuse lies on the hunter's patrol route."),
                new TrialVariant("touchy_alarms", "過敏な警報", "Touchy alarms", "車の警報がずっと鳴りやすい。", "Car alarms trip far more easily."));
        }

        bool V(string id, bool flag) => flag || HasVariant(id);
        public bool VTwoHunters => V("two_hunters", C.variantTwoHunters);
        public bool VBlackouts => V("blackouts", C.variantLightsFail);
        public bool VFuseOnPatrol => V("fuse_on_patrol", C.variantFuseInPatrolPath);
        public bool VTouchyAlarms => V("touchy_alarms", C.variantSensitiveAlarms);

        // ================================================================== server state
        System.Random _rng;
        readonly Dictionary<ulong, (byte kind, int idx, double start)> _holds = new Dictionary<ulong, (byte, int, double)>();
        readonly Dictionary<int, double> _alarmRearm = new Dictionary<int, double>();
        readonly Dictionary<long, double> _cooldown = new Dictionary<long, double>();
        readonly HashSet<ulong> _outside = new HashSet<ulong>();
        readonly HashSet<long> _alarmReachedLogged = new HashSet<long>();
        readonly List<HunterAI> _hunters = new List<HunterAI>();
        readonly List<(Light l, float range, float cos)> _sceneLights = new List<(Light, float, float)>();
        double _beat0, _nextAlarmNoise, _nextShutterNoise, _nextBlackout, _scanAcc;
        int _beat;
        bool _warned, _closingSaid, _windowSaid, _huntersActive;

        // IHunterWorld
        public double Now => ServerNow;
        public HunterTuning Tuning => C.hunter;
        public int LevelCount => Markers != null ? Markers.LevelCount : 1;
        public int LevelOf(Vector3 p) => Mathf.Clamp(CarParkMarkers.LevelOfY(p.y), 0, LevelCount - 1);
        readonly Dictionary<int, List<Vector3>> _routes = new Dictionary<int, List<Vector3>>();
        readonly List<Vector3> _hidePts = new List<Vector3>();
        static readonly List<Vector3> NoPoints = new List<Vector3>();
        public IReadOnlyList<Vector3> PatrolRoute(int level) => _routes.TryGetValue(level, out var r) ? r : NoPoints;
        public IReadOnlyList<Vector3> HideSpots => _hidePts;
        public bool IsTargetable(PlayerVitals v) => v != null && !_outside.Contains(v.OwnerClientId);
        public bool LightsOut => ServerNow < _lightsOutUntil.Value;
        public bool IsLit(Vector3 p)
        {
            if (LightsOut) return false;
            foreach (var (l, range, cos) in _sceneLights)
            {
                if (l == null || !l.isActiveAndEnabled) continue;
                var d = p + Vector3.up * 1f - l.transform.position;
                if (d.sqrMagnitude > range * range) continue;
                if (l.type == LightType.Spot && Vector3.Dot(l.transform.forward, d.normalized) < cos) continue;
                return true;
            }
            return false;
        }

        public bool IsOutside(Vector3 p) => p.z < ShutterZ - C.exitLineMargin;

        // ================================================================== spawn
        public override void OnNetworkSpawn()
        {
            CarParkArgs.Parse();
            Markers = CarParkMarkers.Read(gameObject.scene);
            NetLog.Event("carpark", "markers: " + Markers.Summary());
            var missing = Markers.Missing(C.fuseCount);
            if (missing.Count > 0) NetLog.Warn("[carpark] scene is missing: " + string.Join(", ", missing));
            foreach (var kv in Markers.Patrol)
            {
                var l = new List<Vector3>();
                foreach (var t in kv.Value) l.Add(t.position);
                _routes[kv.Key] = l;
            }
            foreach (var h in Markers.Hides) _hidePts.Add(h.position);
            base.OnNetworkSpawn();
            ClientEnter();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (ReferenceEquals(NoiseRelay.Current, this)) NoiseRelay.Current = null;
            ClientCleanup();
        }

        protected override string PhaseName(int phase) => ((P)phase).ToString();

        protected override void ServerBegin()
        {
            var c = C;
            int seed = CarParkArgs.Seed >= 0 ? CarParkArgs.Seed : System.Environment.TickCount;
            _rng = new System.Random(seed);
            _timeLimit.Value = CarParkArgs.TimeLimit > 0 ? CarParkArgs.TimeLimit : c.timeLimitSeconds;
            _introLen.Value = CarParkArgs.Intro >= 0 ? CarParkArgs.Intro : c.introSeconds;

            NoiseBus.Reset();
            NoiseBus.Tuning = c.noise;
            NoiseBus.Clock = () => ServerNow;
            NoiseBus.LogFootsteps = CarParkArgs.Verbose;
            PlayerNoiseTracker.Reset();
            NoiseRelay.Current = this;

            _sceneLights.Clear();
            foreach (var l in FindObjectsByType<Light>(FindObjectsInactive.Exclude))
            {
                if (l.gameObject.scene != gameObject.scene || l.GetComponentInParent<HunterAI>() != null) continue;
                if (l.type != LightType.Point && l.type != LightType.Spot) continue;
                if (l.intensity < 0.05f) continue;
                _sceneLights.Add((l, l.range * 0.6f, Mathf.Cos(l.spotAngle * 0.5f * Mathf.Deg2Rad)));
            }

            ServerChooseFuses();
            ServerSpawnItems();
            ApplyVitalsConfig();
            ServerSetPhase((int)P.Intro);
            ServerSetObjective("", "");
            _beat0 = ServerNow; _beat = 0;
            NetLog.Event("carpark", $"BEGIN seed={seed} timeLimit={_timeLimit.Value:0}s intro={_introLen.Value:0.#}s fuses=[{FuseList()}] items={_items.Count} lights={_sceneLights.Count} " +
                                     $"variants: twoHunters={VTwoHunters} blackouts={VBlackouts} fuseOnPatrol={VFuseOnPatrol} touchyAlarms={VTouchyAlarms}");
        }

        string FuseList()
        {
            var s = new System.Text.StringBuilder();
            for (int i = 0; i < _fuses.Count; i++)
            {
                var t = Markers.Fuses[_fuses[i].Spot];
                if (s.Length > 0) s.Append(", ");
                s.Append($"{t.name}@L{LevelOf(t.position)}");
            }
            return s.ToString();
        }

        void ApplyVitalsConfig()
        {
            foreach (var v in PlayerVitals.All) if (v != null) { v.bleedOutSeconds = C.bleedOutSeconds; v.reviveHoldSeconds = C.reviveHoldSeconds; }
        }

        void ServerChooseFuses()
        {
            _fuses.Clear();
            int n = Mathf.Min(C.fuseCount, Markers.Fuses.Count);
            var order = new List<int>();
            for (int i = 0; i < Markers.Fuses.Count; i++) order.Add(i);
            for (int i = order.Count - 1; i > 0; i--) { int j = _rng.Next(i + 1); (order[i], order[j]) = (order[j], order[i]); }
            var perLevel = new Dictionary<int, int>();
            var chosen = new List<int>();
            if (VFuseOnPatrol)
            {
                // the FZ closest to any patrol waypoint of its own level
                int best = -1; float bd = float.MaxValue;
                for (int i = 0; i < Markers.Fuses.Count; i++)
                {
                    var p = Markers.Fuses[i].position;
                    foreach (var w in PatrolRoute(LevelOf(p))) { float d = (w - p).sqrMagnitude; if (d < bd) { bd = d; best = i; } }
                }
                if (best >= 0) { chosen.Add(best); perLevel[LevelOf(Markers.Fuses[best].position)] = 1; }
            }
            foreach (int i in order)
            {
                if (chosen.Count >= n) break;
                if (chosen.Contains(i)) continue;
                int lvl = LevelOf(Markers.Fuses[i].position);
                perLevel.TryGetValue(lvl, out int k);
                if (k >= C.maxFusesPerLevel) continue;
                perLevel[lvl] = k + 1; chosen.Add(i);
            }
            foreach (int i in order) { if (chosen.Count >= n) break; if (!chosen.Contains(i)) chosen.Add(i); } // not enough levels
            foreach (int i in chosen) _fuses.Add(new FuseNet { Spot = (short)i, State = FuseState.Placed, Carrier = PlayerVitals.NoClient });
        }

        void ServerSpawnItems()
        {
            _items.Clear();
            var pts = new List<Vector3>();
            if (Markers.Throwables.Count > 0) foreach (var t in Markers.Throwables) pts.Add(t.position);
            else
            {
                foreach (var kv in _routes)
                {
                    var route = kv.Value;
                    if (route.Count == 0) continue;
                    for (int k = 0, tries = 0; k < C.throwablesPerLevel && tries < 40; tries++)
                    {
                        var w = route[_rng.Next(route.Count)];
                        float a = (float)(_rng.NextDouble() * Mathf.PI * 2), r = 1.2f + (float)_rng.NextDouble() * 2.5f;
                        var p = w + new Vector3(Mathf.Cos(a) * r, 0.3f, Mathf.Sin(a) * r);
                        if (!NavSnap.Sample(p, out var hit, 1.5f)) continue;
                        if (LevelOf(hit.position) != kv.Key) continue;
                        pts.Add(hit.position); k++;
                    }
                }
            }
            for (int i = 0; i < pts.Count && i < 48; i++)
                _items.Add(new ItemNet { Kind = (byte)(i % 3 == 2 ? 1 : 0), State = ItemState.Rest, Holder = PlayerVitals.NoClient, Pos = pts[i] + Vector3.up * 0.05f });
        }

        void ServerActivateHunters()
        {
            if (_huntersActive) return;
            _huntersActive = true;
            _hunters.Clear();
            foreach (var h in HunterAI.All) if (h != null && h.IsSpawned && h.gameObject.scene == gameObject.scene) _hunters.Add(h);
            _hunters.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            int players = NetworkManager.ConnectedClientsIds.Count;
            int want = CarParkArgs.NoHunter ? 0 : CarParkArgs.Hunters >= 0 ? CarParkArgs.Hunters : (players >= C.twoHuntersAtPlayers || VTwoHunters ? 2 : 1);
            want = Mathf.Clamp(want, 0, _hunters.Count);
            if (want == 0 && !CarParkArgs.NoHunter) NetLog.Warn("[carpark] no HunterAI objects in the scene");
            var starts = PickStarts(want);
            for (int i = 0; i < _hunters.Count; i++)
            {
                if (i < want)
                {
                    var (pos, yaw) = starts[i];
                    _hunters[i].ServerActivate(this, pos, yaw, i, _rng.Next());
                    if (i == 0 && CarParkArgs.HunterHold) _hunters[i].ServerSetHold(pos, yaw);
                }
                else _hunters[i].ServerDeactivate();
            }
            _hunterCount.Value = want;
            NetLog.Event("carpark", $"hunters active: {want} (players {players})");
        }

        List<(Vector3, float)> PickStarts(int want)
        {
            var res = new List<(Vector3, float)>();
            if (want <= 0) return res;
            if (CarParkArgs.HunterHold) res.Add((CarParkArgs.HunterAt, CarParkArgs.HunterYaw));
            var cand = new List<Transform>();
            foreach (var t in Markers.HunterStarts)
            {
                bool far = true;
                foreach (var v in PlayerVitals.All)
                    if (v != null && NoiseBus.EffectiveDistance(v.transform.position, t.position) < C.hunterMinStartDistance) far = false;
                if (far) cand.Add(t);
            }
            if (cand.Count == 0) cand.AddRange(Markers.HunterStarts);
            if (cand.Count == 0) { while (res.Count < want) res.Add((Markers.Panel != null ? Markers.Panel.position : Vector3.zero, 0f)); return res; }
            if (want - res.Count >= 2)
            {
                // spec: with two, one on deck 0 and one on deck 3 → the lowest and the highest start
                Transform lo = cand[0], hi = cand[0];
                foreach (var t in cand) { if (t.position.y < lo.position.y) lo = t; if (t.position.y > hi.position.y) hi = t; }
                if (lo == hi && cand.Count > 1) hi = cand[(cand.IndexOf(lo) + 1) % cand.Count];
                res.Add((lo.position, lo.eulerAngles.y));
                res.Add((hi.position, hi.eulerAngles.y));
            }
            while (res.Count < want)
            {
                var t = cand[_rng.Next(cand.Count)];
                res.Add((t.position, t.eulerAngles.y));
            }
            return res;
        }

        // ================================================================== server loop
        void Update()
        {
            if (!IsSpawned) return;
            if (IsServer) ServerTick(Time.deltaTime);
            ClientTick(Time.deltaTime);
        }

        void ServerTick(float dt)
        {
            double now = ServerNow;
            PlayerNoiseTracker.ServerTick(dt, now);
            if (Finished) return;
            ApplyVitalsConfig();
            var ph = PhaseP;
            float t = (float)(now - StartTime);

            if (ph == P.Intro)
            {
                if (PlayerVitals.All.Count == 0) _beat0 = now; // the intro starts when the first survivor is in
                double w = now - _beat0;
                if (_beat == 0 && w >= Mathf.Min(1.5f, _introLen.Value * 0.2f)) { _beat = 1; CueRpc((byte)CpCue.Scrape, Vector3.zero); }
                if (_beat == 1 && w >= Mathf.Min(4.5f, _introLen.Value * 0.4f)) { _beat = 2; SayRpc(0); }
                if (w >= _introLen.Value) EnterSearch();
            }

            ServerFuseCarriers();
            ServerAlarms(now);
            ServerThrowables(now);
            _scanAcc += dt;
            if (_scanAcc >= 0.1) { ServerProximity(now); _scanAcc = 0; }

            if (VBlackouts && ph >= P.Search && now >= _nextBlackout)
            {
                if (_nextBlackout > 0)
                {
                    _lightsOutUntil.Value = now + C.lightsFailDuration;
                    NetLog.Event("carpark", $"BLACKOUT for {C.lightsFailDuration:0}s");
                }
                _nextBlackout = now + C.lightsFailEvery;
            }

            // shutter + exit window
            if (ph == P.Opening || ph == P.Exit)
            {
                if (ph == P.Opening && now >= _nextShutterNoise && Markers.Shutter != null)
                {
                    _nextShutterNoise = now + C.shutterNoiseEvery;
                    NoiseBus.Emit(NoiseKind.Shutter, Markers.Shutter.position + Vector3.up * 1.5f + Vector3.forward * 1f);
                }
                if (ph == P.Opening && now >= _shutterAt.Value + C.shutterOpenSeconds)
                {
                    ServerSetPhase((int)P.Exit);
                    ServerSetObjective("全員、シャッターの外へ出ろ", "Everyone out past the shutter.");
                    NetLog.Event("carpark", $"SHUTTER open — exit window ends in {WindowLeft(now):0}s");
                }
                if (!_windowSaid && now >= _shutterAt.Value + 1.0) { _windowSaid = true; SayRpc(5); }
                if (!_closingSaid && WindowLeft(now) <= 10f) { _closingSaid = true; SayRpc(7); }
                // everyone living is out → clear
                int living = 0, outN = 0;
                foreach (var v in PlayerVitals.All)
                {
                    if (v == null || !v.IsAliveOrDowned) continue;
                    living++;
                    if (_outside.Contains(v.OwnerClientId)) outN++;
                }
                if (living > 0 && outN == living)
                {
                    ServerSetPhase((int)P.Done);
                    ServerClear("全員がシャッターの外へ逃れた。", "Everyone got out past the shutter.");
                    return;
                }
                if (WindowLeft(now) <= 0f || t >= _timeLimit.Value) { ServerLockIn(t >= _timeLimit.Value ? "the emergency lock" : "the exit window closed"); return; }
            }
            else if (t >= _timeLimit.Value)
            {
                ServerSetPhase((int)P.Done);
                ServerFail("非常ロックがかかった。出口は閉ざされたままだ。", "The emergency lock engaged. The exit stays shut.");
                return;
            }
            if (!_warned && _timeLimit.Value - t <= C.timeWarningSeconds && _timeLimit.Value > C.timeWarningSeconds + 30f && ph < P.Opening) { _warned = true; SayRpc(6); }

            if (PlayerVitals.All.Count > 0 && PlayerVitals.CountAliveOrDowned() == 0)
            {
                ServerSetPhase((int)P.Done);
                ServerFail("全員が倒れた。", "Everyone was lost.");
            }
        }

        float WindowLeft(double now) => _shutterAt.Value > 0 ? (float)(_shutterAt.Value + C.exitWindowSeconds - now) : C.exitWindowSeconds;

        void ServerLockIn(string why)
        {
            int saved = 0;
            foreach (var v in PlayerVitals.All)
            {
                if (v == null || !v.IsAliveOrDowned) continue;
                if (_outside.Contains(v.OwnerClientId)) saved++;
                else v.ServerKill("閉じ込められた — locked in");
            }
            ServerSetPhase((int)P.Done);
            NetLog.Event("carpark", $"LOCK-IN ({why}): {saved} outside");
            if (saved > 0) ServerClear($"{saved}人がシャッターの外へ逃れた。残りは閉じ込められた。", $"{saved} got out. The rest were locked in.");
            else ServerFail("シャッターが閉じた。誰も外に出られなかった。", "The shutter closed with everyone still inside.");
        }

        void EnterSearch()
        {
            ServerSetPhase((int)P.Search);
            ServerObjectiveForFuses();
            ServerActivateHunters();
            _nextBlackout = 0;
        }

        void ServerObjectiveForFuses()
        {
            if (_inserted.Value == 0) ServerSetObjective("ヒューズを4つ集め、1階の出口シャッター制御盤へ", "Find 4 fuses and bring them to the shutter panel on the ground floor.");
            else ServerSetObjective($"制御盤のヒューズ {_inserted.Value}/{_fuses.Count} — 残りを探せ", $"Panel fuses {_inserted.Value}/{_fuses.Count} — find the rest.");
        }

        /// <summary>Carriers who go down / die / leave drop their fuses where they are.</summary>
        void ServerFuseCarriers()
        {
            for (int i = 0; i < _fuses.Count; i++)
            {
                var f = _fuses[i];
                if (f.State != FuseState.Carried) continue;
                var v = PlayerVitals.ForClient(f.Carrier);
                if (v != null && v.IsAlive) continue;
                var p = v != null ? v.transform.position : f.Pos;
                f.State = FuseState.Dropped; f.Pos = Ground(p + Vector3.up * 0.5f) + Vector3.up * 0.06f; f.Carrier = PlayerVitals.NoClient;
                _fuses[i] = f;
                NetLog.Event("carpark", $"FUSE {i} dropped at {f.Pos}");
            }
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.State != ItemState.Held) continue;
                var v = PlayerVitals.ForClient(it.Holder);
                if (v != null && v.IsAlive) continue;
                it.State = ItemState.Rest; it.Pos = Ground((v != null ? v.transform.position : it.Pos) + Vector3.up * 0.5f) + Vector3.up * 0.04f; it.Holder = PlayerVitals.NoClient;
                _items[i] = it;
            }
        }

        static Vector3 Ground(Vector3 p)
        {
            if (Physics.Raycast(p, Vector3.down, out var hit, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) return hit.point;
            return p - Vector3.up * 0.5f;
        }

        // ------------------------------------------------------------------ proximity (10 Hz): exit line, brushing cars, doors, hunters at alarms
        void ServerProximity(double now)
        {
            var ph = PhaseP;
            int escaped = 0;
            foreach (var v in PlayerVitals.All)
            {
                if (v == null) continue;
                ulong id = v.OwnerClientId;
                var p = v.transform.position;
                bool outNow = ph >= P.Opening && IsOutside(p) && v.IsAliveOrDowned;
                if (outNow && _outside.Add(id)) NetLog.Event("carpark", $"client{id} ESCAPED past the shutter");
                else if (!outNow && v.IsAliveOrDowned && _outside.Remove(id)) NetLog.Event("carpark", $"client{id} went back inside");
                if (_outside.Contains(id)) escaped++;
                if (!v.IsAlive || _outside.Contains(id) || ph == P.Done) continue;

                float speed = PlayerNoiseTracker.Speed(id);
                // brushing a car while sprinting
                if (speed > PlayerNoiseTracker.SprintFloor && ph >= P.Search)
                {
                    float reach = (VTouchyAlarms ? C.sensitiveBrushDistance : C.brushDistance) + 0.3f;
                    float chance = VTouchyAlarms ? C.sensitiveTripChance : C.sprintTripChance;
                    foreach (var car in Markers.Cars)
                    {
                        if (car.Alarm == null || car.Distance(p) > reach) continue;
                        long key = ((long)id << 20) ^ (car.Index + 1);
                        if (_cooldown.TryGetValue(key, out var until) && now < until) continue;
                        _cooldown[key] = now + C.brushCooldown;
                        double roll = _rng.NextDouble();
                        NetLog.Event("carpark", $"client{id} brushed {car.Root.name} sprinting ({speed:0.0} m/s) roll={roll:0.00} < {chance:0.00}?");
                        if (roll < chance) ServerStartAlarm(car.Index, id, "brushed while sprinting");
                    }
                }
                // stairwell doors
                if (speed > 0.8f)
                    for (int s = 0; s < Markers.Stairs.Count; s++)
                    {
                        var d = Markers.Stairs[s].position - p;
                        if (Mathf.Abs(d.y) > 1.6f || new Vector2(d.x, d.z).sqrMagnitude > C.doorRadius * C.doorRadius) continue;
                        long key = ((long)id << 20) ^ (10000 + s);
                        if (_cooldown.TryGetValue(key, out var until) && now < until) continue;
                        _cooldown[key] = now + C.doorCooldown;
                        float r = C.noise.door * (PlayerNoiseTracker.IsCrouching(id) ? 0.5f : 1f);
                        NoiseBus.Emit(NoiseKind.Door, Markers.Stairs[s].position, id, r);
                    }
            }
            if (_escaped.Value != escaped) _escaped.Value = escaped;

            // test evidence: a hunter reaching a sounding (or recently sounding) car
            foreach (var h in _hunters)
            {
                if (h == null || !h.Active) continue;
                foreach (var a in _alarms)
                {
                    var car = Markers.Cars[a.Car];
                    long key = ((long)h.Index << 32) ^ (long)(a.Until * 10);
                    if (_alarmReachedLogged.Contains(key)) continue;
                    if (NoiseBus.EffectiveDistance(h.transform.position, car.Root.position) < 5f)
                    {
                        _alarmReachedLogged.Add(key);
                        NetLog.Event("carpark", $"hunter{h.Index} reached alarm car {car.Root.name} ({h.State})");
                    }
                }
            }
        }

        // ------------------------------------------------------------------ alarms
        void ServerStartAlarm(int carIdx, ulong by, string how)
        {
            if (carIdx < 0 || carIdx >= Markers.Cars.Count) return;
            var car = Markers.Cars[carIdx];
            if (car.Alarm == null) return;
            double now = ServerNow;
            for (int i = 0; i < _alarms.Count; i++) if (_alarms[i].Car == carIdx) return;
            if (_alarmRearm.TryGetValue(carIdx, out var r) && now < r) return;
            _alarms.Add(new AlarmNet { Car = (short)carIdx, Until = now + C.alarmSeconds });
            _nextAlarmNoise = now;
            NetLog.Event("carpark", $"ALARM {car.Root.name} level {LevelOf(car.Root.position)} by client{by} ({how}) for {C.alarmSeconds:0}s");
        }

        void ServerAlarms(double now)
        {
            for (int i = _alarms.Count - 1; i >= 0; i--)
            {
                if (now < _alarms[i].Until) continue;
                _alarmRearm[_alarms[i].Car] = now + C.alarmRearm;
                NetLog.Event("carpark", $"alarm {Markers.Cars[_alarms[i].Car].Root.name} stopped");
                _alarms.RemoveAt(i);
            }
            if (_alarms.Count > 0 && now >= _nextAlarmNoise)
            {
                _nextAlarmNoise = now + C.alarmNoiseEvery;
                foreach (var a in _alarms)
                {
                    var car = Markers.Cars[a.Car];
                    NoiseBus.Emit(NoiseKind.CarAlarm, car.Alarm != null ? car.Alarm.position : car.Root.position);
                }
            }
        }

        public bool AlarmActive(int carIdx)
        {
            foreach (var a in _alarms) if (a.Car == carIdx) return true;
            return false;
        }

        // ------------------------------------------------------------------ throwables
        void ServerThrowables(double now)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                if (it.State != ItemState.Flying || now < it.T0 + it.Flight) continue;
                it.State = ItemState.Rest; it.Pos = it.End; it.Holder = PlayerVitals.NoClient;
                _items[i] = it;
                NoiseBus.Emit(NoiseKind.ThrowImpact, it.End, NoiseBus.World);
                CueRpc((byte)CpCue.Impact, it.End);
            }
        }

        static readonly RaycastHit[] _rayHits = new RaycastHit[16];

        bool ThrowRay(Vector3 a, Vector3 b, out RaycastHit best)
        {
            best = default;
            var d = b - a; float len = d.magnitude;
            if (len < 1e-4f) return false;
            int n = Physics.RaycastNonAlloc(a, d / len, _rayHits, len, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float bd = float.MaxValue; bool any = false;
            for (int i = 0; i < n; i++)
            {
                var c = _rayHits[i].collider;
                if (c == null || c.GetComponentInParent<PlayerVitals>() != null || c.GetComponentInParent<HunterAI>() != null) continue;
                if (_rayHits[i].distance < bd) { bd = _rayHits[i].distance; best = _rayHits[i]; any = true; }
            }
            return any;
        }

        /// <summary>Server: simulate the throw (bounces off walls/ceilings, stops on the first floor-like surface).
        /// Returns the first segment's start/velocity for the clients' arc and the final resting point.</summary>
        void SimulateThrow(Vector3 origin, Vector3 vel, out Vector3 end, out float flight, out Vector3 v0Out, out Vector3 arcOrigin)
        {
            const float step = 0.02f;
            var g = Physics.gravity;
            var p = origin; var v = vel; float t = 0f; int bounces = 0;
            v0Out = vel; arcOrigin = origin;
            end = origin; flight = 0f;
            while (t < C.maxThrowFlight)
            {
                var np = p + v * step + 0.5f * g * step * step;
                if (ThrowRay(p, np, out var hit))
                {
                    t += step * Mathf.Clamp01(hit.distance / Mathf.Max(1e-4f, (np - p).magnitude));
                    if (hit.normal.y > 0.55f || bounces >= 2)
                    {
                        end = hit.point + hit.normal * 0.04f;
                        if (hit.normal.y <= 0.55f) end = Ground(hit.point + hit.normal * 0.2f) + Vector3.up * 0.04f;
                        flight = t;
                        return;
                    }
                    // a wall/ceiling bounce: the clients only draw the first arc, so restart the arc from here
                    bounces++;
                    v = Vector3.Reflect(v + g * step, hit.normal) * 0.35f;
                    p = hit.point + hit.normal * 0.05f;
                    arcOrigin = p; v0Out = v; t = 0f; // flight is measured from the last bounce for the visual
                    continue;
                }
                v += g * step; p = np; t += step;
            }
            end = Ground(p + Vector3.up * 0.3f) + Vector3.up * 0.04f;
            flight = t;
        }

        // ================================================================== interactions (client side → RPCs)
        public enum Kind : byte { Fuse = 0, Panel = 1, Car = 2, Item = 3 }

        PlayerVitals VitalsOf(GameObject who) => who != null ? who.GetComponentInParent<PlayerVitals>() : null;

        public int CarriedBy(ulong client)
        {
            int n = 0;
            for (int i = 0; i < _fuses.Count; i++) if (_fuses[i].State == FuseState.Carried && _fuses[i].Carrier == client) n++;
            return n;
        }

        public int HeldItem(ulong client)
        {
            for (int i = 0; i < _items.Count; i++) if (_items[i].State == ItemState.Held && _items[i].Holder == client) return i;
            return -1;
        }

        public Vector3 FuseWorld(int i)
        {
            var f = _fuses[i];
            switch (f.State)
            {
                case FuseState.Placed: return Markers.Fuses[f.Spot].position;
                case FuseState.Carried: var v = PlayerVitals.ForClient(f.Carrier); return v != null ? v.transform.position : f.Pos;
                default: return f.Pos;
            }
        }

        public bool CanUse(Kind kind, int idx, GameObject who)
        {
            if (!IsSpawned || Finished || PhaseP == P.Done) return false;
            var v = VitalsOf(who);
            if (v == null || !v.IsAlive) return false;
            ulong id = v.OwnerClientId;
            switch (kind)
            {
                case Kind.Fuse:
                    if (idx < 0 || idx >= _fuses.Count) return false;
                    var s = _fuses[idx].State;
                    return (s == FuseState.Placed || s == FuseState.Dropped) && CarriedBy(id) < C.maxCarry;
                case Kind.Panel: return PhaseP <= P.Search && _inserted.Value < _fuses.Count;
                case Kind.Car: return PhaseP >= P.Search && idx >= 0 && idx < Markers.Cars.Count && !AlarmActive(idx);
                case Kind.Item:
                    if (idx < 0 || idx >= _items.Count) return false;
                    return _items[idx].State == ItemState.Rest && HeldItem(id) < 0;
            }
            return false;
        }

        public float HoldFor(Kind kind, int idx, GameObject who)
        {
            switch (kind)
            {
                case Kind.Fuse: return C.pickupHoldSeconds;
                case Kind.Panel: var v = VitalsOf(who); return v != null && CarriedBy(v.OwnerClientId) > 0 ? C.insertHoldSeconds : 0f;
                case Kind.Car: return C.alarmHoldSeconds;
                default: return 0f;
            }
        }

        public string PromptEN(Kind kind, int idx, GameObject who)
        {
            switch (kind)
            {
                case Kind.Fuse: return "Take the fuse";
                case Kind.Panel: var v = VitalsOf(who); return v != null && CarriedBy(v.OwnerClientId) > 0 ? "Insert a fuse" : $"Shutter panel  {_inserted.Value}/{_fuses.Count}";
                case Kind.Car: return "Smash the window (alarm)";
                default: return idx >= 0 && idx < _items.Count && _items[idx].Kind == 1 ? "Pick up the bottle" : "Pick up the can";
            }
        }

        public string PromptJP(Kind kind, int idx, GameObject who)
        {
            switch (kind)
            {
                case Kind.Fuse: return "ヒューズを取る";
                case Kind.Panel: var v = VitalsOf(who); return v != null && CarriedBy(v.OwnerClientId) > 0 ? "ヒューズを差し込む" : $"シャッター制御盤  {_inserted.Value}/{_fuses.Count}";
                case Kind.Car: return "窓を叩いて警報を鳴らす";
                default: return idx >= 0 && idx < _items.Count && _items[idx].Kind == 1 ? "空き瓶を拾う" : "空き缶を拾う";
            }
        }

        public InteractAnim AnimFor(Kind kind) => kind == Kind.Car ? InteractAnim.PushHeavy : kind == Kind.Panel ? InteractAnim.PressButton : InteractAnim.PickUp;

        public void LocalHold(Kind kind, int idx, GameObject who, bool holding)
        {
            var sync = PlayerNetSync.Of(who);
            if (holding) sync?.LocalInteractAnim(AnimFor(kind));
            sync?.SetLocalBusy(holding);
            HoldRpc((byte)kind, idx, holding);
        }

        public void LocalInteract(Kind kind, int idx, GameObject who)
        {
            var sync = PlayerNetSync.Of(who);
            switch (kind)
            {
                case Kind.Fuse: PickFuseRpc(idx); break;
                case Kind.Panel:
                    var v = VitalsOf(who);
                    if (v != null && CarriedBy(v.OwnerClientId) > 0) InsertFuseRpc();
                    else
                    {
                        sync?.LocalInteractAnim(InteractAnim.PressButton);
                        int left = _fuses.Count - _inserted.Value;
                        GameHUD.Instance?.Toast($"ヒューズがない — あと{left}つ必要だ", $"No fuse — {left} more needed.");
                    }
                    break;
                case Kind.Car: AlarmRpc(idx); break;
                case Kind.Item: sync?.LocalInteractAnim(InteractAnim.PickUp); PickItemRpc(idx); break;
            }
            sync?.SetLocalBusy(false);
        }

        /// <summary>Local player: throw the held can/bottle along the aim direction.</summary>
        public void LocalThrow(Vector3 aim)
        {
            var me = PlayerNetSync.Local;
            if (me == null || HeldItem(me.OwnerClientId) < 0) return;
            me.LocalInteractAnim(InteractAnim.PressButton);
            ThrowRpc(aim.normalized);
        }

        bool Near(ulong id, Vector3 point, out PlayerVitals v)
        {
            v = PlayerVitals.ForClient(id);
            return v != null && v.IsAlive && (v.transform.position + Vector3.up * 0.9f - point).magnitude <= C.controlReach + 0.6f;
        }

        bool HoldOk(ulong id, Kind kind, int idx, float need)
        {
            if (!_holds.TryGetValue(id, out var h) || h.kind != (byte)kind || h.idx != idx) return false;
            if (ServerNow - h.start < need - 0.45) { NetLog.Event("carpark", $"client{id} {kind} completion too early ({ServerNow - h.start:0.00}s < {need:0.0}s)"); return false; }
            _holds.Remove(id);
            return true;
        }

        [Rpc(SendTo.Server)]
        void HoldRpc(byte kind, int idx, bool on, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (on) _holds[id] = (kind, idx, ServerNow);
            else if (_holds.TryGetValue(id, out var h) && h.kind == kind && h.idx == idx) _holds.Remove(id);
        }

        [Rpc(SendTo.Server)]
        void PickFuseRpc(int idx, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (Finished || idx < 0 || idx >= _fuses.Count) return;
            var f = _fuses[idx];
            if (f.State != FuseState.Placed && f.State != FuseState.Dropped) return;
            if (!Near(id, FuseWorld(idx), out _)) { NetLog.Event("carpark", $"client{id} fuse {idx} pickup rejected: too far"); return; }
            if (!HoldOk(id, Kind.Fuse, idx, C.pickupHoldSeconds)) return;
            if (CarriedBy(id) >= C.maxCarry) return;
            f.State = FuseState.Carried; f.Carrier = id;
            _fuses[idx] = f;
            NetLog.Event("carpark", $"FUSE {idx} ({Markers.Fuses[f.Spot].name}) picked up by client{id} (carrying {CarriedBy(id)})");
        }

        [Rpc(SendTo.Server)]
        void InsertFuseRpc(RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (Finished || PhaseP > P.Search || Markers.Panel == null) return;
            if (!Near(id, Markers.Panel.position, out _)) { NetLog.Event("carpark", $"client{id} insert rejected: too far"); return; }
            if (!HoldOk(id, Kind.Panel, 0, C.insertHoldSeconds)) return;
            for (int i = 0; i < _fuses.Count; i++)
            {
                var f = _fuses[i];
                if (f.State != FuseState.Carried || f.Carrier != id) continue;
                f.State = FuseState.Inserted; f.Carrier = PlayerVitals.NoClient; f.Slot = (byte)_inserted.Value;
                _fuses[i] = f;
                _inserted.Value++;
                int left = _fuses.Count - _inserted.Value;
                NetLog.Event("carpark", $"FUSE {i} INSERTED by client{id}: {_inserted.Value}/{_fuses.Count}");
                if (left > 0) { SayRpc((byte)Mathf.Clamp(4 - left, 1, 3)); if (PhaseP == P.Search) ServerObjectiveForFuses(); }
                else ServerOpenShutter();
                return;
            }
        }

        void ServerOpenShutter()
        {
            if (PhaseP == P.Intro) ServerActivateHunters();
            _shutterAt.Value = ServerNow;
            _nextShutterNoise = ServerNow;
            ServerSetPhase((int)P.Opening);
            ServerSetObjective("シャッターが開く — 1階の出口へ急げ", "The shutter is opening — get to the ground-floor exit.");
            SayRpc(4);
            NetLog.Event("carpark", "SHUTTER opening (all fuses in)");
        }

        [Rpc(SendTo.Server)]
        void AlarmRpc(int car, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (Finished || car < 0 || car >= Markers.Cars.Count || Markers.Cars[car].Alarm == null) return;
            if (!Near(id, Markers.Cars[car].Alarm.position, out _)) { NetLog.Event("carpark", $"client{id} alarm rejected: too far"); return; }
            if (!HoldOk(id, Kind.Car, car, C.alarmHoldSeconds)) return;
            NoiseBus.Emit(NoiseKind.Glass, Markers.Cars[car].Alarm.position, id);
            CueRpc((byte)CpCue.Glass, Markers.Cars[car].Alarm.position);
            ServerStartAlarm(car, id, "deliberate");
        }

        [Rpc(SendTo.Server)]
        void PickItemRpc(int idx, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (Finished || idx < 0 || idx >= _items.Count) return;
            var it = _items[idx];
            if (it.State != ItemState.Rest || HeldItem(id) >= 0) return;
            if (!Near(id, it.Pos, out _)) return;
            it.State = ItemState.Held; it.Holder = id;
            _items[idx] = it;
            NetLog.Event("carpark", $"client{id} picked up item {idx} ({(it.Kind == 1 ? "bottle" : "can")})");
        }

        [Rpc(SendTo.Server)]
        void ThrowRpc(Vector3 dir, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            int idx = HeldItem(id);
            var v = PlayerVitals.ForClient(id);
            if (idx < 0 || v == null || !v.IsAlive) return;
            if (dir.sqrMagnitude < 0.01f || float.IsNaN(dir.x)) dir = v.transform.forward;
            dir.Normalize();
            dir.y = Mathf.Clamp(dir.y, -0.4f, 0.8f);
            dir.Normalize();
            var flat = new Vector3(dir.x, 0, dir.z).normalized;
            var origin = v.transform.position + Vector3.up * 1.45f + flat * 0.35f;
            var vel = dir * C.throwSpeed + Vector3.up * C.throwUpBias;
            SimulateThrow(origin, vel, out var end, out var flight, out var v0, out var arcStart);
            var it = _items[idx];
            it.State = ItemState.Flying; it.Holder = id; it.Pos = arcStart; it.Vel = v0; it.End = end; it.T0 = ServerNow; it.Flight = Mathf.Max(0.05f, flight);
            _items[idx] = it;
            NetLog.Event("carpark", $"client{id} THREW item {idx}: lands at ({end.x:0.0},{end.y:0.0},{end.z:0.0}) after {flight:0.00}s");
        }

        // ------------------------------------------------------------------ noise relay (INoiseRelay: the local player's reporter calls these)
        public void SendStep(bool landing, byte level) { if (IsSpawned) NoiseStepRpc(landing, level); }
        public void SendStance(bool crouch) { if (IsSpawned) NoiseStanceRpc(crouch); }

        [Rpc(SendTo.Server, Delivery = RpcDelivery.Unreliable)]
        void NoiseStepRpc(bool landing, byte level, RpcParams p = default)
        {
            if (_outside.Contains(p.Receive.SenderClientId)) return;
            PlayerNoiseTracker.OnReport(p.Receive.SenderClientId, landing, level, ServerNow);
        }

        [Rpc(SendTo.Server)]
        void NoiseStanceRpc(bool crouch, RpcParams p = default) => PlayerNoiseTracker.OnStance(p.Receive.SenderClientId, crouch);

        // ================================================================== PA + cues (all peers)
        static readonly string[,] Lines =
        {
            { "出口を開けろ。ヒューズは四つ。", "Open the exit. Four fuses." },                                // 0
            { "ヒューズ確認。残り三つ。", "Fuse accepted. Three to go." },                                    // 1
            { "残り二つ。", "Two to go." },                                                                   // 2
            { "残り一つ。", "One to go." },                                                                   // 3
            { "電源復旧。シャッターを開放する。", "Power restored. Opening the shutter." },                    // 4
            { "六十秒後に非常ロックがかかる。", "The emergency lock engages in sixty seconds." },              // 5
            { "非常ロックまで、あと二分。", "Two minutes until the emergency lock." },                         // 6
            { "シャッター閉鎖まで、十秒。", "Ten seconds until the shutter closes." },                         // 7
        };

        [Rpc(SendTo.ClientsAndHost)]
        void SayRpc(byte id)
        {
            if (id >= Lines.GetLength(0)) return;
            NetLog.Event("subtitle", $"PA {Lines[id, 1]}");
            PlayUi("chime", 0.7f);
            Subtitles.Say("場内放送  PA", Lines[id, 0], Lines[id, 1], 5f);
        }

        public enum CpCue : byte { Scrape = 0, Glass = 1, Impact = 2 }

        [Rpc(SendTo.ClientsAndHost)]
        void CueRpc(byte cue, Vector3 pos)
        {
            switch ((CpCue)cue)
            {
                case CpCue.Scrape: PlayUi("scrape", 0.35f); break;
                case CpCue.Glass: ProceduralSfx.PlayAt("glass", pos, 1f, 25f); break;
                case CpCue.Impact: ProceduralSfx.PlayAt("impact", pos, 0.9f, 25f); break;
            }
        }

        // ================================================================== HUD
        public override void GetReadouts(List<Readout> list)
        {
            var me = PlayerVitals.Local;
            int carry = me != null ? CarriedBy(me.OwnerClientId) : 0;
            list.Add(new Readout("ヒューズ", "Fuses", $"{_inserted.Value}/{Mathf.Max(1, _fuses.Count)}" + (carry > 0 ? $"  +{carry}" : "")));
            var ph = PhaseP;
            if ((ph == P.Opening || ph == P.Exit) && _shutterAt.Value > 0)
            {
                float left = Mathf.Max(0f, WindowLeft(ServerNow));
                list.Add(new Readout("出口", "Exit", Clock(left), left < 20f));
            }
            else
            {
                float left = Mathf.Max(0f, _timeLimit.Value - Elapsed);
                list.Add(new Readout("非常ロック", "Lock", Clock(left), left < C.timeWarningSeconds));
            }
        }

        public override bool GetProgress(out string jp, out string en, out float value)
        {
            jp = en = null; value = 0f;
            var ph = PhaseP;
            if (ph == P.Opening)
            {
                value = Mathf.Clamp01((float)(ServerNow - _shutterAt.Value) / C.shutterOpenSeconds);
                jp = "シャッター上昇中"; en = "Shutter rising";
                return true;
            }
            if (ph == P.Exit)
            {
                float left = Mathf.Max(0f, WindowLeft(ServerNow));
                value = left / C.exitWindowSeconds;
                jp = $"脱出 {_escaped.Value} — 閉鎖まで {Mathf.CeilToInt(left)}"; en = $"Out: {_escaped.Value} — closing in {Mathf.CeilToInt(left)}";
                return true;
            }
            return false;
        }

        public int HunterCount => _hunterCount.Value;
    }
}
