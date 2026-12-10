using System.Collections.Generic;
using System.Text;
using HollowHours.Core;
using HollowHours.Loop;
using HollowHours.Net;
using HollowHours.Trials;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace HollowHours.Game
{
    /// <summary>
    /// The game layer HUD (Systems child, built in code): Grace, objective, LCD-style trial readouts, subtitles
    /// (Japanese above English), downed / bleed-out overlay, revive progress, Shade UI, pings, toasts, tutorial hints,
    /// fades and the result card. The player owner's TouchHUD draws the controls, prompt and hold ring.
    /// </summary>
    public class GameHUD : MonoBehaviour
    {
        public static GameHUD Instance { get; private set; }

        Canvas _canvas;
        RectTransform _safe, _gameplay;
        Image _black, _flash, _vignette;
        float _blackTarget, _blackSpeed = 1f, _blackDelay, _flashA, _flashDecay = 1f;

        HText _graceJP, _graceEN, _seals, _graceWarn, _variantsText, _hostBanner;
        Button _selfRevive;
        Image _selfReviveBar;
        bool _selfHolding;
        float _selfHoldT;
        HText _objJP, _objEN;
        Image _objRule;
        RectTransform _lcdPanel;
        readonly List<(HText label, HText value)> _lcdRows = new List<(HText, HText)>();
        readonly List<TrialController.Readout> _readouts = new List<TrialController.Readout>();

        RectTransform _subBand;
        HText _subSpeaker, _subJP, _subEN;
        float _subUntil;

        RectTransform _downed;
        HText _downTitle, _downTimer, _downHint, _downRevive;
        Image _downBar;

        RectTransform _reviving;
        HText _revivingText;
        Image _revivingBar;

        RectTransform _progress;
        HText _progressText;
        Image _progressBar;

        RectTransform _shade;
        HText _shadeTitle, _shadeWatching;
        Button _pingBtn;
        Button _shadeTap;

        HText _toastJP, _toastEN;
        float _toastUntil;
        HText _hintJP, _hintEN;
        float _hintUntil;
        readonly Queue<(string jp, string en)> _hintQueue = new Queue<(string, string)>();

        RectTransform _ping;
        HText _pingLabel;
        Vector3 _pingWorld;
        float _pingUntil;

        RectTransform _result;
        HText _resHeadJP, _resHeadEN, _resTitle, _resReason, _resTime, _resPlayers, _resGrace, _resSeal, _resWait;
        Button _resRetry, _resLobby, _resLeave, _resDawn;

        RectTransform _pause;
        Button _pauseBtn;
        HText _devPrompt;

        public bool GameplayVisible { get; private set; }

        void Awake()
        {
            Instance = this;
            Build();
            Subtitles.Line += OnSubtitle;
            Grace.Changed += RefreshGrace;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Subtitles.Line -= OnSubtitle;
            Grace.Changed -= RefreshGrace;
        }

        // ================================================================== build
        void Build()
        {
            _canvas = HudKit.MakeCanvas(transform, "GameHUDCanvas", 20);
            var root = (RectTransform)_canvas.transform;

            _vignette = HudKit.Image(root, "DownVignette", new Color(HudKit.Accent.r * 0.5f, 0f, 0.02f, 0f), HudKit.VignetteSprite);
            HudKit.Stretch(_vignette.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            _safe = HudKit.Fill(root, "Safe");
            _gameplay = HudKit.Fill(_safe, "Gameplay");

            // ---- Grace (top left)
            _graceJP = HudKit.Text(_gameplay, "GraceJP", 44, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Accent);
            Place(_graceJP.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(64, -40), new Vector2(520, 60));
            _graceEN = HudKit.Text(_gameplay, "GraceEN", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(_graceEN.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(66, -100), new Vector2(520, 34));
            _seals = HudKit.Text(_gameplay, "Seals", 20, TextAnchor.UpperLeft, HudKit.Face.Sans, new Color(HudKit.Ink.r, HudKit.Ink.g, HudKit.Ink.b, 0.45f));
            Place(_seals.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(66, -134), new Vector2(520, 30));
            _graceWarn = HudKit.Text(_gameplay, "GraceWarn", 20, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Accent);
            Place(_graceWarn.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(66, -166), new Vector2(560, 60));

            // ---- Objective (top centre)
            _objRule = HudKit.Rule(_gameplay, "ObjRule", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -36), new Vector2(84, 2), new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.9f));
            _objJP = HudKit.Text(_gameplay, "ObjJP", 24, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_objJP.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -48), new Vector2(1100, 34), new Vector2(0.5f, 1));
            _objEN = HudKit.Text(_gameplay, "ObjEN", 32, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_objEN.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -84), new Vector2(1100, 44), new Vector2(0.5f, 1));
            // REVIEW R6: the host has gone quiet (app backgrounded / connection failing)
            _hostBanner = HudKit.Text(_safe, "HostBanner", 26, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_hostBanner.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -150), new Vector2(1300, 80), new Vector2(0.5f, 1));
            _hostBanner.text = "";

            // ---- LCD readouts (top right)
            _lcdPanel = HudKit.Rect(_gameplay, "LCD", new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-56, -36), new Vector2(340, 10));
            var lcdBack = _lcdPanel.gameObject.AddComponent<Image>();
            lcdBack.sprite = HudKit.RoundedSprite; lcdBack.type = Image.Type.Sliced; lcdBack.color = HudKit.LcdBack; lcdBack.raycastTarget = false;
            // active trial variants, under the LCD panel
            _variantsText = HudKit.Text(_gameplay, "Variants", 19, TextAnchor.UpperRight, HudKit.Face.Sans, new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.9f));
            Place(_variantsText.rect, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-58, -260), new Vector2(560, 80), new Vector2(1, 1));

            // ---- Shared progress (e.g. both brakes)
            _progress = HudKit.Rect(_gameplay, "Progress", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -150), new Vector2(620, 70));
            _progressText = HudKit.Text(_progress, "Text", 24, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_progressText.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(620, 36), new Vector2(0.5f, 1));
            _progressBar = HudKit.Bar(_progress, "Bar", new Vector2(0, -12), new Vector2(560, 6), HudKit.Lcd);

            // ---- Subtitles (bottom centre)
            _subBand = HudKit.Rect(_safe, "Subtitles", new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 150), new Vector2(1500, 170));
            var band = HudKit.Image(_subBand, "Band", new Color(0, 0, 0, 0.45f), HudKit.GradientSprite);
            HudKit.Stretch(band.rectTransform, new Vector2(0, 0), new Vector2(1, 1), new Vector2(-200, -40), new Vector2(200, 10));
            _subSpeaker = HudKit.Text(_subBand, "Speaker", 22, TextAnchor.LowerCenter, HudKit.Face.Serif, new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.95f));
            Place(_subSpeaker.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, 0), new Vector2(1400, 30), new Vector2(0.5f, 1));
            _subJP = HudKit.Text(_subBand, "JP", 34, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_subJP.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -34), new Vector2(1450, 50), new Vector2(0.5f, 1));
            _subEN = HudKit.Text(_subBand, "EN", 30, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_subEN.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -88), new Vector2(1450, 80), new Vector2(0.5f, 1));
            _subBand.gameObject.SetActive(false);

            // ---- Toast (centre, slightly low)
            _toastJP = HudKit.Text(_gameplay, "ToastJP", 26, TextAnchor.LowerCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_toastJP.rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -150), new Vector2(1200, 40));
            _toastEN = HudKit.Text(_gameplay, "ToastEN", 30, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_toastEN.rect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -192), new Vector2(1200, 44));

            // ---- Tutorial hints (left middle)
            _hintJP = HudKit.Text(_gameplay, "HintJP", 22, TextAnchor.LowerLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(_hintJP.rect, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(64, 150), new Vector2(640, 34), new Vector2(0, 0.5f));
            _hintEN = HudKit.Text(_gameplay, "HintEN", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_hintEN.rect, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(64, 100), new Vector2(640, 70), new Vector2(0, 0.5f));

            // ---- Downed overlay (centre)
            _downed = HudKit.Rect(_safe, "Downed", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 60), new Vector2(900, 360));
            _downTitle = HudKit.Text(_downed, "Title", 40, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.Accent);
            Place(_downTitle.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -30), new Vector2(900, 60));
            _downTimer = HudKit.Text(_downed, "Timer", 96, TextAnchor.MiddleCenter, HudKit.Face.Mono, HudKit.Ink);
            Place(_downTimer.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -120), new Vector2(900, 120));
            _downHint = HudKit.Text(_downed, "Hint", 26, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_downHint.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -215), new Vector2(900, 70));
            _downRevive = HudKit.Text(_downed, "Revive", 26, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_downRevive.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -275), new Vector2(900, 40));
            _downBar = HudKit.Bar(_downed, "ReviveBar", new Vector2(0, -150), new Vector2(520, 6), HudKit.Ink);
            // nobody standing to help: get up alone (uses the one revive) — press and hold
            _selfRevive = HudKit.Button(_downed, "SelfRevive", "長押しで自力で起き上がる", "Hold to get up on your own", null, new Vector2(560, 104));
            Place((RectTransform)_selfRevive.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, -130), new Vector2(560, 104), new Vector2(0.5f, 0));
            var trig = _selfRevive.gameObject.AddComponent<UnityEngine.EventSystems.EventTrigger>();
            AddTrigger(trig, UnityEngine.EventSystems.EventTriggerType.PointerDown, () => SetSelfHold(true));
            AddTrigger(trig, UnityEngine.EventSystems.EventTriggerType.PointerUp, () => SetSelfHold(false));
            AddTrigger(trig, UnityEngine.EventSystems.EventTriggerType.PointerExit, () => SetSelfHold(false));
            _selfReviveBar = HudKit.Bar(_selfRevive.transform, "Bar", new Vector2(0, -44), new Vector2(480, 4), HudKit.Accent);
            _selfRevive.gameObject.SetActive(false);
            _downed.gameObject.SetActive(false);

            // ---- Reviving someone (reviver)
            _reviving = HudKit.Rect(_safe, "Reviving", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 200), new Vector2(700, 90));
            _revivingText = HudKit.Text(_reviving, "Text", 28, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_revivingText.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(700, 44), new Vector2(0.5f, 1));
            _revivingBar = HudKit.Bar(_reviving, "Bar", new Vector2(0, -16), new Vector2(480, 6), HudKit.Ink);
            _reviving.gameObject.SetActive(false);

            // ---- Ping marker
            _ping = HudKit.Rect(_canvas.transform, "Ping", Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(56, 56));
            var pingImg = _ping.gameObject.AddComponent<Image>();
            pingImg.sprite = HudKit.DiamondSprite; pingImg.color = HudKit.Accent; pingImg.raycastTarget = false;
            _pingLabel = HudKit.Text(_ping, "Label", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_pingLabel.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, -8), new Vector2(400, 60), new Vector2(0.5f, 1));
            _ping.gameObject.SetActive(false);

            // ---- Shade UI
            _shade = HudKit.Fill(_safe, "Shade");
            _shadeTap = HudKit.Button(_shade, "TapToCycle", "", "", () => ShadeController.Local?.Next(), new Vector2(10, 10));
            HudKit.Stretch((RectTransform)_shadeTap.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _shadeTap.GetComponent<Image>().color = new Color(0, 0, 0, 0.001f);
            _shadeTitle = HudKit.Text(_shade, "Title", 34, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.InkDim);
            Place(_shadeTitle.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 330), new Vector2(1000, 50), new Vector2(0.5f, 0));
            _shadeWatching = HudKit.Text(_shade, "Watching", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_shadeWatching.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 290), new Vector2(1000, 40), new Vector2(0.5f, 0));
            var next = HudKit.Button(_shade, "Next", "次の仲間", "Next ▸", () => ShadeController.Local?.Next(), new Vector2(240, 96));
            Place((RectTransform)next.transform, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-80, 80), new Vector2(240, 96), new Vector2(1, 0));
            _pingBtn = HudKit.Button(_shade, "Ping", "合図（1回）", "Ping", () => ShadeController.Local?.Ping(), new Vector2(240, 96));
            Place((RectTransform)_pingBtn.transform, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-340, 80), new Vector2(240, 96), new Vector2(1, 0));
            _shade.gameObject.SetActive(false);

            // ---- Fallback pause (only when the player owner's pause menu isn't there)
            _pauseBtn = HudKit.Button(_gameplay, "PauseBtn", "", "II", TogglePause, new Vector2(84, 84));
            Place((RectTransform)_pauseBtn.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(600, -40), new Vector2(84, 84), new Vector2(0, 1));
            _pause = HudKit.Fill(_safe, "Pause");
            var pv = HudKit.Image(_pause, "Veil", new Color(0, 0, 0, 0.7f)); HudKit.Stretch(pv.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            pv.raycastTarget = true;
            var pr = HudKit.Button(_pause, "Resume", "再開", "Resume", TogglePause, new Vector2(420, 110));
            ((RectTransform)pr.transform).anchoredPosition = new Vector2(0, 70);
            var pl = HudKit.Button(_pause, "Leave", "部屋を出る", "Leave room", () => { TogglePause(); SessionService.Instance?.Leave("left"); }, new Vector2(420, 110));
            ((RectTransform)pl.transform).anchoredPosition = new Vector2(0, -70);
            _pause.gameObject.SetActive(false);

            _devPrompt = HudKit.Text(_gameplay, "DevPrompt", 28, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_devPrompt.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 330), new Vector2(1000, 80));

            BuildResult(root);

            _flash = HudKit.Image(root, "Flash", new Color(1, 1, 1, 0));
            HudKit.Stretch(_flash.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _black = HudKit.Image(root, "Black", new Color(0, 0, 0, 0));
            HudKit.Stretch(_black.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            RefreshGrace();
            SetGameplayVisible(false);
        }

        void BuildResult(RectTransform root)
        {
            _result = HudKit.Fill(root, "Result");
            var veil = HudKit.Image(_result, "Veil", new Color(0, 0, 0, 0.72f));
            HudKit.Stretch(veil.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            veil.raycastTarget = true;
            var card = HudKit.Rect(_result, "Card", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1180, 860));
            var cardImg = card.gameObject.AddComponent<Image>();
            cardImg.sprite = HudKit.RoundedSprite; cardImg.type = Image.Type.Sliced; cardImg.color = new Color(0.04f, 0.04f, 0.05f, 0.92f);

            _resHeadJP = HudKit.Text(card, "HeadJP", 34, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Accent);
            Place(_resHeadJP.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -50), new Vector2(1000, 50), new Vector2(0.5f, 1));
            _resHeadEN = HudKit.Text(card, "HeadEN", 64, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink);
            Place(_resHeadEN.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -100), new Vector2(1000, 84), new Vector2(0.5f, 1));
            HudKit.Rule(card, "Rule1", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -205), new Vector2(980, 2));
            _resTitle = HudKit.Text(card, "Title", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_resTitle.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -222), new Vector2(1000, 40), new Vector2(0.5f, 1));
            _resReason = HudKit.Text(card, "Reason", 28, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_resReason.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -270), new Vector2(1000, 80), new Vector2(0.5f, 1));
            _resTime = HudKit.Text(card, "Time", 26, TextAnchor.UpperCenter, HudKit.Face.Mono, HudKit.Lcd);
            Place(_resTime.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -350), new Vector2(1000, 40), new Vector2(0.5f, 1));
            _resPlayers = HudKit.Text(card, "Players", 24, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_resPlayers.rect, new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -400), new Vector2(1000, 200), new Vector2(0.5f, 1));
            _resGrace = HudKit.Text(card, "Grace", 32, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Accent);
            Place(_resGrace.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 260), new Vector2(1000, 50), new Vector2(0.5f, 0));
            _resSeal = HudKit.Text(card, "Seal", 24, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_resSeal.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 220), new Vector2(1000, 36), new Vector2(0.5f, 0));

            _resRetry = HudKit.Button(card, "Retry", "もう一度", "Retry", () => TrialController.Active?.RequestRetry(), new Vector2(300, 110), true);
            _resDawn = HudKit.Button(card, "Dawn", "夜明けへ", "On to dawn", () => TrialController.Active?.RequestContinue(), new Vector2(420, 110), true);
            Place((RectTransform)_resDawn.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-230, 60), new Vector2(420, 110), new Vector2(0.5f, 0));
            Place((RectTransform)_resRetry.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-330, 60), new Vector2(300, 110), new Vector2(0.5f, 0));
            _resLobby = HudKit.Button(card, "Lobby", "ロビーへ", "Back to lobby", () => TrialController.Active?.RequestLobby(), new Vector2(300, 110));
            Place((RectTransform)_resLobby.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 60), new Vector2(300, 110), new Vector2(0.5f, 0));
            _resLeave = HudKit.Button(card, "Leave", "退出", "Leave", () => SessionService.Instance?.Leave("left"), new Vector2(300, 110));
            Place((RectTransform)_resLeave.transform, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(330, 60), new Vector2(300, 110), new Vector2(0.5f, 0));
            _resWait = HudKit.Text(card, "Wait", 24, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_resWait.rect, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-165, 100), new Vector2(620, 40), new Vector2(0.5f, 0.5f));
            _result.gameObject.SetActive(false);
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

        // ================================================================== public API
        public void SetGameplayVisible(bool on)
        {
            GameplayVisible = on;
            _gameplay.gameObject.SetActive(on);
            if (!on)
            {
                _downed.gameObject.SetActive(false); _reviving.gameObject.SetActive(false); _shade.gameObject.SetActive(false);
                _result.gameObject.SetActive(false); _pause.gameObject.SetActive(false); _ping.gameObject.SetActive(false);
                _vignette.color = new Color(_vignette.color.r, _vignette.color.g, _vignette.color.b, 0f);
            }
        }

        /// <summary>Instant black (alpha 1) or clear.</summary>
        public void SetBlack(float alpha) { _blackTarget = alpha; SetA(_black, alpha); _blackDelay = 0; }

        public void FadeTo(float alpha, float seconds, float delay = 0f)
        {
            _blackTarget = alpha; _blackSpeed = 1f / Mathf.Max(0.01f, seconds); _blackDelay = delay;
        }

        public void Flash(Color c, float seconds)
        {
            _flash.color = new Color(c.r, c.g, c.b, 1f); _flashA = 1f; _flashDecay = 1f / Mathf.Max(0.05f, seconds);
        }

        public void Toast(string jp, string en, float seconds = 2.8f)
        {
            _toastJP.text = jp; _toastEN.text = en; _toastUntil = Time.unscaledTime + seconds;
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
            _pingLabel.text = $"影の合図\n<size=18>Shade ping — {fromName}</size>";
            Toast("影が何かを示している。", "A Shade is pointing at something.", 3f);
        }

        public void ShowResult(TrialController t, bool cleared, string jp, string en, float seconds, TrialOutcome o)
        {
            _result.gameObject.SetActive(true);
            _resHeadJP.text = cleared ? "生還" : "失敗";
            _resHeadEN.text = cleared ? "CLEARED" : "FAILED";
            _resHeadEN.color = cleared ? HudKit.Ink : HudKit.Accent;
            _resTitle.text = $"{t.TitleJP}　{t.TitleEN.ToUpperInvariant()}　·　{t.HouseJP} {Roman(t.Rank)} / {t.HouseEN} {Roman(t.Rank)}";
            _resReason.text = $"{jp}\n<size=24>{en}</size>";
            _resTime.text = TrialController.Clock(seconds);
            var sb = new StringBuilder();
            foreach (var p in PlayerNetSync.All)
            {
                if (p == null || p.Vitals == null) continue;
                string st = p.Vitals.IsAliveOrDowned ? "生存 Alive" : "死亡 Lost";
                sb.Append(p.DisplayName).Append("   —   ").Append(st).Append('\n');
            }
            _resPlayers.text = sb.ToString();
            var def = t.Definition;
            string sealName = def != null ? $"{def.TitleJP}  {def.TitleEN}" : o.SealId;
            if (o.Late)
            {
                _resGrace.text = "参加する前に終わった   <size=22>This trial ended before you arrived. Nothing changes for you.</size>";
                _resSeal.text = "";
            }
            else if (o.Practice)
            {
                _resGrace.text = "練習 — 猶予と印は変わらない   <size=22>Practice — Grace and Seals are unchanged</size>";
                _resSeal.text = "";
            }
            else if (o.WasShade)
            {
                _resGrace.text = "影として見届けた   <size=22>You watched as a Shade. A new survivor wakes at dawn.</size>";
                _resSeal.text = "";
            }
            else
            {
                if (o.Cleared && o.Survived) _resGrace.text = $"{Grace.LabelJP(o.GraceBefore)}  →  {Grace.LabelJP(o.GraceAfter)}   <size=22>(+{o.GraceAfter - o.GraceBefore} Grace)</size>";
                else if (!o.Survived) _resGrace.text = $"このサバイバーは失われた。<size=22>  This survivor is lost. A new one wakes at dawn ({Grace.LabelEN(Grace.StartDays)}).</size>";
                else _resGrace.text = $"{Grace.LabelJP(o.GraceAfter)} — 夜明けに1日減る   <size=22>Not cleared: one day of Grace is lost at dawn.</size>";
                _resSeal.text = o.Cleared && o.Survived ? (o.NewSeal ? $"新しい印を得た — Seal earned: {sealName}" : $"印はすでにある — Seal already held: {sealName}") : "";
            }
            string vars = TrialVariants.Names(t.DefinitionId, t.Variants, false);
            if (!string.IsNullOrEmpty(vars)) _resTitle.text += $"\n<size=20><color=#C8283A>変則  {TrialVariants.Names(t.DefinitionId, t.Variants, true)}  ·  {vars}</color></size>";
            bool host = t.LocalIsHost;
            bool campaign = t.CountsForProgress;
            _resRetry.gameObject.SetActive(host && !campaign);
            _resLobby.gameObject.SetActive(host && !campaign);
            _resDawn.gameObject.SetActive(host && campaign);
            ((RectTransform)_resLeave.transform).anchoredPosition = new Vector2(campaign ? 230 : 330, 60);
            _resWait.SetActive(!host);
            _resWait.text = campaign ? "ホストが夜明けへ進むのを待っています…  Waiting for the host…" : "ホストの選択を待っています…  Waiting for the host…";
            RigLink.InputEnabled = false;
        }

        static string Roman(int n) => n switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", 6 => "VI", 7 => "VII", 8 => "VIII", 9 => "IX", 10 => "X", _ => n.ToString() };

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
            _seals.text = Seals.Count > 0 ? $"印 {Seals.Count}  ·  Seals {Seals.Count}" : "";
        }

        void UpdateHostBanner()
        {
            var s = NetSession.Instance;
            float silent = s != null ? s.HostSilentSeconds : 0f;
            if (silent < 2f) { _hostBanner.text = ""; return; }
            float left = Mathf.Max(0f, 30f - silent);
            _hostBanner.text = $"<color=#C8283A>●</color> ホストの応答がない — 再開を待っている（{Mathf.CeilToInt(left)}秒）\n" +
                               "<size=19>The host's game is paused or their connection is weak. Waiting for them to come back.</size>";
        }

        /// <summary>Grace warnings: the last night, and the red light.</summary>
        void UpdateGraceWarning()
        {
            var me = PlayerVitals.Local;
            string w = "";
            float pulse = 0.55f + 0.45f * Mathf.Abs(Mathf.Sin(Time.unscaledTime * 2.2f));
            if (me != null && me.IsSpawned && me.IsDoomed && me.IsAliveOrDowned)
            {
                w = "赤い光が降りている\n<size=17>The red light is on you.</size>";
                _graceJP.color = new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, pulse);
                _graceJP.text = Grace.LabelJP(0); _graceEN.text = Grace.LabelEN(0);
            }
            else
            {
                _graceJP.color = HudKit.Accent;
                var loop = Campaign.Instance;
                bool campaign = loop != null && (loop.InHubLoop || loop.IsCampaignTrial);
                if (campaign && !SaveSystem.Data.awaitingNewSurvivor && Grace.Days == 1 && loop.P != LoopPhase.Dawn)
                {
                    w = "最後の夜 — 今夜ランタンを越えなければ、夜明けに赤い光が来る\n<size=17>Last night: clear a Lantern tonight, or the red light comes at dawn.</size>";
                    _graceWarn.alpha = pulse;
                }
            }
            _graceWarn.text = w;
        }

        void OnSubtitle(string speaker, string jp, string en, float seconds)
        {
            if (!GameSettings.Subtitles) return;
            _subSpeaker.text = speaker ?? "";
            _subJP.text = jp ?? "";
            _subEN.text = en ?? "";
            _subUntil = Time.unscaledTime + Mathf.Max(1.5f, seconds);
            _subBand.gameObject.SetActive(true);
            NetLog.Event("subtitle", $"{speaker}: {jp} / {en}");
        }

        // ================================================================== per frame
        void Update()
        {
            float now = Time.unscaledTime, dt = Time.unscaledDeltaTime;
            ApplySafeArea();

            // fades
            if (_blackDelay > 0) _blackDelay -= dt;
            else SetA(_black, Mathf.MoveTowards(_black.color.a, _blackTarget, _blackSpeed * dt));
            _black.raycastTarget = _black.color.a > 0.98f;
            if (_flashA > 0) { _flashA = Mathf.Max(0, _flashA - _flashDecay * dt); SetA(_flash, _flashA); }

            // subtitles
            if (_subBand.gameObject.activeSelf)
            {
                float a = Mathf.Clamp01((_subUntil - now) / 0.4f);
                _subJP.alpha = a; _subEN.alpha = a * 0.75f; _subSpeaker.alpha = a;
                if (now > _subUntil) _subBand.gameObject.SetActive(false);
            }

            if (!GameplayVisible) return;

            // toast + hints
            float ta = Mathf.Clamp01((_toastUntil - now) / 0.5f);
            _toastJP.alpha = ta * 0.75f; _toastEN.alpha = ta;
            if (now > _hintUntil && _hintQueue.Count > 0)
            {
                var h = _hintQueue.Dequeue();
                _hintJP.text = h.jp; _hintEN.text = h.en; _hintUntil = now + 5f;
            }
            float ha = Mathf.Clamp01((_hintUntil - now) / 0.6f) * Mathf.Clamp01((5f - (_hintUntil - now)) / 0.4f);
            _hintJP.alpha = ha * 0.7f; _hintEN.alpha = ha;

            UpdateTrial();
            UpdateGraceWarning();
            UpdateHostBanner();
            UpdateVitals(dt);
            UpdatePing(now);
            UpdateDevPrompt();

            _pauseBtn.gameObject.SetActive(!RigLink.HasPauseMenu && !_result.gameObject.activeSelf);
            var kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame && !RigLink.HasPauseMenu && !_result.gameObject.activeSelf) TogglePause();
        }

        void UpdateTrial()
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
            _objJP.SetActive(has); _objEN.SetActive(has); _objRule.gameObject.SetActive(has && !string.IsNullOrEmpty(t.ObjectiveEN));
            _lcdPanel.gameObject.SetActive(has);
            string vjp = tc != null && tc.IsSpawned ? TrialVariants.Names(tc.DefinitionId, tc.Variants, true) : "";
            _variantsText.text = string.IsNullOrEmpty(vjp) ? "" : $"変則  {vjp}\n<size=16>{TrialVariants.Names(tc.DefinitionId, tc.Variants, false)}</size>";
            if (!has) { _progress.gameObject.SetActive(false); return; }
            _objJP.text = t.ObjectiveJP;
            _objEN.text = t.ObjectiveEN;

            _readouts.Clear();
            t.GetReadouts(_readouts);
            while (_lcdRows.Count < _readouts.Count)
            {
                int i = _lcdRows.Count;
                var l = HudKit.Text(_lcdPanel, "L" + i, 18, TextAnchor.UpperLeft, HudKit.Face.Sans, new Color(HudKit.Lcd.r, HudKit.Lcd.g, HudKit.Lcd.b, 0.6f));
                var v = HudKit.Text(_lcdPanel, "V" + i, 40, TextAnchor.UpperRight, HudKit.Face.Mono, HudKit.Lcd);
                _lcdRows.Add((l, v));
            }
            for (int i = 0; i < _lcdRows.Count; i++)
            {
                bool on = i < _readouts.Count;
                _lcdRows[i].label.SetActive(on); _lcdRows[i].value.SetActive(on);
                if (!on) continue;
                var r = _readouts[i];
                Place(_lcdRows[i].label.rect, new Vector2(0, 1), new Vector2(0, 1), new Vector2(22, -14 - i * 72), new Vector2(300, 26));
                Place(_lcdRows[i].value.rect, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-22, -30 - i * 72), new Vector2(300, 50), new Vector2(1, 1));
                _lcdRows[i].label.text = $"{r.LabelJP}  {r.LabelEN}";
                _lcdRows[i].value.text = r.Value;
                var c = r.Alert && Mathf.Repeat(Time.unscaledTime, 1f) < 0.5f ? HudKit.Accent : HudKit.Lcd;
                _lcdRows[i].value.color = c;
            }
            _lcdPanel.sizeDelta = new Vector2(340, 24 + _readouts.Count * 72);
            _variantsText.rect.anchoredPosition = new Vector2(-58, -36 - (24 + _readouts.Count * 72) - 14);

            bool prog = t.GetProgress(out var pjp, out var pen, out var pv);
            _progress.gameObject.SetActive(prog);
            if (prog) { _progressText.text = $"{pjp}  ·  {pen}"; _progressBar.fillAmount = pv; }
        }

        void UpdateVitals(float dt)
        {
            var me = PlayerVitals.Local;
            var st = me != null && me.IsSpawned ? me.State : VitalState.Alive;
            bool downed = st == VitalState.Downed, dead = st == VitalState.Dead, shade = st == VitalState.Shade;

            float vigTarget = downed ? 0.85f : dead ? 0.6f : 0f;
            var vc = _vignette.color; vc.a = Mathf.MoveTowards(vc.a, vigTarget, dt * 1.5f); _vignette.color = vc;

            _downed.gameObject.SetActive(downed || dead);
            if (downed)
            {
                _downTitle.text = "倒れた — DOWNED";
                float r = me.BleedRemaining;
                _downTimer.text = TrialController.Clock(Mathf.Ceil(r));
                _downTimer.color = r < 10f && Mathf.Repeat(Time.unscaledTime, 1f) < 0.5f ? HudKit.Accent : HudKit.Ink;
                _downHint.text = "仲間が助け起こすのを待て\n<size=22>Wait for a teammate to revive you. This is your only revive in this trial.</size>";
                bool rev = me.BeingRevived;
                _downBar.transform.parent.gameObject.SetActive(rev);
                _downBar.fillAmount = me.ReviveProgress;
                var who = rev ? PlayerNetSync.ForClient(me.ReviverClientId) : null;
                _downRevive.text = me.SelfReviving ? "起き上がっている…  Getting up" : rev ? $"{who?.DisplayName} が助け起こしている…  Being revived" : "";
                UpdateSelfRevive(me, dt);
            }
            else if (dead)
            {
                _selfRevive.gameObject.SetActive(false);
                _downTitle.text = "死亡 — LOST";
                _downTimer.text = "";
                _downHint.text = $"{me.Cause}\n<size=22>You will watch the others as a Shade.</size>";
                _downRevive.text = "";
                _downBar.transform.parent.gameObject.SetActive(false);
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
                _revivingText.text = $"助け起こしている…  Reviving {PlayerNetSync.Of(target.gameObject)?.DisplayName}";
                _revivingBar.fillAmount = target.ReviveProgress;
            }

            // Shade
            _shade.gameObject.SetActive(shade && !_result.gameObject.activeSelf);
            if (shade)
            {
                var sc = ShadeController.Local;
                _shadeTitle.text = "影 — SHADE";
                _shadeWatching.text = sc != null && !string.IsNullOrEmpty(sc.TargetName) ? $"{sc.TargetName} を見守っている  ·  Watching {sc.TargetName}   (tap to switch)" : "";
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
            else HudKit.SetButtonText(_selfRevive, "長押しで自力で起き上がる（復活1回分）", "Hold to get up on your own (uses your revive)");
            var kb = Keyboard.current;
            if (kb != null && alone)
            {
                if (kb.eKey.wasPressedThisFrame) SetSelfHold(true);
                if (kb.eKey.wasReleasedThisFrame) SetSelfHold(false);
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
                    float scale = _canvas.scaleFactor > 0 ? _canvas.scaleFactor : 1f;
                    _ping.anchoredPosition = new Vector2(sp.x, sp.y) / scale;
                    _ping.localScale = Vector3.one * (1f + 0.15f * Mathf.Sin(now * 6f));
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

        Rect _lastSafe;
        void ApplySafeArea()
        {
            var sa = Screen.safeArea;
            if (sa == _lastSafe || Screen.width <= 0 || Screen.height <= 0) return;
            _lastSafe = sa;
            _safe.anchorMin = new Vector2(sa.xMin / Screen.width, sa.yMin / Screen.height);
            _safe.anchorMax = new Vector2(sa.xMax / Screen.width, sa.yMax / Screen.height);
            _safe.offsetMin = _safe.offsetMax = Vector2.zero;
        }

        static void SetA(Graphic g, float a) { var c = g.color; c.a = a; g.color = c; }

        /// <summary>Called by SceneFlow when a gameplay scene starts/ends.</summary>
        public void ResetForScene()
        {
            _selfHolding = false;
            _result.gameObject.SetActive(false);
            _pause.gameObject.SetActive(false);
            _pingUntil = 0; _toastUntil = 0;
            _hintQueue.Clear(); _hintUntil = 0;
            _subBand.gameObject.SetActive(false);
        }

        public bool ResultVisible => _result.gameObject.activeSelf;
    }
}
