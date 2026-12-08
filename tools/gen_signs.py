"""Generate the Tokyo signage atlas for Hollow Hours.

Outputs (art/generated/):
  signs_atlas_diff.png   base colour
  signs_atlas_emis.png   emission mask (lit sign faces / neon)
  signs_atlas.json       {name: {"kind", "rect":[u0,v0,u1,v1] (0..1, v from bottom), "px":[x,y,w,h]}}

All shop names are fictional. Fonts are SIL OFL (Google Fonts).
Run: python tools/gen_signs.py
"""
import json, os, random
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FONTS = os.path.join(ROOT, "art", "fonts")
OUT = os.path.join(ROOT, "art", "generated")
SIZE = 4096
rng = random.Random(7)

def font(name, size, weight=None):
    f = ImageFont.truetype(os.path.join(FONTS, name), size)
    if weight is not None:
        try:
            f.set_variation_by_axes([weight])
        except Exception:
            pass
    return f

GOTHIC = lambda s: font("NotoSansJP.ttf", s, 800)
MINCHO = lambda s: font("NotoSerifJP.ttf", s, 800)
HEAVY = lambda s: font("DelaGothicOne.ttf", s)
BRUSH = lambda s: font("YujiSyuku.ttf", s)
POP = lambda s: font("RocknRollOne.ttf", s)
DECO = lambda s: font("KaiseiDecol.ttf", s)
REGGAE = lambda s: font("ReggaeOne.ttf", s)

# ----------------------------------------------------------------- packer
class Shelf:
    def __init__(self, size, pad=8):
        self.size, self.pad = size, pad
        self.x = self.y = self.h = 0
    def place(self, w, h):
        if self.x + w + self.pad > self.size:
            self.x, self.y, self.h = 0, self.y + self.h + self.pad, 0
        if self.y + h > self.size:
            raise RuntimeError("atlas full")
        pos = (self.x, self.y)
        self.x += w + self.pad
        self.h = max(self.h, h)
        return pos

diff = Image.new("RGB", (SIZE, SIZE), (40, 40, 40))
emis = Image.new("RGB", (SIZE, SIZE), (0, 0, 0))
shelf = Shelf(SIZE)
meta = {}

def grime(img, amount=0.35, seed=0):
    """Darken edges + speckle stains so signs look weathered, not printed."""
    w, h = img.size
    r = np.random.default_rng(seed)
    a = np.asarray(img).astype(np.float32) / 255.0
    yy, xx = np.mgrid[0:h, 0:w]
    edge = np.minimum.reduce([xx, yy, w - 1 - xx, h - 1 - yy]).astype(np.float32)
    edge = np.clip(edge / (0.12 * min(w, h) + 1), 0, 1)
    noise = r.random((h // 8 + 1, w // 8 + 1)).astype(np.float32)
    noise = np.asarray(Image.fromarray((noise * 255).astype(np.uint8)).resize((w, h), Image.BICUBIC)).astype(np.float32) / 255
    streak = r.random((1, w)).astype(np.float32) ** 3  # rain streaks running down
    streak = np.repeat(streak, h, 0) * np.linspace(0.2, 1.0, h)[:, None]
    dark = 1 - amount * (1 - edge) * 0.8 - amount * 0.35 * noise - amount * 0.5 * streak
    a = a * np.clip(dark, 0.3, 1)[..., None]
    return Image.fromarray(np.clip(a * 255, 0, 255).astype(np.uint8))

PENDING = []

SCALE = {"vending": 0.75, "noren": 0.67, "lantern": 0.67, "road": 0.75, "hsign": 0.75}

def put(name, kind, d_img, e_img):
    k = SCALE.get(kind, 1.0)
    if k != 1.0:
        sz = (int(d_img.size[0] * k), int(d_img.size[1] * k))
        d_img, e_img = d_img.resize(sz, Image.LANCZOS), e_img.resize(sz, Image.LANCZOS)
    PENDING.append((name, kind, d_img, e_img))

def pack_all():
    for name, kind, d_img, e_img in sorted(PENDING, key=lambda t: -t[2].size[1]):
        _place(name, kind, d_img, e_img)

def _place(name, kind, d_img, e_img):
    w, h = d_img.size
    x, y = shelf.place(w, h)
    diff.paste(d_img, (x, y))
    emis.paste(e_img, (x, y))
    ea = np.asarray(e_img, np.float32).reshape(-1, 3)
    lum = ea.sum(1)
    c = ea[lum > 60].mean(0) if (lum > 60).any() else np.array([255, 200, 150.0])
    c = (c / max(1.0, c.max())).round(3).tolist()
    meta[name] = {
        "color": c,
        "kind": kind,
        "px": [x, y, w, h],
        "rect": [x / SIZE, 1 - (y + h) / SIZE, (x + w) / SIZE, 1 - y / SIZE],
        "aspect": w / h,
    }

def text_center(d, box, text, f, fill, stroke=0, stroke_fill=None):
    x0, y0, x1, y1 = box
    bb = d.textbbox((0, 0), text, font=f, stroke_width=stroke)
    tw, th = bb[2] - bb[0], bb[3] - bb[1]
    d.text((x0 + (x1 - x0 - tw) / 2 - bb[0], y0 + (y1 - y0 - th) / 2 - bb[1]), text,
           font=f, fill=fill, stroke_width=stroke, stroke_fill=stroke_fill)

def vertical(d, box, text, fnt_fn, fill, stroke=0, stroke_fill=None):
    """Tategaki: one glyph per row, auto-sized to the box."""
    x0, y0, x1, y1 = box
    n = len(text)
    size = int(min((x1 - x0) * 0.82, (y1 - y0) / n * 0.92))
    f = fnt_fn(size)
    step = (y1 - y0) / n
    for i, ch in enumerate(text):
        ch = {"ー": "丨", "〜": "≀"}.get(ch, ch)
        text_center(d, (x0, y0 + i * step, x1, y0 + (i + 1) * step), ch, f, fill, stroke, stroke_fill)

def fit_font(fnt_fn, text, maxw, maxh, d):
    s = int(maxh)
    while s > 8:
        f = fnt_fn(s)
        bb = d.textbbox((0, 0), text, font=f)
        if bb[2] - bb[0] <= maxw and bb[3] - bb[1] <= maxh:
            return f
        s = int(s * 0.92)
    return fnt_fn(8)

# --------------------------------------------------------------- vertical lightbox signs
VSIGNS = [
    ("スナック夜光", (250, 245, 230), (150, 20, 60), GOTHIC, True),
    ("居酒屋みちくさ", (255, 250, 235), (20, 20, 20), MINCHO, True),
    ("焼鳥とり吉", (230, 40, 30), (255, 255, 255), BRUSH, True),
    ("カラオケ月", (20, 30, 90), (255, 230, 80), POP, True),
    ("中華そば", (250, 210, 40), (180, 20, 20), HEAVY, True),
    ("立ち飲みまるや", (255, 255, 255), (20, 60, 140), GOTHIC, True),
    ("質", (255, 255, 255), (200, 0, 0), MINCHO, True),
    ("喫茶灯", (60, 35, 20), (250, 220, 160), DECO, True),
    ("理容", (255, 255, 255), (30, 60, 170), GOTHIC, False),
    ("ホテル", (240, 240, 240), (210, 40, 120), REGGAE, True),
    ("麻雀", (20, 110, 60), (255, 255, 255), HEAVY, True),
    ("薬", (255, 255, 255), (220, 30, 30), GOTHIC, True),
]
for i, (txt, bg, fg, fn, lit) in enumerate(VSIGNS):
    w, h = 192, 192 * 4
    im = Image.new("RGB", (w, h), bg)
    d = ImageDraw.Draw(im)
    d.rectangle([6, 6, w - 7, h - 7], outline=fg, width=6)
    vertical(d, (18, 24, w - 18, h - 24), txt, fn, fg)
    em = im.copy() if lit else Image.new("RGB", (w, h))
    put(f"vsign_{i:02d}", "vsign", grime(im, 0.25, i), em)

# --------------------------------------------------------------- horizontal fascia signs
HSIGNS = [
    ("居酒屋 みちくさ", (245, 240, 225), (25, 25, 25), MINCHO, True),
    ("中華そば 一番星", (190, 20, 20), (255, 230, 120), HEAVY, True),
    ("焼鳥 とり吉", (30, 25, 20), (255, 245, 220), BRUSH, False),
    ("喫茶 灯", (70, 40, 25), (255, 225, 170), DECO, True),
    ("コインランドリー", (255, 255, 255), (20, 90, 200), GOTHIC, True),
    ("クリーニング 白波", (230, 245, 255), (0, 80, 160), GOTHIC, True),
    ("おでん 三吉", (250, 245, 230), (120, 30, 20), BRUSH, True),
    ("古本 しおり堂", (40, 50, 40), (230, 220, 180), MINCHO, False),
    ("たばこ", (200, 20, 20), (255, 255, 255), GOTHIC, True),
    ("スナック 夜光", (20, 0, 40), (255, 80, 200), POP, True),
    ("ゲームセンター", (10, 10, 30), (80, 220, 255), REGGAE, True),
    ("不動産 灯ヶ丘", (255, 255, 255), (0, 110, 60), GOTHIC, True),
]
for i, (txt, bg, fg, fn, lit) in enumerate(HSIGNS):
    w, h = 1024, 200
    im = Image.new("RGB", (w, h), bg)
    d = ImageDraw.Draw(im)
    d.rectangle([5, 5, w - 6, h - 6], outline=tuple(int(c * 0.6) for c in fg), width=5)
    f = fit_font(fn, txt, w - 80, h - 60, d)
    text_center(d, (0, 0, w, h), txt, f, fg)
    em = im.copy() if lit else Image.new("RGB", (w, h))
    put(f"hsign_{i:02d}", "hsign", grime(im, 0.3, 100 + i), em)

# --------------------------------------------------------------- neon (text glows, bg dark)
NEONS = [("酒", (255, 60, 90)), ("夜", (80, 200, 255)), ("OPEN", (255, 120, 40)),
         ("営業中", (255, 70, 160)), ("BAR 月", (120, 255, 180)), ("ラーメン", (255, 200, 60))]
for i, (txt, col) in enumerate(NEONS):
    w, h = 512, 256
    base = Image.new("RGB", (w, h), (12, 12, 14))
    d = ImageDraw.Draw(base)
    f = fit_font(POP, txt, w - 80, h - 70, d)
    glow = Image.new("RGB", (w, h))
    gd = ImageDraw.Draw(glow)
    text_center(gd, (0, 0, w, h), txt, f, col)
    glow_soft = glow.filter(ImageFilter.GaussianBlur(10))
    tube = Image.new("RGB", (w, h))
    text_center(ImageDraw.Draw(tube), (0, 0, w, h), txt, f, tuple(min(255, c + 150) for c in col))
    d_img = Image.composite(tube, base, tube.convert("L").point(lambda v: 255 if v > 30 else 0))
    e_img = Image.fromarray(np.clip(np.asarray(glow_soft, np.float32) * 0.8 + np.asarray(tube, np.float32), 0, 255).astype(np.uint8))
    put(f"neon_{i:02d}", "neon", d_img, e_img)

# --------------------------------------------------------------- akachochin (paper lanterns), wraps a cylinder
LANTERNS = [("焼鳥", (200, 30, 25)), ("酒", (205, 35, 25)), ("おでん", (215, 60, 30)),
            ("やきとり", (190, 25, 25)), ("居酒屋", (210, 40, 30)), ("祭", (230, 230, 220))]
for i, (txt, col) in enumerate(LANTERNS):
    w, h = 768, 384
    im = Image.new("RGB", (w, h), col)
    d = ImageDraw.Draw(im)
    for k in range(0, h, 18):  # bamboo ribs
        d.line([(0, k), (w, k)], fill=tuple(int(c * 0.82) for c in col), width=3)
    d.rectangle([0, 0, w, 26], fill=(25, 20, 18)); d.rectangle([0, h - 26, w, h], fill=(25, 20, 18))
    ink = (20, 15, 15) if col[0] < 220 or col[1] < 200 else (190, 20, 20)
    for cx in (w * 0.25, w * 0.75):  # text on front and back
        vertical(d, (cx - 80, 40, cx + 80, h - 40), txt, BRUSH, ink)
    em = Image.fromarray((np.asarray(im, np.float32) * 0.9).astype(np.uint8))
    em.paste((0, 0, 0), (0, 0, w, 26)); em.paste((0, 0, 0), (0, h - 26, w, h))
    put(f"lantern_{i:02d}", "lantern", grime(im, 0.2, 200 + i), em)

# --------------------------------------------------------------- noren (shop curtains), 3 panels
NOREN = [("ら", "ー", "めん", (20, 30, 70)), ("お", "で", "ん", (120, 25, 20)),
         ("営", "業", "中", (30, 30, 30)), ("ゆ", "", "", (30, 50, 120)), ("酒", "処", "", (60, 40, 20))]
for i, (a, b, c, col) in enumerate(NOREN):
    w, h = 768, 512
    im = Image.new("RGB", (w, h), col)
    d = ImageDraw.Draw(im)
    chars = [x for x in (a, b, c) if x]
    pw = w / max(1, len(chars))
    for k, ch in enumerate(chars):
        text_center(d, (k * pw, h * 0.12, (k + 1) * pw, h * 0.62), ch, fit_font(BRUSH, ch, pw * 0.8, h * 0.45, d), (245, 240, 230))
    for k in range(1, len(chars)):
        d.line([(k * pw, h * 0.08), (k * pw, h)], fill=tuple(int(v * 0.5) for v in col), width=6)
    put(f"noren_{i:02d}", "noren", grime(im, 0.35, 300 + i), Image.new("RGB", (w, h)))

# --------------------------------------------------------------- posters / notices (story flavour)
POSTERS = [
    ("貸店舗", "TENANT WANTED\n灯ヶ丘不動産", (255, 255, 255), (200, 0, 0)),
    ("尋ね人", "この人を探しています\n12月3日 渋谷駅付近", (250, 245, 230), (20, 20, 20)),
    ("避難所", "EVACUATION SITE\n→ 灯ヶ丘小学校", (0, 120, 70), (255, 255, 255)),
    ("休業", "都合により\n当分の間休業します", (255, 255, 240), (30, 30, 30)),
    ("祭", "灯ヶ丘 夏祭り\n八月十五日", (240, 200, 60), (140, 20, 20)),
    ("ライブ", "LIVE HOUSE 月\n毎週土曜", (20, 20, 20), (255, 60, 160)),
    ("注意", "ひったくりに\n注意!", (255, 220, 0), (0, 0, 0)),
    ("求人", "アルバイト募集\n時給1200円〜", (255, 255, 255), (0, 90, 180)),
]
for i, (big, small, bg, fg) in enumerate(POSTERS):
    w, h = 384, 544
    im = Image.new("RGB", (w, h), bg)
    d = ImageDraw.Draw(im)
    text_center(d, (20, 30, w - 20, h * 0.5), big, fit_font(HEAVY, big, w - 60, h * 0.36, d), fg)
    f = GOTHIC(30)
    for k, line in enumerate(small.split("\n")):
        text_center(d, (10, h * 0.58 + k * 54, w - 10, h * 0.58 + (k + 1) * 54), line, f, fg)
    if big == "尋ね人":  # blank photo box
        d.rectangle([w * 0.3, h * 0.83, w * 0.7, h * 0.97], outline=fg, width=3)
    im = im.rotate(rng.uniform(-1.5, 1.5), resample=Image.BICUBIC, fillcolor=bg)
    put(f"poster_{i:02d}", "poster", grime(im, 0.55, 400 + i), Image.new("RGB", (w, h)))

# --------------------------------------------------------------- vending machine fronts
for i, (body, accent) in enumerate([((235, 235, 240), (200, 20, 30)), ((30, 80, 170), (255, 255, 255)), ((250, 250, 250), (20, 140, 60))]):
    w, h = 640, 1152
    im = Image.new("RGB", (w, h), body)
    em = Image.new("RGB", (w, h))
    d, de = ImageDraw.Draw(im), ImageDraw.Draw(em)
    d.rectangle([0, 0, w, 90], fill=accent)
    text_center(d, (0, 0, w, 90), "つめた〜い", GOTHIC(48), (255, 255, 255) if accent != (255, 255, 255) else (30, 80, 170))
    win = [30, 110, w - 30, 760]
    d.rectangle(win, fill=(225, 235, 240))
    de.rectangle(win, fill=(70, 75, 80))  # backlight; drinks are copied in below
    cols, rows = 6, 4
    cw, rh = (win[2] - win[0]) / cols, (win[3] - win[1]) / rows
    for r_ in range(rows):
        for c_ in range(cols):
            x0 = win[0] + c_ * cw + cw * 0.22
            y0 = win[1] + r_ * rh + rh * 0.1
            bc = tuple(rng.randint(30, 240) for _ in range(3))
            d.rounded_rectangle([x0, y0, x0 + cw * 0.56, y0 + rh * 0.62], 10, fill=bc)
            d.rectangle([x0 + cw * 0.08, y0 + rh * 0.2, x0 + cw * 0.48, y0 + rh * 0.4], fill=(250, 250, 250))
            d.rectangle([x0 - cw * 0.1, y0 + rh * 0.68, x0 + cw * 0.66, y0 + rh * 0.8], fill=(20, 20, 20))
            price = rng.choice(["130", "150", "160", "180"])
            d.text((x0, y0 + rh * 0.66), price, font=GOTHIC(20), fill=(255, 60, 60))
            de.rectangle([x0 - cw * 0.08, y0 + rh * 0.69, x0 + cw * 0.2, y0 + rh * 0.79], fill=(255, 60, 60))
    # lit display: the drinks themselves glow (backlit), dimmer than the frame
    crop = im.crop(tuple(int(v) for v in win))
    em.paste(Image.fromarray((np.asarray(crop, np.float32) * 0.55).astype(np.uint8)), (int(win[0]), int(win[1])))
    d.rectangle([w * 0.62, 800, w - 40, 1000], fill=(60, 60, 65))  # coin panel
    d.rectangle([w * 0.67, 830, w - 60, 870], fill=(20, 20, 20))
    d.rectangle([40, 1030, w - 40, 1120], fill=(25, 25, 28))  # pickup flap
    text_center(d, (40, 1030, w - 40, 1120), "とりだしぐち", GOTHIC(30), (180, 180, 180))
    put(f"vending_{i:02d}", "vending", grime(im, 0.18, 500 + i), em)

# --------------------------------------------------------------- address plates, road markings
for i, txt in enumerate(["灯ヶ丘 三丁目 12", "灯ヶ丘 三丁目 14", "灯ヶ丘 二丁目 3", "宵町 一丁目 7"]):
    w, h = 512, 128
    im = Image.new("RGB", (w, h), (20, 70, 140))
    d = ImageDraw.Draw(im)
    text_center(d, (0, 0, w, h), txt, GOTHIC(56), (255, 255, 255))
    put(f"plate_{i:02d}", "plate", grime(im, 0.4, 600 + i), Image.new("RGB", (w, h)))

for i, txt in enumerate(["止まれ", "徐行", "スクールゾーン"]):
    w, h = 1024, 384
    im = Image.new("RGB", (w, h), (0, 0, 0))
    d = ImageDraw.Draw(im)
    col = (235, 235, 225) if i != 0 else (235, 235, 225)
    text_center(d, (0, 0, w, h), txt, fit_font(GOTHIC, txt, w - 40, h - 40, d), col)
    put(f"road_{i:02d}", "road", im, Image.new("RGB", (w, h)))  # black = transparent (cutout via diff luminance)

pack_all()
os.makedirs(OUT, exist_ok=True)
diff.save(os.path.join(OUT, "signs_atlas_diff.png"))
emis.save(os.path.join(OUT, "signs_atlas_emis.png"))
diff.resize((1024, 1024)).save(os.path.join(OUT, "signs_atlas_preview.png"))
with open(os.path.join(OUT, "signs_atlas.json"), "w", encoding="utf-8") as f:
    json.dump(meta, f, indent=1, ensure_ascii=False)
print(len(meta), "entries; used rows to y =", shelf.y + shelf.h)

# --------------------------------------------------------------- distant skyline windows (tileable, 8 floors x 8 bays)
def skyline(seed=3, n=8, px=1024):
    r = random.Random(seed)
    d = Image.new("RGB", (px, px), (28, 28, 30))
    e = Image.new("RGB", (px, px), (0, 0, 0))
    dd, de = ImageDraw.Draw(d), ImageDraw.Draw(e)
    cell = px // n
    for fy in range(n):
        for bx in range(n):
            x0, y0 = bx * cell + cell * 0.18, fy * cell + cell * 0.25
            x1, y1 = (bx + 1) * cell - cell * 0.18, (fy + 1) * cell - cell * 0.2
            roll = r.random()
            if roll < 0.22:
                c = r.choice([(255, 200, 130), (255, 225, 170), (210, 230, 255), (240, 240, 230)])
                k = r.uniform(0.35, 1.0)
                c = tuple(int(v * k) for v in c)
                dd.rectangle([x0, y0, x1, y1], fill=c)
                de.rectangle([x0, y0, x1, y1], fill=c)
            else:
                dd.rectangle([x0, y0, x1, y1], fill=(12, 14, 18))
        dd.rectangle([0, (fy + 1) * cell - 6, px, (fy + 1) * cell], fill=(40, 40, 42))
    d.save(os.path.join(OUT, "skyline_diff.png"))
    e.save(os.path.join(OUT, "skyline_emis.png"))

skyline()
print("skyline written")

# --------------------------------------------------------------- puddle masks (2x2 atlas, white = water)
def puddles(seed=9, px=1024):
    r = np.random.default_rng(seed)
    out = np.zeros((px, px), np.float32)
    h = px // 2
    for q in range(4):
        ox, oy = (q % 2) * h, (q // 2) * h
        base = np.zeros((h, h), np.float32)
        for octave, amp in ((8, 1.0), (16, 0.5), (32, 0.25), (64, 0.12)):
            n = r.random((octave, octave)).astype(np.float32)
            base += amp * np.asarray(Image.fromarray((n * 255).astype(np.uint8)).resize((h, h), Image.BICUBIC), np.float32) / 255
        yy, xx = np.mgrid[0:h, 0:h] / h - 0.5
        fall = 1 - np.clip(np.sqrt(xx ** 2 * 1.2 + yy ** 2) * 2.2, 0, 1)
        v = base / 1.87 * 0.55 + fall * 0.75
        m = np.clip((v - 0.62) / 0.06, 0, 1)
        out[oy:oy + h, ox:ox + h] = m
    img = Image.fromarray((out * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(2))
    rgba = Image.merge("RGBA", (Image.new("L", img.size, 8), Image.new("L", img.size, 9), Image.new("L", img.size, 10), img))
    rgba.save(os.path.join(OUT, "puddles.png"))

puddles()
print("puddles written")
