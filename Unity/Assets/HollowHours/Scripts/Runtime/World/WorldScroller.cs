using System.Collections.Generic;
using UnityEngine;

namespace HollowHours.World
{
    /// <summary>
    /// Scrolls the world past the (static) train. Layout is a pure function of the distance to the terminus D:
    /// a chunk covering D in [d0, d0 + 50) sits at world z = d - (d0 + 50) where d = TrainWorld.DistanceToTerminus
    /// (the train front is at z = 0). So every client shows the same world for the same synced distance and the
    /// buffer stop (D = 0) is exactly 'd' metres ahead of the cab.
    /// Zones (defaults): viaduct through the city (station at ~6.6 km) -> cutting + tunnel portal at 4.5 km ->
    /// tunnel -> exit portal at 1.65 km -> freight yard -> buffer stop at 0 -> end wall.
    /// Chunk instances are pooled clones of inactive kit templates under World/Kit.
    /// </summary>
    public class WorldScroller : MonoBehaviour
    {
        public static WorldScroller Instance { get; private set; }
        public WorldChunk[] kit = new WorldChunk[0];
        public float chunkLength = 50f;
        public float ahead = 450f, behind = 260f;
        [Header("Zones (metres to the terminus)")]
        public float stationFrom = 6500f, stationTo = 6700f;
        public float cutFrom = 4550f, portalIn = 4500f, portalOut = 1600f, yardFrom = 1550f;

        readonly Dictionary<string, WorldChunk> _templates = new Dictionary<string, WorldChunk>();
        readonly Dictionary<string, Stack<WorldChunk>> _pool = new Dictionary<string, Stack<WorldChunk>>();
        readonly Dictionary<long, WorldChunk> _live = new Dictionary<long, WorldChunk>();
        readonly List<long> _drop = new List<long>();
        Transform _liveRoot;

        public IEnumerable<WorldChunk> Live => _live.Values;

        void Awake() { EnsureInit(); }

        /// <summary>Collect the kit templates (also usable in edit mode for screenshots).</summary>
        public void EnsureInit()
        {
            Instance = this;
            if (_liveRoot != null) return;
            foreach (var k in kit)
                if (k != null) { _templates[k.kind] = k; k.gameObject.SetActive(false); }
            _liveRoot = new GameObject("Live").transform;
            _liveRoot.SetParent(transform, false);
        }

        /// <summary>Editor: destroy every live/pooled piece (after screenshots, before saving).</summary>
        public void EditorClear()
        {
            if (_liveRoot != null) DestroyImmediate(_liveRoot.gameObject);
            _liveRoot = null; _live.Clear(); _pool.Clear(); _templates.Clear(); _staged = false;
        }

        void OnDestroy() { if (Instance == this) Instance = null; }

        static uint H(long x)
        {
            unchecked
            {
                uint h = (uint)(x * 2654435761L) ^ 0x9E3779B9u;
                h ^= h >> 15; h *= 0x85EBCA6Bu; h ^= h >> 13;
                return h;
            }
        }

        string Pick(long d0, params string[] kinds)
        {
            var ok = new List<string>();
            foreach (var k in kinds) if (_templates.ContainsKey(k)) ok.Add(k);
            if (ok.Count == 0) return null;
            return ok[(int)(H(d0 / 50) % (uint)ok.Count)];
        }

        // ---- staged ending: when the brake goes on far from the terminus, the layout beyond what can already be
        // seen is rewritten so the train still comes to rest 40-90 m in front of a lit buffer stop.
        bool _staged;
        long _stageCut, _stageTerminus, _stageTransition;
        string _stageClass;

        /// <summary>Called when the brake is applied. dNow = current distance, dStop = predicted distance at standstill.</summary>
        public void StageStop(float dNow, float dStop)
        {
            long t = (long)Mathf.Floor((dStop - 40f) / chunkLength) * (long)chunkLength;
            if (t < 50) { _staged = false; return; }          // real buffer stop is close enough: keep the real layout
            long cut = (long)Mathf.Floor((dNow - 200f) / chunkLength) * (long)chunkLength;
            if (cut <= t) cut = t + (long)chunkLength;
            _stageClass = ClassOf(RealKindAt(cut));
            _stageTerminus = t;
            _stageCut = cut;
            long gapChunks = (cut - t) / (long)chunkLength;   // chunks between the terminus and the cut (incl. the terminus)
            _stageTransition = _stageClass == "ground" ? long.MinValue : (gapChunks >= 3 ? t + 100 : t + 50);
            _staged = true;
            // drop pieces that are now wrong (all beyond the cut; they are > 200 m ahead in fog/tunnel)
            _drop.Clear();
            foreach (var kv in _live) if (kv.Key < cut && kv.Value.kind != KindAt(kv.Key)) _drop.Add(kv.Key);
            foreach (var k in _drop) { Release(_live[k]); _live.Remove(k); }
        }

        /// <summary>Back to the real layout (new run).</summary>
        public void ResetStage()
        {
            _staged = false;
            foreach (var kv in _live) Release(kv.Value);
            _live.Clear();
        }

        static string ClassOf(string kind)
        {
            if (kind == null) return "ground";
            if (kind.StartsWith("W_Tunnel") || kind == "W_PortalIn") return "tunnel";
            if (kind.StartsWith("W_Viaduct") || kind == "W_Station") return "viaduct";
            return "ground";
        }

        /// <summary>Which kit piece covers [d0, d0 + 50) (staging applied).</summary>
        public string KindAt(long d0)
        {
            if (!_staged || d0 >= _stageCut) return RealKindAt(d0);
            if (d0 < _stageTerminus) return Pick(d0, "W_End");
            if (d0 == _stageTerminus) return Pick(d0, "W_Terminus");
            if (d0 == _stageTransition)
                return _stageClass == "tunnel" ? Pick(d0, "W_PortalOut", "W_Yard_A") : Pick(d0, "W_Ramp", "W_Yard_A");
            if (d0 < _stageTransition || _stageClass == "ground") return Pick(d0, "W_Yard_A", "W_Yard_B", "W_Yard_A");
            return _stageClass == "tunnel" ? Pick(d0, "W_Tunnel_A") : Pick(d0, "W_Viaduct_A", "W_Viaduct_B", "W_Viaduct_C");
        }

        /// <summary>The un-staged layout.</summary>
        public string RealKindAt(long d0)
        {
            if (d0 < 0) return Pick(d0, "W_End");
            if (d0 < 50) return Pick(d0, "W_Terminus");
            if (d0 < yardFrom) return Pick(d0, "W_Yard_A", "W_Yard_B", "W_Yard_A");
            if (d0 < portalOut) return Pick(d0, "W_PortalOut", "W_Yard_A");
            if (d0 < portalIn - 50) return Pick(d0, (d0 / 50) % 7 == 3 ? "W_Tunnel_B" : "W_Tunnel_A", "W_Tunnel_A");
            if (d0 < portalIn) return Pick(d0, "W_PortalIn", "W_Tunnel_A");
            if (d0 < cutFrom + 150) return Pick(d0, "W_Cut", "W_Viaduct_A");
            if (d0 < cutFrom + 200) return Pick(d0, "W_Ramp", "W_Cut", "W_Viaduct_A");
            if (d0 >= stationFrom && d0 < stationTo) return Pick(d0, "W_Station", "W_Viaduct_A");
            return Pick(d0, "W_Viaduct_A", "W_Viaduct_B", "W_Viaduct_C");
        }

        /// <summary>1 = open air (rain), 0 = tunnel.</summary>
        public float RainAmountAt(float d)
        {
            // inside the tunnel (between the portals) no rain reaches the train; fade over ~30 m around each portal
            if (_staged && _stageClass == "tunnel" && d < _stageCut)
            {
                float exitD = _stageTransition + 30f;   // staged exit portal face (piece y = 20)
                return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(exitD + 15f, exitD - 15f, d));
            }
            // portal faces: exit portal at D = portalOut - 20, entry portal at D = portalIn - 30 (see train_world.py)
            float inT = Mathf.Min(Mathf.InverseLerp(portalOut - 32f, portalOut - 8f, d), Mathf.InverseLerp(portalIn - 18f, portalIn - 42f, d));
            return 1f - Mathf.SmoothStep(0f, 1f, inT);
        }

        public void Sync(float d)
        {
            if (_templates.Count == 0) return;
            long first = (long)Mathf.Floor((d - ahead) / chunkLength) * (long)chunkLength;
            long last = (long)Mathf.Floor((d + behind) / chunkLength) * (long)chunkLength;
            _drop.Clear();
            foreach (var kv in _live) if (kv.Key < first || kv.Key > last) _drop.Add(kv.Key);
            foreach (var k in _drop) { Release(_live[k]); _live.Remove(k); }
            for (long d0 = first; d0 <= last; d0 += (long)chunkLength)
            {
                if (!_live.TryGetValue(d0, out var c))
                {
                    var kind = KindAt(d0);
                    if (kind == null) continue;
                    c = Get(kind);
                    c.d0 = d0;
                    _live[d0] = c;
                }
                c.transform.localPosition = new Vector3(0f, 0f, d - (d0 + chunkLength));
            }
        }

        WorldChunk Get(string kind)
        {
            if (_pool.TryGetValue(kind, out var st) && st.Count > 0)
            {
                var c = st.Pop();
                c.gameObject.SetActive(true);
                return c;
            }
            var t = _templates[kind];
            var inst = Instantiate(t, _liveRoot);
            inst.name = kind;
            inst.gameObject.SetActive(true);
            inst.ApplyLighting();   // (OnEnable does this in play mode; explicit for editor screenshots)
            return inst;
        }

        void Release(WorldChunk c)
        {
            c.gameObject.SetActive(false);
            if (!_pool.TryGetValue(c.kind, out var st)) _pool[c.kind] = st = new Stack<WorldChunk>();
            st.Push(c);
        }

        /// <summary>Pre-instantiate a few of each piece so the first minutes don't hitch on Instantiate.</summary>
        public void Prewarm(int each)
        {
            foreach (var kv in _templates)
            {
                if (!_pool.TryGetValue(kv.Key, out var st)) _pool[kv.Key] = st = new Stack<WorldChunk>();
                for (int i = st.Count; i < each; i++)
                {
                    var inst = Instantiate(kv.Value, _liveRoot);
                    inst.name = kv.Key; inst.gameObject.SetActive(false);
                    st.Push(inst);
                }
            }
        }

        void Start() { Prewarm(3); }
    }
}
