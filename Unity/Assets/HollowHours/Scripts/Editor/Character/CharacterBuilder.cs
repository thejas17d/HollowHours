// Hollow Hours - character pipeline (owner: character). Idempotent, batchmode-safe.
//   Unity.exe -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.CharacterBuilder.BuildAll
//   Unity.exe -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.CharacterBuilder.BuildAndShoot
// Needs the art copied in first: python -I tools/character/pack_unity_character.py (full chain: tools/character/README in the
// header of each tool: fetch_character_assets -> setup_mpfb -> build_survivors -> prep_mocap -> convert_anims -> pack).
//
// BuildAll():
//   1. textures + a generated skin-pore detail normal          (Art/Characters, git-ignored)
//   2. materials  HollowHours/Character shader                 (Prefabs/Characters/Materials)
//   3. survivor FBX -> Humanoid avatars with explicit bone maps and an enforced T-pose; material remaps
//   4. animation FBX (mocap: 100STYLE + CMU, Quaternius UAL) -> Humanoid clips, in place, loops, cycle phases
//   5. Animation/HH_Survivor.controller (contract parameters, blend trees, layers) + HH_UpperBody.mask
//   6. Prefabs/Characters/Survivor_NN.prefab (CharacterVisuals, EyeAnchor) + portraits + Data/SurvivorCatalog.asset
// Screenshots(): poses every survivor in CityTest_Alley01 at PlayerSpawns through the real controller, renders to
//   art/renders/character/ with a temporary camera, never saves the scene.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HollowHours.Character;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace HollowHours.EditorTools
{
    public static class CharacterBuilder
    {
        const string HH = "Assets/HollowHours";
        const string CharArt = HH + "/Art/Characters";
        const string AnimArt = HH + "/Art/Animations";
        const string SharedArt = CharArt + "/Shared";
        const string PortraitDir = CharArt + "/Portraits";
        const string PrefabDir = HH + "/Prefabs/Characters";
        const string MatDir = PrefabDir + "/Materials";
        const string AnimDir = HH + "/Animation";
        const string ControllerPath = AnimDir + "/HH_Survivor.controller";
        const string UpperMaskPath = AnimDir + "/HH_UpperBody.mask";
        const string ScenePath = HH + "/Scenes/CityTest_Alley01.unity";
        const string ShaderName = "HollowHours/Character";
        const string PoreTexPath = SharedArt + "/HH_SkinPores_N.png";
        const string ImportSig = "hh-character-v7";   // bump to force re-applying import settings

        // ------------------------------------------------------------------------------------------ data
        [Serializable]
        class Facts
        {
            public string id = "", name_en = "", name_jp = "", blurb = "";
            public int index;
            public float height = 1.7f, top_with_hair, head_bone_z;
            public int total_tris;
            public string[] materials = new string[0];
            public float[] eye_center = new float[0];
        }

        class Survivor
        {
            public string folder, tag, fbx;
            public Facts facts;
            public Material skin, cloth, face, hair;
            public GameObject prefab;
            public Texture2D portrait;
        }

        // target speeds (m/s) from the Animator contract (docs/ARCHITECTURE.md) / PlayerMotor defaults
        const float WalkSpeed = 1.4f, RunSpeed = 3.2f, SprintSpeed = 5.2f, CrouchSpeed = 1.2f, CrawlSpeed = 0.6f;
        const float MinTimeScale = 0.6f, MaxTimeScale = 1.6f, MaxCrawlTimeScale = 2.2f;

        // clip name -> (fbx path, take suffix). Mocap clips come one per file (art/anim/fbx), UAL clips by take name.
        static readonly string[] MocapClips =
        {
            "Idle", "IdleTense", "IdleLook", "Walk_F", "Walk_B", "Strafe_L", "Strafe_R", "Run_F", "Run_B", "Sprint_F",
            "Crouch_Idle", "Crouch_F", "Crouch_B", "Crouch_L", "Crouch_R", "GoDown", "DownedIdle", "Crawl", "GetUp",
            "LieProne", "WakeUp", "PullLever",
        };
        static readonly (string file, string take, string name, bool loop)[] UalClips =
        {
            ("UAL1_Standard", "Jump_Start", "Jump_Start", false),
            ("UAL1_Standard", "Jump_Loop", "Jump_Loop", true),
            ("UAL1_Standard", "Jump_Land", "Jump_Land", false),
            ("UAL1_Standard", "Death01", "Death01", false),
            ("UAL1_Standard", "Interact", "Interact", false),
            ("UAL1_Standard", "PickUp_Table", "PickUp_Table", false),
            ("UAL1_Standard", "Fixing_Kneeling", "Fixing_Kneeling", true),
            ("UAL1_Standard", "Push_Loop", "Push_Loop", true),
            ("UAL2_Standard", "LayToIdle", "LayToIdle", false),
        };

        static readonly Dictionary<string, AnimationClip> Clips = new Dictionary<string, AnimationClip>();
        // mocap clip -> (measured source speed m/s from manifest.json, source avatar humanScale)
        static readonly Dictionary<string, (float speed, float scale)> SourceSpeed = new Dictionary<string, (float, float)>();
        static float _humanScale = 1f;

        // ------------------------------------------------------------------------------------------ entry points
        [MenuItem("Hollow Hours/Character/Build All")]
        public static void BuildAll()
        {
            var t0 = DateTime.Now;
            var survivors = FindSurvivors();
            if (survivors.Count == 0)
            {
                Debug.LogWarning("[Character] no survivors in " + CharArt + " - run: python -I tools/character/blender_char.py " +
                                 "tools/blender/character/build_survivors.py && python -I tools/character/pack_unity_character.py");
                return;
            }
            EnsureFolder(PrefabDir); EnsureFolder(MatDir); EnsureFolder(AnimDir); EnsureFolder(SharedArt); EnsureFolder(PortraitDir);
            EnsureFolder(HH + "/Data");

            MakePoreTexture();
            foreach (var s in survivors) SetupTextures(s);
            foreach (var s in survivors) MakeMaterials(s);
            foreach (var s in survivors) ImportSurvivorModel(s);
            ImportAnimations();
            MeasureHumanScale(survivors);
            var mask = MakeUpperBodyMask();
            var ctrl = BuildController(mask);
            foreach (var s in survivors) BuildPrefab(s, ctrl);
            foreach (var s in survivors) RenderPortrait(s);
            BuildCatalog(survivors);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Character] BuildAll done: {survivors.Count} survivors, {Clips.Count} clips ({(DateTime.Now - t0).TotalSeconds:F0} s)");
        }

        [MenuItem("Hollow Hours/Character/Build + Screenshots")]
        public static void BuildAndShoot()
        {
            BuildAll();
            Screenshots();
        }

        // ------------------------------------------------------------------------------------------ helpers
        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        static string Abs(string assetPath) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));

        static string FileSig(string assetPath)
        {
            var fi = new FileInfo(Abs(assetPath));
            return fi.Exists ? $"{ImportSig}:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}" : ImportSig;
        }

        static List<Survivor> FindSurvivors()
        {
            var list = new List<Survivor>();
            if (!AssetDatabase.IsValidFolder(CharArt)) return list;
            foreach (var dir in AssetDatabase.GetSubFolders(CharArt).OrderBy(d => d))
            {
                string tag = Path.GetFileName(dir);
                if (!tag.StartsWith("Survivor_")) continue;
                string fbx = $"{dir}/{tag}.fbx", json = Abs($"{dir}/{tag}.json");
                if (!File.Exists(Abs(fbx)) || !File.Exists(json)) { Debug.LogWarning("[Character] incomplete " + dir); continue; }
                var f = JsonUtility.FromJson<Facts>(File.ReadAllText(json, Encoding.UTF8));
                list.Add(new Survivor { folder = dir, tag = tag, fbx = fbx, facts = f });
            }
            return list.OrderBy(s => s.facts.index).ToList();
        }

        // ------------------------------------------------------------------------------------------ 1. textures
        static void MakePoreTexture()
        {
            if (!File.Exists(Abs(PoreTexPath)))
            {
                const int n = 256;
                var rnd = new System.Random(1717);
                var h = new float[n * n];
                // pores: small soft pits, plus fine noise and faint cross-hatched micro lines (skin "tension lines")
                for (int k = 0; k < 1500; k++)
                {
                    int cx = rnd.Next(n), cy = rnd.Next(n);
                    float r = 0.9f + (float)rnd.NextDouble() * 1.3f, d = 0.5f + (float)rnd.NextDouble() * 0.6f;
                    for (int dy = -4; dy <= 4; dy++)
                        for (int dx = -4; dx <= 4; dx++)
                        {
                            int x = (cx + dx + n) % n, y = (cy + dy + n) % n;
                            h[y * n + x] -= d * Mathf.Exp(-(dx * dx + dy * dy) / (r * r));
                        }
                }
                for (int i = 0; i < h.Length; i++) h[i] += ((float)rnd.NextDouble() - 0.5f) * 0.18f;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float u = x / (float)n * Mathf.PI * 2f, v = y / (float)n * Mathf.PI * 2f;
                        h[y * n + x] += 0.08f * Mathf.Sin(u * 23f + v * 17f) + 0.06f * Mathf.Sin(u * -19f + v * 29f);
                    }
                var tex = new Texture2D(n, n, TextureFormat.RGB24, false, true);
                var px = new Color32[n * n];
                const float strength = 1.6f;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float hx = h[y * n + (x + 1) % n] - h[y * n + (x - 1 + n) % n];
                        float hy = h[((y + 1) % n) * n + x] - h[((y - 1 + n) % n) * n + x];
                        var nv = new Vector3(-hx * strength, -hy * strength, 1f).normalized;
                        px[y * n + x] = new Color32((byte)((nv.x * 0.5f + 0.5f) * 255), (byte)((nv.y * 0.5f + 0.5f) * 255), (byte)((nv.z * 0.5f + 0.5f) * 255), 255);
                    }
                tex.SetPixels32(px); tex.Apply();
                File.WriteAllBytes(Abs(PoreTexPath), tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(PoreTexPath, ImportAssetOptions.ForceSynchronousImport);
            }
            var ti = (TextureImporter)AssetImporter.GetAtPath(PoreTexPath);
            if (ti.userData != ImportSig)
            {
                ti.textureType = TextureImporterType.NormalMap; ti.wrapMode = TextureWrapMode.Repeat; ti.mipmapEnabled = true;
                ti.maxTextureSize = 256; ti.anisoLevel = 2; ti.userData = ImportSig;
                ti.SaveAndReimport();
            }
        }

        enum TexKind { Albedo, AlbedoCutout, Mask, Normal, Portrait }

        static void SetupTexture(string path, TexKind kind)
        {
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) return;
            string sig = FileSig(path) + ":" + kind;
            if (ti.userData == sig) return;
            ti.textureType = kind == TexKind.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            ti.sRGBTexture = kind == TexKind.Albedo || kind == TexKind.AlbedoCutout || kind == TexKind.Portrait;
            ti.alphaSource = kind == TexKind.Normal ? TextureImporterAlphaSource.None : TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = kind == TexKind.AlbedoCutout || kind == TexKind.Portrait;
            ti.mipmapEnabled = kind != TexKind.Portrait;
            ti.mipMapsPreserveCoverage = kind == TexKind.AlbedoCutout;
            ti.alphaTestReferenceValue = 0.45f;
            ti.wrapMode = TextureWrapMode.Clamp;
            ti.anisoLevel = kind == TexKind.Portrait ? 0 : 2;
            ti.maxTextureSize = kind == TexKind.Portrait ? 512 : 2048;
            ti.textureCompression = TextureImporterCompression.Compressed;
            ti.isReadable = false;
            ti.streamingMipmaps = false;
            ti.userData = sig;
            ti.SaveAndReimport();
        }

        static Texture2D Tex(Survivor s, string suffix) =>
            AssetDatabase.LoadAssetAtPath<Texture2D>($"{s.folder}/{s.facts.id}_{suffix}.png");

        static void SetupTextures(Survivor s)
        {
            string p(string suffix) => $"{s.folder}/{s.facts.id}_{suffix}.png";
            SetupTexture(p("Skin_Albedo"), TexKind.Albedo);
            SetupTexture(p("Skin_Mask"), TexKind.Mask);
            SetupTexture(p("Cloth_Albedo"), TexKind.Albedo);
            SetupTexture(p("Cloth_Mask"), TexKind.Mask);
            SetupTexture(p("Cloth_Normal"), TexKind.Normal);
            SetupTexture(p("Face_Albedo"), TexKind.AlbedoCutout);
            SetupTexture(p("Face_Mask"), TexKind.Mask);
            SetupTexture(p("Hair_Albedo"), TexKind.AlbedoCutout);
            SetupTexture(p("Hair_Normal"), TexKind.Normal);
        }

        // ------------------------------------------------------------------------------------------ 2. materials
        static Material LoadOrCreateMaterial(string name, Shader shader)
        {
            string path = $"{MatDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null)
            {
                m = new Material(shader) { name = name };
                AssetDatabase.CreateAsset(m, path);
            }
            m.shader = shader;
            m.shaderKeywords = new string[0];
            return m;
        }

        static void SetModel(Material m, int model)
        {
            m.SetFloat("_Model", model);
            string[] kw = { "_MODEL_CLOTH", "_MODEL_SKIN", "_MODEL_HAIR" };
            for (int i = 0; i < kw.Length; i++) { if (i == model) m.EnableKeyword(kw[i]); else m.DisableKeyword(kw[i]); }
        }

        static void SetToggle(Material m, string prop, string keyword, bool on)
        {
            m.SetFloat(prop, on ? 1f : 0f);
            if (on) m.EnableKeyword(keyword); else m.DisableKeyword(keyword);
        }

        static void SetCutout(Material m, float cutoff, bool twoSided, bool a2c)
        {
            SetToggle(m, "_AlphaClip", "_ALPHATEST_ON", true);
            m.SetFloat("_Cutoff", cutoff);
            m.SetFloat("_Cull", twoSided ? (float)CullMode.Off : (float)CullMode.Back);
            m.SetFloat("_AlphaToMask", a2c ? 1f : 0f);
            m.renderQueue = (int)RenderQueue.AlphaTest;
            m.SetOverrideTag("RenderType", "TransparentCutout");
        }

        static void MakeMaterials(Survivor s)
        {
            var shader = Shader.Find(ShaderName);
            if (shader == null) throw new Exception("shader not found: " + ShaderName);
            string id = s.facts.id;
            var pores = AssetDatabase.LoadAssetAtPath<Texture2D>(PoreTexPath);

            var skin = s.skin = LoadOrCreateMaterial(id + "_Skin", shader);
            SetModel(skin, 1);
            skin.SetTexture("_BaseMap", Tex(s, "Skin_Albedo"));
            skin.SetTexture("_MaskMap", Tex(s, "Skin_Mask"));
            skin.SetColor("_BaseColor", Color.white);
            skin.SetFloat("_Smoothness", 1.0f);
            skin.SetFloat("_OcclusionStrength", 1f);
            SetToggle(skin, "_UseNormalMap", "_NORMALMAP", false);
            SetToggle(skin, "_UseDetail", "_DETAIL", pores != null);
            skin.SetTexture("_DetailNormalMap", pores);
            skin.SetFloat("_DetailNormalScale", 0.45f);
            skin.SetFloat("_DetailTiling", 34f);
            skin.SetColor("_SSSColor", new Color(0.92f, 0.36f, 0.22f, 1f));
            skin.SetFloat("_ScatterWidth", 0.55f);
            skin.SetFloat("_CavityStrength", 0.6f);
            skin.SetFloat("_SpecularLevel", 0.028f);
            skin.SetFloat("_WetResponse", 0.45f);
            skin.SetFloat("_Cull", (float)CullMode.Back);
            skin.renderQueue = (int)RenderQueue.Geometry;

            var cloth = s.cloth = LoadOrCreateMaterial(id + "_Cloth", shader);
            SetModel(cloth, 0);
            cloth.SetTexture("_BaseMap", Tex(s, "Cloth_Albedo"));
            cloth.SetTexture("_MaskMap", Tex(s, "Cloth_Mask"));
            var cn = Tex(s, "Cloth_Normal");
            cloth.SetTexture("_BumpMap", cn);
            SetToggle(cloth, "_UseNormalMap", "_NORMALMAP", cn != null);
            cloth.SetFloat("_BumpScale", 1f);
            SetToggle(cloth, "_UseDetail", "_DETAIL", false);
            cloth.SetFloat("_Metallic", 1f);
            cloth.SetFloat("_Smoothness", 1f);
            cloth.SetFloat("_OcclusionStrength", 1f);
            cloth.SetFloat("_SheenStrength", 0.3f);
            cloth.SetFloat("_WetResponse", 0.75f);
            cloth.SetFloat("_WetDarken", 0.35f);
            cloth.SetFloat("_Cull", (float)CullMode.Back);
            cloth.renderQueue = (int)RenderQueue.Geometry;

            var face = s.face = LoadOrCreateMaterial(id + "_Face", shader);
            SetModel(face, 0);
            face.SetTexture("_BaseMap", Tex(s, "Face_Albedo"));
            face.SetTexture("_MaskMap", Tex(s, "Face_Mask"));
            SetToggle(face, "_UseNormalMap", "_NORMALMAP", false);
            SetToggle(face, "_UseDetail", "_DETAIL", false);
            face.SetFloat("_Metallic", 0f);
            face.SetFloat("_Smoothness", 1f);
            face.SetFloat("_SheenStrength", 0f);
            face.SetFloat("_WetResponse", 0f);
            SetCutout(face, 0.4f, true, true);

            var hair = s.hair = LoadOrCreateMaterial(id + "_Hair", shader);
            SetModel(hair, 2);
            hair.SetTexture("_BaseMap", Tex(s, "Hair_Albedo"));
            hair.SetTexture("_MaskMap", null);
            var hn = Tex(s, "Hair_Normal");
            hair.SetTexture("_BumpMap", hn);
            SetToggle(hair, "_UseNormalMap", "_NORMALMAP", hn != null);
            SetToggle(hair, "_UseDetail", "_DETAIL", false);
            hair.SetFloat("_Smoothness", 1f);
            hair.SetFloat("_HairStrandAxis", 0f);
            hair.SetColor("_HairSpecColor", new Color(0.78f, 0.74f, 0.70f, 1f));
            hair.SetFloat("_HairSpecStrength", 0.4f);
            hair.SetFloat("_WetResponse", 0.6f);
            hair.SetFloat("_WetDarken", 0.25f);
            SetCutout(hair, 0.42f, true, true);

            foreach (var m in new[] { skin, cloth, face, hair }) EditorUtility.SetDirty(m);
        }

        // ------------------------------------------------------------------------------------------ 3./4. avatars
        static readonly string[] Fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
        static readonly string[] FingerSeg = { "Proximal", "Intermediate", "Distal" };

        static Dictionary<string, string> UnrealMap(string head, bool fingers)
        {
            var m = new Dictionary<string, string>
            {
                { "Hips", "pelvis" }, { "Spine", "spine_01" }, { "Chest", "spine_02" }, { "UpperChest", "spine_03" },
                { "Neck", "neck_01" }, { "Head", head },
            };
            string[] ue = { "thumb", "index", "middle", "ring", "pinky" };
            foreach (var (side, s) in new[] { ("Left", "l"), ("Right", "r") })
            {
                m[side + "Shoulder"] = "clavicle_" + s; m[side + "UpperArm"] = "upperarm_" + s;
                m[side + "LowerArm"] = "lowerarm_" + s; m[side + "Hand"] = "hand_" + s;
                m[side + "UpperLeg"] = "thigh_" + s; m[side + "LowerLeg"] = "calf_" + s;
                m[side + "Foot"] = "foot_" + s; m[side + "Toes"] = "ball_" + s;
                if (!fingers) continue;
                for (int f = 0; f < 5; f++)
                    for (int k = 0; k < 3; k++)
                        m[$"{side} {Fingers[f]} {FingerSeg[k]}"] = $"{ue[f]}_0{k + 1}_{s}";
            }
            return m;
        }

        static Dictionary<string, string> Style100Map()
        {
            var m = new Dictionary<string, string>
            {
                { "Hips", "Hips" }, { "Spine", "Chest" }, { "Chest", "Chest3" }, { "UpperChest", "Chest4" },
                { "Neck", "Neck" }, { "Head", "Head" },
            };
            foreach (var side in new[] { "Left", "Right" })
            {
                m[side + "Shoulder"] = side + "Collar"; m[side + "UpperArm"] = side + "Shoulder";
                m[side + "LowerArm"] = side + "Elbow"; m[side + "Hand"] = side + "Wrist";
                m[side + "UpperLeg"] = side + "Hip"; m[side + "LowerLeg"] = side + "Knee";
                m[side + "Foot"] = side + "Ankle"; m[side + "Toes"] = side + "Toe";
            }
            return m;
        }

        static Dictionary<string, string> CmuMap()
        {
            var m = new Dictionary<string, string>
            {
                { "Hips", "root" }, { "Spine", "upperback" }, { "Chest", "thorax" }, { "Neck", "lowerneck" }, { "Head", "head" },
            };
            foreach (var (side, s) in new[] { ("Left", "l"), ("Right", "r") })
            {
                m[side + "Shoulder"] = s + "clavicle"; m[side + "UpperArm"] = s + "humerus";
                m[side + "LowerArm"] = s + "radius"; m[side + "Hand"] = s + "wrist";
                m[side + "UpperLeg"] = s + "femur"; m[side + "LowerLeg"] = s + "tibia";
                m[side + "Foot"] = s + "foot"; m[side + "Toes"] = s + "toes";
            }
            return m;
        }

        static Transform FindDeep(Transform root, string name)
        {
            if (root.name == name) return root;
            foreach (Transform c in root) { var r = FindDeep(c, name); if (r != null) return r; }
            return null;
        }

        static void Aim(Transform bone, Transform child, Vector3 dir)
        {
            if (bone == null || child == null) return;
            var cur = child.position - bone.position;
            if (cur.sqrMagnitude < 1e-8f) return;
            bone.rotation = Quaternion.FromToRotation(cur.normalized, dir.normalized) * bone.rotation;
        }

        /// <summary>Rotate the arm chains horizontal and the legs straight down (Unity's Humanoid reference pose).</summary>
        static void EnforceTPose(Transform root, Dictionary<string, string> map)
        {
            Transform B(string human) => map.TryGetValue(human, out var n) ? FindDeep(root, n) : null;
            var lu = B("LeftUpperArm"); var ru = B("RightUpperArm");
            if (lu == null || ru == null) return;
            var leftDir = lu.position - ru.position; leftDir.y = 0;
            if (leftDir.sqrMagnitude < 1e-6f) return;
            leftDir.Normalize();
            foreach (var (side, dir) in new[] { ("Left", leftDir), ("Right", -leftDir) })
            {
                Aim(B(side + "UpperArm"), B(side + "LowerArm"), dir);
                Aim(B(side + "LowerArm"), B(side + "Hand"), dir);
                var mid = B(side + " Middle Proximal");
                if (mid != null) Aim(B(side + "Hand"), mid, dir);
                Aim(B(side + "UpperLeg"), B(side + "LowerLeg"), Vector3.down);
                Aim(B(side + "LowerLeg"), B(side + "Foot"), Vector3.down);
            }
        }

        static HumanDescription MakeHumanDescription(GameObject model, Dictionary<string, string> map, out int mapped)
        {
            var inst = Object.Instantiate(model);
            inst.name = model.name;
            inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            inst.transform.localScale = Vector3.one;
            EnforceTPose(inst.transform, map);
            var skeleton = new List<SkeletonBone>();
            foreach (var t in inst.GetComponentsInChildren<Transform>(true))
                skeleton.Add(new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale });
            var human = new List<HumanBone>();
            foreach (var kv in map)
                if (FindDeep(inst.transform, kv.Value) != null)
                    human.Add(new HumanBone { humanName = kv.Key, boneName = kv.Value, limit = new HumanLimit { useDefaultValues = true } });
            mapped = human.Count;
            Object.DestroyImmediate(inst);
            return new HumanDescription
            {
                human = human.ToArray(), skeleton = skeleton.ToArray(),
                upperArmTwist = 0.5f, lowerArmTwist = 0.5f, upperLegTwist = 0.5f, lowerLegTwist = 0.5f,
                armStretch = 0.05f, legStretch = 0.05f, feetSpacing = 0f, hasTranslationDoF = false,
            };
        }

        static void ImportSurvivorModel(Survivor s)
        {
            var mi = (ModelImporter)AssetImporter.GetAtPath(s.fbx);
            string sig = FileSig(s.fbx);
            if (mi.userData == sig) return;
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(s.fbx);
            var hd = MakeHumanDescription(model, UnrealMap("head", true), out int mapped);
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.importBlendShapes = false; mi.importVisibility = false; mi.importCameras = false; mi.importLights = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;
            mi.isReadable = false;
            mi.importNormals = ModelImporterNormals.Import;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.skinWeights = ModelImporterSkinWeights.Standard;
            mi.optimizeGameObjects = false;
            mi.importAnimation = false;
            mi.animationType = ModelImporterAnimationType.Human;
            mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            mi.humanDescription = hd;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
            string id = s.facts.id;
            mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), id + "_Skin"), s.skin);
            mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), id + "_Cloth"), s.cloth);
            mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), id + "_Face"), s.face);
            mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), id + "_Hair"), s.hair);
            mi.userData = sig;
            mi.SaveAndReimport();
            var avatar = AssetDatabase.LoadAllAssetsAtPath(s.fbx).OfType<Avatar>().FirstOrDefault();
            Debug.Log($"[Character] {s.tag}: avatar {(avatar != null && avatar.isValid && avatar.isHuman ? "OK" : "INVALID")} ({mapped} bones)");
        }

        static string MocapRig(string clipFbx)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(clipFbx);
            if (go == null) return null;
            if (FindDeep(go.transform, "lfemur") != null) return "cmu";
            if (FindDeep(go.transform, "LeftHip") != null) return "100style";
            return null;
        }

        static Dictionary<string, object> LoadManifest()
        {
            string p = Abs(AnimArt + "/Mocap/manifest.json");
            if (!File.Exists(p)) return new Dictionary<string, object>();
            return MiniJson.Parse(File.ReadAllText(p)) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        static float Num(object o, float def = 0f) => o == null ? def : Convert.ToSingle(o, System.Globalization.CultureInfo.InvariantCulture);

        static ModelImporterClipAnimation ClipSettings(ModelImporterClipAnimation src, string name, bool loop, float phase)
        {
            var c = src;
            c.name = name;
            c.loopTime = loop;
            c.loopPose = loop;
            if (loop && c.lastFrame - c.firstFrame > 4) c.lastFrame -= 1;   // last frame repeats the first in the cut loops
            c.cycleOffset = loop ? phase : 0f;
            // in place: rotation and height baked into the pose (as authored: the prep step turned every clip to face +Z
            // and put the floor at y = 0); planar motion goes to root motion, which the game ignores (applyRootMotion off)
            c.lockRootRotation = true; c.keepOriginalOrientation = true; c.rotationOffset = 0f;
            c.lockRootHeightY = true; c.keepOriginalPositionY = true; c.heightFromFeet = false; c.heightOffset = 0f;
            c.lockRootPositionXZ = false; c.keepOriginalPositionXZ = false;
            c.mirror = false;
            c.maskType = ClipAnimationMaskType.None;
            return c;
        }

        static void ImportAnimations()
        {
            Clips.Clear(); SourceSpeed.Clear();
            var manifest = LoadManifest();
            var maps = new Dictionary<string, Dictionary<string, string>> { { "cmu", CmuMap() }, { "100style", Style100Map() } };
            foreach (var name in MocapClips)
            {
                string path = $"{AnimArt}/Mocap/{name}.fbx";
                var mi = AssetImporter.GetAtPath(path) as ModelImporter;
                if (mi == null) { Debug.LogWarning("[Character] missing clip " + path); continue; }
                var info = manifest.TryGetValue(name, out var o) ? o as Dictionary<string, object> : null;
                bool loop = info != null && info.TryGetValue("loop", out var l) && l is bool b && b;
                float phase = info != null && info.TryGetValue("phase", out var ph) ? Num(ph) : 0f;
                string sig = FileSig(path) + ":" + phase.ToString("F3");
                if (mi.userData != sig)
                {
                    string rig = MocapRig(path);
                    if (rig == null) { Debug.LogError("[Character] unknown rig in " + path); continue; }
                    var hd = MakeHumanDescription(AssetDatabase.LoadAssetAtPath<GameObject>(path), maps[rig], out _);
                    SetupAnimImporter(mi, hd);
                    var takes = mi.defaultClipAnimations;
                    if (takes.Length == 0) { mi.SaveAndReimport(); takes = mi.defaultClipAnimations; }
                    if (takes.Length == 0) { Debug.LogError("[Character] no take in " + path); continue; }
                    mi.clipAnimations = new[] { ClipSettings(takes[0], name, loop, phase) };
                    mi.userData = sig;
                    mi.SaveAndReimport();
                }
                var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().FirstOrDefault(c => c.name == name);
                if (clip != null) Clips[name] = clip; else Debug.LogError("[Character] clip not imported: " + name);
                if (info != null && info.TryGetValue("speed", out var sp))
                {
                    var src = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                    var sa = src.GetComponent<Animator>();
                    float scale = sa != null && sa.avatar != null && sa.isHuman ? sa.humanScale : 1f;
                    Object.DestroyImmediate(src);
                    SourceSpeed[name] = (Num(sp), scale);
                }
            }

            foreach (var file in UalClips.Select(c => c.file).Distinct())
            {
                string path = $"{AnimArt}/UAL/{file}.fbx";
                var mi = AssetImporter.GetAtPath(path) as ModelImporter;
                if (mi == null) { Debug.LogWarning("[Character] missing " + path); continue; }
                var want = UalClips.Where(c => c.file == file).ToArray();
                string sig = FileSig(path);
                if (mi.userData != sig)
                {
                    var hd = MakeHumanDescription(AssetDatabase.LoadAssetAtPath<GameObject>(path), UnrealMap("Head", true), out _);
                    SetupAnimImporter(mi, hd);
                    var takes = mi.defaultClipAnimations;
                    if (takes.Length == 0) { mi.SaveAndReimport(); takes = mi.defaultClipAnimations; }
                    var list = new List<ModelImporterClipAnimation>();
                    foreach (var w in want)
                    {
                        var take = takes.FirstOrDefault(t => t.takeName == w.take || t.takeName.EndsWith("|" + w.take));
                        if (take == null) { Debug.LogError($"[Character] take {w.take} not in {file}"); continue; }
                        list.Add(ClipSettings(take, w.name, w.loop, 0f));
                    }
                    mi.clipAnimations = list.ToArray();
                    mi.userData = sig;
                    mi.SaveAndReimport();
                }
                foreach (var clip in AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>())
                    if (want.Any(w => w.name == clip.name)) Clips[clip.name] = clip;
            }
            var sb = new StringBuilder("[Character] clips:");
            foreach (var kv in Clips.OrderBy(k => k.Key))
                sb.Append($"\n  {kv.Key,-16} {kv.Value.length,5:F2} s  loop {kv.Value.isLooping}" + (SourceSpeed.TryGetValue(kv.Key, out var ss) ? $"  source {ss.speed:F2} m/s, source humanScale {ss.scale:F3}" : ""));
            Debug.Log(sb.ToString());
        }

        static void SetupAnimImporter(ModelImporter mi, HumanDescription hd)
        {
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.importBlendShapes = false; mi.importVisibility = false; mi.importCameras = false; mi.importLights = false;
            mi.materialImportMode = ModelImporterMaterialImportMode.None;
            mi.importAnimation = true;
            mi.animationType = ModelImporterAnimationType.Human;
            mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            mi.humanDescription = hd;
            mi.optimizeGameObjects = false;
            mi.resampleCurves = true;
            mi.animationCompression = ModelImporterAnimationCompression.Optimal;
            mi.animationRotationError = 0.3f; mi.animationPositionError = 0.3f; mi.animationScaleError = 0.5f;
        }

        static void MeasureHumanScale(List<Survivor> survivors)
        {
            float sum = 0; int n = 0;
            foreach (var s in survivors)
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(s.fbx);
                var inst = Object.Instantiate(model);
                var a = inst.GetComponent<Animator>();
                if (a != null && a.avatar != null && a.isHuman) { sum += a.humanScale; n++; }
                Object.DestroyImmediate(inst);
            }
            _humanScale = n > 0 ? sum / n : 1f;
            Debug.Log($"[Character] mean survivor humanScale {_humanScale:F3}");
        }

        // ------------------------------------------------------------------------------------------ 5. controller
        static AvatarMask MakeUpperBodyMask()
        {
            var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(UpperMaskPath);
            if (mask == null) { mask = new AvatarMask(); AssetDatabase.CreateAsset(mask, UpperMaskPath); }
            for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
            {
                var part = (AvatarMaskBodyPart)i;
                bool on = part == AvatarMaskBodyPart.Body || part == AvatarMaskBodyPart.Head ||
                          part == AvatarMaskBodyPart.LeftArm || part == AvatarMaskBodyPart.RightArm ||
                          part == AvatarMaskBodyPart.LeftFingers || part == AvatarMaskBodyPart.RightFingers ||
                          part == AvatarMaskBodyPart.LeftHandIK || part == AvatarMaskBodyPart.RightHandIK;
                mask.SetHumanoidBodyPartActive(part, on);
            }
            mask.transformCount = 0;
            EditorUtility.SetDirty(mask);
            return mask;
        }

        static AnimationClip C(string name)
        {
            if (Clips.TryGetValue(name, out var c)) return c;
            Debug.LogError("[Character] controller: missing clip " + name);
            return null;
        }

        /// <summary>Foot speed (m/s on a survivor) of a clip played at time scale 1.</summary>
        static float NaturalSpeed(string name)
        {
            // Measured in prep_mocap (source metres/s), scaled by survivor/source body size (Humanoid retargeting
            // scales translation by humanScale). AnimationClip.averageSpeed is not used: with rotation baked as
            // "Original" it reports root-motion artefacts.
            if (SourceSpeed.TryGetValue(name, out var ss) && ss.scale > 0.01f)
                return Mathf.Max(0.05f, ss.speed * _humanScale / ss.scale);
            return 1f;
        }

        /// <summary>(time scale, resulting speed) to get as close to target as the clip allows.</summary>
        static (float ts, float speed) Fit(string name, float target, float maxTs = MaxTimeScale)
        {
            float nat = NaturalSpeed(name);
            float ts = Mathf.Clamp(target / nat, MinTimeScale, maxTs);
            return (ts, nat * ts);
        }

        static void AddChild(BlendTree tree, string clip, Vector2 pos, float ts)
        {
            tree.AddChild(C(clip), pos);
            var ch = tree.children;
            ch[ch.Length - 1].timeScale = ts;
            tree.children = ch;
        }

        static AnimatorStateTransition T(AnimatorState from, AnimatorState to, float duration, float exitTime = -1f)
        {
            var t = from.AddTransition(to);
            t.hasExitTime = exitTime >= 0f;
            if (exitTime >= 0f) t.exitTime = exitTime;
            t.hasFixedDuration = true;
            t.duration = duration;
            t.offset = 0f;
            t.interruptionSource = TransitionInterruptionSource.None;
            return t;
        }

        static void Place(AnimatorStateMachine sm, AnimatorState st, Vector3 pos)
        {
            var a = sm.states;
            for (int i = 0; i < a.Length; i++) if (a[i].state == st) a[i].position = pos;
            sm.states = a;
        }

        static AnimatorState State(AnimatorStateMachine sm, string name, Motion motion, Vector3 pos, bool footIK = true, float speed = 1f)
        {
            var s = sm.AddState(name, pos);
            s.motion = motion;
            s.iKOnFeet = footIK;
            s.speed = speed;
            s.writeDefaultValues = true;
            return s;
        }

        static AnimatorController BuildController(AvatarMask upperMask)
        {
            var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
            if (ctrl == null) ctrl = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
            // wipe in place (keeps the asset GUID that prefabs reference)
            ctrl.layers = new AnimatorControllerLayer[0];
            ctrl.parameters = new AnimatorControllerParameter[0];
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(ControllerPath))
                if (o != null && !(o is AnimatorController)) Object.DestroyImmediate(o, true);

            // contract parameters (docs/ARCHITECTURE.md) + three optional extras (Tension, Fidget, WakeUp)
            ctrl.AddParameter("Speed", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("MoveX", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("MoveZ", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("Grounded", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("VerticalSpeed", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("Crouch", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Jump", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("Downed", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Dead", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Reviving", AnimatorControllerParameterType.Bool);
            ctrl.AddParameter("Interact", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("InteractType", AnimatorControllerParameterType.Int);
            ctrl.AddParameter("TurnSpeed", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("Tension", AnimatorControllerParameterType.Float);
            ctrl.AddParameter("Fidget", AnimatorControllerParameterType.Trigger);
            ctrl.AddParameter("WakeUp", AnimatorControllerParameterType.Trigger);
            var ps = ctrl.parameters;
            foreach (var p in ps) if (p.name == "Grounded") p.defaultBool = true;
            ctrl.parameters = ps;

            ctrl.AddLayer("Base");
            ctrl.AddLayer("UpperBody");
            ctrl.AddLayer("Action");
            var layers = ctrl.layers;
            layers[0].defaultWeight = 1f;
            layers[1].defaultWeight = 1f; layers[1].avatarMask = upperMask; layers[1].blendingMode = AnimatorLayerBlendingMode.Override;
            layers[2].defaultWeight = 1f; layers[2].blendingMode = AnimatorLayerBlendingMode.Override;
            ctrl.layers = layers;

            var log = new StringBuilder("[Character] blend tree speeds (m/s, time scale):");
            BuildBaseLayer(ctrl, log);
            BuildUpperLayer(ctrl);
            BuildActionLayer(ctrl);
            EditorUtility.SetDirty(ctrl);
            AssetDatabase.SaveAssets();
            Debug.Log(log.ToString());
            return ctrl;
        }

        static void BuildBaseLayer(AnimatorController ctrl, StringBuilder log)
        {
            var sm = ctrl.layers[0].stateMachine;
            sm.anyStatePosition = new Vector3(40, 380); sm.entryPosition = new Vector3(40, 120); sm.exitPosition = new Vector3(900, 120);

            // ---- standing locomotion: 2D freeform directional on local velocity
            var loco = ctrl.CreateBlendTreeInController("Locomotion", out var lt, 0);
            lt.blendType = BlendTreeType.FreeformDirectional2D; lt.blendParameter = "MoveX"; lt.blendParameterY = "MoveZ";
            var idle = lt.CreateBlendTreeChild(Vector2.zero);
            idle.name = "Idle"; idle.blendType = BlendTreeType.Simple1D; idle.blendParameter = "Tension"; idle.useAutomaticThresholds = false;
            idle.AddChild(C("Idle"), 0f); idle.AddChild(C("IdleTense"), 1f);
            void Dir(BlendTree tree, string clip, Vector2 dir, float target, float maxTs = MaxTimeScale)
            {
                var (ts, v) = Fit(clip, target, maxTs);
                AddChild(tree, clip, dir * v, ts);
                log.Append($"\n  {tree.name,-10} {clip,-12} target {target:F2} -> {v:F2} (x{ts:F2}, natural {NaturalSpeed(clip):F2})");
            }
            Dir(lt, "Walk_F", Vector2.up, WalkSpeed);
            Dir(lt, "Run_F", Vector2.up, RunSpeed);
            Dir(lt, "Sprint_F", Vector2.up, SprintSpeed);
            Dir(lt, "Walk_B", Vector2.down, WalkSpeed);
            Dir(lt, "Run_B", Vector2.down, RunSpeed);
            Dir(lt, "Strafe_L", Vector2.left, WalkSpeed);
            Dir(lt, "Strafe_L", Vector2.left, RunSpeed);
            Dir(lt, "Strafe_R", Vector2.right, WalkSpeed);
            Dir(lt, "Strafe_R", Vector2.right, RunSpeed);
            loco.iKOnFeet = true; loco.tag = "Loco"; loco.writeDefaultValues = true;
            Place(sm, loco, new Vector3(300, 120));
            sm.defaultState = loco;

            // ---- crouch
            var crouch = ctrl.CreateBlendTreeInController("Crouch", out var ct, 0);
            ct.blendType = BlendTreeType.FreeformDirectional2D; ct.blendParameter = "MoveX"; ct.blendParameterY = "MoveZ";
            ct.AddChild(C("Crouch_Idle"), Vector2.zero);
            Dir(ct, "Crouch_F", Vector2.up, CrouchSpeed);
            Dir(ct, "Crouch_B", Vector2.down, CrouchSpeed);
            Dir(ct, "Crouch_L", Vector2.left, CrouchSpeed);
            Dir(ct, "Crouch_R", Vector2.right, CrouchSpeed);
            crouch.iKOnFeet = true; crouch.tag = "Crouch"; crouch.writeDefaultValues = true;
            Place(sm, crouch, new Vector3(300, 0));

            // ---- downed: lying idle <-> crawl on Speed
            var downed = ctrl.CreateBlendTreeInController("Downed", out var dt, 0);
            dt.blendType = BlendTreeType.Simple1D; dt.blendParameter = "Speed"; dt.useAutomaticThresholds = false;
            var (cts, cv) = Fit("Crawl", CrawlSpeed, MaxCrawlTimeScale);
            dt.AddChild(C("DownedIdle"), 0f);
            dt.AddChild(C("Crawl"), cv);
            var dch = dt.children; dch[1].timeScale = cts; dt.children = dch;
            log.Append($"\n  Downed     Crawl        target {CrawlSpeed:F2} -> {cv:F2} (x{cts:F2}, natural {NaturalSpeed("Crawl"):F2})");
            downed.iKOnFeet = false; downed.tag = "Downed"; downed.writeDefaultValues = true;
            Place(sm, downed, new Vector3(600, 460));

            var fidget = State(sm, "IdleLook", C("IdleLook"), new Vector3(600, 0));
            var jumpStart = State(sm, "JumpStart", C("Jump_Start"), new Vector3(40, 240), false, 1.4f);
            var air = State(sm, "Airborne", C("Jump_Loop"), new Vector3(300, 260), false);
            var land = State(sm, "Land", C("Jump_Land"), new Vector3(560, 260), true, 1.2f);
            var goDown = State(sm, "GoDown", C("GoDown"), new Vector3(300, 460), false, 1.15f);
            var getUp = State(sm, "GetUp", C("GetUp"), new Vector3(900, 340), false, 1.0f);
            var death = State(sm, "Death", C("Death01"), new Vector3(40, 560), false);
            var deadDowned = State(sm, "DeadDowned", C("LieProne"), new Vector3(600, 600), false, 0f);
            var wake = State(sm, "WakeUp", C("WakeUp"), new Vector3(900, 0), false);
            jumpStart.tag = "Air"; air.tag = "Air"; land.tag = "Land";
            death.tag = "Dead"; deadDowned.tag = "Dead"; goDown.tag = "Downed"; getUp.tag = "GetUp"; wake.tag = "GetUp";

            // locomotion <-> crouch
            T(loco, crouch, 0.25f).AddCondition(AnimatorConditionMode.If, 0, "Crouch");
            T(crouch, loco, 0.25f).AddCondition(AnimatorConditionMode.IfNot, 0, "Crouch");
            // idle fidget (CharacterVisuals fires the trigger after a while standing still)
            var tf = T(loco, fidget, 0.35f); tf.AddCondition(AnimatorConditionMode.If, 0, "Fidget"); tf.AddCondition(AnimatorConditionMode.Less, 0.05f, "Speed");
            T(fidget, loco, 0.4f, 0.92f);
            T(fidget, loco, 0.2f).AddCondition(AnimatorConditionMode.Greater, 0.2f, "Speed");
            T(fidget, crouch, 0.25f).AddCondition(AnimatorConditionMode.If, 0, "Crouch");

            // jump / fall / land
            foreach (var from in new[] { loco, crouch, fidget, land })
            {
                var tj = T(from, jumpStart, 0.1f); tj.AddCondition(AnimatorConditionMode.If, 0, "Jump");
                var tfall = T(from, air, 0.25f);
                tfall.AddCondition(AnimatorConditionMode.IfNot, 0, "Grounded"); tfall.AddCondition(AnimatorConditionMode.Less, -1.0f, "VerticalSpeed");
            }
            T(jumpStart, air, 0.15f, 0.8f);
            T(jumpStart, land, 0.1f).AddCondition(AnimatorConditionMode.If, 0, "Grounded");
            jumpStart.transitions.Last().hasExitTime = true; jumpStart.transitions.Last().exitTime = 0.45f;
            T(air, land, 0.08f).AddCondition(AnimatorConditionMode.If, 0, "Grounded");
            T(land, loco, 0.25f, 0.55f);
            T(land, loco, 0.2f).AddCondition(AnimatorConditionMode.Greater, 1.0f, "Speed");
            T(land, crouch, 0.2f).AddCondition(AnimatorConditionMode.If, 0, "Crouch");

            // downed / dead (explicit transitions; AnyState would re-enter while the bools stay true)
            foreach (var from in new[] { loco, crouch, fidget, jumpStart, air, land, wake, getUp })
            {
                var td = T(from, goDown, 0.2f);
                td.AddCondition(AnimatorConditionMode.If, 0, "Downed"); td.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
                T(from, death, 0.2f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            }
            T(goDown, downed, 0.35f, 0.92f);
            T(goDown, deadDowned, 0.5f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            T(downed, deadDowned, 0.6f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            var tup = T(downed, getUp, 0.3f);
            tup.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed"); tup.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            T(getUp, loco, 0.4f, 0.9f);
            var tr1 = T(death, loco, 0.3f); tr1.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead"); tr1.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed");
            var tr2 = T(deadDowned, downed, 0.3f); tr2.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead"); tr2.AddCondition(AnimatorConditionMode.If, 0, "Downed");
            var tr3 = T(deadDowned, getUp, 0.3f); tr3.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead"); tr3.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed");

            // wake-up (optional trigger: e.g. at the start of a night)
            var tw = sm.AddAnyStateTransition(wake);
            tw.AddCondition(AnimatorConditionMode.If, 0, "WakeUp");
            tw.hasExitTime = false; tw.duration = 0f; tw.hasFixedDuration = true; tw.canTransitionToSelf = false;
            T(wake, loco, 0.4f, 0.93f);
            T(wake, loco, 0.3f).AddCondition(AnimatorConditionMode.Greater, 0.6f, "Speed");
        }

        static void BuildUpperLayer(AnimatorController ctrl)
        {
            var sm = ctrl.layers[1].stateMachine;
            var empty = sm.AddState("Empty", new Vector3(300, 100)); empty.writeDefaultValues = true;
            sm.defaultState = empty;
            var press = State(sm, "PressButton", C("Interact"), new Vector3(600, 100), false, 1.1f);
            var t = T(empty, press, 0.15f);
            t.AddCondition(AnimatorConditionMode.If, 0, "Interact"); t.AddCondition(AnimatorConditionMode.Equals, 1, "InteractType");
            t.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed"); t.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            T(press, empty, 0.3f, 0.85f);
            T(press, empty, 0.15f).AddCondition(AnimatorConditionMode.If, 0, "Downed");
            T(press, empty, 0.15f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
        }

        static void BuildActionLayer(AnimatorController ctrl)
        {
            var sm = ctrl.layers[2].stateMachine;
            var empty = sm.AddState("Empty", new Vector3(300, 200)); empty.writeDefaultValues = true;
            sm.defaultState = empty;
            var lever = State(sm, "PullLever", C("PullLever"), new Vector3(650, 40), true, 1.1f);
            var pick = State(sm, "PickUp", C("PickUp_Table"), new Vector3(650, 140), true);
            var push = State(sm, "PushHeavy", C("Push_Loop"), new Vector3(650, 240), true);
            var revive = State(sm, "Revive", C("Fixing_Kneeling"), new Vector3(650, 360), true);
            foreach (var (st, type) in new[] { (lever, 2), (pick, 3), (push, 5) })
            {
                var t = T(empty, st, 0.2f);
                t.AddCondition(AnimatorConditionMode.If, 0, "Interact"); t.AddCondition(AnimatorConditionMode.Equals, type, "InteractType");
                t.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed"); t.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
                T(st, empty, 0.3f, st == push ? 1.9f : 0.9f);
            }
            var tr = T(empty, revive, 0.35f);
            tr.AddCondition(AnimatorConditionMode.If, 0, "Reviving");
            tr.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed"); tr.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            T(revive, empty, 0.35f).AddCondition(AnimatorConditionMode.IfNot, 0, "Reviving");
            foreach (var st in new[] { lever, pick, push, revive })
            {
                T(st, empty, 0.15f).AddCondition(AnimatorConditionMode.If, 0, "Downed");
                T(st, empty, 0.15f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
                if (st != revive) T(st, empty, 0.25f).AddCondition(AnimatorConditionMode.Greater, 0.6f, "Speed");
            }
        }

        // ------------------------------------------------------------------------------------------ 6. prefabs
        static Vector3 EyeUnity(Facts f) =>
            f.eye_center != null && f.eye_center.Length == 3 ? new Vector3(-f.eye_center[0], f.eye_center[2], -f.eye_center[1])
                                                             : new Vector3(0, f.height - 0.11f, 0.09f);

        static void BuildPrefab(Survivor s, AnimatorController ctrl)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(s.fbx);
            var inst = Object.Instantiate(model);
            inst.name = $"Survivor_{s.facts.index:00}";
            inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var anim = inst.GetComponent<Animator>() ?? inst.AddComponent<Animator>();
            anim.runtimeAnimatorController = ctrl;
            anim.applyRootMotion = false;
            anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            anim.updateMode = AnimatorUpdateMode.Normal;
            if (anim.avatar == null) anim.avatar = AssetDatabase.LoadAllAssetsAtPath(s.fbx).OfType<Avatar>().FirstOrDefault();

            var body = inst.transform.Find("Body")?.GetComponent<SkinnedMeshRenderer>();
            var head = inst.transform.Find("Head")?.GetComponent<SkinnedMeshRenderer>();
            foreach (var smr in new[] { body, head })
            {
                if (smr == null) continue;
                smr.shadowCastingMode = ShadowCastingMode.On;
                smr.receiveShadows = true;
                smr.skinnedMotionVectors = false;
                smr.updateWhenOffscreen = false;
                smr.quality = SkinQuality.Bone4;
                smr.lightProbeUsage = LightProbeUsage.BlendProbes;
                smr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                smr.allowOcclusionWhenDynamic = true;
                // generous bounds around the root bone: prone / crawl / death poses stretch far from the bind pose
                smr.localBounds = new Bounds(Vector3.zero, Vector3.one * 2.4f);
            }
            if (body == null || head == null) Debug.LogError($"[Character] {s.tag}: Body/Head renderers not found");

            var headBone = anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : null;
            if (headBone == null) headBone = FindDeep(inst.transform, "head");
            Transform eye = null;
            if (headBone != null)
            {
                eye = new GameObject("EyeAnchor").transform;
                eye.SetParent(headBone, false);
                eye.position = EyeUnity(s.facts);
                eye.rotation = Quaternion.identity;
                var headToEye = eye.position - headBone.position;
                if (headToEye.z < 0f) Debug.LogWarning($"[Character] {s.tag}: eyes are behind the head bone - facing is -Z?");
            }
            var vis = inst.AddComponent<CharacterVisuals>();
            vis.EditorSetup(s.facts.id, anim, headBone, eye,
                head != null ? new Renderer[] { head } : new Renderer[0],
                body != null ? new Renderer[] { body } : new Renderer[0], s.facts.height);

            string path = $"{PrefabDir}/Survivor_{s.facts.index:00}.prefab";
            float hs = anim.isHuman ? anim.humanScale : 0f;
            s.prefab = PrefabUtility.SaveAsPrefabAsset(inst, path);
            Object.DestroyImmediate(inst);
            Debug.Log($"[Character] prefab {path}: {s.facts.name_en}, {s.facts.height:F2} m, {s.facts.total_tris} tris, humanScale {hs:F3}");
        }

        // ------------------------------------------------------------------------------------------ portraits + catalog
        static void SampleClip(GameObject go, AnimationClip clip, float time)
        {
            var anim = go.GetComponent<Animator>();
            if (anim == null || clip == null) return;
            var g = PlayableGraph.Create("hh-sample");
            g.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var output = AnimationPlayableOutput.Create(g, "out", anim);
            var cp = AnimationClipPlayable.Create(g, clip);
            cp.SetApplyFootIK(true);
            output.SetSourcePlayable(cp);
            cp.SetTime(time);
            g.Evaluate(0f);
            g.Destroy();
        }

        static void RenderPortrait(Survivor s)
        {
            const int size = 512;
            var pru = new PreviewRenderUtility();
            try
            {
                var go = pru.InstantiatePrefabInScene(s.prefab);
                SampleClip(go, C("Idle"), 0.6f);
                var anim = go.GetComponent<Animator>();
                var head = anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : go.transform;
                var vis = go.GetComponent<CharacterVisuals>();
                var eye = vis.EyeAnchor.position;
                var target = new Vector3(0, eye.y - 0.1f, eye.z - 0.04f);
                var cam = pru.camera;
                cam.fieldOfView = 17f; cam.nearClipPlane = 0.05f; cam.farClipPlane = 20f;
                cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.075f, 0.085f, 0.11f, 1f);
                // in front (the survivor faces +Z), a little to the character's right (+X) and above
                cam.transform.position = target + new Vector3(0.32f, 0.1f, 1.95f);
                cam.transform.LookAt(target);
                cam.allowHDR = false;
                pru.lights[0].intensity = 1.15f; pru.lights[0].color = new Color(1f, 0.93f, 0.84f);
                pru.lights[0].transform.rotation = Quaternion.Euler(28f, 150f, 0f);
                pru.lights[1].intensity = 0.9f; pru.lights[1].color = new Color(0.45f, 0.62f, 1f);
                pru.lights[1].transform.rotation = Quaternion.Euler(12f, -30f, 0f);
                pru.ambientColor = new Color(0.16f, 0.17f, 0.21f);
                pru.BeginStaticPreview(new Rect(0, 0, size, size));
                pru.Render(true);
                var tex = pru.EndStaticPreview();
                string path = $"{PortraitDir}/Survivor_{s.facts.index:00}_{s.facts.id}.png";
                File.WriteAllBytes(Abs(path), tex.EncodeToPNG());
                string shots = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "character"));
                Directory.CreateDirectory(shots);
                File.WriteAllBytes(Path.Combine(shots, $"portrait_{s.facts.index:00}_{s.facts.id}.png"), tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                SetupTexture(path, TexKind.Portrait);
                s.portrait = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }
            catch (Exception e) { Debug.LogError($"[Character] portrait {s.tag} failed: {e}"); }
            finally { pru.Cleanup(); }
        }

        static void BuildCatalog(List<Survivor> survivors)
        {
            var cat = AssetDatabase.LoadAssetAtPath<SurvivorCatalog>(SurvivorCatalog.AssetPath);
            if (cat == null) { cat = ScriptableObject.CreateInstance<SurvivorCatalog>(); AssetDatabase.CreateAsset(cat, SurvivorCatalog.AssetPath); }
            cat.Survivors = survivors.Select(s => new SurvivorEntry
            {
                Id = s.facts.id, NameJP = s.facts.name_jp, NameEN = s.facts.name_en, Blurb = s.facts.blurb,
                Prefab = s.prefab, Portrait = s.portrait,
            }).ToArray();
            EditorUtility.SetDirty(cat);
        }

        // ------------------------------------------------------------------------------------------ screenshots
        struct Pose
        {
            public string label;
            public Action<AnimatorControllerPlayable> setup;
            public float seconds;
            public Action<AnimatorControllerPlayable> then;
            public float thenSeconds;
        }

        static Pose P(string label, float seconds, Action<AnimatorControllerPlayable> setup, Action<AnimatorControllerPlayable> then = null, float thenSeconds = 0f) =>
            new Pose { label = label, seconds = seconds, setup = setup, then = then, thenSeconds = thenSeconds };

        static Action<AnimatorControllerPlayable> Move(float x, float z) => p =>
        {
            p.SetFloat("MoveX", x); p.SetFloat("MoveZ", z); p.SetFloat("Speed", new Vector2(x, z).magnitude);
        };

        /// <summary>Drive the real controller like PlayerAnimatorDriver does, step it in 1/30 s ticks.</summary>
        static PlayableGraph PoseWithController(GameObject go, Pose pose)
        {
            var anim = go.GetComponent<Animator>();
            var g = PlayableGraph.Create("hh-pose");
            g.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var output = AnimationPlayableOutput.Create(g, "out", anim);
            var p = AnimatorControllerPlayable.Create(g, anim.runtimeAnimatorController);
            output.SetSourcePlayable(p);
            g.Play();
            p.SetBool("Grounded", true);
            g.Evaluate(0f);
            pose.setup?.Invoke(p);
            for (float t = 0; t < pose.seconds; t += 1f / 30f) g.Evaluate(1f / 30f);
            if (pose.then != null)
            {
                pose.then(p);
                for (float t = 0; t < pose.thenSeconds; t += 1f / 30f) g.Evaluate(1f / 30f);
            }
            return g;
        }

        [MenuItem("Hollow Hours/Character/Screenshots")]
        public static void Screenshots()
        {
            var prefabs = Enumerable.Range(0, 8).Select(i => AssetDatabase.LoadAssetAtPath<GameObject>($"{PrefabDir}/Survivor_{i:00}.prefab"))
                                    .Where(p => p != null).ToList();
            if (prefabs.Count == 0) { Debug.LogError("[Character] no survivor prefabs - run BuildAll first"); return; }
            if (!File.Exists(Abs(ScenePath))) { Debug.LogError("[Character] scene missing: " + ScenePath); return; }
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var spawns = GameObject.Find("PlayerSpawns");
            Transform sp0 = spawns != null ? spawns.transform.Find("SP_1") ?? spawns.transform.GetChild(0) : null;
            Vector3 origin = sp0 != null ? sp0.position : Vector3.zero;
            Quaternion facing = sp0 != null ? Quaternion.Euler(0, sp0.eulerAngles.y, 0) : Quaternion.identity;
            Physics.SyncTransforms();
            if (Physics.Raycast(origin + Vector3.up * 1.5f, Vector3.down, out var hit, 4f)) origin.y = hit.point.y;
            Vector3 fwd = facing * Vector3.forward, right = facing * Vector3.right;
            Shader.SetGlobalFloat("_HH_Dryness", 0f);

            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "character"));
            Directory.CreateDirectory(outDir);
            string tag = Environment.GetEnvironmentVariable("HH_SHOT_TAG") ?? "u";

            var camGo = new GameObject("CharacterShotCamera") { tag = "EditorOnly", hideFlags = HideFlags.DontSave };
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.05f; cam.farClipPlane = 200f; cam.allowHDR = true; cam.allowMSAA = true;
            var acd = cam.GetUniversalAdditionalCameraData();
            acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            cam.enabled = false;

            var report = new StringBuilder("[Character] pose check (heights above ground, m):");
            void Shot(string name, Pose[] poses, Func<Vector3> camPos, Func<Vector3> camTarget, float fov, int w = 1600, int h = 900, float spacing = 1.0f, int only = -1, bool spreadForward = false)
            {
                var spawned = new List<(GameObject go, PlayableGraph g)>();
                int count = only >= 0 ? 1 : Math.Min(prefabs.Count, poses.Length);
                for (int i = 0; i < count; i++)
                {
                    int pi = only >= 0 ? only : i;
                    var go = (GameObject)PrefabUtility.InstantiatePrefab(prefabs[pi % prefabs.Count]);
                    go.hideFlags = HideFlags.DontSave;
                    float off = only >= 0 ? 0f : (i - (count - 1) * 0.5f) * spacing;
                    go.transform.SetPositionAndRotation(origin + (spreadForward ? fwd : right) * off, facing);
                    var pose = poses[only >= 0 ? 0 : i];
                    var g = PoseWithController(go, pose);
                    spawned.Add((go, g));
                    var a = go.GetComponent<Animator>();
                    float H(HumanBodyBones b) { var t = a.GetBoneTransform(b); return t != null ? t.position.y - origin.y : float.NaN; }
                    report.Append($"\n  {name,-14} {go.name} {pose.label,-14} toes L{H(HumanBodyBones.LeftToes):F2} R{H(HumanBodyBones.RightToes):F2}" +
                                  $" feet L{H(HumanBodyBones.LeftFoot):F2} R{H(HumanBodyBones.RightFoot):F2} hips {H(HumanBodyBones.Hips):F2} head {H(HumanBodyBones.Head):F2}");
                }
                Physics.SyncTransforms();
                cam.fieldOfView = fov;
                cam.transform.position = camPos();
                cam.transform.LookAt(camTarget());
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
                cam.targetTexture = rt;
                cam.Render(); cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
                File.WriteAllBytes(Path.Combine(outDir, $"{tag}_{name}.png"), tex.EncodeToPNG());
                cam.targetTexture = null; RenderTexture.active = null;
                Object.DestroyImmediate(rt); Object.DestroyImmediate(tex);
                foreach (var (go, g) in spawned) { g.Destroy(); Object.DestroyImmediate(go); }
            }

            Vector3 Mid(float y) => origin + Vector3.up * y;
            var idle = Enumerable.Repeat(P("idle", 1.2f, null), 4).ToArray();
            Shot("lineup_front", idle, () => Mid(1.25f) + fwd * 4.6f, () => Mid(0.95f), 38f);
            Shot("lineup_back", idle, () => Mid(1.9f) - fwd * 3.6f + right * 0.6f, () => Mid(1.0f), 45f);
            Shot("lineup_34", new[]
            {
                P("tense", 1.5f, p => p.SetFloat("Tension", 1f)),
                P("idle", 2.0f, null),
                P("fidget", 0.5f, p => p.SetTrigger("Fidget"), null, 0f),
                P("tense", 1.0f, p => p.SetFloat("Tension", 1f)),
            }, () => Mid(1.35f) + fwd * 3.4f + right * 2.4f, () => Mid(0.95f), 40f);
            Shot("locomotion_side", new[]
            {
                P("walk", 1.3f, Move(0, WalkSpeed)), P("run", 1.15f, Move(0, RunSpeed)),
                P("sprint", 1.05f, Move(0, SprintSpeed)), P("crouchwalk", 1.2f, p => { p.SetBool("Crouch", true); Move(0, CrouchSpeed)(p); }),
            }, () => Mid(1.0f) + right * 6.2f, () => Mid(0.9f), 36f, spacing: 1.4f, spreadForward: true);
            Shot("strafe_back_front", new[]
            {
                P("walk_back", 1.3f, Move(0, -WalkSpeed)), P("strafe_left", 1.2f, Move(-WalkSpeed, 0)),
                P("strafe_right", 1.2f, Move(WalkSpeed, 0)), P("crouch_idle", 1.2f, p => p.SetBool("Crouch", true)),
            }, () => Mid(1.25f) + fwd * 4.6f, () => Mid(0.9f), 38f);
            Shot("air_down_dead", new[]
            {
                P("jump_air", 0.6f, p => { p.SetTrigger("Jump"); p.SetBool("Grounded", false); p.SetFloat("VerticalSpeed", 2f); }),
                P("downed", 3.5f, p => p.SetBool("Downed", true)),
                P("crawl", 3.5f, p => p.SetBool("Downed", true), p => p.SetFloat("Speed", CrawlSpeed), 1.2f),
                P("dead", 3.5f, p => p.SetBool("Dead", true)),
            }, () => Mid(2.3f) + fwd * 3.6f + right * 2.6f, () => Mid(0.4f), 46f, spacing: 1.6f);
            Shot("actions", new[]
            {
                P("press", 0.6f, p => { p.SetInteger("InteractType", 1); p.SetTrigger("Interact"); }),
                P("lever", 1.6f, p => { p.SetInteger("InteractType", 2); p.SetTrigger("Interact"); }),
                P("pickup", 1.1f, p => { p.SetInteger("InteractType", 3); p.SetTrigger("Interact"); }),
                P("revive", 1.5f, p => p.SetBool("Reviving", true)),
            }, () => Mid(1.4f) + fwd * 3.6f + right * 2.2f, () => Mid(0.75f), 42f, spacing: 1.4f);
            Shot("getup_wake", new[]
            {
                P("getup", 3.5f, p => p.SetBool("Downed", true), p => p.SetBool("Downed", false), 2.0f),
                P("wakeup", 0.1f, p => p.SetTrigger("WakeUp"), null, 0f),
                P("wakeup_mid", 3.0f, p => p.SetTrigger("WakeUp")),
                P("land", 0.7f, p => { p.SetBool("Grounded", false); p.SetFloat("VerticalSpeed", -4f); }, p => { p.SetBool("Grounded", true); p.SetFloat("VerticalSpeed", 0f); }, 0.15f),
            }, () => Mid(1.8f) + fwd * 4.2f + right * 2.0f, () => Mid(0.5f), 44f, spacing: 1.6f);
            for (int i = 0; i < prefabs.Count; i++)
            {
                var vis = prefabs[i].GetComponent<CharacterVisuals>();
                float eyeY = vis != null ? vis.Height - 0.1f : 1.6f;
                Shot($"face_{i:00}", new[] { P("idle", 0.8f, null) }, () => Mid(eyeY + 0.02f) + fwd * 0.95f + right * 0.25f, () => Mid(eyeY - 0.06f) + fwd * 0.05f, 26f, 1000, 1000, only: i);
                Shot($"full_{i:00}", new[] { P("idle", 1.0f, null) }, () => Mid(1.1f) + fwd * 2.6f + right * 0.9f, () => Mid(0.88f), 40f, 900, 1200, only: i);
            }

            Object.DestroyImmediate(camGo);
            Debug.Log(report.ToString());
            Debug.Log("[Character] screenshots -> " + outDir);
        }
    }
}
