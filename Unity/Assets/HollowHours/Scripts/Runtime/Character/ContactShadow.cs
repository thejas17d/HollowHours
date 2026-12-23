using UnityEngine;

namespace HollowHours.Character
{
    /// <summary>
    /// Soft contact shadow under a character (owner: character). Our scenes light characters with probes only (no
    /// realtime shadows on phones), so bodies looked pasted on the floor. A single quad on the ground under the hips,
    /// aligned to the ground normal (one raycast per frame), shaded by HollowHours/ContactShadow with four soft blobs:
    /// hips, both feet and the head (for crawling / lying poses). Blobs fade with their height above the ground, so a
    /// jump lifts the feet out of their shadow. The raycast ignores the character's own colliders (CharacterController).
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(210)]
    public sealed class ContactShadow : MonoBehaviour
    {
        [SerializeField] Renderer quad;
        [SerializeField] Animator animator;
        [SerializeField] float hipRadius = 0.42f, footRadius = 0.16f, headRadius = 0.3f;
        [SerializeField] float fadeHeight = 0.9f;
        [SerializeField] LayerMask groundMask = Physics.DefaultRaycastLayers;

        Transform _hips, _lf, _rf, _head, _lt, _rt;
        MaterialPropertyBlock _mpb;
        readonly RaycastHit[] _hits = new RaycastHit[6];
        static readonly int B0 = Shader.PropertyToID("_HHBlob0"), B1 = Shader.PropertyToID("_HHBlob1"),
                            B2 = Shader.PropertyToID("_HHBlob2"), B3 = Shader.PropertyToID("_HHBlob3"),
                            BF = Shader.PropertyToID("_HHBlobFade");
        bool _visible = true;

        public void SetVisible(bool on) { _visible = on; if (quad != null) quad.enabled = on; }

#if UNITY_EDITOR
        public void EditorSetup(Renderer r, Animator a) { quad = r; animator = a; }
#endif

        /// <summary>Editor tools: initialise (if needed) and place the shadow for the current pose.</summary>
        public void Refresh()
        {
            if (_mpb == null) Awake();
            LateUpdate();
        }

        void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            if (animator != null && animator.isHuman)
            {
                _hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                _lf = animator.GetBoneTransform(HumanBodyBones.LeftFoot); _rf = animator.GetBoneTransform(HumanBodyBones.RightFoot);
                _lt = animator.GetBoneTransform(HumanBodyBones.LeftToes); _rt = animator.GetBoneTransform(HumanBodyBones.RightToes);
                _head = animator.GetBoneTransform(HumanBodyBones.Head);
            }
            _mpb = new MaterialPropertyBlock();
            if (quad != null) quad.transform.SetParent(transform, true);
        }

        bool Ground(Vector3 from, out Vector3 point, out Vector3 normal)
        {
            int n = Physics.RaycastNonAlloc(from + Vector3.up * 0.6f, Vector3.down, _hits, 3.5f, groundMask, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue; point = from; normal = Vector3.up; bool ok = false;
            var root = transform.root;
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (h.collider == null || h.collider.transform.IsChildOf(root)) continue;   // own CharacterController / ragdoll
                if (h.distance < best) { best = h.distance; point = h.point; normal = h.normal; ok = true; }
            }
            return ok;
        }

        void LateUpdate()
        {
            if (quad == null || _hips == null) return;
            if (!_visible) return;
            var hp = _hips.position;
            if (!Ground(new Vector3(hp.x, transform.position.y + 0.3f, hp.z), out var g, out var n))
            {
                g = new Vector3(hp.x, transform.position.y, hp.z); n = Vector3.up;
            }
            if (n.y < 0.6f) n = Vector3.up;
            var qt = quad.transform;
            qt.SetPositionAndRotation(g + n * 0.012f, Quaternion.FromToRotation(Vector3.up, n));
            float gy = g.y;
            Vector3 Foot(Transform f, Transform t) => t != null ? (f.position + t.position) * 0.5f : f.position;
            var lf = _lf != null ? Foot(_lf, _lt) : hp; var rf = _rf != null ? Foot(_rf, _rt) : hp;
            var hd = _head != null ? _head.position : hp;
            float Fade(float y) => Mathf.Clamp01(1f - (y - gy) / fadeHeight);
            _mpb.SetVector(B0, new Vector4(hp.x, gy, hp.z, hipRadius));
            _mpb.SetVector(B1, new Vector4(lf.x, gy, lf.z, footRadius));
            _mpb.SetVector(B2, new Vector4(rf.x, gy, rf.z, footRadius));
            _mpb.SetVector(B3, new Vector4(hd.x, gy, hd.z, headRadius));
            // hips: full while standing (~0.95 m up), so measure from a standing height; head counts only when low (prone)
            _mpb.SetVector(BF, new Vector4(Mathf.Clamp01(1.25f - (hp.y - gy) * 0.45f) * Fade(hp.y - 0.9f),
                                           Fade(lf.y - 0.1f), Fade(rf.y - 0.1f), Mathf.Clamp01(1f - (hd.y - gy - 0.25f) / 0.5f)));
            quad.SetPropertyBlock(_mpb);
        }
    }
}
