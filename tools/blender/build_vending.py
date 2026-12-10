"""VENDING (Glass II) — the rest corner of a dead underground mall (宵町地下街), procedural.

Run headless through the lock (docs/ARCHITECTURE.md):
  blender -b --python tools/blender/build_vending.py -- [--export] [--render out_{cam}.png] [--cam a,b] [--res 960x540] [--samples 24]
Needs: python -I tools/blender/build_vending_art.py first (art/generated/vending/*), and the alley atlases (gen_signs.py) for decals.

Imports tools/blender/build_alley.py READ-ONLY for its primitives (Builder, box, bbox, cylinder, tube, Frame, light, light_cone...).
Layout (Blender: X right, Y away from the exit, Z up; metres):
  room x -8..8, y 0..14, ceiling 3.3. Exit (shutter) in the south wall, x -1.6..1.6, stairs up to the street behind it (y < 0).
  9 machines: row A on the west wall (A1 nearest the exit), row B on the north wall (left to right), row C on the east wall
  (C1 farthest from the exit) — clockwise from the left, i.e. VendingCatalog machine index 0..8.
Writes art/export/vending/Vending.fbx (+ Vending_lights.json, Vending_markers.json). Empties:
  VM_k / VM_k_f / VM_k_r  machine k front-face bottom-centre, 1 m out from the face, 0.5 m to the player's right (Unity derives axes)
  SP_k / SP_k_f           player spawns + facing;  VENT / VENT_f  vent lever;  EXIT / EXIT_f  shutter centre (floor) + room side
  BOARD / BOARD_f         order-board centre;      STREET  top of the stairs (rain emitter);  LT_###  lights;  DR_###a/b drip lines
Vertex colours follow docs/SHADERS.md (R grime, G puddle bias, B rust/edge wear, A wetness exposure).
"""
import bpy, math, random, json, os, sys
from mathutils import Vector, Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import build_alley as BA   # read-only use of the visuals owner's primitives

ROOT = BA.ROOT
GEN = os.path.join(ROOT, "art", "generated", "vending")
EXPORT = os.path.join(ROOT, "art", "export", "vending")
argv = BA.argv
R = random.Random(int(BA.arg("--seed", 5)))

ATLAS = json.load(open(os.path.join(GEN, "vnd_atlas.json"), encoding="utf-8"))
VPAL = {k: tuple(v) for k, v in json.load(open(os.path.join(GEN, "vnd_palette.json"), encoding="utf-8")).items()}
def arect(name): return ATLAS[name]["rect"]

# ---------------------------------------------------------------- materials (names = Unity materials; see VendingBuilder.cs)
BA.MATDEF.update({
    "VND_floor":   {"tex": "square_tiled_wall", "tile": 1.2, "wet": 0.7, "porosity": 0.25, "grime": 0.7, "puddles": 0.9, "tint": [0.52, 0.52, 0.5]},
    "VND_wall":    {"tex": "rectangular_facade_tiles", "tile": 1.2, "wet": 0.3, "porosity": 0.25, "grime": 0.8, "tint": [0.86, 0.84, 0.78]},
    "VND_pillar":  {"tex": "square_tiled_wall", "tile": 0.9, "wet": 0.3, "porosity": 0.25, "grime": 0.8, "tint": [0.46, 0.6, 0.58]},
    "VND_concrete": {"tex": "concrete_wall_008", "tile": 2.5, "wet": 0.6, "porosity": 0.8, "grime": 0.9, "tint": [0.7, 0.7, 0.68]},
    "VND_atlas":   {"atlas": "vending/vnd_atlas", "emit_strength": 1.6, "rough": 0.35, "wet": 0.2, "grime": 0.5},
    "VND_palette": {"gen": "vending/vnd_palette", "emit_strength": 0.0, "rough": 0.4, "wet": 0.2, "grime": 0.6},
})
for k in VPAL:
    BA.MATDEF.setdefault(k, {"grime": 0.5, "rust": 0.5 if ("body" in k or k in ("VP_trim", "VP_duct", "VP_bench_frame", "VP_grid")) else 0.0})

CEIL = 3.3
LEAKS = [(-4.5, 10.2), (4.8, 3.6), (1.8, 11.4)]          # missing ceiling panels (rain water drips through)
WET = [(x, y, 1.6, 1.0) for x, y in LEAKS] + [(0, 0.6, 2.2, 0.8), (-6.8, 12.4, 1.2, 0.5), (6.6, 1.6, 1.0, 0.4)]

def wet_at(p):
    """Interior wetness exposure (vertex A) and puddle bias (vertex G) for floor points."""
    x, y = p[0], p[1]
    w = 0.12 + 0.1 * BA.vnoise(x * 0.7, y * 0.7, 2)
    for wx, wy, rr, k in WET:
        d = math.hypot(x - wx, y - wy)
        if d < rr: w += k * (1 - d / rr) ** 0.8
    if y < 0: w = 1.0                                      # the stairs to the street are open to the rain
    return min(1.0, w)

class VB(BA.Builder):
    """Builder with this trial's palette (VP_* -> VND_palette swatches) and interior wetness masks."""
    def face(self, pts, mat, uvs=None, col=None, wear=False):
        n = len(pts)
        if n < 3: return
        src = mat
        if mat in VPAL:
            uvs = [VPAL[mat]] * n; mat = "VND_palette"
        elif mat in BA.PALETTE:
            uvs = [tuple(BA.PALETTE[mat])] * n; mat = "M_palette"
        elif uvs is None:
            uvs = BA.world_uv(pts, mat)
        if col is None:
            d = BA.MATDEF.get(src, {})
            g = min(1.0, BA.CTX["grime"] * d.get("grime", 0.5))
            ru = BA.CTX["rust"] * d.get("rust", 0.0)
            if wear and d.get("rust", 0) > 0: ru = max(ru, 0.55 + 0.45 * d.get("rust", 0))
            ground = BA.CTX["ground"]
            cc = []
            for p in pts:
                w = wet_at(p) if ground else (0.0 if p[1] >= 0 else 0.8)
                pud = max(0.0, min(1.0, (wet_at(p) - 0.35) * 1.4)) if ground else 0.0
                cc.append([g, pud, min(1.0, ru), w])
        else:
            cc = [list(col) for _ in pts]
        base = len(self.verts)
        self.verts.extend(tuple(float(c) for c in p) for p in pts)
        self.faces.append(tuple(range(base, base + n)))
        self.uvs.append(uvs); self.mats.append(mat); self.cols.append(cc)

MARKERS = {}
def marker(name, p): MARKERS[name] = [float(p[0]), float(p[1]), float(p[2])]

# frames: t = the player's right when facing the wall, n = into the room
F_WEST = BA.Frame((-8, 0, 0), (0, 1, 0), (1, 0, 0))
F_EAST = BA.Frame((8, 14, 0), (0, -1, 0), (-1, 0, 0))
F_NORTH = BA.Frame((-8, 14, 0), (1, 0, 0), (0, -1, 0))
F_SOUTH = BA.Frame((8, 0, 0), (-1, 0, 0), (0, 1, 0))

MACHINE_COLOURS = ["red", "white", "green", "black", "yellow", "purple", "blue", "orange", "silver"]
MW, MD, MH = 1.0, 0.75, 1.83
WALL_GAP = 0.05
# machine k: (frame, u of its left edge)
PLACES = [(F_WEST, 5.35), (F_WEST, 6.45), (F_WEST, 7.55),
          (F_NORTH, 6.35), (F_NORTH, 7.45), (F_NORTH, 8.55),
          (F_EAST, 5.35), (F_EAST, 6.45), (F_EAST, 7.55)]

# ================================================================ room
def room(B, BF, BC):
    # floor: 0.4 m grid so the wetness/puddle masks have resolution
    BA.CTX.update(grime=0.55, rust=0.0, ground=True)
    st = 0.4
    for i in range(int(16 / st)):
        for j in range(int(14 / st)):
            x0, y0 = -8 + i * st, j * st
            BF.face([(x0, y0, 0), (x0 + st, y0, 0), (x0 + st, y0 + st, 0), (x0, y0 + st, 0)], "VND_floor")
    BA.CTX["ground"] = False
    # walls (subway tile), with the exit opening in the south wall
    BA.CTX.update(grime=0.7)
    def wall(fr, u0, u1, z0=0.0, z1=CEIL):
        fr.quad(B, u0, u1, z0, z1, 0.0, "VND_wall")
    wall(F_WEST, 0, 14); wall(F_EAST, 0, 14); wall(F_NORTH, 0, 16)
    wall(F_SOUTH, 0, 6.4); wall(F_SOUTH, 9.6, 16); wall(F_SOUTH, 6.4, 9.6, 2.7, CEIL)
    # skirting
    for fr, l in ((F_WEST, 14), (F_EAST, 14), (F_NORTH, 16)):
        fr.box(B, 0, l, 0, 0.12, 0, 0.02, "VP_skirting")
    F_SOUTH.box(B, 0, 6.4, 0, 0.12, 0, 0.02, "VP_skirting"); F_SOUTH.box(B, 9.6, 16, 0, 0.12, 0, 0.02, "VP_skirting")
    # exit frame (steel) around the shutter opening
    F_SOUTH.bbox(B, 6.25, 6.4, 0, 2.7, -0.1, 0.12, "VP_trim"); F_SOUTH.bbox(B, 9.6, 9.75, 0, 2.7, -0.1, 0.12, "VP_trim")
    F_SOUTH.bbox(B, 6.25, 9.75, 2.62, 2.85, -0.1, 0.12, "VP_trim")
    F_SOUTH.box(B, 6.4, 9.6, 2.7, 3.05, -0.05, 0.10, "VP_trim")   # shutter box
    # pillars
    BA.CTX.update(grime=0.8)
    for px in (-3.6, 3.6):
        BA.bbox(B, px - 0.35, px + 0.35, 6.65, 7.35, 0, CEIL, "VND_pillar", bev=0.02)
        BA.box(B, px - 0.37, px + 0.37, 6.63, 7.37, 0, 0.14, "VP_skirting")
    # ceiling: panels with holes at the leaks, an aluminium grid, troffers
    BA.CTX.update(grime=0.4)
    p = 0.6
    nx, ny = int(16 / p) + 1, int(14 / p) + 1
    holes = set()
    for lx, ly in LEAKS: holes.add((int((lx + 8) // p), int(ly // p)))
    for i in range(nx):
        for j in range(ny):
            x0, y0 = -8 + i * p, j * p
            x1, y1 = min(8, x0 + p), min(14, y0 + p)
            if x1 <= x0 or y1 <= y0 or (i, j) in holes: continue
            BC.face([(x0, y0, CEIL), (x0, y1, CEIL), (x1, y1, CEIL), (x1, y0, CEIL)], "VP_ceiling")
    for i in range(nx):
        x = -8 + i * p
        BA.box(BC, x - 0.012, x + 0.012, 0, 14, CEIL - 0.025, CEIL, "VP_grid")
    for j in range(ny):
        y = j * p
        BA.box(BC, -8, 8, y - 0.012, y + 0.012, CEIL - 0.025, CEIL, "VP_grid")
    # void above the holes: dark slab, a pipe and a sagging cable
    BA.box(BC, -8, 8, 0, 14, CEIL + 0.9, CEIL + 0.95, "VND_concrete")
    for lx, ly in LEAKS:
        BA.tube(BC, [(lx - 1.5, ly + 0.2, CEIL + 0.35), (lx + 1.5, ly + 0.2, CEIL + 0.35)], 0.08, "VP_duct", sides=8)
        BA.tube(BC, [(lx - 1.2, ly - 0.25, CEIL + 0.6)] + [(lx - 1.2 + 2.4 * t / 6, ly - 0.25, CEIL + 0.6 - 0.45 * math.sin(math.pi * t / 6)) for t in range(1, 7)], 0.012, "VP_cable")
        BA.drip((lx - 0.25, ly - 0.1, CEIL - 0.01), (lx + 0.25, ly + 0.1, CEIL - 0.01))
    # exposed duct + cable tray (rendered below the ceiling, along the north and east walls)
    BA.tube(B, [(-7.6, 13.55, CEIL - 0.25), (7.6, 13.55, CEIL - 0.25)], 0.16, "VP_duct", sides=10)
    for x in range(-7, 8, 2): BA.box(B, x - 0.03, x + 0.03, 13.5, 13.6, CEIL - 0.1, CEIL, "VP_trim")
    BA.box(B, 7.55, 7.85, 0.5, 13.5, CEIL - 0.35, CEIL - 0.32, "VP_grid")
    for k in range(6):
        y = 1 + k * 2.2
        BA.tube(B, [(7.6, y, CEIL - 0.31), (7.6, y + 1.9, CEIL - 0.31)], 0.02, "VP_cable", sides=4)
    BA.tube(B, [(-7.7, 0.3, CEIL - 0.15), (-7.7, 13.7, CEIL - 0.15)], 0.05, "VP_pipe_red", sides=8)

def troffers(B, BL, BLF):
    """Recessed fluorescent fixtures. Dead ones keep a grey diffuser; one flickers (emission animated in Unity)."""
    grid = [(x, y) for x in (-4.6, 0.0, 4.6) for y in (2.4, 5.6, 8.6, 11.8)]
    dead = {(-4.6, 11.8), (4.6, 8.6), (0.0, 2.4)}
    flicker = (4.6, 5.6)
    for x, y in grid:
        BA.box(B, x - 0.65, x + 0.65, y - 0.2, y + 0.2, CEIL - 0.04, CEIL - 0.005, "VP_trim")
        lit = (x, y) not in dead
        tgt = (BLF if (x, y) == flicker else BL) if lit else B
        BA.box(tgt, x - 0.6, x + 0.6, y - 0.15, y + 0.15, CEIL - 0.05, CEIL - 0.04, "M_lamp_cool" if lit else "VP_lamp_off")
        if lit:
            k = 0.55 if (x, y) == flicker else 1.0
            BA.light("area", (x, y, CEIL - 0.08), (0.9, 0.96, 1.0), 110 * k, 7.0)

# ================================================================ vending machine (detailed)
def machine(B, k):
    fr, u = PLACES[k]
    col = MACHINE_COLOURS[k]
    body = f"VP_body_{col}"
    o0, o1 = WALL_GAP, WALL_GAP + MD
    BA.CTX.update(grime=0.35, rust=R.uniform(0.25, 0.6))
    a = u
    # plinth + feet
    fr.box(B, a + 0.03, a + MW - 0.03, 0, 0.07, o0 + 0.05, o1 - 0.05, "VP_plastic_dark")
    # main body in parts around the window + lower bay so recesses are real holes
    fr.bbox(B, a, a + MW, 0.07, MH, o0, o1 - 0.12, body, bev=0.02)              # back shell
    fr.bbox(B, a, a + 0.06, 0.07, MH, o1 - 0.12, o1, body, bev=0.012)          # left front stile
    fr.bbox(B, a + MW - 0.26, a + MW, 0.07, MH, o1 - 0.12, o1, body, bev=0.012)  # right stile (coin panel column)
    fr.bbox(B, a + 0.06, a + MW - 0.26, 1.62, MH, o1 - 0.12, o1, body, bev=0.012)  # head rail
    fr.bbox(B, a + 0.06, a + MW - 0.26, 0.66, 0.72, o1 - 0.12, o1, body, bev=0.008)  # sill under window
    fr.bbox(B, a + 0.06, a + MW - 0.26, 0.07, 0.14, o1 - 0.12, o1, body, bev=0.008)  # kick rail
    fr.bbox(B, a + 0.06, a + MW - 0.26, 0.38, 0.66, o1 - 0.12, o1, body, bev=0.008)  # panel between flap and window
    # display recess: backlit panel (atlas) + dark side walls + glass
    fr.box(B, a + 0.06, a + MW - 0.26, 0.72, 1.62, o1 - 0.12, o1 - 0.11, "VND_atlas", faces={"front": ("VND_atlas", arect("display_back"))})
    for uu in (a + 0.06, a + MW - 0.27):
        fr.box(B, uu, uu + 0.01, 0.72, 1.62, o1 - 0.12, o1, "VP_trim")
    for vv in (0.98, 1.28):   # shelf lips between the rows
        fr.box(B, a + 0.07, a + MW - 0.27, vv - 0.012, vv, o1 - 0.12, o1 - 0.02, "VP_chrome")
    fr.quad(B, a + 0.06, a + MW - 0.26, 0.72, 1.62, o1 - 0.008, "M_glass_clear")
    # header lightbox (brand) protruding
    fr.box(B, a + 0.04, a + MW - 0.04, 1.63, 1.80, o1, o1 + 0.03, body, faces={"front": ("VND_atlas", arect(f"head_{k}"))})
    # coin panel column
    fr.box(B, a + MW - 0.24, a + MW - 0.03, 0.84, 1.34, o1, o1 + 0.025, "VP_trim", faces={"front": ("VND_atlas", arect("coin_panel"))})
    # coin return cup (recess) + lever
    fr.box(B, a + MW - 0.21, a + MW - 0.06, 0.52, 0.64, o1 - 0.10, o1 - 0.095, "VP_tray")
    for uu in (a + MW - 0.21, a + MW - 0.065): fr.box(B, uu, uu + 0.005, 0.52, 0.64, o1 - 0.10, o1, "VP_tray")
    fr.box(B, a + MW - 0.21, a + MW - 0.06, 0.51, 0.52, o1 - 0.10, o1, "VP_tray")
    fr.box(B, a + MW - 0.21, a + MW - 0.06, 0.64, 0.655, o1 - 0.10, o1 + 0.01, "VP_chrome")
    # take-out bay: recess with a tilted flap
    fr.box(B, a + 0.06, a + MW - 0.26, 0.14, 0.38, o1 - 0.12, o1 - 0.11, "VP_tray")
    fr.box(B, a + 0.06, a + MW - 0.26, 0.14, 0.15, o1 - 0.12, o1, "VP_tray")
    M = fr.matrix(a + 0.06, 0.37, o1 - 0.01)
    X = BA.Xf(B, M @ Matrix.Rotation(math.radians(-12), 4, "X"))
    w = MW - 0.32
    X.face([(0, 0, -0.22), (w, 0, -0.22), (w, 0, 0), (0, 0, 0)], "VND_atlas",
           [(arect("flap")[0], arect("flap")[1]), (arect("flap")[2], arect("flap")[1]), (arect("flap")[2], arect("flap")[3]), (arect("flap")[0], arect("flap")[3])])
    # side ad panels (room-facing side only)
    side = R.randrange(4)
    ar = arect(f"side_{side}")
    fr.box(B, a - 0.004, a, 0.2, 1.75, o0 + 0.06, o1 - 0.06, "VND_atlas", faces={"left": ("VND_atlas", ar)}, skip=("right", "front", "back", "top", "bottom"))
    fr.box(B, a + MW, a + MW + 0.004, 0.2, 1.75, o0 + 0.06, o1 - 0.06, "VND_atlas", faces={"right": ("VND_atlas", ar)}, skip=("left", "front", "back", "top", "bottom"))
    # number-plate stand on top (Unity puts the plate digit quad on it)
    fr.box(B, a + MW / 2 - 0.14, a + MW / 2 + 0.14, MH, MH + 0.16, o1 - 0.06, o1 - 0.03, "VP_trim")
    # power cord to the wall
    p0 = fr.p(a + 0.1, 0.12, o0 + 0.02); p1 = fr.p(a + 0.1, 0.02, o0 - 0.02)
    BA.tube(B, [p0, p1, p1 + Vector((0, 0, 0.3))], 0.008, "VP_cable")
    # markers: front-face bottom-centre, 1 m out, 0.5 m to the player's right
    c = fr.p(a + MW / 2, 0, o1)
    marker(f"VM_{k}", c); marker(f"VM_{k}_f", c + fr.n); marker(f"VM_{k}_r", c + fr.t * 0.5)
    # glow light in front of the display (tinted a little by the body colour)
    tint = {"red": (1, 0.86, 0.84), "white": (0.92, 0.96, 1), "green": (0.86, 1, 0.9), "black": (0.9, 0.93, 1), "yellow": (1, 0.96, 0.84),
            "purple": (0.94, 0.88, 1), "blue": (0.84, 0.92, 1), "orange": (1, 0.9, 0.82), "silver": (0.92, 0.95, 1)}[col]
    BA.light("point", fr.p(a + 0.38, 1.15, o1 + 0.55), tint, 34, 3.6)

def recycle_bins(B, fr, u):
    for i, (mat, lab) in enumerate((("VP_bin_blue", "bin_0"), ("VP_bin_orange", "bin_1"))):
        a = u + i * 0.42
        fr.bbox(B, a, a + 0.38, 0, 0.82, 0.12, 0.5, mat, bev=0.02, wear=False)
        fr.box(B, a + 0.04, a + 0.34, 0.5, 0.7, 0.5, 0.505, mat, faces={"front": ("VND_atlas", arect(lab))})
        BA.disc(B, fr.p(a + 0.19, 0.83, 0.31), (0, 0, 1), 0.07, "VP_plastic_dark", segs=10)

# ================================================================ shops, signs, props
def shuttered_shop(B, fr, u0, u1, shop, rust=False):
    BA.CTX.update(grime=0.8, rust=0.6)
    fr.box(B, u0, u1, 0, 2.5, 0.0, 0.04, "M_shutter_rust" if rust else "M_shutter")
    fr.box(B, u0 - 0.08, u0, 0, 2.6, 0, 0.12, "VP_trim"); fr.box(B, u1, u1 + 0.08, 0, 2.6, 0, 0.12, "VP_trim")
    fr.box(B, u0 - 0.08, u1 + 0.08, 2.5, 2.62, 0, 0.18, "VP_trim")
    h = (u1 - u0) * 160 / 1024
    fr.box(B, u0, u1, 2.64, 2.64 + min(0.42, h), 0, 0.1, "VP_trim", faces={"front": ("VND_atlas", arect(f"shop_{shop}"))})
    fr.box(B, u0 + 0.2, u0 + 0.2 + 0.5, 0.2, 0.32, 0.04, 0.045, "VND_atlas", faces={"front": ("VND_atlas", arect("shutter_note"))})
    BA.decal(fr, u0 + 0.3, u1 - 0.3, 0.0, 0.6, "streak", 0.7, o=0.05, r=R)

def sign(B, fr, u, v, name, w, o=0.02, depth=0.06, mat="VP_trim"):
    px = ATLAS[name]["px"]; h = w * px[3] / px[2]
    fr.box(B, u - w / 2, u + w / 2, v, v + h, o, o + depth, mat, faces={"front": ("VND_atlas", arect(name))})

def hanging_sign(B, BL, x, y, name, w, yaw_n):
    """Ceiling-hung lightbox facing the room (n = facing direction)."""
    n = Vector(yaw_n).normalized(); t = Vector((0, 0, 1)).cross(n)
    fr = BA.Frame((x, y, 0), t, n)
    px = ATLAS[name]["px"]; h = w * px[3] / px[2]
    z0 = CEIL - 0.45 - h
    fr.box(BL, -w / 2, w / 2, z0, z0 + h, -0.04, 0.04, "VP_trim", faces={"front": ("VND_atlas", arect(name)), "back": ("VND_atlas", arect(name))})
    for uu in (-w / 2 + 0.05, w / 2 - 0.05):
        BA.tube(B, [fr.p(uu, z0 + h, 0), fr.p(uu, CEIL, 0)], 0.006, "VP_grid", sides=4)

def bench(B, x, y, length=2.2, yaw=0.0):
    M = BA.XM(x, y, 0, yaw)
    X = BA.Xf(B, M)
    for lx in (-length / 2 + 0.15, length / 2 - 0.15):
        BA.bbox(X, lx - 0.03, lx + 0.03, -0.22, 0.22, 0, 0.42, "VP_bench_frame", bev=0.008)
    for k in range(4):
        yy = -0.2 + k * 0.105
        BA.bbox(X, -length / 2, length / 2, yy, yy + 0.09, 0.42, 0.45, "VP_bench", bev=0.008)

def bucket(B, x, y):
    BA.cylinder(B, x, y, 0, 0.3, 0.14, 0.17, "VP_bucket", segs=12, caps=False)
    BA.disc(B, (x, y, 0.02), (0, 0, 1), 0.14, "VP_bucket", segs=12)
    BA.disc(B, (x, y, 0.18), (0, 0, 1), 0.155, "VP_glass_dark", segs=12)

def cone(B, x, y):
    BA.box(B, x - 0.17, x + 0.17, y - 0.17, y + 0.17, 0, 0.03, "VP_rubber")
    BA.cylinder(B, x, y, 0.03, 0.7, 0.13, 0.025, "VP_cone", segs=10)

def cardboard(B, x, y, yaw):
    X = BA.Xf(B, BA.XM(x, y, 0, yaw))
    BA.bbox(X, -0.3, 0.3, -0.22, 0.22, 0, 0.38, "VP_cardboard", bev=0.01, wear=False)
    BA.bbox(X, -0.2, 0.25, -0.18, 0.2, 0.38, 0.62, "VP_cardboard", bev=0.01, wear=False)

def vent_panel(B, BL):
    fr = BA.Frame((-3.95, 6.65, 0), (1, 0, 0), (0, -1, 0))
    sign(B, fr, 0.35, 0.9, "vent_panel", 0.5, o=0.0, depth=0.05)
    # crank housing + lever (Unity animates nothing here; the lever turns via a child transform it creates)
    fr.bbox(B, 0.27, 0.43, 1.05, 1.21, 0.05, 0.12, "VP_vent_red", bev=0.01)
    c = fr.p(0.35, 1.13, 0.12)
    marker("VENT", c); marker("VENT_f", c + fr.n)
    BA.light("point", fr.p(0.35, 1.9, 0.25), (1.0, 0.2, 0.15), 6, 2.0)
    fr.box(BL, 0.25, 0.45, 1.82, 1.9, 0.0, 0.08, "VP_vent_red")  # (rotating beacon housing)

def stairs(B, BS):
    """Passage behind the shutter: stairs up to the street (open to the rain at the top)."""
    BA.CTX.update(grime=0.8, rust=0.3)
    x0, x1 = -1.6, 1.6
    BA.box(BS, x0, x1, -1.2, 0, -0.05, 0, "VND_concrete")
    n = 19; run, rise = 0.29, CEIL / n
    for i in range(n):
        y = -1.2 - i * run
        BA.box(BS, x0, x1, y - run, y, i * rise, (i + 1) * rise, "VND_concrete", skip=("-y",))
        BA.box(BS, x0, x1, y - 0.05, y + 0.0, (i + 1) * rise - 0.02, (i + 1) * rise + 0.002, "M_metal_plate")
    ytop = -1.2 - n * run
    BA.box(BS, x0 - 1.5, x1 + 1.5, ytop - 4, ytop, CEIL - 0.05, CEIL, "M_asphalt")
    for sx in (-1, 1):
        xw = x1 if sx > 0 else x0
        BA.box(BS, xw if sx > 0 else xw - 0.2, xw + 0.2 if sx > 0 else xw, ytop - 0.2, 0, 0, CEIL + 2.2, "VND_wall")
        BA.tube(BS, [(xw - sx * 0.08, -1.0, 0.9)] + [(xw - sx * 0.08, -1.2 - i * run, i * rise + 0.9) for i in range(0, n + 1, 3)] + [(xw - sx * 0.08, ytop, CEIL + 0.9)], 0.025, "VP_handrail", sides=6)
    # ceiling over the lower half of the stairs, open above the top
    BA.box(BS, x0, x1, -4.0, 0, CEIL - 0.05, CEIL + 0.1, "VND_concrete")
    # street at the top: a lamp post and a wall across the road
    BA.box(BS, x0 - 6, x1 + 6, ytop - 8.2, ytop - 8.0, CEIL, CEIL + 6, "M_concrete")
    BA.cylinder(BS, x1 + 1.0, ytop - 2.5, CEIL, CEIL + 5.2, 0.09, 0.07, "M_galv", segs=10)
    BA.light("spot", (x1 + 0.3, ytop - 2.5, CEIL + 5.0), (1.0, 0.68, 0.38), 900, 14.0, spot_deg=95)
    BA.light("point", (0, ytop + 1.0, CEIL + 1.2), (0.8, 0.85, 1.0), 25, 6.0)
    marker("STREET", (0, ytop - 1.0, CEIL + 4.0))
    for i in range(6):
        BA.drip((x0 + 0.1, -4.0 - 0.05, CEIL - 0.06), (x1 - 0.1, -4.0 - 0.05, CEIL - 0.06))

def shutter(BSh):
    """The exit shutter (separate object 'Shutter': Unity raises it on clear). Slats facing the room."""
    BA.CTX.update(grime=0.7, rust=0.5)
    for i in range(18):
        z = i * 0.15
        BA.box(BSh, -1.6, 1.6, -0.02, 0.03, z, z + 0.14, "M_shutter", faces=None)
    BA.box(BSh, -1.6, 1.6, -0.03, 0.05, 0, 0.06, "VP_trim")
    BA.box(BSh, -0.25, 0.25, 0.03, 0.06, 0.7, 0.76, "VP_chrome")

def board(B, BL):
    """The order board above row B: dark LED backplate (Unity writes the text)."""
    fr = F_NORTH
    fr.bbox(B, 6.6, 9.4, 2.35, 3.05, 0.02, 0.16, "VP_trim", bev=0.015)
    fr.box(B, 6.7, 9.3, 2.43, 2.97, 0.16, 0.165, "VP_led_back")
    c = fr.p(8.0, 2.7, 0.17)
    marker("BOARD", c); marker("BOARD_f", c + fr.n)

def dressing(B, BL, BD):
    # shops on the free wall stretches
    shuttered_shop(B, F_WEST, 0.8, 4.6, 1); shuttered_shop(B, F_WEST, 9.6, 13.4, 0, rust=True)
    shuttered_shop(B, F_EAST, 0.6, 4.4, 3); shuttered_shop(B, F_EAST, 9.6, 13.4, 4)
    shuttered_shop(B, F_NORTH, 0.6, 5.8, 2, rust=True); shuttered_shop(B, F_NORTH, 10.2, 15.4, 5)
    # south wall: mall sign above the exit (inside), posters, exit sign
    sign(BL, F_SOUTH, 8.0, 2.88, "sign_exit", 0.9, o=0.12, depth=0.05)
    sign(B, F_SOUTH, 3.6, 1.9, "sign_mall", 3.2, o=0.0, depth=0.04)
    for i, uu in enumerate((11.2, 12.0, 0.9, 5.8)):
        sign(B, F_SOUTH, uu, 1.05, f"poster_{i}", 0.5, o=0.0, depth=0.004)
    BA.light("point", F_SOUTH.p(8.0, 2.7, 0.5), (0.4, 1.0, 0.55), 6, 2.5)
    # zone signs hung in front of each row; rest-corner sign on the east pillar
    hanging_sign(B, BL, -6.0, 7.0, "zone_A", 0.4, (1, 0, 0))
    hanging_sign(B, BL, -2.9, 12.4, "zone_B", 0.4, (0, -1, 0))
    hanging_sign(B, BL, 6.0, 7.0, "zone_C", 0.4, (-1, 0, 0))
    sign(B, BA.Frame((3.95, 7.35, 0), (-1, 0, 0), (0, 1, 0)), 0.35, 2.0, "sign_rest", 0.66, o=0.0, depth=0.02)
    sign(B, BA.Frame((3.25, 6.65, 0), (1, 0, 0), (0, -1, 0)), 0.35, 1.5, "poster_3", 0.5, o=0.0, depth=0.004)
    sign(B, BA.Frame((-3.25, 7.35, 0), (-1, 0, 0), (0, 1, 0)), 0.35, 1.5, "poster_2", 0.5, o=0.0, depth=0.004)
    # benches, bins, buckets, cones, boxes, hazard strip under the leak
    bench(B, 0, 6.75); bench(B, 0, 7.25, yaw=math.pi)
    recycle_bins(B, F_WEST, 4.35); recycle_bins(B, F_EAST, 4.35); recycle_bins(B, F_NORTH, 9.75)
    bucket(B, -4.4, 10.1); cone(B, 4.4, 3.9); cone(B, 5.2, 3.3)
    cardboard(B, 6.9, 12.9, 0.3); cardboard(B, -7.0, 1.1, -0.2)
    BA.box(B, -1.2, 1.2, 0.25, 0.31, 0.0, 0.004, "VND_atlas", faces={"top": ("VND_atlas", arect("hazard"))})
    # a fallen ceiling panel
    X = BA.Xf(B, BA.XM(5.3, 4.1, 0.02, 0.4, roll=0.08))
    BA.box(X, -0.3, 0.3, -0.3, 0.3, 0, 0.015, "VP_ceiling")
    # floor grime decals around the machines and the leaks
    if BD is not None:
        names = [k for k in BA.DECALS if k.startswith("stain")]
        for (x, y) in [(-6.9, 6.9), (0, 12.9), (6.9, 6.9)] + [(lx, ly) for lx, ly in LEAKS]:
            rc = BA.DECALS[R.choice(names)]["rect"]; s = R.uniform(1.0, 1.6); a = R.uniform(0, 3.1)
            ca, sa = math.cos(a), math.sin(a)
            pts = [(x + ca * u - sa * v, y + sa * u + ca * v, 0.004) for u, v in ((-s / 2, -s / 2), (s / 2, -s / 2), (s / 2, s / 2), (-s / 2, s / 2))]
            BA.quad(BD, *pts, "M_decal", rc, col=(0.6, 0, 0, 1))

# ================================================================ build + export
def spawns():
    for i in range(6):
        row, c = i // 3, i % 3
        p = Vector(((c - 1) * 0.95 + (0.45 if row else 0), 1.7 + row * 1.0, 0.0))
        marker(f"SP_{i}", p); marker(f"SP_{i}_f", p + Vector((0, 1, 0)))
    marker("EXIT", (0, 0.0, 0)); marker("EXIT_f", (0, 1.0, 0))

def build():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    BA.compute_sign_colors()
    col = bpy.data.collections.new("Vending"); bpy.context.scene.collection.children.link(col)
    B = VB("Room"); BF = VB("Floor"); BC = VB("Ceiling"); BL = VB("Lit"); BLF = VB("LampFlicker"); BS = VB("Stairs"); BSh = VB("Shutter"); BP = VB("Props")
    BD = VB("Decals"); BA.DEC = BD; BA.CONES = VB("LightCones"); BA.DETAIL = 1
    machines = [VB(f"Machine_{k}") for k in range(9)]
    room(B, BF, BC); troffers(BC, BL, BLF)
    for k in range(9): machine(machines[k], k)
    stairs(BS); shutter(BSh); board(B, BL); vent_panel(B, BL); dressing(BP, BL, BD); spawns()
    builders = [B, BF, BC, BL, BLF, BS, BSh, BP, BD, BA.CONES] + machines
    objs = [b.build(col) for b in builders]
    objs = [o for o in objs if o is not None]
    # markers + lights + drips as empties
    lights = {}
    for i, l in enumerate(BA.LIGHTS):
        nm = f"LT_{i:03d}"; lights[nm] = l; MARKERS[nm] = l["pos"]
    for i, (p0, p1) in enumerate(BA.DRIPS):
        MARKERS[f"DR_{i:03d}a"] = list(p0); MARKERS[f"DR_{i:03d}b"] = list(p1)
    for nm, p in MARKERS.items():
        e = bpy.data.objects.new(nm, None); e.location = p; e.empty_display_size = 0.1; col.objects.link(e)
    tris = sum(b.tris() for b in builders)
    print(f"BUILD vending objects={len(objs)} tris={tris} lights={len(BA.LIGHTS)} drips={len(BA.DRIPS)} markers={len(MARKERS)}")
    print("BUILD per-object tris:", {b.name: b.tris() for b in builders})
    return objs, lights

BA.CAMS.update({
    "entry": ((0.0, 1.2, 1.62), (88, 0, 0), 22),
    "rowA": ((-4.2, 5.2, 1.6), (86, 0, 62), 24),
    "rowB": ((0.6, 8.6, 1.6), (88, 0, 4), 24),
    "machine": ((-5.6, 7.3, 1.45), (84, 0, 92), 30),
    "back": ((0.5, 12.8, 2.2), (78, 0, 180), 20),
})

def export(lights):
    os.makedirs(EXPORT, exist_ok=True)
    fbx = os.path.join(EXPORT, "Vending.fbx")
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=False, object_types={"MESH", "EMPTY"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
                             bake_space_transform=True, mesh_smooth_type="FACE", use_mesh_modifiers=True,
                             path_mode="STRIP", embed_textures=False, add_leaf_bones=False, colors_type="SRGB")
    json.dump(lights, open(os.path.join(EXPORT, "Vending_lights.json"), "w"), indent=1)
    json.dump(MARKERS, open(os.path.join(EXPORT, "Vending_markers.json"), "w"), indent=1)
    print("EXPORTED", fbx)

if __name__ == "__main__":
    import time
    t0 = time.time()
    objs, lights = build()
    print(f"build took {time.time() - t0:.1f} s")
    if "--export" in argv: export(lights)
    if BA.arg("--render"):
        cams = BA.arg("--cam", "entry").split(",")
        for i, c in enumerate(cams):
            BA.preview(BA.arg("--render").replace("{cam}", c), c, BA.arg("--res", "960x540"), int(BA.arg("--samples", 24)), setup=(i == 0))
