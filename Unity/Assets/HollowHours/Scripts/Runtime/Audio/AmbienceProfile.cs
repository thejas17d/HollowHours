// Hollow Hours — per-scene ambience description (owner: audio). Assets in Data/Audio/Profiles, made by AudioBuilder.
using System;
using UnityEngine;

namespace HollowHours.Audio
{
    /// <summary>When a layer is heard, from the listener's sky exposure (raycasts up and sideways).</summary>
    public enum Exposure
    {
        Always = 0,
        /// <summary>Weighted by how much open sky is around the listener.</summary>
        Open = 1,
        /// <summary>Weighted by how covered the listener is (1 − open).</summary>
        Covered = 2,
        /// <summary>Only right under a low roof (awning/eave ≤ 4.5 m overhead) while the sky is still near.</summary>
        UnderAwning = 3,
    }

    /// <summary>A looping 2D bed (stereo), faded by exposure.</summary>
    [Serializable]
    public class BedLayer
    {
        public string bank;
        [Range(0f, 2f)] public float volume = 1f;
        public Exposure when = Exposure.Always;
        public float pitch = 1f;
    }

    /// <summary>Random one-shots placed around the listener.</summary>
    [Serializable]
    public class ScatterLayer
    {
        public string bank;
        /// <summary>Seconds between plays (random in range).</summary>
        public Vector2 interval = new Vector2(5f, 12f);
        /// <summary>Horizontal distance from the listener (m).</summary>
        public Vector2 distance = new Vector2(2f, 8f);
        /// <summary>Height above the listener's ground (m).</summary>
        public Vector2 height = new Vector2(0f, 2f);
        [Range(0f, 2f)] public float volume = 1f;
        /// <summary>0 = plain 2D with a random stereo pan (far/background events), 1 = full 3D at the random point.</summary>
        [Range(0f, 1f)] public float spatial = 1f;
        public Exposure when = Exposure.Always;
        public float maxDistance = 40f;
    }

    public enum EmitterMatch
    {
        /// <summary>Lights whose colour is within colorTolerance of 'color' (e.g. the alley's vending machine lights).</summary>
        LightColor = 0,
        /// <summary>Lights with saturation ≥ minSaturation (neon / signs).</summary>
        SaturatedLight = 1,
        /// <summary>Objects (with a Renderer or Light) whose name contains 'nameContains' (case-insensitive).</summary>
        NamedObject = 2,
        /// <summary>Lights with saturation ≤ maxSaturation (white tubes / lamps).</summary>
        WhiteLight = 3,
    }

    /// <summary>Looping 3D sources attached to scene objects found at load (no scene edits needed): only the nearest
    /// few play, pooled sources jump between candidates as the listener moves.</summary>
    [Serializable]
    public class EmitterRule
    {
        public string name;
        public string bank;
        public EmitterMatch match;
        public Color color = Color.white;
        public float colorTolerance = 0.05f;
        [Range(0f, 1f)] public float minSaturation = 0.5f;
        [Range(0f, 1f)] public float maxSaturation = 0.25f;
        public string nameContains;
        [Range(0f, 2f)] public float volume = 1f;
        public float minDistance = 1f, maxDistance = 10f;
        public int maxVoices = 2;
        /// <summary>Only every n-th candidate gets a sound (1 = all) so a row of lamps isn't a wall of hum.</summary>
        public int everyNth = 1;
        /// <summary>Occasional one-shot at an emitter (e.g. vending compressor clunk), empty = none.</summary>
        public string oneShotBank;
        public Vector2 oneShotInterval = new Vector2(40f, 90f);
    }

    /// <summary>A looping 3D source that hugs the nearest wall base beside the listener (gutter streams).</summary>
    [Serializable]
    public class WallLayer
    {
        public string bank;
        [Range(0f, 2f)] public float volume = 1f;
        public float maxWallDistance = 6f;
        public float minDistance = 1f, maxDistance = 9f;
    }

    [CreateAssetMenu(menuName = "Hollow Hours/Ambience Profile", fileName = "Amb_")]
    public class AmbienceProfile : ScriptableObject
    {
        /// <summary>Scene-name prefixes this profile is for (case-insensitive), e.g. "CityTest", "LastTrain".</summary>
        public string[] sceneKeys = new string[0];
        /// <summary>Higher wins when several loaded scenes match (the active scene is always tried first).</summary>
        public int priority;

        [Header("Footsteps")]
        public string defaultSurface = "concrete";
        /// <summary>0..1: share of 'asphalt' ground that counts as puddles (spatially coherent noise field).</summary>
        [Range(0f, 1f)] public float puddleAmount;
        /// <summary>Concrete under open sky sounds wet (car park edges / roof).</summary>
        public bool wetWhenExposed;

        [Header("Layers")]
        public BedLayer[] beds = new BedLayer[0];
        public ScatterLayer[] scatters = new ScatterLayer[0];
        public EmitterRule[] emitters = new EmitterRule[0];
        public WallLayer[] walls = new WallLayer[0];

        [Header("Music")]
        public string music;
        [Range(0f, 1f)] public float musicVolume = 0.5f;
        /// <summary>Level of the adaptive tension score in this scene (0 = no score, e.g. the hub and the title).</summary>
        [Range(0f, 1f)] public float scoreVolume;

        [Header("Space (mixer SFX reverb send)")]
        /// <summary>Send level from SFX to the reverb bus, dB (−80 = off).</summary>
        public float reverbSendDb = -12f;
        public float reverbDecay = 1f;
        /// <summary>SFX Reverb 'Room' in mB (−10000..0).</summary>
        public float reverbRoom = -1200f;

        public bool Matches(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName) || sceneKeys == null) return false;
            foreach (var k in sceneKeys)
                if (!string.IsNullOrEmpty(k) && sceneName.StartsWith(k, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
