"""Procedural Tokyo back-alley (yokocho) generator for Hollow Hours — City Test 01.

Run headless (through tools/with_lock.py, see docs/ARCHITECTURE.md):
  blender -b --python tools/blender/build_alley.py -- [--seed N] [--render out_{cam}.png] [--export]
                                                       [--cam a,b] [--res 960x540] [--samples 32]

Geometry is merged per spatial cell and material (one object per cell, multi-material) so Unity can cull
by cell and static-batch by material. Plain-colour materials share one palette material (M_palette).
Every mesh carries a vertex-colour layer "Col" with masks for the HollowHours/WetLit shader:
  R grime amount, G puddle bias (ground), B rust / edge wear, A rain exposure (0 = sheltered, ray-cast).
Writes:
  art/export/Alley01.fbx          geometry + empties: LT_### lights, DR_###a/b drip lines, AX_start/AX_end alley axis
  art/export/Alley01_lights.json  light parameters keyed by LT_ name
All dimensions are metres. Blender axes: X across the alley, Y along it, Z up.
"""
import bpy, math, random, json, os, sys
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
TEX = os.path.join(ROOT, "art", "textures")
GEN = os.path.join(ROOT, "art", "generated")
EXPORT = os.path.join(ROOT, "art", "export")

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
def arg(name, default=None):
    return argv[argv.index(name) + 1] if name in argv else default

SEED = int(arg("--seed", 11))
R = random.Random(SEED)
MATDEF = json.load(open(os.path.join(ROOT, "tools", "materials.json"), encoding="utf-8"))
ATLAS = json.load(open(os.path.join(GEN, "signs_atlas.json"), encoding="utf-8"))
DECALS = json.load(open(os.path.join(GEN, "decals_atlas.json"), encoding="utf-8"))
PALETTE = json.load(open(os.path.join(GEN, "palette.json"), encoding="utf-8"))

L = 46.0           # alley length
HW = 2.0           # half width (4 m alley)
X = 9.0            # cross street width
GF_H, UF_H = 3.4, 2.9

# ============================================================== vertex-mask context
CTX = {"grime": 0.5, "rust": 0.5, "ground": False}
DETAIL = 1          # 0 = far LOD (cross-street rows): no bevels / small clutter
WETSPOTS = []       # (x, y, radius, amount) extra puddle bias (downpipe outlets, under drip lines)
DRIPS = []          # (p0, p1) world-space drip edges for the Unity drip emitter
LIGHTS = []

def mdef(m):
    return MATDEF.get(m, {})

class Builder:
    """Collects faces for one output object. Each face has a material, UVs and per-corner mask colours."""
    def __init__(self, name, linear_cols=False):
        self.name = name
        self.linear_cols = linear_cols
        self.verts, self.faces, self.uvs, self.mats, self.cols = [], [], [], [], []

    def face(self, pts, mat, uvs=None, col=None, wear=False):
        n = len(pts)
        if n < 3:
            return
        pts = [(float(p[0]), float(p[1]), float(p[2])) for p in pts]
        src = mat
        if mat in PALETTE:
            uvs = [tuple(PALETTE[mat])] * n
            mat = "M_palette"
        elif uvs is None:
            uvs = world_uv(pts, mat)
        if col is None:
            d = mdef(src)
            g = min(1.0, CTX["grime"] * d.get("grime", 0.5))
            ru = CTX["rust"] * d.get("rust", 0.0)
            if wear and d.get("rust", 0) > 0:
                ru = max(ru, 0.55 + 0.45 * d.get("rust", 0))
            cc = [[g, puddle_at(p) if CTX["ground"] else 0.0, min(1.0, ru), 1.0] for p in pts]
        else:
            cc = [list(col) for _ in pts]
        base = len(self.verts)
        self.verts.extend(pts)
        self.faces.append(tuple(range(base, base + n)))
        self.uvs.append(uvs)
        self.mats.append(mat)
        self.cols.append(cc)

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
        me.polygons.foreach_set("material_index", [idx[m] for m in self.mats])
        uvl.data.foreach_set("uv", [c for f in self.uvs for uv in f for c in uv])
        ca = me.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")
        flat = [max(0.0, min(1.0, c)) for f in self.cols for cc in f for c in cc]
        # masks are written as raw bytes (color_srgb = stored value) so Unity's shader reads exactly these numbers
        ca.data.foreach_set("color" if self.linear_cols else "color_srgb", flat)
        me.validate(clean_customdata=False)
        me.update()
        ob = bpy.data.objects.new(self.name, me)
        collection.objects.link(ob)
        return ob

class Xf:
    """Transforming proxy: build a prop in local coordinates, emit into B through matrix M."""
    def __init__(self, B, M):
        self.B, self.M, self.name = B, M, B.name
    def face(self, pts, mat, uvs=None, col=None, wear=False):
        tp = [tuple(self.M @ Vector(p)) for p in pts]
        if uvs is None and mat not in PALETTE:
            uvs = world_uv(tp, mat)
        self.B.face(tp, mat, uvs, col, wear)

def XM(x, y, z=0.0, yaw=0.0, roll=0.0, pitch=0.0):
    return (Matrix.Translation((x, y, z)) @ Matrix.Rotation(yaw, 4, "Z") @ Matrix.Rotation(pitch, 4, "Y")
            @ Matrix.Rotation(roll, 4, "X"))

def tile_of(mat):
    return MATDEF.get(mat, {}).get("tile", 2.0)

def world_uv(pts, mat):
    """Box projection in world space using the dominant axis of the face normal."""
    a, b, c = Vector(pts[0]), Vector(pts[1]), Vector(pts[2])
    n = (b - a).cross(c - a)
    ax = max(range(3), key=lambda i: abs(n[i]))
    t = tile_of(mat)
    out = []
    for p in pts:
        if ax == 0:
            u, v = p[1] * (1 if n[0] > 0 else -1), p[2]
        elif ax == 1:
            u, v = p[0] * (-1 if n[1] > 0 else 1), p[2]
        else:
            u, v = p[0], p[1]
        out.append((u / t, v / t))
    return out

FACE_KEYS = {
    "-z": ((0, 3, 2, 1)), "+z": ((4, 5, 6, 7)), "-y": ((0, 1, 5, 4)),
    "+y": ((2, 3, 7, 6)), "-x": ((3, 0, 4, 7)), "+x": ((1, 2, 6, 5)),
}
RIGHT_AXIS = {"+y": (0, -1), "-y": (0, 1), "+x": (1, 1), "-x": (1, -1), "+z": (0, 1), "-z": (0, 1)}

def atlas_uv(pts, key, rect):
    """Map a box face onto an atlas rect so text reads correctly from outside."""
    axis, sgn = RIGHT_AXIS[key]
    hs = [p[axis] * sgn for p in pts]
    vs = [p[1] for p in pts] if key in ("+z", "-z") else [p[2] for p in pts]
    h0, h1, v0, v1 = min(hs), max(hs), min(vs), max(vs)
    u0, vv0, u1, vv1 = rect
    return [(u0 + (h - h0) / max(1e-6, h1 - h0) * (u1 - u0),
             vv0 + (v - v0) / max(1e-6, v1 - v0) * (vv1 - vv0)) for h, v in zip(hs, vs)]

def corners(l, h):
    return [(l[0], l[1], l[2]), (h[0], l[1], l[2]), (h[0], h[1], l[2]), (l[0], h[1], l[2]),
            (l[0], l[1], h[2]), (h[0], l[1], h[2]), (h[0], h[1], h[2]), (l[0], h[1], h[2])]

def box(B, x0, x1, y0, y1, z0, z1, mat, skip=(), faces=None):
    """Axis-aligned box. faces = {key: (mat, rect_or_None)} overrides per face."""
    v = corners((min(x0, x1), min(y0, y1), min(z0, z1)), (max(x0, x1), max(y0, y1), max(z0, z1)))
    for key, ids in FACE_KEYS.items():
        if key in skip:
            continue
        pts = [v[i] for i in ids]
        m, rect = mat, None
        if faces and key in faces:
            m, rect = faces[key]
        B.face(pts, m, atlas_uv(pts, key, rect) if rect else None)

def orient(pts, out):
    a, b, c = Vector(pts[0]), Vector(pts[1]), Vector(pts[2])
    return pts if (b - a).cross(c - a).dot(Vector(out)) >= 0 else list(reversed(pts))

def bbox(B, x0, x1, y0, y1, z0, z1, mat, bev=0.012, faces=None, skip=(), wear=True):
    """Chamfered box (bevelled edges catch highlights; chamfer faces carry edge wear for painted metal)."""
    lo = [min(x0, x1), min(y0, y1), min(z0, z1)]
    hi = [max(x0, x1), max(y0, y1), max(z0, z1)]
    b = min(bev, *[(hi[i] - lo[i]) * 0.3 for i in range(3)])
    if not DETAIL or b < 0.003:
        return box(B, lo[0], hi[0], lo[1], hi[1], lo[2], hi[2], mat, skip=skip, faces=faces)
    for key, ids in FACE_KEYS.items():
        if key in skip:
            continue
        a = "xyz".index(key[1])
        l = [lo[i] + (b if i != a else 0) for i in range(3)]
        h = [hi[i] - (b if i != a else 0) for i in range(3)]
        v = corners(l, h)
        pts = [v[i] for i in ids]
        m, rect = (faces[key] if faces and key in faces else (mat, None))
        B.face(pts, m, atlas_uv(pts, key, rect) if rect else None)
    for a in range(3):
        for c in range(a + 1, 3):
            e = 3 - a - c
            for sa in (-1, 1):
                for sc in (-1, 1):
                    pa = hi[a] if sa > 0 else lo[a]
                    pc = hi[c] if sc > 0 else lo[c]
                    pts = []
                    for va, vc, ve in ((pa, pc - sc * b, lo[e] + b), (pa, pc - sc * b, hi[e] - b),
                                       (pa - sa * b, pc, hi[e] - b), (pa - sa * b, pc, lo[e] + b)):
                        p = [0.0, 0.0, 0.0]; p[a] = va; p[c] = vc; p[e] = ve
                        pts.append(tuple(p))
                    out = [0, 0, 0]; out[a] = sa; out[c] = sc
                    B.face(orient(pts, out), mat, wear=wear)
    for sx in (-1, 1):
        for sy in (-1, 1):
            for sz in (-1, 1):
                s = (sx, sy, sz)
                P = [hi[i] if s[i] > 0 else lo[i] for i in range(3)]
                tri = [tuple(P[i] - (s[i] * b if i != k else 0) for i in range(3)) for k in range(3)]
                B.face(orient(tri, s), mat, wear=wear)

def quad(B, p0, p1, p2, p3, mat, rect=None, col=None):
    """Quad p0..p3 counter-clockwise seen from the front. rect maps p0->(u0,v0) ... p2->(u1,v1)."""
    uv = None
    if rect:
        u0, v0, u1, v1 = rect
        uv = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
    B.face([p0, p1, p2, p3], mat, uv, col)

def cylinder(B, cx, cy, z0, z1, r0, r1, mat, segs=10, caps=True, cap_mat=None, rect=None, profile=None, rings=1):
    """Vertical (optionally tapered / profiled) cylinder. rect wraps an atlas region around it."""
    rings_z = [z0 + (z1 - z0) * i / rings for i in range(rings + 1)]
    def rad(i):
        t = i / rings
        return (r0 + (r1 - r0) * t) * (profile(t) if profile else 1.0)
    ring_pts = [[(cx + rad(i) * math.cos(2 * math.pi * k / segs), cy + rad(i) * math.sin(2 * math.pi * k / segs), z)
                 for k in range(segs + 1)] for i, z in enumerate(rings_z)]
    for i in range(rings):
        for k in range(segs):
            a, b = ring_pts[i][k], ring_pts[i][k + 1]
            c, d = ring_pts[i + 1][k + 1], ring_pts[i + 1][k]
            if rect:
                u0, v0, u1, v1 = rect
                uu0 = u0 + (u1 - u0) * k / segs; uu1 = u0 + (u1 - u0) * (k + 1) / segs
                vv0 = v0 + (v1 - v0) * i / rings; vv1 = v0 + (v1 - v0) * (i + 1) / rings
                B.face([a, b, c, d], mat, [(uu0, vv0), (uu1, vv0), (uu1, vv1), (uu0, vv1)])
            else:
                t = tile_of(mat)
                circ = 2 * math.pi * max(r0, r1)
                B.face([a, b, c, d], mat, [(k / segs * circ / t, rings_z[i] / t), ((k + 1) / segs * circ / t, rings_z[i] / t),
                                           ((k + 1) / segs * circ / t, rings_z[i + 1] / t), (k / segs * circ / t, rings_z[i + 1] / t)])
    if caps:
        cm = cap_mat or mat
        B.face(list(reversed(ring_pts[0][:segs])), cm)
        B.face(ring_pts[-1][:segs], cm)

def tube(B, pts, r, mat, sides=4, closed=False):
    """Polyline tube (wires, pipes, rails)."""
    pts = [Vector(p) for p in pts]
    if len(pts) < 2:
        return
    rings = []
    for i, p in enumerate(pts):
        if closed:
            d = (pts[(i + 1) % len(pts)] - pts[i - 1]).normalized()
        else:
            d = (pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]).normalized()
        up = Vector((0, 0, 1)) if abs(d.z) < 0.9 else Vector((1, 0, 0))
        s = d.cross(up).normalized()
        u = s.cross(d).normalized()
        rings.append([p + (s * math.cos(2 * math.pi * k / sides) + u * math.sin(2 * math.pi * k / sides)) * r for k in range(sides)])
    n = len(pts) if closed else len(pts) - 1
    for i in range(n):
        i2 = (i + 1) % len(pts)
        for k in range(sides):
            k2 = (k + 1) % sides
            B.face([rings[i][k], rings[i][k2], rings[i2][k2], rings[i2][k]], mat,
                   [(k / sides, i * 0.5), ((k + 1) / sides, i * 0.5), ((k + 1) / sides, (i + 1) * 0.5), (k / sides, (i + 1) * 0.5)])

def circle_pts(c, nrm, rad, segs, start=0.0, end=2 * math.pi):
    n = Vector(nrm).normalized()
    a = Vector((1, 0, 0)) if abs(n.x) < 0.9 else Vector((0, 1, 0))
    u = n.cross(a).normalized(); v = n.cross(u)
    return [Vector(c) + (u * math.cos(t) + v * math.sin(t)) * rad for t in (start + (end - start) * k / segs for k in range(segs + 1))]

def disc(B, c, nrm, rad, mat, segs=12):
    pts = circle_pts(c, nrm, rad, segs)[:-1]
    B.face(orient(pts, nrm), mat)

def ring(B, c, nrm, rad, r, mat, segs=16, sides=3):
    tube(B, circle_pts(c, nrm, rad, segs)[:-1], r, mat, sides=sides, closed=True)

def blob(B, cx, cy, cz, rx, ry, rz, mat, seed=0, lat=5, lon=7, jitter=0.12):
    """Lumpy low-poly ellipsoid (trash bags, shrubs)."""
    r = random.Random(seed)
    grid = []
    for i in range(lat + 1):
        th = math.pi * i / lat
        row = []
        for k in range(lon):
            ph = 2 * math.pi * k / lon
            j = 1 + r.uniform(-jitter, jitter) if 0 < i < lat else 1
            row.append((cx + rx * j * math.sin(th) * math.cos(ph), cy + ry * j * math.sin(th) * math.sin(ph), cz - rz * math.cos(th) * j))
        grid.append(row)
    for i in range(lat):
        for k in range(lon):
            k2 = (k + 1) % lon
            B.face([grid[i][k], grid[i][k2], grid[i + 1][k2], grid[i + 1][k]], mat)

def cloth(B, top_left, along, width, height, mat, sag=0.03, wave=0.04, seed=0, cols=3, rows=2):
    """Two-sided hanging cloth (laundry, towels): a small sagging, waving grid."""
    r = random.Random(seed)
    along = Vector(along).normalized()
    nrm = along.cross(Vector((0, 0, 1))).normalized()
    pts = [[Vector(top_left) + along * (width * i / cols) + Vector((0, 0, -height * j / rows))
            + nrm * (wave * math.sin(i * 1.7 + j * 0.9 + r.random() * 3) * (j / rows))
            + Vector((0, 0, -sag * math.sin(math.pi * i / cols)))
            for i in range(cols + 1)] for j in range(rows + 1)]
    for j in range(rows):
        for i in range(cols):
            q = [pts[j][i], pts[j][i + 1], pts[j + 1][i + 1], pts[j + 1][i]]
            B.face(q, mat)
            B.face(list(reversed(q)), mat)

def catenary(a, b, sag, n=14):
    a, b = Vector(a), Vector(b)
    return [a.lerp(b, t) - Vector((0, 0, sag * 4 * t * (1 - t))) for t in (i / n for i in range(n + 1))]

# ============================================================== noise / puddles
def _h(i, j, s):
    return (math.sin(i * 127.1 + j * 311.7 + s * 74.7) * 43758.5453) % 1.0

def vnoise(x, y, s=0):
    xi, yi = math.floor(x), math.floor(y)
    xf, yf = x - xi, y - yi
    u, v = xf * xf * (3 - 2 * xf), yf * yf * (3 - 2 * yf)
    a = _h(xi, yi, s) + (_h(xi + 1, yi, s) - _h(xi, yi, s)) * u
    b = _h(xi, yi + 1, s) + (_h(xi + 1, yi + 1, s) - _h(xi, yi + 1, s)) * u
    return a + (b - a) * v

def puddle_at(p):
    """Standing-water bias for ground vertices (G channel): low spots near the gutters, random dips, wet spots."""
    x, y = p[0], p[1]
    v = vnoise(x * 0.55, y * 0.3, 3) * 0.55 + vnoise(x * 1.6, y * 1.2, 5) * 0.3
    if abs(x) < HW and -1 < y < L + 1:
        v += max(0.0, (abs(x) - 0.8) / 0.9) * 0.35
    for wx, wy, rr, k in WETSPOTS:
        d = math.hypot(x - wx, y - wy)
        if d < rr:
            v += k * (1 - d / rr)
    return max(0.0, min(1.0, v - 0.1))

# ============================================================== materials (Blender preview only)
_mat_cache = {}
def load_img(path, non_color=False):
    if not os.path.exists(path):
        return None
    img = bpy.data.images.load(path, check_existing=True)
    if non_color:
        img.colorspace_settings.name = "Non-Color"
    return img

def _grime_mix(nt, col_socket, bsdf):
    """Preview: darken by the grime mask (vertex colour R) so masks are visible in Blender renders."""
    vc = nt.nodes.new("ShaderNodeVertexColor"); vc.layer_name = "Col"
    sep = nt.nodes.new("ShaderNodeSeparateColor"); nt.links.new(vc.outputs["Color"], sep.inputs[0])
    mul = nt.nodes.new("ShaderNodeMath"); mul.operation = "MULTIPLY"; mul.inputs[1].default_value = 0.6
    nt.links.new(sep.outputs[0], mul.inputs[0])
    mix = nt.nodes.new("ShaderNodeMix"); mix.data_type = "RGBA"; mix.blend_type = "MULTIPLY"
    nt.links.new(mul.outputs[0], mix.inputs["Factor"])
    nt.links.new(col_socket, mix.inputs[6]); mix.inputs[7].default_value = (0.35, 0.32, 0.28, 1)
    nt.links.new(mix.outputs[2], bsdf.inputs["Base Color"])

def get_mat(name):
    if name in _mat_cache:
        return _mat_cache[name]
    d = MATDEF.get(name, {"color": [1, 0, 1]})
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    bsdf = nt.nodes["Principled BSDF"]
    out = nt.nodes["Material Output"]
    wet = d.get("wet", 0.0)
    if name == "M_palette":
        n = nt.nodes.new("ShaderNodeTexImage"); n.image = load_img(os.path.join(GEN, "palette_diff.png")); n.interpolation = "Closest"
        mk = nt.nodes.new("ShaderNodeTexImage"); mk.image = load_img(os.path.join(GEN, "palette_mask.png"), True); mk.interpolation = "Closest"
        sep = nt.nodes.new("ShaderNodeSeparateColor"); nt.links.new(mk.outputs["Color"], sep.inputs[0])
        nt.links.new(sep.outputs[0], bsdf.inputs["Metallic"])
        inv = nt.nodes.new("ShaderNodeMath"); inv.operation = "SUBTRACT"; inv.inputs[0].default_value = 1.0
        nt.links.new(mk.outputs["Alpha"], inv.inputs[1]); nt.links.new(inv.outputs[0], bsdf.inputs["Roughness"])
        _grime_mix(nt, n.outputs["Color"], bsdf)
    elif "tex" in d:
        folder = os.path.join(TEX, d["tex"]); t = d["tex"]
        dimg = load_img(os.path.join(folder, f"{t}_diff.jpg"))
        rimg = load_img(os.path.join(folder, f"{t}_rough.jpg"), True)
        nimg = load_img(os.path.join(folder, f"{t}_nor_gl.jpg"), True)
        if dimg:
            n = nt.nodes.new("ShaderNodeTexImage"); n.image = dimg
            mix = nt.nodes.new("ShaderNodeMix"); mix.data_type = "RGBA"; mix.blend_type = "MULTIPLY"
            mix.inputs["Factor"].default_value = 1.0
            nt.links.new(n.outputs["Color"], mix.inputs[6])
            c = d.get("tint") or [1, 1, 1]; dk = 1.0 - 0.4 * wet * d.get("porosity", 0.6)
            mix.inputs[7].default_value = (c[0] * dk, c[1] * dk, c[2] * dk, 1)
            _grime_mix(nt, mix.outputs[2], bsdf)
        if rimg:
            n = nt.nodes.new("ShaderNodeTexImage"); n.image = rimg
            mr = nt.nodes.new("ShaderNodeMath"); mr.operation = "MULTIPLY"; mr.inputs[1].default_value = 1.0 - 0.45 * wet
            nt.links.new(n.outputs["Color"], mr.inputs[0])
            nt.links.new(mr.outputs[0], bsdf.inputs["Roughness"])
        if nimg:
            n = nt.nodes.new("ShaderNodeTexImage"); n.image = nimg
            nm = nt.nodes.new("ShaderNodeNormalMap")
            nt.links.new(n.outputs["Color"], nm.inputs["Color"])
            nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    elif d.get("streak") or d.get("cone"):
        vc = nt.nodes.new("ShaderNodeVertexColor"); vc.layer_name = "Col"
        tc = nt.nodes.new("ShaderNodeTexCoord")
        sep = nt.nodes.new("ShaderNodeSeparateXYZ"); nt.links.new(tc.outputs["UV"], sep.inputs[0])
        mu = nt.nodes.new("ShaderNodeMath"); mu.operation = "MULTIPLY"; mu.inputs[1].default_value = math.pi
        nt.links.new(sep.outputs[0 if d.get("streak") else 1], mu.inputs[0])
        su = nt.nodes.new("ShaderNodeMath"); su.operation = "SINE"; nt.links.new(mu.outputs[0], su.inputs[0])
        em = nt.nodes.new("ShaderNodeEmission"); nt.links.new(vc.outputs["Color"], em.inputs["Color"])
        nt.links.new(su.outputs[0], em.inputs["Strength"])
        tr = nt.nodes.new("ShaderNodeBsdfTransparent")
        add = nt.nodes.new("ShaderNodeAddShader"); nt.links.new(tr.outputs[0], add.inputs[0]); nt.links.new(em.outputs[0], add.inputs[1])
        nt.links.new(add.outputs[0], out.inputs["Surface"])
        try:
            m.surface_render_method = "BLENDED"
        except Exception:
            pass
    elif d.get("decal"):
        img = load_img(os.path.join(GEN, "decals_diff.png"))
        n = nt.nodes.new("ShaderNodeTexImage"); n.image = img
        bw = nt.nodes.new("ShaderNodeRGBToBW"); nt.links.new(n.outputs["Color"], bw.inputs[0])
        inv = nt.nodes.new("ShaderNodeMath"); inv.operation = "SUBTRACT"; inv.inputs[0].default_value = 1.0
        nt.links.new(bw.outputs[0], inv.inputs[1])
        dif = nt.nodes.new("ShaderNodeBsdfDiffuse"); dif.inputs["Color"].default_value = (0.03, 0.025, 0.02, 1)
        tr = nt.nodes.new("ShaderNodeBsdfTransparent")
        mix = nt.nodes.new("ShaderNodeMixShader"); nt.links.new(inv.outputs[0], mix.inputs[0])
        nt.links.new(tr.outputs[0], mix.inputs[1]); nt.links.new(dif.outputs[0], mix.inputs[2])
        nt.links.new(mix.outputs[0], out.inputs["Surface"])
        try:
            m.surface_render_method = "BLENDED"
        except Exception:
            pass
    elif "atlas" in d or "gen" in d:
        key = d.get("atlas") or d.get("gen")
        n = nt.nodes.new("ShaderNodeTexImage"); n.image = load_img(os.path.join(GEN, key + "_diff.png"))
        nt.links.new(n.outputs["Color"], bsdf.inputs["Base Color"])
        e = nt.nodes.new("ShaderNodeTexImage"); e.image = load_img(os.path.join(GEN, key + "_emis.png"))
        nt.links.new(e.outputs["Color"], bsdf.inputs["Emission Color"])
        bsdf.inputs["Emission Strength"].default_value = d.get("emit_strength", 3.0)
        bsdf.inputs["Roughness"].default_value = d.get("rough", 0.35)
    else:
        c = d.get("color", [0.5, 0.5, 0.5])
        bsdf.inputs["Base Color"].default_value = (c[0], c[1], c[2], 1)
        bsdf.inputs["Roughness"].default_value = d.get("rough", 0.5)
        bsdf.inputs["Metallic"].default_value = d.get("metal", 0.0)
        if "emit" in d:
            e = d["emit"]
            bsdf.inputs["Emission Color"].default_value = (e[0], e[1], e[2], 1)
            bsdf.inputs["Emission Strength"].default_value = d.get("emit_strength", 1.0)
        if "alpha" in d:
            bsdf.inputs["Alpha"].default_value = d["alpha"]
            try:
                m.surface_render_method = "BLENDED"
            except Exception:
                pass
    _mat_cache[name] = m
    return m

# ============================================================== lights / fx registry
def light(kind, pos, color, power, rng=4.0, spot_deg=None, direction=(0, 0, -1)):
    """kind: point | spot | area. power in Blender watts (preview); Unity importer rescales."""
    LIGHTS.append({"kind": kind, "pos": list(pos), "color": list(color), "power": power,
                   "range": rng, "spot": spot_deg, "dir": list(direction)})

def drip(p0, p1):
    p0, p1 = Vector(p0), Vector(p1)
    if (p1 - p0).length > 0.2:
        DRIPS.append((p0, p1))
        mid = (p0 + p1) / 2
        WETSPOTS.append((mid.x, mid.y, max(0.6, (p1 - p0).length * 0.5), 0.25))

# ============================================================== frames (facade coordinate systems)
class Frame:
    """origin: point on the facade plane at ground; t: unit along facade; n: unit toward the street."""
    def __init__(self, origin, t, n):
        self.o, self.t, self.n = Vector(origin), Vector(t), Vector(n)
    def p(self, u, v, o):
        return self.o + self.t * u + self.n * o + Vector((0, 0, v))
    def _faces(self, faces):
        return {self.key(k): val for k, val in faces.items()} if faces else None
    def box(self, B, u0, u1, v0, v1, o0, o1, mat, faces=None, skip=()):
        a, b = self.p(u0, v0, o0), self.p(u1, v1, o1)
        box(B, a.x, b.x, a.y, b.y, a.z, b.z, mat, faces=self._faces(faces), skip=tuple(self.key(s) for s in skip))
    def bbox(self, B, u0, u1, v0, v1, o0, o1, mat, bev=0.012, faces=None, skip=(), wear=True):
        a, b = self.p(u0, v0, o0), self.p(u1, v1, o1)
        bbox(B, a.x, b.x, a.y, b.y, a.z, b.z, mat, bev=bev, faces=self._faces(faces), skip=tuple(self.key(s) for s in skip), wear=wear)
    def key(self, local):
        vec = {"front": self.n, "back": -self.n, "right": self.t, "left": -self.t,
               "top": Vector((0, 0, 1)), "bottom": Vector((0, 0, -1))}[local]
        ax = max(range(3), key=lambda i: abs(vec[i]))
        return ("+" if vec[ax] > 0 else "-") + "xyz"[ax]
    def quad(self, B, u0, u1, v0, v1, o, mat, rect=None, col=None):
        """Street-facing quad on the plane o."""
        quad(B, *[self.p(u0 + a * (u1 - u0), v0 + b * (v1 - v0), o) for a, b in FRONT_QUAD(self)], mat, rect, col)
    def matrix(self, u, v, o):
        """Local->world for props: local +X = t, +Y = n (toward street), +Z up."""
        M = Matrix.Identity(4)
        M.col[0][:3] = self.t; M.col[1][:3] = self.n; M.col[2][:3] = (0, 0, 1)
        M.col[3][:3] = self.p(u, v, o)
        if M.to_3x3().determinant() < 0:   # keep handedness so faces stay outward
            M.col[0][:3] = -self.t
        return M

def rect(name):
    return ATLAS[name]["rect"]

def pick(kind, r=None):
    return (r or R).choice([k for k, v in ATLAS.items() if v["kind"] == kind])

def ATLAS_ASPECT(rc):
    return (rc[2] - rc[0]) / (rc[3] - rc[1])

def FRONT_QUAD(fr):
    """Corner order (a,b) in facade (u,v) units that is CCW when seen from the street."""
    right = fr.n.cross(Vector((0, 0, 1))) * -1
    if right.dot(fr.t) > 0:
        return [(0, 0), (1, 0), (1, 1), (0, 1)]
    return [(1, 0), (0, 0), (0, 1), (1, 1)]

def front_order(fr, a, b, c, d):
    n = (Vector(b) - Vector(a)).cross(Vector(c) - Vector(a))
    return (a, b, c, d) if n.dot(fr.n) > 0 or n.z > 0.5 else (d, c, b, a)

SIGN_COLORS = {}
def sign_color(rc):
    return SIGN_COLORS.get(tuple(rc), (1, 0.8, 0.6))

# ============================================================== decals / light cones
DEC = None      # Builder for multiply decals
CONES = None    # Builder for fake volumetric light cones

def decal(fr, u0, u1, v0, v1, kind, strength=1.0, o=0.006, r=None):
    """Multiply decal on a facade plane (o = offset in front of the wall surface)."""
    if not DETAIL or DEC is None:
        return
    names = [k for k in DECALS if k.startswith(kind)]
    if not names:
        return
    rc = DECALS[(r or R).choice(names)]["rect"]
    fr.quad(DEC, u0, u1, v0, v1, o, "M_decal", rc, col=(strength, 0, 0, 1))

CROWN = 0.03
def ground_z(x, y):
    """Height of the street surface (the alley asphalt has a 3 cm crown, gutters sit 2 cm lower)."""
    aw = HW - 0.3
    if abs(x) < aw:
        return CROWN * (1 - (x / aw) ** 2)
    return -0.02 if (abs(x) < HW and 0 <= y <= L) else 0.0

def ground_decal(x, y, sx, sy, ang, kind, strength=1.0, r=None):
    if DEC is None:
        return
    names = [k for k in DECALS if k.startswith(kind)]
    rc = DECALS[(r or R).choice(names)]["rect"]
    ca, sa = math.cos(ang), math.sin(ang)
    pts = []
    for u, v in ((-sx / 2, -sy / 2), (sx / 2, -sy / 2), (sx / 2, sy / 2), (-sx / 2, sy / 2)):
        px, py = x + ca * u - sa * v, y + sa * u + ca * v
        px = max(-HW + 0.32, min(HW - 0.32, px)) if abs(x) < HW else px
        pts.append((px, py, ground_z(px, py) + 0.006))
    quad(DEC, *pts, "M_decal", rc, col=(strength, 0, 0, 1))

def frame_radii(fr, r_along, r_out):
    """Convert (along facade, out from facade) radii into world (x, y) radii for light_cone."""
    return (r_along, r_out) if abs(fr.t.x) > 0.5 else (r_out, r_along)

def light_cone(top, length, rx, ry, color, k=0.1, r_top=0.07, segs=16, rings=3):
    """Elliptical open cone hanging down from top; vertex colour = colour * k, UV.y 0 at lamp -> 1 at the end.
    Rendered additively by HollowHours/LightCone (fresnel + length fade, no depth texture needed)."""
    if CONES is None:
        return
    top = Vector(top)
    col = (color[0] * k, color[1] * k, color[2] * k, 1.0)
    pts = []
    for i in range(rings + 1):
        t = i / rings
        z = top.z - length * t
        sx = r_top + (rx - r_top) * t; sy = r_top + (ry - r_top) * t
        pts.append([(top.x + sx * math.cos(2 * math.pi * s / segs), top.y + sy * math.sin(2 * math.pi * s / segs), z) for s in range(segs + 1)])
    for i in range(rings):
        for s in range(segs):
            q = [pts[i][s], pts[i + 1][s], pts[i + 1][s + 1], pts[i][s + 1]]
            CONES.face(q, "M_lightcone", [(s / segs, i / rings), (s / segs, (i + 1) / rings), ((s + 1) / segs, (i + 1) / rings), ((s + 1) / segs, i / rings)], col)

# ============================================================== building parts
WALLS = ["M_tile_facade", "M_tile_square", "M_plaster_white", "M_plaster_beige", "M_plaster_05", "M_plaster_worn", "M_concrete"]

def window(B, fr, a, b, z0, z1, r, style="", ground_near=False):
    """Recessed aluminium sash window: projecting sill, two sliding panes at different depths, optional hood /
    grille / screen / rain-shutter box, streak decal under the sill."""
    T = 0.25
    w = b - a
    sill = r.choice(["M_concrete", "M_alu", "M_metal_painted"])
    fr.box(B, a - 0.05, b + 0.05, z0 - 0.07, z0, -T, 0.05, sill)          # projecting sill
    if DETAIL:
        fr.box(B, a - 0.05, b + 0.05, z0 - 0.09, z0 - 0.07, 0.0, 0.05, sill)  # drip lip
    roll = r.random()
    lit = roll < 0.26
    frosted = (not lit) and roll < 0.4
    gm = "M_glass"
    if lit:
        gm = r.choice(["M_window_lit_warm", "M_window_curtain", "M_window_curtain", "M_window_lit_cool"])
    elif frosted:
        gm = "M_frosted_panel"
    fm = r.choice(["M_alu", "M_alu", "M_alu", "M_steel_dark", "M_wood_dark"]) if style != "house" else r.choice(["M_alu", "M_wood_dark"])
    # outer frame (depth -0.16..-0.06)
    fr.box(B, a, b, z0, z0 + 0.05, -0.17, -0.06, fm)
    fr.box(B, a, b, z1 - 0.05, z1, -0.17, -0.06, fm)
    fr.box(B, a, a + 0.05, z0, z1, -0.17, -0.06, fm)
    fr.box(B, b - 0.05, b, z0, z1, -0.17, -0.06, fm)
    mid = (a + b) / 2
    if w > 0.7:
        # two sliding panes: left pane outer (-0.10), right pane inner (-0.135), overlapping meeting stiles
        fr.quad(B, a + 0.05, mid + 0.02, z0 + 0.05, z1 - 0.05, -0.11, gm)
        fr.quad(B, mid - 0.02, b - 0.05, z0 + 0.05, z1 - 0.05, -0.14, gm)
        fr.box(B, mid - 0.01, mid + 0.035, z0 + 0.05, z1 - 0.05, -0.12, -0.095, fm)
        fr.box(B, mid - 0.035, mid + 0.01, z0 + 0.05, z1 - 0.05, -0.15, -0.125, fm)
        if DETAIL and r.random() < 0.35 and not lit:   # insect screen on one half
            fr.box(B, mid, b - 0.05, z0 + 0.05, z1 - 0.05, -0.085, -0.08, "M_ac_grille", skip=("back",))
    else:
        fr.quad(B, a + 0.05, b - 0.05, z0 + 0.05, z1 - 0.05, -0.12, gm)
    if lit and r.random() < 0.6:
        light("point", fr.p(mid, (z0 + z1) / 2, 0.6), MATDEF[gm]["emit"], 6, 3)
    if not DETAIL:
        return
    # security grille (面格子) on low / small windows, more on houses
    if (ground_near or style == "house" or w < 1.0) and r.random() < 0.45:
        n = max(4, int(w / 0.11))
        gmat = r.choice(["M_alu", "M_steel_dark"])
        for k in range(n):
            uu = a + (k + 0.5) * w / n
            fr.box(B, uu - 0.008, uu + 0.008, z0, z1, 0.03, 0.05, gmat, skip=("top", "bottom"))
        for vv in (z0 + 0.02, z1 - 0.04):
            fr.box(B, a - 0.02, b + 0.02, vv, vv + 0.03, 0.0, 0.055, gmat)
    elif r.random() < 0.28:   # small concrete hood (庇) over the window
        fr.box(B, a - 0.15, b + 0.15, z1 + 0.06, z1 + 0.13, 0, 0.35, "M_concrete")
        drip(fr.p(a - 0.15, z1 + 0.06, 0.35), fr.p(b + 0.15, z1 + 0.06, 0.35))
        decal(fr, a - 0.12, b + 0.12, z1 + 0.13, z1 + 0.6, "soot", 0.35, r=r)
    if style == "house" and r.random() < 0.6:  # rain-shutter box (戸袋) beside the window
        side = a - 0.55 if r.random() < 0.5 else b
        fr.bbox(B, side, side + 0.55, z0 - 0.05, z1 + 0.05, 0.0, 0.12, r.choice(["M_metal_painted", "M_alu", "M_paint_cream"]))
    if r.random() < 0.2:   # vent hood
        vu = b + 0.2 if r.random() < 0.5 else a - 0.35
        fr.bbox(B, vu, vu + 0.16, z1 - 0.2, z1 - 0.04, 0, 0.12, "M_paint_white", bev=0.01)
        decal(fr, vu - 0.15, vu + 0.31, z1 - 0.04, z1 + 0.45, "soot", 0.5, r=r)
    # dirt streaks below the sill
    if r.random() < 0.85:
        decal(fr, a - 0.02, b + 0.02, z0 - 0.09 - r.uniform(0.5, 1.3), z0 - 0.08, "streak", r.uniform(0.5, 1.0), r=r)

def facade_with_openings(B, fr, u0, u1, fz, fh, openings, wall, r, style=""):
    """Wall band for one floor with rectangular openings [(ou0, ou1, v0, v1)] relative to fz."""
    T = 0.25
    v_lo = min(o[2] for o in openings); v_hi = max(o[3] for o in openings)
    fr.box(B, u0, u1, fz, fz + v_lo, -T, 0, wall)
    fr.box(B, u0, u1, fz + v_hi, fz + fh, -T, 0, wall)
    cur = u0
    for (a, b, v0, v1) in sorted(openings):
        if a > cur:
            fr.box(B, cur, a, fz + v_lo, fz + v_hi, -T, 0, wall)
        if v0 > v_lo:
            fr.box(B, a, b, fz + v_lo, fz + v0, -T, 0, wall)
        if v1 < v_hi:
            fr.box(B, a, b, fz + v1, fz + v_hi, -T, 0, wall)
        window(B, fr, a, b, fz + v0, fz + v1, r, style)
        cur = b
    if cur < u1:
        fr.box(B, cur, u1, fz + v_lo, fz + v_hi, -T, 0, wall)

def facade_ribbon(B, fr, u0, u1, fz, fh, wall, r):
    T = 0.25
    fr.box(B, u0, u1, fz, fz + 0.85, -T, 0, wall)
    fr.box(B, u0, u1, fz + 2.2, fz + fh, -T, 0, wall)
    fr.box(B, u0, u0 + 0.3, fz + 0.85, fz + 2.2, -T, 0, wall)
    fr.box(B, u1 - 0.3, u1, fz + 0.85, fz + 2.2, -T, 0, wall)
    n = max(2, int((u1 - u0 - 0.6) / 1.2))
    pw = (u1 - u0 - 0.6) / n
    for i in range(n):
        window(B, fr, u0 + 0.3 + i * pw, u0 + 0.3 + (i + 1) * pw, fz + 0.85, fz + 2.2, r)
    if DETAIL and r.random() < 0.5:   # vertical aluminium fins
        for i in range(n + 1):
            uu = u0 + 0.3 + i * pw
            fr.box(B, uu - 0.03, uu + 0.03, fz + 0.6, fz + 2.45, 0, 0.22, "M_alu")

def ac_unit(B, fr, u, v, o, r, bracket=False, pipe_to=None):
    """Outdoor AC unit: bevelled body, recessed fan with guard rings and bars, side grille, feet or wall bracket,
    insulated refrigerant pipes into a slim duct running to the wall. u = left edge, v = bottom, o = wall offset."""
    w, h, d = 0.8, 0.56, 0.28
    o0 = o + (0.06 if not bracket else 0.1)
    CTXr = CTX["rust"]; CTX["rust"] = max(CTXr, r.uniform(0.3, 1.0))
    fr.bbox(B, u, u + w, v + 0.04, v + 0.04 + h, o0, o0 + d, "M_ac_unit", bev=0.015)
    cu, cv = u + w * 0.38, v + 0.04 + h / 2
    c = fr.p(cu, cv, o0 + d + 0.012)
    if DETAIL:
        disc(B, fr.p(cu, cv, o0 + d + 0.001), fr.n, 0.2, "M_ac_grille", segs=16)
        for rr in (0.07, 0.13, 0.19):
            ring(B, c, fr.n, rr, 0.005, "M_ac_grille", segs=16, sides=3)
        for k in range(4):
            ang = math.pi / 4 + k * math.pi / 2
            p = c + (fr.t * math.cos(ang) + Vector((0, 0, math.sin(ang)))) * 0.2
            tube(B, [c, p], 0.005, "M_ac_grille", sides=3)
        # side grille panel + brand plate
        fr.quad(B, u + w * 0.72, u + w - 0.05, v + 0.1, v + h - 0.02, o0 + d + 0.002, "M_ac_grille")
        fr.quad(B, u + 0.05, u + 0.2, v + 0.07, v + 0.1, o0 + d + 0.003, "M_alu")
    else:
        fr.quad(B, cu - 0.2, cu + 0.2, cv - 0.2, cv + 0.2, o0 + d + 0.002, "M_ac_grille")
    if bracket:
        for uu in (u + 0.1, u + w - 0.1):
            fr.box(B, uu - 0.02, uu + 0.02, v, v + 0.04, 0, o0 + d, "M_steel_dark")
            tube(B, [fr.p(uu, v - 0.35, 0.01), fr.p(uu, v + 0.01, o0 + d - 0.03)], 0.012, "M_steel_dark", sides=4)
        decal(fr, u - 0.05, u + w + 0.05, v - 1.1, v - 0.02, "rust", 0.7, r=r)
    else:
        for uu in (u + 0.08, u + w - 0.12):
            fr.box(B, uu, uu + 0.04, v, v + 0.04, o0 + 0.02, o0 + d - 0.02, "M_rubber")
    if DETAIL:
        # insulated pipes out of the right side, into a slim duct to the wall
        pu = u + w + 0.04
        p0 = fr.p(u + w - 0.02, v + 0.2, o0 + 0.12)
        p1 = fr.p(pu + 0.06, v + 0.2, o0 + 0.12)
        p2 = fr.p(pu + 0.06, v + 0.2, 0.05)
        tube(B, [p0, p1, p2], 0.022, "M_paint_white", sides=5)
        tube(B, [fr.p(u + w - 0.02, v + 0.12, o0 + 0.18), fr.p(pu + 0.12, v + 0.12, o0 + 0.18), fr.p(pu + 0.12, v + 0.12, 0.05)], 0.012, "M_copper", sides=4)
        if pipe_to is not None:
            z_end = pipe_to
            lo_, hi_ = sorted((v + 0.12, z_end))
            fr.bbox(B, pu + 0.01, pu + 0.13, lo_, hi_ + 0.1, 0, 0.08, "M_duct_beige", bev=0.01)
            fr.bbox(B, pu - 0.01, pu + 0.15, hi_ + 0.1, hi_ + 0.22, 0, 0.1, "M_duct_beige", bev=0.01)  # wall cap
    CTX["rust"] = CTXr

def meter_cluster(B, fr, u, v, r, gas=False):
    """Electric meter box + gas meter with yellow gas pipe (both typical on Tokyo facades)."""
    fr.bbox(B, u, u + 0.28, v, v + 0.4, 0, 0.14, r.choice(["M_ac_unit", "M_paint_cream"]), bev=0.01)
    disc(B, fr.p(u + 0.14, v + 0.24, 0.142), fr.n, 0.085, "M_meter_face", segs=12)
    ring(B, fr.p(u + 0.14, v + 0.24, 0.142), fr.n, 0.09, 0.008, "M_black", segs=12)
    tube(B, [fr.p(u + 0.14, v, 0.06), fr.p(u + 0.14, 0.05, 0.06)], 0.018, "M_pvc_grey", sides=4)
    if gas:
        gu = u + 0.01
        fr.bbox(B, gu, gu + 0.26, v - 0.6, v - 0.25, 0.02, 0.2, "M_paint_cream", bev=0.012)
        fr.quad(B, gu + 0.05, gu + 0.21, v - 0.42, v - 0.32, 0.202, "M_meter_face")
        tube(B, [fr.p(gu + 0.06, v - 0.6, 0.1), fr.p(gu + 0.06, 0.25, 0.1), fr.p(gu + 0.06, 0.25, 0.04), fr.p(gu + 0.06, 0.0, 0.04)], 0.02, "M_paint_yellow", sides=5)
        tube(B, [fr.p(gu + 0.2, v - 0.25, 0.1), fr.p(gu + 0.2, v + 0.3, 0.1), fr.p(gu + 0.2, v + 0.3, 0.03)], 0.016, "M_paint_yellow", sides=5)
        decal(fr, gu - 0.05, gu + 0.31, v - 1.4, v - 0.6, "rust", 0.5, r=r)

def downpipe(B, fr, u, top, r, offset_at=None):
    """Rain downpipe from a roof scupper to the ground with brackets, an optional offset (swan neck) and a shoe."""
    mat = r.choice(["M_pvc_grey", "M_pvc_grey", "M_duct_beige", "M_galv"])
    o = 0.09
    fr.bbox(B, u - 0.1, u + 0.1, top - 0.05, top + 0.25, 0, 0.16, mat, bev=0.01)          # collector head
    pts = [fr.p(u, top - 0.05, o)]
    if offset_at:
        z_a, du = offset_at
        pts += [fr.p(u, z_a + 0.3, o), fr.p(u + du, z_a, o)]
        ub = u + du
    else:
        ub = u
    pts += [fr.p(ub, 0.32, o), fr.p(ub, 0.12, o + 0.12), fr.p(ub, 0.08, o + 0.24)]
    tube(B, pts, 0.045, mat, sides=8 if DETAIL else 5)
    if DETAIL:
        z = 0.9
        while z < top - 0.3:
            uu = ub if (not offset_at or z < offset_at[0]) else u
            fr.box(B, uu - 0.055, uu + 0.055, z, z + 0.04, 0.0, o + 0.05, "M_galv")
            z += 1.8
    end = fr.p(ub, 0.0, o + 0.3)
    WETSPOTS.append((end.x, end.y, 0.9, 0.55))
    decal(fr, ub - 0.18, ub + 0.18, 0.0, 0.7, "moss", 0.6, r=r)

def conduit(B, fr, u, z0, z1, r):
    mat = r.choice(["M_pvc_grey", "M_galv", "M_duct_beige"])
    tube(B, [fr.p(u, z0, 0.035), fr.p(u, z1, 0.035)], 0.018, mat, sides=4)
    z = z0 + 0.6
    while z < z1:
        fr.box(B, u - 0.03, u + 0.03, z, z + 0.025, 0, 0.055, "M_galv")
        z += 1.2
    if r.random() < 0.7:
        jz = r.uniform(z0 + 0.5, z1 - 0.3)
        fr.bbox(B, u - 0.09, u + 0.09, jz, jz + 0.18, 0, 0.08, mat, bev=0.008)

def canopy(B, fr, u0, u1, z, depth, r):
    """Flat steel shop canopy (庇) with a fascia lip, brackets, downlights and a drip edge."""
    mat = r.choice(["M_metal_painted", "M_alu", "M_galv"])
    fr.bbox(B, u0, u1, z, z + 0.06, 0.0, depth, mat, bev=0.01)
    fr.bbox(B, u0, u1, z - 0.08, z + 0.1, depth - 0.04, depth, mat, bev=0.01)
    for uu in (u0 + 0.15, u1 - 0.15):
        tube(B, [fr.p(uu, z - 0.6, 0.01), fr.p(uu, z - 0.02, depth - 0.1)], 0.015, "M_steel_dark", sides=4)
    drip(fr.p(u0 + 0.05, z - 0.08, depth + 0.01), fr.p(u1 - 0.05, z - 0.08, depth + 0.01))
    if r.random() < 0.85:
        for k in range(max(1, int((u1 - u0) / 1.4))):
            lu = u0 + (k + 0.5) * (u1 - u0) / max(1, int((u1 - u0) / 1.4))
            fr.box(B, lu - 0.07, lu + 0.07, z - 0.012, z, depth * 0.5 - 0.07, depth * 0.5 + 0.07, "M_steel_dark", faces={"bottom": ("M_lamp_warm", None)})
            light("spot", fr.p(lu, z - 0.05, depth * 0.5), (1.0, 0.78, 0.5), 70, 5, spot_deg=90)
            light_cone(fr.p(lu, z - 0.02, depth * 0.5), z - 0.6, *frame_radii(fr, 0.6, min(0.32, depth * 0.45)), (1.0, 0.75, 0.45), 0.06, r_top=0.05, segs=12)
    decal(fr, u0, u1, z - 0.9, z, "streak", 0.5, o=0.006, r=r)

def awning(B, fr, u0, u1, z, r):
    """Fabric shop awning on a tube frame, with valance and side cheeks; drips off the valance."""
    am = r.choice(["M_awning_red", "M_awning_blue", "M_awning_green"])
    dep, drop = 0.95, 0.42
    a0, a1 = fr.p(u0, z, 0.0), fr.p(u1, z, 0.0)
    b0, b1 = fr.p(u0, z - drop, dep), fr.p(u1, z - drop, dep)
    quad(B, *front_order(fr, b0, b1, a1, a0), am)
    quad(B, *front_order(fr, a0, a1, b1, b0), am)
    vh = 0.22
    fr.quad(B, u0, u1, z - drop - vh, z - drop, dep, am)
    fr.box(B, u0, u1, z - drop - vh, z - drop, dep - 0.004, dep - 0.002, am, skip=("front",))
    for uu in (u0, u1):
        tri = [fr.p(uu, z, 0.0), fr.p(uu, z - drop, dep), fr.p(uu, z - drop - vh * 0.6, 0.0)]
        B.face(tri, am); B.face(list(reversed(tri)), am)
    if DETAIL:
        tube(B, [fr.p(u0, z - drop, dep), fr.p(u1, z - drop, dep)], 0.015, "M_steel_dark", sides=4)
        for uu in (u0 + 0.02, u1 - 0.02):
            tube(B, [fr.p(uu, z - 0.75, 0.01), fr.p(uu, z - drop, dep)], 0.012, "M_steel_dark", sides=4)
    drip(fr.p(u0 + 0.05, z - drop - vh, dep + 0.01), fr.p(u1 - 0.05, z - drop - vh, dep + 0.01))
    # small warm fixture under most awnings (shopfront light; keeps the street-level facades readable)
    if DETAIL and (int(abs(u0) * 100) + int(z * 10)) % 10 < 8:
        mid = (u0 + u1) / 2
        fr.box(B, mid - 0.14, mid + 0.14, z - 0.3, z - 0.18, 0.0, 0.09, "M_steel_dark", faces={"bottom": ("M_lamp_warm", None), "front": ("M_lamp_warm", None)})
        light("point", fr.p(mid, z - 0.32, 0.25), (1.0, 0.8, 0.55), 24, 4.0)

def bracket_lamp(B, fr, u, z, r, color=(1.0, 0.72, 0.42), cone=True):
    tube(B, [fr.p(u, z, 0.0), fr.p(u, z + 0.12, 0.2), fr.p(u, z + 0.12, 0.42)], 0.015, "M_steel_dark", sides=4)
    c = fr.p(u, z + 0.02, 0.45)
    cylinder(B, c.x, c.y, z - 0.02, z + 0.1, 0.13, 0.05, "M_steel_dark", segs=10, caps=False)
    disc(B, (c.x, c.y, z - 0.015), (0, 0, -1), 0.12, "M_lamp_warm", segs=10)
    light("spot", (c.x, c.y, z - 0.06), color, 80, 5, spot_deg=100)
    if cone:
        light_cone((c.x, c.y, z - 0.03), min(2.2, z - 0.45), *frame_radii(fr, 0.75, 0.4), color, 0.07, r_top=0.11, segs=14)
    decal(fr, u - 0.25, u + 0.25, z + 0.1, z + 0.7, "soot", 0.35, r=r)

def lantern(B, fr, u, v_top, r):
    lr = rect(pick("lantern", r))
    c = fr.p(u, 0, 0.35)
    h, rad = 0.55, 0.2
    cylinder(B, c.x, c.y, v_top - h, v_top, rad, rad, "M_signs", segs=12, caps=True, cap_mat="M_lantern_cap",
             rect=lr, rings=4, profile=lambda t: 0.72 + 0.28 * math.sin(math.pi * t))
    tube(B, [fr.p(u, v_top, 0.35), fr.p(u, v_top + 0.2, 0.35), fr.p(u, v_top + 0.2, 0.0)], 0.008, "M_wire")
    light("point", (c.x, c.y, v_top - h / 2), (1.0, 0.32, 0.12), 22, 3.5)

def fascia_sign(B, fr, u0, u1, z, r, lit=True):
    hr = rect(pick("hsign", r))
    w = u1 - u0
    sw = min(w - 0.4, 3.2); sh = min(sw / ATLAS_ASPECT(hr), 0.7, GF_H - 0.2 - z); sw = sh * ATLAS_ASPECT(hr)
    mid = (u0 + u1) / 2; su = mid - sw / 2
    fr.bbox(B, su, su + sw, z, z + sh, 0.04, 0.2, "M_metal_painted", bev=0.012, faces={"front": ("M_signs", hr)})
    fr.box(B, su - 0.02, su + sw + 0.02, z + sh, z + sh + 0.025, 0.02, 0.22, "M_alu")
    for uu in (su + 0.2, su + sw - 0.2):
        fr.box(B, uu - 0.03, uu + 0.03, z + 0.1, z + 0.16, 0.0, 0.04, "M_steel_dark")
    if lit:
        light("point", fr.p(mid, z + 0.4, 0.8), sign_color(hr), 28, 4.5)
    decal(fr, su, su + sw, z - 0.7, z, "rust" if r.random() < 0.4 else "streak", 0.45, r=r)
    return sh

def blade_sign(B, fr, uu, z0, sh, r):
    vr = rect(pick("vsign", r))
    sw = sh * ATLAS_ASPECT(vr)
    o0 = 0.32
    fr.bbox(B, uu - 0.08, uu + 0.08, z0, z0 + sh, o0, o0 + sw, "M_metal_painted", bev=0.012,
            faces={"left": ("M_signs", vr), "right": ("M_signs", vr)})
    fr.box(B, uu - 0.09, uu + 0.09, z0 + sh, z0 + sh + 0.04, o0 - 0.01, o0 + sw + 0.01, "M_alu")
    for k in (0.25, sh - 0.25):
        fr.box(B, uu - 0.025, uu + 0.025, z0 + k, z0 + k + 0.05, 0, o0, "M_steel_dark")
        if DETAIL:
            tube(B, [fr.p(uu, z0 + k - 0.35, 0.01), fr.p(uu, z0 + k, o0 * 0.9)], 0.012, "M_steel_dark", sides=4)
    light("point", fr.p(uu, z0 + sh / 2, o0 + sw / 2), sign_color(vr), 22, 4.5)
    decal(fr, uu - 0.12, uu + 0.12, z0 - 0.8, z0 + 0.3, "rust", 0.6, r=r)

def balcony(B, fr, u0, u1, fz, r, kind):
    """Balcony: slab with drip edge, solid / steel-rail / frosted-panel front, side screens, and life:
    laundry, futon, plants, AC unit, junk."""
    a, b = u0 + 0.15, u1 - 0.15
    D = 1.0
    fr.box(B, a, b, fz - 0.14, fz + 0.06, 0, D, "M_concrete")
    if DETAIL:
        fr.box(B, a, b, fz - 0.17, fz - 0.14, D - 0.05, D, "M_concrete")   # drip nose
    drip(fr.p(a + 0.1, fz - 0.17, D + 0.01), fr.p(b - 0.1, fz - 0.17, D + 0.01))
    H = 1.1
    if kind == "solid":
        pm = r.choice(["M_plaster_white", "M_tile_square", "M_concrete", "M_plaster_beige"])
        fr.box(B, a, b, fz + 0.06, fz + H, D - 0.1, D, pm)
        fr.box(B, a - 0.01, b + 0.01, fz + H, fz + H + 0.04, D - 0.12, D + 0.02, "M_alu")
        decal(fr, a, b, fz - 0.17 - 0.8, fz + 0.4, "streak", 0.6, o=D + 0.004, r=r)
    elif kind == "rail":
        rm = r.choice(["M_steel_dark", "M_alu", "M_paint_cream", "M_paint_green"])
        fr.box(B, a, b, fz + 0.06, fz + 0.2, D - 0.1, D, "M_concrete")
        for vv in (fz + H - 0.05, fz + 0.28):
            fr.bbox(B, a, b, vv, vv + 0.05, D - 0.07, D - 0.02, rm, bev=0.008)
        n = int((b - a) / 0.11)
        for k in range(1, n):
            uu = a + k * (b - a) / n
            fr.box(B, uu - 0.008, uu + 0.008, fz + 0.2, fz + H - 0.05, D - 0.055, D - 0.04, rm, skip=("top", "bottom"))
    else:  # frosted panels in a steel frame
        fm = r.choice(["M_alu", "M_steel_dark"])
        fr.box(B, a, b, fz + 0.06, fz + 0.15, D - 0.1, D, "M_concrete")
        fr.quad(B, a, b, fz + 0.15, fz + H - 0.06, D - 0.04, "M_frosted_panel")
        fr.box(B, a, b, fz + 0.15, fz + H - 0.06, D - 0.065, D - 0.06, "M_frosted_panel", skip=("front", "top", "bottom", "left", "right"))
        fr.bbox(B, a, b, fz + H - 0.06, fz + H, D - 0.08, D, fm, bev=0.008)
        n = max(2, int((b - a) / 1.2))
        for k in range(n + 1):
            uu = a + k * (b - a) / n
            fr.box(B, uu - 0.02, uu + 0.02, fz + 0.15, fz + H - 0.06, D - 0.075, D - 0.03, fm)
    for uu in (a, b - 0.08):   # side screens
        fr.box(B, uu, uu + 0.08, fz + 0.06, fz + H, 0, D - 0.1, r.choice(["M_concrete", "M_frosted_panel"]))
    if not DETAIL:
        return
    # life on the balcony
    if r.random() < 0.65:
        ac_unit(B, fr, a + 0.15, fz + 0.06, 0.05, r, pipe_to=fz + 1.9)
    if r.random() < 0.6:   # laundry pole on hangers, clothes
        pz = fz + 1.95
        for uu in (a + 0.25, b - 0.25):
            fr.box(B, uu - 0.01, uu + 0.01, pz, fz + 2.6, 0.62, 0.64, "M_alu")
        tube(B, [fr.p(a + 0.15, pz, 0.63), fr.p(b - 0.15, pz, 0.63)], 0.016, "M_alu", sides=5)
        uu = a + 0.3
        while uu < b - 0.5:
            wdt = r.uniform(0.25, 0.6); hgt = r.uniform(0.35, 0.8)
            m = r.choice(["M_cloth_white", "M_cloth_blue", "M_cloth_pink", "M_cloth_grey", "M_cloth_navy", "M_cloth_white"])
            if r.random() < 0.8:
                cloth(B, fr.p(uu, pz - 0.02, 0.63), fr.t, wdt, hgt, m, sag=0.02, wave=0.05, seed=r.randint(0, 999))
            uu += wdt + r.uniform(0.05, 0.25)
    if kind != "panel" and r.random() < 0.18:   # futon over the railing
        fu = r.uniform(a + 0.3, b - 1.3)
        fr.bbox(B, fu, fu + 1.0, fz + H - 0.02, fz + H + 0.06, D - 0.12, D + 0.08, "M_futon", bev=0.02, wear=False)
        fr.bbox(B, fu, fu + 1.0, fz + H - 0.75, fz + H + 0.04, D + 0.02, D + 0.1, "M_futon", bev=0.02, wear=False)
    if r.random() < 0.6:   # pots / junk along the front
        uu = b - 0.3
        for k in range(r.randint(1, 4)):
            rr = r.uniform(0.1, 0.17)
            c = fr.p(uu - k * 0.38, 0, D - 0.3)
            cylinder(B, c.x, c.y, fz + 0.06, fz + 0.06 + rr * 1.5, rr * 0.8, rr, r.choice(["M_terracotta", "M_plastic_green", "M_styrofoam"]), segs=8)
            for j in range(3):
                blob(B, c.x + r.uniform(-0.05, 0.05), c.y + r.uniform(-0.05, 0.05), fz + 0.06 + rr * 1.5 + rr * 0.6, rr, rr, rr * 1.1,
                     r.choice(["M_plant", "M_plant_b", "M_plant_dead"]), seed=r.randint(0, 9999), lat=4, lon=6, jitter=0.3)
    if r.random() < 0.3:
        fr.bbox(B, a + 1.0, a + 1.45, fz + 0.06, fz + 0.4, 0.15, 0.5, r.choice(["M_cardboard", "M_styrofoam", "M_bin_blue"]), bev=0.015, wear=False)

def steel_stair(B, fr, u_lo, z_top, r, going_right=True):
    """External steel stair running along the facade from the ground to a landing at z_top (zakkyo 2F bars)."""
    sgn = 1 if going_right else -1
    n = int(round(z_top / 0.22))
    run = n * 0.21
    o0, o1 = 0.05, 0.9
    mat = r.choice(["M_steel_dark", "M_paint_green", "M_paint_cream"])
    CTXr = CTX["rust"]; CTX["rust"] = 1.0
    for k in range(1, n):
        u = u_lo + sgn * k * run / n
        z = k * z_top / n
        fr.box(B, min(u, u + sgn * 0.24), max(u, u + sgn * 0.24), z - 0.035, z, o0 + 0.04, o1 - 0.04, "M_metal_plate")
    for oo in (o0, o1 - 0.04):   # stringers
        tube(B, [fr.p(u_lo, -0.05, oo + 0.02), fr.p(u_lo + sgn * run, z_top - 0.1, oo + 0.02)], 0.06, mat, sides=4)
    # landing + posts + rails
    lu0, lu1 = sorted((u_lo + sgn * run, u_lo + sgn * (run + 1.1)))
    fr.box(B, lu0, lu1, z_top - 0.08, z_top, o0, o1 + 0.1, "M_metal_plate")
    for uu in (lu0 + 0.05, lu1 - 0.05):
        fr.box(B, uu - 0.04, uu + 0.04, 0, z_top - 0.08, o1 - 0.02, o1 + 0.06, mat)
    rail_o = o1 + 0.04
    tube(B, [fr.p(u_lo, 0.95, rail_o), fr.p(u_lo + sgn * run, z_top + 0.95, rail_o)], 0.022, mat, sides=6)
    tube(B, [fr.p(u_lo, 0.5, rail_o), fr.p(u_lo + sgn * run, z_top + 0.5, rail_o)], 0.015, mat, sides=4)
    for k in range(0, n + 1, 3):
        u = u_lo + sgn * k * run / n
        tube(B, [fr.p(u, k * z_top / n, rail_o), fr.p(u, k * z_top / n + 0.95, rail_o)], 0.015, mat, sides=4)
    far_u = lu1 if going_right else lu0
    tube(B, [fr.p(u_lo + sgn * run, z_top + 0.95, rail_o), fr.p(far_u, z_top + 0.95, rail_o), fr.p(far_u, z_top + 0.95, 0.02)], 0.022, mat, sides=6)
    tube(B, [fr.p(u_lo + sgn * run, z_top + 0.5, rail_o), fr.p(far_u, z_top + 0.5, rail_o)], 0.015, mat, sides=4)
    # steel door at the landing
    du = (lu0 + lu1) / 2
    fr.bbox(B, du - 0.45, du + 0.45, z_top, z_top + 2.05, -0.02, 0.03, r.choice(["M_metal_painted", "M_paint_cream"]), bev=0.008)
    fr.box(B, du + 0.3, du + 0.36, z_top + 0.95, z_top + 1.0, 0.03, 0.07, "M_alu")
    bracket_lamp(B, fr, du + 0.55, z_top + 2.3, r, cone=False)
    drip(fr.p(lu0, z_top - 0.08, o1 + 0.1), fr.p(lu1, z_top - 0.08, o1 + 0.1))
    CTX["rust"] = CTXr
    return sorted((u_lo, u_lo + sgn * (run + 1.1)))

def roof_clutter(B, fr, u0, u1, top, depth, r, style):
    w = u1 - u0
    if r.random() < 0.55:   # panel water tank on a steel stand with ladder
        cu = r.uniform(u0 + 1.2, max(u0 + 1.3, u1 - 2.2))
        z = top + 0.12
        sh = 0.8
        for du in (0, 1.5):
            for do in (-1.4, -2.8):
                fr.box(B, cu + du - 0.05, cu + du + 0.05, z, z + sh, do - 0.05, do + 0.05, "M_steel_dark")
        fr.bbox(B, cu - 0.1, cu + 1.6, z + sh, z + sh + 1.3, -3.0, -1.2, r.choice(["M_galv", "M_paint_cream", "M_ac_unit"]), bev=0.02)
        if DETAIL:
            for k in range(1, 4):
                fr.box(B, cu - 0.11, cu + 1.61, z + sh + k * 0.32, z + sh + k * 0.32 + 0.025, -3.01, -1.19, "M_galv")
            tube(B, [fr.p(cu + 1.62, z, -1.25), fr.p(cu + 1.62, z + sh + 1.4, -1.25)], 0.015, "M_galv", sides=4)
            tube(B, [fr.p(cu + 1.62, z, -1.55), fr.p(cu + 1.62, z + sh + 1.4, -1.55)], 0.015, "M_galv", sides=4)
            for k in range(7):
                zz = z + 0.2 + k * 0.3
                tube(B, [fr.p(cu + 1.62, zz, -1.25), fr.p(cu + 1.62, zz, -1.55)], 0.01, "M_galv", sides=3)
    elif r.random() < 0.4:  # cylindrical FRP tank
        c = fr.p(u0 + w * 0.5, 0, -depth * 0.5)
        cylinder(B, c.x, c.y, top + 0.12, top + 1.7, 0.6, 0.6, r.choice(["M_galv", "M_paint_cream"]), segs=12)
    if r.random() < 0.55:   # TV antenna (Yagi) on a mast with guy wires
        a = fr.p(u0 + r.uniform(0.5, w - 0.5), top + 0.12, -depth * r.uniform(0.25, 0.6))
        tube(B, [a, a + Vector((0, 0, 3.0))], 0.022, "M_galv", sides=5)
        for zz, ln in ((2.8, 1.4), (2.3, 1.1)):
            boom_a = a + Vector((0, 0, zz)) - fr.n * ln * 0.5
            boom_b = a + Vector((0, 0, zz)) + fr.n * ln * 0.5
            tube(B, [boom_a, boom_b], 0.012, "M_galv", sides=4)
            for k in range(6):
                p = boom_a.lerp(boom_b, (k + 0.5) / 6)
                el = 0.5 - k * 0.04
                tube(B, [p - fr.t * el / 2, p + fr.t * el / 2], 0.006, "M_galv", sides=3)
        for dv in (fr.t, -fr.t, fr.n):
            tube(B, [a + Vector((0, 0, 2.2)), a + dv * 1.2 + Vector((0, 0, 0.05))], 0.003, "M_wire", sides=3)
    if r.random() < 0.45:   # roof AC units
        for k in range(r.randint(1, 3)):
            ac_unit(B, fr, u0 + 0.4 + k * 1.0, top + 0.12, -depth * 0.35 - 0.5, r)
    if style in ("zakkyo", "office", "mansion") and r.random() < 0.35:   # stair penthouse
        pu = r.choice([u0 + 0.2, u1 - 2.4])
        fr.box(B, pu, pu + 2.2, top + 0.12, top + 2.6, -depth + 0.3, -depth + 3.0, "M_concrete")
        fr.box(B, pu - 0.05, pu + 2.25, top + 2.6, top + 2.7, -depth + 0.25, -depth + 3.05, "M_concrete")
    if r.random() < 0.3:   # roof safety railing
        tube(B, [fr.p(u0 + 0.1, top + 2.0, -0.08), fr.p(u1 - 0.1, top + 2.0, -0.08)], 0.02, "M_galv", sides=4)
        for k in range(int(w / 1.5) + 1):
            uu = u0 + 0.1 + k * (w - 0.2) / max(1, int(w / 1.5))
            tube(B, [fr.p(uu, top + 0.95, -0.08), fr.p(uu, top + 2.0, -0.08)], 0.018, "M_galv", sides=4)

def building(B, fr, u0, u1, style=None, shop=None, floors=None, depth=9.0, seed=0, far=False, stair=None):
    """One building lot along a facade frame. Returns (top, stair_u_range or None)."""
    global DETAIL
    r = random.Random(seed)
    DETAIL = 0 if far else 1
    CTX["grime"] = r.uniform(0.4, 1.0); CTX["rust"] = r.uniform(0.3, 1.0); CTX["ground"] = False
    w = u1 - u0
    mid = (u0 + u1) / 2
    style = style or r.choice(["apartment", "mansion", "zakkyo", "zakkyo", "office", "house"])
    if style == "house":
        floors = min(floors or 2, 3)
    shop = shop or r.choice(["izakaya", "izakaya", "shutter", "shutter", "glass", "dark"])
    floors = floors or r.randint(2, 5)
    if style == "house":
        wall = r.choice(["M_corrugated", "M_wood_grey", "M_plaster_worn", "M_plaster_beige", "M_corrugated"])
    elif style == "mansion":
        wall = r.choice(["M_tile_facade", "M_tile_square", "M_plaster_white"])
    else:
        wall = r.choice(WALLS)
    gf_wall = wall if (r.random() < 0.45 or style == "house") else r.choice(["M_tile_square", "M_tile_facade", "M_concrete", "M_plaster_05"])
    band = r.choice(["M_concrete", "M_plaster_white", "M_metal_painted", "M_tile_square"])
    top = GF_H + UF_H * (floors - 1)
    T = 0.25

    # ---- masses (behind the facade, leaving a gap for window depth)
    fr.box(B, u0, u1, GF_H, top, -depth, -0.9, "M_concrete", skip=("bottom",))
    fr.box(B, u0, u1, 0, GF_H, -depth, -3.6, "M_concrete", skip=("bottom",))
    for uu in (u0, u1 - 0.12):
        fr.box(B, uu, uu + 0.12, GF_H, top, -0.9, -T, wall)
    fr.box(B, u0 - 0.01, u0, 0, top, -depth, 0, wall, skip=("front", "back", "top", "bottom", "right"))
    fr.box(B, u1, u1 + 0.01, 0, top, -depth, 0, wall, skip=("front", "back", "top", "bottom", "left"))
    if style == "house":
        # pitched tile roof sloping to the street with a deep eave and a hanging gutter
        ridge, eave_o = top + 1.4, 0.55
        fr.box(B, u0, u1, top, top + 0.1, -depth, 0.0, "M_concrete")
        a0, a1 = fr.p(u0, ridge, -depth * 0.5), fr.p(u1, ridge, -depth * 0.5)
        b0, b1 = fr.p(u0, top - 0.05, eave_o), fr.p(u1, top - 0.05, eave_o)
        quad(B, *front_order(fr, b0, b1, a1, a0), "M_roof")
        fr.box(B, u0, u1, top - 0.12, top - 0.05, 0, eave_o, "M_wood_dark")
        for uu in (u0, u1):   # gable cheek
            tri = [fr.p(uu, top, 0.0), fr.p(uu, ridge, -depth * 0.5), fr.p(uu, top, -depth * 0.5)]
            B.face(tri, wall); B.face(list(reversed(tri)), wall)
        g0, g1 = fr.p(u0 + 0.05, top - 0.12, eave_o + 0.06), fr.p(u1 - 0.05, top - 0.12, eave_o + 0.06)
        tube(B, [g0, g1], 0.055, "M_galv", sides=6)
        drip(g0 + Vector((0, 0, -0.06)), g1 + Vector((0, 0, -0.06)))
        roof_top = ridge
    else:
        fr.box(B, u0, u1, top, top + 0.12, -depth, 0.0, "M_concrete")
        fr.box(B, u0, u1, top + 0.12, top + 0.9, -0.15, 0.0, wall)
        fr.box(B, u0, u1, top + 0.12, top + 0.9, -depth, -depth + 0.15, wall)
        for uu in (u0, u1 - 0.15):
            fr.box(B, uu, uu + 0.15, top + 0.12, top + 0.9, -depth, 0, wall)
        fr.box(B, u0 - 0.02, u1 + 0.02, top + 0.9, top + 0.97, -0.2, 0.05, r.choice(["M_alu", "M_concrete", "M_metal_painted"]))  # coping
        drip(fr.p(u0 + 0.1, top + 0.9, 0.06), fr.p(u1 - 0.1, top + 0.9, 0.06)) if r.random() < 0.3 else None
        decal(fr, u0, u1, top + 0.2, top + 0.9, "streak", 0.7, r=r)
        roof_top = top + 0.97

    # ---- ground floor
    pier = 0.3
    ou0, ou1 = u0 + pier, u1 - pier
    OH = 2.55
    fr.box(B, u0, ou0, 0, GF_H, -T, 0, gf_wall)
    fr.box(B, ou1, u1, 0, GF_H, -T, 0, gf_wall)
    fr.box(B, ou0, ou1, OH, GF_H, -T, 0, gf_wall)
    if DETAIL:
        fr.box(B, u0, u1, 0, 0.12, 0, 0.03, "M_concrete")   # plinth
        decal(fr, u0, u1, 0.0, r.uniform(0.5, 0.9), "base", r.uniform(0.6, 1.0), o=0.035, r=r)
    room_d = 3.6
    fr.box(B, ou0, ou1, 0, 0.04, -room_d, -T, "M_concrete", skip=("bottom",))
    fr.box(B, ou0, ou1, OH + 0.3, OH + 0.35, -room_d, -T, "M_interior_wall")
    fr.box(B, ou0 - 0.05, ou0, 0, OH + 0.35, -room_d, -T, "M_interior_wall")
    fr.box(B, ou1, ou1 + 0.05, 0, OH + 0.35, -room_d, -T, "M_interior_wall")
    fr.box(B, ou0, ou1, OH, OH + 0.35, -T - 0.01, -T + 0.02, "M_interior_wall")

    lit_shop = shop in ("izakaya", "glass")
    if shop == "shutter":
        mat = r.choice(["M_shutter", "M_shutter_rust"])
        fr.box(B, ou0, ou1, 0, OH, -0.2, -0.17, mat)
        fr.bbox(B, ou0 - 0.05, ou1 + 0.05, OH - 0.34, OH + 0.02, -0.17, 0.02, "M_metal_painted", bev=0.015)  # shutter box
        for uu in (ou0, ou1 - 0.06):   # guide rails
            fr.box(B, uu, uu + 0.06, 0, OH - 0.34, -0.2, -0.1, "M_galv")
        fr.bbox(B, ou0, ou1, 0, 0.06, -0.18, -0.12, "M_alu", bev=0.008)  # bottom bar
        if DETAIL:
            for uu in (mid - 0.5, mid + 0.4):
                fr.box(B, uu, uu + 0.1, 0.08, 0.12, -0.17, -0.12, "M_galv")
        decal(fr, ou0, ou1, OH - 1.4, OH - 0.34, "rust", 0.5, o=-0.165, r=r)
        if r.random() < 0.75:
            for k in range(r.randint(1, 3)):
                pr = rect(pick("poster", r)); ph = 0.55; pw = ph * ATLAS_ASPECT(pr)
                pu = r.uniform(ou0 + 0.2, ou1 - 0.2 - pw)
                fr.quad(B, pu, pu + pw, 1.0 + r.uniform(-0.2, 0.3), 1.0 + ph + r.uniform(-0.2, 0.3), -0.165 + 0.002 * k, "M_signs", pr)
    else:
        frame_mat = "M_wood" if shop == "izakaya" else "M_alu"
        n_panels = max(2, int((ou1 - ou0) / 0.9))
        pw = (ou1 - ou0) / n_panels
        for i in range(n_panels + 1):
            uu = ou0 + i * pw
            fr.box(B, uu - 0.04, uu + 0.04, 0, OH, -0.24, -0.16, frame_mat)
        fr.box(B, ou0, ou1, 0, 0.12, -0.24, -0.14, frame_mat)
        fr.box(B, ou0, ou1, OH - 0.1, OH, -0.24, -0.14, frame_mat)
        if shop == "izakaya":
            # frosted glass glowing from inside (texture carries the soft interior silhouettes)
            off = r.random() * 0.5
            for i in range(n_panels):
                pa, pb = ou0 + i * pw, ou0 + (i + 1) * pw
                ua = off + (pa - ou0) / 2.0; ub = off + (pb - ou0) / 2.0
                fr.quad(B, pa, pb, 0.12, OH - 0.1, -0.2, "M_glass_izakaya", (ua, 0.0, ub, 1.0))
                for k in range(1, 6):   # kōshi lattice
                    uu = pa + k * pw / 6
                    fr.box(B, uu - 0.012, uu + 0.012, 0.12, OH - 0.1, -0.18, -0.15, "M_wood")
                fr.box(B, pa, pb, 0.9, 0.95, -0.18, -0.15, "M_wood")
            light("point", fr.p(mid, 1.9, -1.5), (1.0, 0.6, 0.3), 60, 6.5)
            nr = rect(pick("noren", r))
            nw = min(ou1 - ou0, 1.5); nh = min(0.9, nw / ATLAS_ASPECT(nr))
            nu = mid - nw / 2
            tube(B, [fr.p(nu - 0.08, OH - 0.04, 0.05), fr.p(nu + nw + 0.08, OH - 0.04, 0.05)], 0.018, "M_wood_dark", sides=5)
            fr.quad(B, nu, nu + nw, OH - 0.05 - nh, OH - 0.05, 0.05, "M_signs", nr)
            fr.quad(B, nu + nw, nu, OH - 0.05 - nh, OH - 0.05, 0.048, "M_signs", nr)   # back side
            for side_u in (ou0 + 0.35, ou1 - 0.35):
                if r.random() < 0.8:
                    lantern(B, fr, side_u, OH - 0.1, r)
        else:
            if shop == "glass":
                fr.quad(B, ou0, ou1, 0.12, OH - 0.1, -0.2, "M_glass_clear")
            else:
                fr.quad(B, ou0, ou1, 0.12, OH - 0.1, -0.2, "M_glass")
                if DETAIL and r.random() < 0.7:   # paper notices taped inside
                    pr = rect(pick("poster", r)); ph = 0.5; pw2 = ph * ATLAS_ASPECT(pr)
                    pu = r.uniform(ou0 + 0.2, ou1 - 0.2 - pw2)
                    fr.quad(B, pu, pu + pw2, 1.2, 1.2 + ph, -0.198, "M_signs", pr)
            for s in range(3):
                su = ou0 + 0.4 + s * (ou1 - ou0 - 0.8) / 2.5
                fr.box(B, su, su + 0.9, 0, 1.6, -2.8, -2.4, "M_alu")
                for lvl in (0.4, 0.8, 1.2):
                    for g in range(5):
                        gu = su + 0.05 + g * 0.17
                        m = r.choice(["M_plastic_red", "M_plastic_blue", "M_plastic_yellow", "M_plastic_green", "M_paint_white"])
                        fr.box(B, gu, gu + 0.13, lvl, lvl + r.uniform(0.15, 0.3), -2.75, -2.45, m)
            fr.box(B, ou0 + 0.2, ou1 - 0.2, 1.0, 1.05, -1.3, -0.7, "M_alu")
            if shop == "glass":
                for k in range(2):
                    lu = ou0 + (k + 1) * (ou1 - ou0) / 3
                    fr.box(B, lu - 0.6, lu + 0.6, OH + 0.27, OH + 0.3, -2.2, -1.9, "M_lamp_cool")
                light("area", fr.p(mid, OH + 0.2, -1.6), (0.85, 0.93, 1.0), 36, 6)
    # fascia sign / canopy / awning
    has_cover = False
    if shop != "shutter" or r.random() < 0.5:
        if shop in ("izakaya", "dark") and r.random() < 0.5:
            canopy(B, fr, ou0 - 0.1, ou1 + 0.1, OH + 0.12, r.uniform(0.55, 0.85), r)
            has_cover = True
            fascia_sign(B, fr, u0, u1, OH + 0.26, r, lit=lit_shop or r.random() < 0.6)
        else:
            fascia_sign(B, fr, u0, u1, OH + 0.12, r, lit=lit_shop or r.random() < 0.6)
    if not has_cover and shop in ("dark", "glass") and r.random() < 0.6:
        awning(B, fr, ou0, ou1, OH + 0.05, r)
        has_cover = True
    rr = r.random()   # the first building on each side always gets a lamp: lights the alley entrance / spawn area
    lamp_pending = DETAIL and not has_cover and ((shop != "shutter" and rr < 0.6) or u0 < 1.0)

    # ---- upper floors
    reserved = None
    if stair:
        reserved = steel_stair(B, fr, stair[0], GF_H, r, going_right=stair[1])
    for f in range(1, floors):
        fz = GF_H + UF_H * (f - 1)
        if style == "apartment":
            door_w = min(w - 1.0, 2.2)
            du = mid - door_w / 2
            facade_with_openings(B, fr, u0, u1, fz, UF_H, [(du, du + door_w, 0.05, 2.1)], wall, r, style)
            balcony(B, fr, u0, u1, fz, r, r.choice(["solid", "rail", "panel", "rail"]))
        elif style == "mansion":
            n_units = max(1, int(w / 2.6))
            ops = []
            for k in range(n_units):
                cu = u0 + (k + 0.5) * w / n_units
                ww = min(1.7, w / n_units - 0.7)
                ops.append((cu - ww / 2, cu + ww / 2, 0.05, 2.05))
            facade_with_openings(B, fr, u0, u1, fz, UF_H, ops, wall, r, style)
            kind = r.choice(["panel", "panel", "rail"])
            for k in range(n_units):
                balcony(B, fr, u0 + k * w / n_units, u0 + (k + 1) * w / n_units, fz, r, kind)
        elif style == "zakkyo":
            ww = min(w - 1.2, 2.4)
            wu = mid - ww / 2
            if reserved and f == 1 and wu < reserved[1] + 0.2 and wu + ww > reserved[0] - 0.2:
                # stair landing door occupies this floor's facade: plain wall
                fr.box(B, u0, u1, fz, fz + UF_H, -T, 0, wall)
            else:
                facade_with_openings(B, fr, u0, u1, fz, UF_H, [(wu, wu + ww, 0.9, 2.3)], wall, r, style)
            if DETAIL:
                hr = rect(pick("hsign", r))
                sh = 0.42; sw = min(ww, sh * ATLAS_ASPECT(hr))
                fr.bbox(B, mid - sw / 2, mid + sw / 2, fz + 0.3, fz + 0.3 + sh, 0.0, 0.12, "M_metal_painted", bev=0.01,
                        faces={"front": ("M_signs", hr)})
                if r.random() < 0.5:
                    light("point", fr.p(mid, fz + 0.5, 0.7), sign_color(hr), 10, 3)
            if not reserved or f > 1:
                if r.random() < 0.6:
                    ac_unit(B, fr, u0 + 0.1 if r.random() < 0.5 else u1 - 0.95, fz + 0.15, 0.0, r, bracket=True, pipe_to=fz + 1.9)
        elif style == "office":
            facade_ribbon(B, fr, u0, u1, fz, UF_H, wall, r)
        else:  # house
            n = max(1, int((w - 0.6) / 1.9))
            ops = []
            for i in range(n):
                c = u0 + (i + 0.5) * w / n
                ww = r.uniform(0.8, 1.2)
                ops.append((c - ww / 2, c + ww / 2, 0.9, 2.2))
            facade_with_openings(B, fr, u0, u1, fz, UF_H, ops, wall, r, style)
            if r.random() < 0.7:
                uu = ops[0][1] + 0.15 if ops[0][1] + 1.0 < u1 else u0 + 0.1
                ac_unit(B, fr, uu, fz + 0.25, 0.0, r, bracket=True, pipe_to=fz + 2.0)
            if DETAIL and r.random() < 0.5:   # little flower box / laundry bar under the window
                c0 = ops[0]
                fr.box(B, c0[0], c0[1], fz + 0.85, fz + 0.88, 0.0, 0.35, "M_alu")
                tube(B, [fr.p(c0[0], fz + 0.88, 0.33), fr.p(c0[1], fz + 0.88, 0.33)], 0.012, "M_alu", sides=4)
        if style in ("zakkyo", "office", "house") and DETAIL:   # floor band / slab edge
            fr.box(B, u0, u1, fz - 0.08, fz + 0.06, 0, 0.04, band)

    # ---- vertical blade sign at one end
    blade_side = None
    if style in ("zakkyo", "office", "house") and r.random() < 0.8 and floors > 1:
        sh = min(top - GF_H - 0.3, r.uniform(2.2, 3.4))
        blade_side = r.choice([0, 1])
        uu = u0 + 0.28 if blade_side == 0 else u1 - 0.28
        blade_sign(B, fr, uu, GF_H + 0.2, sh, r)

    # ---- downpipe + conduits + meters
    pu = u0 + 0.09 if blade_side == 1 else u1 - 0.09
    if style != "house" or r.random() < 0.5:
        downpipe(B, fr, pu, top + (0.85 if style != "house" else -0.15), r,
                 offset_at=(GF_H, 0.1 if pu < mid else -0.1) if (r.random() < 0.5 and style not in ("apartment", "mansion")) else None)
    if DETAIL:
        bu = u0 + 0.01 if pu > mid else u1 - 0.29          # pier B (the one without the downpipe)
        if r.random() < 0.7 and style not in ("apartment", "mansion"):
            conduit(B, fr, bu + 0.14, 1.95, top + 0.5, r)
        low = r.choice(["menu" if shop == "izakaya" else "mail", "mail", "gas", "none"])
        if r.random() < 0.75:
            meter_cluster(B, fr, bu, 1.55, r, gas=(low == "gas"))
        if low == "mail":
            for k in range(2):
                fr.bbox(B, bu, bu + 0.27, 0.95 + k * 0.3, 1.22 + k * 0.3, 0.0, 0.1,
                        r.choice(["M_metal_painted", "M_alu", "M_paint_cream"]), bev=0.006)
                fr.box(B, bu + 0.05, bu + 0.22, 1.15 + k * 0.3, 1.17 + k * 0.3, 0.1, 0.105, "M_black")
        elif low == "menu":
            pr = rect(pick("poster", r))
            fr.bbox(B, bu, bu + 0.27, 0.9, 0.9 + 0.27 / ATLAS_ASPECT(pr), 0.0, 0.04, "M_wood_dark", bev=0.006, faces={"front": ("M_signs", pr)})
        if r.random() < 0.5:   # gas pipe along the facade above the shop
            v = r.uniform(2.2, 2.45)
            tube(B, [fr.p(u0 + 0.05, v, 0.06), fr.p(u1 - 0.05, v, 0.06)], 0.025, "M_paint_yellow", sides=5)
        if r.random() < 0.5:   # cable bundle dropping from the wires to an entry
            uu = r.uniform(u0 + 0.4, u1 - 0.4)
            tube(B, [fr.p(uu, min(top, 7.5), 0.04), fr.p(uu + 0.05, 3.7, 0.04), fr.p(uu + 0.18, 3.1, 0.04)], 0.014, "M_wire", sides=3)
            tube(B, [fr.p(uu + 0.03, min(top, 7.5), 0.05), fr.p(uu + 0.08, 3.7, 0.05), fr.p(uu + 0.22, 3.2, 0.05)], 0.008, "M_wire", sides=3)
        if lamp_pending:
            bracket_lamp(B, fr, bu + 0.14, 2.75, r)
        # dirt on piers and big walls
        decal(fr, u0, u0 + pier, 0.0, r.uniform(1.0, 2.2), "streak", 0.5, o=0.004, r=r)
        if r.random() < 0.5:
            decal(fr, u0 + r.uniform(0, w - 1.5), u0 + w - r.uniform(0, 1.0), GF_H + 0.1, GF_H + r.uniform(0.8, 2.0), "tide", 0.35, r=r)
    roof_clutter(B, fr, u0, u1, top, depth, r, style) if style != "house" else None
    return roof_top, reserved

# ============================================================== street furniture & props
def utility_pole(B, x, y, lamp_dir, r, transformer=False):
    cylinder(B, x, y, 0, 11.0, 0.17, 0.12, "M_pole", segs=12)
    arms = []
    for z, Lr in ((10.4, 1.6), (9.6, 1.3), (8.6, 1.0)):
        bbox(B, x - Lr / 2, x + Lr / 2, y - 0.05, y + 0.05, z, z + 0.1, "M_steel_dark", bev=0.01)
        for k in (-Lr / 2 + 0.1, Lr / 2 - 0.1):
            cylinder(B, x + k, y, z + 0.1, z + 0.22, 0.04, 0.03, "M_paint_white", segs=6)
            arms.append(Vector((x + k, y, z + 0.2)))
        tube(B, [(x - Lr / 2 + 0.1, y, z), (x, y, z - 0.4), (x + Lr / 2 - 0.1, y, z)], 0.012, "M_steel_dark", sides=4)
    if transformer:
        cylinder(B, x + 0.4, y, 7.2, 8.3, 0.27, 0.27, "M_pvc_grey", segs=12)
        cylinder(B, x + 0.4, y, 8.3, 8.36, 0.29, 0.25, "M_pvc_grey", segs=12)
        box(B, x + 0.1, x + 0.2, y - 0.08, y + 0.08, 7.5, 7.9, "M_steel_dark")
        for k in range(3):
            cylinder(B, x + 0.3 + k * 0.1, y, 8.36, 8.5, 0.025, 0.02, "M_paint_white", segs=6)
    # street lamp: curved arm, shade, light + light cone
    lz = 5.4
    tube(B, [(x, y, lz), (x + lamp_dir * 0.5, y, lz + 0.25), (x + lamp_dir * 0.9, y, lz + 0.25)], 0.03, "M_steel_dark", sides=6)
    lx = x + lamp_dir * 0.95
    bbox(B, lx - 0.2, lx + 0.2, y - 0.1, y + 0.1, lz + 0.15, lz + 0.28, "M_steel_dark", bev=0.015, faces={"-z": ("M_lamp_cool", None)})
    light("spot", (lx, y, lz + 0.1), (0.82, 0.9, 1.0), 400, 14, spot_deg=110)
    light_cone((lx, y, lz + 0.14), 4.4, 0.95, 1.7, (0.8, 0.9, 1.0), 0.075, r_top=0.15, segs=18)
    pr = rect(pick("plate", r))
    box(B, x - 0.2, x + 0.2, y - 0.19, y - 0.17, 2.0, 2.0 + 0.4 / ATLAS_ASPECT(pr), "M_metal_painted", faces={"-y": ("M_signs", pr)})
    box(B, x - 0.2, x + 0.2, y + 0.17, y + 0.19, 2.0, 2.0 + 0.4 / ATLAS_ASPECT(pr), "M_metal_painted", faces={"+y": ("M_signs", pr)})
    for k in range(8):   # step bolts
        z = 2.4 + k * 0.45
        a = k % 2 * math.pi
        box(B, x + math.cos(a) * 0.12, x + math.cos(a) * 0.3, y - 0.015, y + 0.015, z, z + 0.03, "M_galv")
    bbox(B, x - 0.12, x + 0.12, y - 0.16, y - 0.12, 0.3, 1.9, "M_paint_yellow", bev=0.01)   # pole guard
    for k in range(5):
        z = 0.45 + k * 0.3
        box(B, x - 0.121, x + 0.121, y - 0.161, y - 0.119, z, z + 0.12, "M_black")
    return arms

def trash_pile(B, x, y, r, n=7):
    for i in range(n):
        m = r.choice(["M_trashbag", "M_trashbag", "M_trashbag_white", "M_bin_blue"]) if i else "M_trashbag"
        if m == "M_bin_blue":
            m = "M_trashbag_white"
        rx = r.uniform(0.18, 0.27)
        blob(B, x + r.uniform(-0.3, 0.3), y + r.uniform(-0.45, 0.45), rx * 0.75 + (0.25 if i > 4 else 0), rx, rx * r.uniform(0.8, 1.1), rx * 0.75, m,
             seed=r.randint(0, 9999), lat=8, lon=11, jitter=0.14)
    # crow net over the pile
    if r.random() < 0.6:
        pts = [(x - 0.45, y - 0.65, 0.02), (x + 0.45, y - 0.65, 0.02), (x + 0.45, y + 0.65, 0.02), (x - 0.45, y + 0.65, 0.02)]
        cz = 0.62
        top = [(x - 0.3, y - 0.45, cz), (x + 0.3, y - 0.45, cz), (x + 0.3, y + 0.45, cz), (x - 0.3, y + 0.45, cz)]
        quad(B, *top, "M_net")
        for i in range(4):
            a, b = pts[i], pts[(i + 1) % 4]
            c, d = top[(i + 1) % 4], top[i]
            B.face([a, b, c, d], "M_net"); B.face([d, c, b, a], "M_net")
    ground_decal(x, y, 1.6, 1.8, r.uniform(0, 3), "stain", 0.8, r=r)

def beer_crate(B, x, y, z, ang, r, mat=None, bottles=True):
    m = mat or r.choice(["M_plastic_yellow", "M_plastic_red", "M_plastic_blue", "M_plastic_yellow"])
    X_ = Xf(B, XM(x, y, z, ang))
    bbox(X_, -0.24, 0.24, -0.17, 0.17, 0.0, 0.3, m, bev=0.012, skip=("+z",), wear=False)
    box(X_, -0.22, 0.22, -0.15, 0.15, 0.03, 0.3, "M_black", skip=("+z", "-z"))   # inner walls (dark)
    for sg in (-1, 1):   # handle holes
        box(X_, sg * 0.2405 - 0.001, sg * 0.2405 + 0.001, -0.08, 0.08, 0.2, 0.25, "M_black")
    for k in range(1, 4):   # dividers
        box(X_, -0.22 + k * 0.11 - 0.005, -0.22 + k * 0.11 + 0.005, -0.15, 0.15, 0.03, 0.27, m)
    for k in range(1, 3):
        box(X_, -0.22, 0.22, -0.15 + k * 0.1 - 0.005, -0.15 + k * 0.1 + 0.005, 0.03, 0.27, m)
    if bottles:
        for i in range(4):
            for j in range(3):
                if r.random() < 0.55:
                    bx, by = -0.165 + i * 0.11, -0.1 + j * 0.1
                    cylinder(X_, bx, by, 0.03, 0.42, 0.034, 0.034, "M_glass", segs=6, rings=3,
                             profile=lambda t: 1.0 if t < 0.6 else (0.75 if t < 0.8 else 0.4), caps=True, cap_mat="M_alu")

def crate_stack(B, x, y, r):
    n = r.randint(1, 4)
    ang = r.uniform(-0.2, 0.2)
    m = r.choice(["M_plastic_yellow", "M_plastic_red", "M_plastic_blue"])
    for s in range(n):
        beer_crate(B, x + r.uniform(-0.02, 0.02), y + r.uniform(-0.02, 0.02), s * 0.302, ang + r.uniform(-0.04, 0.04), r, m, bottles=(s == n - 1))

def potted_plants(B, x, y, r, along="y"):
    for i in range(r.randint(2, 5)):
        px = x + (r.uniform(-0.1, 0.1) if along == "y" else i * 0.45)
        py = y + (i * 0.45 if along == "y" else r.uniform(-0.1, 0.1))
        kind = r.random()
        if kind < 0.25:   # styrofoam box planter
            bbox(B, px - 0.22, px + 0.22, py - 0.17, py + 0.17, 0, 0.22, "M_styrofoam", bev=0.012, wear=False)
            box(B, px - 0.2, px + 0.2, py - 0.15, py + 0.15, 0.2, 0.205, "M_soil")
            for k in range(r.randint(4, 7)):
                blob(B, px + r.uniform(-0.15, 0.15), py + r.uniform(-0.1, 0.1), 0.3, 0.09, 0.09, 0.12,
                     r.choice(["M_plant", "M_plant_b", "M_plant_dead"]), seed=r.randint(0, 9999), lat=4, lon=6, jitter=0.35)
            continue
        rr = r.uniform(0.12, 0.2)
        cylinder(B, px, py, 0, rr * 1.6, rr * 0.78, rr, "M_terracotta" if r.random() < 0.6 else "M_plastic_green", segs=10)
        cylinder(B, px, py, rr * 1.5, rr * 1.65, rr * 1.05, rr * 1.05, "M_terracotta", segs=10, caps=False)
        disc(B, (px, py, rr * 1.5), (0, 0, 1), rr * 0.95, "M_soil", segs=10)
        if kind > 0.8:   # tall ficus with a trunk
            tube(B, [(px, py, rr), (px + 0.03, py, 1.0)], 0.02, "M_wood_dark", sides=4)
            for k in range(6):
                blob(B, px + r.uniform(-0.25, 0.25), py + r.uniform(-0.2, 0.2), r.uniform(0.85, 1.35), 0.2, 0.2, 0.17,
                     r.choice(["M_plant", "M_plant_b"]), seed=r.randint(0, 9999), lat=4, lon=6, jitter=0.35)
        else:
            for k in range(r.randint(5, 9)):
                a = r.uniform(0, 2 * math.pi); d = r.uniform(0, rr * 0.9)
                s_ = rr * r.uniform(0.45, 0.75)
                blob(B, px + math.cos(a) * d, py + math.sin(a) * d, rr * 1.6 + r.uniform(0.05, rr * 1.6), s_, s_, s_ * 1.2,
                     r.choice(["M_plant", "M_plant_b", "M_plant_dead"] if r.random() < 0.3 else ["M_plant", "M_plant_b"]),
                     seed=r.randint(0, 9999), lat=4, lon=6, jitter=0.35)
    ground_decal(x, y + 0.6, 0.9, 1.6, r.uniform(0, 3), "stain", 0.4, r=r)

def bicycle(B, x, y, yaw, r, lean=0.0, fallen=False, color=None):
    """Mamachari: tyres + rims + spokes, step-through frame, fork, swept handlebar, basket, rack, fenders,
    chain guard, saddle, kickstand. Built in local space (X along the bike, Z up) and transformed."""
    col = color or r.choice(["M_bike_silver", "M_bike_red", "M_bike_blue", "M_bike_cream", "M_bike_silver"])
    if fallen:
        M = XM(x, y, 0.04, yaw, roll=math.radians(73))
    else:
        M = XM(x, y, 0.0, yaw, roll=lean) @ Matrix.Translation((0, 0, 0))
    B2 = Xf(B, M)
    WR = 0.33
    for wx in (-0.52, 0.52):
        c = (wx, 0, WR)
        ring(B2, c, (0, 1, 0), WR - 0.018, 0.018, "M_rubber", segs=20, sides=4)
        ring(B2, c, (0, 1, 0), WR - 0.045, 0.007, "M_bike_silver", segs=20, sides=3)
        tube(B2, [(wx, -0.05, WR), (wx, 0.05, WR)], 0.025, "M_bike_silver", sides=5)
        if DETAIL:
            for k in range(8):
                a = k * math.pi / 8 + (0.2 if wx > 0 else 0)
                tube(B2, [(wx - math.cos(a) * (WR - 0.05), 0, WR - math.sin(a) * (WR - 0.05)),
                          (wx + math.cos(a) * (WR - 0.05), 0, WR + math.sin(a) * (WR - 0.05))], 0.0025, "M_chrome", sides=3)
        # fender: half ring above the wheel
        pts = circle_pts(c, (0, 1, 0), WR + 0.03, 8, start=0.15 * math.pi, end=0.95 * math.pi)
        tube(B2, pts, 0.022, col if r.random() < 0.5 else "M_bike_silver", sides=3)
    # step-through frame
    tube(B2, [(0.38, 0, 0.82), (0.25, 0, 0.6), (0.0, 0, 0.38), (-0.12, 0, 0.32)], 0.024, col, sides=6)
    tube(B2, [(-0.12, 0, 0.32), (-0.2, 0, 0.85)], 0.022, col, sides=6)                      # seat tube
    tube(B2, [(-0.12, 0.0, 0.32), (-0.52, 0.04, WR), (-0.52, -0.04, WR)], 0.012, col, sides=4)  # chain stay
    tube(B2, [(-0.2, 0.03, 0.72), (-0.52, 0.04, WR)], 0.011, col, sides=4)
    tube(B2, [(-0.2, -0.03, 0.72), (-0.52, -0.04, WR)], 0.011, col, sides=4)
    tube(B2, [(0.38, 0, 0.82), (0.43, 0.04, 0.55), (0.52, 0.04, WR)], 0.014, col, sides=4)   # fork
    tube(B2, [(0.38, 0, 0.82), (0.43, -0.04, 0.55), (0.52, -0.04, WR)], 0.014, col, sides=4)
    tube(B2, [(0.38, 0, 0.82), (0.36, 0, 1.0)], 0.016, "M_bike_silver", sides=5)
    tube(B2, [(0.22, -0.3, 1.02), (0.33, -0.22, 1.02), (0.36, 0, 1.0), (0.33, 0.22, 1.02), (0.22, 0.3, 1.02)], 0.012, "M_bike_silver", sides=5)
    for s in (-1, 1):
        tube(B2, [(0.22, s * 0.3, 1.02), (0.12, s * 0.31, 1.02)], 0.018, "M_rubber", sides=5)
    # saddle + post
    tube(B2, [(-0.2, 0, 0.85), (-0.21, 0, 0.92)], 0.012, "M_bike_silver", sides=4)
    blob(B2, -0.2, 0, 0.94, 0.13, 0.08, 0.035, "M_black", seed=3, lat=4, lon=8, jitter=0.0)
    # basket (wire box) on the front
    bx0, bx1, bz0, bz1 = 0.42, 0.74, 0.72, 0.98
    for (a, b) in (((bx0, -0.16, bz0), (bx1, -0.16, bz0)), ((bx0, 0.16, bz0), (bx1, 0.16, bz0)), ((bx0, -0.16, bz1), (bx1, -0.16, bz1)),
                   ((bx0, 0.16, bz1), (bx1, 0.16, bz1)), ((bx0, -0.16, bz0), (bx0, 0.16, bz0)), ((bx1, -0.16, bz0), (bx1, 0.16, bz0)),
                   ((bx0, -0.16, bz1), (bx0, 0.16, bz1)), ((bx1, -0.16, bz1), (bx1, 0.16, bz1))):
        tube(B2, [a, b], 0.006, "M_bike_silver", sides=3)
    for xx in (bx0, bx1):
        for yy in (-0.16, 0.16):
            tube(B2, [(xx, yy, bz0), (xx, yy, bz1)], 0.006, "M_bike_silver", sides=3)
    box(B2, bx0, bx1, -0.16, 0.16, bz0, bz0 + 0.005, "M_ac_grille")
    for yy in (-0.16, 0.16):
        quad(B2, (bx0, yy, bz0), (bx1, yy, bz0), (bx1, yy, bz1), (bx0, yy, bz1), "M_ac_grille")
        quad(B2, (bx0, yy, bz1), (bx1, yy, bz1), (bx1, yy, bz0), (bx0, yy, bz0), "M_ac_grille")
    tube(B2, [(0.45, 0, bz0), (0.5, 0, 0.45)], 0.008, "M_bike_silver", sides=3)
    # rear rack
    box(B2, -0.75, -0.35, -0.12, 0.12, 0.7, 0.715, "M_bike_silver")
    tube(B2, [(-0.72, 0.1, 0.7), (-0.52, 0.06, WR)], 0.007, "M_bike_silver", sides=3)
    tube(B2, [(-0.72, -0.1, 0.7), (-0.52, -0.06, WR)], 0.007, "M_bike_silver", sides=3)
    # chain guard, crank, pedals, kickstand
    box(B2, -0.5, 0.02, 0.055, 0.07, 0.24, 0.4, col)
    disc(B2, (-0.12, 0.072, 0.32), (0, 1, 0), 0.09, "M_bike_silver", segs=10)
    for s, ang in ((1, 0.6), (-1, 0.6 + math.pi)):
        e = (-0.12 + math.cos(ang) * 0.16, s * 0.09, 0.32 - math.sin(ang) * 0.16)
        tube(B2, [(-0.12, s * 0.08, 0.32), e], 0.01, "M_bike_silver", sides=3)
        box(B2, e[0] - 0.05, e[0] + 0.05, s * 0.1 - 0.035 + (0.035 if s > 0 else -0.035), s * 0.1 + 0.035 + (0.035 if s > 0 else -0.035), e[2] - 0.012, e[2] + 0.012, "M_black")
    if not fallen:
        tube(B2, [(-0.48, 0.06, WR), (-0.46, 0.16, 0.01)], 0.008, "M_bike_silver", sides=3)

def umbrella_closed(B, x, y, z, ang_tilt, yaw, mat, length=0.85):
    M = XM(x, y, z, yaw, pitch=ang_tilt)
    B2 = Xf(B, M)
    cylinder(B2, 0, 0, 0.0, length * 0.75, 0.01, 0.05, mat, segs=8, caps=False, rings=2, profile=lambda t: 0.6 + 0.4 * math.sin(math.pi * min(1, t * 1.2)))
    tube(B2, [(0, 0, -0.03), (0, 0, length * 0.75)], 0.006, "M_bike_silver", sides=3)
    tube(B2, [(0, 0, length * 0.75), (0, 0, length), (0.03, 0, length + 0.05), (0.07, 0, length)], 0.012, "M_black", sides=4)

def umbrella_open(B, x, y, yaw, mat, r, tipped=True):
    """An abandoned open umbrella lying canopy-down/sideways on the street."""
    M = XM(x, y, 0.47 if tipped else 0.22, yaw, roll=math.radians(75) if tipped else math.pi)
    B2 = Xf(B, M)
    n = 8
    rad, hgt = 0.48, 0.22
    for k in range(n):
        a0 = 2 * math.pi * k / n; a1 = 2 * math.pi * (k + 1) / n
        p0 = (0, 0, hgt); p1 = (rad * math.cos(a0), rad * math.sin(a0), 0.0); p2 = (rad * math.cos(a1), rad * math.sin(a1), 0.0)
        pm = ((p1[0] + p2[0]) * 0.47, (p1[1] + p2[1]) * 0.47, 0.06)
        for tri in ((p0, p1, pm), (p0, pm, p2)):
            B2.face(list(tri), mat); B2.face(list(reversed(tri)), mat)
        tube(B2, [p0, (p1[0] * 0.6, p1[1] * 0.6, hgt * 0.55), p1], 0.004, "M_bike_silver", sides=3)
    tube(B2, [(0, 0, hgt), (0, 0, -0.45), (0.04, 0, -0.52), (0.08, 0, -0.46)], 0.009, "M_bike_silver" if mat == "M_vinyl" else "M_black", sides=4)

def umbrella_stand(B, x, y, r):
    cylinder(B, x, y, 0, 0.5, 0.14, 0.15, "M_galv", segs=12)
    cylinder(B, x, y, 0.5, 0.52, 0.16, 0.16, "M_galv", segs=12)
    disc(B, (x, y, 0.52), (0, 0, 1), 0.14, "M_black", segs=12)
    for k in range(r.randint(2, 5)):
        a = r.uniform(0, 2 * math.pi)
        umbrella_closed(B, x + math.cos(a) * 0.06, y + math.sin(a) * 0.06, 0.05, r.uniform(-0.15, 0.15), a,
                        r.choice(["M_vinyl", "M_vinyl", "M_umbrella_black", "M_umbrella_red"]), r.uniform(0.75, 0.9))

def plastic_bin(B, x, y, r, mat=None):
    m = mat or r.choice(["M_bin_blue", "M_bin_grey", "M_plastic_green"])
    cylinder(B, x, y, 0, 0.62, 0.2, 0.24, m, segs=12)
    cylinder(B, x, y, 0.62, 0.7, 0.26, 0.255, m, segs=12)
    cylinder(B, x, y, 0.7, 0.74, 0.22, 0.1, m, segs=12, caps=True)
    box(B, x - 0.06, x + 0.06, y - 0.015, y + 0.015, 0.74, 0.77, m)
    for s in (-1, 1):
        box(B, x - 0.04, x + 0.04, y + s * 0.235 - 0.015, y + s * 0.235 + 0.015, 0.52, 0.56, m)

def a_frame_sign(B, x, y, yaw, r):
    pr = rect(pick("poster", r) if r.random() < 0.6 else pick("vsign", r))
    h = 0.85; w = min(0.6, h * ATLAS_ASPECT(pr) * 1.1)
    for s in (-1, 1):
        M = XM(x, y, 0, yaw) @ Matrix.Translation((0, 0, h)) @ Matrix.Rotation(s * 0.2, 4, "X") @ Matrix.Translation((0, 0, -h))
        B2 = Xf(B, M)
        bbox(B2, -w / 2, w / 2, s * 0.0 - 0.012, s * 0.0 + 0.012, 0.0, h, "M_wood_dark", bev=0.006,
             faces={("+y" if s > 0 else "-y"): ("M_signs", pr)}, wear=False)
    tube(Xf(B, XM(x, y, 0, yaw)), [(-w / 2 + 0.03, -0.12, 0.35), (-w / 2 + 0.03, 0.12, 0.35)], 0.005, "M_bike_silver", sides=3)

def traffic_cone(B, x, y, r):
    bbox(B, x - 0.2, x + 0.2, y - 0.2, y + 0.2, 0, 0.045, "M_black", bev=0.01, wear=False)
    cylinder(B, x, y, 0.045, 0.72, 0.15, 0.025, "M_cone", segs=12, caps=False)
    for z0, z1 in ((0.32, 0.42), (0.52, 0.6)):
        f0 = (z0 - 0.045) / 0.675; f1 = (z1 - 0.045) / 0.675
        cylinder(B, x, y, z0, z1, 0.152 - 0.125 * f0, 0.152 - 0.125 * f1, "M_paint_white", segs=12, caps=False)

def cone_bar(B, a, b):
    """Yellow/black striped cone bar between two cones (height 0.62)."""
    a, b = Vector(a), Vector(b)
    n = 8
    for k in range(n):
        p0, p1 = a.lerp(b, k / n), a.lerp(b, (k + 1) / n)
        tube(B, [p0 + Vector((0, 0, 0.62)), p1 + Vector((0, 0, 0.62))], 0.025, "M_plastic_yellow" if k % 2 == 0 else "M_black", sides=5)

def barricade(B, x, y, yaw, r):
    """Folding steel A-barricade with a yellow/black striped board."""
    B2 = Xf(B, XM(x, y, 0, yaw))
    for s in (-0.55, 0.55):
        tube(B2, [(s, -0.25, 0.0), (s, 0.0, 0.85), (s, 0.25, 0.0)], 0.018, "M_paint_yellow", sides=4)
    for k in range(8):
        x0 = -0.6 + k * 0.15
        box(B2, x0, x0 + 0.15, -0.02, 0.02, 0.58, 0.78, "M_plastic_yellow" if k % 2 == 0 else "M_black")
    tube(B2, [(-0.55, 0.0, 0.35), (0.55, 0.0, 0.35)], 0.012, "M_paint_yellow", sides=4)

def gas_cylinders(B, x, y):
    for k in range(2):
        cylinder(B, x + k * 0.38, y, 0, 1.15, 0.18, 0.18, "M_gas_cyl", segs=12)
        cylinder(B, x + k * 0.38, y, 1.15, 1.25, 0.18, 0.08, "M_gas_cyl", segs=12)
        cylinder(B, x + k * 0.38, y, 1.25, 1.33, 0.05, 0.05, "M_steel_dark", segs=6)
    tube(B, [(x - 0.2, y + 0.2, 0.9), (x + 0.6, y + 0.2, 0.9)], 0.008, "M_steel_dark", sides=3)

def cardboard(B, x, y, r):
    """Flattened boxes stacked against the wall + a couple of taped boxes, some soggy."""
    z = 0.0
    for k in range(r.randint(2, 6)):
        a = r.uniform(-0.12, 0.12)
        B2 = Xf(B, XM(x + r.uniform(-0.03, 0.03), y + r.uniform(-0.05, 0.05), z, a))
        box(B2, -0.35, 0.35, -0.25, 0.25, 0, 0.012, r.choice(["M_cardboard", "M_cardboard_b"]))
        z += 0.012
    for k in range(r.randint(1, 3)):
        sx, sy, sz = r.uniform(0.3, 0.5), r.uniform(0.25, 0.4), r.uniform(0.2, 0.38)
        a = r.uniform(-0.4, 0.4)
        zz = z if k == 0 else 0.0
        B2 = Xf(B, XM(x + r.uniform(-0.2, 0.2), y + 0.55 + k * 0.45, zz, a))
        bbox(B2, -sx / 2, sx / 2, -sy / 2, sy / 2, 0, sz, r.choice(["M_cardboard", "M_cardboard_b"]), bev=0.01, wear=False)
        box(B2, -0.04, 0.04, -sy / 2 - 0.002, sy / 2 + 0.002, sz - 0.001, sz + 0.002, "M_tape")

def keg(B, x, y, r):
    cylinder(B, x, y, 0, 0.6, 0.2, 0.2, "M_alu", segs=12, rings=3, profile=lambda t: 1.0 if 0.15 < t < 0.85 else 0.96)
    for z in (0.08, 0.52):
        cylinder(B, x, y, z, z + 0.03, 0.205, 0.205, "M_alu", segs=12, caps=False)
    cylinder(B, x, y, 0.6, 0.68, 0.17, 0.17, "M_alu", segs=12, caps=False)
    cylinder(B, x, y, 0.6, 0.66, 0.035, 0.035, "M_black", segs=6)

def vending(B, fr, u, r, which=None):
    """Vending machine: bevelled body, lit display face (atlas), lit header strip, coin panel bump,
    recessed pickup flap, plinth, and recycle bins beside it."""
    vname = which or pick("vending", r)
    vr = rect(vname)
    w, h, d = 1.0, 1.83, 0.75
    body = {"vending_00": "M_paint_white", "vending_01": "M_plastic_blue", "vending_02": "M_paint_white"}.get(vname, "M_paint_white")
    CTXr = CTX["rust"]; CTX["rust"] = r.uniform(0.2, 0.7)
    fr.box(B, u + 0.02, u + w - 0.02, 0, 0.06, 0.04, 0.02 + d - 0.04, "M_black")
    fr.bbox(B, u, u + w, 0.06, h, 0.02, 0.02 + d, body, bev=0.02, faces={"front": ("M_signs", vr), "top": ("M_black", None)})
    fr.box(B, u + 0.04, u + w - 0.04, h - 0.12, h - 0.03, 0.02 + d, 0.02 + d + 0.015, "M_lamp_cool")
    fr.bbox(B, u + w * 0.6, u + w - 0.05, 0.75, 1.0, 0.02 + d, 0.02 + d + 0.04, "M_steel_dark", bev=0.008)
    fr.box(B, u + 0.07, u + w - 0.07, 0.12, 0.26, 0.02 + d - 0.02, 0.02 + d + 0.005, "M_black")
    fr.box(B, u - 0.003, u + 0.003, 0.2, h - 0.2, 0.1, d - 0.1, "M_steel_dark")
    light("point", fr.p(u + w / 2, 1.25, d + 0.7), (0.85, 0.93, 1.0), 30, 4.5)
    for k in range(2 if r.random() < 0.7 else 0):   # recycle bins
        bu = u + w + 0.05 + k * 0.36
        fr.bbox(B, bu, bu + 0.32, 0, 0.75, 0.1, 0.42, "M_bin_blue", bev=0.015, wear=False)
        disc(B, fr.p(bu + 0.16, 0.6, 0.423), fr.n, 0.06, "M_black", segs=10)
    CTX["rust"] = CTXr
    ground_decal(*fr.p(u + w / 2, 0, d + 0.3).xy, 1.2, 0.7, 0.0, "stain", 0.45, r=r)

# ============================================================== layout
def compute_sign_colors():
    for name, m in ATLAS.items():
        if "color" in m:
            SIGN_COLORS[tuple(m["rect"])] = tuple(m["color"])

def build():
    global DEC, CONES, DETAIL
    bpy.ops.wm.read_factory_settings(use_empty=True)
    compute_sign_colors()
    col = bpy.data.collections.new("Alley01")
    bpy.context.scene.collection.children.link(col)
    builders = {}
    def nb(name, **kw):
        if name not in builders:
            builders[name] = Builder(name, **kw)
        return builders[name]
    def cell(x, y):
        """Spatial cell for merged geometry (Unity culls per cell, static-batches per material)."""
        if abs(x) <= HW + 12 and -0.5 <= y <= L + 0.5:
            return nb(f"Bldg_{'L' if x < 0 else 'R'}{min(3, max(0, int(y / (L / 4))))}")
        tag = "F" if y > L / 2 else "N"
        return nb(f"Bldg_{tag}{min(2, max(0, int((x + 26) / 18)))}")
    DEC = nb("Decals")
    CONES = nb("LightCones")

    # ---- alley buildings, both sides
    lots = {}
    stairs_done = 0
    for side in (-1, 1):
        fr = Frame(Vector((side * HW, 0, 0)), Vector((0, 1, 0)), Vector((-side, 0, 0)))
        u, i = 0.0, 0
        lots[side] = []
        while u < L - 0.5:
            w = R.uniform(3.6, 6.2)
            if L - (u + w) < 3.0:
                w = L - u
            seed = SEED * 100 + (side + 1) * 50 + i
            style, shop, stair = None, None, None
            if i == 1 and side == -1:
                shop = "izakaya"
            if i == 0 and side == 1:
                shop = "glass"     # lit glass shopfront (coin laundry) at the spawn: the entrance must read
            # one or two external stairs to 2F bars, away from the spawn area at the alley start
            if stairs_done < 2 and u > 14 and w > 4.6 and R.random() < 0.45:
                style, stair = "zakkyo", (u + 0.25, True)
                stairs_done += 1
            Bb = cell(side * HW * 2, u + w / 2)
            top, reserved = building(Bb, fr, u, u + w, style=style, shop=shop, seed=seed, stair=stair)
            lots[side].append((u, u + w, top, fr, reserved))
            u += w; i += 1

    # ---- cross-street rows (close the vistas at both ends), reduced detail
    for (yy, ny, tag) in ((L + X, -1, "F"), (-X, 1, "N")):
        fr = Frame(Vector((0, yy, 0)), Vector((1 if ny < 0 else -1, 0, 0)), Vector((0, ny, 0)))
        u, i = -26.0, 0
        while u < 26.0:
            w = R.uniform(5, 9)
            cx = (fr.p(u + w / 2, 0, 0)).x
            building(cell(cx, yy), fr, u, u + w, floors=R.randint(3, 7), seed=SEED * 977 + i + (0 if tag == "F" else 500), far=True)
            u += w; i += 1
        for s in (-1, 1):
            fr2 = Frame(Vector((0, L if tag == "F" else 0, 0)), Vector((-1 if tag == "F" else 1, 0, 0)), Vector((0, 1 if tag == "F" else -1, 0)))
            uu = HW + 9.0 if s > 0 else -26.0
            end = 26.0 if s > 0 else -HW - 9.0
            k = 0
            while uu < end - 0.1:
                w = min(R.uniform(5, 8), end - uu)
                a, b = (uu, uu + w)
                ua, ub = (a, b) if fr2.t.x > 0 else (-b, -a)
                building(nb(f"Bldg_{tag}S{'p' if s > 0 else 'm'}"), fr2, ua, ub, floors=R.randint(2, 6),
                         seed=SEED * 31 + k + s * 50 + (0 if tag == "F" else 900), far=True)
                uu += w; k += 1
    DETAIL = 1

    # ---- utility poles and wires
    poles = []
    py = [3.0, 17.0, 31.0, 44.5]
    for i, y in enumerate(py):
        s = -1 if i % 2 == 0 else 1
        x = s * (HW - 0.45)
        CTX["grime"] = 0.8; CTX["rust"] = 0.8
        arms = utility_pole(cell(x, y), x, y, -s, R, transformer=(i == 1))
        poles.append((x, y, arms))
    wires = nb("Wires")
    for (xa, ya, aa), (xb, yb, ab) in zip(poles, poles[1:]):
        for p, q in zip(aa, ab):
            tube(wires, catenary(p, q, R.uniform(0.35, 0.7)), 0.009, "M_wire", sides=3)
        for z in (7.6, 7.9):
            tube(wires, catenary((xa, ya, z), (xb, yb, z), 0.6), 0.022, "M_wire", sides=4)
        if R.random() < 0.7:   # telecom cable with a closure box
            p0, p1 = (xa, ya, 7.1), (xb, yb, 7.1)
            pts = catenary(p0, p1, 0.5)
            tube(wires, pts, 0.03, "M_wire", sides=4)
            c = pts[len(pts) // 3]
            box(wires, c.x - 0.12, c.x + 0.12, c.y - 0.3, c.y + 0.3, c.z - 0.14, c.z + 0.08, "M_black")
    for (x, y, arms) in poles:
        for k in range(5):
            side = R.choice([-1, 1])
            cand = [l for l in lots[side] if abs((l[0] + l[1]) / 2 - y) < 12]
            if not cand:
                continue
            u0, u1, top, fr, _ = R.choice(cand)
            tz = R.uniform(4.0, min(top - 0.3, 8.0)) if top > 4.4 else top - 0.2
            end = fr.p(R.uniform(u0 + 0.3, u1 - 0.3), tz, 0.02)
            start = Vector((x, y, R.uniform(7.0, 8.4)))
            tube(wires, catenary(start, end, R.uniform(0.2, 0.5), n=10), 0.007, "M_wire", sides=3)
            box(wires, end.x - 0.03, end.x + 0.03, end.y - 0.03, end.y + 0.03, end.z - 0.03, end.z + 0.03, "M_paint_white")
    for k in range(10):
        y1 = R.uniform(1, L - 1); y2 = y1 + R.uniform(-3, 3)
        z1 = R.uniform(4.0, 7.5); z2 = z1 + R.uniform(-0.8, 0.8)
        tube(wires, catenary((-HW, y1, z1), (HW, y2, z2), R.uniform(0.15, 0.45), n=10), 0.008, "M_wire", sides=3)

    # ---- festival lantern strings across the alley (chochin)
    fest = nb("Festival")
    for ys in (9.5, 23.0, 36.5):
        z = R.uniform(3.9, 4.4)
        pts = catenary((-HW + 0.05, ys, z), (HW - 0.05, ys + R.uniform(-1.5, 1.5), z + R.uniform(-0.3, 0.3)), 0.35, n=16)
        tube(fest, pts, 0.006, "M_wire", sides=3)
        n = 7
        for k in range(1, n + 1):
            p = pts[int(k * 16 / (n + 1))]
            lr = rect(R.choice(["lantern_05", "lantern_01", "lantern_00"]))
            cylinder(fest, p.x, p.y, p.z - 0.42, p.z - 0.08, 0.13, 0.13, "M_signs", segs=10, caps=True, cap_mat="M_lantern_cap",
                     rect=lr, rings=3, profile=lambda t: 0.72 + 0.28 * math.sin(math.pi * t))
            tube(fest, [p, p - Vector((0, 0, 0.08))], 0.004, "M_wire", sides=3)
        light("point", (0, pts[8].y, pts[8].z - 0.3), (1.0, 0.45, 0.2), 32, 5)

    # ---- props along both edges (skip spots under poles, stairs and the spawn area centre)
    rp = random.Random(SEED + 404)
    def free(y, side):
        if any(abs(y - p[1]) < 1.2 for p in poles):
            return False
        for (u0, u1, top, fr, res) in lots[side]:
            if res and res[0] - 0.6 < y < res[1] + 0.6:
                return False
        return True
    fallen_done = False
    for side in (-1, 1):
        x_edge = side * (HW - 0.5)
        fr = lots[side][0][3]
        y = 1.5
        while y < L - 2:
            B = cell(x_edge, y)
            CTX["grime"] = rp.uniform(0.4, 1.0); CTX["rust"] = rp.uniform(0.3, 1.0)
            if free(y, side):
                roll = rp.random()
                if roll < 0.11:
                    vending(B, fr, y, rp)
                    if rp.random() < 0.5 and free(y + 1.05, side):
                        vending(B, fr, y + 1.05, rp); y += 1.05
                    y += 1.9
                elif roll < 0.22:
                    trash_pile(B, x_edge, y, rp)
                elif roll < 0.33:
                    crate_stack(B, side * (HW - 0.45), y, rp)
                    if rp.random() < 0.6:
                        crate_stack(B, side * (HW - 0.45), y + 0.4, rp)
                    if rp.random() < 0.4:
                        keg(B, side * (HW - 0.85), y + 0.2, rp)
                elif roll < 0.43:
                    potted_plants(B, side * (HW - 0.35), y, rp)
                elif roll < 0.55:   # bicycles: parked in a row / leaning
                    nbk = rp.randint(1, 3)
                    for k in range(nbk):
                        bicycle(B, side * (HW - 0.55), y + k * 0.55, math.pi / 2 + rp.uniform(-0.25, 0.25), rp,
                                lean=side * rp.uniform(0.12, 0.2))
                    y += nbk * 0.55
                elif roll < 0.62:
                    a_frame_sign(B, side * (HW - 0.75), y, rp.uniform(-0.3, 0.3) + math.pi / 2 * (1 if side > 0 else -1) * 0, rp)
                elif roll < 0.67:
                    gas_cylinders(B, side * (HW - 0.3) - 0.2, y)
                elif roll < 0.73:
                    umbrella_stand(B, side * (HW - 0.4), y, rp)
                    if rp.random() < 0.5:
                        plastic_bin(B, side * (HW - 0.45), y + 0.6, rp)
                elif roll < 0.8:
                    plastic_bin(B, side * (HW - 0.4), y, rp)
                    if rp.random() < 0.6:
                        plastic_bin(B, side * (HW - 0.4), y + 0.55, rp)
                elif roll < 0.88:
                    cardboard(B, side * (HW - 0.45), y, rp)
                elif roll < 0.92:
                    traffic_cone(B, side * (HW - 0.6), y, rp)
                    if rp.random() < 0.6:
                        traffic_cone(B, side * (HW - 0.6), y + 1.2, rp)
                        cone_bar(B, (side * (HW - 0.6), y, 0), (side * (HW - 0.6), y + 1.2, 0))
            y += rp.uniform(1.0, 2.4)
    # hero props in the open alley (not in the spawn area y < 7)
    CTX["grime"] = 0.7; CTX["rust"] = 0.6
    bicycle(cell(0.4, 27.0), 0.35, 27.0, 0.5, rp, fallen=True)
    umbrella_open(cell(-0.5, 15.5), -0.45, 15.5, 1.9, "M_vinyl", rp, tipped=True)
    umbrella_open(cell(0.6, 38.0), 0.7, 38.0, -0.6, "M_umbrella_black", rp, tipped=False)
    umbrella_closed(cell(1.0, 33.0), 1.0, 33.0, 0.06, math.radians(88), 2.6, "M_vinyl")
    barricade(cell(-1.0, 41.5), -0.9, 41.5, 0.25, rp)
    traffic_cone(cell(1.1, 41.2), 1.15, 41.0, rp)
    # bike parking near the alley mouth, with painted bays
    for k in range(4):
        yb = 9.2 + k * 0.6
        if all(abs(yb - p[1]) > 0.8 for p in poles):
            tube(cell(1.3, yb), [(1.75, yb, 0.0), (1.75, yb, 0.55), (1.35, yb, 0.55), (1.35, yb, 0.0)], 0.02, "M_galv", sides=5)
            if k != 2:
                bicycle(cell(1.3, yb), 1.4, yb + 0.25, math.pi, rp, lean=0.0)

    # ---- ground (built last: uses WETSPOTS from downpipes / drips)
    ground = nb("Ground")
    CTX["ground"] = True; CTX["grime"] = 0.6; CTX["rust"] = 0.4
    def grid(x0, x1, y0, y1, step, mat, crown=0.0, hw=1.0, zb=0.0):
        nx = max(1, int(round((x1 - x0) / step))); ny = max(1, int(round((y1 - y0) / step)))
        for i in range(nx):
            xa = x0 + (x1 - x0) * i / nx; xb = x0 + (x1 - x0) * (i + 1) / nx
            za = zb + crown * (1 - (xa / hw) ** 2); zbb = zb + crown * (1 - (xb / hw) ** 2)
            for j in range(ny):
                ya = y0 + (y1 - y0) * j / ny; yb = y0 + (y1 - y0) * (j + 1) / ny
                ground.face([(xa, ya, za), (xb, ya, zbb), (xb, yb, zbb), (xa, yb, za)], mat)
    AW = HW - 0.3
    grid(-AW, AW, -X, L + X, 0.5, "M_asphalt_b", crown=CROWN, hw=AW)
    for s in (-1, 1):   # curb lips + gutters with grates
        x0 = s * AW; x1 = s * HW
        ground.face(orient([(x0, -0.0, -0.02), (x0, L, -0.02), (x0, L, 0.0), (x0, 0.0, 0.0)], (s, 0, 0)), "M_concrete")
        box(ground, x0, x1, 0, L, -0.3, -0.02, "M_gutter", skip=("-z",))
        for k in range(int(L / 1.0)):
            yk = k * 1.0 + 0.05
            box(ground, x0 + s * 0.03, x1 - s * 0.03, yk, yk + 0.9, -0.025, -0.012, "M_metal_plate", skip=("-z",))
    for yc in (-X, L):
        grid(-40, -AW, yc, yc + X, 1.5, "M_asphalt")
        grid(AW, 40, yc, yc + X, 1.5, "M_asphalt")
    CTX["ground"] = False
    box(ground, -AW + 0.1, AW - 0.1, L - 1.6, L - 1.3, 0.0, 0.035, "M_paint_white", skip=("-z",))
    for y in (12.0, 30.0):
        cylinder(ground, 0.3, y, 0.0, 0.036, 0.32, 0.32, "M_metal_plate", segs=16)
    cylinder(ground, -0.9, 20.5, 0.0, 0.034, 0.2, 0.2, "M_paint_yellow", segs=12)   # hydrant cover
    for k in range(18):   # oil / dirt stains on the asphalt
        ground_decal(rp.uniform(-1.4, 1.4), rp.uniform(-3, L + 3), rp.uniform(0.6, 1.8), rp.uniform(0.6, 2.2), rp.uniform(0, 3.14),
                     rp.choice(["stain", "stain", "tide"]), rp.uniform(0.25, 0.6), r=rp)

    # ---- distant skyline
    sky = nb("Skyline")
    rs = random.Random(SEED + 5)
    for k in range(60):
        ang = 2 * math.pi * k / 60 + rs.uniform(-0.03, 0.03)
        dist = rs.uniform(70, 150)
        cx, cy = math.cos(ang) * dist, L / 2 + math.sin(ang) * dist
        wdt = rs.uniform(14, 30); hgt = rs.uniform(18, 95)
        box(sky, cx - wdt / 2, cx + wdt / 2, cy - wdt / 2, cy + wdt / 2, 0, hgt, "M_skyline", skip=("-z",))
        if rs.random() < 0.35:
            light("point", (cx, cy, hgt + 1.0), (1.0, 0.1, 0.05), 300, 3)

    # ---- fake wet-street reflections under bright point lights (URP has no SSR on mobile)
    # (now generated in Unity: HollowHours/WetReflection, view-dependent; see CityTestBuilder.BuildWetReflections)
    streaks = None
    for l in ([] if streaks is None else LIGHTS):
        x, y, z = l["pos"]
        if l["kind"] != "point" or z < 1.2 or z > 9 or l["power"] < 12:
            continue
        if not (abs(x) < HW + 0.6 and -X < y < L + X):
            continue
        gx = max(-HW + 0.35, min(HW - 0.35, x))
        c = l["color"]
        k = min(1.0, l["power"] / 40.0) * 0.1
        ln = 0.7 + z * 0.45; wd = 0.08 + l["power"] / 700.0
        pts = [(px_, py_, ground_z(px_, py_) + 0.01) for px_, py_ in ((gx - wd, y - ln), (gx + wd, y - ln), (gx + wd, y + ln), (gx - wd, y + ln))]
        streaks.face(pts, "M_neon_streak", [(0, 0), (1, 0), (1, 1), (0, 1)], col=(c[0] * k, c[1] * k, c[2] * k, 1.0))

    # ---- rain exposure (vertex alpha) by ray casting upward against everything solid
    compute_exposure(list(builders.values()))

    objs = [b.build(col) for b in builders.values()]
    objs = [o for o in objs if o]
    lcol = bpy.data.collections.new("Markers")
    bpy.context.scene.collection.children.link(lcol)
    out_lights = {}
    for i, l in enumerate(LIGHTS):
        name = f"LT_{i:03d}"
        e = bpy.data.objects.new(name, None); e.location = l["pos"]; lcol.objects.link(e)
        out_lights[name] = {k: v for k, v in l.items() if k != "pos"}
    for i, (p0, p1) in enumerate(DRIPS):
        for tag, p in (("a", p0), ("b", p1)):
            e = bpy.data.objects.new(f"DR_{i:03d}{tag}", None); e.location = p; lcol.objects.link(e)
    for name, p in (("AX_start", (0, 0, 0)), ("AX_end", (0, L, 0))):
        e = bpy.data.objects.new(name, None); e.location = p; lcol.objects.link(e)
    stats = {b.name: b.tris() for b in builders.values()}
    tris = sum(stats.values())
    mats = sorted(set(m for b in builders.values() for m in b.mats))
    print(f"BUILD objects={len(objs)} tris={tris} lights={len(LIGHTS)} drips={len(DRIPS)} materials={len(mats)}")
    print("BUILD per-object tris:", json.dumps(dict(sorted(stats.items())), indent=None))
    print("BUILD materials:", " ".join(mats))
    return objs, out_lights

def compute_exposure(builders):
    """Vertex alpha = fraction of 5 slightly slanted upward rays that escape to the sky (rain reaches it)."""
    skip = ("Wires", "Festival", "Skyline", "NeonStreaks", "Decals", "LightCones", "Ground")
    verts, polys = [], []
    for b in builders:
        if b.name.startswith(skip):
            continue
        off = len(verts)
        verts.extend(b.verts)
        polys.extend(tuple(i + off for i in f) for f in b.faces)
    bvh = BVHTree.FromPolygons(verts, polys, all_triangles=False, epsilon=0.0)
    dirs = [Vector((0, 0, 1))] + [Vector(d).normalized() for d in ((0.28, 0, 1), (-0.28, 0, 1), (0, 0.28, 1), (0, -0.28, 1))]
    cache = {}
    up = Vector((0, 0, 0.01))
    for b in builders:
        if b.name.startswith(("Wires", "Festival", "Skyline", "NeonStreaks", "LightCones")):
            continue
        for fi, f in enumerate(b.faces):
            p0, p1, p2 = Vector(b.verts[f[0]]), Vector(b.verts[f[1]]), Vector(b.verts[f[2]])
            n = (p1 - p0).cross(p2 - p0)
            if n.length < 1e-9:
                continue
            n.normalize()
            c = sum((Vector(b.verts[i]) for i in f), Vector()) / len(f)
            for k, vi in enumerate(f):
                p = Vector(b.verts[vi])
                p = p + (c - p) * 0.08      # pull slightly toward the face centre: corners touching ceilings stay honest
                key = (round(p.x * 25), round(p.y * 25), round(p.z * 25), round(n.x * 2), round(n.y * 2), round(n.z * 2))
                e = cache.get(key)
                if e is None:
                    o = p + n * 0.03 + up
                    hits = 0
                    for d in dirs:
                        if bvh.ray_cast(o, d, 60.0)[0] is not None:
                            hits += 1
                    e = 1.0 - hits / len(dirs)
                    cache[key] = e
                b.cols[fi][k][3] = e
    print("exposure: rays cached", len(cache))

# ============================================================== preview render
CAMS = {
    "street": ((0.4, -1.5, 1.6), (88.5, 0, 0), 24),        # eye level looking down the alley (+Y)
    "street2": ((-0.9, 20.0, 1.65), (86, 0, -20), 24),
    "high": ((1.6, -6.0, 7.5), (72, 0, 8), 24),
    "reverse": ((0.0, 44.0, 1.6), (88, 0, 180), 24),
    "facade": ((1.2, 18.0, 1.7), (95, 0, 70), 24),
    "upper": ((-1.0, 24.0, 1.6), (118, 0, -60), 20),
}

def preview(path, cam_name="street", res="960x540", samples=32, setup=True):
    sc = bpy.context.scene
    if not setup:
        pos, rot, lens = CAMS[cam_name]
        sc.camera.location = pos
        sc.camera.rotation_euler = tuple(math.radians(a) for a in rot)
        sc.camera.data.lens = lens
        sc.render.filepath = path
        bpy.ops.render.render(write_still=True)
        print("RENDERED", path)
        return
    for l in LIGHTS:
        ld = bpy.data.lights.new("pv", "POINT" if l["kind"] == "point" else ("SPOT" if l["kind"] == "spot" else "AREA"))
        ld.color = l["color"][:3]
        ld.energy = l["power"]
        if l["kind"] == "spot":
            ld.spot_size = math.radians(l["spot"] or 90); ld.spot_blend = 0.6
        if l["kind"] == "area":
            ld.size = 1.5
        ld.use_shadow = l["kind"] != "point" or l["power"] > 40
        ob = bpy.data.objects.new("pv", ld)
        ob.location = l["pos"]
        sc.collection.objects.link(ob)
    sun = bpy.data.lights.new("moon", "SUN"); sun.energy = 0.02; sun.color = (0.6, 0.7, 1.0)
    so = bpy.data.objects.new("moon", sun); so.rotation_euler = (math.radians(50), 0, math.radians(30)); sc.collection.objects.link(so)
    world = bpy.data.worlds.new("night"); sc.world = world; world.use_nodes = True
    bg = world.node_tree.nodes["Background"]
    bg.inputs["Color"].default_value = (0.035, 0.03, 0.04, 1); bg.inputs["Strength"].default_value = 1.0
    vol = world.node_tree.nodes.new("ShaderNodeVolumePrincipled")
    vol.inputs["Density"].default_value = 0.012
    vol.inputs["Color"].default_value = (0.6, 0.65, 0.75, 1)
    world.node_tree.links.new(vol.outputs[0], world.node_tree.nodes["World Output"].inputs["Volume"])
    pos, rot, lens = CAMS[cam_name]
    cd = bpy.data.cameras.new("cam"); cd.lens = lens
    co = bpy.data.objects.new("cam", cd); co.location = pos
    co.rotation_euler = tuple(math.radians(a) for a in rot)
    sc.collection.objects.link(co); sc.camera = co
    sc.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE"
    ee = sc.eevee
    ee.taa_render_samples = samples
    for attr, val in (("use_raytracing", True), ("use_shadows", True), ("volumetric_tile_size", "8"),
                      ("volumetric_end", 80.0), ("use_volumetric_shadows", False)):
        try:
            setattr(ee, attr, val)
        except Exception:
            pass
    try:
        ee.ray_tracing_options.resolution_scale = "2"
    except Exception:
        pass
    sc.view_settings.view_transform = "AgX"
    sc.view_settings.look = "AgX - Medium High Contrast"
    sc.view_settings.exposure = 0.6
    w, h = (int(v) for v in res.split("x"))
    sc.render.resolution_x, sc.render.resolution_y = w, h
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)
    print("RENDERED", path)

def export_fbx(objs, lights):
    os.makedirs(EXPORT, exist_ok=True)
    bpy.ops.object.select_all(action="DESELECT")
    fbx = os.path.join(EXPORT, "Alley01.fbx")
    bpy.ops.export_scene.fbx(filepath=fbx, use_selection=False, object_types={"MESH", "EMPTY"},
                             apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
                             bake_space_transform=True, mesh_smooth_type="FACE", use_mesh_modifiers=True,
                             path_mode="STRIP", embed_textures=False, add_leaf_bones=False, colors_type="SRGB")
    with open(os.path.join(EXPORT, "Alley01_lights.json"), "w") as f:
        json.dump(lights, f, indent=1)
    print("EXPORTED", fbx)

if __name__ == "__main__":
    import time
    t0 = time.time()
    objs, lights = build()
    print(f"build took {time.time() - t0:.1f} s")
    if "--export" in argv:
        export_fbx(objs, lights)
    if arg("--render"):
        cams = arg("--cam", "street").split(",")
        for i, c in enumerate(cams):
            preview(arg("--render").replace("{cam}", c), c, arg("--res", "960x540"), int(arg("--samples", 32)), setup=(i == 0))
