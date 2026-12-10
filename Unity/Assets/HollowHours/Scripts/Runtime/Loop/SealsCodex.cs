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
    /// menu (LoopHUD). Local save only — your own Seals.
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

        void Awake() => Build();

        void Update()
        {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame) Close();
        }

        void Build()
        {
            var canvas = HudKit.MakeCanvas(transform, "CodexCanvas", 70);
            var root = (RectTransform)canvas.transform;
            var veil = HudKit.Image(root, "Veil", new Color(0.015f, 0.015f, 0.02f, 0.97f));
            HudKit.Stretch(veil.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            veil.raycastTarget = true;

            var seals = new HashSet<string>(SaveSystem.Data.seals);
            var all = TrialRegistry.All;

            var head = HudKit.Text(root, "Head", 64, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Pin(head.rect, new Vector2(120, -60), new Vector2(900, 90)); head.text = "印";
            var en = HudKit.Text(root, "HeadEN", 22, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Pin(en.rect, new Vector2(200, -84), new Vector2(900, 34)); en.text = "S E A L S";
            HudKit.Rule(root, "Rule", new Vector2(0, 1), new Vector2(0, 1), new Vector2(160, -160), new Vector2(80, 3), HudKit.Accent);

            int got = 0;
            foreach (var d in all) if (d != null && seals.Contains(d.Id)) got++;
            var stats = HudKit.Text(root, "Stats", 21, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
            Pin(stats.rect, new Vector2(120, -180), new Vector2(1500, 34));
            var s = SaveSystem.Data;
            stats.text = $"集めた印 {got}/{all.Count}  ·  Seals {got} of {all.Count} known   ·   {s.worldDay}日目 Day {s.worldDay}   ·   クリア {s.trialsCleared} cleared   ·   失われたサバイバー {s.survivorsLost} survivors lost";

            // grid: rows = Houses, columns = ranks I..X
            const float x0 = 300f, y0 = -270f, cw = 152f, ch = 150f;
            var houses = new[] { House.Iron, House.Glass, House.Thread, House.Masks };
            for (int c = 1; c <= 10; c++)
            {
                var t = HudKit.Text(root, "Rank" + c, 22, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.InkDim);
                Pin(t.rect, new Vector2(x0 + (c - 1) * cw, y0), new Vector2(cw, 36)); t.text = HouseInfo.Roman(c);
            }
            for (int h = 0; h < houses.Length; h++)
            {
                var house = houses[h];
                var col = HouseInfo.Colour(house);
                float y = y0 - 44 - h * ch;
                var hl = HudKit.Text(root, "House" + h, 44, TextAnchor.UpperLeft, HudKit.Face.Serif, col);
                Pin(hl.rect, new Vector2(120, y - 18), new Vector2(170, 60)); hl.text = HouseInfo.JP(house);
                var hs = HudKit.Text(root, "HouseEN" + h, 17, TextAnchor.UpperLeft, HudKit.Face.Sans, HudKit.InkDim);
                Pin(hs.rect, new Vector2(120, y - 76), new Vector2(170, 50)); hs.text = $"{HouseInfo.EN(house).ToUpperInvariant()}\n<size=15>{HouseInfo.ThemeEN(house)}</size>";
                for (int rank = 1; rank <= 10; rank++)
                {
                    TrialDefinition def = null;
                    foreach (var d in all) if (d != null && d.House == house && d.Rank == rank) { def = d; break; }
                    Cell(root, new Vector2(x0 + (rank - 1) * cw + 6, y - 6), new Vector2(cw - 12, ch - 14), def, col, seals);
                }
            }

            // chapters (right column)
            float cx = x0 + 10 * cw + 60;
            var chHead = HudKit.Text(root, "ChHead", 30, TextAnchor.UpperLeft, HudKit.Face.Serif, HudKit.Ink);
            Pin(chHead.rect, new Vector2(cx, y0 + 6), new Vector2(560, 44)); chHead.text = "物語  <size=18>STORY</size>";
            int current = Progression.CurrentChapter(seals);
            float cy = y0 - 50;
            foreach (var chap in Progression.Chapters)
            {
                var defs = new List<TrialDefinition>();
                foreach (var d in all) if (d != null && d.StoryPath && Progression.ChapterOf(d) == chap.Number) defs.Add(d);
                if (defs.Count == 0) continue;
                bool done = true; foreach (var d in defs) if (!seals.Contains(d.Id)) done = false;
                bool open = defs.Exists(d => Progression.IsUnlocked(d, seals));
                string state = done ? "<color=#E8E6E1>済 done</color>" : chap.Number == current ? "<color=#C8283A>今 current</color>" : open ? "開 open" : "閉 locked";
                var names = new List<string>();
                foreach (var d in defs) names.Add(open || done ? $"{HouseInfo.JP(d.House)}{HouseInfo.Roman(d.Rank)} {d.TitleJP}" : "？");
                var t = HudKit.Text(root, "Ch" + chap.Number, 21, TextAnchor.UpperLeft, HudKit.Face.Sans, open || done ? HudKit.Ink : HudKit.InkDim);
                Pin(t.rect, new Vector2(cx, cy), new Vector2(560, 74));
                t.text = $"第{chap.Number}章  {chap.TitleJP}  <size=16>{chap.TitleEN}</size>   {state}\n<size=17>{string.Join("  ·  ", names)}</size>";
                cy -= 80;
            }

            var close = HudKit.Button(root, "Close", "閉じる", "Close", Close, new Vector2(300, 92));
            var cr = (RectTransform)close.transform;
            cr.anchorMin = cr.anchorMax = new Vector2(1, 0); cr.pivot = new Vector2(1, 0); cr.anchoredPosition = new Vector2(-90, 50);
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
            var t = HudKit.Text(r, "T", 20, TextAnchor.MiddleCenter, HudKit.Face.Serif, HudKit.Ink);
            HudKit.Stretch(t.rect, Vector2.zero, Vector2.one, new Vector2(6, 6), new Vector2(-6, -6));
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
                img.color = new Color(col.r, col.g, col.b, 0.85f);
                t.color = new Color(0.06f, 0.05f, 0.05f);
                t.text = $"<size=34>{def.TitleJP}</size>\n<size=15>{def.TitleEN}</size>";
            }
            else if (open)
            {
                img.color = new Color(col.r, col.g, col.b, 0.16f);
                t.text = $"<size=28>{def.TitleJP}</size>\n<size=15>{def.TitleEN}</size>\n<size=13><color=#E8E6E1A6>未獲得 not yet</color></size>";
            }
            else
            {
                img.color = new Color(1, 1, 1, 0.06f);
                t.color = HudKit.InkDim;
                t.text = $"<size=40>？</size>\n<size=14>第{Progression.ChapterOf(def)}章 Ch. {Progression.ChapterOf(def)}</size>";
            }
        }
    }
}
