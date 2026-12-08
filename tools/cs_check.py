"""Fast C# compile check WITHOUT opening Unity (uses Unity's own Roslyn + the
compiler response files Unity wrote in Unity/Library/Bee).

    python -I tools/cs_check.py            # check runtime (editor+Android player) and editor scripts
Prints compiler errors (warnings hidden unless -w). Exit 1 on errors.
Scripts: everything under Unity/Assets (excluding Editor folders) = Assembly-CSharp,
Editor folders = Assembly-CSharp-Editor. Do NOT add .asmdef files.
NetworkBehaviour RPC IL post-processing is not run here (types/syntax only).
If a NEW package was added, Unity must import once before this sees it.
"""
import os, sys, glob, subprocess, re, tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
U = os.path.join(ROOT, "Unity")
ED = "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Data/DotNetSdk"
DOTNET = os.path.join(ED, "dotnet.exe")
CSC = glob.glob(os.path.join(ED, "sdk", "*", "Roslyn", "bincore", "csc.dll"))[0]

def newest(pattern):
    c = glob.glob(os.path.join(U, "Library", "Bee", "artifacts", pattern))
    return max(c, key=os.path.getmtime) if c else None

def sources():
    rt, ed = [], []
    for p in glob.glob(os.path.join(U, "Assets", "**", "*.cs"), recursive=True):
        rel = os.path.relpath(p, U).replace("\\", "/")
        (ed if "/Editor/" in "/" + rel else rt).append(rel)
    return sorted(rt), sorted(ed)

def run(rsp_in, files, out_dll, replace_ref=None, warn=False, player=False):
    lines = open(rsp_in, encoding="utf-8").read().splitlines()
    if player:  # simulate an Android player build: no UnityEditor, no editor-only defines
        lines = [l for l in lines if not (l.startswith("-r:") and ("UnityEditor" in l or ".Editor" in l or "/Editor/" in l.split("Data/")[-1]))]
        lines = [l for l in lines if not (l.startswith("-define:UNITY_EDITOR") or l.startswith("-define:UNITY_STANDALONE") or l.startswith("-define:PLATFORM_STANDALONE"))]
        lines += ["-define:UNITY_ANDROID", "-define:PLATFORM_ANDROID", "-define:ENABLE_IL2CPP", "-define:UNITY_ANDROID_API"]
    keep = []
    for l in lines:
        if l.startswith('"') and l.endswith('.cs"'):
            continue
        if l.startswith("-out:") or l.startswith("-refout:") or l.startswith("-doc:"):
            continue
        if l.startswith("-generatedfilesout") or l.startswith("-analyzerconfig") or l.startswith("-additionalfile"):
            continue
        if replace_ref and l.startswith("-r:") and re.search(r'Assembly-CSharp(.ref)?.dll"?$', l):
            l = f'-r:"{replace_ref}"'
        keep.append(l)
    keep.append(f'-out:"{out_dll}"')
    keep += [f'"{f}"' for f in files]
    fd, rsp = tempfile.mkstemp(suffix=".rsp"); os.close(fd)
    open(rsp, "w", encoding="utf-8").write("\n".join(keep))
    r = subprocess.run([DOTNET, "exec", CSC, "/nostdlib", "/noconfig", "/shared", "@" + rsp],
                       cwd=U, capture_output=True, text=True, encoding="utf-8", errors="replace")
    os.remove(rsp)
    out = [l for l in (r.stdout + r.stderr).splitlines() if l.strip()]
    errs = [l for l in out if ": error " in l]
    shown = errs + ([l for l in out if ": warning " in l] if warn else [])
    seen = set()
    for l in shown:
        if l not in seen:
            seen.add(l); print("   ", l)
    return len(errs)

def main():
    warn = "-w" in sys.argv
    rt, ed = sources()
    tmp = os.path.join(tempfile.gettempdir(), "hh_cs_check"); os.makedirs(tmp, exist_ok=True)
    total = 0
    e_rt = newest("*E.dag/Assembly-CSharp.rsp")
    e_ed = newest("*E.dag/Assembly-CSharp-Editor.rsp")
    rt_dll = os.path.join(tmp, "Assembly-CSharp.dll")
    print(f"[cs_check] runtime (editor defines): {len(rt)} files"); n = run(e_rt, rt, rt_dll, warn=warn); total += n
    print(f"[cs_check] runtime (Android player: no UnityEditor)"); total += run(e_rt, rt, os.path.join(tmp, "p.dll"), warn=warn, player=True)
    if n == 0:
        print(f"[cs_check] editor: {len(ed)} files"); total += run(e_ed, ed, os.path.join(tmp, "Assembly-CSharp-Editor.dll"), replace_ref=rt_dll, warn=warn)
    else:
        print("[cs_check] editor check skipped (runtime has errors)")
    print("[cs_check] OK" if total == 0 else f"[cs_check] {total} error(s)")
    sys.exit(1 if total else 0)

if __name__ == "__main__":
    main()
