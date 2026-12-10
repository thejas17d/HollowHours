// Hollow Hours — City Test builder (owner: visuals).
// Builds the rainy Tokyo alley scene from the Blender export (tools/blender/build_alley.py), sets up the
// URP quality tiers, bakes lighting and takes screenshots. Menu items or batch mode:
//   Unity.exe -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.CityTestBuilder.BuildAll
//   env HH_BAKE_QUALITY = draft | full (default) | none,  HH_LIGHTMAPPER = gpu,  HH_SHOT_TAG = <prefix>
//
// Scene contract (docs/ARCHITECTURE.md): no player and no enabled MainCamera in the saved scene.
// It contains lighting, post Volume, rain FX, colliders and PlayerSpawns/SP_0..SP_5 (+Z = facing).
// A disabled, EditorOnly-tagged "ScreenshotCamera" is kept for screenshots only (stripped from builds).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace HollowHours.EditorTools
{
    public static class CityTestBuilder
    {
        const string Art = "Assets/HollowHours/Art";
        const string MatDir = "Assets/HollowHours/Materials";
        const string SceneDir = "Assets/HollowHours/Scenes";
        const string ScenePath = SceneDir + "/CityTest_Alley01.unity";
        const string FbxPath = Art + "/Models/Alley01.fbx";
        const string SettingsDir = "Assets/Settings";
        static readonly string[] TierNames = { "Low", "Medium", "High" };

        // =================================================================== one-shot pipeline (lead's BuildAll calls this)
        /// Materials + quality tiers + scene + bake (per HH_BAKE_QUALITY) + screenshots. Idempotent.
        public static void BuildAll()
        {
            BuildScene();
            string q = (Environment.GetEnvironmentVariable("HH_BAKE_QUALITY") ?? "full").ToLowerInvariant();
            if (q != "none" && q != "skip") Bake();
            Screenshots();
        }

        // =================================================================== materials.json
        class MatDef
        {
            public string name, tex, atlas, gen, alpha_tex, shader, decal;
            public bool streak, pal, cone;
            public float tile = 2, wet = 0.5f, rough = 0.5f, metal, emit_strength = 1, alpha = 1, gi = 1;
            public double porosity = 0.6;
            public float grime = 0.5f, rust, puddles;
            public float[] color, emit, tint;
        }

        static List<MatDef> LoadMatDefs()
        {
            var root = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(Art + "/materials.json"));
            var defs = new List<MatDef>();
            foreach (var kv in root)
            {
                if (kv.Key.StartsWith("_")) continue;
                var d = (Dictionary<string, object>)kv.Value;
                var m = new MatDef { name = kv.Key };
                string S(string k) => d.TryGetValue(k, out var v) ? v as string : null;
                bool B(string k) => d.TryGetValue(k, out var v) && v is bool b && b;
                float F(string k, float def) => d.TryGetValue(k, out var v) && v != null ? Convert.ToSingle(v) : def;
                float[] A(string k) => d.TryGetValue(k, out var v) && v is List<object> l ? l.Select(Convert.ToSingle).ToArray() : null;
                m.tex = S("tex"); m.atlas = S("atlas"); m.gen = S("gen"); m.alpha_tex = S("alpha_tex"); m.shader = S("shader"); m.decal = S("decal");
                m.streak = B("streak"); m.pal = B("pal"); m.cone = B("cone");
                m.tile = F("tile", 2); m.wet = F("wet", 0.5f); m.rough = F("rough", 0.5f); m.metal = F("metal", 0);
                m.emit_strength = F("emit_strength", 1); m.alpha = F("alpha", 1); m.gi = F("gi", 1);
                if (d.TryGetValue("porosity", out var pv) && pv != null) m.porosity = Convert.ToDouble(pv);
                m.grime = F("grime", 0.5f); m.rust = F("rust", 0); m.puddles = F("puddles", 0);
                m.color = A("color"); m.emit = A("emit"); m.tint = A("tint");
                defs.Add(m);
            }
            return defs;
        }

        static T LoadAsset<T>(string path) where T : UnityEngine.Object
        {
            var a = AssetDatabase.LoadAssetAtPath<T>(path);
            if (a == null) Debug.LogWarning("[CityTest] missing asset " + path);
            return a;
        }

        enum TexKind { Color, Normal, Data, Lut }

        /// Import settings: Color = sRGB, Normal = normal map, Data = linear masks (mips), Lut = linear/sRGB lookup with no mips, uncompressed.
        static void SetTextureImport(string path, TexKind kind = TexKind.Color, int maxSize = 2048, bool alphaIsTransparency = false, bool srgbLut = false)
        {
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) { Debug.LogWarning("[CityTest] no texture importer for " + path); return; }
            bool dirty = false;
            void Set<TV>(TV cur, TV want, Action<TV> f) { if (!EqualityComparer<TV>.Default.Equals(cur, want)) { f(want); dirty = true; } }
            Set(ti.textureType, kind == TexKind.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default, v => ti.textureType = v);
            bool srgb = kind == TexKind.Color || (kind == TexKind.Lut && srgbLut);
            if (kind != TexKind.Normal) Set(ti.sRGBTexture, srgb, v => ti.sRGBTexture = v);
            Set(ti.maxTextureSize, maxSize, v => ti.maxTextureSize = v);
            Set(ti.alphaIsTransparency, alphaIsTransparency, v => ti.alphaIsTransparency = v);
            Set(ti.mipmapEnabled, kind != TexKind.Lut, v => ti.mipmapEnabled = v);
            Set(ti.anisoLevel, kind == TexKind.Lut ? 0 : 4, v => ti.anisoLevel = v);
            Set(ti.textureCompression, kind == TexKind.Lut ? TextureImporterCompression.Uncompressed : TextureImporterCompression.Compressed, v => ti.textureCompression = v);
            var android = ti.GetPlatformTextureSettings("Android");
            var fmt = kind == TexKind.Lut ? TextureImporterFormat.RGBA32 : kind == TexKind.Normal ? TextureImporterFormat.ASTC_5x5 : TextureImporterFormat.ASTC_6x6;
            if (!android.overridden || android.format != fmt || android.maxTextureSize != maxSize)
            {
                android.overridden = true; android.maxTextureSize = maxSize; android.format = fmt;
                ti.SetPlatformTextureSettings(android);
                dirty = true;
            }
            if (dirty) ti.SaveAndReimport();
        }

        static Color C(float[] a, float k = 1f) => a == null ? Color.white : new Color(a[0] * k, a[1] * k, a[2] * k, 1);

        static Material GetOrCreateMat(string path, Shader sh)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, path); }
            if (m.shader != sh) m.shader = sh;
            m.shaderKeywords = new string[0];
            return m;
        }

        static Texture2D Gen(string file, TexKind kind, int max, bool srgbLut = false)
        {
            string p = $"{Art}/Generated/{file}";
            SetTextureImport(p, kind, max, srgbLut: srgbLut);
            return LoadAsset<Texture2D>(p);
        }

        /// Shared weather inputs for every HollowHours/WetLit material.
        static void SetWeather(Material m, float wet, float porosity, float grime, float rust, float puddles, float streaks)
        {
            m.SetFloat("_Wetness", wet); m.SetFloat("_Porosity", porosity);
            m.SetFloat("_WetSmoothness", 0.86f);
            m.SetFloat("_PuddleAmount", puddles); m.SetFloat("_PuddleScale", 7f);
            m.SetFloat("_RippleStrength", 0.8f); m.SetFloat("_RippleScale", 1.6f);
            m.SetFloat("_StreakAmount", streaks);
            m.SetFloat("_GrimeAmount", grime); m.SetFloat("_GrimeScale", 3f);
            m.SetFloat("_GroundGrime", 0.5f); m.SetFloat("_GroundHeight", 0f);
            m.SetFloat("_RustAmount", rust);
            m.SetFloat("_VertexMasks", 1f);
            m.SetColor("_GrimeColor", new Color(0.58f, 0.53f, 0.47f, 1f));
            m.SetColor("_RustColor", new Color(0.32f, 0.14f, 0.06f, 1f));
            m.SetTexture("_SurfaceMaps", _surface); m.SetTexture("_RippleMap", _ripple);
        }
        static Texture2D _surface, _ripple;

        [MenuItem("Hollow Hours/1. Build Materials")]
        public static void BuildMaterials()
        {
            Directory.CreateDirectory(MatDir);
            AssetDatabase.Refresh(); // make sure the folder is known before CreateAsset
            var wetLit = Shader.Find("HollowHours/WetLit");
            var decalSh = Shader.Find("HollowHours/DecalMultiply");
            var coneSh = Shader.Find("HollowHours/LightCone");
            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (wetLit == null || decalSh == null || coneSh == null) throw new Exception("[CityTest] HollowHours shaders not found (compile error?)");

            _surface = Gen("hh_surface.png", TexKind.Data, 512);
            _ripple = Gen("hh_ripple.png", TexKind.Data, 256);

            // ---- palette material: every plain-colour material of materials.json ("pal": true) lives in one 128x128 swatch texture
            {
                var m = GetOrCreateMat($"{MatDir}/M_palette.mat", wetLit);
                m.SetTexture("_BaseMap", Gen("palette_diff.png", TexKind.Lut, 128, srgbLut: true));
                m.SetTexture("_MaskMap", Gen("palette_mask.png", TexKind.Lut, 128));
                m.SetTexture("_BumpMap", null); m.SetTexture("_EmissionMap", null);
                m.SetColor("_BaseColor", Color.white); m.SetColor("_EmissionColor", Color.black);
                m.SetFloat("_Metallic", 1f); m.SetFloat("_Smoothness", 1f); m.SetFloat("_OcclusionStrength", 1f);
                m.EnableKeyword("_MASKMAP");
                SetWeather(m, 0.6f, 1f, 0.7f, 1.0f, 0f, 0.4f);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                EditorUtility.SetDirty(m);
            }

            foreach (var d in LoadMatDefs())
            {
                if (d.pal) continue; // baked into M_palette
                string p = $"{MatDir}/{d.name}.mat";
                if (d.streak) { BuildStreakMaterial(p); continue; }
                if (!string.IsNullOrEmpty(d.decal))
                {
                    var m = GetOrCreateMat(p, decalSh);
                    m.SetTexture("_BaseMap", Gen(d.decal + "_diff.png", TexKind.Color, 1024));
                    m.SetFloat("_Strength", 1f);
                    m.renderQueue = -1;
                    EditorUtility.SetDirty(m);
                    continue;
                }
                if (d.cone)
                {
                    var m = GetOrCreateMat(p, coneSh);
                    m.SetFloat("_Intensity", 1f); m.SetFloat("_EdgePower", 2f); m.SetFloat("_FalloffPower", 1.6f);
                    m.SetFloat("_NearFade", 0.6f); m.SetFloat("_NearFadeRange", 2f);
                    m.SetFloat("_RainAmount", 0.55f); m.SetFloat("_RainSpeed", 2.2f);
                    m.SetTexture("_SurfaceMaps", _surface);
                    m.renderQueue = -1;
                    EditorUtility.SetDirty(m);
                    continue;
                }
                if (d.shader == "lit") { BuildUrpLit(p, urpLit, d); continue; }

                var w = GetOrCreateMat(p, wetLit);
                foreach (var t in new[] { "_BaseMap", "_BumpMap", "_MaskMap", "_EmissionMap" }) w.SetTexture(t, null);
                w.SetColor("_BaseColor", Color.white); w.SetColor("_EmissionColor", Color.black);
                w.SetFloat("_Metallic", d.metal); w.SetFloat("_Smoothness", 1f - d.rough);
                w.SetFloat("_OcclusionStrength", 0.8f); w.SetFloat("_BumpScale", 1f);
                w.SetFloat("_EmissionGIScale", d.gi); // emissive surfaces can light the bake harder than they glow on screen
                w.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                float porosity = (float)d.porosity;

                if (!string.IsNullOrEmpty(d.tex))
                {
                    string dir = $"{Art}/Textures/{d.tex}/";
                    string diff = dir + d.tex + "_diff.jpg", nrm = dir + d.tex + "_nrm.jpg";
                    string mask = dir + $"{d.tex}_mask_p{(int)(d.porosity * 100)}.png";
                    if (!File.Exists(mask)) mask = Directory.GetFiles(dir, d.tex + "_mask_p*.png").Select(f => f.Replace('\\', '/')).FirstOrDefault() ?? mask;
                    bool ground = d.puddles > 0.5f; // the street is what the camera sees most: full 2K
                    SetTextureImport(diff, TexKind.Color, ground ? 2048 : 1024);
                    SetTextureImport(nrm, TexKind.Normal, ground ? 2048 : 1024);
                    SetTextureImport(mask, TexKind.Data, ground ? 1024 : 512);
                    w.SetTexture("_BaseMap", LoadAsset<Texture2D>(diff));
                    var nt = LoadAsset<Texture2D>(nrm);
                    if (nt) { w.SetTexture("_BumpMap", nt); w.EnableKeyword("_NORMALMAP"); }
                    var mt = LoadAsset<Texture2D>(mask);
                    if (mt) { w.SetTexture("_MaskMap", mt); w.EnableKeyword("_MASKMAP"); w.SetFloat("_Metallic", 1f); w.SetFloat("_Smoothness", 1f); porosity = 1f; }
                    w.SetColor("_BaseColor", d.tint != null ? C(d.tint) : Color.white);
                }
                else if (!string.IsNullOrEmpty(d.atlas) || !string.IsNullOrEmpty(d.gen))
                {
                    string key = d.atlas ?? d.gen;
                    bool signs = key == "signs_atlas";
                    w.SetTexture("_BaseMap", Gen(key + "_diff.png", TexKind.Color, signs ? 4096 : 1024));
                    w.SetTexture("_EmissionMap", Gen(key + "_emis.png", TexKind.Color, signs ? 2048 : 1024));
                    w.SetColor("_EmissionColor", Color.white * d.emit_strength);
                    w.EnableKeyword("_EMISSION");
                    // signs and the izakaya's frosted glass light the wet street in the bake; the skyline does not
                    w.globalIlluminationFlags = key == "skyline" ? MaterialGlobalIlluminationFlags.None : MaterialGlobalIlluminationFlags.BakedEmissive;
                }
                else
                {
                    w.SetColor("_BaseColor", C(d.color));
                    if (d.emit != null)
                    {
                        w.SetColor("_EmissionColor", C(d.emit) * d.emit_strength);
                        w.EnableKeyword("_EMISSION");
                        w.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                    }
                }
                bool groundLike = d.puddles > 0f;
                SetWeather(w, d.wet, porosity, d.grime, d.rust, d.puddles, groundLike ? 0f : 0.6f);
                EditorUtility.SetDirty(w);
            }
            AssetDatabase.SaveAssets();
            Debug.Log("[CityTest] materials built");
        }

        static void BuildUrpLit(string path, Shader lit, MatDef d)
        {
            var m = GetOrCreateMat(path, lit);
            m.SetFloat("_WorkflowMode", 1);
            m.SetFloat("_Metallic", d.metal);
            m.SetFloat("_Smoothness", 1f - d.rough);
            m.SetColor("_BaseColor", C(d.color));
            m.SetTexture("_BaseMap", null);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            SetTransparent(m, d.alpha < 1f, d.alpha);
            EditorUtility.SetDirty(m);
        }

        // Fake wet-street reflection streaks: additive, tinted by the mesh vertex colour (no SSR on mobile).
        static void BuildStreakMaterial(string path)
        {
            var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            var m = GetOrCreateMat(path, sh);
            string tp = Art + "/FX/neon_streak.png";
            SetTextureImport(tp, TexKind.Color, 256, alphaIsTransparency: true);
            m.SetTexture("_BaseMap", LoadAsset<Texture2D>(tp));
            m.SetColor("_BaseColor", Color.white);
            m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 2); // additive
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.One);
            m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent - 10;
            m.SetShaderPassEnabled("ShadowCaster", false);
            EditorUtility.SetDirty(m);
        }

        static void SetTransparent(Material m, bool on, float alpha)
        {
            if (on)
            {
                m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 0);
                m.SetOverrideTag("RenderType", "Transparent");
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One); m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
                var c = m.GetColor("_BaseColor"); c.a = alpha; m.SetColor("_BaseColor", c);
                m.SetFloat("_CastShadows", 0); // URP's ValidateMaterial drives the ShadowCaster pass from _CastShadows
                m.SetShaderPassEnabled("DepthOnly", false);
                m.SetShaderPassEnabled("ShadowCaster", false);
            }
            else
            {
                m.SetFloat("_Surface", 0);
                m.SetOverrideTag("RenderType", "Opaque");
                m.SetFloat("_SrcBlend", (float)BlendMode.One); m.SetFloat("_DstBlend", (float)BlendMode.Zero);
                m.SetFloat("_ZWrite", 1);
                m.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = -1;
                m.SetFloat("_CastShadows", 1);
                m.SetShaderPassEnabled("DepthOnly", true);
                m.SetShaderPassEnabled("ShadowCaster", true);
            }
        }

        // =================================================================== URP quality tiers
        // High = Pixel 10a (Mali-G715) target at a locked 30 fps: HDR, MSAA 4x, render scale 0.8.
        // Medium / Low trade resolution, MSAA and HDR for weaker phones. All three share Mobile_Renderer.
        struct Tier { public bool hdr; public int msaa; public float scale; public int addLights; public float lodBias; public int mipLimit; }
        static readonly Tier[] Tiers =
        {
            new Tier { hdr = false, msaa = 1, scale = 0.62f, addLights = 0, lodBias = 0.7f, mipLimit = 1 }, // Low
            new Tier { hdr = true,  msaa = 2, scale = 0.72f, addLights = 1, lodBias = 0.85f, mipLimit = 0 }, // Medium
            new Tier { hdr = true,  msaa = 4, scale = 0.80f, addLights = 2, lodBias = 1.0f, mipLimit = 0 },  // High
        };

        [MenuItem("Hollow Hours/0. Configure URP for mobile")]
        public static void ConfigureURP()
        {
            var template = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(SettingsDir + "/Mobile_RPAsset.asset");
            var assets = new UniversalRenderPipelineAsset[3];
            for (int i = 0; i < 3; i++)
            {
                string p = $"{SettingsDir}/HH_URP_{TierNames[i]}.asset";
                if (AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(p) == null)
                {
                    if (template == null) throw new Exception("[CityTest] Assets/Settings/Mobile_RPAsset.asset missing (needed as URP template)");
                    AssetDatabase.CopyAsset(SettingsDir + "/Mobile_RPAsset.asset", p);
                }
                var a = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(p);
                var t = Tiers[i];
                var so = new SerializedObject(a);
                void Set(string prop, Action<SerializedProperty> f)
                {
                    var sp = so.FindProperty(prop);
                    if (sp == null) Debug.LogWarning($"[CityTest] URP asset has no {prop}"); else f(sp);
                }
                Set("m_SupportsHDR", sp => sp.boolValue = t.hdr);
                Set("m_MSAA", sp => sp.intValue = t.msaa);
                Set("m_RenderScale", sp => sp.floatValue = t.scale);
                Set("m_UseSRPBatcher", sp => sp.boolValue = true);
                // the alley's lights are all baked; per-pixel additional lights stay available for gameplay lights
                // (torch etc.), capped per object. Cost is ~zero while no realtime light is in view.
                Set("m_AdditionalLightsRenderingMode", sp => sp.intValue = t.addLights > 0 ? 1 : 0);
                Set("m_AdditionalLightsPerObjectLimit", sp => sp.intValue = Mathf.Max(1, t.addLights));
                // lead (M3): High tier lets ONE gameplay light cast shadows - the Car Park hunter's helmet torch.
                // Every other realtime light must keep Light.shadows = None. Small atlas to bound the cost.
                Set("m_AdditionalLightShadowsSupported", sp => sp.boolValue = i == 2);
                Set("m_AdditionalLightsShadowmapResolution", sp => sp.intValue = 1024);
                Set("m_ReflectionProbeBlending", sp => sp.boolValue = i > 0);
                Set("m_ReflectionProbeBoxProjection", sp => sp.boolValue = true);
                Set("m_RequireDepthTexture", sp => sp.boolValue = false);
                Set("m_RequireOpaqueTexture", sp => sp.boolValue = false);
                Set("m_MainLightShadowsSupported", sp => sp.boolValue = false);
                Set("m_SoftShadowsSupported", sp => sp.boolValue = false);
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(a);
                assets[i] = a;
            }
            GraphicsSettings.defaultRenderPipeline = assets[2];
            ConfigureQualityLevels(assets);

            SetLightmapEncoding();
            AssetDatabase.SaveAssets();
            Debug.Log("[CityTest] URP tiers Low/Medium/High configured (High = default on every platform)");
        }

        /// Lightmap encoding "Normal" (RGBM, HDR range) on Android so neon GI is not clamped to LDR.
        static void SetLightmapEncoding()
        {
            var psObj = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset").FirstOrDefault();
            if (psObj == null) return;
            var so = new SerializedObject(psObj);
            var arr = so.FindProperty("m_BuildTargetGroupLightmapEncodingQuality");
            if (arr == null || !arr.isArray) return;
            SerializedProperty entry = null;
            for (int i = 0; i < arr.arraySize; i++)
                if (arr.GetArrayElementAtIndex(i).FindPropertyRelative("m_BuildTarget").stringValue == "Android") entry = arr.GetArrayElementAtIndex(i);
            if (entry == null)
            {
                arr.InsertArrayElementAtIndex(arr.arraySize);
                entry = arr.GetArrayElementAtIndex(arr.arraySize - 1);
                entry.FindPropertyRelative("m_BuildTarget").stringValue = "Android";
            }
            entry.FindPropertyRelative("m_EncodingQuality").intValue = 1; // 0 Low (dLDR), 1 Normal (RGBM), 2 High (BC6H)
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// Rewrites ProjectSettings/QualitySettings into exactly three levels Low / Medium / High (index = QualityPreset).
        static void ConfigureQualityLevels(UniversalRenderPipelineAsset[] assets)
        {
            var qsObj = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset").FirstOrDefault();
            if (qsObj == null) { Debug.LogWarning("[CityTest] QualitySettings.asset not found"); return; }
            var so = new SerializedObject(qsObj);
            var arr = so.FindProperty("m_QualitySettings");
            int tpl = 0;
            for (int i = 0; i < arr.arraySize; i++)
            {
                string n = arr.GetArrayElementAtIndex(i).FindPropertyRelative("name").stringValue;
                if (n == "High") { tpl = i; break; }
                if (n == "Mobile") tpl = i;
            }
            for (int i = arr.arraySize - 1; i >= 0; i--) if (i != tpl) arr.DeleteArrayElementAtIndex(i);
            while (arr.arraySize < 3) arr.InsertArrayElementAtIndex(0); // duplicates the template
            for (int i = 0; i < 3; i++)
            {
                var e = arr.GetArrayElementAtIndex(i);
                var t = Tiers[i];
                void SetF(string n, float v) { var p = e.FindPropertyRelative(n); if (p != null) p.floatValue = v; }
                void SetI(string n, int v) { var p = e.FindPropertyRelative(n); if (p != null) p.intValue = v; }
                e.FindPropertyRelative("name").stringValue = TierNames[i];
                e.FindPropertyRelative("customRenderPipeline").objectReferenceValue = assets[i];
                SetI("antiAliasing", 0);            // MSAA comes from the URP asset
                SetI("pixelLightCount", t.addLights);
                SetI("shadows", 0);
                SetI("vSyncCount", 0);              // frame rate is locked by the game (30 fps), not vsync
                SetI("anisotropicTextures", i == 0 ? 0 : 1);
                SetI("globalTextureMipmapLimit", t.mipLimit);
                SetF("lodBias", t.lodBias);
                SetI("maximumLODLevel", 0);
                SetI("softParticles", 0);
                SetI("realtimeReflectionProbes", 0);
                SetI("particleRaycastBudget", i == 0 ? 64 : 256);
                SetI("skinWeights", i == 0 ? 2 : 4);
                var excl = e.FindPropertyRelative("excludedTargetPlatforms");
                if (excl != null) excl.arraySize = 0;
            }
            so.FindProperty("m_CurrentQuality").intValue = 2;
            var per = so.FindProperty("m_PerPlatformDefaultQuality");
            if (per != null && per.isArray)
                for (int i = 0; i < per.arraySize; i++)
                {
                    var sec = per.GetArrayElementAtIndex(i).FindPropertyRelative("second");
                    if (sec != null) sec.intValue = 2;
                }
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
            QualitySettings.SetQualityLevel(2, true);
        }

        // =================================================================== model import
        [MenuItem("Hollow Hours/2. Import Alley Model")]
        public static void ImportModel()
        {
            var mi = AssetImporter.GetAtPath(FbxPath) as ModelImporter;
            if (mi == null) { Debug.LogError("[CityTest] FBX not found " + FbxPath); return; }
            mi.globalScale = 1f;
            mi.useFileScale = true;
            mi.generateSecondaryUV = true;
            mi.secondaryUVHardAngle = 88f;
            mi.secondaryUVMarginMethod = ModelImporterSecondaryUVMarginMethod.Manual; // Calculate ignores secondaryUVPackMargin
            mi.secondaryUVPackMargin = 8f;
            mi.importNormals = ModelImporterNormals.Calculate;
            mi.normalSmoothingAngle = 60f;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false; mi.importBlendShapes = false;
            mi.isReadable = false;
            mi.meshCompression = ModelImporterMeshCompression.Off; // vertex colours carry the weather masks
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
            mi.SaveAndReimport();
            // explicit remap to Materials/<name>.mat (a project-wide search could pick up another owner's material)
            int mapped = 0; var missing = new List<string>();
            foreach (var em in AssetDatabase.LoadAllAssetsAtPath(FbxPath).OfType<Material>().Select(m => m.name).Distinct().ToList())
            {
                var target = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{em}.mat");
                if (target != null) { mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), em), target); mapped++; }
                else missing.Add(em);
            }
            foreach (var kv in mi.GetExternalObjectMap())
                if (kv.Key.type == typeof(Material) && kv.Value == null) mi.RemoveRemap(kv.Key);
            mi.SaveAndReimport();
            Debug.Log($"[CityTest] model imported, {mapped} materials remapped" + (missing.Count > 0 ? ", NO MATERIAL for: " + string.Join(",", missing) : ""));
        }

        // =================================================================== scene
        static Vector3 _a0, _dir;

        [MenuItem("Hollow Hours/3. Build Scene")]
        public static void BuildScene()
        {
            AssetDatabase.Refresh();
            ConfigureURP();
            BuildMaterials();
            ImportModel();
            Directory.CreateDirectory(SceneDir);
            AssetDatabase.Refresh();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Shader.SetGlobalFloat("_HH_Dryness", 0f);
            Shader.SetGlobalFloat("_HH_LowDetail", 0f);

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath);
            var city = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            city.name = "Alley01";
            var all = city.GetComponentsInChildren<Transform>(true);
            Transform Find(string n) => all.FirstOrDefault(t => t.name == n);

            // ---- alley axis from the AX_start / AX_end markers written by build_alley.py
            var ax0 = Find("AX_start"); var ax1 = Find("AX_end");
            if (ax0 == null || ax1 == null) throw new Exception("[CityTest] AX_start/AX_end markers missing in " + FbxPath);
            Vector3 a0 = ax0.position, a1 = ax1.position; a0.y = a1.y = 0f;
            var dir = (a1 - a0).normalized; float len = (a1 - a0).magnitude;
            var side = Vector3.Cross(Vector3.up, dir);
            _a0 = a0; _dir = dir;

            // ---- lights (all baked)
            var lightsJson = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(Art + "/Models/Alley01_lights.json"));
            var lightRoot = new GameObject("Lights").transform;
            int nLights = 0;
            foreach (Transform t in all)
            {
                if (!t.name.StartsWith("LT_") || !lightsJson.TryGetValue(t.name, out var raw)) continue;
                var d = (Dictionary<string, object>)raw;
                string kind = (string)d["kind"];
                var col = ((List<object>)d["color"]).Select(Convert.ToSingle).ToArray();
                float power = Convert.ToSingle(d["power"]);
                float range = Convert.ToSingle(d["range"]);
                var go = new GameObject(t.name + "_" + kind);
                go.transform.SetParent(lightRoot);
                go.transform.position = t.position;
                var l = go.AddComponent<Light>();
                l.color = new Color(col[0], col[1], col[2]);
                l.lightmapBakeType = LightmapBakeType.Baked;
                l.shadows = LightShadows.Soft;
                l.range = range * 1.4f;
                switch (kind)
                {
                    case "spot":
                        l.type = LightType.Spot;
                        l.spotAngle = d["spot"] == null ? 100 : Convert.ToSingle(d["spot"]);
                        l.innerSpotAngle = l.spotAngle * 0.4f;
                        go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
                        l.intensity = power / 45f;
                        l.range = range;
                        break;
                    case "area":
                        l.type = LightType.Rectangle;
                        l.areaSize = new Vector2(1.6f, 0.6f);
                        go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward);
                        l.intensity = power / 12f;
                        break;
                    default:
                        l.type = LightType.Point;
                        l.intensity = power / 14f;
                        if (power < 10) l.shadows = LightShadows.None;
                        break;
                }
                // distant aircraft lights: no bake cost
                if (t.position.magnitude > 60f) { l.lightmapBakeType = LightmapBakeType.Realtime; l.shadows = LightShadows.None; l.enabled = false; }
                nLights++;
            }

            // ---- renderers: static flags, GI mode, lightmap scale, colliders
            GameObject lightCones = null;
            foreach (var mr in city.GetComponentsInChildren<MeshRenderer>(true))
            {
                var go = mr.gameObject; string n = go.name;
                var flags = StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.ContributeGI;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveGI = ReceiveGI.Lightmaps;
                if (n.StartsWith("Decals") || n.StartsWith("LightCones") || n.StartsWith("NeonStreaks"))
                {
                    // transparent overlays: no GI, no shadows, no probes
                    flags = StaticEditorFlags.BatchingStatic;
                    mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false;
                    mr.receiveGI = ReceiveGI.LightProbes; mr.lightProbeUsage = LightProbeUsage.Off;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    if (n.StartsWith("LightCones")) lightCones = go;
                }
                else if (n.StartsWith("Skyline") || n.StartsWith("Wires") || n.StartsWith("Festival"))
                {
                    mr.receiveGI = ReceiveGI.LightProbes;
                    flags = n.StartsWith("Skyline") ? StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic
                                                    : StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic;
                    if (n.StartsWith("Skyline")) mr.shadowCastingMode = ShadowCastingMode.Off;
                }
                else
                {
                    float scale = n.StartsWith("Ground") ? 1.5f : (n.StartsWith("Bldg_F") || n.StartsWith("Bldg_N")) ? 0.4f : 1f;
                    var so = new SerializedObject(mr);
                    so.FindProperty("m_ScaleInLightmap").floatValue = scale;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                GameObjectUtility.SetStaticEditorFlags(go, flags);
                if (n.StartsWith("Ground") || n.StartsWith("Bldg_"))
                {
                    var mc = go.GetComponent<MeshCollider>(); if (mc == null) mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = go.GetComponent<MeshFilter>().sharedMesh;
                }
            }

            // ---- environment
            string skyPath = MatDir + "/Sky_Night.mat";
            var skyMat = GetOrCreateMat(skyPath, Shader.Find("Skybox/Procedural"));
            skyMat.SetFloat("_SunSize", 0f); skyMat.SetFloat("_AtmosphereThickness", 0.35f);
            skyMat.SetColor("_SkyTint", new Color(0.25f, 0.22f, 0.3f)); skyMat.SetColor("_GroundColor", new Color(0.02f, 0.02f, 0.025f));
            skyMat.SetFloat("_Exposure", 0.05f);
            EditorUtility.SetDirty(skyMat);
            RenderSettings.skybox = skyMat;
            RenderSettings.sun = null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.065f, 0.068f, 0.09f);
            RenderSettings.ambientEquatorColor = new Color(0.04f, 0.037f, 0.04f);
            RenderSettings.ambientGroundColor = new Color(0.014f, 0.013f, 0.015f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.03f;
            RenderSettings.fogColor = new Color(0.045f, 0.045f, 0.06f);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 1f;

            var moon = new GameObject("Moon").AddComponent<Light>();
            moon.type = LightType.Directional; moon.color = new Color(0.55f, 0.62f, 0.85f); moon.intensity = 0.04f;
            moon.transform.rotation = Quaternion.Euler(55, 30, 0); moon.lightmapBakeType = LightmapBakeType.Baked; moon.shadows = LightShadows.Soft;

            // ---- reflection probes (box projected) and light probes along the alley
            var probeRoot = new GameObject("ReflectionProbes").transform;
            for (float s = -4; s <= len + 4; s += 7f)
            {
                var p = new GameObject("RP").AddComponent<ReflectionProbe>();
                p.transform.SetParent(probeRoot);
                p.transform.position = a0 + dir * s + Vector3.up * 1.6f;
                p.mode = ReflectionProbeMode.Baked;
                p.boxProjection = true;
                var sz = dir * 9f + side * 4.2f;
                p.size = new Vector3(Mathf.Abs(sz.x), 14f, Mathf.Abs(sz.z));
                p.center = new Vector3(0, 5f, 0);
                p.resolution = 256; p.hdr = true; p.blendDistance = 1.5f; p.importance = 1;
            }
            var lpg = new GameObject("LightProbes").AddComponent<LightProbeGroup>();
            var pos = new List<Vector3>();
            for (float s = -6; s <= len + 6; s += 2.5f)
                foreach (float x in new[] { -1.4f, 0f, 1.4f })
                    foreach (float y in new[] { 0.3f, 1.6f, 3.5f, 6.5f })
                        pos.Add(a0 + dir * s + side * x + Vector3.up * y);
            lpg.probePositions = pos.ToArray();

            // ---- post-processing volume
            var vol = new GameObject("PostVolume").AddComponent<Volume>();
            vol.isGlobal = true;
            string profPath = SceneDir + "/CityTest_Post.asset";
            AssetDatabase.DeleteAsset(profPath);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, profPath);
            var bloom = profile.Add<Bloom>(true); bloom.threshold.value = 0.85f; bloom.intensity.value = 1.1f; bloom.scatter.value = 0.72f; bloom.highQualityFiltering.value = false;
            var tone = profile.Add<Tonemapping>(true); tone.mode.value = TonemappingMode.ACES;
            var ca = profile.Add<ColorAdjustments>(true); ca.postExposure.value = 0.9f; ca.contrast.value = 12f; ca.saturation.value = 8f; ca.colorFilter.value = new Color(0.97f, 0.98f, 1.0f);
            var vig = profile.Add<Vignette>(true); vig.intensity.value = 0.32f; vig.smoothness.value = 0.45f;
            var grain = profile.Add<FilmGrain>(true); grain.type.value = FilmGrainLookup.Thin1; grain.intensity.value = 0.18f;
            var wb = profile.Add<WhiteBalance>(true); wb.temperature.value = -6f;
            var lgg = profile.Add<LiftGammaGain>(true); lgg.lift.value = new Vector4(0.98f, 1.0f, 1.04f, 0.0f);
            foreach (var comp in profile.components) AssetDatabase.AddObjectToAsset(comp, profile); // else lost on save
            EditorUtility.SetDirty(profile);
            vol.sharedProfile = profile;

            // ---- spawn markers (2 rows of 3 near the alley entrance, facing down the alley)
            var spawnRoot = new GameObject("PlayerSpawns").transform;
            for (int i = 0; i < 6; i++)
            {
                int row = i / 3, colIdx = i % 3;
                var sp = new GameObject("SP_" + i).transform;
                sp.SetParent(spawnRoot);
                sp.position = a0 + dir * (2.0f + row * 1.4f) + side * ((colIdx - 1) * 0.9f + (row == 1 ? 0.45f : 0f)) + Vector3.up * 0.05f;
                sp.rotation = Quaternion.LookRotation(dir, Vector3.up);
            }

            // ---- screenshot camera: disabled, EditorOnly (stripped from builds), not tagged MainCamera
            var camGo = new GameObject("ScreenshotCamera") { tag = "EditorOnly" };
            camGo.transform.position = a0 + dir * 1.0f + Vector3.up * 1.72f;
            camGo.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
            var cam = camGo.AddComponent<Camera>(); cam.fieldOfView = 62f; cam.nearClipPlane = 0.08f; cam.farClipPlane = 260f;
            cam.allowHDR = true;
            var acd = cam.GetUniversalAdditionalCameraData(); acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            cam.enabled = false;

            var perf = Type.GetType("HollowHours.PerfHUD, Assembly-CSharp");
            if (perf != null) new GameObject("PerfHUD").AddComponent(perf);

            // ---- view-dependent wet reflections of the street lights (replaces the old fixed NeonStreaks quads)
            BuildWetReflections(all, lightsJson, a0, dir, side);

            // ---- rain / drips / mist
            BuildAtmosphere(a0 + dir * 1.0f, all, lightCones);

            // ---- lighting settings
            string lsPath = SceneDir + "/CityTest_Lighting.lighting";
            AssetDatabase.DeleteAsset(lsPath);
            var ls = new LightingSettings
            {
                bakedGI = true, realtimeGI = false,
                // Intel UHD is below the GPU lightmapper's requirements -> CPU. HH_LIGHTMAPPER=gpu to try GPU.
                lightmapper = LightingSettings.Lightmapper.ProgressiveCPU,
                lightmapResolution = 10f, lightmapPadding = 4, lightmapMaxSize = 2048,
                directionalityMode = LightmapsMode.CombinedDirectional,
                ao = true, aoMaxDistance = 1.2f,
                directSampleCount = 32, indirectSampleCount = 128, environmentSampleCount = 64,
                maxBounces = 2, filteringMode = LightingSettings.FilterMode.Auto,
                indirectScale = 1.35f, // more bounce from shop fronts and signs onto the facades
                lightmapCompression = LightmapCompression.NormalQuality,
                mixedBakeMode = MixedLightingMode.IndirectOnly,
            };
            AssetDatabase.CreateAsset(ls, lsPath);
            Lightmapping.lightingSettings = ls;

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets(); // SaveScene does not write dirty assets (volume profile + its sub-assets)
            if (!EditorBuildSettings.scenes.Any(s => s.path == ScenePath))
                EditorBuildSettings.scenes = EditorBuildSettings.scenes.Append(new EditorBuildSettingsScene(ScenePath, true)).ToArray();
            LogBudget(city);
            Debug.Log($"[CityTest] scene built: lights={nLights} probes={pos.Count} alley len={len:F1} dir={dir}");
        }

        const float AlleyHalfWidth = 2.0f; // build_alley.py HW

        /// One quad per bright light in the alley; HollowHours/WetReflection turns each into a streak that points at the viewer.
        static void BuildWetReflections(Transform[] all, Dictionary<string, object> lightsJson, Vector3 a0, Vector3 dir, Vector3 side)
        {
            var old = all.FirstOrDefault(t => t.name.StartsWith("NeonStreaks"));
            if (old) old.gameObject.SetActive(false);
            var verts = new List<Vector3>(); var uv0 = new List<Vector2>(); var uv1 = new List<Vector2>(); var cols = new List<Color>(); var idx = new List<int>();
            float len = 46f;
            foreach (var t in all)
            {
                if (!t.name.StartsWith("LT_") || !lightsJson.TryGetValue(t.name, out var raw)) continue;
                var d = (Dictionary<string, object>)raw;
                string kind = (string)d["kind"];
                float power = Convert.ToSingle(d["power"]);
                var p = t.position; float h = p.y;
                float along = Vector3.Dot(p - a0, dir), across = Vector3.Dot(p - a0, side);
                if (kind == "area" || h < 1.0f || h > 9.5f || power < 10f) continue;
                if (Mathf.Abs(across) > AlleyHalfWidth + 0.7f || along < -6f || along > len + 6f) continue;
                float gx = Mathf.Clamp(across, -AlleyHalfWidth + 0.3f, AlleyHalfWidth - 0.3f);
                float crown = 0.03f * (1f - (gx / AlleyHalfWidth) * (gx / AlleyHalfWidth));
                var foot = a0 + dir * along + side * gx + Vector3.up * (crown + 0.012f);
                var c = ((List<object>)d["color"]).Select(Convert.ToSingle).ToArray();
                float k = Mathf.Clamp(power / (kind == "spot" ? 150f : 35f), 0.25f, 1.3f);
                float hw = 0.05f + Mathf.Min(power, 200f) / 2500f;
                int b = verts.Count;
                foreach (var cr in new[] { new Vector2(-1, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(-1, 1) })
                {
                    verts.Add(foot); uv0.Add(cr); uv1.Add(new Vector2(hw, h - foot.y)); cols.Add(new Color(c[0] * k, c[1] * k, c[2] * k, 1));
                }
                idx.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }
            if (verts.Count == 0) return;
            string meshPath = SceneDir + "/CityTest_Alley01_WetReflections.asset";
            AssetDatabase.DeleteAsset(meshPath);
            var mesh = new Mesh { name = "WetReflections" };
            mesh.SetVertices(verts); mesh.SetUVs(0, uv0); mesh.SetUVs(1, uv1); mesh.SetColors(cols); mesh.SetTriangles(idx, 0);
            // vertices move in the shader: bounds = the whole street
            var center = a0 + dir * (len * 0.5f);
            mesh.bounds = new Bounds(center, new Vector3(60f, 2f, 60f));
            AssetDatabase.CreateAsset(mesh, meshPath);
            var mat = GetOrCreateMat($"{MatDir}/M_wet_reflection.mat", Shader.Find("HollowHours/WetReflection"));
            mat.SetFloat("_Intensity", 0.3f); mat.SetFloat("_Stretch", 0.8f); mat.SetFloat("_PuddleBoost", 1.3f);
            mat.SetFloat("_PuddleScale", 7f); mat.SetFloat("_FadeStart", 22f); mat.SetFloat("_FadeEnd", 40f);
            mat.SetTexture("_SurfaceMaps", _surface ?? LoadAsset<Texture2D>(Art + "/Generated/hh_surface.png"));
            mat.renderQueue = -1;
            EditorUtility.SetDirty(mat);
            var go = new GameObject("WetReflections");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off; mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.receiveGI = ReceiveGI.LightProbes;
            GameObjectUtility.SetStaticEditorFlags(go, 0); // not batched: the shader moves its vertices
            Debug.Log($"[CityTest] wet reflections: {verts.Count / 4} lights");
        }

        static void LogBudget(GameObject city)
        {
            long tris = 0; int subs = 0; var mats = new HashSet<Material>();
            foreach (var mf in city.GetComponentsInChildren<MeshFilter>(true))
            {
                var m = mf.sharedMesh; if (m == null) continue;
                for (int i = 0; i < m.subMeshCount; i++) tris += m.GetIndexCount(i) / 3;
                subs += m.subMeshCount;
                foreach (var mat in mf.GetComponent<MeshRenderer>().sharedMaterials) if (mat) mats.Add(mat);
            }
            Debug.Log($"[CityTest] budget: renderers={city.GetComponentsInChildren<MeshRenderer>(true).Length} submeshes={subs} tris={tris} materials={mats.Count}");
        }

        static Material MakeFx(string name, string tex, Color col, bool additive = false, float fadeNear = -1, float fadeFar = -1)
        {
            string tp = $"{Art}/FX/{tex}";
            SetTextureImport(tp, TexKind.Color, 256, alphaIsTransparency: true);
            var m = GetOrCreateMat($"{MatDir}/{name}.mat", Shader.Find("Universal Render Pipeline/Particles/Unlit"));
            m.SetTexture("_BaseMap", LoadAsset<Texture2D>(tp)); m.SetColor("_BaseColor", col);
            m.SetFloat("_Surface", 1); m.SetFloat("_Blend", additive ? 2 : 0);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
            m.renderQueue = (int)RenderQueue.Transparent;
            if (fadeNear >= 0)
            {
                // camera fading needs no depth texture (unlike soft particles)
                m.SetFloat("_CameraFadingEnabled", 1); m.SetFloat("_CameraNearFadeDistance", fadeNear); m.SetFloat("_CameraFarFadeDistance", fadeFar);
                m.SetVector("_CameraFadeParams", new Vector4(fadeNear, 1f / (fadeFar - fadeNear), 0, 0));
                m.EnableKeyword("_FADING_ON");
            }
            EditorUtility.SetDirty(m);
            return m;
        }

        static void NoShadows(ParticleSystemRenderer r) { r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off; }

        static void BuildAtmosphere(Vector3 start, Transform[] all, GameObject lightCones)
        {
            var rainMat = MakeFx("FX_RainStreak", "rain_streak.png", new Color(0.75f, 0.8f, 0.9f, 0.32f));
            var splashMat = MakeFx("FX_RainSplash", "rain_splash.png", new Color(0.8f, 0.85f, 0.95f, 0.45f));
            var dripMat = MakeFx("FX_Drip", "rain_streak.png", new Color(0.85f, 0.88f, 0.95f, 0.55f));
            var mistMat = MakeFx("FX_Mist", "mist.png", new Color(0.5f, 0.53f, 0.62f, 0.07f), fadeNear: 1.0f, fadeFar: 4.0f);
            var followXZ = Type.GetType("HollowHours.FollowXZ, Assembly-CSharp");
            var root = new GameObject("RainFX");

            // ---- rain: box above the camera, follows the current main camera in XZ
            var rain = new GameObject("Rain"); rain.transform.SetParent(root.transform);
            if (followXZ != null) rain.AddComponent(followXZ);
            var ps = rain.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true; main.startLifetime = 1.1f; main.startSpeed = new ParticleSystem.MinMaxCurve(14f, 18f);
            main.startSize3D = true;
            main.startSizeX = new ParticleSystem.MinMaxCurve(0.012f, 0.02f);
            main.startSizeY = new ParticleSystem.MinMaxCurve(0.5f, 0.8f);
            main.startSizeZ = 1f;
            main.maxParticles = 3000; main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startColor = Color.white;
            var em = ps.emission; em.rateOverTime = 2200f;
            var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(22f, 22f, 0.1f);
            rain.transform.position = start + Vector3.up * 13.7f;
            rain.transform.rotation = Quaternion.Euler(90f, 0, 0); // emit downward
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(-0.6f, -0.3f); vel.y = new ParticleSystem.MinMaxCurve(0f, 0f); vel.z = new ParticleSystem.MinMaxCurve(0.1f, 0.3f);
            var col = ps.collision; col.enabled = true; col.type = ParticleSystemCollisionType.Planes; col.lifetimeLoss = 1f; col.bounce = 0f;
            var floor = new GameObject("RainFloor").transform; floor.SetParent(rain.transform, false);
            floor.position = new Vector3(0, 0f, 0); floor.rotation = Quaternion.identity;
            col.AddPlane(floor);
            var r = rain.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch; r.velocityScale = 0.035f; r.lengthScale = 1.2f;
            r.sharedMaterial = rainMat; NoShadows(r);

            // ---- splashes on the ground around the camera
            var spl = new GameObject("RainSplashes"); spl.transform.SetParent(root.transform);
            if (followXZ != null) spl.AddComponent(followXZ);
            var ps2 = spl.AddComponent<ParticleSystem>();
            var m2 = ps2.main; m2.startLifetime = 0.28f; m2.startSpeed = 0f; m2.startSize = new ParticleSystem.MinMaxCurve(0.04f, 0.09f);
            m2.maxParticles = 800; m2.simulationSpace = ParticleSystemSimulationSpace.World;
            var e2 = ps2.emission; e2.rateOverTime = 700f;
            var s2 = ps2.shape; s2.shapeType = ParticleSystemShapeType.Box; s2.scale = new Vector3(12f, 12f, 0.01f);
            spl.transform.position = new Vector3(start.x, 0.04f, start.z);
            spl.transform.rotation = Quaternion.Euler(90, 0, 0);
            var sz = ps2.sizeOverLifetime; sz.enabled = true; sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, 0.3f, 1, 1.6f));
            var ca2 = ps2.colorOverLifetime; ca2.enabled = true;
            var g = new Gradient(); g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
            ca2.color = g;
            var r2 = spl.GetComponent<ParticleSystemRenderer>(); r2.renderMode = ParticleSystemRenderMode.HorizontalBillboard; r2.sharedMaterial = splashMat; NoShadows(r2);

            // ---- drips: falling from eaves, canopy and awning edges (DR_###a/b line markers), world-fixed
            ParticleSystem drips = null;
            var ends = all.Where(t => t.name.StartsWith("DR_") && t.name.EndsWith("a")).ToList();
            var verts = new List<Vector3>(); var idx = new List<int>();
            foreach (var a in ends)
            {
                var b = all.FirstOrDefault(t => t.name == a.name.Substring(0, a.name.Length - 1) + "b");
                if (b == null) continue;
                int k = verts.Count;
                // thin triangle along the edge: Edge mode emits along its two long sides
                verts.Add(a.position); verts.Add(b.position); verts.Add(Vector3.Lerp(a.position, b.position, 0.5f) + Vector3.down * 0.002f);
                idx.Add(k); idx.Add(k + 1); idx.Add(k + 2);
            }
            if (verts.Count > 0)
            {
                string meshPath = SceneDir + "/CityTest_Alley01_Drips.asset";
                AssetDatabase.DeleteAsset(meshPath);
                var mesh = new Mesh { name = "DripLines" };
                mesh.SetVertices(verts); mesh.SetTriangles(idx, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, meshPath);

                var dg = new GameObject("Drips"); dg.transform.SetParent(root.transform);
                drips = dg.AddComponent<ParticleSystem>();
                var m3 = drips.main; m3.startLifetime = 1.3f; m3.startSpeed = 0f; m3.gravityModifier = 1.0f;
                m3.startSize = new ParticleSystem.MinMaxCurve(0.012f, 0.02f);
                m3.maxParticles = 400; m3.simulationSpace = ParticleSystemSimulationSpace.World;
                var e3 = drips.emission; e3.rateOverTime = Mathf.Min(220f, ends.Count * 1.6f);
                var s3 = drips.shape; s3.shapeType = ParticleSystemShapeType.Mesh; s3.meshShapeType = ParticleSystemMeshShapeType.Edge; s3.mesh = mesh;
                var c3 = drips.collision; c3.enabled = true; c3.type = ParticleSystemCollisionType.Planes; c3.lifetimeLoss = 1f; c3.bounce = 0f;
                var dfloor = new GameObject("DripFloor").transform; dfloor.SetParent(dg.transform, false); dfloor.position = new Vector3(0, 0.03f, 0);
                c3.AddPlane(dfloor);
                c3.sendCollisionMessages = false;
                var r3 = dg.GetComponent<ParticleSystemRenderer>();
                r3.renderMode = ParticleSystemRenderMode.Stretch; r3.velocityScale = 0.05f; r3.lengthScale = 2f;
                r3.sharedMaterial = dripMat; NoShadows(r3);

                // small splash where a drip lands
                var dsg = new GameObject("DripSplash"); dsg.transform.SetParent(dg.transform, false);
                var ps4 = dsg.AddComponent<ParticleSystem>();
                var m4 = ps4.main; m4.startLifetime = 0.25f; m4.startSpeed = 0f; m4.startSize = new ParticleSystem.MinMaxCurve(0.06f, 0.11f);
                m4.maxParticles = 200; m4.simulationSpace = ParticleSystemSimulationSpace.World; m4.playOnAwake = false;
                var e4 = ps4.emission; e4.rateOverTime = 0f; e4.SetBursts(new[] { new ParticleSystem.Burst(0f, 1) });
                var s4 = ps4.shape; s4.enabled = false;
                var sz4 = ps4.sizeOverLifetime; sz4.enabled = true; sz4.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, 0.3f, 1, 1.5f));
                var ca4 = ps4.colorOverLifetime; ca4.enabled = true; ca4.color = g;
                var r4 = dsg.GetComponent<ParticleSystemRenderer>(); r4.renderMode = ParticleSystemRenderMode.HorizontalBillboard; r4.sharedMaterial = splashMat; NoShadows(r4);
                var subs = drips.subEmitters; subs.enabled = true;
                subs.AddSubEmitter(ps4, ParticleSystemSubEmitterType.Collision, ParticleSystemSubEmitterProperties.InheritNothing);
            }

            // ---- mist: a few huge, very faint puffs drifting around the camera (camera-faded, no depth texture)
            var mist = new GameObject("Mist"); mist.transform.SetParent(root.transform);
            if (followXZ != null) mist.AddComponent(followXZ);
            var ps5 = mist.AddComponent<ParticleSystem>();
            var m5 = ps5.main; m5.loop = true; m5.prewarm = true; m5.startLifetime = 22f; m5.startSpeed = new ParticleSystem.MinMaxCurve(0.05f, 0.2f);
            m5.startSize = new ParticleSystem.MinMaxCurve(5f, 9f); m5.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            m5.maxParticles = 14; m5.simulationSpace = ParticleSystemSimulationSpace.World;
            var e5 = ps5.emission; e5.rateOverTime = 0.6f;
            var s5 = ps5.shape; s5.shapeType = ParticleSystemShapeType.Box; s5.scale = new Vector3(26f, 1.5f, 26f);
            mist.transform.position = new Vector3(start.x, 2.4f, start.z);
            var ca5 = ps5.colorOverLifetime; ca5.enabled = true;
            var g5 = new Gradient(); g5.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, 0.25f), new GradientAlphaKey(1, 0.75f), new GradientAlphaKey(0, 1) });
            ca5.color = g5;
            var r5 = mist.GetComponent<ParticleSystemRenderer>(); r5.renderMode = ParticleSystemRenderMode.Billboard; r5.sharedMaterial = mistMat;
            r5.sortMode = ParticleSystemSortMode.Distance; r5.maxParticleSize = 2f; NoShadows(r5);

            // ---- quality scaling (rain/splash/drip/mist rates; mist + light cones off on Low)
            var aqType = Type.GetType("HollowHours.Rendering.AtmosphereQuality, Assembly-CSharp");
            if (aqType != null)
            {
                var aq = root.AddComponent(aqType);
                var so = new SerializedObject(aq);
                var scaled = so.FindProperty("scaled");
                var list = new List<ParticleSystem> { ps, ps2, ps5 }; if (drips) list.Add(drips);
                scaled.arraySize = list.Count;
                for (int i = 0; i < list.Count; i++) scaled.GetArrayElementAtIndex(i).objectReferenceValue = list[i];
                var hidden = so.FindProperty("hiddenOnLow");
                var hl = new List<GameObject> { mist }; if (lightCones) hl.Add(lightCones);
                hidden.arraySize = hl.Count;
                for (int i = 0; i < hl.Count; i++) hidden.GetArrayElementAtIndex(i).objectReferenceValue = hl[i];
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            Debug.Log($"[CityTest] atmosphere: drip lines={ends.Count}");
        }

        // =================================================================== bake
        [MenuItem("Hollow Hours/4. Bake Lighting")]
        public static void Bake()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var ls = Lightmapping.lightingSettings;
            if (Environment.GetEnvironmentVariable("HH_LIGHTMAPPER") == "gpu") ls.lightmapper = LightingSettings.Lightmapper.ProgressiveGPU;
            string q = (Environment.GetEnvironmentVariable("HH_BAKE_QUALITY") ?? "full").ToLowerInvariant();
            if (q == "draft") { ls.lightmapResolution = 3f; ls.indirectSampleCount = 64; ls.directSampleCount = 16; ls.environmentSampleCount = 32; }
            var t0 = DateTime.Now;
            bool ok = Lightmapping.Bake();
            Debug.Log($"[CityTest] bake ({q}) ok={ok} lightmapper={ls.lightmapper} took {(DateTime.Now - t0).TotalMinutes:F1} min, maps={LightmapSettings.lightmaps.Length}");
            long px = 0;
            foreach (var lm in LightmapSettings.lightmaps) if (lm.lightmapColor) px += (long)lm.lightmapColor.width * lm.lightmapColor.height;
            Debug.Log($"[CityTest] lightmap texels={px} (~{px * 2 / 1048576f:F1} MB colour+dir at ASTC-ish rates)");
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        // =================================================================== screenshots
        // (name, side offset, yaw, pitch, metres along the alley) — same poses as art/renders/unity/full_*.png
        static readonly (string name, float x, float yaw, float pitch, float along)[] Shots =
        {
            ("start", 0, 0, 2, 1.0f),
            ("mid", -0.8f, -18, 0, 18f),
            ("lookup", 0, 10, -28, 9f),
            ("reverse", 0, 180, 2, 44f),
            ("facadeR", -0.9f, 62, -14, 22f),
            ("facadeL", 0.9f, -62, -14, 30f),
        };

        [MenuItem("Hollow Hours/5. Screenshots")]
        public static void Screenshots()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var camGo = GameObject.Find("ScreenshotCamera");
            if (camGo == null) { Debug.LogError("[CityTest] ScreenshotCamera not found"); return; }
            var cam = camGo.GetComponent<Camera>();
            var ax = GameObject.Find("AX_start"); var bx = GameObject.Find("AX_end");
            Vector3 a0 = ax.transform.position, a1 = bx.transform.position; a0.y = a1.y = 0;
            var dir = (a1 - a0).normalized; var right = Vector3.Cross(Vector3.up, dir);
            var baseRot = Quaternion.LookRotation(dir, Vector3.up);
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "visuals"));
            Directory.CreateDirectory(outDir);
            string tag = Environment.GetEnvironmentVariable("HH_SHOT_TAG") ?? "v";
            Shader.SetGlobalFloat("_HH_Dryness", 0f); Shader.SetGlobalFloat("_HH_LowDetail", 0f);
            var oldPos = camGo.transform.position; var oldRot = camGo.transform.rotation;
            cam.enabled = true;
            foreach (var s in Shots)
            {
                camGo.transform.position = a0 + dir * s.along + right * s.x + Vector3.up * (0.1f + 1.62f);
                camGo.transform.rotation = baseRot * Quaternion.Euler(0, s.yaw, 0) * Quaternion.Euler(s.pitch, 0, 0);
                foreach (var ps in UnityEngine.Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
                {
                    if (ps.GetComponent("FollowXZ") != null)
                    {
                        var p = ps.transform.position; p.x = camGo.transform.position.x; p.z = camGo.transform.position.z; ps.transform.position = p;
                    }
                    if (ps.transform.parent == null || ps.transform.parent.GetComponent<ParticleSystem>() == null) ps.Simulate(ps.main.prewarm ? 8f : 1.5f, true, true);
                }
                int w = 1600, h = 900;
                // 8-bit sRGB target: URP tonemaps into it and ReadPixels yields display-ready bytes
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                cam.targetTexture = rt;
                cam.Render(); cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
                File.WriteAllBytes(Path.Combine(outDir, $"{tag}_{s.name}.png"), tex.EncodeToPNG());
                cam.targetTexture = null; RenderTexture.active = null;
                UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(tex);
            }
            cam.enabled = false;
            camGo.transform.position = oldPos; camGo.transform.rotation = oldRot;
            Debug.Log("[CityTest] screenshots -> " + outDir);
        }

        // =================================================================== android (lead makes release APKs)
        [MenuItem("Hollow Hours/6. Build Android APK")]
        public static void BuildAndroid()
        {
            PlayerSettings.companyName = "HollowHours";
            PlayerSettings.productName = "Hollow Hours";
            PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android, "com.hollowhours.citytest");
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true; PlayerSettings.allowedAutorotateToLandscapeRight = true;
            PlayerSettings.allowedAutorotateToPortrait = false; PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
            PlayerSettings.Android.optimizedFramePacing = true;
            if (!Application.isBatchMode && EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
            string outPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Builds", "HollowHours_CityTest.apk"));
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (scenes.Length == 0) scenes = new[] { ScenePath };
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes, locationPathName = outPath, target = BuildTarget.Android, options = BuildOptions.None
            });
            Debug.Log($"[CityTest] android build {report.summary.result} size={report.summary.totalSize / 1048576f:F1}MB -> {outPath}");
            if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded && Application.isBatchMode) EditorApplication.Exit(1);
        }

        /// Batch helper: compiles the HollowHours shaders for Android (Vulkan + GLES3) with representative keyword sets,
        /// without switching the build target. Logs every error; exits 1 in batch mode if any variant fails.
        public static void ValidateShaders()
        {
            var forwardSets = new[]
            {
                new string[0],
                new[] { "LIGHTMAP_ON", "DIRLIGHTMAP_COMBINED", "_MASKMAP", "_NORMALMAP", "_REFLECTION_PROBE_BLENDING", "_REFLECTION_PROBE_BOX_PROJECTION", "FOG_EXP2" },
                new[] { "LIGHTMAP_ON", "LIGHTMAP_BICUBIC_SAMPLING", "_EMISSION", "_MASKMAP", "_ADDITIONAL_LIGHTS", "FOG_EXP2" },
                new[] { "EVALUATE_SH_MIXED", "_NORMALMAP", "_MASKMAP", "_ADDITIONAL_LIGHTS", "_CLUSTER_LIGHT_LOOP", "_REFLECTION_PROBE_ATLAS", "FOG_EXP2" },
                new[] { "PROBE_VOLUMES_L1", "_MASKMAP", "_MAIN_LIGHT_SHADOWS", "_SHADOWS_SOFT", "LOD_FADE_CROSSFADE" },
            };
            var platforms = new[] { ShaderCompilerPlatform.Vulkan, ShaderCompilerPlatform.GLES3x };
            int errors = 0, compiled = 0;
            foreach (var name in new[] { "HollowHours/WetLit", "HollowHours/DecalMultiply", "HollowHours/LightCone", "HollowHours/WetReflection" })
            {
                var sh = Shader.Find(name);
                if (sh == null) { Debug.LogError("[CityTest] shader missing: " + name); errors++; continue; }
                foreach (var m in ShaderUtil.GetShaderMessages(sh))
                {
                    Debug.Log($"[CityTest] {name}: {m.severity} {m.message} (line {m.line}, {m.platform})");
                    if (m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error) errors++;
                }
                var data = ShaderUtil.GetShaderData(sh);
                for (int si = 0; si < data.SubshaderCount; si++)
                {
                    var sub = data.GetSubshader(si);
                    for (int pi = 0; pi < sub.PassCount; pi++)
                    {
                        var pass = sub.GetPass(pi);
                        var sets = pass.Name == "ForwardLit" ? forwardSets : new[] { new string[0] };
                        foreach (var plat in platforms)
                            foreach (var kw in sets)
                                foreach (var stage in new[] { ShaderType.Vertex, ShaderType.Fragment })
                                {
                                    if (stage == ShaderType.Vertex && !pass.HasShaderStage(ShaderType.Vertex)) continue;
                                    var res = pass.CompileVariant(stage, kw, plat, BuildTarget.Android);
                                    compiled++;
                                    if (!res.Success)
                                    {
                                        errors++;
                                        foreach (var msg in res.Messages)
                                            Debug.LogError($"[CityTest] {name} pass {pass.Name} {stage} {plat} [{string.Join(" ", kw)}]: {msg.message} (line {msg.line})");
                                    }
                                }
                    }
                }
            }
            Debug.Log($"[CityTest] shader validation (Android Vulkan+GLES3): variants compiled={compiled} errors={errors}");
            if (Application.isBatchMode && errors > 0) EditorApplication.Exit(1);
        }

        public static void BakeAndShoot() { Bake(); Screenshots(); }

        // kept for older scripts: everything except the APK
        public static void BuildBakeShoot() => BuildAll();
    }
}
