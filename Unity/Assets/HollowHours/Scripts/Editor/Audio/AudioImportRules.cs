// Hollow Hours — mobile import settings for every clip the audio owner makes (owner: audio).
// Applies automatically on import for Assets/HollowHours/Art/Audio/** and Assets/HollowHours/Audio/Voice/**.
using UnityEditor;
using UnityEngine;

namespace HollowHours.EditorTools
{
    public class AudioImportRules : AssetPostprocessor
    {
        public const string ArtRoot = "Assets/HollowHours/Art/Audio/";
        public const string VoiceRoot = "Assets/HollowHours/Audio/Voice/";
        /// <summary>Bump to force a re-import when the rules change.</summary>
        const uint Version = 4;

        public override uint GetVersion() => Version;

        public struct Rule
        {
            public AudioClipLoadType load; public AudioCompressionFormat format; public float quality;
            public bool mono; public bool preload; public uint sampleRate; // 0 = preserve
        }

        /// <summary>The rule for a path (also used by AudioBuilder.Check to verify imports).</summary>
        public static bool TryGetRule(string path, out Rule r)
        {
            r = default;
            path = path.Replace('\\', '/');
            bool art = path.StartsWith(ArtRoot), voice = path.StartsWith(VoiceRoot);
            if (!art && !voice) return false;
            string file = System.IO.Path.GetFileNameWithoutExtension(path);
            string rel = art ? path.Substring(ArtRoot.Length) : "Voice/" + path.Substring(VoiceRoot.Length);
            if (voice)
                r = new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.Vorbis, quality = 0.6f, mono = true, preload = true };
            else if (rel.StartsWith("Music/"))
                // score stems play sample-locked in fours: kept compressed in memory (no 4 parallel file streams, exact
                // PlayScheduled start); the long title/opening loops stream
                r = file.StartsWith("mus_tension")
                    ? new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.Vorbis, quality = 0.4f, preload = true }
                    : new Rule { load = AudioClipLoadType.Streaming, format = AudioCompressionFormat.Vorbis, quality = 0.45f };
            else if (rel.StartsWith("Ambience/OneShots/"))
                // sirens / helicopter / far trains are long and far away: streamed and resampled lower; the rest small in memory
                r = file.StartsWith("siren") || file.StartsWith("heli") || file.StartsWith("train_far")
                    ? new Rule { load = AudioClipLoadType.Streaming, format = AudioCompressionFormat.Vorbis, quality = 0.4f, mono = true, sampleRate = 32000 }
                    : new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.Vorbis, quality = 0.5f, mono = true };
            else if (rel.StartsWith("Ambience/"))
                // stereo beds 16–30 s: Vorbis kept compressed in memory (≈0.3–0.5 MB each), decoded on the fly
                r = new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.Vorbis, quality = 0.5f, preload = true };
            else if (rel.StartsWith("Emitters/"))
                r = new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.ADPCM, quality = 1f, mono = true, preload = true };
            else if (rel.StartsWith("Foley/"))
                // many tiny clips played often: ADPCM (cheap decode), kept compressed
                r = new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.ADPCM, quality = 1f, mono = true, preload = true };
            else if (rel.StartsWith("SFX/"))
                // gameplay one-shots and short loops (hunter, car alarms, trial props): mono ADPCM, cheap to decode
                r = new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.ADPCM, quality = 1f, mono = true, preload = true };
            else if (rel.StartsWith("UI/"))
                r = new Rule { load = AudioClipLoadType.DecompressOnLoad, format = AudioCompressionFormat.ADPCM, quality = 1f, mono = true, preload = true };
            else if (rel.StartsWith("Stingers/"))
                r = new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.Vorbis, quality = 0.55f, mono = file == "sfx_heartbeat", preload = true };
            else
                r = new Rule { load = AudioClipLoadType.CompressedInMemory, format = AudioCompressionFormat.Vorbis, quality = 0.5f, preload = true };
            return true;
        }

        public static AudioImporterSampleSettings Settings(Rule r)
        {
            return new AudioImporterSampleSettings
            {
                loadType = r.load,
                compressionFormat = r.format,
                quality = r.quality,
                sampleRateSetting = r.sampleRate > 0 ? AudioSampleRateSetting.OverrideSampleRate : AudioSampleRateSetting.PreserveSampleRate,
                sampleRateOverride = r.sampleRate > 0 ? r.sampleRate : 44100,
                preloadAudioData = r.preload,
            };
        }

        void OnPreprocessAudio()
        {
            if (!TryGetRule(assetPath, out var r)) return;
            var imp = (AudioImporter)assetImporter;
            imp.forceToMono = r.mono;
            imp.loadInBackground = r.load == AudioClipLoadType.Streaming;
            imp.ambisonic = false;
            var s = Settings(r);
            imp.defaultSampleSettings = s;
            imp.SetOverrideSampleSettings("Android", s);
        }
    }
}
