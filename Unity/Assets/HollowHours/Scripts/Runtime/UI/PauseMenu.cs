// Hollow Hours — pause / settings menu (inside the TouchHUD prefab). Opens on the pause button / Esc / Start.
// The game keeps running (multiplayer); the local player's input is disabled while it is open.
// Leave asks for a second press, then raises PauseMenuEvents.LeaveRequested (net leaves the session).
// Settings-only mode (Title screen): PauseMenu.OpenSettingsOnly() shows just the settings column with a
// "戻る / BACK" button; Leave and the pause note are hidden. Closing fires PauseMenuEvents.MenuToggled(false).
using HollowHours.Core;
using HollowHours.Player;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HollowHours.UI
{
    [DefaultExecutionOrder(-150)] // reads InputHub.PausePressed the same frame
    public class PauseMenu : MonoBehaviour
    {
        public Canvas canvas;
        public CanvasGroup group;
        public RectTransform panel;
        public HHSegmented cameraMode, invertY, quality, subtitles;
        public Slider sensitivity, volume;
        public TextMeshProUGUI sensitivityValue, volumeValue;
        public Button resumeButton, leaveButton;
        public TextMeshProUGUI leaveJP, leaveEN;
        public float leaveConfirmSeconds = 3f;

        public bool IsOpen { get; private set; }
        /// <summary>True while opened through OpenSettings / OpenSettingsOnly (no Resume/Leave).</summary>
        public bool SettingsOnly { get; private set; }
        /// <summary>The live pause menu (inside the TouchHUD instance), or null.</summary>
        public static PauseMenu Current { get; private set; }
        float _alpha; float _leaveArmedUntil = -1f; bool _binding;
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
            if (cameraMode != null) cameraMode.Changed += v => { if (!_binding) { var rig = CameraRig.Instance; if (rig != null) rig.SetMode((CameraMode)v); else GameSettings.Camera = (CameraMode)v; } };
            if (invertY != null) invertY.Changed += v => { if (!_binding) GameSettings.InvertY = v == 1; };
            if (quality != null) quality.Changed += v => { if (!_binding) GameSettings.Quality = (QualityPreset)v; };
            if (subtitles != null) subtitles.Changed += v => { if (!_binding) GameSettings.Subtitles = v == 1; };
            if (sensitivity != null) sensitivity.onValueChanged.AddListener(v => { if (!_binding) GameSettings.LookSensitivity = v; RefreshLabels(); });
            if (volume != null) volume.onValueChanged.AddListener(v => { if (!_binding) GameSettings.MasterVolume = v; RefreshLabels(); });
            if (resumeButton != null) resumeButton.onClick.AddListener(Close);
            if (leaveButton != null) leaveButton.onClick.AddListener(OnLeave);
            CacheLayout();
        }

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
            if (_resumeJP != null) _resumeJP.text = so ? "戻る" : _resumeJPText;
            if (_resumeEN != null) _resumeEN.text = so ? "BACK" : _resumeENText;
        }

        void Update()
        {
            var hub = InputHub.Instance;
            if (hub != null && hub.PausePressed) { if (IsOpen) Close(); else Open(); }
            float dt = Time.unscaledDeltaTime;
            _alpha = Mathf.MoveTowards(_alpha, IsOpen ? 1f : 0f, dt * (IsOpen ? 6f : 8f));
            if (group != null) group.alpha = _alpha;
            if (panel != null) panel.anchoredPosition = new Vector2(Mathf.Lerp(-40f, 0f, Smooth(_alpha)), panel.anchoredPosition.y);
            if (canvas != null) canvas.enabled = _alpha > 0.001f;
            if (_leaveArmedUntil > 0f && Time.unscaledTime > _leaveArmedUntil) { _leaveArmedUntil = -1f; RefreshLeave(); }
        }

        static float Smooth(float t) => t * t * (3f - 2f * t);

        public void Open()
        {
            if (IsOpen) return;
            ApplyLayout();
            IsOpen = true;
            Bind();
            if (group != null) { group.blocksRaycasts = true; group.interactable = true; }
            var hub = InputHub.Instance; if (hub != null) hub.Enabled = false;
            _leaveArmedUntil = -1f; RefreshLeave();
            PauseMenuEvents.SetOpen(true);
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            SettingsOnly = false; // layout is restored on the next Open()
            if (group != null) { group.blocksRaycasts = false; group.interactable = false; }
            var hub = InputHub.Instance; if (hub != null) hub.Enabled = true;
            GameSettings.Save();
            PauseMenuEvents.SetOpen(false);
        }

        void Bind()
        {
            _binding = true;
            if (cameraMode != null) cameraMode.Set((int)GameSettings.Camera, false);
            if (invertY != null) invertY.Set(GameSettings.InvertY ? 1 : 0, false);
            if (quality != null) quality.Set((int)GameSettings.Quality, false);
            if (subtitles != null) subtitles.Set(GameSettings.Subtitles ? 1 : 0, false);
            if (sensitivity != null) sensitivity.SetValueWithoutNotify(GameSettings.LookSensitivity);
            if (volume != null) volume.SetValueWithoutNotify(GameSettings.MasterVolume);
            _binding = false;
            RefreshLabels();
        }

        void RefreshLabels()
        {
            if (sensitivityValue != null && sensitivity != null) sensitivityValue.text = sensitivity.value.ToString("0.00") + "×";
            if (volumeValue != null && volume != null) volumeValue.text = Mathf.RoundToInt(volume.value * 100f) + "%";
        }

        void OnLeave()
        {
            if (_leaveArmedUntil < 0f) { _leaveArmedUntil = Time.unscaledTime + leaveConfirmSeconds; RefreshLeave(); return; }
            _leaveArmedUntil = -1f;
            Close();
            if (PauseMenuEvents.HasLeaveListeners) PauseMenuEvents.RaiseLeave();
            else Debug.Log("[PauseMenu] Leave pressed (no session to leave — offline test)");
        }

        void RefreshLeave()
        {
            bool armed = _leaveArmedUntil > 0f;
            if (leaveJP != null) leaveJP.text = armed ? "もう一度押すと退出します" : "退出する";
            if (leaveEN != null) leaveEN.text = armed ? "PRESS AGAIN TO LEAVE" : "LEAVE";
        }
    }
}
