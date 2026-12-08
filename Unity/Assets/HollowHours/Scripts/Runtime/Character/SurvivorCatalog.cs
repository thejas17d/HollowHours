using System;
using UnityEngine;

namespace HollowHours.Character
{
    /// <summary>One playable survivor.</summary>
    [Serializable]
    public class SurvivorEntry
    {
        public string Id;          // stable key, e.g. "kaito"
        public string NameJP;      // e.g. "篠原 海斗"
        public string NameEN;      // e.g. "Kaito Shinohara"
        [TextArea] public string Blurb; // one line for the picker (English)
        public GameObject Prefab;  // root has CharacterVisuals
        public Texture2D Portrait; // square portrait render (512x512)
    }

    /// <summary>
    /// The list of playable survivors: Assets/HollowHours/Data/SurvivorCatalog.asset (built by CharacterBuilder).
    /// Referenced by the Systems prefab (net) so it is loaded in builds without Resources; that reference
    /// makes OnEnable set Instance. In the editor Load() also finds the asset directly.
    /// </summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Survivor Catalog", fileName = "SurvivorCatalog")]
    public sealed class SurvivorCatalog : ScriptableObject
    {
        public const string AssetPath = "Assets/HollowHours/Data/SurvivorCatalog.asset";

        public SurvivorEntry[] Survivors = new SurvivorEntry[0];

        public static SurvivorCatalog Instance { get; private set; }

        public int Count => Survivors != null ? Survivors.Length : 0;

        /// <summary>Entry by index; the index is wrapped into range (so any synced int is safe). Null if empty.</summary>
        public SurvivorEntry Get(int index)
        {
            int n = Count;
            if (n == 0) return null;
            index %= n; if (index < 0) index += n;
            return Survivors[index];
        }

        public int IndexOf(string id)
        {
            for (int i = 0; i < Count; i++) if (Survivors[i] != null && Survivors[i].Id == id) return i;
            return -1;
        }

        void OnEnable() { if (Instance == null || Instance == this || !Instance) Instance = this; }
        void OnDisable() { if (Instance == this) Instance = null; }

        /// <summary>The loaded catalog (set when any scene/prefab referencing it loads). Editor: falls back to the asset.</summary>
        public static SurvivorCatalog Load()
        {
            if (Instance != null) return Instance;
#if UNITY_EDITOR
            Instance = UnityEditor.AssetDatabase.LoadAssetAtPath<SurvivorCatalog>(AssetPath);
#endif
            if (Instance == null)
            {
                // Last resort in a player: any catalog already in memory.
                var all = Resources.FindObjectsOfTypeAll<SurvivorCatalog>();
                if (all.Length > 0) Instance = all[0];
            }
            return Instance;
        }
    }
}
