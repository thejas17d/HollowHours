using System;
using UnityEngine;

namespace HollowHours.Core
{
    public enum CameraMode { ThirdPerson = 0, FirstPerson = 1 }
    public enum QualityPreset { Low = 0, Medium = 1, High = 2 }

    /// <summary>
    /// Player settings, stored in PlayerPrefs. Any system may read; the Settings menu writes.
    /// Subscribe to Changed to react live.
    /// </summary>
    public static class GameSettings
    {
        public static event Action Changed;

        static CameraMode? _cam; static float? _sens; static QualityPreset? _q; static bool? _subs; static float? _vol; static bool? _invertY;

        public static CameraMode Camera
        {
            get => _cam ??= (CameraMode)PlayerPrefs.GetInt("hh.camera", (int)CameraMode.ThirdPerson);
            set { _cam = value; PlayerPrefs.SetInt("hh.camera", (int)value); Changed?.Invoke(); }
        }
        /// <summary>Look sensitivity multiplier, 0.2 .. 3, default 1.</summary>
        public static float LookSensitivity
        {
            get => _sens ??= PlayerPrefs.GetFloat("hh.sens", 1f);
            set { _sens = Mathf.Clamp(value, 0.2f, 3f); PlayerPrefs.SetFloat("hh.sens", _sens.Value); Changed?.Invoke(); }
        }
        public static bool InvertY
        {
            get => _invertY ??= PlayerPrefs.GetInt("hh.invy", 0) == 1;
            set { _invertY = value; PlayerPrefs.SetInt("hh.invy", value ? 1 : 0); Changed?.Invoke(); }
        }
        /// <summary>Default High (Pixel 10a target).</summary>
        public static QualityPreset Quality
        {
            get => _q ??= (QualityPreset)PlayerPrefs.GetInt("hh.quality", (int)QualityPreset.High);
            set { _q = value; PlayerPrefs.SetInt("hh.quality", (int)value); Changed?.Invoke(); }
        }
        public static bool Subtitles
        {
            get => _subs ??= PlayerPrefs.GetInt("hh.subs", 1) == 1;
            set { _subs = value; PlayerPrefs.SetInt("hh.subs", value ? 1 : 0); Changed?.Invoke(); }
        }
        public static float MasterVolume
        {
            get => _vol ??= PlayerPrefs.GetFloat("hh.vol", 1f);
            set { _vol = Mathf.Clamp01(value); PlayerPrefs.SetFloat("hh.vol", _vol.Value); AudioListener.volume = _vol.Value; Changed?.Invoke(); }
        }
        public static void Save() => PlayerPrefs.Save();

        // review: the saved volume was only applied when the slider moved, so every launch started at 100 %.
        // Also flush PlayerPrefs when the app loses focus (Android may kill a backgrounded app without OnApplicationQuit;
        // the Title's Vol +/- buttons never call Save()).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void ApplyOnBoot()
        {
            AudioListener.volume = MasterVolume;
            Application.focusChanged -= OnFocusChanged;
            Application.focusChanged += OnFocusChanged;
        }

        static void OnFocusChanged(bool focused) { if (!focused) PlayerPrefs.Save(); }
    }
}
