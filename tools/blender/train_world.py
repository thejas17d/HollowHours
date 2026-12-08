"""Hollow Hours - Last Train: scrolling world kit (owner: train).

Builds the 50 m scenery pieces the train runs through (it never moves; WorldScroller moves these):
  W_Viaduct_A/B/C  elevated double track through a rainy night district (buildings reuse build_alley.building)
  W_Station        non-stop run through a lit side-platform station (canopy light strobe)
  W_Ramp, W_Cut    viaduct -> embankment -> cutting
  W_PortalIn, W_Tunnel_A/B, W_PortalOut   long box tunnel with wall lamps (light streaks)
  W_Yard_A/B       freight yard on the approach (sidings, wagons, floodlight masts)
  W_Terminus       freight spur ends in a lit buffer stop at the piece's +Y end (y = 50)
  W_End            beyond the buffer stop

Coordinates: Blender X across (+X = right when facing the direction of travel), Y along the piece 0..50 (+Y toward
the terminus = Unity +Z), Z up (Unity Y). Unity floor of the train = 0, rail top = -1.15, our track x = 0, the other
track x = +3.8. Unity (x, y, z) = Blender (x, z, y).
Materials: M_* = visuals' WetLit materials (buildings, street), TRW_* = train world materials (HollowHours/TrainLit:
lit by the train headlight and by passing lamps), TRW_Atlas = train atlas (swatches / lamps / signs, emissive).

Run (through tools/with_lock.py):
  blender -b --python tools/blender/train_world.py -- [--export] [--render art/renders/train/bw_{cam}.png --cam via,tunnel]
Writes art/export/train/TrainWorld.fbx + world_kit.json (emitters per piece, Unity coords).
"""
import bpy, math, random, json, os, sys
from mathutils import Vector, Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import build_alley as BA

ROOT = os.path.dirname(os.path.dirname(HERE))
GEN_T = os.path.join(ROOT, "art", "generated", "train")
EXPORT = os.path.join(ROOT, "art", "export", "train")
argv = BA.argv
arg = BA.arg
TATLAS = json.load(open(os.path.join(GEN_T, "train_atlas.json"), encoding="utf-8"))

L = 50.0
RAIL = -1.15
DECK = -1.75            # top of the viaduct deck / formation level
STREET = -10.3          # city street level under the viaduct
OTHER = 3.8             # other track centre
GAUGE_H = 0.5335        # half gauge (1067 mm) + half rail head
CW = 3.95               # contact wire height (Unity y)

# ---- material registry for previews (Unity gets its own materials by name)
BA.MATDEF.setdefault("TRW_Concrete", dict(BA.MATDEF["M_concrete"], tile=3.0))
BA.MATDEF.setdefault("TRW_Tunnel", dict(BA.MATDEF["M_concrete"], tile=3.0, tint=[0.55, 0.56, 0.58]))
BA.MATDEF.setdefault("TRW_Ballast", {"color": [0.16, 0.15, 0.14], "tile": 2.0, "rough": 0.9})

EMIT = []               # emitters of the piece being built: (blender pos, range, rgb*intensity)


def emitter(p, rng, col, k):
    EMIT.append((tuple(p), rng, (col[0] * k, col[1] * k, col[2] * k)))


def sw(key):
    r = TATLAS["sw_" + key]["rect"]
    return ((r[0] + r[2]) / 2, (r[1] + r[3]) / 2)


NOPOW = (0.4, 0.35, 0.3, 0.0)   # vertex colour for TRW_Atlas faces (alpha 0: never follows interior power)


def F(B, pts, mat, n, uvs=None, col=None):
    """Face oriented by the outward normal hint n (Newell normal)."""
    pts = [Vector(p) for p in pts]
    g = Vector((0, 0, 0))
    for i in range(len(pts)):
        a, b = pts[i], pts[(i + 1) % len(pts)]
        g += Vector(((a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y)))
    if g.dot(Vector(n)) < 0:
        pts = pts[::-1]
        if uvs is not None:
            uvs = list(uvs)[::-1]
    B.face([tuple(p) for p in pts], mat, uvs, col)


def A(B, pts, key, n=None):
    """Face in a train-atlas swatch colour (oriented by n if given)."""
    if n is None:
        B.face(pts, "TRW_Atlas", [sw(key)] * len(pts), NOPOW)
    else:
        F(B, pts, "TRW_Atlas", n, [sw(key)] * len(pts), NOPOW)


def A_rect(B, pts, key, n):
    """Planar face facing n, mapped onto an atlas image so it reads upright from the front."""
    r = TATLAS[key]["rect"]
    n = Vector(n).normalized()
    up = Vector((0, 0, 1)) if abs(n.z) < 0.9 else Vector((0, 1, 0))
    right = (-n).cross(up).normalized()
    up = n.cross(right).normalized() if abs(n.z) < 0.9 else up
    up = right.cross(-n).normalized()
    hs = [Vector(p).dot(right) for p in pts]; vs = [Vector(p).dot(up) for p in pts]
    h0, h1, v0, v1 = min(hs), max(hs), min(vs), max(vs)
    uvs = [(r[0] + (h - h0) / max(1e-6, h1 - h0) * (r[2] - r[0]), r[1] + (v - v0) / max(1e-6, v1 - v0) * (r[3] - r[1])) for h, v in zip(hs, vs)]
    F(B, pts, "TRW_Atlas", n, uvs, NOPOW)


def abox(B, x0, x1, y0, y1, z0, z1, key, skip=()):
    v = BA.corners((min(x0, x1), min(y0, y1), min(z0, z1)), (max(x0, x1), max(y0, y1), max(z0, z1)))
    for fk, ids in BA.FACE_KEYS.items():
        if fk in skip:
            continue
        A(B, [v[i] for i in ids], key)


def acyl(B, a, b, r, key, segs=8, caps=False):
    """Cylinder between two points in a swatch colour."""
    a, b = Vector(a), Vector(b)
    d = (b - a).normalized()
    u = d.cross(Vector((0, 0, 1))) if abs(d.z) < 0.9 else d.cross(Vector((1, 0, 0)))
    u.normalize(); w = d.cross(u)
    ring = [u * math.cos(2 * math.pi * i / segs) + w * math.sin(2 * math.pi * i / segs) for i in range(segs)]
    for i in range(segs):
        j = (i + 1) % segs
        A(B, [a + ring[i] * r, a + ring[j] * r, b + ring[j] * r, b + ring[i] * r], key)
    if caps:
        A(B, [b + ring[i] * r for i in range(segs)], key)
        A(B, [a + ring[i] * r for i in reversed(range(segs))], key)


def wire(B, a, b, r=0.008, key="black"):
    acyl(B, a, b, r, key, segs=3)


# ============================================================== track
def track(B, x, y0=0.0, y1=L, base=DECK, sleepers=True, ballast_w=3.0):
    """Ballast bed + sleepers + rails for one track centred on x (Blender coords)."""
    zt = -1.42
    hw = ballast_w / 2
    # ballast: top + sloping shoulders (TRW_Ballast)
    F(B, [(x - hw + 0.35, y0, zt), (x + hw - 0.35, y0, zt), (x + hw - 0.35, y1, zt), (x - hw + 0.35, y1, zt)], "TRW_Ballast", (0, 0, 1))
    F(B, [(x - hw, y0, base), (x - hw + 0.35, y0, zt), (x - hw + 0.35, y1, zt), (x - hw, y1, base)], "TRW_Ballast", (-1, 0, 1))
    F(B, [(x + hw - 0.35, y0, zt), (x + hw, y0, base), (x + hw, y1, base), (x + hw - 0.35, y1, zt)], "TRW_Ballast", (1, 0, 1))
    if sleepers:
        n = int(round((y1 - y0) / 0.6))
        for i in range(n):
            yc = y0 + (i + 0.5) * (y1 - y0) / n
            abox(B, x - 1.0, x + 1.0, yc - 0.12, yc + 0.12, zt - 0.02, -1.315, "concrete_dark", skip=("-z",))
    for s in (-1, 1):
        rx = x + s * GAUGE_H
        # head (top + both sides), web, foot top
        abox(B, rx - 0.032, rx + 0.032, y0, y1, -1.195, RAIL, "rail_head", skip=("-z", "-y", "+y"))
        abox(B, rx - 0.009, rx + 0.009, y0, y1, -1.30, -1.195, "rail_side", skip=("-z", "+z", "-y", "+y"))
        abox(B, rx - 0.065, rx + 0.065, y0, y1, -1.315, -1.30, "rail_side", skip=("-z", "-y", "+y"))


def catenary_portal(B, y, xl, xr, zb, tracks=(0.0, OTHER)):
    """Portal frame across both tracks at y with cantilevers, registration arms and insulators."""
    top = 5.75
    for x in (xl, xr):
        abox(B, x - 0.16, x + 0.16, y - 0.16, y + 0.16, zb, top, "steel_dark", skip=("-z",))
        abox(B, x - 0.25, x + 0.25, y - 0.25, y + 0.25, zb, zb + 0.35, "concrete_dark", skip=("-z",))
    # lattice crossbeam: two chords + diagonals
    for z in (top - 0.45, top - 0.05):
        abox(B, xl, xr, y - 0.07, y + 0.07, z - 0.06, z + 0.06, "steel_dark")
    n = int((xr - xl) / 0.8)
    for i in range(n):
        xa = xl + (xr - xl) * i / n; xb = xl + (xr - xl) * (i + 1) / n
        wire(B, (xa, y, top - 0.45), (xb, y, top - 0.05), 0.025, "steel_dark")
    for tx in tracks:
        hang = (tx, y, top - 0.45)
        acyl(B, (tx, y, top - 0.45), (tx, y, CW + 1.1), 0.04, "steel_dark", segs=6)             # drop post
        acyl(B, (tx, y, CW + 1.05), (tx, y, CW + 0.8), 0.07, "plastic_dark", segs=8, caps=True)  # insulator
        stagger = 0.2 if int(y) % 100 == 0 else -0.2
        wire(B, (tx, y, CW + 0.8), (tx + stagger, y + 0.0, CW + 0.05), 0.02, "steel")         # registration arm
        acyl(B, (tx - 0.3, y, CW + 1.1), (tx + 0.3, y, CW + 1.1), 0.03, "steel_dark", segs=5)


def wires(B, tx, y0=0.0, y1=L):
    """Messenger + contact wire with droppers every 5 m (zigzag ±0.2 m between portals)."""
    s0 = 0.2 if int(y0) % 100 == 0 else -0.2
    for k in range(10):
        ya = y0 + (y1 - y0) * k / 10; yb = y0 + (y1 - y0) * (k + 1) / 10
        xa = tx + s0 * (1 - 2 * k / 10); xb = tx + s0 * (1 - 2 * (k + 1) / 10)
        wire(B, (xa, ya, CW), (xb, yb, CW), 0.008, "steel_dark")
        sag = lambda t: CW + 1.05 - 0.55 * (1 - (2 * t - 1) ** 2)
        wire(B, (tx, ya, sag(k / 10)), (tx, yb, sag((k + 1) / 10)), 0.007, "black")
        if 0 < k:
            wire(B, (xa, ya, CW), (tx, ya, sag(k / 10)), 0.003, "steel")


def signal_mast(B, x, y, aspect="green", side=-1, z0=DECK):
    """Colour-light signal facing the approaching train (-Y)."""
    abox(B, x - 0.08, x + 0.08, y - 0.08, y + 0.08, z0, z0 + 4.0, "steel_dark", skip=("-z",))
    hx = x - side * 0.35
    abox(B, hx - 0.28, hx + 0.28, y - 0.12, y + 0.12, z0 + 3.0, z0 + 4.6, "black")
    abox(B, x, hx, y - 0.05, y + 0.05, z0 + 3.8, z0 + 3.9, "steel_dark")
    for i, c in enumerate(("red", "yellow", "green")):
        zc = z0 + 4.3 - i * 0.4
        on = (c == aspect)
        key = ("lamp_" + c) if on else "black"
        pts = [(hx - 0.11, y - 0.125, zc - 0.11), (hx + 0.11, y - 0.125, zc - 0.11), (hx + 0.11, y - 0.125, zc + 0.11), (hx - 0.11, y - 0.125, zc + 0.11)]
        A(B, pts, key, (0, -1, 0))
        # hood
        abox(B, hx - 0.14, hx + 0.14, y - 0.32, y - 0.12, zc + 0.12, zc + 0.14, "black")
        if on:
            col = {"red": (1, 0.08, 0.05), "yellow": (1, 0.6, 0.1), "green": (0.1, 1, 0.55)}[c]
            emitter((hx, y - 0.4, zc), 9, col, 5)


def street_lamp(B, C, x, y, z0, arm_dir, warm=False):
    BA.cylinder(B, x, y, z0, z0 + 6.6, 0.09, 0.07, "M_pole", segs=8)
    hx = x + arm_dir * 1.4
    BA.tube(B, [(x, y, z0 + 6.4), (x + arm_dir * 0.7, y, z0 + 6.75), (hx, y, z0 + 6.7)], 0.04, "M_pole", sides=5)
    BA.box(B, hx - 0.3, hx + 0.3, y - 0.14, y + 0.14, z0 + 6.55, z0 + 6.7, "M_steel_dark")
    BA.box(B, hx - 0.26, hx + 0.26, y - 0.1, y + 0.1, z0 + 6.53, z0 + 6.55, "M_lamp_warm" if warm else "M_lamp_cool")
    col = (1.0, 0.62, 0.32) if warm else (0.8, 0.9, 1.0)
    emitter((hx, y, z0 + 6.4), 16, col, 30)
    if C is not None:
        BA.CONES = C
        BA.light_cone((hx, y, z0 + 6.5), 6.3, 2.2, 2.2, col, k=0.12)


# ============================================================== city (both sides of the viaduct)
LOD1 = [None]   # Builder receiving the cheap stand-in of every lot (Unity LODGroup LOD1)


def lod1_lot(fr, u0, u1, top, depth):
    """One box per building lot: lit-window skyline texture on the street face, concrete roof."""
    B = LOD1[0]
    if B is None:
        return
    a, b = fr.p(u0, 0, 0), fr.p(u1, top, -depth)
    x0, x1 = sorted((a.x, b.x)); y0, y1 = sorted((a.y, b.y))
    BA.box(B, x0, x1, y0, y1, a.z, b.z, "M_skyline", skip=("-z",), faces={"+z": ("M_concrete", None)})


def city_side(B, side, seed, y0=0.0, y1=L, x_face=None, z0=STREET, floors=(3, 9), far=True, gap=None):
    r = random.Random(seed)
    xf = x_face if x_face is not None else (-12.0 if side < 0 else 15.8)
    fr = BA.Frame(Vector((xf, 0, z0)), Vector((0, 1, 0)), Vector((-side, 0, 0)))
    u = y0
    while u < y1 - 2.5:
        w = r.uniform(7.0, 12.0)
        if y1 - (u + w) < 5.0:
            w = y1 - u
        if gap and gap[0] - 0.5 < u + w / 2 < gap[1] + 0.5:
            u += w
            continue
        fl = r.randint(*floors)
        n0 = len(BA.LIGHTS)
        dep = r.uniform(8, 12)
        roof, _ = BA.building(B, fr, u, u + w, floors=fl, seed=seed * 31 + int(u * 7), far=far, depth=dep)
        lod1_lot(fr, u, u + w, roof, dep)
        for l in BA.LIGHTS[n0:]:   # shop lamps/signs: the brightest become passing lights
            if l["power"] >= 12:
                emitter(l["pos"], min(18, l["range"] * 2.5), l["color"], min(40, l["power"] * 0.5))
        top = BA.GF_H + BA.UF_H * (fl - 1)
        # rooftop neon / billboard facing the track on some buildings
        if r.random() < 0.28 and w > 6:
            key = r.choice(["billboard_0", "billboard_1", "billboard_2"])
            bw = min(w - 1.0, 7.0); bh = bw / 2
            uc = u + w / 2
            p = lambda uu, vv: fr.p(uu, top + 0.8 + vv, -1.0)
            pts = [p(uc - bw / 2, 0), p(uc + bw / 2, 0), p(uc + bw / 2, bh), p(uc - bw / 2, bh)]
            A_rect(B, pts, key, fr.n)
            if LOD1[0] is not None:
                A_rect(LOD1[0], pts, key, fr.n)
            for uu in (uc - bw / 2 + 0.4, uc + bw / 2 - 0.4):
                BA.box(B, *sorted((fr.p(uu - 0.08, 0, -1.2).x, fr.p(uu + 0.08, 0, -1.4).x)), uu - 0.08, uu + 0.08, z0 + top, z0 + top + 0.8 + bh * 0.5, "M_steel_dark")
            emitter(fr.p(uc, top + 0.8 + bh / 2, 2.0), 30, (0.9, 0.8, 1.0), 35)
        u += w


def skyline(B, side, seed, n=3):
    r = random.Random(seed)
    for k in range(n):
        cy = (k + r.uniform(0.2, 0.8)) * L / n
        x = side * r.uniform(48, 95)
        w = r.uniform(12, 26); h = r.uniform(18, 75)
        BA.box(B, x - w / 2, x + w / 2, cy - w / 2, cy + w / 2, STREET, STREET + h, "M_skyline", skip=("-z",))
        if r.random() < 0.4:   # aircraft warning lamp
            abox(B, x - 0.3, x + 0.3, cy - 0.3, cy + 0.3, STREET + h, STREET + h + 0.5, "lamp_red", skip=("-z",))


def street(B, C, seed, crossing=None):
    """Street level under/alongside the viaduct: asphalt, sidewalks, lamps."""
    r = random.Random(seed)
    BA.CTX["ground"] = False
    xa, xb = -12.0, 15.8
    BA.box(B, xa, xb, 0, L, STREET - 0.2, STREET, "M_asphalt", skip=("-z", "-x", "+x", "-y", "+y"))
    for x0, x1 in ((xa, xa + 2.2), (xb - 2.2, xb)):
        BA.box(B, x0, x1, 0, L, STREET, STREET + 0.15, "M_pavers", skip=("-z", "-y", "+y"))
    for k, y in enumerate((6.0, 31.0)):
        street_lamp(B, C, xa + 2.0, y + r.uniform(-2, 2), STREET + 0.15, 1, warm=(k == 0))
        street_lamp(B, C, xb - 2.0, y + 12.5 + r.uniform(-2, 2), STREET + 0.15, -1, warm=(k == 1))
    if crossing:
        ya, yb = crossing
        BA.box(B, -60, xa, ya, yb, STREET - 0.2, STREET, "M_asphalt", skip=("-z", "-y", "+y", "-x"))
        BA.box(B, xb, 60, ya, yb, STREET - 0.2, STREET, "M_asphalt", skip=("-z", "-y", "+y", "+x"))
        # zebra crossing + traffic lights
        for i in range(8):
            yy = ya + 1.0 + i * 0.9
            BA.box(B, xb + 1.0, xb + 4.0, yy, yy + 0.45, STREET, STREET + 0.01, "M_paint_white", skip=("-z",))
        for (x, yy, c) in ((xa - 0.8, ya - 0.5, (1, 0.1, 0.05)), (xb + 0.8, yb + 0.5, (0.1, 1, 0.6))):
            BA.cylinder(B, x, yy, STREET, STREET + 4.2, 0.07, 0.07, "M_pole", segs=8)
            abox(B, x - 0.2, x + 0.2, yy - 0.5, yy + 0.5, STREET + 4.2, STREET + 4.55, "black")
            abox(B, x - 0.21, x + 0.21, yy + (0.25 if c[0] > 0.5 else -0.25) - 0.13, yy + (0.25 if c[0] > 0.5 else -0.25) + 0.13,
                 STREET + 4.25, STREET + 4.5, "lamp_red" if c[0] > 0.5 else "lamp_green")
            emitter((x, yy, STREET + 4.4), 12, c, 12)
        # a few parked / waiting cars: dark bodies + lit tail/head lamps
        for k in range(r.randint(2, 4)):
            cx = r.choice([-1, 1]) * r.uniform(20, 45); cy = r.uniform(ya + 1.2, yb - 1.2)
            BA.bbox(B, cx - 2.2, cx + 2.2, cy - 0.85, cy + 0.85, STREET + 0.25, STREET + 1.0, r.choice(["M_metal_painted", "M_black", "M_alu"]), bev=0.08)
            BA.bbox(B, cx - 1.2, cx + 1.0, cy - 0.78, cy + 0.78, STREET + 1.0, STREET + 1.45, "M_glass", bev=0.08)
            for s in (-1, 1):
                abox(B, cx + 2.2, cx + 2.24, cy + s * 0.65 - 0.12, cy + s * 0.65 + 0.12, STREET + 0.7, STREET + 0.82, "lamp_head")
                abox(B, cx - 2.24, cx - 2.2, cy + s * 0.65 - 0.12, cy + s * 0.65 + 0.12, STREET + 0.7, STREET + 0.82, "lamp_tail")


# ============================================================== viaduct structure
def viaduct_deck(B, piers=True):
    xl, xr = -2.45, OTHER + 2.45
    # deck slab: top surface between ballast beds, outer girders, underside
    F(B, [(xl, 0, DECK), (xr, 0, DECK), (xr, L, DECK), (xl, L, DECK)], "TRW_Concrete", (0, 0, 1))
    for x0, x1, s in ((xl - 0.2, xl, -1), (xr, xr + 0.2, 1)):
        BA.box(B, x0, x1, 0, L, -3.2, -0.2, "TRW_Concrete", skip=("-y", "+y"))           # parapet + girder face
    F(B, [(xl - 0.2, 0, -3.2), (xr + 0.2, 0, -3.2), (xr + 0.2, L, -3.2), (xl - 0.2, L, -3.2)], "TRW_Concrete", (0, 0, -1))
    # cable troughs inside the parapets
    for x0, x1 in ((xl, xl + 0.45), (xr - 0.45, xr)):
        BA.box(B, x0, x1, 0, L, DECK, DECK + 0.3, "TRW_Concrete", skip=("-z", "-y", "+y"))
    # parapet coping lip
    for x0, x1 in ((xl - 0.28, xl + 0.05), (xr - 0.05, xr + 0.28)):
        BA.box(B, x0, x1, 0, L, -0.2, -0.12, "TRW_Concrete", skip=("-y", "+y"))
    if piers:
        for y in (12.5, 37.5):
            BA.box(B, 0.4, 3.4, y - 0.8, y + 0.8, STREET, -3.2, "TRW_Concrete", skip=("-z", "+z"))
            BA.box(B, xl - 0.2, xr + 0.2, y - 1.0, y + 1.0, -4.4, -3.2, "TRW_Concrete", skip=("+z",))
    track(B, 0.0); track(B, OTHER)
    catenary_portal(B, 0.0, xl - 0.55, xr + 0.55, -0.2)
    wires(B, 0.0); wires(B, OTHER)


def piece_viaduct(variant):
    B = BA.Builder(f"W_Viaduct_{variant}_Track")
    C = BA.Builder(f"W_Viaduct_{variant}_City")
    K = BA.Builder(f"W_Viaduct_{variant}_Cones", linear_cols=True)
    LOD1[0] = BA.Builder(f"W_Viaduct_{variant}_CityLOD1")
    seed = {"A": 11, "B": 23, "C": 37}[variant]
    viaduct_deck(B)
    crossing = (15.0, 35.0) if variant == "B" else None
    street(C, K, seed, crossing)
    city_side(C, -1, seed, gap=crossing, floors=(3, 8))
    city_side(C, 1, seed + 1, gap=crossing, floors=(4, 10) if variant == "C" else (3, 8))
    skyline(B, -1, seed + 2); skyline(B, 1, seed + 3)
    if variant == "B":
        signal_mast(B, -2.2, 46.0, "green", side=-1, z0=-0.2)
    if variant == "C":
        # km post on the parapet
        A_rect(B, [(-2.44, 22.0, -0.12), (-2.44, 22.5, -0.12), (-2.44, 22.5, 0.38), (-2.44, 22.0, 0.38)], "km_1", (1, 0, 0))
    return [B, C, K, LOD1[0]], True


def piece_station():
    B = BA.Builder("W_Station_Track"); C = BA.Builder("W_Station_City"); K = BA.Builder("W_Station_Cones", linear_cols=True)
    LOD1[0] = BA.Builder("W_Station_CityLOD1")
    viaduct_deck(B)
    zt = -0.08   # platform top (just under the car floor)
    for sx, x0, x1 in ((-1, -5.6, -1.62), (1, OTHER + 1.62, OTHER + 5.6)):
        BA.box(B, x0, x1, 0, L, DECK, zt, "TRW_Concrete", skip=("-y", "+y", "-z"))
        edge = x1 if sx < 0 else x0
        # yellow tactile strip + white edge line
        e0 = edge - 1.0 if sx < 0 else edge + 0.7
        A(B, [(e0, 0, zt + 0.004), (e0 + 0.3, 0, zt + 0.004), (e0 + 0.3, L, zt + 0.004), (e0, L, zt + 0.004)], "yellow_floor", (0, 0, 1))
        # canopy: columns every 10 m, roof slab, light strips every 5 m
        cx = (x0 + x1) / 2 + sx * 0.6
        for k in range(5):
            yc = 5 + k * 10
            abox(B, cx - 0.12, cx + 0.12, yc - 0.12, yc + 0.12, zt, 3.3, "steel_dark", skip=("-z",))
        BA.box(B, x0 - 0.3, x1 + 0.3, 0, L, 3.3, 3.55, "M_alu", skip=("-y", "+y"))
        for k in range(10):
            yc = 2.5 + k * 5
            for lx in ((x1 - 1.2, x0 + 1.5) if sx < 0 else (x0 + 1.2, x1 - 1.5)):
                abox(B, lx - 0.07, lx + 0.07, yc - 0.65, yc + 0.65, 3.18, 3.3, "lamp_cool", skip=("+z",))
                emitter((lx, yc, 3.1), 9, (0.85, 0.93, 1.0), 9)
        # name boards facing the track (霧坂 / Kirizaka) every 25 m, benches, vending machine
        for yb in (12.0, 37.0):
            bx = edge - 1.6 if sx < 0 else edge + 1.6
            pts = [(bx, yb - 1.2, 2.25), (bx, yb + 1.2, 2.25), (bx, yb + 1.2, 3.05), (bx, yb - 1.2, 3.05)]
            A_rect(B, pts, "station_board", (-sx, 0, 0))
            abox(B, bx - 0.03, bx + 0.03, yb - 1.25, yb + 1.25, 2.2, 2.25, "steel_dark")
            abox(B, bx - 0.03, bx + 0.03, yb - 1.25, yb + 1.25, 3.05, 3.1, "steel_dark")
        for yb in (6.0, 21.0, 44.0):
            bx = edge - 2.4 if sx < 0 else edge + 2.4
            abox(B, bx - 0.25, bx + 0.25, yb - 0.9, yb + 0.9, zt + 0.38, zt + 0.44, "plastic_white", skip=("-z",))
            abox(B, bx - 0.04 * sx - 0.03, bx - 0.04 * sx + 0.03, yb - 0.9, yb + 0.9, zt + 0.44, zt + 0.85, "plastic_white")
        vx = x0 + 0.1 if sx < 0 else x1 - 0.85
        abox(B, vx, vx + 0.75, 28.0, 29.0, zt, zt + 1.83, "white")
        face_x = vx + 0.75 if sx < 0 else vx
        A(B, [(face_x + 0.005 * -sx, 28.05, zt + 0.7), (face_x + 0.005 * -sx, 28.95, zt + 0.7), (face_x + 0.005 * -sx, 28.95, zt + 1.7), (face_x + 0.005 * -sx, 28.05, zt + 1.7)], "lamp_cool", (-sx, 0, 0))
        emitter((face_x + (0.6 if sx < 0 else -0.6), 28.5, zt + 1.2), 5, (0.85, 0.93, 1.0), 4)
        # back wall of the platform
        wx = x0 if sx < 0 else x1
        BA.box(B, wx - 0.15, wx + 0.15, 0, L, zt, 1.4, "TRW_Concrete", skip=("-y", "+y", "-z"))
    street(C, K, 41)
    city_side(C, -1, 41, x_face=-13.0, floors=(4, 9))
    city_side(C, 1, 42, x_face=16.8, floors=(4, 9))
    skyline(B, -1, 43); skyline(B, 1, 44)
    return [B, C, K, LOD1[0]], True


def piece_ramp():
    """Viaduct -> embankment: solid retaining walls from the street, city continues."""
    B = BA.Builder("W_Ramp_Track"); C = BA.Builder("W_Ramp_City"); K = BA.Builder("W_Ramp_Cones", linear_cols=True)
    LOD1[0] = BA.Builder("W_Ramp_CityLOD1")
    viaduct_deck(B, piers=False)
    for x0, x1 in ((-2.85, -2.45), (OTHER + 2.45, OTHER + 2.85)):
        BA.box(B, x0, x1, 0, L, STREET, -3.2, "TRW_Concrete", skip=("-y", "+y", "-z", "+z"))
    street(C, K, 51)
    city_side(C, -1, 51, floors=(2, 5)); city_side(C, 1, 52, floors=(2, 5))
    skyline(B, -1, 53); skyline(B, 1, 54)
    return [B, C, K, LOD1[0]], True


def cut_walls(B, y0, y1, h0, h1, xl=-3.4, xr=OTHER + 3.2):
    """Retaining walls of a cutting, height above formation varying h0 -> h1 along y."""
    n = 5
    for i in range(n):
        ya = y0 + (y1 - y0) * i / n; yb = y0 + (y1 - y0) * (i + 1) / n
        ha = DECK + h0 + (h1 - h0) * i / n; hb = DECK + h0 + (h1 - h0) * (i + 1) / n
        F(B, [(xl, ya, DECK), (xl, yb, DECK), (xl, yb, hb), (xl, ya, ha)], "TRW_Concrete", (1, 0, 0))
        F(B, [(xr, yb, DECK), (xr, ya, DECK), (xr, ya, ha), (xr, yb, hb)], "TRW_Concrete", (-1, 0, 0))
        # ground above the walls
        F(B, [(xl - 30, ya, ha), (xl, ya, ha), (xl, yb, hb), (xl - 30, yb, hb)], "TRW_Ballast", (0, 0, 1))
        F(B, [(xr, ya, ha), (xr + 30, ya, ha), (xr + 30, yb, hb), (xr, yb, hb)], "TRW_Ballast", (0, 0, 1))
        # fence posts on top
        for x, s in ((xl - 0.3, -1), (xr + 0.3, 1)):
            abox(B, x - 0.04, x + 0.04, ya - 0.04, ya + 0.04, ha, ha + 1.8, "steel", skip=("-z",))
            F(B, [(x, ya, ha + 0.1), (x, yb, hb + 0.1), (x, yb, hb + 1.8), (x, ya, ha + 1.8)], "M_net", (-s, 0, 0))
    F(B, [(xl, y0, DECK), (xr, y0, DECK), (xr, y1, DECK), (xl, y1, DECK)], "TRW_Concrete", (0, 0, 1))


def piece_cut():
    B = BA.Builder("W_Cut_Track"); C = BA.Builder("W_Cut_City"); K = BA.Builder("W_Cut_Cones", linear_cols=True)
    LOD1[0] = BA.Builder("W_Cut_CityLOD1")
    cut_walls(B, 0, L, 5.5, 5.5)
    track(B, 0.0); track(B, OTHER)
    catenary_portal(B, 0.0, -2.9, OTHER + 2.7, DECK)
    wires(B, 0.0); wires(B, OTHER)
    # houses beyond the walls (seen above the fence) + a lamp on the left
    gz = DECK + 5.5
    city_side(C, -1, 61, x_face=-9.0, z0=gz, floors=(2, 3), far=True)
    city_side(C, 1, 62, x_face=OTHER + 9.0, z0=gz, floors=(2, 4), far=True)
    street_lamp(C, K, -4.6, 24.0, gz, 1, warm=True)
    return [B, C, K, LOD1[0]], True


TUN_L, TUN_R, TUN_TOP = -2.45, OTHER + 2.4, 4.75


def tunnel_box(B, y0, y1, lamps=True, emergency=False):
    # walls, roof, centre columns, cable troughs, lamps on the left wall (seen through the left windows)
    F(B, [(TUN_L, y0, DECK), (TUN_L, y1, DECK), (TUN_L, y1, TUN_TOP), (TUN_L, y0, TUN_TOP)], "TRW_Tunnel", (1, 0, 0))
    F(B, [(TUN_R, y1, DECK), (TUN_R, y0, DECK), (TUN_R, y0, TUN_TOP), (TUN_R, y1, TUN_TOP)], "TRW_Tunnel", (-1, 0, 0))
    F(B, [(TUN_L, y0, TUN_TOP), (TUN_L, y1, TUN_TOP), (TUN_R, y1, TUN_TOP), (TUN_R, y0, TUN_TOP)], "TRW_Tunnel", (0, 0, -1))
    F(B, [(TUN_L, y0, DECK), (TUN_R, y0, DECK), (TUN_R, y1, DECK), (TUN_L, y1, DECK)], "TRW_Tunnel", (0, 0, 1))
    for x0, x1 in ((TUN_L, TUN_L + 0.5), (TUN_R - 0.5, TUN_R)):
        BA.box(B, x0, x1, y0, y1, DECK, DECK + 0.45, "TRW_Tunnel", skip=("-z", "-y", "+y"))
    k = int(y0 / 5 + 0.999)
    while k * 5 < y1:
        yc = k * 5.0
        BA.box(B, 1.65, 2.15, yc - 0.25, yc + 0.25, DECK, TUN_TOP, "TRW_Tunnel", skip=("-z", "+z"))
        k += 1
    # cable brackets / pipe along the right wall
    BA.tube(B, [(TUN_R - 0.12, y0, 2.6), (TUN_R - 0.12, y1, 2.6)], 0.06, "M_pvc_grey", sides=6)
    BA.tube(B, [(TUN_L + 0.1, y0, 3.4), (TUN_L + 0.1, y1, 3.4)], 0.04, "M_steel_dark", sides=5)
    if lamps:
        for yc in (6.25, 18.75, 31.25, 43.75):
            if y0 <= yc < y1:
                abox(B, TUN_L, TUN_L + 0.14, yc - 0.65, yc + 0.65, 1.55, 1.72, "steel", skip=("-x",))
                A(B, [(TUN_L + 0.141, yc - 0.6, 1.57), (TUN_L + 0.141, yc + 0.6, 1.57), (TUN_L + 0.141, yc + 0.6, 1.70), (TUN_L + 0.141, yc - 0.6, 1.70)], "lamp_cool", (1, 0, 0))
                emitter((TUN_L + 0.4, yc, 1.64), 10, (0.8, 0.9, 1.0), 14)
            yr = yc + 6.25
            if y0 <= yr < y1:   # dim lamps on the right wall too (between the columns)
                abox(B, TUN_R - 0.12, TUN_R, yr - 0.4, yr + 0.4, 3.0, 3.12, "steel", skip=("+x",))
                A(B, [(TUN_R - 0.121, yr + 0.35, 3.02), (TUN_R - 0.121, yr - 0.35, 3.02), (TUN_R - 0.121, yr - 0.35, 3.1), (TUN_R - 0.121, yr + 0.35, 3.1)], "lamp_sodium", (-1, 0, 0))
                emitter((TUN_R - 0.5, yr, 3.0), 8, (1.0, 0.6, 0.3), 5)
    if emergency:
        # refuge niche with emergency phone (green lamp) + exit sign + km post
        yc = (y0 + y1) / 2
        BA.box(B, TUN_L - 1.0, TUN_L, yc - 1.0, yc + 1.0, DECK, DECK + 2.2, "TRW_Tunnel", skip=("+x",))
        abox(B, TUN_L - 0.95, TUN_L - 0.6, yc - 0.3, yc + 0.3, 0.2, 1.0, "green", skip=())
        abox(B, TUN_L - 0.6, TUN_L - 0.58, yc - 0.1, yc + 0.1, 0.85, 0.95, "lamp_green")
        A_rect(B, [(TUN_L + 0.01, yc + 1.2, 2.1), (TUN_L + 0.01, yc + 2.2, 2.1), (TUN_L + 0.01, yc + 2.2, 2.6), (TUN_L + 0.01, yc + 1.2, 2.6)], "exit_sign", (1, 0, 0))
        emitter((TUN_L + 0.3, yc + 1.7, 2.3), 6, (0.2, 1.0, 0.5), 6)
        A_rect(B, [(TUN_L + 0.01, yc - 2.0, 1.0), (TUN_L + 0.01, yc - 1.5, 1.0), (TUN_L + 0.01, yc - 1.5, 1.5), (TUN_L + 0.01, yc - 2.0, 1.5)], "km_2", (1, 0, 0))


def piece_tunnel(variant):
    B = BA.Builder(f"W_Tunnel_{variant}_Track")
    tunnel_box(B, 0, L, emergency=(variant == "B"))
    track(B, 0.0); track(B, OTHER)
    # rigid overhead conductor rail on brackets every 10 m
    for tx in (0.0, OTHER):
        abox(B, tx - 0.05, tx + 0.05, 0, L, CW + 0.02, CW + 0.12, "steel_dark", skip=("-y", "+y"))
        abox(B, tx - 0.006, tx + 0.006, 0, L, CW - 0.01, CW + 0.02, "rail_head", skip=("-y", "+y"))
        for k in range(5):
            yc = 5 + k * 10
            abox(B, tx - 0.04, tx + 0.04, yc - 0.04, yc + 0.04, CW + 0.12, TUN_TOP, "steel_dark", skip=("+z", "-z"))
            acyl(B, (tx, yc, CW + 0.15), (tx, yc, CW + 0.45), 0.06, "plastic_dark", segs=8)
    if variant == "B":
        signal_mast(B, TUN_L + 0.6, 30.0, "yellow", side=-1)
    return [B], False


def portal_face(B, y, facing):
    """Portal headwall at y; facing = -1: faces -Y (toward the approaching train), +1: faces +Y."""
    xl, xr = -3.4, OTHER + 3.2
    s = facing
    n = (0, s, 0)
    F(B, [(xl - 4, y, TUN_TOP), (xr + 4, y, TUN_TOP), (xr + 4, y, TUN_TOP + 2.6), (xl - 4, y, TUN_TOP + 2.6)], "TRW_Concrete", n)
    F(B, [(xl - 4, y, DECK), (TUN_L, y, DECK), (TUN_L, y, TUN_TOP), (xl - 4, y, TUN_TOP)], "TRW_Concrete", n)
    F(B, [(TUN_R, y, DECK), (xr + 4, y, DECK), (xr + 4, y, TUN_TOP), (TUN_R, y, TUN_TOP)], "TRW_Concrete", n)
    BA.box(B, xl - 4, xr + 4, y - 0.5 if s < 0 else y, y if s < 0 else y + 0.5, TUN_TOP + 2.6, TUN_TOP + 2.9, "TRW_Concrete", skip=("-z",))
    # portal lamp + name plate
    abox(B, -0.6, 0.6, y + s * 0.05, y + s * 0.12, TUN_TOP + 1.2, TUN_TOP + 1.9, "plastic_white")
    abox(B, TUN_L + 0.3, TUN_L + 0.6, y + s * 0.3, y + s * 0.05, TUN_TOP + 0.3, TUN_TOP + 0.5, "lamp_sodium")
    emitter((TUN_L + 0.45, y + s * 0.8, TUN_TOP + 0.3), 14, (1.0, 0.6, 0.3), 18)


def piece_portal_in():
    B = BA.Builder("W_PortalIn_Track"); C = BA.Builder("W_PortalIn_City"); K = BA.Builder("W_PortalIn_Cones", linear_cols=True)
    cut_walls(B, 0, 30, 5.5, 7.4)
    tunnel_box(B, 30, L)
    portal_face(B, 30.0, -1)
    track(B, 0.0); track(B, OTHER)
    catenary_portal(B, 0.0, -2.9, OTHER + 2.7, DECK)
    for tx in (0.0, OTHER):
        wires_short(B, tx, 0, 30)
        abox(B, tx - 0.05, tx + 0.05, 30, L, CW + 0.02, CW + 0.12, "steel_dark", skip=("-y", "+y"))
    street_lamp(C, K, -4.6, 18.0, DECK + 6.4, 1, warm=True)
    return [B, C, K], True


def wires_short(B, tx, y0, y1):
    n = max(1, int((y1 - y0) / 5))
    for k in range(n):
        ya = y0 + (y1 - y0) * k / n; yb = y0 + (y1 - y0) * (k + 1) / n
        wire(B, (tx, ya, CW), (tx, yb, CW), 0.008, "steel_dark")
        wire(B, (tx, ya, CW + 0.9), (tx, yb, CW + 0.9), 0.007, "black")


def piece_portal_out():
    B = BA.Builder("W_PortalOut_Track"); C = BA.Builder("W_PortalOut_City"); K = BA.Builder("W_PortalOut_Cones", linear_cols=True)
    tunnel_box(B, 0, 20)
    portal_face(B, 20.0, 1)
    cut_walls(B, 20, L, 7.4, 0.6)
    track(B, 0.0); track(B, OTHER)
    for tx in (0.0, OTHER):
        abox(B, tx - 0.05, tx + 0.05, 0, 20, CW + 0.02, CW + 0.12, "steel_dark", skip=("-y", "+y"))
        wires_short(B, tx, 20, L)
    catenary_portal(B, 50.0 - 0.01, -2.9, OTHER + 2.7, DECK)
    signal_mast(B, -2.6, 44.0, "yellow", side=-1)
    return [B, C, K], True


# ============================================================== freight yard + terminus
SIDINGS = (OTHER, 8.3, 12.8, 17.3)


def yard_ground(B, y0=0.0, y1=L):
    F(B, [(-14, y0, DECK - 0.05), (30, y0, DECK - 0.05), (30, y1, DECK - 0.05), (-14, y1, DECK - 0.05)], "TRW_Ballast", (0, 0, 1))
    # fence on the left, wall on the right
    for k in range(int((y1 - y0) / 2.5)):
        ya = y0 + k * 2.5
        abox(B, -10.04, -9.96, ya - 0.04, ya + 0.04, DECK, DECK + 2.4, "steel", skip=("-z",))
    F(B, [(-10, y1, DECK), (-10, y0, DECK), (-10, y0, DECK + 2.4), (-10, y1, DECK + 2.4)], "M_net", (1, 0, 0))
    F(B, [(-10, y0, DECK), (-10, y1, DECK), (-10, y1, DECK + 2.4), (-10, y0, DECK + 2.4)], "M_net", (-1, 0, 0))
    BA.box(B, 29.6, 30.0, y0, y1, DECK, DECK + 3.0, "TRW_Concrete", skip=("-y", "+y", "-z"))


def floodlight(B, K, x, y, h=18.0):
    abox(B, x - 0.18, x + 0.18, y - 0.18, y + 0.18, DECK, DECK + h, "steel_dark", skip=("-z",))
    abox(B, x - 1.3, x + 1.3, y - 0.3, y + 0.3, DECK + h, DECK + h + 0.2, "steel_dark")
    for k in range(4):
        lx = x - 0.95 + k * 0.63
        abox(B, lx - 0.25, lx + 0.25, y - 0.25, y + 0.1, DECK + h - 0.45, DECK + h, "steel_dark")
        A(B, [(lx - 0.22, y - 0.22, DECK + h - 0.46), (lx + 0.22, y - 0.22, DECK + h - 0.46), (lx + 0.22, y + 0.07, DECK + h - 0.46), (lx - 0.22, y + 0.07, DECK + h - 0.46)], "lamp_sodium", (0, 0, -1))
    col = (1.0, 0.62, 0.3)
    emitter((x, y, DECK + h - 0.8), 45, col, 140)
    BA.CONES = K
    BA.light_cone((x, y, DECK + h - 0.5), h - 1.0, 7.0, 7.0, col, k=0.05)


def wagon_container(B, x, y0, r):
    L_ = 20.0
    abox(B, x - 1.3, x + 1.3, y0, y0 + L_, -0.65, -0.35, "underframe", skip=("-z",))
    for by in (y0 + 2.5, y0 + L_ - 2.5):
        abox(B, x - 1.0, x + 1.0, by - 1.2, by + 1.2, -1.15, -0.65, "wheel")
    for k in range(r.choice([1, 2, 2, 3])):
        if k >= 3:
            break
        cy = y0 + 0.5 + k * 6.4
        col = r.choice(["teal_dark", "orange", "blue", "green", "red", "plastic_grey"])
        abox(B, x - 1.25, x + 1.25, cy, cy + 6.1, -0.35, 2.25, col, skip=("-z",))
        for i in range(12):   # corrugation ribs
            yy = cy + 0.25 + i * 0.5
            abox(B, x - 1.27, x + 1.27, yy, yy + 0.06, -0.3, 2.2, col, skip=("-z", "+z"))


def wagon_tank(B, x, y0):
    L_ = 14.0
    abox(B, x - 1.2, x + 1.2, y0, y0 + L_, -0.6, -0.35, "underframe", skip=("-z",))
    for by in (y0 + 2.2, y0 + L_ - 2.2):
        abox(B, x - 1.0, x + 1.0, by - 1.1, by + 1.1, -1.15, -0.6, "wheel")
    acyl(B, (x, y0 + 0.6, 0.9), (x, y0 + L_ - 0.6, 0.9), 1.25, "black", segs=12, caps=True)
    abox(B, x - 0.4, x + 0.4, y0 + L_ / 2 - 0.4, y0 + L_ / 2 + 0.4, 2.0, 2.4, "black")


def piece_yard(variant):
    B = BA.Builder(f"W_Yard_{variant}_Track"); C = BA.Builder(f"W_Yard_{variant}_City"); K = BA.Builder(f"W_Yard_{variant}_Cones", linear_cols=True)
    r = random.Random(71 if variant == "A" else 83)
    yard_ground(B)
    track(B, 0.0)
    for sx in SIDINGS:
        track(B, sx, sleepers=True, ballast_w=2.8)
    # catenary only over our line (masts on the left)
    for y in (0.0, 25.0):
        abox(B, -2.6, -2.4, y - 0.1, y + 0.1, DECK, 5.9, "steel_dark", skip=("-z",))
        acyl(B, (-2.5, y, 5.5), (0.4, y, 5.5), 0.04, "steel_dark", segs=5)
        acyl(B, (0.0, y, 5.5), (0.0, y, CW + 0.8), 0.03, "steel_dark", segs=5)
    wires_short(B, 0.0, 0, L)
    if variant == "A":
        wagon_container(B, SIDINGS[1], 3.0, r); wagon_container(B, SIDINGS[1], 24.0, r)
        wagon_tank(B, SIDINGS[2], 8.0); wagon_tank(B, SIDINGS[2], 23.0)
        floodlight(B, K, -7.0, 25.0)
    else:
        wagon_container(B, SIDINGS[0], 10.0, r)
        wagon_container(B, SIDINGS[3], 1.0, r); wagon_container(B, SIDINGS[3], 22.0, r)
        floodlight(B, K, 22.0, 12.0)
        # container stacks + yard office (lit windows)
        for k in range(4):
            cy = 4 + k * 11
            for lvl in range(r.randint(1, 3)):
                col = r.choice(["teal_dark", "orange", "blue", "red", "plastic_grey"])
                abox(B, 24.0, 26.5, cy, cy + 6.1, DECK + lvl * 2.6, DECK + (lvl + 1) * 2.6 - 0.02, col)
        fr = BA.Frame(Vector((-12.5, 0, DECK)), Vector((0, 1, 0)), Vector((1, 0, 0)))
        n0 = len(BA.LIGHTS)
        BA.building(C, fr, 30.0, 42.0, style="office", shop="glass", floors=2, seed=91, far=True, depth=6)
        for l in BA.LIGHTS[n0:]:
            if l["power"] >= 12:
                emitter(l["pos"], 12, l["color"], 20)
    signal_mast(B, -2.0, 40.0, "red" if variant == "B" else "yellow", side=-1)
    skyline(B, -1, 95, n=2); skyline(B, 1, 96, n=2)
    return [B, C, K], True


def buffer_stop(B, K, y):
    """Lit buffer stop at y (the train's coupler reaches it when DistanceToTerminus = 0)."""
    # steel frame: two inclined rails rising to a buffer beam
    for s in (-1, 1):
        rx = s * GAUGE_H
        acyl(B, (rx, y - 3.2, -1.2), (rx, y - 0.1, -0.35), 0.06, "steel_dark", segs=6)
        acyl(B, (rx, y + 0.8, -1.3), (rx, y - 0.1, -0.35), 0.06, "steel_dark", segs=6)
    abox(B, -1.25, 1.25, y - 0.05, y + 0.35, -0.75, -0.05, "steel_dark")
    # hazard-striped buffer beam face (toward the train, -Y)
    A_rect(B, [(-1.25, y - 0.06, -0.75), (1.25, y - 0.06, -0.75), (1.25, y - 0.06, -0.05), (-1.25, y - 0.06, -0.05)], "hazard", (0, -1, 0))
    for s in (-1, 1):   # hydraulic buffers
        acyl(B, (s * 0.8, y - 0.55, -0.42), (s * 0.8, y - 0.06, -0.42), 0.17, "steel", segs=10, caps=True)
        acyl(B, (s * 0.8, y - 0.62, -0.42), (s * 0.8, y - 0.55, -0.42), 0.21, "steel_dark", segs=10, caps=True)
    # two red lamps on posts + sign (車止め)
    for s in (-1, 1):
        lx = s * 1.05
        abox(B, lx - 0.04, lx + 0.04, y + 0.1, y + 0.18, -0.05, 0.9, "steel_dark")
        abox(B, lx - 0.13, lx + 0.13, y - 0.02, y + 0.18, 0.9, 1.16, "black")
        A(B, [(lx - 0.1, y - 0.021, 0.93), (lx + 0.1, y - 0.021, 0.93), (lx + 0.1, y - 0.021, 1.13), (lx - 0.1, y - 0.021, 1.13)], "lamp_red", (0, -1, 0))
        emitter((lx, y - 0.4, 1.03), 10, (1.0, 0.06, 0.04), 8)
    A_rect(B, [(-0.6, y + 0.12, 0.2), (0.6, y + 0.12, 0.2), (0.6, y + 0.12, 0.8), (-0.6, y + 0.12, 0.8)], "buffer_sign", (0, -1, 0))
    abox(B, -0.03, 0.03, y + 0.14, y + 0.2, -0.05, 0.2, "steel_dark")
    # sand drag behind + concrete block
    BA.box(B, -1.6, 1.6, y + 0.6, y + 6.0, DECK, -1.0, "TRW_Ballast", skip=("-z",))
    BA.box(B, -2.0, 2.0, y + 6.0, y + 7.0, DECK, 0.6, "TRW_Concrete", skip=("-z",))
    # floodlight over the stop
    abox(B, -3.2, -3.0, y - 1.1, y - 0.9, DECK, 8.0, "steel_dark", skip=("-z",))
    abox(B, -3.2, 0.2, y - 1.1, y - 0.9, 7.9, 8.1, "steel_dark")
    abox(B, -0.35, 0.35, y - 1.25, y - 0.75, 7.6, 7.9, "steel_dark")
    A(B, [(-0.3, y - 1.2, 7.59), (0.3, y - 1.2, 7.59), (0.3, y - 0.8, 7.59), (-0.3, y - 0.8, 7.59)], "lamp_white", (0, 0, -1))
    emitter((0, y - 1.0, 7.3), 24, (1.0, 0.92, 0.8), 70)
    BA.CONES = K
    BA.light_cone((0, y - 1.0, 7.55), 8.6, 2.8, 2.8, (1.0, 0.92, 0.8), k=0.08)


def piece_terminus():
    B = BA.Builder("W_Terminus_Track"); C = BA.Builder("W_Terminus_City"); K = BA.Builder("W_Terminus_Cones", linear_cols=True)
    r = random.Random(97)
    yard_ground(B)
    track(B, 0.0, 0, L - 0.0)
    for sx in SIDINGS[:2]:
        track(B, sx, 0, 38.0, ballast_w=2.8)
        buffer_stop_small(B, sx, 38.0)
    wagon_tank(B, SIDINGS[1], 18.0)
    buffer_stop(B, K, L)
    floodlight(B, K, 9.0, 30.0, h=15.0)
    fr = BA.Frame(Vector((-13.0, 0, DECK)), Vector((0, 1, 0)), Vector((1, 0, 0)))
    BA.building(C, fr, 8.0, 24.0, style="office", shop="shutter", floors=2, seed=99, far=True, depth=8)
    skyline(B, -1, 98, n=2); skyline(B, 1, 99, n=2)
    return [B, C, K], True


def buffer_stop_small(B, x, y):
    abox(B, x - 1.0, x + 1.0, y, y + 0.3, -0.75, -0.1, "steel_dark")
    A_rect(B, [(x - 1.0, y - 0.01, -0.75), (x + 1.0, y - 0.01, -0.75), (x + 1.0, y - 0.01, -0.1), (x - 1.0, y - 0.01, -0.1)], "hazard", (0, -1, 0))
    abox(B, x - 0.1, x + 0.1, y + 0.05, y + 0.25, -0.1, 0.2, "lamp_red")
    emitter((x, y - 0.3, 0.1), 6, (1.0, 0.06, 0.04), 3)


def piece_end():
    B = BA.Builder("W_End_Track"); C = BA.Builder("W_End_City")
    yard_ground(B, 0, L)
    BA.box(B, -14, 30, 12.0, 13.0, DECK, 3.0, "TRW_Concrete", skip=("-z",))
    fr = BA.Frame(Vector((-14, 22.0, DECK)), Vector((1, 0, 0)), Vector((0, -1, 0)))
    BA.building(C, fr, 0.0, 16.0, style="office", shop="shutter", floors=3, seed=101, far=True, depth=10)
    BA.building(C, fr, 18.0, 40.0, style="zakkyo", shop="dark", floors=4, seed=102, far=True, depth=10)
    return [B, C], True


# ============================================================== main
PIECES = [
    ("W_Viaduct_A", lambda: piece_viaduct("A")), ("W_Viaduct_B", lambda: piece_viaduct("B")), ("W_Viaduct_C", lambda: piece_viaduct("C")),
    ("W_Station", piece_station), ("W_Ramp", piece_ramp), ("W_Cut", piece_cut), ("W_PortalIn", piece_portal_in),
    ("W_Tunnel_A", lambda: piece_tunnel("A")), ("W_Tunnel_B", lambda: piece_tunnel("B")), ("W_PortalOut", piece_portal_out),
    ("W_Yard_A", lambda: piece_yard("A")), ("W_Yard_B", lambda: piece_yard("B")), ("W_Terminus", piece_terminus), ("W_End", piece_end),
]


def b2u(p):
    return [round(p[0], 3), round(p[2], 3), round(p[1], 3)]


def build(only=None):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    BA.compute_sign_colors()
    BA.DEC = None
    col = bpy.data.collections.new("TrainWorld")
    bpy.context.scene.collection.children.link(col)
    kit = {}
    objs = {}
    total = 0
    for name, fn in PIECES:
        if only and name not in only:
            continue
        EMIT.clear()
        BA.LIGHTS.clear()
        BA.CONES = None
        LOD1[0] = None
        builders, open_air = fn()
        root = bpy.data.objects.new(name, None)
        col.objects.link(root)
        tris = {}
        for b in builders:
            ob = b.build(col)
            if ob is None:
                continue
            ob.parent = root
            tris[b.name] = b.tris()
        total += sum(tris.values())
        # emitters: keep the most useful 24 per piece (brightest first)
        em = sorted(EMIT, key=lambda e: -(e[2][0] + e[2][1] + e[2][2]))[:24]
        kit[name] = {"openAir": open_air, "tris": tris,
                     "emitters": [b2u(e[0]) + [e[1]] + [round(c, 3) for c in e[2]] for e in em]}
        objs[name] = root
        print(f"PIECE {name:13s} tris {sum(tris.values()):7d}  " + "  ".join(f"{k.split('_')[-1]}={v}" for k, v in tris.items()) + f"  emitters {len(em)}")
    print("TOTAL tris", total)
    os.makedirs(EXPORT, exist_ok=True)
    with open(os.path.join(EXPORT, "world_kit.json"), "w") as f:
        json.dump({"length": L, "pieces": kit}, f, indent=1)
    return objs, kit


def export_fbx():
    fbx = os.path.join(EXPORT, "TrainWorld.fbx")
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=False, object_types={"MESH", "EMPTY"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
                             bake_space_transform=True, mesh_smooth_type="FACE", use_mesh_modifiers=True,
                             path_mode="STRIP", embed_textures=False, add_leaf_bones=False, colors_type="SRGB")
    print("EXPORTED", fbx)


# ---------------------------------------------------------------- preview
def tr_atlas_mat():
    m = bpy.data.materials.new("TRW_Atlas"); m.use_nodes = True
    nt = m.node_tree; bsdf = nt.nodes["Principled BSDF"]
    for img, sock in (("train_atlas_diff.png", "Base Color"), ("train_atlas_emis.png", "Emission Color")):
        n = nt.nodes.new("ShaderNodeTexImage")
        n.image = bpy.data.images.load(os.path.join(GEN_T, img), check_existing=True)
        nt.links.new(n.outputs["Color"], bsdf.inputs[sock])
    bsdf.inputs["Emission Strength"].default_value = 3.0
    bsdf.inputs["Roughness"].default_value = 0.5
    return m


# camera: Blender position, look-at
CAMS = {
    "via": ((-1.0, 20.0, 1.55), (-14.0, 28.0, -2.0), 70),       # from a left window seat on the viaduct
    "viacab": ((-0.3, -1.0, 1.6), (0.0, 60.0, 0.5), 70),       # cab view along the viaduct
    "station": ((1.0, -2.0, 1.55), (-6.0, 20.0, 0.8), 70),
    "tunnel": ((-0.3, -1.0, 1.6), (0.0, 60.0, 1.0), 70),
    "buffer": ((-0.3, L - 60.0, 1.6), (0.0, L, -0.2), 55),
    "yard": ((-1.0, 10.0, 1.55), (12.0, 30.0, 0.0), 70),
}
SHOW = {"via": ["W_Viaduct_A", "W_Viaduct_B", "W_Viaduct_C", "W_Viaduct_A"], "viacab": ["W_Viaduct_A", "W_Viaduct_B", "W_Viaduct_C", "W_Station"],
        "station": ["W_Station", "W_Station"], "tunnel": ["W_Tunnel_A", "W_Tunnel_B", "W_Tunnel_A", "W_PortalOut"],
        "buffer": ["W_Yard_A", "W_Terminus", "W_End"], "yard": ["W_Yard_A", "W_Yard_B", "W_Terminus"]}


def preview(path, cam, objs, res, samples):
    sc = bpy.context.scene
    # lay out the requested pieces in sequence (piece k at y = k*50, ending at the camera's view)
    for o in objs.values():
        o.hide_render = True
        for c in o.children:
            c.hide_render = True
    dups = []
    for k, name in enumerate(SHOW[cam]):
        src = objs.get(name)
        if src is None:
            continue
        for c in src.children:
            d = c.copy(); d.parent = None
            d.location = (0, k * L - (L if cam == "buffer" else 0), 0)
            d.hide_render = False
            sc.collection.objects.link(d); dups.append(d)
    if not getattr(preview, "setup", False):
        preview.setup = True
        world = bpy.data.worlds.new("night"); sc.world = world; world.use_nodes = True
        bg = world.node_tree.nodes["Background"]
        bg.inputs["Color"].default_value = (0.03, 0.035, 0.05, 1); bg.inputs["Strength"].default_value = 1.0
        cd = bpy.data.cameras.new("cam"); co = bpy.data.objects.new("cam", cd); sc.collection.objects.link(co); sc.camera = co
        sc.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE"
        sc.eevee.taa_render_samples = samples
        sc.view_settings.view_transform = "AgX"; sc.view_settings.look = "AgX - Medium High Contrast"
        w, h = (int(v) for v in res.split("x")); sc.render.resolution_x, sc.render.resolution_y = w, h
    # emitters as point lights for the preview
    lights = []
    for k, name in enumerate(SHOW[cam]):
        for e in KIT.get(name, {}).get("emitters", []):
            ld = bpy.data.lights.new("e", "POINT"); ld.energy = (e[4] + e[5] + e[6]) * 12; ld.color = [min(1, c / max(e[4:7])) for c in e[4:7]]
            ld.shadow_soft_size = 0.2
            ob = bpy.data.objects.new("e", ld); ob.location = (e[0], e[2] + k * L - (L if cam == "buffer" else 0), e[1])
            sc.collection.objects.link(ob); lights.append(ob)
    pos, at, fov = CAMS[cam]
    co = sc.camera; co.location = pos
    co.rotation_euler = (Vector(at) - Vector(pos)).to_track_quat("-Z", "Y").to_euler()
    co.data.angle = math.radians(fov)
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)
    print("RENDERED", path)
    for d in dups + lights:
        bpy.data.objects.remove(d, do_unlink=True)


KIT = {}

if __name__ == "__main__":
    only = arg("--only")
    _orig_get = BA.get_mat
    def get_mat(name):
        if name == "TRW_Atlas":
            if name not in BA._mat_cache:
                BA._mat_cache[name] = tr_atlas_mat()
            return BA._mat_cache[name]
        return _orig_get(name)
    BA.get_mat = get_mat
    objs, KIT = build(only.split(",") if only else None)
    if "--export" in argv:
        export_fbx()
    if arg("--render"):
        for c in arg("--cam", "via").split(","):
            p = os.path.join(ROOT, arg("--render").replace("{cam}", c))
            os.makedirs(os.path.dirname(p), exist_ok=True)
            preview(p, c, objs, arg("--res", "800x450"), int(arg("--samples", 16)))
