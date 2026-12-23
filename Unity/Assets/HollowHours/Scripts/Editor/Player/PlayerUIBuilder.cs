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
            "一時停止再開退出戻設定画質字幕音量視点感度上下反転三人称低中高押長走解放引切離車両終点列車停止救助開閉電源遮断器動作保存自" +
            "表示操作音文字大小標準特背景色覚揺振配置編集全体楽効果環境声印猶予残日目夜明昼夕狩人倒起影仲間読込中試練加速";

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

            // contextual Action icons (IInteractable.Anim)
            WriteSprite("icon_hand", I, I, FromSdf((x, y) => Mathf.Min(        // generic use: diamond outline + dot
                Mathf.Abs((Mathf.Abs(x - 0.5f) + Mathf.Abs(y - 0.5f)) * 0.7071f - 0.17f) - w * 0.5f,
                Circle(x, y, 0.5f, 0.5f, 0.06f)), I));
            WriteSprite("icon_press", I, I, FromSdf((x, y) => Mathf.Min(Mathf.Min(  // button on a plate, chevron pressing down
                Polyline(x, y, w, 0.22f, 0.26f, 0.78f, 0.26f),
                Ring(x, y, 0.5f, 0.44f, 0.13f, w)),
                Polyline(x, y, w, 0.38f, 0.82f, 0.5f, 0.7f, 0.62f, 0.82f)), I));
            WriteSprite("icon_pull", I, I, FromSdf((x, y) => Mathf.Min(Mathf.Min(   // lever: base, arm, knob
                Polyline(x, y, w, 0.2f, 0.26f, 0.64f, 0.26f),
                Polyline(x, y, w, 0.36f, 0.26f, 0.64f, 0.7f)),
                Circle(x, y, 0.67f, 0.74f, 0.075f)), I));
            WriteSprite("icon_pickup", I, I, FromSdf((x, y) => Mathf.Min(Mathf.Min( // open tray + arrow up
                Polyline(x, y, w, 0.24f, 0.44f, 0.24f, 0.22f, 0.76f, 0.22f, 0.76f, 0.44f),
                Polyline(x, y, w, 0.5f, 0.34f, 0.5f, 0.8f)),
                Polyline(x, y, w, 0.36f, 0.66f, 0.5f, 0.8f, 0.64f, 0.66f)), I));
            WriteSprite("icon_revive", I, I, FromSdf((x, y) => Mathf.Min(           // cross
                Polyline(x, y, w * 1.5f, 0.5f, 0.24f, 0.5f, 0.76f),
                Polyline(x, y, w * 1.5f, 0.24f, 0.5f, 0.76f, 0.5f)), I));
            WriteSprite("icon_push", I, I, FromSdf((x, y) => Mathf.Min(Mathf.Min(   // arrow into a wall
                Polyline(x, y, w, 0.76f, 0.22f, 0.76f, 0.78f),
                Polyline(x, y, w, 0.2f, 0.5f, 0.6f, 0.5f)),
                Polyline(x, y, w, 0.47f, 0.36f, 0.61f, 0.5f, 0.47f, 0.64f)), I));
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
            Theme.iconHand = Sp("icon_hand"); Theme.iconPress = Sp("icon_press"); Theme.iconPull = Sp("icon_pull");
            Theme.iconPickUp = Sp("icon_pickup"); Theme.iconRevive = Sp("icon_revive"); Theme.iconPush = Sp("icon_push");
            Theme.sansShadow = _sansShadow;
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
        // Sizes in reference px (1 px = 1 device px on a 1080-tall phone; ≈ 0.061 mm). Minimum touch target ≈ 150 px (9 mm).
        static readonly Color W = Color.white;
        static Color A(Color c, float a) { c.a = a; return c; }
        static readonly Color Ink = UITheme.TextColor;
        static readonly Color InkDim = new Color32(0xE8, 0xE6, 0xE1, 0xB4);
        static readonly Color InkFaint = new Color32(0xE8, 0xE6, 0xE1, 0x70);

        static TouchHUD.HudButton Button(Transform parent, TouchButton id, Vector2 anchor, Vector2 pos, float d, Sprite icon, float iconScale = 0.46f)
        {
            var rt = Rect("Btn_" + id, parent, anchor, pos, new Vector2(d, d));
            var g = rt.gameObject.AddComponent<CanvasGroup>(); g.alpha = 0.32f; g.blocksRaycasts = false; g.interactable = false;
            ImgChild("Back", rt, Theme.disc, new Color(0, 0, 0, 0.42f), d);
            var fill = ImgChild("Fill", rt, Theme.disc, A(W, 0.06f), d);
            var ring = ImgChild("Ring", rt, Theme.ring, A(W, 0.9f), d);
            var ic = icon != null ? ImgChild("Icon", rt, icon, A(W, 0.96f), d * iconScale) : null;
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
            var rest = Rect("JoystickRest", controls, BL, new Vector2(300, 270), Vector2.zero);
            hud.joystickRest = rest;
            var joy = Rect("Joystick", controls, BL, new Vector2(300, 270), new Vector2(260, 260));
            hud.joystick = joy;
            var jg = joy.gameObject.AddComponent<CanvasGroup>(); jg.alpha = 0.32f; jg.blocksRaycasts = false; hud.joystickGroup = jg;
            ImgChild("Base", joy, Theme.disc, new Color(0, 0, 0, 0.3f), 236);
            ImgChild("Ring", joy, Theme.ring, A(W, 0.8f), 236);
            for (int i = 0; i < 4; i++)
            {
                float ang = i * 90f;
                var t = Rect("Tick" + i, joy, C, Quaternion.Euler(0, 0, ang) * new Vector2(0, 98), new Vector2(5, 15));
                t.localRotation = Quaternion.Euler(0, 0, ang);
                Img(t, Theme.tick, A(W, 0.5f));
            }
            var sprintRing = ImgChild("SprintRing", joy, Theme.ringBold, A(W, 0f), 264);
            hud.joystickSprintRing = sprintRing;
            hud.sprintLabel = Txt("SprintLabel", joy, "走る  <size=72%><cspace=0.18em>SPRINT</cspace></size>", false, 28, A(W, 0f), TextAlignmentOptions.Center, C, new Vector2(0, 168), new Vector2(320, 44), shadow: true);
            hud.sprintLabel.alpha = 0f;
            var knob = Rect("Knob", joy, C, Vector2.zero, new Vector2(110, 110));
            Img(knob, Theme.discSoft, A(W, 0.5f));
            ImgChild("Core", knob, Theme.disc, A(W, 0.88f), 62);
            hud.joystickKnob = knob;

            // right thumb cluster: Action biggest and most central to the thumb arc; Jump at the thumb's rest; Crouch above
            // Jump; Camera toggle out of the way above Action. Prompt reads to the left of Action.
            var bAction = Button(controls, TouchButton.Action, BR, new Vector2(-312, 236), 190, Theme.iconHand, 0.4f);
            var glow = Rect("Glow", bAction.rect, C, Vector2.zero, new Vector2(360, 360));
            glow.SetAsFirstSibling();
            hud.actionGlow = Img(glow, Theme.glow, A(W, 0f));
            var hold = ImgChild("HoldRing", bAction.rect, Theme.ringBold, A(W, 1f), 222);
            hold.type = Image.Type.Filled; hold.fillMethod = Image.FillMethod.Radial360; hold.fillOrigin = (int)Image.Origin360.Top; hold.fillClockwise = true; hold.fillAmount = 0f;
            hud.holdRing = hold;
            var bJump = Button(controls, TouchButton.Jump, BR, new Vector2(-122, 150), 150, Theme.iconJump);
            var bCrouch = Button(controls, TouchButton.Crouch, BR, new Vector2(-118, 350), 132, Theme.iconCrouch);
            hud.crouchIcon = bCrouch.icon;
            var bCam = Button(controls, TouchButton.Camera, BR, new Vector2(-300, 470), 112, Theme.iconTPP, 0.42f);
            bCam.icon.rectTransform.anchoredPosition = new Vector2(0, 11);
            hud.cameraIcon = bCam.icon;
            hud.cameraLabel = Txt("Label", bCam.rect, "TPP", false, 20, A(W, 0.92f), TextAlignmentOptions.Center, C, new Vector2(0, -30), new Vector2(100, 26), spacing: 8f);
            var bPause = Button(controls, TouchButton.Pause, TL, new Vector2(82, -74), 96, Theme.iconPause, 0.46f);
            hud.buttons = new[] { bAction, bJump, bCrouch, bCam, bPause };

            // ---------------- FPP centre dot
            var dot = Rect("CenterDot", safe, C, Vector2.zero, new Vector2(10, 10));
            var dg = dot.gameObject.AddComponent<CanvasGroup>(); dg.alpha = 0f; dg.blocksRaycasts = false;
            ImgChild("Shadow", dot, Theme.discSoft, new Color(0, 0, 0, 0.5f), 20);
            ImgChild("Dot", dot, Theme.disc, A(W, 0.95f), 8);
            hud.centerDot = dg;

            // ---------------- context prompt (TouchHUD.LayoutPrompt sizes and places the pieces at runtime)
            hud.promptAnchorTouch = Rect("PromptAnchorTouch", safe, BR, new Vector2(-441, 236), Vector2.zero);
            hud.promptAnchorDesktop = Rect("PromptAnchorDesktop", safe, C, new Vector2(80, -90), Vector2.zero);
            var prompt = Rect("Prompt", hud.promptAnchorTouch, C, Vector2.zero, Vector2.zero, new Vector2(1, 0.5f));
            var pg = prompt.gameObject.AddComponent<CanvasGroup>(); pg.alpha = 0f; pg.blocksRaycasts = false;
            hud.promptGroup = pg; hud.promptRoot = prompt;
            var back = Rect("Backdrop", prompt, new Vector2(1, 0.5f), Vector2.zero, new Vector2(560, 140), new Vector2(1, 0.5f));
            hud.promptBackdrop = Img(back, Theme.fadeLeft, new Color(0, 0, 0, 0.66f));
            hud.promptRule = Rect("Rule", prompt, new Vector2(1, 0.5f), new Vector2(-6, 0), new Vector2(2, 84), new Vector2(0.5f, 0.5f));
            Img(hud.promptRule, null, A(UITheme.AccentColor, 0.95f));
            hud.promptJP = Txt("JP", prompt, "", false, 38, Ink, TextAlignmentOptions.Right, new Vector2(1, 0.5f), new Vector2(-26, 18), new Vector2(600, 48), new Vector2(1, 0.5f), shadow: true);
            hud.promptEN = Txt("EN", prompt, "", false, 25, InkDim, TextAlignmentOptions.Right, new Vector2(1, 0.5f), new Vector2(-26, -24), new Vector2(600, 32), new Vector2(1, 0.5f), spacing: 2f, shadow: true);
            var cap = Rect("KeyCap", prompt, new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(64, 64), new Vector2(0, 0.5f));
            ImgChild("Back", cap, Theme.disc, new Color(0, 0, 0, 0.5f), 64);
            ImgChild("Ring", cap, Theme.ring, A(W, 0.9f), 64);
            var khr = ImgChild("HoldRing", cap, Theme.ringBold, A(W, 1f), 80);
            khr.type = Image.Type.Filled; khr.fillMethod = Image.FillMethod.Radial360; khr.fillOrigin = (int)Image.Origin360.Top; khr.fillAmount = 0f;
            hud.keyHoldRing = khr;
            hud.keyCapLabel = Txt("Key", cap, "E", false, 30, Ink, TextAlignmentOptions.Center, C, new Vector2(0, 1), new Vector2(64, 44));
            hud.keyCap = cap;
            cap.gameObject.SetActive(false);

            // ---------------- pause menu
            BuildPauseMenu(root.transform);

            Directory.CreateDirectory(Path.GetDirectoryName(HudPrefabPath));
            PrefabUtility.SaveAsPrefabAsset(root, HudPrefabPath);
            UnityEngine.Object.DestroyImmediate(root);
        }

        // ================================================================ pause / settings
        static ColorBlock Highlight()
        {
            var cb = ColorBlock.defaultColorBlock;
            cb.normalColor = new Color(1, 1, 1, 0f);
            cb.highlightedColor = new Color(1, 1, 1, 0.06f);
            cb.selectedColor = new Color(1, 1, 1, 0.09f);
            cb.pressedColor = new Color(1, 1, 1, 0.14f);
            cb.disabledColor = new Color(1, 1, 1, 0f);
            cb.fadeDuration = 0.08f;
            return cb;
        }

        /// <summary>A transparent hit area that shows a faint plate on hover / gamepad focus / press.</summary>
        static Image HitPlate(RectTransform rt)
        {
            var im = Img(rt, Theme.pill, W, raycast: true);
            im.type = Image.Type.Sliced;
            return im;
        }

        static HHSegmented Segmented(Transform parent, string name, float width, params string[] options)
        {
            var rt = Rect(name, parent, new Vector2(1, 0.5f), Vector2.zero, new Vector2(width, 80), new Vector2(1, 0.5f));
            var seg = rt.gameObject.AddComponent<HHSegmented>();
            float w = width / options.Length;
            var btns = new List<UnityEngine.UI.Button>(); var labels = new List<TextMeshProUGUI>();
            for (int i = 0; i < options.Length; i++)
            {
                var b = Rect("Opt" + i, rt, new Vector2(0, 0.5f), new Vector2(w * i + w * 0.5f, 0), new Vector2(w - 8, 76));
                var hit = HitPlate(b);
                var btn = b.gameObject.AddComponent<UnityEngine.UI.Button>(); btn.transition = Selectable.Transition.ColorTint; btn.colors = Highlight(); btn.targetGraphic = hit;
                var t = Txt("Label", b, options[i], false, 30, Ink, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f), new Vector2(0, 4), new Vector2(w, 44));
                btns.Add(btn); labels.Add(t);
            }
            var ind = Rect("Indicator", rt, new Vector2(0, 0.5f), new Vector2(w * 0.5f, -28), new Vector2(80, 3));
            Img(ind, null, Ink);
            seg.options = btns.ToArray(); seg.labels = labels.ToArray(); seg.indicator = ind;
            return seg;
        }

        static Slider MakeSlider(Transform parent, string name, float width, float min, float max, out TextMeshProUGUI valueText)
        {
            var rt = Rect(name, parent, new Vector2(1, 0.5f), Vector2.zero, new Vector2(width, 80), new Vector2(1, 0.5f));
            var hitImg = HitPlate(rt); // the whole row grabs the drag (phones) and shows gamepad focus
            float tw = width - 170f;
            var track = Rect("Track", rt, new Vector2(0, 0.5f), new Vector2(24, 0), new Vector2(tw, 4), new Vector2(0, 0.5f));
            Img(track, null, A(W, 0.2f));
            var fillArea = Rect("FillArea", rt, new Vector2(0, 0.5f), new Vector2(24, 0), new Vector2(tw, 4), new Vector2(0, 0.5f));
            var fill = Stretch("Fill", fillArea); Img(fill, null, A(W, 0.88f));
            fill.sizeDelta = Vector2.zero;
            var handleArea = Rect("HandleArea", rt, new Vector2(0, 0.5f), new Vector2(24, 0), new Vector2(tw, 48), new Vector2(0, 0.5f));
            var handle = Rect("Handle", handleArea, new Vector2(0, 0.5f), Vector2.zero, new Vector2(40, 40));
            // the Slider stretches its handle to the full height of the handle area: size it as 40 x 40 within that
            handle.anchorMin = new Vector2(0, 0); handle.anchorMax = new Vector2(0, 1); handle.sizeDelta = new Vector2(40, 40 - 48);
            Img(handle, Theme.disc, Ink, raycast: true);
            ImgChild("Halo", handle, Theme.ring, A(W, 0.32f), 64);
            var s = rt.gameObject.AddComponent<Slider>();
            s.fillRect = fill; s.handleRect = handle; s.targetGraphic = hitImg; s.direction = Slider.Direction.LeftToRight;
            s.minValue = min; s.maxValue = max; s.transition = Selectable.Transition.ColorTint; s.colors = Highlight();
            valueText = Txt("Value", rt, "", false, 30, Ink, TextAlignmentOptions.Right, new Vector2(1, 0.5f), new Vector2(-16, 2), new Vector2(120, 44), new Vector2(1, 0.5f));
            valueText.text = "<mspace=0.6em>100%</mspace>";
            return s;
        }

        static RectTransform Row(Transform page, int i, string jp, string en, float width, float step)
        {
            float y = -step * i - step * 0.5f;
            Txt("JP_" + en, page, jp, false, 32, Ink, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(0, y + 15), new Vector2(520, 44), new Vector2(0, 0.5f));
            Txt("EN_" + en, page, en.ToUpperInvariant(), false, 20, InkDim, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(1, y - 22), new Vector2(520, 28), new Vector2(0, 0.5f), spacing: 12f);
            if (i > 0)
            {
                var rule = Rect("Rule_" + en, page, new Vector2(0, 1), new Vector2(0, -step * i), new Vector2(width, 1), new Vector2(0, 0.5f));
                Img(rule, null, A(W, 0.1f));
            }
            return Rect("Ctl_" + en, page, new Vector2(1, 1), new Vector2(0, y), new Vector2(640, 80), new Vector2(1, 0.5f));
        }

        static UnityEngine.UI.Button TextButton(Transform parent, string name, string jp, string en, Color c, Vector2 pos, out TextMeshProUGUI jpT, out TextMeshProUGUI enT, float width = 560f)
        {
            var rt = Rect(name, parent, new Vector2(0, 0), pos, new Vector2(width, 104), new Vector2(0, 0.5f));
            var hit = HitPlate(rt);
            var b = rt.gameObject.AddComponent<UnityEngine.UI.Button>();
            b.targetGraphic = hit; b.transition = Selectable.Transition.ColorTint; b.colors = Highlight();
            var mark = Rect("Mark", rt, new Vector2(0, 0.5f), new Vector2(22, 0), new Vector2(28, 3), new Vector2(0, 0.5f));
            Img(mark, null, c);
            jpT = Txt("JP", rt, jp, false, 38, c, TextAlignmentOptions.Left, new Vector2(0, 0.5f), new Vector2(72, 15), new Vector2(width - 90, 48), new Vector2(0, 0.5f));
            enT = Txt("EN", rt, en, false, 21, A(c, c.a * 0.7f), TextAlignmentOptions.Left, new Vector2(0, 0.5f), new Vector2(73, -25), new Vector2(width - 90, 28), new Vector2(0, 0.5f), spacing: 14f);
            return b;
        }

        static string Opt(string jp, string en) => $"{jp} <size=66%><color=#E8E6E1B4>{en}</color></size>";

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

            var dim = Stretch("Dim", go.transform); Img(dim, null, new Color(0.01f, 0.01f, 0.015f, 0.8f), raycast: true);
            var vig = Stretch("Vignette", go.transform); Img(vig, Theme.vignette, new Color(0, 0, 0, 0.55f));

            var safe = Stretch("SafeArea", go.transform); safe.gameObject.AddComponent<SafeAreaFitter>();
            var panel = Stretch("Panel", safe); menu.panel = panel;

            // ---- left column: title, note, actions
            Txt("Title", panel, "一時停止", true, 92, Ink, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(130, -150), new Vector2(700, 120), new Vector2(0, 0.5f), spacing: 4f);
            Txt("Sub", panel, "PAUSED", false, 24, InkDim, TextAlignmentOptions.Left, new Vector2(0, 1), new Vector2(134, -228), new Vector2(500, 34), new Vector2(0, 0.5f), spacing: 36f);
            var acc = Rect("Accent", panel, new Vector2(0, 1), new Vector2(134, -272), new Vector2(56, 3), new Vector2(0, 0.5f)); Img(acc, null, UITheme.AccentColor);
            var note = Txt("Note", panel, "夜は止まらない。仲間は進み続けている。\n<size=80%><color=#E8E6E1B4>The night does not pause. Your group keeps moving.</color></size>", false, 28, A(Ink, 0.85f), TextAlignmentOptions.TopLeft, new Vector2(0, 1), new Vector2(134, -340), new Vector2(700, 110), new Vector2(0, 0.5f));
            note.textWrappingMode = TextWrappingModes.Normal;

            menu.resumeButton = TextButton(panel, "Resume", "再開する", "RESUME", Ink, new Vector2(110, 380), out _, out _);
            menu.sealsButton = TextButton(panel, "Seals", "印", "SEALS", Ink, new Vector2(110, 260), out _, out _);
            menu.leaveButton = TextButton(panel, "Leave", "退出する", "LEAVE", UITheme.AccentColor, new Vector2(110, 140), out menu.leaveJP, out menu.leaveEN);

            // ---- right: settings card with tabs
            const float colW = 1220f, step = 104f;
            var col = menu.settingsCard = Rect("Settings", panel, new Vector2(1, 0.5f), new Vector2(-110, 0), new Vector2(colW + 96, 960), new Vector2(1, 0.5f));
            var plate = Stretch("Plate", col); Img(plate, Theme.pill, new Color(0.04f, 0.04f, 0.05f, 0.72f)).type = Image.Type.Sliced;
            var inner = Rect("Inner", col, new Vector2(0.5f, 1), new Vector2(0, -40), new Vector2(colW, 880), new Vector2(0.5f, 1));
            menu.tabs = Segmented(Rect("TabsHolder", inner, new Vector2(0, 1), new Vector2(0, -44), new Vector2(0, 0), new Vector2(0, 0.5f)), "Tabs", 780,
                Opt("表示", "DISPLAY"), Opt("操作", "CONTROLS"), Opt("音", "AUDIO"));
            var tabsRt = (RectTransform)menu.tabs.transform; tabsRt.anchorMin = tabsRt.anchorMax = new Vector2(0, 0.5f); tabsRt.pivot = new Vector2(0, 0.5f); tabsRt.anchoredPosition = Vector2.zero;
            var tabRule = Rect("TabRule", inner, new Vector2(0, 1), new Vector2(0, -96), new Vector2(colW, 1), new Vector2(0, 0.5f)); Img(tabRule, null, A(W, 0.18f));
            Txt("TabHint", inner, "LB / RB", false, 20, InkFaint, TextAlignmentOptions.Right, new Vector2(1, 1), new Vector2(0, -44), new Vector2(200, 30), new Vector2(1, 0.5f), spacing: 10f);

            RectTransform Page(string name, int rows = 7, float rowStep = step)
            {
                var p = Rect(name, inner, new Vector2(0, 1), new Vector2(0, -120), new Vector2(colW, rowStep * rows), new Vector2(0, 1));
                p.gameObject.AddComponent<CanvasGroup>();
                var up = p.gameObject.AddComponent<UIPanel>(); up.rise = 10f; up.fadeIn = 0.18f; up.fadeOut = 0.1f;
                return p;
            }
            string OffOn0 = Opt("オフ", "OFF"), OffOn1 = Opt("オン", "ON");

            var display = Page("Display");
            menu.quality = Segmented(Row(display, 0, "画質", "Graphics", colW, step), "Quality", 640, Opt("低", "LOW"), Opt("中", "MED"), Opt("高", "HIGH"));
            menu.textSize = Segmented(Row(display, 1, "文字の大きさ", "Text size", colW, step), "TextSize", 640, Opt("小", "S"), Opt("標準", "M"), Opt("大", "L"), Opt("特大", "XL"));
            menu.subtitles = Segmented(Row(display, 2, "字幕", "Subtitles", colW, step), "Subtitles", 640, OffOn0, OffOn1);
            menu.subtitleSize = Segmented(Row(display, 3, "字幕の大きさ", "Subtitle size", colW, step), "SubtitleSize", 640, Opt("小", "S"), Opt("標準", "M"), Opt("大", "L"));
            menu.subtitleBackdrop = Segmented(Row(display, 4, "字幕の背景", "Subtitle background", colW, step), "SubtitleBackdrop", 640, OffOn0, OffOn1);
            menu.colourAssist = Segmented(Row(display, 5, "色覚サポート", "Colour assist", colW, step), "ColourAssist", 640, OffOn0, OffOn1);
            menu.shake = MakeSlider(Row(display, 6, "画面の揺れ", "Screen shake", colW, step), "Shake", 640, 0f, 1f, out menu.shakeValue);

            // 8 rows: a tighter step (92) keeps the last one clear of the "saved automatically" footer
            const float cStep = 92f;
            var controls = Page("Controls", 8, cStep);
            menu.cameraMode = Segmented(Row(controls, 0, "カメラ", "Camera", colW, cStep), "CameraMode", 640, Opt("三人称", "TPP"), Opt("一人称", "FPP"));
            menu.sensitivity = MakeSlider(Row(controls, 1, "視点感度", "Look sensitivity", colW, cStep), "Sensitivity", 640, 0.2f, 3f, out menu.sensitivityValue);
            menu.lookAccel = MakeSlider(Row(controls, 2, "視点の加速", "Look acceleration", colW, cStep), "LookAccel", 640, 0f, 1f, out menu.lookAccelValue);
            menu.invertY = Segmented(Row(controls, 3, "上下反転", "Invert look", colW, cStep), "InvertY", 640, OffOn0, OffOn1);
            menu.controlScale = MakeSlider(Row(controls, 4, "ボタンの大きさ", "Button size", colW, cStep), "ControlScale", 640, 0.8f, 1.3f, out menu.controlScaleValue);
            menu.controlOpacity = MakeSlider(Row(controls, 5, "ボタンの濃さ", "Button opacity", colW, cStep), "ControlOpacity", 640, 0.12f, 0.6f, out menu.controlOpacityValue);
            menu.haptics = Segmented(Row(controls, 6, "振動", "Vibration", colW, cStep), "Haptics", 640, OffOn0, OffOn1);
            var editHolder = Row(controls, 7, "ボタン配置", "Button layout", colW, cStep);
            var edit = Rect("EditLayout", editHolder, new Vector2(1, 0.5f), Vector2.zero, new Vector2(320, 80), new Vector2(1, 0.5f));
            var editHit = HitPlate(edit); editHit.color = W;
            var editBtn = edit.gameObject.AddComponent<UnityEngine.UI.Button>(); editBtn.targetGraphic = editHit; editBtn.transition = Selectable.Transition.ColorTint;
            var ecb = Highlight(); ecb.normalColor = new Color(1, 1, 1, 0.08f); editBtn.colors = ecb;
            Txt("Label", edit, Opt("編集する", "EDIT"), false, 30, Ink, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f), new Vector2(0, 2), new Vector2(320, 44));
            menu.editLayout = editBtn;

            var audio = Page("Audio");
            menu.volume = MakeSlider(Row(audio, 0, "全体の音量", "Master volume", colW, step), "Volume", 640, 0f, 1f, out menu.volumeValue);
            string[,] buses = { { "音楽", "Music" }, { "効果音", "Effects" }, { "環境音", "Ambience" }, { "声", "Voice" }, { "操作音", "Interface" } };
            menu.busVolumes = new Slider[5]; menu.busValues = new TextMeshProUGUI[5];
            for (int i = 0; i < 5; i++)
                menu.busVolumes[i] = MakeSlider(Row(audio, i + 1, buses[i, 0], buses[i, 1], colW, step), "Bus" + buses[i, 1], 640, 0f, 1f, out menu.busValues[i]);

            menu.pages = new[] { display, controls, audio };
            Txt("Saved", inner, "設定は自動で保存されます  ·  <size=85%>Saved automatically</size>", false, 22, InkFaint, TextAlignmentOptions.Right, new Vector2(1, 0), new Vector2(0, 10), new Vector2(900, 30), new Vector2(1, 0.5f));
        }
    }
}
