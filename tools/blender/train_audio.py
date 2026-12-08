"""Hollow Hours - Last Train: procedural sound synthesis (owner: train).

Every sound here is synthesised from scratch with numpy (noise, oscillators, envelopes, spectral filters):
no samples, no third-party recordings -> original work, CC0, see docs/CREDITS.md.
Loops are made seamless by shaping noise in the frequency domain over exactly one loop period (circular) and by
choosing tone frequencies that complete an integer number of cycles in the loop.

Run:  python -I tools/blender/train_audio.py      -> art/generated/train/audio/*.wav (44.1 kHz, 16-bit mono)
"""
import os, sys, wave
import numpy as np

SR = 44100
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(ROOT, "art", "generated", "train", "audio")
rng = np.random.default_rng(20261208)


# ------------------------------------------------------------------ helpers
def t_axis(sec):
    return np.arange(int(sec * SR)) / SR


def spectral(n, shape, circular=True, seed=None):
    """White noise of n samples shaped by shape(freqs) -> amplitude. circular = periodic (seamless loop)."""
    r = np.random.default_rng(seed) if seed is not None else rng
    m = n if circular else n * 2
    spec = np.fft.rfft(r.standard_normal(m))
    f = np.fft.rfftfreq(m, 1 / SR)
    spec *= shape(np.maximum(f, 1e-3))
    x = np.fft.irfft(spec, m)[:n]
    return x / (np.std(x) + 1e-9)


def band(f, lo, hi, slope=2.0):
    """Smooth band-pass magnitude."""
    return 1 / (1 + (lo / f) ** (2 * slope)) ** 0.5 / (1 + (f / hi) ** (2 * slope)) ** 0.5


def peak(f, fc, q, gain):
    return 1 + gain / (1 + ((f - fc) / (fc / q)) ** 2)


def filt(x, shape):
    """Linear (non-circular) spectral filter of a one-shot."""
    n = len(x)
    m = 1 << int(np.ceil(np.log2(n * 2)))
    spec = np.fft.rfft(x, m)
    f = np.fft.rfftfreq(m, 1 / SR)
    return np.fft.irfft(spec * shape(np.maximum(f, 1e-3)), m)[:n]


def env_ad(t, a, d, curve=1.0):
    e = np.where(t < a, t / max(a, 1e-4), np.exp(-(t - a) / max(d, 1e-4)))
    return e ** curve


def fade(x, fi=0.005, fo=0.02):
    n = len(x)
    a, b = int(fi * SR), int(fo * SR)
    if a: x[:a] *= np.linspace(0, 1, a)
    if b: x[-b:] *= np.linspace(1, 0, b)
    return x


def lp_slow(n, rate_hz, seed, period=None):
    """Slow random modulation 0..1 (periodic if period samples given)."""
    r = np.random.default_rng(seed)
    if period:
        k = max(2, int(rate_hz * n / SR))
        pts = r.random(k)
        x = np.interp(np.arange(n) / n * k, np.arange(k + 1), np.append(pts, pts[0]))
    else:
        k = max(2, int(rate_hz * n / SR) + 2)
        x = np.interp(np.arange(n) / n * (k - 1), np.arange(k), r.random(k))
    return x


def tone(t, f, phase=0.0):
    return np.sin(2 * np.pi * f * t + phase)


def loop_freq(f, sec):
    """Nearest frequency with a whole number of cycles in 'sec' (seamless loops)."""
    return max(1, round(f * sec)) / sec


def norm(x, peak_db=-1.0):
    p = np.max(np.abs(x)) + 1e-9
    return x / p * 10 ** (peak_db / 20)


def write(name, x, peak_db=-1.0):
    os.makedirs(OUT, exist_ok=True)
    x = norm(np.asarray(x, dtype=np.float64), peak_db)
    pcm = np.clip(x * 32767, -32768, 32767).astype("<i2")
    p = os.path.join(OUT, name + ".wav")
    with wave.open(p, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR)
        w.writeframes(pcm.tobytes())
    print(f"  {name:16s} {len(x) / SR:5.2f}s")


# ------------------------------------------------------------------ loops
def rumble():
    sec = 6.0; n = int(sec * SR); t = t_axis(sec)
    body = spectral(n, lambda f: band(f, 25, 220, 1.5) * f ** -0.6 * peak(f, 62, 3, 3) * peak(f, 118, 4, 2))
    grit = spectral(n, lambda f: band(f, 300, 2400, 1.2) * f ** -0.4)
    hum = 0.25 * tone(t, loop_freq(41, sec)) + 0.12 * tone(t, loop_freq(83, sec))
    mod = 0.75 + 0.25 * lp_slow(n, 2.0, 3, period=True)
    return (body * 0.9 + grit * 0.18 * mod + hum) * mod


def wind():
    sec = 6.0; n = int(sec * SR); t = t_axis(sec)
    w = spectral(n, lambda f: band(f, 180, 3500, 1.3) * f ** -0.5 * peak(f, 900, 2.5, 1.5))
    gust = 0.55 + 0.45 * lp_slow(n, 0.8, 7, period=True)
    whistle = 0.06 * tone(t, loop_freq(1240, sec)) * lp_slow(n, 0.5, 8, period=True)
    return w * gust + whistle


def rain_roof():
    sec = 6.0; n = int(sec * SR)
    hiss = spectral(n, lambda f: band(f, 900, 9000, 1.0) * f ** -0.3) * 0.35
    drops = np.zeros(n)
    k = int(sec * 900)
    pos = rng.integers(0, n, k)
    amp = rng.random(k) ** 3
    np.add.at(drops, pos, amp * rng.choice([-1, 1], k))
    # each drop = short tick on the roof sheet: circular convolution keeps it seamless
    tick_t = np.arange(int(0.012 * SR)) / SR
    tick = np.exp(-tick_t / 0.0018) * np.sin(2 * np.pi * 2600 * tick_t)
    kern = np.zeros(n); kern[:len(tick)] = tick
    drops = np.fft.irfft(np.fft.rfft(drops) * np.fft.rfft(kern), n)
    drum = spectral(n, lambda f: band(f, 60, 400, 1.5)) * 0.12   # the roof drumming low end
    return hiss + drops * 2.2 + drum


def motor():
    """VVVF-ish inverter whine (base pitch; TrainAudio scales pitch with speed)."""
    sec = 4.0; n = int(sec * SR); t = t_axis(sec)
    x = np.zeros(n)
    for k, a in ((1, 1.0), (2, 0.35), (3, 0.5), (5, 0.25), (7, 0.12)):
        x += a * tone(t, loop_freq(310 * k, sec), k)
    carrier = 0.18 * tone(t, loop_freq(1050, sec)) + 0.1 * tone(t, loop_freq(2100, sec))
    noise = spectral(n, lambda f: band(f, 600, 5000, 1.5)) * 0.08
    am = 0.85 + 0.15 * tone(t, loop_freq(6, sec))
    return (x * 0.5 + carrier) * am + noise


def brake_loop():
    sec = 4.0; n = int(sec * SR); t = t_axis(sec)
    fr = spectral(n, lambda f: band(f, 400, 7000, 1.2) * f ** -0.3) * 0.5
    sq = np.zeros(n)
    for f0, a, s in ((2730, 1.0, 11), (4120, 0.6, 12), (5480, 0.3, 13)):
        jit = (lp_slow(n, 3, s, period=True) - 0.5) * 30
        ph = 2 * np.pi * np.cumsum(loop_freq(f0, sec) + jit) / SR
        ph -= np.linspace(0, ph[-1] - round(ph[-1] / (2 * np.pi)) * 2 * np.pi, n)   # close the phase for a seamless loop
        sq += a * np.sin(ph) * (0.4 + 0.6 * lp_slow(n, 1.5, s + 10, period=True))
    grind = spectral(n, lambda f: band(f, 80, 600, 1.5)) * 0.4
    return fr + sq * 0.55 + grind


def tunnel_roar():
    sec = 6.0; n = int(sec * SR)
    # dense broadband roar with comb resonances (reflections off the tunnel walls ~ 7 m)
    comb = lambda f: 1 + 0.6 * np.cos(2 * np.pi * f * 7.0 / 343.0) ** 2
    x = spectral(n, lambda f: band(f, 40, 2500, 1.3) * f ** -0.55 * comb(f))
    return x * (0.8 + 0.2 * lp_slow(n, 1.2, 21, period=True))


# ------------------------------------------------------------------ one-shots
def joint(seed):
    """One wheel over a rail joint: 'ta-tan' is built by TrainAudio scheduling; this is a single hit."""
    r = np.random.default_rng(seed)
    sec = 0.5; t = t_axis(sec)
    thump = tone(t, 58 + r.random() * 14) * env_ad(t, 0.002, 0.07) * 1.0
    knock = filt(r.standard_normal(len(t)), lambda f: band(f, 180, 1800, 1.5)) * env_ad(t, 0.0005, 0.018) * 0.8
    ring = sum(a * tone(t, f) for f, a in ((1310 + r.random() * 90, 0.12), (2470 + r.random() * 150, 0.06))) * env_ad(t, 0.001, 0.09)
    return fade(thump + knock + ring, 0.0005, 0.05)


def chime():
    """Two-note door/announcement chime (original)."""
    sec = 2.4; t = t_axis(sec)
    x = np.zeros(len(t))
    for start, f in ((0.0, 659.25 * 1.5), (0.42, 659.25 * 1.5 * 0.8)):   # B5 -> G5
        tt = np.clip(t - start, 0, None)
        on = (t >= start)
        bell = sum(a * tone(tt, f * k) * np.exp(-tt / d) for k, a, d in ((1, 1.0, 0.9), (2.0, 0.28, 0.35), (3.01, 0.12, 0.18), (4.2, 0.06, 0.1)))
        x += bell * on * env_ad(tt, 0.004, 10)
    return fade(x, 0.001, 0.1)


def klaxon():
    """Harsh countdown alarm buzz (one beat; played once per second)."""
    sec = 0.62; t = t_axis(sec)
    f0 = 520
    saw = sum(np.sin(2 * np.pi * f0 * k * t) / k for k in range(1, 18))
    saw2 = sum(np.sin(2 * np.pi * f0 * 1.26 * k * t) / k for k in range(1, 12))
    x = filt(saw + 0.6 * saw2, lambda f: band(f, 300, 4500, 1.2) * peak(f, 1600, 2, 1.5))
    e = np.clip(t / 0.01, 0, 1) * np.clip((sec - t) / 0.05, 0, 1)
    return np.tanh(x * 1.6) * e


def release():
    """Coupler release: heavy mechanical clunk + latch clank + air hiss."""
    sec = 2.2; t = t_axis(sec)
    thud = tone(t, 46) * env_ad(t, 0.003, 0.16) * 1.2 + tone(t, 92) * env_ad(t, 0.002, 0.08) * 0.5
    hit = filt(rng.standard_normal(len(t)), lambda f: band(f, 120, 2500, 1.3)) * env_ad(t, 0.0005, 0.05)
    clank = sum(a * tone(t, f) * np.exp(-t / d) for f, a, d in ((612, 0.4, 0.35), (1453, 0.25, 0.25), (2371, 0.18, 0.18), (3602, 0.1, 0.12)))
    t2 = np.clip(t - 0.18, 0, None)
    clank2 = sum(a * tone(t2, f) * np.exp(-t2 / d) for f, a, d in ((842, 0.25, 0.2), (1987, 0.15, 0.15))) * (t >= 0.18)
    hiss = filt(rng.standard_normal(len(t)), lambda f: band(f, 1500, 9000, 1.0)) * np.clip((t - 0.12) / 0.06, 0, 1) * np.exp(-np.clip(t - 0.12, 0, None) / 0.6) * 0.45
    return fade(thud + hit + clank * 0.8 + clank2 + hiss, 0.0005, 0.2)


def sparks():
    """Electrical arc: crackle impulses + 50 Hz arc buzz."""
    sec = 1.8; n = int(sec * SR); t = t_axis(sec)
    imp = np.zeros(n)
    k = 260
    pos = (rng.random(k) ** 1.6 * n * 0.9).astype(int)
    np.add.at(imp, pos, rng.random(k) ** 2 * rng.choice([-1, 1], k))
    crack = filt(imp, lambda f: band(f, 1800, 12000, 1.0)) * 4
    buzz = np.tanh(3 * (tone(t, 100) + 0.5 * tone(t, 150) + 0.3 * tone(t, 250))) * filt(rng.standard_normal(n), lambda f: band(f, 2, 30, 1)) * 2
    pop = filt(rng.standard_normal(n), lambda f: band(f, 80, 3000, 1.2)) * env_ad(t, 0.0003, 0.04) * 1.5
    e = np.exp(-t / 0.7)
    return fade((crack + buzz * 0.25 + pop) * e, 0.0003, 0.2)


def sparks_build():
    sec = 0.6; t = t_axis(sec)
    f = 100 + 40 * t / sec
    hum = np.tanh(2.5 * np.sin(2 * np.pi * np.cumsum(f) / SR)) * 0.6 + 0.3 * np.sin(2 * np.pi * np.cumsum(3 * f) / SR)
    fizz = filt(rng.standard_normal(len(t)), lambda f: band(f, 3000, 10000, 1)) * 0.25
    return fade((hum + fizz) * (t / sec) ** 1.5, 0.01, 0.01)


def crash():
    """Train hitting the buffer stop: boom + steel crunch + debris."""
    sec = 4.5; n = int(sec * SR); t = t_axis(sec)
    boom = filt(rng.standard_normal(n), lambda f: band(f, 25, 160, 2)) * env_ad(t, 0.004, 0.55) * 2.5
    sub = tone(t, 34) * env_ad(t, 0.006, 0.6) * 1.5
    crunch = np.zeros(n)
    for i in range(36):
        f = rng.uniform(300, 5200); d = rng.uniform(0.08, 0.9); st = rng.uniform(0, 0.5)
        tt = np.clip(t - st, 0, None)
        crunch += rng.uniform(0.05, 0.25) * np.sin(2 * np.pi * f * tt) * np.exp(-tt / d) * (t >= st)
    tear = filt(rng.standard_normal(n), lambda f: band(f, 400, 6000, 1)) * env_ad(t, 0.01, 0.9) * (0.6 + 0.4 * lp_slow(n, 18, 30))
    debris = np.zeros(n)
    k = 140
    pos = (rng.uniform(0.15, 3.8, k) * SR).astype(int)
    np.add.at(debris, pos, rng.random(k) ** 2 * rng.choice([-1, 1], k))
    debris = filt(debris, lambda f: band(f, 500, 8000, 1)) * 5 * np.exp(-t / 1.6)
    return fade(np.tanh((boom + sub + crunch + tear * 0.7 + debris) * 0.9), 0.001, 0.4)


def stop():
    """Standstill: last brake creak, settle clunk, long air release."""
    sec = 3.4; n = int(sec * SR); t = t_axis(sec)
    creak = sum(a * tone(t, f + 25 * np.sin(2 * np.pi * 3 * t)) for f, a in ((610, 0.5), (1225, 0.25))) * env_ad(t, 0.05, 0.25) * 0.6
    t2 = np.clip(t - 0.35, 0, None)
    settle = (tone(t2, 52) * env_ad(t2, 0.003, 0.18) + filt(rng.standard_normal(n), lambda f: band(f, 100, 1500, 1.5)) * env_ad(t2, 0.001, 0.04)) * (t >= 0.35)
    t3 = np.clip(t - 0.7, 0, None)
    hiss = filt(rng.standard_normal(n), lambda f: band(f, 1200, 9000, 1) * peak(f, 3500, 2, 1)) * (t >= 0.7) * np.clip(t3 / 0.08, 0, 1) * np.exp(-t3 / 1.1) * 0.6
    return fade(creak + settle + hiss, 0.005, 0.3)


def door(opening):
    """Gangway sliding door: roller rumble + end thud (open) / latch (close)."""
    sec = 0.95; n = int(sec * SR); t = t_axis(sec)
    roll = filt(rng.standard_normal(n), lambda f: band(f, 90, 1400, 1.5) * peak(f, 240, 3, 2)) * np.clip(t / 0.05, 0, 1) * np.clip((0.62 - t) / 0.08, 0, 1) * 0.5
    te = np.clip(t - 0.6, 0, None)
    end = (tone(te, 85 if opening else 130) * env_ad(te, 0.002, 0.07) + filt(rng.standard_normal(n), lambda f: band(f, 300, 3000, 1)) * env_ad(te, 0.0005, 0.02) * (0.4 if opening else 0.8)) * (t >= 0.6)
    latch = (sum(a * tone(te, f) * np.exp(-te / 0.05) for f, a in ((2150, 0.2), (3370, 0.1)))) * (t >= 0.6) * (0 if opening else 1)
    return fade(roll + end + latch, 0.003, 0.05)


def main():
    print("synthesising ->", OUT)
    write("tr_rumble_loop", rumble(), -3)
    write("tr_wind_loop", wind(), -3)
    write("tr_rain_roof_loop", rain_roof(), -3)
    write("tr_motor_loop", motor(), -3)
    write("tr_brake_loop", brake_loop(), -3)
    write("tr_tunnel_loop", tunnel_roar(), -3)
    for i in range(4):
        write(f"tr_joint_{i}", joint(100 + i), -2)
    write("tr_chime", chime(), -2)
    write("tr_klaxon", klaxon(), -2)
    write("tr_release", release(), -1)
    write("tr_sparks", sparks(), -1)
    write("tr_sparks_build", sparks_build(), -4)
    write("tr_crash", crash(), -0.5)
    write("tr_stop", stop(), -2)
    write("tr_door_open", door(True), -4)
    write("tr_door_close", door(False), -4)


if __name__ == "__main__":
    main()
