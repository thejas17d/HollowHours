using System;
using System.Collections.Generic;
using HollowHours.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HollowHours.Game
{
    /// <summary>
    /// Text that is TextMeshPro when the project's TMP fonts (Noto Sans/Serif JP) are available,
    /// otherwise a legacy uGUI Text with an OS font (Japanese glyphs from the system) so the HUD always renders.
    /// Mono text is TMP with fixed-advance digits (&lt;mspace&gt;), so timers don't jitter.
    /// </summary>
    public sealed class HText
    {
        public readonly GameObject gameObject;
        public readonly RectTransform rect;
        readonly TMP_Text _tmp;
        readonly Text _ui;
        readonly bool _mono;
        string _text = "";
        float _baseSize, _scale = 1f;

        public HText(GameObject go, TMP_Text tmp, Text ui) : this(go, tmp, ui, false) { }
        public HText(GameObject go, TMP_Text tmp, Text ui, bool mono)
        {
            gameObject = go; rect = (RectTransform)go.transform; _tmp = tmp; _ui = ui; _mono = mono;
            _baseSize = tmp != null ? tmp.fontSize : ui != null ? ui.fontSize : 24f;
        }

        public string text
        {
            get => _text;
            set
            {
                value ??= "";
                if (value == _text) return;
                _text = value;
                if (_tmp != null) _tmp.text = _mono && value.Length > 0 ? "<mspace=0.6em>" + value : value;
                else if (_ui != null) _ui.text = value;
            }
        }

        public Color color
        {
            get => _tmp != null ? _tmp.color : _ui.color;
            set { if (_tmp != null) _tmp.color = value; else if (_ui != null) _ui.color = value; }
        }

        public float alpha { get => color.a; set { var c = color; c.a = value; color = c; } }
        public void SetActive(bool on) { if (gameObject.activeSelf != on) gameObject.SetActive(on); }
        public Graphic graphic => _tmp != null ? (Graphic)_tmp : _ui;
        public TMP_Text tmp => _tmp;

        /// <summary>Font size before any text-size setting is applied.</summary>
        public float size
        {
            get => _baseSize;
            set { _baseSize = value; ApplySize(); }
        }
        /// <summary>Accessibility text scale (UIPrefs.TextScale) for this label.</summary>
        public void SetScale(float s) { if (Mathf.Approximately(s, _scale)) return; _scale = s; ApplySize(); }
        void ApplySize()
        {
            float s = _baseSize * _scale;
            if (_tmp != null) _tmp.fontSize = s; else if (_ui != null) _ui.fontSize = Mathf.RoundToInt(s);
        }
        /// <summary>Letter spacing (TMP em/100 units; ignored for the OS-font fallback).</summary>
        public float tracking { set { if (_tmp != null) _tmp.characterSpacing = value; } }
        public void SetStyle(FontStyles s) { if (_tmp != null) _tmp.fontStyle = s; }
        /// <summary>Soft dark underlay so the label stays legible over neon / white signage (world-overlaid HUD text only).</summary>
        public HText Shadow()
        {
            if (_tmp != null && _tmp.font != null) { var m = HudKit.ShadowMaterial(_tmp.font); if (m != null) _tmp.fontSharedMaterial = m; }
            else if (_ui != null && _ui.GetComponent<UnityEngine.UI.Shadow>() == null)
            {
                var sh = _ui.gameObject.AddComponent<UnityEngine.UI.Shadow>(); sh.effectColor = new Color(0, 0, 0, 0.75f); sh.effectDistance = new Vector2(1.5f, -2f);
            }
            return this;
        }
        public Vector2 Preferred(float maxWidth = 0f)
        {
            if (_tmp != null) return maxWidth > 0 ? _tmp.GetPreferredValues(_tmp.text, maxWidth, 0) : _tmp.GetPreferredValues(_tmp.text);
            return _ui != null ? new Vector2(_ui.preferredWidth, _ui.preferredHeight) : Vector2.zero;
        }
    }

    /// <summary>
    /// Shared look for every code-built screen (docs/ARCHITECTURE.md "Look & UI style", docs/UX.md "Visual system"):
    /// off-white ink on transparent black, thin rules, one accent red for danger / Grace, Noto Sans JP + Noto Serif JP.
    /// Sizes are reference pixels on a 1080-high canvas (= device pixels on the Pixel 10a; 1 sp ≈ 2.6 px).
    /// </summary>
    public static class HudKit
    {
        // ---------------------------------------------------------------- palette
        public static readonly Color Ink = new Color32(0xE8, 0xE6, 0xE1, 0xFF);
        public static readonly Color InkDim = new Color32(0xE8, 0xE6, 0xE1, 0xB4);
        /// <summary>Tertiary text, hairlines, placeholders.</summary>
        public static readonly Color InkFaint = new Color32(0xE8, 0xE6, 0xE1, 0x70);
        static readonly Color AccentRed = new Color32(0xC8, 0x28, 0x3A, 0xFF);
        static readonly Color AccentAssist = new Color32(0xFF, 0x6B, 0x3D, 0xFF);
        /// <summary>Danger / Grace accent. With colour assist on, a brighter vermilion (still reads on dark, distinct for red-weak vision).</summary>
        public static Color Accent => UIPrefs.ColourAssist ? AccentAssist : AccentRed;
        /// <summary>Accent as a rich-text hex ("#C8283A").</summary>
        public static string AccentHex => UIPrefs.ColourAssist ? "#FF6B3D" : "#C8283A";
        /// <summary>Quiet cool tone for the Shade / spectator / informational states.</summary>
        public static readonly Color Calm = new Color32(0x9F, 0xB8, 0xC9, 0xFF);
        public static readonly Color Veil = new Color(0f, 0f, 0f, 0.55f);
        public static readonly Color Plate = new Color(0.035f, 0.035f, 0.045f, 0.78f);
        public static readonly Color Lcd = new Color32(0xFF, 0xA8, 0x3A, 0xFF);
        public static readonly Color LcdBack = new Color(0.02f, 0.02f, 0.02f, 0.62f);
        public static readonly Vector2 Reference = new Vector2(2424, 1080);

        // ---------------------------------------------------------------- type scale (reference px)
        public const float SizeCaption = 22f, SizeLabel = 26f, SizeBody = 30f, SizeBodyL = 36f, SizeTitle = 56f, SizeDisplay = 104f;

        /// <summary>Assigned by SystemsRoot from the Systems prefab (TMP font assets, when built).</summary>
        public static TMP_FontAsset Sans, Serif;

        static Font _legacySans, _legacySerif, _legacyMono;
        static bool? _tmpOk;

        static bool TmpOk
        {
            get
            {
                if (_tmpOk == null)
                {
                    if (Sans == null && UITheme.Current != null) { Sans = UITheme.Current.sans; Serif = UITheme.Current.serif; }
                    _tmpOk = Sans != null && Resources.Load<TMP_Settings>("TMP Settings") != null;
                }
                return _tmpOk.Value;
            }
        }

        public static void ResetFontCache() => _tmpOk = null;

        static readonly Dictionary<TMP_FontAsset, Material> _shadowMats = new Dictionary<TMP_FontAsset, Material>();
        /// <summary>The font's material with a soft black underlay (shared per font; the UNDERLAY_ON variant ships via theme.sansShadow).</summary>
        public static Material ShadowMaterial(TMP_FontAsset font)
        {
            if (font == null || font.material == null) return null;
            if (_shadowMats.TryGetValue(font, out var m) && m != null) return m;
            m = new Material(font.material) { name = font.name + " (HUD shadow)" };
            m.EnableKeyword("UNDERLAY_ON");
            if (m.HasProperty("_UnderlayColor")) m.SetColor("_UnderlayColor", new Color(0f, 0f, 0f, 0.72f));
            if (m.HasProperty("_UnderlayOffsetX")) m.SetFloat("_UnderlayOffsetX", 0.25f);
            if (m.HasProperty("_UnderlayOffsetY")) m.SetFloat("_UnderlayOffsetY", -0.35f);
            if (m.HasProperty("_UnderlayDilate")) m.SetFloat("_UnderlayDilate", 0.35f);
            if (m.HasProperty("_UnderlaySoftness")) m.SetFloat("_UnderlaySoftness", 0.55f);
            _shadowMats[font] = m;
            return m;
        }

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
            c.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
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
            if (TmpOk)
            {
                var t = go.AddComponent<TextMeshProUGUI>();
                t.font = face == Face.Serif && Serif != null ? Serif : Sans;
                t.fontSize = size;
                t.alignment = Map(align);
                t.textWrappingMode = TextWrappingModes.Normal;
                t.overflowMode = TextOverflowModes.Overflow;
                t.raycastTarget = false;
                t.color = color ?? Ink;
                t.lineSpacing = face == Face.Serif ? 0f : -4f;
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
            return new HText(go, tmp, ui, face == Face.Mono && tmp != null);
        }

        /// <summary>Small tracked capitals for English labels under Japanese ("SETTINGS", "GRACE").</summary>
        public static HText Caps(Transform parent, string name, float size, TextAnchor align, Color? color = null, float tracking = 18f)
        {
            var t = Text(parent, name, size, align, Face.Sans, color ?? InkDim);
            t.tracking = tracking;
            t.SetStyle(FontStyles.UpperCase);
            t.gameObject.GetComponent<TMP_Text>()?.SetAllDirty();
            return t;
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
            if (sprite != null && sprite.border != Vector4.zero) i.type = UnityEngine.UI.Image.Type.Sliced;
            return i;
        }

        /// <summary>Thin rule line.</summary>
        public static Image Rule(Transform parent, string name, Vector2 aMin, Vector2 aMax, Vector2 pos, Vector2 size, Color? c = null)
        {
            var r = Rect(parent, name, aMin, aMax, new Vector2(0.5f, 0.5f), pos, size);
            var i = r.gameObject.AddComponent<Image>();
            i.color = c ?? new Color(Ink.r, Ink.g, Ink.b, 0.28f);
            i.raycastTarget = false;
            return i;
        }

        /// <summary>
        /// Quiet button: a dark plate with a hairline edge (accent: filled red), Japanese line over a small English line.
        /// Presses scale down slightly and give a haptic tick; a gamepad/keyboard selection shows a brighter edge.
        /// Children are named "JP" / "EN" (or "Label") so SetButtonText can change them.
        /// </summary>
        public static Button Button(Transform parent, string name, string jp, string en, Action onClick, Vector2 size, bool accent = false)
        {
            var r = Rect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, size);
            var img = r.gameObject.AddComponent<Image>();
            img.sprite = RoundedSprite;
            img.type = UnityEngine.UI.Image.Type.Sliced;
            img.color = accent ? new Color(Accent.r, Accent.g, Accent.b, 0.92f) : Plate;
            var edge = Image(r, "Edge", accent ? new Color(1f, 1f, 1f, 0.16f) : new Color(Ink.r, Ink.g, Ink.b, 0.22f), EdgeSprite);
            Stretch(edge.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var b = r.gameObject.AddComponent<Button>();
            b.targetGraphic = img;
            var cb = b.colors;
            cb.normalColor = Color.white; cb.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f); cb.selectedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
            cb.pressedColor = new Color(0.82f, 0.82f, 0.82f, 1f); cb.disabledColor = new Color(1f, 1f, 1f, 0.4f);
            cb.fadeDuration = 0.08f;
            b.colors = cb;
            var fx = r.gameObject.AddComponent<ButtonFx>();
            fx.edge = edge; fx.accent = accent;
            if (onClick != null) b.onClick.AddListener(() => onClick());
            bool two = !string.IsNullOrEmpty(jp) && !string.IsNullOrEmpty(en);
            float h = size.y;
            if (two)
            {
                float jpSize = Mathf.Clamp(h * 0.33f, 20f, 36f), enSize = Mathf.Clamp(h * 0.2f, 15f, 22f);
                var tj = Text(r, "JP", jpSize, TextAnchor.LowerCenter, Face.Sans, Ink);
                Stretch(tj.rect, new Vector2(0, 0.40f), new Vector2(1, 1), new Vector2(14, 0), new Vector2(-14, -2));
                var te = Text(r, "EN", enSize, TextAnchor.UpperCenter, Face.Sans, accent ? new Color(1, 1, 1, 0.8f) : InkDim);
                Stretch(te.rect, new Vector2(0, 0), new Vector2(1, 0.40f), new Vector2(14, 2), new Vector2(-14, -2));
                fx.jp = tj; fx.en = te;
            }
            else
            {
                var t = Text(r, "Label", Mathf.Clamp(h * 0.4f, 20f, 36f), TextAnchor.MiddleCenter, Face.Sans, Ink);
                Stretch(t.rect, Vector2.zero, Vector2.one, new Vector2(10, 0), new Vector2(-10, 0));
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
                if (g.name == "EN" && g is TMP_Text et)
                {
                    // short English labels read as tracked capitals; longer phrases stay in sentence case
                    bool caps = en != null && en.Length <= 16;
                    et.fontStyle = caps ? FontStyles.UpperCase : FontStyles.Normal;
                    et.characterSpacing = caps ? 10f : 0f;
                    et.text = en;
                    continue;
                }
                string v = g.name == "JP" ? jp : g.name == "EN" ? en : (string.IsNullOrEmpty(en) ? jp : en);
                if (g is TMP_Text t) t.text = v; else if (g is Text u) u.text = v;
            }
        }

        /// <summary>Restyle a button as the chosen / current option (filled) or a plain one.</summary>
        public static void SetSelected(Button b, bool on)
        {
            if (b == null) return;
            var img = b.GetComponent<Image>();
            var fx = b.GetComponent<ButtonFx>();
            bool accent = fx != null && fx.accent;
            if (img != null) img.color = on ? new Color(Ink.r, Ink.g, Ink.b, 0.16f) : accent ? new Color(Accent.r, Accent.g, Accent.b, 0.92f) : Plate;
            if (fx != null) fx.selectedLook = on;
        }

        public static void Stretch(RectTransform r, Vector2 aMin, Vector2 aMax, Vector2 offMin, Vector2 offMax)
        {
            r.anchorMin = aMin; r.anchorMax = aMax; r.offsetMin = offMin; r.offsetMax = offMax;
        }

        // ---------------------------------------------------------------- procedural sprites (white, tint with Image.color)
        static Sprite _shelf;
        /// <summary>Horizontal: transparent at the left edge, opaque from 40 % on (a "shelf" shade for a content column).</summary>
        public static Sprite ShelfSprite => _shelf ??= Make(64, 2, (x, y) => Mathf.SmoothStep(0f, 1f, (x - 0.5f) / 25f));
        static Sprite _rounded, _edge, _vignette, _gradient, _diamond, _ring, _ringBold, _disc, _softDisc, _glow, _chevron, _hGradient, _white;

        static Texture2D NewTex(int w, int h) => new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };

        static Sprite Make(int w, int h, Func<float, float, float> alpha, Vector4 border = default)
        {
            var tex = NewTex(w, h);
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    px[y * w + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(alpha(x + 0.5f, y + 0.5f)) * 255f));
            tex.SetPixels32(px); tex.Apply(false, true);
            return Sprite.Create(tex, new UnityEngine.Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
        }

        static float RoundRectDist(float x, float y, int n, float rad)
        {
            float dx = Mathf.Max(0, Mathf.Max(rad - x, x - (n - rad)));
            float dy = Mathf.Max(0, Mathf.Max(rad - y, y - (n - rad)));
            return Mathf.Sqrt(dx * dx + dy * dy) - rad; // < 0 inside the rounded corner region
        }

        /// <summary>9-sliced rounded rectangle (radius 10 px).</summary>
        public static Sprite RoundedSprite => _rounded ??= Make(40, 40, (x, y) => 0.5f - RoundRectDist(x, y, 40, 10f), new Vector4(14, 14, 14, 14));

        /// <summary>9-sliced rounded outline (1.5 px hairline) matching RoundedSprite.</summary>
        public static Sprite EdgeSprite => _edge ??= Make(40, 40, (x, y) => 0.75f - Mathf.Abs(RoundRectDist(x, y, 40, 10f) + 1.2f), new Vector4(14, 14, 14, 14));

        /// <summary>Radial vignette (transparent centre, opaque edges).</summary>
        public static Sprite VignetteSprite => _vignette ??= Make(128, 128, (x, y) =>
        {
            float u = x / 128f * 2f - 1f, v = y / 128f * 2f - 1f;
            float d = Mathf.Sqrt(u * u * 0.8f + v * v);
            return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1.35f, d));
        });

        /// <summary>Vertical gradient: opaque at the bottom, transparent at the top (subtitle band).</summary>
        public static Sprite GradientSprite => _gradient ??= Make(2, 64, (x, y) => Mathf.SmoothStep(1f, 0f, (y - 0.5f) / 63f));

        /// <summary>Horizontal gradient: opaque at the left, transparent at the right (side plates).</summary>
        public static Sprite HGradientSprite => _hGradient ??= Make(64, 2, (x, y) => Mathf.SmoothStep(1f, 0f, (x - 0.5f) / 63f));

        public static Sprite DiamondSprite => _diamond ??= Make(64, 64, (x, y) =>
        {
            float d = Mathf.Abs(x - 32f) + Mathf.Abs(y - 32f);
            return Mathf.Min(Mathf.Clamp01(30f - d), Mathf.Clamp01(d - 24f));
        });

        /// <summary>Thin ring (2.5 px at 128).</summary>
        public static Sprite RingSprite => _ring ??= Make(128, 128, (x, y) => 0.5f - (Mathf.Abs(Mathf.Sqrt((x - 64) * (x - 64) + (y - 64) * (y - 64)) - 61.5f) - 1.25f) / 0.9f);
        /// <summary>Bold ring (7 px at 128) — use Filled/Radial360 for progress.</summary>
        public static Sprite RingBoldSprite => _ringBold ??= Make(128, 128, (x, y) => 0.5f - (Mathf.Abs(Mathf.Sqrt((x - 64) * (x - 64) + (y - 64) * (y - 64)) - 59.5f) - 3.5f) / 0.9f);
        public static Sprite DiscSprite => _disc ??= Make(128, 128, (x, y) => 0.5f - (Mathf.Sqrt((x - 64) * (x - 64) + (y - 64) * (y - 64)) - 62f) / 0.9f);
        public static Sprite SoftDiscSprite => _softDisc ??= Make(128, 128, (x, y) => Mathf.SmoothStep(1f, 0f, (Mathf.Sqrt((x - 64) * (x - 64) + (y - 64) * (y - 64)) - 40f) / 24f));
        public static Sprite GlowSprite => _glow ??= Make(128, 128, (x, y) => { float r = Mathf.Clamp01(Mathf.Sqrt((x - 64) * (x - 64) + (y - 64) * (y - 64)) / 64f); return Mathf.Pow(1f - r, 2.2f); });
        /// <summary>Chevron pointing up (edge-of-screen markers; rotate it).</summary>
        public static Sprite ChevronSprite => _chevron ??= Make(64, 64, (x, y) =>
        {
            float u = x / 64f, v = y / 64f, w = 4.5f / 64f;
            float d = Mathf.Min(Seg(u, v, 0.2f, 0.35f, 0.5f, 0.68f), Seg(u, v, 0.5f, 0.68f, 0.8f, 0.35f)) - w;
            return 0.5f - d * 64f / 1.1f;
        });
        public static Sprite WhiteSprite => _white ??= Make(4, 4, (x, y) => 1f);

        static float Seg(float px, float py, float ax, float ay, float bx, float by)
        {
            float pax = px - ax, pay = py - ay, bax = bx - ax, bay = by - ay;
            float h = Mathf.Clamp01((pax * bax + pay * bay) / (bax * bax + bay * bay));
            float dx = pax - bax * h, dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>Horizontal progress bar: returns the fill image (set fillAmount).</summary>
        public static Image Bar(Transform parent, string name, Vector2 pos, Vector2 size, Color fill)
        {
            var r = Rect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, size);
            var back = r.gameObject.AddComponent<Image>();
            back.color = new Color(1, 1, 1, 0.14f); back.raycastTarget = false;
            var f = Image(r, "Fill", fill);
            Stretch(f.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            f.type = UnityEngine.UI.Image.Type.Filled;
            f.fillMethod = UnityEngine.UI.Image.FillMethod.Horizontal;
            f.sprite = WhiteSprite;
            f.fillAmount = 0f;
            return f;
        }

        /// <summary>Circular progress (thin track + bold fill from 12 o'clock). Returns the fill.</summary>
        public static Image Ring(Transform parent, string name, Vector2 pos, float diameter, Color fill, float trackAlpha = 0.18f)
        {
            var r = Rect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, new Vector2(diameter, diameter));
            var track = r.gameObject.AddComponent<Image>();
            track.sprite = RingSprite; track.color = new Color(Ink.r, Ink.g, Ink.b, trackAlpha); track.raycastTarget = false;
            var f = Image(r, "Fill", fill, RingBoldSprite);
            Stretch(f.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            f.type = UnityEngine.UI.Image.Type.Filled; f.fillMethod = UnityEngine.UI.Image.FillMethod.Radial360;
            f.fillOrigin = (int)UnityEngine.UI.Image.Origin360.Top; f.fillClockwise = true; f.fillAmount = 0f;
            return f;
        }

        // ---------------------------------------------------------------- motion
        /// <summary>Frame-rate independent approach (exponential smoothing), unscaled time.</summary>
        public static float Damp(float current, float target, float sharpness) =>
            Mathf.Lerp(current, target, 1f - Mathf.Exp(-sharpness * Time.unscaledDeltaTime));
        public static float EaseOut(float t) { t = Mathf.Clamp01(t); return 1f - (1f - t) * (1f - t) * (1f - t); }
        public static float EaseInOut(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }

        /// <summary>A CanvasGroup on this rect that fades in/out with a short rise (see UIPanel).</summary>
        public static UIPanel AddPanel(RectTransform r, float rise = 24f, float fadeIn = 0.28f, float fadeOut = 0.2f, bool blocks = true)
        {
            var p = (r.gameObject.TryGetComponent<UIPanel>(out var __c) ? __c : r.gameObject.AddComponent<UIPanel>());
            p.rise = rise; p.fadeIn = fadeIn; p.fadeOut = fadeOut; p.blocks = blocks;
            return p;
        }
    }
}
