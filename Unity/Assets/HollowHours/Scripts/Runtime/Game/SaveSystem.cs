using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace HollowHours.Game
{
    /// <summary>Local progress, one JSON file in Application.persistentDataPath (hollowhours_save.json).</summary>
    [Serializable]
    public class SaveData
    {
        public int version = 1;
        public int graceDays = Grace.StartDays;
        public List<string> seals = new List<string>();
        public int trialsCleared, trialsFailed, survivorsLost;
        public List<string> hintsShown = new List<string>();
        public string playerName = "";
        public int survivor;
        public string lastJoinIp = "";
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

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath)) _data = JsonUtility.FromJson<SaveData>(File.ReadAllText(FilePath));
            }
            catch (Exception e) { Debug.LogWarning("[HH][save] could not read save, starting fresh: " + e.Message); }
            if (_data == null) _data = new SaveData();
            if (_data.seals == null) _data.seals = new List<string>();
            if (_data.hintsShown == null) _data.hintsShown = new List<string>();
        }

        public static void Save()
        {
            if (_data == null) return;
            try
            {
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonUtility.ToJson(_data, true));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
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

    /// <summary>Days of life. Clearing a trial adds days equal to its rank (GAME_DESIGN §2).</summary>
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

        /// <summary>The survivor died: the next survivor starts with fresh Grace.</summary>
        public static void ResetForNewSurvivor() { SaveSystem.Data.survivorsLost++; Days = StartDays; }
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
        public bool Cleared, Survived, NewSeal;
        public int GraceBefore, GraceAfter;
        public string SealId;
    }

    public static class GameProgress
    {
        /// <summary>Applied once per trial end on every client for the LOCAL player.</summary>
        public static TrialOutcome ApplyTrialResult(int rank, string sealId, bool cleared, bool survived)
        {
            var o = new TrialOutcome { Cleared = cleared, Survived = survived, SealId = sealId, GraceBefore = Grace.Days };
            if (cleared) SaveSystem.Data.trialsCleared++; else SaveSystem.Data.trialsFailed++;
            if (cleared && survived)
            {
                Grace.Add(rank);
                o.NewSeal = Seals.Add(sealId);
            }
            else if (!survived)
            {
                // Permanent death of this survivor: the next one starts over with fresh Grace (GAME_DESIGN §4).
                Grace.ResetForNewSurvivor();
            }
            SaveSystem.Save();
            o.GraceAfter = Grace.Days;
            return o;
        }
    }
}
