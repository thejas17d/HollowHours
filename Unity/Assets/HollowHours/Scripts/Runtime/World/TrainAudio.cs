using UnityEngine;

namespace HollowHours.World
{
    /// <summary>
    /// Train sound: loops (rail rumble, wind, rain on the roof, traction motor whine, brake squeal) driven by
    /// TrainWorld.SpeedKmh / RainAmount, rail-joint clatter scheduled sample-accurately with PlayScheduled
    /// (rate follows the speed: one joint every jointSpacing metres, 4 axle hits per joint),
    /// and one-shot events (chime, klaxon, release, sparks, brake, crash, stop). All clips are synthesised
    /// offline by tools/blender/train_audio.py (original, CC0).
    /// </summary>
    public class TrainAudio : MonoBehaviour
    {
        [Header("Loops")]
        public AudioClip rumble, wind, rainRoof, motor, brakeLoop, tunnelRoar;
        [Header("One-shots")]
        public AudioClip[] joints;
        public AudioClip chime, klaxon, release, sparks, sparksBuild, crash, stop;
        [Header("Mix")]
        [Range(0, 1)] public float master = 0.9f;
        public float jointSpacing = 25f;
        public float bogieSpacing = 13.8f, axleSpacing = 2.1f;

        AudioSource _rumble, _wind, _rain, _motor, _brake, _tunnel, _oneShot;
        AudioSource[] _jointSrc;
        int _jointIdx;
        double _nextJointDsp;
        float _brakeVol, _crashMute = 1f;
        bool _braking, _crashed;
        TrainWorld _tw;

        AudioSource Loop(AudioClip c, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var s = go.AddComponent<AudioSource>();
            s.clip = c; s.loop = true; s.playOnAwake = false; s.spatialBlend = 0f; s.volume = 0f;
            s.dopplerLevel = 0f;
            if (c != null) { s.time = Random.Range(0f, c.length * 0.9f); s.Play(); }
            return s;
        }

        void Start()
        {
            _tw = GetComponentInParent<TrainWorld>() ?? TrainWorld.Instance;
            _rumble = Loop(rumble, "Rumble"); _wind = Loop(wind, "Wind"); _rain = Loop(rainRoof, "RainRoof");
            _motor = Loop(motor, "Motor"); _brake = Loop(brakeLoop, "Brake"); _tunnel = Loop(tunnelRoar, "TunnelRoar");
            _oneShot = gameObject.AddComponent<AudioSource>();
            _oneShot.playOnAwake = false; _oneShot.spatialBlend = 0f;
            _jointSrc = new AudioSource[6];
            for (int i = 0; i < _jointSrc.Length; i++)
            {
                var s = new GameObject("Joint" + i).AddComponent<AudioSource>();
                s.transform.SetParent(transform, false); s.playOnAwake = false; s.spatialBlend = 0f;
                _jointSrc[i] = s;
            }
            _nextJointDsp = AudioSettings.dspTime + 0.5;
        }

        void Update()
        {
            if (_tw == null) _tw = TrainWorld.Instance;
            float kmh = _tw != null ? _tw.SpeedKmh : 0f;
            float s01 = Mathf.Clamp01(kmh / 125f);
            float rain = _tw != null ? _tw.RainAmount : 1f;
            float tunnel = 1f - rain;
            float dt = Time.deltaTime;
            if (_crashed) _crashMute = Mathf.MoveTowards(_crashMute, 0f, dt * 2.5f);
            float m = master * _crashMute;

            Set(_rumble, m * Mathf.Clamp01(s01 * 1.6f) * (0.55f + 0.35f * tunnel), 0.55f + 0.6f * s01);
            Set(_tunnel, m * s01 * s01 * tunnel * 0.7f, 0.7f + 0.4f * s01);
            Set(_wind, m * s01 * s01 * (0.35f + 0.25f * rain), 0.8f + 0.3f * s01);
            Set(_rain, m * rain * 0.45f, 1f);
            // VVVF-ish whine: strongest while accelerating/braking at lower speeds, steady hum at speed
            Set(_motor, m * (0.08f + 0.22f * Mathf.Clamp01(1.2f - s01) * s01 * 3f), 0.35f + 0.95f * s01);
            _brakeVol = Mathf.MoveTowards(_brakeVol, _braking && kmh > 2f ? 1f : 0f, dt * (_braking ? 1.5f : 3f));
            Set(_brake, m * _brakeVol * Mathf.Clamp01(0.4f + (1f - s01)) * 0.8f, 0.85f + 0.4f * (1f - s01));
            if (_braking && kmh < 0.5f) _braking = false;

            ScheduleJoints(kmh, m);
        }

        static void Set(AudioSource s, float vol, float pitch)
        {
            if (s == null || s.clip == null) return;
            s.volume = vol;
            s.pitch = Mathf.Max(0.05f, pitch);
        }

        void ScheduleJoints(float kmh, float m)
        {
            if (joints == null || joints.Length == 0) return;
            double now = AudioSettings.dspTime;
            float v = kmh / 3.6f;
            if (v < 0.8f) { _nextJointDsp = now + 0.3; return; }
            if (_nextJointDsp < now) _nextJointDsp = now + 0.05;
            // schedule up to 0.4 s ahead
            while (_nextJointDsp < now + 0.4)
            {
                double t0 = _nextJointDsp;
                float a = axleSpacing / v, b = bogieSpacing / v;
                float vol = m * Mathf.Clamp01(0.35f + kmh / 140f) * 0.85f;
                Hit(t0, vol * 0.8f);
                Hit(t0 + a, vol);
                Hit(t0 + b, vol * 0.55f);
                Hit(t0 + b + a, vol * 0.65f);
                _nextJointDsp += jointSpacing / v * Random.Range(0.97f, 1.03f);
                if (kmh > 30f && Random.value < 0.35f) TrainWorld.Shake(0.05f * kmh / 125f, 0.18f);
            }
        }

        void Hit(double at, float vol)
        {
            var s = _jointSrc[_jointIdx]; _jointIdx = (_jointIdx + 1) % _jointSrc.Length;
            s.clip = joints[Random.Range(0, joints.Length)];
            s.volume = vol; s.pitch = Random.Range(0.92f, 1.08f);
            s.PlayScheduled(at);
        }

        /// <summary>Called by TrainWorld.PlayEvent.</summary>
        public void Play(string id, int car, Vector3 at)
        {
            switch (id)
            {
                case "chime": Shot(chime, 0.9f); break;
                case "klaxon": At(klaxon, at, 1f, 0.35f); break;
                case "release": At(release, at, 1f, 0.5f); break;
                case "sparks":
                    if (sparksBuild != null) At(sparksBuild, at, 0.8f, 0.8f);
                    At(sparks, at, 1f, 0.8f, 0.45f);
                    break;
                case "brake": _braking = true; break;
                case "stop": _braking = false; Shot(stop, 0.9f); break;
                case "crash": Shot(crash, 1f); _crashed = true; break;
            }
        }

        void Shot(AudioClip c, float vol) { if (c != null) _oneShot.PlayOneShot(c, vol * master); }

        void At(AudioClip c, Vector3 pos, float vol, float spatial, float delay = 0f)
        {
            if (c == null) return;
            var go = new GameObject("sfx_" + c.name);
            go.transform.position = pos;
            var s = go.AddComponent<AudioSource>();
            s.clip = c; s.volume = vol * master; s.spatialBlend = spatial; s.minDistance = 3f; s.maxDistance = 60f;
            s.rolloffMode = AudioRolloffMode.Linear; s.dopplerLevel = 0f;
            if (delay > 0f) s.PlayDelayed(delay); else s.Play();
            Destroy(go, c.length + delay + 0.2f);
        }

        /// <summary>Restart after a retry (trial resets to Wake).</summary>
        public void ResetState() { _crashed = false; _crashMute = 1f; _braking = false; }
    }
}
