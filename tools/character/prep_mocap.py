"""Cut the mocap clips the survivors use into clean 30 fps BVH files (in art/anim/bvh/), plus a JSON manifest.

    python -I tools/character/prep_mocap.py [--sheets]      (needs fetch_character_assets.py first)

Sources: 100STYLE (CC BY 4.0, BVH, 60 fps) and the CMU mocap database (ASF/AMC, 120 fps, converted here).
Loops were chosen with mocap.find_cycle (straight heading, closed pose, steady speed); the frame windows below are
its results (30 fps frames, relative to the 100STYLE Frame_Cuts start for that clip), so the build is deterministic.
Run with --search to recompute the windows marked 'auto'.
Then tools/blender/character/convert_anims.py turns each BVH into an FBX for Unity (Humanoid).
"""
import os, sys, csv, json, math
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mocap as M
import numpy as np

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
DL = os.path.join(ROOT, "art", "anim", "dl")
OUT = os.path.join(ROOT, "art", "anim", "bvh")
FPS = 30

# name: (source, kind, args)
#   source "100:<Style>_<CODE>" or "cmu:<subj>_<trial>"
#   kind "loop": (a, b) 30 fps frames  |  "auto": (want_dir_deg or None, min_len, max_len)  |  "range": (t0, t1) seconds
CLIPS = {
    "Idle":         ("100:Neutral_ID",  "auto",  (None, 90, 150)),
    "IdleTense":    ("100:Followed_ID", "auto", (None, 90, 150)),  # wave 2: InTheDark groped forward with one arm
    "IdleLook":     ("cmu:77_04",       "range", (0.5, 3.5)),
    "Walk_F":       ("cmu:07_01",       "loop",  (0, 32)),
    "Walk_B":       ("cmu:09_12",       "loop",  (374, 409)),
    "Strafe_L":     ("100:Neutral_SR",  "loop",  (108, 130)),
    "Strafe_R":     ("100:Neutral_SR",  "loop",  (1200, 1219)),
    "Run_F":        ("cmu:16_35",       "loop",  (0, 24)),
    "Run_B":        ("100:Neutral_BR",  "loop",  (2139, 2158)),
    "Sprint_F":     ("cmu:09_01",       "loop",  (0, 22)),
    "Crouch_Idle":  ("100:Crouched_ID", "auto",  (None, 90, 150)),
    "Crouch_F":     ("100:Crouched_FW", "loop",  (2685, 2718)),
    "Crouch_B":     ("100:Crouched_BW", "loop",  (2829, 2862)),
    "Crouch_L":     ("100:Crouched_SW", "loop",  (405, 433)),
    "Crouch_R":     ("100:Crouched_SW", "loop",  (2208, 2243)),
    # downed = on hands and knees (subject 111 idle): the knees give way (113_08 collapse, the blend into DownedIdle
    # lands the hands), hold, crawl (133_02 hands-and-knees cycle), get back up
    "GoDown":       ("cmu:113_08",      "range", (0.85, 2.1)),
    "DownedIdle":   ("cmu:111_03",      "loop",  (172, 191)),
    "Crawl":        ("cmu:133_02",      "loop",  (200, 230)),
    "GetUp":        ("cmu:111_06",      "range", (9.2, 10.8)),
    "LieProne":     ("cmu:140_01",      "range", (0.0, 1.6)),   # dead while downed: slump flat on the ground
    "WakeUp":       ("cmu:140_08",      "range", (0.0, 6.5)),
    "PullLever":    ("cmu:81_07",       "range", (0.6, 4.2)),
    # the Car Park hunter (strikes / hit come from Quaternius UAL; run = Sprint_F, look-around = IdleLook)
    "H_Idle":       ("100:Angry_ID",    "auto",  (None, 90, 150)),
    "H_Walk":       ("100:Angry_FW",    "loop",  (1606, 1632)),   # patrol, 1.71 m/s source
    "H_Search":     ("cmu:77_28",       "loop",  (320, 357)),     # careful walk, 0.96 m/s source
    "H_Turn":       ("cmu:69_16",       "range", (0.0, 1.9)),     # ~95 deg step turn on the spot (mirrored for the other side)
}
CRAWL_WINDOW = (0.0, 12.0)  # seconds of the Crawl source searched by --search
# Which part of a clip defines "forward" when the clip is turned to face +Z (default: the whole clip's mean facing).
# GoDown is aligned on its end and GetUp on its start, so both match the hands-and-knees DownedIdle / Crawl.
FACE_ON = {"GoDown": "start", "H_Turn": "start", "IdleLook": "start", "PullLever": "start", "GetUp": "start", "WakeUp": "end"}


def normalize(m, lh, rh, mode):
    """Turn the clip about Y so the character faces +Z (BVH space = Unity space after the FBX round trip) and put the
    start of the root path at x = z = 0. Unity then imports every clip with 'Based upon: Original' root settings."""
    f, _, _ = M.facing_and_velocity(m, lh, rh)
    k = max(1, min(m.n, 10))
    sel = f[:k] if mode == "start" else f[-k:] if mode == "end" else f
    d = sel.mean(0)
    yaw = math.atan2(d[0], d[2])
    R = M.ry(-yaw)
    m.rot[:, 0] = np.einsum("ab,fbc->fac", R, m.rot[:, 0])
    rp = m.root_pos.copy(); rp[:, 0] -= rp[0, 0]; rp[:, 2] -= rp[0, 2]
    m.root_pos = rp @ R.T
    # floor: lowest toe joint 3 cm above y = 0 (and no joint below 1.5 cm) -> Unity imports Y "Based upon: Original"
    pos, _ = m.fk()
    names = [j.name for j in m.joints]
    toes = [names.index(n) for n in ("LeftToe", "RightToe", "ltoes", "rtoes") if n in names]
    shift = 3.0 - float(pos[:, toes, 1].min())
    shift = max(shift, 1.5 - float(pos[..., 1].min()))
    m.root_pos[:, 1] += shift
    f2, _, _ = M.facing_and_velocity(m, lh, rh)
    a0 = math.degrees(math.atan2(f2[0, 0], f2[0, 2])); a1 = math.degrees(math.atan2(f2[-1, 0], f2[-1, 2]))
    return math.degrees(yaw), a0, a1, shift


def load(src):
    kind, name = src.split(":")
    if kind == "100":
        style, code = name.rsplit("_", 1)
        cuts = {r["STYLE_NAME"]: r for r in csv.DictReader(open(os.path.join(DL, "100STYLE", "Frame_Cuts.csv")))}
        m = M.read_bvh(os.path.join(DL, "100STYLE", style, f"{style}_{code}.bvh"))
        a, b = cuts[style].get(code + "_START"), cuts[style].get(code + "_STOP")
        if a and a != "N/A": m = m.slice(int(a), int(b))
        return m.resample(FPS), ("LeftHip", "RightHip")
    subj = name.split("_")[0]
    m = M.amc_to_motion(os.path.join(DL, "cmu", f"{subj}.asf"), os.path.join(DL, "cmu", f"{name}.amc"))
    return m.resample(FPS), ("lfemur", "rfemur")


def loop_phase(m, lh, disp):
    """Normalized time of the frame where the left foot leads furthest in the travel direction (left heel strike for
    forward clips). Unity gets it as the clip's cycle offset, so blended directions start in step."""
    d = np.array([disp[0], 0.0, disp[2]])
    if np.linalg.norm(d) < 1e-6: return 0.0
    d /= np.linalg.norm(d)
    pos, _ = m.fk()
    names = [j.name for j in m.joints]
    foot = names.index("LeftAnkle" if "LeftAnkle" in names else "lfoot")
    rel = pos[:, foot] - pos[:, 0]
    k = int(np.argmax(rel @ d))
    return round(k / max(1, m.n - 1), 3)


def main():
    os.makedirs(OUT, exist_ok=True)
    search = "--search" in sys.argv
    sheets = "--sheets" in sys.argv
    cache = {}; manifest = {}
    for clip, (src, kind, args) in CLIPS.items():
        if src not in cache: cache[src] = load(src)
        m, (lh, rh) = cache[src]
        if kind == "loop" and not search:
            a, b = args
        elif kind in ("auto", "loop"):
            want = args[0] if kind == "auto" else None
            lo, hi = (args[1], args[2]) if kind == "auto" else (20, 50)
            w0, w1 = 0, m.n
            if clip == "Crawl": w0, w1 = int(CRAWL_WINDOW[0] * FPS), int(CRAWL_WINDOW[1] * FPS)
            wd = math.radians(want) if want is not None else None
            a, b, score, spd = M.find_cycle(m, lh, rh, w0, w1, wd, lo, hi, step=2)
            print(f"  {clip}: auto window {a}-{b} score {score:.2f} speed {spd / 100:.2f} m/s")
        else:
            a, b = int(args[0] * FPS), min(m.n - 1, int(args[1] * FPS))
        cut = m.slice(a, b + 1)
        yaw, a0, a1, dy = normalize(cut, lh, rh, FACE_ON.get(clip, "mean"))
        path = os.path.join(OUT, clip + ".bvh")
        M.write_bvh(cut, path)
        f, v, _ = M.facing_and_velocity(cut, lh, rh)
        disp = cut.root_pos[-1] - cut.root_pos[0]; disp[1] = 0
        manifest[clip] = dict(source=src, frames=[a, b], fps=FPS, seconds=round((b - a) / FPS, 3), loop=kind != "range",
                              rig="cmu" if src.startswith("cmu") else "100style",
                              speed=round(float((disp ** 2).sum() ** 0.5) / 100 / max(1e-6, (b - a) / FPS), 3))
        if kind != "range" and manifest[clip]["speed"] > 0.1:
            manifest[clip]["phase"] = loop_phase(cut, lh, disp)
        print(f"{clip:12s} {src:18s} {a}-{b} ({manifest[clip]['seconds']} s) speed {manifest[clip]['speed']} m/s"
              f"  turned {yaw:+.0f} deg, facing start {a0:+.0f} end {a1:+.0f}, floor shift {dy:+.1f} cm")
        if sheets:
            M.stick_sheet(cut, os.path.join(OUT, clip + "_sheet.png"), 8, 140, clip)
    json.dump(manifest, open(os.path.join(OUT, "manifest.json"), "w"), indent=1)


if __name__ == "__main__":
    main()
