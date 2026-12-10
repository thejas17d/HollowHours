"""Card-based short hair for the survivors (character owner). Used by build_survivors.py (bind pose, metres, -Y fwd).

build_card_hair(hair, body, style, seed) replaces a MakeHuman short-hair proxy ("a cap with a jagged hairline") by:
  * the proxy itself as a thin base cap (decimated, 1.5 mm in), spherical UVs into the dense strand patch of the card
    texture, vertex alpha fading to 0 over the last ~12 mm before its border -> no hard polygon hairline
  * 3 layers of strand cards grown over the scalp along a groom field (radial from the crown + a per-style bias:
    "messy" = forward fringe, jittered; "side" = side part, swept across and back), following the head at the
    proxy's volume height, tips lifting off; hairline cards cross the border so the edge breaks up into strands
  * vertex colours (read by HollowHours/Character, hair model): R = occlusion (dark roots / inner layers),
    G = per-card random (highlight shift), A = coverage multiplier (hairline fade)
  * normals = the scalp normal under each card (volumetric shading instead of flat cards)
Texture layout: tools/character/gen_hair_cards.py (8 x 2 cards of 128 x 384 px, cap patch in the bottom 256 rows).
add_hair_colors(hair) gives the non-card hair (ponytail, bob) the same vertex colours + soft border fade.
"""
import bpy, bmesh, math, random
from mathutils import Vector
from mathutils.bvhtree import BVHTree
from mathutils.kdtree import KDTree

TEX = 1024
CELL_W, CELL_H = 128, 384
PATCH_ROWS = 256

STYLES = {
    # layer: (count, length range m, width range m, offset above the proxy height m, tip lift m, texture row)
    "messy": dict(jitter=28, bias="fringe", layers=[(300, (0.040, 0.066), (0.016, 0.024), 0.0015, 0.004, 0),
                                                   (170, (0.045, 0.075), (0.014, 0.022), 0.0045, 0.009, 1)],
                  hairline=(110, (0.018, 0.034), (0.010, 0.016)), crown_back=0.035),
    "side": dict(jitter=9, bias="side", layers=[(300, (0.045, 0.072), (0.016, 0.024), 0.0012, 0.0025, 0),
                                               (150, (0.050, 0.080), (0.014, 0.020), 0.0035, 0.005, 1)],
                 hairline=(100, (0.016, 0.030), (0.010, 0.015)), crown_back=0.05, part=0.035),
}


def _bvh_world(o):
    bm = bmesh.new(); bm.from_mesh(o.data); bm.transform(o.matrix_world)
    bmesh.ops.triangulate(bm, faces=bm.faces)
    t = BVHTree.FromBMesh(bm); bm.free()
    return t


def _boundary_kd(o):
    bm = bmesh.new(); bm.from_mesh(o.data); bm.transform(o.matrix_world)
    pts = [v.co.copy() for v in bm.verts if v.is_boundary]
    bm.free()
    kd = KDTree(max(1, len(pts)))
    for i, p in enumerate(pts): kd.insert(p, i)
    kd.balance()
    return kd, len(pts)


def _boundary_dist(kd, n, p):
    return kd.find(p)[2] if n else 1.0


def add_color_layer(o, fill=(1.0, 1.0, 1.0, 1.0)):
    me = o.data
    if "Col" not in me.color_attributes:
        me.color_attributes.new(name="Col", type="BYTE_COLOR", domain="CORNER")
    lay = me.color_attributes["Col"]
    for d in lay.data: d.color_srgb = fill     # raw byte values (exported with colors_type="SRGB" = as authored)
    me.color_attributes.active_color = lay
    try: me.color_attributes.render_color_index = me.color_attributes.active_color_index
    except Exception: pass
    return lay


def add_hair_colors(hair, fade=0.009, ao=0.8):
    """Non-card hair: soft border (alpha fade near the mesh border) + slightly darker inner surfaces."""
    kd, nb = _boundary_kd(hair)
    lay = add_color_layer(hair)
    mw = hair.matrix_world
    me = hair.data
    rnd = random.Random(7)
    for p in me.polygons:
        g = rnd.random()
        for li in p.loop_indices:
            co = mw @ me.vertices[me.loops[li].vertex_index].co
            a = min(1.0, _boundary_dist(kd, nb, co) / fade)
            a = a * a * (3 - 2 * a)
            lay.data[li].color_srgb = (ao + (1 - ao) * a, g, 0.0, a)


def _smoothstep(e0, e1, x):
    t = max(0.0, min(1.0, (x - e0) / (e1 - e0)))
    return t * t * (3 - 2 * t)


def build_card_hair(hair, body, style, seed, log=print):
    st = STYLES[style]
    rnd = random.Random(seed)
    mw = hair.matrix_world
    guide = _bvh_world(hair)
    scalp = _bvh_world(body)
    kd, nb = _boundary_kd(hair)
    gv = [mw @ v.co for v in hair.data.vertices]
    hc = sum(gv, Vector()) / len(gv)
    top = max(gv, key=lambda p: p.z)
    crown = Vector((top.x, top.y + st.get("crown_back", 0.03), top.z))
    part_x = hc.x + st.get("part", 0.0)

    # ---- outward-facing guide triangles for root sampling (area weighted)
    bm = bmesh.new(); bm.from_mesh(hair.data); bm.transform(mw)
    bmesh.ops.triangulate(bm, faces=bm.faces)
    tris = []
    for f in bm.faces:
        c = f.calc_center_median(); n = f.normal
        if n.dot((c - hc).normalized()) > 0.15:
            tris.append(([v.co.copy() for v in f.verts], f.calc_area()))
    bm.free()
    total = sum(a for _, a in tris)
    cum = []; s = 0.0
    for _, a in tris: s += a; cum.append(s)

    def sample():
        x = rnd.random() * total
        lo, hi = 0, len(cum) - 1
        while lo < hi:
            mid = (lo + hi) // 2
            if cum[mid] < x: lo = mid + 1
            else: hi = mid
        (a, b, c), _ = tris[lo]
        r1, r2 = rnd.random(), rnd.random()
        if r1 + r2 > 1: r1, r2 = 1 - r1, 1 - r2
        return a + (b - a) * r1 + (c - a) * r2

    def scalp_at(p):
        loc, nrm, _, _ = scalp.find_nearest(p)
        if loc is None: return p, (p - hc).normalized()
        n = nrm.normalized()
        if n.dot(p - hc) < 0: n = -n
        return loc, n

    def field(p, n):
        r = p - crown
        d = r - n * r.dot(n)
        if d.length < 1e-5: d = Vector((0, -1, 0)) - n * (-n.y)
        d.normalize()
        top_w = _smoothstep(0.35, 0.75, n.z)
        if st["bias"] == "fringe":
            front = _smoothstep(0.0, 0.05, crown.y - p.y)          # in front of the crown
            b = Vector((0, -1, -0.35)) * (top_w * front)
        else:
            if p.x < part_x: b = Vector((-1.0, 0.35, -0.1)) * top_w   # across to his right, slightly back
            else: b = Vector((1.0, 0.1, -0.5)) * top_w              # short side of the part: down the left
        d = d + b * 1.2
        d = d - n * d.dot(n)
        return d.normalized() if d.length > 1e-6 else Vector((0, 0, -1))

    def rotate(d, n, deg):
        a = math.radians(deg)
        return (d * math.cos(a) + n.cross(d) * math.sin(a)).normalized()

    out = bmesh.new()
    uvl = out.loops.layers.uv.new("UVMap")
    col = out.loops.layers.color.new("Col")
    vnormals = []           # custom normal per created vertex (index order)

    def add_vert(p, n):
        v = out.verts.new(p); vnormals.append(n.copy()); return v

    def card(root_guide, length, width, off, lift, row, ao0, kind):
        sp, sn = scalp_at(root_guide)
        h0 = max(0.002, min(0.03, (root_guide - sp).length)) if kind != "hairline" else 0.0015
        d = rotate(field(sp, sn), sn, rnd.uniform(-st["jitter"], st["jitter"]))
        K = 4
        seg = length / K
        pts = [(sp, sn)]
        for k in range(1, K + 1):
            q = pts[-1][0] + d * seg
            sq, nq = scalp_at(q)
            # stay over the haired area: stop where the strand would leave the proxy by more than a short overhang
            # (a longer one in front for the fringe), so no cards crawl down the forehead, temples, ears or neck
            gl, _, _, gd = guide.find_nearest(sq + nq * h0)
            fringe = st["bias"] == "fringe" and sq.y < crown.y - 0.06 and sq.z > hc.z - 0.01
            if gl is not None and gd > (0.01 if fringe else 0.004): break
            dn = field(sq, nq)
            d = (d * 0.75 + dn * 0.25); d = (d - nq * d.dot(nq)).normalized()
            pts.append((sq, nq))
        K = len(pts) - 1
        if K < 1: return False      # would leave the haired area at once (forehead, temples): no card
        # coverage fade toward the proxy border (forehead / temples / nape): strands thin out under the alpha test and end
        # inside the hairline instead of leaving cut-off dashes on the skin (fringe overhang fades the same way)
        fade = [_smoothstep(0.0015, 0.010, _boundary_dist(kd, nb, q + m * h0)) for q, m in pts]
        if max(fade) < 0.35: return False         # nothing would survive the alpha test
        c = rnd.randrange(8); flip = rnd.random() < 0.5
        x0, y0 = c * CELL_W, row * CELL_H
        g = rnd.random()
        prev = None
        for k, (sq, nq) in enumerate(pts):
            t = k / K
            h = h0 * (1 - 0.35 * t) + off + lift * t * t
            base = sq + nq * h
            dirk = (pts[min(k + 1, K)][0] - pts[max(k - 1, 0)][0])
            side = nq.cross(dirk).normalized() * (width * 0.5 * (1 - 0.25 * t))
            vl, vr = add_vert(base - side, nq), add_vert(base + side, nq)
            if prev:
                f = out.faces.new((prev[0], prev[1], vr, vl))
                f.normal_update()
                if f.normal.dot(nq) < 0: f.normal_flip()     # front face outward (the shader flips normals on back faces)
                tp = (k - 1) / K
                for loop in f.loops:
                    tt = tp if loop.vert in prev else t
                    uu = 0.0 if loop.vert in (prev[0], vl) else 1.0
                    if flip: uu = 1 - uu
                    loop[uvl].uv = ((x0 + 2 + uu * (CELL_W - 4)) / TEX, 1 - (y0 + 2 + tt * (CELL_H - 6)) / TEX)
                    ao = ao0 + (1 - ao0) * min(1.0, tt / 0.6)
                    loop[col] = (ao, g, 0.0, fade[k - 1] if loop.vert in prev else fade[k])
            prev = (vl, vr)
        return True

    def roots(count, rmin, accept):
        cell = rmin; grid = {}
        got = []; tries = 0
        while len(got) < count and tries < count * 40:
            tries += 1
            p = sample()
            if not accept(p): continue
            key = (int(p.x // cell), int(p.y // cell), int(p.z // cell))
            ok = True
            for dx in (-1, 0, 1):
                for dy in (-1, 0, 1):
                    for dz in (-1, 0, 1):
                        for q in grid.get((key[0] + dx, key[1] + dy, key[2] + dz), ()):
                            if (q - p).length < rmin: ok = False; break
                        if not ok: break
                    if not ok: break
                if not ok: break
            if not ok: continue
            grid.setdefault(key, []).append(p); got.append(p)
        return got

    ncards = 0
    for li, (count, lr, wr, off, lift, row) in enumerate(st["layers"]):
        area_per = total / max(1, count)
        # main layers root a safe margin (8 mm) inside the haired area: no card starts on the forehead / temple edge
        for p in roots(count, math.sqrt(area_per) * 0.6, lambda p: _boundary_dist(kd, nb, p) >= 0.008):
            ncards += bool(card(p, rnd.uniform(*lr), rnd.uniform(*wr), off, lift, row, 0.45 if li == 0 else 0.7, "main"))
    hcount, hlr, hwr = st["hairline"]
    for p in roots(hcount, 0.006, lambda p: 0.003 <= _boundary_dist(kd, nb, p) < 0.014):
        ncards += bool(card(p, rnd.uniform(*hlr), rnd.uniform(*hwr), 0.0008, 0.0015, 1, 0.75, "hairline"))

    # ---- base cap from the proxy: decimate, pull in, spherical UVs into the patch, alpha fade at the border
    for md in list(hair.modifiers):
        if md.type != "ARMATURE": hair.modifiers.remove(md)
    tri0 = sum(len(p.vertices) - 2 for p in hair.data.polygons)
    if tri0 > 1600:
        md = hair.modifiers.new("Dec", "DECIMATE"); md.ratio = 1600 / tri0; md.use_collapse_triangulate = True
        bpy.context.view_layer.objects.active = hair
        for o in bpy.context.view_layer.objects: o.select_set(o == hair)
        while hair.modifiers[0].name != md.name: bpy.ops.object.modifier_move_up(modifier=md.name)
        bpy.ops.object.modifier_apply(modifier=md.name)
    cap = bmesh.new(); cap.from_mesh(hair.data); cap.transform(mw)
    cap.normal_update()
    for v in cap.verts: v.co -= v.normal * 0.0015
    for lay in [l for l in cap.loops.layers.uv.values() if l.name != "UVMap"]:
        cap.loops.layers.uv.remove(lay)
    cu = cap.loops.layers.uv.get("UVMap") or cap.loops.layers.uv.new("UVMap")
    for lay in list(cap.loops.layers.color.values()): cap.loops.layers.color.remove(lay)
    cc = cap.loops.layers.color.new("Col")
    angs = [(v.co - hc).angle(Vector((0, 0, 1))) for v in cap.verts]
    amax = max(angs) if angs else 1.0
    for f in cap.faces:
        us = []
        for loop in f.loops:
            r = loop.vert.co - hc
            u = (math.atan2(r.x, -r.y) / (2 * math.pi) + 0.5) % 1.0
            us.append(u)
        umax = max(us)
        for loop, u in zip(f.loops, us):
            if umax - u > 0.5: u += 1.0
            v = 1.0 - (loop.vert.co - hc).angle(Vector((0, 0, 1))) / amax
            loop[cu].uv = ((2 + u * 0.94 * (TEX - 4)) / TEX, (2 + v * (PATCH_ROWS - 4)) / TEX)
            a = min(1.0, _boundary_dist(kd, nb, loop.vert.co) / 0.008)   # short fade: solid cap reaches the hairline
            a = a * a * (3 - 2 * a)
            loop[cc] = (0.5, 0.5, 0.0, a)
    cap_normals = [v.normal.copy() for v in cap.verts]
    # merge the cap into the card mesh (same layers)
    me_cap = bpy.data.meshes.new("cap_tmp"); cap.to_mesh(me_cap); cap.free()
    out_me = bpy.data.meshes.new(hair.data.name + "_cards")
    out.normal_update(); out.to_mesh(out_me); out.free()
    tmp = bmesh.new(); tmp.from_mesh(out_me); tmp.from_mesh(me_cap)
    tmp.to_mesh(out_me); tmp.free()
    bpy.data.meshes.remove(me_cap)
    out_me.materials.clear()
    for m in hair.data.materials: out_me.materials.append(m)
    # custom normals: cards = scalp normal, cap = its own smooth normals
    nrm = vnormals + cap_normals
    out_me.normals_split_custom_set_from_vertices([n.normalized() for n in nrm[:len(out_me.vertices)]])
    for poly in out_me.polygons: poly.use_smooth = True
    try: out_me.color_attributes.active_color = out_me.color_attributes["Col"]
    except Exception: pass
    # the new object takes the proxy's place: world-space verts -> object identity under the rig
    new = bpy.data.objects.new(hair.name, out_me)
    for c in hair.users_collection: c.objects.link(new)
    new.matrix_world = hair.matrix_world.copy()
    inv = new.matrix_world.inverted()
    out_me.transform(inv)
    new.parent = hair.parent; new.matrix_world = hair.matrix_world.copy()
    g = new.vertex_groups.new(name="head"); g.add(list(range(len(out_me.vertices))), 1.0, "REPLACE")
    am = new.modifiers.new("Armature", "ARMATURE"); am.object = hair.find_armature() or hair.parent
    name = hair.name
    bpy.data.objects.remove(hair, do_unlink=True)
    new.name = name
    new["hh_card_verts"] = len(vnormals)     # vertices [0, n) are cards, the rest the base cap (LOD1 keeps the cap)
    log(f"card hair '{style}': {ncards} cards, {sum(len(p.vertices) - 2 for p in out_me.polygons)} tris")
    return new
