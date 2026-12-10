using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Netcode;

namespace HollowHours.Trials.Ledger
{
    public enum ChatKind : byte
    {
        DebtClaim = 0, Readings = 1, HoldCopy = 2, WhoHasMine = 3, TotalGuess = 4, Trust = 5, Accuse = 6,
        CheckEvidence = 7, Wait = 8, Close = 9, Yes = 10, No = 11, AskWard = 12, AskTicket = 13,
    }

    public enum BoardKind : byte { Chat = 0, Pin = 1, Auth = 2, System = 3, Npc = 4, Clerk = 5 }

    /// <summary>A paper as one reader saw it (sent privately), or as pinned (sent to all).</summary>
    public struct EvidencePayload : INetworkSerializable
    {
        public int Id, Slot, A, B, N;
        public byte Kind, Seal; // Seal: 0 clean, 1 faint, 2 broken rim (forged)
        public bool Flag;
        public FixedString128Bytes TitleJP, TitleEN;
        public FixedString512Bytes JP, EN;

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref Id); s.SerializeValue(ref Slot); s.SerializeValue(ref A); s.SerializeValue(ref B); s.SerializeValue(ref N);
            s.SerializeValue(ref Kind); s.SerializeValue(ref Seal); s.SerializeValue(ref Flag);
            s.SerializeValue(ref TitleJP); s.SerializeValue(ref TitleEN); s.SerializeValue(ref JP); s.SerializeValue(ref EN);
        }
    }

    /// <summary>Settlement / books-closed reveal: the whole deal, made public at the end.</summary>
    public struct RevealPayload : INetworkSerializable
    {
        public int[] Debt, Line, Ward, ReadA, ReadB;
        public bool[] Liar;
        public int[] TFrom, TTo, TDays;
        public bool Opened;
        public int Total;

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            Arr(s, ref Debt); Arr(s, ref Line); Arr(s, ref Ward); Arr(s, ref ReadA); Arr(s, ref ReadB);
            int n = Liar?.Length ?? 0; s.SerializeValue(ref n);
            if (s.IsReader) Liar = new bool[n];
            for (int i = 0; i < n; i++) s.SerializeValue(ref Liar[i]);
            Arr(s, ref TFrom); Arr(s, ref TTo); Arr(s, ref TDays);
            s.SerializeValue(ref Opened); s.SerializeValue(ref Total);
        }

        static void Arr<T>(BufferSerializer<T> s, ref int[] a) where T : IReaderWriter
        {
            int n = a?.Length ?? 0; s.SerializeValue(ref n);
            if (s.IsReader) a = new int[n];
            for (int i = 0; i < n; i++) s.SerializeValue(ref a[i]);
        }
    }

    public struct RosterEntry { public string Name; public bool Npc; public ulong ClientId; public int NpcId; }

    public struct BoardLine
    {
        public BoardKind Kind; public ChatKind Chat; public int Speaker, About, V1, V2;
        public string JP, EN; public float Time;
    }

    /// <summary>
    /// Everything THIS client knows (its own private papers + public board). The UI and the test bot read only this —
    /// never the server's Deal — so the host sees exactly what a remote client sees.
    /// </summary>
    public static class LedgerClient
    {
        public static event Action Changed;
        public static event Action<EvidencePayload> EvidenceOpened;   // a paper this client just read
        public static event Action<BoardLine> BoardAdded;

        public static readonly List<RosterEntry> Roster = new List<RosterEntry>();
        public static int MyIndex = -1;
        public static bool HasPrivate;
        public static int ReadA, ReadB, Ward = -1, WardDebt, WardA, WardB, Total = -1, Round, PrivateVersion;
        public static int MyEntry = -1;
        public static bool MyBell;
        public static readonly Dictionary<int, EvidencePayload> Read = new Dictionary<int, EvidencePayload>();
        public static readonly Dictionary<int, EvidencePayload> Pinned = new Dictionary<int, EvidencePayload>();
        public static readonly Dictionary<int, int> PinnedBy = new Dictionary<int, int>();
        public static readonly Dictionary<int, bool> Authentic = new Dictionary<int, bool>();
        public static readonly List<BoardLine> Board = new List<BoardLine>();
        /// <summary>[speaker] → latest (about, value) debt claim made by that speaker.</summary>
        public static readonly Dictionary<int, (int about, int value)> DebtClaimBy = new Dictionary<int, (int, int)>();
        /// <summary>[speaker] → latest readings claim.</summary>
        public static readonly Dictionary<int, (int a, int b)> ReadingsBy = new Dictionary<int, (int, int)>();
        public static RevealPayload? Reveal;

        public static void Reset()
        {
            Roster.Clear(); MyIndex = -1; HasPrivate = false; ReadA = ReadB = WardDebt = WardA = WardB = Round = 0; Ward = -1; Total = -1;
            MyEntry = -1; MyBell = false; PrivateVersion = 0;
            Read.Clear(); Pinned.Clear(); PinnedBy.Clear(); Authentic.Clear(); Board.Clear(); DebtClaimBy.Clear(); ReadingsBy.Clear();
            Reveal = null;
            Changed?.Invoke();
        }

        public static void Notify() => Changed?.Invoke();

        public static string NameOf(int i) => i >= 0 && i < Roster.Count ? Roster[i].Name : "?";

        public static void SetRoster(string packed, ulong localClient)
        {
            Roster.Clear();
            if (!string.IsNullOrEmpty(packed))
                foreach (var row in packed.Split('\n'))
                {
                    var f = row.Split('\t');
                    if (f.Length < 4) continue;
                    Roster.Add(new RosterEntry { Name = f[0], Npc = f[1] == "1", ClientId = ulong.TryParse(f[2], out var c) ? c : ulong.MaxValue, NpcId = int.TryParse(f[3], out var n) ? n : -1 });
                }
            MyIndex = -1;
            for (int i = 0; i < Roster.Count; i++) if (!Roster[i].Npc && Roster[i].ClientId == localClient) MyIndex = i;
            Changed?.Invoke();
        }

        public static string PackRoster(Deal d) =>
            string.Join("\n", d.P.Select(p => $"{p.Name.Replace('\t', ' ').Replace('\n', ' ')}\t{(p.Npc ? 1 : 0)}\t{(p.Npc ? ulong.MaxValue : p.ClientId)}\t{p.NpcId}"));

        public static void SetPrivate(int self, int a, int b, int ward, int wardDebt, int wardA, int wardB, int total, int round)
        {
            MyIndex = self; ReadA = a; ReadB = b; Ward = ward; WardDebt = wardDebt; WardA = wardA; WardB = wardB; Total = total; Round = round;
            HasPrivate = true; PrivateVersion++;
            Changed?.Invoke();
        }

        public static void AddRead(EvidencePayload e)
        {
            Read[e.Id] = e;
            EvidenceOpened?.Invoke(e);
            Changed?.Invoke();
        }

        public static void AddBoard(BoardLine l)
        {
            Board.Add(l);
            if (Board.Count > 80) Board.RemoveAt(0);
            if (l.Kind == BoardKind.Chat || l.Kind == BoardKind.Npc)
            {
                if (l.Chat == ChatKind.DebtClaim || l.Chat == ChatKind.AskWard) { if (l.About >= 0) DebtClaimBy[l.Speaker] = (l.About, l.V1); }
                else if (l.Chat == ChatKind.Readings || l.Chat == ChatKind.AskTicket) ReadingsBy[l.Speaker] = (l.V1, l.V2);
            }
            BoardAdded?.Invoke(l);
            Changed?.Invoke();
        }

        public static void AddPinned(EvidencePayload e, int by)
        {
            Pinned[e.Id] = e; PinnedBy[e.Id] = by;
            Changed?.Invoke();
        }

        /// <summary>Latest claims about participant p, one per speaker: (speaker, value).</summary>
        public static List<(int speaker, int value)> ClaimsAbout(int p)
        {
            var l = new List<(int, int)>();
            foreach (var kv in DebtClaimBy) if (kv.Value.about == p && kv.Key != p) l.Add((kv.Key, kv.Value.value));
            return l;
        }

        /// <summary>Σ of the agreed claims (all participants have exactly one distinct claimed value), else null.</summary>
        public static int? ClaimSum(out int covered)
        {
            covered = 0; int sum = 0; bool all = true;
            for (int p = 0; p < Roster.Count; p++)
            {
                var vals = ClaimsAbout(p).Select(c => c.value).Distinct().ToList();
                if (vals.Count == 1) { covered++; sum += vals[0]; } else all = false;
            }
            return all && Roster.Count > 0 ? sum : (int?)null;
        }

        public static string Money(int v) => $"{v}万円";
        public static string MoneyEN(int v) => v == 0 ? "¥0" : $"¥{v}0,000";
    }
}
