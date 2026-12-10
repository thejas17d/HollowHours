using System.Collections.Generic;
using UnityEngine;

namespace HollowHours.AI
{
    /// <summary>
    /// Tiny synthesized placeholder sounds (hunter steps/tells, car alarm, impacts) so the AI's audio tells exist before
    /// the audio owner's assets do. Everything is generated once, mono 22 kHz, a few KB each. Hook the static Cue events
    /// (HunterAI.Cue, CarParkTrial.AlarmChanged) to replace them.
    /// </summary>
    public static class ProceduralSfx
    {
        const int Rate = 22050;
        static readonly Dictionary<string, AudioClip> _cache = new Dictionary<string, AudioClip>();

        public static AudioClip Get(string id)
        {
            if (_cache.TryGetValue(id, out var c) && c != null) return c;
            // authored clips from the audio owner (Resources/Audio/CarPark/<id>) win; the synth is the fallback
            c = Resources.Load<AudioClip>("Audio/CarPark/" + id);
            if (c == null) c = Make(id);
            _cache[id] = c;
            return c;
        }

        static AudioClip Make(string id)
        {
            switch (id)
            {
                case "step": return Build(id, 0.18f, (t, r) => Mathf.Sin(2 * Mathf.PI * 58f * t) * Env(t, 0.005f, 0.16f) * 0.9f + Noise(r) * Env(t, 0.002f, 0.05f) * 0.25f);
                case "scrape": return Build(id, 0.9f, (t, r) => (Noise(r) * 0.5f + Mathf.Sin(2 * Mathf.PI * (820f + 90f * Mathf.Sin(t * 9f)) * t) * 0.35f) * Env(t, 0.06f, 0.8f) * 0.7f);
                case "lockon": return Build(id, 0.7f, (t, r) => (Mathf.Sin(2 * Mathf.PI * 1240f * t) * 0.4f + Mathf.Sin(2 * Mathf.PI * 1310f * t) * 0.3f + Noise(r) * 0.15f) * Env(t, 0.005f, 0.65f));
                case "roar": return Build(id, 1.1f, (t, r) => (Noise(r) * 0.6f + Mathf.Sin(2 * Mathf.PI * 70f * t) * 0.5f) * Env(t, 0.12f, 0.95f) * 0.8f);
                case "swing": return Build(id, 0.45f, (t, r) => Noise(r) * Env(t, 0.18f, 0.25f) * 0.7f);
                case "hit": return Build(id, 0.35f, (t, r) => (Mathf.Sin(2 * Mathf.PI * 95f * t) + Noise(r) * 0.6f) * Env(t, 0.002f, 0.3f) * 0.9f);
                case "impact": return Build(id, 0.3f, (t, r) => (Mathf.Sin(2 * Mathf.PI * 1900f * t) * 0.5f + Noise(r) * 0.5f) * Env(t, 0.001f, 0.25f) * 0.8f);
                case "glass": return Build(id, 0.5f, (t, r) => (Noise(r) * 0.7f + Mathf.Sin(2 * Mathf.PI * 3100f * t) * 0.3f) * Env(t, 0.001f, 0.45f));
                case "alarm": // two-tone siren, loops seamlessly (0.8 s)
                    return Build(id, 0.8f, (t, r) => Square(t < 0.4f ? 760f : 980f, t) * 0.45f, loop: true);
                case "shutter": return Build(id, 2f, (t, r) => (Noise(r) * 0.35f + Square(42f, t) * 0.3f) * 0.8f, loop: true);
                case "chime": return Build(id, 1.2f, (t, r) => (Mathf.Sin(2 * Mathf.PI * 660f * t) * Env(t, 0.01f, 0.55f) + Mathf.Sin(2 * Mathf.PI * 523f * Mathf.Max(0, t - 0.5f)) * (t > 0.5f ? Env(t - 0.5f, 0.01f, 0.65f) : 0f)) * 0.4f);
                default: return Build(id, 0.1f, (t, r) => 0f);
            }
        }

        static float Env(float t, float attack, float decay) => t < attack ? t / attack : Mathf.Exp(-(t - attack) / Mathf.Max(0.01f, decay * 0.35f));
        static float Noise(System.Random r) => (float)(r.NextDouble() * 2.0 - 1.0);
        static float Square(float f, float t) => Mathf.Sin(2 * Mathf.PI * f * t) >= 0 ? 1f : -1f;

        static AudioClip Build(string id, float seconds, System.Func<float, System.Random, float> f, bool loop = false)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            var rnd = new System.Random(id.GetHashCode());
            float lp = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate;
                float s = f(t, rnd);
                lp = Mathf.Lerp(lp, s, 0.55f); // soften the synth edge
                data[i] = Mathf.Clamp(lp, -1f, 1f);
            }
            if (!loop)
                for (int i = 0; i < Mathf.Min(64, n); i++) data[n - 1 - i] *= i / 64f;
            var clip = AudioClip.Create("hh_sfx_" + id, n, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>A 3D one-shot at a point (pooled-free: a short-lived GameObject).</summary>
        public static void PlayAt(string id, Vector3 pos, float volume = 1f, float maxDistance = 30f)
        {
            if (Application.isBatchMode) return;
            var go = new GameObject("sfx_" + id);
            go.transform.position = pos;
            var a = go.AddComponent<AudioSource>();
            Setup3D(a, maxDistance);
            a.volume = volume;
            a.clip = Get(id);
            a.Play();
            Object.Destroy(go, a.clip.length + 0.1f);
        }

        public static void Setup3D(AudioSource a, float maxDistance)
        {
            a.spatialBlend = 1f;
            a.rolloffMode = AudioRolloffMode.Linear;
            a.minDistance = 1.5f;
            a.maxDistance = maxDistance;
            a.dopplerLevel = 0f;
            a.playOnAwake = false;
        }
    }
}
