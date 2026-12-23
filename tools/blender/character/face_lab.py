"""Dev tool (character owner): render candidate faces / hair / outfits and the evaluated alternative sources under an
approximation of the game's alley light (warm lantern key, cold blue fill, red neon rim, near-black ambient), so a
choice is made on evidence. Not part of the build.

    python -I tools/character/blender_char.py tools/blender/character/face_lab.py -- <out_dir> [--set name] [--ubc <dir>]

Sets: "hair" (hair candidates on every survivor), "faces" (the final survivor specs from build_survivors.SURVIVORS),
"units" (ARKit face-unit check: blink left, brow inner up, pain), "ubc" (Quaternius Universal Base Characters).
"""
import bpy, sys, os, glob, math, time
from mathutils import Vector
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import build_survivors as BS
from bl_ext.user_default.mpfb.services.humanservice import HumanService
from bl_ext.user_default.mpfb.services.targetservice import TargetService

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(argv[0]) if argv else os.path.join(BS.ROOT, "art", "renders", "character", "lab")
os.makedirs(OUT, exist_ok=True)
SET = argv[argv.index("--set") + 1] if "--set" in argv else "faces"
UBC = argv[argv.index("--ubc") + 1] if "--ubc" in argv else None


def log(*a): print("[lab]", *a, flush=True)


def alley_scene(res=(520, 640)):
    sc = bpy.context.scene
    sc.render.engine = "BLENDER_EEVEE_NEXT"
    sc.eevee.taa_render_samples = 24
    sc.render.resolution_x, sc.render.resolution_y = res
    sc.view_settings.view_transform = "AgX"
    sc.view_settings.exposure = 0.4
    w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True
    w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.012, 0.016, 0.03, 1)
    w.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0

    def light(name, loc, energy, color, size, target=(0, 0, 1.55)):
        l = bpy.data.lights.new(name, "AREA"); l.energy = energy; l.color = color; l.size = size
        o = bpy.data.objects.new(name, l); sc.collection.objects.link(o); o.location = loc
        o.rotation_euler = (Vector(target) - Vector(loc)).to_track_quat("-Z", "Y").to_euler()
    light("lantern", (-1.3, -1.6, 2.1), 95, (1.0, 0.72, 0.45), 0.6)     # warm shop lantern, front-left above
    light("sky", (1.8, -0.8, 2.6), 45, (0.45, 0.58, 1.0), 2.5)          # cold fill
    light("neon", (0.9, 1.6, 1.9), 70, (1.0, 0.25, 0.35), 0.4)          # red neon rim from behind
    ground = bpy.data.meshes.new("g"); ground.from_pydata([(-5, -5, 0), (5, -5, 0), (5, 5, 0), (-5, 5, 0)], [], [(0, 1, 2, 3)])
    go = bpy.data.objects.new("ground", ground); sc.collection.objects.link(go)
    m = bpy.data.materials.new("asphalt"); m.use_nodes = True
    m.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.03, 0.03, 0.035, 1)
    m.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 0.25
    ground.materials.append(m)
    return sc


def shoot(sc, path, eye_z, kind="face", yaw=28.0):
    cd = bpy.data.cameras.new("c"); cam = bpy.data.objects.new("c", cd); sc.collection.objects.link(cam); sc.camera = cam
    a = math.radians(yaw)
    if kind == "face":
        cd.lens = 85; d = 0.95
        look = Vector((0, 0, eye_z - 0.06))
    else:   # TPP-ish full body at ~3 m
        cd.lens = 40; d = 3.1
        look = Vector((0, 0, eye_z * 0.55))
    cam.location = look + Vector((math.sin(a) * d, -math.cos(a) * d, 0.08 if kind == "face" else 0.55))
    cam.rotation_euler = (look - cam.location).to_track_quat("-Z", "Y").to_euler()
    sc.render.filepath = path
    bpy.ops.render.render(write_still=True)
    bpy.data.objects.remove(cam, do_unlink=True)


def human(sv, preview_skin=True, units=None):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    import addon_utils
    addon_utils.enable("bl_ext.user_default.mpfb", default_set=True)
    info = HumanService._create_default_human_info_dict()
    ph = dict(sv["phenotype"]); ph["race"] = {"asian": 1.0, "caucasian": 0.0, "african": 0.0}
    info["phenotype"] = ph
    info["targets"] = [{"target": t, "value": v} for t, v in BS.expand_targets(sv["targets"]) if v]
    info["eyes"] = BS.mhclo_path("eyes", "low-poly")
    info["eyebrows"] = BS.mhclo_path("eyebrows", sv["brows"])
    info["eyelashes"] = BS.mhclo_path("eyelashes", sv["lashes"])
    if sv.get("hair"): info["hair"] = BS.mhclo_path("hair", sv["hair"][0])
    info["clothes"] = [BS.mhclo_path("clothes", c[0]) for c in sv.get("cloth", [])]
    info["skin_mhmat"] = os.path.relpath(glob.glob(os.path.join(BS.DATA, "skins", sv["skin"], "*.mhmat"))[0], os.path.join(BS.DATA, "skins")).replace("\\", "/")
    info["skin_material_type"] = "ENHANCED_SSS" if preview_skin else "GAMEENGINE"
    st = HumanService.get_default_deserialization_settings(); st["subdiv_levels"] = 0
    body = HumanService.deserialize_from_dict(info, st)
    if units:
        BS.load_face_units(body, list(units.keys()))
        for k, v in units.items():
            body.data.shape_keys.key_blocks[k].value = v
        from bl_ext.user_default.mpfb.services.faceservice import FaceService
        FaceService.interpolate_targets(body)
        for ch in bpy.data.objects:
            if ch.type == "MESH" and ch.data and getattr(ch.data, "shape_keys", None):
                for k, v in units.items():
                    kb = ch.data.shape_keys.key_blocks.get(k)
                    if kb: kb.value = v
    top = max((body.matrix_world @ v.co).z for v in body.data.vertices)
    return body, top


def run_human_set(configs, kinds=("face",)):
    for label, sv, units in configs:
        t0 = time.time()
        body, top = human(sv, units=units)
        sc = alley_scene()
        eye_z = top - 0.11
        for k in kinds:
            shoot(sc, os.path.join(OUT, f"{label}_{k}.png"), eye_z, k)
        log(label, round(time.time() - t0, 1), "s")


def sv_of(id_):
    return dict(next(s for s in BS.SURVIVORS if s["id"] == id_))


def with_(sv, **kw):
    d = dict(sv); d.update(kw); return d


if SET == "hair":
    cfg = []
    for hid, hairs in (("kaito", ["cortu_short_messy_hair", "short02", "short04", "culturalibre_hair_05"]),
                       ("ren", ["short02", "short03", "short04", "faydaen_hair_1"]),
                       ("mio", ["toigo_blunt_bob_with_bangs", "o4saken_chinesebob01", "toigo_curled_under_bob_with_bangs", "long01", "bob02"]),
                       ("saki", ["elvs_reverse_french_braid_bun", "ponytail01", "toigo_inverted_bob", "culturalibre_hair_06"])):
        for h in hairs:
            cfg.append((f"hair_{hid}_{h}", with_(sv_of(hid), hair=(h, None), cloth=[]), None))
    run_human_set(cfg)
elif SET == "faces":
    cfg = [(f"face_{s['id']}", s, None) for s in BS.SURVIVORS]
    run_human_set(cfg, ("face", "full"))
elif SET == "units":
    k = sv_of("kaito")
    run_human_set([("units_blinkL", k, {"eyeBlinkLeft": 1.0}),
                   ("units_fear", k, {"browInnerUp": 0.8, "eyeWideLeft": 0.4, "eyeWideRight": 0.4, "mouthStretchLeft": 0.3, "mouthStretchRight": 0.3}),
                   ("units_pain", k, {"browDownLeft": 0.6, "browDownRight": 0.6, "eyeSquintLeft": 0.7, "eyeSquintRight": 0.7,
                                      "noseSneerLeft": 0.4, "noseSneerRight": 0.4, "jawOpen": 0.2, "mouthStretchLeft": 0.4, "mouthStretchRight": 0.4})])
elif SET == "ubc" and UBC:
    for fbx, label in (("Superhero_Male_FullBody.fbx", "ubc_male"), ("Superhero_Female_FullBody.fbx", "ubc_female")):
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=os.path.join(UBC, "Base Characters", "Unity", fbx))
        hair = "Hair_SimpleParted.fbx" if "Male" in fbx else "Hair_Long.fbx"
        bpy.ops.import_scene.fbx(filepath=os.path.join(UBC, "Hairstyles", "Origin at 0", "FBX (Unity)", hair))
        tex = os.path.join(UBC, "Base Characters", "Textures")
        for o in bpy.context.scene.objects:
            if o.type != "MESH": continue
            for slot in o.material_slots:
                m = slot.material
                if not m or not m.use_nodes: continue
                bs = m.node_tree.nodes.get("Principled BSDF")
                n = m.name.lower()
                pick = None
                if "hair" in n or "hair" in o.name.lower(): pick = glob.glob(os.path.join(tex, "T_Hair_1_BaseColor.png"))
                elif "eye" in n: pick = glob.glob(os.path.join(tex, "T_Eye_Brown.png"))
                else: pick = glob.glob(os.path.join(tex, "T_Superhero_" + ("Male_Ligh" if "Male" in fbx else "Female_Light_BaseColor") + "*.png"))
                if bs and pick and not bs.inputs["Base Color"].is_linked:
                    ti = m.node_tree.nodes.new("ShaderNodeTexImage"); ti.image = bpy.data.images.load(pick[0])
                    m.node_tree.links.new(ti.outputs["Color"], bs.inputs["Base Color"])
                    if "hair" in n:
                        m.node_tree.links.new(ti.outputs["Alpha"], bs.inputs["Alpha"])
        zs = [(o.matrix_world @ Vector(c)).z for o in bpy.context.scene.objects if o.type == "MESH" for c in o.bound_box]
        top = max(zs)
        sc = alley_scene()
        for k in ("face", "full"):
            shoot(sc, os.path.join(OUT, f"{label}_{k}.png"), top - 0.11, k)
        log(label, "top", round(top, 2))
log("DONE")
