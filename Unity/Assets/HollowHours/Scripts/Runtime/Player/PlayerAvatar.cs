// Hollow Hours — which survivor this player looks like. Instantiates the SurvivorCatalog prefab as child "Visual".
// Until the character owner's catalog has entries, a placeholder mannequin (Prefabs/Player/PlaceholderSurvivor) is used.
using System;
using HollowHours.Character;
using UnityEngine;

namespace HollowHours.Player
{
    [DisallowMultipleComponent]
    public class PlayerAvatar : MonoBehaviour
    {
        [Tooltip("Used when the SurvivorCatalog is missing/empty or the entry has no prefab.")]
        public GameObject placeholderPrefab;
        [Tooltip("Optional explicit catalog (else SurvivorCatalog.Load()).")]
        public SurvivorCatalog catalog;
        [Tooltip("If no survivor was chosen by Start, spawn this index (net should call SetSurvivor in OnNetworkSpawn, before Start).")]
        public int defaultSurvivor = 0;
        public bool spawnDefaultOnStart = true;

        public CharacterVisuals Visuals { get; private set; }
        public int SurvivorIndex { get; private set; } = -1;
        /// <summary>Raised after the Visual child changed (camera re-reads EyeAnchor, re-applies first-person hiding).</summary>
        public event Action VisualChanged;

        /// <summary>Eye point for the first-person camera (EyeAnchor of the visual, or a fallback 1.62 m above the feet).</summary>
        public Transform EyeAnchor
        {
            get
            {
                if (Visuals != null)
                {
                    var e = Visuals.EyeAnchor;
                    if (e != null && e != Visuals.transform) return e;
                }
                if (_fallbackEye == null)
                {
                    _fallbackEye = new GameObject("FallbackEye").transform;
                    _fallbackEye.SetParent(transform, false);
                    _fallbackEye.localPosition = new Vector3(0, 1.62f, 0.08f);
                }
                return _fallbackEye;
            }
        }
        Transform _fallbackEye;

        void Awake()
        {
            var existing = transform.Find("Visual");
            if (existing != null) Visuals = existing.GetComponent<CharacterVisuals>();
        }

        void Start()
        {
            if (Visuals == null && spawnDefaultOnStart) SetSurvivor(defaultSurvivor);
        }

        /// <summary>Instantiate SurvivorCatalog entry 'index' (wrapped) as child "Visual" and rebind the animator driver.</summary>
        public void SetSurvivor(int index)
        {
            var cat = catalog != null ? catalog : SurvivorCatalog.Load();
            var entry = cat != null ? cat.Get(index) : null;
            var prefab = entry != null && entry.Prefab != null ? entry.Prefab : placeholderPrefab;
            if (prefab == null) { Debug.LogWarning("[PlayerAvatar] no survivor prefab and no placeholder"); return; }
            if (Visuals != null && SurvivorIndex == index && Visuals.gameObject.name == "Visual" && _currentPrefab == prefab) return;

            bool fpp = Visuals != null && Visuals.IsFirstPerson;
            bool visible = Visuals == null || Visuals.IsVisible;
            var old = transform.Find("Visual");
            if (old != null) { old.name = "Visual_old"; old.gameObject.SetActive(false); Destroy(old.gameObject); }

            var go = Instantiate(prefab, transform, false);
            go.name = "Visual";
            go.transform.localPosition = Vector3.zero; go.transform.localRotation = Quaternion.identity; go.transform.localScale = Vector3.one;
            // purely visual: strip anything physical that slipped into a visual prefab
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Destroy(c);
            foreach (var rb in go.GetComponentsInChildren<Rigidbody>(true)) Destroy(rb);
            Visuals = go.GetComponent<CharacterVisuals>();
            if (Visuals == null) Visuals = go.AddComponent<CharacterVisuals>();
            SurvivorIndex = index;
            _currentPrefab = prefab;
            if (fpp) Visuals.SetFirstPerson(true);
            if (!visible) Visuals.SetVisible(false);

            var driver = GetComponent<PlayerAnimatorDriver>();
            if (driver != null) driver.Rebind();
            VisualChanged?.Invoke();
        }
        GameObject _currentPrefab;
    }
}
