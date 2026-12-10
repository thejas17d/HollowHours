"""Strand-card hair textures for the short-haired survivors (character owner). Pure Python: numpy + Pillow.

    python -I tools/character/gen_hair_cards.py            (writes art/character/hair/<id>_cards.png)

Layout of the 1024x1024 RGBA texture (image rows from the top), shared with tools/blender/character/hair_cards.py:
  rows   0..767   8 x 2 card cells of 128 x 384 px. Strands run top (root) -> bottom (tip).
                  row 0 = dense cards (main layers), row 1 = sparse / wispy cards (top layer and the hairline)
  rows 768..1023  the scalp-cap patch: dense strands from the crown (top) down to the rim (bottom); periodic in x over
                  the first 94% of the width (the last 6% repeats the start, so the cylinder seam of the cap UVs is hidden)
Albedo = hair colour per strand (random brightness, darker roots, a few grey strands for Ren), alpha = coverage
(tapered tips). Fully transparent texels carry the dilated strand colour so mip-maps do not bleed black/white.
"""
import os, math
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, "art", "character", "hair")
S = 1024
CELL_W, CELL_H, COLS, ROWS = 128, 384, 8, 2
PATCH_Y = ROWS * CELL_H
SS = 2  # supersampling

# sRGB albedo of the hair (Japanese black-brown), grey = fraction of grey strands
HAIR = {
    "kaito": dict(color=(0.135, 0.105, 0.088), grey=0.0, seed=11, wave=0.9),
    "ren": dict(color=(0.115, 0.098, 0.090), grey=0.06, seed=23, wave=0.5),
}


def strand(draw_a, draw_c, x0, y0, length, width, col, rng, wave, wrap_w=None, alpha=1.0, steps=24):
    """One strand as a polyline with tapered width and alpha (root at y0, growing down)."""
    ang = rng.normal(0, 0.06)
    ph = rng.random() * 6.28
    amp = wave * rng.uniform(0.5, 2.5) * SS
    pts = []
    for i in range(steps + 1):
        t = i / steps
        x = x0 + math.sin(ang) * length * t + amp * math.sin(ph + t * rng.uniform(2, 5))
        y = y0 + math.cos(ang) * length * t
        pts.append((x, y, t))
    for (xa, ya, ta), (xb, yb, tb) in zip(pts[:-1], pts[1:]):
        tm = (ta + tb) / 2
        a = alpha * (1.0 if tm < 0.65 else max(0.0, 1.0 - (tm - 0.65) / 0.35) ** 1.3)
        w = max(1, int(round(width * (1.0 - 0.6 * tm))))
        dark = 0.62 + 0.38 * min(1.0, tm / 0.35)              # darker roots
        c = tuple(int(255 * min(1.0, v * dark)) for v in col)
        for dx in ((0,) if wrap_w is None else (0, -wrap_w, wrap_w)):
            seg = [(xa + dx, ya), (xb + dx, yb)]
            draw_a.line(seg, fill=int(255 * a), width=w)
            draw_c.line(seg, fill=c, width=w)


def strand_colour(base, rng, grey):
    if rng.random() < grey:
        g = rng.uniform(0.38, 0.55)
        return (g, g * 0.98, g * 0.96)
    k = rng.uniform(0.72, 1.3)
    return tuple(min(1.0, v * k) for v in base)


def make(hid, p):
    rng = np.random.default_rng(p["seed"])
    W, H = S * SS, S * SS
    A = Image.new("L", (W, H), 0); C = Image.new("RGB", (W, H), (0, 0, 0))
    da, dc = ImageDraw.Draw(A), ImageDraw.Draw(C)
    base, grey, wave = p["color"], p["grey"], p["wave"]
    for r in range(ROWS):
        for c in range(COLS):
            x0, y0 = c * CELL_W * SS, r * CELL_H * SS
            cw, ch = CELL_W * SS, CELL_H * SS
            n = int(rng.integers(120, 150)) if r == 0 else int(rng.integers(30, 46))
            for _ in range(n):
                # strands bunch slightly toward the card centre (clumps), stay inside the cell
                u = np.clip(rng.normal(0.5, 0.2 if r == 0 else 0.24), 0.06, 0.94)
                L = ch * (rng.uniform(0.55, 0.97) if r == 0 else rng.uniform(0.35, 0.97))
                root = y0 + ch * rng.uniform(0.0, 0.08)
                strand(da, dc, x0 + u * cw, root, min(L, y0 + ch - root - 2), rng.uniform(1.6, 3.2), strand_colour(base, rng, grey),
                       rng, wave, alpha=rng.uniform(0.75, 1.0))
    # scalp-cap patch (periodic over 94% of the width)
    pw = int(S * 0.94) * SS
    y0, ph = PATCH_Y * SS, (S - PATCH_Y) * SS
    for _ in range(2600):
        x = rng.random() * pw
        root = y0 + rng.uniform(-0.05, 0.85) * ph
        L = ph * rng.uniform(0.25, 0.6)
        strand(da, dc, x, max(y0, root), min(L, y0 + ph - max(y0, root) - 1), rng.uniform(1.6, 3.0),
               strand_colour(base, rng, grey), rng, wave * 0.5, wrap_w=pw, alpha=rng.uniform(0.7, 1.0))
    # copy the start of the patch into the last 6%
    patch = np.array(A)[y0:y0 + ph]; patch_c = np.array(C)[y0:y0 + ph]
    a = np.array(A); c = np.array(C)
    a[y0:y0 + ph, pw:] = patch[:, :W - pw]; c[y0:y0 + ph, pw:] = patch_c[:, :W - pw]
    # the patch keeps a dark under-layer so the cap never shows bare scalp between strands
    under = (np.array(base) * 0.55 * 255).astype(np.uint8)
    cov = a[y0:y0 + ph].astype(np.float32) / 255.0
    c[y0:y0 + ph] = (c[y0:y0 + ph] * cov[..., None] + under[None, None, :] * (1 - cov[..., None])).astype(np.uint8)
    a[y0:y0 + ph] = np.maximum(a[y0:y0 + ph], 150)
    A = Image.fromarray(a).resize((S, S), Image.LANCZOS)
    C = Image.fromarray(c).resize((S, S), Image.LANCZOS)
    # un-premultiply-ish + dilate colour into empty texels (mip-safe)
    al = np.asarray(A).astype(np.float32) / 255.0
    col = np.asarray(C).astype(np.float32)
    blur_c = np.asarray(C.filter(ImageFilter.GaussianBlur(6))).astype(np.float32)
    blur_a = np.asarray(A.filter(ImageFilter.GaussianBlur(6))).astype(np.float32)[..., None] / 255.0
    fill = np.where(blur_a > 1e-3, blur_c / np.maximum(blur_a, 1e-3), np.array(base) * 255 * 0.8)
    rgb = np.where(al[..., None] > 0.02, col / np.maximum(al[..., None], 0.35), fill)
    rgb = np.clip(rgb, 0, 255)
    out = np.dstack([rgb, al * 255]).astype(np.uint8)
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, f"{hid}_cards.png")
    Image.fromarray(out, "RGBA").save(path)
    print("[hair]", path)


def main():
    for hid, p in HAIR.items():
        make(hid, p)


if __name__ == "__main__":
    main()
