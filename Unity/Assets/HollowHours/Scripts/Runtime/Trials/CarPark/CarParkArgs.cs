using System;
using System.Globalization;
using UnityEngine;

namespace HollowHours.Trials
{
    /// <summary>
    /// Car Park test switches (standalone dev builds; tools/carpark_smoke.py). Independent of NetLaunchArgs so the
    /// loop owner's NetBot never drives this trial.
    ///   -hh-cp-scenario &lt;sprint|crouch|alarm|throw|fuses|coop|downrevive&gt;   CarParkBot drives the local player + server presets
    ///   -hh-cp-nohunter            no hunter
    ///   -hh-cp-hunters &lt;n&gt;         force 1 or 2 hunters
    ///   -hh-cp-hunter-at x,y,z,yaw hunter 0 starts here and HOLDS there (listens/looks, returns after a chase)
    ///   -hh-cp-timelimit &lt;s&gt;       emergency lock after s seconds (fail path)
    ///   -hh-cp-intro &lt;s&gt;           lights-out intro length
    ///   -hh-cp-seed &lt;n&gt;            fuse/throwable/hunter-start seed
    ///   -hh-cp-verbose             log every footstep noise
    /// </summary>
    public static class CarParkArgs
    {
        public static string Scenario;
        public static bool NoHunter, Verbose, HunterHold;
        public static int Hunters = -1, Seed = -1;
        public static float TimeLimit = -1f, Intro = -1f;
        public static Vector3 HunterAt; public static float HunterYaw;
        static bool _parsed;

        public static bool Any => Scenario != null || NoHunter || Hunters >= 0 || TimeLimit > 0 || Intro >= 0 || HunterHold || Seed >= 0;

        public static void Parse()
        {
            if (_parsed) return;
            _parsed = true;
            string[] a;
            try { a = Environment.GetCommandLineArgs(); } catch { return; }
            var ci = CultureInfo.InvariantCulture;
            for (int i = 0; i < a.Length; i++)
            {
                string k = a[i].ToLowerInvariant();
                string next = i + 1 < a.Length ? a[i + 1] : null;
                switch (k)
                {
                    case "-hh-cp-scenario": Scenario = next?.ToLowerInvariant(); i++; break;
                    case "-hh-cp-nohunter": NoHunter = true; break;
                    case "-hh-cp-verbose": Verbose = true; break;
                    case "-hh-cp-hunters": int.TryParse(next, out Hunters); i++; break;
                    case "-hh-cp-seed": int.TryParse(next, out Seed); i++; break;
                    case "-hh-cp-timelimit": float.TryParse(next, NumberStyles.Float, ci, out TimeLimit); i++; break;
                    case "-hh-cp-intro": float.TryParse(next, NumberStyles.Float, ci, out Intro); i++; break;
                    case "-hh-cp-hunter-at":
                        var p = (next ?? "").Split(',');
                        if (p.Length >= 3)
                        {
                            float.TryParse(p[0], NumberStyles.Float, ci, out HunterAt.x);
                            float.TryParse(p[1], NumberStyles.Float, ci, out HunterAt.y);
                            float.TryParse(p[2], NumberStyles.Float, ci, out HunterAt.z);
                            if (p.Length >= 4) float.TryParse(p[3], NumberStyles.Float, ci, out HunterYaw);
                            HunterHold = true;
                        }
                        i++; break;
                }
            }
            ApplyScenario();
            if (Any) Debug.Log($"[HH][carpark] args: scenario={Scenario} nohunter={NoHunter} hunters={Hunters} hold={HunterHold} at={HunterAt} yaw={HunterYaw} timelimit={TimeLimit} intro={Intro} seed={Seed}");
        }

        /// <summary>Presets for the greybox layout (CarParkLogicBuilder): spawns on deck 2 (y 6) at the north-west end aisle.</summary>
        static void ApplyScenario()
        {
            if (Scenario == null) return;
            void Hold(float x, float y, float z, float yaw) { if (!HunterHold) { HunterHold = true; HunterAt = new Vector3(x, y, z); HunterYaw = yaw; } }
            if (Intro < 0) Intro = 3f;
            if (Seed < 0) Seed = 7;
            switch (Scenario)
            {
                case "sprint":      // west side aisle, deck 2, facing south (away from the spawn)
                case "crouch":
                    Hold(-12.3f, 6f, 6f, 180f);
                    if (Hunters < 0) Hunters = 1;
                    if (TimeLimit < 0) TimeLimit = Scenario == "crouch" ? 75f : 150f;
                    break;
                case "alarm":       // ground floor, east side aisle: the alarm on deck 2 must pull it up the ramps
                    Hold(12.3f, 0f, -13.5f, 0f);
                    if (Hunters < 0) Hunters = 1;
                    if (TimeLimit < 0) TimeLimit = 140f;
                    break;
                case "throw":       // deck 2, east side aisle, facing south; the bot sneaks up behind and throws past it
                    Hold(12.3f, 6f, -13.5f, 180f);
                    if (Hunters < 0) Hunters = 1;
                    if (TimeLimit < 0) TimeLimit = 120f;
                    break;
                case "downrevive":
                    Hold(-12.3f, 6f, 8f, 180f);
                    if (Hunters < 0) Hunters = 1;
                    if (TimeLimit < 0) TimeLimit = 150f;
                    break;
                case "fuses":
                case "coopsafe":
                    NoHunter = true;
                    break;
                case "coop":
                    if (Intro < 5f) Intro = 5f;
                    break;
            }
        }
    }
}
