"""Hollow Hours audio — small numpy DSP kit shared by tools/audio/*.py (owner: audio).

Everything is synthesised from scratch (noise, oscillators, modal resonators, convolution with synthetic
impulse responses). No samples. Loops are made seamless by working circularly: noise is shaped in the
frequency domain over exactly one loop period, events are scattered on a circular time line, reverb tails
are convolved circularly (they wrap into the start of the loop), and tones use whole numbers of cycles.

Only numpy is needed. Import from scripts in this folder with:
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import hhdsp as D
"""
import os, wave
import numpy as np

SR = 44100


class Rng:
    """Seeded generator per sound so every clip is reproducible on its own."""
    def __init__(self, seed):
        self.r = np.random.default_rng(seed)

    def __getattr__(self, k):
        return getattr(self.r, k)


def n_of(sec):
    return int(round(sec * SR))


def t_axis(n):
    return np.arange(n) / SR


# ------------------------------------------------------------------ spectral shapes (magnitude vs frequency)
def band(f, lo, hi, slope=2.0):
    """Smooth band-pass magnitude (Butterworth-like, 'slope' ~ order)."""
    f = np.maximum(f, 1e-3)
    a = 1.0 if lo is None else 1 / np.sqrt(1 + (lo / f) ** (2 * slope))
    b = 1.0 if hi is None else 1 / np.sqrt(1 + (f / hi) ** (2 * slope))
    return a * b


def peak(f, fc, q, gain_db):
    """Bell EQ in magnitude (gain_db at fc)."""
    g = 10 ** (gain_db / 20) - 1
    return 1 + g / (1 + ((f - fc) / (fc / q)) ** 2)


def tilt(f, exponent, ref=1000.0):
    return (np.maximum(f, 20) / ref) ** exponent


# ------------------------------------------------------------------ noise
def noise_shaped(n, shape, rng, circular=True):
    """Gaussian noise of n samples with magnitude spectrum shape(f). circular=True -> seamless loop."""
    m = n if circular else n * 2
    spec = np.fft.rfft(rng.standard_normal(m))
    f = np.fft.rfftfreq(m, 1 / SR)
    spec *= shape(np.maximum(f, 1e-3))
    x = np.fft.irfft(spec, m)[:n]
    return x / (np.std(x) + 1e-12)


def stft_noise(n, mag_fn, rng, win=2048, hop=512, circular=True):
    """Time-varying coloured noise. mag_fn(times[F], freqs[B]) -> magnitude[F, B].
    Overlap-add of windowed random-phase frames (circular OLA when circular=True)."""
    F = int(np.ceil(n / hop)) + (0 if circular else win // hop)
    freqs = np.fft.rfftfreq(win, 1 / SR)
    times = (np.arange(F) * hop) / SR
    mag = mag_fn(times, np.maximum(freqs, 1e-3))
    spec = (rng.standard_normal((F, len(freqs))) + 1j * rng.standard_normal((F, len(freqs)))) * mag
    frames = np.fft.irfft(spec, win, axis=1) * np.hanning(win)[None, :]
    total = n if circular else F * hop + win
    out = np.zeros(total + win)
    for k in range(F):
        s = k * hop
        out[s:s + win] += frames[k]
    if circular:
        tail = out[n:]
        out = out[:n]
        out[:len(tail)] += tail[:n] if len(tail) <= n else tail[:n]
        return out / (np.std(out) + 1e-12)
    out = out[:n]
    return out / (np.std(out) + 1e-12)


def slow_mod(n, rate_hz, rng, periodic=True, smooth=True):
    """Smooth random 0..1 modulation (periodic over n if periodic=True)."""
    k = max(2, int(rate_hz * n / SR))
    pts = rng.random(k)
    if periodic:
        xp = np.arange(k + 1); fp = np.append(pts, pts[0])
    else:
        xp = np.arange(k); fp = pts
    x = np.arange(n) / n * (k if periodic else k - 1)
    y = np.interp(x, xp, fp)
    if smooth:  # cosine-ish smoothing between points
        i = np.floor(x).astype(int); fr = x - i
        fr = 0.5 - 0.5 * np.cos(np.pi * fr)
        a = fp[np.clip(i, 0, len(fp) - 1)]; b = fp[np.clip(i + 1, 0, len(fp) - 1)]
        y = a + (b - a) * fr
    return y


# ------------------------------------------------------------------ filters
def filt(x, shape):
    """Zero-phase linear spectral filter for one-shots (zero padded, no wrap)."""
    n = len(x)
    m = 1 << int(np.ceil(np.log2(max(n * 2, 16))))
    spec = np.fft.rfft(x, m)
    f = np.fft.rfftfreq(m, 1 / SR)
    return np.fft.irfft(spec * shape(np.maximum(f, 1e-3)), m)[:n]


def filt_circ(x, shape):
    """Spectral filter on a loop (circular, seamless)."""
    spec = np.fft.rfft(x)
    f = np.fft.rfftfreq(len(x), 1 / SR)
    return np.fft.irfft(spec * shape(np.maximum(f, 1e-3)), len(x))


def onepole_lp(x, fc):
    """Causal one-pole low-pass (time-domain, for short signals / envelopes)."""
    a = np.exp(-2 * np.pi * fc / SR)
    y = np.empty_like(x); acc = 0.0
    for i in range(len(x)):
        acc = (1 - a) * x[i] + a * acc
        y[i] = acc
    return y


def conv(x, k):
    """Linear convolution via FFT (output len = len(x) + len(k) - 1)."""
    n = len(x) + len(k) - 1
    m = 1 << int(np.ceil(np.log2(n)))
    return np.fft.irfft(np.fft.rfft(x, m) * np.fft.rfft(k, m), m)[:n]


def conv_circ(x, k):
    """Circular convolution over len(x) (kernel longer than x is folded)."""
    n = len(x)
    kk = np.zeros(n)
    for s in range(0, len(k), n):
        seg = k[s:s + n]; kk[:len(seg)] += seg
    return np.fft.irfft(np.fft.rfft(x) * np.fft.rfft(kk), n)


# ------------------------------------------------------------------ envelopes / oscillators
def env_ad(t, a, d, curve=1.0):
    e = np.where(t < a, t / max(a, 1e-5), np.exp(-(t - a) / max(d, 1e-5)))
    return np.clip(e, 0, 1) ** curve


def env_adsr(n, a, d, s, r, hold=0.0):
    t = t_axis(n)
    e = np.ones(n) * s
    e[t < a] = t[t < a] / max(a, 1e-5)
    m = (t >= a) & (t < a + d)
    e[m] = 1 - (1 - s) * (t[m] - a) / max(d, 1e-5)
    rel = n / SR - r
    m = t >= rel
    e[m] *= np.clip(1 - (t[m] - rel) / max(r, 1e-5), 0, 1)
    return e


def fade(x, fi=0.003, fo=0.02):
    x = np.array(x, dtype=np.float64)
    a, b = int(fi * SR), int(fo * SR)
    if a: x[:a] *= np.linspace(0, 1, a) [:, None] if x.ndim == 2 else np.linspace(0, 1, a)
    if b: x[-b:] *= np.linspace(1, 0, b)[:, None] if x.ndim == 2 else np.linspace(1, 0, b)
    return x


def loop_freq(f, sec):
    """Nearest frequency with a whole number of cycles in 'sec' (seamless loops)."""
    return max(1, round(f * sec)) / sec


def osc_phase(freq):
    """Phase (radians) of an oscillator with a per-sample frequency array."""
    return 2 * np.pi * np.cumsum(freq) / SR


def saw_bl(phase, harmonics=30, rolloff=1.0):
    """Band-limited-ish sawtooth from a phase array (sum of harmonics)."""
    y = np.zeros_like(phase)
    for h in range(1, harmonics + 1):
        y += np.sin(h * phase) / h ** rolloff
    return y


def modal(n, modes, rng=None, jitter=0.0):
    """Sum of exponentially decaying sinusoids. modes = [(freq, decay_s, amp), ...]."""
    t = t_axis(n); y = np.zeros(n)
    for f, d, a in modes:
        if jitter and rng is not None:
            f *= 1 + rng.uniform(-jitter, jitter)
        if f >= SR / 2 * 0.95:
            continue
        ph = rng.uniform(0, 2 * np.pi) if rng is not None else 0.0
        y += a * np.sin(2 * np.pi * f * t + ph) * np.exp(-t / d)
    return y


def bubble(n, f0, decay, rise, rng=None, click=0.15):
    """Minnaert-like bubble/drop 'plink': sine whose pitch rises (rise = relative rise per decay time)."""
    t = t_axis(n)
    f = f0 * (1 + rise * t / max(decay, 1e-4))
    y = np.sin(osc_phase(f)) * np.exp(-t / decay)
    a = int(0.0006 * SR)
    if a > 1:
        y[:a] *= np.linspace(0, 1, a)
    if click and rng is not None:
        c = int(0.0015 * SR)
        y[:c] += click * rng.standard_normal(c) * np.linspace(1, 0, c)
    return y


def scatter(n, times, amps, kernel, circular=True):
    """Place a kernel at sample positions 'times' with amplitudes 'amps' (FFT convolution)."""
    if circular:
        imp = np.zeros(n)
        np.add.at(imp, np.asarray(times, dtype=np.int64) % n, amps)
        return conv_circ(imp, kernel)
    imp = np.zeros(n)
    tt = np.asarray(times, dtype=np.int64)
    ok = (tt >= 0) & (tt < n)
    np.add.at(imp, tt[ok], np.asarray(amps)[ok])
    return conv(imp, kernel)[:n]


def poisson_times(n, rate, rng):
    """Sample positions of a Poisson process with 'rate' events/s over n samples."""
    k = rng.poisson(rate * n / SR)
    return np.sort(rng.integers(0, n, k))


# ------------------------------------------------------------------ space
def impulse_response(rt60, sec=None, rng=None, pre=0.004, damp_hz=3500, hi_ratio=0.45, early=(), density=1.0,
                     stereo=False, width=0.8):
    """Synthetic room/space impulse response: exponentially decaying noise with faster high-frequency decay,
    plus discrete early reflections [(delay_s, gain), ...]. Returns mono (n,) or stereo (n, 2)."""
    rng = rng or Rng(1)
    sec = sec or rt60 * 1.1 + 0.05
    n = n_of(sec); t = t_axis(n)

    def one(seed_off):
        r = Rng(int(rng.integers(0, 1 << 30)) + seed_off)
        nz = r.standard_normal(n)
        if density < 1.0:
            nz *= (r.random(n) < density) / np.sqrt(max(density, 1e-3))
        lo = filt(nz, lambda f: band(f, None, damp_hz, 1.5))
        hi = nz - lo
        e_lo = 10 ** (-3 * t / rt60); e_hi = 10 ** (-3 * t / max(rt60 * hi_ratio, 0.02))
        tail = lo * e_lo + 0.7 * hi * e_hi
        ramp = np.clip((t - pre) / 0.015, 0, 1)
        tail *= ramp
        y = tail * 0.25
        for d, g in early:
            i = int((d + r.uniform(-0.002, 0.002)) * SR)
            if 0 <= i < n:
                y[i] += g * (1 if r.random() < 0.5 else -1)
        return y

    if not stereo:
        return one(0)
    a, b = one(0), one(17)
    m = (a + b) / 2; s = (a - b) / 2
    return np.stack([m + width * s, m - width * s], axis=1)


SPACES = {
    # rt60, damp, early reflections, wet level
    "alley": dict(rt60=0.9, damp_hz=3200, early=((0.011, 0.5), (0.019, 0.35), (0.034, 0.3), (0.052, 0.2), (0.071, 0.12))),
    "street": dict(rt60=1.6, damp_hz=2600, early=((0.03, 0.35), (0.07, 0.25), (0.13, 0.2), (0.21, 0.12))),
    "city": dict(rt60=3.0, damp_hz=1800, early=((0.12, 0.3), (0.23, 0.25), (0.37, 0.2), (0.55, 0.15), (0.8, 0.1))),
    "carpark": dict(rt60=2.3, damp_hz=3000, early=((0.018, 0.45), (0.041, 0.35), (0.066, 0.3), (0.09, 0.25), (0.14, 0.15))),
    "traincar": dict(rt60=0.45, damp_hz=4000, early=((0.004, 0.5), (0.009, 0.4), (0.016, 0.3), (0.027, 0.2))),
    "room": dict(rt60=0.6, damp_hz=3800, early=((0.006, 0.4), (0.013, 0.3), (0.022, 0.2))),
    "hall": dict(rt60=3.6, damp_hz=2200, early=((0.04, 0.2), (0.09, 0.15))),
}


def space(x, name, wet=0.25, rng=None, stereo=False, tail=True, circular=False):
    """Add a synthetic space to x (mono in). Returns mono or stereo; tail extends the clip unless circular."""
    p = SPACES[name]
    ir = impulse_response(p["rt60"], rng=rng or Rng(hash(name) & 0xffff), damp_hz=p["damp_hz"], early=p["early"], stereo=stereo)
    if circular:
        if stereo:
            return np.stack([x * (1 - wet) + wet * conv_circ(x, ir[:, c]) for c in range(2)], axis=1)
        return x * (1 - wet) + wet * conv_circ(x, ir)
    L = len(x) + (len(ir) if tail else 0)
    pad = np.zeros(L); pad[:len(x)] = x
    if stereo:
        out = np.stack([pad * (1 - wet) + wet * conv(pad, ir[:, c])[:L] for c in range(2)], axis=1)
    else:
        out = pad * (1 - wet) + wet * conv(pad, ir)[:L]
    return out


def distance(x, metres, air=True):
    """Crude distance: air absorption low-pass (more for far) — level is set by the caller."""
    if not air or metres < 5:
        return x
    fc = max(900.0, 16000.0 / (1 + metres / 60.0))
    return filt(x, lambda f: band(f, None, fc, 1.2))


def pan(x, p):
    """Equal-power pan of mono x, p in -1..1 -> (n, 2)."""
    a = (p + 1) * np.pi / 4
    return np.stack([x * np.cos(a), x * np.sin(a)], axis=1)


def to_stereo(x):
    return x if x.ndim == 2 else np.stack([x, x], axis=1)


def ms(m, s, width=1.0):
    return np.stack([m + width * s, m - width * s], axis=1)


# ------------------------------------------------------------------ level / output
def rms_db(x):
    return 20 * np.log10(np.sqrt(np.mean(np.square(x))) + 1e-12)


def peak_db(x):
    return 20 * np.log10(np.max(np.abs(x)) + 1e-12)


def soft_limit(x, ceiling_db=-1.0):
    c = 10 ** (ceiling_db / 20)
    over = np.abs(x) > c * 0.8
    if not np.any(over):
        return x
    k = c * 0.8; head = c - k
    y = x.copy()
    a = np.abs(x[over]) - k
    y[over] = np.sign(x[over]) * (k + head * np.tanh(a / head))
    return y


def level(x, rms=None, peak=-1.0):
    """Scale to an RMS target (dBFS) and keep peaks under 'peak' with a soft limiter; or peak-normalise."""
    x = np.asarray(x, dtype=np.float64)
    if rms is not None:
        x = x * 10 ** ((rms - rms_db(x)) / 20)
        return soft_limit(x, peak)
    return x / (np.max(np.abs(x)) + 1e-12) * 10 ** (peak / 20)


def write_wav(path, x, sr=SR):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    x = np.asarray(x, dtype=np.float64)
    if not np.all(np.isfinite(x)):
        raise ValueError(f"non-finite samples in {path}")
    ch = 1 if x.ndim == 1 else x.shape[1]
    pcm = np.clip(np.round(x * 32767), -32768, 32767).astype("<i2")
    with wave.open(path, "wb") as w:
        w.setnchannels(ch); w.setsampwidth(2); w.setframerate(sr)
        w.writeframes(pcm.tobytes())


def read_wav(path):
    with wave.open(path, "rb") as w:
        ch, sw, sr, n = w.getnchannels(), w.getsampwidth(), w.getframerate(), w.getnframes()
        raw = w.readframes(n)
    if sw == 2:
        x = np.frombuffer(raw, "<i2").astype(np.float64) / 32768
    elif sw == 4:
        x = np.frombuffer(raw, "<i4").astype(np.float64) / 2147483648
    elif sw == 3:
        b = np.frombuffer(raw, np.uint8).reshape(-1, 3)
        v = (b[:, 0].astype(np.int32) | (b[:, 1].astype(np.int32) << 8) | (b[:, 2].astype(np.int32) << 16))
        v = np.where(v >= 1 << 23, v - (1 << 24), v)
        x = v.astype(np.float64) / (1 << 23)
    else:
        x = (np.frombuffer(raw, np.uint8).astype(np.float64) - 128) / 128
    if ch > 1:
        x = x.reshape(-1, ch)
    return x, sr


def resample(x, sr_from, sr_to):
    """FFT resampling (fine for offline voice processing)."""
    if sr_from == sr_to:
        return x
    n = int(round(len(x) * sr_to / sr_from))
    spec = np.fft.rfft(x)
    m = n // 2 + 1
    out = np.zeros(m, dtype=complex)
    k = min(m, len(spec))
    out[:k] = spec[:k]
    return np.fft.irfft(out, n) * (n / len(x))
