using UnityEngine;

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
    }
}
