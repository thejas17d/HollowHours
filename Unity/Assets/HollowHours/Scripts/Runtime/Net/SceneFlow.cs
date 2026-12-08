using HollowHours.Game;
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

        /// <summary>The art scene when it is in the build, else the greybox.</summary>
        public static string LastTrainScene => Application.CanStreamedLevelBeLoaded(LastTrain) ? LastTrain : LastTrainGreybox;

        public static string SceneFor(Destination d)
        {
            if (!string.IsNullOrEmpty(NetLaunchArgs.Dest))
            {
                var a = NetLaunchArgs.Dest.ToLowerInvariant();
                if (a == "alley") return Alley;
                if (a == "lasttrain") return LastTrainScene;
                if (a == "greybox") return LastTrainGreybox;
                if (Application.CanStreamedLevelBeLoaded(NetLaunchArgs.Dest)) return NetLaunchArgs.Dest;
            }
            return d == Destination.Alley ? Alley : LastTrainScene;
        }

        /// <summary>Install scene validation: the Title's additive alley backdrop is local only, never synchronised.</summary>
        public static void Configure(NetworkManager nm)
        {
            if (nm == null || nm.SceneManager == null) return;
            nm.SceneManager.VerifySceneBeforeLoading = (index, name, mode) => !(mode == LoadSceneMode.Additive && name == Alley);
        }

        public static void ServerLoad(string scene)
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return;
            NetLog.Event("scene", $"server loading '{scene}'");
            if (NetSession.Instance != null) NetSession.Instance.InGame.Value = scene != Title;
            var status = nm.SceneManager.LoadScene(scene, LoadSceneMode.Single);
            if (status != SceneEventProgressStatus.Started) NetLog.Warn($"LoadScene {scene}: {status}");
        }

        public static void ServerReloadActive() => ServerLoad(SceneManager.GetActiveScene().name);

        public static void ServerReturnToLobby() => ServerLoad(Title);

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
