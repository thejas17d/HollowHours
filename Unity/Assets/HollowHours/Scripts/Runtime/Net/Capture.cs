using System.Collections;
using System.Collections.Generic;
using System.IO;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Story;
using HollowHours.Trials;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Net
{
    /// <summary>
    /// Playtest capture mode (-hh-capture &lt;dir&gt;, windowed builds only): a screenshot at every moment a player would
    /// remember — each story beat (and a few seconds into it), every loop phase, trial start / phase changes / result,
    /// downs and deaths, the first lines of the broadcast — plus anything a bot asks for (Capture.Shot). Files are
    /// NNN_&lt;seconds&gt;_&lt;tag&gt;.png with an index (captures.txt: time, scene, loop phase, tag) for docs/PLAYTEST.md.
    /// </summary>
    public class Capture : MonoBehaviour
    {
        static Capture _i;
        string _dir;
        int _n;
        readonly Queue<string> _queue = new Queue<string>();
        LoopPhase _phase = LoopPhase.Idle;
        int _trialPhase = -1;
        TrialController _trial;
        string _scene = "";
        StreamWriter _index;

        public static bool On => _i != null;

        public static void Init()
        {
            if (_i != null || string.IsNullOrEmpty(NetLaunchArgs.CaptureDir) || Application.isBatchMode) return;
            var go = new GameObject("Capture");
            DontDestroyOnLoad(go);
            _i = go.AddComponent<Capture>();
        }

        /// <summary>Screenshot after <paramref name="delay"/> seconds (real time).</summary>
        public static void Shot(string tag, float delay = 0f)
        {
            if (_i == null) return;
            if (delay <= 0f) _i._queue.Enqueue(tag);
            else _i.StartCoroutine(_i.Later(tag, delay));
        }

        IEnumerator Later(string tag, float d) { yield return new WaitForSecondsRealtime(d); _queue.Enqueue(tag); }

        void Awake()
        {
            _dir = NetLaunchArgs.CaptureDir;
            Directory.CreateDirectory(_dir);
            _index = new StreamWriter(Path.Combine(_dir, "captures.txt"), false) { AutoFlush = true };
            PlayerVitals.AnyStateChanged += OnVitals;
            Subtitles.Line += OnLine;
            NetLog.Event("capture", $"capture mode -> {_dir}");
        }

        void OnDestroy()
        {
            PlayerVitals.AnyStateChanged -= OnVitals;
            Subtitles.Line -= OnLine;
            _index?.Dispose();
        }

        void OnBeat(StoryBeat b)
        {
            Shot("story_" + b, 0.15f);
            switch (b)
            {
                case StoryBeat.ColdOpen: Shot("story_ColdOpen_stamp", 2.0f); Shot("story_ColdOpen_pa", 3.6f); Shot("story_ColdOpen_pa2", 7.8f); Shot("story_ColdOpen_chapter", 12.8f); break;
                case StoryBeat.Wake: Shot("story_Wake_low", 1.4f); Shot("story_Wake_stamp", 3.2f); Shot("story_Wake_id", 5.6f); Shot("story_Wake_handover", 9.4f); break;
                case StoryBeat.Explore: Shot("story_Explore_coach", 2.5f); Shot("story_Explore_mid", 12f); break;
                case StoryBeat.Watcher: Shot("story_Watcher_dark", 1.0f); Shot("story_Watcher_torch", 3.0f); Shot("story_Watcher_sweep", 6.5f); Shot("story_Watcher_gone", 10.8f); break;
                case StoryBeat.Broadcast: Shot("story_Broadcast_line1", 4.5f); Shot("story_Broadcast_lantern", 16f); Shot("story_Broadcast_red", 28.5f); Shot("story_Broadcast_grace", 35f); break;
            }
        }

        int _lines;
        void OnLine(string speaker, string jp, string en, float s)
        {
            if (_lines++ < 60) Shot("line", 0.6f);
        }

        void OnVitals(PlayerVitals v, VitalState a, VitalState b)
        {
            if (v == null || !v.IsOwner) return;
            Shot("vitals_" + b, 0.4f);
            if (b == VitalState.Downed) Shot("vitals_Downed_later", 3f);
        }

        StoryBeat _beat;
        double _beatStart;

        void Update()
        {
            // story beats: by (beat, start time), so a beat prepared during a load is shot from when it really starts
            var sd = StoryDirector.Instance;
            if (sd != null && sd.IsSpawned && sd.BeatStart.Value > 0 && (sd.Beat.Value != _beat || sd.BeatStart.Value != _beatStart))
            {
                _beat = sd.Beat.Value; _beatStart = sd.BeatStart.Value;
                OnBeat(_beat);
            }
            var scene = SceneManager.GetActiveScene().name;
            if (scene != _scene) { _scene = scene; Shot("scene_" + scene, 2.5f); }
            var c = Campaign.Instance;
            var p = c != null && c.IsSpawned ? c.P : LoopPhase.Idle;
            if (p != _phase)
            {
                _phase = p;
                Shot("loop_" + p, 0.5f);
                if (p == LoopPhase.Dawn) Shot("loop_Dawn_report", 3.5f);
                if (p == LoopPhase.Day) Shot("loop_Day_mid", 6f);
                if (p == LoopPhase.Dusk) Shot("loop_Dusk_lit", 4.5f);
                if (p == LoopPhase.Night) { Shot("loop_Night_board", 2f); Shot("loop_Night_wait", 9f); }
            }
            var t = TrialController.Active;
            if (t != _trial) { _trial = t; _trialPhase = -1; if (t != null) { Shot("trial_start", 0.2f); Shot("trial_start_2s", 2f); Shot("trial_start_6s", 6f); Shot("trial_start_12s", 12f); } }
            if (t != null && t.Phase != _trialPhase) { _trialPhase = t.Phase; Shot("trial_phase" + _trialPhase, 1.5f); }
            if (t != null && t.Finished && !_resultShot) { _resultShot = true; Shot("trial_result", 1.2f); Shot("trial_result_later", 5f); }
            if (t == null || !t.Finished) _resultShot = false;
            if (_queue.Count > 0) StartCoroutine(Take(_queue.Dequeue()));
        }

        bool _resultShot;

        IEnumerator Take(string tag)
        {
            yield return new WaitForEndOfFrame();
            string scene = SceneManager.GetActiveScene().name;
            float t = Time.realtimeSinceStartup;
            string file = $"{_n++:000}_{Mathf.RoundToInt(t):0000}s_{tag}.png";
            ScreenCapture.CaptureScreenshot(Path.Combine(_dir, file));
            var c = Campaign.Instance;
            _index?.WriteLine($"{t:F1}\t{scene}\t{(c != null && c.IsSpawned ? c.P.ToString() : "-")}\t{tag}\t{file}");
        }
    }
}
