using System;
using UnityEngine;

namespace HollowHours.Character
{
    /// <summary>
    /// Lives on the root of Prefabs/Characters/Hunter.prefab (the Car Park hunter). Purely visual, like CharacterVisuals:
    /// no colliders, no NavMeshAgent, no AI (the trial logic adds those and drives this). Root at the feet, +Z forward.
    ///
    /// Animator (Animation/HH_Hunter.controller, applyRootMotion off, always animates so the torch keeps moving):
    ///   Speed float m/s (walk 1.6, chase 5.4), Alert bool, Search bool, Strike trigger + StrikeType int
    ///   (0 overhead, 1 sideways), Hit trigger, TurnSpeed float deg/s (+ = turning right; used when Speed is ~0).
    /// The pry-bar is parented to the right hand bone; TorchLight is a spot light on the helmet (child of the head bone),
    /// with TorchBeam (additive fake-volumetric cone) as its child. The torch is ON by default; the beam and the lens glow
    /// follow the light: enabled state, intensity (relative to the authored value) and spot angle (HunterAI narrows it).
    /// StrikeImpact fires on the frame the blow lands (animation event), with the strike type.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class HunterVisuals : MonoBehaviour
    {
        public static readonly int P_Speed = Animator.StringToHash("Speed");
        public static readonly int P_Alert = Animator.StringToHash("Alert");
        public static readonly int P_Search = Animator.StringToHash("Search");
        public static readonly int P_Strike = Animator.StringToHash("Strike");
        public static readonly int P_StrikeType = Animator.StringToHash("StrikeType");
        public static readonly int P_Hit = Animator.StringToHash("Hit");
        public static readonly int P_TurnSpeed = Animator.StringToHash("TurnSpeed");
        public const int StrikeOverhead = 0, StrikeSideways = 1;

        [SerializeField] Animator animator;
        [SerializeField] Transform headBone;
        [SerializeField] Light torch;
        [SerializeField] Renderer torchBeam;
        [Tooltip("Torch on when the hunter spawns.")]
        [SerializeField] bool torchOnAtStart = true;
        [Tooltip("The torch rides on the head, which tips back in the alert / wind-up clips: clamp its pitch (deg, + = up) " +
                 "so the beam stays on the floor ahead (torch-lit detection) instead of sweeping the ceiling.")]
        [SerializeField] Vector2 torchPitchRange = new Vector2(-40f, 8f);
        [SerializeField] Transform pipe;
        [SerializeField] Renderer[] renderers = new Renderer[0];
        [Tooltip("Standing height in metres (top of the helmet).")]
        [SerializeField] float height = 1.95f;

        float _torchIntensity = -1f, _torchAngle = -1f;
        bool _visible = true, _torchOn = true;
        int _lensIndex = -1;
        MaterialPropertyBlock _mpb;
        static readonly int ID_Intensity = Shader.PropertyToID("_Intensity");
        static readonly int ID_BaseColor = Shader.PropertyToID("_BaseColor");
        float _beamBase = -1f;
        Color _lensBase;
        float _lastLensK = -1f;
        Quaternion _torchLocalRot = Quaternion.identity;

        /// <summary>Raised when a strike lands (animation event); argument = StrikeOverhead or StrikeSideways.</summary>
        public event Action<int> StrikeImpact;

        public Animator Animator => animator != null ? animator : animator = GetComponentInChildren<Animator>(true);
        public Transform HeadBone => headBone;
        public Light Torch => torch;
        /// <summary>The additive beam cone under the torch light (may be null).</summary>
        public Renderer TorchBeam => torchBeam;
        public bool TorchOn => _torchOn;
        /// <summary>The pry-bar (child of the right hand bone, origin at the grip).</summary>
        public Transform Pipe => pipe;
        public Renderer[] Renderers => renderers;
        public float Height => height;
        /// <summary>True while a strike state plays on the Action layer.</summary>
        public bool IsStriking => Animator != null && Animator.GetCurrentAnimatorStateInfo(1).IsTag("Strike");

        void Awake()
        {
            var a = Animator;
            if (a != null) { a.applyRootMotion = false; a.cullingMode = AnimatorCullingMode.AlwaysAnimate; }
            if (torch != null) { _torchIntensity = torch.intensity; _torchAngle = torch.spotAngle; _torchLocalRot = torch.transform.localRotation; }
            if (torchBeam != null && torchBeam.sharedMaterial != null && torchBeam.sharedMaterial.HasProperty(ID_Intensity))
                _beamBase = torchBeam.sharedMaterial.GetFloat(ID_Intensity);
            if (renderers.Length > 0 && renderers[0] != null)
            {
                var ms = renderers[0].sharedMaterials;
                for (int i = 0; i < ms.Length; i++)
                    if (ms[i] != null && ms[i].name.StartsWith("hunter_Lens")) { _lensIndex = i; _lensBase = ms[i].GetColor(ID_BaseColor); }
            }
            SetTorch(torchOnAtStart);
        }

        void LateUpdate()
        {
            // beam + lens follow the light, whoever drives it (SetTorch, HunterAI narrowing / strobing, SetVisible)
            if (torch == null) return;
            {
                var tt = torch.transform;
                tt.localRotation = _torchLocalRot;          // authored mount first (an earlier clamp must not accumulate)
                var f = tt.forward;
                float pitch = Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
                float cp = Mathf.Clamp(pitch, torchPitchRange.x, torchPitchRange.y);
                if (!Mathf.Approximately(cp, pitch))
                {
                    var flat = new Vector3(f.x, 0f, f.z);
                    if (flat.sqrMagnitude < 1e-4f) flat = transform.forward;
                    flat.Normalize();
                    var nf = flat * Mathf.Cos(cp * Mathf.Deg2Rad) + Vector3.up * Mathf.Sin(cp * Mathf.Deg2Rad);
                    tt.rotation = Quaternion.LookRotation(nf, Vector3.up);
                }
            }
            bool lit = torch.enabled && torch.intensity > 0.01f && _visible;
            float k = _torchIntensity > 0f ? Mathf.Clamp(torch.intensity / _torchIntensity, 0f, 2f) : 1f;
            if (!lit) k = 0f;
            _mpb ??= new MaterialPropertyBlock();
            if (torchBeam != null)
            {
                torchBeam.enabled = lit;
                if (lit)
                {
                    if (_beamBase >= 0f) { _mpb.Clear(); _mpb.SetFloat(ID_Intensity, _beamBase * k); torchBeam.SetPropertyBlock(_mpb); }
                    float w = _torchAngle > 0f ? Mathf.Tan(torch.spotAngle * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(_torchAngle * 0.5f * Mathf.Deg2Rad) : 1f;
                    torchBeam.transform.localScale = new Vector3(w, w, 1f);
                }
            }
            if (_lensIndex >= 0 && !Mathf.Approximately(k, _lastLensK))
            {
                _lastLensK = k;
                foreach (var r in renderers)
                {
                    if (r == null || r is not SkinnedMeshRenderer || _lensIndex >= r.sharedMaterials.Length) continue;
                    _mpb.Clear(); _mpb.SetColor(ID_BaseColor, Color.Lerp(new Color(0.05f, 0.05f, 0.05f, 1f), _lensBase, Mathf.Clamp01(k)));
                    r.SetPropertyBlock(_mpb, _lensIndex);
                }
            }
        }

        /// <summary>Per-frame locomotion: speed in m/s, mood flags, turn rate in deg/s (+ right) for turning on the spot.</summary>
        public void SetMotion(float speed, bool alert, bool search, float turnSpeed = 0f)
        {
            var a = Animator;
            if (a == null) return;
            a.SetFloat(P_Speed, speed, 0.1f, Time.deltaTime);
            a.SetBool(P_Alert, alert);
            a.SetBool(P_Search, search);
            a.SetFloat(P_TurnSpeed, turnSpeed, 0.15f, Time.deltaTime);
        }

        /// <summary>Swing the pry-bar: StrikeOverhead or StrikeSideways.</summary>
        public void Strike(int type)
        {
            var a = Animator;
            if (a == null) return;
            a.SetInteger(P_StrikeType, type);
            a.SetTrigger(P_Strike);
        }

        /// <summary>Flinch (e.g. hit by a thrown object, dazzled).</summary>
        public void Hit() { if (Animator != null) Animator.SetTrigger(P_Hit); }

        /// <summary>Helmet torch on/off; intensity01 scales the authored intensity (flicker, low battery).</summary>
        public void SetTorch(bool on, float intensity01 = 1f)
        {
            if (torch == null) return;
            if (_torchIntensity < 0f) _torchIntensity = torch.intensity;
            _torchOn = on;
            torch.enabled = on && _visible;
            torch.intensity = _torchIntensity * Mathf.Clamp01(intensity01);
        }

        /// <summary>Hide / show the whole hunter (renderers and torch).</summary>
        public void SetVisible(bool visible)
        {
            foreach (var r in renderers) if (r != null) r.enabled = visible;
            _visible = visible;
            if (torch != null) torch.enabled = visible && _torchOn;
            var cs = GetComponent<ContactShadow>();
            if (cs != null) cs.SetVisible(visible);
        }

        // animation event on the strike clips (CharacterBuilder: "OnStrikeImpact", intParameter = strike type)
        void OnStrikeImpact(int type) => StrikeImpact?.Invoke(type);

#if UNITY_EDITOR
        /// <summary>Editor only: CharacterBuilder fills the references.</summary>
        public void EditorSetup(Animator anim, Transform head, Light torchLight, Transform pipeT, Renderer[] rs, float h, Renderer beam = null)
        {
            animator = anim; headBone = head; torch = torchLight; pipe = pipeT; renderers = rs; height = h; torchBeam = beam;
        }
#endif
    }
}
