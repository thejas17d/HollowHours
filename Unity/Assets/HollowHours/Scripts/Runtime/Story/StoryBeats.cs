using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Net;
using HollowHours.Trials;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace HollowHours.Story
{
    /// <summary>
    /// Story beats across the night loop (client-local on every peer, driven by the synced loop; docs/STORY.md §3):
    /// the chapter card when a session starts or the story moves on, the night broadcast at dawn (the city's survivor count,
    /// which only ever falls) and at dusk (how many lights tonight), the first night's "this is how you choose", the House
    /// card on a trial's black opening, and the broadcast's verdict after a campaign trial. Also keeps the opening's
    /// StoryStage alive in the hub while the opening runs.
    /// </summary>
    public class StoryBeats : MonoBehaviour
    {
        public static StoryBeats Instance { get; private set; }

        public static void Ensure()
        {
            if (Instance != null) return;
            var go = new GameObject("StoryBeats");
            DontDestroyOnLoad(go);
            go.AddComponent<StoryBeats>();
        }

        LoopPhase _phase = LoopPhase.Idle;
        bool _sessionChapterShown, _firstNightCoach;
        TrialController _trialSeen;

        void Awake()
        {
            Instance = this;
            Campaign.DawnApplied += OnDawn;
            TrialController.ActiveChanged += OnTrial;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Campaign.DawnApplied -= OnDawn;
            TrialController.ActiveChanged -= OnTrial;
        }

        void Update()
        {
            var d = StoryDirector.Instance;
            bool hub = SceneFlow.IsHub(SceneManager.GetActiveScene().name) && SceneNet.Instance != null;
            if (d != null && hub && d.Running && StoryStage.Instance == null) StoryStage.Ensure();
            if (d != null && d.Running && !_sessionChapterShown)
            {
                // the opening shows the chapter-one card itself
                _sessionChapterShown = true;
                if (!SaveSystem.Data.hintsShown.Contains("story.chapter.1")) { SaveSystem.Data.hintsShown.Add("story.chapter.1"); SaveSystem.Save(); }
            }

            var c = Campaign.Instance;
            var p = c != null && c.IsSpawned ? c.P : LoopPhase.Idle;
            if (p != _phase) { var prev = _phase; _phase = p; OnPhase(c, prev, p); }
            if (_firstNightCoach && (c == null || p != LoopPhase.Night || HasLocalVote(c))) EndFirstNightCoach(c != null && HasLocalVote(c));
            if (c == null) _sessionChapterShown = false;
        }

        static bool HasLocalVote(Campaign c) => Unity.Netcode.NetworkManager.Singleton != null && c.HasVoted(Unity.Netcode.NetworkManager.Singleton.LocalClientId);

        // ================================================================== loop phases
        void OnPhase(Campaign c, LoopPhase prev, LoopPhase p)
        {
            if (c == null) return;
            switch (p)
            {
                case LoopPhase.Dusk:
                    StartCoroutine(Dusk(c));
                    break;
                case LoopPhase.Night:
                    if (!SaveSystem.Data.hintsShown.Contains("story.firstnight") && !Campaign.LocalIsShadeMember && c.Lanterns.Count > 0)
                    {
                        _firstNightCoach = true;
                        StoryLines.Think(StoryLines.FirstNightThoughtJP, StoryLines.FirstNightThoughtEN, 3.2f);
                        bool pc = HollowHours.Player.InputHub.Instance != null && HollowHours.Player.InputHub.Instance.Scheme == HollowHours.Player.InputScheme.KeyboardMouse;
                        StoryOverlay.Ensure().Coach("lantern", pc ? "E 長押し" : "長押し", "灯りの下で、アクションを長押し",
                            "Hold Action under the Lantern to choose it, or tap its card.");
                        StoryState.CoachButton = (int)HollowHours.Player.TouchButton.Action;
                    }
                    break;
            }
        }

        void EndFirstNightCoach(bool voted)
        {
            _firstNightCoach = false;
            StoryState.CoachButton = -1;
            if (voted)
            {
                StoryOverlay.Instance?.CoachDone("lantern");
                if (!SaveSystem.Data.hintsShown.Contains("story.firstnight")) { SaveSystem.Data.hintsShown.Add("story.firstnight"); SaveSystem.Save(); }
            }
            else StoryOverlay.Instance?.ClearCoach();
        }

        System.Collections.IEnumerator Dusk(Campaign c)
        {
            yield return new WaitForSeconds(0.6f);
            if (c == null || c.P != LoopPhase.Dusk) yield break;
            StoryAudio.Chime();
            yield return new WaitForSeconds(2.6f);
            if (c == null) yield break;
            int n = c.Lanterns.Count;
            Subtitles.Say(StoryLines.Broadcast, StoryLines.DuskJP(n), StoryLines.DuskEN(n), 4.2f);
        }

        // ================================================================== dawn
        void OnDawn(int day, DawnOutcome o) { StartCoroutine(Dawn(day, o)); StartCoroutine(ChapterWhenCalm()); }

        /// <summary>The chapter card goes up a few seconds into the Day (after LoopHUD's dawn and day cards), never over the
        /// Lantern board: if the day was cut short it waits for the next dawn (PLAYTEST: it landed on the board).</summary>
        System.Collections.IEnumerator ChapterWhenCalm()
        {
            float waited = 0f;
            while (waited < 90f)
            {
                var c = Campaign.Instance;
                if (c == null || !c.IsSpawned) yield break;
                if (c.P == LoopPhase.Day && c.Now - c.PhaseStart.Value >= 4.8f) { ShowChapterIfNew(); yield break; }
                if (c.P != LoopPhase.Dawn && c.P != LoopPhase.Day) yield break;
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
        }

        System.Collections.IEnumerator Dawn(int day, DawnOutcome o)
        {
            // LoopHUD's dawn card and report come first (~7 s); the broadcast speaks under them
            yield return new WaitForSeconds(2.2f);
            StoryAudio.Chime();
            yield return new WaitForSeconds(2.4f);
            int count = StoryLines.SurvivorCount(day);
            Subtitles.Say(StoryLines.Broadcast, StoryLines.DawnCountJP(count), StoryLines.DawnCountEN(count), 4.6f);
            NetLog.Event("story", $"dawn broadcast day={day} survivors={count}");
            yield return new WaitForSeconds(5.0f);
            int k = Mathf.Abs(day) % StoryLines.DawnAfter.GetLength(0);
            Subtitles.Say(StoryLines.Broadcast, StoryLines.DawnAfter[k, 0], StoryLines.DawnAfter[k, 1], 6.6f); // voiced: ~6 s of words + horn echo
            yield return new WaitForSeconds(7.6f);
            if (o.NewSurvivor)
            {
                StoryOverlay.Ensure().IdCard(StoryLines.LocalSurvivor(), 5.5f);
                StoryLines.Think(StoryLines.NewSurvivorJP, StoryLines.NewSurvivorEN, 3.6f);
                yield return new WaitForSeconds(4f);
            }
        }

        /// <summary>The chapter card at the start of a session, or when the group's story moved on (a new chapter opened).</summary>
        void ShowChapterIfNew()
        {
            int chapter = Progression.CurrentChapter(SaveSystem.Data.seals);
            if (chapter == int.MaxValue) return; // the story so far is done
            var info = Progression.ChapterInfo(chapter);
            if (!info.HasValue) return;
            string key = "story.chapter." + chapter;
            bool newChapter = !SaveSystem.Data.hintsShown.Contains(key);
            if (!newChapter && _sessionChapterShown) return;
            _sessionChapterShown = true;
            if (newChapter) { SaveSystem.Data.hintsShown.Add(key); SaveSystem.Save(); }
            var ch = info.Value;
            int line = Mathf.Clamp(chapter, 0, StoryLines.ChapterLines.GetLength(0) - 1);
            StoryOverlay.Ensure().Title($"第{StoryLines.Kanji(chapter)}章　{ch.TitleJP}", $"Chapter {chapter}  {ch.TitleEN}",
                $"{StoryLines.ChapterLines[line, 0]}\n<size=24>{StoryLines.ChapterLines[line, 1]}</size>", 4.6f);
            NetLog.Event("story", $"chapter card {chapter} '{ch.TitleEN}' (new={newChapter})");
        }

        // ================================================================== trials
        void OnTrial(TrialController t)
        {
            if (t == null || t == _trialSeen) return;
            _trialSeen = t;
            StartCoroutine(TrialCard(t));
        }

        System.Collections.IEnumerator TrialCard(TrialController t)
        {
            yield return new WaitForSeconds(0.35f);
            if (t == null || t.Elapsed > 3f || t.Finished) yield break; // joined late: no card
            var def = t.Definition;
            var house = def != null ? def.House : House.Thread;
            string title = def != null ? def.TitleJP : t.TitleJP, titleEN = def != null ? def.TitleEN : t.TitleEN;
            // the trial's own intro card names the trial; the House rule goes underneath it, as a line (PLAYTEST: two cards collided)
            StoryOverlay.Ensure().Line($"{HouseInfo.JP(house)}の試練  {house.ToString().ToUpperInvariant()}", StoryLines.HouseRuleJP(house), StoryLines.HouseRuleEN(house), 4.2f);
            StoryAudio.TrialStart();
            NetLog.Event("story", $"house card {house} {t.DefinitionId}");
        }

        /// <summary>Every peer, from TrialController.ResultRpc: the broadcast's verdict on a campaign trial.</summary>
        public static void OnTrialResult(TrialController t, bool cleared, TrialOutcome o)
        {
            if (Instance == null || t == null || o.Practice || o.Late) return;
            Instance.StartCoroutine(Instance.Verdict(t, cleared, o));
        }

        System.Collections.IEnumerator Verdict(TrialController t, bool cleared, TrialOutcome o)
        {
            if (cleared && o.Survived && o.NewSeal && t.DefinitionId == SceneFlow.LastTrainId)
            {
                yield return new WaitForSeconds(1.2f);
                StoryLines.Think(StoryLines.FirstClearThoughtJP, StoryLines.FirstClearThoughtEN, 3.2f);
                yield return new WaitForSeconds(3.6f);
            }
            else yield return new WaitForSeconds(0.9f);
            if (t == null) yield break; // the group already left the trial: no verdict over the next dawn
            StoryAudio.Chime();
            yield return new WaitForSeconds(1.6f);
            if (t == null) yield break;
            if (cleared && o.Survived && !o.WasShade) Subtitles.Say(StoryLines.Broadcast, StoryLines.ClearedJP(t.RankDays), StoryLines.ClearedEN(t.RankDays), 5.2f);
            else if (!cleared) Subtitles.Say(StoryLines.Broadcast, StoryLines.FailedJP, StoryLines.FailedEN, 3f);
        }
    }
}
