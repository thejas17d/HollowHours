using UnityEngine;

namespace HollowHours
{
    /// Keeps rain emitters centred on the active camera horizontally (their height stays fixed).
    /// Re-acquires Camera.main whenever the current target is gone, disabled or no longer the main camera
    /// (the player's CameraRig provides the main camera at runtime; spectate/FPP/TPP switches are handled).
    public class FollowXZ : MonoBehaviour
    {
        Camera cam;

        void LateUpdate()
        {
            if (cam == null || !cam.isActiveAndEnabled || !cam.CompareTag("MainCamera"))
            {
                cam = Camera.main;
                if (cam == null) return;
            }
            var t = cam.transform.position;
            var p = transform.position;
            p.x = t.x; p.z = t.z;
            transform.position = p;
        }
    }
}
