"""The Ledger — run the pure rules test suite WITHOUT Unity (no lock needed, ~5 s).

Compiles Scripts/Runtime/Trials/Ledger/LedgerRules.cs + Scripts/Editor/Ledger/LedgerRulesSuite.cs with Unity's bundled
Roslyn against the bundled .NET 8 runtime and runs the suite (the same suite the Unity Test Runner runs).

    python -I tools/blender/build_ledger_rulestest.py        (plain Python; lives under tools/blender for ownership reasons)
Exit code = number of failures (0 = pass).
"""
import glob, os, subprocess, sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SDK = "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Data/DotNetSdk"
DOTNET = os.path.join(SDK, "dotnet.exe")
CSC = glob.glob(os.path.join(SDK, "sdk", "*", "Roslyn", "bincore", "csc.dll"))[0]
RUNTIME = sorted(glob.glob(os.path.join(SDK, "shared", "Microsoft.NETCore.App", "*")))[-1]
REFS = sorted(glob.glob(os.path.join(SDK, "packs", "Microsoft.NETCore.App.Ref", "*", "ref", "net*")))[-1]
OUT = os.environ.get("HH_LEDGER_TMP", "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/ledger") + "/rulestest"

MAIN = r"""
public static class LedgerRulesMain {
    public static int Main() {
        int f = HollowHours.EditorTools.LedgerRulesSuite.RunAll(s => System.Console.WriteLine(s));
        System.Console.WriteLine(f == 0 ? "RULES PASS" : "RULES FAIL");
        return f;
    }
}
"""

def main():
    os.makedirs(OUT, exist_ok=True)
    u = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Scripts")
    srcs = [os.path.join(u, "Runtime", "Trials", "Ledger", "LedgerRules.cs"),
            os.path.join(u, "Editor", "Ledger", "LedgerRulesSuite.cs")]
    main_cs = os.path.join(OUT, "Main.cs")
    open(main_cs, "w", encoding="utf-8").write(MAIN)
    refs = [f"-r:{p}" for p in glob.glob(os.path.join(REFS, "*.dll"))]
    dll = os.path.join(OUT, "LedgerRulesTest.dll")
    cmd = [DOTNET, CSC, "-nologo", "-nostdlib", "-target:exe", "-langversion:9", "-nowarn:CS1701,CS1702",
           f"-out:{dll}"] + refs + srcs + [main_cs]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0:
        print(r.stdout, r.stderr); sys.exit(100)
    ver = os.path.basename(RUNTIME)
    open(os.path.join(OUT, "LedgerRulesTest.runtimeconfig.json"), "w").write(
        '{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"%s"}}}' % ver)
    r = subprocess.run([DOTNET, dll], capture_output=True, text=True, encoding="utf-8", errors="replace")
    print(r.stdout[-6000:], r.stderr[-2000:])
    sys.exit(r.returncode)

if __name__ == "__main__":
    main()
