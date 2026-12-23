using HollowHours.Character;
using HollowHours.Game;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;

namespace HollowHours.Net
{
    /// <summary>
    /// Root of Systems.prefab (created once, DontDestroyOnLoad). NetworkManager sits on this same root object because
    /// Netcode forbids a nested NetworkManager. Children: CameraRig / InputHub / TouchHUD (player owner), GameHUD (net).
    /// </summary>
    [DefaultExecutionOrder(-500)]
    public class SystemsRoot : MonoBehaviour
    {
        public static SystemsRoot Instance { get; private set; }

        [Header("Runtime references (set by NetBuilder)")]
        public SurvivorCatalog catalog;
        public TMP_FontAsset fontSans, fontSerif;
        public GameObject playerNetPrefab;
        public GameObject netSessionPrefab;
        [Tooltip("Every TrialDefinition in the build (baked by NetBuilder). Referenced here so it is always loaded.")]
        public HollowHours.Loop.TrialRegistry trialRegistry;
        public HollowHours.Loop.LoopConfig loopConfig;
        public HollowHours.Loop.LoopArt loopArt;

        /// <summary>Instantiate the Systems prefab once (Title boot, DevAutoStart).</summary>
        public static SystemsRoot Ensure(GameObject prefab)
        {
            if (Instance != null) return Instance;
            if (prefab == null) { NetLog.Warn("Systems prefab reference missing"); return null; }
            var go = Instantiate(prefab);
            go.name = "Systems";
            return go.GetComponent<SystemsRoot>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            NetLaunchArgs.Parse();
            if (NetLaunchArgs.Any || !Application.isEditor)
                Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.targetFrameRate = 30;
            // PLAYTEST (wave 3): development builds popped the Development Console over the game on any exception;
            // players should never see it (errors still go to the log). -hh-console brings it back.
            if (Debug.isDebugBuild && !Application.isEditor && System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-hh-console") < 0)
                Debug.developerConsoleEnabled = false;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            HudKit.Sans = fontSans; HudKit.Serif = fontSerif; HudKit.ResetFontCache();
            if (catalog != null) { /* referencing the asset loads it; its OnEnable sets SurvivorCatalog.Instance */ }
            HollowHours.Loop.TrialRegistry.Use(trialRegistry);
            HollowHours.Loop.LoopArt.Use(loopArt);
            SaveSystem.Load();

            bool playerRig = PlayerTypes.CameraRig != null && GetComponentInChildren(PlayerTypes.CameraRig, true) != null;
            if (!playerRig && GetComponentInChildren<DevCameraRig>(true) == null)
            {
                var rig = new GameObject("DevCameraRig");
                rig.transform.SetParent(transform, false);
                rig.AddComponent<DevCameraRig>();
            }
            if (NetLaunchArgs.QuitAfter > 0) Invoke(nameof(HardQuit), NetLaunchArgs.QuitAfter);
            if (!string.IsNullOrEmpty(NetLaunchArgs.ShotsDir) && !Application.isBatchMode) StartCoroutine(Shots());
            Capture.Init();
        }

        System.Collections.IEnumerator Shots()
        {
            System.IO.Directory.CreateDirectory(NetLaunchArgs.ShotsDir);
            int n = 0;
            while (true)
            {
                yield return new WaitForSecondsRealtime(Mathf.Max(1f, NetLaunchArgs.ShotEvery));
                yield return new WaitForEndOfFrame();
                var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                var path = System.IO.Path.Combine(NetLaunchArgs.ShotsDir, $"{n++:000}_{scene}.png");
                ScreenCapture.CaptureScreenshot(path);
            }
        }

        void Start()
        {
            if (FindAnyObjectByType<EventSystem>() == null)
            {
                var es = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
                es.transform.SetParent(transform, false);
            }
        }

        void HardQuit()
        {
            NetLog.Event("quit", $"hard quit after {NetLaunchArgs.QuitAfter}s");
            Application.Quit(3);
        }

        void OnDestroy() { if (Instance == this) Instance = null; }
    }
}
