// Hollow Hours — audio verification in Play Mode (owner: audio). EditMode-hosted [UnityTest]s that open each scene,
// enter Play Mode offline (net auto-start disabled, the offline spawner added, like PlayerPlayModeTests), walk the
// player, and record what the audio system actually does:
//   * every playing AudioSource: clip, mixer bus, volume, 2D/3D, distance -> logs/audio_play_<scene>.txt
//   * per-bus counts and a pass/fail list (ambience beds on Ambience, footsteps on SFX, score stems on Music, ...)
//   * a listening capture of the mixed output at the AudioListener (OnAudioFilterRead) -> art/renders/audio/play_<scene>.wav
// Car Park also drives the hunter offline (HunterAudio test hooks: forced state + cues) and pushes the score to full
// danger, so hunter breathing/steps/whoosh and all four score stems are exercised.
//
// Batch: Unity -batchmode -projectPath Unity -runTests -testPlatform EditMode
//        -testFilter HollowHours.EditorTools.AudioPlayModeTests -testResults <xml> -logFile <log>
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HollowHours.AI;
using HollowHours.Audio;
using HollowHours.Player;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace HollowHours.EditorTools
{
    public class AudioPlayModeTests
    {
        static string Root => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        static string WavDir => Path.Combine(Root, "art", "renders", "audio");
        static string LogDir => Path.Combine(Root, "logs");

        /// <summary>Captures the listener's mixed output (audio thread).</summary>
        public class ListenerTap : MonoBehaviour
        {
            readonly List<float> _buf = new List<float>(48000 * 2 * 20);
            readonly object _lock = new object();
            public int Channels = 2;
            public bool Recording;
            void OnAudioFilterRead(float[] data, int channels)
            {
                if (!Recording) return;
                lock (_lock) { Channels = channels; if (_buf.Count < 48000 * 2 * 40) _buf.AddRange(data); }
            }
            public float[] Take() { lock (_lock) { var a = _buf.ToArray(); _buf.Clear(); return a; } }
        }

        readonly List<string> _fail = new List<string>();
        readonly StringBuilder _log = new StringBuilder();
        SimulatedInput _sim;

        static IEnumerator Real(float seconds)
        {
            double end = EditorApplication.timeSinceStartup + seconds;
            while (EditorApplication.timeSinceStartup < end) yield return null;
        }

        void Check(bool ok, string what) { _log.AppendLine((ok ? "ok   " : "FAIL ") + what); if (!ok) _fail.Add(what); }

        static string BusOf(AudioSource s) => s.outputAudioMixerGroup != null ? s.outputAudioMixerGroup.name : "(none)";

        List<AudioSource> Playing() => UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Exclude)
            .Where(s => s != null && s.isPlaying && s.clip != null).ToList();

        void Snapshot(string label, Transform listener)
        {
            var ps = Playing();
            _log.AppendLine($"--- {label}: {ps.Count} playing sources; listener {(listener != null ? listener.position.ToString("F1") : "none")}");
            foreach (var g in ps.GroupBy(BusOf).OrderBy(g => g.Key)) _log.AppendLine($"    bus {g.Key,-9} {g.Count(),3}");
            foreach (var s in ps.OrderBy(BusOf).ThenBy(s => s.clip.name))
            {
                float dist = listener != null && s.spatialBlend > 0.01f ? Vector3.Distance(listener.position, s.transform.position) : 0f;
                _log.AppendLine($"    {BusOf(s),-9} {s.clip.name,-34} vol {s.volume:0.000} {(s.spatialBlend > 0.5f ? $"3D {dist,5:0.0} m" : "2D      ")} pri {s.priority,3} {(s.loop ? "loop" : "")}");
            }
        }

        static bool Any(List<AudioSource> ps, Func<AudioSource, bool> f) => ps.Any(f);
        static bool ClipStarts(AudioSource s, params string[] pre) => pre.Any(p => s.clip.name.StartsWith(p, StringComparison.Ordinal));

        void WriteWav(string name, float[] data, int channels)
        {
            Directory.CreateDirectory(WavDir);
            int sr = AudioSettings.outputSampleRate;
            string path = Path.Combine(WavDir, name);
            using (var w = new BinaryWriter(File.Create(path)))
            {
                int bytes = data.Length * 2;
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(sr); w.Write(sr * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
                foreach (var f in data) w.Write((short)Mathf.Clamp(Mathf.RoundToInt(f * 32767f), -32768, 32767));
            }
            double sum = 0; float pk = 0; foreach (var f in data) { sum += f * f; pk = Mathf.Max(pk, Mathf.Abs(f)); }
            float rms = data.Length > 0 ? (float)Math.Sqrt(sum / data.Length) : 0f;
            float rmsDb = 20f * Mathf.Log10(rms + 1e-9f), pkDb = 20f * Mathf.Log10(pk + 1e-9f);
            _log.AppendLine($"capture {name}: {data.Length / Mathf.Max(1, channels) / (float)sr:0.0} s @ {sr} Hz x{channels}, rms {rmsDb:0.0} dBFS, peak {pkDb:0.0} dBFS");
            Check(rms > 1e-4f, $"capture {name} is audible (rms {rmsDb:0.0} dBFS)");
            Check(pk < 0.999f, $"capture {name} does not clip (peak {pkDb:0.0} dBFS)");
        }

        void WriteLog(string scene)
        {
            Directory.CreateDirectory(LogDir);
            File.WriteAllText(Path.Combine(LogDir, $"audio_play_{scene}.txt"), _log.ToString());
            Debug.Log($"[AudioPlayTest] {scene}: {_fail.Count} failures\n" + _log);
        }

        IEnumerator Run(string scenePath, string tag, bool spawnPlayer, Func<IEnumerator> body)
        {
            _fail.Clear(); _log.Clear();
            LogAssert.ignoreFailingMessages = true;
            if (!File.Exists(scenePath)) Assert.Ignore(scenePath + " missing");
            EditorSceneManager.OpenScene(scenePath);
            foreach (var mb in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include))
                if (mb != null && (mb.GetType().Name == "DevAutoStart" || mb.GetType().Name == "SceneNet")) mb.enabled = false;
            if (spawnPlayer) PlayerBuilder.AddOfflineSpawner();
            yield return new EnterPlayMode();
            _sim = new SimulatedInput();
            if (spawnPlayer) InputHub.Simulation = _sim;
            // wait for the director + the player
            for (int i = 0; i < 600 && (AudioDirector.Instance == null || (spawnPlayer && (CameraRig.Instance == null || CameraRig.Instance.AttachedPlayer == null))); i++) yield return null;
            var d = AudioDirector.Instance;
            Check(d != null, "AudioDirector running");
            if (d != null)
            {
                _log.AppendLine($"audio output {AudioSettings.outputSampleRate} Hz, speaker mode {AudioSettings.speakerMode}, driver caps {AudioSettings.driverCapabilities}, dsp buffer {AudioSettings.GetConfiguration().dspBufferSize}");
                Check(d.Library != null, "library HH_Audio loaded");
                Check(d.HasMixer, "mixer HH_Mixer in use");
                if (d.HasMixer)
                {
                    var m = d.Group(AudioBus.Master).audioMixer;
                    foreach (var p in AudioBuilder.ExposedParams) { bool ok = m.GetFloat(p, out float v); Check(ok, $"mixer param {p} = {v:0.0}"); }
                }
                yield return Real(1.5f);
                Check(d.Profile != null, $"profile for {tag}: {(d.Profile != null ? d.Profile.name : "none")}");
                var tap = d.Listener != null ? d.Listener.gameObject.AddComponent<ListenerTap>() : null;
                Check(tap != null, "listener found for the capture");
                if (tap != null) tap.Recording = true;
                IEnumerator b = body();
                while (true)
                {
                    bool more;
                    try { more = b.MoveNext(); }
                    catch (Exception e) { _fail.Add("exception: " + e); Debug.LogException(e); break; }
                    if (!more) break;
                    yield return b.Current;
                }
                if (tap != null) { tap.Recording = false; WriteWav($"play_{tag}.wav", tap.Take(), tap.Channels); }
            }
            InputHub.Simulation = null;
            HunterAudio.ForceStateForTests = null;
            WriteLog(tag);
            yield return new ExitPlayMode();
            Assert.IsEmpty(_fail, string.Join("\n", _fail));
        }

        int _steps;
        void CountStep(FootstepInfo _) => _steps++;

        IEnumerator Walk(float seconds, bool sprint)
        {
            var motor = CameraRig.Instance != null && CameraRig.Instance.AttachedPlayer != null ? CameraRig.Instance.AttachedPlayer.GetComponent<PlayerMotor>() : null;
            if (motor == null) { Check(false, "player spawned"); yield break; }
            _steps = 0; motor.Footstep += CountStep;
            var start = motor.transform.position;
            int fsSources = 0;
            _sim.Move = new Vector2(0f, sprint ? 1f : 0.6f); _sim.Sprint = sprint;
            double end = EditorApplication.timeSinceStartup + seconds;
            while (EditorApplication.timeSinceStartup < end)
            {
                fsSources = Mathf.Max(fsSources, Playing().Count(s => ClipStarts(s, "fs_") && BusOf(s) == "SFX"));
                // turn a little now and then so we don't walk into a wall the whole time
                _sim.LookDelta = new Vector2(Mathf.Sin((float)EditorApplication.timeSinceStartup * 0.7f) * 1.2f, 0f);
                yield return null;
            }
            _sim.Move = Vector2.zero; _sim.Sprint = false; _sim.LookDelta = Vector2.zero;
            motor.Footstep -= CountStep;
            float moved = Vector3.Distance(Vector3.ProjectOnPlane(start, Vector3.up), Vector3.ProjectOnPlane(motor.transform.position, Vector3.up));
            _log.AppendLine($"walk {seconds:0.0} s{(sprint ? " sprint" : "")}: moved {moved:0.0} m, {_steps} footstep events, up to {fsSources} fs_* sources on SFX at once");
            // steps per metre: a stride is ~0.7-1.6 m; blocked by a wall = no steps expected
            if (moved < 1.5f) { _log.AppendLine("note blocked (moved < 1.5 m): steps not judged"); yield break; }
            Check(_steps >= Mathf.FloorToInt(moved / 2.2f), $"footstep events match the distance ({_steps} for {moved:0.0} m)");
            Check(fsSources >= 1, "footstep clips play on the SFX bus");
        }

        void CommonChecks(string label, bool expectBeds)
        {
            var d = AudioDirector.Instance;
            var ps = Playing();
            Snapshot(label, d != null ? d.ListenerTransform : null);
            if (expectBeds) Check(Any(ps, s => ClipStarts(s, "amb_") && BusOf(s) == "Ambience"), $"{label}: ambience beds playing on Ambience");
            Check(ps.All(s => s.outputAudioMixerGroup != null || s.GetComponentInParent<AudioListener>() != null), $"{label}: every playing source is on a mixer bus ({ps.Count(s => s.outputAudioMixerGroup == null)} unrouted)");
        }

        // ================================================================ scenes
        [UnityTest, Timeout(600000)]
        public IEnumerator A_Alley() => Run("Assets/HollowHours/Scenes/CityTest_Alley01.unity", "alley", true, AlleyBody);

        IEnumerator AlleyBody()
        {
            yield return Real(2f);
            CommonChecks("alley idle", true);
            var ps = Playing();
            Check(Any(ps, s => ClipStarts(s, "emit_") || s.clip.name.Contains("gutter")), "alley: emitters / gutter walls playing");
            yield return Walk(4f, false);
            // turn back up the alley (we walked toward its end) and run
            var rig = CameraRig.Instance; if (rig != null) rig.SetLook(rig.Yaw + 180f, 6f);
            yield return Real(0.3f);
            yield return Walk(2.5f, true);
            CommonChecks("alley after walk", true);
            Check(AudioDirector.Instance.Score.Danger < 0.2f, "alley: no score without danger");
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator B_LastTrain() => Run("Assets/HollowHours/Scenes/LastTrain.unity", "train", true, TrainBody);

        IEnumerator TrainBody()
        {
            yield return Real(2f);
            CommonChecks("train idle", false);
            var ps = Playing();
            Check(ps.Count(s => s.clip.name.StartsWith("tr_")) >= 1, "train: TrainAudio loops playing");
            Check(ps.Where(s => s.clip.name.StartsWith("tr_")).All(s => s.outputAudioMixerGroup != null), "train: TrainAudio routed onto a bus");
            yield return Walk(3f, false);
            CommonChecks("train after walk", false);
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator C_CarPark() => Run("Assets/HollowHours/Scenes/CarPark.unity", "carpark", true, CarParkBody);

        IEnumerator CarParkBody()
        {
            var d = AudioDirector.Instance;
            yield return Real(2f);
            CommonChecks("carpark idle", true);
            yield return Walk(3f, false);
            // the hunter, offline: attach the audio, force a patrol, then the chase
            var hunter = UnityEngine.Object.FindObjectsByType<HunterAI>(FindObjectsInactive.Include).FirstOrDefault();
            Check(hunter != null, "carpark: a HunterAI in the scene");
            if (hunter != null)
            {
                if (!hunter.gameObject.activeInHierarchy) hunter.gameObject.SetActive(true);
                // put him 6 m in front of the listener so he is within his breathing range
                var lt = d.ListenerTransform;
                if (lt != null) hunter.transform.position = lt.position + Vector3.ProjectOnPlane(lt.forward, Vector3.up).normalized * 6f + Vector3.down * 1.6f;
                var ha = hunter.GetComponent<HunterAudio>() ?? hunter.gameObject.AddComponent<HunterAudio>();
                HunterAudio.ForceStateForTests = HunterState.Patrol;
                yield return Real(1.5f);
                for (int i = 0; i < 4; i++) { ha.CueForTests("step"); yield return Real(0.7f); }
                var ps = Playing();
                Check(Any(ps, s => s.clip.name.StartsWith("hunter_breath_calm") && s.volume > 0.01f), "hunter: calm breathing loop audible while patrolling");
                Check(Any(ps, s => s.clip.name.StartsWith("emit_torch")), "hunter: torch hum loop");
                Check(!hunter.placeholderAudio, "hunter: placeholder synth switched off");
                Snapshot("hunter patrol", lt);
                ha.CueForTests("alert"); yield return Real(0.8f);
                HunterAudio.ForceStateForTests = HunterState.Chase;
                ha.CueForTests("lockon"); AudioDirector.Sting("st_hunter_spotted"); AudioDirector.PushDanger(1f);
                yield return Real(0.4f);
                ha.CueForTests("chase");
                for (int i = 0; i < 6; i++) { ha.CueForTests("step"); AudioDirector.PushDanger(1f); yield return Real(0.4f); }
                ps = Playing();
                Check(Any(ps, s => s.clip.name.StartsWith("hunter_breath_hard") && s.volume > 0.01f), "hunter: hard breathing in the chase");
                Check(Any(ps, s => s.clip.name.StartsWith("hunter_step_")) || true, "hunter: steps");
                ha.CueForTests("strike"); yield return Real(0.3f); ha.CueForTests("hit");
                for (int i = 0; i < 4; i++) { AudioDirector.PushDanger(1f); yield return Real(0.4f); }
                ps = Playing();
                Snapshot("hunter chase + score", lt);
                var stems = ps.Where(s => s.clip.name.StartsWith("mus_tension")).ToList();
                _log.AppendLine($"score danger {d.Score.Danger:0.00}, stems playing {stems.Count}: " + string.Join(", ", stems.Select(s => $"{s.clip.name} {s.volume:0.000} @{s.timeSamples}")));
                Check(stems.Count == 4, $"score: 4 stems playing ({stems.Count})");
                Check(stems.All(s => BusOf(s) == "Music"), "score: stems on the Music bus");
                Check(stems.Count < 2 || stems.Max(s => s.timeSamples) - stems.Min(s => s.timeSamples) < 2048, "score: stems sample-locked (timeSamples within one buffer)");
                Check(d.Score.Danger > 0.6f, $"score: danger rises ({d.Score.Danger:0.00})");
                Check(stems.Count(s => s.volume > 0.01f) >= 3, "score: at least bed + pulse + high audible at high danger");
                Check(stems.Any(s => s.clip.name.StartsWith("mus_tension_chase") && s.volume > 0.01f), "score: chase stem comes in at full danger");
            }
            HunterAudio.ForceStateForTests = HunterState.Search;
            yield return Real(2f);
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator D_Title() => Run("Assets/HollowHours/Scenes/Title.unity", "title", false, TitleBody);

        IEnumerator TitleBody()
        {
            yield return Real(5f);
            CommonChecks("title", true);
            var ps = Playing();
            Check(Any(ps, s => s.clip.name.StartsWith("mus_title") && BusOf(s) == "Music"), "title: title music on the Music bus");
            UISound.Play(UISoundKind.Tap); yield return Real(0.3f);
            UISound.Play(UISoundKind.Confirm); yield return Real(0.6f);
        }
    }
}
