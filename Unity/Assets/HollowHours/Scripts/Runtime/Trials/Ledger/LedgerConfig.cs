using UnityEngine;

namespace HollowHours.Trials.Ledger
{
    /// <summary>The Ledger tunables (Data/Trials/masks_03_ledger_config.asset). Rules: docs/trials/LEDGER.md.</summary>
    [CreateAssetMenu(menuName = "Hollow Hours/Ledger Config")]
    public class LedgerConfig : ScriptableObject
    {
        [Header("Flow (seconds)")]
        public float introSeconds = 22f;
        [Tooltip("When all standing humans have written and rung the bell.")]
        public float closingCountdown = 5f;
        public float perLineRoll = 1.1f;
        public float rollTail = 2.2f;
        public float collectionDark = 3f;
        public float collectionAfter = 4f;
        public float openSeconds = 7f;
        public float settlementSeconds = 13f;
        public float booksClosedSeconds = 6f;
        [Tooltip("Scale for the test switch -hh-ledger-fast.")]
        public float fastScale = 0.22f;

        [Header("Reach (metres)")]
        public float deskReach = 2.6f;
        public float evidenceReach = 2.2f;
        public float npcTalkReach = 5.5f;

        [Header("Holds (seconds)")]
        public float readHold = 1.4f;
        public float boxFirstHold = 2.4f;
        public float doubleHold = 3.2f;
        public float doubleSoloHold = 6f;
        public float doubleOverlap = 2.4f;

        [Header("NPCs")]
        public float npcFirstLine = 5f;
        public float npcLineGap = 7.5f;
        public float npcBellAfter = 60f;
        public float npcAskAfter = 50f;

        [Header("Vitals in this room")]
        public float bleedOutSeconds = 35f;
        public float reviveHoldSeconds = 4f;
    }
}
