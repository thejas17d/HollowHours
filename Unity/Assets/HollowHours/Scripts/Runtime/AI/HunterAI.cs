using System;
using System.Collections.Generic;
using HollowHours.Game;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace HollowHours.AI
{
    public enum HunterState : byte { Dormant = 0, Patrol = 1, React = 2, Investigate = 3, Search = 4, Suspicious = 5, LockOn = 6, Chase = 7, Strike = 8, Disengage = 9 }

    /// <summary>
    /// The car-park hunter. Server-authoritative NavMeshAgent; clients get the transform through a server-authority
    /// NetworkTransform (interpolated) and the state through NetworkVariables, from which they drive the Animator
    /// (HH_Hunter.controller: Speed, Alert, Search, Strike), the helmet torch and the audio tells.
    ///
    /// Behaviour: Patrol → (noise) React [stops, turns toward the sound] → Investigate (loudest recent noise, decays) →
    /// Search (hiding spots near it) → Patrol. Sight builds an awareness meter per player (cone, range, line of sight,
    /// torch/ambient light, crouch, movement); past the suspicion threshold it stops and stares (torch focuses), at 1 it
    /// locks on (scrape + torch strobe) and only then Chases. Strike has a visible wind-up; a hit Downs the player
    /// (PlayerVitals), then it Disengages after 6 s and ignores that spot for a while. Stuck detection re-paths / warps;
    /// off-mesh links are traversed manually.
    /// </summary>
    [RequireComponent(typeof(NavMeshAgent))]
    public class HunterAI : NetworkBehaviour
    {
        public static readonly List<HunterAI> All = new List<HunterAI>();
        /// <summary>All peers: presentation cues — alert, lockon, chase, swing, hit, lost, step, search.</summary>
        public static event Action<HunterAI, string> Cue;
        /// <summary>Server: (hunter, from, to, why).</summary>
        public static event Action<HunterAI, HunterState, HunterState, string> StateChanged;

        public bool placeholderAudio = true;

        readonly NetworkVariable<byte> _state = new NetworkVariable<byte>(0);
        readonly NetworkVariable<bool> _active = new NetworkVariable<bool>(false);
        readonly NetworkVariable<int> _strikeSeq = new NetworkVariable<int>(0);
        readonly NetworkVariable<int> _index = new NetworkVariable<int>(0);

        public HunterState State => (HunterState)_state.Value;
        public bool Active => _active.Value;
        public int Index => _index.Value;
        public bool IsAlert => State == HunterState.Suspicious || State == HunterState.LockOn || State == HunterState.Chase || State == HunterState.Strike || State == HunterState.React;
        public bool IsSearching => State == HunterState.Search || State == HunterState.Disengage || (State == HunterState.Investigate && _lookUntil > 0);

        // ------------------------------------------------------------------ server state
        NavMeshAgent _agent;
        IHunterWorld _world;
        HunterTuning T => _world != null ? _world.Tuning : _fallbackTuning;
        static readonly HunterTuning _fallbackTuning = new HunterTuning();
        double Now => _world != null ? _world.Now : Time.timeAsDouble;

        struct Lead { public bool Valid; public NoiseEvent E; public float Prio; public Vector3 Dest; }
        Lead _lead, _pending;

        readonly Dictionary<ulong, float> _aware = new Dictionary<ulong, float>();
        readonly HashSet<ulong> _visibleNow = new HashSet<ulong>();
        PlayerVitals _best; float _bestAw;
        PlayerVitals _target; Vector3 _lastKnown, _targetVel, _glimpse; double _lastSeen, _lastHeard;
        PlayerVitals _suspect;

        double _stateSince, _nextStrike, _strikeHitAt, _disengageEnd, _searchEnd, _nextRepath, _levelSince, _lastUnstick;
        float _lookUntil, _percAcc, _waitT, _stuckT, _lookBaseYaw;
        bool _strikeResolved, _strikeHit, _hold, _onLink;
        Vector3 _holdPos, _dest, _downedPos, _searchCenter, _progressPos, _linkStart, _linkEnd;
        float _holdYaw, _linkT, _linkDur;
        double _progressAt;
        int _wp = -1, _patrolLevel, _searchIdx, _recentUnsticks;
        readonly List<Vector3> _searchPts = new List<Vector3>();
        readonly List<(Vector3 pos, double until)> _ignore = new List<(Vector3, double)>();
        readonly float[] _levelHeat = new float[8];
        System.Random _rng = new System.Random(1);

        // stats for tests/logs
        public int Downs { get; private set; }
        public int Strikes { get; private set; }
        public int Misses { get; private set; }
        public int Unsticks { get; private set; }
        public int NoisesHeard { get; private set; }
        public PlayerVitals Target => _target;
        public Vector3 LeadPosition => _lead.Valid ? _lead.E.Position : Vector3.zero;
        public NoiseKind LeadKind => _lead.E.Kind;
        public float AwarenessOf(ulong client) => _aware.TryGetValue(client, out var a) ? a : 0f;

        // ------------------------------------------------------------------ presentation (all peers)
        Animator _anim; HashSet<string> _params; Light _torch; float _torchBaseAngle, _torchBaseIntensity;
        Renderer[] _renderers; Collider[] _colliders; Transform _visual; Vector3 _visualBase;
        Vector3 _lastPos; Vector3 _smoothVel; bool _shown = true; int _seenStrike; HunterState _seenState;
        float _stepAcc, _strobeT; AudioSource _audio; bool _boundVisual;

        void Awake()
        {
            _agent = GetComponent<NavMeshAgent>();
            _agent.enabled = false; // server enables it on activation; clients never use it
        }

        public override void OnNetworkSpawn()
        {
            All.Add(this);
            _lastPos = transform.position;
            _seenStrike = _strikeSeq.Value;
            _seenState = State;
            BindVisual();
            ApplyShown(Active);
            if (!IsServer) _agent.enabled = false;
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            NoiseBus.Emitted -= OnNoise;
        }

        public override void OnDestroy()
        {
            All.Remove(this);
            NoiseBus.Emitted -= OnNoise;
            base.OnDestroy();
        }

        string Tag => $"hunter{Index}";
        void Log(string m) => Debug.Log($"[HH][hunter] t={Time.realtimeSinceStartup:F1} {Tag} {m}");

        // ================================================================== server API
        public void ServerActivate(IHunterWorld world, Vector3 pos, float yaw, int index, int seed)
        {
            if (!IsServer) return;
            _world = world;
            _rng = new System.Random(seed);
            _index.Value = index;
            name = "Hunter_" + index;
            if (NavSnap.Sample(pos, out var hit, 4f)) pos = hit.position;
            else Log($"WARNING start {pos} is not near the NavMesh");
            transform.SetPositionAndRotation(pos, Quaternion.Euler(0, yaw, 0));
            var t = T;
            _agent.enabled = true;
            _agent.radius = 0.35f; _agent.height = 1.85f;
            _agent.stoppingDistance = 0.35f;
            _agent.autoBraking = true;
            _agent.autoTraverseOffMeshLink = false;
            _agent.obstacleAvoidanceType = ObstacleAvoidanceType.MedQualityObstacleAvoidance;
            _agent.avoidancePriority = 40 + index;
            _agent.angularSpeed = t.angularSpeed;
            _agent.acceleration = t.acceleration;
            _agent.Warp(pos);
            _active.Value = true;
            _patrolLevel = _world.LevelOf(pos);
            _levelSince = Now;
            _progressPos = pos; _progressAt = Now;
            NoiseBus.Emitted -= OnNoise;
            NoiseBus.Emitted += OnNoise;
            Log($"ACTIVE at {pos} level {_patrolLevel} onNavMesh={_agent.isOnNavMesh}");
            EnterPatrol("activated", false, Vector3.zero);
        }

        public void ServerDeactivate()
        {
            if (!IsServer) return;
            NoiseBus.Emitted -= OnNoise;
            if (_agent.enabled) { if (_agent.isOnNavMesh) _agent.ResetPath(); _agent.enabled = false; }
            _active.Value = false;
            SetState(HunterState.Dormant, "deactivated");
        }

        /// <summary>Test hook: stand at a point facing a yaw instead of patrolling (still hears, sees, chases, returns here).</summary>
        public void ServerSetHold(Vector3 pos, float yaw)
        {
            _hold = true; _holdPos = pos; _holdYaw = yaw;
            if (Active && State == HunterState.Patrol) EnterPatrol("hold", false, Vector3.zero);
        }

        // ================================================================== state machine
        void SetState(HunterState s, string why)
        {
            var prev = State;
            _state.Value = (byte)s;
            _stateSince = Now;
            _lookUntil = 0f; _waitT = 0f; _stuckT = 0f;
            if (prev != s)
            {
                Log($"{prev} -> {s} ({why}) pos=({transform.position.x:0.0},{transform.position.y:0.0},{transform.position.z:0.0})");
                StateChanged?.Invoke(this, prev, s, why);
            }
        }

        void EnterPatrol(string why, bool far, Vector3 awayFrom)
        {
            SetState(HunterState.Patrol, why);
            _target = null; _suspect = null; _lead.Valid = false;
            _patrolLevel = _world.LevelOf(transform.position);
            _levelSince = Now;
            if (_hold) { MoveTo(_holdPos, T.investigateSpeed, false); return; }
            var route = Route();
            if (route == null || route.Count == 0) { Wander(); return; }
            int best = 0; float bestD = far ? -1f : float.MaxValue;
            for (int i = 0; i < route.Count; i++)
            {
                float d = far ? NoiseBus.EffectiveDistance(route[i], awayFrom) : NoiseBus.EffectiveDistance(route[i], transform.position);
                if (far ? d > bestD : d < bestD) { bestD = d; best = i; }
            }
            _wp = best;
            MoveTo(route[_wp], T.walkSpeed, false);
        }

        void EnterReact(Lead l)
        {
            _lead = l;
            _pending.Valid = false;
            SetState(HunterState.React, $"heard {l.E} prio={l.Prio:0.00}");
            Stop();
            CueRpc((byte)CueId.Alert);
        }

        void EnterInvestigate(string why)
        {
            SetState(HunterState.Investigate, why);
            var k = _lead.E.Kind;
            bool big = k == NoiseKind.CarAlarm || k == NoiseKind.Shutter || k == NoiseKind.ThrowImpact || k == NoiseKind.Glass;
            MoveTo(_lead.Dest, big ? T.hurrySpeed : T.investigateSpeed, false);
        }

        void EnterSearch(Vector3 center, string why)
        {
            SetState(HunterState.Search, why);
            _searchCenter = center;
            _searchEnd = Now + T.searchSeconds;
            _searchPts.Clear();
            var spots = _world.HideSpots;
            if (spots != null)
            {
                var cand = new List<(float d, Vector3 p)>();
                foreach (var s in spots)
                {
                    float d = NoiseBus.EffectiveDistance(center, s);
                    if (d <= T.searchRadius) cand.Add((d, s));
                }
                cand.Sort((a, b) => a.d.CompareTo(b.d));
                for (int i = 0; i < cand.Count && _searchPts.Count < T.searchSpots; i++) _searchPts.Add(cand[i].p);
            }
            if (_searchPts.Count == 0)
            {
                // no hiding spots near: two random points around the centre
                for (int i = 0; i < 2; i++)
                {
                    var r = new Vector3((float)_rng.NextDouble() * 2 - 1, 0, (float)_rng.NextDouble() * 2 - 1) * 5f;
                    if (NavSnap.Sample(center + r, out var h, 2.5f)) _searchPts.Add(h.position);
                }
            }
            _searchIdx = 0;
            CueRpc((byte)CueId.Search);
            if (_searchPts.Count > 0) MoveTo(_searchPts[0], T.searchSpeed, false);
        }

        void EnterSuspicious(PlayerVitals who)
        {
            _suspect = who;
            _glimpse = who.transform.position;
            SetState(HunterState.Suspicious, $"glimpsed client{who.OwnerClientId} aw={AwarenessOf(who.OwnerClientId):0.00}");
            Stop();
            CueRpc((byte)CueId.Alert);
        }

        void EnterLockOn(PlayerVitals who)
        {
            _target = who;
            _lastKnown = who.transform.position; _lastSeen = Now;
            SetState(HunterState.LockOn, $"spotted client{who.OwnerClientId} dist={Vector3.Distance(transform.position, who.transform.position):0.0}");
            Stop();
            CueRpc((byte)CueId.LockOn);
        }

        void EnterChase(string why)
        {
            SetState(HunterState.Chase, why);
            _nextRepath = 0;
            CueRpc((byte)CueId.Chase);
            MoveTo(_lastKnown, T.chaseSpeed, true);
        }

        void EnterStrike()
        {
            SetState(HunterState.Strike, $"striking client{_target.OwnerClientId}");
            Stop();
            Strikes++;
            _strikeSeq.Value++;
            _strikeHitAt = Now + T.strikeWindup;
            _strikeResolved = false; _strikeHit = false;
        }

        void EnterDisengage()
        {
            SetState(HunterState.Disengage, $"target down at {_downedPos}");
            Stop();
            _disengageEnd = Now + T.disengageSeconds;
            _lookBaseYaw = transform.eulerAngles.y;
        }

        // ================================================================== noise
        enum CueId : byte { Alert = 0, LockOn = 1, Chase = 2, Swing = 3, Hit = 4, Lost = 5, Search = 6 }
        static readonly string[] CueNames = { "alert", "lockon", "chase", "swing", "hit", "lost", "search" };

        Vector3 Ear => transform.position + Vector3.up * 1.6f;

        static float KindWeight(NoiseKind k)
        {
            switch (k)
            {
                case NoiseKind.Shutter: return 2.2f;
                case NoiseKind.CarAlarm: return 1.6f;
                case NoiseKind.ThrowImpact: case NoiseKind.Glass: return 1.3f;
                case NoiseKind.Landing: return 1.1f;
                default: return 1f;
            }
        }

        void OnNoise(NoiseEvent e)
        {
            if (!IsServer || !Active || _world == null) return;
            double now = Now;
            float loud = NoiseBus.Loudness(e, Ear, now);
            if (loud < T.minLoudness) return;
            NoisesHeard++;
            int lv = Mathf.Clamp(_world.LevelOf(e.Position), 0, _levelHeat.Length - 1);
            _levelHeat[lv] += loud;
            bool big = e.Kind == NoiseKind.CarAlarm || e.Kind == NoiseKind.Shutter;
            if (!big)
                foreach (var z in _ignore)
                    if (now < z.until && (z.pos - e.Position).sqrMagnitude < T.ignoreDownedRadius * T.ignoreDownedRadius) return;
            float prio = loud * KindWeight(e.Kind);
            var st = State;
            switch (st)
            {
                case HunterState.Chase:
                case HunterState.LockOn:
                case HunterState.Strike:
                    if (_target != null && e.Source == _target.OwnerClientId) { _lastKnown = e.Position; _lastHeard = now; }
                    return;
                case HunterState.Suspicious:
                    if (_suspect != null && e.Source == _suspect.OwnerClientId)
                    {
                        _aware[e.Source] = Mathf.Min(1f, AwarenessOf(e.Source) + 0.15f + loud * 0.35f);
                        _glimpse = e.Position;
                        return;
                    }
                    if (prio < 0.5f) return;
                    break;
                case HunterState.Disengage:
                    if (!(big || e.Kind == NoiseKind.ThrowImpact)) return;
                    break;
                case HunterState.Dormant:
                    return;
            }
            // the same source again (a looping alarm, the shutter) while already heading there: refresh, don't re-react
            var cs = State;
            if (_lead.Valid && (cs == HunterState.Investigate || cs == HunterState.React) && e.Kind == _lead.E.Kind
                && (e.Position - _lead.E.Position).sqrMagnitude < 9f)
            {
                _lead.E = e; _lead.Prio = Mathf.Max(_lead.Prio, prio);
                return;
            }
            if (!big && HandledByOther(e.Position)) return;
            if (!NavSnap.Sample(e.Position, out var hit, 3f)) return;
            float cur = Mathf.Max(LeadPriority(now), _pending.Valid ? _pending.Prio : 0f);
            if (prio <= cur * T.switchFactor) return;
            _pending = new Lead { Valid = true, E = e, Prio = prio, Dest = hit.position };
        }

        float LeadPriority(double now)
        {
            var st = State;
            if (!_lead.Valid || !(st == HunterState.React || st == HunterState.Investigate || st == HunterState.Search)) return 0f;
            float age = (float)(now - _lead.E.Time);
            return _lead.Prio * Mathf.Pow(0.5f, age / Mathf.Max(0.5f, NoiseBus.Tuning.memoryHalfLife));
        }

        /// <summary>Two hunters: the one already going to (or closer to) a noise takes it.</summary>
        bool HandledByOther(Vector3 p)
        {
            float mine = NoiseBus.EffectiveDistance(transform.position, p);
            foreach (var h in All)
            {
                if (h == this || h == null || !h.Active || !h._lead.Valid) continue;
                var s = h.State;
                if (!(s == HunterState.React || s == HunterState.Investigate || s == HunterState.Search)) continue;
                if ((h._lead.E.Position - p).sqrMagnitude > 64f) continue;
                if (NoiseBus.EffectiveDistance(h.transform.position, p) <= mine) return true;
            }
            return false;
        }

        // ================================================================== perception
        static readonly RaycastHit[] _hits = new RaycastHit[24];

        bool LineClear(Vector3 from, Vector3 to, Transform target)
        {
            var d = to - from; float len = d.magnitude;
            if (len < 0.01f) return true;
            int n = Physics.RaycastNonAlloc(from, d / len, _hits, len, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = _hits[i].collider;
                if (c == null) continue;
                var t = c.transform;
                if (t.IsChildOf(transform)) continue;
                if (target != null && t.IsChildOf(target)) continue;
                if (c.GetComponentInParent<PlayerVitals>() != null) continue; // other survivors don't hide you
                if (c.GetComponentInParent<HunterAI>() != null) continue;
                return false;
            }
            return true;
        }

        /// <summary>Awareness gain per second for this player right now (0 = can't see them). Also reports visibility.</summary>
        float SightRate(PlayerVitals v, out bool visible)
        {
            visible = false;
            var t = T;
            bool crouch = PlayerNoiseTracker.IsCrouching(v.OwnerClientId);
            var p = v.transform.position;
            var eye = transform.position + Vector3.up * t.eyeHeight;
            var chest = p + Vector3.up * (crouch ? 0.7f : 1.15f);
            var head = p + Vector3.up * (crouch ? 1.0f : 1.6f);
            var to = chest - eye;
            float dist = to.magnitude;
            if (dist > t.sightRange) return 0f;
            var flatTo = new Vector3(to.x, 0, to.z);
            var fwd = transform.forward; fwd.y = 0;
            float angle = flatTo.sqrMagnitude < 0.01f ? 0f : Vector3.Angle(fwd, flatTo);
            bool cone = angle <= t.sightAngle * 0.5f;
            bool periph = angle <= t.peripheralAngle * 0.5f && dist <= t.peripheralRange;
            if (!cone && !periph) return 0f;
            if (!LineClear(eye, chest, v.transform) && !LineClear(eye, head, v.transform)) return 0f;
            visible = true;
            bool torch = angle <= t.torchAngle * 0.5f && dist <= t.torchRange;
            float vis;
            if (torch) vis = 1f;
            else
            {
                vis = _world.IsLit(p) ? t.litVisibility : t.darkVisibility;
                if (_world.LightsOut) vis *= t.lightsOutFactor;
            }
            float speed = PlayerNoiseTracker.Speed(v.OwnerClientId);
            float motion = speed < 0.3f ? t.stillFactor : speed > PlayerNoiseTracker.SprintFloor ? t.sprintFactor : 1f;
            float stance = crouch ? t.crouchFactor : 1f;
            float seconds = (t.detectBase + t.detectPerMetre * dist) / Mathf.Max(0.02f, vis * stance * motion);
            float rate = 1f / seconds;
            if (!cone) rate *= t.peripheralFactor;
            return rate;
        }

        void Perceive(float dt)
        {
            _best = null; _bestAw = 0f;
            _visibleNow.Clear();
            foreach (var v in PlayerVitals.All)
            {
                if (v == null) continue;
                ulong id = v.OwnerClientId;
                float aw = AwarenessOf(id);
                if (!v.IsAlive || !_world.IsTargetable(v)) { _aware[id] = 0f; continue; }
                float rate = SightRate(v, out bool visible);
                if (visible) { _visibleNow.Add(id); aw += rate * dt; }
                else aw -= T.awarenessDecay * dt;
                if ((v.transform.position - transform.position).sqrMagnitude < T.touchDistance * T.touchDistance) aw = 1f;
                aw = Mathf.Clamp01(aw);
                _aware[id] = aw;
                if (aw > _bestAw) { _bestAw = aw; _best = v; }
            }
        }

        // ================================================================== server tick
        void Update()
        {
            if (!IsSpawned) return;
            float dt = Time.deltaTime;
            if (IsServer && Active && _world != null && _agent.enabled) ServerTick(dt);
            Present(dt);
        }

        void ServerTick(float dt)
        {
            double now = Now;
            if (!_agent.isOnNavMesh)
            {
                if (NavSnap.Sample(transform.position, out var h, 4f)) { _agent.Warp(h.position); Log("re-placed on the NavMesh"); }
                return;
            }
            if (_agent.isOnOffMeshLink) { TraverseLink(dt); return; }
            for (int i = 0; i < _levelHeat.Length; i++) _levelHeat[i] *= Mathf.Exp(-dt / 40f);
            _ignore.RemoveAll(z => now > z.until);

            _percAcc += dt;
            if (_percAcc >= 0.1f) { Perceive(_percAcc); _percAcc = 0f; }

            var st = State;
            bool engaged = st == HunterState.LockOn || st == HunterState.Chase || st == HunterState.Strike;
            if (!engaged && _best != null)
            {
                if (_bestAw >= 1f) { EnterLockOn(_best); st = State; engaged = true; }
                else if (_bestAw >= T.suspicionThreshold && (st == HunterState.Patrol || st == HunterState.Investigate || st == HunterState.Search || st == HunterState.React))
                { EnterSuspicious(_best); st = State; }
            }
            if (!engaged && _pending.Valid)
            {
                bool canTake = st == HunterState.Patrol || st == HunterState.Investigate || st == HunterState.Search || st == HunterState.React
                               || st == HunterState.Disengage || (st == HunterState.Suspicious && _pending.Prio >= 0.5f);
                if (canTake) { EnterReact(_pending); st = State; }
                _pending.Valid = false;
            }

            switch (st)
            {
                case HunterState.Patrol: TickPatrol(dt, now); break;
                case HunterState.React:
                    Face(_lead.E.Position, dt);
                    if (now - _stateSince >= T.reactSeconds) EnterInvestigate($"going to {_lead.E.Kind}");
                    break;
                case HunterState.Investigate: TickInvestigate(dt, now); break;
                case HunterState.Search: TickSearch(dt, now); break;
                case HunterState.Suspicious: TickSuspicious(dt, now); break;
                case HunterState.LockOn:
                    if (!ValidTarget()) { EnterSearch(_lastKnown, "lost the target during lock-on"); break; }
                    _lastKnown = _target.transform.position; _lastSeen = now;
                    Face(_lastKnown, dt * 2f);
                    if (now - _stateSince >= T.lockOnSeconds) EnterChase($"chasing client{_target.OwnerClientId}");
                    break;
                case HunterState.Chase: TickChase(dt, now); break;
                case HunterState.Strike: TickStrike(dt, now); break;
                case HunterState.Disengage:
                    LookAround(dt);
                    if (now >= _disengageEnd)
                    {
                        _ignore.Add((_downedPos, now + T.ignoreDownedSeconds));
                        EnterPatrol("moving on (disengage)", true, _downedPos);
                    }
                    break;
            }
            StuckCheck(dt, now);
        }

        bool ValidTarget() => _target != null && _target.IsAlive && _world.IsTargetable(_target);

        void TickPatrol(float dt, double now)
        {
            if (_hold)
            {
                if (Arrived()) { Stop(); FaceYaw(_holdYaw, dt); }
                return;
            }
            if (_waitT > 0f) { _waitT -= dt; LookAround(dt); if (_waitT <= 0f) NextWaypoint(now); return; }
            if (!Arrived()) return;
            if (_rng.NextDouble() < T.waypointPauseChance) { _waitT = 1.6f; _lookBaseYaw = transform.eulerAngles.y; Stop(); return; }
            NextWaypoint(now);
        }

        void NextWaypoint(double now)
        {
            if (now - _levelSince > T.levelSwitchSeconds && _world.LevelCount > 1) SwitchLevel(now);
            var route = Route();
            if (route == null || route.Count == 0) { Wander(); return; }
            _wp = (_wp + 1) % route.Count;
            MoveTo(route[_wp], T.walkSpeed, false);
        }

        void SwitchLevel(double now)
        {
            int n = _world.LevelCount;
            float total = 0f;
            var w = new float[n];
            for (int l = 0; l < n; l++)
            {
                if (l == _patrolLevel) continue;
                var r = _world.PatrolRoute(l);
                if (r == null || r.Count == 0) continue;
                bool taken = false;
                foreach (var h in All) if (h != this && h != null && h.Active && h._patrolLevel == l) taken = true;
                w[l] = (taken ? 0.25f : 1f) * (1f + _levelHeat[Mathf.Min(l, _levelHeat.Length - 1)] * 2f);
                total += w[l];
            }
            if (total <= 0f) { _levelSince = now; return; }
            double pick = _rng.NextDouble() * total;
            int chosen = _patrolLevel;
            for (int l = 0; l < n; l++) { pick -= w[l]; if (w[l] > 0 && pick <= 0) { chosen = l; break; } }
            Log($"patrol level {_patrolLevel} -> {chosen}");
            _patrolLevel = chosen; _levelSince = now;
            var route = _world.PatrolRoute(chosen);
            int best = 0; float bd = float.MaxValue;
            for (int i = 0; i < route.Count; i++) { float d = (route[i] - transform.position).sqrMagnitude; if (d < bd) { bd = d; best = i; } }
            _wp = best - 1;
        }

        IReadOnlyList<Vector3> Route()
        {
            var r = _world.PatrolRoute(_patrolLevel);
            if (r != null && r.Count > 0) return r;
            for (int l = 0; l < _world.LevelCount; l++) { r = _world.PatrolRoute(l); if (r != null && r.Count > 0) { _patrolLevel = l; return r; } }
            return null;
        }

        void Wander()
        {
            var r = new Vector3((float)_rng.NextDouble() * 2 - 1, 0, (float)_rng.NextDouble() * 2 - 1) * 12f;
            if (NavSnap.Sample(transform.position + r, out var h, 4f)) MoveTo(h.position, T.walkSpeed, false);
        }

        void TickInvestigate(float dt, double now)
        {
            if (_lookUntil <= 0f)
            {
                if (!Arrived() && !PathFailed()) return;
                Stop();
                _lookUntil = (float)(now - _stateSince) + T.lookAroundSeconds;
                _lookBaseYaw = transform.eulerAngles.y;
                return;
            }
            LookAround(dt);
            if (now - _stateSince >= _lookUntil) EnterSearch(_lead.E.Position, $"nothing at the {_lead.E.Kind}");
        }

        void TickSearch(float dt, double now)
        {
            if (now >= _searchEnd || _searchIdx >= _searchPts.Count) { EnterPatrol("search over", false, Vector3.zero); return; }
            if (_lookUntil > 0f)
            {
                LookAround(dt);
                if (now - _stateSince >= _lookUntil)
                {
                    _lookUntil = 0f;
                    _searchIdx++;
                    if (_searchIdx < _searchPts.Count) MoveTo(_searchPts[_searchIdx], T.searchSpeed, false);
                }
                return;
            }
            if (Arrived() || PathFailed())
            {
                Stop();
                _lookUntil = (float)(now - _stateSince) + T.spotLookSeconds;
                _lookBaseYaw = transform.eulerAngles.y;
            }
        }

        void TickSuspicious(float dt, double now)
        {
            if (_suspect != null && _visibleNow.Contains(_suspect.OwnerClientId)) _glimpse = _suspect.transform.position;
            Face(_glimpse, dt);
            float aw = _suspect != null ? AwarenessOf(_suspect.OwnerClientId) : 0f;
            double t = now - _stateSince;
            if ((aw < 0.05f && t > 1.0) || t > T.maxSuspiciousSeconds || _suspect == null || !_suspect.IsAlive)
            {
                NavSnap.Sample(_glimpse, out var h, 3f);
                _lead = new Lead
                {
                    Valid = true, Prio = 0.5f, Dest = h.hit ? h.position : _glimpse,
                    E = new NoiseEvent { Kind = NoiseKind.Other, Position = _glimpse, Radius = 1, Time = now, Source = _suspect != null ? _suspect.OwnerClientId : NoiseBus.World },
                };
                EnterInvestigate("checking what it glimpsed");
            }
        }

        void TickChase(float dt, double now)
        {
            if (_target == null || !_target.IsAlive) { EnterSearch(_lastKnown, "target gone"); return; }
            if (!_world.IsTargetable(_target)) { EnterPatrol($"client{_target.OwnerClientId} escaped", false, Vector3.zero); return; }
            var tp = _target.transform.position;
            bool vis = _visibleNow.Contains(_target.OwnerClientId);
            if (vis)
            {
                var v = (tp - _lastKnown) / Mathf.Max(0.05f, (float)(now - _lastSeen));
                _targetVel = Vector3.Lerp(_targetVel, new Vector3(v.x, 0, v.z), 0.3f);
                _lastKnown = tp; _lastSeen = now;
            }
            if (now >= _nextRepath)
            {
                _nextRepath = now + 0.2;
                var dest = vis ? tp + _targetVel * 0.25f : _lastKnown;
                if (NavSnap.Sample(dest, out var h, 2.5f)) dest = h.position;
                MoveTo(dest, T.chaseSpeed, true);
            }
            var d = tp - transform.position;
            float flat = new Vector2(d.x, d.z).magnitude;
            if (vis && flat <= T.strikeRange && Mathf.Abs(d.y) < 1.6f && now >= _nextStrike) { EnterStrike(); return; }
            double lastContact = Math.Max(_lastSeen, _lastHeard);
            if (!vis && now - lastContact > T.lostSightSeconds)
            {
                var flatToLast = _lastKnown - transform.position; flatToLast.y = 0;
                if (Arrived() || flatToLast.magnitude < 1.5f || PathFailed())
                {
                    CueRpc((byte)CueId.Lost);
                    EnterSearch(_lastKnown + _targetVel * 1.5f, $"lost sight of client{_target.OwnerClientId}");
                }
            }
        }

        void TickStrike(float dt, double now)
        {
            if (_target != null) Face(_target.transform.position, dt * 1.5f);
            if (!_strikeResolved && now >= _strikeHitAt)
            {
                _strikeResolved = true;
                _nextStrike = now + T.strikeCooldown;
                CueRpc((byte)CueId.Swing);
                bool hit = false;
                if (_target != null && _target.IsAlive && _world.IsTargetable(_target))
                {
                    var d = _target.transform.position - transform.position;
                    float flat = new Vector2(d.x, d.z).magnitude;
                    var fwd = transform.forward; fwd.y = 0;
                    float ang = Vector3.Angle(fwd, new Vector3(d.x, 0, d.z));
                    hit = flat <= T.strikeReach && Mathf.Abs(d.y) < 1.8f && ang <= T.strikeHitAngle * 0.5f
                          && LineClear(transform.position + Vector3.up * 1.2f, _target.transform.position + Vector3.up * 1.0f, _target.transform);
                    Log($"strike at client{_target.OwnerClientId}: {(hit ? "HIT" : "miss")} dist={flat:0.00} angle={ang:0}");
                }
                if (hit)
                {
                    _strikeHit = true; Downs++;
                    _downedPos = _target.transform.position;
                    CueRpc((byte)CueId.Hit);
                    _target.ServerDown("the hunter");
                }
                else Misses++;
            }
            if (_strikeResolved && now >= _strikeHitAt + T.strikeRecover)
            {
                if (_strikeHit && (_target == null || !_target.IsAlive)) EnterDisengage();
                else if (ValidTarget()) EnterChase("missed — chasing again");
                else EnterSearch(_lastKnown, "target gone after the strike");
            }
        }

        // ================================================================== movement helpers
        void MoveTo(Vector3 p, float speed, bool chase)
        {
            if (!_agent.isOnNavMesh) return;
            var t = T;
            _agent.isStopped = false;
            _agent.updateRotation = true;
            _agent.speed = speed;
            _agent.acceleration = chase ? t.chaseAcceleration : t.acceleration;
            _agent.angularSpeed = chase ? t.chaseAngularSpeed : t.angularSpeed;
            _dest = p;
            _agent.SetDestination(p);
        }

        void Stop()
        {
            if (!_agent.isOnNavMesh) return;
            _agent.ResetPath();
            _agent.isStopped = true;
            _agent.updateRotation = false;
            _agent.velocity = Vector3.zero;
        }

        bool Arrived()
        {
            if (_agent.pathPending) return false;
            if (!_agent.hasPath) return true;
            return _agent.remainingDistance <= _agent.stoppingDistance + 0.3f;
        }

        bool PathFailed() => !_agent.pathPending && _agent.pathStatus == NavMeshPathStatus.PathInvalid;

        void Face(Vector3 p, float dt)
        {
            var d = p - transform.position; d.y = 0;
            if (d.sqrMagnitude < 0.01f) return;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(d), T.turnSpeed * dt);
        }

        void FaceYaw(float yaw, float dt) =>
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.Euler(0, yaw, 0), T.turnSpeed * dt);

        void LookAround(float dt)
        {
            if (_agent.updateRotation) { _agent.updateRotation = false; _lookBaseYaw = transform.eulerAngles.y; }
            float t = (float)(Now - _stateSince);
            FaceYaw(_lookBaseYaw + 70f * Mathf.Sin(t * 2f * Mathf.PI / 3.4f), dt);
        }

        void TraverseLink(float dt)
        {
            if (!_onLink)
            {
                var data = _agent.currentOffMeshLinkData;
                _onLink = true;
                _linkStart = transform.position;
                _linkEnd = data.endPos + Vector3.up * _agent.baseOffset;
                _linkT = 0f;
                _linkDur = Mathf.Max(0.3f, Vector3.Distance(_linkStart, _linkEnd) / Mathf.Max(1f, _agent.speed * 0.8f));
            }
            _linkT += dt;
            float k = Mathf.Clamp01(_linkT / _linkDur);
            transform.position = Vector3.Lerp(_linkStart, _linkEnd, k);
            var dir = _linkEnd - _linkStart; dir.y = 0;
            if (dir.sqrMagnitude > 0.01f) transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(dir), 360f * dt);
            if (k >= 1f || _linkT > 5f)
            {
                _agent.CompleteOffMeshLink();
                _onLink = false;
            }
        }

        void StuckCheck(float dt, double now)
        {
            var pos = transform.position;
            if ((pos - _progressPos).sqrMagnitude > 1f) { _progressPos = pos; _progressAt = now; }
            if (_agent.isStopped || !_agent.hasPath || _agent.pathPending) { _stuckT = 0f; _progressAt = Math.Max(_progressAt, now - 1.0); return; }
            bool shouldMove = _agent.remainingDistance > _agent.stoppingDistance + 0.5f;
            if (!shouldMove) { _stuckT = 0f; return; }
            if (_agent.velocity.sqrMagnitude < 0.15f * 0.15f) _stuckT += dt; else _stuckT = Mathf.Max(0f, _stuckT - dt);
            if (now - _progressAt > 5.0) _stuckT = T.stuckSeconds; // moving but going nowhere (jitter against a corner)
            if (_stuckT < T.stuckSeconds) return;
            Unstick(now);
        }

        void Unstick(double now)
        {
            _stuckT = 0f; _progressAt = now; Unsticks++;
            _recentUnsticks = now - _lastUnstick < 10.0 ? _recentUnsticks + 1 : 1;
            _lastUnstick = now;
            Log($"STUCK in {State} (recovery {_recentUnsticks}) at {transform.position} → dest {_dest}");
            if (NavSnap.Sample(transform.position, out var h, 2f)) _agent.Warp(h.position);
            if (_recentUnsticks < 2) { MoveTo(_dest, _agent.speed, State == HunterState.Chase); return; }
            // give up this goal
            switch (State)
            {
                case HunterState.Patrol: NextWaypoint(now); break;
                case HunterState.Chase: EnterSearch(_lastKnown, "chase path blocked"); break;
                default: EnterPatrol("goal unreachable", false, Vector3.zero); break;
            }
        }

        // ================================================================== presentation (all peers)
        [Rpc(SendTo.ClientsAndHost)]
        void CueRpc(byte cue)
        {
            if (cue >= CueNames.Length) return;
            var name = CueNames[cue];
            if (cue == (byte)CueId.LockOn) _strobeT = 0.6f;
            Cue?.Invoke(this, name);
            if (!placeholderAudio) return;
            switch (name)
            {
                case "alert": PlayLocal("scrape", 0.8f); break;
                case "lockon": PlayLocal("lockon", 1f); break;
                case "chase": PlayLocal("roar", 1f); break;
                case "swing": PlayLocal("swing", 1f); break;
                case "hit": PlayLocal("hit", 1f); break;
            }
        }

        void PlayLocal(string id, float vol)
        {
            if (Application.isBatchMode) return;
            if (_audio == null)
            {
                _audio = gameObject.AddComponent<AudioSource>();
                ProceduralSfx.Setup3D(_audio, 35f);
            }
            _audio.PlayOneShot(ProceduralSfx.Get(id), vol);
        }

        void BindVisual()
        {
            if (_boundVisual) return;
            _boundVisual = true;
            _visual = transform.Find("Visual");
            if (_visual != null) _visualBase = _visual.localPosition;
            _hv = GetComponentInChildren<HollowHours.Character.HunterVisuals>(true);
            _anim = GetComponentInChildren<Animator>(true);
            if (_anim != null) _anim.cullingMode = AnimatorCullingMode.AlwaysAnimate; // the torch rides on the head bone
            if (_anim != null && _anim.runtimeAnimatorController != null)
            {
                _params = new HashSet<string>();
                foreach (var p in _anim.parameters) _params.Add(p.name);
                _anim.applyRootMotion = false;
            }
            foreach (var l in GetComponentsInChildren<Light>(true)) if (l.name == "TorchLight") { _torch = l; break; }
            if (_torch == null) _torch = GetComponentInChildren<Light>(true);
            if (_torch != null) { _torchBaseAngle = _torch.spotAngle; _torchBaseIntensity = _torch.intensity; }
            _renderers = GetComponentsInChildren<Renderer>(true);
            _colliders = GetComponentsInChildren<Collider>(true);
        }

        void ApplyShown(bool on)
        {
            _shown = on;
            if (_renderers != null) foreach (var r in _renderers) if (r != null) r.enabled = on;
            if (_colliders != null) foreach (var c in _colliders) if (c != null) c.enabled = on;
            if (_torch != null) _torch.enabled = on;
            if (_anim != null) _anim.enabled = on;
        }

        void SetBool(string p, bool v) { if (_params != null && _params.Contains(p)) _anim.SetBool(p, v); }
        void SetFloat(string p, float v) { if (_params != null && _params.Contains(p)) _anim.SetFloat(p, v, 0.12f, Time.deltaTime); }

        void Present(float dt)
        {
            if (dt <= 0f) return;
            if (Active != _shown) ApplyShown(Active);
            var p = transform.position;
            var v = (p - _lastPos) / dt; _lastPos = p;
            if (v.sqrMagnitude > 400f) v = Vector3.zero;
            v.y = 0;
            _smoothVel = Vector3.Lerp(_smoothVel, v, 1f - Mathf.Exp(-10f * dt));
            float speed = _smoothVel.magnitude;
            if (!Active) return;
            var st = State;
            float yaw = transform.eulerAngles.y;
            float turn = Mathf.DeltaAngle(_lastYaw, yaw) / dt; _lastYaw = yaw;
            _turnRate = Mathf.Lerp(_turnRate, turn, 1f - Mathf.Exp(-8f * dt));
            if (_hv != null)
            {
                _hv.SetMotion(speed, IsAlert, IsSearching, _turnRate);
            }
            else if (_anim != null && _params != null)
            {
                SetFloat("TurnSpeed", _turnRate);
                SetFloat("Speed", speed);
                SetBool("Alert", IsAlert);
                SetBool("Search", IsSearching);
            }
            if (_strikeSeq.Value != _seenStrike)
            {
                _seenStrike = _strikeSeq.Value;
                if (_hv != null) _hv.Strike(_seenStrike % 3 == 2 ? HollowHours.Character.HunterVisuals.StrikeSideways : HollowHours.Character.HunterVisuals.StrikeOverhead);
                else if (_params != null && _params.Contains("Strike")) _anim.SetTrigger("Strike");
                Cue?.Invoke(this, "strike");
            }
            if (st != _seenState) _seenState = st;
            // placeholder body bob when there is no animated character
            if (_visual != null && (_anim == null || _params == null))
            {
                _stepAcc += speed * dt;
                _visual.localPosition = _visualBase + Vector3.up * (Mathf.Abs(Mathf.Sin(_stepAcc * Mathf.PI / 1.2f)) * 0.05f * Mathf.Clamp01(speed));
            }
            // footsteps (audio cue every stride)
            float stride = speed > 3.5f ? 1.7f : 1.2f;
            if (speed > 0.4f)
            {
                _stepAcc += 0f;
                _stepDist += speed * dt;
                if (_stepDist >= stride) { _stepDist = 0f; Cue?.Invoke(this, "step"); if (placeholderAudio) PlayLocal("step", Mathf.Clamp01(0.45f + speed * 0.1f)); }
            }
            // torch tells: focus when suspicious / locked on, strobe at lock-on
            if (_torch != null)
            {
                bool focus = st == HunterState.Suspicious || st == HunterState.LockOn || st == HunterState.Chase || st == HunterState.Strike || st == HunterState.React;
                float targetAngle = focus ? _torchBaseAngle * 0.72f : _torchBaseAngle;
                float targetI = focus ? _torchBaseIntensity * 1.5f : _torchBaseIntensity;
                _torch.spotAngle = Mathf.Lerp(_torch.spotAngle, targetAngle, 1f - Mathf.Exp(-6f * dt));
                float i = Mathf.Lerp(_torch.intensity, targetI, 1f - Mathf.Exp(-6f * dt));
                if (_strobeT > 0f) { _strobeT -= dt; i = Mathf.Repeat(_strobeT, 0.2f) < 0.1f ? _torchBaseIntensity * 0.1f : _torchBaseIntensity * 2f; }
                _torch.intensity = i;
            }
        }
        float _stepDist, _lastYaw, _turnRate;
        HollowHours.Character.HunterVisuals _hv;
    }
}
