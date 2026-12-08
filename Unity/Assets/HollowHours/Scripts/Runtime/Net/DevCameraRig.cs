using UnityEngine;

namespace HollowHours.Net
{
    /// <summary>
    /// PLACEHOLDER (net-owned) camera used only when the player owner's CameraRig prefab is not in Systems:
    /// a plain third-person chase camera with the same calls as CameraRig (AttachLocalPlayer / Detach / Spectate / Shake).
    /// </summary>
    public class DevCameraRig : MonoBehaviour
    {
        public static DevCameraRig Instance { get; private set; }
        public Camera MainCamera { get; private set; }

        Transform _follow, _spectate;
        float _shakeAmp, _shakeEnd;

        void Awake()
        {
            Instance = this;
            MainCamera = GetComponentInChildren<Camera>(true);
            if (MainCamera == null)
            {
                var go = new GameObject("DevMainCamera");
                go.transform.SetParent(transform, false);
                go.tag = "MainCamera";
                MainCamera = go.AddComponent<Camera>();
                MainCamera.nearClipPlane = 0.05f; MainCamera.farClipPlane = 600f; MainCamera.fieldOfView = 62f;
                go.AddComponent<AudioListener>();
            }
        }

        void OnDestroy() { if (Instance == this) Instance = null; }

        public void AttachLocalPlayer(Transform t) { _follow = t; _spectate = null; }
        public void Detach() { _follow = null; _spectate = null; }
        public void Spectate(Transform t) { _spectate = t; }
        public void Shake(float amp, float seconds) { _shakeAmp = amp; _shakeEnd = Time.time + seconds; }

        void LateUpdate()
        {
            var t = _spectate != null ? _spectate : _follow;
            if (t == null || MainCamera == null) return;
            var fwd = t.forward; fwd.y = 0; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            // Train interiors are narrow: sit close behind the shoulder.
            var pivot = t.position + Vector3.up * 1.55f;
            var want = pivot - fwd * 2.2f + Vector3.up * 0.25f + t.right * 0.35f;
            if (Physics.Linecast(pivot, want, out var hit, ~0, QueryTriggerInteraction.Ignore) && hit.transform.root != t.root)
                want = hit.point + (pivot - want).normalized * 0.15f;
            var ct = MainCamera.transform;
            ct.position = Vector3.Lerp(ct.position, want, 1f - Mathf.Exp(-12f * Time.deltaTime));
            ct.rotation = Quaternion.LookRotation(pivot + fwd * 2f - ct.position);
            if (Time.time < _shakeEnd) ct.position += Random.insideUnitSphere * _shakeAmp * 0.05f;
        }
    }
}
