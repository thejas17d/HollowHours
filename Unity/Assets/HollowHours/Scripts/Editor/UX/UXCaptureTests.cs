// Hollow Hours — ux owner's screen captures (Unity Test Framework, EditMode-hosted [UnityTest]s that enter Play Mode,
// like PlayerPlayModeTests). Every screen and HUD state is rendered at the Pixel 10a's landscape resolution (2424×1080,
// with a simulated punch-hole inset on the left) and, with HH_UX_RES=all, also at 16:9 (1920×1080) and 20:9 (2400×1080).
// Overlay canvases are switched to Screen Space - Camera on the rendering camera for the shot (batchmode has no game view).
//
// Output: art/renders/ux/<HH_UX_TAG or "after">/<test>_<state>[_<res>].png
// Batch:  set HH_UX_CAPTURE=1 (Title loads its backdrop in batchmode), HH_UX_TAG=before|after, HH_UX_RES=pixel|all, then
//         Unity -batchmode -projectPath Unity -runTests -testPlatform EditMode
//               -testFilter "HollowHours.EditorTools.UXCaptureTests.A_Title" -testResults <xml> -logFile <log>
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using HollowHours.Player;
using HollowHours.UI;
using NUnit.Framework;
using Unity.Netcode;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;

namespace HollowHours.EditorTools
{
    public class UXCaptureTests
    {
        struct Res { public string name; public int w, h; public float insetL, insetR; }
        static readonly Res Pixel = new Res { name = "pixel", w = 2424, h = 1080, insetL = 110f };
        static readonly Res[] Extra =
        {
            new Res { name = "16x9", w = 1920, h = 1080 },
            new Res { name = "20x9", w = 2400, h = 1080 },
        };

        static string Tag => Environment.GetEnvironmentVariable("HH_UX_TAG") is string t && t.Length > 0 ? t : "after";
        static bool AllRes => Environment.GetEnvironmentVariable("HH_UX_RES") == "all";
        static string OutDir => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "ux", Tag));

        string _prefix = "";
        readonly List<string> _shots = new List<string>();
        RenderTexture _rt, _worldRt;
        Camera _tempCam, _uiCam;
        UnityEngine.UI.RawImage _worldImage;

        /// <summary>
        /// Two passes, like the game: the world camera renders (with its post-processing) into _worldRt; then a UI-only
        /// camera parked far from the world draws that image full-screen behind every canvas, the canvases on top.
        /// Canvases sit 1 m in front of the UI camera, so no world depth, near plane or world post-processing can touch
        /// them (TitleCamera's 0.05 m near plane made TMP labels and gradients vanish when they sat 7 cm in front of it).
        /// </summary>
        Camera UiCam()
        {
            if (_uiCam != null) return _uiCam;
            var go = new GameObject("UXCaptureUICam");
            go.transform.position = new Vector3(0f, -20000f, 0f);
            _uiCam = go.AddComponent<Camera>();
            _uiCam.depth = 90f;
            _uiCam.clearFlags = CameraClearFlags.SolidColor; _uiCam.backgroundColor = Color.black;
            _uiCam.cullingMask = 1 << 5;
            _uiCam.nearClipPlane = 0.3f; _uiCam.farClipPlane = 10f;
            _uiCam.allowHDR = false; _uiCam.allowMSAA = false;
            var d = _uiCam.GetUniversalAdditionalCameraData();
            d.renderPostProcessing = false; d.antialiasing = AntialiasingMode.None;
            // the world image, behind every other canvas
            var bg = new GameObject("UXCaptureWorld", typeof(RectTransform));
            bg.layer = 5;
            var cv = bg.AddComponent<Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceCamera; cv.worldCamera = _uiCam; cv.planeDistance = 2f; cv.sortingOrder = -30000;
            var img = new GameObject("Image", typeof(RectTransform));
            img.layer = 5; img.transform.SetParent(bg.transform, false);
            var ir = (RectTransform)img.transform; ir.anchorMin = Vector2.zero; ir.anchorMax = Vector2.one; ir.offsetMin = ir.offsetMax = Vector2.zero;
            _worldImage = img.AddComponent<UnityEngine.UI.RawImage>(); _worldImage.raycastTarget = false;
            return _uiCam;
        }

        // ================================================================ helpers
        static IEnumerator Frames(int n)
        {
            int target = Time.frameCount + n, guard = 0;
            while (Time.frameCount < target && guard++ < n * 400 + 2000) yield return null;
        }
        static IEnumerator Seconds(float s) => Frames(Mathf.Max(1, Mathf.RoundToInt(s * 30f)));

        static IEnumerator Until(Func<bool> cond, float maxSeconds)
        {
            int frames = Mathf.RoundToInt(maxSeconds * 30f);
            for (int i = 0; i < frames && !SafeBool(cond); i++) yield return Frames(1);
        }
        static bool SafeBool(Func<bool> f) { try { return f(); } catch { return false; } }

        /// <summary>Call a static/instance method if the current code has it (captures run against old and new UI code).</summary>
        static object Call(object target, Type t, string method, params object[] args)
        {
            if (t == null) return null;
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance))
                if (m.Name == method && m.GetParameters().Length == args.Length)
                {
                    try { return m.Invoke(m.IsStatic ? null : target, args); }
                    catch (Exception e) { Debug.LogWarning($"[UXCapture] {t.Name}.{method}: {e.InnerException?.Message ?? e.Message}"); return null; }
                }
            return null;
        }
        static Type T(string name) => typeof(GameHUD).Assembly.GetType(name);

        static void SetScreen(Res r)
        {
            var ui = T("HollowHours.UI.UIScreen");
            if (ui == null) return;
            var safe = new Rect(r.insetL, 0, r.w - r.insetL - r.insetR, r.h);
            Call(null, ui, "SetOverride", new Vector2(r.w, r.h), safe);
        }

        Camera PickCamera()
        {
            Camera best = null;
            foreach (var c in Camera.allCameras)
            {
                if (c == null || !c.enabled || !c.gameObject.activeInHierarchy || c == _tempCam || c == _uiCam) continue;
                if (c.targetTexture != null && c.targetTexture != _rt) continue;
                if (best == null || c.depth > best.depth) best = c;
            }
            if (best != null) return best;
            if (_tempCam == null)
            {
                var go = new GameObject("UXCaptureCam");
                _tempCam = go.AddComponent<Camera>();
                _tempCam.clearFlags = CameraClearFlags.SolidColor; _tempCam.backgroundColor = new Color(0.02f, 0.02f, 0.025f);
                _tempCam.cullingMask = 0;
            }
            return _tempCam;
        }

        static void BindCanvases(Camera cam)
        {
            foreach (var c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include))
            {
                if (c == null || !c.isRootCanvas) continue;
                if (c.renderMode == RenderMode.WorldSpace || c.gameObject.name == "UXCaptureWorld") continue;
                c.renderMode = RenderMode.ScreenSpaceCamera;
                c.worldCamera = cam;
                c.planeDistance = 1f;
            }
        }

        static void LogState(string name)
        {
            try
            {
                var hud = GameHUD.Instance; var rig = CameraRig.Instance; var th = TouchHUD.Instance;
                float pa = th != null ? (float)(typeof(TouchHUD).GetField("_promptAlpha", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(th) ?? -1f) : -1f;
                Debug.Log($"[UXCapture] state {name}: gameplay={(hud != null && hud.GameplayVisible)} pause={PauseMenuEvents.IsOpen} cine={HollowHours.Story.StoryState.Cinematic} graceHidden={HollowHours.Story.StoryState.GraceHidden} " +
                          $"rig={(rig != null ? rig.Mode + "/" + rig.FirstPersonWeight.ToString("0.00") + " spect=" + rig.IsSpectating : "none")} promptA={pa:0.00} vit={(PlayerVitals.Local != null ? PlayerVitals.Local.State.ToString() : "none")}");
            }
            catch (Exception e) { Debug.Log("[UXCapture] state " + name + " failed: " + e.Message); }
        }

        IEnumerator Shot(string name, bool multiRes = false)
        {
            LogState(name);
            var list = new List<Res> { Pixel };
            if (multiRes && AllRes) list.AddRange(Extra);
            foreach (var r in list)
            {
                SetScreen(r);
                var ui = UiCam();
                if (_rt == null || _rt.width != r.w || _rt.height != r.h)
                {
                    foreach (var c in Camera.allCameras) if (c != null && (c.targetTexture == _rt || c.targetTexture == _worldRt)) c.targetTexture = null;
                    if (_rt != null) UnityEngine.Object.DestroyImmediate(_rt);
                    if (_worldRt != null) UnityEngine.Object.DestroyImmediate(_worldRt);
                    _rt = new RenderTexture(r.w, r.h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    _worldRt = new RenderTexture(r.w, r.h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                }
                ui.targetTexture = _rt;
                BindCanvases(ui);
                yield return Frames(3); // canvases re-layout for the new size / safe area
                var cam = PickCamera();
                BindCanvases(ui);
                // pass 1: the world (its own post-processing), pass 2: the UI over it
                var keepTarget = cam.targetTexture;
                cam.targetTexture = _worldRt;
                cam.Render();
                cam.targetTexture = keepTarget;
                _worldImage.texture = _worldRt;
                ui.targetTexture = _rt;
                Canvas.ForceUpdateCanvases();
                if (name == "main" && r.name == "pixel") DumpTexts(cam);
                ui.Render();
                var prev = RenderTexture.active; RenderTexture.active = _rt;
                var tex = new Texture2D(r.w, r.h, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, r.w, r.h), 0, 0); tex.Apply();
                RenderTexture.active = prev;
                Directory.CreateDirectory(OutDir);
                string file = _prefix + name + (r.name == "pixel" ? "" : "_" + r.name) + ".png";
                File.WriteAllBytes(Path.Combine(OutDir, file), tex.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(tex);
                _shots.Add(file);
                Debug.Log("[UXCapture] shot " + file);
            }
            SetScreen(Pixel);
        }

        static void DumpTexts(Camera cam)
        {
            if (cam != null) Debug.Log($"[UXCapture] cam '{cam.name}' depth={cam.depth} mask={cam.cullingMask} near={cam.nearClipPlane} far={cam.farClipPlane} ortho={cam.orthographic} pos={cam.transform.position}");
            int n = 0;
            foreach (var t in UnityEngine.Object.FindObjectsByType<TMPro.TMP_Text>(FindObjectsSortMode.None))
            {
                if (!t.isActiveAndEnabled || string.IsNullOrEmpty(t.text) || n++ > 8) continue;
                var c = t.canvas;
                Debug.Log($"[UXCapture] TMP '{t.name}' text='{t.text}' font={(t.font != null ? t.font.name : "null")} mat={(t.fontSharedMaterial != null ? t.fontSharedMaterial.shader.name : "null")} col={t.color} alpha={t.canvasRenderer.GetInheritedAlpha()} size={t.rectTransform.rect.size} chars={t.textInfo?.characterCount} verts={t.mesh?.vertexCount} layer={t.gameObject.layer} z={t.transform.position} canvas={(c != null ? c.name + "/" + c.renderMode + "/pd" + c.planeDistance + "/cam" + (c.worldCamera != null ? c.worldCamera.name : "null") : "none")} atlas={(t.font != null && t.font.atlasTexture != null ? t.font.atlasTexture.width + "x" + t.font.atlasTexture.height : "null")}");
            }
            foreach (var t in UnityEngine.Object.FindObjectsByType<UnityEngine.UI.Text>(FindObjectsSortMode.None))
                if (t.isActiveAndEnabled && n++ < 12) Debug.Log($"[UXCapture] Text '{t.name}' text='{t.text}' font={(t.font != null ? t.font.name : "null")}");
            Debug.Log($"[UXCapture] TMP settings={Resources.Load<TMPro.TMP_Settings>("TMP Settings") != null} theme={HollowHours.UI.UITheme.Current != null} sans={(HudKit.Sans != null ? HudKit.Sans.name : "null")}");
        }

        void Teardown()
        {
            Time.captureFramerate = 0;
            TouchHUD.ForceTouchControls = false;
            ThreatCue.PreviewLevel = -1f;
            NetLaunchArgs.Prologue = null;
            InputHub.Simulation = null;
            foreach (var c in Camera.allCameras) if (c != null && c.targetTexture == _rt) c.targetTexture = null;
            if (_rt != null) UnityEngine.Object.DestroyImmediate(_rt);
            if (_tempCam != null) UnityEngine.Object.DestroyImmediate(_tempCam.gameObject);
            if (_uiCam != null) UnityEngine.Object.DestroyImmediate(_uiCam.gameObject);
            if (_worldImage != null) UnityEngine.Object.DestroyImmediate(_worldImage.canvas.rootCanvas.gameObject);
            if (_worldRt != null) UnityEngine.Object.DestroyImmediate(_worldRt);
            Call(null, T("HollowHours.UI.UIScreen"), "ClearOverride");
        }

        IEnumerator Run(IEnumerator body)
        {
            while (true)
            {
                bool more;
                try { more = body.MoveNext(); }
                catch (Exception e) { Debug.LogException(e); break; }
                if (!more) break;
                yield return body.Current;
            }
        }

        // the captures play real nights (Grace, Seals, first-time hints): keep the developer's own save untouched
        static string BackupDir => Path.Combine("C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/ux", "save_backup");
        static void BackupSave()
        {
            if (Directory.Exists(BackupDir) && Directory.GetFiles(BackupDir).Length > 0) RestoreSave(); // a crashed run left one
            Directory.CreateDirectory(BackupDir);
            foreach (var f in Directory.GetFiles(Application.persistentDataPath, "hollowhours_save*"))
                File.Copy(f, Path.Combine(BackupDir, Path.GetFileName(f)), true);
        }
        static void RestoreSave()
        {
            if (!Directory.Exists(BackupDir)) return;
            foreach (var f in Directory.GetFiles(Application.persistentDataPath, "hollowhours_save*")) File.Delete(f);
            foreach (var f in Directory.GetFiles(BackupDir)) File.Copy(f, Path.Combine(Application.persistentDataPath, Path.GetFileName(f)), true);
            Directory.Delete(BackupDir, true);
        }

        // EnterPlayMode must be yielded from the test method itself (a nested enumerator is not seen by the runner)
        static void Prepare(string scene)
        {
            LogAssert.ignoreFailingMessages = true;
            BackupSave();
            EditorSceneManager.OpenScene(scene);
        }

        void AfterEnter(string prefix)
        {
            LogAssert.ignoreFailingMessages = true;
            _prefix = prefix;
            Time.captureFramerate = 30;
            SetScreen(Pixel);
        }

        IEnumerator WaitForPlayer()
        {
            yield return Until(() => CameraRig.Instance != null && CameraRig.Instance.AttachedPlayer != null && PlayerVitals.Local != null && PlayerVitals.Local.IsSpawned, 40f);
            TouchHUD.ForceTouchControls = true;
            InputHub.Simulation = new SimulatedInput();
            foreach (var ps in UnityEngine.Object.FindObjectsByType<ParticleSystem>()) ps.Simulate(1.5f, true, false);
            yield return Seconds(1.5f);
        }

        // ================================================================ A: Title
        [UnityTest, Timeout(900000)]
        public IEnumerator A_Title()
        {
            Prepare("Assets/HollowHours/Scenes/Title.unity");
            yield return new EnterPlayMode();
            AfterEnter("title_");
            yield return Run(TitleBody());
            Teardown();
            yield return new ExitPlayMode();
            RestoreSave();
        }

        IEnumerator TitleBody()
        {
            yield return Until(() => UnityEngine.Object.FindAnyObjectByType<TitleScreen>() != null, 20f);
            var title = UnityEngine.Object.FindAnyObjectByType<TitleScreen>();
            yield return Seconds(6f); // backdrop + intro
            yield return Shot("main", true);
            foreach (var p in new[] { "solo", "host", "join", "survivor", "credits" })
            {
                Call(title, typeof(TitleScreen), "Show", p);
                yield return Seconds(1.2f);
                yield return Shot(p, p == "survivor");
            }
            Call(title, typeof(TitleScreen), "Show", "main");
            yield return Seconds(0.8f);
            // settings: the shared settings menu (or the old fallback panel)
            Call(title, typeof(TitleScreen), "OpenSettings");
            yield return Seconds(1.2f);
            yield return Shot("settings", true);
            var pm = PauseMenu.Current;
            for (int tab = 1; tab < 3; tab++)
            {
                if (pm == null || Call(pm, typeof(PauseMenu), "SetTab", tab) == null && typeof(PauseMenu).GetMethod("SetTab") == null) break;
                yield return Seconds(0.8f);
                yield return Shot("settings_tab" + tab);
            }
            if (pm != null && pm.IsOpen) pm.Close();
            yield return Seconds(0.8f);
            HollowHours.Loop.SealsCodex.Open();
            yield return Seconds(1.2f);
            yield return Shot("seals", true);
            HollowHours.Loop.SealsCodex.Close();
            yield return Seconds(0.5f);
            // a failed join (status / error state)
            // the real flow: a busy status row while connecting, then the failure as a notice (which clears the row)
            Call(title, typeof(TitleScreen), "Show", "join");
            Call(title, typeof(TitleScreen), "SetStatus", "接続中…  <size=82%><color=#E8E6E1B4>Connecting to 192.168.1.20:7777…</color></size>");
            yield return Seconds(0.8f);
            yield return Shot("join_connecting");
            Call(title, typeof(TitleScreen), "ShowError", "接続できなかった", "Could not connect: the host was not found. Check the IP and that you are on the same Wi-Fi.");
            yield return Seconds(1f);
            yield return Shot("join_error");
            // lobby (a real LAN host)
            if (SessionService.Instance != null && SessionService.Instance.StartHostLan())
            {
                yield return Until(() => NetSession.Instance != null && NetSession.Instance.Members.Count > 0, 10f);
                Call(title, typeof(TitleScreen), "Show", "lobby");
                yield return Seconds(1.5f);
                yield return Shot("lobby", true);
                SessionService.Instance.Leave("ux capture");
                yield return Seconds(1f);
            }
        }

        // ================================================================ B: Alley (free roam HUD)
        [UnityTest, Timeout(900000)]
        public IEnumerator B_Alley()
        {
            Prepare("Assets/HollowHours/Scenes/CityTest_Alley01.unity");
            yield return new EnterPlayMode();
            AfterEnter("alley_");
            yield return Run(AlleyBody());
            Teardown();
            yield return new ExitPlayMode();
            RestoreSave();
        }

        IEnumerator AlleyBody()
        {
            yield return WaitForPlayer();
            var rig = CameraRig.Instance;
            var player = rig.AttachedPlayer;
            var sim = InputHub.Simulation;
            rig.SetLook(player.eulerAngles.y, 6f);
            yield return Seconds(2f);
            yield return Shot("explore", true);

            // director's story overlay + tutorial coach (visual review only; driven directly)
            var so = HollowHours.Story.StoryOverlay.Ensure();
            if (so != null)
            {
                so.Coach("move", "左スティック", "歩く", "Walk: drag anywhere on the left half.");
                yield return Seconds(1.2f);
                yield return Shot("story_coach", true);
                so.ClearCoach();
                so.Letterbox(true);
                so.Title("第一夜", "The first night", "渋谷・道玄坂裏", 6f);
                so.Stamp("23:41  渋谷", "23:41  Shibuya", 6f);
                yield return Seconds(1.6f);
                yield return Shot("story_title", true);
                so.HideTitle();
                so.Line("駅員", "次の電車は、まもなく到着します。", "The next train will arrive shortly.", 6f);
                var cat = HollowHours.Character.SurvivorCatalog.Load();
                var e = cat != null ? cat.Get(0) : null;
                if (e != null) so.IdCard(e, 6f);
                yield return Seconds(1.4f);
                yield return Shot("story_line_id");
                so.Phone("23:41", 6f);
                yield return Seconds(1.2f);
                yield return Shot("story_phone");
                so.ClearAll();
                so.Letterbox(false);
                yield return Seconds(1.5f);
            }

            sim.Move = new Vector2(0, 1f); sim.Sprint = true;
            yield return Seconds(1.2f);
            var hub = InputHub.Instance;
            hub.InjectTouch(7, UnityEngine.InputSystem.TouchPhase.Began, new Vector2(330, 300) * (1080f / 1080f));
            yield return Seconds(0.4f);
            yield return Shot("sprint");
            hub.InjectTouch(7, UnityEngine.InputSystem.TouchPhase.Ended, new Vector2(330, 300));
            sim.Move = Vector2.zero; sim.Sprint = false;
            yield return Seconds(1f);

            // a tap prompt, then a hold prompt mid-hold
            var tap = UIPreviewInteractable.Spawn(player, 1.0f, "シャッターを開ける", "Open the shutter", 0f, InteractAnim.PullLever);
            yield return Seconds(1.5f);
            yield return Shot("prompt_tap", true);
            UnityEngine.Object.Destroy(tap.gameObject);
            var hold = UIPreviewInteractable.Spawn(player, 1.0f, "配電盤を入れる", "Switch on the breaker", 3f, InteractAnim.PressButton);
            yield return Seconds(1.5f);
            sim.Action = true;
            yield return Seconds(1.4f);
            yield return Shot("prompt_hold");
            sim.Action = false;
            yield return Seconds(0.3f);
            UnityEngine.Object.Destroy(hold.gameObject);
            yield return Seconds(0.8f);

            // FPP
            rig.SetMode(CameraMode.FirstPerson);
            var fp = UIPreviewInteractable.Spawn(player, 1.0f, "缶を拾う", "Pick up the can", 0f, InteractAnim.PickUp);
            yield return Seconds(1.5f);
            yield return Shot("fpp_prompt");
            UnityEngine.Object.Destroy(fp.gameObject);
            rig.SetMode(CameraMode.ThirdPerson);
            yield return Seconds(1f);

            // notifications
            var hud = GameHUD.Instance;
            Subtitles.Say("車掌", "次は、終点です。お忘れ物のないよう、ご注意ください。", "The next stop is the last. Please make sure you have all your belongings.", 8f);
            hud.Toast("停電", "The lights are out.", 6f);
            Call(hud, typeof(GameHUD), "Hint", "ux_capture_hint_" + DateTime.Now.Ticks, "しゃがめば足音は消える。走れば響く。", "Crouching is silent. Sprinting carries.");
            yield return Seconds(1.6f);
            yield return Shot("subtitle_toast_hint", true);
            yield return Seconds(7f);

            // pause + settings tabs
            var pm = PauseMenu.Current;
            if (pm != null)
            {
                pm.Open();
                yield return Seconds(1f);
                yield return Shot("pause", true);
                for (int tab = 1; tab < 3; tab++)
                {
                    if (typeof(PauseMenu).GetMethod("SetTab") == null) break;
                    Call(pm, typeof(PauseMenu), "SetTab", tab);
                    yield return Seconds(0.8f);
                    yield return Shot("pause_tab" + tab);
                }
                pm.Close();
                yield return Seconds(1f);
            }
            // control layout editor
            var le = T("HollowHours.UI.HudLayoutEditor");
            if (le != null)
            {
                Call(null, le, "Open");
                yield return Seconds(1f);
                yield return Shot("layout_editor", true);
                Call(null, le, "Close");
                yield return Seconds(0.8f);
            }

            // downed, being revived, then up again
            var me = PlayerVitals.Local;
            me.ServerDown("ux capture");
            yield return Seconds(2.2f);
            yield return Shot("downed", true);
            yield return Seconds(4f);
            yield return Shot("downed_selfrevive");
            me.ServerRevive();
            yield return Seconds(3f);

            // dead → Shade
            me.ServerKill("線路に落ちた");
            yield return Seconds(1.5f);
            yield return Shot("dead");
            yield return Until(() => me.State == VitalState.Shade, 8f);
            yield return Seconds(1.5f);
            yield return Shot("shade");
        }

        // ================================================================ C: Last Train (practice) — trial HUD + result
        [UnityTest, Timeout(900000)]
        public IEnumerator C_Train()
        {
            Prepare("Assets/HollowHours/Scenes/LastTrain.unity");
            yield return new EnterPlayMode();
            AfterEnter("train_");
            yield return Run(TrainBody());
            Teardown();
            yield return new ExitPlayMode();
            RestoreSave();
        }

        IEnumerator TrainBody()
        {
            yield return WaitForPlayer();
            yield return Seconds(5f); // intro fade
            yield return Shot("hud", true);
            // threat / downed overlay over a bright interior
            var t = HollowHours.Trials.TrialController.Active;
            yield return Seconds(3f);
            yield return Shot("hud_later");
            if (t != null)
            {
                var m = typeof(HollowHours.Trials.TrialController).GetMethod("ServerClear", BindingFlags.Instance | BindingFlags.NonPublic);
                m?.Invoke(t, new object[] { "列車は止まった。全員が生き延びた。", "The train stopped. Everyone made it." });
                yield return Seconds(2.5f);
                yield return Shot("result_clear", true);
                // the campaign version of the card (a made-up outcome on the same trial)
                var o = new TrialOutcome { Cleared = true, Survived = true, GraceBefore = 2, GraceAfter = 4, NewSeal = true, SealId = t.DefinitionId };
                GameHUD.Instance.ShowResult(t, true, "列車は止まった。全員が生き延びた。", "The train stopped. Everyone made it.", 412f, o);
                yield return Seconds(1.5f);
                yield return Shot("result_campaign_clear");
                var f = new TrialOutcome { Cleared = false, Survived = false, GraceBefore = 2, GraceAfter = 0, SealId = t.DefinitionId };
                GameHUD.Instance.ShowResult(t, false, "列車は終点に突っ込んだ。", "The train hit the end of the line.", 388f, f);
                yield return Seconds(1.5f);
                yield return Shot("result_campaign_fail");
            }
        }

        // ================================================================ D: Car park — hunter danger cue
        [UnityTest, Timeout(900000)]
        public IEnumerator D_CarPark()
        {
            Prepare("Assets/HollowHours/Scenes/CarPark.unity");
            yield return new EnterPlayMode();
            AfterEnter("carpark_");
            yield return Run(CarParkBody());
            Teardown();
            yield return new ExitPlayMode();
            RestoreSave();
        }

        IEnumerator CarParkBody()
        {
            yield return WaitForPlayer();
            yield return Seconds(6f);
            yield return Shot("hud", true);
            var hunters = HollowHours.AI.HunterAI.All;
            if (hunters.Count > 0 && hunters[0] != null)
            {
                var h = hunters[0].transform;
                var motor = CameraRig.Instance.AttachedPlayer.GetComponent<PlayerMotor>();
                var dir = h.forward; dir.y = 0; dir.Normalize();
                var pos = h.position + dir * 7f;
                motor.Teleport(pos, Quaternion.LookRotation(-dir));
                CameraRig.Instance.SetLook(Quaternion.LookRotation(-dir).eulerAngles.y, 4f);
                yield return Seconds(2.5f);
                Debug.Log($"[UXCapture] hunter active={hunters[0].Active} state={hunters[0].State} cue={ThreatCue.Level:0.00}");
                if (ThreatCue.Level < 0.3f) { ThreatCue.PreviewLevel = 0.8f; ThreatCue.PreviewSide = 0.6f; yield return Seconds(1.5f); }
                yield return Shot("hunter_near", true);
                ThreatCue.PreviewLevel = -1f;
            }
        }

        // ================================================================ E: the night loop (dawn → board → chosen → trial → result)
        [UnityTest, Timeout(900000)]
        public IEnumerator E_Night()
        {
            Prepare("Assets/HollowHours/Scenes/CityTest_Alley01.unity");
            yield return new EnterPlayMode();
            AfterEnter("night_");
            yield return Run(NightBody());
            Teardown();
            yield return new ExitPlayMode();
            RestoreSave();
        }

        IEnumerator NightBody()
        {
            yield return WaitForPlayer();
            var s = NetSession.Instance;
            if (s == null) yield break;
            s.Mode.Value = SessionMode.Campaign;
            NetLaunchArgs.Prologue = "skip"; // the opening is reviewed from B's story shots; this test is about the loop screens
            s.ServerStart();
            var C = HollowHours.Loop.Campaign.Instance;
            yield return Seconds(0.6f);
            yield return Shot("loading");
            yield return Until(() => HollowHours.Loop.Campaign.Instance != null && HollowHours.Loop.Campaign.Instance.P == HollowHours.Loop.LoopPhase.Dawn, 40f);
            yield return Seconds(1.5f);
            yield return Shot("dawn", true);
            yield return Until(() => HollowHours.Loop.Campaign.Instance.P == HollowHours.Loop.LoopPhase.Day, 40f);
            yield return Seconds(1.2f);
            yield return Shot("day");
            HollowHours.Loop.Campaign.Instance.SkipDay();
            yield return Until(() => HollowHours.Loop.Campaign.Instance.P == HollowHours.Loop.LoopPhase.Dusk, 10f);
            yield return Seconds(1.5f);
            yield return Shot("dusk");
            yield return Until(() => HollowHours.Loop.Campaign.Instance.P == HollowHours.Loop.LoopPhase.Night, 20f);
            yield return Until(() => HollowHours.Loop.LoopHUD.BoardOpen, 12f); // first night: the board waits 5 s for the Lantern
            yield return Seconds(1f);
            yield return Shot("board", true);
            var c = HollowHours.Loop.Campaign.Instance;
            if (c.Lanterns.Count > 0) c.Vote(0);
            yield return Until(() => c.P == HollowHours.Loop.LoopPhase.Chosen, 10f);
            yield return Seconds(1.5f);
            yield return Shot("chosen");
            yield return Until(() => c.P == HollowHours.Loop.LoopPhase.InTrial, 20f);
            yield return Seconds(0.3f);
            yield return Shot("loading_trial");
            yield return Until(() => HollowHours.Trials.TrialController.Active != null && HollowHours.Trials.TrialController.Active.IsSpawned, 30f);
            yield return Seconds(6f);
            yield return Shot("trial_hud");
            var t = HollowHours.Trials.TrialController.Active;
            if (t != null)
            {
                var m = typeof(HollowHours.Trials.TrialController).GetMethod("ServerFail", BindingFlags.Instance | BindingFlags.NonPublic);
                m?.Invoke(t, new object[] { "列車は終点に突っ込んだ。", "The train hit the end of the line." });
                yield return Seconds(2.5f);
                yield return Shot("trial_result", true);
            }
        }
    }
}
