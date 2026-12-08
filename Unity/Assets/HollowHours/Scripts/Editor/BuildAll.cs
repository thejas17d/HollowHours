using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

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
    }
}
