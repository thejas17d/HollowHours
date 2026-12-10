using UnityEngine;

namespace HollowHours.CarParkFX
{
    /// <summary>
    /// A failing fluorescent / sodium fixture in the car park (built by CarParkBuilder; owner: carpark-art).
    /// Toggles a realtime point light and the lit-tube mesh together: long steady spells broken by stutter bursts,
    /// or (mostlyOff) a dead tube that sputters now and then. A small baked residual light keeps the spot readable
    /// on Low quality where per-pixel additional lights are off. Honours the lights-out variant via CarParkLights.
    /// </summary>
    public class LampFlicker : MonoBehaviour
    {
        public Light lamp;
        public Renderer tube;
        public float intensity = 2.2f;
        public int seed = 1;
        [Tooltip("Dead tube that sputters instead of a live tube that stutters.")]
        public bool mostlyOff;

        System.Random _rng;
        float _next, _burstEnd;
        bool _on, _shown = true, _inBurst;

        void OnEnable()
        {
            _rng = new System.Random(seed * 7919 + 17);
            _on = !mostlyOff;
            _next = Time.time + Range(0.3f, 3f);
            Apply(_on);
        }

        float Range(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

        void Update()
        {
            if (CarParkLights.LightsOut) { Apply(false); return; }
            float t = Time.time;
            if (t < _next) { Apply(_on); return; }
            if (_inBurst)
            {
                if (t >= _burstEnd)
                {
                    _inBurst = false;
                    _on = !mostlyOff;
                    _next = t + (mostlyOff ? Range(2.5f, 9f) : Range(1.2f, 7f));
                }
                else
                {
                    _on = !_on;
                    // fluorescent starters: short off gaps, slightly longer on blips
                    _next = t + (_on ? Range(0.03f, 0.16f) : Range(0.02f, 0.09f));
                }
            }
            else
            {
                _inBurst = true;
                _burstEnd = t + (mostlyOff ? Range(0.15f, 0.6f) : Range(0.25f, 1.6f));
                _on = !_on;
                _next = t + Range(0.03f, 0.1f);
            }
            Apply(_on);
        }

        void Apply(bool on)
        {
            if (on == _shown) return;
            _shown = on;
            if (lamp != null) { lamp.enabled = on; lamp.intensity = intensity; }
            if (tube != null) tube.enabled = on;
        }
    }
}
