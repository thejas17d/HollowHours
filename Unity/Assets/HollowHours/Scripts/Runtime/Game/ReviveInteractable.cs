using HollowHours.Core;
using HollowHours.Net;
using UnityEngine;

namespace HollowHours.Game
{
    /// <summary>
    /// On PlayerNet: a downed player is an IInteractable for teammates. Hold the context action 4 s to revive
    /// (once per player per trial; PlayerVitals enforces it on the server).
    /// </summary>
    public class ReviveInteractable : MonoBehaviour, IInteractable
    {
        PlayerVitals _vitals;
        Transform _point;
        float _holdStart = -1f;

        void Awake()
        {
            _vitals = GetComponent<PlayerVitals>();
            var p = transform.Find("RevivePoint");
            if (p == null)
            {
                p = new GameObject("RevivePoint").transform;
                p.SetParent(transform, false);
                p.localPosition = new Vector3(0f, 0.35f, 0f);
            }
            _point = p;
        }

        public string Prompt => "Revive " + (PlayerNetSync.Of(gameObject)?.DisplayName ?? "");
        public string PromptJP => "助け起こす";
        public Transform InteractPoint => _point;
        public float HoldSeconds => _vitals != null ? _vitals.reviveHoldSeconds : 4f;
        public InteractAnim Anim => InteractAnim.Revive;

        public bool CanInteract(GameObject who)
        {
            if (_vitals == null || !_vitals.IsSpawned || _vitals.State != VitalState.Downed) return false;
            if (who == null || who == gameObject) return false;
            var me = who.GetComponentInParent<PlayerVitals>();
            if (me == null || !me.IsAlive) return false;
            return !_vitals.BeingRevived || _vitals.ReviverClientId == me.OwnerClientId;
        }

        public void OnHold(GameObject who, bool holding)
        {
            var sync = PlayerNetSync.Of(who);
            if (holding)
            {
                _holdStart = Time.time;
                _vitals.BeginReviveRpc();
                sync?.SetLocalReviving(true);
                sync?.SetLocalBusy(true);
            }
            else
            {
                // A finished hold also ends with OnHold(false): don't cancel what Interact completes.
                bool finished = _holdStart >= 0f && Time.time - _holdStart >= HoldSeconds - 0.05f;
                if (!finished) _vitals.CancelReviveRpc();
                _holdStart = -1f;
                sync?.SetLocalReviving(false);
                sync?.SetLocalBusy(false);
            }
        }

        public void Interact(GameObject who)
        {
            _vitals.CompleteReviveRpc();
            NetLog.Event("revive", $"local player completed revive hold on client{_vitals.OwnerClientId}");
        }
    }
}
