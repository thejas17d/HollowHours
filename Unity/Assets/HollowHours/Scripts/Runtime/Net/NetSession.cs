using System;
using System.Collections.Generic;
using HollowHours.Game;
using HollowHours.Loop;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Net
{
    public struct LobbyMember : INetworkSerializable, IEquatable<LobbyMember>
    {
        public const byte FlagShade = 1;   // this survivor is dead until dawn (red light or trial): spectates, cannot vote

        public ulong ClientId;
        public FixedString64Bytes Name;
        public int Survivor;
        public bool Ready;
        public int Slot;
        public int Grace;      // mirrored from the player's own save (they report it)
        public byte Flags;

        public bool IsShade => (Flags & FlagShade) != 0;

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref ClientId);
            s.SerializeValue(ref Name);
            s.SerializeValue(ref Survivor);
            s.SerializeValue(ref Ready);
            s.SerializeValue(ref Slot);
            s.SerializeValue(ref Grace);
            s.SerializeValue(ref Flags);
        }

        public bool Equals(LobbyMember o) => ClientId == o.ClientId && Name.Equals(o.Name) && Survivor == o.Survivor && Ready == o.Ready
                                             && Slot == o.Slot && Grace == o.Grace && Flags == o.Flags;
        public override bool Equals(object obj) => obj is LobbyMember m && Equals(m);
        public override int GetHashCode() => ClientId.GetHashCode();
    }

    /// <summary>Campaign = the night loop in the hub (Grace and Seals count). Practice = one trial or free roam, no progress.</summary>
    public enum SessionMode : byte { Campaign = 0, Practice = 1 }

    /// <summary>
    /// The room (persistent server-spawned NetworkObject, survives scene loads): members with name / survivor / ready / slot /
    /// Grace, the host's chosen mode, and whether a game scene is running. The Campaign (Loop) component sits on the same object.
    /// </summary>
    public class NetSession : NetworkBehaviour
    {
        public static NetSession Instance { get; private set; }
        public static event Action Changed;

        public NetworkList<LobbyMember> Members;
        public readonly NetworkVariable<SessionMode> Mode = new NetworkVariable<SessionMode>(SessionMode.Campaign);
        /// <summary>Practice: TrialDefinition id to play; empty = free roam in the hub district.</summary>
        public readonly NetworkVariable<FixedString64Bytes> PracticeTrial = new NetworkVariable<FixedString64Bytes>();
        public readonly NetworkVariable<bool> InGame = new NetworkVariable<bool>(false);
        public readonly NetworkVariable<FixedString64Bytes> Address = new NetworkVariable<FixedString64Bytes>();
        /// <summary>REVIEW R6: server heartbeat (bumped every 0.5 s). Clients show a banner when it stops — the host's app is
        /// backgrounded (Android stops its loop) or its connection is failing.</summary>
        public readonly NetworkVariable<int> Beat = new NetworkVariable<int>(0);
        float _beatTimer, _lastBeatAt;
        string _lastAddress = "";

        /// <summary>Client: seconds since the host was last heard from (0 on the host).</summary>
        public float HostSilentSeconds => IsServer || !IsSpawned ? 0f : Time.realtimeSinceStartup - _lastBeatAt;

        /// <summary>Server only: every member's Seals (from the join payload and progress reports).</summary>
        readonly Dictionary<ulong, HashSet<string>> _seals = new Dictionary<ulong, HashSet<string>>();
        /// <summary>Server only: members who told us (join payload) that they have seen the campaign opening.</summary>
        readonly HashSet<ulong> _prologueSeen = new HashSet<ulong>();

        public bool ServerHasSeenPrologue(ulong id) => _prologueSeen.Contains(id);

        void Awake() { Members = new NetworkList<LobbyMember>(); }

        public override void OnNetworkSpawn()
        {
            _lastBeatAt = Time.realtimeSinceStartup;
            Beat.OnValueChanged += (a, b) => _lastBeatAt = Time.realtimeSinceStartup;
            Instance = this;
            DontDestroyOnLoad(gameObject);
            Members.OnListChanged += _ => Changed?.Invoke();
            Mode.OnValueChanged += (a, b) => Changed?.Invoke();
            PracticeTrial.OnValueChanged += (a, b) => Changed?.Invoke();
            InGame.OnValueChanged += (a, b) => Changed?.Invoke();
            if (IsServer)
            {
                Address.Value = new FixedString64Bytes(SessionService.Instance != null ? SessionService.Instance.RoomCode : "");
                NetworkManager.OnClientConnectedCallback += ServerOnConnected;
                NetworkManager.OnClientDisconnectCallback += ServerOnDisconnected;
                foreach (var id in NetworkManager.ConnectedClientsIds) ServerAdd(id);
            }
            Changed?.Invoke();
        }

        public override void OnNetworkDespawn()
        {
            if (Instance == this) Instance = null;
            if (IsServer && NetworkManager != null)
            {
                NetworkManager.OnClientConnectedCallback -= ServerOnConnected;
                NetworkManager.OnClientDisconnectCallback -= ServerOnDisconnected;
            }
            Changed?.Invoke();
        }

        void Update()
        {
            if (!IsSpawned) return;
            if (!IsServer) return;
            // Online room codes arrive after the server started. (REVIEW G4: compare the cached string, not ToString() per frame)
            if (SessionService.Instance != null)
            {
                var code = SessionService.Instance.RoomCode ?? "";
                if (!ReferenceEquals(code, _lastAddress) && code != _lastAddress) { _lastAddress = code; Address.Value = new FixedString64Bytes(code); }
            }
            _beatTimer += Time.unscaledDeltaTime;
            if (_beatTimer >= 0.5f) { _beatTimer = 0f; Beat.Value = Beat.Value + 1; }
        }

        void ServerOnConnected(ulong id) => ServerAdd(id);

        void ServerOnDisconnected(ulong id)
        {
            for (int i = Members.Count - 1; i >= 0; i--)
                if (Members[i].ClientId == id) Members.RemoveAt(i);
            _seals.Remove(id);
            _prologueSeen.Remove(id);
            NetLog.Event("lobby", $"member client{id} left (members={Members.Count})");
        }

        void ServerAdd(ulong id)
        {
            if (IndexOf(id) >= 0) return;
            var info = SessionService.Pending.TryGetValue(id, out var p) ? p : new SessionService.JoinInfo();
            string name = string.IsNullOrEmpty(info.name) ? "Survivor" : info.name;
            int slot = 0;
            while (SlotTaken(slot)) slot++;
            _seals[id] = new HashSet<string>(info.seals ?? Array.Empty<string>());
            if (info.prologueSeen) _prologueSeen.Add(id); else _prologueSeen.Remove(id);
            int survivor = FreeSurvivor(info.survivor);
            if (survivor != info.survivor) NetLog.Event("lobby", $"client{id} asked for survivor {info.survivor} (taken): gets {survivor}");
            Members.Add(new LobbyMember
            {
                ClientId = id, Name = new FixedString64Bytes(name), Survivor = survivor,
                Ready = id == NetworkManager.ServerClientId, Slot = slot,
                Grace = info.awaiting ? Grace.StartDays : Mathf.Max(0, info.grace),
                Flags = 0,
            });
            NetLog.Event("lobby", $"member client{id} '{name}' slot={slot} grace={Members[Members.Count - 1].Grace} seals={_seals[id].Count}");
        }

        /// <summary>PLAYTEST (wave 3): two players who both kept the default were the same person (two Kaitos in one alley).
        /// Wanted survivor if nobody has it, else the next free one in the catalog (or the wanted one if all are taken).</summary>
        int FreeSurvivor(int wanted)
        {
            var cat = HollowHours.Character.SurvivorCatalog.Load();
            int n = cat != null ? cat.Count : 0;
            if (n <= 1) return wanted;
            for (int k = 0; k < n; k++)
            {
                int c = ((wanted + k) % n + n) % n;
                bool taken = false;
                foreach (var m in Members) if (m.Survivor == c) { taken = true; break; }
                if (!taken) return c;
            }
            return wanted;
        }

        bool SlotTaken(int slot)
        {
            foreach (var m in Members) if (m.Slot == slot) return true;
            return false;
        }

        public int IndexOf(ulong id)
        {
            for (int i = 0; i < Members.Count; i++) if (Members[i].ClientId == id) return i;
            return -1;
        }

        public bool TryGet(ulong id, out LobbyMember m)
        {
            int i = IndexOf(id);
            m = i >= 0 ? Members[i] : default;
            return i >= 0;
        }

        public bool AllReady
        {
            get
            {
                foreach (var m in Members) if (!m.Ready) return false;
                return Members.Count > 0;
            }
        }

        public bool IsCampaign => Mode.Value == SessionMode.Campaign;

        // ------------------------------------------------------------------ server helpers (loop)
        /// <summary>Server: union of every member's Seals (what the group has reached).</summary>
        public HashSet<string> ServerGroupSeals()
        {
            var u = new HashSet<string>();
            foreach (var kv in _seals) if (IndexOf(kv.Key) >= 0) u.UnionWith(kv.Value);
            return u;
        }

        public void ServerSetFlag(ulong id, byte flag, bool on)
        {
            int i = IndexOf(id);
            if (i < 0) return;
            var m = Members[i];
            byte f = on ? (byte)(m.Flags | flag) : (byte)(m.Flags & ~flag);
            if (f == m.Flags) return;
            m.Flags = f; Members[i] = m;
        }

        public void ServerClearFlagAll(byte flag)
        {
            for (int i = 0; i < Members.Count; i++)
            {
                var m = Members[i];
                if ((m.Flags & flag) == 0) continue;
                m.Flags = (byte)(m.Flags & ~flag); Members[i] = m;
            }
        }

        public static event Action<ulong> ProgressReported;

        // ------------------------------------------------------------------ requests
        [Rpc(SendTo.Server)]
        public void SetReadyRpc(bool ready, RpcParams p = default)
        {
            int i = IndexOf(p.Receive.SenderClientId);
            if (i < 0) return;
            var m = Members[i]; m.Ready = ready; Members[i] = m;
        }

        [Rpc(SendTo.Server)]
        public void SetSurvivorRpc(int survivor, RpcParams p = default)
        {
            int i = IndexOf(p.Receive.SenderClientId);
            if (i < 0) return;
            var m = Members[i]; m.Survivor = survivor; Members[i] = m;
        }

        /// <summary>Any client, at the dawn its survivor was replaced (GAME_DESIGN §5 "a new survivor"): wake as someone else —
        /// the next survivor in the catalog that nobody else in the group is playing (wraps; same one if the catalog has one).</summary>
        [Rpc(SendTo.Server)]
        public void NewSurvivorRpc(RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            int i = IndexOf(id);
            if (i < 0) return;
            var cat = HollowHours.Character.SurvivorCatalog.Load();
            int n = cat != null ? cat.Count : 0;
            if (n <= 1) return;
            var m = Members[i];
            int pick = m.Survivor;
            for (int k = 1; k <= n; k++)
            {
                int c = (m.Survivor + k) % n;
                bool taken = false;
                foreach (var o in Members) if (o.ClientId != id && o.Survivor == c) { taken = true; break; }
                if (!taken) { pick = c; break; }
            }
            if (pick == m.Survivor) pick = (m.Survivor + 1) % n;
            m.Survivor = pick; Members[i] = m;
            var pl = PlayerNetSync.ForClient(id);
            if (pl != null) pl.Survivor.Value = pick;
            NetLog.Event("loop", $"client{id} wakes as a new survivor: {pick}");
        }

        [Rpc(SendTo.Server)]
        public void SetNameRpc(string name, RpcParams p = default)
        {
            int i = IndexOf(p.Receive.SenderClientId);
            if (i < 0) return;
            var m = Members[i]; m.Name = new FixedString64Bytes(SessionService.Sanitize(name)); Members[i] = m;
        }

        /// <summary>Any client: my Grace / Seals changed (after a result, at dawn, after a death).</summary>
        public void ReportLocalProgress()
        {
            if (!IsSpawned) return;
            var s = SaveSystem.Data;
            ReportProgressRpc(s.graceDays, s.awaitingNewSurvivor, string.Join(",", s.seals));
        }

        [Rpc(SendTo.Server)]
        void ReportProgressRpc(int grace, bool awaitingNewSurvivor, string sealsCsv, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            int i = IndexOf(id);
            if (i < 0) return;
            var m = Members[i];
            m.Grace = Mathf.Max(0, grace);
            Members[i] = m;
            var set = new HashSet<string>();
            if (!string.IsNullOrEmpty(sealsCsv)) foreach (var x in sealsCsv.Split(',')) if (x.Length > 0) set.Add(x);
            _seals[id] = set;
            NetLog.Event("loop", $"progress client{id}: grace={m.Grace} awaitingNew={awaitingNewSurvivor} seals={set.Count}");
            ProgressReported?.Invoke(id);
        }

        [Rpc(SendTo.Server)]
        public void SetModeRpc(SessionMode mode, string practiceTrial, RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId) return;
            Mode.Value = mode;
            PracticeTrial.Value = new FixedString64Bytes(practiceTrial ?? "");
        }

        [Rpc(SendTo.Server)]
        public void StartGameRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId || InGame.Value) return;
            ServerStart();
        }

        /// <summary>Server: leave the lobby for the chosen mode (campaign hub, a practice trial, or free roam).</summary>
        public void ServerStart()
        {
            if (!IsServer) return;
            var c = Campaign.Instance;
            if (c == null) { NetLog.Warn("no Campaign on the NetSession; loading the hub"); SceneFlow.ServerLoad(SceneFlow.Hub); return; }
            if (Mode.Value == SessionMode.Campaign) c.ServerStartCampaign();
            else c.ServerStartPractice(PracticeTrial.Value.ToString());
        }
    }
}
