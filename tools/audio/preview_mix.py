"""Hollow Hours — listenable previews of the audio library (owner: audio).

Renders short stereo scenes offline (numpy) with roughly the in-game balance, so the sounds can be judged together
without opening Unity:  art/renders/audio/preview_*.wav
  preview_alley.wav      40 s walk down the rainy alley: open rain -> under an awning -> past a vending machine and a
                         neon sign -> back into the rain; wet-asphalt steps with puddles; drips, a crow, a far siren
  preview_carpark.wav    30 s car park deck: room tone, far rain, echoing drips, concrete steps, creak, the loudspeaker
  preview_train.wav      15 s train PA: the train's chime followed by announcements, train-floor steps
  preview_ledger.wav     12 s the Clerk through the speaking tube, wood steps
  preview_footsteps.wav  every surface: 6 walk + 6 run steps
  preview_ui_stingers.wav UI clicks, then every stinger
Run: python -I tools/audio/preview_mix.py
"""
import os, sys, glob, json
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hhdsp as D
from hhdsp import SR, n_of

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
GEN = os.path.join(ROOT, "art", "generated", "audio")
VOICE = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Audio", "Voice")
TRAIN = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art", "Train", "Audio")
OUT = os.path.join(ROOT, "art", "renders", "audio")
rng = np.random.default_rng(5)
_cache = {}


def load(path):
    if path not in _cache:
        x, sr = D.read_wav(path)
        if sr != SR: x = D.resample(x if x.ndim == 1 else x.mean(axis=1), sr, SR)
        _cache[path] = D.to_stereo(x)
    return _cache[path]


def bank(name):
    fs = sorted(glob.glob(os.path.join(GEN, "**", name + "_[0-9][0-9].wav"), recursive=True)) or \
         sorted(glob.glob(os.path.join(GEN, "**", name + ".wav"), recursive=True))
    if not fs: raise FileNotFoundError(name)
    return fs


class Mix:
    def __init__(self, sec):
        self.x = np.zeros((n_of(sec), 2))

    def add(self, sig, at, gain=1.0, pan=0.0):
        sig = D.to_stereo(sig)
        if pan:
            a = (pan + 1) * np.pi / 4
            sig = np.stack([sig[:, 0] * np.cos(a) * 1.414, sig[:, 1] * np.sin(a) * 1.414], axis=1)
        i = n_of(at); n = min(len(sig), len(self.x) - i)
        if n > 0: self.x[i:i + n] += sig[:n] * gain

    def one(self, name, at, gain=1.0, pan=0.0):
        f = bank(name); self.add(load(f[rng.integers(len(f))]), at, gain, pan)

    def loop(self, path, gain_curve):
        """gain_curve(t_seconds_array) -> per-sample gain."""
        s = load(path); n = len(self.x)
        reps = int(np.ceil(n / len(s))) + 1
        start = rng.integers(len(s))
        tiled = np.concatenate([s] * reps)[start:start + n]
        g = gain_curve(np.arange(n) / SR)
        self.x += tiled * g[:, None]

    def save(self, name):
        os.makedirs(OUT, exist_ok=True)
        y = D.level(self.x, peak=-1.0) if np.max(np.abs(self.x)) > 0.89 else self.x
        D.write_wav(os.path.join(OUT, name), y)
        print(f"  {name:28s} {len(y) / SR:5.1f}s rms {D.rms_db(y):6.1f} pk {D.peak_db(y):6.1f}")


def L(name):
    return bank(name)[0]


def steps(m, surface_fn, t0, t1, rate, gain, hard=False):
    t = t0; k = 0
    while t < t1:
        s = surface_fn(t)
        m.one(f"fs_{s}_{'hard' if hard else 'soft'}", t, gain * rng.uniform(0.85, 1.0), pan=0.08 * (1 if k % 2 else -1))
        if k % 2 == 0: m.one("cloth", t, gain * 0.25)
        t += rate * rng.uniform(0.96, 1.04); k += 1


def alley():
    m = Mix(40)
    cover = lambda t: np.clip((t - 13) / 2, 0, 1) * np.clip((25 - t) / 2, 0, 1)    # under an awning 14–24 s
    m.loop(L("amb_rain_open_loop"), lambda t: 0.85 * 0.5 * (1 - 0.7 * cover(t)))
    m.loop(L("amb_rain_covered_loop"), lambda t: 0.8 * 0.5 * (0.3 + 0.7 * cover(t)))
    m.loop(L("amb_rain_awning_loop"), lambda t: 0.65 * 0.5 * cover(t))
    m.loop(L("amb_city_hum_loop"), lambda t: 0.55 * 0.5 + 0 * t)
    m.loop(L("amb_wind_loop"), lambda t: 0.22 * 0.5 + 0 * t)
    near = lambda c, w: (lambda t: 1 / (1 + ((t - c) / w) ** 2))
    m.loop(L("emit_vending_loop"), lambda t: 0.75 * 0.6 * near(18, 3.5)(t))
    m.loop(L("emit_neon_loop"), lambda t: 0.3 * 0.6 * near(30, 2.5)(t))
    m.loop(L("emit_gutter_loop"), lambda t: 0.45 * 0.45 + 0 * t)
    for t in np.arange(1, 40, 2.8): m.one("drip_puddle", t + rng.uniform(0, 2), 0.35, rng.uniform(-0.8, 0.8))
    for t in np.arange(3, 40, 8): m.one("drip_metal", t + rng.uniform(0, 3), 0.22, rng.uniform(-0.8, 0.8))
    for t in (15.5, 19.2, 22.4): m.one("splash_near", t, 0.35, rng.uniform(-0.6, 0.6))
    m.one("crow", 9, 0.35, -0.5); m.one("siren_far", 21, 0.25, 0.4); m.one("can_roll", 33, 0.3, 0.6)
    m.one("vending_clunk", 17, 0.45, 0.3)
    puddle = lambda t: "puddle" if (int(t * 1.7) % 7 == 3) else "asphalt"
    steps(m, puddle, 1.0, 39, 0.52, 0.9)
    m.save("preview_alley.wav")


def carpark():
    m = Mix(30)
    m.loop(L("amb_carpark_room_loop"), lambda t: 0.85 * 0.5 + 0 * t)
    m.loop(L("amb_rain_far_loop"), lambda t: 0.7 * 0.5 + 0 * t)
    m.loop(L("amb_city_hum_loop"), lambda t: 0.35 * 0.5 + 0 * t)
    for t in np.arange(1, 30, 3.5): m.one("cp_drip", t + rng.uniform(0, 2), 0.4, rng.uniform(-0.8, 0.8))
    m.one("cp_creak", 6, 0.35, -0.6); m.one("cp_scrape_far", 22, 0.5, 0.5)
    steps(m, lambda t: "concrete", 2, 12, 0.55, 0.9)
    steps(m, lambda t: "concrete", 23, 29, 0.36, 0.9, hard=True)
    v = os.path.join(VOICE, "speaker_00.wav")
    if os.path.exists(v): m.add(load(v), 13.5, 0.9)
    m.save("preview_carpark.wav")


def train():
    m = Mix(16)
    if os.path.exists(os.path.join(TRAIN, "tr_rumble_loop.wav")):
        m.loop(os.path.join(TRAIN, "tr_rumble_loop.wav"), lambda t: 0.5 + 0 * t)
        m.loop(os.path.join(TRAIN, "tr_rain_roof_loop.wav"), lambda t: 0.3 + 0 * t)
    chime = os.path.join(TRAIN, "tr_chime.wav")
    for at, vid in ((0.5, "pa_00"), (8.0, "alarm_car6")):
        if vid.startswith("pa") and os.path.exists(chime): m.add(load(chime), at, 0.8)
        v = os.path.join(VOICE, vid + ".wav")
        if os.path.exists(v): m.add(load(v), at + (1.45 if vid.startswith("pa") else 0.55), 0.95)
    if os.path.exists(os.path.join(TRAIN, "tr_klaxon.wav")): m.add(load(os.path.join(TRAIN, "tr_klaxon.wav")), 8.0, 0.6)
    steps(m, lambda t: "train", 11, 15.5, 0.5, 0.9)
    m.save("preview_train.wav")


def ledger():
    m = Mix(14)
    m.loop(L("amb_rain_covered_loop"), lambda t: 0.6 * 0.5 + 0 * t)
    m.loop(L("emit_fluoro_loop"), lambda t: 0.18 * 0.5 + 0 * t)
    t = 0.5
    for vid in ("clerk_00", "clerk_03"):
        v = os.path.join(VOICE, vid + ".wav")
        if os.path.exists(v): m.add(load(v), t, 0.95); t += len(load(v)) / SR + 0.6
    steps(m, lambda t: "wood", max(t, 9), 13.5, 0.55, 0.9)
    m.save("preview_ledger.wav")


def footsteps():
    surf = ["asphalt", "puddle", "concrete", "metal", "train", "wood", "tatami"]
    m = Mix(len(surf) * 7.5)
    for i, s in enumerate(surf):
        t0 = i * 7.5
        steps(m, lambda t, s=s: s, t0 + 0.3, t0 + 3.5, 0.55, 0.9)
        steps(m, lambda t, s=s: s, t0 + 4.0, t0 + 6.4, 0.36, 0.9, hard=True)
    m.save("preview_footsteps.wav")


def ui_stingers():
    st = ["st_trial_start", "st_downed", "st_revive", "st_ally_down", "st_death", "st_grace_red", "st_trial_clear", "st_trial_fail"]
    m = Mix(6 + len(st) * 7)
    for i, u in enumerate(["ui_tap", "ui_tap", "ui_toggle", "ui_confirm", "ui_open", "ui_slider", "ui_slider", "ui_slider", "ui_back", "ui_close", "ui_hold_done"]):
        m.one(u, 0.3 + i * 0.5, 1.0)
    for i, s in enumerate(st):
        m.one(s, 6.5 + i * 7, 0.9)
    for k in range(6): m.one("sfx_heartbeat", 13.0 + k * 0.8, 0.8)
    m.save("preview_ui_stingers.wav")


if __name__ == "__main__":
    for f in (alley, carpark, train, ledger, footsteps, ui_stingers):
        f()
