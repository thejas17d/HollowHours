// Hollow Hours - character pipeline, hands + LODs (owner: character). Part of CharacterBuilder.
//
// The mocap (CMU, 100STYLE) has no finger data, so without help every hand sits at the muscle-neutral half curl and
// reads as a loose fist. Here each finger pose is given as bend angles (degrees per joint, measured from the straight
// bind pose) and solved into Humanoid finger muscles for the actual avatar: every finger muscle is swept over [-1, 1]
// with a HumanPoseHandler and the value whose bone bend is closest to the target wins (logged as the calibration).
// The poses become constant Humanoid clips (Animation/Hands/<rig>_<pose>.anim) played on a fingers-only layer:
//   survivors: Relaxed (standing / walking) -> Tight (running), Grip (HandGrip = 1: lever, push, revive),
//              Flat (downed: palms on the ground), Limp (dead). CharacterVisuals drives HandGrip and fades the layer out
//              for UAL clips that carry authored fingers (state tag "Fingers").
//   hunter:    right hand gripping the pry-bar all the time, left hand Relaxed -> Tight with speed.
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
    public static partial class CharacterBuilder
    {
        const string HandsDir = AnimDir + "/Hands";
        const string FingersMaskPath = AnimDir + "/HH_Fingers.mask";

        // bend targets in degrees: (proximal, intermediate, distal) per finger, Thumb..Little
        static readonly Dictionary<string, Vector3[]> HandPoseTargets = new Dictionary<string, Vector3[]>
        {
            { "Relaxed", new[] { new Vector3(16, 14, 10), new Vector3(10, 16, 8), new Vector3(16, 21, 10), new Vector3(21, 25, 12), new Vector3(26, 29, 14) } },   // wave 3: gentle cascade (v0.2 read as claws)
            { "Tight",   new[] { new Vector3(12, 25, 25), new Vector3(55, 65, 35), new Vector3(60, 70, 38), new Vector3(65, 72, 40), new Vector3(70, 75, 40) } },
            { "Grip",    new[] { new Vector3(20, 35, 35), new Vector3(70, 85, 45), new Vector3(75, 88, 48), new Vector3(78, 90, 50), new Vector3(80, 90, 50) } },
            { "Flat",    new[] { new Vector3(0, 4, 4), new Vector3(3, 4, 3), new Vector3(3, 4, 3), new Vector3(4, 5, 3), new Vector3(5, 6, 4) } },
            { "Limp",    new[] { new Vector3(3, 8, 6), new Vector3(12, 16, 8), new Vector3(16, 20, 10), new Vector3(20, 24, 12), new Vector3(24, 26, 14) } },
        };
        static readonly string[] HandSides = { "Left", "Right" };
        // thumb rest per pose: distance from the thumb's last joint to the index middle joint, in index-phalanx lengths
        static readonly Dictionary<string, float> ThumbRest = new Dictionary<string, float>
        { { "Relaxed", 0.45f }, { "Tight", 0.3f }, { "Limp", 0.6f } };
        // solved muscles: rig -> pose -> side -> muscle name -> value
        static readonly Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, float>>>> HandMuscles =
            new Dictionary<string, Dictionary<string, Dictionary<string, Dictionary<string, float>>>>();
        static readonly Dictionary<string, AnimationClip> HandClips = new Dictionary<string, AnimationClip>();

        static AvatarMask MakeFingersMask()
        {
            var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(FingersMaskPath);
            if (mask == null) { mask = new AvatarMask(); AssetDatabase.CreateAsset(mask, FingersMaskPath); }
            for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
            {
                var part = (AvatarMaskBodyPart)i;
                mask.SetHumanoidBodyPartActive(part, part == AvatarMaskBodyPart.LeftFingers || part == AvatarMaskBodyPart.RightFingers);
            }
            mask.transformCount = 0;
            EditorUtility.SetDirty(mask);
            return mask;
        }

        /// <summary>"Left Index 2 Stretched" -> "LeftHand.Index.2 Stretched" (the Humanoid clip property name).</summary>
        static string MuscleProperty(string muscle)
        {
            var parts = muscle.Split(' ');
            return parts[0] + "Hand." + parts[1] + "." + string.Join(" ", parts.Skip(2));
        }

        /// <summary>Solve every HandPoseTargets pose into finger muscles for the avatar in fbxPath; writes rig_pose clips.</summary>
        static void BuildHandPoses(string fbxPath, string rig)
        {
            EnsureFolder(HandsDir);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var avatar = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Avatar>().FirstOrDefault();
            if (model == null || avatar == null || !avatar.isHuman) { Debug.LogError("[Character] hands: no humanoid avatar in " + fbxPath); return; }
            var inst = Object.Instantiate(model);
            inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var log = new StringBuilder($"[Character] hand pose calibration ({rig}): bend deg at muscle -1 / 0 / +1, then solved values");
            var result = new Dictionary<string, Dictionary<string, Dictionary<string, float>>>();
            try
            {
                var anim = inst.GetComponent<Animator>();
                if (anim != null) anim.enabled = false;
                var muscleIndex = new Dictionary<string, int>();
                for (int i = 0; i < HumanTrait.MuscleCount; i++) muscleIndex[HumanTrait.MuscleName[i]] = i;
                var hph = new HumanPoseHandler(avatar, inst.transform);
                var basePose = new HumanPose();
                hph.GetHumanPose(ref basePose);
                var bindLocal = inst.GetComponentsInChildren<Transform>().ToDictionary(t => t, t => t.localRotation);
                var bonesByHuman = new Dictionary<HumanBodyBones, Transform>();
                // bone transforms through a temporary enabled Animator (GetBoneTransform needs it)
                if (anim != null)
                {
                    anim.enabled = true;
                    foreach (HumanBodyBones b in Enum.GetValues(typeof(HumanBodyBones)))
                        if (b != HumanBodyBones.LastBone) { var t = anim.GetBoneTransform(b); if (t != null) bonesByHuman[b] = t; }
                    anim.enabled = false;
                }
                string[] segs = { "Proximal", "Intermediate", "Distal" };
                foreach (var side in HandSides)
                    for (int f = 0; f < 5; f++)
                        for (int k = 0; k < 3; k++)
                        {
                            string muscle = $"{side} {Fingers[f]} {k + 1} Stretched";
                            if (!muscleIndex.TryGetValue(muscle, out int mi)) continue;
                            var boneId = (HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), side + Fingers[f] + segs[k]);
                            if (!bonesByHuman.TryGetValue(boneId, out var bone)) continue;
                            // sweep
                            var vs = new float[21]; var ang = new float[21];
                            for (int i = 0; i <= 20; i++)
                            {
                                var p = basePose; p.muscles = (float[])basePose.muscles.Clone();
                                for (int q = 0; q < p.muscles.Length; q++) if (HumanTrait.MuscleName[q].Contains(" Stretched") && HumanTrait.MuscleName[q].StartsWith(side + " ") && Fingers.Any(fn => HumanTrait.MuscleName[q].Contains(" " + fn + " "))) p.muscles[q] = 0f;
                                vs[i] = -1f + i * 0.1f;
                                p.muscles[mi] = vs[i];
                                hph.SetHumanPose(ref p);
                                ang[i] = Quaternion.Angle(bindLocal[bone], bone.localRotation);
                            }
                            int straight = Array.IndexOf(ang, ang.Min());
                            int curlEnd = ang[0] > ang[20] ? 0 : 20;
                            int lo = Math.Min(straight, curlEnd), hi = Math.Max(straight, curlEnd);
                            if (f == 1 && side == "Right") log.Append($"\n  {muscle}: {ang[0]:F0} / {ang[10]:F0} / {ang[20]:F0} deg (straight at {vs[straight]:F1}, curl toward {vs[curlEnd]:F0})");
                            foreach (var kv in HandPoseTargets)
                            {
                                float target = kv.Value[f][k];
                                int best = lo; float err = float.MaxValue;
                                for (int i = lo; i <= hi; i++) { float e = Mathf.Abs(ang[i] - target); if (e < err) { err = e; best = i; } }
                                // refine between neighbours (linear)
                                float v = vs[best];
                                int nb = best + (best < hi && (best == lo || Mathf.Abs(ang[best + 1] - target) < Mathf.Abs(ang[best - 1] - target)) ? 1 : -1);
                                if (nb >= lo && nb <= hi && Mathf.Abs(ang[nb] - ang[best]) > 0.01f)
                                    v = Mathf.Lerp(vs[best], vs[nb], Mathf.Clamp01((target - ang[best]) / (ang[nb] - ang[best])));
                                if (!result.TryGetValue(kv.Key, out var bySide)) result[kv.Key] = bySide = new Dictionary<string, Dictionary<string, float>>();
                                if (!bySide.TryGetValue(side, out var ms)) bySide[side] = ms = new Dictionary<string, float>();
                                ms[muscle] = v;
                            }
                        }
                // pass 2: thumb placement. The bend solve alone leaves the thumb sticking straight out from the curled fingers
                // (the "C" hand) and Thumb Spread alone hardly moves it toward the index. Grid-search Thumb Spread x
                // Thumb 1 Stretched (other finger muscles neutral) for the thumb's last joint to rest at a set distance from
                // the index middle joint (thumb lying along the side of the index), with a small cost on extreme values.
                foreach (var side in HandSides)
                {
                    string ms1 = $"{side} Thumb Spread", ms2 = $"{side} Thumb 1 Stretched";
                    if (!muscleIndex.TryGetValue(ms1, out int mi1) || !muscleIndex.TryGetValue(ms2, out int mi2)) continue;
                    Transform B(string n) => bonesByHuman.TryGetValue((HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), side + n), out var t) ? t : null;
                    Transform td = B("ThumbDistal"), ii = B("IndexIntermediate"), ip = B("IndexProximal");
                    if (td == null || ii == null || ip == null) continue;
                    var dist = new float[21, 21];
                    float handLen = 1f;
                    for (int i = 0; i <= 20; i++)
                        for (int j = 0; j <= 20; j++)
                        {
                            var p = basePose; p.muscles = (float[])basePose.muscles.Clone();
                            for (int q = 0; q < p.muscles.Length; q++) if (HumanTrait.MuscleName[q].StartsWith(side + " ") && Fingers.Any(fn => HumanTrait.MuscleName[q].Contains(" " + fn + " "))) p.muscles[q] = 0f;
                            p.muscles[mi1] = -1f + i * 0.1f; p.muscles[mi2] = -1f + j * 0.1f;
                            hph.SetHumanPose(ref p);
                            dist[i, j] = Vector3.Distance(td.position, ii.position);
                            handLen = Vector3.Distance(ip.position, ii.position);   // index proximal phalanx (scale reference)
                        }
                    log.Append($"\n  {side} thumb: last joint to index PIP {dist[10, 10] * 100f:F1} cm at neutral, index phalanx {handLen * 100f:F1} cm");
                    foreach (var kv in ThumbRest)
                    {
                        float target = kv.Value * handLen, bestCost = float.MaxValue; int bi = 10, bj = 10;
                        for (int i = 0; i <= 20; i++)
                            for (int j = 0; j <= 20; j++)
                            {
                                float v1 = -1f + i * 0.1f, v2 = -1f + j * 0.1f;
                                float cost = Mathf.Abs(dist[i, j] - target) / handLen + 0.05f * (v1 * v1 + v2 * v2);
                                if (cost < bestCost) { bestCost = cost; bi = i; bj = j; }
                            }
                        if (result.TryGetValue(kv.Key, out var bySide) && bySide.TryGetValue(side, out var ms))
                        { ms[ms1] = -1f + bi * 0.1f; ms[ms2] = -1f + bj * 0.1f; }
                        if (side == "Right") log.Append($" | {kv.Key} spread {-1f + bi * 0.1f:F1} stretch {-1f + bj * 0.1f:F1} ({dist[bi, bj] * 100f:F1} cm)");
                    }
                }
                hph.Dispose();
            }
            finally { Object.DestroyImmediate(inst); }
            foreach (var pose in result)
            {
                var r = pose.Value.TryGetValue("Right", out var rm) ? rm : null;
                if (r != null) log.Append($"\n  {pose.Key,-8} right index {r.Where(kv => kv.Key.Contains("Index")).Select(kv => kv.Value.ToString("F2")).DefaultIfEmpty("-").Aggregate((a, b) => a + " " + b)}" +
                                         $", little {r.Where(kv => kv.Key.Contains("Little")).Select(kv => kv.Value.ToString("F2")).DefaultIfEmpty("-").Aggregate((a, b) => a + " " + b)}");
            }
            Debug.Log(log.ToString());
            HandMuscles[rig] = result;
            foreach (var pose in HandPoseTargets.Keys) MakeHandClip(rig, rig + "_" + pose, pose, pose);
        }

        /// <summary>Constant clip with the left hand in pose `left` and the right hand in pose `right` (both solved for `rig`).</summary>
        static AnimationClip MakeHandClip(string rig, string name, string left, string right)
        {
            if (!HandMuscles.TryGetValue(rig, out var poses)) return null;
            string path = $"{HandsDir}/{name}.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null) { clip = new AnimationClip { name = name }; AssetDatabase.CreateAsset(clip, path); }
            clip.ClearCurves();
            foreach (var (side, pose) in new[] { ("Left", left), ("Right", right) })
            {
                if (!poses.TryGetValue(pose, out var bySide) || !bySide.TryGetValue(side, out var ms)) continue;
                foreach (var kv in ms)
                {
                    var binding = EditorCurveBinding.FloatCurve("", typeof(Animator), MuscleProperty(kv.Key));
                    AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f, kv.Value));
                }
                // fingers slightly together for the curled poses, a little apart when flat
                for (int f = 1; f < 5; f++)
                {
                    float spread = pose == "Flat" ? 0.25f : pose == "Grip" || pose == "Tight" ? -0.3f : pose == "Relaxed" ? -0.12f : 0f;
                    var b = EditorCurveBinding.FloatCurve("", typeof(Animator), $"{side}Hand.{Fingers[f]}.Spread");
                    AnimationUtility.SetEditorCurve(clip, b, AnimationCurve.Constant(0f, 1f, spread));
                }
            }
            var st = AnimationUtility.GetAnimationClipSettings(clip);
            st.loopTime = true;
            AnimationUtility.SetAnimationClipSettings(clip, st);
            EditorUtility.SetDirty(clip);
            HandClips[name] = clip;
            return clip;
        }

        static AnimationClip H(string name)
        {
            if (HandClips.TryGetValue(name, out var c)) return c;
            c = AssetDatabase.LoadAssetAtPath<AnimationClip>($"{HandsDir}/{name}.anim");
            if (c == null) Debug.LogError("[Character] missing hand clip " + name);
            return c;
        }

        static void BuildSurvivorHandsLayer(AnimatorController ctrl, int layer)
        {
            var sm = ctrl.layers[layer].stateMachine;
            var hands = ctrl.CreateBlendTreeInController("Hands", out var bt, layer);
            bt.blendType = BlendTreeType.Simple1D; bt.blendParameter = "HandGrip"; bt.useAutomaticThresholds = false;
            var bySpeed = bt.CreateBlendTreeChild(0f);
            bySpeed.name = "BySpeed"; bySpeed.blendType = BlendTreeType.Simple1D; bySpeed.blendParameter = "Speed"; bySpeed.useAutomaticThresholds = false;
            bySpeed.AddChild(H("Survivor_Relaxed"), 0f);
            bySpeed.AddChild(H("Survivor_Relaxed"), WalkSpeed + 0.2f);
            bySpeed.AddChild(H("Survivor_Tight"), RunSpeed + 0.3f);
            bt.AddChild(H("Survivor_Grip"), 1f);
            hands.writeDefaultValues = true; hands.iKOnFeet = false;
            Place(sm, hands, new Vector3(300, 120));
            sm.defaultState = hands;
            var downed = State(sm, "HandsDowned", H("Survivor_Flat"), new Vector3(600, 40), false);
            var dead = State(sm, "HandsDead", H("Survivor_Limp"), new Vector3(600, 220), false);
            void Tr(AnimatorState a, AnimatorState b, params (AnimatorConditionMode m, string p)[] cs)
            {
                var t = T(a, b, 0.3f);
                foreach (var c in cs) t.AddCondition(c.m, 0, c.p);
            }
            Tr(hands, downed, (AnimatorConditionMode.If, "Downed"), (AnimatorConditionMode.IfNot, "Dead"));
            Tr(hands, dead, (AnimatorConditionMode.If, "Dead"));
            Tr(downed, hands, (AnimatorConditionMode.IfNot, "Downed"), (AnimatorConditionMode.IfNot, "Dead"));
            Tr(downed, dead, (AnimatorConditionMode.If, "Dead"));
            Tr(dead, hands, (AnimatorConditionMode.IfNot, "Dead"), (AnimatorConditionMode.IfNot, "Downed"));
            Tr(dead, downed, (AnimatorConditionMode.IfNot, "Dead"), (AnimatorConditionMode.If, "Downed"));
        }

        /// <summary>LOD0 -> LOD1 at ~25 % screen height (a 1.8 m body at ~6 m with a 60 deg camera), culled below 0.8 %.</summary>
        static void SetupLods(GameObject root, Renderer[] lod0, Renderer[] lod1, float height = 1.8f)
        {
            var l0 = lod0.Where(r => r != null).ToArray();
            var l1 = lod1.Where(r => r != null).ToArray();
            var lg = root.GetComponent<LODGroup>();
            if (l1.Length == 0) { if (lg != null) Object.DestroyImmediate(lg); return; }
            if (lg == null) lg = root.AddComponent<LODGroup>();
            lg.fadeMode = LODFadeMode.None;
            lg.SetLODs(new[] { new LOD(0.25f, l0), new LOD(0.008f, l1) });
            lg.localReferencePoint = new Vector3(0f, height * 0.5f, 0f);
            lg.size = height;
        }
    }
}
