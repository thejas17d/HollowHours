using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Trials
{
    public enum TrainControlKind { Breaker = 0, Release6 = 1, Release5 = 2, Brake = 3, Brake2 = 4 }

    /// <summary>
    /// An IInteractable on a Last Train marker (CTRL_Breaker, CTRL_Release_6/5, CTRL_Brake, CTRL_Brake2).
    /// Added at runtime by LastTrainTrial on every client, with a small trigger collider so the Interactor finds it.
    /// All rules live in LastTrainTrial (server-validated).
    /// </summary>
    public class TrainControl : MonoBehaviour, IInteractable
    {
        public TrainControlKind kind;
        public LastTrainTrial trial;
        float _holdStart = -1f;

        public string Prompt => trial != null ? trial.PromptEN(kind) : "";
        public string PromptJP => trial != null ? trial.PromptJP(kind) : "";
        public Transform InteractPoint => transform;
        public float HoldSeconds => trial != null ? trial.HoldSecondsFor(kind) : 0f;
        public InteractAnim Anim => kind == TrainControlKind.Breaker ? InteractAnim.PushHeavy : InteractAnim.PullLever;

        public bool CanInteract(GameObject who) => trial != null && trial.CanUse(kind, who);

        public void OnHold(GameObject who, bool holding)
        {
            if (trial == null) return;
            if (holding) { _holdStart = Time.time; trial.LocalHold(kind, who, true, false); }
            else
            {
                bool finished = _holdStart >= 0f && Time.time - _holdStart >= HoldSeconds - 0.05f;
                _holdStart = -1f;
                trial.LocalHold(kind, who, false, finished);
            }
        }

        public void Interact(GameObject who) { if (trial != null) trial.LocalInteract(kind, who); }

        public static TrainControl Attach(Transform marker, TrainControlKind kind, LastTrainTrial trial)
        {
            if (marker == null) return null;
            var c = marker.GetComponent<TrainControl>();
            if (c == null) c = marker.gameObject.AddComponent<TrainControl>();
            c.kind = kind; c.trial = trial;
            if (marker.GetComponent<Collider>() == null)
            {
                var box = marker.gameObject.AddComponent<BoxCollider>();
                box.isTrigger = true;
                box.size = new Vector3(0.7f, 0.7f, 0.7f);
            }
            return c;
        }
    }
}
