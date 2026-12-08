// Hollow Hours — feeds the HH_Survivor Animator (parameter contract in docs/ARCHITECTURE.md).
// Owner: values come from PlayerMotor. Remote: net calls ApplyRemote(...) every frame with synced values.
// Only parameters that exist on the controller are written (no warnings while the controller is still being built).
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Player
{
    [DefaultExecutionOrder(60)] // after PlayerMotor, before the Animator evaluates
    [DisallowMultipleComponent]
    public class PlayerAnimatorDriver : MonoBehaviour
    {
        [Tooltip("Smoothing of Speed/MoveX/MoveZ (s). Small: the motor already accelerates smoothly.")]
        public float velocitySmoothing = 0.06f;
        public float turnSmoothing = 0.15f;
        [Tooltip("Grounded must be false this long before the Animator sees it (no flicker on steps).")]
        public float airborneGrace = 0.1f;

        static readonly int P_Speed = Animator.StringToHash("Speed");
        static readonly int P_MoveX = Animator.StringToHash("MoveX");
        static readonly int P_MoveZ = Animator.StringToHash("MoveZ");
        static readonly int P_Grounded = Animator.StringToHash("Grounded");
        static readonly int P_VerticalSpeed = Animator.StringToHash("VerticalSpeed");
        static readonly int P_Crouch = Animator.StringToHash("Crouch");
        static readonly int P_Jump = Animator.StringToHash("Jump");
        static readonly int P_Downed = Animator.StringToHash("Downed");
        static readonly int P_Dead = Animator.StringToHash("Dead");
        static readonly int P_Reviving = Animator.StringToHash("Reviving");
        static readonly int P_Interact = Animator.StringToHash("Interact");
        static readonly int P_InteractType = Animator.StringToHash("InteractType");
        static readonly int P_TurnSpeed = Animator.StringToHash("TurnSpeed");

        Animator _anim;
        PlayerMotor _motor;
        PlayerAvatar _avatar;
        readonly System.Collections.Generic.HashSet<int> _params = new System.Collections.Generic.HashSet<int>();

        Vector3 _localVel, _localVelSmooth, _localVelVel;
        float _turn, _turnSmooth, _turnVel;
        bool _grounded = true, _crouch; float _vy; float _airTimer;
        bool _remoteDriven; float _lastRemoteTime = -10f;
        bool _downed, _dead, _reviving;

        public Animator Animator => _anim;
        public bool Downed => _downed;
        public bool Dead => _dead;

        void Awake()
        {
            _motor = GetComponent<PlayerMotor>();
            _avatar = GetComponent<PlayerAvatar>();
            if (_motor != null) _motor.Jumped += OnJumped;
            Rebind();
        }

        void OnDestroy() { if (_motor != null) _motor.Jumped -= OnJumped; }

        /// <summary>Call after the Visual child changed (PlayerAvatar.SetSurvivor does it).</summary>
        public void Rebind()
        {
            _anim = null;
            if (_avatar != null && _avatar.Visuals != null) _anim = _avatar.Visuals.Animator;
            if (_anim == null)
            {
                foreach (var a in GetComponentsInChildren<Animator>(true)) { if (a.gameObject != gameObject) { _anim = a; break; } }
            }
            _params.Clear();
            if (_anim != null)
            {
                _anim.applyRootMotion = false;
                if (_anim.runtimeAnimatorController != null)
                    foreach (var p in _anim.parameters) _params.Add(p.nameHash);
                // re-apply sticky state on the new animator
                SetBool(P_Downed, _downed); SetBool(P_Dead, _dead); SetBool(P_Reviving, _reviving);
            }
        }

        bool Has(int h) => _anim != null && _params.Contains(h) && _anim.isActiveAndEnabled;
        void SetFloat(int h, float v) { if (Has(h)) _anim.SetFloat(h, v); }
        void SetBool(int h, bool v) { if (Has(h)) _anim.SetBool(h, v); }
        void SetInt(int h, int v) { if (Has(h)) _anim.SetInteger(h, v); }
        void SetTrigger(int h) { if (Has(h)) _anim.SetTrigger(h); }

        void OnJumped() { if (_motor != null && _motor.IsLocallyControlled) SetTrigger(P_Jump); }

        /// <summary>Remote players: net calls this every frame with synced values (velocity in the character's local space).</summary>
        public void ApplyRemote(Vector3 localVelocity, bool grounded, bool crouch)
        {
            _remoteDriven = true; _lastRemoteTime = Time.time;
            bool wasGrounded = _grounded;
            _localVel = localVelocity;
            _vy = localVelocity.y;
            _grounded = grounded; _crouch = crouch;
            if (wasGrounded && !grounded && localVelocity.y > 1.5f) SetTrigger(P_Jump);
        }

        public void SetVitals(bool downed, bool dead)
        {
            _downed = downed; _dead = dead;
            SetBool(P_Downed, downed); SetBool(P_Dead, dead);
            if (dead || downed) SetReviving(false);
        }

        public void PlayInteract(InteractAnim anim)
        {
            SetInt(P_InteractType, (int)anim);
            if (anim != InteractAnim.None) SetTrigger(P_Interact);
        }

        public void SetReviving(bool on) { _reviving = on; SetBool(P_Reviving, on); }

        void Update()
        {
            if (_anim == null) return;
            float dt = Time.deltaTime; if (dt <= 0f) return;
            bool remote = _remoteDriven && Time.time - _lastRemoteTime < 0.5f;
            if (!remote && _motor != null)
            {
                var v = _motor.Velocity;
                _localVel = transform.InverseTransformDirection(new Vector3(v.x, 0, v.z));
                _vy = v.y;
                _crouch = _motor.Crouching;
                if (_motor.Grounded) { _grounded = true; _airTimer = 0; }
                else { _airTimer += dt; if (_airTimer >= airborneGrace || v.y > 0.5f) _grounded = false; }
                _turn = _motor.TurnRate;
            }
            else if (remote && _motor != null) _turn = _motor.TurnRate;

            _localVelSmooth = Vector3.SmoothDamp(_localVelSmooth, new Vector3(_localVel.x, 0, _localVel.z), ref _localVelVel, velocitySmoothing, Mathf.Infinity, dt);
            _turnSmooth = Mathf.SmoothDamp(_turnSmooth, Mathf.Clamp(_turn, -720f, 720f), ref _turnVel, turnSmoothing, Mathf.Infinity, dt);
            float speed = new Vector2(_localVelSmooth.x, _localVelSmooth.z).magnitude;
            SetFloat(P_Speed, speed < 0.03f ? 0f : speed);
            SetFloat(P_MoveX, _localVelSmooth.x);
            SetFloat(P_MoveZ, _localVelSmooth.z);
            SetBool(P_Grounded, _grounded);
            SetFloat(P_VerticalSpeed, _vy);
            SetBool(P_Crouch, _crouch);
            SetFloat(P_TurnSpeed, speed < 0.2f ? _turnSmooth : 0f);
        }
    }
}
