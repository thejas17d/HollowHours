// Hollow Hours — the one camera system (Systems singleton, prefab Prefabs/Systems/CameraRig.prefab).
// Cinemachine 3: TPP = CinemachineThirdPersonFollow over the shoulder with obstacle avoidance (+ automatic shoulder swap
// near walls), FPP = a vcam we place at the survivor's EyeAnchor every frame (smoothed, subtle bob, landing dip),
// Spectate = TPP-style orbit around another player. TPP<->FPP blends with an ease-in-out. The brain runs in ManualUpdate
// at the end of our LateUpdate so ordering is deterministic (look -> motor -> animation -> camera).
using System.Collections.Generic;
using HollowHours.Core;
using Unity.Cinemachine;
using UnityEngine;

namespace HollowHours.Player
{
    [DefaultExecutionOrder(-100)]
    [DisallowMultipleComponent]
    public class CameraRig : MonoBehaviour
    {
        public static CameraRig Instance { get; private set; }

        [Header("References (filled by PlayerBuilder)")]
        [SerializeField] Camera mainCamera;
        [SerializeField] CinemachineBrain brain;
        [SerializeField] CinemachineCamera tppCam;
        [SerializeField] CinemachineCamera fppCam;
        [SerializeField] CinemachineCamera spectateCam;
        [SerializeField] Transform tppTarget;
        [SerializeField] Transform spectateTarget;

        [Header("Third person")]
        public float tppPivotStand = 1.52f;
        public float tppPivotCrouch = 1.08f;
        public float tppPivotDowned = 0.55f;
        public float tppShoulderX = 0.46f;
        public float tppDistance = 2.35f;
        public Vector2 tppPitchLimits = new Vector2(-50f, 68f);
        public float tppFov = 52f, tppNear = 0.08f;
        [Tooltip("Seconds without look input before the camera gently swings behind a moving player (0 = off).")]
        public float autoAlignDelay = 1.1f;
        public float autoAlignRate = 55f;
        [Tooltip("Camera closer than this to the head hides the head (so we never see inside it).")]
        public float headHideDistance = 0.42f;
        [Tooltip("During a jump the camera follows only this fraction of the rise (readable arc, no bobbing horizon); falls below the take-off height are followed fully.")]
        [Range(0f, 1f)] public float jumpFollow = 0.35f;
        [Tooltip("Extra field of view (deg) at sprint speed (TPP / FPP), eased in over fovSmoothTime.")]
        public float sprintFovKickTpp = 5f, sprintFovKickFpp = 4f;
        public float fovSmoothTime = 0.35f;

        [Header("First person")]
        public Vector2 fppPitchLimits = new Vector2(-80f, 80f);
        public float fppFov = 60f, fppNear = 0.035f;
        public float fppEyeSmoothing = 0.045f;
        public float bobAmount = 0.022f;
        public float bobRoll = 0.35f;
        [Tooltip("Looking down slides the eye forward a little so the body below is framed, not the collarbones.")]
        public float lookDownForward = 0.24f;

        [Header("Spectate")]
        public float spectatePivot = 1.45f;
        public float spectateDistance = 3.0f;

        [Header("Blend")]
        public float modeBlendSeconds = 0.45f;

        // ---------------------------------------------------------------- contract
        public Camera MainCamera => mainCamera;
        public Vector3 AimForward => mainCamera != null ? mainCamera.transform.forward : transform.forward;
        // ---------------------------------------------------------------- extras
        public CameraMode Mode { get; private set; } = CameraMode.ThirdPerson;
        public bool IsSpectating => _spectate != null;
        public bool IsFirstPersonActive => Mode == CameraMode.FirstPerson && _player != null && _spectate == null;
        public bool IsAttachedTo(Transform t) => _player != null && _player == t;
        public Transform AttachedPlayer => _player;
        public float Yaw => _yaw;
        public float Pitch => _pitch;
        /// <summary>0 = fully third person, 1 = fully first person (follows the blend).</summary>
        public float FirstPersonWeight => _fppWeight;
        public event System.Action<CameraMode> ModeChanged;

        Transform _player; PlayerMotor _motor; PlayerAvatar _avatar;
        Transform _spectate;
        float _yaw, _pitch = 8f;
        float _pivotY, _pivotYVel; bool _pivotInit;
        Vector3 _eyeLocal, _eyeLocalVel; bool _eyeInit;
        float _fppWeight;
        float _side = 1f, _sideVel;
        float _noLookTime;
        bool _headHidden; bool _headHiddenApplied;
        float _dip, _dipVel; // landing dip spring (m)
        float _jumpBaseY; bool _jumpTrack;
        float _fovKick, _fovKickVel;
        float _bobWeight;
        readonly List<Vector3> _shakes = new List<Vector3>(); // x = amplitude, y = duration, z = age
        float _shakeSeed;
        bool _settingsDirty;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; }

        void Awake()
        {
            if (Instance != null && Instance != this) { Debug.LogWarning("[CameraRig] duplicate, destroying"); Destroy(gameObject); return; }
            Instance = this;
            if (mainCamera == null) mainCamera = GetComponentInChildren<Camera>(true);
            if (brain == null && mainCamera != null) brain = mainCamera.GetComponent<CinemachineBrain>();
            if (brain != null) brain.UpdateMethod = CinemachineBrain.UpdateMethods.ManualUpdate;
            _shakeSeed = Random.value * 100f;
            Mode = GameSettings.Camera;
            _fppWeight = 0f;
            ApplyPriorities();
        }

        void OnEnable() { GameSettings.Changed += OnSettingsChanged; }
        void OnDisable() { GameSettings.Changed -= OnSettingsChanged; }
        void OnDestroy() { if (Instance == this) Instance = null; Detach(); }

        void OnSettingsChanged() => _settingsDirty = true;

        // ================================================================ public API
        /// <summary>Follow the local player: TPP shoulder cam + FPP at PlayerAvatar.Visuals.EyeAnchor.</summary>
        public void AttachLocalPlayer(Transform playerRoot)
        {
            Detach();
            if (playerRoot == null) return;
            _player = playerRoot;
            _motor = playerRoot.GetComponent<PlayerMotor>();
            _avatar = playerRoot.GetComponent<PlayerAvatar>();
            _spectate = null;
            if (_motor != null) { _motor.Teleported += OnTeleported; _motor.LandedInfo += OnLanded; _motor.Jumped += OnJumped; }
            if (_avatar != null) _avatar.VisualChanged += OnVisualChanged;
            _yaw = playerRoot.eulerAngles.y; _pitch = 8f;
            Mode = GameSettings.Camera;
            _fppWeight = Mode == CameraMode.FirstPerson ? 1f : 0f;
            _pivotInit = false; _eyeInit = false; _headHiddenApplied = false;
            ApplyPriorities();
            SnapAll();
        }

        public void Detach()
        {
            if (_motor != null) { _motor.Teleported -= OnTeleported; _motor.LandedInfo -= OnLanded; _motor.Jumped -= OnJumped; _motor.FaceView = false; }
            if (_avatar != null)
            {
                _avatar.VisualChanged -= OnVisualChanged;
                if (_avatar.Visuals != null && _headHidden) _avatar.Visuals.SetFirstPerson(false);
            }
            _player = null; _motor = null; _avatar = null; _headHidden = false;
        }

        /// <summary>Dead / Shade: orbit-follow another player (look input orbits; no control of their character).</summary>
        public void Spectate(Transform target)
        {
            if (_avatar != null && _avatar.Visuals != null && _headHidden) { _avatar.Visuals.SetFirstPerson(false); _headHidden = false; }
            if (_motor != null) _motor.FaceView = false;
            bool was = _spectate != null;
            _spectate = target;
            if (target != null && !was) { _pitch = Mathf.Clamp(_pitch, 0f, 30f); }
            ApplyPriorities();
        }

        /// <summary>Switch TPP/FPP (blends) and persist it in GameSettings.Camera.</summary>
        public void SetMode(CameraMode mode)
        {
            if (GameSettings.Camera != mode) GameSettings.Camera = mode; // raises Changed -> _settingsDirty (harmless)
            if (Mode == mode) return;
            Mode = mode;
            _pitch = ClampPitch(_pitch);
            ApplyPriorities();
            ModeChanged?.Invoke(mode);
        }

        public void ToggleMode() => SetMode(Mode == CameraMode.ThirdPerson ? CameraMode.FirstPerson : CameraMode.ThirdPerson);

        /// <summary>Camera shake. amplitude ~0.1 (train rumble) .. 1 (explosion); stacks; decays over 'seconds'.</summary>
        public void Shake(float amplitude, float seconds)
        {
            if (amplitude <= 0f || seconds <= 0f) return;
            if (_shakes.Count > 8) _shakes.RemoveAt(0);
            _shakes.Add(new Vector3(amplitude, seconds, 0f));
        }

        /// <summary>Set look angles directly (spawn facing, cutscene hand-back).</summary>
        public void SetLook(float yaw, float pitch) { _yaw = yaw; _pitch = ClampPitch(pitch); }

        // ================================================================ update
        float ClampPitch(float p)
        {
            var lim = (Mode == CameraMode.FirstPerson && _spectate == null) ? fppPitchLimits : tppPitchLimits;
            return Mathf.Clamp(p, lim.x, lim.y);
        }

        void ApplyPriorities()
        {
            bool spec = _spectate != null;
            if (tppCam != null) tppCam.Priority = !spec && Mode == CameraMode.ThirdPerson ? 20 : 0;
            if (fppCam != null) fppCam.Priority = !spec && Mode == CameraMode.FirstPerson ? 20 : 0;
            if (spectateCam != null) spectateCam.Priority = spec ? 30 : 0;
        }

        void SnapAll()
        {
            UpdateTargets(0f, snap: true);
            foreach (var c in new[] { tppCam, fppCam, spectateCam }) if (c != null) c.PreviousStateIsValid = false;
            if (brain != null) brain.ResetState();
        }

        void OnTeleported(Vector3 delta)
        {
            _pivotInit = false; _eyeInit = false;
            _yaw = _player != null ? _player.eulerAngles.y : _yaw;
            foreach (var c in new[] { tppCam, fppCam, spectateCam }) if (c != null) c.PreviousStateIsValid = false;
        }

        void OnJumped()
        {
            if (_player == null) return;
            _jumpBaseY = _player.position.y; _jumpTrack = true;
        }

        void OnLanded(LandInfo info)
        {
            _jumpTrack = false;
            float impact = info.Impact;
            switch (info.Kind)
            {
                case LandKind.Soft: if (impact > 3f) _dipVel -= Mathf.Clamp(impact, 0f, 8f) * 0.025f; break;
                case LandKind.Light: _dipVel -= Mathf.Clamp(impact, 0f, 12f) * 0.05f; break;
                case LandKind.Heavy: _dipVel -= Mathf.Clamp(impact, 0f, 14f) * 0.07f; Shake(Mathf.Lerp(0.18f, 0.6f, Mathf.InverseLerp(8f, 16f, impact)), 0.4f); break;
                case LandKind.Roll: _dipVel -= 0.35f; Shake(0.15f, 0.3f); break;
            }
        }

        void OnVisualChanged() { _headHiddenApplied = false; _eyeInit = false; }

        void Update()
        {
            float dt = Time.deltaTime;
            if (_settingsDirty)
            {
                _settingsDirty = false;
                if (GameSettings.Camera != Mode) SetMode(GameSettings.Camera);
            }
            if (_spectate == null && _player == null) return;

            var hub = InputHub.Instance;
            if (hub != null)
            {
                if (hub.CameraTogglePressed && _player != null && _spectate == null) ToggleMode();
                Vector2 look = hub.LookDelta;
                if (look.sqrMagnitude > 0.0001f) _noLookTime = 0f; else _noLookTime += dt;
                _yaw += look.x;
                _pitch = ClampPitch(_pitch - look.y);
            }

            if (_spectate == null && _motor != null && _motor.IsLocallyControlled)
            {
                // gentle swing-behind for touch players (TPP only, while moving forward-ish)
                // (touch and pad only: a mouse player aims on purpose and must never be fought)
                bool mouse = hub != null && hub.Scheme == InputScheme.KeyboardMouse;
                if (Mode == CameraMode.ThirdPerson && autoAlignDelay > 0f && _noLookTime > autoAlignDelay && _motor.Mode == MoveMode.Normal && !mouse && _motor.Grounded)
                {
                    var v = _motor.Velocity; v.y = 0;
                    if (v.sqrMagnitude > 1.0f)
                    {
                        float heading = Quaternion.LookRotation(v).eulerAngles.y;
                        float diff = Mathf.DeltaAngle(_yaw, heading);
                        if (Mathf.Abs(diff) < 110f)
                        {
                            float rate = autoAlignRate * Mathf.Clamp01(v.magnitude / 3.2f) * Mathf.Clamp01((_noLookTime - autoAlignDelay) * 1.5f);
                            _yaw += Mathf.Clamp(diff, -rate * dt, rate * dt);
                        }
                    }
                }
                _motor.ViewYaw = _yaw;
                _motor.FaceView = Mode == CameraMode.FirstPerson && _fppWeight > 0.05f;
            }
        }

        void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (_player == null && _motor != null) Detach(); // player destroyed
            if (_spectate != null && !_spectate) { _spectate = null; ApplyPriorities(); }

            if (_motor != null) _yaw += _motor.PlatformYawDelta;

            float target = IsFirstPersonActive ? 1f : 0f;
            _fppWeight = Mathf.MoveTowards(_fppWeight, target, dt / Mathf.Max(0.05f, modeBlendSeconds));

            UpdateTargets(dt, snap: false);
            UpdateFov(dt);

            if (brain != null && brain.isActiveAndEnabled)
            {
                if (dt > 0f) brain.ManualUpdate();
                else brain.ManualUpdate(Time.frameCount, 0f);
            }

            UpdateHeadVisibility();
            ApplyShake(dt);
        }

        void UpdateTargets(float dt, bool snap)
        {
            // landing dip spring
            if (dt > 0f)
            {
                _dipVel += (-_dip * 90f - _dipVel * 13f) * dt;
                _dip += _dipVel * dt;
            }
            else { _dip = 0f; _dipVel = 0f; }

            if (_spectate != null)
            {
                if (spectateTarget != null)
                    spectateTarget.SetPositionAndRotation(_spectate.position + Vector3.up * spectatePivot, Quaternion.Euler(_pitch, _yaw, 0f));
                return;
            }
            if (_player == null) return;

            // ---------------- TPP pivot
            float h = tppPivotStand;
            if (_motor != null)
            {
                if (_motor.Mode == MoveMode.Downed) h = tppPivotDowned;
                else
                {
                    float k = Mathf.InverseLerp(_motor.crouchHeight, _motor.standHeight, _motor.CurrentHeight);
                    h = Mathf.Lerp(tppPivotCrouch, tppPivotStand, k);
                }
            }
            float py = _player.position.y;
            if (_jumpTrack && _motor != null && !_motor.Grounded && py > _jumpBaseY)
                py = _jumpBaseY + (py - _jumpBaseY) * jumpFollow;   // follow only part of the rise: a calm horizon
            else if (_motor != null && _motor.Grounded) _jumpTrack = false;
            float wantY = py + h;
            if (!_pivotInit || snap || dt <= 0f) { _pivotY = wantY; _pivotYVel = 0; _pivotInit = true; }
            else
            {
                bool falling = _motor != null && !_motor.Grounded && _motor.Velocity.y < -3f && !_jumpTrack;
                _pivotY = Mathf.SmoothDamp(_pivotY, wantY, ref _pivotYVel, falling ? 0.03f : 0.11f, Mathf.Infinity, dt);
                // never let the pivot lag more than 0.5 m (big drops)
                _pivotY = Mathf.Clamp(_pivotY, wantY - 0.5f, wantY + 0.5f);
            }
            Vector3 pivot = new Vector3(_player.position.x, _pivotY + _dip * 0.5f, _player.position.z);
            Quaternion look = Quaternion.Euler(_pitch, _yaw, 0f);
            if (tppTarget != null) tppTarget.SetPositionAndRotation(pivot, look);

            // shoulder swap when the right side is walled in (narrow alleys / train cars)
            var tpf = tppCam != null ? tppCam.GetComponent<CinemachineThirdPersonFollow>() : null;
            if (tpf != null && dt > 0f)
            {
                Vector3 right = Quaternion.Euler(0, _yaw, 0) * Vector3.right;
                float probe = tppShoulderX + 0.35f;
                bool rightBlocked = Physics.SphereCast(pivot, 0.15f, right, out _, probe, tpf.AvoidObstacles.CollisionFilter, QueryTriggerInteraction.Ignore);
                bool leftBlocked = Physics.SphereCast(pivot, 0.15f, -right, out _, probe, tpf.AvoidObstacles.CollisionFilter, QueryTriggerInteraction.Ignore);
                float want = rightBlocked && !leftBlocked ? 0f : (leftBlocked && !rightBlocked ? 1f : (rightBlocked && leftBlocked ? 0.5f : 1f));
                // a wall right behind pulls the camera in: centre the shoulder so the survivor stays framed instead of
                // sliding off the left edge of the screen (motion lab: cam_orbit_wall)
                Vector3 back = look * Vector3.back;
                if (Physics.SphereCast(pivot, 0.2f, back, out var bh, tppDistance, tpf.AvoidObstacles.CollisionFilter, QueryTriggerInteraction.Ignore)
                    && !bh.collider.transform.IsChildOf(_player))
                    want = Mathf.Lerp(0.5f, want, Mathf.InverseLerp(0.35f, 0.8f, bh.distance / Mathf.Max(0.1f, tppDistance)));
                _side = Mathf.SmoothDamp(_side, want, ref _sideVel, 0.35f, Mathf.Infinity, dt);
                tpf.CameraSide = _side;
            }

            // ---------------- FPP eye
            if (fppCam != null)
            {
                Transform anchor = _avatar != null ? _avatar.EyeAnchor : null;
                Vector3 eyeWorld = anchor != null ? anchor.position : _player.position + Vector3.up * 1.62f;
                Vector3 local = _player.InverseTransformPoint(eyeWorld);
                if (!_eyeInit || snap || dt <= 0f) { _eyeLocal = local; _eyeLocalVel = Vector3.zero; _eyeInit = true; }
                else _eyeLocal = Vector3.SmoothDamp(_eyeLocal, local, ref _eyeLocalVel, fppEyeSmoothing, Mathf.Infinity, dt);
                Vector3 eye = _player.TransformPoint(_eyeLocal);

                // procedural bob (lighter when a real animated body already moves the head)
                bool animated = _avatar != null && _avatar.Visuals != null && _avatar.Visuals.Animator != null && _avatar.Visuals.Animator.runtimeAnimatorController != null;
                float speed = _motor != null ? _motor.PlanarSpeed : 0f;
                float wantBob = _motor != null && _motor.Grounded ? Mathf.Clamp01(speed / 3.2f) : 0f;
                _bobWeight = dt > 0f ? Mathf.MoveTowards(_bobWeight, wantBob, dt * 4f) : wantBob;
                float amp = bobAmount * _bobWeight * (animated ? 0.35f : 1f) * (speed > 4f ? 1.35f : 1f);
                float ph = _motor != null ? _motor.StepPhase : 0f;
                Quaternion yawQ = Quaternion.Euler(0, _yaw, 0);
                Vector3 bob = yawQ * new Vector3(Mathf.Sin(ph) * amp * 0.5f, -Mathf.Abs(Mathf.Cos(ph)) * amp + amp * 0.5f, 0f);
                float roll = Mathf.Sin(ph) * bobRoll * _bobWeight * (animated ? 0.5f : 1f);

                // looking down: slide forward so we see our body/feet instead of our collarbones
                float down01 = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(15f, 70f, _pitch));
                Vector3 fwd = yawQ * Vector3.forward;
                eye += fwd * (lookDownForward * down01) + bob + Vector3.up * _dip;

                // keep the eye out of walls (the head may lean past the capsule)
                Vector3 core = new Vector3(_player.position.x, eye.y, _player.position.z);
                Vector3 d = eye - core; float len = d.magnitude;
                if (len > 0.001f && Physics.SphereCast(core, 0.1f, d / len, out var hit, len, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                    && !hit.collider.transform.IsChildOf(_player))
                    eye = core + d / len * Mathf.Max(0f, hit.distance - 0.02f);

                fppCam.transform.SetPositionAndRotation(eye, Quaternion.Euler(_pitch, _yaw, roll));
            }
        }

        void UpdateFov(float dt)
        {
            float want = 0f;
            if (_motor != null && _spectate == null && dt > 0f)
            {
                float sp = _motor.PlanarSpeed;
                want = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(_motor.runSpeed + 0.2f, _motor.sprintSpeed, sp));
            }
            _fovKick = dt > 0f ? Mathf.SmoothDamp(_fovKick, want, ref _fovKickVel, fovSmoothTime, Mathf.Infinity, dt) : want;
            if (tppCam != null) { var l = tppCam.Lens; l.FieldOfView = tppFov + sprintFovKickTpp * _fovKick; tppCam.Lens = l; }
            if (fppCam != null) { var l = fppCam.Lens; l.FieldOfView = fppFov + sprintFovKickFpp * _fovKick; fppCam.Lens = l; }
        }

        /// <summary>0..1 sprint FOV kick currently applied (diagnostics).</summary>
        public float FovKick => _fovKick;

        void UpdateHeadVisibility()
        {
            if (_avatar == null || _avatar.Visuals == null) return;
            bool hide = false;
            if (_spectate == null && _player != null)
            {
                if (_fppWeight > 0.5f && Mode == CameraMode.FirstPerson) hide = true;
                else if (mainCamera != null)
                {
                    var eye = _avatar.EyeAnchor;
                    if (eye != null && (mainCamera.transform.position - eye.position).sqrMagnitude < headHideDistance * headHideDistance) hide = true;
                }
            }
            if (hide != _headHidden || !_headHiddenApplied)
            {
                _headHidden = hide; _headHiddenApplied = true;
                _avatar.Visuals.SetFirstPerson(hide);
            }
        }

        void ApplyShake(float dt)
        {
            if (mainCamera == null || _shakes.Count == 0) return;
            float a = 0f;
            for (int i = _shakes.Count - 1; i >= 0; i--)
            {
                var s = _shakes[i];
                s.z += dt;
                if (s.z >= s.y) { _shakes.RemoveAt(i); continue; }
                float k = 1f - s.z / s.y;
                a += s.x * k * k;
                _shakes[i] = s;
            }
            if (a <= 0f) return;
            float t = Time.time * 17f + _shakeSeed;
            float n1 = Mathf.PerlinNoise(t, 0.3f) * 2f - 1f, n2 = Mathf.PerlinNoise(0.7f, t) * 2f - 1f, n3 = Mathf.PerlinNoise(t * 0.8f, t * 0.6f) * 2f - 1f;
            float fppK = Mathf.Lerp(1f, 0.7f, _fppWeight); // less violent in first person (comfort)
            var ct = mainCamera.transform;
            ct.rotation = ct.rotation * Quaternion.Euler(n1 * a * 1.3f * fppK, n2 * a * 1.3f * fppK, n3 * a * 0.8f * fppK);
            ct.position += ct.right * (n2 * a * 0.012f) + ct.up * (n1 * a * 0.012f);
        }
    }
}
