"""Hollow Hours - Car Park shared Blender helpers (owner: carpark-art).

Imports build_alley (visuals, read-only) for its Builder / box / bbox / tube / cylinder helpers and city buildings,
and adds the car park's own materials:
  CP_Palette  plain-colour swatches (art/generated/carpark/cp_palette*.png) incl. emissive lamps and car paints
  CP_Atlas    signs / machines / floor paint (cp_atlas*.png)
  CP_Car      car parts: lamps, plates, grilles, rims, liveries (cp_car*.png)
  CP_Floor    deck concrete (Poly Haven garage_floor), CP_Concrete walls / columns / soffits (concrete_slab_wall),
  CP_Ramp     ramp concrete (garage_floor, darker), CP_Decal multiply decals (cp_decals_diff.png),
  CP_Mesh     welded steel mesh panels (alpha cut-out, URP Lit)
Visuals' M_* materials are used unchanged for the surrounding city.
"""
import json, math, os, random, sys
from mathutils import Vector, Matrix

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import build_alley as BA

ROOT = os.path.dirname(os.path.dirname(HERE))
GEN = os.path.join(ROOT, "art", "generated", "carpark")
EXPORT = os.path.join(ROOT, "art", "export", "carpark")

CPPAL = json.load(open(os.path.join(GEN, "cp_palette.json"), encoding="utf-8"))
PAL_PROPS = CPPAL.pop("_props")
PAL_EMIS_SCALE = CPPAL.pop("_emis_scale")
ATL = json.load(open(os.path.join(GEN, "cp_atlas.json"), encoding="utf-8"))
CAR = json.load(open(os.path.join(GEN, "cp_car.json"), encoding="utf-8"))
DEC = json.load(open(os.path.join(GEN, "cp_decals.json"), encoding="utf-8"))

# material definitions for previews + vertex masks (grime / rust susceptibility, tiling)
BA.MATDEF.setdefault("CP_Floor", {"tex": "garage_floor", "tile": 4.0, "wet": 1.0, "porosity": 0.6, "grime": 0.55, "puddles": 1.0})
BA.MATDEF.setdefault("CP_Ramp", {"tex": "garage_floor", "tile": 3.0, "wet": 1.0, "porosity": 0.6, "grime": 0.7, "puddles": 0.6, "tint": [0.72, 0.72, 0.72]})
BA.MATDEF.setdefault("CP_Concrete", {"tex": "concrete_slab_wall", "tile": 3.0, "wet": 0.6, "porosity": 0.7, "grime": 0.8})
BA.MATDEF.setdefault("CP_Mesh", {"color": [0.5, 0.52, 0.52], "metal": 0.8, "rough": 0.5, "grime": 0.3, "rust": 0.4})
for k, p in PAL_PROPS.items():
    BA.MATDEF.setdefault(k, {"color": p["rgb"], "metal": p["metal"], "rough": p["rough"], "porosity": p["porosity"],
                             "grime": 0.25 if k.startswith("car_") else 0.6,
                             "rust": 0.5 if k in ("cp_galv", "cp_steel_dark", "cp_door_steel", "cp_paint_yellow", "cp_paint_grey") else 0.0})
for k in ("CP_Atlas", "CP_Car", "CP_Palette", "CP_Decal"):
    BA.MATDEF.setdefault(k, {"grime": 0.4, "rust": 0.2})


class CB(BA.Builder):
    """Builder that maps car park palette names onto CP_Palette (UV = swatch centre)."""
    def face(self, pts, mat, uvs=None, col=None, wear=False):
        if mat in CPPAL:
            d = BA.mdef(mat)
            if col is None:
                g = min(1.0, BA.CTX["grime"] * d.get("grime", 0.5))
                ru = BA.CTX["rust"] * d.get("rust", 0.0)
                if wear and d.get("rust", 0) > 0:
                    ru = max(ru, 0.55 + 0.45 * d.get("rust", 0))
                col = (g, 0.0, min(1.0, ru), 1.0)
            BA.Builder.face(self, pts, "CP_Palette", [tuple(CPPAL[mat])] * len(pts), col, wear)
            return
        BA.Builder.face(self, pts, mat, uvs, col, wear)


def rect(name):
    if name in ATL:
        return ATL[name]["rect"]
    return CAR[name]["rect"]


def atlas_of(name):
    return "CP_Atlas" if name in ATL else "CP_Car"


def aquad(B, p0, p1, p2, p3, name, col=None, flip=False):
    """Quad p0..p3 (CCW from the front) mapped onto an atlas cell: p0 -> (u0, v0) bottom-left ... p2 top-right."""
    u0, v0, u1, v1 = rect(name)
    if flip:
        u0, u1 = u1, u0
    B.face([tuple(p0), tuple(p1), tuple(p2), tuple(p3)], atlas_of(name), [(u0, v0), (u1, v0), (u1, v1), (u0, v1)], col)


def panel_quad(B, c, n, up, w, h, name, off=0.004, col=None, flip=False):
    """Atlas quad centred at c, facing n (outward), up vector, size w x h, pushed off the surface by off."""
    c, n, up = Vector(c), Vector(n).normalized(), Vector(up).normalized()
    right = up.cross(n).normalized()
    c = c + n * off
    p = [c - right * w / 2 - up * h / 2, c + right * w / 2 - up * h / 2, c + right * w / 2 + up * h / 2, c - right * w / 2 + up * h / 2]
    aquad(B, *p, name, col=col, flip=flip)


def ndecal(B, c, n, up, w, h, name, strength=1.0, off=0.005):
    """Multiply decal quad (CP_Decal) facing n."""
    c, n, up = Vector(c), Vector(n).normalized(), Vector(up).normalized()
    right = up.cross(n).normalized()
    c = c + n * off
    p = [c - right * w / 2 - up * h / 2, c + right * w / 2 - up * h / 2, c + right * w / 2 + up * h / 2, c - right * w / 2 + up * h / 2]
    u0, v0, u1, v1 = DEC[name]["rect"]
    B.face([tuple(q) for q in p], "CP_Decal", [(u0, v0), (u1, v0), (u1, v1), (u0, v1)], (strength, 0, 0, 1))


def cyl_axis(B, a, b, r, mat, segs=10, caps=True, cap_mat=None):
    """Cylinder between points a and b (any direction)."""
    a, b = Vector(a), Vector(b)
    d = (b - a).normalized()
    u = d.cross(Vector((0, 0, 1))) if abs(d.z) < 0.9 else d.cross(Vector((1, 0, 0)))
    u.normalize(); w = d.cross(u)
    ring = [u * math.cos(2 * math.pi * i / segs) + w * math.sin(2 * math.pi * i / segs) for i in range(segs)]
    for i in range(segs):
        j = (i + 1) % segs
        B.face([tuple(a + ring[i] * r), tuple(a + ring[j] * r), tuple(b + ring[j] * r), tuple(b + ring[i] * r)], mat)
    if caps:
        B.face([tuple(b + ring[i] * r) for i in range(segs)], cap_mat or mat)
        B.face([tuple(a + ring[i] * r) for i in reversed(range(segs))], cap_mat or mat)


def oface(B, pts, mat, out, uvs=None, col=None):
    """Face oriented so its normal points along out (Newell normal)."""
    pts = [Vector(p) for p in pts]
    g = Vector((0, 0, 0))
    for i in range(len(pts)):
        a, b = pts[i], pts[(i + 1) % len(pts)]
        g += Vector(((a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y)))
    if g.dot(Vector(out)) < 0:
        pts = pts[::-1]
        if uvs is not None:
            uvs = list(uvs)[::-1]
    B.face([tuple(p) for p in pts], mat, uvs, col)


def b2u(p):
    """Blender (x, y, z) -> Unity (x, y, z) for this project's FBX settings + the 180 deg root fix: (x, z, y)."""
    return [round(p[0], 4), round(p[2], 4), round(p[1], 4)]
