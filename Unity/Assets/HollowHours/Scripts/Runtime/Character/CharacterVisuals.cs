using UnityEngine;
using UnityEngine.Rendering;

namespace HollowHours.Character
{
    /// <summary>
    /// Lives on the root of every survivor prefab (Prefabs/Characters/Survivor_XX). Purely visual:
    /// no colliders, no rigidbody. The root is at the feet, +Z forward, metres.
    /// The player owner finds the Animator through this, the camera rig uses EyeAnchor for first person,
    /// and SetFirstPerson hides the head parts (they still cast shadows) so the camera can sit in the head.
    /// All references are filled by CharacterBuilder (editor); the getters fall back to a search if missing.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CharacterVisuals : MonoBehaviour
    {
        [SerializeField] string survivorId = "";
        [SerializeField] Animator animator;
        [SerializeField] Transform eyeAnchor;
        [SerializeField] Transform headBone;
        [Tooltip("Head, hair, eyes, brows, lashes, teeth: switched to ShadowsOnly in first person.")]
        [SerializeField] Renderer[] headRenderers = new Renderer[0];
        [Tooltip("Body + clothes + shoes: always visible unless SetVisible(false).")]
        [SerializeField] Renderer[] bodyRenderers = new Renderer[0];
        [Tooltip("Standing height in metres (top of head), for UI / camera framing.")]
        [SerializeField] float height = 1.7f;
        [Tooltip("Now and then play a look-around while standing still (cosmetic, local only).")]
        [SerializeField] bool idleFidgets = true;
        [SerializeField] Vector2 fidgetInterval = new Vector2(9f, 18f);

        bool _firstPerson;
        bool _visible = true;
        float _idleTime, _nextFidget = 12f;
        int _paramsChecked; // 0 unknown, 1 has Speed + Fidget, 2 not
        static readonly int P_Speed = Animator.StringToHash("Speed");
        static readonly int P_Fidget = Animator.StringToHash("Fidget");

        public string SurvivorId => survivorId;
        public float Height => height;
        public bool IsFirstPerson => _firstPerson;
        public bool IsVisible => _visible;
        public Renderer[] HeadRenderers => headRenderers;
        public Renderer[] BodyRenderers => bodyRenderers;

        /// <summary>Humanoid Animator (controller HH_Survivor, applyRootMotion false).</summary>
        public Animator Animator
        {
            get
            {
                if (animator == null) animator = GetComponentInChildren<Animator>(true);
                return animator;
            }
        }

        /// <summary>Humanoid head bone.</summary>
        public Transform HeadBone
        {
            get
            {
                if (headBone == null)
                {
                    var a = Animator;
                    if (a != null && a.isHuman) headBone = a.GetBoneTransform(HumanBodyBones.Head);
                }
                return headBone;
            }
        }

        /// <summary>Between the eyes, child of the head bone, +Z = face forward (world-up aligned in bind pose).</summary>
        public Transform EyeAnchor
        {
            get
            {
                if (eyeAnchor == null)
                {
                    var head = HeadBone;
                    if (head == null) return transform;
                    var go = new GameObject("EyeAnchor");
                    eyeAnchor = go.transform;
                    eyeAnchor.SetParent(head, false);
                    eyeAnchor.position = head.position + transform.up * 0.09f + transform.forward * 0.09f;
                    eyeAnchor.rotation = transform.rotation;
                }
                return eyeAnchor;
            }
        }

        void Awake()
        {
            var a = Animator;
            if (a != null)
            {
                a.applyRootMotion = false;
                a.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            }
        }

        void Update()
        {
            if (!idleFidgets || _firstPerson || !_visible) return;
            var a = Animator;
            if (a == null || !a.isActiveAndEnabled || a.runtimeAnimatorController == null) return;
            if (_paramsChecked == 0)
            {
                bool speed = false, fidget = false;
                foreach (var p in a.parameters) { if (p.nameHash == P_Speed) speed = true; if (p.nameHash == P_Fidget) fidget = true; }
                _paramsChecked = speed && fidget ? 1 : 2;
            }
            if (_paramsChecked != 1) return;
            if (a.GetFloat(P_Speed) < 0.05f && !a.IsInTransition(0) && a.GetCurrentAnimatorStateInfo(0).IsTag("Loco"))
            {
                _idleTime += Time.deltaTime;
                if (_idleTime > _nextFidget)
                {
                    a.SetTrigger(P_Fidget);
                    _idleTime = 0f;
                    _nextFidget = Random.Range(fidgetInterval.x, fidgetInterval.y);
                }
            }
            else _idleTime = 0f;
        }

        /// <summary>
        /// First person: head/hair/eyes/brows/lashes render ShadowsOnly (you keep your shadow and see your own
        /// arms and legs). Third person: everything renders normally.
        /// </summary>
        public void SetFirstPerson(bool fpp)
        {
            _firstPerson = fpp;
            var mode = fpp ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.On;
            foreach (var r in headRenderers)
                if (r != null) r.shadowCastingMode = mode;
            // The local first-person body must keep animating even if its bounds leave the view.
            var a = Animator;
            if (a != null) a.cullingMode = fpp ? AnimatorCullingMode.AlwaysAnimate : AnimatorCullingMode.CullUpdateTransforms;
            foreach (var r in bodyRenderers)
                if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = fpp;
        }

        /// <summary>Shade / spectator: hide (true = show) every renderer of the survivor, shadows included.</summary>
        public void SetVisible(bool visible)
        {
            _visible = visible;
            foreach (var r in headRenderers) if (r != null) r.enabled = visible;
            foreach (var r in bodyRenderers) if (r != null) r.enabled = visible;
        }

#if UNITY_EDITOR
        /// <summary>Editor only: CharacterBuilder fills the references.</summary>
        public void EditorSetup(string id, Animator anim, Transform head, Transform eye, Renderer[] headR, Renderer[] bodyR, float h)
        {
            survivorId = id; animator = anim; headBone = head; eyeAnchor = eye;
            headRenderers = headR; bodyRenderers = bodyR; height = h;
        }
#endif
    }
}
