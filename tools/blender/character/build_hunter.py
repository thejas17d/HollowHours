"""Hollow Hours - the Car Park hunter (owner: character). Built headless with MPFB + procedural armour.

Run (through the lock, with the isolated MPFB user folder):
    python -I tools/character/blender_char.py tools/blender/character/build_hunter.py [-- --no-render]

An armoured, grounded figure (docs/trials/CAR_PARK.md): riot helmet with a smoked visor and a helmet torch, padded
softshell jacket under a quilted vest, shoulder / elbow / knee pads, gauntlet gloves, belt with pouches, cargo trousers
tucked into boots, a knit balaclava (no visible skin), and a long steel pry-bar. No insignia, no gore.

  1. MPFB body (tall, heavy, game_engine rig = same 53-bone skeleton as the survivors) + three CC0 MakeHuman clothes
     (toigo_fisherman_sweater -> jacket shell, cortu_cargo_pants, culturalibre_hero_boots_1); T-pose bind
  2. procedural parts generated against the fitted body (in the bind pose): helmet shell + neck guard, visor, torch,
     vest, pads, gloves, balaclava, belt + pouches; weights copied from the body / clothes or rigid to one bone
  3. everything hidden under an outer layer is culled; the body skin is fully covered and is removed
  4. ONE 2048 cloth atlas (albedo / normal / mask, procedural textures + recoloured clothes) + Visor + Lens materials
  5. exports art/character/export/Hunter.fbx (renderer "Body" skinned, "Pipe" unskinned: the builder in Unity parents
     it to the right hand bone) + Hunter.json (height, torch light position/direction, triangle counts)
"""
import bpy, bmesh, sys, os, json, math, glob, time
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import build_survivors as BS   # MPFB setup + shared helpers (its main() only runs as a script)
from bl_ext.user_default.mpfb.services.humanservice import HumanService

EXPORT, RENDERS, DATA = BS.EXPORT, BS.RENDERS, BS.DATA
TAG = "Hunter"
TRI_BUDGET = 40000
A = 2048
RNG = np.random.default_rng(4242)

HUNTER = dict(
    id="hunter", index=0, name_en="Hunter", name_jp="狩人", blurb="",
    phenotype=dict(gender=1.0, age=0.6, muscle=0.85, weight=0.62, height=0.69, proportions=0.8, cupsize=0.5, firmness=0.5),
    targets=[("head-square", 0.3)],
    skin="young_asian_male",
    cloth=["toigo_fisherman_sweater", "cortu_cargo_pants", "culturalibre_hero_boots_1"],
)

# cloth atlas regions (x, y, w, h; image rows from the top)
R_JACKET = (0, 0, 1024, 1024)
R_PANTS = (1024, 0, 1024, 1024)
R_BOOTS = (0, 1024, 512, 512)
R_VEST = (512, 1024, 1024, 512)
R_GLOVE = (1536, 1024, 256, 256)
R_KNIT = (1792, 1024, 256, 256)
R_SHELL = (1536, 1280, 512, 256)
R_WEB = (1536, 1536, 512, 256)
R_PIPE = (0, 1536, 1024, 256)
R_GUARD = (1024, 1536, 512, 256)


def log(*a):
    print("[hunter]", *a, flush=True)


# ------------------------------------------------------------------------------------------------ procedural textures
def noise(h, w, cells, seed, tile=True):
    """Smooth value noise in [0,1], tileable."""
    r = np.random.default_rng(seed)
    gh, gw = max(2, int(cells[0])), max(2, int(cells[1]))
    g = r.random((gh, gw)).astype(np.float32)
    y = np.linspace(0, gh, h, endpoint=False); x = np.linspace(0, gw, w, endpoint=False)
    y0 = np.floor(y).astype(int); x0 = np.floor(x).astype(int)
    fy = (y - y0)[:, None]; fx = (x - x0)[None, :]
    fy = fy * fy * (3 - 2 * fy); fx = fx * fx * (3 - 2 * fx)
    y1 = (y0 + 1) % gh; x1 = (x0 + 1) % gw
    a = g[y0][:, x0]; b = g[y0][:, x1]; c = g[y1][:, x0]; d = g[y1][:, x1]
    return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy


def fbm(h, w, base, octaves, seed):
    out = np.zeros((h, w), np.float32); amp = 1.0; tot = 0.0
    for o in range(octaves):
        out += amp * noise(h, w, (base[0] * 2 ** o, base[1] * 2 ** o), seed + o * 17)
        tot += amp; amp *= 0.5
    return out / tot


def height_to_normal(hm, strength):
    dx = (np.roll(hm, -1, 1) - np.roll(hm, 1, 1)) * strength
    dy = (np.roll(hm, -1, 0) - np.roll(hm, 1, 0)) * strength
    n = np.stack([-dx, dy, np.ones_like(hm)], -1)    # image rows grow downward: flip dy for +V up (Blender bottom-up later)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    return n * 0.5 + 0.5


class Atlas:
    """Top-left based rect writes into bottom-up numpy images (Blender pixel order)."""
    def __init__(self):
        self.alb = np.zeros((A, A, 4), np.float32); self.alb[..., 3] = 1
        self.nrm = np.zeros((A, A, 4), np.float32); self.nrm[..., :3] = (0.5, 0.5, 1.0); self.nrm[..., 3] = 1
        self.msk = np.zeros((A, A, 4), np.float32); self.msk[..., 1] = 1; self.msk[..., 3] = 0.3

    def put(self, rect, alb=None, nrm=None, metal=0.0, ao=None, wet=0.5, smooth=0.3):
        x, y, w, h = rect
        r0, r1 = A - (y + h), A - y
        flip = lambda a: a[::-1]          # given top-down arrays -> bottom-up rows
        if alb is not None: self.alb[r0:r1, x:x + w, :3] = flip(alb)
        if nrm is not None: self.nrm[r0:r1, x:x + w, :3] = flip(nrm)
        m = self.msk[r0:r1, x:x + w]
        m[..., 0] = flip(metal) if isinstance(metal, np.ndarray) else metal
        m[..., 1] = flip(ao) if isinstance(ao, np.ndarray) else (1.0 if ao is None else ao)
        m[..., 2] = flip(wet) if isinstance(wet, np.ndarray) else wet
        m[..., 3] = flip(smooth) if isinstance(smooth, np.ndarray) else smooth


def tex_ripstop(w, h, col, seed, grid=10):
    """Softshell / ripstop nylon: fine weave + ripstop grid + soft mottling. Returns albedo, normal, smoothness."""
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    weave = 0.5 + 0.25 * np.sin(xx * 2.1) * np.sin(yy * 2.1)
    rip = np.maximum(np.exp(-((xx % grid) - 0.5) ** 2 / 1.2), np.exp(-((yy % grid) - 0.5) ** 2 / 1.2))
    mott = fbm(h, w, (w / 160, h / 160), 4, seed)
    hm = weave * 0.35 + rip * 0.18 + mott * 0.4
    lum = 0.84 + 0.22 * (mott - 0.5) + 0.03 * rip
    alb = np.clip(np.array(col, np.float32)[None, None, :] * lum[..., None], 0, 1)
    return alb, height_to_normal(hm, 0.8), np.clip(0.34 + 0.03 * rip - 0.1 * (mott - 0.5), 0.1, 0.6)


def tex_quilt(w, h, col, seed, rows=7):
    """Quilted vest: horizontal padded channels (V = height), front zip at u = 0.5, chest webbing; u spans 0..0.94
    of the width and wraps (the last 6% repeats the start) so the cylinder seam at the back is invisible."""
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    u = (xx / (w * 0.94)) % 1.0; v = 1.0 - yy / h
    ph = (v * rows) % 1.0
    pad = np.sin(np.clip(ph, 0, 1) * math.pi) ** 0.6              # 0 at the stitch lines, 1 mid-channel
    stitch = np.exp(-((ph - 0.0) ** 2) / 0.0008) + np.exp(-((ph - 1.0) ** 2) / 0.0008)
    zip_ = np.exp(-((u - 0.5) * w * 0.94) ** 2 / 18.0)
    web = ((np.abs(u - 0.5) > 0.03) & (np.abs(u - 0.5) < 0.16) & (v > 0.52) & (v < 0.8)).astype(np.float32)
    webrow = web * (np.sin(v * h * 0.42) > -0.2)
    weave = 0.5 + 0.2 * np.sin(xx * 2.3) * np.sin(yy * 2.3)
    mott = fbm(h, w, (w / 140, h / 140), 4, seed)
    hm = pad * 1.0 + weave * 0.08 - stitch * 0.3 + webrow * 0.25 - zip_ * 0.4
    lum = (0.75 + 0.25 * pad) * (0.9 + 0.2 * (mott - 0.5)) * (1 - 0.35 * stitch)
    alb = np.array(col, np.float32)[None, None, :] * lum[..., None]
    alb = alb * (1 - zip_[..., None] * 0.6) + zip_[..., None] * np.array([0.08, 0.08, 0.085]) * 0.6
    alb = alb * (1 - webrow[..., None] * 0.25)
    ao = 0.6 + 0.4 * pad
    sm = 0.36 + 0.12 * pad - 0.15 * webrow
    return np.clip(alb, 0, 1), height_to_normal(hm * 6.0, 1.0), ao, sm, zip_


def tex_leather(w, h, col, seed):
    mott = fbm(h, w, (w / 40, h / 40), 5, seed)
    grain = fbm(h, w, (w / 6, h / 6), 2, seed + 5)
    alb = np.array(col, np.float32)[None, None, :] * (0.85 + 0.3 * (mott - 0.5))[..., None]
    return np.clip(alb, 0, 1), height_to_normal(grain * 0.8 + mott * 0.5, 0.6), np.clip(0.42 + 0.2 * (mott - 0.5) - 0.1 * grain, 0.15, 0.7)


def tex_knit(w, h, col, seed):
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    rib = 0.5 + 0.5 * np.sin(xx * 1.4)
    loops = 0.5 + 0.5 * np.sin(yy * 1.9 + np.sin(xx * 0.7) * 1.5)
    mott = fbm(h, w, (w / 30, h / 30), 3, seed)
    hm = rib * 0.6 + loops * 0.4
    alb = np.array(col, np.float32)[None, None, :] * (0.8 + 0.25 * hm + 0.1 * (mott - 0.5))[..., None]
    return np.clip(alb, 0, 1), height_to_normal(hm, 2.0), np.full((h, w), 0.12, np.float32)


def tex_shell(w, h, col, seed):
    """Hard painted polymer (helmet, pads, torch): satin with scuffs and chipped edges showing lighter primer."""
    mott = fbm(h, w, (w / 64, h / 64), 5, seed)
    scr = np.zeros((h, w), np.float32)
    r = np.random.default_rng(seed)
    for _ in range(40):                                           # scratches: short straight streaks
        x0, y0 = r.random() * w, r.random() * h
        ang = r.random() * math.pi; L = 6 + r.random() * 40
        t = np.linspace(0, 1, int(L * 2))
        xs = (x0 + np.cos(ang) * L * t).astype(int) % w; ys = (y0 + np.sin(ang) * L * t).astype(int) % h
        scr[ys, xs] = np.maximum(scr[ys, xs], 0.15 + 0.3 * r.random())
    scuff = np.clip((fbm(h, w, (w / 24, h / 24), 4, seed + 3) - 0.66) * 3, 0, 0.6)
    wear = np.clip(scr + scuff, 0, 1)
    base = np.array(col, np.float32)[None, None, :] * (0.9 + 0.2 * (mott - 0.5))[..., None]
    alb = base * (1 - wear[..., None]) + np.array([0.11, 0.11, 0.115])[None, None, :] * wear[..., None]
    sm = np.clip(0.52 - 0.25 * wear + 0.08 * (mott - 0.5), 0.15, 0.7)
    return np.clip(alb, 0, 1), height_to_normal(mott * 0.6 - scr * 0.4, 1.0), sm


def tex_pipe(w, h, seed):
    """Pry-bar: U = along the bar (0 = grip end), V = around. Grip tape over the first 22%, chipped dark red paint
    worn to bare steel on the edges and at the striking (hook) end, some rust."""
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    u = xx / w; v = yy / h
    mott = fbm(h, w, (w / 32, h / 8), 5, seed)
    edges = (np.abs(((v * 6) % 1.0) - 0.5) > 0.42).astype(np.float32)        # hex bar edges (6 faces around)
    wear = np.clip((mott - 0.55) * 4 + edges * 0.5 + np.clip((u - 0.8) * 4, 0, 1) * 0.8, 0, 1)
    rust = np.clip((fbm(h, w, (w / 20, h / 6), 4, seed + 9) - 0.6) * 4, 0, 1) * (1 - edges)
    paint = np.array([0.24, 0.035, 0.03], np.float32)
    steel = np.array([0.5, 0.5, 0.52], np.float32)
    rustc = np.array([0.22, 0.10, 0.05], np.float32)
    alb = paint[None, None] * (1 - wear[..., None]) + steel[None, None] * wear[..., None]
    alb = alb * (1 - rust[..., None] * 0.7) + rustc[None, None] * rust[..., None] * 0.7
    metal = wear * (1 - rust)
    sm = 0.45 * (1 - wear) + 0.62 * wear - 0.3 * rust
    tape = (u < 0.22).astype(np.float32)
    wrap = 0.5 + 0.5 * np.sin((u * 46 + v * 1.0) * 2 * math.pi)
    tape_alb = np.array([0.03, 0.03, 0.032])[None, None] * (0.8 + 0.4 * wrap)[..., None]
    alb = alb * (1 - tape[..., None]) + tape_alb * tape[..., None]
    metal = metal * (1 - tape); sm = sm * (1 - tape) + 0.25 * tape
    hm = mott * 0.3 + wrap * tape * 0.6
    return np.clip(alb, 0, 1), height_to_normal(hm, 1.5), metal, np.clip(sm, 0.05, 0.8)


def recolor_texture(path, size, tint, amount=1.0, gain=1.0):
    d = BS.load_rgba(path, size)[..., :3]
    lum = d[..., 0] * 0.2126 + d[..., 1] * 0.7152 + d[..., 2] * 0.0722
    lum = np.clip(lum * gain, 0, 1)
    t = lum[..., None] * np.array(tint, np.float32)[None, None, :] * 2.0
    return d * (1 - amount) + np.clip(t, 0, 1) * amount


# ------------------------------------------------------------------------------------------------ mesh helpers
def new_obj(name, bm):
    me = bpy.data.meshes.new(name); bm.to_mesh(me); bm.free()
    o = bpy.data.objects.new(name, me); bpy.context.scene.collection.objects.link(o)
    return o


def rigid_weight(o, bone, rig):
    for vg in list(o.vertex_groups): o.vertex_groups.remove(vg)
    g = o.vertex_groups.new(name=bone)
    g.add(list(range(len(o.data.vertices))), 1.0, "REPLACE")
    o.parent = rig
    md = o.modifiers.new("Armature", "ARMATURE"); md.object = rig


def transfer_weights(o, src, rig):
    """Copy deform weights from src (nearest face, interpolated), then add the armature modifier."""
    for vg in list(o.vertex_groups): o.vertex_groups.remove(vg)
    md = o.modifiers.new("WT", "DATA_TRANSFER")
    md.object = src; md.use_vert_data = True; md.data_types_verts = {"VGROUP_WEIGHTS"}
    md.vert_mapping = "POLYINTERP_NEAREST"
    md.layers_vgroup_select_src = "ALL"; md.layers_vgroup_select_dst = "NAME"
    BS.select_only([o])
    bpy.ops.object.datalayout_transfer(modifier=md.name)
    bpy.ops.object.modifier_apply(modifier=md.name)
    bones = set(b.name for b in rig.data.bones)
    for vg in list(o.vertex_groups):
        if vg.name not in bones: o.vertex_groups.remove(vg)
    o.parent = rig
    am = o.modifiers.new("Armature", "ARMATURE"); am.object = rig


def dup_faces(src, name, keep_face):
    """New object from the faces of src for which keep_face(bm_face) is True (keeps UVs + vertex groups)."""
    o = src.copy(); o.data = src.data.copy(); o.name = name
    bpy.context.scene.collection.objects.link(o)
    o.modifiers.clear()
    bm = bmesh.new(); bm.from_mesh(o.data)
    kill = [f for f in bm.faces if not keep_face(f)]
    bmesh.ops.delete(bm, geom=kill, context="FACES")
    loose = [v for v in bm.verts if not v.link_faces]
    bmesh.ops.delete(bm, geom=loose, context="VERTS")
    bm.to_mesh(o.data); bm.free()
    return o


def inflate(o, dist, smooth_iter=0, per_vertex=None):
    bm = bmesh.new(); bm.from_mesh(o.data)
    bm.normal_update()
    for v in bm.verts:
        d = per_vertex(v) if per_vertex else dist
        v.co += v.normal * d
    if smooth_iter:
        for _ in range(smooth_iter):
            bmesh.ops.smooth_vert(bm, verts=[v for v in bm.verts if not v.is_boundary], factor=0.5,
                                  use_axis_x=True, use_axis_y=True, use_axis_z=True)
    bm.to_mesh(o.data); bm.free()


def solidify(o, thick, offset=-1.0):
    md = o.modifiers.new("Solid", "SOLIDIFY"); md.thickness = thick; md.offset = offset; md.use_rim = True
    md.use_even_offset = True
    BS.apply_modifier(o, md.name)


def bvh_of(objs):
    dg = bpy.context.evaluated_depsgraph_get()
    bm = bmesh.new()
    for o in objs:
        tmp = bmesh.new(); tmp.from_object(o, dg); tmp.transform(o.matrix_world)
        me = bpy.data.meshes.new("tmp"); tmp.to_mesh(me); tmp.free()
        bm.from_mesh(me); bpy.data.meshes.remove(me)
    t = BVHTree.FromBMesh(bm); bm.free()
    return t


def uv_rect_bbox(o, rect, pad=3):
    """Normalise the object's UVs to their bounding box and place them in the atlas rect."""
    uv = o.data.uv_layers.active.data
    a = np.empty(len(uv) * 2, np.float32); uv.foreach_get("uv", a); a = a.reshape(-1, 2)
    lo, hi = a.min(0), a.max(0); a = (a - lo) / np.maximum(hi - lo, 1e-6)
    uv.foreach_set("uv", a.ravel())
    BS.set_uv_rect(o, rect, A, pad)


def set_uvs(o, fn, rect, pad=3, wrap_u=False):
    """UVs from fn(world_co) -> (u, v) in [0,1] (faces crossing a u seam are unwrapped when wrap_u)."""
    me = o.data
    if not me.uv_layers: me.uv_layers.new(name="UVMap")
    uv = me.uv_layers.active.data
    for p in me.polygons:
        us = [fn(o.matrix_world @ me.vertices[me.loops[li].vertex_index].co) for li in p.loop_indices]
        if wrap_u:
            umax = max(u for u, _ in us)
            us = [((u + 1.0) if (umax - u) > 0.5 else u, v) for u, v in us]
        for li, (u, v) in zip(p.loop_indices, us):
            uv[li].uv = (u, v)
    x, y, w, h = rect
    a = np.empty(len(uv) * 2, np.float32); uv.foreach_get("uv", a); a = a.reshape(-1, 2)
    a[:, 0] = (x + pad + a[:, 0] * (w - 2 * pad)) / A
    a[:, 1] = (A - (y + h) + pad + np.clip(a[:, 1], 0, 1) * (h - 2 * pad)) / A
    uv.foreach_set("uv", a.ravel())


def ensure_uv(o):
    if not o.data.uv_layers: o.data.uv_layers.new(name="UVMap")


def bone_head(rig, name):
    return rig.matrix_world @ rig.data.bones[name].head_local


def tris(o):
    return sum(len(p.vertices) - 2 for p in o.data.polygons)


# ------------------------------------------------------------------------------------------------ parametric shapes
def grid_surface(name, rows, cols, point, closed_u=True, cap_top=False):
    """rows x cols grid of point(i/(rows-1), j/cols) (closed in u). cap_top: row 0 collapses to one pole vertex."""
    bm = bmesh.new()
    vs = []
    nc = cols if closed_u else cols + 1
    for i in range(rows):
        row = []
        for j in range(nc):
            row.append(bm.verts.new(point(i / (rows - 1), j / cols)))
        vs.append(row)
    for i in range(rows - 1):
        for j in range(cols):
            j2 = (j + 1) % nc if closed_u else j + 1
            bm.faces.new((vs[i][j], vs[i][j2], vs[i + 1][j2], vs[i + 1][j]))
    if cap_top:
        bmesh.ops.remove_doubles(bm, verts=vs[0], dist=1e-5)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.normal_update()
    return new_obj(name, bm)


def tube(name, path, radius_fn, sides=6, cap=True, flatten_fn=None, up=Vector((0, 1, 0))):
    """Sweep a polygon along a polyline (parallel-transport frames). radius_fn(t), flatten_fn(t) -> (sx, sy)."""
    bm = bmesh.new()
    n = len(path)
    tang = [(path[min(i + 1, n - 1)] - path[max(i - 1, 0)]).normalized() for i in range(n)]
    nrm = up - tang[0] * up.dot(tang[0]); nrm.normalize()
    rings = []
    for i in range(n):
        if i:
            q = tang[i - 1].rotation_difference(tang[i]); nrm = q @ nrm
            nrm = (nrm - tang[i] * nrm.dot(tang[i])).normalized()
        bi = tang[i].cross(nrm)
        t = i / (n - 1)
        r = radius_fn(t); sx, sy = flatten_fn(t) if flatten_fn else (1.0, 1.0)
        ring = []
        for k in range(sides):
            a = 2 * math.pi * (k + 0.5) / sides
            ring.append(bm.verts.new(path[i] + nrm * (math.cos(a) * r * sx) + bi * (math.sin(a) * r * sy)))
        rings.append(ring)
    for i in range(n - 1):
        for k in range(sides):
            k2 = (k + 1) % sides
            bm.faces.new((rings[i][k], rings[i][k2], rings[i + 1][k2], rings[i + 1][k]))
    if cap:
        bm.faces.new(list(reversed(rings[0]))); bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.normal_update()
    o = new_obj(name, bm)
    # UVs: u along the path, v around
    ensure_uv(o)
    return o, rings


def box(name, center, size, rot=Matrix.Identity(3), bevel=0.004):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = center + rot @ Vector((v.co.x * size[0], v.co.y * size[1], v.co.z * size[2]))
    if bevel:
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=bevel, segments=1, affect="EDGES", profile=0.5)
    bm.normal_update()
    return new_obj(name, bm)


# ------------------------------------------------------------------------------------------------ build
def build():
    t0 = time.time()
    hv = HUNTER
    outdir = os.path.join(EXPORT, TAG); os.makedirs(outdir, exist_ok=True)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    import addon_utils
    addon_utils.enable("bl_ext.user_default.mpfb", default_set=True)
    info = HumanService._create_default_human_info_dict()
    info["name"] = hv["id"]
    ph = dict(hv["phenotype"]); ph["race"] = {"asian": 0.6, "caucasian": 0.4, "african": 0.0}
    info["phenotype"] = ph
    info["targets"] = [{"target": t, "value": v} for t, v in hv["targets"]]
    info["rig"] = "game_engine"
    info["eyes"] = BS.mhclo_path("eyes", "low-poly")
    info["clothes"] = [BS.mhclo_path("clothes", c) for c in hv["cloth"]]
    info["skin_mhmat"] = os.path.relpath(glob.glob(os.path.join(DATA, "skins", hv["skin"], "*.mhmat"))[0],
                                         os.path.join(DATA, "skins")).replace("\\", "/")
    info["skin_material_type"] = "GAMEENGINE"
    st = HumanService.get_default_deserialization_settings(); st["subdiv_levels"] = 0
    body = HumanService.deserialize_from_dict(info, st)
    rig = body.parent; rig.name = "Armature"
    kids = [o for o in rig.children if o.type == "MESH"]
    log("created", [o.name for o in kids])

    def find(folder):
        for o in kids:
            if folder in o.name or folder in str(o.get("MPFB_GEN_asset_source", "") or ""): return o
        return None

    BS.select_only([body])
    if body.data.shape_keys: bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
    for md in list(body.modifiers):
        if md.type == "MASK": BS.apply_modifier(body, md.name)
    for vg in list(body.vertex_groups):
        if vg.name.startswith("Delete."): BS.delete_verts_in_group(body, vg.name, 0.5)
    for vg in list(body.vertex_groups):
        if vg.name.startswith(("Delete.", "helper-", "joint-")): body.vertex_groups.remove(vg)
    jacket = find("fisherman_sweater"); pants = find("cargo_pants"); boots = find("hero_boots_1")
    eyes = find("low-poly")
    for nm, o in (("jacket", jacket), ("pants", pants), ("boots", boots)):
        if o is None: raise RuntimeError("missing " + nm)
    meshes = [body, jacket, pants, boots] + ([eyes] if eyes else [])
    for m in meshes:
        if m.data.shape_keys:
            BS.select_only([m]); bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
        for md in list(m.modifiers):
            if md.type in ("SUBSURF", "MASK"): m.modifiers.remove(md)
    # the cargo trousers are a 196-quad proxy: subdivide twice (weights interpolate) before binding
    md = pants.modifiers.new("Sub", "SUBSURF"); md.levels = 2; md.render_levels = 2
    while pants.modifiers[0].name != md.name:
        BS.select_only([pants]); bpy.ops.object.modifier_move_up(modifier=md.name)
    BS.apply_modifier(pants, md.name)
    BS.tpose(rig, meshes)
    if eyes: bpy.data.objects.remove(eyes, do_unlink=True)

    # ---------------------------------------------------------------- measurements (bind pose, metres, -Y forward)
    hb = bone_head(rig, "head"); nk = bone_head(rig, "neck_01")
    ua_l = bone_head(rig, "upperarm_l"); ua_r = bone_head(rig, "upperarm_r")
    hand_l = bone_head(rig, "hand_l"); la_l = bone_head(rig, "lowerarm_l")
    pelvis = bone_head(rig, "pelvis"); calf_l = bone_head(rig, "calf_l"); calf_r = bone_head(rig, "calf_r")
    gi = body.vertex_groups["head"].index
    head_pts = [body.matrix_world @ v.co for v in body.data.vertices
                if any(g.group == gi and g.weight > 0.5 for g in v.groups)]
    z_top = max(p.z for p in head_pts)
    upper = [p for p in head_pts if p.z > z_top - 0.09]
    cx = (max(p.x for p in upper) + min(p.x for p in upper)) / 2
    half_w = (max(p.x for p in upper) - min(p.x for p in upper)) / 2
    deep = [p for p in head_pts if p.z > z_top - 0.12]
    y_front, y_back = min(p.y for p in deep), max(p.y for p in deep)
    face_front = min(p.y for p in head_pts)                     # nose tip
    z_chin = min(p.z for p in head_pts if p.y < (y_front + y_back) / 2 - 0.03)
    cy = (y_front + y_back) / 2
    rx, ry, rz = half_w + 0.03, (y_back - y_front) / 2 + 0.03, 0.15
    cz = z_top + 0.03 - rz
    log(f"head: top {z_top:.3f} width {2 * half_w:.3f} depth {y_back - y_front:.3f} chin {z_chin:.3f} nose y {face_front:.3f}")

    # ---------------------------------------------------------------- helmet shell (+ lip) and neck guard
    def rim_phi(th):           # polar angle (deg) of the rim at azimuth th (0 = front): brow, ears, nape
        return 104.0 - 27.0 * math.cos(th) - 6.0 * math.cos(2 * th)

    def shell_pt(t, s, grow=0.0):
        th = (s - 0.5) * 2 * math.pi           # s 0..1 around, 0.5 = front (-Y)
        ph = math.radians(rim_phi(th)) * t
        lip = 0.007 * max(0.0, (t - 0.9) / 0.1)
        k = 1.0 + (lip + grow) / rx
        return Vector((cx + rx * k * math.sin(ph) * math.sin(th), cy - ry * k * math.sin(ph) * math.cos(th),
                       cz + rz * (1.0 + (lip + grow) / rz) * math.cos(ph)))
    helmet = grid_surface("Helmet", 16, 48, lambda t, s: shell_pt(max(t, 1e-4), s), cap_top=True)
    solidify(helmet, 0.012, -1.0)
    set_uvs(helmet, lambda p: ((math.atan2(p.x - cx, -(p.y - cy)) / (2 * math.pi)) % 1.0, (p.z - (cz - rz)) / (2 * rz)), R_SHELL, wrap_u=True)
    # neck guard: padded flap hanging from the back rim, flaring out a little
    def guard_pt(t, s):
        th = math.radians(115 + s * 130)        # back arc
        top = shell_pt(1.0, (th / (2 * math.pi)) + 0.5, -0.004)
        out = Vector((math.sin(th), -math.cos(th), 0)) * (0.012 + 0.03 * t)
        return top + out + Vector((0, 0, -0.085 * t))
    guard = grid_surface("NeckGuard", 5, 18, guard_pt, closed_u=False)
    solidify(guard, 0.01, 0.0)
    set_uvs(guard, lambda p: ((math.atan2(p.x - cx, -(p.y - cy)) / (2 * math.pi)) % 1.0, 1 - (cz - rz * 0.3 - p.z) / 0.2), R_GUARD, wrap_u=True)

    # ---------------------------------------------------------------- visor (smoked, from the brow lip down past the chin)
    vz_top = cz + rz * math.cos(math.radians(rim_phi(0))) + 0.012
    vz_bot = z_chin - 0.018
    def visor_pt(t, s):
        sc = (s - 0.5) * 2                                   # -1 .. 1 across
        span = 96 - 14 * t                                   # narrower toward the chin
        th = math.radians(span * sc)
        zb = vz_bot + 0.055 * sc * sc                        # lower edge curves up at the sides
        z = vz_top + (zb - vz_top) * t
        bulge = 1.0 + 0.10 * math.sin(math.pi * min(1.0, t * 1.15)) - 0.16 * t ** 3
        ax = (rx + 0.016) * (1.0 - 0.10 * t * t)
        ay = max(ry + 0.018, cy - face_front + 0.026) * bulge
        return Vector((cx + ax * math.sin(th), cy - ay * math.cos(th), z))
    visor = grid_surface("Visor", 12, 28, visor_pt, closed_u=False)
    solidify(visor, 0.005, 0.0)
    set_uvs(visor, lambda p: (0.5, 0.5), (1600, 1300, 8, 8))     # flat colour (own material)
    # hinge bosses on both sides
    hinges = []
    for sx in (-1, 1):
        th = math.radians(90 * sx)
        hp = Vector((cx + (rx + 0.016) * sx, cy, vz_top - 0.015))
        o, _ = tube(f"Hinge{sx}", [hp - Vector((sx * 0.006, 0, 0)), hp + Vector((sx * 0.012, 0, 0))], lambda t: 0.017, sides=10,
                    up=Vector((0, 0, 1)))
        set_uvs(o, lambda p: (0.3, 0.3), R_SHELL); hinges.append(o)

    # ---------------------------------------------------------------- torch on the left side (+X = character's left)
    tz = cz + 0.015
    tx = cx + rx * 0.93 + 0.024
    ty0 = cy - ry * 0.25
    t_back, t_front = Vector((tx, ty0 + 0.03, tz)), Vector((tx, ty0 - 0.085, tz))
    torch, _ = tube("Torch", [t_back, t_back.lerp(t_front, 0.6), t_back.lerp(t_front, 0.62), t_front],
                    lambda t: 0.015 if t < 0.5 else 0.021, sides=12, up=Vector((0, 0, 1)))
    set_uvs(torch, lambda p: ((p.y - t_front.y) / 0.13, 0.5 + (p.z - tz) * 8), R_SHELL)
    bracket = box("TorchBracket", Vector((tx - 0.017, ty0 - 0.02, tz)), (0.014, 0.05, 0.022), bevel=0.002)
    set_uvs(bracket, lambda p: (0.2, 0.2), R_SHELL)
    lens_c = t_front + Vector((0, -0.0015, 0))
    lens, _ = tube("Lens", [lens_c + Vector((0, 0.002, 0)), lens_c], lambda t: 0.0175, sides=12, up=Vector((0, 0, 1)))
    set_uvs(lens, lambda p: (0.5, 0.5), (1600, 1300, 8, 8))
    torch_pos = lens_c + Vector((0, -0.012, 0))
    torch_dir = Vector((0, -math.cos(math.radians(9)), -math.sin(math.radians(9))))

    # ---------------------------------------------------------------- jacket shell: keep the sweater mesh (re-textured)
    # ---------------------------------------------------------------- vest: torso band of the jacket, inflated
    x_arm = abs(ua_l.x) - 0.035
    z_hem = pelvis.z + 0.05
    z_neck = nk.z - 0.045     # below the sweater's roll neck: its folded faces inflated into a spike at the collar
    jw = jacket.matrix_world
    vest = dup_faces(jacket, "Vest", lambda f: abs((jw @ f.calc_center_median()).x) < x_arm + 0.02
                     and z_hem - 0.02 < (jw @ f.calc_center_median()).z < z_neck + 0.02)
    bm = bmesh.new(); bm.from_mesh(vest.data)
    for co, no in ((Vector((x_arm, 0, 0)), Vector((1, 0, 0))), (Vector((-x_arm, 0, 0)), Vector((-1, 0, 0))),
                   (Vector((0, 0, z_hem)), Vector((0, 0, -1))), (Vector((0, 0, z_neck)), Vector((0, 0, 1)))):
        geom = list(bm.verts) + list(bm.edges) + list(bm.faces)
        bmesh.ops.bisect_plane(bm, geom=geom, plane_co=co, plane_no=no, clear_outer=True)
    # near-horizontal faces in the top band (collar folds, shoulder seams turned up) inflate sideways: drop them
    bm.normal_update()
    top = [f for f in bm.faces if f.calc_center_median().z > z_neck - 0.06 and abs(f.normal.z) > 0.75]
    bmesh.ops.delete(bm, geom=top, context="FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    bm.to_mesh(vest.data); bm.free()
    inflate(vest, 0.016, smooth_iter=4)
    solidify(vest, 0.012, -1.0)
    set_uvs(vest, lambda p: ((math.atan2(p.x, -p.y) / (2 * math.pi) + 0.5) % 1.0 * 0.94, (p.z - z_hem) / max(0.05, z_neck - z_hem)),
            R_VEST, wrap_u=True)

    # ---------------------------------------------------------------- pads: shoulders, elbows (jacket), knees (pants)
    pads = []
    def surface_hit(objs, origin, direction):
        t = bvh_of(objs)
        hit = t.ray_cast(origin, direction.normalized(), 1.0)
        return hit[0]
    def cap_shell(name, src, joint, axis, r_ax, r1, r2, max_deg, gap, second):
        """Ellipsoid cap (polar angle 0..max_deg around `axis`) whose apex sits `gap` above the garment surface
        hit by a ray from outside toward the joint. second: direction of the r1 radius."""
        axis = axis.normalized()
        p = surface_hit([src], joint + axis * 0.35, -axis)
        if p is None: return None
        apex = p + axis * gap
        c = apex - axis * r_ax
        e1 = (second - axis * second.dot(axis)).normalized(); e2 = axis.cross(e1)
        def pt(t, s):
            ph = math.radians(max_deg) * max(t, 1e-4); th = 2 * math.pi * s
            lip = 0.004 * max(0.0, (t - 0.85) / 0.15)
            return c + axis * (r_ax * math.cos(ph)) + e1 * ((r1 + lip) * math.sin(ph) * math.cos(th)) + e2 * ((r2 + lip) * math.sin(ph) * math.sin(th))
        o = grid_surface(name, 7, 20, pt, cap_top=True)
        solidify(o, 0.009, -1.0)
        set_uvs(o, lambda q: (0.5 + (q - c).dot(e1) / (3 * r1), 0.5 + (q - c).dot(e2) / (3 * r2)), R_SHELL)
        return o
    X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))
    for side, sx, ua, la in (("l", 1, ua_l, la_l), ("r", -1, ua_r, bone_head(rig, "lowerarm_r"))):
        ax = (Z + X * sx * 0.55).normalized()
        p = cap_shell("Shoulder_" + side, jacket, ua + X * sx * 0.03, ax, 0.06, 0.12, 0.11, 80, 0.018, X * sx)
        if p: pads.append(p)
        p = cap_shell("Elbow_" + side, jacket, la, Y, 0.03, 0.05, 0.045, 68, 0.008, X)
        if p: pads.append(p)
    for side, cf in (("l", calf_l), ("r", calf_r)):
        p = cap_shell("Knee_" + side, pants, cf + Z * 0.01, (-Y + Z * 0.1), 0.04, 0.085, 0.06, 70, 0.01, Z)
        if p: pads.append(p)

    # ---------------------------------------------------------------- gloves (gauntlets) and balaclava from the body skin
    bw = body.matrix_world
    hand_groups = {body.vertex_groups[n].index for n in body.vertex_groups.keys()
                   if n.startswith(("hand_", "thumb_", "index_", "middle_", "ring_", "pinky_"))}
    wrist_x = abs(hand_l.x)
    def is_glove(f):
        c = bw @ f.calc_center_median()
        if abs(c.x) > wrist_x - 0.075: return True
        return False
    gloves = dup_faces(body, "Gloves", is_glove)
    outer = bvh_of([jacket])
    def glove_off(v):
        co = v.co
        if abs(co.x) > wrist_x - 0.01: return 0.0028
        hit = outer.ray_cast(co + v.normal * 0.001, v.normal, 0.05)
        return min(0.02, max(0.0035, (hit[3] + 0.005) if hit[0] is not None else 0.004))
    inflate(gloves, 0.0, smooth_iter=0, per_vertex=glove_off)
    uv_rect_bbox(gloves, R_GLOVE)
    neck_groups = {body.vertex_groups[n].index for n in ("head", "neck_01") if n in body.vertex_groups}
    def is_bala(f):
        c = bw @ f.calc_center_median()
        return c.z > nk.z - 0.06 and abs(c.x) < 0.16
    bala = dup_faces(body, "Balaclava", is_bala)
    outer = bvh_of([jacket])
    def bala_off(v):
        hit = outer.ray_cast(v.co + v.normal * 0.001, v.normal, 0.04)
        # clamped: a ray grazing the collar can hit it several cm out and pull single vertices into spikes
        return min(0.011, max(0.003, (hit[3] + 0.004) if hit[0] is not None and v.co.z < nk.z + 0.03 else 0.003))
    inflate(bala, 0.0, smooth_iter=2, per_vertex=bala_off)
    uv_rect_bbox(bala, R_KNIT)

    # ---------------------------------------------------------------- belt + pouches
    pw = pants.matrix_world
    pv = [pw @ v.co for v in pants.data.vertices]
    z_belt = max(p.z for p in pv if abs(p.x) < 0.2) - 0.035
    ring = [p for p in pv if abs(p.z - z_belt) < 0.02]
    bcx = sum(p.x for p in ring) / len(ring); bcy = sum(p.y for p in ring) / len(ring)
    brx = max(abs(p.x - bcx) for p in ring) + 0.012; bry = max(abs(p.y - bcy) for p in ring) + 0.012
    belt = grid_surface("Belt", 2, 40, lambda t, s: Vector((bcx + brx * math.sin(s * 2 * math.pi), bcy - bry * math.cos(s * 2 * math.pi),
                                                           z_belt + 0.022 - 0.044 * t)))
    solidify(belt, 0.006, -1.0)
    set_uvs(belt, lambda p: ((math.atan2(p.x - bcx, -(p.y - bcy)) / (2 * math.pi)) % 1.0 * 0.5, 0.15 + (p.z - z_belt + 0.03) * 4), R_WEB, wrap_u=True)
    pouches = []
    for k, ang in enumerate((-125, 125, 180, -60)):
        a = math.radians(ang)
        c = Vector((bcx + (brx + 0.028) * math.sin(a), bcy - (bry + 0.028) * math.cos(a), z_belt - 0.032))
        rot = Matrix.Rotation(-a, 3, "Z")
        o = box(f"Pouch{k}", c, (0.11 if k == 2 else 0.075, 0.05, 0.1), rot, bevel=0.008)
        set_uvs(o, lambda p: (0.55 + (p.x % 0.1) * 2, 0.4 + (p.z % 0.1) * 3), R_WEB)
        pouches.append(o)

    # ---------------------------------------------------------------- weights
    rigid = [helmet, visor, torch, bracket, lens] + hinges
    for o in rigid: rigid_weight(o, "head", rig)
    rigid_weight(guard, "head", rig)
    gi2 = guard.vertex_groups.new(name="neck_01"); gg = guard.vertex_groups["head"]
    for v in guard.data.vertices:
        w = min(1.0, max(0.0, (cz - rz * 0.35 - (guard.matrix_world @ v.co).z) / 0.09))
        gi2.add([v.index], 0.6 * w, "REPLACE"); gg.add([v.index], 1.0 - 0.6 * w, "REPLACE")
    transfer_weights(vest, jacket, rig)
    for p in pads: transfer_weights(p, jacket if not p.name.startswith("Knee") else pants, rig)
    for o in [belt] + pouches: rigid_weight(o, "pelvis", rig)
    for o in (gloves, bala):     # duplicated from the body: weights are already there
        o.parent = rig
        if not any(m.type == "ARMATURE" for m in o.modifiers):
            am = o.modifiers.new("Armature", "ARMATURE"); am.object = rig

    # ---------------------------------------------------------------- cull hidden layers
    bw_ = boots.matrix_world
    boot_top = max((bw_ @ v.co).z for v in boots.data.vertices if abs((bw_ @ v.co).x) < 0.3)
    bm = bmesh.new(); bm.from_mesh(pants.data)
    kill = [f for f in bm.faces if (pants.matrix_world @ f.calc_center_median()).z < boot_top - 0.035]
    bmesh.ops.delete(bm, geom=kill, context="FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    bm.to_mesh(pants.data); bm.free()
    log(f"trousers tucked into the boots below {boot_top - 0.035:.3f} m ({len(kill)} faces)")
    n1 = BS.occlusion_cull(bala, [helmet, visor, guard], 0.07)
    n2 = BS.occlusion_cull(jacket, [vest] + [p for p in pads if not p.name.startswith("Knee")], 0.06, shrink=0.004)
    n3 = BS.occlusion_cull(pants, [boots] + [p for p in pads if p.name.startswith("Knee")], 0.06, shrink=0.003)
    n4 = BS.occlusion_cull(jacket, [gloves], 0.05, shrink=0.003)
    log("culled faces: balaclava", n1, "jacket", n2 + n4, "pants", n3)
    bpy.data.objects.remove(body, do_unlink=True)

    # ---------------------------------------------------------------- textures
    at = Atlas()
    jt = BS.mhclo_material("clothes", "toigo_fisherman_sweater")
    alb, nrm, sm = tex_ripstop(1024, 1024, (0.085, 0.088, 0.092), 11)
    at.put(R_JACKET, alb, nrm, 0.0, 1.0, 0.35, sm)
    pt = BS.mhclo_material("clothes", "cortu_cargo_pants")
    p_alb = recolor_texture(pt["diffuseTexture"], (1024, 1024), (0.115, 0.118, 0.10), 1.0, 1.4)[::-1]
    p_nrm = BS.load_rgba(pt["normalmapTexture"], (1024, 1024))[..., :3][::-1] if "normalmapTexture" in pt else None
    lum = p_alb.mean(-1)
    at.put(R_PANTS, p_alb, p_nrm, 0.0, 1.0, 0.9, np.clip(0.22 + (lum - lum.mean()) * 0.5, 0.1, 0.4))
    bt = BS.mhclo_material("clothes", "culturalibre_hero_boots_1")
    b_alb = recolor_texture(bt["diffuseTexture"], (512, 512), (0.05, 0.046, 0.042), 1.0, 1.0)[::-1]
    _, b_n, b_sm = tex_leather(512, 512, (0.05, 0.046, 0.042), 21)
    at.put(R_BOOTS, b_alb, b_n, 0.0, 1.0, 0.35, b_sm * 1.1)
    q_alb, q_n, q_ao, q_sm, q_zip = tex_quilt(1024, 512, (0.075, 0.08, 0.072), 31)
    at.put(R_VEST, q_alb, q_n, q_zip * 0.8, q_ao, 0.3, q_sm)
    g_alb, g_n, g_sm = tex_leather(256, 256, (0.04, 0.038, 0.037), 41)
    at.put(R_GLOVE, g_alb, g_n, 0.0, 1.0, 0.4, g_sm)
    k_alb, k_n, k_sm = tex_knit(256, 256, (0.045, 0.045, 0.048), 51)
    at.put(R_KNIT, k_alb, k_n, 0.0, 1.0, 0.85, k_sm)
    s_alb, s_n, s_sm = tex_shell(512, 256, (0.055, 0.06, 0.068), 61)
    at.put(R_SHELL, s_alb, s_n, 0.0, 1.0, 0.05, s_sm)
    w_alb, w_n, w_sm = tex_ripstop(512, 256, (0.06, 0.062, 0.058), 71, grid=6)
    at.put(R_WEB, w_alb, w_n, 0.0, 0.85, 0.6, w_sm * 0.6)
    gd_alb, gd_n, gd_ao, gd_sm, _ = tex_quilt(512, 256, (0.05, 0.052, 0.055), 81, rows=4)
    at.put(R_GUARD, gd_alb, gd_n, 0.0, gd_ao, 0.4, gd_sm)
    pi_alb, pi_n, pi_m, pi_sm = tex_pipe(1024, 256, 91)
    at.put(R_PIPE, pi_alb, pi_n, pi_m, 1.0, 0.1, pi_sm)
    paths = {k: os.path.join(outdir, f"hunter_Cloth_{k}.png") for k in ("Albedo", "Normal", "Mask")}
    # albedo levels: the procedural / recoloured parts came out at 1-7 % sRGB (0.1-0.6 % reflectance: pure black under
    # the alley lights). Lift each part's mean to a believable dark-kit value (black fabric ~0.18-0.22 sRGB), detail kept.
    for rect, target in ((R_JACKET, 0.21), (R_PANTS, 0.17), (R_BOOTS, 0.13), (R_VEST, 0.19), (R_GLOVE, 0.12),
                         (R_KNIT, 0.15), (R_SHELL, 0.17), (R_WEB, 0.15), (R_GUARD, 0.15)):
        x, y, w, h = rect
        reg = at.alb[A - (y + h):A - y, x:x + w, :3]
        lm = reg[..., 0] * 0.2126 + reg[..., 1] * 0.7152 + reg[..., 2] * 0.0722
        lum = float(lm[lm > 0.0005].mean()) if np.any(lm > 0.0005) else 1.0   # painted texels only (rects are part-empty)
        k = min(8.0, max(1.0, target / max(lum, 1e-3)))
        at.alb[A - (y + h):A - y, x:x + w, :3] = np.clip(reg * k, 0, 1)
        log(f"albedo level {rect}: mean {lum:.3f} x{k:.2f}")
    BS.save_rgba(at.alb, paths["Albedo"]); BS.save_rgba(at.nrm, paths["Normal"], srgb=False); BS.save_rgba(at.msk, paths["Mask"], srgb=False)

    # clothes keep their own UV layouts, moved into their atlas rects
    BS.set_uv_rect(jacket, R_JACKET, A); BS.set_uv_rect(pants, R_PANTS, A); BS.set_uv_rect(boots, R_BOOTS, A)

    m_cloth = BS.make_material("hunter_Cloth", paths["Albedo"], paths["Normal"], paths["Mask"])
    m_visor = bpy.data.materials.new("hunter_Visor"); m_visor.use_nodes = True
    bs = m_visor.node_tree.nodes["Principled BSDF"]; bs.inputs["Base Color"].default_value = (0.01, 0.011, 0.013, 1); bs.inputs["Roughness"].default_value = 0.05
    m_lens = bpy.data.materials.new("hunter_Lens"); m_lens.use_nodes = True
    bs = m_lens.node_tree.nodes["Principled BSDF"]; bs.inputs["Base Color"].default_value = (1, 0.95, 0.85, 1)
    bs.inputs["Emission Color"].default_value = (1, 0.95, 0.85, 1); bs.inputs["Emission Strength"].default_value = 8.0

    parts = [jacket, pants, boots, vest, gloves, bala, helmet, guard, torch, bracket, belt] + pads + pouches + hinges
    for o in parts:
        o.data.materials.clear(); o.data.materials.append(m_cloth)
    visor.data.materials.clear(); visor.data.materials.append(m_visor)
    lens.data.materials.clear(); lens.data.materials.append(m_lens)

    # ---------------------------------------------------------------- budget, join
    for o, cap in ((gloves, 3600), (bala, 2600), (boots, 2400), (pants, 5200)):
        t = tris(o)
        if t > cap:
            md = o.modifiers.new("Dec", "DECIMATE"); md.ratio = cap / t; md.use_collapse_triangulate = True
            while o.modifiers[0].name != md.name:
                BS.select_only([o]); bpy.ops.object.modifier_move_up(modifier=md.name)
            BS.apply_modifier(o, md.name)
    allp = parts + [visor, lens]
    for o in allp:
        BS.select_only([o]); bpy.ops.object.shade_smooth()
        for m in list(o.modifiers):
            if m.type != "ARMATURE": o.modifiers.remove(m)
    for o in (helmet, visor, torch, bracket, belt, lens) + tuple(pouches) + tuple(hinges):
        BS.select_only([o])
        try: bpy.ops.object.shade_smooth_by_angle(angle=math.radians(40))
        except Exception: pass
    report = {o.name: tris(o) for o in allp}
    BS.select_only(allp, jacket); bpy.ops.object.join()
    body_obj = jacket; body_obj.name = "Body"; body_obj.data.name = "hunter_Body"
    bones = set(b.name for b in rig.data.bones)
    for vg in list(body_obj.vertex_groups):
        if vg.name not in bones: body_obj.vertex_groups.remove(vg)
    # 4 influences max, normalised (Unity skins with 4)
    BS.select_only([body_obj])
    bpy.ops.object.vertex_group_limit_total(group_select_mode="ALL", limit=4)
    bpy.ops.object.vertex_group_normalize_all(group_select_mode="ALL", lock_active=False)

    # LOD1 (remote / > ~6 m): the joined body collapsed to ~38 %, same single cloth material + visor + lens
    lod1 = body_obj.copy(); lod1.data = body_obj.data.copy(); lod1.name = "Body_LOD1"; lod1.data.name = "hunter_Body_LOD1"
    for c in body_obj.users_collection: c.objects.link(lod1)
    md = lod1.modifiers.new("Dec", "DECIMATE"); md.ratio = 0.38; md.use_collapse_triangulate = True
    while lod1.modifiers[0].name != md.name:
        BS.select_only([lod1]); bpy.ops.object.modifier_move_up(modifier=md.name)
    BS.apply_modifier(lod1, md.name)

    # ---------------------------------------------------------------- pry-bar (own object, origin = grip centre)
    L, grip_from_end = 0.92, 0.13
    pts = [Vector((0, 0, -grip_from_end + L * i / 20)) for i in range(0, 21)]
    top = pts[-1]
    rr = 0.055
    for k in range(1, 13):                       # gooseneck: bends over toward +Y
        a = math.radians(160 * k / 12)
        pts.append(top + Vector((0, rr - rr * math.cos(a), rr * math.sin(a))))
    n = len(pts)
    def rad(t):
        i = t * (n - 1)
        if i < 2: return 0.0115 * (0.55 + 0.45 * i / 2)          # chisel end tapers
        if i > n - 4: return 0.0115 * max(0.45, 1 - (i - (n - 4)) * 0.18)
        return 0.0115
    def flat(t):
        i = t * (n - 1)
        if i < 2: return (1.0, 0.45 + 0.55 * i / 2)
        if i > n - 4: return (1.25, max(0.35, 1 - (i - (n - 4)) * 0.2))
        return (1.0, 1.0)
    pipe, _ = tube("Pipe", pts, rad, sides=6, flatten_fn=flat, up=Vector((1, 0, 0)))
    tot_len = sum((pts[i + 1] - pts[i]).length for i in range(n - 1))
    cum = [0.0]
    for i in range(n - 1): cum.append(cum[-1] + (pts[i + 1] - pts[i]).length)
    me = pipe.data; uvl = me.uv_layers.active.data
    # u along the bar (ring index), v around
    sides = 6
    for p in me.polygons:
        ks = [me.loops[li].vertex_index % sides for li in p.loop_indices]
        wrap = (0 in ks) and (sides - 1 in ks) and len(p.loop_indices) == 4
        for li in p.loop_indices:
            vi = me.loops[li].vertex_index
            ring_i, k = divmod(vi, sides)
            ring_i = min(ring_i, n - 1)
            uvl[li].uv = (cum[ring_i] / tot_len, (sides if (wrap and k == 0) else k) / sides)
    BS.set_uv_rect(pipe, R_PIPE, A, pad=2)
    pipe.data.materials.clear(); pipe.data.materials.append(m_cloth)
    BS.select_only([pipe]); bpy.ops.object.shade_smooth()
    try: bpy.ops.object.shade_smooth_by_angle(angle=math.radians(50))
    except Exception: pass
    for o in list(bpy.data.objects):
        if o.type == "MESH" and o not in (body_obj, pipe, lod1): bpy.data.objects.remove(o, do_unlink=True)

    # ---------------------------------------------------------------- sole drop
    # pass 2: in Unity the idle pose left his boot soles 2.6 cm above the floor (survivors 1.1 cm; the thick soles sit
    # below the foot bones further than Humanoid's foot-height estimate assumes). Lower all meshes (and the torch) 1.5 cm
    # relative to the skeleton - invisible at the joints, plants the boots.
    SOLE_DROP = 0.015
    for o in (body_obj, lod1, pipe):
        mw = o.matrix_world; inv = mw.inverted()
        for v in o.data.vertices:
            v.co = inv @ ((mw @ v.co) - Vector((0, 0, SOLE_DROP)))
        o.data.update()
    torch_pos = Vector(torch_pos) - Vector((0, 0, SOLE_DROP))
    log("sole drop", SOLE_DROP)

    # ---------------------------------------------------------------- facts + export
    top_z = max((body_obj.matrix_world @ v.co).z for v in body_obj.data.vertices)
    facts = dict(id="hunter", height=round(top_z, 3), head_bone_z=round(hb.z, 3),
                 tris={"Body": tris(body_obj), "Pipe": tris(pipe), "Body_LOD1": tris(lod1)}, total_tris=tris(body_obj) + tris(pipe),
                 lod1_tris=tris(lod1) + tris(pipe),
                 parts=report, torch_pos=[round(c, 4) for c in torch_pos], torch_dir=[round(c, 4) for c in torch_dir],
                 pipe=dict(length=round(L, 3), grip_from_end=grip_from_end, hook_radius=rr),
                 materials=["hunter_Cloth", "hunter_Visor", "hunter_Lens"])
    json.dump(facts, open(os.path.join(EXPORT, TAG + ".json"), "w", encoding="utf-8"), indent=1)
    log("facts", {k: v for k, v in facts.items() if k != "parts"})
    log("parts", report)
    BS.select_only([rig, body_obj, lod1, pipe], rig)
    bpy.ops.export_scene.fbx(filepath=os.path.join(EXPORT, TAG + ".fbx"), use_selection=True,
                             object_types={"ARMATURE", "MESH"}, apply_unit_scale=True, apply_scale_options="FBX_SCALE_ALL",
                             axis_forward="-Z", axis_up="Y", add_leaf_bones=False, use_armature_deform_only=True,
                             bake_anim=False, mesh_smooth_type="OFF", use_tspace=True, use_mesh_modifiers=False,
                             path_mode="STRIP", embed_textures=False, use_custom_props=False)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(outdir, TAG + ".blend"), compress=True)
    log("exported in", round(time.time() - t0, 1), "s")
    if not BS.arg("--no-render"):
        # preview: pipe in the right hand (roughly), then the shared preview renderer
        hr = rig.matrix_world @ rig.data.bones["hand_r"].head_local
        pipe.location = hr + Vector((-0.08, -0.03, -0.02)); pipe.rotation_euler = (math.radians(90), 0, 0)
        lod1.hide_render = True; lod1.hide_set(True)     # LOD1 overlaps LOD0 (z-fighting shards in the preview)
        BS.render_preview(HUNTER, rig, [body_obj, pipe], TAG)
    return facts


if __name__ == "__main__":
    build()
