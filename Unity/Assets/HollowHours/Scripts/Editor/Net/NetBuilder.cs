using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HollowHours.Character;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using HollowHours.Trials;
using HollowHours.World;
using TMPro;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Netcode.Transports.UTP;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace HollowHours.EditorTools
{
    /// <summary>
    /// net owner's pipeline (docs/ARCHITECTURE.md). Idempotent, batchmode-safe:
    ///   -executeMethod HollowHours.EditorTools.NetBuilder.BuildAll
    /// Builds Prefabs/Net (PlayerNet variant, NetSession, placeholder player, prefab list), Prefabs/Trials/LastTrainTrial,
    /// Data/Trials/LastTrainConfig, Prefabs/Systems/Systems.prefab, Scenes/Title.unity, Scenes/LastTrain_Greybox.unity,
    /// injects SceneNet into CityTest_Alley01 / LastTrain (when its markers exist) and sets the build scene list.
    /// Also: BuildWindowsSmoke() (Win64 dev player for the automated multiplayer test), Screenshots().
    /// </summary>
    public static class NetBuilder
    {
        const string Root = "Assets/HollowHours";
        const string NetDir = Root + "/Prefabs/Net";
        const string TrialsDir = Root + "/Prefabs/Trials";
        const string GreyMatDir = Root + "/Prefabs/Trials/GreyboxMaterials";
        const string SystemsDir = Root + "/Prefabs/Systems";
        const string DataTrialsDir = Root + "/Data/Trials";
        const string SystemsPath = SystemsDir + "/Systems.prefab";
        const string PlayerRootPath = Root + "/Prefabs/Player/PlayerRoot.prefab";
        const string CameraRigPath = SystemsDir + "/CameraRig.prefab";
        const string TouchHudPath = Root + "/Prefabs/UI/TouchHUD.prefab";
        const string ThemePath = Root + "/UI/HHTheme.asset";
        const string DevPlayerPath = NetDir + "/DevPlayerRoot.prefab";
        const string PlayerNetPath = NetDir + "/PlayerNet.prefab";
        const string NetSessionPath = NetDir + "/NetSession.prefab";
        const string PrefabListPath = NetDir + "/HH_NetworkPrefabs.asset";
        const string TrialPrefabPath = TrialsDir + "/LastTrainTrial.prefab";
        const string ConfigPath = DataTrialsDir + "/LastTrainConfig.asset";
        const string TitlePath = Root + "/Scenes/Title.unity";
        const string GreyboxPath = Root + "/Scenes/LastTrain_Greybox.unity";
        const string AlleyPath = Root + "/Scenes/CityTest_Alley01.unity";
        const string LastTrainPath = Root + "/Scenes/LastTrain.unity";
        const string DataLoopDir = Root + "/Data/Loop";
        const string LastTrainDefPath = DataTrialsDir + "/thread_02_last_train.asset";

        static void Log(string m) => Debug.Log("[NetBuilder] " + m);

        [MenuItem("Hollow Hours/Net/Build All (net)")]
        public static void BuildAll()
        {
            var t0 = DateTime.Now;
            Folders();
            var config = BuildConfig();
            BuildLastTrainDefinition();
            var registry = RefreshTrialRegistry();
            var loopConfig = BuildLoopConfig();
            var loopArt = BuildLoopArt();
            var storyConfig = BuildStoryConfig();
            var dev = BuildDevPlayer();
            var playerNet = BuildPlayerNet(dev);
            var session = BuildNetSession(loopConfig, storyConfig);
            var trial = BuildTrialPrefab(config);
            var list = BuildPrefabList(playerNet, session, trial);
            var systems = BuildSystems(list, playerNet, session, registry, loopConfig, loopArt);
            BuildGreybox(systems, playerNet, trial);
            BuildTitle(systems);
            if (File.Exists(AlleyPath)) InjectScene(AlleyPath, systems, playerNet, null, false);
            if (File.Exists(LastTrainPath)) InjectScene(LastTrainPath, systems, playerNet, trial, true, requireTrainMarkers: true);
            SetBuildScenes();
            AssetDatabase.SaveAssets();
            Log($"DONE in {(DateTime.Now - t0).TotalSeconds:F0} s");
        }

        static void Folders()
        {
            foreach (var d in new[] { Root + "/Prefabs", NetDir, TrialsDir, GreyMatDir, SystemsDir, Root + "/Data", DataTrialsDir, DataLoopDir, Root + "/Data/Story", Root + "/Scenes" })
                if (!AssetDatabase.IsValidFolder(d))
                {
                    var parent = Path.GetDirectoryName(d).Replace('\\', '/');
                    AssetDatabase.CreateFolder(parent, Path.GetFileName(d));
                }
        }

        // ================================================================== assets
        static LastTrainConfig BuildConfig()
        {
            var c = AssetDatabase.LoadAssetAtPath<LastTrainConfig>(ConfigPath);
            if (c == null)
            {
                c = ScriptableObject.CreateInstance<LastTrainConfig>();
                AssetDatabase.CreateAsset(c, ConfigPath);
                Log("created " + ConfigPath);
            }
            // M3 human tuning (docs/LOOP.md "Last Train tuning"); re-applied so older assets pick it up.
            if (c.startDistance != 7200f || c.runawayIntervalSeconds != 8f || c.sparkPeriod != 4.5f)
            {
                Log($"LastTrainConfig retuned: startDistance {c.startDistance}->7200, runaway every {c.runawayIntervalSeconds}->8 s, sparkPeriod {c.sparkPeriod}->4.5 s");
                c.startDistance = 7200f; c.runawayIntervalSeconds = 8f; c.sparkPeriod = 4.5f;
                EditorUtility.SetDirty(c);
            }
            return c;
        }

        // ================================================================== loop assets (M3)
        /// <summary>Last Train's TrialDefinition (Thread II, story order 1 = chapter 1 "Blackout").</summary>
        static TrialDefinition BuildLastTrainDefinition()
        {
            var d = AssetDatabase.LoadAssetAtPath<TrialDefinition>(LastTrainDefPath);
            bool created = d == null;
            if (created) { d = ScriptableObject.CreateInstance<TrialDefinition>(); AssetDatabase.CreateAsset(d, LastTrainDefPath); }
            d.Id = SceneFlow.LastTrainId;
            d.House = House.Thread;
            d.Rank = 2;
            d.TitleJP = "終電";
            d.TitleEN = "Last Train";
            d.BlurbEN = "The last train out of Shibuya will not stop. Restore the power, cut the dead weight loose, and brake before the end of the line.";
            d.BlurbJP = "渋谷発の終電が止まらない。電源を戻し、重い車両を切り離し、終点の前でブレーキをかけろ。";
            d.ScenePath = LastTrainPath;
            d.MinPlayers = 1; d.MaxPlayers = 6;
            d.StoryPath = true;
            d.StoryOrder = 1;
            d.RevivesPerPlayer = 1;
            EditorUtility.SetDirty(d);
            if (created) Log("created " + LastTrainDefPath);
            return d;
        }

        /// <summary>Bake every TrialDefinition under Data/Trials into Data/Loop/TrialRegistry.asset (sorted).</summary>
        [MenuItem("Hollow Hours/Loop/Refresh Trial Registry")]
        public static TrialRegistry RefreshTrialRegistry()
        {
            if (!AssetDatabase.IsValidFolder(DataLoopDir)) AssetDatabase.CreateFolder(Root + "/Data", "Loop");
            var reg = AssetDatabase.LoadAssetAtPath<TrialRegistry>(TrialRegistry.AssetPath);
            if (reg == null) { reg = ScriptableObject.CreateInstance<TrialRegistry>(); AssetDatabase.CreateAsset(reg, TrialRegistry.AssetPath); }
            var defs = AssetDatabase.FindAssets("t:TrialDefinition", new[] { DataTrialsDir })
                .Select(g => AssetDatabase.LoadAssetAtPath<TrialDefinition>(AssetDatabase.GUIDToAssetPath(g)))
                .Where(d => d != null && !string.IsNullOrEmpty(d.Id))
                .GroupBy(d => d.Id).Select(g => g.First())
                .OrderBy(d => d.StoryOrder).ThenBy(d => (int)d.House).ThenBy(d => d.Rank).ThenBy(d => d.Id, StringComparer.Ordinal)
                .ToList();
            reg.trials = defs;
            EditorUtility.SetDirty(reg);
            AssetDatabase.SaveAssets();
            foreach (var d in defs)
            {
                bool scene = !string.IsNullOrEmpty(d.ScenePath) && (File.Exists(d.ScenePath) || File.Exists(GreyboxOf(d.ScenePath)));
                Log($"registry: {d.Id} ({d.House} {d.Rank}, story {d.StoryOrder}) scene={(scene ? d.ScenePath : "MISSING " + d.ScenePath)}");
            }
            Log($"trial registry: {defs.Count} trial(s)");
            return reg;
        }

        static string GreyboxOf(string scenePath) =>
            string.IsNullOrEmpty(scenePath) ? "" : scenePath.Substring(0, scenePath.Length - ".unity".Length) + "_Greybox.unity";

        /// <summary>Materials for the hub Lanterns and the red light (referenced from Systems so they are in every build).</summary>
        static LoopArt BuildLoopArt()
        {
            var a = AssetDatabase.LoadAssetAtPath<LoopArt>(LoopArt.AssetPath);
            if (a == null) { a = ScriptableObject.CreateInstance<LoopArt>(); AssetDatabase.CreateAsset(a, LoopArt.AssetPath); }
            Material LitMat(string name, Color c, float smooth, bool emissive)
            {
                var path = $"{DataLoopDir}/{name}.mat";
                var m = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (m == null) { m = new Material(Shader.Find("Universal Render Pipeline/Lit")); AssetDatabase.CreateAsset(m, path); }
                m.SetColor("_BaseColor", c); m.SetFloat("_Smoothness", smooth);
                if (emissive) { m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", c); m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None; }
                EditorUtility.SetDirty(m);
                return m;
            }
            a.paper = LitMat("LoopPaper", new Color(0.95f, 0.85f, 0.75f), 0.1f, true);
            a.lacquer = LitMat("LoopLacquer", new Color(0.04f, 0.03f, 0.03f), 0.65f, false);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(DataLoopDir + "/HH_LoopGlow.shader");
            if (shader != null)
            {
                var gp = DataLoopDir + "/LoopGlow.mat";
                var g = AssetDatabase.LoadAssetAtPath<Material>(gp);
                if (g == null) { g = new Material(shader); AssetDatabase.CreateAsset(g, gp); }
                g.shader = shader;
                EditorUtility.SetDirty(g);
                a.glow = g;
            }
            else Debug.LogWarning("[NetBuilder] HH_LoopGlow.shader missing: Lantern beams and the red light shaft will be skipped");
            EditorUtility.SetDirty(a);
            Log($"LoopArt: paper, lacquer, glow={(a.glow != null ? "HH_LoopGlow" : "none")}");
            return a;
        }

        static LoopConfig BuildLoopConfig()
        {
            var c = AssetDatabase.LoadAssetAtPath<LoopConfig>(LoopConfig.AssetPath);
            if (c == null) { c = ScriptableObject.CreateInstance<LoopConfig>(); AssetDatabase.CreateAsset(c, LoopConfig.AssetPath); Log("created " + LoopConfig.AssetPath); }
            // PLAYTEST (wave 3): the 45 s day had nothing to do in it (scavenging comes later): 25 s, the host can still end it early
            if (Mathf.Approximately(c.daySeconds, 45f)) { c.daySeconds = 25f; EditorUtility.SetDirty(c); Log("LoopConfig.daySeconds 45 -> 25"); }
            return c;
        }

        static Material Mat(string name, Color c, float smooth = 0.25f, Color? emission = null)
        {
            var path = $"{GreyMatDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null)
            {
                m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(m, path);
            }
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smooth);
            if (emission.HasValue)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission.Value);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            }
            EditorUtility.SetDirty(m);
            return m;
        }

        /// <summary>Placeholder player (used only while the player owner's PlayerRoot.prefab is missing).</summary>
        static GameObject BuildDevPlayer()
        {
            var go = new GameObject("DevPlayerRoot");
            var cc = go.AddComponent<CharacterController>();
            cc.height = 1.7f; cc.radius = 0.3f; cc.center = new Vector3(0, 0.85f, 0); cc.stepOffset = 0.35f;
            go.AddComponent<DevMotor>();
            go.AddComponent<DevInteractor>();
            var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "Body"; body.transform.SetParent(go.transform, false);
            body.transform.localPosition = new Vector3(0, 0.9f, 0); body.transform.localScale = new Vector3(0.6f, 0.85f, 0.6f);
            UnityEngine.Object.DestroyImmediate(body.GetComponent<Collider>());
            body.GetComponent<Renderer>().sharedMaterial = Mat("DevPlayer", new Color(0.7f, 0.68f, 0.64f));
            var nose = GameObject.CreatePrimitive(PrimitiveType.Cube);
            nose.name = "Facing"; nose.transform.SetParent(body.transform, false);
            nose.transform.localPosition = new Vector3(0, 0.45f, 0.45f); nose.transform.localScale = new Vector3(0.5f, 0.12f, 0.3f);
            UnityEngine.Object.DestroyImmediate(nose.GetComponent<Collider>());
            nose.GetComponent<Renderer>().sharedMaterial = Mat("Accent", new Color(0.78f, 0.16f, 0.23f));
            var p = PrefabUtility.SaveAsPrefabAsset(go, DevPlayerPath);
            UnityEngine.Object.DestroyImmediate(go);
            return p;
        }

        static GameObject BuildPlayerNet(GameObject devPlayer)
        {
            var playerRoot = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerRootPath);
            var baseP = playerRoot != null ? playerRoot : devPlayer;
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerNetPath);
            if (existing != null && PrefabUtility.GetCorrespondingObjectFromSource(existing) != baseP)
            {
                AssetDatabase.DeleteAsset(PlayerNetPath);
                existing = null;
                Log("PlayerNet base changed -> recreating the variant");
            }
            GameObject inst;
            if (existing == null) inst = (GameObject)PrefabUtility.InstantiatePrefab(baseP);
            else inst = PrefabUtility.LoadPrefabContents(PlayerNetPath);
            inst.name = "PlayerNet";

            var no = Get<NetworkObject>(inst);
            no.DontDestroyWithOwner = false;
            no.AutoObjectParentSync = false;
            var nt = Get<NetworkTransform>(inst);
            nt.AuthorityMode = NetworkTransform.AuthorityModes.Owner;
            nt.SyncRotAngleX = false; nt.SyncRotAngleZ = false;
            nt.SyncScaleX = nt.SyncScaleY = nt.SyncScaleZ = false;
            nt.Interpolate = true;
            nt.InLocalSpace = false;
            Get<PlayerVitals>(inst);
            Get<PlayerNetSync>(inst);
            Get<ReviveInteractable>(inst);
            Get<ShadeController>(inst);
            // The real PlayerAvatar should not spawn its default survivor before the network value arrives.
            var avatarT = Refl.T("HollowHours.Player.PlayerAvatar");
            if (avatarT != null)
            {
                var av = inst.GetComponent(avatarT);
                if (av != null)
                {
                    var f = avatarT.GetField("spawnDefaultOnStart"); if (f != null) f.SetValue(av, false);
                    var cf = avatarT.GetField("catalog");
                    var cat = AssetDatabase.LoadAssetAtPath<SurvivorCatalog>(SurvivorCatalog.AssetPath);
                    if (cf != null && cat != null && cf.GetValue(av) == null) cf.SetValue(av, cat);
                }
            }

            GameObject prefab;
            if (existing == null) { prefab = PrefabUtility.SaveAsPrefabAsset(inst, PlayerNetPath); UnityEngine.Object.DestroyImmediate(inst); }
            else { prefab = PrefabUtility.SaveAsPrefabAsset(inst, PlayerNetPath); PrefabUtility.UnloadPrefabContents(inst); }
            FixHash(PlayerNetPath);
            Log($"PlayerNet = variant of {AssetDatabase.GetAssetPath(baseP)}");
            return AssetDatabase.LoadAssetAtPath<GameObject>(PlayerNetPath);
        }

        static T Get<T>(GameObject go) where T : Component
        {
            var c = go.GetComponent<T>();
            return c != null ? c : go.AddComponent<T>();
        }

        static GameObject SimpleNetPrefab<T>(string path, string name, Action<T> setup = null) where T : Component
        {
            var go = new GameObject(name);
            go.AddComponent<NetworkObject>();
            var c = go.AddComponent<T>();
            setup?.Invoke(c);
            PrefabUtility.SaveAsPrefabAsset(go, path);
            UnityEngine.Object.DestroyImmediate(go);
            FixHash(path);
            return AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        static GameObject BuildNetSession(LoopConfig loopConfig, HollowHours.Story.StoryConfig storyConfig) =>
            SimpleNetPrefab<NetSession>(NetSessionPath, "NetSession", s =>
            {
                s.gameObject.AddComponent<Campaign>().config = loopConfig;
                s.gameObject.AddComponent<HollowHours.Story.StoryDirector>().config = storyConfig;
            });

        /// <summary>Data/Story/StoryConfig.asset (timings + the watcher model for the opening; docs/STORY.md).</summary>
        static HollowHours.Story.StoryConfig BuildStoryConfig()
        {
            var path = HollowHours.Story.StoryConfig.AssetPath;
            var c = AssetDatabase.LoadAssetAtPath<HollowHours.Story.StoryConfig>(path);
            if (c == null) { c = ScriptableObject.CreateInstance<HollowHours.Story.StoryConfig>(); AssetDatabase.CreateAsset(c, path); Log("created " + path); }
            var hunter = AssetDatabase.LoadAssetAtPath<GameObject>(Root + "/Prefabs/Characters/Hunter.prefab");
            if (c.watcherPrefab != hunter && hunter != null) { c.watcherPrefab = hunter; EditorUtility.SetDirty(c); }
            Log($"StoryConfig: watcher={(c.watcherPrefab != null ? c.watcherPrefab.name : "torch only")}");
            return c;
        }

        static GameObject BuildTrialPrefab(LastTrainConfig config) =>
            SimpleNetPrefab<LastTrainTrial>(TrialPrefabPath, "LastTrainTrial", t => t.config = config);

        /// <summary>NGO generates GlobalObjectIdHash in NetworkObject.OnValidate; make sure it ran for batch-saved prefabs.</summary>
        static void FixHash(string path)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var no = go != null ? go.GetComponent<NetworkObject>() : null;
            if (no == null) return;
            typeof(NetworkObject).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.Invoke(no, null);
            EditorUtility.SetDirty(no);
            AssetDatabase.SaveAssets();
            var h = typeof(NetworkObject).GetField("GlobalObjectIdHash", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(no);
            Log($"{Path.GetFileName(path)} GlobalObjectIdHash={h}");
            if (h is uint u && u == 0) Debug.LogError($"[NetBuilder] {path} has GlobalObjectIdHash 0");
        }

        static NetworkPrefabsList BuildPrefabList(params GameObject[] prefabs)
        {
            var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(PrefabListPath);
            if (list == null)
            {
                list = ScriptableObject.CreateInstance<NetworkPrefabsList>();
                AssetDatabase.CreateAsset(list, PrefabListPath);
            }
            foreach (var p in list.PrefabList.ToArray()) list.Remove(p);
            // M3: every prefab with a root NetworkObject under Assets/HollowHours/Prefabs (other owners' trials included),
            // so a new trial only needs its prefab saved before BuildAll.
            var all = new List<GameObject>(prefabs.Where(p => p != null));
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { Root + "/Prefabs" }))
            {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (go != null && go.GetComponent<NetworkObject>() != null && !all.Contains(go)) all.Add(go);
            }
            prefabs = all.ToArray();
            foreach (var p in prefabs) list.Add(new NetworkPrefab { Prefab = p });
            EditorUtility.SetDirty(list);
            AssetDatabase.SaveAssets();
            Log($"network prefab list: {string.Join(", ", prefabs.Where(p => p != null).Select(p => p.name))}");
            return list;
        }

        // ================================================================== Systems
        static GameObject BuildSystems(NetworkPrefabsList list, GameObject playerNet, GameObject session, TrialRegistry registry, LoopConfig loopConfig, LoopArt loopArt)
        {
            var root = new GameObject("Systems");
            var utp = root.AddComponent<UnityTransport>();
            var nm = root.AddComponent<NetworkManager>();
            nm.NetworkConfig = new NetworkConfig
            {
                NetworkTransport = utp,
                TickRate = 30,
                ConnectionApproval = true,
                EnableSceneManagement = true,
                ForceSamePrefabs = true,
                PlayerPrefab = null,
                ClientConnectionBufferTimeout = 15,
                LoadSceneTimeOut = 120,
            };
            nm.NetworkConfig.Prefabs.NetworkPrefabsLists = new List<NetworkPrefabsList> { list };
            nm.RunInBackground = true;
            var sys = root.AddComponent<SystemsRoot>();
            root.AddComponent<SessionService>();
            sys.catalog = AssetDatabase.LoadAssetAtPath<SurvivorCatalog>(SurvivorCatalog.AssetPath);
            sys.playerNetPrefab = playerNet;
            sys.netSessionPrefab = session;
            sys.trialRegistry = registry;
            sys.loopConfig = loopConfig;
            sys.loopArt = loopArt;
            // Fonts: the player owner's theme (Noto Sans JP / Noto Serif JP TMP assets)
            var themeT = Refl.T("HollowHours.UI.UITheme");
            var theme = themeT != null ? AssetDatabase.LoadAssetAtPath(ThemePath, themeT) : null;
            if (theme != null)
            {
                sys.fontSans = themeT.GetField("sans")?.GetValue(theme) as TMP_FontAsset;
                sys.fontSerif = themeT.GetField("serif")?.GetValue(theme) as TMP_FontAsset;
            }

            var rig = AssetDatabase.LoadAssetAtPath<GameObject>(CameraRigPath);
            if (rig != null) ((GameObject)PrefabUtility.InstantiatePrefab(rig)).transform.SetParent(root.transform, false);
            else { var d = new GameObject("DevCameraRig"); d.transform.SetParent(root.transform, false); d.AddComponent<DevCameraRig>(); }
            // InputHub: on the CameraRig prefab root (player owner); add one only if it is nowhere in Systems.
            var hubT = Refl.T("HollowHours.Player.InputHub");
            if (hubT != null && root.GetComponentInChildren(hubT, true) == null)
            {
                var h = new GameObject("InputHub"); h.transform.SetParent(root.transform, false); h.AddComponent(hubT);
            }
            var hud = AssetDatabase.LoadAssetAtPath<GameObject>(TouchHudPath);
            if (hud != null) ((GameObject)PrefabUtility.InstantiatePrefab(hud)).transform.SetParent(root.transform, false);
            var g = new GameObject("GameHUD"); g.transform.SetParent(root.transform, false); g.AddComponent<GameHUD>();

            var p = PrefabUtility.SaveAsPrefabAsset(root, SystemsPath);
            UnityEngine.Object.DestroyImmediate(root);
            Log($"Systems.prefab: cameraRig={(rig != null ? "player" : "dev placeholder")} touchHUD={hud != null} catalog={sys.catalog != null} fonts={(sys.fontSans != null ? "theme TMP" : "OS fallback")}");
            return p;
        }

        // ================================================================== greybox
        static void BuildGreybox(GameObject systems, GameObject playerNet, GameObject trial)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var floor = Mat("Floor", new Color(0.23f, 0.24f, 0.25f), 0.35f);
            var wall = Mat("Wall", new Color(0.78f, 0.79f, 0.80f), 0.4f);
            var roof = Mat("Ceiling", new Color(0.86f, 0.87f, 0.86f), 0.2f);
            var seat = Mat("Seat", new Color(0.12f, 0.45f, 0.47f), 0.15f);  // teal line colour
            var gang = Mat("Gangway", new Color(0.12f, 0.12f, 0.13f), 0.2f);
            var ctrl = Mat("Control", new Color(0.85f, 0.65f, 0.12f), 0.3f, new Color(0.4f, 0.25f, 0.02f));
            var red = Mat("ControlRed", new Color(0.78f, 0.16f, 0.23f), 0.3f, new Color(0.35f, 0.02f, 0.04f));
            var lamp = Mat("Lamp", Color.white, 0.5f, new Color(1.6f, 1.55f, 1.45f));
            var ground = Mat("Ground", new Color(0.07f, 0.07f, 0.08f), 0.1f);

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.32f, 0.34f, 0.38f);
            RenderSettings.ambientEquatorColor = new Color(0.22f, 0.22f, 0.24f);
            RenderSettings.ambientGroundColor = new Color(0.08f, 0.08f, 0.09f);
            RenderSettings.fog = true; RenderSettings.fogMode = FogMode.Exponential; RenderSettings.fogDensity = 0.012f;
            RenderSettings.fogColor = new Color(0.03f, 0.035f, 0.05f);
            RenderSettings.skybox = null;

            var sun = new GameObject("Moonlight").AddComponent<Light>();
            sun.type = LightType.Directional; sun.intensity = 0.25f; sun.color = new Color(0.6f, 0.68f, 0.85f);
            sun.transform.rotation = Quaternion.Euler(55, 30, 0); sun.shadows = LightShadows.None;

            var cfg = AssetDatabase.LoadAssetAtPath<LastTrainConfig>(ConfigPath);
            float pitch = cfg.carPitch, len = cfg.carLength;
            var train = new GameObject("Train").transform;
            var cars = new Transform[6];
            for (int n = 1; n <= 6; n++)
            {
                var car = new GameObject("Car_" + n).transform;
                car.SetParent(train, false);
                car.localPosition = new Vector3(0, 0, -(n - 1) * pitch);
                cars[n - 1] = car;
                var shell = new GameObject("Shell").transform; shell.SetParent(car, false);
                // floor top y = 0, interior 2.6 x 2.3
                Box("Floor", shell, new Vector3(0, -0.1f, -len / 2), new Vector3(2.9f, 0.2f, len), floor);
                Box("Ceiling", shell, new Vector3(0, 2.35f, -len / 2), new Vector3(2.9f, 0.1f, len), roof);
                Box("WallL", shell, new Vector3(-1.35f, 1.15f, -len / 2), new Vector3(0.1f, 2.3f, len), wall);
                Box("WallR", shell, new Vector3(1.35f, 1.15f, -len / 2), new Vector3(0.1f, 2.3f, len), wall);
                // window band (dark, non-colliding decal strip)
                Strip("WindowsL", shell, new Vector3(-1.295f, 1.45f, -len / 2), new Vector3(0.01f, 0.75f, len - 1f), ground);
                Strip("WindowsR", shell, new Vector3(1.295f, 1.45f, -len / 2), new Vector3(0.01f, 0.75f, len - 1f), ground);
                EndWall(shell, 0f, n == 1, wall);
                EndWall(shell, -len, n == 6, wall);
                // longitudinal benches between the 4 door pairs, keep the breaker bay (car 2 mid, right) and release bays clear
                foreach (var (z0, z1) in new[] { (-1.6f, -3.2f), (-5.2f, -8.6f), (-11.4f, -14.8f), (-16.8f, -18.4f) })
                {
                    float zc = (z0 + z1) / 2, zl = Mathf.Abs(z1 - z0);
                    bool skipR = n == 2 && zc < -8f && zc > -12f;
                    Box("BenchL", shell, new Vector3(-1.05f, 0.22f, zc), new Vector3(0.5f, 0.44f, zl), seat);
                    if (!skipR) Box("BenchR", shell, new Vector3(1.05f, 0.22f, zc), new Vector3(0.5f, 0.44f, zl), seat);
                }
                for (int k = 0; k < 4; k++) Strip("Lamp" + k, shell, new Vector3(0, 2.29f, -2.5f - k * 5f), new Vector3(0.25f, 0.02f, 3.2f), lamp);
                var lt = new GameObject("Light").AddComponent<Light>();
                lt.transform.SetParent(car, false); lt.transform.localPosition = new Vector3(0, 2.0f, -len / 2);
                lt.type = LightType.Point; lt.range = 13f; lt.intensity = 2.2f; lt.color = new Color(1f, 0.97f, 0.92f); lt.shadows = LightShadows.None;
                // gangway plate + bellows to the car in front (belongs to this, the rear car)
                if (n > 1)
                {
                    Box("GangwayFloor", shell, new Vector3(0, -0.1f, 0.25f), new Vector3(1.1f, 0.2f, 0.5f), gang);
                    Box("BellowsL", shell, new Vector3(-0.6f, 1.0f, 0.25f), new Vector3(0.1f, 2.0f, 0.5f), gang);
                    Box("BellowsR", shell, new Vector3(0.6f, 1.0f, 0.25f), new Vector3(0.1f, 2.0f, 0.5f), gang);
                    Box("BellowsTop", shell, new Vector3(0, 2.05f, 0.25f), new Vector3(1.3f, 0.1f, 0.5f), gang);
                }
                var markers = new GameObject("Markers").transform; markers.SetParent(car, false);
                if (n > 1) Marker(markers, "GANGWAY_Front", new Vector3(0, 1f, 0), 0);
                if (n < 6) Marker(markers, "GANGWAY_Rear", new Vector3(0, 1f, -len), 180);
                Marker(markers, "LCD_0", new Vector3(-1.28f, 2.05f, -5f), 90);
                Marker(markers, "LCD_1", new Vector3(1.28f, 2.05f, -5f), -90);
                Marker(markers, "LCD_2", new Vector3(-1.28f, 2.05f, -15f), 90);
                Marker(markers, "LCD_3", new Vector3(1.28f, 2.05f, -15f), -90);
                switch (n)
                {
                    case 1:
                        Box("CabConsole", shell, new Vector3(0.55f, 0.5f, -0.75f), new Vector3(1.3f, 1.0f, 0.9f), wall);
                        Control(markers, "CTRL_Brake", new Vector3(0.55f, 1.08f, -1.15f), 180, red);
                        break;
                    case 2:
                        Box("BreakerCabinet", shell, new Vector3(1.2f, 1.2f, -10f), new Vector3(0.2f, 1.6f, 0.9f), gang);
                        Control(markers, "CTRL_Breaker", new Vector3(1.05f, 1.2f, -10f), -90, ctrl);
                        Marker(markers, "FX_Sparks", new Vector3(1.05f, 1.6f, -10f), -90);
                        break;
                    case 4:
                        Control(markers, "CTRL_Brake2", new Vector3(-1.22f, 1.3f, -19.3f), 90, red);
                        break;
                    case 5:
                    case 6:
                        Control(markers, "CTRL_Release_" + n, new Vector3(-1.22f, 1.1f, -3f), 90, ctrl);
                        break;
                }
            }
            // track bed far below (falls are deadly long before it)
            Box("TrackBed", null, new Vector3(0, -1.6f, -150f), new Vector3(6f, 0.2f, 520f), ground);

            var spawns = new GameObject("PlayerSpawns").transform;
            for (int k = 0; k < 6; k++)
            {
                var sp = new GameObject("SP_" + k).transform; sp.SetParent(spawns, false);
                sp.position = new Vector3(0, 0, -k * pitch - len / 2);
            }

            var twGo = new GameObject("TrainWorld");
            var tw = twGo.AddComponent<TrainWorld>();
            tw.cars = cars;

            AddSceneNet(systems, playerNet, trial, true);
            EditorSceneManager.SaveScene(scene, GreyboxPath);
            Log("saved " + GreyboxPath);
        }

        static void EndWall(Transform shell, float z, bool solid, Material m)
        {
            if (solid) { Box("EndWall", shell, new Vector3(0, 1.15f, z), new Vector3(2.8f, 2.3f, 0.1f), m); return; }
            // door opening 1.0 m wide, 2.0 m tall at x = 0
            Box("EndWallL", shell, new Vector3(-0.95f, 1.15f, z), new Vector3(0.9f, 2.3f, 0.1f), m);
            Box("EndWallR", shell, new Vector3(0.95f, 1.15f, z), new Vector3(0.9f, 2.3f, 0.1f), m);
            Box("EndWallTop", shell, new Vector3(0, 2.15f, z), new Vector3(1.0f, 0.3f, 0.1f), m);
        }

        static GameObject Box(string name, Transform parent, Vector3 pos, Vector3 size, Material m)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Cube);
            g.name = name;
            if (parent != null) g.transform.SetParent(parent, false);
            g.transform.localPosition = pos; g.transform.localScale = size;
            g.GetComponent<Renderer>().sharedMaterial = m;
            GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.BatchingStatic);
            return g;
        }

        static void Strip(string name, Transform parent, Vector3 pos, Vector3 size, Material m)
        {
            var g = Box(name, parent, pos, size, m);
            UnityEngine.Object.DestroyImmediate(g.GetComponent<Collider>());
            g.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
        }

        static Transform Marker(Transform parent, string name, Vector3 pos, float yaw)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = pos; t.localRotation = Quaternion.Euler(0, yaw, 0);
            return t;
        }

        static void Control(Transform markers, string name, Vector3 pos, float yaw, Material m)
        {
            var t = Marker(markers, name, pos, yaw);
            var v = GameObject.CreatePrimitive(PrimitiveType.Cube);
            v.name = "Visual"; v.transform.SetParent(t, false);
            v.transform.localScale = new Vector3(0.3f, 0.35f, 0.12f);
            UnityEngine.Object.DestroyImmediate(v.GetComponent<Collider>());
            v.GetComponent<Renderer>().sharedMaterial = m;
        }

        static void AddSceneNet(GameObject systems, GameObject playerNet, GameObject trial, bool soloCar3)
        {
            foreach (var old in SceneManager.GetActiveScene().GetRootGameObjects().Where(g => g.name == "SceneNet").ToArray())
                UnityEngine.Object.DestroyImmediate(old);
            var go = new GameObject("SceneNet");
            var sn = go.AddComponent<SceneNet>();
            sn.playerPrefab = playerNet; sn.trialPrefab = trial; sn.soloSpawnInCar3 = soloCar3;
            go.AddComponent<DevAutoStart>().systemsPrefab = systems;
        }

        /// <summary>
        /// For trial owners' builders: make <paramref name="scenePath"/> a networked gameplay scene (SceneNet spawns players at
        /// PlayerSpawns/SP_n and <paramref name="trialPrefab"/> on the server; DevAutoStart lets it play on its own).
        /// Run NetBuilder.BuildAll first (it creates the Systems and PlayerNet prefabs). Saves and leaves the scene open.
        /// </summary>
        public static bool InjectSceneNet(string scenePath, GameObject trialPrefab)
        {
            var systems = AssetDatabase.LoadAssetAtPath<GameObject>(SystemsPath);
            var playerNet = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerNetPath);
            if (systems == null || playerNet == null || !File.Exists(scenePath)) { Debug.LogError($"[NetBuilder] InjectSceneNet({scenePath}): run NetBuilder.BuildAll first"); return false; }
            InjectScene(scenePath, systems, playerNet, trialPrefab, false);
            return true;
        }

        static void InjectScene(string path, GameObject systems, GameObject playerNet, GameObject trial, bool soloCar3, bool requireTrainMarkers = false)
        {
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            if (requireTrainMarkers && !ValidateTrainScene(path)) return;
            AddSceneNet(systems, playerNet, trial, soloCar3);
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Log($"injected SceneNet into {path} (trial={(trial != null ? trial.name : "none")}, spawns={(GameObject.Find("PlayerSpawns") != null)})");
        }

        /// <summary>
        /// Checks an art train scene before injecting the trial. Hard requirements (else not injected, the greybox is used):
        /// Train/Car_1..6 and PlayerSpawns/SP_0..1. Everything else is reported as a warning: the trial measures the
        /// train axis and car fronts from the scene at runtime, so a train facing -z, rotated or re-spaced still plays.
        /// </summary>
        static bool ValidateTrainScene(string path)
        {
            var tw = UnityEngine.Object.FindAnyObjectByType<TrainWorld>();
            var trainGo = GameObject.Find("Train");
            var train = trainGo != null ? trainGo.transform : null;
            var cars = new Transform[7];
            for (int n = 1; n <= 6; n++)
            {
                cars[n] = tw != null ? tw.GetCar(n) : null;
                if (cars[n] == null && train != null) cars[n] = train.Find("Car_" + n);
            }
            var spawns = GameObject.Find("PlayerSpawns");
            var missing = new List<string>();
            for (int n = 1; n <= 6; n++) if (cars[n] == null) missing.Add("Train/Car_" + n);
            if (spawns == null) missing.Add("PlayerSpawns");
            else for (int i = 0; i < 2; i++) if (spawns.transform.Find("SP_" + i) == null) missing.Add("PlayerSpawns/SP_" + i);
            if (missing.Count > 0) { Log($"{path}: not injected (the build uses LastTrain_Greybox) - missing {string.Join(", ", missing)}"); return false; }

            var warn = new List<string>();
            if (tw == null) warn.Add("no TrainWorld component");
            string[] ctrl = { "CTRL_Brake@1", "CTRL_Breaker@2", "CTRL_Brake2@4", "CTRL_Release_5@5", "CTRL_Release_6@6" };
            foreach (var c in ctrl)
            {
                var parts = c.Split('@'); int n = int.Parse(parts[1]);
                if (FindDeep(cars[n], parts[0]) == null) warn.Add($"{parts[0]} not under Car_{n}");
            }
            // layout: cars in order along one axis, ~carLength+gap apart
            var fwd = cars[1].position - cars[2].position; fwd.y = 0f;
            if (fwd.sqrMagnitude < 1f) warn.Add("Car_1 and Car_2 share a position");
            else
            {
                fwd.Normalize();
                float prev = 0f;
                for (int n = 2; n <= 6; n++)
                {
                    float z = Vector3.Dot(cars[n].position - cars[1].position, fwd);
                    float step = prev - z;
                    if (step < 15f || step > 26f) warn.Add($"Car_{n - 1}->Car_{n} spacing {step:0.0} m (expected ~20.5)");
                    prev = z;
                }
                float len = -prev + 20f;
                for (int i = 0; i < 6; i++)
                {
                    var sp = spawns.transform.Find("SP_" + i);
                    if (sp == null) continue;
                    float z = Vector3.Dot(sp.position - cars[1].position, fwd);
                    if (z > 0.5f || z < -len) warn.Add($"SP_{i} is outside the train (train z {z:0.0})");
                }
                Log($"{path}: train axis (car 6 -> car 1) = {fwd}, length {len:0} m");
            }
            foreach (var w in warn) Log($"WARNING {path}: {w}");
            return true;
        }

        static Transform FindDeep(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            foreach (Transform c in root) { var f = FindDeep(c, name); if (f != null) return f; }
            return null;
        }

        // ================================================================== Title
        static void BuildTitle(GameObject systems)
        {
            // Read the alley's look so the Title (active scene) renders the additive backdrop the same way.
            bool haveAlley = File.Exists(AlleyPath);
            var rs = new RenderCopy();
            if (haveAlley)
            {
                var alley = EditorSceneManager.OpenScene(AlleyPath, OpenSceneMode.Single);
                rs.Read();
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (haveAlley) rs.Write();
            else { RenderSettings.ambientMode = AmbientMode.Flat; RenderSettings.ambientLight = new Color(0.05f, 0.05f, 0.06f); }

            var camGo = new GameObject("TitleCamera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 50f; cam.nearClipPlane = 0.05f; cam.farClipPlane = 300f;
            cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.01f, 0.012f, 0.02f);
            cam.allowHDR = true;
            var acd = cam.GetUniversalAdditionalCameraData();
            acd.renderPostProcessing = true; acd.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            camGo.AddComponent<AudioListener>();
            camGo.transform.position = new Vector3(0, 1.6f, 0);

            var ts = new GameObject("Title").AddComponent<TitleScreen>();
            ts.systemsPrefab = systems;
            ts.titleCamera = cam;
            ts.backdropScene = SceneFlow.Alley;
            var credits = Path.Combine(Application.dataPath, "../../docs/CREDITS.md");
            ts.creditsText = File.Exists(credits) ? File.ReadAllText(credits) : "";
            ts.versionText = "M3 dev build · " + DateTime.Now.ToString("yyyy-MM-dd");
            EditorSceneManager.SaveScene(scene, TitlePath);
            Log("saved " + TitlePath + (haveAlley ? " (render settings copied from the alley)" : ""));
        }

        class RenderCopy
        {
            bool fog; FogMode fogMode; Color fogColor; float fogDensity, fogStart, fogEnd;
            AmbientMode ambMode; Color ambSky, ambEq, ambGround, ambLight; float ambIntensity;
            Material skybox; DefaultReflectionMode reflMode; float reflIntensity; Texture reflTex; int reflBounces;
            public void Read()
            {
                fog = RenderSettings.fog; fogMode = RenderSettings.fogMode; fogColor = RenderSettings.fogColor;
                fogDensity = RenderSettings.fogDensity; fogStart = RenderSettings.fogStartDistance; fogEnd = RenderSettings.fogEndDistance;
                ambMode = RenderSettings.ambientMode; ambSky = RenderSettings.ambientSkyColor; ambEq = RenderSettings.ambientEquatorColor;
                ambGround = RenderSettings.ambientGroundColor; ambLight = RenderSettings.ambientLight; ambIntensity = RenderSettings.ambientIntensity;
                skybox = RenderSettings.skybox; reflMode = RenderSettings.defaultReflectionMode; reflIntensity = RenderSettings.reflectionIntensity;
                reflTex = RenderSettings.customReflectionTexture; reflBounces = RenderSettings.reflectionBounces;
            }
            public void Write()
            {
                RenderSettings.fog = fog; RenderSettings.fogMode = fogMode; RenderSettings.fogColor = fogColor;
                RenderSettings.fogDensity = fogDensity; RenderSettings.fogStartDistance = fogStart; RenderSettings.fogEndDistance = fogEnd;
                RenderSettings.ambientMode = ambMode; RenderSettings.ambientSkyColor = ambSky; RenderSettings.ambientEquatorColor = ambEq;
                RenderSettings.ambientGroundColor = ambGround; RenderSettings.ambientLight = ambLight; RenderSettings.ambientIntensity = ambIntensity;
                RenderSettings.skybox = skybox; RenderSettings.defaultReflectionMode = reflMode; RenderSettings.reflectionIntensity = reflIntensity;
                RenderSettings.customReflectionTexture = reflTex; RenderSettings.reflectionBounces = reflBounces;
            }
        }

        // ================================================================== build settings
        /// <summary>Title first (boot scene), the hub, Last Train; then keeps every scene other owners added, and adds any
        /// registered trial's scene (or its _Greybox) that is missing. Never drops someone else's scene.</summary>
        static void SetBuildScenes()
        {
            var paths = new List<string> { TitlePath };
            if (File.Exists(AlleyPath)) paths.Add(AlleyPath);
            if (File.Exists(LastTrainPath)) paths.Add(LastTrainPath);
            paths.Add(GreyboxPath);
            foreach (var s in EditorBuildSettings.scenes)
                if (s.enabled && File.Exists(s.path) && !paths.Contains(s.path)) paths.Add(s.path);
            var reg = AssetDatabase.LoadAssetAtPath<TrialRegistry>(TrialRegistry.AssetPath);
            if (reg != null)
                foreach (var d in reg.trials)
                {
                    if (d == null || string.IsNullOrEmpty(d.ScenePath)) continue;
                    foreach (var p in new[] { d.ScenePath, GreyboxOf(d.ScenePath) })
                        if (File.Exists(p) && !paths.Contains(p)) paths.Add(p);
                }
            EditorBuildSettings.scenes = paths.Select(p => new EditorBuildSettingsScene(p, true)).ToArray();
            Log("build scenes: " + string.Join(", ", paths.Select(Path.GetFileNameWithoutExtension)));
        }

        // ================================================================== Windows smoke-test player
        public static string SmokeDir => Environment.GetEnvironmentVariable("HH_SMOKE_DIR") ?? "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/loop/winbuild";

        /// <summary>Win64 Mono development player of the build scene list, for the automated 2-instance test. Switches back to Android.</summary>
        public static void BuildWindowsSmoke()
        {
            Directory.CreateDirectory(SmokeDir);
            var opts = new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                locationPathName = Path.Combine(SmokeDir, "HollowHours.exe"),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.Development,
            };
            var prevBackend = PlayerSettings.GetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone);
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            // D3D11 only: the default list also compiles every shader variant for D3D12 (twice the shader time, same test)
            bool prevAuto = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64);
            var prevApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 });
            BuildReport report;
            try { report = BuildPipeline.BuildPlayer(opts); }
            finally
            {
                PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, prevBackend);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, prevApis);
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, prevAuto);
            }
            Log($"Windows smoke build: {report.summary.result} errors={report.summary.totalErrors} size={report.summary.totalSize / 1048576} MB -> {opts.locationPathName}");
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
                Log("switched active build target back to Android");
            }
            if (Application.isBatchMode && report.summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
        }

        /// <summary>Repair after an interrupted Windows build: make Android the active build target again (no-op if it is).</summary>
        public static void EnsureAndroidTarget()
        {
            Log($"active build target: {EditorUserBuildSettings.activeBuildTarget}");
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
                Log("switched active build target back to Android");
            }
        }

        /// <summary>BuildAll + Windows smoke player in one Unity run.</summary>
        public static void BuildAllAndSmoke() { BuildAll(); BuildWindowsSmoke(); }

        // ================================================================== screenshots
        [MenuItem("Hollow Hours/Net/Screenshots (greybox)")]
        public static void Screenshots()
        {
            var dir = Path.Combine(Application.dataPath, "../../art/renders/net");
            Directory.CreateDirectory(dir);
            EditorSceneManager.OpenScene(GreyboxPath, OpenSceneMode.Single);
            var camGo = new GameObject("ShotCam");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 60; cam.nearClipPlane = 0.03f; cam.farClipPlane = 400;
            var shots = new (string name, Vector3 pos, Vector3 look)[]
            {
                ("greybox_car2_breaker", new Vector3(-0.6f, 1.6f, -25.5f), new Vector3(1.1f, 1.2f, -30.5f)),
                ("greybox_car5_to_car6", new Vector3(0f, 1.6f, -94f), new Vector3(0f, 1.0f, -110f)),
                ("greybox_cab", new Vector3(-0.4f, 1.6f, -6f), new Vector3(0.55f, 1.0f, -1.2f)),
                ("greybox_outside", new Vector3(9f, 6f, 8f), new Vector3(0f, 0f, -40f)),
            };
            foreach (var s in shots)
            {
                camGo.transform.position = s.pos; camGo.transform.LookAt(s.look);
                var rt = new RenderTexture(1600, 720, 24);
                cam.targetTexture = rt; cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(1600, 720, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, 1600, 720), 0, 0); tex.Apply();
                File.WriteAllBytes(Path.Combine(dir, s.name + ".png"), tex.EncodeToPNG());
                RenderTexture.active = null; cam.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(tex);
            }
            UnityEngine.Object.DestroyImmediate(camGo);
            Log("screenshots -> art/renders/net");
        }
    }
}
