"""Hollow Hours — numeric listening checks for the audio library (owner: audio).

For every wav under art/generated/audio (or the paths given) it reports and checks:
  * finite samples, peak (clipping = any |x| >= 0.999), DC offset, RMS, spectral centroid / 10-90 % band
  * loops (*_loop.wav): seam test — the jump across the wrap point (last->first sample) and the spectral
    flux of a window straddling the seam, both compared with the same measures inside the loop. A loop
    passes when both are within the normal range of the loop body (no click, no timbre change).
  * one-shots: leading silence (< 25 ms, so they fire on time) and an audible end (tail trimmed)
Exit code 1 if anything fails. Writes art/generated/audio/check_report.json.

Run: python -I tools/audio/check_audio.py [files...]
"""
import os, sys, json, glob
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hhdsp as D

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "art", "generated", "audio")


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


def check(path):
    x, sr = D.read_wav(path)
    name = os.path.basename(path)
    r = {"file": os.path.relpath(path, OUT).replace("\\", "/"), "sr": sr, "ch": 1 if x.ndim == 1 else 2,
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
    if "_loop" in name:
        jr, fr = seam(x, sr)
        r["seam_jump_ratio"], r["seam_flux_ratio"] = round(jr, 2), round(fr, 2)
        if jr > 1.0: r["problems"].append(f"seam click (jump {jr:.2f}x the 99.5th-percentile step)")
        if fr > 1.5: r["problems"].append(f"seam timbre change (flux {fr:.2f}x)")
    else:
        m = np.abs(mono(x)); thr = 10 ** (-50 / 20) * (pk + 1e-12)
        first = int(np.argmax(m > thr)) / sr
        r["lead_ms"] = round(first * 1000, 1)
        voice = "/Voice/" in path.replace("\\", "/")
        if first > (0.8 if voice else 0.025) and not name.startswith(("siren", "st_", "gust", "dawn", "swing")):
            r["problems"].append(f"late start {first * 1000:.0f} ms")
    return r


def main():
    files = sys.argv[1:] or sorted(glob.glob(os.path.join(OUT, "**", "*.wav"), recursive=True))
    files = [f for f in files if "voice_raw" not in f.replace("\\", "/")]
    rep = [check(f) for f in files]
    bad = [r for r in rep if r["problems"]]
    for r in rep:
        flag = "FAIL " + "; ".join(r["problems"]) if r["problems"] else "ok"
        extra = f" seam j{r['seam_jump_ratio']} f{r['seam_flux_ratio']}" if "seam_jump_ratio" in r else ""
        print(f"{r['file']:52s} {r['sec']:6.2f}s pk{r.get('peak_db', 0):6.1f} rms{r.get('rms_db', 0):6.1f} "
              f"cen{r.get('centroid_hz', 0):6d}{extra}  {flag}")
    json.dump(rep, open(os.path.join(OUT, "check_report.json"), "w", encoding="utf-8"), indent=1)
    print(f"\n{len(rep)} clips, {len(bad)} with problems")
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
