"""net owner: automated multiplayer smoke test (no Unity editor needed).

Runs the Windows development build made by NetBuilder.BuildWindowsSmoke() headless:
    python -I tools/net_smoke.py [full|death|solo] [--dest greybox|lasttrain|alley] [--timeout 600]
full  : host + client; client is downed by the breaker sparks and revived by the host, both brake together.
death : host + client; client stays in car 6, is left behind, becomes a Shade and pings; host finishes alone.
solo  : one solo instance.
Logs: C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/net/smoke_<scenario>_{host,client}.log
"""
import os, sys, subprocess, time, re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TMP = os.environ.get("HH_NET_TMP", "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/net")
EXE = os.path.join(os.environ.get("HH_SMOKE_DIR", TMP + "/winbuild"), "HollowHours.exe")

def main():
    args = sys.argv[1:]
    scen = next((a for a in args if a in ("full", "death", "solo")), "full")
    dest = args[args.index("--dest") + 1] if "--dest" in args else "greybox"
    timeout = float(args[args.index("--timeout") + 1]) if "--timeout" in args else 600
    if not os.path.exists(EXE):
        print("missing", EXE, "- run NetBuilder.BuildWindowsSmoke first"); sys.exit(2)
    port = "7791"
    base = [EXE, "-batchmode", "-nographics", "-hh-bot", "-hh-scenario", scen, "-hh-dest", dest, "-hh-quit", str(int(timeout))]
    logs, procs = [], []
    def launch(role, extra):
        log = os.path.join(TMP, f"smoke_{scen}_{role}.log")
        if os.path.exists(log): os.remove(log)
        logs.append((role, log))
        procs.append(subprocess.Popen(base + ["-logFile", log, "-hh-name", role.capitalize()] + extra))
    if scen == "solo":
        launch("solo", ["-hh-solo"])
    else:
        launch("host", ["-hh-host", "-hh-port", port, "-hh-wait", "2"])
        time.sleep(4)
        launch("client", ["-hh-join", "127.0.0.1", "-hh-port", port])
    t0 = time.time()
    while any(p.poll() is None for p in procs) and time.time() - t0 < timeout + 30:
        time.sleep(2)
    for p in procs:
        if p.poll() is None: p.kill()
    print(f"== {scen}: finished in {time.time() - t0:.0f} s, exit codes {[p.returncode for p in procs]}")
    ok = True
    for role, log in logs:
        txt = open(log, encoding="utf-8", errors="replace").read() if os.path.exists(log) else ""
        lines = [l for l in txt.splitlines() if "[HH][" in l and "[HH][subtitle]" not in l]
        errs = [l for l in txt.splitlines() if re.search(r"(Exception|error CS|NullReference|\[Netcode\] .*error)", l, re.I)]
        print(f"\n---- {role}: {len(lines)} HH lines, {len(errs)} error lines ({log})")
        for l in lines: print("  ", l.strip()[:220])
        for l in errs[:25]: print("  !!", l.strip()[:220])
        if "RESULT" not in txt: ok = False
    print("\nSMOKE", "PASS" if ok else "INCOMPLETE")
    sys.exit(0 if ok else 1)

if __name__ == "__main__":
    main()
