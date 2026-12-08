using UnityEngine;

namespace HollowHours.Trials
{
    /// <summary>Tunable numbers for the Last Train trial (docs/trials/LAST_TRAIN.md "Numbers"). Asset: Data/Trials/LastTrainConfig.asset.</summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Last Train Config", fileName = "LastTrainConfig")]
    public class LastTrainConfig : ScriptableObject
    {
        [Header("Run")]
        public float startDistance = 9000f;
        public float startSpeedKmh = 95f;
        public float runawayStepKmh = 1f;
        public float runawayIntervalSeconds = 15f;
        public float maxSpeedKmh = 125f;
        public float brakeDecel = 1.1f;

        [Header("Wake")]
        public float wakeSeconds = 20f;

        [Header("Breaker (car 2)")]
        public float breakerHoldSeconds = 3f;
        public float sparkPeriod = 4f;
        public float sparkBurst = 1f;
        public float sparkWarn = 0.5f;
        [Tooltip("A hold due to finish within this many seconds of a burst counts as finished (latency/frame tolerance; the spec's 3 s safe window equals the 3 s hold).")]
        public float sparkGrace = 0.3f;

        [Header("Uncoupling (cars 6, 5)")]
        public float releaseCountdown = 3f;
        public float separationStart = 0.4f;
        public float separationAccel = 0.45f;
        public float lostAtSeparation = 3.5f;

        [Header("Brake")]
        public float brakeTeamSeconds = 4f;   // both ends held together
        public float brakeSoloSeconds = 6f;   // one player alive
        public float brakeHoldWindow = 8f;    // the hold ring for the two-handed brake (overlap of 4 s needed inside it)

        [Header("Players")]
        public float bleedOutSeconds = 30f;
        public float reviveHoldSeconds = 4f;

        [Header("Geometry (spec coordinates)")]
        public float carLength = 20f;
        public float carPitch = 20.5f;
        public float gapFallY = -0.7f;
        public float controlReach = 2.6f;

        [Header("Ending beats")]
        public float clearDelay = 4f;
        public float crashFailDelay = 3f;

        public float Separation(float t) => t < 0f ? 0f : separationStart + 0.5f * separationAccel * t * t;
        public float CarFrontZ(int n) => -(n - 1) * carPitch;
        public float CarRearZ(int n) => CarFrontZ(n) - carLength;
    }
}
