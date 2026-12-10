// Hollow Hours — audio data (owner: audio). Built by HollowHours.EditorTools.AudioBuilder; loaded by AudioDirector.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;

namespace HollowHours.Audio
{
    /// <summary>Mixer bus a sound plays on. Matches the groups of Audio/HH_Mixer.mixer.</summary>
    public enum AudioBus { Master = 0, Music = 1, SFX = 2, Ambience = 3, Voice = 4, UI = 5 }

    /// <summary>A named set of interchangeable clips (variations). Files "name_00.wav", "name_01.wav"… form bank "name".</summary>
    [Serializable]
    public class ClipBank
    {
        public string id;
        public AudioClip[] clips = new AudioClip[0];
        [Range(0f, 2f)] public float volume = 1f;
        /// <summary>Random pitch range per play.</summary>
        public Vector2 pitch = new Vector2(0.97f, 1.03f);
        public AudioBus bus = AudioBus.SFX;

        [NonSerialized] int _last = -1;

        /// <summary>A random clip, never the same one twice in a row (when there is a choice).</summary>
        public AudioClip Pick()
        {
            if (clips == null || clips.Length == 0) return null;
            if (clips.Length == 1) return clips[0];
            int i = UnityEngine.Random.Range(0, clips.Length - 1);
            if (i >= _last) i++;
            if (i >= clips.Length) i = 0;
            _last = i;
            return clips[i];
        }
    }

    /// <summary>A spoken line: when Subtitles.Say shows this Japanese text, the clip plays.</summary>
    [Serializable]
    public class VoiceLine
    {
        public string id;
        /// <summary>pa (train announcement), alarm, speaker (loudspeaker), npc…</summary>
        public string role;
        [TextArea] public string japanese;
        [TextArea] public string english;
        public AudioClip clip;
        /// <summary>Seconds after the subtitle appears (e.g. the PA waits for the train's chime).</summary>
        public float delay;
        [Range(0f, 2f)] public float volume = 1f;
    }

    /// <summary>Footstep surface keywords: a collider/material/object name or tag containing a keyword → that surface.</summary>
    [Serializable]
    public class SurfaceRule
    {
        public string surface;
        public string[] keywords = new string[0];
    }

    [CreateAssetMenu(menuName = "Hollow Hours/Audio Library", fileName = "HH_Audio")]
    public class AudioLibrary : ScriptableObject
    {
        /// <summary>Resources path of the library asset (Assets/HollowHours/Audio/Resources/HH_Audio.asset).</summary>
        public const string ResourcePath = "HH_Audio";

        public AudioMixer mixer;
        public List<ClipBank> banks = new List<ClipBank>();
        public List<AmbienceProfile> profiles = new List<AmbienceProfile>();
        /// <summary>Used when no profile matches the loaded scenes.</summary>
        public AmbienceProfile fallbackProfile;
        public List<VoiceLine> voiceLines = new List<VoiceLine>();
        /// <summary>Checked in order; first match wins.</summary>
        public List<SurfaceRule> surfaces = new List<SurfaceRule>();

        Dictionary<string, ClipBank> _byId;

        public ClipBank Bank(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (_byId == null)
            {
                _byId = new Dictionary<string, ClipBank>(StringComparer.Ordinal);
                foreach (var b in banks) if (b != null && !string.IsNullOrEmpty(b.id)) _byId[b.id] = b;
            }
            _byId.TryGetValue(id, out var r);
            return r;
        }

        void OnValidate() => _byId = null;
        void OnEnable() => _byId = null;
    }
}
