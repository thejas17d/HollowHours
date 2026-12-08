# Dev tool: render hair/brow options on a male and a female head (MPFB default materials) for picking.
import bpy, sys, os, glob, addon_utils
from mathutils import Vector
sys.path.insert(0, os.path.dirname(__file__))
addon_utils.enable("bl_ext.user_default.mpfb", default_set=True)
from bl_ext.user_default.mpfb.services.humanservice import HumanService
from bl_ext.user_default.mpfb.services.locationservice import LocationService
DATA = LocationService.get_user_data()
OUT = sys.argv[sys.argv.index("--") + 1]
os.makedirs(OUT, exist_ok=True)
def mh(kind, folder):
    c = glob.glob(os.path.join(DATA, kind, folder, "*.mhclo"))[0]
    return os.path.relpath(c, os.path.join(DATA, kind)).replace("\\", "/")
SETS = [("m", 1.0, "young_asian_male", ["short01", "short02", "short03", "short04", "culturalibre_hair_01", "culturalibre_hair_02", "culturalibre_hair_05", "cortu_short_messy_hair"],
         ["eyebrow001", "eyebrow002", "eyebrow004", "eyebrow005", "eyebrow007", "eyebrow008", "eyebrow009", "eyebrow011"]),
        ("f", 0.0, "young_asian_female", ["ponytail01", "toigo_inverted_bob_with_bangs", "toigo_blunt_bob_with_bangs", "long01", "o4saken_chinesebob01", "punkduck_alpha7_long2", "bob02", "littleright_bobcut_hair"],
         ["eyebrow001", "eyebrow002", "eyebrow003", "eyebrow004", "eyebrow005", "eyebrow009", "eyebrow011", "eyebrow012"])]
for g, gender, skin, hairs, brows in SETS:
    for i, hname in enumerate(hairs):
        bpy.ops.wm.read_factory_settings(use_empty=True)
        addon_utils.enable("bl_ext.user_default.mpfb", default_set=True)
        info = HumanService._create_default_human_info_dict()
        info["phenotype"].update(dict(gender=gender, age=0.5, race={"asian": 1.0, "caucasian": 0.0, "african": 0.0}))
        info["eyes"] = mh("eyes", "low-poly"); info["eyebrows"] = mh("eyebrows", brows[i]); info["eyelashes"] = mh("eyelashes", "eyelashes02")
        info["hair"] = mh("hair", hname)
        info["skin_mhmat"] = os.path.relpath(glob.glob(os.path.join(DATA, "skins", skin, "*.mhmat"))[0], os.path.join(DATA, "skins")).replace("\\", "/")
        info["skin_material_type"] = "ENHANCED_SSS"
        st = HumanService.get_default_deserialization_settings(); st["subdiv_levels"] = 0
        body = HumanService.deserialize_from_dict(info, st)
        sc = bpy.context.scene
        sc.render.engine = "BLENDER_EEVEE_NEXT"; sc.eevee.taa_render_samples = 16
        sc.render.resolution_x, sc.render.resolution_y = 400, 400
        sc.view_settings.view_transform = "AgX"
        w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True
        w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.25, 0.27, 0.3, 1)
        l = bpy.data.lights.new("k", "AREA"); l.energy = 200; l.size = 1.5
        lo = bpy.data.objects.new("k", l); sc.collection.objects.link(lo); lo.location = (-1.2, -2.0, 2.4)
        lo.rotation_euler = (Vector((0, 0, 1.5)) - lo.location).to_track_quat("-Z", "Y").to_euler()
        h = max(v.co.z for v in body.data.vertices if v.co.z < 3)
        cd = bpy.data.cameras.new("c"); cd.lens = 85; cam = bpy.data.objects.new("c", cd); sc.collection.objects.link(cam); sc.camera = cam
        cam.location = (0.5, -1.0, h - 0.05)
        cam.rotation_euler = (Vector((0, 0, h - 0.12)) - cam.location).to_track_quat("-Z", "Y").to_euler()
        sc.render.filepath = os.path.join(OUT, f"{g}_{i}_{hname}__{brows[i]}.png")
        bpy.ops.render.render(write_still=True)
