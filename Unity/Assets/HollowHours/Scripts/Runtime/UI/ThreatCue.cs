// Hollow Hours — the hunter danger cue (GameHUD child). Quiet on purpose: the screen edges darken toward a deep red
// and breathe with a slow heartbeat as an active hunter gets close; the side it is on is a little darker; the beat
// quickens when it is alerted, and the phone gives a faint pulse per beat when it is hunting you.
// No icons, no text, no meter — the audio owner's music and the hunter's torch carry the rest.
using HollowHours.AI;
using HollowHours.Game;
using HollowHours.Net;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.UI
{
    public class ThreatCue : MonoBehaviour
    {
        [Tooltip("Distance (m) at which the cue starts.")] public float range = 15f;
        [Tooltip("Distance (m) at which it is at full strength.")] public float near = 4f;
        Image _edge, _left, _right;
        float _level, _side, _phase;
        bool _beatHigh;

        void Awake()
        {
            var rt = (RectTransform)transform;
            // the edge darkens (dread); the side wash is a readable blood-red so the DIRECTION reads on a phone at arm's length
            _edge = HudKit.Image(rt, "Edge", new Color(0.2f, 0f, 0.03f, 0f), HudKit.VignetteSprite);
            HudKit.Stretch(_edge.rectTransform, Vector2.zero, Vector2.one, new Vector2(-120, -120), new Vector2(120, 120));
            _left = HudKit.Image(rt, "Left", new Color(0.45f, 0.02f, 0.05f, 0f), HudKit.HGradientSprite);
            HudKit.Stretch(_left.rectTransform, Vector2.zero, new Vector2(0.28f, 1), Vector2.zero, Vector2.zero);
            _right = HudKit.Image(rt, "Right", new Color(0.45f, 0.02f, 0.05f, 0f), HudKit.HGradientSprite);
            HudKit.Stretch(_right.rectTransform, new Vector2(0.72f, 0), Vector2.one, Vector2.zero, Vector2.zero);
            _right.rectTransform.localScale = new Vector3(-1, 1, 1);
        }

        void OnDisable() { _level = 0; Apply(0, 0, 0); }

        /// <summary>0..1 danger right now (other UI may read it, e.g. to quiet itself).</summary>
        public static float Level { get; private set; }
        /// <summary>Screenshots / layout review only: force a threat level (0..1) and side (−1 left … 1 right); −1 = off.</summary>
        public static float PreviewLevel = -1f, PreviewSide;

        void LateUpdate()
        {
            float target = 0f, side = 0f;
            var me = PlayerVitals.Local;
            var cam = RigLink.MainCamera;
            bool canFeel = me != null && me.IsSpawned && me.IsAliveOrDowned && cam != null;
            if (canFeel && HunterAI.All.Count > 0)
            {
                Vector3 p = me.transform.position;
                foreach (var h in HunterAI.All)
                {
                    if (h == null || !h.IsSpawned || !h.Active) continue;
                    Vector3 d = h.transform.position - p;
                    float dist = d.magnitude;
                    float k = Mathf.Clamp01((range - dist) / Mathf.Max(0.1f, range - near));
                    if (k <= 0f) continue;
                    bool hunting = h.State == HunterState.Chase || h.State == HunterState.LockOn || h.State == HunterState.Strike;
                    bool onMe = h.Target == me;
                    float w = k * (hunting && onMe ? 1f : h.IsAlert ? 0.8f : h.IsSearching ? 0.6f : 0.42f);
                    if (hunting && onMe) w = Mathf.Max(w, 0.65f);
                    if (w > target)
                    {
                        target = w;
                        var local = cam.transform.InverseTransformDirection(d);
                        side = Mathf.Clamp(local.x / Mathf.Max(1f, dist), -1f, 1f) * (local.z < 0 ? 1.4f : 1f);
                    }
                }
            }
            if (PreviewLevel >= 0f) { target = PreviewLevel; side = PreviewSide; }
            _level = HudKit.Damp(_level, target, target > _level ? 3.5f : 1.2f);
            _side = HudKit.Damp(_side, side, 4f);
            Level = _level;

            // heartbeat: 60 → 120 bpm with the level; two soft beats per cycle (lub-dub)
            float bpm = Mathf.Lerp(62f, 122f, _level);
            _phase += Time.unscaledDeltaTime * bpm / 60f;
            float ph = Mathf.Repeat(_phase, 1f);
            float beat = Mathf.Exp(-Mathf.Pow((ph - 0.08f) * 14f, 2f)) + 0.6f * Mathf.Exp(-Mathf.Pow((ph - 0.3f) * 14f, 2f));
            bool high = ph < 0.12f;
            if (high && !_beatHigh && _level > 0.55f && me != null && me.IsAliveOrDowned) Haptics.Beat(_level);
            _beatHigh = high;

            Apply(_level, beat, _side);
        }

        void Apply(float level, float beat, float side)
        {
            if (_edge == null) return;
            float a = level * (0.42f + 0.22f * beat);
            SetA(_edge, a);
            SetA(_left, level * (0.45f + 0.15f * beat) * Mathf.Clamp01(-side * 1.4f));
            SetA(_right, level * (0.45f + 0.15f * beat) * Mathf.Clamp01(side * 1.4f));
        }

        static void SetA(Image i, float a) { var c = i.color; c.a = Mathf.Clamp01(a); i.color = c; i.enabled = a > 0.003f; }
    }
}
