// Hollow Hours — measures how fast a locomotion clip's planted foot travels under a real survivor (owner: feel).
// The blend-tree positions must equal the speed the feet actually push the ground back at, or the stance foot slides
// (the motion lab measured the walk's stance foot skating forward at ~37 cm/s: the clip's stride was slower than its
// tree position). Speeds estimated from the source mocap disagree with what Unity's humanoid retargeting produces on our
// bodies, so this plays the clip on the reference survivor in a PlayableGraph (edit mode, root motion off, foot IK on,
// like the blend tree) and measures the stance foot directly.
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace HollowHours.EditorTools
{
    public static class StrideProbe
    {
        /// <summary>The survivor whose proportions the shared controller is fitted to.</summary>
        public const string ReferencePrefab = "Assets/HollowHours/Prefabs/Characters/Survivor_00.prefab";
        const float AnkleToSole = 0.099f, ToeToSole = 0.026f;   // SurvivorIK defaults (measured on the MPFB survivors)
        const float StanceBand = 0.015f;                        // a foot whose sole is this close to its lowest is planted
        const float Hz = 120f;

        static GameObject _model;
        static Animator _anim;
        static readonly Dictionary<AnimationClip, float> _cache = new Dictionary<AnimationClip, float>();

        /// <summary>Speed (m/s) the planted foot moves relative to the body with the clip at time scale 1 on the reference
        /// survivor; NaN when it cannot be measured (no survivor / not humanoid / no clear stance).</summary>
        public static float Natural(AnimationClip clip)
        {
            if (clip == null) return float.NaN;
            if (_cache.TryGetValue(clip, out var v)) return v;
            v = float.NaN;
            try { v = Measure(clip); }
            catch (System.Exception e) { Debug.LogWarning("[Feel] stride probe " + clip.name + ": " + e.Message); }
            _cache[clip] = v;
            return v;
        }

        /// <summary>Destroy the probe survivor and forget the measurements (call after a build).</summary>
        public static void Done()
        {
            if (_model != null) Object.DestroyImmediate(_model);
            _model = null; _anim = null; _cache.Clear();
        }

        static bool EnsureModel()
        {
            if (_anim != null) return true;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ReferencePrefab);
            if (prefab == null) return false;
            _model = Object.Instantiate(prefab);
            _model.hideFlags = HideFlags.HideAndDontSave;
            _model.transform.SetPositionAndRotation(new Vector3(0f, -500f, 0f), Quaternion.identity);
            _anim = _model.GetComponentInChildren<Animator>();
            if (_anim == null || !_anim.isHuman) { Done(); return false; }
            _anim.runtimeAnimatorController = null;
            _anim.applyRootMotion = false;
            _anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            return true;
        }

        static float Measure(AnimationClip clip)
        {
            if (!EnsureModel()) return float.NaN;
            Transform lf = _anim.GetBoneTransform(HumanBodyBones.LeftFoot), rf = _anim.GetBoneTransform(HumanBodyBones.RightFoot);
            Transform lt = _anim.GetBoneTransform(HumanBodyBones.LeftToes), rt = _anim.GetBoneTransform(HumanBodyBones.RightToes);
            if (lf == null || rf == null) return float.NaN;
            var root = _anim.transform;
            var graph = PlayableGraph.Create("HH_StrideProbe");
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var output = AnimationPlayableOutput.Create(graph, "pose", _anim);
                var cp = AnimationClipPlayable.Create(graph, clip);
                cp.SetApplyFootIK(true);
                output.SetSourcePlayable(cp);
                graph.Play();
                int n = Mathf.Max(8, Mathf.RoundToInt(clip.length * Hz));
                var sole = new float[2, n + 1];
                var pts = new Vector3[2, n + 1];
                for (int i = 0; i <= n; i++)
                {
                    cp.SetTime(i / Hz);
                    graph.Evaluate(0f);
                    for (int s = 0; s < 2; s++)
                    {
                        Transform f = s == 0 ? lf : rf, t = s == 0 ? lt : rt;
                        Vector3 a = root.InverseTransformPoint(f.position);
                        float hs = a.y - AnkleToSole;
                        Vector3 c = a;
                        if (t != null)
                        {
                            Vector3 b = root.InverseTransformPoint(t.position);
                            // the lower of heel (ankle) and ball (toe) is what touches: follow that point
                            if (b.y - ToeToSole < hs) { hs = b.y - ToeToSole; c = b; }
                        }
                        sole[s, i] = hs; pts[s, i] = c;
                    }
                }
                var speeds = new List<float>();
                for (int s = 0; s < 2; s++)
                {
                    float lo = float.MaxValue;
                    for (int i = 0; i <= n; i++) lo = Mathf.Min(lo, sole[s, i]);
                    for (int i = 1; i <= n; i++)
                    {
                        if (sole[s, i] > lo + StanceBand || sole[s, i - 1] > lo + StanceBand) continue;
                        Vector3 d = pts[s, i] - pts[s, i - 1]; d.y = 0f;
                        speeds.Add(d.magnitude * Hz);
                    }
                }
                if (speeds.Count < 4) return float.NaN;
                speeds.Sort();
                return speeds[speeds.Count / 2];
            }
            finally { graph.Destroy(); }
        }
    }
}
