"""Hollow Hours - Last Train: copy generated train art into the Unity project (owner: train).

  python -I tools/blender/train_pack.py
Copies (only when the bytes changed, so Unity doesn't reimport needlessly):
  art/export/train/{Train.fbx, TrainWorld.fbx, train_layout.json, world_kit.json} -> Art/Train/Models/
  art/generated/train/*.png (textures used at runtime)                            -> Art/Train/Textures/
  art/generated/train/audio/*.wav                                                 -> Art/Train/Audio/
Pipeline: train_textures.py -> blender build_train.py -> train_textures.py (window mask) -> blender train_world.py
          -> train_audio.py -> train_pack.py -> Unity HollowHours.EditorTools.LastTrainBuilder.BuildAll
"""
import os, shutil, sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
DST = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art", "Train")
EXP = os.path.join(ROOT, "art", "export", "train")
GEN = os.path.join(ROOT, "art", "generated", "train")

MODELS = ["Train.fbx", "TrainWorld.fbx", "train_layout.json", "world_kit.json"]
TEXTURES = ["train_atlas_diff.png", "train_atlas_emis.png", "train_atlas_mask.png", "moquette_diff.png", "moquette_prio_diff.png",
            "moquette_nrm.png", "floor_diff.png", "wall_diff.png", "stainless_diff.png", "stainless_mask.png", "ballast_diff.png",
            "rain_drops.png", "rain_streaks.png", "winmask.png"]


def copy(src, dst):
    if not os.path.exists(src):
        print("  MISSING", src)
        return False
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    if os.path.exists(dst):
        with open(src, "rb") as a, open(dst, "rb") as b:
            if a.read() == b.read():
                return False
    shutil.copyfile(src, dst)
    print("  ->", os.path.relpath(dst, ROOT))
    return True


def main():
    n = 0
    for f in MODELS:
        n += copy(os.path.join(EXP, f), os.path.join(DST, "Models", f))
    for f in TEXTURES:
        n += copy(os.path.join(GEN, f), os.path.join(DST, "Textures", f))
    ad = os.path.join(GEN, "audio")
    if os.path.isdir(ad):
        for f in sorted(os.listdir(ad)):
            if f.endswith(".wav"):
                n += copy(os.path.join(ad, f), os.path.join(DST, "Audio", f))
    print(f"train_pack: {n} file(s) updated in {os.path.relpath(DST, ROOT)}")


if __name__ == "__main__":
    main()
