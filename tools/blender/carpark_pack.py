"""Hollow Hours - Car Park: copy the generated car park art into the Unity project (owner: carpark-art).

  python -I tools/blender/carpark_pack.py
Copies (only when the bytes changed, so Unity doesn't reimport needlessly):
  art/export/carpark/{CarPark.fbx, CarPark_Cars.fbx, carpark_layout.json}       -> Art/CarPark/Models/
  art/generated/carpark/cp_*.png                                                 -> Art/CarPark/Textures/
  art/textures/{garage_floor, concrete_slab_wall} (Poly Haven, CC0) diff + normal -> Art/CarPark/Textures/
  + a WetLit mask per set (R metallic 0, G AO, B porosity, A dry smoothness), 1024^2
Pipeline: carpark_textures.py -> blender build_carpark.py -- --export -> carpark_pack.py
          -> Unity HollowHours.EditorTools.CarParkBuilder.BuildAll
"""
import json, os, shutil

import numpy as np
from PIL import Image

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
DST = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "Art", "CarPark")
EXP = os.path.join(ROOT, "art", "export", "carpark")
GEN = os.path.join(ROOT, "art", "generated", "carpark")
TEX = os.path.join(ROOT, "art", "textures")

MODELS = ["CarPark.fbx", "CarPark_Cars.fbx"]
TEXTURES = ["cp_atlas_diff.png", "cp_atlas_emis.png", "cp_atlas_mask.png", "cp_car_diff.png", "cp_car_emis.png", "cp_car_mask.png",
            "cp_palette_diff.png", "cp_palette_mask.png", "cp_palette_emis.png", "cp_decals_diff.png", "cp_mesh.png"]
PH_SETS = {"garage_floor": 0.6, "concrete_slab_wall": 0.7}   # Poly Haven set -> porosity (matches carpark_common MATDEF)


def same(a, b):
    if not os.path.exists(b) or os.path.getsize(a) != os.path.getsize(b):
        return False
    with open(a, "rb") as fa, open(b, "rb") as fb:
        return fa.read() == fb.read()


def copy(src, dst):
    if not os.path.exists(src):
        print("  MISSING", os.path.relpath(src, ROOT))
        return 0
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    if same(src, dst):
        return 0
    shutil.copyfile(src, dst)
    print("  ->", os.path.relpath(dst, ROOT))
    return 1


def ph_mask(name, porosity, out):
    """WetLit mask from Poly Haven roughness + AO: R metallic 0, G AO, B porosity, A dry smoothness."""
    src = os.path.join(TEX, name)
    rough = np.asarray(Image.open(os.path.join(src, f"{name}_rough.jpg")).convert("L"), np.float32) / 255
    ao_p = os.path.join(src, f"{name}_ao.jpg")
    ao = np.asarray(Image.open(ao_p).convert("L"), np.float32) / 255 if os.path.exists(ao_p) else np.ones_like(rough)
    # garage floors are sealed and scuffed: keep a little dry sheen; the shader adds the rain wetness
    smooth = np.clip((1 - rough) * 1.05, 0, 0.75)
    rgba = np.stack([np.zeros_like(rough), ao, np.full_like(rough, porosity), smooth], -1)
    img = Image.fromarray((rgba * 255 + 0.5).astype(np.uint8), "RGBA").resize((1024, 1024), Image.LANCZOS)
    tmp = out + ".tmp.png"
    img.save(tmp)
    if same(tmp, out):
        os.remove(tmp)
        return 0
    os.replace(tmp, out)
    print("  ->", os.path.relpath(out, ROOT))
    return 1


def layout(src, dst):
    """carpark_layout.json for Unity's JsonUtility: no nested arrays, no dictionaries, compact."""
    if not os.path.exists(src):
        print("  MISSING", os.path.relpath(src, ROOT))
        return 0
    d = json.load(open(src, encoding="utf-8"))
    d["lightProbesFlat"] = [round(v, 3) for p in d.pop("lightProbes") for v in p]
    d["leaks"] = [{"pos": l[:3], "level": int(l[3])} for l in d["leaks"]]
    d["statsList"] = [{"name": k, "tris": v} for k, v in sorted(d.pop("stats").items())]
    for c in d["cars"]:
        if c.get("alarm") is None:
            c["alarm"] = []
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    tmp = dst + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(d, f, separators=(",", ":"), ensure_ascii=False)
    if same(tmp, dst):
        os.remove(tmp)
        return 0
    os.replace(tmp, dst)
    print("  ->", os.path.relpath(dst, ROOT))
    return 1


def main():
    n = 0
    n += layout(os.path.join(EXP, "carpark_layout.json"), os.path.join(DST, "Models", "carpark_layout.json"))
    for f in MODELS:
        n += copy(os.path.join(EXP, f), os.path.join(DST, "Models", f))
    for f in TEXTURES:
        n += copy(os.path.join(GEN, f), os.path.join(DST, "Textures", f))
    for name, por in PH_SETS.items():
        d = os.path.join(DST, "Textures")
        n += copy(os.path.join(TEX, name, f"{name}_diff.jpg"), os.path.join(d, f"{name}_diff.jpg"))
        n += copy(os.path.join(TEX, name, f"{name}_nor_gl.jpg"), os.path.join(d, f"{name}_nrm.jpg"))
        n += ph_mask(name, por, os.path.join(d, f"{name}_mask.png"))
    print(f"carpark_pack: {n} file(s) updated in {os.path.relpath(DST, ROOT)}")


if __name__ == "__main__":
    main()
