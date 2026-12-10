using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using UnityEngine;

namespace HollowHours.Loop
{
    /// <summary>
    /// The red light (GAME_DESIGN §2): when a survivor's Grace reaches 0 the server dooms them (PlayerVitals.ServerDoom,
    /// LoopConfig.redLightSeconds). Every peer draws it from the synced doom time: a red shaft out of the sky onto that one
    /// person, a burning orb above their head, a ring on the ground, a red point light that swells, and a drone with a
    /// heartbeat that speeds up. At the moment of death: a white flash, a crack, the shaft collapses. The doomed player
    /// gets a subtitle, the others a toast; the local player's survivor is then lost (new survivor at dawn).
    /// Client-only, persistent (created by LoopHUD).
    /// </summary>
    public class RedLight : MonoBehaviour
    {
        static readonly Color Red = new Color(1f, 0.08f, 0.1f);

        class Fx
        {
            public PlayerVitals v;
            public GameObject root;
            public Renderer beam, ring, orb;
            public Light light;
            public AudioSource drone;
            public float dying = -1f; // time since death (after), -1 while burning
            public float total;
        }

        readonly Dictionary<PlayerVitals, Fx> _fx = new Dictionary<PlayerVitals, Fx>();
        readonly List<PlayerVitals> _gone = new List<PlayerVitals>();
        readonly HashSet<ulong> _announced = new HashSet<ulong>();
        MaterialPropertyBlock _mpb;
        bool _localLostHandled;

        /// <summary>Local survivor died under the red light this scene (LoopHUD shows the loss card).</summary>
        public static bool LocalDiedUnderRedLight { get; private set; }
        public static event System.Action LocalLost;

        void Update()
        {
            foreach (var v in PlayerVitals.All)
            {
                if (v == null || !v.IsSpawned || !v.IsDoomed) continue;
                if (!_fx.ContainsKey(v) && v.IsAliveOrDowned) _fx[v] = Make(v);
            }
            _gone.Clear();
            foreach (var kv in _fx)
            {
                var f = kv.Value;
                if (f.v == null || !f.v.IsSpawned || f.root == null) { _gone.Add(kv.Key); continue; }
                if (f.dying < 0f && !f.v.IsAliveOrDowned) Die(f);
                if (!Tick(f)) _gone.Add(kv.Key);
            }
            foreach (var g in _gone)
            {
                if (_fx.TryGetValue(g, out var f) && f.root != null) Destroy(f.root);
                _fx.Remove(g);
            }
            // a new scene/dawn: forget the local flag once the local player is alive and not doomed
            var me = PlayerVitals.Local;
            if (me != null && me.IsSpawned && me.IsAlive && !me.IsDoomed) { LocalDiedUnderRedLight = false; _localLostHandled = false; }
        }

        Fx Make(PlayerVitals v)
        {
            var f = new Fx { v = v, total = Mathf.Max(1f, v.DoomRemaining) };
            f.root = new GameObject("RedLight_client" + v.OwnerClientId);
            var glow = LoopArt.Glow;
            if (glow != null)
            {
                f.beam = Prim(PrimitiveType.Cylinder, "Shaft", f.root.transform, new Vector3(0, 60f, 0), new Vector3(1.3f, 60f, 1.3f), glow).GetComponent<Renderer>();
                f.ring = Prim(PrimitiveType.Cylinder, "Ring", f.root.transform, new Vector3(0, 0.03f, 0), new Vector3(2.6f, 0.02f, 2.6f), glow).GetComponent<Renderer>();
            }
            f.orb = Prim(PrimitiveType.Sphere, "Orb", f.root.transform, new Vector3(0, 2.45f, 0), Vector3.one * 0.32f, LoopArt.Paper).GetComponent<Renderer>();
            f.light = new GameObject("Light").AddComponent<Light>();
            f.light.transform.SetParent(f.root.transform, false);
            f.light.transform.localPosition = new Vector3(0, 2.6f, 0);
            f.light.type = LightType.Point; f.light.color = Red; f.light.range = 10f; f.light.shadows = LightShadows.None;
            f.drone = f.root.AddComponent<AudioSource>();
            f.drone.clip = LoopAudio.RedLightDrone; f.drone.loop = true; f.drone.spatialBlend = v.IsOwner ? 0.2f : 0.85f;
            f.drone.minDistance = 3f; f.drone.maxDistance = 40f; f.drone.volume = 0f; f.drone.Play();

            if (_announced.Add(v.OwnerClientId))
            {
                if (v.IsOwner)
                    Subtitles.Say("", "猶予が尽きた。", "Your Grace has run out.", 4.5f);
                else
                {
                    var name = PlayerNetSync.ForClient(v.OwnerClientId)?.DisplayName ?? "someone";
                    GameHUD.Instance?.Toast($"{name} の頭上に赤い光が降りた", $"The red light has come for {name}.", 4f);
                }
                NetLog.Event("loop", $"client: red light over client{v.OwnerClientId} ({v.DoomRemaining:0.0}s)");
            }
            return f;
        }

        static GameObject Prim(PrimitiveType t, string name, Transform parent, Vector3 pos, Vector3 scale, Material m)
        {
            var g = GameObject.CreatePrimitive(t);
            g.name = name;
            Destroy(g.GetComponent<Collider>());
            g.transform.SetParent(parent, false);
            g.transform.localPosition = pos; g.transform.localScale = scale;
            var r = g.GetComponent<Renderer>();
            r.sharedMaterial = m; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return g;
        }

        /// <summary>Returns false when the effect is finished.</summary>
        bool Tick(Fx f)
        {
            f.root.transform.position = f.v.transform.position;
            _mpb ??= new MaterialPropertyBlock();
            float k; // 0 → 1 over the doom, then collapse
            if (f.dying < 0f)
            {
                k = 1f - Mathf.Clamp01(f.v.DoomRemaining / f.total);
                float beat = Mathf.Lerp(1.1f, 3.2f, k);                         // heartbeat speeds up
                float pulse = 0.75f + 0.25f * Mathf.Abs(Mathf.Sin(Time.time * Mathf.PI * beat));
                float grow = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(k * 3f));      // fast arrival, then it burns
                Set(f, (0.6f + 1.6f * k) * grow * pulse, 1f);
                f.drone.volume = Mathf.Lerp(0.25f, 0.9f, k) * grow;
                f.drone.pitch = Mathf.Lerp(0.95f, 1.25f, k);
                return true;
            }
            f.dying += Time.deltaTime;
            float t = f.dying;
            float burst = t < 0.25f ? 4f : Mathf.Lerp(4f, 0f, (t - 0.25f) / 1.6f);
            float width = Mathf.Lerp(1f, 0.05f, Mathf.Clamp01(t / 1.4f));
            Set(f, Mathf.Max(0f, burst), width);
            f.drone.volume = Mathf.Max(0f, 0.9f - t);
            return t < 2.2f;
        }

        void Set(Fx f, float intensity, float width)
        {
            if (f.beam != null)
            {
                f.beam.transform.localScale = new Vector3(1.3f * width, 60f, 1.3f * width);
                _mpb.Clear(); _mpb.SetColor("_Color", Red * intensity * 1.4f); f.beam.SetPropertyBlock(_mpb);
            }
            if (f.ring != null) { _mpb.Clear(); _mpb.SetColor("_Color", Red * intensity * 0.8f); f.ring.SetPropertyBlock(_mpb); }
            _mpb.Clear();
            _mpb.SetColor("_BaseColor", Color.Lerp(new Color(0.3f, 0.02f, 0.02f), Red, Mathf.Clamp01(intensity)));
            _mpb.SetColor("_EmissionColor", Red * (3f * intensity));
            f.orb.SetPropertyBlock(_mpb);
            f.orb.transform.localScale = Vector3.one * (0.3f + 0.08f * intensity) * width;
            f.light.intensity = 2f + 5f * intensity;
        }

        void Die(Fx f)
        {
            f.dying = 0f;
            LoopAudio.RedLightDeath(f.v.transform.position);
            if (f.v.IsOwner)
            {
                GameHUD.Instance?.Flash(new Color(1f, 0.95f, 0.95f), 1.6f);
                RigLink.Shake(1.2f, 0.8f);
                if (!_localLostHandled)
                {
                    _localLostHandled = true;
                    LocalDiedUnderRedLight = true;
                    // this survivor is gone: the next one wakes at dawn with fresh Grace
                    Grace.SurvivorLost();
                    NetSession.Instance?.ReportLocalProgress();
                    NetLog.Event("loop", "local survivor died under the red light (survivor lost)");
                    LocalLost?.Invoke();
                }
            }
            else GameHUD.Instance?.Flash(new Color(1f, 0.2f, 0.2f, 0.5f), 0.6f);
        }
    }
}
