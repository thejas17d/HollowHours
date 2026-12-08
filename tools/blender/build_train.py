"""Hollow Hours - Last Train: procedural 6-car "Kanjō Rapid" commuter EMU (owner: train).

Run headless (always through the lock):
  HH_WHO=train python -I tools/with_lock.py blender -- "C:/Program Files/Blender Foundation/Blender 4.5/blender.exe" -b \
      --python tools/blender/build_train.py -- [--export] [--render art/renders/train/bl_{cam}.png --cam inside,cab,outside] [--res 960x540]

ALL GEOMETRY IS WRITTEN IN UNITY COORDINATES (x right, y up, z forward = train forward), car-local:
car root = front-centre floor point, the car body spans z in [-20, 0], floor top y = 0, rail top y = -1.15.
U2B() converts to Blender space just before the mesh is built, and the FBX exporter maps it back.

Outputs (art/export/train/):
  Train.fbx           Car_Cab_Body (cars 1 + 6, car 6 = rotated 180 deg), Car_Mid_Body (cars 3,4,5), Car_Mid2_Body (car 2, breaker
                      cabinet), Car{n}_Extras (per-car ads, numbers, handles, pantograph...), GangwayDoor, CabDoor
  train_layout.json   per car n: markers, colliders, baked lights, LCD anchors, doors, probe box (car-local Unity coords)
Also writes art/generated/train/window_apertures.json (consumed by train_textures.py -> winmask.png).
Materials (Unity names): TR_Stainless TR_Wall TR_Floor TR_Moquette TR_MoquettePrio TR_Atlas TR_Lamp TR_Glass TR_GlassIn
Vertex colour alpha: 1 = emission follows interior power, 0 = always lit (emergency lamps, head/tail lights).
"""
import bpy, math, json, os, sys, random
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
GEN = os.path.join(ROOT, "art", "generated", "train")
EXPORT = os.path.join(ROOT, "art", "export", "train")
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
def arg(name, default=None):
    return argv[argv.index(name) + 1] if name in argv else default

ATLAS = json.load(open(os.path.join(GEN, "train_atlas.json"), encoding="utf-8"))
R = random.Random(int(arg("--seed", 6)))

# ============================================================== axis mapping (verified in Unity: see LastTrainBuilder log)
def U2B(p):
    # FBX export (-Z forward, Y up, baked) + Unity import maps Blender (x, y, z) -> Unity (-x, z, -y)
    # (verified: alley AX_end at Blender +Y lands at Unity -Z; train cab landed at z = +10 with the old mapping)
    return Vector((-p[0], -p[2], p[1]))

def V(*a):
    return Vector(a)

TILE = {"TR_Stainless": 1.2, "TR_Wall": 1.0, "TR_Floor": 1.0, "TR_Moquette": 0.35, "TR_MoquettePrio": 0.35,
        "TR_Glass": 1.0, "TR_GlassIn": 1.0, "TR_Lamp": 1.0}

def resolve(mat):
    """'TR_X' tiled material, or 'A:key' = TR_Atlas with atlas rect key (swatches 'A:sw_*')."""
    if mat.startswith("A:"):
        return "TR_Atlas", ATLAS[mat[2:]]["rect"]
    return mat, None

class Mesh:
    def __init__(self, name):
        self.name = name
        self.verts, self.faces, self.uvs, self.mats, self.cols = [], [], [], [], []

    def face(self, pts, mat, n, uvs=None, col=None, right=None, up=None):
        """pts in Unity space, n = outward normal hint (Unity). uvs optional; atlas decals map rect by right/up."""
        m, rect = resolve(mat)
        pts = [Vector(p) for p in pts]
        n = Vector(n)
        if uvs is None:
            if rect is not None:
                if mat.startswith("A:sw_"):
                    c = ((rect[0] + rect[2]) / 2, (rect[1] + rect[3]) / 2)
                    uvs = [c] * len(pts)
                else:
                    up = up or (Vector((0, 1, 0)) if abs(n.y) < 0.9 else Vector((0, 0, 1)))
                    right = right or up.cross(-n)
                    right = right.normalized(); up = Vector(up).normalized()
                    hs = [p.dot(right) for p in pts]; vs = [p.dot(up) for p in pts]
                    h0, h1, v0, v1 = min(hs), max(hs), min(vs), max(vs)
                    uvs = [(rect[0] + (h - h0) / max(1e-6, h1 - h0) * (rect[2] - rect[0]),
                            rect[1] + (v - v0) / max(1e-6, v1 - v0) * (rect[3] - rect[1])) for h, v in zip(hs, vs)]
            else:
                t = TILE.get(m, 1.0)
                ax = max(range(3), key=lambda i: abs(n[i]))
                if ax == 0:
                    uvs = [(-p.z * (1 if n.x > 0 else -1) / t, p.y / t) for p in pts]
                elif ax == 1:
                    uvs = [(p.x / t, p.z / t) for p in pts]
                else:
                    uvs = [(p.x * (-1 if n.z > 0 else 1) / t, p.y / t) for p in pts]
        pb = [U2B(p) for p in pts]
        nb = U2B(n)
        g = Vector((0, 0, 0))
        for i in range(len(pb)):  # Newell normal
            a, b = pb[i], pb[(i + 1) % len(pb)]
            g += Vector(((a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y)))
        uvs = list(uvs)
        if g.dot(nb) < 0:
            pb.reverse(); uvs.reverse()
        base = len(self.verts)
        self.verts.extend(tuple(p) for p in pb)
        self.faces.append(tuple(range(base, base + len(pb))))
        self.uvs.append(uvs)
        self.mats.append(m)
        self.cols.append(col)

    def tris(self):
        return sum(len(f) - 2 for f in self.faces)

    def build(self, collection):
        if not self.faces:
            return None
        me = bpy.data.meshes.new(self.name)
        me.from_pydata(self.verts, [], self.faces)
        uvl = me.uv_layers.new(name="UVMap")
        names = sorted(set(self.mats))
        for nm in names:
            me.materials.append(get_mat(nm))
        idx = {nm: i for i, nm in enumerate(names)}
        for fi, poly in enumerate(me.polygons):
            poly.material_index = idx[self.mats[fi]]
            for k, loop in enumerate(poly.loop_indices):
                uvl.data[loop].uv = self.uvs[fi][k]
        ca = me.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")
        for fi, poly in enumerate(me.polygons):
            c = self.cols[fi] or (1, 1, 1, 1)
            for loop in poly.loop_indices:
                ca.data[loop].color = c
        me.validate(clean_customdata=False)
        me.update()
        ob = bpy.data.objects.new(self.name, me)
        collection.objects.link(ob)
        return ob

UNPOWERED = (1, 1, 1, 0)

# ============================================================== primitives (Unity space)
def quad(M, p0, p1, p2, p3, mat, n, uvs=None, col=None):
    M.face([p0, p1, p2, p3], mat, n, uvs, col)

def box(M, x0, x1, y0, y1, z0, z1, mat, skip=(), faces=None, col=None):
    x0, x1 = min(x0, x1), max(x0, x1); y0, y1 = min(y0, y1), max(y0, y1); z0, z1 = min(z0, z1), max(z0, z1)
    F = {
        "+x": ([(x1, y0, z0), (x1, y1, z0), (x1, y1, z1), (x1, y0, z1)], (1, 0, 0)),
        "-x": ([(x0, y0, z0), (x0, y0, z1), (x0, y1, z1), (x0, y1, z0)], (-1, 0, 0)),
        "+y": ([(x0, y1, z0), (x0, y1, z1), (x1, y1, z1), (x1, y1, z0)], (0, 1, 0)),
        "-y": ([(x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1)], (0, -1, 0)),
        "+z": ([(x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)], (0, 0, 1)),
        "-z": ([(x0, y0, z0), (x0, y1, z0), (x1, y1, z0), (x1, y0, z0)], (0, 0, -1)),
    }
    for k, (pts, n) in F.items():
        if k in skip:
            continue
        m = faces.get(k, mat) if faces else mat
        M.face(pts, m, n, col=col)

def decal(M, c, n, up, w, h, mat, col=None, flip=False):
    c, n, up = Vector(c), Vector(n).normalized(), Vector(up).normalized()
    right = up.cross(-n).normalized()
    if flip:
        right = -right
    hw, hh = right * (w / 2), up * (h / 2)
    pts = [c - hw - hh, c + hw - hh, c + hw + hh, c - hw + hh]
    m, rect = resolve(mat)
    if rect is not None and not mat.startswith("A:sw_"):
        uvs = [(rect[0], rect[1]), (rect[2], rect[1]), (rect[2], rect[3]), (rect[0], rect[3])]
    else:
        uvs = None
    M.face(pts, mat, n, uvs, col)

def tube(M, p0, p1, r, mat, segs=8, caps=False, col=None):
    p0, p1 = Vector(p0), Vector(p1)
    d = (p1 - p0).normalized()
    a = Vector((0, 1, 0)) if abs(d.y) < 0.9 else Vector((1, 0, 0))
    s = d.cross(a).normalized(); u = s.cross(d).normalized()
    ring = [(s * math.cos(2 * math.pi * k / segs) + u * math.sin(2 * math.pi * k / segs)) for k in range(segs)]
    L = (p1 - p0).length
    for k in range(segs):
        k2 = (k + 1) % segs
        nrm = (ring[k] + ring[k2]).normalized()
        pts = [p0 + ring[k] * r, p0 + ring[k2] * r, p1 + ring[k2] * r, p1 + ring[k] * r]
        uv = [(k / segs, 0), ((k + 1) / segs, 0), ((k + 1) / segs, L), (k / segs, L)]
        M.face(pts, mat, nrm, uv if not mat.startswith("A:") else None, col)
    if caps:
        M.face([p0 + v * r for v in ring], mat, -d, col=col)
        M.face([p1 + v * r for v in ring], mat, d, col=col)

def polytube(M, pts, r, mat, sides=6, closed=False, col=None):
    pts = [Vector(p) for p in pts]
    n = len(pts)
    rings = []
    for i, p in enumerate(pts):
        if closed:
            d = (pts[(i + 1) % n] - pts[(i - 1) % n]).normalized()
        else:
            d = (pts[min(i + 1, n - 1)] - pts[max(i - 1, 0)]).normalized()
        a = Vector((0, 1, 0)) if abs(d.y) < 0.9 else Vector((1, 0, 0))
        s = d.cross(a).normalized(); u = s.cross(d).normalized()
        rings.append([(s * math.cos(2 * math.pi * k / sides) + u * math.sin(2 * math.pi * k / sides)) for k in range(sides)])
    segs = n if closed else n - 1
    for i in range(segs):
        j = (i + 1) % n
        for k in range(sides):
            k2 = (k + 1) % sides
            nrm = (rings[i][k] + rings[i][k2]).normalized()
            M.face([pts[i] + rings[i][k] * r, pts[i] + rings[i][k2] * r, pts[j] + rings[j][k2] * r, pts[j] + rings[j][k] * r],
                   mat, nrm, [(k / sides, i * 0.3), ((k + 1) / sides, i * 0.3), ((k + 1) / sides, (i + 1) * 0.3), (k / sides, (i + 1) * 0.3)]
                   if not mat.startswith("A:") else None, col)

def disc(M, c, n, r, mat, segs=12, col=None):
    c, n = Vector(c), Vector(n).normalized()
    a = Vector((0, 1, 0)) if abs(n.y) < 0.9 else Vector((1, 0, 0))
    s = n.cross(a).normalized(); u = s.cross(n).normalized()
    M.face([c + (s * math.cos(2 * math.pi * k / segs) + u * math.sin(2 * math.pi * k / segs)) * r for k in range(segs)], mat, n, col=col)

def cyl_axis(M, c, axis, r, half, mat, segs=12, caps=True, cap_mat=None, col=None):
    c, axis = Vector(c), Vector(axis).normalized()
    tube(M, c - axis * half, c + axis * half, r, mat, segs, False, col)
    if caps:
        disc(M, c - axis * half, -axis, r, cap_mat or mat, segs, col)
        disc(M, c + axis * half, axis, r, cap_mat or mat, segs, col)

def prism(M, prof, z0, z1, mat, closed=True, caps=True, cap_mat=None, inward=False, col=None):
    """Extrude a 2D (x, y) polygon along z. Normals face away from the polygon centroid (or toward if inward)."""
    cx = sum(p[0] for p in prof) / len(prof); cy = sum(p[1] for p in prof) / len(prof)
    n = len(prof)
    segs = n if closed else n - 1
    for i in range(segs):
        a, b = prof[i], prof[(i + 1) % n]
        mx, my = (a[0] + b[0]) / 2, (a[1] + b[1]) / 2
        tx, ty = b[0] - a[0], b[1] - a[1]
        nx, ny = ty, -tx
        if (mx - cx) * nx + (my - cy) * ny < 0:
            nx, ny = -nx, -ny
        if inward:
            nx, ny = -nx, -ny
        quad(M, (a[0], a[1], z0), (b[0], b[1], z0), (b[0], b[1], z1), (a[0], a[1], z1), mat, (nx, ny, 0), col=col)
    if caps:
        M.face([(p[0], p[1], max(z0, z1)) for p in prof], cap_mat or mat, (0, 0, 1), col=col)
        M.face([(p[0], p[1], min(z0, z1)) for p in prof], cap_mat or mat, (0, 0, -1), col=col)

def prism_x(M, prof_zy, xa, xb, mat, caps=True):
    """Extrude a 2D (z, y) polygon along x from xa to xb; normals away from the centroid."""
    cz = sum(p[0] for p in prof_zy) / len(prof_zy); cy = sum(p[1] for p in prof_zy) / len(prof_zy)
    n = len(prof_zy)
    for i in range(n):
        (za, ya), (zb, yb) = prof_zy[i], prof_zy[(i + 1) % n]
        nz, ny = (yb - ya), -(zb - za)
        if ((za + zb) / 2 - cz) * nz + ((ya + yb) / 2 - cy) * ny < 0:
            nz, ny = -nz, -ny
        quad(M, (xa, ya, za), (xb, ya, za), (xb, yb, zb), (xa, yb, zb), mat, (0, ny, nz))
    if caps:
        M.face([(xa, y, z) for z, y in prof_zy], mat, (-1, 0, 0))
        M.face([(xb, y, z) for z, y in prof_zy], mat, (1, 0, 0))

def wall_holes(M, plane, coord, u0, u1, v0, v1, holes, n, mat):
    """Rectangle on plane 'x' (u = z) or 'z' (u = x) at 'coord', v = y, with rectangular holes [(a0, a1, b0, b1)]."""
    cuts = sorted(set([u0, u1] + [h[0] for h in holes] + [h[1] for h in holes]))
    cuts = [c for c in cuts if u0 <= c <= u1]
    for i in range(len(cuts) - 1):
        a, b = cuts[i], cuts[i + 1]
        if b - a < 1e-5:
            continue
        m = (a + b) / 2
        spans = [(v0, v1)]
        for h in holes:
            if h[0] <= m <= h[1]:
                new = []
                for s0, s1 in spans:
                    if h[3] <= s0 or h[2] >= s1:
                        new.append((s0, s1)); continue
                    if h[2] > s0:
                        new.append((s0, h[2]))
                    if h[3] < s1:
                        new.append((h[3], s1))
                spans = new
        for s0, s1 in spans:
            if s1 - s0 < 1e-5:
                continue
            if plane == "x":
                quad(M, (coord, s0, a), (coord, s0, b), (coord, s1, b), (coord, s1, a), mat, n)
            else:
                quad(M, (a, s0, coord), (b, s0, coord), (b, s1, coord), (a, s1, coord), mat, n)

def reveal_x(M, za, zb, ya, yb, x_in, x_out, mat, s):
    """Lining of a rectangular hole through a side wall (x from x_in to x_out, sign s)."""
    za, zb = min(za, zb), max(za, zb)
    xi, xo = s * x_in, s * x_out
    quad(M, (xi, ya, za), (xo, ya, za), (xo, ya, zb), (xi, ya, zb), mat, (0, 1, 0))      # sill
    quad(M, (xi, yb, za), (xo, yb, za), (xo, yb, zb), (xi, yb, zb), mat, (0, -1, 0))     # head
    quad(M, (xi, ya, za), (xo, ya, za), (xo, yb, za), (xi, yb, za), mat, (0, 0, 1))      # jamb at za faces +z
    quad(M, (xi, ya, zb), (xo, ya, zb), (xo, yb, zb), (xi, yb, zb), mat, (0, 0, -1))

# ============================================================== layout constants (Unity, car-local)
L = 20.0
WI, WO = 1.30, 1.475          # interior / exterior half width
HC = 2.30                     # ceiling at the centre
WALL_TOP = 1.98               # where the side wall meets the ceiling cove
DOORS = [-2.77, -7.59, -12.41, -17.23]
DW, DH = 1.30, 1.85
WIN_Y0, WIN_Y1 = 0.90, 1.85
END_F, END_R = -0.15, -19.85  # interior faces of the end walls (mid car)
CAB_PART = (-1.95, -2.05)     # cab partition z range (cab car)
FLOOR_T = 0.0
ROOF = [(1.475, 2.00), (1.43, 2.22), (1.30, 2.37), (1.05, 2.46), (0.6, 2.51), (0.0, 2.53)]
CEIL = [(1.30, WALL_TOP), (1.25, 2.11), (1.15, 2.20), (1.00, 2.26), (0.86, 2.28)]
LAMP_X = (0.56, 0.86)         # emissive light strip (each side) at y 2.28
AISLE_DUCT = 0.50

def long_sections():
    """Seat/window sections between doors as (z_hi, z_lo) (z_hi closer to the front)."""
    secs = []
    for i in range(3):
        secs.append((DOORS[i] - DW / 2, DOORS[i + 1] + DW / 2))
    return secs

def window_apertures(kind):
    w = []
    for (zh, zl) in long_sections():
        mid = (zh + zl) / 2
        w.append((mid + 0.05, zh - 0.22, WIN_Y0, WIN_Y1))
        w.append((zl + 0.22, mid - 0.05, WIN_Y0, WIN_Y1))
    if kind != "cab":
        w.append((-1.85, -0.50, WIN_Y0, WIN_Y1))
    w.append((-19.50, -18.15, WIN_Y0, WIN_Y1))
    return [(min(a, b), max(a, b), c, d) for a, b, c, d in w]

def door_windows():
    out = []
    for zc in DOORS:
        out.append((zc + 0.12, zc + 0.56, 0.98, 1.78))
        out.append((zc - 0.56, zc - 0.12, 0.98, 1.78))
    return out

# ============================================================== car body
class CarData:
    def __init__(self):
        self.colliders, self.lights, self.markers, self.lcds, self.doors = [], [], [], [], []
    def col(self, x0, x1, y0, y1, z0, z1):
        self.colliders.append([(x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2, abs(x1 - x0), abs(y1 - y0), abs(z1 - z0)])

def seat_bench(M, s, z_hi, z_lo, n, prio=False, D=None):
    """n seats on side s (+1 right / -1 left) between z_hi and z_lo."""
    mq = "TR_MoquettePrio" if prio else "TR_Moquette"
    sw = (z_hi - z_lo) / n
    cush = [(1.30, 0.31), (0.80, 0.31), (0.765, 0.33), (0.75, 0.37), (0.758, 0.41), (0.785, 0.432), (0.84, 0.44), (1.30, 0.445)]
    back = [(1.30, 0.47), (1.215, 0.47), (1.185, 0.52), (1.175, 0.70), (1.19, 0.84), (1.225, 0.885), (1.30, 0.89)]
    for i in range(n):
        za = z_hi - i * sw - 0.008; zb = z_hi - (i + 1) * sw + 0.008
        prism(M, [(s * x, y) for x, y in cush], zb, za, mq)
        prism(M, [(s * x, y) for x, y in back], zb, za, mq)
    # seat base / heater cover with louvres
    box(M, s * 0.80, s * 1.30, 0.06, 0.31, z_lo, z_hi, "A:sw_seat_frame", skip=("-y",))
    for k in range(int((z_hi - z_lo) / 0.12)):
        zz = z_hi - 0.06 - k * 0.12
        decal(M, (s * 0.799, 0.17, zz), (-s, 0, 0), (0, 1, 0), 0.07, 0.012, "A:sw_plastic_dark")
    box(M, s * 0.83, s * 1.30, 0.0, 0.06, z_lo + 0.02, z_hi - 0.02, "A:sw_plastic_dark", skip=("-y",))
    if D:
        D.col(s * 0.75, s * 1.3, 0, 0.44, z_lo, z_hi)
        D.col(s * 1.17, s * 1.3, 0.44, 0.9, z_lo, z_hi)

def divider(M, s, z, facing, D):
    """Seat-end screen next to a door: lower opaque panel, upper frosted glass, grab pole on the inner edge.
    facing = +1 if the door is toward +z."""
    t = 0.025
    x_in = 0.70
    box(M, s * x_in, s * 1.30, 0.10, 0.92, z - t, z + t, "A:sw_wall_panel")
    box(M, s * (x_in + 0.02), s * 1.30, 0.92, 1.70, z - 0.008, z + 0.008, "TR_GlassIn", skip=("+y", "-y"))
    polytube(M, [(s * 1.30, 1.72, z), (s * (x_in + 0.05), 1.72, z), (s * x_in, 1.62, z), (s * x_in, 0.10, z), (s * 1.0, 0.10, z)],
             0.018, "A:sw_steel", sides=8)
    tube(M, (s * x_in, 0.0, z), (s * x_in, 0.10, z), 0.018, "A:sw_steel", 8)
    tube(M, (s * x_in, 1.62, z), (s * x_in, 1.98, z), 0.017, "A:sw_steel", 8)
    D.col(s * (x_in - 0.02), s * 1.3, 0, 1.75, z - 0.03, z + 0.03)

def strap(M, x, z, prio):
    col_m = "A:sw_strap_orange" if prio else "A:sw_strap_white"
    box(M, x - 0.004, x + 0.004, 1.70, 1.96, z - 0.014, z + 0.014, col_m, skip=("+y",))
    box(M, x - 0.012, x + 0.012, 1.955, 1.99, z - 0.02, z + 0.02, "A:sw_plastic_dark")
    pts = []
    for k in range(10):
        a = 2 * math.pi * k / 10
        # rounded triangle in the y-z plane, apex up
        rr = 0.06 * (1 + 0.12 * math.cos(3 * a))
        pts.append((x, 1.64 + rr * math.cos(a), z + rr * math.sin(a)))
    polytube(M, pts, 0.0085, col_m, sides=4, closed=True)

def build_car(kind):
    """kind: 'cab' (cars 1/6), 'mid' (3/4/5), 'mid2' (2, breaker cabinet). Returns (Mesh, CarData)."""
    M = Mesh({"cab": "Car_Cab_Body", "mid": "Car_Mid_Body", "mid2": "Car_Mid2_Body"}[kind])
    D = CarData()
    cab = kind == "cab"
    z_front_in = CAB_PART[1] if cab else END_F
    wins = window_apertures(kind)
    doors = [(zc - DW / 2, zc + DW / 2, 0.0, DH) for zc in DOORS]
    cab_side = [(-1.05, -0.35, 0.95, 1.85), (-1.85, -1.20, 0.0, 1.85)] if cab else []

    # ---------------- floor
    quad(M, (-WI, 0, END_R), (WI, 0, END_R), (WI, 0, z_front_in), (-WI, 0, z_front_in), "TR_Floor", (0, 1, 0))
    box(M, -WO, WO, -0.32, -0.30, -L, 0, "A:sw_underframe", skip=("+y",))
    D.col(-WI, WI, -0.3, 0, END_R, z_front_in)
    # door thresholds + yellow floor marking
    for zc in DOORS:
        for s in (-1, 1):
            box(M, s * WI, s * 1.44, -0.02, 0.004, zc - DW / 2, zc + DW / 2, "A:sw_steel_brushed", skip=("-y",))
            quad(M, (s * 1.12, 0.002, zc - DW / 2), (s * 1.30, 0.002, zc - DW / 2), (s * 1.30, 0.002, zc + DW / 2), (s * 1.12, 0.002, zc + DW / 2),
                 "A:sw_yellow_floor", (0, 1, 0))
            D.col(s * WI, s * 1.46, -0.3, 0.004, zc - DW / 2, zc + DW / 2)

    # ---------------- side walls (inner + outer) with windows and doors
    for s in (-1, 1):
        holes_out = wins + doors + (cab_side if s < 0 or cab else [])
        holes_out = wins + doors + cab_side
        holes_in = [h for h in holes_out if not (cab and h[1] > CAB_PART[0])]  # cab openings handled by cab walls
        # inner wall (passenger area)
        wall_holes(M, "x", s * WI, END_R, z_front_in, 0.0, WALL_TOP, holes_in, (-s, 0, 0), "TR_Wall")
        # outer skin
        wall_holes(M, "x", s * WO, -L, 0.0, -0.30, 2.00, holes_out, (s, 0, 0), "TR_Stainless")
        D.col(s * WI, s * (WO + 0.05), 0, 2.4, -L, 0)
        for (za, zb, ya, yb) in wins + cab_side[:1]:
            reveal_x(M, za, zb, ya, yb, WI if not (cab and zb > CAB_PART[0]) else 1.28, 1.425, "TR_Wall", s)
            reveal_x(M, za, zb, ya, yb, 1.445, WO, "A:sw_rubber", s)
            quad(M, (s * 1.435, ya, za), (s * 1.435, ya, zb), (s * 1.435, yb, zb), (s * 1.435, yb, za), "TR_Glass", (s, 0, 0))
        # window sill trim inside
        for (za, zb, ya, yb) in wins:
            box(M, s * 1.24, s * WI, ya - 0.02, ya, za, zb, "A:sw_plastic_grey")
        # doors: reveals, leaves, yellow edge strips, stickers
        for zc in DOORS + ([-1.525] if cab else []):
            crew = zc == -1.525
            dw = 0.65 if crew else DW
            za, zb = zc - dw / 2, zc + dw / 2
            reveal_x(M, za, zb, 0.0, DH, WI, WO, "A:sw_steel_brushed", s)
            if not crew:
                for e in (za, zb):  # yellow warning strip on the inner edge of the door pocket
                    dz = -0.035 if e == za else 0.035
                    quad(M, (s * 1.299, 0.02, e), (s * 1.299, 0.02, e + dz), (s * 1.299, DH, e + dz), (s * 1.299, DH, e), "A:sw_yellow", (-s, 0, 0))
            leaves = [(zc, zb), (za, zc)] if not crew else [(za, zb)]
            for (la, lb) in leaves:
                # leaf with a window: frame pieces
                wy0, wy1 = 0.98, 1.78
                inset = 0.1
                wa, wb = la + inset, lb - inset
                for (a0, a1, b0, b1) in ((la, lb, 0.0, wy0), (la, lb, wy1, DH), (la, wa, wy0, wy1), (wb, lb, wy0, wy1)):
                    box(M, s * 1.40, s * 1.455, b0, b1, a0, a1, "TR_Stainless")
                reveal_x(M, wa, wb, wy0, wy1, 1.40, 1.455, "A:sw_rubber", s)
                quad(M, (s * 1.43, wy0, wa), (s * 1.43, wy0, wb), (s * 1.43, wy1, wb), (s * 1.43, wy1, wa), "TR_Glass", (s, 0, 0))
                if not crew:
                    edge = la if abs(la - zc) > 0.01 else lb
                    zz = la + 0.16 if edge == la else lb - 0.16
                    decal(M, (s * 1.398, 1.22, zz), (-s, 0, 0), (0, 1, 0), 0.13, 0.13, "A:door_sticker")
            box(M, s * 1.40, s * 1.455, 0.0, DH, zc - 0.012, zc + 0.012, "A:sw_rubber")

    # ---------------- interior ceiling (cove, lamp strips, centre duct)
    zf, zr = z_front_in, END_R
    for s in (-1, 1):
        prof = [(s * x, y) for x, y in CEIL]
        for i in range(len(prof) - 1):
            a, b = prof[i], prof[i + 1]
            nx, ny = -(b[1] - a[1]), (b[0] - a[0])
            if ny > 0:
                nx, ny = -nx, -ny
            quad(M, (a[0], a[1], zr), (b[0], b[1], zr), (b[0], b[1], zf), (a[0], a[1], zf), "TR_Wall", (nx, ny, 0))
        # lamp strip (emissive cover) + frame
        x0, x1 = s * LAMP_X[0], s * LAMP_X[1]
        quad(M, (x0, 2.27, zr + 0.3), (x1, 2.27, zr + 0.3), (x1, 2.27, zf - 0.3), (x0, 2.27, zf - 0.3), "TR_Lamp", (0, -1, 0))
        for xx in (LAMP_X[0], LAMP_X[1]):
            box(M, s * (xx - 0.012), s * (xx + 0.012), 2.255, 2.285, zr + 0.25, zf - 0.25, "A:sw_plastic_white")
        quad(M, (x0, 2.285, zr), (x1, 2.285, zr), (x1, 2.285, zf), (x0, 2.285, zf), "TR_Wall", (0, -1, 0))
        quad(M, (s * AISLE_DUCT, 2.285, zr), (s * AISLE_DUCT, 2.30, zr), (s * AISLE_DUCT, 2.30, zf), (s * AISLE_DUCT, 2.285, zf), "TR_Wall", (-s, 0, 0))
        quad(M, (x0, 2.285, zr), (x0, 2.285, zf), (s * AISLE_DUCT, 2.285, zf), (s * AISLE_DUCT, 2.285, zr), "TR_Wall", (0, -1, 0))
        # line diffuser slots
        quad(M, (s * 0.40, 2.299, zr + 0.4), (s * 0.43, 2.299, zr + 0.4), (s * 0.43, 2.299, zf - 0.4), (s * 0.40, 2.299, zf - 0.4), "A:sw_plastic_dark", (0, -1, 0))
    quad(M, (-AISLE_DUCT, HC, zr), (AISLE_DUCT, HC, zr), (AISLE_DUCT, HC, zf), (-AISLE_DUCT, HC, zf), "TR_Wall", (0, -1, 0))
    D.col(-WI, WI, HC, HC + 0.2, END_R, z_front_in)
    # ceiling fans / speakers / cameras
    z = zf - 1.6
    k = 0
    while z > zr + 1.0:
        if k % 2 == 0:
            disc(M, (0, HC - 0.004, z), (0, -1, 0), 0.24, "A:sw_plastic_white", 16)
            polytube(M, [(0.2 * math.cos(a), HC - 0.012, z + 0.2 * math.sin(a)) for a in [2 * math.pi * q / 16 for q in range(16)]], 0.01, "A:sw_plastic_grey", 4, closed=True)
            disc(M, (0, HC - 0.02, z), (0, -1, 0), 0.06, "A:sw_plastic_dark", 10)
        else:
            disc(M, (0, HC - 0.003, z), (0, -1, 0), 0.08, "A:sw_plastic_grey", 10)
        z -= 2.4; k += 1
    for zc in (zf - 0.6, zr + 0.6):
        box(M, -0.05, 0.05, HC - 0.06, HC, zc - 0.05, zc + 0.05, "A:sw_plastic_dark", skip=("+y",))

    # ---------------- seats, dividers, poles, racks, straps, ads frames
    secs = long_sections()
    for s in (-1, 1):
        for si, (zh, zl) in enumerate(secs):
            breaker_here = kind == "mid2" and s < 0 and si == 1
            if breaker_here:
                seat_bench(M, s, zh - 0.18, zh - 0.18 - 3 * 0.45, 3, D=D)
            else:
                seat_bench(M, s, zh - 0.18, zl + 0.18, 7, D=D)
                mid = (zh + zl) / 2 - 0.045
                tube(M, (s * 0.80, 0.44, mid), (s * 0.80, 1.74, mid), 0.016, "A:sw_steel", 8)
                D.col(s * 0.78, s * 0.82, 0.44, 1.75, mid - 0.02, mid + 0.02)
            divider(M, s, zh - 0.15, 1, D)
            divider(M, s, zl + 0.15, -1, D)
        # rear end priority seats (3) + front end seats (mid cars only)
        seat_bench(M, s, END_R + 0.05 + 3 * 0.46, END_R + 0.05, 3, prio=True, D=D)
        divider(M, s, DOORS[3] - DW / 2 - 0.15, 1, D)
        if not cab:
            seat_bench(M, s, END_F - 0.05, END_F - 0.05 - 3 * 0.46, 3, D=D)
            divider(M, s, DOORS[0] + DW / 2 + 0.15, -1, D)
        # luggage racks over benches
        racks = [(zh - 0.2, zl + 0.2) for zh, zl in secs] + [(END_R + 1.45, END_R + 0.1)]
        if not cab:
            racks.append((END_F - 0.1, END_F - 1.45))
        for (ra, rb) in racks:
            tube(M, (s * 0.98, 1.745, ra), (s * 0.98, 1.745, rb), 0.014, "A:sw_steel", 8)
            for q in range(5):
                xx = 1.02 + q * 0.055
                box(M, s * (xx - 0.018), s * (xx + 0.018), 1.738, 1.748, rb, ra, "A:sw_steel_brushed")
            nb = max(2, int((ra - rb) / 1.1) + 1)
            for q in range(nb):
                zz = ra - q * (ra - rb) / (nb - 1)
                polytube(M, [(s * 1.30, 1.80, zz), (s * 1.10, 1.76, zz), (s * 0.98, 1.745, zz)], 0.012, "A:sw_steel_brushed", 4)
        # strap rail along the whole car + hangers
        rail_x = s * 0.88
        tube(M, (rail_x, 1.98, zr + 0.3), (rail_x, 1.98, zf - 0.3), 0.016, "A:sw_steel", 8)
        zz = zf - 0.4
        while zz > zr + 0.3:
            tube(M, (rail_x, 1.98, zz), (rail_x * 1.02, 2.28, zz), 0.012, "A:sw_steel", 6)
            zz -= 1.6
        # straps: over seats and doors, priority (orange) near the rear
        zz = zf - 0.32
        while zz > zr + 0.25:
            prio = zz < END_R + 1.6
            strap(M, rail_x, zz, prio)
            zz -= 0.36
        # above-window ad frames (the ads themselves are per-car extras)
        for (zh, zl) in secs + ([(END_R + 1.6, END_R + 0.1)] + ([(END_F - 0.1, END_F - 1.6)] if not cab else [])):
            for c in ad_slots(zh, zl):
                ad_frame(M, s, c)
        # SOS intercom + fire extinguisher at the rear end section
        box(M, s * 1.27, s * 1.30, 1.25, 1.45, DOORS[3] - DW / 2 - 0.3, DOORS[3] - DW / 2 - 0.22, "A:sw_yellow")
        decal(M, (s * 1.268, 1.52, DOORS[3] - DW / 2 - 0.26), (-s, 0, 0), (0, 1, 0), 0.16, 0.053, "A:lbl_sos")
        cyl_axis(M, (s * 1.18, 0.30, END_R + 0.03 + 3 * 0.46 + 0.12), (0, 1, 0), 0.07, 0.25, "A:sw_red", 10)
        decal(M, (s * 1.299, 0.72, END_R + 0.05 + 3 * 0.46 + 0.12), (-s, 0, 0), (0, 1, 0), 0.16, 0.053, "A:lbl_fire")
        # door cock label under the seat ends
        decal(M, (s * 0.798, 0.25, DOORS[1] + DW / 2 + 0.3), (-s, 0, 0), (0, 1, 0), 0.18, 0.06, "A:lbl_cock")

    # ---------------- above-door LCD housings + route maps
    for i, zc in enumerate(DOORS):
        for s in (-1, 1):
            n = Vector((-s * 0.94, -0.34, 0)).normalized()
            up = Vector((-s * 0.34, 0.94, 0)).normalized()
            c = Vector((s * 1.215, 2.035, zc + 0.30))
            # housing: back box + bezel, screen decal on the front
            fb, ft = c - up * 0.16, c + up * 0.16
            prism(M, [(s * 1.30, fb.y - 0.012), (fb.x, fb.y), (ft.x, ft.y), (s * 1.30, ft.y + 0.02)], zc + 0.04, zc + 0.56, "A:sw_plastic_dark")
            decal(M, c + n * 0.003, n, up, 0.48, 0.28, "A:sw_black")
            decal(M, c + n * 0.006, n, up, 0.44, 0.2475, "A:lcd_on")
            box(M, s * 1.27, s * 1.30, 1.86, 1.97, zc - 0.62, zc - 0.02, "A:sw_plastic_grey")
            decal(M, (s * 1.268, 1.915, zc - 0.32), (-s, 0, 0), (0, 1, 0), 0.56, 0.14, "A:route_map")
            # door-closing lamp
            box(M, s * 1.27, s * 1.30, 1.865, 1.885, zc - 0.012, zc + 0.012, "A:sw_lamp_red", col=(1, 1, 1, 1))
            D.lcds.append({"i": i, "side": s, "pos": list(c + n * 0.02), "fwd": list(n), "up": list(up), "w": 0.44, "h": 0.2475})

    # ---------------- end walls
    if cab:
        end_wall(M, D, END_R, rear=True)
        cab_section(M, D)
    else:
        end_wall(M, D, END_F, rear=False)
        end_wall(M, D, END_R, rear=True)

    # ---------------- exterior: roof, stripes, underframe, bogies, ends
    exterior(M, D, kind)

    # ---------------- breaker cabinet (car 2)
    if kind == "mid2":
        breaker_cabinet(M, D)

    # baked lights: two continuous strips (Rectangle lights in Unity)
    for s in (-1, 1):
        D.lights.append({"kind": "rect", "pos": [s * (LAMP_X[0] + LAMP_X[1]) / 2, 2.265, (zf + zr) / 2], "size": [LAMP_X[1] - LAMP_X[0], (zf - zr) - 0.6],
                         "color": [1.0, 0.97, 0.92], "intensity": 1.0})
    if cab:
        D.lights.append({"kind": "point", "pos": [-0.55, 1.25, -0.45], "color": [0.55, 0.7, 1.0], "intensity": 0.25, "range": 2.0})
    return M, D

def ad_slots(zh, zl):
    n = max(1, int((zh - zl - 0.2) / 1.05))
    return [zh - (zh - zl) * (k + 0.5) / n for k in range(n)]

AD_N = Vector((-0.70, -0.71, 0))
def ad_geom(s, zc):
    n = Vector((AD_N.x * s, AD_N.y, 0)).normalized()
    up = Vector((-n.y * s * s, 0, 0))
    up = Vector((-0.71 * s, 0.70, 0)).normalized()
    c = Vector((s * 1.195, 2.095, zc))
    return c, n, up

def ad_frame(M, s, zc):
    c, n, up = ad_geom(s, zc)
    decal(M, c + n * 0.004, n, up, 0.50, 0.30, "A:sw_steel_brushed")

def end_wall(M, D, z_in, rear):
    """Gangway end wall: interior face at z_in, exterior face at z_out (0 or -20), door pocket on +x."""
    z_out = -L if rear else 0.0
    nin = (0, 0, 1) if rear else (0, 0, -1)
    nout = (0, 0, -1) if rear else (0, 0, 1)
    dx0, dx1, dh = -0.40, 0.40, 1.90
    prof_in = [(-WI, 0), (WI, 0)]
    # interior face: rectangle up to WALL_TOP with the door hole, then ceiling-profile polygon strip
    wall_holes(M, "z", z_in, -WI, WI, 0.0, WALL_TOP, [(dx0, dx1, 0.0, dh)], nin, "TR_Wall")
    top_poly = [(x, y) for x, y in CEIL] + [(AISLE_DUCT, HC)]
    top_poly = [(-x, y) for x, y in reversed(top_poly)] + top_poly
    M.face([(x, y, z_in) for x, y in top_poly] if True else None, "TR_Wall", nin)
    # exterior face: full outer profile
    outer = [(-WO, -0.30), (WO, -0.30)] + [(x, y) for x, y in ROOF] + [(-x, y) for x, y in reversed(ROOF)]
    outer = [(-WO, -0.30), (WO, -0.30), (WO, 2.0)] + [(x, y) for x, y in ROOF[1:]][:-1] + [(0, 2.53)] + [(-x, y) for x, y in reversed(ROOF[1:-1])] + [(-WO, 2.0)]
    wall_holes(M, "z", z_out, -WO, WO, -0.30, 2.00, [(dx0, dx1, 0.0, dh)], nout, "TR_Stainless")
    roofcap = [(WO, 2.0)] + ROOF[1:] + [(-x, y) for x, y in reversed(ROOF[1:-1])] + [(-WO, 2.0)]
    M.face([(x, y, z_out) for x, y in roofcap], "TR_Stainless", nout)
    # door frame lining (jamb on -x side + head across the pocket)
    za, zb = min(z_in, z_out), max(z_in, z_out)
    quad(M, (dx0, 0, za), (dx0, dh, za), (dx0, dh, zb), (dx0, 0, zb), "A:sw_steel_brushed", (1, 0, 0))
    quad(M, (dx0, dh, za), (1.2, dh, za), (1.2, dh, zb), (dx0, dh, zb), "A:sw_steel_brushed", (0, -1, 0))
    quad(M, (1.2, 0, za), (1.2, dh, za), (1.2, dh, zb), (1.2, 0, zb), "A:sw_plastic_dark", (-1, 0, 0))
    box(M, dx0, dx1, -0.02, 0.004, za, zb, "A:sw_steel_brushed", skip=("-y",))
    # small end windows either side of the door (show the next car)
    # (kept solid: real gangway ends are mostly blank; the door window is the view)
    # car number plate above the door goes into extras; frame here
    decal(M, (0, 2.02, z_in + (0.004 if rear else -0.004)), nin, (0, 1, 0), 0.30, 0.15, "A:sw_steel_brushed")
    # gangway bellows (half on this car): ribbed rectangular tunnel
    zo = z_out
    zt = zo - 0.25 if rear else zo + 0.25
    bw, bh = 0.56, 2.05
    for q in range(6):
        za_ = zo + (zt - zo) * q / 6; zb_ = zo + (zt - zo) * (q + 1) / 6
        o = 0.05 if q % 2 == 0 else 0.0
        for (xa, xb, ya, yb, nn) in ((-bw - o, -bw - o, -0.05, bh + o, (-1, 0, 0)), (bw + o, bw + o, -0.05, bh + o, (1, 0, 0))):
            quad(M, (xa, ya, za_), (xa, yb, za_), (xa, yb, zb_), (xa, ya, zb_), "A:sw_bellows", nn)
        quad(M, (-bw - o, bh + o, za_), (bw + o, bh + o, za_), (bw + o, bh + o, zb_), (-bw - o, bh + o, zb_), "A:sw_bellows", (0, 1, 0))
        # inner faces
        quad(M, (-bw + 0.08, 0, za_), (-bw + 0.08, bh - 0.08, za_), (-bw + 0.08, bh - 0.08, zb_), (-bw + 0.08, 0, zb_), "A:sw_bellows", (1, 0, 0))
        quad(M, (bw - 0.08, 0, za_), (bw - 0.08, bh - 0.08, za_), (bw - 0.08, bh - 0.08, zb_), (bw - 0.08, 0, zb_), "A:sw_bellows", (-1, 0, 0))
        quad(M, (-bw + 0.08, bh - 0.08, za_), (bw - 0.08, bh - 0.08, za_), (bw - 0.08, bh - 0.08, zb_), (-bw + 0.08, bh - 0.08, zb_), "A:sw_bellows", (0, -1, 0))
    box(M, -bw + 0.08, bw - 0.08, -0.03, 0.0, min(zo, zt), max(zo, zt), "A:sw_steel_brushed")  # floor plate
    # colliders: wall pieces beside / above the door + gangway sides and floor
    D.col(-WI, dx0, 0, 2.4, za, zb); D.col(dx1, WI, 0, 2.4, za, zb); D.col(dx0, dx1, dh, 2.4, za, zb)
    D.col(-bw - 0.05, -bw + 0.08, 0, 2.2, min(zo, zt), max(zo, zt)); D.col(bw - 0.08, bw + 0.05, 0, 2.2, min(zo, zt), max(zo, zt))
    D.col(-bw, bw, -0.3, 0.0, min(zo, zt), max(zo, zt))
    D.doors.append({"type": "gangway", "end": "rear" if rear else "front", "pos": [0, 0, (z_in + z_out) / 2], "slide": [0.8, 0, 0],
                    "w": dx1 - dx0, "h": dh})
    D.markers.append({"name": "GANGWAY_Rear" if rear else "GANGWAY_Front", "pos": [0, 0, (z_in + z_out) / 2], "fwd": [0, 0, -1 if rear else 1]})
    # coupler (half)
    cz0 = zo; cz1 = zo - 0.25 if rear else zo + 0.25
    box(M, -0.09, 0.09, -0.42, -0.26, min(cz0, cz1), max(cz0, cz1), "A:sw_steel_dark")
    box(M, -0.16, 0.16, -0.48, -0.20, min(cz1, cz1 + (0.08 if rear else -0.08)), max(cz1, cz1 + (0.08 if rear else -0.08)), "A:sw_steel_dark")
    # jumper cables
    for xx in (-0.85, 0.85):
        polytube(M, [(xx, -0.25, zo), (xx * 0.9, -0.55, (zo + cz1) / 2), (xx * 0.85, -0.3, cz1)], 0.025, "A:sw_rubber", 5)

def cab_section(M, D):
    """Driver's cab at z in [0, -1.95] + partition wall with door and window."""
    zp_out, zp_in = CAB_PART  # -1.95 (cab side), -2.05 (passenger side)
    # partition (two skins with a pocket for the cab door on +x)
    door = (-0.10, 0.50, 0.0, 1.90)
    win = (-1.15, -0.30, 1.0, 1.8)
    wall_holes(M, "z", zp_in, -WI, WI, 0.0, WALL_TOP, [door, win], (0, 0, -1), "TR_Wall")
    top_poly = [(x, y) for x, y in CEIL] + [(AISLE_DUCT, HC)]
    top_poly = [(-x, y) for x, y in reversed(top_poly)] + top_poly
    M.face([(x, y, zp_in) for x, y in top_poly], "TR_Wall", (0, 0, -1))
    M.face([(x, y, zp_out) for x, y in top_poly], "A:sw_cab_grey", (0, 0, 1))
    wall_holes(M, "z", zp_out, -WI, WI, 0.0, WALL_TOP, [door, win], (0, 0, 1), "A:sw_cab_grey")
    reveal_z(M, win, zp_in, zp_out, "A:sw_plastic_grey")
    quad(M, (win[0], win[2], -2.0), (win[1], win[2], -2.0), (win[1], win[3], -2.0), (win[0], win[3], -2.0), "TR_GlassIn", (0, 0, -1))
    quad(M, (door[0], 0, zp_in), (door[0], door[3], zp_in), (door[0], door[3], zp_out), (door[0], 0, zp_out), "A:sw_steel_brushed", (1, 0, 0))
    quad(M, (door[0], door[3], zp_in), (1.1, door[3], zp_in), (1.1, door[3], zp_out), (door[0], door[3], zp_out), "A:sw_steel_brushed", (0, -1, 0))
    decal(M, (0.2, 2.0, zp_in - 0.003), (0, 0, -1), (0, 1, 0), 0.3, 0.1, "A:sw_plastic_dark")
    D.col(-WI, door[0], 0, 2.4, zp_in, zp_out); D.col(door[1], WI, 0, 2.4, zp_in, zp_out); D.col(door[0], door[1], door[3], 2.4, zp_in, zp_out)
    D.doors.append({"type": "cab", "end": "cab", "pos": [(door[0] + door[1]) / 2, 0, (zp_in + zp_out) / 2], "slide": [0.6, 0, 0], "w": 0.6, "h": 1.9})
    # cab floor, walls, ceiling
    zf = -0.12
    quad(M, (-WI, 0, zp_out), (WI, 0, zp_out), (WI, 0, zf), (-WI, 0, zf), "A:sw_cab_desk", (0, 1, 0))
    D.col(-WI, WI, -0.3, 0, zp_out, 0)
    for s in (-1, 1):
        holes = [(-1.05, -0.35, 0.95, 1.85), (-1.85, -1.20, 0.0, 1.85)]
        wall_holes(M, "x", s * 1.28, zp_out, zf, 0.0, 2.1, [h for h in holes], (-s, 0, 0), "A:sw_cab_grey")
        for (za, zb, ya, yb) in holes[:1]:
            pass
        D.col(s * 1.28, s * 1.5, 0, 2.4, zp_out, 0)
        # crew door inner leaf
        box(M, s * 1.39, s * 1.40, 0, 1.85, -1.85, -1.20, "A:sw_cab_grey")
    quad(M, (-WI, 2.1, zp_out), (WI, 2.1, zp_out), (WI, 2.1, zf), (-WI, 2.1, zf), "A:sw_cab_grey", (0, -1, 0))
    disc(M, (0, 2.095, -1.0), (0, -1, 0), 0.12, "A:sw_plastic_white", 12)
    D.col(-WI, WI, 2.1, 2.3, zp_out, 0)
    # front wall inner skin with the windscreen opening
    ws = (-1.18, 1.18, 0.98, 1.92)
    wall_holes(M, "z", zf, -WI, WI, 0.0, 2.1, [ws], (0, 0, -1), "A:sw_cab_grey")
    D.col(-WI, WI, 0, 2.4, -0.15, 0.3)
    # console: desk across the front, raised instrument hood on the driver's side (-x)
    desk = [(-0.12, 0.80), (-0.70, 0.80), (-0.75, 0.86), (-0.70, 0.90), (-0.12, 1.00)]
    for xa, xb in ((-1.26, -0.10), (0.10, 1.26)):
        prism_x(M, desk, xa, xb, "A:sw_cab_desk")
        box(M, xa, xb, 0.0, 0.80, -0.70, -0.12, "A:sw_cab_grey", skip=("+y",))
        D.col(xa, xb, 0, 1.0, -0.75, -0.12)
    box(M, -0.10, 0.10, 0.0, 0.92, -0.60, -0.12, "A:sw_cab_grey")
    # instrument hood
    hood_c = Vector((-0.62, 1.12, -0.28))
    hn = Vector((0, 0.45, -0.89)).normalized()
    hup = Vector((0, 0.89, 0.45)).normalized()
    box(M, -1.15, -0.10, 1.0, 1.30, -0.40, -0.14, "A:sw_cab_desk")
    decal(M, (-0.86, 1.15, -0.401), (0, 0, -1), (0, 1, 0), 0.30, 0.225, "A:monitor_0", col=(1, 1, 1, 1))
    decal(M, (-0.40, 1.15, -0.401), (0, 0, -1), (0, 1, 0), 0.30, 0.225, "A:monitor_1", col=(1, 1, 1, 1))
    decal(M, (-0.63, 1.09, -0.401), (0, 0, -1), (0, 1, 0), 0.13, 0.13, "A:gauge_speed")
    decal(M, (-0.18, 1.09, -0.401), (0, 0, -1), (0, 1, 0), 0.11, 0.11, "A:gauge_brake")
    decal(M, (0.68, 0.955, -0.45), (0, 0.97, -0.24), (0, 0.24, 0.97), 0.42, 0.21, "A:cab_buttons")
    # master controller (one-handle power/brake) on the desk
    mc = Vector((-0.45, 0.93, -0.62))
    box(M, mc.x - 0.08, mc.x + 0.08, 0.86, 0.97, mc.z - 0.14, mc.z + 0.14, "A:sw_plastic_dark")
    decal(M, (mc.x, 0.971, mc.z), (0, 1, 0), (0, 0, 1), 0.04, 0.24, "A:sw_steel_dark")
    tube(M, (mc.x, 0.97, mc.z - 0.05), (mc.x, 1.07, mc.z - 0.09), 0.014, "A:sw_steel", 8)
    tube(M, (mc.x - 0.08, 1.08, mc.z - 0.09), (mc.x + 0.08, 1.08, mc.z - 0.09), 0.022, "A:sw_rubber", 8, caps=True)
    D.markers.append({"name": "CTRL_Brake", "pos": [mc.x, 1.08, mc.z - 0.09], "fwd": [0, 0, 1], "carOnly": 1})
    # driver's seat
    ds = Vector((-0.62, 0, -1.15))
    tube(M, (ds.x, 0, ds.z), (ds.x, 0.48, ds.z), 0.04, "A:sw_steel_dark", 8)
    box(M, ds.x - 0.24, ds.x + 0.24, 0.48, 0.58, ds.z - 0.22, ds.z + 0.24, "A:sw_rubber")
    box(M, ds.x - 0.22, ds.x + 0.22, 0.58, 1.25, ds.z - 0.30, ds.z - 0.20, "A:sw_rubber")
    D.col(ds.x - 0.24, ds.x + 0.24, 0, 0.58, ds.z - 0.3, ds.z + 0.24)
    # sun visor, wiper motor box, radio handset
    box(M, -1.15, 1.15, 1.93, 1.96, -0.25, -0.12, "A:sw_plastic_dark")
    box(M, 0.85, 1.05, 1.0, 1.18, -0.30, -0.18, "A:sw_plastic_dark")
    # outer front (cab end) -------------------------------------------------
    zfo = 0.0
    outer = [(-WO, -0.30), (WO, -0.30), (WO, 2.0)] + ROOF[1:] + [(-x, y) for x, y in reversed(ROOF[1:-1])] + [(-WO, 2.0)]
    # front skin with windscreen hole; built as horizontal bands
    wall_holes(M, "z", zfo, -WO, WO, -0.30, 2.00, [ws], (0, 0, 1), "TR_Stainless")
    roofcap = [(WO, 2.0)] + ROOF[1:] + [(-x, y) for x, y in reversed(ROOF[1:-1])] + [(-WO, 2.0)]
    M.face([(x, y, zfo) for x, y in roofcap], "TR_Stainless", (0, 0, 1))
    reveal_z(M, ws, zf, zfo, "A:sw_black")
    quad(M, (ws[0], ws[2], -0.04), (ws[1], ws[2], -0.04), (ws[1], ws[3], -0.07), (ws[0], ws[3], -0.07), "TR_Glass", (0, 0.03, 1))
    # black glass band around the windscreen, teal frame, destination LED, lamps, skirt
    for (x0, x1, y0, y1) in ((-1.42, -1.18, 0.9, 2.0), (1.18, 1.42, 0.9, 2.0), (-1.42, 1.42, 1.92, 2.0), (-1.42, 1.42, 0.90, 0.98)):
        decal(M, ((x0 + x1) / 2, (y0 + y1) / 2, zfo + 0.004), (0, 0, 1), (0, 1, 0), x1 - x0, y1 - y0, "A:sw_glass_black")
    decal(M, (0, 0.86, zfo + 0.004), (0, 0, 1), (0, 1, 0), 2.9, 0.06, "A:sw_teal")
    decal(M, (0, 0.71, zfo + 0.004), (0, 0, 1), (0, 1, 0), 2.9, 0.18, "A:sw_teal")
    decal(M, (0, 2.18, zfo + 0.004), (0, 0, 1), (0, 1, 0), 1.1, 0.26, "A:sw_black")
    decal(M, (0, 2.18, zfo + 0.008), (0, 0, 1), (0, 1, 0), 1.0, 0.22, "A:dest_led", col=(1, 1, 1, 1))
    for s in (-1, 1):
        box(M, s * 0.75, s * 1.15, 0.30, 0.48, zfo, zfo + 0.04, "A:sw_black")
        decal(M, (s * 1.02, 0.39, zfo + 0.042), (0, 0, 1), (0, 1, 0), 0.18, 0.11, "A:sw_glass_black")
        decal(M, (s * 0.84, 0.39, zfo + 0.042), (0, 0, 1), (0, 1, 0), 0.12, 0.11, "A:sw_glass_black")
    box(M, -1.3, 1.3, -0.95, -0.30, zfo - 0.1, zfo + 0.12, "A:sw_underframe")
    box(M, -0.12, 0.12, -0.42, -0.26, zfo, zfo + 0.3, "A:sw_steel_dark")
    box(M, -0.2, 0.2, -0.50, -0.20, zfo + 0.3, zfo + 0.38, "A:sw_steel_dark")
    # wipers
    for s in (-0.5, 0.5):
        tube(M, (s, 1.0, 0.015), (s + 0.35, 1.6, -0.02), 0.008, "A:sw_black", 4)

def reveal_z(M, hole, za, zb, mat):
    x0, x1, y0, y1 = hole
    a, b = min(za, zb), max(za, zb)
    quad(M, (x0, y0, a), (x1, y0, a), (x1, y0, b), (x0, y0, b), mat, (0, 1, 0))
    quad(M, (x0, y1, a), (x1, y1, a), (x1, y1, b), (x0, y1, b), mat, (0, -1, 0))
    quad(M, (x0, y0, a), (x0, y1, a), (x0, y1, b), (x0, y0, b), mat, (1, 0, 0))
    quad(M, (x1, y0, a), (x1, y1, a), (x1, y1, b), (x1, y0, b), mat, (-1, 0, 0))

def exterior(M, D, kind):
    cab = kind == "cab"
    z0 = 0.0 if not cab else 0.0
    # roof (outer profile above the side walls)
    prof = [(x, y) for x, y in ROOF] + [(-x, y) for x, y in reversed(ROOF[:-1])]
    for i in range(len(prof) - 1):
        a, b = prof[i], prof[i + 1]
        mx, my = (a[0] + b[0]) / 2, (a[1] + b[1]) / 2
        n = Vector((mx, my - 1.0, 0)).normalized()
        quad(M, (a[0], a[1], -L), (b[0], b[1], -L), (b[0], b[1], 0), (a[0], a[1], 0), "TR_Stainless", n)
    # rain gutters
    for s in (-1, 1):
        box(M, s * 1.42, s * 1.50, 1.99, 2.03, -L, 0, "TR_Stainless")
    # teal band below the windows + thin line above, interrupted by doors
    door_z = [(zc - DW / 2 - 0.02, zc + DW / 2 + 0.02) for zc in DOORS] + ([(-1.87, -1.18)] if cab else [])
    for s in (-1, 1):
        for (y0, y1, m) in ((0.62, 0.80, "A:sw_teal"), (0.55, 0.585, "A:sw_teal_dark"), (1.95, 1.985, "A:sw_teal_dark")):
            cuts = sorted([-L, 0.0] + [v for dz in door_z for v in dz])
            for i in range(len(cuts) - 1):
                a, b = cuts[i], cuts[i + 1]
                if any(d0 <= (a + b) / 2 <= d1 for d0, d1 in door_z) or b - a < 0.01:
                    continue
                quad(M, (s * (WO + 0.003), y0, a), (s * (WO + 0.003), y0, b), (s * (WO + 0.003), y1, b), (s * (WO + 0.003), y1, a), m, (s, 0, 0))
        # side destination display near the car centre (above a window)
        decal(M, (s * (WO + 0.004), 2.0 - 0.0, -10.0 + s * 0.0), (s, 0, 0), (0, 1, 0), 0.6, 0.15, "A:sw_black")
        # lower skirt tuck-in
        quad(M, (s * WO, -0.30, -L), (s * 1.38, -0.42, -L), (s * 1.38, -0.42, 0), (s * WO, -0.30, 0), "A:sw_underframe", (s * 0.6, -0.8, 0))
    # roof equipment: AC unit, ventilators, walkway
    box(M, -1.0, 1.0, 2.45, 2.83, -12.3, -7.7, "A:sw_plastic_grey")
    for s in (-1, 1):
        for q in range(4):
            zz = -8.2 - q * 1.2
            decal(M, (s * 1.001, 2.64, zz), (s, 0, 0), (0, 1, 0), 0.9, 0.25, "A:sw_plastic_dark")
        cyl_axis(M, (s * 0.45, 2.84, -9.0), (0, 1, 0), 0.32, 0.01, "A:sw_plastic_dark", 14)
        cyl_axis(M, (s * 0.45, 2.84, -11.0), (0, 1, 0), 0.32, 0.01, "A:sw_plastic_dark", 14)
    for zz in (-3.0, -16.0):
        box(M, -0.35, 0.35, 2.5, 2.62, zz - 0.6, zz + 0.6, "A:sw_plastic_grey")
    # underframe equipment between the bogies
    for (za, zb, w, h) in ((-4.6, -6.6, 1.15, 0.62), (-7.0, -9.8, 1.2, 0.70), (-10.2, -12.0, 1.0, 0.55), (-12.4, -15.2, 1.18, 0.66)):
        box(M, -w, w, -0.32 - h, -0.32, za, zb, "A:sw_underframe")
        for s in (-1, 1):
            for q in range(int(abs(zb - za) / 0.3)):
                decal(M, (s * (w + 0.001), -0.32 - h / 2, za - 0.15 - q * 0.3), (s, 0, 0), (0, 1, 0), 0.18, h * 0.6, "A:sw_grime")
    cyl_axis(M, (0.6, -0.6, -13.0), (0, 0, 1), 0.2, 1.0, "A:sw_steel_dark", 10)
    # bogies
    for bz in (-2.6, -17.4):
        bogie(M, bz, motor=(kind != "cab"))
    D.probe = {"center": [0, 1.15, -10.0], "size": [2.7, 2.4, 19.9]}

def bogie(M, bz, motor):
    yc = -1.15 + 0.43
    for az in (bz + 1.05, bz - 1.05):
        for s in (-1, 1):
            cyl_axis(M, (s * 0.60, yc, az), (1, 0, 0), 0.43, 0.065, "A:sw_wheel", 14, cap_mat="A:sw_steel_dark")
            cyl_axis(M, (s * 0.525, yc, az), (1, 0, 0), 0.46, 0.012, "A:sw_steel_dark", 14)  # flange
            box(M, s * 0.96, s * 1.12, yc - 0.12, yc + 0.12, az - 0.18, az + 0.18, "A:sw_underframe")  # axle box
        tube(M, (-0.75, yc, az), (0.75, yc, az), 0.07, "A:sw_steel_dark", 8)
    for s in (-1, 1):
        box(M, s * 0.95, s * 1.15, yc - 0.05, yc + 0.18, bz - 1.45, bz + 1.45, "A:sw_underframe")  # side frame
        cyl_axis(M, (s * 1.0, -0.42, bz), (0, 1, 0), 0.26, 0.09, "A:sw_rubber", 14)  # air spring
    box(M, -0.95, 0.95, yc + 0.0, yc + 0.22, bz - 0.25, bz + 0.25, "A:sw_underframe")  # transom
    if motor:
        for az in (bz + 0.55, bz - 0.55):
            cyl_axis(M, (0, yc + 0.05, az), (1, 0, 0), 0.25, 0.35, "A:sw_steel_dark", 12)
    for s in (-1, 1):
        for az in (bz + 1.05, bz - 1.05):
            box(M, s * 0.62, s * 0.80, yc - 0.1, yc + 0.25, az + (0.45 if az > bz else -0.45) - 0.08, az + (0.45 if az > bz else -0.45) + 0.08, "A:sw_steel_dark")

def breaker_cabinet(M, D):
    """Switchboard in car 2: left wall, where four seats of the middle bench are missing."""
    zh, zl = long_sections()[1]
    z0 = zl + 0.18 + 0.02; z1 = zh - 0.18 - 3 * 0.45 - 0.05
    s = -1
    x_front = 0.86
    box(M, s * x_front, s * 1.30, 0.0, 1.95, z0, z1, "A:sw_plastic_grey", skip=("+x", "-x"))
    # inner faces of the open cabinet + front trim
    xi0, xi1 = s * 1.0, s * (x_front + 0.02)
    quad(M, (xi0, 1.93, z0 + 0.02), (xi1, 1.93, z0 + 0.02), (xi1, 1.93, z1 - 0.02), (xi0, 1.93, z1 - 0.02), "A:sw_plastic_grey", (0, -1, 0))
    quad(M, (xi0, 0.06, z0 + 0.02), (xi1, 0.06, z0 + 0.02), (xi1, 0.06, z1 - 0.02), (xi0, 0.06, z1 - 0.02), "A:sw_plastic_grey", (0, 1, 0))
    quad(M, (xi0, 0.06, z0 + 0.02), (xi1, 0.06, z0 + 0.02), (xi1, 1.93, z0 + 0.02), (xi0, 1.93, z0 + 0.02), "A:sw_plastic_grey", (0, 0, 1))
    quad(M, (xi0, 0.06, z1 - 0.02), (xi1, 0.06, z1 - 0.02), (xi1, 1.93, z1 - 0.02), (xi0, 1.93, z1 - 0.02), "A:sw_plastic_grey", (0, 0, -1))
    for (a0, a1, b0, b1) in ((z0, z0 + 0.02, 0.0, 1.95), (z1 - 0.02, z1, 0.0, 1.95), (z0, z1, 0.0, 0.06), (z0, z1, 1.93, 1.95)):
        quad(M, (s * x_front, b0, a0), (s * x_front, b0, a1), (s * x_front, b1, a1), (s * x_front, b1, a0), "A:sw_plastic_grey", (-s, 0, 0))
    # open door (hinged at the rear edge, swung ~100 deg into the aisle)
    hz = z0
    door_len = z1 - z0 - 0.02
    a = math.radians(100)
    p0 = Vector((s * x_front, 0.05, hz)); p1 = p0 + Vector((s * -math.sin(a) * door_len * 0.0, 0, 0))
    dvec = Vector((-s * math.sin(a), 0, math.cos(a))) * door_len
    pts = [p0, p0 + dvec, p0 + dvec + Vector((0, 1.85, 0)), p0 + Vector((0, 1.85, 0))]
    n = Vector((0, 1, 0)).cross(dvec).normalized()
    M.face(pts, "A:sw_plastic_grey", n)
    M.face(list(reversed(pts)), "A:sw_plastic_grey", -n)
    c = p0 + dvec * 0.5 + Vector((0, 1.45, 0))
    decal(M, c + n * 0.003, n, (0, 1, 0), 0.30, 0.10, "A:lbl_breaker")
    decal(M, p0 + dvec * 0.5 + Vector((0, 1.05, 0)) + n * 0.003, n, (0, 1, 0), 0.22, 0.22, "A:hv_warning")
    # inside panel with breakers (emissive indicator lamps)
    zc = (z0 + z1) / 2 - 0.15
    quad(M, (s * 1.001, 0.06, z0), (s * 1.001, 0.06, z1), (s * 1.001, 1.93, z1), (s * 1.001, 1.93, z0), "A:sw_plastic_grey", (-s, 0, 0))
    decal(M, (s * 0.999, 1.0, zc), (-s, 0, 0), (0, 1, 0), min(z1 - z0 - 0.1, 1.1), 1.7, "A:breaker_inside", col=(1, 1, 1, 0))
    box(M, s * 0.98, s * 1.30, 0.0, 0.06, z0, z1, "A:sw_plastic_dark")
    box(M, s * 0.98, s * 1.30, 1.88, 1.95, z0, z1, "A:sw_plastic_dark")
    # main breaker lever (the thing to hold)
    ly = 1.12
    lz = z1 - 0.28  # beside the panel decal
    lp = Vector((s * 0.97, ly, lz))
    box(M, s * 0.93, s * 0.999, ly - 0.14, ly + 0.14, lz - 0.11, lz + 0.11, "A:sw_black")
    decal(M, (s * 0.929, ly + 0.2, lz), (-s, 0, 0), (0, 1, 0), 0.2, 0.067, "A:lbl_breaker")
    tube(M, (s * 0.93, ly, lz), (s * 0.80, ly + 0.08, lz), 0.016, "A:sw_steel", 8)
    tube(M, (s * 0.80, ly + 0.08, lz - 0.07), (s * 0.80, ly + 0.08, lz + 0.07), 0.024, "A:sw_red", 8, caps=True)
    # hazard stripe on the floor in front
    quad(M, (s * 0.55, 0.003, z0), (s * 0.85, 0.003, z0), (s * 0.85, 0.003, z1), (s * 0.55, 0.003, z1), "A:hazard", (0, 1, 0))
    D.markers.append({"name": "CTRL_Breaker", "pos": [s * 0.80, ly + 0.08, lz], "fwd": [-s, 0, 0]})
    D.markers.append({"name": "FX_Sparks", "pos": [s * 1.05, 1.25, zc], "fwd": [-s, 0, 0]})
    D.col(s * x_front, s * 1.3, 0, 1.95, z0, z1)
    D.lights.append({"kind": "point", "pos": [s * 0.95, 1.2, zc], "color": [1.0, 0.85, 0.6], "intensity": 0.15, "range": 1.6})

# ============================================================== per-car extras
AD_KEYS = ["ad_english", "ad_lager", "ad_onsen", "ad_mobile", "ad_museum", "ad_cram", "ad_notice", "ad_manners", "ad_magazine"]

def build_extras(n, cab_kind, rot):
    """Car n extras in CAR-LOCAL coords (car root unrotated). rot = True for car 6 (body is rotated 180)."""
    M = Mesh(f"Car{n}_Extras")
    D = CarData()
    rr = random.Random(100 + n)
    def tf(x, y, z):  # body-space -> car-local (car 6 body rotated 180 about the car centre)
        return (-x, y, -L - z) if rot else (x, y, z)
    def tn(v):
        return (-v[0], v[1], -v[2]) if rot else tuple(v)
    secs = long_sections()
    # above-window ads (body space positions, then transformed)
    for s in (-1, 1):
        lst = secs + [(END_R + 1.6, END_R + 0.1)] + ([(END_F - 0.1, END_F - 1.6)] if not cab_kind else [])
        for (zh, zl) in lst:
            for zc in ad_slots(zh, zl):
                c, nn, up = ad_geom(s, zc)
                c = c + nn * 0.008
                decal(M, tf(*c), tn(nn), tn(up), 0.46, 0.27, "A:" + rr.choice(AD_KEYS), flip=False)
    # hanging ads (double sided) in the long sections
    for (zh, zl) in secs:
        for zc in ((zh * 2 + zl) / 3, (zh + zl * 2) / 3):
            for face in (1, -1):
                c = (0, 2.08, zc + face * 0.002)
                decal(M, tf(*c), tn((0, 0, face)), (0, 1, 0), 0.52, 0.37, "A:" + rr.choice(AD_KEYS))
            for xx in (-0.24, 0.24):
                tube(M, tf(xx, 2.27, zc), tf(xx, 2.30, zc), 0.004, "A:sw_steel", 4)
            box(M, *sorted((tf(-0.27, 0, 0)[0], tf(0.27, 0, 0)[0])), 2.255, 2.27, *sorted((tf(0, 0, zc - 0.01)[2], tf(0, 0, zc + 0.01)[2])), "A:sw_plastic_grey")
    # priority labels on the rear-end windows (inside of the glass) and floor marking
    for s in (-1, 1):
        decal(M, tf(s * 1.42, 1.72, -18.8), tn((-s, 0, 0)), (0, 1, 0), 0.40, 0.125, "A:prio_label")
    decal(M, tf(0, 0.004, -18.6), (0, 1, 0), tn((0, 0, 1)), 0.9, 0.45, "A:prio_floor")
    # car number plates above the end doors (inside), + exterior body numbers and logos
    if not cab_kind:
        decal(M, tf(0, 2.02, END_F - 0.008), tn((0, 0, -1)), (0, 1, 0), 0.26, 0.13, f"A:carno_{n}")
    decal(M, tf(0, 2.02, END_R + 0.008), tn((0, 0, 1)), (0, 1, 0), 0.26, 0.13, f"A:carno_{n}")
    for s in (-1, 1):
        decal(M, tf(s * (WO + 0.006), 0.35, -19.0), tn((s, 0, 0)), (0, 1, 0), 0.6, 0.12, f"A:bodyno_{n}")
        decal(M, tf(s * (WO + 0.006), 1.40, -10.0 + 1.0 * s), tn((s, 0, 0)), (0, 1, 0), 0.0001, 0.0001, "A:sw_black") if False else None
        decal(M, tf(s * (WO + 0.006), 0.30, -10.0), tn((s, 0, 0)), (0, 1, 0), 1.0, 0.25, "A:logo")
        decal(M, tf(s * (WO + 0.006), 2.0, -10.0), tn((s, 0, 0)), (0, 1, 0), 0.56, 0.13, "A:dest_led", col=(1, 1, 1, 1))
    if cab_kind:
        # head lights (car 1) or tail lights (car 6) lit, always on (battery)
        for s in (-1, 1):
            if n == 1:
                decal(M, tf(s * 1.02, 0.39, 0.047), tn((0, 0, 1)), (0, 1, 0), 0.17, 0.10, "A:sw_lamp_head", col=UNPOWERED)
            else:
                decal(M, tf(s * 0.84, 0.39, 0.047), tn((0, 0, 1)), (0, 1, 0), 0.11, 0.10, "A:sw_lamp_tail", col=UNPOWERED)
    # emergency lamps (always lit, small, both ends)
    for zz in (-1.0 if not cab_kind else -2.6, -19.0):
        decal(M, tf(0, 2.296, zz), (0, -1, 0), tn((0, 0, 1)), 0.18, 0.06, "A:sw_lamp_green", col=UNPOWERED)
    # car 3: pantograph (raised to the contact wire at y = 3.95)
    if n == 3:
        pantograph(M, -3.2)
    # car 4: conductor's emergency brake panel on the rear end wall (right side)
    if n == 4:
        z = END_R + 0.01
        box(M, 0.55, 1.15, 0.95, 1.65, z, z + 0.12, "A:sw_cab_grey")
        decal(M, (0.85, 1.45, z + 0.122), (0, 0, 1), (0, 1, 0), 0.5, 0.25, "A:cond_buttons")
        decal(M, (0.85, 1.72, z + 0.01), (0, 0, 1), (0, 1, 0), 0.5, 0.083, "A:lbl_conductor")
        decal(M, (0.85, 0.88, z + 0.01), (0, 0, 1), (0, 1, 0), 0.42, 0.14, "A:lbl_ebrake")
        hp = Vector((0.85, 1.12, z + 0.2))
        box(M, 0.78, 0.92, 1.05, 1.19, z + 0.12, z + 0.17, "A:sw_black")
        tube(M, (0.85, 1.12, z + 0.17), (0.85, 1.12, z + 0.30), 0.015, "A:sw_steel", 8)
        tube(M, (0.75, 1.12, z + 0.30), (0.95, 1.12, z + 0.30), 0.025, "A:sw_red", 8, caps=True)
        decal(M, (0.85, 1.12, z + 0.121), (0, 0, 1), (0, 1, 0), 0.3, 0.3, "A:hazard")
        D.markers.append({"name": "CTRL_Brake2", "pos": [0.85, 1.12, z + 0.30], "fwd": [0, 0, 1]})
        D.colliders.append([0.85, 1.3, z + 0.08, 0.6, 0.7, 0.16])
    # cars 5 and 6: uncoupling lever in the aisle, 3 m behind the front gangway
    if n in (5, 6):
        z = -3.15
        box(M, -0.35, 0.35, 0.0, 0.006, z - 0.30, z + 0.30, "A:hazard")
        box(M, -0.12, 0.12, 0.0, 0.62, z - 0.10, z + 0.10, "A:sw_red")
        decal(M, (0, 0.45, z + 0.101), (0, 0, 1), (0, 1, 0), 0.22, 0.073, "A:lbl_release")
        decal(M, (0, 0.45, z - 0.101), (0, 0, -1), (0, 1, 0), 0.22, 0.073, "A:lbl_release")
        tube(M, (0, 0.62, z), (0, 0.86, z + 0.06), 0.018, "A:sw_steel", 8)
        tube(M, (-0.09, 0.87, z + 0.06), (0.09, 0.87, z + 0.06), 0.026, "A:sw_yellow", 8, caps=True)
        disc(M, (0, 0.621, z), (0, 1, 0), 0.05, "A:sw_black", 8)
        D.markers.append({"name": f"CTRL_Release_{n}", "pos": [0, 0.87, z + 0.06], "fwd": [0, 0, 1]})
        D.colliders.append([0, 0.31, z, 0.24, 0.62, 0.2])
    return M, D

def pantograph(M, z):
    yb = 2.53
    box(M, -0.7, 0.7, yb, yb + 0.12, z - 0.9, z + 0.9, "A:sw_steel_dark")
    for s in (-1, 1):
        cyl_axis(M, (s * 0.6, yb + 0.16, z + 0.7), (0, 1, 0), 0.07, 0.08, "A:sw_plastic_white", 8)
        cyl_axis(M, (s * 0.6, yb + 0.16, z - 0.7), (0, 1, 0), 0.07, 0.08, "A:sw_plastic_white", 8)
    knee = (0, 3.35, z - 0.75)
    tube(M, (0, yb + 0.15, z + 0.6), knee, 0.045, "A:sw_steel_dark", 8)
    tube(M, knee, (0, 3.9, z + 0.1), 0.03, "A:sw_steel_dark", 8)
    tube(M, (0, yb + 0.2, z + 0.3), (0, 3.2, z - 0.6), 0.015, "A:sw_steel_dark", 6)
    box(M, -0.95, 0.95, 3.91, 3.95, z + 0.0, z + 0.2, "A:sw_steel_dark")
    for s in (-1, 1):
        polytube(M, [(s * 0.95, 3.93, z + 0.1), (s * 1.1, 3.85, z + 0.1), (s * 1.18, 3.75, z + 0.1)], 0.015, "A:sw_steel_dark", 6)

# ============================================================== doors (separate moving objects)
def gangway_door():
    M = Mesh("GangwayDoor")
    w, h, t = 0.80, 1.90, 0.04
    x0, x1 = -w / 2, w / 2
    wy0, wy1, wx0, wx1 = 0.95, 1.80, -0.28, 0.28
    for (a0, a1, b0, b1) in ((x0, x1, 0.0, wy0), (x0, x1, wy1, h), (x0, wx0, wy0, wy1), (wx1, x1, wy0, wy1)):
        box(M, a0, a1, b0, b1, -t / 2, t / 2, "TR_Stainless")
    reveal_z(M, (wx0, wx1, wy0, wy1), -t / 2, t / 2, "A:sw_rubber")
    quad(M, (wx0, wy0, 0), (wx1, wy0, 0), (wx1, wy1, 0), (wx0, wy1, 0), "TR_GlassIn", (0, 0, 1))
    for zz in (-t / 2 - 0.012, t / 2 + 0.012):
        box(M, x0 + 0.05, x0 + 0.08, 0.85, 1.15, min(zz, zz * 0.6), max(zz, zz * 0.6), "A:sw_steel")
    decal(M, (0, 0.55, t / 2 + 0.001), (0, 0, 1), (0, 1, 0), 0.24, 0.24, "A:door_sticker")
    decal(M, (0, 0.55, -t / 2 - 0.001), (0, 0, -1), (0, 1, 0), 0.24, 0.24, "A:door_sticker")
    return M

def cab_door():
    M = Mesh("CabDoor")
    w, h, t = 0.60, 1.90, 0.04
    box(M, -w / 2, w / 2, 0.0, 1.05, -t / 2, t / 2, "A:sw_cab_grey")
    box(M, -w / 2, w / 2, 1.70, h, -t / 2, t / 2, "A:sw_cab_grey")
    box(M, -w / 2, -w / 2 + 0.08, 1.05, 1.70, -t / 2, t / 2, "A:sw_cab_grey")
    box(M, w / 2 - 0.08, w / 2, 1.05, 1.70, -t / 2, t / 2, "A:sw_cab_grey")
    quad(M, (-w / 2 + 0.08, 1.05, 0), (w / 2 - 0.08, 1.05, 0), (w / 2 - 0.08, 1.70, 0), (-w / 2 + 0.08, 1.70, 0), "TR_GlassIn", (0, 0, 1))
    decal(M, (0, 1.85, -t / 2 - 0.001), (0, 0, -1), (0, 1, 0), 0.3, 0.06, "A:sw_black")
    return M

# ============================================================== materials (Blender preview only)
_mats = {}
def load_img(name, non_color=False):
    p = os.path.join(GEN, name)
    if not os.path.exists(p):
        return None
    img = bpy.data.images.load(p, check_existing=True)
    if non_color:
        img.colorspace_settings.name = "Non-Color"
    return img

def get_mat(name):
    if name in _mats:
        return _mats[name]
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    def tex(img_name, non_color=False):
        n = nt.nodes.new("ShaderNodeTexImage"); n.image = load_img(img_name, non_color)
        return n
    if name == "TR_Atlas":
        nt.links.new(tex("train_atlas_diff.png").outputs["Color"], bsdf.inputs["Base Color"])
        nt.links.new(tex("train_atlas_emis.png").outputs["Color"], bsdf.inputs["Emission Color"])
        bsdf.inputs["Emission Strength"].default_value = 2.0
        bsdf.inputs["Roughness"].default_value = 0.45
    elif name in ("TR_Moquette", "TR_MoquettePrio"):
        nt.links.new(tex("moquette_diff.png" if name == "TR_Moquette" else "moquette_prio_diff.png").outputs["Color"], bsdf.inputs["Base Color"])
        bsdf.inputs["Roughness"].default_value = 0.9
    elif name == "TR_Floor":
        nt.links.new(tex("floor_diff.png").outputs["Color"], bsdf.inputs["Base Color"]); bsdf.inputs["Roughness"].default_value = 0.55
    elif name == "TR_Wall":
        nt.links.new(tex("wall_diff.png").outputs["Color"], bsdf.inputs["Base Color"]); bsdf.inputs["Roughness"].default_value = 0.45
    elif name == "TR_Stainless":
        nt.links.new(tex("stainless_diff.png").outputs["Color"], bsdf.inputs["Base Color"])
        bsdf.inputs["Metallic"].default_value = 1.0; bsdf.inputs["Roughness"].default_value = 0.3
    elif name == "TR_Lamp":
        bsdf.inputs["Base Color"].default_value = (1, 1, 1, 1)
        bsdf.inputs["Emission Color"].default_value = (1.0, 0.97, 0.92, 1); bsdf.inputs["Emission Strength"].default_value = 12.0
    elif name in ("TR_Glass", "TR_GlassIn"):
        bsdf.inputs["Base Color"].default_value = (0.02, 0.03, 0.03, 1)
        bsdf.inputs["Roughness"].default_value = 0.02
        bsdf.inputs["Alpha"].default_value = 0.25
        try:
            m.surface_render_method = "BLENDED"
        except Exception:
            pass
    _mats[name] = m
    return m

# ============================================================== main
def to_list(v):
    return [round(float(c), 5) for c in v]

def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    col = bpy.data.collections.new("Train")
    bpy.context.scene.collection.children.link(col)
    bodies = {}
    stats = {}
    for kind in ("cab", "mid", "mid2"):
        M, D = build_car(kind)
        bodies[kind] = (M, D)
        stats[M.name] = M.tris()
    layout = {"cars": {}, "windows": window_apertures("mid"), "doorWindows": door_windows(), "bodyTris": stats}
    objs = []
    for kind, (M, D) in bodies.items():
        objs.append(M.build(col))
    car_kind = {1: "cab", 2: "mid2", 3: "mid", 4: "mid", 5: "mid", 6: "cab"}
    for n in range(1, 7):
        kind = car_kind[n]
        rot = n == 6
        E, ED = build_extras(n, kind == "cab", rot)
        stats[E.name] = E.tris()
        objs.append(E.build(col))
        M, D = bodies[kind]
        def tf(p):
            return [-p[0], p[1], -L - p[2]] if rot else list(p)
        def tv(v):
            return [-v[0], v[1], -v[2]] if rot else list(v)
        markers = []
        for mk in D.markers:
            if mk.get("carOnly") and n != 1:
                continue
            nm = mk["name"]
            if rot and nm.startswith("GANGWAY_"):
                nm = "GANGWAY_Front" if nm == "GANGWAY_Rear" else "GANGWAY_Rear"
            markers.append({"name": nm, "pos": to_list(tf(mk["pos"])), "fwd": to_list(tv(mk["fwd"]))})
        for mk in ED.markers:
            markers.append({"name": mk["name"], "pos": to_list(mk["pos"]), "fwd": to_list(mk["fwd"])})
        # LCD anchors: right-side (+x in car-local) screens = LCD_0..3 ordered front to back; all screens listed
        lcds = []
        for l in D.lcds:
            p, f, u = tf(l["pos"]), tv(l["fwd"]), tv(l["up"])
            lcds.append({"pos": to_list(p), "fwd": to_list(f), "up": to_list(u), "w": l["w"], "h": l["h"], "z": p[2], "right": p[0] > 0})
        right = sorted([l for l in lcds if l["right"]], key=lambda l: -l["z"])
        for i, l in enumerate(right):
            markers.append({"name": f"LCD_{i}", "pos": l["pos"], "fwd": l["fwd"], "up": l["up"]})
        cols = []
        for c in D.colliders:
            cc = tf(c[:3])
            cols.append(to_list(cc + c[3:]))
        for c in ED.colliders:
            cols.append(to_list(c))
        lights = []
        for l in D.lights + ED.lights:
            q = dict(l); q["pos"] = to_list(tf(l["pos"])); lights.append(q)
        doors = []
        for d in D.doors:
            if d["type"] == "cab" and n == 6:
                locked = True
            else:
                locked = False
            end = d["end"]
            if rot and end in ("front", "rear"):
                end = "front" if end == "rear" else "rear"
            sl = tv(d["slide"])
            doors.append({"type": d["type"], "end": end, "pos": to_list(tf(d["pos"])), "slide": to_list(sl), "locked": locked,
                          "rotY": 180 if rot else 0})
        layout["cars"][str(n)] = {"body": M.name, "bodyRotY": 180 if rot else 0, "bodyOffset": [0, 0, -L] if rot else [0, 0, 0],
                                  "extras": E.name, "markers": markers, "colliders": cols, "lights": lights, "lcds": lcds,
                                  "doors": doors, "probe": {"center": to_list(tf(D.probe["center"])), "size": D.probe["size"]}}
    objs.append(gangway_door().build(col))
    objs.append(cab_door().build(col))
    layout["tris"] = stats
    print("TRIS", json.dumps(stats))
    os.makedirs(EXPORT, exist_ok=True)
    with open(os.path.join(EXPORT, "train_layout.json"), "w") as f:
        json.dump(layout, f, indent=1)
    with open(os.path.join(GEN, "window_apertures.json"), "w") as f:
        json.dump([list(w) for w in window_apertures("mid")] + [list(w) for w in door_windows()], f)
    return objs, layout

def export_fbx():
    os.makedirs(EXPORT, exist_ok=True)
    fbx = os.path.join(EXPORT, "Train.fbx")
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=False, object_types={"MESH", "EMPTY"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
                             bake_space_transform=True, mesh_smooth_type="FACE", use_mesh_modifiers=True,
                             path_mode="STRIP", embed_textures=False, add_leaf_bones=False, colors_type="LINEAR")
    print("EXPORTED", fbx)

# ---------------------------------------------------------------- preview
CAMS = {  # Unity-space position, forward, fov
    "inside": ((0.25, 1.62, -16.8), (0, -0.04, 1), 70),
    "inside2": ((-0.6, 1.5, -6.0), (0.75, -0.1, -0.65), 70),
    "cab": ((-0.2, 1.62, -1.75), (0, -0.12, 1), 70),
    "outside": ((5.0, 1.0, -4.0), (-0.75, 0.0, -0.65), 50),
    "end": ((2.2, 1.2, 4.5), (-0.4, -0.05, -1), 50),
}

def preview(path, cam, res, objs, layout):
    sc = bpy.context.scene
    # place three cars side by side like the real consist for context (cab + mid + mid2)
    if not getattr(preview, "setup", False):
        preview.setup = True
        names = {o.name: o for o in objs}
        mid = names.get("Car_Mid_Body"); mid2 = names.get("Car_Mid2_Body")
        for o, dz in ((mid2, -20.5), (mid, -41.0)):
            if o:
                o.location = U2B((0, 0, dz))
        for n, o in (("Car1_Extras", 0), ("Car2_Extras", -20.5), ("Car3_Extras", -41.0)):
            if n in names:
                names[n].location = U2B((0, 0, o))
        for n in ("Car4_Extras", "Car5_Extras", "Car6_Extras", "GangwayDoor", "CabDoor"):
            if n in names:
                names[n].hide_render = True
        for (n, dz) in ((1, 0.0), (2, -20.5), (3, -41.0)):
            for l in layout["cars"][str(n)]["lights"]:
                if l["kind"] == "rect":
                    ld = bpy.data.lights.new("strip", "AREA"); ld.shape = "RECTANGLE"
                    ld.size, ld.size_y = l["size"][0], l["size"][1]
                    ld.energy = 900; ld.color = l["color"]
                    ob = bpy.data.objects.new("strip", ld)
                    p = l["pos"]; ob.location = U2B((p[0], p[1], p[2] + dz))
                    ob.rotation_euler = (0, 0, 0)
                    sc.collection.objects.link(ob)
        world = bpy.data.worlds.new("night"); sc.world = world; world.use_nodes = True
        bg = world.node_tree.nodes["Background"]
        bg.inputs["Color"].default_value = (0.02, 0.025, 0.035, 1); bg.inputs["Strength"].default_value = 1.0
        sun = bpy.data.lights.new("moon", "SUN"); sun.energy = 0.15; sun.color = (0.6, 0.7, 1.0)
        so = bpy.data.objects.new("moon", sun); so.rotation_euler = (math.radians(40), 0, math.radians(60)); sc.collection.objects.link(so)
        cd = bpy.data.cameras.new("cam")
        co = bpy.data.objects.new("cam", cd); sc.collection.objects.link(co); sc.camera = co
        sc.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE"
        sc.eevee.taa_render_samples = int(arg("--samples", 24))
        for attr, val in (("use_raytracing", True), ("use_shadows", True)):
            try:
                setattr(sc.eevee, attr, val)
            except Exception:
                pass
        sc.view_settings.view_transform = "AgX"
        sc.view_settings.look = "AgX - Medium High Contrast"
        sc.view_settings.exposure = 0.0
        w, h = (int(v) for v in res.split("x"))
        sc.render.resolution_x, sc.render.resolution_y = w, h
    pos, fwd, fov = CAMS[cam]
    co = sc.camera
    co.location = U2B(pos)
    co.rotation_euler = U2B(Vector(fwd).normalized()).to_track_quat("-Z", "Y").to_euler()
    co.data.angle = math.radians(fov)
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)
    print("RENDERED", path)

if __name__ == "__main__":
    objs, layout = main()
    if "--export" in argv:
        export_fbx()
    if arg("--render"):
        os.makedirs(os.path.dirname(os.path.join(ROOT, arg("--render"))), exist_ok=True)
        for c in arg("--cam", "inside").split(","):
            preview(os.path.join(ROOT, arg("--render").replace("{cam}", c)), c, arg("--res", "960x540"), objs, layout)
