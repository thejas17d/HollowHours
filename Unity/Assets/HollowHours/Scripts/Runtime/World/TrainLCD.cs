using TMPro;
using UnityEngine;

namespace HollowHours.World
{
    /// <summary>One door-top LCD: Japanese line, English line and a live speed readout on the header bar.
    /// The screen background (teal header, dark body) is part of the car mesh (atlas, emission follows power).</summary>
    public class TrainLCD : MonoBehaviour
    {
        public int car = 1;
        public TMP_Text jp, en, speed;
        public Color textColor = new Color(1f, 0.93f, 0.55f);
        public Color enColor = new Color(0.82f, 0.9f, 1f);
        public Color alarmColor = new Color(1f, 0.18f, 0.15f);
        bool _on = true, _alarm;
        int _shownSpeed = -1;
        string _jp, _en;

        public void SetText(string j, string e)
        {
            if (j == _jp && e == _en) return;
            _jp = j; _en = e;
            if (jp != null) jp.text = j;
            if (en != null) en.text = e;
        }

        public void SetPower(bool on, float kmh)
        {
            if (on != _on)
            {
                _on = on;
                if (jp != null) jp.enabled = on;
                if (en != null) en.enabled = on;
                if (speed != null) speed.enabled = on;
            }
            if (!on || speed == null) return;
            int k = Mathf.RoundToInt(kmh);
            if (k != _shownSpeed) { _shownSpeed = k; speed.text = k + " km/h"; }
        }

        public void SetAlarm(bool alarm)
        {
            if (!_on) return;
            bool blink = alarm && Mathf.Repeat(Time.time, 0.5f) < 0.3f;
            if (blink == _alarm && !alarm) return;
            _alarm = blink;
            if (jp != null) jp.color = alarm ? (blink ? alarmColor : textColor) : textColor;
            if (en != null) en.color = alarm ? (blink ? alarmColor : enColor) : enColor;
        }
    }
}
