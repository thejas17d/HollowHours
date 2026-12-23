using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Story
{
    /// <summary>
    /// Client-side staging of the opening in the hub alley (lives in the hub scene, destroyed with it). Reads the server's
    /// beat + elapsed time from StoryDirector and fires each cue once when its time is crossed. A peer that arrives in the
    /// middle of a beat (late join, slow load) skips the cues already past and only takes the beat's state, so nobody gets
    /// a cold open in the middle of the alley.
    /// Props: the phone on the ground (buzzing, readable: IInteractable), the figure with the helmet torch at the end of the
    /// alley, and the story camera (a Cinemachine camera with a higher priority than the player rig's; the rig's brain blends).
    /// </summary>
    public class StoryStage : MonoBehaviour
    {
        public static StoryStage Instance { get; private set; }

        public static void Ensure()
        {
            if (Instance != null) return;
            var go = new GameObject("StoryStage");
            SceneManager.MoveGameObjectToScene(go, SceneManager.GetActiveScene());
            go.AddComponent<StoryStage>();
        }

        /// <summary>SP_0 of the active scene (the alley entrance) and the direction down the alley.</summary>
        public static Vector3 SpawnFrame(out Vector3 forward)
        {
            forward = Vector3.forward;
            var spawns = GameObject.Find("PlayerSpawns");
            var sp = spawns != null ? spawns.transform.Find("SP_0") : null;
            if (sp == null) return Vector3.zero;
            forward = sp.forward; forward.y = 0f;
            forward = forward.sqrMagnitude < 0.01f ? Vector3.forward : forward.normalized;
            return sp.position;
        }

        StoryDirector D => StoryDirector.Instance;
        StoryOverlay O => StoryOverlay.Ensure();

        StoryBeat _beat = StoryBeat.None;
        float _lastT = -1f, _t;
        bool _inputLocked, _hudHidden, _seenLocally;
        Vector3 _origin, _fwd, _right;

        // props
        GameObject _phone;
        Light _phoneLight;
        Renderer _phoneScreen;
        MaterialPropertyBlock _mpb;
        GameObject _watcher;
        HollowHours.Character.HunterVisuals _watcherVis;
        Light _watcherTorch, _watcherBack;
        GameObject _previewLantern, _redLight;
        float _previewAt = -1f, _redAt = -1f;
        float _watcherDistance;

        // camera
        CinemachineCamera _cam;
        Vector3 _camFrom, _camTo, _lookFrom, _lookTo;

        TutorialCoach _coach;

        void Awake()
        {
            Instance = this;
            _origin = SpawnFrame(out _fwd);
            _right = Vector3.Cross(Vector3.up, _fwd);
            _mpb = new MaterialPropertyBlock();
            _coach = new TutorialCoach();
            BuildPhone();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            ReleaseLocks();
            if (_cam != null) Destroy(_cam.gameObject);
            _coach?.Stop();
        }

        void ReleaseLocks()
        {
            if (_inputLocked) { RigLink.InputEnabled = true; _inputLocked = false; }
            if (_hudHidden) { GameHUD.Instance?.SetGameplayVisible(true); _hudHidden = false; }
            StoryState.Cinematic = false;
            StoryState.CoachButton = -1;
        }

        // ================================================================== per frame
        void Update()
        {
            var d = D;
            if (d == null) return;
            var beat = d.Beat.Value;
            float t = d.BeatElapsed;
            if (beat != _beat)
            {
                var prev = _beat;
                _beat = beat;
                // a beat seen from its start plays every cue; one joined in the middle keeps only its state
                _lastT = t < 0.75f ? -1f : t;
                Enter(beat, prev, fresh: t < 0.75f);
            }
            _t = t;
            Tick(beat, t);
            _lastT = t;
            if (_phone != null) AnimatePhone();
            _coach?.Tick(beat);
        }

        bool Cue(float at) => _lastT < at && _t >= at;

        void Enter(StoryBeat b, StoryBeat prev, bool fresh)
        {
            var o = O;
            StoryState.PrologueRunning = b != StoryBeat.None && b != StoryBeat.Done;
            switch (b)
            {
                case StoryBeat.ColdOpen:
                    StoryState.GraceHidden = true;
                    SetCinematic(true);
                    StoryAudio.Cinematic(true);
                    o.Black(1f);
                    o.Letterbox(true);
                    ShowSkip();
                    break;
                case StoryBeat.Wake:
                    StoryState.GraceHidden = true;
                    SetCinematic(true);
                    o.Black(fresh ? 1f : 0f);
                    o.Black(0f, fresh ? 3.2f : 0.5f);
                    o.Letterbox(true);
                    o.HideTitle();
                    ShowSkip();
                    if (fresh) { StartWakeCamera(); TriggerWakeUp(); }
                    else ReleaseCinematicSoon();
                    break;
                case StoryBeat.Explore:
                    if (_cam != null) Destroy(_cam.gameObject);
                    SetCinematic(false);
                    o.Letterbox(false);
                    o.Black(0f, 0.5f);
                    o.SkipControl(null);
                    _coach.Begin(this);
                    break;
                case StoryBeat.Watcher:
                    SetCinematic(false);
                    o.Black(0f, 0.3f);
                    SpawnWatcher();
                    _coach.OfferCrouch();
                    break;
                case StoryBeat.Broadcast:
                    SetCinematic(false);
                    o.Black(0f, 0.3f);
                    HideWatcher();
                    ShowSkip();
                    StoryAudio.Chime();
                    if (D != null) StoryAudio.Duck(StoryDirector.BroadcastSeconds(D.Config), -6f);
                    break;
                case StoryBeat.Done:
                case StoryBeat.None:
                    o.SkipControl(null);
                    o.Letterbox(false);
                    o.Black(0f, 0.6f);
                    o.HideTitle();
                    HideWatcher();
                    HideBroadcastLights();
                    ReleaseLocks();
                    StoryAudio.Cinematic(false);
                    if (prev == StoryBeat.ColdOpen || prev == StoryBeat.Wake) StoryAudio.EndMusic(3f);
                    StoryState.GraceHidden = false;
                    StoryState.PrologueRunning = false;
                    _coach.Stop();
                    o.ClearCoach(); // no prologue lesson outlives the prologue (ux: "move" stayed into the night)
                    if (prev != StoryBeat.None && prev != StoryBeat.Done && prev < StoryBeat.Broadcast)
                        StoryState.GracePulseUntil = Time.unscaledTime + 4f; // skipped before Grace was explained
                    break;
            }
        }

        void Tick(StoryBeat b, float t)
        {
            var o = O;
            var c = D.Config;
            switch (b)
            {
                case StoryBeat.ColdOpen:
                    if (Cue(0.2f)) StoryAudio.Station();
                    if (Cue(1.0f)) o.TitleSmall(StoryLines.ColdStampJP, StoryLines.ColdStampEN, 4.6f);
                    if (Cue(2.6f)) Spoken(StoryLines.StationPA, StoryLines.ColdPA_JP, StoryLines.ColdPA_EN, 4.2f);
                    if (Cue(7.2f)) Spoken(StoryLines.StationPA, StoryLines.ColdPA2_JP, StoryLines.ColdPA2_EN, 1.9f);
                    if (Cue(9.2f)) { o.HideTitle(); StoryAudio.Blackout(); StoryAudio.Hit(); }
                    if (Cue(11.2f))
                    {
                        StoryAudio.OpeningMusic();
                        var ch = Progression.ChapterInfo(1);
                        o.Title(ch.HasValue ? $"第一章　{ch.Value.TitleJP}" : "第一章", ch.HasValue ? $"Chapter One  {ch.Value.TitleEN}" : "Chapter One",
                                $"{StoryLines.ChapterLines[1, 0]}\n<size=24>{StoryLines.ChapterLines[1, 1]}</size>", Mathf.Max(1.5f, c.coldOpen - 11.2f - 0.9f));
                    }
                    break;
                case StoryBeat.Wake:
                    if (Cue(2.2f)) o.Stamp(StoryLines.WakeStampJP, StoryLines.WakeStampEN, 6.2f);
                    if (Cue(4.6f)) o.IdCard(StoryLines.LocalSurvivor(), 5.2f);
                    if (_cam != null) AnimateWakeCamera(t, c);
                    if (Cue(c.wakeHandOver))
                    {
                        StoryAudio.Cinematic(false);
                        StoryAudio.EndMusic(7f); // the score falls away: rain and silence
                        if (_cam != null) Destroy(_cam.gameObject);
                        SetCinematic(false);
                        o.Letterbox(false);
                        o.SkipControl(null);
                    }
                    if (Cue(c.wakeHandOver + 0.8f)) StoryLines.Think(StoryLines.WakeThoughtJP, StoryLines.WakeThoughtEN);
                    break;
                case StoryBeat.Explore:
                    if (Cue(13f) && !D.PhoneRead.Value) StoryLines.Think(StoryLines.QuietThoughtJP, StoryLines.QuietThoughtEN);
                    break;
                case StoryBeat.Watcher:
                    AnimateWatcher(t);
                    if (Cue(1.6f)) { StoryAudio.Soft(); StoryAudio.Danger(0.7f); }
                    if (Cue(10.6f)) StoryLines.Think(StoryLines.WatcherThoughtJP, StoryLines.WatcherThoughtEN);
                    break;
                case StoryBeat.Broadcast:
                    float at = c.broadcastLead;
                    for (int i = 0; i < StoryLines.FirstBroadcast.GetLength(0); i++)
                    {
                        float s = StoryDirector.LineSeconds(i);
                        if (Cue(at))
                        {
                            Subtitles.Say(StoryLines.Broadcast, StoryLines.FirstBroadcast[i, 0], StoryLines.FirstBroadcast[i, 1], s);
                            if (i == 2) ShowPreviewLantern();
                            if (i == 4) ShowRedLight();
                            if (i == StoryLines.FirstBroadcastGraceLine)
                            {
                                StoryState.GraceHidden = false;
                                StoryState.GracePulseUntil = Time.unscaledTime + 5f;
                            }
                        }
                        at += s + StoryDirector.BroadcastGap;
                    }
                    if (Cue(at - 0.2f)) StoryAudio.ChimeDown();
                    AnimateBroadcastLights();
                    if (Cue(at + 1.2f)) StoryLines.Think(StoryLines.AfterBroadcastJP, StoryLines.AfterBroadcastEN, 2.6f);
                    break;
            }
        }

        /// <summary>A voiced line that also has to read over the black (overlay copy; the HUD band is under the black).</summary>
        void Spoken(string speaker, string jp, string en, float seconds)
        {
            Subtitles.Say(speaker, jp, en, seconds);
            O.Line(speaker, jp, en, seconds);
        }

        void ShowSkip()
        {
            var d = D;
            if (d == null || !d.LocalIsHost) { O.SkipControl(null); return; }
            O.SkipControl(() => d.RequestSkip(), StoryDirector.LocalHasSeen
                ? "長押しでスキップ  <size=19>hold to skip the opening</size>"
                : "長押しでスキップ  <size=19>hold to skip</size>");
        }

        void SetCinematic(bool on)
        {
            StoryState.Cinematic = on;
            if (on && !_inputLocked) { RigLink.InputEnabled = false; _inputLocked = true; }
            if (!on && _inputLocked) { RigLink.InputEnabled = true; _inputLocked = false; }
            var hud = GameHUD.Instance;
            if (hud != null)
            {
                if (on && !_hudHidden) { hud.SetGameplayVisible(false); _hudHidden = true; }
                else if (!on && _hudHidden) { hud.SetGameplayVisible(true); _hudHidden = false; }
            }
        }

        void ReleaseCinematicSoon()
        {
            // joined during the wake: no camera move, just hand over
            SetCinematic(false);
            O.Letterbox(false);
        }

        // ================================================================== wake: survivors get up; the story camera rises
        static void TriggerWakeUp()
        {
            foreach (var p in PlayerNetSync.All)
            {
                var v = p != null ? p.Link.Visuals : null;
                var a = v != null ? v.Animator : null;
                if (a == null) continue;
                foreach (var prm in a.parameters)
                    if (prm.name == "WakeUp" && prm.type == AnimatorControllerParameterType.Trigger) { a.SetTrigger("WakeUp"); break; }
            }
        }

        void StartWakeCamera()
        {
            var me = PlayerNetSync.Local;
            if (me == null) return;
            var p = me.transform.position;
            var f = me.transform.forward; f.y = 0f; f = f.sqrMagnitude < 0.01f ? _fwd : f.normalized;
            var r = Vector3.Cross(Vector3.up, f);
            // low by the face on the wet ground, rising to a shoulder view behind the survivor (where the gameplay camera sits)
            _camFrom = p + f * 1.7f + r * 0.9f + Vector3.up * 0.32f;
            _lookFrom = p + Vector3.up * 0.55f + f * 0.2f;
            _camTo = p - f * 2.35f + r * 0.46f + Vector3.up * 1.62f;
            _lookTo = p + f * 6f + Vector3.up * 1.45f;
            var go = new GameObject("StoryCamera");
            SceneManager.MoveGameObjectToScene(go, gameObject.scene);
            _cam = go.AddComponent<CinemachineCamera>();
            _cam.Priority = 100; // over the rig's TPP/FPP (20) and spectate (30)
            var lens = LensSettings.Default; lens.FieldOfView = 44f; lens.NearClipPlane = 0.05f; lens.FarClipPlane = 400f;
            _cam.Lens = lens;
            go.transform.SetPositionAndRotation(_camFrom, Quaternion.LookRotation(_lookFrom - _camFrom));
            NetLog.Event("story", "story camera on (wake)");
        }

        void AnimateWakeCamera(float t, StoryConfig c)
        {
            // hold low (rain on the lens), a slow rise and orbit, then settle on the gameplay framing before handing over
            float u = Mathf.Clamp01((t - 1.2f) / Mathf.Max(1f, c.wakeHandOver - 1.6f));
            float e = u * u * (3f - 2f * u);
            var arc = Vector3.Slerp((_camFrom - _lookFrom).normalized, (_camTo - _lookTo).normalized, e);
            float dist = Mathf.Lerp((_camFrom - _lookFrom).magnitude, (_camTo - _lookTo).magnitude, e);
            var look = Vector3.Lerp(_lookFrom, _lookTo, e);
            var pos = Vector3.Lerp(_lookFrom + arc * dist, _camTo, e * e);
            pos += new Vector3(Mathf.Sin(t * 0.9f), Mathf.Sin(t * 1.3f) * 0.6f, 0f) * 0.012f; // hand-held breath
            _cam.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(look - pos));
            _cam.Lens.FieldOfView = Mathf.Lerp(44f, 52f, e);
        }

        // ================================================================== the phone in the alley
        void BuildPhone()
        {
            var c = StoryDirector.Instance != null ? StoryDirector.Instance.Config : null;
            float dist = c != null ? c.phoneDistance : 6.5f, side = c != null ? c.phoneSide : 0.9f;
            var pos = _origin + _fwd * dist + _right * side;
            if (Physics.Raycast(pos + Vector3.up * 1.5f, Vector3.down, out var hit, 4f, ~0, QueryTriggerInteraction.Ignore)) pos = hit.point;
            _phone = new GameObject("StoryPhone");
            _phone.transform.SetParent(transform, false);
            _phone.transform.SetPositionAndRotation(pos + Vector3.up * 0.006f, Quaternion.LookRotation(Quaternion.AngleAxis(-23f, Vector3.up) * -_fwd));
            var body = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(body.GetComponent<Collider>());
            body.name = "Body"; body.transform.SetParent(_phone.transform, false);
            body.transform.localScale = new Vector3(0.075f, 0.009f, 0.156f);
            body.GetComponent<Renderer>().sharedMaterial = LoopArt.Lacquer;
            var screen = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(screen.GetComponent<Collider>());
            screen.name = "Screen"; screen.transform.SetParent(_phone.transform, false);
            screen.transform.localPosition = Vector3.up * 0.0048f;
            screen.transform.localScale = new Vector3(0.068f, 0.001f, 0.146f);
            _phoneScreen = screen.GetComponent<Renderer>();
            _phoneScreen.sharedMaterial = LoopArt.Paper;
            _phoneScreen.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _phoneLight = new GameObject("Glow").AddComponent<Light>();
            _phoneLight.transform.SetParent(_phone.transform, false);
            _phoneLight.transform.localPosition = Vector3.up * 0.12f;
            _phoneLight.type = LightType.Point; _phoneLight.range = 1.8f; _phoneLight.color = new Color(0.72f, 0.82f, 1f);
            _phoneLight.shadows = LightShadows.None; _phoneLight.intensity = 0f;
            var col = _phone.AddComponent<SphereCollider>(); col.isTrigger = true; col.radius = 0.6f; col.center = Vector3.up * 0.3f;
            _phone.AddComponent<StoryPhone>();
        }

        void AnimatePhone()
        {
            // it lights up and buzzes every 2.6 s (a message that will never send), until someone reads it
            bool read = D != null && D.PhoneRead.Value;
            float k = Time.time % 2.6f;
            float buzz = !read && k < 0.55f ? 1f : 0f;
            float glow = read ? 0.35f : Mathf.Lerp(0.25f, 1f, Mathf.Exp(-k * 1.6f));
            if (D != null && (D.Beat.Value == StoryBeat.ColdOpen)) glow = 0f;
            _phoneLight.intensity = glow * 1.6f;
            var screenCol = new Color(0.5f, 0.62f, 0.85f);
            _mpb.SetColor("_BaseColor", screenCol * 0.2f);
            _mpb.SetColor("_EmissionColor", screenCol * (0.4f + 2.2f * glow));
            _phoneScreen.SetPropertyBlock(_mpb);
            var body = _phone.transform.GetChild(0);
            body.localPosition = buzz > 0 ? new Vector3(Mathf.Sin(Time.time * 90f) * 0.0015f, 0f, 0f) : Vector3.zero;
            if (!read && k < Time.deltaTime * 1.01f && D != null && D.Beat.Value >= StoryBeat.Wake) StoryAudio.PhoneBuzz(_phone.transform.position);
        }

        /// <summary>The local player picked up the phone.</summary>
        public void ReadPhone()
        {
            O.Phone("17:42", 6.5f);
            _coach?.Done("interact");
            Invoke(nameof(PhoneThought), 2.4f);
            D?.ReportPhoneRead();
            NetLog.Event("story", "local player reads the phone");
        }

        void PhoneThought() => StoryLines.Think(StoryLines.PhoneThoughtJP, StoryLines.PhoneThoughtEN, 3.4f);

        public Vector3 PhonePosition => _phone != null ? _phone.transform.position : _origin;

        // ================================================================== the figure at the end of the alley
        void SpawnWatcher()
        {
            if (_watcher != null) return;
            var c = D.Config;
            // as far down the alley as it stays straight and open (raycast at chest height), 18..max m from the entrance
            float max = c.watcherMaxDistance;
            float reach = max;
            // the same answer on every peer: ignore survivors standing in the alley (PLAYTEST: host 20 m, client 14 m)
            var hits = Physics.RaycastAll(_origin + Vector3.up * 1.4f, _fwd, max + 3f, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits)
            {
                if (h.collider is CharacterController || h.collider.GetComponentInParent<PlayerNetSync>() != null) continue;
                reach = h.distance - 2.5f; break;
            }
            _watcherDistance = Mathf.Clamp(reach, Mathf.Min(14f, max), max); // PLAYTEST: at 30 m the figure was a speck
            var pos = _origin + _fwd * _watcherDistance;
            if (Physics.Raycast(pos + Vector3.up * 2f, Vector3.down, out var g, 5f, ~0, QueryTriggerInteraction.Ignore)) pos = g.point;
            var rot = Quaternion.LookRotation(-_fwd);
            if (c.watcherPrefab != null)
            {
                _watcher = Instantiate(c.watcherPrefab, pos, rot);
                SceneManager.MoveGameObjectToScene(_watcher, gameObject.scene);
                foreach (var col in _watcher.GetComponentsInChildren<Collider>(true)) col.enabled = false;
                _watcherVis = _watcher.GetComponent<HollowHours.Character.HunterVisuals>();
                _watcherTorch = _watcherVis != null ? _watcherVis.Torch : _watcher.GetComponentInChildren<Light>(true);
                if (_watcherVis != null) { _watcherVis.SetMotion(0f, false, true); _watcherVis.SetTorch(false); }
            }
            else
            {
                // no model in this build: a torch alone, at head height
                _watcher = new GameObject("Watcher");
                _watcher.transform.SetParent(transform, false);
                _watcher.transform.SetPositionAndRotation(pos + Vector3.up * 1.85f, rot);
                _watcherTorch = _watcher.AddComponent<Light>();
                _watcherTorch.type = LightType.Spot; _watcherTorch.spotAngle = 40f; _watcherTorch.range = 26f;
                _watcherTorch.color = new Color(1f, 0.95f, 0.85f); _watcherTorch.shadows = LightShadows.None;
            }
            // a cold light further down the alley behind it: the figure reads as a silhouette before the torch comes on
            _watcherBack = new GameObject("WatcherBacklight").AddComponent<Light>();
            _watcherBack.transform.SetParent(transform, false);
            _watcherBack.transform.position = pos + _fwd * 3f + Vector3.up * 2.2f;
            _watcherBack.type = LightType.Point; _watcherBack.range = 8f; _watcherBack.color = new Color(0.62f, 0.72f, 0.95f);
            _watcherBack.shadows = LightShadows.None; _watcherBack.intensity = 0f;
            NetLog.Event("story", $"watcher at {_watcherDistance:F1} m (model={(c.watcherPrefab != null)})");
        }

        void AnimateWatcher(float t)
        {
            if (_watcher == null) return;
            // 0-1.6 dark (only a shape), torch stutters on, holds on the survivors, sweeps once, clicks off at 9 s; gone at 9.4
            bool on = t > 1.6f && t < 9f && !(t > 1.75f && t < 1.95f) && !(t > 2.1f && t < 2.2f);
            if (_watcherVis != null) _watcherVis.SetTorch(on, 1f);
            else if (_watcherTorch != null) { _watcherTorch.enabled = on; _watcherTorch.intensity = 18f; }
            float sweep = t < 5f ? 0f : Mathf.Sin((t - 5f) * 1.1f) * 14f;
            var me = PlayerNetSync.Local;
            var target = me != null ? me.transform.position + Vector3.up * 1.2f : _origin;
            var flat = target - _watcher.transform.position; flat.y = 0f;
            if (flat.sqrMagnitude > 0.1f) _watcher.transform.rotation = Quaternion.LookRotation(Quaternion.AngleAxis(sweep, Vector3.up) * flat.normalized);
            if (_watcherVis != null) _watcherVis.SetMotion(0f, false, t > 5f && t < 9f, 0f);
            if (Cue(1.6f) || Cue(2.2f)) StoryAudio.TorchClick(_watcher.transform.position);
            if (Cue(9f)) StoryAudio.TorchClick(_watcher.transform.position);
            if (_watcherBack != null) _watcherBack.intensity = t < 0.8f ? t / 0.8f * 3.2f : t < 9f ? 3.2f : 0f;
            if (Cue(9.4f)) HideWatcher();
        }

        void HideWatcher()
        {
            if (_watcher == null) return;
            Destroy(_watcher);
            if (_watcherBack != null) Destroy(_watcherBack.gameObject);
            _watcher = null; _watcherVis = null; _watcherTorch = null; _watcherBack = null;
        }

        // ================================================================== broadcast: the city answers the voice
        /// <summary>Where a Lantern would hang (HubLanterns slots 8/15/22/29 m in, right facade, 2.9 m up): the first slot at least
        /// 4 m ahead of the local player, so the light comes on in front of them (PLAYTEST: slot 0 was often behind the camera).</summary>
        Vector3 FirstLanternPoint()
        {
            float d = 8f;
            var me = PlayerNetSync.Local;
            float mine = me != null ? Vector3.Dot(me.transform.position - _origin, _fwd) : 0f;
            foreach (var s in new[] { 8f, 15f, 22f, 29f }) { d = s; if (s >= mine + 4f) break; }
            var basePos = _origin + _fwd * d;
            float offset = 1.5f;
            if (Physics.Raycast(basePos + Vector3.up * 2.9f, _right, out var hit, 6f, ~0, QueryTriggerInteraction.Ignore))
                offset = Mathf.Clamp(hit.distance - 0.65f, 0.6f, 2.2f);
            return basePos + _right * offset + Vector3.up * 2.48f;
        }

        void ShowPreviewLantern()
        {
            if (_previewLantern != null) return;
            _previewLantern = new GameObject("FirstLight");
            _previewLantern.transform.SetParent(transform, false);
            _previewLantern.transform.position = FirstLanternPoint();
            var l = _previewLantern.AddComponent<Light>();
            l.type = LightType.Point; l.range = 7.5f; l.color = new Color(1f, 0.78f, 0.52f); l.shadows = LightShadows.None; l.intensity = 0f;
            if (LoopArt.Glow != null)
            {
                var halo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(halo.GetComponent<Collider>());
                halo.transform.SetParent(_previewLantern.transform, false);
                halo.transform.localScale = new Vector3(1.2f, 1.4f, 1.2f);
                halo.GetComponent<Renderer>().sharedMaterial = LoopArt.Glow;
                halo.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                halo.SetActive(false);
            }
            _previewAt = Time.time;
            StoryAudio.Reveal();
            NetLog.Event("story", "broadcast: the first light comes on");
        }

        void ShowRedLight()
        {
            if (_redLight != null) return;
            _redLight = new GameObject("RedLight");
            _redLight.transform.SetParent(transform, false);
            var me = PlayerNetSync.Local;
            float mine = me != null ? Mathf.Max(0f, Vector3.Dot(me.transform.position - _origin, _fwd)) : 0f;
            _redLight.transform.position = _origin + _fwd * Mathf.Min(mine + 16f, 30f) + Vector3.up * 2.6f;
            var l = _redLight.AddComponent<Light>();
            l.type = LightType.Point; l.range = 13f; l.color = new Color(1f, 0.08f, 0.06f); l.shadows = LightShadows.None; l.intensity = 0f;
            _redAt = Time.time;
        }

        void AnimateBroadcastLights()
        {
            if (_previewLantern != null)
            {
                // a flicker, then it holds: the first Lantern of the night
                float u = Time.time - _previewAt;
                bool on = u > 0.5f && !(u > 0.7f && u < 0.85f) && !(u > 1.1f && u < 1.2f);
                float k = on ? Mathf.Clamp01((u - 0.5f) / 1.2f) * (0.9f + 0.1f * Mathf.Sin(Time.time * 7f)) : 0f;
                var l = _previewLantern.GetComponent<Light>();
                if (l != null) l.intensity = 3.4f * k;
                if (_previewLantern.transform.childCount > 0) _previewLantern.transform.GetChild(0).gameObject.SetActive(on);
            }
            if (_redLight != null)
            {
                // a slow red pulse far down the alley, then gone
                float u = Time.time - _redAt;
                var l = _redLight.GetComponent<Light>();
                if (l != null) l.intensity = u < 6f ? 14f * Mathf.Clamp01(u / 0.6f) * (0.75f + 0.25f * Mathf.Sin(u * 3.1f)) * Mathf.Clamp01((6f - u) / 1.5f) : 0f;
                if (u > 6.5f) { Destroy(_redLight); _redLight = null; }
            }
        }

        void HideBroadcastLights()
        {
            if (_previewLantern != null) Destroy(_previewLantern);
            if (_redLight != null) Destroy(_redLight);
            _previewLantern = _redLight = null;
        }

        /// <summary>Distance of the local player from the watcher's line of light (for the crouch lesson).</summary>
        public bool WatcherActive => _watcher != null;
    }

    /// <summary>The phone on the ground: the first thing a new player uses (teaches the action button).</summary>
    public class StoryPhone : MonoBehaviour, IInteractable
    {
        public string Prompt => StoryLines.PhonePromptEN;
        public string PromptJP => StoryLines.PhonePromptJP;
        public Transform InteractPoint => transform;
        public float HoldSeconds => 0f;
        public InteractAnim Anim => InteractAnim.PickUp;

        public bool CanInteract(GameObject who)
        {
            var d = StoryDirector.Instance;
            return d != null && d.Beat.Value >= StoryBeat.Explore && !(StoryOverlay.Instance != null && StoryOverlay.Instance.PhoneOpen);
        }

        public void Interact(GameObject who) => StoryStage.Instance?.ReadPhone();
        public void OnHold(GameObject who, bool holding) { }
    }
}
