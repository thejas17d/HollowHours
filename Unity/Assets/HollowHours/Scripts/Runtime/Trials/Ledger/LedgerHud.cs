using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HollowHours.Game;
using HollowHours.Net;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.Trials.Ledger
{
    /// <summary>
    /// The Ledger's client UI (built in code with HudKit, same look as GameHUD): private papers panel, intro reveal card,
    /// TALK / BOARD buttons, quick-chat composer, board, soroban desk dial, evidence cards, reckoning overlay, settlement sheet.
    /// Reads only LedgerClient (this client's knowledge). One instance per client while the trial is spawned.
    /// </summary>
    public class LedgerHud : MonoBehaviour
    {
        public static LedgerHud Instance { get; private set; }
        public static readonly Color Paper = new Color32(0xEA, 0xE2, 0xCF, 0xFF);
        public static readonly Color PaperInk = new Color32(0x24, 0x1E, 0x18, 0xFF);
        public static readonly Color SealRed = new Color32(0xB8, 0x22, 0x2C, 0xFF);
        public static readonly Color Brass = new Color32(0xD8, 0xB0, 0x62, 0xFF);

        LedgerTrial _t;
        Canvas _canvas;
        RectTransform _root, _modalLayer;

        // papers panel
        RectTransform _papers;
        HText _pTicket, _pWard, _pLine, _pTitle;
        // buttons
        Button _btnTalk, _btnBoard;
        // modal
        RectTransform _modal;
        string _modalKind = "";
        Action _modalTick;
        // reckoning overlay
        RectTransform _reck;
        HText _reckDigits, _reckTarget, _reckResult, _reckLabel;
        int[] _rLines; double _rStart; float _rPer; int _rTarget; int _rSum;
        float _reckHideAt;
        // evidence queue
        readonly Queue<EvidencePayload> _evQueue = new Queue<EvidencePayload>();
        bool _introShown;
        int _seenPrivate;

        public static void Create(LedgerTrial t)
        {
            if (Instance != null) Destroy(Instance.gameObject);
            var go = new GameObject("LedgerHud");
            Instance = go.AddComponent<LedgerHud>();
            Instance._t = t;
            Instance.Build();
        }

        public static void DestroyInstance()
        {
            if (Instance == null) return;
            Instance.CloseModal();
            Destroy(Instance.gameObject);
            Instance = null;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            LedgerClient.EvidenceOpened -= OnEvidence;
            if (_modal != null) RigLink.InputEnabled = true;
        }

        // ================================================================== build
        void Build()
        {
            _canvas = HudKit.MakeCanvas(transform, "LedgerCanvas", 26);
            _root = HudKit.Fill(_canvas.transform, "Safe");
            var safeT = Type.GetType("HollowHours.UI.SafeAreaFitter, Assembly-CSharp");
            if (safeT != null) _root.gameObject.AddComponent(safeT);

            // ---- papers panel (top left, under Grace)
            _papers = HudKit.Rect(_root, "Papers", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(56, -176), new Vector2(640, 196));
            Plate(_papers, new Color(0.03f, 0.03f, 0.035f, 0.62f));
            HudKit.Rule(_papers, "Rule", new Vector2(0, 1), new Vector2(0, 1), new Vector2(42, -6), new Vector2(60, 2), new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.9f));
            _pTitle = Txt(_papers, "Title", 19, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim, new Vector2(14, -12), new Vector2(600, 28));
            _pTicket = Txt(_papers, "Ticket", 25, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink, new Vector2(14, -44), new Vector2(612, 46));
            _pWard = Txt(_papers, "Ward", 25, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink, new Vector2(14, -94), new Vector2(612, 46));
            _pLine = Txt(_papers, "Line", 22, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim, new Vector2(14, -146), new Vector2(612, 40));
            var papersBtn = _papers.gameObject.AddComponent<Button>();
            papersBtn.transition = Selectable.Transition.None;
            papersBtn.onClick.AddListener(() => { if (LedgerClient.HasPrivate) ShowIntroCard(); });
            _papers.GetComponent<Image>().raycastTarget = true;

            // ---- right edge buttons
            _btnTalk = HudKit.Button(_root, "Talk", "話す", "TALK", () => OpenComposer(-1), new Vector2(170, 104));
            Anchor((RectTransform)_btnTalk.transform, new Vector2(1, 0.5f), new Vector2(-110, 150));
            _btnBoard = HudKit.Button(_root, "BoardBtn", "伝言板", "BOARD", () => OpenBoard(false), new Vector2(170, 104));
            Anchor((RectTransform)_btnBoard.transform, new Vector2(1, 0.5f), new Vector2(-110, 30));

            // ---- reckoning overlay (top centre)
            _reck = HudKit.Rect(_root, "Reckoning", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -150), new Vector2(760, 250));
            Plate(_reck, new Color(0.02f, 0.02f, 0.02f, 0.78f));
            _reckLabel = Txt(_reck, "Label", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, -14), new Vector2(740, 30), true);
            _reckDigits = Txt(_reck, "Digits", 96, TextAnchor.UpperCenter, HudKit.Face.Serif, Brass, new Vector2(0, -44), new Vector2(740, 110), true);
            _reckTarget = Txt(_reck, "Target", 24, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, -158), new Vector2(740, 32), true);
            _reckResult = Txt(_reck, "Result", 30, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink, new Vector2(0, -196), new Vector2(740, 44), true);
            _reck.gameObject.SetActive(false);

            _modalLayer = HudKit.Fill(_root, "Modal");
            LedgerClient.EvidenceOpened += OnEvidence;
        }

        // ================================================================== small helpers
        static Image Plate(RectTransform r, Color c, bool raycast = false)
        {
            var img = r.GetComponent<Image>() ?? r.gameObject.AddComponent<Image>();
            img.sprite = HudKit.RoundedSprite; img.type = Image.Type.Sliced; img.color = c; img.raycastTarget = raycast;
            return img;
        }

        static void Anchor(RectTransform r, Vector2 a, Vector2 pos) { r.anchorMin = r.anchorMax = a; r.anchoredPosition = pos; }

        static HText Txt(RectTransform parent, string name, float size, TextAnchor align, HudKit.Face face, Color col, Vector2 pos, Vector2 sz, bool centred = false)
        {
            var t = HudKit.Text(parent, name, size, align, face, col);
            var piv = centred ? new Vector2(0.5f, 1) : new Vector2(0, 1);
            t.rect.anchorMin = t.rect.anchorMax = centred ? new Vector2(0.5f, 1) : new Vector2(0, 1);
            t.rect.pivot = piv; t.rect.anchoredPosition = pos; t.rect.sizeDelta = sz;
            return t;
        }

        static string N(int v) => LedgerClient.Money(v);
        static string NE(int v) => LedgerClient.MoneyEN(v);

        // ================================================================== per frame
        void Update()
        {
            if (_t == null || !_t.IsSpawned) return;
            var hud = GameHUD.Instance;
            bool result = hud != null && hud.ResultVisible;
            bool show = !result && (hud == null || hud.GameplayVisible);
            _canvas.enabled = show;
            if (result && _modal != null) CloseModal();

            if (LedgerClient.PrivateVersion != _seenPrivate)
            {
                bool first = _seenPrivate == 0;
                _seenPrivate = LedgerClient.PrivateVersion;
                if (first && !_introShown) { _introShown = true; ShowIntroCard(); }
                else if (!first) GameHUD.Instance?.Toast("書付が更新された（利息）", "Your papers were updated (interest).");
            }
            RefreshPapers();

            bool acting = _t.PhaseP == LedgerTrial.P.Inquiry || _t.PhaseP == LedgerTrial.P.Closing;
            _btnTalk.gameObject.SetActive(LedgerClient.MyIndex >= 0 && acting && !(PlayerVitals.Local != null && !PlayerVitals.Local.IsAliveOrDowned));
            _btnBoard.gameObject.SetActive(LedgerClient.Roster.Count > 0);

            if (_modal == null && _evQueue.Count > 0) ShowEvidence(_evQueue.Dequeue());
            _modalTick?.Invoke();
            TickReckoning();
        }

        void RefreshPapers()
        {
            bool has = LedgerClient.HasPrivate;
            bool onlooker = LedgerClient.Roster.Count > 0 && LedgerClient.MyIndex < 0;
            _papers.gameObject.SetActive(has || onlooker);
            if (onlooker && !has)
            {
                _pTitle.text = "傍観者　ONLOOKER";
                _pTicket.text = "台帳にあなたの名前はない";
                _pWard.text = "<size=20>Your name is not in the ledger. Watch, and listen.</size>";
                _pLine.text = "";
                return;
            }
            if (!has) return;
            _pTitle.text = "あなたの書付　YOUR PAPERS  <size=16>(tap)</size>";
            int a = LedgerClient.ReadA, b = LedgerClient.ReadB;
            _pTicket.text = $"質札  <b>{a}</b> か <b>{b}</b> 万円 <color=#C8283A>？</color>   <size=19><color=#E8E6E1A6>ticket smudged: {NE(a)} or {NE(b)}</color></size>";
            _pWard.text = $"保証人控  {LedgerClient.NameOf(LedgerClient.Ward)}  <b>{N(LedgerClient.WardDebt)}</b>   <size=19><color=#E8E6E1A6>their ticket: {LedgerClient.WardA} / {LedgerClient.WardB}</color></size>";
            string line = LedgerClient.MyEntry >= 0 ? $"記帳 {N(LedgerClient.MyEntry)}  ✓" : "未記帳 — 台帳の机へ";
            string bell = LedgerClient.MyBell ? "　鈴 ✓" : "";
            _pLine.text = $"{line}{bell}   <size=18>{(LedgerClient.MyEntry >= 0 ? $"you wrote {NE(LedgerClient.MyEntry)}" : "not written — go to the ledger desk")}{(LedgerClient.MyBell ? " · bell rung" : "")}</size>";
        }

        // ================================================================== modal plumbing
        RectTransform OpenModal(string kind, Vector2 size, Color? plate = null, bool dimBack = true)
        {
            CloseModal();
            _modalKind = kind;
            var back = HudKit.Fill(_modalLayer, "Backdrop");
            var bi = back.gameObject.AddComponent<Image>();
            bi.color = new Color(0, 0, 0, dimBack ? 0.55f : 0.01f); bi.raycastTarget = true;
            var panel = HudKit.Rect(back, kind, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, size);
            Plate(panel, plate ?? new Color(0.045f, 0.042f, 0.04f, 0.96f), true);
            _modal = back;
            RigLink.InputEnabled = false;
            return panel;
        }

        public void CloseModal()
        {
            if (_modal != null) Destroy(_modal.gameObject);
            bool had = _modal != null;
            _modal = null; _modalKind = ""; _modalTick = null;
            if (had) RigLink.InputEnabled = true;
        }

        public bool ModalOpen => _modal != null;
        public string ModalKind => _modalKind;

        Button Btn(RectTransform p, string jp, string en, Action a, Vector2 pos, Vector2 size, bool accent = false)
        {
            var b = HudKit.Button(p, en, jp, en, a, size, accent);
            ((RectTransform)b.transform).anchoredPosition = pos;
            return b;
        }

        // ================================================================== intro / papers card
        void ShowIntroCard()
        {
            var p = OpenModal("Papers", new Vector2(1500, 640), new Color(0.05f, 0.045f, 0.04f, 0.97f));
            // two paper slips side by side
            var ticket = HudKit.Rect(p, "Ticket", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-370, 40), new Vector2(640, 440));
            Plate(ticket, Paper);
            Txt(ticket, "H", 30, TextAnchor.UpperCenter, HudKit.Face.Serif, PaperInk, new Vector2(0, -22), new Vector2(600, 44), true).text = "質札　あなたの借り";
            Txt(ticket, "HE", 20, TextAnchor.UpperCenter, HudKit.Face.Sans, new Color(PaperInk.r, PaperInk.g, PaperInk.b, 0.7f), new Vector2(0, -66), new Vector2(600, 30), true).text = "PAWN TICKET — what you owe";
            int a = LedgerClient.ReadA, b = LedgerClient.ReadB;
            // the smudge: both readings drawn over each other, slightly offset
            var s1 = Txt(ticket, "A", 150, TextAnchor.MiddleCenter, HudKit.Face.Serif, new Color(PaperInk.r, PaperInk.g, PaperInk.b, 0.55f), new Vector2(-6, -120), new Vector2(600, 170), true); s1.text = a.ToString();
            var s2 = Txt(ticket, "B", 150, TextAnchor.MiddleCenter, HudKit.Face.Serif, new Color(PaperInk.r, PaperInk.g, PaperInk.b, 0.5f), new Vector2(8, -126), new Vector2(600, 170), true); s2.text = b.ToString();
            Txt(ticket, "Q", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, PaperInk, new Vector2(0, -300), new Vector2(600, 40), true).text = $"雨でにじんで読めない — {a}万円か、{b}万円か。";
            Txt(ticket, "QE", 20, TextAnchor.UpperCenter, HudKit.Face.Sans, new Color(PaperInk.r, PaperInk.g, PaperInk.b, 0.72f), new Vector2(0, -342), new Vector2(600, 60), true).text = $"The rain has smudged it: {NE(a)} or {NE(b)}. Someone else holds the clean copy.";

            var copy = HudKit.Rect(p, "Copy", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(370, 40), new Vector2(640, 440));
            Plate(copy, new Color(0.86f, 0.84f, 0.78f));
            string w = LedgerClient.NameOf(LedgerClient.Ward);
            Txt(copy, "H", 30, TextAnchor.UpperCenter, HudKit.Face.Serif, PaperInk, new Vector2(0, -22), new Vector2(600, 44), true).text = "保証人控　あなたが保証する人";
            Txt(copy, "HE", 20, TextAnchor.UpperCenter, HudKit.Face.Sans, new Color(PaperInk.r, PaperInk.g, PaperInk.b, 0.7f), new Vector2(0, -66), new Vector2(600, 30), true).text = "GUARANTOR'S COPY — clean, exact";
            Txt(copy, "Name", 44, TextAnchor.UpperCenter, HudKit.Face.Serif, PaperInk, new Vector2(0, -116), new Vector2(600, 60), true).text = $"{w} 様";
            Txt(copy, "Debt", 96, TextAnchor.UpperCenter, HudKit.Face.Serif, SealRed, new Vector2(0, -176), new Vector2(600, 110), true).text = $"{LedgerClient.WardDebt}<size=44>万円</size>";
            Txt(copy, "Note", 20, TextAnchor.UpperCenter, HudKit.Face.Sans, new Color(PaperInk.r, PaperInk.g, PaperInk.b, 0.75f), new Vector2(0, -302), new Vector2(600, 110), true).text =
                $"{w}さんの札は「{LedgerClient.WardA}か{LedgerClient.WardB}」とにじんでいる。本当の額を知るのはあなただけ。\n<size=18>{w}'s own ticket reads {LedgerClient.WardA} or {LedgerClient.WardB}. Only you know which. Tell them — or don't.</size>";
            string tot = LedgerClient.Total >= 0 ? $"締め高（全員の借りの合計）　{N(LedgerClient.Total)}　·　Tonight's total: {NE(LedgerClient.Total)}" : "締め高は伏せられている（裏帳）　·　The total is hidden tonight (closed ledger).";
            Txt(p, "Total", 24, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink, new Vector2(0, -548), new Vector2(1400, 36), true).text = tot;
            Btn(p, "わかった", "Understood", CloseModal, new Vector2(0, -270), new Vector2(300, 84), true);
        }

        // ================================================================== desk: the soroban dial
        public void OpenDesk()
        {
            if (LedgerClient.MyIndex < 0) return;
            var p = OpenModal("Desk", new Vector2(1240, 820), new Color(0.07f, 0.05f, 0.035f, 0.97f));
            Txt(p, "H", 36, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink, new Vector2(0, -26), new Vector2(1200, 50), true).text = "台帳　記帳";
            Txt(p, "HE", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, -78), new Vector2(1200, 32), true).text =
                $"Write your own debt. Your ticket reads {NE(LedgerClient.ReadA)} or {NE(LedgerClient.ReadB)}.  ·  あなたの札：{LedgerClient.ReadA}か{LedgerClient.ReadB}";
            int start = LedgerClient.MyEntry >= 0 ? LedgerClient.MyEntry : 0;
            int tens = Mathf.Clamp(start / 10, 0, 2), ones = start % 10;
            var frame = HudKit.Rect(p, "Soroban", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-250, -10), new Vector2(520, 500));
            Plate(frame, new Color(0.22f, 0.12f, 0.06f, 1f));
            var inner = HudKit.Rect(frame, "Inner", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(470, 450));
            Plate(inner, new Color(0.1f, 0.06f, 0.035f, 1f));
            var value = Txt(p, "Value", 150, TextAnchor.MiddleCenter, HudKit.Face.Serif, Brass, new Vector2(290, -190), new Vector2(520, 180), true);
            var valueEN = Txt(p, "ValueEN", 26, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(290, -380), new Vector2(520, 40), true);
            var now = Txt(p, "Now", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(290, -432), new Vector2(520, 60), true);
            var rodT = new SorobanRod(inner, new Vector2(-110, 0), 2, v => { tens = v; });
            var rodO = new SorobanRod(inner, new Vector2(110, 0), 9, v => { ones = v; });
            rodT.Set(tens); rodO.Set(ones);
            Txt(inner, "LT", 20, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(-110, -404), new Vector2(160, 30), true).text = "十万 ×10";
            Txt(inner, "LO", 20, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(110, -404), new Vector2(160, 30), true).text = "万 ×1";
            Btn(p, "−", "", () => { int v = Mathf.Max(0, tens * 10 + ones - 1); tens = v / 10; ones = v % 10; rodT.Set(tens); rodO.Set(ones); }, new Vector2(140, -40), new Vector2(110, 90));
            Btn(p, "＋", "", () => { int v = Mathf.Min(LedgerRules.MaxEntry, tens * 10 + ones + 1); tens = v / 10; ones = v % 10; rodT.Set(tens); rodO.Set(ones); }, new Vector2(440, -40), new Vector2(110, 90));
            Btn(p, "記入する", "Write it", () => { _t.LocalWrite(tens * 10 + ones); CloseModal(); }, new Vector2(170, -320), new Vector2(300, 96), true);
            Btn(p, "閉じる", "Close", CloseModal, new Vector2(470, -320), new Vector2(220, 96));
            _modalTick = () =>
            {
                int v = tens * 10 + ones;
                value.text = $"{v}<size=60>万円</size>";
                valueEN.text = NE(v);
                now.text = LedgerClient.MyEntry >= 0 ? $"現在の記帳 {N(LedgerClient.MyEntry)}\n<size=18>currently written: {NE(LedgerClient.MyEntry)}</size>" : "まだ記帳していない\n<size=18>nothing written yet</size>";
                if (_t.PhaseP != LedgerTrial.P.Inquiry && _t.PhaseP != LedgerTrial.P.Closing) CloseModal();
            };
        }

        /// <summary>One soroban rod: a heaven bead (5) above the beam, four earth beads (1 each) below.</summary>
        sealed class SorobanRod
        {
            readonly RectTransform[] _earth = new RectTransform[4];
            readonly RectTransform _heaven;
            readonly int _max;
            readonly Action<int> _changed;
            int _five, _n;
            const float Beam = 96f, BeadH = 50f, Gap = 46f;

            public SorobanRod(RectTransform parent, Vector2 pos, int max, Action<int> changed)
            {
                _max = max; _changed = changed;
                var rod = HudKit.Rect(parent, "Rod", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, new Vector2(10, 420));
                rod.gameObject.AddComponent<Image>().color = new Color(0.55f, 0.48f, 0.38f);
                var beam = HudKit.Rect(parent, "Beam", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos + new Vector2(0, Beam), new Vector2(200, 14));
                beam.gameObject.AddComponent<Image>().color = new Color(0.35f, 0.2f, 0.1f);
                _heaven = Bead(parent, pos, () => { if (_max >= 5) { _five = 1 - _five; Changed(); } });
                for (int i = 0; i < 4; i++) { int k = i; _earth[i] = Bead(parent, pos, () => { _n = k < _n ? k : k + 1; Changed(); }); }
            }

            RectTransform Bead(RectTransform parent, Vector2 pos, Action tap)
            {
                var r = HudKit.Rect(parent, "Bead", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, new Vector2(150, BeadH));
                var img = r.gameObject.AddComponent<Image>();
                img.sprite = BeadSprite; img.color = Color.white; img.raycastTarget = true;
                var b = r.gameObject.AddComponent<Button>();
                b.onClick.AddListener(() => tap());
                r.anchoredPosition = pos;
                r.gameObject.name = "Bead";
                r.SetAsLastSibling();
                r.GetComponent<Image>().color = Color.white;
                r.localScale = Vector3.one;
                r.transform.SetParent(parent, false);
                r.anchoredPosition = pos;
                _posOf[r] = pos;
                return r;
            }

            readonly Dictionary<RectTransform, Vector2> _posOf = new Dictionary<RectTransform, Vector2>();

            void Changed()
            {
                int v = Mathf.Min(_max, _five * 5 + _n);
                if (_five * 5 + _n > _max) { _five = v >= 5 ? 1 : 0; _n = v - _five * 5; }
                Layout();
                _changed(v);
            }

            public void Set(int v)
            {
                v = Mathf.Clamp(v, 0, _max);
                _five = v >= 5 ? 1 : 0; _n = v - _five * 5;
                Layout();
            }

            void Layout()
            {
                var basePos = _posOf[_heaven];
                _heaven.anchoredPosition = basePos + new Vector2(0, _five == 1 ? Beam + 7 + BeadH / 2 + 2 : Beam + 7 + BeadH / 2 + 46);
                for (int i = 0; i < 4; i++)
                {
                    float activeY = Beam - 7 - BeadH / 2 - 2 - i * Gap;
                    _earth[i].anchoredPosition = basePos + new Vector2(0, i < _n ? activeY : activeY - 44);
                }
                _heaven.gameObject.SetActive(_max >= 5);
            }
        }

        static Sprite _bead;
        static Sprite BeadSprite
        {
            get
            {
                if (_bead != null) return _bead;
                const int w = 96, h = 40;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        float u = (x + 0.5f) / w * 2f - 1f, v = (y + 0.5f) / h * 2f - 1f;
                        float d = Mathf.Abs(u) * 0.92f + Mathf.Abs(v); // rhombus-ish double cone seen from the side
                        float a = Mathf.Clamp01((1f - d) * 18f);
                        float shade = 0.55f + 0.45f * (1f - Mathf.Abs(v)) + (v > 0 ? 0.08f : -0.12f);
                        var c = new Color(0.36f * shade + 0.05f, 0.17f * shade, 0.07f * shade, a);
                        if (Mathf.Abs(v) < 0.08f) c *= 0.75f; // the edge ridge
                        c.a = a;
                        tex.SetPixel(x, y, c);
                    }
                tex.Apply(false, true);
                _bead = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f));
                return _bead;
            }
        }

        // ================================================================== evidence cards
        void OnEvidence(EvidencePayload e)
        {
            if (_modal == null) ShowEvidence(e); else _evQueue.Enqueue(e);
        }

        void ShowEvidence(EvidencePayload e)
        {
            var p = OpenModal("Evidence", new Vector2(1120, 700), new Color(0.05f, 0.045f, 0.04f, 0.97f));
            var paper = HudKit.Rect(p, "Paper", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 60), new Vector2(980, 470));
            Plate(paper, Paper);
            var (pj, pe) = LedgerSlots.Place(e.Slot);
            Txt(paper, "Where", 18, TextAnchor.UpperLeft, HudKit.Face.Sans, new Color(PaperInk.r, PaperInk.g, PaperInk.b, 0.6f), new Vector2(28, -16), new Vector2(900, 28)).text = $"{pj} · {pe}";
            Txt(paper, "T", 36, TextAnchor.UpperLeft, HudKit.Face.Serif, PaperInk, new Vector2(28, -50), new Vector2(900, 50)).text = $"{e.TitleJP}　<size=22>{e.TitleEN}</size>";
            Txt(paper, "JP", 40, TextAnchor.UpperLeft, HudKit.Face.Serif, PaperInk, new Vector2(28, -130), new Vector2(760, 170)).text = e.JP.ToString();
            Txt(paper, "EN", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, new Color(PaperInk.r, PaperInk.g, PaperInk.b, 0.8f), new Vector2(28, -320), new Vector2(760, 120)).text = e.EN.ToString();
            Seal(paper, new Vector2(-96, 96), e.Seal);
            bool pinned = LedgerClient.Pinned.ContainsKey(e.Id);
            if (LedgerClient.Authentic.TryGetValue(e.Id, out var gen))
                Txt(paper, "Auth", 26, TextAnchor.UpperRight, HudKit.Face.Sans, gen ? new Color(0.1f, 0.4f, 0.15f) : SealRed, new Vector2(950, -16), new Vector2(400, 34)).rect.pivot = new Vector2(1, 1);
            var pinBtn = Btn(p, pinned ? "掲示済み" : "伝言板に掲示", pinned ? "Pinned" : "Pin to the board", () => { _t.LocalPin(e.Id); CloseModal(); }, new Vector2(-170, -280), new Vector2(380, 90), !pinned);
            pinBtn.interactable = !pinned && LedgerClient.MyIndex >= 0;
            Btn(p, "閉じる", "Close", CloseModal, new Vector2(200, -280), new Vector2(260, 90));
        }

        /// <summary>The house seal 宵. Style 1 = faint (genuine), 2 = broken rim + off-red (the forger's tell).</summary>
        static void Seal(RectTransform parent, Vector2 pos, byte style)
        {
            var r = HudKit.Rect(parent, "Seal", new Vector2(1, 0), new Vector2(1, 0), new Vector2(0.5f, 0.5f), pos, new Vector2(120, 120));
            var ring = r.gameObject.AddComponent<Image>();
            ring.sprite = RingSprite(style == 2);
            var red = style == 2 ? new Color32(0xD0, 0x42, 0x2A, 0xFF) : (Color32)SealRed;
            ring.color = new Color(red.r / 255f, red.g / 255f, red.b / 255f, style == 1 ? 0.55f : 0.9f);
            var t = HudKit.Text(r, "Glyph", 66, TextAnchor.MiddleCenter, HudKit.Face.Serif, ring.color);
            HudKit.Stretch(t.rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            t.text = "宵";
            r.localRotation = Quaternion.Euler(0, 0, style == 2 ? 9f : -6f);
        }

        static Sprite _ring, _ringBroken;
        static Sprite RingSprite(bool broken)
        {
            if (!broken && _ring != null) return _ring;
            if (broken && _ringBroken != null) return _ringBroken;
            const int n = 128;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = x + 0.5f - n / 2f, v = y + 0.5f - n / 2f;
                    float d = Mathf.Sqrt(u * u + v * v);
                    float a = Mathf.Clamp01(1f - Mathf.Abs(d - 56f) / 5f);
                    if (broken)
                    {
                        float ang = Mathf.Atan2(v, u) * Mathf.Rad2Deg;
                        if (ang > 20f && ang < 52f) a = 0f; // the gap in the rim
                    }
                    float grain = Mathf.PerlinNoise(x * 0.21f, y * 0.21f);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a * (0.65f + 0.35f * grain)));
                }
            tex.Apply(false, true);
            var s = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
            if (broken) _ringBroken = s; else _ring = s;
            return s;
        }

        // ================================================================== composer (quick-chat)
        struct Phrase { public ChatKind K; public string JP, EN; public int Targets; public int Numbers; public bool NpcOnly; }

        static readonly Phrase[] Phrases =
        {
            new Phrase { K = ChatKind.DebtClaim, JP = "借りを伝える", EN = "Tell someone their debt", Targets = 1, Numbers = 1 },
            new Phrase { K = ChatKind.Readings, JP = "自分の札を言う", EN = "Say what my ticket reads", Numbers = 2 },
            new Phrase { K = ChatKind.HoldCopy, JP = "控えを持っている", EN = "I hold someone's copy", Targets = 1 },
            new Phrase { K = ChatKind.WhoHasMine, JP = "私の控えは誰が？", EN = "Who holds my copy?" },
            new Phrase { K = ChatKind.AskWard, JP = "誰の控えを持っている？", EN = "Whose copy do you hold?", Targets = 1, NpcOnly = true },
            new Phrase { K = ChatKind.AskTicket, JP = "札には何と？", EN = "What does your ticket say?", Targets = 1, NpcOnly = true },
            new Phrase { K = ChatKind.TotalGuess, JP = "締め高の見立て", EN = "My guess at the total", Numbers = 1 },
            new Phrase { K = ChatKind.Trust, JP = "信じる", EN = "I trust…", Targets = 1 },
            new Phrase { K = ChatKind.Accuse, JP = "嘘だ！", EN = "…is lying!", Targets = 1 },
            new Phrase { K = ChatKind.CheckEvidence, JP = "証拠を確かめよう", EN = "Let's check the evidence" },
            new Phrase { K = ChatKind.Wait, JP = "待って", EN = "Wait — don't close yet" },
            new Phrase { K = ChatKind.Close, JP = "締めよう", EN = "Let's close the books" },
            new Phrase { K = ChatKind.Yes, JP = "はい", EN = "Yes" },
            new Phrase { K = ChatKind.No, JP = "いいえ", EN = "No" },
        };

        public void OpenComposer(int presetTarget)
        {
            if (LedgerClient.MyIndex < 0) return;
            var p = OpenModal("Talk", new Vector2(1500, 860));
            bool npc = presetTarget >= 0 && presetTarget < LedgerClient.Roster.Count && LedgerClient.Roster[presetTarget].Npc;
            Txt(p, "H", 34, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink, new Vector2(0, -24), new Vector2(1400, 48), true).text =
                presetTarget >= 0 ? $"{LedgerClient.NameOf(presetTarget)}に話す" : "話す";
            Txt(p, "HE", 21, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, -72), new Vector2(1400, 30), true).text =
                presetTarget >= 0 ? $"Talk to {LedgerClient.NameOf(presetTarget)} — everyone in the room hears it." : "Say something — everyone in the room hears it.";
            var list = Phrases.Where(ph => (!ph.NpcOnly || npc) && (ph.K != ChatKind.TotalGuess || _t.Variant.Closed)).ToList();
            for (int i = 0; i < list.Count; i++)
            {
                var ph = list[i];
                int col = i % 3, row = i / 3;
                Btn(p, ph.JP, ph.EN, () => ComposeStep(ph, presetTarget), new Vector2(-470 + col * 470, 230 - row * 112), new Vector2(450, 98), ph.K == ChatKind.DebtClaim);
            }
            Btn(p, "閉じる", "Close", CloseModal, new Vector2(0, -380), new Vector2(260, 80));
        }

        void ComposeStep(Phrase ph, int target)
        {
            if (ph.Targets > 0 && (target < 0 || target == LedgerClient.MyIndex)) { PickTarget(ph); return; }
            if (ph.Numbers > 0) { PickNumbers(ph, target); return; }
            _t.LocalChat(ph.K, target, 0, 0);
            CloseModal();
        }

        void PickTarget(Phrase ph)
        {
            var p = OpenModal("Target", new Vector2(1300, 640));
            Txt(p, "H", 30, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink, new Vector2(0, -24), new Vector2(1200, 44), true).text = $"{ph.JP}　—　誰に？";
            Txt(p, "HE", 21, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, -68), new Vector2(1200, 30), true).text = $"{ph.EN} — about whom?";
            int k = 0;
            for (int i = 0; i < LedgerClient.Roster.Count; i++)
            {
                if (i == LedgerClient.MyIndex) continue;
                if (ph.NpcOnly && !LedgerClient.Roster[i].Npc) continue;
                int idx = i;
                string tag = i == LedgerClient.Ward ? "保証している" : LedgerClient.Roster[i].Npc ? "NPC" : "";
                string tagEN = i == LedgerClient.Ward ? "your ward" : "";
                Btn(p, $"{LedgerClient.NameOf(i)} {tag}", tagEN, () => ComposeStep(ph, idx), new Vector2(-400 + (k % 3) * 400, 120 - (k / 3) * 120), new Vector2(380, 100), i == LedgerClient.Ward);
                k++;
            }
            Btn(p, "戻る", "Back", () => OpenComposer(-1), new Vector2(0, -250), new Vector2(240, 80));
        }

        void PickNumbers(Phrase ph, int target)
        {
            var p = OpenModal("Number", new Vector2(1400, 720));
            int count = ph.Numbers;
            var vals = new int[2];
            if (ph.K == ChatKind.Readings) { vals[0] = LedgerClient.ReadA; vals[1] = LedgerClient.ReadB; }
            else if (ph.K == ChatKind.DebtClaim && target == LedgerClient.Ward) vals[0] = LedgerClient.WardDebt;
            else if (ph.K == ChatKind.TotalGuess) vals[0] = Mathf.Max(1, LedgerClient.ClaimSum(out _) ?? 0);
            else vals[0] = 1;
            int which = 0;
            string head = ph.K == ChatKind.DebtClaim ? $"{LedgerClient.NameOf(target)}さんの借りは…" : ph.K == ChatKind.Readings ? "私の札は…" : "締め高は…";
            Txt(p, "H", 30, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink, new Vector2(0, -24), new Vector2(1300, 44), true).text = head;
            var display = Txt(p, "Val", 76, TextAnchor.UpperCenter, HudKit.Face.Serif, Brass, new Vector2(0, -78), new Vector2(1300, 96), true);
            var displayEN = Txt(p, "ValEN", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, -176), new Vector2(1300, 32), true);
            if (ph.K == ChatKind.DebtClaim && target == LedgerClient.Ward)
                Txt(p, "Hint", 20, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, -210), new Vector2(1300, 30), true).text =
                    $"保証人控の額：{N(LedgerClient.WardDebt)}　·　your copy says {NE(LedgerClient.WardDebt)} (you may say otherwise)";
            for (int d = 1; d <= 9; d++)
            {
                int dd = d;
                Btn(p, d.ToString(), "", () => { vals[which] = (vals[which] / 10) * 10 + dd; }, new Vector2(-560 + (d - 1) * 140, -40), new Vector2(124, 104));
            }
            Btn(p, "0", "", () => { vals[which] = (vals[which] / 10) * 10; }, new Vector2(-420, -160), new Vector2(124, 90));
            Btn(p, "+10", "", () => { vals[which] = vals[which] >= 20 ? vals[which] % 10 : vals[which] + 10; }, new Vector2(-280, -160), new Vector2(124, 90));
            if (count == 2) Btn(p, "もう一方", "Other reading", () => { which = 1 - which; }, new Vector2(-40, -160), new Vector2(300, 90));
            Btn(p, "言う", "Say it", () =>
            {
                _t.LocalChat(ph.K, target, Mathf.Clamp(vals[0], 0, LedgerRules.MaxEntry), Mathf.Clamp(vals[1], 0, LedgerRules.MaxEntry));
                CloseModal();
            }, new Vector2(300, -160), new Vector2(260, 90), true);
            Btn(p, "戻る", "Back", () => OpenComposer(target), new Vector2(0, -280), new Vector2(240, 78));
            _modalTick = () =>
            {
                if (count == 2)
                {
                    display.text = $"{(which == 0 ? "<u>" : "")}{vals[0]}{(which == 0 ? "</u>" : "")}万 か {(which == 1 ? "<u>" : "")}{vals[1]}{(which == 1 ? "</u>" : "")}万";
                    displayEN.text = $"{NE(vals[0])} or {NE(vals[1])}";
                }
                else { display.text = $"{vals[0]}万円"; displayEN.text = NE(vals[0]); }
            };
        }

        // ================================================================== board
        public void OpenBoard(bool loupe)
        {
            var p = OpenModal("Board", new Vector2(2000, 900), new Color(0.06f, 0.075f, 0.065f, 0.97f));
            Txt(p, "H", 34, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink, new Vector2(40, -22), new Vector2(900, 48)).text =
                loupe ? "虫眼鏡　<size=22>LOUPE — authenticate one pinned paper this round</size>" : "伝言板　<size=22>THE BOARD</size>";
            var left = HudKit.Rect(p, "Left", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(40, -84), new Vector2(1000, 720));
            var right = HudKit.Rect(p, "Right", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(1080, -84), new Vector2(880, 720));
            var people = Txt(left, "People", 22, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink, Vector2.zero, new Vector2(1000, 520));
            var sum = Txt(left, "Sum", 22, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, -560), new Vector2(1000, 120));
            var log = Txt(right, "Log", 19, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink, Vector2.zero, new Vector2(880, 420));
            var pins = HudKit.Rect(right, "Pins", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -440), new Vector2(880, 280));
            Btn(p, "閉じる", "Close", CloseModal, new Vector2(860, -390), new Vector2(220, 80));
            int pinsBuilt = -1;
            _modalTick = () =>
            {
                people.text = PeopleText();
                sum.text = SumText();
                log.text = LogText(9);
                if (pinsBuilt != LedgerClient.Pinned.Count + LedgerClient.Authentic.Count * 100)
                {
                    pinsBuilt = LedgerClient.Pinned.Count + LedgerClient.Authentic.Count * 100;
                    foreach (Transform c in pins) Destroy(c.gameObject);
                    int k = 0;
                    foreach (var kv in LedgerClient.Pinned.OrderBy(x => x.Key))
                    {
                        var e = kv.Value;
                        string auth = LedgerClient.Authentic.TryGetValue(e.Id, out var g) ? (g ? " ✓本物" : " ✗偽物") : "";
                        var b = Btn(pins, $"{e.TitleJP}{auth}", Short(e.EN.ToString(), 46), () => { if (loupe) { _t.LocalAuthenticate(e.Id); CloseModal(); } else ShowEvidence(e); },
                                    new Vector2(-220 + (k % 2) * 440, 100 - (k / 2) * 74), new Vector2(430, 68), loupe && !_t.LoupeUsedThisRound);
                        b.interactable = !loupe || !_t.LoupeUsedThisRound;
                        k++;
                        if (k >= 8) break;
                    }
                    if (k == 0) Txt(pins, "None", 20, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim, new Vector2(0, 0), new Vector2(880, 60)).text = "掲示された証拠はまだない　·　No evidence pinned yet.";
                }
            };
        }

        static string Short(string s, int n) => s.Length <= n ? s : s.Substring(0, n - 1) + "…";

        string PeopleText()
        {
            var sb = new StringBuilder();
            sb.Append("<color=#E8E6E1A6>名前 NAME　·　記帳 / 鈴　·　この人について言われた額 CLAIMS ABOUT THEM　·　札 THEIR TICKET</color>\n");
            for (int i = 0; i < LedgerClient.Roster.Count; i++)
            {
                var r = LedgerClient.Roster[i];
                bool outP = _t.IsOut(i);
                string state = outP ? "<color=#C8283A>消</color>" : $"{(_t.IsWritten(i) ? "✓" : "・")} {((_t.BellMask & (1u << i)) != 0 ? "鈴" : "　")}";
                var claims = LedgerClient.ClaimsAbout(i);
                bool conflict = claims.Select(c => c.value).Distinct().Count() > 1;
                string cl = claims.Count == 0 ? "—" : string.Join("  ", claims.Select(c => $"{c.value} <size=16>({LedgerClient.NameOf(c.speaker)})</size>"));
                if (conflict) cl = $"<color=#C8283A>{cl}</color>";
                string rd = LedgerClient.ReadingsBy.TryGetValue(i, out var rr) ? $"{rr.a}/{rr.b}" : "—";
                string me = i == LedgerClient.MyIndex ? " <color=#D8B062>(you)</color>" : "";
                string npc = r.Npc ? " <size=16><color=#E8E6E1A6>NPC</color></size>" : "";
                sb.Append($"<b>{r.Name}</b>{npc}{me}　{state}　·　{cl}　·　札 {rd}\n");
            }
            return sb.ToString();
        }

        string SumText()
        {
            int? s = LedgerClient.ClaimSum(out int covered);
            int total = _t.ShownTotal;
            string tot = total >= 0 ? $"{total}" : "？？";
            if (s.HasValue)
            {
                bool ok = total < 0 || s.Value == total;
                string col = ok ? "#E8E6E1" : "#C8283A";
                return $"<color={col}>言われた額の合計 Σ {s.Value}万円　／　締め高 {tot}万円</color>\n<size=18>Sum of the claims {NE(s.Value)} against the total {(total >= 0 ? NE(total) : "(hidden)")}" +
                       (ok ? "" : $" — <color=#C8283A>off by {s.Value - total:+#;-#}</color>: someone's number is wrong.") + "</size>";
            }
            return $"言われた額の合計：まだ揃っていない（{covered}/{LedgerClient.Roster.Count}）　締め高 {tot}万円\n<size=18>Claims cover {covered} of {LedgerClient.Roster.Count} people (conflicts don't count).</size>";
        }

        static string LogText(int n)
        {
            var sb = new StringBuilder();
            foreach (var l in LedgerClient.Board.Skip(Math.Max(0, LedgerClient.Board.Count - n)))
            {
                string who = l.Kind == BoardKind.Clerk ? "番頭" : l.Kind == BoardKind.Pin ? $"掲示 · {LedgerClient.NameOf(l.Speaker)}" : l.Kind == BoardKind.Auth ? "鑑定" : LedgerClient.NameOf(l.Speaker);
                sb.Append($"<color=#D8B062>{who}</color>  {l.JP}\n<size=16><color=#E8E6E1A6>{l.EN}</color></size>\n");
            }
            return sb.ToString();
        }

        // ================================================================== reckoning overlay
        public void ShowReckoning(int[] lines, int target, int sum, double startAt, float perLine)
        {
            CloseModal();
            _rLines = lines; _rStart = startAt; _rPer = perLine; _rTarget = target; _rSum = sum;
            _reck.gameObject.SetActive(true);
            _reckLabel.text = "締め　THE RECKONING";
            _reckTarget.text = target >= 0 ? $"締め高 {target}万円　·　total {NE(target)}" : "締め高 ？？　·　total hidden";
            _reckResult.text = "";
            _reckHideAt = float.MaxValue;
        }

        void TickReckoning()
        {
            if (!_reck.gameObject.activeSelf || _rLines == null) return;
            double now = _t.ServerNow;
            int shown = 0, k = 0;
            for (; k < _rLines.Length; k++) { if (now < _rStart + k * _rPer) break; shown += _rLines[k]; }
            string add = k > 0 && k <= _rLines.Length && now < _rStart + (k - 1) * _rPer + _rPer * 0.8 ? $"  <size=40>+{_rLines[k - 1]}</size>" : "";
            _reckDigits.text = $"{shown:000}{add}";
            if (Time.time > _reckHideAt) { _reck.gameObject.SetActive(false); _rLines = null; }
        }

        public void ShowCollection(int[] collected, int dir)
        {
            _reck.gameObject.SetActive(true);
            _reckDigits.text = $"{_rSum:000}";
            string names = string.Join("、", collected.Select(LedgerClient.NameOf));
            string namesEN = string.Join(", ", collected.Select(LedgerClient.NameOf));
            _reckResult.text = $"<color=#C8283A>不一致 — {(dir > 0 ? "多い" : "足りない")}</color>　<size=22>{(dir > 0 ? "OVER" : "SHORT")}</size>";
            _reckTarget.text = $"取り立て：{names}　·　collected: {namesEN}";
            _reckHideAt = Time.time + 7f;
            bool me = collected.Contains(LedgerClient.MyIndex);
            GameHUD.Instance?.Toast(me ? "取り立てられた — あなたの行が一番ずれていた" : $"{names}が取り立てられた",
                                    me ? "You were collected: your line was furthest off." : $"{namesEN} {(collected.Length > 1 ? "were" : "was")} collected — furthest from the truth.", 5f);
        }

        public void ShowOpened()
        {
            _reck.gameObject.SetActive(true);
            _reckResult.text = "合致 — 金庫が開く　<size=22>BALANCED — the vault opens</size>";
            _reckHideAt = Time.time + 6f;
        }

        // ================================================================== settlement sheet
        public void ShowSettlement(RevealPayload r)
        {
            var p = OpenModal("Settlement", new Vector2(1800, 900), new Color(0.05f, 0.045f, 0.04f, 0.97f), false);
            Txt(p, "H", 38, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.Ink, new Vector2(0, -22), new Vector2(1700, 52), true).text =
                r.Opened ? "精算　<size=24>SETTLEMENT — the books balanced</size>" : "帳簿　<size=24>THE BOOKS — closed unbalanced</size>";
            var sb = new StringBuilder();
            sb.Append("<color=#E8E6E1A6>名前 NAME　　借り DEBT　　記帳 WROTE　　差 DIFF　　保証した相手 GUARANTEED</color>\n");
            for (int i = 0; i < LedgerClient.Roster.Count && i < r.Debt.Length; i++)
            {
                int diff = r.Line[i] - r.Debt[i];
                string d = diff == 0 ? "0" : diff > 0 ? $"<color=#D8B062>+{diff}</color>" : $"<color=#C8283A>{diff}</color>";
                string me = i == LedgerClient.MyIndex ? " <color=#D8B062>(you)</color>" : "";
                string liar = r.Liar != null && i < r.Liar.Length && r.Liar[i] ? " <color=#C8283A>嘘</color>" : "";
                sb.Append($"<b>{LedgerClient.NameOf(i)}</b>{me}{liar}　　{r.Debt[i]}万　　{r.Line[i]}万　　{d}　　→ {LedgerClient.NameOf(r.Ward[i])}\n");
            }
            Txt(p, "Table", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink, new Vector2(-820, -96), new Vector2(1100, 600)).rect.anchorMin = new Vector2(0.5f, 1);
            p.Find("Table").GetComponent<RectTransform>().anchorMax = new Vector2(0.5f, 1);
            p.Find("Table").GetComponent<RectTransform>().anchoredPosition = new Vector2(-820, -96);
            var tableT = p.Find("Table");
            if (tableT != null) SetText(tableT, sb.ToString());

            var tsb = new StringBuilder();
            if (r.TDays == null || r.TDays.Length == 0) tsb.Append(r.Opened ? "誰も何も取らなかった。\n<size=20>No one took anything.</size>" : "");
            else
                for (int k = 0; k < r.TDays.Length; k++)
                    tsb.Append($"{LedgerClient.NameOf(r.TFrom[k])} → {LedgerClient.NameOf(r.TTo[k])}　<color=#C8283A>{r.TDays[k]}日</color>\n<size=20>{LedgerClient.NameOf(r.TTo[k])} took {r.TDays[k]} day(s) of Grace from {LedgerClient.NameOf(r.TFrom[k])}</size>\n");
            var tr = Txt(p, "Transfers", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink, new Vector2(330, -96), new Vector2(560, 620));
            tr.rect.anchorMin = tr.rect.anchorMax = new Vector2(0.5f, 1);
            tr.rect.anchoredPosition = new Vector2(330, -96);
            tr.text = $"<color=#E8E6E1A6>差額 TRANSFERS</color>\n{tsb}";
            Btn(p, "閉じる", "Close", CloseModal, new Vector2(0, -380), new Vector2(240, 80));
            float until = Time.time + 16f;
            _modalTick = () => { if (Time.time > until) CloseModal(); };
        }

        static void SetText(Transform t, string s)
        {
            var tmp = t.GetComponent<TMPro.TMP_Text>();
            if (tmp != null) { tmp.text = s; return; }
            var ui = t.GetComponent<Text>();
            if (ui != null) ui.text = s;
        }
    }
}
