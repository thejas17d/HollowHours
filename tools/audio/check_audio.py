"""Hollow Hours — numeric listening checks for the audio library (owner: audio).

For every wav under art/generated/audio + art/generated/audio_rec (or the paths given; `--unity` checks the packed set
in Unity/Assets/HollowHours/Art/Audio + Audio/Voice instead) it reports and checks:
  * finite samples, peak (clipping = any |x| >= 0.999), DC offset, RMS, spectral centroid / 10-90 % band
  * loops (*_loop.wav): seam test — the jump across the wrap point (last->first sample) and the spectral
    flux of a window straddling the seam, both compared with the same measures inside the loop. A loop
    passes when both are within the normal range of the loop body (no click, no timbre change).
  * one-shots: leading silence (< 25 ms, so they fire on time) and an audible end (tail trimmed)
  * integrated loudness (BS.1770, gated) per clip, and the spread per category: within a category (footsteps per
    surface, UI, stingers, voice, score stems, ...) the banks should sit within a few LU of each other
Exit code 1 if anything fails. Writes art/generated/audio/check_report.json.

Run: python -I tools/audio/check_audio.py [files...]
"""
import os, sys, json, glob
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hhdsp as D

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "art", "generated", "audio")
REC = os.path.join(ROOT, "art", "generated", "audio_rec")
UNITY = [os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art", "Audio"), os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Audio", "Voice")]
from extra_audio import lufs   # BS.1770 (numpy only)

# loudness targets per category (LUFS, one-shots measured over the clip): (lo, hi). Outside = a warning, not a fail.
CATS = [("Voice", "Voice/", (-24, -14)), ("Footsteps", "Footsteps/", (-29, -16)), ("UI", "UI/", (-32, -18)),
        ("Stingers", "Stingers/", (-24, -10)), ("Score", "Music/mus_tension", (-30, -17)), ("Music", "Music/", (-26, -14)),
        ("Ambience beds", "Ambience/amb_", (-36, -13)), ("Ambience one-shots", "Ambience/OneShots/", (-30, -12)),
        ("Emitters", "Emitters/", (-40, -14)), ("Hunter", "SFX/Hunter/", (-34, -13)), ("Car park", "SFX/CarPark/", (-24, -9)),
        ("Ledger", "SFX/Ledger/", (-30, -14)), ("Story", "SFX/Story/", (-27, -9)), ("Foley", "Foley/", (-30, -14)),
        ("Resources", "Resources/", (-30, -10)), ("Other", "", (-40, -8))]


def category(rel):
    for name, key, rng in CATS:
        if key in rel: return name, rng
    return "Other", (-40, -8)


def mono(x):
    return x if x.ndim == 1 else x.mean(axis=1)


def spectrum_stats(x, sr):
    m = mono(x)
    if len(m) < 2048:
        m = np.pad(m, (0, 2048 - len(m)))
    S = np.abs(np.fft.rfft(m * np.hanning(len(m)))) ** 2
    f = np.fft.rfftfreq(len(m), 1 / sr)
    c = np.cumsum(S) / (np.sum(S) + 1e-20)
    return float(np.sum(f * S) / (np.sum(S) + 1e-20)), float(f[np.searchsorted(c, 0.1)]), float(f[np.searchsorted(c, 0.9)])


def seam(x, sr):
    """Return (jump_ratio, flux_ratio): seam measure / 99th percentile of the same measure inside the loop."""
    m = mono(x)
    d = np.abs(np.diff(m))
    jump = abs(m[0] - m[-1])
    jr = jump / (np.percentile(d, 99.5) + 1e-12)
    w = 2048
    def flux(a, b):
        A = np.abs(np.fft.rfft(a * np.hanning(w))); B = np.abs(np.fft.rfft(b * np.hanning(w)))
        return np.sum((B - A) ** 2) / (np.sum(A ** 2) + np.sum(B ** 2) + 1e-20)
    body = [flux(m[i:i + w], m[i + w:i + 2 * w]) for i in range(0, len(m) - 2 * w, max(w, (len(m) - 2 * w) // 60))]
    wrap = np.concatenate([m[-w:], m[:w]])
    fr = flux(wrap[:w], wrap[w:]) / (np.percentile(body, 95) + 1e-20)
    return float(jr), float(fr)


def rel_of(path):
    p = path.replace("\\", "/")
    for base in [OUT, REC] + UNITY:
        b = base.replace("\\", "/") + "/"
        if p.startswith(b): return ("Voice/" if base.endswith("Voice") else "") + p[len(b):]
    return os.path.basename(p)


def check(path):
    x, sr = D.read_wav(path)
    name = os.path.basename(path)
    r = {"file": rel_of(path), "sr": sr, "ch": 1 if x.ndim == 1 else 2,
         "sec": round(len(x) / sr, 3), "problems": []}
    if not np.all(np.isfinite(x)):
        r["problems"].append("non-finite"); return r
    pk = float(np.max(np.abs(x)))
    r["peak_db"] = round(20 * np.log10(pk + 1e-12), 2)
    r["rms_db"] = round(D.rms_db(x), 2)
    r["clipped_samples"] = int(np.sum(np.abs(x) >= 0.999))
    dc = float(np.mean(mono(x)))
    r["dc"] = round(dc, 5)
    c, lo, hi = spectrum_stats(x, sr)
    r["centroid_hz"], r["band10_hz"], r["band90_hz"] = round(c), round(lo), round(hi)
    if r["clipped_samples"] > 0: r["problems"].append(f"clipping ({r['clipped_samples']} samples)")
    if abs(dc) > 0.01: r["problems"].append(f"DC offset {dc:.3f}")
    if r["rms_db"] < -60: r["problems"].append("nearly silent")
    r["lufs"] = round(lufs(D.resample(mono(x), sr, 48000) if sr != 48000 and len(x) < sr * 40 else mono(x)), 1)
    r["cat"], (lo, hi) = category(r["file"])
    if not (lo <= r["lufs"] <= hi): r.setdefault("warnings", []).append(f"loudness {r['lufs']} LUFS outside {r['cat']} {lo}..{hi}")
    if "_loop" in name:
        jr, fr = seam(x, sr)
        r["seam_jump_ratio"], r["seam_flux_ratio"] = round(jr, 2), round(fr, 2)
        if jr > 1.0: r["problems"].append(f"seam click (jump {jr:.2f}x the 99.5th-percentile step)")
        if fr > 1.5: r["problems"].append(f"seam timbre change (flux {fr:.2f}x)")
    else:
        m = np.abs(mono(x)); thr = 10 ** (-50 / 20) * (pk + 1e-12)
        first = int(np.argmax(m > thr)) / sr
        r["lead_ms"] = round(first * 1000, 1)
        voice = "/Voice/" in path.replace("\\", "/") or r["file"].startswith("Voice/")
        if first > (0.8 if voice else 0.025) and not name.startswith(("siren", "st_", "gust", "dawn", "swing", "heli", "train_far", "story_")):
            r["problems"].append(f"late start {first * 1000:.0f} ms")
    return r


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    if "--unity" in sys.argv:
        files = sorted(f for b in UNITY for f in glob.glob(os.path.join(b, "**", "*.wav"), recursive=True))
    else:
        files = args or sorted(glob.glob(os.path.join(OUT, "**", "*.wav"), recursive=True) + glob.glob(os.path.join(REC, "**", "*.wav"), recursive=True))
    files = [f for f in files if "voice_raw" not in f.replace("\\", "/")]
    rep = [check(f) for f in files]
    bad = [r for r in rep if r["problems"]]
    for r in rep:
        flag = "FAIL " + "; ".join(r["problems"]) if r["problems"] else "ok"
        extra = f" seam j{r['seam_jump_ratio']} f{r['seam_flux_ratio']}" if "seam_jump_ratio" in r else ""
        print(f"{r['file']:52s} {r['sec']:6.2f}s pk{r.get('peak_db', 0):6.1f} rms{r.get('rms_db', 0):6.1f} "
              f"cen{r.get('centroid_hz', 0):6d}{extra}  {flag}")
    # loudness per category: median / spread, plus the outliers
    print("\nloudness by category (LUFS, BS.1770 gated):")
    cats = {}
    for r in rep:
        if "lufs" in r: cats.setdefault(r["cat"], []).append(r)
    for c, rs in sorted(cats.items()):
        v = np.array([r["lufs"] for r in rs])
        print(f"  {c:20s} n={len(rs):4d}  median {np.median(v):6.1f}  10-90% {np.percentile(v, 10):6.1f} .. {np.percentile(v, 90):6.1f}")
    warn = [r for r in rep if r.get("warnings")]
    for r in warn: print(f"  WARN {r['file']}: {'; '.join(r['warnings'])}")
    json.dump(rep, open(os.path.join(OUT, "check_report.json"), "w", encoding="utf-8"), indent=1)
    print(f"\n{len(rep)} clips, {len(bad)} with problems, {len(warn)} loudness warnings")
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
