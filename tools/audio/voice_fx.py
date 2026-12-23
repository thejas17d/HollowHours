"""Hollow Hours — voice post-processing (owner: audio).

Takes the dry TTS lines from art/generated/audio/voice_raw/<id>.wav (made by tools/audio/tts_voices.py, see
docs/AUDIO.md) and gives each role its "where is this voice coming from" treatment:

  pa       on-board train announcement: band-limited ceiling speakers (280 Hz–5.2 kHz, presence lift), light drive,
           3 speakers at different distances (comb doubling 0/11/23/37 ms), small-car reverb, speaker hiss + mains hum,
           switch-on/off clicks.
  alarm    automated car warning: harder band (380 Hz–4.2 kHz), more drive, one nearby speaker.
  clerk    Ledger's Clerk through a brass speaking tube: tube resonances, hollow band, small warm room.
  speaker  car-park loudspeaker: narrow horn band (350 Hz–3.4 kHz), heavy drive, crackle/dropouts, hum, big concrete
           reverb and a late slap-back from a far horn, a crackling power-on before the line.

Out: Unity/Assets/HollowHours/Audio/Voice/<id>.wav (22.05 kHz mono 16-bit; tracked, small) and
     art/renders/audio/voice_<id>.wav previews are not needed — the Unity files are the previews.
Run: python -I tools/audio/voice_fx.py [ids...]
"""
import os, sys, json
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hhdsp as D
from hhdsp import SR, Rng, n_of, t_axis, band, peak

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
RAW = os.path.join(ROOT, "art", "generated", "audio", "voice_raw")
OUT = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Audio", "Voice")
OUT_SR = 22050


def delay(x, sec, n_total):
    y = np.zeros(n_total); i = n_of(sec)
    y[i:i + len(x)] = x[:max(0, n_total - i)]
    return y


def click(rr, n, at, amp=0.25, lo=200, hi=5000):
    y = np.zeros(n); w = n_of(0.004)
    if at + w < n:
        y[at:at + w] = D.filt(rr.standard_normal(w) * np.hanning(w), lambda f: band(f, lo, hi)) * amp
        y[at:at + n_of(0.03)] += amp * 0.5 * np.sin(2 * np.pi * 70 * t_axis(n_of(0.03))) * np.exp(-t_axis(n_of(0.03)) / 0.008)
    return y


def drive(x, k):
    x = x / (np.max(np.abs(x)) + 1e-9)
    return np.tanh(k * x) / np.tanh(k)


def pa(x, rr, alarm=False):
    pre, post = (0.18, 0.25) if alarm else (0.32, 0.55)
    n = n_of(pre) + len(x) + n_of(post)
    v = np.zeros(n); v[n_of(pre):n_of(pre) + len(x)] = x
    lo, hi = (380, 4200) if alarm else (280, 5200)
    v = D.filt(v, lambda f: band(f, lo, hi, 2.5) * peak(f, 2600, 1.2, 4 if not alarm else 6) * peak(f, 900, 1.0, -2))
    v = drive(v, 2.6 if alarm else 1.7)
    if alarm:
        y = v + 0.3 * D.filt(delay(v, 0.009, n), lambda f: band(f, None, 3500))
    else:
        y = v + 0.55 * D.filt(delay(v, 0.011, n), lambda f: band(f, None, 4000)) \
            + 0.35 * D.filt(delay(v, 0.023, n), lambda f: band(f, None, 3000)) \
            + 0.2 * D.filt(delay(v, 0.037, n), lambda f: band(f, None, 2400))
    y = D.space(y, "traincar", 0.16 if alarm else 0.2, rr, tail=False)
    hiss = D.filt(rr.standard_normal(n), lambda f: band(f, 1000, 6000)) * 10 ** (-50 / 20)
    hum = np.sin(2 * np.pi * 100 * t_axis(n)) * 10 ** (-56 / 20)
    gate = np.clip(np.minimum(t_axis(n) - (pre - 0.08), (n / SR - 0.05) - t_axis(n)) / 0.01, 0, 1)
    y = D.level(y, peak=-4) + (hiss + hum) * gate
    y += click(rr, n, n_of(pre - 0.08), 0.12) + click(rr, n, n - n_of(0.06), 0.08)
    return y


def loudspeaker(x, rr):
    pre, post = 0.7, 1.6
    n = n_of(pre) + len(x) + n_of(post)
    v = np.zeros(n); v[n_of(pre):n_of(pre) + len(x)] = x
    v = D.filt(v, lambda f: band(f, 350, 3400, 3) * peak(f, 1700, 2, 6))
    v = drive(v, 3.2)
    # crackle: short dropouts and ticks while speaking
    gates = np.ones(n)
    for _ in range(int(len(x) / SR * 3)):
        i = n_of(pre) + rr.integers(0, len(x)); w = n_of(rr.uniform(0.004, 0.02))
        gates[i:i + w] *= rr.uniform(0.2, 0.6)
    v *= D.filt(gates, lambda f: band(f, None, 400))
    ticks = np.zeros(n)
    for t in D.poisson_times(n, 6, rr):
        if t + 40 < n: ticks[t:t + 40] += rr.standard_normal(40) * np.hanning(40) * rr.uniform(0.02, 0.08)
    # power-on: thump + crackling hiss swell
    on = np.zeros(n); t0 = n_of(0.05)
    on[t0:t0 + n_of(0.08)] = 0.5 * np.sin(2 * np.pi * 55 * t_axis(n_of(0.08))) * np.exp(-t_axis(n_of(0.08)) / 0.025)
    hiss = D.filt(rr.standard_normal(n), lambda f: band(f, 600, 5000)) * 10 ** (-40 / 20) * np.clip((t_axis(n) - 0.05) / 0.05, 0, 1) * np.clip((n / SR - 0.1 - t_axis(n)) / 0.2, 0, 1)
    hum = (np.sin(2 * np.pi * 100 * t_axis(n)) + 0.4 * np.sin(2 * np.pi * 200 * t_axis(n))) * 10 ** (-42 / 20)
    y = v + 0.25 * D.filt(delay(v, 0.19, n), lambda f: band(f, 400, 1800))   # far horn
    y = D.space(y, "carpark", 0.38, rr, tail=False)
    return D.level(y, peak=-4) + ticks * 0.3 + on + hiss + hum * np.clip((t_axis(n) - 0.05) / 0.05, 0, 1)


def tube(x, rr):
    """Ledger: the Clerk through a brass speaking tube into a small warm office: tube resonances (~1 m of tube,
    peaks every ~170 Hz), hollow band-limit, a little flutter, a lid click before, small-room reverb."""
    pre, post = 0.35, 0.5
    n = n_of(pre) + len(x) + n_of(post)
    v = np.zeros(n); v[n_of(pre):n_of(pre) + len(x)] = x
    res = lambda f: np.prod([peak(f, 172.0 * k, 9, 4.5 / (1 + 0.12 * k)) for k in range(2, 20)], axis=0)
    v = D.filt(v, lambda f: band(f, 260, 3600, 2.2) * res(f))
    v = drive(v, 1.3)
    v = v + 0.35 * D.filt(delay(v, 0.006, n), lambda f: band(f, None, 2500))   # reflection off the brass mouthpiece
    y = D.space(v, "room", 0.22, rr, tail=False)
    lid = click(rr, n, n_of(0.08), 0.18, 800, 6000)
    return D.level(y, peak=-3) + lid


def broadcast(x, rr):
    """The night broadcast: the city's outdoor loudspeakers (防災無線-style horns on poles). A hard horn band, drive,
    then the same voice from three more horns streets away (0.31 / 0.74 / 1.32 s later, duller and quieter) and a long
    wash off the buildings. Leaves room before the line for the chime that the story plays."""
    pre, post = 0.25, 2.8
    n = n_of(pre) + len(x) + n_of(post)
    v = np.zeros(n); v[n_of(pre):n_of(pre) + len(x)] = x
    v = D.filt(v, lambda f: band(f, 330, 3800, 3) * peak(f, 1500, 1.5, 5) * peak(f, 2900, 2, 3))
    v = drive(v, 2.4)
    y = v.copy()
    for d, g, lp in ((0.31, 0.42, 2600), (0.74, 0.28, 1900), (1.32, 0.16, 1400)):
        y += g * D.filt(delay(v, d, n), lambda f, lp=lp: band(f, 300, lp))
    y = D.space(y, "city", 0.35, rr, tail=False)
    hum = np.sin(2 * np.pi * 100 * t_axis(n)) * 10 ** (-52 / 20) * np.clip((t_axis(n) - 0.05) / 0.1, 0, 1)
    return D.level(y, peak=-3) + hum


def station(x, rr):
    """Station platform PA: ceiling speakers along a platform (several delays), a big hard hall."""
    pre, post = 0.2, 1.8
    n = n_of(pre) + len(x) + n_of(post)
    v = np.zeros(n); v[n_of(pre):n_of(pre) + len(x)] = x
    v = D.filt(v, lambda f: band(f, 300, 5500, 2.5) * peak(f, 2400, 1.2, 4))
    v = drive(v, 1.6)
    y = v + 0.5 * delay(v, 0.028, n) + 0.32 * delay(v, 0.061, n) + 0.2 * delay(v, 0.097, n)
    y = D.space(y, "street", 0.38, rr, tail=False)
    return D.level(y, peak=-3)


def mall(x, rr):
    """Underground mall PA: soft ceiling speakers, a long tiled concourse, mains hum."""
    pre, post = 0.3, 1.4
    n = n_of(pre) + len(x) + n_of(post)
    v = np.zeros(n); v[n_of(pre):n_of(pre) + len(x)] = x
    v = D.filt(v, lambda f: band(f, 260, 6000, 2) * peak(f, 2200, 1, 3))
    v = drive(v, 1.3)
    y = v + 0.4 * delay(v, 0.019, n) + 0.25 * delay(v, 0.043, n)
    y = D.space(y, "carpark", 0.28, rr, tail=False)
    hum = np.sin(2 * np.pi * 100 * t_axis(n)) * 10 ** (-58 / 20)
    return D.level(y, peak=-3) + hum


def main():
    lines = json.load(open(os.path.join(ROOT, "tools", "audio", "voice_lines.json"), encoding="utf-8"))
    want = set(sys.argv[1:])
    os.makedirs(OUT, exist_ok=True)
    for i, l in enumerate(lines):
        if want and l["id"] not in want:
            continue
        src = os.path.join(RAW, l["id"] + ".wav")
        if not os.path.exists(src):
            print(f"  missing raw voice {src} (run tools/audio/tts_voices.py)"); continue
        x, sr = D.read_wav(src)
        if x.ndim == 2: x = x.mean(axis=1)
        x = D.resample(x, sr, SR)
        rr = Rng(900 + i)
        role = l.get("role", "pa")
        fx = {"speaker": loudspeaker, "clerk": tube, "guide": broadcast, "station": station, "mall": mall}.get(role)
        y = fx(x, rr) if fx else pa(x, rr, alarm=(role == "alarm"))
        y = D.level(D.fade(y, 0.002, 0.05), peak=-1.5)
        y = D.resample(y, SR, OUT_SR)
        D.write_wav(os.path.join(OUT, l["id"] + ".wav"), np.clip(y, -1, 1), OUT_SR)
        print(f"  {l['id']:12s} {role:8s} {len(y) / OUT_SR:5.2f}s")


if __name__ == "__main__":
    main()
