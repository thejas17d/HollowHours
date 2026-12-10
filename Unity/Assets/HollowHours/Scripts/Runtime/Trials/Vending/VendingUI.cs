using System.Collections.Generic;
using HollowHours.Game;
using HollowHours.Net;
using HollowHours.Player;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.Trials.Vending
{
    /// <summary>
    /// Local UI of the Vending trial (one per client): the cans in your hands (top left), the machine panel (4 big product cards,
    /// tap → Buy → confirm), the can-inspect view (front · back label · bottom stamp + purchase record) and the gas tint.
    /// Only the holder can open a can, so information is spread over the players and has to be read out loud.
    /// </summary>
    public class VendingUI : MonoBehaviour
    {
        public static VendingUI Instance { get; private set; }

        VendingTrial _t;
        Canvas _canvas;
        RectTransform _root;
        Image _gasTint;
        readonly Dictionary<string, Sprite> _sprites = new Dictionary<string, Sprite>();

        public static void Create(VendingTrial t)
        {
            if (Instance != null) Destroy(Instance.gameObject);
            var go = new GameObject("VendingUI");
            var ui = go.AddComponent<VendingUI>();
            ui._t = t;
            ui.Build();
            Instance = ui;
        }

        public static void DestroyFor(VendingTrial t)
        {
            if (Instance != null && Instance._t == t) { Instance.CloseAll(); Destroy(Instance.gameObject); Instance = null; }
        }

        void OnDestroy() { if (_inputOff) SetInput(true); if (Instance == this) Instance = null; }

        VendingWorld W => _t != null ? _t.world : null;

        // ------------------------------------------------------------------ sprites from the product atlas
        Sprite Spr(string key, Vector4 uv)
        {
            if (_sprites.TryGetValue(key, out var s)) return s;
            var tex = W != null ? W.productsTex : null;
            if (tex == null) return null;
            var r = new Rect(uv.x * tex.width, uv.y * tex.height, (uv.z - uv.x) * tex.width, (uv.w - uv.y) * tex.height);
            s = Sprite.Create(tex, r, new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            _sprites[key] = s;
            return s;
        }
        Sprite CanSprite(VCan c)
        {
            if (W == null) return null;
            int model = VendingWorld.ModelOf(_t, c);
            return model >= 17 ? Spr("starter", W.starterUV) : Spr("can" + model, W.canUV[model]);
        }
        Sprite ProductSprite(int id) => W != null ? Spr("can" + id, W.canUV[id]) : null;

        // ------------------------------------------------------------------ build
        RectTransform _inv; readonly List<Button> _invCards = new List<Button>(); HText _invLabel;
        RectTransform _panel; HText _panelHead, _panelSub, _panelMsg; readonly List<Button> _cards = new List<Button>(); Button _buy, _ret, _close;
        RectTransform _inspect; Image _inspFront; HText _inspTitle, _inspTitleEN, _inspBody, _inspNote, _inspStamp, _inspReceipt, _inspHeader;
        Button _inspDrop;

        void Build()
        {
            _canvas = HudKit.MakeCanvas(transform, "VendingCanvas", 15);
            _root = (RectTransform)_canvas.transform;
            _gasTint = HudKit.Image(_root, "GasTint", new Color(0.45f, 0.62f, 0.12f, 0f), HudKit.VignetteSprite);
            HudKit.Stretch(_gasTint.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var safe = HudKit.Fill(_root, "Safe");
            safe.gameObject.AddComponent<HollowHours.UI.SafeAreaFitter>();

            // ---- inventory: top left, under Grace / Seals
            _inv = HudKit.Rect(safe, "Cans", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(60, -236), new Vector2(360, 330));
            _invLabel = HudKit.Text(_inv, "Label", 20, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            HudKit.Stretch(_invLabel.rect, new Vector2(0, 1), new Vector2(1, 1), new Vector2(4, -30), new Vector2(0, 0));
            _invLabel.text = "手持ちの缶 · CANS — タップで読む";
            for (int i = 0; i < 2; i++)
            {
                int k = i;
                var b = CardButton(_inv, "Can" + i, new Vector2(4 + i * 156, -38), new Vector2(146, 288), () => OnInvCard(k));
                _invCards.Add(b);
            }

            // ---- machine panel
            _panel = HudKit.Rect(safe, "Machine", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -40), new Vector2(1560, 800));
            Plate(_panel, 0.86f);
            _panelHead = HudKit.Text(_panel, "Head", 44, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            HudKit.Stretch(_panelHead.rect, new Vector2(0, 1), new Vector2(1, 1), new Vector2(48, -86), new Vector2(-48, -22));
            _panelSub = HudKit.Text(_panel, "Sub", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            HudKit.Stretch(_panelSub.rect, new Vector2(0, 1), new Vector2(1, 1), new Vector2(50, -126), new Vector2(-48, -88));
            HudKit.Rule(_panel, "Rule", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -140), new Vector2(1464, 2));
            for (int k = 0; k < 4; k++)
            {
                int pos = k;
                var b = CardButton(_panel, "Product" + k, new Vector2(48 + k * 372, -156), new Vector2(348, 440), () => Select(pos));
                _cards.Add(b);
            }
            _panelMsg = HudKit.Text(_panel, "Msg", 26, TextAnchor.MiddleLeft, HudKit.Face.Sans, HudKit.Lcd);
            HudKit.Stretch(_panelMsg.rect, new Vector2(0, 0), new Vector2(1, 0), new Vector2(50, 150), new Vector2(-48, 196));
            _ret = HudKit.Button(_panel, "Return", "釣り銭口を確かめる", "Check the coin return", () => { if (_machine >= 0) _t.RequestCheckReturn(_machine); }, new Vector2(400, 110));
            Anchor(_ret, new Vector2(1, 0), new Vector2(-900, 30));
            _buy = HudKit.Button(_panel, "Buy", "買う", "Buy", OnBuy, new Vector2(330, 110), accent: true);
            Anchor(_buy, new Vector2(1, 0), new Vector2(-470, 30));
            _close = HudKit.Button(_panel, "Close", "閉じる", "Close", CloseAll, new Vector2(200, 110));
            Anchor(_close, new Vector2(1, 0), new Vector2(-48, 30));
            _panel.gameObject.SetActive(false);

            // ---- can inspect
            _inspect = HudKit.Rect(safe, "Inspect", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0, -30), new Vector2(1780, 800));
            Plate(_inspect, 0.9f);
            var front = HudKit.Rect(_inspect, "Front", new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(56, 20), new Vector2(300, 600));
            _inspFront = front.gameObject.AddComponent<Image>(); _inspFront.preserveAspect = true; _inspFront.raycastTarget = false;
            var fl = HudKit.Text(_inspect, "FrontLabel", 20, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(fl.rect, new Vector2(0, 0), new Vector2(56, 40), new Vector2(300, 40)); fl.text = "表 · FRONT";
            _inspHeader = HudKit.Text(_inspect, "BackLabel", 22, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(_inspHeader.rect, new Vector2(0, 1), new Vector2(410, -40), new Vector2(900, 34)); _inspHeader.text = "裏 · BACK LABEL";
            _inspTitle = HudKit.Text(_inspect, "Title", 56, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Place(_inspTitle.rect, new Vector2(0, 1), new Vector2(410, -84), new Vector2(900, 72));
            _inspTitleEN = HudKit.Text(_inspect, "TitleEN", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Place(_inspTitleEN.rect, new Vector2(0, 1), new Vector2(412, -160), new Vector2(900, 36));
            HudKit.Rule(_inspect, "Rule1", new Vector2(0, 1), new Vector2(0, 1), new Vector2(410 + 450, -206), new Vector2(900, 2), new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.9f));
            _inspBody = HudKit.Text(_inspect, "Body", 46, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_inspBody.rect, new Vector2(0, 1), new Vector2(410, -226), new Vector2(920, 430));
            _inspNote = HudKit.Text(_inspect, "Note", 22, TextAnchor.LowerLeft, HudKit.Face.Sans, HudKit.Lcd);
            Place(_inspNote.rect, new Vector2(0, 0), new Vector2(410, 40), new Vector2(920, 70));
            var bl = HudKit.Text(_inspect, "BottomLabel", 22, TextAnchor.UpperCenter, HudKit.Face.Sans, HudKit.InkDim);
            Place(bl.rect, new Vector2(1, 1), new Vector2(-420, -40), new Vector2(380, 34)); bl.text = "底 · BOTTOM";
            var ring = HudKit.Rect(_inspect, "Ring", new Vector2(1, 1), new Vector2(1, 1), new Vector2(0, 1), new Vector2(-350, -86), new Vector2(240, 240));
            var ringImg = ring.gameObject.AddComponent<Image>(); ringImg.sprite = HudKit.RoundedSprite; ringImg.type = Image.Type.Sliced;
            ringImg.color = new Color(0.62f, 0.64f, 0.68f, 0.95f); ringImg.raycastTarget = false;
            _inspStamp = HudKit.Text(ring, "Stamp", 150, TextAnchor.MiddleCenter, HudKit.Face.Serif, new Color(0.08f, 0.08f, 0.1f));
            HudKit.Stretch(_inspStamp.rect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _inspReceipt = HudKit.Text(_inspect, "Receipt", 24, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Place(_inspReceipt.rect, new Vector2(1, 1), new Vector2(-420, -350), new Vector2(380, 260));
            _inspDrop = HudKit.Button(_inspect, "Drop", "床に置く", "Put it down", OnDrop, new Vector2(260, 100));
            Anchor(_inspDrop, new Vector2(1, 0), new Vector2(-300, 36));
            var ic = HudKit.Button(_inspect, "Close", "閉じる", "Close", CloseAll, new Vector2(220, 100));
            Anchor(ic, new Vector2(1, 0), new Vector2(-48, 36));
            _inspect.gameObject.SetActive(false);
        }

        static void Place(RectTransform r, Vector2 anchor, Vector2 pos, Vector2 size)
        {
            r.anchorMin = r.anchorMax = anchor; r.pivot = new Vector2(0, 1);
            if (anchor.y < 0.5f) r.pivot = new Vector2(0, 0);
            r.anchoredPosition = pos; r.sizeDelta = size;
        }

        static void Anchor(Button b, Vector2 corner, Vector2 pos)
        {
            var r = (RectTransform)b.transform;
            r.anchorMin = r.anchorMax = corner; r.pivot = new Vector2(1, 0);
            r.anchoredPosition = new Vector2(pos.x + (corner.x > 0 ? 0 : r.sizeDelta.x), pos.y);
        }

        static void Plate(RectTransform r, float a)
        {
            var img = r.gameObject.AddComponent<Image>();
            img.sprite = HudKit.RoundedSprite; img.type = Image.Type.Sliced;
            img.color = new Color(0.03f, 0.03f, 0.04f, a);
        }

        /// <summary>A card button: dark plate, a can picture, three text lines (written by the caller via children "A","B","C","D").</summary>
        Button CardButton(RectTransform parent, string name, Vector2 pos, Vector2 size, System.Action onClick)
        {
            var r = HudKit.Rect(parent, name, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), pos, size);
            var img = r.gameObject.AddComponent<Image>();
            img.sprite = HudKit.RoundedSprite; img.type = Image.Type.Sliced; img.color = new Color(0.1f, 0.1f, 0.12f, 0.85f);
            var b = r.gameObject.AddComponent<Button>();
            b.onClick.AddListener(() => onClick());
            float pf = size.x > 200 ? 0.5f : 0.58f;
            var pic = HudKit.Rect(r, "Pic", new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -12), new Vector2(size.x * 0.62f, size.y * pf));
            var pi = pic.gameObject.AddComponent<Image>(); pi.preserveAspect = true; pi.raycastTarget = false;
            float y = -12 - size.y * pf - 6;
            string[] names = { "A", "B", "C", "D" };
            float[] sizes = size.x > 200 ? new[] { 34f, 22f, 26f, 40f } : new[] { 22f, 16f, 16f, 18f };
            foreach (var (n, s) in new[] { (names[0], sizes[0]), (names[1], sizes[1]), (names[2], sizes[2]), (names[3], sizes[3]) })
            {
                var t = HudKit.Text(r, n, s, TextAnchor.UpperCenter, HudKit.Face.Sans, n == "B" ? HudKit.InkDim : HudKit.Ink);
                HudKit.Stretch(t.rect, new Vector2(0, 1), new Vector2(1, 1), new Vector2(6, y - s * 1.35f), new Vector2(-6, y));
                y -= s * 1.35f + 2;
            }
            return b;
        }

        static void CardText(Button b, Sprite pic, string a, string bb, string c, string d, Color? cColor = null, Color? frame = null)
        {
            var t = b.transform;
            var img = t.Find("Pic").GetComponent<Image>(); img.sprite = pic; img.enabled = pic != null;
            SetT(t.Find("A"), a); SetT(t.Find("B"), bb); SetT(t.Find("C"), c, cColor); SetT(t.Find("D"), d);
            b.GetComponent<Image>().color = frame ?? new Color(0.1f, 0.1f, 0.12f, 0.85f);
        }

        static void SetT(Transform t, string s, Color? col = null)
        {
            if (t == null) return;
            var g = t.GetComponent<Graphic>();
            if (g is TMPro.TMP_Text tm) tm.text = s; else if (g is Text u) u.text = s;
            if (col.HasValue && g != null) g.color = col.Value;
        }

        // ------------------------------------------------------------------ input lock while a panel is open
        bool _inputOff;
        void SetInput(bool on)
        {
            _inputOff = !on;
            RigLink.InputEnabled = on;
        }

        public bool IsOpen => _machine >= 0 || _inspectId != 0;
        int _machine = -1, _selected = -1; float _confirmUntil;
        ushort _inspectId;

        public void CloseAll()
        {
            _machine = -1; _selected = -1; _inspectId = 0;
            if (_panel != null) _panel.gameObject.SetActive(false);
            if (_inspect != null) _inspect.gameObject.SetActive(false);
            if (_inputOff) SetInput(true);
        }

        public void OpenMachine(int m)
        {
            if (_t == null || !_t.Ready) return;
            CloseAll();
            _machine = m; _selected = -1; _confirmUntil = 0;
            _panel.gameObject.SetActive(true);
            SetInput(false);
            RefreshMachine();
            GameHUD.Instance?.Hint("vd_buy", "商品を選び、「買う」を二度押す", "Pick a drink, then press Buy twice to confirm");
        }

        public void OpenInspect(ushort canId)
        {
            if (_t == null || !_t.TryGetCan(canId, out _)) return;
            CloseAll();
            _inspectId = canId;
            _inspect.gameObject.SetActive(true);
            SetInput(false);
            RefreshInspect();
        }

        public void Select(int pos) { _selected = pos; _confirmUntil = 0; RefreshMachine(); }

        void OnBuy()
        {
            if (_machine < 0 || _selected < 0) return;
            if (Time.unscaledTime < _confirmUntil)
            {
                _t.RequestBuy(_machine, _selected);
                CloseAll();
                return;
            }
            _confirmUntil = Time.unscaledTime + 3f;
            RefreshMachine();
        }

        /// <summary>Bot / tests: select + confirm in one go (the same two presses a player makes).</summary>
        public void PressBuyTwice(int pos) { Select(pos); OnBuy(); OnBuy(); }

        void OnInvCard(int k)
        {
            var me = NetworkLocal;
            if (me == ulong.MaxValue) return;
            _t.HeldBy(me, _held);
            if (k < _held.Count) OpenInspect(_held[k].Id);
        }

        void OnDrop()
        {
            if (_inspectId == 0) return;
            _t.RequestDrop(_inspectId);
            CloseAll();
        }

        static ulong NetworkLocal => Unity.Netcode.NetworkManager.Singleton != null ? Unity.Netcode.NetworkManager.Singleton.LocalClientId : ulong.MaxValue;
        readonly List<VCan> _held = new List<VCan>();

        // ------------------------------------------------------------------ refresh
        float _nextRefresh;
        string _invSig;

        void Update()
        {
            if (_t == null || !_t.IsSpawned) return;
            float k = Mathf.Clamp01(_t.LocalExposure / Mathf.Max(0.1f, _t.C.exposureDown));
            float haze = Mathf.Clamp01(_t.Haze / 4f) * 0.25f;
            _gasTint.color = new Color(0.45f, 0.62f, 0.12f, Mathf.Clamp01(haze + k * 0.75f + (k > 0.6f ? Mathf.Sin(Time.time * 9f) * 0.05f : 0f)));

            var vit = PlayerVitals.Local;
            bool alive = vit == null || vit.IsAlive;
            if (IsOpen && (!alive || _t.Finished || PauseOpen)) CloseAll();
            if (_machine >= 0)
            {
                var vm = W != null ? W.Machine(_machine) : null;
                if (vm != null && vit != null)
                {
                    var d = vit.transform.position - vm.Front; d.y = 0;
                    if (d.magnitude > _t.C.useRange + 0.4f) CloseAll();
                }
            }
            if (_inspectId != 0 && (!_t.TryGetCan(_inspectId, out var c) || c.Loc != CanLoc.Held || c.Holder != NetworkLocal)) CloseAll();

            if (Time.unscaledTime < _nextRefresh) return;
            _nextRefresh = Time.unscaledTime + 0.15f;
            RefreshInventory();
            if (_machine >= 0) RefreshMachine();
        }

        static bool PauseOpen => HollowHours.UI.PauseMenuEvents.IsOpen;

        void RefreshInventory()
        {
            ulong me = NetworkLocal;
            if (me == ulong.MaxValue || !_t.Ready) { _inv.gameObject.SetActive(false); return; }
            _t.HeldBy(me, _held);
            bool show = _held.Count > 0 && !_t.Finished;
            _inv.gameObject.SetActive(show);
            if (!show) return;
            var sb = new System.Text.StringBuilder();
            foreach (var c in _held) sb.Append(c.Id).Append(',');
            string sig = sb.ToString();
            if (sig == _invSig) return;
            _invSig = sig;
            for (int i = 0; i < _invCards.Count; i++)
            {
                var b = _invCards[i];
                b.gameObject.SetActive(i < _held.Count);
                if (i >= _held.Count) continue;
                var c = _held[i];
                string a = c.Kind == CanKind.Starter ? "最初の缶" : $"{c.Ord}本目";
                string e = c.Kind == CanKind.Starter ? "starter" : $"can #{c.Ord}";
                CardText(b, CanSprite(c), a, e, "", "");
            }
            GameHUD.Instance?.Hint("vd_read", "左上の缶をタップして、裏のラベルを読め", "Tap your can (top left) to read its back label");
        }

        void RefreshMachine()
        {
            if (_machine < 0 || !_t.Ready) return;
            var pz = _t.Puzzle;
            var md = VendingCatalog.Machines[_machine];
            int no = pz.MachineNumber[_machine];
            _panelHead.text = $"{no}番　{md.BrandJP}　<size=60%>{md.BrandEN} · No.{no}</size>";
            _panelSub.text = $"{VendingText.ColourJP[(int)md.Colour]}自販機 · 「{md.Emblem}」のマーク · {VendingText.RowJP[(int)md.Row]}　　" +
                             $"{VendingText.ColourEN[(int)md.Colour]} machine · {md.EmblemEN} mark · row {md.Row}　　所持金 COINS ¥{_t.Coins * 100}";
            bool busy = _t.MachineBusy(_machine);
            for (int k = 0; k < 4; k++)
            {
                var s = pz.Slots[_machine * 4 + k];
                bool afford = _t.Coins >= s.Price;
                var tempCol = s.Hot ? new Color(0.95f, 0.3f, 0.28f) : new Color(0.38f, 0.62f, 1f);
                string temp = s.Hot ? "あったか〜い HOT" : "つめた〜い COLD";
                Color frame = k == _selected ? new Color(HudKit.Accent.r, HudKit.Accent.g, HudKit.Accent.b, 0.9f) : new Color(0.1f, 0.1f, 0.12f, afford && !busy ? 0.85f : 0.45f);
                CardText(_cards[k], ProductSprite(s.Product.Id), $"{s.Product.Kanji}　{s.Product.NameJP}", $"{s.Product.NameEN} · 左から{k + 1}番目",
                         temp, $"¥{s.Price * 100}", tempCol, frame);
                _cards[k].interactable = !busy;
            }
            bool confirm = Time.unscaledTime < _confirmUntil;
            if (_selected >= 0)
            {
                var s = pz.Slots[_machine * 4 + _selected];
                HudKit.SetButtonText(_buy, confirm ? "本当に買う？" : $"買う ¥{s.Price * 100}", confirm ? "Tap again to buy" : "Buy");
            }
            else HudKit.SetButtonText(_buy, "買う", "Pick a drink");
            _buy.interactable = _selected >= 0 && !busy && _t.Coins >= pz.Slots[_machine * 4 + Mathf.Max(0, _selected)].Price;
            bool checkedR = _t.ReturnChecked(_machine);
            HudKit.SetButtonText(_ret, checkedR ? "確認済み" : "釣り銭口を確かめる", checkedR ? (_t.ReturnFound(_machine) ? "Coin taken" : "Empty") : "Check the coin return");
            _ret.interactable = !checkedR;
            _panelMsg.text = busy ? (_t.Leaking(_machine) ? "ガス漏れ — 離れろ！  GAS — step away!" : "取り出し口に商品があります  Take the can first")
                           : _selected >= 0 && _t.Coins < pz.Slots[_machine * 4 + _selected].Price ? "硬貨が足りない  Not enough coins" : "";
        }

        void RefreshInspect()
        {
            if (!_t.TryGetCan(_inspectId, out var c)) return;
            var pz = _t.Puzzle;
            _inspFront.sprite = CanSprite(c);
            var clue = _t.ClueOn(c);
            var sb = new System.Text.StringBuilder();
            if (c.Kind == CanKind.Starter)
            {
                _inspTitle.text = "最初の一本";
                _inspTitleEN.text = "The first one";
                int frags = pz.StarterFragments.Length;
                _inspNote.text = frags > 1 ? $"手がかりの一部（全{frags}枚）— 残りは仲間の缶に。  One part of {frags} — the rest is on your friends' cans." : "";
            }
            else if (clue != null)
            {
                _inspTitle.text = "次の一本";
                _inspTitleEN.text = $"The next one (can #{c.Ord + 1})";
                _inspNote.text = c.Ord + 1 == pz.N ? "これが最後の一本。  This is the last one." : "";
            }
            else
            {
                _inspTitle.text = "ご注文は以上です";
                _inspTitleEN.text = "That's the whole order";
                _inspNote.text = "";
            }
            if (clue != null)
            {
                foreach (var p in clue)
                {
                    sb.Append("・").Append(VendingText.JP(pz, p)).Append('\n');
                    sb.Append("<size=58%><color=#E8E6E1A6>　").Append(VendingText.EN(pz, p)).Append("</color></size>\n");
                }
                if (clue.Length > 1) sb.Append("<size=52%><color=#FFA83A>").Append("すべての条件に合う一本  ·  the one can that fits every line").Append("</color></size>");
            }
            _inspBody.text = sb.ToString();
            _inspStamp.text = _t.StampOf(c).ToString();
            var slot = _t.SlotOf(c);
            if (slot != null)
            {
                _inspReceipt.text = $"購入記録  RECEIPT\n{pz.MachineNumber[slot.Machine]}番の自販機 · machine No.{pz.MachineNumber[slot.Machine]}\n" +
                                    $"左から{slot.Pos + 1}番目 · {Ordinal(slot.Pos + 1)} from the left\n¥{slot.Price * 100} · {(slot.Hot ? "あったか〜い HOT" : "つめた〜い COLD")}\n{c.Ord}本目 · can #{c.Ord}";
            }
            else _inspReceipt.text = "購入記録なし\nno receipt\n\n底の数字も手がかりになる。\nThe number on the bottom may matter.";
            GameHUD.Instance?.Hint("vd_bottom", "缶の底の数字も覚えておけ", "Remember the number on the bottom too");
        }

        static string Ordinal(int n) => n == 1 ? "1st" : n == 2 ? "2nd" : n == 3 ? "3rd" : n + "th";
    }
}
