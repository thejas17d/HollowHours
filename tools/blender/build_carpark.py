"""Hollow Hours - Car Park (Iron II) procedural arena generator (owner: carpark-art).

Run headless through tools/with_lock.py (see docs/ARCHITECTURE.md):
  blender -b --python tools/blender/build_carpark.py -- [--seed N] [--export] [--render art/renders/carpark/bl_{cam}.png --cam a,b]
Needs art/generated/carpark/* (python -I tools/blender/carpark_textures.py) and visuals' art/generated/* (alley atlases).

A 4-level multi-storey car park (光陽パーキング, fictional) in an emptied, rainy Tokyo night:
ground + 3 decks (floor y = 0/3/6/9 in Unity), roof slab at 12, scissor ramps in the central core, two stair towers,
a dead lift, ground-floor entrance (height bar, ticket / pay machines, booth, gate arms) and the exit shutter + control
panel, ~55 procedural cars, signage, pipes, cable trays, drains, oil stains, leaves, litter, a surrounding city block,
street, elevated expressway and skyline.

Blender axes: X = Unity X (across, 40 m), Y = Unity Z (along, 60 m, entrance at -Y), Z = Unity Y (up).
Outputs (art/export/carpark/):
  CarPark.fbx         static geometry per level / side (Unity culls + static-batches by material), Decals_*, Mesh_* (steel
                      mesh, alpha cut-out), LightCones, COL_Structure (collision only), Shutter (moving), Flicker_## (lit tubes
                      toggled at runtime), Skyline / City_* / Expressway
  CarPark_Cars.fbx    CarMesh_###_LOD0 / _LOD1 / _Hazard in car-local coordinates (Unity places them from the layout)
  carpark_layout.json Unity coordinates: markers (exact spec names), cars, lights, shutter, probes, rain edges, leaks, stats
Every mesh carries the WetLit vertex masks (R grime, G puddle bias, B rust, A rain exposure). Exposure inside the deck is
wind-driven rain from the open sides (deeper on the south-west), not sky visibility.
"""
import bpy, math, random, json, os, sys, zlib
from mathutils import Vector, Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import build_alley as BA
import carpark_common as C
import carpark_cars as CARS
from carpark_common import CB, b2u

ROOT = C.ROOT
EXPORT = C.EXPORT
argv = BA.argv
arg = BA.arg
SEED = int(arg("--seed", 17))
R = random.Random(SEED)

# ============================================================== layout constants (metres)
XW, YL = 20.0, 30.0             # half width / half length of the slab footprint
LV = [0.0, 3.0, 6.0, 9.0]       # floor levels (1F..4F)
ROOF = 12.0
SLAB = 0.25
CLEAR = 2.25                    # floor -> beam soffit
PAR_H = 1.0                     # parapet height
MESH_TOP = 2.1
COLX = [-19.5, -9.3, -4.3, 4.3, 9.3, 19.5]
COLY = [-29.5, -22.5, -15.0, -7.5, 0.0, 7.5, 15.0, 22.5, 29.5]
STRIP_A = (-3.9, -0.3)
STRIP_B = (0.3, 3.9)
RAMP_Y = (-10.5, 10.5)
RAMPS = {  # name: (strip, from level, y_start, y_end)
    "R0": (STRIP_A, 0, -10.5, 10.5),
    "R1": (STRIP_B, 1, 10.5, -10.5),
    "R2": (STRIP_A, 2, -10.5, 10.5),
}
VOIDS = {0: [(-3.9, -0.3, -10.5, 10.5)], 1: [(-3.9, 3.9, -10.5, 10.5)], 2: [(-3.9, 3.9, -10.5, 10.5)], 3: [(-3.9, 0.0, -10.5, 10.5)]}
# stair A tower (north), stair B + lift tower (east)
TA = dict(x0=-15.6, x1=-9.8, y0=30.0, y1=33.2, door=(-11.4, -10.2))
TB = dict(x0=20.0, x1=23.2, y0=-24.6, y1=-19.0, door=(-20.3, -19.3))
LIFT = dict(x0=20.0, x1=22.8, y0=-18.8, y1=-16.2, door=(-18.1, -17.1))
# ground floor front (south, y = -30): entry lane, island pier, exit lane, booth
ENTRY = (-16.5, -13.0)
EXITL = (-11.6, -8.0)
BOOTH = (-6.9, -4.7, -29.8, -27.2)
LEVEL_COLOR = ["cp_lv1", "cp_lv2", "cp_lv3", "cp_lv4"]

LIGHTS = []        # dicts in Blender coords, converted on export
MARKERS = []       # (path, pos, fwd)
LEAKS = []         # ceiling drip points (Blender coords)
CAR_LIST = []
HIDES = []
FUSES = []

# ============================================================== small helpers
def facec(B, pts, mat, cols, uvs=None):
    """Face with per-corner vertex masks."""
    pts = [(float(p[0]), float(p[1]), float(p[2])) for p in pts]
    if uvs is None:
        uvs = BA.world_uv(pts, mat)
    base = len(B.verts)
    B.verts.extend(pts)
    B.faces.append(tuple(range(base, base + len(pts))))
    B.uvs.append(uvs)
    B.mats.append(mat)
    B.cols.append([list(c) for c in cols])


def light(kind, pos, color, intensity, rng, mode="baked", **kw):
    d = {"kind": kind, "pos": tuple(pos), "color": tuple(color), "intensity": intensity, "range": rng, "mode": mode}
    d.update(kw)
    LIGHTS.append(d)
    return d


def marker(path, pos, fwd=(0, 1, 0)):
    MARKERS.append((path, tuple(pos), tuple(fwd)))


def hnoise(x, y, s=0):
    return BA.vnoise(x, y, s)


def in_rect(x, y, r):
    return r[0] <= x <= r[1] and r[2] <= y <= r[3]


def is_void(lv, x, y):
    return any(in_rect(x, y, v) for v in VOIDS[lv])


def ramp_profile(s, total=21.0, T=2.4, rise=3.0):
    m = rise / (total - T)
    if s <= 0:
        return 0.0
    if s >= total:
        return rise
    if s < T:
        return m * s * s / (2 * T)
    if s > total - T:
        return rise - m * (total - s) ** 2 / (2 * T)
    return m * T / 2 + m * (s - T)


def ramp_z(name, y):
    strip, lv, y0, y1 = RAMPS[name]
    s = (y - y0) * (1 if y1 > y0 else -1)
    return LV[lv] + ramp_profile(s)


# drainage: gullies near the open edges and in the side aisles; floors fall toward them a little
GULLIES = [(sx * 19.35, y) for sx in (-1, 1) for y in (-26.25, -18.75, -11.25, -3.75, 3.75, 11.25, 18.75, 26.25)] + \
          [(x, sy * 29.35) for sy in (-1, 1) for x in (-15.0, -5.0, 5.0, 15.0)] + [(sx * 12.3, sy * 18.75) for sx in (-1, 1) for sy in (-1, 1)]


def floor_h(lv, x, y):
    if lv < 0:
        return 0.0
    d = 0.0
    for gx, gy in GULLIES:
        dd = (x - gx) ** 2 + (y - gy) ** 2
        if dd < 16:
            d -= 0.028 * math.exp(-dd / 4.5)
    edge = max(0.0, (abs(x) - 16.0) / 4.0) * 0.012 + max(0.0, (abs(y) - 26.0) / 4.0) * 0.012
    return LV[lv] + max(-0.032, d - edge)


# wind-driven rain exposure from the open sides (west / south deeper)
OPEN_EDGES = [  # (axis, coord, lo, hi, depth): axis 'x' = vertical line x = coord, y in [lo, hi]
    ("x", -XW, -YL, YL, 5.0), ("x", XW, -YL, TB["y0"], 2.6), ("x", XW, LIFT["y1"], YL, 2.6),
    ("y", -YL, -XW, XW, 4.4), ("y", YL, -XW, TA["x0"], 2.4), ("y", YL, TA["x1"], XW, 2.4),
]


def exposure_inside(p, n):
    x, y, z = p
    best = 0.0
    for ax, c, lo, hi, depth in OPEN_EDGES:
        if ax == "x":
            t = min(max(y, lo), hi); d = math.hypot(x - c, y - t); toward = Vector((math.copysign(1, c), 0, 0))
        else:
            t = min(max(x, lo), hi); d = math.hypot(y - c, x - t); toward = Vector((0, math.copysign(1, c), 0))
        e = max(0.0, 1.0 - max(0.0, d - 0.25) / depth) ** 1.35
        nd = Vector(n).dot(toward)
        if nd < -0.4:            # faces turned away from the opening stay drier
            e *= 0.45
        best = max(best, e)
    if n[2] < -0.5:              # soffits: only the very edge gets wet
        best *= 0.35
    if best > 0:
        best *= 0.75 + 0.25 * hnoise(x * 0.6, y * 0.6 + z, 9)
    for lx, ly, lz, rr in LEAKS:   # ceiling leaks: a wet patch under each
        if abs(z - lz) < 1.5:
            dd = math.hypot(x - lx, y - ly)
            if dd < rr:
                best = max(best, (1 - dd / rr) * 0.9)
    return min(1.0, best)


def inside_footprint(p):
    return abs(p[0]) < XW - 0.01 and abs(p[1]) < YL - 0.01


# ============================================================== builders
BUILDERS = {}


def nb(name, cls=CB):
    if name not in BUILDERS:
        BUILDERS[name] = cls(name)
    return BUILDERS[name]


def grp(lv, x):
    return nb(f"L{lv}_{'W' if x < 0 else 'E'}")


# floor paint (lines, bay numbers, arrows, hatching, painted text) lives in its own objects Marks_L<n> with the
# alpha cut-out material CP_Marks (same atlas): Unity bakes them without casting shadows onto the floor below.
MARK_KEYS = ("floor_slow", "floor_stop", "floor_exit", "floor_up", "floor_down", "floor_arrow", "floor_lv",
             "line_white", "line_yellow", "hatch_", "num_", "numbers")


def marks_builder(z):
    lv = 0
    for i, l in enumerate(LV):
        if z >= l - 0.6:
            lv = i
    return nb(f"Marks_L{lv}")


_aquad_atlas = C.aquad


def _aquad_marks(B, p0, p1, p2, p3, name, col=None, flip=False):
    if name.startswith(MARK_KEYS):
        u0, v0, u1, v1 = C.rect(name)
        if flip:
            u0, u1 = u1, u0
        z = min(p[2] for p in (p0, p1, p2, p3))
        marks_builder(z).face([tuple(p0), tuple(p1), tuple(p2), tuple(p3)], "CP_Marks", [(u0, v0), (u1, v0), (u1, v1), (u0, v1)], col)
        return
    _aquad_atlas(B, p0, p1, p2, p3, name, col, flip)


C.aquad = _aquad_marks


COL = None   # collision builder


def colbox(x0, x1, y0, y1, z0, z1):
    BA.box(COL, min(x0, x1), max(x0, x1), min(y0, y1), max(y0, y1), min(z0, z1), max(z0, z1), "CP_Concrete")


# ============================================================== floors, soffits, beams
def grid_lines(lo, hi, step, extra):
    vals = set()
    v = lo
    while v <= hi + 1e-6:
        vals.add(round(v, 4)); v += step
    for e in extra:
        if lo <= e <= hi:
            vals.add(round(e, 4))
    return sorted(vals)


GX = grid_lines(-XW, XW, 1.25, [-3.9, -0.3, 0.0, 0.3, 3.9, -4.0, 4.0])
GY = grid_lines(-YL, YL, 1.25, [-10.5, 10.5])


def floor_masks(lv, x, y):
    """Per-vertex masks for deck floors: R grime, G puddle bias, B 0, A exposure (filled later)."""
    e = exposure_inside((x, y, LV[lv]), (0, 0, 1))
    g = 0.0
    for gx, gy in GULLIES:
        dd = math.hypot(x - gx, y - gy)
        if dd < 2.2:
            g = max(g, 1 - dd / 2.2)
    g = g * 0.8 + e * 0.55 + (hnoise(x * 0.45, y * 0.45, lv + 30) - 0.55) * 0.6
    for lx, ly, lz, rr in LEAKS:
        if abs(LV[lv] - lz) < 1.0 and math.hypot(x - lx, y - ly) < rr:
            g = max(g, 0.85 * (1 - math.hypot(x - lx, y - ly) / rr) + 0.2)
    grime = 0.35 + 0.45 * hnoise(x * 0.3, y * 0.3, lv + 50) + (0.25 if abs(abs(x) - 12.3) < 1.2 else 0.0)
    return [min(1, grime), max(0.0, min(1.0, g)), 0.0, e]


def build_floor(lv):
    for i in range(len(GX) - 1):
        for j in range(len(GY) - 1):
            x0, x1, y0, y1 = GX[i], GX[i + 1], GY[j], GY[j + 1]
            cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
            if is_void(lv, cx, cy):
                continue
            B = grp(lv, cx)
            pts = [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]
            facec(B, [(px, py, floor_h(lv, px, py)) for px, py in pts], "CP_Floor", [floor_masks(lv, px, py) for px, py in pts])
            COL.face([(x0, y0, LV[lv]), (x1, y0, LV[lv]), (x1, y1, LV[lv]), (x0, y1, LV[lv])], "CP_Concrete")
            # soffit of this slab (ceiling of the storey below)
            if lv > 0:
                Bs = grp(lv - 1, cx)
                zs = LV[lv] - SLAB
                facec(Bs, [(x0, y0, zs), (x0, y1, zs), (x1, y1, zs), (x1, y0, zs)], "CP_Concrete",
                      [[0.75 + 0.25 * hnoise(x0 * 0.4, y0 * 0.4, 7), 0, 0, 0]] * 4)
    # roof slab soffit (ceiling of 4F) + roof top
    for i in range(len(GX) - 1):
        for j in range(len(GY) - 1):
            x0, x1, y0, y1 = GX[i], GX[i + 1], GY[j], GY[j + 1]
            if lv == 3:
                zs = ROOF - SLAB
                facec(grp(3, (x0 + x1) / 2), [(x0, y0, zs), (x0, y1, zs), (x1, y1, zs), (x1, y0, zs)], "CP_Concrete",
                      [[0.75 + 0.25 * hnoise(x0 * 0.4, y0 * 0.4, 7), 0, 0, 0]] * 4)


def slab_edges():
    """Slab edge faces around voids (deck edge thickness) + perimeter slab edge (outer facade band)."""
    for lv in (1, 2, 3):
        z1, z0 = LV[lv], LV[lv] - SLAB
        for (vx0, vx1, vy0, vy1) in VOIDS[lv]:
            B = grp(lv, 0.5 if vx1 > 0.1 else -0.5)
            for (a, b, out) in (((vx0, vy0), (vx0, vy1), (1, 0, 0)), ((vx1, vy1), (vx1, vy0), (-1, 0, 0)),
                                ((vx1, vy0), (vx0, vy0), (0, 1, 0)), ((vx0, vy1), (vx1, vy1), (0, -1, 0))):
                C.oface(B, [(a[0], a[1], z0), (b[0], b[1], z0), (b[0], b[1], z1), (a[0], a[1], z1)], "CP_Concrete", out)
                # edge beam hanging under the void edge
                C.oface(B, [(a[0], a[1], z0 - 0.45), (b[0], b[1], z0 - 0.45), (b[0], b[1], z0), (a[0], a[1], z0)], "CP_Concrete", out)


def beams(lv):
    """Down-stand beams under the slab above storey lv: transverse at the column lines + perimeter edge beams."""
    if lv >= 3:
        zt = ROOF - SLAB
        above = None
    else:
        zt = LV[lv + 1] - SLAB
        above = lv + 1
    zb = LV[lv] + CLEAR
    for y in COLY:
        if abs(y) > 29:
            continue
        # split the beam where the slab above has a void (ramps pass under there)
        segs = [(-XW + 0.2, XW - 0.2)]
        if above is not None:
            for (vx0, vx1, vy0, vy1) in VOIDS[above]:
                if vy0 <= y <= vy1:
                    new = []
                    for a, b in segs:
                        if b <= vx0 or a >= vx1:
                            new.append((a, b))
                        else:
                            if a < vx0:
                                new.append((a, vx0))
                            if b > vx1:
                                new.append((vx1, b))
                    segs = new
        for a, b in segs:
            for xa, xb in ((a, min(b, 0.0)), (max(a, 0.0), b)):
                if xb - xa > 0.05:
                    BA.box(grp(lv, (xa + xb) / 2), xa, xb, y - 0.2, y + 0.2, zb, zt, "CP_Concrete", skip=("+z",))
    # perimeter edge beams (inside face visible from the deck, outer face = facade band)
    for sx in (-1, 1):
        x0, x1 = sorted((sx * XW, sx * (XW - 0.3)))
        BA.box(grp(lv, sx), x0, x1, -YL, YL, zb, zt + SLAB, "CP_Concrete", skip=("-y", "+y"))
    for sy in (-1, 1):
        y0, y1 = sorted((sy * YL, sy * (YL - 0.3)))
        for xa, xb in ((-XW, 0.0), (0.0, XW)):
            BA.box(grp(lv, (xa + xb) / 2), xa, xb, y0, y1, zb, zt + SLAB, "CP_Concrete", skip=("-x", "+x"))


def columns(lv):
    zt = (LV[lv + 1] if lv < 3 else ROOF) - SLAB
    z0 = LV[lv]
    cols = []
    for x in COLX:
        for y in COLY:
            if abs(x) < 5 and abs(y) == 15.0:
                continue           # cross-aisle span (transfer beam)
            if x == -9.3 and y == -29.5:
                continue           # exit lane opening on the ground floor
            if abs(x) == 4.3 and abs(y) == 29.5:
                continue
            cols.append((x, y, 0.3))
    for y in (-7.5, 0.0, 7.5):
        cols.append((0.0, y, 0.22))
    for (x, y, h) in cols:
        B = grp(lv, x if x != 0 else -0.1)
        BA.CTX["grime"], BA.CTX["rust"] = 0.9, 0.3
        BA.bbox(B, x - h, x + h, y - h, y + h, z0, zt, "CP_Concrete", bev=0.025, skip=("-z", "+z"))
        colbox(x - h, x + h, y - h, y + h, z0, zt)
        if abs(x) > 19 or abs(y) > 29:
            continue
        # hazard stripes at the foot + level colour band + floor plates on the aisle faces
        for (n, fx, fy) in (((1, 0, 0), x + h, y), ((-1, 0, 0), x - h, y), ((0, 1, 0), x, y + h), ((0, -1, 0), x, y - h)):
            up = (0, 0, 1)
            w = 2 * h - 0.04
            C.panel_quad(B, (fx, fy, z0 + 0.25), n, up, w, 0.4, "hazard", off=0.004)
            # level band
            c = Vector((fx, fy, z0 + 1.8)) + Vector(n) * 0.004
            right = Vector(up).cross(Vector(n)).normalized()
            pts = [c - right * h - Vector((0, 0, 0.3)), c + right * h - Vector((0, 0, 0.3)), c + right * h + Vector((0, 0, 0.3)), c - right * h + Vector((0, 0, 0.3))]
            B.face([tuple(p) for p in pts], LEVEL_COLOR[lv])
            if x != 0 and (abs(abs(x) - 9.3) < 0.1 or abs(abs(x) - 4.3) < 0.1) and n[1] == 0:
                C.panel_quad(B, (fx, fy, z0 + 1.8), n, up, min(0.5, w), min(0.5, w), f"floor_{lv + 1}F", off=0.008)
        # rust / water streak decals under the band, soot at the top
        if R.random() < 0.5:
            n = R.choice([(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0)])
            C.ndecal(nb(f"Decals_L{lv}"), (x + n[0] * h, y + n[1] * h, z0 + 1.0), n, (0, 0, 1), 0.5, 1.3, R.choice(["streak_0", "streak_1"]), R.uniform(0.4, 0.8))
    return cols


# ============================================================== perimeter: parapets, mesh, ground floor front
def perimeter(lv):
    z0 = LV[lv]
    zt = (LV[lv + 1] if lv < 3 else ROOF) - SLAB
    M = nb(f"Mesh_L{lv}")
    BA.CTX["grime"], BA.CTX["rust"] = 0.8, 0.5
    segs = []   # (axis, coord, lo, hi, inward normal sign)
    # west / east
    segs.append(("x", -XW, -YL, YL, 1))
    for (lo, hi) in ((-YL, TB["y0"]), (TB["y1"], LIFT["y0"]), (LIFT["y1"], YL)):
        segs.append(("x", XW, lo, hi, -1))
    # north (stair A tower interrupts)
    segs.append(("y", YL, -XW, TA["x0"], -1))
    segs.append(("y", YL, TA["x1"], XW, -1))
    # south (ground floor: entrance wall instead)
    if lv == 0:
        segs.append(("y", -YL, -4.5, XW, 1))
    else:
        segs.append(("y", -YL, -XW, XW, 1))
    for ax, c, lo, hi, s in segs:
        t = 0.2
        if ax == "x":
            x0, x1 = sorted((c, c + s * t))
            B = grp(lv, c)
            BA.box(B, x0, x1, lo, hi, z0, z0 + PAR_H, "CP_Concrete", skip=("-z",))
            colbox(x0, x1, lo, hi, z0, zt)
            # level colour stripe on the inner face
            xi = c + s * (t + 0.003)
            oface_strip(B, (xi, lo, z0 + 0.78), (xi, hi, z0 + 0.78), 0.08, (s, 0, 0), LEVEL_COLOR[lv])
            mesh_run(M, B, (xi - s * 0.1, lo, z0 + PAR_H), (xi - s * 0.1, hi, z0 + PAR_H), (s, 0, 0), lv)
        else:
            y0, y1 = sorted((c, c + s * t))
            B = grp(lv, (lo + hi) / 2)
            BA.box(B, lo, hi, y0, y1, z0, z0 + PAR_H, "CP_Concrete", skip=("-z",))
            colbox(lo, hi, y0, y1, z0, zt)
            yi = c + s * (t + 0.003)
            oface_strip(B, (lo, yi, z0 + 0.78), (hi, yi, z0 + 0.78), 0.08, (0, s, 0), LEVEL_COLOR[lv])
            mesh_run(M, B, (lo, yi - s * 0.1, z0 + PAR_H), (hi, yi - s * 0.1, z0 + PAR_H), (0, s, 0), lv)
        # streaks below the parapet top on the outside, and dirt at the inner base
        L_ = hi - lo
        for k in range(int(L_ / 6)):
            u = lo + R.uniform(0, L_)
            if ax == "x":
                C.ndecal(nb(f"Decals_L{lv}"), (c, u, z0 + 0.55), (-s, 0, 0), (0, 0, 1), 1.0, 0.9, R.choice(["streak_0", "streak_1", "rust_run"]), 0.7, off=0.006)
                C.ndecal(nb(f"Decals_L{lv}"), (c + s * 0.2, u, z0 + 0.25), (s, 0, 0), (0, 0, 1), 2.4, 0.5, "dirt_band", 0.6)
            else:
                C.ndecal(nb(f"Decals_L{lv}"), (u, c, z0 + 0.55), (0, -s, 0), (0, 0, 1), 1.0, 0.9, R.choice(["streak_0", "streak_1", "rust_run"]), 0.7, off=0.006)
                C.ndecal(nb(f"Decals_L{lv}"), (u, c + s * 0.2, z0 + 0.25), (0, s, 0), (0, 0, 1), 2.4, 0.5, "dirt_band", 0.6)
    if lv == 0:
        ground_front()


def oface_strip(B, a, b, h, n, mat):
    a, b = Vector(a), Vector(b)
    C.oface(B, [a - Vector((0, 0, h / 2)), b - Vector((0, 0, h / 2)), b + Vector((0, 0, h / 2)), a + Vector((0, 0, h / 2))], mat, n)


def mesh_run(M, B, a, b, n, lv):
    """Steel mesh panels above the parapet: galvanised posts every 2.5 m, top rail, alpha-cut-out mesh quad."""
    a, b = Vector(a), Vector(b)
    L_ = (b - a).length
    d = (b - a).normalized()
    h = MESH_TOP - PAR_H
    k = max(1, int(round(L_ / 2.5)))
    for i in range(k + 1):
        p = a + d * (L_ * i / k)
        BA.box(B, p.x - 0.03, p.x + 0.03, p.y - 0.03, p.y + 0.03, p.z, p.z + h + 0.02, "cp_galv")
    q0, q1 = a + Vector((0, 0, h)), b + Vector((0, 0, h))
    C.cyl_axis(B, q0, q1, 0.025, "cp_galv", segs=6, caps=False)
    # mesh quad, UV tiled (0.4 m per repeat)
    pts = [a, b, b + Vector((0, 0, h)), a + Vector((0, 0, h))]
    uvs = [(0, 0), (L_ / 0.4, 0), (L_ / 0.4, h / 0.4), (0, h / 0.4)]
    C.oface(M, pts, "CP_Mesh", n, uvs)


def ground_front():
    """South wall of the ground floor: entrance block with entry/exit openings, shutters, height bar, island, booth."""
    lv, z0, zt = 0, 0.0, LV[1] - SLAB
    B = grp(0, -1)
    BA.CTX["grime"], BA.CTX["rust"] = 0.9, 0.5
    y0, y1 = -YL, -YL + 0.25
    oh = CLEAR       # opening height
    # wall pieces between openings (full height), lintels over the openings
    pieces = [(-XW, ENTRY[0]), (ENTRY[1], EXITL[0]), (EXITL[1], -4.5)]
    for xa, xb in pieces:
        BA.box(B, xa, xb, y0, y1, z0, zt, "CP_Concrete")
        colbox(xa, xb, y0, y1, z0, zt)
    for xa, xb in (ENTRY, EXITL):
        BA.box(B, xa, xb, y0, y1, oh + 0.3, zt, "CP_Concrete")
        # shutter housing box inside, guide rails
        BA.bbox(B, xa - 0.1, xb + 0.1, y1, y1 + 0.42, oh, oh + 0.42, "cp_paint_grey", bev=0.02)
        for xr in (xa, xb):
            BA.box(B, xr - 0.06 if xr == xa else xr - 0.04, xr + 0.04 if xr == xa else xr + 0.06, y1, y1 + 0.12, 0, oh, "cp_steel_dark")
    # static entry shutter (closed, locked) - visuals' painted shutter texture
    shutter_mesh(B, ENTRY[0], ENTRY[1], y1 + 0.06, oh)
    colbox(ENTRY[0], ENTRY[1], y1, y1 + 0.1, 0, oh + 0.3)
    # exit shutter: separate moving object, root at bottom centre (local +Y = up in Unity)
    SH = nb("Shutter")
    xc = (EXITL[0] + EXITL[1]) / 2
    shutter_mesh(SH, EXITL[0] - xc + 0.02, EXITL[1] - xc - 0.02, 0.0, oh, y_local=True)
    SHUTTER.update({"pos": (xc, y1 + 0.06, 0.0), "size": (EXITL[1] - EXITL[0], oh, 0.06)})
    marker("Exit/Shutter", (xc, y1 + 0.06, 0.0), (0, 1, 0))
    # signs on the shutter housings (inside; the lintel above them is hidden behind the housing)
    hy = y1 + 0.42
    C.panel_quad(B, (xc + 0.35, hy, oh + 0.21), (0, 1, 0), (0, 0, 1), 1.2, 0.35, "dir_exit_r", off=0.01)
    C.panel_quad(B, ((ENTRY[0] + ENTRY[1]) / 2, hy, oh + 0.21), (0, 1, 0), (0, 0, 1), 1.0, 0.3, "notice_slow", off=0.01)
    # lit green exit sign (避難口) boxed on the exit housing, beside the direction sign
    ex = EXITL[0] + 0.45
    BA.box(B, ex - 0.32, ex + 0.32, hy, hy + 0.08, oh + 0.07, oh + 0.35, "cp_plastic_white")
    C.panel_quad(B, (ex, hy + 0.08, oh + 0.21), (0, 1, 0), (0, 0, 1), 0.58, 0.24, "sign_exit", off=0.002)
    light("point", (ex, hy + 0.45, oh + 0.2), (0.25, 1.0, 0.45), 0.5, 3.0, name="exit_shutter")
    # the one working cool tube on the ground floor: over the exit shutter (the trial's goal reads from the deck)
    fixture(B, 0, xc, hy + 0.33, zt, "x", "on", False, "exit")
    # outside: the logo band above the openings, vacancy sign
    C.panel_quad(B, (-12.3, y0, 3.15), (0, -1, 0), (0, 0, 1), 4.0, 1.0, "logo_koyo", off=0.01)
    C.panel_quad(B, (-17.6, y0, 1.8), (0, -1, 0), (0, 0, 1), 1.0, 0.44, "vacancy", off=0.01)
    # control panel (CTRL_Shutter): steel box with 4 recessed fuse slots
    cx = EXITL[1] + 0.48
    BA.bbox(B, cx - 0.32, cx + 0.32, y1, y1 + 0.18, 0.85, 1.75, "cp_paint_grey", bev=0.015)
    C.panel_quad(B, (cx, y1 + 0.18, 1.3), (0, 1, 0), (0, 0, 1), 0.6, 0.75, "ctrl_panel", off=0.003)
    for i in range(4):
        sx = cx - 0.245 + i * 0.163 * 1.0
        sx = cx - 0.6 / 2 + (18 + i * 58 + 23) / 256 * 0.6
        BA.box(B, sx - 0.06, sx + 0.06, y1 + 0.12, y1 + 0.181, 1.3 + 0.375 - (160) / 320 * 0.75, 1.3 + 0.375 - (70) / 320 * 0.75, "cp_paint_black", skip=("+y",))
    C.cyl_axis(B, (cx + 0.2, y1 + 0.18, 1.82), (cx + 0.2, y1 + 0.18, 2.6), 0.02, "cp_galv", segs=6)   # conduit up
    BA.box(B, cx - 0.1, cx + 0.1, y1 + 0.18, y1 + 0.22, 1.9, 1.98, "cp_led_red")                       # dead beacon base
    # status lamps on the panel's top edge: amber "power" lit, the run lamp dark until the fuses are in
    BA.box(B, cx - 0.22, cx - 0.16, y1 + 0.18, y1 + 0.2, 1.62, 1.68, "cp_led_amber")
    BA.box(B, cx - 0.12, cx - 0.06, y1 + 0.18, y1 + 0.2, 1.62, 1.68, "cp_paint_black")
    light("point", (cx - 0.19, y1 + 0.45, 1.65), (1.0, 0.6, 0.15), 0.25, 1.6, name="ctrl_led")
    marker("Exit/CTRL_Shutter", (cx, y1 + 0.32, 1.3), (0, 1, 0))
    light("point", (cx, y1 + 0.9, 2.15), (1.0, 0.9, 0.78), 1.3, 4.0, name="ctrl_bulkhead")
    BA.bbox(B, cx - 0.12, cx + 0.12, y1, y1 + 0.1, 2.08, 2.2, "cp_bulkhead", bev=0.02)
    # island between the lanes: raised kerb, ticket machine (entry), pay machine (exit), gate arms
    ix0, ix1 = ENTRY[1], EXITL[0]
    BA.bbox(B, ix0 + 0.05, ix1 - 0.05, y1, -25.6, 0, 0.15, "cp_paint_yellow", bev=0.02)
    colbox(ix0 + 0.05, ix1 - 0.05, y1, -25.6, 0, 1.4)
    BA.bbox(B, ix0 + 0.2, ix0 + 0.75, -27.0, -26.4, 0.15, 1.45, "cp_paint_grey", bev=0.03)
    C.panel_quad(B, (ix0 + 0.2, -26.7, 0.95), (-1, 0, 0), (0, 0, 1), 0.55, 0.82, "ticket_machine", off=0.003)
    BA.bbox(B, ix1 - 0.75, ix1 - 0.2, -28.2, -27.6, 0.15, 1.45, "cp_plastic_white", bev=0.03)
    C.panel_quad(B, (ix1 - 0.2, -27.9, 0.95), (1, 0, 0), (0, 0, 1), 0.55, 0.82, "pay_machine", off=0.003)
    for (bx, dirx, by) in ((ix0 + 0.4, -1, -25.9), (ix1 - 0.4, 1, -28.9)):
        BA.bbox(B, bx - 0.18, bx + 0.18, by - 0.18, by + 0.18, 0.15, 1.05, "cp_paint_yellow", bev=0.02)
        xa, xb = sorted((bx, bx + dirx * 3.3))
        BA.box(B, xa, xb, by - 0.035, by + 0.035, 0.92, 0.99, "CP_Atlas", faces=None) if False else None
        for kx in range(6):
            ua, ub = xa + (xb - xa) * kx / 6, xa + (xb - xa) * (kx + 1) / 6
            BA.box(B, ua, ub, by - 0.035, by + 0.035, 0.92, 0.99, "cp_paint_white" if kx % 2 == 0 else "cp_lv3", skip=("-x", "+x") if 0 < kx < 5 else ())
    # height bar across both lanes, hanging on chains from the soffit
    hb_y = -28.7
    BA.box(B, ENTRY[0], EXITL[1], hb_y - 0.06, hb_y + 0.06, 2.1, 2.22, "cp_paint_yellow",
           faces={"+y": ("CP_Atlas", C.rect("height_bar")), "-y": ("CP_Atlas", C.rect("height_bar"))})
    for xh in (ENTRY[0] + 0.3, -12.3, EXITL[1] - 0.3):
        C.cyl_axis(B, (xh, hb_y, 2.22), (xh, hb_y, zt), 0.012, "cp_galv", segs=4, caps=False)
    C.panel_quad(B, (-12.3, hb_y - 0.07, 2.42), (0, -1, 0), (0, 0, 1), 0.55, 0.34, "height_sign", off=0.002)
    C.panel_quad(B, (-12.3, -26.0, 2.0), (0, -1, 0), (0, 0, 1), 0.5, 0.62, "rates", off=0.0)
    BA.box(B, -12.6, -12.0, -26.02, -25.98, 1.65, 2.35, "cp_paint_grey")
    # booth (管理事務所)
    booth()


SHUTTER = {}


def shutter_mesh(B, x0, x1, y, h, y_local=False):
    """Roller shutter curtain: corrugated slats (visuals' painted shutter texture)."""
    n = int(h / 0.1)
    for i in range(n):
        za, zb = h * i / n, h * (i + 1) / n
        bulge = 0.025
        if y_local:
            pts1 = [(x0, y, za), (x1, y, za), (x1, y - bulge, (za + zb) / 2), (x0, y - bulge, (za + zb) / 2)]
            pts2 = [(x0, y - bulge, (za + zb) / 2), (x1, y - bulge, (za + zb) / 2), (x1, y, zb), (x0, y, zb)]
        else:
            pts1 = [(x0, y, za), (x1, y, za), (x1, y - bulge, (za + zb) / 2), (x0, y - bulge, (za + zb) / 2)]
            pts2 = [(x0, y - bulge, (za + zb) / 2), (x1, y - bulge, (za + zb) / 2), (x1, y, zb), (x0, y, zb)]
        for pts in (pts1, pts2):
            C.oface(B, pts, "M_shutter", (0, 1, 0))
            C.oface(B, pts, "M_shutter", (0, -1, 0))
    BA.box(B, x0, x1, y - 0.05, y + 0.03, 0, 0.06, "cp_steel_dark")    # bottom bar
    C.panel_quad(B, ((x0 + x1) / 2, y + 0.03, 0.8), (0, 1, 0), (0, 0, 1), 0.7, 0.18, "hazard", off=0.002)


def booth():
    x0, x1, y0, y1 = BOOTH
    B = grp(0, -1)
    h = 2.25
    BA.CTX["grime"] = 0.7
    # low wall + glass band + roof
    yd = y1 - 1.25     # east door opening y yd..y1 (wide enough for the 0.35 m NavMesh agent: FZ_00 is inside)
    for (a, b, n) in (((x0, y1), (x1, y1), (0, 1, 0)), ((x0, y0), (x0, y1), (-1, 0, 0)), ((x1, yd), (x1, y0), (1, 0, 0))):
        a3, b3 = Vector((a[0], a[1], 0)), Vector((b[0], b[1], 0))
        C.oface(B, [a3, b3, b3 + Vector((0, 0, 1.0)), a3 + Vector((0, 0, 1.0))], "cp_paint_white", n)
        C.oface(B, [a3 + Vector((0, 0, 1.0)), b3 + Vector((0, 0, 1.0)), b3 + Vector((0, 0, h)), a3 + Vector((0, 0, h))], "cp_glass_booth", n)
        C.oface(B, [a3 + Vector((0, 0, 1.0)), b3 + Vector((0, 0, 1.0)), b3 + Vector((0, 0, h)), a3 + Vector((0, 0, h))], "cp_glass_booth", tuple(-c for c in n))
    BA.box(B, x0, x1, y0, y1, h, h + 0.12, "cp_paint_white")
    for xx in (x0, x1):
        for yy in (y0 + 0.02, y1):
            BA.box(B, xx - 0.04, xx + 0.04, yy - 0.04, yy + 0.04, 0, h, "cp_alu")
    BA.box(B, x0, x1, y1 - 0.03, y1 + 0.03, 0.98, 1.04, "cp_alu")
    # door: east side, propped half open (leaf swings out toward +x), lintel over the opening
    for nn in ((1, 0, 0), (-1, 0, 0)):
        C.oface(B, [(x1, y1, 2.05), (x1, yd, 2.05), (x1, yd, h), (x1, y1, h)], "cp_paint_white", nn)
    hinge = Vector((x1, yd, 0)); leaf = Vector((math.cos(math.radians(55)), math.sin(math.radians(55)), 0)) * 0.9
    for side in (1, -1):
        C.oface(B, [hinge, hinge + leaf, hinge + leaf + Vector((0, 0, 2.0)), hinge + Vector((0, 0, 2.0))], "cp_door_steel", leaf.cross(Vector((0, 0, side))))
    C.panel_quad(B, ((x0 + x1) / 2, y1, h + 0.2), (0, 1, 0), (0, 0, 1), 1.6, 0.36, "booth_sign", off=0.02)
    # interior: desk, chair, monitor, papers, lamp, calendar
    BA.bbox(B, x0 + 0.05, x1 - 0.05, y0 + 0.02, y0 + 0.65, 0.72, 0.76, "cp_wood", bev=0.01)
    BA.box(B, x0 + 0.1, x0 + 0.15, y0 + 0.05, y0 + 0.6, 0, 0.72, "cp_steel_dark")
    BA.box(B, x1 - 0.15, x1 - 0.1, y0 + 0.05, y0 + 0.6, 0, 0.72, "cp_steel_dark")
    BA.bbox(B, x0 + 0.6, x0 + 1.1, y0 + 0.1, y0 + 0.3, 0.76, 1.12, "cp_steel_dark", bev=0.01)
    B.face([(x0 + 0.63, y0 + 0.301, 0.8), (x0 + 1.07, y0 + 0.301, 0.8), (x0 + 1.07, y0 + 0.301, 1.09), (x0 + 0.63, y0 + 0.301, 1.09)], "cp_screen")
    for k in range(5):
        px, py = x0 + 1.3 + R.uniform(0, 0.6), y0 + 0.2 + R.uniform(0, 0.3)
        a = R.uniform(0, 3.14)
        pts = [(px + math.cos(a) * u - math.sin(a) * v, py + math.sin(a) * u + math.cos(a) * v, 0.762 + k * 0.002) for u, v in ((-0.1, -0.15), (0.1, -0.15), (0.1, 0.15), (-0.1, 0.15))]
        B.face(pts, "cp_paper")
    BA.bbox(B, x0 + 0.9, x0 + 1.4, y0 + 0.9, y0 + 1.4, 0.42, 0.48, "cp_chair", bev=0.02)
    BA.box(B, x0 + 0.9, x0 + 1.4, y0 + 1.36, y0 + 1.42, 0.48, 0.95, "cp_chair")
    BA.box(B, x0 + 1.12, x0 + 1.18, y0 + 1.12, y0 + 1.18, 0.0, 0.42, "cp_steel_dark")
    C.cyl_axis(B, (x1 - 0.3, y0 + 0.4, 0.76), (x1 - 0.3, y0 + 0.4, 1.1), 0.01, "cp_steel_dark", segs=5)
    BA.box(B, x1 - 0.38, x1 - 0.22, y0 + 0.32, y0 + 0.48, 1.08, 1.16, "cp_tube_warm")
    light("point", (x1 - 0.3, y0 + 0.4, 1.0), (1.0, 0.78, 0.5), 0.55, 2.8, name="booth_lamp")
    # walls collision with the door gap on the east side
    colbox(x0, x0 + 0.08, y0, y1, 0, h)
    colbox(x0, x1, y1 - 0.08, y1, 0, h)
    colbox(x1 - 0.08, x1, y0, yd, 0, h)
    colbox(x1 - 0.08, x1, yd, y1, 2.05, h)
    colbox(x0, x1, y0, y0 + 0.65, 0, 0.76)
    marker("Fuses/FZ_00", (x0 + 1.5, y0 + 0.45, 0.78), (0, 1, 0))
    HIDES.append((x1 + 0.6, y1 + 0.3, 0.0))


# ============================================================== ramps
def build_ramp(name):
    strip, lv, ys, ye = RAMPS[name]
    x0, x1 = strip
    B = nb(f"L{lv}_C")
    BA.CTX["grime"], BA.CTX["rust"] = 0.8, 0.4
    n = 28
    ya, yb = sorted((ys, ye))
    prev = None
    for i in range(n + 1):
        y = ya + (yb - ya) * i / n
        z = ramp_z(name, y)
        row = [(x0, y, z), (x0 + 0.25, y, z), (x1 - 0.25, y, z), (x1, y, z)]
        if prev:
            # surface (lane) + kerb tops / faces
            (py, pz, prow) = prev
            facec(B, [prow[1], prow[2], row[2], row[1]], "CP_Ramp",   # counter-clockwise from above: normal +Z
                  [[0.6 + 0.3 * hnoise(row[1][0], row[1][1], 3), 0.15, 0, 0]] * 4)
            COL.face([prow[0], prow[3], row[3], row[0]], "CP_Concrete")   # normal +Z (walkable for the NavMesh)
            for (ka, kb, out) in ((0, 1, -1), (2, 3, 1)):
                kh = 0.15
                a0, a1 = prow[ka], prow[kb]
                b0, b1 = row[ka], row[kb]
                C.oface(B, [(a0[0], a0[1], a0[2] + kh), (a1[0], a1[1], a1[2] + kh), (b1[0], b1[1], b1[2] + kh), (b0[0], b0[1], b0[2] + kh)], "cp_paint_yellow", (0, 0, 1))
                inner = a1 if out < 0 else a0
                inner_b = b1 if out < 0 else b0
                C.oface(B, [inner, inner_b, (inner_b[0], inner_b[1], inner_b[2] + kh), (inner[0], inner[1], inner[2] + kh)], "cp_paint_yellow" if i % 2 else "cp_paint_black", (-out, 0, 0))
                outer = a0 if out < 0 else a1
                outer_b = b0 if out < 0 else b1
                zlow_a = outer[2] - 0.3 if name != "R0" else 0.0
                zlow_b = outer_b[2] - 0.3 if name != "R0" else 0.0
                C.oface(B, [(outer[0], outer[1], zlow_a), (outer_b[0], outer_b[1], zlow_b), (outer_b[0], outer_b[1], outer_b[2] + kh), (outer[0], outer[1], outer[2] + kh)], "CP_Concrete", (out, 0, 0))
            # soffit
            if name != "R0":
                C.oface(B, [(x0, py, pz - 0.3), (x1, py, pz - 0.3), (x1, y, z - 0.3), (x0, y, z - 0.3)], "CP_Concrete", (0, 0, -1))
        prev = (y, z, row)
    # guardrails both sides (W-beam on posts) + collision rails
    for xr, out in ((x0 + 0.12, -1), (x1 - 0.12, 1)):
        pts_lo, pts_hi = [], []
        k = 14
        for i in range(k + 1):
            y = ya + (yb - ya) * i / k
            z = ramp_z(name, y)
            pts_lo.append(Vector((xr, y, z + 0.5))); pts_hi.append(Vector((xr, y, z + 0.78)))
            BA.box(B, xr - 0.04, xr + 0.04, y - 0.04, y + 0.04, z + 0.15, z + 0.8, "cp_galv")
        for i in range(k):
            for (lo, hi) in ((pts_lo[i], pts_hi[i]),):
                a, b = pts_lo[i], pts_lo[i + 1]
                c_, d_ = pts_hi[i + 1], pts_hi[i]
                mid = 0.5
                C.oface(B, [a, b, c_, d_], "cp_galv", (-out, 0, 0))
                C.oface(B, [a, b, c_, d_], "cp_galv", (out, 0, 0))
        # collision: a tall rail
        for i in range(k):
            y_a, y_b = ya + (yb - ya) * i / k, ya + (yb - ya) * (i + 1) / k
            za_, zb_ = ramp_z(name, y_a), ramp_z(name, y_b)
            C.oface(COL, [(xr, y_a, za_), (xr, y_b, zb_), (xr, y_b, zb_ + 1.1), (xr, y_a, za_ + 1.1)], "CP_Concrete", (out, 0, 0))
            C.oface(COL, [(xr, y_a, za_), (xr, y_b, zb_), (xr, y_b, zb_ + 1.1), (xr, y_a, za_ + 1.1)], "CP_Concrete", (-out, 0, 0))
    # ramp support beams (elevated ramps) under the column lines
    if name != "R0":
        for yb_ in (-7.5, 0.0, 7.5):
            z = ramp_z(name, yb_) - 0.3
            BA.box(B, x0, x1, yb_ - 0.2, yb_ + 0.2, z - 0.4, z, "CP_Concrete", skip=("+z",))
    # painted arrows + 徐行 on the ramp, tyre tracks
    for yy in (ya + 3.5, yb - 3.5):
        z = ramp_z(name, yy)
        up = Vector((0, 1 if ye > ys else -1, 0))
        C.panel_quad(B, ((x0 + x1) / 2, yy, z), (0, 0, 1), tuple(up + Vector((0, 0, (ramp_z(name, yy + up.y) - z)))), 0.7, 1.4, "floor_arrow_up", off=0.006)
    ym = 0.0
    z = ramp_z(name, ym)
    for k in range(3):
        yy = ya + 2 + k * 6.5
        zz = ramp_z(name, yy)
        slope = ramp_z(name, yy + 0.5) - ramp_z(name, yy - 0.5)
        C.ndecal(nb(f"Decals_L{lv}"), ((x0 + x1) / 2 + R.uniform(-0.3, 0.3), yy, zz), (0, -slope * 0.99, 1), (0, 1, slope), 1.6, 6.0, "tyre_marks", 0.6, off=0.008)


def void_barriers(lv):
    """Kerb + guardrail along deck edges at ramp voids (except where a ramp meets the deck)."""
    if lv == 0:
        # R0's solid sides: walls from the ground up to the ramp surface
        return
    z = LV[lv]
    edges = []
    if lv in (1, 2):
        edges += [("x", -3.9, -10.5, 10.5, -1), ("x", 3.9, -10.5, 10.5, 1)]
        edges += [("y", -10.5 if lv == 1 else 10.5, -3.9, 3.9, -1 if lv == 1 else 1)]
    else:
        edges += [("x", -3.9, -10.5, 10.5, -1), ("x", 0.0, -10.5, 10.5, 1), ("y", -10.5, -3.9, 0.0, -1)]
    for ax, c, lo, hi, s in edges:
        B = grp(lv, c if ax == "x" else -0.5)
        # s: direction from the void toward the deck
        if ax == "x":
            xa, xb = sorted((c, c - s * -0.25)) if False else sorted((c, c + (0.25 if s > 0 else -0.25) * (1 if c != 0 else 1)))
            xa, xb = (c, c + 0.25) if s > 0 else (c - 0.25, c)
            BA.bbox(B, xa, xb, lo, hi, z, z + 0.15, "cp_paint_yellow", bev=0.02)
            colbox(xa, xb, lo, hi, z, z + 1.1)
            rail(B, (xa + xb) / 2, lo, hi, z, "y")
            C.ndecal(nb(f"Decals_L{lv}"), ((xa + xb) / 2 + s * 0.3, (lo + hi) / 2, z), (0, 0, 1), (0, 1, 0), 0.5, hi - lo, "dirt_band", 0.4)
        else:
            ya_, yb_ = (c, c + 0.25) if s > 0 else (c - 0.25, c)
            BA.bbox(B, lo, hi, ya_, yb_, z, z + 0.15, "cp_paint_yellow", bev=0.02)
            colbox(lo, hi, ya_, yb_, z, z + 1.1)
            rail(B, (ya_ + yb_) / 2, lo, hi, z, "x")


def rail(B, c, lo, hi, z, along):
    """W-beam guardrail on posts (posts every 2 m)."""
    k = max(1, int((hi - lo) / 2.0))
    for i in range(k + 1):
        u = lo + (hi - lo) * i / k
        if along == "y":
            BA.box(B, c - 0.04, c + 0.04, u - 0.04, u + 0.04, z + 0.15, z + 0.8, "cp_galv")
        else:
            BA.box(B, u - 0.04, u + 0.04, c - 0.04, c + 0.04, z + 0.15, z + 0.8, "cp_galv")
    prof = [(-0.05, 0.5), (0.0, 0.57), (-0.04, 0.64), (0.0, 0.71), (-0.05, 0.78)]
    for (o0, h0), (o1, h1) in zip(prof, prof[1:]):
        for side in (1, -1):
            if along == "y":
                pts = [(c + side * (0.06 + o0), lo, z + h0), (c + side * (0.06 + o0), hi, z + h0), (c + side * (0.06 + o1), hi, z + h1), (c + side * (0.06 + o1), lo, z + h1)]
                C.oface(B, pts, "cp_galv", (side, 0, 0))
            else:
                pts = [(lo, c + side * (0.06 + o0), z + h0), (hi, c + side * (0.06 + o0), z + h0), (hi, c + side * (0.06 + o1), z + h1), (lo, c + side * (0.06 + o1), z + h1)]
                C.oface(B, pts, "cp_galv", (0, side, 0))


def r0_walls():
    """Ground-floor ramp R0 is a solid wedge: side walls from the ground to the ramp surface + guardrails."""
    B = nb("L0_C")
    x0, x1 = STRIP_A
    n = 21
    for i in range(n):
        ya, yb = -10.5 + i, -10.5 + i + 1
        za, zb = ramp_z("R0", ya), ramp_z("R0", yb)
        for xw, out in ((x0, -1), (x1, 1)):
            C.oface(B, [(xw, ya, 0), (xw, yb, 0), (xw, yb, zb), (xw, ya, za)], "CP_Concrete", (out, 0, 0))
            C.oface(COL, [(xw, ya, 0), (xw, yb, 0), (xw, yb, zb + 1.1), (xw, ya, za + 1.1)], "CP_Concrete", (out, 0, 0))
    # end face at the top (y = +10.5) is the L1 deck edge - closed by the slab; hazard stripes on the low end kerbs
    for xw in (x0 + 0.12, x1 - 0.12):
        C.panel_quad(B, (xw, -10.52, 0.2), (0, -1, 0), (0, 0, 1), 0.25, 0.3, "hazard", off=0.002)


# ============================================================== stair towers + lift
def stair_tower(T, axis, tag):
    """Dog-leg stair tower. axis 'x': flights run along x (tower A, north); 'y': along y (tower B, east).
    Local frame: u along the flights (0 at the door / floor-landing end), v across (0 at the car park wall)."""
    B = nb(f"Stair_{tag}")
    BA.CTX["grime"], BA.CTX["rust"] = 0.7, 0.5
    if axis == "x":
        # tower A: door wall y = 30, floor landing at the east end (x -11.6..-10.0), flights toward -x
        def W(u, v, z):
            return (T["x1"] - 0.2 - u, T["y0"] + 0.2 + v, z)
        out_u = (-1, 0, 0); out_v = (0, 1, 0)
    else:
        # tower B: door wall x = 20, floor landing at the north end (y -20.6..-19.0), flights toward -y
        def W(u, v, z):
            return (T["x0"] + 0.2 + v, T["y1"] - 0.2 - u, z)
        out_u = (0, -1, 0); out_v = (1, 0, 0)
    LU, LVv = 5.4, 2.8         # interior length (u) / width (v)
    land, mid = 1.6, 1.4
    run = LU - land - mid      # 2.4
    nst = 9
    rise = 1.5 / nst
    tread = run / (nst - 1)
    tops = LV + [ROOF]
    ztop = ROOF + 0.6
    # walls: interior faces (painted dado + white upper), outer faces concrete
    corners = [W(-0.2, -0.2, 0), W(LU + 0.2, -0.2, 0), W(LU + 0.2, LVv + 0.2, 0), W(-0.2, LVv + 0.2, 0)]
    xs = [p[0] for p in corners]; ys = [p[1] for p in corners]
    X0, X1, Y0, Y1 = min(xs), max(xs), min(ys), max(ys)
    ix0, ix1, iy0, iy1 = X0 + 0.2, X1 - 0.2, Y0 + 0.2, Y1 - 0.2
    door = T["door"]
    for (a, b, nrm, is_door_wall) in (((ix0, iy0), (ix1, iy0), (0, 1, 0), axis == "x"), ((ix1, iy0), (ix1, iy1), (-1, 0, 0), False),
                                      ((ix1, iy1), (ix0, iy1), (0, -1, 0), False), ((ix0, iy1), (ix0, iy0), (1, 0, 0), axis == "y")):
        for lvl in range(4):
            z0, z1 = LV[lvl], LV[lvl] + 3.0
            if is_door_wall:
                # wall with a door opening per level
                d0, d1 = door
                if axis == "x":
                    segs = [((ix0, iy0), (d0, iy0)), ((d1, iy0), (ix1, iy0))]
                else:
                    segs = [((ix0, iy1), (ix0, d1)), ((ix0, d0), (ix0, iy0))]
                for (p, q) in segs:
                    wall_face(B, p, q, z0, z1, nrm)
                if axis == "x":
                    wall_face(B, (d0, iy0), (d1, iy0), z0 + 2.1, z1, nrm)
                else:
                    wall_face(B, (ix0, d1), (ix0, d0), z0 + 2.1, z1, nrm)
            else:
                wall_face(B, a, b, z0, z1, nrm)
        wall_face(B, a, b, 12.0, ztop - 0.25, nrm)
    # outer shell (concrete), roof slab, collision walls
    BA.CTX["grime"] = 0.9
    BA.box(nb("Towers_Out"), X0, X1, Y0, Y1, -0.05, ztop, "CP_Concrete", skip=("-z",) + (("-y",) if axis == "x" else ("-x",)))
    colbox(X0, X1, Y0, Y0 + 0.2, 0, ztop) if axis != "x" else None
    for (a0, a1, b0, b1) in ((X0, X1, Y1 - 0.2, Y1), (X1 - 0.2, X1, Y0, Y1), (X0, X0 + 0.2, Y0, Y1), (X0, X1, Y0, Y0 + 0.2)):
        if axis == "x" and b0 == Y0:
            continue
        if axis == "y" and a0 == X0 and a1 == X0 + 0.2:
            continue
        colbox(a0, a1, b0, b1, 0, ztop)
    # door wall collision with gaps
    for lvl in range(5):
        z0 = tops[lvl] if lvl < 4 else ROOF
        if axis == "x":
            colbox(ix0 - 0.2, door[0], Y0, Y0 + 0.2, z0 - 0.3, z0 + 3.0)
            colbox(door[1], ix1 + 0.2, Y0, Y0 + 0.2, z0 - 0.3, z0 + 3.0)
            colbox(door[0], door[1], Y0, Y0 + 0.2, z0 + 2.1, z0 + 3.0)
        else:
            colbox(X0, X0 + 0.2, iy0 - 0.2, door[0], z0 - 0.3, z0 + 3.0)
            colbox(X0, X0 + 0.2, door[1], iy1 + 0.2, z0 - 0.3, z0 + 3.0)
            colbox(X0, X0 + 0.2, door[0], door[1], z0 + 2.1, z0 + 3.0)
    # door thresholds: walkable collision across the 0.2 m wall between the deck edge and the floor landing
    for lvl in range(4):
        z = LV[lvl]
        if axis == "x":
            colbox(door[0], door[1], Y0 - 0.1, Y0 + 0.3, z - 0.1, z)
        else:
            colbox(X0 - 0.1, X0 + 0.3, door[0], door[1], z - 0.1, z)
    BA.box(B, ix0, ix1, iy0, iy1, ztop - 0.25, ztop - 0.24, "CP_Concrete", skip=("+z",))
    # landings and flights for each storey (and a last flight to a locked roof door)
    for lvl in range(4):
        z = LV[lvl]
        # floor landing (u 0..land) - slab with soffit
        quad_uv(B, W, 0, land, 0, LVv, z, "CP_Floor", up=True)
        quad_uv(COL, W, 0, land, 0, LVv, z, "CP_Concrete", up=True)
        if lvl > 0:
            quad_uv(B, W, 0, land, 0, LVv, z - 0.2, "CP_Concrete", up=False)
        # mid landing
        zm = z + 1.5
        quad_uv(B, W, LU - mid, LU, 0, LVv, zm, "CP_Floor", up=True)
        quad_uv(B, W, LU - mid, LU, 0, LVv, zm - 0.2, "CP_Concrete", up=False)
        quad_uv(COL, W, LU - mid, LU, 0, LVv, zm, "CP_Concrete", up=True)
        # flight 1 (lane v 1.45..2.8) from the floor landing up to the mid landing (+u)
        flight(B, W, land, LU - mid, 1.45, LVv, z, zm, nst)
        # flight 2 (lane v 0..1.35) from the mid landing up to the next floor landing (-u)
        flight(B, W, LU - mid, land, 0.0, 1.35, zm, z + 3.0, nst)
        # handrails
        for (ua, ub, vv, za, zb) in ((land, LU - mid, 1.4, z, zm), (LU - mid, land, 1.4, zm, z + 3.0)):
            C.cyl_axis(B, W(ua, vv, za + 0.9), W(ub, vv, zb + 0.9), 0.025, "cp_galv", segs=6, caps=False)
            for t in (0.0, 0.5, 1.0):
                uu = ua + (ub - ua) * t
                zz = za + (zb - za) * t
                C.cyl_axis(B, W(uu, vv, zz), W(uu, vv, zz + 0.9), 0.015, "cp_galv", segs=4, caps=False)
        # lights: bulkheads on the end wall at the mid landing and over the door
        dead = R.random() < 0.25
        for (pu, pv, pz, key) in ((LU - 0.05, 1.4, zm + 2.0, "mid"), (0.6, LVv - 0.05, z + 2.4, "floor")):
            p = Vector(W(pu, pv, pz))
            nrm = Vector(W(pu - 0.1, pv, pz)) - p if key == "mid" else Vector(W(pu, pv - 0.1, pz)) - p
            nrm.normalize()
            C.cyl_axis(B, p, p + nrm * 0.08, 0.13, "cp_fixture", segs=10, caps=True, cap_mat="cp_tube_dead" if (dead and key == "mid") else "cp_bulkhead")
            if not (dead and key == "mid"):
                light("point", tuple(p + nrm * 0.35), (1.0, 0.86, 0.66), 1.4, 5.0, name=f"stair{tag}_{lvl}_{key}")
        # floor stencil + slit window at the mid landing (outer wall)
        sp = Vector(W(0.02, LVv - 0.02, z + 1.5))
        sn = (Vector(W(0.02, LVv - 0.12, z + 1.5)) - sp).normalized()
        C.panel_quad(B, tuple(sp), tuple(sn), (0, 0, 1), 0.55, 0.55, f"stencil_{lvl + 1}F", off=0.004)
        wp = Vector(W(LU - mid / 2, LVv, zm + 1.4))
        wn = (Vector(W(LU - mid / 2, LVv - 0.1, zm + 1.4)) - wp).normalized()
        C.panel_quad(B, tuple(wp), tuple(wn), (0, 0, 1), 0.5, 0.9, "notice_cctv", off=0.002) if False else None
        right = Vector((0, 0, 1)).cross(wn).normalized()
        c = wp + wn * 0.004
        B.face([tuple(c - right * 0.3 - Vector((0, 0, 0.45))), tuple(c + right * 0.3 - Vector((0, 0, 0.45))),
                tuple(c + right * 0.3 + Vector((0, 0, 0.45))), tuple(c - right * 0.3 + Vector((0, 0, 0.45)))][::-1 if wn.dot(Vector(out_v)) > 0 else 1], "cp_window_cool")
        # door (propped open) in the car park wall + exit sign above it (car park side) + plate
        d0, d1 = door
        if axis == "x":
            hinge = Vector((d1, Y0, z)); leaf_dir = Vector((-0.2, -1.0, 0)).normalized()
            dc = Vector(((d0 + d1) / 2, Y0, z))
            nout = Vector((0, -1, 0))
        else:
            hinge = Vector((X0, d0, z)); leaf_dir = Vector((-1.0, 0.2, 0)).normalized()
            dc = Vector((X0, (d0 + d1) / 2, z))
            nout = Vector((-1, 0, 0))
        leaf_w = abs(d1 - d0) - 0.05
        p0, p1 = hinge, hinge + leaf_dir * leaf_w
        for side in (1, -1):
            C.oface(B, [p0, p1, p1 + Vector((0, 0, 2.05)), p0 + Vector((0, 0, 2.05))], "cp_door_steel", leaf_dir.cross(Vector((0, 0, side))))
        BA.box(B, p1.x - 0.03, p1.x + 0.03, p1.y - 0.03, p1.y + 0.03, z, z + 0.04, "cp_wood")    # door wedge
        sgn = dc + nout * 0.25 + Vector((0, 0, 2.38))
        bw = 0.6
        rgt = Vector((0, 0, 1)).cross(nout).normalized()
        BA.box(B, *sorted((sgn.x - rgt.x * bw / 2 - nout.x * 0.06, sgn.x + rgt.x * bw / 2 + nout.x * 0.06)),
               *sorted((sgn.y - rgt.y * bw / 2 - nout.y * 0.06, sgn.y + rgt.y * bw / 2 + nout.y * 0.06)), sgn.z - 0.13, sgn.z + 0.13, "cp_plastic_white")
        C.panel_quad(B, tuple(sgn + nout * 0.06), tuple(nout), (0, 0, 1), bw - 0.04, 0.24, "sign_exit", off=0.002)
        light("point", tuple(sgn + nout * 0.4), (0.25, 1.0, 0.45), 0.35, 2.6, name=f"exit{tag}_{lvl}")
        C.panel_quad(grp(lvl, dc.x), tuple(dc + nout * 0.0 + Vector((0, 0, 2.15)) + rgt * 0.0), tuple(nout), (0, 0, 1), 0.01, 0.01, "stairs_plate_" + tag, off=-1) if False else None
        st_pos = dc + nout * 0.6
        marker(f"Stairs/ST_{tag}_{lvl}", tuple(st_pos), tuple(nout))
        # hatched no-parking zone in front of the door
        hatch_zone(grp(lvl, dc.x), dc + nout * 1.2, nout, 2.0, 1.6, lvl)
    # top: last flights up to a locked roof door landing (dead end, a hiding spot)
    z = ROOF
    quad_uv(B, W, 0, land, 0, LVv, z, "CP_Floor", up=True)
    quad_uv(COL, W, 0, land, 0, LVv, z, "CP_Concrete", up=True)
    # ground floor street door (chained shut) on the far wall
    gd = Vector(W(0.8, LVv, 0.0))
    gn = (Vector(W(0.8, LVv - 0.1, 0)) - gd).normalized()
    rgt = Vector((0, 0, 1)).cross(gn).normalized()
    c0 = gd + gn * 0.01
    C.oface(B, [c0 - rgt * 0.45, c0 + rgt * 0.45, c0 + rgt * 0.45 + Vector((0, 0, 2.05)), c0 - rgt * 0.45 + Vector((0, 0, 2.05))], "cp_door_steel", gn)
    for zz in (0.95, 1.05):
        C.cyl_axis(B, c0 + gn * 0.03 - rgt * 0.5 + Vector((0, 0, zz)), c0 + gn * 0.03 + rgt * 0.5 + Vector((0, 0, zz - 0.06)), 0.012, "cp_steel_dark", segs=4)
    BA.box(B, *sorted(((c0 + gn * 0.06).x - 0.04, (c0 + gn * 0.06).x + 0.04)), *sorted(((c0 + gn * 0.06).y - 0.04, (c0 + gn * 0.06).y + 0.04)), 0.88, 0.98, "cp_alu")
    C.panel_quad(B, tuple(c0 + Vector((0, 0, 2.3))), tuple(gn), (0, 0, 1), 0.5, 0.22, "sign_exit", off=0.004)
    light("point", tuple(c0 + gn * 0.4 + Vector((0, 0, 2.3))), (0.25, 1.0, 0.45), 0.3, 2.4, name=f"exit{tag}_street")
    return W, LU, LVv, land, mid


def wall_face(B, a, b, z0, z1, n):
    """Interior stairwell wall: green dado to 1.1 m, off-white above."""
    a, b = Vector((a[0], a[1], 0)), Vector((b[0], b[1], 0))
    zd = z0 + 1.1
    C.oface(B, [a + Vector((0, 0, z0)), b + Vector((0, 0, z0)), b + Vector((0, 0, min(zd, z1))), a + Vector((0, 0, min(zd, z1)))], "cp_paint_green", n)
    if z1 > zd:
        C.oface(B, [a + Vector((0, 0, zd)), b + Vector((0, 0, zd)), b + Vector((0, 0, z1)), a + Vector((0, 0, z1))], "cp_paint_white", n)


def quad_uv(B, W, u0, u1, v0, v1, z, mat, up=True):
    pts = [W(u0, v0, z), W(u1, v0, z), W(u1, v1, z), W(u0, v1, z)]
    C.oface(B, pts, mat, (0, 0, 1 if up else -1))


def flight(B, W, ua, ub, v0, v1, za, zb, n):
    """Straight flight of n risers from (ua, za) to (ub, zb); concrete steps, yellow nosings, sloped soffit; slope collider."""
    du = (ub - ua) / (n - 1)
    dz = (zb - za) / n
    for i in range(n):
        z_lo = za + dz * i
        z_hi = z_lo + dz
        u_s = ua + du * i if i > 0 else ua
        u_e = ua + du * (i + 1) if i < n - 1 else ub
        if i == n - 1:
            u_e = ub
        # riser at u_s
        C.oface(B, [W(u_s, v0, z_lo), W(u_s, v1, z_lo), W(u_s, v1, z_hi), W(u_s, v0, z_hi)], "CP_Concrete", tuple(Vector(W(u_s - du, 0, 0)) - Vector(W(u_s, 0, 0))))
        # tread
        if i < n - 1:
            C.oface(B, [W(u_s, v0, z_hi), W(u_e, v0, z_hi), W(u_e, v1, z_hi), W(u_s, v1, z_hi)], "CP_Floor", (0, 0, 1))
            nose = du * 0.12
            C.oface(B, [W(u_s, v0, z_hi + 0.003), W(u_s + nose, v0, z_hi + 0.003), W(u_s + nose, v1, z_hi + 0.003), W(u_s, v1, z_hi + 0.003)], "cp_paint_yellow", (0, 0, 1))
        # stringer side faces (towards the well)
        for vv, sgn in ((v0, -1), (v1, 1)):
            pass
    # sloped soffit
    C.oface(B, [W(ua, v0, za - 0.2), W(ub, v0, zb - 0.2), W(ub, v1, zb - 0.2), W(ua, v1, za - 0.2)], "CP_Concrete", (0, 0, -1))
    # well-side stringer face
    vv = v1 if v0 < 0.5 else v0
    C.oface(B, [W(ua, vv, za - 0.2), W(ub, vv, zb - 0.2), W(ub, vv, zb + 0.05), W(ua, vv, za + 0.05)], "CP_Concrete",
            tuple(Vector(W(0, vv + (0.1 if v0 < 0.5 else -0.1), 0)) - Vector(W(0, vv, 0))))
    # collision: a smooth slope
    C.oface(COL, [W(ua, v0, za), W(ub, v0, zb), W(ub, v1, zb), W(ua, v1, za)], "CP_Concrete", (0, 0, 1))


def hatch_zone(B, c, n, w, d, lv):
    """Yellow hatched floor zone (1 m pieces) centred at c, depth d along n."""
    c, n = Vector(c), Vector(n).normalized()
    rgt = Vector((0, 0, 1)).cross(n).normalized()
    nu, nv = max(1, int(round(w))), max(1, int(round(d)))
    for i in range(nu):
        for j in range(nv):
            p = c + rgt * (-w / 2 + (i + 0.5) * w / nu) + n * (-d / 2 + (j + 0.5) * d / nv)
            p.z = floor_h(lv, p.x, p.y) + 0.004
            pts = [p - rgt * w / nu / 2 - n * d / nv / 2, p + rgt * w / nu / 2 - n * d / nv / 2, p + rgt * w / nu / 2 + n * d / nv / 2, p - rgt * w / nu / 2 + n * d / nv / 2]
            for q in pts:
                q.z = floor_h(lv, q.x, q.y) + 0.004
            C.aquad(B, *pts, "hatch_yellow")


def lift_core():
    B = nb("Stair_B")
    x0, x1, y0, y1 = LIFT["x0"], LIFT["x1"], LIFT["y0"], LIFT["y1"]
    BA.box(nb("Towers_Out"), x0, x1 + 0.2, y0 - 0.2, y1, -0.05, ROOF + 1.4, "CP_Concrete", skip=("-z", "-x"))
    colbox(x0, x1, y0, y1, 0, ROOF + 1.2)
    d0, d1 = LIFT["door"]
    for lv in range(4):
        z = LV[lv]
        Bg = grp(lv, 1)
        # wall face in the car park + steel door + frame + panel + notice
        C.oface(Bg, [(x0, y0, z), (x0, y1, z), (x0, y1, z + CLEAR + 0.5), (x0, y0, z + CLEAR + 0.5)], "cp_paint_white", (-1, 0, 0))
        C.panel_quad(Bg, (x0, (d0 + d1) / 2, z + 1.05), (-1, 0, 0), (0, 0, 1), d1 - d0, 2.1, "lift_door", off=0.01)
        BA.box(Bg, x0 - 0.05, x0, d0 - 0.08, d1 + 0.08, z + 2.1, z + 2.2, "cp_alu")
        for yy in (d0 - 0.08, d1 + 0.04):
            BA.box(Bg, x0 - 0.05, x0, yy, yy + 0.04, z, z + 2.1, "cp_alu")
        C.panel_quad(Bg, (x0, d0 - 0.4, z + 1.15), (-1, 0, 0), (0, 0, 1), 0.12, 0.24, "lift_panel", off=0.012)
        C.panel_quad(Bg, (x0, (d0 + d1) / 2 + 0.15, z + 1.35), (-1, 0, 0), (0, 0, 1), 0.3, 0.38, "out_of_order", off=0.014)
        C.panel_quad(Bg, (x0, (d0 + d1) / 2, z + 2.42), (-1, 0, 0), (0, 0, 1), 0.9, 0.26, "dir_elev", off=0.01)
        hatch_zone(Bg, Vector((x0 - 1.4, (y0 + y1) / 2 - 1.5, z)), (-1, 0, 0), 5.0, 2.4, lv)


# ============================================================== bays, cars, markings
BAYS = []


def gen_bays():
    rows = []
    # (level-indep) rows: (axis of car, list of (cx, cy)), back coordinate, mouth coordinate
    def xrow(xback, xmouth, ys):
        for y in ys:
            rows.append(("x", xback, xmouth, y))
    ys_outer = [-22.5 + 2.5 * (i + 0.5) for i in range(18)]
    ys_inner = [-10.0 + 2.5 * (i + 0.5) for i in range(8)]
    xrow(-19.8, -15.0, ys_outer)
    xrow(19.8, 15.0, [y for y in ys_outer if not (-25.2 < y < -15.0)])
    xrow(-4.6, -9.6, ys_inner)
    xrow(4.6, 9.6, ys_inner)
    for sy in (-1, 1):
        for i in range(7):
            x = -8.75 + 2.5 * (i + 0.5)
            rows.append(("y", sy * 21.5, sy * 16.5, x))
    for lv in range(4):
        num = 1
        for (ax, back, mouth, c) in rows:
            if lv == 0 and ax == "y" and back < 0 and c < -5.0:
                continue
            BAYS.append({"lv": lv, "ax": ax, "back": back, "mouth": mouth, "c": c, "num": num, "car": None})
            num += 1


def bay_frame(b):
    """(centre, unit vector from mouth to back, lateral unit) in Blender coords."""
    if b["ax"] == "x":
        cx = (b["back"] + b["mouth"]) / 2
        d = Vector((1 if b["back"] > b["mouth"] else -1, 0, 0))
        return Vector((cx, b["c"], LV[b["lv"]])), d, Vector((0, 1, 0))
    cy = (b["back"] + b["mouth"]) / 2
    d = Vector((0, 1 if b["back"] > b["mouth"] else -1, 0))
    return Vector((b["c"], cy, LV[b["lv"]])), d, Vector((1, 0, 0))


def markings():
    for b in BAYS:
        lv = b["lv"]
        c, d, lat = bay_frame(b)
        depth = abs(b["back"] - b["mouth"])
        B = grp(lv, c.x)
        BA.CTX["grime"] = 0.6
        # divider lines on both sides (the next bay draws its own: draw only the -lat one, + the last)
        for s in (-1, 1):
            if s > 0 and any(o is not b and o["lv"] == lv and o["ax"] == b["ax"] and o["back"] == b["back"] and abs(o["c"] - (b["c"] + 2.5)) < 0.01 for o in BAYS):
                continue
            base = c + lat * (s * 1.25)
            line_strip(B, lv, base - d * (depth / 2 - 0.05), base + d * (depth / 2 - 0.15), 0.1, "line_white")
        # bay number at the mouth
        p = c - d * (depth / 2 - 0.55)
        p.z = floor_h(lv, p.x, p.y) + 0.005
        n = b["num"] % 100
        w_, h_ = 0.5, 0.37
        rgt = d.cross(Vector((0, 0, 1))) * -1   # reading from the aisle: up = d
        rgt = Vector((-d.y, d.x, 0)) * -1
        pts = [p - rgt * w_ / 2 - d * h_ / 2, p + rgt * w_ / 2 - d * h_ / 2, p + rgt * w_ / 2 + d * h_ / 2, p - rgt * w_ / 2 + d * h_ / 2]
        for q in pts:
            q.z = floor_h(lv, q.x, q.y) + 0.005
        C.aquad(B, *pts, f"num_{n:02d}")
        # wheel stops near the back
        ws = c + d * (depth / 2 - 0.85)
        for s in (-1, 1):
            q = ws + lat * (s * 0.62)
            z = floor_h(lv, q.x, q.y)
            dx = lat * 0.25 + d * 0.07
            x0, x1 = sorted((q.x - abs(dx.x), q.x + abs(dx.x)))
            y0, y1 = sorted((q.y - abs(dx.y), q.y + abs(dx.y)))
            BA.bbox(B, x0, x1, y0, y1, z - 0.01, z + 0.1, "cp_paint_yellow" if lv % 2 else "CP_Concrete", bev=0.02)
        # oil stain where engines sit
        if R.random() < 0.55:
            q = c + d * R.uniform(-1.2, 1.2) + lat * R.uniform(-0.3, 0.3)
            ground_decal(lv, q, R.uniform(0.5, 1.1), R.choice(["oil_0", "oil_1", "oil_2"]), R.uniform(0.4, 0.85))


def line_strip(B, lv, a, b, w, key, seg=1.0):
    a, b = Vector(a), Vector(b)
    L_ = (b - a).length
    d = (b - a).normalized()
    rgt = Vector((d.y, -d.x, 0))
    n = max(1, int(math.ceil(L_ / seg)))
    u0, v0, u1, v1 = C.rect(key)
    for i in range(n):
        p, q = a + d * (L_ * i / n), a + d * (L_ * (i + 1) / n)
        pts = [p - rgt * w / 2, p + rgt * w / 2, q + rgt * w / 2, q - rgt * w / 2]
        for t in pts:
            t.z = floor_h(lv, t.x, t.y) + 0.004
        vv0 = v0 + (v1 - v0) * ((i % 4) / 4); vv1 = vv0 + (v1 - v0) / 4
        uvs = [(u0, vv0), (u1, vv0), (u1, vv1), (u0, vv1)]
        C.oface(marks_builder(pts[0].z), pts, "CP_Marks", (0, 0, 1), uvs, None)


def ground_decal(lv, p, size, key, strength, ang=None):
    p = Vector(p)
    ang = R.uniform(0, math.pi) if ang is None else ang
    up = Vector((math.cos(ang), math.sin(ang), 0))
    z = floor_h(lv, p.x, p.y) + 0.006
    rgt = Vector((up.y, -up.x, 0))
    pts = [p - rgt * size / 2 - up * size / 2, p + rgt * size / 2 - up * size / 2, p + rgt * size / 2 + up * size / 2, p - rgt * size / 2 + up * size / 2]
    for q in pts:
        q.z = floor_h(lv, q.x, q.y) + 0.006
    u0, v0, u1, v1 = C.DEC[key]["rect"]
    C.oface(nb(f"Decals_L{lv}"), pts, "CP_Decal", (0, 0, 1), [(u0, v0), (u1, v0), (u1, v1), (u0, v1)], (strength, 0, 0, 1))


def aisle_markings(lv):
    B = grp(lv, -1)
    # direction arrows in the side aisles (one-way loop: up the west side +y, down the east side)
    for sx in (-1, 1):
        for y in (-20.0, -5.0, 5.0, 20.0):
            x = sx * 12.3
            B2 = grp(lv, x)
            c = Vector((x, y, floor_h(lv, x, y) + 0.005))
            up = Vector((0, 1 if sx < 0 else -1, 0))
            rgt = Vector((up.y, -up.x, 0))
            pts = [c - rgt * 0.45 - up * 0.9, c + rgt * 0.45 - up * 0.9, c + rgt * 0.45 + up * 0.9, c - rgt * 0.45 + up * 0.9]
            for q in pts:
                q.z = floor_h(lv, q.x, q.y) + 0.005
            C.aquad(B2, *pts, "floor_arrow_up")
    # 徐行 / 止まれ near the ramp ends on this level, level number at ramp arrivals
    ends = {0: [(-2.1, -12.5, "floor_slow", -1)], 1: [(-2.1, 12.5, "floor_lv2", 1), (2.1, 12.5, "floor_up", 1)],
            2: [(2.1, -12.5, "floor_lv3", -1), (-2.1, -12.5, "floor_up", -1)], 3: [(-2.1, 12.5, "floor_lv4", 1)]}
    for (x, y, key, sgn) in ends[lv]:
        c = Vector((x, y, 0))
        up = Vector((0, -sgn, 0)) * -1 if key.startswith("floor_lv") else Vector((0, sgn, 0))
        up = Vector((0, sgn, 0))
        rgt = Vector((up.y, -up.x, 0))
        w_, h_ = (1.6, 0.8) if not key.startswith("floor_lv") else (1.5, 1.0)
        pts = [c - rgt * w_ / 2 - up * h_ / 2, c + rgt * w_ / 2 - up * h_ / 2, c + rgt * w_ / 2 + up * h_ / 2, c - rgt * w_ / 2 + up * h_ / 2]
        for q in pts:
            q.z = floor_h(lv, q.x, q.y) + 0.005
        C.aquad(grp(lv, x), *pts, key)
    # yellow edge lines along the side aisles
    for sx in (-1, 1):
        for xl in (sx * 9.65, sx * 14.95):
            line_strip(grp(lv, xl), lv, (xl, -23.4, 0), (xl, 23.4, 0), 0.1, "line_yellow", seg=1.5)
    # tyre marks in the aisles, leaves near the open edges, cracks, tide lines around gullies
    for k in range(10):
        x = R.choice([-1, 1]) * R.uniform(10.5, 14.0); y = R.uniform(-24, 24)
        ground_decal(lv, (x, y, 0), R.uniform(1.5, 3.0), "tyre_marks", R.uniform(0.3, 0.6), ang=R.uniform(-0.3, 0.3))
    for k in range(14):
        e = R.choice(OPEN_EDGES[:4])
        if e[0] == "x":
            p = (e[1] - math.copysign(R.uniform(0.4, 2.2), e[1]), R.uniform(e[2], e[3]), 0)
        else:
            p = (R.uniform(e[2], e[3]), e[1] - math.copysign(R.uniform(0.4, 2.2), e[1]), 0)
        ground_decal(lv, p, R.uniform(0.8, 1.8), R.choice(["leaves_0", "leaves_1"]), R.uniform(0.6, 1.0))
    for k in range(6):
        ground_decal(lv, (R.uniform(-18, 18), R.uniform(-28, 28), 0), R.uniform(1.0, 2.5), "cracks", R.uniform(0.4, 0.7))
    for (gx, gy) in GULLIES:
        if R.random() < 0.6:
            ground_decal(lv, (gx, gy, 0), R.uniform(1.2, 2.4), "tide", R.uniform(0.4, 0.7))
        gully(grp(lv, gx), lv, gx, gy)


def gully(B, lv, x, y):
    z = floor_h(lv, x, y)
    BA.box(B, x - 0.22, x + 0.22, y - 0.22, y + 0.22, z - 0.005, z + 0.004, "cp_steel_dark", skip=("-z",))
    for k in range(5):
        xx = x - 0.16 + k * 0.08
        BA.box(B, xx - 0.012, xx + 0.012, y - 0.18, y + 0.18, z + 0.004, z + 0.006, "cp_concrete_dark", skip=("-z",))
    ground_decal(lv, (x, y, 0), 0.9, "drain_stain", 0.6)


# ============================================================== ceiling services, fixtures, cabinets
FIXTURES = []
# art-directed: the one tube nearest the 3F spawn works, so the players' first view has a lit pool on the left (rest stays dark)
FORCE_ON = {(2, 32)}


def fixtures(lv):
    zc = (LV[lv + 1] if lv < 3 else ROOF) - SLAB
    spots = []
    for sx in (-1, 1):
        for y in (-18.75, -11.25, -3.75, 3.75, 11.25, 18.75):
            spots.append((sx * 12.3, y, "y"))
        for y in (-18.75, -3.75, 11.25):
            spots.append((sx * 17.4, y + 3.75, "y"))
        spots.append((sx * 7.0, -3.75, "y")); spots.append((sx * 7.0, 3.75, "y"))
        spots.append((sx * 5.6, sx * 19.0, "x"))
    for sy in (-1, 1):
        for x in (-15.0, -5.0, 5.0, 15.0):
            spots.append((x, sy * 26.6, "x"))
        for x in (-6.8, 0.0, 6.8):
            spots.append((x, sy * 13.5, "x"))
    sodium = lv == 0
    rng = random.Random(SEED * 31 + lv)
    for i, (x, y, along) in enumerate(spots):
        state = "on"
        rr = rng.random()
        if rr < 0.30:
            state = "dead"
        elif rr < 0.36:
            state = "flicker"
        if (lv, i) in FORCE_ON:
            if state == "dead":
                R.random()   # keep the global stream identical (a dead fixture draws once for its hanging cover)
            state = "on"
        FIXTURES.append((lv, x, y, along, state, sodium))
        fixture(grp(lv, x), lv, x, y, zc, along, state, sodium, i)
    # ramp lamps (sodium, on the soffit above each ramp's middle)


def fixture(B, lv, x, y, zc, along, state, sodium, idx):
    L_, w = (1.3, 0.22) if not sodium else (0.6, 0.35)
    if along == "y":
        x0, x1, y0, y1 = x - w / 2, x + w / 2, y - L_ / 2, y + L_ / 2
    else:
        x0, x1, y0, y1 = x - L_ / 2, x + L_ / 2, y - w / 2, y + w / 2
    zb = zc - 0.12
    BA.CTX["grime"], BA.CTX["rust"] = 0.7, 0.4
    BA.bbox(B, x0, x1, y0, y1, zb, zc - 0.02, "cp_fixture", bev=0.015, skip=("+z",))
    for k in range(2):   # hanger rods
        t = 0.3 + 0.4 * k
        px, py = (x, y0 + (y1 - y0) * t) if along == "y" else (x0 + (x1 - x0) * t, y)
        BA.box(B, px - 0.01, px + 0.01, py - 0.01, py + 0.01, zc - 0.02, zc, "cp_galv")
    # tubes / lens (bottom)
    tube = {"on": "cp_sodium" if sodium else "cp_tube_on", "dead": "cp_tube_dead", "flicker": "cp_tube_dead"}[state]
    inset = 0.03
    lens = [(x0 + inset, y0 + inset, zb - 0.025), (x1 - inset, y0 + inset, zb - 0.025), (x1 - inset, y1 - inset, zb - 0.025), (x0 + inset, y1 - inset, zb - 0.025)]
    BA.box(B, x0 + inset, x1 - inset, y0 + inset, y1 - inset, zb - 0.025, zb, tube, skip=("+z",))
    if state == "dead" and R.random() < 0.3:
        # cover hanging open
        C.oface(B, [(x0, y0, zb), (x1, y0, zb), (x1 - 0.05, y0 - 0.0, zb - 0.25), (x0 + 0.05, y0, zb - 0.25)], "cp_plastic_white", (0, -1, 0))
        C.oface(B, [(x0, y0, zb), (x1, y0, zb), (x1 - 0.05, y0 - 0.0, zb - 0.25), (x0 + 0.05, y0, zb - 0.25)], "cp_plastic_white", (0, 1, 0))
    col = (1.0, 0.58, 0.22) if sodium else (0.80, 1.0, 0.90)
    pos = (x, y, zb - 0.18)
    if state == "on":
        light("point", pos, col, 2.4 if not sodium else 2.6, 8.5, name=f"fx_{lv}_{idx}")
    elif state == "flicker":
        F = nb(f"Flicker_{len(FLICKERS):02d}")
        BA.box(F, x0 + inset, x1 - inset, y0 + inset, y1 - inset, zb - 0.03, zb - 0.004, "cp_sodium" if sodium else "cp_tube_on", skip=("+z",))
        d = light("point", pos, col, 2.2, 7.5, mode="flicker", name=f"flk_{lv}_{idx}", mesh=F.name)
        FLICKERS.append(d)
        light("point", pos, col, 0.35, 6.0, name=f"flkbase_{lv}_{idx}")   # baked residual glow
    # soot above
    C.ndecal(nb(f"Decals_L{lv}"), (x, y, zc), (0, 0, -1), (0, 1, 0) if along == "y" else (1, 0, 0), 1.0, 2.2, "soot", 0.6, off=0.006)


FLICKERS = []


def services(lv):
    """Sprinkler mains (red), cable trays with cables, drain pipes down columns, conduits."""
    zc = (LV[lv + 1] if lv < 3 else ROOF) - SLAB
    BA.CTX["grime"], BA.CTX["rust"] = 0.8, 0.6
    for sx in (-1, 1):
        x = sx * 14.6
        B = grp(lv, x)
        C.cyl_axis(B, (x, -29.6, zc - 0.32), (x, 29.6, zc - 0.32), 0.055, "cp_pipe_red", segs=8, caps=False)
        for y in range(-27, 28, 4):
            C.cyl_axis(B, (x, y, zc - 0.38), (x, y, zc - 0.48), 0.012, "cp_galv", segs=4)
            BA.box(B, x - 0.04, x + 0.04, y - 0.04, y + 0.04, zc - 0.5, zc - 0.48, "cp_alu")
        for y in range(-28, 29, 3):
            BA.box(B, x - 0.1, x + 0.1, y - 0.015, y + 0.015, zc - 0.26, zc - 0.25, "cp_galv")
            BA.box(B, x - 0.01, x + 0.01, y - 0.01, y + 0.01, zc - 0.25, zc, "cp_galv")
        # cable tray
        xt = sx * 10.6
        Bt = grp(lv, xt)
        for y0 in range(-29, 29, 3):
            y1 = min(29.6, y0 + 3)
            BA.box(Bt, xt - 0.2, xt + 0.2, y0, y1, zc - 0.42, zc - 0.40, "cp_galv", skip=())
            for s in (-1, 1):
                BA.box(Bt, xt + s * 0.2 - 0.005, xt + s * 0.2 + 0.005, y0, y1, zc - 0.42, zc - 0.34, "cp_galv")
            for k in range(3):
                cx = xt - 0.12 + k * 0.1
                C.cyl_axis(Bt, (cx, y0, zc - 0.385), (cx, y1, zc - 0.385 + 0.005 * math.sin(y0 + k)), 0.018, "cp_cable", segs=4, caps=False)
        for y in range(-27, 28, 6):
            BA.box(Bt, xt - 0.01, xt + 0.01, y - 0.01, y + 0.01, zc - 0.4, zc, "cp_galv")
    # drain pipes down perimeter columns
    for (x, y) in ((-19.5, -15.0), (19.5, 15.0), (-19.5, 22.5), (19.5, -7.5), (-9.3, 29.5)):
        p = Vector((x, y, 0)) + Vector((0.32 if x < 0 else -0.32, 0, 0)) if abs(x) > 19 else Vector((x, y - 0.32, 0))
        B = grp(lv, x)
        C.cyl_axis(B, (p.x, p.y, LV[lv]), (p.x, p.y, zc), 0.06, "cp_pvc", segs=8, caps=False)
        for z in (LV[lv] + 0.5, LV[lv] + 1.7):
            BA.box(B, p.x - 0.075, p.x + 0.075, p.y - 0.075, p.y + 0.075, z, z + 0.04, "cp_galv")
        ground_decal(lv, (p.x, p.y, 0), 0.8, "tide", 0.6)


def cabinets(lv):
    """Fire hose cabinets, extinguishers, electrical (maintenance) cabinets; returns FZ spots."""
    fz = []
    B = grp(lv, -1)
    # fire hose cabinets on the west parapet columns and east
    for (x, y, n) in ((-19.2, -7.5 + 1.0, (1, 0, 0)), (19.2, 7.5 - 1.0, (-1, 0, 0))):
        Bc = grp(lv, x)
        z = LV[lv]
        BA.bbox(Bc, x - 0.0 if n[0] > 0 else x - 0.24, x + 0.24 if n[0] > 0 else x, y - 0.45, y + 0.45, z + 0.3, z + 1.55, "cp_pipe_red", bev=0.02)
        C.panel_quad(Bc, (x + n[0] * 0.24, y, z + 0.92), n, (0, 0, 1), 0.85, 1.15, "fire_cab", off=0.003)
        Bc.face([(x + n[0] * 0.245, y - 0.06, z + 1.62), (x + n[0] * 0.245, y + 0.06, z + 1.62), (x + n[0] * 0.245, y + 0.06, z + 1.74), (x + n[0] * 0.245, y - 0.06, z + 1.74)][::(1 if n[0] > 0 else -1)], "cp_led_red")
        light("point", (x + n[0] * 0.4, y, z + 1.7), (1.0, 0.1, 0.06), 0.18, 1.6, name=f"fire_{lv}_{x:.0f}")
    # electrical cabinets (fuse candidates)
    spots = {0: [(3.95, 4.0, (1, 0, 0)), (-19.6, 12.0, (1, 0, 0))],
             1: [(-4.6, 12.6, (0, 1, 0)), (19.6, 2.0, (-1, 0, 0))],
             2: [(-19.6, -12.0, (1, 0, 0)), (9.0, -15.6, (0, -1, 0))],
             3: [(19.6, 12.0, (-1, 0, 0)), (-9.0, 15.6, (0, 1, 0))]}[lv]
    for (x, y, n) in spots:
        Bc = grp(lv, x)
        z = LV[lv]
        n = Vector(n)
        c = Vector((x, y, z + 1.05)) + n * 0.15
        rgt = Vector((0, 0, 1)).cross(n).normalized()
        a = c - rgt * 0.36 - n * 0.15; b = c + rgt * 0.36 + n * 0.15
        BA.bbox(Bc, min(a.x, b.x), max(a.x, b.x), min(a.y, b.y), max(a.y, b.y), z + 0.25, z + 1.85, "cp_paint_grey", bev=0.02)
        C.panel_quad(Bc, tuple(c + n * 0.15), tuple(n), (0, 0, 1), 0.7, 0.95, "elec_cab", off=0.003)
        C.cyl_axis(Bc, c + rgt * 0.2 + Vector((0, 0, 0.8)), c + rgt * 0.2 + Vector((0, 0, (LV[lv + 1] if lv < 3 else ROOF) - SLAB - z - 1.05)), 0.03, "cp_galv", segs=6)
        colbox(min(a.x, b.x), max(a.x, b.x), min(a.y, b.y), max(a.y, b.y), z, z + 1.85)
        fz.append((tuple(c + n * 0.35 + Vector((0, 0, -0.1))), tuple(n)))
        C.ndecal(nb(f"Decals_L{lv}"), tuple(c - n * 0.0 + n * 0.151 + Vector((0, 0, -0.6))), tuple(n), (0, 0, 1), 0.7, 0.6, "rust_run", 0.5, off=0.004)
    # notices on parapet faces
    for k, key in enumerate(["notice_cctv", "notice_theft", "notice_smoke", "notice_idle", "notice_hours"]):
        if (k + lv) % 2:
            continue
        x = -XW + 0.2
        y = -20 + k * 9.5
        C.panel_quad(grp(lv, x), (x, y, LV[lv] + 1.6), (1, 0, 0), (0, 0, 1), 0.42, 0.56, key, off=0.006) if False else None
    # notices on columns (aisle faces) - readable, cheap
    for k, (x, y, n) in enumerate(((-9.0, -7.5, (1, 0, 0)), (9.0, 7.5, (-1, 0, 0)), (-9.0, 22.5, (1, 0, 0)), (9.0, -22.5, (-1, 0, 0)))):
        key = ["notice_cctv", "notice_theft", "notice_smoke", "notice_idle", "notice_slow", "notice_hours"][(k + lv * 2) % 6]
        C.panel_quad(grp(lv, x), (x, y, LV[lv] + 1.05), n, (0, 0, 1), 0.36, 0.48, key, off=0.004)
    # hanging direction signs from the soffit: to the stairs / exit
    zc = (LV[lv + 1] if lv < 3 else ROOF) - SLAB
    for (x, y, n, key) in ((-12.3, 22.0, (0, -1, 0), "dir_stairs"), (12.3, -14.0, (0, 1, 0), "dir_stairs"), (-12.3, -14.0, (0, 1, 0), "dir_down" if lv > 0 else "dir_exit_l"),
                           (12.3, 14.0, (0, -1, 0), "dir_up" if lv < 3 else "dir_down")):
        Bs = grp(lv, x)
        n = Vector(n)
        rgt = Vector((0, 0, 1)).cross(n).normalized()
        c = Vector((x, y, LV[lv] + 2.05))
        a, b = c - rgt * 0.62 - n * 0.03, c + rgt * 0.62 + n * 0.03
        BA.box(Bs, min(a.x, b.x), max(a.x, b.x), min(a.y, b.y), max(a.y, b.y), c.z - 0.19, c.z + 0.19, "cp_steel_dark")
        for s in (1, -1):
            C.panel_quad(Bs, tuple(c + n * 0.03 * s), tuple(n * s), (0, 0, 1), 1.2, 0.35, key, off=0.002, flip=False)
        for s in (-0.4, 0.4):
            p = c + rgt * s
            BA.box(Bs, p.x - 0.008, p.x + 0.008, p.y - 0.008, p.y + 0.008, c.z + 0.19, zc, "cp_galv")
    # emergency exit direction signs (lit) at the cross aisles
    for (x, y, n, key) in ((-6.5, 16.6 if lv % 2 == 0 else -16.6, (0, -1, 0) if lv % 2 == 0 else (0, 1, 0), "sign_exit_l"),):
        Bs = grp(lv, x)
        n = Vector(n)
        c = Vector((x, y, LV[lv] + 2.1))
        BA.box(Bs, c.x - 0.3, c.x + 0.3, c.y - 0.05, c.y + 0.05, c.z - 0.12, c.z + 0.12, "cp_plastic_white")
        for s in (1, -1):
            C.panel_quad(Bs, tuple(c + n * 0.05 * s), tuple(n * s), (0, 0, 1), 0.56, 0.22, "sign_exit_l" if s > 0 else "sign_exit_r", off=0.002)
        light("point", tuple(c + Vector((0, 0, -0.2))), (0.25, 1.0, 0.45), 0.25, 2.4, name=f"exitsign_{lv}")
    # CCTV cameras (dead) on beams
    for (x, y) in ((-15.0, -26.0), (15.0, 26.0), (0.0, -13.0)):
        Bc = grp(lv, x)
        z = zc - 0.1
        BA.box(Bc, x - 0.03, x + 0.03, y - 0.03, y + 0.03, z - 0.2, zc, "cp_plastic_white")
        BA.bbox(Bc, x - 0.07, x + 0.07, y - 0.2, y + 0.06, z - 0.32, z - 0.18, "cp_plastic_white", bev=0.02)
        Bc.face([(x - 0.05, y - 0.201, z - 0.3), (x + 0.05, y - 0.201, z - 0.3), (x + 0.05, y - 0.201, z - 0.2), (x - 0.05, y - 0.201, z - 0.2)], "cp_glass_dark")
    return fz


def litter(lv):
    """Cans, bottles, paper cups, receipts, cardboard, cones near walls and corners."""
    rng = random.Random(SEED * 13 + lv)
    B = grp(lv, -1)
    for k in range(26):
        if rng.random() < 0.5:
            e = rng.choice(OPEN_EDGES[:4])
            if e[0] == "x":
                x, y = e[1] - math.copysign(rng.uniform(0.4, 1.4), e[1]), rng.uniform(e[2] + 1, e[3] - 1)
            else:
                x, y = rng.uniform(e[2] + 1, e[3] - 1), e[1] - math.copysign(rng.uniform(0.4, 1.4), e[1])
        else:
            x, y = rng.uniform(-18, 18), rng.uniform(-28, 28)
        if is_void(lv, x, y):
            continue
        z = floor_h(lv, x, y)
        Bl = grp(lv, x)
        kind = rng.random()
        a = rng.uniform(0, math.pi)
        if kind < 0.35:      # can lying
            d = Vector((math.cos(a), math.sin(a), 0))
            C.cyl_axis(Bl, Vector((x, y, z + 0.033)) - d * 0.06, Vector((x, y, z + 0.033)) + d * 0.06, 0.033,
                       rng.choice(["cp_can_red", "cp_can_blue", "cp_can_silver"]), segs=8)
        elif kind < 0.5:     # bottle lying
            d = Vector((math.cos(a), math.sin(a), 0))
            C.cyl_axis(Bl, Vector((x, y, z + 0.035)) - d * 0.1, Vector((x, y, z + 0.035)) + d * 0.06, 0.035, "cp_bottle", segs=8)
            C.cyl_axis(Bl, Vector((x, y, z + 0.035)) + d * 0.06, Vector((x, y, z + 0.035)) + d * 0.12, 0.013, "cp_bottle", segs=6)
        elif kind < 0.75:    # paper / receipts
            s = rng.uniform(0.08, 0.2)
            pts = [(x + math.cos(a) * u - math.sin(a) * v, y + math.sin(a) * u + math.cos(a) * v, z + 0.004) for u, v in ((-s, -s * 0.7), (s, -s * 0.7), (s, s * 0.7), (-s, s * 0.7))]
            Bl.face(pts, "cp_paper")
        elif kind < 0.9:     # flattened cardboard
            s = rng.uniform(0.3, 0.6)
            pts = [(x + math.cos(a) * u - math.sin(a) * v, y + math.sin(a) * u + math.cos(a) * v, z + 0.006) for u, v in ((-s, -s * 0.6), (s, -s * 0.6), (s, s * 0.6), (-s, s * 0.6))]
            Bl.face(pts, "cp_cardboard")
        else:                # cup
            BA.cylinder(Bl, x, y, z, z + 0.1, 0.03, 0.04, "cp_plastic_white", segs=8)
    # a few traffic cones and a barrier
    for k in range(3):
        x, y = rng.choice([(-2.0, -12.5), (2.0, 12.0), (12.3, 27.5), (-16.0, -28.0), (8.0, -25.0)])
        x += rng.uniform(-0.6, 0.6); y += rng.uniform(-0.6, 0.6)
        if is_void(lv, x, y):
            continue
        z = floor_h(lv, x, y)
        Bl = grp(lv, x)
        BA.box(Bl, x - 0.2, x + 0.2, y - 0.2, y + 0.2, z, z + 0.04, "cp_rubber")
        BA.cylinder(Bl, x, y, z + 0.04, z + 0.7, 0.14, 0.025, "cp_cone", segs=10)
        BA.cylinder(Bl, x, y, z + 0.3, z + 0.42, 0.095, 0.075, "cp_paint_white", segs=10, caps=False)


def under_ramp_storage():
    """Ground floor under R1 (strip B): maintenance clutter, a hiding area."""
    B = nb("L0_C")
    rng = random.Random(SEED + 77)
    for k in range(4):   # stacked tyres
        x, y = 2.2 + rng.uniform(-0.6, 0.6), 6.5 + k * 0.9
        for j in range(rng.randint(2, 4)):
            BA.cylinder(B, x, y, j * 0.21, j * 0.21 + 0.2, 0.32, 0.32, "car_tyre", segs=12)
    for k in range(2):   # pallets + boxes
        x, y = 2.0, -3.0 - k * 1.4
        BA.box(B, x - 0.6, x + 0.6, y - 0.5, y + 0.5, 0, 0.14, "cp_wood")
        for j in range(rng.randint(1, 3)):
            BA.bbox(B, x - 0.4, x + 0.4, y - 0.35, y + 0.35, 0.14 + j * 0.42, 0.54 + j * 0.42, "cp_cardboard", bev=0.01)
        colbox(x - 0.6, x + 0.6, y - 0.5, y + 0.5, 0, 0.6)
    for k in range(3):
        x, y = 1.2 + k * 0.5, 2.0
        BA.cylinder(B, x, y, 0, 0.04, 0.2, 0.2, "cp_rubber", segs=8)
        BA.cylinder(B, x, y, 0.04, 0.7, 0.14, 0.025, "cp_cone", segs=10)
    hatch_zone(B, Vector((2.1, 0.0, 0)), (0, 1, 0), 3.0, 18.0, 0) if False else None
    for y in (-8.0, -5.5, 9.5):
        HIDES.append((2.1, y, 0.0))


def leaks():
    """A few ceiling leaks in the middle of the decks (wet patch + puddle + drip emitter)."""
    rng = random.Random(SEED + 5)
    for lv in range(4):
        for k in range(2):
            x, y = rng.choice([-1, 1]) * rng.uniform(10.5, 14.5), rng.uniform(-22, 22)
            zc = (LV[lv + 1] if lv < 3 else ROOF) - SLAB
            LEAKS.append((x, y, LV[lv], rng.uniform(1.2, 2.0)))


# ============================================================== cars
def place_cars():
    rng = random.Random(SEED * 3 + 1)
    counts = {0: 12, 1: 16, 2: 15, 3: 12}
    kinds_w = [("kei", 30), ("minivan", 24), ("sedan", 20), ("hatch", 16)]
    specials = [(0, "van"), (1, "taxi"), (2, "van")]
    covered_left = 4
    plate = 0
    BCARS = {}
    for lv in range(4):
        bays = [b for b in BAYS if b["lv"] == lv]
        # cluster: prefer bays near the ramps / stairs (people park close to exits), but keep some scattered
        rng.shuffle(bays)
        bays.sort(key=lambda b: (abs(bay_frame(b)[0].y) * 0.04 + rng.random()))
        chosen = bays[:counts[lv]]
        for i, b in enumerate(chosen):
            kind = None
            for s in specials:
                if s[0] == lv and s[1] not in [c["kind"] for c in CAR_LIST if c["lv"] == lv]:
                    kind = s[1]
                    break
            if kind is None:
                tot = sum(w for _, w in kinds_w); rr = rng.uniform(0, tot)
                for k, w in kinds_w:
                    rr -= w
                    if rr <= 0:
                        kind = k; break
            covered = lv == 3 and covered_left > 0 and kind in ("sedan", "hatch", "kei") and rng.random() < 0.6
            if covered:
                covered_left -= 1
            nose_out = rng.random() < 0.7
            c, d, lat = bay_frame(b)
            L_ = CARS.TYPES[kind]["L"]
            depth = abs(b["back"] - b["mouth"])
            # rear (or nose) 0.45 m off the back line
            back_pt = c + d * (depth / 2 - 0.45)
            centre = back_pt - d * (L_ / 2)
            centre += lat * rng.uniform(-0.12, 0.12)
            fwd = -d if nose_out else d
            if not nose_out:
                centre = c + d * (depth / 2 - 0.55) - d * (L_ / 2)
            yaw = math.atan2(-fwd.x, fwd.y) + math.radians(rng.uniform(-2.5, 2.5))
            if rng.random() < 0.06:   # badly parked
                yaw += math.radians(rng.uniform(-8, 8)); centre += lat * rng.uniform(-0.4, 0.4)
            centre.z = floor_h(lv, centre.x, centre.y)
            idx = len(CAR_LIST)
            alarm = (not covered and rng.random() < 0.65) or kind in ("taxi",)
            CAR_LIST.append({"idx": idx, "lv": lv, "kind": kind, "covered": covered, "pos": centre, "yaw": yaw, "alarm": alarm,
                             "seed": SEED * 1000 + idx, "plate": plate, "nose_out": nose_out, "bay": b})
            plate += 1
            b["car"] = idx
    print("CARS", len(CAR_LIST), {k: sum(1 for c in CAR_LIST if c["kind"] == k) for k in ("kei", "hatch", "sedan", "minivan", "van", "taxi")},
          "covered", sum(1 for c in CAR_LIST if c["covered"]), "alarm", sum(1 for c in CAR_LIST if c["alarm"]))


def build_cars():
    out = []
    for c in CAR_LIST:
        name = f"CarMesh_{c['idx']:03d}"
        B0 = CB(name + "_LOD0"); B1 = CB(name + "_LOD1")
        H = CB(name + "_Hazard") if c["alarm"] else None
        info = CARS.build_car(B0, c["kind"], c["seed"], 0, c["covered"], plate=c["plate"], hazard=H)
        CARS.build_car(B1, c["kind"], c["seed"], 1, c["covered"], paint=info["paint"], plate=c["plate"])
        c["info"] = info
        # masks: exposure in world space, a little puddle bias 0
        M = Matrix.Translation(c["pos"]) @ Matrix.Rotation(c["yaw"], 4, "Z")
        for Bx in (B0, B1) + ((H,) if H else ()):
            for fi, f in enumerate(Bx.faces):
                p0, p1, p2 = (Vector(Bx.verts[f[k]]) for k in range(3))
                n = (p1 - p0).cross(p2 - p0)
                if n.length > 1e-9:
                    n.normalize()
                nw = (M.to_3x3() @ n)
                for k, vi in enumerate(f):
                    pw = M @ Vector(Bx.verts[vi])
                    e = exposure_inside(pw, nw) * (1.0 if nw.z > -0.3 else 0.3)
                    Bx.cols[fi][k][3] = e
                    Bx.cols[fi][k][1] = 0.0
        out.append((c, B0, B1, H))
        # under-car contact shadow (multiply decal)
        sh = Vector(c["pos"])
        fwd = Vector((-math.sin(c["yaw"]), math.cos(c["yaw"]), 0))
        rgt = Vector((fwd.y, -fwd.x, 0))
        w_, l_ = info["W"] + 0.35, info["L"] + 0.35
        pts = [sh - rgt * w_ / 2 - fwd * l_ / 2, sh + rgt * w_ / 2 - fwd * l_ / 2, sh + rgt * w_ / 2 + fwd * l_ / 2, sh - rgt * w_ / 2 + fwd * l_ / 2]
        for q in pts:
            q.z = floor_h(c["lv"], q.x, q.y) + 0.007
        u0, v0, u1, v1 = C.DEC["car_shadow"]["rect"]
        C.oface(nb(f"Decals_L{c['lv']}"), pts, "CP_Decal", (0, 0, 1), [(u0, v0), (u1, v0), (u1, v1), (u0, v1)], (0.95, 0, 0, 1))
        tris = B0.tris()
        c["tris"] = (tris, B1.tris())
    t0 = [c["tris"][0] for c in CAR_LIST]
    print(f"CAR tris LOD0 min {min(t0)} max {max(t0)} mean {sum(t0) / len(t0):.0f}; LOD1 mean {sum(c['tris'][1] for c in CAR_LIST) / len(CAR_LIST):.0f}")
    return out


# ============================================================== surroundings
def surroundings():
    """Street (south) with sodium lamps, lanes either side, city blocks (visuals' building()), expressway, skyline."""
    BA.CTX["ground"] = False
    G = nb("Outside_Ground")
    BA.CTX["grime"], BA.CTX["rust"] = 0.5, 0.3
    # ground plates around the car park
    BA.box(G, -70, 70, -46, -33.2, -0.17, -0.15, "M_asphalt", skip=("-z", "-x", "+x", "-y", "+y"))
    BA.box(G, -70, 70, -33.2, -30.0, -0.15, 0.0, "M_pavers", skip=("-z", "-x", "+x", "-y"))
    BA.box(G, -70, 70, -50, -46, -0.15, 0.0, "M_pavers", skip=("-z", "-x", "+x", "+y"))
    BA.box(G, -32, -20, -30, 40, -0.17, -0.15, "M_asphalt_b", skip=("-z", "-x", "-y", "+y"))
    BA.box(G, 20, 32, -30, 40, -0.17, -0.15, "M_asphalt_b", skip=("-z", "+x", "-y", "+y"))
    BA.box(G, -20, 20, 33.2, 46, -0.17, -0.15, "M_asphalt_b", skip=("-z", "-y", "+y", "-x", "+x"))
    BA.box(G, -20.0, 20.0, -30.0, 30.0, -0.6, 0.0, "CP_Concrete", skip=("+z", "-z"))
    # road markings on the street
    for x in range(-60, 61, 6):
        BA.box(G, x, x + 3, -39.7, -39.5, -0.15, -0.145, "cp_paint_white", skip=("-z",))
    BA.box(G, -70, 70, -45.4, -45.3, -0.15, -0.145, "cp_paint_white", skip=("-z",))
    BA.box(G, -70, 70, -33.8, -33.7, -0.15, -0.145, "cp_paint_white", skip=("-z",))
    # street lamps (sodium) + cones of light in the rain
    BA.CONES = nb("LightCones")
    for (x, y, arm) in ((-24.0, -32.6, -1), (-2.0, -32.6, -1), (18.0, -32.6, -1), (-27.0, -47.0, 1), (10.0, -47.0, 1),
                        (-23.5, 5.0, 0), (23.5, 10.0, 0), (0.0, 36.0, 0)):
        lamp_post(G, x, y, arm)
    # pylon sign at the corner of the entrance
    P = nb("City_S")
    BA.box(P, -21.0, -20.6, -33.0, -32.6, 0, 7.0, "cp_steel_dark")
    BA.box(P, -21.6, -20.0, -32.95, -32.65, 2.2, 7.2, "cp_paint_white", faces={"-y": ("CP_Atlas", C.rect("pylon")), "+y": ("CP_Atlas", C.rect("pylon"))})
    light("point", (-20.8, -34.0, 4.5), (0.5, 0.65, 1.0), 1.6, 7.0, name="pylon")
    # vending machines on the south pavement (visuals' vending needs a facade frame: simple own version)
    for k, x in enumerate((-30.0, -28.9)):
        BA.bbox(P, x - 0.5, x + 0.5, -33.0, -32.2, 0, 1.83, "cp_plastic_white", bev=0.02)
        P.face([(x - 0.42, -33.002, 0.75), (x + 0.42, -33.002, 0.75), (x + 0.42, -33.002, 1.75), (x - 0.42, -33.002, 1.75)][::-1], "cp_window_cool")
    light("point", (-29.4, -33.8, 1.2), (0.75, 0.85, 1.0), 1.4, 6.0, name="vending")
    # city blocks: facades facing the car park
    blocks = [
        ("City_S", BA.Frame(Vector((0, -50.0, -0.15)), Vector((1, 0, 0)), Vector((0, 1, 0))), -60, 60, (3, 8)),
        ("City_W", BA.Frame(Vector((-32.0, 0, -0.15)), Vector((0, -1, 0)), Vector((1, 0, 0))), -45, 30, (4, 9)),
        ("City_E", BA.Frame(Vector((32.0, 0, -0.15)), Vector((0, 1, 0)), Vector((-1, 0, 0))), -30, 45, (3, 7)),
        ("City_N", BA.Frame(Vector((0, 46.0, -0.15)), Vector((-1, 0, 0)), Vector((0, -1, 0))), -32, 32, (2, 4)),
    ]
    rng = random.Random(SEED + 99)
    nl0 = len(BA.LIGHTS)
    for name, fr, u0, u1, floors in blocks:
        u = u0
        i = 0
        while u < u1 - 3:
            w = rng.uniform(6.5, 11.0)
            if u1 - (u + w) < 4:
                w = u1 - u
            BA.building(nb(name), fr, u, u + w, floors=rng.randint(*floors), seed=SEED * 977 + i + zlib.crc32(name.encode()) % 1000, far=True,
                        depth=rng.uniform(9, 14))
            u += w; i += 1
    BA.DETAIL = 1
    # keep a handful of the city's shop lights near us as baked lights (signs glow, windows are emissive)
    cand = []
    for l in BA.LIGHTS[nl0:]:
        p = Vector(l["pos"])
        d = max(abs(p.x) - XW, abs(p.y) - YL, 0)
        if l["power"] >= 12 and d < 22 and p.z < 9:
            cand.append((d, l))
    cand.sort(key=lambda t: t[0])
    for d, l in cand[:14]:
        light("point", l["pos"], l["color"], min(2.2, l["power"] / 16.0), min(9.0, l["range"] * 1.6), name="city")
    BA.LIGHTS.clear()
    expressway()
    skyline()


def lamp_post(G, x, y, arm):
    BA.cylinder(G, x, y, 0, 7.0, 0.1, 0.075, "M_pole", segs=8)
    if arm == 0:
        hx, hy = x, y
        BA.box(G, hx - 0.25, hx + 0.25, hy - 0.25, hy + 0.25, 7.0, 7.12, "cp_steel_dark")
        BA.box(G, hx - 0.2, hx + 0.2, hy - 0.2, hy + 0.2, 6.98, 7.0, "cp_sodium")
    else:
        hx, hy = x, y + arm * 1.6
        BA.tube(G, [(x, y, 6.8), (x, y + arm * 0.8, 7.15), (hx, hy, 7.1)], 0.045, "M_pole", sides=5)
        BA.box(G, hx - 0.15, hx + 0.15, hy - 0.32, hy + 0.32, 6.96, 7.12, "cp_steel_dark")
        BA.box(G, hx - 0.12, hx + 0.12, hy - 0.28, hy + 0.28, 6.94, 6.96, "cp_sodium")
    col = (1.0, 0.55, 0.2)
    light("point", (hx, hy, 6.6), col, 3.2, 14.0, name="street")
    BA.light_cone((hx, hy, 6.9), 6.8, 2.3, 2.3, col, k=0.11)


def expressway():
    """Elevated expressway north of the block: deck, piers, sound barriers, sodium lamps, a sign gantry."""
    E = nb("Expressway")
    BA.CTX["grime"], BA.CTX["rust"] = 0.8, 0.4
    y0, y1, z = 58.0, 72.0, 12.5
    BA.box(E, -160, 160, y0, y1, z - 1.6, z, "M_concrete")
    for x in range(-150, 151, 30):
        BA.box(E, x - 1.2, x + 1.2, (y0 + y1) / 2 - 3, (y0 + y1) / 2 + 3, -0.15, z - 1.6, "M_concrete", skip=("-z",))
    for yb in (y0, y1 - 0.3):
        BA.box(E, -160, 160, yb, yb + 0.3, z, z + 1.1, "M_concrete")
        BA.box(E, -160, 160, yb + 0.1, yb + 0.2, z + 1.1, z + 3.0, "cp_glass_booth")
    for x in range(-150, 151, 20):
        BA.box(E, x - 0.08, x + 0.08, y0 + 0.4, y0 + 0.56, z, z + 9.0, "M_pole")
        BA.box(E, x - 0.2, x + 0.2, y0 + 0.4, y0 + 1.6, z + 8.9, z + 9.05, "cp_steel_dark")
        BA.box(E, x - 0.16, x + 0.16, y0 + 0.5, y0 + 1.5, z + 8.88, z + 8.9, "cp_sodium")
    # gantry sign
    BA.box(E, -8.2, -7.8, y0 - 0.2, y0 + 0.2, z, z + 7.5, "cp_galv")
    BA.box(E, 7.8, 8.2, y0 - 0.2, y0 + 0.2, z, z + 7.5, "cp_galv")
    BA.box(E, -8.2, 8.2, y0 - 0.25, y0 + 0.25, z + 7.0, z + 7.4, "cp_galv")
    C.panel_quad(E, (0, y0 - 0.25, z + 5.6), (0, -1, 0), (0, 0, 1), 6.0, 3.0, "hw_sign", off=0.01)
    BA.CONES = nb("LightCones")


def skyline():
    S = nb("Skyline")
    rs = random.Random(SEED + 5)
    for k in range(70):
        ang = 2 * math.pi * k / 70 + rs.uniform(-0.03, 0.03)
        dist = rs.uniform(95, 220)
        cx, cy = math.cos(ang) * dist, math.sin(ang) * dist
        w = rs.uniform(14, 34); h = rs.uniform(20, 120) * (1.3 if abs(math.sin(ang)) > 0.7 else 1.0)
        BA.box(S, cx - w / 2, cx + w / 2, cy - w / 2, cy + w / 2, -0.2, h, "M_skyline", skip=("-z",))
        if rs.random() < 0.4:
            BA.box(S, cx - 0.4, cx + 0.4, cy - 0.4, cy + 0.4, h, h + 0.6, "cp_led_red", skip=("-z",))


# ============================================================== roof (outside top), facade bands
def roof_and_facade():
    B = nb("Roof")
    BA.CTX["grime"] = 0.9
    BA.box(B, -XW, XW, -YL, YL, ROOF - 0.01, ROOF, "CP_Concrete", skip=("-z",))
    for (x0, x1, y0, y1) in ((-XW, XW, -YL, -YL + 0.2), (-XW, XW, YL - 0.2, YL), (-XW, -XW + 0.2, -YL, YL), (XW - 0.2, XW, -YL, YL)):
        BA.box(B, x0, x1, y0, y1, ROOF, ROOF + 0.9, "CP_Concrete", skip=("-z",))
    # rooftop plant: AC units, a water tank, a rooftop sign facing the street
    for k in range(5):
        x, y = -12 + k * 6, R.uniform(-20, 20)
        BA.bbox(B, x - 0.6, x + 0.6, y - 0.4, y + 0.4, ROOF, ROOF + 0.9, "cp_plastic_white", bev=0.03)
    BA.box(B, -18, -17.8, -29.0, -28.8, ROOF, ROOF + 4.4, "cp_steel_dark")
    BA.box(B, -11.0, -10.8, -29.0, -28.8, ROOF, ROOF + 4.4, "cp_steel_dark")
    BA.box(B, -18.5, -10.3, -29.3, -29.0, ROOF + 2.0, ROOF + 4.2, "cp_paint_white", faces={"-y": ("CP_Atlas", C.rect("logo_koyo"))})
    light("point", (-14.4, -31.5, ROOF + 1.6), (0.7, 0.8, 1.0), 2.0, 8.0, name="roofsign")
    # facade: a white band on the outer edge beams (level identity on the outside)
    for lv in range(4):
        zt = (LV[lv + 1] if lv < 3 else ROOF)
        Bg = grp(lv, -1)


# ============================================================== exposure / masks pass
STRUCT_PREFIX = ("L0_", "L1_", "L2_", "L3_", "Stair_", "Mesh_", "Marks_", "Shutter", "Flicker_")


def masks_pass():
    # outside geometry: sky-visibility exposure (visuals' ray caster), against everything solid
    outside = [b for b in BUILDERS.values() if b.name.startswith(("City_", "Outside_", "Expressway", "Towers_Out", "Roof"))]
    occluders = outside + [b for b in BUILDERS.values() if b.name.startswith(("L0_", "L1_", "L2_", "L3_"))]
    try:
        BA.compute_exposure(occluders)
    except Exception as ex:
        print("exposure (outside) failed:", ex)
    # inside: wind-driven rain from the open edges
    for b in BUILDERS.values():
        if not b.name.startswith(STRUCT_PREFIX):
            continue
        for fi, f in enumerate(b.faces):
            p0, p1, p2 = (Vector(b.verts[f[k]]) for k in range(3))
            n = (p1 - p0).cross(p2 - p0)
            if n.length < 1e-12:
                continue
            n.normalize()
            for k, vi in enumerate(f):
                p = b.verts[vi]
                if inside_footprint(p) or b.name.startswith(("Stair_", "Shutter", "Flicker_")):
                    e = exposure_inside(p, n) if not b.name.startswith("Stair_") else 0.0
                else:
                    e = b.cols[fi][k][3]   # outer facade: keep the ray result
                b.cols[fi][k][3] = e


# ============================================================== markers
def markers_all(fz_cab):
    # spawns: deck 2 (3F) near stair A, facing the ramp core
    sp = [(-12.6, 27.4), (-11.3, 27.4), (-10.0, 27.4), (-12.0, 26.2), (-10.7, 26.2), (-9.4, 26.2)]
    tgt = Vector((-2.0, 10.5, 0))
    for i, (x, y) in enumerate(sp):
        f = (tgt - Vector((x, y, 0))).normalized()
        marker(f"PlayerSpawns/SP_{i}", (x, y, LV[2] + 0.02), tuple(f))
    hs = [(12.3, -20.0, 0), (12.3, 20.0, 3), (-12.3, -20.0, 1), (-12.3, -18.0, 3)]
    for i, (x, y, lv) in enumerate(hs):
        marker(f"Hunter/HS_{i}", (x, y, LV[lv] + 0.02), (0, 1 if y < 0 else -1, 0))
    loop = [(-12.3, -26.6), (-12.3, -13.5), (-12.3, 0.0), (-12.3, 13.5), (-12.3, 26.6), (0.0, 26.6),
            (12.3, 26.6), (12.3, 13.5), (12.3, 0.0), (12.3, -13.5), (12.3, -26.6), (0.0, -26.6)]
    for lv in range(4):
        pts = loop if lv != 0 else [(x, y) for (x, y) in loop if not (y < -25 and -17 < x < -4)] + [(-12.3, -24.0)]
        if lv == 0:
            pts = [(-12.3, -24.0), (-12.3, -13.5), (-12.3, 0.0), (-12.3, 13.5), (-12.3, 26.6), (0.0, 26.6),
                   (12.3, 26.6), (12.3, 13.5), (12.3, 0.0), (12.3, -13.5), (12.3, -26.6), (0.0, -26.6)]
        for j, (x, y) in enumerate(pts):
            nx, ny = pts[(j + 1) % len(pts)]
            f = Vector((nx - x, ny - y, 0)).normalized()
            marker(f"Patrol/PT_{lv}_{j:02d}", (x, y, LV[lv] + 0.02), tuple(f))
    # fuses
    fz = {}
    fz["FZ_00"] = None   # booth (already placed)
    cab = fz_cab
    # car boots: choose nose-in cars (boot toward the aisle) per level
    boots = {}
    for lv in range(4):
        cand = [c for c in CAR_LIST if c["lv"] == lv and not c["nose_out"] and not c["covered"] and c["kind"] != "van"]
        cand += [c for c in CAR_LIST if c["lv"] == lv and not c["covered"] and c not in cand]
        boots[lv] = cand
    def boot_marker(name, c):
        info = c["info"]
        M = Matrix.Translation(c["pos"]) @ Matrix.Rotation(c["yaw"], 4, "Z")
        p = M @ Vector(info["boot"])
        back = M.to_3x3() @ Vector((0, -1, 0))
        marker(f"Fuses/{name}", tuple(p + back * 0.15), tuple(back))
    order = [  # (name, kind, level, extra)
        ("FZ_01", "cab", 0, 0), ("FZ_02", "boot", 0, 0), ("FZ_03", "cab", 0, 1),
        ("FZ_04", "boot", 1, 0), ("FZ_05", "stairB_mid", 1, 0), ("FZ_06", "cab", 1, 0), ("FZ_07", "boot", 1, 1),
        ("FZ_08", "cab", 2, 0), ("FZ_09", "boot", 2, 0), ("FZ_10", "stairA_mid", 2, 0), ("FZ_11", "cab", 2, 1),
        ("FZ_12", "boot", 3, 0), ("FZ_13", "cab", 3, 0), ("FZ_14", "stairB_mid", 3, 0), ("FZ_15", "boot", 3, 1),
    ]
    for name, kind, lv, k in order:
        if kind == "cab":
            p, n = cab[lv][k]
            marker(f"Fuses/{name}", p, n)
        elif kind == "boot":
            boot_marker(name, boots[lv][k])
        elif kind.startswith("stair"):
            T = TA if kind.startswith("stairA") else TB
            W, LU, LVv, land, mid = STAIR_FRAMES[kind[5]]
            p = Vector(W(LU - 0.3, LVv / 2, LV[lv] + 1.5 + 0.02))
            n = (Vector(W(LU - 1.0, LVv / 2, 0)) - Vector(W(LU - 0.3, LVv / 2, 0))).normalized()
            # a small metal tool box on the landing
            Bs = nb(f"Stair_{kind[5]}")
            BA.bbox(Bs, p.x - 0.22, p.x + 0.22, p.y - 0.22, p.y + 0.22, p.z - 0.02, p.z + 0.22, "cp_pipe_red", bev=0.015)
            marker(f"Fuses/{name}", (p.x, p.y, p.z + 0.24), tuple(n))
    # hides: behind pillars / vans / under the ramp / booth (+ a few computed next to columns)
    for c in CAR_LIST:
        if c["kind"] == "van":
            M = Matrix.Translation(c["pos"]) @ Matrix.Rotation(c["yaw"], 4, "Z")
            p = M @ Vector((1.25, 0.0, 0.0))
            HIDES.append((p.x, p.y, LV[c["lv"]]))
    for lv in range(4):
        for (x, y) in ((-19.0, 11.25 + 1.6), (19.0, -3.75), (-9.3 + 0.7, -7.5 + 0.7), (9.3 - 0.7, 15.0 + 0.7)):
            if lv == 0 and y < -25:
                continue
            HIDES.append((x, y, LV[lv]))
    for (x, y, lv_z) in ((TA["x0"] + 1.0, TA["y0"] + 1.4, ROOF), ):
        HIDES.append((x, y, lv_z))
    for i, (x, y, z) in enumerate(HIDES):
        marker(f"Hide/HD_{i:02d}", (x, y, z + 0.02), (0, 1, 0))


STAIR_FRAMES = {}


# ============================================================== probes / rain edges
def probes_layout():
    refl = []
    for lv in range(4):
        z0 = LV[lv]
        zt = (LV[lv + 1] if lv < 3 else ROOF) - SLAB
        for (y0, y1) in ((-30, -15), (-15, 0), (0, 15), (15, 30)):
            refl.append({"pos": b2u(((0.0, (y0 + y1) / 2, z0 + 1.5))), "center": b2u((0, 0, (zt - z0) / 2 - 1.5 + 0.0)),
                         "size": [40.0, round(zt - z0 + 0.2, 3), float(y1 - y0)]})
    for T, tag in ((TA, "A"), (TB, "B")):
        cx, cy = (T["x0"] + T["x1"]) / 2, (T["y0"] + T["y1"]) / 2
        refl.append({"pos": b2u((cx, cy, 6.0)), "center": [0.0, 0.3, 0.0], "size": [abs(T["x1"] - T["x0"]), 13.0, abs(T["y1"] - T["y0"])]})
    lp = []
    for lv in range(4):
        z0 = LV[lv]
        for x in [-19.0, -15.5, -12.3, -9.0, -6.0, -2.1, 2.1, 6.0, 9.0, 12.3, 15.5, 19.0]:
            for y in [-29.2] + [-27.0 + 4.5 * i for i in range(13)] + [29.2]:
                if is_void(lv, x, y):
                    continue
                for dz in (0.35, 1.5, 2.45):
                    lp.append(b2u((x, y, z0 + dz)))
    for name in RAMPS:
        strip = RAMPS[name][0]
        for y in [-10.5 + 3.0 * i for i in range(8)]:
            for x in (strip[0] + 0.8, strip[1] - 0.8):
                z = ramp_z(name, y)
                for dz in (0.4, 1.6):
                    lp.append(b2u((x, y, z + dz)))
    for T in (TA, TB):
        for z in [0.4 + 0.75 * i for i in range(17)]:
            for fx, fy in ((0.25, 0.3), (0.75, 0.7)):
                lp.append(b2u((T["x0"] + (T["x1"] - T["x0"]) * fx, T["y0"] + (T["y1"] - T["y0"]) * fy, z)))
    # outside: a ring at street level and higher
    for x in range(-28, 29, 8):
        for y in (-38.0, 36.0):
            for z in (0.5, 4.0, 9.0):
                lp.append(b2u((x, y, z)))
    for y in range(-36, 37, 8):
        for x in (-26.0, 26.0):
            for z in (0.5, 4.0, 9.0):
                lp.append(b2u((x, y, z)))
    return refl, lp


# ============================================================== build
def build():
    global COL
    bpy.ops.wm.read_factory_settings(use_empty=True)
    BA.compute_sign_colors()
    BA.DEC = None
    BA.CONES = None
    BA.DETAIL = 1
    col = bpy.data.collections.new("CarPark")
    bpy.context.scene.collection.children.link(col)
    COL = nb("COL_Structure")
    leaks()
    for lv in range(4):
        build_floor(lv)
    slab_edges()
    fz_cab = {}
    for lv in range(4):
        beams(lv)
        columns(lv)
        perimeter(lv)
        void_barriers(lv)
        fixtures(lv)
        services(lv)
        fz_cab[lv] = cabinets(lv)
        litter(lv)
        aisle_markings(lv)
    for name in RAMPS:
        build_ramp(name)
    r0_walls()
    # ramp lamps (sodium on the ramp soffits / ramp-end beams)
    for name, (strip, lv, ys, ye) in RAMPS.items():
        for y in (-5.0, 5.0):
            x = (strip[0] + strip[1]) / 2
            z_ceiling = ramp_z(name, y) + 3.0 - 0.3 - 0.05 if name != "R2" else ROOF - SLAB
            if name == "R0":
                z_ceiling = ramp_z("R2", y) - 0.3 - 0.05 if strip == STRIP_A else 3 - SLAB
            Bc = nb(f"L{lv}_C")
            BA.bbox(Bc, x - 0.18, x + 0.18, y - 0.3, y + 0.3, z_ceiling - 0.14, z_ceiling, "cp_fixture", bev=0.015, skip=("+z",))
            BA.box(Bc, x - 0.14, x + 0.14, y - 0.26, y + 0.26, z_ceiling - 0.16, z_ceiling - 0.14, "cp_sodium", skip=("+z",))
            light("point", (x, y, z_ceiling - 0.4), (1.0, 0.56, 0.2), 2.2, 7.5, name=f"ramp_{name}_{y:.0f}")
    STAIR_FRAMES["A"] = stair_tower(TA, "x", "A")
    STAIR_FRAMES["B"] = stair_tower(TB, "y", "B")
    lift_core()
    under_ramp_storage()
    roof_and_facade()
    gen_bays()
    markings()
    place_cars()
    cars = build_cars()
    # leak drips: puddles marked via floor masks already; ceiling stains
    for (x, y, z, rr) in LEAKS:
        lv = LV.index(z)
        zc = (LV[lv + 1] if lv < 3 else ROOF) - SLAB
        C.ndecal(nb(f"Decals_L{lv}"), (x, y, zc), (0, 0, -1), (0, 1, 0), 1.6, 1.6, "tide", 0.7, off=0.006)
        C.ndecal(nb(f"Decals_L{lv}"), (x, y, zc), (0, 0, -1), (1, 0, 0), 0.9, 0.9, "rust_run", 0.5, off=0.007)
    surroundings()
    markers_all(fz_cab)
    masks_pass()
    objs = []
    for b in BUILDERS.values():
        ob = b.build(col)
        if ob:
            objs.append(ob)
    # cars go to their own collection / FBX
    ccol = bpy.data.collections.new("Cars")
    bpy.context.scene.collection.children.link(ccol)
    car_objs = []
    for (c, B0, B1, H) in cars:
        for Bx in (B0, B1, H):
            if Bx is None:
                continue
            ob = Bx.build(ccol)
            if ob:
                car_objs.append(ob)
    stats = {b.name: b.tris() for b in BUILDERS.values()}
    tris = sum(v for k, v in stats.items() if not k.startswith("COL_"))
    mats = sorted(set(m for b in BUILDERS.values() for m in b.mats))
    print(f"BUILD objects={len(objs)} tris={tris} (collision {stats.get('COL_Structure', 0)}) lights={len(LIGHTS)} "
          f"flicker={len(FLICKERS)} markers={len(MARKERS)} cars={len(CAR_LIST)} materials={len(mats)}")
    print("BUILD per-object tris:", json.dumps(dict(sorted(stats.items()))))
    print("BUILD materials:", " ".join(mats))
    return objs, car_objs, stats


def write_layout(stats):
    refl, lp = probes_layout()
    lights_out = []
    for i, l in enumerate(LIGHTS):
        d = {k: v for k, v in l.items() if k not in ("pos",)}
        d["pos"] = b2u(l["pos"])
        d["color"] = [round(c, 3) for c in l["color"]]
        d.setdefault("name", f"L_{i:03d}")
        lights_out.append(d)
    cars_out = []
    for c in CAR_LIST:
        info = c["info"]
        yaw_u = -math.degrees(c["yaw"])
        cars_out.append({
            "name": f"Car_{c['idx']:03d}", "mesh": f"CarMesh_{c['idx']:03d}", "kind": c["kind"], "covered": c["covered"],
            "level": c["lv"], "pos": b2u(c["pos"]), "yaw": round(yaw_u, 3),
            "alarm": b2u(info["alarm"]) if c["alarm"] else None,
            "boxes": [{"center": b2u(bc), "size": [round(bs[0], 3), round(bs[2], 3), round(bs[1], 3)]} for (bc, bs) in info["boxes"]],
            "length": info["L"], "width": info["W"], "tris": list(c["tris"]),
        })
    markers_out = [{"path": p, "pos": b2u(pos), "fwd": b2u(f)} for (p, pos, f) in MARKERS]
    edges = []
    for ax, c, lo, hi, depth in OPEN_EDGES:
        if ax == "x":
            a, b = (c, lo, 0), (c, hi, 0)
        else:
            a, b = (lo, c, 0), (hi, c, 0)
        edges.append({"a": b2u(a), "b": b2u(b), "inward": b2u((-math.copysign(1, c), 0, 0) if ax == "x" else (0, -math.copysign(1, c), 0)),
                      "depth": depth})
    layout = {
        "levels": LV, "roof": ROOF, "slab": SLAB, "clear": CLEAR, "footprint": [-XW, XW, -YL, YL],
        "markers": markers_out, "cars": cars_out, "lights": lights_out,
        "shutter": {"pos": b2u(SHUTTER["pos"]), "size": list(SHUTTER["size"]), "mesh": "Shutter"},
        "reflectionProbes": refl, "lightProbes": lp, "rainEdges": edges,
        "leaks": [b2u((x, y, (LV[LV.index(z) + 1] if z < 9 else ROOF) - SLAB)) + [LV.index(z)] for (x, y, z, rr) in LEAKS],
        "stats": stats, "seed": SEED,
    }
    os.makedirs(EXPORT, exist_ok=True)
    with open(os.path.join(EXPORT, "carpark_layout.json"), "w", encoding="utf-8") as f:
        json.dump(layout, f, indent=1)
    print("LAYOUT markers", len(markers_out), "lights", len(lights_out), "light probes", len(lp))


def export_fbx():
    os.makedirs(EXPORT, exist_ok=True)
    for colname, fname in (("CarPark", "CarPark.fbx"), ("Cars", "CarPark_Cars.fbx")):
        bpy.ops.object.select_all(action="DESELECT")
        for ob in bpy.data.collections[colname].objects:
            ob.select_set(True)
        bpy.ops.export_scene.fbx(filepath=os.path.join(EXPORT, fname), use_selection=True, object_types={"MESH", "EMPTY"},
                                 apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
                                 bake_space_transform=True, mesh_smooth_type="FACE", use_mesh_modifiers=True,
                                 path_mode="STRIP", embed_textures=False, add_leaf_bones=False, colors_type="SRGB")
        print("EXPORTED", fname)


# ============================================================== preview (Blender EEVEE, rough check only)
CAMS = {  # Blender position, look-at
    "deck": ((-12.3, -20.0, 7.65), (-6.0, 10.0, 6.8)),
    "ramp": ((-2.1, -16.0, 1.65), (-2.1, 5.0, 2.6)),
    "entrance": ((-12.0, -18.0, 1.7), (-10.0, -30.0, 1.2)),
    "edge": ((-15.0, -26.0, 10.65), (-30.0, -50.0, 6.0)),
    "stair": ((-11.0, 26.0, 7.6), (-11.0, 32.0, 8.5)),
    "aerial": ((45.0, -70.0, 40.0), (0.0, 0.0, 4.0)),
}


def preview(path, cam, res="960x540", samples=16):
    sc = bpy.context.scene
    if not getattr(preview, "setup", False):
        preview.setup = True
        for l in LIGHTS:
            ld = bpy.data.lights.new("pv", "POINT")
            ld.color = l["color"][:3]
            ld.energy = l["intensity"] * 25
            ld.shadow_soft_size = 0.3
            ob = bpy.data.objects.new("pv", ld); ob.location = l["pos"]; sc.collection.objects.link(ob)
        world = bpy.data.worlds.new("night"); sc.world = world; world.use_nodes = True
        bg = world.node_tree.nodes["Background"]; bg.inputs["Color"].default_value = (0.03, 0.03, 0.04, 1)
        cd = bpy.data.cameras.new("cam"); co = bpy.data.objects.new("cam", cd); sc.collection.objects.link(co); sc.camera = co
        sc.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE"
        sc.eevee.taa_render_samples = samples
        sc.view_settings.view_transform = "AgX"; sc.view_settings.look = "AgX - Medium High Contrast"
        w, h = (int(v) for v in res.split("x")); sc.render.resolution_x, sc.render.resolution_y = w, h
        for ob in bpy.data.objects:
            if ob.name.startswith(("COL_",)):
                ob.hide_render = True
        # cars at their places (preview only)
        for c in CAR_LIST:
            ob = bpy.data.objects.get(f"CarMesh_{c['idx']:03d}_LOD0")
            if ob:
                ob.location = c["pos"]; ob.rotation_euler = (0, 0, c["yaw"])
            for suf in ("_LOD1", "_Hazard"):
                o2 = bpy.data.objects.get(f"CarMesh_{c['idx']:03d}{suf}")
                if o2:
                    o2.hide_render = True
    pos, at = CAMS[cam]
    co = sc.camera; co.location = pos
    co.rotation_euler = (Vector(at) - Vector(pos)).to_track_quat("-Z", "Y").to_euler()
    co.data.angle = math.radians(70)
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)
    print("RENDERED", path)


def get_mat_cp(name, _orig=BA.get_mat):
    """Preview materials for CP_* (Blender only)."""
    if name in BA._mat_cache:
        return BA._mat_cache[name]
    files = {"CP_Palette": ("cp_palette_diff.png", "cp_palette_emis.png"), "CP_Atlas": ("cp_atlas_diff.png", "cp_atlas_emis.png"), "CP_Marks": ("cp_atlas_diff.png", None),
             "CP_Car": ("cp_car_diff.png", "cp_car_emis.png"), "CP_Decal": ("cp_decals_diff.png", None)}
    if name in files:
        m = bpy.data.materials.new(name); m.use_nodes = True
        nt = m.node_tree; bsdf = nt.nodes["Principled BSDF"]
        d, e = files[name]
        n = nt.nodes.new("ShaderNodeTexImage"); n.image = bpy.data.images.load(os.path.join(C.GEN, d), check_existing=True)
        if name == "CP_Palette":
            n.interpolation = "Closest"
        nt.links.new(n.outputs["Color"], bsdf.inputs["Base Color"])
        if e:
            n2 = nt.nodes.new("ShaderNodeTexImage"); n2.image = bpy.data.images.load(os.path.join(C.GEN, e), check_existing=True)
            if name == "CP_Palette":
                n2.interpolation = "Closest"
            nt.links.new(n2.outputs["Color"], bsdf.inputs["Emission Color"])
            bsdf.inputs["Emission Strength"].default_value = 6.0 if name == "CP_Palette" else 2.0
        bsdf.inputs["Roughness"].default_value = 0.5
        BA._mat_cache[name] = m
        return m
    if name == "CP_Mesh":
        m = bpy.data.materials.new(name); m.use_nodes = True
        bsdf = m.node_tree.nodes["Principled BSDF"]; bsdf.inputs["Base Color"].default_value = (0.5, 0.52, 0.52, 1); bsdf.inputs["Alpha"].default_value = 0.3
        BA._mat_cache[name] = m
        return m
    return _orig(name)


if __name__ == "__main__":
    import time
    BA.get_mat = get_mat_cp
    t0 = time.time()
    objs, car_objs, stats = build()
    print(f"build took {time.time() - t0:.1f} s")
    write_layout(stats)
    if "--export" in argv:
        export_fbx()
    if arg("--render"):
        for c in arg("--cam", "deck").split(","):
            p = os.path.join(ROOT, arg("--render").replace("{cam}", c))
            os.makedirs(os.path.dirname(p), exist_ok=True)
            preview(p, c, arg("--res", "960x540"), int(arg("--samples", 16)))
