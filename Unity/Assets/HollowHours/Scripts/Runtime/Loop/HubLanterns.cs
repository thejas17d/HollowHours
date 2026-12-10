using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Loop
{
    /// <summary>
    /// Tonight's Lanterns in the hub alley (client-side, deterministic from the synced Lantern list):
    /// a large paper lantern per offer hung from the facades down the alley (alternating sides at 8/15/22/29 m from the
    /// entrance), lit in its House colour, with the House glyph painted on it, a warm point light, a window-glow on the
    /// facade and a thin beam rising into the night so it reads from anywhere in the district. They light one by one at
    /// dusk; at night each is a LanternPost — hold the interact button under it to choose it. The chosen one flares, the
    /// others dim. Lives in the hub scene (destroyed with it).
    /// </summary>
    public class HubLanterns : MonoBehaviour
    {
        static HubLanterns _i;

        static readonly float[] SlotDistance = { 8f, 15f, 22f, 29f };

        class Lantern
        {
            public GameObject root;
            public Transform body;
            public Renderer paper;
            public Light light;
            public Renderer beam, halo;
            public LanternPost post;
            public Color colour;
            public float lit;   // 0..1 (animated)
            public float phase; // sway offset
        }

        readonly List<Lantern> _lanterns = new List<Lantern>();
        string _signature = "";
        MaterialPropertyBlock _mpb;
        Vector3 _origin, _fwd = Vector3.forward, _right = Vector3.right;
        bool _anchored;

        /// <summary>Called every frame by Campaign (all peers).</summary>
        public static void Sync(Campaign c, bool show)
        {
            if (!show)
            {
                if (_i != null) _i.Show(false);
                return;
            }
            if (_i == null)
            {
                var go = new GameObject("HubLanterns");
                SceneManager.MoveGameObjectToScene(go, SceneManager.GetActiveScene());
                _i = go.AddComponent<HubLanterns>();
            }
            _i.Show(true);
            _i.Refresh(c);
        }

        void OnDestroy() { if (_i == this) _i = null; }

        void Show(bool on) { if (gameObject.activeSelf != on) gameObject.SetActive(on); }

        void Anchor()
        {
            _anchored = true;
            var spawns = GameObject.Find("PlayerSpawns");
            var sp = spawns != null ? spawns.transform.Find("SP_0") : null;
            if (sp == null) { _origin = Vector3.zero; return; }
            _origin = sp.position;
            _fwd = sp.forward; _fwd.y = 0f;
            if (_fwd.sqrMagnitude < 0.01f) _fwd = Vector3.forward;
            _fwd.Normalize();
            _right = Vector3.Cross(Vector3.up, _fwd);
        }

        void Refresh(Campaign c)
        {
            if (!_anchored) Anchor();
            var sig = new System.Text.StringBuilder();
            foreach (var o in c.Lanterns) sig.Append(o.TrialId.ToString()).Append('|');
            if (sig.ToString() != _signature)
            {
                _signature = sig.ToString();
                Rebuild(c);
            }
            Animate(c);
        }

        void Rebuild(Campaign c)
        {
            foreach (var l in _lanterns) if (l.root != null) Destroy(l.root);
            _lanterns.Clear();
            for (int i = 0; i < c.Lanterns.Count && i < SlotDistance.Length; i++)
            {
                var def = c.Lanterns[i].Def;
                var house = def != null ? def.House : House.Thread;
                _lanterns.Add(Build(i, def, HouseInfo.Colour(house), HouseInfo.Glyph(house)));
            }
            NetLog.Event("loop", $"hub: {_lanterns.Count} Lantern(s) hung in the alley");
        }

        Lantern Build(int index, TrialDefinition def, Color colour, string glyph)
        {
            float side = index % 2 == 0 ? 1f : -1f;
            float d = SlotDistance[index];
            var basePos = _origin + _fwd * d;
            // hang it from whichever facade is on that side (alley is ~4 m wide); fall back to 1.5 m off the centre line
            float offset = 1.5f;
            var dir = _right * side;
            if (Physics.Raycast(basePos + Vector3.up * 2.9f, dir, out var hit, 6f, ~0, QueryTriggerInteraction.Ignore))
                offset = Mathf.Clamp(hit.distance - 0.65f, 0.6f, 2.2f);
            var hang = basePos + dir * offset + Vector3.up * 2.9f;

            var l = new Lantern { colour = colour, phase = index * 1.7f };
            l.root = new GameObject($"Lantern_{index}_{(def != null ? def.Id : "?")}");
            l.root.transform.SetParent(transform, false);
            l.root.transform.position = hang;
            l.root.transform.rotation = Quaternion.LookRotation(-dir, Vector3.up); // painted face toward the alley

            // bracket + cord
            // (root local +Z faces the alley, so the wall is behind: local −Z)
            Prim(PrimitiveType.Cube, "Bracket", l.root.transform, new Vector3(0f, 0.55f, -0.45f), new Vector3(0.05f, 0.05f, 0.95f), LoopArt.Lacquer, Quaternion.identity);
            Prim(PrimitiveType.Cylinder, "Cord", l.root.transform, Vector3.up * 0.42f, new Vector3(0.015f, 0.12f, 0.015f), LoopArt.Lacquer, Quaternion.identity);

            // body (swinging pivot at the cord)
            var pivot = new GameObject("Pivot").transform;
            pivot.SetParent(l.root.transform, false);
            pivot.localPosition = Vector3.up * 0.3f;
            l.body = pivot;
            var paper = Prim(PrimitiveType.Sphere, "Paper", pivot, Vector3.down * 0.42f, new Vector3(0.62f, 0.78f, 0.62f), LoopArt.Paper, Quaternion.identity);
            l.paper = paper.GetComponent<Renderer>();
            Prim(PrimitiveType.Cylinder, "CapTop", pivot, Vector3.down * 0.06f, new Vector3(0.36f, 0.035f, 0.36f), LoopArt.Lacquer, Quaternion.identity);
            Prim(PrimitiveType.Cylinder, "CapBottom", pivot, Vector3.down * 0.79f, new Vector3(0.38f, 0.035f, 0.38f), LoopArt.Lacquer, Quaternion.identity);
            // painted House glyph, both faces
            if (HudKit.Sans != null)
            {
                for (int k = 0; k < 2; k++)
                {
                    var t = new GameObject("Glyph" + k).AddComponent<TextMeshPro>();
                    t.transform.SetParent(pivot, false);
                    t.transform.localPosition = Vector3.down * 0.42f + (k == 0 ? Vector3.forward : Vector3.back) * 0.315f;
                    t.transform.localRotation = Quaternion.Euler(0, k == 0 ? 180f : 0f, 0);
                    t.font = HudKit.Sans; t.text = glyph; t.fontSize = 3.2f;
                    t.alignment = TextAlignmentOptions.Center;
                    t.color = new Color(0.1f, 0.03f, 0.03f, 0.92f);
                    t.rectTransform.sizeDelta = new Vector2(0.6f, 0.6f);
                }
            }

            l.light = new GameObject("Light").AddComponent<Light>();
            l.light.transform.SetParent(pivot, false);
            l.light.transform.localPosition = Vector3.down * 0.42f + Vector3.forward * 0.4f;
            l.light.type = LightType.Point; l.light.range = 7.5f; l.light.color = Color.Lerp(colour, new Color(1f, 0.85f, 0.65f), 0.35f);
            l.light.shadows = LightShadows.None; l.light.intensity = 0f;

            var glow = LoopArt.Glow;
            if (glow != null)
            {
                // a halo around the lantern and a thin beam into the sky (seen over the rooftops)
                var halo = Prim(PrimitiveType.Sphere, "Halo", pivot, Vector3.down * 0.42f, new Vector3(1.6f, 1.8f, 1.6f), glow, Quaternion.identity);
                l.halo = halo.GetComponent<Renderer>();
                var beam = Prim(PrimitiveType.Cylinder, "Beam", l.root.transform, Vector3.up * 75.5f, new Vector3(0.35f, 75f, 0.35f), glow, Quaternion.identity);
                l.beam = beam.GetComponent<Renderer>();
            }

            // the choosing spot under it
            var post = new GameObject("Post");
            post.transform.SetParent(l.root.transform, false);
            post.transform.position = new Vector3(hang.x, _origin.y + 1.2f, hang.z) - dir * 0.35f;
            l.post = post.AddComponent<LanternPost>();
            l.post.index = index;
            Show(l, 0f, 0f);
            return l;
        }

        static GameObject Prim(PrimitiveType type, string name, Transform parent, Vector3 localPos, Vector3 scale, Material m, Quaternion rot)
        {
            var g = GameObject.CreatePrimitive(type);
            g.name = name;
            var col = g.GetComponent<Collider>(); if (col != null) Destroy(col);
            g.transform.SetParent(parent, false);
            g.transform.localPosition = localPos;
            g.transform.localRotation = rot;
            g.transform.localScale = scale;
            var r = g.GetComponent<Renderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return g;
        }

        void Animate(Campaign c)
        {
            var p = c.P;
            int n = _lanterns.Count;
            double now = c.Now;
            for (int i = 0; i < n; i++)
            {
                var l = _lanterns[i];
                float target;
                if (p == LoopPhase.Dusk)
                {
                    // staggered: each lights a little later than the previous
                    double at = c.PhaseStart.Value + (i + 1) * c.Config.duskSeconds / (n + 1.5);
                    target = now >= at ? 1f : 0f;
                }
                else if (p == LoopPhase.Chosen) target = i == c.Chosen.Value ? 1.6f : 0.25f;
                else target = 1f;
                float before = l.lit;
                l.lit = Mathf.MoveTowards(l.lit, target, Time.deltaTime * (target > l.lit ? 1.3f : 0.8f));
                if (before < 0.05f && l.lit >= 0.05f && target >= 1f) LoopAudio.LanternLit(l.root.transform.position);
                float flicker = 0.93f + 0.07f * Mathf.PerlinNoise(Time.time * 3.1f, l.phase);
                Show(l, l.lit, flicker);
                // gentle swing in the night air
                l.body.localRotation = Quaternion.Euler(Mathf.Sin(Time.time * 0.9f + l.phase) * 3.5f, 0f, Mathf.Sin(Time.time * 0.7f + l.phase * 0.6f) * 4.5f);
                l.post.enabled = p == LoopPhase.Night;
            }
        }

        void Show(Lantern l, float lit, float flicker)
        {
            _mpb ??= new MaterialPropertyBlock();
            float k = Mathf.Clamp(lit, 0f, 2f);
            var paperCol = Color.Lerp(new Color(0.16f, 0.14f, 0.13f), Color.Lerp(l.colour, Color.white, 0.25f), Mathf.Clamp01(k));
            _mpb.Clear();
            _mpb.SetColor("_BaseColor", paperCol);
            _mpb.SetColor("_EmissionColor", l.colour * (2.2f * k * flicker));
            l.paper.SetPropertyBlock(_mpb);
            l.light.intensity = 3.2f * k * flicker;
            l.light.enabled = k > 0.01f;
            if (l.halo != null)
            {
                _mpb.Clear(); _mpb.SetColor("_Color", l.colour * (0.55f * k * flicker));
                l.halo.SetPropertyBlock(_mpb); l.halo.enabled = k > 0.01f;
            }
            if (l.beam != null)
            {
                _mpb.Clear(); _mpb.SetColor("_Color", l.colour * (0.9f * k));
                l.beam.SetPropertyBlock(_mpb); l.beam.enabled = k > 0.01f;
            }
        }

        /// <summary>World position of Lantern i (for the HUD's "look" hints).</summary>
        public static bool TryGetPosition(int i, out Vector3 pos)
        {
            pos = default;
            if (_i == null || i < 0 || i >= _i._lanterns.Count) return false;
            pos = _i._lanterns[i].root.transform.position;
            return true;
        }
    }

    /// <summary>Stand under a lit Lantern at night and hold to choose it (same vote as the cards).</summary>
    public class LanternPost : MonoBehaviour, IInteractable
    {
        public int index;

        Campaign C => Campaign.Instance;
        TrialDefinition Def => C != null && index < C.Lanterns.Count ? C.Lanterns[index].Def : null;

        public string Prompt => Def != null ? $"Choose this Lantern: {Def.TitleEN}" : "Choose this Lantern";
        public string PromptJP => Def != null ? $"灯りを選ぶ：{Def.TitleJP}" : "灯りを選ぶ";
        public Transform InteractPoint => transform;
        public float HoldSeconds => 1f;
        public InteractAnim Anim => InteractAnim.PressButton;

        public bool CanInteract(GameObject who)
        {
            var c = C;
            if (!enabled || c == null || c.P != LoopPhase.Night || index >= c.Lanterns.Count) return false;
            var nm = NetworkManager.Singleton;
            if (nm == null) return false;
            if (c.VoteOf(nm.LocalClientId) == (sbyte)index) return false;
            foreach (var m in c.EligibleVoters()) if (m.ClientId == nm.LocalClientId) return true;
            return false;
        }

        public void Interact(GameObject who)
        {
            var c = C;
            if (c == null) return;
            c.Vote((sbyte)index);
            var d = Def;
            if (d != null) GameHUD.Instance?.Toast($"「{d.TitleJP}」を選んだ", $"You chose {d.TitleEN}.");
        }

        public void OnHold(GameObject who, bool holding) { }
    }
}
