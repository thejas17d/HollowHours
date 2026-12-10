"""The Ledger (台帳) — source art: fetch CC0 assets, generate the room's own textures, pack everything for Unity.

  python -I tools/blender/build_ledger_assets.py            fetch + generate + pack
  python -I tools/blender/build_ledger_assets.py --no-fetch generate + pack only

Downloads (all Poly Haven, CC0, credited in docs/CREDITS.md):
  textures  -> art/textures/<id>/<id>_{diff,nor_gl,arm}.jpg            (1k)
  models    -> art/models/polyhaven/<id>/ (glTF 1k + its textures)     (imported by build_ledger.py in Blender)
Generated (PIL, ours):
  art/generated/ledger/  counter digit strip, ledger pages, pawn-ticket paper, washi (shōji), frosted rain glass,
                         noren cloth, shop sign, brass plate, abacus beads, Clerk's notice board text
Packed for Unity -> Unity/Assets/HollowHours/Art/Ledger/{Textures,Models,Generated}/
  WetLit mask = R metallic  G AO  B porosity  A dry smoothness   (from Poly Haven arm: R=AO G=rough B=metal)
"""
import json, os, shutil, sys, urllib.request
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
ART = os.path.join(ROOT, "art")
TEX = os.path.join(ART, "textures")
MODELS = os.path.join(ART, "models", "polyhaven")
GEN = os.path.join(ART, "generated", "ledger")
FONTS = os.path.join(ART, "fonts")
UNITY = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art", "Ledger")
UA = {"User-Agent": "hh-dev"}
RES = "1k"

# id -> (porosity, metal override or None)
TEXTURES = {
    "old_wood_floor": (0.55, None),
    "dark_paneled_wood": (0.45, None),
    "worn_cracked_plaster": (0.7, None),
    "book_pattern": (0.6, None),
    "lacquered_cherry_wood": (0.2, None),
    "wood_table_worn": (0.45, None),
    "green_metal_rust": (0.3, None),
    "brown_leather": (0.35, None),
    "tatami_mat": (0.7, None),
    "dark_wood": (0.45, None),
}
# id -> max texture size used in Unity (small props get 512)
MODEL_LIST = {
    "CashRegister_01": 1024,
    "wall_clock": 512,
    "vintage_telephone_wall_clock": 1024,
    "magnifying_glass_01": 512,
    "stationery_supplies": 512,
    "chinese_screen_panels": 1024,
    "vintage_pocket_watch": 512,
    "standing_chalkboard_01": 1024,
    "brass_vase_02": 512,
    "vintage_oil_lamp": 512,
    "postcard_set_01": 512,
}

def get(url, dest):
    if os.path.exists(dest) and os.path.getsize(dest) > 0:
        return
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=180) as r, open(dest + ".part", "wb") as f:
        f.write(r.read())
    os.replace(dest + ".part", dest)

def files(asset):
    req = urllib.request.Request(f"https://api.polyhaven.com/files/{asset}", headers=UA)
    return json.load(urllib.request.urlopen(req, timeout=60))

def fetch():
    for t in TEXTURES:
        info = files(t)
        diff_key = "Diffuse" if "Diffuse" in info else ("col1" if "col1" in info else None)  # book_pattern: colour variants
        for key, short in ((diff_key, "diff"), ("nor_gl", "nor_gl"), ("arm", "arm")):
            if key and key in info and RES in info[key]:
                get(info[key][RES]["jpg"]["url"], os.path.join(TEX, t, f"{t}_{short}.jpg"))
        print("tex", t, flush=True)
    for m in MODEL_LIST:
        info = files(m)
        g = info["gltf"][RES]["gltf"]
        d = os.path.join(MODELS, m)
        get(g["url"], os.path.join(d, os.path.basename(g["url"])))
        for rel, inc in g.get("include", {}).items():
            get(inc["url"], os.path.join(d, rel.replace("/", os.sep)))
        print("model", m, flush=True)

# ---------------------------------------------------------------- generated textures
def font(name, size):
    for n in (name, "NotoSerifJP.ttf", "NotoSansJP.ttf"):
        p = os.path.join(FONTS, n)
        if os.path.exists(p):
            f = ImageFont.truetype(p, size)
            try:
                f.set_variation_by_axes([700])
            except Exception:
                pass
            return f
    return ImageFont.load_default()

def noise(h, w, scale, seed):
    r = np.random.default_rng(seed)
    small = r.random((max(2, h // scale), max(2, w // scale))).astype(np.float32)
    return np.asarray(Image.fromarray((small * 255).astype(np.uint8)).resize((w, h), Image.BICUBIC), np.float32) / 255

def paper(w, h, base=(232, 224, 205), seed=1, fibres=True):
    n = noise(h, w, 6, seed) * 0.6 + noise(h, w, 40, seed + 1) * 0.4
    img = np.zeros((h, w, 3), np.float32)
    for c in range(3):
        img[..., c] = base[c] * (0.9 + 0.12 * n)
    if fibres:
        r = np.random.default_rng(seed + 7)
        im = Image.fromarray(np.clip(img, 0, 255).astype(np.uint8))
        d = ImageDraw.Draw(im)
        for _ in range(w * h // 900):
            x, y = r.integers(0, w), r.integers(0, h)
            a = r.random() * 6.28
            L = r.integers(4, 18)
            d.line([(x, y), (x + np.cos(a) * L, y + np.sin(a) * L)], fill=tuple(int(v * 0.93) for v in base), width=1)
        return im
    return Image.fromarray(np.clip(img, 0, 255).astype(np.uint8))

def gen_digits():
    """Counter drum strip: digits 0-9 stacked top→bottom, cream on black (the drum UVs wrap it once)."""
    W, H = 128, 1280
    im = Image.new("RGB", (W, H), (14, 12, 11))
    d = ImageDraw.Draw(im)
    f = font("NotoSerifJP.ttf", 104)
    for k in range(10):
        cy = k * 128 + 64
        d.rectangle([4, k * 128 + 2, W - 5, k * 128 + 125], outline=(40, 34, 28), width=2)
        d.text((W // 2, cy), str(k), font=f, fill=(236, 226, 200), anchor="mm")
    im.save(os.path.join(GEN, "ledger_counter_digits.png"))

def gen_ledger_pages():
    """Open ledger spread + closed spines atlas: ruled columns with brush entries (fictional names, no real data)."""
    W, H = 1024, 512
    im = paper(W, H, (226, 214, 186), 3)
    d = ImageDraw.Draw(im)
    f = font("YujiSyuku.ttf", 26)
    fs = font("NotoSerifJP.ttf", 18)
    red = (150, 40, 38)
    for page in (0, 1):
        x0 = 24 + page * 512
        d.line([(x0 + 470, 20), (x0 + 470, H - 20)], fill=red, width=2)
        for c in range(7):
            x = x0 + 30 + c * 64
            d.line([(x, 30), (x, H - 30)], fill=(170, 130, 110), width=1)
        d.line([(x0 + 10, 62), (x0 + 480, 62)], fill=red, width=2)
        d.text((x0 + 240, 40), "貸付台帳" if page == 0 else "質物控", font=fs, fill=(70, 50, 40), anchor="mm")
    entries = ["質　懐中時計", "質　刀一振", "利　拾日", "貸　三万円", "済", "質　帯留", "貸　五万円", "流"]
    r = np.random.default_rng(5)
    for k, e in enumerate(entries):
        page = k % 2
        col = k // 2
        x = 24 + page * 512 + 440 - col * 64
        y = 80
        for ch in e:
            d.text((x, y), ch, font=f, fill=(32 + int(r.integers(0, 20)), 26, 22))
            y += 30
    # gutter shadow
    a = np.asarray(im, np.float32)
    xs = np.arange(W)
    g = 1 - 0.35 * np.exp(-((xs - W / 2) / 26.0) ** 2)
    a *= g[None, :, None]
    Image.fromarray(np.clip(a, 0, 255).astype(np.uint8)).save(os.path.join(GEN, "ledger_pages.png"))

def gen_ticket_paper():
    im = paper(512, 512, (228, 220, 198), 11)
    d = ImageDraw.Draw(im)
    f = font("NotoSerifJP.ttf", 40)
    d.rectangle([20, 20, 491, 491], outline=(150, 40, 38), width=4)
    d.text((256, 70), "宵越質店", font=f, fill=(60, 40, 34), anchor="mm")
    d.text((256, 120), "質札", font=font("NotoSerifJP.ttf", 30), fill=(60, 40, 34), anchor="mm")
    d.ellipse([360, 380, 470, 490], outline=(170, 40, 40), width=6)
    d.text((415, 435), "宵", font=font("NotoSerifJP.ttf", 56), fill=(170, 40, 40), anchor="mm")
    im = im.filter(ImageFilter.GaussianBlur(0.6))
    im.save(os.path.join(GEN, "ledger_ticket.png"))

def gen_washi():
    """Shōji washi: translucent paper with fibres (used as base + emission mask for the backlit partition)."""
    im = paper(512, 512, (236, 230, 214), 21)
    im.save(os.path.join(GEN, "ledger_washi.png"))

def gen_frost():
    """Frosted window: RGB = rain-lit city tint, A = frost density (RainGlass shader); drop map in a 2nd texture."""
    W = H = 512
    base = noise(H, W, 4, 31) * 0.5 + noise(H, W, 32, 32) * 0.5
    col = np.zeros((H, W, 4), np.float32)
    col[..., 0] = 60 + 60 * base
    col[..., 1] = 72 + 70 * base
    col[..., 2] = 96 + 80 * base
    col[..., 3] = 150 + 90 * base
    Image.fromarray(col.astype(np.uint8), "RGBA").save(os.path.join(GEN, "ledger_frost.png"))
    # droplets: R = height, G/B = streak paths
    r = np.random.default_rng(33)
    drops = Image.new("RGB", (W, H), (0, 0, 0))
    d = ImageDraw.Draw(drops)
    for _ in range(900):
        x, y = r.integers(0, W), r.integers(0, H)
        rad = r.integers(1, 5)
        d.ellipse([x - rad, y - rad, x + rad, y + rad], fill=(255, 0, 0))
    for _ in range(40):
        x = r.integers(0, W)
        y0 = r.integers(0, H)
        L = r.integers(40, 200)
        d.line([(x, y0), (x + r.integers(-6, 6), y0 + L)], fill=(180, 255, 0), width=int(r.integers(1, 3)))
    drops = drops.filter(ImageFilter.GaussianBlur(1.2))
    drops.save(os.path.join(GEN, "ledger_drops.png"))

def gen_signs():
    """Shop sign + noren + vault plate + Clerk's notice, one 1024 atlas (rects listed in ledger_signs.json)."""
    W = H = 1024
    im = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    rects = {}
    # 1) vault plate (brass): 宵越質店 / YOIGOSHI PAWN & LOAN — top strip 1024x160
    d.rectangle([0, 0, 1023, 159], fill=(150, 112, 52, 255))
    d.rectangle([8, 8, 1015, 151], outline=(90, 62, 26, 255), width=6)
    d.text((512, 62), "宵 越 質 店", font=font("NotoSerifJP.ttf", 78), fill=(54, 36, 16, 255), anchor="mm")
    d.text((512, 128), "YOIGOSHI  PAWN  &  LOAN   ·   EST. 1931", font=font("NotoSerifJP.ttf", 28), fill=(64, 44, 20, 255), anchor="mm")
    rects["vault_plate"] = [0, 0, 1024, 160]
    # 2) noren (indigo, white 質) — 512x384 at (0,160)
    d.rectangle([0, 160, 511, 543], fill=(28, 36, 64, 255))
    for k in range(1, 3):
        d.line([(k * 170, 160), (k * 170, 543)], fill=(16, 20, 40, 255), width=6)
    d.ellipse([136, 232, 376, 472], fill=(226, 222, 210, 255))
    d.text((256, 352), "質", font=font("NotoSerifJP.ttf", 180), fill=(28, 36, 64, 255), anchor="mm")
    rects["noren"] = [0, 160, 512, 384]
    # 3) target plate (enamel) — 512x192 at (512,160): "締め高" label only (digits are live TMP)
    d.rectangle([512, 160, 1023, 351], fill=(24, 22, 20, 255))
    d.rectangle([520, 168, 1015, 343], outline=(186, 150, 80, 255), width=4)
    d.text((768, 214), "本日の締め高", font=font("NotoSerifJP.ttf", 44), fill=(220, 200, 160, 255), anchor="mm")
    d.text((768, 300), "TONIGHT'S TOTAL", font=font("NotoSerifJP.ttf", 30), fill=(160, 140, 110, 255), anchor="mm")
    rects["target_plate"] = [512, 160, 512, 192]
    # 4) lamp labels 多 / 少 / 開 — 3 x 128 at (512,352)
    for k, ch in enumerate(("多", "少", "開")):
        x0 = 512 + k * 170
        d.rectangle([x0, 352, x0 + 160, 479], fill=(20, 18, 16, 255))
        d.text((x0 + 80, 416), ch, font=font("NotoSerifJP.ttf", 96), fill=(230, 220, 200, 255), anchor="mm")
        rects["lamp_" + "osk"[k]] = [x0, 352, 160, 128]
    # 5) house notice (paper) — 512x480 at (0,544)
    p = paper(512, 480, (226, 216, 190), 41)
    im.paste(p, (0, 544))
    d = ImageDraw.Draw(im)
    lines = ["御注意", "", "一、借りは各自台帳に記すべし", "一、締め高に合わぬ時は", "　　最も外れた者より取り立てる", "一、多く記した者は", "　　少なく記した者より取る", "", "番頭"]
    y = 584
    for ln in lines:
        d.text((40, y), ln, font=font("NotoSerifJP.ttf", 30 if ln != "御注意" else 44), fill=(40, 30, 24, 255))
        y += 46 if ln else 20
    rects["notice"] = [0, 544, 512, 480]
    # 6) deposit box number plates 01..13 — 13 x (96x48) grid at (512,544)
    for k in range(13):
        x0 = 512 + (k % 5) * 100
        y0 = 544 + (k // 5) * 56
        d.rectangle([x0, y0, x0 + 95, y0 + 47], fill=(176, 140, 72, 255))
        d.text((x0 + 48, y0 + 24), f"{k + 1:02d}" if k < 12 else "二重", font=font("NotoSerifJP.ttf", 30), fill=(50, 34, 16, 255), anchor="mm")
        rects[f"box_{k + 1:02d}"] = [x0, y0, 96, 48]
    # 7) calendar page (Shōwa-ish fictional) — 256x320 at (768,720)
    cal = paper(240, 300, (236, 230, 216), 51)
    cd = ImageDraw.Draw(cal)
    cd.text((120, 40), "十二月", font=font("NotoSerifJP.ttf", 40), fill=(150, 30, 30), anchor="mm")
    for k in range(31):
        cd.text((22 + (k % 7) * 32, 92 + (k // 7) * 40), str(k + 1), font=font("NotoSerifJP.ttf", 20), fill=(40, 34, 30))
    im.paste(cal, (776, 720))
    rects["calendar"] = [776, 720, 240, 300]
    im.save(os.path.join(GEN, "ledger_signs.png"))
    json.dump({"size": [W, H], "rects": rects}, open(os.path.join(GEN, "ledger_signs.json"), "w"), indent=1)

def gen_book_spines():
    """Spines for the ledger shelves: dark cloth bindings with brush labels."""
    W, H = 1024, 512
    r = np.random.default_rng(61)
    im = Image.new("RGB", (W, H), (20, 16, 14))
    d = ImageDraw.Draw(im)
    x = 0
    labels = ["台帳", "質物", "貸付", "利息", "控", "流質", "元帳", "日記"]
    f = font("NotoSerifJP.ttf", 34)
    while x < W:
        w = int(r.integers(44, 82))
        c = [(70, 30, 26), (30, 40, 56), (46, 52, 34), (60, 48, 30), (34, 30, 28)][int(r.integers(0, 5))]
        shade = 0.8 + 0.3 * r.random()
        c = tuple(int(v * shade) for v in c)
        d.rectangle([x, 0, x + w - 3, H], fill=c)
        d.rectangle([x + 6, 40, x + w - 9, 46], fill=(170, 140, 80))
        d.rectangle([x + 6, H - 46, x + w - 9, H - 40], fill=(170, 140, 80))
        lbl = labels[int(r.integers(0, len(labels)))]
        d.rectangle([x + 8, 80, x + w - 11, 80 + 44 * len(lbl) + 20], fill=(214, 204, 180))
        y = 100
        for ch in lbl:
            d.text((x + w // 2 - 2, y + 16), ch, font=f, fill=(30, 24, 20), anchor="mm")
            y += 44
        x += w
    im.save(os.path.join(GEN, "ledger_spines.png"))

# name -> (r, g, b, metallic, smoothness, porosity)   flat swatches for small parts (one material: L_palette)
PALETTE = {
    "brass": (176, 134, 62, 1.0, 0.62, 0.0), "brass_dark": (112, 82, 38, 1.0, 0.45, 0.0),
    "steel": (88, 92, 90, 1.0, 0.5, 0.0), "steel_dark": (38, 40, 40, 1.0, 0.38, 0.0),
    "iron_black": (22, 22, 22, 0.8, 0.3, 0.0), "chrome": (190, 190, 186, 1.0, 0.8, 0.0),
    "lacquer_black": (16, 14, 13, 0.0, 0.78, 0.1), "lacquer_red": (118, 24, 20, 0.0, 0.72, 0.1),
    "wood_dark": (46, 30, 20, 0.0, 0.35, 0.5), "wood_mid": (98, 66, 40, 0.0, 0.35, 0.5),
    "wood_light": (168, 130, 88, 0.0, 0.3, 0.6), "bamboo": (186, 156, 98, 0.0, 0.35, 0.5),
    "paper": (226, 216, 190, 0.0, 0.08, 0.9), "paper_old": (196, 178, 140, 0.0, 0.06, 0.9),
    "cloth_indigo": (30, 38, 66, 0.0, 0.05, 0.9), "cloth_wool": (52, 46, 42, 0.0, 0.04, 0.9),
    "cloth_red": (110, 24, 26, 0.0, 0.05, 0.9), "felt_green": (30, 58, 40, 0.0, 0.04, 0.9),
    "tatami_edge": (28, 38, 30, 0.0, 0.1, 0.8), "rope": (150, 120, 80, 0.0, 0.1, 0.8),
    "bead": (96, 46, 22, 0.0, 0.66, 0.1), "rubber": (18, 18, 18, 0.0, 0.25, 0.1),
    "ceramic": (206, 200, 190, 0.0, 0.75, 0.05), "enamel_green": (30, 70, 52, 0.0, 0.7, 0.05),
    "enamel_white": (220, 218, 210, 0.0, 0.7, 0.05), "gold": (210, 168, 70, 1.0, 0.7, 0.0),
    "cash": (150, 160, 130, 0.0, 0.1, 0.9), "recess": (10, 9, 8, 0.0, 0.1, 0.5),
    "plaster_dark": (60, 54, 48, 0.0, 0.1, 0.8), "skirting": (30, 22, 16, 0.0, 0.4, 0.4),
}

def gen_palette():
    n, cell = 8, 16
    diff = Image.new("RGB", (n * cell, n * cell), (255, 0, 255))
    mask = Image.new("RGBA", (n * cell, n * cell), (0, 255, 128, 128))
    dd, md = ImageDraw.Draw(diff), ImageDraw.Draw(mask)
    uv = {}
    for k, (name, (r, g, b, m, sm, por)) in enumerate(PALETTE.items()):
        x, y = (k % n) * cell, (k // n) * cell
        dd.rectangle([x, y, x + cell - 1, y + cell - 1], fill=(r, g, b))
        md.rectangle([x, y, x + cell - 1, y + cell - 1], fill=(int(m * 255), 255, int(por * 255), int(sm * 255)))
        uv[name] = [(x + cell / 2) / (n * cell), 1 - (y + cell / 2) / (n * cell)]
    diff.save(os.path.join(GEN, "ledger_palette_diff.png"))
    mask.save(os.path.join(GEN, "ledger_palette_mask.png"))
    json.dump(uv, open(os.path.join(GEN, "ledger_palette.json"), "w"), indent=1)

def generate():
    os.makedirs(GEN, exist_ok=True)
    gen_palette()
    gen_digits(); gen_ledger_pages(); gen_ticket_paper(); gen_washi(); gen_frost(); gen_signs(); gen_book_spines()
    print("generated", sorted(os.listdir(GEN)), flush=True)

# ---------------------------------------------------------------- pack for Unity
def arm_to_mask(arm_path, out_path, porosity, size=1024):
    a = np.asarray(Image.open(arm_path).convert("RGB"), np.float32) / 255
    ao, rough, metal = a[..., 0], a[..., 1], a[..., 2]
    rgba = np.stack([metal, ao, np.full_like(ao, porosity), 1 - rough], -1)
    im = Image.fromarray((rgba * 255).astype(np.uint8), "RGBA")
    if im.width > size:
        im = im.resize((size, size), Image.LANCZOS)
    im.save(out_path)

def pack():
    tdst = os.path.join(UNITY, "Textures")
    for t, (por, _) in TEXTURES.items():
        src = os.path.join(TEX, t)
        if not os.path.isdir(src):
            print("missing texture", t); continue
        out = os.path.join(tdst, t); os.makedirs(out, exist_ok=True)
        shutil.copy2(os.path.join(src, f"{t}_diff.jpg"), os.path.join(out, f"{t}_diff.jpg"))
        shutil.copy2(os.path.join(src, f"{t}_nor_gl.jpg"), os.path.join(out, f"{t}_nrm.jpg"))
        m = os.path.join(out, f"{t}_mask.png")
        if not os.path.exists(m):
            arm_to_mask(os.path.join(src, f"{t}_arm.jpg"), m, por)
    # model textures: diff / nrm / mask per material set, named after the source files
    mdst = os.path.join(UNITY, "Props")
    for m, size in MODEL_LIST.items():
        src = os.path.join(MODELS, m, "textures")
        if not os.path.isdir(src):
            print("missing model", m); continue
        out = os.path.join(mdst, m); os.makedirs(out, exist_ok=True)
        for f in os.listdir(src):
            p = os.path.join(src, f)
            base = f.replace("_1k", "")
            if "_diff" in base:
                shutil.copy2(p, os.path.join(out, base))
            elif "_nor_gl" in base:
                shutil.copy2(p, os.path.join(out, base.replace("_nor_gl", "_nrm")))
            elif "_arm" in base:
                mp = os.path.join(out, os.path.splitext(base.replace("_arm", "_mask"))[0] + ".png")
                if not os.path.exists(mp):
                    arm_to_mask(p, mp, 0.3, size)
        json.dump({"maxSize": size}, open(os.path.join(out, "import.json"), "w"))
    gdst = os.path.join(UNITY, "Generated"); os.makedirs(gdst, exist_ok=True)
    for f in os.listdir(GEN):
        shutil.copy2(os.path.join(GEN, f), os.path.join(gdst, f))
    # the Blender export (written by build_ledger.py)
    exp = os.path.join(ART, "export", "ledger")
    if os.path.isdir(exp):
        mo = os.path.join(UNITY, "Models"); os.makedirs(mo, exist_ok=True)
        for f in os.listdir(exp):
            if f.endswith((".fbx", ".json")):
                shutil.copy2(os.path.join(exp, f), os.path.join(mo, f))
    print("packed ->", UNITY, flush=True)

if __name__ == "__main__":
    if "--no-fetch" not in sys.argv:
        fetch()
    generate()
    if "--no-pack" not in sys.argv:
        pack()
