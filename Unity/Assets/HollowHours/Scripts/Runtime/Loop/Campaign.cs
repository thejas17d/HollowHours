using System;
using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using HollowHours.Trials;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Loop
{
    public enum LoopPhase : byte
    {
        Idle = 0,       // not started (lobby, or a scene played directly)
        Dawn = 1,       // hub: the night is settled (Grace tick, red lights), dawn report
        Day = 2,        // hub: placeholder day (scavenging comes later); host may end it early
        Dusk = 3,       // hub: Lanterns light one by one
        Night = 4,      // hub: vote for a Lantern (or wait for dawn)
        Chosen = 5,     // hub: the choice is announced, then everyone loads in
        InTrial = 6,    // trial scene (campaign)
        Lost = 7,       // hub: every survivor is dead; the host begins again
        FreeRoam = 8,   // practice: hub without the loop
        Practice = 9,   // practice: one trial, no Grace/Seals
        Prologue = 10,  // hub: the opening of a new campaign (Story.StoryDirector drives it), then straight to Dusk
    }

    public struct LanternOffer : INetworkSerializable, IEquatable<LanternOffer>
    {
        public const byte FlagNew = 1, FlagStory = 2;
        public FixedString64Bytes TrialId;
        public uint Variants;
        public byte Flags;

        public bool IsNew => (Flags & FlagNew) != 0;
        public bool IsStory => (Flags & FlagStory) != 0;
        public TrialDefinition Def => TrialRegistry.Find(TrialId.ToString());

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref TrialId); s.SerializeValue(ref Variants); s.SerializeValue(ref Flags);
        }
        public bool Equals(LanternOffer o) => TrialId.Equals(o.TrialId) && Variants == o.Variants && Flags == o.Flags;
        public override bool Equals(object obj) => obj is LanternOffer o && Equals(o);
        public override int GetHashCode() => TrialId.GetHashCode();
    }

    public struct LanternVote : INetworkSerializable, IEquatable<LanternVote>
    {
        public ulong ClientId;
        public sbyte Choice;   // lantern index, or Campaign.WaitForDawn
        public double At;

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref ClientId); s.SerializeValue(ref Choice); s.SerializeValue(ref At);
        }
        public bool Equals(LanternVote o) => ClientId == o.ClientId && Choice == o.Choice && At == o.At;
        public override bool Equals(object obj) => obj is LanternVote o && Equals(o);
        public override int GetHashCode() => ClientId.GetHashCode();
    }

    /// <summary>
    /// The session loop (docs/LOOP.md), server-authoritative, on the persistent NetSession object:
    /// hub Dawn → Day → Dusk (2–4 Lanterns light) → Night (vote) → Chosen → trial → result → hub Dawn of the next day.
    /// Grace: a survivor who lives through a night without clearing a trial loses a day at dawn; at 0 the red light comes
    /// (PlayerVitals.ServerDoom) and they die. The dead watch as Shades until the next dawn, when a new survivor wakes.
    /// Choosing: majority vote of the living, host breaks ties (see docs/LOOP.md for why).
    /// </summary>
    public class Campaign : NetworkBehaviour, IHudSource
    {
        public const sbyte WaitForDawn = -1;
        public static Campaign Instance { get; private set; }
        /// <summary>Any loop state changed (all peers) — UI refresh.</summary>
        public static event Action Changed;
        /// <summary>Local player: dawn applied (day, outcome).</summary>
        public static event Action<int, DawnOutcome> DawnApplied;

        public LoopConfig config;

        public readonly NetworkVariable<LoopPhase> Phase = new NetworkVariable<LoopPhase>(LoopPhase.Idle);
        public readonly NetworkVariable<double> PhaseStart = new NetworkVariable<double>(0);
        public readonly NetworkVariable<double> PhaseEnd = new NetworkVariable<double>(0);
        public readonly NetworkVariable<int> Day = new NetworkVariable<int>(1);
        public readonly NetworkVariable<sbyte> Chosen = new NetworkVariable<sbyte>(WaitForDawn);
        public readonly NetworkVariable<double> VoteDeadline = new NetworkVariable<double>(0);
        public readonly NetworkVariable<bool> MajorityCountdown = new NetworkVariable<bool>(false);
        public readonly NetworkVariable<FixedString64Bytes> CurrentTrial = new NetworkVariable<FixedString64Bytes>();
        public readonly NetworkVariable<uint> CurrentVariants = new NetworkVariable<uint>(0);
        public NetworkList<LanternOffer> Lanterns;
        public NetworkList<LanternVote> Votes;

        LoopConfig C => config != null ? config : (config = ScriptableObject.CreateInstance<LoopConfig>());
        public LoopConfig Config => C;
        public double Now => NetworkManager != null ? NetworkManager.ServerTime.Time : 0;

        // server
        bool _pendingDawn, _tickAtDawn = true, _firstDawn = true, _going, _prologue;
        double _firstVoteAt, _majoritySince;
        double _lastDoomEnd;
        int _seed;

        void Awake()
        {
            Lanterns = new NetworkList<LanternOffer>();
            Votes = new NetworkList<LanternVote>();
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            Phase.OnValueChanged += OnPhaseChanged;
            Day.OnValueChanged += (a, b) => Changed?.Invoke();
            Chosen.OnValueChanged += (a, b) => Changed?.Invoke();
            VoteDeadline.OnValueChanged += (a, b) => Changed?.Invoke();
            Lanterns.OnListChanged += _ => Changed?.Invoke();
            Votes.OnListChanged += _ => Changed?.Invoke();
            if (IsServer)
            {
                _seed = UnityEngine.Random.Range(1, int.MaxValue);
                if (NetworkManager.SceneManager != null) NetworkManager.SceneManager.OnSceneEvent += ServerOnSceneEvent;
                NetworkManager.OnClientDisconnectCallback += ServerOnDisconnect;
                PlayerVitals.AnyStateChanged += ServerOnVitals;
                SessionService.HostResumed += ServerShift;
                Day.Value = Mathf.Max(1, SaveSystem.Data.worldDay);
            }
            NetSession.Changed += RaiseChanged;
            if (!IsServer) ReportSoon();
            HudSources.Ambient = this;
            LoopHUD.Ensure();
            Changed?.Invoke();
        }

        public override void OnNetworkDespawn()
        {
            if (Instance == this) Instance = null;
            if (HudSources.Ambient == (IHudSource)this) HudSources.Ambient = null;
            NetSession.Changed -= RaiseChanged;
            if (IsServer && NetworkManager != null)
            {
                if (NetworkManager.SceneManager != null) NetworkManager.SceneManager.OnSceneEvent -= ServerOnSceneEvent;
                NetworkManager.OnClientDisconnectCallback -= ServerOnDisconnect;
            }
            PlayerVitals.AnyStateChanged -= ServerOnVitals;
            SessionService.HostResumed -= ServerShift;
            Changed?.Invoke();
        }

        static void RaiseChanged() => Changed?.Invoke();

        void ReportSoon() { Invoke(nameof(ReportNow), 0.5f); }
        void ReportNow() { NetSession.Instance?.ReportLocalProgress(); }

        void OnPhaseChanged(LoopPhase a, LoopPhase b)
        {
            NetLog.Event("loop", $"phase {a} -> {b} day={Day.Value}");
            Changed?.Invoke();
        }

        // ================================================================== queries (all peers)
        public LoopPhase P => Phase.Value;
        public bool InHubLoop => P == LoopPhase.Prologue || P == LoopPhase.Dawn || P == LoopPhase.Day || P == LoopPhase.Dusk || P == LoopPhase.Night || P == LoopPhase.Chosen || P == LoopPhase.Lost;
        /// <summary>A trial result counts for Grace and Seals (campaign), not a practice run.</summary>
        public bool IsCampaignTrial => P == LoopPhase.InTrial;
        public float PhaseRemaining => (float)Math.Max(0, PhaseEnd.Value - Now);
        public float PhaseProgress => PhaseEnd.Value <= PhaseStart.Value ? 1f : Mathf.Clamp01((float)((Now - PhaseStart.Value) / (PhaseEnd.Value - PhaseStart.Value)));

        public static bool IsShadeMember(ulong clientId)
        {
            var s = NetSession.Instance;
            return s != null && s.TryGet(clientId, out var m) && m.IsShade;
        }

        public static bool LocalIsShadeMember => NetworkManager.Singleton != null && IsShadeMember(NetworkManager.Singleton.LocalClientId);

        public sbyte VoteOf(ulong clientId)
        {
            foreach (var v in Votes) if (v.ClientId == clientId) return v.Choice;
            return sbyte.MinValue;
        }

        public bool HasVoted(ulong clientId) => VoteOf(clientId) != sbyte.MinValue;

        public int VotesFor(sbyte choice)
        {
            int n = 0;
            foreach (var v in Votes) if (v.Choice == choice) n++;
            return n;
        }

        /// <summary>Members who may choose tonight: not Shades, not under the red light.</summary>
        public List<LobbyMember> EligibleVoters()
        {
            var l = new List<LobbyMember>();
            var s = NetSession.Instance;
            if (s == null) return l;
            foreach (var m in s.Members)
            {
                if (m.IsShade) continue;
                var pv = PlayerVitals.ForClient(m.ClientId);
                if (pv != null && (pv.IsDoomed || !pv.IsAliveOrDowned)) continue;
                l.Add(m);
            }
            return l;
        }

        /// <summary>Server, at trial spawn: the variants to apply (chosen Lantern, or a forced -hh-variants list).</summary>
        public uint VariantsForSpawn(string trialId)
        {
            uint m = CurrentTrial.Value.ToString() == trialId ? CurrentVariants.Value : 0u;
            if (!string.IsNullOrEmpty(NetLaunchArgs.Variants)) m = TrialVariants.Parse(trialId, NetLaunchArgs.Variants);
            return m;
        }

        // ================================================================== server: starting
        public void ServerStartCampaign()
        {
            if (!IsServer) return;
            _firstDawn = true; _tickAtDawn = false; _pendingDawn = true;
            Day.Value = Mathf.Max(1, SaveSystem.Data.worldDay);
            _prologue = HollowHours.Story.StoryDirector.ServerShouldPlay();
            if (_prologue) HollowHours.Story.StoryDirector.Instance?.ServerPrepare();
            NetSession.Instance?.ServerClearFlagAll(LobbyMember.FlagShade);
            SetPhase(LoopPhase.Idle, 0);
            NetLog.Event("loop", $"campaign start day={Day.Value} members={NetSession.Instance?.Members.Count}");
            SceneFlow.ServerLoad(SceneFlow.Hub);
        }

        public void ServerStartPractice(string trialIdOrDest)
        {
            if (!IsServer) return;
            _pendingDawn = false;
            ClearNight();
            string scene, id;
            var def = TrialRegistry.Find(trialIdOrDest);
            if (def != null) { scene = SceneFlow.SceneFor(def); id = def.Id; }
            else scene = SceneFlow.DevDestScene(trialIdOrDest, out id);
            CurrentTrial.Value = new FixedString64Bytes(id ?? "");
            CurrentVariants.Value = 0;
            SetPhase(string.IsNullOrEmpty(id) ? LoopPhase.FreeRoam : LoopPhase.Practice, 0);
            NetLog.Event("loop", $"practice '{trialIdOrDest}' -> scene '{scene}' trial='{id}'");
            SceneFlow.ServerLoad(scene);
        }

        /// <summary>Server: back to the Title lobby (result card / leave): the loop stops.</summary>
        public void ServerResetToLobby()
        {
            if (!IsServer) return;
            _pendingDawn = false; _prologue = false;
            HollowHours.Story.StoryDirector.Instance?.ServerAbort();
            ClearNight();
            SetPhase(LoopPhase.Idle, 0);
        }

        /// <summary>Server: the trial's result card "On to dawn" (campaign) — back to the hub for the next day.</summary>
        public void ServerToDawn()
        {
            if (!IsServer) return;
            _pendingDawn = true; _tickAtDawn = true;
            NetLog.Event("loop", "night over -> dawn");
            SceneFlow.ServerLoad(SceneFlow.Hub);
        }

        public void ServerTrialEnded(TrialController t, bool cleared)
        {
            if (!IsServer) return;
            NetLog.Event("loop", $"night {Day.Value}: trial {t.DefinitionId} {(cleared ? "CLEARED" : "FAILED")} variants=[{TrialVariants.Names(t.DefinitionId, t.Variants, false)}] campaign={IsCampaignTrial}");
        }

        void ServerOnSceneEvent(SceneEvent e)
        {
            if (e.SceneEventType != SceneEventType.LoadEventCompleted) return;
            if (SceneFlow.IsHub(e.SceneName) && _pendingDawn)
            {
                _pendingDawn = false;
                if (_prologue) ServerEnterPrologue(); else ServerEnterDawn();
            }
        }

        /// <summary>Server: a scene was played directly with -hh-loop (no Title): start the loop in place.</summary>
        void Start()
        {
            if (!IsServer || !NetLaunchArgs.Loop) return;
            if (SceneFlow.IsHub(SceneManager.GetActiveScene().name) && P == LoopPhase.Idle)
            {
                if (NetSession.Instance != null) NetSession.Instance.Mode.Value = SessionMode.Campaign;
                _firstDawn = true; _tickAtDawn = false;
                _prologue = HollowHours.Story.StoryDirector.ServerShouldPlay();
                if (_prologue) ServerEnterPrologue(); else ServerEnterDawn();
            }
        }

        /// <summary>Server: a new campaign's first night opens with the story (docs/STORY.md). Day 1 has no dawn report;
        /// the opening ends at dusk, when the first Lantern lights.</summary>
        void ServerEnterPrologue()
        {
            _prologue = false;
            _firstDawn = false; _tickAtDawn = true;
            ClearNight();
            NetSession.Instance?.ServerClearFlagAll(LobbyMember.FlagShade);
            var dir = HollowHours.Story.StoryDirector.Instance;
            if (dir == null) { NetLog.Warn("no StoryDirector on the NetSession: no opening"); ServerEnterDawnAfterPrologue(); return; }
            SetPhase(LoopPhase.Prologue, 0);
            NetLog.Event("loop", $"PROLOGUE day={Day.Value} members={NetSession.Instance?.Members.Count}");
            DawnRpc(Day.Value, false, true); // settle the saves quietly (a survivor lost in an older session wakes new)
            dir.ServerBegin();
        }

        /// <summary>Server (StoryDirector): the opening is over (played or skipped): night falls.</summary>
        public void ServerEndPrologue()
        {
            if (!IsServer || P != LoopPhase.Prologue) return;
            ServerEnterDusk();
        }

        void ServerEnterDawnAfterPrologue()
        {
            _firstDawn = true; _tickAtDawn = false;
            ServerEnterDawn();
        }

        void ServerEnterDawn()
        {
            bool tick = _tickAtDawn && !_firstDawn;
            if (!_firstDawn) Day.Value = Day.Value + 1;
            _firstDawn = false; _tickAtDawn = true;
            ClearNight();
            // the dead wake as new survivors
            NetSession.Instance?.ServerClearFlagAll(LobbyMember.FlagShade);
            SetPhase(LoopPhase.Dawn, C.dawnSeconds);
            NetLog.Event("loop", $"DAWN day={Day.Value} tick={tick} members={NetSession.Instance?.Members.Count}");
            DawnRpc(Day.Value, tick, false);
        }

        /// <summary>REVIEW R6: host backgrounded — the day, the vote clock and the red light wait for it.</summary>
        void ServerShift(double d)
        {
            if (PhaseStart.Value > 0) PhaseStart.Value += d;
            if (PhaseEnd.Value > 0) PhaseEnd.Value += d;
            if (VoteDeadline.Value > 0) VoteDeadline.Value += d;
            if (_firstVoteAt > 0) _firstVoteAt += d;
            if (_majoritySince > 0) _majoritySince += d;
            if (_lastDoomEnd > 0) _lastDoomEnd += d;
        }

        void ClearNight()
        {
            Lanterns.Clear(); Votes.Clear();
            Chosen.Value = WaitForDawn;
            VoteDeadline.Value = 0; MajorityCountdown.Value = false;
            if (P != LoopPhase.InTrial) { CurrentTrial.Value = default; CurrentVariants.Value = 0; }
        }

        void SetPhase(LoopPhase p, float seconds)
        {
            _going = false;
            if (p == LoopPhase.Night) { _firstVoteAt = 0; _majoritySince = 0; }
            PhaseStart.Value = Now;
            PhaseEnd.Value = seconds > 0 ? Now + seconds : 0;
            Phase.Value = p;
        }

        // ================================================================== server: per frame
        void Update()
        {
            if (!IsSpawned) return;
            if (IsServer) ServerTick();
            ClientTick();
        }

        void ServerTick()
        {
            var p = P;
            if (!InHubLoop) return;
            if (!SceneFlow.IsHub(SceneManager.GetActiveScene().name)) return; // loading
            // PLAYTEST (wave 3): a 27 s hitch after loading the hub ran the whole Dawn out in one frame, before SessionService's
            // stall shift (LateUpdate) could move the timers. Skip the frame that ends a stall; the next one sees shifted timers.
            if (Time.unscaledDeltaTime > 4.5f) return;
            double now = Now;
            bool dooming = ServerDoomCheck();
            if (dooming) _lastDoomEnd = now;

            if (p != LoopPhase.Lost && !dooming && now - _lastDoomEnd > C.afterDeathSeconds && EveryoneLost())
            {
                SetPhase(LoopPhase.Lost, 0);
                NetLog.Event("loop", "EVERYONE LOST (all survivors dead)");
                return;
            }
            switch (p)
            {
                case LoopPhase.Dawn:
                    if (now >= PhaseEnd.Value && !dooming && now - _lastDoomEnd > C.afterDeathSeconds)
                        SetPhase(LoopPhase.Day, NetLaunchArgs.DaySeconds >= 0 ? NetLaunchArgs.DaySeconds : C.daySeconds);
                    break;
                case LoopPhase.Day:
                    if (now >= PhaseEnd.Value) ServerEnterDusk();
                    break;
                case LoopPhase.Dusk:
                    if (now >= PhaseEnd.Value) SetPhase(LoopPhase.Night, 0);
                    break;
                case LoopPhase.Night:
                    ServerEvaluateVotes(now);
                    break;
                case LoopPhase.Chosen:
                    if (!_going && now >= PhaseEnd.Value && !dooming) { _going = true; ServerGo(); }
                    break;
            }
        }

        bool EveryoneLost()
        {
            var s = NetSession.Instance;
            if (s == null || s.Members.Count == 0) return false;
            foreach (var m in s.Members) if (!m.IsShade) return false;
            return true;
        }

        /// <summary>Red light for members whose Grace reached 0. Returns true while any red light is burning.</summary>
        bool ServerDoomCheck()
        {
            var s = NetSession.Instance;
            if (s == null) return false;
            bool any = false;
            foreach (var m in s.Members)
            {
                var pv = PlayerVitals.ForClient(m.ClientId);
                if (pv == null) continue;
                if (pv.IsDoomed && pv.IsAliveOrDowned) { any = true; continue; }
                if (m.IsShade || m.Grace > 0 || !pv.IsAlive || pv.IsDoomed) continue;
                if (P != LoopPhase.Dawn && P != LoopPhase.Day && P != LoopPhase.Dusk && P != LoopPhase.Night) continue;
                pv.ServerDoom(C.redLightSeconds);
                NetLog.Event("loop", $"RED LIGHT over client{m.ClientId} '{m.Name}' (Grace 0)");
                any = true;
            }
            return any;
        }

        void ServerOnVitals(PlayerVitals v, VitalState prev, VitalState now)
        {
            if (!IsServer || v == null) return;
            if (now == VitalState.Dead && v.IsDoomed)
            {
                NetSession.Instance?.ServerSetFlag(v.OwnerClientId, LobbyMember.FlagShade, true);
                _lastDoomEnd = Now;
                NetLog.Event("loop", $"client{v.OwnerClientId} died under the red light -> Shade until dawn");
            }
        }

        void ServerOnDisconnect(ulong id)
        {
            for (int i = Votes.Count - 1; i >= 0; i--) if (Votes[i].ClientId == id) Votes.RemoveAt(i);
        }

        void ServerEnterDusk()
        {
            var s = NetSession.Instance;
            int players = Mathf.Max(1, EligibleVoters().Count);
            var rng = new System.Random(unchecked(_seed * 31 + Day.Value * 7919));
            var seals = s != null ? s.ServerGroupSeals() : new HashSet<string>();
            var offers = Progression.RollLanterns(seals, players, rng, C.lanternsMin, C.lanternsMax, C.secondVariantChance);
            Lanterns.Clear(); Votes.Clear();
            foreach (var o in offers)
                Lanterns.Add(new LanternOffer
                {
                    TrialId = new FixedString64Bytes(o.Def.Id), Variants = o.Variants,
                    Flags = (byte)((o.New ? LanternOffer.FlagNew : 0) | (o.Story ? LanternOffer.FlagStory : 0)),
                });
            var desc = new List<string>();
            foreach (var o in offers) desc.Add($"{o.Def.Id}{(o.New ? "(new)" : "")}{(o.Variants != 0 ? "[" + TrialVariants.Names(o.Def.Id, o.Variants, false) + "]" : "")}");
            NetLog.Event("loop", $"DUSK day={Day.Value}: {offers.Count} Lantern(s) light: {string.Join(", ", desc)} (group seals={seals.Count}, players={players})");
            SetPhase(LoopPhase.Dusk, C.duskSeconds);
        }

        void ServerEvaluateVotes(double now)
        {
            var el = EligibleVoters();
            if (el.Count == 0) return; // everyone dead → Lost handles it
            var counts = new Dictionary<sbyte, int>();
            int cast = 0;
            foreach (var m in el)
            {
                var c = VoteOf(m.ClientId);
                if (c == sbyte.MinValue) continue;
                cast++;
                counts[c] = counts.TryGetValue(c, out var n) ? n + 1 : 1;
            }
            if (cast == el.Count) { ServerResolve(counts, el, "everyone chose"); return; }
            if (cast == 0) { _firstVoteAt = 0; _majoritySince = 0; if (VoteDeadline.Value != 0) { VoteDeadline.Value = 0; MajorityCountdown.Value = false; } return; }
            // The first vote starts the night's clock (voteSeconds). A strict majority of the living shortens it to
            // majoritySeconds so the others can still change their minds; it never extends the clock.
            if (_firstVoteAt <= 0) _firstVoteAt = now;
            bool majority = false;
            foreach (var kv in counts) if (kv.Value * 2 > el.Count) majority = true;
            if (majority && _majoritySince <= 0) _majoritySince = now;
            if (!majority) _majoritySince = 0;
            double deadline = _firstVoteAt + C.voteSeconds;
            if (majority) deadline = Math.Min(deadline, _majoritySince + C.majoritySeconds);
            if (Math.Abs(VoteDeadline.Value - deadline) > 0.05) VoteDeadline.Value = deadline;
            if (MajorityCountdown.Value != majority) MajorityCountdown.Value = majority;
            if (now >= deadline) ServerResolve(counts, el, majority ? "majority" : "time");
        }

        void ServerResolve(Dictionary<sbyte, int> counts, List<LobbyMember> eligible, string why)
        {
            int best = -1;
            var tied = new List<sbyte>();
            foreach (var kv in counts)
            {
                if (kv.Value > best) { best = kv.Value; tied.Clear(); tied.Add(kv.Key); }
                else if (kv.Value == best) tied.Add(kv.Key);
            }
            sbyte choice = tied.Count > 0 ? tied[0] : WaitForDawn;
            if (tied.Count > 1)
            {
                // tie: the host's vote if it is among the tied, else the earliest vote among them
                var hostVote = VoteOf(NetworkManager.ServerClientId);
                if (tied.Contains(hostVote)) choice = hostVote;
                else
                {
                    double first = double.MaxValue;
                    foreach (var v in Votes) if (tied.Contains(v.Choice) && v.At < first) { first = v.At; choice = v.Choice; }
                }
                why += ", tie broken";
            }
            Chosen.Value = choice;
            VoteDeadline.Value = 0; MajorityCountdown.Value = false;
            if (choice >= 0 && choice < Lanterns.Count)
            {
                CurrentTrial.Value = Lanterns[choice].TrialId;
                CurrentVariants.Value = Lanterns[choice].Variants;
            }
            else { CurrentTrial.Value = default; CurrentVariants.Value = 0; }
            NetLog.Event("loop", $"CHOSEN night {Day.Value}: {(choice >= 0 ? CurrentTrial.Value.ToString() : "wait for dawn")} ({why}; votes {Votes.Count}/{eligible.Count})");
            SetPhase(LoopPhase.Chosen, C.chosenSeconds);
            ChosenRpc(choice);
        }

        void ServerGo()
        {
            var choice = Chosen.Value;
            if (choice < 0 || choice >= Lanterns.Count)
            {
                _pendingDawn = true; _tickAtDawn = true;
                SceneFlow.ServerLoad(SceneFlow.Hub);
                return;
            }
            var def = Lanterns[choice].Def;
            var scene = SceneFlow.SceneFor(def);
            if (string.IsNullOrEmpty(scene))
            {
                NetLog.Warn($"Lantern {Lanterns[choice].TrialId} has no playable scene; the night passes");
                _pendingDawn = true; _tickAtDawn = true;
                SceneFlow.ServerLoad(SceneFlow.Hub);
                return;
            }
            SetPhase(LoopPhase.InTrial, 0); // before the load: the trial spawns as soon as the server has the scene
            SceneFlow.ServerLoad(scene);
        }

        // ================================================================== RPCs
        [Rpc(SendTo.ClientsAndHost)]
        void DawnRpc(int day, bool tick, bool quiet)
        {
            var o = GameProgress.ApplyDawn(day, tick);
            NetLog.Event("loop", $"dawn day={day}: grace {o.GraceBefore}->{o.GraceAfter} ticked={o.Ticked} cleared={o.Cleared} newSurvivor={o.NewSurvivor}{(quiet ? " (quiet: the opening)" : "")}");
            NetSession.Instance?.ReportLocalProgress();
            if (o.NewSurvivor) NetSession.Instance?.NewSurvivorRpc(); // a different person wakes in the alley (wave 3)
            if (!quiet) DawnApplied?.Invoke(day, o);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void ChosenRpc(sbyte choice)
        {
            GameProgress.BeginNight();
            Changed?.Invoke();
        }

        /// <summary>Any client: vote for Lantern <paramref name="choice"/> (or WaitForDawn).</summary>
        public void Vote(sbyte choice) => VoteRpc(choice);

        [Rpc(SendTo.Server)]
        void VoteRpc(sbyte choice, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (P != LoopPhase.Night) return;
            if (choice != WaitForDawn && (choice < 0 || choice >= Lanterns.Count)) return;
            bool eligible = false;
            foreach (var m in EligibleVoters()) if (m.ClientId == id) eligible = true;
            if (!eligible) return;
            for (int i = Votes.Count - 1; i >= 0; i--) if (Votes[i].ClientId == id) Votes.RemoveAt(i);
            Votes.Add(new LanternVote { ClientId = id, Choice = choice, At = Now });
            NetLog.Event("loop", $"vote client{id} -> {(choice >= 0 ? Lanterns[choice].TrialId.ToString() : "wait for dawn")}");
        }

        public void SkipDay() => SkipDayRpc();

        [Rpc(SendTo.Server)]
        void SkipDayRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId || P != LoopPhase.Day) return;
            NetLog.Event("loop", "host ends the day early");
            PhaseEnd.Value = Now;
        }

        public void BeginAgain() => BeginAgainRpc();

        [Rpc(SendTo.Server)]
        void BeginAgainRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId || P != LoopPhase.Lost) return;
            NetLog.Event("loop", "host begins again with new survivors");
            _pendingDawn = true; _tickAtDawn = false;
            SceneFlow.ServerLoad(SceneFlow.Hub);
        }

        public bool LocalIsHost => NetworkManager != null && NetworkManager.IsHost;

        // ================================================================== client
        void ClientTick()
        {
            bool hub = SceneFlow.IsHub(SceneManager.GetActiveScene().name) && SceneNet.Instance != null;
            HubLanterns.Sync(this, hub && (P == LoopPhase.Dusk || P == LoopPhase.Night || P == LoopPhase.Chosen));
        }

        // ================================================================== IHudSource (hub)
        public string ObjectiveJP => Objective(true);
        public string ObjectiveEN => Objective(false);

        string Objective(bool jp)
        {
            if (!SceneFlow.IsHub(SceneManager.GetActiveScene().name)) return "";
            var me = PlayerVitals.Local;
            switch (P)
            {
                case LoopPhase.Prologue: return HollowHours.Story.StoryDirector.Instance != null ? HollowHours.Story.StoryDirector.Instance.Objective(jp) : "";
                case LoopPhase.Dawn: return jp ? "夜が明けた" : "Dawn.";
                case LoopPhase.Day: return jp ? "日暮れまで休め — 仲間と今夜の灯りを相談しろ" : "Rest until dusk, and talk over tonight's choice. At nightfall the Lanterns light.";
                case LoopPhase.Dusk: return jp ? "日が暮れる" : "Night is falling.";
                case LoopPhase.Night:
                    if (LocalIsShadeMember || (me != null && !me.IsAlive)) return jp ? "影は選べない — 仲間を見守れ" : "Shades cannot choose. Watch over the others.";
                    if (me != null && me.IsDoomed) return jp ? "赤い光が降りている" : "The red light is on you.";
                    if (Lanterns.Count == 0) return jp ? "今夜はランタンが灯らない — 夜明けを待て" : "No Lantern lights tonight. Wait for dawn.";
                    if (NetworkManager != null && HasVoted(NetworkManager.LocalClientId)) return jp ? "仲間の選択を待っている" : "Waiting for the others to choose.";
                    return jp ? "ランタンを選べ — カードか、路地の灯りで" : "Choose a Lantern — on a card, or at its light in the alley.";
                case LoopPhase.Chosen:
                    if (Chosen.Value < 0) return jp ? "夜明けを待つ" : "Waiting for dawn.";
                    var d = Chosen.Value < Lanterns.Count ? Lanterns[Chosen.Value].Def : null;
                    return d == null ? "" : jp ? $"「{d.TitleJP}」へ向かう" : $"Heading for {d.TitleEN}.";
                case LoopPhase.Lost: return jp ? "全員の猶予が尽きた" : "Every survivor's Grace has run out.";
                default: return "";
            }
        }

        public void GetReadouts(List<TrialController.Readout> list)
        {
            if (!InHubLoop) return;
            if (P == LoopPhase.Prologue) { list.Add(new TrialController.Readout("時刻", "Time", ClockText())); return; }
            list.Add(new TrialController.Readout("日", "Day", Day.Value.ToString()));
            list.Add(new TrialController.Readout("時刻", "Time", ClockText()));
            if (P == LoopPhase.Night && VoteDeadline.Value > 0)
            {
                float left = (float)Math.Max(0, VoteDeadline.Value - Now);
                list.Add(new TrialController.Readout("決定まで", "Decides in", TrialController.Clock(Mathf.Ceil(left)), left < 10f));
            }
        }

        /// <summary>In-world clock for the hub: dawn 05:30, day 06:00 → 18:00, dusk → 19:00, night from 19:00 (ticks with real time).</summary>
        public string ClockText()
        {
            float minutes;
            switch (P)
            {
                case LoopPhase.Prologue: minutes = 17 * 60 + 41 + Mathf.Min(18f, (float)Math.Max(0, Now - PhaseStart.Value) / 6f); break;
                case LoopPhase.Dawn: minutes = 5 * 60 + 30 + 30 * PhaseProgress; break;
                case LoopPhase.Day: minutes = 6 * 60 + 12 * 60 * PhaseProgress; break;
                case LoopPhase.Dusk: minutes = 18 * 60 + 60 * PhaseProgress; break;
                case LoopPhase.Night: minutes = 19 * 60 + (float)Math.Max(0, Now - PhaseStart.Value) * 0.5f; break;
                case LoopPhase.Chosen: minutes = 19 * 60 + 30; break;
                default: minutes = 0; break;
            }
            int m = Mathf.FloorToInt(minutes) % (24 * 60);
            return $"{m / 60:00}:{m % 60:00}";
        }

        public bool GetProgress(out string jp, out string en, out float value)
        {
            jp = en = null; value = 0f;
            if (P != LoopPhase.Night || Lanterns.Count == 0) return false;
            var el = EligibleVoters();
            int cast = 0;
            foreach (var m in el) if (HasVoted(m.ClientId)) cast++;
            if (el.Count <= 1 && cast == 0) return false;
            jp = $"選んだ人 {cast}/{el.Count}"; en = $"Chosen {cast}/{el.Count}";
            value = el.Count > 0 ? (float)cast / el.Count : 0f;
            return true;
        }
    }
}
