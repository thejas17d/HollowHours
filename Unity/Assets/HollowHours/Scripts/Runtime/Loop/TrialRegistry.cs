using System.Collections.Generic;
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Loop
{
    /// <summary>
    /// Every TrialDefinition in the build (Data/Loop/TrialRegistry.asset). Runtime cannot scan folders, so
    /// NetBuilder.BuildAll (and the menu "Hollow Hours/Loop/Refresh Trial Registry") bakes the list from
    /// Assets/HollowHours/Data/Trials/*.asset. The Systems prefab references the asset so it is always loaded.
    /// Lobby, Lantern selection, Seals codex and story unlocks all read this list; nothing else hard-codes trials.
    /// </summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Trial Registry", fileName = "TrialRegistry")]
    public class TrialRegistry : ScriptableObject
    {
        public const string AssetPath = "Assets/HollowHours/Data/Loop/TrialRegistry.asset";

        [Tooltip("Sorted by StoryOrder, House, Rank, Id. Rebuilt by NetBuilder; do not edit by hand.")]
        public List<TrialDefinition> trials = new List<TrialDefinition>();

        static TrialRegistry _instance;
        static readonly List<TrialDefinition> Empty = new List<TrialDefinition>();

        public static TrialRegistry Instance
        {
            get
            {
#if UNITY_EDITOR
                if (_instance == null) _instance = UnityEditor.AssetDatabase.LoadAssetAtPath<TrialRegistry>(AssetPath);
#endif
                return _instance;
            }
        }

        void OnEnable() { if (_instance == null || !_instance) _instance = this; }

        /// <summary>SystemsRoot hands over its reference at boot.</summary>
        public static void Use(TrialRegistry r) { if (r != null) _instance = r; }
        void OnDisable() { if (_instance == this) _instance = null; }

        public static IReadOnlyList<TrialDefinition> All
        {
            get
            {
                var r = Instance;
                return r != null ? r.trials : Empty;
            }
        }

        public static TrialDefinition Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var d in All) if (d != null && d.Id == id) return d;
            return null;
        }

        public static int IndexOf(string id)
        {
            var a = All;
            for (int i = 0; i < a.Count; i++) if (a[i] != null && a[i].Id == id) return i;
            return -1;
        }

        /// <summary>Scene name (file name without extension) of a definition's ScenePath.</summary>
        public static string SceneName(TrialDefinition d)
        {
            if (d == null || string.IsNullOrEmpty(d.ScenePath)) return "";
            var p = d.ScenePath.Replace('\\', '/');
            int slash = p.LastIndexOf('/');
            if (slash >= 0) p = p.Substring(slash + 1);
            if (p.EndsWith(".unity")) p = p.Substring(0, p.Length - 6);
            return p;
        }

        /// <summary>The scene that actually loads for this trial: its art scene, else "&lt;Name&gt;_Greybox" if only that is in the build.</summary>
        public static string PlayableScene(TrialDefinition d)
        {
            var s = SceneName(d);
            if (string.IsNullOrEmpty(s)) return "";
            if (Application.CanStreamedLevelBeLoaded(s)) return s;
            var g = s + "_Greybox";
            if (Application.CanStreamedLevelBeLoaded(g)) return g;
            return "";
        }

        public static bool IsPlayable(TrialDefinition d) => !string.IsNullOrEmpty(PlayableScene(d));
    }

    /// <summary>House names, glyphs and colours (GAME_DESIGN §2: Iron body, Glass mind, Thread bond, Masks trust).</summary>
    public static class HouseInfo
    {
        public static string JP(House h) => h switch { House.Iron => "鉄", House.Glass => "硝子", House.Thread => "糸", _ => "仮面" };
        public static string EN(House h) => h.ToString();
        /// <summary>Single character for lanterns and seals.</summary>
        public static string Glyph(House h) => h switch { House.Iron => "鉄", House.Glass => "硝", House.Thread => "糸", _ => "面" };
        /// <summary>Short theme line for the codex.</summary>
        public static string ThemeJP(House h) => h switch { House.Iron => "肉体", House.Glass => "知恵", House.Thread => "絆", _ => "信と裏切り" };
        public static string ThemeEN(House h) => h switch { House.Iron => "body", House.Glass => "mind", House.Thread => "bond", _ => "trust and betrayal" };

        public static Color Colour(House h) => h switch
        {
            House.Iron => new Color(0.93f, 0.52f, 0.20f),   // sodium amber
            House.Glass => new Color(0.55f, 0.86f, 0.95f),  // cold cyan
            House.Thread => new Color(0.95f, 0.36f, 0.30f), // vermilion (torii), warmer than the UI danger red
            _ => new Color(0.68f, 0.46f, 0.92f),            // violet
        };

        public static string Roman(int n) => n switch { 1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", 6 => "VI", 7 => "VII", 8 => "VIII", 9 => "IX", 10 => "X", _ => n.ToString() };
        public static string Stars(int n) => new string('★', Mathf.Clamp(n, 1, 10));
    }
}
