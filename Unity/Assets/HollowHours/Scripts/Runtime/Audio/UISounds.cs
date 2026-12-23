// Hollow Hours — quiet UI sounds (owner: audio). Hooks every uGUI Button / Toggle / Slider / TMP_Dropdown at runtime
// (AddListener only — no prefab or menu code is edited) plus the pause menu open/close event.
// The sound comes from the object's name + label (back / confirm / tap), or from a tag in the GameObject name:
// [snd:confirm] [snd:back] [snd:tap] [snd:none] (also snd_none). UISound.Play(kind) is the explicit API.
using System.Collections.Generic;
using HollowHours.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.Audio
{
    public enum UISoundKind { Tap, Confirm, Back, Open, Close, Toggle, Tick, Error, Reveal, Seal, HoldDone }

    /// <summary>Explicit UI sounds for other owners (static, null-safe).</summary>
    public static class UISound
    {
        static readonly string[] Banks = { "ui_tap", "ui_confirm", "ui_back", "ui_open", "ui_close", "ui_toggle", "ui_slider", "ui_error", "ui_reveal", "ui_seal", "ui_hold_done" };

        public static void Play(UISoundKind kind, float volume = 1f, float pitch = 1f)
        {
            string id = Banks[(int)kind];
            if (!AudioDirector.Exists(id)) id = kind == UISoundKind.Error ? "ui_back" : kind == UISoundKind.Reveal || kind == UISoundKind.Seal ? "ui_confirm" : "ui_tap";
            UISounds.MarkClick();
            AudioDirector.Play2D(id, volume, 0f, pitch);
        }

        /// <summary>The bank id for a kind (e.g. to preview it).</summary>
        public static string BankOf(UISoundKind kind) => Banks[(int)kind];
    }

    public class UISounds
    {
        static readonly string[] BackWords = { "back", "close", "resume", "cancel", "return", "戻る", "閉じる", "とじる", "再開", "キャンセル" };
        static readonly string[] ConfirmWords = { "start", "host", "join", "confirm", "ok", "play", "ready", "leave", "retry", "continue", "create", "begin", "開始", "参加", "決定", "退出", "再挑戦", "はじめる", "始める", "進む" };

        readonly AudioDirector _d;
        readonly HashSet<Selectable> _hooked = new HashSet<Selectable>();
        float _scan, _lastSlider = -10f;
        static float _lastClick = -10f;

        public UISounds(AudioDirector d)
        {
            _d = d;
            PauseMenuEvents.MenuToggled += OnMenu;
        }

        public void Dispose() => PauseMenuEvents.MenuToggled -= OnMenu;

        internal static void MarkClick() => _lastClick = Time.unscaledTime;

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
                string tag = Tag(sel.name);
                if (tag == "none") continue;
                switch (sel)
                {
                    case Button b:
                        string id = tag != null ? "ui_" + tag : Classify(b);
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

        /// <summary>"[snd:confirm]" / "snd_none" style tags in a GameObject name.</summary>
        static string Tag(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            int i = name.IndexOf("snd:", System.StringComparison.OrdinalIgnoreCase);
            if (i < 0) i = name.IndexOf("snd_", System.StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            int j = i + 4, k = j;
            while (k < name.Length && char.IsLetter(name[k])) k++;
            string t = name.Substring(j, k - j).ToLowerInvariant();
            switch (t) { case "confirm": case "back": case "tap": case "none": case "open": case "close": case "error": case "reveal": case "seal": case "toggle": return t; }
            return null;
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
            if (!AudioDirector.Exists(id)) id = "ui_tap";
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
