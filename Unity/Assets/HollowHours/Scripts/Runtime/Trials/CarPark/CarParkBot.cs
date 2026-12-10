using System;
using System.Collections;
using System.Collections.Generic;
using HollowHours.AI;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Net;
using HollowHours.Player;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

namespace HollowHours.Trials
{
    /// <summary>
    /// Automated Car Park test driver (-hh-cp-scenario, see CarParkArgs / tools/carpark_smoke.py). Added to the LOCAL player;
    /// drives it through the real input path (InputHub.Simulation → PlayerMotor → owner NetworkTransform) along NavMesh paths,
    /// and uses the interactables exactly like the Interactor would (hold → RPCs). Writes "[HH][cpbot] CHECK name PASS|FAIL"
    /// lines that the smoke script evaluates.
    /// </summary>
    public class CarParkBot : MonoBehaviour
    {
        enum Gait { Walk, Run, Sprint, Crouch }

        CarParkTrial _trial;
        PlayerNetSync _me;
        PlayerVitals _vit;
        PlayerMotor _motor;
        SimulatedInput _sim;
        string _scn;
        bool _done;
        readonly List<string> _hunterLog = new List<string>();
        NavMeshPath _path; // created in Start (Unity forbids it in field initializers)

        void Log(string m) => NetLog.Event("cpbot", $"client{(_me != null ? _me.OwnerClientId : 0)} {m}");
        void Check(string name, bool ok, string detail) => Log($"CHECK {name} {(ok ? "PASS" : "FAIL")} {detail}");

        IEnumerator Start()
        {
            _path = new NavMeshPath();
            _me = GetComponent<PlayerNetSync>();
            _vit = GetComponent<PlayerVitals>();
            _motor = GetComponent<PlayerMotor>();
            _scn = CarParkArgs.Scenario;
            _sim = new SimulatedInput();
            InputHub.Simulation = _sim;
            HunterAI.StateChanged += OnHunterState;
            float w = 0;
            while ((_trial = TrialController.Active as CarParkTrial) == null && w < 10f) { w += Time.deltaTime; yield return null; }
            if (_trial == null) { Log("no CarParkTrial — quitting"); Quit(3); yield break; }
            StartCoroutine(WatchResult());
            Log($"start scenario={_scn} slot={_me.Slot.Value} players={PlayerNetSync.All.Count} pos={transform.position} motor={_motor != null}");
            while (_trial.PhaseP == CarParkTrial.P.Intro) yield return null;
            yield return new WaitForSeconds(0.5f);
            switch (_scn)
            {
                case "sprint": yield return Sprint(); break;
                case "crouch": yield return Crouch(); break;
                case "alarm": yield return AlarmLure(); break;
                case "throw": yield return ThrowLure(); break;
                case "fuses": yield return FuseRun(-1); break;
                case "coop":
                case "coopsafe": yield return FuseRun(_me.Slot.Value % 2); break;
                case "downrevive": yield return DownRevive(); break;
                default: Log("unknown scenario"); break;
            }
            Move(Vector3.zero, Gait.Walk);
            Log("script finished; waiting for the result");
        }

        void OnDestroy()
        {
            HunterAI.StateChanged -= OnHunterState;
            if (InputHub.Simulation == _sim) InputHub.Simulation = null;
        }

        void OnHunterState(HunterAI h, HunterState a, HunterState b, string why) => _hunterLog.Add($"{b}");

        HunterAI Hunter0
        {
            get
            {
                foreach (var h in HunterAI.All) if (h != null && h.Active && h.Index == 0) return h;
                return null;
            }
        }

        bool HunterWas(params HunterState[] s)
        {
            foreach (var e in _hunterLog) foreach (var x in s) if (e == x.ToString()) return true;
            return false;
        }

        // ================================================================== scenarios
        /// <summary>Sprint past the hunter's back: it must hear, turn, chase and down us. Then we bleed out → everyone lost (fail path).</summary>
        IEnumerator Sprint()
        {
            var h = Hunter0;
            var hp = h != null ? h.transform.position : new Vector3(-12.3f, 6, 6);
            _hunterLog.Clear();
            Log($"sprinting toward the hunter's back (hunter at {hp})");
            yield return GoTo(hp + new Vector3(0, 0, 7f), Gait.Sprint, 0.8f, 20f);
            // keep running laps away from it until downed
            var flee = new[] { new Vector3(-12.3f, 6, 26.5f), new Vector3(0, 6, 26.5f), new Vector3(12.3f, 6, 26.5f), new Vector3(12.3f, 6, 13.5f) };
            float t0 = Time.time;
            for (int i = 0; _vit.IsAlive && Time.time - t0 < 45f; i++)
                yield return GoTo(flee[i % flee.Length], Gait.Sprint, 1f, 12f, () => !_vit.IsAlive);
            Move(Vector3.zero, Gait.Walk);
            Check("sprint_heard", HunterWas(HunterState.React, HunterState.Suspicious, HunterState.LockOn), $"hunter states: {string.Join(">", _hunterLog)}");
            Check("sprint_chased", HunterWas(HunterState.Chase), "");
            Check("sprint_downed", _vit.State == VitalState.Downed || _vit.State == VitalState.Dead, $"state={_vit.State} cause='{_vit.Cause}' after {Time.time - t0:0.0}s");
            float w = 0;
            while (h != null && h.State != HunterState.Patrol && w < 15f) { w += Time.deltaTime; yield return null; }
            Check("hunter_disengaged", HunterWas(HunterState.Disengage) && h != null && h.State == HunterState.Patrol, $"moved on after {w:0.0}s; states {string.Join(">", _hunterLog)}");
        }

        /// <summary>Crouch-walk to 4 m behind the hunter, wait, crouch away: it must never hear or see us.</summary>
        IEnumerator Crouch()
        {
            var h = Hunter0;
            var hp = h != null ? h.transform.position : new Vector3(-12.3f, 6, 6);
            _hunterLog.Clear();
            Log("crouch-walking up behind the hunter");
            yield return GoTo(hp + new Vector3(0, 0, 4f), Gait.Crouch, 0.5f, 40f);
            Log($"behind the hunter: {Vector3.Distance(transform.position, hp):0.0} m; waiting 12 s");
            float t = 0; while (t < 12f) { t += Time.deltaTime; Move(Vector3.zero, Gait.Crouch); yield return null; }
            yield return GoTo(new Vector3(-12.3f, 6, 22f), Gait.Crouch, 0.8f, 30f);
            bool quiet = !HunterWas(HunterState.React, HunterState.Investigate, HunterState.Suspicious, HunterState.LockOn, HunterState.Chase);
            Check("crouch_unnoticed", quiet && _vit.IsAlive, $"hunter states: [{string.Join(">", _hunterLog)}] alive={_vit.IsAlive} aw={(h != null ? h.AwarenessOf(_me.OwnerClientId) : 0):0.00}");
            Check("crouch_steps_silent", NoiseBus.TotalEmitted == 0 || !HunterWas(HunterState.React), $"noises on the bus: {NoiseBus.TotalEmitted}");
        }

        /// <summary>Set off a car alarm two decks above the hunter: it must come up the ramps to the car.</summary>
        IEnumerator AlarmLure()
        {
            var h = Hunter0;
            var m = _trial.Markers;
            CarParkMarkers.Car best = null; float bd = float.MaxValue;
            foreach (var c in m.Cars)
            {
                if (c.Alarm == null || _trial.LevelOf(c.Root.position) != _trial.LevelOf(transform.position)) continue;
                float d = h != null ? NoiseBus.EffectiveDistance(h.transform.position, c.Alarm.position) : 0f;
                if (d > 40f) continue;
                float mine = Vector3.Distance(transform.position, c.Root.position);
                if (mine < bd) { bd = mine; best = c; }
            }
            if (best == null) { Check("alarm_car_found", false, "no alarm car within 40 m (effective) of the hunter"); yield break; }
            Log($"going to {best.Root.name} (effective {NoiseBus.EffectiveDistance(h.transform.position, best.Alarm.position):0} m from the hunter)");
            yield return GoTo(SideOf(best), Gait.Walk, 0.4f, 60f);
            var it = best.Alarm.GetComponent<CarParkInteractable>();
            _hunterLog.Clear();
            if (it == null || !it.CanInteract(gameObject)) { Check("alarm_triggered", false, "car interactable missing / unusable"); yield break; }
            yield return Hold(it, it.HoldSeconds + 0.1f);
            yield return new WaitForSeconds(0.5f);
            Check("alarm_triggered", _trial.AlarmActive(best.Index), best.Root.name);
            // sneak away to the patrol point on this deck farthest from the hunter (it comes up the ramps toward the car)
            bool lured = false; NoiseKind luredBy = NoiseKind.Other;
            void Watch() { if (!lured && h != null && h.State == HunterState.React) { lured = true; luredBy = h.LeadKind; } }
            Vector3 hideAt = transform.position;
            if (m.Patrol.TryGetValue(_trial.LevelOf(transform.position), out var ring) && h != null)
            {
                float far = -1f;
                foreach (var pt in ring)
                {
                    float d = Vector3.Distance(pt.position, h.transform.position) + 0.5f * Vector3.Distance(pt.position, best.Root.position);
                    if (d > far) { far = d; hideAt = pt.position; }
                }
            }
            Log($"alarm running; hiding at {hideAt}");
            float t = 0; bool reached = false;
            var go = StartCoroutine(GoTo(hideAt, Gait.Crouch, 1f, 40f));
            while (t < 60f && !reached)
            {
                t += Time.deltaTime;
                Watch();
                if (h != null && NoiseBus.EffectiveDistance(h.transform.position, best.Root.position) < 5f) reached = true;
                if (!_vit.IsAlive) { Log("caught while hiding"); break; }
                yield return null;
            }
            StopCoroutine(go);
            Move(Vector3.zero, Gait.Crouch);
            Check("alarm_lured", lured && luredBy == NoiseKind.CarAlarm, $"states: {string.Join(">", _hunterLog)} lead={luredBy}");
            Check("alarm_hunter_arrived", reached, $"hunter at {(h != null ? h.transform.position : Vector3.zero)} reached the car after {t:0.0}s (unsticks={h?.Unsticks}) myState={_vit.State}");
        }

        /// <summary>Pick up a can, sneak behind the hunter and throw past it: it must investigate the impact.</summary>
        IEnumerator ThrowLure()
        {
            var h = Hunter0;
            int best = -1; float bd = float.MaxValue;
            for (int i = 0; i < _trial.ItemCount; i++)
            {
                var it = _trial.Item(i);
                if (it.State != ItemState.Rest || _trial.LevelOf(it.Pos) != _trial.LevelOf(transform.position) || it.Pos.z < -6f) continue;
                float d = Vector3.Distance(it.Pos, transform.position);
                if (d < bd) { bd = d; best = i; }
            }
            if (best < 0) { Check("throw_item_found", false, "no throwable on this deck north of the hunter"); yield break; }
            Log($"fetching item {best} at {_trial.Item(best).Pos}");
            yield return GoTo(_trial.Item(best).Pos, Gait.Crouch, 0.6f, 60f);
            CarParkInteractable pick = null;
            foreach (var c in FindObjectsByType<CarParkInteractable>(FindObjectsInactive.Exclude)) if (c.kind == CarParkTrial.Kind.Item && c.index == best) pick = c;
            if (pick == null || !pick.CanInteract(gameObject)) { Check("throw_pickup", false, "can't use the item"); yield break; }
            pick.Interact(gameObject);
            float w = 0; while (_trial.HeldItem(_me.OwnerClientId) < 0 && w < 3f) { w += Time.deltaTime; yield return null; }
            Check("throw_pickup", _trial.HeldItem(_me.OwnerClientId) >= 0, $"item {best}");
            var hp = h.transform.position;
            yield return GoTo(hp + new Vector3(0, 0, 9.5f), Gait.Crouch, 0.6f, 60f);
            _hunterLog.Clear();
            Log($"throwing past the hunter from {transform.position} (hunter {hp}, state {h.State})");
            _trial.LocalThrow(new Vector3(0, 0.15f, -1f));
            float t = 0;
            while (t < 25f && !(HunterWas(HunterState.Investigate) && h.LeadKind == NoiseKind.ThrowImpact)) { t += Time.deltaTime; yield return null; }
            Check("throw_lured", HunterWas(HunterState.React) && h.LeadKind == NoiseKind.ThrowImpact, $"states: {string.Join(">", _hunterLog)} lead={h.LeadKind} at {h.LeadPosition}");
            Check("throw_not_seen", _vit.IsAlive && !HunterWas(HunterState.Chase), $"alive={_vit.IsAlive}");
            yield return GoTo(new Vector3(12.3f, 6, 20f), Gait.Crouch, 1f, 30f);
        }

        /// <summary>Collect fuses (all, or every other one when <paramref name="parity"/> ≥ 0), insert them, wait for the shutter, get out.</summary>
        IEnumerator FuseRun(int parity)
        {
            var m = _trial.Markers;
            var panel = m.Panel;
            Vector3 panelSpot = Spot(panel.position + panel.forward * 0.9f);
            float t0 = Time.time;
            while (_trial.Inserted < _trial.FuseCount && Time.time - t0 < 600f)
            {
                yield return MaybeRevive();
                if (!_vit.IsAlive) { yield return null; continue; }
                int carry = _trial.CarriedBy(_me.OwnerClientId);
                int next = NextFuse(parity);
                if (carry > 0 && (carry >= _trial.C.maxCarry || next < 0))
                {
                    Log($"delivering {carry} fuse(s)");
                    yield return GoTo(panelSpot, GaitFor(), 0.5f, 150f, Danger);
                    var it = panel.GetComponent<CarParkInteractable>();
                    for (int k = 0; k < 4 && _trial.CarriedBy(_me.OwnerClientId) > 0 && it != null; k++)
                    {
                        if (!it.CanInteract(gameObject)) break;
                        yield return Hold(it, _trial.C.insertHoldSeconds + 0.1f);
                        yield return new WaitForSeconds(0.4f);
                    }
                    Log($"panel {_trial.Inserted}/{_trial.FuseCount}");
                    continue;
                }
                if (next < 0) { if (parity >= 0) { parity = -1; continue; } yield return new WaitForSeconds(0.5f); continue; }
                var target = _trial.FuseWorld(next);
                Log($"going for fuse {next} at {target} ({m.FuseNames[_trial.Fuse(next).Spot]})");
                yield return GoTo(Spot(target), GaitFor(), 0.5f, 150f, Danger);
                CarParkInteractable fz = null;
                foreach (var c in FindObjectsByType<CarParkInteractable>(FindObjectsInactive.Exclude)) if (c.kind == CarParkTrial.Kind.Fuse && c.index == next) fz = c;
                if (fz != null && fz.CanInteract(gameObject)) yield return Hold(fz, _trial.C.pickupHoldSeconds + 0.1f);
                yield return new WaitForSeconds(0.4f);
                if (_trial.Fuse(next).State != FuseState.Carried) Log($"fuse {next} not picked ({_trial.Fuse(next).State}, {Vector3.Distance(transform.position, target):0.0} m)");
            }
            Check("fuses_delivered", _trial.Inserted >= _trial.FuseCount, $"{_trial.Inserted}/{_trial.FuseCount} in {Time.time - t0:0}s");
            float w = 0; while (_trial.PhaseP < CarParkTrial.P.Opening && w < 30f) { w += Time.deltaTime; yield return null; }
            Check("shutter_opening", _trial.PhaseP >= CarParkTrial.P.Opening, $"phase={_trial.PhaseP}");
            var sh = m.Shutter.position;
            yield return GoTo(Spot(new Vector3(sh.x, 0, sh.z + 3f)), GaitFor(), 0.6f, 120f, Danger);
            w = 0; while (_trial.PhaseP == CarParkTrial.P.Opening && w < 12f) { w += Time.deltaTime; yield return null; }
            // walk straight out (the apron is off the NavMesh)
            for (float k = 0; k < 6f && !_trial.IsOutside(transform.position); k += Time.deltaTime) { Move(Vector3.back * 3f, Gait.Run); yield return null; }
            Move(Vector3.zero, Gait.Walk);
            Check("escaped", _trial.IsOutside(transform.position), $"z={transform.position.z:0.0} shutterZ={_trial.ShutterZ:0.0}");
        }

        int NextFuse(int parity)
        {
            int best = -1; float bd = float.MaxValue;
            for (int i = 0; i < _trial.FuseCount; i++)
            {
                var f = _trial.Fuse(i);
                if (f.State != FuseState.Placed && f.State != FuseState.Dropped) continue;
                if (parity >= 0 && i % 2 != parity) continue;
                float d = NoiseBus.EffectiveDistance(transform.position, _trial.FuseWorld(i));
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }

        /// <summary>Coop: crouch when a hunter is near and calm, sprint while one is chasing close by.</summary>
        Gait GaitFor()
        {
            foreach (var h in HunterAI.All)
            {
                if (h == null || !h.Active) continue;
                float d = NoiseBus.EffectiveDistance(h.transform.position, transform.position);
                if (h.State == HunterState.Chase && d < 16f) return Gait.Sprint;
                if (d < 14f) return Gait.Crouch;
            }
            return Gait.Run;
        }

        bool Danger() => !_vit.IsAlive || TeammateNeedsMe() != null;

        PlayerNetSync TeammateNeedsMe()
        {
            if (!_vit.IsAlive) return null;
            foreach (var p in PlayerNetSync.All)
            {
                if (p == null || p == _me || p.Vitals == null || p.Vitals.State != VitalState.Downed || p.Vitals.BeingRevived) continue;
                if (Vector3.Distance(p.transform.position, transform.position) > 40f) continue;
                bool hunterNear = false;
                foreach (var h in HunterAI.All) if (h != null && h.Active && Vector3.Distance(h.transform.position, p.transform.position) < 8f) hunterNear = true;
                if (!hunterNear) return p;
            }
            return null;
        }

        IEnumerator MaybeRevive()
        {
            var p = TeammateNeedsMe();
            if (p == null) yield break;
            Log($"reviving client{p.OwnerClientId}");
            yield return GoTo(p.transform.position, Gait.Crouch, 0.9f, 40f, () => !_vit.IsAlive || p.Vitals.State != VitalState.Downed);
            var ri = p.GetComponent<ReviveInteractable>();
            if (ri != null && ri.CanInteract(gameObject)) yield return Hold(ri, ri.HoldSeconds + 0.1f);
            yield return new WaitForSeconds(0.5f);
            Log($"revive attempt done: client{p.OwnerClientId} state={p.Vitals.State}");
        }

        /// <summary>Two players: slot 1 sprints into the hunter and is downed; slot 0 waits for it to move on, sneaks in and revives.</summary>
        IEnumerator DownRevive()
        {
            var h = Hunter0;
            if (_me.Slot.Value == 1 || (NetworkManager.Singleton != null && !NetworkManager.Singleton.IsHost))
            {
                var hp = h != null ? h.transform.position : new Vector3(-12.3f, 6, 8);
                yield return GoTo(hp + new Vector3(0, 0, 6f), Gait.Sprint, 0.8f, 20f);
                var flee = new[] { new Vector3(-12.3f, 6, 26.5f), new Vector3(0, 6, 26.5f) };
                float t0 = Time.time;
                for (int i = 0; _vit.IsAlive && Time.time - t0 < 40f; i++) yield return GoTo(flee[i % 2], Gait.Sprint, 1f, 12f, () => !_vit.IsAlive);
                Move(Vector3.zero, Gait.Walk);
                Check("bait_downed", _vit.State == VitalState.Downed, $"state={_vit.State} cause='{_vit.Cause}'");
                float w = 0; while (_vit.State == VitalState.Downed && w < 40f) { w += Time.deltaTime; yield return null; }
                Check("bait_revived", _vit.IsAlive && _vit.ReviveUsed, $"state={_vit.State} reviveUsed={_vit.ReviveUsed}");
                yield break;
            }
            // reviver (host)
            Move(Vector3.zero, Gait.Crouch);
            PlayerNetSync other = null; float t = 0;
            while (t < 60f) { t += Time.deltaTime; foreach (var p in PlayerNetSync.All) if (p != _me && p.Vitals.State == VitalState.Downed) other = p; if (other != null) break; Move(Vector3.zero, Gait.Crouch); yield return null; }
            if (other == null) { Check("revive_done", false, "teammate never went down"); yield break; }
            double downAt = Time.time;
            Log("teammate down — waiting for the hunter to move on");
            t = 0;
            while (t < 20f && (h.State == HunterState.Disengage || h.State == HunterState.Strike || Time.time - downAt < 7f)) { t += Time.deltaTime; Move(Vector3.zero, Gait.Crouch); yield return null; }
            Check("hunter_left_downed", HunterWas(HunterState.Disengage) && h.State != HunterState.Disengage, $"after {Time.time - downAt:0.0}s, hunter {h.State} {Vector3.Distance(h.transform.position, other.transform.position):0.0} m from the downed player");
            yield return GoTo(other.transform.position, Gait.Crouch, 0.9f, 40f);
            var ri = other.GetComponent<ReviveInteractable>();
            if (ri != null && ri.CanInteract(gameObject)) yield return Hold(ri, ri.HoldSeconds + 0.1f);
            yield return new WaitForSeconds(1f);
            Check("revive_done", other.Vitals.IsAlive, $"teammate state={other.Vitals.State}; me={_vit.State}");
        }

        // ================================================================== building blocks
        Vector3 SideOf(CarParkMarkers.Car c)
        {
            var b = c.LocalBox;
            foreach (float side in new[] { 1f, -1f })
            {
                var p = c.Root.TransformPoint(new Vector3(b.center.x + side * (b.extents.x + 0.6f), 0.1f, b.center.z + b.extents.z * 0.2f));
                if (NavSnap.Sample(p, out var hit, 0.6f)) return hit.position;
            }
            return Spot(c.Alarm.position);
        }

        static Vector3 Spot(Vector3 p)
        {
            if (NavSnap.Sample(p, out var hit, 2.5f)) return hit.position;
            return p;
        }

        IEnumerator Hold(IInteractable it, float seconds)
        {
            it.OnHold(gameObject, true);
            float t = 0;
            while (t < seconds)
            {
                Move(Vector3.zero, Gait.Walk);
                if (!it.CanInteract(gameObject) || !_vit.IsAlive) { it.OnHold(gameObject, false); yield break; }
                t += Time.deltaTime;
                yield return null;
            }
            it.Interact(gameObject);
            it.OnHold(gameObject, false);
        }

        IEnumerator GoTo(Vector3 goal, Gait gait, float stop, float timeout, Func<bool> abort = null)
        {
            float t = 0, repath = 0, stuckT = 0;
            var corners = new List<Vector3>();
            int ci = 0;
            Vector3 lastCheck = transform.position;
            bool gaitAuto = false;
            while (t < timeout)
            {
                if (abort != null && abort()) break;
                if (!_vit.IsAliveOrDowned) break;
                var p = transform.position;
                var dg = goal - p;
                if (new Vector2(dg.x, dg.z).magnitude < stop && Mathf.Abs(dg.y) < 1.6f) break;
                repath -= Time.deltaTime;
                if (repath <= 0f)
                {
                    repath = 2.5f;
                    corners.Clear(); ci = 0;
                    if (NavSnap.Sample(p, out var a, 2f) && NavSnap.Sample(goal, out var b, 3f)
                        && NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, _path) && _path.status != NavMeshPathStatus.PathInvalid)
                    {
                        for (int i = 1; i < _path.corners.Length; i++) corners.Add(_path.corners[i]);
                    }
                    corners.Add(goal);
                }
                while (ci < corners.Count - 1)
                {
                    var dc = corners[ci] - p;
                    if (new Vector2(dc.x, dc.z).magnitude < 0.45f) ci++; else break;
                }
                var tgt = corners[Mathf.Min(ci, corners.Count - 1)];
                var dir = tgt - p; dir.y = 0;
                var g = gait;
                if (_scn == "coop" && !gaitAuto) g = GaitFor();
                Move(dir.sqrMagnitude > 1e-4f ? dir.normalized : Vector3.zero, g);
                stuckT += Time.deltaTime;
                if (stuckT >= 1.5f)
                {
                    if ((p - lastCheck).magnitude < 0.15f && _vit.IsAlive) { repath = 0f; Move(Quaternion.Euler(0, 90, 0) * dir.normalized, Gait.Walk); }
                    stuckT = 0; lastCheck = p;
                }
                t += Time.deltaTime;
                yield return null;
            }
            Move(Vector3.zero, gait);
        }

        /// <summary>Drive the real input: stick relative to the motor's view yaw, sprint/crouch on the hub.</summary>
        void Move(Vector3 worldDir, Gait g)
        {
            var hub = InputHub.Instance;
            if (hub != null) hub.Crouch = g == Gait.Crouch && worldDir.sqrMagnitude >= 0f && _vit.IsAlive;
            Vector2 m = Vector2.zero;
            if (worldDir.sqrMagnitude > 1e-4f)
            {
                float yaw = _motor != null ? _motor.ViewYaw : 0f;
                var local = Quaternion.Inverse(Quaternion.Euler(0f, yaw, 0f)) * worldDir.normalized;
                float mag = g == Gait.Walk ? 0.5f : 1f;
                m = new Vector2(local.x, local.z) * mag;
            }
            _sim.Move = m;
            _sim.Sprint = g == Gait.Sprint && m.sqrMagnitude > 0.01f;
        }

        IEnumerator WatchResult()
        {
            while (_trial != null && !_trial.Finished) yield return null;
            if (_trial == null) yield break;
            _done = true;
            var h = Hunter0;
            Log($"RESULT {_trial.State} elapsed={TrialController.Clock(_trial.Elapsed)} myState={_vit.State} reviveUsed={_vit.ReviveUsed} inserted={_trial.Inserted}/{_trial.FuseCount} escaped={_trial.Escaped} " +
                $"hunter: downs={h?.Downs} strikes={h?.Strikes} misses={h?.Misses} unsticks={h?.Unsticks} heard={h?.NoisesHeard} noises={NoiseBus.TotalEmitted}");
            var tr = PlayerNoiseTracker.Get(_me.OwnerClientId);
            if (tr != null) Log($"noise reports: sent={GetComponent<NoiseReporter>()?.Sent} accepted={tr.Reports} dropped={tr.Dropped} floorSteps={tr.FloorSteps}");
            yield return new WaitForSeconds(NetworkManager.Singleton != null && NetworkManager.Singleton.IsHost ? 6f : 4f);
            Quit(_trial.State == TrialController.TrialState.Cleared ? 0 : 2);
        }

        void Quit(int code)
        {
            Log($"quitting (code {code})");
            Application.Quit(code);
        }
    }
}
