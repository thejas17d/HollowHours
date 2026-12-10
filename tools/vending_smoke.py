"""Vending (glass_02_vending) smoke tests — owned by vending.

    python -I tools/vending_smoke.py build                  # Unity: VendingBuilder.BuildAll, then VendingBuilder.BuildWindowsBot (needs >= 4 GB free RAM; takes the unity lock)
    python -I tools/vending_smoke.py player                 # only the Windows player (VendingBuilder.BuildWindowsBot)
    python -I tools/vending_smoke.py run [scenario ...]     # run scenarios on the Windows build (default: clear fail coop)
    python -I tools/vending_smoke.py shots                  # windowed solo clear run that saves room / machine panel / can-inspect screenshots
    python -I tools/vending_smoke.py report                 # re-evaluate the existing logs only

Scenarios (VendingBot, -hh-vd-scenario):
    clear   solo: buys the whole order through the machine panel, takes and reads every can, finds a hidden coin -> CLEAR
    fail    solo: wrong can -> gas + haze, second wrong can, vent, third wrong can, stands in the gas -> downed -> FAIL
    coop    host + client: starter clue split over both, they alternate purchases -> CLEAR
Logs: logs/vd_<scenario>_<role>.log. Evidence: <tmp>/vending/smoke_evidence.txt
"""
import os, re, subprocess, sys, time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TMP = "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/vending"
BUILD = os.environ.get("HH_SMOKE_DIR", TMP + "/winbuild")
EXE = os.path.join(BUILD, "HollowHours.exe")
UNITY = "C:/Program Files/Unity/Hub/Editor/6000.6.12f1/Editor/Unity.exe"
LOGS = os.path.join(ROOT, "logs")
SHOTS = os.path.join(ROOT, "art", "renders", "vending")

# scenario -> (roles, timeout s, extra args, expected checks, expected result)
SCEN = {
    "clear": (["solo"], 420, ["-hh-vd-seed", "1207"],
              ["starter_can", "starter_unique", "buy_1", "take_1", "can_1_carries_next_clue", "clue_2_unique", "buy_2", "buy_3", "buy_4"], "Cleared"),
    "fail":  (["solo"], 360, ["-hh-vd-seed", "77", "-hh-vd-timelimit", "240"],
              ["starter_can", "wrong_can_gas", "haze_rises", "vent_runs", "gas_downs"], "Failed"),
    "coop":  (["host", "client"], 480, ["-hh-vd-seed", "1001"],
              ["starter_can", "starter_fragment_ambiguous", "starter_all_fragments_dealt", "buy_1", "buy_2", "buy_3", "buy_4", "buy_5"], "Cleared"),
}
ORDER = ["clear", "fail", "coop"]
EVIDENCE = [
    re.compile(r"\[HH\]\[vdbot\]"),
    re.compile(r"\[HH\]\[vending\]"),
    re.compile(r"\[HH\]\[trial\]"),
    re.compile(r"\[HH\]\[vitals\]"),
    re.compile(r"(Exception|NullReference|\[Error\])"),
]


def free_gb():
    out = subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory"],
                         capture_output=True, text=True).stdout
    try:
        return int(out.strip()) / 1048576.0
    except ValueError:
        return 0.0


def unity(method, log, extra_env=None):
    env = dict(os.environ, HH_WHO="vending", HH_BAKE_QUALITY=os.environ.get("HH_BAKE_QUALITY", "draft"), HH_SMOKE_DIR=BUILD)
    if extra_env:
        env.update(extra_env)
    cmd = [sys.executable, "-I", os.path.join(ROOT, "tools", "with_lock.py"), "unity", "--", UNITY, "-batchmode", "-quit",
           "-projectPath", os.path.join(ROOT, "Unity"), "-executeMethod", method, "-logFile", os.path.join(LOGS, log)]
    print("[vd-smoke] unity", method, "->", log, flush=True)
    rc = subprocess.run(cmd, env=env, cwd=ROOT).returncode
    for l in open(os.path.join(LOGS, log), encoding="utf-8", errors="replace"):
        if "[Vending]" in l or "error CS" in l or "Exception" in l or "[NetBuilder]" in l:
            print("   ", l.rstrip()[:240])
    return rc


def need_ram():
    g = free_gb()
    if g < 4.0:
        print(f"[vd-smoke] only {g:.2f} GB free RAM (< 4 GB) - not starting Unity")
        return False
    return True


def build():
    if not need_ram():
        return 3
    rc = unity("HollowHours.EditorTools.VendingBuilder.BuildAll", "vd_build.log")
    if rc != 0:
        return rc
    return player()


def player():
    if not need_ram():
        return 3
    return unity("HollowHours.EditorTools.VendingBuilder.BuildWindowsBot", "vd_player.log")


def run_scenario(name, port, windowed=False):
    roles, timeout, extra, _, _ = SCEN[name]
    gfx = ["-screen-width", "1600", "-screen-height", "720", "-screen-fullscreen", "0", "-hh-vd-shots", SHOTS] if windowed else ["-batchmode", "-nographics"]
    base = [EXE] + gfx + ["-hh-dest", "Vending", "-hh-vd-scenario", name, "-hh-quit", str(timeout)] + extra
    procs = []
    for role in roles:
        log = os.path.join(LOGS, f"vd_{name}{'_shots' if windowed else ''}_{role}.log")
        if os.path.exists(log):
            os.remove(log)
        r = {"solo": ["-hh-solo"],
             "host": ["-hh-host", "-hh-port", str(port), "-hh-wait", str(len(roles))],
             "client": ["-hh-join", "127.0.0.1", "-hh-port", str(port)]}[role]
        procs.append(subprocess.Popen(base + r + ["-logFile", log, "-hh-name", role.capitalize()]))
        if role == "host":
            time.sleep(4)
    t0 = time.time()
    while any(p.poll() is None for p in procs) and time.time() - t0 < timeout + 40:
        time.sleep(2)
    for p in procs:
        if p.poll() is None:
            p.kill()
    print(f"[vd-smoke] {name}: finished in {time.time() - t0:.0f}s exit={[p.returncode for p in procs]}", flush=True)


def evaluate(name, out):
    roles, _, _, want, result = SCEN[name]
    checks, results, evidence = {}, [], []
    for role in roles:
        log = os.path.join(LOGS, f"vd_{name}_{role}.log")
        if not os.path.exists(log):
            evidence.append(f"  [{role}] NO LOG")
            continue
        for l in open(log, encoding="utf-8", errors="replace"):
            l = l.rstrip()
            m = re.search(r"CHECK (\w+) (PASS|FAIL)(.*)", l)
            if m:
                checks.setdefault(m.group(1), []).append((m.group(2), f"[{role}]{m.group(3)}"))
            m = re.search(r"\[vdbot\].*RESULT (\w+)", l)
            if m:
                results.append(m.group(1))
            if any(rx.search(l) for rx in EVIDENCE):
                evidence.append(f"  [{role}] {l[:260]}")
    ok, lines = True, [f"== {name}"]
    for c in want:
        got = checks.get(c)
        passed = bool(got) and all(s == "PASS" for s, _ in got)
        ok &= passed
        lines.append(f"  {'PASS' if passed else 'FAIL'} {c}{'' if got else ' (not reached)'}{(' ' + got[0][1]) if got else ''}")
    for c, got in checks.items():
        if c not in want:
            bad = [g for g in got if g[0] != "PASS"]
            ok &= not bad
            lines.append(f"  {'info' if not bad else 'FAIL'} {c}: {got[0][0]}{got[0][1]}")
    r_ok = bool(results) and all(r == result for r in results)
    ok &= r_ok
    lines.append(f"  {'PASS' if r_ok else 'FAIL'} result {results} (want {result})")
    lines.append(f"  => {'PASS' if ok else 'FAIL'}")
    print("\n".join(lines), flush=True)
    out.write("\n".join(lines) + "\n  evidence:\n" + "\n".join(evidence[:300]) + "\n\n")
    return ok


def report(names):
    os.makedirs(TMP, exist_ok=True)
    allok = True
    with open(os.path.join(TMP, "smoke_evidence.txt"), "w", encoding="utf-8") as out:
        for n in names:
            allok &= evaluate(n, out)
    print("VENDING SMOKE", "PASS" if allok else "FAIL")
    return 0 if allok else 1


def main():
    os.makedirs(LOGS, exist_ok=True)
    cmd = sys.argv[1] if len(sys.argv) > 1 else "run"
    names = [a for a in sys.argv[2:] if a in SCEN] or ORDER
    if cmd == "build":
        return build()
    if cmd == "player":
        return player()
    if cmd == "report":
        return report(names)
    if cmd == "shots":
        os.makedirs(SHOTS, exist_ok=True)
        run_scenario("clear", 7790, windowed=True)
        print("[vd-smoke] screenshots:", [f for f in os.listdir(SHOTS) if f.startswith("vd_")])
        return 0
    if not os.path.exists(EXE):
        print("[vd-smoke] no build at", EXE, "- run: python -I tools/vending_smoke.py build")
        return 2
    for i, n in enumerate(names):
        run_scenario(n, 7780 + i)
    return report(names)


if __name__ == "__main__":
    sys.exit(main())
