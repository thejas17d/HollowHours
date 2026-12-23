// Hollow Hours — teammate markers (GameHUD child). Downed teammates always get a marker: their bleed-out ring,
// name and distance, held at the screen edge with an arrow when they are off-screen or behind you — so a group
// can find who needs help in a dark car park. Standing teammates get a small quiet name tag when near and in view.
using System.Collections.Generic;
using HollowHours.Game;
using HollowHours.Net;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.UI
{
    public class TeammateMarkers : MonoBehaviour
    {
        class Marker
        {
            public RectTransform root, arrow;
            public CanvasGroup group;
            public Image ring, dot;
            public HText name, info;
        }

        readonly Dictionary<PlayerVitals, Marker> _m = new Dictionary<PlayerVitals, Marker>();
        readonly List<PlayerVitals> _gone = new List<PlayerVitals>();
        RectTransform _rt;

        void Awake() { _rt = (RectTransform)transform; }

        void OnDisable()
        {
            foreach (var kv in _m) if (kv.Value.root != null) kv.Value.root.gameObject.SetActive(false);
        }

        Marker Make(PlayerVitals v)
        {
            var m = new Marker();
            m.root = HudKit.Rect(_rt, "Mate", Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(80, 80));
            m.group = m.root.gameObject.AddComponent<CanvasGroup>(); m.group.blocksRaycasts = false;
            m.ring = HudKit.Ring(m.root, "Ring", Vector2.zero, 64, HudKit.Accent, 0.25f);
            m.dot = HudKit.Image(m.root, "Dot", HudKit.Ink, HudKit.DiscSprite);
            m.dot.rectTransform.sizeDelta = new Vector2(16, 16);
            m.arrow = HudKit.Rect(m.root, "Arrow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(40, 40));
            var a = m.arrow.gameObject.AddComponent<Image>(); a.sprite = HudKit.ChevronSprite; a.color = HudKit.Accent; a.raycastTarget = false;
            m.name = HudKit.Text(m.root, "Name", 26, TextAnchor.LowerCenter, HudKit.Face.Sans, HudKit.Ink).Shadow();
            m.name.rect.anchorMin = m.name.rect.anchorMax = new Vector2(0.5f, 1f); m.name.rect.pivot = new Vector2(0.5f, 0f);
            m.name.rect.anchoredPosition = new Vector2(0, 6); m.name.rect.sizeDelta = new Vector2(420, 36);
            m.info = HudKit.Text(m.root, "Info", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim).Shadow();
            m.info.rect.anchorMin = m.info.rect.anchorMax = new Vector2(0.5f, 0f); m.info.rect.pivot = new Vector2(0.5f, 1f);
            m.info.rect.anchoredPosition = new Vector2(0, -4); m.info.rect.sizeDelta = new Vector2(420, 32);
            return m;
        }

        void LateUpdate()
        {
            var cam = RigLink.MainCamera;
            var me = PlayerVitals.Local;
            _gone.Clear();
            foreach (var kv in _m) if (kv.Key == null || !kv.Key.IsSpawned) _gone.Add(kv.Key);
            foreach (var g in _gone) { if (_m[g].root != null) Destroy(_m[g].root.gameObject); _m.Remove(g); }
            if (cam == null) return;

            var canvas = _rt.rect.size;
            float sx = canvas.x / Mathf.Max(1, cam.pixelWidth), sy = canvas.y / Mathf.Max(1, cam.pixelHeight);
            Vector3 eye = cam.transform.position;
            var safeMin = new Vector2(110, 120); var safeMax = canvas - new Vector2(110, 150);
            float now = Time.unscaledTime;

            foreach (var v in PlayerVitals.All)
            {
                if (v == null || !v.IsSpawned || v == me) continue;
                if (!_m.TryGetValue(v, out var m)) _m[v] = m = Make(v);
                var st = v.State;
                bool downed = st == VitalState.Downed;
                bool alive = st == VitalState.Alive;
                var sync = PlayerNetSync.Of(v.gameObject);
                Vector3 world = v.transform.position + Vector3.up * (downed ? 0.7f : 2.05f);
                float dist = Vector3.Distance(eye, v.transform.position);
                Vector3 sp = cam.WorldToScreenPoint(world);
                bool behind = sp.z < 0f;
                Vector2 p = new Vector2(sp.x * sx, sp.y * sy);
                if (behind) p = canvas - p; // mirrored when behind the camera
                bool onScreen = !behind && p.x > safeMin.x && p.x < safeMax.x && p.y > safeMin.y && p.y < safeMax.y;

                float want;
                if (downed) want = 1f;
                else if (alive && onScreen && dist < 16f) want = Mathf.Clamp01((16f - dist) / 6f) * 0.7f;
                else want = 0f;
                m.group.alpha = HudKit.Damp(m.group.alpha, want, 8f);
                bool show = m.group.alpha > 0.01f;
                if (m.root.gameObject.activeSelf != show) m.root.gameObject.SetActive(show);
                if (!show) continue;

                Vector2 clamped = new Vector2(Mathf.Clamp(p.x, safeMin.x, safeMax.x), Mathf.Clamp(p.y, safeMin.y, safeMax.y));
                if (behind && downed)
                {
                    // keep it on the bottom edge when behind (reads as "turn around")
                    clamped.y = safeMin.y;
                }
                m.root.anchoredPosition = downed ? clamped : p;

                string nm = sync != null ? sync.DisplayName : "";
                var col = sync != null ? GameHUD.PlayerColour(sync.Slot.Value) : HudKit.Ink;
                m.name.text = nm; m.name.color = downed ? HudKit.Ink : col;
                m.ring.transform.parent.gameObject.SetActive(downed);
                m.dot.color = downed ? HudKit.Accent : col;
                m.dot.rectTransform.sizeDelta = downed ? new Vector2(18, 18) : new Vector2(10, 10);
                if (downed)
                {
                    float left = v.BleedRemaining;
                    m.ring.fillAmount = Mathf.Clamp01(left / Mathf.Max(1f, v.bleedOutSeconds));
                    m.ring.color = v.BeingRevived ? HudKit.Ink : HudKit.Accent;
                    float pulse = v.BeingRevived ? 1f : 0.75f + 0.25f * Mathf.Sin(now * 6f);
                    m.dot.transform.localScale = Vector3.one * pulse;
                    m.info.text = v.BeingRevived ? "助け起こされている  <size=18>BEING REVIVED</size>"
                                                 : $"倒れた  {Mathf.CeilToInt(left)}秒  ·  {Mathf.RoundToInt(dist)} m";
                    m.info.color = v.BeingRevived ? HudKit.InkDim : HudKit.Accent;
                }
                else { m.info.text = ""; m.dot.transform.localScale = Vector3.one; }

                bool edge = downed && (!onScreen || behind);
                m.arrow.gameObject.SetActive(edge);
                if (edge)
                {
                    Vector2 dir = (p - canvas * 0.5f); if (behind) dir.y = -Mathf.Abs(dir.y) - 1f;
                    float ang = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f;
                    m.arrow.localRotation = Quaternion.Euler(0, 0, ang);
                    m.arrow.anchoredPosition = (Vector2)(Quaternion.Euler(0, 0, ang) * new Vector2(0, 56));
                }
            }
        }
    }
}
