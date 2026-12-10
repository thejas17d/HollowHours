// Hollow Hours — gameplay stingers (owner: audio): down / revive / death, a teammate going down, trial start/clear/fail,
// Grace running out, heartbeat while downed, world muffling while downed/dead. Reads the loop owner's public API only.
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

        /// <summary>Low-pass cutoff the director applies to SFX + Ambience (22 kHz = open).</summary>
        public float WorldCutoff { get; private set; } = 22000f;

        public GameplayAudio(AudioDirector d)
        {
            _d = d;
            PlayerVitals.AnyStateChanged += OnVitals;
        }

        public void Dispose() => PlayerVitals.AnyStateChanged -= OnVitals;

        void OnVitals(PlayerVitals who, VitalState prev, VitalState now)
        {
            if (who == null || prev == now) return;
            bool local = who.IsOwner;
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
