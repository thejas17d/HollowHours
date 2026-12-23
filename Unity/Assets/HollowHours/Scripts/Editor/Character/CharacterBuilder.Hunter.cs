// Hollow Hours - character pipeline, the Car Park hunter (owner: character). Part of CharacterBuilder.
//   Unity.exe -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.CharacterBuilder.BuildHunter
// (BuildAll calls it too, after the survivors; it needs Art/Characters/Hunter from tools/character/pack_unity_character.py)
//
// Hunter.fbx (tools/blender/character/build_hunter.py): skinned "Body" (cloth atlas + visor + torch lens), "Body_LOD1",
// unskinned "Pipe" (origin = grip centre). Same 53-bone game_engine rig as the survivors -> Humanoid, so every survivor
// clip retargets onto it. Output:
//   Animation/HH_Hunter.controller   parameters Speed (m/s), Alert (bool), Search (bool), Strike (trigger),
//                                    StrikeType (int: 0 overhead, 1 sideways), Hit (trigger), TurnSpeed (deg/s, + = right)
//   Prefabs/Characters/Hunter.prefab Animator + HunterVisuals + LODGroup; Pipe parented to the right hand in a solved grip;
//                                    TorchLight (spot light, child of the head bone, on the helmet torch)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HollowHours.Character;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace HollowHours.EditorTools
{
    public static partial class CharacterBuilder
    {
        const string HunterArt = CharArt + "/Hunter";
        const string HunterFbx = HunterArt + "/Hunter.fbx";
        const string HunterControllerPath = AnimDir + "/HH_Hunter.controller";
        const string HunterPrefabPath = PrefabDir + "/Hunter.prefab";
        // docs/trials/CAR_PARK.md: walk 1.6 m/s, chase 5.4 m/s
        const float HunterWalk = 1.6f, HunterChase = 5.4f;

        [Serializable] class PipeFacts { public float length = 0.92f, grip_from_end = 0.13f, hook_radius = 0.055f; }
        [Serializable]
        class HunterFacts
        {
            public string id = "hunter";
            public float height = 1.95f, head_bone_z = 1.76f;
            public int total_tris, lod1_tris;
            public float[] torch_pos = new float[0], torch_dir = new float[0];
            public PipeFacts pipe = new PipeFacts();
        }

        static Vector3 BlenderToUnity(float[] v) => v != null && v.Length == 3 ? new Vector3(-v[0], v[2], -v[1]) : Vector3.zero;

        [MenuItem("Hollow Hours/Character/Build Hunter")]
        public static void BuildHunter()
        {
            string json = Abs(HunterArt + "/Hunter.json");
            if (!File.Exists(Abs(HunterFbx)) || !File.Exists(json))
            {
                Debug.LogWarning("[Character] no hunter in " + HunterArt + " - run: python -I tools/character/blender_char.py " +
                                 "tools/blender/character/build_hunter.py && python -I tools/character/pack_unity_character.py");
                return;
            }
            EnsureFolder(PrefabDir); EnsureFolder(MatDir); EnsureFolder(AnimDir);
            var facts = JsonUtility.FromJson<HunterFacts>(File.ReadAllText(json, Encoding.UTF8));
            if (Clips.Count == 0) ImportAnimations();   // standalone run (BuildAll fills it first)

            // ---- textures + materials
            string tp(string k) => $"{HunterArt}/hunter_Cloth_{k}.png";
            SetupTexture(tp("Albedo"), TexKind.Albedo); SetupTexture(tp("Mask"), TexKind.Mask); SetupTexture(tp("Normal"), TexKind.Normal);
            var shader = Shader.Find(ShaderName);
            var cloth = LoadOrCreateMaterial("hunter_Cloth", shader);
            SetModel(cloth, 0);
            cloth.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(tp("Albedo")));
            cloth.SetTexture("_MaskMap", AssetDatabase.LoadAssetAtPath<Texture2D>(tp("Mask")));
            var cn = AssetDatabase.LoadAssetAtPath<Texture2D>(tp("Normal"));
            cloth.SetTexture("_BumpMap", cn); SetToggle(cloth, "_UseNormalMap", "_NORMALMAP", cn != null);
            SetToggle(cloth, "_UseDetail", "_DETAIL", false);
            cloth.SetFloat("_BumpScale", 1f); cloth.SetFloat("_Metallic", 1f); cloth.SetFloat("_Smoothness", 0.8f);
            // wave 3 readability: v0.2 read as a black cut-out. Lift the near-black albedo a little, more grazing sheen
            // (rim from the baked GI = the city light outlines him) and a stronger wet sheen on the rain gear
            cloth.SetColor("_BaseColor", new Color(1.25f, 1.25f, 1.3f, 1f));
            cloth.SetFloat("_OcclusionStrength", 1f); cloth.SetFloat("_SheenStrength", 0.5f);
            cloth.SetFloat("_WetResponse", 0.75f); cloth.SetFloat("_WetDarken", 0.15f);
            cloth.SetFloat("_Cull", (float)CullMode.Back); cloth.renderQueue = (int)RenderQueue.Geometry;
            var visor = LoadOrCreateMaterial("hunter_Visor", shader);   // smoked polycarbonate: near-black, mirror-smooth
            SetModel(visor, 0);
            visor.SetTexture("_BaseMap", null); visor.SetTexture("_MaskMap", null); visor.SetTexture("_BumpMap", null);
            SetToggle(visor, "_UseNormalMap", "_NORMALMAP", false); SetToggle(visor, "_UseDetail", "_DETAIL", false);
            visor.SetColor("_BaseColor", new Color(0.018f, 0.02f, 0.024f, 1f));
            visor.SetFloat("_Metallic", 0f); visor.SetFloat("_Smoothness", 0.96f); visor.SetFloat("_SheenStrength", 0f);
            visor.SetFloat("_OcclusionStrength", 0f); visor.SetFloat("_WetResponse", 0.2f); visor.SetFloat("_WetDarken", 0f);
            visor.SetFloat("_Cull", (float)CullMode.Off); visor.renderQueue = (int)RenderQueue.Geometry;
            var lensShader = Shader.Find("Universal Render Pipeline/Unlit");
            var lens = LoadOrCreateMaterial("hunter_Lens", lensShader);
            // HDR (x9): well over the bloom threshold, so the lens flares even when the beam points at the camera
            lens.SetColor("_BaseColor", new Color(9f, 8.6f, 7.8f, 1f));
            // beam: cheap additive cone (HollowHours/LightCone, the alley lamps' shader) so the torch reads from far away
            var coneSh = Shader.Find("HollowHours/LightCone");
            Material beamMat = null;
            if (coneSh != null)
            {
                beamMat = LoadOrCreateMaterial("hunter_TorchBeam", coneSh);
                // subtle: reads as a shaft at distance; fades out within ~3 m of the camera so a close survivor isn't flooded
                beamMat.SetFloat("_Intensity", 0.3f); beamMat.SetFloat("_EdgePower", 1.6f); beamMat.SetFloat("_FalloffPower", 1.7f);
                beamMat.SetFloat("_NearFade", 0.8f); beamMat.SetFloat("_NearFadeRange", 2.2f);
                beamMat.SetFloat("_RainAmount", 0.3f); beamMat.SetFloat("_RainSpeed", 2.2f);
                beamMat.SetTexture("_SurfaceMaps", AssetDatabase.LoadAssetAtPath<Texture2D>(HH + "/Art/Generated/hh_surface.png"));
                EditorUtility.SetDirty(beamMat);
            }
            else Debug.LogWarning("[Character] HollowHours/LightCone shader not found - hunter torch beam skipped");
            foreach (var m in new[] { cloth, visor, lens }) EditorUtility.SetDirty(m);

            // ---- model -> Humanoid
            var mi = (ModelImporter)AssetImporter.GetAtPath(HunterFbx);
            string sig = FileSig(HunterFbx) + ":upright";
            if (mi.userData != sig)
            {
                var hd = MakeHumanDescription(AssetDatabase.LoadAssetAtPath<GameObject>(HunterFbx), UnrealMap("head", true), out int mapped);
                mi.globalScale = 1f; mi.useFileScale = true;
                mi.importBlendShapes = false; mi.importVisibility = false; mi.importCameras = false; mi.importLights = false;
                mi.meshCompression = ModelImporterMeshCompression.Off; mi.isReadable = false;
                mi.importNormals = ModelImporterNormals.Import; mi.importTangents = ModelImporterTangents.CalculateMikk;
                mi.skinWeights = ModelImporterSkinWeights.Standard; mi.optimizeGameObjects = false; mi.importAnimation = false;
                mi.animationType = ModelImporterAnimationType.Human; mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                mi.humanDescription = hd;
                mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
                mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
                mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "hunter_Cloth"), cloth);
                mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "hunter_Visor"), visor);
                mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "hunter_Lens"), lens);
                mi.userData = sig;
                mi.SaveAndReimport();
                var av = AssetDatabase.LoadAllAssetsAtPath(HunterFbx).OfType<Avatar>().FirstOrDefault();
                Debug.Log($"[Character] Hunter: avatar {(av != null && av.isValid && av.isHuman ? "OK" : "INVALID")} ({mapped} bones)");
            }
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(HunterFbx);
            float leg = LegLength(model, UnrealMap("head", false));

            // ---- hands, controller
            BuildHandPoses(HunterFbx, "Hunter");
            MakeHandClip("Hunter", "Hunter_HandsIdle", "Relaxed", "Grip");
            MakeHandClip("Hunter", "Hunter_HandsRun", "Tight", "Grip");
            _legOverride = leg;
            AnimatorController ctrl;
            try { ctrl = BuildHunterController(); }
            finally { _legOverride = 0f; }

            // ---- prefab
            var inst = Object.Instantiate(model);
            inst.name = "Hunter";
            try
            {
                inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var anim = inst.GetComponent<Animator>() ?? inst.AddComponent<Animator>();
                anim.runtimeAnimatorController = ctrl;
                anim.applyRootMotion = false;
                // the torch rides on the head bone and lights the level: keep animating when the body is off screen
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                if (anim.avatar == null) anim.avatar = AssetDatabase.LoadAllAssetsAtPath(HunterFbx).OfType<Avatar>().FirstOrDefault();

                var body = inst.transform.Find("Body")?.GetComponent<SkinnedMeshRenderer>();
                var body1 = inst.transform.Find("Body_LOD1")?.GetComponent<SkinnedMeshRenderer>();
                foreach (var smr in new[] { body, body1 })
                {
                    if (smr == null) continue;
                    smr.shadowCastingMode = ShadowCastingMode.On; smr.receiveShadows = true;
                    smr.skinnedMotionVectors = false; smr.updateWhenOffscreen = false; smr.quality = SkinQuality.Bone4;
                    smr.lightProbeUsage = LightProbeUsage.BlendProbes; smr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                    smr.localBounds = new Bounds(Vector3.zero, Vector3.one * 2.6f);
                }
                if (body == null) Debug.LogError("[Character] Hunter: Body renderer not found");

                var hand = anim.GetBoneTransform(HumanBodyBones.RightHand);
                var head = anim.GetBoneTransform(HumanBodyBones.Head);
                var pipe = inst.transform.Find("Pipe");
                if (pipe != null && hand != null) AttachPipe(inst, anim, pipe, hand);
                else Debug.LogError("[Character] Hunter: Pipe or right hand missing");
                var pipeR = pipe != null ? pipe.GetComponent<Renderer>() : null;
                if (pipeR != null) { pipeR.shadowCastingMode = ShadowCastingMode.On; pipeR.sharedMaterial = cloth; }

                Light torch = null;
                MeshRenderer beamR = null;
                if (head != null)
                {
                    var tl = new GameObject("TorchLight").transform;
                    tl.SetParent(head, false);
                    var dir = BlenderToUnity(facts.torch_dir);
                    if (dir.sqrMagnitude < 0.5f) dir = new Vector3(0f, -0.16f, 0.99f);
                    // aim 6 deg lower than the lamp housing: the pool lands ~7 m ahead (not ~11 m) where it is seen
                    dir = Quaternion.AngleAxis(TorchExtraPitch, Vector3.Cross(Vector3.up, dir).normalized) * dir.normalized;   // +angle about +right = down
                    tl.position = BlenderToUnity(facts.torch_pos) + dir.normalized * 0.03f;   // just in front of the lens: no self-shadow
                    tl.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);
                    torch = tl.gameObject.AddComponent<Light>();
                    torch.type = LightType.Spot;
                    torch.color = new Color(1f, 0.94f, 0.84f);
                    // 46 deg / 18 m as HunterAI expects (it narrows and strobes this light at lock-on)
                    // URP spot falloff is inverse-square: 6 left a ~0.05 pool at 10 m (invisible). 26 gives a readable pool at 6-10 m
                    torch.intensity = TorchIntensity; torch.range = 18f;
                    torch.spotAngle = 46f; torch.innerSpotAngle = 20f;
                    torch.shadows = LightShadows.Soft; torch.shadowStrength = 0.9f; torch.shadowNearPlane = 0.25f;
                    torch.shadowBias = 0.03f; torch.shadowNormalBias = 0.4f;
                    torch.renderMode = LightRenderMode.ForcePixel;
                    var uld = tl.GetComponent<UniversalAdditionalLightData>() ?? tl.gameObject.AddComponent<UniversalAdditionalLightData>();
                    uld.usePipelineSettings = true;
                    torch.enabled = true;   // on by default (HunterVisuals.torchOnAtStart)

                    if (beamMat != null)
                    {
                        var beam = new GameObject("TorchBeam");
                        beam.transform.SetParent(tl, false);
                        beam.AddComponent<MeshFilter>().sharedMesh = TorchBeamMesh(torch.color);
                        beamR = beam.AddComponent<MeshRenderer>();
                        beamR.sharedMaterial = beamMat;
                        beamR.shadowCastingMode = ShadowCastingMode.Off; beamR.receiveShadows = false;
                        beamR.lightProbeUsage = LightProbeUsage.Off; beamR.reflectionProbeUsage = ReflectionProbeUsage.Off;
                        beamR.allowOcclusionWhenDynamic = false;
                    }
                }

                SetupLods(inst, new Renderer[] { body, pipeR }, new Renderer[] { body1, pipeR }, facts.height);
                AddContactShadow(inst, anim);   // wave 3: grounds him in the probe-lit scenes
                var vis = inst.AddComponent<HunterVisuals>();
                vis.EditorSetup(anim, head, torch, pipe, new Renderer[] { body, body1, pipeR }.Where(r => r != null).ToArray(), facts.height, beamR);
                PrefabUtility.SaveAsPrefabAsset(inst, HunterPrefabPath);
                Debug.Log($"[Character] prefab {HunterPrefabPath}: {facts.height:F2} m, {facts.total_tris} tris (LOD1 {facts.lod1_tris}), " +
                          $"humanScale {(anim.isHuman ? anim.humanScale : 0f):F3}, leg {leg:F3} m, torch at {BlenderToUnity(facts.torch_pos)}");
            }
            finally { Object.DestroyImmediate(inst); }
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// Put the pry-bar in the right fist: the hand is posed with the solved Grip muscles, the bar axis is the normal of
        /// the plane the curled middle finger lies in (tilted 40 deg toward the fingers: diagonal grip), its centre the centroid
        /// of the middle finger joints; the long end leaves on the index / thumb side, the hook faces the knuckles. Bones are restored afterwards (bind pose prefab).
        /// </summary>
        static void AttachPipe(GameObject inst, Animator anim, Transform pipe, Transform hand)
        {
            var all = inst.GetComponentsInChildren<Transform>(true);
            var saved = all.ToDictionary(t => t, t => (t.localPosition, t.localRotation));
            var hph = new HumanPoseHandler(anim.avatar, inst.transform);
            var pose = new HumanPose();
            hph.GetHumanPose(ref pose);
            if (HandMuscles.TryGetValue("Hunter", out var poses) && poses.TryGetValue("Grip", out var bySide) && bySide.TryGetValue("Right", out var ms))
            {
                for (int i = 0; i < HumanTrait.MuscleCount; i++)
                    if (ms.TryGetValue(HumanTrait.MuscleName[i], out var v)) pose.muscles[i] = v;
                hph.SetHumanPose(ref pose);
            }
            hph.Dispose();
            Transform B(HumanBodyBones b) => anim.GetBoneTransform(b);
            var m1 = B(HumanBodyBones.RightMiddleProximal); var m2 = B(HumanBodyBones.RightMiddleIntermediate); var m3 = B(HumanBodyBones.RightMiddleDistal);
            var i1 = B(HumanBodyBones.RightIndexProximal); var l1 = B(HumanBodyBones.RightLittleProximal) ?? B(HumanBodyBones.RightRingProximal);
            Vector3 centre, axis, hook;
            if (m1 != null && m2 != null && m3 != null && i1 != null && l1 != null)
            {
                centre = (m1.position + m2.position + m3.position) / 3f;
                axis = Vector3.Cross(m2.position - m1.position, m3.position - m2.position).normalized;
                if (axis.sqrMagnitude < 0.5f) axis = (i1.position - l1.position).normalized;
                if (Vector3.Dot(axis, i1.position - l1.position) < 0f) axis = -axis;
                // diagonal grip (how people actually hold a bar): the long end leans ~40 deg toward the fingers, so with the arm
                // hanging the bar points forward-down instead of sticking out level across the thighs
                var fingers = Vector3.ProjectOnPlane(m1.position - hand.position, axis).normalized;
                axis = (axis * Mathf.Cos(40f * Mathf.Deg2Rad) + fingers * Mathf.Sin(40f * Mathf.Deg2Rad)).normalized;
                hook = Vector3.ProjectOnPlane(m2.position - centre, axis).normalized;
            }
            else
            {
                centre = hand.position + hand.rotation * new Vector3(0f, 0.08f, 0f);
                axis = Vector3.up; hook = Vector3.forward;
                Debug.LogWarning("[Character] Hunter: finger bones missing, pry-bar placed roughly");
            }
            // pry-bar mesh frame (origin = grip): shaft = mean direction of the straight middle part, hook = farthest off-axis point
            var mesh = pipe.GetComponent<MeshFilter>() != null ? pipe.GetComponent<MeshFilter>().sharedMesh : null;
            Vector3 shaftL = Vector3.up, hookL = Vector3.back;
            if (mesh != null)
            {
                var vs = mesh.vertices;
                var mid = vs.Where(v => v.magnitude > 0.25f && v.magnitude < 0.55f).ToArray();
                if (mid.Length > 0) shaftL = mid.Aggregate(Vector3.zero, (a, b) => a + b).normalized;
                var far = vs.OrderByDescending(v => Vector3.ProjectOnPlane(v, shaftL).magnitude).First();
                hookL = Vector3.ProjectOnPlane(far, shaftL).normalized;
            }
            // mesh-local frame -> world frame (on top of whatever axis conversion the FBX import put on the Pipe transform)
            var rotMesh = Quaternion.LookRotation(shaftL, hookL);
            var rotWorld = Quaternion.LookRotation(axis, hook);
            pipe.rotation = rotWorld * Quaternion.Inverse(rotMesh);
            pipe.position = centre;
            pipe.SetParent(hand, true);
            var local = (pipe.localPosition, pipe.localRotation);
            foreach (var kv in saved) if (kv.Key != pipe) { kv.Key.localPosition = kv.Value.localPosition; kv.Key.localRotation = kv.Value.localRotation; }
            pipe.localPosition = local.localPosition; pipe.localRotation = local.localRotation;
            Debug.Log($"[Character] Hunter: pry-bar gripped at {pipe.localPosition} (hand space), shaft {shaftL} -> {axis}, hook -> {hook}");
        }

        /// <summary>Yaw (deg) the body turns over a clip, from its RootQ curves (+ = to the right, seen from above).</summary>
        static float ClipYaw(AnimationClip clip)
        {
            if (clip == null) return 0f;
            float Q(string c, float t)
            {
                var curve = AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), "RootQ." + c));
                return curve != null ? curve.Evaluate(t) : (c == "w" ? 1f : 0f);
            }
            Quaternion At(float t) => new Quaternion(Q("x", t), Q("y", t), Q("z", t), Q("w", t));
            var a = At(0f) * Vector3.forward; var b = At(clip.length) * Vector3.forward;
            return Vector3.SignedAngle(new Vector3(a.x, 0, a.z), new Vector3(b.x, 0, b.z), Vector3.up);
        }

        static AnimatorController BuildHunterController()
        {
            var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(HunterControllerPath);
            if (ctrl == null) ctrl = AnimatorController.CreateAnimatorControllerAtPath(HunterControllerPath);
            ctrl.layers = new AnimatorControllerLayer[0];
            ctrl.parameters = new AnimatorControllerParameter[0];
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(HunterControllerPath))
                if (o != null && !(o is AnimatorController)) Object.DestroyImmediate(o, true);
            ctrl.AddParameter("Speed", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("Alert", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Search", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Strike", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("StrikeType", AnimatorControllerParameterType.Int);
            ctrl.AddParameter("Hit", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("TurnSpeed", AnimatorControllerParameterType.Float);
            ctrl.AddLayer("Base"); ctrl.AddLayer("Action"); ctrl.AddLayer("Hands");
            var layers = ctrl.layers;
            layers[0].defaultWeight = 1f;
            layers[1].defaultWeight = 1f; layers[1].blendingMode = AnimatorLayerBlendingMode.Override;
            layers[2].defaultWeight = 1f; layers[2].blendingMode = AnimatorLayerBlendingMode.Override; layers[2].avatarMask = MakeFingersMask();
            ctrl.layers = layers;
            var log = new StringBuilder("[Character] hunter blend tree speeds (m/s, time scale):");

            // ---- base: three locomotion moods on Speed, plus turning on the spot
            var sm = ctrl.layers[0].stateMachine;
            AnimatorState Loco(string name, string idleClip, (string clip, float target, float maxTs)[] moves, Vector3 pos)
            {
                var st = ctrl.CreateBlendTreeInController(name, out var bt, 0);
                bt.blendType = BlendTreeType.Simple1D; bt.blendParameter = "Speed"; bt.useAutomaticThresholds = false;
                bt.AddChild(C(idleClip), 0f);
                foreach (var (clip, target, maxTs) in moves)
                {
                    var (ts, v) = Fit(clip, target, maxTs);
                    bt.AddChild(C(clip), v);
                    var ch = bt.children; ch[ch.Length - 1].timeScale = ts; bt.children = ch;
                    log.Append($"\n  {name,-8} {clip,-10} target {target:F2} -> {v:F2} (x{ts:F2}, natural {NaturalSpeed(clip):F2})");
                }
                st.iKOnFeet = true; st.writeDefaultValues = true; st.tag = "Loco";
                Place(sm, st, pos);
                return st;
            }
            var patrol = Loco("Patrol", "H_Idle", new[] { ("H_Walk", HunterWalk, MaxTimeScale), ("Run_F", 3.4f, MaxTimeScale), ("Sprint_F", HunterChase, 1.75f) }, new Vector3(300, 120));
            var search = Loco("Search", "IdleLook", new[] { ("H_Search", NaturalSpeed("H_Search"), MaxTimeScale), ("H_Walk", HunterWalk + 0.4f, MaxTimeScale), ("Sprint_F", HunterChase, 1.75f) }, new Vector3(300, 260));
            var alert = Loco("Alert", "H_AlertIdle", new[] { ("H_Walk", HunterWalk, MaxTimeScale), ("Run_F", 3.4f, MaxTimeScale), ("Sprint_F", HunterChase, 1.75f) }, new Vector3(300, -20));
            sm.defaultState = patrol;

            var turnClip = C("H_Turn");
            float yaw = ClipYaw(turnClip);
            float rate = turnClip != null && turnClip.length > 0f ? Mathf.Abs(yaw) / turnClip.length : 45f;
            var turn = ctrl.CreateBlendTreeInController("Turn", out var tt, 0);
            tt.blendType = BlendTreeType.Simple1D; tt.blendParameter = "TurnSpeed"; tt.useAutomaticThresholds = false;
            tt.AddChild(turnClip, -rate); tt.AddChild(C("H_Idle"), 0f); tt.AddChild(turnClip, rate);
            var tch = tt.children;
            bool clipTurnsRight = yaw > 0f;
            tch[0].mirror = clipTurnsRight;    // negative TurnSpeed = left turn
            tch[2].mirror = !clipTurnsRight;
            tt.children = tch;
            turn.iKOnFeet = true; turn.writeDefaultValues = true; turn.tag = "Turn";
            Place(sm, turn, new Vector3(650, 120));
            log.Append($"\n  Turn     H_Turn     {yaw:F0} deg over {(turnClip != null ? turnClip.length : 0f):F2} s -> +-{rate:F0} deg/s (source turns {(clipTurnsRight ? "right" : "left")})");

            void Cond(AnimatorStateTransition t, params (AnimatorConditionMode m, float v, string p)[] cs) { foreach (var c in cs) t.AddCondition(c.m, c.v, c.p); }
            const AnimatorConditionMode If = AnimatorConditionMode.If, IfNot = AnimatorConditionMode.IfNot,
                                        Gt = AnimatorConditionMode.Greater, Lt = AnimatorConditionMode.Less;
            Cond(T(patrol, alert, 0.3f), (If, 0, "Alert"));
            Cond(T(search, alert, 0.25f), (If, 0, "Alert"));
            Cond(T(patrol, search, 0.4f), (If, 0, "Search"), (IfNot, 0, "Alert"));
            Cond(T(search, patrol, 0.4f), (IfNot, 0, "Search"), (IfNot, 0, "Alert"));
            Cond(T(alert, patrol, 0.5f), (IfNot, 0, "Alert"), (IfNot, 0, "Search"));
            Cond(T(alert, search, 0.5f), (IfNot, 0, "Alert"), (If, 0, "Search"));
            foreach (var from in new[] { patrol, search, alert })
            {
                Cond(T(from, turn, 0.2f), (Lt, 0.2f, "Speed"), (Gt, 25f, "TurnSpeed"));
                Cond(T(from, turn, 0.2f), (Lt, 0.2f, "Speed"), (Lt, -25f, "TurnSpeed"));
            }
            Cond(T(turn, patrol, 0.25f), (Gt, 0.4f, "Speed"));
            var tz = T(turn, patrol, 0.3f); Cond(tz, (Lt, 10f, "TurnSpeed"), (Gt, -10f, "TurnSpeed"));

            // ---- action layer (full body): strikes and the hit reaction
            var am = ctrl.layers[1].stateMachine;
            var empty = am.AddState("Empty", new Vector3(300, 160)); empty.writeDefaultValues = true;
            am.defaultState = empty;
            var over = State(am, "StrikeOverhead", C("H_StrikeOverhead"), new Vector3(650, 40), true);
            var side = State(am, "StrikeSide", C("H_StrikeSide"), new Vector3(650, 160), true, 1.1f);
            var hit = State(am, "Hit", C("H_Hit"), new Vector3(650, 300), true, 1.1f);
            over.tag = "Strike"; side.tag = "Strike"; hit.tag = "Hit";
            Cond(T(empty, over, 0.12f), (If, 0, "Strike"), (AnimatorConditionMode.Equals, 0, "StrikeType"));
            Cond(T(empty, side, 0.15f), (If, 0, "Strike"), (AnimatorConditionMode.Equals, 1, "StrikeType"));
            T(over, empty, 0.3f, 0.88f);
            T(side, empty, 0.35f, 0.85f);
            foreach (var from in new[] { empty, over, side })
            {
                T(from, hit, 0.08f).AddCondition(If, 0, "Hit");
            }
            T(hit, empty, 0.3f, 0.8f);

            // ---- hands: the right fist stays shut round the bar; the left relaxes, tightening when running
            var hm = ctrl.layers[2].stateMachine;
            var hands = ctrl.CreateBlendTreeInController("Hands", out var hb, 2);
            hb.blendType = BlendTreeType.Simple1D; hb.blendParameter = "Speed"; hb.useAutomaticThresholds = false;
            hb.AddChild(H("Hunter_HandsIdle"), 0f); hb.AddChild(H("Hunter_HandsIdle"), HunterWalk + 0.3f); hb.AddChild(H("Hunter_HandsRun"), 3.5f);
            hands.writeDefaultValues = true;
            Place(hm, hands, new Vector3(300, 120));
            hm.defaultState = hands;

            EditorUtility.SetDirty(ctrl);
            AssetDatabase.SaveAssets();
            Debug.Log(log.ToString());
            return ctrl;
        }

        /// <summary>Hunter + LOD screenshots (called from Screenshots with its Shot / Tiles helpers).</summary>
        const float TorchIntensity = 26f, TorchExtraPitch = 6f, BeamLength = 7f, BeamHalfAngle = 14f;

        /// <summary>Open cone along +Z (the light's forward) for the LightCone shader: uv.y 0 at the lens -> 1 at the end,
        /// outward normals, vertex colour = torch colour. Saved next to Hunter.fbx so the prefab can reference it.</summary>
        static Mesh TorchBeamMesh(Color c)
        {
            string path = HunterArt + "/hunter_torch_beam.asset";
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (mesh == null) { mesh = new Mesh { name = "hunter_torch_beam" }; AssetDatabase.CreateAsset(mesh, path); }
            const int Seg = 18, Rings = 8;
            float r0 = 0.035f, slope = Mathf.Tan(BeamHalfAngle * Mathf.Deg2Rad);
            var v = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var col = new List<Color>(); var tri = new List<int>();
            for (int j = 0; j <= Rings; j++)
            {
                float t = j / (float)Rings, z = 0.02f + t * BeamLength, r = r0 + z * slope;
                for (int i = 0; i <= Seg; i++)
                {
                    float a = i / (float)Seg * Mathf.PI * 2f;
                    var radial = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                    v.Add(radial * r + Vector3.forward * z);
                    n.Add((radial - Vector3.forward * slope).normalized);
                    uv.Add(new Vector2(i / (float)Seg, t));
                    col.Add(new Color(c.r, c.g, c.b, 1f));
                }
            }
            for (int j = 0; j < Rings; j++)
                for (int i = 0; i < Seg; i++)
                {
                    int a = j * (Seg + 1) + i, b = a + Seg + 1;
                    tri.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                }
            mesh.Clear();
            mesh.SetVertices(v); mesh.SetNormals(n); mesh.SetUVs(0, uv); mesh.SetColors(col); mesh.SetTriangles(tri, 0);
            mesh.RecalculateBounds();
            EditorUtility.SetDirty(mesh);
            return mesh;
        }

        static void ShootHunter(ShotFn Shot, TilesFn Tiles, Vector3 origin, Vector3 fwd, Vector3 right)
        {
            var survivor = AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/Survivor_00.prefab");
            var hunter = AssetDatabase.LoadAssetAtPath<GameObject>(HunterPrefabPath);
            Vector3 Mid(float y) => origin + Vector3.up * y;
            if (survivor != null)
                Tiles("lod_compare", new[]
                {
                    P("lod0", 1.0f, null), P("lod1", 1.0f, p => p.GetComponent<LODGroup>()?.ForceLOD(1)),
                    P("lod0", 1.0f, null), P("lod1", 1.0f, p => p.GetComponent<LODGroup>()?.ForceLOD(1)),
                }, () => Mid(1.2f) + fwd * 2.6f + right * 0.8f, () => Mid(0.92f), 40f, 4, 1, 450, 800,
                hunter != null ? new List<GameObject> { survivor, survivor, hunter, hunter } : new List<GameObject> { survivor, survivor });
            if (hunter == null) { Debug.LogWarning("[Character] no Hunter.prefab - hunter shots skipped"); return; }
            var set = new List<GameObject> { hunter };
            float At(string clip, float f) => Clips.TryGetValue(clip, out var c) ? c.length * f : 0.6f;
            Action<Animator> Spd(float v, bool alert = false, bool search = false) => p => { p.SetFloat("Speed", v); p.SetBool("Alert", alert); p.SetBool("Search", search); };

            Shot("hunter_full", new[] { P("idle", 1.2f, null) }, () => Mid(1.25f) + fwd * 3.0f + right * 1.1f, () => Mid(0.98f), 40f, 900, 1200, only: 0, set: set);
            Shot("hunter_face", new[] { P("idle", 0.8f, null) }, () => Mid(1.86f) + fwd * 1.15f + right * 0.4f, () => Mid(1.68f), 30f, 1000, 1000, only: 0, set: set);
            Shot("hunter_torch", new[] { P("idle", 1.2f, null) }, () => Mid(1.55f) + right * 2.4f - fwd * 1.2f, () => Mid(0.6f) + fwd * 3.5f, 70f, 1200, 800, only: 0, set: set);
            Shot("hunter_back", new[] { P("idle", 1.2f, null) }, () => Mid(1.8f) - fwd * 3.0f + right * 1.0f, () => Mid(1.0f), 42f, 900, 1200, only: 0, set: set);
            Tiles("hunter_locomotion", new[]
            {
                P("patrol", 1.3f, Spd(HunterWalk)), P("search", 1.3f, Spd(1.0f, search: true)),
                P("chase", 1.1f, Spd(HunterChase, alert: true)), P("turn", 0.9f, p => p.SetFloat("TurnSpeed", 60f)),
            }, () => Mid(1.0f) + right * 2.6f, () => Mid(0.95f), 58f, 4, 1, 450, 700, set);
            Tiles("hunter_actions", new[]
            {
                P("strike_overhead", 0.4f, Spd(0f, alert: true), p => { p.SetInteger("StrikeType", 0); p.SetTrigger("Strike"); }, At("H_StrikeOverhead", 0.36f) + 0.12f),
                P("strike_side", 0.4f, Spd(0f, alert: true), p => { p.SetInteger("StrikeType", 1); p.SetTrigger("Strike"); }, At("H_StrikeSide", 0.5f) + 0.15f),
                P("hit", 0.4f, Spd(0f, alert: true), p => p.SetTrigger("Hit"), At("H_Hit", 0.3f) + 0.08f),
                P("look_around", 1.6f, Spd(0f, search: true)),
            }, () => Mid(1.35f) + fwd * 3.0f + right * 2.0f, () => Mid(1.0f), 46f, 2, 2, 800, 500, set);
            Tiles("hunter_alert_wind", new[]
            {
                P("alert_idle", 1.0f, Spd(0f, alert: true)),
                P("overhead_windup", 0.4f, Spd(0f, alert: true), p => { p.SetInteger("StrikeType", 0); p.SetTrigger("Strike"); }, At("H_StrikeOverhead", 0.22f) + 0.12f),
            }, () => Mid(1.4f) + fwd * 3.2f + right * 0.6f, () => Mid(1.05f), 44f, 2, 1, 600, 800, set);
        }
    }
}
