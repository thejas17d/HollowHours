using HollowHours.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace HollowHours.Net
{
    /// <summary>
    /// PLACEHOLDER (net-owned) context action used only with the placeholder player: finds the nearest
    /// IInteractable (collider on the same object or a parent) and taps / holds it with the E key.
    /// Same call pattern the player owner's Interactor follows (OnHold(true) → hold → Interact → OnHold(false)).
    /// </summary>
    public class DevInteractor : MonoBehaviour
    {
        public float reach = 1.8f;
        public IInteractable Current { get; private set; }
        public float HoldProgress { get; private set; }

        IInteractable _holding;
        float _holdT;
        readonly Collider[] _hits = new Collider[24];

        void Update()
        {
            Current = FindBest();
            var kb = Keyboard.current;
            bool held = kb != null && kb.eKey.isPressed && DevMotor.InputEnabled;
            bool pressed = kb != null && kb.eKey.wasPressedThisFrame && DevMotor.InputEnabled;

            if (_holding != null)
            {
                if (!held || _holding != Current || !_holding.CanInteract(gameObject)) { EndHold(); return; }
                _holdT += Time.deltaTime;
                HoldProgress = Mathf.Clamp01(_holdT / Mathf.Max(0.01f, _holding.HoldSeconds));
                if (_holdT >= _holding.HoldSeconds)
                {
                    var h = _holding;
                    h.Interact(gameObject);
                    EndHold();
                }
                return;
            }
            if (Current == null || !pressed) return;
            if (Current.HoldSeconds <= 0f) { Current.Interact(gameObject); return; }
            _holding = Current; _holdT = 0; HoldProgress = 0;
            _holding.OnHold(gameObject, true);
        }

        void EndHold()
        {
            if (_holding != null) _holding.OnHold(gameObject, false);
            _holding = null; _holdT = 0; HoldProgress = 0;
        }

        void OnDisable() => EndHold();

        IInteractable FindBest()
        {
            var c = transform.position + Vector3.up * 1.0f;
            int n = Physics.OverlapSphereNonAlloc(c, reach, _hits, ~0, QueryTriggerInteraction.Collide);
            IInteractable best = null; float bestD = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var it = _hits[i].GetComponentInParent<IInteractable>();
                if (it == null || ReferenceEquals(it, GetComponent<IInteractable>())) continue;
                if (!it.CanInteract(gameObject)) continue;
                var p = it.InteractPoint != null ? it.InteractPoint.position : _hits[i].transform.position;
                float d = (p - c).sqrMagnitude;
                if (d < bestD) { bestD = d; best = it; }
            }
            return best;
        }
    }
}
