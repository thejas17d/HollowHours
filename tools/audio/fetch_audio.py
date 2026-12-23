"""Hollow Hours — download the licence-clean field recordings the audio library layers in (owner: audio).

Every source is CC0 on OpenGameArt (direct download, no login); each is listed in docs/CREDITS.md.
Downloads go to art/generated/audio_dl/<key>/ (git-ignored). Archives are treated as untrusted data: only audio
members are extracted, flattened to safe file names (no paths), nothing is executed.

Run:  python -I tools/audio/fetch_audio.py            (skips files already present)
Needs: the 'soundfile' module only for decoding later (tools/audio/recorded.py); this script needs only the stdlib
       + 'py7zr' for the two .7z archives (pip install py7zr; skipped with a warning if missing).
"""
import os, re, sys, zipfile, urllib.request, urllib.parse

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
DL = os.path.join(ROOT, "art", "generated", "audio_dl")
OGA = "https://opengameart.org/sites/default/files/"

# key: (page slug, author (OGA user), licence, [file urls])
SOURCES = {
    "rain_gopro":   ("amb-rain-loop-2", "kresiek-the-furry", "CC0", [OGA + "amb_rain2.ogg"]),
    "rain_window":  ("rain-loopable", "ylmir", "CC0", [OGA + "Rain%20OGG.zip"]),
    "storm_wind":   ("storm-arwen-2022", "tsorthan-grove", "CC0", [OGA + "storm_arwen_2022.flac"]),
    "crows":        ("crows-singing", "ignasd", "CC0", [OGA + "Crows.ogg"]),
    "crow_caw":     ("crow-caw", "zeroisnotnull", "CC0", [OGA + "crow_caw.wav"]),
    "steps_subway": ("footsteps-0", "gboxmikefozzy", "CC0", [OGA + f for f in ("01-footstep_0.ogg", "02-footstep.ogg", "03-footstep.ogg", "04-footstep.ogg", "05-footstep.ogg", "06-footstep.ogg")]),
    "steps_wood":   ("steps-in-wood-floor", "mikeask", "CC0", [OGA + "steps%20in%20wood%20floor.wav"]),
    "steps_kdd":    ("different-steps-on-wood-stone-leaves-gravel-and-mud", "tinyworlds", "CC0", [OGA + "%5Bkdd%5DDifferentSteps_0.zip"]),
    "steps_stone":  ("fantozzis-footsteps-grasssand-stone", "qubodup (Fantozzi)", "CC0", [OGA + "Fantozzi-footsteps.7z"]),
    "steps_gear":   ("footsteps-leather-cloth-armor", "haeldb", "CC0 (dual OGA-BY 3.0; used under CC0)", [OGA + "footsteps.zip"]),
    "swish":        ("swishes-sound-pack", "artisticdude", "CC0", [OGA + "swishes.zip"]),
    "metal_hits":   ("metal-impact-sounds", "bmaczero", "CC0", [OGA + f for f in ("bing1.wav", "bong1.wav", "clink1_0.wav", "clink2.wav", "clink3.wav", "thud2.wav", "thud3.wav")]),
    "metal_wood":   ("100-cc0-metal-and-wood-sfx", "rubberduck", "CC0", [OGA + "100-CC0-wood-metal-SFX.zip"]),
    "falls":        ("75-cc0-breaking-falling-hit-sfx", "rubberduck", "CC0", [OGA + "sfx_breaking_and_falling.zip"]),
    "splashes":     ("40-cc0-water-splash-slime-sfx", "rubberduck", "CC0", [OGA + "water-splash-slime-sfx.zip"]),
    "splash_short": ("6-short-water-splashes", "qubodup", "CC0", [OGA + "ezwa-water_splash.7z"]),
    "breath":       ("breathing-tired", "mikeask", "CC0", [OGA + "breathing%20tired.wav"]),
    "heli":         ("helicopter-sfx", "wuxiascrub", "CC0", [OGA + "heli_0.ogg"]),
    "traffic":      ("high-traffic-road-sounds", "ignasd", "CC0", [OGA + "gatve%20Varniu_2.ogg"]),
    "drips":        ("dripping-water-loop", "qubodup", "CC0", [OGA + "atmosbasement.mp3_.flac"]),
    "glass":        ("glass-break", "tinyworlds", "CC0", [OGA + "glass_breaking.wav"]),
}

AUDIO_EXT = (".wav", ".ogg", ".flac", ".mp3")


def safe_name(n):
    n = os.path.basename(n.replace("\\", "/"))
    n = re.sub(r"[^A-Za-z0-9._-]+", "_", n)
    return n[-96:] or "file"


def fetch(url, dest):
    if os.path.exists(dest) and os.path.getsize(dest) > 0:
        return True
    tmp = dest + ".part"
    try:
        with urllib.request.urlopen(url, timeout=60) as r, open(tmp, "wb") as f:
            while True:
                b = r.read(1 << 16)
                if not b:
                    break
                f.write(b)
        os.replace(tmp, dest)
        return True
    except Exception as e:
        print("   FAILED", url, e)
        if os.path.exists(tmp):
            os.remove(tmp)
        return False


def extract(archive, out):
    if archive.endswith(".zip"):
        with zipfile.ZipFile(archive) as z:
            for m in z.infolist():
                if m.is_dir() or not m.filename.lower().endswith(AUDIO_EXT) or "__MACOSX" in m.filename:
                    continue
                if m.file_size > 60 << 20:
                    continue
                with z.open(m) as src, open(os.path.join(out, safe_name(m.filename)), "wb") as dst:
                    dst.write(src.read())
    elif archive.endswith(".7z"):
        try:
            import py7zr
        except ImportError:
            print("   (py7zr missing: skipped", os.path.basename(archive), ")")
            return
        import tempfile, shutil
        tmp = tempfile.mkdtemp(prefix="hh7z_", dir=out)
        try:
            with py7zr.SevenZipFile(archive, "r") as z:
                names = [n for n in z.getnames() if n.lower().endswith(AUDIO_EXT) and ".." not in n and not os.path.isabs(n)]
                z.extract(path=tmp, targets=names)
            for dp, _, fs in os.walk(tmp):
                for f in fs:
                    if f.lower().endswith(AUDIO_EXT):
                        shutil.move(os.path.join(dp, f), os.path.join(out, safe_name(os.path.relpath(os.path.join(dp, f), tmp).replace(os.sep, "_"))))
        finally:
            shutil.rmtree(tmp, ignore_errors=True)


def main():
    os.makedirs(DL, exist_ok=True)
    for key, (slug, author, lic, urls) in SOURCES.items():
        out = os.path.join(DL, key)
        os.makedirs(out, exist_ok=True)
        print(f"{key:13s} {slug} ({author}, {lic})")
        for u in urls:
            name = safe_name(urllib.parse.unquote(u.rsplit("/", 1)[1]))
            dest = os.path.join(out, name)
            if not fetch(u, dest):
                continue
            if name.endswith((".zip", ".7z")):
                arc_dir = os.path.join(out, "x")
                os.makedirs(arc_dir, exist_ok=True)
                if not os.listdir(arc_dir):
                    extract(dest, arc_dir)
        with open(os.path.join(out, "SOURCE.txt"), "w", encoding="utf8") as f:
            f.write(f"https://opengameart.org/content/{slug}\nauthor: {author}\nlicence: {lic}\n")


if __name__ == "__main__":
    main()
