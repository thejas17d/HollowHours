using HollowHours.Core;
using UnityEngine;

namespace HollowHours.Story
{
    /// <summary>
    /// Every story line the game speaks or shows, Japanese above English (docs/STORY.md has the same text with context).
    /// Original writing: nothing is taken from any show. Voiced lines go through Subtitles.Say, so the audio owner voices
    /// them by their Japanese text (tools/audio/voice_lines.json). Keep the JP strings stable once voiced.
    /// </summary>
    public static class StoryLines
    {
        // ------------------------------------------------------------------ speakers
        public const string Broadcast = "夜間放送  NIGHT BROADCAST";
        public const string StationPA = "駅構内放送  STATION PA";
        public const string Phone = "スマートフォン  PHONE";

        /// <summary>The local survivor's inner voice: speaker = their name.</summary>
        public static void Think(string jp, string en, float seconds = 3.6f) => Subtitles.Say(SurvivorSpeaker(), jp, en, seconds);

        public static string SurvivorSpeaker()
        {
            var e = LocalSurvivor();
            return e != null ? $"{e.NameJP}  {e.NameEN.ToUpperInvariant()}" : "";
        }

        public static HollowHours.Character.SurvivorEntry LocalSurvivor()
        {
            var cat = HollowHours.Character.SurvivorCatalog.Load();
            if (cat == null || cat.Count == 0) return null;
            var me = HollowHours.Net.PlayerNetSync.Local;
            int i = me != null && me.IsSpawned ? me.Survivor.Value : HollowHours.Net.SessionService.SurvivorChoice;
            return cat.Get(i);
        }

        // ------------------------------------------------------------------ prologue: cold open (the night of the blackout)
        public const string ColdStampJP = "22:47　渋谷駅　2番線";
        public const string ColdStampEN = "Shibuya Station, platform 2"; // the time reads once, in the JP line
        public const string ColdPA_JP = "まもなく、最終電車が発車いたします。";
        public const string ColdPA_EN = "The last train will depart shortly.";
        public const string ColdPA2_JP = "お急ぎください。";
        public const string ColdPA2_EN = "Please hurry.";

        // ------------------------------------------------------------------ prologue: waking
        public const string WakeStampJP = "翌日　17:41　渋谷・百軒小路";
        public const string WakeStampEN = "The next day — Shibuya, a back alley";
        public const string WakeThoughtJP = "……誰か、いないのか。";
        public const string WakeThoughtEN = "…Is anyone there?";
        public const string QuietThoughtJP = "雨の音しかしない。";
        public const string QuietThoughtEN = "Nothing but the rain.";

        // the phone on the ground
        public const string PhonePromptJP = "スマホを拾う";
        public const string PhonePromptEN = "Pick up the phone";
        public static readonly string[,] PhoneLines =
        {
            // time, JP, EN
            { "昨日 22:46", "ゆき：終電、間に合った？", "Yuki: Did you make the last train?" },
            { "昨日 22:51", "ゆき：着いたら連絡してね", "Yuki: Text me when you're home." },
            { "昨日 23:08", "不在着信（14）", "Missed calls (14)" },
            { "昨日 23:10", "ゆき：ねえ、電気が", "Yuki: hey, the lights" },
        };
        public const string PhoneStatusJP = "圏外";
        public const string PhoneStatusEN = "No service";
        public const string PhoneThoughtJP = "……昨日の夜から、何も来てない。";
        public const string PhoneThoughtEN = "…Nothing since last night.";

        // the figure at the end of the alley
        public const string WatcherThoughtJP = "……今のは、誰だ。";
        public const string WatcherThoughtEN = "…Who was that?";
        public const string WatcherSeenJP = "路地の奥に、誰かいる。";
        public const string WatcherSeenEN = "Someone is standing at the end of the alley.";

        // ------------------------------------------------------------------ the night broadcast (first time)
        /// <summary>JP, EN, seconds on screen. The municipal loudspeakers: calm, polite, unhurried.</summary>
        public static readonly string[,] FirstBroadcast =
        {
            { "こちらは、夜間放送です。", "This is the night broadcast.", "4.0" },
            { "街に残っている皆さまに、お知らせいたします。", "An announcement for everyone still left in the city.", "5.1" },
            { "今夜から、灯りのともる建物は、すべて試練の場となります。", "From tonight, every building with a light on is a trial.", "6.4" },
            { "試練を越えた方には、猶予が与えられます。", "Those who clear a trial are given Grace: more days.", "5.1" },
            { "猶予が尽きた方のもとには、赤い光がまいります。", "When your Grace runs out, the red light will come for you.", "5.8" },
            { "皆さまの猶予は、残り三日です。", "Each of you has three days of Grace.", "4.6" },
            { "それでは、良い夜を。", "Have a good night.", "4.7" },
        };
        public const int FirstBroadcastGraceLine = 5; // the HUD's Grace appears on this line

        public const string AfterBroadcastJP = "……試練？　猶予？";
        public const string AfterBroadcastEN = "…Trials? Grace?";

        // ------------------------------------------------------------------ the loop: dawn, dusk, trials
        public static string DawnCountJP(int count) => $"おはようございます。本日の生存者は、{count:N0}名です。";
        public static string DawnCountEN(int count) => $"Good morning. Survivors in the city today: {count:N0}.";

        /// <summary>The city's survivor count announced at dawn (deterministic, the same for every peer): it only falls.</summary>
        public static int SurvivorCount(int day)
        {
            int n = 1306;
            for (int d = 2; d <= Mathf.Clamp(day, 1, 400); d++)
            {
                uint h = (uint)(d * 2654435761u) ^ 0x9E3779B9u;
                n -= 23 + (int)(h % 97u);
            }
            return Mathf.Max(n, 41);
        }

        /// <summary>Flavour after the count, by day (cycles).</summary>
        public static readonly string[,] DawnAfter =
        {
            { "本日も、灯りのともる建物には近づかないでください。日暮れまでは。", "Today, too, please stay away from lit buildings. Until dusk." },
            { "猶予の少ない方は、今夜、必ず灯りを選んでください。", "If your Grace is low, be sure to choose a light tonight." },
            { "赤い光を見かけても、近づかないでください。", "If you see a red light, please do not approach it." },
            { "皆さまの協力に、感謝いたします。", "Thank you for your cooperation." },
        };

        public static string DuskJP(int lights) => lights <= 0 ? "今夜、灯りはともりません。" : $"日暮れです。今夜の灯りは、{Kanji(lights)}つです。";
        public static string DuskEN(int lights) => lights <= 0 ? "No lights tonight." : lights == 1 ? "Dusk. Tonight there is one light." : $"Dusk. Tonight there are {lights} lights.";

        public static string Kanji(int n) => n switch { 1 => "一", 2 => "二", 3 => "三", 4 => "四", 5 => "五", 6 => "六", _ => n.ToString() };

        /// <summary>What each House means, said once at the start of its trials (card on the trial's black intro).</summary>
        public static string HouseRuleJP(House h) => h switch
        {
            House.Iron => "鉄の試練。体が、答えになる。",
            House.Glass => "硝子の試練。よく見る者だけが、残る。",
            House.Thread => "糸の試練。全員で生きるか、全員で死ぬか。",
            _ => "仮面の試練。この中の誰かが、嘘をついている。",
        };
        public static string HouseRuleEN(House h) => h switch
        {
            House.Iron => "An Iron trial. Your body is the answer.",
            House.Glass => "A Glass trial. Only those who look closely remain.",
            House.Thread => "A Thread trial. Everyone lives, or no one does.",
            _ => "A Masks trial. Someone here is lying.",
        };

        public static string ClearedJP(int days) => $"おめでとうございます。猶予が{Kanji(days)}日、加算されました。";
        public static string ClearedEN(int days) => days == 1 ? "Congratulations. One day of Grace has been added." : $"Congratulations. {days} days of Grace have been added.";
        public const string FailedJP = "残念です。";
        public const string FailedEN = "How unfortunate.";

        // first clear of the Last Train: the survivor's own words
        public const string FirstClearThoughtJP = "……止まった。生きてる。";
        public const string FirstClearThoughtEN = "…It stopped. I'm alive.";

        // a new survivor wakes after a death
        public const string NewSurvivorJP = "新しい誰かが、路地で目を覚ます。";
        public const string NewSurvivorEN = "Someone new wakes up in the alley.";

        // first night: how to choose
        public const string FirstNightThoughtJP = "あの灯り……あれが、試練か。";
        public const string FirstNightThoughtEN = "That light… that's a trial.";

        // ------------------------------------------------------------------ chapters: one line under each chapter card
        public static readonly string[,] ChapterLines =
        {
            { "", "" },
            { "街の灯りが、一斉に消えた夜。", "The night every light in the city went out at once." },
            { "放送は毎朝、生き残りの数を読み上げる。", "Every morning, the broadcast reads out how many are left." },
            { "生き残るには、何かを差し出さなければならない。", "To stay alive, something has to be given up." },
            { "ひとりでは渡れない夜がある。", "Some nights can't be crossed alone." },
            { "雑音の向こうで、誰かが新宿へ来いと言う。", "Through the static, someone says: come to Shinjuku." },
            { "死んだモールに、まだ人がいた。", "There were still people in the dead mall." },
            { "食べ物が尽きる。銃を持つ者が増える。", "The food is running out. More of them carry guns." },
            { "アーケードが、二つに割れる。", "The Arcade splits in two." },
            { "薬を求めて、秋葉原の夜市へ。", "For medicine: the night market in Akihabara." },
            { "名簿の名前が、ひとつ消えていた。", "A name was missing from the ledger." },
            { "扉が閉じる。数え直しが始まる。", "The doors seal. The recount begins." },
            { "夜明けは、誰のものか。", "Whose dawn is it?" },
        };
    }
}
