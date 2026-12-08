// Hollow Hours — City Test builder.
// Builds the rainy Tokyo alley scene from the Blender export, bakes lighting, takes screenshots
// and makes the Android build. Everything is callable from the menu or from batch mode:
//   Unity.exe -batchmode -projectPath <p> -executeMethod HollowHours.EditorTools.CityTestBuilder.BuildScene -quit
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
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
        const string ScenePath = "Assets/HollowHours/Scenes/CityTest_Alley01.unity";
        const string FbxPath = Art + "/Models/Alley01.fbx";

        // ------------------------------------------------------------------ materials.json (tiny parser)
        [Serializable] class MatDef
        {
            public string name, tex, atlas, gen, alpha_tex;
            public bool streak;
            public float tile = 2, wet, rough = 0.5f, metal, emit_strength = 1, alpha = 1;
            public float[] color, emit, tint;
        }

        static List<MatDef> LoadMatDefs()
        {
            var json = File.ReadAllText(Art + "/materials.json");
            var defs = new List<MatDef>();
            // materials.json is a flat object of objects: "M_x": {...}. Use MiniJSON-style manual split.
            var root = (Dictionary<string, object>)MiniJson.Parse(json);
            foreach (var kv in root)
            {
                if (kv.Key.StartsWith("_")) continue;
                var d = (Dictionary<string, object>)kv.Value;
                var m = new MatDef { name = kv.Key };
                object v;
                if (d.TryGetValue("tex", out v)) m.tex = (string)v;
                if (d.TryGetValue("atlas", out v)) m.atlas = (string)v;
                if (d.TryGetValue("gen", out v)) m.gen = (string)v;
                if (d.TryGetValue("alpha_tex", out v)) m.alpha_tex = (string)v;
                if (d.TryGetValue("streak", out v)) m.streak = (bool)v;
                if (d.TryGetValue("tile", out v)) m.tile = Convert.ToSingle(v);
                if (d.TryGetValue("wet", out v)) m.wet = Convert.ToSingle(v);
                if (d.TryGetValue("rough", out v)) m.rough = Convert.ToSingle(v);
                if (d.TryGetValue("metal", out v)) m.metal = Convert.ToSingle(v);
                if (d.TryGetValue("emit_strength", out v)) m.emit_strength = Convert.ToSingle(v);
                if (d.TryGetValue("alpha", out v)) m.alpha = Convert.ToSingle(v);
                if (d.TryGetValue("color", out v)) m.color = ((List<object>)v).Select(Convert.ToSingle).ToArray();
                if (d.TryGetValue("emit", out v)) m.emit = ((List<object>)v).Select(Convert.ToSingle).ToArray();
                if (d.TryGetValue("tint", out v)) m.tint = ((List<object>)v).Select(Convert.ToSingle).ToArray();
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

        static void SetTextureImport(string path, bool normal = false, bool linear = false, int maxSize = 2048, bool alphaIsTransparency = false)
        {
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) return;
            bool dirty = false;
            var type = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (ti.textureType != type) { ti.textureType = type; dirty = true; }
            if (ti.sRGBTexture == linear && !normal) { ti.sRGBTexture = !linear; dirty = true; }
            if (ti.maxTextureSize != maxSize) { ti.maxTextureSize = maxSize; dirty = true; }
            if (ti.alphaIsTransparency != alphaIsTransparency) { ti.alphaIsTransparency = alphaIsTransparency; dirty = true; }
            if (ti.mipmapEnabled == false) { ti.mipmapEnabled = true; dirty = true; }
            var android = ti.GetPlatformTextureSettings("Android");
            if (!android.overridden || android.format != TextureImporterFormat.ASTC_6x6 || android.maxTextureSize != maxSize)
            {
                android.overridden = true;
                android.maxTextureSize = maxSize;
                android.format = TextureImporterFormat.ASTC_6x6;
                ti.SetPlatformTextureSettings(android);
                dirty = true;
            }
            if (ti.anisoLevel != 4) { ti.anisoLevel = 4; dirty = true; }
            if (dirty) ti.SaveAndReimport();
        }

        static Color C(float[] a, float k = 1f) => a == null ? Color.white : new Color(a[0] * k, a[1] * k, a[2] * k, 1);

        [MenuItem("Hollow Hours/1. Build Materials")]
        public static void BuildMaterials()
        {
            Directory.CreateDirectory(MatDir);
            AssetDatabase.Refresh(); // make sure the new folder is known to the AssetDatabase before CreateAsset
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            foreach (var d in LoadMatDefs())
            {
                string p = $"{MatDir}/{d.name}.mat";
                if (d.streak) { BuildStreakMaterial(p); continue; }
                var m = AssetDatabase.LoadAssetAtPath<Material>(p);
                if (m == null) { m = new Material(lit); AssetDatabase.CreateAsset(m, p); }
                m.shader = lit;
                m.SetFloat("_WorkflowMode", 1);
                m.SetFloat("_Metallic", d.metal);
                m.SetFloat("_Smoothness", 1f - d.rough);
                m.SetColor("_BaseColor", Color.white);
                m.DisableKeyword("_NORMALMAP"); m.DisableKeyword("_METALLICSPECGLOSSMAP"); m.DisableKeyword("_OCCLUSIONMAP"); m.DisableKeyword("_EMISSION");
                m.SetTexture("_BaseMap", null); m.SetTexture("_BumpMap", null); m.SetTexture("_MetallicGlossMap", null); m.SetTexture("_OcclusionMap", null); m.SetTexture("_EmissionMap", null);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;

                if (!string.IsNullOrEmpty(d.tex))
                {
                    string dir = $"{Art}/Textures/{d.tex}/";
                    string diff = dir + d.tex + "_diff.jpg", nrm = dir + d.tex + "_nrm.jpg", mask = dir + $"{d.tex}_mask_w{(int)(d.wet * 100)}.png";
                    SetTextureImport(diff, maxSize: 1024);
                    SetTextureImport(nrm, normal: true, maxSize: 1024);
                    SetTextureImport(mask, linear: true, maxSize: 1024);
                    m.SetTexture("_BaseMap", LoadAsset<Texture2D>(diff));
                    var nt = LoadAsset<Texture2D>(nrm);
                    if (nt) { m.SetTexture("_BumpMap", nt); m.SetFloat("_BumpScale", 1f); m.EnableKeyword("_NORMALMAP"); }
                    var mt = LoadAsset<Texture2D>(mask);
                    if (mt)
                    {
                        m.SetTexture("_MetallicGlossMap", mt); m.EnableKeyword("_METALLICSPECGLOSSMAP");
                        m.SetFloat("_Smoothness", 1f);
                        m.SetTexture("_OcclusionMap", mt); m.SetFloat("_OcclusionStrength", 0.8f); m.EnableKeyword("_OCCLUSIONMAP");
                    }
                    float dark = 1f - 0.45f * d.wet;
                    var tint = d.tint != null ? C(d.tint) : Color.white;
                    m.SetColor("_BaseColor", new Color(tint.r * dark, tint.g * dark, tint.b * dark, 1));
                }
                else if (!string.IsNullOrEmpty(d.atlas) || !string.IsNullOrEmpty(d.gen))
                {
                    string key = d.atlas ?? d.gen;
                    string diff = $"{Art}/Generated/{key}_diff.png", emis = $"{Art}/Generated/{key}_emis.png";
                    SetTextureImport(diff, maxSize: key == "signs_atlas" ? 4096 : 1024);
                    SetTextureImport(emis, maxSize: key == "signs_atlas" ? 2048 : 1024);
                    m.SetTexture("_BaseMap", LoadAsset<Texture2D>(diff));
                    m.SetTexture("_EmissionMap", LoadAsset<Texture2D>(emis));
                    m.SetColor("_EmissionColor", Color.white * d.emit_strength);
                    m.EnableKeyword("_EMISSION");
                    m.globalIlluminationFlags = key == "signs_atlas" ? MaterialGlobalIlluminationFlags.BakedEmissive : MaterialGlobalIlluminationFlags.None; // None = emits but not baked (EmissiveIsBlack would make URP's ValidateMaterial strip _EMISSION)
                    m.SetFloat("_Smoothness", 1f - d.rough);
                }
                else
                {
                    m.SetColor("_BaseColor", C(d.color));
                    if (d.emit != null)
                    {
                        m.SetColor("_EmissionColor", C(d.emit) * d.emit_strength);
                        m.EnableKeyword("_EMISSION");
                        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                    }
                }

                bool transparent = d.alpha < 1f || !string.IsNullOrEmpty(d.alpha_tex);
                if (!string.IsNullOrEmpty(d.alpha_tex))
                {
                    string ap = $"{Art}/Generated/{d.alpha_tex}.png";
                    SetTextureImport(ap, maxSize: 1024, alphaIsTransparency: true);
                    m.SetTexture("_BaseMap", LoadAsset<Texture2D>(ap));
                    m.SetColor("_BaseColor", C(d.color));
                }
                SetTransparent(m, transparent, d.alpha);
                EditorUtility.SetDirty(m);
            }
            AssetDatabase.SaveAssets();
            Debug.Log("[CityTest] materials built");
        }

        // Fake wet-street reflection streaks: additive, tinted by the mesh vertex colour (URP has no SSR on mobile).
        static void BuildStreakMaterial(string path)
        {
            var sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, path); }
            m.shader = sh;
            string tp = Art + "/FX/neon_streak.png";
            SetTextureImport(tp, maxSize: 256, alphaIsTransparency: true);
            m.SetTexture("_BaseMap", LoadAsset<Texture2D>(tp));
            m.SetColor("_BaseColor", Color.white);
            m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 2); // additive
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.One);
            m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.renderQueue = (int)RenderQueue.Transparent - 10;
            m.SetShaderPassEnabled("ShadowCaster", false);
            EditorUtility.SetDirty(m);
        }

        // ------------------------------------------------------------------ URP asset tuned for the Pixel 10a (Mali-G715), 30 fps
        [MenuItem("Hollow Hours/0. Configure URP for mobile")]
        public static void ConfigureURP()
        {
            var assets = AssetDatabase.FindAssets("t:UniversalRenderPipelineAsset")
                .Select(g => AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(a => a != null && AssetDatabase.GetAssetPath(a).StartsWith("Assets/")).ToList();
            foreach (var a in assets)
            {
                var so = new SerializedObject(a);
                void Set(string prop, Action<SerializedProperty> f)
                {
                    var sp = so.FindProperty(prop);
                    if (sp == null) Debug.LogWarning($"[CityTest] URP asset has no {prop}"); else f(sp);
                }
                Set("m_SupportsHDR", sp => sp.boolValue = true);
                Set("m_MSAA", sp => sp.intValue = 4);
                Set("m_RenderScale", sp => sp.floatValue = 0.8f);
                Set("m_UseSRPBatcher", sp => sp.boolValue = true);
                Set("m_AdditionalLightsRenderingMode", sp => sp.intValue = 0); // all lights are baked
                Set("m_ReflectionProbeBlending", sp => sp.boolValue = true);
                Set("m_ReflectionProbeBoxProjection", sp => sp.boolValue = true);
                Set("m_SupportsCameraDepthTexture", sp => sp.boolValue = false);
                Set("m_SupportsCameraOpaqueTexture", sp => sp.boolValue = false);
                Set("m_MainLightShadowsSupported", sp => sp.boolValue = false);
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(a);
                Debug.Log("[CityTest] URP asset tuned: " + AssetDatabase.GetAssetPath(a));
            }
            // HDR-capable lightmap encoding so neon GI is not clamped (internal API in 6.x -> reflection)
            var mi = typeof(PlayerSettings).GetMethod("SetLightmapEncodingQualityForPlatformGroup",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (mi != null)
            {
                var enumType = mi.GetParameters()[1].ParameterType;
                foreach (var g in new[] { BuildTargetGroup.Android, BuildTargetGroup.Standalone })
                    mi.Invoke(null, new object[] { g, Enum.Parse(enumType, "Normal") });
                Debug.Log("[CityTest] lightmap encoding -> Normal (RGBM)");
            }
            else Debug.LogWarning("[CityTest] could not set lightmap encoding (API not found)");
            AssetDatabase.SaveAssets();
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
                var c = m.GetColor("_BaseColor"); if (alpha < 1f) c.a = alpha; m.SetColor("_BaseColor", c);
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

        // ------------------------------------------------------------------ model import
        [MenuItem("Hollow Hours/2. Import Alley Model")]
        public static void ImportModel()
        {
            var mi = AssetImporter.GetAtPath(FbxPath) as ModelImporter;
            if (mi == null) { Debug.LogError("[CityTest] FBX not found " + FbxPath); return; }
            mi.globalScale = 1f;
            mi.useFileScale = true;
            mi.generateSecondaryUV = true;
            mi.secondaryUVHardAngle = 88f;
            mi.secondaryUVMarginMethod = ModelImporterSecondaryUVMarginMethod.Manual; // new imports default to Calculate, which ignores secondaryUVPackMargin
            mi.secondaryUVPackMargin = 8f;
            mi.importNormals = ModelImporterNormals.Calculate;
            mi.normalSmoothingAngle = 60f;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false;
            mi.isReadable = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
            mi.SaveAndReimport();
            mi.SearchAndRemapMaterials(ModelImporterMaterialName.BasedOnMaterialName, ModelImporterMaterialSearch.Everywhere);
            mi.SaveAndReimport();
            Debug.Log("[CityTest] model imported");
        }

        // ------------------------------------------------------------------ scene
        [MenuItem("Hollow Hours/3. Build Scene")]
        public static void BuildScene()
        {
            AssetDatabase.Refresh();
            ConfigureURP();
            BuildMaterials();
            ImportModel();
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            AssetDatabase.Refresh(); // Scenes folder must be known before CreateAsset(profile/lighting) below
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath);
            var city = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            city.name = "Alley01";
            var lightsJson = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(Art + "/Models/Alley01_lights.json"));

            var lightRoot = new GameObject("Lights").transform;
            int nLights = 0;
            foreach (Transform t in city.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.StartsWith("LT_") && lightsJson.TryGetValue(t.name, out var raw))
                {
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
            }

            foreach (var mr in city.GetComponentsInChildren<MeshRenderer>(true))
            {
                var go = mr.gameObject;
                var flags = StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.ContributeGI;
                GameObjectUtility.SetStaticEditorFlags(go, flags);
                mr.shadowCastingMode = ShadowCastingMode.On;
                if (go.name.StartsWith("Skyline") || go.name.StartsWith("Wires") || go.name.StartsWith("Puddles") || go.name.StartsWith("NeonStreaks"))
                {
                    mr.receiveGI = ReceiveGI.LightProbes;
                    if (go.name.StartsWith("Skyline")) GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic);
                    if (go.name.StartsWith("Puddles") || go.name.StartsWith("NeonStreaks")) { mr.shadowCastingMode = ShadowCastingMode.Off; GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic); }
                }
                else
                {
                    mr.receiveGI = ReceiveGI.Lightmaps;
                    float scale = go.name.StartsWith("Ground") ? 1.5f : go.name.StartsWith("Props") ? 1.2f : 1f;
                    if (go.name.StartsWith("Bldg_F") || go.name.StartsWith("Bldg_N")) scale = 0.4f;
                    var so = new SerializedObject(mr);
                    so.FindProperty("m_ScaleInLightmap").floatValue = scale;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                if (go.name.StartsWith("Ground") || go.name.StartsWith("Bldg_"))
                {
                    var mc = go.AddComponent<MeshCollider>();
                    mc.sharedMesh = go.GetComponent<MeshFilter>().sharedMesh;
                }
            }

            // ---- environment
            var skyMat = new Material(Shader.Find("Skybox/Procedural"));
            skyMat.SetFloat("_SunSize", 0f); skyMat.SetFloat("_AtmosphereThickness", 0.35f);
            skyMat.SetColor("_SkyTint", new Color(0.25f, 0.22f, 0.3f)); skyMat.SetColor("_GroundColor", new Color(0.02f, 0.02f, 0.025f));
            skyMat.SetFloat("_Exposure", 0.05f);
            AssetDatabase.CreateAsset(skyMat, MatDir + "/Sky_Night.mat");
            RenderSettings.skybox = skyMat;
            RenderSettings.sun = null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.05f, 0.052f, 0.07f);
            RenderSettings.ambientEquatorColor = new Color(0.03f, 0.028f, 0.03f);
            RenderSettings.ambientGroundColor = new Color(0.01f, 0.01f, 0.012f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.03f;
            RenderSettings.fogColor = new Color(0.045f, 0.045f, 0.06f);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 1f;

            // a faint moonlight so silhouettes read (baked)
            var moon = new GameObject("Moon").AddComponent<Light>();
            moon.type = LightType.Directional; moon.color = new Color(0.55f, 0.62f, 0.85f); moon.intensity = 0.04f;
            moon.transform.rotation = Quaternion.Euler(55, 30, 0); moon.lightmapBakeType = LightmapBakeType.Baked; moon.shadows = LightShadows.Soft;

            // ---- reflection probes (box projected) and light probes along the alley.
            // Alley runs along Unity -Z or +Z depending on FBX axis conversion: derive from bounds.
            var b = new Bounds(city.transform.position, Vector3.zero);
            var ground = city.GetComponentsInChildren<MeshRenderer>().FirstOrDefault(r => r.name.StartsWith("Ground"));
            Vector3 a0, a1; // alley start / end at ground centre line
            {
                // alley = LT positions of street lamps lie along it; use Street/Props bounds instead
                var props = city.GetComponentsInChildren<MeshRenderer>().First(r => r.name.StartsWith("Props")).bounds;
                bool alongZ = props.size.z > props.size.x;
                a0 = alongZ ? new Vector3(0, 0, props.min.z) : new Vector3(props.min.x, 0, 0);
                a1 = alongZ ? new Vector3(0, 0, props.max.z) : new Vector3(props.max.x, 0, 0);
                a0.x = alongZ ? props.center.x : a0.x; a1.x = alongZ ? props.center.x : a1.x;
                a0.z = alongZ ? a0.z : props.center.z; a1.z = alongZ ? a1.z : props.center.z;
            }
            var dir = (a1 - a0).normalized;
            float len = (a1 - a0).magnitude;
            var side = Vector3.Cross(Vector3.up, dir);
            var probeRoot = new GameObject("ReflectionProbes").transform;
            for (float s = -4; s <= len + 4; s += 7f)
            {
                var p = new GameObject("RP").AddComponent<ReflectionProbe>();
                p.transform.SetParent(probeRoot);
                p.transform.position = a0 + dir * s + Vector3.up * 1.6f;
                p.mode = ReflectionProbeMode.Baked;
                p.boxProjection = true;
                p.size = dir * 9f + side * 4.2f + Vector3.up * 14f;
                p.size = new Vector3(Mathf.Abs(p.size.x), 14f, Mathf.Abs(p.size.z));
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
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, "Assets/HollowHours/Scenes/CityTest_Post.asset");
            var bloom = profile.Add<Bloom>(true); bloom.threshold.value = 0.85f; bloom.intensity.value = 1.1f; bloom.scatter.value = 0.72f; bloom.highQualityFiltering.value = false;
            var tone = profile.Add<Tonemapping>(true); tone.mode.value = TonemappingMode.ACES;
            var ca = profile.Add<ColorAdjustments>(true); ca.postExposure.value = 0.9f; ca.contrast.value = 12f; ca.saturation.value = 8f; ca.colorFilter.value = new Color(0.97f, 0.98f, 1.0f);
            var vig = profile.Add<Vignette>(true); vig.intensity.value = 0.32f; vig.smoothness.value = 0.45f;
            var grain = profile.Add<FilmGrain>(true); grain.type.value = FilmGrainLookup.Thin1; grain.intensity.value = 0.18f;
            var wb = profile.Add<WhiteBalance>(true); wb.temperature.value = -6f;
            var lgg = profile.Add<LiftGammaGain>(true); lgg.lift.value = new Vector4(0.98f, 1.0f, 1.04f, 0.0f);
            // VolumeProfile.Add only creates in-memory components; they must be stored as sub-assets of the
            // profile or they are lost (null entries) when the asset is saved/reloaded.
            foreach (var comp in profile.components) AssetDatabase.AddObjectToAsset(comp, profile);
            EditorUtility.SetDirty(profile);
            vol.sharedProfile = profile;

            // ---- player
            var player = new GameObject("Player");
            player.transform.position = a0 + dir * 1.0f + Vector3.up * 0.1f;
            player.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
            var cc = player.AddComponent<CharacterController>(); cc.height = 1.7f; cc.radius = 0.28f; cc.center = new Vector3(0, 0.85f, 0);
            var camGo = new GameObject("MainCamera"); camGo.tag = "MainCamera";
            camGo.transform.SetParent(player.transform, false);
            camGo.transform.localPosition = new Vector3(0, 1.62f, 0);
            var cam = camGo.AddComponent<Camera>(); cam.fieldOfView = 62f; cam.nearClipPlane = 0.08f; cam.farClipPlane = 260f;
            cam.allowHDR = true;
            // get-or-add (AddComponent<UniversalAdditionalCameraData> returns null if URP already added one)
            var acd = cam.GetUniversalAdditionalCameraData(); acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            camGo.AddComponent<AudioListener>();
            var ctl = player.AddComponent(Type.GetType("HollowHours.MobileFirstPersonController, Assembly-CSharp"));
            var hud = new GameObject("PerfHUD"); hud.AddComponent(Type.GetType("HollowHours.PerfHUD, Assembly-CSharp"));

            // ---- rain
            BuildRain(camGo.transform);

            // ---- lighting settings
            var ls = new LightingSettings
            {
                bakedGI = true, realtimeGI = false,
                // Intel UHD is below the GPU lightmapper's requirements -> CPU (8 threads). HH_LIGHTMAPPER=gpu to try GPU.
                lightmapper = LightingSettings.Lightmapper.ProgressiveCPU,
                lightmapResolution = 10f, lightmapPadding = 4, lightmapMaxSize = 2048,
                directionalityMode = LightmapsMode.CombinedDirectional,
                ao = true, aoMaxDistance = 1.2f,
                directSampleCount = 32, indirectSampleCount = 128, environmentSampleCount = 64,
                maxBounces = 2, filteringMode = LightingSettings.FilterMode.Auto,
                lightmapCompression = LightmapCompression.NormalQuality,
                mixedBakeMode = MixedLightingMode.IndirectOnly,
            };
            AssetDatabase.CreateAsset(ls, "Assets/HollowHours/Scenes/CityTest_Lighting.lighting");
            Lightmapping.lightingSettings = ls;

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets(); // SaveScene does not write dirty assets (volume profile + its sub-assets)
            var list = EditorBuildSettings.scenes.Where(s => s.path != ScenePath).ToList();
            list.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = list.ToArray();
            Debug.Log($"[CityTest] scene built: lights={nLights} probes={pos.Count} alley len={len:F1} dir={dir}");
        }

        static void BuildRain(Transform cam)
        {
            var streakTex = LoadAsset<Texture2D>(Art + "/FX/rain_streak.png");
            var splashTex = LoadAsset<Texture2D>(Art + "/FX/rain_splash.png");
            SetTextureImport(Art + "/FX/rain_streak.png", maxSize: 128, alphaIsTransparency: true);
            SetTextureImport(Art + "/FX/rain_splash.png", maxSize: 64, alphaIsTransparency: true);
            var pShader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            Material MakeFx(string name, Texture2D tex, Color col)
            {
                var m = new Material(pShader);
                m.SetTexture("_BaseMap", tex); m.SetColor("_BaseColor", col);
                m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 0);
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
                AssetDatabase.CreateAsset(m, $"{MatDir}/{name}.mat");
                return m;
            }
            var rainMat = MakeFx("FX_RainStreak", streakTex, new Color(0.75f, 0.8f, 0.9f, 0.32f));
            var splashMat = MakeFx("FX_RainSplash", splashTex, new Color(0.8f, 0.85f, 0.95f, 0.45f));

            var rain = new GameObject("Rain");
            rain.AddComponent(Type.GetType("HollowHours.FollowXZ, Assembly-CSharp"));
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
            sh.position = Vector3.zero;
            rain.transform.position = cam.position + Vector3.up * 12f;
            rain.transform.rotation = Quaternion.Euler(90f, 0, 0); // emit downward (box +Z = down after rotation)
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(-0.6f, -0.3f); vel.y = new ParticleSystem.MinMaxCurve(0f, 0f); vel.z = new ParticleSystem.MinMaxCurve(0.1f, 0.3f);
            var col = ps.collision; col.enabled = true; col.type = ParticleSystemCollisionType.Planes; col.lifetimeLoss = 1f; col.bounce = 0f;
            var floor = new GameObject("RainFloor").transform; floor.SetParent(rain.transform, false);
            floor.position = new Vector3(0, 0.0f, 0); floor.rotation = Quaternion.identity;
            col.AddPlane(floor);
            var r = rain.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch; r.velocityScale = 0.035f; r.lengthScale = 1.2f;
            r.sharedMaterial = rainMat; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;

            // splashes: separate cheap emitter on the ground plane around the camera
            var spl = new GameObject("RainSplashes");
            spl.AddComponent(Type.GetType("HollowHours.FollowXZ, Assembly-CSharp"));
            var ps2 = spl.AddComponent<ParticleSystem>();
            var m2 = ps2.main; m2.startLifetime = 0.28f; m2.startSpeed = 0f; m2.startSize = new ParticleSystem.MinMaxCurve(0.04f, 0.09f);
            m2.maxParticles = 800; m2.simulationSpace = ParticleSystemSimulationSpace.World;
            var e2 = ps2.emission; e2.rateOverTime = 700f;
            var s2 = ps2.shape; s2.shapeType = ParticleSystemShapeType.Box; s2.scale = new Vector3(12f, 12f, 0.01f);
            spl.transform.position = new Vector3(cam.position.x, 0.02f, cam.position.z);
            spl.transform.rotation = Quaternion.Euler(90, 0, 0);
            var sz = ps2.sizeOverLifetime; sz.enabled = true; sz.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, 0.3f, 1, 1.6f));
            var ca2 = ps2.colorOverLifetime; ca2.enabled = true;
            var g = new Gradient(); g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
            ca2.color = g;
            var r2 = spl.GetComponent<ParticleSystemRenderer>(); r2.renderMode = ParticleSystemRenderMode.HorizontalBillboard; r2.sharedMaterial = splashMat;
            r2.shadowCastingMode = ShadowCastingMode.Off; r2.receiveShadows = false;
        }

        // ------------------------------------------------------------------ bake
        [MenuItem("Hollow Hours/4. Bake Lighting")]
        public static void Bake()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var ls = Lightmapping.lightingSettings;
            string lm = Environment.GetEnvironmentVariable("HH_LIGHTMAPPER");
            if (lm == "gpu") ls.lightmapper = LightingSettings.Lightmapper.ProgressiveGPU;
            string q = Environment.GetEnvironmentVariable("HH_BAKE_QUALITY");
            if (q == "draft") { ls.lightmapResolution = 3f; ls.indirectSampleCount = 64; ls.directSampleCount = 16; }
            var t0 = DateTime.Now;
            bool ok = Lightmapping.Bake();
            Debug.Log($"[CityTest] bake ok={ok} lightmapper={ls.lightmapper} took {(DateTime.Now - t0).TotalMinutes:F1} min, maps={LightmapSettings.lightmaps.Length}");
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        // ------------------------------------------------------------------ screenshots
        static readonly (string name, Vector3 offset, float yaw, float pitch, float along)[] Shots =
        {
            ("start", Vector3.zero, 0, 2, 1.0f),
            ("mid", new Vector3(-0.8f, 0, 0), -18, 0, 18f),
            ("lookup", Vector3.zero, 10, -28, 9f),
            ("reverse", Vector3.zero, 180, 2, 44f),
        };

        [MenuItem("Hollow Hours/5. Screenshots")]
        public static void Screenshots()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var cam = Camera.main;
            var player = cam.transform.parent;
            var startPos = player.position; var startRot = player.rotation;
            var fwd = startRot * Vector3.forward; var right = startRot * Vector3.right;
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "unity"));
            Directory.CreateDirectory(outDir);
            string tag = Environment.GetEnvironmentVariable("HH_SHOT_TAG") ?? "u";
            foreach (var s in Shots)
            {
                player.position = startPos + fwd * (s.along - 1f) + right * s.offset.x;
                player.rotation = startRot * Quaternion.Euler(0, s.yaw, 0);
                cam.transform.localRotation = Quaternion.Euler(s.pitch, 0, 0);
                // warm up particles for this pose
                foreach (var ps in UnityEngine.Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
                {
                    var f = ps.GetComponent("FollowXZ") as MonoBehaviour;
                    var p = ps.transform.position; p.x = cam.transform.position.x; p.z = cam.transform.position.z; ps.transform.position = p;
                    ps.Simulate(1.5f, true, true);
                }
                int w = 1600, h = 900;
                // 8-bit sRGB target: URP tonemaps into it and ReadPixels then yields display-ready bytes
                // (reading a linear float HDR target into RGB24 gives dark, un-gamma'd PNGs in Linear color space).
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
            player.position = startPos; player.rotation = startRot; cam.transform.localRotation = Quaternion.identity;
            Debug.Log("[CityTest] screenshots -> " + outDir);
        }

        // ------------------------------------------------------------------ android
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
            // Not available in batch mode (pass -buildTarget Android on the command line instead).
            if (!Application.isBatchMode && EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
            string outPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Builds", "HollowHours_CityTest.apk"));
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath }, locationPathName = outPath, target = BuildTarget.Android, options = BuildOptions.None
            });
            Debug.Log($"[CityTest] android build {report.summary.result} size={report.summary.totalSize / 1048576f:F1}MB -> {outPath}");
            if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded && Application.isBatchMode) EditorApplication.Exit(1);
        }

        public static void BakeAndShoot()
        {
            Bake();
            Screenshots();
        }

        // batch convenience: everything except the APK
        public static void BuildBakeShoot()
        {
            BuildScene();
            Bake();
            Screenshots();
        }
    }
}
