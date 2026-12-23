"""Hollow Hours survivors: build game-ready characters with MPFB (MakeHuman for Blender), headless.

Run (through the lock, with the isolated MPFB user folder):
    python -I tools/character/blender_char.py tools/blender/character/build_survivors.py [-- --only kaito,mio] [--no-render]

Per survivor this:
  1. creates the MakeHuman body (East Asian phenotype + face targets), game_engine rig (53 bones, Unity-Humanoid friendly),
     eyes, brows, lashes, hair, clothes and skin (all CC0 / CC-BY assets, see docs/CREDITS.md);
  2. bakes shape keys, removes helper geometry and the body skin hidden under clothes (MakeHuman delete groups);
  3. re-poses arms to a clean T-pose and applies it as the bind pose (best Humanoid retargeting);
  4. packs clothes into ONE 2048 atlas (albedo / normal / mask), eyes+brows+lashes into one 1024 atlas, hair 2048,
     skin 2048 (+ baked AO in the mask) -> 4 materials: Skin, Cloth, Hair, Face;
  5. decimates clothes / hair to the phone budget (<= ~35k triangles total);
  6. splits the skin at the neck: renderer "Body" (body skin + clothes) and renderer "Head" (head skin + face + hair),
     so first person can hide the head (CharacterVisuals.SetFirstPerson);
  7. exports art/character/export/Survivor_XX_<id>.fbx (+ textures in art/character/export/Survivor_XX_<id>/) and
     a JSON with facts for Unity (height, eye position, triangle counts);
  8. renders a Blender preview into art/renders/character/.
"""
import bpy, bmesh, sys, os, json, math, glob, time
from mathutils.bvhtree import BVHTree
import numpy as np
from mathutils import Vector, Matrix, Quaternion
import addon_utils
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hair_cards as HC
import accessories as ACC

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
EXPORT = os.path.join(ROOT, "art", "character", "export")
RENDERS = os.path.join(ROOT, "art", "renders", "character")
os.makedirs(EXPORT, exist_ok=True); os.makedirs(RENDERS, exist_ok=True)

addon_utils.enable("bl_ext.user_default.mpfb", default_set=True, persistent=True)
from bl_ext.user_default.mpfb.services.humanservice import HumanService
from bl_ext.user_default.mpfb.services.locationservice import LocationService

DATA = LocationService.get_user_data()
TRI_BUDGET = 38500          # LOD0 (pass 2: +2.5k for the denser scalp hair; ~39k with accessories, brief: ~40k) (close-ups, the local player); LOD1 ~1/3 of it (see make_lod1)
LOD1_RATIO = 0.3

# ----------------------------------------------------------------------------------------------------------------
# Survivor definitions (wave 3 "quality overhaul", see docs/CHARACTERS.md). age: MakeHuman macro (0.5 = 25 y, 1.0 = 90 y;
# 0.1875 = 11 y). Heights are checked after build. targets: MakeHuman modifier targets; "both-x" = "l-x" + "r-x".
# cloth items: (asset folder, atlas rect x, y, w, h in pixels of the 2048 atlas, recolor, smoothness, metal)
# recolor: None or dict(tint=(r,g,b), amount=0..1, gain=x, gamma=x, normalize=x, only="grey"|"blue"|"red", blue_dark=x)
# accessories: procedural props built by accessories.py into the cloth atlas rect "acc" (bag, glasses, tote, badge)
# hair: MakeHuman hair proxy (+ optional alternative material); hair_cards = (style, seed) replaces it by strand cards
# hair_color: sRGB albedo the hair texture is re-coloured to (keeps strand contrast)
# ----------------------------------------------------------------------------------------------------------------
FACE_TARGETS_COMMON = [("both-eye-height2-decr", 0.10),        # a little less sclera above the iris (pass 2: 0.18 made the eyes small; the lid AO handles the stare)
                       ("mouth-lowerlip-volume-decr", 0.45),   # MakeHuman lips are heavy for East Asian faces (pass 2: 0.25 still over-full)
                       ("mouth-upperlip-volume-decr", 0.30)]
SURVIVORS = [
    dict(index=0, id="kaito", name_en="Kaito Shinohara", name_jp="篠原 海斗",
         blurb="27. Bicycle courier. Knows every back street between Shibuya and Ebisu.",
         phenotype=dict(gender=1.0, age=0.515, muscle=0.62, weight=0.45, height=0.56, proportions=0.75, cupsize=0.5, firmness=0.5),
         targets=FACE_TARGETS_COMMON + [("head-square", 0.3), ("chin-bones-incr", 0.35), ("chin-prominent-incr", 0.25), ("chin-width-incr", 0.3),
                  ("eyebrows-trans-forward", 0.2), ("head-fat-decr", 0.2),
                  ("both-cheek-bones-incr", 0.25), ("both-cheek-volume-decr", 0.3), ("eyebrows-trans-down", 0.25),
                  ("both-eye-epicanthus-in", 0.25), ("nose-scale-horiz-incr", 0.1), ("mouth-scale-horiz-decr", 0.1),
                  ("neck-scale-horiz-incr", 0.2)],
         skin="young_asian_male", skin_tint=(0.98, 0.95, 0.92),
         hair=("short01", None), hair_color=None, hair_cards=("messy", 101),   # CC0 guide (covers the painted stubble hairline)
         brows="eyebrow004", lashes="eyelashes01", eyes="brown",
         # courier: rust-orange hooded shell (sweat jacket re-tinted), charcoal cargo pants, sneakers, messenger bag
         cloth=[("elvs_hooded_sweat_jacket1", (0, 0, 1024, 1024), dict(tint=(0.56, 0.22, 0.07), amount=1.0, normalize=0.8), 0.42, 0.0),
                ("cortu_cargo_pants", (1024, 0, 1024, 1024), dict(tint=(0.13, 0.13, 0.12), amount=1.0), 0.3, 0.0),
                ("punkduck_comfortable_sneakers", (0, 1024, 1024, 512), None, 0.35, 0.0),
                # pass 2: charcoal tee under the open jacket (bare chest + a cut skin edge showed in the neckline)
                ("toigo_basic_tucked_t-shirt", (0, 1536, 1024, 512), dict(tint=(0.075, 0.078, 0.085), amount=1.0, normalize=0.3), 0.25, 0.0)],
         tuck={"toigo_basic_tucked_t-shirt": 0.006},
         acc_rect=(1024, 1024, 1024, 1024), accessories=["messenger_bag"]),
    dict(index=1, id="ren", name_en="Ren Takeda", name_jp="武田 蓮",
         blurb="42. Sales manager. Missed the last train home - the night everyone vanished.",
         phenotype=dict(gender=1.0, age=0.63, muscle=0.5, weight=0.56, height=0.578, proportions=0.6, cupsize=0.5, firmness=0.5),
         targets=FACE_TARGETS_COMMON + [("head-square", 0.35), ("chin-width-incr", 0.25), ("head-age-incr", 0.3),
                  ("both-eye-bag-incr", 0.35), ("mouth-angles-down", 0.2), ("nose-hump-incr", 0.15), ("eyebrows-trans-down", 0.2),
                  ("both-cheek-volume-decr", 0.15), ("both-eye-epicanthus-in", 0.2)],
         skin="middleage_asian_male", skin_tint=(0.97, 0.94, 0.90),
         hair=("short01", None), hair_color=None, hair_cards=("side", 202),   # CC0 guide (culturalibre_hair_02 is AGPL)
         brows="eyebrow008", lashes="eyelashes01", eyes="brown",
         cloth=[("toigo_male_suit_tie_and_jacket", (0, 0, 2048, 1536), None, 0.30, 0.0),
                ("mindfront_shoes_oxford_male", (0, 1536, 1024, 512), None, 0.62, 0.0)],
         acc_rect=(1536, 1536, 512, 512), accessories=["glasses"]),
    dict(index=2, id="mio", name_en="Mio Arakawa", name_jp="荒川 美緒",
         blurb="20. Art student, night shifts at a konbini in Koenji. Quick and quiet.",
         phenotype=dict(gender=0.0, age=0.39, muscle=0.45, weight=0.42, height=0.62, proportions=0.72, cupsize=0.42, firmness=0.6),
         targets=FACE_TARGETS_COMMON + [("head-oval", 0.4), ("chin-width-decr", 0.2), ("nose-scale-horiz-decr", 0.1),
                  ("nose-point-width-decr", 0.15), ("both-eye-epicanthus-in", 0.3), ("both-cheek-volume-incr", 0.1)],
         skin="young_asian_female", skin_tint=(1.0, 0.97, 0.95),
         hair=("toigo_blunt_bob_with_bangs", None), hair_color=(0.075, 0.06, 0.052),
         brows="eyebrow001", brow_body=0.42, lashes="eyelashes02", eyes="brown",
         # art student: oversized mustard knit, indigo jeans, running shoes, paint-smudged canvas tote
         cloth=[("mindfront_knitted_sweater_02", (0, 0, 1024, 1024), dict(tint=(0.52, 0.36, 0.10), amount=1.0, normalize=0.7), 0.2, 0.0),
                ("punkduck_female_tight_jeans", (1024, 0, 1024, 2048), dict(only="blue", tint=(0.20, 0.26, 0.36), amount=0.6), 0.3, 0.0),
                ("punkduck_running_shoes_01", (0, 1024, 1024, 512), None, 0.38, 0.0)],
         acc_rect=(0, 1536, 1024, 512), accessories=["tote"]),
    dict(index=3, id="saki", name_en="Saki Morimoto", name_jp="森本 沙希",
         blurb="34. ER nurse at a Shinjuku hospital, coming off a double shift. Steady hands.",
         phenotype=dict(gender=0.0, age=0.57, muscle=0.5, weight=0.47, height=0.605, proportions=0.7, cupsize=0.5, firmness=0.55),
         targets=FACE_TARGETS_COMMON + [("head-round", 0.15), ("both-cheek-bones-incr", 0.25), ("nose-point-width-decr", 0.1),
                  ("both-eye-bag-incr", 0.2), ("both-eye-epicanthus-in", 0.2), ("chin-prominent-incr", 0.1)],
         skin="middleage_asian_female", skin_tint=(1.0, 0.97, 0.95),
         hair=("elvs_reverse_french_braid_bun", None), hair_color=(0.07, 0.055, 0.048),   # CC-BY Elvaerwyn: tied back for shift work
         brows="eyebrow002", brow_body=0.42, lashes="eyelashes02", eyes="brown",
         cloth=[("mindfront_cardigan_long_open_front", (0, 0, 1024, 2048), dict(tint=(0.075, 0.09, 0.14), amount=1.0, normalize=0.4), 0.28, 0.0),   # flat navy (the knit pattern read as camo)
                ("toigo_basic_tucked_t-shirt", (1024, 0, 1024, 1024), dict(tint=(0.17, 0.38, 0.42), amount=1.0, normalize=0.25), 0.2, 0.0),   # flat scrubs (no print)
                ("mindfront_female_trousers_1", (1024, 1024, 512, 1024), dict(tint=(0.16, 0.36, 0.40), amount=1.0, normalize=0.25), 0.22, 0.0),
                ("punkduck_running_shoes_01", (1536, 1024, 512, 512), dict(tint=(0.60, 0.61, 0.60), amount=1.0, normalize=0.6), 0.35, 0.0)],   # low (the tennis shoes are high-tops: collars poked through the trousers)
         # no occlusion layers: the coat is open at the front, culling under it cut holes in the scrubs; the scrubs
         # are pulled in instead so they don't poke through the coat lapels
         tuck={"toigo_basic_tucked_t-shirt": 0.008}, hair_edge_floor=0.35,   # w14: soft swoop edge (no dark rim line)
         acc_rect=(1536, 1536, 512, 512), accessories=["badge"]),
]

# ARKit face units (faceunits01 pack, CC0, Mika Suominen) baked into blend shapes on the Head mesh. Pairs listed as
# (blend shape name, [units]) - left/right halves merged where the game never needs them apart (saves memory).
FACE_SHAPES = [
    ("Blink_L", ["eyeBlinkLeft"]), ("Blink_R", ["eyeBlinkRight"]),
    ("Squint", ["eyeSquintLeft", "eyeSquintRight"]), ("Wide", ["eyeWideLeft", "eyeWideRight"]),
    ("BrowInnerUp", ["browInnerUp"]), ("BrowDown", ["browDownLeft", "browDownRight"]),
    ("BrowOuterUp", ["browOuterUpLeft", "browOuterUpRight"]),
    ("MouthFrown", ["mouthFrownLeft", "mouthFrownRight"]), ("MouthStretch", ["mouthStretchLeft", "mouthStretchRight"]),
    ("MouthPress", ["mouthPressLeft", "mouthPressRight"]), ("JawOpen", ["jawOpen"]),
    ("NoseSneer", ["noseSneerLeft", "noseSneerRight"]), ("CheekSquint", ["cheekSquintLeft", "cheekSquintRight"]),
    ("Smile", ["mouthSmileLeft", "mouthSmileRight"]),
]


def expand_targets(pairs):
    out = []
    for t, v in pairs:
        if t.startswith("both-"):
            out += [("l-" + t[5:], v), ("r-" + t[5:], v)]
        else:
            out.append((t, v))
    return out


def load_face_units(body, units):
    """Load ARKit face-unit targets as '!ex-<unit>' shape keys (value 0) on the MakeHuman basemesh."""
    from bl_ext.user_default.mpfb.services.targetservice import TargetService
    tdir = os.path.join(DATA, "targets", "faceunits")
    for u in units:
        if body.data.shape_keys and u in body.data.shape_keys.key_blocks: continue
        p = os.path.join(tdir, u + ".target")
        if not os.path.exists(p): p += ".gz"
        if not os.path.exists(p): raise FileNotFoundError(p + " - run tools/character/fetch_character_assets.py + setup_mpfb.py")
        # plain ARKit names: FaceService.interpolate_targets only transfers keys named like ARKIT_FACEUNITS
        TargetService.load_target(body, p, weight=0.0, name=u)


def log(*a):
    print("[survivors]", *a, flush=True)


def arg(name, default=None):
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if name in argv:
        i = argv.index(name)
        return argv[i + 1] if i + 1 < len(argv) and not argv[i + 1].startswith("--") else True
    return default


# ------------------------------------------------------------------------------------------------ asset helpers
def mhclo_path(kind, folder):
    c = glob.glob(os.path.join(DATA, kind, folder, "*.mhclo"))
    if not c: raise FileNotFoundError(f"{kind}/{folder}")
    return os.path.relpath(c[0], os.path.join(DATA, kind)).replace("\\", "/")


def parse_mhmat(path):
    d = {}
    base = os.path.dirname(path)
    for line in open(path, encoding="utf-8", errors="ignore"):
        line = line.strip()
        if not line or line.startswith("#") or line.startswith("//"): continue
        k, _, v = line.partition(" ")
        if k == "diffuseColor":
            try: d["diffuseColor"] = tuple(float(x) for x in v.split()[:3])
            except ValueError: pass
            continue
        if k.endswith("Texture") or k in ("diffuseTexture",):
            p = os.path.normpath(os.path.join(base, v.strip()))
            if os.path.exists(p): d[k] = p
    return d


def mhclo_material(kind, folder):
    mc = glob.glob(os.path.join(DATA, kind, folder, "*.mhclo"))[0]
    for line in open(mc, encoding="utf-8", errors="ignore"):
        if line.startswith("material "):
            p = os.path.normpath(os.path.join(os.path.dirname(mc), line.split(" ", 1)[1].strip()))
            if os.path.exists(p): return parse_mhmat(p)
    m = glob.glob(os.path.join(DATA, kind, folder, "*.mhmat"))
    return parse_mhmat(m[0]) if m else {}


# ------------------------------------------------------------------------------------------------ image helpers (numpy)
def load_rgba(path, size=None):
    """Load an image as float32 HxWx4 (linear values as stored, i.e. sRGB-encoded for colour maps)."""
    img = bpy.data.images.load(path, check_existing=False)
    img.colorspace_settings.name = "Non-Color"  # keep the stored values
    if size and (img.size[0] != size[0] or img.size[1] != size[1]):
        img.scale(size[0], size[1])
    w, h = img.size
    a = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(a)
    bpy.data.images.remove(img)
    return a.reshape(h, w, 4)


def save_rgba(arr, path, srgb=True):
    h, w = arr.shape[:2]
    img = bpy.data.images.new(os.path.basename(path), w, h, alpha=True, float_buffer=False)
    img.colorspace_settings.name = "sRGB" if srgb else "Non-Color"
    img.pixels.foreach_set(np.clip(arr, 0, 1).astype(np.float32).ravel())
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    bpy.data.images.remove(img)


def resize(arr, w, h):
    """Box/bilinear resize via a temporary Blender image."""
    if arr.shape[1] == w and arr.shape[0] == h: return arr
    img = bpy.data.images.new("tmp_rs", arr.shape[1], arr.shape[0], alpha=True, float_buffer=True)
    img.pixels.foreach_set(arr.astype(np.float32).ravel())
    img.scale(w, h)
    out = np.empty(w * h * 4, dtype=np.float32); img.pixels.foreach_get(out)
    bpy.data.images.remove(img)
    return out.reshape(h, w, 4)


def bump_to_normal(h, strength=2.0):
    g = h[..., 0] * 0.3 + h[..., 1] * 0.59 + h[..., 2] * 0.11
    dx = (np.roll(g, -1, 1) - np.roll(g, 1, 1)) * strength
    dy = (np.roll(g, -1, 0) - np.roll(g, 1, 0)) * strength
    n = np.stack([-dx, -dy, np.ones_like(g)], -1)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    out = np.ones(h.shape, np.float32); out[..., :3] = n * 0.5 + 0.5
    return out


def recolor(rgb, rc):
    if not rc: return rgb
    if "blue_dark" in rc:  # darken + desaturate blue-dominant pixels (bright denim -> dark rinse denim)
        m = np.clip((rgb[..., 2] - np.maximum(rgb[..., 0], rgb[..., 1])) * 6.0, 0, 1)[..., None]
        lum = (rgb[..., 0] * 0.3 + rgb[..., 1] * 0.5 + rgb[..., 2] * 0.2)[..., None]
        dark = (lum * np.array([0.55, 0.65, 1.0], np.float32)) * rc["blue_dark"] * 1.4
        rgb = rgb * (1 - m) + dark * m
        if "tint" not in rc: return rgb
    only = rc.get("only")
    if only:   # re-colour one part of a multi-garment texture (e.g. only the grey-green jacket of a jacket+shirt+jeans set)
        mx, mn = rgb.max(-1), rgb.min(-1)
        sat = (mx - mn) / np.maximum(mx, 1e-4)
        if only == "grey":
            sel = np.clip((0.32 - sat) * 8.0, 0, 1) * np.clip((mx - 0.03) * 20.0, 0, 1)
        elif only == "blue":
            sel = np.clip((rgb[..., 2] - np.maximum(rgb[..., 0], rgb[..., 1])) * 6.0, 0, 1)
        else:
            sel = np.clip((rgb[..., 0] - np.maximum(rgb[..., 1], rgb[..., 2])) * 6.0, 0, 1)
        sub = dict(rc); sub.pop("only"); sub.pop("blue_dark", None)
        return rgb * (1 - sel[..., None]) + recolor(rgb, sub) * sel[..., None]
    lum = rgb[..., 0] * 0.2126 + rgb[..., 1] * 0.7152 + rgb[..., 2] * 0.0722
    if rc.get("normalize"):   # very dark sources: keep only the relative detail, centred on 0.5 (contrast x normalize)
        # reference = median of every non-empty texel (Mio's hoodie fabric sits at ~0.001 after diffuseColor; its white
        # seam texels must not become the reference), bright outliers capped so seams stay subtle
        ref = float(np.median(lum[lum > 1e-5])) if np.any(lum > 1e-5) else 0.5
        lum = np.clip(0.5 + (lum / max(ref, 1e-5) - 1.0) * 0.5 * float(rc["normalize"]), 0.3, 0.68)
    lum = np.power(np.clip(lum * rc.get("gain", 1.0), 0, 1), rc.get("gamma", 1.0))
    tint = np.array(rc["tint"], np.float32)
    # tint is a linear-ish albedo target; scale so mid-grey luminance (0.5) maps to the tint
    tinted = lum[..., None] * tint[None, None, :] * 2.0
    a = rc.get("amount", 1.0)
    return rgb * (1 - a) + np.clip(tinted, 0, 1) * a


# ------------------------------------------------------------------------------------------------ scene helpers
def select_only(objs, active=None):
    bpy.ops.object.mode_set(mode="OBJECT") if bpy.context.object and bpy.context.object.mode != "OBJECT" else None
    for o in bpy.context.view_layer.objects: o.select_set(False)
    for o in objs: o.select_set(True)
    bpy.context.view_layer.objects.active = active or (objs[0] if objs else None)


def tri_count(o):
    return sum(len(p.vertices) - 2 for p in o.data.polygons)


def apply_modifier(o, name):
    select_only([o])
    bpy.ops.object.modifier_apply(modifier=name)


def delete_verts_in_group(o, group, thresh=0.5):
    gi = o.vertex_groups.get(group)
    if gi is None: return 0
    bm = bmesh.new(); bm.from_mesh(o.data)
    dl = bm.verts.layers.deform.active
    kill = [v for v in bm.verts if dl and gi.index in v[dl] and v[dl][gi.index] >= thresh]
    bmesh.ops.delete(bm, geom=kill, context="VERTS")
    bm.to_mesh(o.data); bm.free()
    return len(kill)


def occlusion_cull(inner, outers, max_dist=0.05, shrink=0.0, erode=0, protect=None):
    """Delete faces of `inner` whose every vertex is covered by an outer layer (ray along the normal hits an outer
    mesh within max_dist). Optionally push the remaining covered vertices inward by `shrink` metres (anti poke-through).
    erode: rings of covered vertices next to uncovered ones that are kept anyway, so the cut edge of the inner layer
    stays tucked under the garment edge (a jagged skin border never shows at necklines and cuffs)."""
    dg = bpy.context.evaluated_depsgraph_get()
    trees = []
    for o in outers:
        bm = bmesh.new(); bm.from_object(o, dg); bm.transform(o.matrix_world)
        trees.append(BVHTree.FromBMesh(bm)); bm.free()
    me = inner.data; mw = inner.matrix_world; n3 = mw.to_3x3().inverted().transposed()
    covered = [False] * len(me.vertices); near = [False] * len(me.vertices); sink = []
    for v in me.vertices:
        co = mw @ v.co; nn = (n3 @ v.normal).normalized()
        start = co - nn * 0.004
        hit = 0
        for dirv in (nn, (nn + Vector((0, 0, 0.35))).normalized(), (nn - Vector((0, 0, 0.35))).normalized()):
            if any(t.ray_cast(start, dirv, max_dist)[0] is not None for t in trees): hit += 1
        prot = protect is not None and protect(co)
        covered[v.index] = hit == 3 and not prot
        near[v.index] = hit >= 1
        if prot and hit == 3: sink.append(v.index)
    for i in sink:   # kept neck skin under a collar / tucked top: 10 mm in, so it never pokes through the garment
        v = me.vertices[i]; v.co -= v.normal * 0.010
    bm = bmesh.new(); bm.from_mesh(me)
    bm.verts.ensure_lookup_table()
    for _ in range(erode):
        keep = [i for i, c in enumerate(covered) if c and any(not covered[e.other_vert(bm.verts[i]).index]
                                                                for e in bm.verts[i].link_edges)]
        for i in keep: covered[i] = False
    kill = [f for f in bm.faces if all(covered[v.index] for v in f.verts)]
    bmesh.ops.delete(bm, geom=kill, context="FACES_ONLY")
    loose = [v for v in bm.verts if not v.link_faces]
    bmesh.ops.delete(bm, geom=loose, context="VERTS")
    if shrink > 0:
        for v in bm.verts:
            if v.index < len(near) and near[v.index]:
                v.co -= v.normal * shrink
    bm.to_mesh(me); bm.free()
    return len(kill)


# ------------------------------------------------------------------------------------------------ T-pose
def tpose(rig, meshes):
    """Rotate arm chains to horizontal (palms down) and apply as the new rest pose (meshes follow)."""
    select_only([rig]); bpy.ops.object.mode_set(mode="POSE")
    mw = rig.matrix_world
    for side, sx in (("l", 1.0), ("r", -1.0)):
        for bn in (f"upperarm_{side}", f"lowerarm_{side}", f"hand_{side}"):
            bpy.context.view_layer.update()
            pb = rig.pose.bones[bn]
            wm = mw @ pb.matrix
            head = wm.translation
            tail = mw @ (pb.matrix @ Vector((0, pb.bone.length, 0)))
            d = (tail - head).normalized()
            target = Vector((sx, 0.0, 0.0))
            q = d.rotation_difference(target)
            new = Matrix.Translation(head) @ q.to_matrix().to_4x4() @ Matrix.Translation(-head) @ wm
            pb.matrix = mw.inverted() @ new
    bpy.context.view_layer.update()
    bpy.ops.object.mode_set(mode="OBJECT")
    for m in meshes:
        mod = next((md for md in m.modifiers if md.type == "ARMATURE"), None)
        if mod is None: continue
        select_only([m])
        bpy.ops.object.modifier_apply(modifier=mod.name)
    select_only([rig]); bpy.ops.object.mode_set(mode="POSE")
    bpy.ops.pose.armature_apply(selected=False)
    bpy.ops.object.mode_set(mode="OBJECT")
    for m in meshes:
        md = m.modifiers.new("Armature", "ARMATURE"); md.object = rig
        # armature first in the stack
        while m.modifiers[0].name != md.name:
            select_only([m]); bpy.ops.object.modifier_move_up(modifier=md.name)


# ------------------------------------------------------------------------------------------------ materials / atlas
def set_uv_rect(o, rect, atlas=2048, pad=4):
    x, y, w, h = rect
    # image row 0 is the bottom in Blender, our rects are top-left based
    u0 = (x + pad) / atlas; uw = (w - 2 * pad) / atlas
    v0 = (atlas - (y + h) + pad) / atlas; vh = (h - 2 * pad) / atlas
    uv = o.data.uv_layers.active.data
    a = np.empty(len(uv) * 2, np.float32); uv.foreach_get("uv", a); a = a.reshape(-1, 2)
    a[:, 0] = u0 + np.clip(a[:, 0], 0, 1) * uw
    a[:, 1] = v0 + np.clip(a[:, 1], 0, 1) * vh
    uv.foreach_set("uv", a.ravel())


def make_material(name, albedo, normal=None, mask=None, alpha_clip=False, rough_default=0.6):
    """Preview (and FBX) material: Principled BSDF wired like the Unity shaders will read the maps."""
    mat = bpy.data.materials.new(name); mat.use_nodes = True
    nt = mat.node_tree; bs = nt.nodes["Principled BSDF"]
    ti = nt.nodes.new("ShaderNodeTexImage"); ti.image = bpy.data.images.load(albedo); ti.location = (-600, 300)
    nt.links.new(ti.outputs["Color"], bs.inputs["Base Color"])
    if alpha_clip:
        nt.links.new(ti.outputs["Alpha"], bs.inputs["Alpha"])
        mat.blend_method = "CLIP" if hasattr(mat, "blend_method") else mat.blend_method
        try: mat.surface_render_method = "DITHERED"
        except Exception: pass
    if normal:
        tn = nt.nodes.new("ShaderNodeTexImage"); tn.image = bpy.data.images.load(normal); tn.image.colorspace_settings.name = "Non-Color"
        tn.location = (-600, -200)
        nm = nt.nodes.new("ShaderNodeNormalMap"); nm.location = (-300, -200)
        nt.links.new(tn.outputs["Color"], nm.inputs["Color"]); nt.links.new(nm.outputs["Normal"], bs.inputs["Normal"])
    if mask:
        tm = nt.nodes.new("ShaderNodeTexImage"); tm.image = bpy.data.images.load(mask); tm.image.colorspace_settings.name = "Non-Color"
        tm.location = (-900, 0)
        sep = nt.nodes.new("ShaderNodeSeparateColor"); sep.location = (-600, 0)
        nt.links.new(tm.outputs["Color"], sep.inputs["Color"])
        inv = nt.nodes.new("ShaderNodeMath"); inv.operation = "SUBTRACT"; inv.inputs[0].default_value = 1.0; inv.location = (-300, 0)
        # mask alpha = smoothness -> roughness = 1 - a
        nt.links.new(tm.outputs["Alpha"], inv.inputs[1]); nt.links.new(inv.outputs[0], bs.inputs["Roughness"])
    else:
        bs.inputs["Roughness"].default_value = rough_default
    return mat


def build_cloth_atlas(sv, clothes_objs, outdir, extra=None):
    """clothes_objs: list of (folder, obj). Writes Cloth_Albedo/Normal/Mask.png (2048). Mask: R metal, G AO, B wet-absorb, A smoothness."""
    A = 2048
    alb = np.zeros((A, A, 4), np.float32); alb[..., 3] = 1
    nrm = np.zeros((A, A, 4), np.float32); nrm[..., 0] = 0.5; nrm[..., 1] = 0.5; nrm[..., 2] = 1; nrm[..., 3] = 1
    msk = np.zeros((A, A, 4), np.float32); msk[..., 1] = 1
    for folder, rect, rc, smooth, metal in sv["cloth"]:
        o = dict(clothes_objs)[folder]
        tex = mhclo_material("clothes", folder)
        x, y, w, h = rect
        r0, r1 = A - (y + h), A - y  # numpy row range (bottom-up image)
        d = load_rgba(tex["diffuseTexture"], (w, h)) if "diffuseTexture" in tex else np.full((h, w, 4), 0.5, np.float32)
        if "diffuseColor" in tex:  # MakeHuman multiplies the texture by diffuseColor
            d[..., :3] *= np.array(tex["diffuseColor"], np.float32)
        d[..., :3] = recolor(d[..., :3], rc)
        alb[r0:r1, x:x + w, :3] = d[..., :3]
        if "normalmapTexture" in tex:
            n = load_rgba(tex["normalmapTexture"], (w, h)); nrm[r0:r1, x:x + w] = n; nrm[r0:r1, x:x + w, 3] = 1
        elif "bumpTexture" in tex or "bumpmapTexture" in tex:
            b = load_rgba(tex.get("bumpTexture") or tex.get("bumpmapTexture"), (w, h)); nrm[r0:r1, x:x + w] = bump_to_normal(b, 3.0)
        ao = load_rgba(tex["aomapTexture"], (w, h))[..., 0] if "aomapTexture" in tex else np.ones((h, w), np.float32)
        spec = None
        for k in ("specularTexture", "specularmapTexture"):
            if k in tex: spec = load_rgba(tex[k], (w, h))[..., 0]
        lum = d[..., 0] * 0.2126 + d[..., 1] * 0.7152 + d[..., 2] * 0.0722
        sm = np.full((h, w), smooth, np.float32)
        if spec is not None: sm = sm * 0.6 + np.clip(spec, 0, 1) * 0.4
        sm = sm + (lum - lum.mean()) * 0.15
        msk[r0:r1, x:x + w, 0] = metal
        msk[r0:r1, x:x + w, 1] = np.clip(0.35 + ao * 0.65, 0, 1)
        msk[r0:r1, x:x + w, 2] = 1.0 - min(1.0, smooth)  # porous fabrics darken more when wet
        msk[r0:r1, x:x + w, 3] = np.clip(sm, 0.02, 0.9)
        set_uv_rect(o, rect, A, pad=12)   # pass 2: 4 px bled the neighbour rect into cuffs at low mips (Saki)
    if extra is not None and sv.get("acc_rect"):
        extra(ACC.Painter(alb, nrm, msk, A, sv["acc_rect"]))
    p = {k: os.path.join(outdir, f"{sv['id']}_Cloth_{k}.png") for k in ("Albedo", "Normal", "Mask")}
    save_rgba(alb, p["Albedo"]); save_rgba(nrm, p["Normal"], srgb=False); save_rgba(msk, p["Mask"], srgb=False)
    return p


def _box_blur(a, r, n=3):
    for _ in range(n):
        acc = a.copy()
        for k in range(1, r + 1):
            acc += np.roll(a, k, 0) + np.roll(a, -k, 0)
        a = acc / (2 * r + 1)
        acc = a.copy()
        for k in range(1, r + 1):
            acc += np.roll(a, k, 1) + np.roll(a, -k, 1)
        a = acc / (2 * r + 1)
    return a


def fuller_brow(d, body_alpha=0.6):
    """Pass 2: the MakeHuman brow textures are fine pencil strokes; under the 0.4 alpha test only their cores survive
    (thin ink lines). Give the brow a soft hair-coloured body (blurred stroke coverage) and keep the strokes darker on
    top, so it reads as a full brow with hair-stroke detail."""
    a = d[..., 3].copy()
    body = np.clip(_box_blur(a, 3) * 2.6, 0, 1)
    body = body * body * (3 - 2 * body)
    alpha = np.maximum(a, body * body_alpha)
    base = np.array([0.125, 0.098, 0.082], np.float32)   # w11: 0.105 read drawn-on
    stroke = np.clip(a * 1.4, 0, 1)[..., None]
    out = d.copy()
    out[..., :3] = base * (1.0 - 0.45 * stroke) + 0.02 * (1 - stroke) * (0.5 - (d[..., :3].mean(-1, keepdims=True)))
    out[..., 3] = alpha
    return out


def bigger_iris(d, scale=1.14):
    """Pass 2: eyes read small and staring at phone distance - magnify each iris ~14 % (radial warp, fading back to
    the sclera) and darken the limbal ring."""
    h, w = d.shape[:2]
    lum = d[..., 0] * 0.3 + d[..., 1] * 0.59 + d[..., 2] * 0.11
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    out = d.copy()
    for half in (xx < w / 2, xx >= w / 2):
        dark = (lum < 0.3) & half
        if dark.sum() < 50: continue
        cx, cy = xx[dark].mean(), yy[dark].mean()
        R = math.sqrt(dark.sum() / math.pi)
        r = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2)
        t = np.clip((r - R) / (0.6 * R), 0, 1); t = t * t * (3 - 2 * t)
        s = scale + (1 - scale) * t
        sx = np.clip(cx + (xx - cx) / s, 0, w - 1.001); sy = np.clip(cy + (yy - cy) / s, 0, h - 1.001)
        x0 = sx.astype(np.int32); y0 = sy.astype(np.int32); fx = (sx - x0)[..., None]; fy = (sy - y0)[..., None]
        smp = (d[y0, x0] * (1 - fx) * (1 - fy) + d[y0, x0 + 1] * fx * (1 - fy) + d[y0 + 1, x0] * (1 - fx) * fy + d[y0 + 1, x0 + 1] * fx * fy)
        ring = 1 - 0.4 * np.exp(-((r - R * scale) / (0.09 * R)) ** 2)
        m = (r < R * 1.8)[..., None]
        out = np.where(m, smp * np.concatenate([ring[..., None]] * 3 + [np.ones_like(ring)[..., None]], -1), out)
    return out


def eyelid_ao(face_obj, cl, cr):
    """Pass 2: upper-lid / corner shadow on the eyeballs as vertex colour R (the face material darkens eye texels by it,
    HHCharacter.shader) - eyes sit in the head instead of staring out of it."""
    me = face_obj.data; mw = face_obj.matrix_world
    lay = me.color_attributes["Col"]
    uvl = me.uv_layers.active.data
    n = 0
    for p in me.polygons:
        u, v = uvl[p.loop_start].uv
        if not (u < 0.5 and v > 0.5): continue
        for li in p.loop_indices:
            q = mw @ me.vertices[me.loops[li].vertex_index].co
            c = Vector(cl) if q.x > 0 else Vector(cr)
            dv = (q - c).normalized()
            up = max(0.0, min(1.0, (dv.z + 0.05) / 0.5)); up = up * up * (3 - 2 * up)
            side = max(0.0, min(1.0, (abs(dv.x) - 0.3) / 0.45)); side = side * side * (3 - 2 * side)
            ao = max(0.6, 1.0 - 0.32 * up - 0.15 * side)   # w11: 0.6/0.3 left dark slits
            cur = lay.data[li].color_srgb
            lay.data[li].color_srgb = (ao, cur[1], cur[2], cur[3]); n += 1
    log("eyelid AO on", n, "eye loops")


def build_face_atlas(sv, eyes, brows, lashes, outdir, extra=None):
    """1024 atlas: eye (0,0,512,512), brows (512,0,512,256), lashes (512,256,512,256). Mask A=smoothness."""
    A = 1024
    alb = np.zeros((A, A, 4), np.float32)
    msk = np.zeros((A, A, 4), np.float32); msk[..., 1] = 1
    parts = [(eyes, "eyes", (0, 0, 512, 512), 0.88), (brows, "eyebrows", (512, 0, 512, 256), 0.25),
             (lashes, "eyelashes", (512, 256, 512, 256), 0.3)]
    for o, kind, rect, smooth in parts:
        x, y, w, h = rect; r0, r1 = A - (y + h), A - y
        if kind == "eyes":
            tex = parse_mhmat(os.path.join(DATA, "eyes", "materials", sv["eyes"] + ".mhmat"))
            d = load_rgba(tex["diffuseTexture"], (w, h)); d[..., 3] = 1.0
            # MakeHuman "brown" iris reads reddish: pull the coloured iris toward a deep neutral brown, sclera slightly off-white
            lum = (d[..., 0] * 0.3 + d[..., 1] * 0.59 + d[..., 2] * 0.11)[..., None]
            sat = np.clip((d[..., :3].max(-1) - d[..., :3].min(-1)) * 4.0, 0, 1)[..., None]
            iris = lum * np.array([1.0, 0.78, 0.58], np.float32) * 1.05
            d[..., :3] = (d[..., :3] * (1 - 0.7 * sat) + iris * 0.7 * sat)
            d = bigger_iris(d)
        else:
            folder = sv["brows"] if kind == "eyebrows" else sv["lashes"]
            tex = mhclo_material(kind, folder)
            if "diffuseTexture" in tex:
                d = load_rgba(tex["diffuseTexture"], (w, h))
            else:   # Mindfront brows/lashes: real strand geometry, untextured (black, opaque) -> soft dark brown
                d = np.ones((h, w, 4), np.float32)
                d[..., :3] = (0.06, 0.045, 0.038) if kind == "eyebrows" else (0.03, 0.025, 0.022)
            if kind == "eyebrows" and "diffuseTexture" in tex:
                d = fuller_brow(d, sv.get("brow_body", 0.6))
        alb[r0:r1, x:x + w] = d
        msk[r0:r1, x:x + w, 3] = smooth
        set_uv_rect(o, rect, A, pad=2)
    if extra is not None:   # glasses frames: (0, 512, 256, 256) of the face atlas
        nrm = np.zeros((A, A, 4), np.float32)
        extra(ACC.Painter(alb, nrm, msk, A, (0, 512, 256, 256)))
    p = {k: os.path.join(outdir, f"{sv['id']}_Face_{k}.png") for k in ("Albedo", "Mask")}
    save_rgba(alb, p["Albedo"]); save_rgba(msk, p["Mask"], srgb=False)
    return p


def build_hair_maps(sv, outdir):
    folder, alt = sv["hair"]
    if sv.get("hair_cards"):   # generated strand-card texture (tools/character/gen_hair_cards.py)
        src = os.path.join(ROOT, "art", "character", "hair", f"{sv['id']}_cards.png")
        if not os.path.exists(src): raise FileNotFoundError(src + " - run tools/character/gen_hair_cards.py")
        d = load_rgba(src)
        p = {"Albedo": os.path.join(outdir, f"{sv['id']}_Hair_Albedo.png")}
        save_rgba(d, p["Albedo"])
        return p
    tex = parse_mhmat(os.path.join(DATA, "hair", folder, alt)) if alt else mhclo_material("hair", folder)
    if not tex.get("diffuseTexture"):
        tex.update({k: v for k, v in mhclo_material("hair", folder).items() if k not in tex})
    d = load_rgba(tex["diffuseTexture"])
    if max(d.shape[:2]) > 2048: d = resize(d, 2048, 2048)
    hc = sv.get("hair_color")
    if hc:
        lum = d[..., 0] * 0.2126 + d[..., 1] * 0.7152 + d[..., 2] * 0.0722
        med = float(np.median(lum[d[..., 3] > 0.5])) if (d[..., 3] > 0.5).any() else 0.5
        rel = np.clip(lum / max(1e-3, med), 0.0, 1.7) ** 0.85   # keep strand contrast, tame baked highlights
        d[..., :3] = np.clip(np.array(hc, np.float32)[None, None, :] * 2.2 * rel[..., None], 0, 1)
    p = {"Albedo": os.path.join(outdir, f"{sv['id']}_Hair_Albedo.png")}
    save_rgba(d, p["Albedo"])
    if "normalmapTexture" in tex:
        n = load_rgba(tex["normalmapTexture"]); n = resize(n, d.shape[1], d.shape[0]) if n.shape[:2] != d.shape[:2] else n
        p["Normal"] = os.path.join(outdir, f"{sv['id']}_Hair_Normal.png"); save_rgba(n, p["Normal"], srgb=False)
    return p


def scalp_mask(sv, body, w, h):
    """Rasterise the body's per-vertex scalp coverage (hair_cards.build_scalp_hair: attribute hh_scalp) into the skin
    UV layout (rows bottom-up like load_rgba); soft-edged. None when the survivor has no scalp hair."""
    me = body.data
    if "hh_scalp" not in me.attributes or not sv.get("hair_cards"): return None
    vals = [0.0] * len(me.vertices); me.attributes["hh_scalp"].data.foreach_get("value", vals)
    uv = me.uv_layers.active.data
    S = 1024
    img = np.zeros((S, S), np.float32)
    for poly in me.polygons:
        vs = [vals[i] for i in poly.vertices]
        if max(vs) <= 0.01: continue
        P = [(uv[li].uv[0] * S, uv[li].uv[1] * S) for li in poly.loop_indices]   # Blender pixel rows run bottom-up
        for k in range(1, len(P) - 1):   # fan triangles, barycentric interpolation of the coverage
            (x0, y0), (x1, y1), (x2, y2) = P[0], P[k], P[k + 1]
            c0, c1, c2 = vs[0], vs[k], vs[k + 1]
            den = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2)
            if abs(den) < 1e-9: continue
            xa, xb = int(max(0, min(x0, x1, x2) - 1)), int(min(S - 1, max(x0, x1, x2) + 1))
            ya, yb = int(max(0, min(y0, y1, y2) - 1)), int(min(S - 1, max(y0, y1, y2) + 1))
            yy, xx = np.mgrid[ya:yb + 1, xa:xb + 1].astype(np.float32) + 0.5
            l0 = ((y1 - y2) * (xx - x2) + (x2 - x1) * (yy - y2)) / den
            l1 = ((y2 - y0) * (xx - x2) + (x0 - x2) * (yy - y2)) / den
            l2 = 1 - l0 - l1
            inside = (l0 >= -0.02) & (l1 >= -0.02) & (l2 >= -0.02)
            val = np.clip(l0 * c0 + l1 * c1 + l2 * c2, 0, 1)
            sub = img[ya:yb + 1, xa:xb + 1]
            sub[inside] = np.maximum(sub[inside], val[inside])
    for _ in range(3):   # soften (box blur)
        img = (img + np.roll(img, 1, 0) + np.roll(img, -1, 0) + np.roll(img, 1, 1) + np.roll(img, -1, 1)) / 5
    if (w, h) != (S, S):
        img = np.repeat(np.repeat(img, h // S, 0), w // S, 1) if (h % S == 0 and w % S == 0) else img
    return img


def build_skin_maps(sv, body, outdir):
    src = glob.glob(os.path.join(DATA, "skins", sv["skin"], "*.png"))[0]
    d = load_rgba(src)
    d[..., :3] *= np.array(sv.get("skin_tint", (1, 1, 1)), np.float32)
    scalp = scalp_mask(sv, body, d.shape[1], d.shape[0])
    if scalp is not None:   # scalp under card hair = hair colour (no skin between strands, no bald patches)
        src_c = os.path.join(ROOT, "art", "character", "hair", f"{sv['id']}_cards.png")
        hc = load_rgba(src_c)
        patch = hc[:200]   # bottom rows = the cap patch (Blender pixel rows run bottom-up)
        hcol = np.median(patch[..., :3][patch[..., 3] > 0.5], axis=0) * 0.8
        d[..., :3] = d[..., :3] * (1 - 0.92 * scalp[..., None]) + hcol[None, None, :] * 0.92 * scalp[..., None]
    p = {"Albedo": os.path.join(outdir, f"{sv['id']}_Skin_Albedo.png"),
         "Mask": os.path.join(outdir, f"{sv['id']}_Skin_Mask.png")}
    save_rgba(d, p["Albedo"])
    # Mask: R = SSS/thickness hint (redness), G = baked AO, B = cavity, A = smoothness base (lips/nose oilier)
    lum = d[..., 0] * 0.2126 + d[..., 1] * 0.7152 + d[..., 2] * 0.0722
    red = np.clip((d[..., 0] - d[..., 1]) * 3.0, 0, 1)
    blur = lum.copy()
    for _ in range(3):
        blur = (np.roll(blur, 2, 0) + np.roll(blur, -2, 0) + np.roll(blur, 2, 1) + np.roll(blur, -2, 1) + blur) / 5
    cav = np.clip(0.5 + (lum - blur) * 6.0, 0, 1)
    ao = bake_ao(body, 1024)
    if ao is not None and ao.shape[:2] != d.shape[:2]:
        ao = resize(np.dstack([ao, ao, ao, np.ones_like(ao)]), d.shape[1], d.shape[0])[..., 0]
    m = np.zeros(d.shape, np.float32)
    m[..., 0] = red; m[..., 1] = ao if ao is not None else 1.0; m[..., 2] = cav
    m[..., 3] = np.clip(0.42 + red * 0.12 + (cav - 0.5) * 0.2, 0.25, 0.62)
    save_rgba(m, p["Mask"], srgb=False)
    return p


def bake_ao(obj, size):
    """Cycles AO bake of the skin (with clothes/hair hidden from the bake so only self-occlusion counts)."""
    try:
        sc = bpy.context.scene
        sc.render.engine = "CYCLES"; sc.cycles.device = "CPU"; sc.cycles.samples = 24
        sc.render.bake.margin = 8
        img = bpy.data.images.new("ao_bake", size, size, alpha=False, float_buffer=False)
        mat = obj.active_material or next((m.material for m in obj.material_slots if m.material), None)
        tmp = mat is None
        if tmp:   # no material on the skin at this point: bake through a temporary one (removed again below)
            mat = bpy.data.materials.new("ao_tmp"); mat.use_nodes = True; obj.data.materials.append(mat)
        nt = mat.node_tree
        node = nt.nodes.new("ShaderNodeTexImage"); node.image = img
        nt.nodes.active = node
        hidden = []
        for o in bpy.context.view_layer.objects:
            if o is not None and o.type == "MESH" and o != obj and not o.hide_render:
                o.hide_render = True; hidden.append(o)
        select_only([obj])
        t0 = time.time()
        bpy.ops.object.bake(type="AO")
        log("AO bake", round(time.time() - t0, 1), "s")
        for o in hidden: o.hide_render = False
        a = np.empty(size * size * 4, np.float32); img.pixels.foreach_get(a)
        nt.nodes.remove(node); bpy.data.images.remove(img)
        if tmp: obj.data.materials.pop(index=len(obj.data.materials) - 1); bpy.data.materials.remove(mat)
        ao = a.reshape(size, size, 4)[..., 0]
        return np.clip(0.25 + 0.75 * ao, 0, 1)
    except Exception as e:
        import traceback; log("AO bake failed:", e, traceback.format_exc()[-600:])
        return None


# ------------------------------------------------------------------------------------------------ face rig
def store_face_deltas(o):
    """Expression shape keys ('!ex-<unit>', from load_face_units / FaceService.interpolate_targets) -> one FLOAT_VECTOR
    point attribute 'hhx_<Shape>' per FACE_SHAPES entry (sum of its units). Zeroes the keys so baking keeps a neutral face."""
    sk = o.data.shape_keys
    if not sk: return 0
    kb = sk.key_blocks
    n = len(o.data.vertices); cnt = 0
    for name, units in FACE_SHAPES:
        acc = np.zeros(n * 3, np.float32); found = False
        for u in units:
            k = kb.get(u) or kb.get("!ex-" + u)
            if k is None: continue
            a = np.empty(n * 3, np.float32); k.data.foreach_get("co", a)
            b = np.empty(n * 3, np.float32); k.relative_key.data.foreach_get("co", b)
            acc += a - b; found = True
        if not found or float(np.abs(acc).max()) < 1e-6: continue
        at = o.data.attributes.get("hhx_" + name) or o.data.attributes.new("hhx_" + name, "FLOAT_VECTOR", "POINT")
        at.data.foreach_set("vector", acc); cnt += 1
    units = {u for _, us in FACE_SHAPES for u in us}
    for k in kb:
        if k.name.startswith("!ex-") or k.name in units: k.value = 0.0
    return cnt


def make_face_shapes(o, z_cut=None):
    """'hhx_*' attributes -> blend shapes (Basis + one key per FACE_SHAPES entry), attributes removed.
    z_cut: height of the Head/Body split. Deltas are pinned to 0 on that seam and fade in over 2.5 cm above it,
    otherwise the jaw/mouth shapes pull the Head edge away from the Body and open a crack under the chin."""
    names = [f"hhx_{n}" for n, _ in FACE_SHAPES if o.data.attributes.get(f"hhx_{n}") is not None]
    if not names: return []
    n = len(o.data.vertices)
    base = np.empty(n * 3, np.float32); o.data.vertices.foreach_get("co", base)
    pin = np.ones(n, np.float32)
    if z_cut is not None:
        import bmesh
        from mathutils.kdtree import KDTree
        bm = bmesh.new(); bm.from_mesh(o.data); mw = o.matrix_world
        seam = [mw @ v.co for v in bm.verts if v.is_boundary and (mw @ v.co).z < z_cut + 0.012]
        bm.free()
        if seam:
            kd = KDTree(len(seam))
            for i, p in enumerate(seam): kd.insert(p, i)
            kd.balance()
            for i, v in enumerate(o.data.vertices):
                d = kd.find(mw @ v.co)[2]
                t = min(1.0, d / 0.025); pin[i] = t * t * (3 - 2 * t)
        log("face shapes: seam verts pinned", len(seam))
    o.shape_key_add(name="Basis", from_mix=False)
    made = []
    for nm in names:
        d = np.empty(n * 3, np.float32); o.data.attributes[nm].data.foreach_get("vector", d)
        d = (d.reshape(-1, 3) * pin[:, None]).reshape(-1)
        if float(np.abs(d).max()) < 1e-6: continue
        k = o.shape_key_add(name=nm[4:], from_mix=False); k.data.foreach_set("co", base + d); made.append(nm[4:])
    strip_face_attrs(o)
    return made


def strip_face_attrs(o):
    for a in [a.name for a in o.data.attributes if a.name.startswith("hhx_")]:
        o.data.attributes.remove(o.data.attributes[a])


def add_eye_bones(rig, eyes):
    """Two deform bones (eye_l / eye_r, children of 'head') at the eyeball centres; each eyeball skinned 100 % to its
    bone, so the game can aim the eyes (Unity Humanoid LeftEye / RightEye). Returns the two centres (world)."""
    mw = eyes.matrix_world
    pts = [mw @ v.co for v in eyes.data.vertices]
    def centre(ps):
        lo = Vector((min(p.x for p in ps), min(p.y for p in ps), min(p.z for p in ps)))
        hi = Vector((max(p.x for p in ps), max(p.y for p in ps), max(p.z for p in ps)))
        return (lo + hi) * 0.5
    cl = centre([p for p in pts if p.x > 0]); cr = centre([p for p in pts if p.x <= 0])
    select_only([rig]); bpy.ops.object.mode_set(mode="EDIT")
    eb = rig.data.edit_bones; inv = rig.matrix_world.inverted()
    for name, c in (("eye_l", cl), ("eye_r", cr)):
        b = eb.get(name) or eb.new(name)
        b.head = inv @ c; b.tail = inv @ (c + Vector((0, -0.03, 0))); b.roll = 0.0
        b.parent = eb["head"]; b.use_deform = True; b.use_connect = False
    bpy.ops.object.mode_set(mode="OBJECT")
    for g in list(eyes.vertex_groups): eyes.vertex_groups.remove(g)
    gl = eyes.vertex_groups.new(name="eye_l"); gr = eyes.vertex_groups.new(name="eye_r")
    for v in eyes.data.vertices:
        (gl if (mw @ v.co).x > 0 else gr).add([v.index], 1.0, "REPLACE")
    log("eye bones", [round(x, 3) for x in cl], [round(x, 3) for x in cr])
    return cl, cr


# ------------------------------------------------------------------------------------------------ build one
def build(sv):
    t0 = time.time()
    tag = f"Survivor_{sv['index']:02d}_{sv['id']}"
    outdir = os.path.join(EXPORT, tag); os.makedirs(outdir, exist_ok=True)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    addon_utils.enable("bl_ext.user_default.mpfb", default_set=True)

    info = HumanService._create_default_human_info_dict()
    info["name"] = sv["id"]
    ph = dict(sv["phenotype"]); ph["race"] = {"asian": 1.0, "caucasian": 0.0, "african": 0.0}
    info["phenotype"] = ph
    info["targets"] = [{"target": t, "value": v} for t, v in expand_targets(sv["targets"]) if v]
    info["rig"] = "game_engine"
    info["eyes"] = mhclo_path("eyes", "low-poly")
    info["eyebrows"] = mhclo_path("eyebrows", sv["brows"])
    info["eyelashes"] = mhclo_path("eyelashes", sv["lashes"])
    info["hair"] = mhclo_path("hair", sv["hair"][0])
    info["clothes"] = [mhclo_path("clothes", c[0]) for c in sv["cloth"]]
    info["skin_mhmat"] = os.path.relpath(glob.glob(os.path.join(DATA, "skins", sv["skin"], "*.mhmat"))[0], os.path.join(DATA, "skins")).replace("\\", "/")
    info["skin_material_type"] = "GAMEENGINE"
    st = HumanService.get_default_deserialization_settings(); st["subdiv_levels"] = 0
    body = HumanService.deserialize_from_dict(info, st)
    rig = body.parent
    rig.name = "Armature"  # unique node names in Unity (the model root is named after the file)
    kids = [o for o in rig.children if o.type == "MESH"]
    log(tag, "created", [o.name for o in kids])

    def find(prefix_folder):
        for o in kids:
            src = o.get("MPFB_GEN_asset_source", "") or ""
            if prefix_folder in o.name or prefix_folder in str(src): return o
        return None

    # --- ARKit face units -> per-vertex deltas, kept as mesh attributes through every edit below (deletes, T-pose,
    #     joins) and turned into blend shapes on the final "Head" mesh (make_face_shapes)
    load_face_units(body, sorted({u for _, us in FACE_SHAPES for u in us}))
    from bl_ext.user_default.mpfb.services.faceservice import FaceService
    FaceService.interpolate_targets(body)
    nfs = {o.name: store_face_deltas(o) for o in [body, find(sv["brows"]), find(sv["lashes"])] if o is not None}
    log("face shapes stored", nfs)

    # --- bake shape keys, remove helpers + skin under clothes
    select_only([body])
    if body.data.shape_keys:
        bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
    for md in list(body.modifiers):
        if md.type == "MASK":
            apply_modifier(body, md.name)
    removed = 0
    for vg in list(body.vertex_groups):
        if vg.name.startswith("Delete."):
            removed += delete_verts_in_group(body, vg.name, 0.5)
    for vg in list(body.vertex_groups):
        if vg.name.startswith("Delete.") or vg.name.startswith("helper-") or vg.name.startswith("joint-"):
            body.vertex_groups.remove(vg)
    log("deleted hidden skin verts", removed)

    eyes = find("low-poly"); brows = find(sv["brows"]); lashes = find(sv["lashes"]); hair = find(sv["hair"][0])
    clothes = [(c[0], find(c[0])) for c in sv["cloth"]]
    for nm, o in [("eyes", eyes), ("brows", brows), ("lashes", lashes), ("hair", hair)] + clothes:
        if o is None: raise RuntimeError(f"{tag}: missing {nm}")
    # teeth / tongue are not used (mouth stays closed) -> nothing to remove

    # --- T-pose bind
    meshes = [body, eyes, brows, lashes, hair] + [o for _, o in clothes]
    for m in meshes:
        if m.data.shape_keys:
            select_only([m]); bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
        for md in list(m.modifiers):
            if md.type in ("SUBSURF", "MASK"): m.modifiers.remove(md)
    tpose(rig, meshes)
    eye_l, eye_r = add_eye_bones(rig, eyes)

    # --- remove skin / inner layers hidden under clothes (fewer triangles, no poke-through)
    cmap = dict(clothes)
    # pass 2: the neck and the top of the chest are never culled - collars stand off the skin, and the cut skin border
    # showed as a jagged edge / grey gap inside every neckline
    clav = max((rig.matrix_world @ rig.data.bones[b].head_local).z for b in ("clavicle_l", "clavicle_r"))
    n = occlusion_cull(body, [o for _, o in clothes], 0.06, erode=2,
                       protect=lambda p: p.z > clav - 0.035 and abs(p.x) < 0.085)
    log("occlusion-culled body faces", n)
    for inner, outers in sv.get("layers", {}).items():
        n = occlusion_cull(cmap[inner], [cmap[x] for x in outers], 0.05, shrink=0.01)
        log("occlusion-culled", inner, n)
    for inner, mm in sv.get("tuck", {}).items():
        # pull an under-layer in along its normals ONLY where another garment covers it (open coat lapels, jacket):
        # the visible collar opening stays put (w13/w14: tucking it everywhere, or nowhere near the collar, left the
        # tee and the coat collar interpenetrating = jagged shards)
        o = cmap[inner]; o.data.update(); mw = o.matrix_world; n3 = mw.to_3x3().inverted().transposed()
        dg = bpy.context.evaluated_depsgraph_get(); trees = []
        for nm, oc in clothes:
            if nm == inner: continue
            bmo = bmesh.new(); bmo.from_object(oc, dg); bmo.transform(oc.matrix_world)
            trees.append(BVHTree.FromBMesh(bmo)); bmo.free()
        nt = 0
        for v in o.data.vertices:
            co = mw @ v.co; nn = (n3 @ v.normal).normalized(); start = co - nn * 0.003
            hits = sum(1 for dv in (nn, (nn + Vector((0, 0, 0.35))).normalized(), (nn - Vector((0, 0, 0.35))).normalized())
                       if any(t.ray_cast(start, dv, 0.05)[0] is not None for t in trees))
            if hits >= 2:
                v.co -= v.normal * mm; nt += 1
        log("tucked", inner, mm, "covered verts", nt, "/", len(o.data.vertices))

    # --- hair: strand cards for the short cuts, soft border + root occlusion colours for the rest
    if sv.get("hair_cards"):
        hair = HC.build_scalp_hair(hair, body, sv["hair_cards"][0], sv["hair_cards"][1], eye_l, eye_r, log=log)
    else:
        HC.add_hair_colors(hair, floor=sv.get("hair_edge_floor", 0.8))

    # --- textures + atlases
    skin = build_skin_maps(sv, body, outdir)
    acc_body, acc_head = [], []
    def make_acc(painter):
        surf = ACC.Surface([body] + [o for _, o in clothes], rig)
        for a in sv.get("accessories", []):
            if a == "glasses": continue
            o, _ = getattr(ACC, a)(rig, surf, painter, log=log)
            acc_body.append(o)
    def make_glasses(painter):
        if "glasses" in sv.get("accessories", []):
            o, _ = ACC.glasses(rig, eye_l, eye_r, painter, log=log)
            acc_head.append(o)
    cloth = build_cloth_atlas(sv, clothes, outdir, make_acc)
    face = build_face_atlas(sv, eyes, brows, lashes, outdir, make_glasses)
    hairm = build_hair_maps(sv, outdir)
    m_skin = make_material(f"{sv['id']}_Skin", skin["Albedo"], None, skin["Mask"])
    m_cloth = make_material(f"{sv['id']}_Cloth", cloth["Albedo"], cloth["Normal"], cloth["Mask"])
    m_face = make_material(f"{sv['id']}_Face", face["Albedo"], None, face["Mask"], alpha_clip=True)
    m_hair = make_material(f"{sv['id']}_Hair", hairm["Albedo"], hairm.get("Normal"), None, alpha_clip=True, rough_default=0.55)

    def set_mat(o, m):
        o.data.materials.clear(); o.data.materials.append(m)
    set_mat(body, m_skin); set_mat(hair, m_hair)
    for o in (eyes, brows, lashes) + tuple(acc_head): set_mat(o, m_face)
    for o in [o for _, o in clothes] + acc_body: set_mat(o, m_cloth)

    # --- budget: decimate clothes, least visible items first (shoes, then trousers, tops last; never below a floor)
    select_only([eyes, brows, lashes] + acc_head, eyes); bpy.ops.object.join(); face_obj = eyes; face_obj.name = f"{sv['id']}_FaceTmp"
    fixed = tri_count(body) + tri_count(face_obj)
    hair_t = tri_count(hair)
    if hair_t > 6500 and not sv.get("hair_cards"):
        md = hair.modifiers.new("Decimate", "DECIMATE"); md.ratio = 6500 / hair_t; apply_modifier(hair, md.name)
    cloth_budget = TRI_BUDGET - fixed - tri_count(hair)
    def rank(folder):
        f = folder.lower()
        if any(k in f for k in ("shoe", "boot", "sneaker")): return 0, 0.35
        if any(k in f for k in ("jean", "trouser", "pant")): return 1, 0.45
        return 2, 0.5
    items = sorted(clothes, key=lambda c: rank(c[0])[0])
    ct = sum(tri_count(o) for _, o in items)
    excess = ct - cloth_budget
    for folder, o in items:
        if excess <= 0: break
        t = tri_count(o); floor = rank(folder)[1]
        target = max(int(t * floor), t - excess)
        if target < t:
            md = o.modifiers.new("Decimate", "DECIMATE"); md.ratio = target / t; md.use_collapse_triangulate = True
            while o.modifiers[0].name != md.name:
                select_only([o]); bpy.ops.object.modifier_move_up(modifier=md.name)
            apply_modifier(o, md.name)
            excess -= t - tri_count(o)
            log(f"decimated {folder}: {t} -> {tri_count(o)}")
    cl = [o for _, o in clothes] + acc_body
    select_only(cl, cl[0]); bpy.ops.object.join(); cloth_obj = cl[0]; cloth_obj.name = f"{sv['id']}_ClothTmp"
    log("tris body", tri_count(body), "face", tri_count(face_obj), "hair", tri_count(hair), "cloth", f"{ct}->{tri_count(cloth_obj)}")

    # --- smooth shading + custom normals for the skin so the neck seam is invisible after the split
    for o in (body, cloth_obj, face_obj) + (() if sv.get("hair_cards") else (hair,)):
        select_only([o]); bpy.ops.object.shade_smooth()
    if acc_body:   # hard edges on the bag / card boxes (garments have no edges this sharp)
        select_only([cloth_obj]); bpy.ops.object.shade_smooth_by_angle(angle=math.radians(50))
    me = body.data
    vn = [v.normal.copy() for v in me.vertices]
    me.normals_split_custom_set_from_vertices(vn)

    # --- split head skin from body skin at mid-neck
    neck = rig.data.bones["neck_01"]; headb = rig.data.bones["head"]
    z_cut = (rig.matrix_world @ neck.head_local).z * 0.45 + (rig.matrix_world @ headb.head_local).z * 0.55
    select_only([body]); bpy.ops.object.mode_set(mode="EDIT")
    bm = bmesh.from_edit_mesh(me)
    for f in bm.faces:
        f.select = (body.matrix_world @ f.calc_center_median()).z > z_cut
    bmesh.update_edit_mesh(me)
    bpy.ops.mesh.separate(type="SELECTED")
    bpy.ops.object.mode_set(mode="OBJECT")
    head_skin = [o for o in bpy.context.selected_objects if o != body][0]
    skin_top = max((head_skin.matrix_world @ v.co).z for v in head_skin.data.vertices)

    # --- final renderers (+ LOD1 copies for remote players beyond ~6 m)
    for o in (head_skin, face_obj): HC.add_color_layer(o)
    eyelid_ao(face_obj, eye_l, eye_r)
    select_only([body, cloth_obj], body); bpy.ops.object.join(); body.name = "Body"; body.data.name = f"{sv['id']}_Body"
    lods = make_lod1(sv, body, head_skin, face_obj, hair)
    select_only([head_skin, face_obj, hair], head_skin); bpy.ops.object.join(); head_skin.name = "Head"; head_skin.data.name = f"{sv['id']}_Head"
    shapes = make_face_shapes(head_skin, z_cut)
    log("blend shapes on Head", shapes)
    for o in [body] + lods: strip_face_attrs(o)
    final = [body, head_skin]
    for o in final:
        # keep only deform vertex groups
        bones = set(b.name for b in rig.data.bones)
        for vg in list(o.vertex_groups):
            if vg.name not in bones: o.vertex_groups.remove(vg)
        o.parent = rig
    for o in lods:
        bones = set(b.name for b in rig.data.bones)
        for vg in list(o.vertex_groups):
            if vg.name not in bones: o.vertex_groups.remove(vg)
        o.parent = rig
    # delete any leftovers (teeth/tongue/proxy...)
    for o in list(bpy.data.objects):
        if o.type == "MESH" and o not in final and o not in lods: bpy.data.objects.remove(o, do_unlink=True)

    # --- facts
    dg = bpy.context.evaluated_depsgraph_get()
    zs = [(rig.matrix_world @ v.co).z for v in head_skin.data.vertices]
    top = max(zs)
    eye_pts = [rig.matrix_world @ v.co for v in head_skin.data.vertices]
    hb = rig.matrix_world @ headb.head_local
    tris = {o.name: tri_count(o) for o in final + lods}
    facts = dict(id=sv["id"], index=sv["index"], name_en=sv["name_en"], name_jp=sv["name_jp"], blurb=sv["blurb"],
                 height=round(skin_top, 3), top_with_hair=round(top, 3), head_bone_z=round(hb.z, 3), tris=tris,
                 total_tris=sum(tri_count(o) for o in final), lod1_tris=sum(tri_count(o) for o in lods), hair_cards=bool(sv.get("hair_cards")),
                 materials=[m.name for o in final for m in o.data.materials])
    # eye centre: average of the eyeball vertices (face material slot index on the Head mesh, eye rect u<0.5,v>0.5)
    face_idx = [i for i, m in enumerate(head_skin.data.materials) if m.name.endswith("_Face")][0]
    uvl = head_skin.data.uv_layers.active.data
    eye_v = set()
    for p in head_skin.data.polygons:
        if p.material_index != face_idx: continue
        u, v = uvl[p.loop_start].uv
        if u < 0.5 and v > 0.5: eye_v.update(p.vertices)
    if eye_v:
        c = sum((rig.matrix_world @ head_skin.data.vertices[i].co for i in eye_v), Vector()) / len(eye_v)
        facts["eye_center"] = [round(c.x, 4), round(c.y, 4), round(c.z, 4)]
    json.dump(facts, open(os.path.join(EXPORT, tag + ".json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    log(tag, "facts", facts)

    # --- export FBX
    select_only([rig] + final + lods, rig)
    bpy.ops.export_scene.fbx(filepath=os.path.join(EXPORT, tag + ".fbx"), use_selection=True, colors_type="SRGB",
                             object_types={"ARMATURE", "MESH"}, apply_unit_scale=True, apply_scale_options="FBX_SCALE_ALL",
                             axis_forward="-Z", axis_up="Y", add_leaf_bones=False, use_armature_deform_only=True,
                             bake_anim=False, mesh_smooth_type="OFF", use_tspace=True, use_mesh_modifiers=False,
                             path_mode="STRIP", embed_textures=False, use_custom_props=False)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(outdir, tag + ".blend"), compress=True)
    log(tag, "exported in", round(time.time() - t0, 1), "s")
    if not arg("--no-render"):
        for o in lods: o.hide_render = True; o.hide_set(True)   # LOD1 overlaps LOD0 in the preview
        render_preview(sv, rig, final, tag)
    return facts


def make_lod1(sv, body, head_skin, face_obj, hair):
    """LOD1 (screen height < ~30 %): body+clothes and head skin collapsed to LOD1_RATIO, eyes/brows/lashes kept,
    hair = the base cap only for card hair (cards would shred under decimation), else the hair decimated."""
    def dup(o, name):
        c = o.copy(); c.data = o.data.copy(); c.name = name
        for col in o.users_collection: col.objects.link(c)
        return c
    def dec(o, ratio):
        md = o.modifiers.new("Dec", "DECIMATE"); md.ratio = ratio; md.use_collapse_triangulate = True
        while o.modifiers[0].name != md.name:
            select_only([o]); bpy.ops.object.modifier_move_up(modifier=md.name)
        apply_modifier(o, md.name)
    b1 = dup(body, "Body_LOD1"); dec(b1, LOD1_RATIO)
    h1 = dup(head_skin, "Head_LOD1"); dec(h1, LOD1_RATIO + 0.1)
    f1 = dup(face_obj, "FaceLOD_tmp")
    hr = dup(hair, "HairLOD_tmp")
    nc = int(hair.get("hh_card_verts", 0))
    if nc:
        bm = bmesh.new(); bm.from_mesh(hr.data); bm.verts.ensure_lookup_table()
        bmesh.ops.delete(bm, geom=[bm.verts[i] for i in range(nc)], context="VERTS")
        bm.to_mesh(hr.data); bm.free()
        if tri_count(hr) > 700: dec(hr, 700 / tri_count(hr))
    else:
        dec(hr, 0.4)
    select_only([h1, f1, hr], h1); bpy.ops.object.join(); h1.name = "Head_LOD1"; h1.data.name = f"{sv['id']}_Head_LOD1"
    for o in (b1, h1):
        for m in list(o.modifiers):
            if m.type != "ARMATURE": o.modifiers.remove(m)
    log("LOD1 tris", tri_count(b1) + tri_count(h1))
    return [b1, h1]


# ------------------------------------------------------------------------------------------------ preview render
def render_preview(sv, rig, final, tag):
    sc = bpy.context.scene
    eng = [e.identifier for e in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items]
    sc.render.engine = "BLENDER_EEVEE_NEXT" if "BLENDER_EEVEE_NEXT" in eng else "BLENDER_EEVEE"
    sc.eevee.taa_render_samples = 32
    sc.render.resolution_x, sc.render.resolution_y = 900, 1200
    sc.view_settings.view_transform = "AgX"
    world = bpy.data.worlds.new("w"); sc.world = world; world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.02, 0.025, 0.035, 1)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0
    def light(name, typ, loc, energy, color, size=1.0):
        l = bpy.data.lights.new(name, typ); l.energy = energy; l.color = color
        if typ == "AREA": l.size = size
        o = bpy.data.objects.new(name, l); sc.collection.objects.link(o); o.location = loc
        d = Vector((0, 0, 1.2)) - Vector(loc); o.rotation_euler = d.to_track_quat("-Z", "Y").to_euler()
    light("key", "AREA", (-1.6, -2.2, 2.4), 260, (1.0, 0.93, 0.85), 1.2)
    light("fill", "AREA", (2.2, -1.6, 1.4), 70, (0.6, 0.75, 1.0), 2.0)
    light("rim", "AREA", (0.6, 2.4, 2.2), 220, (1.0, 0.45, 0.55), 1.0)
    cam_d = bpy.data.cameras.new("cam"); cam_d.lens = 55
    cam = bpy.data.objects.new("cam", cam_d); sc.collection.objects.link(cam); sc.camera = cam
    h = max(1.5, (rig.matrix_world @ rig.data.bones["head"].head_local).z + 0.15)
    for view, loc, look in (("full", (1.3, -3.6, 1.05), (0, 0, h * 0.52)), ("face", (0.28, -0.85, h - 0.06), (0, 0, h - 0.11))):
        cam.location = loc
        cam.rotation_euler = (Vector(look) - Vector(loc)).to_track_quat("-Z", "Y").to_euler()
        sc.render.filepath = os.path.join(RENDERS, f"blender_{tag}_{view}.png")
        bpy.ops.render.render(write_still=True)
        log("render", sc.render.filepath)


def main():
    only = arg("--only")
    sel = [s for s in SURVIVORS if not only or s["id"] in str(only).split(",")]
    all_facts = []
    for sv in sel:
        all_facts.append(build(sv))
    log("DONE", [(f["id"], f["height"], f["total_tris"]) for f in all_facts])


if __name__ == "__main__":   # build_hunter.py imports this file as a module
    main()
