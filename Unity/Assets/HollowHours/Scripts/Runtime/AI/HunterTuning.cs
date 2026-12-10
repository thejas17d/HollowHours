using System;
using System.Collections.Generic;
using HollowHours.Game;
using UnityEngine;

namespace HollowHours.AI
{
    /// <summary>Hunter numbers (spec: walk 1.6 / chase 5.4, sight 70°/25 m, strike 1.6 m / 2.5 s, search 20 s, disengage 6 s).</summary>
    [Serializable]
    public class HunterTuning
    {
        [Header("Speeds (m/s)")]
        public float walkSpeed = 1.6f;
        public float investigateSpeed = 2.6f;
        [Tooltip("Investigating a big noise (alarm, shutter, thrown object).")]
        public float hurrySpeed = 3.4f;
        public float searchSpeed = 1.3f;
        public float chaseSpeed = 5.4f;
        public float acceleration = 8f, chaseAcceleration = 14f;
        public float angularSpeed = 200f, chaseAngularSpeed = 460f;
        [Tooltip("deg/s when turning on the spot (look around, face a noise).")]
        public float turnSpeed = 150f;

        [Header("Sight")]
        [Tooltip("Full cone angle (deg) of clear sight.")]
        public float sightAngle = 70f;
        public float sightRange = 25f;
        [Tooltip("Peripheral vision: wider, short, slow.")]
        public float peripheralAngle = 140f;
        public float peripheralRange = 6f;
        public float peripheralFactor = 0.35f;
        [Tooltip("Helmet torch beam (full angle / range): anything inside it is fully lit.")]
        public float torchAngle = 46f;
        public float torchRange = 18f;
        public float eyeHeight = 1.72f;
        [Tooltip("Seconds to notice a standing, moving, fully lit target: base + perMetre × distance, divided by the factors below.")]
        public float detectBase = 0.55f;
        public float detectPerMetre = 0.09f;
        public float litVisibility = 0.75f;
        public float darkVisibility = 0.3f;
        [Tooltip("Multiplier on ambient visibility while the lights are out (variant).")]
        public float lightsOutFactor = 0.4f;
        public float crouchFactor = 0.45f;
        public float stillFactor = 0.7f;
        public float sprintFactor = 1.35f;
        [Tooltip("Awareness at which it stops, turns and stares (tell).")]
        public float suspicionThreshold = 0.3f;
        public float awarenessDecay = 0.25f;
        [Tooltip("Bumping into it = noticed.")]
        public float touchDistance = 1.0f;

        [Header("Tells (time a player gets to react)")]
        [Tooltip("Stop and turn toward a heard noise before walking to it.")]
        public float reactSeconds = 0.6f;
        [Tooltip("Stare + torch focus + scrape before a chase starts.")]
        public float lockOnSeconds = 0.5f;
        public float maxSuspiciousSeconds = 4f;

        [Header("Chase / strike")]
        public float lostSightSeconds = 3f;
        public float strikeRange = 1.6f;
        [Tooltip("Wind-up (visible + audible) before the blow lands.")]
        public float strikeWindup = 0.55f;
        [Tooltip("The blow connects if the target is still this close when it lands.")]
        public float strikeReach = 2.1f;
        public float strikeHitAngle = 80f;
        public float strikeCooldown = 2.5f;
        public float strikeRecover = 0.7f;

        [Header("Search / disengage")]
        public float searchSeconds = 20f;
        public float searchRadius = 14f;
        public int searchSpots = 3;
        public float lookAroundSeconds = 2.2f;
        public float spotLookSeconds = 1.4f;
        [Tooltip("It never camps a downed player: moves on after this long.")]
        public float disengageSeconds = 6f;
        [Tooltip("After moving on it ignores noises this close to the downed player for a while (revives are possible, still risky).")]
        public float ignoreDownedRadius = 8f;
        public float ignoreDownedSeconds = 8f;

        [Header("Noise")]
        public float minLoudness = 0.04f;
        [Tooltip("A new noise must be this much louder than the current lead to take over.")]
        public float switchFactor = 1.25f;

        [Header("Patrol")]
        public float levelSwitchSeconds = 80f;
        public float waypointPauseChance = 0.25f;
        public float stuckSeconds = 1.6f;
    }

    /// <summary>What a hunter needs from the trial/level (implemented by CarParkTrial).</summary>
    public interface IHunterWorld
    {
        double Now { get; }
        HunterTuning Tuning { get; }
        int LevelCount { get; }
        int LevelOf(Vector3 p);
        IReadOnlyList<Vector3> PatrolRoute(int level);
        IReadOnlyList<Vector3> HideSpots { get; }
        /// <summary>False e.g. once the player has escaped past the exit shutter.</summary>
        bool IsTargetable(PlayerVitals v);
        /// <summary>Is this point lit by the scene's lights (not the hunter's torch)?</summary>
        bool IsLit(Vector3 p);
        bool LightsOut { get; }
    }
}
