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
            ("carpark-art",   "HollowHours.EditorTools.CarParkBuilder"),       // rewrites CarPark.unity ...
            ("character", "HollowHours.EditorTools.CharacterBuilder"),
            ("player",    "HollowHours.EditorTools.PlayerBuilder"),
            ("audio",     "HollowHours.EditorTools.AudioBuilder"),          // mixer, banks, scene profiles
            ("net",       "HollowHours.EditorTools.NetBuilder"),
            ("carpark-logic", "HollowHours.EditorTools.CarParkLogicBuilder"),  // last: injects the trial into the art scene, refreshes the registry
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
    
        public const string Version = "0.3.0";
        public const int VersionCode = 4;   // 1 = City Test, 4 = v0.3.0 quality overhaul

        /// <summary>
        /// Release-style Android build of every enabled build-settings scene (Title first).
        /// Batchmode: -buildTarget Android -executeMethod HollowHours.EditorTools.BuildAll.Android
        /// </summary>
        [MenuItem("Hollow Hours/Build Android APK (game)", priority = 1)]
        public static void Android() => BuildAndroid(profile: false);

        /// <summary>
        /// Development APK for on-device profiling (docs/PERF.md checklist): Unity Profiler over USB (adb forward),
        /// FrameTimingManager GPU times. Same app id as the release APK (installs over it); never ship this one.
        /// Batchmode: -buildTarget Android -executeMethod HollowHours.EditorTools.BuildAll.AndroidProfile
        /// </summary>
        [MenuItem("Hollow Hours/Build Android APK (profiling, development)", priority = 2)]
        public static void AndroidProfile() => BuildAndroid(profile: true);

        static void BuildAndroid(bool profile)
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
            // GPU frame times via FrameTimingManager: on for the profiling build only (small CPU cost)
            PlayerSettings.enableFrameTimingStats = profile;

            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (scenes.Length == 0 || !scenes[0].EndsWith("Title.unity"))
                Debug.LogWarning("[BuildAll] first scene is not Title: " + string.Join(", ", scenes));
            string file = profile ? $"HollowHours_v{Version}_profile.apk" : $"HollowHours_v{Version}.apk";
            string outPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Builds", file));
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes, locationPathName = outPath, target = BuildTarget.Android,
                options = profile ? BuildOptions.Development | BuildOptions.ConnectWithProfiler : BuildOptions.None
            });
            if (profile) PlayerSettings.enableFrameTimingStats = false; // leave ProjectSettings as the release build expects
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
