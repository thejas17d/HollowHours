using System.Collections.Generic;
using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Loop
{
    /// <summary>
    /// Story unlocks and the nightly Lantern roll (GAME_DESIGN §3, §5). Pure functions: the same inputs give the same
    /// Lanterns on every machine.
    /// Rule: TrialDefinition.StoryOrder is the story chapter (1 = Blackout / Last Train). A trial is UNLOCKED when every
    /// story-path trial with a lower StoryOrder that exists in the registry has its Seal. Side Lanterns follow the same
    /// gate as the chapter they belong to. Only trials that exist in the build count ("current trials only").
    /// </summary>
    public static class Progression
    {
        public struct Chapter
        {
            public int Number, Act;
            public string TitleJP, TitleEN;
            public Chapter(int n, int act, string jp, string en) { Number = n; Act = act; TitleJP = jp; TitleEN = en; }
        }

        /// <summary>Part 1 chapters (GAME_DESIGN §5).</summary>
        public static readonly Chapter[] Chapters =
        {
            new Chapter(1, 1, "暗転", "Blackout"),
            new Chapter(2, 1, "秒読み", "The Count"),
            new Chapter(3, 1, "代償", "The Price"),
            new Chapter(4, 2, "寄る辺なく", "Alone Together"),
            new Chapter(5, 2, "雑音", "Static"),
            new Chapter(6, 2, "アーケード", "The Arcade"),
            new Chapter(7, 3, "配給", "Rations"),
            new Chapter(8, 3, "二つの顔", "Two Faces"),
            new Chapter(9, 3, "夜市", "Night Market"),
            new Chapter(10, 4, "名簿", "The Ledger of Names"),
            new Chapter(11, 4, "人口調査", "The Census"),
            new Chapter(12, 4, "夜明け", "Dawn"),
        };

        public static readonly string[] ActsJP = { "", "第一幕 暗転", "第二幕 漂流", "第三幕 断層", "第四幕 人口調査" };
        public static readonly string[] ActsEN = { "", "Act I — Blackout", "Act II — Drift", "Act III — Fault Lines", "Act IV — The Census" };

        public static int ChapterOf(TrialDefinition d) => d != null ? Mathf.Max(1, d.StoryOrder) : 1;

        public static bool IsUnlocked(TrialDefinition d, ICollection<string> seals)
        {
            if (d == null) return false;
            foreach (var o in TrialRegistry.All)
            {
                if (o == null || o == d || !o.StoryPath) continue;
                if (o.StoryOrder < d.StoryOrder && !Has(seals, o.Id)) return false;
            }
            return true;
        }

        /// <summary>The story trial that blocks <paramref name="d"/> (lowest StoryOrder without a Seal), or null.</summary>
        public static TrialDefinition Blocker(TrialDefinition d, ICollection<string> seals)
        {
            TrialDefinition best = null;
            foreach (var o in TrialRegistry.All)
            {
                if (o == null || o == d || !o.StoryPath || o.StoryOrder >= d.StoryOrder || Has(seals, o.Id)) continue;
                if (best == null || o.StoryOrder < best.StoryOrder) best = o;
            }
            return best;
        }

        /// <summary>Lowest StoryOrder that still has an uncleared story trial (int.MaxValue when the story so far is done).</summary>
        public static int CurrentChapter(ICollection<string> seals)
        {
            int c = int.MaxValue;
            foreach (var d in TrialRegistry.All)
                if (d != null && d.StoryPath && !Has(seals, d.Id)) c = Mathf.Min(c, d.StoryOrder);
            return c;
        }

        public static Chapter? ChapterInfo(int number)
        {
            foreach (var c in Chapters) if (c.Number == number) return c;
            return null;
        }

        static bool Has(ICollection<string> seals, string id) => seals != null && id != null && seals.Contains(id);

        // ------------------------------------------------------------------ Lantern roll
        public struct Offer
        {
            public TrialDefinition Def;
            public uint Variants;
            public bool New, Story;
        }

        /// <summary>
        /// Tonight's Lanterns: 2–4 (fewer if fewer are unlocked), random from the unlocked, playable trials that fit the
        /// player count. If the current story chapter has an uncleared trial, one of those is always among them.
        /// Trials the group has cleared before come back as replays with random variants.
        /// </summary>
        public static List<Offer> RollLanterns(ICollection<string> groupSeals, int players, System.Random rng, int min, int max, float secondVariantChance)
        {
            var cand = new List<TrialDefinition>();
            foreach (var d in TrialRegistry.All)
            {
                if (d == null || !TrialRegistry.IsPlayable(d) || !IsUnlocked(d, groupSeals)) continue;
                if (players < d.MinPlayers || players > Mathf.Max(d.MinPlayers, d.MaxPlayers)) continue;
                cand.Add(d);
            }
            var res = new List<Offer>();
            if (cand.Count == 0) return res;
            int n = Mathf.Clamp(rng.Next(min, max + 1), 1, cand.Count);

            // the story must be able to move on: include one uncleared story trial of the current chapter
            int chapter = CurrentChapter(groupSeals);
            var story = cand.FindAll(d => d.StoryPath && d.StoryOrder == chapter && !Has(groupSeals, d.Id));
            var pick = new List<TrialDefinition>();
            if (story.Count > 0) pick.Add(story[rng.Next(story.Count)]);
            var rest = new List<TrialDefinition>(cand);
            rest.RemoveAll(pick.Contains);
            while (pick.Count < n && rest.Count > 0)
            {
                int i = rng.Next(rest.Count);
                pick.Add(rest[i]); rest.RemoveAt(i);
            }
            // story first, then by chapter/house/rank for a stable layout
            pick.Sort((a, b) =>
            {
                int s = (b.StoryPath && !Has(groupSeals, b.Id) ? 1 : 0).CompareTo(a.StoryPath && !Has(groupSeals, a.Id) ? 1 : 0);
                if (s != 0) return s;
                int o = a.StoryOrder.CompareTo(b.StoryOrder);
                return o != 0 ? o : string.CompareOrdinal(a.Id, b.Id);
            });
            foreach (var d in pick)
            {
                bool cleared = Has(groupSeals, d.Id);
                res.Add(new Offer
                {
                    Def = d,
                    New = !cleared,
                    Story = d.StoryPath,
                    Variants = cleared ? TrialVariants.Roll(d.Id, rng, players, secondVariantChance) : 0u,
                });
            }
            return res;
        }
    }
}
