"""Motion lab — clip survey sheets (owner: feel).

Reads the per-clip CSV + frames written by HollowHours.EditorTools.MotionLabClips.Survey (Unity) and makes:
  art/renders/feel/clips/<clip>.png   side + 3/4 frame strip (every 2nd frame, time labels) and a height plot
  art/renders/feel/clips/clip_report.txt   per clip: length, hips height range, foot-contact phases, natural foot speed
                                           (median backward speed of the planted foot), take-off / touch-down times
Usage: python -I tools/motionlab/clipsheets.py [--tmp DIR] [--only Jump_Start,Jump_Loop]
"""
import os, sys, csv, math, argparse
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
TMP = os.environ.get("HH_FEEL_TMP", "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/feel")
OUT = os.path.join(ROOT, "art", "renders", "feel", "clips")


def font(sz):
    for f in ("C:/Windows/Fonts/consola.ttf", "C:/Windows/Fonts/arial.ttf"):
        if os.path.exists(f):
            return ImageFont.truetype(f, sz)
    return ImageFont.load_default()


def load(path):
    with open(path, newline="") as fh:
        r = csv.DictReader(fh)
        return [{k: float(v) for k, v in row.items()} for row in r]


def analyse(rows):
    n = len(rows)
    if n < 2:
        return {}
    dt = rows[1]["t"] - rows[0]["t"] or 1 / 30
    floor = min(min(r["lfY"], r["rfY"], r["ltY"], r["rtY"]) for r in rows)
    lf = [min(r["lfY"], r["ltY"]) - floor for r in rows]
    rf = [min(r["rfY"], r["rtY"]) - floor for r in rows]
    # contact = lowest point of the foot within 4 cm of the clip's floor
    lc = [h < 0.04 for h in lf]
    rc = [h < 0.04 for h in rf]
    speeds = []
    for i in range(1, n):
        for c, key in ((lc, "lfZ"), (rc, "rfZ")):
            if c[i] and c[i - 1]:
                speeds.append(-(rows[i][key] - rows[i - 1][key]) / dt)
    speeds.sort()
    nat = speeds[len(speeds) // 2] if speeds else 0.0
    air = [not (lc[i] or rc[i]) for i in range(n)]
    takeoff = next((rows[i]["t"] for i in range(n) if air[i]), None)
    touchdown = None
    if takeoff is not None:
        i0 = next(i for i in range(n) if air[i])
        touchdown = next((rows[i]["t"] for i in range(i0, n) if not air[i]), None)
    hips = [r["hipsY"] for r in rows]
    imin = min(range(n), key=lambda i: hips[i])
    return dict(n=n, length=rows[-1]["t"], floor=floor, hips_min=min(hips), hips_max=max(hips), hips_start=hips[0], hips_end=hips[-1],
                hips_min_t=rows[imin]["t"], natural_speed=nat, takeoff=takeoff, touchdown=touchdown,
                air_frames=sum(air), lf=lf, rf=rf, hips=hips, t=[r["t"] for r in rows])


def plot(a, w, h):
    im = Image.new("RGB", (w, h), (24, 26, 32))
    d = ImageDraw.Draw(im)
    t = a["t"]; T = max(t[-1], 1e-3)
    ys = a["hips"] + [v + a["floor"] for v in a["lf"]] + [v + a["floor"] for v in a["rf"]]
    lo, hi = min(ys + [0.0]) - 0.05, max(ys) + 0.05
    def P(ti, y):
        return (8 + (w - 16) * ti / T, h - 14 - (h - 28) * (y - lo) / (hi - lo))
    for gy in [x * 0.25 for x in range(int(lo * 4) - 1, int(hi * 4) + 2)]:
        if lo <= gy <= hi:
            d.line([P(0, gy), P(T, gy)], fill=(50, 54, 62))
            d.text((P(0, gy)[0] + 2, P(0, gy)[1] - 11), f"{gy:.2f}", fill=(110, 115, 125), font=font(10))
    for series, col in ((a["hips"], (230, 200, 90)), ([v + a["floor"] for v in a["lf"]], (90, 170, 255)), ([v + a["floor"] for v in a["rf"]], (255, 110, 110))):
        d.line([P(t[i], series[i]) for i in range(len(t))], fill=col, width=2)
    for key, col in (("takeoff", (120, 255, 140)), ("touchdown", (255, 160, 60))):
        if a.get(key) is not None:
            x = P(a[key], lo)[0]
            d.line([(x, 4), (x, h - 4)], fill=col)
    d.text((8, 2), "hips Y (yellow)  L foot (blue)  R foot (red)  take-off (green) touch-down (orange)", fill=(200, 200, 200), font=font(11))
    return im


def sheet(name, a, fdir):
    frames = sorted(f for f in os.listdir(fdir) if f.startswith("s") and f.endswith(".png"))
    q = sorted(f for f in os.listdir(fdir) if f.startswith("q") and f.endswith(".png"))
    if not frames:
        return None
    step = max(1, math.ceil(len(frames) / 16))
    frames = frames[::step]; q = q[::step]
    fw, fh = Image.open(os.path.join(fdir, frames[0])).size
    cols = len(frames)
    W = max(cols * fw, 900); H = 40 + fh * 2 + 30 + 200
    im = Image.new("RGB", (W, H), (16, 17, 21))
    d = ImageDraw.Draw(im)
    f13 = font(14)
    to = f"{a['takeoff']:.2f}" if a.get("takeoff") is not None else "-"
    td = f"{a['touchdown']:.2f}" if a.get("touchdown") is not None else "-"
    d.text((8, 8), f"{name}  {a['length']:.2f}s  hips {a['hips_min']:.2f}..{a['hips_max']:.2f} (start {a['hips_start']:.2f})  natural {a['natural_speed']:.2f} m/s  take-off {to}  touch-down {td}", fill=(235, 235, 235), font=f13)
    for i, f in enumerate(frames):
        im.paste(Image.open(os.path.join(fdir, f)), (i * fw, 40))
        if i < len(q):
            im.paste(Image.open(os.path.join(fdir, q[i])), (i * fw, 40 + fh))
        tsec = int(f[1:4]) / 30
        d.text((i * fw + 4, 40 + 2), f"{tsec:.2f}", fill=(255, 230, 120), font=font(12))
    im.paste(plot(a, W, 200), (0, 40 + fh * 2 + 30))
    return im


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--tmp", default=TMP)
    ap.add_argument("--only", default="")
    args = ap.parse_args()
    cdir = os.path.join(args.tmp, "clips")
    os.makedirs(OUT, exist_ok=True)
    only = set(x for x in args.only.split(",") if x)
    lines = ["clip                    len    hipsMin hipsMax hipsStart  natural  takeoff touchdown airFr"]
    for fn in sorted(os.listdir(cdir)):
        if not fn.endswith(".csv") or fn.startswith("_"):
            continue
        name = fn[:-4]
        if only and name not in only:
            continue
        a = analyse(load(os.path.join(cdir, fn)))
        if not a:
            continue
        lines.append(f"{name:22s} {a['length']:5.2f}  {a['hips_min']:6.2f}  {a['hips_max']:6.2f}  {a['hips_start']:6.2f}   {a['natural_speed']:6.2f}   "
                     f"{(a['takeoff'] if a['takeoff'] is not None else -1):6.2f}  {(a['touchdown'] if a['touchdown'] is not None else -1):6.2f}  {a['air_frames']:4d}")
        fdir = os.path.join(cdir, name)
        if os.path.isdir(fdir):
            im = sheet(name, a, fdir)
            if im:
                im.save(os.path.join(OUT, name + ".png"))
    rep = "\n".join(lines)
    open(os.path.join(OUT, "clip_report.txt"), "w").write(rep + "\n")
    print(rep)


if __name__ == "__main__":
    main()
