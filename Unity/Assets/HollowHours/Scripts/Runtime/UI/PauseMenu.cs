// Hollow Hours — pause / settings menu (inside the TouchHUD prefab). Opens on the pause button / Esc / Start.
// The game keeps running (multiplayer); the local player's input is disabled while it is open.
// Leave asks for a second press, then raises PauseMenuEvents.LeaveRequested (net leaves the session).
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
        float _alpha; float _leaveArmedUntil = -1f; bool _binding;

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
