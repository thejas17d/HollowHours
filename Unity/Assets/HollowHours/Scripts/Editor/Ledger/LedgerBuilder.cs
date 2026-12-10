// The Ledger (台帳, Masks III) — scene builder.
//   Batch: HH_WHO=ledger HH_BAKE_QUALITY=draft python -I tools/with_lock.py unity -- <Unity.exe> -batchmode -quit
//          -projectPath Unity -executeMethod HollowHours.EditorTools.LedgerBuilder.BuildAll -logFile <log>
// Inputs: Art/Ledger/** (python -I tools/blender/build_ledger_assets.py, then build_ledger.py in Blender, then the assets
// script again to copy the FBX). Outputs: Materials/Ledger/*, Scenes/Ledger.unity (draft bake), Data/Trials/masks_03_ledger*
// (TrialDefinition + LedgerConfig), art/renders/ledger/*.png. Networking: an in-scene LedgerTrial NetworkObject +
// NetBuilder.InjectSceneNet (SceneNet + DevAutoStart). The scene contains no player and no enabled MainCamera.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HollowHours.Core;
using HollowHours.Trials.Ledger;
using TMPro;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace HollowHours.EditorTools
{
    public static class LedgerBuilder
    {
        const string Root = "Assets/HollowHours";
        const string Art = Root + "/Art/Ledger";
        const string MatDir = Root + "/Materials/Ledger";
        public const string ScenePath = Root + "/Scenes/Ledger.unity";
        const string FbxPath = Art + "/Models/Ledger.fbx";
        const string LightsPath = Art + "/Models/Ledger_lights.json";
        const string DefPath = Root + "/Data/Trials/masks_03_ledger.asset";
        const string ConfigPath = Root + "/Data/Trials/masks_03_ledger_config.asset";
        const string VolumePath = Art + "/Ledger_Volume.asset";
        const string LightingPath = Art + "/Ledger_Lighting.asset";
        static string OutDir => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "ledger"));
        static void Log(string m) => Debug.Log("[Ledger] " + m);

        enum Tex { Color, Normal, Data, Lut }

        // ================================================================== entry points
        [MenuItem("Hollow Hours/Ledger/Build All (scene, draft bake, shots, data)")]
        public static void BuildAll()
        {
            var t0 = DateTime.Now;
            try
            {
                BuildMaterials();
                ImportModel();
                var cfg = BuildConfig();
                BuildScene(cfg);
                var def = BuildDefinition();
                bool injected = NetBuilder.InjectSceneNet(ScenePath, null);
                Log("SceneNet injected=" + injected);
                Bake();
                Screenshots();
                NetBuilder.RefreshTrialRegistry();
                AddToBuildScenes();
                Log($"BuildAll done in {(DateTime.Now - t0).TotalMinutes:F1} min");
            }
            catch (Exception e)
            {
                Debug.LogError("[Ledger] BuildAll failed: " + e);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
        }

        /// <summary>Everything except the bake (fast iteration on layout/materials): screenshots use realtime-ish preview.</summary>
        public static void BuildNoBake()
        {
            BuildMaterials(); ImportModel(); var cfg = BuildConfig(); BuildScene(cfg); BuildDefinition();
            NetBuilder.InjectSceneNet(ScenePath, null);
            Screenshots();
            NetBuilder.RefreshTrialRegistry(); AddToBuildScenes();
        }

        /// <summary>Windows dev players for tools/ledger_smoke.py (HH_SMOKE_DIR picks the folder).</summary>
        public static void BuildSmoke()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HH_SMOKE_DIR")))
                Environment.SetEnvironmentVariable("HH_SMOKE_DIR", "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/ledger/winbuild");
            NetBuilder.RefreshTrialRegistry();
            AddToBuildScenes();
            NetBuilder.BuildWindowsSmoke();
        }

        // ================================================================== textures + materials
        static void SetTex(string path, Tex kind, int max, bool point = false, bool repeat = true)
        {
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) { Debug.LogWarning("[Ledger] no texture " + path); return; }
            ti.textureType = kind == Tex.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (kind != Tex.Normal) ti.sRGBTexture = kind == Tex.Color || kind == Tex.Lut;
            ti.maxTextureSize = max;
            ti.mipmapEnabled = kind != Tex.Lut;
            ti.filterMode = point ? FilterMode.Point : FilterMode.Trilinear;
            ti.wrapMode = repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            ti.anisoLevel = kind == Tex.Lut ? 0 : 2;
            ti.textureCompression = kind == Tex.Lut ? TextureImporterCompression.Uncompressed : TextureImporterCompression.Compressed;
            var a = ti.GetPlatformTextureSettings("Android");
            a.overridden = true; a.maxTextureSize = max;
            a.format = kind == Tex.Lut ? TextureImporterFormat.RGBA32 : kind == Tex.Normal ? TextureImporterFormat.ASTC_5x5 : TextureImporterFormat.ASTC_6x6;
            ti.SetPlatformTextureSettings(a);
            ti.SaveAndReimport();
        }

        static Texture2D T(string path) => AssetDatabase.LoadAssetAtPath<Texture2D>(path);

        static Material Mat(string name, Shader sh)
        {
            string p = $"{MatDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, p); }
            if (m.shader != sh) m.shader = sh;
            m.shaderKeywords = new string[0];
            return m;
        }

        /// <summary>Interior WetLit: dry (no rain), grime from vertex R, rust from vertex B where the mesh has masks.</summary>
        static void Dry(Material m, bool vertexMasks, float grime = 0.5f, float rust = 0.4f)
        {
            m.SetFloat("_Wetness", 0f); m.SetFloat("_Porosity", 0.5f); m.SetFloat("_WetSmoothness", 0.86f);
            m.SetFloat("_PuddleAmount", 0f); m.SetFloat("_StreakAmount", 0f); m.SetFloat("_RippleStrength", 0f);
            m.SetFloat("_GrimeAmount", grime); m.SetFloat("_GrimeScale", 3f); m.SetFloat("_GroundGrime", 0.2f); m.SetFloat("_GroundHeight", 0f);
            m.SetFloat("_RustAmount", rust);
            m.SetFloat("_VertexMasks", vertexMasks ? 1f : 0f);
            m.SetColor("_GrimeColor", new Color(0.5f, 0.45f, 0.38f, 1f));
            m.SetColor("_RustColor", new Color(0.32f, 0.14f, 0.06f, 1f));
            var surf = T(Root + "/Art/Generated/hh_surface.png"); var rip = T(Root + "/Art/Generated/hh_ripple.png");
            if (surf) m.SetTexture("_SurfaceMaps", surf);
            if (rip) m.SetTexture("_RippleMap", rip);
            m.SetFloat("_OcclusionStrength", 0.9f);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }

        static void Textured(Material m, string folder, string stem, int size, Color tint)
        {
            string d = folder + "/";
            string diff = d + stem + "_diff.jpg", nrm = d + stem + "_nrm.jpg", mask = d + stem + "_mask.png";
            SetTex(diff, Tex.Color, size); SetTex(nrm, Tex.Normal, size); SetTex(mask, Tex.Data, Mathf.Min(size, 512));
            m.SetTexture("_BaseMap", T(diff)); m.SetColor("_BaseColor", tint);
            var n = T(nrm); if (n) { m.SetTexture("_BumpMap", n); m.EnableKeyword("_NORMALMAP"); m.SetFloat("_BumpScale", 1f); }
            var k = T(mask); if (k) { m.SetTexture("_MaskMap", k); m.EnableKeyword("_MASKMAP"); m.SetFloat("_Metallic", 1f); m.SetFloat("_Smoothness", 1f); }
            m.SetColor("_EmissionColor", Color.black);
        }

        static void Flat(Material m, string genFile, int size, float smooth, bool repeat = true, Color? emission = null, string emisFile = null)
        {
            string p = $"{Art}/Generated/{genFile}";
            SetTex(p, Tex.Color, size, repeat: repeat);
            m.SetTexture("_BaseMap", T(p)); m.SetColor("_BaseColor", Color.white);
            m.SetTexture("_MaskMap", null); m.SetTexture("_BumpMap", null);
            m.SetFloat("_Metallic", 0f); m.SetFloat("_Smoothness", smooth);
            if (emission.HasValue)
            {
                m.SetColor("_EmissionColor", emission.Value);
                if (emisFile != null) m.SetTexture("_EmissionMap", T($"{Art}/Generated/{emisFile}"));
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
            }
            else m.SetColor("_EmissionColor", Color.black);
        }

        static void Emissive(Material m, Color baseC, Color emis, float smooth, bool bake)
        {
            m.SetTexture("_BaseMap", null); m.SetTexture("_MaskMap", null); m.SetTexture("_BumpMap", null);
            m.SetColor("_BaseColor", baseC); m.SetFloat("_Metallic", 0f); m.SetFloat("_Smoothness", smooth);
            m.SetColor("_EmissionColor", emis); m.SetTexture("_EmissionMap", null);
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = bake ? MaterialGlobalIlluminationFlags.BakedEmissive : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }

        [MenuItem("Hollow Hours/Ledger/1. Materials")]
        public static void BuildMaterials()
        {
            AssetDatabase.Refresh();
            if (!AssetDatabase.IsValidFolder(MatDir)) AssetDatabase.CreateFolder(Root + "/Materials", "Ledger");
            var wet = Shader.Find("HollowHours/WetLit");
            var glass = Shader.Find("HollowHours/Ledger/RainGlass");
            if (wet == null || glass == null) throw new Exception("[Ledger] shaders missing (WetLit / Ledger RainGlass)");
            string tx = Art + "/Textures";
            // ---- tiled surfaces (CC0 Poly Haven)
            (string mat, string tex, int size, Color tint, float grime, float rust)[] tiled =
            {
                ("L_floor", "old_wood_floor", 1024, new Color(0.9f, 0.85f, 0.8f), 0.6f, 0f),
                ("L_wainscot", "dark_paneled_wood", 1024, new Color(0.85f, 0.8f, 0.75f), 0.4f, 0f),
                ("L_plaster", "worn_cracked_plaster", 1024, new Color(0.86f, 0.8f, 0.7f), 0.6f, 0f),
                ("L_ceiling", "worn_cracked_plaster", 512, new Color(0.55f, 0.5f, 0.45f), 0.7f, 0f),
                ("L_beam", "dark_wood", 512, new Color(0.8f, 0.75f, 0.7f), 0.4f, 0f),
                ("L_desk", "lacquered_cherry_wood", 1024, Color.white, 0.3f, 0f),
                ("L_counter", "wood_table_worn", 1024, Color.white, 0.4f, 0f),
                ("L_vault", "green_metal_rust", 1024, new Color(0.75f, 0.82f, 0.78f), 0.5f, 0.7f),
                ("L_leather", "brown_leather", 512, new Color(0.7f, 0.45f, 0.35f), 0.3f, 0f),
                ("L_tatami", "tatami_mat", 1024, Color.white, 0.3f, 0f),
                ("L_books", "book_pattern", 512, new Color(0.7f, 0.6f, 0.5f), 0.3f, 0f),
            };
            foreach (var t in tiled)
            {
                var m = Mat(t.mat, wet);
                Textured(m, $"{tx}/{t.tex}", t.tex, t.size, t.tint);
                Dry(m, true, t.grime, t.rust);
                EditorUtility.SetDirty(m);
            }
            // ---- palette (flat colours for small parts)
            {
                var m = Mat("L_palette", wet);
                string d = $"{Art}/Generated/ledger_palette_diff.png", k = $"{Art}/Generated/ledger_palette_mask.png";
                SetTex(d, Tex.Lut, 128, point: true, repeat: false); SetTex(k, Tex.Lut, 128, point: true, repeat: false);
                var ti = (TextureImporter)AssetImporter.GetAtPath(k); ti.sRGBTexture = false; ti.SaveAndReimport();
                m.SetTexture("_BaseMap", T(d)); m.SetTexture("_MaskMap", T(k)); m.EnableKeyword("_MASKMAP");
                m.SetColor("_BaseColor", Color.white); m.SetFloat("_Metallic", 1f); m.SetFloat("_Smoothness", 1f);
                m.SetColor("_EmissionColor", Color.black);
                Dry(m, true, 0.35f, 0.3f);
                EditorUtility.SetDirty(m);
            }
            // ---- generated (ours)
            void G(string name, string file, int size, float smooth, bool repeat = true, Color? emis = null, string emisFile = null)
            {
                var m = Mat(name, wet); Flat(m, file, size, smooth, repeat, emis, emisFile); Dry(m, true, 0.25f, 0f); EditorUtility.SetDirty(m);
            }
            G("L_pages", "ledger_pages.png", 1024, 0.08f, false);
            G("L_spines", "ledger_spines.png", 1024, 0.2f);
            G("L_signs", "ledger_signs.png", 1024, 0.35f, false);
            G("L_ticket", "ledger_ticket.png", 512, 0.05f, false);
            G("L_digits", "ledger_counter_digits.png", 256, 0.3f);
            G("L_washi", "ledger_washi.png", 512, 0.05f, true, new Color(0.55f, 0.38f, 0.2f), "ledger_washi.png");
            {
                var m = Mat("L_lamp", wet); Emissive(m, new Color(0.25f, 0.05f, 0.04f), new Color(0.08f, 0.01f, 0.01f), 0.85f, false); Dry(m, false); EditorUtility.SetDirty(m);
                m = Mat("L_bulb", wet); Emissive(m, new Color(1f, 0.9f, 0.7f), new Color(4f, 2.8f, 1.6f), 0.9f, true); Dry(m, false); EditorUtility.SetDirty(m);
                m = Mat("L_lampglass", wet); Emissive(m, new Color(0.08f, 0.3f, 0.16f), new Color(0.12f, 0.45f, 0.22f), 0.92f, true); Dry(m, false); EditorUtility.SetDirty(m);
                m = Mat("L_collision", wet); Emissive(m, Color.magenta, Color.black, 0f, false); EditorUtility.SetDirty(m);
            }
            {
                var m = Mat("L_frost", glass);
                SetTex($"{Art}/Generated/ledger_frost.png", Tex.Color, 512);
                SetTex($"{Art}/Generated/ledger_drops.png", Tex.Data, 512);
                m.SetTexture("_FrostTex", T($"{Art}/Generated/ledger_frost.png"));
                m.SetTexture("_DropTex", T($"{Art}/Generated/ledger_drops.png"));
                EditorUtility.SetDirty(m);
            }
            // ---- props (CC0 Poly Haven): one material per texture set, named LP_<set> by build_ledger.py
            foreach (var dir in Directory.GetDirectories(Art + "/Props"))
            {
                string model = Path.GetFileName(dir);
                int size = 1024;
                var cfg = Path.Combine(dir, "import.json");
                if (File.Exists(cfg) && File.ReadAllText(cfg).Contains("512")) size = 512;
                foreach (var diff in Directory.GetFiles(dir, "*_diff.jpg"))
                {
                    string stem = Path.GetFileName(diff).Replace("_diff.jpg", "");
                    var m = Mat("LP_" + stem, wet);
                    Textured(m, dir.Replace('\\', '/'), stem, size, Color.white);
                    Dry(m, false, 0f, 0f);
                    EditorUtility.SetDirty(m);
                }
            }
            AssetDatabase.SaveAssets();
            Log("materials built");
        }

        // ================================================================== model
        [MenuItem("Hollow Hours/Ledger/2. Import model")]
        public static void ImportModel()
        {
            AssetDatabase.ImportAsset(FbxPath, ImportAssetOptions.ForceSynchronousImport);
            var mi = AssetImporter.GetAtPath(FbxPath) as ModelImporter;
            if (mi == null) throw new Exception("[Ledger] FBX not found " + FbxPath + " (run tools/blender/build_ledger.py --export, then build_ledger_assets.py --no-fetch)");
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.generateSecondaryUV = true; mi.secondaryUVHardAngle = 88f;
            mi.secondaryUVMarginMethod = ModelImporterSecondaryUVMarginMethod.Manual; mi.secondaryUVPackMargin = 8f;
            mi.importNormals = ModelImporterNormals.Calculate; mi.normalSmoothingAngle = 60f;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false; mi.importBlendShapes = false;
            mi.isReadable = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
            mi.SaveAndReimport();
            int mapped = 0; var missing = new List<string>();
            foreach (var em in AssetDatabase.LoadAllAssetsAtPath(FbxPath).OfType<Material>().Select(m => m.name).Distinct().ToList())
            {
                var target = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{em}.mat");
                if (target == null && em.StartsWith("LP_"))   // a set whose diffuse had a suffix (e.g. _1k) stripped differently
                    target = AssetDatabase.FindAssets("t:Material LP_", new[] { MatDir }).Select(g => AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g)))
                        .FirstOrDefault(m => em.StartsWith(m.name) || m.name.StartsWith(em));
                if (target != null) { mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), em), target); mapped++; }
                else missing.Add(em);
            }
            mi.SaveAndReimport();
            Log($"model imported, {mapped} materials remapped" + (missing.Count > 0 ? ", NO MATERIAL for: " + string.Join(",", missing) : ""));
        }

        // ================================================================== data
        static LedgerConfig BuildConfig()
        {
            var c = AssetDatabase.LoadAssetAtPath<LedgerConfig>(ConfigPath);
            if (c == null) { c = ScriptableObject.CreateInstance<LedgerConfig>(); AssetDatabase.CreateAsset(c, ConfigPath); }
            EditorUtility.SetDirty(c); AssetDatabase.SaveAssets();
            return c;
        }

        [MenuItem("Hollow Hours/Ledger/Trial definition")]
        public static TrialDefinition BuildDefinition()
        {
            var d = AssetDatabase.LoadAssetAtPath<TrialDefinition>(DefPath);
            if (d == null) { d = ScriptableObject.CreateInstance<TrialDefinition>(); AssetDatabase.CreateAsset(d, DefPath); }
            d.Id = LedgerTrial.Id; d.House = House.Masks; d.Rank = 3;
            d.TitleJP = "台帳"; d.TitleEN = "The Ledger";
            d.BlurbJP = "全員に秘密の借りがある。台帳の合計が締め高と合えば金庫は開く。多く書いた者は、少なく書いた者から恩寵を取る。";
            d.BlurbEN = "Everyone has a secret debt. The vault opens only if the declared total is right — and whoever over-declares takes Grace from the others.";
            d.ScenePath = ScenePath; d.MinPlayers = 1; d.MaxPlayers = 6; d.StoryPath = true; d.StoryOrder = 4; d.RevivesPerPlayer = 1;
            EditorUtility.SetDirty(d); AssetDatabase.SaveAssets();
            Log("trial definition " + DefPath);
            return d;
        }

        static void AddToBuildScenes()
        {
            var list = EditorBuildSettings.scenes.ToList();
            if (list.Any(s => s.path == ScenePath)) return;
            list.Add(new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = list.ToArray();
            Log("added to build scenes: " + ScenePath);
        }

        // ================================================================== scene
        static Transform FindDeep(Transform root, string name)
        {
            if (root.name == name) return root;
            foreach (Transform c in root) { var r = FindDeep(c, name); if (r != null) return r; }
            return null;
        }

        static readonly string[] Moving = { "VaultDoor", "VaultWheel", "VaultBolt_", "CounterDrum_", "BoxDoor_", "LampOver", "LampShort", "LampOpen", "BellHammer" };
        static bool IsMoving(Transform t) { for (var p = t; p != null; p = p.parent) if (Moving.Any(m => p.name.StartsWith(m))) return true; return false; }

        /// <summary>Fit the Blender→Unity axis mapping (a signed permutation) from the LT_ markers' JSON vs scene positions.</summary>
        static Matrix4x4 FitAxes(List<(Vector3 blender, Vector3 unity)> pairs)
        {
            var best = Matrix4x4.identity; float bestErr = float.MaxValue;
            int[][] perms = { new[] { 0, 1, 2 }, new[] { 0, 2, 1 }, new[] { 1, 0, 2 }, new[] { 1, 2, 0 }, new[] { 2, 0, 1 }, new[] { 2, 1, 0 } };
            foreach (var p in perms)
                for (int s = 0; s < 8; s++)
                {
                    var m = Matrix4x4.zero;
                    for (int r = 0; r < 3; r++) m[r, p[r]] = ((s >> r) & 1) == 1 ? -1 : 1;
                    m[3, 3] = 1;
                    // translation = mean residual
                    Vector3 off = Vector3.zero;
                    foreach (var q in pairs) off += q.unity - m.MultiplyVector(q.blender);
                    off /= Mathf.Max(1, pairs.Count);
                    float err = pairs.Sum(q => (m.MultiplyVector(q.blender) + off - q.unity).sqrMagnitude);
                    if (err < bestErr) { bestErr = err; best = m; }
                }
            Log($"axis fit error {bestErr:F4} over {pairs.Count} markers");
            return best;
        }

        static float F(object o) => Convert.ToSingle(o);
        static Vector3 V(object o) { var l = (List<object>)o; return new Vector3(F(l[0]), F(l[1]), F(l[2])); }

        [MenuItem("Hollow Hours/Ledger/3. Scene")]
        public static void BuildScene(LedgerConfig cfg)
        {
            if (!AssetDatabase.IsValidFolder(Root + "/Scenes")) AssetDatabase.CreateFolder(Root, "Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Shader.SetGlobalFloat("_HH_Dryness", 1f); Shader.SetGlobalFloat("_HH_LowDetail", 0f);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath);
            var room = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            PrefabUtility.UnpackPrefabInstance(room, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            room.name = "LedgerRoomModel";
            Transform M(string n) => FindDeep(room.transform, n);

            // ---- renderers: static/GI, colliders
            int tris = 0, renderers = 0;
            foreach (var mr in room.GetComponentsInChildren<MeshRenderer>(true))
            {
                var go = mr.gameObject; string n = go.name;
                var mf = go.GetComponent<MeshFilter>();
                if (n.StartsWith("COL_"))
                {
                    var mc = go.AddComponent<MeshCollider>(); mc.sharedMesh = mf.sharedMesh;
                    UnityEngine.Object.DestroyImmediate(mr); UnityEngine.Object.DestroyImmediate(mf, false);
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
                    continue;
                }
                renderers++;
                if (mf && mf.sharedMesh) tris += mf.sharedMesh.triangles.Length / 3;
                bool moving = IsMoving(go.transform);
                bool prop = n.StartsWith("PR_") || (go.transform.parent != null && go.transform.parent.name.StartsWith("PR_"));
                for (var p = go.transform; p != null && !prop; p = p.parent) if (p.name.StartsWith("PR_")) prop = true;
                mr.shadowCastingMode = ShadowCastingMode.On;
                if (moving || prop)
                {
                    mr.receiveGI = ReceiveGI.LightProbes; mr.lightProbeUsage = LightProbeUsage.BlendProbes;
                    GameObjectUtility.SetStaticEditorFlags(go, moving ? 0 : (StaticEditorFlags.BatchingStatic | StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic));
                    if (prop) { mr.receiveGI = ReceiveGI.LightProbes; }
                }
                else
                {
                    mr.receiveGI = ReceiveGI.Lightmaps;
                    var so = new SerializedObject(mr);
                    so.FindProperty("m_ScaleInLightmap").floatValue = n == "Floor" || n == "Room" ? 1f : n == "VaultChamber" || n == "Ceiling" ? 0.5f : 0.8f;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.OccluderStatic);
                }
                if (n == "Glass") { mr.shadowCastingMode = ShadowCastingMode.Off; GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic); mr.receiveGI = ReceiveGI.LightProbes; }
            }
            Log($"room: renderers={renderers} tris={tris}");

            // ---- lights (baked) from the JSON; positions from the LT_ empties
            var lj = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(LightsPath));
            var pairs = new List<(Vector3, Vector3)>();
            foreach (var kv in lj) { var t = M(kv.Key); if (t != null) pairs.Add((V(((Dictionary<string, object>)kv.Value)["pos"]), t.position)); }
            var axes = FitAxes(pairs);
            var lightRoot = new GameObject("Lights").transform;
            foreach (var kv in lj)
            {
                var t = M(kv.Key); if (t == null) continue;
                var d = (Dictionary<string, object>)kv.Value;
                string kind = (string)d["kind"]; var c = V(d["color"]); float power = F(d["power"]), range = F(d["range"]);
                var dir = axes.MultiplyVector(V(d["dir"])).normalized;
                var go = new GameObject($"{kv.Key}_{kind}"); go.transform.SetParent(lightRoot); go.transform.position = t.position;
                var l = go.AddComponent<Light>();
                l.color = new Color(c.x, c.y, c.z); l.lightmapBakeType = LightmapBakeType.Baked; l.shadows = LightShadows.Soft;
                switch (kind)
                {
                    case "spot":
                        l.type = LightType.Spot; l.spotAngle = d["spot"] == null ? 100f : F(d["spot"]); l.innerSpotAngle = l.spotAngle * 0.5f;
                        go.transform.rotation = Quaternion.LookRotation(dir, Mathf.Abs(dir.y) > 0.9f ? Vector3.forward : Vector3.up);
                        l.intensity = power / 10f; l.range = range * 1.5f; break;
                    case "area":
                        l.type = LightType.Rectangle; l.areaSize = new Vector2(1.1f, 1.2f);
                        go.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
                        l.intensity = power / 9f; l.range = range * 1.5f; break;
                    default:
                        l.type = LightType.Point; l.intensity = power / 16f; l.range = range * 1.4f;
                        if (power < 10) l.shadows = LightShadows.None; break;
                }
            }

            // ---- the room component + markers
            var lrGo = new GameObject("LedgerRoom");
            var lr = lrGo.AddComponent<LedgerRoom>();
            lr.desk = M("Desk"); lr.bell = M("Bell"); lr.loupe = M("Loupe"); lr.board = M("Board");
            lr.slots = new Transform[LedgerSlots.Count];
            var missing = new List<string>();
            for (int s = 0; s < LedgerSlots.Count; s++) { lr.slots[s] = M(LedgerSlots.Marker(s)); if (lr.slots[s] == null) missing.Add(LedgerSlots.Marker(s)); }
            var deskPos = lr.desk != null ? lr.desk.position : Vector3.zero;
            lr.npcSpots = new Transform[4];
            for (int k = 0; k < 4; k++)
            {
                var t = M("NPC_" + k); lr.npcSpots[k] = t;
                if (t != null) { var f = deskPos - t.position; f.y = 0; if (f.sqrMagnitude > 0.01f) t.rotation = Quaternion.LookRotation(f, Vector3.up); }
                else missing.Add("NPC_" + k);
            }
            lr.vaultDoor = M("VaultDoor"); lr.vaultWheel = M("VaultWheel");
            lr.bolts = Enumerable.Range(0, 3).Select(k => M("VaultBolt_" + k)).Where(t => t != null).ToArray();
            lr.drums = Enumerable.Range(0, 3).Select(k => M("CounterDrum_" + k)).ToArray();
            lr.lampOver = M("LampOver")?.GetComponent<Renderer>(); lr.lampShort = M("LampShort")?.GetComponent<Renderer>(); lr.lampOpen = M("LampOpen")?.GetComponent<Renderer>();
            lr.boxDoors = Enumerable.Range(0, LedgerSlots.BoxCount + 1).Select(k => M($"BoxDoor_{k:00}")).ToArray();
            lr.bellHammer = M("BellHammer");
            foreach (var n in new[] { "Desk", "Bell", "Loupe", "Board", "VaultDoor", "VaultWheel", "LampOver", "TargetText" }) if (M(n) == null) missing.Add(n);
            if (missing.Count > 0) Debug.LogWarning("[Ledger] missing markers/parts: " + string.Join(", ", missing));
            // swing directions: pick the sign that brings the door toward the room (not into the wall)
            lr.vaultOpenAngle = SwingSign(lr.vaultDoor, deskPos) * 108f;
            if (lr.boxDoors[0] != null) lr.boxOpenAngle = SwingSign(lr.boxDoors[0], deskPos) * 112f;
            Log($"swing: vault {lr.vaultOpenAngle:F0}°, boxes {lr.boxOpenAngle:F0}°");

            // target plate (live number, world TMP)
            var tt = M("TargetText"); var tf = M("TargetText_f");
            if (tt != null)
            {
                var go = new GameObject("TargetText"); go.transform.SetParent(lrGo.transform);
                go.transform.position = tt.position;
                var fwd = tf != null ? (tt.position - tf.position) : Vector3.forward; fwd.y = 0;
                go.transform.rotation = Quaternion.LookRotation(fwd.normalized, Vector3.up);
                var tmp = go.AddComponent<TextMeshPro>();
                var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(Root + "/UI/Fonts/NotoSerifJP SDF.asset");
                if (font != null) tmp.font = font;
                tmp.text = "締め高  —"; tmp.alignment = TextAlignmentOptions.Center; tmp.color = new Color(0.95f, 0.86f, 0.62f);
                tmp.enableAutoSizing = true; tmp.fontSizeMin = 0.3f; tmp.fontSizeMax = 2.2f;
                tmp.rectTransform.sizeDelta = new Vector2(0.74f, 0.22f);
                lr.targetText = tmp;
            }
            // vault interior light (runtime: switched on when the door opens)
            var vl = M("VaultLight");
            if (vl != null)
            {
                var l = new GameObject("VaultInnerLight").AddComponent<Light>();
                l.transform.SetParent(lrGo.transform); l.transform.position = vl.position;
                l.type = LightType.Point; l.color = new Color(1f, 0.78f, 0.45f); l.range = 4.5f; l.intensity = 0f;
                l.lightmapBakeType = LightmapBakeType.Realtime; l.shadows = LightShadows.None; l.enabled = false;
                lr.vaultInnerLight = l;
            }
            // drum direction: +1 until a screenshot says otherwise (LedgerRoom.drumSign)
            lr.drumSign = float.TryParse(Environment.GetEnvironmentVariable("HH_LEDGER_DRUMSIGN"), out var ds) ? ds : -1f;

            // ---- player spawns (SceneNet: PlayerSpawns/SP_n), facing the vault
            var spRoot = new GameObject("PlayerSpawns").transform;
            var vaultPos = lr.vaultDoor != null ? lr.vaultDoor.position : Vector3.forward * 3f;
            for (int i = 0; i < 6; i++)
            {
                var m = M("SP_" + i); if (m == null) { missing.Add("SP_" + i); continue; }
                var sp = new GameObject("SP_" + i).transform; sp.SetParent(spRoot);
                sp.position = m.position + Vector3.up * 0.02f;
                var f = vaultPos - sp.position; f.y = 0; sp.rotation = Quaternion.LookRotation(f.normalized, Vector3.up);
            }

            // ---- post (runtime-copied by LedgerRoom for the lights-out exposure), probes, environment
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumePath);
            if (profile == null) { profile = ScriptableObject.CreateInstance<VolumeProfile>(); AssetDatabase.CreateAsset(profile, VolumePath); }
            foreach (var c in profile.components.ToList()) { profile.Remove(c.GetType()); }
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(VolumePath)) if (o != profile) UnityEngine.Object.DestroyImmediate(o, true);
            var ca = profile.Add<ColorAdjustments>(true); ca.postExposure.Override(0.15f); ca.contrast.Override(10f); ca.saturation.Override(-6f);
            var bl = profile.Add<Bloom>(true); bl.intensity.Override(0.55f); bl.threshold.Override(1.0f); bl.scatter.Override(0.6f);
            var vg = profile.Add<Vignette>(true); vg.intensity.Override(0.3f); vg.smoothness.Override(0.45f);
            var tm = profile.Add<Tonemapping>(true); tm.mode.Override(TonemappingMode.ACES);
            foreach (var c in profile.components) { c.name = c.GetType().Name; AssetDatabase.AddObjectToAsset(c, profile); }
            EditorUtility.SetDirty(profile); AssetDatabase.SaveAssets();
            var volGo = new GameObject("PostVolume"); var vol = volGo.AddComponent<Volume>(); vol.isGlobal = true; vol.priority = 5; vol.sharedProfile = profile;
            lr.volume = vol;

            var floor = M("Floor")?.GetComponent<Renderer>();
            var b = floor != null ? floor.bounds : new Bounds(Vector3.zero, new Vector3(10, 0, 7));
            var rp = new GameObject("ReflectionProbe").AddComponent<ReflectionProbe>();
            rp.transform.position = new Vector3(b.center.x, 1.6f, b.center.z);
            rp.mode = ReflectionProbeMode.Baked; rp.boxProjection = true; rp.resolution = 128;
            rp.size = new Vector3(b.size.x + 0.2f, 3.4f, b.size.z + 0.2f); rp.center = new Vector3(0, 0.0f, 0);
            var lpg = new GameObject("LightProbes").AddComponent<LightProbeGroup>();
            var pts = new List<Vector3>();
            for (float x = b.min.x + 0.5f; x <= b.max.x - 0.4f; x += 1.25f)
                for (float z = b.min.z + 0.5f; z <= b.max.z - 0.4f; z += 1.2f)
                    foreach (float y in new[] { 0.35f, 1.2f, 2.3f }) pts.Add(new Vector3(x, y, z));
            lpg.probePositions = pts.ToArray();

            RenderSettings.skybox = null; RenderSettings.sun = null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.05f, 0.05f, 0.065f);
            RenderSettings.ambientEquatorColor = new Color(0.04f, 0.033f, 0.028f);
            RenderSettings.ambientGroundColor = new Color(0.015f, 0.012f, 0.01f);
            RenderSettings.fog = true; RenderSettings.fogMode = FogMode.ExponentialSquared; RenderSettings.fogDensity = 0.02f;
            RenderSettings.fogColor = new Color(0.04f, 0.035f, 0.035f);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;

            var ls = AssetDatabase.LoadAssetAtPath<LightingSettings>(LightingPath);
            if (ls == null) { ls = new LightingSettings(); AssetDatabase.CreateAsset(ls, LightingPath); }
            ls.bakedGI = true; ls.realtimeGI = false; ls.lightmapper = LightingSettings.Lightmapper.ProgressiveCPU;
            ls.mixedBakeMode = MixedLightingMode.IndirectOnly; ls.directionalityMode = LightmapsMode.NonDirectional;
            ls.lightmapResolution = 12f; ls.lightmapMaxSize = 1024; ls.lightmapPadding = 4; ls.lightmapCompression = LightmapCompression.NormalQuality;
            ls.ao = true; ls.aoMaxDistance = 0.6f; ls.aoExponentDirect = 0f; ls.aoExponentIndirect = 1f;
            ls.directSampleCount = 32; ls.indirectSampleCount = 256; ls.environmentSampleCount = 64; ls.maxBounces = 3;
            ls.filteringMode = LightingSettings.FilterMode.Auto;
            EditorUtility.SetDirty(ls);
            Lightmapping.SetLightingSettingsForScene(scene, ls);

            // ---- the trial (in-scene placed NetworkObject: spawned with the scene on every peer)
            var trialGo = new GameObject("LedgerTrial");
            var no = trialGo.AddComponent<NetworkObject>();
            var trial = trialGo.AddComponent<LedgerTrial>();
            trial.config = cfg;

            // ---- screenshot camera (disabled, not MainCamera)
            var camGo = new GameObject("ScreenshotCamera");
            var cam = camGo.AddComponent<Camera>(); cam.enabled = false; cam.fieldOfView = 62f; cam.nearClipPlane = 0.05f; cam.farClipPlane = 60f;
            var acd = camGo.AddComponent<UniversalAdditionalCameraData>(); acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;

            EditorSceneManager.SaveScene(scene, ScenePath);
            // NGO creates GlobalObjectIdHash in OnValidate; make sure it ran in batch mode, then save again
            typeof(NetworkObject).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.Invoke(no, null);
            EditorUtility.SetDirty(no);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            var h = typeof(NetworkObject).GetField("GlobalObjectIdHash", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(no);
            Log($"scene saved {ScenePath}; LedgerTrial GlobalObjectIdHash={h}; probes={pts.Count}; lights={lightRoot.childCount}");
        }

        static float SwingSign(Transform door, Vector3 toward)
        {
            if (door == null) return -1f;
            var mf = door.GetComponent<MeshFilter>();
            var centreLocal = mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds.center : Vector3.zero;
            var rest = door.localRotation;
            float Dist(float a)
            {
                door.localRotation = rest * Quaternion.Euler(0f, a, 0f);
                float d = (door.TransformPoint(centreLocal) - toward).magnitude;
                door.localRotation = rest;
                return d;
            }
            return Dist(-90f) <= Dist(90f) ? -1f : 1f;
        }

        // ================================================================== bake (draft only by default)
        [MenuItem("Hollow Hours/Ledger/4. Bake (draft)")]
        public static void Bake()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var ls = Lightmapping.lightingSettings;
            string q = (Environment.GetEnvironmentVariable("HH_BAKE_QUALITY") ?? "draft").ToLowerInvariant();
            if (Environment.GetEnvironmentVariable("HH_LIGHTMAPPER") == "gpu") ls.lightmapper = LightingSettings.Lightmapper.ProgressiveGPU;
            if (q == "draft") { ls.lightmapResolution = 3f; ls.indirectSampleCount = 64; ls.directSampleCount = 16; ls.environmentSampleCount = 32; }
            var t0 = DateTime.Now;
            bool ok = Lightmapping.Bake();
            long px = 0;
            foreach (var lm in LightmapSettings.lightmaps) if (lm.lightmapColor) px += (long)lm.lightmapColor.width * lm.lightmapColor.height;
            Log($"bake ({q}) ok={ok} took {(DateTime.Now - t0).TotalMinutes:F1} min, maps={LightmapSettings.lightmaps.Length} texels={px}");
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        // ================================================================== screenshots
        [MenuItem("Hollow Hours/Ledger/5. Screenshots")]
        public static void Screenshots()
        {
            var scene = SceneManager.GetActiveScene();
            if (scene.path != ScenePath) scene = EditorSceneManager.OpenScene(ScenePath);
            Directory.CreateDirectory(OutDir);
            string tag = Environment.GetEnvironmentVariable("HH_SHOT_TAG") ?? "ledger";
            var cam = GameObject.Find("ScreenshotCamera").GetComponent<Camera>();
            var lr = UnityEngine.Object.FindFirstObjectByType<LedgerRoom>();
            Shader.SetGlobalFloat("_HH_Dryness", 1f);
            Vector3 P(string n) { var t = GameObject.Find(n); return t != null ? t.transform.position : Vector3.zero; }
            Vector3 vault = lr.vaultDoor != null ? lr.vaultDoor.position : P("VaultDoor");
            Vector3 desk = P("Desk"), sp = P("SP_1"), npc0 = P("NPC_0"), npc3 = P("NPC_3"), box = P("BX_05"), counter = P("Counter");
            Vector3 eye = Vector3.up * 1.62f;
            var mpb = new MaterialPropertyBlock();
            void Lamp(Renderer r, Color c) { if (r == null) return; r.GetPropertyBlock(mpb); mpb.SetColor("_EmissionColor", c); r.SetPropertyBlock(mpb); }
            void Shot(string name, Vector3 from, Vector3 at, float fov = 62f)
            {
                cam.transform.position = from; cam.transform.rotation = Quaternion.LookRotation(at - from, Vector3.up); cam.fieldOfView = fov;
                int w = 1600, h = 900;
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                cam.targetTexture = rt; cam.enabled = true;
                cam.Render(); cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
                File.WriteAllBytes(Path.Combine(OutDir, $"{tag}_{name}.png"), tex.EncodeToPNG());
                cam.targetTexture = null; RenderTexture.active = null; cam.enabled = false;
                UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(tex);
            }
            Vector3 Flat(Vector3 v) { v.y = 0; return v; }
            var toVault = Flat(vault - desk).normalized;
            var side = Vector3.Cross(Vector3.up, toVault);
            lr.ShowCounterNow(37);
            if (lr.targetText != null) { lr.targetText.text = "締め高  37万円"; lr.targetText.ForceMeshUpdate(); }
            Lamp(lr.lampOver, new Color(0.08f, 0.01f, 0.01f)); Lamp(lr.lampShort, new Color(0.08f, 0.01f, 0.01f)); Lamp(lr.lampOpen, new Color(0.01f, 0.06f, 0.02f));
            Shot("entrance", Flat(sp) + eye, Flat(vault) + Vector3.up * 1.3f);
            Shot("desk", Flat(desk) - toVault * 1.1f + Vector3.up * 1.45f, desk + toVault * 0.1f, 55f);
            Shot("vault", Flat(vault) - toVault * 3.0f + Vector3.up * 1.55f, Flat(vault) + Vector3.up * 1.6f, 60f);
            Shot("counter", Flat(counter) - toVault * 1.6f + Vector3.up * 2.2f, counter, 38f);
            Shot("boxes", Flat(desk) - side * 0.6f + eye, box, 62f);
            Shot("nook", Flat(desk) + eye - toVault * 0.4f, npc0 + Vector3.up * 1.0f, 62f);
            Shot("windows", Flat(npc3) + eye, Flat(npc3) + side * 6f + Vector3.up * 1.2f, 64f);
            Shot("back", Flat(vault) - toVault * 1.0f + eye, Flat(sp) + Vector3.up * 1.1f, 66f);
            // the vault open: door swung, inner light on, 開 lit
            if (lr.vaultDoor != null)
            {
                var rest = lr.vaultDoor.localRotation;
                lr.vaultDoor.localRotation = rest * Quaternion.Euler(0f, lr.vaultOpenAngle, 0f);
                if (lr.vaultInnerLight != null) { lr.vaultInnerLight.enabled = true; lr.vaultInnerLight.intensity = 2.4f; }
                Lamp(lr.lampOpen, new Color(0.6f, 3.2f, 1.2f));
                Shot("vault_open", Flat(vault) - toVault * 3.2f - side * 0.8f + Vector3.up * 1.55f, Flat(vault) + Vector3.up * 1.2f, 60f);
                lr.vaultDoor.localRotation = rest;
                if (lr.vaultInnerLight != null) { lr.vaultInnerLight.enabled = false; lr.vaultInnerLight.intensity = 0f; }
            }
            // over-declared: 多 lit
            Lamp(lr.lampOpen, new Color(0.01f, 0.06f, 0.02f)); Lamp(lr.lampOver, new Color(4f, 0.35f, 0.25f));
            lr.ShowCounterNow(41);
            Shot("counter_over", Flat(counter) - toVault * 1.6f + Vector3.up * 2.2f, counter, 38f);
            Lamp(lr.lampOver, Color.black);
            foreach (var r in new[] { lr.lampOver, lr.lampShort, lr.lampOpen }) if (r != null) r.SetPropertyBlock(null);
            lr.ShowCounterNow(0);
            if (lr.targetText != null) lr.targetText.text = "締め高  —";
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Log("screenshots -> " + OutDir);
        }
    }
}
