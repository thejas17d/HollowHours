using System;
using System.Collections.Generic;
using System.Text;

namespace HollowHours.Loop
{
    /// <summary>
    /// One rule modifier a trial can be replayed with (GAME_DESIGN §3.3: "a randomised rule modifier").
    /// A trial declares its variants once (static registration) and reads the active set from
    /// TrialController.HasVariant(id) on every peer. Up to 32 variants per trial (bit mask, synced as a uint).
    /// </summary>
    [Serializable]
    public sealed class TrialVariant
    {
        public string Id;
        public string NameJP, NameEN;
        public string DescJP, DescEN;
        /// <summary>Not offered with fewer players (e.g. "needs two players").</summary>
        public int MinPlayers = 1;
        public float Weight = 1f;
        /// <summary>Variants sharing a non-empty group are mutually exclusive.</summary>
        public string Group = "";

        public TrialVariant(string id, string nameJP, string nameEN, string descJP, string descEN, int minPlayers = 1, float weight = 1f, string group = "")
        {
            Id = id; NameJP = nameJP; NameEN = nameEN; DescJP = descJP; DescEN = descEN; MinPlayers = minPlayers; Weight = weight; Group = group ?? "";
        }
    }

    /// <summary>
    /// Registry + roller. Trials register with their TrialDefinition id (= Seal id), e.g. from a
    /// [RuntimeInitializeOnLoadMethod] static method in their TrialController subclass:
    /// <code>TrialVariants.Register("iron_02_car_park", new TrialVariant("two_hunters", "狩人が二人", "Two hunters", ...));</code>
    /// The loop rolls variants for replayed Lanterns (the first clear of a trial is always the plain version).
    /// </summary>
    public static class TrialVariants
    {
        static readonly Dictionary<string, List<TrialVariant>> _byTrial = new Dictionary<string, List<TrialVariant>>();
        static readonly List<TrialVariant> None = new List<TrialVariant>();

        /// <summary>Declare (or replace) a trial's variants. Order matters: index = bit in the mask.</summary>
        public static void Register(string trialId, params TrialVariant[] variants)
        {
            if (string.IsNullOrEmpty(trialId) || variants == null) return;
            var l = new List<TrialVariant>();
            foreach (var v in variants) if (v != null && !string.IsNullOrEmpty(v.Id) && l.Count < 32) l.Add(v);
            _byTrial[trialId] = l;
        }

        public static IReadOnlyList<TrialVariant> For(string trialId) =>
            trialId != null && _byTrial.TryGetValue(trialId, out var l) ? l : None;

        public static int IndexOf(string trialId, string variantId)
        {
            var l = For(trialId);
            for (int i = 0; i < l.Count; i++) if (l[i].Id == variantId) return i;
            return -1;
        }

        public static bool Has(string trialId, uint mask, string variantId)
        {
            int i = IndexOf(trialId, variantId);
            return i >= 0 && (mask & (1u << i)) != 0;
        }

        /// <summary>Mask from variant ids (unknown ids ignored). Accepts "a,b" or "all".</summary>
        public static uint Parse(string trialId, string csv)
        {
            if (string.IsNullOrEmpty(csv)) return 0;
            var l = For(trialId);
            if (csv.Trim().ToLowerInvariant() == "all") return l.Count >= 32 ? uint.MaxValue : (1u << l.Count) - 1u;
            uint m = 0;
            foreach (var part in csv.Split(',', ';', '+'))
            {
                int i = IndexOf(trialId, part.Trim());
                if (i >= 0) m |= 1u << i;
            }
            return m;
        }

        public static List<TrialVariant> Active(string trialId, uint mask)
        {
            var res = new List<TrialVariant>();
            var l = For(trialId);
            for (int i = 0; i < l.Count; i++) if ((mask & (1u << i)) != 0) res.Add(l[i]);
            return res;
        }

        /// <summary>"配電盤の移設・停電" / "Moved breaker · Blackouts" (empty when none).</summary>
        public static string Names(string trialId, uint mask, bool japanese)
        {
            var sb = new StringBuilder();
            foreach (var v in Active(trialId, mask))
            {
                if (sb.Length > 0) sb.Append(japanese ? "・" : " · ");
                sb.Append(japanese ? v.NameJP : v.NameEN);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Pick modifiers for a replay: one always (if any fits the player count), a second with <paramref name="secondChance"/>.
        /// Weighted, respecting MinPlayers and exclusive groups. Deterministic for a given rng.
        /// </summary>
        public static uint Roll(string trialId, Random rng, int players, float secondChance)
        {
            var l = For(trialId);
            if (l.Count == 0 || rng == null) return 0;
            uint mask = 0;
            int want = rng.NextDouble() < secondChance ? 2 : 1;
            for (int k = 0; k < want; k++)
            {
                float total = 0f;
                for (int i = 0; i < l.Count; i++) if (Allowed(l, i, mask, players)) total += Math.Max(0.0001f, l[i].Weight);
                if (total <= 0f) break;
                double r = rng.NextDouble() * total;
                for (int i = 0; i < l.Count; i++)
                {
                    if (!Allowed(l, i, mask, players)) continue;
                    r -= Math.Max(0.0001f, l[i].Weight);
                    if (r <= 0) { mask |= 1u << i; break; }
                }
            }
            return mask;
        }

        static bool Allowed(IReadOnlyList<TrialVariant> l, int i, uint mask, int players)
        {
            if ((mask & (1u << i)) != 0 || players < l[i].MinPlayers) return false;
            if (string.IsNullOrEmpty(l[i].Group)) return true;
            for (int j = 0; j < l.Count; j++)
                if ((mask & (1u << j)) != 0 && l[j].Group == l[i].Group) return false;
            return true;
        }
    }
}
