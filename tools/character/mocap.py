"""Small mocap toolkit (pure Python + NumPy): BVH read/write, CMU ASF/AMC -> BVH, forward kinematics, resampling,
loop-cycle search and stick-figure contact sheets.  Used by tools/character/prep_mocap.py."""
import re, math, os
import numpy as np


# ------------------------------------------------------------------------------------------------ rotations
def rx(a):
    c, s = math.cos(a), math.sin(a); return np.array([[1, 0, 0], [0, c, -s], [0, s, c]])
def ry(a):
    c, s = math.cos(a), math.sin(a); return np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])
def rz(a):
    c, s = math.cos(a), math.sin(a); return np.array([[c, -s, 0], [s, c, 0], [0, 0, 1]])
AX = {"X": rx, "Y": ry, "Z": rz}


def euler_to_mat(order, angles_deg):
    """BVH convention: channels listed in order o1 o2 o3 -> R = R_o1 * R_o2 * R_o3 (column vectors)."""
    m = np.eye(3)
    for ax, a in zip(order, angles_deg):
        m = m @ AX[ax](math.radians(a))
    return m


def mat_to_euler(order, m):
    """Inverse of euler_to_mat for the 6 Tait-Bryan orders. Returns degrees."""
    i, j, k = ["XYZ".index(c) for c in order]
    parity = (j - i) % 3 == 1  # even permutation
    sgn = 1.0 if parity else -1.0
    # R = Ri(a) Rj(b) Rk(c): m[i][k] = sgn * sin(b)
    sb = np.clip(sgn * m[i, k], -1.0, 1.0)
    b = math.asin(sb)
    if abs(sb) < 0.99999:
        a = math.atan2(-sgn * m[j, k], m[k, k])
        c = math.atan2(-sgn * m[i, j], m[i, i])
    else:
        a = math.atan2(sgn * m[k, j], m[j, j]); c = 0.0
    return [math.degrees(a), math.degrees(b), math.degrees(c)]


def quat_from_mat(m):
    t = np.trace(m)
    if t > 0:
        s = math.sqrt(t + 1.0) * 2; w = 0.25 * s
        x = (m[2, 1] - m[1, 2]) / s; y = (m[0, 2] - m[2, 0]) / s; z = (m[1, 0] - m[0, 1]) / s
    elif m[0, 0] > m[1, 1] and m[0, 0] > m[2, 2]:
        s = math.sqrt(1.0 + m[0, 0] - m[1, 1] - m[2, 2]) * 2
        w = (m[2, 1] - m[1, 2]) / s; x = 0.25 * s; y = (m[0, 1] + m[1, 0]) / s; z = (m[0, 2] + m[2, 0]) / s
    elif m[1, 1] > m[2, 2]:
        s = math.sqrt(1.0 + m[1, 1] - m[0, 0] - m[2, 2]) * 2
        w = (m[0, 2] - m[2, 0]) / s; x = (m[0, 1] + m[1, 0]) / s; y = 0.25 * s; z = (m[1, 2] + m[2, 1]) / s
    else:
        s = math.sqrt(1.0 + m[2, 2] - m[0, 0] - m[1, 1]) * 2
        w = (m[1, 0] - m[0, 1]) / s; x = (m[0, 2] + m[2, 0]) / s; y = (m[1, 2] + m[2, 1]) / s; z = 0.25 * s
    q = np.array([w, x, y, z]); return q / np.linalg.norm(q)


def mat_from_quat(q):
    w, x, y, z = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def slerp(q0, q1, t):
    d = float(np.dot(q0, q1))
    if d < 0: q1 = -q1; d = -d
    if d > 0.9995:
        q = q0 + t * (q1 - q0); return q / np.linalg.norm(q)
    th = math.acos(d); s = math.sin(th)
    return (math.sin((1 - t) * th) * q0 + math.sin(t * th) * q1) / s


# ------------------------------------------------------------------------------------------------ BVH
class Joint:
    def __init__(self, name, parent):
        self.name, self.parent = name, parent
        self.offset = np.zeros(3); self.channels = []; self.children = []; self.end = None


class Motion:
    """joints: list (DFS order). rot[f, j] = 3x3 local rotation; root_pos[f] = root position. frame_time seconds."""
    def __init__(self, joints, rot, root_pos, frame_time):
        self.joints, self.rot, self.root_pos, self.frame_time = joints, rot, root_pos, frame_time

    @property
    def n(self): return self.rot.shape[0]
    def index(self, name): return [j.name for j in self.joints].index(name)

    def fk(self):
        """World joint positions [f, j, 3] and world rotations [f, j, 3, 3]."""
        F, J = self.rot.shape[:2]
        pos = np.zeros((F, J, 3)); wr = np.zeros((F, J, 3, 3))
        pidx = [self.joints.index(j.parent) if j.parent else -1 for j in self.joints]
        for ji, j in enumerate(self.joints):
            p = pidx[ji]
            if p < 0:
                wr[:, ji] = self.rot[:, ji]; pos[:, ji] = self.root_pos + j.offset
            else:
                wr[:, ji] = np.einsum("fab,fbc->fac", wr[:, p], self.rot[:, ji])
                pos[:, ji] = pos[:, p] + np.einsum("fab,b->fa", wr[:, p], j.offset)
        return pos, wr

    def slice(self, a, b):
        return Motion(self.joints, self.rot[a:b].copy(), self.root_pos[a:b].copy(), self.frame_time)

    def resample(self, fps):
        src_t = np.arange(self.n) * self.frame_time
        dur = src_t[-1]; n = int(round(dur * fps)) + 1
        tt = np.arange(n) / fps
        F, J = self.rot.shape[:2]
        rot = np.zeros((n, J, 3, 3)); rp = np.zeros((n, 3))
        quats = np.array([[quat_from_mat(self.rot[f, j]) for j in range(J)] for f in range(F)])
        for i, t in enumerate(tt):
            x = min(t / self.frame_time, F - 1.000001); f0 = int(x); a = x - f0
            rp[i] = self.root_pos[f0] * (1 - a) + self.root_pos[f0 + 1] * a
            for j in range(J):
                rot[i, j] = mat_from_quat(slerp(quats[f0, j], quats[f0 + 1, j], a))
        return Motion(self.joints, rot, rp, 1.0 / fps)


def read_bvh(path):
    toks = open(path, encoding="utf-8", errors="ignore").read().split()
    i = 0; joints = []; stack = []
    def expect(t):
        nonlocal i
        assert toks[i] == t, (toks[i], t, i); i += 1
    expect("HIERARCHY")
    while toks[i] != "MOTION":
        t = toks[i]
        if t in ("ROOT", "JOINT"):
            j = Joint(toks[i + 1], stack[-1] if stack else None); i += 2
            if j.parent: j.parent.children.append(j)
            joints.append(j); stack.append(j); expect("{")
        elif t == "End":
            i += 2; expect("{"); expect("OFFSET")
            stack[-1].end = np.array([float(x) for x in toks[i:i + 3]]); i += 3; expect("}")
        elif t == "OFFSET":
            stack[-1].offset = np.array([float(x) for x in toks[i + 1:i + 4]]); i += 4
        elif t == "CHANNELS":
            n = int(toks[i + 1]); stack[-1].channels = toks[i + 2:i + 2 + n]; i += 2 + n
        elif t == "}":
            stack.pop(); i += 1
        else:
            raise ValueError(f"bvh parse: {t}")
    expect("MOTION"); expect("Frames:"); nf = int(toks[i]); i += 1
    expect("Frame"); expect("Time:"); ft = float(toks[i]); i += 1
    nch = sum(len(j.channels) for j in joints)
    data = np.array(toks[i:i + nf * nch], dtype=np.float64).reshape(nf, nch)
    rot = np.zeros((nf, len(joints), 3, 3)); rp = np.zeros((nf, 3))
    c = 0
    for ji, j in enumerate(joints):
        order = "".join(ch[0] for ch in j.channels if ch.endswith("rotation"))
        pos_idx = [k for k, ch in enumerate(j.channels) if ch.endswith("position")]
        rot_idx = [k for k, ch in enumerate(j.channels) if ch.endswith("rotation")]
        if pos_idx:
            rp = data[:, [c + k for k in pos_idx]]
        for f in range(nf):
            rot[f, ji] = euler_to_mat(order, data[f, [c + k for k in rot_idx]]) if rot_idx else np.eye(3)
        c += len(j.channels)
    return Motion(joints, rot, rp, ft)


def write_bvh(m, path, order="ZXY", scale=1.0):
    lines = ["HIERARCHY"]
    def emit(j, d):
        ind = "  " * d
        lines.append(f"{ind}{'ROOT' if j.parent is None else 'JOINT'} {j.name}")
        lines.append(ind + "{")
        o = j.offset * scale
        lines.append(f"{ind}  OFFSET {o[0]:.5f} {o[1]:.5f} {o[2]:.5f}")
        ch = ["Xposition", "Yposition", "Zposition"] if j.parent is None else []
        ch += [c + "rotation" for c in order]
        lines.append(f"{ind}  CHANNELS {len(ch)} {' '.join(ch)}")
        for c in j.children: emit(c, d + 1)
        if not j.children:
            e = (j.end if j.end is not None else np.array([0, 3.0, 0])) * scale
            lines.extend([f"{ind}  End Site", ind + "  {", f"{ind}    OFFSET {e[0]:.5f} {e[1]:.5f} {e[2]:.5f}", ind + "  }"])
        lines.append(ind + "}")
    emit(m.joints[0], 0)
    lines += ["MOTION", f"Frames: {m.n}", f"Frame Time: {m.frame_time:.6f}"]
    for f in range(m.n):
        vals = list(m.root_pos[f] * scale)
        for ji in range(len(m.joints)):
            vals += mat_to_euler(order, m.rot[f, ji])
        lines.append(" ".join(f"{v:.4f}" for v in vals))
    open(path, "w", encoding="utf-8").write("\n".join(lines) + "\n")


# ------------------------------------------------------------------------------------------------ CMU ASF/AMC
def read_asf(path):
    txt = open(path, encoding="utf-8", errors="ignore").read()
    length_unit = float(re.search(r"length\s+([\d.]+)", txt).group(1))
    bones = {}
    for blk in re.findall(r"begin(.*?)end", txt.split(":bonedata")[1].split(":hierarchy")[0], re.S):
        b = {}
        for line in blk.strip().splitlines():
            p = line.split()
            if not p: continue
            if p[0] == "name": b["name"] = p[1]
            elif p[0] == "direction": b["dir"] = np.array([float(x) for x in p[1:4]])
            elif p[0] == "length": b["len"] = float(p[1])
            elif p[0] == "axis": b["axis"] = [float(x) for x in p[1:4]]; b["axis_order"] = p[4]
            elif p[0] == "dof": b["dof"] = p[1:]
        b.setdefault("dof", [])
        bones[b["name"]] = b
    hier = {}
    h = txt.split(":hierarchy")[1]
    for line in re.search(r"begin(.*?)end", h, re.S).group(1).strip().splitlines():
        p = line.split()
        if p: hier[p[0]] = p[1:]
    return length_unit, bones, hier


def amc_to_motion(asf_path, amc_path, keep=None):
    """CMU ASF/AMC -> Motion with joints named after ASF bones (rotation of bone B lives on joint B at B's start).
    Units: centimetres. Bones in `keep` (and their ancestors) are kept; others are dropped."""
    lu, bones, hier = read_asf(asf_path)
    to_cm = (1.0 / lu) * 2.54
    frames = []; cur = None
    for line in open(amc_path, encoding="utf-8", errors="ignore"):
        line = line.strip()
        if not line or line[0] in "#:": continue
        if line.isdigit():
            cur = {}; frames.append(cur); continue
        p = line.split(); cur[p[0]] = [float(x) for x in p[1:]]
    C = {}; Ci = {}
    for n, b in bones.items():
        m = np.eye(3)
        for ax, a in zip(b["axis_order"], b["axis"]):
            m = AX[ax](math.radians(a)) @ m  # rotate about X first, then Y, then Z (static axes)
        C[n] = m; Ci[n] = m.T
    parent = {}
    for p, kids in hier.items():
        for k in kids: parent[k] = p
    order = []
    def dfs(n):
        order.append(n)
        for k in hier.get(n, []): dfs(k)
    dfs("root")
    if keep:
        need = set()
        for k in keep:
            x = k
            while x: need.add(x); x = parent.get(x)
        order = [n for n in order if n in need]
    joints = {}; jl = []
    for n in order:
        j = Joint(n, joints[parent[n]] if n != "root" else None)
        if j.parent: j.parent.children.append(j)
        if n != "root":
            pb = parent[n]
            j.offset = (bones[pb]["dir"] * bones[pb]["len"] * to_cm) if pb != "root" else np.zeros(3)
        joints[n] = j; jl.append(j)
    for n in order:
        if n != "root" and not joints[n].children:
            joints[n].end = bones[n]["dir"] * bones[n]["len"] * to_cm
    F = len(frames); J = len(jl)
    rot = np.zeros((F, J, 3, 3)); rp = np.zeros((F, 3))
    for f, fr in enumerate(frames):
        r = fr["root"]
        rp[f] = np.array(r[0:3]) * to_cm
        rot[f, 0] = rz(math.radians(r[5])) @ ry(math.radians(r[4])) @ rx(math.radians(r[3]))
        for ji, j in enumerate(jl[1:], 1):
            b = bones[j.name]; vals = fr.get(j.name, [])
            ang = {"rx": 0.0, "ry": 0.0, "rz": 0.0}
            for d, v in zip(b["dof"], vals): ang[d] = v
            M = rz(math.radians(ang["rz"])) @ ry(math.radians(ang["ry"])) @ rx(math.radians(ang["rx"]))
            rot[f, ji] = C[j.name] @ M @ Ci[j.name]
    return Motion(jl, rot, rp, 1.0 / 120.0)


# ------------------------------------------------------------------------------------------------ analysis
def facing_and_velocity(m, lhip, rhip, root="__root__"):
    """Per frame: facing (unit xz), planar velocity (xz, units/s) of the root."""
    pos, _ = m.fk()
    left = pos[:, m.index(lhip)] - pos[:, m.index(rhip)]
    fwd = np.stack([left[:, 2], np.zeros(len(left)), -left[:, 0]], -1)  # cross(left, up) with up = +Y
    fwd = -fwd  # cross(left, up) = (ly*0 - lz*1, ..) -> see note: for left=+X, up=+Y forward=+Z
    fwd[:, 1] = 0
    fwd /= np.linalg.norm(fwd, axis=1, keepdims=True) + 1e-9
    rp = m.root_pos.copy(); rp[:, 1] = 0
    vel = np.gradient(rp, axis=0) / m.frame_time
    return fwd, vel, pos


def local_pose(pos, fwd, root_i):
    """Joint positions relative to the root in a facing-aligned frame (for pose distances)."""
    rel = pos - pos[:, root_i:root_i + 1]
    ang = np.arctan2(fwd[:, 0], fwd[:, 2])
    c, s = np.cos(-ang), np.sin(-ang)
    x = rel[..., 0] * c[:, None] + rel[..., 2] * s[:, None]
    z = -rel[..., 0] * s[:, None] + rel[..., 2] * c[:, None]
    return np.stack([x, rel[..., 1], z], -1)


def find_cycle(m, lhip, rhip, a, b, want_dir, min_len, max_len, step=2, speed_range=None):
    """Search frames [a,b) for the best loop window [i,j): planar velocity direction relative to facing close to
    want_dir (radians: 0 fwd, pi back, +pi/2 left, -pi/2 right), straight heading, closed pose.
    Returns (i, j, score, mean_speed)."""
    fwd, vel, pos = facing_and_velocity(m, lhip, rhip)
    lp = local_pose(pos, fwd, 0)
    lvel = np.gradient(lp, axis=0)
    yaw = np.unwrap(np.arctan2(fwd[:, 0], fwd[:, 2]))
    vang = np.arctan2(vel[:, 0], vel[:, 2])
    rel = (vang - np.arctan2(fwd[:, 0], fwd[:, 2]) + np.pi) % (2 * np.pi) - np.pi
    spd = np.linalg.norm(vel, axis=1)
    best = None
    for i in range(a, b - min_len, step):
        for L in range(min_len, max_len + 1, 1):
            j = i + L
            if j >= b: break
            d = rel[i:j]
            dd = np.abs((d - want_dir + np.pi) % (2 * np.pi) - np.pi).mean() if want_dir is not None else 0.0
            turn = abs(yaw[j] - yaw[i])
            sp = spd[i:j].mean()
            if speed_range and not (speed_range[0] <= sp <= speed_range[1]): continue
            pose = np.abs(lp[j] - lp[i]).mean() + 0.5 * np.abs(lvel[j] - lvel[i]).mean()
            var = spd[i:j].std() / (sp + 1e-6)
            score = pose * 1.0 + dd * 25.0 + turn * 40.0 + var * 5.0
            if best is None or score < best[2]: best = (i, j, score, sp)
    return best


def stick_sheet(m, path, frames=8, size=180, title=""):
    """Front + side stick figures of evenly spaced frames (PIL)."""
    from PIL import Image, ImageDraw
    pos, _ = m.fk()
    pidx = [m.joints.index(j.parent) if j.parent else -1 for j in m.joints]
    idx = np.linspace(0, m.n - 1, frames).astype(int)
    S = Image.new("RGB", (size * frames, size * 2 + 16), (20, 20, 24)); d = ImageDraw.Draw(S)
    allp = pos[idx]; ctr = allp[:, 0:1, :]
    rel = allp - ctr
    sc = size * 0.42 / max(1e-6, np.abs(rel[..., :2]).max())
    for k, f in enumerate(idx):
        for row, (u, v) in enumerate(((0, 1), (2, 1))):
            ox, oy = size * k + size / 2, size * row + size * 0.55
            P = rel[k]
            for ji, p in enumerate(pidx):
                if p < 0: continue
                d.line([(ox + P[p, u] * sc, oy - P[p, v] * sc), (ox + P[ji, u] * sc, oy - P[ji, v] * sc)],
                       fill=(230, 200, 120) if "l" in m.joints[ji].name[:1].lower() else (120, 190, 240), width=2)
            # ground line relative to root height
            gy = oy + ctr[k, 0, 1] * sc
            d.line([(ox - size * 0.4, gy), (ox + size * 0.4, gy)], fill=(80, 80, 80))
        d.text((size * k + 3, size * 2 + 2), str(f), fill=(200, 200, 200))
    d.text((3, 3), title, fill=(255, 255, 255))
    S.save(path)
