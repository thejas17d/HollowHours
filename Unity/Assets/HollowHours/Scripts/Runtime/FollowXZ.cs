using UnityEngine;

namespace HollowHours
{
    /// Keeps rain emitters centred on the camera horizontally (their height stays fixed).
    public class FollowXZ : MonoBehaviour
    {
        Transform target;
        void LateUpdate()
        {
            if (target == null) { var c = Camera.main; if (c == null) return; target = c.transform; }
            var p = transform.position;
            p.x = target.position.x; p.z = target.position.z;
            transform.position = p;
        }
    }
}
