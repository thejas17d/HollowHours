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
        [Tooltip("Alone (no teammate standing): the downed player may get up by themselves after this long; it uses the one revive.")]
        public float selfReviveDelay = 4f;
        public float selfReviveHoldSeconds = 3f;

        readonly NetworkVariable<VitalState> _state = new NetworkVariable<VitalState>(VitalState.Alive);
        readonly NetworkVariable<bool> _reviveUsed = new NetworkVariable<bool>(false);
        readonly NetworkVariable<double> _bleedEnd = new NetworkVariable<double>(0);
        readonly NetworkVariable<float> _bleedPaused = new NetworkVariable<float>(-1f);
        readonly NetworkVariable<ulong> _reviver = new NetworkVariable<ulong>(NoClient);
        readonly NetworkVariable<double> _reviveStart = new NetworkVariable<double>(0);
        readonly NetworkVariable<FixedString64Bytes> _cause = new NetworkVariable<FixedString64Bytes>();
        readonly NetworkVariable<double> _doomAt = new NetworkVariable<double>(0);
        readonly NetworkVariable<double> _downAt = new NetworkVariable<double>(0);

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

        public float ReviveProgress => BeingRevived ? Mathf.Clamp01((float)((Now - _reviveStart.Value) / (SelfReviving ? selfReviveHoldSeconds : reviveHoldSeconds))) : 0f;

        // ---- red light (Grace 0): server-set time of death; clients draw Loop.RedLight while it burns
        /// <summary>Red light over this player (Grace ran out). Stays set after the death so clients can tell how they died.</summary>
        public bool IsDoomed => _doomAt.Value > 0;
        public double DoomAt => _doomAt.Value;
        public float DoomRemaining => IsDoomed ? (float)Math.Max(0.0, _doomAt.Value - Now) : 0f;

        // ---- self revive (nobody left standing to help)
        public bool SelfReviving => BeingRevived && _reviver.Value == OwnerClientId;
        /// <summary>Client check for the HUD: downed, no teammate standing, the short delay is over.</summary>
        public bool CanSelfRevive => _state.Value == VitalState.Downed && !_reviveUsed.Value && !BeingRevived
                                     && NoOtherStanding() && Now - _downAt.Value >= selfReviveDelay - 0.05;
        public float SelfReviveIn => _state.Value == VitalState.Downed ? (float)Math.Max(0.0, _downAt.Value + selfReviveDelay - Now) : 0f;

        bool NoOtherStanding()
        {
            foreach (var v in All) if (v != null && v != this && v.IsAlive) return false;
            return true;
        }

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
            if (IsServer) HollowHours.Net.SessionService.HostResumed += ServerShift;
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            if (Local == this) Local = null;
            _state.OnValueChanged -= OnState;
            HollowHours.Net.SessionService.HostResumed -= ServerShift;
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
            _downAt.Value = Now;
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

        /// <summary>Red light: this player dies in <paramref name="seconds"/> unless already dead (Grace 0). Loop owner only.</summary>
        public void ServerDoom(float seconds)
        {
            if (!IsServer || !IsAliveOrDowned || IsDoomed) return;
            _doomAt.Value = Now + Math.Max(1f, seconds);
            HollowHours.Net.NetLog.Event("vitals", $"{Who} DOOMED (red light, {seconds:0.0}s)");
        }

        /// <summary>Straight to Shade (a survivor already dead before this scene: watches only).</summary>
        public void ServerSetShade(string cause)
        {
            if (!IsServer || _state.Value == VitalState.Shade) return;
            _cause.Value = Trunc(cause);
            _reviver.Value = NoClient;
            _state.Value = VitalState.Shade;
            HollowHours.Net.NetLog.Event("vitals", $"{Who} SHADE ({cause})");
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
            if (IsDoomed && IsAliveOrDowned && Now >= _doomAt.Value) { ServerKill("猶予が尽きた — Grace ran out"); return; }
            switch (_state.Value)
            {
                case VitalState.Downed:
                    if (SelfReviving)
                    {
                        // someone got back on their feet: they can help instead
                        if (!NoOtherStanding()) ServerCancelRevive();
                        else if (Now - _reviveStart.Value >= selfReviveHoldSeconds + CompleteSlack) ServerRevive(); // Complete lost: the hold was never cancelled
                    }
                    else if (BeingRevived)
                    {
                        if (!ReviverValid(_reviver.Value)) ServerCancelRevive();
                        // REVIEW R8: completion is also server-timed, so a lost/rejected Complete can't leave "being revived" stuck
                        else if (Now - _reviveStart.Value >= reviveHoldSeconds + CompleteSlack) ServerRevive();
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

        /// <summary>Seconds after the hold time the server completes a still-valid revive on its own.</summary>
        const double CompleteSlack = 1.0;

        bool ReviverValid(ulong who)
        {
            var r = ForClient(who);
            return r != null && r != this && r.IsAlive && (r.transform.position - transform.position).magnitude <= reviveReach + 0.6f;
        }

        /// <summary>REVIEW R6: the host was backgrounded for <paramref name="d"/> s — keep every deadline where it was.</summary>
        void ServerShift(double d)
        {
            if (!IsServer || !IsSpawned) return;
            if (_bleedEnd.Value > 0) _bleedEnd.Value += d;
            if (_reviveStart.Value > 0) _reviveStart.Value += d;
            if (_doomAt.Value > 0 && IsAliveOrDowned) _doomAt.Value += d;
            if (_downAt.Value > 0) _downAt.Value += d;
            if (_deadAt > 0) _deadAt += d;
            _lastReviveStart += d;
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

        /// <summary>Owner, downed and alone: start / stop getting up by yourself (uses the one revive).</summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        public void SelfReviveRpc(bool begin, RpcParams p = default)
        {
            ulong who = p.Receive.SenderClientId;
            if (who != OwnerClientId || _state.Value != VitalState.Downed) return;
            if (!begin) { if (SelfReviving) ServerCancelRevive(); return; }
            if (BeingRevived || !NoOtherStanding() || Now - _downAt.Value < selfReviveDelay - 0.5) return;
            _bleedPaused.Value = BleedRemaining;
            _reviver.Value = who;
            _reviveStart.Value = Now;
            _lastReviver = who; _lastReviveStart = Now;
            HollowHours.Net.NetLog.Event("vitals", $"{Who} getting up alone");
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        public void CompleteSelfReviveRpc(RpcParams p = default)
        {
            ulong who = p.Receive.SenderClientId;
            if (who != OwnerClientId || _state.Value != VitalState.Downed || !SelfReviving) return;
            if (Now - _reviveStart.Value < selfReviveHoldSeconds - 0.5) return;
            HollowHours.Net.NetLog.Event("vitals", $"{Who} got up alone");
            ServerRevive();
        }

        [Rpc(SendTo.Server)]
        public void CompleteReviveRpc(RpcParams p = default)
        {
            ulong who = p.Receive.SenderClientId;
            if (_state.Value != VitalState.Downed || who == OwnerClientId) return;
            // REVIEW R8: only the reviver whose hold is in progress, still in reach, after (most of) the hold time
            if (!BeingRevived || _reviver.Value != who || !ReviverValid(who)) { if (BeingRevived && _reviver.Value == who) ServerCancelRevive(); return; }
            if (Now - _reviveStart.Value < reviveHoldSeconds - 0.5) return; // early (lag): the server finishes it on time instead
            ServerRevive();
        }
    }
}
