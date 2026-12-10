using System.Collections.Generic;
using HollowHours.Game;
using HollowHours.Net;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;

namespace HollowHours.Trials.Vending
{
    /// <summary>
    /// One machine in the room. The transform sits at the front face, bottom centre; +Z (forward) faces the room.
    /// Local layout (metres) matches tools/blender/build_vending.py: u = to the right of a player facing the machine, v = up, o = out of the face.
    /// </summary>
    public class VendingMachine : MonoBehaviour
    {
        public int index;
        public Vector3 PlayerRight => -transform.right;
        public Vector3 P(float u, float v, float o) => transform.position + PlayerRight * u + Vector3.up * v + transform.forward * o;
        public Vector3 Front => P(0f, 0f, 0f);
        public Vector3 UsePoint => P(-0.1f, 1.15f, 0.12f);
        public Vector3 TrayPoint => P(-0.1f, 0.28f, 0.14f);
        public Vector3 FlapCan(int k) => P(-0.16f + 0.1f * k, 0.2f, -0.07f);
        public Vector3 ReturnPoint => P(0.365f, 0.58f, 0.05f);
        /// <summary>Where a player stands to use it (bot / tests).</summary>
        public Vector3 StandPoint => P(-0.1f, 0f, 0.75f);
    }

    /// <summary>
    /// Scene side of the Vending trial (all peers): binds markers, draws the product displays, number plates, cans (tray / hands / floor),
    /// gas clouds, room haze (fog), the LED order board, the exit shutter, the flickering lamp, blackouts and sounds.
    /// Created by VendingBuilder; reads state from VendingTrial and never changes game state.
    /// </summary>
    public class VendingWorld : MonoBehaviour
    {
        [Header("Markers (VendingBuilder)")]
        public VendingMachine[] machines = new VendingMachine[9];
        public Transform vent, exit, shutter, board, street;
        public Transform[] spawns;

        [Header("Art (VendingBuilder fills the atlas rects from art/generated/vending/*.json)")]
        public Material displayMat;
        public Material canMat;
        public Material gasMat;
        public Texture2D productsTex;
        public Vector4[] canUV = new Vector4[17];
        public Vector4 starterUV, dummyUV, soldUV;
        public Vector4[] tagUV = new Vector4[12];   // (hot ? 6 : 0) + (price - 1) * 2 + (lit ? 1 : 0)
        public Vector4[] plateUV = new Vector4[9];
        public Vector4[] wrapUV = new Vector4[17];
        public Vector4 wrapStarterUV;

        [Header("Lights")]
        public Renderer[] lampRenderers;
        public Renderer flickerLamp;
        public Volume blackoutVolume;

        [Header("Audio (tools/blender/build_vending_audio.py)")]
        public AudioClip clunk, coin, beep, hiss, fan, chime, shutterClip, hum, ambience, rain, cough;

        VendingTrial _t;
        readonly Mesh[] _displayMesh = new Mesh[9];
        readonly string[] _displaySig = new string[9];
        float _nextDisplay;

        public VendingMachine Machine(int i) => i >= 0 && i < machines.Length ? machines[i] : null;
        public Vector3 SpawnCentre
        {
            get
            {
                if (spawns != null && spawns.Length > 0 && spawns[0] != null) return spawns[0].position;
                return exit != null ? exit.position : transform.position;
            }
        }

        // ------------------------------------------------------------------ setup
        void Awake()
        {
            for (int i = 0; i < machines.Length; i++)
            {
                var m = machines[i];
                if (m == null) continue;
                m.index = i;
                Child(m.transform, "Use").gameObject.AddComponent<VendingMachineUse>().Init(this, i);
                Child(m.transform, "Tray").gameObject.AddComponent<VendingTrayTake>().Init(this, i);
            }
            if (vent != null) Child(vent, "Crank").gameObject.AddComponent<VendingVentCrank>().Init(this);
            BuildAudio();
        }

        static Transform Child(Transform parent, string name)
        {
            var t = parent.Find(name);
            if (t != null) return t;
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        public VendingTrial Trial => _t;

        public void Bind(VendingTrial t)
        {
            _t = t;
            t.FxEvent += OnFx;
            t.PuzzleReady += OnPuzzle;
            if (t.Ready) OnPuzzle();
            _fog0 = RenderSettings.fog; _fogCol0 = RenderSettings.fogColor; _fogDen0 = RenderSettings.fogDensity; _fogMode0 = RenderSettings.fogMode;
            if (shutter != null) _shutter0 = shutter.localPosition;
        }

        public void Unbind(VendingTrial t)
        {
            if (_t != t) return;
            t.FxEvent -= OnFx;
            t.PuzzleReady -= OnPuzzle;
            _t = null;
            RenderSettings.fog = _fog0; RenderSettings.fogColor = _fogCol0; RenderSettings.fogDensity = _fogDen0; RenderSettings.fogMode = _fogMode0;
        }

        void OnPuzzle() { for (int i = 0; i < 9; i++) _displaySig[i] = null; _nextDisplay = 0; }

        void Update()
        {
            if (_t == null || !_t.IsSpawned) return;
            if (_t.Ready && Time.time >= _nextDisplay) { _nextDisplay = Time.time + 0.2f; UpdateDisplays(); }
            UpdateCans();
            UpdateGas();
            UpdateAtmosphere();
            UpdateBoard();
            UpdateShutter();
            UpdateAudio();
        }

        // ================================================================== product displays (one mesh per machine, rebuilt on change)
        static readonly float[] SlotU = { -0.355f, -0.185f, -0.015f, 0.155f };
        const float DisplayO = -0.095f;

        void UpdateDisplays()
        {
            var pz = _t.Puzzle;
            bool dark = _t.BlackoutNow;
            for (int m = 0; m < 9; m++)
            {
                var vm = Machine(m);
                if (vm == null) continue;
                bool idle = !_t.MachineBusy(m) && _t.PhaseP == VendingTrial.P.Order && !dark;
                var sb = new System.Text.StringBuilder(16);
                sb.Append(pz.MachineNumber[m]).Append(idle ? 'i' : 'b');
                for (int k = 0; k < 4; k++) sb.Append(idle && _t.Coins >= pz.Slots[m * 4 + k].Price ? '1' : '0');
                string sig = sb.ToString();
                if (sig == _displaySig[m]) continue;
                _displaySig[m] = sig;
                BuildDisplay(vm, pz, m, idle, _t.Coins);
            }
        }

        void BuildDisplay(VendingMachine vm, Puzzle pz, int m, bool idle, int coins)
        {
            if (_displayMesh[m] == null)
            {
                var go = new GameObject("Display");
                go.transform.SetParent(vm.transform, false);
                var mf = go.AddComponent<MeshFilter>();
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = displayMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                _displayMesh[m] = new Mesh { name = "VendingDisplay_" + m };
                _displayMesh[m].MarkDynamic();
                mf.sharedMesh = _displayMesh[m];
            }
            var v = new List<Vector3>(160); var uv = new List<Vector2>(160); var tri = new List<int>(240);
            void Quad(float u0, float u1, float v0, float v1, float o, Vector4 r)
            {
                int b = v.Count;
                // local space of the machine transform: x = -PlayerRight (so u maps to -x), y up, z = forward
                v.Add(new Vector3(-u0, v0, o)); v.Add(new Vector3(-u1, v0, o)); v.Add(new Vector3(-u1, v1, o)); v.Add(new Vector3(-u0, v1, o));
                uv.Add(new Vector2(r.x, r.y)); uv.Add(new Vector2(r.z, r.y)); uv.Add(new Vector2(r.z, r.w)); uv.Add(new Vector2(r.x, r.w));
                tri.Add(b); tri.Add(b + 2); tri.Add(b + 1); tri.Add(b); tri.Add(b + 3); tri.Add(b + 2);
            }
            const float cw = 0.085f, ch = 0.17f, tw = 0.105f, th = 0.0525f;
            for (int k = 0; k < 4; k++)
            {
                var s = pz.Slots[m * 4 + k];
                float uc = SlotU[k];
                // top row: the live products
                Quad(uc - cw / 2, uc + cw / 2, 1.345f, 1.345f + ch, DisplayO, canUV[s.Product.Id]);
                bool lit = idle && coins >= s.Price;
                Quad(uc - tw / 2, uc + tw / 2, 1.288f, 1.288f + th, DisplayO + 0.01f, tagUV[(s.Hot ? 6 : 0) + (Mathf.Clamp(s.Price, 1, 3) - 1) * 2 + (lit ? 1 : 0)]);
                // rows 2 and 3: dummies being restocked
                Quad(uc - cw / 2, uc + cw / 2, 1.045f, 1.045f + ch, DisplayO, dummyUV);
                Quad(uc - tw / 2, uc + tw / 2, 0.988f, 0.988f + th, DisplayO + 0.01f, soldUV);
                Quad(uc - cw / 2, uc + cw / 2, 0.785f, 0.785f + ch, DisplayO, dummyUV);
                Quad(uc - tw / 2, uc + tw / 2, 0.728f, 0.728f + th, DisplayO + 0.01f, soldUV);
            }
            int num = Mathf.Clamp(pz.MachineNumber[m], 1, 9);
            Quad(-0.13f, 0.13f, 1.845f, 1.975f, -0.027f, plateUV[num - 1]);
            var mesh = _displayMesh[m];
            mesh.Clear();
            mesh.SetVertices(v); mesh.SetUVs(0, uv); mesh.SetTriangles(tri, 0);
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
        }

        /// <summary>Editor screenshots / previews: fill every display from a puzzle without a running trial. Objects are not saved (HideAndDontSave).</summary>
        public void EditorPreview(Puzzle pz)
        {
            for (int m = 0; m < machines.Length; m++)
            {
                var vm = Machine(m);
                if (vm == null) continue;
                BuildDisplay(vm, pz, m, true, 99);
                var d = vm.transform.Find("Display");
                if (d != null) d.gameObject.hideFlags = HideFlags.DontSave;
            }
        }

        // ================================================================== cans
        class CanView { public GameObject go; public VendingFloorCan pick; public int model = -1; }
        readonly Dictionary<ushort, CanView> _views = new Dictionary<ushort, CanView>();
        readonly List<ushort> _gone = new List<ushort>();
        readonly Mesh[] _canMesh = new Mesh[18];
        readonly Dictionary<ulong, Transform[]> _hands = new Dictionary<ulong, Transform[]>();
        readonly Dictionary<ulong, int> _heldIdx = new Dictionary<ulong, int>();

        public Mesh CanMesh(int model)
        {
            if (_canMesh[model] != null) return _canMesh[model];
            var r = model >= 17 ? wrapStarterUV : wrapUV[model];
            _canMesh[model] = BuildCanMesh(r);
            return _canMesh[model];
        }

        /// <summary>A 350 ml can (r 3.3 cm, h 12.2 cm), pivot at the bottom centre; the label wraps once around (u), lid/bottom use the grey band.</summary>
        static Mesh BuildCanMesh(Vector4 r)
        {
            const int seg = 18; const float rad = 0.033f, h = 0.122f, neck = 0.008f;
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
            for (int i = 0; i <= seg; i++)
            {
                float a = i / (float)seg * Mathf.PI * 2f;
                var d = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a));
                float u = Mathf.Lerp(r.x, r.z, i / (float)seg);
                v.Add(d * rad + Vector3.up * 0.004f); uv.Add(new Vector2(u, r.y));
                v.Add(d * rad + Vector3.up * (h - neck)); uv.Add(new Vector2(u, r.w));
                v.Add(d * (rad - 0.006f) + Vector3.up * h); uv.Add(new Vector2(u, r.w - 0.002f));
            }
            for (int i = 0; i < seg; i++)
            {
                int a = i * 3, b = (i + 1) * 3;
                t.AddRange(new[] { a, b + 1, a + 1, a, b, b + 1, a + 1, b + 2, a + 2, a + 1, b + 1, b + 2 });
            }
            int top = v.Count; v.Add(Vector3.up * h); uv.Add(new Vector2(r.x + 0.01f, r.w - 0.004f));
            int bot = v.Count; v.Add(Vector3.zero); uv.Add(new Vector2(r.x + 0.01f, r.y + 0.004f));
            for (int i = 0; i < seg; i++)
            {
                int a = i * 3, b = (i + 1) * 3;
                t.AddRange(new[] { top, a + 2, b + 2, bot, b, a });
            }
            var m = new Mesh { name = "VendingCan" };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(t, 0);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        public static int ModelOf(VendingTrial t, VCan c)
        {
            if (c.Kind == CanKind.Starter) return 17;
            var s = t.SlotOf(c);
            return s != null ? s.Product.Id : 17;
        }

        void UpdateCans()
        {
            _gone.Clear();
            foreach (var k in _views.Keys) _gone.Add(k);
            _heldIdx.Clear();
            double now = _t.ServerNow;
            var list = _t.CansList;
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                if (c.Loc == CanLoc.Gone) continue;
                if (c.Loc == CanLoc.Tray && !c.Landed) continue;   // still falling inside the machine
                _gone.Remove(c.Id);
                if (!_views.TryGetValue(c.Id, out var view)) { view = new CanView(); _views[c.Id] = view; }
                int model = ModelOf(_t, c);
                if (view.go == null)
                {
                    view.go = new GameObject("Can_" + c.Id);
                    view.go.transform.SetParent(transform, false);
                    view.go.AddComponent<MeshFilter>();
                    var mr = view.go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = canMat;
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                }
                if (view.model != model) { view.model = model; view.go.GetComponent<MeshFilter>().sharedMesh = CanMesh(model); }
                bool floor = c.Loc == CanLoc.Floor;
                if (floor && view.pick == null) view.pick = view.go.AddComponent<VendingFloorCan>();
                if (view.pick != null) { view.pick.enabled = floor; view.pick.Set(this, c.Id); }
                var tr = view.go.transform;
                switch (c.Loc)
                {
                    case CanLoc.Tray:
                    {
                        var m = Machine(c.Machine);
                        if (m == null) break;
                        // lying across the flap, label facing out; pivot is the can's bottom so shift it half a can left
                        tr.rotation = Quaternion.FromToRotation(Vector3.up, m.PlayerRight) * Quaternion.Euler(0, (float)(c.Id * 37 % 360), 0);
                        tr.position = m.FlapCan(0) - m.PlayerRight * 0.061f;
                        if (c.Kind == CanKind.Wrong) tr.position += Random.insideUnitSphere * 0.002f; // hissing rattle
                        break;
                    }
                    case CanLoc.Floor:
                        tr.SetPositionAndRotation(c.Pos, Quaternion.Euler(0, c.Yaw, 0));
                        break;
                    case CanLoc.Held:
                    {
                        _heldIdx.TryGetValue(c.Holder, out int hi);
                        _heldIdx[c.Holder] = hi + 1;
                        PlaceHeld(tr, c.Holder, hi);
                        break;
                    }
                }
            }
            foreach (var id in _gone)
            {
                if (_views.TryGetValue(id, out var v) && v.go != null) Destroy(v.go);
                _views.Remove(id);
            }
        }

        void PlaceHeld(Transform can, ulong holder, int idx)
        {
            var who = PlayerNetSync.ForClient(holder);
            if (who == null) { can.gameObject.SetActive(false); return; }
            can.gameObject.SetActive(true);
            var hands = Hands(who, holder);
            var hand = idx == 0 ? hands[0] : hands[1];
            var body = who.transform;
            if (hand != null)
            {
                can.position = hand.position + body.forward * 0.03f - Vector3.up * 0.05f;
                can.rotation = Quaternion.Euler(0, body.eulerAngles.y, 0);
            }
            else
            {
                can.position = body.position + body.right * (idx == 0 ? 0.28f : -0.28f) + Vector3.up * 0.95f + body.forward * 0.18f;
                can.rotation = body.rotation;
            }
        }

        Transform[] Hands(PlayerNetSync who, ulong id)
        {
            if (_hands.TryGetValue(id, out var h) && h[0] != null && h[0].gameObject.activeInHierarchy) return h;
            h = new Transform[2];
            foreach (var a in who.GetComponentsInChildren<Animator>())
            {
                if (a == null || !a.isHuman || a.avatar == null) continue;
                h[0] = a.GetBoneTransform(HumanBodyBones.RightHand);
                h[1] = a.GetBoneTransform(HumanBodyBones.LeftHand);
                if (h[0] != null) break;
            }
            _hands[id] = h;
            return h;
        }

        // ================================================================== gas + haze + lights
        readonly List<ParticleSystem> _gasFx = new List<ParticleSystem>();
        bool _fog0; Color _fogCol0; float _fogDen0; FogMode _fogMode0;
        float _haze, _blackout;
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        MaterialPropertyBlock _mpb;
        Color _flickerBase = Color.black; bool _flickerInit;

        void UpdateGas()
        {
            double now = _t.ServerNow;
            int n = _t.GasCount;
            while (_gasFx.Count < n) _gasFx.Add(MakeGas());
            for (int i = 0; i < _gasFx.Count; i++)
            {
                var ps = _gasFx[i];
                if (ps == null) continue;
                var em = ps.emission;
                if (i >= n) { em.enabled = false; continue; }
                var g = _t.GasAt(i);
                float rad = _t.GasRadius(g, now);
                ps.transform.position = g.Pos + Vector3.up * 0.3f;
                var sh = ps.shape; sh.radius = Mathf.Max(0.2f, rad * 0.55f);
                em.enabled = rad > 0.05f;
                em.rateOverTime = rad > 0 ? Mathf.Lerp(8f, 26f, rad / Mathf.Max(0.1f, _t.C.gasRadius)) : 0f;
                if (!ps.isPlaying) ps.Play();
            }
        }

        ParticleSystem MakeGas()
        {
            var go = new GameObject("GasCloud");
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.duration = 5f; main.loop = true;
            main.startLifetime = new ParticleSystem.MinMaxCurve(3.5f, 5.5f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.05f, 0.25f);
            main.startSize = new ParticleSystem.MinMaxCurve(1.3f, 2.6f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.78f, 0.86f, 0.42f, 0.2f), new Color(0.6f, 0.7f, 0.3f, 0.14f));
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 110;
            main.gravityModifier = -0.01f;
            var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Sphere; sh.radius = 0.8f;
            var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(-0.08f, 0.08f); vel.y = new ParticleSystem.MinMaxCurve(0.04f, 0.16f); vel.z = new ParticleSystem.MinMaxCurve(-0.08f, 0.08f);
            var col = ps.colorOverLifetime; col.enabled = true;
            var gr = new Gradient();
            gr.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                       new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.25f), new GradientAlphaKey(0.8f, 0.7f), new GradientAlphaKey(0f, 1f) });
            col.color = gr;
            var size = ps.sizeOverLifetime; size.enabled = true; size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, 0.6f, 1, 1.4f));
            var rot = ps.rotationOverLifetime; rot.enabled = true; rot.z = new ParticleSystem.MinMaxCurve(-0.3f, 0.3f);
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = gasMat;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
            r.sortingFudge = 10f;
            return ps;
        }

        void UpdateAtmosphere()
        {
            float target = _t.PhaseP == VendingTrial.P.Closing ? 5f : _t.Haze;
            if (_t.FansOn) target = Mathf.Max(0f, target - 0.6f);
            _haze = Mathf.MoveTowards(_haze, target, Time.deltaTime * (target < _haze ? 0.35f : 0.6f));
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            float k = Mathf.Clamp01(_haze / 3f);
            RenderSettings.fogColor = Color.Lerp(_fog0 ? _fogCol0 : new Color(0.05f, 0.06f, 0.07f), new Color(0.34f, 0.4f, 0.2f), k);
            RenderSettings.fogDensity = Mathf.Max(_fog0 ? _fogDen0 : 0.01f, 0.012f) + _haze * 0.022f;

            float bo = _t.BlackoutNow ? 1f : 0f;
            _blackout = Mathf.MoveTowards(_blackout, bo, Time.deltaTime * (bo > _blackout ? 6f : 1.5f));
            if (blackoutVolume != null) blackoutVolume.weight = _blackout;
            if (displayMat != null) displayMat.SetColor(BaseColorId, Color.Lerp(Color.white, new Color(0.04f, 0.04f, 0.05f), _blackout));
            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            if (lampRenderers != null)
                foreach (var r in lampRenderers)
                {
                    if (r == null) continue;
                    if (_blackout <= 0.001f) { r.SetPropertyBlock(null); continue; }
                    var e = r.sharedMaterial != null && r.sharedMaterial.HasProperty(EmissionId) ? r.sharedMaterial.GetColor(EmissionId) : Color.white;
                    _mpb.Clear(); _mpb.SetColor(EmissionId, e * (1f - 0.97f * _blackout)); r.SetPropertyBlock(_mpb);
                }
            if (flickerLamp != null)
            {
                if (!_flickerInit)
                {
                    _flickerInit = true;
                    var m = flickerLamp.sharedMaterial;
                    _flickerBase = m != null && m.HasProperty(EmissionId) ? m.GetColor(EmissionId) : Color.white;
                }
                float t = Time.time;
                float f = Mathf.PerlinNoise(t * 7.3f, 0.3f);
                bool off = f < 0.32f || (Mathf.Repeat(t, 6.5f) > 5.6f && Mathf.PerlinNoise(t * 31f, 2f) < 0.6f);
                float lvl = (off ? 0.06f : 0.75f + 0.25f * f) * (1f - 0.97f * _blackout);
                _mpb.Clear(); _mpb.SetColor(EmissionId, _flickerBase * lvl); flickerLamp.SetPropertyBlock(_mpb);
            }
        }

        // ================================================================== board + shutter
        TextMeshPro _board;
        string _boardText;

        void UpdateBoard()
        {
            if (board == null) return;
            if (_board == null)
            {
                var go = new GameObject("BoardText", typeof(RectTransform));
                go.transform.SetParent(board, false);
                go.transform.localPosition = new Vector3(0, 0, 0.004f);
                go.transform.localRotation = Quaternion.Euler(0, 180f, 0);
                _board = go.AddComponent<TextMeshPro>();
                _board.rectTransform.sizeDelta = new Vector2(2.5f, 0.48f);
                _board.enableAutoSizing = true; _board.fontSizeMin = 0.3f; _board.fontSizeMax = 3f;
                _board.alignment = TextAlignmentOptions.Center;
                _board.color = new Color(1f, 0.62f, 0.18f);
                _board.textWrappingMode = TextWrappingModes.NoWrap;
            }
            string s;
            if (_t.BlackoutNow) s = "";
            else if (_t.PhaseP == VendingTrial.P.Wake) s = "ご注文をどうぞ  YOUR ORDER, PLEASE";
            else if (_t.PhaseP == VendingTrial.P.Clearing) s = "ありがとうございました  THANK YOU";
            else if (_t.PhaseP == VendingTrial.P.Closing) s = "閉店  CLOSED";
            else s = $"ご注文 {_t.StepDone}/{_t.N}   ¥{_t.Coins * 100}   {TrialController.Clock(_t.Remaining)}";
            if (s != _boardText) { _boardText = s; _board.text = s; }
        }

        Vector3 _shutter0;
        void UpdateShutter()
        {
            if (shutter == null) return;
            bool open = _t.PhaseP == VendingTrial.P.Clearing || (_t.State == TrialController.TrialState.Cleared);
            float k = open ? Mathf.Clamp01((float)(_t.ServerNow - _t.PhaseAt) / 4.5f) : 0f;
            var lift = shutter.parent != null ? shutter.parent.InverseTransformVector(Vector3.up) : Vector3.up;
            shutter.localPosition = _shutter0 + lift * (2.72f * Mathf.SmoothStep(0, 1, k));
        }

        // ================================================================== audio
        readonly List<AudioSource> _sfx = new List<AudioSource>();
        AudioSource _amb, _rain, _fan, _cough;
        readonly List<AudioSource> _hums = new List<AudioSource>();
        float _nextCough;

        void BuildAudio()
        {
            for (int i = 0; i < 8; i++) _sfx.Add(Src("Sfx" + i, transform, 1f, false, null));
            _amb = Src("Ambience", transform, 0f, true, ambience); _amb.volume = 0.5f;
            if (street != null) { _rain = Src("Rain", street, 1f, true, rain); _rain.maxDistance = 22f; _rain.volume = 0.9f; }
            if (vent != null) { _fan = Src("Fan", vent, 1f, true, fan); _fan.volume = 0f; }
            _cough = Src("Cough", transform, 0f, false, cough);
            for (int row = 0; row < 3; row++)
            {
                Vector3 c = Vector3.zero; int n = 0;
                for (int m = row * 3; m < row * 3 + 3; m++) if (Machine(m) != null) { c += Machine(m).P(0, 1.2f, 0.1f); n++; }
                if (n == 0) continue;
                var s = Src("Hum" + row, transform, 1f, true, hum);
                s.transform.position = c / n; s.volume = 0.35f; s.maxDistance = 9f;
                _hums.Add(s);
            }
            foreach (var s in new[] { _amb, _rain, _fan }) if (s != null && s.clip != null) s.Play();
            foreach (var s in _hums) if (s.clip != null) s.Play();
        }

        AudioSource Src(string name, Transform parent, float spatial, bool loop, AudioClip clip)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var s = go.AddComponent<AudioSource>();
            s.playOnAwake = false; s.loop = loop; s.clip = clip; s.spatialBlend = spatial;
            s.rolloffMode = AudioRolloffMode.Linear; s.minDistance = 1f; s.maxDistance = 16f; s.dopplerLevel = 0f;
            return s;
        }

        void Play(AudioClip clip, Vector3 pos, float vol = 1f, float pitch = 1f, bool flat = false)
        {
            if (clip == null) return;
            AudioSource best = null;
            foreach (var s in _sfx) if (!s.isPlaying) { best = s; break; }
            if (best == null) best = _sfx[0];
            best.transform.position = pos;
            best.spatialBlend = flat ? 0f : 1f;
            best.pitch = pitch * Random.Range(0.96f, 1.04f);
            best.PlayOneShot(clip, vol);
        }

        void OnFx(VendingTrial.Fx fx, int machine, int extra)
        {
            var m = Machine(machine);
            Vector3 at = m != null ? m.P(0f, 1f, 0.1f) : (PlayerVitals.Local != null ? PlayerVitals.Local.transform.position : transform.position);
            switch (fx)
            {
                case VendingTrial.Fx.Coin:
                    for (int i = 0; i < Mathf.Max(1, extra); i++) Play(coin, m != null ? m.P(0.36f, 1.1f, 0.05f) : at, 0.8f, 1f + 0.05f * i);
                    Play(beep, at, 0.5f, 1.2f);
                    break;
                case VendingTrial.Fx.Land: Play(clunk, m != null ? m.TrayPoint : at, 1f, extra == 1 ? 0.85f : 1f); break;
                case VendingTrial.Fx.Hiss: Play(hiss, m != null ? m.TrayPoint : at, 1f, 1f); break;
                case VendingTrial.Fx.Take: Play(clunk, m != null ? m.TrayPoint : at, 0.35f, 1.7f); break;
                case VendingTrial.Fx.Drop: Play(clunk, at, 0.4f, 1.9f); break;
                case VendingTrial.Fx.ReturnEmpty: Play(beep, m != null ? m.ReturnPoint : at, 0.25f, 0.7f); break;
                case VendingTrial.Fx.ReturnCoin: Play(coin, m != null ? m.ReturnPoint : at, 1f, 0.9f); break;
                case VendingTrial.Fx.Denied: Play(beep, at, 0.6f, 0.6f); break;
                case VendingTrial.Fx.Vent: if (vent != null) Play(chime, vent.position, 0.6f, 0.8f); break;
                case VendingTrial.Fx.Shutter: if (exit != null) Play(shutterClip, exit.position + Vector3.up * 1.5f, 1f); Play(chime, at, 0.8f, 1f, true); break;
                case VendingTrial.Fx.Flood: Play(hiss, at, 1f, 0.6f, true); break;
            }
        }

        void UpdateAudio()
        {
            if (_fan != null) _fan.volume = Mathf.MoveTowards(_fan.volume, _t.FansOn ? 0.9f : 0f, Time.deltaTime * 0.8f);
            float hv = _t.BlackoutNow ? 0f : 0.35f;
            foreach (var h in _hums) h.volume = Mathf.MoveTowards(h.volume, hv, Time.deltaTime * 1.5f);
            if (_cough != null && cough != null && _t.LocalExposure > 1.2f && Time.time >= _nextCough)
            {
                _nextCough = Time.time + Random.Range(1.6f, 3.2f);
                _cough.pitch = Random.Range(0.92f, 1.08f);
                _cough.PlayOneShot(cough, 0.7f);
            }
        }
    }
}
