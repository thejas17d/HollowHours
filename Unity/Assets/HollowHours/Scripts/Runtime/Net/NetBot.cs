using System.Collections;
using HollowHours.Core;
using HollowHours.Game;
using HollowHours.Loop;
using HollowHours.Trials;
using Unity.Netcode;
using UnityEngine;

namespace HollowHours.Net
{
    /// <summary>
    /// Automated test driver (-hh-bot). Added to the LOCAL player only; drives it through the real client paths
    /// (owner-authoritative movement, IInteractable calls → RPCs), so a headless host + client run exercises
    /// connect, spawn, down/revive, detach and clear/fail exactly like players would.
    /// Scenarios (-hh-scenario): full (slot 1 gets downed by sparks, slot 0 revives; both brake together),
    /// death (slot 1 stays in car 6 and is left behind → Shade + ping; slot 0 finishes solo).
    /// </summary>
    public class NetBot : MonoBehaviour
    {
        PlayerNetSync _me;
        PlayerVitals _vit;
        CharacterController _cc;
        DevMotor _dev;
        LastTrainTrial _trial;
        string _scn;
        bool _done;

        const float Walk = 3.2f, Sprint = 5.2f;

        IEnumerator Start()
        {
            _me = GetComponent<PlayerNetSync>();
            _vit = GetComponent<PlayerVitals>();
            _cc = GetComponent<CharacterController>();
            _dev = GetComponent<DevMotor>();
            SetupSimulation();
            _scn = NetLaunchArgs.Scenario;
            yield return new WaitForSeconds(1f);
            Log($"start slot={_me.Slot.Value} scenario={_scn} playerApi={_me.Link.UsesPlayerApi}");
            float wait = 0;
            while ((_trial = TrialController.Active as LastTrainTrial) == null && wait < 6f) { wait += Time.deltaTime; yield return null; }
            var loop = Campaign.Instance;
            if (_trial == null && loop != null && (loop.InHubLoop || NetLaunchArgs.Loop) && SceneFlow.IsHub(gameObject.scene.name)) { yield return HubRun(loop); yield break; }
            if (_trial == null) { yield return FreeRoam(); yield break; }
            StartCoroutine(WatchResult());
            int players = PlayerNetSync.All.Count;
            if (players <= 1) yield return SoloRun();
            else if (_me.Slot.Value == 0) yield return LeadRun();
            else if (_me.Slot.Value == 1) yield return HelperRun();
            else yield return Idle();
        }

        // ================================================================== loop (hub)
        static int s_dawnsSeen;
        static int s_lastDawnDay = -1;

        /// <summary>The hub during the campaign: host ends the day, everyone votes (-hh-vote first|dawn|&lt;trialId&gt;),
        /// the host begins again when everyone is lost. Quits after -hh-nights nights (= that many more dawns).</summary>
        IEnumerator HubRun(Campaign c)
        {
            Log($"hub: loop running (phase {c.P}, day {c.Day.Value}, grace {Grace.Days})");
            bool voted = false, skipped = false, begun = false, prologueDone = false;
            var nm = NetworkManager.Singleton;
            float t = 0;
            while (t < 600f)
            {
                t += Time.deltaTime;
                if (c == null || !c.IsSpawned) yield break;
                var p = c.P;
                if (p == LoopPhase.Prologue && !prologueDone)
                {
                    prologueDone = true;
                    yield return PrologueRun(c);
                    continue;
                }
                // count each new day once, even if this bot only woke up after the Dawn card (slow client scene load)
                if (p != LoopPhase.Idle && c.Day.Value > 0 && c.Day.Value != s_lastDawnDay)
                {
                    s_lastDawnDay = c.Day.Value; s_dawnsSeen++;
                    yield return new WaitForSeconds(0.5f);
                    Log($"dawn #{s_dawnsSeen} day={c.Day.Value} grace={Grace.Days} awaitingNewSurvivor={SaveSystem.Data.awaitingNewSurvivor} state={_vit.State}");
                    if (s_dawnsSeen >= NetLaunchArgs.Nights + 1)
                    {
                        Log($"LOOP RESULT nights={NetLaunchArgs.Nights} day={c.Day.Value} grace={Grace.Days} seals={Seals.Count} lost={SaveSystem.Data.survivorsLost}");
                        // story runs: stay for the dawn broadcast and the chapter card (~18 s after dawn)
                        bool story = string.Equals(NetLaunchArgs.Prologue, "play", System.StringComparison.OrdinalIgnoreCase);
                        yield return new WaitForSeconds(story ? 16f : nm != null && nm.IsHost ? 6f : 2f);
                        Quit(0);
                        yield break;
                    }
                }
                // story runs let the day run (the chapter card goes up 4.8 s into it)
                if (p == LoopPhase.Day && !skipped && c.LocalIsHost && !string.Equals(NetLaunchArgs.Prologue, "play", System.StringComparison.OrdinalIgnoreCase))
                {
                    skipped = true;
                    yield return new WaitForSeconds(1.5f);
                    if (c.P == LoopPhase.Day) { Log("host: ending the day"); c.SkipDay(); }
                }
                if (p == LoopPhase.Night && !voted && c.Lanterns.Count > 0 && _vit.IsAlive && !_vit.IsDoomed)
                {
                    voted = true;
                    yield return new WaitForSeconds(1f + 0.6f * _me.Slot.Value);
                    sbyte choice = 0;
                    var v = (NetLaunchArgs.Vote ?? "first").ToLowerInvariant();
                    if (v == "dawn") choice = Campaign.WaitForDawn;
                    else if (v != "first")
                        for (int i = 0; i < c.Lanterns.Count; i++) if (c.Lanterns[i].TrialId.ToString() == NetLaunchArgs.Vote) choice = (sbyte)i;
                    var lan = new System.Text.StringBuilder();
                    for (int i = 0; i < c.Lanterns.Count; i++) lan.Append(i).Append('=').Append(c.Lanterns[i].TrialId.ToString()).Append(' ');
                    Log($"night: lanterns [{lan}] -> voting {(choice >= 0 ? c.Lanterns[choice].TrialId.ToString() : "wait for dawn")}");
                    c.Vote(choice);
                }
                if (p == LoopPhase.Lost && !begun && c.LocalIsHost)
                {
                    begun = true;
                    yield return new WaitForSeconds(2f);
                    Log("host: everyone lost -> begin again");
                    c.BeginAgain();
                }
                if (p != LoopPhase.Night) voted = false;
                if (p != LoopPhase.Day) skipped = false;
                yield return null;
            }
            Log("hub: timed out");
        }

        void Log(string m) => NetLog.Event("bot", $"client{(_me != null ? _me.OwnerClientId : 0)} {m}");

        // ================================================================== the campaign opening (Story)
        /// <summary>Play the opening like a new player: wait through the cinematic, look around, switch the camera, walk to the
        /// phone and read it, run on, get low when the torch comes on, listen to the broadcast. -hh-skip-at &lt;beat&gt;: the host
        /// skips when that beat starts.</summary>
        IEnumerator PrologueRun(Campaign c)
        {
            var d = HollowHours.Story.StoryDirector.Instance;
            Log($"prologue: running (beat {(d != null ? d.Beat.Value.ToString() : "none")})");
            bool looked = false, phone = false, crouched = false, skipped = false;
            var nm = NetworkManager.Singleton;
            while (c != null && c.IsSpawned && c.P == LoopPhase.Prologue && d != null)
            {
                var b = d.Beat.Value;
                if (!skipped && nm != null && nm.IsHost && !string.IsNullOrEmpty(NetLaunchArgs.SkipAt) && string.Equals(NetLaunchArgs.SkipAt, b.ToString(), System.StringComparison.OrdinalIgnoreCase))
                {
                    skipped = true;
                    yield return new WaitForSeconds(1.5f);
                    Log($"prologue: host skips at {b}");
                    d.RequestSkip();
                }
                if (b == HollowHours.Story.StoryBeat.Explore && !looked && _sim != null)
                {
                    looked = true;
                    yield return new WaitForSeconds(1.2f);
                    for (int i = 0; i < 40; i++) { _sim.LookDelta = new Vector2(i < 20 ? 4f : -4f, 0f); yield return null; }
                    _sim.LookDelta = Vector2.zero;
                    _sim.CameraToggle = true; yield return null; _sim.CameraToggle = false;
                    yield return new WaitForSeconds(1.5f);
                    _sim.CameraToggle = true; yield return null; _sim.CameraToggle = false;
                    Log("prologue: looked around, switched the camera twice");
                }
                if (b == HollowHours.Story.StoryBeat.Explore && !phone && HollowHours.Story.StoryStage.Instance != null)
                {
                    phone = true;
                    var stage = HollowHours.Story.StoryStage.Instance;
                    yield return HubWalkTo(stage.PhonePosition, Sprint, 1.0f, 20f);
                    var ph = FindAnyObjectByType<HollowHours.Story.StoryPhone>();
                    if (ph != null && ph.CanInteract(gameObject)) { ph.Interact(gameObject); Log($"prologue: read the phone at {Flat(ph.transform.position - transform.position):0.0} m"); }
                    else Log("prologue: could not read the phone");
                    yield return new WaitForSeconds(3f);
                    var sp = HollowHours.Story.StoryStage.SpawnFrame(out var fwd);
                    yield return HubWalkTo(sp + fwd * 11f + Vector3.Cross(Vector3.up, fwd) * (0.6f * _me.Slot.Value - 0.6f), Walk, 0.6f, 15f);
                }
                if (b == HollowHours.Story.StoryBeat.Watcher && !crouched && _sim != null)
                {
                    crouched = true;
                    yield return new WaitForSeconds(2.5f);
                    _sim.CrouchHeld = true; yield return null; _sim.CrouchHeld = false;
                    Log($"prologue: crouched (crouching={(_motor != null && _motor.Crouching)})");
                    yield return new WaitForSeconds(8f);
                    _sim.CrouchHeld = true; yield return null; _sim.CrouchHeld = false;
                }
                yield return null;
            }
            Move(Vector3.zero);
            Log($"prologue: over (phase {(c != null ? c.P.ToString() : "-")})");
        }

        /// <summary>Straight-line walk in the hub (no train axis), stops when blocked.</summary>
        IEnumerator HubWalkTo(Vector3 target, float speed, float stop, float timeout)
        {
            float t = 0, stuckT = 0;
            var last = transform.position;
            while (t < timeout && _vit != null && _vit.IsAlive)
            {
                var d = target - transform.position; d.y = 0f;
                if (d.magnitude < stop) break;
                Move(d.normalized * speed);
                t += Time.deltaTime; stuckT += Time.deltaTime;
                if (stuckT > 1f) { stuckT = 0f; if ((transform.position - last).magnitude < 0.08f) break; last = transform.position; }
                yield return null;
            }
            Move(Vector3.zero);
        }

        // ================================================================== scripts
        IEnumerator FreeRoam()
        {
            Log("free roam: walking");
            var target = transform.position + transform.forward * 4f;
            yield return WalkTo(target, Walk, 0.5f, 6f);
            Log($"free roam done at {transform.position}");
            yield return new WaitForSeconds(3f);
            Quit(0);
        }

        IEnumerator Idle() { while (!_done) yield return null; }

        IEnumerator SoloRun()
        {
            yield return WaitPhase(LastTrainTrial.P.Wake, 3f);
            yield return GoToControl(TrainControlKind.Breaker);
            yield return BreakerHold(safe: true);
            yield return DoUncouple();
            yield return BrakeRoutine(TrainControlKind.Brake);
        }

        /// <summary>Slot 0 (host): revive the helper, uncouple both cars, brake in the cab.</summary>
        IEnumerator LeadRun()
        {
            yield return WaitPhase(LastTrainTrial.P.Wake, 3f);
            // stand near the breaker
            var brk = _trial.Marker(TrainControlKind.Breaker);
            yield return WalkTo(Aisle(brk.position) + _trial.Forward * 1.6f, Walk, 0.4f, 30f);
            var helper = Other();
            if (_scn == "full")
            {
                float t = 0;
                while ((helper == null || helper.Vitals.State != VitalState.Downed) && t < 40f && _trial.PhaseP < LastTrainTrial.P.Uncouple6)
                { t += Time.deltaTime; helper = Other(); yield return null; }
                if (helper != null && helper.Vitals.State == VitalState.Downed)
                {
                    yield return new WaitForSeconds(1.5f);
                    yield return WalkTo(helper.transform.position + _trial.Forward * 0.9f, Walk, 0.3f, 10f);
                    yield return Revive(helper);
                }
            }
            // wait for power (helper does the breaker); take over if they can't
            float w = 0;
            while (!_trial.PowerOn && w < 45f) { w += Time.deltaTime; yield return null; }
            if (!_trial.PowerOn) { Log("helper didn't restore power; doing it myself"); yield return GoToControl(TrainControlKind.Breaker); yield return BreakerHold(true); }
            yield return DoUncouple();
            yield return BrakeRoutine(TrainControlKind.Brake);
        }

        /// <summary>Slot 1: get downed at the breaker (full), then restore power and take the car-4 brake; or stay in car 6 (death).</summary>
        IEnumerator HelperRun()
        {
            yield return WaitPhase(LastTrainTrial.P.Wake, 2f);
            yield return GoToControl(TrainControlKind.Breaker);
            if (_scn == "full")
            {
                yield return BreakerHold(safe: false); // gets downed by the sparks
                float t = 0;
                while (_vit.State == VitalState.Downed && t < 35f) { t += Time.deltaTime; yield return null; }
                Log($"after down: state={_vit.State} reviveUsed={_vit.ReviveUsed}");
                if (!_vit.IsAlive) yield break;
                yield return new WaitForSeconds(1f);
                yield return GoToControl(TrainControlKind.Breaker);
                yield return BreakerHold(safe: true);
                yield return BrakeRoutine(TrainControlKind.Brake2);
            }
            else // death: power, then wait inside car 6 to be left behind
            {
                yield return BreakerHold(safe: true);
                var rel = _trial.Marker(TrainControlKind.Release6);
                yield return WalkTo(Aisle(rel.position) - _trial.Forward * 6f, Walk, 0.4f, 40f);
                Log("waiting in car 6 (scenario death)");
                float t = 0;
                while (_vit.State != VitalState.Shade && t < 90f) { t += Time.deltaTime; yield return null; }
                Log($"state={_vit.State} cause='{_vit.Cause}'");
                if (_vit.State == VitalState.Shade)
                {
                    yield return new WaitForSeconds(1f);
                    ShadeController.Local?.Next();
                    yield return new WaitForSeconds(1f);
                    ShadeController.Local?.Ping();
                    Log($"shade watching '{ShadeController.Local?.TargetName}', ping sent");
                }
            }
        }

        // ================================================================== building blocks
        IEnumerator DoUncouple()
        {
            yield return WaitPhase(LastTrainTrial.P.Uncouple6, 0f, 120f);
            yield return Pull(TrainControlKind.Release6, () => _trial.Release6At > 0);
            // sprint into car 5 before the countdown ends
            yield return WalkTo(_trial.CarPoint(5, 0.25f), Sprint, 0.3f, 6f);
            Log($"in car 5 at z={transform.position.z:F1}");
            yield return WaitPhase(LastTrainTrial.P.Uncouple5, 0f, 60f);
            yield return Pull(TrainControlKind.Release5, () => _trial.Release5At > 0);
            yield return WalkTo(_trial.CarPoint(4, 0.25f), Sprint, 0.3f, 6f);
            Log($"in car 4 at z={transform.position.z:F1}");
        }

        IEnumerator BrakeRoutine(TrainControlKind end)
        {
            yield return GoToControl(end);
            yield return WaitPhase(LastTrainTrial.P.Brake, 0f, 200f);
            var ctl = Find(end);
            int tries = 0;
            while (_trial.PhaseP == LastTrainTrial.P.Brake && _vit.IsAlive && tries < 20)
            {
                if (ctl == null || !ctl.CanInteract(gameObject))
                {
                    if (_trial.BrakeSolo && end == TrainControlKind.Brake2) { Log("solo brake now: going to the cab"); end = TrainControlKind.Brake; yield return GoToControl(end); ctl = Find(end); continue; }
                    yield return null; continue;
                }
                tries++;
                Log($"holding brake {end} (try {tries}, solo={_trial.BrakeSolo})");
                yield return Hold(ctl, ctl.HoldSeconds);
                yield return new WaitForSeconds(0.3f);
            }
            Log($"brake routine ended: phase={_trial.PhaseP}");
        }

        IEnumerator BreakerHold(bool safe)
        {
            var ctl = Find(TrainControlKind.Breaker);
            if (ctl == null) yield break;
            yield return WaitPhase(LastTrainTrial.P.Power, 0.5f, 90f);
            var c = _trial.Config;
            float t = 0;
            if (safe)
            {
                // start right after a burst ends
                while (!(_trial.SparkIn(_trial.ServerNow) >= c.sparkPeriod - c.sparkBurst - 0.08f) && t < 10f) { t += Time.deltaTime; yield return null; }
            }
            else
            {
                while (!(Mathf.Abs(_trial.SparkIn(_trial.ServerNow) - 1.2f) < 0.1f) && t < 10f) { t += Time.deltaTime; yield return null; }
            }
            if (_trial.PowerOn || !ctl.CanInteract(gameObject)) yield break;
            Log($"breaker hold ({(safe ? "between sparks" : "into the sparks")}) sparkIn={_trial.SparkIn(_trial.ServerNow):F2}");
            yield return Hold(ctl, ctl.HoldSeconds);
            Log($"breaker hold ended: power={_trial.PowerOn} state={_vit.State}");
        }

        IEnumerator Hold(IInteractable it, float seconds)
        {
            it.OnHold(gameObject, true);
            float t = 0;
            while (t < seconds)
            {
                if (!it.CanInteract(gameObject)) { it.OnHold(gameObject, false); yield break; }
                t += Time.deltaTime;
                yield return null;
            }
            it.Interact(gameObject);
            it.OnHold(gameObject, false);
        }

        IEnumerator Revive(PlayerNetSync target)
        {
            var ri = target.GetComponent<ReviveInteractable>();
            if (ri == null || !ri.CanInteract(gameObject)) { Log("can't revive"); yield break; }
            Log($"reviving client{target.OwnerClientId}");
            yield return Hold(ri, ri.HoldSeconds + 0.05f);
            yield return new WaitForSeconds(0.5f);
            Log($"revive done: target state={target.Vitals.State}");
        }

        IEnumerator GoToControl(TrainControlKind k)
        {
            var m = _trial.Marker(k);
            if (m == null) { Log($"no marker {k}"); yield break; }
            float far = Mathf.Abs(_trial.TrainZ(transform.position) - _trial.TrainZ(m.position));
            yield return WalkTo(Aisle(m.position), far > 30f ? Sprint : Walk, 0.35f, 90f);
            // the walk can stop early against a bench/console: close the last metres straight at the control
            for (int i = 0; i < 2 && Flat(m.position - transform.position) > 1.4f; i++)
                yield return WalkTo(m.position, Walk, 0.9f, 8f);
            if (Flat(m.position - transform.position) > 2.2f) Log($"WARNING could not reach {k}: {Flat(m.position - transform.position):0.0} m away");
        }

        static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        /// <summary>Tap a release handle and confirm the server accepted it (reach is checked server-side); re-approach and retry.</summary>
        IEnumerator Pull(TrainControlKind k, System.Func<bool> accepted)
        {
            for (int attempt = 1; attempt <= 6 && !accepted(); attempt++) // jammed_release: a solo player pulls again after 3 s
            {
                yield return GoToControl(k);
                var ctl = Find(k);
                if (ctl == null || !ctl.CanInteract(gameObject)) { yield return new WaitForSeconds(0.5f); continue; }
                ctl.Interact(gameObject);
                float t = 0;
                while (!accepted() && t < 1.5f) { t += Time.deltaTime; yield return null; }
                Log(accepted() ? $"pulled {k} (attempt {attempt})" : $"{k} not accepted by the server (attempt {attempt}, {Flat(ctl.transform.position - transform.position):0.0} m)");
            }
        }

        /// <summary>Walk: first to the train's centre line (gangway doors are on it), then along the train, then to the target.
        /// Uses the trial's measured train axis, so it works whichever way the scene's train faces.</summary>
        IEnumerator WalkTo(Vector3 target, float speed, float stop, float timeout)
        {
            float t = 0, stuckT = 0;
            Vector3 lastCheck = transform.position;
            if (_trial == null) yield break; // the trial scene is unloading
            float targetZ = _trial.TrainZ(target);
            int leg = Mathf.Abs(_trial.TrainZ(transform.position) - targetZ) > 1.5f ? 0 : 2;
            while (t < timeout)
            {
                if (_trial == null || _vit == null || !_vit.IsAlive) break; // died, or the trial scene unloaded mid-walk
                var p = transform.position;
                stuckT += Time.deltaTime;
                if (stuckT >= 1f)
                {
                    bool stuck = (p - lastCheck).magnitude < 0.08f;
                    stuckT = 0; lastCheck = p;
                    if (stuck) { if (leg >= 2) break; leg++; continue; } // blocked (console, bench): good enough / next leg
                }
                Vector3 goal = leg == 0 ? OnLine(_trial.TrainZ(p)) : leg == 1 ? OnLine(targetZ) : target;
                var d = goal - p; d.y = 0;
                if (d.magnitude < (leg < 2 ? 0.2f : stop)) { if (leg >= 2) break; leg++; continue; }
                Move(d.normalized * speed);
                t += Time.deltaTime;
                yield return null;
            }
            Move(Vector3.zero);
        }

        Vector3 OnLine(float trainZ) => _trial.CarPoint(1, 0f) + _trial.Forward * trainZ;

        // Player API present: drive the real input path (InputHub.Simulation) so PlayerMotor moves the body like a thumbstick would.
        HollowHours.Player.SimulatedInput _sim;
        HollowHours.Player.PlayerMotor _motor;

        void SetupSimulation()
        {
            if (_dev != null) return;
            _motor = GetComponent<HollowHours.Player.PlayerMotor>();
            if (_motor == null) return;
            _sim = new HollowHours.Player.SimulatedInput();
            HollowHours.Player.InputHub.Simulation = _sim;
            Log("driving the player through InputHub.Simulation");
        }

        void OnDestroy() { if (_sim != null && HollowHours.Player.InputHub.Simulation == _sim) HollowHours.Player.InputHub.Simulation = null; }

        void Move(Vector3 v)
        {
            if (_dev != null) { _dev.ScriptedMove = v; return; }
            if (_sim != null)
            {
                Vector2 m = Vector2.zero;
                if (v.sqrMagnitude > 0.0001f)
                {
                    float yaw = _motor != null ? _motor.ViewYaw : 0f;
                    var local = Quaternion.Inverse(Quaternion.Euler(0f, yaw, 0f)) * v.normalized;
                    m = new Vector2(local.x, local.z);
                }
                _sim.Move = m;
                _sim.Sprint = v.magnitude > Walk + 0.1f;
                return;
            }
            if (_cc != null && _cc.enabled && v.sqrMagnitude > 0f)
            {
                _cc.Move(v * Time.deltaTime);
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(v), Time.deltaTime * 8f);
            }
        }

        /// <summary>A standing spot in front of a wall-mounted control: pulled 0.75 m toward the centre line.</summary>
        Vector3 Aisle(Vector3 marker)
        {
            var line = OnLine(_trial.TrainZ(marker));
            var off = marker - line; off.y = 0f;
            var spot = off.magnitude > 0.6f ? marker - off.normalized * 0.75f : marker;
            spot.y = transform.position.y;
            return spot;
        }

        TrainControl Find(TrainControlKind k) { var m = _trial.Marker(k); return m != null ? m.GetComponent<TrainControl>() : null; }

        PlayerNetSync Other()
        {
            foreach (var p in PlayerNetSync.All) if (p != null && p != _me) return p;
            return null;
        }

        IEnumerator WaitPhase(LastTrainTrial.P p, float extra, float timeout = 60f)
        {
            float t = 0;
            while (_trial.PhaseP < p && t < timeout) { t += Time.deltaTime; yield return null; }
            if (extra > 0) yield return new WaitForSeconds(extra);
        }

        IEnumerator WatchResult()
        {
            while (_trial != null && !_trial.Finished) yield return null;
            if (_trial == null) yield break;
            _done = true;
            Log($"RESULT {_trial.State} elapsed={TrialController.Clock(_trial.Elapsed)} myState={_vit.State} reviveUsed={_vit.ReviveUsed} grace={Grace.Days} campaign={_trial.CountsForProgress} seals={Seals.Count}");
            if (_trial.CountsForProgress)
            {
                // campaign: the night goes on — the host moves everyone to dawn (the hub bot quits later)
                if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsHost)
                {
                    yield return new WaitForSeconds(4f);
                    Log("host: on to dawn");
                    _trial.RequestContinue();
                }
                yield break;
            }
            yield return new WaitForSeconds(NetworkManager.Singleton != null && NetworkManager.Singleton.IsHost ? 8f : 5f);
            Quit(_trial.State == TrialController.TrialState.Cleared ? 0 : 2);
        }

        void Quit(int code)
        {
            Log($"quitting (code {code})");
            Application.Quit(code);
        }
    }
}
