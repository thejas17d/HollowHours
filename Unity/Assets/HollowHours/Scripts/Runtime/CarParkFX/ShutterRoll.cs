using UnityEngine;

namespace HollowHours.CarParkFX
{
    /// <summary>
    /// On <c>Exit/Shutter</c> (owner: carpark-art). The trial logic lifts the shutter root along its local +Y; a real
    /// roller shutter coils into the lintel instead of sliding up through the floor above. This keeps the curtain's
    /// top edge fixed at the lintel and squashes the slats from below as the root rises, so nothing pokes through the
    /// deck above or shows outside the facade.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class ShutterRoll : MonoBehaviour
    {
        [Tooltip("The slat mesh (pivot at its bottom edge, child of this root).")]
        public Transform curtain;
        [Tooltip("Closed curtain height (opening height).")]
        public float height = 2.4f;
        [Tooltip("Rolled-up remainder (the bottom bar + a slat or two).")]
        public float minScale = 0.06f;

        Vector3 _base;
        bool _init;

        void Start()
        {
            _base = transform.localPosition;
            _init = true;
        }

        void LateUpdate()
        {
            if (!_init || curtain == null) return;
            float lift = Vector3.Dot(transform.localPosition - _base, transform.localRotation * Vector3.up);
            float s = Mathf.Clamp((height - Mathf.Max(0f, lift)) / height, minScale, 1f);
            var sc = curtain.localScale;
            if (Mathf.Abs(sc.y - s) > 1e-4f) { sc.y = s; curtain.localScale = sc; }
        }
    }
}
