using System.Collections.Generic;
using System.Text;
using HollowHours.Core;
using HollowHours.Loop;
using HollowHours.Net;
using HollowHours.Trials;
using HollowHours.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace HollowHours.Game
{
    /// <summary>
    /// The game layer HUD (Systems child, built in code). Layout and rules: docs/UX.md.
    /// Quiet by default: Grace and the objective show at full strength when they change or matter, then settle back;
    /// trial readouts stay readable but dim. Draws Grace, objective, LCD-style trial readouts, subtitles (speaker colour,
    /// Japanese above English), toasts, tutorial hints, the downed / bleed-out / revive overlay, Shade UI, pings, teammate
    /// markers, the hunter danger cue, fades + the loading / trial title screen, and the result card.
    /// The TouchHUD (same owner) draws the touch controls, the context prompt and the hold ring.
    /// </summary>
    public class GameHUD : MonoBehaviour
    {
        public static GameHUD Instance { get; private set; }

        Canvas _canvas;
        RectTransform _root, _safe, _gameplay;
        CanvasGroup _gameplayGroup;
        Image _graceScrim;
        bool _subOnBoard;
        Image _black, _flash, _vignette;
        float _blackTarget, _blackSpeed = 1f, _blackDelay, _flashA, _flashDecay = 1f;
        readonly List<HText> _scalable = new List<HText>();

        // Grace (top left, beside the pause button)
        RectTransform _graceBlock;
        HText _graceLabel, _graceJP, _graceEN, _seals, _graceWarn;
        CanvasGroup _graceGroup;
        float _graceShowUntil;
        int _graceSeen = int.MinValue;

        // objective (top centre)
        RectTransform _objBlock;
        CanvasGroup _objGroup;
        HText _objJP, _objEN;
        Image _objRule;
        string _objSeen = "";
        float _objChangedAt = -99f;

        // trial readouts (top right)
        RectTransform _lcdPanel;
        CanvasGroup _lcdGroup;
        readonly List<(HText label, HText value)> _lcdRows = new List<(HText, HText)>();
        readonly List<TrialController.Readout> _readouts = new List<TrialController.Readout>();
        HText _variantsText;
        HText _hostBanner;
        Image _hostBannerPlate;

        // shared progress (e.g. both brakes)
        RectTransform _progress;
        HText _progressText;
        Image _progressBar;

        // subtitles
        RectTransform _subBlock;
        Image _subPlate;
        HText _subSpeaker, _subJP, _subEN;
        float _subUntil, _subShownAt;

        // toast (top centre, under the objective) + tutorial hint (left middle)
        RectTransform _toast;
        Image _toastPlate;
        HText _toastJP, _toastEN;
        float _toastUntil, _toastAt;
        RectTransform _hint;
        HText _hintLabel, _hintJP, _hintEN;
        float _hintUntil, _hintAt;
        const float HintSeconds = 6.5f;
        readonly Queue<(string jp, string en)> _hintQueue = new Queue<(string, string)>();

        // downed / dead (centre-low)
        RectTransform _downed;
        HText _downTitle, _downCaps, _downTimer, _downHint, _downRevive;
        Image _bleedRing, _reviveRing;
        Button _selfRevive;
        Image _selfReviveBar;
        bool _selfHolding;
        float _selfHoldT;
        VitalState _lastLocalState = VitalState.Alive;

        // reviving someone
        RectTransform _reviving;
        HText _revivingText;
        Image _revivingBar;

        // ping
        RectTransform _ping;
        HText _pingLabel;
        Vector3 _pingWorld;
        float _pingUntil;

        // Shade
        RectTransform _shade;
        HText _shadeTitle, _shadeWatching;
        Button _pingBtn, _shadeTap;

        // result card
        RectTransform _result;
        UIPanel _resultPanel;
        HText _resHouse, _resVerdictJP, _resVerdictEN, _resTitleJP, _resTitleEN, _resReason, _resTime, _resPlayers, _resGraceLabel, _resGrace, _resGraceSub, _resSeal, _resWait, _resVariants;
        Button _resRetry, _resLobby, _resLeave, _resDawn;
        float _resShownAt;

        // fallback pause (only when the player owner's pause menu is missing)
        RectTransform _pause;
        Button _pauseBtn;
        HText _devPrompt;
        Image _downScrim;

        TeammateMarkers _markers;
        ThreatCue _threat;
        LoadingScreen _loading;

        public bool GameplayVisible { get; private set; }

        void Awake()
        {
            Instance = this;
            Build();
            Subtitles.Line += OnSubtitle;
            Grace.Changed += RefreshGrace;
            UIPrefs.Changed += ApplyPrefs;
            ApplyPrefs();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Subtitles.Line -= OnSubtitle;
            Grace.Changed -= RefreshGrace;
            UIPrefs.Changed -= ApplyPrefs;
        }

        // ================================================================== build
        HText Txt(Transform parent, string name, float size, TextAnchor align, HudKit.Face face, Color c, bool scalable = true)
        {
            var t = HudKit.Text(parent, name, size, align, face, c);
            t.Shadow(); // world-overlaid: stays legible over neon and white signage
            if (scalable) _scalable.Add(t);
            return t;
        }

        void Build()
        {
            _canvas = HudKit.MakeCanvas(transform, "GameHUDCanvas", 20);
            _root = (RectTransform)_canvas.transform;

            _vignette = HudKit.Image(_root, "DownVignette", new Color(0.32f, 0f, 0.03f, 0f), HudKit.VignetteSprite);
            HudKit.Stretch(_vignette.rectTransform, Vector2.zero, Vector2.one, new Vector2(-80, -80), new Vector2(80, 80));

            var threatGo = HudKit.Fill(_root, "Threat");
            _threat = threatGo.gameObject.AddComponent<ThreatCue>();

            _safe = HudKit.Fill(_root, "Safe");
            _gameplay = HudKit.Fill(_safe, "Gameplay");
            _gameplayGroup = _gameplay.gameObject.AddComponent<CanvasGroup>();

            var markersGo = HudKit.Fill(_root, "Markers");
            _markers = markersGo.gameObject.AddComponent<TeammateMarkers>();

            BuildGrace();
            BuildObjective();
            BuildReadouts();
            BuildSubtitles();
            BuildToastAndHint();
            BuildDowned();
            BuildReviving();
            BuildPing();
            BuildShade();
            BuildFallbackPause();

            _devPrompt = Txt(_gameplay, "DevPrompt", 30, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_devPrompt.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 330), new Vector2(1000, 90));

            BuildResult(_root);

            _flash = HudKit.Image(_root, "Flash", new Color(1, 1, 1, 0));
            HudKit.Stretch(_flash.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _black = HudKit.Image(_root, "Black", new Color(0, 0, 0, 0));
            HudKit.Stretch(_black.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            var loadGo = HudKit.Fill(_root, "Loading");
            _loading = loadGo.gameObject.AddComponent<LoadingScreen>();
            _loading.Init(this);

            RefreshGrace();
            SetGameplayVisible(false);
        }

        void BuildGrace()
        {
            // to the right of the pause button (TouchHUD, top-left corner of the safe area)
            // soft dark pool behind the block (kept right of the pause button, which sits on the canvas below). It is a sibling,
            // not a child: the block dims at rest, but the pool must stay dark or the dimmed text washes out over white signs
            var scrimHolder = HudKit.Rect(_gameplay, "GraceScrim", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(150, -30), new Vector2(720, 200));
            _graceScrim = HudKit.Image(scrimHolder, "Scrim", new Color(0f, 0f, 0f, 0f), HudKit.GlowSprite);
            Place(_graceScrim.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(250, -62), new Vector2(820, 300), new Vector2(0.5f, 0.5f));
            _graceBlock = HudKit.Rect(_gameplay, "Grace", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(150, -30), new Vector2(720, 200));
            _graceGroup = _graceBlock.gameObject.AddComponent<CanvasGroup>(); _graceGroup.blocksRaycasts = false;
            _graceLabel = HudKit.Caps(_graceBlock, "Label", HudKit.SizeCaption, TextAnchor.UpperLeft, HudKit.InkDim, 22f);
            _graceLabel.Shadow();
            Place(_graceLabel.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(2, -6), new Vector2(600, 30));
            _graceLabel.text = "猶予  Grace";
            _graceJP = Txt(_graceBlock, "GraceJP", 44, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Accent, false);
            Place(_graceJP.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -34), new Vector2(330, 60));
            _graceEN = Txt(_graceBlock, "GraceEN", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim, false);
            Place(_graceEN.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(196, -48), new Vector2(420, 36));
            _seals = Txt(_graceBlock, "Seals", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkFaint, false);
            Place(_seals.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(2, -100), new Vector2(600, 32));
            _graceWarn = Txt(_gameplay, "GraceWarn", 28, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Accent);
            Place(_graceWarn.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(152, -168), new Vector2(760, 90));
        }

        void BuildObjective()
        {
            _objBlock = HudKit.Rect(_gameplay, "Objective", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -34), new Vector2(1060, 130));
            _objGroup = _objBlock.gameObject.AddComponent<CanvasGroup>(); _objGroup.blocksRaycasts = false;
            var os = HudKit.Image(_objBlock, "Scrim", new Color(0f, 0f, 0f, 0.55f), HudKit.GlowSprite);
            Place(os.rectTransform, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -56), new Vector2(1500, 240), new Vector2(0.5f, 0.5f));
            _objRule = HudKit.Rule(_objBlock, "Rule", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -2), new Vector2(64, 3), HudKit.Accent);
            _objJP = Txt(_objBlock, "ObjJP", 36, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_objJP.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -14), new Vector2(1060, 50), new Vector2(0.5f, 1));
            _objEN = Txt(_objBlock, "ObjEN", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_objEN.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -64), new Vector2(1060, 70), new Vector2(0.5f, 1));

            // REVIEW R6: the host has gone quiet (app backgrounded / connection failing)
            var hb = HudKit.Rect(_safe, "HostBanner", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -170), new Vector2(1300, 96));
            _hostBannerPlate = hb.gameObject.AddComponent<Image>();
            _hostBannerPlate.sprite = HudKit.RoundedSprite; _hostBannerPlate.type = Image.Type.Sliced; _hostBannerPlate.color = HudKit.Plate; _hostBannerPlate.raycastTarget = false;
            _hostBanner = Txt(hb, "Text", 28, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink);
            HudKit.Stretch(_hostBanner.rect, Vector2.zero, Vector2.one, new Vector2(30, 8), new Vector2(-30, -8));
            hb.gameObject.SetActive(false);

            // shared progress (e.g. both brakes)
            _progress = HudKit.Rect(_gameplay, "Progress", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -170), new Vector2(700, 80));
            _progressText = Txt(_progress, "Text", 28, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_progressText.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(700, 40), new Vector2(0.5f, 1));
            _progressBar = HudKit.Bar(_progress, "Bar", new Vector2(0, -14), new Vector2(560, 6), HudKit.Lcd);
        }

        void BuildReadouts()
        {
            _lcdPanel = HudKit.Rect(_gameplay, "LCD", new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-40, -30), new Vector2(360, 10));
            _lcdGroup = _lcdPanel.gameObject.AddComponent<CanvasGroup>(); _lcdGroup.blocksRaycasts = false;
            var lcdBack = _lcdPanel.gameObject.AddComponent<Image>();
            lcdBack.sprite = HudKit.RoundedSprite; lcdBack.type = Image.Type.Sliced; lcdBack.color = HudKit.LcdBack; lcdBack.raycastTarget = false;
            var edge = HudKit.Image(_lcdPanel, "Edge", new Color(HudKit.Lcd.r, HudKit.Lcd.g, HudKit.Lcd.b, 0.22f), HudKit.EdgeSprite);
            HudKit.Stretch(edge.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _variantsText = Txt(_gameplay, "Variants", 24, TextAnchor.UpperRight, HudKit.Face.Sans, HudKit.Accent);
            Place(_variantsText.rect, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-42, -260), new Vector2(620, 90), new Vector2(1, 1));
        }

        void BuildSubtitles()
        {
            _subBlock = HudKit.Rect(_safe, "Subtitles", new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 34), new Vector2(1160, 170));
            // subtitles are information (the night broadcast explains the rules while the Lantern board is up):
            // they draw above LoopHUD (40) and StoryOverlay (45), below the pause menu (60)
            var subCanvas = _subBlock.gameObject.AddComponent<Canvas>();
            subCanvas.overrideSorting = true; subCanvas.sortingOrder = 50;
            _subPlate = HudKit.Image(_subBlock, "Plate", new Color(0, 0, 0, 0.5f), HudKit.RoundedSprite);
            _subPlate.rectTransform.anchorMin = _subPlate.rectTransform.anchorMax = new Vector2(0.5f, 0);
            _subPlate.rectTransform.pivot = new Vector2(0.5f, 0);
            _subSpeaker = Txt(_subBlock, "Speaker", 26, TextAnchor.LowerCenter, HudKit.Face.Serif, HudKit.Ink, false);
            _subJP = Txt(_subBlock, "JP", 42, TextAnchor.LowerCenter, HudKit.Face.Sans, HudKit.Ink, false);
            _subEN = Txt(_subBlock, "EN", 32, TextAnchor.LowerCenter, HudKit.Face.Sans, new Color(HudKit.Ink.r, HudKit.Ink.g, HudKit.Ink.b, 0.82f), false);
            _subBlock.gameObject.SetActive(false);
        }

        void BuildToastAndHint()
        {
            _toast = HudKit.Rect(_gameplay, "Toast", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -258), new Vector2(900, 100));
            _toast.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;
            _toastPlate = HudKit.Image(_toast, "Plate", new Color(0.03f, 0.03f, 0.04f, 0.66f), HudKit.RoundedSprite);
            HudKit.Stretch(_toastPlate.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _toastJP = Txt(_toast, "JP", 32, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            _toastEN = Txt(_toast, "EN", 24, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            _toast.gameObject.SetActive(false);

            _hint = HudKit.Rect(_gameplay, "Hint", new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(64, 80), new Vector2(680, 150));
            _hint.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;
            var hp = HudKit.Image(_hint, "Plate", new Color(0.02f, 0.02f, 0.03f, 0.6f), HudKit.HGradientSprite);
            HudKit.Stretch(hp.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, 0), new Vector2(120, 0));
            var bar = HudKit.Image(_hint, "Bar", HudKit.Ink);
            bar.rectTransform.anchorMin = new Vector2(0, 0); bar.rectTransform.anchorMax = new Vector2(0, 1);
            bar.rectTransform.offsetMin = new Vector2(0, 14); bar.rectTransform.offsetMax = new Vector2(3, -14);
            _hintLabel = HudKit.Caps(_hint, "Label", HudKit.SizeCaption, TextAnchor.UpperLeft, HudKit.InkFaint, 20f);
            Place(_hintLabel.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(28, -14), new Vector2(600, 28));
            _hintLabel.text = "ヒント  Tip"; _hintLabel.Shadow();
            _hintJP = Txt(_hint, "JP", 32, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_hintJP.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(28, -46), new Vector2(620, 46));
            _hintEN = Txt(_hint, "EN", 25, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(_hintEN.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(28, -92), new Vector2(620, 70));
            _hint.gameObject.SetActive(false);
        }

        void BuildDowned()
        {
            _downed = HudKit.Rect(_safe, "Downed", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -60), new Vector2(1100, 560));
            // a dark pool behind the whole block: the red title and white text must read over lanterns and neon
            _downScrim = HudKit.Image(_downed, "Scrim", new Color(0f, 0f, 0f, 0.62f), HudKit.GlowSprite);
            Place(_downScrim.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 30), new Vector2(1900, 980), new Vector2(0.5f, 0.5f));
            _downTitle = Txt(_downed, "Title", 60, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.Accent, false);
            Place(_downTitle.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -16), new Vector2(1000, 80));
            _downCaps = HudKit.Caps(_downed, "Caps", 24, TextAnchor.MiddleCenter, HudKit.InkDim, 40f);
            _downCaps.Shadow();
            Place(_downCaps.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -98), new Vector2(1000, 32)); // 22 px clear of the title's descent, 20 above the ring
            _bleedRing = HudKit.Ring(_downed, "Bleed", new Vector2(0, 40), 190, HudKit.Accent, 0.16f);
            _reviveRing = HudKit.Ring(_downed, "Revive", new Vector2(0, 40), 150, HudKit.Ink, 0f);
            _downTimer = Txt(_downed, "Timer", 56, TextAnchor.MiddleCenter, HudKit.Face.Mono, HudKit.Ink, false);
            Place(_downTimer.rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 40), new Vector2(240, 80));
            _downHint = Txt(_downed, "Hint", 30, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_downHint.rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -122), new Vector2(1000, 110));
            _downRevive = Txt(_downed, "Revive", 30, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_downRevive.rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -196), new Vector2(1000, 44));
            // nobody standing to help: get up alone (uses the one revive) — press and hold
            _selfRevive = HudKit.Button(_downed, "SelfRevive", "長押しで自力で起き上がる", "Hold to get up on your own", null, new Vector2(860, 112));
            Place((RectTransform)_selfRevive.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, -40), new Vector2(860, 112), new Vector2(0.5f, 0));
            var trig = _selfRevive.gameObject.AddComponent<UnityEngine.EventSystems.EventTrigger>();
            AddTrigger(trig, UnityEngine.EventSystems.EventTriggerType.PointerDown, () => SetSelfHold(true));
            AddTrigger(trig, UnityEngine.EventSystems.EventTriggerType.PointerUp, () => SetSelfHold(false));
            AddTrigger(trig, UnityEngine.EventSystems.EventTriggerType.PointerExit, () => SetSelfHold(false));
            _selfReviveBar = HudKit.Bar(_selfRevive.transform, "Bar", new Vector2(0, -50), new Vector2(780, 5), HudKit.Accent);
            _selfRevive.gameObject.SetActive(false);
            _downed.gameObject.SetActive(false);
        }

        void BuildReviving()
        {
            _reviving = HudKit.Rect(_safe, "Reviving", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -150), new Vector2(760, 90));
            _revivingText = Txt(_reviving, "Text", 30, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_revivingText.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(760, 44), new Vector2(0.5f, 1));
            _revivingBar = HudKit.Bar(_reviving, "Bar", new Vector2(0, -18), new Vector2(480, 5), HudKit.Ink);
            _reviving.gameObject.SetActive(false);
        }

        void BuildPing()
        {
            _ping = HudKit.Rect(_root, "Ping", Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(60, 60));
            var pingImg = _ping.gameObject.AddComponent<Image>();
            pingImg.sprite = HudKit.DiamondSprite; pingImg.color = HudKit.Calm; pingImg.raycastTarget = false;
            _pingLabel = Txt(_ping, "Label", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_pingLabel.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, -8), new Vector2(420, 70), new Vector2(0.5f, 1));
            _ping.gameObject.SetActive(false);
        }

        void BuildShade()
        {
            _shade = HudKit.Fill(_safe, "Shade");
            _shadeTap = HudKit.Button(_shade, "TapToCycle", "", "", () => ShadeController.Local?.Next(), new Vector2(10, 10));
            HudKit.Stretch((RectTransform)_shadeTap.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            foreach (var g in _shadeTap.GetComponentsInChildren<Graphic>()) g.color = new Color(0, 0, 0, g.gameObject == _shadeTap.gameObject ? 0.001f : 0f);
            Destroy(_shadeTap.GetComponent<ButtonFx>());
            _shadeTitle = Txt(_shade, "Title", 40, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Calm, false);
            Place(_shadeTitle.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -36), new Vector2(1000, 56), new Vector2(0.5f, 1));
            _shadeWatching = Txt(_shade, "Watching", 30, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_shadeWatching.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -98), new Vector2(1200, 90), new Vector2(0.5f, 1));
            var next = HudKit.Button(_shade, "Next", "次の仲間", "Next", () => ShadeController.Local?.Next(), new Vector2(260, 112));
            Place((RectTransform)next.transform, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-60, 60), new Vector2(260, 112), new Vector2(1, 0));
            _pingBtn = HudKit.Button(_shade, "Ping", "合図（1回）", "Ping once", () => ShadeController.Local?.Ping(), new Vector2(260, 112));
            Place((RectTransform)_pingBtn.transform, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-340, 60), new Vector2(260, 112), new Vector2(1, 0));
            _shade.gameObject.SetActive(false);
        }

        void BuildFallbackPause()
        {
            _pauseBtn = HudKit.Button(_gameplay, "PauseBtn", "", "II", TogglePause, new Vector2(88, 88));
            Place((RectTransform)_pauseBtn.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(40, -40), new Vector2(88, 88), new Vector2(0, 1));
            _pause = HudKit.Fill(_safe, "Pause");
            var pv = HudKit.Image(_pause, "Veil", new Color(0, 0, 0, 0.72f)); HudKit.Stretch(pv.rectTransform, Vector2.zero, Vector2.one, new Vector2(-200, -200), new Vector2(200, 200));
            pv.raycastTarget = true;
            var pr = HudKit.Button(_pause, "Resume", "再開する", "Resume", TogglePause, new Vector2(480, 112));
            ((RectTransform)pr.transform).anchoredPosition = new Vector2(0, 70);
            var pl = HudKit.Button(_pause, "Leave", "部屋を出る", "Leave room", () => { TogglePause(); SessionService.Instance?.Leave("left"); }, new Vector2(480, 112));
            ((RectTransform)pl.transform).anchoredPosition = new Vector2(0, -70);
            _pause.gameObject.SetActive(false);
        }

        void BuildResult(RectTransform root)
        {
            _result = HudKit.Fill(root, "Result");
            var veil = HudKit.Image(_result, "Veil", new Color(0.01f, 0.01f, 0.015f, 0.8f));
            HudKit.Stretch(veil.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            veil.raycastTarget = true;
            var vig = HudKit.Image(_result, "Vignette", new Color(0, 0, 0, 0.6f), HudKit.VignetteSprite);
            HudKit.Stretch(vig.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var safe = HudKit.Fill(_result, "Safe");
            safe.gameObject.AddComponent<SafeAreaFitter>().extraInset = new Vector2(40, 20);
            var card = HudKit.Rect(safe, "Card", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1720, 900));
            _resultPanel = HudKit.AddPanel(card, 30f, 0.45f, 0.2f);

            // ---- left column: verdict
            float lx = 60;
            _resHouse = HudKit.Caps(card, "House", 24, TextAnchor.UpperLeft, HudKit.InkDim, 24f);
            Place(_resHouse.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx, -40), new Vector2(760, 34));
            _resVerdictJP = HudKit.Text(card, "VerdictJP", 132, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(_resVerdictJP.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx - 6, -78), new Vector2(760, 170));
            _resVerdictEN = HudKit.Caps(card, "VerdictEN", 30, TextAnchor.UpperLeft, HudKit.Ink, 60f);
            Place(_resVerdictEN.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx + 2, -250), new Vector2(760, 44));
            HudKit.Rule(card, "VerdictRule", new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx + 36, -306), new Vector2(72, 3), HudKit.Accent);
            _resTitleJP = HudKit.Text(card, "TitleJP", 44, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(_resTitleJP.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx, -332), new Vector2(760, 60));
            _resTitleEN = HudKit.Caps(card, "TitleEN", 24, TextAnchor.UpperLeft, HudKit.InkDim, 20f);
            Place(_resTitleEN.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx + 2, -394), new Vector2(760, 34));
            _resVariants = HudKit.Text(card, "Variants", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Accent);
            Place(_resVariants.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx, -432), new Vector2(760, 64));
            _resReason = HudKit.Text(card, "Reason", 32, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_resReason.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx, -500), new Vector2(760, 150));
            _resTime = HudKit.Text(card, "Time", 30, TextAnchor.UpperLeft, HudKit.Face.Mono, HudKit.Lcd);
            Place(_resTime.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(lx, -660), new Vector2(760, 44));

            // ---- divider
            var div = HudKit.Rule(card, "Divider", new Vector2(0.5f, 0), new Vector2(0.5f, 1), new Vector2(20, 0), new Vector2(1, -120));
            div.rectTransform.offsetMin = new Vector2(20, 170); div.rectTransform.offsetMax = new Vector2(21, -50);

            // ---- right column: survivors, Grace, Seal
            float rx = 920;
            var survLabel = HudKit.Caps(card, "SurvivorsLabel", 22, TextAnchor.UpperLeft, HudKit.InkFaint, 22f);
            Place(survLabel.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(rx, -46), new Vector2(740, 30));
            survLabel.text = "生存者  Survivors";
            _resPlayers = HudKit.Text(card, "Players", 30, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_resPlayers.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(rx, -86), new Vector2(740, 300));
            _resGraceLabel = HudKit.Caps(card, "GraceLabel", 22, TextAnchor.UpperLeft, HudKit.InkFaint, 22f);
            Place(_resGraceLabel.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(rx, -400), new Vector2(740, 30));
            _resGraceLabel.text = "猶予  Grace";
            _resGrace = HudKit.Text(card, "Grace", 46, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Accent);
            Place(_resGrace.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(rx, -438), new Vector2(740, 64));
            _resGraceSub = HudKit.Text(card, "GraceSub", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(_resGraceSub.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(rx, -506), new Vector2(740, 80));
            _resSeal = HudKit.Text(card, "Seal", 28, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_resSeal.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(rx, -596), new Vector2(740, 90));

            // ---- buttons (bottom right) + waiting note (bottom left)
            _resLeave = HudKit.Button(card, "Leave", "退出", "Leave", () => SessionService.Instance?.Leave("left"), new Vector2(260, 112));
            _resLobby = HudKit.Button(card, "Lobby", "ロビーへ", "Lobby", () => TrialController.Active?.RequestLobby(), new Vector2(300, 112));
            _resRetry = HudKit.Button(card, "Retry", "もう一度", "Retry", () => TrialController.Active?.RequestRetry(), new Vector2(320, 112), true);
            _resDawn = HudKit.Button(card, "Dawn", "夜明けへ", "On to dawn", () => TrialController.Active?.RequestContinue(), new Vector2(400, 112), true);
            _resWait = HudKit.Text(card, "Wait", 28, TextAnchor.MiddleLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(_resWait.rect, new Vector2(0, 0), new Vector2(0, 0), new Vector2(lx, 96), new Vector2(900, 50), new Vector2(0, 0.5f));
            _result.gameObject.SetActive(false);
        }

        /// <summary>Lay out the visible result buttons right-to-left from the card's bottom-right corner.</summary>
        void LayoutResultButtons()
        {
            float x = -60;
            foreach (var b in new[] { _resDawn, _resRetry, _resLobby, _resLeave })
            {
                if (b == null || !b.gameObject.activeSelf) continue;
                var r = (RectTransform)b.transform;
                Place(r, new Vector2(1, 0), new Vector2(1, 0), new Vector2(x, 40), r.sizeDelta, new Vector2(1, 0));
                x -= r.sizeDelta.x + 24;
            }
        }

        static void AddTrigger(UnityEngine.EventSystems.EventTrigger t, UnityEngine.EventSystems.EventTriggerType type, System.Action a)
        {
            var e = new UnityEngine.EventSystems.EventTrigger.Entry { eventID = type };
            e.callback.AddListener(_ => a());
            t.triggers.Add(e);
        }

        static void Place(RectTransform r, Vector2 aMin, Vector2 aMax, Vector2 pos, Vector2 size, Vector2? pivot = null)
        {
            r.anchorMin = aMin; r.anchorMax = aMax; r.pivot = pivot ?? new Vector2(aMin.x, aMin.y);
            r.anchoredPosition = pos; r.sizeDelta = size;
        }

        void ApplyPrefs()
        {
            float s = UIPrefs.TextScale;
            foreach (var t in _scalable) t.SetScale(s);
            if (_graceJP != null) _graceJP.color = HudKit.Accent;
        }

        // ================================================================== public API
        public void SetGameplayVisible(bool on)
        {
            GameplayVisible = on;
            _gameplay.gameObject.SetActive(on);
            if (on) { _graceShowUntil = Time.unscaledTime + 8f; _objSeen = ""; }
            if (!on)
            {
                _downed.gameObject.SetActive(false); _reviving.gameObject.SetActive(false); _shade.gameObject.SetActive(false);
                _result.gameObject.SetActive(false); _pause.gameObject.SetActive(false); _ping.gameObject.SetActive(false);
                _vignette.color = new Color(_vignette.color.r, _vignette.color.g, _vignette.color.b, 0f);
            }
            if (_markers != null) _markers.enabled = on;
            if (_threat != null) _threat.enabled = on;
        }

        /// <summary>Instant black (alpha 1) or clear.</summary>
        public void SetBlack(float alpha) { _blackTarget = alpha; SetA(_black, alpha); _blackDelay = 0; }

        public void FadeTo(float alpha, float seconds, float delay = 0f)
        {
            _blackTarget = alpha; _blackSpeed = 1f / Mathf.Max(0.01f, seconds); _blackDelay = delay;
        }

        /// <summary>Current black-fade alpha (the loading / title screen shows over it).</summary>
        public float BlackAlpha => _black != null ? _black.color.a : 0f;

        public void Flash(Color c, float seconds)
        {
            _flash.color = new Color(c.r, c.g, c.b, Mathf.Min(1f, c.a)); _flashA = Mathf.Min(1f, c.a); _flashDecay = _flashA / Mathf.Max(0.05f, seconds);
        }

        /// <summary>A short status line (JP above EN) under the objective. A new toast replaces the current one.</summary>
        public void Toast(string jp, string en, float seconds = 3.2f)
        {
            _toastJP.text = jp ?? ""; _toastEN.text = en ?? "";
            bool fresh = Time.unscaledTime > _toastUntil;
            _toastUntil = Time.unscaledTime + Mathf.Max(2f, seconds);
            if (fresh) _toastAt = Time.unscaledTime;
            LayoutToast();
            _toast.gameObject.SetActive(true);
        }

        void LayoutToast()
        {
            float maxW = 1100f;
            var pj = _toastJP.Preferred(maxW); var pe = string.IsNullOrEmpty(_toastEN.text) ? Vector2.zero : _toastEN.Preferred(maxW);
            float w = Mathf.Clamp(Mathf.Max(pj.x, pe.x) + 80f, 360f, maxW + 80f);
            float h = 22f + pj.y + (pe.y > 0 ? 4f + pe.y : 0f) + 20f;
            _toast.sizeDelta = new Vector2(w, h);
            Place(_toastJP.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -20), new Vector2(w - 60, pj.y + 4), new Vector2(0.5f, 1));
            Place(_toastEN.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -24 - pj.y), new Vector2(w - 60, pe.y + 4), new Vector2(0.5f, 1));
        }

        /// <summary>Tutorial hint, shown only the first time this id is seen on this device.</summary>
        public void Hint(string id, string jp, string en)
        {
            if (!SaveSystem.FirstTime("hint." + id)) return;
            _hintQueue.Enqueue((jp, en));
        }

        public void ShowPing(Vector3 world, string fromName, float seconds)
        {
            _pingWorld = world; _pingUntil = Time.unscaledTime + seconds;
            _pingLabel.text = $"影の合図\n<size=22>{fromName}</size>";
            Toast("影が何かを示している。", "A Shade is pointing at something.", 3f);
        }

        public void ShowResult(TrialController t, bool cleared, string jp, string en, float seconds, TrialOutcome o)
        {
            bool wasOpen = _result.gameObject.activeSelf;
            _result.gameObject.SetActive(true);
            if (!wasOpen) { _resultPanel.Show(false, true); _resultPanel.Show(true); _resShownAt = Time.unscaledTime; }
            var def = t.Definition;
            int rank = t.Rank;
            _resHouse.text = $"{t.HouseJP} {Roman(rank)}  ·  {t.HouseEN} {Roman(rank)}";
            _resVerdictJP.text = cleared ? "生還" : "失敗";
            _resVerdictJP.color = cleared ? HudKit.Ink : HudKit.Accent;
            _resVerdictEN.text = cleared ? "Cleared" : "Failed";
            _resVerdictEN.color = cleared ? HudKit.InkDim : HudKit.Accent;
            _resTitleJP.text = $"「{t.TitleJP}」";
            _resTitleEN.text = t.TitleEN;
            string vars = TrialVariants.Names(t.DefinitionId, t.Variants, false);
            _resVariants.text = string.IsNullOrEmpty(vars) ? "" : $"変則  {TrialVariants.Names(t.DefinitionId, t.Variants, true)}  <size=20>{vars}</size>";
            _resReason.text = $"{jp}\n<size=26><color=#E8E6E1B4>{en}</color></size>";
            // the label stays out of the monospaced run (kanji squeezed to 0.6 em smear into a block)
            _resTime.text = "</mspace><color=#E8E6E1B4><size=72%>記録  RECORD</size></color>   <mspace=0.6em>" + TrialController.Clock(seconds);

            var sb = new StringBuilder();
            foreach (var p in PlayerNetSync.All)
            {
                if (p == null || p.Vitals == null) continue;
                bool alive = p.Vitals.IsAliveOrDowned;
                bool me = p == PlayerNetSync.Local;
                sb.Append(alive ? "<color=#E8E6E1>●</color>  " : $"<color={HudKit.AccentHex}>×</color>  ");
                sb.Append(me ? $"<b>{p.DisplayName}</b>" : p.DisplayName);
                sb.Append(alive ? "   <size=24><color=#E8E6E1A0>生存  alive</color></size>" : $"   <size=24><color={HudKit.AccentHex}>死亡  lost</color></size>");
                sb.Append('\n');
            }
            _resPlayers.text = sb.ToString();

            string sealName = def != null ? $"「{def.TitleJP}」 {def.TitleEN}" : o.SealId;
            _resGrace.color = HudKit.Accent;
            if (o.Late)
            {
                _resGrace.text = "変化なし"; _resGraceSub.text = "参加する前に終わった。\nThis trial ended before you arrived. Nothing changes for you.";
                _resSeal.text = "";
            }
            else if (o.Practice)
            {
                _resGrace.text = "練習"; _resGraceSub.text = "猶予と印は変わらない。\nPractice: Grace and Seals are unchanged.";
                _resGrace.color = HudKit.Ink; _resSeal.text = "";
            }
            else if (o.WasShade)
            {
                _resGrace.text = "影"; _resGraceSub.text = "影として見届けた。\nYou watched as a Shade. A new survivor wakes at dawn.";
                _resGrace.color = HudKit.Calm; _resSeal.text = "";
            }
            else
            {
                if (o.Cleared && o.Survived)
                {
                    _resGrace.text = $"{Grace.LabelJP(o.GraceBefore)}  →  {Grace.LabelJP(o.GraceAfter)}";
                    _resGraceSub.text = $"+{o.GraceAfter - o.GraceBefore}日  ·  {Grace.LabelEN(o.GraceAfter)} (+{o.GraceAfter - o.GraceBefore} Grace)";
                }
                else if (!o.Survived)
                {
                    _resGrace.text = "失われた";
                    _resGraceSub.text = $"このサバイバーは失われた。\nThis survivor is lost. A new one wakes at dawn ({Grace.LabelEN(Grace.StartDays)}).";
                }
                else
                {
                    _resGrace.text = Grace.LabelJP(o.GraceAfter);
                    _resGraceSub.text = "夜明けに1日減る。\nNot cleared: one day of Grace is lost at dawn.";
                }
                _resSeal.text = o.Cleared && o.Survived
                    ? (o.NewSeal ? $"<size=22><color=#E8E6E170>印  SEAL</color></size>\n新しい印を得た  {sealName}" : $"<size=22><color=#E8E6E170>印  SEAL</color></size>\n印はすでにある  {sealName}")
                    : "";
            }

            bool host = t.LocalIsHost;
            bool campaign = t.CountsForProgress;
            _resRetry.gameObject.SetActive(host && !campaign);
            _resLobby.gameObject.SetActive(host && !campaign);
            _resDawn.gameObject.SetActive(host && campaign);
            _resLeave.gameObject.SetActive(true);
            LayoutResultButtons();
            _resWait.SetActive(!host);
            _resWait.text = campaign ? "ホストが夜明けへ進むのを待っている…   <size=22>Waiting for the host</size>" : "ホストの選択を待っている…   <size=22>Waiting for the host</size>";
            RigLink.InputEnabled = false;
            if (!wasOpen) Haptics.Bump();
            var first = host ? (campaign ? _resDawn : _resRetry) : _resLeave;
            if (UnityEngine.EventSystems.EventSystem.current != null && (Gamepad.current != null || Keyboard.current != null) && !Application.isMobilePlatform)
                UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(first.gameObject);
        }

        static string Roman(int n) => HouseInfo.Roman(n);

        void TogglePause()
        {
            bool on = !_pause.gameObject.activeSelf;
            _pause.gameObject.SetActive(on);
            RigLink.InputEnabled = !on;
        }

        void RefreshGrace()
        {
            int d = Grace.Days;
            if (SaveSystem.Data.awaitingNewSurvivor)
            {
                _graceJP.text = "影";
                _graceEN.text = "Shade — a new survivor wakes at dawn";
            }
            else
            {
                _graceJP.text = Grace.LabelJP(d);
                _graceEN.text = Grace.LabelEN(d);
            }
            _graceEN.rect.anchoredPosition = new Vector2(Mathf.Max(170f, _graceJP.Preferred().x + 18f), -48f);
            _seals.text = Seals.Count > 0 ? $"印 {Seals.Count}  <size=20><color=#E8E6E160>SEALS</color></size>" : "";
            if (d != _graceSeen) { if (_graceSeen != int.MinValue) _graceShowUntil = Time.unscaledTime + 8f; _graceSeen = d; }
        }

        void UpdateHostBanner()
        {
            var s = NetSession.Instance;
            float silent = s != null ? s.HostSilentSeconds : 0f;
            bool on = silent >= 2f;
            if (_hostBanner.gameObject.transform.parent.gameObject.activeSelf != on) _hostBanner.gameObject.transform.parent.gameObject.SetActive(on);
            if (!on) return;
            float left = Mathf.Max(0f, 30f - silent);
            _hostBanner.text = $"<color={HudKit.AccentHex}>●</color>  ホストの応答がない — 再開を待っている（{Mathf.CeilToInt(left)}秒）\n" +
                               "<size=22><color=#E8E6E1B4>The host's game is paused or their connection is weak. Waiting for them to come back.</color></size>";
        }

        /// <summary>Grace: full strength when it changes / matters, quiet otherwise. Warnings: the last night, the red light.</summary>
        void UpdateGrace(float now)
        {
            var me = PlayerVitals.Local;
            string w = "";
            float pulse = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(now * 2.2f));
            var loop = Campaign.Instance;
            bool hubLoop = loop != null && loop.IsSpawned && loop.InHubLoop;
            bool inTrial = TrialController.Active != null && TrialController.Active.IsSpawned;
            bool important = false;
            if (me != null && me.IsSpawned && me.IsDoomed && me.IsAliveOrDowned)
            {
                w = $"赤い光が降りている\n<size=22><color=#E8E6E1C0>The red light is on you.</color></size>";
                _graceJP.color = new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, pulse);
                _graceJP.text = Grace.LabelJP(0); _graceEN.text = Grace.LabelEN(0);
                important = true;
            }
            else
            {
                _graceJP.color = HudKit.Accent;
                bool campaign = loop != null && (loop.InHubLoop || loop.IsCampaignTrial);
                if (campaign && !SaveSystem.Data.awaitingNewSurvivor && Grace.Days == 1 && loop.P != LoopPhase.Dawn)
                {
                    w = "最後の夜 — 今夜ランタンを越えなければ、夜明けに赤い光が来る\n<size=22><color=#E8E6E1C0>Last night: clear a Lantern tonight, or the red light comes at dawn.</color></size>";
                    _graceWarn.alpha = hubLoop ? pulse : 0.8f;
                    important = hubLoop;
                }
            }
            _graceWarn.text = w;
            // story: the opening hides Grace until the night broadcast names it, then it pulses for a few seconds
            bool storyPulse = now < HollowHours.Story.StoryState.GracePulseUntil;
            if (storyPulse)
            {
                important = true;
                float glow = 0.5f + 0.5f * Mathf.Sin(now * 5f);
                _graceJP.color = Color.Lerp(HudKit.Accent, Color.white, 0.35f * glow);
                _graceBlock.localScale = Vector3.one * (1f + 0.05f * glow);
            }
            else _graceBlock.localScale = Vector3.one;
            // Grace matters in the hub; inside a trial it only shows when it changes or the menu is open
            float want = important || now < _graceShowUntil ? 1f : hubLoop ? 0.72f : inTrial ? 0f : 0.6f;
            if (PauseMenuEvents.IsOpen) want = 0f;
            if (HollowHours.Story.StoryState.GraceHidden) { want = 0f; _graceWarn.text = ""; }
            _graceGroup.alpha = HudKit.Damp(_graceGroup.alpha, want, want > _graceGroup.alpha ? 8f : 1.5f);
            _graceScrim.color = new Color(0f, 0f, 0f, 0.75f * Mathf.Clamp01(_graceGroup.alpha / 0.5f));
        }

        // ================================================================== subtitles
        void OnSubtitle(string speaker, string jp, string en, float seconds)
        {
            if (!GameSettings.Subtitles) return;
            speaker ??= "";
            _subSpeaker.text = speaker;
            _subSpeaker.color = SpeakerColour(speaker);
            _subJP.text = jp ?? "";
            _subEN.text = en ?? "";
            _subUntil = Time.unscaledTime + Mathf.Max(1.8f, seconds);
            if (!_subBlock.gameObject.activeSelf) _subShownAt = Time.unscaledTime;
            _subBlock.gameObject.SetActive(true);
            LayoutSubtitles();
            NetLog.Event("subtitle", $"{speaker}: {jp} / {en}");
        }

        void LayoutSubtitles()
        {
            float k = UIPrefs.SubtitleScale;
            _subSpeaker.size = 26f * k; _subJP.size = 42f * k; _subEN.size = 32f * k;
            bool touch = TouchHUD.Instance != null && TouchHUD.Instance.TouchControlsVisible;
            bool res = _result != null && _result.gameObject.activeSelf;
            float maxW = res ? 1150f : touch ? 1260f : 1500f; // touch: the band between the joystick and the Action cluster
            // over the result card: its free bottom-left corner (left of the buttons, under the record line)
            _subBlock.anchorMin = _subBlock.anchorMax = res ? new Vector2(0f, 0f) : new Vector2(0.5f, 0f);
            // on the Lantern board: the band under the cards (the board's Close button sits bottom right)
            _subBlock.anchoredPosition = res ? new Vector2(760f, 34f) : _subOnBoard ? new Vector2(0, 6f) : new Vector2(0, touch ? 30f : 60f);
            // on the board the band under the cards fits two lines only: the speaker tag goes
            bool speaker = !_subOnBoard && !string.IsNullOrEmpty(_subSpeaker.text);
            _subSpeaker.gameObject.SetActive(speaker);
            var ps = !speaker ? Vector2.zero : _subSpeaker.Preferred(maxW);
            var pj = string.IsNullOrEmpty(_subJP.text) ? Vector2.zero : _subJP.Preferred(maxW);
            var pe = string.IsNullOrEmpty(_subEN.text) ? Vector2.zero : _subEN.Preferred(maxW);
            float y = 18f;
            Place(_subEN.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, y), new Vector2(maxW, pe.y + 2), new Vector2(0.5f, 0)); y += pe.y + (pe.y > 0 ? 4f : 0f);
            Place(_subJP.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, y), new Vector2(maxW, pj.y + 2), new Vector2(0.5f, 0)); y += pj.y + (pj.y > 0 ? 6f : 0f);
            Place(_subSpeaker.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, y), new Vector2(maxW, ps.y + 2), new Vector2(0.5f, 0)); y += ps.y;
            float w = Mathf.Max(ps.x, Mathf.Max(pj.x, pe.x)) + 72f;
            _subBlock.sizeDelta = new Vector2(maxW, y + 16f);
            _subPlate.rectTransform.anchoredPosition = Vector2.zero;
            _subPlate.rectTransform.sizeDelta = new Vector2(w, y + 16f);
            _subPlate.enabled = UIPrefs.SubtitleBackdrop;
        }

        /// <summary>A speaker's name colour: a player's own colour if it is a player, otherwise a muted tint from the name.</summary>
        public static Color SpeakerColour(string speaker)
        {
            if (string.IsNullOrEmpty(speaker)) return HudKit.Ink;
            foreach (var p in PlayerNetSync.All)
                if (p != null && p.DisplayName == speaker) return PlayerColour(p.Slot.Value);
            uint h = 2166136261;
            foreach (char c in speaker) { h ^= c; h *= 16777619; }
            return SpeakerTints[h % (uint)SpeakerTints.Length];
        }

        static readonly Color[] SpeakerTints =
        {
            new Color32(0xE8, 0xC8, 0x8A, 0xFF), // lamp amber
            new Color32(0xA9, 0xCF, 0xD8, 0xFF), // rain teal
            new Color32(0xE3, 0xA8, 0xA2, 0xFF), // faded rose
            new Color32(0xC2, 0xB4, 0xE0, 0xFF), // neon violet, muted
            new Color32(0xB9, 0xD3, 0xA8, 0xFF), // moss
        };

        /// <summary>Player slot colours (Okabe–Ito based, softened): distinct for the common colour-vision deficiencies.</summary>
        public static Color PlayerColour(int slot) => PlayerTints[((slot % PlayerTints.Length) + PlayerTints.Length) % PlayerTints.Length];
        static readonly Color[] PlayerTints =
        {
            new Color32(0xF0, 0xB2, 0x4A, 0xFF), // orange
            new Color32(0x6C, 0xC0, 0xEE, 0xFF), // sky blue
            new Color32(0x3F, 0xC2, 0x96, 0xFF), // bluish green
            new Color32(0xF2, 0xE6, 0x6B, 0xFF), // yellow
            new Color32(0xD9, 0x8C, 0xB8, 0xFF), // reddish purple
            new Color32(0xE8, 0xE6, 0xE1, 0xFF), // white
        };

        // ================================================================== per frame
        void Update()
        {
            float now = Time.unscaledTime, dt = Time.unscaledDeltaTime;
            ApplySafeArea();
            // the Lantern board is modal: the play HUD underneath steps back (the board carries its own clock)
            // ... and so does everything while the story owns the screen (cinematic camera / letterbox bars): Grace, the pause
            // button, the objective and the readouts. A chapter card WITHOUT bars leaves the HUD up: the player is in control.
            bool storyOwns = HollowHours.Story.StoryState.Cinematic || StoryLetterboxOn;
            _gameplayGroup.alpha = Mathf.MoveTowards(_gameplayGroup.alpha, HollowHours.Loop.LoopHUD.BoardOpen || storyOwns ? 0f : 1f, dt * (storyOwns ? 8f : 5f));
            _gameplayGroup.blocksRaycasts = _gameplayGroup.alpha > 0.5f;

            // fades
            if (_blackDelay > 0) _blackDelay -= dt;
            else SetA(_black, Mathf.MoveTowards(_black.color.a, _blackTarget, _blackSpeed * dt));
            _black.raycastTarget = _black.color.a > 0.98f;
            if (_flashA > 0) { _flashA = Mathf.Max(0, _flashA - _flashDecay * dt); SetA(_flash, _flashA); }

            // subtitles: fade in 0.2 s, out 0.4 s
            {
                // subtitles stay readable over the (modal) result card: they ride on top of it while it is open
                Transform subParent = _result.gameObject.activeSelf ? (Transform)_result : _safe;
                if (_subBlock.parent != subParent) { _subBlock.SetParent(subParent, false); _subBlock.SetAsLastSibling(); LayoutSubtitles(); }
                bool onBoard = LoopHUD.BoardOpen;
                if (onBoard != _subOnBoard) { _subOnBoard = onBoard; LayoutSubtitles(); }
            }
            if (_subBlock.gameObject.activeSelf)
            {
                float a = Mathf.Min(Mathf.Clamp01((now - _subShownAt) / 0.2f), Mathf.Clamp01((_subUntil - now) / 0.4f));
                _subJP.alpha = a; _subEN.alpha = a * 0.82f; _subSpeaker.alpha = a; _subPlate.color = new Color(0, 0, 0, 0.5f * a);
                if (now > _subUntil) _subBlock.gameObject.SetActive(false);
            }

            if (!GameplayVisible) return;

            UpdateToastAndHint(now);
            UpdateTrial(now);
            UpdateGrace(now);
            UpdateHostBanner();
            UpdateVitals(dt, now);
            UpdatePing(now);
            UpdateDevPrompt();

            bool resultOpen = _result.gameObject.activeSelf;
            _pauseBtn.gameObject.SetActive(!RigLink.HasPauseMenu && !resultOpen);
            var kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame && !RigLink.HasPauseMenu && !resultOpen) TogglePause();
        }

        void UpdateToastAndHint(float now)
        {
            if (_toast.gameObject.activeSelf)
            {
                float a = Mathf.Min(HudKit.EaseOut((now - _toastAt) / 0.25f), Mathf.Clamp01((_toastUntil - now) / 0.45f));
                _toast.GetComponent<CanvasGroup>().alpha = _result.gameObject.activeSelf ? 0f : a;
                // below the objective, and below the director's coach card (top centre, y −178…−274) while one is up
                bool coach = HollowHours.Story.StoryOverlay.Instance != null && HollowHours.Story.StoryOverlay.Instance.CoachId != null;
                float ty = coach ? -296f : _objBlock.gameObject.activeInHierarchy && _objGroup.alpha > 0.05f ? -258f : -150f;
                _toast.anchoredPosition = new Vector2(0, ty + 12f * (1f - a));
                if (now > _toastUntil) _toast.gameObject.SetActive(false);
            }
            if (now > _hintUntil && _hintQueue.Count > 0 && !PauseMenuEvents.IsOpen && !_result.gameObject.activeSelf)
            {
                var h = _hintQueue.Dequeue();
                _hintJP.text = h.jp; _hintEN.text = h.en; _hintAt = now; _hintUntil = now + HintSeconds;
                var pj = _hintJP.Preferred(620f); var pe = _hintEN.Preferred(620f);
                _hintJP.rect.sizeDelta = new Vector2(620, pj.y + 2); _hintEN.rect.anchoredPosition = new Vector2(28, -50 - pj.y);
                _hintEN.rect.sizeDelta = new Vector2(620, pe.y + 2);
                _hint.sizeDelta = new Vector2(Mathf.Max(pj.x, pe.x) + 80f, 64f + pj.y + pe.y + 20f);
                _hint.gameObject.SetActive(true);
            }
            if (_hint.gameObject.activeSelf)
            {
                float a = Mathf.Min(HudKit.EaseOut((now - _hintAt) / 0.35f), Mathf.Clamp01((_hintUntil - now) / 0.6f));
                _hint.GetComponent<CanvasGroup>().alpha = _result.gameObject.activeSelf ? 0f : a; // the result card is modal
                _hint.anchoredPosition = new Vector2(64f - 24f * (1f - a), 80f);
                if (now > _hintUntil) _hint.gameObject.SetActive(false);
            }
        }

        void UpdateTrial(float now)
        {
            var tc = TrialController.Active;
            IHudSource t = tc != null && tc.IsSpawned ? tc : HudSources.Ambient;
            if (t is Object uo && uo == null) t = null;
            if (t != null && t != (IHudSource)tc)
            {
                // ambient (hub): only while it has something to say
                _readouts.Clear(); t.GetReadouts(_readouts);
                if (_readouts.Count == 0 && string.IsNullOrEmpty(t.ObjectiveEN)) t = null;
            }
            bool has = t != null;
            string vjp = tc != null && tc.IsSpawned ? TrialVariants.Names(tc.DefinitionId, tc.Variants, true) : "";
            _variantsText.text = string.IsNullOrEmpty(vjp) ? "" : $"変則  {vjp}\n<size=20><color=#E8E6E1B4>{TrialVariants.Names(tc.DefinitionId, tc.Variants, false)}</color></size>";
            if (!has)
            {
                _objBlock.gameObject.SetActive(false); _lcdPanel.gameObject.SetActive(false); _progress.gameObject.SetActive(false);
                return;
            }

            // objective: bright when it changes, then settles to a quieter level
            string obj = t.ObjectiveJP + "|" + t.ObjectiveEN;
            if (obj != _objSeen) { _objSeen = obj; _objChangedAt = now; }
            bool hasObj = !string.IsNullOrEmpty(t.ObjectiveEN) || !string.IsNullOrEmpty(t.ObjectiveJP);
            _objBlock.gameObject.SetActive(hasObj);
            if (hasObj)
            {
                _objJP.text = t.ObjectiveJP; _objEN.text = t.ObjectiveEN;
                var pj = _objJP.Preferred(1060f);
                _objEN.rect.anchoredPosition = new Vector2(0, -18 - pj.y);
                float age = now - _objChangedAt;
                float want = PauseMenuEvents.IsOpen || ResultVisible ? 0f : age < 7f ? 1f : 0.62f;
                _objGroup.alpha = HudKit.Damp(_objGroup.alpha, want, want > _objGroup.alpha ? 10f : 1.2f);
                float pop = age < 0.6f ? 1f + 0.06f * (1f - HudKit.EaseOut(age / 0.6f)) : 1f;
                _objBlock.localScale = new Vector3(pop, pop, 1f);
                _objRule.rectTransform.sizeDelta = new Vector2(Mathf.Lerp(0f, 64f, HudKit.EaseOut(age / 0.5f)), 3f);
            }

            _readouts.Clear();
            t.GetReadouts(_readouts);
            _lcdPanel.gameObject.SetActive(_readouts.Count > 0);
            while (_lcdRows.Count < _readouts.Count)
            {
                int i = _lcdRows.Count;
                var l = HudKit.Text(_lcdPanel, "L" + i, 24, TextAnchor.UpperLeft, HudKit.Face.Sans, new Color(HudKit.Lcd.r, HudKit.Lcd.g, HudKit.Lcd.b, 0.7f));
                var v = HudKit.Text(_lcdPanel, "V" + i, 46, TextAnchor.UpperRight, HudKit.Face.Mono, HudKit.Lcd);
                _lcdRows.Add((l, v));
            }
            const float rowH = 82f;
            for (int i = 0; i < _lcdRows.Count; i++)
            {
                bool on = i < _readouts.Count;
                _lcdRows[i].label.SetActive(on); _lcdRows[i].value.SetActive(on);
                if (!on) continue;
                var r = _readouts[i];
                Place(_lcdRows[i].label.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(24, -16 - i * rowH), new Vector2(320, 30));
                Place(_lcdRows[i].value.rect, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-24, -34 - i * rowH), new Vector2(320, 56), new Vector2(1, 1));
                _lcdRows[i].label.text = $"{r.LabelJP}  <size=20><color=#FFA83A99>{r.LabelEN.ToUpperInvariant()}</color></size>";
                _lcdRows[i].value.text = r.Value;
                // alerts: colour AND a blink (never colour alone)
                bool blinkOn = Mathf.Repeat(now, 1f) < 0.5f;
                _lcdRows[i].value.color = r.Alert ? (blinkOn ? HudKit.Accent : HudKit.Lcd) : HudKit.Lcd;
                _lcdRows[i].value.alpha = r.Alert && !blinkOn ? 0.55f : 1f;
            }
            float h = 30 + _readouts.Count * rowH;
            _lcdPanel.sizeDelta = new Vector2(360, h);
            _lcdGroup.alpha = PauseMenuEvents.IsOpen ? 0f : 0.92f;
            _variantsText.rect.anchoredPosition = new Vector2(-42, -30 - h - 16);

            bool prog = t.GetProgress(out var pjp, out var pen, out var pv);
            _progress.gameObject.SetActive(prog);
            if (prog)
            {
                _progressText.text = $"{pjp}  <size=22><color=#E8E6E1B4>{pen}</color></size>";
                _progressBar.fillAmount = HudKit.Damp(_progressBar.fillAmount, pv, 14f);
                _progress.anchoredPosition = new Vector2(0, hasObj ? -34 - 18 - _objJP.Preferred(1060f).y - _objEN.Preferred(1060f).y - 30 : -40);
            }
        }

        void UpdateVitals(float dt, float now)
        {
            var me = PlayerVitals.Local;
            var st = me != null && me.IsSpawned ? me.State : VitalState.Alive;
            bool downed = st == VitalState.Downed, dead = st == VitalState.Dead, shade = st == VitalState.Shade;
            if (st != _lastLocalState)
            {
                if (st == VitalState.Downed) { Haptics.Thud(); Flash(new Color(0.55f, 0f, 0.05f, 0.55f), 0.9f); }
                else if (st == VitalState.Alive && _lastLocalState == VitalState.Downed) { Haptics.Bump(); Flash(new Color(1f, 1f, 1f, 0.18f), 0.8f); }
                else if (st == VitalState.Dead) Haptics.Thud();
                _lastLocalState = st;
            }

            // heartbeat vignette while downed (faster as the bleed-out runs low)
            float bleed = downed ? me.BleedRemaining : 0f;
            float rate = downed ? Mathf.Lerp(2.6f, 1.1f, Mathf.Clamp01(bleed / 30f)) : 1.2f;
            float beat = Mathf.Pow(Mathf.Abs(Mathf.Sin(now * Mathf.PI * rate)), 6f);
            float vigTarget = downed ? 0.72f + 0.2f * beat : dead ? 0.6f : 0f;
            var vc = _vignette.color; vc.a = HudKit.Damp(vc.a, vigTarget, downed ? 10f : 2f); _vignette.color = vc;

            _downed.gameObject.SetActive(downed || dead);
            if (downed)
            {
                _downTitle.text = "倒れた"; _downCaps.text = "Downed";
                _downHint.rect.anchoredPosition = new Vector2(0, -122);
                _downTitle.color = HudKit.Ink;
                _bleedRing.transform.parent.gameObject.SetActive(true);
                _bleedRing.fillAmount = Mathf.Clamp01(bleed / Mathf.Max(1f, me.bleedOutSeconds));
                bool low = bleed < 10f;
                _downTimer.text = Mathf.CeilToInt(bleed).ToString();
                _downTimer.color = low && Mathf.Repeat(now, 1f) < 0.5f ? HudKit.Accent : HudKit.Ink;
                bool rev = me.BeingRevived;
                _reviveRing.transform.parent.gameObject.SetActive(rev);
                _reviveRing.fillAmount = me.ReviveProgress;
                var who = rev ? PlayerNetSync.ForClient(me.ReviverClientId) : null;
                _downHint.text = rev ? "" : "仲間が助け起こすのを待て。這って近づける。\n<size=25><color=#E8E6E1C0>Wait for a teammate — you can crawl toward them. This is your only revive in this trial.</color></size>";
                _downRevive.text = me.SelfReviving ? "起き上がっている…  <size=24>Getting up</size>"
                                 : rev ? $"{who?.DisplayName} が助け起こしている…  <size=24>Being revived</size>" : "";
                UpdateSelfRevive(me, dt);
            }
            else if (dead)
            {
                _selfRevive.gameObject.SetActive(false);
                _downTitle.text = "死亡"; _downCaps.text = "Lost";
                _downTitle.color = HudKit.Ink;
                _downHint.rect.anchoredPosition = new Vector2(0, 60);
                _bleedRing.transform.parent.gameObject.SetActive(false);
                _reviveRing.transform.parent.gameObject.SetActive(false);
                _downTimer.text = "";
                _downHint.text = $"{me.Cause}\n<size=25><color=#E8E6E1C0>You will watch the others as a Shade.</color></size>";
                _downRevive.text = "";
            }

            // reviver feedback
            var local = PlayerNetSync.Local;
            PlayerVitals target = null;
            if (local != null && local.IsRevivingSomeone)
                foreach (var v in PlayerVitals.All)
                    if (v != null && v.BeingRevived && v.ReviverClientId == local.OwnerClientId) { target = v; break; }
            _reviving.gameObject.SetActive(target != null);
            if (target != null)
            {
                _revivingText.text = $"助け起こしている…  <size=24><color=#E8E6E1B4>Reviving {PlayerNetSync.Of(target.gameObject)?.DisplayName}</color></size>";
                _revivingBar.fillAmount = target.ReviveProgress;
            }

            // Shade
            _shade.gameObject.SetActive(shade && !_result.gameObject.activeSelf);
            if (shade)
            {
                var sc = ShadeController.Local;
                _shadeTitle.text = "影  <size=24>SHADE</size>";
                _shadeWatching.text = sc != null && !string.IsNullOrEmpty(sc.TargetName)
                    ? $"{sc.TargetName} を見守っている\n<size=24><color=#E8E6E1B4>Watching {sc.TargetName} — tap the screen to switch</color></size>" : "";
                _pingBtn.interactable = sc != null && sc.PingAvailable;
            }
        }

        /// <summary>Alone and downed: press and hold the button (or E) to get up; uses the one revive.</summary>
        void UpdateSelfRevive(PlayerVitals me, float dt)
        {
            bool alone = me.CanSelfRevive || me.SelfReviving;
            float wait = me.SelfReviveIn;
            bool show = alone || (wait > 0f && !me.BeingRevived && NoTeammateStanding(me));
            _selfRevive.gameObject.SetActive(show);
            if (!show) { if (_selfHolding) SetSelfHold(false); return; }
            _selfRevive.interactable = alone;
            if (!alone) HudKit.SetButtonText(_selfRevive, $"誰もいない — {Mathf.CeilToInt(wait)}秒後に自力で起き上がれる", "Nobody is coming. You can get up on your own soon.");
            else HudKit.SetButtonText(_selfRevive, "長押しで自力で起き上がる", "Hold to get up (uses your revive)");
            var kb = Keyboard.current;
            if (kb != null && alone)
            {
                if (kb.eKey.wasPressedThisFrame) SetSelfHold(true);
                if (kb.eKey.wasReleasedThisFrame) SetSelfHold(false);
            }
            var pad = Gamepad.current;
            if (pad != null && alone)
            {
                if (pad.buttonWest.wasPressedThisFrame) SetSelfHold(true);
                if (pad.buttonWest.wasReleasedThisFrame) SetSelfHold(false);
            }
            if (_selfHolding)
            {
                _selfHoldT += dt;
                if (_selfHoldT >= me.selfReviveHoldSeconds + 0.1f) { me.CompleteSelfReviveRpc(); _selfHolding = false; }
            }
            _selfReviveBar.fillAmount = me.SelfReviving ? me.ReviveProgress : 0f;
        }

        static bool NoTeammateStanding(PlayerVitals me)
        {
            foreach (var v in PlayerVitals.All) if (v != null && v != me && v.IsAlive) return false;
            return true;
        }

        void SetSelfHold(bool on)
        {
            var me = PlayerVitals.Local;
            if (me == null || !me.IsSpawned) { _selfHolding = false; return; }
            if (on && !me.CanSelfRevive) return;
            if (on == _selfHolding) return;
            _selfHolding = on; _selfHoldT = 0f;
            me.SelfReviveRpc(on);
        }

        void UpdatePing(float now)
        {
            bool on = now < _pingUntil;
            var cam = RigLink.MainCamera;
            if (on && cam != null)
            {
                var sp = cam.WorldToScreenPoint(_pingWorld);
                on = sp.z > 0;
                if (on)
                {
                    var canvas = _root.rect.size;
                    _ping.anchoredPosition = new Vector2(sp.x / Mathf.Max(1, cam.pixelWidth) * canvas.x, sp.y / Mathf.Max(1, cam.pixelHeight) * canvas.y);
                    _ping.localScale = Vector3.one * (1f + 0.12f * Mathf.Sin(now * 5f));
                }
            }
            _ping.gameObject.SetActive(on);
        }

        void UpdateDevPrompt()
        {
            var local = PlayerNetSync.Local;
            var dev = local != null ? local.GetComponent<DevInteractor>() : null;
            if (dev == null || !dev.enabled || dev.Current == null) { _devPrompt.text = ""; return; }
            var it = dev.Current;
            string hold = it.HoldSeconds > 0 ? $"  [hold E {it.HoldSeconds:0}s]  {Mathf.RoundToInt(dev.HoldProgress * 100)}%" : "  [E]";
            _devPrompt.text = $"{it.PromptJP}\n{it.Prompt}{hold}";
        }

        Rect _lastSafe; int _lastSafeVersion = -1;
        void ApplySafeArea()
        {
            var sa = UIScreen.SafeArea;
            if (sa == _lastSafe && _lastSafeVersion == UIScreen.Version) return;
            _lastSafe = sa; _lastSafeVersion = UIScreen.Version;
            UIScreen.FitSafe(_safe, new Vector2(24f, 12f));
        }

        static void SetA(Graphic g, float a) { var c = g.color; c.a = a; g.color = c; }

        /// <summary>Called by SceneFlow when a gameplay scene starts/ends.</summary>
        public void ResetForScene()
        {
            _selfHolding = false;
            _result.gameObject.SetActive(false);
            _pause.gameObject.SetActive(false);
            _pingUntil = 0; _toastUntil = 0; _toast.gameObject.SetActive(false);
            _hintQueue.Clear(); _hintUntil = 0; _hint.gameObject.SetActive(false);
            _subBlock.gameObject.SetActive(false);
            _objSeen = ""; _graceShowUntil = Time.unscaledTime + 8f;
            _lastLocalState = VitalState.Alive;
            _loading?.SceneStarted();
        }

        public bool ResultVisible => _result.gameObject.activeSelf;

        static RectTransform _lbBar; static Component _lbOwner;
        /// <summary>The director's letterbox bars are (partly) in. StoryOverlay has no public getter (requested in INBOX), so
        /// this reads the height of its "BarTop" rect; if that ever goes missing it degrades to false (Cinematic still hides).</summary>
        public static bool StoryLetterboxOn
        {
            get
            {
                var o = HollowHours.Story.StoryOverlay.Instance;
                return o != null && o.isActiveAndEnabled && o.LetterboxOn;
            }
        }

        static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++) { var f = FindDeep(t.GetChild(i), name); if (f != null) return f; }
            return null;
        }
        /// <summary>How far down from the top of the safe area the trial readout panel (top right) reaches; 0 when hidden.</summary>
        public float TopRightClear => _lcdPanel != null && _lcdPanel.gameObject.activeInHierarchy && _gameplayGroup.alpha > 0.05f ? 30f + _lcdPanel.sizeDelta.y + 16f : 0f;
    }
}
