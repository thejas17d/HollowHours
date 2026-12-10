using UnityEngine;

namespace HollowHours.Loop
{
    /// <summary>Tunable numbers for the session loop (Data/Loop/LoopConfig.asset). docs/LOOP.md explains each.</summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Loop Config", fileName = "LoopConfig")]
    public class LoopConfig : ScriptableObject
    {
        public const string AssetPath = "Assets/HollowHours/Data/Loop/LoopConfig.asset";

        [Header("Day / night (seconds)")]
        [Tooltip("Dawn report card before the day starts.")] public float dawnSeconds = 7f;
        [Tooltip("Placeholder day (scavenging comes later). The host can end it early.")] public float daySeconds = 45f;
        [Tooltip("Night falls: the Lanterns light one by one.")] public float duskSeconds = 6f;
        [Tooltip("The chosen Lantern is announced, then everyone loads in.")] public float chosenSeconds = 4.5f;

        [Header("Lantern vote")]
        [Tooltip("After the first vote, the night is decided by plurality when this runs out.")] public float voteSeconds = 60f;
        [Tooltip("When more than half of the living agree, the others get this long to change their minds.")] public float majoritySeconds = 10f;
        public int lanternsMin = 2, lanternsMax = 4;

        [Header("Variants (replays)")]
        [Tooltip("Chance of a second modifier on a replayed Lantern (the first is always applied).")]
        [Range(0f, 1f)] public float secondVariantChance = 0.35f;

        [Header("Grace")]
        [Tooltip("The red light above a player whose Grace reached 0, before death.")] public float redLightSeconds = 9f;
        [Tooltip("Pause after a red-light death before the day goes on.")] public float afterDeathSeconds = 4f;
    }
}
