// Hollow Hours — finds the best IInteractable for the local player, handles tap vs hold, Busy mode + interact animation.
// Candidates: colliders near the player (GetComponentInParent<IInteractable>) plus a slow scene scan, so interactables
// placed on empty marker transforms (no collider) work too. Line of sight is checked from the eye.
using System.Collections.Generic;
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Player
{
    [DefaultExecutionOrder(-50)] // after InputHub/CameraRig, before PlayerMotor (sets Busy the same frame)
    [DisallowMultipleComponent]
    public class Interactor : MonoBehaviour
    {
        [Tooltip("Max distance (m) from the player's chest to the InteractPoint.")]
        public float reach = 1.8f;
        [Tooltip("While holding, the player may drift this far before the hold cancels.")]
        public float holdReach = 2.3f;
        [Tooltip("First person: max angle (deg) between the camera aim and the InteractPoint.")]
        public float fppMaxAngle = 38f;
        [Tooltip("Third person: max angle from either the camera aim or the character's facing.")]
        public float tppMaxAngle = 80f;
        public float sceneScanInterval = 1.0f;
        public LayerMask occlusionMask = Physics.DefaultRaycastLayers;
        [Tooltip("Taps lock movement this long so the press/pull animation reads.")]
        public float tapBusySeconds = 0.45f;

        /// <summary>The interactable the HUD should prompt for (null = none).</summary>
        public IInteractable Current { get; private set; }
        public bool IsHolding => _holding != null;
        /// <summary>0..1 while holding.</summary>
        public float HoldProgress => _holding != null && _holding.HoldSeconds > 0 ? Mathf.Clamp01(_holdT / _holding.HoldSeconds) : 0f;
        /// <summary>Raised when Current changes (HUD prompt animation).</summary>
        public event System.Action<IInteractable> CurrentChanged;
        /// <summary>Raised after a tap/hold completed.</summary>
        public event System.Action<IInteractable> Interacted;

        PlayerMotor _motor; PlayerAnimatorDriver _anim;
        readonly List<IInteractable> _scan = new List<IInteractable>();
        readonly HashSet<IInteractable> _cand = new HashSet<IInteractable>();
        readonly Collider[] _overlap = new Collider[32];
        float _nextScan;
        IInteractable _holding; float _holdT;
        float _busyUntil; bool _weSetBusy;

        void Awake()
        {
            _motor = GetComponent<PlayerMotor>();
            _anim = GetComponent<PlayerAnimatorDriver>();
        }

        void OnDisable() { CancelHold(); SetCurrent(null); }

        bool IsLocal => _motor == null || _motor.IsLocallyControlled;

        void Update()
        {
            if (!IsLocal) { if (Current != null) SetCurrent(null); return; }
            var hub = InputHub.Instance;
            float dt = Time.deltaTime;

            // release a tap's short Busy lock
            if (_weSetBusy && _holding == null && Time.time >= _busyUntil) ReleaseBusy();

            if (_holding != null)
            {
                bool still = hub != null && hub.ActionHeld && IsUsable(_holding, holdReach, lenientAngle: true)
                             && _motor != null && _motor.Mode == MoveMode.Busy;
                if (!still) { CancelHold(); }
                else
                {
                    _holdT += dt;
                    if (_holdT >= _holding.HoldSeconds)
                    {
                        var it = _holding;
                        FinishHold();
                        SafeInteract(it);
                    }
                    return;
                }
            }

            bool canUse = _motor == null || _motor.Mode == MoveMode.Normal;
            SetCurrent(canUse ? FindBest() : null);

            if (Current != null && hub != null && hub.ActionPressed && canUse)
            {
                var it = Current;
                if (it.HoldSeconds <= 0f)
                {
                    if (it.Anim != InteractAnim.None)
                    {
                        if (_anim != null) _anim.PlayInteract(it.Anim);
                        SetBusy(tapBusySeconds, PointOf(it));
                    }
                    SafeInteract(it);
                }
                else StartHold(it);
            }
        }

        // ---------------------------------------------------------------- hold
        void StartHold(IInteractable it)
        {
            _holding = it; _holdT = 0f;
            PlayerHaptics.Play(HapticKind.Tick);
            SetBusy(float.MaxValue, PointOf(it));
            if (_anim != null)
            {
                if (it.Anim == InteractAnim.Revive) _anim.SetReviving(true);
                else _anim.PlayInteract(it.Anim);
            }
            try { it.OnHold(gameObject, true); } catch (System.Exception e) { Debug.LogException(e); }
        }

        void FinishHold()
        {
            var it = _holding; _holding = null; _holdT = 0f;
            if (_anim != null && it.Anim == InteractAnim.Revive) _anim.SetReviving(false);
            try { it.OnHold(gameObject, false); } catch (System.Exception e) { Debug.LogException(e); }
            ReleaseBusy();
        }

        /// <summary>Cancel a running hold (e.g. the player was downed). Safe to call anytime.</summary>
        public void CancelHold()
        {
            if (_holding == null) return;
            FinishHold();
        }

        void SafeInteract(IInteractable it)
        {
            PlayerHaptics.Play(HapticKind.Click);
            try { it.Interact(gameObject); } catch (System.Exception e) { Debug.LogException(e); }
            Interacted?.Invoke(it);
        }

        void SetBusy(float seconds, Vector3 face)
        {
            if (_motor == null) return;
            if (_motor.Mode == MoveMode.Normal) { _motor.Mode = MoveMode.Busy; _weSetBusy = true; }
            _busyUntil = seconds == float.MaxValue ? float.MaxValue : Time.time + seconds;
            _motor.FaceTarget = face;
        }

        void ReleaseBusy()
        {
            if (_motor != null)
            {
                _motor.FaceTarget = null;
                // only undo our own Busy (net may have set Downed meanwhile)
                if (_weSetBusy && _motor.Mode == MoveMode.Busy) _motor.Mode = MoveMode.Normal;
            }
            _weSetBusy = false;
        }

        // ---------------------------------------------------------------- selection
        void SetCurrent(IInteractable it)
        {
            if (ReferenceEquals(Current, it)) return;
            Current = it;
            CurrentChanged?.Invoke(it);
        }

        static Vector3 PointOf(IInteractable it)
        {
            var t = it.InteractPoint;
            if (t != null) return t.position;
            return it is Component c && c != null ? c.transform.position : Vector3.zero;
        }

        static bool Alive(IInteractable it) => it != null && !(it is Object o && o == null);

        Vector3 Chest => transform.position + Vector3.up * (_motor != null ? Mathf.Max(0.35f, _motor.CurrentHeight * 0.62f) : 1.1f);

        IInteractable FindBest()
        {
            _cand.Clear();
            Vector3 chest = Chest;
            int n = Physics.OverlapSphereNonAlloc(chest, reach + 0.6f, _overlap, Physics.AllLayers, QueryTriggerInteraction.Collide);
            for (int i = 0; i < n; i++)
            {
                var c = _overlap[i];
                if (c == null || c.transform.IsChildOf(transform)) continue;
                var it = c.GetComponentInParent<IInteractable>();
                if (it != null) _cand.Add(it);
            }
            if (Time.time >= _nextScan)
            {
                _nextScan = Time.time + sceneScanInterval;
                _scan.Clear();
                foreach (var mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude))
                    if (mb is IInteractable it && !mb.transform.IsChildOf(transform)) _scan.Add(it);
            }
            for (int i = 0; i < _scan.Count; i++)
            {
                var it = _scan[i];
                if (!Alive(it)) continue;
                if ((PointOf(it) - chest).sqrMagnitude <= (reach + 0.6f) * (reach + 0.6f)) _cand.Add(it);
            }

            IInteractable best = null; float bestScore = float.MaxValue;
            foreach (var it in _cand)
            {
                if (!IsUsable(it, reach, lenientAngle: false, score: out float s)) continue;
                if (ReferenceEquals(it, Current)) s -= 0.35f; // hysteresis: keep the prompt stable
                if (s < bestScore) { bestScore = s; best = it; }
            }
            return best;
        }

        bool IsUsable(IInteractable it, float maxDist, bool lenientAngle) => IsUsable(it, maxDist, lenientAngle, out _);

        bool IsUsable(IInteractable it, float maxDist, bool lenientAngle, out float score)
        {
            score = float.MaxValue;
            if (!Alive(it)) return false;
            bool can;
            try { can = it.CanInteract(gameObject); } catch { can = false; }
            if (!can) return false;
            Vector3 p = PointOf(it);
            Vector3 chest = Chest;
            Vector3 d = p - chest;
            // measure reach mostly horizontally (things on the floor / overhead are still "in reach")
            Vector3 flat = new Vector3(d.x, 0, d.z);
            float dist = Mathf.Sqrt(flat.sqrMagnitude + 0.35f * d.y * d.y);
            if (dist > maxDist) return false;

            var rig = CameraRig.Instance;
            bool fpp = rig != null && rig.IsFirstPersonActive && rig.IsAttachedTo(transform);
            Vector3 aim = rig != null && rig.MainCamera != null ? rig.AimForward : transform.forward;
            Vector3 eye = rig != null && rig.MainCamera != null && fpp ? rig.MainCamera.transform.position : chest + Vector3.up * 0.45f;
            Vector3 toP = (p - eye).normalized;
            float aimAngle = Vector3.Angle(aim, toP);
            float bodyAngle = flat.sqrMagnitude > 0.0025f ? Vector3.Angle(transform.forward, flat) : 0f;
            if (lenientAngle) { /* holding: only distance + LOS matter */ }
            else if (fpp) { if (aimAngle > fppMaxAngle && dist > 0.6f) return false; }
            else
            {
                float flatAim = Vector3.Angle(new Vector3(aim.x, 0, aim.z), flat);
                if (flatAim > tppMaxAngle && bodyAngle > tppMaxAngle && dist > 0.6f) return false;
            }

            // line of sight (ignore our own colliders and the interactable's own colliders)
            Vector3 from = fpp ? eye : chest + Vector3.up * 0.4f;
            Vector3 dir = p - from; float len = dir.magnitude;
            if (len > 0.05f && Physics.Raycast(from, dir / len, out var hit, len - 0.05f, occlusionMask, QueryTriggerInteraction.Ignore))
            {
                bool own = hit.collider.transform.IsChildOf(transform);
                bool target = it is Component comp && comp != null && (hit.collider.transform.IsChildOf(comp.transform) || comp.transform.IsChildOf(hit.collider.transform));
                if (!own && !target && hit.distance < len - 0.12f) return false;
            }

            float angleTerm = fpp ? aimAngle / fppMaxAngle : Mathf.Min(Vector3.Angle(new Vector3(aim.x, 0, aim.z), flat), bodyAngle) / tppMaxAngle;
            score = dist / maxDist + angleTerm * 0.8f;
            return true;
        }

#if UNITY_EDITOR
        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1, 0.8f, 0.2f, 0.5f);
            Gizmos.DrawWireSphere(Chest, reach);
        }
#endif
    }
}
