using System;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Trials.Vending
{
    public enum CanKind : byte { Starter = 0, Correct = 1, Wrong = 2 }
    public enum CanLoc : byte { Tray = 0, Held = 1, Floor = 2, Gone = 3 }

    /// <summary>
    /// One can in the room (synced list; cans are drawn locally from it, they are not NetworkObjects).
    /// Ord: Correct = purchase ordinal 1..N, Starter = clue fragment index. Slot = 0..35 (255 for starters).
    /// Tray cans land at ReadyAt; a wrong can leaks until LeakUntil and then disappears.
    /// </summary>
    public struct VCan : INetworkSerializeByMemcpy, IEquatable<VCan>
    {
        public ushort Id;
        public CanKind Kind;
        public byte Ord;
        public byte Machine;   // 255 = none (starter)
        public byte Slot;      // 255 = none (starter)
        public CanLoc Loc;
        public bool Landed;
        public ulong Holder;
        public Vector3 Pos;
        public float Yaw;
        public double ReadyAt, LeakUntil;
        public ushort Serial;  // per-holder pick-up order (oldest first in the HUD)

        public bool Equals(VCan o) => Id == o.Id && Kind == o.Kind && Ord == o.Ord && Machine == o.Machine && Slot == o.Slot && Loc == o.Loc &&
                                      Landed == o.Landed && Holder == o.Holder && Pos == o.Pos && Yaw == o.Yaw && ReadyAt == o.ReadyAt &&
                                      LeakUntil == o.LeakUntil && Serial == o.Serial;
        public bool IsStarter => Kind == CanKind.Starter;
    }

    /// <summary>A gas cloud from a wrong can (at a machine's take-out flap).</summary>
    public struct VGas : INetworkSerializeByMemcpy, IEquatable<VGas>
    {
        public byte Machine;
        public Vector3 Pos;
        public double Start, End;
        public bool Equals(VGas o) => Machine == o.Machine && Pos == o.Pos && Start == o.Start && End == o.End;
    }
}
