// Hollow Hours — adaptive score (owner: audio). A sparse, tense layer under the trials: four sample-locked stems
// (drone bed, low pulse, high shimmer, chase drive) whose levels follow one "danger" value. Danger is read from other
// owners' public state only: hunters (HunterAI.All: state + distance to the listener), trial readouts flagged Alert
// (running-out timers), the local player's vitals and the Grace red light. Driven by AudioDirector.Update.
using System.Collections.Generic;
using HollowHours.AI;
using HollowHours.Game;
using HollowHours.Trials;
using UnityEngine;

namespace HollowHours.Audio
{
    public class ScorePlayer
    {
        public static readonly string[] StemBanks = { "mus_tension_bed_loop", "mus_tension_pulse_loop", "mus_tension_high_loop", "mus_tension_chase_loop" };

        readonly AudioDirector _d;
        readonly AudioSource[] _stems = new AudioSource[4];
        readonly float[] _vol = new float[4];
        readonly List<TrialController.Readout> _readouts = new List<TrialController.Readout>();
        bool _playing;
        float _idle, _poll, _timerPressure, _danger, _hunterDanger;
        float _profileGain, _lastGain;

        /// <summary>0..1 smoothed danger the score follows (for debugging / other systems).</summary>
        public float Danger => _danger;
        /// <summary>Nearest hunter threat 0..1 (distance + state), refreshed 5×/s.</summary>
        public float HunterThreat => _hunterDanger;
        /// <summary>Extra danger another owner can push (e.g. a story beat), decays by itself.</summary>
        public float Push { get; set; }
        public bool Cinematic { get; set; }

        public ScorePlayer(AudioDirector d) { _d = d; }

        public void SetProfile(AmbienceProfile p) => _profileGain = p != null ? p.scoreVolume : 0f;

        bool EnsureStems()
        {
            if (_stems[0] != null) return true;
            var lib = _d.Library; if (lib == null) return false;
            for (int i = 0; i < 4; i++)
            {
                var clip = lib.Bank(StemBanks[i])?.Pick();
                if (clip == null) return false;
            }
            for (int i = 0; i < 4; i++)
            {
                var s = _d.MakeSource("Score_" + i, AudioBus.Music, true);
                s.clip = lib.Bank(StemBanks[i]).Pick(); s.loop = true; s.volume = 0f; s.priority = 20 + i;
                _stems[i] = s;
            }
            return true;
        }

        void Start()
        {
            if (!EnsureStems()) return;
            double at = AudioSettings.dspTime + 0.15;
            foreach (var s in _stems) { s.timeSamples = 0; s.PlayScheduled(at); }
            _playing = true;
        }

        void Stop()
        {
            foreach (var s in _stems) if (s != null) s.Stop();
            _playing = false;
            for (int i = 0; i < 4; i++) _vol[i] = 0f;
        }

        public void Tick(float dt)
        {
            var trial = TrialController.Active;
            bool running = trial != null && trial.State == TrialController.TrialState.Running;
            bool hunters = HunterAI.All.Count > 0;
            bool trialWant = _profileGain > 0.001f && (running || (hunters && trial != null && !trial.Finished));
            // a story beat pushing danger (StoryAudio.Danger, e.g. the figure's torch in the opening alley) plays the
            // score even where the profile has none, quieter under an opening/override music
            float pushGain = Push > 0.2f ? (_d.MusicOverrideId != null ? 0.25f : 0.45f) : 0f;
            float gain = Mathf.Max(trialWant ? _profileGain : 0f, pushGain);
            if (!trialWant && pushGain <= 0f && _playing) gain = _lastGain;   // fading out: keep the last level
            bool want = trialWant || pushGain > 0f;
            if (want) _lastGain = gain;

            _poll -= dt;
            if (_poll <= 0f)
            {
                _poll = 0.2f;
                _hunterDanger = HunterDanger();
                _timerPressure = 0f;
                if (running)
                {
                    _readouts.Clear();
                    try { trial.GetReadouts(_readouts); } catch { /* a trial's readout code must never break audio */ }
                    foreach (var r in _readouts) if (r.Alert) { _timerPressure = 0.6f; break; }
                }
            }

            float target = Mathf.Max(_hunterDanger, _timerPressure, Push);
            var me = PlayerVitals.Local;
            if (me != null)
            {
                if (me.State == VitalState.Downed) target = Mathf.Min(Mathf.Max(target, 0.55f), 0.7f); // heartbeat carries it
                else if (me.State == VitalState.Dead || me.State == VitalState.Shade) target = Mathf.Min(target, 0.3f);
            }
            if (Grace.Days <= 0) target = Mathf.Max(target, 0.45f);
            Push = Mathf.MoveTowards(Push, 0f, dt * 0.08f);

            _danger = Mathf.MoveTowards(_danger, target, dt * (target > _danger ? 1.2f : 0.12f));

            if (want && !_playing) Start();
            if (!_playing) return;

            float cine = Cinematic ? 0.35f : 1f;
            float[] t =
            {
                want ? (0.55f + 0.45f * _danger) : 0f,
                want && !Cinematic ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.22f, 0.6f, _danger)) : 0f,
                want ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.5f, 0.85f, _danger)) : 0f,
                want && !Cinematic ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.8f, 0.97f, _danger)) : 0f,
            };
            float fb = _d.FallbackGain(AudioBus.Music);
            bool any = false;
            for (int i = 0; i < 4; i++)
            {
                float rate = t[i] > _vol[i] ? (i == 3 ? 1.5f : 0.6f) : (i == 0 ? 0.12f : 0.25f);
                _vol[i] = Mathf.MoveTowards(_vol[i], t[i], dt * rate);
                var b = _d.Library.Bank(StemBanks[i]);
                _stems[i].volume = _vol[i] * gain * cine * (b != null ? b.volume : 1f) * fb;
                any |= _vol[i] > 0.0005f;
            }
            if (!want && !any) { _idle += dt; if (_idle > 4f) { Stop(); _idle = 0f; } }
            else _idle = 0f;
        }

        float HunterDanger()
        {
            var lt = _d.ListenerTransform;
            if (lt == null || HunterAI.All.Count == 0) return 0f;
            Vector3 lp = lt.position;
            float best = 0f;
            foreach (var h in HunterAI.All)
            {
                if (h == null || !h.isActiveAndEnabled || !h.Active) continue;
                var st = h.State;
                if (st == HunterState.Dormant) continue;
                float d = Vector3.Distance(h.transform.position, lp);
                // the score knows the hunter is near before you see him, but only a little: proximity alone tops at 0.5
                float near = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(32f, 7f, d)) * 0.5f;
                float alert;
                switch (st)
                {
                    case HunterState.Chase: case HunterState.Strike: alert = Mathf.Lerp(0.82f, 1f, Mathf.InverseLerp(30f, 5f, d)); break;
                    case HunterState.LockOn: alert = 0.78f; break;
                    case HunterState.Suspicious: case HunterState.React: alert = Mathf.Lerp(0.5f, 0.68f, Mathf.InverseLerp(30f, 8f, d)); break;
                    case HunterState.Investigate: case HunterState.Search: alert = Mathf.Lerp(0.3f, 0.55f, Mathf.InverseLerp(30f, 8f, d)); break;
                    default: alert = 0f; break;
                }
                best = Mathf.Max(best, near, alert);
            }
            return best;
        }
    }
}
