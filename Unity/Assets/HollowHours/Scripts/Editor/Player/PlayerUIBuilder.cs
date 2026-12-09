// Hollow Hours — player owner's UI build step (called from PlayerBuilder.BuildAll):
// TMP essentials (if missing), TMP dynamic font assets for Noto Sans JP / Noto Serif JP (full Japanese coverage),
// procedural UI sprites (SDF-rasterised rings/discs/icons), the shared UITheme asset and the TouchHUD prefab
// (touch controls + context prompt + pause/settings menu). Everything is regenerated idempotently.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HollowHours.Player;
using HollowHours.UI;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace HollowHours.EditorTools
{
    public static class PlayerUIBuilder
    {
        public const string UIDir = "Assets/HollowHours/UI";
        public const string FontDir = UIDir + "/Fonts";
        public const string SpriteDir = UIDir + "/Sprites";
        public const string HudPrefabPath = "Assets/HollowHours/Prefabs/UI/TouchHUD.prefab";
        const string SansTTF = FontDir + "/NotoSansJP-Regular.ttf";
        const string SerifTTF = FontDir + "/NotoSerifJP-Medium.ttf";
        public const string SansAsset = FontDir + "/NotoSansJP SDF.asset";
        public const string SerifAsset = FontDir + "/NotoSerifJP SDF.asset";
        public const string SansShadowMat = FontDir + "/NotoSansJP SDF - Shadow.mat";

        // Characters baked into the atlas at build time (the atlas stays dynamic for everything else).
        const string Prewarm =
            " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~·×—…「」『』（）、。・ー～！？％" +
            "ぁあぃいぅうぇえぉおかがきぎくぐけげこごさざしじすずせぜそぞただちぢっつづてでとどなにぬねのはばぱひびぴふぶぷへべぺほぼぽまみむめもゃやゅゆょよらりるれろゎわをん" +
            "ァアィイゥウェエォオカガキギクグケゲコゴサザシジスズセゼソゾタダチヂッツヅテデトドナニヌネノハバパヒビピフブプヘベペホボポマミムメモャヤュユョヨラリルレロワヲンヴ" +
            "一時停止再開退出戻設定画質字幕音量視点感度上下反転三人称低中高押長走解放引切離車両終点列車停止救助開閉電源遮断器動作保存自";

        public static UITheme Theme;
        static TMP_FontAsset _sans, _serif; static Material _sansShadow;

        // ================================================================ entry
        public static void BuildAll()
        {
            EnsureFolders();
            EnsureTMPEssentials();
            BuildFonts();
            BuildSprites();
            BuildTheme();
            BuildTouchHUD();
            AssetDatabase.SaveAssets();
            Debug.Log("[PlayerUI] built: fonts, sprites, theme, TouchHUD");
        }

        static void EnsureFolders()
        {
            foreach (var d in new[] { UIDir, FontDir, SpriteDir, "Assets/HollowHours/Prefabs", "Assets/HollowHours/Prefabs/UI" })
                if (!AssetDatabase.IsValidFolder(d))
                {
                    var parent = Path.GetDirectoryName(d).Replace('\\', '/');
                    AssetDatabase.CreateFolder(parent, Path.GetFileName(d));
                }
        }

        // ================================================================ TMP
        static void EnsureTMPEssentials()
        {
            if (Shader.Find("TextMeshPro/Mobile/Distance Field") != null && Resources.Load<TMP_Settings>("TMP Settings") != null) return;
            string pkg = Path.GetFullPath("Packages/com.unity.ugui/Package Resources/TMP Essential Resources.unitypackage");
            if (!File.Exists(pkg)) { Debug.LogError("[PlayerUI] TMP Essential Resources package not found: " + pkg); return; }
            // AssetDatabase.ImportPackage is asynchronous in batchmode; a .unitypackage is a gzip'd tar of
            // <guid>/{asset, asset.meta, pathname}, so extract it synchronously (keeps the package GUIDs).
            int n = ExtractUnityPackage(pkg, Path.GetFullPath("."));
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Debug.Log($"[PlayerUI] extracted TMP Essential Resources ({n} assets)");
        }

        static int ExtractUnityPackage(string pkg, string projectRoot)
        {
            var entries = new Dictionary<string, Dictionary<string, byte[]>>();
            using (var fs = File.OpenRead(pkg))
            using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress))
            {
                var header = new byte[512];
                string longName = null;
                while (ReadFull(gz, header, 512) == 512)
                {
                    if (header.All(b => b == 0)) break;
                    string name = longName ?? System.Text.Encoding.UTF8.GetString(header, 0, 100).TrimEnd('\0');
                    longName = null;
                    string prefix = System.Text.Encoding.UTF8.GetString(header, 345, 155).TrimEnd('\0');
                    if (!string.IsNullOrEmpty(prefix)) name = prefix + "/" + name;
                    string sizeStr = System.Text.Encoding.ASCII.GetString(header, 124, 12).Trim('\0', ' ');
                    long size = string.IsNullOrEmpty(sizeStr) ? 0 : Convert.ToInt64(sizeStr, 8);
                    char type = (char)header[156];
                    var data = new byte[size];
                    ReadFull(gz, data, (int)size);
                    long pad = (512 - size % 512) % 512;
                    if (pad > 0) ReadFull(gz, new byte[pad], (int)pad);
                    if (type == 'L') { longName = System.Text.Encoding.UTF8.GetString(data).TrimEnd('\0'); continue; }
                    if (type != '0' && type != '\0') continue;
                    name = name.TrimStart('.', '/');
                    int slash = name.IndexOf('/');
                    if (slash <= 0) continue;
                    string guid = name.Substring(0, slash), file = name.Substring(slash + 1);
                    if (!entries.TryGetValue(guid, out var d)) entries[guid] = d = new Dictionary<string, byte[]>();
                    d[file] = data;
                }
            }
            int count = 0;
            foreach (var kv in entries)
            {
                if (!kv.Value.TryGetValue("pathname", out var pn)) continue;
                string rel = System.Text.Encoding.UTF8.GetString(pn).Split('\n')[0].Trim();
                string dst = Path.Combine(projectRoot, rel);
                if (kv.Value.TryGetValue("asset", out var asset))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    if (!File.Exists(dst)) File.WriteAllBytes(dst, asset);
                    count++;
                }
                else Directory.CreateDirectory(dst);
                if (kv.Value.TryGetValue("asset.meta", out var meta) && !File.Exists(dst + ".meta")) File.WriteAllBytes(dst + ".meta", meta);
            }
            return count;
        }

        static int ReadFull(Stream s, byte[] buf, int n)
        {
            int got = 0;
            while (got < n) { int r = s.Read(buf, got, n - got); if (r <= 0) break; got += r; }
            return got;
        }

        static void BuildFonts()
        {
            foreach (var ttf in new[] { SansTTF, SerifTTF })
            {
                if (!File.Exists(ttf)) throw new Exception($"[PlayerUI] missing {ttf}: run python -I tools/player/make_ui_fonts.py");
                var imp = AssetImporter.GetAtPath(ttf) as TrueTypeFontImporter;
                if (imp != null && (!imp.includeFontData || imp.fontTextureCase != FontTextureCase.Dynamic))
                {
                    imp.includeFontData = true; imp.fontTextureCase = FontTextureCase.Dynamic; imp.SaveAndReimport();
                }
            }
            _sans = MakeFontAsset(SansTTF, SansAsset, 64, 7);
            _serif = MakeFontAsset(SerifTTF, SerifAsset, 64, 7);

            // shadowed preset for HUD text over bright neon (Mobile SDF underlay)
            _sansShadow = AssetDatabase.LoadAssetAtPath<Material>(SansShadowMat);
            if (_sansShadow == null)
            {
                _sansShadow = new Material(_sans.material) { name = "NotoSansJP SDF - Shadow" };
                AssetDatabase.CreateAsset(_sansShadow, SansShadowMat);
            }
            _sansShadow.shader = _sans.material.shader;
            _sansShadow.CopyPropertiesFromMaterial(_sans.material);
            _sansShadow.EnableKeyword("UNDERLAY_ON");
            _sansShadow.SetColor("_UnderlayColor", new Color(0, 0, 0, 0.75f));
            _sansShadow.SetFloat("_UnderlayOffsetX", 0.35f);
            _sansShadow.SetFloat("_UnderlayOffsetY", -0.45f);
            _sansShadow.SetFloat("_UnderlayDilate", 0.25f);
            _sansShadow.SetFloat("_UnderlaySoftness", 0.6f);
            EditorUtility.SetDirty(_sansShadow);

            // every TMP text in the project (also other owners' HUDs) can render Japanese
            var settings = TMP_Settings.instance;
            if (settings != null)
            {
                var so = new SerializedObject(settings);
                var def = so.FindProperty("m_defaultFontAsset");
                if (def.objectReferenceValue == null || def.objectReferenceValue.name.StartsWith("LiberationSans")) def.objectReferenceValue = _sans;
                var fb = so.FindProperty("m_fallbackFontAssets");
                bool has = false;
                for (int i = 0; i < fb.arraySize; i++) if (fb.GetArrayElementAtIndex(i).objectReferenceValue == _sans) has = true;
                if (!has) { fb.InsertArrayElementAtIndex(fb.arraySize); fb.GetArrayElementAtIndex(fb.arraySize - 1).objectReferenceValue = _sans; }
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(settings);
            }
        }

        static TMP_FontAsset MakeFontAsset(string ttfPath, string assetPath, int sampling, int padding)
        {
            var fa = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(assetPath);
            if (fa == null)
            {
                var font = AssetDatabase.LoadAssetAtPath<Font>(ttfPath);
                fa = TMP_FontAsset.CreateFontAsset(font, sampling, padding, GlyphRenderMode.SDFAA, 2048, 2048, AtlasPopulationMode.Dynamic, true);
                fa.name = Path.GetFileNameWithoutExtension(assetPath);
                AssetDatabase.CreateAsset(fa, assetPath);
                fa.material.name = fa.name + " Material";
                AssetDatabase.AddObjectToAsset(fa.material, fa);
                fa.atlasTextures[0].name = fa.name + " Atlas";
                AssetDatabase.AddObjectToAsset(fa.atlasTextures[0], fa);
                EditorUtility.SetDirty(fa);
                AssetDatabase.SaveAssets();
            }
            fa.TryAddCharacters(Prewarm, out string missing);
            if (!string.IsNullOrEmpty(missing)) Debug.LogWarning($"[PlayerUI] {fa.name}: glyphs missing for '{missing}'");
            // newly created extra atlas pages (multi-atlas) must become sub-assets too
            foreach (var tex in fa.atlasTextures)
                if (tex != null && string.IsNullOrEmpty(AssetDatabase.GetAssetPath(tex))) { tex.name = fa.name + " Atlas " + Array.IndexOf(fa.atlasTextures, tex); AssetDatabase.AddObjectToAsset(tex, fa); }
            EditorUtility.SetDirty(fa);
            return fa;
        }

        // ================================================================ sprites (SDF rasteriser)
        delegate float Sdf(float x, float y); // x,y in 0..1 (y up) -> signed distance in the same units (neg = inside)

        static float Seg(float px, float py, float ax, float ay, float bx, float by)
        {
            float pax = px - ax, pay = py - ay, bax = bx - ax, bay = by - ay;
            float h = Mathf.Clamp01((pax * bax + pay * bay) / (bax * bax + bay * bay));
            float dx = pax - bax * h, dy = pay - bay * h;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
        static float Circle(float x, float y, float cx, float cy, float r) => Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r;
        static float Ring(float x, float y, float cx, float cy, float r, float w) => Mathf.Abs(Circle(x, y, cx, cy, r - w * 0.5f)) - w * 0.5f;
        static float Polyline(float x, float y, float w, params float[] p)
        {
            float d = float.MaxValue;
            for (int i = 0; i + 3 < p.Length; i += 2) d = Mathf.Min(d, Seg(x, y, p[i], p[i + 1], p[i + 2], p[i + 3]));
            return d - w * 0.5f;
        }

        static void WriteSprite(string name, int w, int h, Func<float, float, float> alphaFn, Vector4 border = default)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float a = Mathf.Clamp01(alphaFn((x + 0.5f) / w, (y + 0.5f) / h));
                    px[y * w + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            tex.SetPixels32(px); tex.Apply();
            string path = $"{SpriteDir}/{name}.png";
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.textureType = TextureImporterType.Sprite;
            imp.spriteImportMode = SpriteImportMode.Single;
            imp.alphaIsTransparency = true;
            imp.mipmapEnabled = Math.Max(w, h) >= 128;
            imp.wrapMode = TextureWrapMode.Clamp;
            imp.filterMode = FilterMode.Bilinear;
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.spriteBorder = border;
            imp.spritePixelsPerUnit = 100;
            imp.SaveAndReimport();
        }

        static Func<float, float, float> FromSdf(Sdf f, int sizePx, float aaPx = 1.2f)
        {
            float aa = aaPx / sizePx;
            return (x, y) => 0.5f - f(x, y) / aa;
        }

        static void BuildSprites()
        {
            const int S = 256;
            WriteSprite("ui_ring", S, S, FromSdf((x, y) => Ring(x, y, 0.5f, 0.5f, 0.49f, 3.2f / S), S));
            WriteSprite("ui_ring_bold", S, S, FromSdf((x, y) => Ring(x, y, 0.5f, 0.5f, 0.49f, 9f / S), S));
            WriteSprite("ui_disc", S, S, FromSdf((x, y) => Circle(x, y, 0.5f, 0.5f, 0.49f), S));
            WriteSprite("ui_disc_soft", S, S, FromSdf((x, y) => Circle(x, y, 0.5f, 0.5f, 0.42f), S, 30f));
            WriteSprite("ui_glow", S, S, (x, y) => { float r = Mathf.Clamp01(Mathf.Sqrt((x - .5f) * (x - .5f) + (y - .5f) * (y - .5f)) / 0.5f); return Mathf.Pow(1f - r, 2.2f); });
            WriteSprite("ui_pill", 128, 64, (x, y) =>
            {
                float px = x * 128f, py = y * 64f;
                float cx = Mathf.Clamp(px, 32f, 96f);
                float d = Mathf.Sqrt((px - cx) * (px - cx) + (py - 32f) * (py - 32f)) - 31f;
                return 0.5f - d / 1.2f;
            }, new Vector4(32, 0, 32, 0));
            WriteSprite("ui_fade_left", 256, 8, (x, y) => Mathf.SmoothStep(0f, 1f, x));
            WriteSprite("ui_vignette", 256, 256, (x, y) =>
            {
                float dx = (x - 0.5f) * 2f, dy = (y - 0.5f) * 2f;
                float r = Mathf.Sqrt(dx * dx * 0.6f + dy * dy);
                return Mathf.Clamp01(0.35f + 0.65f * Mathf.SmoothStep(0.2f, 1.25f, r));
            });
            WriteSprite("ui_tick", 16, 48, FromSdf((x, y) => Polyline(x * 16f / 48f, y, 5f / 48f, 8f / 48f, 0.15f, 8f / 48f, 0.85f), 48));

            const int I = 128; float w = 8.5f / I;
            WriteSprite("icon_jump", I, I, FromSdf((x, y) => Mathf.Min(
                Polyline(x, y, w, 0.29f, 0.40f, 0.5f, 0.59f, 0.71f, 0.40f),
                Polyline(x, y, w, 0.29f, 0.58f, 0.5f, 0.77f, 0.71f, 0.58f)), I));
            WriteSprite("icon_crouch", I, I, FromSdf((x, y) => Mathf.Min(
                Polyline(x, y, w, 0.29f, 0.70f, 0.5f, 0.51f, 0.71f, 0.70f),
                Polyline(x, y, w, 0.27f, 0.30f, 0.73f, 0.30f)), I));
            WriteSprite("icon_stand", I, I, FromSdf((x, y) => Mathf.Min(
                Polyline(x, y, w, 0.29f, 0.50f, 0.5f, 0.69f, 0.71f, 0.50f),
                Polyline(x, y, w, 0.27f, 0.30f, 0.73f, 0.30f)), I));
            WriteSprite("icon_tpp", I, I, FromSdf((x, y) =>
            {
                float head = Ring(x, y, 0.5f, 0.66f, 0.12f, w);
                // shoulders: upper half of a ring
                float sh = y < 0.42f ? Ring(x, y, 0.5f, 0.24f, 0.24f, w) : float.MaxValue;
                float shCap = Mathf.Min(Circle(x, y, 0.5f - 0.24f + w * 0.5f, 0.24f, w * 0.5f), Circle(x, y, 0.5f + 0.24f - w * 0.5f, 0.24f, w * 0.5f));
                float body = y >= 0.24f ? sh : shCap;
                return Mathf.Min(head, body);
            }, I));
            WriteSprite("icon_fpp", I, I, FromSdf((x, y) =>
            {
                // almond eye: intersection of two big circles, outlined, plus pupil
                float up = Circle(x, y, 0.5f, 0.5f - 0.27f, 0.42f), dn = Circle(x, y, 0.5f, 0.5f + 0.27f, 0.42f);
                float almond = Mathf.Max(up, dn);
                float outline = Mathf.Abs(almond) - w * 0.5f;
                float pupil = Circle(x, y, 0.5f, 0.5f, 0.085f);
                return Mathf.Min(outline, pupil);
            }, I));
            WriteSprite("icon_pause", I, I, FromSdf((x, y) => Mathf.Min(Polyline(x, y, w * 1.1f, 0.40f, 0.33f, 0.40f, 0.67f), Polyline(x, y, w * 1.1f, 0.60f, 0.33f, 0.60f, 0.67f)), I));
            WriteSprite("icon_action", I, I, FromSdf((x, y) => (Mathf.Abs(x - 0.5f) + Mathf.Abs(y - 0.5f)) * 0.7071f - 0.1f, I));
            WriteSprite("icon_hold", I, I, FromSdf((x, y) => Mathf.Min(Ring(x, y, 0.5f, 0.5f, 0.22f, w), Circle(x, y, 0.5f, 0.5f, 0.07f)), I));
        }

        static Sprite Sp(string name) => AssetDatabase.LoadAssetAtPath<Sprite>($"{SpriteDir}/{name}.png");

        static void BuildTheme()
        {
            Theme = AssetDatabase.LoadAssetAtPath<UITheme>(UITheme.AssetPath);
            if (Theme == null) { Theme = ScriptableObject.CreateInstance<UITheme>(); AssetDatabase.CreateAsset(Theme, UITheme.AssetPath); }
            Theme.sans = _sans; Theme.serif = _serif;
            Theme.ring = Sp("ui_ring"); Theme.ringBold = Sp("ui_ring_bold"); Theme.disc = Sp("ui_disc"); Theme.discSoft = Sp("ui_disc_soft");
            Theme.glow = Sp("ui_glow"); Theme.pill = Sp("ui_pill"); Theme.fadeLeft = Sp("ui_fade_left"); Theme.vignette = Sp("ui_vignette"); Theme.tick = Sp("ui_tick");
            Theme.iconJump = Sp("icon_jump"); Theme.iconCrouch = Sp("icon_crouch"); Theme.iconStand = Sp("icon_stand");
            Theme.iconTPP = Sp("icon_tpp"); Theme.iconFPP = Sp("icon_fpp"); Theme.iconPause = Sp("icon_pause");
            Theme.iconAction = Sp("icon_action"); Theme.iconHold = Sp("icon_hold");
            EditorUtility.SetDirty(Theme);
        }

        // ================================================================ uGUI helpers
        static RectTransform Rect(string name, Transform parent, Vector2 anchor, Vector2 pos, Vector2 size, Vector2? pivot = null)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5; // UI
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = pivot ?? new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos; rt.sizeDelta = size;
            return rt;
        }

        static RectTransform Stretch(string name, Transform parent)
        {
            var rt = Rect(name, parent, Vector2.zero, Vector2.zero, Vector2.zero);
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = rt.offsetMax = Vector2.zero;
            return rt;
        }

        static Image Img(RectTransform rt, Sprite s, Color c, bool raycast = false)
        {
            var im = rt.gameObject.AddComponent<Image>();
            im.sprite = s; im.color = c; im.raycastTarget = raycast;
            if (s != null && s.border != Vector4.zero) im.type = Image.Type.Sliced;
            return im;
        }

        static Image ImgChild(string name, Transform parent, Sprite s, Color c, float size) =>
            Img(Rect(name, parent, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(size, size)), s, c);

        static TextMeshProUGUI Txt(string name, Transform parent, string text, bool serif, float size, Color c, TextAlignmentOptions align, Vector2 anchor, Vector2 pos, Vector2 box, Vector2? pivot = null, float spacing = 0f, bool shadow = false)
        {
            var rt = Rect(name, parent, anchor, pos, box, pivot);
            var t = rt.gameObject.AddComponent<TextMeshProUGUI>();
            t.font = serif ? _serif : _sans;
            if (shadow && !serif) t.fontSharedMaterial = _sansShadow;
            t.text = text; t.fontSize = size; t.color = c; t.alignment = align;
            t.characterSpacing = spacing; t.raycastTarget = false;
            t.textWrappingMode = TextWrappingModes.NoWrap; t.overflowMode = TextOverflowModes.Overflow;
            return t;
        }

        static Canvas MakeCanvas(GameObject go, int order, bool raycaster)
        {
            var c = go.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = order; c.pixelPerfect = false;
            c.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
            var sc = go.AddComponent<CanvasScaler>();
            sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            sc.referenceResolution = new Vector2(2424, 1080);
            sc.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            sc.matchWidthOrHeight = 1f; // landscape phones: size by height (InputHub assumes 1080 reference height)
            if (raycaster) go.AddComponent<GraphicRaycaster>();
            return c;
        }

        // ================================================================ TouchHUD
        static readonly Color W = Color.white;
        static Color A(Color c, float a) { c.a = a; return c; }

        static TouchHUD.HudButton Button(Transform parent, TouchButton id, Vector2 anchor, Vector2 pos, float d, Sprite icon, float iconScale = 0.5f)
        {
            var rt = Rect("Btn_" + id, parent, anchor, pos, new Vector2(d, d));
            var g = rt.gameObject.AddComponent<CanvasGroup>(); g.alpha = 0.3f; g.blocksRaycasts = false; g.interactable = false;
            ImgChild("Back", rt, Theme.disc, new Color(0, 0, 0, 0.32f), d);
            var fill = ImgChild("Fill", rt, Theme.disc, A(W, 0.1f), d);
            var ring = ImgChild("Ring", rt, Theme.ring, A(W, 0.95f), d);
            var ic = icon != null ? ImgChild("Icon", rt, icon, A(W, 0.95f), d * iconScale) : null;
            return new TouchHUD.HudButton { id = id, rect = rt, group = g, ring = ring, fill = fill, icon = ic };
        }

        static void BuildTouchHUD()
        {
            var root = new GameObject("TouchHUD", typeof(RectTransform)); root.layer = 5;
            var canvas = MakeCanvas(root, 10, false);
            var hud = root.AddComponent<TouchHUD>();
            hud.theme = Theme; hud.canvas = canvas;

            var safe = Stretch("SafeArea", root.transform);
            safe.gameObject.AddComponent<SafeAreaFitter>();

            // ---------------- touch controls
            var controls = Stretch("Controls", safe);
            var cg = controls.gameObject.AddComponent<CanvasGroup>(); cg.blocksRaycasts = false; cg.interactable = false;
            hud.controlsGroup = cg;

            Vector2 BL = new Vector2(0, 0), BR = new Vector2(1, 0), TL = new Vector2(0, 1), C = new Vector2(0.5f, 0.5f);
            var rest = Rect("JoystickRest", controls, BL, new Vector2(330, 300), Vector2.zero);
            hud.joystickRest = rest;
            var joy = Rect("Joystick", controls, BL, new Vector2(330, 300), new Vector2(260, 260));
            hud.joystick = joy;
            var jg = joy.gameObject.AddComponent<CanvasGroup>(); jg.alpha = 0.3f; jg.blocksRaycasts = false; hud.joystickGroup = jg;
            ImgChild("Base", joy, Theme.disc, new Color(0, 0, 0, 0.22f), 236);
            ImgChild("Ring", joy, Theme.ring, A(W, 0.85f), 236);
            for (int i = 0; i < 4; i++)
            {
                float ang = i * 90f;
                var t = Rect("Tick" + i, joy, C, Quaternion.Euler(0, 0, ang) * new Vector2(0, 96), new Vector2(5, 15));
                t.localRotation = Quaternion.Euler(0, 0, ang);
                Img(t, Theme.tick, A(W, 0.55f));
            }
            var sprintRing = ImgChild("SprintRing", joy, Theme.ringBold, A(W, 0f), 262);
            hud.joystickSprintRing = sprintRing;
            hud.sprintLabel = Txt("SprintLabel", joy, "走る  <size=70%><cspace=0.2em>SPRINT</cspace></size>", false, 22, A(W, 0f), TextAlignmentOptions.Center, C, new Vector2(0, 162), new Vector2(300, 40), shadow: true);
            hud.sprintLabel.alpha = 0f;
            var knob = Rect("Knob", joy, C, Vector2.zero, new Vector2(104, 104));
            Img(knob, Theme.discSoft, A(W, 0.55f));
            ImgChild("Core", knob, Theme.disc, A(W, 0.85f), 58);
            hud.joystickKnob = knob;

            var bAction = Button(controls, TouchButton.Action, BR, new Vector2(-340, 228), 176, Theme.iconAction, 0.3f);
            var glow = Rect("Glow", bAction.rect, C, Vector2.zero, new Vector2(330, 330));
            glow.SetAsFirstSibling();
            hud.actionGlow = Img(glow, Theme.glow, A(W, 0f));
            var hold = ImgChild("HoldRing", bAction.rect, Theme.ringBold, A(W, 1f), 204);
            hold.type = Image.Type.Filled; hold.fillMethod = Image.FillMethod.Radial360; hold.fillOrigin = (int)Image.Origin360.Top; hold.fillClockwise = true; hold.fillAmount = 0f;
            hud.holdRing = hold;
            var bJump = Button(controls, TouchButton.Jump, BR, new Vector2(-142, 172), 132, Theme.iconJump);
            var bCrouch = Button(controls, TouchButton.Crouch, BR, new Vector2(-152, 378), 112, Theme.iconCrouch);
            hud.crouchIcon = bCrouch.icon;
            var bCam = Button(controls, TouchButton.Camera, BR, new Vector2(-338, 455), 96, Theme.iconTPP, 0.46f);
            bCam.icon.rectTransform.anchoredPosition = new Vector2(0, 9);
            hud.cameraIcon = bCam.icon;
            hud.cameraLabel = Txt("Label", bCam.rect, "TPP", false, 17, A(W, 0.9f), TextAlignmentOptions.Center, C, new Vector2(0, -26), new Vector2(90, 24), spacing: 8f);
            var bPause = Button(controls, TouchButton.Pause, TL, new Vector2(96, -86), 80, Theme.iconPause, 0.5f);
            hud.buttons = new[] { bAction, bJump, bCrouch, bCam, bPause };

            // ---------------- FPP centre dot
            var dot = Rect("CenterDot", safe, C, Vector2.zero, new Vector2(10, 10));
            var dg = dot.gameObject.AddComponent<CanvasGroup>(); dg.alpha = 0f; dg.blocksRaycasts = false;
            ImgChild("Shadow", dot, Theme.discSoft, new Color(0, 0, 0, 0.5f), 18);
            ImgChild("Dot", dot, Theme.disc, A(W, 0.95f), 7);
            hud.centerDot = dg;

            // ---------------- context prompt
            hud.promptAnchorTouch = Rect("PromptAnchorTouch", safe, BR, new Vector2(-462, 228), Vector2.zero);
            hud.promptAnchorDesktop = Rect("PromptAnchorDesktop", safe, C, new Vector2(70, -70), Vector2.zero);
            var prompt = Rect("Prompt", hud.promptAnchorTouch, C, Vector2.zero, Vector2.zero, new Vector2(1, 0.5f));
            var pg = prompt.gameObject.AddComponent<CanvasGroup>(); pg.alpha = 0f; pg.blocksRaycasts = false;
            hud.promptGroup = pg; hud.promptRoot = prompt;
            var back = Rect("Backdrop", prompt, new Vector2(1, 0.5f), Vector2.zero, new Vector2(520, 124), new Vector2(1, 0.5f));
            hud.promptBackdrop = Img(back, Theme.fadeLeft, new Color(0, 0, 0, 0.62f));
            hud.promptRule = Rect("Rule", prompt, new Vector2(1, 0.5f), new Vector2(-14, 0), new Vector2(2, 70), new Vector2(0.5f, 0.5f));
            Img(hud.promptRule, null, A(W, 0.7f));
            hud.promptJP = Txt("JP", prompt, "", false, 36, UITheme.TextColor, TextAlignmentOptions.Right, new Vector2(1, 0.5f), new Vector2(-34, 15), new Vector2(600, 48), new Vector2(1, 0.5f), shadow: true);
            hud.promptEN = Txt("EN", prompt, "", false, 18, UITheme.TextDimColor, TextAlignmentOptions.Right, new Vector2(1, 0.5f), new Vector2(-34, -24), new Vector2(600, 26), new Vector2(1, 0.5f), spacing: 14f, shadow: true);
            var cap = Rect("KeyCap", prompt, new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(56, 56), new Vector2(0, 0.5f));
            ImgChild("Back", cap, Theme.disc, new Color(0, 0, 0, 0.45f), 56);
            ImgChild("Ring", cap, Theme.ring, A(W, 0.9f), 56);
            var khr = ImgChild("HoldRing", cap, Theme.ringBold, A(W, 1f), 70);
            khr.type = Image.Type.Filled; khr.fillMethod = Image.FillMethod.Radial360; khr.fillOrigin = (int)Image.Origin360.Top; khr.fillAmount = 0f;
            hud.keyHoldRing = khr;
            hud.keyCapLabel = Txt("Key", cap, "E", false, 26, UITheme.TextColor, TextAlignmentOptions.Center, C, new Vector2(0, 1), new Vector2(56, 40));
            hud.keyCap = cap;
            cap.gameObject.SetActive(false);

            // ---------------- pause menu
            BuildPauseMenu(root.transform);

            Directory.CreateDirectory(Path.GetDirectoryName(HudPrefabPath));
            PrefabUtility.SaveAsPrefabAsset(root, HudPrefabPath);
            UnityEngine.Object.DestroyImmediate(root);
        }

        // ================================================================ pause / settings
        static HHSegmented Segmented(Transform parent, string name, Vector2 pos, float width, params string[] options)
        {
            var rt = Rect(name, parent, new Vector2(1, 0.5f), pos, new Vector2(width, 70), new Vector2(1, 0.5f));
            var seg = rt.gameObject.AddComponent<HHSegmented>();
            float w = width / options.Length;
            var btns = new List<UnityEngine.UI.Button>(); var labels = new List<TextMeshProUGUI>();
            for (int i = 0; i < options.Length; i++)
            {
                var b = Rect("Opt" + i, rt, new Vector2(0, 0.5f), new Vector2(w * i + w * 0.5f, 0), new Vector2(w, 70));
                var hit = Img(b, null, new Color(0, 0, 0, 0f), raycast: true);
                var btn = b.gameObject.AddComponent<UnityEngine.UI.Button>(); btn.transition = Selectable.Transition.None; btn.targetGraphic = hit;
                var nav = btn.navigation; nav.mode = Navigation.Mode.None; btn.navigation = nav;
                var t = Txt("Label", b, options[i], false, 28, UITheme.TextColor, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f), new Vector2(0, 4), new Vector2(w, 40));
                btns.Add(btn); labels.Add(t);
            }
            var ind = Rect("Indicator", rt, new Vector2(0, 0.5f), new Vector2(w * 0.5f, -24), new Vector2(80, 2));
            Img(ind, null, UITheme.TextColor);
            seg.options = btns.ToArray(); seg.labels = labels.ToArray(); seg.indicator = ind;
            return seg;
        }

        static Slider MakeSlider(Transform parent, string name, Vector2 pos, float width, float min, float max, out TextMeshProUGUI valueText)
        {
            var rt = Rect(name, parent, new Vector2(1, 0.5f), pos, new Vector2(width, 64), new Vector2(1, 0.5f));
            Img(rt, null, new Color(0, 0, 0, 0f), raycast: true); // whole row grabs the drag (phones)
            var track = Rect("Track", rt, new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(width - 120, 2), new Vector2(0, 0.5f));
            Img(track, null, A(W, 0.2f));
            var fillArea = Rect("FillArea", rt, new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(width - 120, 2), new Vector2(0, 0.5f));
            var fill = Stretch("Fill", fillArea); var fillImg = Img(fill, null, A(W, 0.85f));
            fill.sizeDelta = Vector2.zero;
            var handleArea = Rect("HandleArea", rt, new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(width - 120, 40), new Vector2(0, 0.5f));
            var handle = Rect("Handle", handleArea, new Vector2(0, 0.5f), Vector2.zero, new Vector2(28, 28));
            var hImg = Img(handle, Theme.disc, UITheme.TextColor, raycast: true);
            ImgChild("Halo", handle, Theme.ring, A(W, 0.35f), 46);
            var s = rt.gameObject.AddComponent<Slider>();
            s.fillRect = fill; s.handleRect = handle; s.targetGraphic = hImg; s.direction = Slider.Direction.LeftToRight;
            s.minValue = min; s.maxValue = max; s.transition = Selectable.Transition.None;
            var nav = s.navigation; nav.mode = Navigation.Mode.None; s.navigation = nav;
            valueText = Txt("Value", rt, "", false, 26, UITheme.TextColor, TextAlignmentOptions.Right, new Vector2(1, 0.5f), new Vector2(0, 2), new Vector2(100, 40), new Vector2(1, 0.5f));
            return s;
        }

        static void Row(Transform parent, float y, string jp, string en, float width)
        {
            Txt("JP_" + en, parent, jp, false, 31, UITheme.TextColor, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(0, y + 16), new Vector2(400, 44), new Vector2(0, 0.5f));
            Txt("EN_" + en, parent, en, false, 15, UITheme.TextDimColor, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(1, y - 20), new Vector2(400, 24), new Vector2(0, 0.5f), spacing: 16f);
            var rule = Rect("Rule_" + en, parent, new Vector2(0, 1), new Vector2(0, y - 56), new Vector2(width, 1), new Vector2(0, 0.5f));
            Img(rule, null, UITheme.RuleColor);
        }

        static UnityEngine.UI.Button TextButton(Transform parent, string name, string jp, string en, Color c, Vector2 pos, out TextMeshProUGUI jpT, out TextMeshProUGUI enT)
        {
            var rt = Rect(name, parent, new Vector2(0, 0), pos, new Vector2(520, 96), new Vector2(0, 0.5f));
            var hit = Img(rt, null, new Color(0, 0, 0, 0f), raycast: true);
            var b = rt.gameObject.AddComponent<UnityEngine.UI.Button>();
            b.targetGraphic = hit; b.transition = Selectable.Transition.None;
            var nav = b.navigation; nav.mode = Navigation.Mode.None; b.navigation = nav;
            var mark = Rect("Mark", rt, new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(26, 2), new Vector2(0, 0.5f));
            Img(mark, null, c);
            jpT = Txt("JP", rt, jp, false, 34, c, TextAlignmentOptions.Left, new Vector2(0, 0.5f), new Vector2(46, 14), new Vector2(470, 44), new Vector2(0, 0.5f));
            enT = Txt("EN", rt, en, false, 15, A(c, c.a * 0.6f), TextAlignmentOptions.Left, new Vector2(0, 0.5f), new Vector2(47, -22), new Vector2(470, 24), new Vector2(0, 0.5f), spacing: 18f);
            return b;
        }

        static void BuildPauseMenu(Transform hudRoot)
        {
            var go = new GameObject("PauseMenu", typeof(RectTransform)); go.layer = 5;
            go.transform.SetParent(hudRoot, false);
            var rt0 = (RectTransform)go.transform; rt0.anchorMin = Vector2.zero; rt0.anchorMax = Vector2.one; rt0.offsetMin = rt0.offsetMax = Vector2.zero;
            var canvas = go.AddComponent<Canvas>(); canvas.overrideSorting = true; canvas.sortingOrder = 60;
            go.AddComponent<GraphicRaycaster>();
            var group = go.AddComponent<CanvasGroup>();
            var menu = go.AddComponent<PauseMenu>();
            menu.canvas = canvas; menu.group = group;

            var dim = Stretch("Dim", go.transform); Img(dim, null, new Color(0.01f, 0.01f, 0.015f, 0.74f), raycast: true);
            var vig = Stretch("Vignette", go.transform); Img(vig, Theme.vignette, new Color(0, 0, 0, 0.55f));
            var left = Rect("LeftShade", go.transform, new Vector2(0, 0.5f), Vector2.zero, new Vector2(1100, 2400), new Vector2(0, 0.5f));
            Img(left, Theme.fadeLeft, new Color(0, 0, 0, 0.45f)).rectTransform.localScale = new Vector3(-1, 1, 1);
            left.anchoredPosition = new Vector2(1100, 0);

            var safe = Stretch("SafeArea", go.transform); safe.gameObject.AddComponent<SafeAreaFitter>();
            var panel = Stretch("Panel", safe); menu.panel = panel;

            // title block
            Txt("Title", panel, "一時停止", true, 76, UITheme.TextColor, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(150, -150), new Vector2(700, 100), new Vector2(0, 0.5f), spacing: 6f);
            Txt("Sub", panel, "PAUSED", false, 18, UITheme.TextDimColor, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(154, -218), new Vector2(500, 30), new Vector2(0, 0.5f), spacing: 40f);
            var tr = Rect("TitleRule", panel, new Vector2(0, 1), new Vector2(150, -262), new Vector2(380, 1), new Vector2(0, 0.5f)); Img(tr, null, UITheme.RuleColor);
            var acc = Rect("Accent", panel, new Vector2(0, 1), new Vector2(150, -262), new Vector2(46, 2), new Vector2(0, 0.5f)); Img(acc, null, UITheme.AccentColor);
            Txt("Note", panel, "ゲームは止まりません — 仲間は進み続けます。\n<size=80%><color=#E8E6E199>The night does not pause. Your group keeps moving.</color></size>", false, 22, A(UITheme.TextColor, 0.75f), TextAlignmentOptions.TopLeft, new Vector2(0, 1), new Vector2(152, -330), new Vector2(760, 90), new Vector2(0, 0.5f)).textWrappingMode = TextWrappingModes.Normal;

            menu.resumeButton = TextButton(panel, "Resume", "再開する", "RESUME", UITheme.TextColor, new Vector2(150, 300), out _, out _);
            menu.leaveButton = TextButton(panel, "Leave", "退出する", "LEAVE", UITheme.AccentColor, new Vector2(150, 180), out menu.leaveJP, out menu.leaveEN);

            // settings column
            var col = Rect("Settings", panel, new Vector2(1, 1), new Vector2(-150, -110), new Vector2(980, 860), new Vector2(1, 1));
            Txt("Header", col, "設定", true, 34, UITheme.TextColor, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(0, -20), new Vector2(300, 46), new Vector2(0, 0.5f));
            Txt("HeaderEN", col, "SETTINGS", false, 15, UITheme.TextDimColor, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(96, -24), new Vector2(300, 24), new Vector2(0, 0.5f), spacing: 30f);
            float y = -130f, step = 122f, cw = 560f, colW = 980f;
            string[] rows = { "カメラ|CAMERA", "視点感度|LOOK SENSITIVITY", "上下反転|INVERT LOOK", "画質|QUALITY", "字幕|SUBTITLES", "音量|VOLUME" };
            for (int i = 0; i < rows.Length; i++) { var p = rows[i].Split('|'); Row(col, y - step * i, p[0], p[1], colW); }
            RectTransform ctl(int i) => Rect("Ctl" + i, col, new Vector2(1, 1), new Vector2(0, y - step * i + 2), new Vector2(cw, 70), new Vector2(1, 0.5f));
            menu.cameraMode = Segmented(ctl(0), "CameraMode", new Vector2(0, 0), cw, "三人称 <size=62%>TPP</size>", "一人称 <size=62%>FPP</size>");
            menu.sensitivity = MakeSlider(ctl(1), "Sensitivity", new Vector2(0, 0), cw, 0.2f, 3f, out menu.sensitivityValue);
            menu.invertY = Segmented(ctl(2), "InvertY", new Vector2(0, 0), cw, "オフ <size=62%>OFF</size>", "オン <size=62%>ON</size>");
            menu.quality = Segmented(ctl(3), "Quality", new Vector2(0, 0), cw, "低 <size=62%>LOW</size>", "中 <size=62%>MED</size>", "高 <size=62%>HIGH</size>");
            menu.subtitles = Segmented(ctl(4), "Subtitles", new Vector2(0, 0), cw, "オフ <size=62%>OFF</size>", "オン <size=62%>ON</size>");
            menu.volume = MakeSlider(ctl(5), "Volume", new Vector2(0, 0), cw, 0f, 1f, out menu.volumeValue);
            Txt("Saved", panel, "設定は自動で保存されます  ·  <size=85%>Settings are saved automatically</size>", false, 17, A(UITheme.TextColor, 0.45f), TextAlignmentOptions.Right, new Vector2(1, 0), new Vector2(-150, 120), new Vector2(900, 30), new Vector2(1, 0.5f));
        }
    }
}
