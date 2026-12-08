// Hollow Hours — the touch HUD (Prefabs/UI/TouchHUD.prefab, built by PlayerBuilder): floating joystick, buttons,
// context prompt (JP above EN) with hold ring, FPP centre dot. Purely visual: InputHub does the touch hit-testing
// using the button RectTransforms registered here. Subtle at rest (~30 % opacity), bright while touched.
using System;
using HollowHours.Core;
using HollowHours.Player;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace HollowHours.UI
{
    [DefaultExecutionOrder(200)]
    public class TouchHUD : MonoBehaviour
    {
        [Serializable]
        public class HudButton
        {
            public TouchButton id;
            public RectTransform rect;
            public CanvasGroup group;
            public Image ring, fill, icon;
            [NonSerialized] public float alpha, scale = 1f;
        }

        public static TouchHUD Instance { get; private set; }
        /// <summary>Show the touch controls even without a touchscreen (tests, screenshots, editor touch testing).</summary>
        public static bool ForceTouchControls;

        public UITheme theme;
        public Canvas canvas;
        public CanvasGroup controlsGroup;
        public HudButton[] buttons = new HudButton[0];

        [Header("Joystick")]
        public RectTransform joystick;        // base (moves to the touch point)
        public RectTransform joystickKnob;
        public CanvasGroup joystickGroup;
        public Image joystickSprintRing;
        public RectTransform joystickRest;    // where the base sits when idle
        public TextMeshProUGUI sprintLabel;

        [Header("Action / prompt")]
        public Image holdRing;
        public Image actionGlow;
        public CanvasGroup promptGroup;
        public RectTransform promptRoot;
        public TextMeshProUGUI promptJP, promptEN;
        public RectTransform keyCap;          // PC/pad: "E" / "X" key cap left of the prompt
        public TextMeshProUGUI keyCapLabel;
        public Image keyHoldRing;
        public RectTransform promptAnchorTouch, promptAnchorDesktop;
        public Image promptBackdrop;
        public RectTransform promptRule;

        [Header("Toggles")]
        public Image crouchIcon;
        public TextMeshProUGUI cameraLabel;
        public Image cameraIcon;

        [Header("First person")]
        public CanvasGroup centerDot;

        [Header("Feel")]
        [Range(0f, 1f)] public float idleAlpha = 0.3f;
        [Range(0f, 1f)] public float activeAlpha = 0.92f;
        [Range(0f, 1f)] public float readyAlpha = 0.8f;

        Interactor _interactor; Transform _interactorOwner;
        IInteractable _shown;
        float _controlsAlpha, _promptAlpha, _joyAlpha, _dotAlpha, _sprintAlpha;
        Vector2 _joyPos; bool _joyWasActive;
        string _layoutKey;

        void Awake()
        {
            Instance = this;
            EnsureEventSystem();
            if (theme == null) theme = UITheme.Current;
            foreach (var b in buttons) { b.alpha = idleAlpha; }
        }

        void OnEnable()
        {
            RegisterButtons();
        }

        void OnDisable()
        {
            var hub = InputHub.Instance;
            if (hub != null) foreach (var b in buttons) hub.UnregisterButton(b.id, b.rect);
        }

        void OnDestroy() { if (Instance == this) Instance = null; }

        void RegisterButtons()
        {
            var hub = InputHub.Instance;
            if (hub == null) return;
            foreach (var b in buttons) if (b.rect != null) hub.RegisterButton(b.id, b.rect);
        }

        /// <summary>The pause menu needs an EventSystem; create one (as our child, so it lives with Systems) if the scene has none.</summary>
        void EnsureEventSystem()
        {
            if (EventSystem.current != null || FindAnyObjectByType<EventSystem>() != null) return;
            var go = new GameObject("EventSystem");
            go.transform.SetParent(transform, false);
            go.AddComponent<EventSystem>();
            go.AddComponent<InputSystemUIInputModule>();
        }

        bool ShowTouch(InputHub hub)
        {
            if (ForceTouchControls || Application.isMobilePlatform) return true;
            return Touchscreen.current != null && hub.Scheme == InputScheme.Touch;
        }

        void LateUpdate()
        {
            float dt = Time.unscaledDeltaTime;
            var hub = InputHub.Instance;
            if (hub == null) { if (controlsGroup) controlsGroup.alpha = 0; if (promptGroup) promptGroup.alpha = 0; return; }
            RegisterButtons(); // cheap; covers the hub being created after us
            bool menu = PauseMenuEvents.IsOpen;
            var rig = CameraRig.Instance;
            bool hasPlayer = rig != null && rig.AttachedPlayer != null && !rig.IsSpectating;
            bool touch = ShowTouch(hub);

            _controlsAlpha = Mathf.MoveTowards(_controlsAlpha, touch && !menu && hasPlayer ? 1f : 0f, dt * 5f);
            if (controlsGroup != null) { controlsGroup.alpha = _controlsAlpha; controlsGroup.blocksRaycasts = false; }

            // ---------------- interactor
            if (hasPlayer && _interactorOwner != rig.AttachedPlayer)
            {
                _interactorOwner = rig.AttachedPlayer;
                _interactor = _interactorOwner.GetComponent<Interactor>();
            }
            if (!hasPlayer) { _interactor = null; _interactorOwner = null; }
            var cur = _interactor != null ? _interactor.Current : null;
            bool holding = _interactor != null && _interactor.IsHolding;
            float holdP = _interactor != null ? _interactor.HoldProgress : 0f;

            // ---------------- buttons
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.2f);
            foreach (var b in buttons)
            {
                if (b.rect == null) continue;
                bool down = hub.IsButtonDown(b.id);
                float want = down ? activeAlpha : idleAlpha;
                if (b.id == TouchButton.Action && (cur != null || holding)) want = Mathf.Max(want, readyAlpha);
                if (b.id == TouchButton.Crouch && hub.Crouch) want = Mathf.Max(want, 0.6f);
                b.alpha = Mathf.MoveTowards(b.alpha, want, dt * (down ? 12f : 3f));
                b.scale = Mathf.MoveTowards(b.scale, down ? 0.92f : 1f, dt * 3f);
                if (b.group != null) b.group.alpha = b.alpha;
                b.rect.localScale = Vector3.one * b.scale;
                if (b.fill != null)
                {
                    float fillA = down ? 0.28f : (b.id == TouchButton.Crouch && hub.Crouch ? 0.22f : 0.1f);
                    var c = b.fill.color; c.a = Mathf.MoveTowards(c.a, fillA, dt * 3f); b.fill.color = c;
                }
            }
            if (actionGlow != null)
            {
                var c = actionGlow.color;
                c.a = (cur != null || holding) ? 0.18f + 0.22f * pulse : Mathf.MoveTowards(c.a, 0f, dt * 2f);
                actionGlow.color = c;
            }
            if (holdRing != null) { holdRing.fillAmount = holding ? holdP : Mathf.MoveTowards(holdRing.fillAmount, 0f, dt * 4f); }
            if (keyHoldRing != null) { keyHoldRing.fillAmount = holding ? holdP : Mathf.MoveTowards(keyHoldRing.fillAmount, 0f, dt * 4f); }
            if (crouchIcon != null && theme != null) crouchIcon.sprite = hub.Crouch ? theme.iconStand : theme.iconCrouch;
            if (rig != null)
            {
                bool fpp = rig.Mode == CameraMode.FirstPerson;
                if (cameraLabel != null) cameraLabel.text = fpp ? "FPP" : "TPP";
                if (cameraIcon != null && theme != null) cameraIcon.sprite = fpp ? theme.iconFPP : theme.iconTPP;
                _dotAlpha = Mathf.MoveTowards(_dotAlpha, hasPlayer && !menu && rig.FirstPersonWeight > 0.95f ? (cur != null ? 0.85f : 0.4f) : 0f, dt * 4f);
                if (centerDot != null) centerDot.alpha = _dotAlpha;
            }

            // ---------------- joystick
            UpdateJoystick(hub, dt);

            // ---------------- prompt
            if (cur != null) _shown = cur;
            bool showPrompt = hasPlayer && !menu && (cur != null || holding) && _shown != null;
            _promptAlpha = Mathf.MoveTowards(_promptAlpha, showPrompt ? 1f : 0f, dt * (showPrompt ? 7f : 4f));
            if (promptGroup != null) promptGroup.alpha = _promptAlpha;
            if (_promptAlpha > 0f && _shown != null && !(_shown is UnityEngine.Object o && o == null))
            {
                string jp = SafeGet(() => _shown.PromptJP), en = SafeGet(() => _shown.Prompt);
                float holdSec = SafeGet(() => _shown.HoldSeconds);
                if (holdSec > 0f) en = string.IsNullOrEmpty(en) ? "HOLD" : en + "  ·  HOLD";
                en = (en ?? "").ToUpperInvariant(); jp = jp ?? "";
                bool desktop = !touch;
                if (keyCapLabel != null) keyCapLabel.text = hub.Scheme == InputScheme.Gamepad ? "X" : "E";
                string key = jp + "|" + en + "|" + desktop;
                if (key != _layoutKey) { _layoutKey = key; LayoutPrompt(jp, en, desktop); }
            }
            else if (_promptAlpha <= 0f) _shown = null;
        }

        /// <summary>Touch: text right-aligned, left of the Action button. Desktop/pad: key cap + text right of the crosshair.</summary>
        void LayoutPrompt(string jp, string en, bool desktop)
        {
            if (promptJP == null || promptEN == null || promptRoot == null) return;
            var anchor = desktop ? promptAnchorDesktop : promptAnchorTouch;
            if (anchor != null && promptRoot.parent != anchor) { promptRoot.SetParent(anchor, false); promptRoot.anchoredPosition = Vector2.zero; }
            promptJP.text = jp; promptEN.text = en;
            promptJP.gameObject.SetActive(!string.IsNullOrEmpty(jp));
            float w = Mathf.Max(promptJP.gameObject.activeSelf ? promptJP.GetPreferredValues(jp).x : 0f, promptEN.GetPreferredValues(en).x);
            Vector2 side = desktop ? new Vector2(0f, 0.5f) : new Vector2(1f, 0.5f);
            float textX = desktop ? 96f : -34f;
            var align = desktop ? TextAlignmentOptions.Left : TextAlignmentOptions.Right;
            float jpY = promptJP.gameObject.activeSelf ? 15f : 0f, enY = promptJP.gameObject.activeSelf ? -24f : 0f;
            foreach (var (t, y) in new[] { (promptJP, jpY), (promptEN, enY) })
            {
                var rt = t.rectTransform;
                rt.anchorMin = rt.anchorMax = side; rt.pivot = side;
                rt.anchoredPosition = new Vector2(textX, y);
                rt.sizeDelta = new Vector2(w + 8f, rt.sizeDelta.y);
                t.alignment = align;
            }
            if (promptRule != null)
            {
                promptRule.anchorMin = promptRule.anchorMax = side;
                promptRule.anchoredPosition = new Vector2(desktop ? 76f : -14f, 0f);
                promptRule.sizeDelta = new Vector2(2f, promptJP.gameObject.activeSelf ? 70f : 34f);
            }
            if (keyCap != null) { keyCap.gameObject.SetActive(desktop); keyCap.anchorMin = keyCap.anchorMax = new Vector2(0f, 0.5f); keyCap.pivot = new Vector2(0f, 0.5f); keyCap.anchoredPosition = Vector2.zero; }
            if (promptBackdrop != null)
            {
                var b = promptBackdrop.rectTransform;
                float bw = w + 34f + 180f + (desktop ? 96f : 0f);
                b.anchorMin = b.anchorMax = side;
                b.pivot = new Vector2(1f, 0.5f);
                b.sizeDelta = new Vector2(bw, promptJP.gameObject.activeSelf ? 124f : 80f);
                // gradient is opaque at the button side (touch: right) / key side (desktop: left, mirrored)
                b.localScale = new Vector3(desktop ? -1f : 1f, 1f, 1f);
                b.anchoredPosition = new Vector2(desktop ? -20f : 0f, 0f);
            }
        }

        static T SafeGet<T>(Func<T> f) { try { return f(); } catch { return default; } }

        void UpdateJoystick(InputHub hub, float dt)
        {
            if (joystick == null) return;
            var parent = joystick.parent as RectTransform;
            bool active = hub.JoystickActive;
            Vector2 target;
            if (active && parent != null)
            {
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, hub.JoystickOriginPx, CanvasCamera, out target);
                if (!_joyWasActive) _joyPos = target; // appear under the thumb, no slide
                _joyPos = target;
            }
            else
            {
                target = joystickRest != null ? (Vector2)parent.InverseTransformPoint(joystickRest.position) : _joyPos;
                _joyPos = Vector2.Lerp(_joyPos, target, 1f - Mathf.Exp(-10f * dt));
            }
            _joyWasActive = active;
            joystick.anchoredPosition = Vector2.zero;
            joystick.localPosition = new Vector3(_joyPos.x, _joyPos.y, 0f);
            float r = hub.joystickRadius;
            Vector2 knob = active ? hub.JoystickValue * r : Vector2.zero;
            if (joystickKnob != null)
                joystickKnob.anchoredPosition = Vector2.Lerp(joystickKnob.anchoredPosition, knob, active ? 1f : 1f - Mathf.Exp(-14f * dt));
            _joyAlpha = Mathf.MoveTowards(_joyAlpha, active ? activeAlpha : idleAlpha, dt * (active ? 10f : 2.5f));
            if (joystickGroup != null) joystickGroup.alpha = _joyAlpha;
            _sprintAlpha = Mathf.MoveTowards(_sprintAlpha, active && hub.JoystickSprinting ? 1f : 0f, dt * 6f);
            if (joystickSprintRing != null) { var c = joystickSprintRing.color; c.a = _sprintAlpha * 0.9f; joystickSprintRing.color = c; joystickSprintRing.rectTransform.localScale = Vector3.one * (1f + 0.04f * _sprintAlpha); }
            if (sprintLabel != null) sprintLabel.alpha = _sprintAlpha * 0.85f;
        }

        Camera CanvasCamera => canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
    }
}
