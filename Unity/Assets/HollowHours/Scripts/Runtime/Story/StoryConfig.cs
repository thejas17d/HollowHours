using UnityEngine;

namespace HollowHours.Story
{
    /// <summary>Story timings and the few assets the opening needs (Data/Story/StoryConfig.asset, built by NetBuilder).
    /// docs/STORY.md explains every beat.</summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Story Config", fileName = "StoryConfig")]
    public class StoryConfig : ScriptableObject
    {
        public const string AssetPath = "Assets/HollowHours/Data/Story/StoryConfig.asset";

        [Header("Opening (seconds)")]
        [Tooltip("Black: the station on the night of the blackout, the cut, the chapter card.")] public float coldOpen = 15.5f;
        [Tooltip("The survivor wakes on the wet ground; the story camera hands over to the player at wakeHandOver.")] public float wake = 11f;
        public float wakeHandOver = 8.2f;
        [Tooltip("Free to walk: find the phone. Ends phoneLinger s after someone reads it, when a player gets watcherTrigger m down the alley, or at exploreMax.")]
        public float exploreMax = 75f;
        public float phoneLinger = 7f;
        public float watcherTrigger = 13f;
        [Tooltip("Someone stands at the end of the alley with a torch, then is gone.")] public float watcher = 14f;
        [Tooltip("The night broadcast (first time). Ends when its last line has played.")] public float broadcastLead = 3.5f;

        [Header("Opening (metres from SP_0, down the alley)")]
        public float phoneDistance = 6.5f;
        public float phoneSide = 0.9f;
        public float watcherMaxDistance = 20f;

        [Header("Assets")]
        [Tooltip("The figure at the end of the alley (the car park hunter's model; optional: a torch alone without it).")]
        public GameObject watcherPrefab;
    }
}
