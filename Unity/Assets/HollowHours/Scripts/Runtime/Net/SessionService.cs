using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using HollowHours.Game;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Multiplayer;
using UnityEngine;

namespace HollowHours.Net
{
    /// <summary>
    /// Starts / joins / leaves a game. Three ways in:
    ///  • Solo: a host that accepts nobody else (loopback only).
    ///  • LAN / direct IP: host on port 7777, others join with the host's IP (same Wi-Fi, or localhost on one PC).
    ///  • Online room code: Multiplayer Services Sessions over Relay (needs the Unity Cloud project linked; see docs/NET.md).
    /// Lives on the Systems root next to NetworkManager + UnityTransport.
    /// </summary>
    public class SessionService : MonoBehaviour
    {
        public enum Mode { None, Solo, HostLan, JoinLan, HostOnline, JoinOnline }

        public static SessionService Instance { get; private set; }
        /// <summary>Shown by the Title screen after an unexpected disconnect.</summary>
        public static string LastDisconnectMessage;
        /// <summary>What a joining player told us in the connection payload (their own save).</summary>
        public sealed class JoinInfo
        {
            public string name = "Survivor";
            public int survivor;
            public int grace = Grace.StartDays;
            public bool awaiting;
            public string[] seals = Array.Empty<string>();
            /// <summary>This player has seen the campaign opening (Story).</summary>
            public bool prologueSeen;
        }

        /// <summary>clientId → join info from the connection payload; NetSession reads it.</summary>
        public static readonly Dictionary<ulong, JoinInfo> Pending = new Dictionary<ulong, JoinInfo>();

        public const int MaxPlayers = 6;
        public ushort lanPort = 7777;

        public Mode CurrentMode { get; private set; }
        public string RoomCode { get; private set; } = "";
        public string Status { get; private set; } = "";
        public bool Busy { get; private set; }
        public event Action Changed;

        NetworkManager _nm;
        UnityTransport _utp;
        ISession _session;
        bool _leaving;

        public bool IsActive => _nm != null && _nm.IsListening;
        public bool IsHost => _nm != null && _nm.IsHost;
        public NetworkManager Net => _nm;

        /// <summary>Online room codes need the project linked to Unity Cloud (Project ID set).</summary>
        public static bool OnlineConfigured => !string.IsNullOrEmpty(Application.cloudProjectId);

        public static string PlayerName
        {
            get
            {
                if (!string.IsNullOrEmpty(NetLaunchArgs.Name)) return NetLaunchArgs.Name;
                var n = SaveSystem.Data.playerName;
                if (string.IsNullOrWhiteSpace(n))
                {
                    n = "Survivor-" + UnityEngine.Random.Range(1000, 9999);
                    SaveSystem.Data.playerName = n; SaveSystem.Save();
                }
                return n;
            }
            set { SaveSystem.Data.playerName = Sanitize(value); SaveSystem.Save(); }
        }

        public static int SurvivorChoice
        {
            get => NetLaunchArgs.Survivor >= 0 ? NetLaunchArgs.Survivor : SaveSystem.Data.survivor;
            set { SaveSystem.Data.survivor = Mathf.Max(0, value); SaveSystem.Save(); }
        }

        public static string Sanitize(string s)
        {
            s = (s ?? "").Replace("\n", " ").Replace("\r", " ").Trim();
            // REVIEW R12: cut by whole characters (never split a surrogate pair / emoji), max 16, and fit FixedString64 (61 UTF-8 bytes)
            var e = System.Globalization.StringInfo.GetTextElementEnumerator(s);
            var sb = new StringBuilder();
            int n = 0, bytes = 0;
            while (e.MoveNext() && n < 16)
            {
                var el = e.GetTextElement();
                int b = Encoding.UTF8.GetByteCount(el);
                if (bytes + b > 61) break;
                sb.Append(el); n++; bytes += b;
            }
            return sb.ToString();
        }

        void Awake()
        {
            Instance = this;
            _nm = GetComponent<NetworkManager>();
            _utp = GetComponent<UnityTransport>();
            if (_nm == null) { NetLog.Warn("SessionService: no NetworkManager on Systems root"); return; }
            _nm.NetworkConfig.ConnectionApproval = true;
            _nm.ConnectionApprovalCallback = Approve;
            _nm.OnServerStarted += OnServerStarted;
            _nm.OnClientConnectedCallback += OnClientConnected;
            _nm.OnClientDisconnectCallback += OnClientDisconnected;
            _nm.OnClientStopped += OnClientStopped;
            _nm.OnServerStopped += OnServerStopped;
            _nm.OnClientStarted += () => SceneFlow.Configure(_nm);
            if (_utp != null) { _utp.ConnectTimeoutMS = 1000; _utp.MaxConnectAttempts = 10; }
            RigLink.HookLeave(OnPauseLeave);
        }

        void OnPauseLeave() { if (IsActive) Leave("pause menu"); }

        void OnDestroy() { if (Instance == this) Instance = null; RigLink.UnhookLeave(OnPauseLeave); }

        void SetStatus(string s, bool busy)
        {
            Status = s; Busy = busy;
            if (!string.IsNullOrEmpty(s)) NetLog.Info("status: " + s);
            Changed?.Invoke();
        }

        void PreparePayload()
        {
            // name \n survivor \n grace \n awaitingNewSurvivor \n seals (csv) \n story flags: the server mirrors Grace, unions Seals for
            // Lantern unlocks, and plays the campaign opening when someone in a fresh group hasn't seen it ("p" = seen)
            var sv = SaveSystem.Data;
            _nm.NetworkConfig.ConnectionData = Encoding.UTF8.GetBytes(
                PlayerName + "\n" + SurvivorChoice + "\n" + sv.graceDays + "\n" + (sv.awaitingNewSurvivor ? 1 : 0) + "\n" + string.Join(",", sv.seals)
                + "\n" + (sv.hintsShown.Contains("story.prologue") ? "p" : ""));
            Pending.Clear();
            _leaving = false;
            LastDisconnectMessage = null;
        }

        // ================================================================== start
        public bool StartSolo()
        {
            if (IsActive || _nm == null) return false;
            PreparePayload();
            CurrentMode = Mode.Solo;
            // REVIEW R11: a random loopback port can be taken; try a few
            bool ok = false;
            for (int attempt = 0; attempt < 4 && !ok; attempt++)
            {
                ushort port = (ushort)UnityEngine.Random.Range(47000, 47999);
                _utp.SetConnectionData("127.0.0.1", port, "127.0.0.1");
                ok = _nm.StartHost();
                if (!ok) { NetLog.Warn($"solo: port {port} failed, retrying"); if (_nm.IsListening || _nm.ShutdownInProgress) _nm.Shutdown(true); }
            }
            RoomCode = "";
            SetStatus(ok ? "" : "Could not start a solo game.", false);
            NetLog.Event("session", $"solo host start ok={ok}");
            return ok;
        }

        public bool StartHostLan()
        {
            if (IsActive || _nm == null) return false;
            PreparePayload();
            CurrentMode = Mode.HostLan;
            ushort port = NetLaunchArgs.Port != 0 ? NetLaunchArgs.Port : lanPort;
            _utp.SetConnectionData("127.0.0.1", port, "0.0.0.0");
            bool ok = _nm.StartHost();
            RoomCode = LocalIPv4() + ":" + port;
            SetStatus(ok ? "" : $"Could not open port {port}. Is another game already hosting on this device?", false);
            NetLog.Event("session", $"LAN host start ok={ok} address={RoomCode}");
            return ok;
        }

        public bool JoinLan(string address)
        {
            if (IsActive || _nm == null) return false;
            address = (address ?? "").Trim();
            ushort port = NetLaunchArgs.Port != 0 ? NetLaunchArgs.Port : lanPort;
            int colon = address.LastIndexOf(':');
            if (colon > 0 && ushort.TryParse(address.Substring(colon + 1), out var p)) { port = p; address = address.Substring(0, colon); }
            if (string.IsNullOrEmpty(address)) address = "127.0.0.1";
            if (!IPAddress.TryParse(address, out _)) { SetStatus("That isn't an IP address (example: 192.168.1.20).", false); return false; }
            PreparePayload();
            CurrentMode = Mode.JoinLan;
            SaveSystem.Data.lastJoinIp = address; SaveSystem.Save();
            _utp.SetConnectionData(address, port);
            bool ok = _nm.StartClient();
            RoomCode = address + ":" + port;
            SetStatus(ok ? $"Connecting to {address}:{port}…" : "Could not start the connection.", ok);
            NetLog.Event("session", $"LAN join {address}:{port} start ok={ok}");
            return ok;
        }

        public async void HostOnline()
        {
            if (IsActive || Busy) return;
            if (!OnlineConfigured) { SetStatus(OnlineHelp, false); return; }
            PreparePayload();
            CurrentMode = Mode.HostOnline;
            SetStatus("Opening an online room…", true);
            try
            {
                await SignIn();
                var opts = new SessionOptions { MaxPlayers = MaxPlayers, IsPrivate = true }.WithRelayNetwork();
                var host = await MultiplayerService.Instance.CreateSessionAsync(opts);
                _session = host;
                RoomCode = host.Code;
                SetStatus("", false);
                NetLog.Event("session", $"online host room code={RoomCode}");
            }
            catch (Exception e)
            {
                CurrentMode = Mode.None;
                SetStatus("Online room failed: " + Short(e), false);
                NetLog.Warn("HostOnline: " + e);
            }
        }

        public async void JoinOnline(string code)
        {
            if (IsActive || Busy) return;
            if (!OnlineConfigured) { SetStatus(OnlineHelp, false); return; }
            code = (code ?? "").Trim().ToUpperInvariant();
            if (code.Length < 4) { SetStatus("Enter the room code shown on the host's screen.", false); return; }
            PreparePayload();
            CurrentMode = Mode.JoinOnline;
            SetStatus($"Joining room {code}…", true);
            try
            {
                await SignIn();
                _session = await MultiplayerService.Instance.JoinSessionByCodeAsync(code);
                RoomCode = _session.Code;
                SetStatus("", false);
                NetLog.Event("session", $"online join room code={RoomCode}");
            }
            catch (Exception e)
            {
                CurrentMode = Mode.None;
                SetStatus("Could not join: " + Short(e), false);
                NetLog.Warn("JoinOnline: " + e);
            }
        }

        public const string OnlineHelp =
            "Online room codes are not set up for this build yet. Use Local network (IP) or Solo. " +
            "(Developer: link the Unity Cloud project and enable Relay + Lobby — see docs/NET.md.)";

        static async Task SignIn()
        {
            if (UnityServices.State != ServicesInitializationState.Initialized) await UnityServices.InitializeAsync();
            if (!AuthenticationService.Instance.IsSignedIn) await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }

        static string Short(Exception e)
        {
            var m = (e.InnerException ?? e).Message ?? "unknown error";
            return m.Length > 140 ? m.Substring(0, 140) + "…" : m;
        }

        // ================================================================== app pause (REVIEW R6)
        /// <summary>Server: the host's app came back after being backgrounded; arg = how far ServerTime jumped (s).
        /// Server-time deadlines (bleed-out, sparks, releases, loop phases) shift by it so nobody dies of the pause.</summary>
        public static event Action<double> HostResumed;
        bool _paused, _resumePending;
        double _pausedServerTime;

        void OnApplicationPause(bool pause)
        {
            if (_nm == null || !_nm.IsListening) { _paused = false; return; }
            if (pause)
            {
                _paused = true;
                _pausedServerTime = _nm.ServerTime.Time;
                NetLog.Event("session", $"app paused ({(_nm.IsServer ? "host: everyone waits" : "client")})");
                if (_nm.IsServer) PlayerPrefs.Save();
            }
            else if (_paused) { _paused = false; _resumePending = _nm.IsServer; NetLog.Event("session", "app resumed"); }
        }

        /// <summary>A host frame longer than this (s) without an app pause = the host process was frozen (OS stall,
        /// machine sleep, debugger): treated like a resume so nobody dies of time nobody could play.</summary>
        const double StallSeconds = 5.0;
        double _lastFrameServerTime = -1;

        void LateUpdate()
        {
            if (_nm == null || !_nm.IsServer || !_nm.IsListening) { _resumePending = false; _lastFrameServerTime = -1; return; }
            double now = _nm.ServerTime.Time;
            if (_resumePending)
            {
                _resumePending = false;
                double jump = now - _pausedServerTime - Time.unscaledDeltaTime;
                if (jump >= 0.75)
                {
                    NetLog.Event("session", $"host resumed after {jump:0.0}s: shifting server timers");
                    try { HostResumed?.Invoke(jump); } catch (Exception e) { Debug.LogException(e); }
                }
            }
            else if (!_paused && _lastFrameServerTime > 0 && now - _lastFrameServerTime > StallSeconds)
            {
                double jump = now - _lastFrameServerTime - 0.1; // keep about one normal frame
                NetLog.Event("session", $"host stalled for {jump:0.0}s (no app pause): shifting server timers");
                try { HostResumed?.Invoke(jump); } catch (Exception e) { Debug.LogException(e); }
            }
            _lastFrameServerTime = now;
        }

        /// <summary>Dev/test: simulate a host pause of <paramref name="seconds"/> (shifts timers like a real resume).</summary>
        public static void DebugShiftTimers(double seconds) => HostResumed?.Invoke(seconds);

        // ================================================================== leave
        /// <summary>Leave the room (any mode) and return to the Title screen.</summary>
        public void Leave(string why)
        {
            NetLog.Event("session", $"leave ({why})");
            _leaving = true;
            // REVIEW R5: walking out of a campaign trial is not a way out of its stakes
            if (GameProgress.HasPendingTrial)
            {
                var me = PlayerVitals.Local;
                if (me != null && me.IsSpawned && !me.IsAlive) GameProgress.MarkDowned(true);
                GameProgress.SettleAbandonedTrial(false, "left the trial: " + why);
            }
            var s = _session; _session = null;
            if (s != null)
            {
                try
                {
                    if (s.IsHost) _ = s.AsHost().DeleteAsync(); else _ = s.LeaveAsync();
                }
                catch (Exception e) { NetLog.Warn("session leave: " + e.Message); }
            }
            if (_nm != null && _nm.IsListening) _nm.Shutdown();
            CurrentMode = Mode.None; RoomCode = "";
            SetStatus("", false);
            SceneFlow.LocalToTitle();
        }

        // ================================================================== NGO callbacks
        void Approve(NetworkManager.ConnectionApprovalRequest req, NetworkManager.ConnectionApprovalResponse resp)
        {
            resp.CreatePlayerObject = false;
            resp.Pending = false;
            bool self = req.ClientNetworkId == _nm.LocalClientId || req.ClientNetworkId == NetworkManager.ServerClientId;
            if (CurrentMode == Mode.Solo && !self) { resp.Approved = false; resp.Reason = "This is a solo game."; return; }
            if (_nm.ConnectedClientsIds.Count >= MaxPlayers) { resp.Approved = false; resp.Reason = "The room is full (6 players)."; return; }
            var info = new JoinInfo();
            try
            {
                var s = Encoding.UTF8.GetString(req.Payload ?? Array.Empty<byte>()).Split('\n');
                if (s.Length > 0 && !string.IsNullOrWhiteSpace(s[0])) info.name = Sanitize(s[0]);
                if (s.Length > 1) int.TryParse(s[1], out info.survivor);
                if (s.Length > 2 && int.TryParse(s[2], out var g)) info.grace = Mathf.Clamp(g, 0, 999);
                if (s.Length > 3) info.awaiting = s[3].Trim() == "1";
                if (s.Length > 4 && s[4].Length > 0) info.seals = s[4].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                if (s.Length > 5) info.prologueSeen = s[5].Contains("p");
            }
            catch { }
            Pending[req.ClientNetworkId] = info;
            resp.Approved = true;
            NetLog.Event("session", $"approved client{req.ClientNetworkId} '{info.name}' survivor={info.survivor} grace={info.grace} seals={info.seals.Length}");
        }

        void OnServerStarted()
        {
            SceneFlow.Configure(_nm);
            if (SystemsRoot.Instance == null || SystemsRoot.Instance.netSessionPrefab == null) { NetLog.Warn("no NetSession prefab"); return; }
            var go = Instantiate(SystemsRoot.Instance.netSessionPrefab);
            DontDestroyOnLoad(go);
            go.GetComponent<NetworkObject>().Spawn(destroyWithScene: false);
            NetLog.Event("session", "server started, NetSession spawned");
        }

        void OnClientConnected(ulong id)
        {
            if (_nm.IsServer) NetLog.Event("session", $"client{id} connected (players={_nm.ConnectedClientsIds.Count})");
            else if (id == _nm.LocalClientId) { SetStatus("", false); NetLog.Event("session", $"connected to host as client{id}"); }
        }

        void OnClientDisconnected(ulong id)
        {
            if (_nm.IsServer) NetLog.Event("session", $"client{id} disconnected");
        }

        void OnClientStopped(bool wasHost)
        {
            if (wasHost || _leaving) return;
            // Kicked, host gone, network lost or could not connect.
            string reason = _nm.DisconnectReason;
            if (string.IsNullOrEmpty(reason))
                reason = CurrentMode == Mode.JoinLan && Busy ? "Could not reach the host. Check the IP address and that both devices are on the same Wi-Fi."
                       : "The connection to the host was lost (the host may have closed the room).";
            NetLog.Event("session", "client stopped: " + reason);
            GameProgress.SettleAbandonedTrial(true, "connection lost during the trial");
            LastDisconnectMessage = reason;
            var s = _session; _session = null;
            if (s != null) { try { _ = s.LeaveAsync(); } catch { } }
            CurrentMode = Mode.None; RoomCode = "";
            SetStatus("", false);
            SceneFlow.LocalToTitle();
        }

        void OnServerStopped(bool wasHost)
        {
            NetLog.Event("session", "server stopped");
        }

        // ================================================================== util
        public static string LocalIPv4()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var a in ni.GetIPProperties().UnicastAddresses)
                        if (a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                        {
                            var s = a.Address.ToString();
                            if (!s.StartsWith("169.254")) return s;
                        }
                }
            }
            catch { }
            try
            {
                foreach (var a in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                    if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)) return a.ToString();
            }
            catch { }
            return "127.0.0.1";
        }
    }
}
