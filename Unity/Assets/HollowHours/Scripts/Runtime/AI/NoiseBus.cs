using System;
using System.Collections.Generic;
using UnityEngine;

namespace HollowHours.AI
{
    /// <summary>What made a noise. Radii come from <see cref="NoiseTuning"/> (CarParkConfig), not from the emitter.</summary>
    public enum NoiseKind : byte
    {
        FootWalk = 0, FootRun = 1, FootSprint = 2, Landing = 3,
        Door = 4, CarAlarm = 5, ThrowImpact = 6, Glass = 7, Shutter = 8, Other = 9,
    }

    /// <summary>One noise as the server heard it. Source = the client that caused it (ulong.MaxValue = world).</summary>
    public struct NoiseEvent
    {
        public int Id;
        public NoiseKind Kind;
        public Vector3 Position;
        public float Radius;
        public double Time;
        public ulong Source;

        public bool IsFootstep => Kind <= NoiseKind.Landing;
        public override string ToString() => $"#{Id} {Kind} r={Radius:0.#} at ({Position.x:0.0},{Position.y:0.0},{Position.z:0.0})" + (Source != NoiseBus.World ? $" src=client{Source}" : "");
    }

    /// <summary>Hearing radii (m) per noise type — spec numbers (docs/trials/CAR_PARK.md). Serializable inside CarParkConfig.</summary>
    [Serializable]
    public class NoiseTuning
    {
        public float walk = 4f;          // walking footsteps (crouch = 0: never sent)
        [Tooltip("Not in the spec (it gives walk 4 / sprint 12): a full-stick run (3.2 m/s) is in between.")]
        public float run = 7f;
        public float sprint = 12f;
        public float landingMin = 5f;    // a hop
        public float landing = 8f;       // a real drop (≥ 1 m)
        public float door = 6f;          // stairwell door / booth
        public float carAlarm = 45f;
        public float throwImpact = 10f;
        public float glass = 8f;         // striking a car window to start an alarm
        public float shutter = 60f;      // the exit shutter rising (loud — the hunter comes)
        [Tooltip("Concrete decks muffle sound: each metre of height difference counts as this many metres of distance.")]
        public float verticalPenalty = 2.5f;
        [Tooltip("How fast a heard noise loses priority (s).")]
        public float memoryHalfLife = 6f;

        public float RadiusFor(NoiseKind k)
        {
            switch (k)
            {
                case NoiseKind.FootWalk: return walk;
                case NoiseKind.FootRun: return run;
                case NoiseKind.FootSprint: return sprint;
                case NoiseKind.Landing: return landing;
                case NoiseKind.Door: return door;
                case NoiseKind.CarAlarm: return carAlarm;
                case NoiseKind.ThrowImpact: return throwImpact;
                case NoiseKind.Glass: return glass;
                case NoiseKind.Shutter: return shutter;
                default: return 6f;
            }
        }
    }

    /// <summary>
    /// Server-side noise bus. Anything on the server (trial, interactions, the per-player noise relay) calls <see cref="Emit"/>;
    /// listeners (hunters) get <see cref="Emitted"/> synchronously and can also query the recent history.
    /// Clients never emit directly: their own footsteps arrive through a rate-limited ServerRpc that the trial validates
    /// against the server-observed speed (see <see cref="PlayerNoiseTracker"/>), so a client can't move silently by lying.
    /// Nothing here is networked; it is pure server state, cleared per trial.
    /// </summary>
    public static class NoiseBus
    {
        public const ulong World = ulong.MaxValue;
        const int Capacity = 96;

        static readonly NoiseEvent[] _ring = new NoiseEvent[Capacity];
        static int _count, _head, _nextId = 1;

        /// <summary>Server clock (seconds) — set by the trial to NetworkManager.ServerTime.</summary>
        public static Func<double> Clock = () => Time.timeAsDouble;
        public static NoiseTuning Tuning = new NoiseTuning();
        /// <summary>Raised on the server for every noise.</summary>
        public static event Action<NoiseEvent> Emitted;
        /// <summary>Log every non-footstep noise (and footsteps if true).</summary>
        public static bool LogFootsteps;
        public static int TotalEmitted { get; private set; }

        public static void Reset()
        {
            _count = 0; _head = 0; TotalEmitted = 0;
            Emitted = null;
        }

        public static NoiseEvent Emit(NoiseKind kind, Vector3 position, ulong source = World, float radiusOverride = -1f)
        {
            var e = new NoiseEvent
            {
                Id = _nextId++, Kind = kind, Position = position,
                Radius = radiusOverride > 0f ? radiusOverride : Tuning.RadiusFor(kind),
                Time = Clock(), Source = source,
            };
            if (e.Radius <= 0f) return e;
            _ring[_head] = e;
            _head = (_head + 1) % Capacity;
            if (_count < Capacity) _count++;
            TotalEmitted++;
            if (LogFootsteps || !e.IsFootstep) Debug.Log($"[HH][noise] t={Time.realtimeSinceStartup:F1} {e}");
            try { Emitted?.Invoke(e); } catch (Exception ex) { Debug.LogException(ex); }
            return e;
        }

        /// <summary>Distance as a listener perceives it: horizontal + a penalty per metre of height (decks muffle sound).</summary>
        public static float EffectiveDistance(Vector3 listener, Vector3 source)
        {
            var d = source - listener;
            float flat = new Vector2(d.x, d.z).magnitude;
            return flat + Mathf.Abs(d.y) * Tuning.verticalPenalty;
        }

        /// <summary>0..1: how loud this noise is at the listener right now (0 = inaudible). Decays with age.</summary>
        public static float Loudness(in NoiseEvent e, Vector3 listener, double now)
        {
            float eff = EffectiveDistance(listener, e.Position);
            if (eff > e.Radius) return 0f;
            float l = 1f - eff / e.Radius;
            float age = (float)(now - e.Time);
            if (age > 0f) l *= Mathf.Pow(0.5f, age / Mathf.Max(0.5f, Tuning.memoryHalfLife));
            return l;
        }

        /// <summary>Copies noises newer than <paramref name="since"/> (newest last).</summary>
        public static void Recent(List<NoiseEvent> into, double since)
        {
            into.Clear();
            for (int i = 0; i < _count; i++)
            {
                int k = (_head - _count + i + Capacity) % Capacity;
                if (_ring[k].Time >= since) into.Add(_ring[k]);
            }
        }
    }
}
