// Hollow Hours — footstep surface detection (owner: audio). Works on anyone's colliders without editing them.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace HollowHours.Audio
{
    /// <summary>
    /// Surface ids: asphalt (wet street), puddle, concrete, metal, train, wood, tatami.
    /// Order: collider physics-material name → collider/parent object names (3 levels) → tag → the renderer's material
    /// names on the collider object → the scene profile's defaultSurface. Then position rules: wet asphalt turns into
    /// puddle where a coherent noise field says so (profile.puddleAmount); concrete under open sky is wet (profile.wetWhenExposed).
    /// </summary>
    public static class SurfaceResolver
    {
        static readonly Dictionary<Collider, string> Cache = new Dictionary<Collider, string>();
        static readonly List<Material> MatTmp = new List<Material>();

        public static void ClearCache() => Cache.Clear();

        public static string Resolve(Collider c, Vector3 pos)
        {
            var d = AudioDirector.Instance;
            var p = d != null ? d.Profile : null;
            string s = null;
            if (c != null)
            {
                var id = c;
                if (!Cache.TryGetValue(id, out s)) { s = Classify(c, d != null ? d.Library : null); Cache[id] = s; }
            }
            if (s == null) s = p != null && !string.IsNullOrEmpty(p.defaultSurface) ? p.defaultSurface : "concrete";
            if (p == null) return s;
            if (s == "asphalt" && p.puddleAmount > 0f && IsPuddle(pos, p.puddleAmount)) return "puddle";
            if (s == "concrete" && p.wetWhenExposed && !Physics.Raycast(pos + Vector3.up * 0.3f, Vector3.up, 40f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return IsPuddle(pos, 0.25f) ? "puddle" : "asphalt";
            return s;
        }

        /// <summary>Spatially coherent puddle field: the same spot always splashes, puddles are 1–3 m blobs.</summary>
        public static bool IsPuddle(Vector3 p, float amount)
        {
            float n = Mathf.PerlinNoise(p.x * 0.38f + 311.7f, p.z * 0.38f + 127.1f) * 0.7f
                    + Mathf.PerlinNoise(p.x * 1.1f + 51.3f, p.z * 1.1f + 919.4f) * 0.3f;
            return n > Mathf.Lerp(0.72f, 0.45f, Mathf.Clamp01(amount));
        }

        static string Classify(Collider c, AudioLibrary lib)
        {
            if (lib == null || lib.surfaces == null || lib.surfaces.Count == 0) return null;
            var names = new List<string>(8);
            if (c.sharedMaterial != null) names.Add(c.sharedMaterial.name);
            for (Transform t = c.transform; t != null && names.Count < 5; t = t.parent) names.Add(t.name);
            string tag = c.tag;
            if (!string.IsNullOrEmpty(tag) && tag != "Untagged") names.Add(tag);
            var r = c.GetComponent<Renderer>();
            if (r != null)
            {
                // only single-material renderers: merged multi-material cells (the alley) would match the wrong
                // submesh; those fall through to the scene default (wet asphalt) which is what they are underfoot
                r.GetSharedMaterials(MatTmp);
                if (MatTmp.Count == 1 && MatTmp[0] != null) names.Add(MatTmp[0].name);
            }
            foreach (var rule in lib.surfaces)
                foreach (var n in names)
                    foreach (var k in rule.keywords)
                        if (!string.IsNullOrEmpty(k) && n.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return rule.surface;
            return null;
        }
    }
}
