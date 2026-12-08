"""Download free (CC0 / OFL) source assets for Hollow Hours.
Poly Haven textures + HDRI (CC0), Google Fonts Japanese faces (SIL OFL).
Usage: python tools/fetch_assets.py   (run from project root)"""
import json, os, sys, urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
UA = {"User-Agent": "hollowhours-dev"}
RES = "2k"

TEXTURES = [
    "asphalt_02", "asphalt_06", "concrete_floor_worn_001", "concrete_wall_008",
    "plastered_wall_05", "white_plaster_rough_02", "beige_wall_002",
    "rectangular_facade_tiles", "square_tiled_wall", "painted_metal_shutter",
    "rusty_metal_shutter", "corrugated_iron_02", "rusty_metal_02",
    "wood_planks_grey", "japanese_cedar_planks", "metal_plate", "grey_roof_tiles",
    "concrete_pavers_02", "rusty_painted_metal", "worn_plaster_wall",
]
MAPS = {"Diffuse": "diff", "nor_gl": "nor_gl", "Rough": "rough", "AO": "ao", "arm": "arm"}
HDRIS = ["modern_buildings_night", "dresden_station_night"]
FONTS = {
    "NotoSansJP.ttf": "ofl/notosansjp/NotoSansJP%5Bwght%5D.ttf",
    "NotoSerifJP.ttf": "ofl/notoserifjp/NotoSerifJP%5Bwght%5D.ttf",
    "DelaGothicOne.ttf": "ofl/delagothicone/DelaGothicOne-Regular.ttf",
    "YujiSyuku.ttf": "ofl/yujisyuku/YujiSyuku-Regular.ttf",
    "ReggaeOne.ttf": "ofl/reggaeone/ReggaeOne-Regular.ttf",
    "RocknRollOne.ttf": "ofl/rocknrollone/RocknRollOne-Regular.ttf",
    "KaiseiDecol.ttf": "ofl/kaiseidecol/KaiseiDecol-Bold.ttf",
}

def get(url, dest):
    if os.path.exists(dest) and os.path.getsize(dest) > 0:
        return
    os.makedirs(os.path.dirname(dest), exist_ok=True)
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=120) as r, open(dest + ".part", "wb") as f:
        f.write(r.read())
    os.replace(dest + ".part", dest)

def files(asset):
    req = urllib.request.Request(f"https://api.polyhaven.com/files/{asset}", headers=UA)
    return json.load(urllib.request.urlopen(req, timeout=60))

def main():
    for t in TEXTURES:
        info = files(t)
        for key, short in MAPS.items():
            if key not in info or RES not in info[key]:
                continue
            fmt = "jpg" if "jpg" in info[key][RES] else "png"
            url = info[key][RES][fmt]["url"]
            get(url, os.path.join(ROOT, "art", "textures", t, f"{t}_{short}.{fmt}"))
        print("tex", t, flush=True)
    for h in HDRIS:
        info = files(h)
        url = info["hdri"]["2k"]["hdr"]["url"]
        get(url, os.path.join(ROOT, "art", "hdri", f"{h}_2k.hdr"))
        print("hdri", h, flush=True)
    for name, path in FONTS.items():
        try:
            get("https://github.com/google/fonts/raw/main/" + path, os.path.join(ROOT, "art", "fonts", name))
            print("font", name, flush=True)
        except Exception as e:
            print("FONT FAIL", name, e, file=sys.stderr)

if __name__ == "__main__":
    main()
