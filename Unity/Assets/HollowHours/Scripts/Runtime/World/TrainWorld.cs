using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace HollowHours.World
{
    /// <summary>
    /// The Last Train scene's world. The train stays still; the world scrolls past it.
    /// OWNER: train agent. PUBLIC API IS A CONTRACT used by net's LastTrainTrial: do not rename or remove members; adding is fine.
    /// Works in the art scene (LastTrain.unity: LCDs, doors, audio, scroller, power look) and in net's greybox
    /// (only the car roots exist there; every optional part is null-safe).
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class TrainWorld : MonoBehaviour
    {
        public static TrainWorld Instance { get; private set; }

        [Tooltip("Car roots Car_1..Car_6 (index 0 = Car_1). Found by name under 'Train' if left empty.")]
        public Transform[] cars = new Transform[6];

        [Header("Optional parts (filled by LastTrainBuilder)")]
        public TrainLCD[] lcds = new TrainLCD[0];
        public TrainDoor[] doors = new TrainDoor[0];
        public ReflectionProbe[] carProbes = new ReflectionProbe[0];
        public TrainAudio trainAudio;
        public WorldScroller scroller;
        public ParticleSystem sparks;
        public Transform sparksPoint;
        public ParticleSystem rainOutside;
        [Tooltip("More outside-rain volumes (e.g. the other side of the train); driven like rainOutside.")]
        public ParticleSystem[] extraRain = new ParticleSystem[0];
        public float rainRate = 1400f;

        [Header("Look")]
        [Tooltip("Fraction of the baked interior light left when the power is off (emergency lighting).")]
        public float darkLevel = 0.035f;
        public Color darkTint = new Color(0.55f, 0.68f, 1f);
        public float headlightRange = 140f;
        public Color headlightColor = new Color(1f, 0.96f, 0.88f) * 9f;
        [Tooltip("Speed-dependent camera micro shake (CameraRig.Shake amplitude at 125 km/h).")]
        public float rumbleShake = 0.07f;
        [Tooltip("If nobody sets DistanceToTerminus (scene played without the trial), the world advances by itself.")]
        public bool selfDrive = true;
        [Tooltip("Emergency brake deceleration (m/s^2), must match LastTrainConfig.brakeDecel; used to stage the buffer stop.")]
        public float brakeDecel = 1.1f;

        Vector3[] _carHome;
        float _distance = 9000f;
        int _distanceSetFrame = -10;

        /// <summary>Current train speed. Drives world scroll, sound pitch, shake, window rain angle.</summary>
        public float SpeedKmh { get; set; } = 95f;
        /// <summary>Metres to the terminus, for displays (set by the trial each frame).</summary>
        public float DistanceToTerminus { get => _distance; set { _distance = value; _distanceSetFrame = Time.frameCount; } }
        /// <summary>Interior power state (lights steady when true).</summary>
        public bool InteriorPower { get; private set; } = true;

        /// <summary>Raised when SetLCD changes text: (jp, en).</summary>
        public event Action<string, string> LcdChanged;

        // ---- extras (additions to the contract)
        /// <summary>Visual power level actually shown this frame (0..1, includes flicker).</summary>
        public float VisualPower { get; private set; } = 1f;
        /// <summary>0 in the tunnel, 1 in the open (rain on windows/roof).</summary>
        public float RainAmount { get; private set; } = 1f;
        /// <summary>Separation of car n (1..6) as last set by SetCarDetached.</summary>
        public float GetSeparation(int n) => (n >= 1 && n <= 6) ? _sep[n - 1] : 0f;
        /// <summary>Optional viewpoint used to pick passing lights / sound when there is no main camera (screenshots).</summary>
        public static Transform ViewPointOverride;
        public event Action<string, int> EventPlayed;

        readonly float[] _sep = new float[6];
        string _lcdJp = "", _lcdEn = "";
        readonly string[] _carJp = new string[6], _carEn = new string[6];
        readonly float[] _carLcdUntil = new float[6];
        readonly float[] _alarmUntil = new float[6];
        float _flickerUntil, _flickerStart;
        bool _probesDark;
        SphericalHarmonicsL2[] _probesLit, _probesDim;
        float[] _probeBaseIntensity;
        float _shakeTimer;
        readonly List<Transform> _people = new List<Transform>();
        float _peopleTimer;
        static readonly int ID_Power = Shader.PropertyToID("_HH_Power"), ID_Dark = Shader.PropertyToID("_HH_DarkLevel"),
            ID_DarkTint = Shader.PropertyToID("_HH_DarkTint"), ID_Speed = Shader.PropertyToID("_HH_Speed01"),
            ID_Rain = Shader.PropertyToID("_HH_RainAmount"), ID_Time = Shader.PropertyToID("_HH_Time"),
            ID_HeadPos = Shader.PropertyToID("_HH_HeadPos"), ID_HeadDir = Shader.PropertyToID("_HH_HeadDir"),
            ID_HeadCol = Shader.PropertyToID("_HH_HeadCol");

        void Awake()
        {
            Instance = this;
            var train = GameObject.Find("Train");
            for (int i = 0; i < cars.Length; i++)
                if (cars[i] == null && train != null)
                {
                    var t = train.transform.Find("Car_" + (i + 1));
                    if (t != null) cars[i] = t;
                }
            _carHome = new Vector3[cars.Length];
            for (int i = 0; i < cars.Length; i++) if (cars[i] != null) _carHome[i] = cars[i].position;
            _probeBaseIntensity = new float[carProbes.Length];
            for (int i = 0; i < carProbes.Length; i++) if (carProbes[i] != null) _probeBaseIntensity[i] = carProbes[i].intensity;
            var lp = LightmapSettings.lightProbes;
            if (lp != null && lp.bakedProbes != null && lp.bakedProbes.Length > 0)
            {
                _probesLit = lp.bakedProbes;
                _probesDim = new SphericalHarmonicsL2[_probesLit.Length];
                for (int i = 0; i < _probesLit.Length; i++) _probesDim[i] = _probesLit[i] * (darkLevel * 2.5f);
            }
            for (int i = 0; i < 6; i++) { _carJp[i] = _carEn[i] = null; }
            ApplyGlobals(1f);
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_probesDark && _probesLit != null && LightmapSettings.lightProbes != null) LightmapSettings.lightProbes.bakedProbes = _probesLit;
            Shader.SetGlobalFloat(ID_Power, 1f);
        }

        /// <summary>Car root, n = 1..6.</summary>
        public Transform GetCar(int n) => (n >= 1 && n <= cars.Length) ? cars[n - 1] : null;

        /// <summary>
        /// Move car n backwards (−Z) by 'separationMeters' beyond its coupled position. Called every frame by the trial
        /// on every client with a value computed from synced server time, so all clients agree.
        /// Car 6 detached alone: SetCarDetached(6, s6). Later car 5: SetCarDetached(5, s5) and car 6 keeps its own larger value.
        /// </summary>
        public void SetCarDetached(int n, float separationMeters)
        {
            var c = GetCar(n);
            if (c == null) return;
            float s = Mathf.Max(0f, separationMeters);
            _sep[n - 1] = s;
            c.position = _carHome[n - 1] + Vector3.back * s;
            if (s > 0f) LockGangway(n, true);
            // a car far behind is gone into the dark (keeps draw calls down)
            bool show = s < 420f;
            if (c.gameObject.activeSelf != show) c.gameObject.SetActive(show);
        }

        /// <summary>Lights/LCD power. off = dark interior with emergency lights only.</summary>
        public void SetInteriorPower(bool on) { InteriorPower = on; }

        /// <summary>Lights flicker for a while (wake-up, spark bursts, tunnel).</summary>
        public void Flicker(float seconds)
        {
            if (seconds <= 0f) return;
            if (Time.time > _flickerUntil) _flickerStart = Time.time;
            _flickerUntil = Mathf.Max(_flickerUntil, Time.time + seconds);
        }

        /// <summary>Text on every door LCD (Japanese line + English line).</summary>
        public void SetLCD(string jp, string en)
        {
            jp ??= ""; en ??= "";
            if (jp == _lcdJp && en == _lcdEn) return;
            _lcdJp = jp; _lcdEn = en;
            RefreshLcds();
            LcdChanged?.Invoke(jp, en);
        }

        /// <summary>Text on the LCDs of a single car only (n = 1..6), e.g. a release countdown.
        /// The override lasts 4 s after the last call (the countdown refreshes it every second).</summary>
        public void SetCarLCD(int n, string jp, string en)
        {
            if (n < 1 || n > 6) return;
            _carJp[n - 1] = jp ?? ""; _carEn[n - 1] = en ?? "";
            _carLcdUntil[n - 1] = Time.time + 4f;
            RefreshLcds();
        }

        /// <summary>One-shot events for audio/FX: "chime", "klaxon", "release", "sparks", "brake", "crash", "stop".</summary>
        public void PlayEvent(string id, int car = 0)
        {
            if (string.IsNullOrEmpty(id)) return;
            Vector3 at = car >= 1 && car <= 6 && GetCar(car) != null ? GetCar(car).position + new Vector3(0, 1.2f, -10f) : Vector3.zero;
            switch (id)
            {
                case "klaxon":
                    if (car >= 1 && car <= 6) { _alarmUntil[car - 1] = Time.time + 1.2f; LockGangway(car, true); }
                    break;
                case "release":
                    if (car >= 1 && car <= 6) LockGangway(car, true);
                    Shake(0.35f, 0.6f);
                    break;
                case "sparks":
                    if (sparksPoint != null) at = sparksPoint.position;
                    if (sparks != null) StartCoroutine(SparkBurst());
                    Shake(0.08f, 0.5f);
                    break;
                case "crash":
                    Shake(1.0f, 1.0f);
                    break;
                case "brake":
                    // stage the ending: predicted standstill point (constant deceleration) -> buffer stop 40-90 m past it
                    if (scroller != null)
                    {
                        float v = SpeedKmh / 3.6f;
                        scroller.StageStop(_distance, _distance - v * v / (2f * Mathf.Max(0.1f, brakeDecel)));
                    }
                    break;
            }
            if (trainAudio != null) trainAudio.Play(id, car, at);
            EventPlayed?.Invoke(id, car);
        }

        /// <summary>Crash ending: the world stops / flash handled by HUD; train plays impact.</summary>
        public void Crash() { SpeedKmh = 0; PlayEvent("crash"); }

        // ================================================================ extras
        /// <summary>Hold the gangway doors between car n and car n-1 open (true) or release them.</summary>
        public void LockGangway(int n, bool open)
        {
            foreach (var d in doors)
            {
                if (d == null || d.kind != TrainDoor.Kind.Gangway) continue;
                if ((d.car == n && d.frontEnd) || (d.car == n - 1 && !d.frontEnd)) d.lockedOpen = open;
            }
        }

        /// <summary>Which car (1..6) contains this world position (0 = none / gap).</summary>
        public int CarIndexAt(Vector3 p)
        {
            for (int n = 1; n <= 6; n++)
            {
                var c = GetCar(n);
                if (c == null) continue;
                float z = p.z - c.position.z;
                if (z <= 0.25f && z >= -20.25f && Mathf.Abs(p.x - c.position.x) < 1.6f) return n;
            }
            return 0;
        }

        public static Vector3 ViewPoint
        {
            get
            {
                if (ViewPointOverride != null) return ViewPointOverride.position;
                var cam = Camera.main;
                return cam != null ? cam.transform.position : new Vector3(0, 1.6f, -10f);
            }
        }

        // ================================================================ per frame
        void Update()
        {
            float dt = Time.deltaTime;
            if (selfDrive && Time.frameCount - _distanceSetFrame > 2)
                _distance = Mathf.Max(0f, _distance - SpeedKmh / 3.6f * dt);

            // power look (+ flicker)
            float target = InteriorPower ? 1f : 0f;
            float v;
            if (Time.time < _flickerUntil)
            {
                float t = Time.time - _flickerStart;
                float slot = Mathf.Floor(Time.time * 22f);
                float r = Hash(slot);
                bool on = r > (InteriorPower ? 0.45f - Mathf.Clamp01(t * 0.25f) * 0.3f : 0.72f);
                v = on ? Mathf.Lerp(0.55f, 1f, Hash(slot + 17f)) : Mathf.Lerp(0.0f, 0.12f, Hash(slot + 5f));
            }
            else v = Mathf.MoveTowards(VisualPower, target, dt * 6f);
            VisualPower = v;

            // rain amount from the scroller (tunnel = 0)
            float rainTarget = scroller != null ? scroller.RainAmountAt(_distance) : 1f;
            RainAmount = Mathf.MoveTowards(RainAmount, rainTarget, dt * 0.5f);
            UpdateRain(rainOutside);
            foreach (var r in extraRain) UpdateRain(r);

            ApplyGlobals(v);
            if (scroller != null) scroller.Sync(_distance);

            // LCD power / alarms
            bool lcdOn = v > 0.5f;
            for (int i = 0; i < lcds.Length; i++)
            {
                var l = lcds[i];
                if (l == null) continue;
                l.SetPower(lcdOn, SpeedKmh);
                int c = l.car - 1;
                l.SetAlarm(c >= 0 && c < 6 && Time.time < _alarmUntil[c]);
            }
            for (int i = 0; i < 6; i++)
                if (_carJp[i] != null && Time.time > _carLcdUntil[i]) { _carJp[i] = _carEn[i] = null; RefreshLcds(); }

            // doors
            _peopleTimer -= dt;
            if (_peopleTimer <= 0f) { _peopleTimer = 0.25f; FindPeople(); }
            foreach (var d in doors)
                if (d != null) d.Tick(dt, _people);

            // camera micro shake with speed
            _shakeTimer -= dt;
            if (_shakeTimer <= 0f)
            {
                _shakeTimer = 0.42f;
                float s01 = Mathf.Clamp01(SpeedKmh / 125f);
                if (s01 > 0.02f) Shake(rumbleShake * s01, 0.5f);
            }
        }

        void UpdateRain(ParticleSystem ps)
        {
            if (ps == null) return;
            var em = ps.emission; em.rateOverTimeMultiplier = rainRate * RainAmount;
            // the air (and the rain in it) streams past the train: drops fly backwards at the train's speed
            var vel = ps.velocityOverLifetime;
            float back = -SpeedKmh / 3.6f;
            vel.z = new ParticleSystem.MinMaxCurve(back * 1.02f, back * 0.98f);
        }

        void ApplyGlobals(float v)
        {
            Shader.SetGlobalFloat(ID_Power, v);
            Shader.SetGlobalFloat(ID_Dark, darkLevel);
            Shader.SetGlobalColor(ID_DarkTint, darkTint);
            Shader.SetGlobalFloat(ID_Speed, Mathf.Clamp01(SpeedKmh / 125f));
            Shader.SetGlobalFloat(ID_Rain, RainAmount);
            Shader.SetGlobalFloat(ID_Time, Time.time);
            var c1 = GetCar(1);
            Vector3 hp = c1 != null ? c1.position + new Vector3(0, 0.4f, 0.3f) : new Vector3(0, 0.4f, 0.3f);
            Shader.SetGlobalVector(ID_HeadPos, new Vector4(hp.x, hp.y, hp.z, headlightRange));
            Shader.SetGlobalVector(ID_HeadDir, new Vector4(0, -0.035f, 0.9994f, Mathf.Cos(13f * Mathf.Deg2Rad)));
            Shader.SetGlobalColor(ID_HeadCol, headlightColor);
            // light probes (players) + reflection probes follow the power
            bool dark = v < 0.35f;
            if (_probesLit != null && dark != _probesDark && LightmapSettings.lightProbes != null)
            {
                LightmapSettings.lightProbes.bakedProbes = dark ? _probesDim : _probesLit;
                _probesDark = dark;
            }
            for (int i = 0; i < carProbes.Length; i++)
                if (carProbes[i] != null) carProbes[i].intensity = _probeBaseIntensity[i] * Mathf.Lerp(darkLevel * 2f, 1f, v);
        }

        /// <summary>Editor/screenshot helper (no Play mode): put the world at 'distance', set the power look and lay
        /// out the scenery + passing lights exactly as a frame of play would.</summary>
        public void EditorPreview(float distance, float power, float speedKmh)
        {
            if (_probeBaseIntensity == null || _probeBaseIntensity.Length != carProbes.Length)
            {
                _probeBaseIntensity = new float[carProbes.Length];
                for (int i = 0; i < carProbes.Length; i++) if (carProbes[i] != null) _probeBaseIntensity[i] = carProbes[i].intensity;
            }
            _distance = distance; SpeedKmh = speedKmh; VisualPower = power;
            RainAmount = scroller != null ? scroller.RainAmountAt(distance) : 1f;
            ApplyGlobals(power);
            if (scroller != null) { scroller.EnsureInit(); scroller.Sync(distance); }
            var pl = GetComponent<PassingLights>();
            if (pl != null) pl.UploadNow();
            foreach (var l in lcds) if (l != null) l.SetPower(power > 0.5f, speedKmh);
        }

        void RefreshLcds()
        {
            foreach (var l in lcds)
            {
                if (l == null) continue;
                int c = l.car - 1;
                bool ov = c >= 0 && c < 6 && _carJp[c] != null;
                l.SetText(ov ? _carJp[c] : _lcdJp, ov ? _carEn[c] : _lcdEn);
            }
        }

        void FindPeople()
        {
            _people.Clear();
            foreach (var cc in FindObjectsByType<CharacterController>(FindObjectsSortMode.None))
                if (cc != null && cc.enabled && cc.gameObject.activeInHierarchy) _people.Add(cc.transform);
            if (ProximityExtra != null) foreach (var t in ProximityExtra) if (t != null) _people.Add(t);
        }

        /// <summary>Extra transforms that open gangway doors (e.g. bots without a CharacterController).</summary>
        public static readonly List<Transform> ProximityExtra = new List<Transform>();

        System.Collections.IEnumerator SparkBurst()
        {
            // 0.5 s build-up is audible (TrainAudio), then a 1 s burst
            yield return new WaitForSeconds(0.45f);
            if (sparks == null) yield break;
            sparks.Play(true);
            yield return new WaitForSeconds(1.0f);
            if (sparks != null) sparks.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        public static void Shake(float amplitude, float seconds)
        {
            var rig = HollowHours.Player.CameraRig.Instance;
            if (rig != null) rig.Shake(amplitude, seconds);
        }

        static float Hash(float x)
        {
            float h = Mathf.Sin(x * 12.9898f + 78.233f) * 43758.5453f;
            return h - Mathf.Floor(h);
        }
    }
}
