// Hollow Hours — feeds the HH_Survivor Animator (parameter contract in docs/ARCHITECTURE.md; state machine built by
// SurvivorControllerBuilder). Owner: values come from PlayerMotor. Remote: net calls ApplyRemote(...) every frame with
// synced values. Only parameters that exist on the controller are written (no warnings while it is being rebuilt).
// Also drives SurvivorIK on the Visual (foot placement on slopes/steps, landing knee dip, lean into turns/acceleration,
// head look toward the camera aim) and the landing haptics of the local player.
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
        public float airborneGrace = 0.06f;

        [Tooltip("Turning on the spot faster than this (deg/s) plays small steps (walk cycle at turnRate × turnStepSpeedPerDeg m/s).")]
        public float turnStepMinRate = 70f, turnStepSpeedPerDeg = 0.0028f;

        [Tooltip("Third person: feed the forward clips with the speed while the body faces the move (no back-pedal flash in pivots).")]
        public bool tppForwardOnly = true;

        [Header("Procedural (SurvivorIK)")]
        public bool footIK = true;
        [Tooltip("Procedural balance arms during jumps (SurvivorIK): replaces the UAL jump's arms-over-the-head swing.")]
        public bool airArms = true;
        [Tooltip("Seconds the arms stay in the brace pose after touch-down before handing back to the clip.")]
        public float armLandHold = 0.15f;
        [Tooltip("Bank into turns: degrees per (m/s² of sideways acceleration).")]
        public float leanPerLateralAccel = 0.85f;
        [Tooltip("Lean forward when speeding up / back when braking: degrees per m/s².")]
        public float leanPerForwardAccel = 0.45f;
        public float maxLeanRoll = 9f, maxLeanPitch = 6f;
        public float leanSmoothing = 0.12f;
        [Tooltip("Landing knee dip: downward speed (m/s) given to the hips per landing kind (soft scales with impact).")]
        public float dipSoft = 0.45f, dipLight = 1.0f, dipHeavy = 0.6f;
        [Tooltip("Third person: the head turns toward where the camera looks.")]
        public bool lookAtAim = true;
        [Range(0f, 1f)] public float lookWeight = 0.65f;

        static readonly int P_Speed = Animator.StringToHash("Speed");
        static readonly int P_MoveX = Animator.StringToHash("MoveX");
        static readonly int P_MoveZ = Animator.StringToHash("MoveZ");
        static readonly int P_Grounded = Animator.StringToHash("Grounded");
        static readonly int P_VerticalSpeed = Animator.StringToHash("VerticalSpeed");
        static readonly int P_Crouch = Animator.StringToHash("Crouch");
        static readonly int H_Roll = Animator.StringToHash("Roll");
        static readonly int P_Jump = Animator.StringToHash("Jump");
        static readonly int P_JumpKind = Animator.StringToHash("JumpKind");
        static readonly int P_LandKind = Animator.StringToHash("LandKind");
        static readonly int P_Downed = Animator.StringToHash("Downed");
        static readonly int P_Dead = Animator.StringToHash("Dead");
        static readonly int P_Reviving = Animator.StringToHash("Reviving");
        static readonly int P_Interact = Animator.StringToHash("Interact");
        static readonly int P_InteractType = Animator.StringToHash("InteractType");
        static readonly int P_TurnSpeed = Animator.StringToHash("TurnSpeed");
        static readonly int S_Roll = Animator.StringToHash("Base.Roll");

        Animator _anim;
        PlayerMotor _motor;
        PlayerAvatar _avatar;
        SurvivorIK _ik;
        HollowHours.Character.CharacterFace _face;   // character's face rig (optional): flinch on hard landings
        readonly System.Collections.Generic.HashSet<int> _params = new System.Collections.Generic.HashSet<int>();

        Vector3 _localVel, _localVelSmooth, _localVelVel;
        float _turn, _turnSmooth, _turnVel;
        bool _grounded = true, _crouch; float _vy; float _airTimer; float _armHold; bool _legJump;
        bool _remoteDriven; float _lastRemoteTime = -10f;
        bool _downed, _dead, _reviving;
        // lean
        Vector3 _lastVel; float _roll, _pitch, _rollVel, _pitchVel; bool _velInit;
        // remote air tracking (landing kind from the synced transform)
        bool _remoteWasGrounded = true; float _remotePeakY;

        public Animator Animator => _anim;
        public SurvivorIK IK => _ik;
        public bool Downed => _downed;
        public bool Dead => _dead;
        /// <summary>What the Animator currently sees (after the airborne grace) — diagnostics / motion lab.</summary>
        public bool AnimGrounded => _grounded;
        public float LeanRoll => _roll;
        public float LeanPitch => _pitch;

        void Awake()
        {
            _motor = GetComponent<PlayerMotor>();
            _avatar = GetComponent<PlayerAvatar>();
            if (_motor != null) { _motor.Jumped += OnJumped; _motor.JumpStarted += OnJumpStarted; _motor.LandedInfo += OnLanded; }
            Rebind();
        }

        void OnDestroy()
        {
            if (_motor != null) { _motor.Jumped -= OnJumped; _motor.JumpStarted -= OnJumpStarted; _motor.LandedInfo -= OnLanded; }
        }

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
            _ik = null;
            _face = GetComponentInChildren<HollowHours.Character.CharacterFace>(true);
            if (_anim != null)
            {
                _anim.applyRootMotion = false;
                if (_anim.runtimeAnimatorController != null)
                    foreach (var p in _anim.parameters) _params.Add(p.nameHash);
                // re-apply sticky state on the new animator
                SetBool(P_Downed, _downed); SetBool(P_Dead, _dead); SetBool(P_Reviving, _reviving);
                if (_anim.isHuman)
                {
                    _ik = _anim.GetComponent<SurvivorIK>();
                    if (_ik == null) _ik = _anim.gameObject.AddComponent<SurvivorIK>();
                    _ik.Setup(_anim, transform, _motor != null ? _motor.groundMask : (LayerMask)Physics.DefaultRaycastLayers);
                }
                if (_motor != null) _motor.RollAvailable = _anim.isActiveAndEnabled && _anim.runtimeAnimatorController != null && _anim.HasState(0, S_Roll);
            }
        }

        bool Has(int h) => _anim != null && _params.Contains(h) && _anim.isActiveAndEnabled;
        void SetFloat(int h, float v) { if (Has(h)) _anim.SetFloat(h, v); }
        void SetBool(int h, bool v) { if (Has(h)) _anim.SetBool(h, v); }
        void SetInt(int h, int v) { if (Has(h)) _anim.SetInteger(h, v); }
        void SetTrigger(int h) { if (Has(h)) _anim.SetTrigger(h); }

        bool LocalOwner => _motor != null && _motor.IsLocallyControlled;

        void OnJumpStarted(JumpKind kind)
        {
            if (!LocalOwner) return;
            SetInt(P_JumpKind, (int)kind);
            SetInt(P_LandKind, 0);
            SetTrigger(P_Jump);
            // the Animator leaves the ground with the jump (standing jumps: during the crouch already, so JumpStand
            // isn't cut short by the "grounded -> locomotion" transition)
            _grounded = false; _airTimer = airborneGrace;
            SetBool(P_Grounded, false);
        }

        void OnJumped()
        {
            // take-off: nothing extra for the owner (JumpStarted already fired the trigger)
        }

        void OnLanded(LandInfo info)
        {
            if (!LocalOwner) return;
            ApplyLanding(info.Kind, info.Impact);
            if (info.Kind == LandKind.Light) PlayerHaptics.Play(HapticKind.Click);
            else if (info.Kind == LandKind.Heavy || info.Kind == LandKind.Roll) PlayerHaptics.Play(HapticKind.Heavy);
        }

        void ApplyLanding(LandKind kind, float impact)
        {
            SetInt(P_LandKind, (int)kind);
            // a Jump trigger that found no transition (e.g. a late coyote press) must not fire a jump after touch-down
            if (Has(P_Jump)) _anim.ResetTrigger(P_Jump);
            if (_face != null && (kind == LandKind.Heavy || kind == LandKind.Roll)) _face.Flinch();
            if (_ik == null) return;
            float dip = kind == LandKind.Soft ? dipSoft * Mathf.Clamp01(impact / 6f)
                      : kind == LandKind.Light ? dipLight
                      : kind == LandKind.Heavy ? dipHeavy : 0f;   // the roll clip carries itself
            _ik.Kick(dip);
        }

        /// <summary>Remote players: net calls this every frame with synced values (velocity in the character's local space).</summary>
        public void ApplyRemote(Vector3 localVelocity, bool grounded, bool crouch)
        {
            _remoteDriven = true; _lastRemoteTime = Time.time;
            bool wasGrounded = _grounded;
            _localVel = localVelocity;
            _vy = localVelocity.y;
            _grounded = grounded; _crouch = crouch;
            float planar = new Vector2(localVelocity.x, localVelocity.z).magnitude;
            if (wasGrounded && !grounded && localVelocity.y > 1.5f)
            {
                SetInt(P_JumpKind, 1);   // no anticipation info remotely: take-off pose straight away
                SetInt(P_LandKind, 0);
                SetTrigger(P_Jump);
            }
            // landing kind from the synced transform's drop
            float y = transform.position.y;
            if (!grounded) { if (_remoteWasGrounded) _remotePeakY = y; _remotePeakY = Mathf.Max(_remotePeakY, y); }
            else if (!_remoteWasGrounded)
            {
                float drop = _remotePeakY - y;
                var m = _motor;
                float light = m != null ? m.lightLandDrop : 0.95f, heavy = m != null ? m.heavyLandDrop : 2f;
                var kind = drop >= heavy ? (m != null && m.RollAvailable && planar >= m.rollMinSpeed ? LandKind.Roll : LandKind.Heavy)
                         : drop >= light ? LandKind.Light : LandKind.Soft;
                ApplyLanding(kind, Mathf.Sqrt(Mathf.Max(0f, 2f * 27f * drop)));
            }
            _remoteWasGrounded = grounded;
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
            bool faceMove = true;   // TPP: the body turns toward the movement
            if (!remote && _motor != null)
            {
                var v = _motor.Velocity;
                faceMove = tppForwardOnly && !_motor.FaceView && !_motor.FaceTarget.HasValue;
                _localVel = transform.InverseTransformDirection(new Vector3(v.x, 0, v.z));
                _vy = v.y;
                _crouch = _motor.Crouching;
                if (_motor.JumpPending) { _grounded = false; _airTimer = airborneGrace; }
                else if (_motor.Grounded) { _grounded = true; _airTimer = 0; }
                else { _airTimer += dt; if (_airTimer >= airborneGrace || v.y > 0.5f || _motor.InJump) _grounded = false; }
                _turn = _motor.TurnRate;
            }
            else if (remote && _motor != null)
            {
                _turn = _motor.TurnRate;
                // remote TPP pivots: the interpolated body turns before the velocity does, which reads as a back-pedal
                // flash. Faster than the back/strafe caps can only be a turning run: show it as forward.
                float planar = new Vector2(_localVel.x, _localVel.z).magnitude;
                if ((_localVel.z < 0f && planar > _motor.backSpeedCap + 0.35f) || (Mathf.Abs(_localVel.x) > _motor.strafeSpeedCap + 0.45f))
                    _localVel = new Vector3(0f, _localVel.y, planar);
            }

            // In third person the body faces where it goes: feed the forward clips with the speed, so a quick
            // reversal (velocity still pointing back while the body has turned) never flashes the back-pedal clip.
            Vector3 want = faceMove && !remote ? new Vector3(0f, 0f, new Vector2(_localVel.x, _localVel.z).magnitude) : new Vector3(_localVel.x, 0, _localVel.z);
            // turning on the spot: let the feet step (a little walk cycle) instead of the whole body pivoting on frozen feet
            if (_grounded && want.sqrMagnitude < 0.36f && Mathf.Abs(_turnSmooth) > turnStepMinRate && !_downed && !_dead && !_crouch)
            {
                float step = Mathf.Clamp(Mathf.Abs(_turnSmooth) * turnStepSpeedPerDeg, 0f, 0.9f);
                if (want.z < step) want = new Vector3(want.x, 0f, step);
            }
            _localVelSmooth = Vector3.SmoothDamp(_localVelSmooth, want, ref _localVelVel, velocitySmoothing, Mathf.Infinity, dt);
            _turnSmooth = Mathf.SmoothDamp(_turnSmooth, Mathf.Clamp(_turn, -720f, 720f), ref _turnVel, turnSmoothing, Mathf.Infinity, dt);
            float speed = new Vector2(_localVelSmooth.x, _localVelSmooth.z).magnitude;
            SetFloat(P_Speed, speed < 0.03f ? 0f : speed);
            SetFloat(P_MoveX, _localVelSmooth.x);
            SetFloat(P_MoveZ, _localVelSmooth.z);
            SetBool(P_Grounded, _grounded);
            SetFloat(P_VerticalSpeed, _vy);
            SetBool(P_Crouch, _crouch);
            SetFloat(P_TurnSpeed, speed < 0.2f ? _turnSmooth : 0f);

            UpdateProcedural(dt, remote);
        }

        void UpdateProcedural(float dt, bool remote)
        {
            if (_ik == null || _motor == null) return;
            bool alive = !_downed && !_dead;
            var rig = CameraRig.Instance;
            bool fpp = !remote && rig != null && rig.IsAttachedTo(transform) && rig.FirstPersonWeight > 0.5f;

            // ---- lean: bank into turns (sideways acceleration), pitch with forward acceleration
            Vector3 v = _motor.Velocity; v.y = 0f;
            if (!_velInit) { _lastVel = v; _velInit = true; }
            Vector3 acc = (v - _lastVel) / dt; _lastVel = v;
            float spd = v.magnitude;
            // sideways accel from the turn rate (cleaner than differentiating velocity): a = v * omega
            float lateral = spd * _turnSmooth * Mathf.Deg2Rad;
            float forward = Vector3.Dot(acc, transform.forward);
            if (!_motor.Grounded || !alive || spd < 0.3f) { lateral = 0f; }
            if (!_motor.Grounded || !alive) forward = 0f;
            float wantRoll = Mathf.Clamp(-lateral * leanPerLateralAccel, -maxLeanRoll, maxLeanRoll);
            float wantPitch = Mathf.Clamp(forward * leanPerForwardAccel, -maxLeanPitch, maxLeanPitch);
            if (fpp) { wantRoll *= 0.25f; wantPitch *= 0.25f; }
            _roll = Mathf.SmoothDamp(_roll, wantRoll, ref _rollVel, leanSmoothing, Mathf.Infinity, dt);
            _pitch = Mathf.SmoothDamp(_pitch, wantPitch, ref _pitchVel, leanSmoothing * 1.6f, Mathf.Infinity, dt);

            _ik.FeetIK = footIK && alive && _grounded && _motor.Mode != MoveMode.Downed;
            _ik.BodyStill = _grounded && spd < 0.05f;
            _ik.Braking = _grounded && alive && spd > 0.05f && Vector3.Dot(acc, v) < -4f * spd;
            _ik.LeanRoll = _roll; _ik.LeanPitch = _pitch;
            _ik.CrouchDepth = _crouch && alive && _motor.Mode != MoveMode.Downed ? 1f : 0f;
            // arms: from the jump press (anticipation) through the air and a moment after landing; not during the roll
            bool airNow = !_grounded || _motor.JumpPending;
            _armHold = airNow ? armLandHold : Mathf.Max(0f, _armHold - dt);
            bool rolling = _anim != null && _anim.GetCurrentAnimatorStateInfo(0).shortNameHash == H_Roll;
            _ik.AirArms = airArms && alive && !rolling && _motor.Mode == MoveMode.Normal && (airNow || _armHold > 0f) ? 1f : 0f;
            _ik.AirVerticalSpeed = airNow ? _vy : -4f;
            _ik.ArmsLoad = _grounded && _motor.JumpPending;
            _ik.ArmsRun = Mathf.InverseLerp(1.5f, 4f, spd);
            // legs: only a real jump (own: the motor's jump; remote: left the ground going up), latched until touch-down
            if (_grounded) _legJump = false;
            else if (_motor.InJump || _vy > 1f) _legJump = true;
            _ik.AirLegs = airArms && alive && _legJump && _motor.Mode == MoveMode.Normal;
            _ik.CrouchLeanScale = fpp ? 0.3f : 1f;

            // ---- head look toward the camera aim (local third person only)
            float lw = 0f;
            if (lookAtAim && !remote && !fpp && alive && rig != null && rig.IsAttachedTo(transform) && rig.MainCamera != null && _motor.Mode == MoveMode.Normal)
            {
                var cam = rig.MainCamera.transform;
                Vector3 target = cam.position + rig.AimForward * 10f;
                Vector3 flat = target - transform.position; flat.y = 0f;
                float ang = flat.sqrMagnitude > 0.01f ? Vector3.Angle(transform.forward, flat) : 0f;
                lw = lookWeight * Mathf.Clamp01((115f - ang) / 45f) * (spd > 4f ? 0.5f : 1f);
                _ik.LookTarget = target;
            }
            _ik.LookWeight = lw;
        }
    }
}
