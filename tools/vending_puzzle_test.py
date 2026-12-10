"""vending owner: VENDING puzzle generator tests WITHOUT Unity (seconds, not minutes).

Compiles Scripts/Runtime/Trials/Vending/VendingPuzzle.cs + Scripts/Editor/Vending/VendingPuzzleChecks.cs with the .NET 8 SDK
that ships inside the Unity editor, runs every check (uniqueness via an independent solver, determinism, difficulty band,
economy, label text) and prints the report. The same checks run inside Unity as VendingPuzzleTests (EditMode).

    python -I tools/vending_puzzle_test.py [--seeds 1500] [--show 3]     # --show N prints N sample puzzles
Exit 0 = all checks pass.
"""
import glob, json, os, subprocess, sys, tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SDK = "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Data/DotNetSdk"
DOTNET = os.path.join(SDK, "dotnet.exe")
TMP = os.environ.get("HH_VENDING_TMP", "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/vending")
SRC = [os.path.join(ROOT, "Unity/Assets/HollowHours/Scripts/Runtime/Trials/Vending/VendingPuzzle.cs"),
       os.path.join(ROOT, "Unity/Assets/HollowHours/Scripts/Editor/Vending/VendingPuzzleChecks.cs")]

MAIN = r"""
using System; using HollowHours.EditorTools; using HollowHours.Trials.Vending;
static class Program {
  static int Main(string[] a) {
    int seeds = a.Length > 0 ? int.Parse(a[0]) : 1500; int show = a.Length > 1 ? int.Parse(a[1]) : 0;
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    if (show < 0) { var d = new System.Collections.Generic.Dictionary<string,int>(); for (int s = 0; s < 200; s++) { var pz = VendingGenerator.Generate(s, 2); var f = pz.Fingerprint(); if (d.ContainsKey(f)) Console.WriteLine($"dup {d[f]} == {s} " + pz.Describe() + VendingGenerator.Generate(d[f], 2).Describe()); else d[f] = s; } return 0; }
    for (int i = 0; i < show; i++) {
      var pz = VendingGenerator.Generate(1000 + i, 1 + i % 6, i % 3 == 2 ? VVariant.BackLabel : VVariant.None);
      Console.WriteLine(pz.Describe());
      for (int t = 0; t < pz.N; t++) { Console.Write("    JP " + (t + 1) + ": "); foreach (var p in pz.Steps[t].Clue) Console.Write(VendingText.JP(pz, p) + " / "); Console.WriteLine(); }
    }
    var r = VendingPuzzleChecks.RunAll(seeds);
    Console.Write(r.Log.ToString());
    foreach (var f in r.Failures) Console.WriteLine("FAIL " + f);
    Console.WriteLine(r.Ok ? "VENDING PUZZLE TESTS PASS" : $"VENDING PUZZLE TESTS FAIL ({r.Failures.Count})");
    return r.Ok ? 0 : 1;
  }
}
"""

def main():
    seeds = sys.argv[sys.argv.index("--seeds") + 1] if "--seeds" in sys.argv else "1500"
    show = sys.argv[sys.argv.index("--show") + 1] if "--show" in sys.argv else "0"
    os.makedirs(TMP, exist_ok=True)
    csc = glob.glob(os.path.join(SDK, "sdk", "*", "Roslyn", "bincore", "csc.dll"))[0]
    refdir = sorted(glob.glob(os.path.join(SDK, "packs", "Microsoft.NETCore.App.Ref", "*", "ref", "net8.0")))[-1]
    rt = sorted(os.listdir(os.path.join(SDK, "shared", "Microsoft.NETCore.App")))[-1]
    main_cs = os.path.join(TMP, "vp_main.cs")
    open(main_cs, "w", encoding="utf-8").write(MAIN)
    out = os.path.join(TMP, "vp_test.dll")
    refs = [f"-r:{p}" for p in glob.glob(os.path.join(refdir, "*.dll"))]
    cmd = [DOTNET, "exec", csc, "-nologo", "-nostdlib", "-noconfig", "-optimize+", "-langversion:9", "-nowarn:1701,1702",
           f"-out:{out}", "-target:exe"] + refs + SRC + [main_cs]
    r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if r.returncode != 0:
        print(r.stdout, r.stderr); print("COMPILE FAILED"); sys.exit(2)
    json.dump({"runtimeOptions": {"tfm": "net8.0", "framework": {"name": "Microsoft.NETCore.App", "version": rt}}},
              open(os.path.join(TMP, "vp_test.runtimeconfig.json"), "w"))
    r = subprocess.run([DOTNET, "exec", out, seeds, show], capture_output=True, text=True, encoding="utf-8", errors="replace")
    sys.stdout.reconfigure(encoding="utf-8")
    print(r.stdout + r.stderr)
    sys.exit(r.returncode)

if __name__ == "__main__":
    main()
