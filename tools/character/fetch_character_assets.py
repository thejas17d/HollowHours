"""Download every third-party source used for the survivors (character owner).

    python -I tools/character/fetch_character_assets.py          # all
    python -I tools/character/fetch_character_assets.py --only mpfb,packs,anims,100style,cmu

Everything lands in art/character/dl (MPFB + MakeHuman asset packs) and art/anim/dl (animations).
All sources are free, need no login, and are CC0 / CC-BY (see docs/CREDITS.md):
  * MPFB 2.0.18 Blender extension (GPL-3 tool; its output and the asset packs are CC0 / CC-BY)
    https://extensions.blender.org/add-ons/mpfb/
  * MakeHuman asset packs  https://static.makehumancommunity.org/assets/assetpacks.html
  * Quaternius Universal Animation Library 1 + 2, Standard (free) editions, CC0
    https://quaternius.itch.io/universal-animation-library(-2)   (itch.io "no thanks, just download")
  * 100STYLE locomotion dataset (Ian Mason et al. 2022), CC BY 4.0, https://zenodo.org/records/8127870
    only the needed styles are pulled out of the 1.4 GB zip with HTTP range requests
  * CMU Graphics Lab Motion Capture Database (mocap.cs.cmu.edu), free for any use incl. commercial products
    (ASF skeleton + AMC motion files of the few trials we use)
Already-downloaded files are kept (delete them to re-download).
"""
import os, sys, re, json, hashlib, urllib.request, urllib.parse, http.cookiejar

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
CDL = os.path.join(ROOT, "art", "character", "dl")
ADL = os.path.join(ROOT, "art", "anim", "dl")

MPFB = ("mpfb-2.0.18.zip",
        "https://extensions.blender.org/download/sha256:c075b3e9b94b8e5556a5f03f4653602d02ea306de08126e8f55ed6dee28a2dad/add-on-mpfb-v2.0.18.zip",
        "c075b3e9b94b8e5556a5f03f4653602d02ea306de08126e8f55ed6dee28a2dad")

PACKS = [  # (pack folder, zip stem)
    ("makehuman_system_assets", "makehuman_system_assets_cc0"),
    ("skins01", "skins01_cc0"), ("skins02", "skins02_cc0"),
    ("eyebrows01", "eyebrows01_cc0"), ("eyelashes01", "eyelashes01_cc0"),
    ("system_eye_materials01", "system_eye_materials01_cc0"),
    ("shirts02", "shirts02_ccby"),
    ("pants02", "pants02_ccby"),
    ("shoes01", "shoes01_cc0"), ("shoes02", "shoes02_ccby"),
    ("suits01", "suits01_cc0"),
    ("shirts01", "shirts01_cc0"), ("pants01", "pants01_cc0"), ("hats01", "hats01_cc0"), ("shirts03", "shirts03_ccby"),
    ("hair01", "hair01_cc0"), ("hair03", "hair03_ccby"),
    ("system_hair_materials01", "system_hair_materials01_cc0"),
    ("system_hair_materials02", "system_hair_materials02_cc0"),
]
# functional packs (targets): ARKit-style face units by Mika Suominen, CC0 -> survivor facial blend shapes
FUNCTIONAL = [("faceunits01.zip", "https://files.makehumancommunity.org/functional/faceunits01.zip")]
MIRRORS = ["https://files.makehumancommunity.org/asset_packs", "https://files2.makehumancommunity.org/asset_packs"]

ITCH = [  # (itch user, game slug, file-name filter, output name)
    ("quaternius", "universal-animation-library", "[Standard]", "UAL1_Standard.zip"),
    ("quaternius", "universal-animation-library-2", "[Standard]", "UAL2_Standard.zip"),
]

STYLE100_URL = "https://zenodo.org/records/8127870/files/100STYLE.zip?download=1"
STYLE100_PICK = ["Dataset_List.csv", "Frame_Cuts.csv", "Neutral/", "Crouched/", "InTheDark/",
                 # wave 2: hunter (heavy / tactical walks) and survivor idles
                 "Swat/", "Heavyset/", "Followed/", "Stiff/", "Angry/", "Proud/"]

# CMU trials: subject_trial -> what we use it for
CMU = {
    "111_03": "crawl (hands and knees)", "111_12": "lay down", "111_06": "get up from floor",
    "140_01": "get up face down", "140_03": "get up laying on side", "140_08": "get up from back",
    "139_16": "get up from ground", "69_16": "turn in place", "69_18": "turn in place (other way)",
    "77_01": "looking around", "77_04": "looking around", "79_73": "scared", "142_16": "scared",
    "22_02": "pull up a seated person", "23_01": "pulled up from sitting", "77_08": "investigate on ground (kneel, two hands)",
    "81_07": "pull heavy object", "133_01": "walk crawl", "90_16": "fall on face",
    "07_01": "walk", "07_12": "brisk walk", "08_01": "walk", "16_15": "walk", "16_35": "run/jog", "02_03": "run/jog",
    "09_01": "run", "09_02": "run", "09_12": "walk forward, backward, sideways",
    # wave 2 (hunter + survivor fixes)
    "77_02": "standing", "77_03": "ready stance", "77_05": "look around with flashlight", "77_10": "careful run",
    "77_25": "careful walk and search", "77_26": "careful walk and search", "77_27": "careful walk and search",
    "77_28": "careful walk", "77_34": "creep and pause", "69_17": "turn in place", "69_19": "turn in place (other way)",
    "02_07": "swordplay", "02_08": "swordplay", "02_09": "swordplay", "22_12": "stumbles into B", "90_17": "banana peel slip",
    "139_02": "shifting weight", "139_26": "looking around", "140_06": "idle", "140_07": "idle", "113_21": "standing still",
    "111_28": "standing still", "133_02": "walk crawl", "113_08": "lay down and get up", "16_15": "walk",
}

UA = {"User-Agent": "curl/8.9.0"}


class HttpFile(__import__("io").RawIOBase):
    """Minimal seekable read-only file over HTTP range requests (for zipfile)."""
    def __init__(self, url):
        self.url, self.pos = url, 0
        r = urllib.request.urlopen(urllib.request.Request(url, headers=dict(UA, Range="bytes=0-0")), timeout=60)
        self.size = int(r.headers["Content-Range"].split("/")[1])
    def seekable(self): return True
    def readable(self): return True
    def tell(self): return self.pos
    def seek(self, o, w=0):
        self.pos = o if w == 0 else self.pos + o if w == 1 else self.size + o
        return self.pos
    def read(self, n=-1):
        if n is None or n < 0: n = self.size - self.pos
        n = min(n, self.size - self.pos)
        if n <= 0: return b""
        req = urllib.request.Request(self.url, headers=dict(UA, Range=f"bytes={self.pos}-{self.pos + n - 1}"))
        b = urllib.request.urlopen(req, timeout=120).read()
        self.pos += len(b)
        return b
    def readinto(self, buf):
        d = self.read(len(buf)); buf[:len(d)] = d
        return len(d)


def fetch_100style():
    import zipfile, io
    out = os.path.join(ADL, "100STYLE")
    have = lambda p: os.path.exists(os.path.join(out, ".ok_" + p.strip("/").replace(".", "_"))) or (
        os.path.exists(os.path.join(out, ".ok")) and p in STYLE100_PICK[:5])
    if all(have(p) for p in STYLE100_PICK):
        print("  have 100STYLE subset"); return
    z = zipfile.ZipFile(io.BufferedReader(HttpFile(STYLE100_URL), buffer_size=1 << 20))
    for info in z.infolist():
        n = info.filename
        if n.startswith("__MACOSX") or n.endswith("/"): continue
        rel = n.split("100STYLE/", 1)[-1]
        if not any(rel.startswith(p) for p in STYLE100_PICK): continue
        dst = os.path.normpath(os.path.join(out, rel))
        if not dst.startswith(os.path.normpath(out)): raise SystemExit("bad path " + n)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        if not os.path.exists(dst):
            with z.open(info) as src, open(dst + ".part", "wb") as f:
                f.write(src.read())
            os.replace(dst + ".part", dst)
            print("  got ", rel, info.file_size // 1024, "KB")
    for p in STYLE100_PICK:
        open(os.path.join(out, ".ok_" + p.strip("/").replace(".", "_")), "w").close()


def fetch_cmu():
    out = os.path.join(ADL, "cmu")
    os.makedirs(out, exist_ok=True)
    for trial in CMU:
        subj = trial.split("_")[0]
        s2 = subj.zfill(2)
        fetch(f"http://mocap.cs.cmu.edu/subjects/{s2}/{s2}.asf", os.path.join(out, f"{s2}.asf"))
        fetch(f"http://mocap.cs.cmu.edu/subjects/{s2}/{s2}_{trial.split('_')[1]}.amc", os.path.join(out, f"{s2}_{trial.split('_')[1]}.amc"))


def fetch(url, out, sha=None):
    if os.path.exists(out) and os.path.getsize(out) > 0:
        print("  have", os.path.basename(out)); return
    tmp = out + ".part"
    with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=120) as r, open(tmp, "wb") as f:
        while True:
            b = r.read(1 << 20)
            if not b: break
            f.write(b)
    if sha:
        h = hashlib.sha256(open(tmp, "rb").read()).hexdigest()
        if h != sha: os.remove(tmp); raise SystemExit(f"sha256 mismatch for {out}")
    os.replace(tmp, out)
    print("  got ", os.path.basename(out), os.path.getsize(out) // 1024, "KB")


def itch_download(user, game, filt, out):
    if os.path.exists(out) and os.path.getsize(out) > 0:
        print("  have", os.path.basename(out)); return
    cj = http.cookiejar.CookieJar()
    op = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(cj))
    base = f"https://{user}.itch.io/{game}"
    def get(u, data=None):
        req = urllib.request.Request(u, data=urllib.parse.urlencode(data).encode() if data is not None else None,
                                     headers=dict(UA, **{"X-Requested-With": "XMLHttpRequest"} if data is not None else UA))
        return op.open(req, timeout=60).read().decode("utf-8", "replace")
    tok = lambda html: re.search(r'name="csrf_token" value="([^"]+)"', html).group(1)
    page = get(base)
    dl = json.loads(get(base + "/download_url", {"csrf_token": tok(page)}))["url"]
    dlpage = get(dl)
    t2 = tok(dlpage)
    ups = re.findall(r'data-upload_id="(\d+)".*?title="([^"]+)"', dlpage, re.S)
    for uid, name in ups:
        if filt in name:
            cdn = json.loads(get(f"{base}/file/{uid}?source=game_download&after_download_lightbox=1", {"csrf_token": t2}))["url"]
            fetch(cdn, out)
            return
    raise SystemExit(f"{game}: no upload matching {filt}: {ups}")


def main():
    only = None
    if "--only" in sys.argv: only = set(sys.argv[sys.argv.index("--only") + 1].split(","))
    os.makedirs(CDL, exist_ok=True); os.makedirs(ADL, exist_ok=True)
    if not only or "mpfb" in only:
        print("MPFB extension"); fetch(MPFB[1], os.path.join(CDL, MPFB[0]), MPFB[2])
    if not only or "packs" in only:
        print("MakeHuman asset packs")
        for folder, stem in PACKS:
            out = os.path.join(CDL, stem + ".zip")
            for m in MIRRORS:
                try: fetch(f"{m}/{folder}/{stem}.zip", out); break
                except Exception as e: print("   mirror failed:", m, e)
    if not only or "packs" in only:
        for name, url in FUNCTIONAL:
            fetch(url, os.path.join(CDL, name))
    if only and "ubc" in only:   # evaluation only (docs/CHARACTERS.md): Quaternius Universal Base Characters, CC0
        os.makedirs(os.path.join(ROOT, "art", "character", "dl_eval"), exist_ok=True)
        itch_download("quaternius", "universal-base-characters", "Standard",
                      os.path.join(ROOT, "art", "character", "dl_eval", "UBC_Standard.zip"))
    if not only or "anims" in only:
        print("Animations (Quaternius UAL, CC0)")
        for user, game, filt, out in ITCH:
            itch_download(user, game, filt, os.path.join(ADL, out))
    if not only or "100style" in only:
        print("100STYLE subset (CC BY 4.0)"); fetch_100style()
    if not only or "cmu" in only:
        print("CMU mocap trials"); fetch_cmu()


if __name__ == "__main__":
    main()
