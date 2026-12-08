using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HollowHours.Game
{
    /// <summary>
    /// Text that is TextMeshPro when the project's TMP fonts (player owner's Noto Sans/Serif JP) are available,
    /// otherwise a legacy uGUI Text with an OS font (Japanese glyphs from the system) so the HUD always renders.
    /// </summary>
    public sealed class HText
    {
        public readonly GameObject gameObject;
        public readonly RectTransform rect;
        readonly TMP_Text _tmp;
        readonly Text _ui;
        string _text = "";

        public HText(GameObject go, TMP_Text tmp, Text ui) { gameObject = go; rect = (RectTransform)go.transform; _tmp = tmp; _ui = ui; }

        public string text
        {
            get => _text;
            set
            {
                value ??= "";
                if (value == _text) return;
                _text = value;
                if (_tmp != null) _tmp.text = value; else if (_ui != null) _ui.text = value;
            }
        }

        public Color color
        {
            get => _tmp != null ? _tmp.color : _ui.color;
            set { if (_tmp != null) _tmp.color = value; else if (_ui != null) _ui.color = value; }
        }

        public float alpha { set { var c = color; c.a = value; color = c; } }
        public void SetActive(bool on) { if (gameObject.activeSelf != on) gameObject.SetActive(on); }
        public Graphic graphic => _tmp != null ? (Graphic)_tmp : _ui;
    }

    public static class HudKit
    {
        // docs/ARCHITECTURE.md "Look & UI style"
        public static readonly Color Ink = new Color32(0xE8, 0xE6, 0xE1, 0xFF);
        public static readonly Color InkDim = new Color32(0xE8, 0xE6, 0xE1, 0xA6);
        public static readonly Color Accent = new Color32(0xC8, 0x28, 0x3A, 0xFF);
        public static readonly Color Veil = new Color(0f, 0f, 0f, 0.55f);
        public static readonly Color Lcd = new Color32(0xFF, 0xA8, 0x3A, 0xFF);
        public static readonly Color LcdBack = new Color(0.02f, 0.02f, 0.02f, 0.72f);
        public static readonly Vector2 Reference = new Vector2(2424, 1080);

        /// <summary>Assigned by SystemsRoot from the Systems prefab (player owner's TMP font assets, when built).</summary>
        public static TMP_FontAsset Sans, Serif;

        static Font _legacySans, _legacySerif, _legacyMono;
        static bool? _tmpOk;

        static bool TmpOk
        {
            get
            {
                if (_tmpOk == null) _tmpOk = Sans != null && Resources.Load<TMP_Settings>("TMP Settings") != null;
                return _tmpOk.Value;
            }
        }

        public static void ResetFontCache() => _tmpOk = null;

        static Font OsFont(ref Font cache, string[] names)
        {
            if (cache != null) return cache;
            try { cache = Font.CreateDynamicFontFromOSFont(names, 48); } catch { cache = null; }
            if (cache == null) cache = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            return cache;
        }

        static Font LegacySans => OsFont(ref _legacySans, new[] { "Yu Gothic UI", "Meiryo UI", "Meiryo", "Noto Sans CJK JP", "Noto Sans JP", "Noto Sans CJK", "MS Gothic", "Droid Sans Fallback", "Roboto", "Arial" });
        static Font LegacySerif => OsFont(ref _legacySerif, new[] { "Yu Mincho", "Noto Serif CJK JP", "Noto Serif JP", "MS Mincho", "Noto Serif", "Times New Roman" });
        static Font LegacyMono => OsFont(ref _legacyMono, new[] { "Consolas", "Cascadia Mono", "DejaVu Sans Mono", "Droid Sans Mono", "Courier New" });

        public enum Face { Sans, Serif, Mono }

        public static Canvas MakeCanvas(Transform parent, string name, int sortOrder)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            go.layer = 5; // UI
            var c = go.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = sortOrder;
            var s = go.AddComponent<CanvasScaler>();
            s.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            s.referenceResolution = Reference;
            s.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            s.matchWidthOrHeight = 1f;
            go.AddComponent<GraphicRaycaster>();
            return c;
        }

        public static RectTransform Rect(Transform parent, string name, Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            var r = (RectTransform)go.transform;
            r.SetParent(parent, false);
            r.anchorMin = aMin; r.anchorMax = aMax; r.pivot = pivot;
            r.anchoredPosition = pos; r.sizeDelta = size;
            return r;
        }

        public static RectTransform Fill(Transform parent, string name)
        {
            var r = Rect(parent, name, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            return r;
        }

        public static HText Text(Transform parent, string name, float size, TextAnchor align, Face face = Face.Sans, Color? color = null)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            go.transform.SetParent(parent, false);
            TMP_Text tmp = null; Text ui = null;
            if (TmpOk && face != Face.Mono)
            {
                var t = go.AddComponent<TextMeshProUGUI>();
                t.font = face == Face.Serif && Serif != null ? Serif : Sans;
                t.fontSize = size;
                t.alignment = Map(align);
                t.textWrappingMode = TextWrappingModes.Normal;
                t.overflowMode = TextOverflowModes.Overflow;
                t.raycastTarget = false;
                t.color = color ?? Ink;
                tmp = t;
            }
            else
            {
                var t = go.AddComponent<Text>();
                t.font = face == Face.Serif ? LegacySerif : face == Face.Mono ? LegacyMono : LegacySans;
                t.fontSize = Mathf.RoundToInt(size);
                t.alignment = align;
                t.horizontalOverflow = HorizontalWrapMode.Wrap;
                t.verticalOverflow = VerticalWrapMode.Overflow;
                t.raycastTarget = false;
                t.supportRichText = true;
                t.color = color ?? Ink;
                ui = t;
            }
            return new HText(go, tmp, ui);
        }

        static TextAlignmentOptions Map(TextAnchor a)
        {
            switch (a)
            {
                case TextAnchor.UpperLeft: return TextAlignmentOptions.TopLeft;
                case TextAnchor.UpperCenter: return TextAlignmentOptions.Top;
                case TextAnchor.UpperRight: return TextAlignmentOptions.TopRight;
                case TextAnchor.MiddleLeft: return TextAlignmentOptions.Left;
                case TextAnchor.MiddleCenter: return TextAlignmentOptions.Center;
                case TextAnchor.MiddleRight: return TextAlignmentOptions.Right;
                case TextAnchor.LowerLeft: return TextAlignmentOptions.BottomLeft;
                case TextAnchor.LowerCenter: return TextAlignmentOptions.Bottom;
                default: return TextAlignmentOptions.BottomRight;
            }
        }

        public static Image Image(Transform parent, string name, Color c, Sprite sprite = null)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            go.transform.SetParent(parent, false);
            var i = go.AddComponent<Image>();
            i.color = c;
            i.sprite = sprite;
            i.raycastTarget = false;
            return i;
        }

        /// <summary>Thin rule line.</summary>
        public static Image Rule(Transform parent, string name, Vector2 aMin, Vector2 aMax, Vector2 pos, Vector2 size, Color? c = null)
        {
            var r = Rect(parent, name, aMin, aMax, new Vector2(0.5f, 0.5f), pos, size);
            var i = r.gameObject.AddComponent<Image>();
            i.color = c ?? new Color(Ink.r, Ink.g, Ink.b, 0.35f);
            i.raycastTarget = false;
            return i;
        }

        /// <summary>Quiet button: transparent black plate, thin border feel, JP line over EN line.</summary>
        public static Button Button(Transform parent, string name, string jp, string en, Action onClick, Vector2 size, bool accent = false)
        {
            var r = Rect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, size);
            var img = r.gameObject.AddComponent<Image>();
            img.sprite = RoundedSprite;
            img.type = UnityEngine.UI.Image.Type.Sliced;
            img.color = accent ? new Color(Accent.r, Accent.g, Accent.b, 0.85f) : new Color(0.05f, 0.05f, 0.06f, 0.62f);
            var b = r.gameObject.AddComponent<Button>();
            var cb = b.colors;
            cb.normalColor = Color.white; cb.highlightedColor = new Color(1.1f, 1.1f, 1.1f, 1f);
            cb.pressedColor = new Color(0.75f, 0.75f, 0.75f, 1f); cb.disabledColor = new Color(1f, 1f, 1f, 0.35f);
            cb.fadeDuration = 0.08f;
            b.colors = cb;
            if (onClick != null) b.onClick.AddListener(() => onClick());
            bool two = !string.IsNullOrEmpty(jp) && !string.IsNullOrEmpty(en);
            if (two)
            {
                var tj = Text(r, "JP", Mathf.Min(26, size.y * 0.30f), TextAnchor.LowerCenter, Face.Sans, InkDim);
                Stretch(tj.rect, new Vector2(0, 0.52f), new Vector2(1, 1), new Vector2(8, 0), new Vector2(-8, -4));
                var te = Text(r, "EN", Mathf.Min(34, size.y * 0.36f), TextAnchor.UpperCenter, Face.Sans, Ink);
                Stretch(te.rect, new Vector2(0, 0), new Vector2(1, 0.52f), new Vector2(8, 4), new Vector2(-8, 0));
            }
            else
            {
                var t = Text(r, "Label", Mathf.Min(34, size.y * 0.42f), TextAnchor.MiddleCenter, Face.Sans, Ink);
                Stretch(t.rect, Vector2.zero, Vector2.one, new Vector2(8, 0), new Vector2(-8, 0));
                t.text = string.IsNullOrEmpty(en) ? jp : en;
            }
            if (two) SetButtonText(b, jp, en);
            return b;
        }

        public static void SetButtonText(Button b, string jp, string en)
        {
            foreach (var g in b.GetComponentsInChildren<Graphic>(true))
            {
                if (g.gameObject == b.gameObject) continue;
                string v = g.name == "JP" ? jp : g.name == "EN" ? en : (string.IsNullOrEmpty(en) ? jp : en);
                if (g is TMP_Text t) t.text = v; else if (g is Text u) u.text = v;
            }
        }

        public static void Stretch(RectTransform r, Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
        {
            r.anchorMin = aMin; r.anchorMax = aMax; r.offsetMin = offMin; r.offsetMax = offMax;
        }

        static Sprite _rounded, _vignette, _gradient, _diamond;

        /// <summary>9-sliced rounded rectangle (radius 12 px).</summary>
        public static Sprite RoundedSprite
        {
            get
            {
                if (_rounded != null) return _rounded;
                const int n = 48, rad = 14;
                var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float dx = Mathf.Max(0, Mathf.Max(rad - x - 0.5f, x + 0.5f - (n - rad)));
                        float dy = Mathf.Max(0, Mathf.Max(rad - y - 0.5f, y + 0.5f - (n - rad)));
                        float d = Mathf.Sqrt(dx * dx + dy * dy);
                        byte a = (byte)(Mathf.Clamp01(rad - d + 0.5f) * 255);
                        px[y * n + x] = new Color32(255, 255, 255, a);
                    }
                tex.SetPixels32(px); tex.Apply(false, true);
                _rounded = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(rad, rad, rad, rad));
                return _rounded;
            }
        }

        /// <summary>Radial vignette (transparent centre, opaque edges).</summary>
        public static Sprite VignetteSprite
        {
            get
            {
                if (_vignette != null) return _vignette;
                const int n = 128;
                var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float u = (x + 0.5f) / n * 2f - 1f, v = (y + 0.5f) / n * 2f - 1f;
                        float d = Mathf.Sqrt(u * u * 0.8f + v * v);
                        float a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1.35f, d));
                        px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255));
                    }
                tex.SetPixels32(px); tex.Apply(false, true);
                _vignette = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
                return _vignette;
            }
        }

        /// <summary>Vertical gradient: opaque at the bottom, transparent at the top (subtitle band).</summary>
        public static Sprite GradientSprite
        {
            get
            {
                if (_gradient != null) return _gradient;
                const int n = 64;
                var tex = new Texture2D(2, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < n; y++)
                {
                    float a = Mathf.SmoothStep(1f, 0f, y / (n - 1f));
                    tex.SetPixel(0, y, new Color(1, 1, 1, a)); tex.SetPixel(1, y, new Color(1, 1, 1, a));
                }
                tex.Apply(false, true);
                _gradient = Sprite.Create(tex, new Rect(0, 0, 2, n), new Vector2(0.5f, 0.5f));
                return _gradient;
            }
        }

        public static Sprite DiamondSprite
        {
            get
            {
                if (_diamond != null) return _diamond;
                const int n = 64;
                var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float d = Mathf.Abs(x + 0.5f - n / 2f) + Mathf.Abs(y + 0.5f - n / 2f);
                        float outer = Mathf.Clamp01(n / 2f - 2 - d), inner = Mathf.Clamp01(d - (n / 2f - 8));
                        tex.SetPixel(x, y, new Color(1, 1, 1, Mathf.Min(outer, inner)));
                    }
                tex.Apply(false, true);
                _diamond = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
                return _diamond;
            }
        }

        /// <summary>Horizontal progress bar: returns the fill image (set fillAmount).</summary>
        public static Image Bar(Transform parent, string name, Vector2 pos, Vector2 size, Color fill)
        {
            var r = Rect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, size);
            var back = r.gameObject.AddComponent<Image>();
            back.color = new Color(1, 1, 1, 0.12f); back.raycastTarget = false;
            var f = Image(r, "Fill", fill);
            Stretch(f.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            f.type = UnityEngine.UI.Image.Type.Filled;
            f.fillMethod = UnityEngine.UI.Image.FillMethod.Horizontal;
            f.sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            f.fillAmount = 0f;
            return f;
        }
    }
}
