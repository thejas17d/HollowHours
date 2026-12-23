// Hollow Hours — pause / settings menu (inside the TouchHUD prefab, built by PlayerUIBuilder). Opens on the pause
// button / Esc / Start. The game keeps running (multiplayer); the local player's input is disabled while it is open.
// Left: resume, seals, leave (asks for a second press). Right: settings in three tabs —
//   表示 Display (quality, text size, subtitles, subtitle size / backdrop, colour assist, screen shake)
//   操作 Controls (camera, sensitivity, look acceleration, invert, button size / opacity, haptics, edit the touch layout)
//   音  Audio (master + music / effects / ambience / voice / interface buses).
// Settings-only mode (Title screen): PauseMenu.OpenSettingsOnly() — just the settings with a "戻る / BACK" button.
// Every change applies live and is saved when the menu closes.
using HollowHours.Core;
using HollowHours.Player;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace HollowHours.UI
{
    [DefaultExecutionOrder(-150)] // reads InputHub.PausePressed the same frame
    public class PauseMenu : MonoBehaviour
    {
        public Canvas canvas;
        public CanvasGroup group;
        public RectTransform panel;
        [Tooltip("Right-hand settings card; scaled down on narrow (16:9) screens so it never covers the left column.")]
        public RectTransform settingsCard;
        [Header("Tabs")]
        public HHSegmented tabs;
        public RectTransform[] pages = new RectTransform[0];
        [Header("Display")]
        public HHSegmented quality, textSize, subtitles, subtitleSize, subtitleBackdrop, colourAssist;
        public Slider shake; public TextMeshProUGUI shakeValue;
        [Header("Controls")]
        public HHSegmented cameraMode, invertY, haptics;
        public Slider sensitivity, controlScale, controlOpacity, lookAccel;
        public TextMeshProUGUI sensitivityValue, controlScaleValue, controlOpacityValue, lookAccelValue;
        public Button editLayout;
        [Header("Audio")]
        public Slider volume;
        public TextMeshProUGUI volumeValue;
        public Slider[] busVolumes = new Slider[0];          // Music, SFX, Ambience, Voice, UI (HollowHours.Audio.AudioBus 1..5)
        public TextMeshProUGUI[] busValues = new TextMeshProUGUI[0];
        [Header("Left column")]
        public Button resumeButton, leaveButton, sealsButton;
        public TextMeshProUGUI leaveJP, leaveEN;
        public float leaveConfirmSeconds = 3f;

        public bool IsOpen { get; private set; }
        /// <summary>True while opened through OpenSettings / OpenSettingsOnly (no Resume/Leave).</summary>
        public bool SettingsOnly { get; private set; }
        /// <summary>The live pause menu (inside the TouchHUD instance), or null.</summary>
        public static PauseMenu Current { get; private set; }
        public int Tab { get; private set; }

        float _alpha; float _leaveArmedUntil = -1f; bool _binding, _hiddenForLayout;
        TextMeshProUGUI _title, _sub, _resumeJP, _resumeEN; GameObject _note;
        string _titleText, _subText, _resumeJPText, _resumeENText;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Current = null;

        /// <summary>Open only the settings (e.g. from the Title screen). Returns false if no pause menu exists
        /// (instantiate Prefabs/UI/TouchHUD.prefab once; its touch controls stay hidden without a player).</summary>
        public static bool OpenSettingsOnly()
        {
            var m = Current != null ? Current : FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Exclude);
            if (m == null) return false;
            m.OpenSettings();
            return true;
        }

        public void OpenSettings()
        {
            if (IsOpen && !SettingsOnly) return;
            SettingsOnly = true;
            ApplyLayout();
            Open();
        }

        void OnEnable() { Current = this; }
        void OnDisable() { if (Current == this) Current = null; }

        void Awake()
        {
            if (group != null) { group.alpha = 0f; group.blocksRaycasts = false; group.interactable = false; }
            if (canvas != null) canvas.enabled = false;
            if (tabs != null) tabs.Changed += v => SetTab(v);
            // display
            Seg(quality, v => GameSettings.Quality = (QualityPreset)v);
            Seg(textSize, v => UIPrefs.TextSize = v);
            Seg(subtitles, v => GameSettings.Subtitles = v == 1);
            Seg(subtitleSize, v => UIPrefs.SubtitleSize = v);
            Seg(subtitleBackdrop, v => UIPrefs.SubtitleBackdrop = v == 1);
            Seg(colourAssist, v => UIPrefs.ColourAssist = v == 1);
            Sld(shake, v => UIPrefs.ScreenShake = v);
            // controls
            Seg(cameraMode, v => { var rig = CameraRig.Instance; if (rig != null) rig.SetMode((CameraMode)v); else GameSettings.Camera = (CameraMode)v; });
            Seg(invertY, v => GameSettings.InvertY = v == 1);
            Seg(haptics, v => { UIPrefs.Haptics = v == 1; if (v == 1) Haptics.Bump(); });
            Sld(sensitivity, v => GameSettings.LookSensitivity = v);
            Sld(lookAccel, v => { UIPrefs.LookAccel = v; UIPrefs.ApplyLookAccel(InputHub.Instance); });
            Sld(controlScale, v => UIPrefs.ControlScale = v);
            Sld(controlOpacity, v => UIPrefs.ControlOpacity = v);
            if (editLayout != null) editLayout.onClick.AddListener(() => HudLayoutEditor.Open());
            // audio
            Sld(volume, v => GameSettings.MasterVolume = v);
            for (int i = 0; i < busVolumes.Length; i++)
            {
                int bus = i + 1;
                Sld(busVolumes[i], v => HollowHours.Audio.AudioPrefs.Set((HollowHours.Audio.AudioBus)bus, v));
            }
            if (resumeButton != null) resumeButton.onClick.AddListener(Close);
            if (leaveButton != null) leaveButton.onClick.AddListener(OnLeave);
            if (sealsButton != null) sealsButton.onClick.AddListener(HollowHours.Loop.SealsCodex.Open);
            CacheLayout();
            SetTab(0); // closed: instant, only the first page active
        }

        void Seg(HHSegmented s, System.Action<int> set) { if (s != null) s.Changed += v => { if (!_binding) set(v); }; }
        void Sld(Slider s, System.Action<float> set) { if (s != null) s.onValueChanged.AddListener(v => { if (!_binding) set(v); RefreshLabels(); }); }

        void CacheLayout()
        {
            if (panel != null)
            {
                var t = panel.Find("Title"); if (t != null) _title = t.GetComponent<TextMeshProUGUI>();
                t = panel.Find("Sub"); if (t != null) _sub = t.GetComponent<TextMeshProUGUI>();
                t = panel.Find("Note"); if (t != null) _note = t.gameObject;
            }
            if (resumeButton != null)
            {
                var t = resumeButton.transform.Find("JP"); if (t != null) _resumeJP = t.GetComponent<TextMeshProUGUI>();
                t = resumeButton.transform.Find("EN"); if (t != null) _resumeEN = t.GetComponent<TextMeshProUGUI>();
            }
            _titleText = _title != null ? _title.text : null; _subText = _sub != null ? _sub.text : null;
            _resumeJPText = _resumeJP != null ? _resumeJP.text : null; _resumeENText = _resumeEN != null ? _resumeEN.text : null;
        }

        void ApplyLayout()
        {
            bool so = SettingsOnly;
            if (_title != null) _title.text = so ? "設定" : _titleText;
            if (_sub != null) _sub.text = so ? "SETTINGS" : _subText;
            if (_note != null) _note.SetActive(!so);
            if (leaveButton != null) leaveButton.gameObject.SetActive(!so);
            if (sealsButton != null) sealsButton.gameObject.SetActive(!so);
            if (_resumeJP != null) _resumeJP.text = so ? "戻る" : _resumeJPText;
            if (_resumeEN != null) _resumeEN.text = so ? "BACK" : _resumeENText;
        }

        /// <summary>Show a settings tab: 0 display, 1 controls, 2 audio.</summary>
        public void SetTab(int t)
        {
            Tab = Mathf.Clamp(t, 0, Mathf.Max(0, pages.Length - 1));
            for (int i = 0; i < pages.Length; i++)
                if (pages[i] != null)
                {
                    var p = pages[i].GetComponent<UIPanel>();
                    if (p != null) p.Show(i == Tab, !IsOpen); else pages[i].gameObject.SetActive(i == Tab);
                }
            if (tabs != null && tabs.Value != Tab) tabs.Set(Tab, false);
        }

        void Update()
        {
            var hub = InputHub.Instance;
            bool pausePressed = hub != null && hub.PausePressed;
            if (hub == null && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame) pausePressed = IsOpen; // Title: Esc closes
            if (pausePressed && !HudLayoutEditor.IsOpen) { if (IsOpen) Close(); else if (InGame) Open(); }
            // gamepad shoulder buttons switch tabs
            var pad = Gamepad.current;
            if (IsOpen && pad != null && pages.Length > 1)
            {
                if (pad.rightShoulder.wasPressedThisFrame) SetTab((Tab + 1) % pages.Length);
                if (pad.leftShoulder.wasPressedThisFrame) SetTab((Tab + pages.Length - 1) % pages.Length);
                if (pad.buttonEast.wasPressedThisFrame && !HudLayoutEditor.IsOpen) Close();
            }
            float dt = Time.unscaledDeltaTime;
            bool visible = IsOpen && !_hiddenForLayout;
            _alpha = Mathf.MoveTowards(_alpha, visible ? 1f : 0f, dt * (visible ? 5f : 7f));
            if (group != null) { group.alpha = _alpha; group.blocksRaycasts = visible; group.interactable = visible; }
            float e = 1f - (1f - _alpha) * (1f - _alpha);
            if (settingsCard != null && panel != null && _alpha > 0f)
            {
                float avail = panel.rect.width - 780f;               // left column reserve
                float need = settingsCard.rect.width + 110f;
                float k = Mathf.Clamp(avail / Mathf.Max(1f, need), 0.7f, 1f);
                settingsCard.localScale = new Vector3(k, k, 1f);
            }
            if (panel != null) panel.anchoredPosition = new Vector2(Mathf.Lerp(-36f, 0f, e), panel.anchoredPosition.y);
            if (canvas != null) canvas.enabled = _alpha > 0.001f;
            if (_leaveArmedUntil > 0f && Time.unscaledTime > _leaveArmedUntil) { _leaveArmedUntil = -1f; RefreshLeave(); }
        }

        /// <summary>Pause only opens in a gameplay scene (a player or a Shade camera); the Title uses OpenSettingsOnly.</summary>
        static bool InGame => CameraRig.Instance != null && (CameraRig.Instance.AttachedPlayer != null || CameraRig.Instance.IsSpectating)
                              && !HollowHours.Story.StoryState.Cinematic;

        /// <summary>The layout editor hides the menu (still "open": input stays off) and brings it back when done.</summary>
        public void HideForLayout(bool hide) { _hiddenForLayout = hide; if (!hide) Bind(); }

        public void Open()
        {
            if (IsOpen) return;
            ApplyLayout();
            IsOpen = true;
            _hiddenForLayout = false;
            Bind();
            SetTab(Tab);
            if (group != null) { group.blocksRaycasts = true; group.interactable = true; }
            var hub = InputHub.Instance; if (hub != null) hub.Enabled = false;
            _leaveArmedUntil = -1f; RefreshLeave();
            PauseMenuEvents.SetOpen(true);
            var es = EventSystem.current;
            if (es != null) es.SetSelectedGameObject(!Application.isMobilePlatform && (Gamepad.current != null) && resumeButton != null ? resumeButton.gameObject : null);
        }

        public void Close()
        {
            if (!IsOpen) return;
            if (HudLayoutEditor.IsOpen) HudLayoutEditor.Close();
            IsOpen = false;
            SettingsOnly = false; // layout is restored on the next Open()
            _hiddenForLayout = false;
            if (group != null) { group.blocksRaycasts = false; group.interactable = false; }
            var hub = InputHub.Instance; if (hub != null) hub.Enabled = true;
            GameSettings.Save(); UIPrefs.Save();
            PauseMenuEvents.SetOpen(false);
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        void Bind()
        {
            _binding = true;
            if (quality != null) quality.Set((int)GameSettings.Quality, false);
            if (textSize != null) textSize.Set(UIPrefs.TextSize, false);
            if (subtitles != null) subtitles.Set(GameSettings.Subtitles ? 1 : 0, false);
            if (subtitleSize != null) subtitleSize.Set(UIPrefs.SubtitleSize, false);
            if (subtitleBackdrop != null) subtitleBackdrop.Set(UIPrefs.SubtitleBackdrop ? 1 : 0, false);
            if (colourAssist != null) colourAssist.Set(UIPrefs.ColourAssist ? 1 : 0, false);
            if (shake != null) shake.SetValueWithoutNotify(UIPrefs.ScreenShake);
            if (cameraMode != null) cameraMode.Set((int)GameSettings.Camera, false);
            if (invertY != null) invertY.Set(GameSettings.InvertY ? 1 : 0, false);
            if (haptics != null) haptics.Set(UIPrefs.Haptics ? 1 : 0, false);
            if (sensitivity != null) sensitivity.SetValueWithoutNotify(GameSettings.LookSensitivity);
            if (lookAccel != null) lookAccel.SetValueWithoutNotify(PlayerPrefs.HasKey("hh.ui.lookaccel") || InputHub.Instance == null ? UIPrefs.LookAccel : InputHub.Instance.touchLookAccel);
            if (controlScale != null) controlScale.SetValueWithoutNotify(UIPrefs.ControlScale);
            if (controlOpacity != null) controlOpacity.SetValueWithoutNotify(UIPrefs.ControlOpacity);
            if (volume != null) volume.SetValueWithoutNotify(GameSettings.MasterVolume);
            for (int i = 0; i < busVolumes.Length; i++)
                if (busVolumes[i] != null) busVolumes[i].SetValueWithoutNotify(HollowHours.Audio.AudioPrefs.Get((HollowHours.Audio.AudioBus)(i + 1)));
            _binding = false;
            RefreshLabels();
        }

        void RefreshLabels()
        {
            static string Pct(Slider s) => Mathf.RoundToInt(s.value * 100f) + "%";
            if (sensitivityValue != null && sensitivity != null) sensitivityValue.text = sensitivity.value.ToString("0.00") + "×";
            if (lookAccelValue != null && lookAccel != null) lookAccelValue.text = lookAccel.value < 0.005f ? "オフ OFF" : Pct(lookAccel);
            if (volumeValue != null && volume != null) volumeValue.text = Pct(volume);
            if (shakeValue != null && shake != null) shakeValue.text = Pct(shake);
            if (controlScaleValue != null && controlScale != null) controlScaleValue.text = Pct(controlScale);
            if (controlOpacityValue != null && controlOpacity != null) controlOpacityValue.text = Pct(controlOpacity);
            for (int i = 0; i < busVolumes.Length && i < busValues.Length; i++)
                if (busVolumes[i] != null && busValues[i] != null) busValues[i].text = Pct(busVolumes[i]);
        }

        void OnLeave()
        {
            if (_leaveArmedUntil < 0f) { _leaveArmedUntil = Time.unscaledTime + leaveConfirmSeconds; RefreshLeave(); Haptics.Bump(); return; }
            _leaveArmedUntil = -1f;
            Close();
            if (PauseMenuEvents.HasLeaveListeners) PauseMenuEvents.RaiseLeave();
            else Debug.Log("[PauseMenu] Leave pressed (no session to leave — offline test)");
        }

        void RefreshLeave()
        {
            bool armed = _leaveArmedUntil > 0f;
            if (leaveJP != null) leaveJP.text = armed ? "もう一度押すと退出する" : "退出する";
            if (leaveEN != null) leaveEN.text = armed ? "PRESS AGAIN TO LEAVE" : "LEAVE";
        }
    }
}
