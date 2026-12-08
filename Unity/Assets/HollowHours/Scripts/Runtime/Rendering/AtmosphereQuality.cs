using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Rendering
{
    /// <summary>
    /// On the RainFX root of an environment scene: scales rain / splash / drip / mist emission with the
    /// quality preset and hides expensive transparent extras (mist, light cones) on Low.
    /// Base emission rates are captured from the particle systems on first enable.
    /// </summary>
    public class AtmosphereQuality : MonoBehaviour
    {
        [Tooltip("Particle systems whose emission rate scales with quality.")]
        public ParticleSystem[] scaled;
        [Tooltip("Objects (mist, light-cone meshes) disabled on Low quality.")]
        public GameObject[] hiddenOnLow;
        float[] baseRates;
        int[] baseMax;

        void OnEnable()
        {
            if (baseRates == null && scaled != null)
            {
                baseRates = new float[scaled.Length];
                baseMax = new int[scaled.Length];
                for (int i = 0; i < scaled.Length; i++)
                {
                    if (scaled[i] == null) continue;
                    baseRates[i] = scaled[i].emission.rateOverTimeMultiplier;
                    baseMax[i] = scaled[i].main.maxParticles;
                }
            }
            QualityApplier.Applied += Apply;
            Apply(QualityApplier.Current);
        }

        void OnDisable() => QualityApplier.Applied -= Apply;

        void Apply(QualityPreset q)
        {
            float k = QualityApplier.FxScale(q);
            if (scaled != null)
                for (int i = 0; i < scaled.Length; i++)
                {
                    if (scaled[i] == null) continue;
                    var em = scaled[i].emission; em.rateOverTimeMultiplier = baseRates[i] * k;
                    var main = scaled[i].main; main.maxParticles = Mathf.Max(8, Mathf.RoundToInt(baseMax[i] * k));
                }
            if (hiddenOnLow != null)
                foreach (var go in hiddenOnLow)
                    if (go != null) go.SetActive(q != QualityPreset.Low);
        }
    }
}
