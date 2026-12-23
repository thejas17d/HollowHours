using UnityEngine;
using UnityEngine.Rendering;

namespace HollowHours.Character
{
    /// <summary>
    /// Lives on the root of every survivor prefab (Prefabs/Characters/Survivor_XX). Purely visual:
    /// no colliders, no rigidbody. The root is at the feet, +Z forward, metres.
    /// The player owner finds the Animator through this, the camera rig uses EyeAnchor for first person,
    /// and SetFirstPerson hides the head parts (they still cast shadows) so the camera can sit in the head.
    /// Hands: the controller's fingers-only "Hands" layer holds relaxed / gripping / flat finger poses (the mocap has no
    /// finger data); this drives its HandGrip parameter from the Action / UpperBody state tags ("Grip" = hold the handle,
    /// "Fingers" = the clip has its own finger animation, the layer fades out). An optional LODGroup (remote players far
    /// away use LOD1) is pinned to LOD0 in first person.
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
        static readonly int P_HandGrip = Animator.StringToHash("HandGrip");
        static readonly int T_Grip = Animator.StringToHash("Grip");
        static readonly int T_Fingers = Animator.StringToHash("Fingers");
        int _handsLayer = -2, _actionLayer = -1, _upperLayer = -1;
        float _grip, _handsWeight = 1f;

        public string SurvivorId => survivorId;
        public float Height => height;
        public bool IsFirstPerson => _firstPerson;
        public bool IsVisible => _visible;
        public Renderer[] HeadRenderers => headRenderers;
        public Renderer[] BodyRenderers => bodyRenderers;

        /// <summary>Set true (every frame or while it holds) by a system that aims the head/eyes itself (feel's SurvivorIK
        /// look on the local player). CharacterFace then leaves the head alone and only adds saccades on top of the eyes.</summary>
        public bool ExternalLook { get; set; }

        CharacterFace _face;
        /// <summary>Facial life (blinks, eyes, expressions, breathing). Null on prefabs built before wave 3.</summary>
        public CharacterFace Face => _face != null ? _face : (_face = GetComponent<CharacterFace>());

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
            UpdateHands(Time.deltaTime);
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

        /// <summary>Finger layer upkeep (called every frame from Update; public so editor tools can step it).</summary>
        public void UpdateHands(float dt)
        {
            var a = Animator;
            if (a == null || a.runtimeAnimatorController == null || (Application.isPlaying && !a.isActiveAndEnabled)) return;
            if (_handsLayer == -2)
            {
                _handsLayer = a.GetLayerIndex("Hands");
                _actionLayer = a.GetLayerIndex("Action");
                _upperLayer = a.GetLayerIndex("UpperBody");
                bool has = false;
                foreach (var p in a.parameters) if (p.nameHash == P_HandGrip) has = true;
                if (!has) _handsLayer = -1;
            }
            if (_handsLayer < 0) return;
            bool grip = false, authored = false;
            for (int i = 0; i < 2; i++)
            {
                int l = i == 0 ? _actionLayer : _upperLayer;
                if (l < 0) continue;
                var st = a.IsInTransition(l) ? a.GetNextAnimatorStateInfo(l) : a.GetCurrentAnimatorStateInfo(l);
                if (st.tagHash == T_Grip) grip = true;
                if (st.tagHash == T_Fingers) authored = true;
            }
            float k = 1f - Mathf.Exp(-dt * 10f);
            _grip = Mathf.Lerp(_grip, grip ? 1f : 0f, k);
            _handsWeight = Mathf.Lerp(_handsWeight, authored ? 0f : 1f, k);
            a.SetFloat(P_HandGrip, _grip);
            a.SetLayerWeight(_handsLayer, _handsWeight);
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
            var lod = GetComponent<LODGroup>();
            if (lod != null) lod.ForceLOD(fpp ? 0 : -1);
        }

        /// <summary>Shade / spectator: hide (true = show) every renderer of the survivor, shadows included.</summary>
        public void SetVisible(bool visible)
        {
            _visible = visible;
            foreach (var r in headRenderers) if (r != null) r.enabled = visible;
            foreach (var r in bodyRenderers) if (r != null) r.enabled = visible;
            var cs = GetComponent<ContactShadow>();
            if (cs != null) cs.SetVisible(visible);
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
