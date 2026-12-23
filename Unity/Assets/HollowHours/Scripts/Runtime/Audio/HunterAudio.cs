// Hollow Hours — the Car Park hunter's sound (owner: audio). AudioDirector adds this to every HunterAI at runtime and
// turns the AI's placeholder synth off (HunterAI.placeholderAudio, a public switch meant for this). It listens to the
// AI's public static Cue event (raised on every peer by RPC), its replicated State, and HunterVisuals.StrikeImpact.
//   steps      heavy boots on the floor under him (surface-aware: puddles at the open edges) + a gear/armour rattle layer
//   breathing  a looping breath behind the visor, close range only (you hear him before you see him round a pillar);
//              calm while patrolling, hard and fast once alert or chasing
//   creaks     vest / pad creaks now and then while he moves
//   cues       alert = pry-bar drag on concrete, lockon = torch click + sharp inhale, chase = a muffled bark through the
//              visor + bar scrape, swing = heavy whoosh, hit = blunt impact, lost/search = a long exhale
using HollowHours.AI;
using UnityEngine;

namespace HollowHours.Audio
{
    [DisallowMultipleComponent]
    public class HunterAudio : MonoBehaviour
    {
        /// <summary>Test hook (editor audio tests only): treat offline, unspawned hunters as active in this state.</summary>
        public static HunterState? ForceStateForTests;

        HunterAI _ai;
        HollowHours.Character.HunterVisuals _hv;
        AudioSource _breathCalm, _breathHard, _torchHum;
        float _calmVol, _hardVol, _creakT, _lastStep;
        Vector3 _lastPos;
        float _speed;

        void OnEnable()
        {
            _ai = GetComponent<HunterAI>();
            if (_ai == null) { enabled = false; return; }
            _ai.placeholderAudio = false;
            HunterAI.Cue += OnCue;
            _lastPos = transform.position;
        }

        void OnDisable()
        {
            HunterAI.Cue -= OnCue;
            if (_hv != null) _hv.StrikeImpact -= OnStrikeImpact;
            if (_ai != null) _ai.placeholderAudio = true;
            foreach (var s in new[] { _breathCalm, _breathHard, _torchHum }) if (s != null) s.Stop();
        }

        void OnDestroy()
        {
            foreach (var s in new[] { _breathCalm, _breathHard, _torchHum }) if (s != null) Destroy(s.gameObject);
        }

        Vector3 Head => transform.position + Vector3.up * 1.75f;

        AudioSource Loop(string bank, string name, float min, float max)
        {
            var d = AudioDirector.Instance;
            var clip = d != null && d.Library != null ? d.Library.Bank(bank)?.Pick() : null;
            if (clip == null) return null;
            var s = d.MakeSource(name, AudioBus.SFX, false, transform);
            s.transform.localPosition = Vector3.up * 1.75f;
            s.clip = clip; s.loop = true; s.volume = 0f; s.priority = 70;
            AudioDirector.Configure3D(s, min, max, 1f, 30f);
            s.time = Random.Range(0f, clip.length * 0.9f);
            s.Play();
            return s;
        }

        void LateUpdate()
        {
            var d = AudioDirector.Instance;
            if (d == null || d.Library == null || _ai == null) return;
            if (_hv == null)
            {
                _hv = GetComponentInChildren<HollowHours.Character.HunterVisuals>(true);
                if (_hv != null) _hv.StrikeImpact += OnStrikeImpact;
            }
            if (_breathCalm == null) _breathCalm = Loop("hunter_breath_calm_loop", "HunterBreathCalm", 1.2f, 9f);
            if (_breathHard == null) _breathHard = Loop("hunter_breath_hard_loop", "HunterBreathHard", 1.5f, 13f);
            if (_torchHum == null) _torchHum = Loop("emit_torch_loop", "HunterTorch", 0.6f, 4f);

            float dt = Mathf.Max(Time.deltaTime, 1e-4f);
            var p = transform.position;
            var v = (p - _lastPos) / dt; v.y = 0f; _lastPos = p;
            if (v.sqrMagnitude > 400f) v = Vector3.zero;
            _speed = Mathf.Lerp(_speed, v.magnitude, 1f - Mathf.Exp(-8f * dt));

            var st = ForceStateForTests ?? _ai.State;
            bool active = (ForceStateForTests.HasValue || _ai.Active) && st != HunterState.Dormant;
            bool hard = st == HunterState.Chase || st == HunterState.Strike || st == HunterState.LockOn;
            bool tense = hard || st == HunterState.Suspicious || st == HunterState.React || st == HunterState.Search;
            float calmT = active && !hard ? (tense ? 0.75f : 0.55f) : 0f;
            float hardT = active && hard ? 1f : 0f;
            _calmVol = Mathf.MoveTowards(_calmVol, calmT, dt * 0.6f);
            _hardVol = Mathf.MoveTowards(_hardVol, hardT, dt * (hardT > _hardVol ? 1.5f : 0.3f));
            float fb = d.FallbackGain(AudioBus.SFX);
            if (_breathCalm != null) { _breathCalm.volume = _calmVol * Vol(d, "hunter_breath_calm_loop") * fb; _breathCalm.pitch = tense ? 1.08f : 1f; }
            if (_breathHard != null) _breathHard.volume = _hardVol * Vol(d, "hunter_breath_hard_loop") * fb;
            if (_torchHum != null)
            {
                bool torch = _hv == null || _hv.TorchOn;
                _torchHum.volume = (active && torch ? 0.5f : 0f) * Vol(d, "emit_torch_loop") * fb;
            }

            // gear creaks while moving
            if (active && _speed > 0.5f)
            {
                _creakT -= dt * Mathf.Lerp(0.6f, 1.6f, Mathf.InverseLerp(0.5f, 5f, _speed));
                if (_creakT <= 0f)
                {
                    _creakT = Random.Range(2.2f, 5.5f);
                    AudioDirector.Play("hunter_creak", Head - Vector3.up * 0.5f, 0.55f, 1.2f, 14f);
                }
            }
        }

        static float Vol(AudioDirector d, string bank) { var b = d.Library.Bank(bank); return b != null ? b.volume : 1f; }

        /// <summary>Test hook: play a cue as if HunterAI.Cue had been raised for this hunter.</summary>
        public void CueForTests(string cue) => OnCue(_ai, cue);

        void OnCue(HunterAI who, string cue)
        {
            if (who != _ai) return;
            var d = AudioDirector.Instance;
            if (d == null || d.Library == null) return;
            var pos = transform.position;
            switch (cue)
            {
                case "step": Step(d, pos); break;
                case "alert": AudioDirector.Play("hunter_scrape", pos + transform.forward * 0.6f, 0.9f, 2f, 40f); break;
                case "search": AudioDirector.Play("hunter_exhale", Head, 0.8f, 1.5f, 14f); break;
                case "lost": AudioDirector.Play("hunter_exhale", Head, 0.9f, 1.5f, 16f); break;
                case "lockon":
                    AudioDirector.Play("hunter_lockon", Head, 1f, 2f, 30f);
                    break;
                case "chase":
                    AudioDirector.Play("hunter_bark", Head, 1f, 3f, 45f);
                    AudioDirector.Play("hunter_scrape", pos + transform.forward * 0.6f, 0.7f, 2f, 40f);
                    break;
                case "strike":
                    // the swing lands at ~40 % of the overhead clip; the whoosh leads it by ~0.25 s
                    d.PlayBankDelayed("hunter_swing", Head, 1f, 2f, 25f, 0.18f);
                    break;
                case "swing": break; // server-side swing cue arrives with "strike" on peers; avoid a double whoosh
                case "hit":
                    AudioDirector.Play("hunter_hit", pos + Vector3.up * 1.0f + transform.forward * 0.8f, 1f, 2f, 30f);
                    break;
            }
        }

        void Step(AudioDirector d, Vector3 pos)
        {
            if (Time.time - _lastStep < 0.18f) return;
            _lastStep = Time.time;
            float intensity = Mathf.Clamp01(0.55f + _speed * 0.09f);
            Collider ground = Physics.Raycast(pos + Vector3.up * 0.4f, Vector3.down, out var h, 1.2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) ? h.collider : null;
            string surface = SurfaceResolver.Resolve(ground, pos);
            string id = d.Library.Bank("hunter_step_" + surface) != null ? "hunter_step_" + surface : "hunter_step_concrete";
            var b = d.Library.Bank(id);
            if (b != null) d.PlayClip(b.Pick(), AudioBus.SFX, pos, b.volume * Mathf.Lerp(0.6f, 1f, intensity), Random.Range(b.pitch.x, b.pitch.y), 1f, 2.5f, 38f, priority: 60);
            else FootstepAudio.PlayStep(d, pos, intensity, surface, false, false);
            AudioDirector.Play("hunter_gear", pos + Vector3.up * 1.1f, Mathf.Lerp(0.35f, 0.8f, Mathf.InverseLerp(1f, 5f, _speed)), 1.5f, 22f);
        }

        void OnStrikeImpact(int type)
        {
            // the blow's own thud is the server's "hit" cue; here only the bar cutting the air at the impact frame
            AudioDirector.Play("hunter_swing_tail", Head + transform.forward * 0.6f, 0.6f, 1.5f, 18f);
        }
    }
}
