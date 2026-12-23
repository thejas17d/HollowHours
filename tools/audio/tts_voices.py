"""Generate dry placeholder Japanese announcer voice clips for Hollow Hours.

Reads tools/audio/voice_lines.json and writes mono 16-bit WAVs (engine-native
sample rate, peak-normalised to -3 dBFS, ~50 ms of silence at each end) to
art/generated/audio/voice_raw/<id>.wav (final picks) and voice_raw/alt/ (alt takes).
The clips are DRY: no PA / radio / loudspeaker processing is applied here.

Engines (all offline, CPU, onnxruntime / C extensions, no PyTorch):
  * Kokoro-82M v1.0 (hexgrad, Apache-2.0), ONNX export from the kokoro-onnx
    project's GitHub release "model-files-v1.0" (kokoro-v1.0.onnx + voices-v1.0.bin).
    Japanese G2P = misaki.ja (cutlet mode: MeCab/fugashi + unidic-lite -> IPA-ish
    phonemes). Kokoro gets no explicit pitch-accent input; the model infers it.
  * Optional: Open JTalk HTS voice "NIT ATR503 M001" (CC BY 3.0) via
    pyopenjtalk-plus, used only for one alternate take of speaker_00.

Credits required for the shipped game (see the evaluation report):
  Kokoro-82M by hexgrad (Apache-2.0). Japanese voices jf_gongitsune / jf_tebukuro /
  jf_nezumi / jm_kumo were trained on koniwa corpus audio read by TNC (TV Nishi-Nippon)
  announcers, CC BY 3.0. HTS voice NIT ATR503 M001 (c) Nagoya Institute of Technology,
  CC BY 3.0 (only if that alt take is used).

Environment setup (Windows, Git Bash; what this script was run with):
  T=C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/audio/tts      # any folder works
  python -m venv $T/venv314                                   # Python 3.14
  $T/venv314/Scripts/python -m pip install onnxruntime numpy pyopenjtalk-plus \
      fugashi unidic-lite jaconv addict
  # misaki >=0.7.5 declares Python <3.13 but misaki.ja is pure Python and works on 3.14:
  $T/venv314/Scripts/python -m pip install --no-deps --ignore-requires-python misaki==0.9.4
  # (mojimoji has no 3.14 wheel; this script injects a jaconv-based shim for it.)
  mkdir $T/dl_kokoro && cd $T/dl_kokoro
  curl -LO https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.0/kokoro-v1.0.onnx
  curl -LO https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.0/voices-v1.0.bin
  # optional male HTS alt take:
  mkdir $T/dl_hts_m001 && cd $T/dl_hts_m001 && curl -L -o m001.tar.gz \
    "https://downloads.sourceforge.net/project/open-jtalk/HTS%20voice/hts_voice_nitech_jp_atr503_m001-1.05/hts_voice_nitech_jp_atr503_m001-1.05.tar.gz" \
    && tar xzf m001.tar.gz

Run (from anywhere):
  $T/venv314/Scripts/python -X utf8 -I tools/audio/tts_voices.py \
      --kokoro-dir $T/dl_kokoro \
      --hts-voice $T/dl_hts_m001/hts_voice_nitech_jp_atr503_m001-1.05/nitech_jp_atr503_m001.htsvoice
  Options: --only pa_00,speaker_00   --no-alts   --dry-run (print G2P only)
  Before running, make sure no Unity bake holds .locks/unity.lock (the script waits).
  Cost: measured 615 MB peak working set for the full run (17 clips), 6-18 s per Kokoro
  line on a busy 4-thread CPU (HTS < 1 s). Team rule: only run with >= 4 GB RAM free:
    powershell -NoProfile -Command "(Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory/1MB"
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time
import types
import wave

import numpy as np

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
LINES_JSON = os.path.join(ROOT, "tools", "audio", "voice_lines.json")
OUT_DIR = os.path.join(ROOT, "art", "generated", "audio", "voice_raw")
ALT_DIR = os.path.join(OUT_DIR, "alt")
LOCK_DIR = os.path.join(ROOT, ".locks", "unity.lock")

# Final pick per role: (engine, voice, speed).
ROLE_VOICE = {
    "pa": ("kokoro", "jf_alpha", 0.92),
    "alarm": ("kokoro", "jf_tebukuro", 1.08),
    "speaker": ("kokoro", "jm_kumo", 0.85),
    # Ledger: 番頭 the Clerk — polite, unhurried older man through a brass speaking tube (only male Kokoro voice)
    "clerk": ("kokoro", "jm_kumo", 0.8),
    # wave 3: 夜間放送 the night broadcast (director: calm, polite, slightly too pleasant woman = jf_alpha, unhurried —
    # the same voice as the train PA, which is the point), the station PA of the cold open, and the underground mall's
    # PA 館内放送 (Vending: a different, brighter woman's voice)
    "guide": ("kokoro", "jf_alpha", 0.86),
    "station": ("kokoro", "jf_alpha", 0.95),
    "mall": ("kokoro", "jf_nezumi", 0.95),
}
# Alternate takes: line id -> list of (engine, voice, speed, tag).  HTS: speed + half_tone.
ALTS = {
    "pa_00": [
        ("kokoro", "jf_gongitsune", 0.92, "jf_gongitsune"),
        ("kokoro", "jf_tebukuro", 0.92, "jf_tebukuro"),
        ("kokoro", "jf_alpha", 0.85, "jf_alpha_slow"),
    ],
    "speaker_00": [
        ("kokoro", "jm_kumo", 1.0, "jm_kumo_normal"),
        ("kokoro", "jm_kumo", 0.75, "jm_kumo_slow"),
        ("hts", "m001", (0.9, -1.0), "hts_m001"),
    ],
}

KOKORO_SR = 24000
PEAK_DBFS = -3.0
PAD_S = 0.050

# Kokoro v1.0 phoneme vocabulary (from kokoro-onnx config.json / hexgrad config).
KOKORO_VOCAB = json.loads(
    '{";":1,":":2,",":3,".":4,"!":5,"?":6,"\\u2014":9,"\\u2026":10,"\\"":11,"(":12,")":13,"\\u201c":14,'
    '"\\u201d":15," ":16,"\\u0303":17,"\\u02a3":18,"\\u02a5":19,"\\u02a6":20,"\\u02a8":21,"\\u1d5d":22,'
    '"\\uab67":23,"A":24,"I":25,"O":31,"Q":33,"S":35,"T":36,"W":39,"Y":41,"\\u1d4a":42,"a":43,"b":44,'
    '"c":45,"d":46,"e":47,"f":48,"h":50,"i":51,"j":52,"k":53,"l":54,"m":55,"n":56,"o":57,"p":58,"q":59,'
    '"r":60,"s":61,"t":62,"u":63,"v":64,"w":65,"x":66,"y":67,"z":68,"\\u0251":69,"\\u0250":70,"\\u0252":71,'
    '"\\u00e6":72,"\\u03b2":75,"\\u0254":76,"\\u0255":77,"\\u00e7":78,"\\u0256":80,"\\u00f0":81,"\\u02a4":82,'
    '"\\u0259":83,"\\u025a":85,"\\u025b":86,"\\u025c":87,"\\u025f":90,"\\u0261":92,"\\u0265":99,"\\u0268":101,'
    '"\\u026a":102,"\\u029d":103,"\\u026f":110,"\\u0270":111,"\\u014b":112,"\\u0273":113,"\\u0272":114,'
    '"\\u0274":115,"\\u00f8":116,"\\u0278":118,"\\u03b8":119,"\\u0153":120,"\\u0279":123,"\\u027e":125,'
    '"\\u027b":126,"\\u0281":128,"\\u027d":129,"\\u0282":130,"\\u0283":131,"\\u0288":132,"\\u02a7":133,'
    '"\\u028a":135,"\\u028b":136,"\\u028c":138,"\\u0263":139,"\\u0264":140,"\\u03c7":142,"\\u028e":143,'
    '"\\u0292":147,"\\u0294":148,"\\u02c8":156,"\\u02cc":157,"\\u02d0":158,"\\u02b0":162,"\\u02b2":164,'
    '"\\u2193":169,"\\u2192":171,"\\u2197":172,"\\u2198":173,"\\u1d7b":177}'
)


def _install_mojimoji_shim() -> None:
    """misaki.cutlet imports mojimoji (no Python 3.14 wheel); jaconv does the same job."""
    if "mojimoji" in sys.modules:
        return
    try:
        import mojimoji  # noqa: F401
        return
    except ImportError:
        pass
    import jaconv

    m = types.ModuleType("mojimoji")
    m.zen_to_han = lambda t, kana=True, digit=True, ascii=True: jaconv.z2h(t, kana=kana, digit=digit, ascii=ascii)
    m.han_to_zen = lambda t, kana=True, digit=True, ascii=True: jaconv.h2z(t, kana=kana, digit=digit, ascii=ascii)
    sys.modules["mojimoji"] = m


def wait_for_unity_bake() -> None:
    warned = False
    while os.path.isdir(LOCK_DIR):
        owner = os.path.join(LOCK_DIR, "owner.json")
        try:
            with open(owner, encoding="utf-8") as f:
                txt = f.read()
        except OSError:
            txt = ""
        if "bake" not in txt.lower():
            return
        if not warned:
            print("Unity bake in progress (.locks/unity.lock); waiting...", flush=True)
            warned = True
        time.sleep(15)


class Kokoro:
    def __init__(self, model_dir: str, threads: int = 4):
        import onnxruntime as ort

        _install_mojimoji_shim()
        from misaki import ja

        so = ort.SessionOptions()
        so.intra_op_num_threads = threads
        so.inter_op_num_threads = 1
        self.sess = ort.InferenceSession(
            os.path.join(model_dir, "kokoro-v1.0.onnx"), so, providers=["CPUExecutionProvider"]
        )
        self.voices = np.load(os.path.join(model_dir, "voices-v1.0.bin"), allow_pickle=False)
        self.g2p = ja.JAG2P()  # cutlet mode, as used by the reference kokoro KPipeline('j')

    def phonemes(self, text: str) -> str:
        ps, _ = self.g2p(text)
        return ps

    def synth(self, text: str, voice: str, speed: float) -> tuple[np.ndarray, int, str]:
        ps = self.phonemes(text)
        missing = sorted({c for c in ps if c not in KOKORO_VOCAB})
        if missing:
            print(f"  warning: phonemes not in vocab dropped: {missing}")
        toks = [KOKORO_VOCAB[c] for c in ps if c in KOKORO_VOCAB]
        if len(toks) > 510:
            raise ValueError("line too long for one Kokoro pass")
        style = self.voices[voice][len(toks)]
        audio = self.sess.run(
            None,
            {"tokens": np.array([[0, *toks, 0]], np.int64), "style": style, "speed": np.array([speed], np.float32)},
        )[0]
        return np.asarray(audio, np.float64).reshape(-1), KOKORO_SR, ps


class Hts:
    def __init__(self, voice_path: str):
        import pyopenjtalk
        from pyopenjtalk.htsengine import HTSEngine

        self.pj = pyopenjtalk
        self.engine = HTSEngine(voice_path.encode("utf-8"))

    def synth(self, text: str, speed: float, half_tone: float) -> tuple[np.ndarray, int, str]:
        labels = self.pj.extract_fullcontext(text)
        sr = self.engine.get_sampling_frequency()
        self.engine.set_speed(speed)
        self.engine.add_half_tone(half_tone)
        x = self.engine.synthesize(labels) / 32768.0
        return np.asarray(x, np.float64), sr, self.pj.g2p(text, kana=True)


def finish(x: np.ndarray, sr: int) -> tuple[np.ndarray, dict]:
    """Trim leading/trailing silence, pad 50 ms, fade 5 ms, normalise to -3 dBFS peak."""
    if not np.all(np.isfinite(x)):
        raise ValueError("NaN/Inf in synthesis output")
    x = x - np.mean(x)
    frame = max(1, int(sr * 0.010))
    n = len(x) // frame
    rms = np.sqrt(np.mean(x[: n * frame].reshape(n, frame) ** 2, axis=1) + 1e-20)
    db = 20 * np.log10(rms / (np.max(rms) + 1e-20))
    voiced = np.where(db > -40.0)[0]
    start = max(0, voiced[0] * frame - int(0.010 * sr))
    end = min(len(x), (voiced[-1] + 1) * frame + int(0.030 * sr))
    y = x[start:end].copy()
    fade = int(0.005 * sr)
    ramp = np.linspace(0.0, 1.0, fade)
    y[:fade] *= ramp
    y[-fade:] *= ramp[::-1]
    y *= 10 ** (PEAK_DBFS / 20) / np.max(np.abs(y))
    pad = np.zeros(int(PAD_S * sr))
    y = np.concatenate([pad, y, pad])
    # longest internal silence (frames below -40 dB relative) for sanity checks
    quiet = db[voiced[0]: voiced[-1] + 1] <= -40.0
    longest = run = 0
    for q in quiet:
        run = run + 1 if q else 0
        longest = max(longest, run)
    stats = {"dur": len(y) / sr, "longest_gap": longest * frame / sr, "raw_peak": float(np.max(np.abs(x)))}
    return y, stats


def write_wav(path: str, y: np.ndarray, sr: int) -> None:
    pcm = np.clip(np.round(y * 32767.0), -32768, 32767).astype("<i2")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(sr)
        w.writeframes(pcm.tobytes())


def peak_ram_mb() -> int:
    if os.name != "nt":
        import resource

        return resource.getrusage(resource.RUSAGE_SELF).ru_maxrss // 1024
    import ctypes
    import ctypes.wintypes as wt

    class PMC(ctypes.Structure):
        _fields_ = [("cb", wt.DWORD), ("PageFaultCount", wt.DWORD)] + [
            (n, ctypes.c_size_t)
            for n in ("PeakWorkingSetSize", "WorkingSetSize", "QPPP", "QPP", "QPNPP", "QNPP", "PagefileUsage", "PeakPagefileUsage")
        ]

    k32 = ctypes.WinDLL("kernel32")
    k32.GetCurrentProcess.restype = wt.HANDLE
    k32.K32GetProcessMemoryInfo.argtypes = [wt.HANDLE, ctypes.POINTER(PMC), wt.DWORD]
    pmc = PMC()
    pmc.cb = ctypes.sizeof(PMC)
    if not k32.K32GetProcessMemoryInfo(k32.GetCurrentProcess(), ctypes.byref(pmc), pmc.cb):
        return -1
    return pmc.PeakWorkingSetSize // 2**20


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--kokoro-dir", required=True, help="folder with kokoro-v1.0.onnx and voices-v1.0.bin")
    ap.add_argument("--hts-voice", default="", help="path to nitech_jp_atr503_m001.htsvoice (optional alt take)")
    ap.add_argument("--only", default="", help="comma-separated line ids")
    ap.add_argument("--no-alts", action="store_true")
    ap.add_argument("--dry-run", action="store_true", help="print G2P output only")
    ap.add_argument("--threads", type=int, default=4)
    args = ap.parse_args()

    with open(LINES_JSON, encoding="utf-8") as f:
        lines = json.load(f)
    only = {s for s in args.only.split(",") if s}
    if only:
        lines = [L for L in lines if L["id"] in only]

    wait_for_unity_bake()
    kok = Kokoro(args.kokoro_dir, args.threads)
    hts = Hts(args.hts_voice) if (args.hts_voice and not args.no_alts) else None

    jobs = []  # (line, engine, voice, speed, out_path)
    for L in lines:
        eng, voice, speed = ROLE_VOICE[L["role"]]
        jobs.append((L, eng, voice, speed, os.path.join(OUT_DIR, f"{L['id']}.wav")))
        if not args.no_alts:
            for eng2, v2, sp2, tag in ALTS.get(L["id"], []):
                if eng2 == "hts" and hts is None:
                    continue
                jobs.append((L, eng2, v2, sp2, os.path.join(ALT_DIR, f"{L['id']}__{tag}.wav")))

    ok = True
    for L, eng, voice, speed, out in jobs:
        text = L.get("reading") or L["jp"]
        if args.dry_run:
            print(L["id"], eng, voice, "|", text, "->", kok.phonemes(text) if eng == "kokoro" else hts.pj.g2p(text, kana=True))
            continue
        t0 = time.time()
        if eng == "kokoro":
            x, sr, ps = kok.synth(text, voice, speed)
        else:
            x, sr, ps = hts.synth(text, *speed)
        gen = time.time() - t0
        y, st = finish(x, sr)
        write_wav(out, y, sr)
        moras = len(ps.replace(" ", ""))
        flag = ""
        if st["longest_gap"] > 0.8:
            flag += " LONG-GAP"
        if st["dur"] < 0.4 or st["dur"] > 0.25 * moras + 2.0:
            flag += " ODD-DURATION"
        ok &= not flag
        print(
            f"{os.path.relpath(out, OUT_DIR):34s} {eng}:{voice}@{speed} {sr}Hz dur={st['dur']:.2f}s "
            f"gap={st['longest_gap']:.2f}s gen={gen:.1f}s{flag}\n    {text} -> {ps}",
            flush=True,
        )
    print(f"peak RAM (working set): {peak_ram_mb()} MB")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
