// Hollow Hours — motion lab, part 1: clip survey (owner: feel). Edit mode, no Play Mode needed.
// Samples animation clips on a real survivor (PlayableGraph, Humanoid retarget, foot IK like the game) at 30 fps and writes
//   <tmp>/feel/clips/<clip>.csv   per frame: hips + feet + toes (root space), so tools/motionlab can measure
//                                 natural foot speed (stance foot), take-off / touch-down frames, body height range
//   <tmp>/feel/clips/<clip>/f###.png   side-view frames (every 2nd frame) for contact sheets
// Then: python -I tools/motionlab/clipsheets.py   -> art/renders/feel/clips/*.png + clip_report.txt
// Batch: Unity -batchmode -quit -projectPath Unity -executeMethod HollowHours.EditorTools.MotionLabClips.Survey
// Env HH_FEEL_CLIPS="Jump_Start,Jump_Loop" limits the set; HH_FEEL_ALLUAL=1 also surveys every UAL take by importing a
// temporary copy of the UAL FBX files into Art/FeelLab (deleted again at the end).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HollowHours.Character;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace HollowHours.EditorTools
{
    public static class MotionLabClips
    {
        public static string TmpRoot => Environment.GetEnvironmentVariable("HH_FEEL_TMP") ?? "C:/Users/Kanishk/.claude/jobs/4b534e8c/tmp/feel";
        public static string RenderRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "art", "renders", "feel"));
        const string SurvivorPrefab = "Assets/HollowHours/Prefabs/Characters/Survivor_00.prefab";
        const string UalDir = "Assets/HollowHours/Art/Animations/UAL";
        const string LabDir = "Assets/HollowHours/Art/FeelLab";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        [MenuItem("Hollow Hours/Feel/Clip Survey")]
        public static void Survey()
        {
            var t0 = DateTime.Now;
            var only = (Environment.GetEnvironmentVariable("HH_FEEL_CLIPS") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToHashSet();
            bool allUal = Environment.GetEnvironmentVariable("HH_FEEL_ALLUAL") == "1";
            var clips = new Dictionary<string, AnimationClip>();
            // 1) everything the survivor controller uses
            var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(SurvivorControllerBuilder.ControllerPath);
            if (ctrl != null) foreach (var c in ctrl.animationClips) if (c != null && !c.name.StartsWith("Survivor_")) clips[c.name] = c;
            // 2) every imported clip of the mocap + UAL folders
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { "Assets/HollowHours/Art/Animations" }))
                foreach (var c in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)).OfType<AnimationClip>())
                    if (!c.name.StartsWith("__preview__") && !c.name.StartsWith("H_")) clips[c.name] = c;
            // 3) optional: all UAL takes through a temporary lab import
            var labPaths = new List<string>();
            if (allUal) foreach (var kv in ImportLabCopies(labPaths)) if (!clips.ContainsKey(kv.Key)) clips[kv.Key] = kv.Value;

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(SurvivorPrefab);
            if (prefab == null) { Debug.LogError("[MotionLab] no survivor prefab " + SurvivorPrefab); return; }
            string dir = Path.Combine(TmpRoot, "clips");
            Directory.CreateDirectory(dir);
            var index = new StringBuilder("clip,length,loop,frames,source\n");
            var pru = new PreviewRenderUtility();
            try
            {
                var go = pru.InstantiatePrefabInScene(prefab);
                go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var anim = go.GetComponent<Animator>();
                anim.applyRootMotion = false; anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                var floor = GameObject.CreatePrimitive(PrimitiveType.Quad);
                floor.transform.SetPositionAndRotation(new Vector3(0, 0, 0), Quaternion.Euler(90, 0, 0));
                floor.transform.localScale = new Vector3(8, 8, 1);
                floor.GetComponent<Renderer>().sharedMaterial = GridMaterial();
                pru.AddSingleGO(floor);
                var cam = pru.camera;
                cam.fieldOfView = 24f; cam.nearClipPlane = 0.1f; cam.farClipPlane = 40f;
                cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.12f, 0.13f, 0.16f, 1f);
                cam.allowHDR = false;
                pru.lights[0].intensity = 1.0f; pru.lights[0].transform.rotation = Quaternion.Euler(35f, 120f, 0f);
                pru.lights[1].intensity = 0.6f; pru.lights[1].transform.rotation = Quaternion.Euler(10f, -40f, 0f);
                pru.ambientColor = new Color(0.25f, 0.26f, 0.3f);
                bool async = ShaderUtil.allowAsyncCompilation; ShaderUtil.allowAsyncCompilation = false;

                var bones = new[] { HumanBodyBones.Hips, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes, HumanBodyBones.Head };
                var bt = bones.Select(b => anim.GetBoneTransform(b)).ToArray();
                foreach (var kv in clips.OrderBy(k => k.Key))
                {
                    if (only.Count > 0 && !only.Contains(kv.Key)) continue;
                    var clip = kv.Value;
                    int frames = Mathf.Max(2, Mathf.RoundToInt(clip.length * 30f) + 1);
                    var csv = new StringBuilder("f,t,hipsX,hipsY,hipsZ,lfX,lfY,lfZ,rfX,rfY,rfZ,ltX,ltY,ltZ,rtX,rtY,rtZ,headY\n");
                    string fdir = Path.Combine(dir, kv.Key);
                    if (Directory.Exists(fdir)) Directory.Delete(fdir, true);
                    Directory.CreateDirectory(fdir);
                    var g = PlayableGraph.Create("feel-survey");
                    g.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var output = AnimationPlayableOutput.Create(g, "out", anim);
                    var cp = AnimationClipPlayable.Create(g, clip);
                    cp.SetApplyFootIK(true);
                    output.SetSourcePlayable(cp);
                    for (int f = 0; f < frames; f++)
                    {
                        float t = Mathf.Min(clip.length, f / 30f);
                        cp.SetTime(t); g.Evaluate(0f);
                        go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); // no root motion
                        csv.Append(f).Append(',').Append(t.ToString("F4", Inv));
                        for (int i = 0; i < 5; i++)
                        {
                            var p = bt[i] != null ? bt[i].position : Vector3.zero;
                            csv.Append(',').Append(p.x.ToString("F4", Inv)).Append(',').Append(p.y.ToString("F4", Inv)).Append(',').Append(p.z.ToString("F4", Inv));
                        }
                        csv.Append(',').Append((bt[5] != null ? bt[5].position.y : 0f).ToString("F4", Inv)).Append('\n');
                        if (f % 2 == 0)
                        {
                            // side view (character faces +Z -> camera on +X looking -X), framed on a fixed 2.6 m tall window
                            cam.transform.position = new Vector3(7.2f, 1.0f, 0f);
                            cam.transform.rotation = Quaternion.LookRotation(new Vector3(-7.2f, -0.1f, 0f));
                            SavePng(pru, Path.Combine(fdir, $"s{f:000}.png"), 200, 300);
                            // three-quarter front view
                            cam.transform.position = new Vector3(4.2f, 1.3f, 5.6f);
                            cam.transform.rotation = Quaternion.LookRotation(new Vector3(0, 0.95f, 0) - cam.transform.position);
                            SavePng(pru, Path.Combine(fdir, $"q{f:000}.png"), 200, 300);
                        }
                    }
                    g.Destroy();
                    File.WriteAllText(Path.Combine(dir, kv.Key + ".csv"), csv.ToString());
                    index.Append($"{kv.Key},{clip.length.ToString("F3", Inv)},{clip.isLooping},{frames},{AssetDatabase.GetAssetPath(clip)}\n");
                    Debug.Log($"[MotionLab] surveyed {kv.Key} ({clip.length:F2} s, {frames} frames)");
                }
                ShaderUtil.allowAsyncCompilation = async;
            }
            finally
            {
                pru.Cleanup();
                foreach (var p in labPaths) AssetDatabase.DeleteAsset(p);
                if (labPaths.Count > 0) AssetDatabase.DeleteAsset(LabDir);
            }
            File.WriteAllText(Path.Combine(dir, "_index.csv"), index.ToString());
            Debug.Log($"[MotionLab] clip survey done: {clips.Count} clips in {(DateTime.Now - t0).TotalSeconds:F0} s -> {dir}");
        }

        static Material _grid;
        static Material GridMaterial()
        {
            if (_grid != null) return _grid;
            const int N = 128;
            var t = new Texture2D(N, N, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat };
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    bool line = x < 2 || y < 2; bool mid = Mathf.Abs(x - N / 2) < 1 || Mathf.Abs(y - N / 2) < 1;
                    float v = line ? 0.75f : mid ? 0.5f : 0.32f;
                    t.SetPixel(x, y, new Color(v, v, v, 1));
                }
            t.Apply();
            var sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
            _grid = new Material(sh);
            _grid.SetTexture("_BaseMap", t); _grid.mainTexture = t;
            _grid.SetTextureScale("_BaseMap", new Vector2(8, 8)); _grid.mainTextureScale = new Vector2(8, 8); // 1 m squares (0.5 m mid lines)
            return _grid;
        }

        static void SavePng(PreviewRenderUtility pru, string path, int w, int h)
        {
            pru.BeginStaticPreview(new Rect(0, 0, w, h));
            pru.Render(true);
            var tex = pru.EndStaticPreview();
            File.WriteAllBytes(path, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
        }

        /// <summary>Temporary copies of the UAL FBX with every take imported (same Humanoid mapping as the character's import).</summary>
        static Dictionary<string, AnimationClip> ImportLabCopies(List<string> created)
        {
            var result = new Dictionary<string, AnimationClip>();
            if (!AssetDatabase.IsValidFolder(LabDir)) AssetDatabase.CreateFolder("Assets/HollowHours/Art", "FeelLab");
            foreach (var file in new[] { "UAL1_Standard", "UAL2_Standard" })
            {
                string src = $"{UalDir}/{file}.fbx", dst = $"{LabDir}/{file}_lab.fbx";
                var srcImp = AssetImporter.GetAtPath(src) as ModelImporter;
                if (srcImp == null) { Debug.LogWarning("[MotionLab] missing " + src); continue; }
                if (!File.Exists(dst)) File.Copy(Path.GetFullPath(src), Path.GetFullPath(dst));
                AssetDatabase.ImportAsset(dst, ImportAssetOptions.ForceSynchronousImport);
                created.Add(dst);
                var imp = (ModelImporter)AssetImporter.GetAtPath(dst);
                imp.globalScale = srcImp.globalScale; imp.useFileScale = srcImp.useFileScale;
                imp.importBlendShapes = false; imp.importVisibility = false; imp.importCameras = false; imp.importLights = false;
                imp.materialImportMode = ModelImporterMaterialImportMode.None;
                imp.animationType = ModelImporterAnimationType.Human;
                imp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                imp.humanDescription = srcImp.humanDescription;
                imp.resampleCurves = true;
                var takes = imp.defaultClipAnimations;
                var list = new List<ModelImporterClipAnimation>();
                foreach (var tk in takes)
                {
                    var c = tk;
                    c.name = "LAB_" + tk.takeName.Split('|').Last();
                    bool loop = c.name.EndsWith("_Loop");
                    c.loopTime = loop; c.loopPose = loop;
                    c.lockRootRotation = true; c.keepOriginalOrientation = true; c.rotationOffset = 0f;
                    c.lockRootHeightY = true; c.keepOriginalPositionY = true; c.heightFromFeet = false; c.heightOffset = 0f;
                    c.lockRootPositionXZ = false; c.keepOriginalPositionXZ = false;
                    list.Add(c);
                }
                imp.clipAnimations = list.ToArray();
                imp.SaveAndReimport();
                foreach (var c in AssetDatabase.LoadAllAssetsAtPath(dst).OfType<AnimationClip>())
                    if (c.name.StartsWith("LAB_")) result[c.name] = c;
            }
            Debug.Log($"[MotionLab] lab import: {result.Count} UAL takes");
            return result;
        }
    }
}
