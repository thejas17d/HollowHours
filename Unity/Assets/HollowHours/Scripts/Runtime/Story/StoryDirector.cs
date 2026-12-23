using System;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Story
{
    public enum StoryBeat : byte { None = 0, ColdOpen = 1, Wake = 2, Explore = 3, Watcher = 4, Broadcast = 5, Done = 6 }

    /// <summary>
    /// The opening of a new campaign (docs/STORY.md §2), on the persistent NetSession object next to Campaign.
    /// The SERVER owns the beat and its start time (NetworkVariables), so every peer, and anyone who joins late, sees the
    /// same moment; each peer presents it locally (StoryStage in the hub scene, StoryOverlay on screen, TutorialCoach for its
    /// own player). Beats advance on server timers with soft gates (someone read the phone / walked on), so nobody can block
    /// the group. The host (or a solo player) can hold to skip. When the opening ends the Campaign goes straight to dusk.
    /// </summary>
    public class StoryDirector : NetworkBehaviour
    {
        public static StoryDirector Instance { get; private set; }
        /// <summary>All peers: the beat changed (new beat).</summary>
        public static event Action<StoryBeat> BeatChanged;

        public StoryConfig config;

        public readonly NetworkVariable<StoryBeat> Beat = new NetworkVariable<StoryBeat>(StoryBeat.None);
        public readonly NetworkVariable<double> BeatStart = new NetworkVariable<double>(0);
        public readonly NetworkVariable<bool> PhoneRead = new NetworkVariable<bool>(false);

        StoryConfig C => config != null ? config : (config = ScriptableObject.CreateInstance<StoryConfig>());
        public StoryConfig Config => C;
        public double Now => NetworkManager != null ? NetworkManager.ServerTime.Time : 0;
        public float BeatElapsed => BeatStart.Value <= 0 ? 0f : (float)Math.Max(0, Now - BeatStart.Value);
        public bool Running => Beat.Value != StoryBeat.None && Beat.Value != StoryBeat.Done;

        double _phoneReadAt;
        bool _ended, _skippedEarly;

        public override void OnNetworkSpawn()
        {
            Instance = this;
            Beat.OnValueChanged += OnBeat;
            if (IsServer) SessionService.HostResumed += ServerShift;
            StoryOverlay.Ensure();
            StoryBeats.Ensure();
        }

        public override void OnNetworkDespawn()
        {
            if (Instance == this) Instance = null;
            Beat.OnValueChanged -= OnBeat;
            SessionService.HostResumed -= ServerShift;
            StoryState.ResetAll();
            StoryOverlay.Instance?.ClearAll();
        }

        void OnBeat(StoryBeat a, StoryBeat b)
        {
            NetLog.Event("story", $"beat {a} -> {b}");
            if (b == StoryBeat.ColdOpen) StoryOverlay.Ensure().Black(1f, 0.7f); // "Begin the night": fade out of the Title into the cold open
            if (b == StoryBeat.Done || b == StoryBeat.None)
            {
                if (a != StoryBeat.None && a != StoryBeat.Done && BeatStart.Value > 0) MarkSeenLocally();
                if (StoryStage.Instance == null) { StoryState.ResetAll(); StoryOverlay.Instance?.ClearAll(); }
            }
            BeatChanged?.Invoke(b);
        }

        void ServerShift(double d) { if (BeatStart.Value > 0) BeatStart.Value += d; if (_phoneReadAt > 0) _phoneReadAt += d; }

        // ================================================================== who sees the opening
        /// <summary>Server, at campaign start: a fresh group (no Seals anywhere) with at least one member who has not seen it.
        /// -hh-prologue play|skip overrides (bots default to skip so the older loop tests stay short).</summary>
        public static bool ServerShouldPlay()
        {
            var a = (NetLaunchArgs.Prologue ?? "").ToLowerInvariant();
            if (a == "play") return true;
            if (a == "skip" || (NetLaunchArgs.Bot && a == "")) return false;
            var s = NetSession.Instance;
            if (s == null) return false;
            if (s.ServerGroupSeals().Count > 0) return false;
            foreach (var m in s.Members) if (!s.ServerHasSeenPrologue(m.ClientId)) return true;
            return false;
        }

        public static bool LocalHasSeen => SaveSystem.Data.hintsShown.Contains("story.prologue");

        static void MarkSeenLocally()
        {
            if (!LocalHasSeen) { SaveSystem.Data.hintsShown.Add("story.prologue"); SaveSystem.Save(); }
        }

        // ================================================================== server
        /// <summary>Server, as the campaign starts loading the hub: go black now (the opening's clock starts in ServerBegin).</summary>
        public void ServerPrepare()
        {
            if (!IsServer) return;
            _ended = false; _skippedEarly = false;
            PhoneRead.Value = false;
            BeatStart.Value = 0;
            Beat.Value = StoryBeat.ColdOpen;
        }

        public void ServerBegin()
        {
            if (!IsServer) return;
            if (_skippedEarly)
            {
                // the host skipped while the hub was still loading
                _skippedEarly = false; _ended = true;
                NetLog.Event("story", "prologue done (skipped before it began)");
                SetBeat(StoryBeat.Done);
                Campaign.Instance?.ServerEndPrologue();
                return;
            }
            _ended = false;
            _phoneReadAt = 0;
            PhoneRead.Value = false;
            NetLog.Event("story", "prologue begins");
            SetBeat(StoryBeat.ColdOpen);
        }

        /// <summary>Server: stop without ending the loop (back to the lobby, scene change).</summary>
        public void ServerAbort()
        {
            if (!IsServer || !Running) return;
            _ended = true;
            SetBeat(StoryBeat.None);
        }

        void SetBeat(StoryBeat b)
        {
            BeatStart.Value = Now;
            Beat.Value = b;
        }

        void Update()
        {
            if (!IsSpawned) return;
            if (IsServer) ServerTick();
        }

        void ServerTick()
        {
            if (!Running || _ended || BeatStart.Value <= 0) return;
            if (!SceneFlow.IsHub(SceneManager.GetActiveScene().name)) return;
            if (Time.unscaledDeltaTime > 4.5f) return; // a stall: SessionService shifts BeatStart in LateUpdate (see Campaign.ServerTick)
            float t = BeatElapsed;
            var c = C;
            switch (Beat.Value)
            {
                case StoryBeat.ColdOpen:
                    if (t >= c.coldOpen) SetBeat(StoryBeat.Wake);
                    break;
                case StoryBeat.Wake:
                    if (t >= c.wake) SetBeat(StoryBeat.Explore);
                    break;
                case StoryBeat.Explore:
                    bool phoneDone = PhoneRead.Value && Now - _phoneReadAt >= c.phoneLinger;
                    bool walked = t > 6f && FurthestDownAlley() >= c.watcherTrigger;
                    if (phoneDone || walked || t >= c.exploreMax)
                    {
                        NetLog.Event("story", $"explore ends ({(phoneDone ? "phone read" : walked ? "walked on" : "time")})");
                        SetBeat(StoryBeat.Watcher);
                    }
                    break;
                case StoryBeat.Watcher:
                    if (t >= c.watcher) SetBeat(StoryBeat.Broadcast);
                    break;
                case StoryBeat.Broadcast:
                    if (t >= BroadcastSeconds(c)) ServerFinish("played through");
                    break;
            }
        }

        /// <summary>Length of the first broadcast beat (the same table every peer plays).</summary>
        public static float BroadcastSeconds(StoryConfig c)
        {
            float t = c.broadcastLead;
            for (int i = 0; i < StoryLines.FirstBroadcast.GetLength(0); i++) t += LineSeconds(i) + BroadcastGap;
            return t + 3.5f;
        }

        public const float BroadcastGap = 0.55f;
        public static float LineSeconds(int i) => float.Parse(StoryLines.FirstBroadcast[i, 2], System.Globalization.CultureInfo.InvariantCulture);

        void ServerFinish(string why)
        {
            if (_ended) return;
            _ended = true;
            NetLog.Event("story", $"prologue done ({why})");
            SetBeat(StoryBeat.Done);
            var c = Campaign.Instance;
            if (c != null && c.P == LoopPhase.Prologue) c.ServerEndPrologue();
            else _skippedEarly = true; // still loading the hub: the campaign goes to dusk as soon as it gets there
        }

        /// <summary>How far the furthest living player is down the alley from SP_0 (metres, along its forward).</summary>
        float FurthestDownAlley()
        {
            var sp = StoryStage.SpawnFrame(out var fwd);
            float best = 0f;
            foreach (var p in PlayerNetSync.All)
            {
                if (p == null) continue;
                best = Mathf.Max(best, Vector3.Dot(p.transform.position - sp, fwd));
            }
            return best;
        }

        // ================================================================== requests (any peer)
        /// <summary>Host / solo: skip the rest of the opening.</summary>
        public void RequestSkip() => SkipRpc();

        [Rpc(SendTo.Server)]
        void SkipRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId || !Running) return;
            NetLog.Event("story", $"host skips the opening at {Beat.Value}");
            ServerFinish("skipped");
        }

        /// <summary>The local player read the phone.</summary>
        public void ReportPhoneRead() => PhoneReadRpc();

        [Rpc(SendTo.Server)]
        void PhoneReadRpc(RpcParams p = default)
        {
            if (PhoneRead.Value || !Running) return;
            PhoneRead.Value = true;
            _phoneReadAt = Now;
            NetLog.Event("story", $"phone read by client{p.Receive.SenderClientId}");
        }

        public bool LocalIsHost => NetworkManager != null && NetworkManager.IsHost;

        // ================================================================== objective (Campaign shows it during the opening)
        public string Objective(bool jp)
        {
            switch (Beat.Value)
            {
                case StoryBeat.Explore: return jp ? "誰かいないか探せ" : "Look for anyone else.";
                case StoryBeat.Watcher: return jp ? "路地の奥に誰かいる — 身を低くしろ" : "Someone is at the end of the alley. Stay low.";
                case StoryBeat.Broadcast: return jp ? "放送を聞け" : "Listen.";
                default: return "";
            }
        }
    }
}
