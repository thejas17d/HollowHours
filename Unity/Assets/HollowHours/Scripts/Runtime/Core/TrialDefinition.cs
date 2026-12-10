using UnityEngine;

namespace HollowHours.Core
{
    public enum House { Iron = 0, Glass = 1, Thread = 2, Masks = 3 }

    /// <summary>
    /// One trial ("Lantern"). Each trial owner creates its asset at Assets/HollowHours/Data/Trials/&lt;Id&gt;.asset
    /// from their builder. The game-loop owner discovers ALL TrialDefinition assets (no central list to edit),
    /// shows them in the lobby / night Lantern selection, and loads ScenePath via NGO scene management.
    /// </summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Trial Definition")]
    public class TrialDefinition : ScriptableObject
    {
        [Tooltip("Stable id, e.g. thread_02_last_train. Also the Seal id.")]
        public string Id;
        public House House;
        [Range(1, 10)] public int Rank = 2;       // Grace days on clear
        public string TitleJP;                    // e.g. 終電
        public string TitleEN;                    // e.g. Last Train
        [TextArea] public string BlurbEN;         // one or two lines for the Lantern card
        [TextArea] public string BlurbJP;
        [Tooltip("Assets/... path of the gameplay scene (must be in build settings).")]
        public string ScenePath;
        public int MinPlayers = 1, MaxPlayers = 6;
        public bool StoryPath = true;             // ★ main story trial
        [Tooltip("Lower = earlier in the campaign; the loop uses it for unlock order.")]
        public int StoryOrder = 100;
        [Tooltip("Optional key art for the Lantern card (16:9).")]
        public Texture2D CardArt;
        [Tooltip("Revives allowed per player (design default 1; the Census uses 0).")]
        public int RevivesPerPlayer = 1;
    }
}
