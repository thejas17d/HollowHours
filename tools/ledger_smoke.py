"""ledger owner: automated multiplayer test of THE LEDGER (台帳) with scripted bots (no Unity editor needed).

Runs the Windows development build (LedgerBuilder.BuildSmoke -> HH_SMOKE_DIR, default tmp/ledger/winbuild):
    python -I tools/ledger_smoke.py [clear|liar|caught|fail|solo|all] [--seed N] [--timeout 300] [--shots]
clear  : host + 2 clients, everyone honest (closed ledger: total hidden)      -> vault opens, no transfers, CLEAR
liar   : host + 2 clients, client index 1 tells its ward a smaller figure and over-declares by the same amount
         -> the total still balances, the vault opens, the liar takes Grace from the ward (transfer *->1), CLEAR
caught : same lie, but honest players search the room, pin evidence; the ward finds its true debt and accuses
         -> reckoning 1 is OVER, the liar is collected (downed), revived, plays straight -> reckoning 2 exact, CLEAR
fail   : host + 2 clients write absurd lines three times -> three bad reckonings, books closed, FAIL
solo   : one human + 3 NPCs; an NPC lies about the human's debt; the bot finds the paper, accuses, the NPC confesses, CLEAR
Every run also checks SECRECY: each client log shows only its own private papers (one 'self=' index) and no client other
than the host logs the deal. --shots runs the host windowed and saves UI screenshots to art/renders/ledger/.
Logs: C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/ledger/smoke_<scenario>_<role>.log
"""
import os, sys, subprocess, time, re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TMP = os.environ.get("HH_LEDGER_TMP", "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/ledger")
EXE = os.path.join(os.environ.get("HH_SMOKE_DIR", TMP + "/winbuild"), "HollowHours.exe")
SHOTS = os.path.join(ROOT, "art", "renders", "ledger")
SCENARIOS = ("clear", "liar", "caught", "fail", "solo")
VARIANT = {"clear": "closed", "liar": "open", "caught": "open", "fail": "open", "solo": "open"}

def check(scen, logs):
    """Returns (ok, notes). logs: {role: text}."""
    notes, ok = [], True
    host = logs.get("host") or logs.get("solo") or ""
    alltxt = "".join(logs.values())
    reck = re.findall(r"RECKON round (\d+): sum=(\d+) target=(\d+) exact=(\w+) lines=\[([^\]]*)\] collected=\[([^\]]*)\]", host)
    settle = re.findall(r"SETTLE transfers=\[([^\]]*)\]", host)
    results = re.findall(r"RESULT (\w+) scenario=\w+ index=(-?\d+)", alltxt)
    def need(cond, what):
        nonlocal ok
        notes.append(("PASS " if cond else "FAIL ") + what)
        ok &= bool(cond)
    humans = 1 if scen == "solo" else 3
    need(len(results) == humans, f"{humans} bot RESULT line(s) (got {len(results)})")
    want = "Failed" if scen == "fail" else "Cleared"
    need(results and all(r[0] == want for r in results), f"every bot saw {want}: {[r[0] for r in results]}")
    need(len(reck) >= 1, f"at least one reckoning ({len(reck)})")
    if scen == "clear":
        need(reck and reck[0][3] == "True", "reckoning 1 exact")
        need(settle and settle[0].strip() == "", f"no transfers: {settle}")
    if scen == "liar":
        need(reck and reck[0][3] == "True", "balanced lie: reckoning 1 exact")
        need(settle and re.search(r"\d+->1:\d+", settle[0]), f"the liar (index 1) took Grace: {settle}")
        need("LIE:" in alltxt, "the liar bot lied")
        need(re.search(r"grace transfer \+\d", alltxt) and re.search(r"grace transfer -\d", alltxt), "Grace moved (+ and -) on the clients")
    if scen == "caught":
        need(len(reck) >= 2 and reck[0][3] == "False" and reck[0][5].strip() == "1", f"reckoning 1 failed, liar collected: {reck[:1]}")
        need(reck and reck[-1][3] == "True", "final reckoning exact")
        need("ACCUSE" in alltxt, "the ward accused the liar")
        need("pinned #" in alltxt, "evidence was pinned")
        need(re.search(r"DOWNED cause='[^']*'", host) or "collected client" in host, "the collection downed someone")
    if scen == "fail":
        need(len(reck) >= 2 and all(r[3] == "False" for r in reck), f"bad reckonings: {len(reck)}")
        need("Three reckonings failed" in alltxt or "No one was left" in alltxt or "books" in alltxt.lower(), "books closed")
    if scen == "solo":
        need(re.search(r"accuse 0->\d+: Confessed", host), "the NPC liar confessed under evidence")
        need(reck and reck[-1][3] == "True", "final reckoning exact")
    # secrecy
    for role, txt in logs.items():
        selves = set(re.findall(r"private received: self=(\d+)", txt))
        need(len(selves) <= 1, f"{role}: only its own papers arrived (self={sorted(selves)})")
        if role.startswith("client"):
            need(" deal " not in txt and "[HH][ledger] t=" in txt and not re.search(r"\[HH\]\[ledger\] t=\S+ deal", txt), f"{role}: never saw the deal")
    errs = [l for t in logs.values() for l in t.splitlines() if re.search(r"(Exception|NullReference|\[Netcode\] .*error)", l)]
    need(not errs, f"no exceptions ({len(errs)})")
    for l in errs[:15]: notes.append("   !! " + l.strip()[:200])
    return ok, notes

def run(scen, seed, timeout, shots):
    if not os.path.exists(EXE):
        print("missing", EXE, "- run LedgerBuilder.BuildSmoke first"); sys.exit(2)
    os.makedirs(TMP, exist_ok=True)
    port = str(7811 + SCENARIOS.index(scen))
    base = [EXE, "-hh-bot", "-hh-quit", str(int(timeout)), "-hh-scenario", scen, "-hh-dest", "masks_03_ledger",
            "-hh-ledger-seed", str(seed), "-hh-ledger-variant", VARIANT[scen], "-hh-ledger-fast"]
    headless = ["-batchmode", "-nographics"]
    logs, procs = {}, []
    def launch(role, extra, windowed=False):
        log = os.path.join(TMP, f"smoke_{scen}_{role}.log")
        if os.path.exists(log): os.remove(log)
        logs[role] = log
        args = base + (["-screen-fullscreen", "0", "-screen-width", "1212", "-screen-height", "540", "-hh-shots", SHOTS] if windowed else headless)
        procs.append(subprocess.Popen(args + ["-logFile", log, "-hh-name", role.capitalize()] + extra))
    if scen == "solo":
        launch("solo", ["-hh-solo"], windowed=shots)
    else:
        launch("host", ["-hh-host", "-hh-port", port, "-hh-wait", "3"], windowed=shots)
        time.sleep(4)
        launch("client1", ["-hh-join", "127.0.0.1", "-hh-port", port])
        time.sleep(1.5)
        launch("client2", ["-hh-join", "127.0.0.1", "-hh-port", port])
    t0 = time.time()
    while any(p.poll() is None for p in procs) and time.time() - t0 < timeout + 30:
        time.sleep(2)
    for p in procs:
        if p.poll() is None: p.kill()
    texts = {r: (open(l, encoding="utf-8", errors="replace").read() if os.path.exists(l) else "") for r, l in logs.items()}
    print(f"\n==== {scen} (seed {seed}): {time.time() - t0:.0f} s, exit codes {[p.returncode for p in procs]}")
    for role, txt in texts.items():
        lines = [l for l in txt.splitlines() if ("[HH][ledger" in l or "[HH][vitals]" in l) and "subtitle" not in l]
        print(f"---- {role}: {len(lines)} ledger lines ({logs[role]})")
        for l in lines[:400]: print("   ", l.strip()[:230])
    ok, notes = check(scen, texts)
    print(f"---- verdict {scen}:")
    for n in notes: print("   ", n)
    print(f"==== {scen}: {'PASS' if ok else 'FAIL'}")
    return ok

def main():
    a = sys.argv[1:]
    seed = int(a[a.index("--seed") + 1]) if "--seed" in a else 11
    timeout = float(a[a.index("--timeout") + 1]) if "--timeout" in a else 300
    shots = "--shots" in a
    which = [s for s in a if s in SCENARIOS + ("all",)] or ["clear"]
    todo = list(SCENARIOS) if "all" in which else which
    res = {s: run(s, seed, timeout, shots) for s in todo}
    print("\nSUMMARY", " ".join(f"{s}={'PASS' if v else 'FAIL'}" for s, v in res.items()))
    sys.exit(0 if all(res.values()) else 1)

if __name__ == "__main__":
    main()
