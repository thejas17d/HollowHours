"""Run a character Blender script headless, through the machine lock, with the isolated MPFB user folder.

    python -I tools/character/blender_char.py tools/blender/character/<script>.py [-- script args ...]

Equivalent to:
    BLENDER_USER_RESOURCES=art/character/blender_user HH_WHO=character \
    python -I tools/with_lock.py blender -- blender.exe -b --python-exit-code 1 --python <script> -- args
"""
import os, sys, subprocess

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
BLENDER = os.environ.get("HH_BLENDER", "C:/Program Files/Blender Foundation/Blender 4.5/blender.exe")


def main():
    if len(sys.argv) < 2:
        print(__doc__); sys.exit(2)
    script = os.path.abspath(sys.argv[1])
    rest = sys.argv[2:]
    if rest and rest[0] == "--": rest = rest[1:]
    env = dict(os.environ)
    env["BLENDER_USER_RESOURCES"] = os.path.join(ROOT, "art", "character", "blender_user")
    env.setdefault("HH_WHO", "character")
    cmd = [sys.executable, "-I", os.path.join(ROOT, "tools", "with_lock.py"), "blender", "--",
           BLENDER, "-b", "--python-exit-code", "1", "--python", script, "--"] + rest
    sys.exit(subprocess.call(cmd, env=env, cwd=ROOT))


if __name__ == "__main__":
    main()
