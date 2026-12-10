using System;
using System.Globalization;
using UnityEngine;

namespace HollowHours.Trials.Vending
{
    /// <summary>
    /// Vending test switches (standalone dev builds; tools/vending_smoke.py). Separate from NetLaunchArgs so the loop's NetBot never drives this trial.
    ///   -hh-vd-scenario &lt;clear|fail|coop&gt;  VendingBot drives the local player through the real interactables/RPCs
    ///   -hh-vd-seed &lt;n&gt;          force the puzzle seed (server)
    ///   -hh-vd-timelimit &lt;s&gt;     override the time limit (server)
    ///   -hh-vd-wake &lt;s&gt;          wake-up intro length (server)
    ///   -hh-vd-shots &lt;dir&gt;       VendingBot saves screenshots of the room, machine panel and can-inspect UI there (windowed runs)
    /// Variants use the shared -hh-variants blackout,short_change,back_label.
    /// </summary>
    public static class VendingArgs
    {
        public static string Scenario, ShotsDir;
        public static int Seed = -1;
        public static float TimeLimit = -1f, Wake = -1f;
        static bool _parsed;

        public static void Parse()
        {
            if (_parsed) return;
            _parsed = true;
            string[] a;
            try { a = Environment.GetCommandLineArgs(); } catch { return; }
            var ci = CultureInfo.InvariantCulture;
            for (int i = 0; i < a.Length; i++)
            {
                string next = i + 1 < a.Length ? a[i + 1] : null;
                switch (a[i].ToLowerInvariant())
                {
                    case "-hh-vd-scenario": Scenario = next?.ToLowerInvariant(); i++; break;
                    case "-hh-vd-shots": ShotsDir = next; i++; break;
                    case "-hh-vd-seed": int.TryParse(next, out Seed); i++; break;
                    case "-hh-vd-timelimit": float.TryParse(next, NumberStyles.Float, ci, out TimeLimit); i++; break;
                    case "-hh-vd-wake": float.TryParse(next, NumberStyles.Float, ci, out Wake); i++; break;
                }
            }
            if (Scenario != null && Wake < 0) Wake = 2f;
            if (Scenario != null || Seed >= 0 || TimeLimit > 0)
                Debug.Log($"[HH][vending] args: scenario={Scenario} seed={Seed} timelimit={TimeLimit} wake={Wake} shots={ShotsDir}");
        }
    }
}
