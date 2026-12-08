// Hollow Hours — dev only: play the local player in any scene WITHOUT networking.
// Spawns CameraRig (+InputHub) and TouchHUD if Systems hasn't, then PlayerRoot at PlayerSpawns/SP_0 (or the old
// City Test "Player" position, or this transform), and attaches the camera. Disables the legacy MobileFirstPersonController.
// Does nothing when a NetworkManager is running or net's DevAutoStart is in the scene (net owns spawning then).
using HollowHours.UI;
using UnityEngine;

namespace HollowHours.Player
{
    [DefaultExecutionOrder(-500)]
    public class OfflinePlayerTest : MonoBehaviour
    {
        public GameObject cameraRigPrefab;
        public GameObject touchHudPrefab;
        public GameObject playerPrefab;
        public int survivor = 0;
        public bool setTargetFrameRate = true;

        public PlayerMotor Player { get; private set; }

        void Awake()
        {
            var nm = Unity.Netcode.NetworkManager.Singleton;
            if (nm != null && nm.IsListening) { enabled = false; return; }
            // net's DevAutoStart (injected into gameplay scenes) starts a solo host and spawns the player itself
            foreach (var mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude))
                if (mb != null && mb.isActiveAndEnabled && mb.GetType().Name == "DevAutoStart") { enabled = false; return; }

            Transform legacy = null;
            foreach (var mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude))
            {
                if (mb == null || mb.GetType().Name != "MobileFirstPersonController") continue;
                legacy = mb.transform;
                mb.gameObject.SetActive(false); // also removes its camera + listener
            }
            if (CameraRig.Instance == null && cameraRigPrefab != null) Instantiate(cameraRigPrefab).name = "CameraRig";
            if (TouchHUD.Instance == null && touchHudPrefab != null) Instantiate(touchHudPrefab).name = "TouchHUD";
            // any other enabled main camera would fight ours
            var rig = CameraRig.Instance;
            foreach (var cam in FindObjectsByType<Camera>())
                if (rig != null && cam != rig.MainCamera && cam.CompareTag("MainCamera") && cam.targetTexture == null) cam.gameObject.SetActive(false);

            Transform sp = FindSpawn() ?? legacy ?? transform;
            Vector3 pos = sp.position; Quaternion rot = Quaternion.Euler(0, sp.eulerAngles.y, 0);
            if (playerPrefab == null) { Debug.LogError("[OfflinePlayerTest] no player prefab"); return; }
            var go = Instantiate(playerPrefab, pos, rot);
            go.name = "PlayerRoot (offline)";
            Player = go.GetComponent<PlayerMotor>();
            Player.IsLocallyControlled = true;
            var avatar = go.GetComponent<PlayerAvatar>();
            if (avatar != null) avatar.SetSurvivor(survivor);
            if (rig != null) rig.AttachLocalPlayer(go.transform);
            if (setTargetFrameRate) { Application.targetFrameRate = 30; QualitySettings.vSyncCount = 0; }
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
        }

        static Transform FindSpawn()
        {
            var root = GameObject.Find("PlayerSpawns");
            if (root != null) { var t = root.transform.Find("SP_0"); if (t != null) return t; }
            var any = GameObject.Find("SP_0");
            return any != null ? any.transform : null;
        }
    }
}
