using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Game
{
    public enum VitalState : byte { Alive = 0, Downed = 1, Dead = 2, Shade = 3 }

    /// <summary>
    /// Server-authoritative life state of one player (GAME_DESIGN §4): Alive → Downed (bleed-out 30 s) → revived once per trial,
    /// the second down is Dead; Dead becomes a Shade (spectator) after a short beat.
    /// Trial hazards call ServerDown / ServerKill on the server. Revive RPCs come from the reviving client (ReviveInteractable).
    /// </summary>
    public class PlayerVitals : NetworkBehaviour
    {
        public const ulong NoClient = ulong.MaxValue;
        public static readonly List<PlayerVitals> All = new List<PlayerVitals>();
        public static PlayerVitals Local { get; private set; }
        /// <summary>Any player's state changed (all clients): (who, previous, current).</summary>
        public static event Action<PlayerVitals, VitalState, VitalState> AnyStateChanged;

        public float bleedOutSeconds = 30f;
        public float reviveHoldSeconds = 4f;
        public float deadToShadeSeconds = 3.5f;
        public float reviveReach = 2.6f;

        readonly NetworkVariable<VitalState> _state = new NetworkVariable<VitalState>(VitalState.Alive);
        readonly NetworkVariable<bool> _reviveUsed = new NetworkVariable<bool>(false);
        readonly NetworkVariable<double> _bleedEnd = new NetworkVariable<double>(0);
        readonly NetworkVariable<float> _bleedPaused = new NetworkVariable<float>(-1f);
        readonly NetworkVariable<ulong> _reviver = new NetworkVariable<ulong>(NoClient);
        readonly NetworkVariable<double> _reviveStart = new NetworkVariable<double>(0);
        readonly NetworkVariable<FixedString64Bytes> _cause = new NetworkVariable<FixedString64Bytes>();

        double _deadAt;
        ulong _lastReviver = NoClient;
        double _lastReviveStart;

        public event Action<VitalState, VitalState> Changed;

        public VitalState State => _state.Value;
        public bool ReviveUsed => _reviveUsed.Value;
        public bool IsAliveOrDowned => _state.Value == VitalState.Alive || _state.Value == VitalState.Downed;
        public bool IsAlive => _state.Value == VitalState.Alive;
        public string Cause => _cause.Value.ToString();
        public bool BeingRevived => _reviver.Value != NoClient;
        public ulong ReviverClientId => _reviver.Value;
        double Now => NetworkManager != null ? NetworkManager.ServerTime.Time : 0;

        public float BleedRemaining
        {
            get
            {
                if (_state.Value != VitalState.Downed) return 0f;
                if (_bleedPaused.Value >= 0f) return _bleedPaused.Value;
                return (float)Math.Max(0.0, _bleedEnd.Value - Now);
            }
        }

        public float ReviveProgress => BeingRevived ? Mathf.Clamp01((float)((Now - _reviveStart.Value) / reviveHoldSeconds)) : 0f;

        public static PlayerVitals ForClient(ulong clientId)
        {
            foreach (var v in All) if (v != null && v.OwnerClientId == clientId) return v;
            return null;
        }

        public static int CountAliveOrDowned()
        {
            int n = 0;
            foreach (var v in All) if (v != null && v.IsAliveOrDowned) n++;
            return n;
        }

        public static int CountAlive()
        {
            int n = 0;
            foreach (var v in All) if (v != null && v.IsAlive) n++;
            return n;
        }

        public override void OnNetworkSpawn()
        {
            All.Add(this);
            if (IsOwner) Local = this;
            _state.OnValueChanged += OnState;
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            if (Local == this) Local = null;
            _state.OnValueChanged -= OnState;
        }

        void OnState(VitalState prev, VitalState now)
        {
            Changed?.Invoke(prev, now);
            AnyStateChanged?.Invoke(this, prev, now);
        }

        string Who => $"client{OwnerClientId}";

        // ------------------------------------------------------------------ server API
        /// <summary>Knock the player down (hazard). A player whose revive is already used dies instead.</summary>
        public void ServerDown(string cause)
        {
            if (!IsServer || _state.Value != VitalState.Alive) return;
            if (_reviveUsed.Value) { ServerKill(cause + " (second down)"); return; }
            _cause.Value = Trunc(cause);
            _bleedEnd.Value = Now + bleedOutSeconds;
            _bleedPaused.Value = -1f;
            _reviver.Value = NoClient;
            _state.Value = VitalState.Downed;
            HollowHours.Net.NetLog.Event("vitals", $"{Who} DOWNED cause='{cause}'");
        }

        /// <summary>Kill outright (no revive): fell, left behind, crash, bled out.</summary>
        public void ServerKill(string cause)
        {
            if (!IsServer || _state.Value == VitalState.Dead || _state.Value == VitalState.Shade) return;
            _cause.Value = Trunc(cause);
            _reviver.Value = NoClient;
            _bleedPaused.Value = -1f;
            _deadAt = Now;
            _state.Value = VitalState.Dead;
            HollowHours.Net.NetLog.Event("vitals", $"{Who} DEAD cause='{cause}'");
        }

        public void ServerRevive()
        {
            if (!IsServer || _state.Value != VitalState.Downed) return;
            _reviveUsed.Value = true;
            _reviver.Value = NoClient;
            _bleedPaused.Value = -1f;
            _state.Value = VitalState.Alive;
            HollowHours.Net.NetLog.Event("vitals", $"{Who} REVIVED (revive used)");
        }

        static FixedString64Bytes Trunc(string s)
        {
            s ??= "";
            if (System.Text.Encoding.UTF8.GetByteCount(s) > 60) s = s.Substring(0, Math.Min(s.Length, 20));
            return new FixedString64Bytes(s);
        }

        void Update()
        {
            if (!IsSpawned || !IsServer) return;
            switch (_state.Value)
            {
                case VitalState.Downed:
                    if (BeingRevived)
                    {
                        var r = ForClient(_reviver.Value);
                        if (r == null || !r.IsAlive || (r.transform.position - transform.position).magnitude > reviveReach + 0.6f)
                            ServerCancelRevive();
                    }
                    else if (Now >= _bleedEnd.Value) ServerKill("bled out");
                    break;
                case VitalState.Dead:
                    if (Now - _deadAt >= deadToShadeSeconds)
                    {
                        _state.Value = VitalState.Shade;
                        HollowHours.Net.NetLog.Event("vitals", $"{Who} SHADE");
                    }
                    break;
            }
        }

        void ServerCancelRevive()
        {
            if (!BeingRevived) return;
            _bleedEnd.Value = Now + Math.Max(0f, _bleedPaused.Value);
            _bleedPaused.Value = -1f;
            _reviver.Value = NoClient;
        }

        // ------------------------------------------------------------------ revive RPCs (sent by the reviving client)
        [Rpc(SendTo.Server)]
        public void BeginReviveRpc(RpcParams p = default)
        {
            ulong who = p.Receive.SenderClientId;
            if (_state.Value != VitalState.Downed) return;
            if (BeingRevived && _reviver.Value != who) return;
            var r = ForClient(who);
            if (r == null || r == this || !r.IsAlive) return;
            if ((r.transform.position - transform.position).magnitude > reviveReach + 0.6f) return;
            if (!BeingRevived) _bleedPaused.Value = BleedRemaining;
            _reviver.Value = who;
            _reviveStart.Value = Now;
            _lastReviver = who; _lastReviveStart = Now;
            HollowHours.Net.NetLog.Event("vitals", $"{Who} revive started by client{who}");
        }

        [Rpc(SendTo.Server)]
        public void CancelReviveRpc(RpcParams p = default)
        {
            if (_reviver.Value == p.Receive.SenderClientId) ServerCancelRevive();
        }

        [Rpc(SendTo.Server)]
        public void CompleteReviveRpc(RpcParams p = default)
        {
            ulong who = p.Receive.SenderClientId;
            if (_state.Value != VitalState.Downed || _lastReviver != who) return;
            if (Now - _lastReviveStart < reviveHoldSeconds - 0.5) return;
            var r = ForClient(who);
            if (r == null || !r.IsAlive) return;
            ServerRevive();
        }
    }
}
