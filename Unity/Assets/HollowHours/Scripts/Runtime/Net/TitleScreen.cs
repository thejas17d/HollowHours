using System;
using System.Collections;
using System.Collections.Generic;
using HollowHours.Character;
using HollowHours.Core;
using HollowHours.Game;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace HollowHours.Net
{
    /// <summary>
    /// Title scene: cinematic title over the rainy alley (loaded additively, slow camera drift), then
    /// Play Solo / Host / Join (room code or IP) / Survivor / Settings / Credits, and the lobby
    /// (players, ready, host picks the destination and starts). Built in code; Systems is created here once.
    /// </summary>
    public class TitleScreen : MonoBehaviour
    {
        public GameObject systemsPrefab;
        public Camera titleCamera;
        public string backdropScene = SceneFlow.Alley;
        [TextArea(4, 30)] public string creditsText = "";
        public string versionText = "M1+M2 dev build";

        static bool _argsConsumed;
        /// <summary>True while the Title loads its additive backdrop: gameplay-scene bootstraps in it must stay inert (REVIEW R1).</summary>
        public static bool LoadingBackdrop { get; private set; }

        /// <summary>REVIEW R1: is <paramref name="s"/> a scene that only decorates the Title (loaded additively, not active)?
        /// Gameplay bootstraps (SceneNet, DevAutoStart) call this before doing anything.</summary>
        public static bool IsBackdrop(Scene s)
        {
            if (!s.IsValid()) return false;
            if (_backdrop.IsValid() && s == _backdrop) return true;
            // during the additive load (Awake/Start run before the coroutine resumes): only while no session is running,
            // so a gameplay scene loaded by NGO is never mistaken for the backdrop
            var nm = NetworkManager.Singleton;
            return LoadingBackdrop && (nm == null || !nm.IsListening) && s.name == _backdropName && s != SceneManager.GetActiveScene();
        }

        static Scene _backdrop;
        static string _backdropName = "";

        Canvas _canvas;
        RectTransform _left, _right;
        HText _status;
        readonly Dictionary<string, RectTransform> _panels = new Dictionary<string, RectTransform>();
        string _panel;

        // lobby widgets
        HText _lobbyAddress, _lobbyHint, _lobbyPlayers, _lobbyDest;
        Button _btnReady, _btnStart, _btnDestAlley, _btnDestTrain, _btnPractice;
        // join
        InputField _codeField, _ipField;
        // survivor
        RectTransform _survivorGrid;
        HText _survivorInfo;
        InputField _nameField;
        string _survivorReturn = "main";
        // settings
        HText _settingsText;

        Transform _anchor;
        Vector3 _anchorPos, _anchorFwd;
        float _t;

        IEnumerator Start()
        {
            AudioListener.volume = HollowHours.Core.GameSettings.MasterVolume; // REVIEW R3: never stay muted from a trial crash
            SystemsRoot.Ensure(systemsPrefab);
            RigLink.SetCameraEnabled(false);
            RigLink.InputEnabled = false;
            GameHUD.Instance?.SetGameplayVisible(false);
            Build();
            NetSession.Changed += RefreshLobby;
            if (SessionService.Instance != null) SessionService.Instance.Changed += RefreshStatus;

            bool inRoom = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (inRoom) Show("lobby"); else ShowMain();
            if (!string.IsNullOrEmpty(SessionService.LastDisconnectMessage))
            {
                SetStatus(SessionService.LastDisconnectMessage);
                SessionService.LastDisconnectMessage = null;
            }
            if (!Application.isBatchMode) StartCoroutine(LoadBackdrop());
            yield return null;
            AutoFromArgs();
        }

        static void OnBackdropLoaded(Scene s, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Additive || s.name != _backdropName) return;
            _backdrop = s;
            SceneManager.sceneLoaded -= OnBackdropLoaded;
        }

        void OnDestroy()
        {
            // keep OnBackdropLoaded subscribed: a backdrop load still in flight must still be recognised (it unsubscribes itself)
            NetSession.Changed -= RefreshLobby;
            if (SessionService.Instance != null) SessionService.Instance.Changed -= RefreshStatus;
            RigLink.SetCameraEnabled(true);
        }

        // ================================================================== backdrop
        IEnumerator LoadBackdrop()
        {
            if (string.IsNullOrEmpty(backdropScene) || !Application.CanStreamedLevelBeLoaded(backdropScene)) yield break;
            if (SceneManager.GetSceneByName(backdropScene).isLoaded) yield break;
            LoadingBackdrop = true;
            _backdropName = backdropScene;
            // the additive load's scene handle, recorded before any Start runs in it (sceneLoaded fires after Awake, before Start)
            SceneManager.sceneLoaded -= OnBackdropLoaded;
            SceneManager.sceneLoaded += OnBackdropLoaded;
            var op = SceneManager.LoadSceneAsync(backdropScene, LoadSceneMode.Additive);
            if (op == null) { LoadingBackdrop = false; yield break; }
            try { while (!op.isDone) yield return null; }
            finally { LoadingBackdrop = false; }
            var sc = SceneManager.GetSceneByName(backdropScene);
            if (!sc.IsValid()) yield break;
            _backdrop = sc;
            var legacy = Refl.T("HollowHours.MobileFirstPersonController");
            var perf = Refl.T("HollowHours.PerfHUD");
            foreach (var root in sc.GetRootGameObjects())
            {
                foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                foreach (var a in root.GetComponentsInChildren<AudioListener>(true)) a.enabled = false;
                if (legacy != null) foreach (var c in root.GetComponentsInChildren(legacy, true)) if (c is Behaviour b) b.enabled = false;
                if (perf != null) foreach (var c in root.GetComponentsInChildren(perf, true)) if (c is Behaviour b) b.enabled = false;
                if (root.name == "PlayerSpawns") _anchor = root.transform.Find("SP_0");
                if (_anchor == null && root.name == "Player") _anchor = root.transform;
                foreach (var sn in root.GetComponentsInChildren<SceneNet>(true)) sn.enabled = false;
                foreach (var da in root.GetComponentsInChildren<DevAutoStart>(true)) da.enabled = false;
            }
            if (_anchor != null) { _anchorPos = _anchor.position; _anchorFwd = _anchor.forward; _anchorFwd.y = 0; _anchorFwd.Normalize(); }
            NetLog.Info($"title backdrop '{backdropScene}' loaded (anchor {(_anchor != null ? _anchor.name : "none")})");
        }

        void LateUpdate()
        {
            if (titleCamera == null) return;
            _t += Time.deltaTime;
            if (_anchor == null) return;
            var right = Vector3.Cross(Vector3.up, _anchorFwd);
            // slow drift down the alley and back, gentle sway, eyes a little up toward the signs
            float along = Mathf.Sin(_t * 0.035f) * 3.5f + 1.5f;
            var p = _anchorPos + Vector3.up * 1.55f + _anchorFwd * along + right * (Mathf.Sin(_t * 0.07f) * 0.35f);
            p.y += Mathf.Sin(_t * 0.11f) * 0.04f;
            var yaw = Quaternion.AngleAxis(Mathf.Sin(_t * 0.05f) * 9f - 6f, Vector3.up);
            var look = yaw * _anchorFwd + Vector3.up * (0.08f + Mathf.Sin(_t * 0.04f) * 0.04f);
            titleCamera.transform.SetPositionAndRotation(p, Quaternion.LookRotation(look));
        }

        // ================================================================== command line automation
        void AutoFromArgs()
        {
            if (_argsConsumed || !NetLaunchArgs.Any) return;
            _argsConsumed = true;
            var ss = SessionService.Instance;
            if (ss == null) return;
            if (NetLaunchArgs.Solo) { if (ss.StartSolo()) HostStart(); }
            else if (NetLaunchArgs.Host) { if (ss.StartHostLan()) { Show("lobby"); StartCoroutine(AutoStartWhenReady()); } }
            else if (!string.IsNullOrEmpty(NetLaunchArgs.JoinIp)) { if (ss.JoinLan(NetLaunchArgs.JoinIp)) StartCoroutine(AutoReady()); }
        }

        IEnumerator AutoStartWhenReady()
        {
            float t = 0;
            while (t < 120f)
            {
                var s = NetSession.Instance;
                if (s != null && s.Members.Count >= Mathf.Max(1, NetLaunchArgs.Wait) && s.AllReady) break;
                t += Time.deltaTime; yield return null;
            }
            NetLog.Event("lobby", $"auto start (members={NetSession.Instance?.Members.Count})");
            yield return new WaitForSeconds(1f);
            HostStart();
        }

        IEnumerator AutoReady()
        {
            float t = 0;
            while ((NetSession.Instance == null || NetSession.Instance.IndexOf(NetworkManager.Singleton.LocalClientId) < 0) && t < 30f)
            { t += Time.deltaTime; yield return null; }
            if (NetSession.Instance != null) { NetSession.Instance.SetReadyRpc(true); NetLog.Event("lobby", "auto ready"); }
        }

        /// <summary>Host: start the chosen mode now (-hh-loop = campaign; -hh-dest = practice of that destination).</summary>
        void HostStart()
        {
            var s = NetSession.Instance;
            var nm = NetworkManager.Singleton;
            if (s == null || nm == null || !nm.IsServer) return;
            if (NetLaunchArgs.Any)
            {
                if (NetLaunchArgs.Loop) s.Mode.Value = SessionMode.Campaign;
                else if (!string.IsNullOrEmpty(NetLaunchArgs.Dest)) { s.Mode.Value = SessionMode.Practice; s.PracticeTrial.Value = new Unity.Collections.FixedString64Bytes(NetLaunchArgs.Dest); }
            }
            s.ServerStart();
        }

        // ================================================================== UI build
        void Build()
        {
            _canvas = HudKit.MakeCanvas(transform, "TitleCanvas", 10);
            var root = (RectTransform)_canvas.transform;
            // darken the whole frame a little, more at the bottom, so text reads over the neon
            var veil = HudKit.Image(root, "Veil", new Color(0, 0, 0, 0.28f));
            HudKit.Stretch(veil.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var low = HudKit.Image(root, "LowShade", new Color(0, 0, 0, 0.6f), HudKit.GradientSprite);
            HudKit.Stretch(low.rectTransform, Vector2.zero, new Vector2(1, 0.45f), Vector2.zero, Vector2.zero);

            var safe = HudKit.Fill(root, "Safe");
            var sa = Screen.safeArea;
            if (Screen.width > 0)
            {
                safe.anchorMin = new Vector2(sa.xMin / Screen.width, sa.yMin / Screen.height);
                safe.anchorMax = new Vector2(sa.xMax / Screen.width, sa.yMax / Screen.height);
            }

            var title = HudKit.Text(safe, "Title", 118, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(title.rect, new Vector2(0, 1), new Vector2(150, -110), new Vector2(1300, 150));
            title.text = "HOLLOW  HOURS";
            HudKit.Rule(safe, "TitleRule", new Vector2(0, 1), new Vector2(0, 1), new Vector2(150 + 60, -272), new Vector2(120, 3), HudKit.Accent);
            var sub = HudKit.Text(safe, "Subtitle", 34, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.InkDim);
            Place(sub.rect, new Vector2(0, 1), new Vector2(154, -296), new Vector2(1300, 50));
            sub.text = "誰もいない東京で、夜はまだ終わらない。";
            var subEn = HudKit.Text(safe, "SubtitleEN", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, new Color(HudKit.Ink.r, HudKit.Ink.g, HudKit.Ink.b, 0.5f));
            Place(subEn.rect, new Vector2(0, 1), new Vector2(156, -350), new Vector2(1300, 36));
            subEn.text = "In an empty Tokyo, the night is not over yet.";

            _left = HudKit.Rect(safe, "Left", new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 0), new Vector2(150, 0), new Vector2(560, 0));
            _left.offsetMin = new Vector2(150, 80); _left.offsetMax = new Vector2(710, -420);
            _right = HudKit.Rect(safe, "Right", new Vector2(0, 0), new Vector2(1, 1), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            _right.offsetMin = new Vector2(820, 80); _right.offsetMax = new Vector2(-120, -120);

            _status = HudKit.Text(safe, "Status", 24, TextAnchor.LowerLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_status.rect, new Vector2(0, 0), new Vector2(150, 30), new Vector2(1600, 40), new Vector2(0, 0));
            var ver = HudKit.Text(safe, "Version", 18, TextAnchor.LowerRight, HudKit.Face.Sans, new Color(1, 1, 1, 0.3f));
            Place(ver.rect, new Vector2(1, 0), new Vector2(-60, 30), new Vector2(600, 30), new Vector2(1, 0));
            ver.text = versionText;

            BuildMain();
            BuildSolo();
            BuildHost();
            BuildJoin();
            BuildLobby();
            BuildSurvivor();
            BuildSettings();
            BuildCredits();
        }

        static void Place(RectTransform r, Vector2 anchor, Vector2 pos, Vector2 size, Vector2? pivot = null)
        {
            r.anchorMin = r.anchorMax = anchor; r.pivot = pivot ?? anchor; r.anchoredPosition = pos; r.sizeDelta = size;
        }

        RectTransform Panel(string id, bool left = false)
        {
            var r = HudKit.Fill(left ? _left : _right, "Panel_" + id);
            _panels[id] = r;
            r.gameObject.SetActive(false);
            return r;
        }

        HText Heading(RectTransform p, string jp, string en, float y = 0)
        {
            var j = HudKit.Text(p, "HeadJP", 26, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Accent);
            Place(j.rect, new Vector2(0, 1), new Vector2(0, y), new Vector2(1400, 40), new Vector2(0, 1));
            j.text = jp;
            var e = HudKit.Text(p, "HeadEN", 46, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(e.rect, new Vector2(0, 1), new Vector2(0, y - 38), new Vector2(1400, 64), new Vector2(0, 1));
            e.text = en;
            return e;
        }

        Button Btn(RectTransform p, string jp, string en, Action a, Vector2 pos, Vector2? size = null, bool accent = false, Vector2? anchor = null)
        {
            var sz = size ?? new Vector2(520, 96);
            var b = HudKit.Button(p, en, jp, en, a, sz, accent);
            Place((RectTransform)b.transform, anchor ?? new Vector2(0, 1), pos, sz, anchor ?? new Vector2(0, 1));
            return b;
        }

        HText Body(RectTransform p, string name, string text, Vector2 pos, Vector2 size, float fontSize = 26)
        {
            var t = HudKit.Text(p, name, fontSize, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(t.rect, new Vector2(0, 1), pos, size, new Vector2(0, 1));
            t.text = text;
            return t;
        }

        InputField Field(RectTransform p, string name, string placeholder, Vector2 pos, Vector2 size, InputField.ContentType type)
        {
            var r = HudKit.Rect(p, name, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), pos, size);
            var bg = r.gameObject.AddComponent<Image>();
            bg.sprite = HudKit.RoundedSprite; bg.type = Image.Type.Sliced; bg.color = new Color(1, 1, 1, 0.08f);
            var text = HudKit.Text(r, "Text", 40, TextAnchor.MiddleLeft, HudKit.Face.Sans, HudKit.Ink);
            HudKit.Stretch(text.rect, Vector2.zero, Vector2.one, new Vector2(24, 0), new Vector2(-24, 0));
            var ph = HudKit.Text(r, "Placeholder", 30, TextAnchor.MiddleLeft, HudKit.Face.Sans, new Color(1, 1, 1, 0.3f));
            HudKit.Stretch(ph.rect, Vector2.zero, Vector2.one, new Vector2(24, 0), new Vector2(-24, 0));
            ph.text = placeholder;
            var f = r.gameObject.AddComponent<InputField>();
            var textUi = text.graphic as Text;
            if (textUi == null)
            {
                // InputField needs a legacy Text: swap the TMP one out.
                DestroyImmediate(text.graphic);
                textUi = text.gameObject.AddComponent<Text>();
                textUi.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                textUi.fontSize = 40; textUi.color = HudKit.Ink; textUi.alignment = TextAnchor.MiddleLeft;
            }
            textUi.supportRichText = false;
            f.textComponent = textUi;
            f.placeholder = ph.graphic;
            f.contentType = type;
            f.characterLimit = 24;
            return f;
        }

        // ---------------------------------------------------------------- main menu
        void BuildMain()
        {
            var p = Panel("main", left: true);
            float y = 0, step = 112;
            Btn(p, "ひとりで遊ぶ", "Play Solo", () => Show("solo"), new Vector2(0, y), null, true); y -= step;
            Btn(p, "部屋を作る", "Host", () => Show("host"), new Vector2(0, y)); y -= step;
            Btn(p, "部屋に入る", "Join", () => Show("join"), new Vector2(0, y)); y -= step;
            Btn(p, "サバイバー", "Survivor", () => { _survivorReturn = "main"; Show("survivor"); }, new Vector2(0, y)); y -= step;
            Btn(p, "印", "Seals", HollowHours.Loop.SealsCodex.Open, new Vector2(0, y)); y -= step;
            Btn(p, "設定", "Settings", OpenSettings, new Vector2(0, y)); y -= step;
            Btn(p, "クレジット", "Credits", () => Show("credits"), new Vector2(0, y)); y -= step;
            if (!Application.isMobilePlatform) Btn(p, "終了", "Quit", Application.Quit, new Vector2(0, y));
        }

        void BuildSolo()
        {
            var p = Panel("solo");
            Heading(p, "ひとりで", "Play Solo");
            Body(p, "Info", "The night: wake in the alley, choose a Lantern at nightfall, live to the next dawn. Grace and Seals count.\nPractice: any trial you have opened, no Grace or Seals at stake.", new Vector2(0, -130), new Vector2(1400, 80));
            Btn(p, "夜を始める", "Begin the night", () => StartSolo(SessionMode.Campaign, ""), new Vector2(0, -250), new Vector2(760, 110), true);
            Btn(p, "練習", "Practice a trial", () => { BuildPractice(); Show("practice"); }, new Vector2(0, -380), new Vector2(760, 110));
            Btn(p, "渋谷の路地（自由探索）", "Shibuya alley — free roam", () => StartSolo(SessionMode.Practice, ""), new Vector2(0, -510), new Vector2(760, 110));
            Btn(p, "戻る", "Back", ShowMain, new Vector2(0, -660), new Vector2(300, 90));
        }

        /// <summary>Practice list: every registered, playable trial the local save has opened (story order).</summary>
        void BuildPractice()
        {
            if (_practicePanel != null) Destroy(_practicePanel.gameObject);
            var p = Panel("practice");
            _practicePanel = p;
            Heading(p, "練習", "Practice");
            Body(p, "Info", "No Grace or Seals at stake. Trials open as the story reaches them.", new Vector2(0, -130), new Vector2(1300, 50));
            var seals = new HashSet<string>(SaveSystem.Data.seals);
            float y = -220;
            int shown = 0;
            foreach (var d in HollowHours.Loop.TrialRegistry.All)
            {
                if (d == null || !HollowHours.Loop.TrialRegistry.IsPlayable(d) || shown >= 6) continue;
                bool open = HollowHours.Loop.Progression.IsUnlocked(d, seals) || seals.Contains(d.Id);
                string id = d.Id;
                var b = Btn(p, open ? $"{d.TitleJP}  {HollowHours.Loop.HouseInfo.JP(d.House)}{HollowHours.Loop.HouseInfo.Roman(d.Rank)}" : "？？？",
                            open ? $"{d.TitleEN} — {d.House} {HollowHours.Loop.HouseInfo.Roman(d.Rank)}" : $"Locked — chapter {HollowHours.Loop.Progression.ChapterOf(d)}",
                            () => StartSolo(SessionMode.Practice, id), new Vector2(0, y), new Vector2(760, 96), shown == 0);
                b.interactable = open;
                y -= 108; shown++;
            }
            if (shown == 0) Body(p, "None", "No trials are registered yet.", new Vector2(0, -230), new Vector2(1300, 50));
            Btn(p, "戻る", "Back", () => Show("solo"), new Vector2(0, -680), new Vector2(300, 90));
        }

        RectTransform _practicePanel;

        void StartSolo(SessionMode mode, string practiceTrial)
        {
            var ss = SessionService.Instance;
            if (ss == null || !ss.StartSolo()) return;
            NetSession.Instance.Mode.Value = mode;
            NetSession.Instance.PracticeTrial.Value = new Unity.Collections.FixedString64Bytes(practiceTrial ?? "");
            NetSession.Instance.ServerStart();
        }

        void BuildHost()
        {
            var p = Panel("host");
            Heading(p, "部屋を作る", "Host a room");
            var online = SessionService.OnlineConfigured;
            Body(p, "Info", online
                ? "Online: friends anywhere join with a short room code.\nLocal network: friends on the same Wi-Fi join with this device's IP address."
                : "Local network: friends on the same Wi-Fi join with this device's IP address.\nOnline room codes are not set up in this build yet.",
                new Vector2(0, -130), new Vector2(1300, 110));
            var bOnline = Btn(p, "オンライン（ルームコード）", "Online — room code", () => { SessionService.Instance.HostOnline(); StartCoroutine(GoLobbyWhenConnected()); }, new Vector2(0, -270), new Vector2(760, 110), online);
            bOnline.interactable = online;
            Btn(p, "ローカルネットワーク（IP）", "Local network — IP", () => { if (SessionService.Instance.StartHostLan()) Show("lobby"); }, new Vector2(0, -400), new Vector2(760, 110), !online);
            Btn(p, "戻る", "Back", ShowMain, new Vector2(0, -560), new Vector2(300, 90));
        }

        void BuildJoin()
        {
            var p = Panel("join");
            Heading(p, "部屋に入る", "Join a room");
            var online = SessionService.OnlineConfigured;
            Body(p, "CodeLabel", online ? "Room code" : "Room code (online rooms are not set up in this build)", new Vector2(0, -130), new Vector2(1200, 40), 24);
            _codeField = Field(p, "Code", "ABC123", new Vector2(0, -175), new Vector2(460, 100), InputField.ContentType.Alphanumeric);
            _codeField.characterLimit = 8;
            var bj = Btn(p, "コードで参加", "Join with code", () => { SessionService.Instance.JoinOnline(_codeField.text); StartCoroutine(GoLobbyWhenConnected()); }, new Vector2(500, -175), new Vector2(420, 100));
            bj.interactable = online; _codeField.interactable = online;
            Body(p, "IpLabel", "Host's IP address (same Wi-Fi). On one PC: 127.0.0.1", new Vector2(0, -310), new Vector2(1200, 40), 24);
            _ipField = Field(p, "Ip", "192.168.1.20", new Vector2(0, -355), new Vector2(460, 100), InputField.ContentType.Standard);
            _ipField.text = string.IsNullOrEmpty(SaveSystem.Data.lastJoinIp) ? "" : SaveSystem.Data.lastJoinIp;
            Btn(p, "IPで参加", "Join by IP", () => { if (SessionService.Instance.JoinLan(_ipField.text)) StartCoroutine(GoLobbyWhenConnected()); }, new Vector2(500, -355), new Vector2(420, 100), true);
            Btn(p, "戻る", "Back", ShowMain, new Vector2(0, -540), new Vector2(300, 90));
        }

        IEnumerator GoLobbyWhenConnected()
        {
            float t = 0;
            while (t < 30f)
            {
                var nm = NetworkManager.Singleton;
                if (nm != null && nm.IsListening && NetSession.Instance != null) { Show("lobby"); yield break; }
                if (SessionService.Instance != null && !SessionService.Instance.Busy && (nm == null || !nm.IsListening) && t > 0.5f) yield break;
                t += Time.deltaTime; yield return null;
            }
        }

        // ---------------------------------------------------------------- lobby
        void BuildLobby()
        {
            var p = Panel("lobby");
            Heading(p, "ロビー", "Lobby");
            _lobbyAddress = HudKit.Text(p, "Address", 54, TextAnchor.UpperLeft, HudKit.Face.Mono, HudKit.Lcd);
            Place(_lobbyAddress.rect, new Vector2(0, 1), new Vector2(0, -120), new Vector2(1300, 70), new Vector2(0, 1));
            _lobbyHint = Body(p, "Hint", "", new Vector2(0, -192), new Vector2(1300, 40), 22);
            _lobbyHint.color = HudKit.InkDim;
            _lobbyPlayers = Body(p, "Players", "", new Vector2(0, -250), new Vector2(900, 330), 30);
            _lobbyDest = Body(p, "Dest", "", new Vector2(0, -590), new Vector2(1300, 40), 24);
            _lobbyDest.color = HudKit.InkDim;
            _btnDestTrain = Btn(p, "夜を始める", "Begin the night", () => NetSession.Instance?.SetModeRpc(SessionMode.Campaign, ""), new Vector2(940, -250), new Vector2(480, 100));
            _btnDestAlley = Btn(p, "渋谷の路地（自由探索）", "Alley — free roam", () => NetSession.Instance?.SetModeRpc(SessionMode.Practice, ""), new Vector2(940, -365), new Vector2(480, 100));
            _btnPractice = Btn(p, "練習：試練を選ぶ", "Practice — pick a trial", CyclePractice, new Vector2(940, -480), new Vector2(480, 100));
            _btnReady = Btn(p, "準備完了", "Ready", ToggleReady, new Vector2(0, -650), new Vector2(340, 100), true);
            _btnStart = Btn(p, "出発", "Start", () => NetSession.Instance?.StartGameRpc(), new Vector2(0, -650), new Vector2(340, 100), true);
            Btn(p, "サバイバー", "Survivor", () => { _survivorReturn = "lobby"; Show("survivor"); }, new Vector2(370, -650), new Vector2(300, 100));
            Btn(p, "退出", "Leave", () => SessionService.Instance?.Leave("lobby leave"), new Vector2(700, -650), new Vector2(260, 100));
        }

        /// <summary>Host: practice mode, stepping through the playable trials (registry order).</summary>
        void CyclePractice()
        {
            var s = NetSession.Instance;
            if (s == null) return;
            var ids = new List<string>();
            foreach (var d in HollowHours.Loop.TrialRegistry.All) if (d != null && HollowHours.Loop.TrialRegistry.IsPlayable(d)) ids.Add(d.Id);
            if (ids.Count == 0) return;
            string cur = s.Mode.Value == SessionMode.Practice ? s.PracticeTrial.Value.ToString() : "";
            int i = ids.IndexOf(cur);
            s.SetModeRpc(SessionMode.Practice, ids[(i + 1) % ids.Count]);
        }

        void ToggleReady()
        {
            var s = NetSession.Instance; var nm = NetworkManager.Singleton;
            if (s == null || nm == null) return;
            if (s.TryGet(nm.LocalClientId, out var m)) s.SetReadyRpc(!m.Ready);
        }

        void RefreshLobby()
        {
            if (_panel != "lobby" || _lobbyPlayers == null) return;
            var s = NetSession.Instance; var nm = NetworkManager.Singleton;
            if (s == null || nm == null || !nm.IsListening) { _lobbyPlayers.text = "接続中…  Connecting…"; return; }
            var ss = SessionService.Instance;
            string addr = s.Address.Value.ToString();
            bool online = ss != null && (ss.CurrentMode == SessionService.Mode.HostOnline || ss.CurrentMode == SessionService.Mode.JoinOnline);
            _lobbyAddress.text = online ? $"CODE  {addr}" : $"IP  {addr}";
            _lobbyHint.text = online ? "友達は「部屋に入る」でこのコードを入力  ·  Friends: Join → enter this code"
                                     : "同じWi-Fiの友達は「部屋に入る」でこのIPを入力  ·  Friends on the same Wi-Fi: Join → enter this IP";
            var cat = SurvivorCatalog.Load();
            var sb = new System.Text.StringBuilder();
            var list = new List<LobbyMember>();
            foreach (var m in s.Members) list.Add(m);
            list.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            foreach (var m in list)
            {
                var e = cat != null ? cat.Get(m.Survivor) : null;
                string surv = e != null ? $"{e.NameJP}  {e.NameEN}" : $"Survivor {m.Survivor + 1}";
                bool host = m.ClientId == NetworkManager.ServerClientId;
                bool me = m.ClientId == nm.LocalClientId;
                sb.Append(m.Ready || host ? "<color=#E8E6E1>●</color>  " : "<color=#E8E6E170>○</color>  ");
                sb.Append(m.Name.ToString());
                if (me) sb.Append("  <size=20>(you)</size>");
                if (host) sb.Append("  <size=20><color=#C8283A>HOST</color></size>");
                sb.Append($"\n<size=20><color=#E8E6E1A0>      {surv}</color></size>\n");
            }
            _lobbyPlayers.text = sb.ToString();
            bool isHost = nm.IsHost;
            string pt = s.PracticeTrial.Value.ToString();
            var pdef = HollowHours.Loop.TrialRegistry.Find(pt);
            string dest = s.Mode.Value == SessionMode.Campaign ? "夜を始める  Begin the night (Grace and Seals count)"
                        : pdef != null ? $"練習：{pdef.TitleJP}  Practice: {pdef.TitleEN} (nothing at stake)"
                        : "渋谷の路地（自由探索）  Shibuya alley — free roam";
            _lobbyDest.text = "行き先  Destination:  " + dest + (isHost ? "" : "   (the host chooses)");
            _btnDestAlley.gameObject.SetActive(isHost); _btnDestTrain.gameObject.SetActive(isHost); _btnPractice.gameObject.SetActive(isHost);
            _btnStart.gameObject.SetActive(isHost); _btnReady.gameObject.SetActive(!isHost);
            _btnStart.interactable = s.AllReady && !s.InGame.Value;
            HudKit.SetButtonText(_btnStart, s.AllReady ? "出発" : "全員の準備を待っています", s.AllReady ? "Start" : "Waiting for players");
            if (s.TryGet(nm.LocalClientId, out var mine))
                HudKit.SetButtonText(_btnReady, mine.Ready ? "準備完了 ✓" : "準備完了", mine.Ready ? "Ready ✓" : "Ready");
            Highlight(_btnDestAlley, s.Mode.Value == SessionMode.Practice && pdef == null);
            Highlight(_btnPractice, s.Mode.Value == SessionMode.Practice && pdef != null);
            Highlight(_btnDestTrain, s.Mode.Value == SessionMode.Campaign);
        }

        static void Highlight(Button b, bool on)
        {
            var img = b.GetComponent<Image>();
            img.color = on ? new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.85f) : new Color(0.05f, 0.05f, 0.06f, 0.62f);
        }

        // ---------------------------------------------------------------- survivor
        void BuildSurvivor()
        {
            var p = Panel("survivor");
            Heading(p, "サバイバー", "Choose your survivor");
            _survivorGrid = HudKit.Rect(p, "Grid", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -130), new Vector2(1400, 420));
            _survivorInfo = Body(p, "Info", "", new Vector2(0, -560), new Vector2(1300, 60), 24);
            Body(p, "NameLabel", "名前  Name", new Vector2(0, -625), new Vector2(300, 40), 22);
            _nameField = Field(p, "Name", "Survivor", new Vector2(170, -610), new Vector2(460, 80), InputField.ContentType.Standard);
            _nameField.characterLimit = 16;
            _nameField.onEndEdit.AddListener(v =>
            {
                SessionService.PlayerName = v;
                NetSession.Instance?.SetNameRpc(SessionService.PlayerName);
            });
            Btn(p, "決定", "Done", () => Show(_survivorReturn), new Vector2(700, -610), new Vector2(260, 80), true);
        }

        void FillSurvivors()
        {
            foreach (Transform c in _survivorGrid) Destroy(c.gameObject);
            var cat = SurvivorCatalog.Load();
            int n = cat != null && cat.Count > 0 ? cat.Count : 6;
            int sel = SessionService.SurvivorChoice;
            float w = 210, h = 300, gap = 18;
            for (int i = 0; i < n; i++)
            {
                int idx = i;
                var e = cat != null && cat.Count > 0 ? cat.Get(i) : null;
                var r = HudKit.Rect(_survivorGrid, "S" + i, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2((w + gap) * (i % 6), -(h + gap) * (i / 6)), new Vector2(w, h));
                var bg = r.gameObject.AddComponent<Image>();
                bg.sprite = HudKit.RoundedSprite; bg.type = Image.Type.Sliced;
                bg.color = idx == sel ? new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.9f) : new Color(1, 1, 1, 0.08f);
                var b = r.gameObject.AddComponent<Button>();
                b.onClick.AddListener(() => PickSurvivor(idx));
                var pr = HudKit.Rect(r, "Portrait", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -6), new Vector2(w - 12, w - 12));
                var raw = pr.gameObject.AddComponent<RawImage>();
                raw.raycastTarget = false;
                if (e != null && e.Portrait != null) raw.texture = e.Portrait;
                else raw.color = new Color(0.25f, 0.25f, 0.27f, 1f);
                var nj = HudKit.Text(r, "NameJP", 22, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink);
                Place(nj.rect, new Vector2(0.5f, 0), new Vector2(0, 64), new Vector2(w - 8, 32), new Vector2(0.5f, 0));
                nj.text = e != null ? e.NameJP : $"サバイバー {i + 1}";
                var ne = HudKit.Text(r, "NameEN", 18, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
                Place(ne.rect, new Vector2(0.5f, 0), new Vector2(0, 30), new Vector2(w - 8, 30), new Vector2(0.5f, 0));
                ne.text = e != null ? e.NameEN : $"Survivor {i + 1}";
            }
            var cur = cat != null ? cat.Get(sel) : null;
            _survivorInfo.text = cur != null ? $"{cur.NameJP}  ·  {cur.NameEN}\n<size=20>{cur.Blurb}</size>"
                                             : "Survivor models are still being built — placeholders shown.";
            _nameField.text = SessionService.PlayerName;
        }

        void PickSurvivor(int i)
        {
            SessionService.SurvivorChoice = i;
            NetSession.Instance?.SetSurvivorRpc(i);
            FillSurvivors();
        }

        // ---------------------------------------------------------------- settings (fallback when the player owner's panel isn't built)
        void OpenSettings()
        {
            foreach (var tn in new[] { "HollowHours.UI.SettingsMenu", "HollowHours.UI.SettingsPanel" })
            {
                var t = Refl.T(tn);
                if (t == null) continue;
                foreach (var m in new[] { "Open", "Show" })
                    if (t.GetMethod(m, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, Type.EmptyTypes, null) != null)
                    { Refl.CallStatic(t, m); return; }
            }
            Show("settings");
        }

        void BuildSettings()
        {
            var p = Panel("settings");
            Heading(p, "設定", "Settings");
            _settingsText = Body(p, "Values", "", new Vector2(0, -130), new Vector2(620, 520), 28);
            float x = 640, y = -128, s = 86;
            Vector2 sz = new Vector2(250, 72);
            Btn(p, "", "TPP / FPP", () => { GameSettings.Camera = GameSettings.Camera == CameraMode.ThirdPerson ? CameraMode.FirstPerson : CameraMode.ThirdPerson; RefreshSettings(); }, new Vector2(x, y), sz); y -= s;
            Btn(p, "", "Look −", () => { GameSettings.LookSensitivity -= 0.1f; RefreshSettings(); }, new Vector2(x, y), new Vector2(120, 72));
            Btn(p, "", "Look +", () => { GameSettings.LookSensitivity += 0.1f; RefreshSettings(); }, new Vector2(x + 130, y), new Vector2(120, 72)); y -= s;
            Btn(p, "", "Invert Y", () => { GameSettings.InvertY = !GameSettings.InvertY; RefreshSettings(); }, new Vector2(x, y), sz); y -= s;
            Btn(p, "", "Subtitles", () => { GameSettings.Subtitles = !GameSettings.Subtitles; RefreshSettings(); }, new Vector2(x, y), sz); y -= s;
            Btn(p, "", "Vol −", () => { GameSettings.MasterVolume -= 0.1f; RefreshSettings(); }, new Vector2(x, y), new Vector2(120, 72));
            Btn(p, "", "Vol +", () => { GameSettings.MasterVolume += 0.1f; RefreshSettings(); }, new Vector2(x + 130, y), new Vector2(120, 72)); y -= s;
            Btn(p, "", "Quality", () => { GameSettings.Quality = (QualityPreset)(((int)GameSettings.Quality + 1) % 3); RefreshSettings(); }, new Vector2(x, y), sz);
            Btn(p, "戻る", "Back", () => { GameSettings.Save(); ShowMain(); }, new Vector2(0, -680), new Vector2(300, 90));
        }

        void RefreshSettings()
        {
            if (_settingsText == null) return;
            _settingsText.text =
                $"カメラ  Camera\n<size=24><color=#E8E6E1A0>{(GameSettings.Camera == CameraMode.ThirdPerson ? "Third person" : "First person")}</color></size>\n" +
                $"視点感度  Look sensitivity\n<size=24><color=#E8E6E1A0>{GameSettings.LookSensitivity:0.0}</color></size>\n" +
                $"上下反転  Invert Y\n<size=24><color=#E8E6E1A0>{(GameSettings.InvertY ? "On" : "Off")}</color></size>\n" +
                $"字幕  Subtitles\n<size=24><color=#E8E6E1A0>{(GameSettings.Subtitles ? "On" : "Off")}</color></size>\n" +
                $"音量  Volume\n<size=24><color=#E8E6E1A0>{Mathf.RoundToInt(GameSettings.MasterVolume * 100)}%</color></size>\n" +
                $"画質  Graphics\n<size=24><color=#E8E6E1A0>{GameSettings.Quality}</color></size>";
        }

        // ---------------------------------------------------------------- credits
        void BuildCredits()
        {
            var p = Panel("credits");
            Heading(p, "クレジット", "Credits");
            var view = HudKit.Rect(p, "View", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -130), new Vector2(1350, 520));
            view.gameObject.AddComponent<RectMask2D>();
            var img = view.gameObject.AddComponent<Image>(); img.color = new Color(0, 0, 0, 0.01f);
            var content = HudKit.Rect(view, "Content", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), Vector2.zero, new Vector2(0, 2600));
            var t = HudKit.Text(content, "Text", 22, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            HudKit.Stretch(t.rect, Vector2.zero, Vector2.one, new Vector2(0, 0), new Vector2(-20, 0));
            t.text = CreditsBody();
            var sr = view.gameObject.AddComponent<ScrollRect>();
            sr.content = content; sr.horizontal = false; sr.movementType = ScrollRect.MovementType.Clamped; sr.scrollSensitivity = 30f;
            Btn(p, "戻る", "Back", ShowMain, new Vector2(0, -680), new Vector2(300, 90));
        }

        string CreditsBody()
        {
            var body = string.IsNullOrEmpty(creditsText) ? "" : creditsText.Replace("# ", "").Replace("## ", "").Replace("**", "");
            return "HOLLOW HOURS — an original game. Fictional places, brands and people.\n" +
                   "Netcode: Unity Netcode for GameObjects, Unity Transport, Unity Multiplayer Services.\n\n" + body;
        }

        // ================================================================== navigation
        public void ShowMain() => Show("main");

        void Show(string id)
        {
            _panel = id;
            foreach (var kv in _panels) kv.Value.gameObject.SetActive(kv.Key == id || (kv.Key == "main" && id != "lobby" && id != "survivor" && IsLeftMenuVisible(id)));
            if (id == "survivor") FillSurvivors();
            if (id == "settings") RefreshSettings();
            if (id == "lobby") RefreshLobby();
            if (id == "main" || id == "solo" || id == "host" || id == "join") SetStatus(SessionService.Instance != null ? SessionService.Instance.Status : "");
        }

        static bool IsLeftMenuVisible(string id) => id == "main" || id == "solo" || id == "practice" || id == "host" || id == "join" || id == "settings" || id == "credits";

        void SetStatus(string s) { if (_status != null) _status.text = s ?? ""; }

        void RefreshStatus()
        {
            var ss = SessionService.Instance;
            if (ss == null) return;
            SetStatus(ss.Status);
        }

        float _refresh;
        void Update()
        {
            _refresh -= Time.deltaTime;
            if (_refresh <= 0f) { _refresh = 0.5f; if (_panel == "lobby") RefreshLobby(); }
            // connection dropped while in the lobby
            if (_panel == "lobby")
            {
                var nm = NetworkManager.Singleton;
                if ((nm == null || !nm.IsListening) && (SessionService.Instance == null || !SessionService.Instance.Busy)) ShowMain();
            }
        }
    }
}
