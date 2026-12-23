using System.Collections.Generic;
using UnityEngine;

namespace HollowHours.Character
{
    /// <summary>What the face is doing. Picked automatically from the Animator (Tension / Downed / Dead / speed) unless
    /// a game system overrides it with <see cref="CharacterFace.SetMood"/>.</summary>
    public enum FaceMood { Neutral = 0, Fear = 1, Pain = 2, Exertion = 3, Dead = 4, Relief = 5 }

    /// <summary>
    /// Facial life for a survivor (owner: character). On the prefab root next to <see cref="CharacterVisuals"/>.
    /// Purely cosmetic and local (every client runs it for every visible survivor; nothing is networked):
    ///  * blinking (random 2-6 s, double blinks, lids follow the gaze down, slower/heavier blinks when exhausted)
    ///  * eyes: eye bones aim at a look target, with saccades (small quick jumps) and fixation drift
    ///  * head + neck turn toward the look target (remote survivors: the local camera when it is close and in front,
    ///    else the nearest other survivor, else a slow idle glance). Skipped while another system owns the look
    ///    (feel's SurvivorIK on the local player sets look weight; see <see cref="CharacterVisuals.ExternalLook"/>)
    ///  * breathing: chest + shoulders, faster and deeper after sprinting, ragged when downed
    ///  * expressions from the ARKit-style blend shapes on the Head mesh: worried neutral, fear (Tension), pain (Downed),
    ///    exertion (after running), dead (eyes almost closed)
    /// LOD: works only while the LOD0 head renders (blend shapes exist on LOD0 only); breathing/eyes run at any LOD
    /// within 25 m. Cost: a few dozen quaternion ops per character per frame.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(200)]   // after the animator and most gameplay LateUpdates; before the camera (CameraRig is 1000+)
    public sealed class CharacterFace : MonoBehaviour
    {
        [SerializeField] SkinnedMeshRenderer face;
        [SerializeField] Transform leftEye, rightEye;
        [SerializeField] Animator animator;
        [Header("Tuning")]
        [SerializeField, Range(0f, 1f)] float worry = 0.18f;
        [SerializeField] float headYawLimit = 65f, headPitchLimit = 32f;
        [SerializeField] float eyeYawLimit = 28f, eyePitchUp = 18f, eyePitchDown = 24f;
        [SerializeField] float socialRange = 6.5f;
        [SerializeField] float breathAmplitude = 0.9f;   // degrees of chest pitch at rest

        // ---- public API -------------------------------------------------------------------------------------------
        /// <summary>Explicit look target (an interactable, a sound, the hunter). Null = automatic.</summary>
        public Transform LookTarget { get; set; }
        /// <summary>Explicit look point (world), used when LookTarget is null and HasLookPoint.</summary>
        public Vector3 LookPoint { get; set; }
        public bool HasLookPoint { get; set; }
        public FaceMood Mood => _mood;

        /// <summary>Force a mood for some seconds (0 = until cleared with ClearMood).</summary>
        public void SetMood(FaceMood mood, float seconds = 2f)
        {
            _forcedMood = mood; _forcedUntil = seconds > 0f ? _now + seconds : float.MaxValue;
        }
        public void ClearMood() => _forcedUntil = 0f;

        /// <summary>Close both eyes for a moment now (e.g. flinch at a flash or a loud bang).</summary>
        public void Flinch() { _blinkT = 0f; _blinking = true; _blinkDur = 0.32f; _flinchUntil = _now + 0.6f; }

        public static IReadOnlyList<CharacterFace> All => s_all;

#if UNITY_EDITOR
        public void EditorSetup(SkinnedMeshRenderer headRenderer, Transform eyeL, Transform eyeR, Animator anim)
        {
            face = headRenderer; leftEye = eyeL; rightEye = eyeR; animator = anim;
        }
#endif

        // ---- internals --------------------------------------------------------------------------------------------
        static readonly List<CharacterFace> s_all = new List<CharacterFace>();
        enum S { BlinkL, BlinkR, Squint, Wide, BrowInnerUp, BrowDown, BrowOuterUp, MouthFrown, MouthStretch, MouthPress, JawOpen, NoseSneer, CheekSquint, Smile, Count }
        static readonly string[] ShapeNames =
            { "Blink_L", "Blink_R", "Squint", "Wide", "BrowInnerUp", "BrowDown", "BrowOuterUp", "MouthFrown", "MouthStretch", "MouthPress", "JawOpen", "NoseSneer", "CheekSquint", "Smile" };
        readonly int[] _shape = new int[(int)S.Count];
        readonly float[] _w = new float[(int)S.Count];     // current weights 0..1
        readonly float[] _tgt = new float[(int)S.Count];

        CharacterVisuals _vis;
        Transform _head, _neck, _chest, _shL, _shR;
        Quaternion _eyeRestL, _eyeRestR;         // eye local rotation in the bind pose (the animator writes ~this every frame)
        Vector3 _headFwdLocal, _headUpLocal;      // root forward/up expressed in head space at bind
        Vector3 _eyeFwdLocalL, _eyeFwdLocalR;
        bool _ready, _hasShapes;

        static readonly int P_Speed = Animator.StringToHash("Speed");
        static readonly int P_Tension = Animator.StringToHash("Tension");
        static readonly int P_Downed = Animator.StringToHash("Downed");
        static readonly int P_Dead = Animator.StringToHash("Dead");
        static readonly int P_Reviving = Animator.StringToHash("Reviving");
        bool _pSpeed, _pTension, _pDowned, _pDead, _pReviving;

        FaceMood _mood, _forcedMood;
        float _forcedUntil;
        // blink
        float _nextBlink = 2f, _blinkT, _blinkDur = 0.22f, _flinchUntil;
        bool _blinking, _doubleBlink;
        // gaze
        Vector3 _gazeDir;               // smoothed world direction the eyes aim at (before saccades)
        Vector2 _saccade, _saccadeTarget;
        float _nextSaccade, _nextTargetPick, _idleGlanceUntil;
        Vector3 _idleGlance;
        Vector3 _lookPoint; bool _lookValid;
        float _headW;
        Quaternion _headOffset = Quaternion.identity;
        // breathing / exertion
        float _breathPhase, _exertion, _breathRate = 0.23f;
        // external look owner (feel's SurvivorIK on the local player)
        Component _ik; System.Func<float> _ikLookWeight; bool _ikChecked;

        void Awake()
        {
            _vis = GetComponent<CharacterVisuals>();
            if (animator == null) animator = GetComponentInChildren<Animator>(true);
            Init();
        }

        void OnEnable() { if (!s_all.Contains(this)) s_all.Add(this); }
        void OnDisable() { s_all.Remove(this); }

        void Init()
        {
            if (animator == null || !animator.isHuman) return;
            _head = animator.GetBoneTransform(HumanBodyBones.Head);
            _neck = animator.GetBoneTransform(HumanBodyBones.Neck);
            _chest = animator.GetBoneTransform(HumanBodyBones.UpperChest) ?? animator.GetBoneTransform(HumanBodyBones.Chest);
            _shL = animator.GetBoneTransform(HumanBodyBones.LeftShoulder);
            _shR = animator.GetBoneTransform(HumanBodyBones.RightShoulder);
            if (leftEye == null) leftEye = animator.GetBoneTransform(HumanBodyBones.LeftEye);
            if (rightEye == null) rightEye = animator.GetBoneTransform(HumanBodyBones.RightEye);
            if (_head == null) return;
            // bind-pose frames (Awake runs before the first animator pass: the prefab is still in its bind pose)
            var root = transform;
            _headFwdLocal = Quaternion.Inverse(_head.rotation) * root.forward;
            _headUpLocal = Quaternion.Inverse(_head.rotation) * root.up;
            if (leftEye != null) { _eyeRestL = leftEye.localRotation; _eyeFwdLocalL = Quaternion.Inverse(leftEye.rotation) * root.forward; }
            if (rightEye != null) { _eyeRestR = rightEye.localRotation; _eyeFwdLocalR = Quaternion.Inverse(rightEye.rotation) * root.forward; }
            _hasShapes = false;
            var mesh = face != null ? face.sharedMesh : null;
            for (int i = 0; i < _shape.Length; i++)
            {
                _shape[i] = -1;
                if (mesh == null) continue;
                _shape[i] = mesh.GetBlendShapeIndex(ShapeNames[i]);
                if (_shape[i] < 0)   // importers sometimes prefix the mesh name ("Head.Blink_L")
                    for (int k = 0; k < mesh.blendShapeCount; k++)
                        if (mesh.GetBlendShapeName(k).EndsWith(ShapeNames[i])) { _shape[i] = k; break; }
                if (_shape[i] >= 0) _hasShapes = true;
            }
            foreach (var p in animator.parameters)
            {
                if (p.nameHash == P_Speed) _pSpeed = true;
                else if (p.nameHash == P_Tension) _pTension = true;
                else if (p.nameHash == P_Downed) _pDowned = true;
                else if (p.nameHash == P_Dead) _pDead = true;
                else if (p.nameHash == P_Reviving) _pReviving = true;
            }
            _gazeDir = root.forward;
            _breathPhase = Random.value * 6.28f;
            _nextBlink = Random.Range(0.5f, 4f);
            _ready = true;
        }

        float ExternalLookWeight()
        {
            if (_vis != null && _vis.ExternalLook) return 1f;
            if (!_ikChecked)
            {
                _ikChecked = true;
                _ik = GetComponent("SurvivorIK");
                if (_ik != null)
                {
                    var pi = _ik.GetType().GetProperty("LookWeight");
                    var g = pi != null ? pi.GetGetMethod() : null;
                    if (g != null) _ikLookWeight = (System.Func<float>)System.Delegate.CreateDelegate(typeof(System.Func<float>), _ik, g, false);
                }
            }
            else if (_ik == null && Time.frameCount % 60 == 0) _ikChecked = false;   // added later by PlayerAnimatorDriver
            return _ik != null && _ikLookWeight != null && ((Behaviour)_ik).isActiveAndEnabled ? _ikLookWeight() : 0f;
        }

        float _now, _editorClock;

        void LateUpdate() => Tick(Time.deltaTime, Time.time);

        /// <summary>Editor tools (screenshots): advance the face by dt seconds on a private clock.</summary>
        public void EditorStep(float dt)
        {
            if (!_ready) { _vis = GetComponent<CharacterVisuals>(); Init(); }
            _editorClock += dt;
            Tick(dt, _editorClock);
        }

        void Tick(float deltaTime, float now)
        {
            if (!_ready) { Init(); if (!_ready) return; }
            if (animator == null || !animator.enabled) return;
            _now = now;
            float dt = Mathf.Min(deltaTime, 0.1f);
            if (dt <= 0f) return;
            var cam = Camera.main;
            bool firstPerson = _vis != null && _vis.IsFirstPerson;
            bool visible = _vis == null || _vis.IsVisible;
            if (!visible) return;
            float camDist = cam != null ? Vector3.Distance(cam.transform.position, _head.position) : 0f;
            if (!firstPerson && camDist > 25f) return;   // too small to see any of it

            // ---- state from the animator
            float speed = _pSpeed ? animator.GetFloat(P_Speed) : 0f;
            float tension = _pTension ? animator.GetFloat(P_Tension) : 0f;
            bool downed = _pDowned && animator.GetBool(P_Downed);
            bool dead = _pDead && animator.GetBool(P_Dead);
            bool reviving = _pReviving && animator.GetBool(P_Reviving);
            float ex = speed > 4.2f ? 1f : speed > 2.6f ? 0.45f : 0f;
            _exertion = ex > _exertion ? Mathf.MoveTowards(_exertion, ex, dt * 0.25f) : Mathf.MoveTowards(_exertion, ex, dt / 14f);
            var mood = dead ? FaceMood.Dead : downed ? FaceMood.Pain : tension > 0.35f ? FaceMood.Fear
                     : _exertion > 0.35f ? FaceMood.Exertion : FaceMood.Neutral;
            if (_now < _forcedUntil && !dead) mood = _forcedMood;
            _mood = mood;

            Breathe(dt, mood);
            if (mood == FaceMood.Dead) { DeadFace(dt); return; }

            // ---- look target (every 0.25 s) + head turn
            float ext = ExternalLookWeight();
            if (_now >= _nextTargetPick) { PickTarget(cam, firstPerson); _nextTargetPick = _now + 0.25f; }
            bool headLook = !firstPerson && ext < 0.01f && !downed && !reviving && speed < 4.5f;
            float wantW = headLook && _lookValid ? (speed > 2.6f ? 0.45f : 1f) : 0f;
            _headW = Mathf.MoveTowards(_headW, wantW, dt * 2f);
            Vector3 lookPt = _lookValid ? _lookPoint : _head.position + transform.forward * 5f;
            if (_headW > 0.001f) TurnHead(lookPt, dt);
            else _headOffset = Quaternion.Slerp(_headOffset, Quaternion.identity, 1f - Mathf.Exp(-6f * dt));

            // ---- eyes (after the head moved)
            if (!firstPerson) AimEyes(lookPt, ext > 0.01f, dt, mood);

            // ---- expression + blink
            if (_hasShapes && face != null && (face.isVisible || !Application.isPlaying)) Express(dt, mood, tension);   // edit-mode shots: not rendered yet
        }

        void PickTarget(Camera cam, bool firstPerson)
        {
            _lookValid = false;
            if (LookTarget != null) { _lookPoint = LookTarget.position; _lookValid = true; return; }
            if (HasLookPoint) { _lookPoint = LookPoint; _lookValid = true; return; }
            if (firstPerson) return;
            var fwd = transform.forward; var hp = _head.position;
            // 1. the local player's camera (someone is looking at me): eye contact when close and in front
            if (cam != null)
            {
                var to = cam.transform.position - hp;
                float d = to.magnitude;
                if (d < socialRange && d > 0.4f && Vector3.Dot(fwd, to / d) > 0.15f &&
                    Vector3.Dot(cam.transform.forward, -to / d) > 0.5f)
                { _lookPoint = cam.transform.position; _lookValid = true; return; }
            }
            // 2. the nearest other survivor in front
            float best = socialRange;
            for (int i = 0; i < s_all.Count; i++)
            {
                var o = s_all[i];
                if (o == this || o._head == null || (o._vis != null && !o._vis.IsVisible)) continue;
                var to = o._head.position - hp; float d = to.magnitude;
                if (d < best && d > 0.3f && Vector3.Dot(fwd, to / d) > 0.2f) { best = d; _lookPoint = o._head.position; _lookValid = true; }
            }
            if (_lookValid) return;
            // 3. idle glances: mostly ahead, now and then to a side / down (uneasy, scanning the dark)
            if (_now > _idleGlanceUntil)
            {
                float yaw = Random.value < 0.6f ? Random.Range(-12f, 12f) : Random.Range(-55f, 55f);
                float pitch = Random.Range(-14f, 6f);
                _idleGlance = Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.AngleAxis(-pitch, transform.right) * fwd;
                _idleGlanceUntil = _now + Random.Range(1.8f, 5f);
            }
            _lookPoint = hp + _idleGlance * 6f; _lookValid = true;
        }

        void TurnHead(Vector3 target, float dt)
        {
            var up = transform.up;
            var fwdBody = transform.forward;
            var d = target - _head.position;
            if (d.sqrMagnitude < 1e-4f) return;
            d.Normalize();
            // clamp the target direction relative to the body
            var flat = Vector3.ProjectOnPlane(d, up);
            float yaw = flat.sqrMagnitude > 1e-6f ? Vector3.SignedAngle(fwdBody, flat, up) : 0f;
            float pitch = Mathf.Asin(Mathf.Clamp(Vector3.Dot(d, up), -1f, 1f)) * Mathf.Rad2Deg;
            yaw = Mathf.Clamp(yaw, -headYawLimit, headYawLimit);
            pitch = Mathf.Clamp(pitch, -headPitchLimit, headPitchLimit * 0.8f);
            // the eyes do part of the work: the head turns ~70 % of the way
            var want = Quaternion.AngleAxis(yaw * 0.7f, up) * Quaternion.AngleAxis(-pitch * 0.6f, transform.right) * fwdBody;
            // current animated head facing
            var cur = _head.rotation * _headFwdLocal;
            var delta = Quaternion.FromToRotation(cur, want);
            delta = Quaternion.Slerp(Quaternion.identity, delta, _headW);
            _headOffset = Quaternion.Slerp(_headOffset, delta, 1f - Mathf.Exp(-5f * dt));
            // neck 35 %, head 65 % (world-space pre-rotation keeps the animated motion underneath)
            if (_neck != null)
            {
                var n = Quaternion.Slerp(Quaternion.identity, _headOffset, 0.35f);
                _neck.rotation = n * _neck.rotation;
                var h = Quaternion.Slerp(Quaternion.identity, _headOffset, 0.65f);
                _head.rotation = h * _head.rotation;
            }
            else _head.rotation = _headOffset * _head.rotation;
        }

        void AimEyes(Vector3 target, bool external, float dt, FaceMood mood)
        {
            if (leftEye == null || rightEye == null) return;
            // saccades: quick jumps to a nearby fixation point every 0.3-2.2 s, tiny drift in between
            if (_now >= _nextSaccade)
            {
                float spread = mood == FaceMood.Fear ? 7f : mood == FaceMood.Pain ? 3f : 4.5f;
                _saccadeTarget = new Vector2(Random.Range(-spread, spread), Random.Range(-spread * 0.55f, spread * 0.55f));
                if (Random.value < 0.35f) _saccadeTarget *= 0.2f;   // return to centre often
                _nextSaccade = _now + (mood == FaceMood.Fear ? Random.Range(0.15f, 0.9f) : Random.Range(0.35f, 2.2f));
            }
            _saccade = Vector2.Lerp(_saccade, _saccadeTarget, 1f - Mathf.Exp(-28f * dt));   // ~40 ms jump
            if (!external)
            {   // animated (or untouched) eyes start from the bind rotation each frame: no roll drift
                leftEye.localRotation = _eyeRestL; rightEye.localRotation = _eyeRestR;
            }
            var headRot = _head.rotation;
            var hf = headRot * _headFwdLocal; var hu = headRot * _headUpLocal; var hr = Vector3.Cross(hu, hf);
            Vector3 dir;
            if (external)
            {
                dir = (leftEye.rotation * _eyeFwdLocalL + rightEye.rotation * _eyeFwdLocalR).normalized;   // IK already aimed them
            }
            else
            {
                var mid = (leftEye.position + rightEye.position) * 0.5f;
                var want = (target - mid).normalized;
                if (_gazeDir.sqrMagnitude < 0.5f) _gazeDir = want;
                _gazeDir = Vector3.Slerp(_gazeDir, want, 1f - Mathf.Exp(-14f * dt)).normalized;
                dir = _gazeDir;
            }
            // to head-space yaw/pitch, clamp, add saccade
            float yaw = Mathf.Atan2(Vector3.Dot(dir, hr), Vector3.Dot(dir, hf)) * Mathf.Rad2Deg + _saccade.x;
            float pitch = Mathf.Asin(Mathf.Clamp(Vector3.Dot(dir, hu), -1f, 1f)) * Mathf.Rad2Deg + _saccade.y;
            yaw = Mathf.Clamp(yaw, -eyeYawLimit, eyeYawLimit);
            pitch = Mathf.Clamp(pitch, -eyePitchDown, eyePitchUp);
            _eyePitch = pitch;
            var aim = Quaternion.AngleAxis(yaw, hu) * Quaternion.AngleAxis(-pitch, hr) * hf;
            AimEye(leftEye, _eyeFwdLocalL, aim);
            AimEye(rightEye, _eyeFwdLocalR, aim);
        }
        float _eyePitch;

        static void AimEye(Transform eye, Vector3 fwdLocal, Vector3 aim)
        {
            var cur = eye.rotation * fwdLocal;
            eye.rotation = Quaternion.FromToRotation(cur, aim) * eye.rotation;
        }

        void Breathe(float dt, FaceMood mood)
        {
            if (_chest == null) return;
            float rate = mood == FaceMood.Dead ? 0f : 0.23f + _exertion * 0.42f + (mood == FaceMood.Fear ? 0.12f : 0f) + (mood == FaceMood.Pain ? 0.2f : 0f);
            _breathRate = Mathf.Lerp(_breathRate, rate, 1f - Mathf.Exp(-1.5f * dt));
            _breathPhase += dt * _breathRate * Mathf.PI * 2f;
            if (_breathPhase > Mathf.PI * 2f) _breathPhase -= Mathf.PI * 2f;
            // inhale shorter than exhale: skewed sine
            float s = Mathf.Sin(_breathPhase + 0.35f * Mathf.Sin(_breathPhase));
            if (mood == FaceMood.Pain) s += 0.25f * Mathf.Sin(_breathPhase * 3.1f);   // ragged
            float amp = (breathAmplitude + _exertion * 1.8f + (mood == FaceMood.Pain ? 0.8f : 0f)) * (mood == FaceMood.Dead ? 0f : 1f);
            var right = transform.right;
            _chest.rotation = Quaternion.AngleAxis(-s * amp, right) * _chest.rotation;
            float sh = s * amp * 0.6f;
            if (_shL != null) _shL.rotation = Quaternion.AngleAxis(sh, transform.forward) * _shL.rotation;
            if (_shR != null) _shR.rotation = Quaternion.AngleAxis(-sh, transform.forward) * _shR.rotation;
            _breath01 = s * 0.5f + 0.5f;
        }
        float _breath01;

        void DeadFace(float dt)
        {
            if (!_hasShapes || face == null) return;
            for (int i = 0; i < _tgt.Length; i++) _tgt[i] = 0f;
            _tgt[(int)S.BlinkL] = 0.86f; _tgt[(int)S.BlinkR] = 0.82f; _tgt[(int)S.JawOpen] = 0.12f;
            Apply(dt, 1.5f);
        }

        void Express(float dt, FaceMood mood, float tension)
        {
            for (int i = 0; i < _tgt.Length; i++) _tgt[i] = 0f;
            // resting face: a trace of worry and pressed lips (a horror night, not a photo booth)
            _tgt[(int)S.BrowInnerUp] = worry;
            _tgt[(int)S.MouthPress] = 0.12f;
            switch (mood)
            {
                case FaceMood.Fear:
                    float f = Mathf.Clamp01(Mathf.Max(tension, 0.6f));
                    _tgt[(int)S.BrowInnerUp] = 0.7f * f; _tgt[(int)S.BrowOuterUp] = 0.25f * f; _tgt[(int)S.Wide] = 0.4f * f;
                    _tgt[(int)S.MouthStretch] = 0.25f * f; _tgt[(int)S.JawOpen] = 0.06f + 0.05f * _breath01; _tgt[(int)S.MouthPress] = 0f;
                    break;
                case FaceMood.Pain:
                    _tgt[(int)S.BrowDown] = 0.5f; _tgt[(int)S.BrowInnerUp] = 0.45f; _tgt[(int)S.Squint] = 0.65f;
                    _tgt[(int)S.NoseSneer] = 0.35f; _tgt[(int)S.CheekSquint] = 0.4f; _tgt[(int)S.MouthStretch] = 0.45f;
                    _tgt[(int)S.JawOpen] = 0.08f + 0.1f * _breath01; _tgt[(int)S.MouthPress] = 0f;
                    break;
                case FaceMood.Exertion:
                    float e = Mathf.Clamp01(_exertion);
                    _tgt[(int)S.JawOpen] = (0.1f + 0.18f * _breath01) * e; _tgt[(int)S.BrowInnerUp] = Mathf.Max(worry, 0.35f * e);
                    _tgt[(int)S.Squint] = 0.2f * e; _tgt[(int)S.MouthPress] = 0f; _tgt[(int)S.MouthStretch] = 0.12f * e;
                    break;
                case FaceMood.Relief:
                    _tgt[(int)S.BrowInnerUp] = 0.35f; _tgt[(int)S.Smile] = 0.25f; _tgt[(int)S.MouthPress] = 0f;
                    break;
            }
            // blink: random 2-6 s (faster when afraid), a third of them doubled; lids follow the gaze down a little
            float lidFollow = Mathf.Clamp01(-_eyePitch / 24f) * 0.35f;
            float blink = 0f;
            if (!_blinking && _now >= _nextBlink)
            {
                _blinking = true; _blinkT = 0f;
                _blinkDur = mood == FaceMood.Pain ? 0.34f : _exertion > 0.5f ? 0.26f : Random.Range(0.18f, 0.24f);
            }
            if (_blinking)
            {
                _blinkT += dt;
                float t = _blinkT / _blinkDur;
                blink = t < 0.32f ? Mathf.SmoothStep(0f, 1f, t / 0.32f) : t < 0.42f ? 1f : 1f - Mathf.SmoothStep(0f, 1f, (t - 0.42f) / 0.58f);
                if (t >= 1f)
                {
                    _blinking = false; blink = 0f;
                    if (!_doubleBlink && Random.value < 0.3f) { _doubleBlink = true; _nextBlink = _now + 0.12f; }
                    else
                    {
                        _doubleBlink = false;
                        _nextBlink = _now + (mood == FaceMood.Fear ? Random.Range(1.2f, 3.5f) : Random.Range(2f, 6.5f));
                    }
                }
            }
            if (_now < _flinchUntil) blink = Mathf.Max(blink, 0.9f);
            float baseLid = mood == FaceMood.Pain ? 0.25f : 0f;
            _tgt[(int)S.BlinkL] = Mathf.Max(baseLid, lidFollow, blink);
            _tgt[(int)S.BlinkR] = Mathf.Max(baseLid, lidFollow, blink);
            Apply(dt, 4f, blinkFast: true);
        }

        void Apply(float dt, float rate, bool blinkFast = false)
        {
            float k = 1f - Mathf.Exp(-rate * dt);
            for (int i = 0; i < _w.Length; i++)
            {
                if (_shape[i] < 0) continue;
                bool lid = i == (int)S.BlinkL || i == (int)S.BlinkR;
                _w[i] = blinkFast && lid ? _tgt[i] : Mathf.Lerp(_w[i], _tgt[i], k);
                face.SetBlendShapeWeight(_shape[i], _w[i] * 100f);
            }
        }
    }
}
