// Hollow Hours — short, subtle phone haptics (owner: feel). Android only; everything else is a no-op.
// Pixel phones have a precise LRA motor: predefined effects (TICK / CLICK / HEAVY_CLICK, API 29+) feel crisp; older
// devices fall back to a short one-shot with amplitude (API 26+) or a legacy vibrate.
// Only fires while the player uses touch (InputHub.Scheme == Touch) and the player's setting allows it
// (HollowHours.UI.UIPrefs.Haptics — the same switch as the UI's own HollowHours.UI.Haptics). Rate-limited.
// Gameplay feel only (landings, sprint engage, HUD button presses, interactions); menus/HUD use HollowHours.UI.Haptics.
using UnityEngine;

namespace HollowHours.Player
{
    public enum HapticKind
    {
        /// <summary>Lightest: UI button press, sprint engaged.</summary>
        Tick = 0,
        /// <summary>Crisp click: interaction done, light landing.</summary>
        Click = 1,
        /// <summary>Heavier: hard landing, being downed.</summary>
        Heavy = 2,
        /// <summary>A longer soft thud (ms/amplitude scaled by strength 0..1): big falls, crash.</summary>
        Thud = 3,
    }

    public static class PlayerHaptics
    {
        static float _lastTime = -10f;
        static HapticKind _lastKind;
        /// <summary>The player's setting (Settings → haptics), shared with the UI.</summary>
        public static bool Enabled => HollowHours.UI.UIPrefs.Haptics;
        /// <summary>Diagnostics / tests: how many pulses were requested (after filtering).</summary>
        public static int Count { get; private set; }
        public static HapticKind LastKind => _lastKind;
        /// <summary>Tests: allow pulses even when the scheme isn't Touch.</summary>
        public static bool ForceAllow;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _lastTime = -10f; Count = 0; ForceAllow = false; }

        public static void Play(HapticKind kind, float strength = 1f)
        {
            if (!Enabled) return;
            var hub = InputHub.Instance;
            if (!ForceAllow && (hub == null || hub.Scheme != InputScheme.Touch)) return;
            float now = Time.unscaledTime;
            // never two pulses closer than 60 ms; a stronger one may replace a weaker one after 30 ms
            if (now - _lastTime < 0.06f && !(kind > _lastKind && now - _lastTime > 0.03f)) return;
            _lastTime = now; _lastKind = kind; Count++;
#if UNITY_ANDROID && !UNITY_EDITOR
            Android.Pulse(kind, Mathf.Clamp01(strength));
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        static class Android
        {
            static AndroidJavaObject _vibrator;
            static AndroidJavaClass _effect;
            static int _sdk = -1;
            static bool _failed, _hasAmp;
            static bool _never; // keeps a Handheld.Vibrate reference so Unity adds the VIBRATE permission to the manifest

            static bool Init()
            {
                if (_failed) return false;
                if (_vibrator != null) return true;
                try
                {
                    if (_never) Handheld.Vibrate();
                    using (var ver = new AndroidJavaClass("android.os.Build$VERSION")) _sdk = ver.GetStatic<int>("SDK_INT");
                    using (var up = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (var act = up.GetStatic<AndroidJavaObject>("currentActivity"))
                        _vibrator = act.Call<AndroidJavaObject>("getSystemService", "vibrator");
                    if (_vibrator == null || !_vibrator.Call<bool>("hasVibrator")) { _failed = true; return false; }
                    if (_sdk >= 26) { _effect = new AndroidJavaClass("android.os.VibrationEffect"); _hasAmp = _vibrator.Call<bool>("hasAmplitudeControl"); }
                    return true;
                }
                catch (System.Exception e) { Debug.LogWarning("[Haptics] unavailable: " + e.Message); _failed = true; return false; }
            }

            public static void Pulse(HapticKind kind, float s)
            {
                if (!Init()) return;
                try
                {
                    if (_sdk >= 29 && kind != HapticKind.Thud)
                    {
                        // VibrationEffect.EFFECT_TICK = 2, EFFECT_CLICK = 0, EFFECT_HEAVY_CLICK = 5
                        int id = kind == HapticKind.Tick ? 2 : kind == HapticKind.Click ? 0 : 5;
                        using (var e = _effect.CallStatic<AndroidJavaObject>("createPredefined", id)) _vibrator.Call("vibrate", e);
                        return;
                    }
                    long ms = kind == HapticKind.Tick ? 8 : kind == HapticKind.Click ? 14 : kind == HapticKind.Heavy ? 24 : (long)Mathf.Lerp(30f, 70f, s);
                    int amp = kind == HapticKind.Tick ? 50 : kind == HapticKind.Click ? 110 : kind == HapticKind.Heavy ? 200 : (int)Mathf.Lerp(90f, 255f, s);
                    if (_sdk >= 26)
                    {
                        using (var e = _effect.CallStatic<AndroidJavaObject>("createOneShot", ms, _hasAmp ? amp : -1)) _vibrator.Call("vibrate", e);
                    }
                    else _vibrator.Call("vibrate", ms);
                }
                catch (System.Exception e) { Debug.LogWarning("[Haptics] " + e.Message); _failed = true; }
            }
        }
#endif
    }
}
