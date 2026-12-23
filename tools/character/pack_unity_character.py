"""Copy the built character art and animation files from art/ into the Unity project (git-ignored Art folders).

    python -I tools/character/pack_unity_character.py

Run after build_survivors.py / convert_anims.py, before HollowHours.EditorTools.CharacterBuilder.BuildAll().
  art/character/export/Survivor_NN_<id>.fbx|.json + Survivor_NN_<id>/*.png -> Unity/Assets/HollowHours/Art/Characters/Survivor_NN_<id>/
  art/character/export/Hunter.fbx|.json + Hunter/*.png                  -> Unity/Assets/HollowHours/Art/Characters/Hunter/
  art/anim/fbx/*.fbx + art/anim/bvh/manifest.json                        -> Unity/Assets/HollowHours/Art/Animations/Mocap/
  Quaternius UAL1/UAL2 Unity FBX (from art/anim/dl/*.zip)               -> Unity/Assets/HollowHours/Art/Animations/UAL/
Only changed files are copied (size + mtime), so Unity does not re-import untouched assets.

Two maps are post-processed on the way (numpy + Pillow; re-done when the source or this script changes):
  *_Skin_Mask.png  R = regional blood flush / thin skin (lips, cheeks, nose tip, ears) painted in the fixed MakeHuman
                   body UV layout (replaces the albedo-redness guess, which tinted the whole body); A += lip gloss
  *_Hair_Albedo.png (MakeHuman hair only, not the generated strand cards) alpha broken up along the strands (dark gaps between strands lose coverage) so hair cards read
                   as strands instead of a solid shell; mio's heavy lashes (Face atlas) are thinned
  *_Skin_Albedo.png the painted stubble/scalp area of the head is tinted to the hair colour, so the gaps between hair
                   strands show dark roots instead of bare (orange-lit) skin
"""
import os, sys, shutil, glob, zipfile
import numpy as np
from PIL import Image, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ART = os.path.join(ROOT, "art")
DST = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art")
UAL = [  # (zip in art/anim/dl, member, name in Unity) - read straight from the downloaded zips
    ("UAL1_Standard.zip", "Universal Animation Library[Standard]/Unity/UAL1_Standard.fbx", "UAL1_Standard.fbx"),
    ("UAL2_Standard.zip", "Universal Animation Library 2[Standard]/Unity/UAL2_Standard.fbx", "UAL2_Standard.fbx"),
]
copied = skipped = 0


def put(src, dst):
    global copied, skipped
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    if os.path.exists(dst):
        a, b = os.stat(src), os.stat(dst)
        if a.st_size == b.st_size and int(a.st_mtime) <= int(b.st_mtime):
            skipped += 1
            return
    shutil.copy2(src, dst)
    copied += 1


SCRIPT_MTIME = os.stat(os.path.abspath(__file__)).st_mtime

# Flush regions in the MakeHuman base-mesh UV layout (pixel coords of a 2048 skin map, image rows from the top;
# the face is rotated: forehead at smaller x, chin at larger x). (cx, cy, radius_x, radius_y, weight)
FLUSH_SPOTS = [
    (1868, 1055, 30, 46, 0.30),   # lips (wave 3: 0.8 read as lipstick under warm light; pass 2: 0.5 still painted)
    (1792, 950, 52, 46, 0.45),    # cheek
    (1792, 1160, 52, 46, 0.45),   # cheek
    (1786, 1055, 22, 20, 0.40),   # nose tip
    (1740, 760, 60, 60, 0.55),    # ear
    (1740, 1350, 60, 60, 0.55),   # ear
    (1915, 1055, 40, 60, 0.18),   # chin
]
LIPS = FLUSH_SPOTS[0]
# smoothness boosts (MakeHuman face UV: the face runs along +x from the forehead (~1600) to the chin (~1950), centre y 1055)
T_ZONE = [(1610, 1055, 55, 95, 0.12), (1735, 1055, 26, 20, 0.12), (1792, 1055, 24, 24, 0.16), (1945, 1055, 30, 42, 0.06)]


def stale(src, dst):
    return not os.path.exists(dst) or os.stat(dst).st_mtime < max(os.stat(src).st_mtime, SCRIPT_MTIME)


def save_png(arr, dst):
    global copied
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    Image.fromarray(np.clip(arr * 255.0 + 0.5, 0, 255).astype(np.uint8), "RGBA").save(dst)
    copied += 1


def load(src):
    return np.asarray(Image.open(src).convert("RGBA")).astype(np.float32) / 255.0


def spots(h, w, sp):
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    out = np.zeros((h, w), np.float32)
    for cx, cy, rx, ry, wt in sp:
        f = w / 2048.0
        d2 = ((xx - cx * f) / (rx * f)) ** 2 + ((yy - cy * f) / (ry * f)) ** 2
        out = np.maximum(out, wt * np.exp(-1.6 * d2))
    return out


def put_skin_mask(src, dst):
    global skipped
    if not stale(src, dst):
        skipped += 1
        return
    m = load(src)
    h, w = m.shape[:2]
    region = spots(h, w, FLUSH_SPOTS)
    m[..., 0] = np.clip(np.maximum(region, m[..., 0] * 0.22), 0, 1)
    # pass 2: lips satin not lacquer (+0.05, was +0.2); oily T-zone (forehead centre, nose bridge + tip, chin), drier cheeks
    m[..., 3] = m[..., 3] + 0.05 * spots(h, w, [LIPS[:4] + (1.0,)]) + spots(h, w, T_ZONE) - 0.06 * spots(h, w, [c[:4] + (1.0,) for c in FLUSH_SPOTS[1:3]])
    m[..., 3] = np.clip(m[..., 3], 0.2, 0.8)
    save_png(m, dst)


# strand alpha break-up strength per survivor (0 = solid sheet, 0.7 = default). Saki's side-swept fringe crosses the
# forehead: broken up it read as dark streaks over skin (w9-w11), solid it reads as a fringe
HAIR_BREAKUP = {"saki": 0.25}


def put_hair(src, dst, breakup=0.7):
    global skipped
    if not stale(src, dst):
        skipped += 1
        return
    d = load(src)
    lum = d[..., 0] * 0.2126 + d[..., 1] * 0.7152 + d[..., 2] * 0.0722
    cov = d[..., 3] > 0.5
    lo, mid = (np.percentile(lum[cov], [3, 50]) if cov.any() else (0.0, 0.2))
    t = np.clip((lum - lo) / max(mid - lo, 1e-3), 0, 1)
    # strands (at/above the median brightness) keep full coverage; the darker gaps between them get partial coverage
    # (alpha-to-coverage) and the darkest drop below the clip threshold, so the shell reads as separate strands
    d[..., 3] = d[..., 3] * ((1.0 - breakup) + breakup * t)
    save_png(d, dst)


def put_face(src, dst, lash_alpha):
    global skipped
    if lash_alpha >= 1.0:
        return put(src, dst)
    if not stale(src, dst):
        skipped += 1
        return
    d = load(src)
    A = d.shape[0]
    r0, r1, x0 = A // 4, A // 2, A // 2          # lashes rect (512, 256, 512, 256) of the 1024 atlas = image rows 256..512
    d[r0:r1, x0:, 3] *= lash_alpha
    save_png(d, dst)


LASH_ALPHA = {"mio": 0.72}


def skin_detail(d):
    """Pass 2: break up the airbrushed MakeHuman albedo (read as wax): fine pore speckle + soft blotchy redness, and
    take the painted white highlight / lipstick saturation off the lips (the shader adds its own specular)."""
    h, w = d.shape[:2]
    f = w / 2048.0
    rng = np.random.default_rng(5)
    def noise(scale):
        n = rng.random((max(2, h // scale), max(2, w // scale))).astype(np.float32)
        im = Image.fromarray((n * 255).astype(np.uint8)).resize((w, h), Image.BICUBIC)
        return np.asarray(im).astype(np.float32) / 255.0 - 0.5
    fine = noise(1) * 0.6 + noise(2) * 0.4
    blot = noise(24) * 0.6 + noise(48) * 0.4
    rgb = d[..., :3]
    rgb *= (1.0 + 0.05 * fine)[..., None]
    rgb *= (1.0 + np.array([0.05, -0.02, -0.03], np.float32)[None, None, :] * blot[..., None] * 2.0)
    lips = spots(h, w, [LIPS[:4] + (1.0,)])[..., None]
    lum = rgb @ np.array([0.2126, 0.7152, 0.0722], np.float32)
    blur = np.asarray(Image.fromarray((np.clip(lum, 0, 1) * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(6 * f))).astype(np.float32) / 255
    over = np.clip(lum - blur - 0.02, 0, 1)[..., None]                 # painted highlight streak
    rgb -= over * lips * 1.0
    lum = (rgb @ np.array([0.2126, 0.7152, 0.0722], np.float32))[..., None]
    rgb[:] = rgb * (1 - 0.35 * lips) + lum * np.array([1.18, 0.92, 0.86], np.float32) * 0.35 * lips   # less lipstick
    d[..., :3] = np.clip(rgb, 0, 1)
    return d


def put_skin_albedo(src, dst, hair_src, scalp_tint=True):
    """Scalp = the head island's darker painted-stubble area (MakeHuman layout: head at x > 1290 of 2048), minus the
    face features (eyes, nostrils, lips are dark too) and the flat background. scalp_tint=False: the Blender build
    already tinted the scalp from the real hairline (card hair) - only the skin detail pass runs."""
    global skipped
    if not stale(src, dst) and not (os.path.exists(hair_src) and stale(hair_src, dst)):
        skipped += 1
        return
    d = skin_detail(load(src))
    if not scalp_tint:
        save_png(d, dst)
        return
    h, w = d.shape[:2]
    f = w / 2048.0
    rgb = d[..., :3]
    lum = rgb @ np.array([0.2126, 0.7152, 0.0722], np.float32)
    blur = np.asarray(Image.fromarray((lum * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(10 * f))).astype(np.float32) / 255
    face = float(np.median(lum[int(950 * f):int(1150 * f), int(1650 * f):int(1850 * f)]))
    m = np.clip((face - 0.04 - blur) / 0.08, 0, 1)
    m[:, :int(1290 * f)] = 0
    m[int(780 * f):int(1330 * f), int(1630 * f):] = 0                     # face core: brows, eyes, nose, mouth
    bg = rgb[int(5 * f), int(5 * f)]
    # UV islands = not the flat canvas; worked at 1/4 size: close holes (pale skin can match the canvas), then erode
    # so the tint stays off the island borders (seams)
    island = Image.fromarray((np.abs(rgb - bg).sum(-1) >= 0.03).astype(np.uint8) * 255).resize((w // 4, h // 4), Image.BILINEAR)
    island = island.filter(ImageFilter.MaxFilter(9)).filter(ImageFilter.MinFilter(9)).filter(ImageFilter.MinFilter(5))
    island = np.asarray(island.resize((w, h), Image.BILINEAR)) > 127
    m[~island] = 0
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    for ex, ey in ((1740, 760), (1740, 1350)):                               # ears
        m[((xx - ex * f) ** 2 + (yy - ey * f) ** 2) < (95 * f) ** 2] = 0
    # wave 3: erode first so the tint stays under the hair (it spilled onto the forehead as dark blotches), then soften
    mi = Image.fromarray((m * 255).astype(np.uint8)).resize((w // 4, h // 4), Image.BILINEAR)
    mi = mi.filter(ImageFilter.MinFilter(9)).resize((w, h), Image.BILINEAR)
    m = np.asarray(mi.filter(ImageFilter.GaussianBlur(10 * f))).astype(np.float32) / 255
    hair = load(hair_src) if os.path.exists(hair_src) else None
    col = np.median(hair[..., :3][hair[..., 3] > 0.5], axis=0) * 0.9 if hair is not None and (hair[..., 3] > 0.5).any()         else np.array([0.05, 0.04, 0.035], np.float32)
    d[..., :3] = rgb * (1 - 0.85 * m[..., None]) + col[None, None, :] * 0.85 * m[..., None]
    save_png(d, dst)


def main():
    global copied, skipped
    exp = os.path.join(ART, "character", "export")
    fbxs = sorted(glob.glob(os.path.join(exp, "Survivor_*.fbx")))
    if not fbxs:
        sys.exit("no survivors in art/character/export - run build_survivors.py first")
    for fbx in fbxs:
        name = os.path.splitext(os.path.basename(fbx))[0]
        out = os.path.join(DST, "Characters", name)
        put(fbx, os.path.join(out, name + ".fbx"))
        put(os.path.join(exp, name + ".json"), os.path.join(out, name + ".json"))
        for png in glob.glob(os.path.join(exp, name, "*.png")):
            base = os.path.basename(png)
            dst = os.path.join(out, base)
            if base.endswith("_Skin_Albedo.png"):
                put_skin_albedo(png, dst, png.replace("_Skin_Albedo.png", "_Hair_Albedo.png"),
                                scalp_tint=not os.path.exists(os.path.join(ART, "character", "hair", base.split("_")[0] + "_cards.png")))
            elif base.endswith("_Skin_Mask.png"):
                put_skin_mask(png, dst)
            elif base.endswith("_Hair_Albedo.png"):
                if os.path.exists(os.path.join(ART, "character", "hair", base.split("_")[0] + "_cards.png")):
                    put(png, dst)          # generated strand cards: already strand alpha
                else:
                    put_hair(png, dst, HAIR_BREAKUP.get(base.split("_")[0], 0.7))
            elif base.endswith("_Face_Albedo.png"):
                put_face(png, dst, LASH_ALPHA.get(base.split("_")[0], 1.0))
            else:
                put(png, dst)
    # the hunter (build_hunter.py): FBX + JSON + cloth atlas
    hfbx = os.path.join(exp, "Hunter.fbx")
    if os.path.exists(hfbx):
        out = os.path.join(DST, "Characters", "Hunter")
        put(hfbx, os.path.join(out, "Hunter.fbx"))
        put(os.path.join(exp, "Hunter.json"), os.path.join(out, "Hunter.json"))
        for png in glob.glob(os.path.join(exp, "Hunter", "*.png")):
            put(png, os.path.join(out, os.path.basename(png)))
    anims = sorted(glob.glob(os.path.join(ART, "anim", "fbx", "*.fbx")))
    if not anims:
        sys.exit("no clips in art/anim/fbx - run prep_mocap.py and convert_anims.py first")
    for fbx in anims:
        put(fbx, os.path.join(DST, "Animations", "Mocap", os.path.basename(fbx)))
    put(os.path.join(ART, "anim", "bvh", "manifest.json"), os.path.join(DST, "Animations", "Mocap", "manifest.json"))
    for zname, member, name in UAL:
        zpath = os.path.join(ART, "anim", "dl", zname)
        if not os.path.exists(zpath):
            sys.exit("missing " + zpath + " - run fetch_character_assets.py --only anims")
        dst = os.path.join(DST, "Animations", "UAL", name)
        with zipfile.ZipFile(zpath) as z:
            info = z.getinfo(member)
            if os.path.exists(dst) and os.path.getsize(dst) == info.file_size:
                skipped += 1
                continue
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            with z.open(info) as fi, open(dst, "wb") as fo:
                shutil.copyfileobj(fi, fo, 1 << 20)
            copied += 1
    print(f"[pack] {len(fbxs)} survivors, {len(anims)} mocap clips, {len(UAL)} UAL files: copied {copied}, unchanged {skipped}")


if __name__ == "__main__":
    main()
