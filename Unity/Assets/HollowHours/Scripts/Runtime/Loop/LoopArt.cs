using UnityEngine;

namespace HollowHours.Loop
{
    /// <summary>Materials for the loop's world visuals (Data/Loop/LoopArt.asset, built by NetBuilder; referenced from
    /// SystemsRoot so they are in the build). Missing fields fall back to runtime materials.</summary>
    public class LoopArt : ScriptableObject
    {
        public const string AssetPath = "Assets/HollowHours/Data/Loop/LoopArt.asset";
        public static LoopArt Instance { get; private set; }

        [Tooltip("Paper lantern body: URP Lit with emission; colour set per Lantern (MaterialPropertyBlock _BaseColor/_EmissionColor).")]
        public Material paper;
        [Tooltip("Black lacquer caps and frames.")]
        public Material lacquer;
        [Tooltip("HollowHours/LoopGlow: beams, halos (additive).")]
        public Material glow;

        void OnEnable() { if (Instance == null || !Instance) Instance = this; }
        public static void Use(LoopArt a) { if (a != null) Instance = a; }

        static Material _fbPaper, _fbLacquer, _fbGlow;

        public static Material Paper
        {
            get
            {
                if (Instance != null && Instance.paper != null) return Instance.paper;
                if (_fbPaper == null) { _fbPaper = Lit(new Color(0.9f, 0.5f, 0.3f)); _fbPaper.EnableKeyword("_EMISSION"); }
                return _fbPaper;
            }
        }

        public static Material Lacquer
        {
            get
            {
                if (Instance != null && Instance.lacquer != null) return Instance.lacquer;
                return _fbLacquer != null ? _fbLacquer : (_fbLacquer = Lit(new Color(0.05f, 0.04f, 0.04f)));
            }
        }

        /// <summary>May be null when the glow shader is missing from the build: callers skip the beam.</summary>
        public static Material Glow
        {
            get
            {
                if (Instance != null && Instance.glow != null) return Instance.glow;
                if (_fbGlow == null) { var s = Shader.Find("HollowHours/LoopGlow"); if (s != null) _fbGlow = new Material(s); }
                return _fbGlow;
            }
        }

        static Material Lit(Color c)
        {
            var s = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var m = new Material(s);
            m.SetColor("_BaseColor", c); m.color = c;
            return m;
        }
    }
}
