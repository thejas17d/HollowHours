using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace HollowHours.CarParkFX
{
    /// <summary>
    /// Scene object in CarPark.unity (owner: carpark-art). Presents the "lights fail" variant: the car park's light is
    /// baked, so dimming Light components alone changes nothing on screen. Instead a dedicated post Volume
    /// (exposure down, cold, desaturated) is faded in with a short power-failure stutter, and the flickering fixtures
    /// switch off. The emissive exit signs stay (battery-backed) and bloom through the dark.
    /// Driven by the trial's static <c>LightsOutChanged(bool)</c> event (found by reflection, so the art scene has no
    /// compile-time dependency on the logic code) or by calling <see cref="SetLightsOut"/> directly.
    /// </summary>
    public class CarParkLights : MonoBehaviour
    {
        public static bool LightsOut { get; private set; }

        [Tooltip("Global volume with the blackout grade; weight 0 normally.")]
        public Volume blackoutVolume;
        public float fadeIn = 0.35f, fadeOut = 1.2f;

        static CarParkLights _current;
        float _w, _stutter;
        Delegate _handler;
        EventInfo _event;

        public static void SetLightsOut(bool on)
        {
            if (LightsOut == on) return;
            LightsOut = on;
            if (_current != null) _current._stutter = on ? 0.45f : 0.3f;
        }

        void OnEnable()
        {
            _current = this;
            LightsOut = false;
            if (blackoutVolume != null) blackoutVolume.weight = 0f;
            try
            {
                var t = Type.GetType("HollowHours.Trials.CarParkTrial, Assembly-CSharp");
                _event = t?.GetEvent("LightsOutChanged", BindingFlags.Public | BindingFlags.Static);
                if (_event != null && _event.EventHandlerType == typeof(Action<bool>))
                {
                    _handler = (Action<bool>)SetLightsOut;
                    _event.AddEventHandler(null, _handler);
                }
            }
            catch (Exception e) { Debug.LogWarning("[CarParkLights] no LightsOutChanged hook: " + e.Message); }
        }

        void OnDisable()
        {
            if (_event != null && _handler != null) _event.RemoveEventHandler(null, _handler);
            _event = null; _handler = null;
            if (_current == this) { _current = null; LightsOut = false; }
        }

        void Update()
        {
            if (blackoutVolume == null) return;
            float target = LightsOut ? 1f : 0f;
            float rate = 1f / Mathf.Max(0.01f, LightsOut ? fadeIn : fadeOut);
            _w = Mathf.MoveTowards(_w, target, rate * Time.deltaTime);
            float w = _w;
            if (_stutter > 0f)
            {
                _stutter -= Time.deltaTime;
                // the supply browns out a couple of times before it dies (or before it comes back)
                if (Mathf.Repeat(Time.time * 11f, 1f) < 0.45f) w = LightsOut ? 0.2f : 0.85f;
            }
            blackoutVolume.weight = w;
        }
    }
}
