"""Hollow Hours — wave-3 audio content (owner: audio): recorded layers + new synthesis.

Part 1 — licence-clean field recordings (CC0, OpenGameArt; fetched by tools/audio/fetch_audio.py into
art/generated/audio_dl, credited in docs/CREDITS.md) cut, cleaned, looped and layered with synthesis:
  rain beds (open / covered / far), wind bed + gusts, city bed (synth hum + distant traffic), crows, footsteps on
  8 surfaces (recorded heel/toe transients + synthetic wetness / splash / resonance layers), cloth, body falls,
  heavy landings, the hunter (boots, gear, breathing behind the visor, pry-bar, swing, impact), car-park drips and
  glass, Ledger room cues, a far helicopter.
Part 2 — synthesis: the adaptive tension score (4 sample-locked stems), the opening music, fictional car alarms,
  breaker, helmet-torch whine, far trains, new UI sounds and story stingers.

Everything goes to art/generated/audio_rec/<Folder>/<name>.wav; synth_audio.pack() copies it over the synthetic
library (recorded/extra files win) into Unity/Assets/HollowHours/Art/Audio (git-ignored).

Run:  <python with numpy + soundfile> -I tools/audio/extra_audio.py [groups...]   (~2-3 min, < 800 MB RAM)
      e.g. C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/audio/venv_dsp/Scripts/python -I tools/audio/extra_audio.py
Groups: beds steps crows hunter foley carpark ledger distant ui stingers score
"""
import os, sys, glob, json, time
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hhdsp as D
from hhdsp import SR, Rng, n_of, t_axis, band, peak, tilt

try:
    import soundfile as sf
except ImportError:  # the recorded groups need it; synthesis-only groups still run
    sf = None

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
DL = os.path.join(ROOT, "art", "generated", "audio_dl")
REC = os.path.join(ROOT, "art", "generated", "audio_rec")
SYN = os.path.join(ROOT, "art", "generated", "audio")
MANIFEST = []


# ===================================================================== io helpers
def save(folder, name, x, loop=False, note="", trim=True):
    x = np.asarray(x, dtype=np.float64)
    if not loop and trim:
        x = trim_tail(x)
    if not loop:
        x = trim_head(x)
    if np.max(np.abs(x)) >= 0.999:
        x = D.soft_limit(x, -0.5)
    p = os.path.join(REC, folder, name + ".wav")
    D.write_wav(p, x)
    MANIFEST.append({"file": f"{folder}/{name}.wav", "loop": loop, "channels": 1 if x.ndim == 1 else 2,
                     "seconds": round(len(x) / SR, 3), "peak_db": round(D.peak_db(x), 2), "rms_db": round(D.rms_db(x), 2),
                     "lufs": round(lufs(x), 1), "note": note})
    print(f"  {folder + '/' + name:50s} {len(x) / SR:6.2f}s {'st' if x.ndim == 2 else 'mo'} pk {D.peak_db(x):6.1f} lufs {lufs(x):6.1f}")


def trim_tail(x, floor_db=-66.0):
    a = np.abs(x) if x.ndim == 1 else np.max(np.abs(x), axis=1)
    above = np.nonzero(a > 10 ** (floor_db / 20))[0]
    if len(above):
        x = x[:min(len(x), above[-1] + n_of(0.015))]
    return D.fade(x, 0.0, 0.015)


def trim_head(x, rel_db=-45.0, keep_ms=3.0):
    """One-shots must fire on time: drop leading silence (keep 3 ms before the first sample above peak-45 dB)."""
    a = np.abs(x) if x.ndim == 1 else np.max(np.abs(x), axis=1)
    thr = np.max(a) * 10 ** (rel_db / 20)
    i = int(np.argmax(a > thr))
    i = max(0, i - n_of(keep_ms / 1000))
    return D.fade(x[i:], 0.001, 0.0) if i > 0 else x


def resample(x, sr_from, sr_to=SR):
    if sr_from == sr_to:
        return x
    if x.ndim == 2:
        return np.stack([D.resample(x[:, c], sr_from, sr_to) for c in range(x.shape[1])], axis=1)
    return D.resample(x, sr_from, sr_to)


def load(rel, mono=True, start=0.0, dur=None):
    """Decode part of a downloaded file -> float64 at 44.1 kHz (mono or (n,2))."""
    if sf is None:
        raise RuntimeError("soundfile is needed for recorded groups (see the docstring)")
    p = os.path.join(DL, rel)
    info = sf.info(p)
    s0 = int(start * info.samplerate)
    s1 = None if dur is None else s0 + int(dur * info.samplerate)
    x, sr = sf.read(p, start=s0, stop=s1, dtype="float64", always_2d=True)
    x = x - x.mean(axis=0, keepdims=True)
    x = x.mean(axis=1) if mono else (x if x.shape[1] == 2 else np.repeat(x[:, :1], 2, axis=1))
    return resample(x, sr)


def files(pattern):
    return sorted(glob.glob(os.path.join(DL, pattern)))


def rel(p):
    return os.path.relpath(p, DL)


def nz(x):
    return x / (np.max(np.abs(x)) + 1e-12)


def pitch(x, factor):
    """Varispeed (resample): factor < 1 = lower and longer (a bigger body, a slower breath)."""
    n = int(round(len(x) / factor))
    if x.ndim == 2:
        return np.stack([D.resample(x[:, c], len(x), n) * 1.0 for c in range(2)], axis=1)
    return D.resample(x, len(x), n)


def F(x, shape):
    """Zero-phase spectral filter for mono or stereo one-shots."""
    if x.ndim == 2:
        return np.stack([D.filt(x[:, c], shape) for c in range(x.shape[1])], axis=1)
    return D.filt(x, shape)


def Fc(x, shape):
    if x.ndim == 2:
        return np.stack([D.filt_circ(x[:, c], shape) for c in range(x.shape[1])], axis=1)
    return D.filt_circ(x, shape)


def at(n, x, i):
    """Place x into a zero signal of length n at sample i (mono or stereo)."""
    y = np.zeros((n,) + x.shape[1:])
    if i >= n:
        return y
    m = min(len(x), n - i)
    y[i:i + m] = x[:m]
    return y


def env_follow(x, ms=10):
    """Moving-average amplitude envelope (O(n) via a cumulative sum)."""
    a = np.abs(x if x.ndim == 1 else x.mean(axis=1))
    k = max(1, n_of(ms / 1000))
    c = np.concatenate([[0.0], np.cumsum(a)])
    h = k // 2
    i0 = np.clip(np.arange(len(a)) - h, 0, len(a)); i1 = np.clip(np.arange(len(a)) - h + k, 0, len(a))
    return (c[i1] - c[i0]) / k


def onsets(x, min_gap=0.25, rel_db=-24):
    e = env_follow(x, 5)
    thr = np.max(e) * 10 ** (rel_db / 20)
    out, last = [], -10 ** 9
    for i in np.nonzero((e[1:] > thr) & (e[:-1] <= thr))[0]:
        if i - last >= n_of(min_gap):
            out.append(int(i)); last = i
    return out


def loop_xfade(x, fade_s):
    """Seamless loop from a segment 'fade_s' longer than the loop: equal-power tail→head cross-fade (noise-like
    material is uncorrelated across the seam, so sin/cos weights keep the level constant)."""
    f = n_of(fade_s); n = len(x) - f
    y = x[:n].copy()
    w = np.sin(np.linspace(0, np.pi / 2, f))
    if x.ndim == 2:
        w = w[:, None]
    y[:f] = x[:f] * w + x[n:n + f] * np.sqrt(np.clip(1 - w ** 2, 0, 1))
    return y


# ===================================================================== loudness (ITU-R BS.1770 style)
def _kweight(f):
    hp = 1 / np.sqrt(1 + (38.0 / np.maximum(f, 1e-3)) ** 4)                 # RLB high-pass (2nd order)
    shelf = 1 + (10 ** (4.0 / 20) - 1) / (1 + (1681.0 / np.maximum(f, 1e-3)) ** 2)  # +4 dB shelf above ~1.7 kHz
    return hp * shelf


def lufs(x):
    """Integrated loudness, BS.1770 gating (400 ms blocks, 75 % overlap, -70 LUFS absolute, -10 LU relative).
    Clips shorter than one block are measured as a single block (a one-shot's loudness)."""
    x = np.asarray(x, dtype=np.float64)
    chans = [x] if x.ndim == 1 else [x[:, c] for c in range(x.shape[1])]
    kw = [D.filt(c, _kweight) for c in chans]
    n = len(kw[0]); blk = n_of(0.4); hop = n_of(0.1)
    if n <= blk:
        z = sum(np.mean(c ** 2) for c in kw)
        return -0.691 + 10 * np.log10(z + 1e-12)
    zs = []
    for i in range(0, n - blk + 1, hop):
        zs.append(sum(np.mean(c[i:i + blk] ** 2) for c in kw))
    zs = np.array(zs); l = -0.691 + 10 * np.log10(zs + 1e-12)
    g = zs[l > -70]
    if len(g) == 0:
        return -70.0
    rel = -0.691 + 10 * np.log10(np.mean(g) + 1e-12) - 10
    g2 = zs[(l > -70) & (l > rel)]
    return float(-0.691 + 10 * np.log10(np.mean(g2) + 1e-12))


def to_lufs(x, target, ceiling=-1.0):
    x = x * 10 ** ((target - lufs(x)) / 20)
    return D.soft_limit(x, ceiling) if np.max(np.abs(x)) > 10 ** (ceiling / 20) else x


def bank_lufs(clips, target, ceiling=-1.0):
    """Normalise a bank's variations to one loudness (so no variation jumps out), keep their peaks under 'ceiling'."""
    return [to_lufs(c, target, ceiling) for c in clips]


# ===================================================================== 1. beds
def steadiest(rel_path, seg_s, block_s=1.0, skip_s=5.0):
    """Start time of the steadiest 'seg_s' window of a long recording (min spread of block loudness, no spikes)."""
    p = os.path.join(DL, rel_path)
    info = sf.info(p); sr = info.samplerate; bs = int(block_s * sr)
    lv = []
    for b in sf.blocks(p, blocksize=bs, dtype="float32", always_2d=True):
        m = b.mean(axis=1)
        lv.append(20 * np.log10(np.sqrt(np.mean(m ** 2)) + 1e-9) if len(m) == bs else -200)
    lv = np.array(lv); k = int(seg_s / block_s) + 1
    best, best_t = 1e9, skip_s
    for i in range(int(skip_s / block_s), len(lv) - k - int(skip_s / block_s)):
        w = lv[i:i + k]
        if np.min(w) < -90:
            continue
        score = np.std(w) + 0.5 * max(0, np.max(w) - np.median(w) - 2.0)
        if score < best:
            best, best_t = score, i * block_s
    return best_t, best


def gen_beds():
    print("beds (recorded rain / wind / traffic)")
    # --- open rain: a real downpour (GoPro raw), steady 30 s, seamless; a touch of synthetic near-drop detail on top
    t0, sc = steadiest("rain_gopro/amb_rain2.ogg", 33.0)
    print(f"   rain_gopro steadiest window at {t0:.0f}s (spread {sc:.2f} dB)")
    x = load("rain_gopro/amb_rain2.ogg", mono=False, start=t0, dur=32.5)
    x = F(x, lambda f: band(f, 90, 15000, 1.5) * peak(f, 250, 0.8, -3))   # GoPro handling rumble out
    rain = loop_xfade(x, 2.5)
    near = None
    syn_open = os.path.join(SYN, "Ambience", "amb_rain_open_loop.wav")
    if os.path.exists(syn_open):
        s, _ = D.read_wav(syn_open)
        # the synth loop (24 s, seamless) is tiled past our length and cross-faded into a loop of our length
        reps = int(np.ceil((len(rain) + n_of(0.5)) / len(s))) + 1
        near = np.concatenate([s] * reps)[:len(rain) + n_of(0.5)]
        near = loop_xfade(F(near, lambda f: band(f, 2500, None, 1.5)), 0.5)  # only the bright near droplets
    open_ = D.level(rain, rms=-21) + (D.level(near, rms=-33) if near is not None else 0)
    save("Ambience", "amb_rain_open_loop", D.level(open_, rms=-20), True, "recorded downpour (CC0 kresiek) + synthetic near drops")

    # --- far rain: the same downpour far away: air low-pass, narrower, softer
    far = Fc(rain, lambda f: band(f, 80, 2200, 1.3) * tilt(f, -0.15))
    m = far.mean(axis=1); s = (far[:, 0] - far[:, 1]) / 2
    far = D.ms(m, s, 0.5)
    save("Ambience", "amb_rain_far_loop", D.level(far, rms=-24), True, "recorded rain, distant")

    # --- covered: rain on a window heard from inside (ylmir) blended with the downpour through a wall
    seg = load("rain_window/x/3.ogg", mono=False, start=4.0, dur=32.5)
    win = loop_xfade(F(seg, lambda f: band(f, 70, 9000, 1.3)), 2.5)
    win = win[:len(rain)] if len(win) >= len(rain) else np.concatenate([win, win])[:len(rain)]
    wall = Fc(rain, lambda f: band(f, 60, 900, 1.6) * peak(f, 180, 1.0, 3))
    cov = D.level(win, rms=-25) + D.level(wall, rms=-27)
    save("Ambience", "amb_rain_covered_loop", D.level(cov, rms=-23), True, "rain on a window from inside (CC0 ylmir) + downpour through the wall")

    # --- wind: the calmest minute of Storm Arwen (tsorthan-grove), low-passed into a cold night wind
    t0, sc = steadiest("storm_wind/storm_arwen_2022.flac", 31.0, skip_s=3.0)
    print(f"   storm_arwen steadiest window at {t0:.0f}s")
    wd = load("storm_wind/storm_arwen_2022.flac", mono=False, start=t0, dur=31.5)
    wd = loop_xfade(F(wd, lambda f: band(f, 60, 3500, 1.4) * tilt(f, -0.25)), 3.0)
    save("Ambience", "amb_wind_loop", D.level(wd, rms=-24), True, "recorded storm wind, calm stretch, softened (CC0 tsorthan-grove)")

    # --- gusts: the loudest swells of the storm, faded in/out
    info = sf.info(os.path.join(DL, "storm_wind/storm_arwen_2022.flac"))
    full = load("storm_wind/storm_arwen_2022.flac", mono=True, start=0, dur=min(170.0, info.duration))
    e = env_follow(full, 400)
    picks = []
    order = np.argsort(e[::SR // 4])[::-1] * (SR // 4)
    for i in order:
        if all(abs(i - j) > n_of(8) for j in picks) and n_of(3) < i < len(full) - n_of(4):
            picks.append(int(i))
        if len(picks) >= 4:
            break
    for k, i in enumerate(sorted(picks)):
        g = full[i - n_of(2.6):i + n_of(2.4)]
        g = F(g, lambda f: band(f, 70, 5000, 1.3))
        g = g * np.sin(np.linspace(0, np.pi, len(g))) ** 1.5
        save("Ambience/OneShots", f"gust_{k:02d}", D.level(g, peak=-3), note="recorded storm gust")

    # --- city: synthetic hum + mains + far traffic (ignasd, low-passed far away, wide)
    syn_city = os.path.join(SYN, "Ambience", "amb_city_hum_loop.wav")
    tr = load("traffic/gatve_Varniu_2.ogg", mono=True, start=8.0, dur=31.0)
    tr = loop_xfade(D.filt(tr, lambda f: band(f, 45, 700, 1.4) * tilt(f, -0.3)), 1.0)
    tr2 = np.roll(tr, n_of(11.0))
    traffic = D.ms((tr + tr2) / 2, (tr - tr2) / 2, 0.9)
    if os.path.exists(syn_city):
        c, _ = D.read_wav(syn_city)
        reps = int(np.ceil(len(traffic) / len(c)))
        c = loop_xfade(np.concatenate([c] * (reps + 1))[:len(traffic) + n_of(0.5)], 0.5)
        city = D.level(c, rms=-28) + D.level(traffic, rms=-31)
    else:
        city = traffic
    save("Ambience", "amb_city_hum_loop", D.level(city, rms=-27), True, "synthetic city hum + far traffic (CC0 ignasd)")


# ===================================================================== 2. footsteps
SURF_PEAK = {"asphalt": -3, "puddle": -2, "concrete": -3.5, "metal": -2.5, "train": -4, "wood": -3.5, "tatami": -8, "carpet": -8}


def step_pool():
    """Recorded shoe steps: a heel/toe transient (≤ 0.26 s) each, peak-normalised, mono."""
    pool = {"hard": [], "wood": []}
    for p in files("steps_subway/*.ogg") + files("steps_stone/x/*Stone*.flac") + files("steps_kdd/x/stone01.ogg"):
        x = load(rel(p))
        o = onsets(x, 0.2)
        i = max(0, (o[0] if o else 0) - n_of(0.003))
        pool["hard"].append(nz(D.fade(x[i:i + n_of(0.26)], 0.0005, 0.06)))
    wood = load("steps_wood/steps_in_wood_floor.wav")
    for i in onsets(wood, 0.28, -20):
        seg = wood[max(0, i - n_of(0.003)):i + n_of(0.28)]
        if len(seg) > n_of(0.12):
            pool["wood"].append(nz(D.fade(seg, 0.0005, 0.06)))
    for p in files("steps_kdd/x/wood0*.ogg"):
        x = load(rel(p)); o = onsets(x, 0.2); i = max(0, (o[0] if o else 0) - n_of(0.003))
        pool["wood"].append(nz(D.fade(x[i:i + n_of(0.26)], 0.0005, 0.06)))
    splash = []
    for p in files("splash_short/x/*.flac") + files("splashes/x/splash_*.ogg"):
        x = load(rel(p)); o = onsets(x, 0.2); i = max(0, (o[0] if o else 0) - n_of(0.002))
        splash.append(nz(x[i:i + n_of(0.45)]))
    gear = {k: [nz(load(rel(p))) for p in files(f"steps_gear/x/step_{k}*.ogg")] for k in ("cloth", "lth", "metal")}
    print(f"   step pool: {len(pool['hard'])} hard-sole, {len(pool['wood'])} wood, {len(splash)} splashes, gear {[len(v) for v in gear.values()]}")
    return pool, splash, gear


def bubbles(n, rr, k, spread, fmin, fmax, dmin, dmax, start=0):
    b = np.zeros(n)
    for _ in range(k):
        j = start + n_of(rr.uniform(0.004, spread))
        if j < n - 10:
            b[j:] += rr.uniform(0.2, 1) * D.bubble(n - j, rr.uniform(fmin, fmax), rr.uniform(dmin, dmax), rr.uniform(0.4, 1.2), rr, 0.2)
    return b


def make_step(surface, hard, rr, pool, splash, gear, heavy=False):
    base = pool["wood"] if surface in ("wood",) and pool["wood"] else pool["hard"]
    s = base[rr.integers(0, len(base))].copy()
    if heavy:
        s = pitch(s, rr.uniform(0.8, 0.88))                   # bigger boots, heavier body
    s = s * (1 if rr.random() < 0.5 else -1)
    n = len(s) + n_of(0.35 if surface in ("puddle", "metal") else 0.15)
    x = at(n, s, 0)
    t = t_axis(n)
    soft_lp = (lambda f: band(f, None, 5200, 1.2)) if not hard else (lambda f: 1.0)
    thud = np.sin(2 * np.pi * rr.uniform(70, 100) * t) * np.exp(-t / rr.uniform(0.02, 0.035)) * (1.6 if heavy else 1)
    if surface == "concrete":
        y = F(x, lambda f: band(f, 90, 12000) * peak(f, 2400, 1, 2) * soft_lp(f)) + thud * 0.12
    elif surface == "asphalt":   # wet street: the step + a thin film of water squelch and a few drops
        film = D.filt(rr.standard_normal(n), lambda f: band(f, 1800, 11000)) * np.exp(-t / rr.uniform(0.04, 0.07)) * 0.10
        y = F(x, lambda f: band(f, 90, 10000) * peak(f, 1700, 1, 2) * soft_lp(f)) + film * (1.3 if hard else 0.8) \
            + bubbles(n, rr, rr.integers(2, 6), 0.08, 1600, 4200, 0.004, 0.012) * 0.10 + thud * 0.12
    elif surface == "puddle":
        sp = splash[rr.integers(0, len(splash))]
        sp = pitch(sp, rr.uniform(0.9, 1.2))
        y = F(x, lambda f: band(f, 120, 5000)) * 0.35 + at(n, sp, n_of(rr.uniform(0.0, 0.012))) * (0.8 if hard else 0.55) \
            + bubbles(n, rr, rr.integers(6, 16), 0.25, 400, 2600, 0.01, 0.05) * 0.12 + thud * 0.15
    elif surface == "metal":     # grating / stairs: the sole click excites a ringing plate + a loose-panel rattle
        g = gear["metal"][rr.integers(0, len(gear["metal"]))] if gear["metal"] else np.zeros(1)
        base_f = rr.uniform(300, 460)
        modes = [(base_f * m * rr.uniform(0.97, 1.03), rr.uniform(0.04, 0.14) / (1 + j * 0.15), rr.uniform(0.6, 1.0))
                 for j, m in enumerate([1, 2.45, 4.1, 6.2, 8.9, 12.6, 17.0])]
        ring = D.conv(D.filt(x, lambda f: band(f, 300, 9000)), D.modal(n_of(0.35), modes, rr))[:n]
        y = F(x, lambda f: band(f, 300, 12000) * soft_lp(f)) * 0.8 + nz(ring) * 0.45 + at(n, g, n_of(0.01)) * 0.25 + thud * 0.15
    elif surface == "train":     # lino over a steel floor: dull click + a low floor boom
        floor = D.conv(x, D.modal(n_of(0.14), [(rr.uniform(85, 110), 0.04, 1), (rr.uniform(150, 180), 0.03, 0.7), (rr.uniform(230, 260), 0.025, 0.5), (rr.uniform(390, 430), 0.02, 0.4)], rr))[:n]
        y = F(x, lambda f: band(f, 200, 7000) * peak(f, 1500, 1, 4) * soft_lp(f)) + nz(floor) * 0.25 + thud * 0.15
    elif surface == "wood":
        hollow = D.conv(x, D.modal(n_of(0.2), [(rr.uniform(120, 160), 0.07, 0.8), (rr.uniform(240, 290), 0.06, 0.8), (rr.uniform(410, 470), 0.05, 0.6)], rr))[:n]
        y = F(x, lambda f: band(f, 80, 9000) * soft_lp(f)) + nz(hollow) * 0.2
    elif surface == "tatami":    # in socks on rush matting: a soft thump + straw crunch, no shoe click
        e = np.exp(-t / rr.uniform(0.05, 0.09))
        crunch = D.filt(rr.standard_normal(n), lambda f: band(f, 1200, 8000)) * e * (0.4 + 0.6 * (D.slow_mod(n, 70, rr, False, False) > 0.5))
        y = F(x, lambda f: band(f, 60, 700, 1.5)) * 0.7 + crunch * 0.12 + thud * 0.3
    else:                        # carpet: muffled sole + pile rustle
        rustle = D.filt(rr.standard_normal(n), lambda f: band(f, 800, 6000, 1.2)) * np.exp(-t / 0.06) * 0.05
        y = F(x, lambda f: band(f, 60, 1100, 1.6)) * 0.8 + rustle + thud * 0.25
    y = F(y, lambda f: band(f, 45, None, 2))
    return D.fade(y, 0.0005, 0.04)


def gen_steps():
    print("footsteps (recorded transients + layers)")
    pool, splash, gear = step_pool()
    for si, s in enumerate(["asphalt", "puddle", "concrete", "metal", "train", "wood", "tatami", "carpet"]):
        for hard in (False, True):
            rr = Rng(3000 + si * 10 + hard)
            clips = [make_step(s, hard, rr, pool, splash, gear) for _ in range(8)]
            clips = bank_lufs(clips, -18.0)                          # equal loudness inside the bank
            top = max(np.max(np.abs(c)) for c in clips)
            gain = 10 ** ((SURF_PEAK[s] + (0 if hard else -3)) / 20) / top   # same peak plan as the synthetic library
            for i, c in enumerate(clips):
                save(f"Foley/Footsteps/{s}", f"fs_{s}_{'hard' if hard else 'soft'}_{i:02d}", c * gain)
    # cloth: recorded cloth/leather foley (haeldb) + a little synthetic swish, 8 variations
    src = gear["cloth"] + gear["lth"]
    for i in range(8):
        rr = Rng(3200 + i)
        a = src[i % len(src)]; b = src[(i * 3 + 1) % len(src)]
        x = at(len(a) + n_of(0.08), a, 0) + at(len(a) + n_of(0.08), b, n_of(rr.uniform(0.02, 0.07))) * 0.6
        x = pitch(x, rr.uniform(0.9, 1.1))
        save("Foley", f"cloth_{i:02d}", D.level(F(x, lambda f: band(f, 150, 9000)), peak=-6), note="recorded cloth/leather (CC0 haeldb)")
    # hunter boots: heavy sole on concrete / wet / puddle / metal + gear rattle layer + leather creaks
    for s in ("concrete", "asphalt", "puddle", "metal"):
        rr = Rng(3300 + ["concrete", "asphalt", "puddle", "metal"].index(s) * 7)
        clips = bank_lufs([make_step(s, True, rr, pool, splash, gear, heavy=True) for _ in range(6)], -16.0)
        top = max(np.max(np.abs(c)) for c in clips)
        for i, c in enumerate(clips):
            save("SFX/Hunter", f"hunter_step_{s}_{i:02d}", c * 10 ** (-2.0 / 20) / top)
    for i in range(6):
        rr = Rng(3400 + i)
        m1 = gear["metal"][i % len(gear["metal"])]; l1 = gear["lth"][(i + 1) % len(gear["lth"])]
        n = max(len(m1), len(l1)) + n_of(0.1)
        x = at(n, pitch(m1, rr.uniform(0.75, 0.9)), 0) * 0.7 + at(n, pitch(l1, 0.8), n_of(rr.uniform(0.01, 0.04)))
        save("SFX/Hunter", f"hunter_gear_{i:02d}", D.level(F(x, lambda f: band(f, 120, 9000)), peak=-6), note="recorded armour/leather (CC0 haeldb)")
    # creaks: wood squeaks (rubberduck) pitched down + band-limited = strained vest / pads
    sq = files("metal_wood/x/wood_squeak_*.ogg")
    for i in range(4):
        rr = Rng(3500 + i)
        x = load(rel(sq[i % len(sq)]))
        x = pitch(x, rr.uniform(0.55, 0.75))
        x = D.filt(x, lambda f: band(f, 250, 3500) * peak(f, 900, 1.5, 4))
        save("SFX/Hunter", f"hunter_creak_{i:02d}", D.level(D.fade(x, 0.005, 0.05), peak=-8), note="recorded wood squeak (CC0 rubberduck), pitched")


# ===================================================================== 3. crows
def gen_crows():
    print("crows (recorded)")
    caws = []
    x = load("crows/Crows.ogg")
    for i in onsets(x, 0.35, -18):
        seg = x[max(0, i - n_of(0.01)):i + n_of(0.9)]
        e = env_follow(seg, 20)
        end = np.nonzero(e > np.max(e) * 0.05)[0]
        seg = seg[:end[-1] + n_of(0.05)] if len(end) else seg
        if len(seg) > n_of(0.15):
            caws.append(D.fade(seg, 0.003, 0.05))
    cw = load("crow_caw/crow_caw.wav")
    caws.append(cw)
    print(f"   {len(caws)} caws")
    for k in range(5):
        rr = Rng(3600 + k)
        # a call series: 2-4 caws of one bird, deeper than the source (large-billed crow ハシブトガラス), far + street echo
        n_c = int(rr.integers(2, 5)); f = rr.uniform(0.78, 0.9)
        pick = caws[int(rr.integers(0, len(caws)))]
        parts = []
        for j in range(n_c):
            c = pitch(caws[int(rr.integers(0, len(caws)))] if rr.random() < 0.3 else pick, f * rr.uniform(0.97, 1.03))
            parts.append(c * rr.uniform(0.7, 1.0)); parts.append(np.zeros(n_of(rr.uniform(0.25, 0.55))))
        y = np.concatenate(parts)
        y = D.distance(F(y, lambda q: band(q, 250, 7000)), rr.uniform(25, 60))
        y = D.space(y, "street", 0.32, rr)
        save("Ambience/OneShots", f"crow_{k:02d}", D.level(D.fade(y, 0.003, 0.2), peak=-3), note="recorded crows (CC0 ignasd / zeroisnotnull), pitched, far")


# ===================================================================== 4. hunter (voice-ish, bar)
def visor(x, rr):
    """Breath behind a riot visor + balaclava: muffled, a hollow plastic resonance, a short reflection off the shield."""
    y = D.filt(x, lambda f: band(f, 180, 3800, 1.5) * peak(f, 1150, 2.5, 5) * peak(f, 2600, 3, 3) * peak(f, 5500, 1, -6))
    d = n_of(0.0026)
    y = y + 0.35 * np.concatenate([np.zeros(d), y[:-d]])
    return y


def gen_hunter():
    print("hunter")
    br = load("breath/breathing_tired.wav")
    br = D.filt(br, lambda f: band(f, 120, 9000))
    cyc = onsets(br, 0.35, -20)
    print(f"   breath onsets {[round(c / SR, 2) for c in cyc]}")
    # hard breathing: the recording's own panting, deeper (bigger man), looped seamlessly through the visor
    hard = pitch(br, 0.86)
    reps = np.concatenate([hard, hard[::1] * 0.95, hard])
    hard_loop = loop_xfade(visor(reps[:n_of(8.6)], Rng(1)), 0.6)
    save("Emitters", "hunter_breath_hard_loop", D.level(hard_loop, rms=-24), True, "recorded panting (CC0 mikeask), pitched, through a visor")
    # calm: the same breaths stretched to a slow rhythm (one breath every ~3.4 s), lower still
    slow = pitch(br, 0.7)
    seg_len = n_of(3.4)
    calm = np.zeros(seg_len * 3)
    for j in range(3):
        a = int(cyc[j % len(cyc)] / 0.7) if cyc else 0
        piece = D.fade(slow[max(0, a - n_of(0.05)):a + n_of(1.6)], 0.05, 0.4)
        calm[j * seg_len + n_of(0.1):j * seg_len + n_of(0.1) + len(piece)] += piece[:max(0, seg_len * 3 - j * seg_len - n_of(0.1))]
    calm_loop = visor(calm, Rng(2))          # silent at both ends: loops as is
    save("Emitters", "hunter_breath_calm_loop", D.level(calm_loop, rms=-30), True, "slow breathing behind the visor (recorded, stretched)")
    # exhale: one long breath out, lower
    for k in range(3):
        rr = Rng(3700 + k)
        a = cyc[k % len(cyc)] if cyc else 0
        piece = pitch(br[a:a + n_of(0.9)], rr.uniform(0.62, 0.72))
        save("SFX/Hunter", f"hunter_exhale_{k:02d}", D.level(D.fade(visor(piece, rr), 0.02, 0.3), peak=-6))
    # lock-on: torch switch click + sharp inhale + a tiny electrical whine rising
    for k in range(3):
        rr = Rng(3710 + k); n = n_of(1.1); t = t_axis(n)
        click = np.zeros(n); c = n_of(0.004)
        click[:c] = D.filt(rr.standard_normal(c), lambda f: band(f, 1500, 9000)) * np.hanning(c)
        click += at(n, D.modal(n_of(0.05), [(rr.uniform(2400, 3200), 0.01, 1), (rr.uniform(5200, 6400), 0.006, 0.5)], rr), 0) * 0.5
        a = cyc[(k + 1) % len(cyc)] if cyc else 0
        inh = visor(D.fade(pitch(br[a:a + n_of(0.45)], 1.05), 0.03, 0.12), rr)
        whine = np.sin(D.osc_phase(np.linspace(3800, 5200, n))) * np.clip(t / 0.4, 0, 1) * np.exp(-t / 0.5) * 0.04
        y = nz(click) * 0.8 + at(n, nz(inh), n_of(0.06)) * 0.6 + whine
        save("SFX/Hunter", f"hunter_lockon_{k:02d}", D.level(y, peak=-3))
    # bark: a muffled, wordless shout through the visor (formant-filtered glottal pulses) + breath
    for k in range(3):
        rr = Rng(3720 + k); L = rr.uniform(0.55, 0.75); n = n_of(L); t = t_axis(n)
        f0 = rr.uniform(105, 125) * (1 + 0.12 * np.sin(np.pi * np.clip(t / L, 0, 1))) * (1 - 0.15 * t / L)
        src = D.saw_bl(D.osc_phase(f0), 40, 1.0) + 0.15 * rr.standard_normal(n)
        env = np.clip(t / 0.04, 0, 1) * np.clip((L - t) / 0.15, 0, 1)
        fm = [(rr.uniform(600, 720), 6), (rr.uniform(1050, 1200), 8), (rr.uniform(2400, 2700), 10)]
        v = D.filt(src * env, lambda f: sum(np.exp(-0.5 * ((f - c) / (c / q)) ** 2) * g for (c, q), g in zip(fm, (1, 0.7, 0.35))) + 0.02)
        v = np.tanh(nz(v) * 2.2) * 0.5
        a = cyc[k % len(cyc)] if cyc else 0
        y = visor(v, rr) + at(n, visor(br[a:a + n_of(0.4)], rr), n_of(L * 0.6)) * 0.3
        save("SFX/Hunter", f"hunter_bark_{k:02d}", D.level(D.space(y, "carpark", 0.15, rr), peak=-3))
    # swing: heavy bar through the air (recorded swishes, slowed) + a low air push
    sw = [load(rel(p)) for p in files("swish/x/*.wav")]
    sw = sorted(sw, key=len)[-8:]
    for k in range(4):
        rr = Rng(3730 + k)
        a = pitch(sw[k % len(sw)], rr.uniform(0.5, 0.62))
        n = len(a) + n_of(0.1); t = t_axis(n)
        push = D.filt(rr.standard_normal(n), lambda f: band(f, 60, 400)) * np.sin(np.pi * np.clip(t / (len(a) / SR), 0, 1)) ** 2 * 0.4
        save("SFX/Hunter", f"hunter_swing_{k:02d}", D.level(at(n, a, 0) + push, peak=-3), note="recorded swishes (CC0 artisticdude), slowed")
        b = pitch(sw[(k + 3) % len(sw)], rr.uniform(0.75, 0.9))
        save("SFX/Hunter", f"hunter_swing_tail_{k:02d}", D.level(b, peak=-6))
    # hit: blunt bar on a body: recorded thuds + bar clink + low body thump
    hits = files("falls/x/bfh1_hit_*.ogg"); clinks = files("metal_hits/clink*.wav") + files("metal_hits/thud*.wav")
    for k in range(4):
        rr = Rng(3740 + k); n = n_of(0.7); t = t_axis(n)
        h = pitch(load(rel(hits[k % len(hits)])), rr.uniform(0.6, 0.75))
        c = load(rel(clinks[k % len(clinks)]))
        thump = np.sin(2 * np.pi * rr.uniform(55, 70) * t) * np.exp(-t / 0.09)
        y = at(n, nz(h), 0) * 0.9 + at(n, nz(c), n_of(0.004)) * 0.3 + thump * 0.6
        save("SFX/Hunter", f"hunter_hit_{k:02d}", D.level(F(y, lambda f: band(f, 40, 12000)), peak=-2), note="recorded hits (CC0 rubberduck, bmaczero)")
    # scrape: the bar dragged on concrete — synthetic stick-slip friction through steel-bar modes + a recorded tool clank
    tools = files("metal_wood/x/tools_*.ogg")
    for k in range(3):
        rr = Rng(3750 + k); L = rr.uniform(1.1, 1.6); n = n_of(L); t = t_axis(n)
        rate = 140 + 90 * D.slow_mod(n, 6, rr, False)
        ph = np.cumsum(rate / SR); slip = np.diff(np.floor(ph), prepend=0) > 0
        exc = slip * rr.uniform(0.3, 1.0, n) + 0.12 * rr.standard_normal(n)
        exc = D.filt(exc, lambda f: band(f, 600, 9000))
        modes = [(f0 * rr.uniform(0.98, 1.02), rr.uniform(0.02, 0.06), g) for f0, g in ((1040, 1), (2870, 0.7), (5600, 0.4), (9250, 0.2))]
        ring = D.conv(exc, D.modal(n_of(0.2), modes, rr))[:n]
        grit = D.filt(rr.standard_normal(n), lambda f: band(f, 1500, 8000)) * 0.15
        env = np.clip(t / 0.08, 0, 1) * np.clip((L - t) / 0.25, 0, 1) * (0.6 + 0.4 * D.slow_mod(n, 3, rr, False))
        y = (nz(ring) * 0.5 + grit) * env
        y = y + at(n, nz(load(rel(tools[k % len(tools)]))), 0) * 0.35
        save("SFX/Hunter", f"hunter_scrape_{k:02d}", D.level(D.space(y, "carpark", 0.2, rr), peak=-3))


# ===================================================================== 5. foley extras (feel owner hooks, body falls)
def gen_foley():
    print("foley extras")
    falls = files("falls/x/bfh1_falling_*.ogg") + files("falls/x/bfh1_hit_*.ogg")
    cloth = [load(rel(p)) for p in files("steps_gear/x/step_cloth*.ogg") + files("steps_gear/x/step_lth*.ogg")]
    for k in range(4):     # body falls: a dull body thump + cloth + a recorded impact under it
        rr = Rng(3800 + k); n = n_of(0.9); t = t_axis(n)
        f = rr.uniform(48, 62) * (1 - 0.3 * np.clip(t / 0.1, 0, 1))
        body = np.sin(D.osc_phase(f)) * np.exp(-t / 0.1)
        imp = pitch(load(rel(falls[(k * 3) % len(falls)])), rr.uniform(0.55, 0.7))
        y = body * 0.8 + at(n, nz(F(imp, lambda q: band(q, 60, 3000))), 0) * 0.5 \
            + at(n, nz(cloth[k % len(cloth)]), n_of(0.03)) * 0.35 + at(n, nz(cloth[(k + 2) % len(cloth)]), n_of(0.16)) * 0.25
        second = np.sin(D.osc_phase(f * 1.2)) * np.exp(-np.maximum(t - 0.18, 0) / 0.06) * (t > 0.18) * 0.35   # the arm / head after
        save("Foley", f"bodyfall_{k:02d}", D.level(y + second, peak=-2))
    syn_land = sorted(glob.glob(os.path.join(SYN, "Foley", "land_*.wav")))
    for k in range(4):     # heavy landing: knees + palm slap + gear
        rr = Rng(3820 + k); n = n_of(0.7); t = t_axis(n)
        f = rr.uniform(42, 55) * (1 - 0.35 * np.clip(t / 0.08, 0, 1))
        body = np.sin(D.osc_phase(f)) * np.exp(-t / 0.12)
        l = D.read_wav(syn_land[k % len(syn_land)])[0] if syn_land else np.zeros(1)
        slap = D.filt(rr.standard_normal(n_of(0.02)), lambda q: band(q, 800, 7000)) * np.hanning(n_of(0.02))
        y = body + at(n, nz(l), 0) * 0.5 + at(n, nz(cloth[(k + 1) % len(cloth)]), n_of(0.02)) * 0.4 + at(n, slap, n_of(rr.uniform(0.05, 0.09))) * 0.3
        save("Foley", f"land_heavy_{k:02d}", D.level(y, peak=-2))
    for ni, (name, L, lo, hi, pn) in enumerate((("vault", 0.45, 300, 6000, 3), ("slide", 0.8, 200, 4000, 2), ("stumble", 0.5, 200, 5000, 4), ("grab", 0.3, 400, 8000, 3))):
        for k in range(pn):
            rr = Rng(3840 + k + ni * 10); n = n_of(L); t = t_axis(n)
            if name == "slide":
                env = np.clip(t / 0.05, 0, 1) * np.clip((L - t) / 0.3, 0, 1)
                y = D.filt(rr.standard_normal(n), lambda f: band(f, lo, hi) * tilt(f, -0.4)) * env * (0.7 + 0.3 * D.slow_mod(n, 20, rr, False))
            else:
                y = np.zeros(n)
                for j in range(2 if name != "grab" else 1):
                    c = cloth[int(rr.integers(0, len(cloth)))]
                    y += at(n, nz(c), n_of(rr.uniform(0, 0.12))) * rr.uniform(0.5, 1)
                if name in ("vault", "stumble"):
                    y += np.sin(2 * np.pi * rr.uniform(70, 95) * t) * np.exp(-t / 0.05) * 0.5
                if name == "grab":
                    y += at(n, D.filt(rr.standard_normal(n_of(0.015)), lambda f: band(f, 1200, 9000)) * np.hanning(n_of(0.015)), 0) * 0.6
            save("Foley", f"{name}_{k:02d}", D.level(D.fade(y, 0.002, 0.05), peak=-5))


# ===================================================================== 6. car park
def alarm_pattern(kind, rr):
    """Fictional car alarms (not any real brand's pattern), loop-exact, through a small under-bonnet horn."""
    if kind == 0:     # "tide": rising whoop 0.55 s ×2 then two pips
        per = 1.6; n = n_of(per); t = t_axis(n)
        f = np.where(t < 1.1, 700 + 900 * ((t % 0.55) / 0.55) ** 1.4, np.where((t % 0.25) < 0.12, 1250, 0))
        on = (f > 0).astype(float)
    elif kind == 1:   # "stair": three stepped tones up, hold, rest
        per = 1.2; n = n_of(per); t = t_axis(n)
        steps = np.array([820, 1030, 1290, 1290, 0, 0]); f = steps[np.minimum((t / 0.2).astype(int), 5)]
        on = (f > 0).astype(float)
    elif kind == 2:   # "warble": fast vibrato yelp
        per = 1.0; n = n_of(per); t = t_axis(n)
        f = 1050 + 300 * np.sin(2 * np.pi * 8 * t) + 150 * np.sin(2 * np.pi * 1 * t)
        on = np.ones(n)
    else:             # "knock": staccato low-high pairs
        per = 0.8; n = n_of(per); t = t_axis(n)
        ph = t % 0.4
        f = np.where(ph < 0.13, 760, np.where((ph > 0.18) & (ph < 0.3), 1160, 0))
        on = (f > 0).astype(float)
    on = D.filt_circ(on, lambda q: band(q, None, 120, 1))
    f = np.maximum(f, 1.0)
    cyc = np.sum(f) / SR
    f = f * (round(cyc) / cyc)                 # a whole number of cycles per period: the tiles join without a click
    ph = np.cumsum(f / SR) * 2 * np.pi
    sq = np.tanh(4 * np.sin(ph)) + 0.3 * np.sin(2 * ph)
    return sq * np.clip(on, 0, 1), per


def gen_carpark():
    print("car park (alarms, breaker, drips, glass, impact)")
    horn = lambda x: np.tanh(1.8 * D.filt_circ(x, lambda f: band(f, 450, 4800, 2) * peak(f, 1900, 2, 5) * peak(f, 3100, 3, 3)))
    for k in range(4):
        rr = Rng(3900 + k)
        x, per = alarm_pattern(k, rr)
        reps = int(np.ceil(4.0 / per))
        y = horn(np.tile(x, reps))
        body = D.conv_circ(y, D.modal(n_of(0.05), [(rr.uniform(180, 240), 0.03, 0.5), (rr.uniform(600, 800), 0.02, 0.3)], rr))
        save("SFX/CarPark", f"cp_alarm_loop_{k:02d}", D.level(y * 0.85 + nz(body) * 0.15 * np.max(np.abs(y)), rms=-13), True, f"fictional car alarm pattern {k}")
    rr = Rng(3910)
    def chirp(n_chirps, f0, f1):
        parts = []
        for j in range(n_chirps):
            m = n_of(0.09); f = np.linspace(f0, f1, m)
            parts.append(np.tanh(3 * np.sin(D.osc_phase(f))) * np.hanning(m)); parts.append(np.zeros(n_of(0.07)))
        x = np.concatenate(parts)
        return D.filt(x, lambda q: band(q, 450, 5000) * peak(q, 1900, 2, 4))
    relay = D.modal(n_of(0.06), [(2600, 0.008, 1), (5100, 0.004, 0.4)], rr)
    save("SFX/CarPark", "cp_alarm_arm", D.level(np.concatenate([relay * 0.5, chirp(2, 1500, 1900)]), peak=-3))
    save("SFX/CarPark", "cp_alarm_disarm", D.level(np.concatenate([chirp(1, 1900, 1400), relay * 0.6]), peak=-4))
    # breaker: a big contactor clunk; off = tubes ping/fizz out, on = starters tick and tubes strike
    n = n_of(2.2); t = t_axis(n)
    clunk = D.conv(np.r_[1.0, np.zeros(n_of(0.3))], D.modal(n_of(0.3), [(95, 0.08, 1), (240, 0.05, 0.6), (1300, 0.02, 0.4), (3100, 0.01, 0.2)], rr))[:n]
    hits = files("metal_wood/x/metal_slam_*.ogg") + files("metal_wood/x/metal_close_*.ogg")
    slam = nz(load(rel(hits[0]))) if hits else np.zeros(1)
    fizz = D.filt(rr.standard_normal(n), lambda q: band(q, 2000, 9000)) * np.exp(-t / 0.4) * 0.08 * (D.slow_mod(n, 30, rr, False, False) > 0.4)
    hum_down = np.sin(D.osc_phase(100 * np.exp(-t / 0.9))) * np.exp(-t / 0.5) * 0.15
    off = at(n, nz(clunk), 0) + at(n, slam, 0) * 0.5 + fizz + hum_down
    save("SFX/CarPark", "cp_breaker_off", D.level(D.space(off, "carpark", 0.35, rr), peak=-2))
    ticks = np.zeros(n)
    for tt in rr.uniform(0.25, 1.6, 9):
        ticks += at(n, D.modal(n_of(0.03), [(rr.uniform(3000, 4500), 0.004, 1)], rr), n_of(tt)) * rr.uniform(0.2, 0.5)
    on = at(n, nz(clunk), 0) + at(n, slam, 0) * 0.4 + ticks + np.sin(2 * np.pi * 100 * t) * np.clip((t - 1.2) / 0.5, 0, 1) * 0.06
    save("SFX/CarPark", "cp_breaker_on", D.level(D.space(on, "carpark", 0.3, rr), peak=-2))
    # Resources overrides for the trial's own ids (ProceduralSfx loads Resources/Audio/CarPark/<id>)
    gl = load("glass/glass_breaking.wav") if os.path.exists(os.path.join(DL, "glass/glass_breaking.wav")) else None
    if gl is not None:
        save("Resources/Audio/CarPark", "glass", D.level(D.space(F(gl, lambda f: band(f, 120, 14000)), "carpark", 0.25, rr), peak=-2), note="recorded glass break (CC0 tinyworlds)")
    tins = files("falls/x/bfh1_metal_hit_*.ogg")
    if tins:   # a thrown can on concrete: tinny hit + two bounces + roll
        n = n_of(1.4); y = np.zeros(n)
        for j, (dt_, g, pf) in enumerate(((0.0, 1.0, 1.3), (0.21, 0.45, 1.4), (0.36, 0.22, 1.5))):
            y += at(n, nz(pitch(load(rel(tins[j % len(tins)])), pf)), n_of(dt_)) * g
        roll = D.filt(rr.standard_normal(n), lambda f: band(f, 2000, 7000)) * np.clip((t_axis(n) - 0.45) / 0.1, 0, 1) * np.exp(-np.maximum(t_axis(n) - 0.45, 0) / 0.35) * 0.06
        save("Resources/Audio/CarPark", "impact", D.level(D.space(y + roll, "carpark", 0.25, rr), peak=-2), note="recorded metal hits (CC0 rubberduck)")
    dr = files("drips/*.flac")
    if dr:
        x = load(rel(dr[0]))
        k = 0
        for i in onsets(x, 0.4, -26):
            seg = x[max(0, i - n_of(0.003)):i + n_of(0.5)]
            if len(seg) < n_of(0.2):
                continue
            save("Ambience/OneShots", f"cp_drip_{k:02d}", D.level(D.space(D.fade(seg, 0.001, 0.1), "carpark", 0.4, Rng(3950 + k)), peak=-3), note="recorded basement drips (CC0 qubodup)")
            k += 1
            if k >= 6:
                break


# ===================================================================== 7. ledger room cues
def gen_ledger():
    print("ledger cues")
    rr = Rng(4000)
    def L(p): return load(rel(p))
    mw = lambda pat: files("metal_wood/x/" + pat)
    room = lambda x, w=0.2: D.space(x, "room", w, rr)
    # counter bell (呼び鈴): a struck brass dome
    n = n_of(2.5)
    bell = D.modal(n, [(2093 * m, 1.4 / m ** 0.6, g) for m, g in ((1, 1), (2.32, 0.5), (4.25, 0.25), (6.63, 0.12))], rr)
    bell[:n_of(0.003)] += rr.standard_normal(n_of(0.003)) * 0.3
    save("SFX/Ledger", "ledger_bell", D.level(room(bell, 0.15), peak=-4))
    keys = mw("keys_*.ogg")
    for k in range(3):   # number drum click: a ratchet tick
        x = nz(L(keys[k % len(keys)]))[:n_of(0.06)]
        tick = D.modal(n_of(0.05), [(rr.uniform(3000, 3800), 0.006, 1), (rr.uniform(1200, 1500), 0.01, 0.5)], rr)
        save("SFX/Ledger", f"ledger_drum_click_{k:02d}", D.level(at(n_of(0.08), tick, 0) + at(n_of(0.08), D.fade(x, 0, 0.02), 0) * 0.3, peak=-10))
    lk = mw("lock_open_*.ogg") + mw("metal_slam_*.ogg")
    save("SFX/Ledger", "ledger_bolts", D.level(room(np.concatenate([nz(L(lk[0])), np.zeros(n_of(0.05)), nz(L(lk[-1])) * 0.8])), peak=-3))
    mo = mw("metal_open_*.ogg")
    creak = pitch(nz(L(mw("wood_squeak_*.ogg")[0])), 0.45)
    n = len(creak) + n_of(1.2)
    save("SFX/Ledger", "ledger_vault_open", D.level(room(at(n, nz(L(mo[0])) if mo else np.zeros(1), 0) + at(n, creak, n_of(0.25)) * 0.5, 0.25), peak=-3))
    ws = mw("wood_slam_*.ogg")
    save("SFX/Ledger", "ledger_trap", D.level(room(nz(L(ws[0]))), peak=-3))
    coins = []
    for j in range(7):   # collect: coins poured into a tray
        f0 = rr.uniform(3500, 6000)
        coins.append(at(n_of(0.9), D.modal(n_of(0.3), [(f0, 0.06, 1), (f0 * 1.52, 0.04, 0.5), (f0 * 2.1, 0.03, 0.3)], rr), n_of(rr.uniform(0, 0.5))) * rr.uniform(0.3, 1))
    save("SFX/Ledger", "ledger_collect", D.level(room(sum(coins)), peak=-5))
    wc = mw("wood_close_*.ogg")
    save("SFX/Ledger", "ledger_books_closed", D.level(room(np.concatenate([nz(L(wc[0])), np.zeros(n_of(0.12)), nz(L(wc[-1])) * 0.7])), peak=-3))
    sq = mw("wood_squeak_*.ogg")
    save("SFX/Ledger", "ledger_box_open", D.level(room(np.concatenate([nz(L(lk[0]))[:n_of(0.25)] * 0.5, nz(pitch(L(sq[-1]), 0.8))])), peak=-5))


# ===================================================================== 8. distant events
def gen_distant():
    print("distant events (helicopter, trains)")
    h = load("heli/heli_0.ogg")
    h = D.distance(D.filt(h, lambda f: band(f, 40, 4000)), 400)
    h = D.space(h, "city", 0.35, Rng(4100), stereo=True)
    save("Ambience/OneShots", "heli_far_00", D.level(D.fade(h, 0.8, 2.0), peak=-6), note="recorded helicopter fly-by (CC0 wuxiascrub), far")
    for k in range(2):   # a commuter train crossing a viaduct far off: wheel-joint pairs + rumble, doppler-free (too far)
        rr = Rng(4110 + k); L = 16.0; n = n_of(L); t = t_axis(n)
        swell = np.sin(np.pi * np.clip(t / L, 0, 1)) ** 2
        rumble = D.filt(rr.standard_normal(n), lambda f: band(f, 40, 350, 1.4)) * swell
        clack = np.zeros(n); v = rr.uniform(18, 24); car = 20.0 / v
        tt = 1.0
        while tt < L - 1:
            for off in (0.0, 0.09, car - 0.6, car - 0.51):
                if tt + off < L:
                    clack += at(n, D.modal(n_of(0.08), [(rr.uniform(180, 260), 0.03, 1), (rr.uniform(700, 900), 0.015, 0.5)], rr), n_of(tt + off)) * swell[min(n - 1, n_of(tt + off))]
            tt += car
        y = D.distance(rumble * 0.8 + nz(clack) * 0.4, 600)
        y = D.space(y, "city", 0.4, rr, stereo=True)
        save("Ambience/OneShots", f"train_far_{k:02d}", D.level(D.fade(y, 1.0, 2.0), peak=-8))


# ===================================================================== 9. UI
def gen_ui():
    print("ui extras")
    rr = Rng(4200)
    def tone(f, L, d, partials=((1, 1), (2.0, 0.25), (3.01, 0.08))):
        m = n_of(L); tt = t_axis(m)
        return sum(g * np.sin(2 * np.pi * f * k * tt) * np.exp(-tt / (d / k ** 0.5)) for k, g in partials) * np.clip(tt / 0.004, 0, 1)
    soft = lambda x: D.space(x, "room", 0.12, Rng(4201))
    a = tone(392.0, 0.35, 0.1); b = at(len(a), tone(370.0, 0.3, 0.12), n_of(0.07))
    save("UI", "ui_error", D.level(D.fade(soft(a * 0.7 + b * 0.8)), peak=-10))
    n = n_of(0.9); t = t_axis(n); x = np.zeros(n)
    for j, f in enumerate((587.3, 880.0, 1174.7, 1318.5)):
        x += at(n, tone(f, 0.8, 0.35, ((1, 1), (2.76, 0.1))), n_of(0.06 * j)) * (0.7 - 0.1 * j)
    air = D.filt(rr.standard_normal(n), lambda q: band(q, 3000, 9000)) * np.sin(np.pi * np.clip(t / 0.5, 0, 1)) ** 2 * 0.05
    save("UI", "ui_reveal", D.level(D.fade(soft(x + air), 0.002, 0.1), peak=-10))
    # seal (印): a wooden hanko pressed into paper + a small temple-bell tail
    n = n_of(1.3); t = t_axis(n)
    thump = np.sin(D.osc_phase(140 * (1 - 0.3 * np.clip(t / 0.03, 0, 1)))) * np.exp(-t / 0.025)
    wood = D.modal(n_of(0.1), [(rr.uniform(700, 800), 0.02, 1), (rr.uniform(1500, 1700), 0.012, 0.5)], rr)
    paper = D.filt(rr.standard_normal(n_of(0.06)), lambda q: band(q, 1500, 8000)) * np.hanning(n_of(0.06))
    ring = sum(g * np.sin(2 * np.pi * f * t) * np.exp(-t / d) for f, g, d in ((1046.5, 0.08, 0.6), (2793.8, 0.03, 0.3)))
    y = thump + at(n, wood, 0) * 0.6 + at(n, paper, n_of(0.01)) * 0.25 + at(n, ring, n_of(0.12))
    save("UI", "ui_seal", D.level(D.fade(soft(y), 0.001, 0.1), peak=-8))


# ===================================================================== 10. stingers
def bell(f, L, rr, decay=3.0, partials=((1, 1), (2.0, 0.45), (2.76, 0.3), (5.4, 0.12), (8.93, 0.05))):
    m = n_of(L); tt = t_axis(m)
    x = sum(g * np.sin(2 * np.pi * f * k * tt + rr.uniform(0, 6)) * np.exp(-tt / (decay / k ** 0.7)) for k, g in partials)
    return x * np.clip(tt / 0.006, 0, 1)


def pad(freqs, L, rr, attack=1.0, release=1.5, detune=0.004, bright=2500):
    m = n_of(L); tt = t_axis(m); x = np.zeros(m)
    for f in freqs:
        for d in (-detune, 0, detune):
            x += D.saw_bl(2 * np.pi * f * (1 + d) * tt + rr.uniform(0, 6), 10, 1.4)
    return D.filt(x, lambda q: band(q, 40, bright, 1.2)) * D.env_adsr(m, attack, 0.3, 0.9, release)


def bowed_metal(L, rr, freqs, bright=6000):
    """A bowed cymbal / saw: noise exciting high inharmonic modes, slowly swelling."""
    n = n_of(L)
    exc = D.filt(rr.standard_normal(n), lambda q: band(q, 400, bright)) * 0.05
    modes = [(f * rr.uniform(0.995, 1.005), rr.uniform(0.6, 1.5), rr.uniform(0.4, 1)) for f in freqs]
    return D.conv(exc, D.modal(n_of(1.6), modes, rr))[:n]


def st(x, name, wet=0.4, seed=0, pk=-3, space_name="hall"):
    y = D.space(x, space_name, wet, Rng(4300 + seed), stereo=True)
    save("Stingers", name, D.level(D.fade(y, 0.002, 0.4), peak=pk))


def gen_stingers():
    print("stingers")
    # hunter spotted you: a metallic slam + rising screech, short and ugly
    rr = Rng(4301); L = 2.4; n = n_of(L); t = t_axis(n)
    slam = np.sin(D.osc_phase(55 * (1 - 0.4 * np.clip(t / 0.3, 0, 1)))) * np.exp(-t / 0.4)
    scr = bowed_metal(L, rr, [1870, 2350, 3110, 4470, 5230]) * np.clip(t / 0.1, 0, 1) * np.exp(-t / 0.9)
    hit = D.filt(rr.standard_normal(n), lambda q: band(q, 200, 6000)) * np.exp(-t / 0.05) * 0.5
    st(slam + nz(scr) * 0.35 + hit, "st_hunter_spotted", wet=0.35, seed=1, pk=-2)
    # lantern lit (story): warm low bell + soft fifth pad
    rr = Rng(4302); L = 6.0
    x = bell(196.0, L, rr, 4.0) * 0.8 + at(n_of(L), bell(293.7, L - 0.3, rr, 3.5), n_of(0.3)) * 0.5 + pad([98.0, 146.8], L, rr, 1.5, 3.0, bright=900) * 0.15
    st(x, "st_lantern_lit", wet=0.5, seed=2, pk=-4)
    # story reveal: sub boom + bell cluster swelling in from silence
    rr = Rng(4303); L = 7.0; n = n_of(L); t = t_axis(n)
    swell = pad([73.4, 77.8, 110.0], L, rr, 2.2, 3.5, bright=700) * np.clip(t / 2.2, 0, 1) ** 2
    boom = at(n, np.sin(D.osc_phase(40 * (1 - 0.3 * np.clip(t_axis(n_of(4)) / 1.0, 0, 1)))) * np.exp(-t_axis(n_of(4)) / 1.3), n_of(2.2))
    bells = at(n, bell(587.3, 4.5, rr, 3.0) * 0.4 + bell(622.3, 4.5, rr, 3.0) * 0.3, n_of(2.2))
    st(swell * 0.3 + boom + bells, "st_story_reveal", wet=0.5, seed=3, pk=-3)
    # story hit: one heavy hit with a metallic tail
    rr = Rng(4304); L = 4.0; n = n_of(L); t = t_axis(n)
    boom = np.sin(D.osc_phase(45 * (1 - 0.4 * np.clip(t / 0.5, 0, 1)))) * np.exp(-t / 0.8)
    crack = D.filt(rr.standard_normal(n), lambda q: band(q, 100, 5000)) * np.exp(-t / 0.08) * 0.6
    tail = bowed_metal(L, rr, [880, 1320, 1975, 2637]) * np.exp(-t / 1.5)
    st(boom + crack + nz(tail) * 0.15, "st_story_hit", wet=0.45, seed=4, pk=-2)
    # story soft: a single high bell over a breath of noise
    rr = Rng(4305); L = 5.0; n = n_of(L); t = t_axis(n)
    x = bell(880.0, L, rr, 3.5) * 0.6 + D.filt(rr.standard_normal(n), lambda q: band(q, 800, 4000)) * np.sin(np.pi * t / L) ** 2 * 0.03
    st(x, "st_story_soft", wet=0.55, seed=5, pk=-6)


# ===================================================================== 11. adaptive score + opening music
BPM = 72.0
BEAT = 60.0 / BPM
SCORE_SEC = BEAT * 36          # 30.0 s, 9 bars of 4/4, all four stems exactly this long (sample-locked)


def wrap_add(y, x, i):
    """Add x into loop y at sample i, wrapping around the end (events that ring over the seam continue at the head)."""
    n = len(y); i %= n
    m = min(len(x), n - i)
    y[i:i + m] += x[:m]
    if len(x) > m:
        r = x[m:]
        while len(r) > 0:
            k = min(len(r), n); y[:k] += r[:k]; r = r[k:]
    return y


def gen_score():
    print(f"score stems ({SCORE_SEC:.2f} s @ {BPM:.0f} bpm) + opening music")
    sec = SCORE_SEC; n = n_of(sec); t = t_axis(n)
    lf = lambda f: D.loop_freq(f, sec)
    # --- bed: low D drone (bowed, slowly breathing), a sub, a dark air wash. D2 73.4, A2 110, Eb3 155.6 (the flat 2nd)
    rr = Rng(4400)
    drone = np.zeros(n)
    for f, g in ((36.71, 0.6), (73.42, 1.0), (110.0, 0.35), (155.56, 0.12)):
        for d in (-0.003, 0.003):
            drone += g * D.saw_bl(2 * np.pi * lf(f * (1 + d)) * t + rr.uniform(0, 6), 10, 1.7)
    drone = D.filt_circ(drone, lambda q: band(q, 30, 700, 1.5)) * (0.7 + 0.3 * D.slow_mod(n, 1 / sec * 3, rr))
    air = np.stack([D.noise_shaped(n, lambda q: band(q, 150, 1800, 1.2) * tilt(q, -0.8), rr) for _ in range(2)], axis=1)
    air *= (0.6 + 0.4 * D.slow_mod(n, 1 / sec * 2, rr))[:, None]
    bed = D.to_stereo(D.level(drone, rms=-24)) + D.level(air, rms=-36)
    save("Music", "mus_tension_bed_loop", D.level(bed, rms=-24), True, "score: drone bed")
    # --- pulse: a felt-muted low hit on beats 1 and 3, a soft tick on 2 and 4 (a slow heartbeat clock)
    rr = Rng(4401)
    pulse = np.zeros(n)
    hitk = lambda f, d: (np.sin(D.osc_phase(f * (1 - 0.25 * np.clip(t_axis(n_of(0.6)) / 0.08, 0, 1)))) * np.exp(-t_axis(n_of(0.6)) / d))
    tick = D.filt(rr.standard_normal(n_of(0.03)), lambda q: band(q, 2500, 9000)) * np.hanning(n_of(0.03))
    for b in range(36):
        i = n_of(b * BEAT)
        if b % 2 == 0:
            wrap_add(pulse, hitk(55.0 if b % 4 == 0 else 49.0, 0.22), i)
        else:
            wrap_add(pulse, tick * 0.12, i)
    sub = np.sin(2 * np.pi * lf(36.71) * t) * (0.5 + 0.5 * np.cos(2 * np.pi * lf(BPM / 60 / 2) * t)) ** 4 * 0.3
    p_st = D.to_stereo(pulse + sub)
    p_st = D.space(p_st[:, 0], "hall", 0.2, rr, stereo=True, circular=True)
    save("Music", "mus_tension_pulse_loop", D.level(p_st, rms=-24), True, "score: pulse")
    # --- high: glassy dissonant tones (D6 / Eb6 rub) + bowed metal shimmer, swelling in 2-bar waves
    rr = Rng(4402)
    hi = np.zeros((n, 2))
    for f, g, p in ((1174.7, 1.0, -0.4), (1244.5, 0.8, 0.4), (1760.0, 0.35, 0.0), (2489.0, 0.15, -0.2)):
        ph = 2 * np.pi * lf(f) * t + 0.002 * np.sin(2 * np.pi * lf(0.3) * t + rr.uniform(0, 6))
        trem = 0.6 + 0.4 * np.sin(2 * np.pi * lf(rr.uniform(3, 5.5)) * t + rr.uniform(0, 6))
        hi += D.pan(np.sin(ph) * trem * g, p)
    wave = 0.45 + 0.55 * np.sin(np.pi * ((t / (BEAT * 12)) % 1.0)) ** 2   # 3 swells per loop (36 beats)
    shimmer = np.stack([D.noise_shaped(n, lambda q: band(q, 3000, 9000) * peak(q, 4400, 6, 10) * peak(q, 6600, 8, 8), rr) for _ in range(2)], axis=1)
    hi = D.level(hi * wave[:, None], rms=-27) + D.level(shimmer * wave[:, None], rms=-37)
    save("Music", "mus_tension_high_loop", D.level(hi, rms=-26), True, "score: high shimmer")
    # --- chase: driving 8ths (low taiko-ish skin hits), off-beat metal, a gritty bass ostinato D-D-Eb-D
    rr = Rng(4403)
    ch = np.zeros(n)
    skin = lambda d, f: D.filt(np.sin(D.osc_phase(f * (1 - 0.3 * np.clip(t_axis(n_of(0.4)) / 0.05, 0, 1)))) * np.exp(-t_axis(n_of(0.4)) / d)
                               + rr.standard_normal(n_of(0.4)) * np.exp(-t_axis(n_of(0.4)) / 0.02) * 0.3, lambda q: band(q, 40, 3000))
    metal = D.modal(n_of(0.25), [(3150, 0.05, 1), (4870, 0.03, 0.6), (7020, 0.02, 0.3)], rr)
    for e in range(72):
        i = n_of(e * BEAT / 2)
        acc = 1.0 if e % 4 == 0 else 0.55 if e % 2 == 0 else 0.35
        wrap_add(ch, skin(0.12, 85 if e % 8 in (0, 3, 6) else 110) * acc, i)
        if e % 4 == 3:
            wrap_add(ch, metal * 0.15, i)
    notes = [73.42, 73.42, 77.78, 73.42]
    bass = np.zeros(n)
    for bar in range(9):
        for b in range(4):
            f = notes[b] * (0.5 if bar % 2 else 1.0)
            m = n_of(BEAT * 0.9); tt = t_axis(m)
            v = D.saw_bl(D.osc_phase(np.full(m, f * 2)), 20, 1.2) * np.exp(-tt / 0.3)
            wrap_add(bass, v, n_of((bar * 4 + b) * BEAT))
    bass = np.tanh(2 * D.filt_circ(bass, lambda q: band(q, 40, 900, 1.5)))
    chase = D.to_stereo(D.level(ch, rms=-22)) + D.to_stereo(D.level(bass, rms=-27))
    chase = D.space(chase[:, 0], "carpark", 0.15, rr, stereo=True, circular=True)
    save("Music", "mus_tension_chase_loop", D.level(chase, rms=-22), True, "score: chase drive")

    # --- opening music: rain-friendly, slow piano-like bells (D miyako-bushi: D Eb G A Bb) over a warm pad, 64 s loop
    rr = Rng(4410); sec = 64.0; n = n_of(sec); t = t_axis(n)
    padv = np.zeros(n)
    for f, g in ((73.42, 0.5), (146.83, 0.4), (220.0, 0.3), (293.66, 0.12)):
        for d in (-0.002, 0.002):
            padv += g * D.saw_bl(2 * np.pi * D.loop_freq(f * (1 + d), sec) * t + rr.uniform(0, 6), 8, 1.8)
    padv = D.filt_circ(padv, lambda q: band(q, 50, 1100, 1.4)) * (0.6 + 0.4 * D.slow_mod(n, 1 / 16, rr))
    keys = np.zeros(n)
    scale = [293.66, 311.13, 392.0, 440.0, 466.16, 587.33, 622.25, 783.99]
    tp = 1.5; last = 3
    while tp < sec - 0.5:
        idx = int(np.clip(last + rr.integers(-2, 3), 0, len(scale) - 1)); last = idx
        f = scale[idx]
        b = bell(f, 6.0, rr, 2.6, ((1, 1), (2.0, 0.35), (3.0, 0.15), (4.02, 0.06))) * rr.uniform(0.5, 0.9)
        wrap_add(keys, b, n_of(tp))
        if rr.random() < 0.3:
            wrap_add(keys, bell(f / 2, 6.0, rr, 3.0) * 0.3, n_of(tp))
        tp += rr.choice([BEAT * 2, BEAT * 3, BEAT * 4, BEAT * 1.5])
    kst = np.stack([D.space(keys, "hall", 0.45, Rng(4420 + c), circular=True) for c in range(2)], axis=1)
    op = D.to_stereo(D.level(padv, rms=-27)) + D.level(kst, rms=-25)
    save("Music", "mus_opening_loop", D.level(op, rms=-23), True, "opening: bells in miyako-bushi over a warm pad")


# ===================================================================== 12. helmet torch emitter
def gen_emitters():
    print("emitters")
    rr = Rng(4500); sec = 3.0; n = n_of(sec); t = t_axis(n)
    whine = np.sin(2 * np.pi * D.loop_freq(7350, sec) * t) * 0.3 + np.sin(2 * np.pi * D.loop_freq(14700, sec) * t) * 0.05
    buzz = np.tanh(2 * np.sin(2 * np.pi * D.loop_freq(100, sec) * t)) * 0.05
    hiss = D.noise_shaped(n, lambda q: band(q, 4000, 12000), rr) * 0.02
    save("Emitters", "emit_torch_loop", D.level(whine + buzz + hiss, rms=-34), True, "helmet torch driver whine")


# ===================================================================== 13. story cues (director's StoryAudio)
def horn_echo(v, rr, delays=((0.31, 0.42, 2600), (0.74, 0.28, 1900), (1.32, 0.16, 1400)), tail=2.6):
    """Outdoor municipal horns: the same sound from horns streets away + a long wash (mono in, stereo out)."""
    n = len(v) + n_of(tail)
    y = np.zeros(n); y[:len(v)] = v
    out = y.copy()
    for d, g, lp in delays:
        out += g * D.filt(at(n, v, n_of(d)), lambda f, lp=lp: band(f, 300, lp))
    return D.space(out, "city", 0.3, rr, stereo=True, tail=False)


def gen_story():
    print("story cues")
    rr = Rng(4600)
    # broadcast chimes: four soft vibraphone notes through the city's outdoor horns (D major arpeggio up / down)
    def vib(f, L=1.6):
        m = n_of(L); tt = t_axis(m)
        x = sum(g * np.sin(2 * np.pi * f * k * tt) * np.exp(-tt / (1.1 / k ** 0.8)) for k, g in ((1, 1), (4.0, 0.12), (10.0, 0.03)))
        return x * (1 + 0.25 * np.sin(2 * np.pi * 5.5 * tt)) * np.clip(tt / 0.003, 0, 1)
    for name, notes in (("broadcast_chime_up", (587.33, 739.99, 880.0, 1174.66)), ("broadcast_chime_down", (1174.66, 880.0, 739.99, 587.33))):
        n = n_of(3.2); x = np.zeros(n)
        for j, f in enumerate(notes):
            x += at(n, vib(f), n_of(0.42 * j)) * (0.9 if j < 3 else 1.0)
        x = np.tanh(1.6 * nz(D.filt(x, lambda q: band(q, 330, 4200, 2.5) * peak(q, 1500, 1.5, 4))))
        save("SFX/Story", name, D.level(horn_echo(x, rr), peak=-3))
    # the station at 22:47: platform room tone, a train idling, an original departure melody from the ceiling speakers,
    # the door chime, the doors
    L = 14.0; n = n_of(L); t = t_axis(n)
    room = np.stack([D.filt(rr.standard_normal(n), lambda q: band(q, 80, 2500, 1.2) * tilt(q, -0.6)) for _ in range(2)], axis=1) * 0.04
    idle = (np.sin(2 * np.pi * 120 * t) * 0.3 + np.sin(2 * np.pi * 361 * t) * 0.05 + D.filt(rr.standard_normal(n), lambda q: band(q, 60, 400)) * 0.3) * 0.12
    mel = np.zeros(n)
    phrase = [(659.3, 0.25), (784.0, 0.25), (880.0, 0.5), (784.0, 0.25), (659.3, 0.25), (587.3, 0.5), (659.3, 0.25), (784.0, 0.25), (987.8, 0.75), (880.0, 1.0)]
    tp = 1.0
    for f, d in phrase * 1:
        m = n_of(d * 1.1); tt = t_axis(m)
        note = (np.sin(2 * np.pi * f * tt) + 0.35 * np.sin(2 * np.pi * 2 * f * tt) + 0.1 * np.sin(2 * np.pi * 3 * f * tt)) * np.exp(-tt / 0.45) * np.clip(tt / 0.004, 0, 1)
        mel += at(n, note, n_of(tp)); tp += d * 0.9
    mel = D.filt(mel, lambda q: band(q, 350, 5000, 2) * peak(q, 2400, 1.2, 3))
    mel = D.space(mel + 0.4 * at(n, mel, n_of(0.03)), "street", 0.4, rr, tail=False)
    door = np.zeros(n)
    for j, (f, a) in enumerate(((1046.5, 9.0), (830.6, 9.35), (1046.5, 9.7), (830.6, 10.05))):
        door += at(n, np.sin(2 * np.pi * f * t_axis(n_of(0.4))) * np.exp(-t_axis(n_of(0.4)) / 0.12), n_of(a)) * 0.35
    hiss = D.filt(rr.standard_normal(n), lambda q: band(q, 1500, 9000)) * np.exp(-np.maximum(t - 11.0, 0) / 0.25) * (t > 11.0) * 0.2
    thunk = at(n, D.modal(n_of(0.3), [(90, 0.06, 1), (230, 0.04, 0.5), (1400, 0.01, 0.3)], rr), n_of(11.6))
    mono = idle + D.space(door + hiss + thunk, "street", 0.3, rr, tail=False)
    y = room + D.to_stereo(mono) + D.to_stereo(mel) * 0.8
    save("SFX/Story", "story_station", D.level(D.fade(y, 0.5, 1.5), peak=-3), note="original departure melody, fictional door chime")
    # the blackout: the city's hum stops — a deep transformer clunk, hum sagging to nothing, far districts following
    L = 7.0; n = n_of(L); t = t_axis(n)
    hum = (np.sin(D.osc_phase(100 * np.where(t < 1.0, 1.0, np.exp(-(t - 1.0) / 0.8)))) * np.where(t < 1.0, 1.0, np.exp(-(t - 1.0) / 1.0))) * 0.25
    hum += np.sin(2 * np.pi * 50 * t) * 0.15 * np.where(t < 1.0, 1.0, np.exp(-(t - 1.0) / 0.4))
    clunk = at(n, D.modal(n_of(1.2), [(48, 0.5, 1), (110, 0.3, 0.6), (420, 0.12, 0.3), (1900, 0.03, 0.15)], rr), n_of(1.0))
    far = np.zeros(n)
    for j, (d, g) in enumerate(((1.6, 0.35), (2.3, 0.22), (3.1, 0.15), (4.4, 0.1))):
        far += D.distance(at(n, D.modal(n_of(1.0), [(rr.uniform(40, 60), 0.4, 1), (rr.uniform(100, 140), 0.25, 0.5)], rr), n_of(d)), 300) * g
    zap = D.filt(rr.standard_normal(n), lambda q: band(q, 2000, 9000)) * np.exp(-np.maximum(t - 1.0, 0) / 0.08) * (t > 1.0) * 0.25
    y = D.space(hum + nz(clunk) * 0.9 + far + zap, "city", 0.35, rr, stereo=True, tail=False)
    save("SFX/Story", "story_blackout", D.level(D.fade(y, 0.3, 1.0), peak=-2))
    # phone buzzing on wet asphalt
    L = 1.3; n = n_of(L); t = t_axis(n)
    on = ((t > 0.0) & (t < 0.42)) | ((t > 0.62) & (t < 1.04))
    on = D.filt(on.astype(float), lambda q: band(q, None, 60))
    motor = np.sin(2 * np.pi * 172 * t + 0.4 * np.sin(2 * np.pi * 7 * t))
    rattle = np.sign(np.sin(2 * np.pi * 172 * t)) * (rr.random(n) < 0.5) * 0.3
    y = D.filt(motor + rattle, lambda q: band(q, 120, 3000) * peak(q, 900, 2, 6)) * on
    save("SFX/Story", "phone_buzz", D.level(y, peak=-4))
    # torch click: tail-cap switch press + release
    n = n_of(0.2); y = np.zeros(n)
    for j, (a, f) in enumerate(((0.0, 3200), (0.07, 2600))):
        k = D.modal(n_of(0.05), [(f, 0.006, 1), (f * 2.3, 0.003, 0.5)], rr)
        k[:n_of(0.002)] += rr.standard_normal(n_of(0.002)) * 0.5
        y += at(n, k, n_of(a)) * (1 if j == 0 else 0.6)
    save("SFX/Story", "torch_click", D.level(y, peak=-6))


GROUPS = {"story": gen_story, "beds": gen_beds, "steps": gen_steps, "crows": gen_crows, "hunter": gen_hunter, "foley": gen_foley,
          "carpark": gen_carpark, "ledger": gen_ledger, "distant": gen_distant, "ui": gen_ui, "stingers": gen_stingers,
          "score": gen_score, "emitters": gen_emitters}


def main():
    want = [a for a in sys.argv[1:] if not a.startswith("-")]
    t0 = time.time()
    mp = os.path.join(REC, "manifest.json")
    old = json.load(open(mp, encoding="utf-8")) if (want and os.path.exists(mp)) else []
    for k, fn in GROUPS.items():
        if not want or any(w in k for w in want):
            fn()
    names = {m["file"] for m in MANIFEST}
    allm = sorted([m for m in old if m["file"] not in names] + MANIFEST, key=lambda m: m["file"])
    os.makedirs(REC, exist_ok=True)
    json.dump(allm, open(mp, "w", encoding="utf-8"), indent=1)
    if "--no-pack" not in sys.argv:
        import synth_audio
        synth_audio.pack()
    print(f"done in {time.time() - t0:.0f}s, {len(MANIFEST)} clips")


if __name__ == "__main__":
    main()
