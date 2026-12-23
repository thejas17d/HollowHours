using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Net
{
    /// <summary>Scene names and transitions. Networked loads go through NGO's NetworkSceneManager (server only).</summary>
    public static class SceneFlow
    {
        public const string Title = "Title";
        public const string Alley = "CityTest_Alley01";
        public const string LastTrain = "LastTrain";
        public const string LastTrainGreybox = "LastTrain_Greybox";
        public const string LastTrainId = "thread_02_last_train";

        /// <summary>The hub district between trials. For now the Shibuya alley (the Arcade comes in Act II).</summary>
        public static string Hub => Alley;

        /// <summary>The art scene when it is in the build, else the greybox.</summary>
        public static string LastTrainScene => Application.CanStreamedLevelBeLoaded(LastTrain) ? LastTrain : LastTrainGreybox;

        public static bool IsHub(string sceneName) => sceneName == Hub;

        /// <summary>The scene to load for a trial (test override -hh-trial-scene: "greybox" → "&lt;Scene&gt;_Greybox", or a scene name).</summary>
        public static string SceneFor(TrialDefinition d)
        {
            var s = TrialRegistry.PlayableScene(d);
            var o = NetLaunchArgs.TrialScene;
            if (!string.IsNullOrEmpty(o))
            {
                if (o.ToLowerInvariant() == "greybox")
                {
                    var g = TrialRegistry.SceneName(d) + "_Greybox";
                    if (Application.CanStreamedLevelBeLoaded(g)) return g;
                }
                else if (Application.CanStreamedLevelBeLoaded(o)) return o;
            }
            if (string.IsNullOrEmpty(s) && d != null && d.Id == LastTrainId) s = LastTrainScene;
            return s;
        }

        /// <summary>Dev destination (-hh-dest): "alley" / "hub" → hub; "lasttrain" / "greybox" / a scene name / a trial id.</summary>
        public static string DevDestScene(string dest, out string trialId)
        {
            trialId = "";
            var a = (dest ?? "").ToLowerInvariant();
            if (a == "alley" || a == "hub" || a == "") return Hub;
            if (a == "lasttrain") { trialId = LastTrainId; return LastTrainScene; }
            if (a == "greybox") { trialId = LastTrainId; return LastTrainGreybox; }
            var def = TrialRegistry.Find(dest);
            if (def != null) { trialId = def.Id; return SceneFor(def); }
            if (Application.CanStreamedLevelBeLoaded(dest))
            {
                foreach (var d in TrialRegistry.All)
                    if (d != null && (TrialRegistry.SceneName(d) == dest || TrialRegistry.SceneName(d) + "_Greybox" == dest)) trialId = d.Id;
                return dest;
            }
            return Hub;
        }

        /// <summary>Install scene validation: the Title's additive alley backdrop is local only, never synchronised.</summary>
        public static void Configure(NetworkManager nm)
        {
            if (nm == null || nm.SceneManager == null) return;
            nm.SceneManager.VerifySceneBeforeLoading = (index, name, mode) => !(mode == LoadSceneMode.Additive && name == Alley);
        }

        /// <summary>Bumped every time the server starts a scene load: a SceneNet that saw an older value is being
        /// replaced and must stop spawning players into its dying scene.</summary>
        public static int LoadSerial { get; private set; }

        public static void ServerLoad(string scene)
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return;
            if (string.IsNullOrEmpty(scene)) { NetLog.Warn("ServerLoad: no scene"); return; }
            // PLAYTEST P0: a Single load makes NGO unload every additive scene, including the Title's alley backdrop. If that
            // backdrop is still loading (a fast "Begin the night" on a phone), NGO throws inside SetAsyncOperation and the game
            // stays on the Title forever. Wait for the backdrop to finish, then load.
            if (TitleScreen.LoadingBackdrop && SystemsRoot.Instance != null)
            {
                if (_deferred == null) SystemsRoot.Instance.StartCoroutine(LoadAfterBackdrop());
                _deferred = scene;
                NetLog.Event("scene", $"'{scene}' waits for the Title backdrop to finish loading");
                return;
            }
            NetLog.Event("scene", $"server loading '{scene}'");
            LoadSerial++;
            if (NetSession.Instance != null) NetSession.Instance.InGame.Value = scene != Title;
            var status = nm.SceneManager.LoadScene(scene, LoadSceneMode.Single);
            if (status != SceneEventProgressStatus.Started) NetLog.Warn($"LoadScene {scene}: {status}");
        }

        static string _deferred;

        static System.Collections.IEnumerator LoadAfterBackdrop()
        {
            float t = 0f;
            while (TitleScreen.LoadingBackdrop && t < 30f) { t += Time.unscaledDeltaTime; yield return null; }
            yield return null; // let the Title finish its post-load fix-ups first
            var s = _deferred; _deferred = null;
            if (!string.IsNullOrEmpty(s)) ServerLoad(s);
        }

        public static void ServerReloadActive() => ServerLoad(SceneManager.GetActiveScene().name);

        public static void ServerReturnToLobby()
        {
            Campaign.Instance?.ServerResetToLobby();
            ServerLoad(Title);
        }

        /// <summary>Not connected any more: plain local load of the Title scene.</summary>
        public static void LocalToTitle()
        {
            GameHUD.Instance?.SetGameplayVisible(false);
            RigLink.Detach();
            if (SceneManager.GetActiveScene().name != Title) SceneManager.LoadScene(Title, LoadSceneMode.Single);
            else Object.FindAnyObjectByType<TitleScreen>()?.ShowMain();
        }
    }
}
