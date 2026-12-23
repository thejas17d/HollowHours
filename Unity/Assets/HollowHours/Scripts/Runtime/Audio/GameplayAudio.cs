// Hollow Hours — gameplay stingers (owner: audio): down / revive / death, a teammate going down, trial start/clear/fail,
// Grace running out, heartbeat while downed, world muffling while downed/dead. Reads the loop owner's public API only.
using HollowHours.AI;
using HollowHours.Game;
using HollowHours.Trials;
using UnityEngine;

namespace HollowHours.Audio
{
    public class GameplayAudio
    {
        readonly AudioDirector _d;
        TrialController _trial;
        TrialController.TrialState _trialState;
        int _grace = int.MinValue;
        float _beat, _poll;
        bool _localDowned, _localDead;
        float _spottedAt = -100f;

        /// <summary>Low-pass cutoff the director applies to SFX + Ambience (22 kHz = open).</summary>
        public float WorldCutoff { get; private set; } = 22000f;

        public GameplayAudio(AudioDirector d)
        {
            _d = d;
            PlayerVitals.AnyStateChanged += OnVitals;
            HunterAI.Cue += OnHunterCue;
        }

        public void Dispose() { PlayerVitals.AnyStateChanged -= OnVitals; HunterAI.Cue -= OnHunterCue; }

        /// <summary>"He has seen you": the hunter's lock-on cue arrives on every peer; it is yours when (host) he targets
        /// you, or (clients) he is close, facing you and has line of sight.</summary>
        void OnHunterCue(HunterAI h, string cue)
        {
            if (h == null || (cue != "lockon" && cue != "chase")) return;
            var me = PlayerVitals.Local;
            if (me == null || !me.IsAlive) return;
            if (Time.unscaledTime - _spottedAt < 12f) return;
            bool mine;
            if (h.Target != null) mine = h.Target == me;
            else
            {
                var eye = h.transform.position + Vector3.up * 1.7f;
                var to = me.transform.position + Vector3.up * 1.2f - eye;
                float dist = to.magnitude;
                mine = dist < 24f && Vector3.Angle(h.transform.forward, to) < 40f &&
                       !Physics.Raycast(eye, to / Mathf.Max(dist, 0.01f), dist - 0.6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            }
            if (!mine) return;
            _spottedAt = Time.unscaledTime;
            AudioDirector.Sting("st_hunter_spotted", 0.8f);   // sits over the bark + lock-on that come with it
            AudioDirector.PushDanger(0.85f);
        }

        void OnVitals(PlayerVitals who, VitalState prev, VitalState now)
        {
            if (who == null || prev == now) return;
            bool local = who.IsOwner;
            // the body hitting the floor (everyone hears it where it happens)
            if ((now == VitalState.Downed && prev == VitalState.Alive) || (now == VitalState.Dead && prev == VitalState.Alive))
                AudioDirector.Foley("bodyfall", who.transform.position + Vector3.up * 0.3f, 1f, local);
            if (local)
            {
                _localDowned = now == VitalState.Downed;
                _localDead = now == VitalState.Dead;
                switch (now)
                {
                    case VitalState.Downed: Sting("st_downed", 1f); _beat = 0.6f; break;
                    case VitalState.Alive: if (prev == VitalState.Downed) Sting("st_revive", 0.9f); break;
                    case VitalState.Dead: Sting("st_death", 1f); break;
                }
            }
            else if (now == VitalState.Downed || now == VitalState.Dead)
            {
                var b = _d.Library != null ? _d.Library.Bank("st_ally_down") : null;
                if (b != null)
                    _d.PlayClip(b.Pick(), AudioBus.Music, who.transform.position, 0.75f * b.volume, now == VitalState.Dead ? 0.85f : 1f, 0.5f, 4f, 60f, priority: 40);
            }
        }

        void Sting(string id, float vol) => AudioDirector.Play2D(id, vol);

        public void Tick(float dt)
        {
            // heartbeat quickens as the bleed-out runs down
            if (_localDowned)
            {
                var me = PlayerVitals.Local;
                float left = me != null ? me.BleedRemaining : 15f;
                float total = me != null ? Mathf.Max(1f, me.bleedOutSeconds) : 30f;
                float urgency = 1f - Mathf.Clamp01(left / total);
                bool helped = me != null && me.BeingRevived;
                _beat -= dt;
                if (_beat <= 0f)
                {
                    _beat = helped ? 0.95f : Mathf.Lerp(1.05f, 0.42f, urgency);
                    AudioDirector.Play2D("sfx_heartbeat", Mathf.Lerp(0.55f, 1f, urgency), 0f, helped ? 0.97f : 1f);
                }
                WorldCutoff = helped ? 2600f : Mathf.Lerp(1500f, 700f, urgency);
            }
            else if (_localDead) WorldCutoff = 500f;
            else WorldCutoff = 22000f;
            if (PlayerVitals.Local != null && PlayerVitals.Local.State == VitalState.Shade) WorldCutoff = 3500f;

            _poll -= dt;
            if (_poll > 0f) return;
            _poll = 0.2f;
            var t = TrialController.Active;
            if (t != _trial) { _trial = t; _trialState = t != null ? t.State : TrialController.TrialState.Intro; }
            if (t != null && t.State != _trialState)
            {
                var prev = _trialState; _trialState = t.State;
                if (_trialState == TrialController.TrialState.Running && prev == TrialController.TrialState.Intro) Sting("st_trial_start", 0.8f);
                else if (_trialState == TrialController.TrialState.Cleared) Sting("st_trial_clear", 0.9f);
                else if (_trialState == TrialController.TrialState.Failed) Sting("st_trial_fail", 0.9f);
            }
            int g = Grace.Days;
            if (_grace != int.MinValue && _grace > 0 && g <= 0) Sting("st_grace_red", 1f);
            _grace = g;
        }
    }
}
