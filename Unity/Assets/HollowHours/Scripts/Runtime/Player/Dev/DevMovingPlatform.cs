// Hollow Hours — dev only: moves its transform every frame from script (like the Last Train detaching car / a turntable).
using UnityEngine;

namespace HollowHours.Player
{
    public class DevMovingPlatform : MonoBehaviour
    {
        public enum Kind { DetachingCar, Turntable, Shuttle }
        public Kind kind = Kind.DetachingCar;
        [Tooltip("DetachingCar: s(t) = 0.5·a·t² along -Z (Last Train separation).")] public float accel = 0.45f;
        public float maxDistance = 30f;
        public float turnDegPerSec = 20f;
        public float shuttleAmplitude = 3f, shuttlePeriod = 6f;
        public bool running;
        public float T { get; private set; }
        Vector3 _home; Quaternion _homeRot;

        void Awake() { _home = transform.position; _homeRot = transform.rotation; }

        public void ResetPlatform() { T = 0; running = false; transform.SetPositionAndRotation(_home, _homeRot); }

        void Update()
        {
            if (!running) return;
            T += Time.deltaTime;
            switch (kind)
            {
                case Kind.DetachingCar:
                    transform.position = _home + Vector3.back * Mathf.Min(maxDistance, 0.5f * accel * T * T);
                    break;
                case Kind.Turntable:
                    transform.rotation = _homeRot * Quaternion.Euler(0, turnDegPerSec * T, 0);
                    break;
                case Kind.Shuttle:
                    transform.position = _home + Vector3.right * Mathf.Sin(T * Mathf.PI * 2f / shuttlePeriod) * shuttleAmplitude;
                    break;
            }
        }
    }
}
