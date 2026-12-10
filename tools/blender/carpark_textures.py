"""Hollow Hours - Car Park texture generator (owner: carpark-art).

Plain Python (Pillow + NumPy), no Blender needed. Writes art/generated/carpark/:
  cp_atlas_diff.png / _emis.png / _mask.png   2048x2048 atlas: 光陽パーキング signage, floor numbers, exit signs,
                                              machines, control panel, notices, floor paint (lines, numbers, arrows,
                                              hatching), car parts (plates, lamps, grilles, rims, taxi / van livery)
                                              mask = R metallic, G occlusion, B porosity, A smoothness
  cp_atlas.json                               {name: {"rect": [u0, v0, u1, v1] (v from bottom), "px": [x, y, w, h]}}
  cp_palette_diff.png / _mask.png / _emis.png 128x128 swatches (16x16 cells of 8 px) for every plain-colour part
  cp_palette.json                             {name: [u, v]} swatch centres + "_emis_scale"
  cp_decals_diff.png + cp_decals.json         1024x1024 multiply-decal atlas (white = no change): car shadow blobs,
                                              oil, tyre marks, leaves, tide lines, streaks, rust, cracks, soot
Also downloads two CC0 Poly Haven texture sets (garage_floor, concrete_slab_wall) into art/textures/ like
tools/fetch_assets.py does (no login, CC0; recorded in docs/CREDITS.md).
All brands are fictional (光陽パーキング / Kōyō Parking, 霧坂交通 taxi, あおば便 courier). Fonts: SIL OFL (art/fonts).
Run: python -I tools/blender/carpark_textures.py
"""
import zlib
import json, math, os, random, urllib.request
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
FONTS = os.path.join(ROOT, "art", "fonts")
TEXDIR = os.path.join(ROOT, "art", "textures")
OUT = os.path.join(ROOT, "art", "generated", "carpark")
os.makedirs(OUT, exist_ok=True)
R = random.Random(7)

# ============================================================== Poly Haven (CC0) downloads
PH_TEXTURES = ["garage_floor", "concrete_slab_wall"]
PH_MAPS = {"Diffuse": "diff", "nor_gl": "nor_gl", "Rough": "rough", "AO": "ao"}
UA = {"User-Agent": "hollowhours-dev"}


def _get(url, dest):
    if os.path.exists(dest) and os.path.getsize(dest) > 0:
        return
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=180) as r, open(dest + ".part", "wb") as f:
        f.write(r.read())
    os.replace(dest + ".part", dest)


def fetch():
    for t in PH_TEXTURES:
        folder = os.path.join(TEXDIR, t)
        if os.path.exists(os.path.join(folder, f"{t}_diff.jpg")) and os.path.exists(os.path.join(folder, f"{t}_rough.jpg")):
            continue
        info = json.load(urllib.request.urlopen(urllib.request.Request(f"https://api.polyhaven.com/files/{t}", headers=UA), timeout=60))
        for key, short in PH_MAPS.items():
            if key not in info or "2k" not in info[key]:
                continue
            fmt = "jpg" if "jpg" in info[key]["2k"] else "png"
            _get(info[key]["2k"][fmt]["url"], os.path.join(folder, f"{t}_{short}.{fmt}"))
        print("fetched", t, flush=True)


# ============================================================== fonts / text helpers
def font(name, size, weight=None):
    f = ImageFont.truetype(os.path.join(FONTS, name), max(6, int(size)))
    if weight is not None:
        try:
            f.set_variation_by_axes([weight])
        except Exception:
            pass
    return f


SANS = lambda s, w=700: font("NotoSansJP.ttf", s, w)
HEAVY = lambda s: font("DelaGothicOne.ttf", s)


def fit(fn, text, maxw, maxh, d):
    s = int(maxh * 1.2)
    while s > 6:
        f = fn(s)
        bb = d.textbbox((0, 0), text, font=f)
        if bb[2] - bb[0] <= maxw and bb[3] - bb[1] <= maxh:
            return f
        s = int(s * 0.94)
    return fn(6)


def tc(d, box, text, fn, fill, anchor="mm", scale=1.0):
    """Draw text fitted into box (x0, y0, x1, y1)."""
    x0, y0, x1, y1 = box
    f = fit(fn, text, (x1 - x0) * scale, (y1 - y0) * scale, d)
    bb = d.textbbox((0, 0), text, font=f)
    tw, th = bb[2] - bb[0], bb[3] - bb[1]
    if anchor == "mm":
        x = x0 + (x1 - x0 - tw) / 2 - bb[0]
    elif anchor == "lm":
        x = x0 - bb[0]
    else:
        x = x1 - tw - bb[0]
    d.text((x, y0 + (y1 - y0 - th) / 2 - bb[1]), text, font=f, fill=fill)


def vtext(d, box, text, fn, fill):
    x0, y0, x1, y1 = box
    n = len(text)
    step = (y1 - y0) / n
    for i, ch in enumerate(text):
        ch = {"ー": "丨"}.get(ch, ch)
        tc(d, (x0, y0 + i * step, x1, y0 + (i + 1) * step), ch, fn, fill, scale=0.9)


def noise(w, h, cell, seed):
    rng = np.random.default_rng(seed)
    g = rng.random((h // cell + 2, w // cell + 2)).astype(np.float32)
    im = Image.fromarray((g * 255).astype(np.uint8)).resize(((w // cell + 2) * cell, (h // cell + 2) * cell), Image.BICUBIC)
    return np.asarray(im, np.float32)[:h, :w] / 255.0


def weather(img, amount=0.18, seed=0, streaks=0.0):
    """Darken an RGB(A) image with cloudy grime and optional vertical streaks."""
    a = np.asarray(img.convert("RGB"), np.float32)
    h, w = a.shape[:2]
    n = noise(w, h, 24, seed) * 0.6 + noise(w, h, 6, seed + 1) * 0.4
    k = 1 - amount * np.clip(n * 1.4 - 0.2, 0, 1)
    if streaks > 0:
        col = noise(w, 4, 3, seed + 2)[0]
        k *= 1 - streaks * np.clip(col[None, :] * 1.6 - 0.8, 0, 1) * np.linspace(0.3, 1, h)[:, None]
    out = Image.fromarray(np.clip(a * k[..., None], 0, 255).astype(np.uint8), "RGB")
    if img.mode == "RGBA":
        out.putalpha(img.getchannel("A"))
    return out


# ============================================================== atlas packer
SIZE = 2048


class Atlas:
    def __init__(self, size):
        self.size = size
        self.diff = Image.new("RGBA", (size, size), (128, 128, 128, 255))
        self.emis = Image.new("RGB", (size, size), (0, 0, 0))
        self.mask = Image.new("RGBA", (size, size), (0, 255, 128, 90))
        self.rects = {}
        self.items = []
        self.x = self.y = self.row = 0
        self.pad = 4

    def put(self, name, diff, emis=None, metal=0, rough=0.5, porosity=0.2, mask=None, inset=0, after=None):
        """Queue an image; pack() places everything (tallest first). after(x, y) runs once placed."""
        w, h = diff.size
        if mask is None:
            mask = Image.new("RGBA", (w, h), (int(metal * 255), 255, int(porosity * 255), int((1 - rough) * 255)))
        self.items.append((name, diff.convert("RGBA"), emis, mask, inset, after))

    def pack(self):
        self.items.sort(key=lambda it: (-it[1].size[1], -it[1].size[0]))
        S = float(self.size)
        for name, diff, emis, mask, inset, after in self.items:
            w, h = diff.size
            if self.x + w + self.pad > self.size:
                self.x = 0
                self.y += self.row + self.pad
                self.row = 0
            assert self.y + h <= self.size, f"atlas full at {name}"
            x, y = self.x, self.y
            self.x += w + self.pad
            self.row = max(self.row, h)
            # bleed: an enlarged copy under the image so mips fade into the right colour
            big = diff.resize((w + 2 * self.pad, h + 2 * self.pad))
            self.diff.paste(big, (max(0, x - self.pad), max(0, y - self.pad)))
            self.diff.paste(diff, (x, y))
            if emis is not None:
                self.emis.paste(emis.convert("RGB"), (x, y))
            self.mask.paste(mask.resize((w + 2 * self.pad, h + 2 * self.pad)), (max(0, x - self.pad), max(0, y - self.pad)))
            self.mask.paste(mask, (x, y))
            self.rects[name] = {"rect": [(x + inset) / S, 1 - (y + h - inset) / S, (x + w - inset) / S, 1 - (y + inset) / S],
                                "px": [x, y, w, h]}
            if after:
                after(x, y)


# ============================================================== colours
LEVEL_COL = {1: (40, 160, 105), 2: (42, 104, 196), 3: (226, 138, 30), 4: (176, 58, 140)}
KOYO_BLUE = (18, 62, 140)
WHITE = (236, 236, 230)
GREEN_EXIT = (0, 150, 80)
YELLOW = (236, 182, 20)
BLACK = (18, 18, 20)


def panel(w, h, bg, border=None, radius=0):
    im = Image.new("RGBA", (w, h), bg + (255,))
    d = ImageDraw.Draw(im)
    if border:
        d.rounded_rectangle([1, 1, w - 2, h - 2], radius=radius, outline=border, width=max(2, w // 60))
    return im, d


def running_man(d, box, fill):
    """Original simple 'person running to a door' pictogram (exit), drawn from primitives."""
    x0, y0, x1, y1 = box
    w, h = x1 - x0, y1 - y0
    s = min(w, h)
    cx, cy = x0 + w * 0.42, y0 + h * 0.5
    def P(u, v):
        return (cx + u * s, cy + v * s)
    # door frame
    d.rectangle([x0 + w * 0.72, y0 + h * 0.1, x0 + w * 0.95, y0 + h * 0.92], outline=fill, width=max(2, int(s * 0.05)))
    d.ellipse([*P(-0.02, -0.42), *P(0.14, -0.26)], fill=fill)
    lw = max(3, int(s * 0.09))
    d.line([P(0.05, -0.22), P(-0.04, 0.08)], fill=fill, width=lw)              # torso
    d.line([P(0.04, -0.18), P(0.22, -0.06), P(0.3, -0.16)], fill=fill, width=lw)  # front arm
    d.line([P(0.02, -0.16), P(-0.16, -0.08), P(-0.26, 0.0)], fill=fill, width=lw)  # back arm
    d.line([P(-0.04, 0.08), P(0.14, 0.2), P(0.16, 0.38)], fill=fill, width=lw)  # front leg
    d.line([P(-0.04, 0.08), P(-0.12, 0.26), P(-0.3, 0.3)], fill=fill, width=lw)  # back leg


def arrow(d, box, direction, fill):
    x0, y0, x1, y1 = box
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    w, h = (x1 - x0) / 2, (y1 - y0) / 2
    pts = {"r": [(-1, -0.25), (0.2, -0.25), (0.2, -0.7), (1, 0), (0.2, 0.7), (0.2, 0.25), (-1, 0.25)],
           "u": [(-0.25, 1), (-0.25, -0.2), (-0.7, -0.2), (0, -1), (0.7, -0.2), (0.25, -0.2), (0.25, 1)]}
    p = pts["r" if direction in "rl" else "u"]
    if direction == "l":
        p = [(-a, b) for a, b in p]
    if direction == "d":
        p = [(a, -b) for a, b in p]
    d.polygon([(cx + a * w, cy + b * h) for a, b in p], fill=fill)


def stripes(w, h, c0, c1, period, angle=45):
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    t = (xx * math.cos(math.radians(angle)) + yy * math.sin(math.radians(angle))) / period
    m = (np.floor(t) % 2 == 0)[..., None]
    a = np.where(m, np.array(c0, np.float32), np.array(c1, np.float32))
    return Image.fromarray(a.astype(np.uint8), "RGB")


def paint_wear(img, seed, amount=0.35, transparent=True):
    """Worn floor paint: knock holes into the alpha (or towards grey) with noise."""
    im = img.convert("RGBA")
    a = np.asarray(im, np.float32)
    h, w = a.shape[:2]
    n = noise(w, h, 5, seed) * 0.5 + noise(w, h, 2, seed + 3) * 0.5
    keep = np.clip((n - amount) * 4.0, 0, 1)
    a[..., 3] *= keep
    return Image.fromarray(a.astype(np.uint8), "RGBA")


def floor_paint(w, h, draw_fn, seed, color=WHITE, wear=0.3):
    """Floor marking cell: the concrete is NOT in the atlas, the marking mesh carries the paint only.
    Paint pixels = colour; elsewhere = the marking quad must not exist, so these cells are cropped tight
    (lines) or drawn on a mid-grey that matches dusty concrete (numbers / text): the floor material shows
    under the transparent parts only in the preview; Unity uses opaque quads, so text cells get a concrete-grey
    background and the quad is kept tight around the glyphs."""
    im = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    draw_fn(d, color)
    return paint_wear(im, seed, wear)


# ============================================================== atlas content
def build_atlas():
    A = Atlas(SIZE)
    d0 = ImageDraw.Draw(Image.new("RGB", (8, 8)))

    # ---- big level signs (column / wall plates): coloured square, white number + F + 階
    for lv in range(1, 5):
        im, d = panel(256, 256, LEVEL_COL[lv])
        tc(d, (20, 18, 236, 190), f"{lv}F", HEAVY, WHITE)
        d.rectangle([20, 196, 236, 200], fill=WHITE)
        tc(d, (20, 206, 236, 246), f"{lv}階  LEVEL {lv}", lambda s: SANS(s, 800), WHITE)
        A.put(f"floor_{lv}F", weather(im, 0.16, lv), rough=0.45, inset=2)
        # stencil painted directly on concrete walls (stairwells): number only, transparent -> grey concrete bg
        im2 = Image.new("RGB", (192, 192), (120, 118, 112))
        d2 = ImageDraw.Draw(im2)
        tc(d2, (8, 8, 184, 150), f"{lv}F", HEAVY, LEVEL_COL[lv])
        tc(d2, (8, 152, 184, 186), "非常階段", lambda s: SANS(s, 800), (230, 228, 220))
        A.put(f"stencil_{lv}F", weather(im2, 0.25, 10 + lv), porosity=0.7, rough=0.8, inset=2)

    # ---- operator branding
    im, d = panel(512, 128, KOYO_BLUE)
    d.rounded_rectangle([12, 12, 116, 116], radius=14, fill=WHITE)
    tc(d, (16, 14, 112, 114), "P", HEAVY, KOYO_BLUE)
    tc(d, (130, 14, 500, 80), "光陽パーキング", lambda s: SANS(s, 900), WHITE)
    tc(d, (130, 84, 500, 116), "KŌYŌ PARKING  24H", lambda s: SANS(s, 700), (190, 210, 240))
    A.put("logo_koyo", weather(im, 0.12, 21), emis=Image.eval(im.convert("RGB"), lambda v: int(v * 0.55)), rough=0.3, inset=2)

    # pylon (street): tall P sign + vacancy box (emissive)
    im, d = panel(192, 640, KOYO_BLUE)
    d.rounded_rectangle([14, 14, 178, 178], radius=18, fill=WHITE)
    tc(d, (20, 20, 172, 172), "P", HEAVY, KOYO_BLUE)
    vtext(d, (40, 196, 152, 470), "光陽パーキング", lambda s: SANS(s, 900), WHITE)
    d.rectangle([22, 488, 170, 620], fill=(10, 12, 14))
    tc(d, (26, 492, 166, 560), "空", lambda s: SANS(s, 900), (60, 255, 120))
    tc(d, (26, 562, 166, 616), "24時間", lambda s: SANS(s, 800), (235, 235, 230))
    em = Image.eval(im.convert("RGB"), lambda v: int(v * 0.8))
    A.put("pylon", im, emis=em, rough=0.3, inset=2)

    # vacancy sign at the entrance (LED)
    im, d = panel(256, 112, (14, 14, 16))
    tc(d, (10, 8, 124, 104), "空車", lambda s: SANS(s, 900), (60, 255, 120))
    tc(d, (132, 8, 246, 104), "満車", lambda s: SANS(s, 900), (60, 22, 18))
    A.put("vacancy", im, emis=im.convert("RGB"), rough=0.2, inset=2)

    # ---- emergency exit signs (誘導灯): green, white running figure; L/R arrow variants. Emissive.
    for key, arr in (("exit", None), ("exit_l", "l"), ("exit_r", "r")):
        im, d = panel(256, 112, GREEN_EXIT)
        running_man(d, (8, 6, 132, 106), WHITE)
        if arr:
            arrow(d, (140, 24, 248, 88), arr, WHITE)
        else:
            tc(d, (138, 14, 250, 62), "非常口", lambda s: SANS(s, 900), WHITE)
            tc(d, (138, 66, 250, 100), "EXIT", lambda s: SANS(s, 800), WHITE)
        A.put("sign_" + key, im, emis=im.convert("RGB"), rough=0.2, inset=3)

    # ---- hanging direction signs (blue / green, white text)
    dirs = [("dir_exit_l", "出口", "EXIT", "l", (24, 110, 60)), ("dir_exit_r", "出口", "EXIT", "r", (24, 110, 60)),
            ("dir_up", "上り", "UP", "u", KOYO_BLUE), ("dir_down", "下り", "DOWN", "d", KOYO_BLUE),
            ("dir_stairs", "階段", "STAIRS", "r", (40, 44, 52)), ("dir_elev", "エレベーター", "LIFT", "l", (40, 44, 52))]
    for key, jp, en, a, bg in dirs:
        im, d = panel(384, 112, bg)
        d.rectangle([6, 6, 377, 105], outline=WHITE, width=3)
        arrow(d, (14, 18, 94, 94), a, WHITE)
        tc(d, (104, 10, 372, 70), jp, lambda s: SANS(s, 900), WHITE)
        tc(d, (104, 72, 372, 102), en, lambda s: SANS(s, 700), (220, 225, 230))
        A.put(key, weather(im, 0.12, zlib.crc32(key.encode()) % 97), emis=Image.eval(im.convert("RGB"), lambda v: int(v * 0.25)), rough=0.35, inset=3)

    # ---- height bar + sign
    im = stripes(512, 64, YELLOW, BLACK, 28)
    d = ImageDraw.Draw(im)
    d.rectangle([176, 6, 336, 58], fill=YELLOW)
    tc(d, (180, 8, 332, 56), "制限高 2.1m", lambda s: SANS(s, 900), BLACK)
    A.put("height_bar", weather(im, 0.25, 31), rough=0.5, inset=2)
    im, d = panel(256, 160, WHITE)
    d.ellipse([10, 10, 150, 150], outline=(200, 20, 20), width=12)
    tc(d, (28, 40, 132, 120), "2.1", HEAVY, BLACK)
    tc(d, (156, 20, 250, 80), "高さ", lambda s: SANS(s, 900), BLACK)
    tc(d, (156, 84, 250, 140), "制限", lambda s: SANS(s, 900), BLACK)
    A.put("height_sign", weather(im, 0.18, 32), rough=0.4, inset=2)
    A.put("hazard", weather(stripes(256, 64, YELLOW, BLACK, 22), 0.3, 33), rough=0.55, porosity=0.4)
    A.put("hazard_wide", weather(stripes(256, 256, YELLOW, BLACK, 36), 0.35, 34), rough=0.6, porosity=0.5)

    # ---- notices (white boards, small text)
    notices = [
        ("notice_cctv", "防犯カメラ作動中", "24時間録画しています\nSECURITY CAMERAS IN OPERATION", (200, 20, 30)),
        ("notice_theft", "車上荒らし注意", "車内に貴重品を\n置かないでください", (200, 20, 30)),
        ("notice_hours", "営業時間 24時間", "管理事務所 TEL 03-0000-0000\n光陽パーキング", KOYO_BLUE),
        ("notice_slow", "場内徐行", "歩行者に注意\nDRIVE SLOWLY", (30, 30, 34)),
        ("notice_idle", "アイドリングストップ", "エンジンを止めてください\nNO IDLING", (24, 110, 60)),
        ("notice_smoke", "禁煙", "場内全面禁煙\nNO SMOKING", (200, 20, 30)),
    ]
    for key, head, body, col in notices:
        im, d = panel(192, 256, (238, 238, 232))
        d.rectangle([0, 0, 191, 72], fill=col)
        tc(d, (8, 8, 184, 66), head, lambda s: SANS(s, 900), WHITE)
        lines = body.split("\n")
        for i, ln in enumerate(lines):
            tc(d, (10, 92 + i * 56, 182, 140 + i * 56), ln, lambda s: SANS(s, 700), (30, 30, 34))
        A.put(key, weather(im, 0.22, zlib.crc32(key.encode()) % 101, streaks=0.25), rough=0.35, porosity=0.3, inset=2)

    # rates board
    im, d = panel(256, 320, (238, 236, 228))
    d.rectangle([0, 0, 255, 60], fill=KOYO_BLUE)
    tc(d, (8, 6, 248, 54), "駐車料金", lambda s: SANS(s, 900), WHITE)
    rows = [("8:00-22:00", "30分 300円"), ("22:00-8:00", "60分 100円"), ("最大料金", "24時間 1,500円"), ("", "繰り返し適用")]
    for i, (a, b) in enumerate(rows):
        y = 74 + i * 58
        d.line([10, y + 54, 246, y + 54], fill=(160, 160, 160), width=2)
        tc(d, (10, y, 110, y + 50), a, lambda s: SANS(s, 700), (40, 40, 44), anchor="lm")
        tc(d, (112, y, 246, y + 50), b, lambda s: SANS(s, 800), (180, 20, 30), anchor="rm")
    A.put("rates", weather(im, 0.2, 40, streaks=0.2), rough=0.35, inset=2)

    # ---- machines (front faces)
    im, d = panel(256, 384, (70, 76, 84))
    d.rectangle([0, 0, 255, 54], fill=KOYO_BLUE)
    tc(d, (10, 6, 246, 48), "駐車券発行機", lambda s: SANS(s, 900), WHITE)
    d.rectangle([28, 72, 228, 170], fill=(8, 20, 24))
    tc(d, (36, 80, 220, 120), "いらっしゃいませ", lambda s: SANS(s, 700), (120, 230, 255))
    tc(d, (36, 124, 220, 162), "駐車券をお取りください", lambda s: SANS(s, 700), (120, 230, 255))
    d.ellipse([92, 196, 164, 268], fill=(200, 40, 30), outline=(30, 30, 30), width=4)
    tc(d, (96, 204, 160, 260), "押", lambda s: SANS(s, 900), WHITE)
    d.rectangle([70, 296, 186, 312], fill=(10, 10, 10))
    tc(d, (40, 318, 216, 346), "駐車券", lambda s: SANS(s, 700), WHITE)
    for k in range(8):
        d.ellipse([40 + k * 22, 356, 52 + k * 22, 368], fill=(30, 32, 36))
    em = Image.new("RGB", im.size, (0, 0, 0)); ImageDraw.Draw(em).rectangle([28, 72, 228, 170], fill=(40, 90, 100))
    ImageDraw.Draw(em).text((0, 0), "")
    em.paste(im.crop((28, 72, 228, 170)).convert("RGB"), (28, 72))
    A.put("ticket_machine", weather(im, 0.2, 41, streaks=0.3), emis=em, metal=0.3, rough=0.4, inset=2)

    im, d = panel(256, 384, (196, 198, 194))
    d.rectangle([0, 0, 255, 54], fill=KOYO_BLUE)
    tc(d, (10, 6, 246, 48), "精算機  PAY", lambda s: SANS(s, 900), WHITE)
    d.rectangle([24, 68, 232, 160], fill=(6, 14, 10))
    tc(d, (32, 76, 224, 116), "駐車券を入れてください", lambda s: SANS(s, 700), (140, 255, 170))
    tc(d, (32, 118, 224, 154), "料金  ---- 円", lambda s: SANS(s, 800), (140, 255, 170))
    for k, (lab, y) in enumerate((("駐車券", 180), ("硬貨", 236), ("紙幣", 292))):
        d.rectangle([30, y, 120, y + 40], fill=(50, 52, 56)); d.rectangle([44, y + 16, 106, y + 24], fill=(8, 8, 8))
        tc(d, (130, y, 230, y + 40), lab, lambda s: SANS(s, 700), (30, 30, 34), anchor="lm")
    d.rectangle([60, 344, 196, 372], fill=(30, 30, 34))
    em = Image.new("RGB", im.size, (0, 0, 0)); em.paste(im.crop((24, 68, 232, 160)).convert("RGB"), (24, 68))
    A.put("pay_machine", weather(im, 0.2, 42, streaks=0.3), emis=em, metal=0.3, rough=0.4, inset=2)

    # shutter control panel (4 fuse slots are modelled holes; the plate shows labels + dead lamps)
    im, d = panel(256, 320, (150, 154, 150))
    d.rectangle([0, 0, 255, 46], fill=(40, 44, 50))
    tc(d, (8, 4, 248, 42), "シャッター制御盤", lambda s: SANS(s, 900), WHITE)
    for i in range(4):
        x = 18 + i * 58
        d.rectangle([x, 70, x + 46, 160], fill=(36, 36, 38), outline=(20, 20, 20), width=3)
        tc(d, (x, 164, x + 46, 190), f"F{i + 1}", lambda s: SANS(s, 900), (20, 20, 24))
        d.ellipse([x + 15, 196, x + 31, 212], fill=(70, 20, 18))
    d.rectangle([20, 228, 236, 254], fill=YELLOW)
    tc(d, (24, 230, 232, 252), "ヒューズ交換時は電源を切ること", lambda s: SANS(s, 800), BLACK)
    d.ellipse([40, 264, 88, 312], fill=(60, 60, 62), outline=(20, 20, 20), width=3)
    d.rectangle([60, 270, 68, 306], fill=(200, 200, 200))
    tc(d, (98, 266, 160, 288), "開", lambda s: SANS(s, 900), (20, 20, 24)); tc(d, (98, 290, 160, 312), "閉", lambda s: SANS(s, 900), (20, 20, 24))
    d.ellipse([180, 266, 212, 298], fill=(60, 14, 12))
    A.put("ctrl_panel", weather(im, 0.28, 43, streaks=0.3), metal=0.5, rough=0.45, inset=2)

    # fire hose cabinet, electrical cabinet, lift door + call panel, out-of-order notice, booth sign
    im, d = panel(192, 256, (176, 22, 24))
    d.rectangle([10, 10, 181, 245], outline=(110, 10, 12), width=4)
    tc(d, (18, 30, 174, 110), "消火栓", lambda s: SANS(s, 900), WHITE)
    tc(d, (18, 116, 174, 150), "FIRE HOSE", lambda s: SANS(s, 800), WHITE)
    d.rectangle([150, 160, 166, 210], fill=(90, 8, 10))
    tc(d, (18, 214, 174, 240), "消火器 FIRE EXT.", lambda s: SANS(s, 700), WHITE)
    A.put("fire_cab", weather(im, 0.22, 44, streaks=0.35), metal=0.4, rough=0.35, inset=2)
    im, d = panel(192, 256, (150, 152, 146))
    d.rectangle([8, 8, 183, 247], outline=(90, 92, 88), width=4)
    d.rectangle([20, 24, 172, 60], fill=(240, 240, 236))
    tc(d, (22, 26, 170, 58), "配電盤 No.3", lambda s: SANS(s, 900), BLACK)
    d.polygon([(96, 84), (156, 184), (36, 184)], fill=YELLOW, outline=BLACK)
    tc(d, (80, 110, 112, 176), "!", lambda s: SANS(s, 900), BLACK)
    tc(d, (20, 192, 172, 222), "高電圧危険", lambda s: SANS(s, 900), (190, 16, 16))
    d.rectangle([162, 110, 174, 150], fill=(40, 40, 40))
    A.put("elec_cab", weather(im, 0.3, 45, streaks=0.35), metal=0.5, rough=0.45, inset=2)
    im, d = panel(256, 256, (150, 152, 154))
    a = np.asarray(im, np.float32); a[..., :3] *= (0.92 + 0.08 * noise(256, 256, 1, 46)[..., None] * np.linspace(0.9, 1.1, 256)[None, :, None])
    im = Image.fromarray(a.astype(np.uint8), "RGBA"); d = ImageDraw.Draw(im)
    d.line([128, 0, 128, 255], fill=(40, 40, 44), width=3)
    A.put("lift_door", weather(im, 0.2, 47, streaks=0.4), metal=0.9, rough=0.3, inset=2)
    im, d = panel(96, 192, (160, 162, 164))
    d.rectangle([20, 18, 76, 48], fill=(10, 10, 10))
    for k, y in enumerate((70, 116)):
        d.ellipse([30, y, 66, y + 36], fill=(200, 200, 196), outline=(60, 60, 60), width=3)
        arrow(d, (38, y + 8, 58, y + 28), "u" if k == 0 else "d", (60, 60, 60))
    d.rectangle([8, 156, 88, 186], fill=(245, 245, 235))
    tc(d, (10, 158, 86, 184), "故障中", lambda s: SANS(s, 900), (200, 10, 10))
    A.put("lift_panel", weather(im, 0.2, 48), metal=0.8, rough=0.35, inset=2)
    im, d = panel(160, 200, (246, 245, 238))
    tc(d, (8, 8, 152, 70), "故障中", lambda s: SANS(s, 900), (210, 10, 10))
    for i, ln in enumerate(("ご迷惑をおかけします", "復旧まで階段を", "ご利用ください", "管理事務所")):
        tc(d, (8, 80 + i * 28, 152, 104 + i * 28), ln, lambda s: SANS(s, 700), (30, 30, 30))
    d.rectangle([60, 0, 100, 10], fill=(200, 190, 140)); d.rectangle([60, 190, 100, 199], fill=(200, 190, 140))
    A.put("out_of_order", weather(im, 0.12, 49), rough=0.7, porosity=0.6, inset=2)
    im, d = panel(320, 72, (240, 240, 236))
    tc(d, (8, 6, 312, 66), "管理事務所  OFFICE", lambda s: SANS(s, 900), KOYO_BLUE)
    A.put("booth_sign", weather(im, 0.15, 50), emis=Image.eval(im.convert("RGB"), lambda v: int(v * 0.35)), rough=0.3, inset=2)
    im, d = panel(192, 64, (40, 120, 70))
    tc(d, (8, 4, 184, 60), "非常階段 A", lambda s: SANS(s, 900), WHITE)
    A.put("stairs_plate_A", im, emis=Image.eval(im.convert("RGB"), lambda v: int(v * 0.5)), rough=0.3, inset=2)
    im, d = panel(192, 64, (40, 120, 70))
    tc(d, (8, 4, 184, 60), "非常階段 B", lambda s: SANS(s, 900), WHITE)
    A.put("stairs_plate_B", im, emis=Image.eval(im.convert("RGB"), lambda v: int(v * 0.5)), rough=0.3, inset=2)
    # expressway sign (fictional route / places)
    im, d = panel(384, 192, (20, 110, 70))
    d.rectangle([6, 6, 377, 185], outline=WHITE, width=4)
    tc(d, (20, 16, 364, 66), "環状湾岸線  霧坂 2km", lambda s: SANS(s, 900), WHITE)
    tc(d, (20, 70, 364, 104), "KIRIZAKA 2km", lambda s: SANS(s, 700), WHITE)
    arrow(d, (30, 116, 120, 176), "u", WHITE)
    tc(d, (130, 118, 364, 174), "灯野 Akarino", lambda s: SANS(s, 800), WHITE)
    A.put("hw_sign", im, emis=Image.eval(im.convert("RGB"), lambda v: int(v * 0.3)), rough=0.3, inset=2)

    # ---- floor paint (opaque cells; quads are tight around the paint)
    def line_cell(col, seed):
        im = Image.new("RGBA", (32, 256), col + (255,))
        return weather(paint_cell(im, seed, 0.22), 0.25, seed)
    A.put("line_white", line_cell(WHITE, 60), rough=0.55, porosity=0.3, inset=3)
    A.put("line_yellow", line_cell(YELLOW, 61), rough=0.55, porosity=0.3, inset=3)
    A.put("hatch_yellow", weather(paint_cell(stripes_rgba(128, 128, YELLOW, 22), 62), 0.3, 62), rough=0.6, porosity=0.5, inset=2)
    A.put("hatch_white", weather(paint_cell(stripes_rgba(128, 128, WHITE, 22), 63), 0.3, 63), rough=0.6, porosity=0.5, inset=2)
    # text / arrows painted on concrete: concrete-grey background so the quad blends with the floor in the dark
    for key, txt in (("floor_slow", "徐行"), ("floor_stop", "止まれ"), ("floor_exit", "出口"), ("floor_up", "上り"), ("floor_down", "下り")):
        im = Image.new("RGBA", (256, 128), WHITE + (0,))
        d = ImageDraw.Draw(im)
        tc(d, (6, 6, 250, 122), txt, lambda s: SANS(s, 900), WHITE)
        A.put(key, weather(paint_cell(im, zlib.crc32(key.encode()) % 50), 0.3, zlib.crc32(key.encode()) % 70), rough=0.6, porosity=0.5, inset=3)
    for key, a in (("floor_arrow_up", "u"), ("floor_arrow_l", "l"), ("floor_arrow_r", "r")):
        im = Image.new("RGBA", (128, 256) if a == "u" else (256, 128), WHITE + (0,))
        d = ImageDraw.Draw(im)
        arrow(d, (6, 6, im.size[0] - 6, im.size[1] - 6), a, WHITE)
        A.put(key, weather(paint_cell(im, zlib.crc32(key.encode()) % 50), 0.3, 64), rough=0.6, porosity=0.5, inset=3)
    # bay numbers 1..99: 10 x 10 grid of 64x48 cells in one block (key num_NN)
    block = Image.new("RGBA", (640, 480), WHITE + (0,))
    d = ImageDraw.Draw(block)
    for n in range(100):
        cx, cy = (n % 10) * 64, (n // 10) * 48
        tc(d, (cx + 4, cy + 4, cx + 60, cy + 44), f"{n:02d}" if n else "P", HEAVY, WHITE)
    block = weather(paint_cell(block, 65, 0.16), 0.3, 65)
    def num_rects(x0, y0):
        for n in range(100):
            cx, cy = x0 + (n % 10) * 64 + 2, y0 + (n // 10) * 48 + 2
            A.rects[f"num_{n:02d}"] = {"rect": [cx / SIZE, 1 - (cy + 44) / SIZE, (cx + 60) / SIZE, 1 - cy / SIZE], "px": [cx, cy, 60, 44]}
    A.put("numbers", block, rough=0.6, porosity=0.5, after=num_rects)
    # level number painted big on the floor at ramp tops ("3F")
    for lv in range(1, 5):
        im = Image.new("RGBA", (192, 128), LEVEL_COL[lv] + (0,))
        d = ImageDraw.Draw(im)
        tc(d, (6, 6, 186, 122), f"{lv}F", HEAVY, LEVEL_COL[lv])
        A.put(f"floor_lv{lv}", weather(paint_cell(im, 66 + lv), 0.3, 66 + lv), rough=0.6, porosity=0.5, inset=3)

    A.pack()
    return A


CONCRETE_BG = (104, 101, 95)


def paint_cell(im, seed, wear=0.30):
    """Worn floor paint as an alpha cut-out (Unity: HollowHours/CarPark/WetLitCutout, cutoff 0.5): RGB = paint colour
    everywhere (no dark fringes in the mips), alpha = paint coverage with chips and scuffs knocked out."""
    a = np.asarray(im.convert("RGBA"), np.float32)
    h, w = a.shape[:2]
    n = noise(w, h, 4, seed) * 0.55 + noise(w, h, 2, seed + 9) * 0.45
    keep = np.clip((n - wear) * 4.0, 0, 1)
    cov = a[..., 3] / 255.0
    # spread the paint colour under the transparent texels (nearest painted colour ~ mean paint colour)
    if cov.max() > 0:
        mean = (a[..., :3] * cov[..., None]).sum((0, 1)) / max(1e-3, cov.sum())
        a[..., :3] = a[..., :3] * cov[..., None] + mean * (1 - cov[..., None])
    a[..., 3] = np.clip(cov * keep, 0, 1) * 255
    return Image.fromarray(a.astype(np.uint8), "RGBA")


def stripes_rgba(w, h, c0, period, angle=45):
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float32)
    t = (xx * math.cos(math.radians(angle)) + yy * math.sin(math.radians(angle))) / period
    m = (np.floor(t) % 2 == 0)
    a = np.zeros((h, w, 4), np.uint8)
    a[..., :3] = c0
    a[..., 3] = np.where(m, 255, 0)
    return Image.fromarray(a, "RGBA")


# ============================================================== car parts
PLATE_REGIONS = ["霧坂", "灯野", "澪川", "朧台", "霧坂"]
HIRA = "あいうえかきくけこさすせそたちつてとなにぬねのはひふほまみむめもやゆよらりるれろわ"


def plate(kind, seed):
    """Japanese-style licence plate (fictional regions): kind white | kei | green (commercial)."""
    r = random.Random(seed)
    bg, fg = {"white": ((236, 236, 228), (20, 70, 40)), "kei": ((238, 200, 30), (20, 20, 20)),
              "green": ((20, 90, 50), (236, 236, 228))}[kind]
    im, d = panel(128, 64, bg, border=fg, radius=4)
    cls = {"white": r.choice(["300", "330", "500", "530"]), "kei": r.choice(["580", "581"]), "green": r.choice(["400", "500", "501"])}[kind]
    tc(d, (20, 4, 108, 24), f"{r.choice(PLATE_REGIONS)} {cls}", lambda s: SANS(s, 800), fg)
    tc(d, (4, 26, 24, 58), r.choice(HIRA), lambda s: SANS(s, 800), fg)
    num = r.randint(1, 9999)
    s = f"{num // 100}-{num % 100:02d}" if num >= 100 else "・・" + str(num)
    tc(d, (26, 24, 124, 62), s, lambda s_: HEAVY(s_), fg)
    return weather(im, 0.15, seed).resize((112, 56), Image.LANCZOS)


def lamp(style, w, h, tail=False):
    im = Image.new("RGB", (w, h), (12, 12, 14))
    d = ImageDraw.Draw(im)
    em = Image.new("RGB", (w, h), (0, 0, 0))
    de = ImageDraw.Draw(em)
    if not tail:
        lens = (210, 214, 220)
        if style == 0:      # round (old kei / van)
            d.ellipse([w * 0.2, h * 0.08, w * 0.2 + h * 0.84, h * 0.92], fill=(60, 62, 66))
            d.ellipse([w * 0.24, h * 0.14, w * 0.18 + h * 0.8, h * 0.86], fill=lens)
            d.rectangle([w * 0.72, h * 0.35, w * 0.95, h * 0.65], fill=(220, 140, 40))
        elif style == 1:    # rectangular (taxi / old sedan)
            d.rectangle([w * 0.05, h * 0.15, w * 0.68, h * 0.85], fill=(60, 62, 66))
            d.rectangle([w * 0.08, h * 0.2, w * 0.65, h * 0.8], fill=lens)
            for k in range(6):
                d.line([w * 0.08 + k * w * 0.1, h * 0.2, w * 0.08 + k * w * 0.1, h * 0.8], fill=(170, 175, 180), width=2)
            d.rectangle([w * 0.72, h * 0.25, w * 0.95, h * 0.75], fill=(220, 140, 40))
        elif style == 2:    # swept modern
            d.polygon([(w * 0.02, h * 0.7), (w * 0.3, h * 0.12), (w * 0.98, h * 0.2), (w * 0.95, h * 0.62), (w * 0.4, h * 0.88)], fill=(40, 42, 46))
            d.ellipse([w * 0.42, h * 0.26, w * 0.66, h * 0.72], fill=lens)
            d.ellipse([w * 0.68, h * 0.28, w * 0.88, h * 0.64], fill=(190, 196, 204))
            d.line([w * 0.1, h * 0.7, w * 0.35, h * 0.25, w * 0.95, h * 0.26], fill=(230, 236, 240), width=3)
        else:               # slim LED
            d.polygon([(w * 0.02, h * 0.55), (w * 0.15, h * 0.25), (w * 0.98, h * 0.3), (w * 0.98, h * 0.6), (w * 0.2, h * 0.72)], fill=(30, 32, 36))
            for k in range(4):
                d.rectangle([w * (0.3 + k * 0.15), h * 0.38, w * (0.4 + k * 0.15), h * 0.52], fill=lens)
            d.line([w * 0.12, h * 0.58, w * 0.95, h * 0.58], fill=(240, 240, 240), width=3)
    else:
        red, amber, white = (150, 14, 16), (190, 110, 20), (200, 200, 200)
        if style == 0:
            d.rectangle([w * 0.05, h * 0.1, w * 0.95, h * 0.9], fill=red)
            d.rectangle([w * 0.05, h * 0.55, w * 0.45, h * 0.9], fill=amber)
            d.rectangle([w * 0.5, h * 0.55, w * 0.95, h * 0.9], fill=white)
        elif style == 1:
            d.ellipse([w * 0.08, h * 0.1, w * 0.48, h * 0.9], fill=red)
            d.ellipse([w * 0.52, h * 0.1, w * 0.92, h * 0.9], fill=amber)
        elif style == 2:
            d.polygon([(0, h * 0.2), (w, h * 0.35), (w, h * 0.8), (0, h * 0.85)], fill=(90, 8, 10))
            for k in range(5):
                d.rectangle([w * (0.1 + k * 0.16), h * 0.42, w * (0.2 + k * 0.16), h * 0.62], fill=(200, 30, 30))
        else:
            d.rectangle([w * 0.03, h * 0.15, w * 0.97, h * 0.85], fill=(120, 10, 12))
            d.rectangle([w * 0.03, h * 0.62, w * 0.97, h * 0.85], fill=(160, 160, 160))
        de.rectangle([0, 0, w, h], fill=(0, 0, 0))
    return im


def grille(style, w, h):
    im = Image.new("RGB", (w, h), (16, 16, 18))
    d = ImageDraw.Draw(im)
    if style == 0:
        for k in range(1, 7):
            d.line([4, k * h / 7, w - 4, k * h / 7], fill=(120, 122, 126), width=3)
    elif style == 1:
        for k in range(0, w, 10):
            d.line([k, 0, k, h], fill=(48, 48, 52), width=2)
        d.rectangle([0, 0, w - 1, h - 1], outline=(170, 172, 176), width=4)
    elif style == 2:
        for yy in range(0, h, 8):
            for xx in range((yy // 8) % 2 * 6, w, 12):
                d.polygon([(xx, yy + 4), (xx + 6, yy), (xx + 12, yy + 4), (xx + 6, yy + 8)], fill=(40, 40, 44))
    else:
        d.rectangle([0, h * 0.35, w, h * 0.65], fill=(150, 152, 156))
    # fictional emblem: ring with a wing stroke
    cx, cy = w / 2, h / 2
    d.ellipse([cx - h * 0.28, cy - h * 0.28, cx + h * 0.28, cy + h * 0.28], outline=(200, 202, 206), width=4)
    d.line([cx - h * 0.2, cy + h * 0.08, cx, cy - h * 0.14, cx + h * 0.2, cy + h * 0.08], fill=(200, 202, 206), width=4)
    return im


def rim(style, s=128):
    im = Image.new("RGB", (s, s), (14, 14, 14))
    d = ImageDraw.Draw(im)
    c = s / 2
    if style == 0:     # 5-spoke alloy
        d.ellipse([s * 0.06, s * 0.06, s * 0.94, s * 0.94], fill=(150, 152, 156))
        d.ellipse([s * 0.13, s * 0.13, s * 0.87, s * 0.87], fill=(28, 28, 30))
        for k in range(5):
            a = 2 * math.pi * k / 5 - math.pi / 2
            p = [(c + math.cos(a + o) * rr * s, c + math.sin(a + o) * rr * s) for o, rr in ((-0.32, 0.12), (-0.12, 0.42), (0.12, 0.42), (0.32, 0.12))]
            d.polygon(p, fill=(170, 172, 176))
        d.ellipse([c - s * 0.1, c - s * 0.1, c + s * 0.1, c + s * 0.1], fill=(130, 132, 136))
    elif style == 1:   # black steel + small hub
        d.ellipse([s * 0.06, s * 0.06, s * 0.94, s * 0.94], fill=(36, 36, 38))
        for k in range(8):
            a = 2 * math.pi * k / 8
            d.ellipse([c + math.cos(a) * s * 0.28 - 6, c + math.sin(a) * s * 0.28 - 6, c + math.cos(a) * s * 0.28 + 6, c + math.sin(a) * s * 0.28 + 6], fill=(10, 10, 10))
        d.ellipse([c - s * 0.13, c - s * 0.13, c + s * 0.13, c + s * 0.13], fill=(90, 92, 96))
    elif style == 2:   # silver hubcap
        d.ellipse([s * 0.06, s * 0.06, s * 0.94, s * 0.94], fill=(176, 178, 182))
        for k in range(12):
            a = 2 * math.pi * k / 12
            d.line([c + math.cos(a) * s * 0.18, c + math.sin(a) * s * 0.18, c + math.cos(a) * s * 0.42, c + math.sin(a) * s * 0.42], fill=(70, 72, 76), width=5)
        d.ellipse([c - s * 0.12, c - s * 0.12, c + s * 0.12, c + s * 0.12], fill=(200, 202, 206))
    else:              # 10-spoke dark alloy
        d.ellipse([s * 0.06, s * 0.06, s * 0.94, s * 0.94], fill=(70, 72, 76))
        d.ellipse([s * 0.12, s * 0.12, s * 0.88, s * 0.88], fill=(20, 20, 22))
        for k in range(10):
            a = 2 * math.pi * k / 10
            d.line([c, c, c + math.cos(a) * s * 0.4, c + math.sin(a) * s * 0.4], fill=(96, 98, 104), width=7)
        d.ellipse([c - s * 0.1, c - s * 0.1, c + s * 0.1, c + s * 0.1], fill=(60, 62, 66))
    # tyre ring outside the rim
    d.ellipse([0, 0, s - 1, s - 1], outline=(16, 16, 16), width=int(s * 0.06))
    return im


def build_car_atlas():
    A = Atlas(1024)
    build_car_parts(A)
    A.pack()
    return A


def build_car_parts(A):
    for k in range(4):
        A.put(f"head_{k}", lamp(k, 192, 96), rough=0.1, metal=0.2, inset=2)
        A.put(f"tail_{k}", lamp(k, 128, 96, tail=True), rough=0.1, inset=2)
        A.put(f"grille_{k}", grille(k, 256, 96), rough=0.35, metal=0.4, inset=2)
        A.put(f"rim_{k}", rim(k), rough=0.3, metal=0.9, inset=2)
    # plates: 60 unique (white / kei / green)
    for i in range(60):
        kind = "kei" if i % 4 == 1 else ("green" if i % 9 == 4 else "white")
        A.put(f"plate_{i:02d}", plate(kind, 1000 + i), rough=0.3, metal=0.4, inset=2)
    # taxi roof sign (andon) + windscreen vacancy plate (lights off: dark)
    im, d = panel(256, 96, (236, 230, 205))
    tc(d, (8, 6, 248, 62), "霧坂交通", lambda s: SANS(s, 900), (20, 80, 50))
    tc(d, (8, 64, 248, 90), "KIRIZAKA TAXI", lambda s: SANS(s, 800), (20, 80, 50))
    A.put("taxi_andon", im, emis=Image.eval(im.convert("RGB"), lambda v: int(v * 0.0)), rough=0.3, inset=2)
    im, d = panel(128, 48, (10, 10, 10))
    tc(d, (6, 4, 122, 44), "空車", lambda s: SANS(s, 900), (70, 12, 10))
    A.put("taxi_vacant", im, rough=0.2, inset=2)
    # courier livery
    im, d = panel(512, 128, (240, 240, 236))
    d.ellipse([10, 14, 110, 114], fill=(40, 150, 80))
    d.polygon([(30, 90), (60, 30), (92, 40), (70, 92)], fill=(240, 240, 236))
    d.line([36, 86, 84, 44], fill=(40, 150, 80), width=4)
    tc(d, (122, 10, 502, 76), "あおば便", lambda s: SANS(s, 900), (30, 120, 60))
    tc(d, (122, 78, 502, 118), "AOBA EXPRESS  宅配便", lambda s: SANS(s, 800), (60, 60, 64))
    A.put("van_logo", weather(im, 0.12, 70), rough=0.4, inset=2)
    # emissive lamp lens for the alarm hazard mesh (amber) and dim cabin LED
    A.put("lamp_amber", Image.new("RGB", (32, 32), (255, 150, 30)), emis=Image.new("RGB", (32, 32), (255, 140, 20)), rough=0.1, inset=4)


# ============================================================== palette
# name: (rgb, metal, rough, porosity, emission rgb (linear-ish, x _emis_scale) or None)
PAL = {
    # structure paint / fittings
    "cp_paint_white": ((0.74, 0.74, 0.70), 0, 0.5, 0.2, None),
    "cp_paint_yellow": ((0.80, 0.58, 0.05), 0, 0.5, 0.2, None),
    "cp_paint_black": ((0.03, 0.03, 0.03), 0, 0.5, 0.2, None),
    "cp_paint_grey": ((0.32, 0.33, 0.33), 0.2, 0.5, 0.2, None),
    "cp_paint_green": ((0.10, 0.28, 0.18), 0, 0.5, 0.2, None),
    "cp_door_steel": ((0.30, 0.34, 0.36), 0.5, 0.45, 0.1, None),
    "cp_lv1": (tuple(c / 255 for c in LEVEL_COL[1]), 0, 0.55, 0.3, None),
    "cp_lv2": (tuple(c / 255 for c in LEVEL_COL[2]), 0, 0.55, 0.3, None),
    "cp_lv3": (tuple(c / 255 for c in LEVEL_COL[3]), 0, 0.55, 0.3, None),
    "cp_lv4": (tuple(c / 255 for c in LEVEL_COL[4]), 0, 0.55, 0.3, None),
    "cp_galv": ((0.52, 0.54, 0.54), 0.85, 0.5, 0.05, None),
    "cp_steel_dark": ((0.08, 0.08, 0.085), 0.9, 0.45, 0.05, None),
    "cp_alu": ((0.62, 0.63, 0.64), 1.0, 0.35, 0.0, None),
    "cp_pvc": ((0.48, 0.49, 0.48), 0, 0.45, 0.1, None),
    "cp_pipe_red": ((0.45, 0.05, 0.04), 0.3, 0.45, 0.1, None),
    "cp_cable": ((0.02, 0.02, 0.02), 0, 0.4, 0.0, None),
    "cp_rubber": ((0.02, 0.02, 0.02), 0, 0.8, 0.1, None),
    "cp_glass_dark": ((0.02, 0.025, 0.03), 0, 0.05, 0.0, None),
    "cp_glass_booth": ((0.05, 0.06, 0.065), 0, 0.08, 0.0, None),
    "cp_wood": ((0.30, 0.20, 0.12), 0, 0.7, 0.5, None),
    "cp_cardboard": ((0.40, 0.29, 0.17), 0, 0.85, 0.9, None),
    "cp_paper": ((0.80, 0.78, 0.72), 0, 0.9, 0.9, None),
    "cp_cone": ((0.80, 0.20, 0.03), 0, 0.5, 0.1, None),
    "cp_leaf": ((0.24, 0.15, 0.06), 0, 0.8, 0.6, None),
    "cp_leaf_b": ((0.32, 0.22, 0.08), 0, 0.8, 0.6, None),
    "cp_can_red": ((0.55, 0.06, 0.05), 0.9, 0.3, 0.0, None),
    "cp_can_blue": ((0.07, 0.20, 0.55), 0.9, 0.3, 0.0, None),
    "cp_can_silver": ((0.6, 0.6, 0.62), 1.0, 0.3, 0.0, None),
    "cp_bottle": ((0.10, 0.22, 0.14), 0, 0.1, 0.0, None),
    "cp_plastic_white": ((0.70, 0.71, 0.70), 0, 0.4, 0.1, None),
    "cp_chair": ((0.06, 0.06, 0.07), 0, 0.6, 0.2, None),
    "cp_cover": ((0.42, 0.43, 0.44), 0, 0.85, 0.7, None),
    "cp_cover_b": ((0.16, 0.20, 0.30), 0, 0.85, 0.7, None),
    "cp_fixture": ((0.62, 0.62, 0.60), 0.2, 0.5, 0.1, None),
    "cp_tube_dead": ((0.55, 0.56, 0.55), 0, 0.3, 0.0, None),
    "cp_concrete_dark": ((0.10, 0.10, 0.10), 0, 0.9, 0.6, None),
    # emissive (lamps)
    "cp_tube_on": ((0.9, 0.95, 0.95), 0, 0.3, 0.0, (0.80, 1.00, 0.92)),
    "cp_tube_warm": ((0.95, 0.9, 0.8), 0, 0.3, 0.0, (1.00, 0.86, 0.66)),
    "cp_sodium": ((0.95, 0.7, 0.4), 0, 0.3, 0.0, (1.00, 0.55, 0.18)),
    "cp_bulkhead": ((0.9, 0.9, 0.85), 0, 0.3, 0.0, (1.00, 0.90, 0.75)),
    "cp_led_red": ((0.3, 0.02, 0.02), 0, 0.2, 0.0, (1.00, 0.05, 0.03)),
    "cp_led_green": ((0.02, 0.3, 0.1), 0, 0.2, 0.0, (0.10, 1.00, 0.35)),
    "cp_led_amber": ((0.3, 0.15, 0.02), 0, 0.2, 0.0, (1.00, 0.55, 0.08)),
    "cp_window_warm": ((0.5, 0.42, 0.3), 0, 0.3, 0.0, (0.55, 0.40, 0.24)),
    "cp_window_cool": ((0.42, 0.46, 0.5), 0, 0.3, 0.0, (0.30, 0.38, 0.48)),
    "cp_screen": ((0.05, 0.08, 0.1), 0, 0.1, 0.0, (0.15, 0.40, 0.48)),
    # car paints (metal, smooth clear coat)
    "car_white": ((0.78, 0.78, 0.76), 0.1, 0.22, 0.0, None),
    "car_pearl": ((0.82, 0.80, 0.74), 0.3, 0.2, 0.0, None),
    "car_silver": ((0.50, 0.52, 0.54), 0.8, 0.28, 0.0, None),
    "car_gunmetal": ((0.20, 0.21, 0.23), 0.8, 0.28, 0.0, None),
    "car_black": ((0.015, 0.015, 0.017), 0.4, 0.18, 0.0, None),
    "car_navy": ((0.03, 0.06, 0.16), 0.6, 0.24, 0.0, None),
    "car_wine": ((0.24, 0.03, 0.05), 0.6, 0.24, 0.0, None),
    "car_red": ((0.55, 0.04, 0.04), 0.3, 0.24, 0.0, None),
    "car_mint": ((0.55, 0.72, 0.64), 0.2, 0.26, 0.0, None),
    "car_cream": ((0.80, 0.74, 0.58), 0.1, 0.26, 0.0, None),
    "car_green": ((0.06, 0.18, 0.12), 0.6, 0.26, 0.0, None),
    "car_sky": ((0.36, 0.55, 0.72), 0.3, 0.26, 0.0, None),
    "car_brown": ((0.22, 0.14, 0.09), 0.6, 0.28, 0.0, None),
    "car_taxi_green": ((0.05, 0.28, 0.16), 0.3, 0.24, 0.0, None),
    "car_taxi_cream": ((0.82, 0.76, 0.56), 0.1, 0.24, 0.0, None),
    "car_trim": ((0.025, 0.025, 0.028), 0, 0.55, 0.05, None),
    "car_chrome": ((0.72, 0.72, 0.74), 1.0, 0.12, 0.0, None),
    "car_glass": ((0.012, 0.016, 0.02), 0, 0.03, 0.0, None),
    "car_tyre": ((0.025, 0.025, 0.025), 0, 0.75, 0.05, None),
    "car_under": ((0.03, 0.03, 0.03), 0, 0.8, 0.2, None),
    "car_interior": ((0.03, 0.03, 0.035), 0, 0.8, 0.3, None),
    "car_amber_on": ((0.5, 0.25, 0.03), 0, 0.2, 0.0, (1.0, 0.5, 0.06)),
    "car_head_on": ((0.9, 0.9, 0.9), 0, 0.2, 0.0, (1.0, 0.95, 0.85)),
}
PAL_EMIS_SCALE = 6.0      # _EmissionColor multiplier in Unity / Blender preview; swatch emission = rgb * strength / scale
PAL_EMIS_STRENGTH = {"cp_tube_on": 5.0, "cp_tube_warm": 4.0, "cp_sodium": 5.0, "cp_bulkhead": 3.5, "cp_led_red": 2.5,
                     "cp_led_green": 2.5, "cp_led_amber": 2.5, "cp_window_warm": 1.6, "cp_window_cool": 1.3,
                     "cp_screen": 1.8, "car_amber_on": 5.5, "car_head_on": 4.0}


def build_palette(cell=8, n=16):
    names = sorted(PAL)
    assert len(names) <= n * n
    px = cell * n
    dif = np.zeros((px, px, 3), np.uint8); msk = np.zeros((px, px, 4), np.uint8); emi = np.zeros((px, px, 3), np.uint8)
    meta = {}
    for i, name in enumerate(names):
        rgb, metal, rough, por, em = PAL[name]
        cx, cy = (i % n) * cell, (i // n) * cell
        # palette diffuse is imported as sRGB: store the sRGB encoding of the (linear) colour
        dif[cy:cy + cell, cx:cx + cell] = [int(round(255 * (min(1, c) ** (1 / 2.2)))) for c in rgb]
        msk[cy:cy + cell, cx:cx + cell] = [int(metal * 255), 255, int(por * 255), int((1 - rough) * 255)]
        if em:
            k = PAL_EMIS_STRENGTH.get(name, 2.0) / PAL_EMIS_SCALE
            emi[cy:cy + cell, cx:cx + cell] = [int(round(255 * min(1, c * k) ** (1 / 2.2))) for c in em]
        meta[name] = [(cx + cell / 2) / px, 1 - (cy + cell / 2) / px]
    Image.fromarray(dif, "RGB").save(os.path.join(OUT, "cp_palette_diff.png"))
    Image.fromarray(msk, "RGBA").save(os.path.join(OUT, "cp_palette_mask.png"))
    Image.fromarray(emi, "RGB").save(os.path.join(OUT, "cp_palette_emis.png"))
    meta["_emis_scale"] = PAL_EMIS_SCALE
    meta["_props"] = {k: {"rgb": list(v[0]), "metal": v[1], "rough": v[2], "porosity": v[3], "emit": list(v[4]) if v[4] else None,
                          "emit_strength": PAL_EMIS_STRENGTH.get(k, 2.0) if v[4] else 0} for k, v in PAL.items()}
    with open(os.path.join(OUT, "cp_palette.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, indent=1)
    return len(names)


# ============================================================== multiply decals (white = no change)
def build_decals(S=1024, n=4):
    c = S // n
    img = np.ones((S, S, 3), np.float32)
    meta = {}
    rng = np.random.default_rng(3)
    yy, xx = np.mgrid[0:c, 0:c].astype(np.float32)
    u, v = (xx + 0.5) / c * 2 - 1, (yy + 0.5) / c * 2 - 1

    def put(i, name, a, tint=(0.0, 0.0, 0.0)):
        """a = darkening amount 0..1 -> multiply colour lerp(white, tint, a)."""
        cx, cy = (i % n) * c, (i // n) * c
        a = np.clip(a, 0, 1)[..., None]
        img[cy:cy + c, cx:cx + c] = 1 - a * (1 - np.array(tint, np.float32))
        meta[name] = {"rect": [(cx + 2) / S, 1 - (cy + c - 2) / S, (cx + c - 2) / S, 1 - (cy + 2) / S]}

    def nz(cell, seed):
        return noise(c, c, cell, seed)
    # 0 car shadow: soft rounded rectangle (contact AO under a car), long axis = v
    d = np.maximum(np.abs(u) / 0.78, np.abs(v) / 0.9)
    put(0, "car_shadow", np.clip((1.12 - d) * 2.6, 0, 1) ** 1.4 * 0.85, (0.05, 0.05, 0.05))
    # 1 tyre marks: two soft parallel streaks along v
    a = (np.exp(-((u + 0.45) / 0.09) ** 2) + np.exp(-((u - 0.45) / 0.09) ** 2)) * (0.5 + 0.5 * nz(6, 11)) * np.clip(1 - np.abs(v) ** 6, 0, 1)
    put(1, "tyre_marks", a * 0.55, (0.12, 0.12, 0.12))
    # 2-4 oil stains
    for k in range(3):
        r_ = np.sqrt(u ** 2 + v ** 2) / (0.75 + 0.2 * nz(40, 20 + k) - 0.1)
        blob = np.clip((1 - r_) * 3, 0, 1) * (0.55 + 0.45 * nz(8, 30 + k))
        ring = np.exp(-((r_ - 0.85) / 0.06) ** 2) * 0.35
        put(2 + k, f"oil_{k}", np.clip(blob * 0.8 + ring, 0, 1), (0.08, 0.07, 0.06))
    # 5,6 leaves: scattered small leaf blots, brown tint
    for k in range(2):
        a = np.zeros((c, c), np.float32)
        r = random.Random(50 + k)
        for _ in range(70 if k == 0 else 40):
            lx, ly = r.uniform(-0.9, 0.9), r.uniform(-0.9, 0.9)
            if lx * lx + ly * ly > 0.9:
                continue
            ang = r.uniform(0, math.pi); ca, sa = math.cos(ang), math.sin(ang)
            du, dv = u - lx, v - ly
            pu, pv = du * ca + dv * sa, -du * sa + dv * ca
            s = r.uniform(0.035, 0.06)
            a = np.maximum(a, np.clip(1 - (pu / s) ** 2 - (pv / (s * 0.55)) ** 2, 0, 1) ** 0.3 * r.uniform(0.6, 0.95))
        put(5 + k, f"leaves_{k}", a, (0.42, 0.28, 0.12))
    # 7 tide line (dried puddle edge)
    r_ = np.sqrt(u ** 2 + (v * 1.3) ** 2) * (0.9 + 0.2 * nz(20, 61))
    put(7, "tide", np.exp(-((r_ - 0.75) / 0.05) ** 2) * 0.45 + np.clip(0.75 - r_, 0, 1) * 0.18, (0.35, 0.33, 0.3))
    # 8,9 vertical streaks (water/rust from parapets and mesh posts), top = v -1
    for k in range(2):
        cols = noise(c, 4, 3, 70 + k)[0]
        a = np.clip(cols[None, :] * 1.8 - 0.75, 0, 1) * np.clip(1 - (v + 1) / 2, 0, 1) ** 0.6 * np.clip(1 - np.abs(u) ** 4, 0, 1)
        put(8 + k, f"streak_{k}", a * 0.7, (0.3, 0.22, 0.15) if k else (0.25, 0.25, 0.25))
    # 10 dirt band (wall base): dark at bottom (v +1)
    put(10, "dirt_band", np.clip((v + 0.2) / 1.2, 0, 1) ** 1.5 * (0.6 + 0.4 * nz(10, 80)) * 0.75, (0.2, 0.18, 0.15))
    # 11 drain stain (radial)
    r_ = np.sqrt(u ** 2 + v ** 2)
    put(11, "drain_stain", np.clip(1 - r_, 0, 1) ** 1.2 * (0.6 + 0.4 * nz(5, 90)), (0.12, 0.11, 0.1))
    # 12 tyre track (ramp): single long track with tread blocks
    tread = (np.sin(v * 90) > 0.2).astype(np.float32)
    put(12, "tyre_track", np.exp(-(u / 0.35) ** 6) * (0.4 + 0.6 * tread) * 0.45 * (0.5 + 0.5 * nz(12, 95)), (0.15, 0.15, 0.15))
    # 13 soot (ceiling above lamps)
    put(13, "soot", np.clip(1 - np.sqrt(u ** 2 * 0.6 + v ** 2 * 2.2), 0, 1) ** 1.5 * 0.7 * (0.6 + 0.4 * nz(9, 99)), (0.1, 0.09, 0.08))
    # 14 cracks
    a = np.zeros((c, c), np.float32)
    r = random.Random(5)
    im = Image.new("L", (c, c), 0); dd = ImageDraw.Draw(im)
    for _ in range(4):
        x, y = r.uniform(0, c), r.uniform(0, c)
        pts = [(x, y)]
        ang = r.uniform(0, 2 * math.pi)
        for s in range(12):
            ang += r.uniform(-0.6, 0.6); x += math.cos(ang) * 16; y += math.sin(ang) * 16
            pts.append((x, y))
        dd.line(pts, fill=230, width=2)
    a = np.asarray(im.filter(ImageFilter.GaussianBlur(0.8)), np.float32) / 255
    put(14, "cracks", a * 0.8, (0.1, 0.1, 0.1))
    # 15 rust run (from bolts / mesh posts)
    cols = noise(c, 4, 2, 120)[0]
    a = np.clip(cols[None, :] * 2.0 - 1.2, 0, 1) * np.clip(1 - (v + 1) / 2, 0, 1) * np.exp(-(u / 0.4) ** 2)
    put(15, "rust_run", a * 0.9, (0.45, 0.22, 0.08))
    Image.fromarray((np.clip(img, 0, 1) * 255).astype(np.uint8), "RGB").save(os.path.join(OUT, "cp_decals_diff.png"))
    with open(os.path.join(OUT, "cp_decals.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, indent=1)


# ============================================================== steel mesh (alpha cut-out) + rain-on-floor helpers
def build_mesh_texture(s=256):
    """Welded steel mesh panel, 50 mm x 100 mm grid: one tile = 0.4 m x 0.4 m (8 x 4 cells)."""
    a = np.zeros((s, s), np.float32)
    cw, ch = s // 8, s // 4
    w = 3
    for i in range(9):
        a[:, max(0, i * cw - w // 2): i * cw + w // 2 + 1] = 1
    for j in range(5):
        a[max(0, j * ch - w // 2): j * ch + w // 2 + 1, :] = 1
    rgb = np.dstack([np.full((s, s), 150), np.full((s, s), 154), np.full((s, s), 152)]).astype(np.uint8)
    Image.fromarray(np.dstack([rgb, (a * 255).astype(np.uint8)]), "RGBA").save(os.path.join(OUT, "cp_mesh.png"))


if __name__ == "__main__":
    fetch()
    for key, A in (("cp_atlas", build_atlas()), ("cp_car", build_car_atlas())):
        A.diff.save(os.path.join(OUT, key + "_diff.png"))
        A.emis.save(os.path.join(OUT, key + "_emis.png"))
        A.mask.save(os.path.join(OUT, key + "_mask.png"))
        with open(os.path.join(OUT, key + ".json"), "w", encoding="utf-8") as f:
            json.dump(A.rects, f, indent=1, ensure_ascii=False)
        print(key, "entries", len(A.rects), "rows used to y =", A.y + A.row, "of", A.size)
    print("palette entries", build_palette())
    build_decals()
    build_mesh_texture()
    print("done ->", OUT)
