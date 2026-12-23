// Hollow Hours — player verification (Unity Test Framework). These are EditMode-hosted [UnityTest]s that enter Play Mode
// (the project forbids .asmdef files, so a PlayMode-platform test assembly is not possible; Assembly-CSharp-Editor has
// the test runner). Input is driven through InputHub.Simulation and InputHub.InjectTouch (the real touch logic).
// Time.captureFramerate = 30 makes the simulation deterministic. Screenshots -> art/renders/player/, metrics.json too.
//
// Batch: Unity -batchmode -projectPath Unity -runTests -testPlatform EditMode
//        -testFilter HollowHours.EditorTools.PlayerPlayModeTests -testResults <xml> -logFile <log>
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HollowHours.Core;
using HollowHours.Player;
using HollowHours.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace HollowHours.EditorTools
{
    public class PlayerPlayModeTests
    {
        const int W = 1616, H = 720; // 2424×1080 / 1.5
        static string OutDir => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "player"));

        readonly List<string> _fail = new List<string>();
        readonly SortedDictionary<string, string> _metrics = new SortedDictionary<string, string>();
        SimulatedInput _sim;
        RenderTexture _rt;
        CameraRig _rig; PlayerMotor _motor; Interactor _interactor;
        CameraMode _savedCam; float _savedSens; bool _savedInv;
        string _prefix;

        // ================================================================ helpers
        void Check(bool ok, string what)
        {
            if (ok) Debug.Log("[PlayerTest] PASS " + what);
            else { _fail.Add(what); Debug.LogWarning("[PlayerTest] FAIL " + what); }
        }
        void Metric(string k, float v) { _metrics[_prefix + k] = v.ToString("0.###"); Debug.Log($"[PlayerTest] {_prefix}{k} = {v:0.###}"); }
        // EditMode-hosted tests tick per *editor* update; several can pass per player frame. Count real frames.
        static IEnumerator Frames(int n)
        {
            int target = Time.frameCount + n;
            int guard = 0;
            while (Time.frameCount < target && guard++ < n * 400 + 2000) yield return null;
        }
        static IEnumerator Seconds(float s) => Frames(Mathf.Max(1, Mathf.RoundToInt(s * 30f)));
        IEnumerator Pulse(Action<bool> set) { set(true); yield return Frames(2); set(false); yield return Frames(1); }

        void SaveSettings() { _savedCam = GameSettings.Camera; _savedSens = GameSettings.LookSensitivity; _savedInv = GameSettings.InvertY; GameSettings.Camera = CameraMode.ThirdPerson; GameSettings.LookSensitivity = 1f; GameSettings.InvertY = false; }
        void RestoreSettings() { GameSettings.Camera = _savedCam; GameSettings.LookSensitivity = _savedSens; GameSettings.InvertY = _savedInv; GameSettings.Save(); }

        IEnumerator SetupPlay()
        {
            LogAssert.ignoreFailingMessages = true; // other owners' errors must not abort the scenario; we assert on _fail
            Time.captureFramerate = 30;
            TouchHUD.ForceTouchControls = true;
            _sim = new SimulatedInput();
            InputHub.Simulation = _sim;
            InputHub.ScreenSizeOverride = new Vector2(W, H);
            for (int i = 0; i < 60 && (CameraRig.Instance == null || CameraRig.Instance.AttachedPlayer == null); i++) yield return Frames(1);
            _rig = CameraRig.Instance;
            Assert.IsNotNull(_rig, "CameraRig spawned");
            _motor = _rig.AttachedPlayer.GetComponent<PlayerMotor>();
            _interactor = _motor.GetComponent<Interactor>();
            _rt = new RenderTexture(W, H, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            _rig.MainCamera.targetTexture = _rt;
            var hud = TouchHUD.Instance;
            if (hud != null && hud.canvas != null)
            {
                hud.canvas.renderMode = RenderMode.ScreenSpaceCamera;
                hud.canvas.worldCamera = _rig.MainCamera;
                hud.canvas.planeDistance = 0.12f;
            }
            yield return Frames(20);
        }

        void TeardownPlay()
        {
            InputHub.Simulation = null; InputHub.ScreenSizeOverride = null; TouchHUD.ForceTouchControls = false;
            Time.captureFramerate = 0;
            if (_rig != null && _rig.MainCamera != null) _rig.MainCamera.targetTexture = null;
            if (_rt != null) UnityEngine.Object.DestroyImmediate(_rt);
        }

        void Shot(string name)
        {
            Directory.CreateDirectory(OutDir);
            var cam = _rig.MainCamera;
            Canvas.ForceUpdateCanvases();
            cam.Render();
            var prev = RenderTexture.active; RenderTexture.active = _rt;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(Path.Combine(OutDir, _prefix + name + ".png"), tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            Debug.Log("[PlayerTest] shot " + _prefix + name);
        }

        void Teleport(Vector3 p, float yaw, float pitch = 8f)
        {
            _motor.Teleport(p, Quaternion.Euler(0, yaw, 0));
            _rig.SetLook(yaw, pitch);
        }

        void WriteMetrics()
        {
            Directory.CreateDirectory(OutDir);
            string path = Path.Combine(OutDir, "metrics.json");
            var all = new SortedDictionary<string, string>();
            if (File.Exists(path))
                foreach (var line in File.ReadAllLines(path))
                {
                    var l = line.Trim().TrimEnd(',');
                    int c = l.IndexOf("\": ");
                    if (l.StartsWith("\"") && c > 0) all[l.Substring(1, c - 1)] = l.Substring(c + 3).Trim('"');
                }
            foreach (var kv in _metrics) all[kv.Key] = kv.Value;
            var sb = new StringBuilder("{\n");
            sb.Append(string.Join(",\n", all.Select(kv => $"  \"{kv.Key}\": \"{kv.Value}\"")));
            sb.Append("\n}\n");
            File.WriteAllText(path, sb.ToString());
        }

        /// <summary>Is the camera inside geometry, or is there a wall between the player's head and the camera?</summary>
        bool CameraClear(out string blocker)
        {
            blocker = null;
            var cam = _rig.MainCamera.transform.position;
            var player = _motor.transform;
            Vector3 pivot = player.position + Vector3.up * Mathf.Min(1.45f, _motor.CurrentHeight * 0.85f);
            foreach (var c in Physics.OverlapSphere(cam, 0.04f, ~0, QueryTriggerInteraction.Ignore))
                if (!c.transform.IsChildOf(player)) { blocker = "inside " + c.name; return false; }
            Vector3 d = cam - pivot;
            foreach (var h in Physics.RaycastAll(pivot, d.normalized, d.magnitude, ~0, QueryTriggerInteraction.Ignore))
                if (!h.collider.transform.IsChildOf(player)) { blocker = "behind " + h.collider.name; return false; }
            return true;
        }

        /// <summary>First person: head renderers shadow-only, body renderers still drawn.</summary>
        void CheckFppBody(string where)
        {
            var v = _motor.GetComponent<PlayerAvatar>().Visuals;
            if (v == null) { Check(false, where + ": survivor visual present"); return; }
            bool headHidden = v.HeadRenderers != null && v.HeadRenderers.Length > 0 &&
                v.HeadRenderers.All(r => r == null || !r.enabled || r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly);
            bool bodyDrawn = v.BodyRenderers != null && v.BodyRenderers.Any(r => r != null && r.enabled && r.gameObject.activeInHierarchy &&
                r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly);
            Check(v.IsFirstPerson && headHidden, $"{where}: FPP head hidden ({v.HeadRenderers?.Length ?? 0} head renderers)");
            Check(bodyDrawn, $"{where}: FPP body/limbs still rendered");
        }

        Vector2 ScreenOf(RectTransform rt) => RectTransformUtility.WorldToScreenPoint(_rig.MainCamera, rt.TransformPoint(rt.rect.center));

        // ================================================================ graybox scenario
        [UnityTest, Timeout(1200000)]
        public IEnumerator A_Graybox_Motor_Camera_Touch()
        {
            _prefix = "gray_";
            _fail.Clear();
            LogAssert.ignoreFailingMessages = true;
            SaveSettings();
            PlayerBuilder.BuildTestScene(); // always test the current graybox (cheap, no prefabs touched)
            EditorSceneManager.OpenScene(PlayerBuilder.TestScenePath);
            yield return new EnterPlayMode();
            yield return SetupPlay();
            IEnumerator body = GrayboxBody();
            while (true)
            {
                bool more;
                try { more = body.MoveNext(); }
                catch (Exception e) { _fail.Add("exception: " + e); Debug.LogException(e); break; }
                if (!more) break;
                yield return body.Current;
            }
            TeardownPlay();
            WriteMetrics();
            yield return new ExitPlayMode();
            RestoreSettings();
            Assert.IsEmpty(_fail, string.Join("\n", _fail));
        }

        IEnumerator GrayboxBody()
        {
            var cam = _rig.MainCamera;
            Check(_motor.Grounded, "spawned grounded");
            Check((_motor.transform.position - Vector3.zero).magnitude < 0.2f, "spawned at SP_0");
            var vis = _motor.GetComponent<PlayerAvatar>().Visuals;
            Check(vis != null && vis.SurvivorId != "placeholder" && vis.Animator != null, $"real survivor spawned ({(vis != null ? vis.SurvivorId : "none")})");
            Shot("tpp_idle");

            // ---------------- run (touch joystick at full deflection)
            var hub = InputHub.Instance;
            float r = hub.JoystickRadiusPx;
            Vector2 j0 = new Vector2(W * 0.14f, H * 0.3f);
            hub.InjectTouch(11, TouchPhase.Began, j0);
            yield return Frames(1);
            hub.InjectTouch(11, TouchPhase.Moved, j0 + new Vector2(0, r * 0.9f));
            float t90 = -1f; float t = 0f; float vmax = 0f; int groundedFrames = 0;
            for (int i = 0; i < 36; i++)
            {
                yield return Frames(1); t += 1f / 30f;
                float v = _motor.PlanarSpeed; vmax = Mathf.Max(vmax, v); if (_motor.Grounded) groundedFrames++;
                if (t90 < 0 && v >= _motor.runSpeed * 0.9f) t90 = t;
                if (i == 22) Shot("tpp_run_touch");
            }
            Metric("run_speed", vmax); Metric("run_time_to_90pct", t90);
            Metric("run_grounded_fraction", groundedFrames / 36f); Metric("run_stick", hub.Move.magnitude); Metric("run_target_speed", _motor.TargetSpeed);
            Check(Mathf.Abs(vmax - _motor.runSpeed) < 0.25f, $"run speed ≈ {_motor.runSpeed} (got {vmax:0.00})");
            Check(t90 > 0.1f && t90 < 0.45f, $"run accel 0.1–0.45 s to 90% (got {t90:0.00})");
            // walk = half deflection
            hub.InjectTouch(11, TouchPhase.Moved, j0 + new Vector2(0, r * 0.4f));
            yield return Seconds(0.6f);
            Metric("walk_speed_half_stick", _motor.PlanarSpeed);
            Check(_motor.PlanarSpeed > 0.8f && _motor.PlanarSpeed < 1.6f, $"half stick ≈ walk (got {_motor.PlanarSpeed:0.00})");
            Vector3 p0 = _motor.transform.position;
            hub.InjectTouch(11, TouchPhase.Ended, j0 + new Vector2(0, r * 0.4f));
            float stopT = 0f;
            for (int i = 0; i < 30 && _motor.PlanarSpeed > 0.02f; i++) { yield return Frames(1); stopT += 1f / 30f; }
            Metric("stop_time_from_walk", stopT);
            Metric("stop_distance_from_walk", Vector3.Distance(p0, _motor.transform.position));

            // ---------------- sprint into the 2.6 m corridor
            Teleport(new Vector3(0, 0, 1.5f), 0f);
            yield return Frames(3);
            _sim.Move = new Vector2(0, 1); _sim.Sprint = true;
            vmax = 0f;
            for (int i = 0; i < 45; i++) { yield return Frames(1); vmax = Mathf.Max(vmax, _motor.PlanarSpeed); if (i == 30) Shot("tpp_sprint_corridor"); }
            Metric("sprint_speed", vmax);
            Check(Mathf.Abs(vmax - _motor.sprintSpeed) < 0.3f, $"sprint ≈ {_motor.sprintSpeed} (got {vmax:0.00})");
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            yield return Seconds(0.6f);

            // ---------------- camera never inside the corridor walls (TPP), several yaws
            float worstTpp = 99f;
            foreach (float yaw in new[] { 90f, -90f, 60f, 135f, -150f })
            {
                Teleport(new Vector3(yaw > 0 ? 0.9f : -0.9f, 0, 11f), yaw, 10f);
                yield return Seconds(0.8f);
                float clearance = 1.3f - Mathf.Abs(cam.transform.position.x);
                worstTpp = Mathf.Min(worstTpp, clearance);
                if (yaw == 90f) Shot("tpp_wall_side");
                if (yaw == 135f) Shot("tpp_wall_diag");
            }
            Metric("tpp_min_wall_clearance", worstTpp);
            Check(worstTpp > 0.05f, $"TPP camera stays inside a 2.6 m corridor (min clearance {worstTpp:0.000} m)");

            // ---------------- crouch + ceiling
            Teleport(new Vector3(0, 0, 18.3f), 0f);
            yield return Frames(3);
            yield return Pulse(v => _sim.CrouchHeld = v);
            yield return Seconds(0.4f);
            Check(_motor.Crouching && Mathf.Abs(_motor.CurrentHeight - _motor.crouchHeight) < 0.03f, $"crouch height {_motor.CurrentHeight:0.00}");
            _sim.Move = new Vector2(0, 1);
            vmax = 0;
            for (int i = 0; i < 90; i++) { yield return Frames(1); vmax = Mathf.Max(vmax, _motor.PlanarSpeed); if (_motor.transform.position.z > 21.8f) break; }
            _sim.Move = Vector2.zero;
            Metric("crouch_speed", vmax);
            Check(vmax <= _motor.crouchSpeed + 0.1f && vmax > 0.8f, $"crouch speed ≈ {_motor.crouchSpeed} (got {vmax:0.00})");
            Check(_motor.transform.position.z > 20.5f, $"crouched into the tunnel (z {_motor.transform.position.z:0.00})");
            yield return Seconds(0.3f);
            _rig.SetLook(0f, 12f);
            yield return Seconds(0.4f);
            Shot("tpp_crouch_tunnel");
            yield return Pulse(v => _sim.CrouchHeld = v); // try to stand under the 1.35 m ceiling
            yield return Seconds(0.6f);
            Metric("height_under_ceiling", _motor.CurrentHeight);
            Check(_motor.CurrentHeight < 1.36f, $"cannot stand under a 1.35 m ceiling (height {_motor.CurrentHeight:0.00})");
            _sim.Move = new Vector2(0, 1);
            for (int i = 0; i < 150 && _motor.transform.position.z < 25f; i++) yield return Frames(1);
            _sim.Move = Vector2.zero;
            yield return Seconds(0.5f);
            Check(_motor.CurrentHeight > _motor.standHeight - 0.02f, $"stands up after leaving the tunnel ({_motor.CurrentHeight:0.00})");

            // ---------------- jump (standing) and sprint-jump distance
            Teleport(new Vector3(0, 0, 32f), 0f);
            yield return Frames(5);
            float y0 = _motor.transform.position.y, ymax = y0, air = 0f;
            int jumps = 0; Action onJ = () => jumps++; _motor.Jumped += onJ;
            yield return Pulse(v => _sim.Jump = v);
            for (int i = 0; i < 60; i++) { yield return Frames(1); ymax = Mathf.Max(ymax, _motor.transform.position.y); if (!_motor.Grounded) air += 1f / 30f; else if (air > 0.1f) break; }
            Metric("jump_height", ymax - y0); Metric("jump_airtime", air);
            Check(jumps == 1, "Jumped event fired once");
            Check(Mathf.Abs((ymax - y0) - _motor.jumpHeight) < 0.08f, $"jump height ≈ {_motor.jumpHeight} (got {ymax - y0:0.00})");
            Teleport(new Vector3(0, 0, 30f), 0f);
            yield return Frames(3);
            _sim.Move = new Vector2(0, 1); _sim.Sprint = true;
            yield return Seconds(1.0f);
            Vector3 takeoff = _motor.transform.position;
            yield return Pulse(v => _sim.Jump = v);
            for (int i = 0; i < 60; i++) { yield return Frames(1); if (_motor.Grounded && i > 3) break; }
            float jd = Vector3.Distance(new Vector3(takeoff.x, 0, takeoff.z), new Vector3(_motor.transform.position.x, 0, _motor.transform.position.z)) - _motor.sprintSpeed / 30f * 2f;
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            Metric("sprint_jump_distance", jd);
            Check(jd > 2.3f && jd < 3.4f, $"sprint-jump distance 2.3–3.4 m (got {jd:0.00})");
            _motor.Jumped -= onJ;
            yield return Seconds(0.5f);

            // ---------------- moving platform: detaching car
            var car = GameObject.Find("Car_Test").GetComponent<DevMovingPlatform>();
            Teleport(new Vector3(0.2f, 0.02f, -16f), 0f, 12f);
            yield return Seconds(0.5f);
            Check(_motor.Grounded && _motor.Platform != null && _motor.Platform.IsChildOf(car.transform), "standing on the car (platform tracked)");
            Vector3 local0 = car.transform.InverseTransformPoint(_motor.transform.position);
            car.running = true;
            for (int i = 0; i < 90; i++) { yield return Frames(1); if (i == 60) Shot("tpp_platform_moving"); }
            Vector3 local1 = car.transform.InverseTransformPoint(_motor.transform.position);
            float drift = Vector3.Distance(new Vector3(local0.x, 0, local0.z), new Vector3(local1.x, 0, local1.z));
            Metric("platform_drift_3s", drift);
            Metric("platform_moved_3s", car.transform.position.z + 10.5f);
            Check(drift < 0.03f, $"carried by a script-moved car without sliding (drift {drift * 100f:0.0} cm in 3 s)");
            // walk inside the moving car, then make sure we're still inside + grounded
            _sim.Move = new Vector2(0, -1);
            yield return Seconds(1.0f);
            _sim.Move = Vector2.zero;
            yield return Seconds(0.4f);
            Vector3 local2 = car.transform.InverseTransformPoint(_motor.transform.position);
            Check(_motor.Grounded && local2.z < -1f && local2.z > -19.5f && Mathf.Abs(local2.x) < 1.2f, $"walking inside the moving car works (local {local2})");
            // jump inside the moving car: land on the car again, not behind it
            yield return Pulse(v => _sim.Jump = v);
            yield return Seconds(0.9f);
            Vector3 local3 = car.transform.InverseTransformPoint(_motor.transform.position);
            Metric("platform_jump_land_shift", Mathf.Abs(local3.z - local2.z));
            Check(_motor.Grounded && Mathf.Abs(local3.z - local2.z) < 0.35f, $"jumping in the moving car lands near the take-off point (shift {Mathf.Abs(local3.z - local2.z):0.00} m)");
            car.running = false; car.ResetPlatform();
            yield return Seconds(0.3f);

            // ---------------- turntable (yaw carry)
            var tt = GameObject.Find("Turntable").transform;
            Teleport(tt.position + new Vector3(0, 0.12f, 2f), 0f);
            yield return Seconds(0.4f);
            float yawA = _motor.transform.eulerAngles.y, camYawA = _rig.Yaw;
            float dA = Vector3.Distance(new Vector3(tt.position.x, 0, tt.position.z), new Vector3(_motor.transform.position.x, 0, _motor.transform.position.z));
            // diagnostics (intermittent: 34/60 frames carried in two runs): what are we standing on each frame?
            int ttAir = 0, ttOn = 0, ttOther = 0; string ttFirstOther = null, ttStart = $"mode {_motor.Mode} grounded {_motor.Grounded} y {_motor.transform.position.y:0.000} plat {(_motor.Platform != null ? _motor.Platform.name : "none")} jumpPending {_motor.JumpPending} inJump {_motor.InJump}";
            for (int i = 0; i < 60; i++)
            {
                yield return Frames(1);
                if (!_motor.Grounded) ttAir++;
                else if (_motor.Platform != null && _motor.Platform.IsChildOf(tt)) ttOn++;
                else { ttOther++; ttFirstOther ??= $"f{i} {(_motor.Platform != null ? _motor.Platform.name : "none")} mode {_motor.Mode} y {_motor.transform.position.y:0.000}"; }
            }
            Debug.Log($"[PlayerTest] turntable frames: on {ttOn} air {ttAir} other {ttOther} ({ttFirstOther}); start: {ttStart}");
            float yawB = _motor.transform.eulerAngles.y;
            float dB = Vector3.Distance(new Vector3(tt.position.x, 0, tt.position.z), new Vector3(_motor.transform.position.x, 0, _motor.transform.position.z));
            float turned = Mathf.DeltaAngle(yawA, yawB);
            Metric("turntable_yaw_2s", turned); Metric("turntable_radius_change", Mathf.Abs(dB - dA));
            Check(Mathf.Abs(turned - 50f) < 3f, $"player yaw follows the turntable (≈50°, got {turned:0.0})");
            Check(Mathf.Abs(Mathf.DeltaAngle(camYawA, _rig.Yaw) - 50f) < 3f, "camera yaw follows the turntable");
            Check(Mathf.Abs(dB - dA) < 0.05f, $"position follows the turntable (radius change {Mathf.Abs(dB - dA):0.000})");

            // ---------------- interaction: prompt + hold
            var lever = GameObject.Find("DevLever").GetComponent<DevInteractable>();
            Teleport(new Vector3(1.55f, 0, 2.15f), 0f, 14f);
            yield return Seconds(0.5f);
            Check(ReferenceEquals(_interactor.Current, lever), "Interactor finds the lever (TPP)");
            Shot("tpp_prompt");
            _sim.Action = true;
            yield return Frames(1); yield return Frames(1);
            Check(_motor.Mode == MoveMode.Busy && _interactor.IsHolding, "hold puts the motor in Busy");
            var holdLog = new System.Text.StringBuilder();
            for (int i = 0; i < 50; i++)
            {
                yield return Frames(1);
                if (i == 22) Shot("tpp_hold_ring");
                if (i % 5 == 0 || !_interactor.IsHolding)
                    holdLog.Append($" f{i}:{(_interactor.IsHolding ? "H" : "-")}{_interactor.HoldProgress:0.00}/{_motor.Mode}/{(InputHub.Instance != null && InputHub.Instance.ActionHeld ? "held" : "up")}/u{lever.Uses}");
                if (lever.Uses > 0) break;
            }
            Debug.Log("[PlayerTest] hold trace:" + holdLog);
            _sim.Action = false;
            yield return Frames(3);
            Check(lever.Uses == 1, $"hold completes Interact (uses {lever.Uses})");
            Check(_motor.Mode == MoveMode.Normal, "Busy released after the hold");

            // ---------------- first person
            yield return Pulse(v => _sim.CameraToggle = v);
            yield return Seconds(0.7f);
            Check(_rig.Mode == CameraMode.FirstPerson && GameSettings.Camera == CameraMode.FirstPerson, "camera toggled to FPP (and saved in GameSettings)");
            var eye = _motor.GetComponent<PlayerAvatar>().EyeAnchor;
            float eyeDist = Vector3.Distance(cam.transform.position, eye.position);
            Metric("fpp_eye_offset", eyeDist);
            Check(eyeDist < 0.15f, $"FPP camera at the eye (offset {eyeDist:0.000} m)");
            Check(Mathf.Abs(Mathf.DeltaAngle(_motor.transform.eulerAngles.y, _rig.Yaw)) < 1f, "FPP body yaw follows the camera");
            Check(ReferenceEquals(_interactor.Current, lever), "Interactor finds the lever (FPP aim)");
            Shot("fpp_prompt");
            _rig.SetLook(_rig.Yaw, 80f);
            yield return Seconds(0.3f);
            Shot("fpp_lookdown_body");
            CheckFppBody("graybox");
            // body-relative speed caps (no foot sliding on back-pedal / strafe clips)
            Teleport(new Vector3(0, 0, 30f), 0f, 4f);
            yield return Frames(3);
            foreach (var (stick, cap, label) in new[] { (new Vector2(0, -1), _motor.backSpeedCap, "back"), (new Vector2(1, 0), _motor.strafeSpeedCap, "strafe"), (new Vector2(-0.7071f, -0.7071f), 2.0f, "back_diag") })
            {
                Teleport(new Vector3(0, 0, 30f), 0f, 4f);
                yield return Frames(2);
                _sim.Move = stick;
                float vm = 0f;
                for (int i = 0; i < 30; i++) { yield return Frames(1); vm = Mathf.Max(vm, _motor.PlanarSpeed); }
                _sim.Move = Vector2.zero;
                Metric("fpp_" + label + "_speed", vm);
                Check(vm <= cap + 0.08f && vm > cap * 0.7f, $"FPP {label} speed capped at ≈{cap:0.0} (got {vm:0.00})");
                yield return Seconds(0.4f);
            }
            _sim.Move = new Vector2(0, -1); _sim.Sprint = true;
            float vsb = 0f;
            for (int i = 0; i < 30; i++) { yield return Frames(1); vsb = Mathf.Max(vsb, _motor.PlanarSpeed); }
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            Metric("fpp_back_sprint_speed", vsb);
            Check(vsb <= _motor.backSpeedCap + 0.08f, $"FPP sprint backwards still capped (got {vsb:0.00})");
            yield return Seconds(0.4f);
            Teleport(new Vector3(0, 0, 0), 0f, 4f);
            _sim.Move = new Vector2(0, 1);
            yield return Seconds(0.8f);
            Shot("fpp_run");
            _sim.Move = Vector2.zero;
            float worstFpp = 99f;
            foreach (float yaw in new[] { 90f, -90f, 45f })
            {
                Teleport(new Vector3(yaw > 0 ? 1.0f : -1.0f, 0, 11f), yaw, 5f);
                _sim.Move = new Vector2(0, 1);
                yield return Seconds(0.8f); // walk into the wall
                _sim.Move = Vector2.zero;
                yield return Seconds(0.2f);
                worstFpp = Mathf.Min(worstFpp, 1.3f - Mathf.Abs(cam.transform.position.x));
                if (yaw == 90f) Shot("fpp_face_wall");
            }
            Metric("fpp_min_wall_clearance", worstFpp);
            Check(worstFpp > cam.nearClipPlane * 0.9f, $"FPP camera never closer to a wall than the near plane ({worstFpp:0.000} m)");
            Teleport(new Vector3(0, 0.02f, -16f), 0f, 6f);
            yield return Seconds(0.5f);
            car.running = true;
            yield return Seconds(2f);
            Shot("fpp_platform_moving");
            car.running = false; car.ResetPlatform();

            // ---------------- back to TPP; touch look, multi-touch, jump button, pause menu
            yield return Pulse(v => _sim.CameraToggle = v);
            Teleport(new Vector3(0, 0, 30f), 0f, 8f);
            yield return Seconds(0.7f);
            Check(_rig.Mode == CameraMode.ThirdPerson, "toggled back to TPP");
            float yaw0 = _rig.Yaw;
            float savedAccel = hub.touchLookAccel; hub.touchLookAccel = 0f;   // 1:1 first; acceleration is checked below
            Vector2 l0 = new Vector2(W * 0.62f, H * 0.55f);
            hub.InjectTouch(21, TouchPhase.Began, l0); yield return Frames(1);
            hub.InjectTouch(21, TouchPhase.Moved, l0 + new Vector2(100, 0)); yield return Frames(1);
            float expect = 100f * hub.touchDegPerPixelX * (1080f / H);
            Metric("touch_look_100px_deg", _rig.Yaw - yaw0);
            Check(Mathf.Abs((_rig.Yaw - yaw0) - expect) < 1f, $"touch look: 100 px → {expect:0.0}° (got {_rig.Yaw - yaw0:0.0})");
            hub.touchLookAccel = savedAccel;
            // second finger on the joystick while the look finger is still down
            hub.InjectTouch(22, TouchPhase.Began, j0); yield return Frames(1);
            hub.InjectTouch(22, TouchPhase.Moved, j0 + new Vector2(0, r));
            hub.InjectTouch(21, TouchPhase.Moved, l0 + new Vector2(140, 0));
            yield return Frames(1);
            Check(hub.Move.y > 0.9f && hub.JoystickActive && hub.LookActive, $"multi-touch: joystick + look together (move {hub.Move})");
            yield return Seconds(0.35f);
            Check(hub.JoystickSprinting && hub.Sprint, "joystick pushed to the rim = sprint");
            Shot("tpp_touch_sprint");
            hub.InjectTouch(22, TouchPhase.Ended, j0 + new Vector2(0, r));
            hub.InjectTouch(21, TouchPhase.Ended, l0 + new Vector2(140, 0));
            yield return Seconds(0.6f);
            var hudC = TouchHUD.Instance;
            var jumpBtn = hudC.buttons.First(b => b.id == TouchButton.Jump).rect;
            int jumps2 = 0; Action onJ2 = () => jumps2++; _motor.Jumped += onJ2;
            Vector2 jp = ScreenOf(jumpBtn);
            hub.InjectTouch(31, TouchPhase.Began, jp); yield return Frames(1);
            hub.InjectTouch(31, TouchPhase.Ended, jp); yield return Seconds(0.2f);
            _motor.Jumped -= onJ2;
            Check(jumps2 == 1, $"tapping the HUD Jump button jumps (at {jp})");
            yield return Seconds(0.8f);
            var pauseBtn = hudC.buttons.First(b => b.id == TouchButton.Pause).rect;
            Vector2 pp = ScreenOf(pauseBtn);
            hub.InjectTouch(32, TouchPhase.Began, pp); yield return Frames(1);
            hub.InjectTouch(32, TouchPhase.Ended, pp);
            yield return Seconds(0.5f);
            var menu = UnityEngine.Object.FindAnyObjectByType<PauseMenu>();
            Check(menu != null && menu.IsOpen && PauseMenuEvents.IsOpen && !hub.Enabled, "pause button opens the menu and disables input");
            Shot("ui_pause_menu");
            menu.Close();
            yield return Seconds(0.3f);
            Check(hub.Enabled, "closing the menu re-enables input");
            // settings-only entry point (Title screen)
            Check(PauseMenu.OpenSettingsOnly(), "PauseMenu.OpenSettingsOnly() finds the menu");
            yield return Seconds(0.5f);
            Check(menu.IsOpen && menu.SettingsOnly && !menu.leaveButton.gameObject.activeSelf, "settings-only mode hides Leave");
            Shot("ui_settings_only");
            menu.Close();
            yield return Seconds(0.4f);
            menu.Open();
            Check(menu.leaveButton.gameObject.activeSelf && !menu.SettingsOnly, "normal pause menu restores Leave");
            menu.Close();
            yield return Seconds(0.4f);

            // ---------------- spectate a remote player
            var other = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(PlayerBuilder.PlayerRootPath), new Vector3(3f, 0f, 33f), Quaternion.Euler(0, 200f, 0));
            other.GetComponent<PlayerMotor>().IsLocallyControlled = false;
            yield return Frames(2);
            _rig.Spectate(other.transform);
            _rig.SetLook(20f, 12f);
            yield return Seconds(1f);
            Check(_rig.IsSpectating && Vector3.Distance(cam.transform.position, other.transform.position) < 4.5f, "spectate follows another player");
            Shot("tpp_spectate");
            _rig.Spectate(null);
            UnityEngine.Object.Destroy(other);
            yield return Seconds(0.5f);
        }

        // ================================================================ City Test alley
        [UnityTest, Timeout(1200000)]
        public IEnumerator B_Alley_Look()
        {
            _prefix = "alley_";
            _fail.Clear();
            LogAssert.ignoreFailingMessages = true;
            const string alley = "Assets/HollowHours/Scenes/CityTest_Alley01.unity";
            if (!File.Exists(alley)) Assert.Ignore("alley scene missing");
            SaveSettings();
            EditorSceneManager.OpenScene(alley);
            // test the offline path alone: switch off net's injected auto-start in this (unsaved) scene copy
            foreach (var mb in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include))
                if (mb != null && (mb.GetType().Name == "DevAutoStart" || mb.GetType().Name == "SceneNet")) mb.enabled = false;
            PlayerBuilder.AddOfflineSpawner();
            yield return new EnterPlayMode();
            yield return SetupPlay();
            IEnumerator body = AlleyBody();
            while (true)
            {
                bool more;
                try { more = body.MoveNext(); }
                catch (Exception e) { _fail.Add("exception: " + e); Debug.LogException(e); break; }
                if (!more) break;
                yield return body.Current;
            }
            TeardownPlay();
            WriteMetrics();
            yield return new ExitPlayMode();
            RestoreSettings();
            Assert.IsEmpty(_fail, string.Join("\n", _fail));
        }

        IEnumerator AlleyBody()
        {
            var cam = _rig.MainCamera;
            foreach (var ps in UnityEngine.Object.FindObjectsByType<ParticleSystem>()) ps.Simulate(1.5f, true, false);
            Check(_motor.Grounded, "alley: spawned grounded");
            float yaw = _motor.transform.eulerAngles.y;
            _rig.SetLook(yaw, 6f);
            yield return Seconds(0.5f);
            Shot("tpp_start");
            _sim.Move = new Vector2(0, 0.45f);
            yield return Seconds(2.5f);
            Shot("tpp_walk");
            _sim.Move = new Vector2(0, 1); _sim.Sprint = true;
            yield return Seconds(1.6f);
            Shot("tpp_sprint");
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            yield return Seconds(0.8f);
            _rig.SetLook(_rig.Yaw + 165f, 4f);
            yield return Seconds(0.8f);
            Shot("tpp_face_lit");
            _rig.SetLook(_rig.Yaw - 165f, 6f);
            yield return Seconds(0.6f);
            // framing in the 4.4 m alley: face each wall and a diagonal; camera must stay clear
            float baseYaw = _rig.Yaw;
            int clear = 0;
            foreach (float dy in new[] { 90f, -90f, 135f, -135f })
            {
                _rig.SetLook(baseYaw + dy, 8f);
                yield return Seconds(0.8f);
                bool ok = CameraClear(out string why);
                if (ok) clear++; else Debug.LogWarning("[PlayerTest] alley camera blocked at yaw +" + dy + ": " + why);
                if (dy == 90f) Shot("tpp_side_right");
                if (dy == -135f) Shot("tpp_diag_back");
            }
            Check(clear == 4, $"alley: TPP camera clear of walls at 4 yaws ({clear}/4)");
            _rig.SetLook(baseYaw, 6f);
            yield return Seconds(0.5f);
            yield return Pulse(v => _sim.CrouchHeld = v);
            yield return Seconds(0.6f);
            Shot("tpp_crouch");
            yield return Pulse(v => _sim.CrouchHeld = v);
            yield return Pulse(v => _sim.CameraToggle = v);
            yield return Seconds(0.8f);
            Shot("fpp_look");
            _sim.Move = new Vector2(0, 0.45f);
            yield return Seconds(1.2f);
            Shot("fpp_walk");
            _sim.Move = Vector2.zero;
            _rig.SetLook(_rig.Yaw, -35f);
            yield return Seconds(0.4f);
            Shot("fpp_lookup");
            _rig.SetLook(_rig.Yaw, 80f);
            yield return Seconds(0.4f);
            Shot("fpp_lookdown");
            CheckFppBody("alley");
            yield return Pulse(v => _sim.CameraToggle = v);
            yield return Seconds(0.5f);
            Metric("player_z_after", _motor.transform.position.z);
        }

        // ================================================================ Last Train (2.6 m car)
        [UnityTest, Timeout(1200000)]
        public IEnumerator C_Train_Framing()
        {
            _prefix = "train_";
            _fail.Clear();
            LogAssert.ignoreFailingMessages = true;
            const string scene = "Assets/HollowHours/Scenes/LastTrain.unity";
            if (!File.Exists(scene)) Assert.Ignore("LastTrain scene missing");
            SaveSettings();
            EditorSceneManager.OpenScene(scene);
            foreach (var mb in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include))
                if (mb != null && (mb.GetType().Name == "DevAutoStart" || mb.GetType().Name == "SceneNet")) mb.enabled = false;
            PlayerBuilder.AddOfflineSpawner();
            yield return new EnterPlayMode();
            yield return SetupPlay();
            IEnumerator body = TrainBody();
            while (true)
            {
                bool more;
                try { more = body.MoveNext(); }
                catch (Exception e) { _fail.Add("exception: " + e); Debug.LogException(e); break; }
                if (!more) break;
                yield return body.Current;
            }
            TeardownPlay();
            WriteMetrics();
            yield return new ExitPlayMode();
            RestoreSettings();
            Assert.IsEmpty(_fail, string.Join("\n", _fail));
        }

        IEnumerator TrainBody()
        {
            foreach (var ps in UnityEngine.Object.FindObjectsByType<ParticleSystem>()) ps.Simulate(1.0f, true, false);
            yield return Seconds(0.5f);
            Check(_motor.Grounded, "train: spawned grounded (on a car floor)");
            Metric("ground", _motor.Platform != null ? 1 : 0);
            Debug.Log("[PlayerTest] train ground = " + (_motor.Platform != null ? _motor.Platform.name : "none") + " at " + _motor.transform.position);
            // which way does the car run? use the spawn's facing as 'along the car'
            float along = _motor.transform.eulerAngles.y;
            _rig.SetLook(along, 8f);
            yield return Seconds(0.8f);
            Shot("tpp_along");
            int clear = 0, n = 0;
            foreach (float dy in new[] { 0f, 90f, -90f, 180f, 45f, -135f })
            {
                _rig.SetLook(along + dy, 10f);
                yield return Seconds(0.8f);
                n++;
                bool ok = CameraClear(out string why);
                if (ok) clear++; else Debug.LogWarning("[PlayerTest] train camera blocked at yaw +" + dy + ": " + why);
                Metric("cam_dist_yaw" + (int)dy, Vector3.Distance(_rig.MainCamera.transform.position, _motor.transform.position + Vector3.up * 1.5f));
                if (dy == 90f) Shot("tpp_side");
                if (dy == 180f) Shot("tpp_back");
                if (dy == 45f) Shot("tpp_diag");
            }
            Check(clear == n, $"train: TPP camera clear of the car walls at {n} yaws ({clear}/{n})");
            // walk down the car a little
            _rig.SetLook(along, 6f);
            _sim.Move = new Vector2(0, 0.5f);
            yield return Seconds(1.5f);
            _sim.Move = Vector2.zero;
            yield return Seconds(0.4f);
            Shot("tpp_walk");
            Check(CameraClear(out string w2), "train: camera clear after walking (" + w2 + ")");
            // first person
            yield return Pulse(v => _sim.CameraToggle = v);
            yield return Seconds(0.8f);
            Shot("fpp_along");
            _rig.SetLook(along + 90f, 0f);
            yield return Seconds(0.5f);
            Shot("fpp_side");
            _rig.SetLook(along, 80f);
            yield return Seconds(0.5f);
            Shot("fpp_lookdown");
            CheckFppBody("train");
            yield return Pulse(v => _sim.CameraToggle = v);
            yield return Seconds(0.5f);
        }
    
        // ================================================================ jump / landing feel (wave 3, owner: feel)
        [UnityTest, Timeout(1200000)]
        public IEnumerator D_Jump_Land_Feel()
        {
            _prefix = "feel_";
            _fail.Clear();
            LogAssert.ignoreFailingMessages = true;
            SaveSettings();
            PlayerBuilder.BuildTestScene();
            EditorSceneManager.OpenScene(PlayerBuilder.TestScenePath);
            yield return new EnterPlayMode();
            yield return SetupPlay();
            IEnumerator body = FeelBody();
            while (true)
            {
                bool more;
                try { more = body.MoveNext(); }
                catch (Exception e) { _fail.Add("exception: " + e); Debug.LogException(e); break; }
                if (!more) break;
                yield return body.Current;
            }
            PlayerHaptics.ForceAllow = false;
            TeardownPlay();
            WriteMetrics();
            yield return new ExitPlayMode();
            RestoreSettings();
            Assert.IsEmpty(_fail, string.Join("\n", _fail));
        }

        IEnumerator FeelBody()
        {
            var drv = _motor.GetComponent<PlayerAnimatorDriver>();
            var anim = drv.Animator;
            int Base(string state) => Animator.StringToHash("Base." + state);
            bool In(string state) => anim != null && (anim.GetCurrentAnimatorStateInfo(0).fullPathHash == Base(state) ||
                                                      (anim.IsInTransition(0) && anim.GetNextAnimatorStateInfo(0).fullPathHash == Base(state)));
            PlayerHaptics.ForceAllow = true;

            // ---- standing jump: crouch anticipation of standJumpDelay, then take-off; the Animator plays JumpStand
            Teleport(new Vector3(0, 0, 32f), 0f);
            yield return Seconds(0.5f);
            int started = 0, launched = 0, fStart = -1, fLaunch = -1;
            Action<JumpKind> onS = k => { started++; fStart = Time.frameCount; };
            Action onL = () => { launched++; fLaunch = Time.frameCount; };
            int lands = 0;
            Action<LandInfo> onLand = li => lands++;
            _motor.JumpStarted += onS; _motor.Jumped += onL; _motor.LandedInfo += onLand;
            float y0 = _motor.transform.position.y, ymax = y0;
            _sim.Jump = true;
            bool sawStand = false;
            for (int i = 0; i < 8; i++) { yield return Frames(1); sawStand |= In("JumpStand"); ymax = Mathf.Max(ymax, _motor.transform.position.y); }
            _sim.Jump = false;
            for (int i = 0; i < 40 && !(_motor.Grounded && launched > 0 && i > 6); i++) { yield return Frames(1); ymax = Mathf.Max(ymax, _motor.transform.position.y); }
            float delay = (fLaunch - fStart) / 30f;
            Metric("stand_jump_delay", delay); Metric("stand_jump_height", ymax - y0);
            Check(started == 1 && launched == 1, $"standing jump: one JumpStarted + one Jumped ({started}/{launched})");
            Check(Mathf.Abs(delay - _motor.standJumpDelay) <= 1.01f / 30f, $"standing jump takes off after the anticipation ({delay:0.000} s vs {_motor.standJumpDelay:0.00})");
            Check(sawStand, "Animator plays JumpStand for a standing jump");
            Check(Mathf.Abs((ymax - y0) - _motor.jumpHeight) < 0.08f, $"jump apex ≈ {_motor.jumpHeight} (got {ymax - y0:0.00})");
            Check(ymax - y0 > 0.42f && ymax - y0 < 0.58f, $"standing jump is a grounded hop, 0.42–0.58 m (got {ymax - y0:0.00})");
            Check(_motor.LastLand.Kind == LandKind.Soft, $"own standing jump lands Soft (got {_motor.LastLand.Kind}, drop {_motor.LastLand.Drop:0.00})");
            yield return Seconds(0.4f);

            // ---- running jump: instant take-off, never the heavy/light landing clip, speed kept through the landing
            Teleport(new Vector3(0, 0, 24f), 0f);
            yield return Frames(3);
            _sim.Move = new Vector2(0, 1);
            yield return Seconds(1.0f);
            started = launched = 0;
            _sim.Jump = true; yield return Frames(1);
            bool instant = launched == 1;
            yield return Frames(6); _sim.Jump = false;
            bool sawRun = false, sawLandClip = false; float vBefore = 0f; bool landed = false; int afterLand = 0; float vAfterMin = 99f;
            for (int i = 0; i < 45; i++)
            {
                yield return Frames(1);
                sawRun |= In("JumpRun") || In("Airborne");
                if (!_motor.Grounded) vBefore = _motor.PlanarSpeed;
                else if (launched > 0) { landed = true; }
                if (landed) { afterLand++; vAfterMin = Mathf.Min(vAfterMin, _motor.PlanarSpeed); sawLandClip |= In("LandLight") || In("LandHeavy"); if (afterLand > 9) break; }
            }
            _sim.Move = Vector2.zero;
            Metric("run_jump_speed_kept", vAfterMin / Mathf.Max(0.01f, vBefore));
            Check(instant, "moving jump takes off on the press frame (no anticipation)");
            Check(sawRun, "Animator plays JumpRun/Airborne for a running jump");
            Check(!sawLandClip, "running jump lands without the light/heavy landing clip");
            Check(vAfterMin > vBefore * 0.9f, $"running jump keeps its speed through the landing ({vBefore:0.00} -> min {vAfterMin:0.00})");
            yield return Seconds(0.6f);

            // ---- sprint jump: momentum gives a little more height, and enough flight to clear the Last Train's 2.2 m car gap
            // with 0.3 m to spare (flat ground, take-off to touch-down)
            Teleport(new Vector3(-2.5f, 0, 16f), 0f);
            yield return Frames(3);
            _sim.Move = new Vector2(0, 1); _sim.Sprint = true;
            yield return Seconds(1.2f);
            Vector3 pTake = Vector3.zero, pLand = Vector3.zero; float sy0 = 0f, symax = 0f, sAir = 0f; bool took = false, down = false;
            Action onTake = () => { took = true; pTake = _motor.transform.position; sy0 = pTake.y; symax = sy0; };
            _motor.Jumped += onTake;
            float vSprint = _motor.PlanarSpeed;
            _sim.Jump = true; yield return Frames(2); _sim.Jump = false;
            for (int i = 0; i < 45 && !down; i++)
            {
                yield return Frames(1);
                if (!took) continue;
                symax = Mathf.Max(symax, _motor.transform.position.y);
                if (!_motor.Grounded) sAir += 1f / 30f; else { down = true; pLand = _motor.transform.position; }
            }
            _motor.Jumped -= onTake;
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            float sDist = Vector2.Distance(new Vector2(pTake.x, pTake.z), new Vector2(pLand.x, pLand.z));
            Metric("sprint_jump_speed", vSprint); Metric("sprint_jump_apex", symax - sy0); Metric("sprint_jump_air", sAir); Metric("sprint_jump_distance", sDist);
            Check(took && down && sDist >= 2.5f, $"sprint jump clears the 2.2 m car gap with ≥ 0.3 m to spare (flight {sDist:0.00} m at {vSprint:0.0} m/s)");
            Check(symax - sy0 < 0.72f, $"sprint jump stays grounded in height (apex {symax - sy0:0.00} m)");
            yield return Seconds(0.6f);

            // ---- drops: 1 m ledge -> Light, 2 m stair landing -> Heavy (short slow-down), running off 3 m -> Roll/Heavy
            int h0 = PlayerHaptics.Count;
            Teleport(new Vector3(11f, 1.02f, 40.5f), 0f);
            yield return Frames(3);
            _sim.Move = new Vector2(0, 0.5f);
            lands = 0;
            yield return Until(() => lands > 0 && _motor.Grounded, 3f);
            _sim.Move = Vector2.zero;
            Metric("drop1_kind", (int)_motor.LastLand.Kind); Metric("drop1_drop", _motor.LastLand.Drop);
            Check(_motor.LastLand.Kind == LandKind.Light, $"1 m drop lands Light (got {_motor.LastLand.Kind}, drop {_motor.LastLand.Drop:0.00})");
            Check(PlayerHaptics.Count > h0, "light landing gives a haptic click");
            yield return Seconds(0.6f);
            Teleport(new Vector3(-11f, 2.06f, 41.5f), 0f);
            yield return Frames(3);
            _sim.Move = new Vector2(0, 0.45f);
            lands = 0;
            yield return Until(() => lands > 0 && _motor.Grounded, 3f);
            bool heavyClip = false;
            for (int i = 0; i < 6; i++) { yield return Frames(1); heavyClip |= In("LandHeavy"); }
            _sim.Move = Vector2.zero;
            Metric("drop2_kind", (int)_motor.LastLand.Kind); Metric("drop2_drop", _motor.LastLand.Drop);
            Check(_motor.LastLand.Kind == LandKind.Heavy && heavyClip, $"2 m drop lands Heavy with the heavy clip (got {_motor.LastLand.Kind}, drop {_motor.LastLand.Drop:0.00}, clip {heavyClip})");
            yield return Seconds(0.8f);
            Teleport(new Vector3(11f, 3.02f, 47.5f), 0f);
            yield return Frames(3);
            _sim.Move = new Vector2(0, 1); _sim.Sprint = true;
            lands = 0;
            yield return Until(() => lands > 0 && _motor.Grounded, 3f);
            float vRoll = _motor.LastLand.PlanarSpeed;
            yield return Seconds(0.3f);
            float vRoll2 = _motor.PlanarSpeed;
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            Metric("drop3_kind", (int)_motor.LastLand.Kind); Metric("drop3_speed_after_0_3s", vRoll2);
            if (_motor.RollAvailable)
                Check(_motor.LastLand.Kind == LandKind.Roll && vRoll2 > 2.5f, $"running off 3 m rolls and keeps moving (kind {_motor.LastLand.Kind}, {vRoll:0.0} -> {vRoll2:0.0} m/s)");
            else
                Check(_motor.LastLand.Kind == LandKind.Heavy, $"running off 3 m without a Roll clip lands Heavy (got {_motor.LastLand.Kind})");
            yield return Seconds(0.8f);

            // ---- feet on the ground: planted feet within a few cm of the floor (flat + stairs), SurvivorIK present
            Check(drv.IK != null, "SurvivorIK is on the survivor visual");
            float worst = 0f; int samples = 0;
            foreach (var (pos, yaw, name) in new[] { (new Vector3(0, 0, 30f), 0f, "flat"), (new Vector3(-11f, 0.85f, 37.35f), 0f, "stairs") })
            {
                Teleport(pos, yaw);
                yield return Seconds(0.8f);
                // the visible sole (lowest skinned vertex around each foot) against the ground under that foot
                // sinking: the lowest vertex against the ground right under it; floating: against the highest ground under
                // the foot (ankle, ball or that vertex) — a shoe tip hanging over a step edge is neither
                MotionLabTests.SolePoints(anim, out float sl, out float sr, out Vector3 pl, out Vector3 pr);
                float G(Vector3 at, float fromY)
                {
                    float best = float.MaxValue, gy = float.NaN;
                    foreach (var h in Physics.RaycastAll(new Vector3(at.x, fromY, at.z), Vector3.down, 2f, ~0, QueryTriggerInteraction.Ignore))
                        if (!h.collider.transform.IsChildOf(_motor.transform) && h.distance < best) { best = h.distance; gy = h.point.y; }
                    return gy;
                }
                foreach (var (b, toeB, sole, at) in new[] { (HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, sl, pl), (HumanBodyBones.RightFoot, HumanBodyBones.RightToes, sr, pr) })
                {
                    if (float.IsNaN(sole)) continue;
                    float under = G(at, sole + 0.5f);
                    if (float.IsNaN(under)) continue;
                    float top = under;
                    foreach (var bone in new[] { anim.GetBoneTransform(b), anim.GetBoneTransform(toeB) })
                        if (bone != null) { float g = G(bone.position, sole + 0.5f); if (!float.IsNaN(g)) top = Mathf.Max(top, g); }
                    float gap = sole < under ? sole - under : sole - top; samples++;
                    Metric($"idle_sole_gap_{name}_{b}", gap);
                    worst = Mathf.Max(worst, Mathf.Abs(gap));
                }
            }
            Metric("idle_sole_gap_worst", worst);
            Check(samples > 0 && worst < 0.03f, $"idle soles rest on the floor on flat ground and stairs (worst {worst * 100f:0.0} cm off)");

            // ---- touch look acceleration: a fast flick turns further than the same distance dragged slowly
            var hub = InputHub.Instance;
            float yawA = _rig.Yaw;
            Vector2 l0 = new Vector2(W * 0.62f, H * 0.55f);
            hub.InjectTouch(41, TouchPhase.Began, l0); yield return Frames(1);
            for (int i = 1; i <= 10; i++) { hub.InjectTouch(41, TouchPhase.Moved, l0 + new Vector2(10 * i, 0)); yield return Frames(1); }
            hub.InjectTouch(41, TouchPhase.Ended, l0 + new Vector2(100, 0)); yield return Frames(1);
            float slow = _rig.Yaw - yawA; yawA = _rig.Yaw;
            hub.InjectTouch(42, TouchPhase.Began, l0); yield return Frames(1);
            hub.InjectTouch(42, TouchPhase.Moved, l0 + new Vector2(100, 0)); yield return Frames(1);
            hub.InjectTouch(42, TouchPhase.Ended, l0 + new Vector2(100, 0)); yield return Frames(1);
            float fast = _rig.Yaw - yawA;
            Metric("touch_look_slow_100px", slow); Metric("touch_look_fast_100px", fast);
            Check(fast >= slow - 0.01f && fast <= slow * (1f + hub.touchLookAccel) + 0.5f, $"touch look acceleration bounded (slow {slow:0.0}°, flick {fast:0.0}°)");

            // ---- sprint widens the FOV a little
            Teleport(new Vector3(-2.5f, 0, 24f), 0f);
            yield return Frames(3);
            float fov0 = _rig.MainCamera.fieldOfView;
            _sim.Move = new Vector2(0, 1); _sim.Sprint = true;
            yield return Seconds(1.4f);
            float fov1 = _rig.MainCamera.fieldOfView;
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            Metric("sprint_fov_kick", fov1 - fov0);
            Check(fov1 - fov0 > 2f && fov1 - fov0 < 8f, $"sprint FOV kick 2–8° (got {fov1 - fov0:0.0})");
            _motor.JumpStarted -= onS; _motor.Jumped -= onL; _motor.LandedInfo -= onLand;
            yield return Seconds(0.5f);
        }

        IEnumerator Until(Func<bool> cond, float maxSeconds)
        {
            int n = Mathf.RoundToInt(maxSeconds * 30f);
            for (int i = 0; i < n && !cond(); i++) yield return Frames(1);
        }
    }
}
