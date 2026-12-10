"""VENDING (Glass II) — procedural 2D art (plain Python + PIL, no Blender needed despite the folder).

    python -I tools/blender/build_vending_art.py

Writes art/generated/vending/:
  vnd_products.png (+ .json)   RGBA 2048x2048: 17 can fronts (256x512, alpha = can silhouette) for the machine windows and the
                               can-inspect UI, price/HOT-COLD button tags (lit + unlit), sold-out / in-preparation tags, plates 1-9
  vnd_products_emis.png        emission (backlit display)
  vnd_wraps.png (+ .json)      1024x1024: 3D can label wraps (256x128 per drink)
  vnd_atlas_diff.png / _emis.png (+ vnd_atlas.json)  2048x2048 machine + arcade signage (brand headers, coin panels, side ads,
                               zone signs, exit sign, vent panel, posters, shop fascias, recycle labels)
  vnd_palette_diff.png / _mask.png (+ vnd_palette.json)  128x128 swatches (machine body colours, trims); mask R metal G AO B porosity A smooth
  vnd_preview.png              contact sheet for review
All brands, products and shops are fictional. Fonts: SIL OFL (art/fonts, see docs/CREDITS.md).
Product data must match HollowHours.Trials.Vending.VendingCatalog (VendingPuzzle.cs) — same order and ids.
"""
import json, math, os, random
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
FONTS = os.path.join(ROOT, "art", "fonts")
OUT = os.path.join(ROOT, "art", "generated", "vending")
os.makedirs(OUT, exist_ok=True)
R = random.Random(23)

def font(name, size, weight=None):
    f = ImageFont.truetype(os.path.join(FONTS, name), int(size))
    if weight is not None:
        try: f.set_variation_by_axes([weight])
        except Exception: pass
    return f
GOTHIC = lambda s, w=800: font("NotoSansJP.ttf", s, w)
MINCHO = lambda s, w=800: font("NotoSerifJP.ttf", s, w)
HEAVY = lambda s: font("DelaGothicOne.ttf", s)
BRUSH = lambda s: font("YujiSyuku.ttf", s)
POP = lambda s: font("RocknRollOne.ttf", s)
DECO = lambda s: font("KaiseiDecol.ttf", s)

def tc(d, box, text, f, fill, stroke=0, sf=None, anchor_mid=True):
    x0, y0, x1, y1 = box
    bb = d.textbbox((0, 0), text, font=f, stroke_width=stroke)
    tw, th = bb[2] - bb[0], bb[3] - bb[1]
    d.text((x0 + (x1 - x0 - tw) / 2 - bb[0], y0 + (y1 - y0 - th) / 2 - bb[1]), text, font=f, fill=fill, stroke_width=stroke, stroke_fill=sf)

def fit(fn, text, maxw, maxh, d):
    s = int(maxh)
    while s > 8:
        f = fn(s); bb = d.textbbox((0, 0), text, font=f)
        if bb[2] - bb[0] <= maxw and bb[3] - bb[1] <= maxh: return f
        s = int(s * 0.92)
    return fn(8)

def vert(d, box, text, fn, fill, stroke=0, sf=None):
    x0, y0, x1, y1 = box; n = len(text)
    f = fn(int(min((x1 - x0) * 0.86, (y1 - y0) / n * 0.92)))
    step = (y1 - y0) / n
    for i, ch in enumerate(text):
        ch = {"ー": "丨", "〜": "丨"}.get(ch, ch)
        tc(d, (x0, y0 + i * step, x1, y0 + (i + 1) * step), ch, f, fill, stroke, sf)

# ---------------------------------------------------------------- data (mirror of VendingCatalog)
COL = {"red": (196, 30, 42), "blue": (28, 86, 178), "white": (236, 234, 228), "black": (24, 24, 26), "yellow": (236, 190, 30),
       "green": (32, 132, 70), "orange": (232, 112, 24), "purple": (104, 48, 128), "silver": (176, 180, 186)}
TYPE_JP = {"tea": "お茶", "coffee": "コーヒー", "soda": "炭酸", "juice": "ジュース", "soup": "スープ", "water": "水", "energy": "エナジー"}
PRODUCTS = [  # id, kanji, nameJP, nameEN, type, colour
    (0, "梅", "梅ソーダ", "PLUM SODA", "soda", "red"), (1, "苺", "いちごオレ", "STRAWBERRY MILK", "juice", "red"),
    (2, "茶", "緑茶 葉月", "HAZUKI GREEN TEA", "tea", "green"), (3, "瓜", "メロンソーダ", "MELON SODA", "soda", "green"),
    (4, "麦", "麦茶", "BARLEY TEA", "tea", "yellow"), (5, "粒", "コーンスープ", "CORN SOUP", "soup", "yellow"),
    (6, "柚", "ゆずスカッシュ", "YUZU SQUASH", "soda", "yellow"), (7, "柑", "みかん100", "MIKAN 100%", "juice", "orange"),
    (8, "焙", "ほうじ茶", "HOJICHA", "tea", "orange"), (9, "炭", "炭焼ブラック", "CHARCOAL BLACK", "coffee", "black"),
    (10, "雷", "イナズマ", "INAZUMA ENERGY", "energy", "black"), (11, "乳", "カフェオレ", "CAFE AU LAIT", "coffee", "white"),
    (12, "花", "ジャスミン茶", "JASMINE TEA", "tea", "white"), (13, "水", "天然水", "SPRING WATER", "water", "blue"),
    (14, "泡", "強炭酸水", "SPARKLING WATER", "soda", "blue"), (15, "餡", "おしるこ", "OSHIRUKO", "soup", "purple"),
    (16, "葡", "巨峰スカッシュ", "KYOHO GRAPE", "juice", "purple"),
]
MACHINES = [  # index, colour, brandJP, brandEN, emblem
    (0, "red", "アカツキ飲料", "AKATSUKI DRINKS", "鶴"), (1, "white", "シロタエ", "SHIROTAE", "兎"), (2, "green", "ミドリ園", "MIDORIEN", "葉"),
    (3, "black", "クロガネ珈琲", "KUROGANE COFFEE", "烏"), (4, "yellow", "ヒナタ", "HINATA", "星"), (5, "purple", "ムラサメ", "MURASAME", "月"),
    (6, "blue", "ナミマ", "NAMIMA", "波"), (7, "orange", "ユウヒ", "YUHI", "狐"), (8, "silver", "ギンレイ", "GINREI", "雪"),
]

def lum(c): return 0.3 * c[0] + 0.59 * c[1] + 0.11 * c[2]
def ink_on(c): return (250, 248, 240) if lum(c) < 150 else (24, 22, 20)
def mix(a, b, t): return tuple(int(a[i] * (1 - t) + b[i] * t) for i in range(3))

# ================================================================ can fronts (256x512 cells, RGBA)
CW, CH = 256, 512
def can_front(pid, kanji, nj, ne, typ, colname):
    base = COL[colname]
    im = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    body = Image.new("RGB", (CW, CH), base)
    d = ImageDraw.Draw(body)
    x0, x1, top, bot = 30, CW - 30, 70, CH - 40
    accent = ink_on(base)
    second = mix(base, (255, 255, 255), 0.55) if lum(base) < 150 else mix(base, (0, 0, 0), 0.45)
    # designs per type
    if typ == "tea":
        d.rectangle([x0, top + 40, x1, top + 64], fill=second)
        vert(d, (x0 + 18, top + 80, x0 + 92, bot - 80), nj.replace(" ", "")[:5], lambda s: MINCHO(s, 900), accent)
        tc(d, (x0 + 90, top + 90, x1 - 4, top + 270), kanji, BRUSH(150), accent)
    elif typ == "soda":
        for i in range(26):
            cx, cy, rr = R.uniform(x0, x1), R.uniform(top, bot), R.uniform(3, 11)
            d.ellipse([cx - rr, cy - rr, cx + rr, cy + rr], outline=second, width=2)
        d.ellipse([x0 + 14, top + 66, x1 - 14, top + 66 + (x1 - x0 - 28)], fill=accent)
        tc(d, (x0 + 14, top + 66, x1 - 14, top + 66 + (x1 - x0 - 28)), kanji, GOTHIC(124, 900), base)
        tc(d, (x0, top + 250, x1, top + 300), nj, fit(lambda s: POP(s), nj, x1 - x0 - 16, 40, d), accent)
    elif typ == "coffee":
        for y in range(top, bot, 22): d.line([x0, y, x1, y + 14], fill=second, width=3)
        d.rectangle([x0 + 18, top + 70, x1 - 18, top + 244], outline=(200, 160, 90), width=5)
        tc(d, (x0 + 10, top + 60, x1 - 10, top + 250), kanji, MINCHO(150, 900), (214, 170, 96) if lum(base) < 150 else (70, 44, 26))
        tc(d, (x0, top + 262, x1, top + 302), nj, fit(lambda s: GOTHIC(s, 900), nj, x1 - x0 - 12, 36, d), accent)
    elif typ == "soup":
        d.rectangle([x0, top + 84, x1, top + 252], fill=mix(base, (0, 0, 0), 0.38))
        for k in range(3):
            xs = x0 + 50 + k * 45
            d.arc([xs - 14, top + 40, xs + 14, top + 90], 270, 90, fill=(255, 255, 255), width=4)
        tc(d, (x0, top + 90, x1, top + 250), kanji, MINCHO(140, 900), (255, 248, 226))
        tc(d, (x0, top + 255, x1, top + 298), nj, fit(lambda s: GOTHIC(s, 900), nj, x1 - x0 - 12, 34, d), accent)
    elif typ == "juice":
        d.ellipse([x0 + 6, top + 60, x1 - 6, top + 60 + (x1 - x0 - 12)], fill=second)
        d.ellipse([x0 + 26, top + 80, x1 - 26, top + 40 + (x1 - x0 - 12)], fill=base)
        tc(d, (x0 + 26, top + 80, x1 - 26, top + 40 + (x1 - x0 - 12)), kanji, DECO(116), accent)
        tc(d, (x0, top + 262, x1, top + 302), nj, fit(lambda s: POP(s), nj, x1 - x0 - 12, 36, d), accent)
    elif typ == "water":
        for y in range(top + 20, bot, 16): d.arc([x0 - 40, y - 8, x1 + 40, y + 30], 200, 340, fill=second, width=2)
        tc(d, (x0, top + 70, x1, top + 240), kanji, MINCHO(150, 700), (255, 255, 255))
        tc(d, (x0, top + 250, x1, top + 296), nj, fit(lambda s: MINCHO(s, 800), nj, x1 - x0 - 12, 38, d), (255, 255, 255))
    else:  # energy
        d.polygon([(x0 + 120, top + 40), (x0 + 40, top + 200), (x0 + 100, top + 200), (x0 + 70, top + 330), (x1 - 20, top + 150), (x1 - 90, top + 150), (x1 - 40, top + 40)], fill=(240, 210, 20))
        d.ellipse([x0 + 34, top + 96, x1 - 34, top + 96 + (x1 - x0 - 68)], fill=(20, 20, 20), outline=(240, 210, 20), width=6)
        tc(d, (x0 + 34, top + 96, x1 - 34, top + 96 + (x1 - x0 - 68)), kanji, GOTHIC(100, 900), (240, 210, 20))
        tc(d, (x0, top + 262, x1, top + 302), nj, fit(lambda s: HEAVY(s), nj, x1 - x0 - 12, 36, d), (240, 210, 20))
    # EN name + type badge near the bottom
    tc(d, (x0, bot - 92, x1, bot - 62), ne, fit(lambda s: GOTHIC(s, 700), ne, x1 - x0 - 16, 22, d), accent)
    d.rounded_rectangle([x0 + 40, bot - 54, x1 - 40, bot - 22], 8, fill=accent)
    tc(d, (x0 + 40, bot - 54, x1 - 40, bot - 22), TYPE_JP[typ], GOTHIC(22, 900), base)
    # cylinder shading: dark edges, a soft specular stripe
    a = np.asarray(body, np.float32)
    xs = (np.arange(CW) - CW / 2) / ((x1 - x0) / 2)
    shade = np.clip(1 - 0.55 * np.abs(xs) ** 2.6, 0.25, 1.0)
    spec = np.exp(-((xs + 0.42) / 0.09) ** 2) * 70 + np.exp(-((xs - 0.55) / 0.05) ** 2) * 25
    a = a * shade[None, :, None] + spec[None, :, None]
    body = Image.fromarray(np.clip(a, 0, 255).astype(np.uint8))
    mask = Image.new("L", (CW, CH), 0); md = ImageDraw.Draw(mask)
    md.rounded_rectangle([x0, top, x1, bot], 18, fill=255)
    im.paste(body, (0, 0), mask)
    # aluminium top (lid + rim) and bottom rim
    d2 = ImageDraw.Draw(im)
    for y0_, y1_, c in ((top - 44, top + 10, (150, 152, 156)), (bot - 8, bot + 22, (120, 122, 126))):
        d2.rounded_rectangle([x0 + 8, y0_, x1 - 8, y1_], 20, fill=c + (255,))
    d2.ellipse([x0 + 20, top - 56, x1 - 20, top - 22], fill=(196, 198, 202, 255), outline=(110, 112, 116, 255), width=3)
    d2.rounded_rectangle([x0 + 70, top - 48, x0 + 128, top - 32], 6, fill=(90, 92, 96, 255))  # tab
    return im

# ================================================================ products atlas
SZ = 2048
prod = Image.new("RGBA", (SZ, SZ), (0, 0, 0, 0))
pemis = Image.new("RGB", (SZ, SZ), (0, 0, 0))
pmeta = {}
def rect_px(x, y, w, h):
    return [x / SZ, 1 - (y + h) / SZ, (x + w) / SZ, 1 - y / SZ]
for i, (pid, k, nj, ne, typ, col) in enumerate(PRODUCTS):
    x, y = (i % 8) * CW, (i // 8) * CH
    c = can_front(pid, k, nj, ne, typ, col)
    prod.paste(c, (x, y))
    e = Image.new("RGB", (CW, CH)); e.paste(Image.fromarray((np.asarray(c.convert("RGB"), np.float32) * 0.42).astype(np.uint8)), (0, 0), c.split()[3])
    pemis.paste(e, (x, y))
    pmeta[f"can_{pid:02d}"] = {"rect": rect_px(x, y, CW, CH), "px": [x, y, CW, CH]}
# dummy "in preparation" can (blank white dummy)
x, y = (17 % 8) * CW, (17 // 8) * CH
dummy = Image.new("RGBA", (CW, CH), (0, 0, 0, 0)); dd = ImageDraw.Draw(dummy)
dd.rounded_rectangle([30, 70, CW - 30, CH - 40], 18, fill=(214, 216, 214, 255))
dd.ellipse([50, 14, CW - 50, 48], fill=(190, 192, 196, 255))
vert(dd, (CW / 2 - 40, 140, CW / 2 + 40, 400), "準備中", lambda s: GOTHIC(s, 700), (140, 140, 140))
prod.paste(dummy, (x, y)); pmeta["can_dummy"] = {"rect": rect_px(x, y, CW, CH), "px": [x, y, CW, CH]}
pemis.paste(Image.fromarray((np.asarray(dummy.convert("RGB"), np.float32) * 0.35).astype(np.uint8)), (x, y), dummy.split()[3])
# starter can: the one you "already bought" — plain gunmetal with a 宵町 label and a question mark
x, y = (18 % 8) * CW, (18 // 8) * CH
st = Image.new("RGBA", (CW, CH), (0, 0, 0, 0)); sd = ImageDraw.Draw(st)
sd.rounded_rectangle([18, 40, CW - 18, CH - 26], 20, fill=(70, 74, 82, 255))
sd.rectangle([18, 40, CW - 18, 62], fill=(150, 152, 158, 255)); sd.rectangle([18, CH - 48, CW - 18, CH - 26], fill=(120, 122, 128, 255))
sd.ellipse([40, 8, CW - 40, 52], fill=(176, 178, 184, 255)); sd.ellipse([96, 20, CW - 96, 38], fill=(110, 112, 118, 255))
sd.rectangle([30, 110, CW - 30, 300], fill=(232, 228, 216, 255))
tc(sd, (30, 116, CW - 30, 266), "？", MINCHO(150, 900), (40, 36, 34))
tc(sd, (30, 262, CW - 30, 298), "宵町", GOTHIC(30, 900), (200, 40, 50))
tc(sd, (18, 318, CW - 18, 360), "YOIMACHI", GOTHIC(26, 800), (220, 222, 228))
tc(sd, (18, 366, CW - 18, 400), "裏をよく読め", GOTHIC(22, 800), (190, 194, 200))
tc(sd, (18, 400, CW - 18, 430), "READ THE BACK", GOTHIC(18, 800), (160, 164, 172))
sa = np.asarray(st, np.float32)
u = np.linspace(-1, 1, CW)[None, :, None]
shade = 0.62 + 0.38 * np.sqrt(np.clip(1 - u ** 2, 0, 1)) + 0.22 * np.exp(-((u + 0.45) ** 2) / 0.01)   # cylinder + a specular streak
sa[..., :3] = np.clip(sa[..., :3] * shade, 0, 255)
st = Image.fromarray(sa.astype(np.uint8), "RGBA")
prod.paste(st, (x, y)); pmeta["can_starter"] = {"rect": rect_px(x, y, CW, CH), "px": [x, y, CW, CH]}
pemis.paste(Image.fromarray((np.asarray(st.convert("RGB"), np.float32) * 0.3).astype(np.uint8)), (x, y), st.split()[3])

# tags (256x128) in the bottom quarter: COLD/HOT x price x lit; sold-out; preparation; plates 1-9
TW, TH = 256, 128
TY = 3 * CH
def tag(kind, price=0, lit=False):
    im = Image.new("RGB", (TW, TH), (18, 18, 20)); d = ImageDraw.Draw(im)
    em = Image.new("RGB", (TW, TH)); de = ImageDraw.Draw(em)
    if kind in ("cold", "hot"):
        band = (24, 78, 190) if kind == "cold" else (200, 28, 36)
        d.rectangle([0, 0, TW, 50], fill=band); de.rectangle([0, 0, TW, 50], fill=tuple(int(v * 0.8) for v in band))
        tc(d, (0, 0, TW, 50), "つめた〜い" if kind == "cold" else "あったか〜い", GOTHIC(30, 900), (255, 255, 255))
        tc(de, (0, 0, TW, 50), "つめた〜い" if kind == "cold" else "あったか〜い", GOTHIC(30, 900), (230, 230, 230))
        tc(d, (8, 56, 150, 124), f"{price}", HEAVY(52), (255, 70, 50)); tc(de, (8, 56, 150, 124), f"{price}", HEAVY(52), (255, 60, 40))
        d.text((128, 92), "円", font=GOTHIC(22, 800), fill=(255, 90, 70))
        bc = (120, 255, 150) if lit else (60, 62, 60)
        d.rounded_rectangle([168, 66, 244, 116], 10, fill=bc)
        if lit: de.rounded_rectangle([168, 66, 244, 116], 10, fill=(90, 255, 120))
    elif kind == "sold":
        d.rectangle([0, 0, TW, 50], fill=(40, 40, 44)); tc(d, (0, 0, TW, 50), "調整中", GOTHIC(28, 800), (150, 150, 150))
        d.rounded_rectangle([60, 64, 196, 116], 10, fill=(180, 20, 24)); tc(d, (60, 64, 196, 116), "売切", GOTHIC(34, 900), (255, 230, 230))
        de.rounded_rectangle([60, 64, 196, 116], 10, fill=(200, 20, 20))
    return im, em
tags = []
for kind in ("cold", "hot"):
    for price in (100, 200, 300):
        for lit in (False, True): tags.append((f"tag_{kind}_{price}_{'on' if lit else 'off'}", tag(kind, price, lit)))
tags.append(("tag_sold", tag("sold")))
for n in range(1, 10):
    im = Image.new("RGB", (TW, TH), (16, 30, 62)); d = ImageDraw.Draw(im)
    d.rectangle([4, 4, TW - 5, TH - 5], outline=(220, 220, 220), width=4)
    tc(d, (10, 6, 150, TH - 6), str(n), HEAVY(92), (255, 255, 255)); tc(d, (140, 20, 246, 70), "番", GOTHIC(40, 900), (255, 255, 255))
    tc(d, (140, 70, 246, 112), f"No.{n}", GOTHIC(26, 700), (200, 210, 230))
    em = Image.fromarray((np.asarray(im, np.float32) * 0.5).astype(np.uint8))
    tags.append((f"plate_{n}", (im, em)))
for i, (name, (im, em)) in enumerate(tags):
    x, y = (i % 8) * TW, TY + (i // 8) * TH
    prod.paste(im.convert("RGBA"), (x, y)); pemis.paste(em, (x, y))
    pmeta[name] = {"rect": rect_px(x, y, TW, TH), "px": [x, y, TW, TH]}
prod.save(os.path.join(OUT, "vnd_products.png")); pemis.save(os.path.join(OUT, "vnd_products_emis.png"))
json.dump(pmeta, open(os.path.join(OUT, "vnd_products.json"), "w"), indent=0)

# ================================================================ 3D can wraps (u around the can, v up)
WS = 1024; WW, WH = 256, 128
wraps = Image.new("RGB", (WS, WS), (128, 128, 128)); wmeta = {}
for i, (pid, k, nj, ne, typ, col) in enumerate(PRODUCTS):
    base = COL[col]; im = Image.new("RGB", (WW, WH), base); d = ImageDraw.Draw(im); ink = ink_on(base)
    d.rectangle([0, 0, WW, 12], fill=(160, 162, 166)); d.rectangle([0, WH - 10, WW, WH], fill=(130, 132, 136))
    for cx in (WW * 0.25, WW * 0.75):
        tc(d, (cx - 52, 18, cx + 52, 98), k, HEAVY(70) if typ in ("soda", "energy") else MINCHO(70, 900), ink)
    tc(d, (0, 98, WW, 118), nj, GOTHIC(16, 800), ink)
    x, y = (i % 4) * WW, (i // 4) * WH
    wraps.paste(im, (x, y)); wmeta[f"wrap_{pid:02d}"] = {"rect": [x / WS, 1 - (y + WH) / WS, (x + WW) / WS, 1 - y / WS]}
im = Image.new("RGB", (WW, WH), (70, 74, 82)); d = ImageDraw.Draw(im)
d.rectangle([0, 0, WW, 12], fill=(160, 162, 166)); d.rectangle([0, WH - 10, WW, WH], fill=(130, 132, 136))
for cx in (WW * 0.25, WW * 0.75):
    d.rectangle([cx - 46, 22, cx + 46, 96], fill=(232, 228, 216)); tc(d, (cx - 46, 22, cx + 46, 84), "？", MINCHO(56, 900), (40, 36, 34))
    tc(d, (cx - 46, 80, cx + 46, 96), "宵町", GOTHIC(13, 900), (200, 40, 50))
x, y = (17 % 4) * WW, (17 // 4) * WH
wraps.paste(im, (x, y)); wmeta["wrap_starter"] = {"rect": [x / WS, 1 - (y + WH) / WS, (x + WW) / WS, 1 - y / WS]}
wraps.save(os.path.join(OUT, "vnd_wraps.png")); json.dump(wmeta, open(os.path.join(OUT, "vnd_wraps.json"), "w"), indent=0)

# ================================================================ environment atlas (shelf packed)
AS = 2048
adiff = Image.new("RGB", (AS, AS), (40, 40, 40)); aemis = Image.new("RGB", (AS, AS)); ameta = {}
class Shelf:
    def __init__(s): s.x = s.y = s.h = 0
    def place(s, w, h):
        if s.x + w > AS: s.x, s.y, s.h = 0, s.y + s.h + 6, 0
        p = (s.x, s.y); s.x += w + 6; s.h = max(s.h, h); return p
shelf = Shelf()
def put(name, im, em=None):
    x, y = shelf.place(*im.size)
    adiff.paste(im, (x, y))
    if em is not None: aemis.paste(em, (x, y))
    w, h = im.size
    ameta[name] = {"rect": [x / AS, 1 - (y + h) / AS, (x + w) / AS, 1 - y / AS], "px": [x, y, w, h]}
def dim(im, k): return Image.fromarray((np.asarray(im, np.float32) * k).astype(np.uint8))
def grime(im, amt=0.3, seed=0):
    w, h = im.size; r = np.random.default_rng(seed); a = np.asarray(im).astype(np.float32) / 255
    yy, xx = np.mgrid[0:h, 0:w]; edge = np.clip(np.minimum.reduce([xx, yy, w - 1 - xx, h - 1 - yy]) / (0.1 * min(w, h) + 1), 0, 1)
    n = np.asarray(Image.fromarray((r.random((h // 8 + 1, w // 8 + 1)) * 255).astype(np.uint8)).resize((w, h), Image.BICUBIC), np.float32) / 255
    a = a * np.clip(1 - amt * (1 - edge) * 0.7 - amt * 0.3 * n, 0.35, 1)[..., None]
    return Image.fromarray(np.clip(a * 255, 0, 255).astype(np.uint8))

# machine brand headers (lit lightbox above the display)
for idx, col, bj, be, emb in MACHINES:
    base = COL[col]; im = Image.new("RGB", (512, 128), base); d = ImageDraw.Draw(im); ink = ink_on(base)
    d.ellipse([10, 10, 118, 118], fill=ink); tc(d, (10, 10, 118, 118), emb, MINCHO(78, 900), base)
    tc(d, (128, 8, 500, 82), bj, fit(lambda s: HEAVY(s), bj, 360, 66, d), ink)
    tc(d, (128, 84, 500, 120), be, GOTHIC(24, 700), ink)
    put(f"head_{idx}", grime(im, 0.12, idx), dim(im, 0.75 if lum(base) < 200 else 0.5))
# side panels (ad on the machine side), 4 designs
ads = [("冬は、あったか〜い。", "Warm up the winter.", (200, 40, 40)), ("のどに、ひとやすみ。", "A rest for your throat.", (30, 110, 70)),
       ("夜明けまで、もう一本。", "One more, till dawn.", (30, 50, 120)), ("つめた〜い、すっきり。", "Cold and clear.", (20, 120, 170))]
for i, (jp, en, c) in enumerate(ads):
    im = Image.new("RGB", (256, 512), mix(c, (255, 255, 255), 0.15)); d = ImageDraw.Draw(im)
    vert(d, (160, 30, 236, 470), jp.replace("、", "").replace("。", ""), lambda s: MINCHO(s, 900), (255, 255, 255))
    d.ellipse([20, 300, 150, 430], fill=mix(c, (0, 0, 0), 0.3)); tc(d, (20, 300, 150, 430), "飲", MINCHO(80, 900), (255, 240, 220))
    tc(d, (10, 450, 246, 500), en, fit(lambda s: GOTHIC(s, 700), en, 230, 26, d), (255, 255, 255))
    put(f"side_{i}", grime(im, 0.35, 40 + i))
# coin panel
im = Image.new("RGB", (256, 384), (52, 54, 58)); d = ImageDraw.Draw(im); em = Image.new("RGB", (256, 384)); de = ImageDraw.Draw(em)
d.rectangle([20, 20, 236, 80], fill=(10, 10, 10)); tc(d, (20, 20, 236, 80), "¥ 0", HEAVY(40), (255, 80, 40)); tc(de, (20, 20, 236, 80), "¥ 0", HEAVY(40), (255, 70, 30))
d.rounded_rectangle([90, 100, 166, 160], 8, fill=(150, 152, 156)); d.rectangle([124, 110, 132, 150], fill=(10, 10, 10))
tc(d, (20, 166, 236, 196), "100円玉のみ", GOTHIC(24, 900), (255, 220, 80)); tc(d, (20, 196, 236, 222), "¥100 COINS ONLY", GOTHIC(16, 700), (220, 220, 220))
d.rounded_rectangle([40, 240, 216, 290], 6, fill=(20, 20, 22)); tc(d, (40, 240, 216, 290), "紙幣 使用不可", GOTHIC(20, 700), (140, 140, 140))
d.ellipse([92, 300, 164, 372], fill=(150, 152, 156)); tc(d, (92, 300, 164, 372), "返却", GOTHIC(18, 900), (30, 30, 30))
put("coin_panel", grime(im, 0.25, 7), em)
# take-out flap + coin return labels
im = Image.new("RGB", (512, 128), (24, 24, 26)); d = ImageDraw.Draw(im)
tc(d, (0, 10, 512, 80), "とりだしぐち", GOTHIC(48, 900), (200, 200, 200)); tc(d, (0, 80, 512, 120), "PUSH ▶", GOTHIC(26, 700), (150, 150, 150))
put("flap", grime(im, 0.3, 8))
# display back panel (backlit white with a soft vertical gradient)
im = Image.new("RGB", (256, 256)); a = np.linspace(255, 205, 256)[:, None, None] * np.array([0.93, 0.97, 1.0])[None, None, :]
im = Image.fromarray(np.repeat(a, 256, 1).astype(np.uint8)); put("display_back", im, dim(im, 0.9))
# arcade sign, rest corner, zone signs, exit
im = Image.new("RGB", (1024, 192), (238, 236, 228)); d = ImageDraw.Draw(im)
d.rectangle([0, 0, 1024, 26], fill=(28, 96, 110)); tc(d, (20, 30, 700, 150), "宵町地下街", MINCHO(110, 900), (28, 40, 52))
tc(d, (20, 146, 700, 186), "YOIMACHI UNDERGROUND MALL", GOTHIC(30, 700), (60, 70, 80))
d.ellipse([780, 34, 920, 174], fill=(28, 96, 110)); tc(d, (780, 34, 920, 174), "宵", MINCHO(90, 900), (238, 236, 228))
put("sign_mall", grime(im, 0.3, 9), dim(im, 0.55))
im = Image.new("RGB", (512, 128), (30, 34, 40)); d = ImageDraw.Draw(im)
tc(d, (0, 6, 512, 84), "休憩コーナー", GOTHIC(64, 900), (240, 240, 236)); tc(d, (0, 84, 512, 122), "REST CORNER", GOTHIC(28, 700), (190, 190, 190))
put("sign_rest", grime(im, 0.2, 10), dim(im, 0.6))
for i, z in enumerate("ABC"):
    im = Image.new("RGB", (256, 256), (250, 200, 30)); d = ImageDraw.Draw(im)
    d.rectangle([8, 8, 248, 248], outline=(20, 20, 20), width=6); tc(d, (8, 8, 248, 190), z, HEAVY(170), (20, 20, 20))
    tc(d, (8, 186, 248, 244), f"{z}列 ROW {z}", GOTHIC(34, 900), (20, 20, 20))
    put(f"zone_{z}", grime(im, 0.15, 11 + i), dim(im, 0.8))
im = Image.new("RGB", (512, 192), (16, 150, 72)); d = ImageDraw.Draw(im)
d.rectangle([14, 20, 150, 172], fill=(255, 255, 255))
d.polygon([(82, 34), (130, 92), (100, 92), (100, 160), (64, 160), (64, 92), (34, 92)], fill=(16, 150, 72))
tc(d, (160, 20, 500, 120), "出口 A2", GOTHIC(78, 900), (255, 255, 255)); tc(d, (160, 118, 500, 172), "EXIT A2  ↑ 宵町通り", GOTHIC(30, 700), (230, 255, 236))
put("sign_exit", im, dim(im, 0.95))
# vent panel
im = Image.new("RGB", (256, 384), (210, 200, 170)); d = ImageDraw.Draw(im)
d.rectangle([0, 0, 256, 80], fill=(190, 30, 30)); tc(d, (0, 0, 256, 54), "非常換気", GOTHIC(48, 900), (255, 255, 255)); tc(d, (0, 50, 256, 80), "EMERGENCY VENT", GOTHIC(20, 800), (255, 230, 230))
for y in range(100, 250, 18): d.line([30, y, 226, y], fill=(120, 110, 90), width=6)
tc(d, (10, 260, 246, 300), "レバーを回し続ける", GOTHIC(24, 900), (40, 30, 20)); tc(d, (10, 300, 246, 330), "Keep cranking the lever", GOTHIC(18, 700), (60, 50, 40))
d.rectangle([10, 340, 246, 374], fill=(240, 200, 30)); tc(d, (10, 340, 246, 374), "ガス発生時のみ使用", GOTHIC(20, 900), (30, 30, 30))
put("vent_panel", grime(im, 0.35, 12))
# posters
posters = [
    ("足元注意", "WATCH YOUR STEP", "床がぬれています", (240, 200, 30), (20, 20, 20)),
    ("節電中", "POWER SAVING", "一部の照明を消灯しています", (30, 60, 110), (240, 240, 240)),
    ("探しています", "MISSING CAT", "黒猫「すず」 赤い首輪", (240, 236, 226), (30, 30, 30)),
    ("地下街ご案内", "MALL GUIDE", "A2出口 → 宵町通り", (28, 96, 110), (250, 250, 250)),
]
for i, (t1, t2, t3, bg, fg) in enumerate(posters):
    im = Image.new("RGB", (256, 384), bg); d = ImageDraw.Draw(im)
    tc(d, (10, 14, 246, 110), t1, fit(lambda s: GOTHIC(s, 900), t1, 230, 86, d), fg); tc(d, (10, 110, 246, 140), t2, GOTHIC(22, 800), fg)
    if i == 2:
        d.ellipse([70, 160, 186, 276], fill=(20, 20, 20)); d.polygon([(80, 180), (92, 140), (110, 170)], fill=(20, 20, 20)); d.polygon([(146, 170), (164, 140), (176, 180)], fill=(20, 20, 20))
        d.ellipse([100, 200, 114, 212], fill=(230, 200, 60)); d.ellipse([142, 200, 156, 212], fill=(230, 200, 60))
    elif i == 3:
        for k in range(6): d.rectangle([24 + (k % 3) * 72, 160 + (k // 3) * 60, 84 + (k % 3) * 72, 208 + (k // 3) * 60], outline=fg, width=3)
        d.rectangle([24, 290, 232, 300], fill=(240, 200, 30))
    else:
        d.polygon([(128, 160), (60, 290), (196, 290)], outline=fg, width=8); tc(d, (100, 190, 156, 280), "!", HEAVY(70), fg)
    tc(d, (10, 310, 246, 370), t3, fit(lambda s: GOTHIC(s, 800), t3, 230, 30, d), fg)
    put(f"poster_{i}", grime(im.rotate(R.uniform(-1.5, 1.5), resample=Image.BICUBIC, fillcolor=bg), 0.5, 20 + i))
# shuttered shop fascias (dead; one flickers in Unity via its emission)
shops = [("喫茶 ともしび", "COFFEE TOMOSHIBI", (90, 50, 30), (250, 230, 200)), ("宵町薬局", "YOIMACHI PHARMACY", (30, 120, 90), (255, 255, 255)),
         ("靴・鞄 修理", "SHOE & BAG REPAIR", (200, 190, 170), (40, 40, 40)), ("古書 月読堂", "TSUKUYOMI BOOKS", (40, 40, 60), (230, 210, 150)),
         ("花のいろ", "FLOWERS IRO", (236, 220, 226), (150, 40, 80)), ("宵町そば", "YOIMACHI SOBA", (30, 30, 30), (240, 240, 240))]
for i, (jp, en, bg, fg) in enumerate(shops):
    im = Image.new("RGB", (1024, 160), bg); d = ImageDraw.Draw(im)
    tc(d, (20, 6, 1004, 112), jp, fit(lambda s: MINCHO(s, 900) if i % 2 else GOTHIC(s, 900), jp, 900, 96, d), fg)
    tc(d, (20, 112, 1004, 152), en, GOTHIC(30, 700), fg)
    put(f"shop_{i}", grime(im, 0.45, 30 + i), dim(im, 0.5))
for i, (jp, en, c) in enumerate([("かん・びん", "CANS / BOTTLES", (30, 90, 170)), ("ペットボトル", "PET BOTTLES", (220, 120, 20))]):
    im = Image.new("RGB", (256, 128), c); d = ImageDraw.Draw(im)
    tc(d, (0, 6, 256, 80), jp, fit(lambda s: GOTHIC(s, 900), jp, 236, 60, d), (255, 255, 255)); tc(d, (0, 80, 256, 120), en, GOTHIC(20, 800), (255, 255, 255))
    put(f"bin_{i}", grime(im, 0.3, 50 + i))
im = Image.new("RGB", (512, 64), (240, 200, 20)); d = ImageDraw.Draw(im)
for x in range(-64, 512, 64): d.polygon([(x, 64), (x + 32, 64), (x + 64, 0), (x + 32, 0)], fill=(20, 20, 20))
put("hazard", grime(im, 0.3, 60))
im = Image.new("RGB", (512, 128), (230, 230, 226)); d = ImageDraw.Draw(im)
tc(d, (10, 6, 502, 80), "シャッター前 物を置かないで", fit(lambda s: GOTHIC(s, 900), "シャッター前 物を置かないで", 480, 60, d), (180, 30, 30))
tc(d, (10, 84, 502, 120), "KEEP CLEAR OF THE SHUTTER", GOTHIC(26, 800), (60, 60, 60)); put("shutter_note", grime(im, 0.4, 61))
adiff.save(os.path.join(OUT, "vnd_atlas_diff.png")); aemis.save(os.path.join(OUT, "vnd_atlas_emis.png"))
json.dump(ameta, open(os.path.join(OUT, "vnd_atlas.json"), "w"), indent=0)

# ================================================================ palette (8x8 px swatches in a 128 texture)
PAL = {  # name: (rgb 0..1, rough, metal, porosity)
    "VP_body_red": ((0.55, 0.035, 0.04), 0.35, 0.3, 0.05), "VP_body_white": ((0.78, 0.78, 0.76), 0.35, 0.2, 0.05),
    "VP_body_green": ((0.04, 0.26, 0.11), 0.35, 0.3, 0.05), "VP_body_black": ((0.03, 0.03, 0.032), 0.3, 0.4, 0.05),
    "VP_body_yellow": ((0.78, 0.52, 0.03), 0.35, 0.3, 0.05), "VP_body_purple": ((0.19, 0.06, 0.28), 0.35, 0.3, 0.05),
    "VP_body_blue": ((0.03, 0.14, 0.48), 0.35, 0.3, 0.05), "VP_body_orange": ((0.78, 0.22, 0.03), 0.35, 0.3, 0.05),
    "VP_body_silver": ((0.55, 0.57, 0.6), 0.28, 0.9, 0.0),
    "VP_trim": ((0.06, 0.06, 0.065), 0.45, 0.6, 0.05), "VP_chrome": ((0.72, 0.72, 0.74), 0.15, 1.0, 0.0),
    "VP_plastic_dark": ((0.025, 0.025, 0.028), 0.55, 0.0, 0.1), "VP_ceiling": ((0.62, 0.61, 0.57), 0.8, 0.0, 0.3),
    "VP_grid": ((0.55, 0.55, 0.55), 0.4, 0.8, 0.0), "VP_duct": ((0.42, 0.43, 0.44), 0.5, 0.7, 0.05),
    "VP_pipe_red": ((0.4, 0.04, 0.03), 0.5, 0.2, 0.1), "VP_cable": ((0.02, 0.02, 0.02), 0.4, 0.0, 0.0),
    "VP_bench": ((0.32, 0.18, 0.08), 0.5, 0.0, 0.3), "VP_bench_frame": ((0.12, 0.12, 0.13), 0.4, 0.8, 0.0),
    "VP_bin_blue": ((0.05, 0.16, 0.42), 0.5, 0.0, 0.1), "VP_bin_orange": ((0.62, 0.22, 0.03), 0.5, 0.0, 0.1),
    "VP_rubber": ((0.02, 0.02, 0.02), 0.8, 0.0, 0.1), "VP_handrail": ((0.08, 0.08, 0.09), 0.3, 0.2, 0.0),
    "VP_esc_steel": ((0.5, 0.5, 0.52), 0.35, 0.9, 0.0), "VP_lamp_off": ((0.5, 0.52, 0.5), 0.3, 0.0, 0.0),
    "VP_skirting": ((0.08, 0.08, 0.08), 0.5, 0.0, 0.1), "VP_vent_red": ((0.55, 0.05, 0.04), 0.45, 0.3, 0.05),
    "VP_cardboard": ((0.38, 0.27, 0.16), 0.85, 0.0, 0.9), "VP_bucket": ((0.6, 0.48, 0.05), 0.4, 0.0, 0.1),
    "VP_glass_dark": ((0.02, 0.025, 0.03), 0.05, 0.0, 0.0), "VP_led_back": ((0.01, 0.01, 0.01), 0.3, 0.0, 0.0),
    "VP_cone": ((0.8, 0.2, 0.03), 0.5, 0.0, 0.1), "VP_tray": ((0.04, 0.04, 0.045), 0.4, 0.3, 0.0),
}
pd = np.zeros((128, 128, 3), np.uint8); pm = np.zeros((128, 128, 4), np.uint8); pmeta2 = {}
for i, (name, (c, rough, metal, por)) in enumerate(PAL.items()):
    cx, cy = (i % 16) * 8, (i // 16) * 8
    srgb = [int(255 * (v ** (1 / 2.2))) for v in c]
    pd[cy:cy + 8, cx:cx + 8] = srgb
    pm[cy:cy + 8, cx:cx + 8] = [int(metal * 255), 255, int(por * 255), int((1 - rough) * 255)]
    pmeta2[name] = [(cx + 4) / 128, 1 - (cy + 4) / 128]
Image.fromarray(pd).save(os.path.join(OUT, "vnd_palette_diff.png")); Image.fromarray(pm, "RGBA").save(os.path.join(OUT, "vnd_palette_mask.png"))
Image.new("RGB", (128, 128)).save(os.path.join(OUT, "vnd_palette_emis.png"))
json.dump(pmeta2, open(os.path.join(OUT, "vnd_palette.json"), "w"), indent=0)

# contact sheet
sheet = Image.new("RGB", (2048, 1024), (30, 30, 34))
sheet.paste(prod.resize((1024, 1024)).convert("RGB"), (0, 0), prod.resize((1024, 1024)).split()[3])
sheet.paste(adiff.resize((1024, 1024)), (1024, 0))
sheet.save(os.path.join(OUT, "vnd_preview.png"))
print("vending art ->", OUT, "products", len(PRODUCTS), "atlas cells", len(ameta), "palette", len(PAL))

# ================================================================ Lantern card (16:9 key art for the TrialDefinition)
def card():
    W, H = 1280, 720
    yy = np.linspace(0, 1, H)[:, None, None]
    bg = (np.array([10, 12, 16]) * (1 - yy) + np.array([22, 30, 26]) * yy) * np.ones((H, W, 3))
    xx = np.linspace(-1, 1, W)[None, :, None]
    glow = np.exp(-((xx - 0.35) ** 2) / 0.12 - ((yy - 0.55) ** 2) / 0.18)
    bg = bg + glow * np.array([70, 90, 40])                         # a sickly green haze behind the cans
    im = Image.fromarray(np.clip(bg, 0, 255).astype(np.uint8)).convert("RGBA")
    cans = [("can_starter", 0.0), ("can_00", -6), ("can_10", 5), ("can_13", -3)]
    x = 600
    for i, (key, ang) in enumerate(cans):
        px = pmeta[key]["px"]
        c = prod.crop((px[0], px[1], px[0] + px[2], px[1] + px[3])).resize((176, 352), Image.LANCZOS).rotate(ang, expand=True, resample=Image.BICUBIC)
        im.alpha_composite(c, (x + i * 160, 250 + (i % 2) * 24))
    d = ImageDraw.Draw(im)
    d.text((80, 150), "自販機", font=MINCHO(150, 900), fill=(236, 232, 224))
    d.text((86, 340), "VENDING", font=GOTHIC(44, 800), fill=(200, 40, 58))
    d.text((86, 400), "硝子 II ★  ·  GLASS II", font=GOTHIC(28, 700), fill=(190, 190, 186))
    d.text((86, 600), "次の一本は、買った缶に書いてある。", font=GOTHIC(26, 700), fill=(210, 208, 200))
    d.text((86, 640), "The next can is written on the one you bought.", font=GOTHIC(20, 600), fill=(150, 150, 146))
    im.convert("RGB").save(os.path.join(OUT, "vnd_card.png"))
card()
print("card ->", os.path.join(OUT, "vnd_card.png"))
