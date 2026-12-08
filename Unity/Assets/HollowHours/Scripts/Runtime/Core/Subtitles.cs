using System;
using UnityEngine;

namespace HollowHours.Core
{
    /// <summary>
    /// One place to show a spoken line: Japanese text + English subtitle (+ optional audio clip).
    /// Game code calls Subtitles.Say(...); the game HUD subscribes to Line and draws it.
    /// </summary>
    public static class Subtitles
    {
        /// <summary>speaker, japanese, english, seconds on screen</summary>
        public static event Action<string, string, string, float> Line;

        public static void Say(string speaker, string japanese, string english, float seconds = 4f, AudioClip clip = null, AudioSource source = null)
        {
            if (clip != null)
            {
                if (source != null) source.PlayOneShot(clip);
                seconds = Mathf.Max(seconds, clip.length + 0.4f);
            }
            Line?.Invoke(speaker, japanese, english, seconds);
        }
    }
}
