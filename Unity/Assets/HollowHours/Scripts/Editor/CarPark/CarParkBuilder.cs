// Hollow Hours — Car Park (Iron II) art scene builder (owner: carpark-art).
// Builds Scenes/CarPark.unity from the Blender export (tools/blender/build_carpark.py → carpark_pack.py):
//   Unity.exe -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.CarParkBuilder.BuildAll
//   env HH_BAKE_QUALITY = draft | full (default) | none,  HH_LIGHTMAPPER = gpu,  HH_SHOT_TAG = <prefix>
// Steps: materials (Materials/CarPark) → FBX import → scene (structure, cars, markers, lights, probes, post, rain FX,
// wet reflections, colliders, NavMeshSurface bake) → bake + occlusion culling → screenshots (art/renders/carpark/).
// Idempotent: the scene and every generated asset are rebuilt from scratch on each run.
//
// Scene contract (docs/trials/CAR_PARK.md + docs/ARCHITECTURE.md): no player, no enabled MainCamera. Markers with the exact
// spec names: PlayerSpawns/SP_0..5, Hunter/HS_0..3, Patrol/PT_<level>_<nn>, Fuses/FZ_00..15, Exit/CTRL_Shutter (+ Slot_0..3),
// Exit/Shutter (mesh root, local +Y opens), Cars/Car_<nnn> (+ Alarm), Stairs/ST_A_<l>/ST_B_<l>, Hide/HD_<nn>; +Z = facing.
// A disabled, EditorOnly "ScreenshotCamera" is kept for screenshots only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HollowHours.CarParkFX;
using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace HollowHours.EditorTools
{
    public static class CarParkBuilder
    {
        const string Tag = "[CarPark]";
        const string Art = "Assets/HollowHours/Art/CarPark";
        const string ModelDir = Art + "/Models";
        const string TexDir = Art + "/Textures";
        const string StructFbx = ModelDir + "/CarPark.fbx";
        const string CarsFbx = ModelDir + "/CarPark_Cars.fbx";
        const string LayoutPath = ModelDir + "/carpark_layout.json";
        const string SharedArt = "Assets/HollowHours/Art";
        const string SharedMatDir = "Assets/HollowHours/Materials";
        const string MatDir = SharedMatDir + "/CarPark";
        const string StandInDir = MatDir + "/StandIn";
        const string SceneDir = "Assets/HollowHours/Scenes";
        const string ScenePath = SceneDir + "/CarPark.unity";
        const string PostPath = SceneDir + "/CarPark_Post.asset";
        const string BlackoutPath = SceneDir + "/CarPark_Blackout.asset";
        const string LightingPath = SceneDir + "/CarPark_Lighting.lighting";
        const string NavPath = SceneDir + "/CarPark_NavMesh.asset";
        const string ReflMeshPath = SceneDir + "/CarPark_WetReflections.asset";
        const string LeakMeshPath = SceneDir + "/CarPark_Leaks.asset";

        // =================================================================== layout (written by carpark_pack.py for JsonUtility)
#pragma warning disable 0649
        [Serializable] class Layout
        {
            public float[] levels; public float roof, slab, clear; public float[] footprint;
            public MarkerJ[] markers; public CarJ[] cars; public LightJ[] lights; public ShutterJ shutter;
            public RProbeJ[] reflectionProbes; public float[] lightProbesFlat; public EdgeJ[] rainEdges; public LeakJ[] leaks;
            public StatJ[] statsList; public int seed;
        }
        [Serializable] class MarkerJ { public string path; public float[] pos, fwd; }
        [Serializable] class BoxJ { public float[] center, size; }
        [Serializable] class CarJ
        {
            public string name, mesh, kind; public bool covered; public int level; public float[] pos; public float yaw;
            public float[] alarm; public BoxJ[] boxes; public float length, width; public int[] tris;
        }
        [Serializable] class LightJ { public string kind, mode, name, mesh; public float[] color, pos; public float intensity, range; }
        [Serializable] class ShutterJ { public float[] pos, size; public string mesh; }
        [Serializable] class RProbeJ { public float[] pos, center, size; }
        [Serializable] class EdgeJ { public float[] a, b, inward; public float depth; }
        [Serializable] class LeakJ { public float[] pos; public int level; }
        [Serializable] class StatJ { public string name; public int tris; }
#pragma warning restore 0649

        static Vector3 V(float[] a) => a == null || a.Length < 3 ? Vector3.zero : new Vector3(a[0], a[1], a[2]);
        static Color Col(float[] a, float k = 1f) => a == null || a.Length < 3 ? Color.white : new Color(a[0] * k, a[1] * k, a[2] * k, 1f);

        static Layout LoadLayout()
        {
            if (!File.Exists(LayoutPath)) throw new Exception($"{Tag} {LayoutPath} missing (run python -I tools/blender/carpark_pack.py)");
            return JsonUtility.FromJson<Layout>(File.ReadAllText(LayoutPath));
        }

        // =================================================================== entry points
        /// Materials + scene + bake (per HH_BAKE_QUALITY) + screenshots. Idempotent.
        public static void BuildAll()
        {
            BuildScene();
            string q = (Environment.GetEnvironmentVariable("HH_BAKE_QUALITY") ?? "full").ToLowerInvariant();
            if (q != "none" && q != "skip") Bake();
            Screenshots();
        }

        /// Scene only + screenshots (no bake): quick look while iterating.
        public static void BuildAndShoot() { BuildScene(); Screenshots(); }

        /// Bake (HH_BAKE_QUALITY) + screenshots (HH_SHOTS / HH_SHOT_TAG) + carpark-logic's InjectArtOnly, in one editor session.
        public static void BakeShootInject()
        {
            Bake();
            Screenshots();
            var inject = Type.GetType("HollowHours.EditorTools.CarParkLogicBuilder, Assembly-CSharp-Editor")?.GetMethod("InjectArtOnly");
            if (inject == null) Debug.LogError($"{Tag} CarParkLogicBuilder.InjectArtOnly not found: run it separately");
            else inject.Invoke(null, null);
        }

        public static void BakeAndShoot() { Bake(); Screenshots(); }

        // =================================================================== textures / materials
        enum TK { Color, Normal, Data, Lut }

        static void SetTextureImport(string path, TK kind, int maxSize, bool alpha = false)
        {
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) { Debug.LogWarning($"{Tag} no texture importer for " + path); return; }
            bool dirty = false;
            void Set<TV>(TV cur, TV want, Action<TV> f) { if (!EqualityComparer<TV>.Default.Equals(cur, want)) { f(want); dirty = true; } }
            Set(ti.textureType, kind == TK.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default, v => ti.textureType = v);
            if (kind != TK.Normal) Set(ti.sRGBTexture, kind == TK.Color || (kind == TK.Lut && !path.Contains("mask")), v => ti.sRGBTexture = v);
            Set(ti.maxTextureSize, maxSize, v => ti.maxTextureSize = v);
            Set(ti.alphaIsTransparency, alpha, v => ti.alphaIsTransparency = v);
            Set(ti.mipmapEnabled, kind != TK.Lut, v => ti.mipmapEnabled = v);
            Set(ti.mipMapsPreserveCoverage, alpha, v => ti.mipMapsPreserveCoverage = v);
            if (alpha) Set(ti.alphaTestReferenceValue, 0.5f, v => ti.alphaTestReferenceValue = v);
            Set(ti.filterMode, kind == TK.Lut ? FilterMode.Point : FilterMode.Trilinear, v => ti.filterMode = v);
            Set(ti.anisoLevel, kind == TK.Lut ? 0 : 4, v => ti.anisoLevel = v);
            Set(ti.textureCompression, kind == TK.Lut ? TextureImporterCompression.Uncompressed : TextureImporterCompression.Compressed, v => ti.textureCompression = v);
            var android = ti.GetPlatformTextureSettings("Android");
            var fmt = kind == TK.Lut ? TextureImporterFormat.RGBA32 : kind == TK.Normal ? TextureImporterFormat.ASTC_5x5
                    : (kind == TK.Color && maxSize >= 2048 && path.Contains("atlas")) ? TextureImporterFormat.ASTC_5x5 : TextureImporterFormat.ASTC_6x6;
            if (!android.overridden || android.format != fmt || android.maxTextureSize != maxSize)
            {
                android.overridden = true; android.maxTextureSize = maxSize; android.format = fmt;
                ti.SetPlatformTextureSettings(android); dirty = true;
            }
            if (dirty) ti.SaveAndReimport();
        }

        static Texture2D T(string file, TK kind, int max, bool alpha = false)
        {
            string p = TexDir + "/" + file;
            SetTextureImport(p, kind, max, alpha);
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
            if (t == null) Debug.LogWarning($"{Tag} missing texture " + p);
            return t;
        }

        static Material GetOrCreateMat(string path, Shader sh)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, path); }
            if (m.shader != sh) m.shader = sh;
            m.shaderKeywords = new string[0];
            return m;
        }

        static Texture2D _surface, _ripple;

        static void SetWeather(Material m, float wet, float porosity, float grime, float rust, float puddles, float streaks)
        {
            m.SetFloat("_Wetness", wet); m.SetFloat("_Porosity", porosity);
            m.SetFloat("_WetSmoothness", 0.86f);
            m.SetFloat("_PuddleAmount", puddles); m.SetFloat("_PuddleScale", 6f);
            m.SetFloat("_RippleStrength", 0.8f); m.SetFloat("_RippleScale", 1.6f);
            m.SetFloat("_StreakAmount", streaks);
            m.SetFloat("_GrimeAmount", grime); m.SetFloat("_GrimeScale", 3f);
            m.SetFloat("_GroundGrime", 0f); m.SetFloat("_GroundHeight", 0f);   // multi-storey: no single ground height
            m.SetFloat("_RustAmount", rust);
            m.SetFloat("_VertexMasks", 1f);
            m.SetColor("_GrimeColor", new Color(0.56f, 0.52f, 0.47f, 1f));
            m.SetColor("_RustColor", new Color(0.32f, 0.14f, 0.06f, 1f));
            m.SetTexture("_SurfaceMaps", _surface); m.SetTexture("_RippleMap", _ripple);
        }

        /// HollowHours/WetLit material (docs/SHADERS.md recipe). With a mask map: metallic/smoothness/porosity come from it.
        static Material Wet(string name, Texture2D albedo, Color tint, Texture2D nrm, Texture2D mask, Texture2D emis, Color emisCol,
                            float giScale, float metal, float smooth, float wet, float porosity, float grime, float rust, float puddles, float streaks,
                            Shader shader = null)
        {
            var sh = shader ?? Shader.Find("HollowHours/WetLit");
            if (sh == null) throw new Exception($"{Tag} HollowHours/WetLit not found (shader compile error?)");
            var m = GetOrCreateMat($"{MatDir}/{name}.mat", sh);
            m.SetTexture("_BaseMap", albedo); m.SetColor("_BaseColor", tint);
            m.SetFloat("_Metallic", metal); m.SetFloat("_Smoothness", smooth); m.SetFloat("_OcclusionStrength", 0.85f);
            m.SetTexture("_BumpMap", nrm); m.SetFloat("_BumpScale", 1f);
            if (nrm) m.EnableKeyword("_NORMALMAP");
            m.SetTexture("_MaskMap", mask);
            if (mask) { m.EnableKeyword("_MASKMAP"); m.SetFloat("_Metallic", 1f); m.SetFloat("_Smoothness", 1f); porosity = 1f; }
            m.SetTexture("_EmissionMap", emis);
            m.SetColor("_EmissionColor", emisCol);
            m.SetFloat("_EmissionGIScale", giScale);
            bool emissive = emisCol.maxColorComponent > 0f;
            if (emissive) m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = emissive && giScale > 0f ? MaterialGlobalIlluminationFlags.BakedEmissive : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            SetWeather(m, wet, porosity, grime, rust, puddles, streaks);
            m.enableInstancing = false;   // SRP Batcher
            EditorUtility.SetDirty(m);
            return m;
        }

        const string CutoutShaderPath = "Assets/HollowHours/Shaders/CarPark/CPWetLitCutout.shader";
        const string CutoutShaderName = "HollowHours/CarPark/WetLitCutout";

        /// Floor paint needs an alpha cut-out version of visuals' HollowHours/WetLit (opaque only). Generated from the current
        /// HHWetLit.shader text on every build so it never drifts: alpha test in all passes, AlphaTest queue. Returns null
        /// (caller falls back to opaque WetLit) if the source no longer has the expected anchors.
        static Shader EnsureCutoutShader()
        {
            const string src = "Assets/HollowHours/Shaders/HHWetLit.shader";
            if (!File.Exists(src)) return null;
            string s = File.ReadAllText(src);
            string[] anchors = { "Shader \"HollowHours/WetLit\"", "#include \"HHWetInput.hlsl\"", "\"RenderType\" = \"Opaque\"", "\"Queue\" = \"Geometry\"",
                                 "half4 albedoAlpha = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap));", "HLSLPROGRAM" };
            foreach (var a in anchors) if (!s.Contains(a)) { Debug.LogWarning($"{Tag} HHWetLit.shader changed (no '{a}'): floor paint falls back to opaque"); return null; }
            s = "// GENERATED by CarParkBuilder.EnsureCutoutShader from HHWetLit.shader (owner: visuals) - do not edit, rebuild instead.\n" + s;
            s = s.Replace("Shader \"HollowHours/WetLit\"", $"Shader \"{CutoutShaderName}\"");
            s = s.Replace("#include \"HHWetInput.hlsl\"", "#include \"../HHWetInput.hlsl\"");
            s = s.Replace("\"RenderType\" = \"Opaque\"", "\"RenderType\" = \"TransparentCutout\"").Replace("\"Queue\" = \"Geometry\"", "\"Queue\" = \"AlphaTest\"");
            s = s.Replace("HLSLPROGRAM", "HLSLPROGRAM\n            #pragma shader_feature_local _ALPHATEST_ON");
            s = s.Replace("half4 albedoAlpha = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap));",
                          "half4 albedoAlpha = SampleAlbedoAlpha(uv, TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap));\n            #if defined(_ALPHATEST_ON)\n                clip(albedoAlpha.a - _Cutoff);\n            #endif");
            Directory.CreateDirectory(Path.GetDirectoryName(CutoutShaderPath));
            if (!File.Exists(CutoutShaderPath) || File.ReadAllText(CutoutShaderPath) != s)
            {
                File.WriteAllText(CutoutShaderPath, s);
                AssetDatabase.ImportAsset(CutoutShaderPath, ImportAssetOptions.ForceSynchronousImport);
            }
            return AssetDatabase.LoadAssetAtPath<Shader>(CutoutShaderPath);
        }

        static Material Fx(string name, string tex, Color col, bool additive = false)
        {
            string tp = $"{SharedArt}/FX/{tex}";   // visuals' sprites (read-only)
            var m = GetOrCreateMat($"{MatDir}/{name}.mat", Shader.Find("Universal Render Pipeline/Particles/Unlit"));
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(tp);
            if (t == null) Debug.LogWarning($"{Tag} missing FX sprite {tp} (run python -I tools/pack_unity_textures.py Unity)");
            m.SetTexture("_BaseMap", t); m.SetColor("_BaseColor", col);
            m.SetFloat("_Surface", 1); m.SetFloat("_Blend", additive ? 2 : 0);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            EditorUtility.SetDirty(m);
            return m;
        }

        [MenuItem("Hollow Hours/Car Park/Build Materials")]
        public static void BuildMaterials()
        {
            Directory.CreateDirectory(MatDir); Directory.CreateDirectory(StandInDir);
            AssetDatabase.Refresh();
            _surface = AssetDatabase.LoadAssetAtPath<Texture2D>(SharedArt + "/Generated/hh_surface.png");
            _ripple = AssetDatabase.LoadAssetAtPath<Texture2D>(SharedArt + "/Generated/hh_ripple.png");
            if (_surface == null) Debug.LogWarning($"{Tag} hh_surface.png missing (visuals' pack_unity_textures.py)");

            var floorD = T("garage_floor_diff.jpg", TK.Color, 2048); var floorN = T("garage_floor_nrm.jpg", TK.Normal, 2048); var floorM = T("garage_floor_mask.png", TK.Data, 1024);
            var concD = T("concrete_slab_wall_diff.jpg", TK.Color, 1024); var concN = T("concrete_slab_wall_nrm.jpg", TK.Normal, 1024); var concM = T("concrete_slab_wall_mask.png", TK.Data, 512);
            var palD = T("cp_palette_diff.png", TK.Lut, 128); var palM = T("cp_palette_mask.png", TK.Lut, 128); var palE = T("cp_palette_emis.png", TK.Lut, 128);
            var atD = T("cp_atlas_diff.png", TK.Color, 2048, alpha: true); var atE = T("cp_atlas_emis.png", TK.Color, 1024); var atM = T("cp_atlas_mask.png", TK.Data, 1024);
            var carD = T("cp_car_diff.png", TK.Color, 1024); var carE = T("cp_car_emis.png", TK.Color, 512); var carM = T("cp_car_mask.png", TK.Data, 512);
            var decD = T("cp_decals_diff.png", TK.Color, 1024);
            var meshT = T("cp_mesh.png", TK.Color, 256, alpha: true);

            //            name          albedo  tint                              normal  mask   emission  emission colour       GI   met  smo  wet  por  grime rust  pud  streak
            Wet("CP_Floor", floorD, Color.white, floorN, floorM, null, Color.black, 0f, 0f, 0.4f, 1.0f, 0.6f, 0.55f, 0f, 1.0f, 0f);
            Wet("CP_Ramp", floorD, new Color(0.84f, 0.84f, 0.84f), floorN, floorM, null, Color.black, 0f, 0f, 0.4f, 0.85f, 0.6f, 0.7f, 0f, 0.45f, 0f);
            Wet("CP_Concrete", concD, Color.white, concN, concM, null, Color.black, 0f, 0f, 0.3f, 0.6f, 0.7f, 0.8f, 0.15f, 0f, 0.6f);
            Wet("CP_Palette", palD, Color.white, null, palM, palE, Color.white * 6f, 0.6f, 0f, 0.5f, 0.6f, 1f, 0.7f, 1.0f, 0f, 0.4f);
            Wet("CP_Atlas", atD, Color.white, null, atM, atE, Color.white * 1.6f, 1f, 0f, 0.5f, 0.8f, 1f, 0.5f, 0.4f, 0.8f, 0.3f);
            var cut = EnsureCutoutShader();
            var marks = Wet("CP_Marks", atD, Color.white, null, atM, null, Color.black, 0f, 0f, 0.5f, 1.0f, 1f, 0.5f, 0.2f, 1.0f, 0f, cut);
            if (cut != null)
            {
                marks.SetFloat("_Cutoff", 0.5f); marks.EnableKeyword("_ALPHATEST_ON");
                marks.SetOverrideTag("RenderType", "TransparentCutout"); marks.renderQueue = (int)RenderQueue.AlphaTest;
                EditorUtility.SetDirty(marks);
            }
            Wet("CP_Car", carD, Color.white, null, carM, carE, Color.white * 2.0f, 0f, 0f, 0.5f, 0.7f, 1f, 0.4f, 0.3f, 0f, 0.3f);

            var decal = GetOrCreateMat(MatDir + "/CP_Decal.mat", Shader.Find("HollowHours/DecalMultiply"));
            decal.SetTexture("_BaseMap", decD); decal.SetFloat("_Strength", 1f); decal.renderQueue = -1;
            EditorUtility.SetDirty(decal);

            // welded steel mesh panels: URP Lit alpha-clip, double sided
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            var mesh = GetOrCreateMat(MatDir + "/CP_Mesh.mat", lit);
            mesh.SetFloat("_WorkflowMode", 1); mesh.SetFloat("_Surface", 0);
            mesh.SetTexture("_BaseMap", meshT); mesh.SetColor("_BaseColor", new Color(0.55f, 0.57f, 0.57f, 1f));
            mesh.SetFloat("_Metallic", 0.75f); mesh.SetFloat("_Smoothness", 0.45f);
            mesh.SetFloat("_AlphaClip", 1f); mesh.SetFloat("_Cutoff", 0.5f); mesh.EnableKeyword("_ALPHATEST_ON");
            mesh.SetFloat("_Cull", 0f); mesh.doubleSidedGI = true;
            mesh.SetOverrideTag("RenderType", "TransparentCutout");
            mesh.renderQueue = (int)RenderQueue.AlphaTest;
            EditorUtility.SetDirty(mesh);

            // view-dependent wet-floor streaks under the lamps (visuals' HollowHours/WetReflection)
            var wr = GetOrCreateMat(MatDir + "/CP_WetReflection.mat", Shader.Find("HollowHours/WetReflection"));
            wr.SetFloat("_Intensity", 0.34f); wr.SetFloat("_Stretch", 0.75f); wr.SetFloat("_PuddleBoost", 1.4f);
            wr.SetFloat("_PuddleScale", 6f); wr.SetFloat("_FadeStart", 16f); wr.SetFloat("_FadeEnd", 32f);
            wr.SetTexture("_SurfaceMaps", _surface); wr.renderQueue = -1;
            EditorUtility.SetDirty(wr);

            Fx("CP_FX_Rain", "rain_streak.png", new Color(0.72f, 0.76f, 0.86f, 0.30f));
            Fx("CP_FX_Spray", "rain_streak.png", new Color(0.8f, 0.83f, 0.9f, 0.42f));
            Fx("CP_FX_Splash", "rain_splash.png", new Color(0.78f, 0.82f, 0.9f, 0.4f));
            Fx("CP_FX_Drip", "rain_streak.png", new Color(0.85f, 0.88f, 0.95f, 0.55f));
            AssetDatabase.SaveAssets();
            Debug.Log($"{Tag} materials built");
        }

        /// Visuals' shared M_* (read-only). Missing ones get a stand-in in Materials/CarPark/StandIn from materials.json.
        static Material SharedMaterial(string name)
        {
            var shared = AssetDatabase.LoadAssetAtPath<Material>($"{SharedMatDir}/{name}.mat");
            if (shared != null) return shared;
            string p = $"{StandInDir}/{name}.mat";
            Dictionary<string, object> def = null;
            try { def = ((Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(SharedArt + "/materials.json")))[name] as Dictionary<string, object>; } catch { }
            var w = GetOrCreateMat(p, Shader.Find("HollowHours/WetLit"));
            float F(string k, float d) => def != null && def.TryGetValue(k, out var v) && v != null ? Convert.ToSingle(v) : d;
            Color C3(string k, Color d)
            {
                if (def == null || !def.TryGetValue(k, out var v) || !(v is List<object> l) || l.Count < 3) return d;
                return new Color(Convert.ToSingle(l[0]), Convert.ToSingle(l[1]), Convert.ToSingle(l[2]), 1f);
            }
            w.SetColor("_BaseColor", C3("color", new Color(0.4f, 0.4f, 0.42f)));
            w.SetFloat("_Metallic", F("metal", name.Contains("metal") ? 0.6f : 0f));
            w.SetFloat("_Smoothness", 1f - F("rough", 0.5f));
            if (def != null && def.TryGetValue("tex", out var tv) && tv is string t)
            {
                w.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{SharedArt}/Textures/{t}/{t}_diff.jpg"));
                w.SetColor("_BaseColor", C3("tint", Color.white));
            }
            SetWeather(w, F("wet", 0.5f), 0.4f, F("grime", 0.5f), F("rust", 0.3f), 0f, 0.5f);
            EditorUtility.SetDirty(w);
            Debug.Log($"{Tag} stand-in material {p} (shared {name} missing)");
            return w;
        }

        // =================================================================== import
        static void ImportModel(string path, bool lightmapped, float smoothing)
        {
            var mi = AssetImporter.GetAtPath(path) as ModelImporter;
            if (mi == null) throw new Exception($"{Tag} FBX not found {path} (run python -I tools/blender/carpark_pack.py)");
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.generateSecondaryUV = lightmapped;
            if (lightmapped)
            {
                mi.secondaryUVHardAngle = 88f;
                mi.secondaryUVMarginMethod = ModelImporterSecondaryUVMarginMethod.Manual;
                mi.secondaryUVPackMargin = 8f;
            }
            mi.importNormals = ModelImporterNormals.Calculate;
            mi.normalSmoothingAngle = smoothing;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false; mi.importBlendShapes = false;
            mi.isReadable = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;   // vertex colours carry the weather masks
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
            mi.SaveAndReimport();
            int mapped = 0;
            foreach (var em in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().Select(m => m.name).Distinct().ToList())
            {
                var target = em.StartsWith("CP_") ? AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{em}.mat") : SharedMaterial(em);
                if (target != null) { mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), em), target); mapped++; }
                else Debug.LogWarning($"{Tag} no material for {em}");
            }
            mi.SaveAndReimport();
            Debug.Log($"{Tag} imported {path}: {mapped} materials remapped");
        }

        // =================================================================== helpers
        static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }

        /// New GameObject sharing a mesh of the cars FBX; Blender (x, y, z) imports as (-x, z, -y) → turned 180° about Y.
        static Transform CloneMesh(GameObject prefab, string meshName, Transform parent, string newName)
        {
            var src = FindChild(prefab.transform, meshName);
            if (src == null || src.GetComponent<MeshFilter>() == null) return null;
            var go = new GameObject(newName);
            go.transform.SetParent(parent, false);
            var local = prefab.transform.worldToLocalMatrix * src.localToWorldMatrix;
            var fix = Quaternion.Euler(0, 180f, 0);
            go.transform.localPosition = fix * (Vector3)local.GetColumn(3);
            go.transform.localRotation = fix * local.rotation;
            go.AddComponent<MeshFilter>().sharedMesh = src.GetComponent<MeshFilter>().sharedMesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = src.GetComponent<MeshRenderer>().sharedMaterials;
            return go.transform;
        }

        static void LightmapScale(Renderer r, float s)
        {
            var so = new SerializedObject(r);
            so.FindProperty("m_ScaleInLightmap").floatValue = s;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static void NoGI(MeshRenderer r)
        {
            r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            r.receiveGI = ReceiveGI.LightProbes; r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        static Transform Group(Dictionary<string, Transform> groups, string path)
        {
            if (groups.TryGetValue(path, out var t)) return t;
            int i = path.LastIndexOf('/');
            var parent = i > 0 ? Group(groups, path.Substring(0, i)) : null;
            var go = new GameObject(i > 0 ? path.Substring(i + 1) : path).transform;
            if (parent) go.SetParent(parent, false);
            groups[path] = go;
            return go;
        }

        static int LevelOf(Layout L, float y)
        {
            int lv = 0;
            for (int i = 0; i < L.levels.Length; i++) if (y >= L.levels[i] - 0.5f) lv = i;
            return lv;
        }

        static bool Inside(Layout L, Vector3 p) => p.x > L.footprint[0] && p.x < L.footprint[1] && p.z > L.footprint[2] && p.z < L.footprint[3];

        /// Same wind-driven wetness rule as build_carpark.py exposure_inside (floor only).
        static float Wetness(Layout L, Vector3 p)
        {
            float best = 0f;
            foreach (var e in L.rainEdges)
            {
                var a = new Vector2(e.a[0], e.a[2]); var b = new Vector2(e.b[0], e.b[2]); var c = new Vector2(p.x, p.z);
                var ab = b - a; float t = Mathf.Clamp01(Vector2.Dot(c - a, ab) / Mathf.Max(1e-4f, ab.sqrMagnitude));
                float d = Vector2.Distance(c, a + ab * t);
                best = Mathf.Max(best, Mathf.Pow(Mathf.Max(0f, 1f - Mathf.Max(0f, d - 0.25f) / e.depth), 1.35f));
            }
            foreach (var lk in L.leaks)
            {
                var q = V(lk.pos);
                if (Mathf.Abs(q.y - 2.75f - p.y) > 1.6f) continue;
                float d = Vector2.Distance(new Vector2(q.x, q.z), new Vector2(p.x, p.z));
                if (d < 2.2f) best = Mathf.Max(best, (1f - d / 2.2f) * 0.9f);
            }
            return Mathf.Clamp01(best);
        }

        /// Blender writes intensities as authored for a 1/r falloff feel; URP bakes physically (inverse square), so the
        /// lamps get a per-kind gain here (tuned on the screenshots: pools of light under the fixtures, dark between).
        static float LightGain(string name)
        {
            name = name ?? "";
            if (name.StartsWith("ramp_")) return 6.0f;   // hung 2.5-5 m above the ramp deck (under the next ramp): needs ~2.3x a deck tube
            if (name.StartsWith("fx_") || name.StartsWith("flk")) return FixtureGain;
            if (name.StartsWith("stair")) return 0.9f;
            if (name.StartsWith("street")) return 7.0f;
            if (name.StartsWith("city") || name.StartsWith("pylon") || name.StartsWith("roofsign") || name.StartsWith("vending")) return 3.0f;
            if (name == "exit_shutter") return 1.2f;   // the trial's goal: a readable green halo on the housing
            if (name.StartsWith("exit") || name.StartsWith("fire")) return 0.6f;   // sign glow, not a green-washed ceiling (d2 stairA)
            return 2.0f;
        }
        const float FixtureGain = 2.6f;
        static readonly Color TubeColor = new Color(0.86f, 0.95f, 1.0f);
        static readonly Color SodiumColor = new Color(1.0f, 0.71f, 0.43f);
        static readonly Color StreetLedColor = new Color(0.9f, 0.95f, 1.0f);

        static float RangeGain(string name)
        {
            name = name ?? "";
            if (name.StartsWith("ramp_")) return 1.6f;
            if (name.StartsWith("fx_") || name.StartsWith("flk")) return 1.25f;
            if (name.StartsWith("street")) return 1.3f;
            return 1f;
        }

        // =================================================================== scene
        [MenuItem("Hollow Hours/Car Park/Build Scene")]
        public static void BuildScene()
        {
            AssetDatabase.Refresh();
            Directory.CreateDirectory(SceneDir);
            BuildMaterials();
            ImportModel(StructFbx, true, 60f);
            ImportModel(CarsFbx, false, 50f);
            var L = LoadLayout();
            SetAgentSettings();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Shader.SetGlobalFloat("_HH_Dryness", 0f);
            Shader.SetGlobalFloat("_HH_LowDetail", 0f);
            var groups = new Dictionary<string, Transform>();

            // ---------------------------------------------------------------- structure
            var structPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(StructFbx);
            var cp = (GameObject)PrefabUtility.InstantiatePrefab(structPrefab);
            PrefabUtility.UnpackPrefabInstance(cp, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            cp.name = "CarPark";
            cp.transform.SetPositionAndRotation(Vector3.zero, Quaternion.Euler(0, 180f, 0));   // Blender (x,y,z) → Unity (x,z,y)
            var byName = new Dictionary<string, Transform>();
            foreach (var t in cp.GetComponentsInChildren<Transform>(true)) byName[t.name] = t;
            GameObject lightCones = null;
            foreach (var mr in cp.GetComponentsInChildren<MeshRenderer>(true))
            {
                var go = mr.gameObject; string n = go.name;
                var all = StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic |
                          StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.ContributeGI;
                mr.shadowCastingMode = ShadowCastingMode.On; mr.receiveShadows = true;
                mr.receiveGI = ReceiveGI.Lightmaps; mr.lightProbeUsage = LightProbeUsage.BlendProbes;
                mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                if (n.StartsWith("COL_"))
                {
                    var mc = go.AddComponent<MeshCollider>(); mc.sharedMesh = go.GetComponent<MeshFilter>().sharedMesh;
                    UnityEngine.Object.DestroyImmediate(mr);
                    GameObjectUtility.SetStaticEditorFlags(go, 0);
                    continue;
                }
                if (n.StartsWith("Decals") || n.StartsWith("LightCones"))
                {
                    NoGI(mr);
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic);
                    if (n.StartsWith("LightCones")) lightCones = go;
                }
                else if (n.StartsWith("Marks_"))
                {
                    // painted lines / numbers: lightmapped like the floor under them, but no (baked) shadow onto it
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                    LightmapScale(mr, 1f);
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic |
                        StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.ContributeGI);
                }
                else if (n.StartsWith("Mesh_"))
                {
                    mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveGI = ReceiveGI.LightProbes;
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic);
                }
                else if (n.StartsWith("Flicker_") || n == "Shutter")
                {
                    mr.receiveGI = ReceiveGI.LightProbes; mr.shadowCastingMode = n == "Shutter" ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    GameObjectUtility.SetStaticEditorFlags(go, 0);
                }
                else if (n.StartsWith("Skyline"))
                {
                    NoGI(mr);
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic);
                }
                else if (n.StartsWith("City_") || n.StartsWith("Expressway"))
                {
                    // the city lights the bake (shadows, bounce) but takes its own light from probes: no lightmap texels
                    mr.receiveGI = ReceiveGI.LightProbes;
                    GameObjectUtility.SetStaticEditorFlags(go, all);
                }
                else
                {
                    float s = n.StartsWith("Roof") ? 0.15f : n.StartsWith("Towers_Out") ? 0.3f : n.StartsWith("Outside_Ground") ? 0.35f :
                              n.StartsWith("Stair_") ? 1.2f : 1f;
                    LightmapScale(mr, s);
                    GameObjectUtility.SetStaticEditorFlags(go, all);
                }
            }

            // ---------------------------------------------------------------- outside colliders (street apron + arena bounds)
            var colOut = new GameObject("COL_Outside").transform;
            void Box(string name, Vector3 min, Vector3 max)
            {
                var bc = new GameObject(name).AddComponent<BoxCollider>();
                bc.transform.SetParent(colOut, false);
                bc.center = (min + max) * 0.5f; bc.size = max - min;
            }
            Box("Pavement_S", new Vector3(-45, -1, -33.2f), new Vector3(45, 0, -30f));
            Box("Road", new Vector3(-45, -1.15f, -46f), new Vector3(45, -0.15f, -33.2f));
            Box("Pavement_Far", new Vector3(-45, -1, -50f), new Vector3(45, 0, -46f));
            Box("Bound_S", new Vector3(-45, -1, -51f), new Vector3(45, 5, -50f));
            Box("Bound_W", new Vector3(-46, -1, -51f), new Vector3(-45, 5, -29f));
            Box("Bound_E", new Vector3(45, -1, -51f), new Vector3(46, 5, -29f));
            Box("Bound_NW", new Vector3(-45, -1, -30.2f), new Vector3(-20f, 5, -29.6f));
            Box("Bound_NE", new Vector3(20f, -1, -30.2f), new Vector3(45, 5, -29.6f));

            // ---------------------------------------------------------------- markers (exact spec names)
            foreach (var m in L.markers)
            {
                var t = Group(groups, m.path);
                var f = V(m.fwd); if (f.sqrMagnitude < 1e-6f) f = Vector3.forward;
                var up = Mathf.Abs(Vector3.Dot(f.normalized, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
                t.SetPositionAndRotation(V(m.pos), Quaternion.LookRotation(f, up));
            }
            // control panel slots (texture slot centres; the fuse views snap here)
            if (groups.TryGetValue("Exit/CTRL_Shutter", out var panel))
                for (int i = 0; i < 4; i++)
                {
                    var s = new GameObject("Slot_" + i).transform; s.SetParent(panel, false);
                    s.localPosition = new Vector3(-0.3f + (41f + 58f * i) / 256f * 0.6f, 0.105f, -0.125f);
                }
            // the moving shutter: mesh under Exit/Shutter, rolls into the lintel
            if (groups.TryGetValue("Exit/Shutter", out var shRoot) && byName.TryGetValue("Shutter", out var shMesh))
            {
                var w = shMesh.rotation;
                shMesh.SetParent(shRoot, false);
                shMesh.localPosition = Vector3.zero; shMesh.localRotation = Quaternion.Inverse(shRoot.rotation) * w;
                shMesh.name = "Curtain";
                float h = L.shutter.size[1], wdt = L.shutter.size[0];
                var bc = shRoot.gameObject.AddComponent<BoxCollider>();
                bc.center = new Vector3(0, h * 0.5f, 0); bc.size = new Vector3(wdt, h, 0.2f);
                var roll = shRoot.gameObject.AddComponent<ShutterRoll>(); roll.curtain = shMesh; roll.height = h;
                var mod = shRoot.gameObject.AddComponent<NavMeshModifier>(); mod.overrideArea = true; mod.area = 1;
            }
            else Debug.LogError($"{Tag} Exit/Shutter marker or Shutter mesh missing");

            // ---------------------------------------------------------------- cars
            var carsPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CarsFbx);
            var carsRoot = Group(groups, "Cars");
            int nAlarm = 0; long carTris0 = 0;
            foreach (var c in L.cars)
            {
                var root = new GameObject(c.name).transform;
                root.SetParent(carsRoot, false);
                root.SetPositionAndRotation(V(c.pos), Quaternion.Euler(0, c.yaw, 0));
                var lod0 = CloneMesh(carsPrefab, c.mesh + "_LOD0", root, "LOD0");
                var lod1 = CloneMesh(carsPrefab, c.mesh + "_LOD1", root, "LOD1");
                if (lod0 == null) { Debug.LogError($"{Tag} {c.mesh}_LOD0 not in {CarsFbx}"); continue; }
                carTris0 += c.tris != null && c.tris.Length > 0 ? c.tris[0] : 0;
                foreach (var r in new[] { lod0, lod1 })
                {
                    if (r == null) continue;
                    var mr = r.GetComponent<MeshRenderer>();
                    mr.receiveGI = ReceiveGI.LightProbes; mr.shadowCastingMode = r == lod0 ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    mr.lightProbeUsage = LightProbeUsage.BlendProbes; mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                    GameObjectUtility.SetStaticEditorFlags(r.gameObject, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic |
                        StaticEditorFlags.ReflectionProbeStatic | (r == lod0 ? StaticEditorFlags.ContributeGI : 0));
                }
                if (lod1 != null)
                {
                    var lg = root.gameObject.AddComponent<LODGroup>();
                    lg.SetLODs(new[] { new LOD(0.2f, new Renderer[] { lod0.GetComponent<Renderer>() }), new LOD(0.015f, new Renderer[] { lod1.GetComponent<Renderer>() }) });
                    lg.RecalculateBounds();
                }
                if (c.boxes != null)
                    foreach (var b in c.boxes)
                    {
                        var bc = root.gameObject.AddComponent<BoxCollider>();
                        bc.center = V(b.center); bc.size = V(b.size);
                    }
                var mod = root.gameObject.AddComponent<NavMeshModifier>(); mod.overrideArea = true; mod.area = 1; mod.applyToChildren = true;
                if (c.alarm != null && c.alarm.Length >= 3)
                {
                    nAlarm++;
                    var a = new GameObject("Alarm").transform; a.SetParent(root, false); a.localPosition = V(c.alarm);
                    var hz = CloneMesh(carsPrefab, c.mesh + "_Hazard", root, "Hazard");
                    var lamps = root.gameObject.AddComponent<CarAlarmLamps>();
                    if (hz != null)
                    {
                        NoGI(hz.GetComponent<MeshRenderer>());
                        GameObjectUtility.SetStaticEditorFlags(hz.gameObject, 0);
                        hz.gameObject.SetActive(false);
                        lamps.hazard = hz.gameObject;
                    }
                }
            }

            // ---------------------------------------------------------------- lights
            var lightRoot = new GameObject("Lights").transform;
            int nBaked = 0, nFlicker = 0;
            for (int i = 0; i < L.lights.Length; i++)
            {
                var d = L.lights[i];
                var go = new GameObject(d.name ?? $"L_{i:000}");
                go.transform.SetParent(lightRoot, false);
                go.transform.position = V(d.pos);
                var l = go.AddComponent<Light>();
                l.type = d.kind == "spot" ? LightType.Spot : LightType.Point;
                float gain = LightGain(d.name);
                l.color = Col(d.color); l.intensity = d.intensity * gain; l.range = d.range * RangeGain(d.name);
                // cool-white tubes (Blender's (0.8, 1, 0.9) read too green after the cold grade)
                if (l.color.g > 0.95f && l.color.r < 0.85f && l.color.b < 0.95f && (d.name ?? "").StartsWith("f")) l.color = TubeColor;
                // low-pressure sodium on 1F / ramps: (1, .58, .22) bakes a muddy brown on grey concrete; keep it amber, less saturated
                else if (l.color.r > 0.95f && l.color.g < 0.62f && l.color.g > 0.5f && l.color.b < 0.3f) l.color = SodiumColor;
                // the car park's own street side has newer white LED heads (cool facade, sodium only across the road)
                if ((d.name ?? "").StartsWith("street") && go.transform.position.z > -40f) l.color = StreetLedColor;
                if (d.kind == "spot") { l.spotAngle = 110f; l.innerSpotAngle = 50f; go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward); }
                if (d.mode == "flicker")
                {
                    l.lightmapBakeType = LightmapBakeType.Realtime; l.shadows = LightShadows.None;
                    l.renderMode = LightRenderMode.ForcePixel;
                    var fl = go.AddComponent<LampFlicker>();
                    fl.lamp = l; fl.intensity = l.intensity; fl.seed = i; fl.mostlyOff = (i % 3) == 1;
                    if (!string.IsNullOrEmpty(d.mesh) && byName.TryGetValue(d.mesh, out var tube)) fl.tube = tube.GetComponent<Renderer>();
                    nFlicker++;
                }
                else
                {
                    l.lightmapBakeType = LightmapBakeType.Baked;
                    bool small = d.intensity < 0.6f || d.range < 3f;
                    l.shadows = small ? LightShadows.None : LightShadows.Soft;
                    l.shadowRadius = 0.12f;
                    nBaked++;
                }
            }
            var moon = new GameObject("Moon").AddComponent<Light>();
            moon.transform.SetParent(lightRoot, false);
            moon.type = LightType.Directional; moon.color = new Color(0.55f, 0.62f, 0.85f); moon.intensity = 0.035f;
            moon.transform.rotation = Quaternion.Euler(55, 30, 0); moon.lightmapBakeType = LightmapBakeType.Baked; moon.shadows = LightShadows.Soft;

            // ---------------------------------------------------------------- environment, probes, post
            BuildEnvironment();
            var probeRoot = new GameObject("ReflectionProbes").transform;
            for (int i = 0; i < L.reflectionProbes.Length; i++)
            {
                var rp = L.reflectionProbes[i];
                var p = new GameObject("RP_" + i).AddComponent<ReflectionProbe>();
                p.transform.SetParent(probeRoot, false);
                p.transform.position = V(rp.pos);
                p.mode = ReflectionProbeMode.Baked; p.boxProjection = true;
                p.center = V(rp.center); p.size = V(rp.size);
                p.resolution = 128; p.hdr = true; p.blendDistance = 1.0f; p.importance = 1;
                p.nearClipPlane = 0.1f; p.farClipPlane = 80f;
            }
            {   // outside: the street / city
                var p = new GameObject("RP_Street").AddComponent<ReflectionProbe>();
                p.transform.SetParent(probeRoot, false);
                p.transform.position = new Vector3(-6f, 2.0f, -38f);
                p.mode = ReflectionProbeMode.Baked; p.boxProjection = true;
                p.size = new Vector3(90f, 16f, 18f); p.center = new Vector3(0, 5f, 0);
                p.resolution = 128; p.hdr = true; p.blendDistance = 1.5f; p.importance = 0;
            }
            var lpg = new GameObject("LightProbes").AddComponent<LightProbeGroup>();
            var lp = new Vector3[L.lightProbesFlat.Length / 3];
            for (int i = 0; i < lp.Length; i++) lp[i] = new Vector3(L.lightProbesFlat[i * 3], L.lightProbesFlat[i * 3 + 1], L.lightProbesFlat[i * 3 + 2]);
            lpg.probePositions = lp;

            BuildPost();

            // ---------------------------------------------------------------- wet reflections, rain, drips
            var wetRefl = BuildWetReflections(L);
            BuildRain(L, lightCones, wetRefl);

            // ---------------------------------------------------------------- screenshot camera, perf HUD
            var camGo = new GameObject("ScreenshotCamera") { tag = "EditorOnly" };
            camGo.transform.position = V(L.markers.First(m => m.path == "PlayerSpawns/SP_0").pos) + Vector3.up * 1.62f;
            var cam = camGo.AddComponent<Camera>(); cam.fieldOfView = 62f; cam.nearClipPlane = 0.08f; cam.farClipPlane = 220f;
            cam.allowHDR = true;
            var acd = cam.GetUniversalAdditionalCameraData(); acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            cam.enabled = false;
            var perf = Type.GetType("HollowHours.PerfHUD, Assembly-CSharp");
            if (perf != null) new GameObject("PerfHUD").AddComponent(perf);

            // ---------------------------------------------------------------- lighting settings
            AssetDatabase.DeleteAsset(LightingPath);
            var ls = new LightingSettings
            {
                bakedGI = true, realtimeGI = false,
                lightmapper = LightingSettings.Lightmapper.ProgressiveCPU,
                lightmapResolution = 8f, lightmapPadding = 4, lightmapMaxSize = 2048,
                directionalityMode = LightmapsMode.CombinedDirectional,
                ao = true, aoMaxDistance = 1.0f, aoExponentDirect = 0f, aoExponentIndirect = 1.2f,
                directSampleCount = 32, indirectSampleCount = 128, environmentSampleCount = 64,
                maxBounces = 2, filteringMode = LightingSettings.FilterMode.Auto,
                indirectScale = 1.6f,
                lightmapCompression = LightmapCompression.NormalQuality,
                mixedBakeMode = MixedLightingMode.IndirectOnly,
            };
            AssetDatabase.CreateAsset(ls, LightingPath);
            Lightmapping.lightingSettings = ls;

            // ---------------------------------------------------------------- navmesh (agent: humanoid r 0.35 h 1.85; cars + pillars cut it)
            var surf = BuildNavMesh();

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            if (!EditorBuildSettings.scenes.Any(s => s.path == ScenePath))
                EditorBuildSettings.scenes = EditorBuildSettings.scenes.Append(new EditorBuildSettingsScene(ScenePath, true)).ToArray();
            ValidateMarkers(groups);
            LogReachability();
            LogBudget(cp, carsRoot, nBaked, nFlicker, lp.Length, L.reflectionProbes.Length + 1);
            Debug.Log($"{Tag} scene built: cars={L.cars.Length} (alarm {nAlarm}, LOD0 tris {carTris0}, avg {carTris0 / Math.Max(1, L.cars.Length)}) lights baked={nBaked} flicker={nFlicker} " +
                      $"light probes={lp.Length} navmesh={(surf != null && surf.navMeshData != null)}");
        }

        static void BuildEnvironment()
        {
            var sky = AssetDatabase.LoadAssetAtPath<Material>(SharedMatDir + "/Sky_Night.mat");
            if (sky == null)
            {
                sky = GetOrCreateMat(MatDir + "/CP_SkyNight.mat", Shader.Find("Skybox/Procedural"));
                sky.SetFloat("_SunSize", 0f); sky.SetFloat("_AtmosphereThickness", 0.35f);
                sky.SetColor("_SkyTint", new Color(0.25f, 0.22f, 0.3f)); sky.SetColor("_GroundColor", new Color(0.02f, 0.02f, 0.025f));
                sky.SetFloat("_Exposure", 0.05f);
                EditorUtility.SetDirty(sky);
            }
            RenderSettings.skybox = sky;
            RenderSettings.sun = null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.075f, 0.076f, 0.09f);
            RenderSettings.ambientEquatorColor = new Color(0.05f, 0.047f, 0.046f);
            RenderSettings.ambientGroundColor = new Color(0.014f, 0.013f, 0.014f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.022f;
            RenderSettings.fogColor = new Color(0.04f, 0.041f, 0.05f);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 1f;
        }

        static VolumeProfile NewProfile(string path)
        {
            AssetDatabase.DeleteAsset(path);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);
            return profile;
        }

        static void SaveProfile(VolumeProfile profile)
        {
            foreach (var comp in profile.components) AssetDatabase.AddObjectToAsset(comp, profile);
            EditorUtility.SetDirty(profile);
        }

        static void BuildPost()
        {
            // the game's grade (alley / train) with a touch more contrast for the concrete
            var vol = new GameObject("PostVolume").AddComponent<Volume>();
            vol.isGlobal = true;
            var profile = NewProfile(PostPath);
            var bloom = profile.Add<Bloom>(true); bloom.threshold.value = 0.85f; bloom.intensity.value = 1.1f; bloom.scatter.value = 0.72f; bloom.highQualityFiltering.value = false;
            var tone = profile.Add<Tonemapping>(true); tone.mode.value = TonemappingMode.ACES;
            var ca = profile.Add<ColorAdjustments>(true); ca.postExposure.value = 1.0f; ca.contrast.value = 12f; ca.saturation.value = 6f; ca.colorFilter.value = new Color(0.97f, 0.98f, 1.0f);
            var vig = profile.Add<Vignette>(true); vig.intensity.value = 0.32f; vig.smoothness.value = 0.45f;
            var grain = profile.Add<FilmGrain>(true); grain.type.value = FilmGrainLookup.Thin1; grain.intensity.value = 0.18f;
            var wb = profile.Add<WhiteBalance>(true); wb.temperature.value = -3f; wb.tint.value = 4f;
            var lgg = profile.Add<LiftGammaGain>(true); lgg.lift.value = new Vector4(0.98f, 1.0f, 1.04f, 0.012f);   // phone panels crush the last stops
            SaveProfile(profile);
            vol.sharedProfile = profile;

            // lights-out variant: faded in by CarParkLights
            var bo = new GameObject("BlackoutVolume").AddComponent<Volume>();
            bo.isGlobal = true; bo.priority = 10f; bo.weight = 0f;
            var bp = NewProfile(BlackoutPath);
            var bca = bp.Add<ColorAdjustments>(true); bca.postExposure.value = -2.3f; bca.saturation.value = -45f; bca.colorFilter.value = new Color(0.82f, 0.92f, 1.0f); bca.contrast.value = 18f;
            var bvig = bp.Add<Vignette>(true); bvig.intensity.value = 0.48f; bvig.smoothness.value = 0.5f;
            SaveProfile(bp);
            bo.sharedProfile = bp;
            bo.gameObject.AddComponent<CarParkLights>().blackoutVolume = bo;
        }

        /// One quad per bright lamp: HollowHours/WetReflection turns it into a streak toward the viewer. Strength follows the floor's
        /// wetness (edges, leaks) with a base for the sealed concrete; the street gets full strength.
        static GameObject BuildWetReflections(Layout L)
        {
            var verts = new List<Vector3>(); var uv0 = new List<Vector2>(); var uv1 = new List<Vector2>(); var cols = new List<Color>(); var idx = new List<int>();
            foreach (var d in L.lights)
            {
                if (d.intensity < 1.3f || d.mode == "flicker" || (d.name ?? "").StartsWith("ramp_")) continue;
                var p = V(d.pos);
                bool inside = Inside(L, p);
                float floorY = inside ? L.levels[LevelOf(L, p.y - 0.6f)] : (p.z < -33.2f && p.z > -46f ? -0.15f : 0f);
                float h = p.y - floorY;
                if (h < 1.0f || h > 9f) continue;
                var foot = new Vector3(p.x, floorY + 0.012f, p.z);
                if (inside) { foot.x = Mathf.Clamp(foot.x, L.footprint[0] + 0.6f, L.footprint[1] - 0.6f); foot.z = Mathf.Clamp(foot.z, L.footprint[2] + 0.6f, L.footprint[3] - 0.6f); }
                float wet = inside ? Wetness(L, foot) : 1f;
                if (wet < 0.3f) continue;   // dry, dusty middle of the deck: the reflection probes are enough
                float k = wet * 0.65f;   // a sheen, not a lamp on the floor
                k *= Mathf.Clamp(d.intensity / 2.4f, 0.4f, 1.3f);
                float hw = 0.07f + Mathf.Min(d.intensity, 3f) * 0.025f;
                var c = Col(d.color, k);
                int b = verts.Count;
                foreach (var cr in new[] { new Vector2(-1, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(-1, 1) })
                {
                    verts.Add(foot); uv0.Add(cr); uv1.Add(new Vector2(hw, h - 0.012f)); cols.Add(c);
                }
                idx.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }
            AssetDatabase.DeleteAsset(ReflMeshPath);
            if (verts.Count == 0) return null;
            var mesh = new Mesh { name = "CarPark_WetReflections" };
            mesh.SetVertices(verts); mesh.SetUVs(0, uv0); mesh.SetUVs(1, uv1); mesh.SetColors(cols); mesh.SetTriangles(idx, 0);
            mesh.bounds = new Bounds(new Vector3(0, 5f, -8f), new Vector3(110f, 14f, 110f));   // vertices move in the shader
            AssetDatabase.CreateAsset(mesh, ReflMeshPath);
            var go = new GameObject("WetReflections");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/CP_WetReflection.mat");
            NoGI(mr);
            GameObjectUtility.SetStaticEditorFlags(go, 0);
            Debug.Log($"{Tag} wet reflections: {verts.Count / 4} lamps");
            return go;
        }

        static void NoShadows(ParticleSystemRenderer r) { r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off; }

        static ParticleSystem Emitter(Transform parent, string name, Vector3 localPos, Vector3 boxScale, Material mat, float rate, int max, float life,
                                      float speedMin, float speedMax, Vector2 sizeX, Vector2 sizeY, float velScale, float lenScale)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.Euler(90f, 0, 0);   // local +Z (emission) = down, local +Y = inward
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true; main.playOnAwake = true; main.startLifetime = life;
            main.startSpeed = new ParticleSystem.MinMaxCurve(speedMin, speedMax);
            main.startSize3D = true;
            main.startSizeX = new ParticleSystem.MinMaxCurve(sizeX.x, sizeX.y);
            main.startSizeY = new ParticleSystem.MinMaxCurve(sizeY.x, sizeY.y);
            main.startSizeZ = 1f;
            main.maxParticles = max; main.simulationSpace = ParticleSystemSimulationSpace.World;
            var em = ps.emission; em.rateOverTime = rate;
            var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = boxScale;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch; r.velocityScale = velScale; r.lengthScale = lenScale;
            r.sharedMaterial = mat; NoShadows(r);
            return ps;
        }

        static void Kill(ParticleSystem ps, Transform plane)
        {
            var col = ps.collision; col.enabled = true; col.type = ParticleSystemCollisionType.Planes; col.lifetimeLoss = 1f; col.bounce = 0f;
            col.AddPlane(plane);
        }

        static void BuildRain(Layout L, GameObject lightCones, GameObject wetRefl)
        {
            var rainMat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/CP_FX_Rain.mat");
            var sprayMat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/CP_FX_Spray.mat");
            var splashMat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/CP_FX_Splash.mat");
            var dripMat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/CP_FX_Drip.mat");
            var root = new GameObject("RainFX");
            var street = new GameObject("StreetPlane").transform; street.SetParent(root.transform, false); street.position = new Vector3(0, -0.15f, 0);
            var fade = new Gradient();
            fade.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
            var scaled = new List<ParticleSystem>();

            // ---- edge slots (EdgeRain moves them to the open edges nearest the camera)
            var er = root.AddComponent<EdgeRain>();
            er.edgeA = L.rainEdges.Select(e => V(e.a)).ToArray();
            er.edgeB = L.rainEdges.Select(e => V(e.b)).ToArray();
            er.inward = L.rainEdges.Select(e => V(e.inward)).ToArray();
            er.levels = L.levels.ToArray();
            er.slots = new Transform[2];
            float zt = L.levels.Length > 1 ? L.levels[1] - L.levels[0] - L.slab : 2.75f;
            for (int k = 0; k < er.slots.Length; k++)
            {
                var slot = new GameObject("EdgeSlot_" + k).transform; slot.SetParent(root.transform, false);
                er.slots[k] = slot;
                // curtain: outside the parapet, falls to the street (so it reads when you look over the edge)
                var curtain = Emitter(slot, "Curtain", new Vector3(0, zt + 0.9f, -3.6f), new Vector3(26f, 6f, 0.1f), rainMat, 1300f, 1500, 1.0f,
                                      14f, 18f, new Vector2(0.012f, 0.02f), new Vector2(0.5f, 0.8f), 0.035f, 1.2f);
                var v = curtain.velocityOverLifetime; v.enabled = true; v.space = ParticleSystemSimulationSpace.Local;
                v.x = new ParticleSystem.MinMaxCurve(-0.4f, 0.4f); v.y = new ParticleSystem.MinMaxCurve(0.3f, 0.9f); v.z = new ParticleSystem.MinMaxCurve(0f, 0f);
                Kill(curtain, street);
                // wind-blown spray: from the slab edge onto the first metre or two of the deck
                var spray = Emitter(slot, "Spray", new Vector3(0, zt - 0.1f, -0.35f), new Vector3(26f, 0.6f, 0.1f), sprayMat, 280f, 300, 0.5f,
                                    8f, 11f, new Vector2(0.01f, 0.016f), new Vector2(0.25f, 0.4f), 0.04f, 1.0f);
                var v2 = spray.velocityOverLifetime; v2.enabled = true; v2.space = ParticleSystemSimulationSpace.Local;
                v2.x = new ParticleSystem.MinMaxCurve(-0.3f, 0.3f); v2.y = new ParticleSystem.MinMaxCurve(1.8f, 4.5f); v2.z = new ParticleSystem.MinMaxCurve(0f, 0f);
                var floor = new GameObject("Floor").transform; floor.SetParent(slot, false); floor.localPosition = new Vector3(0, 0.02f, 0);
                Kill(spray, floor);
                // drips falling off the slab edge outside the parapet
                var drips = Emitter(slot, "EdgeDrips", new Vector3(0, zt - 0.02f, -0.08f), new Vector3(26f, 0.02f, 0.01f), dripMat, 70f, 160, 1.4f,
                                    0f, 0.2f, new Vector2(0.012f, 0.018f), new Vector2(1f, 1f), 0.05f, 2f);
                var dm = drips.main; dm.gravityModifier = 1f; dm.startSize3D = false; dm.startSize = new ParticleSystem.MinMaxCurve(0.012f, 0.02f);
                Kill(drips, street);
                // splashes on the wet strip inside the parapet
                var spl = Emitter(slot, "Splash", new Vector3(0, 0.03f, 1.45f), new Vector3(26f, 2.5f, 0.01f), splashMat, 220f, 160, 0.28f,
                                  0f, 0f, Vector2.one, Vector2.one, 0f, 1f);
                var sm = spl.main; sm.startSize3D = false; sm.startSize = new ParticleSystem.MinMaxCurve(0.04f, 0.09f);
                var sz = spl.sizeOverLifetime; sz.enabled = true; sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, 0.3f, 1, 1.6f));
                var ca = spl.colorOverLifetime; ca.enabled = true; ca.color = fade;
                spl.GetComponent<ParticleSystemRenderer>().renderMode = ParticleSystemRenderMode.HorizontalBillboard;
                scaled.AddRange(new[] { curtain, spray, drips, spl });
            }

            // ---- ceiling leaks: world-fixed drips + splash
            if (L.leaks != null && L.leaks.Length > 0)
            {
                var pts = L.leaks.Select(l => V(l.pos) + Vector3.down * 0.02f).ToList();
                AssetDatabase.DeleteAsset(LeakMeshPath);
                var mesh = new Mesh { name = "CarPark_Leaks" };
                mesh.SetVertices(pts); mesh.SetIndices(Enumerable.Range(0, pts.Count).ToArray(), MeshTopology.Points, 0); mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, LeakMeshPath);
                var dg = new GameObject("Leaks"); dg.transform.SetParent(root.transform, false);
                var ps = dg.AddComponent<ParticleSystem>();
                var m3 = ps.main; m3.startLifetime = 1.2f; m3.startSpeed = 0f; m3.gravityModifier = 1f;
                m3.startSize = new ParticleSystem.MinMaxCurve(0.014f, 0.022f); m3.maxParticles = 120; m3.simulationSpace = ParticleSystemSimulationSpace.World;
                var e3 = ps.emission; e3.rateOverTime = Mathf.Min(40f, pts.Count * 2.2f);
                var s3 = ps.shape; s3.shapeType = ParticleSystemShapeType.Mesh; s3.meshShapeType = ParticleSystemMeshShapeType.Vertex; s3.mesh = mesh;
                var c3 = ps.collision; c3.enabled = true; c3.type = ParticleSystemCollisionType.World; c3.quality = ParticleSystemCollisionQuality.Low;
                c3.lifetimeLoss = 1f; c3.bounce = 0f; c3.collidesWith = ~0;
                var r3 = dg.GetComponent<ParticleSystemRenderer>(); r3.renderMode = ParticleSystemRenderMode.Stretch; r3.velocityScale = 0.05f; r3.lengthScale = 2f;
                r3.sharedMaterial = dripMat; NoShadows(r3);
                var dsg = new GameObject("LeakSplash"); dsg.transform.SetParent(dg.transform, false);
                var ps4 = dsg.AddComponent<ParticleSystem>();
                var m4 = ps4.main; m4.startLifetime = 0.25f; m4.startSpeed = 0f; m4.startSize = new ParticleSystem.MinMaxCurve(0.06f, 0.12f);
                m4.maxParticles = 60; m4.simulationSpace = ParticleSystemSimulationSpace.World; m4.playOnAwake = false;
                var e4 = ps4.emission; e4.rateOverTime = 0f; e4.SetBursts(new[] { new ParticleSystem.Burst(0f, 1) });
                var s4 = ps4.shape; s4.enabled = false;
                var sz4 = ps4.sizeOverLifetime; sz4.enabled = true; sz4.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, 0.3f, 1, 1.5f));
                var ca4 = ps4.colorOverLifetime; ca4.enabled = true; ca4.color = fade;
                var r4 = dsg.GetComponent<ParticleSystemRenderer>(); r4.renderMode = ParticleSystemRenderMode.HorizontalBillboard; r4.sharedMaterial = splashMat; NoShadows(r4);
                var subs = ps.subEmitters; subs.enabled = true;
                subs.AddSubEmitter(ps4, ParticleSystemSubEmitterType.Collision, ParticleSystemSubEmitterProperties.InheritNothing);
                scaled.Add(ps);
            }

            // ---- quality scaling (visuals' AtmosphereQuality): rates scale, light cones + wet streaks off on Low
            var aqType = Type.GetType("HollowHours.Rendering.AtmosphereQuality, Assembly-CSharp");
            if (aqType != null)
            {
                var aq = root.AddComponent(aqType);
                var so = new SerializedObject(aq);
                var sp = so.FindProperty("scaled"); sp.arraySize = scaled.Count;
                for (int i = 0; i < scaled.Count; i++) sp.GetArrayElementAtIndex(i).objectReferenceValue = scaled[i];
                var hl = new List<GameObject>(); if (lightCones) hl.Add(lightCones); if (wetRefl) hl.Add(wetRefl);
                var hp = so.FindProperty("hiddenOnLow"); hp.arraySize = hl.Count;
                for (int i = 0; i < hl.Count; i++) hp.GetArrayElementAtIndex(i).objectReferenceValue = hl[i];
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        // =================================================================== navmesh
        /// Project agent type 0 (Humanoid) = spec radius 0.35 / height 1.85 (idempotent; carpark-logic's greybox uses the same).
        static void SetAgentSettings()
        {
            var obj = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/NavMeshAreas.asset").FirstOrDefault();
            if (obj == null) { Debug.LogWarning($"{Tag} NavMeshAreas.asset not found"); return; }
            var so = new SerializedObject(obj);
            var arr = so.FindProperty("m_Settings");
            bool changed = false;
            for (int i = 0; arr != null && i < arr.arraySize; i++)
            {
                var e = arr.GetArrayElementAtIndex(i);
                if (e.FindPropertyRelative("agentTypeID").intValue != 0) continue;
                var r = e.FindPropertyRelative("agentRadius"); var h = e.FindPropertyRelative("agentHeight");
                if (Mathf.Abs(r.floatValue - 0.35f) > 1e-4f) { r.floatValue = 0.35f; changed = true; }
                if (Mathf.Abs(h.floatValue - 1.85f) > 1e-4f) { h.floatValue = 1.85f; changed = true; }
            }
            if (changed) { so.ApplyModifiedPropertiesWithoutUndo(); AssetDatabase.SaveAssets(); Debug.Log($"{Tag} NavMesh agent 0 set to r 0.35 h 1.85"); }
        }

        static NavMeshSurface BuildNavMesh()
        {
            var old = GameObject.Find("NavMesh");
            if (old != null) UnityEngine.Object.DestroyImmediate(old);
            var go = new GameObject("NavMesh");
            // roof slab, stair-tower caps and the lift-core top are not part of the arena (stair A's roof-door landing at y 12 stays)
            void NotWalkable(string n, Vector3 min, Vector3 max)
            {
                var v = new GameObject(n).AddComponent<NavMeshModifierVolume>();
                v.transform.SetParent(go.transform, false);
                v.center = (min + max) * 0.5f; v.size = max - min; v.area = 1;
            }
            NotWalkable("NW_Roof", new Vector3(-21f, 11.6f, -31f), new Vector3(21f, 15f, 30.1f));
            NotWalkable("NW_CapA", new Vector3(-16f, 12.45f, 29.9f), new Vector3(-9.4f, 15f, 33.6f));
            NotWalkable("NW_CapB", new Vector3(19.9f, 12.45f, -25f), new Vector3(23.6f, 15f, -15.8f));
            NotWalkable("NW_BoundTops", new Vector3(-47f, 4.4f, -52f), new Vector3(47f, 6f, -29.5f));   // COL_Outside wall tops
            var surf = go.AddComponent<NavMeshSurface>();
            surf.agentTypeID = 0;
            surf.collectObjects = CollectObjects.All;
            surf.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            surf.layerMask = ~0;
            surf.defaultArea = 0;
            surf.overrideVoxelSize = true; surf.voxelSize = 0.1f;
            surf.minRegionArea = 1.5f;
            Physics.SyncTransforms();
            var t0 = DateTime.Now;
            surf.BuildNavMesh();
            AssetDatabase.DeleteAsset(NavPath);
            if (surf.navMeshData == null) { Debug.LogError($"{Tag} NavMesh build failed"); return surf; }
            AssetDatabase.CreateAsset(surf.navMeshData, NavPath);
            var tri = NavMesh.CalculateTriangulation();
            float area = 0f;
            for (int i = 0; i + 2 < tri.indices.Length; i += 3)
                area += Vector3.Cross(tri.vertices[tri.indices[i + 1]] - tri.vertices[tri.indices[i]], tri.vertices[tri.indices[i + 2]] - tri.vertices[tri.indices[i]]).magnitude * 0.5f;
            int high = tri.vertices.Count(v => v.y > 11.6f && !(v.z > 30f && v.x < -9f));
            Debug.Log($"{Tag} navmesh baked in {(DateTime.Now - t0).TotalSeconds:F1} s: {tri.indices.Length / 3} tris, {area:F0} m² walkable, " +
                      $"verts above 11.6 m outside stair A = {high} -> {NavPath}");
            return surf;
        }

        /// Path from SP_0 to every marker (what carpark-logic checks), plus probes along R0 and both stairwells 1F -> 2F.
        static void LogReachability()
        {
            var sp = GameObject.Find("PlayerSpawns/SP_0");
            if (sp == null) { Debug.LogError($"{Tag} reachability: SP_0 missing"); return; }
            if (!NavMesh.SamplePosition(sp.transform.position, out var from, 2f, NavMesh.AllAreas)) { Debug.LogError($"{Tag} reachability: SP_0 off the NavMesh"); return; }
            var path = new NavMeshPath();
            int ok = 0, bad = 0, off = 0; var fails = new List<string>();
            string[] roots = { "PlayerSpawns", "Hunter", "Patrol", "Fuses", "Exit", "Stairs", "Hide", "Cars" };
            foreach (var r in roots)
            {
                var root = GameObject.Find(r);
                if (root == null) continue;
                foreach (Transform t in root.transform)
                {
                    var p = r == "Cars" ? (t.Find("Alarm") != null ? t.Find("Alarm").position : t.position) : t.position;
                    if (r == "Cars" && t.Find("Alarm") == null) continue;
                    if (!NavMesh.SamplePosition(p, out var to, r == "Cars" ? 2.8f : 1.6f, NavMesh.AllAreas)) { off++; fails.Add($"{r}/{t.name} no mesh near {p}"); continue; }
                    NavMesh.CalculatePath(from.position, to.position, NavMesh.AllAreas, path);
                    if (path.status == NavMeshPathStatus.PathComplete) ok++;
                    else { bad++; fails.Add($"{r}/{t.name} {path.status} end {(path.corners.Length > 0 ? path.corners[path.corners.Length - 1] : Vector3.zero)}"); }
                }
            }
            Debug.Log($"{Tag} NavMesh reachability from SP_0: {ok} ok, {bad} partial/invalid, {off} off-mesh" + (fails.Count > 0 ? " | " + string.Join(" | ", fails.Take(40)) : ""));
            // 1F <-> 2F links
            (string, Vector3, Vector3)[] links =
            {
                ("R0", new Vector3(-2.1f, 0f, -13f), new Vector3(-2.1f, 3f, 13f)),
                ("stairA", new Vector3(-10.8f, 0f, 28.5f), new Vector3(-10.8f, 3f, 28.5f)),
                ("stairB", new Vector3(18.8f, 0f, -19.8f), new Vector3(18.8f, 3f, -19.8f)),
            };
            foreach (var (n, a, b) in links)
            {
                bool sa = NavMesh.SamplePosition(a, out var ha, 1.5f, NavMesh.AllAreas), sb = NavMesh.SamplePosition(b, out var hb, 1.5f, NavMesh.AllAreas);
                string st = "no mesh";
                if (sa && sb) { NavMesh.CalculatePath(ha.position, hb.position, NavMesh.AllAreas, path); st = $"{path.status} end {(path.corners.Length > 0 ? path.corners[path.corners.Length - 1] : Vector3.zero)}"; }
                Debug.Log($"{Tag} link {n} 1F->2F: {st}");
            }
        }

        /// NavMesh only (re-bake + reachability) on the saved scene: a quick check after collision changes.
        public static void NavCheck()
        {
            AssetDatabase.Refresh();   // a re-exported CarPark.fbx updates COL_Structure's mesh in place (lightmaps stay valid)
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            SetAgentSettings();
            BuildNavMesh();
            LogReachability();
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        // =================================================================== checks / budget
        static void ValidateMarkers(Dictionary<string, Transform> g)
        {
            var miss = new List<string>();
            void Need(string p) { if (!g.ContainsKey(p)) miss.Add(p); }
            for (int i = 0; i < 6; i++) Need($"PlayerSpawns/SP_{i}");
            for (int i = 0; i < 4; i++) Need($"Hunter/HS_{i}");
            for (int i = 0; i < 16; i++) Need($"Fuses/FZ_{i:00}");
            Need("Exit/CTRL_Shutter"); Need("Exit/Shutter");
            for (int l = 0; l < 4; l++) { Need($"Stairs/ST_A_{l}"); Need($"Stairs/ST_B_{l}"); }
            for (int l = 0; l < 4; l++)
            {
                int n = g.Keys.Count(k => k.StartsWith($"Patrol/PT_{l}_"));
                if (n < 8 || n > 12) miss.Add($"Patrol level {l}: {n} points (8-12)");
            }
            int hides = g.Keys.Count(k => k.StartsWith("Hide/HD_"));
            Debug.Log($"{Tag} markers: " + (miss.Count == 0 ? $"all spec markers present (hides {hides})" : "MISSING " + string.Join(", ", miss)));
        }

        static void LogBudget(GameObject cp, Transform cars, int baked, int flicker, int probes, int refl)
        {
            var mats = new HashSet<Material>(); var texs = new HashSet<Texture>();
            long Tris(IEnumerable<MeshRenderer> rs, out int subs, out int n)
            {
                long t = 0; subs = 0; n = 0;
                foreach (var r in rs)
                {
                    var mf = r.GetComponent<MeshFilter>(); var m = mf ? mf.sharedMesh : null; if (m == null) continue;
                    n++;
                    for (int i = 0; i < m.subMeshCount; i++) t += m.GetIndexCount(i) / 3;
                    subs += m.subMeshCount;
                    foreach (var mat in r.sharedMaterials) if (mat) { mats.Add(mat); foreach (var id in mat.GetTexturePropertyNameIDs()) { var tx = mat.GetTexture(id); if (tx) texs.Add(tx); } }
                }
                return t;
            }
            long ts = Tris(cp.GetComponentsInChildren<MeshRenderer>(true), out int ss, out int ns);
            long tc0 = Tris(cars.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "LOD0"), out int sc, out int nc);
            long texBytes = 0;
            foreach (var t in texs) texBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(t);
            Debug.Log($"{Tag} budget: structure renderers={ns} submeshes={ss} tris={ts}; cars LOD0 renderers={nc} submeshes={sc} tris={tc0}; " +
                      $"materials={mats.Count} textures={texs.Count} (~{texBytes / 1048576f:F0} MB editor-side); lights baked={baked} realtime flicker={flicker}; " +
                      $"light probes={probes} reflection probes={refl}");
        }

        // =================================================================== bake
        [MenuItem("Hollow Hours/Car Park/Bake")]
        public static void Bake()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var ls = Lightmapping.lightingSettings;
            if (Environment.GetEnvironmentVariable("HH_LIGHTMAPPER") == "gpu") ls.lightmapper = LightingSettings.Lightmapper.ProgressiveGPU;
            string q = (Environment.GetEnvironmentVariable("HH_BAKE_QUALITY") ?? "full").ToLowerInvariant();
            // draft: has to fit one < 10 min batch run (editor start + bake + save); occlusion is a separate step then
            if (q == "draft") { ls.lightmapResolution = 1.6f; ls.indirectSampleCount = 16; ls.directSampleCount = 6; ls.environmentSampleCount = 8; ls.maxBounces = 1; }
            else { ls.lightmapResolution = 8f; ls.indirectSampleCount = 128; ls.directSampleCount = 32; ls.environmentSampleCount = 64; ls.maxBounces = 2; }
            var t0 = DateTime.Now;
            bool ok = Lightmapping.Bake();
            Debug.Log($"{Tag} bake ({q}) ok={ok} lightmapper={ls.lightmapper} took {(DateTime.Now - t0).TotalMinutes:F1} min, maps={LightmapSettings.lightmaps.Length}");
            long px = 0;
            foreach (var lm in LightmapSettings.lightmaps) if (lm.lightmapColor) px += (long)lm.lightmapColor.width * lm.lightmapColor.height;
            Debug.Log($"{Tag} lightmap texels={px}");
            if (q != "draft" || Environment.GetEnvironmentVariable("HH_OCCLUSION") == "1") Occlusion(false);
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        /// Occlusion culling only (the decks hide each other and the city).
        public static void Occlusion() => Occlusion(true);
        static void Occlusion(bool save)
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var t1 = DateTime.Now;
            StaticOcclusionCulling.smallestOccluder = 2f; StaticOcclusionCulling.smallestHole = 0.25f; StaticOcclusionCulling.backfaceThreshold = 100f;
            bool oc = StaticOcclusionCulling.Compute();
            Debug.Log($"{Tag} occlusion culling ok={oc} took {(DateTime.Now - t1).TotalSeconds:F0} s");
            if (save) EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        // =================================================================== screenshots
        static readonly (string name, Vector3 pos, Vector3 look)[] Shots =
        {
            ("spawn_3F", new Vector3(-11.3f, 7.62f, 27.0f), new Vector3(-2.0f, 7.0f, 10.5f)),
            ("deck_2F", new Vector3(-12.3f, 4.62f, -22.0f), new Vector3(-12.0f, 4.2f, 10.0f)),
            ("ramp", new Vector3(-0.9f, 1.65f, -14.2f), new Vector3(-2.1f, 2.4f, 5.0f)),
            ("stairA", new Vector3(-10.8f, 7.62f, 27.2f), new Vector3(-12.5f, 8.6f, 32.4f)),
            ("entrance", new Vector3(-12.0f, 1.65f, -19.0f), new Vector3(-9.8f, 1.2f, -30.0f)),
            ("edge_city", new Vector3(-17.0f, 10.62f, -26.0f), new Vector3(-34.0f, 7.0f, -48.0f)),
            ("deck_4F", new Vector3(14.0f, 10.62f, 24.0f), new Vector3(9.0f, 10.0f, -10.0f)),
            ("ground", new Vector3(12.0f, 1.65f, -12.0f), new Vector3(15.0f, 1.3f, 18.0f)),
            ("outside", new Vector3(-6.0f, 1.7f, -43.0f), new Vector3(-10.0f, 5.0f, -28.0f)),
        };

        [MenuItem("Hollow Hours/Car Park/Screenshots")]
        public static void Screenshots()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var camGo = GameObject.Find("ScreenshotCamera");
            if (camGo == null) { Debug.LogError($"{Tag} ScreenshotCamera not found"); return; }
            var cam = camGo.GetComponent<Camera>();
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "carpark"));
            Directory.CreateDirectory(outDir);
            string tag = Environment.GetEnvironmentVariable("HH_SHOT_TAG") ?? "u";
            string only = Environment.GetEnvironmentVariable("HH_SHOTS");
            Shader.SetGlobalFloat("_HH_Dryness", 0f); Shader.SetGlobalFloat("_HH_LowDetail", 0f);
            var rain = UnityEngine.Object.FindAnyObjectByType<EdgeRain>();
            var oldPos = camGo.transform.position; var oldRot = camGo.transform.rotation;
            cam.enabled = true;
            foreach (var s in Shots)
            {
                if (!string.IsNullOrEmpty(only) && !only.Split(',').Contains(s.name)) continue;
                camGo.transform.SetPositionAndRotation(s.pos, Quaternion.LookRotation(s.look - s.pos, Vector3.up));
                if (rain != null) rain.Place(s.pos);
                foreach (var ps in UnityEngine.Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
                    if (ps.transform.parent == null || ps.transform.parent.GetComponent<ParticleSystem>() == null) ps.Simulate(1.5f, true, true);
                int w = 1600, h = 900;
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                cam.targetTexture = rt;
                cam.Render(); cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
                File.WriteAllBytes(Path.Combine(outDir, $"{tag}_{s.name}.png"), tex.EncodeToPNG());
                cam.targetTexture = null; RenderTexture.active = null;
                UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(tex);
                LogView(cam, s.name);
            }
            cam.enabled = false;
            camGo.transform.SetPositionAndRotation(oldPos, oldRot);
            Debug.Log($"{Tag} screenshots -> {outDir}");
        }

        /// Frustum estimate (no occlusion culling): renderers / submeshes (≈ draw calls before batching) / tris / realtime lights in view.
        static void LogView(Camera cam, string name)
        {
            var planes = GeometryUtility.CalculateFrustumPlanes(cam);
            int rs = 0, subs = 0; long tris = 0;
            foreach (var r in UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || !GeometryUtility.TestPlanesAABB(planes, r.bounds)) continue;
                if ((r.bounds.ClosestPoint(cam.transform.position) - cam.transform.position).magnitude > cam.farClipPlane) continue;
                var lg = r.GetComponentInParent<LODGroup>();
                if (lg != null && r.name == "LOD1" && (r.bounds.center - cam.transform.position).magnitude < 22f) continue;
                if (lg != null && r.name == "LOD0" && (r.bounds.center - cam.transform.position).magnitude >= 22f) continue;
                var m = r.GetComponent<MeshFilter>()?.sharedMesh; if (m == null) continue;
                rs++; subs += m.subMeshCount;
                for (int i = 0; i < m.subMeshCount; i++) tris += m.GetIndexCount(i) / 3;
            }
            int rt = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None).Count(l => l.enabled && l.lightmapBakeType == LightmapBakeType.Realtime && l.type != LightType.Directional
                && (l.transform.position - cam.transform.position).magnitude < l.range + 30f);
            Debug.Log($"{Tag} view {name}: renderers={rs} submeshes={subs} tris={tris} realtime lights near={rt}");
        }
    }
}
