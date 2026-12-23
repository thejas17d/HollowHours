using System;
using HollowHours.Character;
using HollowHours.Game;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HollowHours.Story
{
    /// <summary>
    /// Story presentation layer (client-local, built in code, persistent): film-style black + letterbox, centred title cards
    /// (time stamps, chapter cards, House cards), the lower-left place stamp and survivor ID card, the tutorial nudge ("coach"),
    /// the phone found in the alley, lines that must read over black, and the host's hold-to-skip.
    /// Visual language follows the HUD (HudKit: off-white on black, one red accent, Noto Serif JP titles). Sort order 45:
    /// over the game HUD (20) and the loop cards (40), under the pause menu.
    /// </summary>
    public class StoryOverlay : MonoBehaviour
    {
        public static StoryOverlay Instance { get; private set; }

        public static StoryOverlay Ensure()
        {
            if (Instance != null) return Instance;
            var go = new GameObject("StoryOverlay");
            DontDestroyOnLoad(go);
            return go.AddComponent<StoryOverlay>();
        }

        Canvas _canvas;
        Image _black, _barTop, _barBottom;
        RectTransform _barTopRect, _barBottomRect, _skipFillRect, _titleRuleRect;
        float _blackA, _blackTarget, _blackSpeed = 1f, _bars, _barsTarget;

        // centred title card
        RectTransform _title;
        HText _titleJP, _titleEN, _titleSub;
        Image _titleRule;
        float _titleIn, _titleUntil = -1f, _titleFade = 0.8f;

        // lines over black (cold open)
        RectTransform _line;
        HText _lineSpeaker, _lineJP, _lineEN;
        float _lineIn, _lineUntil = -1f;

        // lower-left stamp + ID card
        RectTransform _stamp, _id;
        HText _stampJP, _stampEN, _idJP, _idEN, _idBlurb;
        Image _idRule;
        float _stampIn, _stampUntil = -1f, _idIn, _idUntil = -1f;

        // coach nudge
        RectTransform _coach;
        CanvasGroup _coachGroup;
        HText _coachKey, _coachJP, _coachEN;
        Image _coachTick;
        string _coachId;
        float _coachA, _coachDoneAt = -1f;

        // phone
        RectTransform _phone;
        CanvasGroup _phoneGroup;
        HText _phoneBody;
        float _phoneUntil = -1f, _phoneA;

        // skip
        RectTransform _skip;
        Image _skipFill;
        HText _skipLabel;
        Action _onSkip;
        bool _skipHeld;
        float _skipHold;
        const float SkipHoldSeconds = 1.1f, SkipW = 420f, PhoneX = 520f, PhoneY = 75f; // phone 245..985: over the subtitle band (≤ 250), under the top edge

        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
            Build();
        }

        void OnDestroy() { if (Instance == this) Instance = null; }

        // ================================================================== build
        void Build()
        {
            _canvas = HudKit.MakeCanvas(transform, "StoryCanvas", 45);
            var root = (RectTransform)_canvas.transform;

            _black = HudKit.Image(HudKit.Fill(root, "Black"), "Img", Color.black);
            Stretch(_black.rectTransform);
            _black.raycastTarget = false;

            _barTop = HudKit.Image(HudKit.Rect(root, "BarTop", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(0, 0)), "Img", Color.black);
            Stretch(_barTop.rectTransform);
            _barBottom = HudKit.Image(HudKit.Rect(root, "BarBottom", new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), Vector2.zero, new Vector2(0, 0)), "Img", Color.black);
            Stretch(_barBottom.rectTransform);
            _barTop.raycastTarget = _barBottom.raycastTarget = false;
            _barTopRect = (RectTransform)_barTop.rectTransform.parent; _barBottomRect = (RectTransform)_barBottom.rectTransform.parent;

            // title card (centre)
            _title = HudKit.Rect(root, "Title", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 40), new Vector2(1900, 420));
            _titleJP = HudKit.Text(_title, "JP", 92, TextAnchor.LowerCenter, HudKit.Face.Serif, HudKit.Ink).Shadow();
            Place(_titleJP.rect, new Vector2(0, 108), new Vector2(1900, 130)); // glyph baseline ~43: clear of the rule and EN (PLAYTEST)
            _titleRule = HudKit.Image(HudKit.Rect(_title, "Rule", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 32), new Vector2(120, 3)), "Img", HudKit.Accent);
            Stretch(_titleRule.rectTransform);
            _titleRuleRect = (RectTransform)_titleRule.rectTransform.parent;
            _titleEN = HudKit.Text(_title, "EN", 30, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim).Shadow();
            Place(_titleEN.rect, new Vector2(0, 0), new Vector2(1900, 50));
            _titleSub = HudKit.Text(_title, "Sub", 30, TextAnchor.UpperCenter, HudKit.Face.Serif, HudKit.InkDim).Shadow();
            Place(_titleSub.rect, new Vector2(0, -92), new Vector2(1700, 120));

            // lines over black
            _line = HudKit.Rect(root, "Line", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -230), new Vector2(1600, 200));
            var linePlate = HudKit.Image(HudKit.Rect(_line, "Plate", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, 14), new Vector2(1100, 170)), "Img", new Color(0f, 0f, 0f, 0.45f), HudKit.RoundedSprite);
            linePlate.type = Image.Type.Sliced; Stretch(linePlate.rectTransform); linePlate.raycastTarget = false;
            _lineSpeaker = HudKit.Text(_line, "Speaker", 24, TextAnchor.LowerCenter, HudKit.Face.Serif, HudKit.Accent).Shadow();
            Place(_lineSpeaker.rect, new Vector2(0, 62), new Vector2(1600, 34));
            _lineJP = HudKit.Text(_line, "JP", 36, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.Ink).Shadow();
            Place(_lineJP.rect, new Vector2(0, 28), new Vector2(1600, 54));
            _lineEN = HudKit.Text(_line, "EN", 28, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim).Shadow();
            Place(_lineEN.rect, new Vector2(0, -30), new Vector2(1600, 60));

            // place stamp (left, over the ID card; both clear of the joystick zone y 250..490 and the subtitle band)
            _stamp = HudKit.Rect(root, "Stamp", new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0), new Vector2(150, 806), new Vector2(1200, 100));
            _stampJP = HudKit.Text(_stamp, "JP", 34, TextAnchor.LowerLeft, HudKit.Face.Serif, HudKit.Ink).Shadow();
            PlaceLeft(_stampJP.rect, new Vector2(0, 46), new Vector2(1200, 50));
            _stampEN = HudKit.Text(_stamp, "EN", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim).Shadow();
            PlaceLeft(_stampEN.rect, new Vector2(0, 2), new Vector2(1200, 40)); // under the JP line (PlaceLeft pivots bottom-left)

            // survivor ID card (left, y 560..800)
            _id = HudKit.Rect(root, "IdCard", new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0), new Vector2(150, 560), new Vector2(1200, 240));
            _idJP = HudKit.Text(_id, "NameJP", 64, TextAnchor.LowerLeft, HudKit.Face.Serif, HudKit.Ink).Shadow();
            PlaceLeft(_idJP.rect, new Vector2(0, 150), new Vector2(1200, 90));
            _idRule = HudKit.Image(HudKit.Rect(_id, "Rule", new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0), new Vector2(2, 140), new Vector2(90, 3)), "Img", HudKit.Accent);
            Stretch(_idRule.rectTransform);
            _idEN = HudKit.Text(_id, "NameEN", 28, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink).Shadow();
            PlaceLeft(_idEN.rect, new Vector2(0, 92), new Vector2(1200, 40));
            _idBlurb = HudKit.Text(_id, "Blurb", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim).Shadow();
            PlaceLeft(_idBlurb.rect, new Vector2(0, 0), new Vector2(900, 86));

            // coach nudge (top centre, under the objective line: the lower half belongs to the subtitles and the survivor)
            _coach = HudKit.Rect(root, "Coach", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -178), new Vector2(980, 96));
            _coachGroup = _coach.gameObject.AddComponent<CanvasGroup>();
            _coachGroup.blocksRaycasts = false; _coachGroup.interactable = false;
            var plate = HudKit.Image(_coach, "Plate", new Color(0f, 0f, 0f, 0.72f), HudKit.RoundedSprite);
            plate.type = Image.Type.Sliced; Stretch(plate.rectTransform); plate.raycastTarget = false;
            var accent = HudKit.Image(HudKit.Rect(_coach, "Accent", new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(4, -24)), "Img", HudKit.Accent);
            accent.raycastTarget = false; Stretch(accent.rectTransform);
            _coachKey = HudKit.Text(_coach, "Key", 26, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink).Shadow();
            var kr = _coachKey.rect; kr.anchorMin = kr.anchorMax = new Vector2(0, 0.5f); kr.pivot = new Vector2(0, 0.5f); kr.anchoredPosition = new Vector2(26, 0); kr.sizeDelta = new Vector2(200, 80);
            _coachJP = HudKit.Text(_coach, "JP", 30, TextAnchor.LowerLeft, HudKit.Face.Sans, HudKit.Ink).Shadow();
            var jr = _coachJP.rect; jr.anchorMin = jr.anchorMax = new Vector2(0, 0.5f); jr.pivot = new Vector2(0, 0); jr.anchoredPosition = new Vector2(240, 0); jr.sizeDelta = new Vector2(700, 42);
            _coachEN = HudKit.Text(_coach, "EN", 23, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim).Shadow();
            var er = _coachEN.rect; er.anchorMin = er.anchorMax = new Vector2(0, 0.5f); er.pivot = new Vector2(0, 1); er.anchoredPosition = new Vector2(240, -2); er.sizeDelta = new Vector2(700, 36);
            _coachTick = HudKit.Image(HudKit.Rect(_coach, "Done", new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(-26, 0), new Vector2(22, 22)), "Img", HudKit.Accent, HudKit.DiamondSprite);
            _coachTick.raycastTarget = false; Stretch(_coachTick.rectTransform);
            _coachGroup.alpha = 0f;

            // phone (centre right)
            _phone = HudKit.Rect(root, "Phone", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(PhoneX, PhoneY), new Vector2(540, 740));
            _phoneGroup = _phone.gameObject.AddComponent<CanvasGroup>();
            _phoneGroup.blocksRaycasts = false;
            var body = HudKit.Image(_phone, "Body", new Color(0.02f, 0.025f, 0.035f, 0.94f), HudKit.RoundedSprite);
            body.type = Image.Type.Sliced; Stretch(body.rectTransform); body.raycastTarget = false;
            var glass = HudKit.Image(HudKit.Rect(_phone, "Glass", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-28, -28)), "Img", new Color(0.09f, 0.12f, 0.17f, 0.96f), HudKit.RoundedSprite);
            glass.type = Image.Type.Sliced; glass.raycastTarget = false; Stretch(glass.rectTransform);
            _phoneBody = HudKit.Text(_phone, "Text", 25, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            var pr = _phoneBody.rect; pr.anchorMin = Vector2.zero; pr.anchorMax = Vector2.one; pr.offsetMin = new Vector2(48, 34); pr.offsetMax = new Vector2(-48, -38);
            _phoneGroup.alpha = 0f;

            // skip (bottom right, above the Camera button's top ~526 and under the LCD panel's bottom ~764)
            _skip = HudKit.Rect(root, "Skip", new Vector2(1, 0), new Vector2(1, 0), new Vector2(1, 0), new Vector2(-40, 572), new Vector2(SkipW, 68));
            var sp = HudKit.Image(_skip, "Plate", new Color(0f, 0f, 0f, 0.4f), HudKit.RoundedSprite);
            sp.type = Image.Type.Sliced; Stretch(sp.rectTransform); sp.raycastTarget = true;
            _skipFill = HudKit.Image(HudKit.Rect(_skip, "Fill", new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 0.5f), Vector2.zero, new Vector2(0, -8)), "Img", new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.55f));
            _skipFill.raycastTarget = false;
            _skipFillRect = (RectTransform)_skipFill.rectTransform.parent; Stretch(_skipFill.rectTransform);
            _skipLabel = HudKit.Text(_skip, "Label", 25, TextAnchor.MiddleCenter, HudKit.Face.Sans, HudKit.Ink).Shadow();
            Stretch(_skipLabel.rect);
            _skipLabel.text = "長押しでスキップ  <size=22>hold to skip</size>";
            var trig = _skip.gameObject.AddComponent<EventTrigger>();
            AddTrigger(trig, EventTriggerType.PointerDown, () => _skipHeld = true);
            AddTrigger(trig, EventTriggerType.PointerUp, () => _skipHeld = false);
            AddTrigger(trig, EventTriggerType.PointerExit, () => _skipHeld = false);
            _skip.gameObject.SetActive(false);

            SetActive(_title, false); SetActive(_line, false); SetActive(_stamp, false); SetActive(_id, false);
            _black.color = new Color(0, 0, 0, 0);
        }

        static void AddTrigger(EventTrigger t, EventTriggerType type, Action a)
        {
            var e = new EventTrigger.Entry { eventID = type };
            e.callback.AddListener(_ => a());
            t.triggers.Add(e);
        }

        static void Stretch(RectTransform r) { r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = Vector2.zero; r.offsetMax = Vector2.zero; }
        static void Place(RectTransform r, Vector2 pos, Vector2 size) { r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f); r.pivot = new Vector2(0.5f, 0.5f); r.anchoredPosition = pos; r.sizeDelta = size; }
        static void PlaceLeft(RectTransform r, Vector2 pos, Vector2 size) { r.anchorMin = r.anchorMax = Vector2.zero; r.pivot = new Vector2(0, 0); r.anchoredPosition = pos; r.sizeDelta = size; }
        static void SetActive(Component c, bool on) { if (c != null && c.gameObject.activeSelf != on) c.gameObject.SetActive(on); }

        // ================================================================== API
        /// <summary>Black over everything (alpha 0..1), fading at 1/seconds.</summary>
        public void Black(float alpha, float seconds = 0f)
        {
            _blackTarget = Mathf.Clamp01(alpha);
            if (seconds <= 0.01f) { _blackA = _blackTarget; _blackSpeed = 1f; }
            else _blackSpeed = 1f / seconds;
        }

        public float BlackAlpha => _blackA;

        /// <summary>Cinematic letterbox bars in/out.</summary>
        public void Letterbox(bool on) => _barsTarget = on ? 1f : 0f;
        /// <summary>True while the cinematic bars are in (or moving in). The gameplay HUD hides under them.</summary>
        public bool LetterboxOn => _barsTarget > 0f || _bars > 0.02f;

        /// <summary>Centred card: big serif JP, small spaced EN, optional sub line (serif).</summary>
        public void Title(string jp, string en, string sub, float seconds, float fade = 0.8f)
        {
            _titleJP.text = jp ?? ""; _titleEN.text = Spaced(en); _titleSub.text = sub ?? "";
            _titleRule.gameObject.SetActive(!string.IsNullOrEmpty(en));
            _titleIn = Time.unscaledTime; _titleUntil = Time.unscaledTime + seconds; _titleFade = fade;
            SetActive(_title, true);
        }

        /// <summary>A smaller centred line: time stamps over black.</summary>
        public void TitleSmall(string jp, string en, float seconds)
        {
            Title(jp, null, null, seconds, 1.0f);
            _titleJP.text = $"<size=56>{jp}</size>";
            _titleEN.text = TimeOnce(jp, en); // plain (not spaced capitals), right under the JP line
        }

        public void HideTitle() { _titleUntil = Mathf.Min(_titleUntil, Time.unscaledTime); }

        /// <summary>A spoken line that has to read over black (the HUD's subtitle band is under the black).</summary>
        public void Line(string speaker, string jp, string en, float seconds)
        {
            _lineSpeaker.text = speaker ?? ""; _lineJP.text = jp ?? ""; _lineEN.text = en ?? "";
            _lineIn = Time.unscaledTime; _lineUntil = Time.unscaledTime + seconds;
            SetActive(_line, true);
        }

        /// <summary>Place and time, lower left.</summary>
        public void Stamp(string jp, string en, float seconds)
        {
            _stampJP.text = jp; _stampEN.text = TimeOnce(jp, en);
            _stampIn = Time.unscaledTime; _stampUntil = Time.unscaledTime + seconds;
            SetActive(_stamp, true);
        }

        /// <summary>Who you are: name, age, life before.</summary>
        public void IdCard(SurvivorEntry e, float seconds)
        {
            if (e == null) return;
            _idJP.text = e.NameJP; _idEN.text = e.NameEN.ToUpperInvariant(); _idBlurb.text = e.Blurb ?? "";
            _idIn = Time.unscaledTime; _idUntil = Time.unscaledTime + seconds;
            SetActive(_id, true);
        }

        /// <summary>Show a tutorial nudge (replaces the current one).</summary>
        public void Coach(string id, string key, string jp, string en)
        {
            _coachId = id; _coachDoneAt = -1f;
            _coachKey.text = key ?? ""; _coachJP.text = jp ?? ""; _coachEN.text = en ?? "";
            _coachTick.gameObject.SetActive(false);
        }

        /// <summary>The nudge was done: tick, then fade.</summary>
        public void CoachDone(string id)
        {
            if (_coachId != id || _coachDoneAt > 0) return;
            _coachDoneAt = Time.unscaledTime;
            _coachTick.gameObject.SetActive(true);
        }

        public void ClearCoach() { _coachId = null; _coachDoneAt = -1f; }
        public string CoachId => _coachDoneAt > 0 ? null : _coachId;

        /// <summary>The phone in the alley: lock screen with last night's messages.</summary>
        public void Phone(string clock, float seconds)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append($"<size=22><color=#9FB8C9>{StoryLines.PhoneStatusJP}  {StoryLines.PhoneStatusEN}</color></size>\n<size=10> </size>\n");
            sb.Append($"<align=center><size=78>{clock}</size></align>\n<size=16> </size>\n");
            for (int i = 0; i < StoryLines.PhoneLines.GetLength(0); i++)
                sb.Append($"<size=22><color=#9FB8C9>{StoryLines.PhoneLines[i, 0]}</color></size>\n{StoryLines.PhoneLines[i, 1]}\n<size=22><color=#B4B2AD>{StoryLines.PhoneLines[i, 2]}</color></size>\n<size=10> </size>\n");
            _phoneBody.text = sb.ToString();
            _phoneUntil = Time.unscaledTime + seconds;
        }

        public bool PhoneOpen => _phoneUntil > Time.unscaledTime;
        public void ClosePhone() => _phoneUntil = 0f;

        /// <summary>Show the hold-to-skip control (host / solo); null hides it.</summary>
        public void SkipControl(Action onSkip, string label = null)
        {
            _onSkip = onSkip; _skipHold = 0f; _skipHeld = false;
            if (label != null) _skipLabel.text = label;
            _skip.gameObject.SetActive(onSkip != null);
        }

        /// <summary>Everything off at once (leaving the scene, skip).</summary>
        public void ClearAll(bool keepBlack = false)
        {
            _titleUntil = _lineUntil = _stampUntil = _idUntil = -1f;
            SetActive(_title, false); SetActive(_line, false); SetActive(_stamp, false); SetActive(_id, false);
            ClearCoach(); ClosePhone(); SkipControl(null);
            _barsTarget = 0f;
            if (!keepBlack) Black(0f, 0.6f);
        }

        static readonly System.Text.RegularExpressions.Regex Clock = new System.Text.RegularExpressions.Regex(@"\d{1,2}:\d{2}");

        /// <summary>The time reads once: if the JP line already shows it, the EN translation drops it
        /// ("23:41 渋谷" / "23:41 Shibuya" → "Shibuya"; "The next day, 17:41 — Shibuya" → "The next day — Shibuya").</summary>
        public static string TimeOnce(string jp, string en)
        {
            if (string.IsNullOrEmpty(en) || string.IsNullOrEmpty(jp)) return en ?? "";
            var m = Clock.Match(en);
            if (!m.Success || !jp.Contains(m.Value)) return en;
            string before = en.Substring(0, m.Index).TrimEnd(), after = en.Substring(m.Index + m.Length).TrimStart();
            if (before.Length == 0) return after.TrimStart('—', '-', '–', ',', '·', ' ');
            return before.TrimEnd(',', ' ') + (after.Length > 0 && !after.StartsWith("—") && !after.StartsWith("-") ? ", " : " ") + after;
        }

        static string Spaced(string en)
        {
            if (string.IsNullOrEmpty(en)) return "";
            var sb = new System.Text.StringBuilder(en.Length * 2);
            var up = en.ToUpperInvariant();
            for (int i = 0; i < up.Length; i++) { sb.Append(up[i]); if (i < up.Length - 1) sb.Append(up[i] == ' ' ? "  " : " "); }
            return sb.ToString();
        }

        // ================================================================== per frame
        void Update()
        {
            float now = Time.unscaledTime, dt = Time.unscaledDeltaTime;
            _blackA = Mathf.MoveTowards(_blackA, _blackTarget, _blackSpeed * dt);
            _black.color = new Color(0, 0, 0, _blackA);
            _black.enabled = _blackA > 0.001f;

            _bars = Mathf.MoveTowards(_bars, _barsTarget, dt / 0.6f);
            float h = Mathf.SmoothStep(0f, 1f, _bars) * 118f;
            _barTopRect.sizeDelta = new Vector2(0, h);
            _barBottomRect.sizeDelta = new Vector2(0, h);

            FadeBlock(_title, _titleIn, _titleUntil, _titleFade, now, _titleJP, _titleEN, _titleSub, null);
            if (_title.gameObject.activeSelf) _titleRuleRect.localScale = new Vector3(Mathf.SmoothStep(0.2f, 1f, Mathf.Clamp01((now - _titleIn) / 1.2f)), 1, 1);
            FadeBlock(_line, _lineIn, _lineUntil, 0.35f, now, _lineSpeaker, _lineJP, _lineEN, null);
            FadeBlock(_stamp, _stampIn, _stampUntil, 0.9f, now, _stampJP, _stampEN, null, null);
            FadeBlock(_id, _idIn, _idUntil, 0.9f, now, _idJP, _idEN, _idBlurb, _idRule);

            // coach
            bool coachOn = _coachId != null && (_coachDoneAt < 0 || now - _coachDoneAt < 1.1f);
            if (_coachDoneAt > 0 && now - _coachDoneAt >= 1.1f) _coachId = null;
            _coachA = Mathf.MoveTowards(_coachA, coachOn && !StoryState.Cinematic && !HollowHours.Loop.LoopHUD.BoardOpen ? 1f : 0f, dt / 0.3f); // the board teaches its own choice
            _coachGroup.alpha = _coachA;
            if (_coachDoneAt > 0) _coachTick.rectTransform.localScale = Vector3.one * (1f + 0.6f * Mathf.Exp(-(now - _coachDoneAt) * 8f));

            // phone
            _phoneA = Mathf.MoveTowards(_phoneA, PhoneOpen ? 1f : 0f, dt / 0.25f);
            _phoneGroup.alpha = _phoneA;
            _phone.anchoredPosition = new Vector2(PhoneX, PhoneY - (1f - _phoneA) * 60f);

            // hold to skip
            if (_skip.gameObject.activeSelf)
            {
                bool key = UnityEngine.InputSystem.Keyboard.current != null && UnityEngine.InputSystem.Keyboard.current.enterKey.isPressed; // not Esc: that is the pause menu
                _skipHold = (_skipHeld || key) ? _skipHold + dt : Mathf.MoveTowards(_skipHold, 0f, dt * 2f);
                _skipFillRect.sizeDelta = new Vector2(SkipW * Mathf.Clamp01(_skipHold / SkipHoldSeconds), -8f);
                if (_skipHold >= SkipHoldSeconds)
                {
                    var a = _onSkip; SkipControl(null); a?.Invoke();
                }
            }
        }

        static void FadeBlock(RectTransform r, float tin, float until, float fade, float now, HText a, HText b, HText c, Image d)
        {
            if (!r.gameObject.activeSelf) return;
            if (now >= until + fade) { r.gameObject.SetActive(false); return; }
            float al = Mathf.Clamp01((now - tin) / fade) * Mathf.Clamp01((until + fade - now) / fade);
            if (a != null) a.alpha = al;
            if (b != null) b.alpha = al * 0.9f;
            if (c != null) c.alpha = al * 0.85f;
            if (d != null) { var col = d.color; col.a = al; d.color = col; }
        }
    }
}
