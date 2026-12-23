// Hollow Hours — the touch HUD (Prefabs/UI/TouchHUD.prefab, built by PlayerUIBuilder): floating joystick, buttons,
// the contextual Action button (its icon shows what you can do: press, pull, pick up, revive, push), the context
// prompt (JP above EN) with hold ring, FPP centre dot. Purely visual: InputHub does the touch hit-testing using the
// button RectTransforms registered here, so moving / resizing a button (Settings → control layout) moves its hit area.
// Quiet at rest (UIPrefs.ControlOpacity), bright while touched; the Action button almost disappears when there is
// nothing to use and comes forward when there is.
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
            [NonSerialized] public float alpha, scale = 1f, pop;
            [NonSerialized] public Vector2 homePos, homeSize;
            [NonSerialized] public bool homeSet, wasDown;
        }

        public static TouchHUD Instance { get; private set; }
        /// <summary>Show the touch controls even without a touchscreen (tests, screenshots, editor touch testing).</summary>
        public static bool ForceTouchControls;
        /// <summary>The layout editor is open: show every control at full strength, ignore the player / menu state.</summary>
        public static bool LayoutPreview;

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
        [Range(0f, 1f)] public float activeAlpha = 0.95f;
        [Range(0f, 1f)] public float readyAlpha = 0.9f;
        [Tooltip("Action button alpha when there is nothing to use.")]
        [Range(0f, 1f)] public float actionEmptyAlpha = 0.14f;

        Interactor _interactor; Transform _interactorOwner;
        IInteractable _shown, _lastCur;
        bool _pauseLifted; float _pauseVis;
        float _controlsAlpha, _promptAlpha, _joyAlpha, _dotAlpha, _sprintAlpha;
        Vector2 _joyPos, _joyRestHome; bool _joyWasActive, _joyRestSet;
        string _layoutKey;
        bool _layoutDirty = true;

        /// <summary>True while the touch controls are on screen (subtitles move up / narrow for them).</summary>
        public bool TouchControlsVisible => _controlsAlpha > 0.5f;

        void Awake()
        {
            Instance = this;
            EnsureEventSystem();
            if (theme == null) theme = UITheme.Current;
            foreach (var b in buttons) b.alpha = idleAlpha;
            UIPrefs.Changed += MarkLayoutDirty;
            AddContrast();
            // Pause stays reachable while spectating (Shade) or dead: lift it out of the controls group, which hides then
            var pb = Array.Find(buttons, x => x.id == TouchButton.Pause);
            if (pb != null && pb.rect != null && controlsGroup != null && pb.rect.parent == controlsGroup.transform)
            {
                int idx = controlsGroup.transform.GetSiblingIndex();
                pb.rect.SetParent(controlsGroup.transform.parent, false);
                pb.rect.SetSiblingIndex(idx + 1);
                _pauseLifted = true;
            }
        }

        /// <summary>
        /// Keeps the white line-art controls readable over white signage / vending machines: a thin dark outline either
        /// side of every ring and a slightly deeper back disc (dual-tone, like a shipped mobile HUD). Runtime-only.
        /// </summary>
        void AddContrast()
        {
            foreach (var b in buttons)
            {
                if (b.rect == null) continue;
                var back = b.rect.Find("Back");
                if (back != null && back.TryGetComponent<Image>(out var bi)) { var c = bi.color; c.a = Mathf.Max(c.a, 0.55f); bi.color = c; }
                if (b.ring != null) OutlineRing(b.ring);
            }
            if (joystick != null)
            {
                var ring = joystick.Find("Ring");
                if (ring != null && ring.TryGetComponent<Image>(out var ri)) OutlineRing(ri);
                var bs = joystick.Find("Base");
                if (bs != null && bs.TryGetComponent<Image>(out var bi)) { var c = bi.color; c.a = Mathf.Max(c.a, 0.45f); bi.color = c; }
            }
            if (joystickKnob != null && joystickKnob.TryGetComponent<Image>(out var ki)) Halo(ki, 10f, 0.5f);
        }

        static void OutlineRing(Image ring)
        {
            Halo(ring, 5f, 0.6f);
            Halo(ring, -5f, 0.6f);
        }

        static void Halo(Image src, float grow, float alpha)
        {
            if (src == null || src.sprite == null) return;
            var go = new GameObject(src.name + "_Shade", typeof(RectTransform));
            go.layer = src.gameObject.layer;
            var r = (RectTransform)go.transform;
            var sr = src.rectTransform;
            r.SetParent(sr.parent, false);
            r.SetSiblingIndex(sr.GetSiblingIndex());
            r.anchorMin = sr.anchorMin; r.anchorMax = sr.anchorMax; r.pivot = sr.pivot;
            r.anchoredPosition = sr.anchoredPosition; r.sizeDelta = sr.sizeDelta + new Vector2(grow, grow) * 2f;
            r.localRotation = sr.localRotation; r.localScale = sr.localScale;
            var img = go.AddComponent<Image>();
            img.sprite = src.sprite; img.type = src.type; img.preserveAspect = src.preserveAspect;
            img.color = new Color(0f, 0f, 0f, alpha); img.raycastTarget = false;
        }

        void OnEnable() { RegisterButtons(); }

        void OnDisable()
        {
            var hub = InputHub.Instance;
            if (hub != null) foreach (var b in buttons) hub.UnregisterButton(b.id, b.rect);
        }

        void OnDestroy() { if (Instance == this) Instance = null; UIPrefs.Changed -= MarkLayoutDirty; }

        void MarkLayoutDirty() => _layoutDirty = true;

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
            if (ForceTouchControls || LayoutPreview || Application.isMobilePlatform) return true;
            return Touchscreen.current != null && hub.Scheme == InputScheme.Touch;
        }

        // ================================================================ layout (Settings → control layout / size)
        /// <summary>Default (prefab) anchored position and size of a button.</summary>
        public Vector2 HomeOf(HudButton b) { CaptureHome(b); return b.homePos; }

        void CaptureHome(HudButton b)
        {
            if (b.homeSet || b.rect == null) return;
            b.homePos = b.rect.anchoredPosition; b.homeSize = b.rect.sizeDelta; b.homeSet = true;
        }

        /// <summary>Re-apply UIPrefs positions / sizes now (the layout editor calls this while dragging).</summary>
        public void ApplyLayout()
        {
            _layoutDirty = false;
            float global = UIPrefs.ControlScale;
            foreach (var b in buttons)
            {
                if (b.rect == null) continue;
                CaptureHome(b);
                var o = UIPrefs.GetButton((int)b.id);
                b.rect.anchoredPosition = b.homePos + new Vector2(o.x, o.y);
                float s = global * o.z;
                b.rect.sizeDelta = b.homeSize * s;
                // children (back, ring, fill, icon…) were authored for the home size
                foreach (Transform c in b.rect) c.localScale = Vector3.one * s;
            }
            if (joystickRest != null)
            {
                if (!_joyRestSet) { _joyRestHome = joystickRest.anchoredPosition; _joyRestSet = true; }
                var o = UIPrefs.GetButton(UIPrefs.JoystickSlot);
                joystickRest.anchoredPosition = _joyRestHome + new Vector2(o.x, o.y);
            }
            if (promptAnchorTouch != null)
            {
                var act = Array.Find(buttons, x => x.id == TouchButton.Action);
                if (act != null && act.rect != null)
                    promptAnchorTouch.anchoredPosition = act.rect.anchoredPosition + new Vector2(-(act.rect.sizeDelta.x * 0.5f + 34f), 0f);
            }
            _layoutKey = null; // prompt re-lays out
        }

        // ================================================================ per frame
        InputHub _accelHub;

        void LateUpdate()
        {
            float dt = Time.unscaledDeltaTime;
            var hub = InputHub.Instance;
            if (hub == null) { if (controlsGroup) controlsGroup.alpha = 0; if (promptGroup) promptGroup.alpha = 0; _controlsAlpha = 0; return; }
            RegisterButtons(); // cheap; covers the hub being created after us
            if (_layoutDirty) ApplyLayout();
            idleAlpha = UIPrefs.ControlOpacity;
            var ghud = HollowHours.Game.GameHUD.Instance;
            // story owns the screen (cinematic camera or letterbox bars): no stick, no buttons, no pause button. A chapter card
            // without bars keeps the controls: the player can move under it.
            bool story = HollowHours.Story.StoryState.Cinematic || HollowHours.Game.GameHUD.StoryLetterboxOn;
            bool menu = (PauseMenuEvents.IsOpen || story || (ghud != null && ghud.ResultVisible)) && !LayoutPreview;
            if (!ReferenceEquals(hub, _accelHub)) { _accelHub = hub; UIPrefs.ApplyLookAccel(hub); } // a new player rig: the saved look acceleration
            int coach = LayoutPreview ? -1 : HollowHours.Story.StoryState.CoachButton;
            var rig = CameraRig.Instance;
            var vit = HollowHours.Game.PlayerVitals.Local;
            bool deadNow = vit != null && vit.IsSpawned && vit.State == HollowHours.Game.VitalState.Dead;
            bool hasPlayer = LayoutPreview || (rig != null && rig.AttachedPlayer != null && !rig.IsSpectating && !deadNow);
            bool touch = ShowTouch(hub);

            bool board = HollowHours.Loop.LoopHUD.BoardOpen; // modal board: the stick and buttons do nothing under it (pause stays)
            _controlsAlpha = Mathf.MoveTowards(_controlsAlpha, touch && !menu && !board && hasPlayer ? 1f : 0f, dt * 5f);
            if (controlsGroup != null) { controlsGroup.alpha = _controlsAlpha; controlsGroup.blocksRaycasts = false; }
            bool pauseWanted = touch && !menu && (hasPlayer || (rig != null && (rig.IsSpectating || deadNow)));
            _pauseVis = Mathf.MoveTowards(_pauseVis, pauseWanted ? 1f : 0f, dt * 5f);

            // ---------------- interactor
            if (!LayoutPreview && rig != null && rig.AttachedPlayer != null && !rig.IsSpectating && _interactorOwner != rig.AttachedPlayer)
            {
                _interactorOwner = rig.AttachedPlayer;
                _interactor = _interactorOwner.GetComponent<Interactor>();
            }
            if (!hasPlayer || LayoutPreview) { _interactor = null; _interactorOwner = null; }
            var cur = _interactor != null ? _interactor.Current : null;
            if (cur is UnityEngine.Object uo && uo == null) cur = null;
            bool holding = _interactor != null && _interactor.IsHolding;
            float holdP = _interactor != null ? _interactor.HoldProgress : 0f;
            bool ready = cur != null || holding || LayoutPreview;

            // ---------------- buttons
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 3.2f);
            foreach (var b in buttons)
            {
                if (b.rect == null) continue;
                bool down = hub.IsButtonDown(b.id);
                if (down && !b.wasDown && _controlsAlpha > 0.5f) Haptics.Tick();
                b.wasDown = down;
                float want = down ? activeAlpha : LayoutPreview ? 0.9f : idleAlpha;
                if (b.id == TouchButton.Action) want = down ? activeAlpha : ready ? readyAlpha : actionEmptyAlpha;
                bool coached = coach == (int)b.id;
                if (coached) want = Mathf.Max(want, 0.75f + 0.25f * pulse);
                if (b.id == TouchButton.Crouch && hub.Crouch) want = Mathf.Max(want, 0.7f);
                b.alpha = Mathf.MoveTowards(b.alpha, want, dt * (down ? 12f : 3.5f));
                b.pop = Mathf.MoveTowards(b.pop, 0f, dt * 3f);
                b.scale = HudKit_Damp(b.scale, down ? 0.9f : 1f + 0.1f * Mathf.Sin(b.pop * Mathf.PI), down ? 40f : 14f);
                if (b.group != null) b.group.alpha = b.alpha * (_pauseLifted && b.id == TouchButton.Pause ? _pauseVis : 1f);
                b.rect.localScale = Vector3.one * b.scale;
                if (b.ring != null)
                {
                    var rc = b.ring.color;
                    var target = coached ? (Color)UnityEngine.Color.Lerp(Color.white, HollowHours.Game.HudKit.Accent, pulse) : Color.white;
                    target.a = rc.a; b.ring.color = target;
                    b.ring.rectTransform.localScale = Vector3.one * (coached ? 1f + 0.08f * pulse : 1f);
                }
                if (b.fill != null)
                {
                    float fillA = down ? 0.3f : coached ? 0.18f * pulse : (b.id == TouchButton.Crouch && hub.Crouch ? 0.22f : b.id == TouchButton.Action && ready ? 0.12f : 0.06f);
                    var c = b.fill.color; c.a = Mathf.MoveTowards(c.a, fillA, dt * 3f); b.fill.color = c;
                }
                if (b.id == TouchButton.Action && b.icon != null && theme != null)
                {
                    var sprite = ActionIcon(cur ?? _shown);
                    if (b.icon.sprite != sprite) b.icon.sprite = sprite;
                }
            }
            // the Action button pops when something usable comes into reach
            if (cur != null && _lastCur == null)
            {
                var act = Array.Find(buttons, x => x.id == TouchButton.Action);
                if (act != null) act.pop = 1f;
            }
            _lastCur = cur;
            if (actionGlow != null)
            {
                var c = actionGlow.color;
                c.a = (cur != null || holding) ? 0.14f + 0.18f * pulse : Mathf.MoveTowards(c.a, 0f, dt * 2f);
                actionGlow.color = c;
            }
            if (holdRing != null) holdRing.fillAmount = holding ? holdP : Mathf.MoveTowards(holdRing.fillAmount, 0f, dt * 4f);
            if (keyHoldRing != null) keyHoldRing.fillAmount = holding ? holdP : Mathf.MoveTowards(keyHoldRing.fillAmount, 0f, dt * 4f);
            if (crouchIcon != null && theme != null) crouchIcon.sprite = hub.Crouch ? theme.iconStand : theme.iconCrouch;
            if (rig != null)
            {
                bool fpp = rig.Mode == CameraMode.FirstPerson;
                if (cameraLabel != null) cameraLabel.text = fpp ? "FPP" : "TPP";
                if (cameraIcon != null && theme != null) cameraIcon.sprite = fpp ? theme.iconFPP : theme.iconTPP;
                _dotAlpha = Mathf.MoveTowards(_dotAlpha, hasPlayer && !menu && !LayoutPreview && rig.FirstPersonWeight > 0.95f ? (cur != null ? 0.9f : 0.42f) : 0f, dt * 4f);
                if (centerDot != null) { centerDot.alpha = _dotAlpha; centerDot.transform.localScale = Vector3.one * (cur != null ? 1.35f : 1f); }
            }

            // ---------------- joystick
            UpdateJoystick(hub, dt);

            // ---------------- prompt
            if (cur != null) _shown = cur;
            if (_shown is UnityEngine.Object so && so == null) _shown = null;
            bool showPrompt = hasPlayer && !menu && !LayoutPreview && (cur != null || holding) && _shown != null;
            _promptAlpha = Mathf.MoveTowards(_promptAlpha, showPrompt ? 1f : 0f, dt * (showPrompt ? 7f : 4f));
            if (promptGroup != null) promptGroup.alpha = _promptAlpha;
            if (promptRoot != null)
            {
                float slide = (1f - HudKit_EaseOut(_promptAlpha)) * 18f;
                promptRoot.anchoredPosition = new Vector2(touch ? slide : -slide, 0f);
            }
            if (_promptAlpha > 0f && _shown != null)
            {
                string jp = SafeGet(() => _shown.PromptJP), en = SafeGet(() => _shown.Prompt);
                float holdSec = SafeGet(() => _shown.HoldSeconds);
                en = en ?? ""; jp = jp ?? "";
                bool desktop = !touch;
                string hold = holdSec > 0f ? (desktop ? "長押し" : "長押し") : "";
                if (keyCapLabel != null) keyCapLabel.text = hub.Scheme == InputScheme.Gamepad ? PadWestGlyph() : "E";
                string key = jp + "|" + en + "|" + desktop + "|" + hold + "|" + UIPrefs.TextScale;
                if (key != _layoutKey) { _layoutKey = key; LayoutPrompt(jp, en, holdSec > 0f, desktop); }
            }
            else if (_promptAlpha <= 0f) _shown = null;
        }

        static float HudKit_Damp(float a, float b, float k) => Mathf.Lerp(a, b, 1f - Mathf.Exp(-k * Time.unscaledDeltaTime));
        static float HudKit_EaseOut(float t) { t = Mathf.Clamp01(t); return 1f - (1f - t) * (1f - t) * (1f - t); }

        static string PadWestGlyph()
        {
            var pad = Gamepad.current;
            if (pad == null) return "X";
            string n = pad.GetType().Name;
            return n.Contains("DualShock") || n.Contains("DualSense") ? "□" : "X";
        }

        Sprite ActionIcon(IInteractable it)
        {
            if (theme == null) return null;
            InteractAnim a = InteractAnim.None;
            if (it != null) { try { a = it.Anim; } catch { } }
            Sprite s = a switch
            {
                InteractAnim.PressButton => theme.iconPress,
                InteractAnim.PullLever => theme.iconPull,
                InteractAnim.PickUp => theme.iconPickUp,
                InteractAnim.Revive => theme.iconRevive,
                InteractAnim.PushHeavy => theme.iconPush,
                _ => theme.iconHand,
            };
            return s != null ? s : theme.iconAction;
        }

        /// <summary>Touch: text right-aligned, left of the Action button. Desktop/pad: key cap + text right of the crosshair.</summary>
        void LayoutPrompt(string jp, string en, bool hold, bool desktop)
        {
            if (promptJP == null || promptEN == null || promptRoot == null) return;
            var anchor = desktop ? promptAnchorDesktop : promptAnchorTouch;
            if (anchor != null && promptRoot.parent != anchor) { promptRoot.SetParent(anchor, false); promptRoot.anchoredPosition = Vector2.zero; }
            float k = UIPrefs.TextScale;
            promptJP.fontSize = 38f * k; promptEN.fontSize = 25f * k;
            promptJP.text = jp;
            promptEN.text = hold ? (string.IsNullOrEmpty(en) ? "長押し  <size=80%>HOLD</size>" : en + "   <color=#E8E6E180>·  長押し HOLD</color>") : en;
            promptJP.gameObject.SetActive(!string.IsNullOrEmpty(jp));
            bool two = promptJP.gameObject.activeSelf;
            float w = Mathf.Max(two ? promptJP.GetPreferredValues(promptJP.text).x : 0f, promptEN.GetPreferredValues(promptEN.text).x);
            float hJP = 46f * k, hEN = 32f * k;
            Vector2 side = desktop ? new Vector2(0f, 0.5f) : new Vector2(1f, 0.5f);
            float textX = desktop ? 104f : -26f;
            var align = desktop ? TextAlignmentOptions.Left : TextAlignmentOptions.Right;
            float jpY = two ? hEN * 0.5f + 2f : 0f, enY = two ? -hJP * 0.5f - 2f : 0f;
            foreach (var (t, y, h) in new[] { (promptJP, jpY, hJP), (promptEN, enY, hEN) })
            {
                var rt = t.rectTransform;
                rt.anchorMin = rt.anchorMax = side; rt.pivot = side;
                rt.anchoredPosition = new Vector2(textX, y);
                rt.sizeDelta = new Vector2(w + 8f, h);
                t.alignment = align;
            }
            if (promptRule != null)
            {
                promptRule.anchorMin = promptRule.anchorMax = side;
                promptRule.anchoredPosition = new Vector2(desktop ? 84f : -6f, 0f);
                promptRule.sizeDelta = new Vector2(2f, two ? hJP + hEN : hEN + 8f);
            }
            if (keyCap != null) { keyCap.gameObject.SetActive(desktop); keyCap.anchorMin = keyCap.anchorMax = new Vector2(0f, 0.5f); keyCap.pivot = new Vector2(0f, 0.5f); keyCap.anchoredPosition = Vector2.zero; }
            if (promptBackdrop != null)
            {
                var b = promptBackdrop.rectTransform;
                float bw = w + 26f + 220f + (desktop ? 104f : 0f);
                b.anchorMin = b.anchorMax = side;
                b.pivot = new Vector2(1f, 0.5f);
                b.sizeDelta = new Vector2(bw, (two ? hJP + hEN : hEN) + 56f);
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
            bool active = hub.JoystickActive && !LayoutPreview;
            Vector2 target;
            if (active && parent != null)
            {
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, hub.JoystickOriginPx, CanvasCamera, out target);
                _joyPos = target; // appear under the thumb, no slide
            }
            else
            {
                target = joystickRest != null ? (Vector2)parent.InverseTransformPoint(joystickRest.position) : _joyPos;
                _joyPos = LayoutPreview ? target : Vector2.Lerp(_joyPos, target, 1f - Mathf.Exp(-10f * dt));
            }
            _joyWasActive = active;
            joystick.anchoredPosition = Vector2.zero;
            joystick.localPosition = new Vector3(_joyPos.x, _joyPos.y, 0f);
            float r = hub.joystickRadius;
            Vector2 knob = active ? hub.JoystickValue * r : Vector2.zero;
            if (joystickKnob != null)
                joystickKnob.anchoredPosition = Vector2.Lerp(joystickKnob.anchoredPosition, knob, active ? 1f : 1f - Mathf.Exp(-14f * dt));
            _joyAlpha = Mathf.MoveTowards(_joyAlpha, active ? activeAlpha : LayoutPreview ? 0.9f : idleAlpha, dt * (active ? 10f : 2.5f));
            if (joystickGroup != null) joystickGroup.alpha = _joyAlpha;
            _sprintAlpha = Mathf.MoveTowards(_sprintAlpha, active && hub.JoystickSprinting ? 1f : 0f, dt * 6f);
            if (joystickSprintRing != null) { var c = joystickSprintRing.color; c.a = _sprintAlpha * 0.9f; joystickSprintRing.color = c; joystickSprintRing.rectTransform.localScale = Vector3.one * (1f + 0.05f * _sprintAlpha); }
            if (sprintLabel != null) sprintLabel.alpha = _sprintAlpha * 0.9f;
        }

        Camera CanvasCamera => canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
    }
}
