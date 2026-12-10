"""Hollow Hours - Car Park procedural cars (owner: carpark-art).

build_car(kind, seed, lod, ...) emits one car into a CB builder in CAR-LOCAL Blender coordinates:
  origin = ground centre of the footprint, +Y = car front, +X = car right, +Z up (Unity: +Z front, +X right).
The body is a lofted shell: ~30-40 stations along the length, an 11-point half section (sill, door, shoulder, glass,
roof) mirrored, so hoods, windscreens, roofs and tumblehome come out of one consistent grid. Wheel arches lift the
sill; liners close them. Details (LOD0 only): lamps / grille / plates (CP_Car atlas), mirrors, handles, door seams,
wipers, roof rails, taxi andon, courier livery. LOD1 = the same shell on ~12 stations, simple wheels.
Kinds: kei (tall kei wagon), hatch, sedan, minivan, van (cab-over delivery van), taxi. covered=True -> fabric cover.
"""
import math, random
from mathutils import Vector
import carpark_common as C
import build_alley as BA

# ---------------------------------------------------------------- type table
# L length, W width, r wheel radius, wb wheelbase, fo front overhang (front axle to front), clr clearance,
# top: (y, z) roof / hood / trunk keypoints rear -> front; belt: (y, z); zones: (y0, y1, kind) rear -> front;
# pillars: y of B (and C) pillars; round: plan-view corner radius
TYPES = {
    "sedan": dict(L=4.70, W=1.78, r=0.325, wb=2.80, fo=0.95, clr=0.16, round=0.12,
                  top=[(0, 0.80), (0.10, 0.99), (0.55, 1.03), (1.00, 1.05), (1.62, 1.41), (2.90, 1.445), (3.55, 1.05), (4.55, 0.88), (4.70, 0.72)],
                  belt=[(0, 0.80), (0.5, 0.99), (4.0, 0.95), (4.70, 0.74)],
                  zones=[(0, 1.0, "trunk"), (1.0, 1.62, "rw"), (1.62, 2.90, "cabin"), (2.90, 3.55, "ws"), (3.55, 4.70, "hood")],
                  pillars=[2.30], heads=2, tails=2, grille=0, rims=(0, 3)),
    "taxi": dict(L=4.69, W=1.70, r=0.31, wb=2.68, fo=0.92, clr=0.17, round=0.07,
                 top=[(0, 0.84), (0.08, 1.0), (0.95, 1.04), (1.50, 1.45), (2.95, 1.48), (3.62, 1.04), (4.55, 0.90), (4.69, 0.74)],
                 belt=[(0, 0.84), (0.4, 0.98), (4.2, 0.95), (4.69, 0.76)],
                 zones=[(0, 0.95, "trunk"), (0.95, 1.50, "rw"), (1.50, 2.95, "cabin"), (2.95, 3.62, "ws"), (3.62, 4.69, "hood")],
                 pillars=[2.25], heads=1, tails=0, grille=1, rims=(2,)),
    "hatch": dict(L=3.99, W=1.70, r=0.30, wb=2.55, fo=0.82, clr=0.15, round=0.14,
                  top=[(0, 0.92), (0.10, 1.04), (0.38, 1.48), (2.35, 1.52), (3.05, 1.00), (3.88, 0.84), (3.99, 0.70)],
                  belt=[(0, 0.92), (0.4, 1.0), (3.4, 0.94), (3.99, 0.72)],
                  zones=[(0, 0.10, "trunk"), (0.10, 0.38, "rw"), (0.38, 2.35, "cabin"), (2.35, 3.05, "ws"), (3.05, 3.99, "hood")],
                  pillars=[1.60], heads=2, tails=1, grille=2, rims=(0, 2, 3)),
    "kei": dict(L=3.395, W=1.475, r=0.28, wb=2.52, fo=0.50, clr=0.15, round=0.10,
                top=[(0, 0.96), (0.05, 1.02), (0.12, 1.66), (2.55, 1.71), (2.97, 1.02), (3.30, 0.88), (3.395, 0.72)],
                belt=[(0, 0.96), (0.3, 1.0), (2.9, 0.98), (3.395, 0.74)],
                zones=[(0, 0.05, "trunk"), (0.05, 0.12, "rw"), (0.12, 2.55, "cabin"), (2.55, 2.97, "ws"), (2.97, 3.395, "hood")],
                pillars=[1.55], heads=0, tails=3, grille=3, rims=(1, 2)),
    "minivan": dict(L=4.69, W=1.73, r=0.31, wb=2.85, fo=0.86, clr=0.16, round=0.12,
                    top=[(0, 0.98), (0.06, 1.08), (0.20, 1.84), (3.25, 1.86), (3.95, 1.10), (4.58, 0.95), (4.69, 0.78)],
                    belt=[(0, 0.98), (0.4, 1.02), (3.8, 1.0), (4.69, 0.80)],
                    zones=[(0, 0.06, "trunk"), (0.06, 0.20, "rw"), (0.20, 3.25, "cabin"), (3.25, 3.95, "ws"), (3.95, 4.69, "hood")],
                    pillars=[1.12, 2.55], heads=3, tails=3, grille=1, rims=(0, 3)),
    "van": dict(L=4.695, W=1.695, r=0.31, wb=2.57, fo=0.62, clr=0.19, round=0.06,
                top=[(0, 1.00), (0.03, 1.95), (4.22, 1.98), (4.56, 1.14), (4.695, 0.98)],
                belt=[(0, 1.0), (0.5, 1.08), (4.0, 1.10), (4.695, 0.92)],
                zones=[(0, 0.03, "rw"), (0.03, 3.45, "panel"), (3.45, 4.22, "cabin"), (4.22, 4.56, "ws"), (4.56, 4.695, "hood")],
                pillars=[], heads=1, tails=0, grille=0, rims=(1,)),
}

PAINTS = {
    "sedan": ["car_white", "car_pearl", "car_pearl", "car_silver", "car_black", "car_black", "car_gunmetal", "car_navy", "car_wine"],
    "hatch": ["car_white", "car_silver", "car_red", "car_navy", "car_sky", "car_gunmetal", "car_brown"],
    "kei": ["car_white", "car_mint", "car_cream", "car_sky", "car_red", "car_brown", "car_pearl", "car_silver"],
    "minivan": ["car_pearl", "car_white", "car_black", "car_silver", "car_gunmetal", "car_navy"],
    "van": ["car_white", "car_white"],
    "taxi": ["car_taxi_green"],
}


def lerp_pts(pts, y):
    if y <= pts[0][0]:
        return pts[0][1]
    for (y0, z0), (y1, z1) in zip(pts, pts[1:]):
        if y <= y1:
            t = (y - y0) / max(1e-6, y1 - y0)
            return z0 + (z1 - z0) * t
    return pts[-1][1]


class Shape:
    def __init__(self, kind, covered=False):
        self.kind = kind
        t = TYPES[kind]
        self.t = t
        self.L, self.W, self.r, self.clr = t["L"], t["W"], t["r"], t["clr"]
        self.ya_f = t["L"] - t["fo"]
        self.ya_r = self.ya_f - t["wb"]
        self.R = self.r + 0.035          # arch radius
        self.covered = covered

    def hw(self, y):
        d = min(y, self.L - y)
        cr = self.t["round"]
        k = max(0.0, 1 - d / 0.38)
        return self.W / 2 - cr * k * k

    def bottom(self, y):
        z = self.clr
        if self.covered:
            return max(z, 0.30)
        for ya in (self.ya_r, self.ya_f):
            dy = y - ya
            if abs(dy) < self.R:
                z = max(z, self.r + math.sqrt(self.R * self.R - dy * dy) * 0.92)
        # bumpers sit a little higher at the ends
        d = min(y, self.L - y)
        if d < 0.25:
            z = max(z, self.clr + 0.08 * (1 - d / 0.25))
        return z

    def zone(self, y):
        for y0, y1, k in self.t["zones"]:
            if y0 - 1e-6 <= y <= y1 + 1e-6:
                return k
        return "hood"

    def section(self, y):
        hw, zb, zt, z0 = self.hw(y), lerp_pts(self.t["belt"], y), lerp_pts(self.t["top"], y), self.bottom(y)
        cab = zt - zb > 0.14
        z2 = min(z0 + 0.09, zb - 0.16)
        z3 = max(z2 + 0.04, zb - 0.30)
        if z3 > zb - 0.07:
            z3 = (z2 + zb) / 2
        pts = [(0.0, z0), (hw * 0.88, z0), (hw * 0.985, z2), (hw, z3), (hw * 0.99, zb - 0.05), (hw * 0.965, zb)]
        if cab:
            tumble = 0.12 * (zt - zb)
            gx = hw * 0.94
            pts += [(gx, zb + 0.025), (gx - tumble, zt - 0.07), (gx - tumble - 0.06, zt - 0.015), (hw * 0.45, zt + 0.02), (0.0, zt + 0.03)]
        else:
            ht = max(zt, zb + 0.012)
            pts += [(hw * 0.95, zb + 0.006), (hw * 0.92, (zb + ht) / 2 + 0.004), (hw * 0.86, ht), (hw * 0.45, ht + 0.018), (0.0, ht + 0.024)]
        return pts

    def stations(self, lod):
        t = self.t
        L = self.L
        ys = {0.0, L}
        for y0, y1, k in t["zones"]:
            ys.add(y0); ys.add(y1)
        if lod == 0:
            ys |= {0.03, 0.12, 0.25, L - 0.03, L - 0.12, L - 0.25}
            for y, _ in t["top"]:
                ys.add(y)
            for ya in (self.ya_r, self.ya_f):
                if not self.covered:
                    for f in (-1.0, -0.8, -0.55, -0.25, 0.0, 0.25, 0.55, 0.8, 1.0):
                        ys.add(ya + f * self.R)
            for p in t["pillars"]:
                ys.add(p - 0.05); ys.add(p + 0.05)
            y = 0.0
            while y < L:
                ys.add(y); y += 0.32
        else:
            ys |= {0.06, L - 0.06}
            for ya in (self.ya_r, self.ya_f):
                if not self.covered:
                    for f in (-1.0, 0.0, 1.0):
                        ys.add(ya + f * self.R)
        ys = sorted(y for y in ys if 0 <= y <= L)
        out = []
        for y in ys:
            if not out or y - out[-1] > 0.025:
                out.append(y)
        if out[-1] < L - 1e-6:
            out[-1] = L
        return out


def body_mats(sh, zone, k, ym, paint, upper, trim):
    """Material for band k (between section points k and k+1) in a segment of the given zone."""
    if sh.covered:
        return paint
    if k <= 1:
        return "car_under"
    if k == 2:
        return trim if sh.kind in ("van", "kei") else paint
    if k in (3, 4):
        return paint
    if k == 5:
        return upper if zone in ("cabin", "ws", "rw", "panel") else paint
    pillar = any(abs(ym - p) < 0.05 for p in sh.t["pillars"])
    if zone == "cabin":
        if k == 6:
            return "car_trim" if pillar else "car_glass"
        return upper
    if zone == "ws":
        return upper if k in (6, 7) else "car_glass"
    if zone == "rw":
        return upper if k in (6, 7) else "car_glass"
    if zone == "panel":
        return upper
    return paint


def build_car(B, kind, seed, lod=0, covered=False, paint=None, plate=0, hazard=None):
    """Emit a car into builder B (car-local). Returns info dict (dims, alarm / boot positions, collider boxes)."""
    r = random.Random(seed)
    sh = Shape(kind, covered)
    t = sh.t
    L = sh.L
    if covered:
        paint = upper = trim = r.choice(["cp_cover", "cp_cover", "cp_cover_b"])
    else:
        paint = paint or r.choice(PAINTS[kind])
        upper = "car_taxi_cream" if kind == "taxi" else paint
        if kind == "kei" and r.random() < 0.3:
            upper = paint  # (two-tone roofs below)
        trim = "car_trim"
    roof2 = "car_white" if (kind == "kei" and r.random() < 0.3 and paint != "car_white") else None
    y_off = -L / 2       # car-local: origin at the footprint centre
    jit = random.Random(seed * 7 + 1)

    def P(u, z, y, side=1):
        if covered:   # fabric wrinkles
            j = 0.012 * math.sin(y * 9.0 + z * 7.0 + seed) + 0.008 * math.sin(y * 23 + seed * 3)
            u = u + 0.03 + j
            z = z + 0.02 + (0.006 * math.sin(u * 30 + y * 11) if z > 0.9 else 0)
        return Vector((side * u, y + y_off, z))

    st = sh.stations(lod)
    secs = [sh.section(y) for y in st]
    BA.CTX["grime"] = r.uniform(0.25, 0.75) if not covered else 0.9
    BA.CTX["rust"] = 0.2
    for i in range(len(st) - 1):
        y0, y1 = st[i], st[i + 1]
        ym = (y0 + y1) / 2
        zone = sh.zone(ym)
        s0, s1 = secs[i], secs[i + 1]
        for k in range(10):
            m = body_mats(sh, zone, k, ym, paint, upper, trim)
            if roof2 and zone == "cabin" and k >= 8:
                m = roof2
            for side in (1, -1):
                q = [P(*s0[k], y0, side), P(*s1[k], y1, side), P(*s1[k + 1], y1, side), P(*s0[k + 1], y0, side)]
                if side < 0:
                    q = q[::-1]
                B.face([tuple(p) for p in q], m, wear=False)
    # end caps
    for idx, out in ((0, -1), (len(st) - 1, 1)):
        s = secs[idx]; y = st[idx]
        loop = [P(*s[k], y, 1) for k in range(11)] + [P(*s[k], y, -1) for k in range(9, 0, -1)]
        C.oface(B, loop, paint if not covered else paint, (0, out, 0))

    # wheels (+ arch liners)
    tyre_w = 0.19 if kind != "kei" else 0.155
    segs = 16 if lod == 0 else 8
    rim_key = f"rim_{r.choice(t['rims'])}"
    wheel_tris_mat = "car_tyre"
    for ya in (sh.ya_r, sh.ya_f):
        for side in (1, -1):
            hw = sh.hw(ya)
            xo = side * (hw - 0.035)
            xi = side * (hw - 0.035 - tyre_w)
            yc = ya + y_off
            ring_o = [Vector((xo, yc + sh.r * math.cos(2 * math.pi * k / segs), sh.r + sh.r * math.sin(2 * math.pi * k / segs))) for k in range(segs)]
            ring_i = [Vector((xi, p.y, p.z)) for p in ring_o]
            for k in range(segs):
                k2 = (k + 1) % segs
                C.oface(B, [ring_o[k], ring_o[k2], ring_i[k2], ring_i[k]], wheel_tris_mat,
                        Vector((0, ring_o[k].y - yc, ring_o[k].z - sh.r)) + Vector((0, ring_o[k2].y - yc, ring_o[k2].z - sh.r)))
            if covered and lod > 0:
                continue
            # outer sidewall ring + rim disc mapped onto the rim atlas cell (cell includes the tyre ring)
            u0, v0, u1, v1 = C.rect(rim_key)
            cu, cv, ru, rv = (u0 + u1) / 2, (v0 + v1) / 2, (u1 - u0) / 2, (v1 - v0) / 2
            xr = side * (hw - 0.035 + 0.004)
            pts, uvs = [], []
            for k in range(segs):
                a = 2 * math.pi * k / segs
                pts.append(Vector((xr, yc + sh.r * math.cos(a), sh.r + sh.r * math.sin(a))))
                uvs.append((cu + ru * math.cos(a) * (1 if side > 0 else -1), cv + rv * math.sin(a)))
            C.oface(B, pts, "CP_Car", (side, 0, 0), uvs)
        if not covered:
            # liner: dark inner wall + top so you never see through the arch
            hw = sh.hw(ya)
            for side in (1, -1):
                xl = side * (hw - 0.26)
                z_top = sh.bottom(ya)
                C.oface(B, [(xl, ya + y_off - sh.R, 0.08), (xl, ya + y_off + sh.R, 0.08), (xl, ya + y_off + sh.R, z_top), (xl, ya + y_off - sh.R, z_top)],
                        "car_under", (side, 0, 0))
    info = {"kind": kind, "L": L, "W": sh.W, "H": max(z for _, z in t["top"]) + 0.03, "paint": paint,
            "belt": lerp_pts(t["belt"], L * 0.5)}
    ws = [z for z in t["zones"] if z[2] == "ws"][0]
    zb_ws = lerp_pts(t["belt"], ws[0])
    info["alarm"] = (0.0, ws[0] - 0.30 + y_off, zb_ws + 0.06)
    info["boot"] = (0.0, y_off - 0.02, lerp_pts(t["belt"], 0.0) - 0.05)
    info["boxes"] = [((0.0, 0.0, (sh.clr + info["belt"]) / 2 + 0.05), (sh.W, L, info["belt"] - sh.clr + 0.1)),
                     ((0.0, (t["zones"][1][0] + ws[1]) / 2 + y_off, (info["belt"] + info["H"]) / 2), (sh.W * 0.86, ws[1] - t["zones"][1][0], info["H"] - info["belt"]))]
    if lod > 0 or covered:
        return info

    # ---------------------------------------------------------------- details (LOD0)
    yf, yr = L + y_off, y_off
    zf, zr = lerp_pts(t["top"], L), lerp_pts(t["top"], 0)
    hwf, hwr = sh.hw(L), sh.hw(0)
    zbf = sh.bottom(L)
    # front: headlights (mirrored), grille, plate, lower intake
    hl = f"head_{t['heads']}"
    lw, lh = min(0.42, hwf * 0.42), 0.14
    for side in (1, -1):
        cx = side * (hwf - lw / 2 - 0.03)
        C.panel_quad(B, (cx, yf, zf - lh / 2 - 0.035), (0, 1, 0), (0, 0, 1), lw, lh, hl, off=0.004, flip=side < 0)
    gw = hwf * 2 - 2 * lw - 0.14
    if kind != "van":
        C.panel_quad(B, (0, yf, zf - 0.11), (0, 1, 0), (0, 0, 1), max(0.3, gw), 0.12, f"grille_{t['grille']}", off=0.004)
    else:
        C.panel_quad(B, (0, yf, zf - 0.16), (0, 1, 0), (0, 0, 1), 1.0, 0.16, "grille_0", off=0.004)
    pk = f"plate_{plate % 60:02d}"
    zp = zbf + 0.13
    C.panel_quad(B, (0, yf, zp), (0, 1, 0), (0, 0, 1), 0.33, 0.165, pk, off=0.012)
    B.face([(-0.35, yf + 0.003, zbf + 0.02), (0.35, yf + 0.003, zbf + 0.02), (0.35, yf + 0.003, zbf + 0.05), (-0.35, yf + 0.003, zbf + 0.05)], "car_trim")
    # rear: tail lamps (mirrored), plate, garnish
    tl = f"tail_{t['tails']}"
    tw_, th_ = min(0.32, hwr * 0.36), 0.16
    zt_lamp = zr - th_ / 2 - 0.03 if kind not in ("minivan", "kei", "van") else min(zr, 1.0) - th_ / 2 - 0.02
    for side in (1, -1):
        cx = side * (hwr - tw_ / 2 - 0.03)
        C.panel_quad(B, (cx, yr, zt_lamp), (0, -1, 0), (0, 0, 1), tw_, th_, tl, off=0.004, flip=side > 0)
    C.panel_quad(B, (0, yr, zt_lamp - 0.2), (0, -1, 0), (0, 0, 1), 0.33, 0.165, pk, off=0.012)
    if kind in ("van", "minivan", "kei", "hatch"):
        # tall rear: rear window on the cap (between the lamps and the roof)
        zg0 = lerp_pts(t["belt"], 0) + 0.06
        zg1 = lerp_pts(t["top"], 0.12) - 0.12
        if zg1 - zg0 > 0.2 and kind == "van":
            gw2 = hwr * 2 - 0.3
            B.face([(gw2 / 2, yr - 0.004, zg0), (-gw2 / 2, yr - 0.004, zg0), (-gw2 / 2, yr - 0.004, zg1), (gw2 / 2, yr - 0.004, zg1)], "car_glass")
            B.face([(0.006, yr - 0.006, 0.25), (-0.006, yr - 0.006, 0.25), (-0.006, yr - 0.006, zg1 + 0.08), (0.006, yr - 0.006, zg1 + 0.08)], "car_trim")
    # mirrors, handles, door seams, wipers
    ws0 = ws[0]
    zb0 = lerp_pts(t["belt"], ws0)
    for side in (1, -1):
        hwm = sh.hw(ws0)
        x0, x1 = side * (hwm - 0.02), side * (hwm + 0.17)
        BA.bbox(B, min(x0, x1), max(x0, x1), ws0 - 0.22 + y_off, ws0 - 0.08 + y_off, zb0 + 0.04, zb0 + 0.17, upper, bev=0.02)
        B.face([(x1 + side * 0.001, ws0 - 0.215 + y_off, zb0 + 0.05), (x1 + side * 0.001, ws0 - 0.085 + y_off, zb0 + 0.05),
                (x1 + side * 0.001, ws0 - 0.085 + y_off, zb0 + 0.16), (x1 + side * 0.001, ws0 - 0.215 + y_off, zb0 + 0.16)][::(1 if side > 0 else -1)], "car_glass")
    cab = [z for z in t["zones"] if z[2] == "cabin"][0]
    seams = [ws0 - 0.05]
    seams += [p for p in t["pillars"]]
    seams.append(cab[0] + 0.1 if kind != "van" else cab[0] + 0.02)
    for side in (1, -1):
        for ys in seams:
            s = sh.section(ys)
            for k in range(2, 6):
                a, b = s[k], s[k + 1]
                q = [P(a[0] + 0.003, a[1], ys - 0.005, side), P(a[0] + 0.003, a[1], ys + 0.005, side),
                     P(b[0] + 0.003, b[1], ys + 0.005, side), P(b[0] + 0.003, b[1], ys - 0.005, side)]
                if side < 0:
                    q = q[::-1]
                B.face([tuple(p) for p in q], "car_trim")
        # handles just behind each seam except the rearmost
        for ys in seams[:-1]:
            yh = ys - 0.16
            s = sh.section(yh)
            u, z = s[4][0] + 0.006, s[4][1] - 0.06
            q = [P(u, z - 0.018, yh - 0.09, side), P(u, z - 0.018, yh + 0.09, side), P(u, z + 0.018, yh + 0.09, side), P(u, z + 0.018, yh - 0.09, side)]
            if side < 0:
                q = q[::-1]
            B.face([tuple(p) for p in q], "car_chrome" if kind in ("sedan", "taxi") else upper)
        # side marker (amber) on the front fender
        yfm = sh.ya_f + sh.R + 0.05
        if yfm < L - 0.2:
            s = sh.section(yfm)
            u, z = s[4][0] + 0.004, s[4][1] - 0.05
            q = [P(u, z - 0.02, yfm - 0.04, side), P(u, z - 0.02, yfm + 0.04, side), P(u, z + 0.02, yfm + 0.04, side), P(u, z + 0.02, yfm - 0.04, side)]
            if side < 0:
                q = q[::-1]
            B.face([tuple(p) for p in q], "car_amber_on" if False else "cp_led_amber")
    for xw in (-0.45, 0.12):
        a = Vector((xw, ws0 + 0.05 + y_off, zb0 + 0.03))
        b = Vector((xw + 0.48, ws0 + 0.1 + y_off, zb0 + 0.05))
        BA.box(B, a.x, b.x, a.y, a.y + 0.025, a.z, a.z + 0.02, "car_trim")
    # roof rails (minivan, kei), antenna (sedan), andon (taxi), livery (van)
    ztop = max(z for _, z in t["top"])
    if kind in ("minivan", "kei") and r.random() < 0.6:
        for side in (1, -1):
            xr = side * (sh.hw((cab[0] + cab[1]) / 2) * 0.62)
            BA.box(B, xr - 0.025, xr + 0.025, cab[0] + 0.15 + y_off, cab[1] - 0.15 + y_off, ztop + 0.02, ztop + 0.06, "car_trim")
    if kind == "sedan":
        BA.bbox(B, -0.03, 0.03, cab[0] + 0.05 + y_off, cab[0] + 0.2 + y_off, ztop, ztop + 0.06, upper, bev=0.01)
    if kind == "taxi":
        yc = (cab[0] + cab[1]) / 2 + 0.25 + y_off
        BA.box(B, -0.24, 0.24, yc - 0.09, yc + 0.09, ztop + 0.03, ztop + 0.2, "cp_plastic_white", skip=("-z",))
        for out in (1, -1):
            C.panel_quad(B, (0, yc + out * 0.09, ztop + 0.115), (0, out, 0), (0, 0, 1), 0.46, 0.16, "taxi_andon", off=0.002)
        yv = ws[1] - 0.2 + y_off
        zv = lerp_pts(t["top"], ws[1] - 0.2)
        C.panel_quad(B, (0.42, yv + 0.06, zv + 0.06), (0, 0.45, 1), (0, -1, 0.45), 0.24, 0.09, "taxi_vacant", off=0.006)
    if kind == "van":
        for side in (1, -1):
            ym = 1.75 + y_off
            hwv = sh.hw(1.75)
            C.panel_quad(B, (side * hwv, ym, 1.42), (side, 0, 0), (0, 0, 1), 1.9, 0.48, "van_logo", off=0.006)
        # black bumpers / step
        BA.box(B, -sh.W / 2 + 0.05, sh.W / 2 - 0.05, yr - 0.08, yr + 0.05, 0.28, 0.45, "car_trim")
        BA.box(B, -sh.W / 2 + 0.05, sh.W / 2 - 0.05, yf - 0.05, yf + 0.06, 0.28, 0.48, "car_trim")

    # hazard / alarm lamps: separate emissive mesh, toggled at runtime
    if hazard is not None:
        for side in (1, -1):
            cxf = side * (hwf - 0.06)
            C.panel_quad(hazard, (cxf, yf, zf - lh / 2 - 0.035), (0, 1, 0), (0, 0, 1), 0.1, 0.08, "lamp_amber", off=0.009)
            cxr = side * (hwr - 0.06)
            C.panel_quad(hazard, (cxr, yr, zt_lamp), (0, -1, 0), (0, 0, 1), 0.1, 0.08, "lamp_amber", off=0.009)
            # headlight flash
            cx = side * (hwf - lw / 2 - 0.03)
            hazard.face([(cx - lw * 0.3, yf + 0.008, zf - lh * 0.8), (cx + lw * 0.3, yf + 0.008, zf - lh * 0.8),
                         (cx + lw * 0.3, yf + 0.008, zf - 0.05), (cx - lw * 0.3, yf + 0.008, zf - 0.05)], "car_head_on")
            yfm = sh.ya_f + sh.R + 0.05
            s = sh.section(yfm)
            u, z = s[4][0] + 0.008, s[4][1] - 0.05
            q = [P(u, z - 0.022, yfm - 0.045, side), P(u, z - 0.022, yfm + 0.045, side), P(u, z + 0.022, yfm + 0.045, side), P(u, z + 0.022, yfm - 0.045, side)]
            if side < 0:
                q = q[::-1]
            hazard.face([tuple(p) for p in q], "car_amber_on")
    return info
