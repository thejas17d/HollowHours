"""Car Park (iron_02_car_park) smoke tests — owned by carpark-logic.

    python -I tools/carpark_smoke.py build                 # Unity: CarParkLogicBuilder.BuildAll + BuildSmoke (needs >= 4 GB free RAM, takes the unity lock)
    python -I tools/carpark_smoke.py run [scenario ...]    # run scenarios on the Windows smoke build (default: all)
    python -I tools/carpark_smoke.py report                # re-evaluate the existing logs only

Scenarios (CarParkBot, -hh-cp-scenario):
    sprint      solo: sprint behind the hunter -> heard, chased, downed, it disengages; bleed-out -> FAIL path
    crouch      solo: crouch to 4 m behind the hunter, wait, leave -> never noticed
    alarm       solo: trip a car alarm two decks above the hunter -> it comes to the car
    throw       solo: throw a can past the hunter -> it investigates the impact
    fuses       solo, no hunter: 4 fuses -> panel -> shutter -> escape -> CLEAR path
    downrevive  host + client: client is downed, hunter disengages, host revives it
    coop        host + client, live hunter: split the fuses, deliver, escape

Logs: logs/cp_<scenario>_<role>.log. Evidence summary: <tmp>/carpark-logic/smoke_evidence.txt
"""
import os, re, subprocess, sys, time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TMP = "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/carpark-logic"
BUILD = os.environ.get("HH_CP_BUILD_DIR", TMP + "/winbuild")
EXE = os.path.join(BUILD, "HollowHours.exe")
UNITY = "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Unity.exe"
LOGS = os.path.join(ROOT, "logs")

# scenario -> (roles, timeout s, expected checks, expected result or None)
SCEN = {
    "sprint":     (["solo"], 240, ["sprint_heard", "sprint_chased", "sprint_downed", "hunter_disengaged"], "Failed"),
    "crouch":     (["solo"], 150, ["crouch_unnoticed", "crouch_steps_silent"], None),
    "alarm":      (["solo"], 220, ["alarm_triggered", "alarm_lured", "alarm_hunter_arrived"], None),
    "throw":      (["solo"], 200, ["throw_pickup", "throw_lured", "throw_not_seen"], None),
    "fuses":      (["solo"], 560, ["fuses_delivered", "shutter_opening", "escaped"], "Cleared"),
    "downrevive": (["host", "client"], 240, ["bait_downed", "hunter_left_downed", "revive_done", "bait_revived"], None),
    "coop":       (["host", "client"], 600, ["fuses_delivered", "shutter_opening", "escaped"], "Cleared"),
}
ORDER = ["fuses", "sprint", "crouch", "alarm", "throw", "downrevive", "coop"]

EVIDENCE = [
    re.compile(r"\[HH\]\[cpbot\].*(CHECK|RESULT|noise reports|going|throwing|reviving|teammate|delivering|panel)"),
    re.compile(r"\[HH\]\[hunter\]"),
    re.compile(r"\[HH\]\[carpark\]"),
    re.compile(r"\[HH\]\[noise\]"),
    re.compile(r"(Exception|NullReference|error CS|\[Error\])"),
]


def free_gb():
    out = subprocess.run(["powershell", "-NoProfile", "-Command",
                          "(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory"], capture_output=True, text=True).stdout
    try:
        return int(out.strip()) / 1048576.0
    except ValueError:
        return 0.0


def unity(method, log):
    env = dict(os.environ, HH_WHO="carpark-logic")
    cmd = [sys.executable, "-I", os.path.join(ROOT, "tools", "with_lock.py"), "unity", "--", UNITY, "-batchmode", "-quit",
           "-projectPath", os.path.join(ROOT, "Unity"), "-executeMethod", method, "-logFile", os.path.join(LOGS, log)]
    print("[cp-smoke] unity", method, "->", log, flush=True)
    r = subprocess.run(cmd, env=env, cwd=ROOT)
    return r.returncode


def build():
    g = free_gb()
    if g < 4.0:
        print(f"[cp-smoke] only {g:.2f} GB free RAM (< 4 GB) - not starting Unity")
        return 3
    rc = unity("HollowHours.EditorTools.CarParkLogicBuilder.BuildAll", "cp_build.log")
    for l in open(os.path.join(LOGS, "cp_build.log"), encoding="utf-8", errors="replace"):
        if "[CarParkLogic]" in l or "error CS" in l or "Exception" in l:
            print("   ", l.rstrip())
    if rc != 0:
        return rc
    g = free_gb()
    if g < 4.0:
        print(f"[cp-smoke] only {g:.2f} GB free RAM - build the player later")
        return 3
    rc = unity("HollowHours.EditorTools.CarParkLogicBuilder.BuildSmoke", "cp_smokebuild.log")
    for l in open(os.path.join(LOGS, "cp_smokebuild.log"), encoding="utf-8", errors="replace"):
        if "[CarParkLogic]" in l or "error CS" in l:
            print("   ", l.rstrip())
    return rc


def run_scenario(name, port):
    roles, timeout, _, _ = SCEN[name]
    base = [EXE, "-batchmode", "-nographics", "-hh-dest", "CarPark_Greybox", "-hh-cp-scenario", name, "-hh-quit", str(timeout)]
    procs = []
    for role in roles:
        log = os.path.join(LOGS, f"cp_{name}_{role}.log")
        if os.path.exists(log):
            os.remove(log)
        extra = {"solo": ["-hh-solo"],
                 "host": ["-hh-host", "-hh-port", str(port), "-hh-wait", str(len(roles))],
                 "client": ["-hh-join", "127.0.0.1", "-hh-port", str(port)]}[role]
        procs.append(subprocess.Popen(base + extra + ["-logFile", log, "-hh-name", role.capitalize()]))
        if role == "host":
            time.sleep(4)
    t0 = time.time()
    while any(p.poll() is None for p in procs) and time.time() - t0 < timeout + 40:
        time.sleep(2)
    for p in procs:
        if p.poll() is None:
            p.kill()
    print(f"[cp-smoke] {name}: finished in {time.time() - t0:.0f}s exit={[p.returncode for p in procs]}", flush=True)


def evaluate(name, out):
    roles, _, want, result = SCEN[name]
    checks, results, evidence = {}, [], []
    for role in roles:
        log = os.path.join(LOGS, f"cp_{name}_{role}.log")
        if not os.path.exists(log):
            evidence.append(f"  [{role}] NO LOG")
            continue
        for l in open(log, encoding="utf-8", errors="replace"):
            l = l.rstrip()
            m = re.search(r"CHECK (\w+) (PASS|FAIL)(.*)", l)
            if m:
                checks.setdefault(m.group(1), []).append((m.group(2), f"[{role}]{m.group(3)}"))
            m = re.search(r"RESULT (\w+)", l)
            if m and "[cpbot]" in l:
                results.append(m.group(1))
            if any(rx.search(l) for rx in EVIDENCE):
                evidence.append(f"  [{role}] {l[:260]}")
    ok = True
    lines = [f"== {name}"]
    for c in want:
        got = checks.get(c)
        passed = bool(got) and all(s == "PASS" for s, _ in got)
        ok &= passed
        lines.append(f"  {'PASS' if passed else 'FAIL'} {c}{'' if got else ' (not reached)'}{(' ' + got[0][1]) if got else ''}")
    for c, got in checks.items():
        if c not in want:
            lines.append(f"  info {c}: {got}")
    if result:
        r_ok = bool(results) and all(r == result for r in results)
        ok &= r_ok
        lines.append(f"  {'PASS' if r_ok else 'FAIL'} result {results} (want {result})")
    else:
        lines.append(f"  info result {results}")
    lines.append(f"  => {'PASS' if ok else 'FAIL'}")
    print("\n".join(lines), flush=True)
    out.write("\n".join(lines) + "\n  evidence:\n" + "\n".join(evidence[:400]) + "\n\n")
    return ok


def main():
    args = sys.argv[1:]
    os.makedirs(LOGS, exist_ok=True)
    os.makedirs(TMP, exist_ok=True)
    if not args or args[0] not in ("build", "run", "report"):
        print(__doc__)
        return 2
    if args[0] == "build":
        return build()
    names = [a for a in args[1:] if a in SCEN] or ORDER
    if args[0] == "run":
        if not os.path.exists(EXE):
            print("[cp-smoke] no build at", EXE, "- run 'build' first")
            return 2
        for i, n in enumerate(names):
            run_scenario(n, 7790 + i)
    passed = 0
    with open(os.path.join(TMP, "smoke_evidence.txt"), "w", encoding="utf-8") as out:
        for n in names:
            passed += evaluate(n, out)
    print(f"[cp-smoke] {passed}/{len(names)} scenarios passed; evidence -> {TMP}/smoke_evidence.txt")
    return 0 if passed == len(names) else 1


if __name__ == "__main__":
    sys.exit(main())
