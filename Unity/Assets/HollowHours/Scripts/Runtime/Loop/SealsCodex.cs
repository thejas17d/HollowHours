using System.Collections.Generic;
using HollowHours.Core;
using HollowHours.Game;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.Loop
{
    /// <summary>
    /// 印 / SEALS — the codex (GAME_DESIGN §2 "Seals"): the four Houses × ranks I–X. Each cell is
    ///   collected (filled in the House colour, with the trial's name), open (unlocked by the story but not yet cleared),
    ///   locked (a trial exists but its chapter hasn't opened: "?" and the chapter it belongs to) or unknown (no trial yet).
    /// Beside it: the story chapters that have trials, with their state. Opened from the Title (印 / Seals) and from the pause
    /// menu. Local save only — your own Seals. The whole sheet is laid out at 2200×940 and scaled to fit the safe area.
    /// </summary>
    public class SealsCodex : MonoBehaviour
    {
        static SealsCodex _open;

        public static void Open()
        {
            if (_open != null) return;
            var go = new GameObject("SealsCodex");
            DontDestroyOnLoad(go);
            _open = go.AddComponent<SealsCodex>();
        }

        public static bool IsOpen => _open != null;

        public static void Close()
        {
            if (_open != null) Destroy(_open.gameObject);
            _open = null;
        }

        void OnDestroy() { if (_open == this) _open = null; }

        CanvasGroup _group;
        RectTransform _safe, _sheet;
        float _t;
        const float SheetW = 2200f, SheetH = 940f;

        void Awake() => Build();

        void Update()
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            var pad = UnityEngine.InputSystem.Gamepad.current;
            if ((kb != null && kb.escapeKey.wasPressedThisFrame) || (pad != null && pad.buttonEast.wasPressedThisFrame)) Close();
            _t += Time.unscaledDeltaTime;
            if (_group != null) _group.alpha = HudKit.EaseOut(_t / 0.3f);
            if (_safe != null && _sheet != null)
            {
                var size = _safe.rect.size;
                float k = Mathf.Min(1f, (size.x - 40f) / SheetW, (size.y - 20f) / SheetH);
                _sheet.localScale = new Vector3(k, k, 1f);
                _sheet.anchoredPosition = new Vector2(0f, -12f * (1f - HudKit.EaseOut(_t / 0.4f)));
            }
        }

        void Build()
        {
            var canvas = HudKit.MakeCanvas(transform, "CodexCanvas", 70);
            var root = (RectTransform)canvas.transform;
            _group = canvas.gameObject.AddComponent<CanvasGroup>(); _group.alpha = 0f;
            var veil = HudKit.Image(root, "Veil", new Color(0.015f, 0.015f, 0.02f, 0.97f));
            HudKit.Stretch(veil.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            veil.raycastTarget = true;
            _safe = HudKit.Fill(root, "Safe");
            _safe.gameObject.AddComponent<HollowHours.UI.SafeAreaFitter>().extraInset = new Vector2(30, 20);
            _sheet = HudKit.Rect(_safe, "Sheet", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(SheetW, SheetH));
            var sheet = _sheet;

            var seals = new HashSet<string>(SaveSystem.Data.seals);
            var all = TrialRegistry.All;

            var head = HudKit.Text(sheet, "Head", 72, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Pin(head.rect, new Vector2(0, 0), new Vector2(200, 96)); head.text = "印";
            var en = HudKit.Caps(sheet, "HeadEN", 26, TextAnchor.UpperLeft, HudKit.InkDim, 40f);
            Pin(en.rect, new Vector2(96, -30), new Vector2(600, 36)); en.text = "Seals";
            HudKit.Rule(sheet, "Rule", new Vector2(0, 1), new Vector2(0, 1), new Vector2(4, -104), new Vector2(56, 3), HudKit.Accent);

            int got = 0;
            foreach (var d in all) if (d != null && seals.Contains(d.Id)) got++;
            var stats = HudKit.Text(sheet, "Stats", 26, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.Ink);
            Pin(stats.rect, new Vector2(400, -14), new Vector2(1500, 80));
            var s = SaveSystem.Data;
            stats.text = $"集めた印 <b>{got}</b> / {all.Count}    {s.worldDay}日目    越えた試練 {s.trialsCleared}    失われたサバイバー {s.survivorsLost}\n" +
                         $"<size=84%><color=#E8E6E1B4>Seals {got} of {all.Count} known  ·  Day {s.worldDay}  ·  {s.trialsCleared} trials cleared  ·  {s.survivorsLost} survivors lost</color></size>";

            // grid: rows = Houses, columns = ranks I..X
            const float x0 = 200f, y0 = -150f, cw = 136f, ch = 168f;
            var houses = new[] { House.Iron, House.Glass, House.Thread, House.Masks };
            for (int c = 1; c <= 10; c++)
            {
                var t = HudKit.Text(sheet, "Rank" + c, 24, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.InkDim);
                Pin(t.rect, new Vector2(x0 + (c - 1) * cw, y0), new Vector2(cw, 36)); t.text = HouseInfo.Roman(c);
            }
            for (int h = 0; h < houses.Length; h++)
            {
                var house = houses[h];
                var col = HouseInfo.Colour(house);
                float y = y0 - 44 - h * ch;
                var hl = HudKit.Text(sheet, "House" + h, 48, TextAnchor.UpperLeft, HudKit.Face.Serif, col);
                Pin(hl.rect, new Vector2(0, y - 18), new Vector2(190, 64)); hl.text = HouseInfo.JP(house);
                var hs = HudKit.Text(sheet, "HouseEN" + h, 20, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
                Pin(hs.rect, new Vector2(2, y - 84), new Vector2(190, 60));
                hs.text = $"{HouseInfo.EN(house).ToUpperInvariant()}\n<size=90%>{HouseInfo.ThemeEN(house)}</size>";
                for (int rank = 1; rank <= 10; rank++)
                {
                    TrialDefinition def = null;
                    foreach (var d in all) if (d != null && d.House == house && d.Rank == rank) { def = d; break; }
                    Cell(sheet, new Vector2(x0 + (rank - 1) * cw + 5, y - 4), new Vector2(cw - 10, ch - 12), def, col, seals);
                }
            }

            // chapters (right column)
            float cx = x0 + 10 * cw + 60;
            float colW = SheetW - cx;
            var chHead = HudKit.Text(sheet, "ChHead", 36, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Pin(chHead.rect, new Vector2(cx, y0 + 6), new Vector2(colW, 50)); chHead.text = "物語  <size=60%><color=#E8E6E1B4>STORY</color></size>";
            int current = Progression.CurrentChapter(seals);
            float cy = y0 - 56;
            foreach (var chap in Progression.Chapters)
            {
                var defs = new List<TrialDefinition>();
                foreach (var d in all) if (d != null && d.StoryPath && Progression.ChapterOf(d) == chap.Number) defs.Add(d);
                if (defs.Count == 0) continue;
                if (cy < -SheetH + 200f) break;
                bool done = true; foreach (var d in defs) if (!seals.Contains(d.Id)) done = false;
                bool open = defs.Exists(d => Progression.IsUnlocked(d, seals));
                string state = done ? "済  Done" : chap.Number == current ? $"<color={HudKit.AccentHex}>今  Current</color>" : open ? "開  Open" : "閉  Locked";
                var names = new List<string>();
                foreach (var d in defs) names.Add(open || done ? $"{HouseInfo.JP(d.House)}{HouseInfo.Roman(d.Rank)} 「{d.TitleJP}」" : "？");
                var t = HudKit.Text(sheet, "Ch" + chap.Number, 26, TextAnchor.UpperLeft, HudKit.Face.Sans, open || done ? HudKit.Ink : HudKit.InkDim);
                Pin(t.rect, new Vector2(cx, cy), new Vector2(colW, 96));
                if (t.tmp != null) t.tmp.textWrappingMode = TMPro.TextWrappingModes.Normal;
                t.text = $"第{chap.Number}章  {chap.TitleJP}   <size=80%><color=#E8E6E1B4>{state}</color></size>\n" +
                         $"<size=80%><color=#E8E6E1B4>{chap.TitleEN}  ·  {string.Join("  ", names)}</color></size>";
                cy -= 104;
            }

            var close = HudKit.Button(sheet, "Close", "閉じる", "Close", Close, new Vector2(320, 104));
            var cr = (RectTransform)close.transform;
            cr.anchorMin = cr.anchorMax = new Vector2(1, 0); cr.pivot = new Vector2(1, 0); cr.anchoredPosition = new Vector2(0, 0);
            // legend
            var legend = HudKit.Text(sheet, "Legend", 22, TextAnchor.LowerLeft, HudKit.Face.Sans, HudKit.InkDim);
            Pin(legend.rect, new Vector2(x0, -SheetH + 60), new Vector2(1400, 40));
            legend.text = "■ 印あり Collected    □ 開いている Open    ？ まだ閉じている Locked    · 未知 Unknown";
        }

        static void Pin(RectTransform r, Vector2 pos, Vector2 size)
        {
            r.anchorMin = r.anchorMax = new Vector2(0, 1); r.pivot = new Vector2(0, 1);
            r.anchoredPosition = pos; r.sizeDelta = size;
        }

        static void Cell(RectTransform root, Vector2 pos, Vector2 size, TrialDefinition def, Color col, HashSet<string> seals)
        {
            var r = HudKit.Rect(root, "Cell", new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), pos, size);
            var img = r.gameObject.AddComponent<Image>();
            img.sprite = HudKit.RoundedSprite; img.type = Image.Type.Sliced; img.raycastTarget = false;
            var t = HudKit.Text(r, "T", 22, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.Ink);
            HudKit.Stretch(t.rect, Vector2.zero, Vector2.one, new Vector2(6, 6), new Vector2(-6, -6));
            if (t.tmp != null) { t.tmp.textWrappingMode = TMPro.TextWrappingModes.Normal; t.tmp.overflowMode = TMPro.TextOverflowModes.Ellipsis; }
            if (def == null)
            {
                img.color = new Color(1, 1, 1, 0.035f);
                t.text = "<color=#E8E6E133>·</color>";
                return;
            }
            bool have = seals.Contains(def.Id);
            bool open = Progression.IsUnlocked(def, seals);
            if (have)
            {
                img.color = new Color(col.r, col.g, col.b, 0.88f);
                t.color = new Color(0.06f, 0.05f, 0.05f);
                t.text = $"<size=30>{def.TitleJP}</size>\n<size=17>{def.TitleEN}</size>";
            }
            else if (open)
            {
                img.color = new Color(col.r, col.g, col.b, 0.16f);
                var edge = HudKit.Image(r, "Edge", new Color(col.r, col.g, col.b, 0.7f), HudKit.EdgeSprite);
                HudKit.Stretch(edge.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
                edge.transform.SetAsFirstSibling();
                t.text = $"<size=27>{def.TitleJP}</size>\n<size=17>{def.TitleEN}</size>\n<size=16><color=#E8E6E1B4>未獲得 Open</color></size>";
            }
            else
            {
                img.color = new Color(1, 1, 1, 0.06f);
                t.color = HudKit.InkDim;
                t.text = $"<size=40>？</size>\n<size=17>第{Progression.ChapterOf(def)}章  Ch. {Progression.ChapterOf(def)}</size>";
            }
        }
    }
}
