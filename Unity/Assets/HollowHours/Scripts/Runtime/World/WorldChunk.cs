using UnityEngine;
using UnityEngine.Rendering;

namespace HollowHours.World
{
    /// <summary>One 50 m piece of scenery. Local z = 0 is its "far from the terminus" end, z = length its near end.
    /// emitters = lamps that light the train interior as they pass (local position, w = range; colour * intensity).</summary>
    public class WorldChunk : MonoBehaviour
    {
        public string kind;
        public float length = 50f;
        public bool openAir = true;
        public Vector4[] emitters = new Vector4[0];
        public Color[] emitterColors = new Color[0];
        [System.NonSerialized] public long d0;

        // ---- ambient for the moving world (it is not in the bake): night-city glow, warm sodium from the street below,
        // cool cloud glow from above. Applied as custom-provided SH so the train's baked ambient is untouched.
        public static Color glowUp = new Color(0.34f, 0.31f, 0.42f), glowDown = new Color(0.5f, 0.3f, 0.15f), glowAmbient = new Color(0.14f, 0.13f, 0.15f);
        static MaterialPropertyBlock _mpb;
        static int _shVersion = -1, _version;
        int _applied = -2;

        /// <summary>Change the world ambient at runtime (e.g. tunnel vs open air); chunks pick it up when (re)spawned.</summary>
        public static void SetGlow(Color up, Color down, Color ambient) { glowUp = up; glowDown = down; glowAmbient = ambient; _version++; }

        void OnEnable() { ApplyLighting(); }

        public void ApplyLighting()
        {
            if (_applied == _version) return;
            if (_mpb == null || _shVersion != _version)
            {
                var sh = new SphericalHarmonicsL2();
                sh.AddAmbientLight(glowAmbient);
                sh.AddDirectionalLight(Vector3.up, glowUp, 1f);
                sh.AddDirectionalLight(Vector3.down, glowDown, 1f);
                _mpb = _mpb ?? new MaterialPropertyBlock();
                _mpb.Clear();
                _mpb.CopySHCoefficientArraysFrom(new[] { sh });
                _shVersion = _version;
            }
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.CustomProvided;
                r.SetPropertyBlock(_mpb);
            }
            _applied = _version;
        }
    }
}
