using System.Collections.Generic;
using HollowHours.Net;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Game
{
    /// <summary>
    /// A dead player watches as a Shade (GAME_DESIGN §4): the camera follows a living teammate (CameraRig.Spectate),
    /// tap / Next cycles between them, and one ping per trial marks a spot that the living can see.
    /// </summary>
    public class ShadeController : NetworkBehaviour
    {
        public float pingRange = 60f;
        public float pingSeconds = 8f;

        readonly NetworkVariable<bool> _pingUsed = new NetworkVariable<bool>(false);

        PlayerVitals _vitals;
        int _index = -1;
        Transform _target;

        public bool IsShade => _vitals != null && _vitals.State == VitalState.Shade;
        public bool PingAvailable => !_pingUsed.Value;
        public Transform Target => _target;
        public static ShadeController Local { get; private set; }

        void Awake() => _vitals = GetComponent<PlayerVitals>();

        public override void OnNetworkSpawn()
        {
            if (IsOwner) Local = this;
            if (_vitals != null) _vitals.Changed += OnVitals;
        }

        public override void OnNetworkDespawn()
        {
            if (Local == this) Local = null;
            if (_vitals != null) _vitals.Changed -= OnVitals;
        }

        void OnVitals(VitalState prev, VitalState now)
        {
            if (!IsOwner) return;
            if (now == VitalState.Shade) { _index = -1; Next(); }
            else if (now == VitalState.Alive) { _target = null; RigLink.AttachLocalPlayer(transform); }
        }

        List<PlayerNetSync> Living()
        {
            var l = new List<PlayerNetSync>();
            foreach (var p in PlayerNetSync.All)
                if (p != null && p.Vitals != null && p.Vitals.IsAliveOrDowned && p.gameObject != gameObject) l.Add(p);
            l.Sort((a, b) => a.OwnerClientId.CompareTo(b.OwnerClientId));
            return l;
        }

        /// <summary>Owner, as a Shade: watch the next living teammate.</summary>
        public void Next()
        {
            if (!IsOwner || !IsShade) return;
            var l = Living();
            if (l.Count == 0) { if (_target == null) RigLink.Spectate(transform); return; }
            _index = (_index + 1) % l.Count;
            _target = l[_index].transform;
            RigLink.Spectate(_target);
            NetLog.Event("shade", $"client{OwnerClientId} spectating client{l[_index].OwnerClientId}");
        }

        public string TargetName => _target != null ? PlayerNetSync.Of(_target.gameObject)?.DisplayName : "";

        void Update()
        {
            if (!IsSpawned || !IsOwner || !IsShade) return;
            // The watched player died / left: move on.
            if (_target == null) Next();
            else
            {
                var v = _target.GetComponent<PlayerVitals>();
                if (v == null || !v.IsAliveOrDowned) { _target = null; Next(); }
            }
        }

        /// <summary>Owner, as a Shade: ping where the camera looks (once per trial).</summary>
        public void Ping()
        {
            if (!IsOwner || !IsShade || _pingUsed.Value) return;
            var cam = RigLink.MainCamera;
            Vector3 point;
            if (cam != null && Physics.Raycast(cam.transform.position, cam.transform.forward, out var hit, pingRange, ~0, QueryTriggerInteraction.Ignore))
                point = hit.point;
            else if (_target != null) point = _target.position + Vector3.up * 1.2f;
            else return;
            PingRpc(point);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)] // REVIEW R9
        void PingRpc(Vector3 point, RpcParams p = default)
        {
            if (_pingUsed.Value || _vitals == null || _vitals.State != VitalState.Shade) return;
            _pingUsed.Value = true;
            NetLog.Event("shade", $"client{OwnerClientId} PING at {point}");
            ShowPingRpc(point);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void ShowPingRpc(Vector3 point)
        {
            var name = PlayerNetSync.Of(gameObject)?.DisplayName ?? "";
            GameHUD.Instance?.ShowPing(point, name, pingSeconds);
        }
    }
}
