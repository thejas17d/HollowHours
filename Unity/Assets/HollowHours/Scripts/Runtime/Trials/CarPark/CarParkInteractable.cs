using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Trials
{
    /// <summary>
    /// IInteractable for the Car Park: a fuse (1.5 s hold), the shutter panel (2 s hold per fuse), a car window
    /// (1 s hold → alarm) or a can/bottle (tap). Added at runtime on every peer by CarParkTrial; all rules are server-validated there.
    /// </summary>
    public class CarParkInteractable : MonoBehaviour, IInteractable
    {
        public CarParkTrial trial;
        public CarParkTrial.Kind kind;
        public int index;
        float _holdStart = -1f;
        GameObject _who;

        public string Prompt => trial != null ? trial.PromptEN(kind, index, Who) : "";
        public string PromptJP => trial != null ? trial.PromptJP(kind, index, Who) : "";
        public Transform InteractPoint => transform;
        public float HoldSeconds => trial != null ? trial.HoldFor(kind, index, Who) : 0f;
        public InteractAnim Anim => trial != null ? trial.AnimFor(kind) : InteractAnim.PressButton;

        GameObject Who => _who != null ? _who : (HollowHours.Net.PlayerNetSync.Local != null ? HollowHours.Net.PlayerNetSync.Local.gameObject : null);

        public bool CanInteract(GameObject who)
        {
            _who = who;
            return trial != null && trial.CanUse(kind, index, who);
        }

        public void OnHold(GameObject who, bool holding)
        {
            if (trial == null) return;
            _who = who;
            if (holding) { _holdStart = Time.time; trial.LocalHold(kind, index, who, true); }
            else { _holdStart = -1f; trial.LocalHold(kind, index, who, false); }
        }

        public void Interact(GameObject who)
        {
            _who = who;
            if (trial != null) trial.LocalInteract(kind, index, who);
        }
    }
}
