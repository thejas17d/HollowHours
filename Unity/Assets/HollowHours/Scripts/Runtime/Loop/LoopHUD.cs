using System.Collections.Generic;
using System.Text;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using HollowHours.Trials;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.Loop
{
    /// <summary>
    /// The loop's screen layer (persistent, created with the Campaign): phase title cards (dawn / nightfall / the choice),
    /// the dawn report (your Grace change and everyone else's), the Lantern board (one card per Lantern + "wait for dawn",
    /// votes live), the host's "end the day" pill, the Lost card, the red-light loss card, and a 印 SEALS button on the pause
    /// menu. Style: docs/ARCHITECTURE.md "Look & UI style" (HudKit).
    /// </summary>
    public class LoopHUD : MonoBehaviour
    {
        public static LoopHUD Instance { get; private set; }

        public static void Ensure()
        {
            if (Instance != null) return;
            var go = new GameObject("LoopHUD");
            DontDestroyOnLoad(go);
            go.AddComponent<LoopHUD>();
            go.AddComponent<RedLight>();
        }

        RectTransform _root, _safe;
        // phase card
        HText _cardJP, _cardEN, _cardSub;
        CanvasGroup _cardGroup;
        float _cardUntil, _cardShownAt;
        // dawn report
        HText _report;
        float _reportUntil;
        // board
        RectTransform _board, _cards;
        HText _boardHead, _boardRule, _boardClock;
        Button _boardClose, _reopen, _skipDay, _beginAgain;
        bool _boardOpen, _boardDismissed;
        string _boardSig = "";
        readonly List<CardUI> _cardUis = new List<CardUI>();
        // lost
        RectTransform _lost;
        HText _lostText;
        // local loss card
        RectTransform _loss;
        float _lossUntil;
        // pause → seals
        Canvas _pauseCanvas;
        Button _sealsBtn;

        LoopPhase _seenPhase = (LoopPhase)255;
        bool _inputTaken;

        class CardUI
        {
            public sbyte choice;
            public RectTransform rect;
            public Image frame;
            public HText votes, tag;
            public Button pick;
        }

        void Awake()
        {
            Instance = this;
            Build();
            Campaign.DawnApplied += OnDawn;
            RedLight.LocalLost += OnLocalLost;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Campaign.DawnApplied -= OnDawn;
            RedLight.LocalLost -= OnLocalLost;
        }

        // ================================================================== build
        void Build()
        {
            var canvas = HudKit.MakeCanvas(transform, "LoopCanvas", 40);
            _root = (RectTransform)canvas.transform;
            _safe = HudKit.Fill(_root, "Safe");

            // phase title card
            var card = HudKit.Rect(_safe, "PhaseCard", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 170), new Vector2(1600, 330));
            _cardGroup = card.gameObject.AddComponent<CanvasGroup>(); _cardGroup.blocksRaycasts = false; _cardGroup.alpha = 0f;
            var shade = HudKit.Image(card, "Shade", new Color(0, 0, 0, 0.45f), HudKit.GradientSprite);
            HudKit.Stretch(shade.rectTransform, new Vector2(0, 0), new Vector2(1, 1), new Vector2(-300, -40), new Vector2(300, 40));
            _cardJP = HudKit.Text(card, "JP", 88, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.Ink);
            Place(_cardJP.rect, new Vector2(0, 205), new Vector2(1600, 120));
            HudKit.Rule(card, "Rule", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 128), new Vector2(120, 3), HudKit.Accent);
            _cardEN = HudKit.Text(card, "EN", 30, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(_cardEN.rect, new Vector2(0, 88), new Vector2(1600, 46));
            _cardSub = HudKit.Text(card, "Sub", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            Place(_cardSub.rect, new Vector2(0, 40), new Vector2(1500, 120), new Vector2(0.5f, 1f));

            // dawn report (left, under the Grace readout)
            _report = HudKit.Text(_safe, "DawnReport", 23, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            _report.rect.anchorMin = _report.rect.anchorMax = new Vector2(0, 1); _report.rect.pivot = new Vector2(0, 1);
            _report.rect.anchoredPosition = new Vector2(66, -240); _report.rect.sizeDelta = new Vector2(760, 360);

            // host: end the day / reopen the board (top centre, under the objective)
            _skipDay = HudKit.Button(_safe, "SkipDay", "夜を待たない", "End the day now", () => Campaign.Instance?.SkipDay(), new Vector2(360, 92));
            PlaceTop((RectTransform)_skipDay.transform, -200);
            _reopen = HudKit.Button(_safe, "Reopen", "ランタンを見る", "Show the Lanterns", () => { _boardDismissed = false; SetBoard(true); }, new Vector2(380, 92), true);
            PlaceTop((RectTransform)_reopen.transform, -200);

            BuildBoard();
            BuildLost();
            BuildLoss();

            // pause menu: 印 SEALS (bottom-left, free spot; drawn above the pause menu)
            _pauseCanvas = HudKit.MakeCanvas(transform, "LoopPauseCanvas", 61);
            _sealsBtn = HudKit.Button(_pauseCanvas.transform, "Seals", "印", "SEALS", SealsCodex.Open, new Vector2(240, 96));
            var sr = (RectTransform)_sealsBtn.transform;
            sr.anchorMin = sr.anchorMax = new Vector2(0, 0); sr.pivot = new Vector2(0, 0); sr.anchoredPosition = new Vector2(150, 420);
            _pauseCanvas.gameObject.SetActive(false);
        }

        static void Place(RectTransform r, Vector2 pos, Vector2 size, Vector2? pivot = null)
        {
            r.anchorMin = r.anchorMax = new Vector2(0.5f, 0f);
            r.pivot = pivot ?? new Vector2(0.5f, 0.5f);
            r.anchoredPosition = pos; r.sizeDelta = size;
        }

        static void PlaceTop(RectTransform r, float y)
        {
            r.anchorMin = r.anchorMax = new Vector2(0.5f, 1f); r.pivot = new Vector2(0.5f, 1f); r.anchoredPosition = new Vector2(0, y);
        }

        void BuildBoard()
        {
            _board = HudKit.Fill(_root, "LanternBoard");
            var veil = HudKit.Image(_board, "Veil", new Color(0.01f, 0.01f, 0.02f, 0.78f));
            HudKit.Stretch(veil.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            veil.raycastTarget = true;
            _boardHead = HudKit.Text(_board, "Head", 54, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink);
            PlaceTop(_boardHead.rect, -46); _boardHead.rect.sizeDelta = new Vector2(1800, 76);
            _boardHead.text = "今夜のランタン";
            var en = HudKit.Text(_board, "HeadEN", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            PlaceTop(en.rect, -124); en.rect.sizeDelta = new Vector2(1800, 34);
            en.text = "T O N I G H T ' S   L A N T E R N S";
            _boardRule = HudKit.Text(_board, "Rule", 21, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            PlaceTop(_boardRule.rect, -164); _boardRule.rect.sizeDelta = new Vector2(1900, 34);
            _boardClock = HudKit.Text(_board, "Clock", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Accent);
            PlaceTop(_boardClock.rect, -202); _boardClock.rect.sizeDelta = new Vector2(1200, 40);
            _cards = HudKit.Rect(_board, "Cards", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -30), new Vector2(2200, 660));
            _boardClose = HudKit.Button(_board, "Close", "街を見る", "Look around the alley", () => { _boardDismissed = true; SetBoard(false); }, new Vector2(400, 92));
            var cr = (RectTransform)_boardClose.transform;
            cr.anchorMin = cr.anchorMax = new Vector2(0.5f, 0); cr.pivot = new Vector2(0.5f, 0); cr.anchoredPosition = new Vector2(0, 34);
            _board.gameObject.SetActive(false);
        }

        void BuildLost()
        {
            _lost = HudKit.Fill(_root, "Lost");
            var veil = HudKit.Image(_lost, "Veil", new Color(0.02f, 0f, 0f, 0.82f));
            HudKit.Stretch(veil.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var jp = HudKit.Text(_lost, "JP", 96, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.Accent);
            jp.rect.anchorMin = jp.rect.anchorMax = new Vector2(0.5f, 0.5f); jp.rect.anchoredPosition = new Vector2(0, 200); jp.rect.sizeDelta = new Vector2(1600, 130);
            jp.text = "全員が失われた";
            _lostText = HudKit.Text(_lost, "EN", 28, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            _lostText.rect.anchorMin = _lostText.rect.anchorMax = new Vector2(0.5f, 0.5f); _lostText.rect.anchoredPosition = new Vector2(0, 90); _lostText.rect.sizeDelta = new Vector2(1500, 220);
            _beginAgain = HudKit.Button(_lost, "BeginAgain", "新しいサバイバーで始める", "Begin again with new survivors", () => Campaign.Instance?.BeginAgain(), new Vector2(640, 110), true);
            var br = (RectTransform)_beginAgain.transform;
            br.anchorMin = br.anchorMax = new Vector2(0.5f, 0.5f); br.anchoredPosition = new Vector2(0, -190);
            _lost.gameObject.SetActive(false);
        }

        void BuildLoss()
        {
            _loss = HudKit.Rect(_root, "LossCard", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 40), new Vector2(1500, 300));
            var bg = HudKit.Image(_loss, "Bg", new Color(0, 0, 0, 0.6f), HudKit.GradientSprite);
            HudKit.Stretch(bg.rectTransform, Vector2.zero, Vector2.one, new Vector2(-200, -30), new Vector2(200, 30));
            var jp = HudKit.Text(_loss, "JP", 64, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.Accent);
            jp.rect.anchorMin = jp.rect.anchorMax = new Vector2(0.5f, 0.5f); jp.rect.anchoredPosition = new Vector2(0, 60); jp.rect.sizeDelta = new Vector2(1500, 100);
            jp.text = "このサバイバーは失われた";
            var en = HudKit.Text(_loss, "EN", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink);
            en.rect.anchorMin = en.rect.anchorMax = new Vector2(0.5f, 0.5f); en.rect.anchoredPosition = new Vector2(0, -10); en.rect.sizeDelta = new Vector2(1500, 120);
            en.text = "This survivor is lost. You will watch as a Shade until dawn,\nwhen a new survivor wakes with 3 days of Grace.";
            _loss.gameObject.SetActive(false);
        }

        // ================================================================== events
        void OnDawn(int day, DawnOutcome o)
        {
            var sb = new StringBuilder();
            if (o.NewSurvivor) sb.Append($"<color=#C8283A>新しいサバイバーが目覚めた</color>  A new survivor wakes — {Grace.LabelEN(o.GraceAfter)}.\n");
            else if (o.Ticked) sb.Append($"{Grace.LabelJP(o.GraceBefore)} → <color=#C8283A>{Grace.LabelJP(o.GraceAfter)}</color>   <size=19>One more night without a Seal: −1 day.</size>\n");
            else if (o.Cleared) sb.Append($"{Grace.LabelJP(o.GraceAfter)}   <size=19>Tonight's Seal kept your Grace.</size>\n");
            else sb.Append($"{Grace.LabelJP(o.GraceAfter)}\n");
            if (o.GraceAfter == 0 && !o.NewSurvivor) sb.Append("<color=#C8283A>猶予が尽きた</color>  <size=19>Your Grace has run out.</size>\n");
            else if (o.GraceAfter == 1) sb.Append("<color=#C8283A>最後の夜</color>  <size=19>Last night: clear a Lantern tonight.</size>\n");
            var s = NetSession.Instance;
            var nm = NetworkManager.Singleton;
            if (s != null && nm != null && s.Members.Count > 1)
            {
                sb.Append("<size=19>");
                foreach (var m in s.Members)
                {
                    if (m.ClientId == nm.LocalClientId) continue;
                    sb.Append($"\n{m.Name}  ·  {(m.IsShade ? "影 Shade" : Grace.LabelJP(m.Grace) + "  " + Grace.LabelEN(m.Grace))}");
                }
                sb.Append("</size>");
            }
            _report.text = sb.ToString();
            _reportUntil = Time.unscaledTime + 9f;
            LoopAudio.Dawn();
        }

        void OnLocalLost() { _lossUntil = Time.unscaledTime + 6.5f; }

        void ShowCard(string jp, string en, string sub, float seconds)
        {
            _cardJP.text = jp; _cardEN.text = en; _cardSub.text = sub ?? "";
            _cardShownAt = Time.unscaledTime;
            _cardUntil = Time.unscaledTime + seconds;
        }

        void OnPhase(Campaign c, LoopPhase p)
        {
            int day = c.Day.Value;
            switch (p)
            {
                case LoopPhase.Dawn:
                    ShowCard("夜明け", $"D A Y   {day}   ·   D A W N", $"{day}日目の朝。夜を越えた。", c.Config.dawnSeconds);
                    break;
                case LoopPhase.Day:
                    ShowCard($"{day}日目", "D A Y", "日が暮れるまで路地で休め。夜になればランタンが灯る。\n<size=21>Rest in the alley until dusk. At nightfall the Lanterns light.</size>", 4.5f);
                    break;
                case LoopPhase.Dusk:
                    ShowCard("日が暮れる", "N I G H T F A L L", "ランタンが灯る。\n<size=21>The Lanterns are lighting.</size>", c.Config.duskSeconds);
                    _boardDismissed = false;
                    break;
                case LoopPhase.Chosen:
                    SetBoard(false);
                    if (c.Chosen.Value < 0) ShowCard("夜明けを待つ", "W A I T I N G   F O R   D A W N", "今夜は試練に入らない。立っている者は猶予を1日失う。\n<size=21>No trial tonight. Everyone standing loses a day of Grace at dawn.</size>", c.Config.chosenSeconds + 2f);
                    else
                    {
                        var d = c.Chosen.Value < c.Lanterns.Count ? c.Lanterns[c.Chosen.Value].Def : null;
                        if (d != null)
                        {
                            string v = TrialVariants.Names(d.Id, c.Lanterns[c.Chosen.Value].Variants, true);
                            ShowCard($"「{d.TitleJP}」", $"{d.TitleEN.ToUpperInvariant()}   ·   {HouseInfo.EN(d.House).ToUpperInvariant()} {HouseInfo.Roman(d.Rank)}",
                                (string.IsNullOrEmpty(v) ? "" : $"<color=#C8283A>変則  {v}</color>\n") + "全員で向かう。\n<size=21>Everyone goes in.</size>", c.Config.chosenSeconds + 3f);
                        }
                    }
                    break;
            }
        }

        // ================================================================== per frame
        void Update()
        {
            var c = Campaign.Instance;
            bool live = c != null && c.IsSpawned;
            var p = live ? c.P : LoopPhase.Idle;
            bool hub = live && c.InHubLoop && SceneFlow.IsHub(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
            if (live && p != _seenPhase) { var prev = _seenPhase; _seenPhase = p; if (prev != (LoopPhase)255 || p != LoopPhase.Idle) OnPhase(c, p); }
            if (!live) _seenPhase = (LoopPhase)255;

            // phase card fade
            float now = Time.unscaledTime;
            float a = now < _cardUntil ? Mathf.Min(1f, (now - _cardShownAt) / 0.6f, (_cardUntil - now) / 0.8f) : 0f;
            if (!hub) a = 0f;
            _cardGroup.alpha = a;
            _report.alpha = hub && now < _reportUntil ? Mathf.Clamp01((_reportUntil - now) / 1f) : 0f;
            _loss.gameObject.SetActive(now < _lossUntil);

            // board: opens itself when the night starts (unless dismissed), only for those who can choose
            bool night = hub && p == LoopPhase.Night;
            bool canChoose = night && CanLocalChoose(c);
            if (night && canChoose && !_boardDismissed && !_boardOpen) SetBoard(true);
            if (!night && _boardOpen) SetBoard(false);
            if (_boardOpen) RefreshBoard(c);
            _reopen.gameObject.SetActive(night && canChoose && !_boardOpen);
            _skipDay.gameObject.SetActive(hub && p == LoopPhase.Day && c.LocalIsHost);

            // lost
            bool lost = hub && p == LoopPhase.Lost;
            _lost.gameObject.SetActive(lost);
            if (lost)
            {
                _beginAgain.gameObject.SetActive(c.LocalIsHost);
                _lostText.text = "猶予が尽き、誰も残っていない。\n<size=24>Every survivor's Grace ran out. The city keeps the dead.</size>\n\n" +
                                 (c.LocalIsHost ? "<size=22>新しいサバイバーたちで、次の夜明けから始める。  New survivors wake at the next dawn.</size>"
                                                : "<size=22>ホストを待っている…  Waiting for the host…</size>");
            }

            // pause overlay: 印 SEALS
            bool pauseOpen = HollowHours.UI.PauseMenu.Current != null && HollowHours.UI.PauseMenu.Current.IsOpen && !HollowHours.UI.PauseMenu.Current.SettingsOnly;
            if (_pauseCanvas.gameObject.activeSelf != pauseOpen) _pauseCanvas.gameObject.SetActive(pauseOpen);
        }

        bool CanLocalChoose(Campaign c)
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || c.Lanterns.Count == 0) return false;
            foreach (var m in c.EligibleVoters()) if (m.ClientId == nm.LocalClientId) return true;
            return false;
        }

        void SetBoard(bool open)
        {
            if (_boardOpen == open) return;
            _boardOpen = open;
            _board.gameObject.SetActive(open);
            if (open) { _boardSig = ""; RigLink.InputEnabled = false; _inputTaken = true; }
            else if (_inputTaken) { _inputTaken = false; if (SceneNet.Instance != null) RigLink.InputEnabled = true; }
        }

        // ================================================================== board
        void RefreshBoard(Campaign c)
        {
            var sig = new StringBuilder();
            foreach (var o in c.Lanterns) sig.Append(o.TrialId.ToString()).Append(o.Variants).Append('|');
            if (sig.ToString() != _boardSig) { _boardSig = sig.ToString(); RebuildCards(c); }

            var nm = NetworkManager.Singleton;
            var el = c.EligibleVoters();
            sbyte mine = nm != null ? c.VoteOf(nm.LocalClientId) : sbyte.MinValue;
            _boardRule.text = el.Count <= 1
                ? "一人で選ぶ — 選んだ灯りにすぐ向かう。   You choose alone: you go as soon as you choose."
                : $"過半数で決まる（同数ならホスト）— 生きている{el.Count}人で選ぶ。   The majority of the {el.Count} living decides; the host breaks ties.";
            if (c.VoteDeadline.Value > 0)
            {
                float left = Mathf.Max(0f, (float)(c.VoteDeadline.Value - c.Now));
                _boardClock.text = c.MajorityCountdown.Value
                    ? $"過半数が決まった — あと {Mathf.CeilToInt(left)} 秒で出発   Majority reached: leaving in {Mathf.CeilToInt(left)} s"
                    : $"決定まで {TrialController.Clock(Mathf.Ceil(left))}   Decided in {TrialController.Clock(Mathf.Ceil(left))}";
            }
            else _boardClock.text = "";

            foreach (var ui in _cardUis)
            {
                int n = c.VotesFor(ui.choice);
                var names = new List<string>();
                foreach (var v in c.Votes)
                    if (v.Choice == ui.choice && NetSession.Instance != null && NetSession.Instance.TryGet(v.ClientId, out var m)) names.Add(m.Name.ToString());
                ui.votes.text = n == 0 ? "<color=#E8E6E1A6>まだ誰も  ·  no votes</color>" : $"{new string('●', n)}  {n}票  <size=17>{string.Join(", ", names)}</size>";
                bool me = mine == ui.choice;
                ui.frame.color = me ? HudKit.Accent : new Color(1, 1, 1, 0.14f);
                HudKit.SetButtonText(ui.pick, me ? "選んだ" : "これにする", me ? "Your choice" : "Choose this");
                ui.pick.interactable = !me;
            }
        }

        void RebuildCards(Campaign c)
        {
            foreach (Transform t in _cards) Destroy(t.gameObject);
            _cardUis.Clear();
            int n = c.Lanterns.Count;
            const float gap = 28f, waitW = 330f;
            float w = Mathf.Clamp((2160f - waitW - gap * n) / Mathf.Max(1, n), 360f, 500f);
            float total = n * w + waitW + gap * n;
            float x = -total / 2f;
            for (int i = 0; i < n; i++)
            {
                BuildLanternCard(c, i, x + w / 2f, w);
                x += w + gap;
            }
            BuildWaitCard(x + waitW / 2f, waitW);
        }

        RectTransform CardShell(string name, float cx, float w, out Image frame)
        {
            var r = HudKit.Rect(_cards, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(cx, 0), new Vector2(w, 640));
            frame = r.gameObject.AddComponent<Image>();
            frame.sprite = HudKit.RoundedSprite; frame.type = Image.Type.Sliced; frame.color = new Color(1, 1, 1, 0.14f); frame.raycastTarget = false;
            var inner = HudKit.Image(r, "Inner", new Color(0.05f, 0.05f, 0.06f, 0.96f), HudKit.RoundedSprite);
            inner.type = Image.Type.Sliced;
            HudKit.Stretch(inner.rectTransform, Vector2.zero, Vector2.one, new Vector2(3, 3), new Vector2(-3, -3));
            return r;
        }

        static HText T(RectTransform parent, string name, float size, HudKit.Face face, Color c, float y, float h, string text, TextAnchor align = TextAnchor.UpperLeft)
        {
            var t = HudKit.Text(parent, name, size, align, face, c);
            t.rect.anchorMin = new Vector2(0, 1); t.rect.anchorMax = new Vector2(1, 1); t.rect.pivot = new Vector2(0.5f, 1);
            t.rect.offsetMin = new Vector2(30, 0); t.rect.offsetMax = new Vector2(-30, 0);
            t.rect.anchoredPosition = new Vector2(0, y); t.rect.sizeDelta = new Vector2(-60, h);
            t.text = text;
            return t;
        }

        void BuildLanternCard(Campaign c, int i, float cx, float w)
        {
            var offer = c.Lanterns[i];
            var d = offer.Def;
            var house = d != null ? d.House : House.Thread;
            var col = HouseInfo.Colour(house);
            var r = CardShell("Card_" + i, cx, w, out var frame);

            // art: the trial's card art, else a House panel with its glyph
            var art = HudKit.Rect(r, "Art", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), new Vector2(0, -3), new Vector2(-6, 200));
            if (d != null && d.CardArt != null)
            {
                var raw = art.gameObject.AddComponent<RawImage>(); raw.texture = d.CardArt; raw.raycastTarget = false;
                float aspect = (float)d.CardArt.width / Mathf.Max(1, d.CardArt.height), box = (w - 6) / 200f;
                raw.uvRect = aspect > box ? new Rect((1 - box / aspect) / 2, 0, box / aspect, 1) : new Rect(0, (1 - aspect / box) / 2, 1, aspect / box);
            }
            else
            {
                var bg = art.gameObject.AddComponent<Image>(); bg.color = new Color(col.r * 0.22f, col.g * 0.22f, col.b * 0.22f, 1f); bg.raycastTarget = false;
                var grad = HudKit.Image(art, "Grad", new Color(col.r, col.g, col.b, 0.35f), HudKit.GradientSprite);
                HudKit.Stretch(grad.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
                var g = HudKit.Text(art, "Glyph", 150, TextAnchor.MiddleCenter, HudKit.Face.Serif, new Color(col.r, col.g, col.b, 0.85f));
                HudKit.Stretch(g.rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
                g.text = HouseInfo.Glyph(house);
            }
            HudKit.Rule(r, "HouseBar", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -203), new Vector2(-6, 4), col);

            int rank = d != null ? d.Rank : 1;
            T(r, "House", 21, HudKit.Face.Sans, col, -220, 30, $"{HouseInfo.JP(house)} · {HouseInfo.EN(house).ToUpperInvariant()} {HouseInfo.Roman(rank)}   {HouseInfo.Stars(rank)}");
            T(r, "TitleJP", 54, HudKit.Face.Serif, HudKit.Ink, -254, 70, d != null ? d.TitleJP : offer.TrialId.ToString());
            T(r, "TitleEN", 24, HudKit.Face.Sans, HudKit.InkDim, -322, 32, d != null ? d.TitleEN : "");
            var blurb = d != null ? (string.IsNullOrEmpty(d.BlurbJP) ? "" : d.BlurbJP + "\n") + $"<size=17>{d.BlurbEN}</size>" : "";
            T(r, "Blurb", 19, HudKit.Face.Sans, HudKit.Ink, -362, 130, blurb);
            string players = d != null ? (d.MinPlayers == d.MaxPlayers ? $"{d.MinPlayers}人 · {d.MinPlayers} players" : $"{d.MinPlayers}–{d.MaxPlayers}人 · {d.MinPlayers}–{d.MaxPlayers} players") : "";
            var tags = new List<string>();
            if (offer.IsStory) tags.Add("<color=#E8E6E1>物語 Story</color>");
            if (offer.IsNew) tags.Add("<color=#C8283A>新 NEW</color>");
            else tags.Add("印あり Seal held");
            T(r, "Meta", 18, HudKit.Face.Sans, HudKit.InkDim, -494, 28, $"{players}   ·   +{rank}日 Grace   ·   {string.Join("  ", tags)}");
            string vjp = d != null ? TrialVariants.Names(d.Id, offer.Variants, true) : "";
            string ven = d != null ? TrialVariants.Names(d.Id, offer.Variants, false) : "";
            var tag = T(r, "Variants", 18, HudKit.Face.Sans, HudKit.Accent, -522, 28, string.IsNullOrEmpty(vjp) ? "" : $"変則  {vjp}  <size=15>{ven}</size>");
            var votes = T(r, "Votes", 20, HudKit.Face.Sans, HudKit.Ink, -552, 28, "");
            var pick = HudKit.Button(r, "Pick", "これにする", "Choose this", () => Pick((sbyte)i), new Vector2(w - 60, 74), true);
            var pr = (RectTransform)pick.transform;
            pr.anchorMin = pr.anchorMax = new Vector2(0.5f, 0); pr.pivot = new Vector2(0.5f, 0); pr.anchoredPosition = new Vector2(0, 14);
            _cardUis.Add(new CardUI { choice = (sbyte)i, rect = r, frame = frame, votes = votes, tag = tag, pick = pick });
        }

        void BuildWaitCard(float cx, float w)
        {
            var r = CardShell("Card_Wait", cx, w, out var frame);
            T(r, "Glyph", 120, HudKit.Face.Serif, new Color(1, 1, 1, 0.16f), -40, 160, "暁", TextAnchor.UpperCenter);
            T(r, "TitleJP", 44, HudKit.Face.Serif, HudKit.Ink, -220, 60, "夜明けを待つ");
            T(r, "TitleEN", 22, HudKit.Face.Sans, HudKit.InkDim, -282, 30, "Wait for dawn");
            T(r, "Blurb", 18, HudKit.Face.Sans, HudKit.Ink, -324, 190, "試練に入らない。夜明けに、立っている全員が猶予を1日失う。\n<size=16>No trial tonight. At dawn everyone standing loses a day of Grace.</size>");
            var votes = T(r, "Votes", 20, HudKit.Face.Sans, HudKit.Ink, -552, 28, "");
            var pick = HudKit.Button(r, "Pick", "これにする", "Choose this", () => Pick(Campaign.WaitForDawn), new Vector2(w - 60, 74));
            var pr = (RectTransform)pick.transform;
            pr.anchorMin = pr.anchorMax = new Vector2(0.5f, 0); pr.pivot = new Vector2(0.5f, 0); pr.anchoredPosition = new Vector2(0, 14);
            _cardUis.Add(new CardUI { choice = Campaign.WaitForDawn, rect = r, frame = frame, votes = votes, pick = pick });
        }

        void Pick(sbyte choice)
        {
            var c = Campaign.Instance;
            if (c == null) return;
            c.Vote(choice);
            LoopAudio.Vote();
        }
    }
}
