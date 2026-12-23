"""net/loop owner: automated multiplayer smoke test (no Unity editor needed).

Runs the Windows development build made by NetBuilder.BuildWindowsSmoke() headless:
    python -I tools/net_smoke.py [full|death|solo|loop|redlight ...] [--dest greybox|lasttrain|alley] [--variants a,b] [--timeout 600]
full     : practice run, host + client; client downed by the breaker sparks and revived by the host, both brake together.
death    : practice run, host + client; client stays in car 6, is left behind, becomes a Shade and pings; host finishes alone.
solo     : practice run, one solo instance.
loop     : CAMPAIGN, host + client: Title -> hub (dawn, host ends the day, dusk) -> both vote the Last Train Lantern ->
           greybox trial (full script) -> result -> host "On to dawn" -> hub dawn of day 2 (Grace tick) -> quit.
redlight : CAMPAIGN, solo with Grace 1: waits for dawn instead of a trial -> Grace 0 -> red light -> death -> everyone
           lost -> host begins again -> new survivor at the next dawn -> quit.
opening  : CAMPAIGN with the story opening (director, docs/STORY.md), solo: cold open -> wake -> explore (bot looks, switches
           camera, reads the phone) -> the figure (bot crouches) -> the night broadcast -> dusk -> vote -> Last Train ->
           the broadcast's verdict -> dawn of day 2 (survivor count, chapter 2 card) -> quit.
opening2 : the same with host + client (both play the opening; one phone read counts for the group).
skip     : CAMPAIGN, solo, opening on: the host skips at the Wake beat -> straight to dusk -> one night -> quit.
Add --capture <dir> to any scenario to run WINDOWED (not headless) with -hh-capture: a screenshot at every key moment.
Logs: C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/loop/smoke_<scenario>_{host,client,solo}.log
"""
import os, sys, subprocess, time, re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TMP = os.environ.get("HH_NET_TMP", "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/loop")
EXE = os.path.join(os.environ.get("HH_SMOKE_DIR", TMP + "/winbuild"), "HollowHours.exe")
SCENARIOS = ("full", "death", "solo", "loop", "redlight", "opening", "opening2", "skip")
STORY = ("opening", "opening2", "skip")

# log lines that must appear (in any instance's log) for a scenario to pass
REQUIRED = {
    "full": ["RESULT Cleared"],
    "death": ["RESULT Cleared", "SHADE"],
    "solo": ["RESULT Cleared"],
    "loop": ["DAWN day=1", "DUSK day=1", "CHOSEN night 1: thread_02_last_train", "campaign=True", "RESULT Cleared",
             "night over -> dawn", "DAWN day=2 tick=True", "LOOP RESULT"],
    "opening": ["prologue begins", "beat ColdOpen -> Wake", "beat Wake -> Explore", "story camera on (wake)", "phone read by client",
                "coach done: Move", "coach done: Interact", "explore ends", "beat Explore -> Watcher", "watcher at", "coach done: Crouch",
                "beat Watcher -> Broadcast", "prologue done (played through)", "DUSK day=1", "CHOSEN night 1: thread_02_last_train",
                "house card Thread", "RESULT Cleared", "DAWN day=2 tick=True", "dawn broadcast day=2", "chapter card 2", "LOOP RESULT"],
    "opening2": ["prologue begins", "beat Wake -> Explore", "phone read by client", "beat Watcher -> Broadcast",
                 "prologue done (played through)", "DUSK day=1", "CHOSEN night 1: thread_02_last_train", "RESULT Cleared",
                 "DAWN day=2 tick=True", "dawn broadcast day=2", "LOOP RESULT"],
    "skip": ["prologue begins", "host skips the opening at Wake", "prologue done (skipped)", "DUSK day=1",
             "CHOSEN night 1: thread_02_last_train", "RESULT Cleared", "DAWN day=2 tick=True", "LOOP RESULT"],
    "redlight": ["CHOSEN night 1: wait for dawn", "DAWN day=2 tick=True", "grace 1->0", "RED LIGHT over", "DOOMED",
                 "died under the red light", "EVERYONE LOST", "begin again", "newSurvivor=True", "LOOP RESULT"],
}

def kill_strays(why):
    """Kill any HollowHours.exe started from this smoke build (left over from a hung or interrupted run)."""
    exe = os.path.normcase(os.path.abspath(EXE))
    try:
        out = subprocess.run(["powershell", "-NoProfile", "-Command",
                              "Get-Process HollowHours -ErrorAction SilentlyContinue | ForEach-Object { \"$($_.Id)|$($_.Path)\" }"],
                             capture_output=True, text=True, timeout=30).stdout
    except Exception as e:
        print(f"[smoke] could not list processes ({e})"); return
    for line in out.splitlines():
        pid, _, path = line.strip().partition("|")
        if pid.isdigit() and path and os.path.normcase(os.path.abspath(path)) == exe:
            print(f"[smoke] killing leftover HollowHours.exe pid {pid} ({why})")
            subprocess.run(["taskkill", "/F", "/T", "/PID", pid], capture_output=True, timeout=30)

def run(scen, dest, variants, timeout, capture=None):
    port = "7791"
    if capture:
        base = [EXE, "-screen-fullscreen", "0", "-screen-width", "1212", "-screen-height", "540", "-hh-bot", "-hh-quit", str(int(timeout))]
    else:
        base = [EXE, "-batchmode", "-nographics", "-hh-bot", "-hh-quit", str(int(timeout))]
    if scen in ("loop", "redlight") + STORY:
        # story runs keep an 8 s day: the chapter card goes up 4.8 s into the Day
        base += ["-hh-loop", "-hh-day", "8" if scen in STORY else "3", "-hh-scenario", "full"]
        if not capture or dest == "greybox": base += ["-hh-trial-scene", "greybox"]
        if scen == "redlight": base += ["-hh-nights", "2", "-hh-vote", "dawn", "-hh-grace", "1", "-hh-prologue", "skip"]
        else: base += ["-hh-nights", "1", "-hh-vote", "first"]
        if scen == "loop": base += ["-hh-prologue", "skip"]
        if scen in STORY: base += ["-hh-prologue", "play"]
        if scen == "skip": base += ["-hh-skip-at", "Wake"]
    else:
        base += ["-hh-scenario", scen, "-hh-dest", dest]
    if variants: base += ["-hh-variants", variants]
    kill_strays("before " + scen)
    logs, procs = [], []
    def launch(role, extra):
        log = os.path.join(TMP, f"smoke_{scen}_{role}.log")
        if os.path.exists(log): os.remove(log)
        logs.append((role, log))
        cap = ["-hh-capture", os.path.join(capture, role)] if capture else []
        procs.append(subprocess.Popen(base + ["-logFile", log, "-hh-name", role.capitalize()] + cap + extra,
                                      stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL))
    t0 = time.monotonic()
    if scen in ("solo", "redlight", "opening", "skip"):
        launch("solo", ["-hh-solo"])
    else:
        launch("host", ["-hh-host", "-hh-port", port, "-hh-wait", "2"])
        time.sleep(4)
        launch("client", ["-hh-join", "127.0.0.1", "-hh-port", port])
    # hard deadline per scenario: the in-game quit is at `timeout`; past timeout + 30 s everything is killed
    deadline = t0 + timeout + 30
    while any(p.poll() is None for p in procs) and time.monotonic() < deadline:
        time.sleep(2)
    for p in procs:
        if p.poll() is None:
            print(f"[smoke] {scen}: pid {p.pid} still running at the deadline: killing")
            p.kill()
            try: p.wait(timeout=15)
            except Exception: pass
    kill_strays("after " + scen)
    print(f"== {scen}: finished in {time.monotonic() - t0:.0f} s, exit codes {[p.returncode for p in procs]}")
    ok = True
    alltxt = ""
    for role, log in logs:
        txt = open(log, encoding="utf-8", errors="replace").read() if os.path.exists(log) else ""
        alltxt += txt
        lines = [l for l in txt.splitlines() if "[HH][" in l and "[HH][subtitle]" not in l]
        errs = [l for l in txt.splitlines() if re.search(r"(Exception|error CS|NullReference|\[Netcode\] .*error)", l, re.I)]
        print(f"\n---- {role}: {len(lines)} HH lines, {len(errs)} error lines ({log})")
        for l in lines: print("  ", l.strip()[:220])
        for l in errs[:25]: print("  !!", l.strip()[:220])
        if errs: ok = False
        if "RESULT" not in txt: ok = False
    missing = [r for r in REQUIRED.get(scen, []) if r not in alltxt]
    if missing: ok = False; print("\nmissing expected lines:", missing)
    print(f"\nSMOKE {scen}:", "PASS" if ok else "INCOMPLETE", flush=True)
    return ok

def main():
    # logs carry Japanese (subtitles, toasts): never crash printing them on a cp1252 console
    for stream in (sys.stdout, sys.stderr):
        try: stream.reconfigure(encoding="utf-8", errors="replace")
        except Exception: pass
    args = sys.argv[1:]
    scens = [a for a in args if a in SCENARIOS] or ["full"]
    dest = args[args.index("--dest") + 1] if "--dest" in args else "greybox"
    variants = args[args.index("--variants") + 1] if "--variants" in args else ""
    timeout = float(args[args.index("--timeout") + 1]) if "--timeout" in args else 600
    capture = args[args.index("--capture") + 1] if "--capture" in args else None
    if not os.path.exists(EXE):
        print("missing", EXE, "- run NetBuilder.BuildWindowsSmoke first (or set HH_SMOKE_DIR)"); sys.exit(2)
    os.makedirs(TMP, exist_ok=True)
    results = []
    for scen in scens:
        try: ok = run(scen, dest, variants, timeout, capture)
        except Exception as e:
            print(f"SMOKE {scen}: ERROR {e!r}"); kill_strays("error in " + scen); ok = False
        results.append((scen, ok))
    if len(results) > 1:
        print("\n== summary: " + ", ".join(f"{s} {'PASS' if ok else 'INCOMPLETE'}" for s, ok in results))
    print("\nSMOKE", "PASS" if all(ok for _, ok in results) else "INCOMPLETE")
    sys.exit(0 if all(ok for _, ok in results) else 1)

if __name__ == "__main__":
    main()
