"""Copy/pack art into the Unity project.

For every texture set used in tools/materials.json:
  <tex>_diff.jpg -> BaseMap
  <tex>_nor_gl.jpg -> Normal (OpenGL convention == Unity)
  <tex>_mask_p<porosity>.png -> R metallic(0) G AO  B porosity  A dry smoothness (WetLit adds rain)
Also copies generated atlases, the alley FBX, lights JSON and materials.json.
Usage: python -I tools/pack_unity_textures.py <UnityProjectDir>
"""
import json, os, shutil, sys
import numpy as np
from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TEX = os.path.join(ROOT, "art", "textures")
GEN = os.path.join(ROOT, "art", "generated")
EXP = os.path.join(ROOT, "art", "export")

def main(unity):
    dst = os.path.join(unity, "Assets", "HollowHours", "Art")
    os.makedirs(dst, exist_ok=True)
    mats = json.load(open(os.path.join(ROOT, "tools", "materials.json"), encoding="utf-8"))
    for name, d in mats.items():
        if name.startswith("_") or "tex" not in d:
            continue
        t, wet = d["tex"], d.get("wet", 0.0)
        out = os.path.join(dst, "Textures", t)
        os.makedirs(out, exist_ok=True)
        src = os.path.join(TEX, t)
        for a, b in ((f"{t}_diff.jpg", f"{t}_diff.jpg"), (f"{t}_nor_gl.jpg", f"{t}_nrm.jpg")):
            if not os.path.exists(os.path.join(out, b)):
                shutil.copy2(os.path.join(src, a), os.path.join(out, b))
        # mask for HollowHours/WetLit: R metallic(0) G AO  B porosity  A DRY smoothness (the shader adds wetness)
        por = d.get("porosity", 0.6)
        mask_path = os.path.join(out, f"{t}_mask_p{int(por * 100)}.png")
        if not os.path.exists(mask_path):
            rough = np.asarray(Image.open(os.path.join(src, f"{t}_rough.jpg")).convert("L"), np.float32) / 255
            ao_p = os.path.join(src, f"{t}_ao.jpg")
            ao = np.asarray(Image.open(ao_p).convert("L"), np.float32) / 255 if os.path.exists(ao_p) else np.ones_like(rough)
            smooth = 1 - rough
            h, w = rough.shape
            rgba = np.stack([np.zeros_like(rough), ao, np.full_like(rough, por), smooth], -1)
            Image.fromarray((rgba * 255).astype(np.uint8), "RGBA").resize((min(w, 1024), min(h, 1024)), Image.LANCZOS).save(mask_path)
        print("tex", t, flush=True)
    g = os.path.join(dst, "Generated")
    os.makedirs(g, exist_ok=True)
    for f in os.listdir(GEN):
        if f.endswith((".png", ".json")) and "preview" not in f:
            shutil.copy2(os.path.join(GEN, f), os.path.join(g, f))
    m = os.path.join(dst, "Models")
    os.makedirs(m, exist_ok=True)
    for f in os.listdir(EXP):   # only the alley export (other owners keep sub-folders in art/export)
        if f.startswith("Alley01") and os.path.isfile(os.path.join(EXP, f)):
            shutil.copy2(os.path.join(EXP, f), os.path.join(m, f))
    shutil.copy2(os.path.join(ROOT, "tools", "materials.json"), os.path.join(dst, "materials.json"))
    # rain streak + splash sprites
    fx = os.path.join(dst, "FX"); os.makedirs(fx, exist_ok=True)
    yy, xx = np.mgrid[0:128, 0:32]
    streak = np.exp(-((xx - 15.5) / 3.0) ** 2) * np.clip(np.sin(np.pi * yy / 127), 0, 1) ** 0.7
    Image.fromarray(np.dstack([np.full((128, 32, 3), 255, np.uint8), (streak * 255).astype(np.uint8)]), "RGBA").save(os.path.join(fx, "rain_streak.png"))
    yy, xx = np.mgrid[0:64, 0:64] - 31.5
    rr = np.sqrt(xx ** 2 + yy ** 2) / 31.5
    ring = np.exp(-((rr - 0.75) / 0.12) ** 2) * (rr < 1)
    Image.fromarray(np.dstack([np.full((64, 64, 3), 255, np.uint8), (ring * 255).astype(np.uint8)]), "RGBA").save(os.path.join(fx, "rain_splash.png"))
    # soft vertical glow streak for fake wet-street reflections (vertex colour tints it)
    yy, xx = np.mgrid[0:256, 0:64]
    u, v = (xx + 0.5) / 64, (yy + 0.5) / 256
    a = np.exp(-((u - 0.5) / 0.2) ** 2) * np.sin(np.pi * v) ** 1.5
    noise = np.random.default_rng(1).random((256, 1)) * 0.35 + 0.65  # ripple banding
    a = np.clip(a * noise, 0, 1)
    Image.fromarray(np.dstack([np.full((256, 64, 3), 255, np.uint8), (a * 255).astype(np.uint8)]), "RGBA").save(os.path.join(fx, "neon_streak.png"))
    # soft mist puff for the low ground haze particles
    yy, xx = np.mgrid[0:128, 0:128]
    rr = np.sqrt((xx - 63.5) ** 2 + (yy - 63.5) ** 2) / 63.5
    rng = np.random.default_rng(5)
    n = np.asarray(Image.fromarray((rng.random((8, 8)) * 255).astype(np.uint8)).resize((128, 128), Image.BICUBIC), np.float32) / 255
    a = np.clip(1 - rr, 0, 1) ** 1.8 * (0.55 + 0.45 * n)
    Image.fromarray(np.dstack([np.full((128, 128, 3), 255, np.uint8), (np.clip(a, 0, 1) * 255).astype(np.uint8)]), "RGBA").save(os.path.join(fx, "mist.png"))
    print("done ->", dst)

if __name__ == "__main__":
    main(sys.argv[1])
