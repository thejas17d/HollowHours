// Hollow Hours — the survivor Animator state machine (owner: feel). Builds every parameter, layer and state of
// Assets/HollowHours/Animation/HH_Survivor.controller. Clips are imported by the character owner (CharacterBuilder) and
// passed in by name; this file decides how they are cut, timed, blended and connected.
//
// Called by CharacterBuilder.BuildController (after it wiped the controller in place) via Build(...).
// Standalone: Rebuild() — re-runs the state machine on the existing controller (keeps the character's time-scale fits by
// reading them back from the old blend trees first). Menu: Hollow Hours/Feel/Rebuild Survivor Controller.
//   Unity -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.SurvivorControllerBuilder.Rebuild
//
// Jump/land design (docs/FEEL.md):
// UAL's jump is authored as one cycle Jump_Land -> Jump_Start (Jump_Land at 0.10 s == Jump_Start at 0: a deep crouch, hips
// 0.52 m; Jump_Start is fully extended by 0.07 s and tucks the legs by 0.30 s; the hips never rise — the capsule does it).
// Times below were measured from the UAL .glb with tools/motionlab/glbclips.py (art/renders/feel/clips/*_sticks.png).
//   * JumpKind 0 (standing): "HH_JumpStand" = Jump_Land 0.30 -> 0.10 played BACKWARDS (knees bend into the crouch, a small
//     counter-movement) + Jump_Start from the crouch. Its speed makes crouch + push-off last exactly PlayerMotor.standJumpDelay,
//     so the feet leave the floor on the frame physics launches.
//   * JumpKind 1 (moving): "HH_JumpRun" = Jump_Start from full extension (no crouch): takes off on the first frame.
//   * Air: 1D blend on VerticalSpeed: rise (knee up) / apex + fall (Jump_Loop) / long fall (legs reaching = Jump_Land frame 0,
//     which is also where every landing clip starts, so touch-down never pops).
//   * LandKind (set by PlayerAnimatorDriver at touch-down from the real drop height + speed):
//       0 soft  -> straight back to Locomotion (procedural knee dip in SurvivorIK, momentum kept)
//       1 light -> "HH_LandLight" = Jump_Land's absorb (0 -> 0.07) joined to its rise (0.50 ->): a half-depth knee bend
//       2 heavy -> Jump_Land (whole, deep), 3 roll -> "HH_LandRoll" = Jump_Land absorb + Roll's tumble (skips the dive)
// Every derived clip is a sub-asset of the controller, regenerated on each build.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HollowHours.EditorTools
{
    public static class SurvivorControllerBuilder
    {
        public const string ControllerPath = "Assets/HollowHours/Animation/HH_Survivor.controller";
        public const string UpperMaskPath = "Assets/HollowHours/Animation/HH_UpperBody.mask";
        public const string FingersMaskPath = "Assets/HollowHours/Animation/HH_Fingers.mask";

        /// <summary>UAL takes this state machine can use beyond the character's list (same tuple shape as CharacterBuilder.UalClips).</summary>
        public static readonly (string file, string take, string name, bool loop)[] ExtraUalClips =
        {
            ("UAL1_Standard", "Roll", "Roll", false),
        };

        // target speeds (m/s) — Animator contract / PlayerMotor
        public const float WalkSpeed = 1.4f, RunSpeed = 3.2f, SprintSpeed = 5.2f, CrouchSpeed = 0.9f, CrawlSpeed = 0.6f;   // crouch: the clips reach 0.90 m/s at the 1.6x cap (faster = stance slide)
        const float MaxTimeScale = 1.6f, MaxCrawlTimeScale = 2.2f;

        // ---------------------------------------------------------------- jump timing (seconds in the SOURCE clip)
        // Measured from UAL1_Standard.glb with tools/motionlab/glbclips.py (hips / feet heights, stick-figure sheets):
        /// <summary>Jump_Land: where the reversed anticipation starts (hips 0.49 m, feet flat; it passes the 0.43 m bottom at 0.20).</summary>
        public static float AnticipationFrom = 0.30f;
        /// <summary>Jump_Land time whose pose equals Jump_Start's first frame (crouch, hips 0.52 m).</summary>
        public static float LandMatchesStart = 0.10f;
        /// <summary>Jump_Start: legs fully extended = the moment the feet leave (0.07 s; toes still touching until ~0.10).</summary>
        public static float JumpStartTakeoff = 0.08f;
        /// <summary>Jump_Start: end of the part played before handing over to the air blend (legs tucked).</summary>
        public static float JumpStartAirFrom = 0.50f;
        /// <summary>Game-side anticipation (PlayerMotor.standJumpDelay default) — crouch + push-off are timed to last exactly this.</summary>
        public const float StandJumpDelay = 0.12f;
        /// <summary>Idle blend: Tension value at which the tense idle would be fully shown (Tension tops out at 1).</summary>
        public const float TenseIdleThreshold = 1.65f;
        /// <summary>Jump_Land: end of the absorb used by light landings (hips 0.68 m) and where its rise continues (hips 0.69 m).</summary>
        public static float LandLightAbsorbEnd = 0.07f, LandLightRiseFrom = 0.50f, LandLightEnd = 0.95f;
        /// <summary>Roll: start of the tumble (after the forward dive, body tipping onto the shoulder).</summary>
        public static float RollTumbleFrom = 0.45f;

        // ================================================================ entry points
        [MenuItem("Hollow Hours/Feel/Rebuild Survivor Controller")]
        public static void Rebuild()
        {
            var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
            if (ctrl == null) { Debug.LogError("[Feel] " + ControllerPath + " missing — run CharacterBuilder.BuildAll first"); return; }
            // 1) remember the character's fitted time scales (clip, |position|) -> time scale
            var fits = new List<(string clip, float speed, float ts)>();
            foreach (var layer in ctrl.layers)
                foreach (var st in layer.stateMachine.states)
                    if (st.state.motion is BlendTree bt) CollectFits(bt, fits);
            // 2) clips by name: whatever the controller used + every imported clip in Art/Animations
            var clips = new Dictionary<string, AnimationClip>();
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { "Assets/HollowHours/Art/Animations" }))
                foreach (var c in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)).OfType<AnimationClip>())
                    if (!c.name.StartsWith("__preview__")) clips[c.name] = c;
            foreach (var c in ctrl.animationClips)
                if (c != null && AssetDatabase.GetAssetPath(c) != ControllerPath && !clips.ContainsKey(c.name)) clips[c.name] = c;
            var hands = new Dictionary<string, AnimationClip>();
            foreach (var guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { "Assets/HollowHours/Animation/Hands" }))
            {
                var c = AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(guid));
                if (c != null) hands[c.name] = c;
            }
            // 3) wipe in place (keeps the GUID the prefabs reference)
            ctrl.layers = new AnimatorControllerLayer[0];
            ctrl.parameters = new AnimatorControllerParameter[0];
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(ControllerPath))
                if (o != null && !(o is AnimatorController)) Object.DestroyImmediate(o, true);

            (float ts, float speed) Fit(string name, float target, float maxTs)
            {
                var cands = fits.Where(f => f.clip == name).ToList();
                if (cands.Count == 0) return (1f, target);
                var best = cands.OrderBy(f => Mathf.Abs(f.speed - target)).First();
                if (best.speed < 0.01f) return (best.ts, target);
                float natural = best.speed / Mathf.Max(0.01f, best.ts);
                float ts = Mathf.Clamp(target / natural, 0.6f, maxTs);
                return (ts, natural * ts);
            }
            var log = new StringBuilder("[Feel] survivor controller (standalone rebuild):");
            Build(ctrl, AssetDatabase.LoadAssetAtPath<AvatarMask>(UpperMaskPath), AssetDatabase.LoadAssetAtPath<AvatarMask>(FingersMaskPath),
                  n => clips.TryGetValue(n, out var c) ? c : null, Fit,
                  (c, layer) => BuildHandsLayerFallback(c, layer, hands), log);
            EditorUtility.SetDirty(ctrl);
            AssetDatabase.SaveAssets();
            Debug.Log(log.ToString());
        }

        static void CollectFits(BlendTree bt, List<(string, float, float)> fits)
        {
            foreach (var ch in bt.children)
            {
                if (ch.motion is BlendTree sub) { CollectFits(sub, fits); continue; }
                if (ch.motion is AnimationClip c)
                {
                    float sp = bt.blendType == BlendTreeType.Simple1D ? ch.threshold : ch.position.magnitude;
                    fits.Add((c.name, sp, ch.timeScale));
                }
            }
        }

        /// <summary>
        /// Builds parameters, the four layers (Base, UpperBody, Action, Hands) and all states into a wiped controller.
        /// clip(name) returns null for clips that are not imported (fallbacks are used). fit(clip, targetSpeed, maxTimeScale)
        /// returns (timeScale, resulting speed). buildHandsLayer(ctrl, 3) fills the fingers layer (character owner).
        /// </summary>
        public static void Build(AnimatorController ctrl, AvatarMask upperMask, AvatarMask fingersMask,
                                 Func<string, AnimationClip> clip, Func<string, float, float, (float ts, float speed)> fit,
                                 Action<AnimatorController, int> buildHandsLayer, StringBuilder log)
        {
            _clip = clip; _fit = fit; _ctrl = ctrl; _log = log ?? new StringBuilder();
            try
            {
                AddParameters(ctrl);
                ctrl.AddLayer("Base");
                ctrl.AddLayer("UpperBody");
                ctrl.AddLayer("Action");
                ctrl.AddLayer("Hands");
                var layers = ctrl.layers;
                layers[0].defaultWeight = 1f; layers[0].iKPass = true;   // SurvivorIK: foot placement, landing dip, look-at
                layers[1].defaultWeight = 1f; layers[1].avatarMask = upperMask; layers[1].blendingMode = AnimatorLayerBlendingMode.Override;
                layers[2].defaultWeight = 1f; layers[2].blendingMode = AnimatorLayerBlendingMode.Override;
                layers[3].defaultWeight = 1f; layers[3].avatarMask = fingersMask; layers[3].blendingMode = AnimatorLayerBlendingMode.Override;
                ctrl.layers = layers;

                BuildBaseLayer(ctrl);
                BuildUpperLayer(ctrl);
                BuildActionLayer(ctrl);
                if (buildHandsLayer != null) buildHandsLayer(ctrl, 3);
                EditorUtility.SetDirty(ctrl);
            }
            finally { _clip = null; _fit = null; _ctrl = null; StrideProbe.Done(); }
        }

        // ================================================================ internals
        static Func<string, AnimationClip> _clip;
        static Func<string, float, float, (float ts, float speed)> _fit;
        static AnimatorController _ctrl;
        static StringBuilder _log;

        static AnimationClip C(string name, params string[] fallbacks)
        {
            var c = _clip?.Invoke(name);
            if (c != null) return c;
            foreach (var f in fallbacks) { c = _clip?.Invoke(f); if (c != null) { _log.Append($"\n  (clip {name} missing -> {f})"); return c; } }
            _log.Append($"\n  (clip {name} missing)");
            return null;
        }

        static (float ts, float speed) Fit(string name, float target, float maxTs = MaxTimeScale)
        {
            if (_fit == null) return (1f, target);
            return _fit(name, target, maxTs);
        }

        static void AddParameters(AnimatorController ctrl)
        {
            void P(string n, AnimatorControllerParameterType t) => ctrl.AddParameter(n, t);
            // contract (docs/ARCHITECTURE.md)
            P("Speed", AnimatorControllerParameterType.Float);
            P("MoveX", AnimatorControllerParameterType.Float);
            P("MoveZ", AnimatorControllerParameterType.Float);
            P("Grounded", AnimatorControllerParameterType.Bool);
            P("VerticalSpeed", AnimatorControllerParameterType.Float);
            P("Crouch", AnimatorControllerParameterType.Bool);
            P("Jump", AnimatorControllerParameterType.Trigger);
            P("Downed", AnimatorControllerParameterType.Bool);
            P("Dead", AnimatorControllerParameterType.Bool);
            P("Reviving", AnimatorControllerParameterType.Bool);
            P("Interact", AnimatorControllerParameterType.Trigger);
            P("InteractType", AnimatorControllerParameterType.Int);
            P("TurnSpeed", AnimatorControllerParameterType.Float);
            // character extras
            P("Tension", AnimatorControllerParameterType.Float);
            P("Fidget", AnimatorControllerParameterType.Trigger);
            P("WakeUp", AnimatorControllerParameterType.Trigger);
            P("HandGrip", AnimatorControllerParameterType.Float);
            // feel
            P("JumpKind", AnimatorControllerParameterType.Int);    // 0 standing, 1 moving
            P("LandKind", AnimatorControllerParameterType.Int);    // 0 soft, 1 light, 2 heavy, 3 roll (set at touch-down)
            var ps = ctrl.parameters;
            foreach (var p in ps) if (p.name == "Grounded") p.defaultBool = true;
            ctrl.parameters = ps;
        }

        static void AddChild(BlendTree tree, Motion m, Vector2 pos, float ts)
        {
            if (m == null) return;
            tree.AddChild(m, pos);
            var ch = tree.children;
            ch[ch.Length - 1].timeScale = ts;
            tree.children = ch;
        }

        static AnimatorStateTransition T(AnimatorState from, AnimatorState to, float duration, float exitTime = -1f, float offset = 0f)
        {
            var t = from.AddTransition(to);
            t.hasExitTime = exitTime >= 0f;
            if (exitTime >= 0f) t.exitTime = exitTime;
            t.hasFixedDuration = true;
            t.duration = duration;
            t.offset = offset;
            t.interruptionSource = TransitionInterruptionSource.None;
            return t;
        }

        static void Place(AnimatorStateMachine sm, AnimatorState st, Vector3 pos)
        {
            var a = sm.states;
            for (int i = 0; i < a.Length; i++) if (a[i].state == st) a[i].position = pos;
            sm.states = a;
        }

        static AnimatorState State(AnimatorStateMachine sm, string name, Motion motion, Vector3 pos, bool footIK = true, float speed = 1f)
        {
            var s = sm.AddState(name, pos);
            s.motion = motion;
            s.iKOnFeet = footIK;
            s.speed = speed;
            s.writeDefaultValues = true;
            return s;
        }

        // ---------------------------------------------------------------- derived clips (sub-assets of the controller)
        /// <summary>
        /// A new Humanoid clip with the curves of src between t0 and t1 (shifted to start at 0). Settings (root baking) are
        /// copied from src; loop as given. yOffset adds to the body height curve (RootT.y) — used to take the clip's own
        /// vertical travel out of air poses, because the capsule already moves.
        /// </summary>
        static AnimationClip Cut(string name, AnimationClip src, float t0, float t1, bool loop, float yOffset = 0f, float holdSeconds = 0f)
        {
            if (src == null) return null;
            t0 = Mathf.Clamp(t0, 0f, src.length); t1 = Mathf.Clamp(t1, t0 + 1f / 60f, src.length);
            var dst = new AnimationClip { name = name, frameRate = src.frameRate > 0 ? src.frameRate : 30f };
            foreach (var b in AnimationUtility.GetCurveBindings(src))
            {
                var curve = AnimationUtility.GetEditorCurve(src, b);
                if (curve == null) continue;
                var keys = new List<Keyframe>();
                // resample at 60 Hz inside the window (exact values at the borders, no tangent surprises)
                float step = 1f / 60f;
                for (float t = t0; t < t1 + step * 0.5f; t += step)
                {
                    float tt = Mathf.Min(t, t1);
                    float v = curve.Evaluate(tt);
                    if (b.propertyName == "RootT.y") v += yOffset;
                    keys.Add(new Keyframe(tt - t0, v));
                }
                if (holdSeconds > 0f && keys.Count > 0)
                {
                    var last = keys[keys.Count - 1];
                    keys.Add(new Keyframe(last.time + holdSeconds, last.value));
                }
                var nc = new AnimationCurve(keys.ToArray());
                for (int i = 0; i < nc.length; i++) { AnimationUtility.SetKeyLeftTangentMode(nc, i, AnimationUtility.TangentMode.Linear); AnimationUtility.SetKeyRightTangentMode(nc, i, AnimationUtility.TangentMode.Linear); }
                AnimationUtility.SetEditorCurve(dst, b, nc);
            }
            var s = AnimationUtility.GetAnimationClipSettings(src);
            s.startTime = 0f; s.stopTime = (t1 - t0) + holdSeconds;
            s.loopTime = loop; s.cycleOffset = 0f;
            AnimationUtility.SetAnimationClipSettings(dst, s);
            dst.hideFlags = HideFlags.None;
            AssetDatabase.AddObjectToAsset(dst, _ctrl);
            _log.Append($"\n  cut {name,-16} {src.name} [{t0:F2}..{t1:F2}] {(loop ? "loop" : "once")}{(yOffset != 0f ? $" y{yOffset:+0.00;-0.00}" : "")}");
            return dst;
        }

        /// <summary>A one-frame pose of src at time t, held (loop) — for air poses inside a blend tree.</summary>
        static AnimationClip Pose(string name, AnimationClip src, float t, float yOffset = 0f) =>
            src == null ? null : Cut(name, src, t, Mathf.Min(src.length, t + 1f / 60f), true, yOffset, 0.25f);

        /// <summary>One piece of a composed clip: src from t0 to t1 (t1 &lt; t0 plays it backwards).</summary>
        struct Seg { public AnimationClip src; public float t0, t1; public Seg(AnimationClip s, float a, float b) { src = s; t0 = a; t1 = b; } }

        /// <summary>
        /// A new clip made of segments played one after another (60 Hz resample). Between segments the first frames of the
        /// next one fade in from the last pose of the previous one over <paramref name="blend"/> seconds (no pops).
        /// The body rotation (RootQ) is slerped as a quaternion. Settings come from the first segment's clip.
        /// Returns null when any source is missing.
        /// </summary>
        /// <summary>A 1 s clip holding src's pose at time t (looping, 2 keys per curve). Sub-asset of the controller.</summary>
        static AnimationClip StillPose(string name, AnimationClip src, float t)
        {
            if (src == null) return null;
            var dst = new AnimationClip { name = name, frameRate = 60f };
            foreach (var b in AnimationUtility.GetCurveBindings(src))
            {
                var c = AnimationUtility.GetEditorCurve(src, b);
                if (c == null) continue;
                float v = c.Evaluate(Mathf.Clamp(t, 0f, src.length));
                AnimationUtility.SetEditorCurve(dst, b, new AnimationCurve(new Keyframe(0f, v), new Keyframe(1f, v)));
            }
            var st = AnimationUtility.GetAnimationClipSettings(src);
            st.startTime = 0f; st.stopTime = 1f; st.loopTime = true; st.cycleOffset = 0f;
            AnimationUtility.SetAnimationClipSettings(dst, st);
            AssetDatabase.AddObjectToAsset(dst, _ctrl);
            return dst;
        }

        static AnimationClip Compose(string name, float blend, params Seg[] segs)
        {
            if (segs == null || segs.Length == 0 || segs.Any(s => s.src == null)) return null;
            const float step = 1f / 60f;
            // sample times (local time in the new clip -> segment index + source time)
            var plan = new List<(int seg, float t, float w)>();   // w: weight of the current segment vs. previous segment's end pose
            float total = 0f;
            for (int i = 0; i < segs.Length; i++)
            {
                var s = segs[i];
                float a = Mathf.Clamp(s.t0, 0f, s.src.length), b = Mathf.Clamp(s.t1, 0f, s.src.length);
                float len = Mathf.Abs(b - a);
                int n = Mathf.Max(1, Mathf.RoundToInt(len / step));
                for (int k = (i == 0 ? 0 : 1); k <= n; k++)
                {
                    float u = (float)k / n;
                    float local = u * len;
                    float w = i == 0 || blend <= 0f ? 1f : Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(local / blend));
                    plan.Add((i, Mathf.Lerp(a, b, u), w));
                }
                total += len;
            }
            var bindings = new List<EditorCurveBinding>();
            var seen = new HashSet<string>();
            foreach (var s in segs)
                foreach (var b in AnimationUtility.GetCurveBindings(s.src))
                    if (seen.Add(b.path + "|" + b.propertyName)) bindings.Add(b);
            var cache = new Dictionary<(int, string), AnimationCurve>();
            float Eval(int seg, EditorCurveBinding b, float t, float fallback)
            {
                var key = (seg, b.path + "|" + b.propertyName);
                if (!cache.TryGetValue(key, out var c)) cache[key] = c = AnimationUtility.GetEditorCurve(segs[seg].src, b);
                return c != null ? c.Evaluate(t) : fallback;
            }
            var dst = new AnimationClip { name = name, frameRate = 60f };
            var values = new Dictionary<string, float[]>();
            foreach (var b in bindings)
            {
                var arr = new float[plan.Count];
                float last = 0f;
                for (int j = 0; j < plan.Count; j++)
                {
                    var (seg, t, w) = plan[j];
                    float v = Eval(seg, b, t, last);
                    if (w < 1f && seg > 0)
                    {
                        float prevEnd = Eval(seg - 1, b, Mathf.Clamp(segs[seg - 1].t1, 0f, segs[seg - 1].src.length), v);
                        v = Mathf.Lerp(prevEnd, v, w);
                    }
                    arr[j] = v; last = v;
                }
                values[b.path + "|" + b.propertyName] = arr;
            }
            // RootQ: redo the blended frames as a proper slerp (component lerp is fine elsewhere)
            string RQ(string c) => "|RootQ." + c;
            if (values.ContainsKey(RQ("x")) && values.ContainsKey(RQ("y")) && values.ContainsKey(RQ("z")) && values.ContainsKey(RQ("w")))
            {
                var bx = bindings.First(b => b.propertyName == "RootQ.x"); var by = bindings.First(b => b.propertyName == "RootQ.y");
                var bz = bindings.First(b => b.propertyName == "RootQ.z"); var bw = bindings.First(b => b.propertyName == "RootQ.w");
                Quaternion Q(int seg, float t) => new Quaternion(Eval(seg, bx, t, 0), Eval(seg, by, t, 0), Eval(seg, bz, t, 0), Eval(seg, bw, t, 1));
                for (int j = 0; j < plan.Count; j++)
                {
                    var (seg, t, w) = plan[j];
                    var q = Q(seg, t);
                    if (w < 1f && seg > 0) q = Quaternion.Slerp(Q(seg - 1, Mathf.Clamp(segs[seg - 1].t1, 0f, segs[seg - 1].src.length)), q, w);
                    values[RQ("x")][j] = q.x; values[RQ("y")][j] = q.y; values[RQ("z")][j] = q.z; values[RQ("w")][j] = q.w;
                }
            }
            foreach (var b in bindings)
            {
                var arr = values[b.path + "|" + b.propertyName];
                var keys = new Keyframe[arr.Length];
                for (int j = 0; j < arr.Length; j++) keys[j] = new Keyframe(j * step, arr[j]);
                var nc = new AnimationCurve(keys);
                for (int i = 0; i < nc.length; i++) { AnimationUtility.SetKeyLeftTangentMode(nc, i, AnimationUtility.TangentMode.Linear); AnimationUtility.SetKeyRightTangentMode(nc, i, AnimationUtility.TangentMode.Linear); }
                AnimationUtility.SetEditorCurve(dst, b, nc);
            }
            var st = AnimationUtility.GetAnimationClipSettings(segs[0].src);
            st.startTime = 0f; st.stopTime = (plan.Count - 1) * step;
            st.loopTime = false; st.cycleOffset = 0f;
            AnimationUtility.SetAnimationClipSettings(dst, st);
            AssetDatabase.AddObjectToAsset(dst, _ctrl);
            _log.Append($"\n  compose {name,-14} " + string.Join(" + ", segs.Select(s => $"{s.src.name}[{s.t0:F2}->{s.t1:F2}]")) + $" = {(plan.Count - 1) * step:F2}s");
            return dst;
        }

        // ================================================================ base layer
        static void BuildBaseLayer(AnimatorController ctrl)
        {
            var sm = ctrl.layers[0].stateMachine;
            sm.anyStatePosition = new Vector3(40, 380); sm.entryPosition = new Vector3(40, 120); sm.exitPosition = new Vector3(1100, 120);

            // ---- standing still: its own state with the living idle. Blend trees sync their children's cycles, so a long
            // idle clip at the centre of the locomotion tree stretched the walk (legs at ~0.65x at 80 % stick: the stance
            // foot skated ~37 cm/s). The tree's centre is now a still pose whose cycle lasts exactly one walk cycle.
            var idleSt = ctrl.CreateBlendTreeInController("Idle", out var idle, 0);
            idle.blendType = BlendTreeType.Simple1D; idle.blendParameter = "Tension"; idle.useAutomaticThresholds = false;
            idleSt.iKOnFeet = true; idleSt.tag = "Loco"; idleSt.writeDefaultValues = true;
            Place(sm, idleSt, new Vector3(300, 220));

            // ---- standing locomotion: 2D freeform directional on local velocity
            var loco = ctrl.CreateBlendTreeInController("Locomotion", out var lt, 0);
            lt.blendType = BlendTreeType.FreeformDirectional2D; lt.blendParameter = "MoveX"; lt.blendParameterY = "MoveZ";
            var cIdle = C("Idle");
            if (cIdle != null) idle.AddChild(cIdle, 0f);
            var cTense = C("IdleTense", "Idle");
            // Tension 0..1 (CharacterVisuals). The tense mocap is a strong crouch-forward; at full tension show 60 % of it so
            // survivors read wary, not hunched (threshold 1.65 -> weight 0.6 at Tension 1).
            if (cTense != null) idle.AddChild(cTense, TenseIdleThreshold);
            var cycle = new Dictionary<string, float>();
            // the still centre of a moving tree: one frame of 'src' held for 1 s, played so it lasts one cycle of 'cycleOf'
            void Centre(BlendTree tree, string name, AnimationClip src, string cycleOf)
            {
                var pose = src != null ? StillPose(name, src, 0f) : null;
                if (pose == null) return;
                float dur = cycle.TryGetValue(cycleOf, out var d) ? d : 1f;
                AddChild(tree, pose, Vector2.zero, pose.length / Mathf.Max(0.1f, dur));
                _log.Append($"\n  {tree.name,-10} centre {name} (still, cycle {dur:F2}s like {cycleOf})");
            }
            void Dir(BlendTree tree, string clip, Vector2 dir, float target, float maxTs = MaxTimeScale)
            {
                var c = C(clip);
                if (c == null) return;
                var (ts, v) = Fit(clip, target, maxTs);
                // the tree position must be the speed the planted foot really moves at on our bodies (else it slides):
                // measured on the reference survivor (StrideProbe); the character's estimate is the fallback
                float nat = StrideProbe.Natural(c);
                string src = "fit";
                if (!float.IsNaN(nat) && nat > 0.05f) { ts = Mathf.Clamp(target / nat, 0.6f, maxTs); v = nat * ts; src = $"stride {nat:F2}"; }
                AddChild(tree, c, dir * v, ts);
                if (clip == "Walk_F" || clip == "Crouch_F") cycle[clip] = c.length / Mathf.Max(0.01f, ts);
                _log.Append($"\n  {tree.name,-10} {clip,-12} target {target:F2} -> {v:F2} (x{ts:F2}, {src})");
            }
            Dir(lt, "Walk_F", Vector2.up, WalkSpeed);
            Dir(lt, "Run_F", Vector2.up, RunSpeed);
            Dir(lt, "Sprint_F", Vector2.up, SprintSpeed);
            Dir(lt, "Walk_B", Vector2.down, WalkSpeed);
            Dir(lt, "Run_B", Vector2.down, RunSpeed);
            Dir(lt, "Strafe_L", Vector2.left, WalkSpeed);
            Dir(lt, "Strafe_L", Vector2.left, RunSpeed);
            Dir(lt, "Strafe_R", Vector2.right, WalkSpeed);
            Dir(lt, "Strafe_R", Vector2.right, RunSpeed);
            Centre(lt, "HH_LocoPose", cIdle, "Walk_F");
            loco.iKOnFeet = true; loco.tag = "Loco"; loco.writeDefaultValues = true;
            Place(sm, loco, new Vector3(300, 120));
            sm.defaultState = idleSt;

            // ---- crouch
            var crouch = ctrl.CreateBlendTreeInController("Crouch", out var ct, 0);
            ct.blendType = BlendTreeType.FreeformDirectional2D; ct.blendParameter = "MoveX"; ct.blendParameterY = "MoveZ";
            var cCI = C("Crouch_Idle");
            Dir(ct, "Crouch_F", Vector2.up, CrouchSpeed);
            Dir(ct, "Crouch_B", Vector2.down, CrouchSpeed);
            Dir(ct, "Crouch_L", Vector2.left, CrouchSpeed);
            Dir(ct, "Crouch_R", Vector2.right, CrouchSpeed);
            Centre(ct, "HH_CrouchPose", cCI, "Crouch_F");
            AnimatorState crouchIdle = null;
            if (cCI != null)
            {
                crouchIdle = State(sm, "CrouchIdle", cCI, new Vector3(40, 0));
                crouchIdle.iKOnFeet = true; crouchIdle.tag = "Crouch"; crouchIdle.writeDefaultValues = true;
            }
            crouch.iKOnFeet = true; crouch.tag = "Crouch"; crouch.writeDefaultValues = true;
            Place(sm, crouch, new Vector3(300, 0));

            // ---- downed: lying idle <-> crawl on Speed
            var downed = ctrl.CreateBlendTreeInController("Downed", out var dt, 0);
            dt.blendType = BlendTreeType.Simple1D; dt.blendParameter = "Speed"; dt.useAutomaticThresholds = false;
            var (cts, cv) = Fit("Crawl", CrawlSpeed, MaxCrawlTimeScale);
            var cDI = C("DownedIdle"); var cCr = C("Crawl");
            if (cDI != null) dt.AddChild(cDI, 0f);
            if (cCr != null) { dt.AddChild(cCr, cv); var dch = dt.children; dch[dch.Length - 1].timeScale = cts; dt.children = dch; }
            downed.iKOnFeet = false; downed.tag = "Downed"; downed.writeDefaultValues = true;
            Place(sm, downed, new Vector3(600, 560));

            var fidget = State(sm, "IdleLook", C("IdleLook", "Idle"), new Vector3(600, 0));

            // ---- jump / air / land
            var jStart = C("Jump_Start"); var jLoop = C("Jump_Loop"); var jLand = C("Jump_Land");
            // standing: knees bend (Jump_Land backwards into the crouch) then push off (Jump_Start)
            var standClip = jLand != null && jStart != null
                ? Compose("HH_JumpStand", 0.03f, new Seg(jLand, AnticipationFrom, LandMatchesStart), new Seg(jStart, 0f, JumpStartAirFrom))
                : Cut("HH_JumpStand", jStart, 0f, JumpStartAirFrom, false);
            float anticip = jLand != null ? AnticipationFrom - LandMatchesStart : 0f;
            // crouch + push-off (source seconds) must last StandJumpDelay in game time
            float standSpeed = Mathf.Clamp((anticip + JumpStartTakeoff) / StandJumpDelay, 0.8f, 3f);
            float standExit = standClip != null ? Mathf.Clamp01((anticip + JumpStartAirFrom - 0.05f) / standClip.length) : 0.9f;
            var runClip = jStart != null ? Cut("HH_JumpRun", jStart, JumpStartTakeoff - 0.01f, JumpStartAirFrom + 0.1f, false) : jLoop;
            var rise = jStart != null ? Pose("HH_AirRise", jStart, 0.27f) : jLoop;
            var apex = jLoop;
            var reach = jLand != null ? Pose("HH_AirReach", jLand, 0f) : jLoop;   // legs reaching for the ground

            var jumpStand = State(sm, "JumpStand", standClip, new Vector3(40, 260), false, standSpeed);
            var jumpRun = State(sm, "JumpRun", runClip, new Vector3(40, 330), false, 1.4f);
            var air = ctrl.CreateBlendTreeInController("Airborne", out var at, 0);
            at.blendType = BlendTreeType.Simple1D; at.blendParameter = "VerticalSpeed"; at.useAutomaticThresholds = false;
            if (reach != null) at.AddChild(reach, -9f);
            if (apex != null) { at.AddChild(apex, -3f); at.AddChild(apex, 0f); }
            if (rise != null) at.AddChild(rise, 3.5f);
            air.iKOnFeet = false; air.writeDefaultValues = true;
            Place(sm, air, new Vector3(320, 300));
            var lightClip = jLand != null ? Compose("HH_LandLight", 0.05f, new Seg(jLand, 0f, LandLightAbsorbEnd), new Seg(jLand, LandLightRiseFrom, LandLightEnd)) : null;
            var landLight = State(sm, "LandLight", lightClip, new Vector3(620, 260), true, 1.15f);
            var landHeavy = State(sm, "LandHeavy", jLand, new Vector3(620, 340), true, 1.1f);
            var rollSrc = C("Roll");
            var rollClip = rollSrc != null && jLand != null
                ? Compose("HH_LandRoll", 0.12f, new Seg(jLand, 0f, LandMatchesStart), new Seg(rollSrc, RollTumbleFrom, rollSrc.length))
                : rollSrc;
            var roll = rollClip != null ? State(sm, "Roll", rollClip, new Vector3(620, 420), false, 1.15f) : null;
            jumpStand.tag = "Air"; jumpRun.tag = "Air"; air.tag = "Air"; landLight.tag = "Land"; landHeavy.tag = "Land"; if (roll != null) roll.tag = "Land";

            var goDown = State(sm, "GoDown", C("GoDown"), new Vector3(300, 560), false, 1.15f);
            var getUp = State(sm, "GetUp", C("GetUp"), new Vector3(900, 480), false, 1.0f);
            var death = State(sm, "Death", C("Death01"), new Vector3(40, 640), false);
            var deadDowned = State(sm, "DeadDowned", C("LieProne"), new Vector3(600, 700), false, 0f);
            var wake = State(sm, "WakeUp", C("WakeUp"), new Vector3(900, 0), false);
            death.tag = "Dead"; deadDowned.tag = "Dead"; goDown.tag = "Downed"; getUp.tag = "GetUp"; wake.tag = "GetUp";

            // standing still <-> moving (the tree's still centre hands over to the living idle)
            T(idleSt, loco, 0.1f).AddCondition(AnimatorConditionMode.Greater, 0.05f, "Speed");
            T(loco, idleSt, 0.25f).AddCondition(AnimatorConditionMode.Less, 0.04f, "Speed");
            // locomotion <-> crouch
            T(loco, crouch, 0.25f).AddCondition(AnimatorConditionMode.If, 0, "Crouch");
            T(idleSt, crouch, 0.25f).AddCondition(AnimatorConditionMode.If, 0, "Crouch");
            T(crouch, loco, 0.25f).AddCondition(AnimatorConditionMode.IfNot, 0, "Crouch");
            if (crouchIdle != null)
            {
                T(crouchIdle, crouch, 0.1f).AddCondition(AnimatorConditionMode.Greater, 0.05f, "Speed");
                var tci = T(crouch, crouchIdle, 0.25f); tci.AddCondition(AnimatorConditionMode.Less, 0.04f, "Speed"); tci.AddCondition(AnimatorConditionMode.If, 0, "Crouch");
                T(crouchIdle, idleSt, 0.25f).AddCondition(AnimatorConditionMode.IfNot, 0, "Crouch");
            }
            // idle fidget (CharacterVisuals fires the trigger after a while standing still)
            var tf = T(idleSt, fidget, 0.35f); tf.AddCondition(AnimatorConditionMode.If, 0, "Fidget"); tf.AddCondition(AnimatorConditionMode.Less, 0.05f, "Speed");
            T(fidget, idleSt, 0.4f, 0.92f);
            T(fidget, loco, 0.2f).AddCondition(AnimatorConditionMode.Greater, 0.2f, "Speed");
            T(fidget, crouch, 0.25f).AddCondition(AnimatorConditionMode.If, 0, "Crouch");

            // take-off (Jump trigger + JumpKind) and walking off a ledge (driver delays Grounded=false by a grace time)
            var grounders = new List<AnimatorState> { idleSt, loco, crouch, fidget, landLight, landHeavy };
            if (crouchIdle != null) grounders.Add(crouchIdle);
            if (roll != null) grounders.Add(roll);
            foreach (var from in grounders)
            {
                var ts = T(from, jumpStand, 0.06f); ts.AddCondition(AnimatorConditionMode.If, 0, "Jump"); ts.AddCondition(AnimatorConditionMode.Equals, 0, "JumpKind");
                var tr = T(from, jumpRun, 0.08f); tr.AddCondition(AnimatorConditionMode.If, 0, "Jump"); tr.AddCondition(AnimatorConditionMode.Equals, 1, "JumpKind");
                var tfall = T(from, air, 0.15f);
                tfall.AddCondition(AnimatorConditionMode.IfNot, 0, "Grounded"); tfall.AddCondition(AnimatorConditionMode.Less, -1.0f, "VerticalSpeed");
                // thrown upward without a Jump trigger (a missed remote trigger, a vault): straight into the air blend
                var trise = T(from, air, 0.15f);
                trise.AddCondition(AnimatorConditionMode.IfNot, 0, "Grounded"); trise.AddCondition(AnimatorConditionMode.Greater, 1.5f, "VerticalSpeed");
            }
            // coyote jump after the fall pose already started: leap from the air state
            var tco = T(air, jumpRun, 0.08f); tco.AddCondition(AnimatorConditionMode.If, 0, "Jump");
            T(jumpStand, air, 0.15f, standExit);
            T(jumpRun, air, 0.18f, 0.8f);

            // touch-down: LandKind is written the same frame Grounded becomes true
            foreach (var from in new[] { jumpStand, jumpRun, air })
            {
                if (roll != null) { var tro = T(from, roll, 0.06f); tro.AddCondition(AnimatorConditionMode.If, 0, "Grounded"); tro.AddCondition(AnimatorConditionMode.Equals, 3, "LandKind"); }
                var th = T(from, landHeavy, 0.05f); th.AddCondition(AnimatorConditionMode.If, 0, "Grounded"); th.AddCondition(AnimatorConditionMode.Equals, 2, "LandKind");
                var tl = T(from, landLight, 0.06f); tl.AddCondition(AnimatorConditionMode.If, 0, "Grounded"); tl.AddCondition(AnimatorConditionMode.Equals, 1, "LandKind");
                var tc = T(from, crouch, 0.14f); tc.AddCondition(AnimatorConditionMode.If, 0, "Grounded"); tc.AddCondition(AnimatorConditionMode.If, 0, "Crouch");
                var ts = T(from, loco, 0.12f); ts.AddCondition(AnimatorConditionMode.If, 0, "Grounded");   // soft: keep running
            }
            T(landLight, loco, 0.2f, 0.8f);
            T(landLight, loco, 0.14f).AddCondition(AnimatorConditionMode.Greater, 0.9f, "Speed");
            T(landLight, crouch, 0.2f).AddCondition(AnimatorConditionMode.If, 0, "Crouch");
            T(landHeavy, loco, 0.3f, 0.78f);
            var thm = T(landHeavy, loco, 0.22f, 0.4f); thm.AddCondition(AnimatorConditionMode.Greater, 1.2f, "Speed");
            T(landHeavy, crouch, 0.2f).AddCondition(AnimatorConditionMode.If, 0, "Crouch");
            if (roll != null)
            {
                // the tail of the roll is standing up on the spot: while still running, hand over to the run early
                T(roll, loco, 0.25f, 0.56f).AddCondition(AnimatorConditionMode.Greater, 1.2f, "Speed");
                T(roll, loco, 0.22f, 0.82f);
            }

            // downed / dead (explicit transitions; AnyState would re-enter while the bools stay true)
            var all = new List<AnimatorState> { idleSt, loco, crouch, fidget, jumpStand, jumpRun, air, landLight, landHeavy, wake, getUp };
            if (crouchIdle != null) all.Add(crouchIdle);
            if (roll != null) all.Add(roll);
            foreach (var from in all)
            {
                var td = T(from, goDown, 0.2f);
                td.AddCondition(AnimatorConditionMode.If, 0, "Downed"); td.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
                T(from, death, 0.2f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            }
            T(goDown, downed, 0.4f, 0.86f);   // the collapse ends low on the knees: the blend puts the hands down
            T(goDown, deadDowned, 0.5f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            T(downed, deadDowned, 0.6f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
            var tup = T(downed, getUp, 0.3f);
            tup.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed"); tup.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            T(getUp, loco, 0.4f, 0.9f);
            var tr1 = T(death, loco, 0.3f); tr1.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead"); tr1.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed");
            var tr2 = T(deadDowned, downed, 0.3f); tr2.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead"); tr2.AddCondition(AnimatorConditionMode.If, 0, "Downed");
            var tr3 = T(deadDowned, getUp, 0.3f); tr3.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead"); tr3.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed");

            // wake-up (optional trigger: e.g. at the start of a night)
            var tw = sm.AddAnyStateTransition(wake);
            tw.AddCondition(AnimatorConditionMode.If, 0, "WakeUp");
            tw.hasExitTime = false; tw.duration = 0f; tw.hasFixedDuration = true; tw.canTransitionToSelf = false;
            T(wake, loco, 0.4f, 0.93f);
            T(wake, loco, 0.3f).AddCondition(AnimatorConditionMode.Greater, 0.6f, "Speed");
            _log.Append($"\n  JumpStand speed x{standSpeed:F2} (crouch+push {StandJumpDelay:F2} s, exit {standExit:F2}), roll {(roll != null ? "yes" : "no")}");
        }

        // ================================================================ upper body + action layers
        static void BuildUpperLayer(AnimatorController ctrl)
        {
            var sm = ctrl.layers[1].stateMachine;
            var empty = sm.AddState("Empty", new Vector3(300, 100)); empty.writeDefaultValues = true;
            sm.defaultState = empty;
            var press = State(sm, "PressButton", C("Interact"), new Vector3(600, 100), false, 1.1f);
            press.tag = "Fingers";   // UAL clip with authored fingers: CharacterVisuals fades the Hands layer out
            var t = T(empty, press, 0.15f);
            t.AddCondition(AnimatorConditionMode.If, 0, "Interact"); t.AddCondition(AnimatorConditionMode.Equals, 1, "InteractType");
            t.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed"); t.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            T(press, empty, 0.3f, 0.85f);
            T(press, empty, 0.15f).AddCondition(AnimatorConditionMode.If, 0, "Downed");
            T(press, empty, 0.15f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
        }

        static void BuildActionLayer(AnimatorController ctrl)
        {
            var sm = ctrl.layers[2].stateMachine;
            var empty = sm.AddState("Empty", new Vector3(300, 200)); empty.writeDefaultValues = true;
            sm.defaultState = empty;
            var lever = State(sm, "PullLever", C("PullLever"), new Vector3(650, 40), true, 1.1f);
            var pick = State(sm, "PickUp", C("PickUp_Table"), new Vector3(650, 140), true);
            var push = State(sm, "PushHeavy", C("Push_Loop"), new Vector3(650, 240), true);
            var revive = State(sm, "Revive", C("Fixing_Kneeling"), new Vector3(650, 360), true);
            lever.tag = "Grip"; push.tag = "Grip"; revive.tag = "Grip"; pick.tag = "Fingers";
            foreach (var (st, type) in new[] { (lever, 2), (pick, 3), (push, 5) })
            {
                var t = T(empty, st, 0.2f);
                t.AddCondition(AnimatorConditionMode.If, 0, "Interact"); t.AddCondition(AnimatorConditionMode.Equals, type, "InteractType");
                t.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed"); t.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
                T(st, empty, 0.3f, st == push ? 1.9f : 0.9f);
            }
            var tr = T(empty, revive, 0.35f);
            tr.AddCondition(AnimatorConditionMode.If, 0, "Reviving");
            tr.AddCondition(AnimatorConditionMode.IfNot, 0, "Downed"); tr.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
            T(revive, empty, 0.35f).AddCondition(AnimatorConditionMode.IfNot, 0, "Reviving");
            foreach (var st in new[] { lever, pick, push, revive })
            {
                T(st, empty, 0.15f).AddCondition(AnimatorConditionMode.If, 0, "Downed");
                T(st, empty, 0.15f).AddCondition(AnimatorConditionMode.If, 0, "Dead");
                if (st != revive) T(st, empty, 0.25f).AddCondition(AnimatorConditionMode.Greater, 0.6f, "Speed");
            }
        }

        // ================================================================ hands (standalone rebuild only)
        /// <summary>Same structure as CharacterBuilder.BuildSurvivorHandsLayer, from the hand clips already on disk.</summary>
        static void BuildHandsLayerFallback(AnimatorController ctrl, int layer, Dictionary<string, AnimationClip> hands)
        {
            AnimationClip H(string n) => hands.TryGetValue(n, out var c) ? c : null;
            var sm = ctrl.layers[layer].stateMachine;
            var handsState = ctrl.CreateBlendTreeInController("Hands", out var bt, layer);
            bt.blendType = BlendTreeType.Simple1D; bt.blendParameter = "HandGrip"; bt.useAutomaticThresholds = false;
            var bySpeed = bt.CreateBlendTreeChild(0f);
            bySpeed.name = "BySpeed"; bySpeed.blendType = BlendTreeType.Simple1D; bySpeed.blendParameter = "Speed"; bySpeed.useAutomaticThresholds = false;
            if (H("Survivor_Relaxed") != null) { bySpeed.AddChild(H("Survivor_Relaxed"), 0f); bySpeed.AddChild(H("Survivor_Relaxed"), WalkSpeed + 0.2f); }
            if (H("Survivor_Tight") != null) bySpeed.AddChild(H("Survivor_Tight"), RunSpeed + 0.3f);
            if (H("Survivor_Grip") != null) bt.AddChild(H("Survivor_Grip"), 1f);
            handsState.writeDefaultValues = true; handsState.iKOnFeet = false;
            Place(sm, handsState, new Vector3(300, 120));
            sm.defaultState = handsState;
            var downed = State(sm, "HandsDowned", H("Survivor_Flat"), new Vector3(600, 40), false);
            var dead = State(sm, "HandsDead", H("Survivor_Limp"), new Vector3(600, 220), false);
            void Tr(AnimatorState a, AnimatorState b, params (AnimatorConditionMode m, string p)[] cs)
            {
                var t = T(a, b, 0.3f);
                foreach (var c in cs) t.AddCondition(c.m, 0, c.p);
            }
            Tr(handsState, downed, (AnimatorConditionMode.If, "Downed"), (AnimatorConditionMode.IfNot, "Dead"));
            Tr(handsState, dead, (AnimatorConditionMode.If, "Dead"));
            Tr(downed, handsState, (AnimatorConditionMode.IfNot, "Downed"), (AnimatorConditionMode.IfNot, "Dead"));
            Tr(downed, dead, (AnimatorConditionMode.If, "Dead"));
            Tr(dead, handsState, (AnimatorConditionMode.IfNot, "Dead"), (AnimatorConditionMode.IfNot, "Downed"));
            Tr(dead, downed, (AnimatorConditionMode.IfNot, "Dead"), (AnimatorConditionMode.If, "Downed"));
        }
    }
}
