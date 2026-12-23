"""Procedural survivor accessories (character owner): Kaito's courier messenger bag, Ren's glasses, Mio's canvas tote,
Saki's hospital ID badge on a lanyard. Used by build_survivors.py after the T-pose bind (metres, -Y forward, +X = the
character's left, Z up). Original work (CC0).

Every accessory is a small low-poly mesh:
  * placed against the body using the body + clothes surface (BVH) so straps lie on the jacket, not in it,
  * skinned by copying the bone weights of the nearest garment / skin triangle (straps bend with the torso), or rigidly
    to one bone (glasses -> head),
  * UV-mapped into a sub-rect of an atlas region the caller reserves (cloth atlas "acc_rect" or the face atlas),
    painted here with numpy (albedo, tangent-space normal, mask R metal / G AO / B wet absorption / A smoothness).
Returns (object, target) where target is "body" (cloth material) or "head" (face material, hidden in first person).
"""
import bpy, bmesh, math, random
import numpy as np
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree


# ----------------------------------------------------------------------------------------------------- mesh helpers
def _bvh(objs):
    bm = bmesh.new()
    dg = bpy.context.evaluated_depsgraph_get()
    for o in objs:
        tmp = bmesh.new(); tmp.from_object(o, dg); tmp.transform(o.matrix_world)
        me = bpy.data.meshes.new("tmp_bvh"); tmp.to_mesh(me); tmp.free()
        bm.from_mesh(me); bpy.data.meshes.remove(me)
    bmesh.ops.triangulate(bm, faces=bm.faces)
    t = BVHTree.FromBMesh(bm); bm.free()
    return t


class Surface:
    """Nearest-surface queries + bone-weight lookup over several skinned meshes (body skin + garments)."""
    def __init__(self, objs, rig):
        self.objs = objs
        self.bones = set(b.name for b in rig.data.bones)
        self.items = []
        for o in objs:
            me = o.data; mw = o.matrix_world
            bm = bmesh.new(); bm.from_mesh(me); bm.transform(mw)
            bmesh.ops.triangulate(bm, faces=bm.faces)
            bm.verts.ensure_lookup_table(); bm.faces.ensure_lookup_table()
            tris = [[v.index for v in f.verts] for f in bm.faces]
            co = [v.co.copy() for v in bm.verts]
            tree = BVHTree.FromBMesh(bm); bm.free()
            names = {g.index: g.name for g in o.vertex_groups if g.name in self.bones}
            w = []
            for v in me.vertices:
                w.append({names[g.group]: g.weight for g in v.groups if g.group in names and g.weight > 1e-4})
            self.items.append((tree, tris, co, w))

    def nearest(self, p):
        best = None
        for k, (tree, tris, co, w) in enumerate(self.items):
            loc, nrm, fi, d = tree.find_nearest(p)
            if loc is not None and (best is None or d < best[3]):
                best = (loc, nrm, (k, fi), d)
        return best

    def weights(self, p):
        b = self.nearest(p)
        if b is None: return {}
        k, fi = b[2]
        tree, tris, co, w = self.items[k]
        acc = {}
        ids = tris[fi]
        ds = [max(1e-5, (co[i] - p).length) for i in ids]
        tot = sum(1.0 / d for d in ds)
        for i, d in zip(ids, ds):
            for g, x in w[i].items():
                acc[g] = acc.get(g, 0.0) + x * (1.0 / d) / tot
        top = sorted(acc.items(), key=lambda kv: -kv[1])[:4]
        s = sum(x for _, x in top) or 1.0
        return {g: x / s for g, x in top}


def _new_obj(name, verts, faces, uvs, rig):
    me = bpy.data.meshes.new(name)
    me.from_pydata([tuple(v) for v in verts], [], faces)
    me.update()
    uvl = me.uv_layers.new(name="UVMap")
    for poly in me.polygons:
        for li, vi in zip(poly.loop_indices, poly.vertices):
            uvl.data[li].uv = uvs[vi]
    for p in me.polygons: p.use_smooth = True
    o = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(o)
    o.parent = rig
    return o


def _skin(o, rig, weights_fn):
    for vi, v in enumerate(o.data.vertices):
        for g, x in weights_fn(vi, o.matrix_world @ v.co).items():
            vg = o.vertex_groups.get(g) or o.vertex_groups.new(name=g)
            vg.add([vi], x, "REPLACE")
    md = o.modifiers.new("Armature", "ARMATURE"); md.object = rig


def _ribbon(path, normals, width, thick, uv_rect, segs_u=None):
    """A flat strap along `path` (list of Vector) lying on surfaces with `normals`: 4 verts per station (box section).
    UV: u across the width, v along the length, inside uv_rect (u0, v0, u1, v1) of the atlas (0..1)."""
    verts, faces, uvs = [], [], []
    n = len(path)
    L = [0.0]
    for i in range(1, n): L.append(L[-1] + (path[i] - path[i - 1]).length)
    u0, v0, u1, v1 = uv_rect
    for i, (p, nn) in enumerate(zip(path, normals)):
        t = (path[min(i + 1, n - 1)] - path[max(i - 1, 0)]).normalized()
        side = nn.cross(t).normalized() * (width * 0.5)
        base = len(verts)
        for a, b in ((-1, 0), (1, 0), (1, 1), (-1, 1)):   # bottom-left, bottom-right, top-right, top-left (top = outward)
            verts.append(p + side * a + nn * (thick * b))
            uu = u0 + (u1 - u0) * (0.0 if a < 0 else 1.0)
            vv = v0 + (v1 - v0) * (L[i] / max(L[-1], 1e-4))
            uvs.append((uu, vv))
        if i:
            q = base - 4
            faces += [(q + 3, q + 2, base + 2, base + 3),   # top (outward)
                      (q + 1, q + 0, base + 0, base + 1),   # bottom (against the body)
                      (q + 2, q + 1, base + 1, base + 2),   # side
                      (q + 0, q + 3, base + 3, base + 0)]   # side
    return verts, faces, uvs


def _box(c, sx, sy, sz, uv_rect, bevel=0.0):
    """Axis-aligned box (centre c, half sizes) with all faces mapped into uv_rect (front/back get the full rect)."""
    verts, faces, uvs = [], [], []
    u0, v0, u1, v1 = uv_rect
    for (axis, sgn) in ((1, -1), (1, 1), (0, -1), (0, 1), (2, 1), (2, -1)):
        base = len(verts)
        a1, a2 = [i for i in range(3) if i != axis]
        hs = (sx, sy, sz)
        for (s1, s2) in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
            p = [0, 0, 0]
            p[axis] = sgn * hs[axis]; p[a1] = s1 * hs[a1]; p[a2] = s2 * hs[a2]
            verts.append(Vector(c) + Vector(p))
            uvs.append((u0 + (u1 - u0) * (s1 * 0.5 + 0.5), v0 + (v1 - v0) * (s2 * 0.5 + 0.5)))
        f = (base, base + 1, base + 2, base + 3)
        # outward winding
        nrm = (verts[f[1]] - verts[f[0]]).cross(verts[f[2]] - verts[f[0]])
        out = Vector([0, 0, 0]); out[axis] = sgn
        faces.append(f if nrm.dot(out) > 0 else tuple(reversed(f)))
    return verts, faces, uvs


def _merge(parts):
    V, F, U = [], [], []
    for v, f, u in parts:
        o = len(V)
        V += v; U += u; F += [tuple(i + o for i in ff) for ff in f]
    return V, F, U


def _surface_path(surf, pts, offset, samples=26):
    """Densify a polyline of control points and project it onto the surface, `offset` m outward."""
    dense = []
    for i in range(len(pts) - 1):
        a, b = Vector(pts[i]), Vector(pts[i + 1])
        k = max(2, int((b - a).length / 0.03))
        for j in range(k): dense.append(a.lerp(b, j / k))
    dense.append(Vector(pts[-1]))
    path, nrms = [], []
    for p in dense:
        b = surf.nearest(p)
        if b is None: path.append(p); nrms.append(Vector((0, -1, 0))); continue
        loc, nrm = b[0], b[1].normalized()
        if nrm.dot(p - loc) < 0 and (p - loc).length > 0.002: nrm = (p - loc).normalized()
        path.append(loc + nrm * offset); nrms.append(nrm)
    # smooth (straps don't follow every fold)
    for _ in range(3):
        path = [path[0]] + [(path[i - 1] + path[i] * 2 + path[i + 1]) / 4 for i in range(1, len(path) - 1)] + [path[-1]]
        nrms = [nrms[0]] + [(nrms[i - 1] + nrms[i] * 2 + nrms[i + 1]).normalized() for i in range(1, len(nrms) - 1)] + [nrms[-1]]
    # smoothing cuts into convex areas (chest, shoulder): push every point back out to at least `offset` above the
    # nearest surface (twice: the first push can land near another fold)
    for _ in range(2):
        for i, p in enumerate(path):
            b = surf.nearest(p)
            if b is None: continue
            loc, nrm = b[0], b[1].normalized()
            out = (p - loc)
            if out.dot(nrm) < offset:
                path[i] = loc + nrm * offset
    return path, nrms


# ----------------------------------------------------------------------------------------------------- painting
class Painter:
    """Paints into numpy atlas arrays (rows bottom-up like Blender images) inside a pixel rect (x, y, w, h, top-left)."""
    def __init__(self, alb, nrm, msk, atlas, rect):
        self.alb, self.nrm, self.msk, self.A = alb, nrm, msk, atlas
        self.rect = rect

    def sub(self, fx0, fy0, fx1, fy1):
        """Sub-rect in fractions of the accessory rect -> (uv rect for meshes, pixel slices for painting)."""
        x, y, w, h = self.rect
        px0, px1 = x + int(fx0 * w), x + int(fx1 * w)
        py0, py1 = y + int(fy0 * h), y + int(fy1 * h)   # top-left pixel coords
        A = self.A
        uv = ((px0 + 2) / A, (A - py1 + 2) / A, (px1 - 2) / A, (A - py0 - 2) / A)
        rows = slice(A - py1, A - py0); cols = slice(px0, px1)
        return uv, (rows, cols)

    def fill(self, sl, color, smooth, metal=0.0, wet=0.5, ao=1.0, noise=0.06, weave=0.0, seed=1):
        rows, cols = sl
        h, w = rows.stop - rows.start, cols.stop - cols.start
        rng = np.random.default_rng(seed)
        n = rng.normal(0, 1, (h, w)).astype(np.float32)
        k = np.ones(5, np.float32) / 5
        n = np.apply_along_axis(lambda r: np.convolve(r, k, "same"), 1, n)
        lum = 1.0 + n * noise
        if weave:
            yy, xx = np.mgrid[0:h, 0:w]
            lum = lum * (1.0 - weave * 0.5 * (np.sin(xx * 1.7) * np.sin(yy * 1.7) + 1) * 0.5)
        self.alb[rows, cols, :3] = np.clip(np.array(color, np.float32)[None, None, :] * lum[..., None], 0, 1)
        self.alb[rows, cols, 3] = 1.0
        self.msk[rows, cols, 0] = metal; self.msk[rows, cols, 1] = ao; self.msk[rows, cols, 2] = wet
        self.msk[rows, cols, 3] = np.clip(smooth + n * 0.03, 0.02, 0.95)
        # bump from the luminance noise
        g = lum
        dx = (np.roll(g, -1, 1) - np.roll(g, 1, 1)) * 2.0; dy = (np.roll(g, -1, 0) - np.roll(g, 1, 0)) * 2.0
        v = np.stack([-dx, -dy, np.ones_like(g)], -1); v /= np.linalg.norm(v, axis=-1, keepdims=True)
        self.nrm[rows, cols, :3] = v * 0.5 + 0.5; self.nrm[rows, cols, 3] = 1.0

    def band(self, sl, frac0, frac1, color, smooth, metal=0.0, axis="v"):
        """Horizontal (axis v: rows) or vertical band inside a painted slice."""
        rows, cols = sl
        h, w = rows.stop - rows.start, cols.stop - cols.start
        if axis == "v":
            r = slice(rows.start + int(h * frac0), rows.start + int(h * frac1)); c = cols
        else:
            r = rows; c = slice(cols.start + int(w * frac0), cols.start + int(w * frac1))
        self.alb[r, c, :3] = color; self.msk[r, c, 0] = metal; self.msk[r, c, 3] = smooth

    def rect_px(self, sl, fx0, fy0, fx1, fy1, color, smooth=0.4, metal=0.0):
        rows, cols = sl
        h, w = rows.stop - rows.start, cols.stop - cols.start
        # fy from the top of the slice (image rows are bottom-up)
        r = slice(rows.stop - int(h * fy1), rows.stop - int(h * fy0)); c = slice(cols.start + int(w * fx0), cols.start + int(w * fx1))
        self.alb[r, c, :3] = color; self.msk[r, c, 0] = metal; self.msk[r, c, 3] = smooth


# ----------------------------------------------------------------------------------------------------- accessories
def _bone_head(rig, name):
    return rig.matrix_world @ rig.data.bones[name].head_local


def messenger_bag(rig, surf, paint, log=print):
    """Courier bag: worn on the lower back, strap over the left shoulder across the chest to the right hip."""
    uv_bag, sl_bag = paint.sub(0.0, 0.0, 0.62, 0.62)
    uv_flap, sl_flap = paint.sub(0.62, 0.0, 1.0, 0.62)
    uv_strap, sl_strap = paint.sub(0.0, 0.62, 1.0, 0.80)
    uv_buckle, sl_buckle = paint.sub(0.0, 0.80, 0.3, 1.0)
    paint.fill(sl_bag, (0.035, 0.036, 0.04), 0.32, wet=0.15, noise=0.08, weave=0.35, seed=3)    # black cordura
    paint.fill(sl_flap, (0.04, 0.041, 0.045), 0.36, wet=0.15, noise=0.08, weave=0.35, seed=4)
    paint.band(sl_flap, 0.70, 0.80, (0.55, 0.56, 0.55), 0.62)                                  # reflective tape (light grey)
    paint.rect_px(sl_flap, 0.10, 0.12, 0.34, 0.30, (0.62, 0.20, 0.06), 0.4)                   # small orange patch
    paint.fill(sl_strap, (0.05, 0.05, 0.055), 0.28, wet=0.3, noise=0.05, weave=0.6, seed=5)    # webbing
    paint.fill(sl_buckle, (0.30, 0.30, 0.31), 0.7, metal=1.0, wet=0.0, noise=0.03, seed=6)

    pelvis = _bone_head(rig, "pelvis"); sp2 = _bone_head(rig, "spine_02"); sp3 = _bone_head(rig, "spine_03")
    back_y = max(p.y for p in (pelvis, sp2)) + 0.0
    # bag centre: on the lower back, a little to the right side (character right = -X)
    probe = Vector((-0.05, back_y + 0.3, pelvis.z + 0.12))
    b = surf.nearest(probe)
    back = b[0] if b else Vector((-0.05, back_y + 0.12, pelvis.z + 0.12))
    c = back + Vector((0, 0.075, 0))
    parts = [_box(c, 0.17, 0.055, 0.13, uv_bag)]
    flap_c = c + Vector((0, 0.057, 0.03))
    parts.append(_box(flap_c, 0.172, 0.006, 0.105, uv_flap))
    # strap: from the bag's top-left over the left shoulder, down across the chest to the right hip, back to the bag
    clav_l = _bone_head(rig, "clavicle_l"); neck = _bone_head(rig, "neck_01")
    sh = clav_l.lerp(_bone_head(rig, "upperarm_l"), 0.45)
    pts = [c + Vector((0.12, 0.0, 0.12)),
           Vector((sh.x, sh.y + 0.10, sh.z + 0.02)),
           Vector((sh.x - 0.01, sh.y, sh.z + 0.09)),
           Vector((sh.x - 0.02, sh.y - 0.12, sh.z - 0.02)),
           Vector((0.02, sp3.y - 0.25, sp2.z)),
           Vector((-0.14, pelvis.y - 0.22, pelvis.z + 0.10)),
           Vector((-0.20, pelvis.y, pelvis.z + 0.06)),
           c + Vector((-0.15, 0.0, 0.08))]
    path, nrms = _surface_path(surf, pts, 0.012)
    parts.append(_ribbon(path, nrms, 0.042, 0.004, uv_strap))
    # buckle on the chest
    mid = path[len(path) * 5 // 11]
    parts.append(_box(mid + nrms[len(path) * 5 // 11] * 0.006, 0.025, 0.006, 0.02, uv_buckle))
    V, F, U = _merge(parts)
    o = _new_obj("acc_bag", V, F, U, rig)
    nbox = sum(len(p[0]) for p in parts[:2])
    def wfn(vi, p):
        if vi < nbox:   # bag + flap: rigid on the lower back
            return {"spine_01": 0.6, "pelvis": 0.4}
        return surf.weights(p)
    _skin(o, rig, wfn)
    log("accessory bag", len(F) * 2, "tris")
    return o, "body"


def tote(rig, surf, paint, log=print):
    """Canvas tote on the right shoulder, hanging at the back-right hip (clear of the arm swing)."""
    uv_bag, sl_bag = paint.sub(0.0, 0.0, 0.7, 1.0)
    uv_strap, sl_strap = paint.sub(0.7, 0.0, 1.0, 1.0)
    paint.fill(sl_bag, (0.60, 0.55, 0.45), 0.16, wet=0.9, noise=0.07, weave=0.5, seed=11)     # natural canvas
    rng = np.random.default_rng(12)
    rows, cols = sl_bag
    H, W = rows.stop - rows.start, cols.stop - cols.start
    for k in range(14):   # paint smudges (art student)
        cy, cx = rng.uniform(0.15, 0.85) * H, rng.uniform(0.1, 0.9) * W
        r = rng.uniform(0.02, 0.07) * W
        col = [(0.12, 0.22, 0.45), (0.55, 0.12, 0.10), (0.75, 0.55, 0.10), (0.10, 0.10, 0.10), (0.20, 0.42, 0.30)][k % 5]
        yy, xx = np.mgrid[0:H, 0:W]
        m = np.clip(1.0 - (((yy - cy) / (r * rng.uniform(0.4, 1.0))) ** 2 + ((xx - cx) / r) ** 2), 0, 1) ** 0.6
        m = m * (rng.random((H, W)) > 0.25)
        paint.alb[rows, cols, :3] = paint.alb[rows, cols, :3] * (1 - m[..., None] * 0.85) + np.array(col) * m[..., None] * 0.85
    paint.fill(sl_strap, (0.34, 0.29, 0.22), 0.15, wet=0.9, noise=0.05, weave=0.3, seed=13)   # darker webbing handle

    pelvis = _bone_head(rig, "pelvis"); clav_r = _bone_head(rig, "clavicle_r")
    sh = clav_r.lerp(_bone_head(rig, "upperarm_r"), 0.4)
    probe = Vector((-0.20, pelvis.y + 0.35, pelvis.z + 0.0))
    b = surf.nearest(probe)
    side = b[0] if b else Vector((-0.18, pelvis.y + 0.1, pelvis.z))
    c = side + Vector((-0.02, 0.05, -0.04))
    bag = _box(c, 0.035, 0.17, 0.19, uv_bag)     # thin, long along Y (hangs flat against the back-right of the hip)
    # rotate the bag slightly (follows the body curve)
    rot = Matrix.Rotation(math.radians(-25), 3, "Z")
    bag = ([c + rot @ (v - c) for v in bag[0]], bag[1], bag[2])
    parts = [bag]
    # pass 2: ONE handle loop over the shoulder (the two separate straps ended in the air above it = a flat grey flap)
    ta, tb = c + rot @ Vector((0, -0.09, 0.19)), c + rot @ Vector((0, 0.09, 0.19))
    over = Vector((sh.x, sh.y, sh.z + 0.06))
    pts = [ta, ta.lerp(over, 0.5) + Vector((0, -0.03, 0.02)), over, tb.lerp(over, 0.5) + Vector((0, 0.03, 0.02)), tb]
    path, nrms = _surface_path(surf, pts, 0.008)
    parts.append(_ribbon(path, nrms, 0.024, 0.003, uv_strap))
    V, F, U = _merge(parts)
    o = _new_obj("acc_tote", V, F, U, rig)
    nb = len(bag[0])
    _skin(o, rig, lambda vi, p: {"spine_01": 0.5, "pelvis": 0.5} if vi < nb else surf.weights(p))
    log("accessory tote", len(F) * 2, "tris")
    return o, "body"


def badge(rig, surf, paint, log=print):
    """Hospital ID card on a lanyard (navy ribbon round the neck, card at the sternum)."""
    uv_card, sl_card = paint.sub(0.0, 0.0, 0.5, 0.75)
    uv_lan, sl_lan = paint.sub(0.5, 0.0, 1.0, 1.0)
    paint.fill(sl_card, (0.82, 0.83, 0.82), 0.55, wet=0.0, noise=0.01, seed=21)
    paint.rect_px(sl_card, 0.0, 0.0, 1.0, 0.18, (0.08, 0.28, 0.48), 0.55)        # blue header band
    paint.rect_px(sl_card, 0.12, 0.26, 0.52, 0.66, (0.45, 0.40, 0.37), 0.4)      # photo
    for i in range(4):                                                            # text lines
        paint.rect_px(sl_card, 0.12, 0.72 + i * 0.06, 0.88 - i * 0.12, 0.75 + i * 0.06, (0.2, 0.2, 0.22), 0.4)
    paint.fill(sl_lan, (0.06, 0.12, 0.26), 0.2, wet=0.7, noise=0.04, weave=0.6, seed=22)
    paint.band(sl_lan, 0.0, 1.0, (0.08, 0.15, 0.30), 0.2)
    neck = _bone_head(rig, "neck_01"); sp3 = _bone_head(rig, "spine_03")
    front = surf.nearest(Vector((0.0, sp3.y - 0.4, sp3.z - 0.02)))
    card_top = (front[0] if front else Vector((0, sp3.y - 0.12, sp3.z))) + Vector((0.0, -0.012, 0.0))
    # lanyard: from the card up the left side of the neck, round the back, down the right side to the card
    ring = []
    for ang in range(40, 321, 20):
        a = math.radians(ang)
        ring.append(Vector((neck.x + math.sin(a) * 0.075, neck.y - math.cos(a) * 0.068, neck.z - 0.02 + (1 - math.cos(a)) * 0.012)))
    lan_pts = ([card_top + Vector((0.014, 0, 0.005)), Vector((0.05, neck.y - 0.09, neck.z - 0.08))] + ring +
               [Vector((-0.05, neck.y - 0.09, neck.z - 0.08)), card_top + Vector((-0.014, 0, 0.005))])
    path, nrms = _surface_path(surf, lan_pts, 0.006)
    parts = [_ribbon(path, nrms, 0.016, 0.0015, uv_lan)]
    n_lan = len(parts[0][0])
    # the card hangs flat in front of the chest (5.4 x 8.6 cm)
    nrm = front[1].normalized() if front else Vector((0, -1, 0))
    cc = card_top + Vector((0, 0, -0.05)) + nrm * 0.008
    card = _box(cc, 0.027, 0.0012, 0.043, uv_card)
    parts.append(card)
    V, F, U = _merge(parts)
    o = _new_obj("acc_badge", V, F, U, rig)
    _skin(o, rig, lambda vi, p: surf.weights(p) if vi < n_lan else {"spine_03": 1.0})
    log("accessory badge", len(F) * 2, "tris")
    return o, "body"


def glasses(rig, eye_l, eye_r, paint, log=print):
    """Thin dark metal rectangular frames (Ren). Rigid on the head bone. eye_l / eye_r: eyeball centres (world)."""
    uv_f, sl_f = paint.sub(0.0, 0.0, 1.0, 1.0)
    paint.fill(sl_f, (0.05, 0.045, 0.045), 0.7, metal=1.0, wet=0.0, noise=0.02, seed=31)
    parts = []
    W, H, R = 0.026, 0.0165, 0.006          # half width / half height of a lens, corner radius
    T = 0.0022                              # frame bar thickness
    y = min(eye_l.y, eye_r.y) - 0.017       # in front of the cornea
    for c0 in (eye_l, eye_r):
        c = Vector((c0.x + (0.002 if c0.x > 0 else -0.002), y, c0.z - 0.002))
        ring = []
        for k in range(28):
            a = 2 * math.pi * k / 28
            x, z = math.cos(a), math.sin(a)
            # rounded rectangle via a superellipse
            px = W * math.copysign(abs(x) ** 0.35, x); pz = H * math.copysign(abs(z) ** 0.35, z)
            ring.append(Vector((c.x + px, c.y + abs(px) * 0.12, c.z + pz)))
        nrm = [Vector((0, -1, 0))] * len(ring)
        path = ring + [ring[0]]
        parts.append(_ribbon(path, nrm + [nrm[0]], T, T * 0.9, uv_f))
    # bridge
    cl, cr = eye_l, eye_r
    bridge = [Vector((cl.x - W * 0.95 + 0.002, y + 0.001, cl.z + 0.004)), Vector(((cl.x + cr.x) / 2, y - 0.002, cl.z + 0.007)),
              Vector((cr.x + W * 0.95 - 0.002, y + 0.001, cr.z + 0.004))]
    parts.append(_ribbon(bridge, [Vector((0, -1, 0))] * 3, T * 0.9, T, uv_f))
    # temples back to the ears
    for c0, s in ((eye_l, 1), (eye_r, -1)):
        x0 = c0.x + s * (W + 0.002)
        pts = [Vector((x0, y + 0.002, c0.z + 0.006)), Vector((x0 + s * 0.012, y + 0.04, c0.z + 0.006)),
               Vector((x0 + s * 0.016, y + 0.085, c0.z + 0.0)), Vector((x0 + s * 0.014, y + 0.10, c0.z - 0.012))]
        parts.append(_ribbon(pts, [Vector((s, 0, 0))] * 4, T * 1.2, T * 0.8, uv_f))
    V, F, U = _merge(parts)
    o = _new_obj("acc_glasses", V, F, U, rig)
    _skin(o, rig, lambda vi, p: {"head": 1.0})
    log("accessory glasses", len(F) * 2, "tris")
    return o, "head"
