// Hollow Hours — Last Train builder (owner: train).
// Builds Scenes/LastTrain.unity from the Blender exports (tools/blender/build_train.py, train_world.py; copied into
// Art/Train by tools/blender/train_pack.py): materials, the 6-car train (markers, colliders, doors, LCDs, baked interior
// lights, reflection probe per car, light probes), the scrolling world kit (pooled by WorldScroller), rain, sparks,
// audio, post Volume, lighting settings, then bakes (HH_BAKE_QUALITY = draft | full (default) | none) and writes
// screenshots to art/renders/train/.
//   Unity.exe -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.LastTrainBuilder.BuildAll
// Scene contract: no player, no enabled MainCamera; TrainWorld component; Train/Car_1..6 with Markers; PlayerSpawns/SP_0..5.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HollowHours.World;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace HollowHours.EditorTools
{
    public static class LastTrainBuilder
    {
        const string Art = "Assets/HollowHours/Art/Train";
        const string ModelDir = Art + "/Models", TexDir = Art + "/Textures", AudioDir = Art + "/Audio";
        const string MatDir = "Assets/HollowHours/Materials/Train";
        const string WorldMatDir = MatDir + "/World";
        const string SharedMatDir = "Assets/HollowHours/Materials";
        const string SharedArt = "Assets/HollowHours/Art";
        const string SceneDir = "Assets/HollowHours/Scenes";
        const string ScenePath = SceneDir + "/LastTrain.unity";
        const string TrainFbx = ModelDir + "/Train.fbx", WorldFbx = ModelDir + "/TrainWorld.fbx";
        const string FontPath = "Assets/HollowHours/UI/Fonts/NotoSansJP SDF.asset";
        const float CarPitch = 20.5f;
        const string Tag = "[LastTrain]";

        // =================================================================== entry points
        public static void BuildAll()
        {
            BuildScene();
            string q = (Environment.GetEnvironmentVariable("HH_BAKE_QUALITY") ?? "full").ToLowerInvariant();
            if (q != "none" && q != "skip") Bake();
            Screenshots();
        }

        [MenuItem("Hollow Hours/Last Train/Build Scene")]
        public static void BuildScene()
        {
            AssetDatabase.Refresh();
            Directory.CreateDirectory(MatDir); Directory.CreateDirectory(WorldMatDir); Directory.CreateDirectory(SceneDir);
            AssetDatabase.Refresh();
            BuildMaterials();
            ImportModel(TrainFbx, true);
            ImportModel(WorldFbx, false);
            ImportAudio();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var layout = O(MiniJson.Parse(File.ReadAllText(ModelDir + "/train_layout.json")));
            var trainPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(TrainFbx);
            var worldPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(WorldFbx);
            if (trainPrefab == null || worldPrefab == null) throw new Exception($"{Tag} FBX missing (run tools/blender/train_pack.py)");
            CheckAxes(trainPrefab);

            // ---------------------------------------------------------------- train
            var tw = new GameObject("TrainWorld").AddComponent<TrainWorld>();
            var train = new GameObject("Train").transform;
            var cars = new Transform[6];
            var lcds = new List<TrainLCD>(); var doors = new List<TrainDoor>(); var probes = new List<ReflectionProbe>();
            var lightProbePos = new List<Vector3>();
            var carsJ = O(layout["cars"]);
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath) ?? TMP_Settings.defaultFontAsset;
            if (font == null) Debug.LogWarning($"{Tag} no TMP font asset ({FontPath}); LCD text will not render");
            int nLights = 0;
            for (int n = 1; n <= 6; n++)
            {
                var cj = O(carsJ[n.ToString()]);
                var car = new GameObject("Car_" + n).transform;
                car.SetParent(train, false);
                car.localPosition = new Vector3(0, 0, -(n - 1) * CarPitch);
                cars[n - 1] = car;

                var body = CloneMesh(trainPrefab, S(cj["body"]), car, "Body");
                body.localPosition = V3(cj["bodyOffset"]);
                body.localRotation = Quaternion.Euler(0, F(cj["bodyRotY"]), 0);
                CloneMesh(trainPrefab, S(cj["extras"]), car, "Extras");
                foreach (var r in car.GetComponentsInChildren<MeshRenderer>())
                {
                    GameObjectUtility.SetStaticEditorFlags(r.gameObject, StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic);
                    r.receiveGI = ReceiveGI.Lightmaps;
                    r.shadowCastingMode = ShadowCastingMode.On; r.receiveShadows = false;
                    r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                }

                // markers (exact spec coordinates, car-local)
                var mk = new GameObject("Markers").transform; mk.SetParent(car, false);
                foreach (var mo in L(cj["markers"]))
                {
                    var m = O(mo);
                    var t = new GameObject(S(m["name"])).transform; t.SetParent(mk, false);
                    t.localPosition = V3(m["pos"]);
                    var up = m.ContainsKey("up") ? V3(m["up"]) : Vector3.up;
                    t.localRotation = Quaternion.LookRotation(V3(m["fwd"]), up);
                }

                // colliders (floor, seats, walls...) — under the car so the player motor rides detached cars
                var colRoot = new GameObject("Colliders").transform; colRoot.SetParent(car, false);
                foreach (var co in L(cj["colliders"]))
                {
                    var a = L(co);
                    var bc = colRoot.gameObject.AddComponent<BoxCollider>();
                    bc.center = new Vector3(F(a[0]), F(a[1]), F(a[2]));
                    bc.size = new Vector3(F(a[3]), F(a[4]), F(a[5]));
                }

                // baked interior lights
                var lr = new GameObject("Lights").transform; lr.SetParent(car, false);
                foreach (var lo in L(cj["lights"]))
                {
                    var l = O(lo);
                    var lg = new GameObject("L_" + S(l["kind"])); lg.transform.SetParent(lr, false);
                    lg.transform.localPosition = V3(l["pos"]);
                    var light = lg.AddComponent<Light>();
                    light.color = C3(l["color"]);
                    light.lightmapBakeType = LightmapBakeType.Baked;
                    light.shadows = LightShadows.Soft;
                    if (S(l["kind"]) == "rect")
                    {
                        light.type = LightType.Rectangle;
                        var sz = L(l["size"]);
                        light.areaSize = new Vector2(F(sz[0]), F(sz[1]));
                        light.intensity = 4.2f * F(l["intensity"]);
                        lg.transform.localRotation = Quaternion.Euler(90, 0, 0);   // emit downward, long side along the car
                    }
                    else
                    {
                        light.type = LightType.Point;
                        light.range = l.ContainsKey("range") ? F(l["range"]) : 3f;
                        light.intensity = 4f * F(l["intensity"]);
                    }
                    light.bounceIntensity = 1.1f;
                    nLights++;
                }

                // LCDs above the doors
                var lcdRoot = new GameObject("LCDs").transform; lcdRoot.SetParent(car, false);
                foreach (var lo in L(cj["lcds"]))
                {
                    var l = O(lo);
                    lcds.Add(MakeLcd(lcdRoot, n, V3(l["pos"]), V3(l["fwd"]), V3(l["up"]), F(l["w"]), F(l["h"]), font));
                }

                // doors (gangway: both doors of a gangway sense the same point between the cars)
                var dr = new GameObject("Doors").transform; dr.SetParent(car, false);
                foreach (var dob in L(cj["doors"]))
                {
                    var d = O(dob);
                    string type = S(d["type"]), end = S(d["end"]);
                    var door = CloneMesh(trainPrefab, type == "cab" ? "CabDoor" : "GangwayDoor", dr, type == "cab" ? "CabDoor" : "GangwayDoor_" + end);
                    door.localPosition = V3(d["pos"]);
                    door.localRotation = Quaternion.Euler(0, F(d["rotY"]), 0);
                    var mr = door.GetComponent<MeshRenderer>();
                    mr.lightProbeUsage = LightProbeUsage.BlendProbes; mr.receiveGI = ReceiveGI.LightProbes;
                    mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
                    var b = door.GetComponent<MeshFilter>().sharedMesh.bounds;
                    var bc = door.gameObject.AddComponent<BoxCollider>(); bc.center = b.center; bc.size = Vector3.Max(b.size, new Vector3(0.05f, 0.05f, 0.05f));
                    var td = door.gameObject.AddComponent<TrainDoor>();
                    td.kind = type == "cab" ? TrainDoor.Kind.Cab : TrainDoor.Kind.Gangway;
                    td.car = n; td.frontEnd = end == "front";
                    td.slideLocal = V3(d["slide"]);
                    td.locked = d.ContainsKey("locked") && d["locked"] is bool lk && lk;
                    var sense = new GameObject("Sense_" + end).transform; sense.SetParent(car, false);
                    sense.localPosition = type == "cab" ? door.localPosition + Vector3.up : new Vector3(0, 1f, end == "front" ? 0.25f : -20.25f);
                    td.sensePoint = sense;
                    var src = door.gameObject.AddComponent<AudioSource>();
                    src.playOnAwake = false; src.spatialBlend = 1f; src.minDistance = 1f; src.maxDistance = 14f; src.rolloffMode = AudioRolloffMode.Linear; src.volume = 0.8f;
                    td.sound = src;
                    td.openClip = Clip("tr_door_open"); td.closeClip = Clip("tr_door_close");
                    doors.Add(td);
                }

                // reflection probe (moves with the car when it detaches; baked cubemap stays valid)
                var pj = O(cj["probe"]);
                var pr = new GameObject("Probe").AddComponent<ReflectionProbe>();
                pr.transform.SetParent(car, false);
                pr.transform.localPosition = V3(pj["center"]);
                pr.mode = ReflectionProbeMode.Baked; pr.boxProjection = true;
                pr.size = V3(pj["size"]); pr.center = Vector3.zero;
                pr.resolution = 128; pr.hdr = true; pr.blendDistance = 0.4f; pr.importance = 2;
                probes.Add(pr);

                // light probes inside the car (players, doors)
                float z0 = car.localPosition.z;
                for (float z = -0.7f; z >= -19.3f; z -= 2.33f)
                    foreach (float x in new[] { -0.95f, 0f, 0.95f })
                        foreach (float y in new[] { 0.25f, 1.15f, 2.0f })
                            lightProbePos.Add(new Vector3(x, y, z0 + z));
                lightProbePos.Add(new Vector3(0, 1.2f, z0 + 0.25f)); lightProbePos.Add(new Vector3(0, 1.2f, z0 - 20.25f));
            }
            var lpg = new GameObject("LightProbes").AddComponent<LightProbeGroup>();
            lpg.probePositions = lightProbePos.ToArray();

            // ---------------------------------------------------------------- spawns (SP_k mid car k+1, facing +Z)
            var spawnRoot = new GameObject("PlayerSpawns").transform;
            for (int k = 0; k < 6; k++)
            {
                var sp = new GameObject("SP_" + k).transform; sp.SetParent(spawnRoot, false);
                sp.position = new Vector3(0, 0.02f, -k * CarPitch - 10f);
                sp.rotation = Quaternion.identity;
            }

            // ---------------------------------------------------------------- world kit + scroller
            var worldGo = new GameObject("World");
            var scroller = worldGo.AddComponent<WorldScroller>();
            scroller.ahead = 380f; scroller.behind = 230f;
            var kitRoot = new GameObject("Kit").transform; kitRoot.SetParent(worldGo.transform, false);
            var kitJ = O(MiniJson.Parse(File.ReadAllText(ModelDir + "/world_kit.json")));
            var pieces = O(kitJ["pieces"]);
            var kit = new List<WorldChunk>();
            int kitIdx = 0;
            foreach (var kv in pieces)
            {
                var pj = O(kv.Value);
                var src = FindChild(worldPrefab.transform, kv.Key);
                if (src == null) { Debug.LogWarning($"{Tag} world piece {kv.Key} not in FBX"); continue; }
                var piece = new GameObject(kv.Key);
                piece.transform.SetParent(kitRoot, false);
                piece.transform.localPosition = new Vector3(60f + 80f * kitIdx++, -40f, 0f);   // parked out of the way (inactive anyway)
                var chunk = piece.AddComponent<WorldChunk>();
                chunk.kind = kv.Key; chunk.length = 50f;
                chunk.openAir = pj.ContainsKey("openAir") && pj["openAir"] is bool oa && oa;
                var ems = L(pj["emitters"]);
                chunk.emitters = new Vector4[ems.Count]; chunk.emitterColors = new Color[ems.Count];
                for (int i = 0; i < ems.Count; i++)
                {
                    var e = L(ems[i]);
                    chunk.emitters[i] = new Vector4(F(e[0]), F(e[1]), F(e[2]), F(e[3]));
                    chunk.emitterColors[i] = new Color(F(e[4]), F(e[5]), F(e[6]), 1f);
                }
                Renderer[] lod0 = null, lod1 = null; var lod0List = new List<Renderer>();
                foreach (Transform c in src)
                {
                    var mf = c.GetComponent<MeshFilter>(); if (mf == null) continue;
                    var go = CloneMesh(worldPrefab, c.name, piece.transform, c.name);
                    go.localRotation = Quaternion.Euler(0, 180f, 0) * go.localRotation;   // Blender (x, y, z) imports as (-x, z, -y)
                    var r = go.GetComponent<MeshRenderer>();
                    r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
                    r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
                    r.receiveGI = ReceiveGI.LightProbes;
                    GameObjectUtility.SetStaticEditorFlags(go.gameObject, 0);
                    if (c.name.EndsWith("_City") || c.name.EndsWith("_Cones")) lod0List.Add(r);
                    else if (c.name.EndsWith("_CityLOD1")) lod1 = new Renderer[] { r };
                    if (c.name.EndsWith("_Cones")) r.sortingOrder = 1;
                }
                if (lod0List.Count > 0 && lod1 != null)
                {
                    lod0 = lod0List.ToArray();
                    var lg = piece.AddComponent<LODGroup>();
                    lg.SetLODs(new[] { new LOD(0.55f, lod0), new LOD(0.004f, lod1) });
                    lg.RecalculateBounds();
                }
                piece.SetActive(false);
                kit.Add(chunk);
            }
            scroller.kit = kit.ToArray();

            // ---------------------------------------------------------------- FX: outside rain, sparks
            var rainRoot = new GameObject("RainOutside");
            rainRoot.AddComponent<FollowViewZ>().offsetZ = -6f;
            var rainL = MakeRain(rainRoot.transform, "RainL", -5.3f);
            var rainR = MakeRain(rainRoot.transform, "RainR", 5.3f + 1.9f);
            var c2 = cars[1];
            var fxp = FindChild(c2, "FX_Sparks");
            var sparks = MakeSparks(fxp != null ? fxp : c2);

            // ---------------------------------------------------------------- TrainWorld wiring + audio
            tw.cars = cars; tw.lcds = lcds.ToArray(); tw.doors = doors.ToArray(); tw.carProbes = probes.ToArray();
            tw.scroller = scroller; tw.sparks = sparks; tw.sparksPoint = fxp; tw.rainOutside = rainL; tw.extraRain = new[] { rainR };
            var pl = tw.gameObject.AddComponent<PassingLights>();
            pl.scroller = scroller; pl.windowMask = AssetDatabase.LoadAssetAtPath<Texture2D>(TexDir + "/winmask.png");
            var au = new GameObject("TrainAudio").AddComponent<TrainAudio>();
            au.transform.SetParent(tw.transform, false);
            au.rumble = Clip("tr_rumble_loop"); au.wind = Clip("tr_wind_loop"); au.rainRoof = Clip("tr_rain_roof_loop");
            au.motor = Clip("tr_motor_loop"); au.brakeLoop = Clip("tr_brake_loop"); au.tunnelRoar = Clip("tr_tunnel_loop");
            au.joints = Enumerable.Range(0, 4).Select(i => Clip("tr_joint_" + i)).Where(c => c != null).ToArray();
            au.chime = Clip("tr_chime"); au.klaxon = Clip("tr_klaxon"); au.release = Clip("tr_release");
            au.sparks = Clip("tr_sparks"); au.sparksBuild = Clip("tr_sparks_build"); au.crash = Clip("tr_crash"); au.stop = Clip("tr_stop");
            tw.trainAudio = au;
            tw.SetLCD("次は 霧坂", "Next: Kirizaka");

            // ---------------------------------------------------------------- environment, post, camera
            BuildEnvironment();
            BuildPost();
            var camGo = new GameObject("ScreenshotCamera") { tag = "EditorOnly" };
            camGo.transform.position = new Vector3(0, 1.62f, -10f);
            var cam = camGo.AddComponent<Camera>(); cam.fieldOfView = 66f; cam.nearClipPlane = 0.05f; cam.farClipPlane = 600f; cam.allowHDR = true;
            var acd = cam.GetUniversalAdditionalCameraData(); acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            cam.enabled = false;
            var perf = Type.GetType("HollowHours.PerfHUD, Assembly-CSharp");
            if (perf != null) new GameObject("PerfHUD").AddComponent(perf);

            // ---------------------------------------------------------------- lighting settings
            string lsPath = SceneDir + "/LastTrain_Lighting.lighting";
            AssetDatabase.DeleteAsset(lsPath);
            var ls = new LightingSettings
            {
                bakedGI = true, realtimeGI = false,
                lightmapper = LightingSettings.Lightmapper.ProgressiveCPU,
                lightmapResolution = 14f, lightmapPadding = 4, lightmapMaxSize = 2048,
                directionalityMode = LightmapsMode.CombinedDirectional,
                ao = true, aoMaxDistance = 0.6f,
                directSampleCount = 32, indirectSampleCount = 256, environmentSampleCount = 64,
                maxBounces = 3, filteringMode = LightingSettings.FilterMode.Auto,
                indirectScale = 1.6f, albedoBoost = 1.2f,   // bright, even commuter-car light: lift the ceiling/bounce
                lightmapCompression = LightmapCompression.NormalQuality,
                mixedBakeMode = MixedLightingMode.IndirectOnly,
            };
            AssetDatabase.CreateAsset(ls, lsPath);
            Lightmapping.lightingSettings = ls;

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            if (!EditorBuildSettings.scenes.Any(s => s.path == ScenePath))
                EditorBuildSettings.scenes = EditorBuildSettings.scenes.Append(new EditorBuildSettingsScene(ScenePath, true)).ToArray();
            LogBudget(train.gameObject, kit, nLights, lightProbePos.Count);
            Debug.Log($"{Tag} scene built: cars=6 lcds={lcds.Count} doors={doors.Count} kit={kit.Count} probes={lightProbePos.Count}");
        }

        // =================================================================== materials
        enum TK { Color, Normal, Data, Lut }

        static void SetTextureImport(string path, TK kind, int maxSize, TextureWrapMode wrap = TextureWrapMode.Repeat)
        {
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) { Debug.LogWarning($"{Tag} no texture importer for " + path); return; }
            bool dirty = false;
            void Set<TV>(TV cur, TV want, Action<TV> f) { if (!EqualityComparer<TV>.Default.Equals(cur, want)) { f(want); dirty = true; } }
            Set(ti.textureType, kind == TK.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default, v => ti.textureType = v);
            if (kind != TK.Normal) Set(ti.sRGBTexture, kind == TK.Color, v => ti.sRGBTexture = v);
            Set(ti.maxTextureSize, maxSize, v => ti.maxTextureSize = v);
            Set(ti.mipmapEnabled, kind != TK.Lut, v => ti.mipmapEnabled = v);
            Set(ti.wrapMode, wrap, v => ti.wrapMode = v);
            Set(ti.anisoLevel, kind == TK.Lut ? 0 : 4, v => ti.anisoLevel = v);
            Set(ti.textureCompression, kind == TK.Lut ? TextureImporterCompression.Uncompressed : TextureImporterCompression.Compressed, v => ti.textureCompression = v);
            var android = ti.GetPlatformTextureSettings("Android");
            var fmt = kind == TK.Lut ? TextureImporterFormat.R8 : kind == TK.Normal ? TextureImporterFormat.ASTC_5x5 : TextureImporterFormat.ASTC_6x6;
            if (!android.overridden || android.format != fmt || android.maxTextureSize != maxSize)
            {
                android.overridden = true; android.maxTextureSize = maxSize; android.format = fmt;
                ti.SetPlatformTextureSettings(android); dirty = true;
            }
            if (dirty) ti.SaveAndReimport();
        }

        static Texture2D T(string file, TK kind, int max, TextureWrapMode wrap = TextureWrapMode.Repeat)
        {
            string p = TexDir + "/" + file;
            SetTextureImport(p, kind, max, wrap);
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

        /// <summary>HollowHours/TrainLit material. power: emission + baked light follow interior power; interior: passing lights masked by windows.</summary>
        static Material TrainLit(string path, Texture2D albedo, Color tint, float metal, float smooth, Texture2D mask = null, Texture2D nrm = null,
                                 Texture2D emis = null, Color? emisCol = null, bool power = true, bool interior = true, float head = 0f, float wet = 0f, float ambient = 1f)
        {
            var sh = Shader.Find("HollowHours/TrainLit");
            if (sh == null) throw new Exception($"{Tag} HollowHours/TrainLit not found (shader compile error?)");
            var m = GetOrCreateMat(path, sh);
            m.SetTexture("_BaseMap", albedo); m.SetColor("_BaseColor", tint);
            m.SetFloat("_Metallic", metal); m.SetFloat("_Smoothness", smooth); m.SetFloat("_OcclusionStrength", 0.85f);
            m.SetTexture("_MaskMap", mask); if (mask) m.EnableKeyword("_MASKMAP");
            m.SetTexture("_BumpMap", nrm); m.SetFloat("_BumpScale", 1f); if (nrm) m.EnableKeyword("_NORMALMAP");
            m.SetTexture("_EmissionMap", emis);
            m.SetColor("_EmissionColor", emisCol ?? Color.black);
            if (emisCol.HasValue) m.EnableKeyword("_EMISSION");
            m.SetFloat("_PowerAffects", power ? 1f : 0f);
            m.SetFloat("_WindowMask", interior ? 1f : 0f);
            m.SetFloat("_PassingStrength", 1f);
            m.SetFloat("_HeadlightStrength", head);
            m.SetFloat("_AmbientBoost", ambient);
            m.SetFloat("_UseFog", 1f);
            m.SetFloat("_WetGloss", wet);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            m.enableInstancing = true;
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material Glass(string path, Color tint, float reflect, float rain, Texture2D drops, Texture2D streaks)
        {
            var sh = Shader.Find("HollowHours/TrainGlass");
            if (sh == null) throw new Exception($"{Tag} HollowHours/TrainGlass not found");
            var m = GetOrCreateMat(path, sh);
            m.SetColor("_Tint", tint); m.SetFloat("_Reflect", reflect); m.SetFloat("_RainStrength", rain);
            m.SetFloat("_Front", 0f); m.SetFloat("_PowerAffects", 1f);
            m.SetTexture("_RainDrops", drops); m.SetTexture("_RainStreaks", streaks);
            m.SetFloat("_DropScale", 3.4f); m.SetFloat("_StreakScale", 1.8f);
            m.renderQueue = (int)RenderQueue.Transparent;
            EditorUtility.SetDirty(m);
            return m;
        }

        [MenuItem("Hollow Hours/Last Train/Build Materials")]
        public static void BuildMaterials()
        {
            AssetDatabase.Refresh();
            var atlasD = T("train_atlas_diff.png", TK.Color, 4096); var atlasE = T("train_atlas_emis.png", TK.Color, 2048);
            var atlasM = T("train_atlas_mask.png", TK.Data, 1024);
            var moq = T("moquette_diff.png", TK.Color, 512); var moqP = T("moquette_prio_diff.png", TK.Color, 512); var moqN = T("moquette_nrm.png", TK.Normal, 512);
            var floor = T("floor_diff.png", TK.Color, 1024); var wall = T("wall_diff.png", TK.Color, 1024);
            var stD = T("stainless_diff.png", TK.Color, 1024); var stM = T("stainless_mask.png", TK.Data, 512);
            var ballast = T("ballast_diff.png", TK.Color, 1024);
            var drops = T("rain_drops.png", TK.Data, 512); var streaks = T("rain_streaks.png", TK.Data, 512);
            T("winmask.png", TK.Lut, 1024, TextureWrapMode.Clamp);

            var lampCol = new Color(1f, 0.97f, 0.92f) * 3.2f;
            TrainLit(MatDir + "/TR_Stainless.mat", stD, Color.white, 1f, 1f, mask: stM);
            TrainLit(MatDir + "/TR_Wall.mat", wall, Color.white, 0f, 0.42f);
            TrainLit(MatDir + "/TR_Floor.mat", floor, Color.white, 0f, 0.32f);
            TrainLit(MatDir + "/TR_Moquette.mat", moq, Color.white, 0f, 0.12f, nrm: moqN);
            TrainLit(MatDir + "/TR_MoquettePrio.mat", moqP, Color.white, 0f, 0.12f, nrm: moqN);
            TrainLit(MatDir + "/TR_Atlas.mat", atlasD, Color.white, 1f, 1f, mask: atlasM, emis: atlasE, emisCol: Color.white * 1.6f);
            TrainLit(MatDir + "/TR_Lamp.mat", null, Color.white, 0f, 0.6f, emisCol: lampCol);
            Glass(MatDir + "/TR_Glass.mat", new Color(0.04f, 0.045f, 0.05f, 0.1f), 0.8f, 1f, drops, streaks);
            Glass(MatDir + "/TR_GlassIn.mat", new Color(0.05f, 0.06f, 0.06f, 0.1f), 0.55f, 0f, drops, streaks);

            // world (moving, unlit by the bake): headlight + passing lamps + ambient
            var concD = AssetDatabase.LoadAssetAtPath<Texture2D>(SharedArt + "/Textures/concrete_wall_008/concrete_wall_008_diff.jpg");
            var concN = AssetDatabase.LoadAssetAtPath<Texture2D>(SharedArt + "/Textures/concrete_wall_008/concrete_wall_008_nrm.jpg");
            TrainLit(WorldMatDir + "/TRW_Concrete.mat", concD, new Color(0.62f, 0.62f, 0.6f), 0f, 0.3f, nrm: concN, power: false, interior: false, head: 1f, wet: 0.45f, ambient: 1.6f);
            TrainLit(WorldMatDir + "/TRW_Tunnel.mat", concD, new Color(0.36f, 0.37f, 0.38f), 0f, 0.35f, nrm: concN, power: false, interior: false, head: 1f, wet: 0.1f, ambient: 1.2f);
            TrainLit(WorldMatDir + "/TRW_Ballast.mat", ballast, new Color(0.8f, 0.78f, 0.76f), 0f, 0.25f, power: false, interior: false, head: 1f, wet: 0.5f, ambient: 1.4f);
            TrainLit(WorldMatDir + "/TRW_Atlas.mat", atlasD, Color.white, 1f, 1f, mask: atlasM, emis: atlasE, emisCol: Color.white * 2.2f, power: false, interior: false, head: 1f, wet: 0.3f, ambient: 1.4f);

            var add = Shader.Find("HollowHours/TrainAdditive");
            if (add != null)
            {
                var sm = GetOrCreateMat(MatDir + "/FX_TrainSparks.mat", add);
                sm.SetColor("_Color", new Color(5f, 2.6f, 0.9f, 1f)); sm.SetFloat("_Softness", 2.2f);
                EditorUtility.SetDirty(sm);
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"{Tag} materials built");
        }

        /// <summary>World pieces use the visuals owner's M_* materials (read-only). If one is missing (CityTestBuilder not run yet)
        /// a stand-in is made in Materials/Train/World from materials.json.</summary>
        static Material WorldMaterial(string name)
        {
            var shared = AssetDatabase.LoadAssetAtPath<Material>($"{SharedMatDir}/{name}.mat");
            if (shared != null) return shared;
            string p = $"{WorldMatDir}/{name}.mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (existing != null) return existing;
            Dictionary<string, object> def = null;
            try { def = O(O(MiniJson.Parse(File.ReadAllText(SharedArt + "/materials.json")))[name]); } catch { }
            if (name == "M_lightcone" && Shader.Find("HollowHours/LightCone") != null)
            {
                var m = GetOrCreateMat(p, Shader.Find("HollowHours/LightCone"));
                m.SetFloat("_Intensity", 1f); m.SetFloat("_EdgePower", 2f);
                m.SetTexture("_SurfaceMaps", AssetDatabase.LoadAssetAtPath<Texture2D>(SharedArt + "/Generated/hh_surface.png"));
                return m;
            }
            var wet = Shader.Find("HollowHours/WetLit") ?? Shader.Find("Universal Render Pipeline/Lit");
            var w = GetOrCreateMat(p, wet);
            w.SetFloat("_VertexMasks", 1f); w.SetFloat("_Wetness", 0.5f); w.SetFloat("_Porosity", 0.6f); w.SetFloat("_WetSmoothness", 0.86f);
            w.SetTexture("_SurfaceMaps", AssetDatabase.LoadAssetAtPath<Texture2D>(SharedArt + "/Generated/hh_surface.png"));
            w.SetTexture("_RippleMap", AssetDatabase.LoadAssetAtPath<Texture2D>(SharedArt + "/Generated/hh_ripple.png"));
            w.SetFloat("_Smoothness", 0.4f); w.SetFloat("_Metallic", 0f); w.SetColor("_BaseColor", Color.white);
            if (name == "M_palette")
            {
                w.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(SharedArt + "/Generated/palette_diff.png"));
            }
            else if (def != null)
            {
                if (def.ContainsKey("tex"))
                {
                    string t = S(def["tex"]);
                    w.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{SharedArt}/Textures/{t}/{t}_diff.jpg"));
                    if (def.ContainsKey("tint")) w.SetColor("_BaseColor", C3(def["tint"]));
                }
                else if (def.ContainsKey("gen") || def.ContainsKey("atlas"))
                {
                    string k = def.ContainsKey("gen") ? S(def["gen"]) : S(def["atlas"]);
                    w.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{SharedArt}/Generated/{k}_diff.png"));
                    w.SetTexture("_EmissionMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{SharedArt}/Generated/{k}_emis.png"));
                    w.SetColor("_EmissionColor", Color.white * (def.ContainsKey("emit_strength") ? F(def["emit_strength"]) : 1f));
                    w.EnableKeyword("_EMISSION");
                }
                else if (def.ContainsKey("color")) w.SetColor("_BaseColor", C3(def["color"]));
                if (def.ContainsKey("emit") && !def.ContainsKey("gen"))
                {
                    w.SetColor("_EmissionColor", C3(def["emit"]) * (def.ContainsKey("emit_strength") ? F(def["emit_strength"]) : 1f));
                    w.EnableKeyword("_EMISSION");
                }
            }
            EditorUtility.SetDirty(w);
            Debug.Log($"{Tag} stand-in world material {p} (shared {name} missing)");
            return w;
        }

        // =================================================================== import
        static void ImportModel(string path, bool lightmapped)
        {
            var mi = AssetImporter.GetAtPath(path) as ModelImporter;
            if (mi == null) throw new Exception($"{Tag} FBX not found " + path);
            mi.globalScale = 1f; mi.useFileScale = true;
            mi.generateSecondaryUV = lightmapped;
            if (lightmapped)
            {
                mi.secondaryUVHardAngle = 88f;
                mi.secondaryUVMarginMethod = ModelImporterSecondaryUVMarginMethod.Manual;
                mi.secondaryUVPackMargin = 8f;
            }
            mi.importNormals = ModelImporterNormals.Calculate;
            mi.normalSmoothingAngle = lightmapped ? 40f : 60f;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.importCameras = false; mi.importLights = false; mi.importAnimation = false; mi.importBlendShapes = false;
            mi.isReadable = false;
            mi.meshCompression = ModelImporterMeshCompression.Off;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
            mi.SaveAndReimport();
            int mapped = 0; var missing = new List<string>();
            foreach (var em in AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().Select(m => m.name).Distinct().ToList())
            {
                Material target = em.StartsWith("TRW_") ? AssetDatabase.LoadAssetAtPath<Material>($"{WorldMatDir}/{em}.mat")
                                : em.StartsWith("TR_") ? AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{em}.mat")
                                : WorldMaterial(em);
                if (target != null) { mi.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), em), target); mapped++; }
                else missing.Add(em);
            }
            mi.SaveAndReimport();
            Debug.Log($"{Tag} imported {path}: {mapped} materials remapped" + (missing.Count > 0 ? ", NO MATERIAL for: " + string.Join(",", missing) : ""));
        }

        static void ImportAudio()
        {
            if (!Directory.Exists(AudioDir)) { Debug.LogWarning($"{Tag} no audio folder {AudioDir}"); return; }
            foreach (var f in Directory.GetFiles(AudioDir, "*.wav"))
            {
                string p = f.Replace('\\', '/');
                var ai = AssetImporter.GetAtPath(p) as AudioImporter;
                if (ai == null) continue;
                bool loop = p.Contains("_loop");
                var s = ai.defaultSampleSettings;
                var want = s;
                want.loadType = loop ? AudioClipLoadType.CompressedInMemory : AudioClipLoadType.DecompressOnLoad;
                want.compressionFormat = AudioCompressionFormat.Vorbis;
                want.quality = loop ? 0.55f : 0.7f;
                want.preloadAudioData = true;
                bool dirty = !ai.forceToMono || s.loadType != want.loadType || s.compressionFormat != want.compressionFormat || Math.Abs(s.quality - want.quality) > 0.01f;
                if (dirty) { ai.forceToMono = true; ai.defaultSampleSettings = want; ai.SaveAndReimport(); }
            }
        }

        static AudioClip Clip(string name)
        {
            var c = AssetDatabase.LoadAssetAtPath<AudioClip>($"{AudioDir}/{name}.wav");
            if (c == null) Debug.LogWarning($"{Tag} missing sound {name}");
            return c;
        }

        // =================================================================== scene parts
        static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }

        /// <summary>New GameObject sharing the mesh + materials of 'meshName' from an imported FBX.</summary>
        static Transform CloneMesh(GameObject prefab, string meshName, Transform parent, string newName)
        {
            var src = FindChild(prefab.transform, meshName);
            if (src == null || src.GetComponent<MeshFilter>() == null) throw new Exception($"{Tag} mesh {meshName} not found in {AssetDatabase.GetAssetPath(prefab)}");
            var go = new GameObject(newName);
            go.transform.SetParent(parent, false);
            var local = prefab.transform.worldToLocalMatrix * src.localToWorldMatrix;
            if ((local.GetColumn(3) - new Vector4(0, 0, 0, 1)).sqrMagnitude > 1e-6f || Quaternion.Angle(local.rotation, Quaternion.identity) > 0.01f)
            {
                go.transform.localPosition = local.GetColumn(3);
                go.transform.localRotation = local.rotation;
                go.transform.localScale = local.lossyScale;
            }
            go.AddComponent<MeshFilter>().sharedMesh = src.GetComponent<MeshFilter>().sharedMesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = src.GetComponent<MeshRenderer>().sharedMaterials;
            return go.transform;
        }

        /// <summary>Verifies the Blender->Unity axis mapping: the driver's master controller (CTRL_Brake, x = -0.45) must have
        /// geometry around it in Car_Cab_Body; if the geometry is mirrored it shows up at x = +0.45.</summary>
        static void CheckAxes(GameObject prefab)
        {
            var t = FindChild(prefab.transform, "Car_Cab_Body");
            var mesh = t != null ? t.GetComponent<MeshFilter>().sharedMesh : null;
            if (mesh == null) return;
            try
            {
                var m = prefab.transform.worldToLocalMatrix * t.localToWorldMatrix;
                int left = 0, right = 0;
                foreach (var v0 in mesh.vertices)
                {
                    var v = m.MultiplyPoint3x4(v0);
                    if (v.y < 0.9f || v.y > 1.25f || v.z < -1.2f || v.z > -0.3f) continue;
                    if (v.x < -0.2f && v.x > -0.75f) left++;
                    if (v.x > 0.2f && v.x < 0.75f) right++;
                }
                bool zOk = mesh.bounds.center.z < -8f && mesh.bounds.center.z > -12f;
                Debug.Log($"{Tag} axis check: cab body bounds={mesh.bounds}, console verts left={left} right={right} -> " +
                          (zOk && left > right ? "OK (car spans z -20..0, driver console on -X)" : "WRONG (fix U2B in build_train.py)"));
            }
            catch (Exception e) { Debug.Log($"{Tag} axis check skipped: {e.Message}; bounds={mesh.bounds}"); }
        }

        static TrainLCD MakeLcd(Transform parent, int car, Vector3 pos, Vector3 fwd, Vector3 up, float w, float h, TMP_FontAsset font)
        {
            var go = new GameObject("LCD");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos + fwd.normalized * 0.004f;
            go.transform.localRotation = Quaternion.LookRotation(-fwd, up);   // TMP faces -Z: the viewer stands on +fwd
            var lcd = go.AddComponent<TrainLCD>();
            lcd.car = car;
            // screen layout (lcd_on texture, 512x288): header 0..56 px, body 56..248, footer 248..288
            lcd.jp = Text(go.transform, "JP", font, new Vector2(0f, 0.132f * h), new Vector2(0.94f * w, 0.29f * h), lcd.textColor, TextAlignmentOptions.Center, "次は 霧坂");
            lcd.en = Text(go.transform, "EN", font, new Vector2(0f, -0.175f * h), new Vector2(0.94f * w, 0.24f * h), lcd.enColor, TextAlignmentOptions.Center, "Next: Kirizaka");
            lcd.speed = Text(go.transform, "Speed", font, new Vector2(0.30f * w, 0.41f * h), new Vector2(0.34f * w, 0.13f * h), Color.white, TextAlignmentOptions.Right, "95 km/h");
            return lcd;
        }

        static TMP_Text Text(Transform parent, string name, TMP_FontAsset font, Vector2 pos, Vector2 size, Color col, TextAlignmentOptions align, string sample)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = size; rt.anchoredPosition3D = new Vector3(pos.x, pos.y, 0f);
            var t = go.AddComponent<TextMeshPro>();
            if (font != null) t.font = font;
            t.text = sample;
            t.color = col;
            t.alignment = align;
            t.enableAutoSizing = true; t.fontSizeMin = 0.05f; t.fontSizeMax = 3f;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Truncate;
            t.fontStyle = FontStyles.Bold;
            var mr = go.GetComponent<MeshRenderer>();
            if (mr) { mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false; mr.lightProbeUsage = LightProbeUsage.Off; mr.reflectionProbeUsage = ReflectionProbeUsage.Off; }
            return t;
        }

        static ParticleSystem MakeRain(Transform parent, string name, float x)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(x, 1.6f, 0f);
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true; main.playOnAwake = true; main.prewarm = true;
            main.startLifetime = 0.55f; main.startSpeed = 0f;
            main.startSize3D = true;
            main.startSizeX = new ParticleSystem.MinMaxCurve(0.008f, 0.014f);
            main.startSizeY = new ParticleSystem.MinMaxCurve(0.4f, 0.7f);
            main.startSizeZ = 1f;
            main.maxParticles = 1600; main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startColor = new Color(1f, 1f, 1f, 0.8f);
            var em = ps.emission; em.rateOverTime = 1400f;
            var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(6.5f, 9f, 70f);
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(-0.4f, 0.4f); vel.y = new ParticleSystem.MinMaxCurve(-10f, -8f); vel.z = new ParticleSystem.MinMaxCurve(-26.6f, -26f);
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch; r.velocityScale = 0.018f; r.lengthScale = 1f;
            var mat = AssetDatabase.LoadAssetAtPath<Material>(SharedMatDir + "/FX_RainStreak.mat");
            if (mat == null) mat = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/FX_TrainSparks.mat");
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return ps;
        }

        static ParticleSystem MakeSparks(Transform at)
        {
            var go = new GameObject("Sparks");
            go.transform.SetParent(at, false);
            go.transform.localRotation = Quaternion.LookRotation(Vector3.right + Vector3.up * 0.3f);   // out of the left-wall cabinet into the car
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = false; main.playOnAwake = false; main.duration = 0.6f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.9f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, 5.5f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.012f, 0.03f);
            main.gravityModifier = 1.0f; main.maxParticles = 300;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.85f, 0.5f), new Color(1f, 0.55f, 0.15f));
            var em = ps.emission; em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, 90, 140), new ParticleSystem.Burst(0.12f, 40, 70), new ParticleSystem.Burst(0.3f, 20, 40) });
            var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Cone; sh.angle = 38f; sh.radius = 0.05f;
            var col = ps.collision; col.enabled = true; col.type = ParticleSystemCollisionType.Planes; col.bounce = 0.35f; col.lifetimeLoss = 0.25f; col.dampen = 0.4f;
            var floor = new GameObject("SparkFloor").transform; floor.SetParent(go.transform, false);
            floor.position = new Vector3(at.position.x, 0.01f, at.position.z); floor.rotation = Quaternion.identity;
            col.AddPlane(floor);
            var col2 = ps.colorOverLifetime; col2.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(new Color(1f, 0.4f, 0.1f), 1) }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
            col2.color = g;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch; r.velocityScale = 0.04f; r.lengthScale = 2f;
            r.sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(MatDir + "/FX_TrainSparks.mat");
            r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off;
            return ps;
        }

        static void BuildEnvironment()
        {
            var sky = AssetDatabase.LoadAssetAtPath<Material>(SharedMatDir + "/Sky_Night.mat");
            if (sky == null)
            {
                sky = GetOrCreateMat(MatDir + "/Sky_TrainNight.mat", Shader.Find("Skybox/Procedural"));
                sky.SetFloat("_SunSize", 0f); sky.SetFloat("_AtmosphereThickness", 0.35f);
                sky.SetColor("_SkyTint", new Color(0.25f, 0.22f, 0.3f)); sky.SetColor("_GroundColor", new Color(0.02f, 0.02f, 0.025f));
                sky.SetFloat("_Exposure", 0.05f);
            }
            RenderSettings.skybox = sky;
            RenderSettings.sun = null;
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.1f, 0.095f, 0.125f);       // city glow on the clouds
            RenderSettings.ambientEquatorColor = new Color(0.045f, 0.04f, 0.045f);
            RenderSettings.ambientGroundColor = new Color(0.015f, 0.014f, 0.016f);
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.012f;
            RenderSettings.fogColor = new Color(0.05f, 0.05f, 0.066f);
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.reflectionIntensity = 1f;
        }

        static void BuildPost()
        {
            var vol = new GameObject("PostVolume").AddComponent<Volume>();
            vol.isGlobal = true;
            string profPath = SceneDir + "/LastTrain_Post.asset";
            AssetDatabase.DeleteAsset(profPath);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, profPath);
            var bloom = profile.Add<Bloom>(true); bloom.threshold.value = 0.85f; bloom.intensity.value = 1.1f; bloom.scatter.value = 0.72f; bloom.highQualityFiltering.value = false;
            var tone = profile.Add<Tonemapping>(true); tone.mode.value = TonemappingMode.ACES;
            var ca = profile.Add<ColorAdjustments>(true); ca.postExposure.value = 1.0f; ca.contrast.value = 4f; ca.saturation.value = 8f; ca.colorFilter.value = new Color(0.97f, 0.98f, 1.0f);
            var vig = profile.Add<Vignette>(true); vig.intensity.value = 0.32f; vig.smoothness.value = 0.45f;
            var grain = profile.Add<FilmGrain>(true); grain.type.value = FilmGrainLookup.Thin1; grain.intensity.value = 0.18f;
            var wb = profile.Add<WhiteBalance>(true); wb.temperature.value = -6f;
            var lgg = profile.Add<LiftGammaGain>(true); lgg.lift.value = new Vector4(0.98f, 1.0f, 1.04f, 0.0f);
            foreach (var comp in profile.components) AssetDatabase.AddObjectToAsset(comp, profile);
            EditorUtility.SetDirty(profile);
            vol.sharedProfile = profile;
        }

        static void LogBudget(GameObject train, List<WorldChunk> kit, int lights, int probes)
        {
            var mats = new HashSet<Material>(); var texs = new HashSet<Texture>();
            long Tris(IEnumerable<MeshFilter> mfs, ref int subs)
            {
                long t = 0;
                foreach (var mf in mfs)
                {
                    var m = mf.sharedMesh; if (m == null) continue;
                    for (int i = 0; i < m.subMeshCount; i++) t += m.GetIndexCount(i) / 3;
                    subs += m.subMeshCount;
                    var r = mf.GetComponent<MeshRenderer>();
                    if (r) foreach (var mat in r.sharedMaterials) if (mat) { mats.Add(mat); foreach (var id in mat.GetTexturePropertyNameIDs()) { var tx = mat.GetTexture(id); if (tx) texs.Add(tx); } }
                }
                return t;
            }
            int s0 = 0;
            long trainTris = Tris(train.GetComponentsInChildren<MeshFilter>(true), ref s0);
            Debug.Log($"{Tag} budget train: tris={trainTris} (per car ~{trainTris / 6}) draw submeshes={s0} materials={mats.Count} textures={texs.Count} baked lights={lights} light probes={probes}");
            foreach (var c in kit)
            {
                int s = 0; mats.Clear();
                long t = Tris(c.GetComponentsInChildren<MeshFilter>(true).Where(m => !m.name.EndsWith("CityLOD1")), ref s);
                Debug.Log($"{Tag} budget {c.kind}: LOD0 tris={t} submeshes={s} emitters={c.emitters.Length}");
            }
        }

        // =================================================================== bake
        [MenuItem("Hollow Hours/Last Train/Bake")]
        public static void Bake()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var ls = Lightmapping.lightingSettings;
            if (Environment.GetEnvironmentVariable("HH_LIGHTMAPPER") == "gpu") ls.lightmapper = LightingSettings.Lightmapper.ProgressiveGPU;
            string q = (Environment.GetEnvironmentVariable("HH_BAKE_QUALITY") ?? "full").ToLowerInvariant();
            if (q == "draft") { ls.lightmapResolution = 4f; ls.indirectSampleCount = 48; ls.directSampleCount = 12; ls.environmentSampleCount = 24; ls.maxBounces = 2; }
            var t0 = DateTime.Now;
            bool ok = Lightmapping.Bake();
            long px = 0;
            foreach (var lm in LightmapSettings.lightmaps) if (lm.lightmapColor) px += (long)lm.lightmapColor.width * lm.lightmapColor.height;
            Debug.Log($"{Tag} bake ({q}) ok={ok} took {(DateTime.Now - t0).TotalMinutes:F1} min, maps={LightmapSettings.lightmaps.Length}, texels={px}");
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }

        // =================================================================== screenshots
        struct Shot
        {
            public string name; public Vector3 pos; public Vector3 look; public float dist, power, speed;
            public int detach; public int openGangway; public float fov;
        }

        static Shot S_(string n, Vector3 p, Vector3 look, float d, float power = 1f, float speed = 95f, int detach = 0, int gang = 0, float fov = 66f)
            => new Shot { name = n, pos = p, look = look, dist = d, power = power, speed = speed, detach = detach, openGangway = gang, fov = fov };

        static float Cz(int n) => -(n - 1) * CarPitch;

        [MenuItem("Hollow Hours/Last Train/Screenshots")]
        public static void Screenshots()
        {
            if (SceneManager.GetActiveScene().path != ScenePath) EditorSceneManager.OpenScene(ScenePath);
            var tw = UnityEngine.Object.FindFirstObjectByType<TrainWorld>();
            var camGo = GameObject.Find("ScreenshotCamera");
            if (tw == null || camGo == null) { Debug.LogError($"{Tag} TrainWorld / ScreenshotCamera missing"); return; }
            var cam = camGo.GetComponent<Camera>();
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "train"));
            Directory.CreateDirectory(outDir);
            string tag = Environment.GetEnvironmentVariable("HH_SHOT_TAG") ?? "u";
            var shots = new[]
            {
                S_("cab_viaduct", new Vector3(-0.3f, 1.62f, -1.0f), new Vector3(-0.1f, 0.9f, 40f), 6900f),
                S_("cab_tunnel", new Vector3(-0.3f, 1.62f, -1.0f), new Vector3(-0.1f, 1.1f, 40f), 3000f),
                S_("cab_console", new Vector3(0.25f, 1.75f, -1.55f), new Vector3(-0.45f, 1.0f, -0.6f), 6900f),
                S_("car1_interior", new Vector3(0.3f, 1.62f, Cz(1) - 19.2f), new Vector3(0.1f, 1.45f, Cz(1) - 2f), 7100f),
                S_("car2_breaker", new Vector3(0.75f, 1.55f, Cz(2) - 6.8f), new Vector3(-1.2f, 1.15f, Cz(2) - 10.5f), 7050f),
                S_("car3_interior", new Vector3(-0.25f, 1.62f, Cz(3) - 0.9f), new Vector3(0f, 1.45f, Cz(3) - 19f), 7000f),
                S_("car4_conductor", new Vector3(0.0f, 1.6f, Cz(4) - 16.6f), new Vector3(0.85f, 1.1f, Cz(4) - 19.6f), 6980f),
                S_("car5_interior", new Vector3(0.3f, 1.62f, Cz(5) - 1.0f), new Vector3(0f, 1.45f, Cz(5) - 19f), 6950f),
                S_("car6_interior", new Vector3(0.2f, 1.62f, Cz(6) - 18.0f), new Vector3(0f, 1.45f, Cz(6) - 1f), 6900f),
                S_("gangway", new Vector3(0.1f, 1.62f, Cz(3) - 17.3f), new Vector3(0f, 1.45f, Cz(4) - 10f), 7000f, gang: 4),
                S_("window_viaduct", new Vector3(0.35f, 1.3f, Cz(3) - 9.6f), new Vector3(-4f, 0.6f, Cz(3) - 8.0f), 7250f),
                S_("window_station", new Vector3(0.35f, 1.3f, Cz(3) - 9.6f), new Vector3(-4f, 0.8f, Cz(3) - 7.0f), 6560f),
                S_("window_tunnel", new Vector3(0.6f, 1.45f, Cz(3) - 11.0f), new Vector3(-3f, 0.9f, Cz(3) - 6.0f), 3010f),
                S_("interior_tunnel", new Vector3(-0.25f, 1.62f, Cz(3) - 0.9f), new Vector3(0f, 1.4f, Cz(3) - 19f), 3020f),
                S_("power_off", new Vector3(-0.25f, 1.62f, Cz(3) - 0.9f), new Vector3(0f, 1.4f, Cz(3) - 19f), 7120f, power: 0f),
                S_("detached", new Vector3(0.0f, 1.62f, Cz(4) - 18.6f), new Vector3(0f, 1.2f, Cz(5) - 40f), 6800f, detach: 1, gang: 5),
                S_("buffer_stop", new Vector3(-0.3f, 1.62f, -1.0f), new Vector3(0f, 0.4f, 60f), 58f, speed: 0f),
                S_("exterior", new Vector3(3.8f, 1.4f, Cz(2) - 2f), new Vector3(0.6f, 1.1f, Cz(3) - 6f), 7180f, fov: 60f),
            };
            var carsT = tw.cars;
            var home = carsT.Select(c => c.localPosition).ToArray();
            var doorHome = tw.doors.Select(d => d.transform.localPosition).ToArray();
            TrainWorld.ViewPointOverride = camGo.transform;
            cam.enabled = true;
            foreach (var s in shots)
            {
                // reset cars/doors
                for (int i = 0; i < carsT.Length; i++) { carsT[i].localPosition = home[i]; carsT[i].gameObject.SetActive(true); }
                for (int i = 0; i < tw.doors.Length; i++) tw.doors[i].transform.localPosition = doorHome[i];
                if (s.detach > 0) { carsT[4].localPosition = home[4] + Vector3.back * 32f; carsT[5].localPosition = home[5] + Vector3.back * 58f; }
                if (s.openGangway > 0)
                    for (int i = 0; i < tw.doors.Length; i++)
                    {
                        var d = tw.doors[i];
                        if (d.kind == TrainDoor.Kind.Gangway && ((d.car == s.openGangway && d.frontEnd) || (d.car == s.openGangway - 1 && !d.frontEnd)))
                            d.transform.localPosition = doorHome[i] + d.slideLocal;
                    }
                camGo.transform.position = s.pos;
                camGo.transform.rotation = Quaternion.LookRotation(s.look - s.pos, Vector3.up);
                cam.fieldOfView = s.fov;
                tw.EditorPreview(s.dist, s.power, s.speed);
                tw.SetLCD(s.dist < 400f ? "まもなく 終点" : "次は 霧坂", s.dist < 400f ? "Arriving at the terminus" : "Next: Kirizaka");
                foreach (var t in UnityEngine.Object.FindObjectsByType<TMP_Text>(FindObjectsSortMode.None)) t.ForceMeshUpdate();
                foreach (var ps in UnityEngine.Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
                {
                    if (ps.GetComponentInParent<FollowViewZ>() != null) { var p = ps.transform.parent.position; p.z = s.pos.z - 6f; ps.transform.parent.position = p; }
                    if (ps.main.loop) ps.Simulate(1.5f, true, true);
                }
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
            }
            cam.enabled = false;
            TrainWorld.ViewPointOverride = null;
            for (int i = 0; i < carsT.Length; i++) carsT[i].localPosition = home[i];
            for (int i = 0; i < tw.doors.Length; i++) tw.doors[i].transform.localPosition = doorHome[i];
            if (tw.scroller != null) tw.scroller.EditorClear();
            Debug.Log($"{Tag} {shots.Length} screenshots -> " + outDir);
        }

        // =================================================================== json helpers
        static Dictionary<string, object> O(object o) => (Dictionary<string, object>)o;
        static List<object> L(object o) => (List<object>)o;
        static string S(object o) => o?.ToString() ?? "";
        static float F(object o) => o is bool b ? (b ? 1f : 0f) : Convert.ToSingle(o, System.Globalization.CultureInfo.InvariantCulture);
        static Vector3 V3(object o) { var a = L(o); return new Vector3(F(a[0]), F(a[1]), F(a[2])); }
        static Color C3(object o) { var a = L(o); return new Color(F(a[0]), F(a[1]), F(a[2]), 1f); }
    }
}
