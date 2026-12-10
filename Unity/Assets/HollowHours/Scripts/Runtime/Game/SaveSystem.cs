using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace HollowHours.Game
{
    /// <summary>Local progress, one JSON file in Application.persistentDataPath (hollowhours_save.json). Per player (per device).</summary>
    [Serializable]
    public class SaveData
    {
        public int version = 2;
        public int graceDays = Grace.StartDays;
        public List<string> seals = new List<string>();
        public int trialsCleared, trialsFailed, survivorsLost;
        public List<string> hintsShown = new List<string>();
        public string playerName = "";
        public int survivor;
        public string lastJoinIp = "";
        // v2 (M3 loop)
        /// <summary>The city's day count since the blackout (the host's value names the session's day).</summary>
        public int worldDay = 1;
        /// <summary>Days the current survivor has lived through.</summary>
        public int daysSurvived;
        /// <summary>This survivor died (trial or red light); a new one wakes at the next dawn. Watches as a Shade until then.</summary>
        public bool awaitingNewSurvivor;
        /// <summary>REVIEW R5: a campaign trial in progress (Seal id). Cleared by its result; if still set when the player leaves or the
        /// app is killed, the night is settled as abandoned (GameProgress.SettleAbandonedTrial).</summary>
        public string pendingTrial = "";
        /// <summary>The local survivor was downed or dead in the pending trial (leaving then counts as a death).</summary>
        public bool pendingDowned;
    }

    public static class SaveSystem
    {
        static SaveData _data;
        public static string FilePath
        {
            get
            {
                HollowHours.Net.NetLaunchArgs.Parse();
                // automated test instances never touch the real save
                var f = HollowHours.Net.NetLaunchArgs.Bot ? $"hollowhours_save_bot_{HollowHours.Net.NetLaunchArgs.Name ?? "x"}.json" : "hollowhours_save.json";
                return Path.Combine(Application.persistentDataPath, f);
            }
        }

        public static SaveData Data
        {
            get { if (_data == null) Load(); return _data; }
        }

        public const int CurrentVersion = 2;

        /// <summary>REVIEW R4: the save file, then the half-written .tmp, then the previous .bak. A file that can't be parsed is kept
        /// as hollowhours_save.corrupt-&lt;time&gt;.json before anything overwrites it.</summary>
        public static void Load()
        {
            HollowHours.Net.NetLaunchArgs.Parse();
            bool fresh = HollowHours.Net.NetLaunchArgs.Bot && !HollowHours.Net.NetLaunchArgs.KeepSave;
            _data = null;
            if (!fresh)
            {
                string path = FilePath;
                foreach (var candidate in new[] { path, path + ".tmp", path + ".bak" })
                {
                    _data = TryRead(candidate);
                    if (_data != null)
                    {
                        if (candidate != path) Debug.LogWarning($"[HH][save] main save unreadable or missing; recovered from {Path.GetFileName(candidate)}");
                        break;
                    }
                }
            }
            if (_data != null) Migrate(_data);
            if (_data == null)
            {
                _data = new SaveData();
                // bots start from a known state (deterministic smoke tests)
                if (HollowHours.Net.NetLaunchArgs.StartGrace > 0) _data.graceDays = HollowHours.Net.NetLaunchArgs.StartGrace;
            }
            if (_data.seals == null) _data.seals = new List<string>();
            if (_data.hintsShown == null) _data.hintsShown = new List<string>();
            if (_data.worldDay < 1) _data.worldDay = 1;
            if (_data.pendingTrial == null) _data.pendingTrial = "";
            if (_data.graceDays <= 0 && _data.awaitingNewSurvivor) _data.graceDays = Grace.StartDays;
            // the app was closed or killed inside a campaign trial last time (REVIEW R5)
            if (!string.IsNullOrEmpty(_data.pendingTrial)) GameProgress.SettleAbandonedTrial(false, "the app closed during the trial");
        }

        static SaveData TryRead(string file)
        {
            if (!File.Exists(file)) return null;
            try
            {
                var text = File.ReadAllText(file);
                var d = string.IsNullOrWhiteSpace(text) ? null : JsonUtility.FromJson<SaveData>(text);
                if (d != null && d.version > 0) return d;
                throw new FormatException("empty or not a save");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[HH][save] could not read {Path.GetFileName(file)}: {e.Message}");
                try
                {
                    var keep = Path.Combine(Path.GetDirectoryName(file), $"hollowhours_save.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}{Path.GetExtension(file)}");
                    if (!File.Exists(keep)) File.Copy(file, keep);
                }
                catch { }
                return null;
            }
        }

        /// <summary>Upgrade an older save in place (keyed on version).</summary>
        static void Migrate(SaveData d)
        {
            if (d.version < 2)
            {
                // v1 → v2: loop fields (worldDay, daysSurvived, awaitingNewSurvivor, pendingTrial) start at their defaults
                d.awaitingNewSurvivor = false;
                d.pendingTrial = "";
            }
            d.version = CurrentVersion;
        }

        /// <summary>REVIEW R4: write .tmp, then swap it in atomically keeping the previous file as .bak.</summary>
        public static void Save()
        {
            if (_data == null) return;
            string path = FilePath, tmp = path + ".tmp", bak = path + ".bak";
            try
            {
                File.WriteAllText(tmp, JsonUtility.ToJson(_data, true));
                if (!File.Exists(path)) { File.Move(tmp, path); return; }
                try { File.Replace(tmp, path, bak); }
                catch (Exception)
                {
                    // platforms without an atomic replace: keep a .bak first, so there is always a readable copy on disk
                    File.Copy(path, bak, true);
                    File.Delete(path);
                    File.Move(tmp, path);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HH][save] write failed: " + e.Message); }
        }

        /// <summary>True the first time a hint id is asked for (then remembered).</summary>
        public static bool FirstTime(string hintId)
        {
            if (Data.hintsShown.Contains(hintId)) return false;
            Data.hintsShown.Add(hintId);
            Save();
            return true;
        }
    }

    /// <summary>
    /// Days of life (GAME_DESIGN §2). Clearing a trial adds days equal to its rank. Every night the survivor lives through
    /// WITHOUT clearing a trial costs one day at dawn. At 0 the red light comes (Loop.RedLight) and the survivor dies.
    /// </summary>
    public static class Grace
    {
        public const int StartDays = 3;
        public static event Action Changed;

        public static int Days
        {
            get => SaveSystem.Data.graceDays;
            set { SaveSystem.Data.graceDays = Mathf.Max(0, value); SaveSystem.Save(); Changed?.Invoke(); }
        }

        public static void Add(int days) => Days = Days + days;

        public static string LabelJP(int d) => $"残り {d}日";
        public static string LabelEN(int d) => d == 1 ? "1 day left" : $"{d} days left";

        /// <summary>The survivor died (trial or red light): the next survivor wakes at dawn with fresh Grace.</summary>
        public static void SurvivorLost()
        {
            var s = SaveSystem.Data;
            if (s.awaitingNewSurvivor) return; // already counted (e.g. a Shade watching a trial)
            s.survivorsLost++;
            s.awaitingNewSurvivor = true;
            s.daysSurvived = 0;
            Days = StartDays;
        }

        /// <summary>Kept for callers from wave 1.</summary>
        public static void ResetForNewSurvivor() => SurvivorLost();

        public static void NotifyChanged() => Changed?.Invoke();
    }

    /// <summary>Engraved tokens for cleared trials.</summary>
    public static class Seals
    {
        public static bool Has(string id) => SaveSystem.Data.seals.Contains(id);
        public static int Count => SaveSystem.Data.seals.Count;
        /// <summary>Returns true when the seal is new.</summary>
        public static bool Add(string id)
        {
            if (string.IsNullOrEmpty(id) || Has(id)) return false;
            SaveSystem.Data.seals.Add(id);
            SaveSystem.Save();
            return true;
        }
    }

    /// <summary>What a finished trial did to this player's progress (for the result card).</summary>
    public struct TrialOutcome
    {
        public bool Cleared, Survived, NewSeal, Practice, WasShade;
        /// <summary>REVIEW R13: joined after the trial had ended (nothing applied; the card is only there for its buttons).</summary>
        public bool Late;
        public int GraceBefore, GraceAfter;
        public string SealId;
    }

    /// <summary>What dawn did to this player's Grace.</summary>
    public struct DawnOutcome
    {
        public int GraceBefore, GraceAfter;
        public bool Ticked, NewSurvivor, Cleared;
    }

    public static class GameProgress
    {
        /// <summary>This night (client-local, reset when the night's Lantern is chosen).</summary>
        public static bool ClearedTonight, DiedTonight;

        public static void BeginNight() { ClearedTonight = false; DiedTonight = false; }

        /// <summary>Applied once per trial end on every client for the LOCAL player.</summary>
        public static TrialOutcome ApplyTrialResult(int rank, string sealId, bool cleared, bool survived, bool practice = false, bool wasShade = false)
        {
            var o = new TrialOutcome { Cleared = cleared, Survived = survived, SealId = sealId, GraceBefore = Grace.Days, Practice = practice, WasShade = wasShade };
            ClearPending();
            if (practice || wasShade)
            {
                // practice runs leave progress alone; a Shade who died before the trial only watched
                o.GraceAfter = Grace.Days;
                return o;
            }
            if (cleared) SaveSystem.Data.trialsCleared++; else SaveSystem.Data.trialsFailed++;
            if (cleared && survived)
            {
                Grace.Add(rank);
                o.NewSeal = Seals.Add(sealId);
                ClearedTonight = true;
            }
            else if (!survived)
            {
                // Permanent death of this survivor: the next one starts over with fresh Grace (GAME_DESIGN §4).
                Grace.SurvivorLost();
                DiedTonight = true;
            }
            SaveSystem.Save();
            o.GraceAfter = Grace.Days;
            return o;
        }

        // ---------------------------------------------------------------- REVIEW R5: no escaping a campaign night
        /// <summary>Local player entered a campaign trial that counts (not a Shade).</summary>
        public static void MarkTrialStarted(string sealId)
        {
            var s = SaveSystem.Data;
            if (s.pendingTrial == sealId) return;
            s.pendingTrial = sealId ?? ""; s.pendingDowned = false;
            SaveSystem.Save();
        }

        public static void MarkDowned(bool downedOrDead)
        {
            var s = SaveSystem.Data;
            if (string.IsNullOrEmpty(s.pendingTrial) || s.pendingDowned == downedOrDead) return;
            s.pendingDowned = downedOrDead;
            SaveSystem.Save();
        }

        static void ClearPending()
        {
            var s = SaveSystem.Data;
            if (string.IsNullOrEmpty(s.pendingTrial)) return;
            s.pendingTrial = ""; s.pendingDowned = false;
        }

        public static bool HasPendingTrial => !string.IsNullOrEmpty(SaveSystem.Data.pendingTrial);

        /// <summary>
        /// A campaign trial ended without its result reaching us (Leave, app killed, connection lost). Leaving while downed or
        /// dead is a death; leaving while standing is a night not cleared (−1 Grace now, as the dawn would have taken it).
        /// <paramref name="blameless"/> (the host closed the room / the connection dropped): never a death, still not a clear.
        /// </summary>
        public static void SettleAbandonedTrial(bool blameless, string why)
        {
            var s = SaveSystem.Data;
            if (string.IsNullOrEmpty(s.pendingTrial)) return;
            string id = s.pendingTrial;
            bool death = s.pendingDowned && !blameless;
            s.pendingTrial = ""; s.pendingDowned = false;
            s.trialsFailed++;
            if (death) Grace.SurvivorLost();
            else if (!s.awaitingNewSurvivor) s.graceDays = Mathf.Max(0, s.graceDays - 1);
            SaveSystem.Save();
            Grace.NotifyChanged();
            Debug.Log($"[HH][save] abandoned trial '{id}' settled ({why}): {(death ? "survivor lost" : "night not cleared, -1 Grace")} -> grace {s.graceDays}");
        }

        /// <summary>
        /// Dawn for the local player. tick=false on the first dawn of a session. A survivor who cleared a trial tonight keeps
        /// their days; one who lived through the night without clearing loses one; a dead survivor is replaced.
        /// </summary>
        public static DawnOutcome ApplyDawn(int worldDay, bool tick)
        {
            var s = SaveSystem.Data;
            var o = new DawnOutcome { GraceBefore = Grace.Days, Cleared = ClearedTonight };
            s.worldDay = Mathf.Max(s.worldDay, worldDay);
            if (s.awaitingNewSurvivor)
            {
                s.awaitingNewSurvivor = false;
                s.daysSurvived = 0;
                s.graceDays = Grace.StartDays;
                o.NewSurvivor = true;
            }
            else if (tick)
            {
                s.daysSurvived++;
                if (!ClearedTonight) { s.graceDays = Mathf.Max(0, s.graceDays - 1); o.Ticked = true; }
            }
            BeginNight();
            SaveSystem.Save();
            Grace.NotifyChanged();
            o.GraceAfter = Grace.Days;
            return o;
        }
    }
}
