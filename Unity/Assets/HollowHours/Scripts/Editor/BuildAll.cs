using System;
using System.Linq;
using System.Reflection;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace HollowHours.EditorTools
{
    /// <summary>
    /// Lead's one-shot pipeline: runs every owner's builder in the contract order (docs/ARCHITECTURE.md).
    /// Builders are looked up by name so this compiles even when one owner's code isn't there yet.
    /// Batchmode: -executeMethod HollowHours.EditorTools.BuildAll.Run   (env HH_BAKE_QUALITY=draft|full, HH_SKIP=visuals,train)
    /// </summary>
    public static class BuildAll
    {
        static readonly (string owner, string type)[] Steps =
        {
            ("visuals",   "HollowHours.EditorTools.CityTestBuilder"),
            ("train",     "HollowHours.EditorTools.LastTrainBuilder"),
            ("character", "HollowHours.EditorTools.CharacterBuilder"),
            ("player",    "HollowHours.EditorTools.PlayerBuilder"),
            ("net",       "HollowHours.EditorTools.NetBuilder"),
        };

        [MenuItem("Hollow Hours/Build All (contract order)", priority = 0)]
        public static void Run()
        {
            var skip = (Environment.GetEnvironmentVariable("HH_SKIP") ?? "").Split(',').Select(s => s.Trim()).ToArray();
            int failed = 0;
            foreach (var (owner, typeName) in Steps)
            {
                if (skip.Contains(owner)) { Debug.Log($"[BuildAll] skip {owner}"); continue; }
                var t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(typeName)).FirstOrDefault(x => x != null);
                var m = t?.GetMethod("BuildAll", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (m == null) { Debug.LogWarning($"[BuildAll] {owner}: {typeName}.BuildAll() not found, skipped"); continue; }
                var t0 = DateTime.Now;
                Debug.Log($"[BuildAll] >>> {owner}");
                try { m.Invoke(null, null); }
                catch (TargetInvocationException e) { failed++; Debug.LogError($"[BuildAll] {owner} FAILED: {e.InnerException}"); }
                AssetDatabase.SaveAssets();
                Debug.Log($"[BuildAll] <<< {owner} ({(DateTime.Now - t0).TotalSeconds:F0} s)");
            }
            Debug.Log(failed == 0 ? "[BuildAll] DONE" : $"[BuildAll] DONE with {failed} failure(s)");
            if (Application.isBatchMode && failed > 0) EditorApplication.Exit(1);
        }
    
        public const string Version = "0.1.0";
        public const int VersionCode = 2;   // 1 = City Test

        /// <summary>
        /// Release-style Android build of every enabled build-settings scene (Title first).
        /// Batchmode: -buildTarget Android -executeMethod HollowHours.EditorTools.BuildAll.Android
        /// </summary>
        [MenuItem("Hollow Hours/Build Android APK (game)", priority = 1)]
        public static void Android()
        {
            var nbt = UnityEditor.Build.NamedBuildTarget.Android;
            PlayerSettings.companyName = "HollowHours";
            PlayerSettings.productName = "Hollow Hours";
            PlayerSettings.SetApplicationIdentifier(nbt, "com.hollowhours.game");
            PlayerSettings.bundleVersion = Version;
            PlayerSettings.Android.bundleVersionCode = VersionCode;
            PlayerSettings.SetScriptingBackend(nbt, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetIl2CppCodeGeneration(nbt, UnityEditor.Build.Il2CppCodeGeneration.OptimizeSpeed);
            PlayerSettings.SetManagedStrippingLevel(nbt, ManagedStrippingLevel.Low);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true; PlayerSettings.allowedAutorotateToLandscapeRight = true;
            PlayerSettings.allowedAutorotateToPortrait = false; PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
            PlayerSettings.Android.optimizedFramePacing = true;
            PlayerSettings.Android.forceInternetPermission = true;   // LAN / Relay sessions

            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (scenes.Length == 0 || !scenes[0].EndsWith("Title.unity"))
                Debug.LogWarning("[BuildAll] first scene is not Title: " + string.Join(", ", scenes));
            string outPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Builds", $"HollowHours_v{Version}.apk"));
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes, locationPathName = outPath, target = BuildTarget.Android, options = BuildOptions.None
            });
            Debug.Log($"[BuildAll] android {report.summary.result} size={report.summary.totalSize / 1048576f:F1}MB scenes={scenes.Length} -> {outPath}");
            if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded && Application.isBatchMode) EditorApplication.Exit(1);
        }

        /// <summary>Full pipeline + APK in one batch run (env HH_BAKE_QUALITY should be 'full').</summary>
        public static void RunAndAndroid()
        {
            Run();
            Android();
        }
    }
}
