"""Make the static UI fonts (player owner).

The Google Fonts Noto Sans JP / Noto Serif JP files in art/fonts/ (downloaded by tools/fetch_assets.py, SIL OFL 1.1)
are *variable* fonts whose default instance is Thin / ExtraLight, which is what Unity/TextMeshPro would render.
This pins them to static weights and writes them into the tracked folder Unity/Assets/HollowHours/UI/Fonts/
(OFL allows redistribution in the game; the licence text is copied alongside).

    python -I tools/player/make_ui_fonts.py
Requires fontTools (pip install fonttools).
"""
import os
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = os.path.join(ROOT, "art", "fonts")
DST = os.path.join(ROOT, "Unity", "Assets", "HollowHours", "UI", "Fonts")
JOBS = [  # (source, weight, output, family subfamily)
    ("NotoSansJP.ttf", 400, "NotoSansJP-Regular.ttf", "Regular"),
    ("NotoSerifJP.ttf", 500, "NotoSerifJP-Medium.ttf", "Medium"),
]

OFL = """Noto Sans JP: (c) 2014-2021 Adobe (http://www.adobe.com/), with Reserved Font Name 'Source'.
Noto Serif JP: (c) 2017-2024 Adobe (http://www.adobe.com/).
Licensed under the SIL Open Font License, Version 1.1 (https://openfontlicense.org).
Static instances (wght 400 / 500) generated from the Google Fonts variable fonts by tools/player/make_ui_fonts.py.
"""

def main():
    os.makedirs(DST, exist_ok=True)
    for src, w, out, sub in JOBS:
        p = os.path.join(SRC, src)
        dst = os.path.join(DST, out)
        if os.path.exists(dst) and os.path.getmtime(dst) > max(os.path.getmtime(p), os.path.getmtime(__file__)):
            print("up to date", out); continue
        f = TTFont(p)
        inst = instancer.instantiateVariableFont(f, {"wght": w}, updateFontNames=False)
        # rename so the OS/Unity sees a distinct static face
        name = inst["name"]
        fam = name.getDebugName(1).split(" Thin")[0].split(" ExtraLight")[0]
        for rec in list(name.names):
            if rec.nameID in (1, 16): rec.string = fam
            elif rec.nameID in (2, 17): rec.string = sub
            elif rec.nameID in (4,): rec.string = f"{fam} {sub}"
            elif rec.nameID in (6,): rec.string = f"{fam.replace(' ', '')}-{sub}"
        inst["OS/2"].usWeightClass = w
        inst.save(dst)
        print("wrote", out, os.path.getsize(dst) // 1024, "KB")
    open(os.path.join(DST, "OFL.txt"), "w", encoding="utf-8").write(OFL)

if __name__ == "__main__":
    main()
