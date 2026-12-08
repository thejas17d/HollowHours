"""Run a heavy command while holding a named machine-wide lock.

The laptop has 16 GB RAM, so Unity and Blender must not pile up.
Usage:  python -I tools/with_lock.py unity -- <command ...>
        python -I tools/with_lock.py blender -- <command ...>
Locks: 'unity' (any Unity.exe on the project) and 'blender' (any Blender run).
Waits (polling every 10 s) until the lock is free, runs the command, releases.
A lock older than 3 h whose owner PID is gone is treated as stale.
"""
import os, sys, time, json, subprocess, shutil

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LOCKDIR = os.path.join(ROOT, ".locks")

def pid_alive(pid):
    try:
        out = subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/NH"], capture_output=True, text=True).stdout
        return str(pid) in out
    except Exception:
        return True

def main():
    if "--" not in sys.argv or sys.argv.index("--") < 2:
        print(__doc__); sys.exit(2)
    name = sys.argv[1]
    cmd = sys.argv[sys.argv.index("--") + 1:]
    os.makedirs(LOCKDIR, exist_ok=True)
    path = os.path.join(LOCKDIR, name + ".lock")
    waited = 0
    while True:
        try:
            os.mkdir(path)
            break
        except FileExistsError:
            info = {}
            try:
                info = json.load(open(os.path.join(path, "owner.json")))
            except Exception:
                pass
            age = time.time() - info.get("t", time.time())
            if info and (not pid_alive(info.get("pid", 0)) or age > 3 * 3600 and not pid_alive(info.get("pid", 0))):
                print(f"[with_lock] removing stale lock {name} from {info}", flush=True)
                shutil.rmtree(path, ignore_errors=True)
                continue
            if waited % 60 == 0:
                print(f"[with_lock] waiting for '{name}' lock held by: {info.get('who','?')} ({int(age)} s)", flush=True)
            time.sleep(10); waited += 10
    try:
        json.dump({"pid": os.getpid(), "t": time.time(), "who": os.environ.get("HH_WHO", "?") + ": " + " ".join(cmd)[:200]},
                  open(os.path.join(path, "owner.json"), "w"))
        print(f"[with_lock] acquired '{name}' after {waited} s", flush=True)
        rc = subprocess.call(cmd)
    finally:
        shutil.rmtree(path, ignore_errors=True)
    sys.exit(rc)

if __name__ == "__main__":
    main()
