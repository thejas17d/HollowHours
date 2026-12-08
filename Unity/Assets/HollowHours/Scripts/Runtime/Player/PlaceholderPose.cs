// Hollow Hours — poses the placeholder mannequin (used until real survivors exist): squashes with the capsule
// (crouch), lies down when Downed, and leans a little into acceleration. Harmless on real survivors (not attached).
using UnityEngine;

namespace HollowHours.Player
{
    [DefaultExecutionOrder(-300)] // before CameraRig.LateUpdate reads the eye anchor
    public class PlaceholderPose : MonoBehaviour
    {
        PlayerMotor _motor;
        Vector3 _lean; Vector3 _lastVel;
        float _down;

        void Start() { _motor = GetComponentInParent<PlayerMotor>(); }

        void LateUpdate()
        {
            if (_motor == null) return;
            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            float k = Mathf.Clamp(_motor.CurrentHeight / Mathf.Max(0.1f, _motor.standHeight), 0.3f, 1f);
            bool downed = _motor.Mode == MoveMode.Downed;
            _down = Mathf.MoveTowards(_down, downed ? 1f : 0f, dt * 2.5f);
            var v = _motor.Velocity; v.y = 0;
            var acc = (v - _lastVel) / dt; _lastVel = v;
            var localAcc = transform.parent != null ? transform.parent.InverseTransformDirection(acc) : acc;
            _lean = Vector3.Lerp(_lean, Vector3.ClampMagnitude(localAcc * 0.9f, 7f) + new Vector3(0, 0, _motor.PlanarSpeed * 1.2f), 1f - Mathf.Exp(-8f * dt));
            float squash = downed ? 1f : k;
            transform.localScale = new Vector3(1f, Mathf.Lerp(squash, 1f, _down), 1f);
            transform.localRotation = Quaternion.Euler(Mathf.Lerp(_lean.z, 82f, _down), 0f, -_lean.x);
            transform.localPosition = new Vector3(0f, Mathf.Lerp(0f, 0.3f, _down), 0f);
        }
    }
}
