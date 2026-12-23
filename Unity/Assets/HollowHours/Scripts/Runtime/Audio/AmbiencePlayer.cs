// Hollow Hours — ambience runtime (owner: audio). Driven by AudioDirector.Update; no MonoBehaviour of its own.
using System.Collections.Generic;
using UnityEngine;

namespace HollowHours.Audio
{
    /// <summary>
    /// Plays an AmbienceProfile around the listener:
    /// * beds — 2D stereo loops, cross-faded by sky exposure (9 raycasts, staggered 3 per frame);
    /// * scatters — random one-shots placed around the listener (drips, splashes, crows, far sirens…);
    /// * emitters — loops attached to scene lights/objects found at load (vending hum, neon buzz). Only the nearest
    ///   maxVoices per rule play; pooled sources fade out, jump to the new nearest candidate and fade back in;
    /// * walls — loops that hug the wall base left/right of the listener (gutter streams).
    /// </summary>
    public class AmbiencePlayer
    {
        class Bed { public BedLayer layer; public AudioSource src; public float vol; public bool dying; }
        class Emit { public AudioSource src; public int target = -1; public int pending = -1; public float vol; }
        class RuleState
        {
            public EmitterRule rule; public readonly List<Vector3> points = new List<Vector3>();
            public Emit[] voices; public float nextOneShot;
        }
        class WallState { public WallLayer layer; public AudioSource[] src = new AudioSource[2]; public Vector3[] pos = new Vector3[2]; public float[] vol = new float[2]; }

        readonly AudioDirector _d;
        readonly Transform _root;
        AmbienceProfile _p;
        readonly List<Bed> _beds = new List<Bed>();
        readonly List<RuleState> _rules = new List<RuleState>();
        readonly List<WallState> _walls = new List<WallState>();
        float[] _scatterNext = new float[0];
        bool _rescan;
        float _rescanAt;

        // exposure
        static readonly Vector3[] Rays = BuildRays();
        readonly bool[] _rayOpen = new bool[Rays.Length];
        int _rayIdx;
        float _upHit = 999f;
        float _wallTimer, _emitTimer;
        /// <summary>0 = fully covered, 1 = open sky (smoothed).</summary>
        public float OpenAmount { get; private set; } = 1f;
        /// <summary>0..1, high right under a low roof (awning/eave) with the sky close by (smoothed).</summary>
        public float AwningAmount { get; private set; }

        public AmbiencePlayer(AudioDirector d)
        {
            _d = d;
            _root = new GameObject("Ambience").transform;
            _root.SetParent(d.transform, false);
        }

        static Vector3[] BuildRays()
        {
            var r = new List<Vector3> { Vector3.up };
            for (int i = 0; i < 4; i++)
            {
                float a = i * 90f + 45f;
                r.Add(Quaternion.Euler(0, a, 0) * Quaternion.Euler(-50f, 0, 0) * Vector3.forward); // 40° from vertical
                r.Add(Quaternion.Euler(0, a + 45f, 0) * Quaternion.Euler(-20f, 0, 0) * Vector3.forward); // 70° from vertical
            }
            return r.ToArray();
        }

        public void Rescan() { _rescan = true; _rescanAt = Time.unscaledTime + 0.5f; }

        // ------------------------------------------------------------------ profile switch
        public void SetProfile(AmbienceProfile p)
        {
            _p = p;
            foreach (var b in _beds) b.dying = true;
            foreach (var rs in _rules) foreach (var v in rs.voices) if (v.src != null) Object.Destroy(v.src.gameObject);
            _rules.Clear();
            foreach (var w in _walls) foreach (var s in w.src) if (s != null) Object.Destroy(s.gameObject);
            _walls.Clear();
            if (p == null) { _scatterNext = new float[0]; return; }

            var lib = _d.Library;
            foreach (var layer in p.beds)
            {
                var bank = lib.Bank(layer.bank); var clip = bank?.Pick();
                if (clip == null) continue;
                var s = _d.MakeSource("Bed_" + layer.bank, AudioBus.Ambience, true, _root);
                s.clip = clip; s.loop = true; s.volume = 0f; s.pitch = layer.pitch; s.priority = 40;
                s.time = Random.Range(0f, clip.length * 0.95f);
                s.Play();
                _beds.Add(new Bed { layer = layer, src = s });
            }
            _scatterNext = new float[p.scatters.Length];
            for (int i = 0; i < _scatterNext.Length; i++)
                _scatterNext[i] = Time.unscaledTime + Random.Range(0.5f, Mathf.Max(1f, p.scatters[i].interval.y * 0.6f));
            foreach (var r in p.emitters)
            {
                var rs = new RuleState { rule = r, voices = new Emit[Mathf.Clamp(r.maxVoices, 0, 6)] };
                rs.nextOneShot = Time.unscaledTime + Random.Range(r.oneShotInterval.x * 0.3f, r.oneShotInterval.y);
                for (int i = 0; i < rs.voices.Length; i++) rs.voices[i] = new Emit();
                _rules.Add(rs);
            }
            foreach (var w in p.walls)
            {
                var clip = lib.Bank(w.bank)?.Pick();
                if (clip == null) continue;
                var ws = new WallState { layer = w };
                for (int i = 0; i < 2; i++)
                {
                    var s = _d.MakeSource($"Wall_{w.bank}_{i}", AudioBus.Ambience, false, _root);
                    s.clip = clip; s.loop = true; s.volume = 0f; s.priority = 150;
                    AudioDirector.Configure3D(s, w.minDistance, w.maxDistance, 1f, 90f);
                    s.time = Random.Range(0f, clip.length * 0.95f); s.Play();
                    ws.src[i] = s;
                }
                _walls.Add(ws);
            }
            Rescan();
        }

        // ------------------------------------------------------------------ per frame
        public void Tick(float dt, bool voiceActive)
        {
            var lt = _d.ListenerTransform;
            Vector3 lp = _d.ListenerPos;
            if (lt != null) UpdateExposure(lp);
            float duck = !_d.HasMixer && voiceActive ? 0.45f : 1f;
            float ambGain = _d.FallbackGain(AudioBus.Ambience) * duck;

            for (int i = _beds.Count - 1; i >= 0; i--)
            {
                var b = _beds[i];
                float target = b.dying ? 0f : b.layer.volume * Weight(b.layer.when);
                b.vol = Mathf.MoveTowards(b.vol, target, dt * (b.dying ? 0.6f : 0.5f));
                b.src.volume = b.vol * ambGain;
                if (b.dying && b.vol <= 0f) { Object.Destroy(b.src.gameObject); _beds.RemoveAt(i); }
            }
            if (_p == null || lt == null) return;

            if (_rescan && Time.unscaledTime >= _rescanAt) { _rescan = false; ScanEmitters(); }
            Scatters(lp, lt);
            _emitTimer -= dt;
            if (_emitTimer <= 0f) { _emitTimer = 0.25f; AssignEmitters(lp); }
            FadeEmitters(dt, ambGain);
            if (_walls.Count > 0) Walls(dt, lp, lt, ambGain);
        }

        float Weight(Exposure e)
        {
            switch (e)
            {
                case Exposure.Open: return OpenAmount;
                case Exposure.Covered: return 1f - OpenAmount;
                case Exposure.UnderAwning: return AwningAmount;
                default: return 1f;
            }
        }

        void UpdateExposure(Vector3 lp)
        {
            for (int k = 0; k < 3; k++)
            {
                int i = _rayIdx; _rayIdx = (_rayIdx + 1) % Rays.Length;
                bool hit = Physics.Raycast(lp, Rays[i], out var h, 80f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                _rayOpen[i] = !hit;
                if (i == 0) _upHit = hit ? h.distance : 999f;
            }
            int open = 0; for (int i = 0; i < _rayOpen.Length; i++) if (_rayOpen[i]) open++;
            float o = open / (float)_rayOpen.Length;
            if (_rayOpen[0]) o = Mathf.Max(o, 0.6f); // nothing straight above = mostly in the rain
            float aw = !_rayOpen[0] && _upHit < 4.5f && o > 0.2f ? 1f : 0f;
            float dt = Time.unscaledDeltaTime;
            OpenAmount = Mathf.Lerp(OpenAmount, o, 1f - Mathf.Exp(-1.8f * dt));
            AwningAmount = Mathf.Lerp(AwningAmount, aw, 1f - Mathf.Exp(-2.2f * dt));
        }

        void Scatters(Vector3 lp, Transform lt)
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < _scatterNext.Length; i++)
            {
                if (now < _scatterNext[i]) continue;
                var s = _p.scatters[i];
                _scatterNext[i] = now + Random.Range(Mathf.Max(0.2f, s.interval.x), Mathf.Max(s.interval.x + 0.1f, s.interval.y));
                float w = Weight(s.when);
                if (w < 0.15f || Random.value > w) continue;
                var bank = _d.Library.Bank(s.bank); var clip = bank?.Pick();
                if (clip == null) continue;
                float pitch = Random.Range(bank.pitch.x, bank.pitch.y);
                float vol = s.volume * bank.volume * Random.Range(0.75f, 1f);
                if (s.spatial < 0.5f)
                {
                    _d.PlayClip(clip, AudioBus.Ambience, lp, vol, pitch, 0f, pan: Random.Range(-0.7f, 0.7f), priority: 170);
                    continue;
                }
                float ang = Random.Range(0f, 360f), dist = Random.Range(s.distance.x, s.distance.y);
                var pos = lp + Quaternion.Euler(0, ang, 0) * Vector3.forward * dist;
                if (Physics.Raycast(pos + Vector3.up * 3f, Vector3.down, out var g, 12f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    pos.y = g.point.y;
                else pos.y = lp.y - 1.6f;
                pos.y += Random.Range(s.height.x, s.height.y);
                _d.PlayClip(clip, AudioBus.Ambience, pos, vol, pitch, s.spatial, Mathf.Max(1f, dist * 0.35f), s.maxDistance, priority: 170);
            }
        }

        // ------------------------------------------------------------------ emitters
        void ScanEmitters()
        {
            // indices into the old point lists are stale: fade every voice out, AssignEmitters re-places them
            foreach (var rs in _rules)
            {
                rs.points.Clear();
                foreach (var v in rs.voices) { if (v.target >= 0) v.pending = -2; else v.pending = -1; }
            }
            if (_rules.Count == 0) return;
            var lights = Object.FindObjectsByType<Light>(FindObjectsSortMode.None);
            Renderer[] renderers = null;
            foreach (var rs in _rules)
            {
                var r = rs.rule; int n = 0;
                if (r.match == EmitterMatch.NamedObject)
                {
                    if (string.IsNullOrEmpty(r.nameContains)) continue;
                    renderers ??= Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
                    var seen = new HashSet<Transform>();
                    foreach (var rd in renderers)
                    {
                        var t = FindNamed(rd.transform, r.nameContains);
                        if (t == null || !seen.Add(t)) continue;
                        if (n++ % Mathf.Max(1, r.everyNth) == 0) rs.points.Add(t.position + Vector3.up * 0.9f);
                    }
                    continue;
                }
                foreach (var l in lights)
                {
                    if (l.type == LightType.Directional) continue;
                    Color.RGBToHSV(l.color, out _, out float sat, out _);
                    bool ok = r.match switch
                    {
                        EmitterMatch.LightColor => Mathf.Abs(l.color.r - r.color.r) <= r.colorTolerance && Mathf.Abs(l.color.g - r.color.g) <= r.colorTolerance && Mathf.Abs(l.color.b - r.color.b) <= r.colorTolerance,
                        EmitterMatch.SaturatedLight => sat >= r.minSaturation,
                        EmitterMatch.WhiteLight => sat <= r.maxSaturation,
                        _ => false,
                    };
                    if (ok && n++ % Mathf.Max(1, r.everyNth) == 0) rs.points.Add(l.transform.position);
                }
            }
        }

        static Transform FindNamed(Transform t, string key)
        {
            for (int k = 0; k < 4 && t != null; k++, t = t.parent)
                if (t.name.IndexOf(key, System.StringComparison.OrdinalIgnoreCase) >= 0) return t;
            return null;
        }

        void AssignEmitters(Vector3 lp)
        {
            foreach (var rs in _rules)
            {
                var r = rs.rule; var pts = rs.points;
                if (pts.Count == 0 || rs.voices.Length == 0) continue;
                // nearest maxVoices candidates inside range
                float range2 = r.maxDistance * r.maxDistance * 1.1f;
                var best = new List<int>();
                for (int i = 0; i < pts.Count; i++)
                {
                    float d2 = (pts[i] - lp).sqrMagnitude;
                    if (d2 > range2) continue;
                    best.Add(i);
                }
                best.Sort((a, b) => (pts[a] - lp).sqrMagnitude.CompareTo((pts[b] - lp).sqrMagnitude));
                if (best.Count > rs.voices.Length) best.RemoveRange(rs.voices.Length, best.Count - rs.voices.Length);
                // keep voices already on a wanted point, move the others
                var free = new List<Emit>();
                foreach (var v in rs.voices)
                {
                    if (v.target >= 0 && best.Remove(v.target)) { v.pending = -1; continue; }   // stay (cancel any move)
                    if (v.pending >= 0 && best.Remove(v.pending)) continue;                    // already heading there
                    free.Add(v);
                }
                for (int k = 0; k < free.Count; k++) free[k].pending = k < best.Count ? best[k] : -2; // -2 = fade out
                // one-shot at the nearest point now and then
                if (!string.IsNullOrEmpty(r.oneShotBank) && Time.unscaledTime >= rs.nextOneShot)
                {
                    rs.nextOneShot = Time.unscaledTime + Random.Range(r.oneShotInterval.x, r.oneShotInterval.y);
                    var v0 = rs.voices[0];
                    if (v0.target >= 0 && v0.target < pts.Count && v0.pending == -1) AudioDirector.Play(r.oneShotBank, pts[v0.target], r.volume, r.minDistance, r.maxDistance);
                }
            }
        }

        void FadeEmitters(float dt, float gain)
        {
            foreach (var rs in _rules)
            {
                var r = rs.rule;
                foreach (var v in rs.voices)
                {
                    if (v.target >= rs.points.Count) { v.target = -1; v.pending = -1; v.vol = 0f; if (v.src != null) v.src.Stop(); }
                    bool moving = v.pending != -1 && v.pending != v.target;
                    bool dark = TrialAudioHooks.LightsOut && r.match == EmitterMatch.WhiteLight;
                    float want = moving || v.target < 0 || dark ? 0f : r.volume;
                    v.vol = Mathf.MoveTowards(v.vol, want, dt * 1.6f);
                    if (moving && v.vol <= 0.001f)
                    {
                        v.target = v.pending >= 0 ? v.pending : -1; v.pending = -1;
                        if (v.target >= 0)
                        {
                            if (v.src == null)
                            {
                                var clip = _d.Library.Bank(r.bank)?.Pick();
                                if (clip == null) { v.target = -1; continue; }
                                v.src = _d.MakeSource($"Emit_{r.name}", AudioBus.Ambience, false, _root);
                                v.src.clip = clip; v.src.loop = true; v.src.priority = 160;
                                AudioDirector.Configure3D(v.src, r.minDistance, r.maxDistance, 1f, 60f);
                            }
                            v.src.transform.position = rs.points[v.target];
                            v.src.pitch = Random.Range(0.97f, 1.03f);
                            if (!v.src.isPlaying) { v.src.time = Random.Range(0f, v.src.clip.length * 0.9f); v.src.Play(); }
                        }
                        else if (v.src != null) v.src.Stop();
                    }
                    if (v.src != null) v.src.volume = v.vol * gain;
                }
            }
        }

        // ------------------------------------------------------------------ walls (gutters)
        void Walls(float dt, Vector3 lp, Transform lt, float gain)
        {
            _wallTimer -= dt;
            bool probe = _wallTimer <= 0f;
            if (probe) _wallTimer = 0.3f;
            Vector3 ground = lp;
            if (probe && Physics.Raycast(lp, Vector3.down, out var g, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) ground = g.point;
            else ground.y -= 1.6f;
            var right = Vector3.ProjectOnPlane(lt.right, Vector3.up).normalized;
            var fwd = Vector3.ProjectOnPlane(lt.forward, Vector3.up).normalized;
            foreach (var w in _walls)
            {
                for (int side = 0; side < 2; side++)
                {
                    var s = w.src[side];
                    if (probe)
                    {
                        var dir = side == 0 ? -right : right;
                        var o = ground + Vector3.up * 0.35f;
                        if (Physics.Raycast(o, dir, out var h, w.layer.maxWallDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && Mathf.Abs(h.normal.y) < 0.5f)
                        {
                            var target = h.point + h.normal * 0.15f + fwd * 1.5f;
                            target.y = ground.y + 0.05f;
                            if (w.vol[side] <= 0.01f) { w.pos[side] = target; s.transform.position = target; }
                            else w.pos[side] = Vector3.Lerp(w.pos[side], target, 0.5f);
                            w.vol[side] = Mathf.MoveTowards(w.vol[side], w.layer.volume, 0.3f);
                        }
                        else w.vol[side] = Mathf.MoveTowards(w.vol[side], 0f, 0.15f);
                    }
                    s.transform.position = Vector3.Lerp(s.transform.position, w.pos[side], 1f - Mathf.Exp(-4f * dt));
                    s.volume = w.vol[side] * gain * (0.4f + 0.6f * OpenAmount);
                }
            }
        }
    }
}
