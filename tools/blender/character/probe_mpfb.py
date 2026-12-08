# Probe: create one MPFB human headless and print what we get (dev tool).
import bpy, sys, os, addon_utils, json
addon_utils.enable("bl_ext.user_default.mpfb", default_set=True, persistent=True)
from bl_ext.user_default.mpfb.services.humanservice import HumanService
from bl_ext.user_default.mpfb.services.locationservice import LocationService
from bl_ext.user_default.mpfb.services.assetservice import AssetService
print("USER DATA", LocationService.get_user_data())
for k in ["skins", "clothes", "hair", "eyebrows", "eyelashes", "eyes", "proxymeshes", "teeth"]:
    try:
        lst = AssetService.get_asset_list(k) if hasattr(AssetService, "get_asset_list") else None
    except Exception as e:
        lst = str(e)
    print("ASSETS", k, (list(lst.keys())[:80] if isinstance(lst, dict) else lst))
bpy.ops.wm.read_factory_settings(use_empty=True)
info = HumanService._create_default_human_info_dict()
info["phenotype"].update({"gender": 1.0, "age": 0.5, "muscle": 0.55, "weight": 0.45, "height": 0.5,
                          "race": {"asian": 1.0, "caucasian": 0.0, "african": 0.0}})
info["rig"] = "game_engine"
info["eyes"] = "low-poly/low-poly.mhclo"
info["eyebrows"] = "eyebrow001/eyebrow001.mhclo"
info["eyelashes"] = "eyelashes01/eyelashes01.mhclo"
info["teeth"] = "teeth_base/teeth_base.mhclo"
info["hair"] = "short02/short02.mhclo"
info["clothes"] = ["elvs_hooded_sweat_jacket1/elvs_hooded_sweat_jacket1.mhclo"]
info["skin_mhmat"] = "young_asian_male/young_asian_male.mhmat"
info["skin_material_type"] = "ENHANCED_SSS"
st = HumanService.get_default_deserialization_settings(); st["subdiv_levels"] = 0
body = HumanService.deserialize_from_dict(info, st)
dg = bpy.context.evaluated_depsgraph_get()
for o in bpy.data.objects:
    if o.type == 'MESH':
        e = o.evaluated_get(dg); m = e.to_mesh()
        tris = sum(len(p.vertices) - 2 for p in m.polygons)
        print("OBJ", o.name, "tris", tris, "mats", [s.material.name if s.material else None for s in o.material_slots],
              "mods", [(md.type, md.name) for md in o.modifiers], "dims", tuple(round(x, 3) for x in o.dimensions))
        e.to_mesh_clear()
    elif o.type == 'ARMATURE':
        print("RIG", o.name, len(o.data.bones), [b.name for b in o.data.bones])
for mat in bpy.data.materials:
    print("MAT", mat.name, [n.type + ":" + (n.image.filepath if getattr(n, "image", None) else "") for n in mat.node_tree.nodes if n.type in ("TEX_IMAGE", "GROUP")] if mat.node_tree else None)
