"""THE LEDGER (台帳, Masks III) — the back office of 宵越質店 Yoigoshi Pawn & Loan, after hours. Procedural + CC0 props.

Run headless through the lock (docs/ARCHITECTURE.md):
  python -I tools/with_lock.py blender -- blender -b --python tools/blender/build_ledger.py -- --export
Needs: python -I tools/blender/build_ledger_assets.py first (textures, Poly Haven glTF props, art/generated/ledger/*).
Imports tools/blender/build_alley.py READ-ONLY for its primitives (Builder, box, bbox, cylinder, tube, quad, light).

Layout (Blender: X right, Y toward the vault, Z up; metres). Room x -5..5, y -3.5..3.5, ceiling 3.2.
  back wall (y +3.5): round vault door (hinge on the right), the 3-drum counter + lamps above it, total plate to the right,
                      ledger bookcase on the left, service hatch on the frame;   vault interior behind (y 3.6..5.2)
  left wall (x -5):   safety-deposit wall (12 boxes + the double-lock box), calendar, clock, coat rack by the door
  right wall (x +5):  two frosted windows (rain), pawn counter with pawned goods + cash register
  centre:             the clerk's desk (ledger, abacus, banker's lamp, bell, loupe, spike, drawer), bin
  front-right:        raised tatami nook behind shōji (NPC places), front-left: entrance + noren, chalkboard (the board)
Writes art/export/ledger/Ledger.fbx (+ Ledger_lights.json, Ledger_markers.json). Empties: SP_0..5, NPC_0..3, Desk, Bell,
Loupe, Board, EV_*, BX_00..11, BX_Double, TargetText, VaultLight, LT_###. Moving parts (origin = pivot): VaultDoor (hinge)
> VaultWheel, VaultBolt_0..2; CounterDrum_0..2 (axle = local X); BoxDoor_00..12 (hinge = local Z); BellHammer;
LampOver/LampShort/LampOpen. COL_* = collision boxes (renderers removed in Unity).
"""
import bpy, math, random, json, os, sys
from mathutils import Vector, Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import build_alley as BA   # read-only use of the visuals owner's primitives

ROOT = BA.ROOT
GEN = os.path.join(ROOT, "art", "generated", "ledger")
MODELS = os.path.join(ROOT, "art", "models", "polyhaven")
EXPORT = os.path.join(ROOT, "art", "export", "ledger")
argv = BA.argv
R = random.Random(int(BA.arg("--seed", 3)))

LPAL = {k: tuple(v) for k, v in json.load(open(os.path.join(GEN, "ledger_palette.json"), encoding="utf-8")).items()}
SIGNS = json.load(open(os.path.join(GEN, "ledger_signs.json"), encoding="utf-8"))

def srect(name):
    x, y, w, h = SIGNS["rects"][name]
    W, H = SIGNS["size"]
    return (x / W, 1 - (y + h) / H, (x + w) / W, 1 - y / H)

# ---------------------------------------------------------------- materials (names = Unity materials; see LedgerBuilder.cs)
BA.MATDEF.update({
    "L_floor":    {"tex": "old_wood_floor", "tile": 1.6, "grime": 0.5},
    "L_wainscot": {"tex": "dark_paneled_wood", "tile": 1.4, "grime": 0.4},
    "L_plaster":  {"tex": "worn_cracked_plaster", "tile": 1.8, "grime": 0.6, "tint": [0.86, 0.8, 0.7]},
    "L_ceiling":  {"tex": "worn_cracked_plaster", "tile": 2.2, "grime": 0.7, "tint": [0.55, 0.5, 0.45]},
    "L_beam":     {"tex": "dark_wood", "tile": 1.0, "grime": 0.4},
    "L_desk":     {"tex": "lacquered_cherry_wood", "tile": 1.0, "grime": 0.3},
    "L_counter":  {"tex": "wood_table_worn", "tile": 0.7, "grime": 0.4},
    "L_vault":    {"tex": "green_metal_rust", "tile": 1.2, "grime": 0.5, "rust": 0.6},
    "L_leather":  {"tex": "brown_leather", "tile": 0.4, "grime": 0.3},
    "L_tatami":   {"tex": "tatami_mat", "tile": 1.8, "grime": 0.3},
    "L_books":    {"tex": "book_pattern", "tile": 0.6, "grime": 0.3},
    "L_spines":   {"color": [0.3, 0.2, 0.15]}, "L_pages": {"color": [0.85, 0.8, 0.7]}, "L_signs": {"color": [0.7, 0.6, 0.4]},
    "L_digits":   {"color": [0.1, 0.1, 0.1]}, "L_washi": {"color": [0.9, 0.86, 0.78], "emit": [1, 0.75, 0.45], "emit_strength": 0.6},
    "L_frost":    {"color": [0.3, 0.35, 0.45], "emit": [0.3, 0.38, 0.55], "emit_strength": 0.8},
    "L_ticket":   {"color": [0.85, 0.8, 0.7]},
    "L_lamp":     {"color": [0.3, 0.05, 0.04], "emit": [1, 0.1, 0.05], "emit_strength": 0.2},
    "L_bulb":     {"color": [1, 0.9, 0.7], "emit": [1, 0.75, 0.45], "emit_strength": 6.0},
    "L_lampglass": {"color": [0.1, 0.35, 0.2], "emit": [0.4, 1.0, 0.6], "emit_strength": 0.4},
    "L_palette":  {"color": [0.5, 0.5, 0.5]},
    "L_collision": {"color": [1, 0, 1]},
})

CEIL = 3.2
X0, X1, Y0, Y1 = -5.0, 5.0, -3.5, 3.5

class LB(BA.Builder):
    """Builder with this room's palette (LPAL names -> L_palette swatches) and dry interior masks (A = 0: no rain)."""
    def face(self, pts, mat, uvs=None, col=None, wear=False):
        n = len(pts)
        if n < 3: return
        src = mat
        if mat in LPAL:
            uvs = [LPAL[mat]] * n; mat = "L_palette"
        elif uvs is None:
            uvs = BA.world_uv(pts, mat)
        if col is None:
            d = BA.MATDEF.get(src, {})
            g = min(1.0, 0.55 * d.get("grime", 0.4))
            ru = 0.5 * d.get("rust", 0.0)
            if wear and d.get("rust", 0) > 0: ru = max(ru, 0.6)
            cc = [[g, 0.0, min(1.0, ru), 0.0] for _ in pts]
        else:
            cc = [list(col) for _ in pts]
        base = len(self.verts)
        self.verts.extend(tuple(float(c) for c in p) for p in pts)
        self.faces.append(tuple(range(base, base + n)))
        self.uvs.append(uvs); self.mats.append(mat); self.cols.append(cc)

MARKERS = {}
def marker(name, p): MARKERS[name] = [float(p[0]), float(p[1]), float(p[2])]

def panel(B, c, n, w, h, mat, rect=None):
    """Upright quad centred at c facing n (unit, horizontal or vertical), w along its right, h along its up."""
    c, n = Vector(c), Vector(n).normalized()
    if abs(n.z) > 0.9:          # lying flat, read from the room's entrance side (up = +y)
        r = Vector((1, 0, 0)) if n.z > 0 else Vector((-1, 0, 0)); u = Vector((0, 1, 0))
    else:                       # upright: r = viewer's right (view direction x up), u = up  =>  r x u = n
        u = Vector((0, 0, 1)); r = (-n).cross(u).normalized()
    p0 = c - r * w / 2 - u * h / 2; p1 = c + r * w / 2 - u * h / 2
    p2 = c + r * w / 2 + u * h / 2; p3 = c - r * w / 2 + u * h / 2
    BA.quad(B, p0, p1, p2, p3, mat, rect)

def hcyl(B, c, axis, r, length, mat, segs=12, caps=True, rect=None, v0=0.0, vsign=1.0):
    """Cylinder along a horizontal/any axis centred at c. rect maps (u along the axis, v around)."""
    c, a = Vector(c), Vector(axis).normalized()
    ref = Vector((0, 0, 1)) if abs(a.z) < 0.9 else Vector((1, 0, 0))
    s = a.cross(ref).normalized(); t = a.cross(s).normalized()
    ring = lambda off: [c + a * off + (s * math.cos(2 * math.pi * k / segs) + t * math.sin(2 * math.pi * k / segs)) * r for k in range(segs + 1)]
    r0, r1 = ring(-length / 2), ring(length / 2)
    for k in range(segs):
        pts = [r0[k], r1[k], r1[k + 1], r0[k + 1]]
        uv = None
        if rect:
            u0, vv0, u1, vv1 = rect
            va, vb = v0 + vsign * k / segs, v0 + vsign * (k + 1) / segs
            uv = [(u0, va), (u1, va), (u1, vb), (u0, vb)]
        mid = (pts[0] + pts[2]) / 2
        out = (mid - (c + a * a.dot(mid - c)))
        if (pts[1] - pts[0]).cross(pts[2] - pts[0]).dot(out) < 0:
            pts = list(reversed(pts)); uv = list(reversed(uv)) if uv else None
        B.face(pts, mat, uv)
    if caps:
        for rr, sg in ((r0, -1), (r1, 1)):
            pts = rr[:segs]
            if (pts[1] - pts[0]).cross(pts[2] - pts[0]).dot(a * sg) < 0: pts = list(reversed(pts))
            B.face(pts, mat)

def ring_hole(B, c, n, hw, hh, rad, mat, segs=32):
    """A square plate (half sizes hw, hh) with a round hole of radius rad, facing n (horizontal)."""
    c, n = Vector(c), Vector(n).normalized()
    up = Vector((0, 0, 1)); r = (-n).cross(up).normalized()
    for k in range(segs):
        a0, a1 = 2 * math.pi * k / segs, 2 * math.pi * (k + 1) / segs
        def sq(a):
            dx, dz = math.cos(a), math.sin(a)
            s = min(hw / max(1e-6, abs(dx)), hh / max(1e-6, abs(dz)))
            return c + r * dx * s + up * dz * s
        def ci(a): return c + r * math.cos(a) * rad + up * math.sin(a) * rad
        pts = [ci(a0), sq(a0), sq(a1), ci(a1)]
        if (pts[1] - pts[0]).cross(pts[2] - pts[0]).dot(n) < 0: pts = list(reversed(pts))
        B.face(pts, mat)
        # square corners: add the corner triangle when a segment crosses a corner
    for sx in (-1, 1):
        for sz in (-1, 1):
            corner = c + r * sx * hw + up * sz * hh
            a = math.atan2(sz * hh, sx * hw)
            k = int(((a % (2 * math.pi)) / (2 * math.pi)) * segs)
            a0, a1 = 2 * math.pi * k / segs, 2 * math.pi * (k + 1) / segs
            def sq(a):
                dx, dz = math.cos(a), math.sin(a)
                s = min(hw / max(1e-6, abs(dx)), hh / max(1e-6, abs(dz)))
                return c + r * dx * s + up * dz * s
            tri = [sq(a0), corner, sq(a1)]
            if (tri[1] - tri[0]).cross(tri[2] - tri[0]).dot(n) < 0: tri = list(reversed(tri))
            B.face(tri, mat)

def build_pivot(b, col, pivot, parent=None):
    ob = b.build(col)
    if ob is None: return None
    pv = Vector(pivot)
    ob.data.transform(Matrix.Translation(-pv))
    ob.location = pv
    if parent is not None:
        bpy.context.view_layer.update()
        ob.parent = parent
        ob.matrix_parent_inverse = parent.matrix_world.inverted()
    return ob

# ================================================================ room shell
VAULT_C = Vector((0.0, 3.08, 1.22)); VAULT_R = 1.0
FRAME_HW, FRAME_HH = 1.45, 1.38           # vault surround half sizes (centre at VAULT_C)
WIN = [(-0.55, 0.65), (1.55, 2.75)]       # right-wall window spans (y)
WIN_Z = (1.0, 2.3)
DOOR_X = (-3.95, -2.95)                    # entrance in the front wall
NOOK = (2.4, X1, Y0, -1.35, 0.35)          # x0, x1, y0, y1, height

def room(B, BF, BC, COL):
    # floor
    st = 1.0
    for i in range(10):
        for j in range(7):
            x0, y0 = X0 + i * st, Y0 + j * st
            BF.face([(x0, y0, 0), (x0 + st, y0, 0), (x0 + st, y0 + st, 0), (x0, y0 + st, 0)], "L_floor")
    BA.box(COL, X0 - 0.5, X1 + 0.5, Y0 - 0.5, 5.4, -0.3, 0.0, "L_collision")
    # ceiling + beams
    BC.face([(X0, Y0, CEIL), (X0, Y1, CEIL), (X1, Y1, CEIL), (X1, Y0, CEIL)], "L_ceiling")
    for y in (-2.2, -0.2, 1.8):
        BA.bbox(BC, X0, X1, y - 0.11, y + 0.11, CEIL - 0.24, CEIL, "L_beam", bev=0.015)

    def wall_x(x, y0, y1, z0, z1, nx):
        """Wall at x facing nx (+1/-1); wainscot to 1.0 m, plaster above."""
        for (za, zb, m) in ((z0, min(z1, 1.0), "L_wainscot"), (max(z0, 1.0), z1, "L_plaster")):
            if zb <= za: continue
            pts = [(x, y0, za), (x, y1, za), (x, y1, zb), (x, y0, zb)]
            if nx < 0: pts = list(reversed(pts))
            B.face(pts if nx > 0 else pts, m)
    def wall_y(y, x0, x1, z0, z1, ny):
        for (za, zb, m) in ((z0, min(z1, 1.0), "L_wainscot"), (max(z0, 1.0), z1, "L_plaster")):
            if zb <= za: continue
            pts = [(x0, y, za), (x1, y, za), (x1, y, zb), (x0, y, zb)]
            if ny > 0: pts = list(reversed(pts))
            B.face(pts, m)
    # left wall (faces +x)
    wall_x(X0, Y0, Y1, 0, CEIL, 1)
    # right wall (faces -x) with window holes
    ys = [Y0] + [v for w in WIN for v in w] + [Y1]
    for k in range(0, len(ys) - 1):
        a, b = ys[k], ys[k + 1]
        if k % 2 == 0: wall_x(X1, a, b, 0, CEIL, -1)
        else:
            wall_x(X1, a, b, 0, WIN_Z[0], -1); wall_x(X1, a, b, WIN_Z[1], CEIL, -1)
    # front wall (faces +y) with the entrance
    wall_y(Y0, X0, DOOR_X[0], 0, CEIL, 1); wall_y(Y0, DOOR_X[1], X1, 0, CEIL, 1); wall_y(Y0, DOOR_X[0], DOOR_X[1], 2.2, CEIL, 1)
    # back wall (faces -y) around the vault surround
    fx0, fx1, fz1 = VAULT_C.x - FRAME_HW, VAULT_C.x + FRAME_HW, VAULT_C.z + FRAME_HH
    wall_y(Y1, X0, fx0, 0, CEIL, -1); wall_y(Y1, fx1, X1, 0, CEIL, -1); wall_y(Y1, fx0, fx1, fz1, CEIL, -1)
    # skirting + picture rail
    for (a, b, c, d) in ((X0, X0 + 0.02, Y0, Y1), (X1 - 0.02, X1, Y0, Y1), (X0, X1, Y0, Y0 + 0.02), (X0, X1, Y1 - 0.02, Y1)):
        BA.box(B, a, b, c, d, 0, 0.1, "skirting")
        BA.box(B, a, b, c, d, 1.0, 1.04, "wood_dark")
    # collision walls
    BA.box(COL, X0 - 0.3, X0, Y0, Y1, 0, CEIL, "L_collision"); BA.box(COL, X1, X1 + 0.3, Y0, Y1, 0, CEIL, "L_collision")
    BA.box(COL, X0, X1, Y0 - 0.3, Y0, 0, CEIL, "L_collision"); BA.box(COL, X0, X1, Y1, Y1 + 0.3, 0, CEIL, "L_collision")

def windows(B, BG):
    for (a, b) in WIN:
        z0, z1 = WIN_Z
        # deep reveal + frame + mullions (glass slightly inside)
        BA.box(B, X1 - 0.02, X1 + 0.25, a, b, z0 - 0.06, z0, "wood_mid")
        BA.box(B, X1 - 0.08, X1, a - 0.04, b + 0.04, z0 - 0.1, z0 - 0.04, "wood_dark")     # sill
        for (ya, yb) in ((a, a + 0.06), (b - 0.06, b), ((a + b) / 2 - 0.025, (a + b) / 2 + 0.025)):
            BA.box(B, X1 + 0.04, X1 + 0.12, ya, yb, z0, z1, "wood_dark")
        for zz in (z0, (z0 + z1) / 2, z1 - 0.06):
            BA.box(B, X1 + 0.04, X1 + 0.12, a, b, zz, zz + 0.05, "wood_dark")
        for (ya, yb) in ((a, a + 0.02), (b - 0.02, b)):
            BA.box(B, X1, X1 + 0.25, ya, yb, z0, z1, "wood_mid")
        BA.box(B, X1, X1 + 0.25, a, b, z1, z1 + 0.02, "wood_mid")
        BG.face([(X1 + 0.1, b, z0), (X1 + 0.1, a, z0), (X1 + 0.1, a, z1), (X1 + 0.1, b, z1)], "L_frost",
                [((b - a) / 1.2, 0), (0, 0), (0, (z1 - z0) / 1.2), ((b - a) / 1.2, (z1 - z0) / 1.2)])
        BA.light("area", (X1 - 0.15, (a + b) / 2, (z0 + z1) / 2), (0.45, 0.55, 0.9), 26, 4.0, None, (-1, 0, 0))

# ================================================================ vault wall
def vault(B, col, BV, COL):
    c = VAULT_C
    fy = c.y            # surround front plane
    # surround (thick steel frame with the round opening)
    ring_hole(B, (c.x, fy, c.z), (0, -1, 0), FRAME_HW, FRAME_HH, VAULT_R + 0.06, "L_vault")
    for sx in (-1, 1):
        x = c.x + sx * FRAME_HW
        pts = [(x, fy, 0), (x, Y1, 0), (x, Y1, c.z + FRAME_HH), (x, fy, c.z + FRAME_HH)]
        B.face(pts if sx > 0 else list(reversed(pts)), "L_vault")
    pts = [(c.x - FRAME_HW, fy, c.z + FRAME_HH), (c.x + FRAME_HW, fy, c.z + FRAME_HH), (c.x + FRAME_HW, Y1, c.z + FRAME_HH), (c.x - FRAME_HW, Y1, c.z + FRAME_HH)]
    B.face(pts, "L_vault")
    # brass trim ring + rivets
    BA.ring(B, (c.x, fy - 0.01, c.z), (0, -1, 0), VAULT_R + 0.1, 0.025, "brass_dark", segs=40, sides=6)
    for k in range(16):
        a = 2 * math.pi * k / 16
        p = (c.x + math.cos(a) * (VAULT_R + 0.24), fy - 0.01, c.z + math.sin(a) * (VAULT_R + 0.24))
        BA.disc(B, p, (0, -1, 0), 0.022, "brass", segs=6)
    # tunnel through the wall + the vault chamber
    hcyl(BV, (c.x, (fy + 3.62) / 2, c.z), (0, 1, 0), VAULT_R + 0.06, 3.62 - fy, "steel_dark", segs=32, caps=False)
    # flip tunnel normals inward
    for i, f in enumerate(BV.faces):
        BV.faces[i] = tuple(reversed(f)); BV.uvs[i] = list(reversed(BV.uvs[i])); BV.cols[i] = list(reversed(BV.cols[i]))
    vx0, vx1, vy0, vy1, vz1 = -1.5, 1.5, 3.62, 5.2, 2.6
    ring_hole(BV, (c.x, vy0, c.z), (0, 1, 0), 1.5, 1.3, VAULT_R + 0.06, "steel_dark")
    BV.face([(vx0, vy0, 0), (vx0, vy1, 0), (vx1, vy1, 0), (vx1, vy0, 0)][::-1], "steel_dark")
    BV.face([(vx0, vy0, vz1), (vx0, vy1, vz1), (vx1, vy1, vz1), (vx1, vy0, vz1)], "steel_dark")
    BV.face([(vx0, vy1, 0), (vx1, vy1, 0), (vx1, vy1, vz1), (vx0, vy1, vz1)], "L_vault")            # back, faces -y
    BV.face([(vx0, vy0, 0), (vx0, vy1, 0), (vx0, vy1, vz1), (vx0, vy0, vz1)], "L_vault")            # left, faces +x
    BV.face([(vx1, vy0, 0), (vx1, vy1, 0), (vx1, vy1, vz1), (vx1, vy0, vz1)][::-1], "L_vault")      # right, faces -x
    BV.face([(vx0, vy0, vz1), (vx1, vy0, vz1), (vx1, vy0, c.z + 1.3), (vx0, vy0, c.z + 1.3)], "steel_dark")  # band above the plate
    # vault contents: shelves of cash bundles, gold, ledgers, a strongbox
    for z in (0.5, 1.1, 1.7):
        BA.box(BV, -1.4, 1.4, 4.9, 5.18, z - 0.03, z, "steel")
        for k in range(9):
            x = -1.3 + k * 0.3
            kind = R.random()
            if kind < 0.45: BA.box(BV, x, x + 0.16, 4.95, 5.12, z, z + 0.08 + R.random() * 0.12, "cash")
            elif kind < 0.7: BA.box(BV, x, x + 0.2, 4.97, 5.1, z, z + 0.05, "gold")
            else: BA.box(BV, x, x + 0.08, 4.92, 5.15, z, z + 0.26, "lacquer_red")
    BA.bbox(BV, -0.4, 0.4, 4.1, 4.6, 0, 0.5, "steel", bev=0.02)
    marker("VaultLight", (0, 4.4, 2.3))
    BA.box(COL, -1.6, 1.6, 5.2, 5.4, 0, 2.6, "L_collision")
    # threshold collision (the door closed)
    BA.box(COL, c.x - FRAME_HW, c.x + FRAME_HW, fy - 0.3, fy, 0, c.z + FRAME_HH, "L_collision")
    # service hatch (EV_Hatch) on the right of the frame
    hx, hz = c.x + 1.2, 0.5
    BA.bbox(B, hx - 0.16, hx + 0.16, fy - 0.02, fy, hz - 0.13, hz + 0.13, "brass_dark", bev=0.006)
    BA.disc(B, (hx, fy - 0.025, hz + 0.05), (0, -1, 0), 0.02, "steel_dark", segs=8)
    marker("EV_Hatch", (hx, fy - 0.1, hz))

def vault_door(col):
    """Door (pivot: hinge on the right of the opening), wheel and bolts as children."""
    c = VAULT_C
    D = LB("VaultDoor")
    y0, y1 = c.y - 0.34, c.y - 0.02
    hcyl(D, (c.x, (y0 + y1) / 2, c.z), (0, 1, 0), VAULT_R, y1 - y0, "L_vault", segs=40)
    # stepped face + brass rings
    hcyl(D, (c.x, y0 - 0.03, c.z), (0, 1, 0), VAULT_R * 0.82, 0.06, "steel", segs=36)
    BA.ring(D, (c.x, y0 - 0.005, c.z), (0, -1, 0), VAULT_R * 0.93, 0.02, "brass", segs=40, sides=5)
    BA.ring(D, (c.x, y0 - 0.065, c.z), (0, -1, 0), VAULT_R * 0.45, 0.018, "brass", segs=32, sides=5)
    # brass name plate (宵越質店) above the wheel
    panel(D, (c.x, y0 - 0.064, c.z + 0.6), (0, -1, 0), 0.7, 0.11, "L_signs", srect("vault_plate"))
    # dial (combination) left of centre
    hcyl(D, (c.x - 0.42, y0 - 0.08, c.z + 0.05), (0, 1, 0), 0.09, 0.04, "chrome", segs=16)
    # hinge barrels (on the right)
    for z in (c.z - 0.55, c.z + 0.55):
        BA.cylinder(D, c.x + VAULT_R + 0.03, c.y - 0.12, z - 0.18, z + 0.18, 0.06, 0.06, "steel_dark", segs=10)
    hinge = (c.x + VAULT_R + 0.03, c.y - 0.12, c.z)
    door = build_pivot(D, col, hinge)
    W = LB("VaultWheel")
    wc = Vector((c.x, y0 - 0.16, c.z))
    BA.ring(W, wc, (0, -1, 0), 0.26, 0.022, "brass", segs=28, sides=6)
    hcyl(W, wc, (0, 1, 0), 0.06, 0.05, "brass", segs=12)
    for k in range(6):
        a = 2 * math.pi * k / 6
        BA.tube(W, [wc, wc + Vector((math.cos(a) * 0.26, 0, math.sin(a) * 0.26))], 0.014, "brass", sides=5)
        BA.tube(W, [wc + Vector((math.cos(a) * 0.26, 0, math.sin(a) * 0.26)), wc + Vector((math.cos(a) * 0.3, -0.03, math.sin(a) * 0.3))], 0.02, "brass_dark", sides=5)
    BA.tube(W, [wc + Vector((0, 0.13, 0)), wc], 0.03, "steel_dark", sides=8)
    build_pivot(W, col, wc, door)
    for k, z in enumerate((c.z - 0.45, c.z, c.z + 0.45)):
        Bo = LB(f"VaultBolt_{k}")
        x = c.x - math.sqrt(max(0.0, VAULT_R ** 2 - (z - c.z) ** 2)) + 0.04
        hcyl(Bo, (x - 0.06, c.y - 0.18, z), (1, 0, 0), 0.04, 0.2, "chrome", segs=10)
        build_pivot(Bo, col, (x - 0.06, c.y - 0.18, z), door)
    return door

# ================================================================ counter (3 drums + lamps) above the vault
def counter(B, col):
    c = VAULT_C
    zt = c.z + FRAME_HH
    hx0, hx1, hz0, hz1, hy0, hy1 = -1.0, 1.0, zt + 0.02, zt + 0.46, c.y - 0.2, c.y
    wx0, wx1, wz0, wz1 = -0.24, 0.24, hz0 + 0.1, hz0 + 0.28
    # housing: front with a window, sides, top
    for (a, b, d, e) in ((hx0, wx0, hz0, hz1), (wx1, hx1, hz0, hz1), (wx0, wx1, hz0, wz0), (wx0, wx1, wz1, hz1)):
        B.face([(a, hy0, d), (b, hy0, d), (b, hy0, e), (a, hy0, e)], "lacquer_black")
    BA.box(B, hx0, hx1, hy0, hy1, hz1, hz1 + 0.02, "brass_dark")
    BA.box(B, hx0, hx1, hy0, hy1, hz0 - 0.02, hz0, "brass_dark")
    for sx, x in ((-1, hx0), (1, hx1)):
        pts = [(x, hy0, hz0), (x, hy1, hz0), (x, hy1, hz1), (x, hy0, hz1)]
        B.face(pts if sx > 0 else list(reversed(pts)), "lacquer_black")
    BA.box(B, wx0, wx1, hy0 + 0.18, hy0 + 0.2, wz0, wz1, "recess")
    # window bezel
    for (a, b, d, e) in ((wx0 - 0.02, wx1 + 0.02, wz0 - 0.02, wz0), (wx0 - 0.02, wx1 + 0.02, wz1, wz1 + 0.02),
                         (wx0 - 0.02, wx0, wz0, wz1), (wx1, wx1 + 0.02, wz0, wz1)):
        BA.box(B, a, b, hy0 - 0.015, hy0, d, e, "brass")
    # drums (pivot = axle centre; local X = axle); digit 0 faces the room at rest
    dz = (wz0 + wz1) / 2
    for k, x in enumerate((-0.15, 0.0, 0.15)):
        Dm = LB(f"CounterDrum_{k}")
        # front (toward the room) = digit 0 centre (v 0.95); v falls going down the front so the digits stand upright
        hcyl(Dm, (x, hy0 + 0.07, dz), (1, 0, 0), 0.1, 0.12, "L_digits", segs=20, rect=(0, 0, 1, 1), v0=0.95, vsign=-1.0)
        build_pivot(Dm, col, (x, hy0 + 0.07, dz))
    marker("Counter", (0, hy0 - 0.05, dz))
    # lamps 多 (over) / 少 (short) on the left, 開 (open) on the right, labels under them
    lamps = {}
    for name, x, rk in (("LampOver", -0.72, "lamp_o"), ("LampShort", -0.46, "lamp_s"), ("LampOpen", 0.6, "lamp_k")):
        L = LB(name)
        hcyl(L, (x, hy0 - 0.02, hz0 + 0.3), (0, 1, 0), 0.075, 0.05, "L_lamp", segs=14)
        BA.ring(B, (x, hy0 - 0.005, hz0 + 0.3), (0, -1, 0), 0.08, 0.012, "brass", segs=14, sides=4)
        panel(B, (x, hy0 - 0.004, hz0 + 0.12), (0, -1, 0), 0.14, 0.11, "L_signs", srect(rk))
        lamps[name] = build_pivot(L, col, (x, hy0 - 0.02, hz0 + 0.3))
    if True:
        x = 0.82
        panel(B, (x, hy0 - 0.004, hz0 + 0.12), (0, -1, 0), 0.14, 0.11, "L_signs", srect("lamp_k"))
    BA.light("point", (0, hy0 - 0.4, hz0 + 0.2), (1.0, 0.75, 0.45), 6, 1.6)
    # the total plate (right of the vault): enamel label + black field where the live number is drawn
    px, pz = 2.15, 1.65
    panel(B, (px, Y1 - 0.012, pz + 0.14), (0, -1, 0), 0.8, 0.3, "L_signs", srect("target_plate"))
    panel(B, (px, Y1 - 0.012, pz - 0.14), (0, -1, 0), 0.8, 0.26, "lacquer_black")
    BA.box(B, px - 0.43, px + 0.43, Y1 - 0.01, Y1, pz - 0.3, pz + 0.32, "brass_dark")
    marker("TargetText", (px, Y1 - 0.03, pz - 0.14))
    marker("TargetText_f", (px, Y1 - 1.0, pz - 0.14))
    BA.light("point", (px, Y1 - 0.5, pz + 0.55), (1.0, 0.8, 0.55), 5, 1.4)

# ================================================================ deposit-box wall (left)
BOX_W, BOX_H = 0.66, 0.46
def deposit_wall(B, col, COL):
    x = X0 + 0.45
    ya, yb, za, zb = -1.0, 2.6, 0.25, 2.05
    BA.bbox(B, X0, x, ya - 0.06, yb + 0.06, 0, zb + 0.1, "L_vault", bev=0.02, skip=("+x",))
    # face with recesses: build the front face as frame strips; each cell gets a black recess
    cells = []
    cols = 5; cw = (yb - ya) / cols
    rows = [(1.55, 2.01), (1.05, 1.51), (0.30, 0.98)]
    for r, (z0, z1) in enumerate(rows):
        if r < 2:
            for k in range(cols): cells.append((ya + k * cw, ya + (k + 1) * cw, z0, z1))
        else:
            cells.append((ya, ya + cw, z0, z1)); cells.append((ya + cw, ya + 2 * cw, z0, z1)); cells.append((ya + 2 * cw, yb, z0, z1))
    # front frame face (one quad per strip around cells — simple: full face behind, cells as recess boxes in front)
    B.face([(x, ya - 0.06, 0), (x, yb + 0.06, 0), (x, yb + 0.06, zb + 0.1), (x, ya - 0.06, zb + 0.1)], "L_vault")
    order = [(0, 2), (1, 2), (0, 1), (1, 1), (2, 1), (3, 1), (4, 1), (0, 0), (1, 0), (2, 0), (3, 0), (4, 0)]
    # index: BX_00..11 = 10 boxes of the top two rows (left→right, top first) + 2 small bottom ones; BX_Double = bottom wide
    top = cells[:10]; bottom = cells[10:]
    doors = top + bottom[:2] + [bottom[2]]
    for i, (y0, y1, z0, z1) in enumerate(doors):
        m = 0.025
        BA.box(B, x - 0.02, x + 0.004, y0 + m, y1 - m, z0 + m, z1 - m, "recess")
        # a folded paper inside
        BA.box(B, x - 0.015, x - 0.005, (y0 + y1) / 2 - 0.08, (y0 + y1) / 2 + 0.1, z0 + m, z0 + m + 0.012, "paper_old")
        D = LB(f"BoxDoor_{i:02d}")
        dy0, dy1, dz0, dz1 = y0 + m + 0.004, y1 - m - 0.004, z0 + m + 0.004, z1 - m - 0.004
        BA.bbox(D, x + 0.004, x + 0.03, dy0, dy1, dz0, dz1, "L_vault", bev=0.006)
        cy, cz = (dy0 + dy1) / 2, (dz0 + dz1) / 2
        nums = [f"box_{i + 1:02d}"] if i < 12 else ["box_13"]
        panel(D, (x + 0.032, cy, cz + (dz1 - dz0) * 0.25), (1, 0, 0), 0.12, 0.06, "L_signs", srect(nums[0]))
        keys = [cy - 0.08, cy + 0.08] if i == 12 else [cy]
        for ky in keys:
            BA.disc(D, (x + 0.033, ky, cz - 0.04), (1, 0, 0), 0.025, "brass", segs=10)
            BA.box(D, x + 0.033, x + 0.035, ky - 0.004, ky + 0.004, cz - 0.07, cz - 0.045, "recess")
        BA.box(D, x + 0.03, x + 0.05, dy1 - 0.06, dy1 - 0.03, cz - 0.02, cz + 0.02, "brass_dark")   # pull
        build_pivot(D, col, (x + 0.017, dy0, cz))
        name = f"BX_{i:02d}" if i < 12 else "BX_Double"
        marker(name, (x + 0.3, cy, cz))
    BA.box(COL, X0, x + 0.05, ya - 0.06, yb + 0.06, 0, zb + 0.1, "L_collision")
    # a stool and a brass plaque above
    panel(B, (x + 0.002, (ya + yb) / 2, zb + 0.32), (1, 0, 0), 1.2, 0.19, "L_signs", srect("vault_plate"))

# ================================================================ desk + the things on it
def desk(B, col, COL):
    x0, x1, y0, y1, zt = -0.9, 0.9, -0.1, 0.9, 0.76
    BA.bbox(B, x0 - 0.03, x1 + 0.03, y0 - 0.03, y1 + 0.03, zt - 0.04, zt, "L_desk", bev=0.01)
    for (a, b) in ((x0, x0 + 0.48), (x1 - 0.48, x1)):          # pedestals
        BA.bbox(B, a, b, y0, y1, 0.02, zt - 0.04, "L_desk", bev=0.008)
        for k in range(3):
            z = 0.08 + k * 0.21
            BA.bbox(B, a + 0.02, b - 0.02, y0 - 0.015, y0, z, z + 0.18, "L_desk", bev=0.005)
            BA.box(B, (a + b) / 2 - 0.05, (a + b) / 2 + 0.05, y0 - 0.03, y0 - 0.015, z + 0.08, z + 0.1, "brass")
    BA.box(B, x0 + 0.48, x1 - 0.48, y1 - 0.02, y1, 0.3, zt - 0.04, "L_desk")    # modesty panel
    BA.box(COL, x0 - 0.03, x1 + 0.03, y0 - 0.03, y1 + 0.03, 0, zt, "L_collision")
    marker("EV_Drawer", ((x1 - 0.48 + x1) / 2, y0 - 0.25, 0.6))
    # green felt blotter + the open ledger
    BA.box(B, -0.55, 0.3, 0.1, 0.62, zt, zt + 0.004, "felt_green")
    lx, ly = -0.15, 0.38
    BA.box(B, lx - 0.34, lx + 0.34, ly - 0.23, ly + 0.23, zt + 0.004, zt + 0.02, "L_leather")
    panel(B, (lx, ly, zt + 0.0215), (0, 0, 1), 0.64, 0.42, "L_pages", (0, 0, 1, 1))
    marker("Desk", (lx, ly - 0.35, zt + 0.05))
    # abacus (soroban) on the right — EV_Abacus
    ax, ay = 0.52, 0.42
    BA.box(B, ax - 0.2, ax + 0.2, ay - 0.08, ay + 0.08, zt, zt + 0.03, "wood_dark")
    for k in range(9):
        rx = ax - 0.17 + k * 0.0425
        BA.tube(B, [(rx, ay - 0.075, zt + 0.02), (rx, ay + 0.075, zt + 0.02)], 0.003, "bamboo", sides=4)
        for j in range(5):
            by = ay - 0.06 + j * 0.022 + (0.02 if j == 0 else 0) + R.choice((0, 0.012))
            BA.cylinder(B, rx, by, zt + 0.01, zt + 0.03, 0.017, 0.017, "bead", segs=6, caps=True)
    BA.box(B, ax - 0.2, ax + 0.2, ay + 0.02, ay + 0.03, zt + 0.02, zt + 0.04, "wood_dark")
    marker("EV_Abacus", (ax, ay - 0.4, zt + 0.05))
    # banker's lamp (green glass shade) at the back left
    bx, by = -0.68, 0.74
    BA.cylinder(B, bx, by, zt, zt + 0.03, 0.09, 0.08, "brass", segs=14)
    BA.tube(B, [(bx, by, zt + 0.03), (bx, by, zt + 0.32)], 0.012, "brass", sides=6)
    BA.tube(B, [(bx - 0.12, by - 0.06, zt + 0.33), (bx + 0.12, by - 0.06, zt + 0.33)], 0.008, "brass", sides=5)
    S = LB("LampShade")
    hcyl(S, (bx, by - 0.07, zt + 0.36), (1, 0, 0), 0.08, 0.32, "L_lampglass", segs=12)
    build_pivot(S, col, (bx, by - 0.07, zt + 0.36))
    BA.light("spot", (bx, by - 0.08, zt + 0.32), (1.0, 0.82, 0.55), 38, 2.6, 110, (0, -0.25, -1))
    # bell (呼び鈴) front right
    bx, by = 0.35, 0.02
    BA.cylinder(B, bx, by, zt, zt + 0.015, 0.06, 0.06, "lacquer_black", segs=12)
    BA.cylinder(B, bx, by, zt + 0.015, zt + 0.07, 0.055, 0.02, "brass", segs=14, profile=lambda t: 1 - 0.3 * t * t, rings=3)
    H = LB("BellHammer")
    BA.tube(H, [(bx, by, zt + 0.07), (bx, by, zt + 0.095)], 0.006, "chrome", sides=5)
    BA.cylinder(H, bx, by, zt + 0.095, zt + 0.103, 0.012, 0.012, "chrome", segs=8)
    build_pivot(H, col, (bx, by, zt + 0.07))
    marker("Bell", (bx, by, zt + 0.1))
    # paper spike with slips (EV_Spike)
    sx, sy = -0.72, 0.12
    BA.cylinder(B, sx, sy, zt, zt + 0.02, 0.05, 0.05, "iron_black", segs=10)
    BA.tube(B, [(sx, sy, zt + 0.02), (sx, sy, zt + 0.2)], 0.003, "chrome", sides=4)
    for k in range(6):
        z = zt + 0.03 + k * 0.012
        a = R.random() * 3.14
        c, s = abs(math.cos(a)) * 0.05 + 0.01, abs(math.sin(a)) * 0.04 + 0.01
        BA.quad(B, (sx - c, sy - s, z), (sx + c, sy - s, z), (sx + c, sy + s, z), (sx - c, sy + s, z), "paper" if k % 2 else "paper_old")
    marker("EV_Spike", (sx, sy - 0.35, zt + 0.05))
    marker("Loupe", (0.72, 0.05, zt + 0.03))
    # clerk's chair behind, two stools in front
    chair(B, COL, 0.0, 1.35, math.pi)
    for (cx, cy) in ((-0.55, -0.75), (0.6, -0.8)):
        BA.cylinder(B, cx, cy, 0.42, 0.46, 0.17, 0.17, "wood_mid", segs=12)
        for k in range(4):
            a = math.pi / 4 + k * math.pi / 2
            BA.tube(B, [(cx + math.cos(a) * 0.12, cy + math.sin(a) * 0.12, 0.42), (cx + math.cos(a) * 0.17, cy + math.sin(a) * 0.17, 0)], 0.015, "wood_dark", sides=4)
    # waste-paper bin (EV_Bin)
    BA.cylinder(B, 1.25, 0.15, 0.0, 0.34, 0.13, 0.16, "bamboo", segs=12, caps=False)
    BA.cylinder(B, 1.25, 0.15, 0.0, 0.005, 0.13, 0.13, "bamboo", segs=12)
    for k in range(3):
        BA.blob(B, 1.25 + R.uniform(-0.05, 0.05), 0.15 + R.uniform(-0.05, 0.05), 0.3, 0.05, 0.05, 0.04, "paper", seed=k, lat=3, lon=5)
    marker("EV_Bin", (1.25, -0.25, 0.3))

def chair(B, COL, cx, cy, yaw):
    M = BA.XM(cx, cy, 0, yaw)
    X = BA.Xf(B, M)
    BA.bbox(X, -0.22, 0.22, -0.2, 0.2, 0.44, 0.48, "wood_mid", bev=0.006)
    for (a, b) in ((-0.2, -0.18), (0.18, 0.2)):
        for (c, d) in ((-0.18, -0.16), (0.16, 0.18)):
            BA.box(X, a, b, c, d, 0, 0.44, "wood_dark")
    for a in (-0.2, 0.18):
        BA.box(X, a, a + 0.02, 0.16, 0.18, 0.48, 0.95, "wood_dark")
    BA.box(X, -0.2, 0.2, 0.16, 0.18, 0.75, 0.92, "wood_mid")
    p = M @ Vector((0, 0, 0))
    BA.box(COL, p.x - 0.22, p.x + 0.22, p.y - 0.22, p.y + 0.22, 0, 0.48, "L_collision")

# ================================================================ bookcase (EV_Shelf) left of the vault
def bookcase(B, COL):
    x0, x1, y0, y1, z1 = -4.7, -1.85, Y1 - 0.38, Y1, 2.5
    BA.bbox(B, x0, x0 + 0.04, y0, y1, 0, z1, "wood_dark", bev=0.006)
    BA.bbox(B, x1 - 0.04, x1, y0, y1, 0, z1, "wood_dark", bev=0.006)
    for k in range(1, 3):
        x = x0 + (x1 - x0) * k / 3
        BA.box(B, x - 0.015, x + 0.015, y0, y1, 0, z1, "wood_dark")
    shelves = [0.05, 0.55, 1.05, 1.55, 2.05, z1 - 0.04]
    for z in shelves:
        BA.box(B, x0, x1, y0, y1, z, z + 0.035, "wood_dark")
    BA.box(B, x0, x1, y1 - 0.01, y1, 0, z1, "wood_dark")
    # ledgers: spines face -y, mapped onto the generated spine strip
    u = 0.0
    for si, z in enumerate(shelves[:-1]):
        x = x0 + 0.06
        while x < x1 - 0.08:
            w = R.uniform(0.045, 0.085); h = R.uniform(0.3, 0.42)
            if R.random() < 0.06: x += w; continue
            lean = 0.0
            du = w / 1.6
            BA.box(B, x, x + w - 0.004, y0 + 0.04, y1 - 0.06, z + 0.035, z + 0.035 + h, "L_books",
                   faces={"-y": ("L_spines", (u, 0.0, u + du, 1.0))})
            u = (u + du) % 0.95
            x += w
    marker("EV_Shelf", ((x0 + x1) / 2 + 0.5, y0 - 0.45, 1.2))
    BA.box(COL, x0, x1, y0, y1, 0, z1, "L_collision")

# ================================================================ right wall: pawn counter + goods
def pawn_counter(B, COL):
    x0, x1, y0, y1, zt = X1 - 0.62, X1 - 0.02, -0.95, 3.0, 0.92
    BA.bbox(B, x0, x1, y0, y1, zt - 0.05, zt, "L_counter", bev=0.01)
    BA.bbox(B, x0 + 0.04, x1, y0 + 0.02, y1 - 0.02, 0.0, zt - 0.05, "wood_dark", bev=0.008)
    for k in range(6):
        y = y0 + 0.2 + k * (y1 - y0 - 0.4) / 5
        BA.box(B, x0 + 0.02, x0 + 0.04, y - 0.02, y + 0.02, 0.05, zt - 0.05, "wood_mid")
    BA.box(COL, x0, x1, y0, y1, 0, zt, "L_collision")
    # pawn tickets tied to the goods (paper slips with red string)
    for (yy, zz) in ((0.1, zt + 0.002), (1.2, zt + 0.002), (2.0, zt + 0.002)):
        panel(B, (x0 + 0.16, yy + 0.04, zz), (0, 0, 1), 0.12, 0.08, "L_ticket", (0, 0, 1, 1))
    return zt

def nook(B, BW, COL):
    x0, x1, y0, y1, h = NOOK
    # raised tatami platform with a dark wood edge (kamachi)
    BA.bbox(B, x0, x1, y0, y1, 0, h - 0.04, "wood_dark", bev=0.01)
    BA.box(B, x0 - 0.02, x1, y1 - 0.06, y1 + 0.02, h - 0.06, h, "lacquer_black")
    BA.box(B, x0 - 0.02, x0 + 0.06, y0, y1 + 0.02, h - 0.06, h, "lacquer_black")
    for i, (a, b) in enumerate(((x0 + 0.06, x0 + 0.06 + 0.9), (x0 + 0.96, x0 + 1.86), (x0 + 1.86, x1))):
        BA.box(B, a, b, y0, y1 - 0.06, h - 0.04, h - 0.01, "L_tatami")
        BA.box(B, a, a + 0.03, y0, y1 - 0.06, h - 0.04, h - 0.008, "tatami_edge")
    BA.box(COL, x0, x1, y0, y1, 0, h, "L_collision")
    # shōji partition along the nook's inner edge (x = x0 + 1.0 .. x1), leaving the entrance at x0..x0+1
    sy = y1 - 0.1
    for k in range(3):
        a = x0 + 1.0 + k * (x1 - x0 - 1.0) / 3
        b = a + (x1 - x0 - 1.0) / 3
        shoji_panel(B, BW, a, b, sy, h, 2.0)
    BA.box(B, x0 + 1.0, x1, sy - 0.03, sy + 0.03, h + 2.0, h + 2.06, "wood_mid")
    BA.box(COL, x0 + 1.0, x1, sy - 0.04, sy + 0.04, h, h + 2.06, "L_collision")
    # warm lamp behind the shōji (lights the paper from the back)
    BA.light("point", ((x0 + x1) / 2 + 0.6, (y0 + sy) / 2, 1.25), (1.0, 0.62, 0.32), 30, 3.0)
    BA.cylinder(B, (x0 + x1) / 2 + 0.6, y0 + 0.5, h, h + 0.5, 0.12, 0.12, "paper", segs=10)   # andon (paper lamp)
    # cushions (zabuton)
    for (cx, cy) in ((x0 + 0.6, y0 + 0.9), (x0 + 1.6, y0 + 0.6)):
        BA.bbox(B, cx - 0.27, cx + 0.27, cy - 0.27, cy + 0.27, h, h + 0.06, "cloth_red", bev=0.02)
    marker("NPC_0", (x0 + 0.55, y1 - 0.45, h))
    marker("NPC_1", (x0 + 1.55, y0 + 1.1, h))

def shoji_panel(B, BW, a, b, y, z0, hgt):
    w = b - a
    BA.box(B, a, a + 0.035, y - 0.02, y + 0.02, z0, z0 + hgt, "wood_light")
    BA.box(B, b - 0.035, b, y - 0.02, y + 0.02, z0, z0 + hgt, "wood_light")
    BA.box(B, a, b, y - 0.02, y + 0.02, z0, z0 + 0.12, "wood_light")
    BA.box(B, a, b, y - 0.02, y + 0.02, z0 + hgt - 0.035, z0 + hgt, "wood_light")
    for k in range(1, 3):
        x = a + w * k / 3
        BA.box(B, x - 0.008, x + 0.008, y - 0.015, y + 0.015, z0 + 0.12, z0 + hgt - 0.035, "wood_light")
    for k in range(1, 6):
        z = z0 + 0.12 + (hgt - 0.155) * k / 6
        BA.box(B, a + 0.035, b - 0.035, y - 0.015, y + 0.015, z - 0.008, z + 0.008, "wood_light")
    for yy, flip in ((y - 0.003, False), (y + 0.003, True)):
        pts = [(a + 0.035, yy, z0 + 0.12), (b - 0.035, yy, z0 + 0.12), (b - 0.035, yy, z0 + hgt - 0.035), (a + 0.035, yy, z0 + hgt - 0.035)]
        uv = [(0, 0), (w, 0), (w, hgt), (0, hgt)]
        if flip: pts = list(reversed(pts)); uv = list(reversed(uv))
        BW.face(pts, "L_washi", uv)

# ================================================================ entrance, board, coat rack, calendar, ceiling lamps
def entrance(B, BG, COL):
    a, b = DOOR_X
    for (x0, x1) in ((a - 0.08, a), (b, b + 0.08)):
        BA.box(B, x0, x1, Y0, Y0 + 0.1, 0, 2.28, "wood_dark")
    BA.box(B, a - 0.08, b + 0.08, Y0, Y0 + 0.1, 2.2, 2.28, "wood_dark")
    BA.box(B, a, b, Y0 - 0.05, Y0 + 0.02, 0, 0.03, "wood_mid")
    # closed sliding door: wood frame + frosted glass (rain outside)
    for (x0, x1) in ((a, a + 0.06), (b - 0.06, b)):
        BA.box(B, x0, x1, Y0 - 0.04, Y0, 0.03, 2.2, "wood_mid")
    for z in (0.03, 0.9, 2.14):
        BA.box(B, a, b, Y0 - 0.04, Y0, z, z + 0.06, "wood_mid")
    BG.face([(b - 0.06, Y0 - 0.02, 0.96), (a + 0.06, Y0 - 0.02, 0.96), (a + 0.06, Y0 - 0.02, 2.14), (b - 0.06, Y0 - 0.02, 2.14)], "L_frost",
            [(0, 0), (0.8, 0), (0.8, 1.0), (0, 1.0)])
    BA.box(B, a + 0.06, b - 0.06, Y0 - 0.03, Y0 - 0.01, 0.09, 0.9, "wood_dark")
    # noren (indigo with 質) hanging just inside the door
    nz0, nz1 = 1.45, 2.18
    u0, v0, u1, v1 = srect("noren")
    sw = (b - a) / 3
    for k in range(3):
        xc = a + (k + 0.5) * sw
        j = 2 - k                     # seen from inside the room, +x is on the viewer's left
        panel(B, (xc, Y0 + 0.16, (nz0 + nz1) / 2), (0, 1, 0), sw - 0.012, nz1 - nz0, "L_signs", (u0 + (u1 - u0) * j / 3, v0, u0 + (u1 - u0) * (j + 1) / 3, v1))
        panel(B, (xc, Y0 + 0.155, (nz0 + nz1) / 2), (0, -1, 0), sw - 0.012, nz1 - nz0, "cloth_indigo")
    BA.tube(B, [(a - 0.05, Y0 + 0.16, nz1 + 0.01), (b + 0.05, Y0 + 0.16, nz1 + 0.01)], 0.012, "bamboo", sides=6)
    BA.light("point", ((a + b) / 2, Y0 + 0.4, 2.4), (0.55, 0.62, 0.95), 8, 2.0)
    # spawns: a loose crescent inside the entrance, facing the vault
    for i in range(6):
        p = (-3.35 + (i % 3) * 0.85 + (0.4 if i >= 3 else 0.0), -2.75 + (i // 3) * 0.75, 0.0)
        marker(f"SP_{i}", p); marker(f"SP_{i}_f", (p[0] * 0.6, p[1] + 1.0, 0))

def coat_rack(B, COL):
    cx, cy = -4.55, -3.05
    BA.cylinder(B, cx, cy, 0, 0.03, 0.2, 0.2, "wood_dark", segs=10)
    BA.tube(B, [(cx, cy, 0.03), (cx, cy, 1.85)], 0.022, "wood_dark", sides=8)
    for k in range(4):
        a = k * math.pi / 2 + 0.4
        BA.tube(B, [(cx, cy, 1.7), (cx + math.cos(a) * 0.16, cy + math.sin(a) * 0.16, 1.78)], 0.01, "brass", sides=5)
    # a long wool coat on one hook (cloth) and a hat
    BA.cloth(B, (cx + 0.05, cy - 0.2, 1.74), Vector((0, 1, 0)), 0.42, 1.12, "cloth_wool", sag=0.02, wave=0.05, seed=4, cols=4, rows=4)
    BA.cylinder(B, cx - 0.1, cy + 0.05, 1.8, 1.86, 0.15, 0.15, "cloth_wool", segs=12)
    BA.cylinder(B, cx - 0.1, cy + 0.05, 1.86, 1.95, 0.09, 0.08, "cloth_wool", segs=12)
    BA.box(COL, cx - 0.2, cx + 0.2, cy - 0.2, cy + 0.2, 0, 1.9, "L_collision")
    marker("EV_Coat", (cx + 0.55, cy + 0.15, 1.2))

def wall_bits(B):
    # calendar (EV_Calendar) + house notice on the left wall, front part
    panel(B, (X0 + 0.006, -1.95, 1.55), (1, 0, 0), 0.32, 0.4, "L_signs", srect("calendar"))
    marker("EV_Calendar", (X0 + 0.55, -1.95, 1.3))
    panel(B, (0.9, Y0 + 0.006, 1.6), (0, 1, 0), 0.6, 0.56, "L_signs", srect("notice"))
    # framed old pawn tickets
    for k in range(3):
        cx = -1.35 + k * 0.32
        BA.box(B, cx - 0.13, cx + 0.13, Y1 - 0.025, Y1, 1.65, 1.95, "wood_dark")
        panel(B, (cx, Y1 - 0.027, 1.8), (0, -1, 0), 0.22, 0.26, "L_ticket", (0, 0, 1, 1))

def ceiling_lamps(B, BL):
    for (x, y) in ((-1.9, 0.6), (1.9, 0.6), (-3.0, -2.3)):
        BA.tube(B, [(x, y, CEIL), (x, y, 2.55)], 0.006, "iron_black", sides=4)
        BA.cylinder(B, x, y, 2.47, 2.55, 0.24, 0.04, "enamel_green", segs=14, caps=False)
        BA.cylinder(B, x, y, 2.4, 2.47, 0.035, 0.04, "steel_dark", segs=8)
        BA.blob(BL, x, y, 2.37, 0.045, 0.045, 0.06, "L_bulb", seed=1, lat=4, lon=6, jitter=0.0)
        BA.light("point", (x, y, 2.3), (1.0, 0.7, 0.42), 55 if y > 0 else 30, 5.0)

# ================================================================ Poly Haven props (glTF) → placed, decimated, renamed
# (model, x, y, z, yaw_deg, scale, tri_budget)  yaw 0 = the model's front looks toward -Y (the room's entrance)
PROPS = [
    # model, x, y, z, yaw, scale, tri budget, snap to walls ("+x" = touch the right wall, "+y" = the back wall ...)
    ("CashRegister_01", X1 - 0.33, 2.25, 0.92, -90, 1.0, 6000, ""),
    ("vintage_pocket_watch", X1 - 0.4, 1.15, 0.925, -110, 1.0, 1500, ""),
    ("brass_vase_02", X1 - 0.3, -0.62, 0.92, 0, 1.0, 3000, ""),
    ("vintage_oil_lamp", X1 - 0.3, 1.62, 0.92, -90, 1.0, 3000, ""),
    ("magnifying_glass_01", 0.72, 0.05, 0.765, 20, 1.0, 2500, ""),
    ("stationery_supplies", -0.3, 0.78, 0.765, 0, 1.0, 2500, ""),
    ("postcard_set_01", 0.18, 0.66, 0.765, 15, 1.0, 1500, ""),
    ("wall_clock", X0, -1.95, 2.2, 90, 1.0, 2000, "-x"),
    ("vintage_telephone_wall_clock", 3.55, Y1, 1.0, 0, 1.0, 6000, "+y"),
    ("standing_chalkboard_01", -1.55, Y0 + 0.6, 0.0, 180, 1.0, 2400, ""),
    ("chinese_screen_panels", 4.4, Y0, 0.35, 0, 0.9, 900, "-y"),
]

def import_prop(col, model, x, y, z, yaw, scale, budget, snap=""):
    if scale <= 0: return None, 0
    d = os.path.join(MODELS, model)
    files = [f for f in os.listdir(d) if f.endswith(".gltf")] if os.path.isdir(d) else []
    if not files:
        print("PROP missing", model); return None, 0
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=os.path.join(d, files[0]))
    new = [o for o in bpy.data.objects if o not in before]
    meshes = [o for o in new if o.type == "MESH"]
    bpy.context.view_layer.update()
    lo = Vector((1e9, 1e9, 1e9)); hi = Vector((-1e9, -1e9, -1e9))
    for o in meshes:
        for c in o.bound_box:
            w = o.matrix_world @ Vector(c)
            lo = Vector((min(lo.x, w.x), min(lo.y, w.y), min(lo.z, w.z))); hi = Vector((max(hi.x, w.x), max(hi.y, w.y), max(hi.z, w.z)))
    root = bpy.data.objects.new(f"PR_{model}", None)
    col.objects.link(root)
    root.location = ((lo.x + hi.x) / 2, (lo.y + hi.y) / 2, lo.z)
    bpy.context.view_layer.update()
    tris = 0
    for o in new:
        for c in list(o.users_collection): c.objects.unlink(o)
        col.objects.link(o)
        if o.parent is None or o.parent not in new:
            mw = o.matrix_world.copy()
            o.parent = root
            o.matrix_world = mw
        o.name = f"PR_{model}_{o.name}"
    for o in meshes:
        n = sum(len(p.vertices) - 2 for p in o.data.polygons)
        tris += n
    ratio = min(1.0, budget / max(1, tris))
    for o in meshes:
        if ratio < 0.98:
            m = o.modifiers.new("Decimate", "DECIMATE"); m.ratio = ratio
        for s in o.material_slots:
            mat = s.material
            if mat is None or mat.name.startswith("LP_"): continue
            stem = None
            if mat.use_nodes:
                for nd in mat.node_tree.nodes:
                    if nd.type == "TEX_IMAGE" and nd.image is not None and "_diff" in nd.image.name:
                        stem = os.path.splitext(nd.image.name)[0].replace("_diff_1k", "").replace("_diff", "")
                        break
            mat.name = "LP_" + (stem or model)
    hx, hy = (hi.x - lo.x) / 2 * scale, (hi.y - lo.y) / 2 * scale
    cy_, sy_ = abs(math.cos(math.radians(yaw))), abs(math.sin(math.radians(yaw)))
    ex, ey = cy_ * hx + sy_ * hy, sy_ * hx + cy_ * hy
    if "+x" in snap: x = X1 - ex - 0.01
    if "-x" in snap: x = X0 + ex + 0.01
    if "+y" in snap: y = Y1 - ey - 0.01
    if "-y" in snap: y = Y0 + ey + 0.01
    root.rotation_euler = (0, 0, math.radians(yaw))
    root.scale = (scale, scale, scale)
    root.location = (x, y, z)
    return root, int(tris * ratio)

def build():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    col = bpy.data.collections.new("Ledger"); bpy.context.scene.collection.children.link(col)
    BA.DETAIL = 1
    B = LB("Room"); BF = LB("Floor"); BC = LB("Ceiling"); BP = LB("Props"); BV = LB("VaultChamber")
    BG = LB("Glass"); BW = LB("Washi"); BL = LB("Bulbs"); COL = LB("COL_Room")
    room(B, BF, BC, COL); windows(B, BG)
    vault(B, col, BV, COL)
    vault_door(col)
    counter(B, col)
    deposit_wall(B, col, COL)
    desk(BP, col, COL); bookcase(BP, COL); pawn_counter(BP, COL); nook(BP, BW, COL)
    entrance(B, BG, COL); coat_rack(BP, COL); wall_bits(B); ceiling_lamps(BP, BL)
    marker("Board", (-1.55, Y0 + 1.3, 1.2))
    marker("EV_Phone", (3.55, Y1 - 0.6, 1.3))
    marker("NPC_2", (X1 - 1.0, 0.95, 0.0))
    marker("NPC_3", (-3.7, 1.2, 0.0))
    builders = [B, BF, BC, BP, BV, BG, BW, BL, COL]
    objs = [b.build(col) for b in builders]
    tris = sum(b.tris() for b in builders if b is not COL)
    prop_tris = {}
    for (m, x, y, z, yaw, s, budget, snap) in PROPS:
        _, t = import_prop(col, m, x, y, z, yaw, s, budget, snap)
        if t: prop_tris[m] = t
    lights = {}
    for i, l in enumerate(BA.LIGHTS):
        nm = f"LT_{i:03d}"; lights[nm] = l; MARKERS[nm] = l["pos"]
    for nm, p in MARKERS.items():
        e = bpy.data.objects.new(nm, None); e.location = p; e.empty_display_size = 0.1; col.objects.link(e)
    moving = sum(len(o.data.polygons) for o in bpy.data.objects if o.type == "MESH" and (o.name.startswith(("VaultDoor", "VaultWheel", "VaultBolt", "CounterDrum", "BoxDoor", "Lamp", "BellHammer"))))
    print(f"BUILD ledger room_tris={tris} props_tris={sum(prop_tris.values())} moving_faces={moving} lights={len(BA.LIGHTS)} markers={len(MARKERS)}")
    print("BUILD per-builder tris:", {b.name: b.tris() for b in builders})
    print("BUILD props:", prop_tris)
    return lights

def export(lights):
    os.makedirs(EXPORT, exist_ok=True)
    fbx = os.path.join(EXPORT, "Ledger.fbx")
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=False, object_types={"MESH", "EMPTY"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
                             bake_space_transform=True, mesh_smooth_type="FACE", use_mesh_modifiers=True,
                             path_mode="STRIP", embed_textures=False, add_leaf_bones=False, colors_type="SRGB")
    json.dump(lights, open(os.path.join(EXPORT, "Ledger_lights.json"), "w"), indent=1)
    json.dump(MARKERS, open(os.path.join(EXPORT, "Ledger_markers.json"), "w"), indent=1)
    print("EXPORTED", fbx)

if __name__ == "__main__":
    import time
    t0 = time.time()
    lights = build()
    print(f"build took {time.time() - t0:.1f} s")
    if "--export" in argv: export(lights)
