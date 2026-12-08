using System;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Net
{
    public struct LobbyMember : INetworkSerializable, IEquatable<LobbyMember>
    {
        public ulong ClientId;
        public FixedString64Bytes Name;
        public int Survivor;
        public bool Ready;
        public int Slot;

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref ClientId);
            s.SerializeValue(ref Name);
            s.SerializeValue(ref Survivor);
            s.SerializeValue(ref Ready);
            s.SerializeValue(ref Slot);
        }

        public bool Equals(LobbyMember o) => ClientId == o.ClientId && Name.Equals(o.Name) && Survivor == o.Survivor && Ready == o.Ready && Slot == o.Slot;
        public override bool Equals(object obj) => obj is LobbyMember m && Equals(m);
        public override int GetHashCode() => ClientId.GetHashCode();
    }

    public enum Destination { Alley = 0, LastTrain = 1 }

    /// <summary>
    /// The room (persistent server-spawned NetworkObject, survives scene loads): members with name / survivor / ready / slot,
    /// the host's chosen destination, and whether a game scene is running.
    /// </summary>
    public class NetSession : NetworkBehaviour
    {
        public static NetSession Instance { get; private set; }
        public static event Action Changed;

        public NetworkList<LobbyMember> Members;
        public readonly NetworkVariable<Destination> Dest = new NetworkVariable<Destination>(Destination.LastTrain);
        public readonly NetworkVariable<bool> InGame = new NetworkVariable<bool>(false);
        public readonly NetworkVariable<FixedString64Bytes> Address = new NetworkVariable<FixedString64Bytes>();

        void Awake() { Members = new NetworkList<LobbyMember>(); }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            DontDestroyOnLoad(gameObject);
            Members.OnListChanged += _ => Changed?.Invoke();
            Dest.OnValueChanged += (a, b) => Changed?.Invoke();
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
            // Online room codes arrive after the server started.
            if (IsServer && SessionService.Instance != null)
            {
                var code = SessionService.Instance.RoomCode ?? "";
                if (Address.Value.ToString() != code) Address.Value = new FixedString64Bytes(code);
            }
        }

        void ServerOnConnected(ulong id) => ServerAdd(id);

        void ServerOnDisconnected(ulong id)
        {
            for (int i = Members.Count - 1; i >= 0; i--)
                if (Members[i].ClientId == id) Members.RemoveAt(i);
        }

        void ServerAdd(ulong id)
        {
            if (IndexOf(id) >= 0) return;
            var info = SessionService.Pending.TryGetValue(id, out var p) ? p : ("Survivor", 0);
            int slot = 0;
            while (SlotTaken(slot)) slot++;
            Members.Add(new LobbyMember
            {
                ClientId = id, Name = new FixedString64Bytes(info.Item1), Survivor = info.Item2,
                Ready = id == NetworkManager.ServerClientId, Slot = slot,
            });
            NetLog.Event("lobby", $"member client{id} '{info.Item1}' slot={slot}");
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

        [Rpc(SendTo.Server)]
        public void SetNameRpc(string name, RpcParams p = default)
        {
            int i = IndexOf(p.Receive.SenderClientId);
            if (i < 0) return;
            var m = Members[i]; m.Name = new FixedString64Bytes(SessionService.Sanitize(name)); Members[i] = m;
        }

        [Rpc(SendTo.Server)]
        public void SetDestinationRpc(Destination d, RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId) return;
            Dest.Value = d;
        }

        [Rpc(SendTo.Server)]
        public void StartGameRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId || InGame.Value) return;
            SceneFlow.ServerLoad(SceneFlow.SceneFor(Dest.Value));
        }
    }
}
