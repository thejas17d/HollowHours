using System.Collections.Generic;
using HollowHours.Game;
using HollowHours.Trials;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Net
{
    /// <summary>
    /// Injected by NetBuilder into every gameplay scene. Server: spawns one PlayerNet per client at PlayerSpawns/SP_n
    /// (after that client finished loading the scene — also for late joiners) and the scene's trial controller.
    /// All peers: shows the gameplay HUD and switches off any leftover scene camera/player from the old City Test.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class SceneNet : MonoBehaviour
    {
        public GameObject playerPrefab;
        public GameObject trialPrefab;
        [Tooltip("Last Train: a solo player starts in car 3 (spec).")]
        public bool soloSpawnInCar3;

        public static SceneNet Instance { get; private set; }

        readonly HashSet<ulong> _ready = new HashSet<ulong>();
        NetworkManager _nm;
        bool _serverInit, _trialSpawned;
        Transform[] _spawns;

        bool _inert, _leaving;
        int _loadSerial = -1;

        void Awake()
        {
            // REVIEW R1: inside the Title's additive backdrop this scene is decoration only (no HUD, camera, input, spawns).
            if (TitleScreen.IsBackdrop(gameObject.scene)) { _inert = true; enabled = false; return; }
            Instance = this;
        }

        void Start()
        {
            if (_inert) return;
            if (TitleScreen.IsBackdrop(gameObject.scene))
            {
                _inert = true; enabled = false;
                if (Instance == this) Instance = null;
                NetLog.Info($"SceneNet in the Title backdrop '{gameObject.scene.name}' stays inert");
                return;
            }
            AudioListener.volume = HollowHours.Core.GameSettings.MasterVolume; // never carry a trial's crash silence into a new scene (R3)
            DisableLegacyRig();
            var hud = GameHUD.Instance;
            if (hud != null) { hud.ResetForScene(); hud.SetGameplayVisible(true); }
            RigLink.SetCameraEnabled(true);
            RigLink.InputEnabled = true;
            NetLog.Event("scene", $"gameplay scene '{gameObject.scene.name}' started");
        }

        void OnDestroy()
        {
            if (_inert) return;
            if (Instance == this) Instance = null;
            if (_nm != null && _nm.SceneManager != null) _nm.SceneManager.OnSceneEvent -= OnSceneEvent;
            GameHUD.Instance?.SetGameplayVisible(false);
        }

        void Update()
        {
            _nm = NetworkManager.Singleton;
            if (_nm == null || !_nm.IsListening || !_nm.IsServer) return;
            if (!_serverInit)
            {
                _serverInit = true;
                _nm.SceneManager.OnSceneEvent += OnSceneEvent;
                _ready.Add(NetworkManager.ServerClientId);
                // Started directly in this scene (DevAutoStart): everyone connected is already here.
                if (NetSession.Instance == null || !NetSession.Instance.InGame.Value)
                    foreach (var id in _nm.ConnectedClientsIds) _ready.Add(id);
            }
            if (!_trialSpawned)
            {
                _trialSpawned = true;
                if (trialPrefab != null)
                {
                    var t = Instantiate(trialPrefab);
                    SceneManager.MoveGameObjectToScene(t, gameObject.scene);
                    t.GetComponent<NetworkObject>().Spawn(destroyWithScene: true);
                }
            }
            if (_loadSerial < 0) _loadSerial = SceneFlow.LoadSerial;
            else if (!_leaving && _loadSerial != SceneFlow.LoadSerial)
            {
                _leaving = true;
                NetLog.Event("scene", $"leaving '{gameObject.scene.name}' (no more spawns here)");
            }
            if (_leaving) return;
            foreach (var id in _nm.ConnectedClientsIds)
            {
                if (!_ready.Contains(id)) continue;
                if (_nm.ConnectedClients.TryGetValue(id, out var cc) && cc.PlayerObject == null) ServerSpawn(id);
            }
        }

        void OnSceneEvent(SceneEvent e)
        {
            // the server is moving everyone to another scene: players despawn with this one; never respawn them here
            if (!_leaving && ((e.SceneEventType == SceneEventType.Load && e.SceneName != gameObject.scene.name) ||
                              (e.SceneEventType == SceneEventType.Unload && e.SceneName == gameObject.scene.name)))
            {
                _leaving = true;
                NetLog.Event("scene", $"leaving '{gameObject.scene.name}' (no more spawns here)");
            }
            switch (e.SceneEventType)
            {
                case SceneEventType.LoadComplete:
                    if (e.SceneName == gameObject.scene.name) _ready.Add(e.ClientId);
                    break;
                case SceneEventType.SynchronizeComplete:
                    _ready.Add(e.ClientId);
                    NetLog.Event("scene", $"late joiner client{e.ClientId} synchronized");
                    break;
                case SceneEventType.LoadEventCompleted:
                    if (e.SceneName == gameObject.scene.name && e.ClientsThatCompleted != null)
                        foreach (var id in e.ClientsThatCompleted) _ready.Add(id);
                    break;
            }
        }

        void ServerSpawn(ulong clientId)
        {
            var prefab = playerPrefab != null ? playerPrefab : SystemsRoot.Instance?.playerNetPrefab;
            if (prefab == null) { NetLog.Warn("SceneNet: no player prefab"); return; }
            string name = "Survivor"; int survivor = 0, slot = 0;
            if (NetSession.Instance != null && NetSession.Instance.TryGet(clientId, out var m))
            { name = m.Name.ToString(); survivor = m.Survivor; slot = m.Slot; }
            else if (SessionService.Pending.TryGetValue(clientId, out var p)) { name = p.name; survivor = p.survivor; slot = (int)clientId; }

            var sp = SpawnPose(slot);
            var go = Instantiate(prefab, sp.pos, sp.rot);
            SceneManager.MoveGameObjectToScene(go, gameObject.scene);
            var sync = go.GetComponent<PlayerNetSync>();
            if (sync != null) sync.ServerInit(name, survivor, slot);
            go.GetComponent<NetworkObject>().SpawnAsPlayerObject(clientId, destroyWithScene: true);
            NetLog.Event("spawn", $"server spawned client{clientId} at slot {slot} {sp.pos}");
            // Loop: a survivor who died earlier tonight (red light) only watches this trial, as a Shade, until dawn.
            if (!SceneFlow.IsHub(gameObject.scene.name) && HollowHours.Loop.Campaign.IsShadeMember(clientId))
            {
                var pv = go.GetComponent<PlayerVitals>();
                if (pv != null) pv.ServerSetShade("lost before tonight's trial");
            }
        }

        (Vector3 pos, Quaternion rot) SpawnPose(int slot)
        {
            if (_spawns == null)
            {
                _spawns = new Transform[6];
                var root = FindInScene("PlayerSpawns");
                for (int i = 0; i < 6 && root != null; i++) _spawns[i] = root.Find("SP_" + i);
            }
            var trial = TrialController.Active;
            if (trial is ISpawnOverride o && o.TryGetSpawn(slot, out var p, out var r)) return (p, r);

            bool solo = SessionService.Instance != null && SessionService.Instance.CurrentMode == SessionService.Mode.Solo;
            Transform t = null;
            if (solo && soloSpawnInCar3 && _spawns[2] != null) t = _spawns[2];
            else if (slot >= 0 && slot < 6) t = _spawns[slot];
            if (t == null) for (int i = 0; i < 6 && t == null; i++) t = _spawns[i];
            if (t != null)
            {
                var off = slot >= 6 ? t.right * (0.6f * (slot - 5)) : Vector3.zero;
                return (t.position + off + Vector3.up * 0.05f, Quaternion.LookRotation(Flat(t.forward)));
            }
            // No markers (old City Test alley): use its old player position.
            var legacy = FindInScene("Player");
            var basePos = legacy != null ? legacy.position : Vector3.zero;
            var fwd = legacy != null ? Flat(legacy.forward) : Vector3.forward;
            var right = Vector3.Cross(Vector3.up, fwd);
            return (basePos + right * ((slot % 3) - 1) * 0.9f - fwd * (slot / 3) * 1.2f + Vector3.up * 0.1f, Quaternion.LookRotation(fwd));
        }

        static Vector3 Flat(Vector3 v) { v.y = 0; return v.sqrMagnitude < 1e-4f ? Vector3.forward : v.normalized; }

        Transform FindInScene(string name)
        {
            foreach (var go in gameObject.scene.GetRootGameObjects())
                if (go.name == name) return go.transform;
            return null;
        }

        /// <summary>The old City Test alley still has its own camera + walker: switch them off (keep the GameObjects for rain).</summary>
        void DisableLegacyRig()
        {
            var legacyType = Refl.T("HollowHours.MobileFirstPersonController");
            foreach (var go in gameObject.scene.GetRootGameObjects())
            {
                if (legacyType != null)
                    foreach (var c in go.GetComponentsInChildren(legacyType, true))
                    {
                        if (c is Behaviour b) b.enabled = false;
                        var cc = c.GetComponent<CharacterController>(); if (cc != null) cc.enabled = false;
                        NetLog.Info("disabled legacy City Test walker in scene");
                    }
                foreach (var cam in go.GetComponentsInChildren<Camera>(true))
                {
                    if (!cam.CompareTag("MainCamera")) continue;
                    cam.enabled = false;
                    var al = cam.GetComponent<AudioListener>(); if (al != null) al.enabled = false;
                    NetLog.Info($"disabled scene camera '{cam.name}' (Systems camera rig renders gameplay)");
                }
            }
        }
    }

    /// <summary>A trial can choose spawn points (e.g. late joiners in a safe car).</summary>
    public interface ISpawnOverride
    {
        bool TryGetSpawn(int slot, out Vector3 pos, out Quaternion rot);
    }
}
