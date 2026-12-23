using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Net
{
    /// <summary>
    /// Network glue on PlayerNet.prefab (= the player owner's PlayerRoot + network components).
    /// Survivor index and display name are server-written from the lobby; locomotion flags are owner-written;
    /// remote players get their animation from the interpolated transform (PlayerAnimatorDriver.ApplyRemote).
    /// Only the owner is locally controlled and gets the camera.
    /// </summary>
    public class PlayerNetSync : NetworkBehaviour
    {
        public static readonly List<PlayerNetSync> All = new List<PlayerNetSync>();
        public static PlayerNetSync Local { get; private set; }

        public readonly NetworkVariable<int> Survivor = new NetworkVariable<int>(0);
        public readonly NetworkVariable<FixedString64Bytes> DisplayNameNV = new NetworkVariable<FixedString64Bytes>();
        public readonly NetworkVariable<int> Slot = new NetworkVariable<int>(0);
        readonly NetworkVariable<byte> _flags = new NetworkVariable<byte>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        const byte FGrounded = 1, FCrouch = 2, FReviving = 4, FBusy = 8;

        public PlayerLink Link { get; private set; }
        public PlayerVitals Vitals { get; private set; }
        public string DisplayName => DisplayNameNV.Value.ToString();
        public bool IsRevivingSomeone => (_flags.Value & FReviving) != 0;

        Vector3 _lastPos, _smoothVel;
        bool _busyHold;

        public static PlayerNetSync Of(GameObject go) => go != null ? go.GetComponentInParent<PlayerNetSync>() : null;

        public static PlayerNetSync ForClient(ulong clientId)
        {
            foreach (var p in All) if (p != null && p.OwnerClientId == clientId) return p;
            return null;
        }

        void Awake()
        {
            Link = new PlayerLink(gameObject);
            Vitals = GetComponent<PlayerVitals>();
        }

        bool _hasInit; string _initName; int _initSurvivor, _initSlot;

        /// <summary>Server, before Spawn: lobby data written into the NetworkVariables in OnNetworkSpawn (sent with the spawn).</summary>
        public void ServerInit(string displayName, int survivor, int slot)
        {
            _hasInit = true; _initName = displayName; _initSurvivor = survivor; _initSlot = slot;
        }

        public override void OnNetworkSpawn()
        {
            if (IsServer && _hasInit)
            {
                Survivor.Value = _initSurvivor;
                DisplayNameNV.Value = new FixedString64Bytes(_initName ?? "");
                Slot.Value = _initSlot;
            }
            All.Add(this);
            name = $"Player_{OwnerClientId}";
            Survivor.OnValueChanged += OnSurvivor;
            if (Vitals != null) Vitals.Changed += OnVitals;
            Link.SetSurvivor(Survivor.Value);
            Link.LocallyControlled = IsOwner;
            _lastPos = transform.position;

            if (IsOwner)
            {
                Local = this;
                RigLink.AttachLocalPlayer(transform);
                RigLink.InputEnabled = true;
                if (NetLaunchArgs.Bot && GetComponent<NetBot>() == null) gameObject.AddComponent<NetBot>();
            }
            ApplyVitals(Vitals != null ? Vitals.State : VitalState.Alive);
            NetLog.Event("spawn", $"player client{OwnerClientId} '{DisplayName}' slot={Slot.Value} survivor={Survivor.Value} owner={IsOwner} pos={transform.position}");
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            Survivor.OnValueChanged -= OnSurvivor;
            if (Vitals != null) Vitals.Changed -= OnVitals;
            if (Local == this)
            {
                Local = null;
                RigLink.Detach();
            }
        }

        void OnSurvivor(int prev, int now)
        {
            Link.SetSurvivor(now);
            ApplyVitals(Vitals != null ? Vitals.State : VitalState.Alive);
            if (IsOwner) RigLink.AttachLocalPlayer(transform); // re-attach: the eye anchor changed with the Visual
            if (IsOwner && SessionService.SurvivorChoice != now && NetLaunchArgs.Survivor < 0) SessionService.SurvivorChoice = now; // the new survivor is who you are now
        }

        void OnVitals(VitalState prev, VitalState now) => ApplyVitals(now);

        void ApplyVitals(VitalState s)
        {
            Link.SetVitals(s == VitalState.Downed, s == VitalState.Dead);
            bool shade = s == VitalState.Shade;
            Link.SetVisible(!shade);
            var cc = Link.Controller;
            if (cc != null) cc.enabled = !shade;
            if (IsOwner)
            {
                Link.SetMode(s == VitalState.Alive ? (_busyHold ? NetMoveMode.Busy : NetMoveMode.Normal)
                           : s == VitalState.Downed ? NetMoveMode.Downed : NetMoveMode.Disabled);
                if (s != VitalState.Alive) SetLocalReviving(false);
            }
        }

        void Update()
        {
            if (!IsSpawned) return;
            if (IsOwner)
            {
                byte f = (byte)((Link.Grounded ? FGrounded : 0) | (Link.Crouching ? FCrouch : 0) | (_flags.Value & FReviving) | (_busyHold ? FBusy : 0));
                if (f != _flags.Value) _flags.Value = f;
                return;
            }
            // Remote: velocity from the interpolated transform drives the animator.
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            var v = (transform.position - _lastPos) / dt;
            _lastPos = transform.position;
            if (v.sqrMagnitude > 400f) v = Vector3.zero; // teleport / spawn
            _smoothVel = Vector3.Lerp(_smoothVel, v, 1f - Mathf.Exp(-10f * dt));
            var local = transform.InverseTransformDirection(_smoothVel);
            Link.ApplyRemote(local, (_flags.Value & FGrounded) != 0, (_flags.Value & FCrouch) != 0);
            Link.SetReviving((_flags.Value & FReviving) != 0);
        }

        // ------------------------------------------------------------------ owner-side helpers used by interactables
        /// <summary>Owner: play an interact animation here and on every other client.</summary>
        public void LocalInteractAnim(InteractAnim anim)
        {
            if (!IsOwner) return;
            if (!Link.UsesPlayerApi) Link.PlayInteract(anim); // the player owner's Interactor already plays it locally
            InteractAnimRpc((byte)anim);
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)] // REVIEW R9
        void InteractAnimRpc(byte anim) => Link.PlayInteract((InteractAnim)anim);

        /// <summary>Owner: kneeling-revive pose on/off (synced through the flags).</summary>
        public void SetLocalReviving(bool on)
        {
            if (!IsOwner) return;
            if (!Link.UsesPlayerApi) Link.SetReviving(on); // Interactor sets it locally for Revive holds
            byte f = _flags.Value;
            f = on ? (byte)(f | FReviving) : (byte)(f & ~FReviving);
            if (f != _flags.Value) _flags.Value = f;
        }

        /// <summary>Owner: holding a control (no movement while held).</summary>
        public void SetLocalBusy(bool on)
        {
            if (!IsOwner || Link.UsesPlayerApi) return; // Interactor owns Busy for the real player
            _busyHold = on;
            if (Vitals == null || Vitals.State == VitalState.Alive) Link.SetMode(on ? NetMoveMode.Busy : NetMoveMode.Normal);
        }

        /// <summary>Server: move this player (spawn fix-ups). Sent to the owner, who owns the transform.</summary>
        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)] // REVIEW R9: only the server moves players
        public void TeleportRpc(Vector3 pos, Quaternion rot) => Link.Teleport(pos, rot);
    }
}
