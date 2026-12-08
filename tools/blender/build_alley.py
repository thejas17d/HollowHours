"""Procedural Tokyo back-alley (yokocho) generator for Hollow Hours — City Test 01.

Run headless:
  blender -b --python tools/blender/build_alley.py -- [--seed N] [--render out.png] [--export]
                                                       [--cam NAME] [--res 960x540] [--samples 32]

Builds geometry into a handful of merged meshes (one per building / prop group, multi-material),
places light markers (empties LT_###) and writes:
  art/export/Alley01.fbx         geometry + light empties
  art/export/Alley01_lights.json light parameters keyed by empty name
All dimensions are metres. Blender axes: X across the alley, Y along it, Z up.
"""
import bpy, bmesh, math, random, json, os, sys
from mathutils import Vector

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

# ============================================================== mesh accumulation
class Builder:
    """Collects quads/tris for one output object. Each face has a material and UVs."""
    def __init__(self, name):
        self.name = name
        self.verts, self.faces, self.uvs, self.mats, self.cols = [], [], [], [], []

    def face(self, pts, mat, uvs=None, col=None):
        self.cols.append(col)
        base = len(self.verts)
        self.verts.extend(tuple(p) for p in pts)
        self.faces.append(tuple(range(base, base + len(pts))))
        if uvs is None:
            uvs = world_uv(pts, mat)
        self.uvs.append(uvs)
        self.mats.append(mat)

    def build(self, collection):
        if not self.faces:
            return None
        me = bpy.data.meshes.new(self.name)
        me.from_pydata(self.verts, [], self.faces)
        uvl = me.uv_layers.new(name="UVMap")
        names = sorted(set(self.mats))
        for n in names:
            me.materials.append(get_mat(n))
        idx = {n: i for i, n in enumerate(names)}
        li = 0
        for fi, poly in enumerate(me.polygons):
            poly.material_index = idx[self.mats[fi]]
            for k, loop in enumerate(poly.loop_indices):
                uvl.data[loop].uv = self.uvs[fi][k]
        if any(c is not None for c in self.cols):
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
    if key in ("+z", "-z"):
        vs = [p[1] for p in pts]
    else:
        vs = [p[2] for p in pts]
    h0, h1, v0, v1 = min(hs), max(hs), min(vs), max(vs)
    u0, vv0, u1, vv1 = rect
    return [(u0 + (h - h0) / max(1e-6, h1 - h0) * (u1 - u0),
             vv0 + (v - v0) / max(1e-6, v1 - v0) * (vv1 - vv0)) for h, v in zip(hs, vs)]

def box(B, x0, x1, y0, y1, z0, z1, mat, skip=(), faces=None):
    """Axis-aligned box. faces = {key: (mat, rect_or_None)} overrides per face."""
    x0, x1 = min(x0, x1), max(x0, x1)
    y0, y1 = min(y0, y1), max(y0, y1)
    z0, z1 = min(z0, z1), max(z0, z1)
    v = [(x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0),
         (x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]
    for key, ids in FACE_KEYS.items():
        if key in skip:
            continue
        pts = [v[i] for i in ids]
        m, rect = mat, None
        if faces and key in faces:
            m, rect = faces[key]
        B.face(pts, m, atlas_uv(pts, key, rect) if rect else None)

def quad(B, p0, p1, p2, p3, mat, rect=None):
    """Quad p0..p3 counter-clockwise seen from the front. rect maps p0->(u0,v0) ... p2->(u1,v1)."""
    uv = None
    if rect:
        u0, v0, u1, v1 = rect
        uv = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)]
    B.face([p0, p1, p2, p3], mat, uv)

def cylinder(B, cx, cy, z0, z1, r0, r1, mat, segs=10, caps=True, cap_mat=None, rect=None, profile=None, rings=1):
    """Vertical (optionally tapered / profiled) cylinder. rect wraps an atlas region around it."""
    rings_z = [z0 + (z1 - z0) * i / rings for i in range(rings + 1)]
    def rad(i):
        t = i / rings
        r = r0 + (r1 - r0) * t
        return r * (profile(t) if profile else 1.0)
    ring_pts = [[(cx + rad(i) * math.cos(2 * math.pi * k / segs), cy + rad(i) * math.sin(2 * math.pi * k / segs), z)
                 for k in range(segs + 1)] for i, z in enumerate(rings_z)]
    for i in range(rings):
        for k in range(segs):
            a, b = ring_pts[i][k], ring_pts[i][k + 1]
            c, d = ring_pts[i + 1][k + 1], ring_pts[i + 1][k]
            if rect:
                u0, v0, u1, v1 = rect
                uu0 = u0 + (u1 - u0) * k / segs
                uu1 = u0 + (u1 - u0) * (k + 1) / segs
                vv0 = v0 + (v1 - v0) * i / rings
                vv1 = v0 + (v1 - v0) * (i + 1) / rings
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

def tube(B, pts, r, mat, sides=4):
    """Polyline tube (wires, pipes, rails)."""
    pts = [Vector(p) for p in pts]
    rings = []
    for i, p in enumerate(pts):
        d = (pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]).normalized()
        up = Vector((0, 0, 1)) if abs(d.z) < 0.9 else Vector((1, 0, 0))
        s = d.cross(up).normalized()
        u = s.cross(d).normalized()
        rings.append([p + (s * math.cos(2 * math.pi * k / sides) + u * math.sin(2 * math.pi * k / sides)) * r for k in range(sides)])
    for i in range(len(pts) - 1):
        for k in range(sides):
            k2 = (k + 1) % sides
            B.face([rings[i][k], rings[i][k2], rings[i + 1][k2], rings[i + 1][k]], mat,
                   [(k / sides, i * 0.5), ((k + 1) / sides, i * 0.5), ((k + 1) / sides, (i + 1) * 0.5), (k / sides, (i + 1) * 0.5)])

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

def catenary(a, b, sag, n=14):
    a, b = Vector(a), Vector(b)
    return [a.lerp(b, t) - Vector((0, 0, sag * 4 * t * (1 - t))) for t in (i / n for i in range(n + 1))]

# ============================================================== materials (Blender preview)
_mat_cache = {}
def load_img(path, non_color=False):
    if not os.path.exists(path):
        return None
    img = bpy.data.images.load(path, check_existing=True)
    if non_color:
        img.colorspace_settings.name = "Non-Color"
    return img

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
    if "tex" in d:
        folder = os.path.join(TEX, d["tex"])
        t = d["tex"]
        dimg = load_img(os.path.join(folder, f"{t}_diff.jpg"))
        rimg = load_img(os.path.join(folder, f"{t}_rough.jpg"), True)
        nimg = load_img(os.path.join(folder, f"{t}_nor_gl.jpg"), True)
        if dimg:
            n = nt.nodes.new("ShaderNodeTexImage"); n.image = dimg
            col = n.outputs["Color"]
            tint = d.get("tint")
            darken = 1.0 - 0.45 * wet
            mix = nt.nodes.new("ShaderNodeMix"); mix.data_type = "RGBA"; mix.blend_type = "MULTIPLY"
            mix.inputs["Factor"].default_value = 1.0
            nt.links.new(col, mix.inputs[6])
            c = tint or [1, 1, 1]
            mix.inputs[7].default_value = (c[0] * darken, c[1] * darken, c[2] * darken, 1)
            nt.links.new(mix.outputs[2], bsdf.inputs["Base Color"])
        if rimg:
            n = nt.nodes.new("ShaderNodeTexImage"); n.image = rimg
            mr = nt.nodes.new("ShaderNodeMath"); mr.operation = "MULTIPLY"
            mr.inputs[1].default_value = 1.0 - 0.45 * wet
            nt.links.new(n.outputs["Color"], mr.inputs[0])
            if wet >= 1.0:
                tc = nt.nodes.new("ShaderNodeTexCoord")
                nz = nt.nodes.new("ShaderNodeTexNoise"); nz.inputs["Scale"].default_value = 0.45
                nz.inputs["Detail"].default_value = 6.0
                nt.links.new(tc.outputs["Object"], nz.inputs["Vector"])
                ramp = nt.nodes.new("ShaderNodeValToRGB")
                ramp.color_ramp.elements[0].position = 0.52; ramp.color_ramp.elements[1].position = 0.58
                nt.links.new(nz.outputs["Fac"], ramp.inputs["Fac"])
                mx = nt.nodes.new("ShaderNodeMix"); mx.data_type = "FLOAT"
                nt.links.new(ramp.outputs["Color"], mx.inputs["Factor"])
                nt.links.new(mr.outputs[0], mx.inputs[2]); mx.inputs[3].default_value = 0.02
                nt.links.new(mx.outputs[0], bsdf.inputs["Roughness"])
            else:
                nt.links.new(mr.outputs[0], bsdf.inputs["Roughness"])
        if nimg:
            n = nt.nodes.new("ShaderNodeTexImage"); n.image = nimg
            nm = nt.nodes.new("ShaderNodeNormalMap")
            nt.links.new(n.outputs["Color"], nm.inputs["Color"])
            nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    elif d.get("streak"):
        vc = nt.nodes.new("ShaderNodeVertexColor"); vc.layer_name = "Col"
        tc = nt.nodes.new("ShaderNodeTexCoord")
        sep = nt.nodes.new("ShaderNodeSeparateXYZ"); nt.links.new(tc.outputs["UV"], sep.inputs[0])
        # mask = sin(pi*u) * sin(pi*v)^0.6
        mu = nt.nodes.new("ShaderNodeMath"); mu.operation = "MULTIPLY"; mu.inputs[1].default_value = math.pi
        nt.links.new(sep.outputs[0], mu.inputs[0])
        su = nt.nodes.new("ShaderNodeMath"); su.operation = "SINE"; nt.links.new(mu.outputs[0], su.inputs[0])
        mv = nt.nodes.new("ShaderNodeMath"); mv.operation = "MULTIPLY"; mv.inputs[1].default_value = math.pi
        nt.links.new(sep.outputs[1], mv.inputs[0])
        sv = nt.nodes.new("ShaderNodeMath"); sv.operation = "SINE"; nt.links.new(mv.outputs[0], sv.inputs[0])
        mm = nt.nodes.new("ShaderNodeMath"); mm.operation = "MULTIPLY"; nt.links.new(su.outputs[0], mm.inputs[0]); nt.links.new(sv.outputs[0], mm.inputs[1])
        em = nt.nodes.new("ShaderNodeEmission"); nt.links.new(vc.outputs["Color"], em.inputs["Color"])
        em.inputs["Strength"].default_value = 1.2
        tr = nt.nodes.new("ShaderNodeBsdfTransparent")
        mix = nt.nodes.new("ShaderNodeMixShader"); nt.links.new(mm.outputs[0], mix.inputs[0])
        nt.links.new(tr.outputs[0], mix.inputs[1]); nt.links.new(em.outputs[0], mix.inputs[2])
        nt.links.new(mix.outputs[0], out.inputs["Surface"])
        try:
            m.surface_render_method = "BLENDED"
        except Exception:
            pass
    elif "atlas" in d or "gen" in d:
        key = d.get("atlas") or d.get("gen")
        dimg = load_img(os.path.join(GEN, key + "_diff.png"))
        eimg = load_img(os.path.join(GEN, key + "_emis.png"))
        n = nt.nodes.new("ShaderNodeTexImage"); n.image = dimg
        nt.links.new(n.outputs["Color"], bsdf.inputs["Base Color"])
        e = nt.nodes.new("ShaderNodeTexImage"); e.image = eimg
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
        if "alpha_tex" in d:
            ai = load_img(os.path.join(GEN, d["alpha_tex"] + ".png"))
            an = nt.nodes.new("ShaderNodeTexImage"); an.image = ai
            nt.links.new(an.outputs["Alpha"], bsdf.inputs["Alpha"])
            try:
                m.surface_render_method = "BLENDED"
            except Exception:
                pass
        if "alpha" in d:
            bsdf.inputs["Alpha"].default_value = d["alpha"]
            try:
                m.surface_render_method = "BLENDED"
            except Exception:
                pass
    _mat_cache[name] = m
    return m

# ============================================================== lights registry
LIGHTS = []
def light(kind, pos, color, power, rng=4.0, spot_deg=None, direction=(0, 0, -1)):
    """kind: point | spot | area. power in Blender watts (preview); Unity importer rescales."""
    LIGHTS.append({"kind": kind, "pos": list(pos), "color": list(color), "power": power,
                   "range": rng, "spot": spot_deg, "dir": list(direction)})

# ============================================================== frames (facade coordinate systems)
class Frame:
    """origin: point on the facade plane at ground; t: unit along facade; n: unit toward the street."""
    def __init__(self, origin, t, n):
        self.o, self.t, self.n = Vector(origin), Vector(t), Vector(n)
    def p(self, u, v, o):
        return self.o + self.t * u + self.n * o + Vector((0, 0, v))
    def box(self, B, u0, u1, v0, v1, o0, o1, mat, faces=None, skip=()):
        a, b = self.p(u0, v0, o0), self.p(u1, v1, o1)
        # translate local face names (front = toward street, side = along t) into world keys
        fw = {}
        if faces:
            for k, val in faces.items():
                fw[self.key(k)] = val
        box(B, a.x, b.x, a.y, b.y, a.z, b.z, mat, faces=fw, skip=tuple(self.key(s) for s in skip))
    def key(self, local):
        vec = {"front": self.n, "back": -self.n, "right": self.t, "left": -self.t,
               "top": Vector((0, 0, 1)), "bottom": Vector((0, 0, -1))}[local]
        ax = max(range(3), key=lambda i: abs(vec[i]))
        return ("+" if vec[ax] > 0 else "-") + "xyz"[ax]

def rect(name):
    return ATLAS[name]["rect"]

def pick(kind):
    return R.choice([k for k, v in ATLAS.items() if v["kind"] == kind])

# ============================================================== building
WALLS = ["M_tile_facade", "M_tile_square", "M_plaster_white", "M_plaster_beige", "M_plaster_05", "M_plaster_worn", "M_concrete"]
GF_H, UF_H = 3.4, 2.9

def building(B, fr, u0, u1, style=None, shop=None, floors=None, depth=9.0, seed=0):
    r = random.Random(seed)
    w = u1 - u0
    style = style or r.choice(["apartment", "apartment", "zakkyo", "office", "house"])
    shop = shop or r.choice(["izakaya", "izakaya", "shutter", "shutter", "glass", "dark"])
    floors = floors or r.randint(2, 5)
    wall = r.choice(WALLS)
    top = GF_H + UF_H * (floors - 1)
    T = 0.25  # facade wall thickness

    # ---- masses (kept behind the facade, leaving a gap for window depth)
    fr.box(B, u0, u1, GF_H, top, -depth, -0.9, "M_concrete", skip=("bottom",))
    fr.box(B, u0, u1, 0, GF_H, -depth, -3.6, "M_concrete", skip=("bottom",))
    fr.box(B, u0, u1, top, top + 0.12, -depth, 0.0, "M_concrete")  # roof slab
    # parapet
    fr.box(B, u0, u1, top + 0.12, top + 0.9, -0.15, 0.0, wall)
    fr.box(B, u0, u1, top + 0.12, top + 0.9, -depth, -depth + 0.15, wall)
    for uu in (u0, u1 - 0.15):
        fr.box(B, uu, uu + 0.15, top + 0.12, top + 0.9, -depth, 0, wall)
    # end walls of the facade gap (visible where neighbours differ)
    for uu in (u0, u1 - 0.12):
        fr.box(B, uu, uu + 0.12, GF_H, top, -0.9, -T, wall)
    # side walls of the whole volume (cheap; neighbours hide most)
    fr.box(B, u0 - 0.01, u0, 0, top, -depth, 0, wall, skip=("front", "back", "top", "bottom", "right"))
    fr.box(B, u1, u1 + 0.01, 0, top, -depth, 0, wall, skip=("front", "back", "top", "bottom", "left"))

    # ---- ground floor
    pier = 0.3
    ou0, ou1 = u0 + pier, u1 - pier
    OH = 2.55
    fr.box(B, u0, ou0, 0, GF_H, -T, 0, wall)
    fr.box(B, ou1, u1, 0, GF_H, -T, 0, wall)
    fr.box(B, ou0, ou1, OH, GF_H, -T, 0, wall)
    # shop room
    room_d = 3.6
    fr.box(B, ou0, ou1, 0, 0.04, -room_d, -T, "M_concrete", skip=("bottom",))
    fr.box(B, ou0, ou1, OH + 0.3, OH + 0.35, -room_d, -T, "M_interior_wall")
    fr.box(B, ou0 - 0.05, ou0, 0, OH + 0.35, -room_d, -T, "M_interior_wall")
    fr.box(B, ou1, ou1 + 0.05, 0, OH + 0.35, -room_d, -T, "M_interior_wall")
    fr.box(B, ou0, ou1, OH, OH + 0.35, -T - 0.01, -T + 0.02, "M_interior_wall")  # header inner face

    lit_shop = shop in ("izakaya", "glass")
    mid = (u0 + u1) / 2
    if shop == "shutter":
        mat = r.choice(["M_shutter", "M_shutter_rust"])
        fr.box(B, ou0, ou1, 0, OH, -0.2, -0.17, mat)
        fr.box(B, ou0, ou1, OH - 0.3, OH, -0.17, -0.02, "M_metal_painted")  # shutter box
        if r.random() < 0.7:
            pr = rect(pick("poster")); ph = 0.55; pw = ph * ATLAS_ASPECT(pr)
            pu = r.uniform(ou0 + 0.2, ou1 - 0.2 - pw)
            quad(B, *[fr.p(pu + a * pw, 1.0 + b * ph, -0.165) for a, b in FRONT_QUAD(fr)], "M_signs", pr)
    else:
        # mullions + door frames
        frame_mat = "M_wood" if shop == "izakaya" else "M_alu"
        n_panels = max(2, int((ou1 - ou0) / 0.9))
        pw = (ou1 - ou0) / n_panels
        for i in range(n_panels + 1):
            uu = ou0 + i * pw
            fr.box(B, uu - 0.04, uu + 0.04, 0, OH, -0.24, -0.16, frame_mat)
        fr.box(B, ou0, ou1, 0, 0.12, -0.24, -0.14, frame_mat)
        fr.box(B, ou0, ou1, OH - 0.1, OH, -0.24, -0.14, frame_mat)
        if shop == "izakaya":
            glass = "M_glass_frosted_lit"
            # kōshi lattice
            for i in range(n_panels):
                for k in range(1, 6):
                    uu = ou0 + i * pw + k * pw / 6
                    fr.box(B, uu - 0.012, uu + 0.012, 0.12, OH - 0.1, -0.18, -0.15, "M_wood")
                fr.box(B, ou0 + i * pw, ou0 + (i + 1) * pw, 0.9, 0.95, -0.18, -0.15, "M_wood")
        else:
            glass = "M_glass_clear" if shop == "glass" else "M_glass"
        quad(B, *[fr.p(ou0 + a * (ou1 - ou0), 0.12 + b * (OH - 0.22), -0.2) for a, b in FRONT_QUAD(fr)], glass)
        if shop in ("glass", "dark"):
            # shelves with goods behind the glass
            for s in range(3):
                su = ou0 + 0.4 + s * (ou1 - ou0 - 0.8) / 2.5
                fr.box(B, su, su + 0.9, 0, 1.6, -2.8, -2.4, "M_alu")
                for lvl in (0.4, 0.8, 1.2):
                    for g in range(5):
                        gu = su + 0.05 + g * 0.17
                        m = r.choice(["M_plastic_red", "M_plastic_blue", "M_plastic_yellow", "M_plastic_green", "M_paint_white"])
                        fr.box(B, gu, gu + 0.13, lvl, lvl + r.uniform(0.15, 0.3), -2.75, -2.45, m)
            fr.box(B, ou0 + 0.2, ou1 - 0.2, 1.0, 1.05, -1.3, -0.7, "M_alu")  # counter top
            if shop == "glass":
                for k in range(2):
                    lu = ou0 + (k + 1) * (ou1 - ou0) / 3
                    fr.box(B, lu - 0.6, lu + 0.6, OH + 0.27, OH + 0.3, -2.2, -1.9, "M_lamp_cool")
                light("area", fr.p(mid, OH + 0.2, -1.6), (0.85, 0.93, 1.0), 35, 6)
        if shop == "izakaya":
            light("point", fr.p(mid, 1.8, -1.2), (1.0, 0.62, 0.32), 60, 6)
            # noren
            nr = rect(pick("noren"))
            nw = min(ou1 - ou0, 1.5); nh = min(0.9, nw / ATLAS_ASPECT(nr))
            nu = mid - nw / 2
            fr.box(B, nu - 0.05, nu + nw + 0.05, OH - 0.05, OH - 0.02, 0.02, 0.05, "M_wood")
            quad(B, *[fr.p(nu + a * nw, OH - 0.05 - nh + b * nh, 0.05) for a, b in FRONT_QUAD(fr)], "M_signs", nr)
            # akachochin either side of the door
            for side_u in (ou0 + 0.35, ou1 - 0.35):
                if r.random() < 0.8:
                    lantern(B, fr, side_u, OH - 0.1, r)
    # fascia sign (lightbox) above shop
    if shop != "shutter" or r.random() < 0.5:
        hr = rect(pick("hsign"))
        sw = min(w - 0.4, 3.2); sh = sw / ATLAS_ASPECT(hr)
        sh = min(sh, 0.7); sw = sh * ATLAS_ASPECT(hr)
        su = mid - sw / 2
        fr.box(B, su, su + sw, OH + 0.12, OH + 0.12 + sh, 0.0, 0.14, "M_metal_painted",
               faces={"front": ("M_signs", hr)})
        if lit_shop or r.random() < 0.6:
            light("point", fr.p(mid, OH + 0.4, 0.8), sign_color(hr), 25, 4)
    # awning
    if shop in ("dark", "glass") and r.random() < 0.6:
        am = r.choice(["M_awning_red", "M_awning_blue", "M_awning_green"])
        a0, a1 = fr.p(ou0, OH + 0.05, 0.0), fr.p(ou1, OH + 0.05, 0.0)
        b0, b1 = fr.p(ou0, OH - 0.35, 0.9), fr.p(ou1, OH - 0.35, 0.9)
        quad(B, *front_order(fr, b0, b1, a1, a0), am)
        quad(B, *front_order(fr, a0, a1, b1, b0), am)

    # ---- upper floors
    for f in range(1, floors):
        fz = GF_H + UF_H * (f - 1)
        kind = style
        if kind == "apartment":
            door_w = min(w - 1.0, 2.2)
            du = mid - door_w / 2
            facade_with_openings(B, fr, u0, u1, fz, UF_H, [(du, du + door_w, 0.05, 2.1)], wall, r)
            # balcony slab + solid parapet
            fr.box(B, u0 + 0.15, u1 - 0.15, fz - 0.05, fz + 0.1, 0, 1.0, "M_concrete")
            pm = r.choice(["M_plaster_white", "M_tile_square", "M_metal_painted"])
            fr.box(B, u0 + 0.15, u1 - 0.15, fz + 0.1, fz + 1.1, 0.92, 1.0, pm)
            for uu in (u0 + 0.15, u1 - 0.23):
                fr.box(B, uu, uu + 0.08, fz + 0.1, fz + 1.1, 0, 0.92, pm)
            if r.random() < 0.8:
                ac_unit(B, fr, u0 + 0.35, fz + 0.1, 0.1, r)
            if r.random() < 0.5:  # laundry pole
                tube(B, [fr.p(u0 + 0.3, fz + 1.9, 0.8), fr.p(u1 - 0.3, fz + 1.9, 0.8)], 0.015, "M_alu")
        elif kind == "zakkyo":
            ww = min(w - 1.2, 2.4)
            wu = mid - ww / 2
            facade_with_openings(B, fr, u0, u1, fz, UF_H, [(wu, wu + ww, 0.9, 2.3)], wall, r)
            # per-floor tenant sign
            hr = rect(pick("hsign"))
            sh = 0.42; sw = min(ww, sh * ATLAS_ASPECT(hr))
            fr.box(B, mid - sw / 2, mid + sw / 2, fz + 0.3, fz + 0.3 + sh, 0, 0.1, "M_metal_painted",
                   faces={"front": ("M_signs", hr)})
        elif kind == "office":
            facade_ribbon(B, fr, u0, u1, fz, UF_H, wall, r)
        else:  # house
            n = max(1, int((w - 0.6) / 1.9))
            ops = []
            for i in range(n):
                c = u0 + (i + 0.5) * w / n
                ww = r.uniform(0.8, 1.2)
                ops.append((c - ww / 2, c + ww / 2, 0.9, 2.2))
            facade_with_openings(B, fr, u0, u1, fz, UF_H, ops, wall, r)
            if r.random() < 0.6:
                ac_unit(B, fr, ops[0][1] + 0.1 if ops[0][1] + 0.9 < u1 else u0 + 0.1, fz + 0.3, 0.0, r, bracket=True)

    # ---- vertical blade sign at one end
    if style in ("zakkyo", "apartment", "office") and r.random() < 0.85:
        vr = rect(pick("vsign"))
        sh = min(top - GF_H - 0.3, r.uniform(2.2, 3.4)); sw = sh * ATLAS_ASPECT(vr)
        side = r.choice([0, 1])
        uu = u0 + 0.25 if side == 0 else u1 - 0.25
        fr.box(B, uu - 0.07, uu + 0.07, GF_H + 0.2, GF_H + 0.2 + sh, 0.15, 0.15 + sw, "M_metal_painted",
               faces={"left": ("M_signs", vr), "right": ("M_signs", vr)})
        for k in (0.3, sh - 0.3):
            fr.box(B, uu - 0.03, uu + 0.03, GF_H + 0.2 + k, GF_H + 0.24 + k, 0, 0.16, "M_steel_dark")
        light("point", fr.p(uu, GF_H + 0.2 + sh / 2, 0.15 + sw / 2), sign_color(vr), 20, 4)

    # ---- drain pipe
    pu = u0 + 0.12 if r.random() < 0.5 else u1 - 0.12
    tube(B, [fr.p(pu, 0.05, 0.08), fr.p(pu, top + 0.5, 0.08)], 0.05, "M_pvc_grey", sides=6)
    # ---- roof clutter
    if r.random() < 0.6:
        cylinder(B, *fr.p(u0 + w * 0.5, 0, -depth * 0.5).xy, top + 0.12, top + 1.6, 0.6, 0.6, "M_metal_painted", segs=10)
    if r.random() < 0.5:
        a = fr.p(u0 + 0.6, top + 0.12, -depth * 0.3)
        tube(B, [a, a + Vector((0, 0, 2.5))], 0.02, "M_alu", sides=4)
        tube(B, [a + Vector((-0.6, 0, 2.2)), a + Vector((0.6, 0, 2.2))], 0.015, "M_alu", sides=4)
    # gas / electric meters on the pier
    if r.random() < 0.7:
        fr.box(B, u0 + 0.05, u0 + 0.25, 1.4, 1.7, 0, 0.12, "M_ac_unit")
    return top

def ATLAS_ASPECT(rc):
    # rect is in UV units of a square atlas -> pixel aspect
    return (rc[2] - rc[0]) / (rc[3] - rc[1])

def FRONT_QUAD(fr):
    """Corner order (a,b) in facade (u,v) units that is CCW when seen from the street."""
    # world right-hand seen from the street = -(n x z)... compute sign of t relative to that
    right = Vector((0, 0, 1)).cross(fr.n) * -1  # n x up gives left? choose explicitly below
    right = fr.n.cross(Vector((0, 0, 1))) * -1
    if right.dot(fr.t) > 0:
        return [(0, 0), (1, 0), (1, 1), (0, 1)]
    return [(1, 0), (0, 0), (0, 1), (1, 1)]

def front_order(fr, a, b, c, d):
    n = (Vector(b) - Vector(a)).cross(Vector(c) - Vector(a))
    return (a, b, c, d) if n.dot(fr.n) > 0 or n.z > 0.5 else (d, c, b, a)

def sign_color(rc):
    """Average emissive colour of an atlas rect (for the matching light)."""
    return SIGN_COLORS.get(tuple(rc), (1, 0.8, 0.6))

def facade_with_openings(B, fr, u0, u1, fz, fh, openings, wall, r):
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
        window(B, fr, a, b, fz + v0, fz + v1, r)
        cur = b
    if cur < u1:
        fr.box(B, cur, u1, fz + v_lo, fz + v_hi, -T, 0, wall)

def window(B, fr, a, b, z0, z1, r):
    T = 0.25
    # reveal (inner jambs)
    fr.box(B, a, b, z0 - 0.02, z0, -T, 0.03, "M_concrete")  # sill
    lit = r.random() < 0.28
    gm = "M_glass"
    if lit:
        gm = r.choice(["M_window_lit_warm", "M_window_curtain", "M_window_lit_cool"])
    quad(B, *[fr.p(a + x * (b - a), z0 + y * (z1 - z0), -0.14) for x, y in FRONT_QUAD(fr)], gm)
    # aluminium frame
    fm = "M_alu"
    fr.box(B, a, b, z0, z0 + 0.05, -0.16, -0.1, fm)
    fr.box(B, a, b, z1 - 0.05, z1, -0.16, -0.1, fm)
    fr.box(B, a, a + 0.05, z0, z1, -0.16, -0.1, fm)
    fr.box(B, b - 0.05, b, z0, z1, -0.16, -0.1, fm)
    mid = (a + b) / 2
    fr.box(B, mid - 0.025, mid + 0.025, z0, z1, -0.15, -0.11, fm)
    if lit and r.random() < 0.6:
        light("point", fr.p(mid, (z0 + z1) / 2, 0.6), MATDEF[gm]["emit"], 6, 3)
    # metal grille on some ground-adjacent / small windows
    if r.random() < 0.15:
        for k in range(6):
            uu = a + (k + 0.5) * (b - a) / 6
            fr.box(B, uu - 0.01, uu + 0.01, z0, z1, 0.02, 0.05, "M_steel_dark")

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

def ac_unit(B, fr, u, v, o, r, bracket=False):
    w, h, d = 0.8, 0.55, 0.28
    o0 = o + (0.05 if not bracket else 0.1)
    fr.box(B, u, u + w, v, v + h, o0, o0 + d, "M_ac_unit", faces={"front": ("M_ac_grille", None)})
    if bracket:
        for uu in (u + 0.1, u + w - 0.1):
            fr.box(B, uu - 0.02, uu + 0.02, v - 0.05, v, 0, o0 + d, "M_steel_dark")
    # refrigerant pipe running down
    tube(B, [fr.p(u + w + 0.05, v + 0.2, o0 + 0.1), fr.p(u + w + 0.1, v + 0.2, 0.03), fr.p(u + w + 0.1, 0.4, 0.03)], 0.025, "M_paint_white", sides=4)

def lantern(B, fr, u, v_top, r):
    lr = rect(pick("lantern"))
    c = fr.p(u, 0, 0.35)
    h, rad = 0.55, 0.2
    cylinder(B, c.x, c.y, v_top - h, v_top, rad, rad, "M_signs", segs=12, caps=True, cap_mat="M_lantern_cap",
             rect=lr, rings=4, profile=lambda t: 0.72 + 0.28 * math.sin(math.pi * t))
    tube(B, [fr.p(u, v_top, 0.35), fr.p(u, v_top + 0.2, 0.35), fr.p(u, v_top + 0.2, 0.0)], 0.008, "M_wire")
    light("point", (c.x, c.y, v_top - h / 2), (1.0, 0.32, 0.12), 18, 3.5)

def vending(B, fr, u, r, which=None):
    vr = rect(which or pick("vending"))
    w, h, d = 1.0, 1.83, 0.75
    body = {"vending_00": "M_paint_white", "vending_01": "M_plastic_blue", "vending_02": "M_paint_white"}.get(
        next(k for k, v in ATLAS.items() if v["rect"] == vr), "M_paint_white")
    fr.box(B, u, u + w, 0, h, 0.02, 0.02 + d, body, faces={"front": ("M_signs", vr), "top": ("M_black", None)})
    light("point", fr.p(u + w / 2, 1.2, d + 0.6), (0.85, 0.93, 1.0), 30, 4)

# ============================================================== street furniture
def utility_pole(B, x, y, lamp_dir, r, transformer=False):
    cylinder(B, x, y, 0, 11.0, 0.17, 0.12, "M_pole", segs=10)
    arms = []
    for z, L in ((10.4, 1.6), (9.6, 1.3), (8.6, 1.0)):
        box(B, x - L / 2, x + L / 2, y - 0.05, y + 0.05, z, z + 0.1, "M_steel_dark")
        for k in (-L / 2 + 0.1, 0.0, L / 2 - 0.1):
            if abs(k) < 0.01:
                continue
            cylinder(B, x + k, y, z + 0.1, z + 0.22, 0.04, 0.03, "M_paint_white", segs=6)
            arms.append(Vector((x + k, y, z + 0.2)))
    if transformer:
        cylinder(B, x + 0.38, y, 7.2, 8.2, 0.26, 0.26, "M_pvc_grey", segs=10)
        box(B, x + 0.1, x + 0.2, y - 0.08, y + 0.08, 7.5, 7.9, "M_steel_dark")
    # street lamp
    lz = 5.4
    tube(B, [(x, y, lz), (x + lamp_dir * 0.5, y, lz + 0.25), (x + lamp_dir * 0.9, y, lz + 0.25)], 0.03, "M_steel_dark", sides=5)
    lx = x + lamp_dir * 0.95
    box(B, lx - 0.18, lx + 0.18, y - 0.09, y + 0.09, lz + 0.15, lz + 0.28, "M_steel_dark", faces={"-z": ("M_lamp_cool", None)})
    light("spot", (lx, y, lz + 0.1), (0.82, 0.9, 1.0), 400, 14, spot_deg=110)
    # ad / address band on the pole
    pr = rect(pick("plate"))
    box(B, x - 0.2, x + 0.2, y - 0.19, y - 0.17, 2.0, 2.0 + 0.4 / ATLAS_ASPECT(pr) * 1.0, "M_metal_painted",
        faces={"-y": ("M_signs", pr)})
    # step bolts
    for k in range(8):
        z = 2.4 + k * 0.45
        a = k % 2 * math.pi
        box(B, x + math.cos(a) * 0.12, x + math.cos(a) * 0.3, y - 0.015, y + 0.015, z, z + 0.03, "M_steel_dark")
    return arms

def trash_pile(B, x, y, r, n=7):
    for i in range(n):
        m = r.choice(["M_trashbag", "M_trashbag", "M_trashbag_white"])
        rx = r.uniform(0.18, 0.27)
        blob(B, x + r.uniform(-0.3, 0.3), y + r.uniform(-0.45, 0.45), rx * 0.75 + (0.25 if i > 4 else 0), rx, rx * r.uniform(0.8, 1.1), rx * 0.75, m,
             seed=r.randint(0, 9999), lat=9, lon=12, jitter=0.12)
        tube(B, [(x, y, 0), (x, y, 0.0)], 0.0, m) if False else None
    # crow net


def crates(B, x, y, r):
    m = r.choice(["M_plastic_yellow", "M_plastic_red", "M_plastic_blue"])
    stack = r.randint(1, 3)
    for s in range(stack):
        z = s * 0.31
        dx = r.uniform(-0.03, 0.03)
        box(B, x - 0.24 + dx, x + 0.24 + dx, y - 0.17, y + 0.17, z, z + 0.3, m, faces={"+z": ("M_black", None)})
        for k in range(3):  # side slots
            zz = z + 0.06 + k * 0.08
            box(B, x - 0.245 + dx, x + 0.245 + dx, y - 0.175, y + 0.175, zz, zz + 0.03, "M_black", skip=("+z", "-z"))
        for k in range(4):  # bottles
            if s == stack - 1 and r.random() < 0.5:
                cylinder(B, x - 0.15 + k * 0.1, y, z + 0.3, z + 0.55, 0.035, 0.03, "M_glass", segs=6)

def potted_plants(B, x, y, r, along="y"):
    for i in range(r.randint(2, 5)):
        px = x + (r.uniform(-0.1, 0.1) if along == "y" else i * 0.45)
        py = y + (i * 0.45 if along == "y" else r.uniform(-0.1, 0.1))
        rr = r.uniform(0.12, 0.2)
        cylinder(B, px, py, 0, rr * 1.6, rr * 0.8, rr, "M_terracotta" if r.random() < 0.6 else "M_plastic_green", segs=8)
        for k in range(r.randint(5, 9)):
            a = r.uniform(0, 2 * math.pi); d = r.uniform(0, rr * 0.9)
            s_ = rr * r.uniform(0.45, 0.75)
            blob(B, px + math.cos(a) * d, py + math.sin(a) * d, rr * 1.6 + r.uniform(0.05, rr * 1.6), s_, s_, s_ * 1.2,
                 r.choice(["M_plant", "M_plant_b"]), seed=r.randint(0, 9999), lat=4, lon=6, jitter=0.35)

def bicycle(B, x, y, ang, r):
    ca, sa = math.cos(ang), math.sin(ang)
    def P(a, z, s=0.0):
        return (x + ca * a - sa * s, y + sa * a + ca * s, z)
    for a in (-0.52, 0.52):
        ring = [P(a + 0.33 * math.cos(t), 0.34 + 0.33 * math.sin(t)) for t in (2 * math.pi * k / 16 for k in range(17))]
        tube(B, ring, 0.018, "M_rubber", sides=4)
    col = r.choice(["M_paint_white", "M_plastic_red", "M_plastic_blue", "M_alu"])
    tube(B, [P(-0.52, 0.34), P(-0.1, 0.34), P(0.05, 0.78), P(0.45, 0.8), P(0.52, 0.34)], 0.02, col, sides=4)
    tube(B, [P(-0.1, 0.34), P(-0.15, 0.85)], 0.018, col, sides=4)
    tube(B, [P(-0.25, 0.88), P(-0.05, 0.88)], 0.03, "M_black", sides=4)  # saddle
    tube(B, [P(0.45, 0.8), P(0.42, 1.0), P(0.42, 1.0, -0.25), P(0.42, 1.0, 0.25)], 0.014, "M_alu", sides=4)
    box(B, *sorted((P(0.55, 0)[0], P(0.8, 0)[0])), *sorted((P(0, 0, -0.14)[1], P(0, 0, 0.14)[1])), 0.75, 0.95, "M_alu")  # basket

def cone(B, x, y):
    cylinder(B, x, y, 0, 0.7, 0.17, 0.02, "M_cone", segs=8, caps=False)
    box(B, x - 0.2, x + 0.2, y - 0.2, y + 0.2, 0, 0.04, "M_black")

def gas_cylinders(B, x, y):
    for k in range(2):
        cylinder(B, x + k * 0.38, y, 0, 1.2, 0.18, 0.18, "M_gas_cyl", segs=10)
        cylinder(B, x + k * 0.38, y, 1.2, 1.3, 0.07, 0.07, "M_steel_dark", segs=6)

def standing_sign(B, x, y, face_key, r):
    hr = rect(pick("vsign"))
    w = 0.38; h = w / ATLAS_ASPECT(hr)
    h = min(h, 1.3); w = h * ATLAS_ASPECT(hr)
    if face_key in ("+x", "-x"):
        box(B, x - 0.12, x + 0.12, y - w / 2, y + w / 2, 0.15, 0.15 + h, "M_paint_white",
            faces={"+x": ("M_signs", hr), "-x": ("M_signs", hr)})
    else:
        box(B, x - w / 2, x + w / 2, y - 0.12, y + 0.12, 0.15, 0.15 + h, "M_paint_white",
            faces={"+y": ("M_signs", hr), "-y": ("M_signs", hr)})
    box(B, x - 0.2, x + 0.2, y - 0.2, y + 0.2, 0, 0.15, "M_black")
    light("point", (x, y, 0.15 + h / 2), sign_color(hr), 8, 2.5)

# ============================================================== layout
SIGN_COLORS = {}

def compute_sign_colors():
    for name, m in ATLAS.items():
        if "color" in m:
            SIGN_COLORS[tuple(m["rect"])] = tuple(m["color"])
    return
    try:
        img = bpy.data.images.load(os.path.join(GEN, "signs_atlas_emis.png"), check_existing=True)
        W, H = img.size
        px = img.pixels[:]
        for name, m in ATLAS.items():
            x, y, w, h = m["px"]
            acc = [0, 0, 0]; cnt = 0
            for sy in range(5):
                for sx in range(5):
                    xx = int(x + (sx + 0.5) * w / 5); yy = H - 1 - int(y + (sy + 0.5) * h / 5)
                    i = (yy * W + xx) * 4
                    acc[0] += px[i]; acc[1] += px[i + 1]; acc[2] += px[i + 2]; cnt += 1
            c = [a / cnt for a in acc]
            mx = max(c) or 1
            SIGN_COLORS[tuple(m["rect"])] = tuple(min(1.0, v / mx) for v in c) if max(c) > 0.02 else (1, 0.8, 0.6)
    except Exception as e:
        print("sign colours failed:", e)

def build():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    compute_sign_colors()
    col = bpy.data.collections.new("Alley01")
    bpy.context.scene.collection.children.link(col)
    builders = []
    def nb(name):
        b = Builder(name); builders.append(b); return b

    L = 46.0           # alley length
    HW = 2.0           # half width (4 m alley)
    X = 9.0            # cross street width
    ground = nb("Ground")

    # alley ground with slight crown and concrete gutters
    box(ground, -HW + 0.3, HW - 0.3, -X, L + X, -0.3, 0.0, "M_asphalt_b", skip=("-z",))
    for s in (-1, 1):
        x0 = s * (HW - 0.3); x1 = s * HW
        box(ground, x0, x1, 0, L, -0.3, -0.02, "M_gutter", skip=("-z",))
        for k in range(int(L / 1.0)):
            y = k * 1.0 + 0.05
            box(ground, x0 + s * 0.03, x1 - s * 0.03, y, y + 0.9, -0.025, -0.012, "M_metal_plate", skip=("-z",))
    # cross streets
    for yc in (-X, L):
        box(ground, -40, -HW + 0.3, yc, yc + X, -0.3, 0.0, "M_asphalt", skip=("-z",))
        box(ground, HW - 0.3, 40, yc, yc + X, -0.3, 0.0, "M_asphalt", skip=("-z",))
    # stop line + manholes
    box(ground, -HW + 0.4, HW - 0.4, L - 1.6, L - 1.3, 0.0, 0.004, "M_paint_white", skip=("-z",))
    for y in (12.0, 30.0):
        cylinder(ground, 0.3, y, 0.0, 0.01, 0.32, 0.32, "M_metal_plate", segs=12)
    # puddle decals (rotated quads, 2x2 atlas)
    pud = nb("Puddles")
    rp = random.Random(SEED + 77)
    for k in range(22):
        cy = rp.uniform(-6, L + 6); cx = rp.uniform(-HW + 0.5, HW - 0.5) if -0.5 < cy < L + 0.5 else rp.uniform(-6, 6)
        sx, sy = rp.uniform(0.6, 2.2), rp.uniform(0.6, 2.8)
        a = rp.uniform(0, math.pi)
        ca, sa = math.cos(a), math.sin(a)
        corners = [(-sx / 2, -sy / 2), (sx / 2, -sy / 2), (sx / 2, sy / 2), (-sx / 2, sy / 2)]
        pts = [(cx + ca * u - sa * v, cy + sa * u + ca * v, 0.004) for u, v in corners]
        q = rp.randint(0, 3); u0, v0 = (q % 2) * 0.5, 0.5 - (q // 2) * 0.5
        quad(pud, *pts, "M_puddle", (u0, v0, u0 + 0.5, v0 + 0.5))

    # ---- alley buildings, both sides
    lots = {}
    for side in (-1, 1):
        fr_origin = Vector((side * HW, 0, 0))
        n = Vector((-side, 0, 0))
        t = Vector((0, 1, 0))
        fr = Frame(fr_origin, t, n)
        u = 0.0
        i = 0
        lots[side] = []
        while u < L - 0.5:
            w = R.uniform(3.6, 6.2)
            if L - (u + w) < 3.0:
                w = L - u
            seed = SEED * 100 + (side + 1) * 50 + i
            Bb = nb(f"Bldg_{'L' if side < 0 else 'R'}{i:02d}")
            style = None
            shop = None
            if i == 1 and side == -1:
                shop = "izakaya"
            top = building(Bb, fr, u, u + w, style=style, shop=shop, seed=seed)
            lots[side].append((u, u + w, top, fr))
            u += w; i += 1

    # ---- cross-street rows (close the vistas at both ends)
    for (yy, ny, tag) in ((L + X, -1, "F"), (-X, 1, "N")):
        fr = Frame(Vector((0, yy, 0)), Vector((1 if ny < 0 else -1, 0, 0)), Vector((0, ny, 0)))
        u = -26.0
        i = 0
        while u < 26.0:
            w = R.uniform(5, 9)
            Bb = nb(f"Bldg_{tag}{i:02d}")
            building(Bb, fr, u, u + w, floors=R.randint(3, 7), seed=SEED * 977 + i + (0 if tag == "F" else 500))
            u += w; i += 1
        # near-side rows of the cross streets (beside the alley mouth), facing across
        for s in (-1, 1):
            fr2 = Frame(Vector((0, L if tag == "F" else 0, 0)), Vector((-1 if tag == "F" else 1, 0, 0)), Vector((0, 1 if tag == "F" else -1, 0)))
            uu = HW + 9.0 if s > 0 else -26.0
            end = 26.0 if s > 0 else -HW - 9.0
            # fr2.t is +-x; convert world-x range into frame u
            k = 0
            while uu < end - 0.1:
                w = min(R.uniform(5, 8), end - uu)
                a, b = (uu, uu + w)
                ua, ub = (a, b) if fr2.t.x > 0 else (-b, -a)
                Bb = nb(f"Bldg_{tag}S{s:+d}{k}")
                building(Bb, fr2, ua, ub, floors=R.randint(2, 6), seed=SEED * 31 + k + s * 50 + (0 if tag == "F" else 900))
                uu += w; k += 1

    # ---- utility poles and wires
    poles = []
    st = nb("Street")
    py = [3.0, 17.0, 31.0, 44.5]
    for i, y in enumerate(py):
        s = -1 if i % 2 == 0 else 1
        x = s * (HW - 0.45)
        arms = utility_pole(st, x, y, -s, R, transformer=(i == 1))
        poles.append((x, y, arms))
    wires = nb("Wires")
    for (xa, ya, aa), (xb, yb, ab) in zip(poles, poles[1:]):
        for p, q in zip(aa, ab):
            tube(wires, catenary(p, q, R.uniform(0.35, 0.7)), 0.009, "M_wire", sides=3)
        # a couple of fat bundled cables lower down
        for z in (7.6, 7.9):
            tube(wires, catenary((xa, ya, z), (xb, yb, z), 0.6), 0.022, "M_wire", sides=4)
    # service drops from poles to facades
    for (x, y, arms) in poles:
        for k in range(5):
            side = R.choice([-1, 1])
            cand = [l for l in lots[side] if abs((l[0] + l[1]) / 2 - y) < 12]
            if not cand:
                continue
            u0, u1, top, fr = R.choice(cand)
            tz = R.uniform(4.0, min(top - 0.3, 8.0)) if top > 4.4 else top - 0.2
            end = fr.p(R.uniform(u0 + 0.3, u1 - 0.3), tz, 0.02)
            start = Vector((x, y, R.uniform(7.0, 8.4)))
            tube(wires, catenary(start, end, R.uniform(0.2, 0.5), n=10), 0.007, "M_wire", sides=3)
            # insulator hook on the facade
            box(wires, end.x - 0.03, end.x + 0.03, end.y - 0.03, end.y + 0.03, end.z - 0.03, end.z + 0.03, "M_paint_white")
    # random cross-alley cables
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
        light("point", (0, pts[8].y, pts[8].z - 0.3), (1.0, 0.45, 0.2), 30, 5)

    # ---- facade clutter at street level: meters, pipes, mailboxes, small frosted windows
    clut = nb("Clutter")
    for side in (-1, 1):
        for (u0, u1, top, fr) in lots[side]:
            if R.random() < 0.6:  # electric / water meter box cluster
                uu = u0 + 0.05 if R.random() < 0.5 else u1 - 0.35
                fr.box(clut, uu, uu + 0.28, 1.55, 1.9, 0, 0.14, "M_ac_unit")
                fr.box(clut, uu + 0.04, uu + 0.24, 1.62, 1.8, 0.14, 0.15, "M_glass")
                tube(clut, [fr.p(uu + 0.14, 1.55, 0.05), fr.p(uu + 0.14, 0.05, 0.05)], 0.018, "M_steel_dark", sides=4)
            if R.random() < 0.5:  # gas pipe running along the facade
                v = R.uniform(2.2, 2.45)
                tube(clut, [fr.p(u0 + 0.05, v, 0.06), fr.p(u1 - 0.05, v, 0.06)], 0.025, "M_paint_yellow", sides=5)
            if R.random() < 0.35:  # mailbox
                uu = u0 + 0.35
                fr.box(clut, uu, uu + 0.32, 1.0, 1.4, 0, 0.12, R.choice(["M_metal_painted", "M_alu", "M_plastic_red"]))
            if R.random() < 0.5:  # cable bundle hanging down the facade from wires above
                uu = R.uniform(u0 + 0.3, u1 - 0.3)
                tube(clut, [fr.p(uu, min(top, 7.5), 0.03), fr.p(uu + 0.05, 3.6, 0.03), fr.p(uu + 0.15, 3.0, 0.03)], 0.012, "M_wire", sides=3)

    # ---- props along both edges (skip spots under poles)
    props = nb("Props")
    def free(y):
        return all(abs(y - p[1]) > 1.2 for p in poles)
    for side in (-1, 1):
        x_edge = side * (HW - 0.5)
        y = 1.5
        while y < L - 2:
            if free(y):
                roll = R.random()
                fr = lots[side][0][3]
                if roll < 0.12:
                    vending(props, fr, y, R)
                    if R.random() < 0.5 and free(y + 1.05):
                        vending(props, fr, y + 1.05, R); y += 1.05
                    y += 1.2
                elif roll < 0.25:
                    trash_pile(props, x_edge, y, R)
                elif roll < 0.4:
                    crates(props, x_edge, y, R)
                    if R.random() < 0.6:
                        crates(props, x_edge, y + 0.4, R)
                elif roll < 0.52:
                    potted_plants(props, side * (HW - 0.35), y, R)
                elif roll < 0.62:
                    bicycle(props, side * (HW - 0.55), y, math.pi / 2 + R.uniform(-0.3, 0.3), R)
                elif roll < 0.7:
                    standing_sign(props, side * (HW - 0.55), y, "+y", R)
                elif roll < 0.74:
                    gas_cylinders(props, side * (HW - 0.3) - 0.2, y)
                elif roll < 0.77:
                    cone(props, side * (HW - 0.6), y)
            y += R.uniform(1.2, 3.0)

    # ---- distant skyline (fills the horizon above the roofs)
    sky = nb("Skyline")
    rs = random.Random(SEED + 5)
    for k in range(60):
        ang = 2 * math.pi * k / 60 + rs.uniform(-0.03, 0.03)
        dist = rs.uniform(70, 150)
        cx, cy = math.cos(ang) * dist, L / 2 + math.sin(ang) * dist
        wdt = rs.uniform(14, 30); hgt = rs.uniform(18, 95)
        box(sky, cx - wdt / 2, cx + wdt / 2, cy - wdt / 2, cy + wdt / 2, 0, hgt, "M_skyline", skip=("-z",))
        if rs.random() < 0.35:  # aircraft warning light
            light("point", (cx, cy, hgt + 1.0), (1.0, 0.1, 0.05), 300, 3)

    # ---- fake wet-street reflections: a soft vertical streak on the ground under every bright light
    #      (URP has no SSR on mobile; additive vertex-coloured quads are the classic cheap trick)
    streaks = nb("NeonStreaks")
    for l in LIGHTS:
        x, y, z = l["pos"]
        if l["kind"] != "point" or z < 1.2 or z > 9 or l["power"] < 12:
            continue
        inside = abs(x) < HW + 0.6 and -X < y < L + X
        if not inside:
            continue
        gx = max(-HW + 0.35, min(HW - 0.35, x))  # reflection lands on the street, not inside walls
        c = l["color"]
        k = min(1.0, l["power"] / 40.0) * 0.12
        ln = 0.7 + z * 0.45; wd = 0.08 + l["power"] / 700.0
        pts = [(gx - wd, y - ln, 0.008), (gx + wd, y - ln, 0.008), (gx + wd, y + ln, 0.008), (gx - wd, y + ln, 0.008)]
        streaks.face(pts, "M_neon_streak", [(0, 0), (1, 0), (1, 1), (0, 1)], col=(c[0] * k, c[1] * k, c[2] * k, 1.0))

    # ---- assemble objects
    objs = [b.build(col) for b in builders]
    objs = [o for o in objs if o]
    # light markers
    lcol = bpy.data.collections.new("Lights")
    bpy.context.scene.collection.children.link(lcol)
    out_lights = {}
    for i, l in enumerate(LIGHTS):
        name = f"LT_{i:03d}"
        e = bpy.data.objects.new(name, None)
        e.location = l["pos"]
        lcol.objects.link(e)
        out_lights[name] = {k: v for k, v in l.items() if k != "pos"}
    tris = sum(sum(len(p.vertices) - 2 for p in o.data.polygons) for o in objs)
    print(f"BUILD objects={len(objs)} tris={tris} lights={len(LIGHTS)}")
    return objs, out_lights

# ============================================================== preview render
CAMS = {
    "street": ((0.4, -1.5, 1.6), (88.5, 0, 0), 24),        # eye level looking down the alley (+Y)
    "street2": ((-0.9, 20.0, 1.65), (86, 0, -20), 24),
    "high": ((1.6, -6.0, 7.5), (72, 0, 8), 24),
    "reverse": ((0.0, 44.0, 1.6), (88, 0, 180), 24),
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
        if l["kind"] == "area":
            ob.rotation_euler = (0, 0, 0)  # points down
        sc.collection.objects.link(ob)
    # moon-ish fill + sky
    sun = bpy.data.lights.new("moon", "SUN"); sun.energy = 0.02; sun.color = (0.6, 0.7, 1.0)
    so = bpy.data.objects.new("moon", sun); so.rotation_euler = (math.radians(50), 0, math.radians(30)); sc.collection.objects.link(so)
    world = bpy.data.worlds.new("night"); sc.world = world; world.use_nodes = True
    bg = world.node_tree.nodes["Background"]
    bg.inputs["Color"].default_value = (0.035, 0.03, 0.04, 1); bg.inputs["Strength"].default_value = 1.0
    # volumetric haze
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
                             path_mode="STRIP", embed_textures=False, add_leaf_bones=False)
    with open(os.path.join(EXPORT, "Alley01_lights.json"), "w") as f:
        json.dump(lights, f, indent=1)
    print("EXPORTED", fbx)

if __name__ == "__main__":
    objs, lights = build()
    if "--export" in argv:
        export_fbx(objs, lights)
    if arg("--render"):
        cams = arg("--cam", "street").split(",")
        for i, c in enumerate(cams):
            preview(arg("--render").replace("{cam}", c), c, arg("--res", "960x540"), int(arg("--samples", 32)), setup=(i == 0))
