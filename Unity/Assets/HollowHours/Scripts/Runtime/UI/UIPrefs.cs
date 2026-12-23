// Hollow Hours — the ux owner's settings (PlayerPrefs "hh.ui.*"): text size, subtitles, touch control size / opacity /
// layout, haptics, colour assist, screen shake. Camera, sensitivity, invert, quality and master volume stay in
// HollowHours.Core.GameSettings; per-bus volumes in HollowHours.Audio.AudioPrefs. Any system may read these.
using System;
using UnityEngine;

namespace HollowHours.UI
{
    public static class UIPrefs
    {
        public static event Action Changed;

        // ---------------------------------------------------------------- text
        /// <summary>0 small, 1 standard, 2 large, 3 largest.</summary>
        public static int TextSize { get => GetI("hh.ui.text", 1); set => SetI("hh.ui.text", Mathf.Clamp(value, 0, 3)); }
        public static float TextScale => TextSize switch { 0 => 0.9f, 2 => 1.15f, 3 => 1.3f, _ => 1f };

        /// <summary>0 small, 1 standard, 2 large.</summary>
        public static int SubtitleSize { get => GetI("hh.ui.subsize", 1); set => SetI("hh.ui.subsize", Mathf.Clamp(value, 0, 2)); }
        public static float SubtitleScale => SubtitleSize switch { 0 => 0.85f, 2 => 1.25f, _ => 1f };
        /// <summary>Dark band behind subtitles (readability over bright neon).</summary>
        public static bool SubtitleBackdrop { get => GetI("hh.ui.subbg", 1) == 1; set => SetI("hh.ui.subbg", value ? 1 : 0); }

        // ---------------------------------------------------------------- touch controls
        /// <summary>Touch control size, 0.8 .. 1.3.</summary>
        public static float ControlScale { get => GetF("hh.ui.ctlscale", 1f); set => SetF("hh.ui.ctlscale", Mathf.Clamp(value, 0.8f, 1.3f)); }
        /// <summary>Opacity of the touch controls at rest, 0.12 .. 0.6.</summary>
        public static float ControlOpacity { get => GetF("hh.ui.ctlalpha", 0.4f); set => SetF("hh.ui.ctlalpha", Mathf.Clamp(value, 0.12f, 0.6f)); }

        /// <summary>Touch look acceleration (writes InputHub.touchLookAccel), 0 .. 1. Default 0.35 = InputHub's own default.</summary>
        public static float LookAccel { get => GetF("hh.ui.lookaccel", 0.35f); set => SetF("hh.ui.lookaccel", Mathf.Clamp01(value)); }
        /// <summary>Push the saved look acceleration into a rig's InputHub. Only once the player has set it: an untouched
        /// setting leaves the hub's own value alone (tests tune it directly).</summary>
        public static void ApplyLookAccel(HollowHours.Player.InputHub hub)
        {
            if (hub != null && PlayerPrefs.HasKey("hh.ui.lookaccel")) hub.touchLookAccel = LookAccel;
        }

        /// <summary>A button's position offset (reference pixels, from its default place) and size multiplier.</summary>
        public static Vector3 GetButton(int id) => new Vector3(GetF($"hh.ui.btn{id}.x", 0f), GetF($"hh.ui.btn{id}.y", 0f), GetF($"hh.ui.btn{id}.s", 1f));
        public static void SetButton(int id, Vector2 offset, float scale)
        {
            Put($"hh.ui.btn{id}.x", offset.x); Put($"hh.ui.btn{id}.y", offset.y); Put($"hh.ui.btn{id}.s", Mathf.Clamp(scale, 0.7f, 1.5f));
            Raise();
        }
        public static void ResetLayout()
        {
            for (int i = 0; i < 12; i++)
                foreach (var a in new[] { "x", "y", "s" }) { var k = $"hh.ui.btn{i}.{a}"; PlayerPrefs.DeleteKey(k); _f.Remove(k); }
            Raise();
        }
        /// <summary>Layout slot used for the joystick's resting place in GetButton/SetButton.</summary>
        public const int JoystickSlot = 10;

        // ---------------------------------------------------------------- feedback
        public static bool Haptics { get => GetI("hh.ui.haptics", 1) == 1; set => SetI("hh.ui.haptics", value ? 1 : 0); }
        /// <summary>Camera shake strength 0..1 (CameraRig may read it; 1 = as authored).</summary>
        public static float ScreenShake { get => GetF("hh.ui.shake", 1f); set => SetF("hh.ui.shake", Mathf.Clamp01(value)); }

        // ---------------------------------------------------------------- colour
        /// <summary>Colour assist: danger / Grace use a brighter vermilion that stays distinct for red-weak vision,
        /// and danger cues always add a shape or text (never colour alone).</summary>
        public static bool ColourAssist { get => GetI("hh.ui.cvd", 0) == 1; set => SetI("hh.ui.cvd", value ? 1 : 0); }

        public static void Save() => PlayerPrefs.Save();

        // ---------------------------------------------------------------- storage (cached)
        static readonly System.Collections.Generic.Dictionary<string, float> _f = new System.Collections.Generic.Dictionary<string, float>();
        static readonly System.Collections.Generic.Dictionary<string, int> _i = new System.Collections.Generic.Dictionary<string, int>();
        static float GetF(string k, float d) { if (!_f.TryGetValue(k, out var v)) _f[k] = v = PlayerPrefs.GetFloat(k, d); return v; }
        static int GetI(string k, int d) { if (!_i.TryGetValue(k, out var v)) _i[k] = v = PlayerPrefs.GetInt(k, d); return v; }
        static void SetF(string k, float v) { if (_f.TryGetValue(k, out var o) && Mathf.Approximately(o, v)) return; _f[k] = v; PlayerPrefs.SetFloat(k, v); Raise(); }
        static void SetI(string k, int v) { if (_i.TryGetValue(k, out var o) && o == v) return; _i[k] = v; PlayerPrefs.SetInt(k, v); Raise(); }
        static void Put(string k, float v) { _f[k] = v; PlayerPrefs.SetFloat(k, v); }
        static void Raise() => Changed?.Invoke();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _f.Clear(); _i.Clear(); Changed = null; }
    }
}
