using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using HollowHours.World;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Trials
{
    /// <summary>
    /// LAST TRAIN (Thread II) — docs/trials/LAST_TRAIN.md. Server-authoritative:
    /// Wake → Power (breaker, sparks down players) → Uncouple car 6 → Uncouple car 5 → Brake (both ends / solo) → Braking → Clear,
    /// or the train reaches the terminus → crash → Fail. The train never moves; detached cars move along −Z by s(t),
    /// computed on every client from the synced server time, and passed to TrainWorld.SetCarDetached.
    /// </summary>
    public class LastTrainTrial : TrialController, ISpawnOverride
    {
        public enum P { Wake = 0, Power = 1, Uncouple6 = 2, Uncouple5 = 3, Brake = 4, Braking = 5, Stopped = 6, Crashed = 7 }

        public LastTrainConfig config;

        readonly NetworkVariable<float> _distance = new NetworkVariable<float>(9000f);
        readonly NetworkVariable<float> _speed = new NetworkVariable<float>(95f);
        readonly NetworkVariable<bool> _power = new NetworkVariable<bool>(false);
        readonly NetworkVariable<double> _sparkOrigin = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _release6At = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _release5At = new NetworkVariable<double>(0);
        readonly NetworkVariable<byte> _brakeHeld = new NetworkVariable<byte>(0);   // bit0 cab, bit1 car 4
        readonly NetworkVariable<float> _brakeProgress = new NetworkVariable<float>(0f);
        readonly NetworkVariable<bool> _soloBrake = new NetworkVariable<bool>(false);

        public override string TrialId => "last_train";
        public override string TitleJP => "終電";
        public override string TitleEN => "Last Train";
        public override int Rank => 2;
        public override string SealId => "thread_02_last_train";

        public P PhaseP => (P)Phase;
        public float DistanceM => _distance.Value;
        public float SpeedKmh => _speed.Value;
        public bool PowerOn => _power.Value;
        LastTrainConfig C => config != null ? config : (config = ScriptableObject.CreateInstance<LastTrainConfig>());

        // markers (all peers)
        readonly Transform[] _cars = new Transform[7];
        Transform _breaker, _sparks, _rel6, _rel5, _brake1, _brake2;

        // Train space, measured from the scene (robust to art scenes whose train runs along -z, is rotated or offset):
        // TrainZ = metres along the direction of travel from car 1's pivot; car n's front/rear are measured, not assumed.
        Vector3 _fwd = Vector3.forward;
        readonly float[] _front = new float[7], _rear = new float[7];
        readonly Vector3[] _carBaseLocal = new Vector3[7];
        float _floorY;
        public float TrainZ(Vector3 world) => _cars[1] != null ? Vector3.Dot(world - _cars[1].position, _fwd) : world.z;
        public float CarFront(int n) => _front[Mathf.Clamp(n, 1, 6)];
        public float CarRear(int n) => _rear[Mathf.Clamp(n, 1, 6)];
        public Vector3 Forward => _fwd;
        /// <summary>World point on car n's centre line, <paramref name="frac"/> of the way from its front (0) to its rear (1).</summary>
        public Vector3 CarPoint(int n, float frac)
        {
            var c = _cars[Mathf.Clamp(n, 1, 6)];
            if (c == null) return Vector3.zero;
            return c.position - _fwd * (C.carLength * frac);
        }

        // server state
        readonly Dictionary<ulong, double> _breakerHolders = new Dictionary<ulong, double>();
        readonly ulong[] _brakeHolder = { PlayerVitals.NoClient, PlayerVitals.NoClient };
        readonly double[] _brakeStart = new double[2];
        // A brake whose full hold ring ends while the partner is on the other brake stays "latched" (lever kept down)
        // for up to brakeTeamSeconds, so two players whose rings are slightly out of step still finish the overlap.
        readonly double[] _brakeLatch = new double[2];
        float _overlap;
        double _wakeBeat, _endBeat;
        int _beat;
        bool _sparkWasActive, _allLost;

        // client state
        P _seenPhase = (P)(-1);
        bool _seenPower;
        float _prevS6, _prevS5;
        float _lcdTimer;
        int _lastCountdown6 = -1, _lastCountdown5 = -1;
        bool _sparkFxActive, _sparkWasBurst;

        TrainWorld TW => TrainWorld.Instance;

        // ================================================================== spawn
        public override void OnNetworkSpawn()
        {
            FindMarkers();
            base.OnNetworkSpawn();
            if (!IsServer)
            {
                // late joiner: no wake fade if the run is already going
            }
            ClientEnter();
        }

        void FindMarkers()
        {
            var train = GameObject.Find("Train");
            for (int n = 1; n <= 6; n++)
            {
                var car = TW != null ? TW.GetCar(n) : null;
                if (car == null && train != null) car = train.transform.Find("Car_" + n);
                _cars[n] = car;
            }
            _brake1 = FindUnder(_cars[1], "CTRL_Brake");
            _breaker = FindUnder(_cars[2], "CTRL_Breaker");
            _sparks = FindUnder(_cars[2], "FX_Sparks");
            _brake2 = FindUnder(_cars[4], "CTRL_Brake2");
            _rel5 = FindUnder(_cars[5], "CTRL_Release_5");
            _rel6 = FindUnder(_cars[6], "CTRL_Release_6");
            MeasureTrain();
            TrainControl.Attach(_breaker, TrainControlKind.Breaker, this);
            TrainControl.Attach(_rel6, TrainControlKind.Release6, this);
            TrainControl.Attach(_rel5, TrainControlKind.Release5, this);
            TrainControl.Attach(_brake1, TrainControlKind.Brake, this);
            TrainControl.Attach(_brake2, TrainControlKind.Brake2, this);
            NetLog.Event("trial", $"markers: cars={CountCars()} breaker={_breaker != null} rel6={_rel6 != null} rel5={_rel5 != null} brake={_brake1 != null} brake2={_brake2 != null} trainWorld={TW != null}");
        }

        void MeasureTrain()
        {
            if (_cars[1] != null && _cars[2] != null)
            {
                var d = _cars[1].position - _cars[2].position; d.y = 0f;
                if (d.sqrMagnitude > 1f) _fwd = d.normalized;
            }
            _floorY = _cars[1] != null ? _cars[1].position.y : 0f;
            bool mismatch = false;
            for (int n = 1; n <= 6; n++)
            {
                if (_cars[n] != null) _carBaseLocal[n] = _cars[n].localPosition;
                _front[n] = _cars[n] != null ? TrainZ(_cars[n].position) : C.CarFrontZ(n) - C.CarFrontZ(1);
                _rear[n] = _front[n] - C.carLength;
                if (Mathf.Abs(_front[n] - (C.CarFrontZ(n) - C.CarFrontZ(1))) > 1f) mismatch = true;
            }
            NetLog.Event("trial", $"train space: fwd={_fwd} car fronts=[{_front[1]:0.#}, {_front[2]:0.#}, {_front[3]:0.#}, {_front[4]:0.#}, {_front[5]:0.#}, {_front[6]:0.#}]" +
                (mismatch ? " (differs from LastTrainConfig spacing; using the scene's layout)" : ""));
        }

        int CountCars() { int c = 0; for (int i = 1; i <= 6; i++) if (_cars[i] != null) c++; return c; }

        static Transform FindUnder(Transform root, string name)
        {
            if (root == null) return null;
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }

        protected override string PhaseName(int phase) => ((P)phase).ToString();

        protected override void ServerBegin()
        {
            _distance.Value = NetLaunchArgs.Distance > 0 ? NetLaunchArgs.Distance : C.startDistance;
            _speed.Value = C.startSpeedKmh;
            _power.Value = false;
            _sparkOrigin.Value = ServerNow;
            foreach (var v in PlayerVitals.All) { v.bleedOutSeconds = C.bleedOutSeconds; v.reviveHoldSeconds = C.reviveHoldSeconds; }
            ServerSetPhase((int)P.Wake);
            ServerSetObjective("", "");
            _wakeBeat = ServerNow;
            _beat = 0;
        }

        // ================================================================== server loop
        void Update()
        {
            if (!IsSpawned) return;
            if (IsServer) ServerTick(Time.deltaTime);
            ClientTick();
        }

        void ServerTick(float dt)
        {
            double now = ServerNow;
            var ph = PhaseP;

            // Ending beats
            if (ph == P.Stopped && !Finished && now >= _endBeat)
            {
                ServerClear("列車は終点の手前で止まった。", "The train stopped short of the buffer stop.");
                return;
            }
            if (ph == P.Crashed && !Finished && now >= _endBeat)
            {
                if (_allLost) ServerFail("全員が失われた。", "Everyone was lost.");
                else ServerFail("列車は終点に激突した。", "The train hit the end of the line.");
                return;
            }
            if (Finished || ph == P.Stopped || ph == P.Crashed) return;

            foreach (var v in PlayerVitals.All) { if (v != null) { v.bleedOutSeconds = C.bleedOutSeconds; v.reviveHoldSeconds = C.reviveHoldSeconds; } }

            // Speed & distance
            float t = (float)(now - StartTime);
            float v0 = _speed.Value;
            if (ph == P.Braking) v0 = Mathf.Max(0f, v0 - C.brakeDecel * 3.6f * dt);
            else v0 = Mathf.Min(C.maxSpeedKmh, C.startSpeedKmh + Mathf.Floor(t / C.runawayIntervalSeconds) * C.runawayStepKmh);
            _speed.Value = v0;
            _distance.Value = Mathf.Max(0f, _distance.Value - v0 / 3.6f * dt);

            if (_distance.Value <= 0f) { ServerCrash(); return; }
            if (ph == P.Braking && v0 <= 0.01f)
            {
                _speed.Value = 0f;
                ServerSetPhase((int)P.Stopped);
                ServerSetObjective("", "");
                SayRpc(6);
                _endBeat = now + C.clearDelay;
                return;
            }

            // Wake beats
            if (ph == P.Wake)
            {
                double w = now - _wakeBeat;
                if (_beat == 0 && w >= 4.0) { _beat = 1; SayRpc(0); }
                if (_beat == 1 && w >= 9.0) { _beat = 2; ServerSetObjective("列車を止める方法を探せ", "Find a way to stop the train."); }
                if (w >= C.wakeSeconds) EnterPower();
            }

            // Sparks at the breaker while power is off
            if (!_power.Value && (ph == P.Wake || ph == P.Power))
            {
                bool burst = SparkActive(now);
                if (burst && _breakerHolders.Count > 0)
                {
                    var hit = new List<ulong>();
                    // A hold that is due to finish within the grace window counts as finished (latency / frame tolerance).
                    foreach (var kv in _breakerHolders)
                        if (now < kv.Value + C.breakerHoldSeconds - C.sparkGrace) hit.Add(kv.Key);
                    foreach (var id in hit)
                    {
                        _breakerHolders.Remove(id);
                        var pv = PlayerVitals.ForClient(id);
                        if (pv != null) { NetLog.Event("trial", $"sparks hit client{id}"); pv.ServerDown("sparks at the breaker"); }
                    }
                }
                _sparkWasActive = burst;
            }

            // Uncoupling
            ServerCarLogic(6, _release6At.Value, now);
            ServerCarLogic(5, _release5At.Value, now);
            if (ph == P.Uncouple6 && _release6At.Value > 0 && C.Separation((float)(now - _release6At.Value)) > C.lostAtSeparation + 1.5f)
            {
                ServerSetPhase((int)P.Uncouple5);
                ServerSetObjective("5号車も切り離せ — 解放ハンドルは5号車", "Uncouple car 5 too — its release handle is in car 5.");
                SayRpc(3);
            }
            if (ph == P.Uncouple5 && _release5At.Value > 0 && C.Separation((float)(now - _release5At.Value)) > C.lostAtSeparation + 1.5f)
                EnterBrake();

            // Brake (two ends)
            if (ph == P.Brake)
            {
                bool solo = PlayerVitals.CountAliveOrDowned() <= 1;
                if (_soloBrake.Value != solo) { _soloBrake.Value = solo; ServerBrakeObjective(); }
                byte held = 0;
                for (int i = 0; i < 2; i++)
                {
                    var id = _brakeHolder[i];
                    if (id == PlayerVitals.NoClient) continue;
                    if (_brakeLatch[i] > 0 && (now > _brakeLatch[i] || _brakeHolder[1 - i] == PlayerVitals.NoClient))
                    { _brakeLatch[i] = 0; _brakeHolder[i] = PlayerVitals.NoClient; continue; }
                    var pv = PlayerVitals.ForClient(id);
                    var ctl = i == 0 ? _brake1 : _brake2;
                    if (pv == null || !pv.IsAlive || ctl == null || (pv.transform.position - ctl.position).magnitude > C.controlReach + 0.8f)
                    { _brakeHolder[i] = PlayerVitals.NoClient; continue; }
                    held |= (byte)(1 << i);
                }
                _brakeHeld.Value = held;
                if (!solo)
                {
                    _overlap = held == 3 ? _overlap + dt : 0f;
                    _brakeProgress.Value = Mathf.Clamp01(_overlap / C.brakeTeamSeconds);
                    if (_overlap >= C.brakeTeamSeconds) EngageBrake("both ends");
                }
                else
                {
                    double s = _brakeHolder[0] != PlayerVitals.NoClient ? now - _brakeStart[0] : 0;
                    _brakeProgress.Value = Mathf.Clamp01((float)(s / C.brakeSoloSeconds));
                }
            }

            // Falls, and everyone gone
            foreach (var v in PlayerVitals.All)
            {
                if (v == null || !v.IsAliveOrDowned) continue;
                if (v.transform.position.y < _floorY + C.gapFallY) v.ServerKill("fell between the cars");
            }
            if (PlayerVitals.All.Count > 0 && PlayerVitals.CountAliveOrDowned() == 0)
            {
                _allLost = true;
                ServerSetPhase((int)P.Crashed);
                _endBeat = now + C.crashFailDelay;
                NetLog.Event("trial", "everyone lost");
            }
        }

        bool SparkActive(double now)
        {
            double k = (now - _sparkOrigin.Value) % C.sparkPeriod;
            return k >= C.sparkPeriod - C.sparkBurst;
        }

        /// <summary>Seconds until the next burst starts (0 while bursting).</summary>
        public float SparkIn(double now)
        {
            double k = (now - _sparkOrigin.Value) % C.sparkPeriod;
            double start = C.sparkPeriod - C.sparkBurst;
            return k >= start ? 0f : (float)(start - k);
        }

        void ServerCarLogic(int car, double releaseAt, double now)
        {
            if (releaseAt <= 0 || now < releaseAt) return;
            float s = C.Separation((float)(now - releaseAt));
            if (s <= C.lostAtSeparation) return;
            float frontEdge = CarRear(car - 1) - 0.25f; // behind the rear wall of the car in front (train space)
            foreach (var v in PlayerVitals.All)
            {
                if (v == null || !v.IsAliveOrDowned) continue;
                if (TrainZ(v.transform.position) < frontEdge) v.ServerKill($"left behind in car {car}");
            }
        }

        void EnterPower()
        {
            ServerSetPhase((int)P.Power);
            ServerSetObjective("2号車の配電盤を復旧せよ — 火花の合間に長押し", "Restore power at the breaker in car 2 — hold it between the sparks.");
        }

        void EnterBrake()
        {
            ServerSetPhase((int)P.Brake);
            _soloBrake.Value = PlayerVitals.CountAliveOrDowned() <= 1;
            ServerBrakeObjective();
            SayRpc(4);
        }

        void ServerBrakeObjective()
        {
            if (_soloBrake.Value) ServerSetObjective("運転台（1号車）のブレーキを長押し", "Hold the brake in the driver's cab (car 1).");
            else ServerSetObjective("1号車と4号車のブレーキを同時に長押し", "Hold both brakes at once — the cab (car 1) and car 4.");
        }

        void EngageBrake(string how)
        {
            if (PhaseP != P.Brake) return;
            ServerSetPhase((int)P.Braking);
            _brakeProgress.Value = 1f;
            ServerSetObjective("しっかりつかまれ", "Hold on.");
            NetLog.Event("trial", $"BRAKE engaged ({how}) at {_distance.Value:F0} m, {_speed.Value:F0} km/h");
            SayRpc(5);
        }

        void ServerCrash()
        {
            ServerSetPhase((int)P.Crashed);
            ServerSetObjective("", "");
            foreach (var v in PlayerVitals.All) if (v != null) v.ServerKill("crash");
            _endBeat = ServerNow + C.crashFailDelay;
            NetLog.Event("trial", "CRASH at the terminus");
        }

        // ================================================================== interactions (client side → RPC)
        public bool CanUse(TrainControlKind kind, GameObject who)
        {
            if (!IsSpawned || Finished) return false;
            var v = who != null ? who.GetComponentInParent<PlayerVitals>() : null;
            if (v == null || !v.IsAlive) return false;
            var ph = PhaseP;
            switch (kind)
            {
                case TrainControlKind.Breaker: return !_power.Value && (ph == P.Wake || ph == P.Power);
                case TrainControlKind.Release6: return ph == P.Uncouple6 && _release6At.Value <= 0;
                case TrainControlKind.Release5: return ph == P.Uncouple5 && _release5At.Value <= 0;
                case TrainControlKind.Brake: return ph <= P.Brake;
                case TrainControlKind.Brake2: return ph <= P.Brake && !_soloBrake.Value;
            }
            return false;
        }

        public float HoldSecondsFor(TrainControlKind kind)
        {
            switch (kind)
            {
                case TrainControlKind.Breaker: return C.breakerHoldSeconds;
                case TrainControlKind.Brake:
                case TrainControlKind.Brake2:
                    if (PhaseP != P.Brake) return 0f; // tap: "no response"
                    return _soloBrake.Value ? C.brakeSoloSeconds : C.brakeHoldWindow;
                default: return 0f;
            }
        }

        public string PromptEN(TrainControlKind k)
        {
            switch (k)
            {
                case TrainControlKind.Breaker: return "Reset the breaker";
                case TrainControlKind.Release6: case TrainControlKind.Release5: return "Pull the release handle";
                default: return PhaseP == P.Brake ? "Hold the brake" : "Try the brake";
            }
        }

        public string PromptJP(TrainControlKind k)
        {
            switch (k)
            {
                case TrainControlKind.Breaker: return "配電盤を戻す";
                case TrainControlKind.Release6: case TrainControlKind.Release5: return "解放ハンドルを引く";
                default: return PhaseP == P.Brake ? "ブレーキを握る" : "ブレーキを試す";
            }
        }

        public void LocalHold(TrainControlKind kind, GameObject who, bool holding, bool finished)
        {
            var sync = PlayerNetSync.Of(who);
            if (holding) sync?.LocalInteractAnim(kind == TrainControlKind.Breaker ? InteractAnim.PushHeavy : InteractAnim.PullLever);
            sync?.SetLocalBusy(holding);
            if (!holding && finished) return; // Interact sends the completion
            switch (kind)
            {
                case TrainControlKind.Breaker: BreakerHoldRpc(holding, ServerNow); break;
                case TrainControlKind.Brake: BrakeHoldRpc(0, holding); break;
                case TrainControlKind.Brake2: BrakeHoldRpc(1, holding); break;
            }
        }

        public void LocalInteract(TrainControlKind kind, GameObject who)
        {
            var sync = PlayerNetSync.Of(who);
            switch (kind)
            {
                case TrainControlKind.Breaker: BreakerCompleteRpc(); break;
                case TrainControlKind.Release6: sync?.LocalInteractAnim(InteractAnim.PullLever); ReleaseRpc(6); break;
                case TrainControlKind.Release5: sync?.LocalInteractAnim(InteractAnim.PullLever); ReleaseRpc(5); break;
                case TrainControlKind.Brake:
                case TrainControlKind.Brake2:
                    if (PhaseP != P.Brake)
                    {
                        sync?.LocalInteractAnim(InteractAnim.PullLever);
                        if (PhaseP < P.Brake)
                            GameHUD.Instance?.Toast(_power.Value ? "重量超過 — ブレーキが効かない" : "反応がない。電源が落ちている。",
                                                     _power.Value ? "Overweight — the brake won't hold." : "Nothing. There's no power.");
                        return;
                    }
                    BrakeCompleteRpc(kind == TrainControlKind.Brake ? 0 : 1);
                    break;
            }
            sync?.SetLocalBusy(false);
        }

        bool Near(ulong client, Transform ctl, out PlayerVitals pv)
        {
            pv = PlayerVitals.ForClient(client);
            return pv != null && pv.IsAlive && ctl != null && (pv.transform.position - ctl.position).magnitude <= C.controlReach + 0.5f;
        }

        [Rpc(SendTo.Server)]
        void BreakerHoldRpc(bool holding, double clientServerTime, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (!holding) { _breakerHolders.Remove(id); return; }
            if (_power.Value || !Near(id, _breaker, out _)) return;
            // The client's own (server-synced) clock for when it started, clamped to a sane latency window.
            double now = ServerNow;
            _breakerHolders[id] = System.Math.Min(now, System.Math.Max(now - 0.75, clientServerTime));
            NetLog.Event("trial", $"client{id} holding breaker (next spark in {SparkIn(ServerNow):F1}s)");
        }

        [Rpc(SendTo.Server)]
        void BreakerCompleteRpc(RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (_power.Value || !_breakerHolders.TryGetValue(id, out var start)) return;
            _breakerHolders.Remove(id);
            if (ServerNow - start < C.breakerHoldSeconds - 0.4) { NetLog.Event("trial", $"breaker completion from client{id} too early"); return; }
            if (!Near(id, _breaker, out _)) return;
            _power.Value = true;
            _breakerHolders.Clear();
            NetLog.Event("trial", $"POWER restored by client{id}");
            SayRpc(1);
            ServerSetPhase((int)P.Uncouple6);
            ServerSetObjective("後部車両を切り離せ — 6号車の解放ハンドル", "Uncouple the rear cars — release handle in car 6.");
            _wakeBeat = ServerNow;
            SayDelayed(2, 3.5f);
        }

        void SayDelayed(int id, float seconds) => StartCoroutine(SayLater(id, seconds));
        System.Collections.IEnumerator SayLater(int id, float s) { yield return new WaitForSeconds(s); if (!Finished) SayRpc(id); }

        [Rpc(SendTo.Server)]
        void ReleaseRpc(int car, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            var ctl = car == 6 ? _rel6 : _rel5;
            if (!Near(id, ctl, out _)) return;
            if (car == 6 && PhaseP == P.Uncouple6 && _release6At.Value <= 0)
            {
                _release6At.Value = ServerNow + C.releaseCountdown;
                ServerSetObjective("6号車から離れろ！", "Get out of car 6!");
                NetLog.Event("trial", $"RELEASE 6 pulled by client{id}");
            }
            else if (car == 5 && PhaseP == P.Uncouple5 && _release5At.Value <= 0)
            {
                _release5At.Value = ServerNow + C.releaseCountdown;
                ServerSetObjective("5号車から離れろ！", "Get out of car 5!");
                NetLog.Event("trial", $"RELEASE 5 pulled by client{id}");
            }
        }

        /// <summary>Server: a full hold ring ended while the partner holds the other brake → keep this end held a little longer.</summary>
        bool TryLatch(int end, ulong id)
        {
            if (_soloBrake.Value || _brakeHolder[1 - end] == PlayerVitals.NoClient) return false;
            if (ServerNow - _brakeStart[end] < C.brakeHoldWindow - 0.6) return false;
            _brakeLatch[end] = ServerNow + C.brakeTeamSeconds;
            NetLog.Event("trial", $"client{id} brake {(end == 0 ? "cab" : "car4")} latched while the partner holds");
            return true;
        }

        [Rpc(SendTo.Server)]
        void BrakeHoldRpc(int end, bool holding, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (end < 0 || end > 1 || PhaseP != P.Brake) return;
            if (!holding)
            {
                if (_brakeHolder[end] != id || _brakeLatch[end] > 0 || TryLatch(end, id)) return;
                _brakeHolder[end] = PlayerVitals.NoClient;
                return;
            }
            if (!Near(id, end == 0 ? _brake1 : _brake2, out _)) return;
            if (_brakeHolder[1 - end] == id) return; // one player can't be at both ends
            _brakeHolder[end] = id; _brakeStart[end] = ServerNow; _brakeLatch[end] = 0;
            NetLog.Event("trial", $"client{id} holding brake {(end == 0 ? "cab" : "car4")}");
        }

        [Rpc(SendTo.Server)]
        void BrakeCompleteRpc(int end, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (end < 0 || end > 1 || PhaseP != P.Brake) return;
            if (_soloBrake.Value && end == 0 && _brakeHolder[0] == id && ServerNow - _brakeStart[0] >= C.brakeSoloSeconds - 0.4)
            { EngageBrake("solo"); return; }
            if (_brakeHolder[end] == id && (_brakeLatch[end] > 0 || TryLatch(end, id))) return; // latched: the partner is catching up
            if (_brakeHolder[end] == id) _brakeHolder[end] = PlayerVitals.NoClient;
            if (!_soloBrake.Value) BothEndsHintRpc(RpcTarget.Single(id, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams)]
        void BothEndsHintRpc(RpcParams p) =>
            GameHUD.Instance?.Toast("もう一方のブレーキも同時に握る必要がある", "The other brake has to be held at the same time.");

        // ================================================================== PA (all peers)
        static readonly string[,] Lines =
        {
            { "この列車は、終点まで停車いたしません。", "This train will not stop before the last station." },                                 // 0
            { "電源が復旧しました。重量超過のため、ブレーキは使用できません。", "Power restored. The train is overweight; the brake cannot be used." }, // 1
            { "後部車両を切り離してください。", "Uncouple the rear cars." },                                                                    // 2
            { "引き続き、5号車を切り離してください。", "Now uncouple car 5." },                                                                  // 3
            { "ブレーキが使用可能になりました。両端のブレーキを同時に操作してください。", "The brake is now available. Operate the brakes at both ends together." }, // 4
            { "非常ブレーキ作動。", "Emergency brake applied." },                                                                               // 5
            { "停車しました。", "The train has stopped." },                                                                                     // 6
        };

        [Rpc(SendTo.ClientsAndHost)]
        void SayRpc(int id)
        {
            if (id < 0 || id >= Lines.GetLength(0)) return;
            TW?.PlayEvent("chime");
            string en = Lines[id, 1];
            if (id == 4 && _soloBrake.Value) en = "The brake is now available.";
            string jp = id == 4 && _soloBrake.Value ? "ブレーキが使用可能になりました。" : Lines[id, 0];
            Subtitles.Say("車内放送  PA", jp, en, 5f);
        }

        // ================================================================== client presentation
        void ClientEnter()
        {
            var hud = GameHUD.Instance;
            if (hud != null && Elapsed < 3f)
            {
                hud.SetBlack(1f);
                hud.FadeTo(0f, 3.5f, 1.2f);
                hud.Hint("move", "左スティックで移動、右側をドラッグで視点", "Move with the left stick, drag the right side to look.");
                hud.Hint("camera", "カメラボタンで一人称／三人称を切替", "The camera button switches first / third person.");
                hud.Hint("sprint", "スティックを押し込んでダッシュ", "Push the stick all the way to sprint.");
                hud.Hint("crouch", "しゃがむボタンで低い姿勢に", "The crouch button keeps you low.");
            }
            TW?.Flicker(4f);
            TW?.SetInteriorPower(_power.Value);
            _seenPower = _power.Value;
        }

        void ClientTick()
        {
            var tw = TW;
            double now = ServerNow;
            var ph = PhaseP;
            if (tw != null)
            {
                tw.SpeedKmh = _speed.Value;
                tw.DistanceToTerminus = _distance.Value;
            }

            // detached cars
            float s6 = _release6At.Value > 0 ? C.Separation((float)(now - _release6At.Value)) : 0f;
            float s5 = _release5At.Value > 0 ? C.Separation((float)(now - _release5At.Value)) : 0f;
            s6 = Mathf.Min(s6, 3000f); s5 = Mathf.Min(s5, 3000f);
            if (tw != null)
            {
                tw.SetCarDetached(6, s6);
                tw.SetCarDetached(5, s5);
            }
            else
            {
                PlaceDetached(6, s6);
                PlaceDetached(5, s5);
            }
            CarryLocal(s6 - _prevS6, s5 - _prevS5);
            _prevS6 = s6; _prevS5 = s5;

            // phase changes → one-shot presentation
            if (ph != _seenPhase)
            {
                var prev = _seenPhase; _seenPhase = ph;
                OnPhaseShown(prev, ph);
            }
            if (_power.Value != _seenPower)
            {
                _seenPower = _power.Value;
                tw?.SetInteriorPower(_power.Value);
                if (_power.Value) tw?.Flicker(1.2f);
            }

            // countdown klaxon + car LCDs
            Countdown(6, _release6At.Value, now, ref _lastCountdown6);
            Countdown(5, _release5At.Value, now, ref _lastCountdown5);

            // spark FX + warning for whoever holds the breaker
            if (!_power.Value && (ph == P.Wake || ph == P.Power))
            {
                // TrainWorld plays the audible/visible 0.5 s build-up itself, so the event goes out sparkWarn before the burst.
                float sIn = SparkIn(now);
                bool warn = sIn > 0f && sIn <= C.sparkWarn;
                if (warn && !_sparkFxActive) tw?.PlayEvent("sparks", 2);
                if (sIn <= 0f && _sparkWasBurst == false) tw?.Flicker(0.6f);
                _sparkWasBurst = sIn <= 0f;
                _sparkFxActive = warn;
            }

            _lcdTimer -= Time.deltaTime;
            if (_lcdTimer <= 0f) { _lcdTimer = 0.5f; RefreshLcd(now); }

        }

        void Countdown(int car, double releaseAt, double now, ref int last)
        {
            if (releaseAt <= 0) return;
            int left = Mathf.CeilToInt((float)(releaseAt - now));
            if (left == last) return;
            last = left;
            var tw = TW;
            if (left > 0)
            {
                if (left == Mathf.CeilToInt(C.releaseCountdown)) tw?.LockGangway(car, true);
                tw?.PlayEvent("klaxon", car);
                tw?.SetCarLCD(car, $"切り離しまで {left}", $"Uncoupling in {left}");
                if (left == Mathf.CeilToInt(C.releaseCountdown)) Subtitles.Say("警報  ALARM", $"{car}号車、切り離します。", $"Car {car} is uncoupling.", C.releaseCountdown);
            }
            else if (left == 0)
            {
                tw?.PlayEvent("release", car);
                tw?.SetCarLCD(car, "切り離し完了", "Uncoupled");
                NetLog.Event("detach", $"car {car} separating (client view)");
            }
        }

        void OnPhaseShown(P prev, P now)
        {
            var hud = GameHUD.Instance;
            var tw = TW;
            switch (now)
            {
                case P.Braking: tw?.PlayEvent("brake"); RigLink.Shake(0.6f, 2.5f); break;
                case P.Stopped: tw?.PlayEvent("stop"); break;
                case P.Crashed:
                    if (_distance.Value <= 0.5f)
                    {
                        tw?.Crash();
                        hud?.Flash(Color.white, 2.5f);
                        RigLink.Shake(2f, 1.2f);
                        AudioListener.volume = 0f;
                        StartCoroutine(RestoreVolume(4f));
                    }
                    break;
            }
        }

        System.Collections.IEnumerator RestoreVolume(float s)
        {
            yield return new WaitForSecondsRealtime(s);
            AudioListener.volume = GameSettings.MasterVolume;
        }

        void RefreshLcd(double now)
        {
            var tw = TW;
            if (tw == null) return;
            var ph = PhaseP;
            string dist = $"{_distance.Value / 1000f:0.0} km", spd = $"{_speed.Value:0} km/h";
            bool alt = Mathf.Repeat((float)now, 6f) < 3f;
            if (ph == P.Stopped) tw.SetLCD("停車", "Stopped");
            else if (ph == P.Crashed) tw.SetLCD("", "");
            else if (ph == P.Braking || (!_power.Value) || alt)
                tw.SetLCD($"終点まで {dist}　{spd}", $"To terminus {dist}  {spd}");
            else if (ph == P.Brake) tw.SetLCD("ブレーキ可能", "Brake available");
            else tw.SetLCD("重量超過 — ブレーキ不可", "OVERWEIGHT — brake disabled");
        }

        /// <summary>No TrainWorld (greybox): slide a released car back along the train axis by its separation.</summary>
        void PlaceDetached(int n, float s)
        {
            var c = _cars[n];
            if (c == null) return;
            var back = c.parent != null ? c.parent.InverseTransformDirection(-_fwd) : -_fwd;
            c.localPosition = _carBaseLocal[n] + back * s;
        }

        /// <summary>Owner side: a player standing in a detaching car rides back with it.</summary>
        void CarryLocal(float d6, float d5)
        {
            var me = PlayerNetSync.Local;
            if (me == null || (d6 <= 0f && d5 <= 0f)) return;
            if (me.Link.UsesPlayerApi && me.Link.Controller != null && me.Link.Controller.enabled) return; // PlayerMotor rides moving floors itself
            var pos = me.transform.position;
            if (pos.y < -0.5f) return;
            float d = 0f;
            float car5Rear = CarRear(5), car4Rear = CarRear(4), z = TrainZ(pos);
            // positions are compared against where the car was last frame (before this frame's delta)
            if (d6 > 0f && z < car5Rear - _prevS6 + 0.02f) d = d6;
            else if (d5 > 0f && z < car4Rear - _prevS5 + 0.02f) d = d5;
            if (d <= 0f) return;
            var cc = me.Link.Controller;
            if (cc != null && cc.enabled) cc.Move(-_fwd * d);
            else me.transform.position += -_fwd * d;
        }

        // ================================================================== HUD
        public override void GetReadouts(List<Readout> list)
        {
            list.Add(new Readout("終点まで", "To terminus", $"{_distance.Value / 1000f:0.00} km", _distance.Value < 1500f && PhaseP < P.Braking));
            list.Add(new Readout("速度", "Speed", $"{_speed.Value:0} km/h", _speed.Value >= 110f && PhaseP < P.Braking));
            list.Add(new Readout("経過", "Time", Clock(Elapsed)));
        }

        public override bool GetProgress(out string jp, out string en, out float value)
        {
            jp = en = null; value = 0f;
            double now = ServerNow;
            var ph = PhaseP;
            double rel = ph == P.Uncouple6 ? _release6At.Value : ph == P.Uncouple5 ? _release5At.Value : 0;
            if (rel > 0 && now < rel)
            {
                int car = ph == P.Uncouple6 ? 6 : 5;
                float left = (float)(rel - now);
                jp = $"{car}号車 切り離しまで {Mathf.CeilToInt(left)}"; en = $"Car {car} uncoupling in {Mathf.CeilToInt(left)}";
                value = 1f - left / C.releaseCountdown;
                return true;
            }
            if (ph == P.Brake && !_soloBrake.Value)
            {
                int n = ((_brakeHeld.Value & 1) != 0 ? 1 : 0) + ((_brakeHeld.Value & 2) != 0 ? 1 : 0);
                jp = $"両端のブレーキ {n}/2"; en = $"Both brakes {n}/2 held";
                value = _brakeProgress.Value;
                return true;
            }
            return false;
        }

        // ================================================================== spawns
        public bool TryGetSpawn(int slot, out Vector3 pos, out Quaternion rot)
        {
            pos = default; rot = Quaternion.identity;
            if (PhaseP < P.Uncouple6) return false;
            // Late joiner after the uncoupling began: put them in cars 1-3.
            int car = 1 + (slot % 3);
            var c = _cars[car];
            if (c == null) return false;
            pos = c.position + Vector3.up * 0.05f + _fwd * (-C.carLength * 0.5f + (slot / 3) * 1.2f);
            rot = Quaternion.LookRotation(_fwd, Vector3.up);
            return true;
        }

        /// <summary>Used by NetBot / tests: marker transforms.</summary>
        public Transform Marker(TrainControlKind k) => k switch
        {
            TrainControlKind.Breaker => _breaker, TrainControlKind.Release6 => _rel6, TrainControlKind.Release5 => _rel5,
            TrainControlKind.Brake => _brake1, _ => _brake2,
        };

        public bool BrakeSolo => _soloBrake.Value;
        public double Release6At => _release6At.Value;
        public double Release5At => _release5At.Value;
        public byte BrakeHeldMask => _brakeHeld.Value;
        public LastTrainConfig Config => C;
    }
}
