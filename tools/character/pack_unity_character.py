"""Copy the built character art and animation files from art/ into the Unity project (git-ignored Art folders).

    python -I tools/character/pack_unity_character.py

Run after build_survivors.py / convert_anims.py, before HollowHours.EditorTools.CharacterBuilder.BuildAll().
  art/character/export/Survivor_NN_<id>.fbx|.json + Survivor_NN_<id>/*.png -> Unity/Assets/HollowHours/Art/Characters/Survivor_NN_<id>/
  art/anim/fbx/*.fbx + art/anim/bvh/manifest.json                        -> Unity/Assets/HollowHours/Art/Animations/Mocap/
  Quaternius UAL1/UAL2 Unity FBX (from art/anim/dl/*.zip)               -> Unity/Assets/HollowHours/Art/Animations/UAL/
Only changed files are copied (size + mtime), so Unity does not re-import untouched assets.
"""
import os, sys, shutil, glob, zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ART = os.path.join(ROOT, "art")
DST = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art")
UAL = [  # (zip in art/anim/dl, member, name in Unity) - read straight from the downloaded zips
    ("UAL1_Standard.zip", "Universal Animation Library[Standard]/Unity/UAL1_Standard.fbx", "UAL1_Standard.fbx"),
    ("UAL2_Standard.zip", "Universal Animation Library 2[Standard]/Unity/UAL2_Standard.fbx", "UAL2_Standard.fbx"),
]
copied = skipped = 0


def put(src, dst):
    global copied, skipped
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    if os.path.exists(dst):
        a, b = os.stat(src), os.stat(dst)
        if a.st_size == b.st_size and int(a.st_mtime) <= int(b.st_mtime):
            skipped += 1
            return
    shutil.copy2(src, dst)
    copied += 1


def main():
    global copied, skipped
    exp = os.path.join(ART, "character", "export")
    fbxs = sorted(glob.glob(os.path.join(exp, "Survivor_*.fbx")))
    if not fbxs:
        sys.exit("no survivors in art/character/export - run build_survivors.py first")
    for fbx in fbxs:
        name = os.path.splitext(os.path.basename(fbx))[0]
        out = os.path.join(DST, "Characters", name)
        put(fbx, os.path.join(out, name + ".fbx"))
        put(os.path.join(exp, name + ".json"), os.path.join(out, name + ".json"))
        for png in glob.glob(os.path.join(exp, name, "*.png")):
            put(png, os.path.join(out, os.path.basename(png)))
    anims = sorted(glob.glob(os.path.join(ART, "anim", "fbx", "*.fbx")))
    if not anims:
        sys.exit("no clips in art/anim/fbx - run prep_mocap.py and convert_anims.py first")
    for fbx in anims:
        put(fbx, os.path.join(DST, "Animations", "Mocap", os.path.basename(fbx)))
    put(os.path.join(ART, "anim", "bvh", "manifest.json"), os.path.join(DST, "Animations", "Mocap", "manifest.json"))
    for zname, member, name in UAL:
        zpath = os.path.join(ART, "anim", "dl", zname)
        if not os.path.exists(zpath):
            sys.exit("missing " + zpath + " - run fetch_character_assets.py --only anims")
        dst = os.path.join(DST, "Animations", "UAL", name)
        with zipfile.ZipFile(zpath) as z:
            info = z.getinfo(member)
            if os.path.exists(dst) and os.path.getsize(dst) == info.file_size:
                skipped += 1
                continue
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            with z.open(info) as fi, open(dst, "wb") as fo:
                shutil.copyfileobj(fi, fo, 1 << 20)
            copied += 1
    print(f"[pack] {len(fbxs)} survivors, {len(anims)} mocap clips, {len(UAL)} UAL files: copied {copied}, unchanged {skipped}")


if __name__ == "__main__":
    main()
