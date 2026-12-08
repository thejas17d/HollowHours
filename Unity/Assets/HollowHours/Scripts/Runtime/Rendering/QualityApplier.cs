using System;
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Rendering
{
    /// <summary>
    /// Applies HollowHours.Core.GameSettings.Quality at runtime: switches the Unity quality level
    /// ("Low" / "Medium" / "High", each with its own URP asset, built by CityTestBuilder.ConfigureURP)
    /// and sets shader globals (_HH_LowDetail turns off animated ripples/drips in HollowHours/WetLit).
    /// Self-bootstrapping: no scene object needed. Re-applies whenever GameSettings.Changed fires.
    /// </summary>
    public static class QualityApplier
    {
        public static QualityPreset Current { get; private set; } = QualityPreset.High;
        /// Raised after a preset was applied (AtmosphereQuality listens to scale particle counts).
        public static event Action<QualityPreset> Applied;
        static bool applied;

        static readonly string[] LevelNames = { "Low", "Medium", "High" };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Init()
        {
            applied = false;
            GameSettings.Changed -= OnChanged;
            GameSettings.Changed += OnChanged;
            Apply(GameSettings.Quality);
        }

        static void OnChanged() => Apply(GameSettings.Quality);

        public static void Apply(QualityPreset q)
        {
            if (applied && q == Current) return;
            applied = true;
            Current = q;
            int idx = Array.IndexOf(QualitySettings.names, LevelNames[(int)q]);
            if (idx >= 0 && QualitySettings.GetQualityLevel() != idx) QualitySettings.SetQualityLevel(idx, true);
            Shader.SetGlobalFloat("_HH_LowDetail", q == QualityPreset.Low ? 1f : 0f);
            Applied?.Invoke(q);
        }

        /// Particle / FX budget multiplier for a preset.
        public static float FxScale(QualityPreset q) => q == QualityPreset.High ? 1f : q == QualityPreset.Medium ? 0.7f : 0.45f;
    }
}
