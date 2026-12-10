"""VENDING (Glass II) — procedural sound effects (original, numpy synthesis; no samples). Plain Python + numpy:
    python -I tools/blender/build_vending_audio.py
Writes art/generated/vending/audio/vnd_*.wav (16-bit, 44.1 kHz; loops are seamless):
  clunk (can drops into the flap) · coin (¥100 coin in) · beep (button) · hiss (gas leak) · fan (vent loop) · chime (PA)
  shutter (exit shutter rising) · hum (machine compressor loop) · ambience (room tone loop, stereo) · rain (stairwell loop) · cough
"""
import os, wave
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
OUT = os.path.join(ROOT, "art", "generated", "vending", "audio")
SR = 44100
rng = np.random.default_rng(17)

def t_(sec): return np.arange(int(sec * SR)) / SR
def noise(sec): return rng.standard_normal(int(sec * SR))

def band(x, lo, hi, soft=0.25):
    """FFT band-pass with smooth (log-frequency) edges."""
    X = np.fft.rfft(x); f = np.fft.rfftfreq(len(x), 1 / SR) + 1e-3
    lf = np.log2(f)
    m = np.ones_like(f)
    if lo > 0: m *= 1 / (1 + np.exp(-(lf - np.log2(lo)) / soft))
    if hi > 0: m *= 1 / (1 + np.exp((lf - np.log2(hi)) / soft))
    return np.fft.irfft(X * m, len(x))

def env(n, a, d, s=0.0, r=None):
    """Attack (s), exponential decay time-constant d (s) toward sustain level s."""
    t = np.arange(n) / SR
    e = np.minimum(1, t / max(a, 1e-4)) * (s + (1 - s) * np.exp(-np.maximum(0, t - a) / d))
    if r: e *= np.clip((t[-1] - t) / r, 0, 1)
    return e

def partials(sec, freqs, decays, amps):
    t = t_(sec); y = np.zeros_like(t)
    for f, d, a in zip(freqs, decays, amps):
        y += a * np.sin(2 * np.pi * f * t + rng.uniform(0, 6.28)) * np.exp(-t / d)
    return y

def place(y, x, at):
    i = int(at * SR); n = min(len(x), len(y) - i)
    if n > 0: y[i:i + n] += x[:n]
    return y

def loopify(x, fade=0.5):
    """Crossfade the tail into the head so the clip loops without a click."""
    n = int(fade * SR)
    body = x[:-n].copy()
    w = np.linspace(0, 1, n)
    if x.ndim == 1: body[:n] = body[:n] * w + x[-n:] * (1 - w)
    else: body[:n] = body[:n] * w[:, None] + x[-n:] * (1 - w[:, None])
    return body

def norm(x, peak=0.89):
    m = np.max(np.abs(x)) + 1e-9
    return x * (peak / m)

def save(name, x, peak=0.89):
    x = norm(x, peak)
    os.makedirs(OUT, exist_ok=True)
    ch = 1 if x.ndim == 1 else x.shape[1]
    data = (np.clip(x, -1, 1) * 32767).astype("<i2")
    with wave.open(os.path.join(OUT, f"vnd_{name}.wav"), "wb") as w:
        w.setnchannels(ch); w.setsampwidth(2); w.setframerate(SR); w.writeframes(data.tobytes())
    print(f"  vnd_{name}.wav {len(x) / SR:.2f}s ch={ch}")

# ---------------------------------------------------------------- one-shots
def clunk():
    sec = 0.8; y = np.zeros(int(sec * SR))
    def hit(level, ring):
        n = int(0.5 * SR)
        thud = band(noise(0.5), 40, 260) * env(n, 0.002, 0.045)
        body = partials(0.5, [168, 233, 410], [0.08, 0.06, 0.05], [0.6, 0.4, 0.25])
        tin = partials(0.5, [930, 1460, 2240, 3170], [0.12, 0.09, 0.07, 0.05], [0.25, 0.2, 0.14, 0.08]) * ring
        return level * (1.6 * thud + body + tin)
    place(y, hit(1.0, 1.0), 0.0); place(y, hit(0.32, 0.7), 0.13); place(y, hit(0.12, 0.5), 0.21)
    return y

def coin():
    sec = 0.6; y = np.zeros(int(sec * SR))
    clink = partials(0.4, [3150, 4870, 6120, 7480], [0.09, 0.07, 0.05, 0.04], [0.5, 0.35, 0.25, 0.15])
    place(y, clink, 0.0)
    roll = band(noise(0.18), 2500, 7000) * env(int(0.18 * SR), 0.01, 0.08) * (0.5 + 0.5 * np.sin(2 * np.pi * 38 * t_(0.18)))
    place(y, 0.25 * roll, 0.05)
    drop = band(noise(0.2), 150, 1800) * env(int(0.2 * SR), 0.001, 0.03)
    place(y, 0.6 * drop + 0.2 * partials(0.2, [1900, 2650], [0.05, 0.04], [0.5, 0.3]), 0.2)
    return y

def beep():
    t = t_(0.16)
    s = np.sin(2 * np.pi * 1320 * t) + 0.25 * np.sin(2 * np.pi * 2640 * t)
    return s * env(len(t), 0.004, 1.0, 1.0, r=0.02)

def hiss():
    sec = 3.2; n = int(sec * SR)
    x = band(noise(sec), 1800, 9000, 0.3) * 0.8 + band(noise(sec), 400, 1600) * 0.25
    flutter = 0.75 + 0.25 * band(noise(sec), 2, 9, 0.5) / 0.05
    e = np.minimum(1, t_(sec) / 0.04) * np.clip((sec - t_(sec)) / 1.2, 0, 1)
    pop = band(noise(0.08), 300, 3000) * env(int(0.08 * SR), 0.001, 0.015)
    y = x * np.clip(flutter, 0.4, 1.2) * e
    return place(y, 2.0 * pop, 0.0)

def chime():
    # two-tone PA chime (an original pair of notes: B4 → G4 with soft bell harmonics)
    sec = 2.2; y = np.zeros(int(sec * SR))
    def bell(f):
        return partials(1.6, [f, f * 2.0, f * 3.01, f * 4.2], [0.9, 0.5, 0.3, 0.2], [1, 0.35, 0.12, 0.06]) * env(int(1.6 * SR), 0.006, 10)
    place(y, bell(493.9), 0.0); place(y, bell(392.0) * 0.95, 0.55)
    return y

def shutter():
    sec = 4.8; t = t_(sec)
    rattle_rate = 15 + 3 * np.sin(2 * np.pi * 0.4 * t)
    phase = np.cumsum(rattle_rate) / SR
    clicks = (np.sin(2 * np.pi * phase) > 0.92).astype(float)
    clicks = band(clicks * noise(sec), 400, 5000) * 2.0
    metal = band(noise(sec), 600, 2600) * 0.25
    motor = (np.sin(2 * np.pi * 96 * t) + 0.4 * np.sin(2 * np.pi * 192 * t)) * 0.18
    e = np.minimum(1, t / 0.3) * np.clip((sec - t) / 0.4, 0, 1)
    clank = band(noise(0.3), 80, 1200) * env(int(0.3 * SR), 0.001, 0.06)
    y = (clicks + metal + motor) * e
    place(y, 1.5 * clank, sec - 0.35)
    return y

def cough():
    sec = 1.0; y = np.zeros(int(sec * SR))
    def burst(dur, f1, f2, lvl):
        n = int(dur * SR); x = noise(dur)
        x = band(x, f1 * 0.7, f1 * 1.4, 0.2) + 0.6 * band(x, f2 * 0.8, f2 * 1.25, 0.2) + 0.25 * band(x, 120, 400)
        return lvl * x * env(n, 0.008, dur * 0.35)
    place(y, burst(0.28, 620, 1450, 1.0), 0.0); place(y, burst(0.22, 560, 1300, 0.7), 0.36)
    return y

# ---------------------------------------------------------------- loops
def hum():
    sec = 6.5; t = t_(sec)
    f0 = 50 * (1 + 0.002 * np.sin(2 * np.pi * 0.23 * t))
    ph = 2 * np.pi * np.cumsum(f0) / SR
    y = 0.5 * np.sin(ph) + 0.3 * np.sin(2 * ph) + 0.18 * np.sin(3 * ph + 0.4) + 0.06 * np.sin(6 * ph)
    y += 0.08 * band(noise(sec), 200, 3000) + 0.05 * np.sin(2 * np.pi * 7400 * t) * 0.1   # fluorescent whine, faint
    y *= 0.85 + 0.15 * np.sin(2 * np.pi * 0.31 * t)
    return loopify(y, 0.5)

def fan():
    sec = 6.5; t = t_(sec)
    rumble = band(noise(sec), 30, 380) * 1.2
    blade = band(noise(sec), 200, 2200) * (0.6 + 0.4 * np.sin(2 * np.pi * 23 * t)) * 0.5
    whir = 0.15 * np.sin(2 * np.pi * 115 * t) + 0.08 * np.sin(2 * np.pi * 230 * t)
    return loopify(rumble + blade + whir, 0.5)

def rain():
    sec = 8.5; n = int(sec * SR)
    base = band(noise(sec), 500, 9000, 0.4) * 0.6 + band(noise(sec), 80, 500) * 0.35
    y = base.copy()
    for _ in range(int(sec * 22)):   # drops hitting the stair edges
        f = rng.uniform(1400, 4200)
        d = partials(0.06, [f, f * 1.6], [0.012, 0.008], [1, 0.4]) * rng.uniform(0.1, 0.5)
        place(y, d, rng.uniform(0, sec - 0.07))
    return loopify(y, 0.5)

def ambience():
    sec = 14.5; n = int(sec * SR)
    out = np.zeros((n, 2))
    for c in range(2):
        tone = band(noise(sec), 25, 160) * 0.9 + band(noise(sec), 160, 900) * 0.18      # the city above, through concrete
        distant_rain = band(noise(sec), 1500, 7000, 0.5) * 0.12
        y = tone + distant_rain
        for _ in range(9):   # drips into puddles: a plink and a soft splash
            at = rng.uniform(0, sec - 0.3); f = rng.uniform(900, 2100)
            plink = partials(0.25, [f, f * 2.2], [0.05, 0.03], [1, 0.3]) * np.exp(-t_(0.25) * 6) * rng.uniform(0.25, 0.6)
            place(y, plink, at)
        out[:, c] = y
    return loopify(out, 0.7)

if __name__ == "__main__":
    print("vending audio ->", OUT)
    save("clunk", clunk()); save("coin", coin(), 0.7); save("beep", beep(), 0.45); save("hiss", hiss(), 0.8)
    save("chime", chime(), 0.75); save("shutter", shutter(), 0.85); save("cough", cough(), 0.8)
    save("hum", hum(), 0.5); save("fan", fan(), 0.7); save("rain", rain(), 0.6); save("ambience", ambience(), 0.45)
