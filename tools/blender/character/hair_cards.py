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
    "messy": dict(jitter=30, bias="fringe", volume=0.011,
                  layers=[(320, (0.045, 0.075), (0.016, 0.024), 0.0015, 0.008, 0),
                          (220, (0.050, 0.085), (0.014, 0.022), 0.0055, 0.014, 1),
                          (110, (0.040, 0.070), (0.012, 0.018), 0.0095, 0.020, 1)],
                  hairline=(120, (0.018, 0.034), (0.010, 0.016)), crown_back=0.035),
    "side": dict(jitter=9, bias="side", volume=0.007,
                 layers=[(320, (0.048, 0.078), (0.016, 0.024), 0.0012, 0.004, 0),
                         (180, (0.052, 0.085), (0.014, 0.020), 0.0040, 0.007, 1),
                         (70, (0.050, 0.080), (0.012, 0.018), 0.0070, 0.010, 1)],
                 hairline=(110, (0.016, 0.030), (0.010, 0.015)), crown_back=0.05, part=0.035),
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


def add_hair_colors(hair, fade=0.009, ao=0.8, floor=0.8):
    """Non-card hair: soft border (alpha fade near the mesh border) + slightly darker inner surfaces."""
    kd, nb = _boundary_kd(hair)
    lay = add_color_layer(hair)
    mw = hair.matrix_world
    me = hair.data
    rnd = random.Random(7)
    # strip-built hair (many narrow open sheets, e.g. braids/buns) has every vertex close to a border: a fixed fade
    # would make the whole mesh transparent. Scale the fade to the typical border distance.
    dist = [_boundary_dist(kd, nb, mw @ v.co) for v in me.vertices]
    if dist:
        med = sorted(dist)[len(dist) // 2]
        fade = max(1e-4, min(fade, 0.3 * med))
    for p in me.polygons:
        g = rnd.random()
        for li in p.loop_indices:
            a = min(1.0, dist[me.loops[li].vertex_index] / fade) if dist else 1.0
            a = max(a, floor)   # never clear: with the strand alpha break-up (pack) a lower floor cut holes in the hair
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
        vol = (0.0 if kind == "hairline" else st.get("volume", 0.0)) * _smoothstep(-0.3, 0.85, sn.z) * rnd.uniform(0.7, 1.15)   # fuller on top than at the sides
        for k, (sq, nq) in enumerate(pts):
            t = k / K
            h = h0 * (1 - 0.35 * t) + off + vol * (1 - 0.3 * t) + lift * t * t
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

    ovh = st.get("overhang")   # metres off the skin beyond which front guide geometry counts as a floating fringe (off by default)
    def on_head(p):   # not on a guide's fringe sheet floating over the forehead (cards rooted there form a band)
        r = p - hc
        if ovh and r.y < -0.02 and p.z < hc.z + 0.03:
            loc, _n, _i, d = scalp.find_nearest(p)
            return loc is None or d <= ovh
        return True

    ncards = 0
    for li, (count, lr, wr, off, lift, row) in enumerate(st["layers"]):
        area_per = total / max(1, count)
        # main layers root a safe margin (8 mm) inside the haired area: no card starts on the forehead / temple edge
        for p in roots(count, math.sqrt(area_per) * 0.6, lambda p: _boundary_dist(kd, nb, p) >= 0.008 and on_head(p)):
            ncards += bool(card(p, rnd.uniform(*lr), rnd.uniform(*wr), off, lift, row, 0.45 if li == 0 else 0.7, "main"))
    hcount, hlr, hwr = st["hairline"]
    for p in roots(hcount, 0.006, lambda p: 0.003 <= _boundary_dist(kd, nb, p) < 0.014 and on_head(p)):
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
    # the cap is a solid backing for the scalp only: drop sheets that float off the skin in front (a guide's fringe
    # overhang) - textured with the strand atlas they read as dark smudges on the forehead
    drop = []
    for f in cap.faces:
        c = f.calc_center_median(); r = c - hc
        if ovh and r.y < -0.02 and c.z < hc.z + 0.03:
            loc, _n, _i, d = scalp.find_nearest(c)
            if loc is not None and d > ovh: drop.append(f)
    if drop: bmesh.ops.delete(cap, geom=drop, context="FACES")
    log(f"card hair cap: dropped {len(drop)} overhang faces")
    cut = [v.co.copy() for v in cap.verts if v.is_boundary]
    kd2 = KDTree(max(1, len(cut)))
    for i, p in enumerate(cut): kd2.insert(p, i)
    kd2.balance()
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
            a = min(1.0, min(_boundary_dist(kd, nb, loop.vert.co), _boundary_dist(kd2, len(cut), loop.vert.co)) / 0.008)   # short fade: solid cap reaches the hairline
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


# ================================================================================================ scalp-region hair
# Wave 3 pass 2: the guide-proxy hair above sat too high (short01 = a receding cap: "bald forehead, hard hairline") and
# gave Kaito and Ren the same silhouette. build_scalp_hair grows the hair from the BODY scalp inside a hairline drawn
# from measured head landmarks (eye centres, ears): front hairline height, temple recession, sideburns, a gap over the
# ears and the nape. Per style: volume, fringe fall, part, jitter. Also writes the per-vertex scalp coverage on the body
# ("hh_scalp", 0..1) so build_skin_maps can tint the scalp skin under the hair to the hair colour (no skin between
# strands).
SCALP_STYLES = {
    # front/recede/sideburn/ear_gap/nape: metres relative to the eye centre / ear top; feather = hairline softness;
    # volume (crown) / side_volume: hair thickness off the skin; fringe: how far front strands may fall below the
    # hairline; overhang: elsewhere; spiky: random tip lift (messy clumps)
    "messy": dict(front=0.070, recede=0.004, sideburn=0.042, ear_gap=0.004, nape=0.078, feather=0.009, wobble=1.0,
                  volume=0.016, side_volume=0.006, jitter=30, bias="fringe", fringe=0.034, overhang=0.010, spiky=0.25,
                  crown_back=0.035, part=0.0,
                  layers=[(420, (0.050, 0.085), (0.016, 0.024), 0.0015, 0.004, 0),
                          (300, (0.055, 0.095), (0.014, 0.022), 0.0060, 0.008, 1),
                          (170, (0.045, 0.080), (0.012, 0.018), 0.0105, 0.012, 1)],
                  # fringe: extra cards rooted just behind the front hairline, combed forward-down over the forehead
                  fringe_cards=(170, (0.050, 0.075), (0.012, 0.020), 0.035),
                  hairline=(170, (0.016, 0.030), (0.009, 0.014))),
    "side": dict(front=0.076, recede=0.012, sideburn=0.030, ear_gap=0.009, nape=0.070, feather=0.012, wobble=0.8,
                 volume=0.014, side_volume=0.004, jitter=7, bias="side", fringe=0.0, overhang=0.003, spiky=0.0,
                 crown_back=0.05, part=0.030,
                 layers=[(420, (0.055, 0.090), (0.016, 0.024), 0.0012, 0.003, 0),
                         (250, (0.060, 0.095), (0.014, 0.020), 0.0040, 0.006, 1),
                         (110, (0.055, 0.090), (0.012, 0.018), 0.0070, 0.009, 1)],
                 hairline=(230, (0.016, 0.030), (0.008, 0.012))),   # w12: denser + softer (the front edge read as a band)
}


def head_frame(body, eye_l, eye_r, log=print):
    """Landmarks (world, metres): E = eye centre, C = head centre at eye height (x of E, y midway front/back),
    ear angular range (deg from the front) and ear-top height above E."""
    mw = body.matrix_world
    E = (Vector(eye_l) + Vector(eye_r)) * 0.5
    pts = [mw @ v.co for v in body.data.vertices]
    band = [p for p in pts if abs(p.z - (E.z + 0.035)) < 0.012 and abs(p.x - E.x) < 0.03]
    ymin, ymax = min(p.y for p in band), max(p.y for p in band)
    C = Vector((E.x, (ymin + ymax) * 0.5, E.z))
    side = [p for p in pts if -0.045 < p.z - E.z < 0.04 and p.y > E.y + 0.02]
    xm = max(abs(p.x - C.x) for p in side)
    ear = [p for p in side if abs(p.x - C.x) > xm - 0.013]
    th = [math.degrees(math.atan2(abs(p.x - C.x), C.y - p.y)) for p in ear]
    fr = dict(E=E, C=C, te0=min(th), te1=max(th), et=max(p.z for p in ear) - E.z, top=max(p.z for p in pts) - E.z)
    log("head frame: eye z %.3f, head centre y %.3f (front %.3f back %.3f), ear %.0f-%.0f deg, ear top %+.3f, crown %+.3f"
        % (E.z, C.y, ymin, ymax, fr["te0"], fr["te1"], fr["et"], fr["top"]))
    return fr


def _hairline_fn(fr, st):
    te0, te1, et = fr["te0"], fr["te1"], fr["et"]
    knots = [(0.0, st["front"]), (28.0, st["front"] - 0.002), (44.0, st["front"] - st["recede"]),
             (te0 - 17, et + 0.024), (te0 - 11, et - st["sideburn"]), (te0 - 1, et - st["sideburn"]),
             (te0 + 2, et + st["ear_gap"]), (te1, et + st["ear_gap"]), (min(te1 + 20, 170.0), -0.012), (180.0, -st["nape"])]
    ks = []
    for k in knots:                          # keep the profile monotonic in angle (narrow heads)
        if not ks or k[0] > ks[-1][0] + 0.5: ks.append(k)
    def H(theta):
        if theta <= ks[0][0]: return ks[0][1]
        for (a, ha), (b, hb) in zip(ks, ks[1:]):
            if theta <= b:
                t = (theta - a) / (b - a)
                return ha + (hb - ha) * t
        return ks[-1][1]
    return H


def build_scalp_hair(hair, body, style, seed, eye_l, eye_r, log=print):
    st = SCALP_STYLES[style]
    rnd = random.Random(seed)
    fr = head_frame(body, eye_l, eye_r, log)
    E, C = fr["E"], fr["C"]
    H = _hairline_fn(fr, st)

    def theta(p): return math.degrees(math.atan2(abs(p.x - C.x), C.y - p.y))
    ph = rnd.uniform(0, 6.28)
    def wob(p):   # irregular hairline (front + temples): no ruler-straight bowl edge
        a = math.degrees(math.atan2(p.x - C.x, C.y - p.y))
        w = 0.0045 * math.sin(math.radians(a) * 4.1 + ph) + 0.003 * math.sin(math.radians(a) * 9.7 + 2 * ph) \
            + 0.0018 * math.sin(math.radians(a) * 23.0 + 3 * ph)
        return w * st.get("wobble", 0.0) * (1 - _smoothstep(60, 85, abs(a)))
    def below(p): return H(theta(p)) + wob(p) - (p.z - E.z)          # > 0: under the hairline (skin)
    def cov(p): return 1.0 - _smoothstep(-st["feather"], st["feather"], below(p))

    # ---- scalp coverage per body vertex (also kept as an attribute for the skin tint)
    mw = body.matrix_world
    me = body.data
    bc = [cov(mw @ v.co) if (mw @ v.co).z > E.z - st["nape"] - 0.03 else 0.0 for v in me.vertices]
    if "hh_scalp" in me.attributes: me.attributes.remove(me.attributes["hh_scalp"])
    at = me.attributes.new("hh_scalp", "FLOAT", "POINT")
    at.data.foreach_set("value", bc)
    scalp = _bvh_world(body)

    # ---- cap = the haired body faces, lifted off the skin (the inner hair mass); roots sampled on it
    bm = bmesh.new(); bm.from_mesh(me); bm.transform(mw)
    bm.verts.ensure_lookup_table()
    keep = {f for f in bm.faces if max(bc[v.index] for v in f.verts) > 0.03}
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f not in keep], context="FACES")
    bmesh.ops.delete(bm, geom=[v for v in bm.verts if not v.link_faces], context="VERTS")
    bm.normal_update()
    vcov = {v: cov(v.co) for v in bm.verts}

    def vol_at(n):
        return st["side_volume"] + (st["volume"] - st["side_volume"]) * _smoothstep(-0.2, 0.85, n.z)

    tris = []
    for f in bm.faces:
        vs = f.verts[:]
        for i in range(1, len(vs) - 1):
            tri = (vs[0], vs[i], vs[i + 1])
            a = (tri[1].co - tri[0].co).cross(tri[2].co - tri[0].co).length * 0.5
            tris.append((tri, a))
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
        return a.co + (b.co - a.co) * r1 + (c.co - a.co) * r2

    top = E.z + fr["top"]
    crown = Vector((C.x, C.y + st["crown_back"], top))
    part_x = C.x + st["part"]

    def scalp_at(p):
        loc, nrm, _, _ = scalp.find_nearest(p)
        if loc is None: return p, (p - C).normalized()
        n = nrm.normalized()
        if n.dot(p - C) < 0: n = -n
        return loc, n

    def field(p, n):
        r = p - crown
        d = r - n * r.dot(n)
        if d.length < 1e-5: d = Vector((0, -1, 0)) - n * (-n.y)
        d.normalize()
        top_w = _smoothstep(0.35, 0.75, n.z)
        if st["bias"] == "fringe":
            front = _smoothstep(0.0, 0.05, crown.y - p.y)
            b = Vector((0.15 if p.x > C.x else -0.15, -1, -0.35)) * (top_w * front)
        elif p.y < crown.y - 0.02 and theta(p) < 70:
            # side part, front half: strands rise off the hairline and sweep across/back (no fringe falling forward)
            sgn = -1.0 if p.x < part_x else 1.0
            fw = Vector((sgn * 1.0, 0.55, 0.65)) if p.x < part_x else Vector((sgn * 0.8, 0.7, 0.2))
            fw = fw - n * fw.dot(n)
            return fw.normalized() if fw.length > 1e-6 else Vector((0, 0, -1))
        else:
            if p.x < part_x: b = Vector((-1.0, 0.35, -0.1)) * top_w     # long side: across to his right, slightly back
            else: b = Vector((1.0, 0.1, -0.5)) * top_w                 # short side of the part: down his left
        d = d + b * 1.2
        d = d - n * d.dot(n)
        return d.normalized() if d.length > 1e-6 else Vector((0, 0, -1))

    def rotate(d, n, deg):
        a = math.radians(deg)
        return (d * math.cos(a) + n.cross(d) * math.sin(a)).normalized()

    out = bmesh.new()
    uvl = out.loops.layers.uv.new("UVMap")
    col = out.loops.layers.color.new("Col")
    vnormals = []

    def add_vert(p, n):
        v = out.verts.new(p); vnormals.append(n.copy()); return v

    def card(root, length, width, off, lift, row, ao0, kind):
        sp, sn = scalp_at(root)
        c0 = cov(sp)
        f0 = field(sp, sn)
        if kind == "fringe":   # comb forward and down the forehead (tangent of -Y on the scalp), slight random sweep
            fw = Vector((rnd.uniform(-0.35, 0.35), -1.0, -0.6)); fw = fw - sn * fw.dot(sn)
            if fw.length > 1e-6: f0 = fw.normalized()
        d = rotate(f0, sn, rnd.uniform(-st["jitter"], st["jitter"]))
        K = 4
        seg = length / K
        pts = [(sp, sn)]
        front = theta(sp) < 42
        allow = st["fringe"] * rnd.uniform(0.25, 1.0) if (st["bias"] == "fringe" and front) else st["overhang"]   # ragged ends
        for k in range(1, K + 1):
            q = pts[-1][0] + d * seg
            sq, nq = scalp_at(q)
            if below(sq) > allow: break         # past the hairline by more than this style lets strands fall
            dn = field(sq, nq)
            d = (d * 0.75 + dn * 0.25); d = (d - nq * d.dot(nq)).normalized()
            pts.append((sq, nq))
        K = len(pts) - 1
        if K < 1: return False
        c = rnd.randrange(8); flip = rnd.random() < 0.5
        x0, y0 = c * CELL_W, row * CELL_H
        g = rnd.random()
        a_card = 1.0 if kind in ("main", "fringe") else min(1.0, 0.35 + c0)
        # volume builds up away from the hairline (full volume at the edge = a raised helmet rim)
        vol = (0.0 if kind == "hairline" else vol_at(sn)) * rnd.uniform(0.75, 1.2) * (0.2 + 0.8 * _smoothstep(0.0, 0.03, -below(sp)))
        lf = lift * (rnd.uniform(0.6, 1.0 + 2.0 * st["spiky"]) if st["spiky"] else 1.0)
        prev = None; hmax = 0.0
        for k, (sq, nq) in enumerate(pts):
            t = k / K
            h = off + vol * (1 - 0.3 * t) + lf * t * t
            if below(sq) > 0: h = max(h, hmax * 0.8)         # hanging over the skin: don't flatten onto it
            hmax = max(hmax, h)
            base = sq + nq * h
            dirk = (pts[min(k + 1, K)][0] - pts[max(k - 1, 0)][0])
            side = nq.cross(dirk).normalized() * (width * 0.5 * (1 - 0.25 * t))
            vl, vr = add_vert(base - side, nq), add_vert(base + side, nq)
            if prev:
                f = out.faces.new((prev[0], prev[1], vr, vl))
                f.normal_update()
                if f.normal.dot(nq) < 0: f.normal_flip()
                tp = (k - 1) / K
                for loop in f.loops:
                    tt = tp if loop.vert in prev else t
                    uu = 0.0 if loop.vert in (prev[0], vl) else 1.0
                    if flip: uu = 1 - uu
                    loop[uvl].uv = ((x0 + 2 + uu * (CELL_W - 4)) / TEX, 1 - (y0 + 2 + tt * (CELL_H - 6)) / TEX)
                    ao = ao0 + (1 - ao0) * min(1.0, tt / 0.6)
                    loop[col] = (ao, g, 0.0, a_card)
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
            if any((q - p).length < rmin for dx in (-1, 0, 1) for dy in (-1, 0, 1) for dz in (-1, 0, 1)
                   for q in grid.get((key[0] + dx, key[1] + dy, key[2] + dz), ())):
                continue
            grid.setdefault(key, []).append(p); got.append(p)
        return got

    ncards = 0
    for li, (count, lr, wr, off, lift, row) in enumerate(st["layers"]):
        area_per = total / max(1, count)
        for p in roots(count, math.sqrt(area_per) * 0.6, lambda p: cov(p) >= 0.9):
            ncards += bool(card(p, rnd.uniform(*lr), rnd.uniform(*wr), off, lift, row, 0.42 if li == 0 else 0.68, "main"))
    if st.get("fringe_cards"):
        fc, flr, fwr, depth = st["fringe_cards"]
        for p in roots(fc, 0.006, lambda p: cov(p) >= 0.9 and theta(p) < 48 and -depth < below(p)):
            ncards += bool(card(p, rnd.uniform(*flr), rnd.uniform(*fwr), 0.004, 0.006, rnd.randrange(2), 0.6, "fringe"))
    hcount, hlr, hwr = st["hairline"]
    for p in roots(hcount, 0.0055, lambda p: 0.3 <= cov(p) < 0.9):
        ncards += bool(card(p, rnd.uniform(*hlr), rnd.uniform(*hwr), 0.0008, 0.0015, 1, 0.75, "hairline"))

    # ---- cap mesh: decimate if dense, lift, radial UVs into the strand patch, vertex alpha = coverage
    for v in bm.verts:
        n = v.normal
        v.co += n * (0.0012 + 0.45 * vol_at(n) * _smoothstep(0.0, 0.03, -below(v.co)))   # flush with the skin at the hairline
    if len(bm.faces) > 900:
        bmesh.ops.triangulate(bm, faces=bm.faces)
    cu = bm.loops.layers.uv.get("UVMap") or bm.loops.layers.uv.new("UVMap")
    for lay in [l for l in bm.loops.layers.uv.values() if l.name != "UVMap"]: bm.loops.layers.uv.remove(lay)
    for lay in list(bm.loops.layers.color.values()): bm.loops.layers.color.remove(lay)
    cc = bm.loops.layers.color.new("Col")
    amax = max((v.co - C).angle(Vector((0, 0, 1))) for v in bm.verts)
    for f in bm.faces:
        us = []
        for loop in f.loops:
            r = loop.vert.co - C
            us.append((math.atan2(r.x, -r.y) / (2 * math.pi) + 0.5) % 1.0)
        umax = max(us)
        for loop, u in zip(f.loops, us):
            if umax - u > 0.5: u += 1.0
            v = 1.0 - (loop.vert.co - C).angle(Vector((0, 0, 1))) / amax
            loop[cu].uv = ((2 + u * 0.94 * (TEX - 4)) / TEX, (2 + v * (PATCH_ROWS - 4)) / TEX)
            loop[cc] = (0.45, 0.5, 0.0, vcov[loop.vert] if loop.vert in vcov else 1.0)
    cap_normals = [v.normal.copy() for v in bm.verts]
    me_cap = bpy.data.meshes.new("cap_tmp"); bm.to_mesh(me_cap); bm.free()
    out_me = bpy.data.meshes.new(hair.data.name + "_cards")
    out.normal_update(); out.to_mesh(out_me); out.free()
    tmp = bmesh.new(); tmp.from_mesh(out_me); tmp.from_mesh(me_cap)
    tmp.to_mesh(out_me); tmp.free()
    bpy.data.meshes.remove(me_cap)
    out_me.materials.clear()
    for m in hair.data.materials: out_me.materials.append(m)
    for nm in [a.name for a in out_me.attributes if a.name == "hh_scalp" or a.name.startswith("hhx_")]:
        out_me.attributes.remove(out_me.attributes[nm])
    nrm = vnormals + cap_normals
    out_me.normals_split_custom_set_from_vertices([n.normalized() for n in nrm[:len(out_me.vertices)]])
    for poly in out_me.polygons: poly.use_smooth = True
    try: out_me.color_attributes.active_color = out_me.color_attributes["Col"]
    except Exception: pass
    new = bpy.data.objects.new(hair.name, out_me)
    for c in hair.users_collection: c.objects.link(new)
    new.matrix_world = hair.matrix_world.copy()
    out_me.transform(new.matrix_world.inverted())
    new.parent = hair.parent; new.matrix_world = hair.matrix_world.copy()
    g = new.vertex_groups.new(name="head"); g.add(list(range(len(out_me.vertices))), 1.0, "REPLACE")
    am = new.modifiers.new("Armature", "ARMATURE"); am.object = hair.find_armature() or hair.parent
    name = hair.name
    bpy.data.objects.remove(hair, do_unlink=True)
    new.name = name
    new["hh_card_verts"] = len(vnormals)
    log(f"scalp hair '{style}': {ncards} cards, {sum(len(p.vertices) - 2 for p in out_me.polygons)} tris")
    return new
