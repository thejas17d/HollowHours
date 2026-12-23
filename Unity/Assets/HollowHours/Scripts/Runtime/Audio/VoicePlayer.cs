// Hollow Hours — voiced subtitles (owner: audio).
// Listens to HollowHours.Core.Subtitles.Line (callers are unchanged). When the Japanese text matches a VoiceLine in the
// library (punctuation/space/width-insensitive), its clip plays on the Voice bus (which ducks ambience in the mixer).
using System.Collections.Generic;
using System.Text;
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Audio
{
    public class VoicePlayer
    {
        readonly AudioDirector _d;
        readonly Dictionary<string, VoiceLine> _byText = new Dictionary<string, VoiceLine>();
        readonly AudioSource _src;
        VoiceLine _pending; float _pendingAt;
        float _fadeOut;

        /// <summary>True while a voice clip plays or is about to.</summary>
        public bool Speaking => _pending != null || (_src != null && _src.isPlaying);
        /// <summary>The line being spoken (or null).</summary>
        public static VoiceLine Current { get; private set; }

        public VoicePlayer(AudioDirector d)
        {
            _d = d;
            _src = d.MakeSource("VoiceLine", AudioBus.Voice, true);
            _src.priority = 0;
            if (d.Library != null)
                foreach (var v in d.Library.voiceLines)
                    if (v != null && v.clip != null && !string.IsNullOrEmpty(v.japanese)) _byText[Normalize(v.japanese)] = v;
            Subtitles.Line += OnLine;
        }

        public void Dispose() => Subtitles.Line -= OnLine;

        /// <summary>Strip whitespace/punctuation/symbols, fold full-width ASCII (０-９, Ａ-Ｚ) to half-width.</summary>
        public static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool inTag = false;
            foreach (char ch in s)
            {
                char c = ch;
                // TMP rich-text tags (<b>, <color=#fff>, <size=80%>…) are not part of the line
                if (c == '<') { inTag = true; continue; }
                if (inTag) { if (c == '>') inTag = false; continue; }
                if (c >= '！' && c <= '～') c = (char)(c - 0xFEE0);
                if (char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c) || c == '…' || c == '‥') continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        public bool Has(string japanese) => _byText.ContainsKey(Normalize(japanese));

        void OnLine(string speaker, string japanese, string english, float seconds)
        {
            if (!_byText.TryGetValue(Normalize(japanese), out var line)) return;
            _pending = line;
            _pendingAt = Time.unscaledTime + Mathf.Max(0f, line.delay);
            if (_src.isPlaying) _fadeOut = 0.15f; // newest line wins
        }

        public void Tick(float dt)
        {
            if (_fadeOut > 0f)
            {
                _fadeOut -= dt;
                _src.volume = Mathf.Max(0f, _src.volume - dt / 0.15f);
                if (_fadeOut <= 0f) _src.Stop();
                return;
            }
            if (_pending != null && Time.unscaledTime >= _pendingAt)
            {
                var l = _pending; _pending = null;
                _src.Stop();
                _src.clip = l.clip;
                _src.volume = Mathf.Clamp01(l.volume * _d.FallbackGain(AudioBus.Voice));
                _src.pitch = 1f;
                _src.Play();
                Current = l;
            }
            if (!_src.isPlaying && _pending == null) Current = null;
        }
    }
}
