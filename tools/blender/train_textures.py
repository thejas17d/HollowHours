"""Hollow Hours - Last Train texture generator (owner: train).

Plain Python (Pillow + NumPy), no Blender needed. Writes art/generated/train/:
  train_atlas_diff.png / _emis.png / _mask.png   2048x2048 atlas: fictional ads, Kanjo Rapid route map,
                                                 stickers, labels, cab gauges/screens, LCD frame, colour swatches
                                                 (mask = R metallic, G occlusion, B 0, A smoothness)
  train_atlas.json                              {name: {"rect": [u0,v0,u1,v1] (v from bottom), "px": [...], "aspect"}}
  moquette_diff/_nrm.png, moquette_prio_diff.png  seat fabric (tileable 512)
  floor_diff.png, wall_diff.png, stainless_diff/_mask.png, ballast_diff.png   tileables
  rain_drops.png (RG = normal xy, A = coverage), rain_streaks.png (A)        window rain layers (tileable)
  winmask.png                                    side window apertures along a car (u = -z/20, v = y/2.5)
All brands, stations and lines are fictional ("Kanjo Rapid" / 環状快速). Fonts: SIL OFL (art/fonts).
Run: python -I tools/blender/train_textures.py
"""
import json, math, os, random
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
FONTS = os.path.join(ROOT, "art", "fonts")
OUT = os.path.join(ROOT, "art", "generated", "train")
os.makedirs(OUT, exist_ok=True)
SIZE = 2048      # atlas width
SIZEH = 4096     # atlas height
R = random.Random(23)

TEAL = (0, 150, 148)
TEAL_D = (0, 95, 98)
NAVY = (14, 24, 40)

def font(name, size, weight=None):
    f = ImageFont.truetype(os.path.join(FONTS, name), int(size))
    if weight is not None:
        try:
            f.set_variation_by_axes([weight])
        except Exception:
            pass
    return f

SANS = lambda s, w=700: font("NotoSansJP.ttf", s, w)
SERIF = lambda s, w=800: font("NotoSerifJP.ttf", s, w)
HEAVY = lambda s: font("DelaGothicOne.ttf", s)
POP = lambda s: font("RocknRollOne.ttf", s)
DECO = lambda s: font("KaiseiDecol.ttf", s)

def tc(d, box, text, f, fill, anchor="mm"):
    x0, y0, x1, y1 = box
    bb = d.textbbox((0, 0), text, font=f)
    tw, th = bb[2] - bb[0], bb[3] - bb[1]
    if anchor == "mm":
        x = x0 + (x1 - x0 - tw) / 2 - bb[0]
    elif anchor == "lm":
        x = x0 - bb[0]
    else:
        x = x1 - tw - bb[0]
    d.text((x, y0 + (y1 - y0 - th) / 2 - bb[1]), text, font=f, fill=fill)

def fit(fn, text, maxw, maxh, d):
    s = int(maxh)
    while s > 8:
        f = fn(s)
        bb = d.textbbox((0, 0), text, font=f)
        if bb[2] - bb[0] <= maxw and bb[3] - bb[1] <= maxh:
            return f
        s = int(s * 0.93)
    return fn(8)

def vtext(d, box, text, fn, fill):
    x0, y0, x1, y1 = box
    n = len(text)
    size = int(min((x1 - x0) * 0.9, (y1 - y0) / n * 0.95))
    f = fn(size)
    step = (y1 - y0) / n
    for i, ch in enumerate(text):
        ch = {"ー": "丨"}.get(ch, ch)
        tc(d, (x0, y0 + i * step, x1, y0 + (i + 1) * step), ch, f, fill)

def grime(img, amount=0.2, seed=0):
    w, h = img.size
    r = np.random.default_rng(seed)
    a = np.asarray(img).astype(np.float32) / 255.0
    yy, xx = np.mgrid[0:h, 0:w]
    edge = np.minimum.reduce([xx, yy, w - 1 - xx, h - 1 - yy]).astype(np.float32)
    edge = np.clip(edge / (0.1 * min(w, h) + 1), 0, 1)
    noise = r.random((h // 8 + 1, w // 8 + 1)).astype(np.float32)
    noise = np.asarray(Image.fromarray((noise * 255).astype(np.uint8)).resize((w, h), Image.BICUBIC)).astype(np.float32) / 255
    dark = 1 - amount * (1 - edge) * 0.5 - amount * 0.25 * noise
    a = a * np.clip(dark, 0.4, 1)[..., None]
    return Image.fromarray(np.clip(a * 255, 0, 255).astype(np.uint8))

# ============================================================ atlas packer
class Shelf:
    def __init__(self, size, pad=6, y0=0, ymax=None):
        self.size, self.pad = size, pad
        self.x, self.y, self.h = 0, y0, 0
        self.ymax = ymax or size
    def place(self, w, h):
        if self.x + w + self.pad > self.size:
            self.x, self.y, self.h = 0, self.y + self.h + self.pad, 0
        if self.y + h > self.ymax:
            raise RuntimeError("atlas full")
        p = (self.x, self.y)
        self.x += w + self.pad
        self.h = max(self.h, h)
        return p

diff = Image.new("RGB", (SIZE, SIZEH), (128, 128, 128))
emis = Image.new("RGB", (SIZE, SIZEH), (0, 0, 0))
mask = Image.new("RGBA", (SIZE, SIZEH), (0, 255, 0, 90))
meta = {}
PENDING = []

def put(name, d_img, e_img=None, metal=0.0, smooth=0.35, inset=0, size=None):
    if size:
        d_img = d_img.resize(size, Image.LANCZOS)
        if e_img is not None:
            e_img = e_img.resize(size, Image.LANCZOS)
    if e_img is None:
        e_img = Image.new("RGB", d_img.size)
    PENDING.append((name, d_img, e_img, metal, smooth, inset))

def pack(shelf):
    print("atlas area needed %.2f of %.2f" % (sum(t[1].size[0] * t[1].size[1] for t in PENDING) / 1e6, SIZE * (SIZEH - 70) / 1e6))
    for name, d_img, e_img, metal, smooth, inset in sorted(PENDING, key=lambda t: (-t[1].size[1], -t[1].size[0])):
        w, h = d_img.size
        x, y = shelf.place(w, h)
        diff.paste(d_img, (x, y))
        emis.paste(e_img, (x, y))
        mask.paste((int(metal * 255), 255, 0, int(smooth * 255)), (x, y, x + w, y + h))
        # half-texel inset so bilinear filtering never bleeds the neighbour
        ix = inset + 1.0
        meta[name] = {"px": [x, y, w, h], "aspect": w / h,
                      "rect": [(x + ix) / SIZE, 1 - (y + h - ix) / SIZEH, (x + w - ix) / SIZE, 1 - (y + ix) / SIZEH]}
    PENDING.clear()

# ------------------------------------------------------------ colour swatches (palette texturing)
# name: (rgb 0..255, metallic, smoothness, emissive rgb or None)
SWATCHES = {
    "teal": (TEAL, 0.0, 0.55, None), "teal_dark": (TEAL_D, 0.0, 0.5, None),
    "yellow": ((240, 190, 10), 0.0, 0.45, None), "yellow_floor": ((215, 175, 30), 0.0, 0.25, None),
    "rubber": ((14, 14, 15), 0.0, 0.25, None), "plastic_grey": ((150, 152, 155), 0.0, 0.4, None),
    "plastic_dark": ((40, 42, 46), 0.0, 0.35, None), "plastic_white": ((222, 222, 218), 0.0, 0.45, None),
    "red": ((185, 18, 22), 0.0, 0.5, None), "strap_white": ((235, 235, 230), 0.0, 0.4, None),
    "strap_orange": ((235, 120, 20), 0.0, 0.4, None), "steel": ((200, 202, 205), 1.0, 0.82, None),
    "steel_brushed": ((175, 178, 182), 1.0, 0.6, None), "steel_dark": ((60, 62, 66), 0.8, 0.45, None),
    "underframe": ((32, 32, 33), 0.3, 0.3, None), "grime": ((48, 42, 36), 0.2, 0.2, None),
    "wheel": ((95, 90, 86), 0.9, 0.5, None), "rail_head": ((190, 190, 192), 1.0, 0.85, None),
    "rail_side": ((70, 50, 38), 0.5, 0.3, None), "glass_black": ((8, 9, 10), 0.0, 0.92, None),
    "bellows": ((24, 24, 26), 0.0, 0.2, None), "ceiling": ((236, 236, 232), 0.0, 0.35, None),
    "wall_panel": ((218, 219, 214), 0.0, 0.45, None), "seat_frame": ((120, 124, 128), 0.6, 0.55, None),
    "cab_grey": ((70, 76, 82), 0.0, 0.35, None), "cab_desk": ((40, 44, 48), 0.0, 0.3, None),
    "concrete_dark": ((80, 80, 78), 0.0, 0.15, None), "green": ((10, 120, 60), 0.0, 0.4, None),
    "orange": ((230, 110, 10), 0.0, 0.4, None), "black": ((6, 6, 7), 0.0, 0.3, None),
    "blue": ((20, 60, 160), 0.0, 0.4, None), "white": ((245, 245, 242), 0.0, 0.4, None),
    # emissive swatches (dimmed base colour, bright emission)
    "lamp_white": ((250, 250, 248), 0.0, 0.6, (255, 250, 242)),
    "lamp_cool": ((240, 246, 255), 0.0, 0.6, (225, 238, 255)),
    "lamp_red": ((140, 10, 10), 0.0, 0.7, (255, 30, 25)), "lamp_green": ((10, 120, 40), 0.0, 0.7, (40, 255, 110)),
    "lamp_yellow": ((150, 120, 10), 0.0, 0.7, (255, 200, 40)), "lamp_sodium": ((200, 120, 40), 0.0, 0.7, (255, 150, 50)),
    "lamp_teal": ((10, 120, 120), 0.0, 0.7, (40, 255, 240)), "lamp_blue": ((20, 40, 160), 0.0, 0.7, (80, 140, 255)),
    "lamp_amber": ((160, 90, 10), 0.0, 0.7, (255, 140, 20)), "lamp_head": ((255, 255, 255), 0.0, 0.9, (255, 252, 240)),
    "lamp_tail": ((120, 5, 5), 0.0, 0.9, (255, 10, 10)),
}
SW = 24
sw_shelf = Shelf(SIZE, pad=2, y0=SIZEH - 64, ymax=SIZEH)
for name, (rgb, metal, smooth, em) in SWATCHES.items():
    x, y = sw_shelf.place(SW, SW)
    diff.paste(rgb, (x, y, x + SW, y + SW))
    if em:
        emis.paste(em, (x, y, x + SW, y + SW))
    mask.paste((int(metal * 255), 255, 0, int(smooth * 255)), (x, y, x + SW, y + SW))
    c = 6  # sample the centre only
    meta["sw_" + name] = {"px": [x, y, SW, SW], "aspect": 1.0,
                          "rect": [(x + c) / SIZE, 1 - (y + SW - c) / SIZEH, (x + SW - c) / SIZE, 1 - (y + c) / SIZEH]}

# ============================================================ advertising (all fictional)
def ad_english():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (252, 250, 245)); d = ImageDraw.Draw(im)
    d.rectangle([0, 0, w, 70], fill=(240, 120, 30))
    tc(d, (20, 0, w - 20, 70), "ひかり英会話  HIKARI ENGLISH", SANS(34, 800), (255, 255, 255))
    d.ellipse([360, 110, 530, 280], fill=(255, 215, 120))
    d.polygon([(380, 260), (360, 320), (420, 272)], fill=(255, 215, 120))
    tc(d, (360, 110, 530, 280), "Hello!", POP(44), (120, 60, 10))
    tc(d, (24, 100, 350, 190), "話せる自分に、", SERIF(46), (40, 30, 25), "lm")
    tc(d, (24, 180, 350, 270), "今夜から。", SERIF(56), (40, 30, 25), "lm")
    d.rectangle([24, 300, w - 24, 302], fill=(240, 120, 30))
    tc(d, (24, 310, w - 24, 360), "無料体験レッスン受付中  灯ヶ丘駅 徒歩2分", SANS(24, 600), (70, 60, 50))
    tc(d, (24, 355, w - 24, 392), "0120-000-000", SANS(26, 800), (240, 120, 30))
    return im

def ad_lager():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (12, 28, 60)); d = ImageDraw.Draw(im)
    for k in range(40):  # rain lines
        x = R.uniform(0, w); y = R.uniform(0, h)
        d.line([(x, y), (x - 8, y + 40)], fill=(40, 70, 120), width=2)
    d.rounded_rectangle([370, 70, 470, 330], 14, fill=(230, 170, 40))
    d.rectangle([370, 70, 470, 110], fill=(250, 245, 235))
    tc(d, (370, 160, 470, 290), "雲", HEAVY(70), (120, 60, 10))
    tc(d, (20, 60, 350, 140), "KUMO LAGER", fit(HEAVY, "KUMO LAGER", 330, 70, d), (240, 210, 120), "lm")
    tc(d, (20, 160, 350, 220), "雨の夜には、", SERIF(40), (230, 235, 245), "lm")
    tc(d, (20, 220, 350, 280), "雲を一杯。", SERIF(48), (230, 235, 245), "lm")
    tc(d, (20, 340, w - 20, 385), "お酒は二十歳になってから。飲酒運転は法律で禁止されています。", SANS(16, 500), (160, 170, 190), "lm")
    return im

def ad_onsen():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (225, 236, 232)); d = ImageDraw.Draw(im)
    d.polygon([(0, 300), (120, 170), (230, 260), (360, 130), (560, 290), (560, 400), (0, 400)], fill=(40, 90, 80))
    d.polygon([(0, 340), (180, 250), (330, 330), (560, 260), (560, 400), (0, 400)], fill=(25, 65, 58))
    for k in range(3):  # steam
        x = 380 + k * 40
        d.arc([x, 200, x + 50, 300], 90, 270, fill=(255, 255, 255), width=6)
    vtext(d, (462, 24, 540, 330), "湯守温泉", SERIF, (255, 255, 255))
    tc(d, (20, 30, 440, 100), "週末は、湯けむりの町へ。", SERIF(36), (30, 50, 45), "lm")
    tc(d, (20, 100, 440, 140), "YUMORI ONSEN  特急で90分", SANS(24, 700), (0, 120, 118), "lm")
    tc(d, (20, 352, 540, 392), "環状快速トラベル", SANS(24, 800), (255, 255, 255), "lm")
    return im

def ad_mobile():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (255, 222, 0)); d = ImageDraw.Draw(im)
    d.rounded_rectangle([380, 60, 500, 330], 18, fill=(20, 20, 20))
    d.rounded_rectangle([390, 80, 490, 310], 8, fill=(90, 200, 230))
    d.polygon([(410, 200), (470, 140), (450, 230)], fill=(255, 255, 255))
    tc(d, (20, 40, 370, 110), "つばめモバイル", HEAVY(44), (20, 20, 20), "lm")
    tc(d, (20, 130, 370, 200), "月々", SANS(36, 800), (20, 20, 20), "lm")
    tc(d, (110, 120, 370, 230), "980円", HEAVY(84), (210, 20, 20), "lm")
    tc(d, (20, 240, 370, 280), "〜 データ使い放題プラン", SANS(26, 700), (20, 20, 20), "lm")
    tc(d, (20, 340, w - 20, 385), "TSUBAME MOBILE  ※条件あり", SANS(20, 600), (60, 60, 60), "lm")
    return im

def ad_museum():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (8, 8, 10)); d = ImageDraw.Draw(im)
    arr = np.zeros((h, w, 3), np.float32)
    yy, xx = np.mgrid[0:h, 0:w]
    for cx, cy, col in ((180, 150, (255, 60, 120)), (330, 230, (40, 160, 255)), (250, 120, (255, 190, 40))):
        g = np.exp(-(((xx - cx) / 120.0) ** 2 + ((yy - cy) / 90.0) ** 2))
        arr += g[..., None] * np.array(col, np.float32) * 0.8
    im = Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8)); d = ImageDraw.Draw(im)
    tc(d, (20, 20, w - 20, 80), "宵町美術館 企画展", SANS(30, 600), (230, 230, 230), "lm")
    tc(d, (20, 250, w - 20, 340), "夜の色彩", SERIF(70), (255, 255, 255), "lm")
    tc(d, (20, 340, w - 20, 385), "COLOURS OF THE NIGHT  1.10 — 3.21", SANS(22, 500), (200, 200, 200), "lm")
    return im

def ad_cram():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (18, 34, 80)); d = ImageDraw.Draw(im)
    d.rectangle([0, 300, w, h], fill=(200, 20, 30))
    tc(d, (24, 40, w - 24, 120), "合格への、最短ルート。", SERIF(46), (255, 255, 255), "lm")
    tc(d, (24, 140, w - 24, 230), "灯ヶ丘ゼミナール", HEAVY(54), (255, 220, 90), "lm")
    tc(d, (24, 230, w - 24, 280), "冬期講習 受付中  小・中・高", SANS(26, 700), (220, 230, 255), "lm")
    tc(d, (24, 310, w - 24, 390), "AKARIGAOKA SEMINAR", SANS(30, 800), (255, 255, 255), "lm")
    return im

def ad_notice():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (250, 250, 246)); d = ImageDraw.Draw(im)
    d.rectangle([0, 0, w, 60], fill=TEAL)
    tc(d, (20, 0, w - 20, 60), "環状快速からのお知らせ", SANS(30, 800), (255, 255, 255), "lm")
    lines = ["深夜の回送列車には", "ご乗車になれません。", "", "Passengers may not board", "out-of-service trains after midnight."]
    y = 80
    for ln in lines:
        if not ln:
            y += 16; continue
        jp = any(ord(c) > 0x3000 for c in ln)
        f = SERIF(38) if jp else SANS(24, 500)
        tc(d, (24, y, w - 24, y + (52 if jp else 34)), ln, f, (30, 30, 30), "lm")
        y += 52 if jp else 34
    d.rectangle([24, 352, w - 24, 354], fill=TEAL)
    tc(d, (24, 360, w - 24, 392), "KANJŌ RAPID LINE", SANS(22, 700), TEAL, "lm")
    return im

def ad_manners():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (255, 255, 255)); d = ImageDraw.Draw(im)
    d.ellipse([30, 60, 230, 260], outline=(220, 30, 30), width=16)
    d.rounded_rectangle([105, 95, 155, 225], 10, fill=(40, 40, 40))
    d.line([(60, 230), (200, 90)], fill=(220, 30, 30), width=16)
    tc(d, (250, 60, w - 20, 130), "優先席付近では", SERIF(36), (30, 30, 30), "lm")
    tc(d, (250, 125, w - 20, 195), "混雑時には携帯電話の", SERIF(30), (30, 30, 30), "lm")
    tc(d, (250, 190, w - 20, 260), "電源をお切りください。", SERIF(30), (30, 30, 30), "lm")
    tc(d, (30, 290, w - 20, 340), "Please switch off your phone near priority seats when crowded.", SANS(18, 500), (60, 60, 60), "lm")
    d.rectangle([0, 360, w, h], fill=TEAL)
    tc(d, (20, 360, w - 20, h), "環状快速  マナーアップキャンペーン", SANS(22, 700), (255, 255, 255), "lm")
    return im

def ad_magazine():
    w, h = 560, 400
    im = Image.new("RGB", (w, h), (255, 255, 255)); d = ImageDraw.Draw(im)
    d.rectangle([0, 0, 130, h], fill=(200, 20, 30))
    vtext(d, (20, 20, 110, 260), "週刊夜話", HEAVY, (255, 255, 255))
    tc(d, (0, 280, 130, 330), "12/9号", SANS(24, 800), (255, 255, 255))
    heads = [("終電後に走る", "「回送列車」の謎", (20, 20, 20)), ("灯ヶ丘再開発", "消えた商店街", (200, 20, 30)),
             ("雨が止まない", "観測史上初の41日", (20, 60, 150))]
    x = 150
    for a, b, col in heads:
        vtext(d, (x + 70, 20, x + 128, 380), a, SERIF, col)
        vtext(d, (x + 10, 60, x + 68, 380), b, SANS, (30, 30, 30))
        x += 135
    return im

ADS = {"ad_english": ad_english, "ad_lager": ad_lager, "ad_onsen": ad_onsen, "ad_mobile": ad_mobile,
       "ad_museum": ad_museum, "ad_cram": ad_cram, "ad_notice": ad_notice, "ad_manners": ad_manners, "ad_magazine": ad_magazine}
for i, (k, fn) in enumerate(ADS.items()):
    put(k, grime(fn(), 0.15, i), smooth=0.55, size=(504, 360))

# ------------------------------------------------------------ route map (Kanjō Rapid, teal) - strip above doors
STATIONS = [("宵ヶ丘", "Yoigaoka"), ("灯ヶ丘", "Akarigaoka"), ("雨宮", "Amamiya"), ("霧坂", "Kirizaka"),
            ("月見橋", "Tsukimibashi"), ("白波", "Shiranami"), ("黒川", "Kurokawa")]
def route_map():
    w, h = 1024, 256
    im = Image.new("RGB", (w, h), (250, 250, 247)); d = ImageDraw.Draw(im)
    d.rectangle([0, 0, w, 44], fill=TEAL)
    tc(d, (16, 0, 600, 44), "環状快速  Kanjō Rapid Line", SANS(26, 800), (255, 255, 255), "lm")
    tc(d, (600, 0, w - 16, 44), "停車駅のご案内  Stops", SANS(20, 600), (220, 255, 250), "rm")
    y = 128
    x0, x1 = 60, 860
    d.rectangle([x0, y - 9, x1, y + 9], fill=TEAL)
    n = len(STATIONS)
    for i, (jp, en) in enumerate(STATIONS):
        x = x0 + i * (x1 - x0) / (n - 1)
        d.ellipse([x - 16, y - 16, x + 16, y + 16], fill=(255, 255, 255), outline=TEAL_D, width=5)
        tc(d, (x - 70, 58, x + 70, 98), jp, SANS(30, 700), (25, 25, 25))
        tc(d, (x - 70, 150, x + 70, 178), en, SANS(17, 500), (70, 70, 70))
        tc(d, (x - 70, 180, x + 70, 204), f"KR{i + 1:02d}", SANS(15, 700), TEAL_D)
    # a faint dotted freight branch that "isn't for passengers"
    for k in range(10):
        xa = x1 + 12 + k * 14
        d.line([(xa, y), (xa + 7, y)], fill=(160, 160, 160), width=6)
    tc(d, (870, 150, w - 8, 176), "貨物線", SANS(18, 700), (140, 140, 140))
    tc(d, (870, 178, w - 8, 200), "Freight", SANS(14, 500), (150, 150, 150))
    tc(d, (16, 214, w - 16, 250), "この電車は 快速 です。  This is a Rapid service.", SANS(20, 600), (60, 60, 60), "lm")
    return im
put("route_map", grime(route_map(), 0.1, 50), smooth=0.5)

# ------------------------------------------------------------ door LCD frame (TMP text overlays it)
def lcd_bg(on=True):
    w, h = 512, 288
    im = Image.new("RGB", (w, h), (6, 10, 18) if on else (4, 4, 5)); d = ImageDraw.Draw(im)
    if on:
        d.rectangle([0, 0, w, 52], fill=TEAL)
        tc(d, (14, 0, 300, 52), "環状快速  Kanjō Rapid", SANS(24, 800), (255, 255, 255), "lm")
        d.rectangle([0, 52, w, 56], fill=(0, 200, 190))
        d.rectangle([0, h - 40, w, h], fill=(14, 22, 36))
        for i in range(7):
            x = 30 + i * 74
            d.ellipse([x - 5, h - 25, x + 5, h - 15], fill=(0, 170, 160))
            if i < 6:
                d.line([(x + 6, h - 20), (x + 68, h - 20)], fill=(0, 120, 115), width=3)
    return im
on = lcd_bg(True)
put("lcd_on", on, on, smooth=0.9)
put("lcd_off", lcd_bg(False), None, smooth=0.95)

# ------------------------------------------------------------ door stickers / labels
def door_sticker():
    w, h = 256, 256
    im = Image.new("RGB", (w, h), (255, 255, 255)); d = ImageDraw.Draw(im)
    d.ellipse([28, 8, 228, 208], fill=(250, 200, 0))
    d.rounded_rectangle([96, 50, 160, 170], 20, fill=(20, 20, 20))
    for k in range(4):
        d.rounded_rectangle([96 + k * 16, 30, 108 + k * 16, 90], 6, fill=(20, 20, 20))
    d.rectangle([150, 40, 170, 180], fill=(200, 30, 30))
    tc(d, (4, 212, w - 4, 236), "指をはさまないようご注意ください", SANS(15, 700), (20, 20, 20))
    tc(d, (4, 236, w - 4, 254), "Watch your fingers", SANS(14, 500), (60, 60, 60))
    return im
put("door_sticker", door_sticker(), smooth=0.6)

def pictos(d, x, y, s, col):
    # four simple pictograms: elderly (cane), injured, pregnant, parent+child
    for k in range(4):
        cx = x + k * s * 1.15
        d.ellipse([cx + s * 0.35, y, cx + s * 0.65, y + s * 0.3], fill=col)
        d.rounded_rectangle([cx + s * 0.3, y + s * 0.32, cx + s * 0.7, y + s * 0.9], 6, fill=col)
        if k == 0:
            d.line([(cx + s * 0.85, y + s * 0.45), (cx + s * 0.9, y + s)], fill=col, width=5)
        if k == 2:
            d.ellipse([cx + s * 0.5, y + s * 0.45, cx + s * 0.85, y + s * 0.8], fill=col)
        if k == 3:
            d.ellipse([cx + s * 0.75, y + s * 0.5, cx + s * 0.95, y + s * 0.7], fill=col)
        d.rectangle([cx + s * 0.32, y + s * 0.9, cx + s * 0.45, y + s * 1.15], fill=col)
        d.rectangle([cx + s * 0.55, y + s * 0.9, cx + s * 0.68, y + s * 1.15], fill=col)

def prio_label():
    w, h = 512, 160
    im = Image.new("RGB", (w, h), (230, 110, 20)); d = ImageDraw.Draw(im)
    tc(d, (10, 10, 200, 100), "優先席", SANS(52, 900), (255, 255, 255))
    tc(d, (10, 100, 200, 150), "Priority Seat", SANS(24, 700), (255, 255, 255))
    pictos(d, 220, 30, 60, (255, 255, 255))
    return im
put("prio_label", prio_label(), smooth=0.5)

def prio_floor():
    w, h = 512, 256
    im = Image.new("RGB", (w, h), (205, 120, 40)); d = ImageDraw.Draw(im)
    d.rectangle([8, 8, w - 8, h - 8], outline=(255, 235, 200), width=6)
    tc(d, (20, 20, w - 20, 120), "優先席付近", SANS(64, 900), (255, 245, 230))
    tc(d, (20, 120, w - 20, 170), "PRIORITY SEATING AREA", SANS(30, 800), (255, 245, 230))
    pictos(d, 120, 180, 52, (255, 245, 230))
    return im
put("prio_floor", grime(prio_floor(), 0.35, 51), smooth=0.25)

def label(text_jp, text_en, bg, fg, w=384, h=128, emissive=False):
    im = Image.new("RGB", (w, h), bg); d = ImageDraw.Draw(im)
    d.rectangle([4, 4, w - 5, h - 5], outline=fg, width=3)
    tc(d, (10, 6, w - 10, h * 0.62), text_jp, fit(lambda s: SANS(s, 800), text_jp, w - 30, h * 0.5, d), fg)
    tc(d, (10, h * 0.6, w - 10, h - 8), text_en, fit(lambda s: SANS(s, 600), text_en, w - 30, h * 0.28, d), fg)
    return im, (im.copy() if emissive else None)

for nm, jp, en, bg, fg, em in [
    ("lbl_sos", "非常通報器", "Emergency Intercom", (240, 200, 0), (20, 20, 20), False),
    ("lbl_fire", "消火器", "Fire Extinguisher", (200, 20, 25), (255, 255, 255), False),
    ("lbl_cock", "非常用ドアコック", "Emergency Door Release", (230, 30, 30), (255, 255, 255), False),
    ("lbl_breaker", "配電盤  高圧注意", "SWITCHBOARD — HIGH VOLTAGE", (240, 200, 0), (20, 20, 20), False),
    ("lbl_release", "連結解放  非常時以外使用禁止", "UNCOUPLE — EMERGENCY USE ONLY", (200, 20, 25), (255, 255, 255), False),
    ("lbl_ebrake", "非常ブレーキ", "EMERGENCY BRAKE", (200, 20, 25), (255, 255, 255), False),
    ("lbl_conductor", "車掌スイッチ", "Conductor Panel", (60, 66, 72), (230, 230, 230), False),
    ("lbl_exit", "非常口", "EXIT", (0, 140, 70), (255, 255, 255), True),
]:
    a, e = label(jp, en, bg, fg, emissive=em)
    put(nm, a, e, smooth=0.5)

for n in range(1, 7):
    im = Image.new("RGB", (256, 128), (255, 255, 255)); d = ImageDraw.Draw(im)
    d.rectangle([0, 0, 256, 18], fill=TEAL)
    tc(d, (0, 20, 256, 90), f"{n}号車", SANS(56, 900), (20, 20, 20))
    tc(d, (0, 88, 256, 124), f"Car No. {n}", SANS(24, 700), (60, 60, 60))
    put(f"carno_{n}", im, smooth=0.5)
    # exterior body number (black on stainless-ish)
    cls = ["クハR600-1", "モハR600-1", "モハR601-1", "サハR600-1", "モハR600-2", "クハR601-1"][n - 1]
    im = Image.new("RGB", (320, 64), (175, 178, 182)); d = ImageDraw.Draw(im)
    tc(d, (0, 0, 320, 64), cls, SANS(40, 700), (25, 25, 25))
    put(f"bodyno_{n}", im, metal=1.0, smooth=0.6)

# ------------------------------------------------------------ exterior: destination LED, logo
def dest(text_jp, text_en, w=512, h=128):
    im = Image.new("RGB", (w, h), (8, 8, 8)); d = ImageDraw.Draw(im)
    tc(d, (0, 4, w * 0.45, h - 4), text_jp, SANS(int(h * 0.6), 900), (255, 140, 20))
    tc(d, (w * 0.45, 4, w, h - 4), text_en, SANS(int(h * 0.26), 800), (255, 140, 20))
    # LED dot grid
    a = np.asarray(im).astype(np.float32)
    yy, xx = np.mgrid[0:h, 0:w]
    grid = ((xx % 4) < 3) & ((yy % 4) < 3)
    a *= grid[..., None] * 0.85 + 0.15
    im = Image.fromarray(a.astype(np.uint8))
    return im
d_img = dest("回送", "Not in Service")
put("dest_led", d_img, d_img, smooth=0.9)

def logo():
    w, h = 512, 128
    im = Image.new("RGB", (w, h), (175, 178, 182)); d = ImageDraw.Draw(im)
    d.ellipse([10, 14, 110, 114], outline=TEAL, width=14)
    d.rectangle([50, 54, 120, 74], fill=TEAL)
    tc(d, (130, 10, w - 10, 76), "環状快速", SANS(52, 900), TEAL_D, "lm")
    tc(d, (130, 74, w - 10, 120), "KANJŌ RAPID", SANS(32, 800), TEAL_D, "lm")
    return im
put("logo", logo(), metal=1.0, smooth=0.6)

# ------------------------------------------------------------ cab: gauges, monitors, control panel
def gauge(title, maxv, needles, step, unit):
    s = 256
    im = Image.new("RGB", (s, s), (20, 20, 22)); d = ImageDraw.Draw(im)
    d.ellipse([6, 6, s - 6, s - 6], fill=(240, 240, 235), outline=(70, 70, 75), width=8)
    cx = cy = s / 2
    a0, a1 = math.radians(225), math.radians(-45)
    for v in range(0, maxv + 1, step):
        t = v / maxv; a = a0 + (a1 - a0) * t
        r0, r1 = 96, 112
        d.line([(cx + r0 * math.cos(a), cy - r0 * math.sin(a)), (cx + r1 * math.cos(a), cy - r1 * math.sin(a))], fill=(20, 20, 20), width=4)
        tc(d, (cx + 76 * math.cos(a) - 22, cy - 76 * math.sin(a) - 14, cx + 76 * math.cos(a) + 22, cy - 76 * math.sin(a) + 14), str(v), SANS(18, 700), (20, 20, 20))
    tc(d, (cx - 60, cy + 30, cx + 60, cy + 56), title, SANS(18, 800), (40, 40, 40))
    tc(d, (cx - 60, cy + 56, cx + 60, cy + 76), unit, SANS(14, 600), (80, 80, 80))
    for val, col in needles:
        t = val / maxv; a = a0 + (a1 - a0) * t
        d.line([(cx, cy), (cx + 100 * math.cos(a), cy - 100 * math.sin(a))], fill=col, width=6)
    d.ellipse([cx - 12, cy - 12, cx + 12, cy + 12], fill=(30, 30, 30))
    return im
put("gauge_speed", gauge("速度", 140, [(95, (210, 20, 20))], 20, "km/h"), smooth=0.85)
put("gauge_brake", gauge("BC / MR", 1000, [(780, (210, 20, 20)), (40, (20, 20, 20))], 200, "kPa"), smooth=0.85)

def monitor(kind):
    w, h = 512, 384
    im = Image.new("RGB", (w, h), (8, 12, 30)); d = ImageDraw.Draw(im)
    d.rectangle([0, 0, w, 40], fill=(30, 50, 110))
    tc(d, (10, 0, w - 10, 40), "列車情報管理装置   23:58" if kind == 0 else "運転状況   回送", SANS(22, 700), (255, 255, 255), "lm")
    if kind == 0:
        tc(d, (20, 60, 250, 180), "95", HEAVY(110), (120, 255, 160))
        tc(d, (250, 120, 360, 170), "km/h", SANS(30, 700), (120, 255, 160), "lm")
        for i, (lab, col) in enumerate([("ATS", (40, 200, 80)), ("ブレーキ", (230, 40, 40)), ("電源", (230, 40, 40)), ("ドア", (40, 200, 80))]):
            x = 20 + i * 122
            d.rectangle([x, 210, x + 110, 262], fill=col)
            tc(d, (x, 210, x + 110, 262), lab, SANS(24, 800), (255, 255, 255))
        tc(d, (20, 280, w - 20, 320), "⚠ ブレーキ指令 異常  BRAKE COMMAND FAULT", SANS(22, 800), (255, 200, 40), "lm")
        tc(d, (20, 320, w - 20, 360), "終点まで 9.0 km   TERMINUS 9.0 km", SANS(22, 600), (200, 210, 255), "lm")
    else:
        for c in range(6):  # 6-car consist diagram
            x = 24 + c * 78
            d.rectangle([x, 80, x + 70, 130], outline=(120, 200, 255), width=3, fill=(20, 40, 80) if c not in (4, 5) else (90, 20, 20))
            tc(d, (x, 80, x + 70, 130), str(c + 1), SANS(26, 800), (255, 255, 255))
        tc(d, (24, 150, w - 24, 190), "編成重量 超過   OVERWEIGHT", SANS(26, 800), (255, 80, 80), "lm")
        for i in range(5):
            y = 210 + i * 32
            d.rectangle([24, y, 24 + R.randint(120, 440), y + 20], fill=(40, 120, 220))
        tc(d, (24, 350, w - 24, 380), "回送  OUT OF SERVICE", SANS(20, 700), (255, 160, 40), "lm")
    a = np.asarray(im).astype(np.float32)
    a[::3, :, :] *= 0.85  # scanlines
    im = Image.fromarray(a.astype(np.uint8))
    return im
for k in range(2):
    m = monitor(k)
    put(f"monitor_{k}", m, m, smooth=0.9, size=(384, 288))

def button_panel(conductor=False):
    w, h = 512, 256
    im = Image.new("RGB", (w, h), (64, 70, 76)); d = ImageDraw.Draw(im)
    em = Image.new("RGB", (w, h)); de = ImageDraw.Draw(em)
    labels = ["戸閉", "開", "連絡", "放送", "警笛", "前照灯", "ATS", "復帰"] if not conductor else ["開", "閉", "再開閉", "放送", "連絡", "車内灯", "非常", "復帰"]
    for i, lab in enumerate(labels):
        x = 30 + (i % 4) * 120; y = 30 + (i // 4) * 110
        col = [(220, 30, 30), (30, 160, 60), (240, 190, 20), (230, 230, 230)][i % 4]
        d.ellipse([x, y, x + 56, y + 56], fill=(30, 30, 30))
        d.ellipse([x + 6, y + 6, x + 50, y + 50], fill=col)
        if i in (1, 2, 6):
            de.ellipse([x + 6, y + 6, x + 50, y + 50], fill=col)
        tc(d, (x - 20, y + 60, x + 76, y + 90), lab, SANS(20, 700), (235, 235, 235))
    return im, em
a, e = button_panel(False); put("cab_buttons", a, e, smooth=0.5)
a, e = button_panel(True); put("cond_buttons", a, e, smooth=0.5)

def breaker_inside():
    w, h = 384, 640
    im = Image.new("RGB", (w, h), (196, 200, 196)); d = ImageDraw.Draw(im)
    em = Image.new("RGB", (w, h)); de = ImageDraw.Draw(em)
    d.rectangle([0, 0, w, 50], fill=(240, 200, 0))
    tc(d, (0, 0, w, 50), "主回路 配電盤  MAIN CIRCUIT", SANS(22, 800), (20, 20, 20))
    for r in range(6):
        for c in range(4):
            x = 24 + c * 88; y = 80 + r * 70
            d.rectangle([x, y, x + 60, y + 54], fill=(40, 40, 44))
            d.rectangle([x + 22, y + (8 if (r + c) % 3 else 28), x + 38, y + (26 if (r + c) % 3 else 46)], fill=(230, 230, 230))
            col = (40, 220, 80) if (r * 4 + c) % 5 else (255, 40, 30)
            d.ellipse([x + 46, y - 10, x + 58, y + 2], fill=col)
            de.ellipse([x + 46, y - 10, x + 58, y + 2], fill=col)
            tc(d, (x - 6, y + 54, x + 66, y + 68), f"CB{r * 4 + c + 1:02d}", SANS(11, 600), (40, 40, 40))
    d.rectangle([60, 520, 324, 620], fill=(40, 40, 44))
    tc(d, (60, 520, 324, 560), "主幹ブレーカー", SANS(22, 800), (255, 255, 255))
    tc(d, (60, 560, 324, 600), "MAIN BREAKER", SANS(18, 700), (255, 200, 40))
    return grime(im, 0.25, 70), em
a, e = breaker_inside(); put("breaker_inside", a, e, smooth=0.4, size=(288, 480))

def hv_warning():
    w, h = 256, 256
    im = Image.new("RGB", (w, h), (240, 200, 0)); d = ImageDraw.Draw(im)
    d.polygon([(128, 20), (236, 210), (20, 210)], outline=(20, 20, 20), fill=(240, 200, 0))
    d.line([(128, 20), (236, 210), (20, 210), (128, 20)], fill=(20, 20, 20), width=14)
    d.polygon([(140, 70), (100, 140), (130, 140), (112, 190), (160, 118), (128, 118), (150, 70)], fill=(20, 20, 20))
    tc(d, (0, 214, w, 252), "高圧危険", SANS(30, 900), (20, 20, 20))
    return im
put("hv_warning", hv_warning(), smooth=0.5)

def hazard():
    w, h = 256, 64
    im = Image.new("RGB", (w, h), (240, 190, 10)); d = ImageDraw.Draw(im)
    for k in range(-2, 10):
        x = k * 32
        d.polygon([(x, h), (x + 16, h), (x + 48, 0), (x + 32, 0)], fill=(20, 20, 20))
    return im
put("hazard", hazard(), smooth=0.4)

# ------------------------------------------------------------ world: signs (station board, km posts, exit sign, billboards)
def station_board(jp, en, prev_, next_):
    w, h = 768, 256
    im = Image.new("RGB", (w, h), (250, 250, 248)); d = ImageDraw.Draw(im)
    tc(d, (0, 10, w, 130), jp, SANS(96, 900), (20, 20, 20))
    tc(d, (0, 128, w, 168), en, SANS(34, 700), (40, 40, 40))
    d.rectangle([0, 178, w, 214], fill=TEAL)
    tc(d, (14, 178, w / 2, 214), "← " + prev_, SANS(24, 700), (255, 255, 255), "lm")
    tc(d, (w / 2, 178, w - 14, 214), next_ + " →", SANS(24, 700), (255, 255, 255), "rm")
    tc(d, (0, 218, w, 252), "KR04", SANS(22, 800), TEAL_D)
    return im
sb = station_board("霧坂", "Kirizaka", "雨宮 Amamiya", "月見橋 Tsukimibashi")
put("station_board", sb, sb, smooth=0.6, size=(624, 208))

def km_post(n):
    im = Image.new("RGB", (128, 128), (250, 250, 250)); d = ImageDraw.Draw(im)
    tc(d, (0, 0, 128, 128), str(n), SANS(80, 900), (20, 20, 20))
    return im
for k in range(4):
    put(f"km_{k}", km_post([12, 13, 14, 15][k]), smooth=0.5)

def exit_sign():
    w, h = 384, 128
    im = Image.new("RGB", (w, h), (0, 150, 75)); d = ImageDraw.Draw(im)
    d.rectangle([8, 8, 120, 120], fill=(255, 255, 255))
    d.ellipse([58, 16, 80, 38], fill=(0, 150, 75))
    d.polygon([(50, 44), (80, 44), (98, 80), (86, 84), (74, 64), (66, 96), (84, 114), (72, 118), (52, 98), (40, 116), (28, 110), (48, 80), (52, 60), (36, 72), (30, 64)], fill=(0, 150, 75))
    tc(d, (130, 8, w - 10, 80), "非常口", SANS(56, 900), (255, 255, 255))
    tc(d, (130, 78, w - 10, 120), "EMERGENCY EXIT", SANS(24, 800), (255, 255, 255))
    return im
es = exit_sign()
put("exit_sign", es, es, smooth=0.6)

def billboard(kind):
    w, h = 768, 384
    if kind == 0:
        im = ad_lager().resize((w, h), Image.LANCZOS)
    elif kind == 1:
        im = ad_mobile().resize((w, h), Image.LANCZOS)
    else:
        im = Image.new("RGB", (w, h), (10, 10, 12)); d = ImageDraw.Draw(im)
        tc(d, (20, 20, w - 20, 240), "NOCTURNE", fit(HEAVY, "NOCTURNE", w - 60, 150, d), (255, 80, 170))
        tc(d, (20, 240, w - 20, 320), "夜を、もっと自由に。", SERIF(54), (240, 240, 255))
        tc(d, (20, 320, w - 20, 370), "宵町 NIGHT MARKET", SANS(30, 700), (120, 220, 255))
    return im
for k in range(3):
    b = billboard(k)
    put(f"billboard_{k}", b, Image.fromarray((np.asarray(b, np.float32) * 0.8).astype(np.uint8)), smooth=0.5, size=(504, 252))

def buffer_sign():
    w, h = 256, 256
    im = Image.new("RGB", (w, h), (255, 255, 255)); d = ImageDraw.Draw(im)
    for k in range(-4, 8):
        x = k * 48
        d.polygon([(x, h), (x + 24, h), (x + 24 + h, 0), (x + h, 0)], fill=(210, 20, 20))
    d.ellipse([78, 78, 178, 178], fill=(255, 255, 255), outline=(20, 20, 20), width=6)
    tc(d, (78, 78, 178, 178), "止", SANS(60, 900), (210, 20, 20))
    return im
put("buffer_sign", buffer_sign(), smooth=0.5)

pack(Shelf(SIZE, pad=6, ymax=SIZEH - 70))
diff.save(os.path.join(OUT, "train_atlas_diff.png"))
emis.resize((1024, 2048), Image.LANCZOS).save(os.path.join(OUT, "train_atlas_emis.png"))
mask.resize((512, 1024), Image.NEAREST).save(os.path.join(OUT, "train_atlas_mask.png"))
diff.resize((512, 1024)).save(os.path.join(OUT, "train_atlas_preview.png"))
with open(os.path.join(OUT, "train_atlas.json"), "w", encoding="utf-8") as f:
    json.dump(meta, f, indent=1, ensure_ascii=False)
print(len(meta), "atlas entries")

# ============================================================ tileables
rng = np.random.default_rng(5)

def tile_noise(n, octaves, seed, aniso=(1, 1)):
    """Tileable value noise via FFT-filtered white noise."""
    r = np.random.default_rng(seed)
    out = np.zeros((n, n), np.float32)
    fy = np.fft.fftfreq(n)[:, None] * aniso[1]
    fx = np.fft.fftfreq(n)[None, :] * aniso[0]
    f = np.sqrt(fx ** 2 + fy ** 2) + 1e-6
    for sc, amp in octaves:
        w = r.standard_normal((n, n))
        F = np.fft.fft2(w) * np.exp(-(f * n / sc) ** 2)
        v = np.real(np.fft.ifft2(F))
        v = (v - v.mean()) / (v.std() + 1e-6)
        out += amp * v
    return out

def normal_from_height(hm, strength):
    gx = (np.roll(hm, -1, 1) - np.roll(hm, 1, 1)) * strength
    gy = (np.roll(hm, -1, 0) - np.roll(hm, 1, 0)) * strength
    nz = np.ones_like(hm)
    l = np.sqrt(gx ** 2 + gy ** 2 + nz ** 2)
    n = np.stack([-gx / l, gy / l, nz / l], -1)
    return Image.fromarray(((n * 0.5 + 0.5) * 255).astype(np.uint8))

def save(arr, name, mode="RGB"):
    Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8), mode).save(os.path.join(OUT, name))

N = 512
# moquette: woven base + small repeating motif (teal-indigo); priority = warm grey-orange
yy, xx = np.mgrid[0:N, 0:N]
weave = (np.sin(xx * math.pi / 2) * np.sin(yy * math.pi / 2)) * 0.5 + 0.5
fuzz = tile_noise(N, [(160, 1.0), (40, 0.5)], 11)
motif = ((((xx // 16) + (yy // 16)) % 4 == 0) & ((xx % 16) > 4) & ((xx % 16) < 12) & ((yy % 16) > 4) & ((yy % 16) < 12)).astype(np.float32)
def moquette(base, accent, name):
    b = np.array(base, np.float32); a = np.array(accent, np.float32)
    col = b[None, None, :] * (0.82 + 0.18 * weave[..., None]) * (1 + 0.06 * fuzz[..., None])
    col = col * (1 - motif[..., None] * 0.6) + a * motif[..., None] * 0.6
    save(col, name)
moquette((28, 74, 112), (0, 150, 148), "moquette_diff.png")
moquette((150, 92, 52), (230, 140, 60), "moquette_prio_diff.png")
normal_from_height(weave * 0.6 + fuzz * 0.05 + motif * 0.4, 1.2).save(os.path.join(OUT, "moquette_nrm.png"))

# floor: light grey-beige vinyl with speckles + soft wear
spk = rng.random((N, N)) ** 30
base = np.array([168, 166, 158], np.float32)
wear = tile_noise(N, [(256, 1.0), (64, 0.4)], 12)
col = base * (1 + 0.04 * wear[..., None]) - spk[..., None] * np.array([90, 92, 95]) + (rng.random((N, N)) ** 40)[..., None] * 60
save(col, "floor_diff.png")
# wall: off-white melamine
w_ = tile_noise(N, [(200, 1.0), (30, 0.3)], 13)
save(np.array([222, 222, 216], np.float32) * (1 + 0.015 * w_[..., None]), "wall_diff.png")
# stainless: brushed (anisotropic streaks along u) + mask (metal 1, smooth varies)
br = tile_noise(N, [(4, 1.0), (16, 0.6)], 14, aniso=(0.02, 1.0))
blot = tile_noise(N, [(300, 1.0)], 15)
sd = np.array([178, 181, 185], np.float32) * (1 + 0.05 * br[..., None] + 0.03 * blot[..., None])
save(sd, "stainless_diff.png")
sm = np.clip(0.68 + 0.08 * br - 0.06 * blot, 0.3, 0.9)
save(np.stack([np.full_like(sm, 255), np.full_like(sm, 255), np.zeros_like(sm), sm * 255], -1), "stainless_mask.png", "RGBA")
# ballast: gravel
g = tile_noise(N, [(48, 1.0), (16, 0.6), (6, 0.4)], 16)
stones = np.clip(g * 0.5 + 0.5, 0, 1)
save(np.array([95, 90, 84], np.float32) * (0.45 + 0.75 * stones[..., None]), "ballast_diff.png")

# rain on glass: drops (normal xy in RG, coverage A) and streaks (A)
def rain_drops(n=512, count=900, seed=21):
    r = np.random.default_rng(seed)
    h = np.zeros((n, n), np.float32)
    for _ in range(count):
        cx, cy = r.uniform(0, n), r.uniform(0, n)
        rad = r.uniform(1.5, 7.5) if r.random() < 0.9 else r.uniform(8, 13)
        x0, x1 = int(cx - rad - 1), int(cx + rad + 2)
        y0, y1 = int(cy - rad * 1.2 - 1), int(cy + rad * 1.2 + 2)
        ys, xs = np.mgrid[y0:y1, x0:x1]
        dd = ((xs - cx) / rad) ** 2 + ((ys - cy) / (rad * 1.15)) ** 2
        v = np.sqrt(np.clip(1 - dd, 0, 1)) * rad
        h[ys % n, xs % n] = np.maximum(h[ys % n, xs % n], v)
    hm = h / h.max()
    gx = (np.roll(hm, -1, 1) - np.roll(hm, 1, 1)) * 6
    gy = (np.roll(hm, -1, 0) - np.roll(hm, 1, 0)) * 6
    cov = np.clip(hm * 6, 0, 1)
    rgba = np.stack([np.clip(-gx * 0.5 + 0.5, 0, 1), np.clip(gy * 0.5 + 0.5, 0, 1), hm, cov], -1)
    save(rgba * 255, "rain_drops.png", "RGBA")
rain_drops()

def rain_streaks(n=512, count=260, seed=22):
    r = np.random.default_rng(seed)
    a = np.zeros((n, n), np.float32)
    for _ in range(count):
        y = r.uniform(0, n); x = r.uniform(0, n); L = r.uniform(30, 160); wdt = r.uniform(0.6, 1.8)
        xs = np.arange(int(x), int(x + L))
        wob = np.sin(xs * r.uniform(0.02, 0.08) + r.uniform(0, 6)) * r.uniform(0.5, 3)
        for k, xi in enumerate(xs):
            yc = y + wob[k] + k * r.uniform(-0.02, 0.06)
            t = k / L
            inten = (1 - t) ** 0.5 * min(1, t * 8)
            for dy in range(-2, 3):
                yi = int(yc) + dy
                a[yi % n, xi % n] = max(a[yi % n, xi % n], inten * math.exp(-(dy / wdt) ** 2))
        # bead at the head
        a[int(y) % n, int(x + L) % n] = 1
    a = np.asarray(Image.fromarray((a * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.7)), np.float32)
    save(np.stack([np.full_like(a, 255)] * 3 + [a], -1), "rain_streaks.png", "RGBA")
rain_streaks()

# window aperture mask: must match build_train.py's window layout (written by it to train_layout.json; here the same numbers)
def winmask():
    lay = json.load(open(os.path.join(OUT, "window_apertures.json"))) if os.path.exists(os.path.join(OUT, "window_apertures.json")) else None
    W, H = 1024, 64
    m = np.zeros((H, W), np.float32)
    if lay:
        for (z0, z1, y0, y1) in lay:
            u0, u1 = int(-z1 / 20 * W), int(-z0 / 20 * W)
            v0, v1 = int(y0 / 2.5 * H), int(y1 / 2.5 * H)
            m[H - 1 - v1:H - v0, max(0, u0):min(W, u1)] = 1
    img = Image.fromarray((m * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(1.0))
    img.save(os.path.join(OUT, "winmask.png"))
    print("winmask", "from layout" if lay else "EMPTY (run build_train.py first, then this script again)")
winmask()
print("textures ->", OUT)
