using HollowHours.Audio;
using UnityEngine;

namespace HollowHours.Story
{
    /// <summary>
    /// Story sound cues by name. The audio owner provides the banks (docs/AUDIO.md; requested in docs/coord/INBOX.md):
    /// story_station, story_blackout, broadcast_chime_up, broadcast_chime_down, phone_buzz, torch_click.
    /// A missing bank is silent (logged once), so the opening works before the sounds exist. A clip at
    /// Resources/Audio/Story/&lt;id&gt; is used if the director's library doesn't have the bank.
    /// </summary>
    public static class StoryAudio
    {
        public static void Station() => Play2D("story_station", 0.9f);
        public static void Blackout() => Play2D("story_blackout", 1f);
        public static void Chime() => Play2D("broadcast_chime_up", 0.85f);
        public static void ChimeDown() => Play2D("broadcast_chime_down", 0.85f);
        public static void PhoneBuzz(Vector3 at) => Play3D("phone_buzz", at, 0.7f, 0.6f, 9f);
        public static void TorchClick(Vector3 at) => Play3D("torch_click", at, 1f, 2f, 40f);

        // the score and the mix (audio owner's hooks: null-safe, no-ops while audio isn't running)
        public static void Cinematic(bool on) => AudioDirector.SetCinematic(on);
        public static void Hit() => AudioDirector.Sting("st_story_hit");
        public static void Soft() => AudioDirector.Sting("st_story_soft");
        public static void Reveal() => AudioDirector.Sting("st_story_reveal");
        public static void TrialStart() => AudioDirector.Sting("st_trial_start");
        public static void OpeningMusic() => AudioDirector.MusicOverride("mus_opening", 3f, 0.7f);
        public static void EndMusic(float fade) => AudioDirector.ClearMusicOverride(fade);
        public static void Duck(float seconds, float db = -7f) => AudioDirector.Duck(seconds, db);
        public static void Danger(float amount) => AudioDirector.PushDanger(amount);

        static readonly System.Collections.Generic.HashSet<string> _missing = new System.Collections.Generic.HashSet<string>();

        static void Play2D(string id, float vol)
        {
            if (AudioDirector.Exists(id)) { AudioDirector.Play2D(id, vol); return; }
            var clip = Fallback(id);
            if (clip != null) AudioSource.PlayClipAtPoint(clip, Camera.main != null ? Camera.main.transform.position : Vector3.zero, vol);
        }

        static void Play3D(string id, Vector3 at, float vol, float min, float max)
        {
            if (AudioDirector.Exists(id)) { AudioDirector.Play(id, at, vol, min, max); return; }
            var clip = Fallback(id);
            if (clip != null) AudioSource.PlayClipAtPoint(clip, at, vol);
        }

        static AudioClip Fallback(string id)
        {
            var c = Resources.Load<AudioClip>("Audio/Story/" + id);
            if (c == null && _missing.Add(id)) Debug.Log($"[HH][story] no sound yet for '{id}' (audio owner: see INBOX)");
            return c;
        }
    }
}
