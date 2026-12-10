// Hollow Hours — per-bus volumes (owner: audio). Master volume stays in HollowHours.Core.GameSettings.MasterVolume.
using System;
using UnityEngine;

namespace HollowHours.Audio
{
    /// <summary>Bus volumes 0..1 stored in PlayerPrefs ("hh.vol.music" …). A settings menu may bind sliders to these;
    /// AudioDirector applies them to the mixer (Changed).</summary>
    public static class AudioPrefs
    {
        public static event Action Changed;
        static readonly float[] _v = new float[6];
        static readonly bool[] _loaded = new bool[6];
        static readonly string[] Keys = { null, "hh.vol.music", "hh.vol.sfx", "hh.vol.amb", "hh.vol.voice", "hh.vol.ui" };

        public static float Get(AudioBus bus)
        {
            int i = (int)bus;
            if (i <= 0 || i >= Keys.Length) return 1f;
            if (!_loaded[i]) { _v[i] = PlayerPrefs.GetFloat(Keys[i], 1f); _loaded[i] = true; }
            return _v[i];
        }

        public static void Set(AudioBus bus, float value)
        {
            int i = (int)bus;
            if (i <= 0 || i >= Keys.Length) return;
            _v[i] = Mathf.Clamp01(value); _loaded[i] = true;
            PlayerPrefs.SetFloat(Keys[i], _v[i]);
            Changed?.Invoke();
        }

        public static float Music { get => Get(AudioBus.Music); set => Set(AudioBus.Music, value); }
        public static float Sfx { get => Get(AudioBus.SFX); set => Set(AudioBus.SFX, value); }
        public static float Ambience { get => Get(AudioBus.Ambience); set => Set(AudioBus.Ambience, value); }
        public static float Voice { get => Get(AudioBus.Voice); set => Set(AudioBus.Voice, value); }
        public static float UI { get => Get(AudioBus.UI); set => Set(AudioBus.UI, value); }

        /// <summary>Linear 0..1 → mixer dB (−80 at 0).</summary>
        public static float ToDb(float v) => v <= 0.0001f ? -80f : Mathf.Max(-80f, 20f * Mathf.Log10(v));
    }
}
