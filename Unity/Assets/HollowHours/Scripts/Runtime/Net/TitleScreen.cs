using System;
using System.Collections;
using System.Collections.Generic;
using HollowHours.Character;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.UI;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace HollowHours.Net
{
    /// <summary>
    /// Title scene: cinematic title over the rainy alley (loaded additively, slow camera drift), then
    /// Play Solo / Host / Join (room code or IP) / Survivor / Seals / Settings / Credits, and the lobby
    /// (player cards, ready, host picks the destination and starts). Built in code; Systems is created here once.
    /// Layout (ux): title top-left, a quiet text menu bottom-left, panels fade/rise in on the right; the lobby and
    /// survivor select use the full width. Errors (join failed, host left, connection lost) show as a notice card in
    /// Japanese and English; work in progress (connecting…) shows as a status line with a spinner.
    /// </summary>
    public class TitleScreen : MonoBehaviour
    {
        public GameObject systemsPrefab;
        public Camera titleCamera;
        public string backdropScene = SceneFlow.Alley;
        [TextArea(4, 30)] public string creditsText = "";
        [Tooltip("Unused: the corner label is built from Application.version (see VersionLabel). Kept so old scenes deserialize.")]
        public string versionText = "";

        /// <summary>Corner label: "v0.3.0" in release builds; development builds (and the editor) add "· dev build".</summary>
        public static string VersionLabel() => "v" + Application.version + (Debug.isDebugBuild ? "  ·  dev build" : "");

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
        RectTransform _root, _safe, _left, _right, _wide, _titleBlock, _menuCol;
        CanvasGroup _titleGroup, _menuGroup, _fadeIn, _safeGroup;
        RectTransform _creditsContent; HText _creditsBody;
        Image _rightShade;
        readonly Dictionary<string, RectTransform> _panels = new Dictionary<string, RectTransform>();
        string _panel;

        // status / notice
        RectTransform _statusRow, _notice;
        HText _statusText, _noticeJP, _noticeEN;
        Image _spinner;
        CanvasGroup _noticeGroup;
        float _noticeUntil;
        string _noticePanel;

        // lobby widgets
        HText _lobbyAddressLabel, _lobbyAddress, _lobbyHint, _lobbyDest, _lobbyEmpty;
        RectTransform _lobbyGrid, _lobbyDestCol;
        Button _btnReady, _btnStart, _btnDestAlley, _btnDestTrain, _btnPractice, _btnLobbySurvivor, _btnLobbyLeave;
        readonly List<RectTransform> _lobbyCards = new List<RectTransform>();
        // join
        TMP_InputField _codeField, _ipField;
        // survivor
        RectTransform _survivorStrip;
        RawImage _survivorPortrait;
        HText _survivorNameJP, _survivorNameEN, _survivorBlurb;
        TMP_InputField _nameField;
        string _survivorReturn = "main";
        // settings (fallback)
        HText _settingsText;

        Transform _anchor;
        Vector3 _anchorPos, _anchorFwd;
        float _t, _introT;

        IEnumerator Start()
        {
            AudioListener.volume = HollowHours.Core.GameSettings.MasterVolume; // REVIEW R3: never stay muted from a trial crash
            SystemsRoot.Ensure(systemsPrefab);
            RigLink.SetCameraEnabled(false);
            RigLink.InputEnabled = false;
            GameHUD.Instance?.SetGameplayVisible(false);
            Build();
            // type over the live backdrop: soft underlay on the title block and the menu column
            foreach (var parent in new Transform[] { _titleBlock, _left })
                if (parent != null)
                    foreach (var t in parent.GetComponentsInChildren<TMP_Text>(true))
                        if (t.font != null && !(t.GetComponentInParent<TMP_InputField>() != null)) { var m = HudKit.ShadowMaterial(t.font); if (m != null) t.fontSharedMaterial = m; }
            NetSession.Changed += RefreshLobby;
            if (SessionService.Instance != null) SessionService.Instance.Changed += RefreshStatus;

            bool inRoom = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
            if (inRoom) Show("lobby"); else ShowMain();
            if (!string.IsNullOrEmpty(SessionService.LastDisconnectMessage))
            {
                ShowDisconnect(SessionService.LastDisconnectMessage);
                SessionService.LastDisconnectMessage = null;
            }
            if (!Application.isBatchMode || UIScreen.CaptureMode) StartCoroutine(LoadBackdrop());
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
        static readonly Color Dim2 = new Color(0.91f, 0.90f, 0.88f, 0.55f);

        void Build()
        {
            _canvas = HudKit.MakeCanvas(transform, "TitleCanvas", 10);
            _root = (RectTransform)_canvas.transform;
            // darken the left (text side) and the bottom so type reads over the neon; keep the right of the frame alive
            var veil = HudKit.Image(_root, "Veil", new Color(0, 0, 0, 0.2f));
            HudKit.Stretch(veil.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var side = HudKit.Image(_root, "SideShade", new Color(0, 0, 0, 0.8f), HudKit.HGradientSprite);
            HudKit.Stretch(side.rectTransform, Vector2.zero, new Vector2(0.7f, 1), Vector2.zero, Vector2.zero);
            // sub-screens: a second shade from the right so their content column reads over the neon
            // (a flat shelf, not a gradient: over white signage a gradient left the middle of the column unreadable)
            _rightShade = HudKit.Image(_root, "RightShade", new Color(0, 0, 0, 0f), HudKit.ShelfSprite);
            HudKit.Stretch(_rightShade.rectTransform, new Vector2(0.18f, 0), Vector2.one, Vector2.zero, Vector2.zero);
            var low = HudKit.Image(_root, "LowShade", new Color(0, 0, 0, 0.55f), HudKit.GradientSprite);
            HudKit.Stretch(low.rectTransform, Vector2.zero, new Vector2(1, 0.4f), Vector2.zero, Vector2.zero);
            var vig = HudKit.Image(_root, "Vignette", new Color(0, 0, 0, 0.5f), HudKit.VignetteSprite);
            HudKit.Stretch(vig.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            _safe = HudKit.Fill(_root, "Safe");
            _safe.gameObject.AddComponent<SafeAreaFitter>().extraInset = new Vector2(30, 0);
            _safeGroup = _safe.gameObject.AddComponent<CanvasGroup>(); // hidden under Settings / Seals (they draw their own)

            // ---- title block (top-left)
            _titleBlock = HudKit.Rect(_safe, "TitleBlock", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(110, -70), new Vector2(1400, 300));
            _titleGroup = _titleBlock.gameObject.AddComponent<CanvasGroup>();
            var title = HudKit.Text(_titleBlock, "Title", 112, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(title.rect, new Vector2(0, 1), new Vector2(-6, 0), new Vector2(1400, 140));
            title.text = "HOLLOW HOURS"; title.tracking = 14f;
            HudKit.Rule(_titleBlock, "TitleRule", new Vector2(0, 1), new Vector2(0, 1), new Vector2(30, -152), new Vector2(64, 3), HudKit.Accent);
            var sub = HudKit.Text(_titleBlock, "Subtitle", 36, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(sub.rect, new Vector2(0, 1), new Vector2(0, -176), new Vector2(1300, 50));
            sub.text = "誰もいない東京で、夜はまだ終わらない。";
            var subEn = HudKit.Text(_titleBlock, "SubtitleEN", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(subEn.rect, new Vector2(0, 1), new Vector2(2, -230), new Vector2(1300, 36));
            subEn.text = "In an empty Tokyo, the night is not over yet.";

            // ---- columns
            _left = HudKit.Rect(_safe, "Left", new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 0), Vector2.zero, Vector2.zero);
            _left.offsetMin = new Vector2(110, 130); _left.offsetMax = new Vector2(760, -360);
            _menuCol = _left;
            _menuGroup = _left.gameObject.AddComponent<CanvasGroup>();
            _right = HudKit.Rect(_safe, "Right", new Vector2(0, 0), new Vector2(1, 1), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            _right.offsetMin = new Vector2(860, 110); _right.offsetMax = new Vector2(-100, -90);
            _wide = HudKit.Rect(_safe, "Wide", new Vector2(0, 0), new Vector2(1, 1), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            _wide.offsetMin = new Vector2(110, 110); _wide.offsetMax = new Vector2(-100, -70);

            // ---- status (bottom-left) + notice card + footer
            _statusRow = HudKit.Rect(_safe, "Status", new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0), new Vector2(580, 46), new Vector2(1240, 48));
            _spinner = HudKit.Image(_statusRow, "Spinner", HudKit.Ink, HudKit.RingBoldSprite);
            _spinner.type = Image.Type.Filled; _spinner.fillMethod = Image.FillMethod.Radial360; _spinner.fillAmount = 0.25f;
            Place(_spinner.rectTransform, new Vector2(0, 0.5f), new Vector2(18, 0), new Vector2(36, 36), new Vector2(0.5f, 0.5f));
            _statusText = HudKit.Text(_statusRow, "Text", 28, TextAnchor.MiddleLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_statusText.rect, new Vector2(0, 0.5f), new Vector2(56, 0), new Vector2(1180, 44), new Vector2(0, 0.5f));
            _statusRow.gameObject.SetActive(false);

            _notice = HudKit.Rect(_safe, "Notice", new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-100, -76), new Vector2(860, 132));
            _noticeGroup = _notice.gameObject.AddComponent<CanvasGroup>();
            var np = HudKit.Image(_notice, "Plate", HudKit.Plate, HudKit.RoundedSprite); np.type = Image.Type.Sliced; np.raycastTarget = true;
            HudKit.Stretch(np.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var nb = _notice.gameObject.AddComponent<Button>(); nb.targetGraphic = np; nb.transition = Selectable.Transition.None;
            nb.onClick.AddListener(() => _noticeUntil = 0f);
            var nr = HudKit.Image(_notice, "Rule", HudKit.Accent);
            HudKit.Stretch(nr.rectTransform, new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 18), new Vector2(4, -18));
            _noticeJP = HudKit.Text(_notice, "JP", 30, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            HudKit.Stretch(_noticeJP.rect, new Vector2(0, 0.5f), new Vector2(1, 1), new Vector2(40, -4), new Vector2(-30, -20));
            _noticeEN = HudKit.Text(_notice, "EN", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            HudKit.Stretch(_noticeEN.rect, new Vector2(0, 0), new Vector2(1, 0.5f), new Vector2(40, 14), new Vector2(-30, -6));
            _notice.gameObject.SetActive(false);

            var ver = HudKit.Text(_safe, "Version", 20, TextAnchor.UpperRight, HudKit.Face.Sans, HudKit.InkFaint);
            Place(ver.rect, new Vector2(1, 1), new Vector2(-100, -40), new Vector2(700, 30), new Vector2(1, 1));
            ver.text = VersionLabel();

            // whole-screen fade from black on first show
            var fade = HudKit.Image(_root, "FadeIn", Color.black);
            HudKit.Stretch(fade.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            fade.raycastTarget = false;
            _fadeIn = fade.gameObject.AddComponent<CanvasGroup>(); _fadeIn.blocksRaycasts = false;
            _introT = UIScreen.CaptureMode ? 10f : 0f;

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

        enum Area { Left, Right, Wide }

        RectTransform Panel(string id, Area area = Area.Right)
        {
            var r = HudKit.Fill(area == Area.Left ? _left : area == Area.Wide ? _wide : _right, "Panel_" + id);
            _panels[id] = r;
            HudKit.AddPanel(r, area == Area.Left ? 0f : 22f, 0.3f, 0.16f);
            r.gameObject.SetActive(false);
            return r;
        }

        void Heading(RectTransform p, string jp, string en, float y = 0)
        {
            var j = HudKit.Text(p, "HeadJP", 56, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(j.rect, new Vector2(0, 1), new Vector2(-2, y), new Vector2(1400, 72), new Vector2(0, 1));
            j.text = jp;
            var e = HudKit.Caps(p, "HeadEN", 24, TextAnchor.UpperLeft, HudKit.InkDim, 30f);
            Place(e.rect, new Vector2(0, 1), new Vector2(0, y - 78), new Vector2(1400, 34), new Vector2(0, 1));
            e.text = en;
            HudKit.Rule(p, "HeadRule", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, y - 126), new Vector2(48, 3), HudKit.Accent);
        }

        Button Btn(RectTransform p, string jp, string en, Action a, Vector2 pos, Vector2? size = null, bool accent = false, Vector2? anchor = null)
        {
            var sz = size ?? new Vector2(520, 110);
            var b = HudKit.Button(p, en, jp, en, a, sz, accent);
            Place((RectTransform)b.transform, anchor ?? new Vector2(0, 1), pos, sz, anchor ?? new Vector2(0, 1));
            return b;
        }

        Button Back(RectTransform p, Action a) => Btn(p, "戻る", "Back", a, new Vector2(0, 0), new Vector2(280, 104), false, new Vector2(0, 0));

        HText Body(RectTransform p, string name, string text, Vector2 pos, Vector2 size, float fontSize = 30)
        {
            var t = HudKit.Text(p, name, fontSize, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(t.rect, new Vector2(0, 1), pos, size, new Vector2(0, 1));
            t.text = text;
            return t;
        }

        /// <summary>Big choice: JP title + English caps on the left, a one-line explanation (JP / EN) under it.</summary>
        Button Option(RectTransform p, string jp, string en, string descJP, string descEN, Action a, float y, bool accent = false, float width = 1180f)
        {
            var b = HudKit.Button(p, "Opt_" + en, "", "", a, new Vector2(width, 168), accent);
            Place((RectTransform)b.transform, new Vector2(0, 1), new Vector2(0, y), new Vector2(width, 168), new Vector2(0, 1));
            foreach (Transform c in b.transform) if (c.name == "Label") Destroy(c.gameObject);
            var r = (RectTransform)b.transform;
            var tj = HudKit.Text(r, "T_JP", 40, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(tj.rect, new Vector2(0, 1), new Vector2(40, -22), new Vector2(width - 80, 52), new Vector2(0, 1));
            tj.text = jp + $"   <size=60%><color=#E8E6E1B4><cspace=0.12em>{en.ToUpperInvariant()}</cspace></color></size>";
            var dj = HudKit.Text(r, "D_JP", 27, TextAnchor.UpperLeft, HudKit.Face.Sans, accent ? new Color(1, 1, 1, 0.92f) : new Color(HudKit.Ink.r, HudKit.Ink.g, HudKit.Ink.b, 0.86f));
            Place(dj.rect, new Vector2(0, 1), new Vector2(40, -80), new Vector2(width - 80, 44), new Vector2(0, 1));
            dj.text = descJP;
            if (dj.tmp != null) { dj.tmp.textWrappingMode = TextWrappingModes.NoWrap; dj.tmp.overflowMode = TextOverflowModes.Ellipsis; }
            var de = HudKit.Text(r, "D_EN", 23, TextAnchor.UpperLeft, HudKit.Face.Sans, accent ? new Color(1, 1, 1, 0.75f) : HudKit.InkDim);
            Place(de.rect, new Vector2(0, 1), new Vector2(40, -120), new Vector2(width - 80, 40), new Vector2(0, 1));
            de.text = descEN;
            if (de.tmp != null) { de.tmp.textWrappingMode = TextWrappingModes.NoWrap; de.tmp.overflowMode = TextOverflowModes.Ellipsis; }
            return b;
        }

        TMP_InputField Field(RectTransform p, string name, string placeholder, Vector2 pos, Vector2 size, TMP_InputField.ContentType type)
        {
            var r = HudKit.Rect(p, name, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), pos, size);
            var bg = r.gameObject.AddComponent<Image>();
            bg.sprite = HudKit.RoundedSprite; bg.type = Image.Type.Sliced; bg.color = new Color(0.03f, 0.03f, 0.04f, 0.78f);
            var edge = HudKit.Image(r, "Edge", new Color(1, 1, 1, 0.25f), HudKit.EdgeSprite);
            HudKit.Stretch(edge.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var area = HudKit.Rect(r, "TextArea", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            HudKit.Stretch(area, Vector2.zero, Vector2.one, new Vector2(28, 6), new Vector2(-28, -6));
            area.gameObject.AddComponent<RectMask2D>();
            var ph = HudKit.Text(area, "Placeholder", 36, TextAnchor.MiddleLeft, HudKit.Face.Sans, new Color(1, 1, 1, 0.32f));
            HudKit.Stretch(ph.rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            ph.text = placeholder;
            var text = HudKit.Text(area, "Text", 40, TextAnchor.MiddleLeft, HudKit.Face.Sans, HudKit.Ink);
            HudKit.Stretch(text.rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var f = r.gameObject.AddComponent<TMP_InputField>();
            f.textViewport = area;
            f.textComponent = text.tmp as TMP_Text;
            f.placeholder = ph.graphic;
            if (text.tmp != null) { f.fontAsset = text.tmp.font; f.pointSize = 40; text.tmp.richText = false; }
            f.contentType = type;
            f.characterLimit = 24;
            f.caretWidth = 3; f.customCaretColor = true; f.caretColor = HudKit.Ink;
            f.selectionColor = new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.4f);
            f.targetGraphic = bg;
            return f;
        }

        // ---------------------------------------------------------------- main menu
        Button MenuItem(RectTransform p, string jp, string en, Action a, float y, bool accent = false)
        {
            var r = HudKit.Rect(p, "Item_" + en, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, y), new Vector2(620, 86));
            var hit = r.gameObject.AddComponent<Image>(); hit.color = new Color(0, 0, 0, 0f);
            var b = r.gameObject.AddComponent<Button>(); b.targetGraphic = hit; b.transition = Selectable.Transition.None;
            b.onClick.AddListener(() => a());
            var mark = HudKit.Image(r, "Mark", HudKit.Ink);
            Place(mark.rectTransform, new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(22, 3), new Vector2(0, 0.5f));
            var label = HudKit.Rect(r, "Label", new Vector2(0, 0), new Vector2(1, 1), new Vector2(0, 0.5f), Vector2.zero, Vector2.zero);
            HudKit.Stretch(label, Vector2.zero, Vector2.one, new Vector2(76, 0), Vector2.zero);
            var tj = HudKit.Text(label, "JP", 42, TextAnchor.MiddleLeft, HudKit.Face.Sans, HudKit.Ink);
            HudKit.Stretch(tj.rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            tj.text = jp + $"   <size=52%><color=#E8E6E1B4><cspace=0.16em>{en.ToUpperInvariant()}</cspace></color></size>";
            var fx = r.gameObject.AddComponent<MenuItemFx>();
            fx.mark = mark; fx.label = label; fx.accent = accent;
            return b;
        }

        Button _firstMain;

        void BuildMain()
        {
            var p = Panel("main", Area.Left);
            float y = 0, step = 90;
            _firstMain = MenuItem(p, "ひとりで遊ぶ", "Play solo", () => Show("solo"), y, true); y -= step;
            MenuItem(p, "部屋を作る", "Host a room", () => Show("host"), y); y -= step;
            MenuItem(p, "部屋に入る", "Join a room", () => Show("join"), y); y -= step;
            MenuItem(p, "サバイバー", "Survivor", () => { _survivorReturn = "main"; Show("survivor"); }, y); y -= step;
            MenuItem(p, "印", "Seals", HollowHours.Loop.SealsCodex.Open, y); y -= step;
            MenuItem(p, "設定", "Settings", OpenSettings, y); y -= step;
            // small footer items (bottom of the column): credits / quit
            var foot = HudKit.Rect(p, "Footer", new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, -90), new Vector2(620, 60));
            var credits = Btn(foot, "", "Credits", () => Show("credits"), new Vector2(0, 0), new Vector2(200, 64), false, new Vector2(0, 0.5f));
            credits.GetComponent<Image>().color = new Color(0, 0, 0, 0.001f);
            if (!Application.isMobilePlatform)
            {
                var q = Btn(foot, "", "Quit", Application.Quit, new Vector2(214, 0), new Vector2(160, 64), false, new Vector2(0, 0.5f));
                q.GetComponent<Image>().color = new Color(0, 0, 0, 0.001f);
            }
            if (SaveSystem.Data != null && (SaveSystem.Data.seals == null || SaveSystem.Data.seals.Count == 0))
            {
                var hint = HudKit.Text(p, "FirstHint", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
                Place(hint.rect, new Vector2(0, 1), new Vector2(76, y - 8), new Vector2(700, 70), new Vector2(0, 1));
                hint.text = "はじめては「ひとりで遊ぶ → 夜を始める」から。\n<size=88%>New here? Play solo → Begin the night.</size>";
            }
        }

        void BuildSolo()
        {
            var p = Panel("solo");
            Heading(p, "ひとりで", "Play solo");
            Option(p, "夜を始める", "Begin the night", "日暮れにランタンを選び、夜明けまで生き延びる。猶予と印がかかる。",
                   "Pick a Lantern at nightfall and live to dawn. Grace and Seals count.", () => StartSolo(SessionMode.Campaign, ""), -170, true);
            Option(p, "練習", "Practice a trial", "開いた試練を、何も賭けずに遊ぶ。", "Any trial you have opened, nothing at stake.",
                   () => { BuildPractice(); Show("practice"); }, -360);
            Option(p, "渋谷の路地", "Free roam", "路地を自由に歩く。", "Walk the Shibuya alley freely.", () => StartSolo(SessionMode.Practice, ""), -550);
            Back(p, ShowMain);
        }

        /// <summary>Practice list: every registered, playable trial the local save has opened (story order).</summary>
        void BuildPractice()
        {
            if (_practicePanel != null) { _panels.Remove("practice"); Destroy(_practicePanel.gameObject); }
            var p = Panel("practice");
            _practicePanel = p;
            Heading(p, "練習", "Practice");
            Body(p, "Info", "猶予も印もかからない。試練は物語が進むと開く。\n<size=80%><color=#E8E6E1B4>No Grace or Seals at stake. Trials open as the story reaches them.</color></size>", new Vector2(0, -150), new Vector2(1180, 90), 28);
            var seals = new HashSet<string>(SaveSystem.Data.seals);
            float y = -260;
            int shown = 0;
            foreach (var d in HollowHours.Loop.TrialRegistry.All)
            {
                if (d == null || !HollowHours.Loop.TrialRegistry.IsPlayable(d) || shown >= 4) continue;
                bool open = HollowHours.Loop.Progression.IsUnlocked(d, seals) || seals.Contains(d.Id);
                string id = d.Id;
                string house = $"{HollowHours.Loop.HouseInfo.JP(d.House)} {HollowHours.Loop.HouseInfo.Roman(d.Rank)}";
                var b = Option(p, open ? $"「{d.TitleJP}」" : "？？？", open ? d.TitleEN : "Locked",
                               open ? $"{house}  ·  {(seals.Contains(d.Id) ? "印あり" : "未踏")}" : $"第{HollowHours.Loop.Progression.ChapterOf(d)}章で開く",
                               open ? $"{d.House} {HollowHours.Loop.HouseInfo.Roman(d.Rank)}  ·  {(seals.Contains(d.Id) ? "Seal earned" : "Not yet cleared")}" : $"Opens in chapter {HollowHours.Loop.Progression.ChapterOf(d)}",
                               () => StartSolo(SessionMode.Practice, id), y);
                b.interactable = open;
                y -= 150; shown++;
            }
            if (shown == 0) Body(p, "None", "まだ試練がない。  <size=80%><color=#E8E6E1B4>No trials are registered yet.</color></size>", new Vector2(0, -280), new Vector2(1180, 50));
            Back(p, () => Show("solo"));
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
            var bOnline = Option(p, "オンライン", "Online — room code",
                online ? "どこにいる仲間も、短いルームコードで参加できる。" : "このビルドでは、オンラインの部屋はまだ使えない。",
                online ? "Friends anywhere join with a short room code." : "Online rooms are not set up in this build yet.",
                () => { SessionService.Instance.HostOnline(); StartCoroutine(GoLobbyWhenConnected()); }, -170, online);
            bOnline.interactable = online;
            Option(p, "ローカルネットワーク", "Local network — IP", "同じWi-Fiの仲間が、この端末のIPアドレスで参加する。",
                "Friends on the same Wi-Fi join with this device's IP address.", () => { if (SessionService.Instance.StartHostLan()) Show("lobby"); }, -360, !online);
            Body(p, "Players", "2〜6人で遊べる。  <size=80%><color=#E8E6E1B4>2–6 survivors per room.</color></size>", new Vector2(0, -560), new Vector2(1180, 44), 28);
            Back(p, ShowMain);
        }

        void BuildJoin()
        {
            var p = Panel("join");
            Heading(p, "部屋に入る", "Join a room");
            var online = SessionService.OnlineConfigured;
            var cl = HudKit.Caps(p, "CodeLabel", 22, TextAnchor.UpperLeft, HudKit.InkDim, 20f);
            Place(cl.rect, new Vector2(0, 1), new Vector2(0, -170), new Vector2(1180, 30), new Vector2(0, 1));
            cl.text = online ? "ルームコード  Room code" : "ルームコード  Room code  —  not set up in this build";
            _codeField = Field(p, "Code", "ABC123", new Vector2(0, -208), new Vector2(560, 110), TMP_InputField.ContentType.Alphanumeric);
            _codeField.characterLimit = 8;
            var bj = Btn(p, "コードで参加", "Join with code", () => { SessionService.Instance.JoinOnline(_codeField.text); StartCoroutine(GoLobbyWhenConnected()); }, new Vector2(590, -208), new Vector2(440, 110), online);
            bj.interactable = online; _codeField.interactable = online;
            var il = HudKit.Caps(p, "IpLabel", 22, TextAnchor.UpperLeft, HudKit.InkDim, 20f);
            Place(il.rect, new Vector2(0, 1), new Vector2(0, -372), new Vector2(1180, 30), new Vector2(0, 1));
            il.text = "ホストのIPアドレス（同じWi-Fi）  Host's IP address (same Wi-Fi)";
            _ipField = Field(p, "Ip", "192.168.1.20", new Vector2(0, -410), new Vector2(560, 110), TMP_InputField.ContentType.Standard);
            _ipField.text = string.IsNullOrEmpty(SaveSystem.Data.lastJoinIp) ? "" : SaveSystem.Data.lastJoinIp;
            Btn(p, "IPで参加", "Join by IP", () => { if (SessionService.Instance.JoinLan(_ipField.text)) StartCoroutine(GoLobbyWhenConnected()); }, new Vector2(590, -410), new Vector2(440, 110), !online);
            Body(p, "Tip", "ホストの画面のロビーに、コードかIPが表示されている。同じPCで試すなら 127.0.0.1。\n<size=82%><color=#E8E6E1B4>The host's lobby shows the code or IP. Testing on one PC: 127.0.0.1</color></size>", new Vector2(0, -560), new Vector2(1180, 90), 26);
            Back(p, ShowMain);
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
            var p = Panel("lobby", Area.Wide);
            Heading(p, "ロビー", "Lobby");
            _lobbyAddressLabel = HudKit.Caps(p, "AddressLabel", 22, TextAnchor.UpperLeft, HudKit.InkDim, 20f);
            Place(_lobbyAddressLabel.rect, new Vector2(0, 1), new Vector2(480, -8), new Vector2(900, 30), new Vector2(0, 1));
            _lobbyAddress = HudKit.Text(p, "Address", 72, TextAnchor.UpperLeft, HudKit.Face.Mono, HudKit.Lcd);
            Place(_lobbyAddress.rect, new Vector2(0, 1), new Vector2(476, -38), new Vector2(1000, 90), new Vector2(0, 1));
            _lobbyHint = HudKit.Text(p, "Hint", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(_lobbyHint.rect, new Vector2(0, 1), new Vector2(480, -124), new Vector2(1100, 62), new Vector2(0, 1));

            _lobbyGrid = HudKit.Rect(p, "Players", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -190), new Vector2(1600, 520));
            _lobbyEmpty = HudKit.Text(p, "Empty", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            _lobbyEmpty.text = "";

            // right column: destination + actions
            _lobbyDestCol = HudKit.Rect(p, "Dest", new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(0, -190), new Vector2(470, 600));
            var dl = HudKit.Caps(_lobbyDestCol, "DestLabel", 22, TextAnchor.UpperLeft, HudKit.InkDim, 20f);
            Place(dl.rect, new Vector2(0, 1), new Vector2(0, 0), new Vector2(470, 30), new Vector2(0, 1));
            dl.text = "行き先  Destination";
            _btnDestTrain = Btn(_lobbyDestCol, "夜を始める", "Begin the night", () => NetSession.Instance?.SetModeRpc(SessionMode.Campaign, ""), new Vector2(0, -40), new Vector2(470, 104));
            _btnPractice = Btn(_lobbyDestCol, "練習：試練を選ぶ", "Practice — next trial", CyclePractice, new Vector2(0, -156), new Vector2(470, 104));
            _btnDestAlley = Btn(_lobbyDestCol, "渋谷の路地", "Free roam", () => NetSession.Instance?.SetModeRpc(SessionMode.Practice, ""), new Vector2(0, -272), new Vector2(470, 104));
            _lobbyDest = HudKit.Text(_lobbyDestCol, "DestText", 28, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_lobbyDest.rect, new Vector2(0, 1), new Vector2(0, -392), new Vector2(470, 120), new Vector2(0, 1));
            _lobbyDest.tmp.textWrappingMode = TextWrappingModes.Normal;

            // bottom row
            _btnReady = Btn(p, "準備完了", "Ready", ToggleReady, new Vector2(0, 0), new Vector2(470, 116), true, new Vector2(1, 0));
            _btnStart = Btn(p, "出発", "Start", () => NetSession.Instance?.StartGameRpc(), new Vector2(0, 0), new Vector2(470, 116), true, new Vector2(1, 0));
            _btnLobbySurvivor = Btn(p, "サバイバー", "Survivor", () => { _survivorReturn = "lobby"; Show("survivor"); }, new Vector2(0, 0), new Vector2(320, 104), false, new Vector2(0, 0));
            _btnLobbyLeave = Btn(p, "退出", "Leave", () => SessionService.Instance?.Leave("lobby leave"), new Vector2(340, 0), new Vector2(240, 104), false, new Vector2(0, 0));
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
            if (s.TryGet(nm.LocalClientId, out var m)) { s.SetReadyRpc(!m.Ready); Haptics.Bump(); }
        }

        RectTransform LobbyCard(int i)
        {
            while (_lobbyCards.Count <= i)
            {
                var r = HudKit.Rect(_lobbyGrid, "Card" + _lobbyCards.Count, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), Vector2.zero, new Vector2(520, 150));
                var plate = HudKit.Image(r, "Plate", HudKit.Plate, HudKit.RoundedSprite); plate.type = Image.Type.Sliced;
                HudKit.Stretch(plate.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
                var stripe = HudKit.Image(r, "Stripe", HudKit.Ink);
                HudKit.Stretch(stripe.rectTransform, new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 14), new Vector2(5, -14));
                var pr = HudKit.Rect(r, "Portrait", new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(22, 0), new Vector2(118, 118));
                var raw = pr.gameObject.AddComponent<RawImage>(); raw.raycastTarget = false;
                var name = HudKit.Text(r, "Name", 34, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
                Place(name.rect, new Vector2(0, 1), new Vector2(160, -18), new Vector2(340, 46), new Vector2(0, 1));
                var surv = HudKit.Text(r, "Surv", 22, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
                Place(surv.rect, new Vector2(0, 1), new Vector2(160, -64), new Vector2(340, 30), new Vector2(0, 1));
                var state = HudKit.Caps(r, "State", 20, TextAnchor.LowerLeft, HudKit.Ink, 14f);
                Place(state.rect, new Vector2(0, 0), new Vector2(160, 16), new Vector2(340, 30), new Vector2(0, 0));
                _lobbyCards.Add(r);
            }
            return _lobbyCards[i];
        }

        static HText TextOf(RectTransform card, string child)
        {
            var t = card.Find(child);
            var tmp = t != null ? t.GetComponent<TMP_Text>() : null;
            return tmp != null ? new HText(t.gameObject, tmp, null) : null;
        }

        void RefreshLobby()
        {
            if (_panel != "lobby" || _lobbyGrid == null) return;
            var s = NetSession.Instance; var nm = NetworkManager.Singleton;
            if (s == null || nm == null || !nm.IsListening)
            {
                foreach (var c in _lobbyCards) c.gameObject.SetActive(false);
                _lobbyAddress.text = "";
                _lobbyEmpty.text = "接続中…  <size=80%><color=#E8E6E1B4>Connecting…</color></size>";
                Place(_lobbyEmpty.rect, new Vector2(0, 1), new Vector2(0, -190), new Vector2(1200, 44), new Vector2(0, 1));
                return;
            }
            var ss = SessionService.Instance;
            string addr = s.Address.Value.ToString();
            bool online = ss != null && (ss.CurrentMode == SessionService.Mode.HostOnline || ss.CurrentMode == SessionService.Mode.JoinOnline);
            bool solo = ss != null && ss.CurrentMode == SessionService.Mode.Solo;
            _lobbyAddressLabel.text = online ? "ルームコード  Room code" : solo ? "ひとりで  Solo" : "IPアドレス  IP address";
            _lobbyAddress.text = solo ? "" : addr;
            // two lines (JP, then EN) — one long line wrapped into the player cards below
            _lobbyHint.text = online ? "仲間は「部屋に入る」でこのコードを入力。\n<size=92%><color=#E8E6E1B4>Friends: Join a room → enter this code.</color></size>"
                            : solo ? "" : "同じWi-Fiの仲間は「部屋に入る」でこのIPを入力。\n<size=92%><color=#E8E6E1B4>Friends on the same Wi-Fi: Join a room → enter this IP.</color></size>";

            // layout: 3 columns on wide phones, 2 on 16:9
            float width = _lobbyGrid.parent is RectTransform pr ? pr.rect.width : 2100f;
            float gridW = Mathf.Max(800f, width - 470f - 60f);
            int cols = gridW >= 1590f ? 3 : 2;
            float gap = 24f, cw = Mathf.Min(520f, (gridW - gap * (cols - 1)) / cols), ch = 150f;
            _lobbyGrid.sizeDelta = new Vector2(gridW, 2 * ch + gap);

            var cat = SurvivorCatalog.Load();
            var list = new List<LobbyMember>();
            foreach (var m in s.Members) list.Add(m);
            list.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                var card = LobbyCard(i);
                card.gameObject.SetActive(true);
                card.sizeDelta = new Vector2(cw, ch);
                card.anchoredPosition = new Vector2((cw + gap) * (i % cols), -(ch + gap) * (i / cols));
                var e = cat != null ? cat.Get(m.Survivor) : null;
                bool host = m.ClientId == NetworkManager.ServerClientId;
                bool me = m.ClientId == nm.LocalClientId;
                var colr = GameHUD.PlayerColour(m.Slot);
                card.Find("Stripe").GetComponent<Image>().color = colr;
                var raw = card.Find("Portrait").GetComponent<RawImage>();
                raw.texture = e != null ? e.Portrait : null;
                raw.color = e != null && e.Portrait != null ? Color.white : new Color(0.2f, 0.2f, 0.22f, 1f);
                var nmT = TextOf(card, "Name"); if (nmT != null) { nmT.text = m.Name.ToString() + (me ? "  <size=62%><color=#E8E6E1B4>あなた YOU</color></size>" : ""); nmT.rect.sizeDelta = new Vector2(cw - 180f, 46f); }
                var sv = TextOf(card, "Surv"); if (sv != null) sv.text = e != null ? $"{e.NameJP}  ·  {e.NameEN}" : $"サバイバー {m.Survivor + 1}  ·  Survivor {m.Survivor + 1}";
                var st = TextOf(card, "State");
                if (st != null)
                {
                    st.text = host ? "ホスト  Host" : m.Ready ? "準備完了  Ready" : "準備中…  Not ready";
                    st.color = host ? colr : m.Ready ? HudKit.Ink : HudKit.InkFaint;
                }
            }
            for (int i = list.Count; i < _lobbyCards.Count; i++) _lobbyCards[i].gameObject.SetActive(false);
            // empty state: you are alone in a hosted room
            bool alone = list.Count <= 1 && !solo;
            _lobbyEmpty.text = alone ? "仲間を待っている。コードかIPを伝えよう。ひとりでも出発できる。\n<size=82%><color=#E8E6E1B4>Waiting for friends — share the code or IP above. You can also start alone.</color></size>" : "";
            Place(_lobbyEmpty.rect, new Vector2(0, 1), new Vector2(cw + gap, -205), new Vector2(Mathf.Max(400f, gridW - cw - gap), 100), new Vector2(0, 1));
            _lobbyEmpty.tmp.textWrappingMode = TextWrappingModes.Normal;

            bool isHost = nm.IsHost;
            string pt = s.PracticeTrial.Value.ToString();
            var pdef = HollowHours.Loop.TrialRegistry.Find(pt);
            string dest = s.Mode.Value == SessionMode.Campaign ? "夜を始める\n<size=80%><color=#E8E6E1B4>Begin the night — Grace and Seals count</color></size>"
                        : pdef != null ? $"練習：「{pdef.TitleJP}」\n<size=80%><color=#E8E6E1B4>Practice: {pdef.TitleEN} — nothing at stake</color></size>"
                        : "渋谷の路地（自由探索）\n<size=80%><color=#E8E6E1B4>Shibuya alley — free roam</color></size>";
            _lobbyDest.text = dest + (isHost ? "" : "\n<size=72%><color=#E8E6E170>ホストが決める  The host chooses</color></size>");
            _btnDestAlley.gameObject.SetActive(isHost); _btnDestTrain.gameObject.SetActive(isHost); _btnPractice.gameObject.SetActive(isHost);
            Place(_lobbyDest.rect, new Vector2(0, 1), new Vector2(0, isHost ? -392 : -40), new Vector2(470, 160), new Vector2(0, 1));
            _btnStart.gameObject.SetActive(isHost); _btnReady.gameObject.SetActive(!isHost);
            _btnStart.interactable = s.AllReady && !s.InGame.Value;
            HudKit.SetButtonText(_btnStart, s.AllReady ? "出発" : "全員の準備を待っている", s.AllReady ? "Start" : "Waiting for everyone");
            if (s.TryGet(nm.LocalClientId, out var mine))
            {
                HudKit.SetButtonText(_btnReady, mine.Ready ? "準備完了 ✓" : "準備完了", mine.Ready ? "Ready ✓" : "Ready");
                HudKit.SetSelected(_btnReady, mine.Ready);
            }
            HudKit.SetSelected(_btnDestAlley, s.Mode.Value == SessionMode.Practice && pdef == null);
            HudKit.SetSelected(_btnPractice, s.Mode.Value == SessionMode.Practice && pdef != null);
            HudKit.SetSelected(_btnDestTrain, s.Mode.Value == SessionMode.Campaign);
            if (pdef != null) HudKit.SetButtonText(_btnPractice, $"練習：「{pdef.TitleJP}」", "Practice — next trial");
        }

        // ---------------------------------------------------------------- survivor
        void BuildSurvivor()
        {
            var p = Panel("survivor", Area.Wide);
            Heading(p, "サバイバー", "Choose your survivor");
            var pr = HudKit.Rect(p, "Portrait", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -170), new Vector2(520, 520));
            var frame = HudKit.Image(pr, "Frame", new Color(1, 1, 1, 0.06f), HudKit.RoundedSprite); frame.type = Image.Type.Sliced;
            HudKit.Stretch(frame.rectTransform, Vector2.zero, Vector2.one, new Vector2(-6, -6), new Vector2(6, 6));
            _survivorPortrait = pr.gameObject.AddComponent<RawImage>(); _survivorPortrait.raycastTarget = false;
            var shade = HudKit.Image(pr, "Shade", new Color(0, 0, 0, 0.5f), HudKit.GradientSprite);
            HudKit.Stretch(shade.rectTransform, Vector2.zero, new Vector2(1, 0.35f), Vector2.zero, Vector2.zero);

            _survivorNameJP = HudKit.Text(p, "NameJP", 72, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(_survivorNameJP.rect, new Vector2(0, 1), new Vector2(580, -170), new Vector2(1200, 96), new Vector2(0, 1));
            _survivorNameEN = HudKit.Caps(p, "NameEN", 26, TextAnchor.UpperLeft, HudKit.InkDim, 30f);
            Place(_survivorNameEN.rect, new Vector2(0, 1), new Vector2(584, -272), new Vector2(1200, 36), new Vector2(0, 1));
            _survivorBlurb = HudKit.Text(p, "Blurb", 30, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_survivorBlurb.rect, new Vector2(0, 1), new Vector2(584, -330), new Vector2(1100, 100), new Vector2(0, 1));
            _survivorBlurb.tmp.textWrappingMode = TextWrappingModes.Normal;
            _survivorStrip = HudKit.Rect(p, "Strip", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(584, -450), new Vector2(1200, 170));

            var nl = HudKit.Caps(p, "NameLabel", 22, TextAnchor.LowerLeft, HudKit.InkDim, 20f);
            Place(nl.rect, new Vector2(0, 0), new Vector2(584, 120), new Vector2(600, 30), new Vector2(0, 0));
            nl.text = "あなたの名前  Your name";
            _nameField = Field(p, "Name", "Survivor", new Vector2(584, -0), new Vector2(560, 104), TMP_InputField.ContentType.Standard);
            Place((RectTransform)_nameField.transform, new Vector2(0, 0), new Vector2(584, 0), new Vector2(560, 104), new Vector2(0, 0));
            _nameField.characterLimit = 16;
            _nameField.onEndEdit.AddListener(v =>
            {
                SessionService.PlayerName = v;
                NetSession.Instance?.SetNameRpc(SessionService.PlayerName);
            });
            Btn(p, "決定", "Done", () => Show(_survivorReturn), new Vector2(0, 0), new Vector2(340, 110), true, new Vector2(1, 0));
        }

        void FillSurvivors()
        {
            foreach (Transform c in _survivorStrip) Destroy(c.gameObject);
            var cat = SurvivorCatalog.Load();
            int n = cat != null && cat.Count > 0 ? cat.Count : 6;
            int sel = SessionService.SurvivorChoice;
            float w = 156, gap = 18;
            float avail = _survivorStrip.parent is RectTransform pp ? pp.rect.width - 584f : 1200f;
            if (n * (w + gap) > avail) w = Mathf.Max(96f, avail / n - gap);
            for (int i = 0; i < n; i++)
            {
                int idx = i;
                var e = cat != null && cat.Count > 0 ? cat.Get(i) : null;
                var r = HudKit.Rect(_survivorStrip, "S" + i, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2((w + gap) * i, 0), new Vector2(w, w));
                var bg = r.gameObject.AddComponent<Image>();
                bg.sprite = HudKit.RoundedSprite; bg.type = Image.Type.Sliced;
                bg.color = idx == sel ? HudKit.Ink : new Color(1, 1, 1, 0.1f);
                var b = r.gameObject.AddComponent<Button>();
                b.onClick.AddListener(() => PickSurvivor(idx));
                b.targetGraphic = bg;
                var fx = r.gameObject.AddComponent<ButtonFx>();
                var pr = HudKit.Rect(r, "Portrait", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
                HudKit.Stretch(pr, Vector2.zero, Vector2.one, new Vector2(5, 5), new Vector2(-5, -5));
                var raw = pr.gameObject.AddComponent<RawImage>();
                raw.raycastTarget = false;
                if (e != null && e.Portrait != null) raw.texture = e.Portrait;
                else raw.color = new Color(0.2f, 0.2f, 0.22f, 1f);
                if (idx != sel) { var dim = HudKit.Image(pr, "Dim", new Color(0, 0, 0, 0.35f)); HudKit.Stretch(dim.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero); }
                var nj = HudKit.Text(r, "NameJP", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, idx == sel ? HudKit.Ink : HudKit.InkDim);
                Place(nj.rect, new Vector2(0.5f, 0), new Vector2(0, -8), new Vector2(w + gap, 30), new Vector2(0.5f, 1));
                nj.text = e != null ? FirstName(e.NameJP) : $"{i + 1}";
            }
            var cur = cat != null ? cat.Get(sel) : null;
            _survivorPortrait.texture = cur != null ? cur.Portrait : null;
            _survivorPortrait.color = cur != null && cur.Portrait != null ? Color.white : new Color(0.16f, 0.16f, 0.18f, 1f);
            _survivorNameJP.text = cur != null ? cur.NameJP : $"サバイバー {sel + 1}";
            _survivorNameEN.text = cur != null ? cur.NameEN : $"Survivor {sel + 1}";
            _survivorBlurb.text = cur != null && !string.IsNullOrEmpty(cur.Blurb) ? cur.Blurb : "見た目だけが変わる。能力の差はない。\n<size=82%><color=#E8E6E1B4>Looks only — every survivor plays the same.</color></size>";
            _nameField.text = SessionService.PlayerName;
        }

        static string FirstName(string jp)
        {
            if (string.IsNullOrEmpty(jp)) return "";
            int sp = jp.IndexOfAny(new[] { ' ', '　' });
            return sp > 0 ? jp.Substring(sp + 1) : jp;
        }

        void PickSurvivor(int i)
        {
            SessionService.SurvivorChoice = i;
            NetSession.Instance?.SetSurvivorRpc(i);
            FillSurvivors();
        }

        // ---------------------------------------------------------------- settings
        /// <summary>Settings live in the pause menu (Prefabs/UI/TouchHUD, part of Systems): open it in settings-only mode.
        /// The built-in panel below is only a fallback when that prefab is missing.</summary>
        void OpenSettings()
        {
            if (PauseMenu.OpenSettingsOnly()) return;
            Show("settings");
        }

        void BuildSettings()
        {
            var p = Panel("settings");
            Heading(p, "設定", "Settings");
            _settingsText = Body(p, "Values", "", new Vector2(0, -170), new Vector2(600, 560), 30);
            float x = 640, y = -170, s = 96;
            Vector2 sz = new Vector2(300, 84);
            Btn(p, "カメラ", "TPP / FPP", () => { GameSettings.Camera = GameSettings.Camera == CameraMode.ThirdPerson ? CameraMode.FirstPerson : CameraMode.ThirdPerson; RefreshSettings(); }, new Vector2(x, y), sz); y -= s;
            Btn(p, "", "Look −", () => { GameSettings.LookSensitivity -= 0.1f; RefreshSettings(); }, new Vector2(x, y), new Vector2(145, 84));
            Btn(p, "", "Look +", () => { GameSettings.LookSensitivity += 0.1f; RefreshSettings(); }, new Vector2(x + 155, y), new Vector2(145, 84)); y -= s;
            Btn(p, "上下反転", "Invert", () => { GameSettings.InvertY = !GameSettings.InvertY; RefreshSettings(); }, new Vector2(x, y), sz); y -= s;
            Btn(p, "字幕", "Subtitles", () => { GameSettings.Subtitles = !GameSettings.Subtitles; RefreshSettings(); }, new Vector2(x, y), sz); y -= s;
            Btn(p, "", "Vol −", () => { GameSettings.MasterVolume -= 0.1f; RefreshSettings(); }, new Vector2(x, y), new Vector2(145, 84));
            Btn(p, "", "Vol +", () => { GameSettings.MasterVolume += 0.1f; RefreshSettings(); }, new Vector2(x + 155, y), new Vector2(145, 84)); y -= s;
            Btn(p, "画質", "Quality", () => { GameSettings.Quality = (QualityPreset)(((int)GameSettings.Quality + 1) % 3); RefreshSettings(); }, new Vector2(x, y), sz);
            Back(p, () => { GameSettings.Save(); ShowMain(); });
        }

        void RefreshSettings()
        {
            if (_settingsText == null) return;
            string V(string s) => $"<size=80%><color=#E8E6E1B4>{s}</color></size>";
            _settingsText.text =
                $"カメラ  {V(GameSettings.Camera == CameraMode.ThirdPerson ? "三人称 Third person" : "一人称 First person")}\n" +
                $"視点感度  {V(GameSettings.LookSensitivity.ToString("0.0"))}\n" +
                $"上下反転  {V(GameSettings.InvertY ? "オン On" : "オフ Off")}\n" +
                $"字幕  {V(GameSettings.Subtitles ? "オン On" : "オフ Off")}\n" +
                $"音量  {V(Mathf.RoundToInt(GameSettings.MasterVolume * 100) + "%")}\n" +
                $"画質  {V(GameSettings.Quality.ToString())}";
        }

        // ---------------------------------------------------------------- credits
        void BuildCredits()
        {
            var p = Panel("credits");
            Heading(p, "クレジット", "Credits");
            var view = HudKit.Rect(p, "View", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(0, -170), new Vector2(0, 560));
            view.offsetMin = new Vector2(0, view.offsetMin.y); view.offsetMax = new Vector2(0, view.offsetMax.y);
            view.gameObject.AddComponent<RectMask2D>();
            var img = view.gameObject.AddComponent<Image>(); img.color = new Color(0, 0, 0, 0.01f);
            var content = HudKit.Rect(view, "Content", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 1), Vector2.zero, new Vector2(0, 2600));
            var t = HudKit.Text(content, "Text", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            HudKit.Stretch(t.rect, Vector2.zero, Vector2.one, new Vector2(0, 0), new Vector2(-20, 0));
            if (t.tmp != null) t.tmp.textWrappingMode = TextWrappingModes.Normal;
            t.text = CreditsBody();
            _creditsContent = content; _creditsBody = t;
            var sr = view.gameObject.AddComponent<ScrollRect>();
            sr.content = content; sr.horizontal = false; sr.movementType = ScrollRect.MovementType.Clamped; sr.scrollSensitivity = 30f;
            Back(p, ShowMain);
        }

        string CreditsBody()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("HOLLOW HOURS — an original game. Fictional places, brands and people.\n");
            sb.Append("<color=#E8E6E1B4>Netcode: Unity Netcode for GameObjects, Unity Transport, Unity Multiplayer Services.</color>\n");
            foreach (var raw in (creditsText ?? "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#")) { sb.Append("\n<size=120%>").Append(Clean(line.TrimStart('#', ' '))).Append("</size>\n"); continue; }
                if (!line.StartsWith("|")) { sb.Append("<color=#E8E6E1B4>").Append(Clean(line)).Append("</color>\n"); continue; }
                var cells = line.Trim('|').Split('|');
                if (cells.Length < 2 || cells[0].Trim().StartsWith("---") || cells[0].Trim() == "Asset" || cells[0].Contains("~~")) continue;
                string C(int i) => i < cells.Length ? Clean(cells[i]) : "";
                string asset = Short(C(0), 150), source = Short(C(1), 90), author = C(2), licence = C(3);
                sb.Append("\n").Append(asset).Append('\n');
                sb.Append("<size=84%><color=#E8E6E1B4>").Append(author);
                if (licence.Length > 0) sb.Append("  ·  ").Append(licence);
                if (source.Length > 0) sb.Append("  ·  ").Append(source);
                sb.Append("</color></size>\n");
            }
            return sb.ToString();
        }

        static string Clean(string s) => s.Replace("**", "").Replace("`", "").Replace("~~", "").Replace("<", "‹").Replace(">", "›").Trim();
        static string Short(string s, int max)
        {
            int cut = s.IndexOf(" — ", StringComparison.Ordinal);
            if (cut > 12) s = s.Substring(0, cut);
            int par = s.IndexOf(" (", StringComparison.Ordinal);
            if (par > 12) s = s.Substring(0, par);
            return s.Length > max ? s.Substring(0, max - 1) + "…" : s;
        }

        void SizeCredits()
        {
            if (_creditsContent == null || _creditsBody == null || _creditsBody.tmp == null) return;
            var view = (RectTransform)_creditsContent.parent;
            float w = Mathf.Max(400f, view.rect.width - 20f);
            float h = _creditsBody.tmp.GetPreferredValues(_creditsBody.tmp.text, w, 0f).y + 40f;
            _creditsContent.sizeDelta = new Vector2(_creditsContent.sizeDelta.x, h);
        }

        // ================================================================== navigation
        public void ShowMain() => Show("main");

        /// <summary>Show a panel by id: main, solo, practice, host, join, lobby, survivor, settings, credits.</summary>
        public void Show(string id)
        {
            if (id == "practice" && _practicePanel == null) BuildPractice();
            _panel = id;
            bool wide = id == "lobby" || id == "survivor";
            foreach (var kv in _panels)
            {
                bool on = kv.Key == id || (kv.Key == "main" && !wide && IsLeftMenuVisible(id));
                var up = kv.Value.GetComponent<UIPanel>();
                if (up != null) up.Show(on); else kv.Value.gameObject.SetActive(on);
            }
            if (id == "survivor") FillSurvivors();
            if (id == "settings") RefreshSettings();
            if (id == "credits") SizeCredits();
            if (id == "lobby") RefreshLobby();
            if (id == "main" || id == "solo" || id == "host" || id == "join") RefreshStatus();
            // gamepad / keyboard: focus the first control of the new panel
            if (EventSystem.current != null && (Gamepad.current != null || Keyboard.current != null) && !Application.isMobilePlatform)
            {
                Selectable first = null;
                if (id == "main") first = _firstMain;
                else if (_panels.TryGetValue(id, out var p)) first = p.GetComponentInChildren<Selectable>();
                EventSystem.current.SetSelectedGameObject(first != null ? first.gameObject : null);
            }
        }

        static bool IsLeftMenuVisible(string id) => id == "main" || id == "solo" || id == "practice" || id == "host" || id == "join" || id == "settings" || id == "credits";

        /// <summary>Status line (bottom-left). Empty hides it. Kept for tools/tests.</summary>
        public void SetStatus(string s)
        {
            if (_statusRow == null) return;
            bool on = !string.IsNullOrEmpty(s);
            _statusRow.gameObject.SetActive(on);
            if (on) _statusText.text = s;
        }

        /// <summary>A notice card (bottom-right): Japanese line above the English one. Stays ~10 s or until tapped.</summary>
        public void ShowError(string jp, string en)
        {
            if (_notice == null) return;
            SetStatus(""); // the error ends whatever was in progress: one message, not the same one twice
            _noticeJP.text = jp ?? ""; _noticeEN.text = en ?? "";
            if (_noticeJP.tmp != null) _noticeJP.tmp.textWrappingMode = TextWrappingModes.Normal;
            if (_noticeEN.tmp != null) _noticeEN.tmp.textWrappingMode = TextWrappingModes.Normal;
            _notice.gameObject.SetActive(true);
            _noticeGroup.alpha = 0f;
            _noticeUntil = Time.unscaledTime + 10f;
            _noticePanel = _panel;
            Haptics.Bump();
            HollowHours.Audio.UISound.Play(HollowHours.Audio.UISoundKind.Error);
        }

        void ShowDisconnect(string reason)
        {
            var (jp, en) = Translate(reason);
            ShowError(jp, en);
        }

        /// <summary>SessionService messages are English; give each a natural Japanese line.</summary>
        static (string jp, string en) Translate(string s)
        {
            if (string.IsNullOrEmpty(s)) return ("", "");
            string jp;
            if (s.StartsWith("Could not reach the host")) jp = "ホストに接続できなかった。IPアドレスと、同じWi-Fiにいるかを確かめてほしい。";
            else if (s.StartsWith("The connection to the host was lost")) jp = "ホストとの接続が切れた。部屋が閉じられたのかもしれない。";
            else if (s.StartsWith("That isn't an IP address")) jp = "IPアドレスの形になっていない（例：192.168.1.20）。";
            else if (s.StartsWith("Could not open port")) jp = "部屋を開けなかった。この端末で、ほかのゲームが部屋を開いていないか確かめてほしい。";
            else if (s.StartsWith("Could not start a solo")) jp = "ひとりで始められなかった。";
            else if (s.StartsWith("Could not start the connection")) jp = "接続を始められなかった。";
            else if (s.StartsWith("Enter the room code")) jp = "ホストの画面に出ているルームコードを入力してほしい。";
            else if (s.StartsWith("Online room failed")) jp = "オンラインの部屋を開けなかった。";
            else if (s.StartsWith("Could not join")) jp = "部屋に入れなかった。コードを確かめて、もう一度試してほしい。";
            else if (s == SessionService.OnlineHelp || s.Contains("Unity")) jp = "このビルドでは、オンラインの部屋はまだ使えない。同じWi-Fiなら「ローカルネットワーク」で遊べる。";
            else if (s.ToLowerInvariant().Contains("full")) jp = "部屋が満員だった。";
            else jp = "接続できなかった。";
            return (jp, s);
        }

        static string BusyJP(string s)
        {
            if (s.StartsWith("Connecting to")) return "接続中…  ";
            if (s.StartsWith("Opening an online room")) return "オンラインの部屋を開いている…  ";
            if (s.StartsWith("Joining room")) return "部屋に入っている…  ";
            return "";
        }

        void RefreshStatus()
        {
            var ss = SessionService.Instance;
            if (ss == null) return;
            if (ss.Busy && !string.IsNullOrEmpty(ss.Status))
                SetStatus(BusyJP(ss.Status) + $"<size=82%><color=#E8E6E1B4>{ss.Status}</color></size>");
            else
            {
                SetStatus("");
                if (!string.IsNullOrEmpty(ss.Status) && !ss.Busy && _lastStatus != ss.Status)
                {
                    var (jp, en) = Translate(ss.Status);
                    ShowError(jp, en);
                }
            }
            _lastStatus = ss.Status;
        }
        string _lastStatus = "";

        float _refresh;
        void Update()
        {
            float now = Time.unscaledTime;
            _refresh -= Time.deltaTime;
            if (_refresh <= 0f) { _refresh = 0.5f; if (_panel == "lobby") RefreshLobby(); }
            // connection dropped while in the lobby
            if (_panel == "lobby")
            {
                var nm = NetworkManager.Singleton;
                if ((nm == null || !nm.IsListening) && (SessionService.Instance == null || !SessionService.Instance.Busy)) ShowMain();
            }
            // intro: fade from black, then the title settles in
            _introT += Time.unscaledDeltaTime;
            if (_fadeIn != null)
            {
                _fadeIn.alpha = 1f - HudKit.EaseInOut(_introT / 1.6f);
                if (_fadeIn.alpha <= 0f) _fadeIn.gameObject.SetActive(false);
            }
            if (_titleGroup != null)
            {
                // the big title belongs to the main menu: sub-screens put their own heading where it would collide
                bool wide = _panel != "main";
                float want = wide ? 0f : HudKit.EaseOut((_introT - 0.6f) / 1.4f);
                _titleGroup.alpha = wide ? HudKit.Damp(_titleGroup.alpha, 0f, 12f) : Mathf.Max(want, _introT > 2f ? HudKit.Damp(_titleGroup.alpha, 1f, 8f) : want);
            }
            if (_menuGroup != null) _menuGroup.alpha = HudKit.EaseOut((_introT - 1.0f) / 1.0f);
            if (_rightShade != null)
            {
                var c = _rightShade.color;
                c.a = Mathf.MoveTowards(c.a, _panel != "main" ? 0.8f : 0f, Time.unscaledDeltaTime * 3f);
                _rightShade.color = c;
            }
            if (_safeGroup != null)
            {
                bool covered = (PauseMenu.Current != null && PauseMenu.Current.IsOpen) || HollowHours.Loop.SealsCodex.IsOpen;
                _safeGroup.alpha = Mathf.MoveTowards(_safeGroup.alpha, covered ? 0f : 1f, Time.unscaledDeltaTime * 6f);
                _safeGroup.blocksRaycasts = !covered; _safeGroup.interactable = !covered;
            }
            if (_spinner != null && _statusRow.gameObject.activeSelf) _spinner.rectTransform.localRotation = Quaternion.Euler(0, 0, -now * 320f);
            if (_notice != null && _notice.gameObject.activeSelf)
            {
                // a notice belongs to the screen it was raised on (a join error must not sit over the lobby's address)
                if (_panel != _noticePanel) _noticeUntil = 0f;
                bool on = now < _noticeUntil;
                bool lobby = _panel == "lobby"; // the lobby's top-right is its address block: use the free bottom centre
                _notice.anchorMin = _notice.anchorMax = _notice.pivot = lobby ? new Vector2(0.5f, 0f) : new Vector2(1f, 1f);
                _notice.anchoredPosition = lobby ? new Vector2(80f, 150f) : new Vector2(-100f, -76f);
                _noticeGroup.alpha = Mathf.MoveTowards(_noticeGroup.alpha, on ? 1f : 0f, Time.unscaledDeltaTime * (on ? 5f : 3f));
                _noticeGroup.blocksRaycasts = on;
                if (!on && _noticeGroup.alpha <= 0f) _notice.gameObject.SetActive(false);
            }
            // gamepad back / Esc: return to the main menu
            var pad = Gamepad.current; var kb = Keyboard.current;
            bool back = (pad != null && pad.buttonEast.wasPressedThisFrame) || (kb != null && kb.escapeKey.wasPressedThisFrame);
            if (back && !(PauseMenu.Current != null && PauseMenu.Current.IsOpen) && !HollowHours.Loop.SealsCodex.IsOpen)
            {
                if (_panel == "practice") Show("solo");
                else if (_panel == "survivor") Show(_survivorReturn);
                else if (_panel != "main" && _panel != "lobby") ShowMain();
            }
        }
    }
}
