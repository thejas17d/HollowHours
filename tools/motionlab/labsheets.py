"""Motion lab — scenario sheets, GIFs and numbers (owner: feel).

Input:  <tmp>/feel/lab/<label>/<scenario>.csv + <scenario>/g###.png (game camera) + w###.png (side witness camera),
        written by HollowHours.EditorTools.MotionLabTests (Unity, Play Mode).
Output: art/renders/feel/lab/<label>/<scenario>_strip.png   witness + game frames every ~0.13 s with state/vy labels
        art/renders/feel/lab/<label>/<scenario>.gif          witness | game side by side, real time (15 fps)
        art/renders/feel/lab/<label>/<scenario>_plot.png     y / vy / speed / foot heights / state timeline
        art/renders/feel/lab/<label>/summary.txt (+ summary.json)   per scenario numbers:
            air time, apex, jump distance, landing kind, take-off delay (press -> feet off), stop distance/time,
            foot sliding: mean / p90 speed (cm/s) of the planted foot's lowest point, % planted frames sliding > 12 cm/s,
            foot float: mean height (cm) of the planted foot above the ground under it
Compare: python -I tools/motionlab/labsheets.py --label before --label after  (writes compare.txt for both)
"""
import os, sys, csv, math, json, argparse
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
TMP = os.environ.get("HH_FEEL_TMP", "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/feel")
OUT = os.path.join(ROOT, "art", "renders", "feel", "lab")
STATE_COL = {}
PALETTE = [(90, 170, 255), (255, 170, 60), (120, 230, 140), (240, 100, 110), (200, 140, 255), (240, 220, 90), (90, 220, 220),
           (255, 120, 200), (170, 170, 170), (130, 200, 90), (255, 200, 150), (150, 150, 255)]


def font(sz):
    for f in ("C:/Windows/Fonts/consola.ttf", "C:/Windows/Fonts/arial.ttf"):
        if os.path.exists(f):
            return ImageFont.truetype(f, sz)
    return ImageFont.load_default()


def fnum(v):
    try:
        return float(v)
    except ValueError:
        return float("nan")


def load(path):
    with open(path, newline="") as fh:
        rows = list(csv.DictReader(fh))
    out = []
    for r in rows:
        d = {}
        for k, v in r.items():
            d[k] = v if k in ("state", "next") else fnum(v)
        out.append(d)
    return out


def state_color(s):
    if s not in STATE_COL:
        STATE_COL[s] = PALETTE[len(STATE_COL) % len(PALETTE)]
    return STATE_COL[s]


PLANT = 0.05   # (kept for reference) absolute planted band
STANCE = 0.0   # extra margin (m) on the stance threshold
STANCE_PCT = 0.3  # stance = the lowest 30 % of a foot's grounded toe heights (a walk/run cycle is ~30-40 % stance per foot)


def analyse(rows):
    n = len(rows)
    dt = 1 / 30
    res = {"frames": n}
    # ---- jump / air
    air = [r["grounded"] < 0.5 for r in rows]
    if any(air):
        i0 = air.index(True)
        i1 = next((i for i in range(i0, n) if not air[i]), n - 1)
        y0 = rows[i0 - 1]["y"] if i0 > 0 else rows[i0]["y"]
        res["air_time"] = (i1 - i0) * dt
        res["apex"] = max(r["y"] for r in rows[i0:i1 + 1]) - y0
        res["air_distance"] = math.hypot(rows[i1]["x"] - rows[max(0, i0 - 1)]["x"], rows[i1]["z"] - rows[max(0, i0 - 1)]["z"])
        res["land_kind"] = int(rows[min(n - 1, i1 + 1)]["landKind"])
        res["land_drop"] = rows[min(n - 1, i1 + 1)]["drop"]
        res["speed_before_land"] = rows[max(0, i1 - 1)]["speed"]
        res["speed_0.3s_after_land"] = rows[min(n - 1, i1 + 9)]["speed"]
        press = next((i for i in range(n) if rows[i]["jump"] > 0.5), None)
        if press is not None and press <= i0:
            res["press_to_takeoff"] = (i0 - press) * dt
        # arms: highest hand above the shoulders while airborne (the UAL jump throws both hands over the head)
        if "handL" in rows[0] and "shoulder" in rows[0]:
            hs = [max(r["handL"], r["handR"]) - r["shoulder"] for r in rows[i0:i1 + 1]
                  if not any(math.isnan(r[k]) for k in ("handL", "handR", "shoulder"))]
            if hs:
                res["air_hand_over_shoulder_cm"] = 100 * max(hs)
        # visible states during air
        res["air_states"] = " > ".join(dict.fromkeys(r["state"] for r in rows[i0:min(n, i1 + 12)]))
    # ---- stopping
    stick = [math.hypot(r["stickx"], r["sticky"]) for r in rows]
    rel = next((i for i in range(1, n) if stick[i - 1] > 0.1 and stick[i] < 0.01), None)
    if rel is not None:
        j = next((k for k in range(rel, n) if rows[k]["speed"] < 0.05), n - 1)
        res["stop_time"] = (j - rel) * dt
        res["stop_distance"] = math.hypot(rows[j]["x"] - rows[rel]["x"], rows[j]["z"] - rows[rel]["z"])
    res["max_speed"] = max(r["speed"] for r in rows)
    # ---- feet: planted = toe (ball) bone within 3 cm of the ground under it in both frames (the ball is the stance pivot);
    # slide = horizontal speed of that bone while planted. foot float = mean toe height while planted.
    slides, floats, sliding = [], [], 0
    prev = None
    # stance = the foot within STANCE of its own lowest grounded height in this scenario (hover-invariant: a rig whose
    # soles hover 4 cm and one planted at 0 are judged on the same footing)
    # stance uses the toe-bone height (recorded in every capture) relative to that foot's own distribution, so
    # captures with different sole offsets compare fairly: stance = lowest STANCE_PCT of the foot's grounded frames
    def hgt(r, side):
        return r[side + "ty"] - r[side + "g"]
    low_ref = []
    for side in ("l", "r"):
        hs = sorted(h for h in (hgt(r, side) for r in rows if r["grounded"] > 0.5 and not math.isnan(r[side + "g"])) if not math.isnan(h))
        low_ref.append(hs[int(STANCE_PCT * (len(hs) - 1))] - STANCE if hs else 0.0)
    for r in rows:
        feet = []
        for side in ("l", "r"):
            g = r[side + "g"]
            if math.isnan(g):
                feet.append(None); continue
            sole = r.get("sole" + side.upper(), float("nan"))   # real sole above ground (BakeMesh), when recorded
            fl = sole if isinstance(sole, float) and not math.isnan(sole) else r[side + "ty"] - g
            feet.append((hgt(r, side), r[side + "tx"], r[side + "tz"], fl))
        if prev is not None and r["grounded"] > 0.5:
            for k in range(2):
                a, b = prev[k], feet[k]
                if a is None or b is None:
                    continue
                if a[0] < low_ref[k] + STANCE and b[0] < low_ref[k] + STANCE:
                    v = math.hypot(b[1] - a[1], b[2] - a[2]) / dt
                    slides.append(v)
                    floats.append(b[3])
                    if v > 0.12:
                        sliding += 1
        prev = feet
    if slides:
        s = sorted(slides)
        res["slide_mean_cms"] = 100 * sum(s) / len(s)
        res["slide_p90_cms"] = 100 * s[int(0.9 * (len(s) - 1))]
        res["slide_pct_over12"] = 100 * sliding / len(s)
        res["foot_float_cm"] = 100 * sum(floats) / len(floats)
    res["states"] = " > ".join(dict.fromkeys(r["state"] for r in rows))
    res["max_lean_roll"] = max(abs(r["roll"]) for r in rows)
    res["min_dip_cm"] = 100 * min(r["dip"] for r in rows)
    res["fov_max"] = max(r["fov"] for r in rows)
    return res


def plot(rows, w, h):
    im = Image.new("RGB", (w, h), (22, 24, 30))
    d = ImageDraw.Draw(im)
    n = len(rows)
    T = max(1, n - 1)
    f10 = font(11)
    lanes = [("y (m)", lambda r: r["y"], (230, 200, 90)), ("vy (m/s)", lambda r: r["vy"], (120, 230, 140)),
             ("speed (m/s)", lambda r: r["speed"], (90, 170, 255)),
             ("feet above ground (m) L blue / R red", None, None)]
    lh = (h - 40) // (len(lanes) + 1)
    def X(i):
        return 60 + (w - 70) * i / T
    for li, (name, fn, col) in enumerate(lanes):
        top = 6 + li * lh
        d.rectangle([60, top, w - 10, top + lh - 8], outline=(48, 52, 60))
        d.text((4, top + 2), name.split(" ")[0], fill=(170, 170, 170), font=f10)
        if fn is not None:
            vals = [fn(r) for r in rows]
        else:
            vals = []
            for r in rows:
                fbh = 0.08 if math.isnan(r.get("fbh", float("nan"))) else r["fbh"]
                vals.append(min(r["lfy"] - fbh, r["lty"] - 0.02) - r["lg"] if not math.isnan(r["lg"]) else 0)
            vals2 = [min(r["rfy"] - (0.08 if math.isnan(r.get("fbh", float("nan"))) else r["fbh"]), r["rty"] - 0.02) - r["rg"] if not math.isnan(r["rg"]) else 0 for r in rows]
        allv = vals + (vals2 if fn is None else [])
        lo, hi = min(allv + [0]), max(allv + [0.01])
        if hi - lo < 1e-3:
            hi = lo + 1
        def Y(v):
            return top + lh - 10 - (lh - 14) * (v - lo) / (hi - lo)
        d.line([(60, Y(0)), (w - 10, Y(0))], fill=(60, 64, 74))
        d.text((w - 60, top + 2), f"{hi:.2f}", fill=(120, 120, 130), font=f10)
        d.text((w - 60, top + lh - 22), f"{lo:.2f}", fill=(120, 120, 130), font=f10)
        if fn is not None:
            d.line([(X(i), Y(v)) for i, v in enumerate(vals)], fill=col, width=2)
        else:
            d.line([(X(i), Y(v)) for i, v in enumerate(vals)], fill=(90, 170, 255), width=2)
            d.line([(X(i), Y(v)) for i, v in enumerate(vals2)], fill=(255, 110, 110), width=2)
            d.line([(60, Y(0.04)), (w - 10, Y(0.04))], fill=(90, 90, 60))
    # state timeline
    top = 6 + len(lanes) * lh
    for i, r in enumerate(rows):
        c = state_color(r["state"])
        d.rectangle([X(i), top, X(i + 1), top + 14], fill=c)
        if r["inTrans"] > 0.5 and r["next"]:
            d.rectangle([X(i), top + 16, X(i + 1), top + 22], fill=state_color(r["next"]))
    x = 62
    for s, c in STATE_COL.items():
        if s in set(r["state"] for r in rows) | set(r["next"] for r in rows):
            d.rectangle([x, top + 28, x + 10, top + 38], fill=c)
            d.text((x + 13, top + 26), s, fill=(200, 200, 200), font=f10)
            x += 20 + 7 * len(s)
    # jump presses + grounded
    for i, r in enumerate(rows):
        if r["jump"] > 0.5:
            d.line([(X(i), 6), (X(i), 12)], fill=(255, 255, 255))
        if r["grounded"] < 0.5:
            d.line([(X(i), h - 4), (X(i + 1), h - 4)], fill=(255, 160, 60), width=3)
    return im


def strip(scdir, rows, max_cols=14):
    ws = sorted(f for f in os.listdir(scdir) if f.startswith("w"))
    gs = sorted(f for f in os.listdir(scdir) if f.startswith("g"))
    if not ws:
        return None
    step = max(1, math.ceil(len(ws) / max_cols))
    sel = list(range(0, len(ws), step))
    w0 = Image.open(os.path.join(scdir, ws[0])); g0 = Image.open(os.path.join(scdir, gs[0])) if gs else None
    gw = 260; gh = int(g0.size[1] * gw / g0.size[0]) if g0 else 0
    cw = max(w0.size[0] // 2, gw)
    ww, wh = cw, int(w0.size[1] * cw / w0.size[0])
    W = len(sel) * cw; H = 18 + wh + gh + 4
    im = Image.new("RGB", (W, H), (14, 15, 19))
    d = ImageDraw.Draw(im)
    f11 = font(11)
    for c, i in enumerate(sel):
        fr = int(ws[i][1:4])
        im.paste(Image.open(os.path.join(scdir, ws[i])).resize((ww, wh)), (c * cw, 18))
        if gs and i < len(gs):
            im.paste(Image.open(os.path.join(scdir, gs[i])).resize((gw, gh)), (c * cw, 18 + wh + 4))
        r = rows[min(fr, len(rows) - 1)]
        d.text((c * cw + 3, 2), f"{fr / 30:.2f}s {r['state'][:12]}", fill=(255, 230, 120), font=f11)
        d.text((c * cw + 3, 20), f"vy {r['vy']:+.1f} v {r['speed']:.1f}", fill=(220, 220, 220), font=f11)
    return im


def gif(scdir, path):
    ws = sorted(f for f in os.listdir(scdir) if f.startswith("w"))
    gs = sorted(f for f in os.listdir(scdir) if f.startswith("g"))
    frames = []
    for i in range(len(ws)):
        a = Image.open(os.path.join(scdir, ws[i]))
        b = Image.open(os.path.join(scdir, gs[i])) if i < len(gs) else None
        h = a.size[1]
        bw = int(b.size[0] * h / b.size[1]) if b else 0
        im = Image.new("RGB", (a.size[0] + bw, h))
        im.paste(a, (0, 0))
        if b:
            im.paste(b.resize((bw, h)), (a.size[0], 0))
        im = im.resize((im.size[0] * 3 // 4, h * 3 // 4))
        frames.append(im.convert("P", palette=Image.ADAPTIVE, colors=128))
    if frames:
        frames[0].save(path, save_all=True, append_images=frames[1:], duration=67, loop=0, optimize=True)


def run(label, do_gif=True, only=None):
    src = os.path.join(TMP, "lab", label)
    out = os.path.join(OUT, label)
    os.makedirs(out, exist_ok=True)
    summary = {}
    for fn in sorted(os.listdir(src)):
        if not fn.endswith(".csv"):
            continue
        name = fn[:-4]
        if only and name not in only:
            continue
        rows = load(os.path.join(src, fn))
        if not rows:
            continue
        a = analyse(rows)
        summary[name] = a
        scdir = os.path.join(src, name)
        if os.path.isdir(scdir):
            s = strip(scdir, rows)
            if s:
                s.save(os.path.join(out, name + "_strip.png"))
            if do_gif:
                gif(scdir, os.path.join(out, name + ".gif"))
        plot(rows, 1000, 420).save(os.path.join(out, name + "_plot.png"))
    if only and os.path.exists(os.path.join(out, "summary.json")):
        # a partial re-capture (HH_FEEL_SCEN / --only) updates its scenarios and keeps the rest of the label's numbers
        old = json.load(open(os.path.join(out, "summary.json")))
        old.update(summary)
        summary = dict(sorted(old.items()))
    json.dump(summary, open(os.path.join(out, "summary.json"), "w"), indent=1)
    lines = []
    for k, v in summary.items():
        lines.append(k)
        for kk, vv in v.items():
            lines.append(f"   {kk:24s} {vv:.3f}" if isinstance(vv, float) else f"   {kk:24s} {vv}")
    open(os.path.join(out, "summary.txt"), "w").write("\n".join(lines) + "\n")
    return summary


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--label", action="append", default=[])
    ap.add_argument("--nogif", action="store_true")
    ap.add_argument("--only", default="")
    args = ap.parse_args()
    labels = args.label or ["after"]
    only = set(x for x in args.only.split(",") if x)
    res = {lb: run(lb, not args.nogif, only) for lb in labels}
    if len(labels) == 2:
        a, b = labels
        keys = ["air_time", "apex", "air_distance", "press_to_takeoff", "air_hand_over_shoulder_cm", "land_kind", "speed_0.3s_after_land", "stop_time", "stop_distance",
                "slide_mean_cms", "slide_p90_cms", "slide_pct_over12", "foot_float_cm", "max_lean_roll", "min_dip_cm", "fov_max"]
        lines = [f"{'scenario':20s} {'metric':24s} {a:>10s} {b:>10s}"]
        for sc in sorted(set(res[a]) | set(res[b])):
            for k in keys:
                va, vb = res[a].get(sc, {}).get(k), res[b].get(sc, {}).get(k)
                if va is None and vb is None:
                    continue
                fa = f"{va:10.3f}" if isinstance(va, (int, float)) else f"{'-':>10s}"
                fb = f"{vb:10.3f}" if isinstance(vb, (int, float)) else f"{'-':>10s}"
                lines.append(f"{sc:20s} {k:24s} {fa} {fb}")
            for k in ("air_states", "states"):
                for lb in (a, b):
                    v = res[lb].get(sc, {}).get(k)
                    if v:
                        lines.append(f"{sc:20s} {k + ' ' + lb:24s} {v}")
        txt = "\n".join(lines)
        open(os.path.join(OUT, "compare.txt"), "w").write(txt + "\n")
        print(txt)
    else:
        print(open(os.path.join(OUT, labels[0], "summary.txt")).read())


if __name__ == "__main__":
    main()
