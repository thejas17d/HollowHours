using UnityEngine;

namespace HollowHours.Trials.Vending
{
    /// <summary>Tunable numbers for the Vending trial (docs/trials/VENDING.md "Numbers"). Asset: Data/Trials/glass_02_vending_config.asset.</summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Vending Config", fileName = "glass_02_vending_config")]
    public class VendingConfig : ScriptableObject
    {
        [Header("Flow")]
        public float wakeSeconds = 7f;
        public float timeLimit = 600f;
        public float timeLimitSolo = 660f;
        public float clearDelay = 5f;
        public float timeoutFailDelay = 5f;

        [Header("Buying")]
        public float useRange = 3.2f;
        public float dispenseSeconds = 1.1f;
        public float takeHoldSeconds = 0.6f;
        public float pickupRange = 2.4f;
        public int cansPerPlayer = 2;

        [Header("Gas")]
        public float gasRadius = 3.5f;
        public float gasLife = 25f;
        public float gasGrowSeconds = 2.5f;
        public float leakSeconds = 20f;
        public float exposureRate = 1f;
        public float exposureDecay = 0.5f;
        public float exposureDown = 3f;
        public float haze2Rate = 0.15f;
        public float haze3Rate = 0.5f;

        [Header("Vent")]
        public float ventHoldSeconds = 5f;
        public float fanSeconds = 15f;
        public float ventCooldown = 40f;
        public float ventClearSeconds = 4f;

        [Header("Blackout variant")]
        public float blackoutEvery = 60f;
        public float blackoutSeconds = 8f;
    }
}
