"""Convert the prepared mocap BVH clips (art/anim/bvh/*.bvh) into skeleton-only FBX files for Unity (Humanoid).

    python -I tools/character/blender_char.py tools/blender/character/convert_anims.py

Output: art/anim/fbx/<Clip>.fbx (one take per file, 30 fps, metres, Y-up for Unity).
"""
import bpy, os, glob, json

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", ".."))
SRC = os.path.join(ROOT, "art", "anim", "bvh")
OUT = os.path.join(ROOT, "art", "anim", "fbx")
os.makedirs(OUT, exist_ok=True)

for path in sorted(glob.glob(os.path.join(SRC, "*.bvh"))):
    name = os.path.splitext(os.path.basename(path))[0]
    bpy.ops.wm.read_factory_settings(use_empty=True)
    sc = bpy.context.scene
    sc.render.fps = 30
    bpy.ops.import_anim.bvh(filepath=path, global_scale=0.01, frame_start=0, use_fps_scale=False,
                            update_scene_fps=True, update_scene_duration=True, rotate_mode="NATIVE",
                            axis_forward="-Z", axis_up="Y")
    arm = [o for o in sc.objects if o.type == "ARMATURE"][0]
    arm.name = "Armature"  # unique node names for the Unity avatar (file root is <Clip>)
    act = arm.animation_data.action
    act.name = name
    f0, f1 = [int(round(x)) for x in act.frame_range]
    sc.frame_start, sc.frame_end = f0, f1
    bpy.ops.export_scene.fbx(filepath=os.path.join(OUT, name + ".fbx"), use_selection=False, object_types={"ARMATURE"},
                             apply_unit_scale=True, apply_scale_options="FBX_SCALE_ALL", axis_forward="-Z", axis_up="Y",
                             add_leaf_bones=False, bake_anim=True, bake_anim_use_all_actions=False,
                             bake_anim_use_nla_strips=False, bake_anim_force_startend_keying=True,
                             bake_anim_simplify_factor=0.0, primary_bone_axis="Y", secondary_bone_axis="X")
    print("[anims]", name, f0, f1, flush=True)
print("[anims] DONE")
