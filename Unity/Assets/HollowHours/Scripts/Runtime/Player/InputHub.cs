// Hollow Hours — single source of input for the local player (Systems singleton; lives on the CameraRig prefab root).
// Phone: left half = floating joystick (push to the rim = sprint), right half = look drag, HUD buttons (TouchHUD registers
//        their RectTransforms here; this class does the multi-touch hit testing so there is no EventSystem latency).
// PC:    WASD, mouse look (cursor locked while playing), Shift sprint, C crouch, Space jump, E action, V camera, Esc pause.
// Pad:   left stick move (click = sprint), right stick look, A jump, B crouch, X action, Y camera, Start pause.
// Tests: set InputHub.Simulation to drive everything deterministically; InjectTouch() drives the real touch logic.
using System;
using System.Collections.Generic;
using HollowHours.Core;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.EnhancedTouch;
using ETouch = UnityEngine.InputSystem.EnhancedTouch.Touch;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace HollowHours.Player
{
    public enum TouchButton { Action = 0, Jump = 1, Crouch = 2, Camera = 3, Pause = 4 }
    public enum InputScheme { Touch, KeyboardMouse, Gamepad }

    /// <summary>Test / bot override. When InputHub.Simulation is non-null it replaces every device.</summary>
    [Serializable]
    public class SimulatedInput
    {
        public Vector2 Move;
        /// <summary>Degrees this frame (already "sensitivity applied").</summary>
        public Vector2 LookDelta;
        public bool Sprint;
        public bool CrouchHeld;     // the hub turns rising edges into a crouch toggle
        public bool Jump;           // held; the hub turns rising edges into JumpPressed
        public bool Action;         // held; edges -> ActionPressed
        public bool CameraToggle;   // held; edges -> CameraTogglePressed
        public bool Pause;          // held; edges -> PausePressed
    }

    [DefaultExecutionOrder(-200)]
    [DisallowMultipleComponent]
    public class InputHub : MonoBehaviour
    {
        public static InputHub Instance { get; private set; }

        [Header("Touch")]
        [Tooltip("Joystick radius in reference-canvas units (canvas reference height 1080).")]
        public float joystickRadius = 112f;
        [Range(0f, 0.4f)] public float joystickDeadZone = 0.12f;
        [Tooltip("Stick magnitude that already counts as full deflection (thumbs rarely hold the exact rim).")]
        [Range(0.6f, 1f)] public float joystickOuterZone = 0.9f;
        [Tooltip("Stick magnitude (0..1) at which push-to-the-rim sprint starts / stops.")]
        public float sprintEnter = 0.97f, sprintExit = 0.82f;
        [Tooltip("Seconds the stick must stay at the rim before sprint kicks in (avoids accidental sprints).")]
        public float sprintDelay = 0.18f;
        [Tooltip("Fraction of the screen width that starts the joystick.")]
        [Range(0.3f, 0.6f)] public float joystickZone = 0.48f;
        [Tooltip("Touch look: degrees per reference pixel (1080 p) at sensitivity 1.")]
        public float touchDegPerPixelX = 0.16f, touchDegPerPixelY = 0.12f;
        [Tooltip("Touch look acceleration: fast swipes turn up to (1 + this) times further; slow drags stay 1:1 for aiming.")]
        [Range(0f, 1f)] public float touchLookAccel = 0.35f;
        [Tooltip("Finger speed (reference px/s) where acceleration starts / is full.")]
        public Vector2 touchAccelSpeeds = new Vector2(700f, 2600f);
        [Tooltip("Haptic tick on HUD button presses and when push-to-sprint engages (touch only).")]
        public bool hapticsOnButtons = true;

        [Header("Mouse / pad")]
        public float mouseDegPerCount = 0.085f;
        public float padYawSpeed = 210f, padPitchSpeed = 140f;
        [Tooltip("Pad: holding the right stick fully sideways ramps yaw up to this multiple (fast turn-around), over padTurnBoostTime.")]
        public float padTurnBoost = 1.7f, padTurnBoostDelay = 0.25f, padTurnBoostTime = 0.35f;
        public bool lockCursorOnPC = true;

        // ---------------------------------------------------------------- public state (contract)
        public Vector2 Move { get; private set; }
        /// <summary>Degrees this frame, sensitivity and invert-Y applied. +x = turn right, +y = look up.</summary>
        public Vector2 LookDelta { get; private set; }
        public bool Sprint { get; private set; }
        /// <summary>Crouch toggle state. The motor clears it when it stands the player up (sprint, jump, downed).</summary>
        public bool Crouch { get; set; }
        public bool JumpPressed { get; private set; }
        /// <summary>Jump button / key still down (variable jump height: early release = lower jump).</summary>
        public bool JumpHeld { get; private set; }
        public bool ActionHeld { get; private set; }
        public bool ActionPressed { get; private set; }
        // ---------------------------------------------------------------- extras
        public bool ActionReleased { get; private set; }
        public bool CameraTogglePressed { get; private set; }
        public bool PausePressed { get; private set; }
        public InputScheme Scheme { get; private set; } = InputScheme.Touch;
        public static SimulatedInput Simulation;

        bool _enabled = true;
        /// <summary>False while menus are open: every output reads zero/false and touches are released.</summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                if (!value) { ReleaseAllTouches(); ClearOutputs(); }
                UpdateCursorLock();
            }
        }

        // ---- touch HUD state (read by TouchHUD for visuals)
        public bool JoystickActive => _moveFinger != NoFinger;
        public Vector2 JoystickOriginPx { get; private set; }
        public Vector2 JoystickValue { get; private set; }   // -1..1 raw (before dead zone)
        public bool JoystickSprinting { get; private set; }
        public bool LookActive => _lookFinger != NoFinger;
        public bool IsButtonDown(TouchButton b) => _buttonFinger[(int)b] != NoFinger || _simButtonDown[(int)b];
        public float JoystickRadiusPx => joystickRadius * PxPerRef;
        public float PxPerRef => Mathf.Max(1f, ScreenH) / 1080f;

        // ---------------------------------------------------------------- internals
        const int NoFinger = int.MinValue;
        const int ButtonCount = 5;
        readonly RectTransform[] _buttonRects = new RectTransform[ButtonCount];
        readonly float[] _buttonHitScale = { 1.3f, 1.35f, 1.35f, 1.4f, 1.6f };
        readonly int[] _buttonFinger = { NoFinger, NoFinger, NoFinger, NoFinger, NoFinger };
        readonly bool[] _buttonPressedEdge = new bool[ButtonCount];
        readonly bool[] _buttonReleasedEdge = new bool[ButtonCount];
        readonly bool[] _simButtonDown = new bool[ButtonCount];
        int _moveFinger = NoFinger, _lookFinger = NoFinger;
        Vector2 _lookLastPx, _lookAccumPx;
        float _rimTime;
        float _padBoostT;
        SimulatedInput _prevSim = new SimulatedInput();
        bool _simWasActive;

        // injected touches (tests) are processed exactly like real ones
        struct Injected { public int id; public TouchPhase phase; public Vector2 pos; }
        readonly List<Injected> _injected = new List<Injected>();
        public static Vector2? ScreenSizeOverride; // tests: pretend screen size for injected touches
        float ScreenW => ScreenSizeOverride?.x ?? Screen.width;
        float ScreenH => ScreenSizeOverride?.y ?? Screen.height;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Instance = null; Simulation = null; ScreenSizeOverride = null; }

        void Awake()
        {
            if (Instance != null && Instance != this) { Debug.LogWarning("[InputHub] duplicate, disabling this one"); enabled = false; return; }
            Instance = this;
        }

        void OnEnable()
        {
            if (!EnhancedTouchSupport.enabled) EnhancedTouchSupport.Enable();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (Cursor.lockState != CursorLockMode.None) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
        }

        void OnApplicationFocus(bool focus) { if (!focus) ReleaseAllTouches(); }

        /// <summary>TouchHUD registers its buttons (circular hit areas derived from the rect).</summary>
        public void RegisterButton(TouchButton b, RectTransform rt) => _buttonRects[(int)b] = rt;
        public void UnregisterButton(TouchButton b, RectTransform rt) { if (_buttonRects[(int)b] == rt) _buttonRects[(int)b] = null; }

        /// <summary>Tests: queue a synthetic touch (screen pixels) that is processed next Update like a real one.</summary>
        public void InjectTouch(int touchId, TouchPhase phase, Vector2 screenPos) =>
            _injected.Add(new Injected { id = touchId, phase = phase, pos = screenPos });

        void ClearOutputs()
        {
            Move = Vector2.zero; LookDelta = Vector2.zero; Sprint = false;
            JumpPressed = JumpHeld = ActionPressed = ActionHeld = ActionReleased = CameraTogglePressed = PausePressed = false;
            JoystickValue = Vector2.zero; JoystickSprinting = false;
        }

        void ReleaseAllTouches()
        {
            _moveFinger = _lookFinger = NoFinger;
            for (int i = 0; i < ButtonCount; i++) _buttonFinger[i] = NoFinger;
            _lookAccumPx = Vector2.zero; _rimTime = 0;
            JoystickValue = Vector2.zero; JoystickSprinting = false;   // R2: no stuck run after focus loss
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < ButtonCount; i++) { _buttonPressedEdge[i] = false; _buttonReleasedEdge[i] = false; }

            // Pause must work even while disabled (it is how the menu closes on PC/pad).
            bool pauseEdge = false;

            if (Simulation != null)
            {
                _simWasActive = true;
                var s = Simulation;
                pauseEdge = s.Pause && !_prevSim.Pause;
                if (!_enabled) { ClearOutputs(); PausePressed = pauseEdge; CopySim(s); return; }
                Move = Vector2.ClampMagnitude(s.Move, 1f);
                LookDelta = s.LookDelta;
                Sprint = s.Sprint;
                if (s.CrouchHeld && !_prevSim.CrouchHeld) Crouch = !Crouch;
                JumpPressed = s.Jump && !_prevSim.Jump;
                JumpHeld = s.Jump;
                ActionPressed = s.Action && !_prevSim.Action;
                ActionReleased = !s.Action && _prevSim.Action;
                ActionHeld = s.Action;
                CameraTogglePressed = s.CameraToggle && !_prevSim.CameraToggle;
                PausePressed = pauseEdge;
                _simButtonDown[(int)TouchButton.Action] = s.Action;
                _simButtonDown[(int)TouchButton.Jump] = s.Jump;
                _simButtonDown[(int)TouchButton.Crouch] = s.CrouchHeld;
                _simButtonDown[(int)TouchButton.Camera] = s.CameraToggle;
                _simButtonDown[(int)TouchButton.Pause] = s.Pause;
                CopySim(s);
                ProcessTouches(dt); // injected touches still work alongside a simulation (used by the touch test)
                ApplyTouchOutputs(dt, additive: true);
                return;
            }
            if (_simWasActive) { _simWasActive = false; for (int i = 0; i < ButtonCount; i++) _simButtonDown[i] = false; _prevSim = new SimulatedInput(); }

            ProcessTouches(dt);

            var kb = Keyboard.current; var mouse = Mouse.current; var pad = Gamepad.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame) pauseEdge = true;
            if (pad != null && pad.startButton.wasPressedThisFrame) pauseEdge = true;
            if (_buttonPressedEdge[(int)TouchButton.Pause]) pauseEdge = true;

            if (!_enabled)
            {
                ClearOutputs();
                PausePressed = pauseEdge;
                return;
            }

            // ---------------- touch
            ApplyTouchOutputs(dt, additive: false);
            bool jump = _buttonPressedEdge[(int)TouchButton.Jump];
            bool jumpHeld = _buttonFinger[(int)TouchButton.Jump] != NoFinger;
            bool actPressed = _buttonPressedEdge[(int)TouchButton.Action];
            bool actHeld = _buttonFinger[(int)TouchButton.Action] != NoFinger;
            bool actReleased = _buttonReleasedEdge[(int)TouchButton.Action];
            bool cam = _buttonPressedEdge[(int)TouchButton.Camera];
            if (_buttonPressedEdge[(int)TouchButton.Crouch]) Crouch = !Crouch;
            Vector2 move = Move; Vector2 look = LookDelta; bool sprint = Sprint;
            float sens = GameSettings.LookSensitivity; float inv = GameSettings.InvertY ? -1f : 1f;

            // ---------------- keyboard + mouse
            if (kb != null)
            {
                Vector2 k = Vector2.zero;
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) k.y += 1;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) k.y -= 1;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) k.x += 1;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) k.x -= 1;
                if (k != Vector2.zero)
                {
                    // keyboard = run; hold Alt to walk
                    k = k.normalized * (kb.leftAltKey.isPressed ? 0.45f : 1f);
                    move = k; Scheme = InputScheme.KeyboardMouse;
                }
                if (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed) sprint = true;
                if (kb.cKey.wasPressedThisFrame || kb.leftCtrlKey.wasPressedThisFrame) { Crouch = !Crouch; Scheme = InputScheme.KeyboardMouse; }
                if (kb.spaceKey.wasPressedThisFrame) { jump = true; Scheme = InputScheme.KeyboardMouse; }
                if (kb.spaceKey.isPressed) jumpHeld = true;
                if (kb.eKey.wasPressedThisFrame || kb.fKey.wasPressedThisFrame) { actPressed = true; Scheme = InputScheme.KeyboardMouse; }
                if (kb.eKey.isPressed || kb.fKey.isPressed) actHeld = true;
                if (kb.eKey.wasReleasedThisFrame || kb.fKey.wasReleasedThisFrame) actReleased = true;
                if (kb.vKey.wasPressedThisFrame) cam = true;
            }
            if (mouse != null && !IsTouchDevicePresent)
            {
                if (lockCursorOnPC && Cursor.lockState != CursorLockMode.Locked && mouse.leftButton.wasPressedThisFrame && Application.isFocused)
                    LockCursor(true);
                if (Cursor.lockState == CursorLockMode.Locked)
                {
                    var d = mouse.delta.ReadValue();
                    if (d.sqrMagnitude > 0f) { look += new Vector2(d.x, d.y * inv) * mouseDegPerCount * sens; Scheme = InputScheme.KeyboardMouse; }
                }
            }

            // ---------------- gamepad
            if (pad != null)
            {
                var ls = pad.leftStick.ReadValue();
                if (ls.sqrMagnitude > 0.02f) { move = Remap(ls); Scheme = InputScheme.Gamepad; }
                var rs = pad.rightStick.ReadValue();
                if (rs.sqrMagnitude > 0.02f)
                {
                    var c = Remap(rs);
                    // fast turn-around: full sideways deflection held for a moment ramps the yaw rate up
                    _padBoostT = Mathf.Abs(c.x) > 0.92f ? _padBoostT + Time.unscaledDeltaTime : 0f;
                    float boost = 1f + (padTurnBoost - 1f) * Mathf.SmoothStep(0f, 1f, (_padBoostT - padTurnBoostDelay) / Mathf.Max(0.01f, padTurnBoostTime));
                    c = new Vector2(Mathf.Sign(c.x) * c.x * c.x, Mathf.Sign(c.y) * c.y * c.y); // fine aim near centre
                    look += new Vector2(c.x * padYawSpeed * boost, c.y * padPitchSpeed * inv) * sens * Time.deltaTime;
                    Scheme = InputScheme.Gamepad;
                }
                else _padBoostT = 0f;
                if (pad.leftStickButton.isPressed || pad.leftTrigger.ReadValue() > 0.5f) sprint = true;
                if (pad.buttonSouth.wasPressedThisFrame) jump = true;
                if (pad.buttonSouth.isPressed) jumpHeld = true;
                if (pad.buttonEast.wasPressedThisFrame) Crouch = !Crouch;
                if (pad.buttonWest.wasPressedThisFrame) actPressed = true;
                if (pad.buttonWest.isPressed) actHeld = true;
                if (pad.buttonWest.wasReleasedThisFrame) actReleased = true;
                if (pad.buttonNorth.wasPressedThisFrame) cam = true;
            }

            Move = Vector2.ClampMagnitude(move, 1f);
            LookDelta = look;
            Sprint = sprint && Move.sqrMagnitude > 0.04f;
            JumpPressed = jump;
            JumpHeld = jumpHeld || jump;
            ActionPressed = actPressed;
            ActionHeld = actHeld;
            ActionReleased = actReleased;
            CameraTogglePressed = cam;
            PausePressed = pauseEdge;
        }

        void CopySim(SimulatedInput s)
        {
            _prevSim.Move = s.Move; _prevSim.Sprint = s.Sprint; _prevSim.CrouchHeld = s.CrouchHeld; _prevSim.Jump = s.Jump;
            _prevSim.Action = s.Action; _prevSim.CameraToggle = s.CameraToggle; _prevSim.Pause = s.Pause;
        }

        static bool IsTouchDevicePresent => Touchscreen.current != null && Application.isMobilePlatform;

        public void LockCursor(bool on)
        {
            if (Application.isMobilePlatform) return;
            Cursor.lockState = on ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !on;
        }

        void UpdateCursorLock()
        {
            if (!lockCursorOnPC || Application.isMobilePlatform) return;
            if (!_enabled) LockCursor(false);
            else if (Application.isFocused && !Application.isBatchMode) LockCursor(true);
        }

        Vector2 Remap(Vector2 v)
        {
            float m = v.magnitude;
            if (m < joystickDeadZone) return Vector2.zero;
            float r = Mathf.Clamp01((m - joystickDeadZone) / Mathf.Max(0.05f, joystickOuterZone - joystickDeadZone));
            return v / m * r;
        }

        // ================================================================ touch processing
        void ProcessTouches(float dt)
        {
            if (EnhancedTouchSupport.enabled)
            {
                foreach (var t in ETouch.activeTouches)
                {
                    Scheme = InputScheme.Touch;
                    HandleTouch(t.touchId, t.phase, t.screenPosition);
                }
            }
            if (_injected.Count > 0)
            {
                Scheme = InputScheme.Touch;
                for (int i = 0; i < _injected.Count; i++) HandleTouch(_injected[i].id, _injected[i].phase, _injected[i].pos);
                _injected.Clear();
            }
        }

        void HandleTouch(int id, TouchPhase phase, Vector2 p)
        {
            bool ended = phase == TouchPhase.Ended || phase == TouchPhase.Canceled;
            if (phase == TouchPhase.Began && _enabled)
            {
                // buttons first (they sit on top of both zones)
                int b = HitButton(p);
                if (b >= 0 && _buttonFinger[b] == NoFinger)
                {
                    _buttonFinger[b] = id; _buttonPressedEdge[b] = true;
                    if (hapticsOnButtons && b != (int)TouchButton.Pause) PlayerHaptics.Play(HapticKind.Tick);
                    return;
                }
                if (p.x < ScreenW * joystickZone && _moveFinger == NoFinger)
                {
                    _moveFinger = id;
                    JoystickOriginPx = ClampJoystickOrigin(p);
                    _rimTime = 0;
                    return;
                }
                if (p.x >= ScreenW * joystickZone * 0.92f && _lookFinger == NoFinger)
                {
                    _lookFinger = id; _lookLastPx = p;
                    return;
                }
                return;
            }

            if (id == _moveFinger)
            {
                if (ended) { _moveFinger = NoFinger; JoystickValue = Vector2.zero; JoystickSprinting = false; _rimTime = 0; return; }
                float r = JoystickRadiusPx;
                var d = p - JoystickOriginPx;
                // the base follows the thumb when it overshoots (comfortable for long sprints)
                float over = d.magnitude - r * 1.18f;
                if (over > 0f) { JoystickOriginPx += d.normalized * over; d = p - JoystickOriginPx; }
                JoystickValue = Vector2.ClampMagnitude(d / r, 1f);
                return;
            }
            if (id == _lookFinger)
            {
                _lookAccumPx += p - _lookLastPx;
                _lookLastPx = p;
                if (ended) _lookFinger = NoFinger;
                return;
            }
            for (int b = 0; b < ButtonCount; b++)
            {
                if (_buttonFinger[b] != id) continue;
                if (ended) { _buttonFinger[b] = NoFinger; _buttonReleasedEdge[b] = true; }
                return;
            }
        }

        void ApplyTouchOutputs(float dt, bool additive)
        {
            Vector2 move = Remap(JoystickValue);
            float m = JoystickValue.magnitude;
            if (_moveFinger != NoFinger)
            {
                if (JoystickSprinting) JoystickSprinting = m >= sprintExit;
                else
                {
                    _rimTime = m >= sprintEnter ? _rimTime + dt : 0f;
                    JoystickSprinting = _rimTime >= sprintDelay;
                    if (JoystickSprinting && hapticsOnButtons) PlayerHaptics.Play(HapticKind.Tick);
                }
            }
            Vector2 look = Vector2.zero;
            if (_lookAccumPx != Vector2.zero)
            {
                float k = 1f / PxPerRef; // reference pixels
                float sens = GameSettings.LookSensitivity; float inv = GameSettings.InvertY ? -1f : 1f;
                // acceleration: a quick flick turns further, slow precise drags stay exactly 1:1
                float fingerSpeed = _lookAccumPx.magnitude * k / Mathf.Max(1e-3f, dt);
                float accel = 1f + touchLookAccel * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(touchAccelSpeeds.x, touchAccelSpeeds.y, fingerSpeed));
                look = new Vector2(_lookAccumPx.x * touchDegPerPixelX, _lookAccumPx.y * touchDegPerPixelY * inv) * k * sens * accel;
                _lookAccumPx = Vector2.zero;
            }
            if (additive)
            {
                if (_moveFinger != NoFinger) Move = Vector2.ClampMagnitude(move, 1f);
                LookDelta += look;
                if (JoystickSprinting) Sprint = true;
                if (_buttonPressedEdge[(int)TouchButton.Jump]) JumpPressed = true;
                if (_buttonFinger[(int)TouchButton.Jump] != NoFinger) JumpHeld = true;
                if (_buttonPressedEdge[(int)TouchButton.Action]) ActionPressed = true;
                if (_buttonFinger[(int)TouchButton.Action] != NoFinger) ActionHeld = true;
                if (_buttonReleasedEdge[(int)TouchButton.Action]) ActionReleased = true;
                if (_buttonPressedEdge[(int)TouchButton.Camera]) CameraTogglePressed = true;
                if (_buttonPressedEdge[(int)TouchButton.Pause]) PausePressed = true;
                if (_buttonPressedEdge[(int)TouchButton.Crouch]) Crouch = !Crouch;
            }
            else
            {
                Move = move; LookDelta = look; Sprint = JoystickSprinting;
            }
        }

        Vector2 ClampJoystickOrigin(Vector2 p)
        {
            var safe = ScreenSizeOverride.HasValue ? new Rect(0, 0, ScreenW, ScreenH) : Screen.safeArea;
            float r = JoystickRadiusPx * 1.15f;
            p.x = Mathf.Clamp(p.x, safe.xMin + r, Mathf.Max(safe.xMin + r, safe.xMax - r));
            p.y = Mathf.Clamp(p.y, safe.yMin + r, Mathf.Max(safe.yMin + r, safe.yMax - r));
            return p;
        }

        int HitButton(Vector2 p)
        {
            int best = -1; float bestD = float.MaxValue;
            for (int i = 0; i < ButtonCount; i++)
            {
                var rt = _buttonRects[i];
                if (rt == null || !rt.gameObject.activeInHierarchy) continue;
                var canvas = rt.GetComponentInParent<Canvas>();
                Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, p, cam, out var local)) continue;
                var c = rt.rect.center;
                float radius = Mathf.Min(rt.rect.width, rt.rect.height) * 0.5f * _buttonHitScale[i];
                float d = (local - c).magnitude;
                if (d <= radius && d / radius < bestD) { bestD = d / radius; best = i; }
            }
            return best;
        }
    }
}
