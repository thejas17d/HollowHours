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
  preview_chase.wav      45 s car park hunt with the adaptive score: calm -> the hunter's breathing and steps closing in
                         -> spotted sting, lock-on, chase stems in, a car alarm, a strike, back to search and calm
  preview_score.wav      the four score stems faded in one by one over danger 0 -> 1 -> 0 (as ScorePlayer does)
  preview_story.wav      cold open station, blackout, the night broadcast chime + first lines, phone buzz
  preview_vending.wav    the underground mall PA lines (if voiced)
Clips are taken from the packed Unity set (Unity/Assets/HollowHours/Art/Audio, i.e. the synthetic library with the
recorded/wave-3 layers of extra_audio.py on top).
Run: python -I tools/audio/preview_mix.py
"""
import os, sys, glob, json
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import hhdsp as D
from hhdsp import SR, n_of

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
GEN = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art", "Audio")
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
    surf = ["asphalt", "puddle", "concrete", "metal", "train", "wood", "tatami", "carpet"]
    m = Mix(len(surf) * 7.5)
    for i, s in enumerate(surf):
        t0 = i * 7.5
        steps(m, lambda t, s=s: s, t0 + 0.3, t0 + 3.5, 0.55, 0.9)
        steps(m, lambda t, s=s: s, t0 + 4.0, t0 + 6.4, 0.36, 0.9, hard=True)
    m.save("preview_footsteps.wav")


def ui_stingers():
    st = ["st_trial_start", "st_downed", "st_revive", "st_ally_down", "st_death", "st_grace_red", "st_trial_clear", "st_trial_fail",
          "st_hunter_spotted", "st_lantern_lit", "st_story_reveal", "st_story_hit", "st_story_soft"]
    m = Mix(9 + len(st) * 7)
    for i, u in enumerate(["ui_tap", "ui_tap", "ui_toggle", "ui_confirm", "ui_open", "ui_slider", "ui_slider", "ui_slider", "ui_back", "ui_close", "ui_hold_done", "ui_error", "ui_reveal", "ui_seal"]):
        m.one(u, 0.3 + i * 0.5, 1.0)
    for i, s in enumerate(st):
        m.one(s, 8.5 + i * 7, 0.9)
    for k in range(6): m.one("sfx_heartbeat", 15.0 + k * 0.8, 0.8)
    m.save("preview_ui_stingers.wav")


def smooth(t, a, b):
    x = np.clip((t - a) / (b - a), 0, 1)
    return x * x * (3 - 2 * x)


def score_gains(d):
    """ScorePlayer stem targets for danger d (array)."""
    return {"mus_tension_bed_loop": 0.55 + 0.45 * d, "mus_tension_pulse_loop": smooth(d, 0.22, 0.6),
            "mus_tension_high_loop": smooth(d, 0.5, 0.85), "mus_tension_chase_loop": smooth(d, 0.8, 0.97)}


def score_layer(m, danger, music=0.8, bank_vol=None):
    bank_vol = bank_vol or {"mus_tension_bed_loop": 0.9, "mus_tension_pulse_loop": 0.8, "mus_tension_high_loop": 0.6, "mus_tension_chase_loop": 0.75}
    n = len(m.x); tt = np.arange(n) / SR
    d = danger(tt)
    # rise 1.2/s, fall 0.12/s smoothing like the game
    sm = np.empty(n); v = 0.0; dt = 1 / SR
    for i in range(0, n, 256):
        tgt = d[i]
        v = min(tgt, v + 1.2 * dt * 256) if tgt > v else max(tgt, v - 0.12 * dt * 256)
        sm[i:i + 256] = v
    s0 = None
    for name, g in score_gains(sm).items():
        x = load(L(name)); reps = int(np.ceil(n / len(x))) + 1
        m.x += np.concatenate([x] * reps)[:n] * (g * bank_vol[name] * music)[:, None]
    return sm


def chase():
    m = Mix(45)
    m.loop(L("amb_carpark_room_loop"), lambda t: 0.85 * 0.5 + 0 * t)
    m.loop(L("amb_rain_far_loop"), lambda t: 0.6 * 0.5 + 0 * t)
    m.loop(L("emit_fluoro_loop"), lambda t: 0.2 * 0.5 + 0 * t)
    for t in np.arange(1, 44, 4.0): m.one("cp_drip", t + rng.uniform(0, 2), 0.35, rng.uniform(-0.8, 0.8))
    # hunter distance (m) over time: far, closing, on top of you, losing you
    dist = lambda t: np.interp(t, [0, 8, 16, 18, 26, 30, 36, 45], [30, 22, 10, 7, 3, 4, 14, 28])
    gain = lambda t: 1.0 / (1 + (dist(t) / 3.0) ** 1.4)
    m.loop(L("hunter_breath_calm_loop"), lambda t: 0.75 * gain(t) * (t < 17))
    m.loop(L("hunter_breath_hard_loop"), lambda t: 0.85 * gain(t) * (t >= 17) * (t < 34))
    t = 2.0; k = 0
    while t < 44:
        run = 17 <= t < 33
        m.one("hunter_step_concrete", t, 0.95 * float(gain(t)), pan=0.35)
        if k % 2 == 0: m.one("hunter_gear", t + 0.03, 0.5 * float(gain(t)), pan=0.35)
        t += (0.42 if run else 0.75) * rng.uniform(0.96, 1.04); k += 1
    m.one("hunter_scrape", 14.5, 0.8 * float(gain(14.5)), 0.4)
    m.one("st_hunter_spotted", 17.0, 0.85); m.one("hunter_lockon", 17.2, 0.9 * float(gain(17.2)), 0.3)
    m.one("hunter_bark", 18.0, 0.9 * float(gain(18)), 0.3)
    alarm = load(bank("cp_alarm_loop")[1])
    m.one("cp_alarm_arm", 22.0, 0.5, -0.5)
    for i in range(3): m.add(alarm, 22.32 + i * len(alarm) / SR, 0.45 * (1 if i < 2 else 0.5), -0.5)
    m.one("hunter_swing", 27.0, 1.0, 0.1); m.one("hunter_hit", 27.18, 0.9, 0.1); m.one("bodyfall", 27.3, 0.9)
    m.one("st_downed", 27.5, 0.8)
    m.one("hunter_exhale", 35.0, 0.6 * float(gain(35)), 0.5)
    steps(m, lambda t: "concrete", 1.0, 16.5, 0.55, 0.9)
    steps(m, lambda t: "concrete", 17.3, 27.0, 0.34, 0.95, hard=True)
    danger = lambda t: np.interp(t, [0, 8, 14, 17, 17.01, 27, 30, 36, 45], [0.05, 0.25, 0.5, 0.55, 0.95, 1.0, 0.62, 0.4, 0.2])
    score_layer(m, danger)
    m.save("preview_chase.wav")


def score():
    m = Mix(60)
    score_layer(m, lambda t: np.interp(t, [0, 10, 20, 30, 40, 60], [0.0, 0.3, 0.65, 0.95, 1.0, 0.0]))
    m.save("preview_score.wav")


def story():
    m = Mix(40)
    m.one("story_station", 0.0, 0.9)
    for at, vid in ((3.5, "story_pa_00"), (7.0, "story_pa_01")):
        v = os.path.join(VOICE, vid + ".wav")
        if os.path.exists(v): m.add(load(v), at, 0.9)
    m.one("story_blackout", 13.0, 1.0)
    m.loop(L("amb_rain_open_loop"), lambda t: 0.5 * smooth(t, 18, 21))
    m.one("phone_buzz", 21.0, 0.7, 0.3); m.one("torch_click", 23.0, 0.9, -0.2)
    m.one("broadcast_chime_up", 25.0, 0.85)
    t = 27.6
    for i in range(3):
        v = os.path.join(VOICE, f"story_bc_{i:02d}.wav")
        if os.path.exists(v): m.add(load(v), t, 0.95); t += len(load(v)) / SR - 1.6
    m.save("preview_story.wav")


def vending():
    fs = sorted(glob.glob(os.path.join(VOICE, "mall_*.wav")))
    if not fs: print("  (no mall_* voice clips yet: skip preview_vending)"); return
    m = Mix(sum(len(load(f)) / SR + 0.4 for f in fs) + 1)
    m.loop(L("amb_city_hum_loop"), lambda t: 0.18 * 0.5 + 0 * t)
    t = 0.3
    for f in fs: m.add(load(f), t, 0.9); t += len(load(f)) / SR + 0.4
    m.save("preview_vending.wav")


if __name__ == "__main__":
    only = set(sys.argv[1:])
    for f in (alley, carpark, train, ledger, footsteps, ui_stingers, chase, score, story, vending):
        if not only or f.__name__ in only: f()
