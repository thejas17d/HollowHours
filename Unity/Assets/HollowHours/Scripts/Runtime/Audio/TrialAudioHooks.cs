// Hollow Hours — per-trial sound hooks (owner: audio). Only public static events of the trial owners are used:
//   CarParkTrial.AlarmChanged(root, on)  → each alarm car gets its own fictional alarm pattern (chosen from the car's
//                                          name, so every peer hears the same car the same way), an arming chirp and a
//                                          disarm chirp; the source moves to the SFX bus with a phone-friendly rolloff
//   CarParkTrial.LightsOutChanged(on)    → a breaker thunk + the tubes' hum dying (the profile's fluoro emitters fade)
//   LedgerRoom.Sfx(cue, at)              → bank "ledger_<cue>" (bell, drum_click, bolts, vault_open, trap, collect,
//                                          books_closed, box_open)
using System.Collections.Generic;
using HollowHours.Trials;
using HollowHours.Trials.Ledger;
using UnityEngine;

namespace HollowHours.Audio
{
    public class TrialAudioHooks
    {
        readonly AudioDirector _d;
        readonly Dictionary<Transform, AudioSource> _alarm = new Dictionary<Transform, AudioSource>();

        /// <summary>True while the car park's lights are out (emitters on white light go quiet).</summary>
        public static bool LightsOut { get; private set; }

        public TrialAudioHooks(AudioDirector d)
        {
            _d = d;
            CarParkTrial.AlarmChanged += OnAlarm;
            CarParkTrial.LightsOutChanged += OnLightsOut;
            LedgerRoom.Sfx += OnLedger;
        }

        public void Dispose()
        {
            CarParkTrial.AlarmChanged -= OnAlarm;
            CarParkTrial.LightsOutChanged -= OnLightsOut;
            LedgerRoom.Sfx -= OnLedger;
        }

        public void OnSceneChanged()
        {
            _alarm.Clear();
            LightsOut = false;
        }

        static int StableHash(string s)
        {
            unchecked { int h = 23; foreach (char c in s) h = h * 31 + c; return h & 0x7fffffff; }
        }

        void OnAlarm(Transform root, bool on)
        {
            if (root == null || _d.Library == null) return;
            var bank = _d.Library.Bank("cp_alarm_loop");
            if (!_alarm.TryGetValue(root, out var src) || src == null)
            {
                src = null;
                foreach (var s in root.GetComponentsInChildren<AudioSource>(true))
                    if (s.clip != null && s.clip.name.IndexOf("alarm", System.StringComparison.OrdinalIgnoreCase) >= 0) { src = s; break; }
                if (src == null) return;
                if (bank != null && bank.clips.Length > 0)
                {
                    src.clip = bank.clips[StableHash(root.name) % bank.clips.Length];
                    src.volume = bank.volume;
                }
                src.outputAudioMixerGroup = _d.Group(AudioBus.SFX);
                src.priority = 30;
                AudioDirector.Configure3D(src, 3f, 70f, 1f, 60f);
                _alarm[root] = src;
            }
            var pos = src.transform.position;
            if (on)
            {
                // the trial already started the loop this frame: restart it after the arming chirp
                src.Stop();
                src.loop = true;
                src.PlayDelayed(0.32f);
                AudioDirector.Play("cp_alarm_arm", pos, 1f, 3f, 60f);
            }
            else
            {
                AudioDirector.Play("cp_alarm_disarm", pos, 0.9f, 2f, 40f);
            }
        }

        void OnLightsOut(bool on)
        {
            LightsOut = on;
            AudioDirector.Play2D(on ? "cp_breaker_off" : "cp_breaker_on", 0.9f);
        }

        void OnLedger(string cue, Vector3 at)
        {
            if (string.IsNullOrEmpty(cue)) return;
            AudioDirector.Play("ledger_" + cue, at, 1f, 1.2f, 18f);
        }
    }
}
