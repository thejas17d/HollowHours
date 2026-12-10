using UnityEngine;

namespace HollowHours.CarParkFX
{
    /// <summary>
    /// On an alarm-capable car root (built by CarParkBuilder; owner: carpark-art). The trial logic calls
    /// <c>BroadcastMessage("SetAlarm", bool)</c> on the car; this blinks the car's emissive hazard/indicator lamps
    /// (the inactive "Hazard" child mesh) at the usual ~1.5 Hz while the alarm runs.
    /// </summary>
    public class CarAlarmLamps : MonoBehaviour
    {
        public GameObject hazard;
        public float period = 0.66f;
        bool _alarm;
        float _t;

        public bool IsOn => _alarm;

        public void SetAlarm(bool on)
        {
            _alarm = on;
            _t = 0f;
            if (hazard != null) hazard.SetActive(on);
            enabled = on;
        }

        void Awake()
        {
            if (hazard != null) hazard.SetActive(false);
            enabled = false;
        }

        void Update()
        {
            if (!_alarm || hazard == null) return;
            _t += Time.deltaTime;
            bool lit = Mathf.Repeat(_t, period) < period * 0.55f;
            if (hazard.activeSelf != lit) hazard.SetActive(lit);
        }
    }
}
