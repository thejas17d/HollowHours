using HollowHours.AI;
using UnityEngine;

namespace HollowHours.Trials
{
    /// <summary>Tunable numbers for the Car Park trial (docs/trials/CAR_PARK.md "Numbers"). Asset: Data/Trials/CarParkConfig.asset.</summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Car Park Config", fileName = "CarParkConfig")]
    public class CarParkConfig : ScriptableObject
    {
        [Header("Run")]
        public float introSeconds = 15f;
        public float timeLimitSeconds = 14f * 60f;
        [Tooltip("PA warning this many seconds before the emergency lock.")]
        public float timeWarningSeconds = 120f;
        public int fuseCount = 4;
        public int maxFusesPerLevel = 2;
        [Tooltip("Fuses one player can carry at once (1st on the back, 2nd in the hand).")]
        public int maxCarry = 2;
        public float pickupHoldSeconds = 1.5f;
        public float insertHoldSeconds = 2f;
        public float shutterOpenSeconds = 8f;
        public float exitWindowSeconds = 60f;
        [Tooltip("Server-side reach check for pickups / panel / cars (m, a little more than the Interactor's reach).")]
        public float controlReach = 2.6f;
        [Tooltip("Players this far past the shutter line (towards -Z) are out.")]
        public float exitLineMargin = 0.6f;

        [Header("Players")]
        public float bleedOutSeconds = 30f;
        public float reviveHoldSeconds = 4f;

        [Header("Hunter")]
        public HunterTuning hunter = new HunterTuning();
        [Tooltip("This many players (or more) → two hunters.")]
        public int twoHuntersAtPlayers = 5;
        [Tooltip("Never start a hunter closer than this (effective distance) to a player spawn.")]
        public float hunterMinStartDistance = 18f;

        [Header("Noise")]
        public NoiseTuning noise = new NoiseTuning();
        [Tooltip("An active alarm re-emits its noise this often (hunters keep coming while it sounds).")]
        public float alarmNoiseEvery = 1.5f;
        public float shutterNoiseEvery = 2f;
        [Tooltip("Stairwell doors: a player passing this close to an ST_* marker makes a door noise.")]
        public float doorRadius = 1.3f;
        public float doorCooldown = 4f;

        [Header("Car alarms")]
        public float alarmSeconds = 12f;
        public float alarmHoldSeconds = 1f;
        public float sprintTripChance = 0.35f;
        [Tooltip("How close (m, from the car body) a sprinting player must pass to count as brushing it.")]
        public float brushDistance = 0.55f;
        public float brushCooldown = 3f;
        [Tooltip("A car can't alarm again for this long after its alarm ended.")]
        public float alarmRearm = 20f;

        [Header("Throwables")]
        public int throwablesPerLevel = 4;
        public float throwSpeed = 11f;
        public float throwUpBias = 2f;
        public float maxThrowFlight = 3f;

        [Header("Variants (config flags)")]
        public bool variantTwoHunters;
        public bool variantLightsFail;
        public float lightsFailEvery = 90f;
        public float lightsFailDuration = 10f;
        public bool variantFuseInPatrolPath;
        public bool variantSensitiveAlarms;
        public float sensitiveTripChance = 0.65f;
        public float sensitiveBrushDistance = 0.8f;

        [Header("Ending")]
        public float clearDelay = 2f;
        public float failDelay = 2f;
    }
}
