// Hollow Hours — motion lab, part 2: scripted input sequences in the dev graybox, captured frame by frame (owner: feel).
// Every scenario drives the real input path (InputHub.Simulation) at a fixed 30 fps and records, per frame:
//   motor (position, speed, vy, grounded, pending jump, land kind), Animator (base state, normalized time, transition),
//   feet (world positions + ground height under each foot -> planted / sliding), SurvivorIK (pelvis, dip, lean),
//   camera (position, yaw/pitch, FOV), input (stick, jump, sprint)
// into <tmp>/feel/lab/<label>/<scenario>.csv, plus frames from the game camera (g###.png) and a side witness camera
// (w###.png) every 2nd frame. tools/motionlab/labsheets.py turns them into strips, GIFs, plots and a summary table.
//
// Batch (EditMode-hosted [UnityTest]s that enter Play Mode, like PlayerPlayModeTests):
//   Unity -batchmode -projectPath Unity -runTests -testPlatform EditMode -testFilter "HollowHours.EditorTools.MotionLabTests.B_After"
//         -testResults <xml> -logFile <log>
//   A_ClipSurvey : clip survey only (MotionLabClips.Survey)
//   B_Before     : the controller on disk as it is + legacy motor numbers + no procedural layer ("v0.2.0 feel")
//   B_After      : current tuning (run Rebuild first if the controller should be rebuilt: C_RebuildAndAfter)
//   C_RebuildAndAfter : SurvivorControllerBuilder.Rebuild() then the same as B_After
// Env HH_FEEL_SCEN="stand_jump,run_jump" limits the scenarios.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HollowHours.Core;
using HollowHours.Player;
using HollowHours.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace HollowHours.EditorTools
{
    public class MotionLabTests
    {
        const int GW = 640, GH = 288;   // game camera capture (2424×1080 aspect, small)
        const int WW = 400, WH = 300;   // witness camera
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        SimulatedInput _sim;
        CameraRig _rig; PlayerMotor _motor; PlayerAnimatorDriver _drv; Animator _anim;
        RenderTexture _grt, _wrt; Camera _witness;
        Dictionary<int, string> _stateNames;
        string _outDir;
        bool _capture = true;

        // ================================================================ entry points
        [Test]
        public void A_ClipSurvey() => MotionLabClips.Survey();

        [UnityTest, Timeout(900000)]
        public IEnumerator B_Before() => Session("before", legacy: true);

        [UnityTest, Timeout(900000)]
        public IEnumerator B_After() => Session("after", legacy: false);

        [UnityTest, Timeout(900000)]
        public IEnumerator C_RebuildAndAfter()
        {
            SurvivorControllerBuilder.Rebuild();
            return Session("after", legacy: false);
        }

        // ================================================================ session
        IEnumerator Session(string label, bool legacy)
        {
            LogAssert.ignoreFailingMessages = true;
            var savedCam = GameSettings.Camera; var savedSens = GameSettings.LookSensitivity; var savedInv = GameSettings.InvertY;
            GameSettings.Camera = CameraMode.ThirdPerson; GameSettings.LookSensitivity = 1f; GameSettings.InvertY = false;
            var lbl = Environment.GetEnvironmentVariable("HH_FEEL_LABEL");   // e.g. "probe" for partial runs
            if (!string.IsNullOrEmpty(lbl)) label = lbl;
            _outDir = Path.Combine(MotionLabClips.TmpRoot, "lab", label);
            if (Directory.Exists(_outDir)) Directory.Delete(_outDir, true);
            Directory.CreateDirectory(_outDir);
            _stateNames = StateNames(legacy && File.Exists(LegacyControllerPath) ? LegacyControllerPath : SurvivorControllerBuilder.ControllerPath);
            PlayerBuilder.BuildTestScene();
            EditorSceneManager.OpenScene(PlayerBuilder.TestScenePath);
            yield return new EnterPlayMode();
            Exception err = null;
            IEnumerator body = null;
            try { body = Body(legacy); } catch (Exception e) { err = e; }
            while (body != null)
            {
                bool more;
                try { more = body.MoveNext(); }
                catch (Exception e) { err = e; break; }
                if (!more) break;
                yield return body.Current;
            }
            InputHub.Simulation = null; InputHub.ScreenSizeOverride = null; TouchHUD.ForceTouchControls = false; Time.captureFramerate = 0;
            if (_rig != null && _rig.MainCamera != null) _rig.MainCamera.targetTexture = null;
            yield return new ExitPlayMode();
            if (_grt != null) UnityEngine.Object.DestroyImmediate(_grt);
            if (_wrt != null) UnityEngine.Object.DestroyImmediate(_wrt);
            GameSettings.Camera = savedCam; GameSettings.LookSensitivity = savedSens; GameSettings.InvertY = savedInv; GameSettings.Save();
            if (err != null) { Debug.LogException(err); Assert.Fail(err.ToString()); }
        }

        /// <summary>The v0.2.0 survivor controller (git HEAD copy, git-ignored Art folder) used by B_Before when present.</summary>
        const string LegacyControllerPath = "Assets/HollowHours/Art/FeelLab/HH_Survivor_v020.controller";

        static Dictionary<int, string> StateNames(string path)
        {
            var d = new Dictionary<int, string>();
            var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (ctrl == null) return d;
            foreach (var cs in ctrl.layers[0].stateMachine.states)
                d[Animator.StringToHash(ctrl.layers[0].name + "." + cs.state.name)] = cs.state.name;
            return d;
        }

        static IEnumerator Frames(int n)
        {
            int target = Time.frameCount + n; int guard = 0;
            while (Time.frameCount < target && guard++ < n * 400 + 2000) yield return null;
        }

        IEnumerator Body(bool legacy)
        {
            Time.captureFramerate = 30;
            TouchHUD.ForceTouchControls = true;
            _sim = new SimulatedInput();
            InputHub.Simulation = _sim;
            InputHub.ScreenSizeOverride = new Vector2(2424, 1080);
            for (int i = 0; i < 90 && (CameraRig.Instance == null || CameraRig.Instance.AttachedPlayer == null); i++) yield return Frames(1);
            _rig = CameraRig.Instance;
            _motor = _rig.AttachedPlayer.GetComponent<PlayerMotor>();
            _drv = _motor.GetComponent<PlayerAnimatorDriver>();
            _anim = _drv.Animator;
            if (legacy) ApplyLegacy();
            _grt = new RenderTexture(GW, GH, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            _wrt = new RenderTexture(WW, WH, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            _rig.MainCamera.targetTexture = _grt;
            var hud = TouchHUD.Instance;
            if (hud != null && hud.canvas != null) hud.canvas.enabled = false;   // clean frames
            var wgo = new GameObject("WitnessCam");
            _witness = wgo.AddComponent<Camera>();
            _witness.fieldOfView = 30f; _witness.nearClipPlane = 0.1f; _witness.farClipPlane = 80f; _witness.enabled = false;
            _witness.targetTexture = _wrt;
            yield return Frames(20);

            var only = (Environment.GetEnvironmentVariable("HH_FEEL_SCEN") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToHashSet();
            foreach (var sc in Scenarios())
            {
                if (only.Count > 0 && !only.Contains(sc.name)) continue;
                yield return RunScenario(sc);
            }
            File.WriteAllText(Path.Combine(_outDir, "_done.txt"), DateTime.Now.ToString("s"));
        }

        void ApplyLegacy()
        {
            // v0.2.0 numbers: symmetric gravity, instant take-off, 0.62 m, no landing classes, no procedural layer
            _motor.gravity = -18f; _motor.fallGravityMultiplier = 1f; _motor.apexHangMultiplier = 1f; _motor.apexHangSpeed = 0f;
            _motor.jumpHeight = 0.62f; _motor.sprintJumpHeight = 0.62f; _motor.standJumpDelay = 0f; _motor.variableJumpHeight = false;
            _motor.heavyLandDrop = 999f; _motor.lightLandDrop = 999f; _motor.airTurnSmoothTime = _motor.turnSmoothTime; _motor.sprintTurnSmoothTime = _motor.turnSmoothTime;
            _drv.footIK = false; _drv.lookAtAim = false; _drv.leanPerForwardAccel = 0f; _drv.leanPerLateralAccel = 0f;
            _drv.dipSoft = 0f; _drv.dipLight = 0f; _drv.dipHeavy = 0f; _drv.turnStepMinRate = 1e6f; _drv.tppForwardOnly = false;
            _drv.airArms = false;
            var old = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(LegacyControllerPath);
            if (old != null && _anim != null) { _anim.runtimeAnimatorController = old; _drv.Rebind(); Debug.Log("[MotionLab] before: v0.2.0 controller"); }
            else Debug.LogWarning("[MotionLab] before: legacy controller missing, using the current one");
            _rig.jumpFollow = 1f; _rig.sprintFovKickTpp = 0f; _rig.sprintFovKickFpp = 0f;
            InputHub.Instance.touchLookAccel = 0f;
        }

        // ================================================================ scenarios
        class Scenario
        {
            public string name; public Vector3 start; public float yaw; public float pitch = 8f; public bool fpp;
            public Func<MotionLabTests, IEnumerator> script;
            public Vector3 witnessSide = Vector3.right; // witness camera offset direction in the scenario's yaw frame
            public float witnessDist = 6.5f;
        }

        static IEnumerable<Scenario> Scenarios()
        {
            yield return new Scenario { name = "stand_jump", start = new Vector3(0, 0, 32), yaw = 0, script = L => L.StandJump() };
            yield return new Scenario { name = "run_jump", start = new Vector3(0, 0, 26), yaw = 0, script = L => L.RunJump(false) };
            yield return new Scenario { name = "sprint_jump", start = new Vector3(-2.5f, 0, 24), yaw = 0, script = L => L.RunJump(true) };
            yield return new Scenario { name = "car_gap", start = new Vector3(0, 1.02f, 42.4f), yaw = 0, script = L => L.CarGap(), witnessDist = 8f };
            yield return new Scenario { name = "sprint_stop", start = new Vector3(2.5f, 0, 24), yaw = 0, script = L => L.SprintStop() };
            yield return new Scenario { name = "pivot_180", start = new Vector3(-2.5f, 0, 30), yaw = 0, script = L => L.Pivot() };
            yield return new Scenario { name = "walk_start_stop", start = new Vector3(2.5f, 0, 30), yaw = 0, script = L => L.WalkStartStop() };
            yield return new Scenario { name = "strafe_circle", start = new Vector3(-8f, 0, 22), yaw = 0, script = L => L.Circle(), witnessDist = 9f };
            yield return new Scenario { name = "crouch_walk", start = new Vector3(2.5f, 0, 28), yaw = 0, script = L => L.CrouchWalk() };
            yield return new Scenario { name = "stairs_up", start = new Vector3(-11f, 0, 34.5f), yaw = 0, script = L => L.Stairs(true) };
            yield return new Scenario { name = "stairs_down", start = new Vector3(-11f, 2.06f, 40.8f), yaw = 180, script = L => L.Stairs(false) };
            yield return new Scenario { name = "ramp", start = new Vector3(-6f, 0, 3.2f), yaw = 0, script = L => L.Ramp() };
            yield return new Scenario { name = "drop_1m", start = new Vector3(11f, 1.02f, 40.5f), yaw = 0, script = L => L.WalkOff(0.5f, 1.6f) };
            yield return new Scenario { name = "drop_2m_stand", start = new Vector3(-11f, 2.06f, 41.5f), yaw = 0, script = L => L.WalkOff(0.45f, 1.8f) };
            yield return new Scenario { name = "drop_3m_run", start = new Vector3(11f, 3.02f, 47.5f), yaw = 0, script = L => L.WalkOff(1f, 2.0f), witnessDist = 8f };
            yield return new Scenario { name = "cam_orbit_wall", start = new Vector3(5.5f, 0, 57.7f), yaw = 180, script = L => L.Orbit() };
            yield return new Scenario { name = "fpp_lookdown_walk", start = new Vector3(2.5f, 0, 30), yaw = 0, pitch = 65f, fpp = true, script = L => L.FppWalk() };
        }

        // ---- input helpers
        IEnumerator Hold(float seconds) { int n = Mathf.Max(1, Mathf.RoundToInt(seconds * 30f)); for (int i = 0; i < n; i++) yield return Step(); }
        IEnumerator Until(Func<bool> cond, float maxSeconds) { int n = Mathf.RoundToInt(maxSeconds * 30f); for (int i = 0; i < n && !cond(); i++) yield return Step(); }

        IEnumerator StandJump()
        {
            yield return Hold(0.4f);
            _sim.Jump = true; yield return Hold(0.35f); _sim.Jump = false;
            yield return Hold(1.3f);
        }
        IEnumerator RunJump(bool sprint)
        {
            _sim.Move = new Vector2(0, 1); _sim.Sprint = sprint;
            yield return Hold(1.1f);
            _sim.Jump = true; yield return Hold(0.3f); _sim.Jump = false;
            yield return Hold(1.2f);
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            yield return Hold(0.6f);
        }
        IEnumerator CarGap()
        {
            _sim.Move = new Vector2(0, 1); _sim.Sprint = true;
            yield return Until(() => _motor.transform.position.z > 47.35f, 3f);   // jump ~0.6 m before the edge
            _sim.Jump = true; yield return Hold(0.3f); _sim.Jump = false;
            yield return Hold(1.0f);
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            yield return Hold(0.8f);
        }
        IEnumerator SprintStop()
        {
            _sim.Move = new Vector2(0, 1); _sim.Sprint = true;
            yield return Hold(1.5f);
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            yield return Hold(1.2f);
        }
        IEnumerator Pivot()
        {
            _sim.Move = new Vector2(0, 1);
            yield return Hold(1.2f);
            _sim.Move = new Vector2(0, -1);
            yield return Hold(1.3f);
            _sim.Move = Vector2.zero;
            yield return Hold(0.6f);
        }
        IEnumerator WalkStartStop()
        {
            yield return Hold(0.3f);
            _sim.Move = new Vector2(0, 0.45f); yield return Hold(1.6f);
            _sim.Move = Vector2.zero; yield return Hold(0.8f);
            _sim.Move = new Vector2(0, 1f); yield return Hold(1.2f);
            _sim.Move = Vector2.zero; yield return Hold(0.9f);
        }
        IEnumerator Circle()
        {
            // stick sweeps a full circle in 3 s at full deflection (camera fixed): the body runs a circle
            for (int i = 0; i < 90; i++)
            {
                float a = i / 90f * Mathf.PI * 2f;
                _sim.Move = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
                yield return Step();
            }
            _sim.Move = Vector2.zero; yield return Hold(0.6f);
        }
        IEnumerator CrouchWalk()
        {
            _sim.CrouchHeld = true; yield return Hold(0.07f); _sim.CrouchHeld = false;
            yield return Hold(0.5f);
            _sim.Move = new Vector2(0, 1); yield return Hold(2.0f);
            _sim.Move = Vector2.zero; yield return Hold(0.5f);
            _sim.CrouchHeld = true; yield return Hold(0.07f); _sim.CrouchHeld = false;
            yield return Hold(0.6f);
        }
        IEnumerator Stairs(bool up)
        {
            _sim.Move = new Vector2(0, up ? 1f : 0.5f);
            yield return Hold(up ? 2.6f : 3.2f);
            _sim.Move = Vector2.zero; yield return Hold(0.6f);
        }
        IEnumerator Ramp()
        {
            _sim.Move = new Vector2(0, 1); yield return Hold(2.4f);
            _sim.Move = Vector2.zero; yield return Hold(0.4f);
            _sim.Move = new Vector2(0, -1); yield return Hold(2.2f);
            _sim.Move = Vector2.zero; yield return Hold(0.6f);
        }
        IEnumerator WalkOff(float stick, float seconds)
        {
            _sim.Move = new Vector2(0, stick); _sim.Sprint = stick >= 1f;
            yield return Hold(seconds);
            _sim.Move = Vector2.zero; _sim.Sprint = false;
            yield return Hold(1.2f);
        }
        IEnumerator Orbit()
        {
            float y0 = _rig.Yaw;
            for (int i = 0; i < 120; i++) { _sim.LookDelta = new Vector2(3f, i < 60 ? 0.15f : -0.15f); yield return Step(); }
            _sim.LookDelta = Vector2.zero; yield return Hold(0.3f);
        }
        IEnumerator FppWalk()
        {
            _sim.Move = new Vector2(0, 0.5f); yield return Hold(1.5f);
            _sim.Move = new Vector2(0, 1f); yield return Hold(1.2f);
            _sim.Move = Vector2.zero; yield return Hold(0.6f);
        }

        // ================================================================ recording
        float _witY;
        StringBuilder _csv; int _f; Scenario _sc; string _scDir; Vector3 _witOffset;

        IEnumerator RunScenario(Scenario sc)
        {
            _sim.Move = Vector2.zero; _sim.Sprint = false; _sim.Jump = false; _sim.LookDelta = Vector2.zero;
            if (_motor.Crouching) { _sim.CrouchHeld = true; yield return Frames(2); _sim.CrouchHeld = false; }
            if ((_rig.Mode == CameraMode.FirstPerson) != sc.fpp) { _rig.SetMode(sc.fpp ? CameraMode.FirstPerson : CameraMode.ThirdPerson); }
            _motor.Teleport(sc.start, Quaternion.Euler(0, sc.yaw, 0));
            _rig.SetLook(sc.yaw, sc.pitch);
            yield return Frames(24);
            _sc = sc; _f = 0;
            _scDir = Path.Combine(_outDir, sc.name);
            Directory.CreateDirectory(_scDir);
            _witOffset = Quaternion.Euler(0, sc.yaw, 0) * sc.witnessSide * sc.witnessDist;
            _csv = new StringBuilder("f,t,x,y,z,speed,vy,grounded,animGrounded,pending,state,stateT,inTrans,next,landKind,drop," +
                                     "lfx,lfy,lfz,rfx,rfy,rfz,ltx,lty,ltz,rtx,rty,rtz,lg,rg,pelvis,dip,roll,pitch," +
                                     "camx,camy,camz,camYaw,camPitch,fov,yaw,stickx,sticky,jump,sprint,fbh,soleL,soleR,lockL,lockR,handL,handR,shoulder,armsW\n");
            var it = sc.script(this);
            while (it.MoveNext()) yield return it.Current;
            File.WriteAllText(Path.Combine(_outDir, sc.name + ".csv"), _csv.ToString());
            _sim.Move = Vector2.zero; _sim.Sprint = false; _sim.Jump = false; _sim.LookDelta = Vector2.zero;
            if (sc.fpp) _rig.SetMode(CameraMode.ThirdPerson);
            Debug.Log($"[MotionLab] {sc.name}: {_f} frames");
        }

        /// <summary>Advance one game frame, then record it.</summary>
        IEnumerator Step()
        {
            yield return Frames(1);
            Record();
        }

        string StateName(int hash) => _stateNames != null && _stateNames.TryGetValue(hash, out var n) ? n : hash.ToString();

        static float GroundY(Vector3 p, Transform ignore)
        {
            var hits = Physics.RaycastAll(p + Vector3.up * 0.6f, Vector3.down, 3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue, y = float.NaN;
            foreach (var h in hits) if (!h.collider.transform.IsChildOf(ignore) && h.distance < best) { best = h.distance; y = h.point.y; }
            return y;
        }

        void Record()
        {
            var m = _motor; var a = _anim; var t = m.transform;
            var st = a != null ? a.GetCurrentAnimatorStateInfo(0) : default;
            bool tr = a != null && a.IsInTransition(0);
            var nx = tr ? a.GetNextAnimatorStateInfo(0) : default;
            Vector3 lf = Bone(HumanBodyBones.LeftFoot), rf = Bone(HumanBodyBones.RightFoot), lt = Bone(HumanBodyBones.LeftToes), rt = Bone(HumanBodyBones.RightToes);
            float lg = GroundY(lf, t), rg = GroundY(rf, t);
            var ik = _drv.IK;
            var cam = _rig.MainCamera;
            var c = _csv;
            void F(float v) => c.Append(',').Append(float.IsNaN(v) ? "nan" : v.ToString("F4", Inv));
            c.Append(_f).Append(',').Append((_f / 30f).ToString("F4", Inv));
            F(t.position.x); F(t.position.y); F(t.position.z); F(m.PlanarSpeed); F(m.Velocity.y);
            c.Append(',').Append(m.Grounded ? 1 : 0).Append(',').Append(_drv.AnimGrounded ? 1 : 0).Append(',').Append(m.JumpPending ? 1 : 0);
            c.Append(',').Append(StateName(st.fullPathHash)); F(st.normalizedTime);
            c.Append(',').Append(tr ? 1 : 0).Append(',').Append(tr ? StateName(nx.fullPathHash) : "");
            c.Append(',').Append((int)m.LastLand.Kind); F(m.LastLand.Drop);
            F(lf.x); F(lf.y); F(lf.z); F(rf.x); F(rf.y); F(rf.z); F(lt.x); F(lt.y); F(lt.z); F(rt.x); F(rt.y); F(rt.z);
            F(lg); F(rg);
            F(ik != null ? ik.PelvisOffset : 0f); F(ik != null ? ik.Dip : 0f); F(_drv.LeanRoll); F(_drv.LeanPitch);
            F(cam.transform.position.x); F(cam.transform.position.y); F(cam.transform.position.z); F(_rig.Yaw); F(_rig.Pitch); F(cam.fieldOfView);
            F(t.eulerAngles.y); F(_sim.Move.x); F(_sim.Move.y);
            c.Append(',').Append(_sim.Jump ? 1 : 0).Append(',').Append(_sim.Sprint ? 1 : 0);
            F(a != null ? a.leftFeetBottomHeight : 0f);
            // real sole heights (lowest skinned vertex around each foot) above the ground under it
            SoleHeights(a, out float sl, out float sr);
            F(sl - lg); F(sr - rg);
            c.Append(',').Append(ik != null && ik.LeftLocked ? 1 : 0).Append(',').Append(ik != null && ik.RightLocked ? 1 : 0);
            // hands / shoulders above the root (arms over the head in the air = the UAL cheer pose)
            Vector3 hl = Bone(HumanBodyBones.LeftHand), hr = Bone(HumanBodyBones.RightHand);
            float sh = (Bone(HumanBodyBones.LeftUpperArm).y + Bone(HumanBodyBones.RightUpperArm).y) * 0.5f;
            F(hl.y - t.position.y); F(hr.y - t.position.y); F(sh - t.position.y); F(ik != null ? ik.ArmsWeight : 0f);
            c.Append('\n');
            if (_capture && _f % 2 == 0) Capture();
            _f++;
        }

        static readonly Dictionary<SkinnedMeshRenderer, Mesh> _bake = new Dictionary<SkinnedMeshRenderer, Mesh>();
        static readonly List<Vector3> _verts = new List<Vector3>();

        /// <summary>
        /// World height of the lowest skinned-mesh vertex within 14 cm (horizontally) of each foot/toe bone and below
        /// the ankle: the visible sole. NaN when there is no humanoid / mesh. Used by the lab and the play-mode tests.
        /// </summary>
        public static void SoleHeights(Animator a, out float left, out float right) => SolePoints(a, out left, out right, out _, out _);

        /// <summary>As SoleHeights, plus the world position of each lowest vertex (NaN when none).</summary>
        public static void SolePoints(Animator a, out float left, out float right, out Vector3 leftPoint, out Vector3 rightPoint)
        {
            left = right = float.NaN;
            leftPoint = rightPoint = new Vector3(float.NaN, float.NaN, float.NaN);
            if (a == null || !a.isHuman) return;
            Transform lf = a.GetBoneTransform(HumanBodyBones.LeftFoot), rf = a.GetBoneTransform(HumanBodyBones.RightFoot);
            Transform lt = a.GetBoneTransform(HumanBodyBones.LeftToes) ?? lf, rt = a.GetBoneTransform(HumanBodyBones.RightToes) ?? rf;
            if (lf == null || rf == null) return;
            float bl = float.MaxValue, br = float.MaxValue;
            foreach (var smr in a.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!smr.enabled || !smr.gameObject.activeInHierarchy || smr.sharedMesh == null) continue;
                if (!_bake.TryGetValue(smr, out var m) || m == null) { m = new Mesh(); _bake[smr] = m; }
                smr.BakeMesh(m);
                m.GetVertices(_verts);
                var tr = smr.transform;
                for (int i = 0; i < _verts.Count; i++)
                {
                    var w = tr.TransformPoint(_verts[i]);
                    if (w.y < lf.position.y && (Near(w, lf.position) || Near(w, lt.position)) && w.y < bl) { bl = w.y; leftPoint = w; }
                    if (w.y < rf.position.y && (Near(w, rf.position) || Near(w, rt.position)) && w.y < br) { br = w.y; rightPoint = w; }
                }
            }
            if (bl < float.MaxValue) left = bl;
            if (br < float.MaxValue) right = br;
        }
        static bool Near(Vector3 a, Vector3 b) { float dx = a.x - b.x, dz = a.z - b.z; return dx * dx + dz * dz < 0.14f * 0.14f; }

        Vector3 Bone(HumanBodyBones b)
        {
            var tr = _anim != null && _anim.isHuman ? _anim.GetBoneTransform(b) : null;
            return tr != null ? tr.position : new Vector3(float.NaN, float.NaN, float.NaN);
        }

        void Capture()
        {
            var cam = _rig.MainCamera;
            cam.Render();
            Save(_grt, Path.Combine(_scDir, $"g{_f:000}.png"));
            // witness: side view, follows the player horizontally, fixed height, long lens
            var p = _motor.transform.position;
            // height follows the player smoothly (drops stay framed), never below the start level - 3 m
            _witY = _f == 0 ? p.y : Mathf.Lerp(_witY, p.y, 0.25f);
            _witness.transform.position = new Vector3(p.x, _witY + 1.1f, p.z) + _witOffset;
            _witness.transform.rotation = Quaternion.LookRotation(new Vector3(p.x, _witY + 0.9f, p.z) - _witness.transform.position);
            _witness.Render();
            Save(_wrt, Path.Combine(_scDir, $"w{_f:000}.png"));
        }

        static void Save(RenderTexture rt, string path)
        {
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }
}
