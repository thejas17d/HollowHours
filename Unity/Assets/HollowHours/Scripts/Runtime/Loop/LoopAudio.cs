using UnityEngine;

namespace HollowHours.Loop
{
    /// <summary>
    /// Placeholder sounds for the loop, synthesised at first use (no asset dependency). The audio owner can replace any of them by
    /// dropping a clip into Resources/Audio/Loop/&lt;name&gt; (lantern_lit, dawn, redlight_drone, redlight_death, vote).
    /// </summary>
    public static class LoopAudio
    {
        const int Rate = 44100;
        static AudioClip _lit, _dawn, _drone, _death, _vote;

        static AudioClip Load(string name) => Resources.Load<AudioClip>("Audio/Loop/" + name);

        /// <summary>A paper lantern catching: soft "fwump" + a small wind chime.</summary>
        public static void LanternLit(Vector3 at)
        {
            _lit ??= Load("lantern_lit") ?? Synth("lantern_lit", 1.6f, (t, i) =>
            {
                float env = Mathf.Exp(-t * 3.2f);
                float noise = (Hash(i) * 2f - 1f) * Mathf.Exp(-t * 14f) * 0.35f;
                float chime = (Mathf.Sin(2 * Mathf.PI * 1318.5f * t) + 0.6f * Mathf.Sin(2 * Mathf.PI * 1975.5f * t)) * Mathf.Exp(-t * 2.4f) * 0.12f;
                float body = Mathf.Sin(2 * Mathf.PI * 110f * t) * env * 0.25f;
                return noise + chime + body;
            });
            AudioSource.PlayClipAtPoint(_lit, at, 0.7f);
        }

        /// <summary>Dawn: a low, open fifth swelling in and out (non-spatial).</summary>
        public static void Dawn()
        {
            _dawn ??= Load("dawn") ?? Synth("dawn", 4.5f, (t, i) =>
            {
                float env = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / 4.5f));
                return (Mathf.Sin(2 * Mathf.PI * 130.8f * t) + 0.7f * Mathf.Sin(2 * Mathf.PI * 196f * t) + 0.35f * Mathf.Sin(2 * Mathf.PI * 261.6f * t)) * env * 0.12f;
            });
            Play2D(_dawn, 0.8f);
        }

        /// <summary>The red light: a looping sub drone with a heartbeat (play on a source attached to the doomed player).</summary>
        public static AudioClip RedLightDrone => _drone ??= Load("redlight_drone") ?? Synth("redlight_drone", 2f, (t, i) =>
        {
            float drone = Mathf.Sin(2 * Mathf.PI * 55f * t) * 0.3f + Mathf.Sin(2 * Mathf.PI * 82.4f * t + Mathf.Sin(t * 3f)) * 0.12f;
            float beat = 0f;
            foreach (var b in new[] { 0f, 0.28f, 1f, 1.28f })
            {
                float dt = t - b;
                if (dt >= 0f && dt < 0.25f) beat += Mathf.Sin(2 * Mathf.PI * 48f * dt) * Mathf.Exp(-dt * 18f) * (b % 1f == 0f ? 0.9f : 0.6f);
            }
            return drone + beat;
        });

        /// <summary>The moment of death under the red light: a crack and a falling tone.</summary>
        public static void RedLightDeath(Vector3 at)
        {
            _death ??= Load("redlight_death") ?? Synth("redlight_death", 3f, (t, i) =>
            {
                float crack = (Hash(i) * 2f - 1f) * Mathf.Exp(-t * 9f) * 0.6f;
                float f = Mathf.Lerp(220f, 40f, Mathf.Clamp01(t / 2.5f));
                return crack + Mathf.Sin(2 * Mathf.PI * f * t) * Mathf.Exp(-t * 1.1f) * 0.35f;
            });
            AudioSource.PlayClipAtPoint(_death, at, 1f);
            Play2D(_death, 0.35f);
        }

        /// <summary>UI: a vote was cast.</summary>
        public static void Vote()
        {
            _vote ??= Load("vote") ?? Synth("vote", 0.5f, (t, i) => Mathf.Sin(2 * Mathf.PI * 880f * t) * Mathf.Exp(-t * 9f) * 0.2f);
            Play2D(_vote, 0.6f);
        }

        static AudioSource _src;
        static void Play2D(AudioClip c, float vol)
        {
            if (c == null) return;
            if (_src == null)
            {
                var go = new GameObject("LoopAudio2D");
                Object.DontDestroyOnLoad(go);
                _src = go.AddComponent<AudioSource>();
                _src.spatialBlend = 0f; _src.playOnAwake = false;
            }
            _src.PlayOneShot(c, vol);
        }

        static float Hash(int i) { uint x = (uint)i * 2654435761u; x ^= x >> 13; x *= 1274126177u; return (x & 0xFFFFFF) / 16777216f; }

        static AudioClip Synth(string name, float seconds, System.Func<float, int, float> f)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            for (int i = 0; i < n; i++) data[i] = Mathf.Clamp(f(i / (float)Rate, i), -1f, 1f);
            var c = AudioClip.Create(name, n, 1, Rate, false);
            c.SetData(data, 0);
            return c;
        }
    }
}
