// Hollow Hours — owner-driven CharacterController locomotion.
// Weighty-but-responsive acceleration, walk/run from stick magnitude, sprint, crouch (capsule shrink + ceiling check),
// jump with coyote time + buffer, slopes/steps with ground snapping, moving-platform carry (position + yaw of whatever
// collider we stand on — works for a train car moved by script every frame), MoveMode states and footstep events.
// IsLocallyControlled == false (remote copy): no input, no CharacterController moves; the transform is driven by the network.
using System;
using UnityEngine;

namespace HollowHours.Player
{
    public enum MoveMode { Normal = 0, Downed = 1, Busy = 2, Disabled = 3 }
    /// <summary>Standing = short crouch anticipation before take-off (synced to the animation); Moving = instant leap.</summary>
    public enum JumpKind { Standing = 0, Moving = 1 }
    /// <summary>How a touch-down reads (from the real drop height and speed). Same numbers as the Animator's LandKind.</summary>
    public enum LandKind { Soft = 0, Light = 1, Heavy = 2, Roll = 3 }

    public struct LandInfo
    {
        /// <summary>Vertical speed at touch-down (m/s, positive).</summary>
        public float Impact;
        /// <summary>Highest point of the air time minus the landing height (m).</summary>
        public float Drop;
        public float PlanarSpeed;
        public float AirTime;
        public LandKind Kind;
    }

    public struct FootstepInfo
    {
        public Vector3 Position;
        /// <summary>0..1 (crawl/crouch ~0.25, walk ~0.4, run ~0.7, sprint 1, landing up to 1).</summary>
        public float Intensity;
        public bool LeftFoot;
        public bool IsLanding;
        /// <summary>What we stand on (may be null). Audio can switch on collider tag / sharedMaterial / name.</summary>
        public Collider Surface;
    }

    [DefaultExecutionOrder(50)] // after gameplay scripts (e.g. the trial moving train cars) so platform carry is same-frame
    [RequireComponent(typeof(CharacterController))]
    [DisallowMultipleComponent]
    public class PlayerMotor : MonoBehaviour
    {
        [Header("Speeds (m/s) — Animator contract")]
        public float walkSpeed = 1.4f;
        public float runSpeed = 3.2f;
        public float sprintSpeed = 5.2f;
        public float crouchSpeed = 0.9f;
        public float crawlSpeed = 0.5f;
        [Tooltip("Max speed when moving sideways relative to the body (strafe run clip tops out here).")]
        public float strafeSpeedCap = 2.3f;
        [Tooltip("Max speed when moving backwards relative to the body (Run_B tops out at 1.6 m/s).")]
        public float backSpeedCap = 1.6f;
        [Tooltip("Stick magnitude that maps to full walk speed; above it the speed blends to run.")]
        [Range(0.2f, 0.8f)] public float walkStickPoint = 0.55f;

        [Header("Acceleration (m/s²)")]
        public float groundAccel = 13f;
        public float groundDecel = 16f;
        public float sprintAccel = 7.5f;
        [Tooltip("Extra braking when reversing direction (feels planted).")]
        public float reverseDecel = 22f;
        public float airAccel = 3.5f;

        [Header("Jump / gravity")]
        [Tooltip("Gravity while rising (m/s²).")]
        public float gravity = -18f;
        [Tooltip("Gravity multiplier while falling: a quicker, weightier descent than the rise.")]
        public float fallGravityMultiplier = 1.5f;
        [Tooltip("Near the top of a jump (|vy| below this) gravity is scaled by apexHangMultiplier: a short, readable hang.")]
        public float apexHangSpeed = 1.0f;
        [Range(0.2f, 1f)] public float apexHangMultiplier = 0.7f;
        [Tooltip("Rise (m) of a full standing jump (held): a grounded hop, not a platformer leap.")]
        public float jumpHeight = 0.5f;
        [Tooltip("Rise (m) of a full jump at sprint speed (momentum): interpolated from standJumpMaxSpeed to sprintSpeed.")]
        public float sprintJumpHeight = 0.62f;
        [Tooltip("Keyboard / pad: letting go of jump early gives a lower jump. Touch always jumps full height.")]
        public bool variableJumpHeight = true;
        [Tooltip("Variable height: letting go of jump while still rising (after minJumpHold) multiplies gravity by this.")]
        public float jumpReleaseGravityMultiplier = 1.8f;
        [Tooltip("A jump shorter than this is never cut (a quick tap on the phone still gives a proper jump).")]
        public float minJumpHold = 0.14f;
        [Tooltip("Standing jumps: crouch this long (s) before the feet leave the floor. The JumpStand animation's push-off is cut to match.")]
        public float standJumpDelay = 0.12f;
        [Tooltip("Below this planar speed (m/s) a jump is a standing jump.")]
        public float standJumpMaxSpeed = 1.0f;
        public float maxFallSpeed = -32f;
        public float coyoteTime = 0.12f;
        public float jumpBuffer = 0.16f;
        [Tooltip("Keep the ground's velocity when leaving a moving platform (physically right; makes car-to-car jumps honest).")]
        public bool inheritPlatformVelocity = true;
        [Tooltip("Turn smoothing (s) while airborne: you can steer a jump, not spin in it.")]
        public float airTurnSmoothTime = 0.22f;

        [Header("Landing")]
        [Tooltip("Drop (m) from the top of the air time at or above which the landing is Light (visible knee bend clip).")]
        public float lightLandDrop = 0.85f;
        [Tooltip("Drop (m) at or above which the landing is Heavy (clip + short slow-down) — or a Roll when running and the Animator has one.")]
        public float heavyLandDrop = 1.8f;
        [Tooltip("Heavy landing: seconds of reduced speed, and the speed factor at the start of it.")]
        public float heavyLandRecovery = 0.4f;
        [Range(0f, 1f)] public float heavyLandSpeedFactor = 0.25f;
        [Tooltip("Roll instead of a heavy landing when the planar speed at touch-down is at least this (m/s).")]
        public float rollMinSpeed = 2.6f;
        public float rollDrop = 1.8f;
        [Header("Capsule")]
        public float standHeight = 1.75f;
        public float crouchHeight = 1.15f;
        public float downedHeight = 0.62f;
        public float radius = 0.3f;
        public float heightLerpSpeed = 5.5f; // m/s of capsule height change
        public float groundSnapDistance = 0.45f;
        public LayerMask groundMask = Physics.DefaultRaycastLayers;

        [Header("Turning (third person)")]
        public float turnSmoothTime = 0.085f;
        [Tooltip("Turn smoothing at sprint speed (wider, weightier arcs when fast).")]
        public float sprintTurnSmoothTime = 0.13f;
        public float maxTurnSpeed = 900f;

        [Header("Footsteps")]
        public float strideWalk = 0.68f, strideRun = 1.05f, strideSprint = 1.45f, strideCrouch = 0.55f, strideCrawl = 0.5f;

        // ---------------------------------------------------------------- contract
        public bool IsLocallyControlled { get; set; }
        MoveMode _mode = MoveMode.Normal;
        public MoveMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                var old = _mode; _mode = value;
                if (value == MoveMode.Downed || value == MoveMode.Disabled) { _wantCrouch = false; if (Hub != null && IsLocallyControlled) Hub.Crouch = false; }
                ModeChanged?.Invoke(old, value);
            }
        }
        /// <summary>World velocity (m/s) of our own locomotion (excludes platform carry) — for animation sync.</summary>
        public Vector3 Velocity { get; private set; }
        public bool Grounded { get; private set; }
        public bool Crouching { get; private set; }
        /// <summary>Raised at take-off (the feet leave the ground).</summary>
        public event Action Jumped;
        // ---------------------------------------------------------------- extras
        public event Action<MoveMode, MoveMode> ModeChanged;
        public event Action<FootstepInfo> Footstep;
        /// <summary>Vertical speed at touchdown (m/s, positive).</summary>
        public event Action<float> Landed;
        /// <summary>Raised when a jump begins: at the press for standing jumps (anticipation), together with Jumped for moving ones.</summary>
        public event Action<JumpKind> JumpStarted;
        /// <summary>Every touch-down after real air time (> 0.12 s), with the classification the animation uses.</summary>
        public event Action<LandInfo> LandedInfo;
        /// <summary>Raised by Teleport with the position delta (camera uses it to warp without damping).</summary>
        public event Action<Vector3> Teleported;
        public bool Sprinting { get; private set; }
        /// <summary>Planar speed (m/s) relative to the ground.</summary>
        public float PlanarSpeed { get; private set; }
        /// <summary>0..2π cycle of the gait (one full cycle = two steps), for head bob.</summary>
        public float StepPhase { get; private set; }
        /// <summary>Velocity of the ground we stand on (m/s).</summary>
        public Vector3 PlatformVelocity { get; private set; }
        /// <summary>Degrees the ground rotated under us this frame (camera adds it to its yaw).</summary>
        public float PlatformYawDelta { get; private set; }
        public Transform Platform => _platform;
        /// <summary>Yaw (deg) that "forward" input refers to. Set every frame by CameraRig for the local player.</summary>
        public float ViewYaw { get; set; }
        /// <summary>True in first person: the body yaw follows ViewYaw instead of turning toward movement.</summary>
        public bool FaceView { get; set; }
        /// <summary>Optional: while set (e.g. during a hold interaction) the body turns to face this point.</summary>
        public Vector3? FaceTarget { get; set; }
        /// <summary>Current capsule height (smoothly animated).</summary>
        public float CurrentHeight => _cc != null ? _cc.height : standHeight;
        /// <summary>Turn rate in deg/s (for the Animator TurnSpeed parameter).</summary>
        public float TurnRate { get; private set; }
        public CharacterController Controller => _cc;
        /// <summary>Speed (m/s) the motor is accelerating toward this frame (diagnostics / UI).</summary>
        public float TargetSpeed { get; private set; }
        /// <summary>True during a standing jump's anticipation (crouching, about to take off).</summary>
        public bool JumpPending => _jumpPending;
        /// <summary>Seconds since we left the ground (0 while grounded).</summary>
        public float AirTime => _airTime;
        /// <summary>Highest point (world y) of the current / last air time.</summary>
        public float AirPeakY => _airPeakY;
        /// <summary>The last touch-down.</summary>
        public LandInfo LastLand { get; private set; }
        /// <summary>Set by PlayerAnimatorDriver: the Animator has a Roll state (else long running drops are Heavy).</summary>
        public bool RollAvailable { get; set; }
        /// <summary>0..1: how much a heavy landing still slows us (1 = just landed).</summary>
        public float LandRecovery => heavyLandRecovery > 0f ? Mathf.Clamp01((_recoverUntil - Time.time) / heavyLandRecovery) : 0f;
        /// <summary>True while the current air time began with a jump (vs. walking off a ledge).</summary>
        public bool InJump => _inJump;

        CharacterController _cc;
        Vector3 _planar;           // m/s, world XZ
        float _vy;
        float _lastGroundedTime = -10f, _lastJumpPressTime = -10f, _lastJumpTime = -10f;
        bool _wantCrouch;
        float _turnVel;
        Transform _platform; Vector3 _platLocalPos; float _platYaw; bool _hasPlatform;
        Vector3 _groundNormal = Vector3.up; Collider _groundCollider;
        float _strideAccum; bool _leftFoot;
        Vector3 _remoteLastPos; float _remoteLastYaw; bool _remoteInit;
        float _lastYaw;
        float _airTime; float _minVyInAir;
        bool _jumpPending; float _pendingLaunchTime; JumpKind _pendingKind;
        bool _inJump; float _airPeakY; float _recoverUntil = -10f;
        Vector3 _airRef;   // horizontal velocity of the ground we left (air control is relative to it)
        float _supportY;   // height of the ground contact the last frame we stood (the ledge top, even while rolling off its edge)

        InputHub Hub => InputHub.Instance;

        void Awake()
        {
            _cc = GetComponent<CharacterController>();
            _cc.height = standHeight; _cc.radius = radius; _cc.center = new Vector3(0, standHeight * 0.5f, 0);
            if (_cc.stepOffset > 0.4f || _cc.stepOffset <= 0f) _cc.stepOffset = 0.35f;
            ViewYaw = transform.eulerAngles.y;
            _lastYaw = ViewYaw;
        }

        void OnDisable() { _hasPlatform = false; _platform = null; }

        /// <summary>Instantly place the player (spawns, respawns, trial resets). Clears momentum and platform.</summary>
        /// <summary>Elliptical speed cap for a world-space move direction, relative to the body/view facing
        /// (forward uncapped, sideways = strafeSpeedCap, backwards = backSpeedCap).</summary>
        float DirectionalCap(Vector3 dirWorld)
        {
            float faceYaw = FaceView ? ViewYaw : transform.eulerAngles.y;
            Vector3 l = Quaternion.Euler(0, -faceYaw, 0) * dirWorld;
            float side = Mathf.Max(0.1f, strafeSpeedCap);
            float along = l.z >= 0f ? Mathf.Max(sprintSpeed, runSpeed) : Mathf.Max(0.1f, backSpeedCap);
            float k = (l.x / side) * (l.x / side) + (l.z / along) * (l.z / along);
            return k > 1e-6f ? 1f / Mathf.Sqrt(k) : float.MaxValue;
        }

        public void Teleport(Vector3 pos, Quaternion rot)
        {
            var delta = pos - transform.position;
            bool was = _cc != null && _cc.enabled;
            if (was) _cc.enabled = false;
            transform.SetPositionAndRotation(pos, Quaternion.Euler(0, rot.eulerAngles.y, 0));
            if (was) _cc.enabled = true;
            Physics.SyncTransforms();
            _planar = Vector3.zero; _vy = 0; Velocity = Vector3.zero; PlatformVelocity = Vector3.zero;
            _jumpPending = false; _inJump = false; _airTime = 0f; _airPeakY = pos.y; _supportY = pos.y; _recoverUntil = -10f;
            _hasPlatform = false; _platform = null;
            ViewYaw = transform.eulerAngles.y; _lastYaw = ViewYaw;
            _remoteInit = false;
            Teleported?.Invoke(delta);
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            if (!IsLocallyControlled) { RemoteTick(dt); return; }
            if (!_cc.enabled) return;

            // Static colliders moved by script (train cars) must be synced before we query/carry.
            Physics.SyncTransforms();
            PlatformYawDelta = 0f;
            ApplyPlatformCarry(dt);

            // ---------------- input
            var hub = Hub;
            bool canAct = _mode == MoveMode.Normal || _mode == MoveMode.Downed;
            Vector2 stick = canAct && hub != null ? hub.Move : Vector2.zero;
            bool sprintIn = _mode == MoveMode.Normal && hub != null && hub.Sprint;
            if (hub != null && hub.JumpPressed && _mode == MoveMode.Normal) _lastJumpPressTime = Time.time;
            if (_mode == MoveMode.Normal && hub != null) _wantCrouch = hub.Crouch;
            else if (_mode != MoveMode.Busy) _wantCrouch = false;

            // sprint stands you up; jump while crouched stands you up instead of jumping
            if (sprintIn && stick.sqrMagnitude > 0.04f && _wantCrouch) { _wantCrouch = false; if (hub != null) hub.Crouch = false; }
            bool jumpBuffered = Time.time - _lastJumpPressTime <= jumpBuffer;
            if (jumpBuffered && Crouching && _mode == MoveMode.Normal)
            {
                _wantCrouch = false; if (hub != null) hub.Crouch = false; _lastJumpPressTime = -10f; jumpBuffered = false;
            }

            // ---------------- capsule
            float targetH = _mode == MoveMode.Downed ? downedHeight : (_wantCrouch ? crouchHeight : standHeight);
            UpdateCapsule(targetH, dt);
            Crouching = _mode != MoveMode.Downed && _cc.height < standHeight - 0.05f;

            // ---------------- desired planar velocity (camera relative)
            Quaternion view = Quaternion.Euler(0, ViewYaw, 0);
            Vector3 wish = view * new Vector3(stick.x, 0, stick.y);
            float mag = Mathf.Clamp01(stick.magnitude);
            float maxSpeed;
            if (_mode == MoveMode.Downed) maxSpeed = crawlSpeed;
            else if (Crouching || _wantCrouch) maxSpeed = crouchSpeed;
            else if (sprintIn && mag > 0.5f) maxSpeed = sprintSpeed;
            else maxSpeed = runSpeed;
            float speed;
            if (_mode == MoveMode.Downed || Crouching || _wantCrouch) speed = maxSpeed * Mathf.Clamp01(mag / walkStickPoint);
            else if (sprintIn && mag > 0.5f) speed = sprintSpeed;
            else speed = mag <= walkStickPoint ? walkSpeed * (mag / walkStickPoint)
                                               : Mathf.Lerp(walkSpeed, runSpeed, (mag - walkStickPoint) / (1f - walkStickPoint));
            // body-relative caps (only matter when the body doesn't turn toward the move: FPP, holds, aiming)
            if (mag > 0.001f && (FaceView || FaceTarget.HasValue) && _mode == MoveMode.Normal)
                speed = Mathf.Min(speed, DirectionalCap(wish.normalized));
            float rec = LandRecovery;
            if (rec > 0f) speed *= Mathf.Lerp(1f, heavyLandSpeedFactor, rec * rec);
            Vector3 target = mag > 0.001f ? wish.normalized * speed : Vector3.zero;
            TargetSpeed = target.magnitude;
            Sprinting = sprintIn && mag > 0.5f && Grounded && _mode == MoveMode.Normal;

            // ---------------- accelerate
            if (Grounded)
            {
                float a;
                if (target.sqrMagnitude < 1e-4f) a = groundDecel;
                else if (Vector3.Dot(target, _planar) < 0f) a = reverseDecel;
                else if (target.sqrMagnitude > _planar.sqrMagnitude) a = (Sprinting && _planar.magnitude > runSpeed * 0.9f) ? sprintAccel : groundAccel;
                else a = groundDecel;
                _planar = Vector3.MoveTowards(_planar, target, a * dt);
            }
            else if (target.sqrMagnitude > 1e-4f)
            {
                // air control: steer, but never gain speed beyond what we had (or run speed). Relative to the ground we
                // jumped from (a moving car), so steering never "brakes" the velocity we inherited from it.
                Vector3 rel = _planar - _airRef;
                float cap = Mathf.Max(rel.magnitude, runSpeed * 0.6f);
                rel = Vector3.ClampMagnitude(Vector3.MoveTowards(rel, target, airAccel * dt), cap);
                _planar = rel + _airRef;
            }

            // steep slope: slide down and don't climb
            if (Grounded && _groundCollider != null && Vector3.Angle(_groundNormal, Vector3.up) > _cc.slopeLimit + 2f)
            {
                var slide = Vector3.ProjectOnPlane(Vector3.down, _groundNormal).normalized;
                var flat = new Vector3(slide.x, 0, slide.z);
                _planar += flat * (6f * dt);
                var into = new Vector3(-_groundNormal.x, 0, -_groundNormal.z).normalized;
                float uphill = Vector3.Dot(_planar, into);
                if (uphill > 0) _planar -= into * uphill;
            }

            // ---------------- vertical
            bool jumped = false;
            bool coyote = Time.time - _lastGroundedTime <= coyoteTime && Time.time - _lastJumpTime > 0.25f;
            bool canJump = _mode == MoveMode.Normal && !Crouching;
            if (_jumpPending)
            {
                // standing jump anticipation: take off when the crouch is done; cancel if we lost the ground or can't jump
                if (!canJump || (!Grounded && !coyote)) _jumpPending = false;
                else if (Time.time >= _pendingLaunchTime)
                {
                    _jumpPending = false;
                    if (HasHeadroom(0.25f)) { Launch(); jumped = true; }
                }
            }
            else if (jumpBuffered && (Grounded || coyote) && canJump && HasHeadroom(0.25f))
            {
                _lastJumpPressTime = -10f;
                float ownSpeed = new Vector2(_planar.x, _planar.z).magnitude;
                bool standing = Grounded && standJumpDelay > 0.001f && ownSpeed < standJumpMaxSpeed && TargetSpeed < standJumpMaxSpeed;
                if (standing)
                {
                    _jumpPending = true; _pendingKind = JumpKind.Standing; _pendingLaunchTime = Time.time + standJumpDelay;
                    JumpStarted?.Invoke(JumpKind.Standing);
                }
                else
                {
                    JumpStarted?.Invoke(JumpKind.Moving);
                    Launch(); jumped = true;
                }
            }
            if (Grounded && !jumped && _vy < 0f) _vy = -2f; // keep pressed onto the ground
            float vyStart = _vy;
            float g = gravity;
            if (!Grounded || jumped)
            {
                // variable height only where a button has travel (keys / pad); a phone tap always gives the full jump
                bool held = !variableJumpHeight || hub == null || hub.JumpHeld || hub.Scheme == InputScheme.Touch;
                if (_vy < 0f) g *= fallGravityMultiplier;
                else if (_inJump && !held && Time.time - _lastJumpTime > minJumpHold) g *= jumpReleaseGravityMultiplier; // short hop
                else if (_inJump && _vy < apexHangSpeed) g *= apexHangMultiplier;
                if (_inJump && _vy < 0f && _vy > -apexHangSpeed) g *= apexHangMultiplier;
            }
            _vy = Mathf.Max(_vy + g * dt, maxFallSpeed);
            if (_mode == MoveMode.Disabled) { _planar = Vector3.zero; if (Grounded) _vy = -2f; vyStart = _vy; }
            // average of start/end velocity = exact parabola, so jump height/airtime don't depend on frame rate
            float vyMove = 0.5f * (vyStart + _vy);

            // ---------------- move
            Vector3 before = transform.position;
            var flags = _cc.Move((_planar + Vector3.up * vyMove) * dt);
            bool groundedNow = (flags & CollisionFlags.Below) != 0 || _cc.isGrounded;
            if ((flags & CollisionFlags.Above) != 0 && _vy > 0) _vy = 0;

            // ground probe: snaps down steps/slopes and finds the platform
            bool probe = ProbeGround(out var hit, groundSnapDistance + _cc.skinWidth);
            if (!groundedNow && !jumped && Grounded && _vy <= 0 && probe && hit.distance > 0.01f)
            {
                // we were grounded last frame and walked off a step / down a slope: snap
                _cc.Move(Vector3.down * hit.distance);
                groundedNow = true;
            }
            if (groundedNow && probe)
            {
                _groundNormal = hit.normal; _groundCollider = hit.collider; _supportY = hit.point.y;
            }
            else if (!groundedNow) { _groundCollider = null; _groundNormal = Vector3.up; }

            Vector3 moved = transform.position - before;
            Vector3 actual = moved / dt;
            if ((flags & CollisionFlags.Sides) != 0)
            {
                // don't keep pushing into walls: take the velocity we actually achieved (slides along walls)
                var actualPlanar = new Vector3(actual.x, 0, actual.z);
                if (actualPlanar.sqrMagnitude < _planar.sqrMagnitude) _planar = Vector3.Lerp(_planar, actualPlanar, 0.75f);
            }

            // landing
            if (groundedNow && !Grounded)
            {
                float impact = -_minVyInAir;
                if (_airTime > 0.12f)
                {
                    float drop = Mathf.Max(0f, _airPeakY - transform.position.y);
                    float ps = new Vector2(_planar.x, _planar.z).magnitude;
                    var kind = drop >= heavyLandDrop ? (RollAvailable && ps >= rollMinSpeed && drop >= rollDrop && _mode == MoveMode.Normal ? LandKind.Roll : LandKind.Heavy)
                             : drop >= lightLandDrop ? LandKind.Light : LandKind.Soft;
                    if (_mode == MoveMode.Downed) kind = LandKind.Soft;
                    if (kind == LandKind.Heavy) _recoverUntil = Time.time + heavyLandRecovery;
                    LastLand = new LandInfo { Impact = impact, Drop = drop, PlanarSpeed = ps, AirTime = _airTime, Kind = kind };
                    Landed?.Invoke(impact);
                    LandedInfo?.Invoke(LastLand);
                }
                if (_airTime > 0.25f) RaiseStep(Mathf.Clamp01(impact / 8f) * 0.6f + 0.4f, true);
                _vy = -2f;
                _inJump = false;
                // back on the ground: our own velocity is relative to the new ground again
                if (_airRef.sqrMagnitude > 0f) { _planar -= _airRef; _airRef = Vector3.zero; }
            }
            if (!groundedNow)
            {
                // walked off a ledge: count the fall from the ledge top (the capsule's round bottom has already slid
                // some way down the edge by the time it lets go)
                if (Grounded && !jumped) _airPeakY = Mathf.Max(transform.position.y, _supportY);
                _airTime += dt; _minVyInAir = Mathf.Min(_minVyInAir, _vy);
                _airPeakY = Mathf.Max(_airPeakY, transform.position.y);
            }
            else { _airTime = 0; _minVyInAir = 0; _lastGroundedTime = Time.time; _airPeakY = transform.position.y; }
            Grounded = groundedNow;

            // platform bookkeeping (after our own move)
            if (Grounded && _groundCollider != null) AttachPlatform(_groundCollider.transform);
            else if (!Grounded) ReleasePlatform();

            Velocity = Grounded ? new Vector3(actual.x, 0f, actual.z) : new Vector3(actual.x, _vy, actual.z);
            PlanarSpeed = new Vector2(actual.x, actual.z).magnitude;

            // ---------------- rotation
            float yaw = transform.eulerAngles.y;
            float targetYaw = yaw;
            if (FaceTarget.HasValue)
            {
                var d = FaceTarget.Value - transform.position; d.y = 0;
                if (d.sqrMagnitude > 0.01f) targetYaw = Quaternion.LookRotation(d).eulerAngles.y;
                yaw = Mathf.SmoothDampAngle(yaw, targetYaw, ref _turnVel, 0.12f, maxTurnSpeed, dt);
            }
            else if (FaceView && _mode != MoveMode.Disabled)
            {
                yaw = ViewYaw;
                _turnVel = 0;
            }
            else if (_mode != MoveMode.Disabled && _mode != MoveMode.Busy)
            {
                var face = target.sqrMagnitude > 0.01f ? target : Vector3.zero;
                if (face != Vector3.zero)
                {
                    targetYaw = Quaternion.LookRotation(face).eulerAngles.y;
                    // slow turning while crawling, wider arcs at sprint speed, steer-only in the air
                    float st = _mode == MoveMode.Downed ? 0.35f
                             : !Grounded ? airTurnSmoothTime
                             : Mathf.Lerp(turnSmoothTime, sprintTurnSmoothTime, Mathf.InverseLerp(runSpeed, sprintSpeed, PlanarSpeed));
                    yaw = Mathf.SmoothDampAngle(yaw, targetYaw, ref _turnVel, st, maxTurnSpeed, dt);
                }
                else _turnVel = Mathf.MoveTowards(_turnVel, 0, 2000f * dt);
            }
            transform.rotation = Quaternion.Euler(0, yaw, 0);
            TurnRate = Mathf.DeltaAngle(_lastYaw, yaw) / dt;
            _lastYaw = yaw;

            UpdateFootsteps(dt);
        }

        /// <summary>Take-off: exact launch speed for jumpHeight under the rising gravity (+ the apex hang, solved below).</summary>
        void Launch()
        {
            float sp = new Vector2(_planar.x, _planar.z).magnitude;
            _vy = JumpLaunchSpeed(Mathf.Lerp(jumpHeight, Mathf.Max(jumpHeight, sprintJumpHeight), Mathf.InverseLerp(standJumpMaxSpeed, sprintSpeed, sp)));
            _airRef = inheritPlatformVelocity && _hasPlatform ? new Vector3(PlatformVelocity.x, 0, PlatformVelocity.z) : Vector3.zero;
            _planar += _airRef;
            _lastJumpPressTime = -10f; _lastJumpTime = Time.time;
            _inJump = true; _airPeakY = transform.position.y;
            Grounded = false;
            ReleasePlatform();
            Jumped?.Invoke();
        }

        /// <summary>Launch speed so the apex is jumpHeight with the apex hang (gravity × apexHangMultiplier below apexHangSpeed).</summary>
        public float JumpLaunchSpeed() => JumpLaunchSpeed(jumpHeight);

        /// <summary>Launch speed for a given rise (m).</summary>
        public float JumpLaunchSpeed(float height)
        {
            float g = -gravity, vh = Mathf.Max(0f, apexHangSpeed), k = Mathf.Clamp(apexHangMultiplier, 0.05f, 1f);
            float hangRise = vh * vh / (2f * g * k);              // height gained while |vy| < vh
            if (height <= hangRise) return Mathf.Sqrt(2f * g * k * height);
            return Mathf.Sqrt(vh * vh + 2f * g * (height - hangRise));
        }

        // ---------------------------------------------------------------- remote copies
        void RemoteTick(float dt)
        {
            var p = transform.position; float yaw = transform.eulerAngles.y;
            if (!_remoteInit) { _remoteLastPos = p; _remoteLastYaw = yaw; _remoteInit = true; }
            var v = (p - _remoteLastPos) / dt;
            if (v.sqrMagnitude > 400f) v = Vector3.zero; // teleport
            Velocity = Vector3.Lerp(Velocity, v, 1f - Mathf.Exp(-12f * dt));
            PlanarSpeed = new Vector2(Velocity.x, Velocity.z).magnitude;
            TurnRate = Mathf.DeltaAngle(_remoteLastYaw, yaw) / dt;
            _remoteLastPos = p; _remoteLastYaw = yaw;
            Grounded = ProbeGround(out var hit, 0.25f);
            _groundCollider = Grounded ? hit.collider : null;
            UpdateFootsteps(dt);
        }

        // ---------------------------------------------------------------- moving platforms
        static float PlatformYaw(Transform t) => Vector3.SignedAngle(Vector3.forward, Vector3.ProjectOnPlane(t.forward, Vector3.up), Vector3.up);

        void AttachPlatform(Transform t)
        {
            // static world geometry never moves; tracking it is harmless (delta stays 0)
            _platform = t; _hasPlatform = true;
            _platLocalPos = t.InverseTransformPoint(transform.position);
            _platYaw = PlatformYaw(t);
        }

        void ReleasePlatform() { _hasPlatform = false; _platform = null; }

        void ApplyPlatformCarry(float dt)
        {
            if (!_hasPlatform || _platform == null) { PlatformVelocity = Vector3.Lerp(PlatformVelocity, Vector3.zero, 1f - Mathf.Exp(-2f * dt)); return; }
            Vector3 newPos = _platform.TransformPoint(_platLocalPos);
            Vector3 delta = newPos - transform.position;
            float yawDelta = Mathf.DeltaAngle(_platYaw, PlatformYaw(_platform));
            PlatformVelocity = delta / dt;
            if (delta.sqrMagnitude > 1e-10f)
            {
                if (delta.sqrMagnitude > 9f) { transform.position = newPos; Physics.SyncTransforms(); } // huge jump: platform teleported
                else _cc.Move(delta);
            }
            if (Mathf.Abs(yawDelta) > 1e-4f)
            {
                transform.Rotate(0f, yawDelta, 0f, Space.World);
                PlatformYawDelta = yawDelta;
                ViewYaw += yawDelta;
                _lastYaw += yawDelta;
            }
        }

        // ---------------------------------------------------------------- helpers
        bool ProbeGround(out RaycastHit hit, float distance)
        {
            float r = radius * 0.92f;
            Vector3 origin = transform.position + Vector3.up * (r + 0.05f);
            if (!Physics.SphereCast(origin, r, Vector3.down, out hit, distance + 0.05f, groundMask, QueryTriggerInteraction.Ignore)) return false;
            if (hit.collider == _cc || hit.collider.transform.IsChildOf(transform)) return false;
            hit.distance = Mathf.Max(0f, hit.distance - 0.05f);
            return true;
        }

        bool HasHeadroom(float extra)
        {
            float r = radius * 0.9f;
            Vector3 top = transform.position + Vector3.up * (_cc.height - r);
            return !Physics.SphereCast(top, r, Vector3.up, out var h, extra + _cc.skinWidth, groundMask, QueryTriggerInteraction.Ignore)
                   || h.collider == _cc || h.collider.transform.IsChildOf(transform);
        }

        void UpdateCapsule(float targetH, float dt)
        {
            float h = _cc.height;
            if (Mathf.Abs(h - targetH) < 0.001f) return;
            if (targetH > h)
            {
                // standing up: only if there is room
                float r = radius * 0.9f;
                Vector3 top = transform.position + Vector3.up * (h - r);
                float need = targetH - h;
                if (Physics.SphereCast(top, r, Vector3.up, out var hit, need + 0.02f, groundMask, QueryTriggerInteraction.Ignore)
                    && hit.collider != _cc && !hit.collider.transform.IsChildOf(transform))
                {
                    targetH = h + Mathf.Max(0f, hit.distance - 0.02f); // stay (partly) crouched under the ceiling
                }
            }
            float nh = Mathf.MoveTowards(h, targetH, heightLerpSpeed * dt);
            nh = Mathf.Max(nh, radius * 2f + 0.01f);
            _cc.height = nh;
            _cc.center = new Vector3(0, nh * 0.5f, 0);
        }

        void UpdateFootsteps(float dt)
        {
            float speed = PlanarSpeed;
            if (!Grounded || speed < 0.25f) { if (speed < 0.1f) _strideAccum = 0f; return; }
            float stride;
            if (_mode == MoveMode.Downed) stride = strideCrawl;
            else if (Crouching) stride = strideCrouch;
            else if (speed > runSpeed + 0.3f) stride = Mathf.Lerp(strideRun, strideSprint, Mathf.InverseLerp(runSpeed, sprintSpeed, speed));
            else stride = Mathf.Lerp(strideWalk, strideRun, Mathf.InverseLerp(walkSpeed, runSpeed, speed));
            float dist = speed * dt;
            _strideAccum += dist;
            StepPhase = (StepPhase + dist / stride * Mathf.PI) % (Mathf.PI * 2f);
            if (_strideAccum >= stride)
            {
                _strideAccum -= stride;
                float intensity = _mode == MoveMode.Downed ? 0.2f : Crouching ? 0.25f : Mathf.Clamp01(speed / sprintSpeed) * 0.75f + 0.25f;
                RaiseStep(intensity, false);
            }
        }

        void RaiseStep(float intensity, bool landing)
        {
            _leftFoot = !_leftFoot;
            var side = transform.right * (_leftFoot ? -0.11f : 0.11f);
            Footstep?.Invoke(new FootstepInfo
            {
                Position = transform.position + side, Intensity = intensity, LeftFoot = _leftFoot, IsLanding = landing, Surface = _groundCollider
            });
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            radius = Mathf.Max(0.1f, radius);
            crouchHeight = Mathf.Clamp(crouchHeight, radius * 2f + 0.05f, standHeight);
        }
#endif
    }
}
