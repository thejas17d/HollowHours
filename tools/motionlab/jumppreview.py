"""Motion lab — jump preview without Unity (owner: feel).

Simulates PlayerMotor's jump (same gravity / fall multiplier / apex hang / standing anticipation as the C# defaults) and
poses the UAL skeleton the way HH_Survivor's state machine would (the derived clips of SurvivorControllerBuilder, crossfades
approximated by blending joint positions), then draws a stick-figure strip at 30 fps with the floor, so timing questions
(does the crouch end when the capsule leaves? are the legs reaching before touch-down?) can be judged before a Unity run.

Usage: python -I tools/motionlab/jumppreview.py --glb UAL1_Standard.glb [--out DIR]
"""
import os, sys, math, argparse
import numpy as np
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import glbclips as G
from PIL import Image, ImageDraw

# ---- PlayerMotor defaults (keep in sync with PlayerMotor.cs)
GRAV, FALL, HANG_V, HANG_K, H, DELAY = -18.0, 1.5, 1.0, 0.6, 0.75, 0.12
# ---- SurvivorControllerBuilder constants
ANT_FROM, LAND_MATCH, TAKEOFF, AIR_FROM = 0.30, 0.10, 0.08, 0.50
LIGHT_ABS, LIGHT_RISE, LIGHT_END = 0.07, 0.50, 0.95


def launch_speed():
    g = -GRAV; k = HANG_K
    hang_rise = HANG_V ** 2 / (2 * g * k)
    return math.sqrt(HANG_V ** 2 + 2 * g * (H - hang_rise))


def sim_motor(dt=1 / 60):
    """y(t) for a standing jump pressed at t=0."""
    out = []; t = 0.0; y = 0.0; vy = 0.0; air = False; landed_at = None
    while t < 1.6:
        if not air and t >= DELAY and landed_at is None:
            vy = launch_speed(); air = True
        if air:
            g = GRAV
            if vy < 0: g *= FALL
            if abs(vy) < HANG_V: g *= HANG_K
            v0 = vy; vy += g * dt; y += 0.5 * (v0 + vy) * dt
            if y <= 0: y = 0; air = False; landed_at = t; vy = 0
        out.append((t, y, vy, air)); t += dt
    return out, landed_at


class Clips:
    def __init__(self, glb):
        self.js, self.bin = G.load_glb(glb)
        self.nodes = self.js["nodes"]
        self.parent = {}
        for i, n in enumerate(self.nodes):
            for c in n.get("children", []): self.parent[c] = i
        self.rest = [(np.array(n.get("translation", [0, 0, 0]), float), np.array(n.get("rotation", [0, 0, 0, 1]), float),
                      np.array(n.get("scale", [1, 1, 1]), float)) for n in self.nodes]
        self.tracks = {}
        for a in self.js["animations"]:
            tr = {}; tmax = 0
            for ch in a["channels"]:
                s = a["samplers"][ch["sampler"]]
                tt = G.accessor(self.js, self.bin, s["input"])[:, 0]; vv = G.accessor(self.js, self.bin, s["output"])
                tmax = max(tmax, tt[-1]); tr[(ch["target"]["node"], ch["target"]["path"])] = (tt, vv)
            self.tracks[a["name"]] = (tr, tmax)
        skip = ("index", "middle", "pinky", "ring", "thumb", "leaf", "Armature", "Mannequin", "root")
        self.bones = [i for i, n in enumerate(self.nodes) if i in self.parent and not any(k in n.get("name", "") for k in skip)
                      and not any(k in self.nodes[self.parent[i]].get("name", "") for k in ("Armature", "Mannequin", "root"))
                      and "mesh" not in n]

    def pose(self, clip, t):
        tr, tmax = self.tracks[clip]
        W = G.world_all(self.nodes, self.parent, self.rest, tr, max(0, min(tmax, t)))
        return {i: W[i][:3, 3].copy() for i in self.bones + [self.parent[b] for b in self.bones]}


def lerp_pose(a, b, w):
    return {k: a[k] * (1 - w) + b[k] * w for k in a}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--glb", required=True)
    ap.add_argument("--out", default=os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "art", "renders", "feel", "clips"))
    args = ap.parse_args()
    os.makedirs(args.out, exist_ok=True)
    C = Clips(args.glb)
    motor, landed = sim_motor()
    anticip = ANT_FROM - LAND_MATCH
    speed = (anticip + TAKEOFF) / DELAY
    stand_len = anticip + AIR_FROM
    exit_t = (anticip + AIR_FROM - 0.05) / speed   # game seconds after press when JumpStand hands over to Air
    print(f"launch v0 {launch_speed():.2f} m/s, take-off {DELAY:.2f}s, touch-down {landed:.2f}s, JumpStand x{speed:.2f}, exit at {exit_t:.2f}s")

    def stand_pose(t):
        ct = t * speed
        if ct <= anticip: return C.pose("Jump_Land", ANT_FROM - ct)
        return C.pose("Jump_Start", ct - anticip)

    def air_pose(vy):
        keys = [(-9, ("Jump_Land", 0.0)), (-3, ("Jump_Loop", 0.0)), (0, ("Jump_Loop", 0.0)), (3.5, ("Jump_Start", 0.27))]
        if vy <= keys[0][0]: return C.pose(*keys[0][1])
        if vy >= keys[-1][0]: return C.pose(*keys[-1][1])
        for (a, pa), (b, pb) in zip(keys, keys[1:]):
            if a <= vy <= b:
                return lerp_pose(C.pose(*pa), C.pose(*pb), (vy - a) / (b - a))

    idle = C.pose("Idle_Loop", 0.0)
    frames = []
    for (t, y, vy, air) in motor[::2]:
        if t < 0.06:
            p = lerp_pose(idle, stand_pose(t), t / 0.06)          # 0.06 s transition Loco -> JumpStand
        elif landed is None or t < landed:
            if t < exit_t: p = stand_pose(t)
            elif t < exit_t + 0.15: p = lerp_pose(stand_pose(t), air_pose(vy), (t - exit_t) / 0.15)
            else: p = air_pose(vy)
        else:
            # own standing jump = Soft landing: back to locomotion (idle) over 0.12 s; IK dip not simulated here
            w = min(1, (t - landed) / 0.12)
            p = lerp_pose(air_pose(-6), idle, w)
        frames.append((t, y, vy, p))

    cw, ch, sc = 100, 250, 110
    cols = min(len(frames), 18)
    rows = (len(frames) + cols - 1) // cols
    im = Image.new("RGB", (cols * cw, rows * ch + 18), (18, 19, 24))
    d = ImageDraw.Draw(im)
    d.text((4, 3), f"standing jump preview: press t=0, take-off {DELAY:.2f}s, land {landed:.2f}s, h {H} m (1/30 s per cell)", fill=(230, 230, 230))
    for k, (t, y, vy, p) in enumerate(frames):
        ox = (k % cols) * cw; oy = 18 + (k // cols) * ch; base = oy + ch - 16
        d.line([(ox, base), (ox + cw - 2, base)], fill=(120, 120, 130))
        d.line([(ox, base - H * sc), (ox + cw - 2, base - H * sc)], fill=(45, 45, 55))
        for b in C.bones:
            pa = C.parent[b]
            a_ = p[pa]; b_ = p[b]
            nm = C.nodes[b].get("name", "")
            col = (90, 170, 255) if nm.endswith("_l") else (255, 120, 110) if nm.endswith("_r") else (220, 220, 220)
            d.line([(ox + cw / 2 + a_[2] * sc, base - (a_[1] + y) * sc), (ox + cw / 2 + b_[2] * sc, base - (b_[1] + y) * sc)], fill=col, width=2)
        tag = "crouch" if t < DELAY else ("air" if landed is None or t < landed else "land")
        d.text((ox + 3, oy + 2), f"{t:.2f} {tag}", fill=(255, 220, 120))
        d.text((ox + 3, oy + 14), f"vy {vy:+.1f}", fill=(170, 170, 170))
    path = os.path.join(args.out, "preview_stand_jump.png")
    im.save(path); print(path)


if __name__ == "__main__":
    main()
