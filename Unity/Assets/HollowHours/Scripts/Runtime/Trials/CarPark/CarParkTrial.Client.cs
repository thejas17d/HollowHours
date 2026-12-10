using System;
using System.Collections.Generic;
using HollowHours.AI;
using HollowHours.Game;
using HollowHours.Net;
using UnityEngine;
using UnityEngine.Rendering;

namespace HollowHours.Trials
{
    /// <summary>Client presentation of the Car Park trial (runs on every peer, host included).</summary>
    public partial class CarParkTrial
    {
        /// <summary>All peers: a car alarm started/stopped (car root, on). Audio/art can hook it.</summary>
        public static event Action<Transform, bool> AlarmChanged;
        /// <summary>All peers: the lights-out variant toggled.</summary>
        public static event Action<bool> LightsOutChanged;

        class FuseView { public GameObject Go; public Light Glow; public CarParkInteractable It; public FuseState Seen = (FuseState)255; public ulong SeenCarrier = ulong.MaxValue; }
        class ItemView { public GameObject Go; public CarParkInteractable It; }
        class AlarmView { public Light Light; public AudioSource Audio; public float Phase; }

        readonly List<FuseView> _fuseViews = new List<FuseView>();
        readonly List<ItemView> _itemViews = new List<ItemView>();
        readonly Dictionary<int, AlarmView> _alarmViews = new Dictionary<int, AlarmView>();
        readonly HashSet<int> _alarmOnSeen = new HashSet<int>();
        readonly List<int> _tmpInts = new List<int>();
        readonly List<(Light l, float i)> _dimmable = new List<(Light, float)>();
        Vector3 _shutterBase; float _shutterLift = 2.8f; bool _shutterInit;
        AudioSource _shutterAudio;
        bool _lightsOutShown; float _ambientBase = 1f;
        P _seenPhase = (P)255;
        bool _localSetup, _botAdded, _throwHintShown;
        Transform[] _slots;

        void ClientEnter()
        {
            NoiseRelay.Current = this;
            var hud = GameHUD.Instance;
            if (hud != null && Elapsed < 3f)
            {
                hud.SetBlack(1f);
                hud.FadeTo(0f, 4f, 1.5f);
                hud.Hint("cp_crouch", "しゃがめば足音は消える。走れば響く。", "Crouching is silent. Sprinting carries.");
                hud.Hint("cp_alarm", "車の窓を叩くと警報が鳴る — 狩人を誘い出せる", "Smash a car window to set off its alarm — it draws the hunter.");
                hud.Hint("cp_throw", "空き缶を拾ってアクションで投げると、音で気をそらせる", "Pick up a can and press Action to throw it as a distraction.");
            }
            foreach (var l in FindObjectsByType<Light>(FindObjectsInactive.Exclude))
            {
                if (l.gameObject.scene != gameObject.scene || l.GetComponentInParent<HunterAI>() != null || l.type == LightType.Directional) continue;
                _dimmable.Add((l, l.intensity));
            }
            _ambientBase = RenderSettings.ambientIntensity;
            AttachPanel();
            AttachCars();
        }

        void ClientCleanup()
        {
            foreach (var v in _fuseViews) if (v.Go != null) Destroy(v.Go);
            foreach (var v in _itemViews) if (v.Go != null) Destroy(v.Go);
            _fuseViews.Clear(); _itemViews.Clear();
            if (_lightsOutShown) SetLightsOut(false);
        }

        void AttachPanel()
        {
            var panel = Markers.Panel;
            if (panel == null) return;
            var it = panel.GetComponent<CarParkInteractable>() ?? panel.gameObject.AddComponent<CarParkInteractable>();
            it.trial = this; it.kind = Kind.Panel; it.index = 0;
            if (panel.GetComponent<Collider>() == null)
            {
                var box = panel.gameObject.AddComponent<BoxCollider>();
                box.isTrigger = true; box.size = new Vector3(0.8f, 0.8f, 0.5f);
            }
            _slots = new Transform[Mathf.Max(4, C.fuseCount)];
            for (int i = 0; i < _slots.Length; i++)
            {
                var s = panel.Find("Slot_" + i);
                if (s == null)
                {
                    s = new GameObject("Slot_" + i).transform;
                    s.SetParent(panel, false);
                    s.localPosition = new Vector3(-0.18f + 0.12f * i, 0.05f, 0.07f);
                    s.localRotation = Quaternion.identity;
                }
                _slots[i] = s;
            }
        }

        void AttachCars()
        {
            foreach (var car in Markers.Cars)
            {
                if (car.Alarm == null) continue;
                var it = car.Alarm.GetComponent<CarParkInteractable>() ?? car.Alarm.gameObject.AddComponent<CarParkInteractable>();
                it.trial = this; it.kind = Kind.Car; it.index = car.Index;
            }
        }

        // ================================================================== per frame
        void ClientTick(float dt)
        {
            EnsureLocal();
            var ph = PhaseP;
            if (ph != _seenPhase)
            {
                var prev = _seenPhase; _seenPhase = ph;
                if (ph == P.Opening) StartShutterAudio();
                if (ph >= P.Exit && _shutterAudio != null) _shutterAudio.Stop();
            }
            SyncFuseViews();
            SyncItemViews();
            SyncAlarms(dt);
            UpdateShutter();
            bool lo = LightsOut;
            if (lo != _lightsOutShown) SetLightsOut(lo);
        }

        void LateUpdate()
        {
            if (!IsSpawned) return;
            PlaceFuses();
            PlaceItems();
        }

        void EnsureLocal()
        {
            var me = PlayerNetSync.Local;
            if (me == null) return;
            if (!_localSetup)
            {
                _localSetup = true;
                if (me.GetComponent<HollowHours.Player.PlayerMotor>() != null && me.GetComponent<NoiseReporter>() == null) me.gameObject.AddComponent<NoiseReporter>();
                if (me.GetComponent<CarParkLocal>() == null) me.gameObject.AddComponent<CarParkLocal>().trial = this;
            }
            if (!_botAdded && CarParkArgs.Scenario != null)
            {
                _botAdded = true;
                if (me.GetComponent<CarParkBot>() == null) me.gameObject.AddComponent<CarParkBot>();
            }
            if (!_throwHintShown && HeldItem(me.OwnerClientId) >= 0)
            {
                _throwHintShown = true;
                GameHUD.Instance?.Toast("アクションで投げる", "Action: throw it.");
            }
        }

        // ------------------------------------------------------------------ materials
        Material _rtFuse, _rtGlow, _rtCan, _rtBottle;
        static Shader LitShader => Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        static Shader UnlitShader => Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");

        Material M(ref Material rt, Material assigned, Color c, bool glow)
        {
            if (assigned != null) return assigned;
            if (rt != null) return rt;
            rt = new Material(glow ? UnlitShader : LitShader);
            rt.SetColor("_BaseColor", c);
            rt.color = c;
            return rt;
        }

        GameObject Prim(PrimitiveType t, string name, Transform parent, Vector3 lp, Vector3 ls, Material m)
        {
            var g = GameObject.CreatePrimitive(t);
            g.name = name;
            Destroy(g.GetComponent<Collider>());
            g.transform.SetParent(parent, false);
            g.transform.localPosition = lp; g.transform.localScale = ls;
            var r = g.GetComponent<Renderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = ShadowCastingMode.Off;
            return g;
        }

        // ------------------------------------------------------------------ fuses
        void SyncFuseViews()
        {
            while (_fuseViews.Count < _fuses.Count)
            {
                int i = _fuseViews.Count;
                var root = new GameObject("Fuse_" + i);
                root.transform.SetParent(transform.parent, false);
                var body = Prim(PrimitiveType.Cylinder, "Body", root.transform, Vector3.zero, new Vector3(0.07f, 0.11f, 0.07f), M(ref _rtFuse, fuseMaterial, new Color(0.75f, 0.74f, 0.7f), false));
                body.transform.localRotation = Quaternion.Euler(0, 0, 90);
                Prim(PrimitiveType.Cylinder, "Band", body.transform, Vector3.zero, new Vector3(1.08f, 0.3f, 1.08f), M(ref _rtGlow, glowMaterial, new Color(1f, 0.62f, 0.15f), true));
                var glow = new GameObject("Glint").AddComponent<Light>();
                glow.transform.SetParent(root.transform, false);
                glow.transform.localPosition = new Vector3(0, 0.15f, 0);
                glow.type = LightType.Point; glow.range = 1.3f; glow.intensity = 0.7f; glow.color = new Color(1f, 0.66f, 0.25f); glow.shadows = LightShadows.None;
                var it = root.AddComponent<CarParkInteractable>();
                it.trial = this; it.kind = Kind.Fuse; it.index = i;
                var box = root.AddComponent<BoxCollider>(); box.isTrigger = true; box.size = new Vector3(0.5f, 0.4f, 0.5f);
                _fuseViews.Add(new FuseView { Go = root, Glow = glow, It = it });
            }
            for (int i = 0; i < _fuseViews.Count && i < _fuses.Count; i++)
            {
                var f = _fuses[i]; var v = _fuseViews[i];
                if (f.State != v.Seen || f.Carrier != v.SeenCarrier)
                {
                    v.Seen = f.State; v.SeenCarrier = f.Carrier;
                    v.Glow.enabled = f.State == FuseState.Placed || f.State == FuseState.Dropped;
                    var col = v.Go.GetComponent<Collider>(); if (col != null) col.enabled = v.Glow.enabled;
                    if (f.State == FuseState.Carried)
                    {
                        var who = PlayerNetSync.ForClient(f.Carrier);
                        NetLog.Event("carpark", $"view: fuse {i} carried by client{f.Carrier} — {(who != null ? "attached to " + who.name + (BoneOf(who, HumanBodyBones.Chest) != null ? " (bone)" : " (offset)") : "carrier not found")}");
                    }
                }
            }
        }

        static Transform BoneOf(PlayerNetSync p, HumanBodyBones b)
        {
            var vis = p != null ? p.Link.Visuals : null;
            var an = vis != null ? vis.Animator : null;
            return an != null && an.isHuman ? an.GetBoneTransform(b) : null;
        }

        void PlaceFuses()
        {
            for (int i = 0; i < _fuseViews.Count && i < _fuses.Count; i++)
            {
                var f = _fuses[i]; var t = _fuseViews[i].Go.transform;
                switch (f.State)
                {
                    case FuseState.Placed:
                        var spot = Markers.Fuses[f.Spot];
                        t.SetPositionAndRotation(spot.position + Vector3.up * 0.04f, spot.rotation);
                        break;
                    case FuseState.Dropped:
                        t.SetPositionAndRotation(f.Pos, Quaternion.Euler(0, f.Spot * 47f, 0));
                        break;
                    case FuseState.Inserted:
                        var s = _slots != null && f.Slot < _slots.Length ? _slots[f.Slot] : Markers.Panel;
                        if (s != null) t.SetPositionAndRotation(s.position, s.rotation * Quaternion.Euler(0, 0, 90));
                        break;
                    case FuseState.Carried:
                        var p = PlayerNetSync.ForClient(f.Carrier);
                        if (p == null) break;
                        // first carried fuse on the back, the second in the left hand
                        int order = 0;
                        for (int k = 0; k < i; k++) if (_fuses[k].State == FuseState.Carried && _fuses[k].Carrier == f.Carrier) order++;
                        var pt = p.transform;
                        if (order == 0)
                        {
                            var chest = BoneOf(p, HumanBodyBones.Chest) ?? BoneOf(p, HumanBodyBones.Spine);
                            var basePos = chest != null ? chest.position : pt.position + Vector3.up * 1.25f;
                            t.SetPositionAndRotation(basePos - pt.forward * 0.2f, pt.rotation * Quaternion.Euler(0, 90, 0));
                        }
                        else
                        {
                            var hand = BoneOf(p, HumanBodyBones.LeftHand);
                            var hp = hand != null ? hand.position : pt.position + Vector3.up * 0.85f - pt.right * 0.32f + pt.forward * 0.1f;
                            t.SetPositionAndRotation(hp, hand != null ? hand.rotation : pt.rotation);
                        }
                        break;
                }
            }
        }

        // ------------------------------------------------------------------ throwables
        void SyncItemViews()
        {
            while (_itemViews.Count < _items.Count)
            {
                int i = _itemViews.Count;
                var it0 = _items[i];
                var root = new GameObject((it0.Kind == 1 ? "Bottle_" : "Can_") + i);
                root.transform.SetParent(transform.parent, false);
                if (it0.Kind == 1)
                {
                    var m = M(ref _rtBottle, bottleMaterial, new Color(0.16f, 0.34f, 0.2f), false);
                    Prim(PrimitiveType.Cylinder, "Body", root.transform, new Vector3(0, 0.11f, 0), new Vector3(0.075f, 0.11f, 0.075f), m);
                    Prim(PrimitiveType.Cylinder, "Neck", root.transform, new Vector3(0, 0.26f, 0), new Vector3(0.03f, 0.05f, 0.03f), m);
                }
                else Prim(PrimitiveType.Cylinder, "Body", root.transform, new Vector3(0, 0.06f, 0), new Vector3(0.066f, 0.06f, 0.066f), M(ref _rtCan, canMaterial, new Color(0.62f, 0.63f, 0.66f), false));
                var it = root.AddComponent<CarParkInteractable>();
                it.trial = this; it.kind = Kind.Item; it.index = i;
                var box = root.AddComponent<BoxCollider>(); box.isTrigger = true; box.size = new Vector3(0.4f, 0.4f, 0.4f); box.center = new Vector3(0, 0.15f, 0);
                _itemViews.Add(new ItemView { Go = root, It = it });
            }
        }

        void PlaceItems()
        {
            double now = ServerNow;
            for (int i = 0; i < _itemViews.Count && i < _items.Count; i++)
            {
                var it = _items[i]; var t = _itemViews[i].Go.transform;
                var col = _itemViews[i].Go.GetComponent<Collider>();
                if (col != null) col.enabled = it.State == ItemState.Rest;
                switch (it.State)
                {
                    case ItemState.Rest: t.SetPositionAndRotation(it.Pos, Quaternion.Euler(0, i * 61f, 0)); break;
                    case ItemState.Held:
                        var p = PlayerNetSync.ForClient(it.Holder);
                        if (p == null) break;
                        var hand = BoneOf(p, HumanBodyBones.RightHand);
                        var pt = p.transform;
                        t.SetPositionAndRotation(hand != null ? hand.position - Vector3.up * 0.05f : pt.position + Vector3.up * 0.9f + pt.right * 0.3f + pt.forward * 0.15f, pt.rotation);
                        break;
                    case ItemState.Flying:
                        float ft = Mathf.Clamp((float)(now - it.T0), 0f, it.Flight);
                        var pos = ft >= it.Flight ? it.End : it.Pos + it.Vel * ft + 0.5f * Physics.gravity * ft * ft;
                        t.SetPositionAndRotation(pos, Quaternion.Euler(ft * 720f, i * 61f, ft * 400f));
                        break;
                }
            }
        }

        // ------------------------------------------------------------------ car alarms
        void SyncAlarms(float dt)
        {
            _tmpInts.Clear();
            for (int i = 0; i < _alarms.Count; i++) _tmpInts.Add(_alarms[i].Car);
            foreach (int car in _tmpInts)
            {
                if (_alarmOnSeen.Add(car)) SetAlarmFx(car, true);
                if (_alarmViews.TryGetValue(car, out var v) && v.Light != null)
                {
                    v.Phase += dt;
                    bool on = Mathf.Repeat(v.Phase, 0.5f) < 0.25f;
                    v.Light.intensity = on ? 3.2f : 0.15f;
                }
            }
            if (_alarmOnSeen.Count != _tmpInts.Count)
            {
                var off = new List<int>();
                foreach (int c in _alarmOnSeen) if (!_tmpInts.Contains(c)) off.Add(c);
                foreach (int c in off) { _alarmOnSeen.Remove(c); SetAlarmFx(c, false); }
            }
        }

        void SetAlarmFx(int carIdx, bool on)
        {
            if (carIdx < 0 || carIdx >= Markers.Cars.Count) return;
            var car = Markers.Cars[carIdx];
            if (car.Alarm == null) return;
            if (!_alarmViews.TryGetValue(carIdx, out var v))
            {
                v = new AlarmView();
                var l = new GameObject("AlarmLight").AddComponent<Light>();
                l.transform.SetParent(car.Alarm, false);
                l.transform.localPosition = new Vector3(0, 0.3f, 0);
                l.type = LightType.Point; l.range = 7f; l.color = new Color(1f, 0.55f, 0.1f); l.shadows = LightShadows.None; l.intensity = 0f;
                v.Light = l;
                if (!Application.isBatchMode)
                {
                    v.Audio = car.Alarm.gameObject.AddComponent<AudioSource>();
                    ProceduralSfx.Setup3D(v.Audio, 55f);
                    v.Audio.clip = ProceduralSfx.Get("alarm"); v.Audio.loop = true; v.Audio.volume = 0.8f;
                }
                _alarmViews[carIdx] = v;
            }
            v.Light.enabled = on; v.Phase = 0f;
            if (v.Audio != null) { if (on) v.Audio.Play(); else v.Audio.Stop(); }
            car.Root.BroadcastMessage("SetAlarm", on, SendMessageOptions.DontRequireReceiver); // art's CarAlarmLamps (hazard lamps)
            AlarmChanged?.Invoke(car.Root, on);
        }

        // ------------------------------------------------------------------ shutter
        void UpdateShutter()
        {
            var sh = Markers.Shutter;
            if (sh == null) return;
            if (!_shutterInit)
            {
                _shutterInit = true;
                _shutterBase = sh.localPosition;
                var rs = sh.GetComponentsInChildren<Renderer>();
                if (rs.Length > 0)
                {
                    var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
                    _shutterLift = Mathf.Clamp(b.size.y + 0.1f, 2.2f, 4f);
                }
            }
            float frac = _shutterAt.Value > 0 ? Mathf.Clamp01((float)(ServerNow - _shutterAt.Value) / C.shutterOpenSeconds) : 0f;
            frac = frac * frac * (3f - 2f * frac);
            sh.localPosition = _shutterBase + sh.localRotation * Vector3.up * (_shutterLift * frac);
        }

        void StartShutterAudio()
        {
            if (Application.isBatchMode || Markers.Shutter == null) return;
            if (_shutterAudio == null)
            {
                _shutterAudio = Markers.Shutter.gameObject.AddComponent<AudioSource>();
                ProceduralSfx.Setup3D(_shutterAudio, 70f);
                _shutterAudio.clip = ProceduralSfx.Get("shutter"); _shutterAudio.loop = true;
            }
            _shutterAudio.Play();
        }

        // ------------------------------------------------------------------ lights out (variant)
        void SetLightsOut(bool on)
        {
            _lightsOutShown = on;
            foreach (var (l, i) in _dimmable) if (l != null) l.intensity = on ? i * 0.06f : i;
            RenderSettings.ambientIntensity = on ? _ambientBase * 0.3f : _ambientBase;
            if (on) GameHUD.Instance?.Toast("停電", "The lights are out.");
            LightsOutChanged?.Invoke(on);
        }

        static void PlayUi(string id, float vol)
        {
            if (Application.isBatchMode) return;
            var cam = Camera.main;
            var pos = cam != null ? cam.transform.position : Vector3.zero;
            AudioSource.PlayClipAtPoint(ProceduralSfx.Get(id), pos, vol);
        }
    }
}
