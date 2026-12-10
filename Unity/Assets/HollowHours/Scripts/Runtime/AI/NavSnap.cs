using UnityEngine;
using UnityEngine.AI;

namespace HollowHours.AI
{
    /// <summary>
    /// NavMesh.SamplePosition is not "nearest point": with a large radius in a multi-deck car park it happily returns the deck
    /// above (or a walkable roof). Sample grows the radius from 0.6 m and prefers a hit on the same deck (|dy| ≤ 1.6 m);
    /// a hit on another deck is only returned when nothing on this deck is within maxRadius.
    /// </summary>
    public static class NavSnap
    {
        public const float SameDeck = 1.6f;

        public static bool Sample(Vector3 p, out NavMeshHit hit, float maxRadius, int areaMask = NavMesh.AllAreas)
        {
            NavMeshHit other = default; bool haveOther = false;
            float r = Mathf.Min(0.6f, maxRadius);
            while (true)
            {
                if (NavMesh.SamplePosition(p, out hit, r, areaMask))
                {
                    if (Mathf.Abs(hit.position.y - p.y) <= SameDeck) return true;
                    if (!haveOther) { other = hit; haveOther = true; }
                    // look straight down a little: points given at chest height (fuses, panels) belong to the floor below them
                    if (NavMesh.SamplePosition(p + Vector3.down * 1.0f, out var low, r, areaMask) && Mathf.Abs(low.position.y - p.y) <= SameDeck + 0.4f)
                    { hit = low; return true; }
                }
                if (r >= maxRadius) break;
                r = Mathf.Min(maxRadius, r * 2f);
            }
            hit = other;
            return haveOther;
        }
    }
}
