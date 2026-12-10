// Hollow Hours — quiet UI sounds (owner: audio). Hooks every uGUI Button / Toggle / Slider / TMP_Dropdown at runtime
// (AddListener only — no prefab or menu code is edited) plus the pause menu open/close event.
using System.Collections.Generic;
using HollowHours.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.Audio
{
    public class UISounds
    {
        static readonly string[] BackWords = { "back", "close", "resume", "cancel", "return", "戻る", "閉じる", "とじる", "再開" };
        static readonly string[] ConfirmWords = { "start", "host", "join", "confirm", "ok", "play", "ready", "leave", "retry", "continue", "create", "開始", "参加", "決定", "退出", "再挑戦" };

        readonly AudioDirector _d;
        readonly HashSet<Selectable> _hooked = new HashSet<Selectable>();
        float _scan, _lastClick = -10f, _lastSlider = -10f;

        public UISounds(AudioDirector d)
        {
            _d = d;
            PauseMenuEvents.MenuToggled += OnMenu;
        }

        public void Dispose() => PauseMenuEvents.MenuToggled -= OnMenu;

        void OnMenu(bool open)
        {
            _scan = 0.1f; // the menu may have just built new buttons
            if (Time.unscaledTime - _lastClick < 0.25f && !open) return; // its own Back/Resume click already sounded
            AudioDirector.Play2D(open ? "ui_open" : "ui_close", 0.8f);
        }

        public void Tick(float dt)
        {
            _scan -= dt;
            if (_scan > 0f) return;
            _scan = 1.5f;
            foreach (var sel in Object.FindObjectsByType<Selectable>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (sel == null || !_hooked.Add(sel)) continue;
                switch (sel)
                {
                    case Button b:
                        string id = Classify(b);
                        b.onClick.AddListener(() => Click(id));
                        break;
                    case Toggle t:
                        t.onValueChanged.AddListener(on => Click("ui_toggle", on ? 1.06f : 0.94f));
                        break;
                    case Slider s:
                        s.onValueChanged.AddListener(v => SliderTick(s, v));
                        break;
                    case TMP_Dropdown dd:
                        dd.onValueChanged.AddListener(_ => Click("ui_tap"));
                        break;
                }
            }
        }

        static string Classify(Button b)
        {
            string text = b.name;
            var label = b.GetComponentInChildren<TMP_Text>(true);
            if (label != null) text += " " + label.text;
            text = text.ToLowerInvariant();
            foreach (var w in BackWords) if (text.Contains(w)) return "ui_back";
            foreach (var w in ConfirmWords) if (text.Contains(w)) return "ui_confirm";
            return "ui_tap";
        }

        void Click(string id, float pitch = 1f)
        {
            _lastClick = Time.unscaledTime;
            AudioDirector.Play2D(id, 1f, 0f, pitch);
        }

        void SliderTick(Slider s, float v)
        {
            if (Time.unscaledTime - _lastSlider < 0.07f) return;
            _lastSlider = Time.unscaledTime;
            float t = Mathf.InverseLerp(s.minValue, s.maxValue, v);
            // the master volume slider changes AudioListener.volume, so the tick itself tells you the new level
            AudioDirector.Play2D("ui_slider", 0.8f, 0f, Mathf.Lerp(0.8f, 1.35f, t));
        }
    }
}
