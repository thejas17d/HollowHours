// Hollow Hours — short, quiet vibrations for menus and the HUD (Android only). Respects UIPrefs.Haptics.
// Use sparingly: a tick for a confirmed press, a thud when you go down, a slow pulse near danger.
// API 29+: the system's predefined TICK / CLICK / HEAVY_CLICK effects (crisp on the Pixel's LRA); API 26–28: one-shots
// with an amplitude; older: plain short vibrate. Gameplay feel (landings, sprint) is the feel owner's PlayerHaptics.
using UnityEngine;

namespace HollowHours.UI
{
    public static class Haptics
    {
        static float _nextAllowed;
        static bool _broken;

        const int EffectClick = 0, EffectTick = 2, EffectHeavyClick = 5;

        /// <summary>Light tick (a confirmed tap, a hold completing).</summary>
        public static void Tick() => Play(12, 70, EffectTick);
        /// <summary>Medium bump (a choice made, a revive done).</summary>
        public static void Bump() => Play(28, 140, EffectClick);
        /// <summary>Heavy thud (you were downed, a strike).</summary>
        public static void Thud() => Play(90, 255, EffectHeavyClick);
        /// <summary>Heartbeat-like pulse for danger close by (call at most once per beat).</summary>
        public static void Beat(float strength01) => Play(22, Mathf.RoundToInt(Mathf.Lerp(40, 180, Mathf.Clamp01(strength01))), -1);

        /// <summary>One vibration of <paramref name="ms"/> milliseconds at amplitude 1..255 (predefined effect id on API 29+, -1 = none).</summary>
        public static void Play(int ms, int amplitude, int predefined = -1)
        {
            if (_broken || !UIPrefs.Haptics || Time.unscaledTime < _nextAllowed) return;
            _nextAllowed = Time.unscaledTime + 0.04f;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                if (_vibrator == null)
                {
                    using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                    var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                    _vibrator = activity.Call<AndroidJavaObject>("getSystemService", "vibrator");
                    using var version = new AndroidJavaClass("android.os.Build$VERSION");
                    _sdk = version.GetStatic<int>("SDK_INT");
                }
                if (_vibrator == null) return;
                if (_sdk >= 29 && predefined >= 0)
                {
                    using var effectClass = new AndroidJavaClass("android.os.VibrationEffect");
                    using var effect = effectClass.CallStatic<AndroidJavaObject>("createPredefined", predefined);
                    _vibrator.Call("vibrate", effect);
                }
                else if (_sdk >= 26)
                {
                    using var effectClass = new AndroidJavaClass("android.os.VibrationEffect");
                    using var effect = effectClass.CallStatic<AndroidJavaObject>("createOneShot", (long)ms, Mathf.Clamp(amplitude, 1, 255));
                    _vibrator.Call("vibrate", effect);
                }
                else _vibrator.Call("vibrate", (long)ms);
                if (_sdk < 0) Handheld.Vibrate(); // never runs; makes Unity add the VIBRATE permission to the manifest
            }
            catch (System.Exception e) { Debug.LogWarning("[Haptics] disabled for this session: " + e.Message); _broken = true; }
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        static AndroidJavaObject _vibrator; static int _sdk;
#endif
    }
}
