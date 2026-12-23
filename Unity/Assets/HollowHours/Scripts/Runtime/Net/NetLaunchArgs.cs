using System;
using System.Globalization;
using UnityEngine;

namespace HollowHours.Net
{
    /// <summary>
    /// Command-line switches for automated tests and quick dev launches (standalone players / dev builds).
    ///   -hh-solo                      start a solo game at once
    ///   -hh-host                      host on the LAN (direct IP)
    ///   -hh-join &lt;ip&gt;                join a direct-IP host
    ///   -hh-port &lt;n&gt;                 port (default 7777)
    ///   -hh-dest &lt;alley|lasttrain|greybox|SceneName&gt;   destination the host starts automatically
    ///   -hh-wait &lt;n&gt;                 host waits for n players before auto-starting (default 1)
    ///   -hh-bot                       the local player is driven by NetBot (scripted trial run)
    ///   -hh-scenario &lt;full|death&gt;    bot script variant (default full)
    ///   -hh-quit &lt;seconds&gt;           hard quit after this long (safety for unattended runs)
    ///   -hh-shots &lt;dir&gt; [-hh-shot-every s]   windowed runs: save screenshots periodically (UI review)
    ///   -hh-name &lt;name&gt; -hh-survivor &lt;i&gt; -hh-distance &lt;metres&gt; (Last Train start distance override)
    ///   -hh-loop                      campaign: host starts the hub night loop instead of a destination (bots vote, play, return)
    ///   -hh-day &lt;seconds&gt;            day phase length (loop tests)
    ///   -hh-nights &lt;n&gt;               bots finish after n nights (loop tests, default 1)
    ///   -hh-vote &lt;trialId|dawn|first&gt; what the bots vote for at night (default first)
    ///   -hh-variants &lt;a,b|all&gt;       force trial variants (any mode)
    ///   -hh-trial-scene &lt;greybox|Scene&gt;  load this scene for the chosen trial (greybox = "&lt;Scene&gt;_Greybox")
    ///   -hh-grace &lt;n&gt;                bots start with n days of Grace; -hh-keep-save keeps the bot save between runs
    ///   -hh-prologue &lt;play|skip&gt;    force the campaign opening on/off (default: a fresh group plays it; bots skip it)
    ///   -hh-capture &lt;dir&gt;            windowed runs: screenshot every key moment (story beats, loop phases, trial events) into dir
    ///   -hh-skip-at &lt;beat&gt;            bots: the host skips the opening when this beat starts (ColdOpen|Wake|Explore|Watcher|Broadcast)
    /// </summary>
    public static class NetLaunchArgs
    {
        public static bool Solo, Host, Bot, Any;
        public static string JoinIp;
        public static ushort Port = 7777;
        public static string Dest;
        public static int Wait = 1;
        public static string Scenario = "full";
        public static float QuitAfter;
        public static string Name;
        public static int Survivor = -1;
        public static float Distance;
        public static string ShotsDir;
        public static bool Loop, KeepSave;
        public static float DaySeconds = -1f;
        public static int Nights = 1, StartGrace;
        public static string Vote = "first", Variants, TrialScene;
        public static float ShotEvery = 5f;
        public static string Prologue, CaptureDir, SkipAt;
        static bool _parsed;

        public static void Parse()
        {
            if (_parsed) return;
            _parsed = true;
            string[] a;
            try { a = Environment.GetCommandLineArgs(); } catch { return; }
            for (int i = 0; i < a.Length; i++)
            {
                string k = a[i].ToLowerInvariant();
                string next = i + 1 < a.Length ? a[i + 1] : null;
                switch (k)
                {
                    case "-hh-solo": Solo = true; break;
                    case "-hh-host": Host = true; break;
                    case "-hh-join": JoinIp = next; i++; break;
                    case "-hh-port": if (ushort.TryParse(next, out var p)) Port = p; i++; break;
                    case "-hh-dest": Dest = next; i++; break;
                    case "-hh-wait": int.TryParse(next, out Wait); i++; break;
                    case "-hh-bot": Bot = true; break;
                    case "-hh-scenario": Scenario = (next ?? "full").ToLowerInvariant(); i++; break;
                    case "-hh-quit": float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out QuitAfter); i++; break;
                    case "-hh-name": Name = next; i++; break;
                    case "-hh-survivor": int.TryParse(next, out Survivor); i++; break;
                    case "-hh-shots": ShotsDir = next; i++; break;
                    case "-hh-shot-every": float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out ShotEvery); i++; break;
                    case "-hh-loop": Loop = true; break;
                    case "-hh-keep-save": KeepSave = true; break;
                    case "-hh-day": float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out DaySeconds); i++; break;
                    case "-hh-nights": int.TryParse(next, out Nights); i++; break;
                    case "-hh-grace": int.TryParse(next, out StartGrace); i++; break;
                    case "-hh-vote": Vote = (next ?? "first").ToLowerInvariant(); i++; break;
                    case "-hh-variants": Variants = next; i++; break;
                    case "-hh-trial-scene": TrialScene = next; i++; break;
                    case "-hh-prologue": Prologue = next; i++; break;
                    case "-hh-capture": CaptureDir = next; i++; break;
                    case "-hh-skip-at": SkipAt = next; i++; break;
                    case "-hh-distance": float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out Distance); i++; break;
                    default: continue;
                }
                Any = true;
            }
            if (Any) NetLog.Info($"launch args: solo={Solo} host={Host} join={JoinIp} port={Port} dest={Dest} wait={Wait} bot={Bot} scenario={Scenario} quit={QuitAfter} loop={Loop} day={DaySeconds} nights={Nights} vote={Vote} variants={Variants} trialScene={TrialScene} grace={StartGrace} prologue={Prologue} capture={CaptureDir} skipAt={SkipAt}");
        }
    }

    /// <summary>Uniform log lines "[HH][tag] ..." so automated runs can be grepped.</summary>
    public static class NetLog
    {
        public static void Info(string msg) => Debug.Log("[HH][net] " + msg);
        public static void Event(string tag, string msg) => Debug.Log($"[HH][{tag}] t={Time.realtimeSinceStartup:F1} {msg}");
        public static void Warn(string msg) => Debug.LogWarning("[HH][net] " + msg);
    }
}
