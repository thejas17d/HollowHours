// Hollow Hours — procedural layer on top of the survivor animation (owner: feel). Added at runtime by
// PlayerAnimatorDriver to the Visual (the GameObject with the Humanoid Animator); the Base layer has its IK pass on.
//   * Feet: each foot is put on the real ground under it (steps, stairs, ramps, kerbs) and aligned to its slope;
//     the hips drop so the lower foot can reach. The CharacterController's skin gap is closed the same way.
//   * Landing dip: a damped spring on the hips (kicked by PlayerAnimatorDriver at touch-down) while the feet stay
//     planted, so soft landings bend the knees instead of playing a clip that stops the run.
//   * Lean: bank into turns / pitch with acceleration (angles from the driver).
//   * Look: head + eyes toward a target (the camera aim, local third person).
// Cheap: two raycasts per character per frame, nothing when the inputs are zero.
using UnityEngine;

namespace HollowHours.Player
{
    [DisallowMultipleComponent]
    public class SurvivorIK : MonoBehaviour
    {
        [Tooltip("Max height difference (m) a foot is moved up or down to meet the ground.")]
        public float maxFootOffset = 0.42f;
        [Tooltip("Where the clips' floor is relative to the Visual's origin (m). 0: the mocap idle puts the soles on the root plane.")]
        public float clipFloorOffset = 0f;
        [Header("Planting (soles measured on the MPFB survivors in the motion lab)")]
        [Tooltip("Ankle (IK goal) height above the sole of a flat foot, and toe-bone height above the sole of the ball.")]
        public float ankleToSole = 0.099f, toeToSole = 0.026f;
        [Tooltip("Shoe tip ahead of the toe bone (m): the ground there is probed too.")]
        public float toeTipReach = 0.05f;
        [Tooltip("A foot whose sole is closer than this (m) to the ground under it is planted exactly on it; the pull fades out by planted+fade.")]
        public float plantBand = 0.06f, plantFade = 0.05f;
        [Tooltip("Most a planted sole is pulled down / pushed up (m).")]
        public float maxPlantCorrection = 0.08f;
        public float footSmoothing = 20f, pelvisSmoothing = 12f;
        [Tooltip("Most the hips are lowered for the feet (m).")]
        public float maxPelvisDrop = 0.2f;
        [Tooltip("Landing dip spring: stiffness / damping (critically damped near 2*sqrt(k)).")]
        public float dipStiffness = 140f, dipDamping = 17f;
        public float maxDip = 0.22f;
        [Header("Arms in the air (the UAL jump throws both arms over the head: a cheer, not a survivor)")]
        [Tooltip("Hand targets from each shoulder (m), in the body's yaw frame. Load = the standing anticipation (arms swing back).")]
        public Vector3 armLoad = new Vector3(0.10f, -0.46f, -0.16f);
        [Tooltip("Rise (take-off, going up): hands forward at about shoulder height, elbows down — never over the head. x out, y up, z forward.")]
        public Vector3 armRise = new Vector3(0.0f, -0.10f, 0.34f);
        [Tooltip("Running leap: opposed swing — the arm that was forward drives forward to about shoulder height, the other stays back and down.")]
        public Vector3 armRunLead = new Vector3(0.04f, -0.10f, 0.32f), armRunTrail = new Vector3(0.15f, -0.42f, -0.18f);
        public Vector3 elbowTrail = new Vector3(0.16f, -0.16f, -0.30f);
        [Tooltip("Brace (falling, landing): forward, down and a little out for balance.")]
        public Vector3 armBrace = new Vector3(0.16f, -0.36f, 0.30f);
        [Tooltip("Elbow hints from each shoulder (m): elbows down and only slightly out (rise) / out-back (brace).")]
        public Vector3 elbowRise = new Vector3(0.12f, -0.36f, 0.02f), elbowBrace = new Vector3(0.24f, -0.22f, -0.10f);
        [Range(0f, 1f)] public float armMaxWeight = 0.95f;
        [Tooltip("Running leap, falling: pitch the body forward (deg) against the landing clip's lean-back, so the run carries on.")]
        public float leapFallPitch = 20f;
        [Header("Legs in the air (the UAL jump tucks both knees to the chest: a cannonball, not a hop)")]
        [Tooltip("From each hip (m), x out, y up, z forward. Hop: legs under the body, knees a little bent.")]
        public Vector3 legHop = new Vector3(0.03f, -0.74f, 0.06f);
        [Tooltip("Running leap: the stride splits — the leg opposite the leading arm forward, the other trailing.")]
        public Vector3 legRunLead = new Vector3(0.0f, -0.64f, 0.30f), legRunTrail = new Vector3(0.0f, -0.56f, -0.38f);
        [Range(0f, 1f)] public float legMaxWeight = 0.8f;
        [Header("Crouch (the mocap crouch only lowers the head ~8 cm; the capsule drops 0.6 m)")]
        [Tooltip("Extra hips drop (m) and forward chest lean (deg) at full crouch; the planted feet stay, the knees bend.")]
        public float crouchDrop = 0.22f, crouchLean = 16f;
        [Header("Foot lock (a planted foot stays where it was put down)")]
        public bool footLock = true;
        [Tooltip("A foot locks when its sole is within lockBand of the ground and its animated ball moves slower than lockSpeed (m/s) relative to that ground.")]
        public float lockBand = 0.03f, lockSpeed = 0.6f;
        [Tooltip("The animation lifting the sole above this (m) releases the lock (the step goes on from where the foot was).")]
        public float unlockLift = 0.05f;
        [Tooltip("A lock stretched further than this (m) from the animated foot is released with a quick step.")]
        public float maxLockDistance = 0.28f;
        [Tooltip("Standing still: a locked foot further than this (m) from the idle pose steps there (one foot at a time).")]
        public float settleDistance = 0.07f;
        [Tooltip("Blend back to the animated foot: after a lift (s) / a settle or stretch step (s); step height per metre moved.")]
        public float releaseTime = 0.12f, stepTime = 0.22f, stepLiftPerMetre = 0.4f;

        // ---- inputs (written by PlayerAnimatorDriver every frame)
        public bool FeetIK { get; set; }
        public float LeanRoll { get; set; }
        public float LeanPitch { get; set; }
        public Vector3 LookTarget { get; set; }
        /// <summary>The body is not moving over the ground (planar speed ~0): feet left out of the idle pose settle with a step.</summary>
        public bool BodyStill { get; set; }
        /// <summary>The body is braking hard (a stop): a low foot plants whatever the clip's stride is doing.</summary>
        public bool Braking { get; set; }
        /// <summary>0..1: how crouched the body should read (PlayerAnimatorDriver, from the Crouch flag; remote players too).</summary>
        public float CrouchDepth { get; set; }
        /// <summary>Scales the crouch chest lean (first person: less, so the camera doesn't look into the chest).</summary>
        public float CrouchLeanScale { get; set; } = 1f;
        /// <summary>0..1: hold the arms in a balance pose (jump anticipation, air, the first moments after landing).</summary>
        public float AirArms { get; set; }
        /// <summary>Vertical speed (m/s) choosing between the rising and the bracing arm pose.</summary>
        public float AirVerticalSpeed { get; set; }
        /// <summary>The standing jump's anticipation crouch: arms swing back before take-off.</summary>
        public bool ArmsLoad { get; set; }
        /// <summary>0..1: a running leap (opposed arm swing) instead of a standing hop (both arms forward).</summary>
        public float ArmsRun { get; set; }
        /// <summary>A real jump is in the air (not a walk-off): un-tuck / split the legs while rising and at the top.</summary>
        public bool AirLegs { get; set; }
        public float ArmsWeight => _armW;
        public float LookWeight { get; set; }

        // ---- diagnostics (motion lab)
        public float PelvisOffset => _pelvis;
        public float Dip => _dip;
        public float LeftFootOffset => _lOff;
        public float RightFootOffset => _rOff;
        /// <summary>Sole height above the ground under it, estimated before IK (diagnostics).</summary>
        public float LeftHover => _lHover;
        public float RightHover => _rHover;
        public bool LeftLocked => _lLock.locked;
        public bool RightLocked => _rLock.locked;

        class FootLock
        {
            public bool locked, hasLast;
            public Transform ground, lastGround;
            public Vector3 local, lastLocal;   // lock point / last animated ball, in the ground's space (moving trains)
            public Vector3 corr, relFrom;      // xz pull from the animated foot to the lock (world)
            public float relT = -1f, relDur, relLift, lift;
            public float stanceW;               // 1 while the animated ball is (nearly) still on the ground
        }
        readonly FootLock _lLock = new FootLock(), _rLock = new FootLock();
        Transform _lGround, _rGround;
        float _stillT, _crouchW;
        Vector3 _lastPos; bool _hasLastPos;
        Vector3 _lPush, _rPush, _lPushWant, _rPushWant;   // toes kept out of a riser ahead

        static void ResetLock(FootLock L)
        {
            L.locked = false; L.hasLast = false; L.relT = -1f; L.corr = Vector3.zero; L.lift = 0f; L.relLift = 0f; L.stanceW = 0f;
        }

        Animator _anim;
        Transform _player;
        LayerMask _mask = Physics.DefaultRaycastLayers;
        float _lOff, _rOff, _pelvis, _feetW, _lookW;
        Vector3 _lN = Vector3.up, _rN = Vector3.up, _look;
        bool _lookInit;
        float _dip, _dipVel;
        float _lHover, _rHover;
        Transform _lFoot, _rFoot, _lToe, _rToe, _lShoulder, _rShoulder;
        float _armW, _armP, _armRun; float _leadSide = 1f;
        Transform _lHand, _rHand, _lHip, _rHip; float _legW;

        public void Setup(Animator anim, Transform playerRoot, LayerMask mask)
        {
            _anim = anim; _player = playerRoot; _mask = mask;
            if (anim != null && anim.isHuman)
            {
                _lFoot = anim.GetBoneTransform(HumanBodyBones.LeftFoot); _rFoot = anim.GetBoneTransform(HumanBodyBones.RightFoot);
                _lToe = anim.GetBoneTransform(HumanBodyBones.LeftToes); _rToe = anim.GetBoneTransform(HumanBodyBones.RightToes);
                _lShoulder = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm); _rShoulder = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
                _lHand = anim.GetBoneTransform(HumanBodyBones.LeftHand); _rHand = anim.GetBoneTransform(HumanBodyBones.RightHand);
                _lHip = anim.GetBoneTransform(HumanBodyBones.LeftUpperLeg); _rHip = anim.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            }
        }

        /// <summary>Push the hips down with this speed (m/s); the spring brings them back.</summary>
        public void Kick(float downSpeed)
        {
            if (downSpeed <= 0f) return;
            _dipVel -= downSpeed;
        }

        void OnAnimatorIK(int layerIndex)
        {
            if (layerIndex != 0 || _anim == null || !_anim.isHuman) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            // ---- landing dip spring
            _dipVel += (-_dip * dipStiffness - _dipVel * dipDamping) * dt;
            _dip = Mathf.Clamp(_dip + _dipVel * dt, -maxDip, 0.02f);
            if (_dip <= -maxDip && _dipVel < 0f) _dipVel = 0f;

            // ---- feet
            _feetW = Mathf.MoveTowards(_feetW, FeetIK ? 1f : 0f, dt * (FeetIK ? 6f : 10f));
            float baseY = transform.position.y;
            float wantL = 0f, wantR = 0f; Vector3 nL = Vector3.up, nR = Vector3.up;
            // teleported / snapped (respawn, net correction): forget the locks instead of stepping back across the map
            Vector3 here = transform.position;
            if (_hasLastPos && (here - _lastPos).sqrMagnitude > 1f) { ResetLock(_lLock); ResetLock(_rLock); }
            _lastPos = here; _hasLastPos = true;
            _lGround = _rGround = null;
            if (_feetW > 0.001f)
            {
                // probe where the foot will really be: a locked foot is held away from the animated one (stairs down:
                // the animated foot is already over the next step while the locked one still stands on this one)
                Probe(AvatarIKGoal.LeftFoot, baseY, _lLock.corr, ref wantL, ref nL, _lFoot, _lToe, ref _lHover, ref _lGround, ref _lPushWant);
                Probe(AvatarIKGoal.RightFoot, baseY, _rLock.corr, ref wantR, ref nR, _rFoot, _rToe, ref _rHover, ref _rGround, ref _rPushWant);
            }
            _stillT = BodyStill ? _stillT + dt : 0f;
            bool on = FeetIK && _feetW > 0.5f;
            UpdateLock(_lLock, _rLock, AvatarIKGoal.LeftFoot, _lFoot, _lToe, _lHover, on ? _lGround : null, dt);
            UpdateLock(_rLock, _lLock, AvatarIKGoal.RightFoot, _rFoot, _rToe, _rHover, on ? _rGround : null, dt);
            if (_lGround != null) wantL = Plant(wantL, _lHover, _lLock);
            if (_rGround != null) wantR = Plant(wantR, _rHover, _rLock);
            float kf = 1f - Mathf.Exp(-footSmoothing * dt);
            _lOff = Mathf.Lerp(_lOff, wantL * _feetW, kf);
            _rOff = Mathf.Lerp(_rOff, wantR * _feetW, kf);
            _lN = Vector3.Slerp(_lN, nL, kf); _rN = Vector3.Slerp(_rN, nR, kf);
            _lPush = Vector3.Lerp(_lPush, _lPushWant * _feetW, kf); _rPush = Vector3.Lerp(_rPush, _rPushWant * _feetW, kf);
            // hips drop so the feet can reach: fully for a planted foot; a swinging foot only needs what its clearance
            // doesn't already give (stairs down: the reaching foot over the next step no longer pulls the hips 25+ cm
            // down, folding the leg still planted on the step above)
            float needL = _lOff + (1f - Stance(_lLock)) * Mathf.Max(0f, _lHover) * _feetW;
            float needR = _rOff + (1f - Stance(_rLock)) * Mathf.Max(0f, _rHover) * _feetW;
            float pelvisWant = Mathf.Max(-maxPelvisDrop, Mathf.Min(0f, Mathf.Min(needL, needR)));
            _pelvis = Mathf.Lerp(_pelvis, pelvisWant, 1f - Mathf.Exp(-pelvisSmoothing * dt));

            // crouch depth: only while the feet are held by IK (else lowering the body would sink the feet)
            _crouchW = Mathf.MoveTowards(_crouchW, Mathf.Clamp01(CrouchDepth) * _feetW, dt * 4f);
            float crouchY = -crouchDrop * _crouchW, crouchPitch = crouchLean * _crouchW * CrouchLeanScale;
            bool anyBody = Mathf.Abs(_pelvis) > 1e-4f || Mathf.Abs(_dip) > 1e-4f || _crouchW > 1e-3f;
            if (anyBody)
            {
                var b = _anim.bodyPosition;
                b.y += _pelvis + crouchY + _dip * Mathf.Max(_feetW, 0.5f);
                _anim.bodyPosition = b;
            }
            float pitch = LeanPitch + crouchPitch + leapFallPitch * _armW * _armRun * Mathf.Clamp01(_armP);
            if (Mathf.Abs(LeanRoll) > 0.01f || Mathf.Abs(pitch) > 0.01f)
            {
                var t = transform;
                _anim.bodyRotation = Quaternion.AngleAxis(LeanRoll, t.forward) * Quaternion.AngleAxis(pitch, t.right) * _anim.bodyRotation;
            }
            float w = Mathf.Max(_feetW, anyBody ? Mathf.Clamp01(Mathf.Abs(_dip) * 20f) : 0f);
            if (w > 0.001f)
            {
                ApplyFoot(AvatarIKGoal.LeftFoot, _lOff, _lN, w, _lLock, _lPush);
                ApplyFoot(AvatarIKGoal.RightFoot, _rOff, _rN, w, _rLock, _rPush);
            }
            else
            {
                _anim.SetIKPositionWeight(AvatarIKGoal.LeftFoot, 0f); _anim.SetIKRotationWeight(AvatarIKGoal.LeftFoot, 0f);
                _anim.SetIKPositionWeight(AvatarIKGoal.RightFoot, 0f); _anim.SetIKRotationWeight(AvatarIKGoal.RightFoot, 0f);
            }

            // ---- arms in the air: hands forward at chest height on the way up, forward-down-out to brace on the way down
            // pose phase: -1 load (arms back) .. 0 rise (forward, shoulder height) .. 1 brace (forward-down-out), smoothed
            float pw = ArmsLoad ? -1f : Mathf.InverseLerp(1.5f, -3.5f, AirVerticalSpeed);
            if (!ArmsLoad) pw = pw * pw * (3f - 2f * pw);
            if (_armW <= 0.001f)
            {
                // engaging: start from the right phase; a running leap keeps whichever arm the stride had forward in front
                _armP = pw; _armRun = Mathf.Clamp01(ArmsRun);
                if (_lHand != null && _rHand != null) _leadSide = Vector3.Dot(_lHand.position - _rHand.position, transform.forward) > 0f ? -1f : 1f;
            }
            else { _armP = Mathf.MoveTowards(_armP, pw, dt * 7f); _armRun = Mathf.MoveTowards(_armRun, Mathf.Clamp01(ArmsRun), dt * 3f); }
            _armW = Mathf.MoveTowards(_armW, Mathf.Clamp01(AirArms), dt * (AirArms > _armW ? 12f : 4f));
            // the bones hold last frame's local pose but already ride this frame's root (the motor moved it in Update): no
            // root-motion correction (adding one put the hands 17 cm further ahead at a sprint and 12 cm higher at take-off)
            Vector3 moved = Vector3.zero;
            if (_armW > 0.001f && _lShoulder != null && _rShoulder != null)
            {
                ArmGoal(AvatarIKGoal.LeftHand, AvatarIKHint.LeftElbow, _lShoulder.position + moved, -1f, _armP);
                ArmGoal(AvatarIKGoal.RightHand, AvatarIKHint.RightElbow, _rShoulder.position + moved, 1f, _armP);
            }
            else
            {
                _anim.SetIKPositionWeight(AvatarIKGoal.LeftHand, 0f); _anim.SetIKPositionWeight(AvatarIKGoal.RightHand, 0f);
                _anim.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, 0f); _anim.SetIKHintPositionWeight(AvatarIKHint.RightElbow, 0f);
            }

            // ---- legs in the air: rising and at the top only (the clip's reaching legs take the landing), never on the ground
            bool feetFree = w <= 0.001f;
            float legWant = AirLegs && feetFree ? legMaxWeight * Mathf.InverseLerp(-3.5f, -0.5f, AirVerticalSpeed) : 0f;
            _legW = Mathf.MoveTowards(_legW, legWant, dt * 8f);
            if (!feetFree) _legW = 0f;
            if (_legW > 0.001f && _lHip != null && _rHip != null)
            {
                LegGoal(AvatarIKGoal.LeftFoot, AvatarIKHint.LeftKnee, _lHip.position + moved, -1f);
                LegGoal(AvatarIKGoal.RightFoot, AvatarIKHint.RightKnee, _rHip.position + moved, 1f);
            }
            else if (feetFree)
            {
                _anim.SetIKHintPositionWeight(AvatarIKHint.LeftKnee, 0f); _anim.SetIKHintPositionWeight(AvatarIKHint.RightKnee, 0f);
            }

            // ---- look
            _lookW = Mathf.MoveTowards(_lookW, LookWeight, dt * 2.5f);
            if (_lookW > 0.001f)
            {
                if (!_lookInit) { _look = LookTarget; _lookInit = true; }
                _look = Vector3.Lerp(_look, LookTarget, 1f - Mathf.Exp(-8f * dt));
                _anim.SetLookAtWeight(_lookW, 0.12f, 0.75f, 1f, 0.55f);
                _anim.SetLookAtPosition(_look);
            }
            else { _anim.SetLookAtWeight(0f); _lookInit = false; }
        }

        void Probe(AvatarIKGoal goal, float baseY, Vector3 shift, ref float offset, ref Vector3 normal, Transform foot, Transform toe, ref float hover, ref Transform ground, ref Vector3 push)
        {
            Vector3 p = _anim.GetIKPosition(goal);
            push = Vector3.zero;
            // the foot stands on the higher of the ground under its heel (ankle) and its ball (toe bone): facing a riser
            // (stairs up, a kerb) with the ball over the step, the forefoot rests on it. If only the shoe tip would be
            // inside the riser, the foot is pulled back from it instead.
            if (!Ground(new Vector3(p.x + shift.x, 0f, p.z + shift.z), baseY, out var hit)) return;
            if (foot != null && toe != null)
            {
                Vector3 heel = p + shift;
                Vector3 ball = heel + (toe.position - foot.position);
                Vector3 fwd = ball - heel; fwd.y = 0f;
                if (Ground(ball, baseY, out var hb) && hb.point.y > hit.point.y + 0.01f) hit = hb;
                else if (fwd.sqrMagnitude > 1e-4f)
                {
                    float reach = fwd.magnitude + toeTipReach;
                    Vector3 from = new Vector3(heel.x, hit.point.y + 0.03f, heel.z);
                    int n = Physics.RaycastNonAlloc(from, fwd.normalized, _hits, reach, _mask, QueryTriggerInteraction.Ignore);
                    float d = reach;
                    for (int i = 0; i < n; i++)
                    {
                        var h = _hits[i];
                        if (h.collider == null || (_player != null && h.collider.transform.IsChildOf(_player))) continue;
                        if (Vector3.Angle(h.normal, Vector3.up) > 60f) d = Mathf.Min(d, h.distance);
                    }
                    if (d < reach) push = -fwd.normalized * Mathf.Min(reach - d, 0.12f);
                }
            }
            ground = hit.collider.transform;
            // 1) terrain: shift by how much higher/lower the ground under this foot is than the clips' floor
            offset = Mathf.Clamp(hit.point.y - baseY - clipFloorOffset, -maxFootOffset, maxFootOffset);
            normal = hit.normal;
            // 2) plant: the clips don't agree on where the sole is (idle hovers by the capsule's skin gap, the sprint's
            // stance reaches below the root plane). Estimate this frame's sole from the ankle goal and the toe (its offset
            // from the ankle taken from last frame's pose) and put a low foot exactly on the ground.
            float sole = p.y - ankleToSole;
            if (foot != null && toe != null) sole = Mathf.Min(sole, p.y + (toe.position.y - foot.position.y) - toeToSole);
            float hov = sole + offset - hit.point.y;
            hover = hov;
        }

        /// <summary>
        /// Plant: put a low foot exactly on the ground — but only a foot in stance (locked, or its animated ball nearly still
        /// relative to the ground). A swinging foot keeps its clearance (pinning it made walks drag their toes and pulled the
        /// hips down ~8 cm). A sole below the ground is always lifted out.
        /// </summary>
        float Plant(float terrain, float hov, FootLock L)
        {
            float k = hov < 0f ? 1f : (1f - Mathf.Clamp01((hov - plantBand) / Mathf.Max(0.001f, plantFade))) * (L.locked ? 1f : L.stanceW);
            if (k <= 0f) return terrain;
            return Mathf.Clamp(terrain - Mathf.Clamp(hov, -maxPlantCorrection, maxPlantCorrection) * k, -maxFootOffset, maxFootOffset);
        }
        static readonly RaycastHit[] _hits = new RaycastHit[6];

        /// <summary>Nearest walkable (≤ 50°) ground under xz, ignoring the player's own colliders.</summary>
        bool Ground(Vector3 at, float baseY, out RaycastHit hit)
        {
            hit = default;
            Vector3 origin = new Vector3(at.x, baseY + 0.55f, at.z);
            float len = 0.55f + maxFootOffset + 0.1f;
            int n = Physics.RaycastNonAlloc(origin, Vector3.down, _hits, len, _mask, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue; int bi = -1;
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (h.collider == null || (_player != null && h.collider.transform.IsChildOf(_player))) continue;
                if (h.distance < best) { best = h.distance; bi = i; }
            }
            if (bi < 0) return false;
            hit = _hits[bi];
            return Vector3.Angle(hit.normal, Vector3.up) <= 50f;   // walls / edges: leave the foot alone
        }

        /// <summary>
        /// Foot lock: the animated ball of the foot (toe bone) is followed until the foot is planted, then held where it
        /// touched down (in the space of the ground under it) while the clip's stance plays; the clip lifting the foot hands
        /// it back over releaseTime. A lock stretched too far, or a foot left out of the idle pose once the body stands
        /// still (after a stop or a slow turn), is released with a short procedural step instead of sliding.
        /// </summary>
        void UpdateLock(FootLock L, FootLock other, AvatarIKGoal goal, Transform foot, Transform toe, float hov, Transform ground, float dt)
        {
            Vector3 ball = _anim.GetIKPosition(goal);
            if (foot != null && toe != null) ball += toe.position - foot.position;
            if (ground == null)
            {
                if (L.locked) Release(L, L.corr, releaseTime, 0f);
                L.hasLast = false; L.stanceW = 0f;
            }
            else
            {
                Vector3 lp = ground.InverseTransformPoint(ball);
                float spd = 999f;
                if (L.hasLast && L.lastGround == ground) { Vector3 d = ground.TransformVector(lp - L.lastLocal); d.y = 0f; spd = d.magnitude / dt; }
                L.lastLocal = lp; L.lastGround = ground; L.hasLast = true;
                L.stanceW = spd >= 999f ? L.stanceW : Mathf.Clamp01((2f * lockSpeed - spd) / Mathf.Max(0.01f, lockSpeed));
                if (L.locked)
                {
                    Vector3 at = L.ground != null ? L.ground.TransformPoint(L.local) : L.local;
                    Vector3 c = at - ball; c.y = 0f;
                    float dist = c.magnitude;
                    bool otherStepping = other.relT >= 0f && other.relLift > 0f;
                    if (!footLock || hov > unlockLift) Release(L, c, releaseTime, 0f);
                    else if (dist > maxLockDistance) Release(L, c, stepTime, Mathf.Min(dist, 0.25f) * stepLiftPerMetre);
                    else if (_stillT > 0.15f && dist > settleDistance && !otherStepping && dist >= OtherDist(other))
                        Release(L, c, stepTime, Mathf.Min(dist, 0.25f) * stepLiftPerMetre);
                    else L.corr = c;
                }
                else if (footLock && L.relT < 0f && hov < lockBand && (spd < lockSpeed || Braking))
                {
                    L.locked = true; L.ground = ground; L.local = lp; L.corr = Vector3.zero;
                }
            }
            if (L.relT >= 0f)
            {
                L.relT += dt;
                float k = L.relT / Mathf.Max(0.01f, L.relDur);
                if (k >= 1f) { L.relT = -1f; L.corr = Vector3.zero; L.lift = 0f; L.relLift = 0f; }
                else
                {
                    float s = k * k * (3f - 2f * k);
                    L.corr = L.relFrom * (1f - s);
                    L.lift = L.relLift * Mathf.Sin(k * Mathf.PI);
                }
            }
        }

        void ArmGoal(AvatarIKGoal hand, AvatarIKHint elbow, Vector3 shoulder, float side, float p)
        {
            var tr = transform;
            Vector3 f = Vector3.ProjectOnPlane(tr.forward, Vector3.up).normalized, r = Vector3.Cross(Vector3.up, f) * side, u = Vector3.up;
            Vector3 At(Vector3 o, float asym) => shoulder + r * o.x + u * o.y + f * (o.z + asym);
            // a little asymmetry (left hand slightly further forward) so it never reads as a mirrored pose
            float asym = -side * 0.03f;
            bool lead = side == _leadSide;
            Vector3 rise = Vector3.Lerp(At(armRise, asym), At(lead ? armRunLead : armRunTrail, 0f), _armRun);
            Vector3 riseHint = Vector3.Lerp(At(elbowRise, 0f), At(lead ? elbowRise : elbowTrail, 0f), _armRun);
            Vector3 goal, hint;
            if (p < 0f) { goal = Vector3.Lerp(rise, At(armLoad, 0f), -p); hint = riseHint - f * 0.12f * -p; }
            else { goal = Vector3.Lerp(rise, At(armBrace, asym), p); hint = Vector3.Lerp(riseHint, At(elbowBrace, 0f), p); }
            float w = _armW * armMaxWeight;
            _anim.SetIKPosition(hand, goal);
            _anim.SetIKPositionWeight(hand, w);
            _anim.SetIKHintPosition(elbow, hint);
            _anim.SetIKHintPositionWeight(elbow, w);
        }

        void LegGoal(AvatarIKGoal foot, AvatarIKHint knee, Vector3 hip, float side)
        {
            Vector3 f = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized, r = Vector3.Cross(Vector3.up, f) * side, u = Vector3.up;
            Vector3 At(Vector3 o) => hip + r * o.x + u * o.y + f * o.z;
            bool lead = side == -_leadSide;   // the leg opposite the leading arm
            Vector3 goal = Vector3.Lerp(At(legHop), At(lead ? legRunLead : legRunTrail), _armRun);
            Vector3 hint = hip + f * (lead || _armRun < 0.5f ? 0.45f : 0.20f) - u * 0.38f + r * 0.04f;   // knees forward
            _anim.SetIKPosition(foot, goal);
            _anim.SetIKPositionWeight(foot, _legW);
            _anim.SetIKRotationWeight(foot, 0f);
            _anim.SetIKHintPosition(knee, hint);
            _anim.SetIKHintPositionWeight(knee, _legW);
        }

        static float Stance(FootLock L) => L.locked ? 1f : L.stanceW;

        float OtherDist(FootLock o) => o.locked ? o.corr.magnitude : 0f;

        static void Release(FootLock L, Vector3 from, float dur, float lift)
        {
            L.locked = false; L.relFrom = from; L.relT = 0f; L.relDur = dur; L.relLift = lift; L.corr = from; L.lift = 0f;
        }

        void ApplyFoot(AvatarIKGoal goal, float offset, Vector3 n, float w, FootLock L, Vector3 push)
        {
            // goals are world positions from the animation (moving the body does not move them): keep the animated
            // swing height, shifted by how much higher/lower the ground under this foot is than the capsule base
            Vector3 p = _anim.GetIKPosition(goal);
            Quaternion r = _anim.GetIKRotation(goal);
            float lift = p.y - transform.position.y - (goal == AvatarIKGoal.LeftFoot ? _anim.leftFeetBottomHeight : _anim.rightFeetBottomHeight);
            p.y += offset;
            if (L != null) { p.x += L.corr.x; p.z += L.corr.z; p.y += L.lift; }
            p.x += push.x; p.z += push.z;
            _anim.SetIKPosition(goal, p);
            _anim.SetIKPositionWeight(goal, w);
            // a low (planted) foot keeps the clip's world orientation, aligned to the ground's slope: lowering the hips
            // (crouch depth, stairs) bends the knees more, and without a rotation goal the foot would tip with the shin
            // and dig its toes into the floor. Mid-swing the clip's foot motion is left alone.
            float plant = Mathf.Clamp01(1f - lift / 0.12f);
            if (plant > 0.01f)
            {
                _anim.SetIKRotation(goal, Vector3.Angle(n, Vector3.up) > 0.5f ? Quaternion.FromToRotation(Vector3.up, n) * r : r);
                _anim.SetIKRotationWeight(goal, w * plant);
            }
            else _anim.SetIKRotationWeight(goal, 0f);
        }
    }
}
