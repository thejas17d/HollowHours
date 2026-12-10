using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HollowHours.AI;
using HollowHours.Core;
using HollowHours.Net;
using HollowHours.Trials;
using Unity.AI.Navigation;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace HollowHours.EditorTools
{
    /// <summary>
    /// Car Park (iron_02_car_park) logic builder — owned by carpark-logic.
    /// BuildAll(): config + TrialDefinition assets, the primitive greybox Scenes/CarPark_Greybox.unity (same layout and marker
    /// names as carpark-art's CarPark.unity, NavMesh baked), injection of the trial + hunters into CarPark.unity when its markers
    /// validate, trial registry refresh, build-settings append. Run it AFTER CarParkBuilder.BuildAll (the art builder rewrites
    /// CarPark.unity). BuildSmoke(): Windows dev player (Title + CarPark_Greybox) for tools/carpark_smoke.py.
    /// The trial and the hunters are in-scene placed NetworkObjects (no network-prefab registration needed).
    /// </summary>
    public static class CarParkLogicBuilder
    {
        const string Root = "Assets/HollowHours";
        public const string GreyboxPath = Root + "/Scenes/CarPark_Greybox.unity";
        public const string ArtPath = Root + "/Scenes/CarPark.unity";
        const string GreyDir = Root + "/Scenes/CarPark_Greybox";
        const string ConfigPath = Root + "/Data/Trials/CarParkConfig.asset";
        const string DefPath = Root + "/Data/Trials/iron_02_car_park.asset";
        const string SystemsPath = Root + "/Prefabs/Systems/Systems.prefab";
        const string PlayerNetPath = Root + "/Prefabs/Net/PlayerNet.prefab";
        const string HunterPrefabPath = Root + "/Prefabs/Characters/Hunter.prefab";
        const string TitlePath = Root + "/Scenes/Title.unity";

        const float DeckH = 3f, Slab = 0.3f;
        const float X0 = -20f, X1 = 20f, Z0 = -30f, Z1 = 30f;
        const int Levels = 4;
        // central scissor ramps (all run z -10.5..10.5)
        const float AX0 = -3.9f, AX1 = -0.3f, BX0 = 0.3f, BX1 = 3.9f, RZ = 10.5f;
        // exit lane + panel + booth (ground)
        const float LaneX0 = -11.6f, LaneX1 = -8f;
        static readonly Vector3 PanelPos = new Vector3(-7.3f, 1.3f, -29.8f);
        const float BoothX0 = -6.6f, BoothX1 = -3.6f, BoothZ1 = -26.6f;
        // stair doors
        static readonly Vector3 DoorA = new Vector3(-12.7f, 0, 30f);
        static readonly Vector3 DoorB = new Vector3(20f, 0, -22.5f);
        const float DoorHalf = 0.6f;

        static void Log(string m) => Debug.Log("[CarParkLogic] " + m);
        static void Warn(string m) => Debug.LogWarning("[CarParkLogic] " + m);

        // ================================================================== entry points
        [MenuItem("Hollow Hours/Car Park/Build All (logic)")]
        public static void BuildAll()
        {
            var t0 = DateTime.Now;
            Folders();
            SetAgentSettings();
            var config = BuildConfig();
            BuildDefinition();
            BuildGreybox(config);
            InjectArt(config);
            try { NetBuilder.RefreshTrialRegistry(); }
            catch (Exception e) { Warn("trial registry refresh failed: " + e.Message); }
            AssetDatabase.SaveAssets();
            Log($"BuildAll done in {(DateTime.Now - t0).TotalSeconds:0.0}s");
        }

        /// <summary>One Unity session for tests: diagnostics on the current scenes, then the Windows smoke player.</summary>
        public static void DiagAndSmoke()
        {
            Diag();
            BuildSmoke();
        }

        /// <summary>Rebuild everything, then the Windows smoke player (one Unity session).</summary>
        public static void BuildAllAndSmoke()
        {
            BuildAll();
            BuildSmoke();
        }

        [MenuItem("Hollow Hours/Car Park/Inject into art scene")]
        public static void InjectArtOnly()
        {
            Folders();
            InjectArt(BuildConfig());
            AssetDatabase.SaveAssets();
        }

        [MenuItem("Hollow Hours/Car Park/Validate greybox")]
        public static void Validate()
        {
            var scene = EditorSceneManager.OpenScene(GreyboxPath, OpenSceneMode.Single);
            Report(scene);
        }

        /// <summary>NavMesh diagnostics for both scenes: per-level mesh extents, nearest mesh to failing markers, partial-path ends.</summary>
        public static void Diag()
        {
            foreach (var path in new[] { GreyboxPath, ArtPath })
            {
                if (!File.Exists(path)) continue;
                var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                var tri = NavMesh.CalculateTriangulation();
                var byLevel = new SortedDictionary<int, (int n, Vector3 min, Vector3 max)>();
                foreach (var v in tri.vertices)
                {
                    int l = Mathf.FloorToInt((v.y + 1f) / DeckH);
                    if (!byLevel.TryGetValue(l, out var e)) e = (0, v, v);
                    byLevel[l] = (e.n + 1, Vector3.Min(e.min, v), Vector3.Max(e.max, v));
                }
                foreach (var kv in byLevel) Log($"DIAG {scene.name} level {kv.Key}: {kv.Value.n} verts, min {kv.Value.min} max {kv.Value.max}");
                var m = CarParkMarkers.Read(scene);
                var sp = m.Spawns.FirstOrDefault(s => s != null);
                NavMesh.SamplePosition(sp.position, out var sHit, 2f, NavMesh.AllAreas);
                var np = new NavMeshPath();
                var all = new List<Transform>(m.Fuses);
                if (m.Panel != null) all.Add(m.Panel);
                all.AddRange(m.HunterStarts);
                foreach (var t in all)
                {
                    string near = "";
                    foreach (var r in new[] { 1f, 2.5f, 5f })
                        if (NavSnap.Sample(t.position, out var h, r)) { near = $"r{r}: {h.position} (d {Vector3.Distance(h.position, t.position):0.00})"; break; }
                    string pathS = "";
                    if (NavSnap.Sample(t.position, out var hh, 5f))
                    {
                        NavMesh.CalculatePath(sHit.position, hh.position, NavMesh.AllAreas, np);
                        pathS = $"{np.status}" + (np.corners.Length > 0 ? $" ends {np.corners[np.corners.Length - 1]}" : "");
                    }
                    Log($"DIAG {scene.name} {t.name} at {t.position}: nearest {(near == "" ? "NONE within 5 m" : near)}; path {pathS}");
                }
            }
        }

        /// <summary>Windows dev build of Title + CarPark_Greybox (env HH_CP_BUILD_DIR, default the carpark-logic tmp dir).</summary>
        public static void BuildSmoke()
        {
            string dir = Environment.GetEnvironmentVariable("HH_CP_BUILD_DIR") ?? "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/carpark-logic/winbuild";
            Directory.CreateDirectory(dir);
            var scenes = new List<string>();
            if (File.Exists(TitlePath)) scenes.Add(TitlePath);
            scenes.Add(GreyboxPath);
            var opts = new BuildPlayerOptions
            {
                scenes = scenes.ToArray(),
                locationPathName = Path.Combine(dir, "HollowHours.exe"),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.Development,
            };
            var nbt = UnityEditor.Build.NamedBuildTarget.Standalone;
            var prev = PlayerSettings.GetScriptingBackend(nbt);
            PlayerSettings.SetScriptingBackend(nbt, ScriptingImplementation.Mono2x);
            var report = BuildPipeline.BuildPlayer(opts);
            PlayerSettings.SetScriptingBackend(nbt, prev);
            Log($"smoke build: {report.summary.result} errors={report.summary.totalErrors} size={report.summary.totalSize / 1048576} MB scenes=[{string.Join(", ", scenes.Select(Path.GetFileNameWithoutExtension))}] -> {opts.locationPathName}");
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
            if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) EditorApplication.Exit(1);
        }

        // ================================================================== assets
        static void Folders()
        {
            if (!AssetDatabase.IsValidFolder(GreyDir)) AssetDatabase.CreateFolder(Root + "/Scenes", "CarPark_Greybox");
            if (!AssetDatabase.IsValidFolder(Root + "/Data")) AssetDatabase.CreateFolder(Root, "Data");
            if (!AssetDatabase.IsValidFolder(Root + "/Data/Trials")) AssetDatabase.CreateFolder(Root + "/Data", "Trials");
        }

        static CarParkConfig BuildConfig()
        {
            var c = AssetDatabase.LoadAssetAtPath<CarParkConfig>(ConfigPath);
            if (c == null)
            {
                c = ScriptableObject.CreateInstance<CarParkConfig>();
                AssetDatabase.CreateAsset(c, ConfigPath);
                Log("created " + ConfigPath);
            }
            return c;
        }

        static void BuildDefinition()
        {
            var d = AssetDatabase.LoadAssetAtPath<TrialDefinition>(DefPath);
            bool created = d == null;
            if (created) { d = ScriptableObject.CreateInstance<TrialDefinition>(); AssetDatabase.CreateAsset(d, DefPath); }
            d.Id = CarParkTrial.DefId;
            d.House = House.Iron;
            d.Rank = 2;
            d.TitleJP = "立体駐車場";
            d.TitleEN = "Car Park";
            d.BlurbEN = "Find four fuses and power the exit shutter. It hunts by sound — and every car can scream.";
            d.BlurbJP = "ヒューズを四つ集め、出口シャッターに電源を戻せ。奴は音で狩る。車はどれも叫び出す。";
            d.ScenePath = ArtPath;
            d.MinPlayers = 1; d.MaxPlayers = 6;
            d.StoryPath = true;
            d.StoryOrder = 2;
            d.RevivesPerPlayer = 1;
            EditorUtility.SetDirty(d);
            Log((created ? "created " : "updated ") + DefPath);
        }

        /// <summary>Humanoid agent (id 0): r 0.35 / h 1.85 (same values carpark-art sets; idempotent).</summary>
        static void SetAgentSettings()
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/NavMeshAreas.asset");
            if (assets == null || assets.Length == 0) { Warn("NavMeshAreas.asset not found"); return; }
            var so = new SerializedObject(assets[0]);
            var settings = so.FindProperty("m_Settings");
            if (settings == null || settings.arraySize == 0) { Warn("no agent settings"); return; }
            var s = settings.GetArrayElementAtIndex(0);
            bool changed = false;
            changed |= SetF(s, "agentRadius", 0.35f);
            changed |= SetF(s, "agentHeight", 1.85f);
            changed |= SetF(s, "agentClimb", 0.4f);
            changed |= SetF(s, "agentSlope", 45f);
            if (changed) { so.ApplyModifiedPropertiesWithoutUndo(); AssetDatabase.SaveAssets(); }
            Log($"agent 0: r {s.FindPropertyRelative("agentRadius").floatValue} h {s.FindPropertyRelative("agentHeight").floatValue}{(changed ? " (set)" : "")}");
        }

        static bool SetF(SerializedProperty s, string name, float v)
        {
            var p = s.FindPropertyRelative(name);
            if (p == null || Mathf.Approximately(p.floatValue, v)) return false;
            p.floatValue = v; return true;
        }

        // ================================================================== materials
        static readonly Dictionary<string, Material> _mats = new Dictionary<string, Material>();

        static Material Mat(string name, Color c, float smooth = 0.15f, Color? emission = null, bool unlit = false)
        {
            if (_mats.TryGetValue(name, out var cached) && cached != null) return cached;
            string path = $"{GreyDir}/M_{name}.mat";
            var sh = unlit ? (Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color"))
                           : (Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, path); }
            else if (m.shader != sh) m.shader = sh;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
            if (emission.HasValue && m.HasProperty("_EmissionColor"))
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission.Value);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            }
            EditorUtility.SetDirty(m);
            _mats[name] = m;
            return m;
        }

        static Material MConcrete => Mat("Concrete", new Color(0.42f, 0.42f, 0.4f));
        static Material MDeck => Mat("Deck", new Color(0.33f, 0.34f, 0.35f));
        static Material MRamp => Mat("Ramp", new Color(0.36f, 0.33f, 0.3f));
        static Material MPaint => Mat("Paint", new Color(0.75f, 0.62f, 0.15f));
        static Material MRail => Mat("Rail", new Color(0.55f, 0.5f, 0.2f), 0.4f);
        static Material MWall => Mat("Wall", new Color(0.5f, 0.5f, 0.48f));
        static Material MStair => Mat("Stair", new Color(0.3f, 0.36f, 0.33f));
        static Material MShutter => Mat("Shutter", new Color(0.45f, 0.47f, 0.5f), 0.5f);
        static Material MPanel => Mat("Panel", new Color(0.2f, 0.3f, 0.25f), 0.4f);
        static Material MBooth => Mat("Booth", new Color(0.55f, 0.52f, 0.45f));
        static Material MLamp => Mat("Lamp", new Color(1f, 0.95f, 0.8f), 0f, new Color(1.6f, 1.5f, 1.2f), unlit: true);
        static Material MGlass => Mat("CarGlass", new Color(0.1f, 0.12f, 0.15f), 0.85f);
        static Material MHunter => Mat("Hunter", new Color(0.12f, 0.1f, 0.1f), 0.1f);
        static Material MCab => Mat("Cabinet", new Color(0.35f, 0.38f, 0.42f), 0.3f);

        static Material[] CarMats() => new[]
        {
            Mat("Car_White", new Color(0.8f, 0.8f, 0.78f), 0.6f), Mat("Car_Black", new Color(0.06f, 0.06f, 0.07f), 0.7f),
            Mat("Car_Silver", new Color(0.55f, 0.57f, 0.6f), 0.65f), Mat("Car_Red", new Color(0.45f, 0.06f, 0.05f), 0.6f),
            Mat("Car_Blue", new Color(0.08f, 0.16f, 0.35f), 0.6f), Mat("Car_Green", new Color(0.18f, 0.25f, 0.17f), 0.55f),
        };

        // ================================================================== greybox
        static void BuildGreybox(CarParkConfig config)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var rng = new System.Random(2402);

            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.075f, 0.08f, 0.095f);
            RenderSettings.skybox = null;
            RenderSettings.fog = true; RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = new Color(0.03f, 0.035f, 0.045f); RenderSettings.fogStartDistance = 12f; RenderSettings.fogEndDistance = 60f;

            var moon = new GameObject("Moon").AddComponent<Light>();
            moon.type = LightType.Directional; moon.intensity = 0.12f; moon.color = new Color(0.6f, 0.7f, 0.9f);
            moon.shadows = LightShadows.None; moon.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            var geo = new GameObject("Structure").transform;
            BuildDecks(geo);
            BuildRamps(geo);
            BuildColumns(geo);
            BuildPerimeter(geo);
            BuildStairTower(geo, "StairA", DoorA, 0f);
            BuildStairTower(geo, "StairB", DoorB, 90f);
            BuildExit(geo, out var exitRoot);
            BuildLights(rng);

            // ---- markers
            var spawns = new GameObject("PlayerSpawns").transform;
            for (int k = 0; k < 6; k++) Marker(spawns, "SP_" + k, new Vector3(-15f + 0.9f * k, 2 * DeckH, 27.3f), 180f);

            var hunter = new GameObject("Hunter").transform;
            Marker(hunter, "HS_0", new Vector3(12.3f, 0, 0), 180f);
            Marker(hunter, "HS_1", new Vector3(12.3f, DeckH, -20f), 0f);
            Marker(hunter, "HS_2", new Vector3(-12.3f, 3 * DeckH, 0), 0f);
            Marker(hunter, "HS_3", new Vector3(0f, 0, 26.5f), 180f);

            var patrol = new GameObject("Patrol").transform;
            var ring = new[]
            {
                new Vector2(-12.3f, -26.5f), new Vector2(-12.3f, -13.5f), new Vector2(-12.3f, 0f), new Vector2(-12.3f, 13.5f),
                new Vector2(-12.3f, 26.5f), new Vector2(0f, 26.5f), new Vector2(12.3f, 26.5f), new Vector2(12.3f, 13.5f),
                new Vector2(12.3f, 0f), new Vector2(12.3f, -13.5f), new Vector2(12.3f, -26.5f), new Vector2(0f, -25.2f),
            };
            for (int l = 0; l < Levels; l++)
                for (int i = 0; i < ring.Length; i++)
                    Marker(patrol, $"PT_{l}_{i:00}", new Vector3(ring[i].x, l * DeckH, ring[i].y), 0f);

            var fuses = new GameObject("Fuses").transform;
            int fz = 0;
            for (int l = 0; l < Levels; l++)
            {
                float y = l * DeckH;
                // stairwell A landing (inside the tower, against its west wall)
                Marker(fuses, $"FZ_{fz++:00}", new Vector3(DoorA.x - 2.3f, y + 0.95f, DoorA.z + 1.05f), 90f);
                // west-wall maintenance cabinet
                Cabinet(geo, new Vector3(X0 + 0.2f, y + 1.0f, 5f), 90f);
                Marker(fuses, $"FZ_{fz++:00}", new Vector3(X0 + 0.42f, y + 1.0f, 5f), 90f);
                // east-wall cabinet
                Cabinet(geo, new Vector3(X1 - 0.2f, y + 1.0f, 12f), 270f);
                Marker(fuses, $"FZ_{fz++:00}", new Vector3(X1 - 0.42f, y + 1.0f, 12f), 270f);
                // ground: manager booth desk; upper: the boot of a parked car
                if (l == 0) Marker(fuses, $"FZ_{fz++:00}", new Vector3((BoothX0 + BoothX1) / 2f, 0.95f, -29.3f), 0f);
                else Marker(fuses, $"FZ_{fz++:00}", new Vector3(4.45f, y + 0.85f, -19f), 270f);
            }

            var stairs = new GameObject("Stairs").transform;
            for (int l = 0; l < Levels; l++)
            {
                Marker(stairs, $"ST_A_{l}", new Vector3(DoorA.x, l * DeckH, DoorA.z - 0.6f), 180f);
                Marker(stairs, $"ST_B_{l}", new Vector3(DoorB.x - 0.6f, l * DeckH, DoorB.z), 270f);
            }

            var hide = new GameObject("Hide").transform;
            var hides = new[]
            {
                new Vector2(-9.95f, 8f), new Vector2(9.95f, -7f), new Vector2(-9.95f, -22f), new Vector2(9.95f, 22.9f),
                new Vector2(-18.6f, 27.8f), new Vector2(18.6f, -28f),
            };
            int hd = 0;
            for (int l = 0; l < Levels; l++) foreach (var h in hides) Marker(hide, $"HD_{hd++:00}", new Vector3(h.x, l * DeckH, h.y), 0f);

            var throwables = new GameObject("Throwables").transform;
            var ths = new[] { new Vector2(-11f, 19f), new Vector2(11f, 3.5f), new Vector2(-10.8f, -19.5f), new Vector2(11.2f, -24.5f) };
            int th = 0;
            for (int l = 0; l < Levels; l++) foreach (var t in ths) Marker(throwables, $"TH_{th++:00}", new Vector3(t.x, l * DeckH + 0.05f, t.y), 0f);

            BuildCars(rng);

            // ---- network objects + scene net
            AddTrialAndHunters(scene, config, hunter.GetChild(0).position, hunter.GetChild(3).position);
            AddSceneNet();

            // ---- NavMesh
            var navGo = new GameObject("NavMesh");
            var surf = navGo.AddComponent<NavMeshSurface>();
            surf.agentTypeID = 0;
            surf.collectObjects = CollectObjects.All;
            surf.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            surf.layerMask = ~0;
            surf.defaultArea = 0;

            EditorSceneManager.SaveScene(scene, GreyboxPath);
            Bake(surf, $"{GreyDir}/NavMesh_CarPark_Greybox.asset");

            AddToBuildSettings(GreyboxPath);
            EditorSceneManager.SaveScene(scene, GreyboxPath);
            FixSceneHashes(scene);
            EditorSceneManager.SaveScene(scene, GreyboxPath);
            Log("saved " + GreyboxPath);
            Report(scene);
        }

        // ------------------------------------------------------------------ structure
        static void BuildDecks(Transform geo)
        {
            var decks = new GameObject("Decks").transform; decks.SetParent(geo, false);
            for (int l = 0; l < Levels; l++)
            {
                float y = l * DeckH;
                // the strip each deck is open over (a ramp rises through it): 1F → A (R0), 2F → B (R1), 3F → A (R2)
                float hx0 = 0, hx1 = 0;
                if (l == 1 || l == 3) { hx0 = AX0; hx1 = AX1; }
                else if (l == 2) { hx0 = BX0; hx1 = BX1; }
                var mat = l == 0 ? MConcrete : MDeck;
                string n = $"Deck_{l}";
                if (l == 0)
                {
                    Box(n, decks, new Vector3(0, -Slab / 2, 0), new Vector3(X1 - X0, Slab, Z1 - Z0), mat);
                }
                else
                {
                    SlabRect(n + "_W", decks, X0, hx0, Z0, Z1, y, mat);
                    SlabRect(n + "_E", decks, hx1, X1, Z0, Z1, y, mat);
                    SlabRect(n + "_S", decks, hx0, hx1, Z0, -RZ, y, mat);
                    SlabRect(n + "_N", decks, hx1 > hx0 ? hx0 : 0, hx1, RZ, Z1, y, mat);
                    // void guards: long sides + the end the ramp does NOT meet
                    float closedZ = l == 2 ? RZ : -RZ;
                    Rail(decks, new Vector3(hx0 - 0.05f, y, -RZ), new Vector3(hx0 - 0.05f, y, RZ), 1.1f);
                    Rail(decks, new Vector3(hx1 + 0.05f, y, -RZ), new Vector3(hx1 + 0.05f, y, RZ), 1.1f);
                    Rail(decks, new Vector3(hx0, y, closedZ), new Vector3(hx1, y, closedZ), 1.1f);
                }
                // bay lines (visual only)
                for (float z = -22.5f; z <= 22.6f; z += 2.5f)
                {
                    Strip($"Line_{l}", decks, new Vector3(-17.4f, y + 0.005f, z), new Vector3(4.4f, 0.01f, 0.08f), MPaint);
                    Strip($"Line_{l}", decks, new Vector3(17.4f, y + 0.005f, z), new Vector3(4.4f, 0.01f, 0.08f), MPaint);
                }
            }
            NoWalk(Box("Roof", decks, new Vector3(0, 4 * DeckH - Slab / 2, 0), new Vector3(X1 - X0 + 0.6f, Slab, Z1 - Z0 + 0.6f), MConcrete));
            // outside apron in front of the exit (walkable physically, NOT for the hunter's NavMesh)
            var apron = Box("Apron", decks, new Vector3(0, -Slab / 2, -36.15f), new Vector3(60f, Slab, 12f), MConcrete);
            var mod = apron.AddComponent<NavMeshModifier>();
            mod.overrideArea = true; mod.area = 1;
        }

        static void SlabRect(string name, Transform p, float x0, float x1, float z0, float z1, float y, Material m)
        {
            if (x1 - x0 < 0.01f || z1 - z0 < 0.01f) return;
            Box(name, p, new Vector3((x0 + x1) / 2, y - Slab / 2, (z0 + z1) / 2), new Vector3(x1 - x0, Slab, z1 - z0), m);
        }

        static void BuildRamps(Transform geo)
        {
            var ramps = new GameObject("Ramps").transform; ramps.SetParent(geo, false);
            // R0 1F→2F strip A rising +Z, R1 2F→3F strip B rising -Z, R2 3F→4F strip A rising +Z
            Ramp(ramps, "R0", (AX0 + AX1) / 2, AX1 - AX0, 0, DeckH, +1);
            Ramp(ramps, "R1", (BX0 + BX1) / 2, BX1 - BX0, DeckH, 2 * DeckH, -1);
            Ramp(ramps, "R2", (AX0 + AX1) / 2, AX1 - AX0, 2 * DeckH, 3 * DeckH, +1);
        }

        static void Ramp(Transform p, string name, float cx, float width, float y0, float y1, int dir)
        {
            const float ext = 0.15f;
            float slope = (y1 - y0) / (2 * RZ);
            var a = new Vector3(cx, y0 - ext * slope, -dir * (RZ + ext));
            var b = new Vector3(cx, y1 + ext * slope, dir * (RZ + ext));
            Sloped(name, p, a, b, width, Slab, MRamp, true);
            float hw = width / 2 + 0.05f;
            Rail(p, new Vector3(cx - hw, y0, -dir * RZ), new Vector3(cx - hw, y1, dir * RZ), 1.0f);
            Rail(p, new Vector3(cx + hw, y0, -dir * RZ), new Vector3(cx + hw, y1, dir * RZ), 1.0f);
        }

        static void BuildColumns(Transform geo)
        {
            var cols = new GameObject("Columns").transform; cols.SetParent(geo, false);
            float[] xs = { -19.5f, -9.3f, -4.3f, 4.3f, 9.3f, 19.5f };
            float[] zs = { -29.5f, -22.5f, -15f, -7.5f, 0f, 7.5f, 15f, 22.5f, 29.5f };
            for (int l = 0; l < Levels; l++)
            {
                float y = l * DeckH;
                foreach (var x in xs)
                    foreach (var z in zs)
                    {
                        if (l == 0 && x > LaneX0 - 0.4f && x < LaneX1 + 0.4f && z < -28f) continue; // exit lane
                        Box($"Col_{l}", cols, new Vector3(x, y + (DeckH - Slab) / 2, z), new Vector3(0.5f, DeckH - Slab, 0.5f), MConcrete);
                    }
                foreach (var z in new[] { -7.5f, 0f, 7.5f })
                    Box($"Col_{l}", cols, new Vector3(0, y + (DeckH - Slab) / 2, z), new Vector3(0.5f, DeckH - Slab, 0.5f), MConcrete);
            }
        }

        static void BuildPerimeter(Transform geo)
        {
            var per = new GameObject("Perimeter").transform; per.SetParent(geo, false);
            const float t = 0.3f;
            for (int l = 0; l < Levels; l++)
            {
                float y = l * DeckH;
                // gaps along each side: (from, to)
                var north = new List<(float, float)> { (DoorA.x - DoorHalf, DoorA.x + DoorHalf) };
                var east = new List<(float, float)> { (DoorB.z - DoorHalf, DoorB.z + DoorHalf) };
                var south = new List<(float, float)>();
                if (l == 0) south.Add((LaneX0, LaneX1));
                WallSide(per, l, true, Z1 + t / 2, X0 - t, X1 + t, north, y);
                WallSide(per, l, true, Z0 - t / 2, X0 - t, X1 + t, south, y);
                WallSide(per, l, false, X1 + t / 2, Z0, Z1, east, y);
                WallSide(per, l, false, X0 - t / 2, Z0, Z1, new List<(float, float)>(), y);
                if (l == 0)
                {
                    // header over the exit + dead lift doors on the east wall
                    Box("ExitHeader", per, new Vector3((LaneX0 + LaneX1) / 2, 2.8f, Z0 - t / 2), new Vector3(LaneX1 - LaneX0, 0.4f, t), MWall);
                    var lift = Box("LiftDoors", per, new Vector3(X1 - 0.02f, 1.1f, -17f), new Vector3(0.06f, 2.2f, 1.6f), MShutter);
                    Object.DestroyImmediate(lift.GetComponent<Collider>());
                }
            }
        }

        /// <summary>One side of one level. Ground: solid 2.7 m wall. Upper: 1 m parapet + invisible collider to the next slab.</summary>
        static void WallSide(Transform p, int level, bool alongX, float at, float from, float to, List<(float a, float b)> gaps, float y)
        {
            const float t = 0.3f;
            var segs = new List<(float, float)>();
            float cur = from;
            foreach (var g in gaps.OrderBy(g => g.a)) { if (g.a > cur) segs.Add((cur, g.a)); cur = Mathf.Max(cur, g.b); }
            if (to > cur) segs.Add((cur, to));
            float full = DeckH - Slab;
            foreach (var (a, b) in segs)
            {
                float mid = (a + b) / 2, len = b - a;
                Vector3 C(float h, float cy) => alongX ? new Vector3(mid, cy, at) : new Vector3(at, cy, mid);
                Vector3 S(float h) => alongX ? new Vector3(len, h, t) : new Vector3(t, h, len);
                if (level == 0) Box($"Wall_{level}", p, C(full, y + full / 2), S(full), MWall);
                else
                {
                    Box($"Parapet_{level}", p, C(1f, y + 0.5f), S(1f), MWall);
                    var inv = Box($"Guard_{level}", p, C(full - 1f, y + 1f + (full - 1f) / 2), S(full - 1f), MWall);
                    Object.DestroyImmediate(inv.GetComponent<MeshRenderer>());
                    Object.DestroyImmediate(inv.GetComponent<MeshFilter>());
                }
            }
            // door frames: lintel above every gap except the exit (which has its own header)
            foreach (var g in gaps)
            {
                if (level == 0 && alongX && at < 0) continue;
                float mid = (g.a + g.b) / 2, len = g.b - g.a;
                var pos = alongX ? new Vector3(mid, y + 2.1f + (full - 2.1f) / 2, at) : new Vector3(at, y + 2.1f + (full - 2.1f) / 2, mid);
                var size = alongX ? new Vector3(len, full - 2.1f, t) : new Vector3(t, full - 2.1f, len);
                Box($"Lintel_{level}", p, pos, size, MWall);
            }
        }

        /// <summary>Switchback stair tower outside the wall. Local frame: door at origin, +Z outward, flights 1.5 m per 3 m run.</summary>
        static void BuildStairTower(Transform geo, string name, Vector3 door, float yaw)
        {
            var root = new GameObject(name).transform; root.SetParent(geo, false);
            root.localPosition = new Vector3(door.x, 0, door.z); root.localRotation = Quaternion.Euler(0, yaw, 0);
            const float W = 2.5f, zA = 0.3f, zB = 1.8f, zC = 4.8f, zD = 6.3f, top = 4 * DeckH;
            // ground floor of the tower
            Box("Ground", root, new Vector3(0, -Slab / 2, (zA + zD) / 2), new Vector3(2 * W, Slab, zD - zA), MStair);
            for (int l = 0; l < Levels; l++)
            {
                float y = l * DeckH;
                if (l > 0) Box($"Landing_{l}", root, new Vector3(0, y - Slab / 2, (zA + zB) / 2), new Vector3(2 * W, Slab, zB - zA), MStair);
                if (l < Levels - 1)
                {
                    Box($"Mid_{l}", root, new Vector3(0, y + DeckH / 2 - Slab / 2, (zC + zD) / 2), new Vector3(2 * W, Slab, zD - zA - (zC - zA)), MStair);
                    Sloped($"Flight1_{l}", root, new Vector3(-1.3f, y - 0.05f, zB - 0.1f), new Vector3(-1.3f, y + DeckH / 2 + 0.05f, zC + 0.1f), 2.2f, 0.25f, MStair, true);
                    Sloped($"Flight2_{l}", root, new Vector3(1.3f, y + DeckH / 2 - 0.05f, zC + 0.1f), new Vector3(1.3f, y + DeckH + 0.05f, zB - 0.1f), 2.2f, 0.25f, MStair, true);
                }
                else
                {
                    // top landing: guard the drop over the flight below
                    Box("TopGuard", root, new Vector3(-1.3f, y + 0.55f, zB + 0.05f), new Vector3(2.4f, 1.1f, 0.1f), MRail);
                }
            }
            // divider between flights, walls, roof, front wall with doors
            Box("Divider", root, new Vector3(0, top / 2, (zB + zC) / 2), new Vector3(0.4f, top, zC - zB), MWall);
            Box("WallL", root, new Vector3(-W - 0.2f, top / 2, (zA + zD) / 2), new Vector3(0.4f, top, zD - zA + 0.4f), MWall);
            Box("WallR", root, new Vector3(W + 0.2f, top / 2, (zA + zD) / 2), new Vector3(0.4f, top, zD - zA + 0.4f), MWall);
            Box("WallBack", root, new Vector3(0, top / 2, zD + 0.2f), new Vector3(2 * W + 0.8f, top, 0.4f), MWall);
            NoWalk(Box("Cap", root, new Vector3(0, top + 0.15f, (zA + zD) / 2), new Vector3(2 * W + 0.8f, 0.3f, zD - zA + 0.8f), MConcrete));
            for (int l = 0; l < Levels; l++)
            {
                float y = l * DeckH;
                float side = (2 * W + 0.8f - 2 * DoorHalf) / 2;
                Box($"Front_{l}_L", root, new Vector3(-DoorHalf - side / 2, y + DeckH / 2 - Slab / 2, 0.15f), new Vector3(side, DeckH - Slab, 0.3f), MWall);
                Box($"Front_{l}_R", root, new Vector3(DoorHalf + side / 2, y + DeckH / 2 - Slab / 2, 0.15f), new Vector3(side, DeckH - Slab, 0.3f), MWall);
                Box($"Front_{l}_Top", root, new Vector3(0, y + 2.1f + (DeckH - Slab - 2.1f) / 2, 0.15f), new Vector3(2 * DoorHalf, DeckH - Slab - 2.1f, 0.3f), MWall);
                var lamp = new GameObject($"StairLight_{l}").AddComponent<Light>();
                lamp.transform.SetParent(root, false); lamp.transform.localPosition = new Vector3(0, y + 2.4f, 1.0f);
                lamp.type = LightType.Point; lamp.range = 6f; lamp.intensity = 1.2f; lamp.color = new Color(0.8f, 0.95f, 0.85f); lamp.shadows = LightShadows.None;
            }
        }

        static void BuildExit(Transform geo, out Transform exitRoot)
        {
            exitRoot = new GameObject("Exit").transform;
            // shutter (local +Y opening)
            var sh = new GameObject("Shutter").transform; sh.SetParent(exitRoot, false);
            sh.position = new Vector3((LaneX0 + LaneX1) / 2, 0, Z0 - 0.15f);
            var curtain = Box("Curtain", sh, new Vector3(0, 1.3f, 0), new Vector3(LaneX1 - LaneX0, 2.6f, 0.12f), MShutter);
            curtain.isStatic = false;
            for (int i = 0; i < 6; i++)
            {
                var rib = Box("Rib", curtain.transform, new Vector3(0, -0.4f + i * 0.17f, 0.6f), new Vector3(1f, 0.02f, 0.5f), MRail);
                Object.DestroyImmediate(rib.GetComponent<Collider>());
                rib.isStatic = false;
            }
            // control panel (4 fuse slots, +Z faces into the car park)
            var panel = new GameObject("CTRL_Shutter").transform; panel.SetParent(exitRoot, false);
            panel.position = PanelPos; panel.rotation = Quaternion.identity;
            var pv = Box("Visual", panel, new Vector3(0, 0, -0.03f), new Vector3(0.7f, 0.9f, 0.12f), MPanel);
            Object.DestroyImmediate(pv.GetComponent<Collider>());
            for (int i = 0; i < 4; i++)
            {
                var s = new GameObject("Slot_" + i).transform; s.SetParent(panel, false);
                s.localPosition = new Vector3(-0.24f + i * 0.16f, 0.12f, 0.05f);
            }
            // manager booth
            var booth = new GameObject("Booth").transform; booth.SetParent(geo, false);
            float bx = (BoothX0 + BoothX1) / 2, bzc = (Z0 + BoothZ1) / 2, h = 2.4f;
            Box("BoothW", booth, new Vector3(BoothX0, h / 2, bzc), new Vector3(0.15f, h, BoothZ1 - Z0), MBooth);
            Box("BoothE", booth, new Vector3(BoothX1, h / 2, bzc), new Vector3(0.15f, h, BoothZ1 - Z0), MBooth);
            Box("BoothN_L", booth, new Vector3((BoothX0 + bx - 0.7f) / 2, h / 2, BoothZ1), new Vector3(bx - 0.7f - BoothX0, h, 0.15f), MBooth);
            Box("BoothN_R", booth, new Vector3((bx + 0.7f + BoothX1) / 2, h / 2, BoothZ1), new Vector3(BoothX1 - bx - 0.7f, h, 0.15f), MBooth);
            Box("BoothN_Top", booth, new Vector3(bx, 2.3f, BoothZ1), new Vector3(1.4f, 0.2f, 0.15f), MBooth);
            // no roof: the booth is open to the slab above (keeps the NavMesh inside it)
            Box("Desk", booth, new Vector3(bx, 0.45f, -29.55f), new Vector3(2.2f, 0.9f, 0.5f), MCab);
            var bl = new GameObject("BoothLight").AddComponent<Light>();
            bl.transform.SetParent(booth, false); bl.transform.position = new Vector3(bx, 2.2f, bzc);
            bl.type = LightType.Point; bl.range = 4.5f; bl.intensity = 1.5f; bl.color = new Color(1f, 0.9f, 0.7f); bl.shadows = LightShadows.None;
        }

        static void Cabinet(Transform geo, Vector3 pos, float yaw)
        {
            var c = Box("Cabinet", geo, pos, new Vector3(0.8f, 1.2f, 0.25f), MCab);
            c.transform.localRotation = Quaternion.Euler(0, yaw, 0);
            Object.DestroyImmediate(c.GetComponent<Collider>());
        }

        static void BuildLights(System.Random rng)
        {
            var root = new GameObject("Lights").transform;
            var spots = new[]
            {
                new Vector2(-12.3f, -20f), new Vector2(-12.3f, 0f), new Vector2(-12.3f, 20f), new Vector2(12.3f, -20f),
                new Vector2(12.3f, 0f), new Vector2(12.3f, 20f), new Vector2(0f, -13.5f), new Vector2(0f, 13.5f), new Vector2(0f, 26.5f),
            };
            int n = 0, off = 0;
            for (int l = 0; l < Levels; l++)
            {
                foreach (var s in spots)
                {
                    float y = l * DeckH + DeckH - Slab - 0.15f;
                    var fx = Box($"Fixture_{n}", root, new Vector3(s.x, y + 0.05f, s.y), new Vector3(1.2f, 0.06f, 0.2f), MLamp);
                    Object.DestroyImmediate(fx.GetComponent<Collider>());
                    fx.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
                    var li = new GameObject($"Light_{n++}").AddComponent<Light>();
                    li.transform.SetParent(root, false); li.transform.position = new Vector3(s.x, y - 0.1f, s.y);
                    li.type = LightType.Point; li.range = 10f; li.intensity = 2.2f; li.color = new Color(0.85f, 0.95f, 1f);
                    li.shadows = LightShadows.None;
                    if (rng.NextDouble() < 0.22) { li.enabled = false; fx.SetActive(false); off++; } // dead tubes → dark pockets
                }
            }
            Log($"lights: {n} deck lights ({off} dead)");
        }

        // ------------------------------------------------------------------ cars
        static void BuildCars(System.Random rng)
        {
            var root = new GameObject("Cars").transform;
            var mats = CarMats();
            var bays = new List<(int level, Vector3 pos, float yaw)>();
            float[] colZ = { -22.5f, -15f, -7.5f, 0f, 7.5f, 15f };
            for (int l = 0; l < Levels; l++)
            {
                float y = l * DeckH;
                // outer bays (nose to the wall), three between each pair of columns
                foreach (var cz in colZ)
                    foreach (var off in new[] { 1.42f, 3.75f, 6.08f })
                    {
                        float z = cz + off;
                        if (Mathf.Abs(z - 5f) > 2.2f) bays.Add((l, new Vector3(-17.4f, y, z), 270f));
                        if (Mathf.Abs(z - 12f) > 2.2f && (z < -25f || z > -14.5f)) bays.Add((l, new Vector3(17.4f, y, z), 90f));
                    }
                // inner bays (between the core columns and the side aisles)
                var innerZ = new List<float>();
                for (float z = -9.3f; z <= 9.31f; z += 2.4f) innerZ.Add(z);
                innerZ.AddRange(new[] { 17.8f, 20.2f, -17.8f, -20.2f });
                foreach (var z in innerZ)
                {
                    bays.Add((l, new Vector3(-6.8f, y, z), rng.NextDouble() < 0.5 ? 90f : 270f));
                    bool bootBay = l > 0 && z < -15f;
                    if (!bootBay) bays.Add((l, new Vector3(6.8f, y, z), rng.NextDouble() < 0.5 ? 90f : 270f));
                }
            }
            // ~55 cars: shuffle, take, then the fixed "boot" cars (FZ on decks 1..3)
            var pick = bays.OrderBy(_ => rng.Next()).Take(52).OrderBy(b => b.level).ThenBy(b => b.pos.z).ToList();
            int idx = 0, alarms = 0;
            foreach (var b in pick)
            {
                bool alarm = rng.NextDouble() < 0.55;
                if (alarm) alarms++;
                Car(root, idx++, b.pos, b.yaw, mats[rng.Next(mats.Length)], alarm, rng);
            }
            for (int l = 1; l < Levels; l++) Car(root, idx++, new Vector3(6.8f, l * DeckH, -19f), 90f, mats[l % mats.Length], false, rng);
            Log($"cars: {idx} ({alarms} with alarms) from {bays.Count} bays");
        }

        static void Car(Transform root, int idx, Vector3 pos, float yaw, Material paint, bool alarm, System.Random rng)
        {
            bool van = rng.NextDouble() < 0.15;
            float len = van ? 4.6f : 4.3f, wid = van ? 1.85f : 1.78f, hgt = van ? 1.95f : 1.45f;
            if (van) len = 4.3f; // bays are 4.3 deep
            var car = new GameObject($"Car_{idx:000}").transform;
            car.SetParent(root, false);
            car.position = pos; car.rotation = Quaternion.Euler(0, yaw, 0);
            var bc = car.gameObject.AddComponent<BoxCollider>();
            bc.size = new Vector3(wid, hgt, len); bc.center = new Vector3(0, hgt / 2, 0);
            var mod = car.gameObject.AddComponent<NavMeshModifier>();
            mod.overrideArea = true; mod.area = 1; // car tops are never walkable
            var body = Box("Body", car, new Vector3(0, 0.2f + (van ? 0.9f : 0.38f), 0), new Vector3(wid, van ? 1.8f : 0.76f, len), paint);
            Object.DestroyImmediate(body.GetComponent<Collider>());
            if (!van)
            {
                var cab = Box("Cabin", car, new Vector3(0, 1.2f, -0.2f), new Vector3(wid - 0.15f, 0.5f, 2.2f), MGlass);
                Object.DestroyImmediate(cab.GetComponent<Collider>());
            }
            foreach (var wx in new[] { -1f, 1f })
                foreach (var wz in new[] { -1f, 1f })
                {
                    var w = Box("Wheel", car, new Vector3(wx * (wid / 2 - 0.12f), 0.3f, wz * (len / 2 - 0.75f)), new Vector3(0.22f, 0.6f, 0.6f), MHunter);
                    Object.DestroyImmediate(w.GetComponent<Collider>());
                }
            if (alarm)
            {
                var a = new GameObject("Alarm").transform; a.SetParent(car, false);
                a.localPosition = new Vector3(0, van ? 1.3f : 1.0f, van ? 1.6f : 0.75f);
            }
        }

        // ------------------------------------------------------------------ network objects
        static void AddTrialAndHunters(Scene scene, CarParkConfig config, Vector3 h0, Vector3 h1)
        {
            foreach (var g in scene.GetRootGameObjects().Where(g => g.name == "CarParkTrial" || g.name == "Hunter_0" || g.name == "Hunter_1").ToArray())
                Object.DestroyImmediate(g);
            var tg = new GameObject("CarParkTrial");
            SceneManager.MoveGameObjectToScene(tg, scene);
            tg.AddComponent<NetworkObject>();
            var trial = tg.AddComponent<CarParkTrial>();
            trial.config = config;
            trial.fuseMaterial = Mat("Fuse", new Color(0.9f, 0.45f, 0.08f), 0.5f, new Color(0.6f, 0.25f, 0.02f));
            trial.glowMaterial = Mat("FuseGlow", new Color(1f, 0.6f, 0.2f), 0f, new Color(2.5f, 1.2f, 0.3f), unlit: true);
            trial.canMaterial = Mat("Can", new Color(0.7f, 0.12f, 0.1f), 0.75f);
            trial.bottleMaterial = Mat("Bottle", new Color(0.15f, 0.4f, 0.2f), 0.9f);
            Hunter(scene, "Hunter_0", h0);
            Hunter(scene, "Hunter_1", h1);
        }

        static void Hunter(Scene scene, string name, Vector3 pos)
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.position = pos;
            go.AddComponent<NetworkObject>();
            var ai = go.AddComponent<HunterAI>();
            var agent = go.GetComponent<NavMeshAgent>();
            agent.agentTypeID = 0; agent.radius = 0.35f; agent.height = 1.85f; agent.speed = 1.6f;
            agent.angularSpeed = 200f; agent.acceleration = 8f; agent.stoppingDistance = 0.3f; agent.autoTraverseOffMeshLink = false;
            agent.obstacleAvoidanceType = ObstacleAvoidanceType.MedQualityObstacleAvoidance;
            agent.enabled = false; // the server enables it on activation
            var nt = go.AddComponent<NetworkTransform>();
            nt.AuthorityMode = NetworkTransform.AuthorityModes.Server;
            nt.SyncRotAngleX = false; nt.SyncRotAngleZ = false;
            nt.SyncScaleX = false; nt.SyncScaleY = false; nt.SyncScaleZ = false;
            nt.Interpolate = true;
            var cap = go.AddComponent<CapsuleCollider>();
            cap.radius = 0.35f; cap.height = 1.9f; cap.center = new Vector3(0, 0.95f, 0);
            go.AddComponent<NavMeshModifier>().ignoreFromBuild = true;

            Transform visual;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(HunterPrefabPath);
            if (prefab != null)
            {
                var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                inst.name = "Visual";
                visual = inst.transform; visual.SetParent(go.transform, false);
                visual.localPosition = Vector3.zero; visual.localRotation = Quaternion.identity;
                foreach (var c in inst.GetComponentsInChildren<Collider>(true)) c.enabled = false;
                foreach (var rb in inst.GetComponentsInChildren<Rigidbody>(true)) rb.isKinematic = true;
            }
            else
            {
                visual = new GameObject("Visual").transform; visual.SetParent(go.transform, false);
                var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                body.name = "Body"; body.transform.SetParent(visual, false);
                body.transform.localPosition = new Vector3(0, 1.0f, 0); body.transform.localScale = new Vector3(0.75f, 1.0f, 0.6f);
                Object.DestroyImmediate(body.GetComponent<Collider>());
                body.GetComponent<Renderer>().sharedMaterial = MHunter;
                var head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                head.name = "Head"; head.transform.SetParent(visual, false);
                head.transform.localPosition = new Vector3(0, 2.05f, 0.05f); head.transform.localScale = new Vector3(0.42f, 0.5f, 0.42f);
                Object.DestroyImmediate(head.GetComponent<Collider>());
                head.GetComponent<Renderer>().sharedMaterial = MHunter;
                var arm = GameObject.CreatePrimitive(PrimitiveType.Cube);
                arm.name = "TorchArm"; arm.transform.SetParent(visual, false);
                arm.transform.localPosition = new Vector3(0.38f, 1.35f, 0.3f); arm.transform.localScale = new Vector3(0.12f, 0.12f, 0.55f);
                Object.DestroyImmediate(arm.GetComponent<Collider>());
                arm.GetComponent<Renderer>().sharedMaterial = MHunter;
            }
            bool hasTorch = visual.GetComponentsInChildren<Light>(true).Any(l => l.name == "TorchLight");
            if (!hasTorch)
            {
                var torch = new GameObject("TorchLight").AddComponent<Light>();
                torch.transform.SetParent(visual, false);
                torch.transform.localPosition = new Vector3(0.38f, 1.4f, 0.6f);
                torch.transform.localRotation = Quaternion.Euler(8f, 0, 0);
                torch.type = LightType.Spot; torch.spotAngle = 46f; torch.innerSpotAngle = 20f; torch.range = 18f;
                torch.intensity = 6f; torch.color = new Color(1f, 0.93f, 0.8f); torch.shadows = LightShadows.None;
            }
        }

        static void AddSceneNet()
        {
            var active = SceneManager.GetActiveScene();
            foreach (var old in active.GetRootGameObjects().Where(g => g.name == "SceneNet").ToArray()) Object.DestroyImmediate(old);
            var systems = AssetDatabase.LoadAssetAtPath<GameObject>(SystemsPath);
            var playerNet = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerNetPath);
            if (systems == null || playerNet == null) Warn($"missing net prefabs (systems={systems != null} playerNet={playerNet != null}) — run NetBuilder.BuildAll first");
            var go = new GameObject("SceneNet");
            var sn = go.AddComponent<SceneNet>();
            sn.playerPrefab = playerNet; sn.trialPrefab = null; sn.soloSpawnInCar3 = false;
            go.AddComponent<DevAutoStart>().systemsPrefab = systems;
        }

        /// <summary>In-scene NetworkObjects get their GlobalObjectIdHash in OnValidate, which needs the saved scene.</summary>
        static void FixSceneHashes(Scene scene)
        {
            var mi = typeof(NetworkObject).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var fi = typeof(NetworkObject).GetField("GlobalObjectIdHash", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            foreach (var root in scene.GetRootGameObjects())
                foreach (var no in root.GetComponentsInChildren<NetworkObject>(true))
                {
                    mi?.Invoke(no, null);
                    EditorUtility.SetDirty(no);
                    var h = fi?.GetValue(no);
                    Log($"{scene.name}/{no.name} GlobalObjectIdHash={h}");
                    if (h is uint u && u == 0) Debug.LogError($"[CarParkLogic] {no.name} has GlobalObjectIdHash 0");
                }
            EditorSceneManager.MarkSceneDirty(scene);
        }

        static void Bake(NavMeshSurface surf, string assetPath)
        {
            surf.RemoveData();
            surf.navMeshData = null;
            surf.BuildNavMesh();
            var data = surf.navMeshData;
            if (data == null) { Debug.LogError("[CarParkLogic] NavMesh bake produced no data"); return; }
            if (AssetDatabase.LoadAssetAtPath<NavMeshData>(assetPath) != null) AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(data, assetPath);
            surf.navMeshData = AssetDatabase.LoadAssetAtPath<NavMeshData>(assetPath);
            surf.AddData();
            EditorUtility.SetDirty(surf);
            var tri = NavMesh.CalculateTriangulation();
            Log($"NavMesh baked: {tri.vertices.Length} verts, {tri.indices.Length / 3} tris -> {assetPath}");
        }

        static void AddToBuildSettings(string path)
        {
            if (EditorBuildSettings.scenes.Any(s => s.path == path)) return;
            EditorBuildSettings.scenes = EditorBuildSettings.scenes.Append(new EditorBuildSettingsScene(path, true)).ToArray();
            Log("added to build settings: " + path);
        }

        // ================================================================== art scene injection
        static void InjectArt(CarParkConfig config)
        {
            if (!File.Exists(ArtPath)) { Log($"{ArtPath} not found yet — greybox only"); return; }
            var scene = EditorSceneManager.OpenScene(ArtPath, OpenSceneMode.Single);
            var m = CarParkMarkers.Read(scene);
            var missing = m.Missing(4);
            if (missing.Count > 0)
            {
                Warn($"NOT injecting into {ArtPath}: missing {string.Join(", ", missing)}");
                return;
            }
            foreach (var w in m.Warnings()) Warn("art scene: " + w);
            Vector3 h0 = m.HunterStarts.Count > 0 ? m.HunterStarts[0].position : Vector3.zero;
            Vector3 h1 = m.HunterStarts.Count > 1 ? m.HunterStarts[m.HunterStarts.Count - 1].position : h0;
            AddTrialAndHunters(scene, config, h0, h1);
            if (!scene.GetRootGameObjects().Any(g => g.GetComponentInChildren<SceneNet>(true) != null)) AddSceneNet();
            var surf = Object.FindObjectsByType<NavMeshSurface>(FindObjectsInactive.Include).FirstOrDefault(s => s.gameObject.scene == scene);
            if (surf == null || surf.navMeshData == null) Warn("art scene has no baked NavMeshSurface — the hunter cannot move there");
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AddToBuildSettings(ArtPath);
            FixSceneHashes(scene);
            EditorSceneManager.SaveScene(scene);
            Log($"injected CarParkTrial + Hunter_0/1 into {ArtPath}");
            Report(scene);
        }

        // ================================================================== report (marker + NavMesh reachability)
        static void Report(Scene scene)
        {
            var m = CarParkMarkers.Read(scene);
            int sp = m.Spawns.Count(s => s != null);
            int alarmCars = m.Cars.Count(c => c.Alarm != null);
            int patrol = m.Patrol.Values.Sum(l => l.Count);
            Log($"{scene.name} markers: SP {sp}, HS {m.HunterStarts.Count}, PT {patrol} on {m.Patrol.Count} levels, FZ {m.Fuses.Count}, cars {m.Cars.Count} ({alarmCars} alarm), " +
                $"ST {m.Stairs.Count}, HD {m.Hides.Count}, TH {m.Throwables.Count}, panel {(m.Panel != null)}, shutter {(m.Shutter != null)}");
            var miss = m.Missing(4);
            if (miss.Count > 0) Warn("missing: " + string.Join(", ", miss));
            foreach (var w in m.Warnings()) Warn(w);
            var start = m.Spawns.FirstOrDefault(s => s != null);
            if (start == null) return;
            if (!NavMesh.SamplePosition(start.position, out var sHit, 2f, NavMesh.AllAreas)) { Warn("SP_0 is not on the NavMesh"); return; }
            var path = new NavMeshPath();
            int ok = 0, bad = 0;
            var fails = new List<string>();
            void Try(string what, Vector3 p, float r = 2.5f)
            {
                if (!NavSnap.Sample(p, out var hit, r) || Mathf.Abs(hit.position.y - p.y) > 1.6f) { bad++; fails.Add(what + " (off-mesh)"); return; }
                if (NavMesh.CalculatePath(sHit.position, hit.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete) ok++;
                else { bad++; fails.Add($"{what} ({path.status})"); }
            }
            foreach (var f in m.Fuses) Try(f.name, f.position);
            if (m.Panel != null) Try("CTRL_Shutter", m.Panel.position + m.Panel.forward * 0.8f);
            foreach (var h in m.HunterStarts) Try(h.name, h.position);
            foreach (var kv in m.Patrol) foreach (var p in kv.Value) Try(p.name, p.position);
            foreach (var h in m.Hides) Try(h.name, h.position);
            foreach (var t in m.Throwables) Try(t.name, t.position);
            Log($"NavMesh reachability from SP_0: {ok} ok, {bad} unreachable{(fails.Count > 0 ? ": " + string.Join(", ", fails) : "")}");
        }

        // ================================================================== primitives
        static GameObject Box(string name, Transform parent, Vector3 pos, Vector3 size, Material m)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
            g.name = name;
            if (parent != null) g.transform.SetParent(parent, false);
            g.transform.localPosition = pos; g.transform.localScale = size;
            var r = g.GetComponent<Renderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.Off;
            g.isStatic = true;
            return g;
        }

        /// <summary>Solid, but never NavMesh (roofs, caps): keeps SamplePosition from snapping up there.</summary>
        static GameObject NoWalk(GameObject g)
        {
            var mod = g.AddComponent<NavMeshModifier>();
            mod.overrideArea = true; mod.area = 1;
            return g;
        }

        static void Strip(string name, Transform parent, Vector3 pos, Vector3 size, Material m)
        {
            var g = Box(name, parent, pos, size, m);
            Object.DestroyImmediate(g.GetComponent<Collider>());
        }

        /// <summary>A slab whose TOP surface runs along the centreline a → b (parent-local).</summary>
        static GameObject Sloped(string name, Transform parent, Vector3 a, Vector3 b, float width, float thick, Material m, bool collider)
        {
            var d = b - a;
            var rot = Quaternion.LookRotation(d.normalized, Vector3.up);
            var g = Box(name, parent, (a + b) / 2 - rot * Vector3.up * (thick / 2), new Vector3(width, thick, d.magnitude), m);
            g.transform.localRotation = rot;
            if (!collider) Object.DestroyImmediate(g.GetComponent<Collider>());
            return g;
        }

        static void Rail(Transform parent, Vector3 a, Vector3 b, float height)
        {
            var up = Vector3.up * height;
            var d = b - a;
            if (d.sqrMagnitude < 1e-4f) return;
            var rot = Quaternion.LookRotation(d.normalized, Vector3.up);
            var g = Box("Rail", parent, (a + b) / 2 + rot * Vector3.up * 0f + Vector3.up * (height / 2), new Vector3(0.1f, height, d.magnitude), MRail);
            g.transform.localRotation = rot;
            // a tilted box of height h along a slope is shorter vertically; scale so the vertical extent is ~h
            float cos = Mathf.Max(0.5f, Vector3.Dot(rot * Vector3.up, Vector3.up));
            g.transform.localScale = new Vector3(0.1f, height / cos, d.magnitude);
        }

        static Transform Marker(Transform parent, string name, Vector3 pos, float yaw)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.position = pos; t.rotation = Quaternion.Euler(0, yaw, 0);
            return t;
        }
    }
}
