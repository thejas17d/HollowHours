"""Install MPFB + the MakeHuman asset packs into an ISOLATED Blender user folder (no change to the
machine's normal Blender preferences, so other owners' Blender runs never load MPFB).

    python -I tools/character/setup_mpfb.py

Result:  art/character/blender_user/                (use as BLENDER_USER_RESOURCES for character runs)
           extensions/user_default/mpfb/             the add-on (from art/character/dl/mpfb-2.0.18.zip)
           extensions/.user/user_default/mpfb/data/  the asset packs (skins, clothes, hair, ...)
Character Blender scripts enable it with addon_utils.enable("bl_ext.user_default.mpfb").
tools/character/blender_char.py runs Blender with that environment (through tools/with_lock.py).
"""
import os, sys, zipfile, glob

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
DL = os.path.join(ROOT, "art", "character", "dl")
USER = os.path.join(ROOT, "art", "character", "blender_user")
ADDON = os.path.join(USER, "extensions", "user_default", "mpfb")
DATA = os.path.join(USER, "extensions", ".user", "user_default", "mpfb", "data")


def safe_extract(zpath, dest):
    with zipfile.ZipFile(zpath) as z:
        for n in z.namelist():
            p = os.path.normpath(os.path.join(dest, n))
            if not p.startswith(os.path.normpath(dest)):
                raise SystemExit(f"unsafe path in {zpath}: {n}")
        z.extractall(dest)


def main():
    mp = os.path.join(DL, "mpfb-2.0.18.zip")
    if not os.path.exists(mp):
        raise SystemExit("run tools/character/fetch_character_assets.py first")
    if not os.path.exists(os.path.join(ADDON, "blender_manifest.toml")):
        os.makedirs(ADDON, exist_ok=True)
        safe_extract(mp, ADDON)
        print("installed MPFB ->", ADDON)
    os.makedirs(DATA, exist_ok=True)
    stamp_dir = os.path.join(DATA, "..", "installed_packs")
    os.makedirs(stamp_dir, exist_ok=True)
    for z in sorted(glob.glob(os.path.join(DL, "*.zip"))):
        name = os.path.basename(z)
        if name.startswith("mpfb-"): continue
        stamp = os.path.join(stamp_dir, name + ".ok")
        if os.path.exists(stamp): continue
        safe_extract(z, DATA)
        open(stamp, "w").close()
        print("pack ->", name)
    print("MPFB ready:", USER)


if __name__ == "__main__":
    main()
