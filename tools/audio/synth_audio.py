"""Hollow Hours — procedural sound library (owner: audio).

Every sound is synthesised from scratch with numpy (tools/audio/hhdsp.py): noise shaped in the frequency
domain, Minnaert-style bubble 'plinks' for water, modal resonators for metal/wood, additive tones, and
convolution with synthetic impulse responses. No samples, no recordings -> original work, CC0 (docs/CREDITS.md).

Run:   python -I tools/audio/synth_audio.py            (all; ~1-2 min, < 600 MB RAM)
       python -I tools/audio/synth_audio.py rain foley (only groups whose name contains a word)
Out:   art/generated/audio/<Folder>/<name>.wav (44.1 kHz 16-bit) + art/generated/audio/manifest.json
Pack:  copies everything into Unity/Assets/HollowHours/Art/Audio/<Folder>/ (git-ignored, regenerable).

Naming: <bank>_<nn>.wav = one variation of bank <bank>; *_loop = seamless loop. The Unity builder
(Scripts/Editor/Audio/AudioBuilder.cs) groups files into banks by stripping the trailing _<nn>.
"""
import os, sys, json, shutil, time
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hhdsp as D
from hhdsp import SR, Rng, n_of, t_axis, band, peak, tilt

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "art", "generated", "audio")
UNITY = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art", "Audio")
MANIFEST = []


def save(folder, name, x, loop=False, note=""):
    x = np.asarray(x, dtype=np.float64)
    if not loop:
        x = trim_tail(x)
    p = os.path.join(OUT, folder, name + ".wav")
    D.write_wav(p, x)
    sec = len(x) / SR
    MANIFEST.append({"file": f"{folder}/{name}.wav", "loop": loop, "channels": 1 if x.ndim == 1 else 2,
                     "seconds": round(sec, 3), "peak_db": round(D.peak_db(x), 2), "rms_db": round(D.rms_db(x), 2), "note": note})
    print(f"  {folder + '/' + name:44s} {sec:6.2f}s {'st' if x.ndim == 2 else 'mo'} pk {D.peak_db(x):6.1f} rms {D.rms_db(x):6.1f}")


def trim_tail(x, floor_db=-66.0):
    """Cut a one-shot's inaudible tail (below floor_db) and fade the last 15 ms."""
    a = np.abs(x) if x.ndim == 1 else np.max(np.abs(x), axis=1)
    above = np.nonzero(a > 10 ** (floor_db / 20))[0]
    if len(above):
        x = x[:min(len(x), above[-1] + n_of(0.015))]
    return D.fade(x, 0.0, 0.015)


def lognormal_amps(rng, k, sigma=0.8):
    a = rng.lognormal(0, sigma, k)
    return a / np.percentile(a, 95)


def stereo_scatter(n, times, amps, kernel, rng, width=1.0):
    """Scatter events with a random equal-power pan each -> (n, 2)."""
    p = rng.uniform(-width, width, len(times))
    ang = (p + 1) * np.pi / 4
    L = D.scatter(n, times, amps * np.cos(ang), kernel)
    R = D.scatter(n, times, amps * np.sin(ang), kernel)
    return np.stack([L, R], axis=1)


def stereo_noise(n, shape, rng, width=0.7):
    a = D.noise_shaped(n, shape, rng); b = D.noise_shaped(n, shape, rng)
    return D.ms((a + b) * 0.5, (a - b) * 0.5, width)


# ===================================================================== RAIN / WATER
def drop_kernels(rng, fmin, fmax, k, dmin, dmax, rise=(0.3, 1.0), sec=0.08, click=0.2):
    ks = []
    for f0 in np.geomspace(fmin, fmax, k):
        ks.append(D.bubble(n_of(sec), f0 * rng.uniform(0.95, 1.05), rng.uniform(dmin, dmax), rng.uniform(*rise), rng, click))
    return ks


def rain_layer(n, rng, rate, kernels, sigma=0.8, width=1.0):
    out = np.zeros((n, 2))
    per = rate / len(kernels)
    for k in kernels:
        tt = D.poisson_times(n, per, rng)
        out += stereo_scatter(n, tt, lognormal_amps(rng, len(tt), sigma), k, rng, width)
    return out


def tick_kernel(rng, ms=1.2, lo=2500, hi=14000):
    k = rng.standard_normal(n_of(ms / 1000) + 8) * np.exp(-np.arange(n_of(ms / 1000) + 8) / (SR * ms / 3000))
    return D.filt(k, lambda f: band(f, lo, hi, 1.5))


def gen_rain():
    print("rain")
    sec = 24.0; n = n_of(sec); r = Rng(101)
    gust = 0.8 + 0.2 * D.slow_mod(n, 0.12, r)
    # --- open rain: city-wide hiss + fine droplets + nearer hard drops + low roar
    hiss = stereo_noise(n, lambda f: band(f, 350, 15000, 1.2) * tilt(f, -0.25) * peak(f, 3500, 0.8, 3), r, 0.8)
    fine = rain_layer(n, r, 2600, drop_kernels(r, 2200, 7500, 8, 0.0015, 0.004, click=0.4) +
                      [tick_kernel(r, 0.8), tick_kernel(r, 1.5, 1800, 9000)], 0.9)
    mid = rain_layer(n, r, 70, drop_kernels(r, 900, 3200, 6, 0.006, 0.018, (0.4, 1.2), 0.12, 0.3), 0.9)
    near = rain_layer(n, r, 7, drop_kernels(r, 600, 2000, 5, 0.012, 0.035, (0.5, 1.5), 0.2, 0.5), 0.7, 0.8)
    roar = stereo_noise(n, lambda f: band(f, 60, 500, 1.3), r, 0.4)
    g2 = gust[:, None]
    x = hiss * 1.0 * g2 + D.level(fine, rms=-20) * 4.5 * g2 + D.level(mid, rms=-26) * 4 + D.level(near, rms=-32) * 4 + roar * 0.35
    x = np.stack([D.space(x[:, c], "street", 0.12, Rng(7 + c), circular=True) for c in range(2)], axis=1)
    save("Ambience", "amb_rain_open_loop", D.level(x, rms=-20), True, "rain under open sky: hiss, droplets, near drops")

    # --- covered: heard from under a roof — muffled hiss, roof drumming, eave drips
    r = Rng(102)
    hiss = stereo_noise(n, lambda f: band(f, 120, 1400, 1.6) * tilt(f, -0.3), r, 0.6)
    drum_k = []
    for _ in range(5):
        kk = D.modal(n_of(0.06), [(r.uniform(140, 260), 0.012, 1), (r.uniform(300, 600), 0.008, 0.5)], r)
        drum_k.append(kk)
    drum = rain_layer(n, r, 450, drum_k, 0.7)
    drips = rain_layer(n, r, 1.6, drop_kernels(r, 500, 1400, 4, 0.03, 0.06, (0.6, 1.3), 0.3, 0.3), 0.6, 0.9)
    drips = np.stack([D.space(drips[:, c], "alley", 0.25, Rng(9 + c), circular=True) for c in range(2)], axis=1)
    x = hiss * gust[:, None] + D.level(drum, rms=-22) * 2.2 + D.level(drips, rms=-30) * 3
    save("Ambience", "amb_rain_covered_loop", D.level(x, rms=-23), True, "rain heard from under cover / indoors")

    # --- awning: rain drumming on taut fabric and corrugated metal right overhead
    sec2 = 16.0; n2 = n_of(sec2); r = Rng(103)
    fabric_k = [D.filt(r.standard_normal(n_of(0.03)) * np.exp(-t_axis(n_of(0.03)) / 0.006), lambda f: band(f, 120, 1100, 1.4))
                for _ in range(4)]
    metal_k = []
    for _ in range(5):
        base = r.uniform(700, 1300)
        modes = [(base * m * r.uniform(0.97, 1.03), r.uniform(0.02, 0.07), 1 / (i + 1) ** 0.6)
                 for i, m in enumerate([1, 1.63, 2.41, 3.37, 4.6])]
        metal_k.append(D.modal(n_of(0.2), modes, r))
    fab = rain_layer(n2, r, 380, fabric_k, 0.8)
    met = rain_layer(n2, r, 120, metal_k, 0.9)
    edge = rain_layer(n2, r, 26, drop_kernels(r, 380, 1100, 5, 0.02, 0.05, (0.6, 1.4), 0.2, 0.4), 0.6, 0.5)
    hiss = stereo_noise(n2, lambda f: band(f, 300, 9000, 1.2) * tilt(f, -0.3), r, 0.8)
    x = D.level(fab, rms=-22) * 2 + D.level(met, rms=-24) * 1.6 + D.level(edge, rms=-28) * 2.2 + hiss * 0.05
    x = np.stack([D.space(x[:, c], "alley", 0.15, Rng(11 + c), circular=True) for c in range(2)], axis=1)
    save("Ambience", "amb_rain_awning_loop", D.level(x, rms=-21), True, "rain on fabric/metal awning overhead")

    # --- far: wash of rain across the city (heard from inside/under decks)
    r = Rng(104)
    x = stereo_noise(n, lambda f: band(f, 90, 3800, 1.4) * tilt(f, -0.45), r, 0.8) * (0.85 + 0.15 * D.slow_mod(n, 0.08, r))[:, None]
    x += stereo_noise(n, lambda f: band(f, 40, 260, 1.4), r, 0.5) * 0.5
    save("Ambience", "amb_rain_far_loop", D.level(x, rms=-24), True, "distant rain wash")

    # --- gutter stream (mono, 3D at wall bases)
    sec3 = 12.0; n3 = n_of(sec3); r = Rng(105)
    pl = np.zeros(n3)
    for k in drop_kernels(r, 280, 1900, 10, 0.008, 0.035, (0.4, 1.1), 0.12, 0.1):
        tt = D.poisson_times(n3, 24, r); pl += D.scatter(n3, tt, lognormal_amps(r, len(tt), 0.7), k)
    gurgle = D.noise_shaped(n3, lambda f: band(f, 150, 1500, 1.3), r) * (0.4 + 0.6 * D.slow_mod(n3, 7, r))
    trickle = D.noise_shaped(n3, lambda f: band(f, 1500, 7000, 1.2), r) * (0.6 + 0.4 * D.slow_mod(n3, 3, r))
    x = D.level(pl, rms=-22) * 1.6 + gurgle * 0.05 + trickle * 0.025
    x = D.space(x, "alley", 0.15, Rng(12), circular=True)
    save("Emitters", "emit_gutter_loop", D.level(x, rms=-22), True, "water running along a gutter")

    # --- downpipe outlet (mono)
    sec4 = 10.0; n4 = n_of(sec4); r = Rng(106)
    splash = D.noise_shaped(n4, lambda f: band(f, 300, 6000, 1.2) * tilt(f, -0.3), r) * (0.5 + 0.5 * D.slow_mod(n4, 25, r, smooth=False))
    pl = np.zeros(n4)
    for k in drop_kernels(r, 250, 900, 6, 0.01, 0.04, (0.3, 0.9), 0.12, 0.2):
        tt = D.poisson_times(n4, 20, r); pl += D.scatter(n4, tt, lognormal_amps(r, len(tt), 0.6), k)
    x = splash * 0.06 + D.level(pl, rms=-24)
    x = D.filt_circ(x, lambda f: np.prod([peak(f, 140 * h, 14, 5) for h in range(1, 8)], axis=0))
    save("Emitters", "emit_downpipe_loop", D.level(x, rms=-22), True, "downpipe outlet splashing")

    # --- drips (one-shots)
    r = Rng(110)
    for i in range(8):
        n5 = n_of(0.25); x = D.bubble(n5, r.uniform(520, 1400), r.uniform(0.025, 0.06), r.uniform(0.5, 1.3), r, 0.3)
        if r.random() < 0.5:
            j = n_of(r.uniform(0.04, 0.11)); x[j:] += 0.4 * D.bubble(n5 - j, r.uniform(900, 2200), 0.015, 0.8, r, 0.1)
        save("Ambience/OneShots", f"drip_puddle_{i:02d}", D.level(D.space(x, "alley", 0.22, Rng(200 + i)), peak=-3))
    for i in range(5):
        base = r.uniform(2000, 4600)
        x = D.modal(n_of(0.3), [(base, r.uniform(0.05, 0.16), 1), (base * 2.7, 0.04, 0.4), (base * 5.1, 0.02, 0.2)], r)
        x[:30] += r.standard_normal(30) * 0.5
        save("Ambience/OneShots", f"drip_metal_{i:02d}", D.level(D.space(x, "alley", 0.2, Rng(210 + i)), peak=-3))
    for i in range(5):
        x = np.zeros(n_of(0.15)); x[:60] = D.filt(r.standard_normal(60) * np.linspace(1, 0, 60), lambda f: band(f, 1500, 12000))
        x += 0.5 * D.bubble(len(x), r.uniform(2500, 4500), 0.006, 0.5, r, 0)
        save("Ambience/OneShots", f"drip_concrete_{i:02d}", D.level(D.space(x, "alley", 0.25, Rng(220 + i)), peak=-3))
    for i in range(6):
        n6 = n_of(0.5); x = np.zeros(n6)
        for _ in range(r.integers(3, 7)):
            j = n_of(r.uniform(0, 0.12)); x[j:] += r.uniform(0.3, 1) * D.bubble(n6 - j, r.uniform(450, 1800), r.uniform(0.01, 0.04), r.uniform(0.4, 1.2), r, 0.3)
        sp = r.standard_normal(n6) * np.exp(-t_axis(n6) / 0.05); x += 0.35 * D.filt(sp, lambda f: band(f, 800, 9000))
        save("Ambience/OneShots", f"splash_near_{i:02d}", D.level(D.space(x, "alley", 0.18, Rng(230 + i)), peak=-3))
    for i in range(5):  # car park: echoing drips on concrete
        x = D.bubble(n_of(0.2), r.uniform(700, 1600), r.uniform(0.02, 0.05), r.uniform(0.5, 1.2), r, 0.4)
        save("Ambience/OneShots", f"cp_drip_{i:02d}", D.level(D.space(x, "carpark", 0.45, Rng(240 + i)), peak=-3))


# ===================================================================== WIND / CITY
def gen_air():
    print("wind / city")
    sec = 30.0; n = n_of(sec); r = Rng(301)

    def wind_ch(seed):
        rr = Rng(seed)
        g = D.slow_mod(n, 0.12, Rng(77))       # shared gust curve -> coherent L/R swells
        wf = 900 + 450 * D.slow_mod(n, 0.05, rr)

        def mag(times, f):
            i = np.clip((times * SR).astype(int), 0, n - 1)
            gi = g[i][:, None]; cut = 280 + 1600 * gi
            body = band(f[None, :], 60, cut, 1.6) * tilt(f[None, :], -0.35) * (0.25 + 0.75 * gi)
            whistle = 0.25 * gi ** 2 / (1 + ((f[None, :] - wf[i][:, None]) / 25.0) ** 2)
            return body + whistle
        return D.stft_noise(n, mag, rr)
    a, b = wind_ch(302), wind_ch(303)
    save("Ambience", "amb_wind_loop", D.level(D.ms((a + b) / 2, (a - b) / 2, 0.8), rms=-24), True, "gusty wind with a faint whistle")

    # city hum: an emptied Tokyo still hums — transformers (50 Hz east Japan -> 100 Hz hum), rooftop units, far air
    r = Rng(304)
    rumble = stereo_noise(n, lambda f: band(f, 22, 180, 1.3) * tilt(f, -0.8), r, 0.5) * (0.8 + 0.2 * D.slow_mod(n, 0.04, r))[:, None]
    t = t_axis(n)
    hum = sum(a_ * np.sin(2 * np.pi * D.loop_freq(100 * h, sec) * t + r.uniform(0, 6)) for h, a_ in [(1, 1), (2, 0.35), (3, 0.2), (4, 0.08)])
    hum *= 0.7 + 0.3 * D.slow_mod(n, 0.07, r)
    air = stereo_noise(n, lambda f: band(f, 180, 1800, 1.2) * tilt(f, -0.5), r, 0.9)
    x = rumble + D.to_stereo(hum) * 0.05 + air * 0.18
    save("Ambience", "amb_city_hum_loop", D.level(x, rms=-27), True, "distant city: rumble, transformer hum, air")

    # gusts (one-shots, mono, 2D with random pan)
    for i in range(4):
        r = Rng(310 + i); L = r.uniform(4.5, 7.0); m = n_of(L)
        env = np.sin(np.pi * np.clip(t_axis(m) / L, 0, 1)) ** r.uniform(1.5, 2.5)

        def mag(times, f, env=env, m=m):
            e = env[np.clip((times * SR).astype(int), 0, m - 1)][:, None]
            return band(f[None, :], 70, 220 + 1500 * e, 1.8) * tilt(f[None, :], -0.4) * e
        x = D.stft_noise(m, mag, r, circular=False)
        save("Ambience/OneShots", f"gust_{i:02d}", D.level(D.fade(x, 0.05, 0.3), peak=-3))

    # sirens, far away in the empty city
    def siren(kind, seed):
        rr = Rng(seed); L = 22.0; m = n_of(L); tt = t_axis(m)
        drift = 1.018 - 0.036 * tt / L                       # slow doppler pass
        if kind == "ambulance":                               # Japanese ambulance two-tone (pii-poo)
            step = (np.floor(tt / 0.65) % 2 == 0)
            f = np.where(step, 960.0, 770.0)
            f = D.filt(f - 865, lambda q: band(q, None, 40, 1)) + 865   # 20 ms glides
        elif kind == "wail":                                  # electronic wail
            f = 650 + 700 * (0.5 - 0.5 * np.cos(2 * np.pi * tt / 3.4))
        else:                                                 # motor siren, slow wind-up
            f = 380 + 520 * (0.5 - 0.5 * np.cos(2 * np.pi * tt / 8.0)) ** 0.8
        ph = D.osc_phase(f * drift)
        x = D.saw_bl(ph, 12, 1.2) if kind != "ambulance" else sum(np.sin(h * ph) / h for h in (1, 3, 5, 7, 9))
        x = D.filt(x, lambda q: band(q, 450, 3500, 1.4) * peak(q, 1800, 1.5, 4))
        e = np.interp(tt, [0, L * 0.35, L * 0.55, L], [0.03, 0.9, 1.0, 0.02]) * (0.75 + 0.25 * D.slow_mod(m, 0.6, rr, False))
        x = D.distance(x * e, 400)
        x = D.space(x, "city", 0.5, rr)
        return D.fade(D.level(x, peak=-3), 0.5, 1.5)
    for i, k in enumerate(["ambulance", "wail", "motor"]):
        save("Ambience/OneShots", f"siren_far_{i:02d}", siren(k, 320 + i), note=k)

    # crows (large-billed crow, Tokyo): harsh nasal caws, in short series
    def caw(rr, f0):
        L = rr.uniform(0.32, 0.5); m = n_of(L); tt = t_axis(m)
        contour = f0 * (1 + 0.18 * np.sin(np.pi * np.clip(tt / L * 1.2, 0, 1)) - 0.12 * tt / L)
        contour *= 1 + 0.02 * rr.standard_normal(m).cumsum() / np.sqrt(np.arange(1, m + 1)) * 0.3
        ph = D.osc_phase(contour)
        src = D.saw_bl(ph, 24, 0.9) * (1 + 0.25 * rr.standard_normal(m))      # rough source
        src += 0.4 * rr.standard_normal(m)                                     # breath / harshness
        x = D.filt(src, lambda q: (peak(q, 1150, 4, 14) * peak(q, 1750, 5, 10) * peak(q, 2900, 5, 6) * band(q, 500, 4500, 2)))
        env = np.clip(tt / 0.025, 0, 1) * np.clip((L - tt) / 0.09, 0, 1)
        return x * env
    for i in range(5):
        rr = Rng(330 + i); f0 = rr.uniform(480, 600); parts = []
        for k in range(rr.integers(2, 5)):
            c = caw(rr, f0 * rr.uniform(0.96, 1.04)); gap = np.zeros(n_of(rr.uniform(0.25, 0.55)))
            parts += [c * rr.uniform(0.7, 1.0), gap]
        x = np.concatenate(parts)
        x = D.distance(x, rr.uniform(60, 140))
        x = D.space(x, "street" if i % 2 else "city", 0.35, rr)
        save("Ambience/OneShots", f"crow_{i:02d}", D.level(D.fade(x), peak=-3))

    # far metal clanks, a shutter rattled by wind, an empty can rolling
    for i in range(3):
        rr = Rng(340 + i); base = rr.uniform(160, 320)
        x = D.modal(n_of(1.5), [(base * m, rr.uniform(0.2, 0.7) / (1 + j * 0.3), 1 / (1 + j)) for j, m in enumerate([1, 2.32, 3.9, 5.1, 6.8, 9.3])], rr)
        x[:80] += rr.standard_normal(80)
        x = D.space(D.distance(x, 120), "city", 0.55, rr)
        save("Ambience/OneShots", f"clank_far_{i:02d}", D.level(D.fade(x), peak=-3))
    for i in range(2):
        rr = Rng(350 + i); L = rr.uniform(1.4, 2.2); m = n_of(L); x = np.zeros(m)
        tt = D.poisson_times(m, 28, rr)
        env = np.sin(np.pi * tt / m) ** 0.7
        for _ in range(3):
            base = rr.uniform(220, 520)
            k = D.modal(n_of(0.12), [(base, 0.03, 1), (base * 2.2, 0.02, 0.6), (base * 3.7, 0.012, 0.4)], rr)
            sel = rr.random(len(tt)) < 0.4
            x += D.scatter(m, tt[sel], env[sel] * lognormal_amps(rr, sel.sum(), 0.5), k, circular=False)
        x = D.space(D.distance(x, 30), "street", 0.35, rr)
        save("Ambience/OneShots", f"shutter_rattle_{i:02d}", D.level(D.fade(x), peak=-3))
    for i in range(2):
        rr = Rng(360 + i); L = rr.uniform(2.0, 3.2); m = n_of(L); x = np.zeros(m)
        t0 = 0.0; spd = rr.uniform(0.09, 0.14)
        while t0 < L - 0.2:
            j = n_of(t0)
            x[j:j + n_of(0.08)] += rr.uniform(0.4, 1) * D.modal(n_of(0.08), [(rr.uniform(1900, 2300), 0.02, 1), (rr.uniform(4100, 4700), 0.012, 0.5)], rr)[:len(x[j:j + n_of(0.08)])]
            t0 += spd * rr.uniform(0.7, 1.4); spd *= 1.04
        x += 0.05 * D.filt(rr.standard_normal(m), lambda q: band(q, 400, 3000)) * np.exp(-t_axis(m) / L * 2)
        x = D.space(x, "alley", 0.3, rr)
        save("Ambience/OneShots", f"can_roll_{i:02d}", D.level(D.fade(x), peak=-3))

    # car park: structure creak, far metal scrape (the hunter's tool), room tone
    for i in range(3):
        rr = Rng(370 + i); L = rr.uniform(0.8, 1.6); m = n_of(L); tt = t_axis(m)
        f = rr.uniform(70, 140) * (1 + 0.3 * D.slow_mod(m, 6, rr, False))
        stick = (D.slow_mod(m, 40, rr, False, False) > 0.5).astype(float)
        x = D.saw_bl(D.osc_phase(f), 20, 1) * (0.3 + 0.7 * stick) * np.sin(np.pi * tt / L) ** 0.6
        x = D.filt(x, lambda q: band(q, 80, 2500) * peak(q, 600, 2, 6))
        save("Ambience/OneShots", f"cp_creak_{i:02d}", D.level(D.space(x, "carpark", 0.5, rr), peak=-3))
    for i in range(2):
        rr = Rng(380 + i); L = rr.uniform(1.4, 2.4); m = n_of(L); tt = t_axis(m)
        fr = D.filt(rr.standard_normal(m), lambda q: band(q, 600, 7000)) * (0.5 + 0.5 * D.slow_mod(m, 30, rr, False))
        ring = D.conv(fr, D.modal(n_of(0.3), [(rr.uniform(900, 1300) * k, 0.15, 1 / k) for k in (1, 2.7, 4.2)], rr))[:m]
        x = (fr * 0.3 + ring * 0.05) * np.sin(np.pi * tt / L) ** 0.5
        x = D.space(D.distance(x, 40), "carpark", 0.6, rr)
        save("Ambience/OneShots", f"cp_scrape_far_{i:02d}", D.level(D.fade(x), peak=-3))
    r = Rng(390); sec = 20.0; n = n_of(sec)
    x = stereo_noise(n, lambda f: band(f, 25, 260, 1.4) * tilt(f, -0.6), r, 0.6) + stereo_noise(n, lambda f: band(f, 300, 4000, 1.2) * tilt(f, -0.8), r, 0.9) * 0.08
    save("Ambience", "amb_carpark_room_loop", D.level(x, rms=-30), True, "large concrete space, dead air")
    # train: hand straps knocking (interior detail)
    for i in range(3):
        rr = Rng(395 + i); m = n_of(1.2); x = np.zeros(m)
        for q in range(rr.integers(3, 7)):
            j = 0 if q == 0 else n_of(rr.uniform(0.05, 0.8)); k = D.modal(n_of(0.05), [(rr.uniform(1300, 2600), 0.012, 1), (rr.uniform(3500, 5200), 0.006, 0.5)], rr)
            x[j:j + len(k)] += rr.uniform(0.3, 1) * k[:len(x[j:j + len(k)])]
        save("Ambience/OneShots", f"tr_strap_{i:02d}", D.level(D.space(x, "traincar", 0.3, rr), peak=-3))


# ===================================================================== EMITTERS (electric)
def gen_emitters():
    print("emitters")
    sec = 6.0; n = n_of(sec); t = t_axis(n); r = Rng(401)
    # neon sign: 100 Hz magnetic transformer buzz (50 Hz mains), gas frizz modulated at 100 Hz, crackle
    base = np.sin(2 * np.pi * D.loop_freq(100, sec) * t)
    buzz = np.tanh(2.5 * base + 0.6 * np.sin(2 * np.pi * D.loop_freq(200, sec) * t + 0.7))
    buzz = D.filt_circ(buzz, lambda f: band(f, 90, 3500, 1.2))
    frizz = D.noise_shaped(n, lambda f: band(f, 3000, 9000, 1.5), r) * (0.55 + 0.45 * np.abs(np.sin(2 * np.pi * D.loop_freq(50, sec) * t)))
    tt = D.poisson_times(n, 1.6, r)
    crack = D.scatter(n, tt, lognormal_amps(r, len(tt), 0.9), tick_kernel(r, 1.0, 1500, 12000))
    x = buzz * 0.5 + frizz * 0.12 + D.level(crack, rms=-40) * 1.0
    x *= 0.9 + 0.1 * D.slow_mod(n, 0.5, r)
    save("Emitters", "emit_neon_loop", D.level(x, rms=-24), True, "neon sign buzz")

    # fluorescent tube: softer hum + faint ballast
    r = Rng(402); sec = 5.0; n = n_of(sec); t = t_axis(n)
    hum = sum(a_ * np.sin(2 * np.pi * D.loop_freq(100 * h, sec) * t + r.uniform(0, 6)) for h, a_ in [(1, 1), (2, 0.5), (3, 0.3), (4, 0.15), (6, 0.08)])
    hiss = D.noise_shaped(n, lambda f: band(f, 2000, 10000, 1.2), r) * 0.04
    x = hum + hiss
    save("Emitters", "emit_fluoro_loop", D.level(x, rms=-26), True, "fluorescent tube hum")

    # vending machine: compressor (rotor ~48 Hz), transformer 100 Hz, fan, panel buzz, faint rattles
    r = Rng(403); sec = 10.0; n = n_of(sec); t = t_axis(n)
    comp = sum((1 / h ** 0.9) * np.sin(2 * np.pi * D.loop_freq(48.5 * h, sec) * t + r.uniform(0, 6)) for h in range(1, 14))
    comp = D.filt_circ(comp, lambda f: band(f, 40, 900, 1.5)) * (0.85 + 0.15 * D.slow_mod(n, 0.3, r))
    tr = np.sin(2 * np.pi * D.loop_freq(100, sec) * t) + 0.3 * np.sin(2 * np.pi * D.loop_freq(200, sec) * t)
    fan = D.noise_shaped(n, lambda f: band(f, 120, 1600, 1.2) * tilt(f, -0.4) * peak(f, 165, 8, 8), r)
    tt = D.poisson_times(n, 0.8, r)
    rat = D.scatter(n, tt, lognormal_amps(r, len(tt), 0.5), D.modal(n_of(0.05), [(900, 0.01, 1), (2300, 0.006, 0.5)], r))
    x = comp * 0.6 + tr * 0.12 + fan * 0.35 + D.level(rat, rms=-44)
    save("Emitters", "emit_vending_loop", D.level(x, rms=-22), True, "vending machine hum")
    for i in range(2):
        rr = Rng(405 + i); m = n_of(1.4); tt = t_axis(m)
        thump = np.sin(2 * np.pi * 52 * tt) * np.exp(-tt / 0.08)
        rattle = D.filt(rr.standard_normal(m), lambda q: band(q, 300, 3000)) * np.exp(-tt / 0.25) * (D.slow_mod(m, 60, rr, False) > 0.6)
        x = thump + 0.2 * rattle + 0.2 * D.modal(m, [(rr.uniform(500, 800), 0.2, 1), (rr.uniform(1400, 1900), 0.1, 0.4)], rr)
        save("Emitters", f"vending_clunk_{i:02d}", D.level(D.space(x, "alley", 0.2, rr), peak=-3))

    # rooftop/outdoor air-conditioner unit
    r = Rng(407); sec = 8.0; n = n_of(sec); t = t_axis(n)
    blade = sum((1 / h) * np.sin(2 * np.pi * D.loop_freq(74 * h, sec) * t + r.uniform(0, 6)) for h in range(1, 6))
    air = D.noise_shaped(n, lambda f: band(f, 80, 3000, 1.2) * tilt(f, -0.6), r)
    motor = np.sin(2 * np.pi * D.loop_freq(100, sec) * t)
    x = blade * 0.25 + air * 0.6 + motor * 0.08
    save("Emitters", "emit_ac_unit_loop", D.level(x, rms=-22), True, "outdoor air-conditioner unit")


# ===================================================================== FOLEY
SURFACES = ["asphalt", "puddle", "concrete", "metal", "train", "wood", "tatami"]
SURFACE_PEAK = {"asphalt": -3, "puddle": -2, "concrete": -3.5, "metal": -2.5, "train": -4, "wood": -3.5, "tatami": -8}


def impact(rr, n, at, width_ms, amp):
    """Broadband shoe-strike excitation at sample 'at'."""
    x = np.zeros(n); w = max(8, n_of(width_ms / 1000))
    k = rr.standard_normal(w) * np.hanning(w)
    k = k + np.hanning(w) * 1.5
    e = min(n, at + w); x[at:e] += amp * k[:e - at]
    return x


def nz(x):
    return x / (np.max(np.abs(x)) + 1e-12)


def step(surface, hard, rr):
    L = 0.55 if surface in ("metal", "puddle") else 0.4
    n = n_of(L); t = t_axis(n)
    heel = n_of(0.006)
    gap = rr.uniform(0.026, 0.042) if hard else rr.uniform(0.045, 0.08)
    toe = heel + n_of(gap)
    ta = rr.uniform(0.45, 0.7) if not hard else rr.uniform(0.6, 0.85)
    w = rr.uniform(1.2, 2.2) if hard else rr.uniform(2.0, 3.5)
    exc = impact(rr, n, heel, w, 1.0) + impact(rr, n, toe, w * 1.3, ta)
    thud = np.zeros(n)
    for at, a in ((heel, 1.0), (toe, 0.5)):
        tt = t_axis(n - at); f = rr.uniform(70, 110)
        thud[at:] += a * np.sin(2 * np.pi * f * tt * (1 - 0.3 * tt / 0.05).clip(0.6, 1)) * np.exp(-tt / rr.uniform(0.018, 0.03))
    thud *= 1.4 if hard else 1.0
    scuff_at = toe + n_of(rr.uniform(0.005, 0.03)); sl = n_of(rr.uniform(0.03, 0.07))
    scuff = np.zeros(n)
    if scuff_at + sl < n:
        sc = D.filt(rr.standard_normal(sl), lambda f: band(f, 900, 7000)) * np.sin(np.linspace(0, np.pi, sl)) ** 2
        scuff[scuff_at:scuff_at + sl] = sc * rr.uniform(0.05, 0.2) * (1.6 if hard else 1)

    def grit(rate, dur, lo):
        g = np.zeros(n); tt = D.poisson_times(n_of(dur), rate, rr) + heel
        tt = tt[tt < n]
        g = D.scatter(n, tt, lognormal_amps(rr, len(tt), 0.6) * np.exp(-(tt - heel) / (dur * SR / 3)), tick_kernel(rr, 0.4, lo, 14000), circular=False)
        return g

    def bubbles(k, spread, fmin, fmax, dmin, dmax):
        b = np.zeros(n)
        for _ in range(k):
            j = heel + n_of(rr.uniform(0.004, spread))
            if j < n - 10:
                b[j:] += rr.uniform(0.2, 1) * D.bubble(n - j, rr.uniform(fmin, fmax), rr.uniform(dmin, dmax), rr.uniform(0.4, 1.2), rr, 0.2)
        return b

    if surface == "concrete":
        x = D.filt(exc, lambda f: band(f, 160, 9000) * peak(f, 2600, 1, 5)) * 0.5 + thud * 0.35 + grit(1800, 0.05, 2500) * 0.08 + scuff
    elif surface == "asphalt":
        body = D.filt(exc, lambda f: band(f, 140, 7000) * peak(f, 1800, 1, 3)) * 0.45
        spl = D.filt(rr.standard_normal(n), lambda f: band(f, 1500, 11000)) * np.exp(-np.maximum(t - heel / SR, 0) / rr.uniform(0.035, 0.06)) * (t > heel / SR)
        x = body + thud * 0.35 + spl * (0.06 if not hard else 0.1) + bubbles(rr.integers(2, 6), 0.09, 1500, 4200, 0.004, 0.012) * 0.12 + scuff * 0.6
    elif surface == "puddle":
        sd = rr.uniform(0.12, 0.22)
        spl = D.filt(rr.standard_normal(n), lambda f: band(f, 300, 9000) * tilt(f, -0.2)) * np.exp(-np.maximum(t - heel / SR, 0) / sd) * (t > heel / SR)
        slosh = D.filt(rr.standard_normal(n), lambda f: band(f, 120, 500)) * np.exp(-np.maximum(t - heel / SR, 0) / 0.15) * (t > heel / SR)
        x = spl * 0.22 + slosh * 0.25 + bubbles(rr.integers(10, 26), 0.28, 400, 2600, 0.01, 0.05) * 0.18 + thud * 0.25 + D.filt(exc, lambda f: band(f, 200, 4000)) * 0.15
    elif surface == "metal":
        base = rr.uniform(300, 460)
        modes = [(base * m * rr.uniform(0.97, 1.03), rr.uniform(0.03, 0.12) / (1 + j * 0.15), rr.uniform(0.6, 1.0))
                 for j, m in enumerate([1, 2.45, 4.1, 6.2, 8.9, 12.6, 17.0, 23.5])]
        ring = D.conv(D.filt(exc, lambda f: band(f, 300, 9000)), D.modal(n_of(0.3), modes, rr))[:n]
        rat = np.zeros(n); j = toe + n_of(rr.uniform(0.008, 0.025))
        if j < n:
            rat += impact(rr, n, j, 1.0, 0.3)
            rat = D.conv(rat, D.modal(n_of(0.1), [(rr.uniform(1200, 2000), 0.02, 1), (rr.uniform(2800, 3600), 0.012, 0.6)], rr))[:n]
        click = D.filt(exc, lambda f: band(f, 700, 10000))
        x = nz(click) * 0.8 + nz(ring) * 0.7 + nz(rat) * 0.25 + nz(thud) * 0.35 + scuff
    elif surface == "train":
        floor = D.conv(exc, D.modal(n_of(0.12), [(rr.uniform(85, 110), 0.04, 1), (rr.uniform(150, 180), 0.03, 0.7), (rr.uniform(230, 260), 0.025, 0.5), (rr.uniform(390, 430), 0.02, 0.4)], rr))[:n]
        click = D.filt(exc, lambda f: band(f, 600, 6000) * peak(f, 1500, 1, 6))
        x = nz(click) * 1.0 + nz(floor) * 0.3 + nz(thud) * 0.3 + scuff * 0.6
        if rr.random() < 0.18:   # rubber sole squeak on lino
            j = toe + n_of(0.01); m = n_of(0.05)
            if j + m < n:
                f = np.linspace(1700, 2500, m) * (1 + 0.03 * np.sin(np.linspace(0, 40, m)))
                x[j:j + m] += 0.12 * np.sin(D.osc_phase(f)) * np.hanning(m)
    elif surface == "wood":
        hollow = D.conv(exc, D.modal(n_of(0.2), [(rr.uniform(120, 160), 0.07, 0.8), (rr.uniform(240, 290), 0.06, 0.8), (rr.uniform(410, 470), 0.05, 0.7), (rr.uniform(650, 760), 0.04, 0.6), (rr.uniform(1000, 1150), 0.03, 0.5)], rr))[:n]
        click = D.filt(exc, lambda f: band(f, 500, 6000) * peak(f, 1200, 1, 6))
        x = nz(click) * 1.0 + nz(hollow) * 0.4 + nz(thud) * 0.3 + scuff * 0.5
        if rr.random() < 0.25:   # board creak
            j = heel + n_of(0.02); m = n_of(0.14)
            if j + m < n:
                f = rr.uniform(280, 420) * (1 + 0.15 * np.linspace(0, 1, m))
                cr = D.saw_bl(D.osc_phase(f), 15) * (D.slow_mod(m, 90, rr, False, False) > 0.45) * np.hanning(m)
                x[j:j + m] += 0.1 * nz(D.filt(cr, lambda q: band(q, 300, 3000)))
    else:  # tatami: rush straw crunch + soft thud (socks / bare feet)
        e = np.exp(-np.maximum(t - heel / SR, 0) / rr.uniform(0.05, 0.09)) * (t > heel / SR)
        crunch = D.filt(rr.standard_normal(n), lambda f: band(f, 1200, 8000)) * e * (0.4 + 0.6 * (D.slow_mod(n, 70, rr, False, False) > 0.5))
        x = crunch * 0.12 + D.filt(thud, lambda f: band(f, None, 400)) * 0.5
    x = D.filt(x, lambda f: band(f, 45, None, 2))
    return D.fade(x, 0.0005, 0.04)


def gen_foley():
    print("foley")
    for s in SURFACES:
        for hard in (False, True):
            rr = Rng(500 + SURFACES.index(s) * 10 + hard)
            clips = [step(s, hard, rr) for _ in range(8)]
            top = max(np.max(np.abs(c)) for c in clips)
            gain = 10 ** ((SURFACE_PEAK[s] + (0 if hard else -3)) / 20) / top
            for i, c in enumerate(clips):
                save(f"Foley/Footsteps/{s}", f"fs_{s}_{'hard' if hard else 'soft'}_{i:02d}", c * gain)

    def cloth(rr, L, lo, hi, crinkle):
        m = n_of(L); tt = t_axis(m)
        env = np.clip(tt / rr.uniform(0.02, 0.05), 0, 1) * np.exp(-np.maximum(tt - 0.04, 0) / (L / 3))
        gate = 0.35 + 0.65 * (D.slow_mod(m, crinkle, rr, False) ** 2)
        x = D.filt(rr.standard_normal(m), lambda f: band(f, lo, hi, 1.2) * tilt(f, -0.3)) * gate * env
        x += 0.5 * D.filt(rr.standard_normal(m), lambda f: band(f, 200, 1500)) * env
        return D.fade(x, 0.002, 0.03)
    for i in range(8):
        rr = Rng(600 + i)
        save("Foley", f"cloth_{i:02d}", D.level(cloth(rr, rr.uniform(0.14, 0.26), 700, 7000, rr.uniform(40, 110)), peak=-6))
    for i in range(4):
        rr = Rng(620 + i); L = 0.35; m = n_of(L)

        def mag(times, f):
            e = np.clip(times / 0.12, 0, 1) * np.exp(-np.maximum(times - 0.12, 0) / 0.07)
            return band(f[None, :], 150, (500 + 3000 * e)[:, None], 1.2) * e[:, None]
        sw = D.stft_noise(m, mag, rr, win=1024, hop=128, circular=False)
        sc = np.zeros(m); sl = n_of(0.03)
        sc[:sl] = D.filt(rr.standard_normal(sl), lambda f: band(f, 1000, 8000)) * np.hanning(sl)
        save("Foley", f"jump_{i:02d}", D.level(D.fade(sw * 0.6 + sc * 0.6 + cloth(rr, L, 800, 6000, 60) * 0.5), peak=-5))
    for i in range(4):
        rr = Rng(640 + i); m = n_of(0.45); tt = t_axis(m)
        f = rr.uniform(55, 75) * (1 - 0.35 * np.clip(tt / 0.08, 0, 1))
        body = np.sin(D.osc_phase(f)) * np.exp(-tt / 0.07)
        low = D.filt(rr.standard_normal(m), lambda q: band(q, 60, 600)) * np.exp(-tt / 0.06)
        x = body + 0.3 * low + 0.6 * cloth(rr, 0.45, 500, 5000, 80)
        save("Foley", f"land_{i:02d}", D.level(D.fade(x, 0.0005, 0.05), peak=-3))
    for i in range(6):
        rr = Rng(660 + i); L = rr.uniform(0.28, 0.45); m = n_of(L); tt = t_axis(m)
        drag = D.filt(rr.standard_normal(m), lambda q: band(q, 300, 4000) * tilt(q, -0.3)) * np.sin(np.pi * tt / L) ** 0.8 * (0.5 + 0.5 * D.slow_mod(m, 25, rr, False))
        pat = impact(rr, m, 10, 4.0, 1.0); pat = D.filt(pat, lambda q: band(q, 80, 1200)) * 0.4
        save("Foley", f"crawl_{i:02d}", D.level(D.fade(drag * 0.3 + pat), peak=-6))


# ===================================================================== UI
def gen_ui():
    print("ui")
    def tone(f, L, d, partials=((1, 1), (2.0, 0.25), (3.01, 0.08)), a=0.004):
        m = n_of(L); tt = t_axis(m)
        x = sum(g * np.sin(2 * np.pi * f * k * tt) * np.exp(-tt / (d / k ** 0.5)) for k, g in partials)
        return x * np.clip(tt / a, 0, 1)

    def tok(f, rr, L=0.09):
        m = n_of(L)
        x = D.modal(m, [(f, 0.018, 1), (f * 1.73, 0.01, 0.5), (f * 2.9, 0.006, 0.25)], rr)
        c = n_of(0.002); x[:c] += D.filt(rr.standard_normal(c), lambda q: band(q, 800, 6000)) * 0.4
        return D.filt(x, lambda q: band(q, 200, 7000))
    rr = Rng(700)
    soft = lambda x: D.space(x, "room", 0.12, Rng(701))
    save("UI", "ui_tap", D.level(soft(tok(1650, rr)), peak=-9))
    save("UI", "ui_toggle", D.level(soft(tok(1500, rr) + np.concatenate([np.zeros(n_of(0.045)), tok(2100, rr)])[:n_of(0.09)]), peak=-9))
    save("UI", "ui_slider", D.level(tok(2400, rr, 0.03), peak=-14))
    c = tone(659.3, 0.5, 0.18); c2 = np.concatenate([np.zeros(n_of(0.075)), tone(987.8, 0.5, 0.22)])[:len(c)]
    save("UI", "ui_confirm", D.level(D.fade(soft(c * 0.8 + c2 * 0.7)), peak=-8))
    b = tone(880, 0.35, 0.1); b2 = np.concatenate([np.zeros(n_of(0.06)), tone(587.3, 0.35, 0.12)])[:len(b)]
    save("UI", "ui_back", D.level(D.fade(soft(b * 0.6 + b2 * 0.8)), peak=-9))
    for name, up in (("ui_open", True), ("ui_close", False)):
        L = 0.32; m = n_of(L); r2 = Rng(710 + up)

        def mag(times, f, up=up):
            e = times / L if up else 1 - times / L
            env = np.sin(np.pi * np.clip(times / L, 0, 1))
            return band(f[None, :], 1500, (2500 + 5000 * e)[:, None], 1.5) * env[:, None]
        air = D.stft_noise(m, mag, r2, win=1024, hop=128, circular=False)
        tt = t_axis(m); f = np.linspace(196, 247, m) if up else np.linspace(247, 196, m)
        low = np.sin(D.osc_phase(f)) * np.sin(np.pi * tt / L)
        save("UI", name, D.level(D.fade(air * 0.3 + low * 0.25), peak=-11))
    h = tone(523.3, 0.6, 0.2, ((1, 1), (2.76, 0.2), (5.4, 0.05)))
    th = np.sin(2 * np.pi * 110 * t_axis(len(h))) * np.exp(-t_axis(len(h)) / 0.05)
    save("UI", "ui_hold_done", D.level(D.fade(soft(h * 0.6 + th * 0.5)), peak=-8))


# ===================================================================== STINGERS / MUSIC
def bell(f, L, rr, decay=3.0, partials=((1, 1), (2.0, 0.45), (2.76, 0.3), (5.4, 0.12), (8.93, 0.05))):
    m = n_of(L); tt = t_axis(m)
    x = sum(g * np.sin(2 * np.pi * f * k * tt + rr.uniform(0, 6)) * np.exp(-tt / (decay / k ** 0.7)) for k, g in partials)
    return x * np.clip(tt / 0.006, 0, 1)


def pad(freqs, L, rr, attack=1.0, release=1.5, detune=0.004, bright=2500):
    m = n_of(L); tt = t_axis(m); x = np.zeros(m)
    for f in freqs:
        for d in (-detune, 0, detune):
            x += D.saw_bl(2 * np.pi * f * (1 + d) * tt + rr.uniform(0, 6), 10, 1.4)
    x = D.filt(x, lambda q: band(q, 40, bright, 1.2))
    return x * D.env_adsr(m, attack, 0.3, 0.9, release)


def gen_stingers():
    print("stingers / music")
    def st(x, name, reverb="hall", wet=0.4, seed=0, pk=-3):
        y = D.space(x, reverb, wet, Rng(800 + seed), stereo=True)
        save("Stingers", name, D.level(D.fade(y, 0.002, 0.4), peak=pk))

    rr = Rng(801); L = 3.2; m = n_of(L); tt = t_axis(m)
    hit = np.sin(D.osc_phase(48 * (1 - 0.4 * np.clip(tt / 0.4, 0, 1)))) * np.exp(-tt / 0.35)
    tin = np.sin(2 * np.pi * 4600 * tt) * np.sin(np.pi * np.clip(tt / L, 0, 1)) ** 2 * 0.06
    swell = D.filt(rr.standard_normal(m), lambda q: band(q, 50, 300)) * np.sin(np.pi * tt / L) * 0.25
    st(hit + tin + swell, "st_downed", wet=0.3, seed=1)

    rr = Rng(802); L = 3.0
    x = pad([146.8, 220.0, 293.7, 370.0], L, rr, attack=1.2, release=1.2, bright=1800)
    br = D.filt(rr.standard_normal(n_of(L)), lambda q: band(q, 800, 5000)) * np.sin(np.pi * t_axis(n_of(L)) / L) ** 2 * 0.15
    st(x * 0.3 + br, "st_revive", wet=0.45, seed=2)

    rr = Rng(803); L = 6.0; m = n_of(L); tt = t_axis(m)
    boom = np.sin(D.osc_phase(42 * (1 - 0.45 * np.clip(tt / 1.5, 0, 1)))) * np.exp(-tt / 1.2)
    cl = pad([55.0, 58.3, 82.4, 87.3], L, rr, attack=0.05, release=3.0, bright=600) * np.exp(-tt / 2.5) * 0.25
    st(boom + cl, "st_death", wet=0.45, seed=3)

    rr = Rng(804); L = 2.6; m = n_of(L); tt = t_axis(m)
    x = np.sin(2 * np.pi * 62 * tt) * np.exp(-tt / 0.25) * 0.8 + pad([110, 116.5], L, rr, 0.3, 1.5, bright=900) * 0.15
    st(D.distance(x, 20), "st_ally_down", wet=0.5, seed=4)

    rr = Rng(805); L = 7.0; m = n_of(L); tt = t_axis(m)
    drone = (np.sin(2 * np.pi * 55 * tt) + np.sin(2 * np.pi * 57.2 * tt)) * 0.5 * D.env_adsr(m, 1.5, 0.5, 0.9, 2.5)
    whine = np.sin(D.osc_phase(2380 * (1 + 0.004 * np.sin(2 * np.pi * 5 * tt)))) * np.clip((tt - 1) / 4, 0, 1) ** 2 * D.env_adsr(m, 0.1, 0.1, 1, 1.5) * 0.05
    hum = np.tanh(3 * np.sin(2 * np.pi * 100 * tt)) * 0.05 * D.env_adsr(m, 2.5, 0.2, 1, 2)
    st(drone + whine + hum, "st_grace_red", wet=0.35, seed=5)

    rr = Rng(806); L = 7.0; x = np.zeros(n_of(L))
    for j, f in enumerate([146.8, 220.0, 261.6, 329.6, 392.0]):     # D A C E G -> soft, bittersweet
        o = n_of(0.18 * j + rr.uniform(0, 0.03)); b = bell(f, L, rr, 3.5) * (0.8 - 0.08 * j)
        x[o:] += b[:len(x) - o]
    x += pad([73.4, 110.0], L, rr, 0.8, 3, bright=700) * 0.12
    st(D.filt(x, lambda q: band(q, 60, 6000)), "st_trial_clear", wet=0.5, seed=6, pk=-4)

    rr = Rng(807); L = 6.5; m = n_of(L); tt = t_axis(m)
    cl = pad([55.0, 58.3, 82.4, 116.5], L, rr, 0.6, 3.0, bright=500) * 0.35
    scrape = D.filt(rr.standard_normal(m), lambda q: band(q, 1200, 5000) * peak(q, 2400, 6, 10)) * np.sin(np.pi * tt / L) ** 3 * 0.05
    st(cl + scrape, "st_trial_fail", wet=0.45, seed=7)

    rr = Rng(808); L = 4.5; m = n_of(L); tt = t_axis(m)
    rev = D.filt(rr.standard_normal(m), lambda q: band(q, 100, 3000)) * np.clip(tt / 1.5, 0, 1) ** 3 * (tt < 1.5) * 0.3
    hit = np.zeros(m); i0 = n_of(1.5); t2 = t_axis(m - i0)
    hit[i0:] = np.sin(D.osc_phase(50 * (1 - 0.3 * np.clip(t2 / 0.6, 0, 1)))) * np.exp(-t2 / 1.0)
    st(rev + hit, "st_trial_start", wet=0.5, seed=8)

    rr = Rng(809); m = n_of(0.6); tt = t_axis(m)
    lub = np.sin(2 * np.pi * 48 * tt) * np.exp(-tt / 0.06)
    t2 = np.maximum(tt - 0.2, 0); dub = np.sin(2 * np.pi * 62 * t2) * np.exp(-t2 / 0.045) * (tt >= 0.2) * 0.75
    x = D.filt(lub + dub, lambda q: band(q, 25, 220))
    save("Stingers", "sfx_heartbeat", D.level(D.fade(x, 0.001, 0.05), peak=-3))

    # title music: a slow, dark drone on D with sparse bells in the miyako-bushi scale (D Eb G A Bb)
    print("  (title music, ~20 s)")
    rr = Rng(810); sec = 64.0; n = n_of(sec); t = t_axis(n)
    drone = np.zeros(n)
    for f, g in [(73.42, 1), (110.0, 0.5), (146.83, 0.35), (220.0, 0.12)]:
        for d in (-0.0025, 0.0025):
            fq = D.loop_freq(f * (1 + d), sec)
            drone += g * D.saw_bl(2 * np.pi * fq * t + rr.uniform(0, 6), 8, 1.6)
    drone = D.filt_circ(drone, lambda q: band(q, 40, 900, 1.5)) * (0.75 + 0.25 * D.slow_mod(n, 0.05, rr))
    wash = stereo_noise(n, lambda q: band(q, 300, 3000, 1.2) * tilt(q, -0.6), rr, 0.9) * (0.5 + 0.5 * D.slow_mod(n, 0.03, rr))[:, None]
    bells = np.zeros(n)
    scale = [293.66, 311.13, 392.0, 440.0, 466.16, 587.33, 622.25]
    tpos = 2.0
    while tpos < sec - 1:
        b = bell(rr.choice(scale), 7.0, rr, 4.0) * rr.uniform(0.4, 0.9)
        i0 = n_of(tpos); seg = np.zeros(n); end = min(n, i0 + len(b)); seg[i0:end] = b[:end - i0]
        if i0 + len(b) > n: seg[:i0 + len(b) - n] += b[end - i0:]
        bells += seg; tpos += rr.uniform(4.5, 9.5)
    bl = np.stack([D.space(bells, "hall", 0.55, Rng(820 + c), circular=True) for c in range(2)], axis=1)
    x = D.to_stereo(D.level(drone, rms=-24)) + D.level(wash, rms=-38) + D.level(bl, rms=-30)
    save("Music", "mus_title_loop", D.level(x, rms=-23), True, "title drone, miyako-bushi bells")


def gen_loop():
    """Drop-in replacements for the loop owner's placeholder sounds (HollowHours.Loop.LoopAudio loads
    Resources/Audio/Loop/<name>): lantern_lit, dawn, redlight_drone (seamless loop), redlight_death, vote."""
    print("loop hooks")
    F = "Resources/Audio/Loop"
    rr = Rng(1001); L = 2.2; m = n_of(L); tt = t_axis(m)
    fw = D.filt(rr.standard_normal(m), lambda q: band(q, 80, 1500)) * np.clip(tt / 0.03, 0, 1) * np.exp(-tt / 0.18)   # paper catching: soft "fwump"
    ticks = np.zeros(m)
    for t0 in D.poisson_times(n_of(0.8), 40, rr):
        ticks[t0:t0 + 30] += rr.standard_normal(30) * np.hanning(30) * rr.uniform(0.05, 0.2)
    chime = sum(bell(f, L, rr, 1.4) * g for f, g in ((1318.5, 0.14), (1975.5, 0.09), (2637.0, 0.05)))
    chime = np.concatenate([np.zeros(n_of(0.12)), chime])[:m]
    save(F, "lantern_lit", D.level(D.space(fw * 0.8 + ticks + chime, "street", 0.3, rr), peak=-3))

    rr = Rng(1002); L = 9.0; m = n_of(L); tt = t_axis(m)
    p = pad([130.8, 196.0, 261.6, 392.0], L, rr, attack=3.0, release=3.5, bright=1400) * 0.25
    birds = np.zeros(m)
    for k in range(5):                         # small birds waking (sparrows): quick chirps
        at = n_of(rr.uniform(2.0, 7.5)); f0 = rr.uniform(3500, 5200); cl = n_of(0.06)
        ch = np.sin(D.osc_phase(np.linspace(f0, f0 * 1.3, cl))) * np.hanning(cl) * 0.05
        if at + cl < m: birds[at:at + cl] += ch

    y = D.space(p + birds, "hall", 0.4, rr, stereo=True)
    crow_f = bank_file("crow_01")
    if crow_f:
        c, _ = D.read_wav(crow_f); c = c * 0.35
        i0 = n_of(3.0); y[i0:i0 + len(c)] += D.pan(c, -0.5)[:max(0, len(y) - i0)]
    save(F, "dawn", D.level(D.fade(y, 0.01, 1.0), peak=-3))

    rr = Rng(1003); sec = 4.0; n = n_of(sec); t = t_axis(n)
    drone = sum(g * np.sin(2 * np.pi * D.loop_freq(f, sec) * t + rr.uniform(0, 6)) for f, g in ((55.0, 1), (57.5, 0.8), (110.0, 0.35), (164.75, 0.15)))
    burn = D.noise_shaped(n, lambda q: band(q, 300, 4000, 1.2) * tilt(q, -0.5), rr) * (0.6 + 0.4 * D.slow_mod(n, 3, rr))
    whine = np.sin(2 * np.pi * D.loop_freq(2250, sec) * t + 0.8 * np.sin(2 * np.pi * D.loop_freq(5, sec) * t)) * 0.03
    buzz = np.tanh(3 * np.sin(2 * np.pi * D.loop_freq(100, sec) * t)) * 0.05
    save(F, "redlight_drone_loop", D.level(drone * 0.6 + burn * 0.08 + whine + buzz, rms=-18), True, "red light drone (renamed redlight_drone on pack)")

    rr = Rng(1004); L = 3.5; m = n_of(L); tt = t_axis(m)
    snap = D.filt(rr.standard_normal(m), lambda q: band(q, 200, 8000)) * np.exp(-tt / 0.05)
    boom = np.sin(D.osc_phase(60 * (1 - 0.5 * np.clip(tt / 0.6, 0, 1)))) * np.exp(-tt / 0.7)
    hiss = D.filt(rr.standard_normal(m), lambda q: band(q, 1500, 9000)) * np.exp(-tt / 1.2) * 0.15
    save(F, "redlight_death", D.level(D.space(snap * 0.5 + boom + hiss, "street", 0.35, rr), peak=-2))

    rr = Rng(1005)
    tok = D.modal(n_of(0.4), [(880, 0.12, 1), (880 * 2.76, 0.05, 0.25), (1320, 0.08, 0.3)], rr)
    save(F, "vote", D.level(D.space(tok, "room", 0.15, rr), peak=-8))


def circ_xfade(x, fade_s):
    """Make a seamless loop from a signal 'fade_s' longer than the loop: the tail is cross-faded into the head."""
    f = n_of(fade_s); n = len(x) - f
    y = x[:n].copy()
    w = np.sin(np.linspace(0, np.pi / 2, f)) ** 2
    y[:f] = x[:f] * w + x[n:n + f] * (1 - w)
    return y


def gen_carpark():
    """Car Park trial sounds keyed by the ids of HollowHours.AI.ProceduralSfx (carpark-logic's placeholders), written
    to Resources/Audio/CarPark/<id> so the trial can load them by name (see docs/coord/INBOX.md)."""
    print("car park")
    F = "Resources/Audio/CarPark"
    rr = Rng(1101)
    # hunter boot: heavy sole on concrete + a little gear rattle
    for i in range(1):
        x = step("concrete", True, rr)
        tt = t_axis(len(x)); x = x + 0.5 * np.sin(2 * np.pi * 52 * tt) * np.exp(-tt / 0.06)
        rat = np.zeros(len(x)); j = n_of(0.03)
        rat[j:j + n_of(0.08)] = D.modal(n_of(0.08), [(2900, 0.02, 1), (4300, 0.015, 0.6)], rr) * 0.08
        save(F, "step", D.level(x + rat, peak=-2))
    # pry bar dragged on concrete
    L = 1.6; m = n_of(L); tt = t_axis(m)
    fr = D.filt(rr.standard_normal(m), lambda q: band(q, 500, 8000)) * (0.4 + 0.6 * D.slow_mod(m, 35, rr, False)) * np.sin(np.pi * tt / L) ** 0.5
    ring = D.conv(fr, D.modal(n_of(0.4), [(1040, 0.2, 1), (2790, 0.12, 0.5), (4410, 0.07, 0.3)], rr))[:m]
    save(F, "scrape", D.level(D.fade(fr * 0.25 + ring * 0.04 * 3), peak=-3))
    # lock-on tell: torch click + visor tap + a low dissonant swell rising
    L = 0.9; m = n_of(L); tt = t_axis(m)
    clk = np.zeros(m); clk[:n_of(0.004)] = D.filt(rr.standard_normal(n_of(0.004)), lambda q: band(q, 1500, 9000))
    sw = (np.sin(D.osc_phase(np.linspace(110, 150, m))) + np.sin(D.osc_phase(np.linspace(116, 160, m)))) * np.clip(tt / 0.6, 0, 1) ** 2 * np.clip((L - tt) / 0.15, 0, 1)
    hi = (np.sin(D.osc_phase(np.linspace(1900, 2300, m))) + 0.7 * np.sin(D.osc_phase(np.linspace(2010, 2450, m)))) * np.clip(tt / 0.7, 0, 1) ** 2 * 0.22 * np.clip((L - tt) / 0.1, 0, 1)
    sw = D.saw_bl(D.osc_phase(np.linspace(220, 300, m)), 12) * np.clip(tt / 0.6, 0, 1) ** 2 * np.clip((L - tt) / 0.15, 0, 1) * 0.5 + sw
    save(F, "lockon", D.level(clk * 0.7 + sw * 0.25 + hi, peak=-3))
    # roar: a breath/growl through a helmet visor
    L = 1.2; m = n_of(L); tt = t_axis(m)
    f0 = 85 * (1 + 0.1 * np.sin(np.pi * tt / L))
    src = D.saw_bl(D.osc_phase(f0), 30, 1.0) * (0.6 + 0.4 * rr.standard_normal(m) * 0.3) + 0.8 * rr.standard_normal(m)
    x = D.filt(src, lambda q: band(q, 70, 2500) * peak(q, 450, 3, 8) * peak(q, 1100, 4, 6))
    x *= np.sin(np.pi * np.clip(tt / L, 0, 1)) ** 0.7
    x = D.filt(x, lambda q: peak(q, 1800, 6, 5))   # visor resonance
    save(F, "roar", D.level(D.fade(x), peak=-3))
    # swing: heavy bar whoosh
    L = 0.45; m = n_of(L)
    def mag(times, f):
        e = np.sin(np.pi * np.clip(times / L, 0, 1)) ** 2
        return band(f[None, :], 120, (300 + 2200 * e)[:, None], 1.6) * e[:, None]
    save(F, "swing", D.level(D.fade(D.stft_noise(m, mag, rr, win=1024, hop=128, circular=False)), peak=-4))
    # hit: blunt strike on a body (no gore): thump + cloth + short metal ring of the bar
    L = 0.5; m = n_of(L); tt = t_axis(m)
    x = 0.45 * np.sin(D.osc_phase(90 * (1 - 0.3 * np.clip(tt / 0.1, 0, 1)))) * np.exp(-tt / 0.06)
    x += 1.2 * D.filt(rr.standard_normal(m), lambda q: band(q, 300, 4000) * peak(q, 1500, 1, 6)) * np.exp(-tt / 0.03)
    x += 0.06 * D.modal(m, [(780, 0.15, 1), (2100, 0.08, 0.5)], rr)
    save(F, "hit", D.level(D.fade(x), peak=-2))
    # impact: an empty can thrown onto concrete — a few bounces
    m = n_of(1.0); x = np.zeros(m); t0 = 0.0; a = 1.0
    for k in range(4):
        j = n_of(t0)
        k_ = D.modal(n_of(0.12), [(rr.uniform(1700, 2100), 0.03, 1), (rr.uniform(3900, 4500), 0.02, 0.6), (rr.uniform(6000, 7000), 0.012, 0.3)], rr)
        k_[:20] += rr.standard_normal(20) * 0.6
        x[j:j + len(k_)] += a * k_[:len(x[j:j + len(k_)])]
        t0 += 0.16 * (0.65 ** k) + 0.04; a *= 0.55
    save(F, "impact", D.level(D.fade(x), peak=-3))
    # glass: a fist/bar knocking a car window (thud of the pane + a small crack tick)
    m = n_of(0.6); tt = t_axis(m)
    x = D.modal(m, [(rr.uniform(600, 700), 0.05, 1), (1350, 0.04, 0.6), (3100, 0.03, 0.4), (5200, 0.015, 0.3)], rr)
    x[:40] += rr.standard_normal(40)
    j = n_of(0.02); x[j:j + 25] += rr.standard_normal(25) * 0.6
    save(F, "glass", D.level(D.fade(x), peak=-3))
    # car alarm (seamless 4 s loop): fast two-tone warble, then rising whoops — through a small horn
    sec = 4.0; m = n_of(sec + 0.1); tt = t_axis(m)
    f = np.where(tt % 4.0 < 2.0, np.where((tt * 8).astype(int) % 2 == 0, 1250.0, 900.0), 650 + 900 * ((tt % 0.5) / 0.5))
    f = D.filt(f - 1000, lambda q: band(q, None, 120, 1)) + 1000
    x = np.sign(np.sin(D.osc_phase(f))) * 0.6 + np.sin(D.osc_phase(f)) * 0.4
    x = D.filt(x, lambda q: band(q, 500, 5000, 1.5) * peak(q, 2400, 2, 5))
    save(F, "alarm_loop", D.level(circ_xfade(x, 0.1), rms=-12), True, "car alarm")
    # rolling shutter rising (seamless 3 s loop): motor, chain, slats clattering
    sec = 3.0; m = n_of(sec + 0.2); tt = t_axis(m)
    motor = sum((1 / h) * np.sin(2 * np.pi * 42 * h * tt + rr.uniform(0, 6)) for h in range(1, 10))
    ticks = np.zeros(m)
    tk = D.poisson_times(m, 70, rr)
    ticks = D.scatter(m, tk, lognormal_amps(rr, len(tk), 0.5), D.modal(n_of(0.05), [(1800, 0.01, 1), (3300, 0.006, 0.5)], rr), circular=False)
    sl = D.poisson_times(m, 9, rr)
    slats = D.scatter(m, sl, lognormal_amps(rr, len(sl), 0.4), D.modal(n_of(0.25), [(310, 0.08, 1), (690, 0.05, 0.6), (1220, 0.03, 0.4)], rr), circular=False)
    x = motor * 0.25 + D.level(ticks, rms=-30) * 2 + D.level(slats, rms=-24) * 2 + 0.1 * D.filt(rr.standard_normal(m), lambda q: band(q, 200, 3000))
    save(F, "shutter_loop", D.level(circ_xfade(x, 0.2), rms=-16), True, "rolling shutter motor")
    # panel chime (fuse accepted): a quiet two-note machine chime
    c = bell(784.0, 1.2, rr, 0.5, ((1, 1), (2.0, 0.15))) + np.concatenate([np.zeros(n_of(0.22)), bell(1046.5, 1.0, rr, 0.6, ((1, 1), (2.0, 0.15)))])[:n_of(1.2)]
    save(F, "chime", D.level(D.fade(c), peak=-4))


def bank_file(name):
    import glob as _g
    f = _g.glob(os.path.join(OUT, "**", name + ".wav"), recursive=True)
    return f[0] if f else None


GROUPS = {"rain": gen_rain, "air": gen_air, "emitters": gen_emitters, "foley": gen_foley, "ui": gen_ui, "stingers": gen_stingers, "loop": gen_loop, "carpark": gen_carpark}


REC = os.path.join(ROOT, "art", "generated", "audio_rec")   # tools/audio/extra_audio.py (recorded layers + wave 3); wins over OUT


def pack():
    """Copy generated clips into the Unity project (git-ignored Art/Audio). Files of the same relative path in
    art/generated/audio_rec (extra_audio.py) replace the synthetic ones."""
    n = 0
    srcs = {}
    for root in (OUT, REC):
        if not os.path.isdir(root):
            continue
        for dp, _, fs in os.walk(root):
            for f in fs:
                if not f.endswith(".wav") or "voice_raw" in dp:
                    continue
                rel = os.path.relpath(os.path.join(dp, f), root).replace("\\", "/")
                if rel.startswith("Resources/"):   # LoopAudio / ProceduralSfx load these by exact id
                    rel = rel.replace("redlight_drone_loop", "redlight_drone").replace("alarm_loop", "alarm").replace("shutter_loop", "shutter")
                srcs[rel] = os.path.join(dp, f)
    for rel, src in srcs.items():
        dst = os.path.join(UNITY, rel)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        if not os.path.exists(dst) or open(dst, "rb").read() != open(src, "rb").read():
            shutil.copyfile(src, dst); n += 1
    print(f"packed {n} changed clips ({len(srcs)} total) -> {UNITY}")


if __name__ == "__main__":
    want = [a for a in sys.argv[1:] if not a.startswith("-")]
    t0 = time.time()
    old = []
    mp = os.path.join(OUT, "manifest.json")
    if want and os.path.exists(mp):
        old = json.load(open(mp, encoding="utf-8"))
    for k, fn in GROUPS.items():
        if not want or any(w in k for w in want):
            fn()
    if old:
        names = {m["file"] for m in MANIFEST}
        MANIFEST[:0] = [m for m in old if m["file"] not in names]
    MANIFEST.sort(key=lambda m: m["file"])
    os.makedirs(OUT, exist_ok=True)
    json.dump(MANIFEST, open(mp, "w", encoding="utf-8"), indent=1)
    if "--no-pack" not in sys.argv:
        pack()
    print(f"done in {time.time() - t0:.0f}s, {len(MANIFEST)} clips")
