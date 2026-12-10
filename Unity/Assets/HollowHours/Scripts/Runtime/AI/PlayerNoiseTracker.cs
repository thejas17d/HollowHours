using System.Collections.Generic;
using HollowHours.Game;
using UnityEngine;

namespace HollowHours.AI
{
    /// <summary>
    /// Server: what the AI knows about each player's movement noise and stance.
    ///
    /// Owners report their own footsteps / landings / crouch through a ServerRpc (see NoiseReporter + the trial's relay):
    /// that is precise (real stride timing, landing impact, crouch). The server does NOT trust it blindly:
    ///  * the noise position is always the server's copy of the player, never a client-sent point;
    ///  * a report can only make a step LOUDER than what the server-observed speed implies, never quieter;
    ///  * if a moving player stops reporting (cheat, placeholder motor, packet loss) the server emits "floor" steps itself
    ///    from the observed speed, so silence can't be bought by not sending;
    ///  * "crouching" only counts while the observed speed fits a crouch (≤ 1.7 m/s);
    ///  * per-client token bucket (6 burst, 5/s) — normal clients send ≤ 3.5/s (the reporter batches to 0.3 s).
    /// Bandwidth: one RPC is 2 bytes of payload; silent (crouch) steps are never sent; stance only on change.
    /// </summary>
    public static class PlayerNoiseTracker
    {
        public class Info
        {
            public ulong Client;
            public PlayerVitals Vitals;
            public Vector3 LastPos;
            public float Speed;          // smoothed planar m/s (server view)
            public float VSpeed;
            public bool ReportedCrouch;
            public double LastReport = -10, LastFloor = -10;
            public NoiseKind LastReportKind;
            public float Tokens = 6f;
            public bool Init;
            public int Reports, Dropped, FloorSteps;
        }

        public const float SprintFloor = 4.4f, RunFloor = 2.4f, WalkFloor = 1.25f, CrouchMaxSpeed = 1.7f;
        static readonly Dictionary<ulong, Info> _info = new Dictionary<ulong, Info>();
        static readonly List<ulong> _gone = new List<ulong>();

        public static void Reset() => _info.Clear();

        public static Info Get(ulong client) => _info.TryGetValue(client, out var i) ? i : null;
        public static float Speed(ulong client) => Get(client)?.Speed ?? 0f;
        public static bool IsCrouching(ulong client)
        {
            var i = Get(client);
            return i != null && i.ReportedCrouch && i.Speed <= CrouchMaxSpeed;
        }

        /// <summary>Server, every frame.</summary>
        public static void ServerTick(float dt, double now)
        {
            if (dt <= 0f) return;
            foreach (var v in PlayerVitals.All)
            {
                if (v == null) continue;
                ulong id = v.OwnerClientId;
                if (!_info.TryGetValue(id, out var i)) { i = new Info { Client = id, Vitals = v }; _info[id] = i; }
                i.Vitals = v;
                var p = v.transform.position;
                if (!i.Init) { i.LastPos = p; i.Init = true; continue; }
                var d = p - i.LastPos; i.LastPos = p;
                if (d.sqrMagnitude > 64f) continue; // teleport / respawn
                float planar = new Vector2(d.x, d.z).magnitude / dt;
                float k = 1f - Mathf.Exp(-dt / 0.22f);
                i.Speed = Mathf.Lerp(i.Speed, planar, k);
                i.VSpeed = Mathf.Lerp(i.VSpeed, d.y / dt, k);
                i.Tokens = Mathf.Min(6f, i.Tokens + 5f * dt);

                // floor steps: moving but not reporting (or reporting too quietly)
                if (!v.IsAlive) continue;
                NoiseKind implied; float gap;
                if (i.Speed > SprintFloor) { implied = NoiseKind.FootSprint; gap = 0.6f; }
                else if (i.Speed > RunFloor) { implied = NoiseKind.FootRun; gap = 0.8f; }
                else if (i.Speed > WalkFloor && !IsCrouching(id)) { implied = NoiseKind.FootWalk; gap = 1.1f; }
                else continue;
                if (Mathf.Abs(i.VSpeed) > 3f) continue; // airborne / falling: the landing report covers it
                bool covered = now - i.LastReport < gap + 0.3f && i.LastReportKind >= implied;
                if (covered || now - i.LastFloor < gap) continue;
                i.LastFloor = now; i.FloorSteps++;
                NoiseBus.Emit(implied, p, id);
            }
            _gone.Clear();
            foreach (var kv in _info) if (kv.Value.Vitals == null) _gone.Add(kv.Key);
            foreach (var g in _gone) _info.Remove(g);
        }

        /// <summary>Server: a client's footstep/landing report (already authenticated by the RPC sender id).</summary>
        /// <param name="level">footstep: 0 walk,1 run,2 sprint; landing: impact 0..255</param>
        public static void OnReport(ulong client, bool landing, byte level, double now)
        {
            var v = PlayerVitals.ForClient(client);
            if (v == null || !v.IsAlive) return;
            if (!_info.TryGetValue(client, out var i)) { i = new Info { Client = client, Vitals = v, LastPos = v.transform.position, Init = true }; _info[client] = i; }
            if (i.Tokens < 1f) { i.Dropped++; return; }
            i.Tokens -= 1f; i.Reports++;
            var p = v.transform.position;
            var tun = NoiseBus.Tuning;
            if (landing)
            {
                float r = Mathf.Lerp(tun.landingMin, tun.landing, level / 255f);
                i.LastReport = now; i.LastReportKind = NoiseKind.Landing;
                NoiseBus.Emit(NoiseKind.Landing, p, client, r);
                return;
            }
            var claimed = (NoiseKind)Mathf.Clamp(level, 0, 2);
            // never quieter than what the server sees
            var implied = i.Speed > SprintFloor ? NoiseKind.FootSprint : i.Speed > RunFloor ? NoiseKind.FootRun : NoiseKind.FootWalk;
            var kind = claimed > implied ? claimed : implied;
            i.LastReport = now; i.LastReportKind = kind;
            NoiseBus.Emit(kind, p, client);
        }

        public static void OnStance(ulong client, bool crouch)
        {
            var v = PlayerVitals.ForClient(client);
            if (v == null) return;
            if (!_info.TryGetValue(client, out var i)) { i = new Info { Client = client, Vitals = v, LastPos = v.transform.position, Init = true }; _info[client] = i; }
            if (i.Tokens < 0.5f) { i.Dropped++; return; }
            i.Tokens -= 0.5f;
            i.ReportedCrouch = crouch;
        }
    }
}
