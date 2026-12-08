using System;
using System.Collections.Generic;
using HollowHours.Game;
using HollowHours.Net;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Trials
{
    /// <summary>
    /// Base of every trial (server-authoritative): phase, timer, objective text, Clear/Fail, result card, retry.
    /// Spawned by SceneNet on the server in a trial scene; one per scene (TrialController.Active).
    /// </summary>
    public abstract class TrialController : NetworkBehaviour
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

        public abstract string TrialId { get; }
        public abstract string TitleJP { get; }
        public abstract string TitleEN { get; }
        public abstract int Rank { get; }
        public abstract string SealId { get; }
        public virtual string HouseJP => "糸";
        public virtual string HouseEN => "Thread";

        public TrialState State => _state.Value;
        public int Phase => _phase.Value;
        public bool Finished => _state.Value == TrialState.Cleared || _state.Value == TrialState.Failed;
        public string ObjectiveJP => _objJP.Value.ToString();
        public string ObjectiveEN => _objEN.Value.ToString();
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
                _startTime.Value = ServerNow;
                _state.Value = TrialState.Running;
                NetLog.Event("trial", $"{TrialId} START players={NetworkManager.ConnectedClientsIds.Count}");
                ServerBegin();
            }
        }

        public override void OnNetworkDespawn()
        {
            if (Active == this) { Active = null; ActiveChanged?.Invoke(null); }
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
            ResultRpc(true, jp, en, Elapsed);
        }

        protected void ServerFail(string jp, string en)
        {
            if (!IsServer || Finished) return;
            _endTime.Value = ServerNow;
            _state.Value = TrialState.Failed;
            NetLog.Event("trial", $"{TrialId} FAIL ({en}) in {Clock(Elapsed)}");
            ResultRpc(false, jp, en, Elapsed);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void ResultRpc(bool cleared, string reasonJP, string reasonEN, float seconds)
        {
            var me = PlayerVitals.Local;
            bool survived = me == null || me.IsAliveOrDowned;
            var outcome = GameProgress.ApplyTrialResult(Rank, SealId, cleared, survived);
            NetLog.Event("result", $"{TrialId} cleared={cleared} survived={survived} grace {outcome.GraceBefore}->{outcome.GraceAfter} newSeal={outcome.NewSeal}");
            GameHUD.Instance?.ShowResult(this, cleared, reasonJP, reasonEN, seconds, outcome);
        }

        // ------------------------------------------------------------------ result card buttons (host decides)
        public void RequestRetry() => RequestRetryRpc();
        public void RequestLobby() => RequestLobbyRpc();

        [Rpc(SendTo.Server)]
        void RequestRetryRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId || !Finished) return;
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
