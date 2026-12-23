// Hollow Hours — audio director (owner: audio).
// Bootstraps itself (no scene/prefab edits anywhere): creates one DontDestroyOnLoad object after the first scene loads,
// loads Resources/HH_Audio (AudioLibrary), applies bus volumes to Audio/HH_Mixer.mixer, picks the ambience profile from
// the loaded scene names, routes every other AudioSource that has no mixer group into SFX, attaches FootstepAudio to
// every PlayerMotor and HunterAudio to every hunter, voices Subtitles lines, runs the adaptive score, plays gameplay
// stingers, trial hooks and UI sounds. Public static API for other owners at the bottom (all null-safe).
using System.Collections.Generic;
using HollowHours.AI;
using HollowHours.Core;
using HollowHours.Player;
using HollowHours.UI;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

namespace HollowHours.Audio
{
    [DefaultExecutionOrder(-90)]
    public class AudioDirector : MonoBehaviour
    {
        public static AudioDirector Instance { get; private set; }
        /// <summary>Raised after the ambience profile changes (new scene).</summary>
        public static event System.Action<AmbienceProfile> ProfileChanged;

        public const int PoolSize = 20;
        static readonly string[] BusNames = { "Master", "Music", "SFX", "Ambience", "Voice", "UI" };
        static readonly string[] BusParams = { "MasterVol", "MusicVol", "SFXVol", "AmbienceVol", "VoiceVol", "UIVol" };

        public AudioLibrary Library { get; private set; }
        public AmbienceProfile Profile { get; private set; }
        public AudioListener Listener { get; private set; }
        /// <summary>Listener position (or the origin if there is no listener yet).</summary>
        public Vector3 ListenerPos => Listener != null ? Listener.transform.position : Vector3.zero;
        public Transform ListenerTransform => Listener != null ? Listener.transform : null;
        public AmbiencePlayer Ambience { get; private set; }
        public bool HasMixer => _groups[2] != null;

        readonly AudioMixerGroup[] _groups = new AudioMixerGroup[6];
        AudioSource[] _pool;
        float[] _poolStart;
        int _poolNext;
        AudioSource _music;
        float _musicTarget, _musicVol;
        float _listenerTimer, _routeTimer, _motorTimer;
        float _cutoffSfx = 22000f, _cutoffAmb = 22000f, _cutoffTarget = 22000f;
        VoicePlayer _voice;
        GameplayAudio _gameplay;
        UISounds _ui;
        ScorePlayer _score;
        TrialAudioHooks _hooks;
        string _musicOverride; float _musicOverrideFade = 2f; bool _hasOverride;
        string _profileMusic; float _profileMusicVol;
        // world dips: timed duck (story beats), pause-menu muffle, cinematic
        float _duckUntil, _duckDb, _duckNow, _pauseAmt, _cineAmt;
        bool _paused, _cinematic;
        readonly float[] _lastDb = { 999f, 999f, 999f, 999f, 999f, 999f };
        readonly HashSet<AudioSource> _routed = new HashSet<AudioSource>();
        static readonly Dictionary<long, AnimationCurve> Curves = new Dictionary<long, AnimationCurve>();

        // ------------------------------------------------------------------ bootstrap
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (Instance != null || !Application.isPlaying) return;
            if (Application.isBatchMode && SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return; // headless server / smoke tests
            var go = new GameObject("AudioDirector");
            DontDestroyOnLoad(go);
            go.AddComponent<AudioDirector>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            Library = Resources.Load<AudioLibrary>(AudioLibrary.ResourcePath);
            if (Library == null) Debug.LogWarning("[Audio] Resources/HH_Audio missing — run HollowHours.EditorTools.AudioBuilder.BuildAll(). Audio director runs silent.");
            ResolveGroups();
            _pool = new AudioSource[PoolSize];
            _poolStart = new float[PoolSize];
            for (int i = 0; i < PoolSize; i++)
            {
                var g = new GameObject("Voice" + i);
                g.transform.SetParent(transform, false);
                var s = g.AddComponent<AudioSource>();
                s.playOnAwake = false; s.dopplerLevel = 0f;
                _pool[i] = s;
                _routed.Add(s);
            }
            _music = MakeSource("Music", AudioBus.Music, true);
            _music.priority = 16;
            Ambience = new AmbiencePlayer(this);
            _voice = new VoicePlayer(this);
            _gameplay = new GameplayAudio(this);
            _ui = new UISounds(this);
            _score = new ScorePlayer(this);
            _hooks = new TrialAudioHooks(this);
            PauseMenuEvents.MenuToggled += OnPauseMenu;

            SceneManager.activeSceneChanged += OnActiveSceneChanged;
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            AudioPrefs.Changed += ApplyVolumes;
            ApplyVolumes();
            ChooseProfile();
        }

        void OnDestroy()
        {
            if (Instance != this) return;
            SceneManager.activeSceneChanged -= OnActiveSceneChanged;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            AudioPrefs.Changed -= ApplyVolumes;
            PauseMenuEvents.MenuToggled -= OnPauseMenu;
            _voice?.Dispose(); _gameplay?.Dispose(); _ui?.Dispose(); _hooks?.Dispose();
            Instance = null;
        }

        void ResolveGroups()
        {
            var mixer = Library != null ? Library.mixer : null;
            if (mixer == null) return;
            for (int i = 0; i < BusNames.Length; i++)
            {
                var found = mixer.FindMatchingGroups(i == 0 ? "Master" : "Master/" + BusNames[i]);
                _groups[i] = found != null && found.Length > 0 ? found[0] : null;
            }
        }

        public AudioMixerGroup Group(AudioBus bus) => _groups[(int)bus];

        /// <summary>Linear bus gain used when there is no mixer (the code applies the bus volumes itself).</summary>
        public float FallbackGain(AudioBus bus) => HasMixer ? 1f : AudioPrefs.Get(bus) * Mathf.Pow(10f, DipDb(bus) / 20f);

        /// <summary>Extra attenuation (dB, ≤ 0) of a bus from the timed duck, the pause muffle and cinematic mode.</summary>
        float DipDb(AudioBus bus)
        {
            switch (bus)
            {
                case AudioBus.SFX: return _duckNow - 4f * _pauseAmt;
                case AudioBus.Ambience: return _duckNow - 5f * _pauseAmt - 4f * _cineAmt;
                case AudioBus.Music: return _duckNow * 0.5f;
                default: return 0f;
            }
        }

        void ApplyVolumes() { for (int i = 0; i < _lastDb.Length; i++) _lastDb[i] = 999f; PushVolumes(); }

        void PushVolumes()
        {
            var mixer = Library != null ? Library.mixer : null;
            if (mixer == null) return;
            for (int i = 1; i < BusParams.Length; i++)
            {
                float db = Mathf.Max(-80f, AudioPrefs.ToDb(AudioPrefs.Get((AudioBus)i)) + DipDb((AudioBus)i));
                if (Mathf.Abs(db - _lastDb[i]) < 0.05f) continue;
                _lastDb[i] = db;
                mixer.SetFloat(BusParams[i], db);
            }
        }

        void OnPauseMenu(bool open) { _paused = open; }

        // ------------------------------------------------------------------ scenes / profiles
        void OnActiveSceneChanged(Scene a, Scene b) => ChooseProfile();
        void OnSceneLoaded(Scene s, LoadSceneMode m) { ChooseProfile(); Ambience.Rescan(); SurfaceResolver.ClearCache(); }
        void OnSceneUnloaded(Scene s) { ChooseProfile(); Ambience.Rescan(); SurfaceResolver.ClearCache(); }

        void ChooseProfile()
        {
            if (Library == null) return;
            AmbienceProfile best = null;
            var active = SceneManager.GetActiveScene();
            best = BestFor(active.name);
            if (best == null)
            {
                int bestPri = int.MinValue;
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var p = BestFor(SceneManager.GetSceneAt(i).name);
                    if (p != null && p.priority > bestPri) { best = p; bestPri = p.priority; }
                }
            }
            if (best == null) best = Library.fallbackProfile;
            if (best == Profile) return;
            Profile = best;
            Ambience.SetProfile(best);
            _score.SetProfile(best);
            _hooks.OnSceneChanged();
            _profileMusic = best != null ? best.music : null;
            _profileMusicVol = best != null ? best.musicVolume : 0f;
            if (!_hasOverride) SetMusic(_profileMusic, _profileMusicVol);
            ApplyReverb(best);
            ProfileChanged?.Invoke(best);
        }

        AmbienceProfile BestFor(string sceneName)
        {
            AmbienceProfile best = null;
            foreach (var p in Library.profiles)
                if (p != null && p.Matches(sceneName) && (best == null || p.priority > best.priority)) best = p;
            return best;
        }

        void ApplyReverb(AmbienceProfile p)
        {
            var mixer = Library != null ? Library.mixer : null;
            if (mixer == null) return;
            mixer.SetFloat("ReverbSend", p != null ? p.reverbSendDb : -80f);
            mixer.SetFloat("ReverbDecay", p != null ? Mathf.Clamp(p.reverbDecay, 0.1f, 20f) : 1f);
            mixer.SetFloat("ReverbRoom", p != null ? Mathf.Clamp(p.reverbRoom, -10000f, 0f) : -10000f);
        }

        void SetMusic(string bankId, float volume)
        {
            var bank = Library != null ? Library.Bank(bankId) : null;
            var clip = bank?.Pick();
            if (clip == null) { _musicTarget = 0f; return; }
            if (_music.clip != clip)
            {
                if (_music.clip != null && _musicVol > 0.02f) { _pendingMusic = clip; _pendingMusicVol = volume * bank.volume; _musicTarget = 0f; return; }
                _music.clip = clip; _music.loop = true; _musicVol = 0f; _music.volume = 0f; _music.Play();
            }
            _pendingMusic = null;
            _musicTarget = volume * bank.volume;
        }
        AudioClip _pendingMusic; float _pendingMusicVol;

        // ------------------------------------------------------------------ per frame
        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            _listenerTimer -= dt;
            if (Listener == null || !Listener.isActiveAndEnabled || _listenerTimer <= 0f)
            {
                if (Listener == null || !Listener.isActiveAndEnabled) Listener = FindListener();
                _listenerTimer = 0.5f;
            }
            _routeTimer -= dt;
            if (_routeTimer <= 0f) { _routeTimer = 2f; RouteForeignSources(); }
            _motorTimer -= dt;
            if (_motorTimer <= 0f) { _motorTimer = 1f; AttachFootsteps(); AttachHunters(); }

            float fadeRate = _hasOverride || _pendingMusic != null ? 1f / Mathf.Max(0.1f, _musicOverrideFade) : 0f;
            float up = Mathf.Max(0.15f, fadeRate), down = Mathf.Max(0.35f, fadeRate);
            _musicVol = Mathf.MoveTowards(_musicVol, _musicTarget, dt * (_musicTarget > _musicVol ? up : down));
            if (_music.clip != null)
            {
                _music.volume = _musicVol * FallbackGain(AudioBus.Music);
                if (_musicVol <= 0f && _musicTarget <= 0f && _music.isPlaying)
                {
                    _music.Stop(); _music.clip = null;
                    if (_pendingMusic != null)
                    {
                        _music.clip = _pendingMusic; _music.loop = true; _music.volume = 0f; _music.Play();
                        _musicTarget = _pendingMusicVol; _pendingMusic = null;
                    }
                }
            }

            // world dips (timed duck for story beats, pause muffle, cinematic)
            float now = Time.unscaledTime;
            float duckTarget = now < _duckUntil ? _duckDb : 0f;
            _duckNow = Mathf.MoveTowards(_duckNow, duckTarget, dt * (duckTarget < _duckNow ? 30f : 8f));
            _pauseAmt = Mathf.MoveTowards(_pauseAmt, _paused ? 1f : 0f, dt * 4f);
            _cineAmt = Mathf.MoveTowards(_cineAmt, _cinematic ? 1f : 0f, dt * 1.5f);
            PushVolumes();

            // downed / dead muffling of the world (mixer low-pass on SFX + Ambience); the pause menu muffles lightly
            _cutoffTarget = Mathf.Min(_gameplay.WorldCutoff, Mathf.Lerp(22000f, 3200f, _pauseAmt));
            _cutoffSfx = Mathf.Lerp(_cutoffSfx, _cutoffTarget, 1f - Mathf.Exp(-3f * dt));
            _cutoffAmb = Mathf.Lerp(_cutoffAmb, _cutoffTarget * 0.8f, 1f - Mathf.Exp(-3f * dt));
            var mixer = Library != null ? Library.mixer : null;
            if (mixer != null)
            {
                mixer.SetFloat("SFXCutoff", Mathf.Clamp(_cutoffSfx, 200f, 22000f));
                mixer.SetFloat("AmbCutoff", Mathf.Clamp(_cutoffAmb, 200f, 22000f));
            }

            Ambience.Tick(dt, _voice.Speaking);
            _voice.Tick(dt);
            _gameplay.Tick(dt);
            _ui.Tick(dt);
            _score.Cinematic = _cinematic;
            _score.Tick(dt);
        }

        /// <summary>The music bank forced by MusicOverride (null = the scene's own music).</summary>
        public string MusicOverrideId => _hasOverride ? _musicOverride : null;

        /// <summary>The adaptive score (danger value, push).</summary>
        public ScorePlayer Score => _score;

        static AudioListener FindListener()
        {
            var main = Camera.main;
            if (main != null)
            {
                var l = main.GetComponent<AudioListener>();
                if (l != null && l.isActiveAndEnabled) return l;
            }
            foreach (var l in FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
                if (l.isActiveAndEnabled) return l;
            return null;
        }

        /// <summary>Other owners' sources (train, trial props) have no mixer group: put them on SFX so bus volume,
        /// downed muffling and the reverb send apply to them too.</summary>
        void RouteForeignSources()
        {
            var sfx = Group(AudioBus.SFX);
            if (sfx == null) return;
            foreach (var s in FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
            {
                if (s.outputAudioMixerGroup != null) continue;
                if (s.transform.IsChildOf(transform)) continue;
                s.outputAudioMixerGroup = sfx;
            }
        }

        void AttachFootsteps()
        {
            foreach (var m in FindObjectsByType<PlayerMotor>(FindObjectsSortMode.None))
                if (m.GetComponent<FootstepAudio>() == null) m.gameObject.AddComponent<FootstepAudio>();
        }

        void AttachHunters()
        {
            foreach (var h in HunterAI.All)
                if (h != null && h.GetComponent<HunterAudio>() == null) h.gameObject.AddComponent<HunterAudio>();
        }

        // ------------------------------------------------------------------ sources
        public AudioSource MakeSource(string name, AudioBus bus, bool twoD, Transform parent = null)
        {
            var g = new GameObject(name);
            g.transform.SetParent(parent != null ? parent : transform, false);
            var s = g.AddComponent<AudioSource>();
            s.playOnAwake = false; s.dopplerLevel = 0f;
            s.spatialBlend = twoD ? 0f : 1f;
            s.outputAudioMixerGroup = Group(bus);
            _routed.Add(s);
            return s;
        }

        /// <summary>Phone/headphone-friendly 3D settings: inverse-distance fall-off that reaches exactly 0 at maxDistance
        /// (custom curve, so far sources stop costing voices), no doppler, a little spread near the listener so close
        /// sounds don't hard-pan into one earbud.</summary>
        public static void Configure3D(AudioSource s, float minDistance, float maxDistance, float spatial = 1f, float spread = 50f)
        {
            s.spatialBlend = spatial;
            s.dopplerLevel = 0f;
            s.spread = spread;
            s.minDistance = Mathf.Max(0.1f, minDistance);
            s.maxDistance = Mathf.Max(s.minDistance + 0.5f, maxDistance);
            s.rolloffMode = AudioRolloffMode.Custom;
            s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, Rolloff(s.minDistance, s.maxDistance));
        }

        static AnimationCurve Rolloff(float min, float max)
        {
            long key = ((long)Mathf.RoundToInt(min * 100f) << 32) | (uint)Mathf.RoundToInt(max * 100f);
            if (Curves.TryGetValue(key, out var c)) return c;
            var keys = new List<Keyframe>();
            const int N = 14;
            for (int i = 0; i <= N; i++)
            {
                float x = i / (float)N;                // 0..1 of maxDistance
                float d = Mathf.Max(x * max, 0.0001f);
                float inv = d <= min ? 1f : min / d;   // inverse distance (-6 dB per doubling)
                float edge = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.65f, 1f, x));
                keys.Add(new Keyframe(x, inv * edge));
            }
            c = new AnimationCurve(keys.ToArray());
            for (int i = 0; i < c.length; i++) c.SmoothTangents(i, 0f);
            Curves[key] = c;
            return c;
        }

        AudioSource TakeVoice(int priority)
        {
            for (int k = 0; k < PoolSize; k++)
            {
                int i = (_poolNext + k) % PoolSize;
                if (!_pool[i].isPlaying) { _poolNext = (i + 1) % PoolSize; return _pool[i]; }
            }
            // steal the oldest voice of equal or lower importance
            int best = -1; float oldest = float.MaxValue;
            for (int i = 0; i < PoolSize; i++)
                if (_pool[i].priority >= priority && _poolStart[i] < oldest) { oldest = _poolStart[i]; best = i; }
            if (best < 0) return null;
            _pool[best].Stop();
            return _pool[best];
        }

        /// <summary>Play a clip through the pool. spatial 0 = 2D (pan applies), 1 = 3D at 'pos'.</summary>
        public AudioSource PlayClip(AudioClip clip, AudioBus bus, Vector3 pos, float volume, float pitch, float spatial,
                                    float minDistance = 1.5f, float maxDistance = 30f, float pan = 0f, int priority = 128, float delay = 0f)
        {
            if (clip == null || volume <= 0.0005f) return null;
            if (spatial > 0.5f && Listener != null && (pos - ListenerPos).sqrMagnitude > maxDistance * maxDistance) return null;
            var s = TakeVoice(priority);
            if (s == null) return null;
            int i = System.Array.IndexOf(_pool, s);
            _poolStart[i] = Time.unscaledTime;
            s.transform.position = pos;
            s.clip = clip;
            s.outputAudioMixerGroup = Group(bus);
            s.volume = Mathf.Clamp01(volume * FallbackGain(bus));
            s.pitch = pitch;
            s.priority = priority;
            s.panStereo = spatial < 0.5f ? Mathf.Clamp(pan, -1f, 1f) : 0f;
            s.loop = false;
            Configure3D(s, minDistance, maxDistance, spatial, spatial > 0.5f ? 40f : 0f);
            if (delay > 0f) s.PlayDelayed(delay); else s.Play();
            return s;
        }

        // ------------------------------------------------------------------ public API (other owners may call these)
        /// <summary>Play a random variation of bank 'id' at a world position (3D).</summary>
        public static AudioSource Play(string id, Vector3 position, float volume = 1f, float minDistance = 1.5f, float maxDistance = 30f)
        {
            var d = Instance; var b = d != null && d.Library != null ? d.Library.Bank(id) : null;
            if (b == null) return null;
            return d.PlayClip(b.Pick(), b.bus, position, volume * b.volume, Random.Range(b.pitch.x, b.pitch.y), 1f, minDistance, maxDistance);
        }

        /// <summary>Play a random variation of bank 'id' without position (2D), optional stereo pan.</summary>
        public static AudioSource Play2D(string id, float volume = 1f, float pan = 0f, float pitchMul = 1f)
        {
            var d = Instance; var b = d != null && d.Library != null ? d.Library.Bank(id) : null;
            if (b == null) return null;
            return d.PlayClip(b.Pick(), b.bus, d.ListenerPos, volume * b.volume, Random.Range(b.pitch.x, b.pitch.y) * pitchMul, 0f, pan: pan, priority: 96);
        }

        /// <summary>A footstep for anything that walks but isn't a PlayerMotor (e.g. the Car Park hunter).
        /// surface: asphalt, puddle, concrete, metal, train, wood, tatami (null = the scene default). intensity 0..1.</summary>
        public static void Footstep(Vector3 position, float intensity, string surface = null, Collider ground = null)
        {
            var d = Instance; if (d == null) return;
            FootstepAudio.PlayStep(d, position, intensity, surface ?? SurfaceResolver.Resolve(ground, position), false, false);
        }

        public static bool Exists(string id) => Instance != null && Instance.Library != null && Instance.Library.Bank(id) != null;

        /// <summary>A delayed 3D one-shot of bank 'id' (e.g. a whoosh that must land with an animation).</summary>
        public AudioSource PlayBankDelayed(string id, Vector3 position, float volume, float minDistance, float maxDistance, float delay)
        {
            var b = Library != null ? Library.Bank(id) : null;
            if (b == null) return null;
            return PlayClip(b.Pick(), b.bus, position, volume * b.volume, Random.Range(b.pitch.x, b.pitch.y), 1f, minDistance, maxDistance, delay: delay);
        }

        /// <summary>A stinger (2D, high priority, on the bank's bus — Music for st_*). Story beats: st_story_reveal,
        /// st_story_hit, st_story_soft; also st_lantern_lit, st_hunter_spotted, st_trial_start/clear/fail…</summary>
        public static AudioSource Sting(string id, float volume = 1f)
        {
            var d = Instance; var b = d != null && d.Library != null ? d.Library.Bank(id) : null;
            if (b == null) return null;
            return d.PlayClip(b.Pick(), b.bus, d.ListenerPos, volume * b.volume, Random.Range(b.pitch.x, b.pitch.y), 0f, priority: 8);
        }

        /// <summary>Replace the scene's music with bank 'bankId' (cross-fade over fadeSeconds) until ClearMusicOverride.
        /// bankId null/empty = silence (the scene music fades out).</summary>
        public static void MusicOverride(string bankId, float fadeSeconds = 2f, float volume = 0.8f)
        {
            var d = Instance; if (d == null) return;
            d._hasOverride = true; d._musicOverride = bankId; d._musicOverrideFade = Mathf.Max(0.05f, fadeSeconds);
            d.SetMusic(bankId, volume);
        }

        /// <summary>Back to the scene profile's music.</summary>
        public static void ClearMusicOverride(float fadeSeconds = 2f)
        {
            var d = Instance; if (d == null) return;
            d._hasOverride = false; d._musicOverride = null; d._musicOverrideFade = Mathf.Max(0.05f, fadeSeconds);
            d.SetMusic(d._profileMusic, d._profileMusicVol);
        }

        /// <summary>Pull the world (SFX, ambience; music half as much) down by 'db' for 'seconds' (fast in, smooth out).</summary>
        public static void Duck(float seconds, float db = -8f)
        {
            var d = Instance; if (d == null) return;
            d._duckUntil = Mathf.Max(d._duckUntil, Time.unscaledTime + Mathf.Max(0f, seconds));
            d._duckDb = Mathf.Min(0f, db);
        }

        /// <summary>Cinematic mode (cutscenes, the opening): quieter ambience, no score pulse / chase layers.</summary>
        public static void SetCinematic(bool on) { var d = Instance; if (d != null) d._cinematic = on; }

        /// <summary>Raise the score's danger for a moment (0..1, decays by itself) — e.g. a scripted scare.</summary>
        public static void PushDanger(float amount) { var d = Instance; if (d != null) d._score.Push = Mathf.Max(d._score.Push, Mathf.Clamp01(amount)); }

        /// <summary>Movement foley played from the same frame as a haptic: kind = jump, land, land_heavy, vault, slide,
        /// stumble, grab, bodyfall. intensity 0..1. Your own player's foley is centred like your footsteps.</summary>
        public static void Foley(string kind, Vector3 position, float intensity = 0.7f, bool local = true)
        {
            var d = Instance; if (d == null || d.Library == null || string.IsNullOrEmpty(kind)) return;
            var b = d.Library.Bank(kind) ?? d.Library.Bank("land");
            if (b == null) return;
            float spatial = local ? (GameSettings.Camera == CameraMode.FirstPerson ? 0.25f : 0.6f) : 1f;
            d.PlayClip(b.Pick(), AudioBus.SFX, position, b.volume * Mathf.Lerp(0.45f, 1f, Mathf.Clamp01(intensity)), Random.Range(b.pitch.x, b.pitch.y),
                       spatial, local ? 4.5f : 1.5f, 25f, priority: local ? 80 : 120);
        }
    }
}
