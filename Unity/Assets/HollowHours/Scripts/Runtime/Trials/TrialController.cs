using System;
using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Trials
{
    /// <summary>
    /// Base of every trial (server-authoritative): phase, timer, objective text, Clear/Fail, result card, retry.
    /// Spawned by SceneNet on the server in a trial scene; one per scene (TrialController.Active).
    /// Loop integration (M3): the trial's TrialDefinition (registry, by DefinitionId = SealId), its active variants
    /// (HasVariant), campaign vs practice results, and the result card's "On to dawn".
    /// </summary>
    public abstract class TrialController : NetworkBehaviour, IHudSource
    {
        public enum TrialState : byte { Intro = 0, Running = 1, Cleared = 2, Failed = 3 }

        public struct Readout
        {
            public string LabelJP, LabelEN, Value;
            public bool Alert;
            public Readout(string jp, string en, string value, bool alert = false) { LabelJP = jp; LabelEN = en; Value = value; Alert = alert; }
        }

        public static TrialController Active { get; private set; }
        public static event Action<TrialController> ActiveChanged;

        readonly NetworkVariable<TrialState> _state = new NetworkVariable<TrialState>(TrialState.Intro);
        readonly NetworkVariable<int> _phase = new NetworkVariable<int>(0);
        readonly NetworkVariable<double> _startTime = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _endTime = new NetworkVariable<double>(0);
        readonly NetworkVariable<FixedString512Bytes> _objJP = new NetworkVariable<FixedString512Bytes>();
        readonly NetworkVariable<FixedString512Bytes> _objEN = new NetworkVariable<FixedString512Bytes>();
        readonly NetworkVariable<uint> _variants = new NetworkVariable<uint>(0);
        readonly NetworkVariable<bool> _campaign = new NetworkVariable<bool>(false);

        public abstract string TrialId { get; }
        public abstract string TitleJP { get; }
        public abstract string TitleEN { get; }
        public abstract int Rank { get; }
        public abstract string SealId { get; }
        public virtual string HouseJP => Definition != null ? HouseInfo.JP(Definition.House) : "糸";
        public virtual string HouseEN => Definition != null ? HouseInfo.EN(Definition.House) : "Thread";

        /// <summary>TrialDefinition id (= Seal id) used for the registry and variants.</summary>
        public virtual string DefinitionId => SealId;
        public TrialDefinition Definition => TrialRegistry.Find(DefinitionId);
        /// <summary>Grace days on clear: the definition's rank when registered.</summary>
        public int RankDays => Definition != null ? Definition.Rank : Rank;
        /// <summary>Active variants (bit mask over TrialVariants.For(DefinitionId)). Set before ServerBegin, synced with the spawn.</summary>
        public uint Variants => _variants.Value;
        public bool HasVariant(string variantId) => TrialVariants.Has(DefinitionId, _variants.Value, variantId);
        /// <summary>This run counts for Grace and Seals (campaign night). False in practice runs.</summary>
        public bool CountsForProgress => _campaign.Value;

        public TrialState State => _state.Value;
        public int Phase => _phase.Value;
        public bool Finished => _state.Value == TrialState.Cleared || _state.Value == TrialState.Failed;
        // REVIEW G3: the HUD reads these every frame; convert the FixedString only when it changed
        FixedString512Bytes _objJPSeen, _objENSeen;
        string _objJPStr = "", _objENStr = "";
        public string ObjectiveJP { get { if (!_objJP.Value.Equals(_objJPSeen)) { _objJPSeen = _objJP.Value; _objJPStr = _objJPSeen.ToString(); } return _objJPStr; } }
        public string ObjectiveEN { get { if (!_objEN.Value.Equals(_objENSeen)) { _objENSeen = _objEN.Value; _objENStr = _objENSeen.ToString(); } return _objENStr; } }
        public double ServerNow => NetworkManager != null ? NetworkManager.ServerTime.Time : 0;
        public double StartTime => _startTime.Value;

        public float Elapsed
        {
            get
            {
                if (_startTime.Value <= 0) return 0f;
                double end = Finished ? _endTime.Value : ServerNow;
                return (float)Math.Max(0, end - _startTime.Value);
            }
        }

        public static string Clock(float seconds)
        {
            int s = Mathf.Max(0, Mathf.FloorToInt(seconds));
            return $"{s / 60:00}:{s % 60:00}";
        }

        /// <summary>LCD-style readouts for the HUD (top right).</summary>
        public virtual void GetReadouts(List<Readout> list) { list.Add(new Readout("経過", "Time", Clock(Elapsed))); }

        /// <summary>Optional shared progress bar (e.g. both brakes held). False = hidden.</summary>
        public virtual bool GetProgress(out string jp, out string en, out float value) { jp = en = null; value = 0f; return false; }

        public override void OnNetworkSpawn()
        {
            Active = this;
            ActiveChanged?.Invoke(this);
            _objEN.OnValueChanged += (a, b) => NetLog.Event("trial", $"objective: {b}");
            if (IsServer)
            {
                var loop = Campaign.Instance;
                _variants.Value = loop != null ? loop.VariantsForSpawn(DefinitionId) : TrialVariants.Parse(DefinitionId, NetLaunchArgs.Variants);
                _campaign.Value = loop != null && loop.IsCampaignTrial;
                _startTime.Value = ServerNow;
                _state.Value = TrialState.Running;
                NetLog.Event("trial", $"{TrialId} START players={NetworkManager.ConnectedClientsIds.Count} campaign={_campaign.Value} variants=[{TrialVariants.Names(DefinitionId, _variants.Value, false)}]");
                ServerBegin();
            }
            // REVIEW R13: joined after the end: show the card (with the host's buttons / the wait line), apply nothing
            if (!IsServer && Finished)
            {
                bool ok = _state.Value == TrialState.Cleared;
                GameHUD.Instance?.ShowResult(this, ok, ok ? "試練は終わっていた。" : "試練は失敗に終わっていた。",
                    ok ? "The trial was already over." : "The trial had already failed.", Elapsed,
                    new TrialOutcome { Cleared = ok, Survived = true, SealId = SealId, GraceBefore = Grace.Days, GraceAfter = Grace.Days, Late = true });
            }
            // REVIEW R5: the save remembers this campaign night until its result arrives
            if (_campaign.Value && !Finished && !Campaign.LocalIsShadeMember) GameProgress.MarkTrialStarted(SealId);
            PlayerVitals.AnyStateChanged += OnAnyVitals;
            if (IsServer) SessionService.HostResumed += OnHostResumed;
        }

        void OnHostResumed(double d)
        {
            if (!IsSpawned) return;
            if (_startTime.Value > 0) _startTime.Value += d;
            if (_endTime.Value > 0) _endTime.Value += d;
            ServerShiftTimers(d);
        }

        /// <summary>REVIEW R6: the host's app was backgrounded for <paramref name="seconds"/>; shift this trial's ServerTime
        /// deadlines by it (the server's simulation did not advance meanwhile). Trials with timers override this.</summary>
        protected virtual void ServerShiftTimers(double seconds) { }

        public override void OnNetworkDespawn()
        {
            PlayerVitals.AnyStateChanged -= OnAnyVitals;
            SessionService.HostResumed -= OnHostResumed;
            if (Active == this) { Active = null; ActiveChanged?.Invoke(null); }
        }

        void OnAnyVitals(PlayerVitals v, VitalState prev, VitalState now)
        {
            if (v == null || !v.IsOwner || !_campaign.Value || Finished) return;
            GameProgress.MarkDowned(now != VitalState.Alive);
        }

        /// <summary>Server: called once when the trial spawns.</summary>
        protected abstract void ServerBegin();

        protected void ServerSetPhase(int phase)
        {
            if (!IsServer) return;
            _phase.Value = phase;
            NetLog.Event("trial", $"phase -> {PhaseName(phase)}");
        }

        protected virtual string PhaseName(int phase) => phase.ToString();

        protected void ServerSetObjective(string jp, string en)
        {
            if (!IsServer) return;
            _objJP.Value = new FixedString512Bytes(jp);
            _objEN.Value = new FixedString512Bytes(en);
        }

        protected void ServerClear(string jp, string en)
        {
            if (!IsServer || Finished) return;
            _endTime.Value = ServerNow;
            _state.Value = TrialState.Cleared;
            NetLog.Event("trial", $"{TrialId} CLEAR in {Clock(Elapsed)} alive={PlayerVitals.CountAliveOrDowned()}");
            Campaign.Instance?.ServerTrialEnded(this, true);
            ResultRpc(true, jp, en, Elapsed);
        }

        protected void ServerFail(string jp, string en)
        {
            if (!IsServer || Finished) return;
            _endTime.Value = ServerNow;
            _state.Value = TrialState.Failed;
            NetLog.Event("trial", $"{TrialId} FAIL ({en}) in {Clock(Elapsed)}");
            Campaign.Instance?.ServerTrialEnded(this, false);
            ResultRpc(false, jp, en, Elapsed);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void ResultRpc(bool cleared, string reasonJP, string reasonEN, float seconds)
        {
            var me = PlayerVitals.Local;
            bool survived = me == null || me.IsAliveOrDowned;
            bool wasShade = Campaign.LocalIsShadeMember; // died before this trial (red light): only watched
            var outcome = GameProgress.ApplyTrialResult(RankDays, SealId, cleared, survived, practice: !_campaign.Value, wasShade: wasShade);
            NetLog.Event("result", $"{TrialId} cleared={cleared} survived={survived} campaign={_campaign.Value} shade={wasShade} grace {outcome.GraceBefore}->{outcome.GraceAfter} newSeal={outcome.NewSeal}");
            NetSession.Instance?.ReportLocalProgress();
            GameHUD.Instance?.ShowResult(this, cleared, reasonJP, reasonEN, seconds, outcome);
            HollowHours.Story.StoryBeats.OnTrialResult(this, cleared, outcome);
        }

        // ------------------------------------------------------------------ result card buttons (host decides)
        public void RequestRetry() => RequestRetryRpc();
        public void RequestLobby() => RequestLobbyRpc();
        /// <summary>Campaign: "On to dawn" — back to the hub for the next day.</summary>
        public void RequestContinue() => RequestContinueRpc();

        [Rpc(SendTo.Server)]
        void RequestContinueRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId || !Finished) return;
            if (_campaign.Value && Campaign.Instance != null) Campaign.Instance.ServerToDawn();
            else SceneFlow.ServerReturnToLobby();
        }

        [Rpc(SendTo.Server)]
        void RequestRetryRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId || !Finished || _campaign.Value) return; // no retries in the campaign: the night is over
            NetLog.Event("trial", "retry requested");
            SceneFlow.ServerReloadActive();
        }

        [Rpc(SendTo.Server)]
        void RequestLobbyRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId) return;
            SceneFlow.ServerReturnToLobby();
        }

        /// <summary>Any client: is the local player the host (decides retry/lobby)?</summary>
        public bool LocalIsHost => NetworkManager != null && NetworkManager.IsHost;
    }
}
