"""Motion lab — clip survey straight from the UAL .glb files (no Unity needed) (owner: feel).

Parses a binary glTF (numpy only), runs forward kinematics of the skeleton over each animation at 60 Hz and reports, per
clip: hips height, both feet / toes heights above the clip's floor, root (hips) horizontal travel, take-off / touch-down
(both feet off / back within 4 cm of the floor), crouch bottom (lowest hips before take-off). Writes a CSV per clip
and a small plot so cut times in SurvivorControllerBuilder can be chosen from numbers, not guesses.

Usage: python -I tools/motionlab/glbclips.py <file.glb> [--only Jump_Start,Jump_Land] [--out DIR] [--sheet]
  --sheet also draws a stick-figure contact sheet per clip (side view, every 2nd frame at 30 fps, floor + hips line)
          -> <out>/<clip>_sticks.png
The UAL .glb files live inside art/anim/dl/UAL*_Standard.zip (Unreal-Godot/UAL*_Standard.glb).
"""
import sys, os, json, struct, argparse
import numpy as np

COMP = {5126: np.float32, 5123: np.uint16, 5121: np.uint8, 5125: np.uint32, 5122: np.int16, 5120: np.int8}
NCOMP = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}


def load_glb(path):
    b = open(path, "rb").read()
    magic, ver, ln = struct.unpack_from("<III", b, 0)
    assert magic == 0x46546C67
    off = 12; js = None; bin_ = None
    while off < ln:
        cl, ct = struct.unpack_from("<II", b, off); off += 8
        if ct == 0x4E4F534A: js = json.loads(b[off:off + cl])
        elif ct == 0x004E4942: bin_ = b[off:off + cl]
        off += cl
    return js, bin_


def accessor(js, bin_, i):
    a = js["accessors"][i]; bv = js["bufferViews"][a["bufferView"]]
    dt = COMP[a["componentType"]]; n = NCOMP[a["type"]]
    start = bv.get("byteOffset", 0) + a.get("byteOffset", 0)
    stride = bv.get("byteStride", 0)
    cnt = a["count"]
    if stride and stride != n * np.dtype(dt).itemsize:
        raw = np.frombuffer(bin_, dtype=np.uint8, count=stride * cnt, offset=start).reshape(cnt, stride)
        arr = raw[:, :n * np.dtype(dt).itemsize].copy().view(dt).reshape(cnt, n)
    else:
        arr = np.frombuffer(bin_, dtype=dt, count=cnt * n, offset=start).reshape(cnt, n).astype(np.float64)
    if a.get("normalized"):
        arr = arr / np.iinfo(dt).max
    return arr.astype(np.float64)


def qmat(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def slerp(q0, q1, t):
    d = np.dot(q0, q1)
    if d < 0: q1 = -q1; d = -d
    if d > 0.9995:
        r = q0 + t * (q1 - q0); return r / np.linalg.norm(r)
    th = np.arccos(d); s = np.sin(th)
    return (np.sin((1 - t) * th) * q0 + np.sin(t * th) * q1) / s


def sample(times, vals, t, rot):
    if t <= times[0]: return vals[0]
    if t >= times[-1]: return vals[-1]
    i = np.searchsorted(times, t) - 1
    u = (t - times[i]) / (times[i + 1] - times[i])
    return slerp(vals[i], vals[i + 1], u) if rot else vals[i] * (1 - u) + vals[i + 1] * u


def find(nodes, names):
    for i, n in enumerate(nodes):
        nm = n.get("name", "").lower()
        if nm in names: return i
    return None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("glb")
    ap.add_argument("--only", default="")
    ap.add_argument("--out", default="")
    ap.add_argument("--hz", type=float, default=60)
    ap.add_argument("--sheet", action="store_true")
    args = ap.parse_args()
    js, bin_ = load_glb(args.glb)
    nodes = js["nodes"]
    parent = {}
    for i, n in enumerate(nodes):
        for c in n.get("children", []): parent[c] = i
    rest = []
    for n in nodes:
        rest.append((np.array(n.get("translation", [0, 0, 0]), float), np.array(n.get("rotation", [0, 0, 0, 1]), float),
                     np.array(n.get("scale", [1, 1, 1]), float)))
    ids = {k: find(nodes, v) for k, v in {
        "hips": ("pelvis", "hips", "mixamorig:hips"), "lf": ("foot_l", "leftfoot"), "rf": ("foot_r", "rightfoot"),
        "lt": ("ball_l", "lefttoebase", "toes_l"), "rt": ("ball_r", "righttoebase", "toes_r"), "head": ("head",)}.items()}
    only = set(x for x in args.only.split(",") if x)
    out = args.out or os.path.join(os.path.dirname(os.path.abspath(args.glb)), "clips")
    os.makedirs(out, exist_ok=True)
    order = []
    def chain(i):
        c = [];
        while i is not None: c.append(i); i = parent.get(i)
        return c[::-1]
    chains = {k: chain(v) for k, v in ids.items() if v is not None}
    print("bones:", {k: nodes[v]["name"] for k, v in ids.items() if v is not None})
    summary = []
    for anim in js["animations"]:
        name = anim["name"]
        if only and name not in only: continue
        tracks = {}
        tmax = 0
        for ch in anim["channels"]:
            s = anim["samplers"][ch["sampler"]]
            tt = accessor(js, bin_, s["input"])[:, 0]; vv = accessor(js, bin_, s["output"])
            tmax = max(tmax, tt[-1])
            tracks[(ch["target"]["node"], ch["target"]["path"])] = (tt, vv)
        n = int(round(tmax * args.hz)) + 1
        rows = []
        for f in range(n):
            t = f / args.hz
            pos = {}
            for k, ch_ in chains.items():
                M = np.eye(4)
                for nd in ch_:
                    tr, rq, sc = rest[nd]
                    if (nd, "translation") in tracks: tr = sample(*tracks[(nd, "translation")], t, False)
                    if (nd, "rotation") in tracks: rq = sample(*tracks[(nd, "rotation")], t, True)
                    if (nd, "scale") in tracks: sc = sample(*tracks[(nd, "scale")], t, False)
                    L = np.eye(4); L[:3, :3] = qmat(rq) * sc; L[:3, 3] = tr
                    M = M @ L
                pos[k] = M[:3, 3]
            rows.append((t, pos))
        # floor = lowest foot/toe point over the clip (approx sole = ankle - 0.07 or toe - 0.02 -> use raw minima)
        H = np.array([[r[1]["hips"][1], r[1]["lf"][1], r[1]["rf"][1], r[1]["lt"][1], r[1]["rt"][1]] for r in rows])
        ank0 = min(H[:, 1].min(), H[:, 2].min()); toe0 = min(H[:, 3].min(), H[:, 4].min())
        lowL = np.minimum(H[:, 1] - ank0, H[:, 3] - toe0); lowR = np.minimum(H[:, 2] - ank0, H[:, 4] - toe0)
        air = (lowL > 0.04) & (lowR > 0.04)
        to = next((i for i in range(n) if air[i]), None)
        td = next((i for i in range(to, n) if not air[i]), None) if to is not None else None
        hips = H[:, 0]
        cb = int(np.argmin(hips[:to])) if to else int(np.argmin(hips))
        hx = np.array([r[1]["hips"][0] for r in rows]); hz = np.array([r[1]["hips"][2] for r in rows])
        line = (f"{name:28s} len {tmax:5.2f}s  hips start {hips[0]:.3f} min {hips.min():.3f}@{np.argmin(hips) / args.hz:.2f}s "
                f"max {hips.max():.3f}@{np.argmax(hips) / args.hz:.2f}s  crouchBottom {cb / args.hz:.2f}s ({hips[cb]:.3f})  "
                f"takeoff {to / args.hz if to is not None else -1:.2f}s touchdown {td / args.hz if td is not None else -1:.2f}s  "
                f"air {int(air.sum())} fr  maxFootLift {max(lowL.max(), lowR.max()):.2f}  hipsTravel xz {hx[-1] - hx[0]:+.2f},{hz[-1] - hz[0]:+.2f}")
        print(line); summary.append(line)
        with open(os.path.join(out, name + ".csv"), "w") as fh:
            fh.write("t,hipsY,lowL,lowR,hipsX,hipsZ\n")
            for i in range(n):
                fh.write(f"{rows[i][0]:.4f},{hips[i]:.4f},{lowL[i]:.4f},{lowR[i]:.4f},{hx[i]:.4f},{hz[i]:.4f}\n")
        if args.sheet:
            sticks(js, bin_, nodes, parent, rest, tracks, tmax, os.path.join(out, name + "_sticks.png"), name)
    open(os.path.join(out, "_summary.txt"), "a").write("\n".join(summary) + "\n")


def world_all(nodes, parent, rest, tracks, t):
    """World matrices of every node at time t."""
    W = {}
    def get(i):
        if i in W: return W[i]
        T, R, S = rest[i]
        if (i, "translation") in tracks: T = sample(*tracks[(i, "translation")], t, False)
        if (i, "rotation") in tracks: R = sample(*tracks[(i, "rotation")], t, True)
        if (i, "scale") in tracks: S = sample(*tracks[(i, "scale")], t, False)
        L = np.eye(4); L[:3, :3] = qmat(R) * S; L[:3, 3] = T
        M = get(parent[i]) @ L if i in parent else L
        W[i] = M
        return M
    for i in range(len(nodes)): get(i)
    return W


def sticks(js, bin_, nodes, parent, rest, tracks, tmax, path, title):
    from PIL import Image, ImageDraw
    skip = ("index", "middle", "pinky", "ring", "thumb", "leaf", "Armature", "Mannequin")
    bones = [i for i, n in enumerate(nodes) if i in parent and not any(k in n.get("name", "") for k in skip)
             and parent[i] in range(len(nodes)) and not any(k in nodes[parent[i]].get("name", "") for k in ("Armature", "Mannequin"))
             and "mesh" not in nodes[i] and "skin" not in nodes[i]]
    fps = 15
    frames = int(tmax * fps) + 1
    cw, ch, sc = 110, 220, 105
    cols = min(frames, 16)
    rows_ = (frames + cols - 1) // cols
    im = Image.new("RGB", (cols * cw, rows_ * ch + 16), (18, 19, 24))
    d = ImageDraw.Draw(im)
    d.text((4, 2), f"{title}  {tmax:.2f}s  side view (+Z right), every 1/{fps}s, grid 0.25 m", fill=(230, 230, 230))
    for f in range(frames):
        t = min(tmax, f / fps)
        W = world_all(nodes, parent, rest, tracks, t)
        ox = (f % cols) * cw; oy = 16 + (f // cols) * ch
        base = oy + ch - 18
        for g in range(0, 9):
            yy = base - g * 0.25 * sc
            d.line([(ox, yy), (ox + cw - 2, yy)], fill=(40, 42, 50) if g else (110, 110, 120))
        root = W[[i for i, n in enumerate(nodes) if n.get("name") == "pelvis"][0]][:3, 3]
        def P(i):
            v = W[i][:3, 3]
            return (ox + cw / 2 + (v[2] - root[2] * 0) * sc, base - v[1] * sc)
        for i in bones:
            pa = parent[i]
            nm = nodes[i].get("name", "")
            col = (90, 170, 255) if nm.endswith("_l") else (255, 120, 110) if nm.endswith("_r") else (220, 220, 220)
            d.line([P(pa), P(i)], fill=col, width=2)
        d.text((ox + 3, oy + 2), f"{t:.2f}", fill=(255, 220, 120))
    im.save(path)


if __name__ == "__main__":
    main()
