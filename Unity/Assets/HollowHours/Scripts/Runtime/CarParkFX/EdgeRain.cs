using UnityEngine;

namespace HollowHours.CarParkFX
{
    /// <summary>
    /// Rain for a roofed, open-sided building (owner: carpark-art). A rain box above the camera (the alley's FollowXZ
    /// approach) would fall through the decks, so the rain lives at the open edges instead: each slot is a curtain just
    /// outside an edge, a wind-blown spray that reaches a metre or two onto the deck and splashes on the wet strip
    /// inside the parapet. Every frame the slots move to the open edges nearest the main camera, on the camera's
    /// storey (curtains reach down to the street so you can look over the parapet).
    /// Slot layout (made by CarParkBuilder): slot/Curtain, slot/Spray (+ child Floor = collision plane), slot/Splash.
    /// Particles simulate in world space, so moving a slot never drags falling drops.
    /// </summary>
    public class EdgeRain : MonoBehaviour
    {
        [Tooltip("Edge start / end (x, z; y ignored) in world space.")]
        public Vector3[] edgeA, edgeB;
        [Tooltip("Unit vector pointing from the edge into the building.")]
        public Vector3[] inward;
        public float[] levels = { 0f, 3f, 6f, 9f };
        public float storeyHeight = 3f;
        public Transform[] slots;
        [Tooltip("Slots further than this from their edge are parked (no emission).")]
        public float maxDistance = 26f;
        public float slotLength = 26f;

        Camera _cam;
        readonly int[] _pick = new int[8];
        readonly float[] _dist = new float[8];
        ParticleSystem[][] _ps;

        void OnEnable()
        {
            if (slots == null) return;
            _ps = new ParticleSystem[slots.Length][];
            for (int i = 0; i < slots.Length; i++)
                _ps[i] = slots[i] != null ? slots[i].GetComponentsInChildren<ParticleSystem>(true) : new ParticleSystem[0];
        }

        int LevelOf(float y)
        {
            int lv = 0;
            for (int i = 0; i < levels.Length; i++) if (y >= levels[i] - 1f) lv = i;
            return lv;
        }

        void LateUpdate()
        {
            if (slots == null || edgeA == null || _ps == null) return;
            if (_cam == null || !_cam.isActiveAndEnabled || !_cam.CompareTag("MainCamera"))
            {
                _cam = Camera.main;
                if (_cam == null) return;
            }
            Place(_cam.transform.position);
        }

        /// <summary>Moves the slots to the edges nearest <paramref name="cam"/> (also used by the editor screenshot pass).</summary>
        public void Place(Vector3 cam)
        {
            if (slots == null || edgeA == null) return;
            if (_ps == null || _ps.Length != slots.Length) OnEnable();
            int n = Mathf.Min(slots.Length, _pick.Length);
            for (int k = 0; k < n; k++) { _pick[k] = -1; _dist[k] = float.MaxValue; }
            var c2 = new Vector2(cam.x, cam.z);
            for (int e = 0; e < edgeA.Length; e++)
            {
                float d = DistToEdge(e, c2, out _);
                for (int k = 0; k < n; k++)
                {
                    if (d >= _dist[k]) continue;
                    for (int j = n - 1; j > k; j--) { _dist[j] = _dist[j - 1]; _pick[j] = _pick[j - 1]; }
                    _dist[k] = d; _pick[k] = e;
                    break;
                }
            }
            float floorY = levels[LevelOf(cam.y)];
            for (int k = 0; k < slots.Length; k++)
            {
                var s = slots[k];
                if (s == null) continue;
                int e = k < n ? _pick[k] : -1;
                bool on = e >= 0 && _dist[k] < maxDistance;
                SetEmitting(k, on);
                if (!on) continue;
                DistToEdge(e, c2, out float t);
                Vector3 a = edgeA[e], b = edgeB[e];
                float len = Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
                float half = Mathf.Min(slotLength, len) * 0.5f;
                float u = Mathf.Clamp(t * len, half, len - half);
                var dir = (b - a); dir.y = 0f; dir.Normalize();
                var p = a + dir * u; p.y = floorY;
                // slot frame: +X along the edge, +Z into the building, origin on the edge at the storey floor
                var inw = inward[e]; inw.y = 0f; inw.Normalize();
                var rot = Quaternion.LookRotation(inw, Vector3.up);
                if ((s.position - p).sqrMagnitude > 0.0025f || Quaternion.Angle(s.rotation, rot) > 0.5f) s.SetPositionAndRotation(p, rot);
                // half-length scales the emitter boxes along the edge
                foreach (var ps in _ps[k])
                {
                    var sh = ps.shape;
                    if (sh.shapeType != ParticleSystemShapeType.Box) continue;
                    var sc = sh.scale;
                    if (Mathf.Abs(sc.x - half * 2f) > 0.01f) { sc.x = half * 2f; sh.scale = sc; }
                }
            }
        }

        float DistToEdge(int e, Vector2 c, out float t)
        {
            var a = new Vector2(edgeA[e].x, edgeA[e].z);
            var b = new Vector2(edgeB[e].x, edgeB[e].z);
            var ab = b - a;
            t = Mathf.Clamp01(Vector2.Dot(c - a, ab) / Mathf.Max(1e-4f, ab.sqrMagnitude));
            return Vector2.Distance(c, a + ab * t);
        }

        void SetEmitting(int k, bool on)
        {
            foreach (var ps in _ps[k])
            {
                if (ps.transform.parent != slots[k]) continue;   // sub-emitters follow their parent
                if (on && !ps.isEmitting) ps.Play(true);
                else if (!on && ps.isEmitting) ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
        }
    }
}
