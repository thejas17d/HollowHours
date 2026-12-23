// Hollow Hours — player owner's build entry point (contract: HollowHours.EditorTools.PlayerBuilder.BuildAll()).
// Builds: UI (fonts/theme/sprites/TouchHUD, see PlayerUIBuilder), Prefabs/Player/PlaceholderSurvivor.prefab,
// Prefabs/Player/PlayerRoot.prefab, Prefabs/Systems/CameraRig.prefab (CameraRig + InputHub on the root) and the
// dev graybox scene Scenes/Dev_PlayerTest.unity (moving platforms, narrow car, crouch tunnel, steps, a test lever).
// Batchmode:  -executeMethod HollowHours.EditorTools.PlayerBuilder.BuildAll
using System.IO;
using HollowHours.Character;
using HollowHours.Player;
using Unity.Cinemachine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace HollowHours.EditorTools
{
    public static class PlayerBuilder
    {
        public const string PlayerDir = "Assets/HollowHours/Prefabs/Player";
        public const string DevDir = PlayerDir + "/DevTest";
        public const string PlayerRootPath = PlayerDir + "/PlayerRoot.prefab";
        public const string PlaceholderPath = PlayerDir + "/PlaceholderSurvivor.prefab";
        public const string CameraRigPath = "Assets/HollowHours/Prefabs/Systems/CameraRig.prefab";
        public const string TestScenePath = "Assets/HollowHours/Scenes/Dev_PlayerTest.unity";

        [MenuItem("Hollow Hours/Player/Build All (player)")]
        public static void BuildAll()
        {
            Folders();
            PlayerUIBuilder.BuildAll();
            BuildPlaceholder();
            BuildPlayerRoot();
            BuildCameraRig();
            BuildTestScene();
            AssetDatabase.SaveAssets();
            Debug.Log("[PlayerBuilder] DONE");
        }

        static void Folders()
        {
            foreach (var d in new[] { "Assets/HollowHours/Prefabs", PlayerDir, DevDir, "Assets/HollowHours/Prefabs/Systems", "Assets/HollowHours/Prefabs/UI", "Assets/HollowHours/Scenes" })
                if (!AssetDatabase.IsValidFolder(d))
                    AssetDatabase.CreateFolder(Path.GetDirectoryName(d).Replace('\\', '/'), Path.GetFileName(d));
        }

        // ================================================================ materials
        static Material Lit(string name, Color c, float smooth = 0.3f, float metal = 0f, Color? emission = null, Texture2D tex = null, Vector2? tiling = null)
        {
            string path = $"{DevDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(Shader.Find("Universal Render Pipeline/Lit")); AssetDatabase.CreateAsset(m, path); }
            m.shader = Shader.Find("Universal Render Pipeline/Lit");
            m.SetColor("_BaseColor", c); m.SetFloat("_Smoothness", smooth); m.SetFloat("_Metallic", metal);
            m.SetTexture("_BaseMap", tex);
            if (tiling.HasValue) m.SetTextureScale("_BaseMap", tiling.Value);
            if (emission.HasValue) { m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", emission.Value); m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None; }
            else m.DisableKeyword("_EMISSION");
            EditorUtility.SetDirty(m);
            return m;
        }

        static Texture2D GridTexture()
        {
            string path = DevDir + "/T_DevGrid.png";
            const int N = 256;
            var t = new Texture2D(N, N, TextureFormat.RGBA32, true);
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    bool major = x < 3 || y < 3;
                    bool minor = (x % 64) < 1 || (y % 64) < 1;
                    float n = Mathf.PerlinNoise(x * 0.05f, y * 0.05f) * 0.06f;
                    float v = major ? 0.62f : minor ? 0.42f : 0.34f + n;
                    t.SetPixel(x, y, new Color(v, v, v * 1.02f, 1));
                }
            t.Apply();
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.wrapMode = TextureWrapMode.Repeat; imp.anisoLevel = 4; imp.mipmapEnabled = true; imp.sRGBTexture = true;
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // ================================================================ placeholder mannequin
        static GameObject Part(PrimitiveType type, string name, Transform parent, Vector3 pos, Vector3 scale, Material m, Vector3? euler = null)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos; go.transform.localScale = scale;
            go.transform.localRotation = Quaternion.Euler(euler ?? Vector3.zero);
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }

        static void BuildPlaceholder()
        {
            var jacket = Lit("M_Placeholder_Jacket", new Color(0.13f, 0.15f, 0.19f), 0.35f);
            var pants = Lit("M_Placeholder_Pants", new Color(0.08f, 0.08f, 0.09f), 0.25f);
            var skin = Lit("M_Placeholder_Skin", new Color(0.62f, 0.5f, 0.43f), 0.45f);
            var visor = Lit("M_Placeholder_Visor", new Color(0.02f, 0.02f, 0.02f), 0.9f, 0f, new Color(0.25f, 0.6f, 0.65f) * 0.6f);

            var root = new GameObject("PlaceholderSurvivor");
            var pose = new GameObject("Pose").transform; pose.SetParent(root.transform, false);
            pose.gameObject.AddComponent<PlaceholderPose>();
            var body = new System.Collections.Generic.List<Renderer>();
            var headR = new System.Collections.Generic.List<Renderer>();
            body.Add(Part(PrimitiveType.Capsule, "Torso", pose, new Vector3(0, 1.2f, 0), new Vector3(0.40f, 0.30f, 0.25f), jacket).GetComponent<Renderer>());
            body.Add(Part(PrimitiveType.Capsule, "Hips", pose, new Vector3(0, 0.92f, 0), new Vector3(0.34f, 0.14f, 0.22f), pants).GetComponent<Renderer>());
            body.Add(Part(PrimitiveType.Capsule, "LegL", pose, new Vector3(-0.1f, 0.46f, 0), new Vector3(0.15f, 0.44f, 0.15f), pants).GetComponent<Renderer>());
            body.Add(Part(PrimitiveType.Capsule, "LegR", pose, new Vector3(0.1f, 0.46f, 0), new Vector3(0.15f, 0.44f, 0.15f), pants).GetComponent<Renderer>());
            body.Add(Part(PrimitiveType.Capsule, "ArmL", pose, new Vector3(-0.27f, 1.13f, 0.02f), new Vector3(0.11f, 0.31f, 0.11f), jacket, new Vector3(0, 0, -6)).GetComponent<Renderer>());
            body.Add(Part(PrimitiveType.Capsule, "ArmR", pose, new Vector3(0.27f, 1.13f, 0.02f), new Vector3(0.11f, 0.31f, 0.11f), jacket, new Vector3(0, 0, 6)).GetComponent<Renderer>());
            body.Add(Part(PrimitiveType.Cube, "ShoeL", pose, new Vector3(-0.1f, 0.04f, 0.05f), new Vector3(0.11f, 0.08f, 0.26f), pants).GetComponent<Renderer>());
            body.Add(Part(PrimitiveType.Cube, "ShoeR", pose, new Vector3(0.1f, 0.04f, 0.05f), new Vector3(0.11f, 0.08f, 0.26f), pants).GetComponent<Renderer>());
            var head = Part(PrimitiveType.Sphere, "Head", pose, new Vector3(0, 1.62f, 0), new Vector3(0.21f, 0.24f, 0.23f), skin);
            body.Add(Part(PrimitiveType.Capsule, "Neck", pose, new Vector3(0, 1.48f, 0), new Vector3(0.1f, 0.06f, 0.1f), skin).GetComponent<Renderer>());
            headR.Add(head.GetComponent<Renderer>());
            headR.Add(Part(PrimitiveType.Cube, "Visor", head.transform, new Vector3(0, 0.05f, 0.42f), new Vector3(0.78f, 0.2f, 0.25f), visor).GetComponent<Renderer>());
            var eye = new GameObject("EyeAnchor").transform;
            eye.SetParent(pose, false); eye.localPosition = new Vector3(0, 1.63f, 0.09f);
            var cv = root.AddComponent<CharacterVisuals>();
            cv.EditorSetup("placeholder", null, head.transform, eye, headR.ToArray(), body.ToArray(), 1.75f);
            PrefabUtility.SaveAsPrefabAsset(root, PlaceholderPath);
            Object.DestroyImmediate(root);
        }

        // ================================================================ PlayerRoot
        static void BuildPlayerRoot()
        {
            var root = new GameObject("PlayerRoot");
            root.tag = "Player";
            var cc = root.AddComponent<CharacterController>();
            cc.height = 1.75f; cc.radius = 0.3f; cc.center = new Vector3(0, 0.875f, 0);
            cc.slopeLimit = 46f; cc.stepOffset = 0.35f; cc.skinWidth = 0.04f; cc.minMoveDistance = 0f;
            root.AddComponent<PlayerMotor>();
            root.AddComponent<PlayerAnimatorDriver>();
            root.AddComponent<Interactor>();
            var av = root.AddComponent<PlayerAvatar>();
            av.placeholderPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlaceholderPath);
            av.catalog = AssetDatabase.LoadAssetAtPath<HollowHours.Character.SurvivorCatalog>(HollowHours.Character.SurvivorCatalog.AssetPath);
            PrefabUtility.SaveAsPrefabAsset(root, PlayerRootPath);
            Object.DestroyImmediate(root);
        }

        // ================================================================ CameraRig
        static CinemachineCamera VCam(string name, Transform parent, float fov, float near, Transform target, bool thirdPerson, Vector3 shoulder, float distance)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var vc = go.AddComponent<CinemachineCamera>();
            var lens = LensSettings.Default; lens.FieldOfView = fov; lens.NearClipPlane = near; lens.FarClipPlane = 300f;
            vc.Lens = lens;
            vc.StandbyUpdate = CinemachineVirtualCameraBase.StandbyUpdateMode.Always;
            vc.Priority = 0;
            if (target != null) vc.Target.TrackingTarget = target;
            if (thirdPerson)
            {
                var tpf = go.AddComponent<CinemachineThirdPersonFollow>();
                tpf.ShoulderOffset = shoulder; tpf.VerticalArmLength = 0.08f; tpf.CameraSide = 1f; tpf.CameraDistance = distance;
                tpf.Damping = new Vector3(0.1f, 0.3f, 0.25f);
                var ob = tpf.AvoidObstacles;
                ob.Enabled = true;
                ob.CollisionFilter = Physics.DefaultRaycastLayers & ~(1 << 2) & ~(1 << 5); // not Ignore Raycast / UI
                ob.IgnoreTag = "Player";
                ob.CameraRadius = 0.2f; ob.DampingIntoCollision = 0f; ob.DampingFromCollision = 0.45f;
                tpf.AvoidObstacles = ob;
            }
            return vc;
        }

        static void BuildCameraRig()
        {
            var root = new GameObject("CameraRig");
            var rig = root.AddComponent<CameraRig>();
            root.AddComponent<InputHub>();

            var camGo = new GameObject("Main Camera"); camGo.tag = "MainCamera";
            camGo.transform.SetParent(root.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 52f; cam.nearClipPlane = 0.08f; cam.farClipPlane = 300f;
            cam.allowHDR = true; cam.allowMSAA = false; cam.clearFlags = CameraClearFlags.Skybox; cam.backgroundColor = Color.black;
            var acd = cam.GetUniversalAdditionalCameraData();
            acd.renderPostProcessing = true;
            acd.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
            acd.dithering = true; acd.stopNaN = false; acd.renderShadows = true;
            var brain = camGo.AddComponent<CinemachineBrain>();
            brain.UpdateMethod = CinemachineBrain.UpdateMethods.ManualUpdate;
            brain.BlendUpdateMethod = CinemachineBrain.BrainUpdateMethods.LateUpdate;
            brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, 0.45f);
            brain.ShowCameraFrustum = false;
            camGo.AddComponent<AudioListener>();

            var tppT = new GameObject("TPP_Target").transform; tppT.SetParent(root.transform, false);
            var specT = new GameObject("Spectate_Target").transform; specT.SetParent(root.transform, false);
            var tpp = VCam("CM_TPP", root.transform, rig.tppFov, rig.tppNear, tppT, true, new Vector3(rig.tppShoulderX, 0.12f, 0f), rig.tppDistance);
            var fpp = VCam("CM_FPP", root.transform, rig.fppFov, rig.fppNear, null, false, Vector3.zero, 0f);
            var spec = VCam("CM_Spectate", root.transform, rig.tppFov, rig.tppNear, specT, true, new Vector3(0f, 0.25f, 0f), rig.spectateDistance);
            tpp.Priority = 20;

            var so = new SerializedObject(rig);
            so.FindProperty("mainCamera").objectReferenceValue = cam;
            so.FindProperty("brain").objectReferenceValue = brain;
            so.FindProperty("tppCam").objectReferenceValue = tpp;
            so.FindProperty("fppCam").objectReferenceValue = fpp;
            so.FindProperty("spectateCam").objectReferenceValue = spec;
            so.FindProperty("tppTarget").objectReferenceValue = tppT;
            so.FindProperty("spectateTarget").objectReferenceValue = specT;
            so.ApplyModifiedPropertiesWithoutUndo();

            PrefabUtility.SaveAsPrefabAsset(root, CameraRigPath);
            Object.DestroyImmediate(root);
        }

        // ================================================================ dev graybox scene
        static GameObject Box(string name, Transform parent, Vector3 center, Vector3 size, Material m, float yaw = 0f, float pitch = 0f)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = center; go.transform.localScale = size;
            go.transform.localRotation = Quaternion.Euler(pitch, yaw, 0);
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }

        static Light PointLight(Transform parent, Vector3 p, Color c, float intensity, float range, bool shadows)
        {
            var l = new GameObject("Light").AddComponent<Light>();
            l.transform.SetParent(parent, false); l.transform.localPosition = p;
            l.type = LightType.Point; l.color = c; l.intensity = intensity; l.range = range;
            l.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            return l;
        }

        public static void BuildTestScene()
        {
            var grid = GridTexture();
            var floorM = Lit("M_DevFloor", new Color(0.55f, 0.56f, 0.6f), 0.55f, 0f, null, grid, new Vector2(20, 20));
            var wallM = Lit("M_DevWall", new Color(0.5f, 0.5f, 0.52f), 0.2f, 0f, null, grid, new Vector2(4, 2));
            var carM = Lit("M_DevCar", new Color(0.62f, 0.66f, 0.7f), 0.6f, 0.6f);
            var tealM = Lit("M_DevTeal", new Color(0.05f, 0.45f, 0.48f), 0.5f);
            var darkM = Lit("M_DevDark", new Color(0.06f, 0.06f, 0.07f), 0.3f);
            var leverM = Lit("M_DevLever", new Color(0.7f, 0.1f, 0.12f), 0.5f, 0f, new Color(0.5f, 0.05f, 0.06f));
            var lampM = Lit("M_DevLamp", Color.white, 0.5f, 0f, new Color(1f, 0.85f, 0.6f) * 3f);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var world = new GameObject("World").transform;

            // main deck z ∈ [-10, 60]; rail bed below (falls are possible)
            Box("Deck", world, new Vector3(0, -0.25f, 25f), new Vector3(30, 0.5f, 70), floorM);
            Box("RailBed", world, new Vector3(0, -1.45f, -30f), new Vector3(30, 0.5f, 40), darkM);

            // narrow corridor 2.6 m wide (train car interior width), z 6..16
            Box("AlleyWallL", world, new Vector3(-1.3f - 0.1f, 1.5f, 11f), new Vector3(0.2f, 3f, 10f), wallM);
            Box("AlleyWallR", world, new Vector3(1.3f + 0.1f, 1.5f, 11f), new Vector3(0.2f, 3f, 10f), wallM);
            Box("AlleyRoof", world, new Vector3(0, 3.1f, 11f), new Vector3(3f, 0.2f, 10f), wallM);
            // crouch tunnel z 20..24, ceiling underside at 1.35 m
            Box("TunnelWallL", world, new Vector3(-1.6f, 0.9f, 22f), new Vector3(0.2f, 1.8f, 4f), wallM);
            Box("TunnelWallR", world, new Vector3(1.6f, 0.9f, 22f), new Vector3(0.2f, 1.8f, 4f), wallM);
            Box("TunnelCeiling", world, new Vector3(0, 1.35f + 0.225f, 22f), new Vector3(3.4f, 0.45f, 4f), tealM);
            // steps (5 × 0.18 m) and a 25° ramp
            const float z0 = 4f, zEnd = z0 + 0.35f * 5f + 2f;
            for (int i = 0; i < 5; i++)
            {
                float zs = z0 + 0.35f * i, h = 0.18f * (i + 1);
                Box("Step" + i, world, new Vector3(6f, h * 0.5f, (zs + zEnd) * 0.5f), new Vector3(2f, h, zEnd - zs), wallM);
            }
            float rise = 6.2f * Mathf.Sin(25f * Mathf.Deg2Rad), run = 6.2f * Mathf.Cos(25f * Mathf.Deg2Rad);
            Box("Ramp", world, new Vector3(-6f, rise * 0.5f - 0.09f, 5f + run * 0.5f), new Vector3(2.4f, 0.2f, 6.2f), wallM, 0f, -25f);
            Box("RampTop", world, new Vector3(-6f, rise * 0.5f, 5f + run + 1.3f), new Vector3(2.4f, rise, 2.6f), wallM);
            // ---- motion lab course (MotionLabTests): real stairs, ledges, a car-gap pair, a tall drop
            // stairs x −12.5..−9.5: 12 steps (rise 0.17, going 0.30) up +Z from z 36 to a landing at 2.04 m; its far side is a 2.04 m drop
            for (int i = 0; i < 12; i++)
            {
                float h = 0.17f * (i + 1), zs = 36f + 0.30f * i;
                Box("LabStair" + i, world, new Vector3(-11f, h * 0.5f, zs + 0.15f), new Vector3(3f, h, 0.30f), wallM);
            }
            Box("LabStairLanding", world, new Vector3(-11f, 1.02f, 41.1f), new Vector3(3f, 2.04f, 3f), tealM);
            // low ledge 1.0 m (x 9.5..12.5, z 36..42) and a tall block 3.0 m (z 46..52)
            Box("LabLedge1m", world, new Vector3(11f, 0.5f, 39f), new Vector3(3f, 1f, 6f), tealM);
            Box("LabLedge3m", world, new Vector3(11f, 1.5f, 49f), new Vector3(3f, 3f, 6f), wallM);
            // car-gap pair: two 1.0 m floors (x −1.4..1.4) with a 2.2 m gap (z 48..50.2); the deck below catches misses
            Box("LabCarA", world, new Vector3(0f, 0.5f, 45f), new Vector3(2.8f, 1f, 6f), carM);
            Box("LabCarB", world, new Vector3(0f, 0.5f, 54.1f), new Vector3(2.8f, 1f, 7.8f), carM);
            // a lone wall for camera-orbit checks (x 4..7 at z 58)
            Box("LabWall", world, new Vector3(5.5f, 1.5f, 58.5f), new Vector3(3f, 3f, 0.3f), wallM);

            // pillars + crates for parallax
            for (int i = 0; i < 6; i++) Box("Pillar" + i, world, new Vector3(i % 2 == 0 ? -5f : 5f, 2f, 30f + i * 5f), new Vector3(0.5f, 4f, 0.5f), wallM);
            Box("Crate0", world, new Vector3(3.2f, 0.4f, 1.5f), new Vector3(0.8f, 0.8f, 0.8f), darkM, 15f);
            Box("Crate1", world, new Vector3(-3f, 0.5f, 2.5f), new Vector3(1f, 1f, 1f), tealM, -8f);

            // detaching "car": 2.6 m wide interior, 20 m long, behind the deck (−Z), moved by DevMovingPlatform
            var car = new GameObject("Car_Test").transform; car.position = new Vector3(0, 0, -10.5f);
            Box("Floor", car, new Vector3(0, -0.1f, -10f), new Vector3(2.9f, 0.2f, 20f), carM);
            Box("WallL", car, new Vector3(-1.4f, 1.15f, -10f), new Vector3(0.2f, 2.3f, 20f), carM);
            Box("WallR", car, new Vector3(1.4f, 1.15f, -10f), new Vector3(0.2f, 2.3f, 20f), carM);
            Box("Roof", car, new Vector3(0, 2.4f, -10f), new Vector3(3f, 0.2f, 20f), carM);
            Box("Stripe", car, new Vector3(1.51f, 1.0f, -10f), new Vector3(0.02f, 0.12f, 20f), tealM);
            Box("Bench", car, new Vector3(-1.05f, 0.22f, -10f), new Vector3(0.5f, 0.44f, 12f), tealM);
            Box("RearWall", car, new Vector3(0, 1.15f, -19.9f), new Vector3(2.6f, 2.3f, 0.2f), carM);
            for (int i = 0; i < 4; i++) { var lamp = Box("Lamp" + i, car, new Vector3(0, 2.28f, -3f - i * 4.5f), new Vector3(0.25f, 0.04f, 2.2f), lampM); Object.DestroyImmediate(lamp.GetComponent<Collider>()); PointLight(car, new Vector3(0, 2.05f, -3f - i * 4.5f), new Color(0.85f, 0.92f, 1f), 1.6f, 5f, false); }
            var mp = car.gameObject.AddComponent<DevMovingPlatform>(); mp.kind = DevMovingPlatform.Kind.DetachingCar; mp.accel = 0.45f; mp.maxDistance = 40f;

            // turntable (yaw carry test)
            var tt = new GameObject("Turntable").transform; tt.position = new Vector3(10f, 0f, 14f);
            var disk = GameObject.CreatePrimitive(PrimitiveType.Cylinder); disk.name = "Disk";
            disk.transform.SetParent(tt, false); disk.transform.localPosition = new Vector3(0, 0.05f, 0); disk.transform.localScale = new Vector3(6f, 0.05f, 6f);
            // the primitive's CapsuleCollider turns into a 3 m sphere at this scale: use the mesh instead
            Object.DestroyImmediate(disk.GetComponent<Collider>());
            disk.AddComponent<MeshCollider>().sharedMesh = disk.GetComponent<MeshFilter>().sharedMesh;
            disk.GetComponent<MeshRenderer>().sharedMaterial = tealM;
            Box("Marker", tt, new Vector3(0, 0.15f, 2.4f), new Vector3(0.3f, 0.2f, 0.6f), leverM);
            var tp = tt.gameObject.AddComponent<DevMovingPlatform>(); tp.kind = DevMovingPlatform.Kind.Turntable; tp.turnDegPerSec = 25f; tp.running = true;

            // test lever (hold 1.5 s)
            var lever = new GameObject("DevLever").transform; lever.position = new Vector3(1.6f, 1.1f, 3.2f);
            Box("Post", world, new Vector3(1.6f, 0.55f, 3.5f), new Vector3(0.3f, 1.1f, 0.3f), darkM);
            var ind = Box("Handle", lever, new Vector3(0, 0.05f, 0), new Vector3(0.12f, 0.12f, 0.35f), leverM);
            var di = lever.gameObject.AddComponent<DevInteractable>(); di.indicator = ind.GetComponent<Renderer>();

            // spawn
            var spawns = new GameObject("PlayerSpawns").transform;
            var sp0 = new GameObject("SP_0").transform; sp0.SetParent(spawns, false); sp0.position = Vector3.zero;

            // lighting: cool moon + warm practicals, night fog
            var moon = new GameObject("Moon").AddComponent<Light>();
            moon.type = LightType.Directional; moon.color = new Color(0.62f, 0.7f, 0.95f); moon.intensity = 0.55f;
            moon.shadows = LightShadows.Soft; moon.transform.rotation = Quaternion.Euler(48, -35, 0);
            var lights = new GameObject("Lights").transform;
            PointLight(lights, new Vector3(0, 2.6f, 4f), new Color(1f, 0.78f, 0.55f), 3f, 8f, true);
            PointLight(lights, new Vector3(0, 2.7f, 13f), new Color(0.6f, 0.85f, 1f), 2.2f, 7f, false);
            PointLight(lights, new Vector3(-5f, 3f, 9f), new Color(1f, 0.35f, 0.4f), 2.5f, 9f, false);
            PointLight(lights, new Vector3(8f, 3f, 14f), new Color(0.4f, 1f, 0.85f), 2f, 9f, false);
            PointLight(lights, new Vector3(0, 2.6f, 26f), new Color(1f, 0.8f, 0.6f), 2.5f, 8f, false);
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.16f, 0.17f, 0.22f);
            RenderSettings.ambientEquatorColor = new Color(0.09f, 0.09f, 0.1f);
            RenderSettings.ambientGroundColor = new Color(0.04f, 0.04f, 0.045f);
            RenderSettings.fog = true; RenderSettings.fogMode = FogMode.ExponentialSquared; RenderSettings.fogDensity = 0.025f;
            RenderSettings.fogColor = new Color(0.05f, 0.055f, 0.07f);
            var sky = AssetDatabase.LoadAssetAtPath<Material>("Assets/HollowHours/Materials/Sky_Night.mat");
            RenderSettings.skybox = sky;

            // post
            string profPath = DevDir + "/DevTest_Post.asset";
            AssetDatabase.DeleteAsset(profPath);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, profPath);
            var bloom = profile.Add<Bloom>(true); bloom.threshold.value = 0.9f; bloom.intensity.value = 0.8f; bloom.scatter.value = 0.7f;
            var tone = profile.Add<Tonemapping>(true); tone.mode.value = TonemappingMode.ACES;
            var ca = profile.Add<ColorAdjustments>(true); ca.postExposure.value = 0.6f; ca.contrast.value = 10f;
            var vig = profile.Add<Vignette>(true); vig.intensity.value = 0.28f; vig.smoothness.value = 0.45f;
            foreach (var comp in profile.components) AssetDatabase.AddObjectToAsset(comp, profile);
            EditorUtility.SetDirty(profile);
            var vol = new GameObject("PostVolume").AddComponent<Volume>(); vol.isGlobal = true; vol.sharedProfile = profile;

            // offline test spawner
            var test = new GameObject("OfflinePlayerTest").AddComponent<OfflinePlayerTest>();
            test.cameraRigPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CameraRigPath);
            test.touchHudPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerUIBuilder.HudPrefabPath);
            test.playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerRootPath);

            EditorSceneManager.SaveScene(scene, TestScenePath);
            AssetDatabase.SaveAssets();
        }

        /// <summary>Adds an OfflinePlayerTest object to the currently open scene (not saved) — used by the tests for the alley.</summary>
        public static OfflinePlayerTest AddOfflineSpawner()
        {
            var test = new GameObject("OfflinePlayerTest (temp)").AddComponent<OfflinePlayerTest>();
            test.cameraRigPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(CameraRigPath);
            test.touchHudPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerUIBuilder.HudPrefabPath);
            test.playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerRootPath);
            return test;
        }

        [MenuItem("Hollow Hours/Player/Open Dev Test Scene")]
        static void OpenTestScene() => EditorSceneManager.OpenScene(TestScenePath);
    }
}
