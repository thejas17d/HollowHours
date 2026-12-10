using System;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Trials
{
    public enum FuseState : byte { Placed = 0, Carried = 1, Dropped = 2, Inserted = 3 }
    public enum ItemState : byte { Rest = 0, Held = 1, Flying = 2 }

    /// <summary>One of the run's fuses (synced list, 4 entries).</summary>
    public struct FuseNet : INetworkSerializeByMemcpy, IEquatable<FuseNet>
    {
        public short Spot;       // index into CarParkMarkers.Fuses
        public FuseState State;
        public byte Slot;        // panel slot once inserted
        public ulong Carrier;
        public Vector3 Pos;      // dropped position
        public bool Equals(FuseNet o) => Spot == o.Spot && State == o.State && Slot == o.Slot && Carrier == o.Carrier && Pos == o.Pos;
    }

    /// <summary>A throwable can/bottle. Flying: clients integrate Pos + Vel·t + ½g·t² from T0 for Flight seconds, then sit at End.</summary>
    public struct ItemNet : INetworkSerializeByMemcpy, IEquatable<ItemNet>
    {
        public byte Kind;        // 0 can, 1 bottle
        public ItemState State;
        public ulong Holder;
        public Vector3 Pos, Vel, End;
        public double T0;
        public float Flight;
        public bool Equals(ItemNet o) => Kind == o.Kind && State == o.State && Holder == o.Holder && Pos == o.Pos && Vel == o.Vel && End == o.End && T0 == o.T0 && Flight == o.Flight;
    }

    /// <summary>A sounding car alarm.</summary>
    public struct AlarmNet : INetworkSerializeByMemcpy, IEquatable<AlarmNet>
    {
        public short Car;
        public double Until;
        public bool Equals(AlarmNet o) => Car == o.Car && Until == o.Until;
    }
}
