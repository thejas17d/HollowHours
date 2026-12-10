// Hollow Hours — Vending (Glass II) scene builder. Batchmode-safe and idempotent.
//   Unity -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.VendingBuilder.BuildAll
//   env HH_BAKE_QUALITY = draft (default here) | full | none
// Inputs (regenerable, see docs/trials/VENDING.md):
//   python -I tools/blender/build_vending_art.py            -> art/generated/vending/*.png|json
//   python -I tools/blender/build_vending_audio.py          -> art/generated/vending/audio/*.wav
//   blender -b --python tools/blender/build_vending.py -- --export   -> art/export/vending/Vending.fbx + _lights.json + _markers.json
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HollowHours.Core;
using HollowHours.Trials.Vending;
using Unity.AI.Navigation;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace HollowHours.EditorTools
{
    public static class VendingBuilder
    {
        const string Root = "Assets/HollowHours";
        const string ArtDir = Root + "/Art/Vending";
        const string GenDir = ArtDir + "/Generated";
        const string ModelDir = ArtDir + "/Models";
        const string AudioDir = ArtDir + "/Audio";
        const string MatDir = Root + "/Materials/Vending";
        const string SharedMatDir = Root + "/Materials";
        const string SceneDir = Root + "/Scenes/Vending";
        public const string ScenePath = Root + "/Scenes/Vending.unity";
        const string DefPath = Root + "/Data/Trials/glass_02_vending.asset";
        const string CfgPath = Root + "/Data/Trials/glass_02_vending_config.asset";
        const string FbxPath = ModelDir + "/Vending.fbx";
        static string RepoRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));

        static void Log(string m) => Debug.Log("[Vending] " + m);

        [MenuItem("Hollow Hours/Vending/Build All")]
        public static void BuildAll()
        {
            var t0 = DateTime.Now;
            SyncArt();
            BuildMaterials();
            ImportModel();
            var cfg = BuildConfig();
            BuildScene(cfg);
            BuildDefinition();
            AppendBuildScene();
            InjectNet();
            string q = (Environment.GetEnvironmentVariable("HH_BAKE_QUALITY") ?? "draft").ToLowerInvariant();
            if (q != "none") Bake(q);
            Screenshots();
            Log($"BuildAll done in {(DateTime.Now - t0).TotalMinutes:F1} min");
        }

        // ================================================================== art sync (art/ -> Assets)
        public static void SyncArt()
        {
            int n = 0;
            n += CopyDir(Path.Combine(RepoRoot, "art", "generated", "vending"), GenDir, "*.png");
            n += CopyDir(Path.Combine(RepoRoot, "art", "generated", "vending"), GenDir, "*.json");
            n += CopyDir(Path.Combine(RepoRoot, "art", "generated", "vending", "audio"), AudioDir, "*.wav");
            n += CopyDir(Path.Combine(RepoRoot, "art", "export", "vending"), ModelDir, "*.fbx");
            n += CopyDir(Path.Combine(RepoRoot, "art", "export", "vending"), ModelDir, "*.json");
            AssetDatabase.Refresh();
            Log($"synced {n} changed files into {ArtDir}");
        }

        static int CopyDir(string src, string dstAsset, string pattern)
        {
            if (!Directory.Exists(src)) { Log("WARNING missing " + src); return 0; }
            string dst = Path.Combine(RepoRoot, "Unity", dstAsset);
            Directory.CreateDirectory(dst);
            int n = 0;
            foreach (var f in Directory.GetFiles(src, pattern))
            {
                if (Path.GetFileName(f).Contains("preview")) continue;
                var to = Path.Combine(dst, Path.GetFileName(f));
                if (File.Exists(to) && new FileInfo(to).Length == new FileInfo(f).Length && File.GetLastWriteTimeUtc(to) >= File.GetLastWriteTimeUtc(f)) continue;
                File.Copy(f, to, true); n++;
            }
            return n;
        }

        // ================================================================== textures + materials
        enum TexKind { Color, Normal, Data, Lut, Ui }

        static void TexImport(string path, TexKind kind, int max)
        {
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) { Log("WARNING no texture " + path); return; }
            ti.textureType = kind == TexKind.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            if (kind != TexKind.Normal) ti.sRGBTexture = kind == TexKind.Color || kind == TexKind.Ui || kind == TexKind.Lut;
            ti.maxTextureSize = max;
            ti.alphaIsTransparency = kind == TexKind.Ui;
            ti.mipmapEnabled = kind != TexKind.Lut;
            ti.filterMode = kind == TexKind.Lut ? FilterMode.Point : FilterMode.Trilinear;
            ti.anisoLevel = kind == TexKind.Lut ? 0 : kind == TexKind.Ui ? 8 : 4;
            ti.textureCompression = kind == TexKind.Lut ? TextureImporterCompression.Uncompressed : TextureImporterCompression.CompressedHQ;
            ti.isReadable = false;
            var android = ti.GetPlatformTextureSettings("Android");
            android.overridden = true; android.maxTextureSize = max;
            android.format = kind == TexKind.Lut ? TextureImporterFormat.RGBA32 : kind == TexKind.Normal ? TextureImporterFormat.ASTC_5x5
                           : kind == TexKind.Ui ? TextureImporterFormat.ASTC_4x4 : TextureImporterFormat.ASTC_6x6;
            ti.SetPlatformTextureSettings(android);
            ti.SaveAndReimport();
        }

        static Texture2D Tex(string path, TexKind kind, int max) { TexImport(path, kind, max); return AssetDatabase.LoadAssetAtPath<Texture2D>(path); }

        static Material Mat(string name, Shader sh)
        {
            string p = $"{MatDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, p); }
            if (m.shader != sh) m.shader = sh;
            m.shaderKeywords = new string[0];
            return m;
        }

        static void Weather(Material m, float wet, float porosity, float grime, float rust, float puddles, float streaks)
        {
            m.SetFloat("_Wetness", wet); m.SetFloat("_Porosity", porosity); m.SetFloat("_WetSmoothness", 0.86f);
            m.SetFloat("_PuddleAmount", puddles); m.SetFloat("_PuddleScale", 5f);
            m.SetFloat("_RippleStrength", puddles > 0 ? 0.5f : 0f); m.SetFloat("_RippleScale", 1.6f);
            m.SetFloat("_StreakAmount", streaks);
            m.SetFloat("_GrimeAmount", grime); m.SetFloat("_GrimeScale", 3f);
            m.SetFloat("_GroundGrime", 0.5f); m.SetFloat("_GroundHeight", 0f);
            m.SetFloat("_RustAmount", rust); m.SetFloat("_VertexMasks", 1f);
            m.SetColor("_GrimeColor", new Color(0.5f, 0.47f, 0.42f, 1f)); m.SetColor("_RustColor", new Color(0.32f, 0.14f, 0.06f, 1f));
            m.SetTexture("_SurfaceMaps", AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Art/Generated/hh_surface.png"));
            m.SetTexture("_RippleMap", AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "/Art/Generated/hh_ripple.png"));
        }

        public static void BuildMaterials()
        {
            Directory.CreateDirectory(Path.Combine(RepoRoot, "Unity", MatDir));
            AssetDatabase.Refresh();
            var wet = Shader.Find("HollowHours/WetLit");
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            var unlit = Shader.Find("Universal Render Pipeline/Unlit");
            var particles = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            if (wet == null) throw new Exception("[Vending] HollowHours/WetLit not found");

            // tiled surfaces (CC0 Poly Haven textures already in the project, see docs/CREDITS.md)
            void Tiled(string name, string tex, Color tint, float wetness, float puddles, float grime, float smooth)
            {
                var m = Mat(name, wet);
                string dir = $"{Root}/Art/Textures/{tex}/";
                var mask = Directory.GetFiles(Path.Combine(RepoRoot, "Unity", dir), tex + "_mask_p*.png").Select(f => dir + Path.GetFileName(f)).FirstOrDefault();
                m.SetTexture("_BaseMap", Tex(dir + tex + "_diff.jpg", TexKind.Color, 1024));
                var n = Tex(dir + tex + "_nrm.jpg", TexKind.Normal, 1024);
                if (n != null) { m.SetTexture("_BumpMap", n); m.EnableKeyword("_NORMALMAP"); }
                if (mask != null) { m.SetTexture("_MaskMap", Tex(mask, TexKind.Data, 512)); m.EnableKeyword("_MASKMAP"); m.SetFloat("_Metallic", 1f); m.SetFloat("_Smoothness", 1f); }
                else { m.SetFloat("_Metallic", 0f); m.SetFloat("_Smoothness", smooth); }
                m.SetColor("_BaseColor", tint); m.SetColor("_EmissionColor", Color.black);
                m.SetFloat("_OcclusionStrength", 0.8f); m.SetFloat("_BumpScale", 1f);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                Weather(m, wetness, 1f, grime, 0f, puddles, 0.2f);
                EditorUtility.SetDirty(m);
            }
            Tiled("VND_floor", "square_tiled_wall", new Color(0.55f, 0.55f, 0.53f), 0.55f, 0.9f, 0.7f, 0.5f);
            Tiled("VND_wall", "rectangular_facade_tiles", new Color(0.86f, 0.84f, 0.78f), 0.2f, 0f, 0.8f, 0.6f);
            Tiled("VND_pillar", "square_tiled_wall", new Color(0.46f, 0.6f, 0.58f), 0.2f, 0f, 0.8f, 0.6f);
            Tiled("VND_concrete", "concrete_wall_008", new Color(0.7f, 0.7f, 0.68f), 0.6f, 0.3f, 0.9f, 0.3f);

            // generated atlas (brand headers, ads, signs, posters, shops) — emissive lightboxes light the bake
            {
                var m = Mat("VND_atlas", wet);
                m.SetTexture("_BaseMap", Tex(GenDir + "/vnd_atlas_diff.png", TexKind.Color, 2048));
                m.SetTexture("_EmissionMap", Tex(GenDir + "/vnd_atlas_emis.png", TexKind.Color, 1024));
                m.SetColor("_BaseColor", Color.white); m.SetColor("_EmissionColor", Color.white * 1.6f);
                m.SetFloat("_Metallic", 0f); m.SetFloat("_Smoothness", 0.62f); m.SetFloat("_EmissionGIScale", 1.4f);
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                Weather(m, 0.15f, 0.3f, 0.5f, 0f, 0f, 0.3f);
                EditorUtility.SetDirty(m);
            }
            // palette: one swatch texture for every plain-coloured part (machine bodies, trim, benches, bins...)
            {
                var m = Mat("VND_palette", wet);
                m.SetTexture("_BaseMap", Tex(GenDir + "/vnd_palette_diff.png", TexKind.Lut, 128));
                m.SetTexture("_MaskMap", Tex(GenDir + "/vnd_palette_mask.png", TexKind.Lut, 128));
                m.SetTexture("_EmissionMap", Tex(GenDir + "/vnd_palette_emis.png", TexKind.Lut, 128));
                m.SetColor("_BaseColor", Color.white); m.SetColor("_EmissionColor", Color.white);
                m.SetFloat("_Metallic", 1f); m.SetFloat("_Smoothness", 1f); m.SetFloat("_OcclusionStrength", 1f);
                m.EnableKeyword("_MASKMAP"); m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                Weather(m, 0.2f, 1f, 0.7f, 1f, 0f, 0.4f);
                EditorUtility.SetDirty(m);
            }
            // product displays (runtime mesh): unlit, alpha-clipped, a touch over 1 so bloom catches the lit buttons
            {
                var m = Mat("VND_display", unlit);
                m.SetTexture("_BaseMap", Tex(GenDir + "/vnd_products.png", TexKind.Ui, 2048));
                m.SetColor("_BaseColor", Color.white);
                m.SetFloat("_AlphaClip", 1f); m.SetFloat("_Cutoff", 0.5f); m.EnableKeyword("_ALPHATEST_ON");
                m.SetFloat("_Cull", (float)CullMode.Back);
                m.renderQueue = (int)RenderQueue.AlphaTest;
                EditorUtility.SetDirty(m);
            }
            // cans (runtime mesh)
            {
                var m = Mat("VND_can", lit);
                m.SetTexture("_BaseMap", Tex(GenDir + "/vnd_wraps.png", TexKind.Color, 1024));
                m.SetColor("_BaseColor", Color.white);
                m.SetFloat("_Metallic", 0.55f); m.SetFloat("_Smoothness", 0.72f);
                EditorUtility.SetDirty(m);
            }
            // gas
            {
                const string mist = Root + "/Art/FX/mist.png";
                var m = Mat("VND_gas", particles);
                m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(mist));
                m.SetColor("_BaseColor", new Color(0.82f, 0.95f, 0.45f, 0.55f));
                m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 0);
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.SetOverrideTag("RenderType", "Transparent");
                m.SetFloat("_CameraFadingEnabled", 1); m.SetFloat("_CameraNearFadeDistance", 0.3f); m.SetFloat("_CameraFarFadeDistance", 1.6f);
                m.SetVector("_CameraFadeParams", new Vector4(0.3f, 1f / 1.3f, 0, 0)); m.EnableKeyword("_FADING_ON");
                m.renderQueue = (int)RenderQueue.Transparent;
                EditorUtility.SetDirty(m);
            }
            foreach (var a in Directory.GetFiles(Path.Combine(RepoRoot, "Unity", AudioDir), "*.wav"))
            {
                var ai = AssetImporter.GetAtPath(AudioDir + "/" + Path.GetFileName(a)) as AudioImporter;
                if (ai == null) continue;
                var s = ai.defaultSampleSettings;
                bool longClip = a.Contains("ambience") || a.Contains("rain") || a.Contains("hum") || a.Contains("fan");
                s.loadType = longClip ? AudioClipLoadType.CompressedInMemory : AudioClipLoadType.DecompressOnLoad;
                s.compressionFormat = AudioCompressionFormat.Vorbis; s.quality = 0.6f;
                ai.defaultSampleSettings = s; ai.forceToMono = !a.Contains("ambience");
                ai.SaveAndReimport();
            }
            AssetDatabase.SaveAssets();
            Log("materials built");
        }

        public static void ImportModel()
        {
            var mi = AssetImporter.GetAtPath(FbxPath) as ModelImporter;
            if (mi == null) throw new Exception("[Vending] FBX not found: " + FbxPath + " (run tools/blender/build_vending.py -- --export)");
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.generateSecondaryUV = true; mi.secondaryUVHardAngle = 88f;
            mi.secondaryUVMarginMethod = ModelImporterSecondaryUVMarginMethod.Manual; mi.secondaryUVPackMargin = 8f;
            mi.importNormals = ModelImporterNormals.Calculate; mi.normalSmoothingAngle = 50f;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false; mi.importBlendShapes = false;
            mi.isReadable = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;   // vertex colours carry the weather masks
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
            mi.SaveAndReimport();
            var missing = new List<string>(); int mapped = 0;
            foreach (var em in AssetDatabase.LoadAllAssetsAtPath(FbxPath).OfType<Material>().Select(m => m.name).Distinct().ToList())
            {
                var target = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{em}.mat") ?? AssetDatabase.LoadAssetAtPath<Material>($"{SharedMatDir}/{em}.mat");
                if (target != null) { mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), em), target); mapped++; }
                else missing.Add(em);
            }
            mi.SaveAndReimport();
            Log($"model imported, {mapped} materials remapped" + (missing.Count > 0 ? ", NO MATERIAL for: " + string.Join(",", missing) : ""));
        }

        static VendingConfig BuildConfig()
        {
            var c = AssetDatabase.LoadAssetAtPath<VendingConfig>(CfgPath);
            if (c == null) { c = ScriptableObject.CreateInstance<VendingConfig>(); AssetDatabase.CreateAsset(c, CfgPath); AssetDatabase.SaveAssets(); }
            return c;
        }

        // ================================================================== scene
        static Transform Find(Transform[] all, string n) => all.FirstOrDefault(t => t.name == n);

        static Quaternion Facing(Transform[] all, string name)
        {
            var a = Find(all, name); var f = Find(all, name + "_f");
            if (a == null || f == null) return Quaternion.identity;
            var d = f.position - a.position; d.y = 0;
            return d.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(d.normalized, Vector3.up) : Quaternion.identity;
        }

        static Vector4 UV(Dictionary<string, object> json, string key)
        {
            if (!json.TryGetValue(key, out var raw)) { Log("WARNING atlas key missing " + key); return Vector4.zero; }
            var r = ((List<object>)((Dictionary<string, object>)raw)["rect"]).Select(Convert.ToSingle).ToArray();
            return new Vector4(r[0], r[1], r[2], r[3]);
        }

        public static void BuildScene(VendingConfig cfg)
        {
            Directory.CreateDirectory(Path.Combine(RepoRoot, "Unity", SceneDir));
            AssetDatabase.Refresh();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Shader.SetGlobalFloat("_HH_Dryness", 0f); Shader.SetGlobalFloat("_HH_LowDetail", 0f);

            var model = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(FbxPath));
            model.name = "VendingRoom";
            var all = model.GetComponentsInChildren<Transform>(true);

            // ---- lights from the Blender registry (all baked)
            var lightsJson = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(RepoRoot, "Unity", ModelDir, "Vending_lights.json")));
            var lightRoot = new GameObject("Lights").transform;
            int nLights = 0;
            foreach (var t in all)
            {
                if (!t.name.StartsWith("LT_") || !lightsJson.TryGetValue(t.name, out var raw)) continue;
                var d = (Dictionary<string, object>)raw;
                string kind = (string)d["kind"];
                var col = ((List<object>)d["color"]).Select(Convert.ToSingle).ToArray();
                float power = Convert.ToSingle(d["power"]), range = Convert.ToSingle(d["range"]);
                var go = new GameObject(t.name + "_" + kind);
                go.transform.SetParent(lightRoot); go.transform.position = t.position;
                var l = go.AddComponent<Light>();
                l.color = new Color(col[0], col[1], col[2]);
                l.lightmapBakeType = LightmapBakeType.Baked; l.shadows = LightShadows.Soft; l.range = range * 1.4f;
                switch (kind)
                {
                    case "spot":
                        l.type = LightType.Spot; l.spotAngle = d["spot"] == null ? 100 : Convert.ToSingle(d["spot"]); l.innerSpotAngle = l.spotAngle * 0.4f;
                        go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward); l.intensity = power / 45f; l.range = range;
                        break;
                    case "area":
                        l.type = LightType.Rectangle; l.areaSize = new Vector2(1.2f, 0.3f);
                        go.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward); l.intensity = power / 12f;
                        break;
                    default:
                        l.type = LightType.Point; l.intensity = power / 14f; if (power < 10) l.shadows = LightShadows.None;
                        break;
                }
                nLights++;
            }

            // ---- renderers: static, GI, colliders
            Renderer flicker = null; var lamps = new List<Renderer>(); Transform shutter = null;
            Bounds room = new Bounds(Vector3.zero, Vector3.zero); bool haveRoom = false;
            foreach (var mr in model.GetComponentsInChildren<MeshRenderer>(true))
            {
                var go = mr.gameObject; string n = go.name;
                var flags = StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic | StaticEditorFlags.ContributeGI | StaticEditorFlags.NavigationStatic;
                mr.shadowCastingMode = ShadowCastingMode.On; mr.receiveGI = ReceiveGI.Lightmaps;
                if (n.StartsWith("Decals") || n.StartsWith("LightCones"))
                {
                    flags = StaticEditorFlags.BatchingStatic;
                    mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false; mr.receiveGI = ReceiveGI.LightProbes;
                    mr.lightProbeUsage = LightProbeUsage.Off; mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                }
                else if (n == "Shutter")
                {
                    flags = 0; shutter = go.transform; mr.receiveGI = ReceiveGI.LightProbes;
                }
                else
                {
                    float scale = n == "Ceiling" ? 0.5f : n == "Stairs" ? 0.6f : n.StartsWith("Machine_") ? 1.4f : 1f;
                    var so = new SerializedObject(mr); so.FindProperty("m_ScaleInLightmap").floatValue = scale; so.ApplyModifiedPropertiesWithoutUndo();
                }
                if (n == "Lit") { lamps.Add(mr); mr.shadowCastingMode = ShadowCastingMode.Off; }
                if (n == "LampFlicker") { flicker = mr; mr.shadowCastingMode = ShadowCastingMode.Off; }
                if (n == "Floor") { room = mr.bounds; haveRoom = true; }
                GameObjectUtility.SetStaticEditorFlags(go, flags);
                if (n == "Room" || n == "Floor" || n == "Stairs" || n == "Props" || n == "Shutter" || n.StartsWith("Machine_"))
                {
                    var mc = go.GetComponent<MeshCollider>() ?? go.AddComponent<MeshCollider>();
                    mc.sharedMesh = go.GetComponent<MeshFilter>().sharedMesh;
                }
            }
            if (!haveRoom) room = new Bounds(Vector3.up * 1.6f, new Vector3(16, 3.3f, 14));

            // ---- markers -> gameplay hierarchy
            var markers = new GameObject("Markers").transform;
            var machinesRoot = new GameObject("Machines").transform; machinesRoot.SetParent(markers);
            var machines = new VendingMachine[9];
            for (int k = 0; k < 9; k++)
            {
                var src = Find(all, "VM_" + k);
                if (src == null) { Log($"WARNING marker VM_{k} missing"); continue; }
                var go = new GameObject("VM_" + k);
                go.transform.SetParent(machinesRoot);
                go.transform.SetPositionAndRotation(src.position, Facing(all, "VM_" + k));
                machines[k] = go.AddComponent<VendingMachine>(); machines[k].index = k;
                // sanity: _r must be on the player's right = -transform.right
                var r = Find(all, $"VM_{k}_r");
                if (r != null && Vector3.Dot(r.position - src.position, -go.transform.right) < 0) Log($"WARNING VM_{k}: player-right axis flipped (check the FBX axis conversion)");
            }
            var spawnRoot = new GameObject("PlayerSpawns").transform;
            var spawns = new List<Transform>();
            for (int i = 0; i < 6; i++)
            {
                var src = Find(all, "SP_" + i);
                var sp = new GameObject("SP_" + i).transform; sp.SetParent(spawnRoot);
                sp.SetPositionAndRotation((src != null ? src.position : room.center) + Vector3.up * 0.05f, Facing(all, "SP_" + i));
                spawns.Add(sp);
            }
            Transform Marker(string name)
            {
                var src = Find(all, name);
                if (src == null) { Log("WARNING marker missing " + name); return null; }
                var t = new GameObject(name).transform; t.SetParent(markers);
                t.SetPositionAndRotation(src.position, Facing(all, name));
                return t;
            }
            var vent = Marker("VENT"); var exit = Marker("EXIT"); var board = Marker("BOARD"); var street = Marker("STREET");

            // ---- world component (all peers)
            var worldGo = new GameObject("VendingWorld");
            var w = worldGo.AddComponent<VendingWorld>();
            w.machines = machines; w.vent = vent; w.exit = exit; w.board = board; w.street = street; w.shutter = shutter; w.spawns = spawns.ToArray();
            w.displayMat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/VND_display.mat");
            w.canMat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/VND_can.mat");
            w.gasMat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/VND_gas.mat");
            w.productsTex = AssetDatabase.LoadAssetAtPath<Texture2D>(GenDir + "/vnd_products.png");
            var pj = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(RepoRoot, "Unity", GenDir, "vnd_products.json")));
            var wj = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(RepoRoot, "Unity", GenDir, "vnd_wraps.json")));
            w.canUV = Enumerable.Range(0, 17).Select(i => UV(pj, $"can_{i:00}")).ToArray();
            w.starterUV = UV(pj, "can_starter"); w.dummyUV = UV(pj, "can_dummy"); w.soldUV = UV(pj, "tag_sold");
            var tags = new List<Vector4>();
            foreach (var temp in new[] { "cold", "hot" }) foreach (var price in new[] { 100, 200, 300 }) foreach (var on in new[] { "off", "on" }) tags.Add(UV(pj, $"tag_{temp}_{price}_{on}"));
            w.tagUV = tags.ToArray();
            w.plateUV = Enumerable.Range(1, 9).Select(i => UV(pj, "plate_" + i)).ToArray();
            w.wrapUV = Enumerable.Range(0, 17).Select(i => UV(wj, $"wrap_{i:00}")).ToArray();
            w.wrapStarterUV = UV(wj, "wrap_starter");
            w.lampRenderers = lamps.ToArray(); w.flickerLamp = flicker;
            AudioClip A(string n) => AssetDatabase.LoadAssetAtPath<AudioClip>($"{AudioDir}/vnd_{n}.wav");
            w.clunk = A("clunk"); w.coin = A("coin"); w.beep = A("beep"); w.hiss = A("hiss"); w.fan = A("fan"); w.chime = A("chime");
            w.shutterClip = A("shutter"); w.hum = A("hum"); w.ambience = A("ambience"); w.rain = A("rain"); w.cough = A("cough");

            // ---- the trial: an in-scene placed NetworkObject (no network prefab list entry needed)
            var trialGo = new GameObject("VendingTrial");
            trialGo.AddComponent<NetworkObject>();
            var trial = trialGo.AddComponent<VendingTrial>();
            trial.config = cfg; trial.world = w;

            // ---- environment
            RenderSettings.skybox = null; RenderSettings.sun = null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.05f, 0.055f, 0.06f);
            RenderSettings.ambientEquatorColor = new Color(0.035f, 0.035f, 0.035f);
            RenderSettings.ambientGroundColor = new Color(0.015f, 0.015f, 0.016f);
            RenderSettings.fog = true; RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.018f; RenderSettings.fogColor = new Color(0.05f, 0.06f, 0.065f);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom; RenderSettings.reflectionIntensity = 1f;

            var rp = new GameObject("ReflectionProbe").AddComponent<ReflectionProbe>();
            rp.transform.position = room.center + Vector3.up * 0.2f;
            rp.mode = ReflectionProbeMode.Baked; rp.boxProjection = true; rp.size = room.size + new Vector3(0.2f, 3.6f, 0.2f);
            rp.resolution = 256; rp.hdr = true; rp.importance = 1;
            var lpg = new GameObject("LightProbes").AddComponent<LightProbeGroup>();
            var probes = new List<Vector3>();
            for (float x = room.min.x + 0.6f; x <= room.max.x - 0.5f; x += 2f)
                for (float z = room.min.z + 0.6f; z <= room.max.z - 0.5f; z += 2f)
                    foreach (float y in new[] { 0.35f, 1.5f, 2.8f }) probes.Add(new Vector3(x, room.min.y + y, z));
            if (exit != null) for (int i = 1; i <= 4; i++) probes.Add(exit.position - exit.forward * i * 1.4f + Vector3.up * (0.8f + i * 0.7f));
            lpg.probePositions = probes.ToArray();

            // ---- post: main volume + blackout volume (weight driven at runtime)
            var vol = new GameObject("PostVolume").AddComponent<Volume>(); vol.isGlobal = true;
            vol.sharedProfile = Profile("Vending_Post", p =>
            {
                var bloom = p.Add<Bloom>(true); bloom.threshold.value = 0.9f; bloom.intensity.value = 0.9f; bloom.scatter.value = 0.65f;
                p.Add<Tonemapping>(true).mode.value = TonemappingMode.ACES;
                var ca = p.Add<ColorAdjustments>(true); ca.postExposure.value = 0.75f; ca.contrast.value = 14f; ca.saturation.value = 4f; ca.colorFilter.value = new Color(0.97f, 1f, 0.99f);
                var vig = p.Add<Vignette>(true); vig.intensity.value = 0.34f; vig.smoothness.value = 0.45f;
                var g = p.Add<FilmGrain>(true); g.type.value = FilmGrainLookup.Thin1; g.intensity.value = 0.2f;
                p.Add<WhiteBalance>(true).temperature.value = -4f;
            });
            var bo = new GameObject("BlackoutVolume").AddComponent<Volume>(); bo.isGlobal = true; bo.priority = 10; bo.weight = 0f;
            bo.sharedProfile = Profile("Vending_Blackout", p =>
            {
                var ca = p.Add<ColorAdjustments>(true); ca.postExposure.value = -3.4f; ca.saturation.value = -50f; ca.colorFilter.value = new Color(0.8f, 0.85f, 1f);
                var vig = p.Add<Vignette>(true); vig.intensity.value = 0.5f;
            });
            w.blackoutVolume = bo;

            BuildAtmosphere(all, street, exit);

            // ---- NavMesh (bot paths; also future AI)
            var navGo = new GameObject("NavMesh");
            var surf = navGo.AddComponent<NavMeshSurface>();
            surf.collectObjects = CollectObjects.All; surf.useGeometry = UnityEngine.AI.NavMeshCollectGeometry.PhysicsColliders;
            surf.BuildNavMesh();
            string navPath = SceneDir + "/Vending_NavMesh.asset";
            AssetDatabase.DeleteAsset(navPath);
            if (surf.navMeshData != null) AssetDatabase.CreateAsset(surf.navMeshData, navPath);

            // ---- screenshot camera: disabled, EditorOnly, not MainCamera
            var camGo = new GameObject("ScreenshotCamera") { tag = "EditorOnly" };
            var cam = camGo.AddComponent<Camera>(); cam.fieldOfView = 60f; cam.nearClipPlane = 0.05f; cam.farClipPlane = 80f; cam.allowHDR = true;
            var acd = cam.GetUniversalAdditionalCameraData(); acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            cam.enabled = false;

            // ---- lighting settings (draft / full set at bake time)
            string lsPath = SceneDir + "/Vending_Lighting.lighting";
            AssetDatabase.DeleteAsset(lsPath);
            var ls = new LightingSettings
            {
                bakedGI = true, realtimeGI = false, lightmapper = LightingSettings.Lightmapper.ProgressiveCPU,
                lightmapResolution = 12f, lightmapPadding = 4, lightmapMaxSize = 2048,
                directionalityMode = LightmapsMode.CombinedDirectional, ao = true, aoMaxDistance = 0.8f,
                directSampleCount = 32, indirectSampleCount = 160, environmentSampleCount = 32, maxBounces = 3,
                filteringMode = LightingSettings.FilterMode.Auto, indirectScale = 1.2f,
                lightmapCompression = LightmapCompression.NormalQuality, mixedBakeMode = MixedLightingMode.IndirectOnly,
            };
            AssetDatabase.CreateAsset(ls, lsPath);
            Lightmapping.lightingSettings = ls;

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            FixInSceneHash(trialGo);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            LogBudget(model);
            Log($"scene built: lights={nLights} probes={probes.Count} room={room.size} machines={machines.Count(m => m != null)} nav={(surf.navMeshData != null)}");
        }

        static VolumeProfile Profile(string name, Action<VolumeProfile> fill)
        {
            string path = $"{SceneDir}/{name}.asset";
            AssetDatabase.DeleteAsset(path);
            var p = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(p, path);
            fill(p);
            foreach (var c in p.components) AssetDatabase.AddObjectToAsset(c, p);
            EditorUtility.SetDirty(p);
            return p;
        }

        /// <summary>NGO assigns in-scene GlobalObjectIdHash in NetworkObject.OnValidate; make sure it ran for this batch-saved scene.</summary>
        static void FixInSceneHash(GameObject go)
        {
            var no = go.GetComponent<NetworkObject>();
            typeof(NetworkObject).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.Invoke(no, null);
            EditorUtility.SetDirty(no);
            var h = typeof(NetworkObject).GetField("GlobalObjectIdHash", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(no);
            Log($"VendingTrial in-scene GlobalObjectIdHash={h}");
            if (h is uint u && u == 0) Debug.LogError("[Vending] in-scene NetworkObject has GlobalObjectIdHash 0");
        }

        static Material SharedFx(string name) => AssetDatabase.LoadAssetAtPath<Material>($"{SharedMatDir}/{name}.mat");

        static void BuildAtmosphere(Transform[] all, Transform street, Transform exit)
        {
            var root = new GameObject("Atmosphere").transform;
            var drip = SharedFx("FX_Drip"); var rainMat = SharedFx("FX_RainStreak"); var mistMat = SharedFx("FX_Mist"); var splashMat = SharedFx("FX_RainSplash");
            // drips through the missing ceiling panels and at the top of the stairs
            int n = 0;
            foreach (var a in all.Where(t => t.name.StartsWith("DR_") && t.name.EndsWith("a")))
            {
                var b = all.FirstOrDefault(t => t.name == a.name.Substring(0, a.name.Length - 1) + "b");
                if (b == null) continue;
                var go = new GameObject("Drip_" + n++); go.transform.SetParent(root);
                go.transform.position = (a.position + b.position) * 0.5f;
                var along = b.position - a.position;
                go.transform.rotation = Quaternion.LookRotation(along.normalized, Vector3.up);
                var ps = go.AddComponent<ParticleSystem>();
                var main = ps.main; main.startLifetime = 1.1f; main.startSpeed = 0f; main.gravityModifier = 1f;
                main.startSize3D = true; main.startSizeX = new ParticleSystem.MinMaxCurve(0.012f, 0.02f); main.startSizeY = new ParticleSystem.MinMaxCurve(0.05f, 0.09f); main.startSizeZ = 1f;
                main.maxParticles = 30; main.simulationSpace = ParticleSystemSimulationSpace.World; main.prewarm = true;
                var em = ps.emission; em.rateOverTime = Mathf.Clamp(along.magnitude * 3f, 1.5f, 6f);
                var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(0.02f, 0.02f, along.magnitude);
                var col = ps.collision; col.enabled = true; col.type = ParticleSystemCollisionType.World; col.mode = ParticleSystemCollisionMode.Collision3D; col.lifetimeLoss = 1f; col.quality = ParticleSystemCollisionQuality.Low;
                var r = go.GetComponent<ParticleSystemRenderer>(); r.sharedMaterial = drip; r.renderMode = ParticleSystemRenderMode.Billboard;
                r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            }
            // rain falling into the stairwell from the street
            if (street != null)
            {
                var go = new GameObject("StairRain"); go.transform.SetParent(root); go.transform.position = street.position;
                var ps = go.AddComponent<ParticleSystem>();
                var main = ps.main; main.startLifetime = 1.2f; main.startSpeed = 0f; main.gravityModifier = 0f; main.maxParticles = 500; main.prewarm = true;
                main.startSize3D = true; main.startSizeX = 0.012f; main.startSizeY = 0.35f; main.startSizeZ = 1f; main.simulationSpace = ParticleSystemSimulationSpace.World;
                var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World; vel.y = -7.5f; vel.x = 0.4f; vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);
                var em = ps.emission; em.rateOverTime = 320;
                var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(4.5f, 0.2f, 6f);
                var col = ps.collision; col.enabled = true; col.type = ParticleSystemCollisionType.World; col.mode = ParticleSystemCollisionMode.Collision3D; col.lifetimeLoss = 1f; col.quality = ParticleSystemCollisionQuality.Low;
                var r = go.GetComponent<ParticleSystemRenderer>(); r.sharedMaterial = rainMat; r.renderMode = ParticleSystemRenderMode.Stretch; r.velocityScale = 0.02f; r.lengthScale = 1f;
                r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            }
            // low mist in the room
            if (mistMat != null && exit != null)
            {
                var go = new GameObject("Mist"); go.transform.SetParent(root); go.transform.position = exit.position + exit.forward * 6f + Vector3.up * 0.4f;
                var ps = go.AddComponent<ParticleSystem>();
                var main = ps.main; main.startLifetime = 14f; main.startSpeed = 0.05f; main.startSize = new ParticleSystem.MinMaxCurve(3f, 5f); main.maxParticles = 24; main.prewarm = true;
                main.startColor = new Color(1, 1, 1, 0.5f); main.simulationSpace = ParticleSystemSimulationSpace.World;
                var em = ps.emission; em.rateOverTime = 1.6f;
                var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(13f, 0.5f, 11f);
                var r = go.GetComponent<ParticleSystemRenderer>(); r.sharedMaterial = mistMat; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            }
        }

        static void LogBudget(GameObject model)
        {
            long tris = 0; int mats = 0;
            var per = new List<string>();
            foreach (var mf in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                long t = 0; for (int s = 0; s < mf.sharedMesh.subMeshCount; s++) t += mf.sharedMesh.GetIndexCount(s) / 3;
                tris += t; mats += mf.GetComponent<MeshRenderer>().sharedMaterials.Length;
                per.Add($"{mf.name}={t}");
            }
            Log($"BUDGET room tris={tris} drawsByMaterialSlot={mats} :: {string.Join(" ", per)}");
        }

        // ================================================================== trial definition + build list + net
        public static void BuildDefinition()
        {
            var d = AssetDatabase.LoadAssetAtPath<TrialDefinition>(DefPath);
            if (d == null) { d = ScriptableObject.CreateInstance<TrialDefinition>(); AssetDatabase.CreateAsset(d, DefPath); }
            d.Id = VendingTrial.Id; d.House = House.Glass; d.Rank = 2;
            d.TitleJP = "自販機"; d.TitleEN = "Vending";
            d.BlurbEN = "Nine machines, a handful of coins, an order to fill. The clue for each can is printed on the one before it. A wrong can leaks gas.";
            d.BlurbJP = "九台の自販機と、わずかな硬貨。次の一本の手がかりは、買った缶に書いてある。間違えればガスが漏れる。";
            d.ScenePath = ScenePath; d.MinPlayers = 1; d.MaxPlayers = 6; d.StoryPath = true; d.StoryOrder = 3; d.RevivesPerPlayer = 1;
            var card = AssetDatabase.LoadAssetAtPath<Texture2D>(ArtDir + "/Generated/vnd_card.png");
            if (card != null) d.CardArt = card;
            EditorUtility.SetDirty(d);
            AssetDatabase.SaveAssets();
            Log("trial definition " + DefPath);
        }

        static void AppendBuildScene()
        {
            if (!EditorBuildSettings.scenes.Any(s => s.path == ScenePath))
                EditorBuildSettings.scenes = EditorBuildSettings.scenes.Append(new EditorBuildSettingsScene(ScenePath, true)).ToArray();
        }

        static void InjectNet()
        {
            // the loop owner's entry point adds SceneNet + DevAutoStart (trial = null: ours is in-scene); then refresh the registry
            if (!NetBuilder.InjectSceneNet(ScenePath, null)) Log("WARNING InjectSceneNet failed (run NetBuilder.BuildAll first)");
            try { NetBuilder.RefreshTrialRegistry(); } catch (Exception e) { Log("WARNING trial registry refresh: " + e.Message); }
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var t = UnityEngine.Object.FindAnyObjectByType<VendingTrial>();
            if (t != null) FixInSceneHash(t.gameObject);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        // ================================================================== bake + screenshots
        [MenuItem("Hollow Hours/Vending/Bake (draft)")]
        public static void BakeDraft() => Bake("draft");

        public static void Bake(string q)
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var ls = Lightmapping.lightingSettings;
            if (q == "draft")
            {
                ls.lightmapResolution = 4f; ls.directSampleCount = 16; ls.indirectSampleCount = 64; ls.environmentSampleCount = 16; ls.maxBounces = 2;
                ls.lightmapMaxSize = 1024;
            }
            var t0 = DateTime.Now;
            bool ok = Lightmapping.Bake();
            Log($"bake ({q}) ok={ok} took {(DateTime.Now - t0).TotalMinutes:F1} min, maps={LightmapSettings.lightmaps.Length}");
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        [MenuItem("Hollow Hours/Vending/Screenshots")]
        public static void Screenshots()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var world = UnityEngine.Object.FindAnyObjectByType<VendingWorld>();
            var camGo = GameObject.Find("ScreenshotCamera");
            if (world == null || camGo == null) { Debug.LogError("[Vending] world/camera missing"); return; }
            var pz = VendingGenerator.Generate(1001, 2);
            world.EditorPreview(pz);
            var cam = camGo.GetComponent<Camera>();
            var exit = world.exit; var ms = world.machines;
            Vector3 into = exit != null ? exit.forward : Vector3.forward;
            Vector3 entry = exit != null ? exit.position + into * 1.4f : Vector3.zero;
            var shots = new List<(string, Vector3, Vector3)>
            {
                ("entry", entry + Vector3.up * 1.62f, entry + into * 8f + Vector3.up * 1.2f),
                ("rowA", ms[1].P(0, 1.6f, 3.2f) - ms[1].PlayerRight * 1.2f, ms[1].P(0.4f, 1.05f, 0f)),
                ("rowB", ms[4].P(0, 1.6f, 4.4f), ms[4].P(0, 1.2f, 0f)),
                ("machine", ms[4].P(-0.1f, 1.45f, 1.05f), ms[4].P(-0.1f, 1.18f, 0f)),
                ("rowC", ms[7].P(0, 1.6f, 3.2f) + ms[7].PlayerRight * 1.0f, ms[7].P(-0.3f, 1.05f, 0f)),
                ("back", ms[4].P(1.2f, 2.3f, 2.2f), entry + Vector3.up * 1.0f),
                ("vent", world.vent != null ? world.vent.position + world.vent.forward * 1.6f + Vector3.up * 0.4f : entry, world.vent != null ? world.vent.position : entry),
            };
            string outDir = Path.Combine(RepoRoot, "art", "renders", "vending");
            Directory.CreateDirectory(outDir);
            cam.enabled = true;
            foreach (var ps in UnityEngine.Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None)) ps.Simulate(3f, true, true);
            foreach (var (name, pos, look) in shots)
            {
                camGo.transform.position = pos;
                camGo.transform.rotation = Quaternion.LookRotation(look - pos, Vector3.up);
                Capture(cam, Path.Combine(outDir, $"u_{name}.png"), 1600, 900);
            }
            cam.enabled = false;
            Log("screenshots -> " + outDir);
            EditorSceneManager.OpenScene(ScenePath); // drop the unsaved preview displays
        }

        static void Capture(Camera cam, string path, int w, int h)
        {
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            cam.targetTexture = rt;
            cam.Render(); cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0); tex.Apply();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            cam.targetTexture = null; RenderTexture.active = null;
            UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(tex);
        }

        // ================================================================== Windows test player for tools/vending_smoke.py
        public static string SmokeDir => Environment.GetEnvironmentVariable("HH_SMOKE_DIR") ?? "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/vending/winbuild";

        public static void BuildWindowsBot()
        {
            Environment.SetEnvironmentVariable("HH_SMOKE_DIR", SmokeDir);
            AppendBuildScene();
            NetBuilder.BuildWindowsSmoke();
        }
    }
}
